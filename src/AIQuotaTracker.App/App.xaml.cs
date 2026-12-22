using Microsoft.Win32;

namespace AIQuotaTracker.App;

public partial class App : Application
{
    private Mutex? instance;
    private TrackerController? controller;
    private StartupWatcher? watcher;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--enable-startup"))
        {
            try { StartupRegistration.SetEnabled(true); Shutdown(0); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Shutdown(1); }
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "--render-preview")
        {
            Directory.CreateDirectory(e.Args[1]);
            DispatcherUnhandledException += (_, error) =>
            {
                File.WriteAllText(Path.Combine(e.Args[1], "preview-error.txt"), error.Exception.ToString());
                error.Handled = true; Shutdown(1);
            };
        }
        var watchMode = e.Args.Contains("--watch") || e.Args.Contains("--watch-codex");
        var preview = e.Args.Length >= 2 && e.Args[0] == "--render-preview";
        if (!preview)
        {
            instance = new Mutex(true, watchMode ? @"Local\AIQuotaTracker.Watcher" : @"Local\AIQuotaTracker", out var created);
            if (!created) { Shutdown(); return; }
        }
        if (watchMode) { watcher = new StartupWatcher(); return; }
        try
        {
            controller = new TrackerController(preview ? Path.Combine(Path.GetFullPath(e.Args[1]), "preview-data") : null);
            if (e.Args.Length == 2 && e.Args[0] == "--settings-report")
                File.WriteAllText(e.Args[1], System.Text.Json.JsonSerializer.Serialize(controller.Settings));
            if (preview) controller.RenderPreview(Path.GetFullPath(e.Args[1]), e.Args.Length >= 3 ? e.Args[2] : "Dark");
            else
            {
                controller.Start();
                if (StartupRegistration.IsEnabled) StartupRegistration.EnsureWatcher();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (e.Args.Length >= 2 && e.Args[0] == "--render-preview")
            {
                File.WriteAllText(Path.Combine(e.Args[1], "preview-error.txt"), exception.ToString());
                Shutdown(1); return;
            }
            MessageBox.Show("The tracker cannot access its local settings. Check access to %LOCALAPPDATA%\\AIQuotaTracker.", "AI Quota Tracker");
            Shutdown(1);
        }
    }

    public static bool IsDarkTheme(string choice) => choice == "Dark" ||
        (choice == "System" && (int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0);

    public static void ApplyTheme(string choice, TrackerSettings? settings = null)
    {
        var dark = IsDarkTheme(choice);
        var palette = dark
            ? new[] { "#00111820", "#99131A22", "#E618212B", "#CC1E2934", "#D918222C", "#C22B3946", "#FFF1F5F8", "#FF9AAAB8", "#3D8FA3B2", "#476C7F8E", "#FF4EC5A2", "#FF091D18", "#FF93A5E6", "#FFE89F61" }
            : new[] { "#00F5F9FC", "#99F2F5F8", "#F7FFFFFF", "#CCFFFFFF", "#F2F4F8FB", "#E6E3ECF1", "#FF162530", "#FF586C7B", "#385E7485", "#3B667D8E", "#FF167B66", "#FFFFFFFF", "#FF4D5BA8", "#FFB85A18" };
        var keys = new[] { "BackgroundBrush", "GlassBrush", "GlassStrongBrush", "CardBrush", "InputBrush", "ButtonHoverBrush", "TextBrush", "MutedBrush", "BorderBrush", "TrackBrush", "AccentBrush", "AccentTextBrush", "WeekBrush", "DangerBrush" };
        for (var i = 0; i < keys.Length; i++) Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[i]));
        Current.Resources["ActiveCardBorderBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#994EC5A2" : "#A6167B66"));
        Current.Resources["WarningBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FFE4A955" : "#FF995A10"));
        Current.Resources["CriticalBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FFE36D82" : "#FFB22442"));
        Current.Resources["EdgeGlassBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#40131A22" : "#40FFFFFF"));
        Current.Resources["EdgeFiveAccent"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FF6CBBA5" : "#FF2F7868"));
        Current.Resources["EdgeWeekAccent"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FF9CA3CF" : "#FF5F689C"));
        Current.Resources["ProviderCodexBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FFCFDCE6" : "#FF2B4150"));
        Current.Resources["ProviderGeminiAppBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FF74B4F0" : "#FF256BC8"));
        Current.Resources["ProviderAgGeminiBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FFB496E8" : "#FF6E44C4"));
        Current.Resources["ProviderAgClaudeBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#FFE39E7C" : "#FFB85B32"));
        settings ??= new TrackerSettings();
        void BackgroundAlpha(string key, double opacity)
        {
            var color = ((SolidColorBrush)Current.Resources[key]).Color;
            color.A = (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1));
            Current.Resources[key] = new SolidColorBrush(color);
        }
        var panelOpacity = 1 - settings.PanelTransparency / 100d;
        BackgroundAlpha("GlassBrush", panelOpacity);
        BackgroundAlpha("CardBrush", panelOpacity / 0.6 * 0.8);
        BackgroundAlpha("EdgeGlassBrush", 1 - settings.EdgeTransparency / 100d);
        var circleColor = ((SolidColorBrush)Current.Resources["GlassStrongBrush"]).Color;
        circleColor.A = (byte)Math.Round(255 * (1 - settings.CircleTransparency / 100d));
        Current.Resources["CircleGlassBrush"] = new SolidColorBrush(circleColor);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        watcher?.Dispose(); controller?.Dispose(); instance?.Dispose(); base.OnExit(e);
    }
}
