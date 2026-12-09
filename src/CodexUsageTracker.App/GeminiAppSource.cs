using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace CodexUsageTracker.App;

// Reads Gemini Apps quota (gemini.google.com) using an app-private Edge WebView2 profile.
// Cookies stay inside the private WebView2 profile and are never exported.
public sealed class GeminiAppSource : IDisposable
{
    private readonly string profileDir;
    private readonly string connectedFlag;
    private readonly string endpointFile;
    private const string GraphqlPrefix = "https://gemini.google.com/_/BardChatUi/graphql/";
    private Window? hiddenHost;
    private WebView2? webView;
    private CoreWebView2Environment? environment;
    private TaskCompletionSource<string>? pendingMessage;
    private bool originReady;
    private bool disposed;

    public GeminiAppSource(string dataDirectory)
    {
        profileDir = Path.Combine(dataDirectory, "GeminiWebView2");
        connectedFlag = Path.Combine(dataDirectory, "gemini-connected.flag");
        endpointFile = Path.Combine(dataDirectory, "gemini-endpoint.txt");
    }

    public static bool IsGraphqlUri(string? uri) => uri is not null && uri.StartsWith(GraphqlPrefix, StringComparison.Ordinal);
    private string? LoadCachedEndpoint()
    {
        try
        {
            var text = File.Exists(endpointFile) ? File.ReadAllText(endpointFile).Trim() : null;
            return IsGraphqlUri(text) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public void SaveCachedEndpoint(string uri)
    {
        if (!IsGraphqlUri(uri)) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(endpointFile)!); File.WriteAllText(endpointFile, uri); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    private void ClearCachedEndpoint()
    {
        try { if (File.Exists(endpointFile)) File.Delete(endpointFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public bool IsConnected => File.Exists(connectedFlag);
    public string ProfileDirectory => profileDir;

    public void MarkConnected()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(connectedFlag)!);
        File.WriteAllText(connectedFlag, DateTimeOffset.UtcNow.ToString("O"));
    }

    public async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        Directory.CreateDirectory(profileDir);
        var options = new CoreWebView2EnvironmentOptions("--disk-cache-size=1048576 --media-cache-size=1 --disable-background-networking");
        environment ??= await CoreWebView2Environment.CreateAsync(null, profileDir, options);
        return environment;
    }

    public void ResetHiddenHost()
    {
        originReady = false;
        pendingMessage?.TrySetCanceled();
        pendingMessage = null;
        if (webView is not null) { webView.Dispose(); webView = null; }
        if (hiddenHost is not null) { hiddenHost.Close(); hiddenHost = null; }
    }

    public void SignOut()
    {
        ResetHiddenHost();
        try { File.Delete(connectedFlag); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        ClearCachedEndpoint();
        try { if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Must be called on the WPF UI dispatcher thread (WebView2 is STA).
    public async Task<(UsageSnapshot? Snapshot, string Detail)> ReadAsync(CancellationToken cancellationToken)
    {
        if (disposed || !IsConnected)
            return (null, "Not signed in · open Settings → Advanced to sign in to Gemini App.");

        try
        {
            var cached = LoadCachedEndpoint();
            await EnsureHiddenWebViewAsync(cancellationToken, loadOrigin: cached is not null);
            if (webView?.CoreWebView2 is null)
                return (null, "Edge WebView2 unavailable on this PC.");

            if (cached is not null)
            {
                var fast = await TryFetchEndpointAsync(cached, cancellationToken);
                if (fast.Snapshot is not null) return (fast.Snapshot, "Gemini App · current quota reading");
                if (fast.Final) return (null, fast.Detail);
                ClearCachedEndpoint();
            }

            // Read the live usage page directly (works even when Google rotates or removes GraphQL queries).
            var found = await DiscoverFromUsagePageAsync(cancellationToken);
            return found.Snapshot is not null ? (found.Snapshot, "Gemini App · current quota reading") : (null, found.Detail);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "Gemini App quota request timed out.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return (null, "Gemini App check failed · open Settings → Advanced to reconnect.");
        }
        finally
        {
            // Tear down the hidden WebView2 and its msedgewebview2 processes between 2-minute polls;
            // sign-in cookies remain persisted on disk inside GeminiWebView2.
            ResetHiddenHost();
        }
    }

    private async Task<(UsageSnapshot? Snapshot, string Detail, bool Final)> TryFetchEndpointAsync(string endpoint, CancellationToken cancellationToken)
    {
        const string schemaDetail = "Gemini App response not recognized · no values guessed.";
        if (webView?.CoreWebView2 is null || !originReady) return (null, schemaDetail, false);
        try
        {
            var requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingMessage = tcs;

            var urlJson = JsonSerializer.Serialize(endpoint);
            var idJson = JsonSerializer.Serialize(requestId);
            var script = $$"""
                (async () => {
                  try {
                    const r = await fetch({{urlJson}}, { credentials: 'include', headers: { Accept: 'application/json' }, cache: 'no-store' });
                    const body = await r.text();
                    window.chrome.webview.postMessage(JSON.stringify({ id: {{idJson}}, ok: r.ok, status: r.status, body }));
                  } catch (e) {
                    window.chrome.webview.postMessage(JSON.stringify({ id: {{idJson}}, ok: false, status: 0, error: String(e) }));
                  }
                })();
                """;
            await webView.CoreWebView2.ExecuteScriptAsync(script);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var reg = timeout.Token.Register(() => tcs.TrySetCanceled(timeout.Token));
            var raw = await tcs.Task;

            using var wrapper = JsonDocument.Parse(raw);
            var root = wrapper.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || idEl.GetString() != requestId)
                return (null, "Gemini App check interrupted · retry.", true);
            var status = root.TryGetProperty("status", out var s) ? s.GetInt32() : 0;
            if (status == 401) return (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.", true);
            if (status == 429) return (null, "Gemini App asked to slow down · retry later.", true);
            if (status < 200 || status >= 300) return (null, $"Could not reach Gemini App (HTTP {status}).", false);

            var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var (snap, err) = GeminiAppQuotaParser.ParseText(body, DateTimeOffset.UtcNow, "Gemini App");
            if (snap.HasData) return (snap, "Gemini App · current quota reading", true);
            return err == "signin"
                ? (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.", true)
                : (null, schemaDetail, false);
        }
        finally { pendingMessage = null; }
    }

    // Loads the real usage page and parses the quota response the page itself requests,
    // so a changed GraphQL query no longer breaks reading. The working URL is cached.
    private async Task<(UsageSnapshot? Snapshot, string Detail)> DiscoverFromUsagePageAsync(CancellationToken cancellationToken)
    {
        const string schemaDetail = "Gemini App response not recognized · no values guessed.";
        var core = webView?.CoreWebView2;
        if (core is null) return (null, "Edge WebView2 unavailable on this PC.");
        var found = new TaskCompletionSource<UsageSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var signIn = false;
        async void OnResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
        {
            try
            {
                var uri = args.Request.Uri;
                if (!uri.StartsWith("https://gemini.google.com/", StringComparison.Ordinal)) return;
                if (!(uri.Contains("executeQuery", StringComparison.Ordinal) || uri.Contains("graphql", StringComparison.OrdinalIgnoreCase))) return;
                var code = args.Response.StatusCode;
                if (code < 200 || code >= 300) return;
                using var stream = await args.Response.GetContentAsync();
                if (stream is null) return;
                using var reader = new StreamReader(stream);
                var text = await reader.ReadToEndAsync();
                var (snap, _) = GeminiAppQuotaParser.ParseText(text, DateTimeOffset.UtcNow, "Gemini App");
                if (!snap.HasData) return;
                if (args.Request.Method == "GET") SaveCachedEndpoint(uri);
                found.TrySetResult(snap);
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or InvalidOperationException or ObjectDisposedException) { }
        }
        void OnNavigation(object? sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && uri.Host.EndsWith("accounts.google.com", StringComparison.OrdinalIgnoreCase))
            { signIn = true; found.TrySetResult(null); navDone.TrySetResult(false); }
        }
        void OnNavCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args) => navDone.TrySetResult(args.IsSuccess);
        core.WebResourceResponseReceived += OnResponse;
        core.NavigationStarting += OnNavigation;
        core.NavigationCompleted += OnNavCompleted;
        try
        {
            originReady = false;
            core.Navigate("https://gemini.google.com/usage");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(22));
            using var reg = timeout.Token.Register(() => { found.TrySetResult(null); navDone.TrySetResult(false); });

            var first = await Task.WhenAny(found.Task, navDone.Task);
            if (first == found.Task && found.Task.Result is { } earlySnap)
                return (earlySnap, "Gemini App · current quota reading");
            if (signIn)
                return (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.");

            // Poll rendered page text until Angular finishes rendering the usage limits card.
            for (var attempt = 0; attempt < 30 && !timeout.IsCancellationRequested && !signIn; attempt++)
            {
                if (found.Task.IsCompleted && found.Task.Result is { } gqlSnap)
                    return (gqlSnap, "Gemini App · current quota reading");
                try
                {
                    var raw = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                    var pageText = JsonSerializer.Deserialize<string>(raw) ?? "";
                    var (snap, _) = GeminiAppQuotaParser.ParsePageText(pageText, DateTimeOffset.UtcNow, TimeZoneInfo.Local, "Gemini App");
                    if (snap.HasData) return (snap, "Gemini App · current quota reading");
                }
                catch (Exception e) when (e is System.Runtime.InteropServices.COMException or JsonException or InvalidOperationException) { }
                await Task.Delay(400, timeout.Token);
            }

            if (found.Task.IsCompleted && found.Task.Result is { } finalSnap)
                return (finalSnap, "Gemini App · current quota reading");
            return signIn
                ? (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.")
                : (null, schemaDetail);
        }
        finally
        {
            core.WebResourceResponseReceived -= OnResponse;
            core.NavigationStarting -= OnNavigation;
            core.NavigationCompleted -= OnNavCompleted;
            // Drop the heavy chat page; the next read starts cleanly.
            try { core.Navigate("about:blank"); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            originReady = false;
        }
    }

    private async Task EnsureHiddenWebViewAsync(CancellationToken cancellationToken, bool loadOrigin)
    {
        if (webView?.CoreWebView2 is not null && (!loadOrigin || originReady)) return;
        if (webView is null)
        {
            var env = await GetEnvironmentAsync();
            webView = new WebView2();
            hiddenHost = new Window
            {
                Width = 900, Height = 700, Left = -32000, Top = -32000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                Opacity = 0, Content = webView
            };
            hiddenHost.Show();
            await webView.EnsureCoreWebView2Async(env);
            webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            webView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            webView.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            webView.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                try { pendingMessage?.TrySetResult(e.TryGetWebMessageAsString()); }
                catch (ArgumentException) { }
            };
        }
        if (loadOrigin && !originReady && webView.CoreWebView2 is not null)
        {
            var navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnCompleted(object? _, CoreWebView2NavigationCompletedEventArgs args)
            {
                webView.CoreWebView2.NavigationCompleted -= OnCompleted;
                navTcs.TrySetResult(args.IsSuccess);
            }
            webView.CoreWebView2.NavigationCompleted += OnCompleted;
            // Lightweight same-origin document so fetch() runs on https://gemini.google.com without loading the full chat SPA.
            webView.CoreWebView2.Navigate("https://gemini.google.com/robots.txt");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var reg = timeout.Token.Register(() => navTcs.TrySetCanceled(timeout.Token));
            originReady = await navTcs.Task;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ResetHiddenHost();
    }
}

// Built-in Edge WebView2 sign-in window for Gemini Apps (gemini.google.com/usage).
public sealed class GeminiLoginWindow : Window
{
    private readonly GeminiAppSource source;
    private readonly WebView2 webView = new();
    private readonly TextBlock addressLabel = new() { Text = "Opening gemini.google.com…", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    public bool Completed { get; private set; }
    public UsageSnapshot? CapturedSnapshot { get; private set; }

    public GeminiLoginWindow(GeminiAppSource source)
    {
        this.source = source;
        Title = "Sign in to Gemini App · AI Quota Tracker";
        Width = 860; Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (Brush)Application.Current.FindResource("GlassStrongBrush");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var checkBtn = new Button { Content = "Check quota & close", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = (Brush)Application.Current.FindResource("AccentBrush"), Foreground = (Brush)Application.Current.FindResource("AccentTextBrush"), FontWeight = FontWeights.SemiBold };
        checkBtn.Click += async (_, _) =>
        {
            if (CapturedSnapshot is null && webView.CoreWebView2 is not null)
            {
                try
                {
                    var raw = await webView.CoreWebView2.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                    var pageText = JsonSerializer.Deserialize<string>(raw) ?? "";
                    var (snap, _) = GeminiAppQuotaParser.ParsePageText(pageText, DateTimeOffset.UtcNow, TimeZoneInfo.Local, "Gemini App");
                    if (snap.HasData) CapturedSnapshot = snap;
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or JsonException or InvalidOperationException) { }
            }
            source.MarkConnected(); Completed = true; Close();
        };
        var closeBtn = new Button { Content = "Close", Padding = new Thickness(12, 7, 12, 7) };
        closeBtn.Click += (_, _) => Close();
        buttons.Children.Add(checkBtn);
        buttons.Children.Add(closeBtn);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(addressLabel);

        Grid.SetRow(bar, 0);
        Grid.SetRow(webView, 1);
        grid.Children.Add(bar);
        grid.Children.Add(webView);
        Content = grid;

        Loaded += OnLoaded;
        Closed += (_, _) => webView.Dispose();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await source.GetEnvironmentAsync();
            await webView.EnsureCoreWebView2Async(env);
            webView.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            webView.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            webView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
                    addressLabel.Text = uri.Scheme == "https" ? $"https://{uri.Host} · Sign in, then click Check quota & close" : "Non-HTTPS page · do not enter credentials";
            };
            webView.CoreWebView2.WebResourceResponseReceived += async (_, args) =>
            {
                try
                {
                    var uri = args.Request.Uri;
                    if (!uri.StartsWith("https://gemini.google.com/", StringComparison.Ordinal)) return;
                    if (!(uri.Contains("executeQuery", StringComparison.Ordinal) || uri.Contains("graphql", StringComparison.OrdinalIgnoreCase) || uri.Contains("batchexecute", StringComparison.Ordinal))) return;
                    if (args.Response.StatusCode < 200 || args.Response.StatusCode >= 300) return;
                    using var stream = await args.Response.GetContentAsync();
                    if (stream is null) return;
                    using var reader = new StreamReader(stream);
                    var (snap, _) = GeminiAppQuotaParser.ParseText(await reader.ReadToEndAsync(), DateTimeOffset.UtcNow, "Gemini App");
                    if (!snap.HasData) return;
                    CapturedSnapshot = snap;
                    if (args.Request.Method == "GET") source.SaveCachedEndpoint(uri);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or InvalidOperationException or ObjectDisposedException) { }
            };
            webView.CoreWebView2.Navigate("https://gemini.google.com/usage");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            addressLabel.Text = "Could not start Edge WebView2: " + ex.Message;
        }
    }
}
