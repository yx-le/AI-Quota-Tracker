namespace CodexUsageTracker.Core;

public static class AntigravityPools
{
    public const string Gemini = "gemini";
    public const string ClaudeGpt = "claudeGpt";
    public static string DisplayName(string id) => id == Gemini ? "Gemini Models" : "Claude & GPT";
    public static string ShortName(string id) => id == Gemini ? "Gemini" : "Claude & GPT";
}

public sealed record AntigravityPoolSnapshot(string PoolId, string DisplayName, QuotaWindow? FiveHour, QuotaWindow? Weekly)
{
    public bool HasData => FiveHour is not null || Weekly is not null;

    // Lowest remaining percentage among windows that have not already reset.
    public double? LowestValidRemaining(DateTimeOffset now)
    {
        double? lowest = null;
        foreach (var window in new[] { FiveHour, Weekly })
        {
            if (window is null || window.HasExpired(now)) continue;
            lowest = lowest is null ? window.RemainingPercent : Math.Min(lowest.Value, window.RemainingPercent);
        }
        return lowest;
    }
}

public sealed record CompactAntigravity(string PoolId, string PoolLabel, QuotaWindow? FiveHour, QuotaWindow? Weekly);

public sealed record AntigravitySnapshot(DateTimeOffset ObservedAt, string Source, IReadOnlyList<AntigravityPoolSnapshot> Pools, string? AccountEmail = null, string? PlanName = null)
{
    public bool HasData => Pools.Any(pool => pool.HasData);
    public bool IsStale(DateTimeOffset now) => now - ObservedAt > TimeSpan.FromMinutes(3) || ObservedAt > now.AddMinutes(1);
    public AntigravityPoolSnapshot? Pool(string poolId) => Pools.FirstOrDefault(pool => pool.PoolId == poolId);
    public static AntigravitySnapshot Unavailable(DateTimeOffset now) => new(now, "N/A", Array.Empty<AntigravityPoolSnapshot>());

    // "Auto" picks the most constrained pool so low quota is never hidden.
    public CompactAntigravity SelectCompact(string preference, DateTimeOffset now)
    {
        AntigravityPoolSnapshot? chosen = null;
        if (preference == "Gemini") chosen = Pool(AntigravityPools.Gemini);
        else if (preference == "ClaudeGpt") chosen = Pool(AntigravityPools.ClaudeGpt);
        else
        {
            double? best = null;
            foreach (var id in new[] { AntigravityPools.Gemini, AntigravityPools.ClaudeGpt })
            {
                var pool = Pool(id);
                if (pool is null || !pool.HasData) continue;
                var remaining = pool.LowestValidRemaining(now) ?? double.MaxValue;
                if (best is null || remaining < best) { best = remaining; chosen = pool; }
            }
        }
        return chosen is null
            ? new CompactAntigravity("", "Antigravity", null, null)
            : new CompactAntigravity(chosen.PoolId, AntigravityPools.ShortName(chosen.PoolId), chosen.FiveHour, chosen.Weekly);
    }

    public UsageSnapshot ToUsageSnapshot(string preference, DateTimeOffset now)
    {
        var compact = SelectCompact(preference, now);
        return new UsageSnapshot(ObservedAt, Source, compact.FiveHour, compact.Weekly);
    }
}
