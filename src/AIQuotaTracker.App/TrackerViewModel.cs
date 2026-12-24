using System.ComponentModel;

namespace AIQuotaTracker.App;

// One quota window as the details panel shows it.
public sealed class WindowView
{
    public string Remaining { get; init; } = "N/A";
    public double Value { get; init; }
    public Brush Brush { get; init; } = Brushes.Gray;
    public Brush TrackBrush { get; init; } = Brushes.Gray;
    public string Reset { get; init; } = "Reset time unavailable";
    public string ResetDate { get; init; } = "Reset date unavailable";
    public QuotaStatus Status { get; init; }
}

public sealed class TrackerViewModel : INotifyPropertyChanged
{
    // Codex reading (property name kept for existing callers and tests).
    public UsageSnapshot Snapshot { get; set; } = UsageSnapshot.Unavailable(DateTimeOffset.UtcNow);
    public UsageSnapshot GeminiAppSnapshot { get; set; } = UsageSnapshot.Unavailable(DateTimeOffset.UtcNow);
    public AntigravitySnapshot AgSnapshot { get; set; } = AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
    public string SourceDetail { get; set; } = "Connecting to Codex…";
    public string GeminiAppSourceDetail { get; set; } = "Not signed in · open Settings → Advanced to sign in to Gemini App.";
    public bool GeminiAppSignedIn { get; set; }
    public string AntigravitySourceDetail { get; set; } = "Checking Antigravity…";
    public string AntigravityEmail { get; set; } = "";
    public bool AntigravitySignedIn { get; set; }
    public bool Busy { get; set; }
    public bool CodexRunning { get; set; }
    public bool GeminiRunning { get; set; }
    public bool AntigravityRunning { get; set; }
    public TrackerSettings Settings { get; set; } = new();

    private DateTimeOffset Now => DateTimeOffset.UtcNow;
    private bool Valid(QuotaWindow? window) => window is not null && !window.HasExpired(Now);
    private static Brush Resource(string key) => (Brush)Application.Current.FindResource(key);

    // ----- Which provider the compact displays (circle, edge bar, tray) show -----
    private int EnabledProviderCount => TrackerSettings.DefaultCardOrder.Count(Settings.IsProviderEnabled);
    public bool IsAutoMode => Settings.EnableAutoProvider && Settings.ActiveProvider == "Auto" && EnabledProviderCount > 1;
    public string ResolvedProvider
    {
        get
        {
            if (IsAutoMode)
            {
                var now = Now;
                var candidates = new List<(string Id, UsageSnapshot Snapshot)>();
                foreach (var id in TrackerSettings.NormalizeCardOrder(Settings.CardOrder))
                    if (Settings.IsProviderEnabled(id)) candidates.Add((id, SnapshotFor(id, now)));
                if (candidates.Count == 0) candidates.Add(("Codex", Snapshot));
                return TrackerSettings.SelectLowestProvider(candidates, now);
            }
            if (Settings.IsProviderEnabled(Settings.ActiveProvider)) return Settings.ActiveProvider;
            return TrackerSettings.NormalizeCardOrder(Settings.CardOrder).FirstOrDefault(Settings.IsProviderEnabled) ?? "Codex";
        }
    }
    private UsageSnapshot SnapshotFor(string id, DateTimeOffset now) => id switch
    {
        "GeminiApp" => GeminiAppSnapshot,
        "Gemini" => AgSnapshot.ToUsageSnapshot("Gemini", now),
        "ClaudeGpt" => AgSnapshot.ToUsageSnapshot("ClaudeGpt", now),
        _ => Snapshot
    };
    public UsageSnapshot Compact => SnapshotFor(ResolvedProvider, Now);
    public bool IsProviderReadable(string id) => id switch
    {
        "GeminiApp" => GeminiAppSnapshot.HasData,
        "Gemini" => AgSnapshot.Pool(AntigravityPools.Gemini)?.HasData == true,
        "ClaudeGpt" => AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.HasData == true,
        _ => Snapshot.HasData
    };
    private static readonly Geometry CodexPath = FreezeGeometry("F0 M 8,1 L 14.06,4.5 L 14.06,11.5 L 8,15 L 1.94,11.5 L 1.94,4.5 Z M 8,3.4 L 11.98,5.7 L 11.98,10.3 L 8,12.6 L 4.02,10.3 L 4.02,5.7 Z");
    private static readonly Geometry GeminiAppPath = FreezeGeometry("M 8,0.8 C 8.4,5.4 10.6,7.6 15.2,8 C 10.6,8.4 8.4,10.6 8,15.2 C 7.6,10.6 5.4,8.4 0.8,8 C 5.4,7.6 7.6,5.4 8,0.8 Z");
    private static readonly Geometry AgGeminiPath = FreezeGeometry("M 8,1.2 L 14.8,14.2 L 11.9,14.2 L 8,6.6 L 4.1,14.2 L 1.2,14.2 Z M 8,10.8 A 1.5,1.5 0 1 0 8,13.8 A 1.5,1.5 0 1 0 8,10.8 Z");
    private static readonly Geometry AgClaudePath = FreezeGeometry("M 8,0.8 L 9.3,5.75 L 14.24,4.4 L 10.6,8 L 14.24,11.6 L 9.3,10.25 L 8,15.2 L 6.7,10.25 L 1.76,11.6 L 5.4,8 L 1.76,4.4 L 6.7,5.75 Z");
    private static Geometry FreezeGeometry(string path) { var g = Geometry.Parse(path); g.Freeze(); return g; }

    public Geometry CodexGlyph => CodexPath;
    public Geometry GeminiAppGlyph => GeminiAppPath;
    public Geometry AgGeminiGlyph => AgGeminiPath;
    public Geometry AgClaudeGlyph => AgClaudePath;
    public Brush CodexGlyphBrush => Resource("ProviderCodexBrush");
    public Brush GeminiAppGlyphBrush => Resource("ProviderGeminiAppBrush");
    public Brush AgGeminiGlyphBrush => Resource("ProviderAgGeminiBrush");
    public Brush AgClaudeGlyphBrush => Resource("ProviderAgClaudeBrush");

    public string CompactProviderBadge => ResolvedProvider switch { "GeminiApp" => "GA", "Gemini" => "GM", "ClaudeGpt" => "CL", _ => "CX" };
    public string CompactProviderTooltip => ResolvedProvider switch { "GeminiApp" => "Gemini App", "Gemini" => "Antigravity · Gemini", "ClaudeGpt" => "Antigravity · Claude & GPT", _ => "Codex" };
    public string EdgeBarTooltip
    {
        get
        {
            var quota = CompactFiveVisibility == Visibility.Visible
                ? $"5h {FiveRemaining} ({FiveResetCompact}) · Weekly {WeekRemaining} ({WeekResetCompact})"
                : $"Weekly {WeekRemaining} ({WeekResetCompact})";
            return $"{PanelModeLabel} · {quota}\nScroll to switch · Click for details · Drag to snap";
        }
    }
    public string CompactModeLabel => ResolvedProvider switch { "GeminiApp" => "Gemini App", "Gemini" => "AG Gemini", "ClaudeGpt" => "Claude & GPT", _ => "Codex" };
    public string PanelModeLabel => IsAutoMode ? $"Auto · {CompactModeLabel}" : CompactModeLabel;
    public string BackModeLabel => IsAutoMode ? "Auto · " + (ResolvedProvider switch { "GeminiApp" => "Gemini", "Gemini" => "AG", "ClaudeGpt" => "Claude", _ => "Codex" }) : CompactModeLabel;
    public Geometry ProviderGlyph => ResolvedProvider switch { "GeminiApp" => GeminiAppPath, "Gemini" => AgGeminiPath, "ClaudeGpt" => AgClaudePath, _ => CodexPath };
    public Brush ProviderGlyphBrush => Resource(ResolvedProvider switch { "GeminiApp" => "ProviderGeminiAppBrush", "Gemini" => "ProviderAgGeminiBrush", "ClaudeGpt" => "ProviderAgClaudeBrush", _ => "ProviderCodexBrush" });
    public string ActiveProviderChoice => ResolvedProvider;
    public Visibility SwitcherVisibility => EnabledProviderCount > 1 ? Visibility.Visible : Visibility.Collapsed;
    private Brush CardBorderFor(string id) => SwitcherVisibility == Visibility.Visible && ResolvedProvider == id ? Resource("ActiveCardBorderBrush") : Resource("BorderBrush");
    public Brush CodexCardBorder => CardBorderFor("Codex");
    public Brush GeminiAppCardBorder => CardBorderFor("GeminiApp");
    public Brush AgGeminiCardBorder => CardBorderFor("Gemini");
    public Brush AgClaudeCardBorder => CardBorderFor("ClaudeGpt");

    // ----- Compact displays -----
    private bool IsWeeklyExhausted(QuotaWindow? week) => Valid(week) && week!.RemainingPercent <= 0;
    private QuotaWindow? EffectiveFive(QuotaWindow? five, QuotaWindow? week) => IsWeeklyExhausted(week) ? null : five;
    private Visibility FiveVisibilityFor(QuotaWindow? five, QuotaWindow? week) => !IsWeeklyExhausted(week) && (five is not null || week is null) ? Visibility.Visible : Visibility.Collapsed;
    private QuotaWindow? CompactFive => EffectiveFive(Compact.FiveHour, Compact.Weekly);
    public Visibility CompactFiveVisibility => FiveVisibilityFor(Compact.FiveHour, Compact.Weekly);
    public QuotaStatus FiveStatus => QuotaStatusPolicy.Evaluate(CompactFive, Compact.IsStale(Now), Settings, Now);
    public QuotaStatus WeekStatus => QuotaStatusPolicy.Evaluate(Compact.Weekly, Compact.IsStale(Now), Settings, Now);
    public QuotaStatus OverallStatus => (QuotaStatus)Math.Max((int)FiveStatus, (int)WeekStatus);
    public Brush FiveBrush => StatusBrush(FiveStatus, "AccentBrush");
    public Brush WeekBrush => StatusBrush(WeekStatus, "WeekBrush");
    public Brush EdgeFiveBrush => StatusBrush(FiveStatus, "EdgeFiveAccent");
    public Brush EdgeWeekBrush => StatusBrush(WeekStatus, "EdgeWeekAccent");
    public Brush OverallBrush => StatusBrush(OverallStatus, "AccentBrush");
    public bool FiveExhausted => FiveStatus == QuotaStatus.Exhausted;
    public bool WeekExhausted => WeekStatus == QuotaStatus.Exhausted;
    public bool FiveStale => FiveStatus == QuotaStatus.Stale;
    public bool WeekStale => WeekStatus == QuotaStatus.Stale;
    public Brush FiveTrackBrush => FiveExhausted ? FiveBrush : Resource("TrackBrush");
    public Brush WeekTrackBrush => WeekExhausted ? WeekBrush : Resource("TrackBrush");
    public string WidgetStatus => OverallStatus switch
    {
        QuotaStatus.Exhausted => "EMPTY", QuotaStatus.Critical => "CRITICAL", QuotaStatus.Warning => "LOW",
        QuotaStatus.ResetDue => "RESET", QuotaStatus.Stale => "STALE", _ => Status
    };
    public string WarningText => string.Join("\n", new[] { WarningFor("5-hour", FiveStatus, CompactFive), WarningFor("Weekly", WeekStatus, Compact.Weekly) }.Where(value => value.Length > 0));
    public Visibility WarningVisibility => WarningText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public bool CanRefresh => !Busy;
    private static string WarningFor(string label, QuotaStatus status, QuotaWindow? quota) => status switch
    {
        QuotaStatus.Exhausted => $"{label} quota exhausted · waiting for reset",
        QuotaStatus.Critical => $"{label} quota critical · {quota!.RemainingPercent:0}% remaining",
        QuotaStatus.Warning => $"{label} quota low · {quota!.RemainingPercent:0}% remaining",
        QuotaStatus.ResetDue => $"{label} reset due · checking for fresh quota", _ => ""
    };
    private static Brush StatusBrush(QuotaStatus status, string healthy) => Resource(status switch
    {
        QuotaStatus.Exhausted or QuotaStatus.Critical => "CriticalBrush",
        QuotaStatus.Warning => "WarningBrush",
        QuotaStatus.Unknown or QuotaStatus.Stale or QuotaStatus.ResetDue => "MutedBrush", _ => healthy
    });
    public string FiveRemaining => Valid(CompactFive) ? $"{CompactFive!.RemainingPercent:0}%" : "N/A";
    public string WeekRemaining => Valid(Compact.Weekly) ? $"{Compact.Weekly!.RemainingPercent:0}%" : "N/A";
    public string FiveCompact => FiveRemaining.TrimEnd('%');
    public string WeekCompact => WeekRemaining.TrimEnd('%');
    public string FiveUnit => Valid(CompactFive) ? "%" : "";
    public string WeekUnit => Valid(Compact.Weekly) ? "%" : "";
    public double FiveValue => Valid(CompactFive) ? CompactFive!.RemainingPercent : 0;
    public double WeekValue => Valid(Compact.Weekly) ? Compact.Weekly!.RemainingPercent : 0;
    public string FiveReset => CompactFive?.Countdown(Now) ?? "Reset time unavailable";
    public string WeekReset => Compact.Weekly?.Countdown(Now) ?? "Reset time unavailable";
    public string FiveResetCompact => ShortCountdown(CompactFive);
    public string WeekResetCompact => ShortCountdown(Compact.Weekly);
    private string ShortCountdown(QuotaWindow? window)
    {
        if (window?.ResetsAt is not { } reset) return "—";
        var delta = reset - Now;
        if (delta <= TimeSpan.Zero) return "Reset";
        if (delta.TotalMinutes < 1) return "<1m";
        return delta.TotalDays >= 1 ? $"{(int)delta.TotalDays}d {delta.Hours}h" : $"{(int)delta.TotalHours}h {delta.Minutes}m";
    }
    public string Status => StatusFor(Compact);
    private string StatusFor(UsageSnapshot snapshot) => !snapshot.HasData ? "N/A" : snapshot.Source.StartsWith("Preview", StringComparison.Ordinal) ? "DEMO"
        : snapshot.IsStale(Now) ? "STALE" : snapshot.FiveHour?.HasExpired(Now) == true || snapshot.Weekly?.HasExpired(Now) == true ? "RESET DUE"
        : snapshot.Source is "Codex app-server" or "Gemini App" or "Antigravity CLI" or "Antigravity local" ? "LIVE" : snapshot.Source == "Antigravity cloud" ? "CLOUD" : "LOCAL";
    public string LastUpdated => LastUpdatedFor(Compact);
    private string LastUpdatedFor(UsageSnapshot snapshot) => !snapshot.HasData ? "No quota reading yet"
        : $"Last reading {snapshot.ObservedAt.ToLocalTime():ddd HH:mm:ss} · {(int)Math.Max(0, (Now - snapshot.ObservedAt).TotalMinutes)}m ago";
    public string Connection => CodexRunning ? "Codex is running" : "Codex is not running";
    public string RefreshLabel => Busy ? "Updating…" : "Refresh";
    public bool AnyRunning => (Settings.MonitorCodex && CodexRunning) || (Settings.MonitorGeminiApp && GeminiRunning) || (Settings.MonitorAntigravity && AntigravityRunning);

    // ----- Details panel: Codex -----
    private WindowView View(QuotaWindow? window, bool stale, string healthy)
    {
        var status = QuotaStatusPolicy.Evaluate(window, stale, Settings, Now);
        var brush = StatusBrush(status, healthy);
        return new WindowView
        {
            Remaining = Valid(window) ? $"{window!.RemainingPercent:0}%" : "N/A",
            Value = Valid(window) ? window!.RemainingPercent : 0,
            Brush = brush,
            TrackBrush = status == QuotaStatus.Exhausted ? brush : Resource("TrackBrush"),
            Reset = window?.Countdown(Now) ?? "Reset time unavailable",
            ResetDate = window?.ResetDateTime() ?? "Reset date unavailable",
            Status = status
        };
    }
    private QuotaWindow? EffectiveCodexFive => EffectiveFive(Snapshot.FiveHour, Snapshot.Weekly);
    public Visibility CodexCardVisibility => Settings.MonitorCodex && Snapshot.HasData ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CodexFiveVisibility => FiveVisibilityFor(Snapshot.FiveHour, Snapshot.Weekly);
    public WindowView CodexFive => View(EffectiveCodexFive, Snapshot.IsStale(Now), "AccentBrush");
    public WindowView CodexWeek => View(Snapshot.Weekly, Snapshot.IsStale(Now), "WeekBrush");
    public string CodexStatus => StatusFor(Snapshot);
    public string CodexLastUpdated => LastUpdatedFor(Snapshot);
    public Brush CodexStatusBrush => StatusBrush((QuotaStatus)Math.Max((int)CodexFive.Status, (int)CodexWeek.Status), "AccentBrush");
    public string CodexWarningText => string.Join("\n", new[] { WarningFor("5-hour", CodexFive.Status, EffectiveCodexFive), WarningFor("Weekly", CodexWeek.Status, Snapshot.Weekly) }.Where(value => value.Length > 0));
    public Visibility CodexWarningVisibility => CodexWarningText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    // ----- Details panel: Gemini App -----
    public Visibility GeminiAppVisibility => Settings.MonitorGeminiApp && GeminiAppSnapshot.HasData ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GeminiAppFiveVisibility => FiveVisibilityFor(GeminiAppSnapshot.FiveHour, GeminiAppSnapshot.Weekly);
    public WindowView GeminiAppFive => View(EffectiveFive(GeminiAppSnapshot.FiveHour, GeminiAppSnapshot.Weekly), GeminiAppSnapshot.IsStale(Now), "AccentBrush");
    public WindowView GeminiAppWeek => View(GeminiAppSnapshot.Weekly, GeminiAppSnapshot.IsStale(Now), "WeekBrush");
    public string GeminiAppStatus => !GeminiAppSnapshot.HasData ? (GeminiAppSignedIn ? "N/A" : "SIGN IN") : StatusFor(GeminiAppSnapshot);
    public string? GeminiAppStatusTooltip => GeminiAppSignedIn ? null : "Click to sign in to Gemini App";
    public string GeminiAppLastUpdated => LastUpdatedFor(GeminiAppSnapshot);
    public Brush GeminiAppStatusBrush => StatusBrush(GeminiAppSnapshot.HasData ? (QuotaStatus)Math.Max((int)GeminiAppFive.Status, (int)GeminiAppWeek.Status) : QuotaStatus.Unknown, "AccentBrush");

    // ----- Details panel: Antigravity -----
    public Visibility AntigravityVisibility => Settings.MonitorAntigravity ? Visibility.Visible : Visibility.Collapsed;
    private bool AgStale => AgSnapshot.IsStale(Now);
    private WindowView AgView(string pool, bool five)
    {
        var p = AgSnapshot.Pool(pool);
        var window = five ? EffectiveFive(p?.FiveHour, p?.Weekly) : p?.Weekly;
        return View(window, AgStale, five ? "AccentBrush" : "WeekBrush");
    }
    public Visibility AgGeminiFiveVisibility => FiveVisibilityFor(AgSnapshot.Pool(AntigravityPools.Gemini)?.FiveHour, AgSnapshot.Pool(AntigravityPools.Gemini)?.Weekly);
    public Visibility AgClaudeFiveVisibility => FiveVisibilityFor(AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.FiveHour, AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.Weekly);
    public WindowView AgGeminiFive => AgView(AntigravityPools.Gemini, true);
    public WindowView AgGeminiWeek => AgView(AntigravityPools.Gemini, false);
    public WindowView AgClaudeFive => AgView(AntigravityPools.ClaudeGpt, true);
    public WindowView AgClaudeWeek => AgView(AntigravityPools.ClaudeGpt, false);
    private QuotaStatus AgWorst => (QuotaStatus)new[] { AgGeminiFive, AgGeminiWeek, AgClaudeFive, AgClaudeWeek }.Max(view => (int)view.Status);
    public string AgStatus => !AgSnapshot.HasData ? (AntigravitySignedIn || AntigravityRunning ? "N/A" : "NOT CONNECTED") : AgSnapshot.Source.StartsWith("Preview", StringComparison.Ordinal) ? "DEMO"
        : AgStale ? "STALE" : AgSnapshot.Pools.Any(pool => EffectiveFive(pool.FiveHour, pool.Weekly)?.HasExpired(Now) == true || pool.Weekly?.HasExpired(Now) == true) ? "RESET DUE"
        : AgSnapshot.Source is "Antigravity CLI" or "Antigravity local" ? "LIVE" : AgSnapshot.Source == "Antigravity cloud" ? "CLOUD" : "LOCAL";
    public Brush AgStatusBrush => StatusBrush(AgSnapshot.HasData ? AgWorst : QuotaStatus.Unknown, "AccentBrush");
    public Brush AgGeminiStatusBrush => StatusBrush(AgSnapshot.Pool(AntigravityPools.Gemini)?.HasData == true ? (QuotaStatus)Math.Max((int)AgGeminiFive.Status, (int)AgGeminiWeek.Status) : QuotaStatus.Unknown, "AccentBrush");
    public Brush AgClaudeStatusBrush => StatusBrush(AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.HasData == true ? (QuotaStatus)Math.Max((int)AgClaudeFive.Status, (int)AgClaudeWeek.Status) : QuotaStatus.Unknown, "AccentBrush");
    public string AgLastUpdated => !AgSnapshot.HasData ? "No quota reading yet"
        : $"Last reading {AgSnapshot.ObservedAt.ToLocalTime():ddd HH:mm:ss} · {(int)Math.Max(0, (Now - AgSnapshot.ObservedAt).TotalMinutes)}m ago";
    public string AgSourceDetail => AntigravitySourceDetail;
    public string AgPlanLine => string.Join(" · ", new[] { AgSnapshot.AccountEmail, AgSnapshot.PlanName }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public Visibility AgPlanVisibility => AgPlanLine.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string AgWarningText => string.Join("\n", new[]
    {
        WarningFor("Gemini 5-hour", AgGeminiFive.Status, EffectiveFive(AgSnapshot.Pool(AntigravityPools.Gemini)?.FiveHour, AgSnapshot.Pool(AntigravityPools.Gemini)?.Weekly)),
        WarningFor("Gemini weekly", AgGeminiWeek.Status, AgSnapshot.Pool(AntigravityPools.Gemini)?.Weekly),
        WarningFor("Claude & GPT 5-hour", AgClaudeFive.Status, EffectiveFive(AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.FiveHour, AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.Weekly)),
        WarningFor("Claude & GPT weekly", AgClaudeWeek.Status, AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.Weekly)
    }.Where(value => value.Length > 0));
    public Visibility AgWarningVisibility => AgWarningText.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AgGeminiCardVisibility => Settings.MonitorAntigravity && AgSnapshot.Pool(AntigravityPools.Gemini)?.HasData == true ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AgClaudeCardVisibility => Settings.MonitorAntigravity && AgSnapshot.Pool(AntigravityPools.ClaudeGpt)?.HasData == true ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyQuotaVisibility => CodexCardVisibility == Visibility.Collapsed && GeminiAppVisibility == Visibility.Collapsed && AgGeminiCardVisibility == Visibility.Collapsed && AgClaudeCardVisibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed;
    public string EmptyQuotaTitle => Busy ? "Reading quota…" : "No readable quota yet";
    public string EmptyQuotaDetail => Busy ? "Checking enabled providers for live quota." : "Open a signed-in provider, sign in via Settings, or click ↻ to retry.";
    public Visibility GeminiPoolVisibility => AgSnapshot.Pool(AntigravityPools.Gemini) is null && AgSnapshot.HasData ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ClaudePoolVisibility => AgSnapshot.Pool(AntigravityPools.ClaudeGpt) is null && AgSnapshot.HasData ? Visibility.Collapsed : Visibility.Visible;

    // Cheap change detector so the panel only rebinds when something visible changed.
    public string DetailsState => string.Join("|", FiveReset, WeekReset, LastUpdated, Status, CodexLastUpdated, GeminiAppLastUpdated, GeminiAppStatus, AgLastUpdated, AgStatus,
        GeminiAppFive.Reset, GeminiAppWeek.Reset, AgGeminiFive.Reset, AgGeminiWeek.Reset, AgClaudeFive.Reset, AgClaudeWeek.Reset,
        CompactFiveVisibility, CodexFiveVisibility, GeminiAppFiveVisibility, AgGeminiFiveVisibility, AgClaudeFiveVisibility,
        Snapshot.HasData, GeminiAppSnapshot.HasData, AgSnapshot.HasData, Busy, string.Join(",", Settings.CardOrder),
        Settings.ActiveProvider, ResolvedProvider, Settings.MonitorCodex, Settings.EnableAutoProvider, CodexRunning, GeminiRunning, AntigravityRunning);

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
