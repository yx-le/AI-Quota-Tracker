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
        environment ??= await CoreWebView2Environment.CreateAsync(null, profileDir);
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
        try { if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Must be called on the WPF UI dispatcher thread (WebView2 is STA).
    public async Task<(UsageSnapshot? Snapshot, string Detail)> ReadAsync(CancellationToken cancellationToken)
    {
        if (disposed || !IsConnected)
            return (null, "Not signed in · open Settings → Advanced to sign in to Gemini App.");

        try
        {
            await EnsureHiddenWebViewAsync(cancellationToken);
            if (webView?.CoreWebView2 is null)
                return (null, "Edge WebView2 unavailable on this PC.");

            var requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingMessage = tcs;

            var urlJson = JsonSerializer.Serialize(GeminiAppQuotaParser.EndpointUrl);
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
                return (null, "Gemini App check interrupted · retry.");
            var status = root.TryGetProperty("status", out var s) ? s.GetInt32() : 0;
            if (status == 401) return (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.");
            if (status == 403) return (null, "Gemini App blocked the request · open sign-in to check.");
            if (status == 429) return (null, "Gemini App asked to slow down · retry later.");
            if (status < 200 || status >= 300) return (null, $"Could not reach Gemini App (HTTP {status}).");

            var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var (snap, err) = GeminiAppQuotaParser.ParseText(body, DateTimeOffset.UtcNow, "Gemini App");
            if (snap.HasData) return (snap, "Gemini App · current quota reading");
            return err == "signin"
                ? (null, "Sign-in required · open Settings → Advanced to sign in to Gemini App.")
                : (null, "Gemini App response not recognized · no values guessed.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "Gemini App quota request timed out.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ResetHiddenHost();
            return (null, "Gemini App check failed · open Settings → Advanced to reconnect.");
        }
        finally { pendingMessage = null; }
    }

    private async Task EnsureHiddenWebViewAsync(CancellationToken cancellationToken)
    {
        if (webView?.CoreWebView2 is not null && originReady) return;
        if (webView is null)
        {
            var env = await GetEnvironmentAsync();
            webView = new WebView2();
            hiddenHost = new Window
            {
                Width = 1, Height = 1, Left = -32000, Top = -32000,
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
        if (!originReady && webView.CoreWebView2 is not null)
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
        checkBtn.Click += (_, _) => { source.MarkConnected(); Completed = true; Close(); };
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
            webView.CoreWebView2.Navigate("https://gemini.google.com/usage");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            addressLabel.Text = "Could not start Edge WebView2: " + ex.Message;
        }
    }
}
