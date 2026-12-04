namespace CodexUsageTracker.Core;

public sealed class AlertPolicy
{
    private readonly HashSet<string> delivered = [];
    public IReadOnlyList<string> Evaluate(UsageSnapshot snapshot, TrackerSettings settings, DateTimeOffset now)
    {
        var messages = new List<string>();
        if (!settings.AlertsEnabled || snapshot.Source is not ("Codex app-server" or "Gemini App") || snapshot.IsStale(now)) return messages;
        var prefix = snapshot.Source == "Gemini App" ? "Gemini App " : "";
        foreach (var (label, window) in new[] { ("5-hour", snapshot.FiveHour), ("Weekly", snapshot.Weekly) })
        {
            if (window is null || window.HasExpired(now) || window.ResetsAt is null) continue;
            foreach (var threshold in new[] { settings.CriticalPercent, settings.WarningPercent }.Distinct())
            {
                var key = $"{prefix}{label}:{window.ResetsAt}:{threshold}";
                if (window.RemainingPercent > threshold || !delivered.Add(key)) continue;
                messages.Add($"{prefix}{label} quota: {window.RemainingPercent:0}% remaining. {window.Countdown(now)}.");
                // A critical notification also covers the warning level for this window.
                if (threshold == settings.CriticalPercent) delivered.Add($"{prefix}{label}:{window.ResetsAt}:{settings.WarningPercent}");
                break;
            }
        }
        return messages;
    }

    public IReadOnlyList<string> EvaluateAntigravity(AntigravitySnapshot snapshot, TrackerSettings settings, DateTimeOffset now)
    {
        var messages = new List<string>();
        if (!settings.AlertsEnabled || !settings.MonitorAntigravity || snapshot.Source is not ("Antigravity CLI" or "Antigravity local" or "Antigravity cloud") || snapshot.IsStale(now)) return messages;
        foreach (var pool in snapshot.Pools)
            foreach (var (label, window) in new[] { ("5-hour", pool.FiveHour), ("Weekly", pool.Weekly) })
            {
                if (window is null || window.HasExpired(now) || window.ResetsAt is null) continue;
                foreach (var threshold in new[] { settings.CriticalPercent, settings.WarningPercent }.Distinct())
                {
                    var key = $"ag:{pool.PoolId}:{label}:{window.ResetsAt}:{threshold}";
                    if (window.RemainingPercent > threshold || !delivered.Add(key)) continue;
                    messages.Add($"Antigravity {pool.DisplayName} {label}: {window.RemainingPercent:0}% remaining. {window.Countdown(now)}.");
                    if (threshold == settings.CriticalPercent) delivered.Add($"ag:{pool.PoolId}:{label}:{window.ResetsAt}:{settings.WarningPercent}");
                    break;
                }
            }
        return messages;
    }
}
