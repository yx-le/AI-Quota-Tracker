using System.Text.RegularExpressions;

namespace CodexUsageTracker.Core;

public static class ForegroundAppMatcher
{
    private static readonly Regex CodexWord = new(@"(?i)\bCodex\b", RegexOptions.Compiled);
    private static readonly Regex AntigravityWord = new(@"(?i)\b(Antigravity|agy)\b", RegexOptions.Compiled);
    private static readonly Regex GeminiTitle = new(@"(?i)(\bGoogle Gemini\b|^Gemini(\s*[-·]|$)|[-·]\s*Gemini\s*([-·]|$))", RegexOptions.Compiled);

    private static bool IsTerminal(string name) => name.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)
        || name.Equals("pwsh", StringComparison.OrdinalIgnoreCase)
        || name.Equals("powershell", StringComparison.OrdinalIgnoreCase)
        || name.Equals("cmd", StringComparison.OrdinalIgnoreCase)
        || name.Equals("conhost", StringComparison.OrdinalIgnoreCase)
        || name.Equals("wezterm-gui", StringComparison.OrdinalIgnoreCase)
        || name.Equals("alacritty", StringComparison.OrdinalIgnoreCase);

    private static bool IsEditor(string name) => name.Equals("Code", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Cursor", StringComparison.OrdinalIgnoreCase);

    private static bool IsBrowser(string name) => name.Equals("chrome", StringComparison.OrdinalIgnoreCase)
        || name.Equals("msedge", StringComparison.OrdinalIgnoreCase)
        || name.Equals("brave", StringComparison.OrdinalIgnoreCase)
        || name.Equals("firefox", StringComparison.OrdinalIgnoreCase)
        || name.Equals("arc", StringComparison.OrdinalIgnoreCase)
        || name.Equals("vivaldi", StringComparison.OrdinalIgnoreCase)
        || name.Equals("opera", StringComparison.OrdinalIgnoreCase)
        || name.Equals("chrome_pwa_launcher", StringComparison.OrdinalIgnoreCase);

    public static string Classify(string? processName, string? executablePath, string? windowTitle)
    {
        var proc = (processName ?? "").Trim();
        var path = executablePath ?? "";
        var title = windowTitle ?? "";

        if (proc.Equals("AIQuotaTracker", StringComparison.OrdinalIgnoreCase)
            || proc.Equals("CodexUsageTracker", StringComparison.OrdinalIgnoreCase))
            return "Self";

        if (proc.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)
            || proc.Equals("agy", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Antigravity\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/Antigravity/", StringComparison.OrdinalIgnoreCase))
            return "Antigravity";

        if (proc.Equals("Codex", StringComparison.OrdinalIgnoreCase)
            || path.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\OpenAI\Codex\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/OpenAI/Codex/", StringComparison.OrdinalIgnoreCase))
            return "Codex";

        if (proc.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) && CodexWord.IsMatch(title))
            return "Codex";

        if (IsTerminal(proc))
        {
            if (AntigravityWord.IsMatch(title)) return "Antigravity";
            if (CodexWord.IsMatch(title)) return "Codex";
        }
        else if (IsEditor(proc) && CodexWord.IsMatch(title))
        {
            return "Codex";
        }

        if (proc.Equals("Gemini", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Google\Gemini\", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/Google/Gemini/", StringComparison.OrdinalIgnoreCase))
            return "GeminiApp";

        if (IsBrowser(proc) && !title.Contains("Gemini API", StringComparison.OrdinalIgnoreCase) && GeminiTitle.IsMatch(title))
            return "GeminiApp";

        return "Other";
    }
}

public sealed class ForegroundFocusSwitch
{
    private string lastFocusedGroup = "";
    private string lastAntigravityProvider;

    public ForegroundFocusSwitch(string initialAntigravityProvider = "Gemini")
    {
        lastAntigravityProvider = initialAntigravityProvider is "Gemini" or "ClaudeGpt" ? initialAntigravityProvider : "Gemini";
    }

    public void RecordManualSelection(string? provider)
    {
        if (provider is "Gemini" or "ClaudeGpt")
            lastAntigravityProvider = provider;
    }

    public string? OnWindowObserved(string? group, TrackerSettings settings, Func<string, bool> isSelectable)
    {
        if (!settings.FollowActiveWindow || string.IsNullOrEmpty(group) || group == "Self")
            return null;
        if (group == lastFocusedGroup)
            return null;
        lastFocusedGroup = group;

        return group switch
        {
            "Codex" => settings.MonitorCodex && isSelectable("Codex") ? "Codex" : null,
            "GeminiApp" => settings.MonitorGeminiApp && isSelectable("GeminiApp") ? "GeminiApp" : null,
            "Antigravity" => PickAntigravity(settings, isSelectable),
            _ => null
        };
    }

    private string? PickAntigravity(TrackerSettings settings, Func<string, bool> isSelectable)
    {
        if (!settings.MonitorAntigravity) return null;
        var preferred = settings.AntigravityPool is "Gemini" or "ClaudeGpt" ? settings.AntigravityPool : lastAntigravityProvider;
        var alternate = preferred == "ClaudeGpt" ? "Gemini" : "ClaudeGpt";
        return isSelectable(preferred) ? preferred : isSelectable(alternate) ? alternate : null;
    }
}
