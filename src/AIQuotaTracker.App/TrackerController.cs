using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AIQuotaTracker.App;

public sealed class TrackerController : IDisposable
{
    private readonly string settingsPath;
    private readonly CancellationTokenSource lifetime = new();
    private readonly AppServerSource server = new();
    private readonly AlertPolicy alerts = new();
    private readonly ResetRefreshSchedule resetRefresh = new();
    private readonly ResetRefreshSchedule agResetGemini = new(), agResetClaude = new(), geminiAppReset = new();
    private readonly AntigravityCliSource agCli = new();
    private readonly LocalAntigravitySource localAntigravity = new();
    private readonly GeminiAppSource geminiApp;
    private readonly DpapiTokenStore tokenStore;
    private readonly AntigravityOAuthClient oauth;
    private readonly AntigravityCloudSource cloudAntigravity;
    private DateTimeOffset lastAgAttempt = DateTimeOffset.MinValue, lastAgProcessCheck = DateTimeOffset.MinValue, lastGeminiProcessCheck = DateTimeOffset.MinValue, lastGeminiAttempt = DateTimeOffset.MinValue;
    private bool lastCodexRunning, lastAgRunning;
    private string lastTrayState = "";
    private readonly Forms.ToolStripMenuItem trayQuota;
    private readonly Forms.ToolStripMenuItem trayWeek;
    private readonly Forms.ToolStripMenuItem trayGeminiApp;
    private readonly Forms.ToolStripMenuItem trayAgGemini;
    private readonly Forms.ToolStripMenuItem trayAgClaude;
    private readonly Forms.ToolStripMenuItem trayProvider;
    private readonly Forms.ToolStripItem[] trayAgItems;
    private readonly Forms.ToolStripMenuItem trayFloating;
    private readonly Forms.ToolStripMenuItem trayEdge;
    private readonly Forms.NotifyIcon tray;
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer focusTimer;
    private readonly ForegroundWindowMonitor foregroundMonitor = new();
    private readonly ForegroundFocusSwitch focusSwitch;
    private readonly Lazy<WidgetWindow> widgetWindow;
    private readonly Lazy<EdgeBarWindow> edgeWindow;
    private bool edgeAnchor;
    private readonly DetailsWindow details;
    private WidgetWindow widget => widgetWindow.Value;
    private EdgeBarWindow edgeBar => edgeWindow.Value;
    private string lastDisplayState = "";
    private DateTimeOffset lastAttempt = DateTimeOffset.MinValue;
    private bool disposed, lastRunning;
    private Drawing.Icon? ownedIcon;
    public TrackerSettings Settings { get; private set; }
    public string PreferencesNotice { get; private set; } = "";
    public TrackerViewModel ViewModel { get; } = new();

    public TrackerController(string? dataDirectory = null)
    {
        dataDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIQuotaTracker");
        settingsPath = Path.Combine(dataDirectory, "settings.json");
        geminiApp = new GeminiAppSource(dataDirectory);
        tokenStore = new DpapiTokenStore(dataDirectory);
        oauth = new AntigravityOAuthClient(tokenStore);
        cloudAntigravity = new AntigravityCloudSource(oauth, tokenStore);
        Settings = TrackerSettings.Load(settingsPath, out var preferencesNotice); PreferencesNotice = preferencesNotice; App.ApplyTheme(Settings.Theme, Settings);
        ViewModel.Settings = Settings;
        ViewModel.GeminiAppSignedIn = geminiApp.IsConnected;
        ViewModel.AntigravitySignedIn = tokenStore.Exists;
        ViewModel.AntigravityEmail = tokenStore.Load()?.Email ?? "";
        widgetWindow = new(() => new WidgetWindow(this));
        edgeWindow = new(() => new EdgeBarWindow(this));
        // Prepare the panel before the first click; only optional displays are deferred.
        details = new DetailsWindow(this);
        details.IsVisibleChanged += (_, _) => { if (!details.IsVisible) TrimWorkingSet(); };
        tray = new Forms.NotifyIcon { Text = "AI Quota Tracker", Visible = true, Icon = Drawing.SystemIcons.Information };
        var menu = new RoundedTrayMenu
        {
            Renderer = new TrayMenuRenderer(), ShowImageMargin = false,
            Font = new Drawing.Font("Segoe UI", 9), Padding = new Forms.Padding(8),
            MinimumSize = new Drawing.Size(260, 0)
        };
        menu.Items.Add(new Forms.ToolStripMenuItem("Quota remaining") { Enabled = false });
        trayQuota = new Forms.ToolStripMenuItem("Codex 5-hour", null, (_, _) => ShowDetails());
        trayWeek = new Forms.ToolStripMenuItem("Codex weekly", null, (_, _) => ShowDetails());
        menu.Items.Add(trayQuota); menu.Items.Add(trayWeek);
        trayGeminiApp = new Forms.ToolStripMenuItem("Gemini App", null, (_, _) => ShowDetails());
        menu.Items.Add(trayGeminiApp);
        trayAgGemini = new Forms.ToolStripMenuItem("Antigravity · Gemini", null, (_, _) => ShowDetails());
        trayAgClaude = new Forms.ToolStripMenuItem("Antigravity · Claude && GPT", null, (_, _) => ShowDetails());
        menu.Items.Add(trayAgGemini); menu.Items.Add(trayAgClaude);
        trayAgItems = new Forms.ToolStripItem[] { trayAgGemini, trayAgClaude };
        menu.Items.Add(new Forms.ToolStripSeparator());
        trayProvider = new Forms.ToolStripMenuItem("Compact display: Auto", null, (_, _) => CycleProvider());
        menu.Items.Add(trayProvider);
        menu.Items.Add("Open usage details", null, (_, _) => ShowDetails());
        menu.Items.Add("Refresh now", null, async (_, _) => await RefreshAsync());
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        trayFloating = new Forms.ToolStripMenuItem("Hide floating circle", null, (_, _) =>
        { Settings.FloatingWidget = !Settings.FloatingWidget; SaveSettings(); });
        menu.Items.Add(trayFloating);
        trayEdge = new Forms.ToolStripMenuItem("Show slim edge bar", null, (_, _) =>
        { Settings.EdgeBar = !Settings.EdgeBar; SaveSettings(); });
        menu.Items.Add(trayEdge);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Application.Current.Shutdown());
        tray.ContextMenuStrip = menu;
        foreach (Forms.ToolStripItem item in menu.Items)
        {
            item.Padding = item is Forms.ToolStripSeparator ? new Forms.Padding(0, 4, 0, 4) : new Forms.Padding(10, 5, 10, 5);
            item.AutoSize = true;
        }
        menu.Opening += (_, _) => UpdateTrayMenu();
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ToggleDetails(); };
        var initialAg = Settings.ActiveProvider is "Gemini" or "ClaudeGpt"
            ? Settings.ActiveProvider
            : (TrackerSettings.NormalizeCardOrder(Settings.CardOrder).FirstOrDefault(id => id is "Gemini" or "ClaudeGpt") ?? "Gemini");
        focusSwitch = new ForegroundFocusSwitch(initialAg);
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += OnTick;
        focusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        focusTimer.Tick += OnFocusTick;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        UpdateTray();
    }

    public void Start()
    {
        timer.Start(); focusTimer.Start(); OnTick(null, EventArgs.Empty);
    }

    private void OnFocusTick(object? sender, EventArgs e)
    {
        if (disposed || !Settings.FollowActiveWindow) return;
        var group = foregroundMonitor.ReadCurrentGroup();
        var target = focusSwitch.OnWindowObserved(group, Settings, id =>
            ViewModel.IsProviderReadable(id)
            || (id == "Codex" && ViewModel.CodexRunning)
            || (id == "GeminiApp" && ViewModel.GeminiRunning)
            || (id is "Gemini" or "ClaudeGpt" && ViewModel.AntigravityRunning));
        if (target is null || (Settings.ActiveProvider == target && ViewModel.ResolvedProvider == target)) return;
        var prevResolved = ViewModel.ResolvedProvider;
        Settings.ActiveProvider = target;
        ViewModel.Notify();
        UpdateTray();
        if (ViewModel.ResolvedProvider != prevResolved)
        {
            if (widgetWindow.IsValueCreated && widget.IsVisible) widget.PulseGlyph();
            if (edgeWindow.IsValueCreated && edgeBar.IsVisible) edgeBar.PulseGlyph();
        }
    }
    private async void OnTick(object? sender, EventArgs e)
    {
        if (disposed) return;
        var utcNow = DateTimeOffset.UtcNow;
        // The short-lived quota reader is not allowed to keep the widget visible by itself.
        if (!ViewModel.Busy)
        {
            ViewModel.CodexRunning = Settings.MonitorCodex && CodexLocator.IsRunning();
            // Process enumeration is cheap but not free: check Antigravity every few seconds.
            if (!Settings.MonitorAntigravity) ViewModel.AntigravityRunning = false;
            else if (utcNow - lastAgProcessCheck >= TimeSpan.FromSeconds(3)) { lastAgProcessCheck = utcNow; ViewModel.AntigravityRunning = AntigravityLocator.IsRunning(); }
            if (!Settings.MonitorGeminiApp) ViewModel.GeminiRunning = false;
            else if (utcNow - lastGeminiProcessCheck >= TimeSpan.FromSeconds(3)) { lastGeminiProcessCheck = utcNow; ViewModel.GeminiRunning = GeminiAppLocator.IsRunning(); }
        }
        var running = ViewModel.AnyRunning;
        if (Settings.FloatingWidget && (!Settings.OnlyWhileCodexRunning || running))
        { if (!widget.IsVisible) widget.Show(); }
        else if (widgetWindow.IsValueCreated) widget.Hide();
        if (Settings.EdgeBar && (!Settings.OnlyWhileCodexRunning || running))
        { if (!edgeBar.IsVisible) { edgeBar.Place(); edgeBar.Show(); edgeBar.Place(); } }
        else if (edgeWindow.IsValueCreated) edgeBar.Hide();
        if (Settings.OnlyWhileCodexRunning && !running && lastRunning) details.Hide();
        lastRunning = running;
        var codexJustStarted = ViewModel.CodexRunning && !lastCodexRunning; lastCodexRunning = ViewModel.CodexRunning;
        var agJustStarted = ViewModel.AntigravityRunning && !lastAgRunning; lastAgRunning = ViewModel.AntigravityRunning;
        var displayState = ViewModel.DetailsState;
        if (displayState != lastDisplayState) { lastDisplayState = displayState; ViewModel.Notify(); }
        UpdateTray();
        if (ViewModel.Busy) return;
        var now = DateTimeOffset.UtcNow;
        var codexWant = Settings.MonitorCodex && (lastAttempt == DateTimeOffset.MinValue
            || resetRefresh.ShouldRefresh(ViewModel.Snapshot, now)
            || (ViewModel.CodexRunning && (codexJustStarted || now - lastAttempt > TimeSpan.FromSeconds(60))));
        var agWant = false;
        if (Settings.MonitorAntigravity)
        {
            var gemini = ViewModel.AgSnapshot.Pool(AntigravityPools.Gemini); var claude = ViewModel.AgSnapshot.Pool(AntigravityPools.ClaudeGpt);
            var agReset = (gemini is not null && agResetGemini.ShouldRefresh(new UsageSnapshot(ViewModel.AgSnapshot.ObservedAt, ViewModel.AgSnapshot.Source, gemini.FiveHour, gemini.Weekly), now))
                | (claude is not null && agResetClaude.ShouldRefresh(new UsageSnapshot(ViewModel.AgSnapshot.ObservedAt, ViewModel.AgSnapshot.Source, claude.FiveHour, claude.Weekly), now));
            // Signed-in Google access lets the tracker read quota while Antigravity is closed, but only
            // when the user is actually looking at Antigravity (pinned display or open panel).
            var offline = ViewModel.AntigravitySignedIn && (Settings.ActiveProvider is "Gemini" or "ClaudeGpt" || details.IsVisible);
            agWant = lastAgAttempt == DateTimeOffset.MinValue || agReset || ((ViewModel.AntigravityRunning || offline) && (agJustStarted || now - lastAgAttempt > TimeSpan.FromSeconds(60)));
        }
        var geminiWant = Settings.MonitorGeminiApp && geminiApp.IsConnected
            && (geminiAppReset.ShouldRefresh(ViewModel.GeminiAppSnapshot, now) || now - lastGeminiAttempt > TimeSpan.FromMinutes(2));
        if (codexWant || agWant || geminiWant) await RefreshAsync(codexWant, agWant, geminiWant);
    }

    public Task RefreshAsync() => RefreshAsync(Settings.MonitorCodex, Settings.MonitorAntigravity, Settings.MonitorGeminiApp && geminiApp.IsConnected);

    public async Task RefreshAsync(bool refreshCodex, bool refreshAntigravity, bool refreshGeminiApp = false)
    {
        if (ViewModel.Busy || disposed) return;
        ViewModel.Busy = true; ViewModel.Notify();
        if (refreshCodex) lastAttempt = DateTimeOffset.UtcNow;
        if (refreshAntigravity) lastAgAttempt = DateTimeOffset.UtcNow;
        if (refreshGeminiApp) lastGeminiAttempt = DateTimeOffset.UtcNow;
        try
        {
            var codexTask = refreshCodex ? ReadCodexAsync(Settings.CodexExecutable) : Task.FromResult<(UsageSnapshot, string)?>(null);
            var agTask = refreshAntigravity ? ReadAntigravityAsync() : Task.FromResult<(AntigravitySnapshot?, string, bool, string)?>(null);
            var geminiTask = refreshGeminiApp ? geminiApp.ReadAsync(lifetime.Token) : Task.FromResult<(UsageSnapshot? Snapshot, string Detail)>((null, ""));
            await Task.WhenAll(codexTask, agTask, geminiTask);
            if (disposed) return;
            if (codexTask.Result is { } codex)
            {
                ViewModel.Snapshot = codex.Item1; ViewModel.SourceDetail = codex.Item2;
                foreach (var message in alerts.Evaluate(codex.Item1, Settings, DateTimeOffset.UtcNow))
                    tray.ShowBalloonTip(7000, "Codex quota running low", message, Forms.ToolTipIcon.Warning);
            }
            if (agTask.Result is { } ag)
            {
                // A failed read keeps the previous reading (it will show as stale) instead of replacing it with N/A.
                if (ag.Item1 is { } snapshot) ViewModel.AgSnapshot = snapshot;
                ViewModel.AntigravitySourceDetail = ag.Item2; ViewModel.AntigravitySignedIn = ag.Item3; ViewModel.AntigravityEmail = ag.Item4;
                foreach (var message in alerts.EvaluateAntigravity(ViewModel.AgSnapshot, Settings, DateTimeOffset.UtcNow))
                    tray.ShowBalloonTip(7000, "Antigravity quota running low", message, Forms.ToolTipIcon.Warning);
            }
            if (refreshGeminiApp)
            {
                var gem = geminiTask.Result;
                if (gem.Snapshot is { } gSnap) ViewModel.GeminiAppSnapshot = gSnap;
                ViewModel.GeminiAppSourceDetail = gem.Detail; ViewModel.GeminiAppSignedIn = geminiApp.IsConnected;
                if (gem.Snapshot is { } gLive)
                    foreach (var message in alerts.Evaluate(gLive, Settings, DateTimeOffset.UtcNow))
                        tray.ShowBalloonTip(7000, "Gemini App quota running low", message, Forms.ToolTipIcon.Warning);
            }
            ViewModel.Notify();
            UpdateTray();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { ViewModel.Busy = false; ViewModel.Notify(); TrimWorkingSet(); }
    }

    private Task<(UsageSnapshot, string)?> ReadCodexAsync(string settingsExecutable) => Task.Run<(UsageSnapshot, string)?>(async () =>
    {
        UsageSnapshot? snapshot = null;
        var reason = "Codex executable not found. Select codex.exe in Settings.";
        try
        {
            var executable = CodexLocator.Find(settingsExecutable);
            if (executable is not null)
            {
                snapshot = await server.ReadAsync(executable, lifetime.Token);
                reason = snapshot.HasData ? "" : "Codex returned no supported five-hour or weekly quota.";
            }
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) { reason = "Codex quota request timed out."; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or InvalidOperationException or UnauthorizedAccessException)
        { reason = "App-server unavailable. Check Codex sign-in and executable in Settings."; }
        if (snapshot?.HasData == true) return (snapshot, "Codex app-server · current quota reading");
        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        try { snapshot = new LocalCodexSource().Read(codexHome, lifetime.Token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (snapshot ?? UsageSnapshot.Unavailable(DateTimeOffset.UtcNow), snapshot is not null ? $"Local fallback · cached quota. {reason}" : $"N/A · {reason}");
    }, lifetime.Token);

    // Official Antigravity CLI (`agy -p /usage --output-format json`) first (same pattern as Codex),
    // then local Antigravity server, then Google OAuth fallback.
    private Task<(AntigravitySnapshot?, string, bool, string)?> ReadAntigravityAsync() => Task.Run<(AntigravitySnapshot?, string, bool, string)?>(async () =>
    {
        var tokens = tokenStore.Load();
        var signedIn = tokens is not null; var email = tokens?.Email ?? "";
        var agExecutable = Settings.AntigravityExecutable;
        var cliDiag = "";
        try
        {
            var cliPath = AntigravityLocator.FindCli(agExecutable);
            if (cliPath is not null)
            {
                var cliSnap = await agCli.ReadAsync(cliPath, lifetime.Token);
                if (cliSnap.HasData) return (cliSnap with { AccountEmail = cliSnap.AccountEmail ?? (email.Length > 0 ? email : null) }, "Antigravity CLI · current quota reading", signedIn, email);
                cliDiag = "agy CLI returned no quota (run `agy` once to sign in)";
            }
            else cliDiag = "agy CLI not installed";
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) { cliDiag = "agy CLI timed out"; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or InvalidOperationException or UnauthorizedAccessException)
        { cliDiag = "agy CLI error"; }

        var localDiag = "";
        try
        {
            var (local, diag) = await localAntigravity.ReadAsync(lifetime.Token);
            localDiag = diag;
            if (local is not null) return (local with { AccountEmail = local.AccountEmail ?? (email.Length > 0 ? email : null) }, "Antigravity local · running app", signedIn, email);
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested) { }
        string reason;
        if (tokens is not null)
        {
            try
            {
                var cloud = await cloudAntigravity.ReadAsync(tokens, lifetime.Token);
                if (cloud.HasData) return (cloud, "Antigravity cloud · Google sign-in", true, email);
                reason = $"Google returned no quota; {cliDiag}.";
            }
            catch (AntigravityOAuthException error) { reason = error.Message; }
            catch (Exception error) when (error is System.Net.Http.HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
            { reason = "Could not reach Google. Check your connection."; }
        }
        else reason = $"Install agy CLI (`irm https://antigravity.google/cli/install.ps1 | iex`) and sign in once ({cliDiag}; {localDiag}).";
        return ((AntigravitySnapshot?)null, "N/A · " + reason, signedIn, email);
    }, lifetime.Token);

    public async Task<string> SignInAntigravityAsync(string? customClientId, string? customClientSecret)
    {
        details.SuppressAutoHide = true;
        try
        {
            var tokens = await oauth.SignInInteractiveAsync(customClientId, customClientSecret, lifetime.Token);
            ViewModel.AntigravitySignedIn = true; ViewModel.AntigravityEmail = tokens.Email;
            ViewModel.Notify();
            await RefreshAsync(false, true);
            return tokens.Email.Length > 0 ? "Signed in as " + tokens.Email : "Signed in with Google.";
        }
        catch (AntigravityOAuthException error) { return error.Message; }
        catch (Exception error) when (error is System.Net.Http.HttpRequestException or IOException or System.ComponentModel.Win32Exception or OperationCanceledException or System.Security.Cryptography.CryptographicException)
        { return "Sign-in could not finish: " + error.Message; }
        finally { details.SuppressAutoHide = false; }
    }
    public void SignOutAntigravity()
    {
        tokenStore.Delete();
        ViewModel.AntigravitySignedIn = false; ViewModel.AntigravityEmail = "";
        if (ViewModel.AgSnapshot.Source == "Antigravity cloud") ViewModel.AgSnapshot = AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
        ViewModel.Notify(); UpdateTray();
    }
    public bool AntigravitySignedIn => ViewModel.AntigravitySignedIn;
    public string AntigravityEmail => ViewModel.AntigravityEmail;

    public string? AntigravityCliPath => AntigravityLocator.FindCli(Settings.AntigravityExecutable);
    public bool GeminiAppSignedIn => ViewModel.GeminiAppSignedIn;
    public async Task<string> SignInGeminiAppAsync()
    {
        geminiApp.ResetHiddenHost();
        details.SuppressAutoHide = true;
        try
        {
            var window = new GeminiLoginWindow(geminiApp);
            window.ShowDialog();
            ViewModel.GeminiAppSignedIn = geminiApp.IsConnected;
            ViewModel.Notify();
            if (!window.Completed) return geminiApp.IsConnected ? "Gemini App session kept." : "Sign-in closed.";
            if (window.CapturedSnapshot is { HasData: true } captured)
            {
                ViewModel.GeminiAppSnapshot = captured;
                ViewModel.GeminiAppSourceDetail = "Gemini App · current quota reading";
                lastGeminiAttempt = DateTimeOffset.UtcNow;
                ViewModel.Notify(); UpdateTray();
                return "Connected · Gemini App quota updated.";
            }
            for (var waited = 0; ViewModel.Busy && waited < 10000 && !disposed; waited += 150) await Task.Delay(150);
            await RefreshAsync(false, false, true);
            return ViewModel.GeminiAppSnapshot.HasData ? "Connected · Gemini App quota updated." : ViewModel.GeminiAppSourceDetail;
        }
        finally { details.SuppressAutoHide = false; }
    }
    public void SignOutGeminiApp()
    {
        geminiApp.SignOut();
        ViewModel.GeminiAppSignedIn = false;
        ViewModel.GeminiAppSnapshot = UsageSnapshot.Unavailable(DateTimeOffset.UtcNow);
        ViewModel.GeminiAppSourceDetail = "Not signed in · open Settings → Advanced to sign in to Gemini App.";
        ViewModel.Notify(); UpdateTray();
    }

    public void SetActiveProvider(string provider)
    {
        if (provider is not ("Codex" or "GeminiApp" or "Gemini" or "ClaudeGpt" or "Auto")) return;
        if (provider == "Auto" && !Settings.EnableAutoProvider) return;
        focusSwitch.RecordManualSelection(provider);
        var candidate = Settings.Copy(); candidate.ActiveProvider = provider;
        TrySaveSettings(candidate, out _);
    }
    public void SetCardOrder(IReadOnlyList<string> order)
    {
        var normalized = TrackerSettings.NormalizeCardOrder(order);
        if (normalized.SequenceEqual(Settings.CardOrder, StringComparer.Ordinal)) return;
        var candidate = Settings.Copy(); candidate.CardOrder = normalized;
        TrySaveSettings(candidate, out _);
        details.ApplyCardOrder();
    }
    public void CycleProvider(int step = 1)
    {
        var next = Settings.CycleActiveProvider(step, ViewModel.IsProviderReadable);
        if (next != Settings.ActiveProvider) SetActiveProvider(next);
    }

    private void UpdateTray()
    {
        var state = $"{ViewModel.FiveValue}|{ViewModel.WeekValue}|{ViewModel.OverallStatus}|{ViewModel.Status}|{Settings.Theme}|{App.IsDarkTheme(Settings.Theme)}|{Settings.TrayPercentage}|{Settings.TrayQuota}|{ViewModel.FiveStatus}|{ViewModel.WeekStatus}|{ViewModel.ResolvedProvider}|{Settings.MonitorCodex}|{Settings.MonitorGeminiApp}|{Settings.MonitorAntigravity}|{ViewModel.CodexFive.Remaining}{ViewModel.CodexWeek.Remaining}|{ViewModel.AgGeminiFive.Remaining}{ViewModel.AgGeminiWeek.Remaining}{ViewModel.AgClaudeFive.Remaining}{ViewModel.AgClaudeWeek.Remaining}";
        if (state == lastTrayState) return;
        lastTrayState = state;
        var parts = new List<string>();
        if (Settings.MonitorCodex) parts.Add($"CX {ViewModel.CodexFive.Remaining}/{ViewModel.CodexWeek.Remaining}");
        if (Settings.MonitorAntigravity) parts.Add($"AG {PoolPair()}");
        var tip = parts.Count > 1
            ? $"{string.Join(" · ", parts)} · {ViewModel.Status}"
            : $"{ViewModel.CompactModeLabel} · 5h {ViewModel.FiveRemaining} · week {ViewModel.WeekRemaining} · {ViewModel.Status}";
        tray.Text = tip.Length > 63 ? tip[..63] : tip;
        using var bitmap = new Drawing.Bitmap(32, 32);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var disc = new Drawing.SolidBrush(Drawing.Color.FromArgb(22, 32, 42));
        graphics.FillEllipse(disc, 1, 1, 30, 30);
        using var background = new Drawing.Pen(Drawing.Color.FromArgb(100, 120, 135), 3);
        var color = ((SolidColorBrush)ViewModel.OverallBrush).Color;
        using var ring = new Drawing.Pen(Drawing.Color.FromArgb(color.R, color.G, color.B), 4);
        graphics.DrawEllipse(background, 3, 3, 26, 26);
        var values = new[] { ViewModel.Compact.FiveHour, ViewModel.Compact.Weekly }.Where(window => window is not null && !window.HasExpired(DateTimeOffset.UtcNow)).Select(window => window!.RemainingPercent).ToArray();
        var remaining = values.Length > 0 ? values.Min() : 0;
        if (ViewModel.OverallStatus == QuotaStatus.Exhausted) graphics.DrawEllipse(ring, 3, 3, 26, 26);
        else if (remaining > 0) graphics.DrawArc(ring, 3, 3, 26, 26, -90, (float)(remaining * 3.6));
        var label = ViewModel.OverallStatus switch
        {
            QuotaStatus.Exhausted => "0", QuotaStatus.Critical or QuotaStatus.Warning => "!",
            QuotaStatus.Unknown or QuotaStatus.ResetDue or QuotaStatus.Stale => "?", _ => "✓"
        };
        using var font = new Drawing.Font("Segoe UI", 15, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        using var textBrush = new Drawing.SolidBrush(Drawing.Color.White);
        using var format = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
        graphics.DrawString(label, font, textBrush, new Drawing.RectangleF(2, 2, 28, 28), format);
        var handle = bitmap.GetHicon();
        Drawing.Icon next;
        using (var borrowed = Drawing.Icon.FromHandle(handle)) next = (Drawing.Icon)borrowed.Clone();
        DestroyIcon(handle);
        tray.Icon = next; ownedIcon?.Dispose(); ownedIcon = next;
    }
    private string PoolPair()
    {
        var compact = ViewModel.AgSnapshot.ToUsageSnapshot(Settings.AntigravityPool, DateTimeOffset.UtcNow);
        string Pct(QuotaWindow? window) => window is not null && !window.HasExpired(DateTimeOffset.UtcNow) ? $"{window.RemainingPercent:0}%" : "N/A";
        return compact.Weekly is { } week && !week.HasExpired(DateTimeOffset.UtcNow) && week.RemainingPercent <= 0
            ? Pct(week)
            : $"{Pct(compact.FiveHour)}/{Pct(compact.Weekly)}";
    }
    private void UpdateTrayMenu()
    {
        static string Pair(Visibility showFive, WindowView five, WindowView week) =>
            showFive == Visibility.Visible ? $"{five.Remaining} · {week.Remaining}" : week.Remaining;
        trayQuota.ShortcutKeyDisplayString = ViewModel.CodexFive.Remaining;
        trayQuota.Visible = Settings.MonitorCodex && ViewModel.CodexFiveVisibility == Visibility.Visible;
        trayWeek.ShortcutKeyDisplayString = ViewModel.CodexWeek.Remaining;
        trayWeek.Visible = Settings.MonitorCodex;
        trayGeminiApp.ShortcutKeyDisplayString = Pair(ViewModel.GeminiAppFiveVisibility, ViewModel.GeminiAppFive, ViewModel.GeminiAppWeek);
        trayGeminiApp.Visible = Settings.MonitorGeminiApp;
        trayAgGemini.ShortcutKeyDisplayString = Pair(ViewModel.AgGeminiFiveVisibility, ViewModel.AgGeminiFive, ViewModel.AgGeminiWeek);
        trayAgClaude.ShortcutKeyDisplayString = Pair(ViewModel.AgClaudeFiveVisibility, ViewModel.AgClaudeFive, ViewModel.AgClaudeWeek);
        foreach (var item in trayAgItems) item.Visible = Settings.MonitorAntigravity;
        trayProvider.Visible = TrackerSettings.DefaultCardOrder.Count(Settings.IsProviderEnabled) > 1;
        trayProvider.Text = "Compact display: " + (ViewModel.IsAutoMode ? "Auto (lowest)" : ViewModel.CompactModeLabel.Replace("&", "&&"));
        trayFloating.Text = Settings.FloatingWidget ? "Hide floating circle" : "Show floating circle";
        trayEdge.Text = Settings.EdgeBar ? "Hide slim edge bar" : "Show slim edge bar";
        if (tray.ContextMenuStrip is { } menu)
        { menu.BackColor = TrayMenuRenderer.Background; menu.ForeColor = TrayMenuRenderer.Foreground; }
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr handle);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
    private static void TrimWorkingSet()
    {
        try { SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1)); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
    public void ToggleDetails(bool fromEdge = false)
    {
        edgeAnchor = fromEdge;
        if (details.IsVisible) { details.Hide(); return; }
        if ((DateTime.UtcNow - details.LastAutoHiddenUtc).TotalMilliseconds < 280) return;
        ShowDetails();
    }
    public void ToggleEdgeDetails() => ToggleDetails(fromEdge: true);
    public void ShowDetails()
    {
        details.ShowUsagePage();
        PositionPanel(); details.ShowWithFade(); PositionPanel(); details.Activate();
    }
    public void RepositionPanel() { if (details.IsVisible) PositionPanel(); }
    private void PositionPanel()
    {
        var useEdge = edgeWindow.IsValueCreated && edgeBar.IsVisible &&
            (edgeAnchor || !widgetWindow.IsValueCreated || !widget.IsVisible);
        Window anchorWindow = useEdge ? edgeBar : widgetWindow.IsValueCreated ? widget : details;
        var dpi = VisualTreeHelper.GetDpi(anchorWindow);
        var handle = new System.Windows.Interop.WindowInteropHelper(anchorWindow).Handle;
        var screen = handle != IntPtr.Zero ? Forms.Screen.FromHandle(handle) : Forms.Screen.PrimaryScreen!;
        var area = screen.WorkingArea;
        var work = new LayoutRect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
        var anchor = new LayoutRect(anchorWindow.Left, anchorWindow.Top, anchorWindow.Width, anchorWindow.Height);
        if (anchorWindow == details || !anchorWindow.IsVisible) anchor = new LayoutRect(work.Right - 96, work.Bottom - 96, 96, 96);
        var panelWidth = 380d;
        var panelHeight = details.PreferredHeight(Math.Min(panelWidth, work.Width));
        var placement = useEdge
            ? PanelPlacement.FromEdgeBar(work, anchor, Settings.Edge, panelWidth, panelHeight, gap: 6)
            : PanelPlacement.Beside(work, anchor, panelWidth, panelHeight, gap: 6);
        details.Width = placement.Width; details.Height = placement.Height;
        details.Left = placement.Left; details.Top = placement.Top;
    }
    public void ShowSettings() { if (!details.IsVisible) ShowDetails(); details.ShowSettingsPage(); details.Activate(); }
    public void ShowUsagePage() => details.ShowUsagePage();
    public void SaveSettings()
    {
        if (PreferencesNotice.StartsWith("Saved preferences could not", StringComparison.Ordinal))
        { MessageBox.Show(PreferencesNotice, "AI Quota Tracker"); return; }
        try { Settings.Save(settingsPath); ApplyWindowSettings(); ViewModel.Notify(); UpdateTray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show("Settings could not be saved. Check folder access.", "AI Quota Tracker"); }
    }
    public bool TrySaveSettings(TrackerSettings candidate, out string error)
    {
        try { candidate.Save(settingsPath); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { error = "Settings could not be saved. Your edits are still here; check folder access and try again."; return false; }
        var previous = Settings;
        Settings = candidate; ViewModel.Settings = candidate; PreferencesNotice = "";
        focusSwitch.RecordManualSelection(candidate.ActiveProvider);
        ApplyWindowSettings(); ViewModel.Notify(); UpdateTray();
        var needCodex = !previous.MonitorCodex && candidate.MonitorCodex && !ViewModel.Snapshot.HasData;
        var needAg = !previous.MonitorAntigravity && candidate.MonitorAntigravity && !ViewModel.AgSnapshot.HasData;
        var needGemini = !previous.MonitorGeminiApp && candidate.MonitorGeminiApp && geminiApp.IsConnected && !ViewModel.GeminiAppSnapshot.HasData;
        if (needCodex || needAg || needGemini) _ = RefreshAsync(needCodex, needAg, needGemini);
        error = ""; return true;
    }
    private void ApplyWindowSettings()
    {
        App.ApplyTheme(Settings.Theme, Settings);
        GlassWindow.Apply(details, App.IsDarkTheme(Settings.Theme));
        details.ApplyCardOrder();
        if (widgetWindow.IsValueCreated) widget.Ring.InvalidateVisual();
        if (edgeWindow.IsValueCreated) edgeBar.Place();
    }
    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => Application.Current.Dispatcher.BeginInvoke(ApplyWindowSettings);
    private void OnDisplayChanged(object? sender, EventArgs e) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        if (widgetWindow.IsValueCreated) widget.ClampPosition();
        if (edgeWindow.IsValueCreated) edgeBar.Place();
        RepositionPanel();
    });

    public void RenderPreview(string directory, string theme = "Dark")
    {
        Directory.CreateDirectory(directory);
        details.SuppressAutoHide = true;
        Settings.Theme = theme; App.ApplyTheme(theme, Settings);
        Settings.OnlyWhileCodexRunning = false;
        var now = DateTimeOffset.UtcNow;
        ViewModel.Snapshot = new(now, "Preview · synthetic data", new(27, 300, now.AddHours(3)), new(58, 10080, now.AddDays(3)));
        ViewModel.GeminiAppSnapshot = new(now, "Preview · synthetic data", new(18, 300, now.AddHours(4)), new(40, 10080, now.AddDays(5)));
        ViewModel.GeminiAppSourceDetail = "PREVIEW · synthetic quota for layout verification";
        ViewModel.AgSnapshot = new(now, "Preview · synthetic data", new[]
        {
            new AntigravityPoolSnapshot(AntigravityPools.Gemini, "Gemini Models", new(20, 300, now.AddHours(2)), new(35, 10080, now.AddDays(4))),
            new AntigravityPoolSnapshot(AntigravityPools.ClaudeGpt, "Claude & GPT", new(55, 300, now.AddHours(3)), new(28, 10080, now.AddDays(5)))
        }, "you@example.com", "Pro");
        ViewModel.AntigravitySourceDetail = "PREVIEW · synthetic quota for layout verification";
        ViewModel.SourceDetail = "PREVIEW · synthetic quota for layout verification";
        ViewModel.Notify(); widget.Show(); ShowDetails();
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            void Capture(string name, Window target, double scale = 1)
            {
                target.UpdateLayout();
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(target.ActualWidth * scale), (int)Math.Ceiling(target.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                image.Render(target);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(directory, name + ".png")); encoder.Save(file);
            }
            Capture("widget", widget, 4); Capture("details", details);
            widget.SetFlipped(true); Capture("widget-back", widget, 4); widget.SetFlipped(false);
            if (((ScrollViewer)details.FindName("UsageScroll")).ScrollableHeight > 1 && details.Height < 700)
                throw new InvalidOperationException("Details panel should fit without a scrollbar.");
            PreviewScene.Save(Path.Combine(directory, "widget-context.png"), widget, false);
            PreviewScene.Save(Path.Combine(directory, "details-context.png"), details, true);
            foreach (var edge in new[] { "Top", "Left", "Right" }) { Settings.Edge = edge; edgeBar.Place(); edgeBar.Show(); edgeBar.Place(); Capture("edge-" + edge, edgeBar, 4); }
            edgeBar.Hide(); Settings.Edge = "Top";
            var windowCount = Application.Current.Windows.Count;
            details.ShowSettingsPage(); Capture("settings", details);
            var original = Settings;
            var candidate = original.Copy(); candidate.WarningPercent = 44;
            var blockedSave = settingsPath + ".tmp";
            Directory.CreateDirectory(blockedSave);
            try
            {
                if (TrySaveSettings(candidate, out _) || !ReferenceEquals(Settings, original) || !details.IsSettingsPage)
                    throw new InvalidOperationException("A failed save must preserve settings and navigation.");
            }
            finally { Directory.Delete(blockedSave); }
            var page = (SettingsPage)details.SettingsHost.Content;
            var sections = (TabControl)page.FindName("Sections");
            for (var section = 0; section < sections.Items.Count; section++)
            {
                sections.SelectedIndex = section;
                details.UpdateLayout(); RepositionPanel(); details.UpdateLayout();
                Capture("settings-section-" + section, details);
                if (((ScrollViewer)page.FindName("SettingsScroll")).ScrollableHeight > 1 && details.Height < 700)
                    throw new InvalidOperationException("Settings section should fit without scrolling.");
            }
            sections.SelectedIndex = 1;
            var checkbox = (CheckBox)page.FindName("Floating");
            checkbox.IsChecked = !original.FloatingWidget;
            checkbox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (TrackerSettings.Load(settingsPath).FloatingWidget != checkbox.IsChecked)
                throw new InvalidOperationException("Display change was not automatically persisted.");
            foreach (var (control, resource) in new[] { ("CircleTransparency", "CircleGlassBrush"), ("EdgeTransparency", "EdgeGlassBrush"), ("PanelTransparency", "GlassBrush") })
            {
                ((Slider)page.FindName(control)).Value = 64;
                var saved = TrackerSettings.Load(settingsPath);
                if (saved.CircleTransparency != Settings.CircleTransparency || saved.EdgeTransparency != Settings.EdgeTransparency || saved.PanelTransparency != Settings.PanelTransparency ||
                    ((SolidColorBrush)Application.Current.Resources[resource]).Color.A != 92 ||
                    ((SolidColorBrush)Application.Current.Resources["TextBrush"]).Color.A != 255)
                    throw new InvalidOperationException("Transparency must preview live, preserve text, and save immediately.");
            }
            Capture("settings-transparency", details);
            if (!TrySaveSettings(original, out _)) throw new InvalidOperationException("Preview settings could not be restored.");
            if (!details.IsSettingsPage || Application.Current.Windows.Count != windowCount)
                throw new InvalidOperationException("Settings must replace usage inside the same window.");
            details.ShowUsagePage();
            if (details.IsSettingsPage) throw new InvalidOperationException("Back navigation failed.");
            foreach (var (name, used) in new[] { ("warning", 78d), ("critical", 94d), ("exhausted", 100d) })
            {
                ViewModel.Snapshot = new(now, "Preview · synthetic data", new(used, 300, now.AddHours(2)), new(16, 10080, now.AddDays(6)));
                ViewModel.Notify(); Capture("widget-" + name, widget); Capture("details-" + name, details);
            }
            UpdateTray(); UpdateTrayMenu();
            var fresh = ViewModel.Snapshot;
            ViewModel.Snapshot = fresh with { ObservedAt = now.AddMinutes(-5), FiveHour = new(27, 300, now.AddHours(2)) };
            ViewModel.Notify(); Capture("widget-stale", widget);
            ViewModel.Snapshot = fresh; ViewModel.Notify();
            foreach (var (suffix, provider) in new[] { ("codex", "Codex"), ("gemini-app", "GeminiApp"), ("ag-gemini", "Gemini"), ("ag-claude", "ClaudeGpt") })
            {
                Settings.ActiveProvider = provider; ViewModel.Notify();
                Capture("widget-" + suffix, widget, 4);
            }
            Settings.ActiveProvider = "Gemini"; ViewModel.Notify();
            Capture("widget-antigravity", widget);
            Settings.Edge = "Top"; edgeBar.Place(); edgeBar.Show(); edgeBar.Place(); Capture("edge-Top-antigravity", edgeBar, 4); edgeBar.Hide();
            Capture("details-antigravity", details);
            Settings.ActiveProvider = "Codex"; ViewModel.Notify();
            if (tray.ContextMenuStrip is { } menu)
            {
                // Exercise the widest quota string before capturing the actual native menu.
                trayQuota.ShortcutKeyDisplayString = "100%";
                trayWeek.ShortcutKeyDisplayString = "100%";
                trayGeminiApp.ShortcutKeyDisplayString = "100% · 100%";
                trayAgGemini.ShortcutKeyDisplayString = "100% · 100%";
                trayAgClaude.ShortcutKeyDisplayString = "100% · 100%";
                menu.CreateControl(); menu.Size = menu.GetPreferredSize(Drawing.Size.Empty);
                menu.PerformLayout();
                foreach (Forms.ToolStripItem item in menu.Items)
                    if (item.Bounds.Right > menu.ClientSize.Width || item.Bounds.Left < 0)
                        throw new InvalidOperationException("Tray menu item extends beyond the visible menu.");
                using var bitmap = new Drawing.Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(bitmap, new Drawing.Rectangle(Drawing.Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(directory, "tray-menu.png"), Drawing.Imaging.ImageFormat.Png);
            }
            using (var iconBitmap = ownedIcon?.ToBitmap())
                iconBitmap?.Save(Path.Combine(directory, "tray-icon.png"), Drawing.Imaging.ImageFormat.Png);
            Application.Current.Shutdown();
        }, DispatcherPriority.ApplicationIdle);
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true; lifetime.Cancel(); timer.Stop(); focusTimer.Stop(); geminiApp.Dispose();
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged; SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); ownedIcon?.Dispose();
    }
}
