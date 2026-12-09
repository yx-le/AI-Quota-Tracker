using Microsoft.Win32;
using System.Windows.Input;

namespace CodexUsageTracker.App;

public partial class SettingsPage : UserControl
{
    private readonly TrackerController controller;
    private bool updatingControls;
    public SettingsPage(TrackerController controller)
    {
        InitializeComponent(); this.controller = controller;
        var settings = controller.Settings;
        Startup.IsChecked = StartupRegistration.IsEnabled;
        OnlyRunning.IsChecked = settings.OnlyWhileCodexRunning; Floating.IsChecked = settings.FloatingWidget;
        Alerts.IsChecked = settings.AlertsEnabled; Warning.Text = settings.WarningPercent.ToString(); Critical.Text = settings.CriticalPercent.ToString();
        ThemeChoice.SelectedIndex = settings.Theme == "Light" ? 1 : settings.Theme == "Dark" ? 2 : 0;
        Executable.Text = settings.CodexExecutable;
        EdgeEnabled.IsChecked = settings.EdgeBar;
        MonitorCodex.IsChecked = settings.MonitorCodex;
        MonitorGeminiApp.IsChecked = settings.MonitorGeminiApp;
        MonitorAg.IsChecked = settings.MonitorAntigravity;
        EnableAuto.IsChecked = settings.EnableAutoProvider;
        FollowWindow.IsChecked = settings.FollowActiveWindow;
        var active = !settings.EnableAutoProvider && settings.ActiveProvider == "Auto"
            ? (TrackerSettings.NormalizeCardOrder(settings.CardOrder).FirstOrDefault(settings.IsProviderEnabled) ?? "Codex")
            : settings.ActiveProvider;
        ProviderChoice.SelectedIndex = active switch { "GeminiApp" => 1, "Gemini" => 2, "ClaudeGpt" => 3, "Auto" => 4, _ => 0 };
        SyncProviderChoices(settings);
        RefreshGeminiConnection();
        RefreshAntigravityConnection();
        CircleTransparency.Value = settings.CircleTransparency;
        EdgeTransparency.Value = settings.EdgeTransparency;
        PanelTransparency.Value = settings.PanelTransparency;
        UpdateTransparencyLabels();
        // Subscribe after initialization: populating controls must never overwrite
        // the preferences loaded from disk with XAML defaults.
        foreach (var checkbox in new[] { OnlyRunning, Floating, EdgeEnabled, Alerts, MonitorCodex, MonitorGeminiApp, MonitorAg, EnableAuto, FollowWindow })
            checkbox.Click += (_, _) => SaveDisplayPreferences();
        ThemeChoice.SelectionChanged += (_, _) => SaveDisplayPreferences();
        ProviderChoice.SelectionChanged += (_, _) => { if (!updatingControls) SaveDisplayPreferences(); };
        foreach (var slider in new[] { CircleTransparency, EdgeTransparency, PanelTransparency })
            slider.ValueChanged += (_, _) => { UpdateTransparencyLabels(); SaveDisplayPreferences(); };
        Warning.TextChanged += (_, _) => SaveAdvancedPreferences();
        Critical.TextChanged += (_, _) => SaveAdvancedPreferences();
        Executable.TextChanged += (_, _) => SaveAdvancedPreferences();
        if (controller.PreferencesNotice.Length > 0) Validation.Text = controller.PreferencesNotice;
        Sections.SelectionChanged += (_, e) =>
        {
            if (e.Source != Sections) return;
            SettingsScroll.ScrollToTop();
            Dispatcher.BeginInvoke(() => controller.RepositionPanel());
        };
    }
    private void Cancel(object sender, RoutedEventArgs e) => controller.ShowUsagePage();
    private void UpdateTransparencyLabels()
    {
        CircleTransparencyValue.Text = $"{CircleTransparency.Value:0}%";
        EdgeTransparencyValue.Text = $"{EdgeTransparency.Value:0}%";
        PanelTransparencyValue.Text = $"{PanelTransparency.Value:0}%";
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var details = owner as DetailsWindow;
        if (details is not null) details.SuppressAutoHide = true;
        try
        {
            var dialog = new OpenFileDialog { Filter = "Codex executable (codex.exe)|codex.exe", CheckFileExists = true };
            if (dialog.ShowDialog(owner) == true) Executable.Text = dialog.FileName;
        }
        finally { if (details is not null) details.SuppressAutoHide = false; }
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        if (SaveDisplayPreferences() && SaveAdvancedPreferences()) controller.ShowUsagePage();
    }
    private bool SaveDisplayPreferences()
    {
        var settings = controller.Settings.Copy();
        settings.EdgeBar = EdgeEnabled.IsChecked == true;
        settings.OnlyWhileCodexRunning = OnlyRunning.IsChecked == true;
        settings.FloatingWidget = Floating.IsChecked == true;
        settings.AlertsEnabled = Alerts.IsChecked == true;
        settings.MonitorCodex = MonitorCodex.IsChecked == true;
        settings.MonitorGeminiApp = MonitorGeminiApp.IsChecked == true;
        settings.MonitorAntigravity = MonitorAg.IsChecked == true;
        settings.EnableAutoProvider = EnableAuto.IsChecked == true;
        settings.FollowActiveWindow = FollowWindow.IsChecked == true;
        SyncProviderChoices(settings);
        settings.ActiveProvider = ProviderChoice.SelectedIndex switch { 1 => "GeminiApp", 2 => "Gemini", 3 => "ClaudeGpt", 4 => "Auto", _ => "Codex" };
        settings.Theme = ((ComboBoxItem)ThemeChoice.SelectedItem).Content.ToString()!;
        settings.CircleTransparency = (int)CircleTransparency.Value;
        settings.EdgeTransparency = (int)EdgeTransparency.Value;
        settings.PanelTransparency = (int)PanelTransparency.Value;
        return Persist(settings);
    }
    private void SyncProviderChoices(TrackerSettings settings)
    {
        var enabledCount = TrackerSettings.DefaultCardOrder.Count(settings.IsProviderEnabled);
        CodexOption.Visibility = settings.MonitorCodex || enabledCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        GeminiAppOption.Visibility = settings.MonitorGeminiApp ? Visibility.Visible : Visibility.Collapsed;
        AgGeminiOption.Visibility = settings.MonitorAntigravity ? Visibility.Visible : Visibility.Collapsed;
        AgClaudeOption.Visibility = settings.MonitorAntigravity ? Visibility.Visible : Visibility.Collapsed;
        AutoProviderOption.Visibility = settings.EnableAutoProvider && enabledCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        var selectedVisible = ProviderChoice.SelectedIndex switch
        {
            0 => CodexOption.Visibility == Visibility.Visible,
            1 => GeminiAppOption.Visibility == Visibility.Visible,
            2 => AgGeminiOption.Visibility == Visibility.Visible,
            3 => AgClaudeOption.Visibility == Visibility.Visible,
            4 => AutoProviderOption.Visibility == Visibility.Visible,
            _ => false
        };
        if (!selectedVisible)
        {
            var fallback = TrackerSettings.NormalizeCardOrder(settings.CardOrder).FirstOrDefault(settings.IsProviderEnabled) ?? "Codex";
            updatingControls = true;
            try { ProviderChoice.SelectedIndex = fallback switch { "GeminiApp" => 1, "Gemini" => 2, "ClaudeGpt" => 3, _ => 0 }; }
            finally { updatingControls = false; }
        }
    }
    private bool SaveAdvancedPreferences()
    {
        if (!int.TryParse(Warning.Text, out var warning) || !int.TryParse(Critical.Text, out var critical) || critical < 1 || warning > 99 || critical >= warning)
        { Validation.Text = "Not saved: use percentages from 1 to 99; critical must be below warning."; return false; }
        var executable = Executable.Text.Trim();
        if (executable.Length > 0 && (!File.Exists(executable) || !string.Equals(Path.GetFileName(executable), "codex.exe", StringComparison.OrdinalIgnoreCase)))
        { Validation.Text = "Not saved: choose an existing codex.exe, or leave the path blank."; return false; }
        var settings = controller.Settings.Copy();
        settings.WarningPercent = warning; settings.CriticalPercent = critical; settings.CodexExecutable = executable;
        return Persist(settings);
    }
    private bool Persist(TrackerSettings settings)
    {
        if (!controller.TrySaveSettings(settings, out var error)) { Validation.Text = error; return false; }
        Validation.Text = "Saved automatically";
        return true;
    }
    private void RefreshGeminiConnection()
    {
        GeminiConnection.Text = controller.GeminiAppSignedIn ? "Signed in · Gemini App session active" : "Not signed in";
        GeminiSignOutButton.IsEnabled = controller.GeminiAppSignedIn;
        var detail = controller.ViewModel.GeminiAppSourceDetail;
        if (controller.GeminiAppSignedIn && GeminiNotice.Text.Length == 0 && detail.Length > 0 && detail != "Gemini App · current quota reading")
            GeminiNotice.Text = detail;
    }
    private async void SignInGeminiApp(object sender, RoutedEventArgs e)
    {
        GeminiSignInButton.IsEnabled = false;
        GeminiNotice.Text = "Sign in to Gemini in the window that opened, then click Check quota & close.";
        GeminiNotice.Text = await controller.SignInGeminiAppAsync();
        RefreshGeminiConnection();
        GeminiSignInButton.IsEnabled = true;
    }
    private void SignOutGeminiApp(object sender, RoutedEventArgs e)
    {
        controller.SignOutGeminiApp();
        GeminiNotice.Text = "Signed out. Private Gemini browser session cleared.";
        RefreshGeminiConnection();
    }
    private void OnExpanderToggled(object sender, RoutedEventArgs e) => Dispatcher.BeginInvoke(() => controller.RepositionPanel());
    private void RefreshAntigravityConnection()
    {
        var cliFound = controller.AntigravityCliPath is not null;
        var oauthStatus = controller.AntigravitySignedIn
            ? (controller.AntigravityEmail.Length > 0 ? $" · Google fallback: {controller.AntigravityEmail}" : " · Google fallback signed in")
            : "";
        AgConnection.Text = (cliFound ? "agy CLI detected" : "agy CLI not found (run agy once to sign in)") + oauthStatus;
        AgSignOutButton.IsEnabled = controller.AntigravitySignedIn;
    }
    private async void SignInAntigravity(object sender, RoutedEventArgs e)
    {
        AgSignInButton.IsEnabled = false; AgNotice.Text = "Finish signing in with Google in your browser…";
        var message = await controller.SignInAntigravityAsync(AgClientId.Text, AgClientSecret.Password);
        AgClientSecret.Clear(); AgNotice.Text = message; RefreshAntigravityConnection(); AgSignInButton.IsEnabled = true;
    }
    private void SignOutAntigravity(object sender, RoutedEventArgs e)
    {
        controller.SignOutAntigravity(); AgNotice.Text = "Signed out. Stored Google access was deleted."; RefreshAntigravityConnection();
    }
    private void ChangeStartup(object sender, RoutedEventArgs e)
    {
        try { StartupRegistration.SetEnabled(Startup.IsChecked == true); Validation.Text = "Startup preference updated."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Startup.IsChecked = StartupRegistration.IsEnabled; Validation.Text = "Could not change startup. Check your Windows permissions and try again."; }
    }
}
