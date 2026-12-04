using System.Text.Json;

namespace CodexUsageTracker.Core;

public sealed class TrackerSettings
{
    public bool OnlyWhileCodexRunning { get; set; } = true;
    public bool FloatingWidget { get; set; }
    public bool TrayPercentage { get; set; } // Legacy preference, no longer used.
    public string TrayQuota { get; set; } = "5-hour";
    public bool EdgeBar { get; set; }
    public string Edge { get; set; } = "Top";
    public double EdgeOffset { get; set; } = 0.5;
    public string EdgeMonitor { get; set; } = "";
    public bool AlertsEnabled { get; set; } = true;
    public int WarningPercent { get; set; } = 25;
    public int CriticalPercent { get; set; } = 10;
    public string Theme { get; set; } = "System";
    public int PanelTransparency { get; set; } = 40;
    public int CircleTransparency { get; set; } = 10;
    public int EdgeTransparency { get; set; } = 75;
    public string CodexExecutable { get; set; } = "";
    public string AntigravityExecutable { get; set; } = "";
    public string ActiveProvider { get; set; } = "Codex";
    public string AntigravityPool { get; set; } = "Auto";
    public bool MonitorAntigravity { get; set; } = true;
    public bool MonitorGeminiApp { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public TrackerSettings Copy() => (TrackerSettings)MemberwiseClone();

    public string CycleActiveProvider(int step = 1)
    {
        var enabled = new List<string> { "Codex" };
        if (MonitorGeminiApp) enabled.Add("GeminiApp");
        if (MonitorAntigravity) { enabled.Add("Gemini"); enabled.Add("ClaudeGpt"); }
        if (enabled.Count <= 1) return "Codex";
        var current = enabled.IndexOf(ActiveProvider);
        if (current < 0) current = 0;
        var next = (current + step) % enabled.Count;
        if (next < 0) next += enabled.Count;
        return enabled[next];
    }

    public static TrackerSettings Load(string path) => Load(path, out _);
    public static TrackerSettings Load(string path, out string notice)
    {
        notice = "";
        foreach (var candidate in new[] { path, path + ".bak" })
        for (var attempt = 0; attempt < 3; attempt++)
        {
          try
          {
            var settings = JsonSerializer.Deserialize<TrackerSettings>(File.ReadAllText(candidate)) ?? throw new JsonException("Empty preferences.");
            settings.WarningPercent = Math.Clamp(settings.WarningPercent, 1, 99);
            settings.PanelTransparency = Math.Clamp(settings.PanelTransparency, 0, 100);
            settings.CircleTransparency = Math.Clamp(settings.CircleTransparency, 0, 100);
            settings.EdgeTransparency = Math.Clamp(settings.EdgeTransparency, 0, 100);
            settings.CriticalPercent = Math.Clamp(settings.CriticalPercent, 1, settings.WarningPercent);
            if (settings.Theme is not ("System" or "Light" or "Dark")) settings.Theme = "System";
            if (settings.Edge is not ("Top" or "Left" or "Right")) settings.Edge = "Top";
            if (settings.TrayQuota is not ("5-hour" or "Weekly")) settings.TrayQuota = "5-hour";
            if (settings.ActiveProvider == "Antigravity") settings.ActiveProvider = "Gemini";
            if (settings.ActiveProvider is not ("Codex" or "GeminiApp" or "Gemini" or "ClaudeGpt")) settings.ActiveProvider = "Codex";
            if (settings.AntigravityPool is not ("Auto" or "Gemini" or "ClaudeGpt")) settings.AntigravityPool = "Auto";
            settings.EdgeOffset = double.IsFinite(settings.EdgeOffset) ? Math.Clamp(settings.EdgeOffset, 0, 1) : 0.5;
            if (candidate != path) notice = "Preferences recovered from the last saved backup.";
            return settings;
          }
          catch (FileNotFoundException) { break; }
          catch (DirectoryNotFoundException) { break; }
          catch (IOException) { if (attempt < 2) Thread.Sleep(40); }
          catch (Exception error) when (error is JsonException or UnauthorizedAccessException) { break; }
        }
        if (File.Exists(path) || File.Exists(path + ".bak")) notice = "Saved preferences could not be read. Existing files were kept; check folder access before saving new preferences.";
        return new();
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
        // Backup the newly committed preferences, not the previous defaults.
        // Backup failure must not report a successfully committed save as failed.
        try { File.Copy(path, path + ".bak", overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
