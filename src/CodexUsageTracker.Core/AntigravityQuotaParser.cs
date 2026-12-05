using System.Text.Json;

namespace CodexUsageTracker.Core;

// Parses the Antigravity quota shapes without guessing: malformed or out-of-range
// values are skipped and never turned into zero usage or a refill.
public static class AntigravityQuotaParser
{
    private const int FiveHourMinutes = 300, WeeklyMinutes = 10080;

    private sealed class Entry
    {
        public double? FiveRemaining, WeekRemaining, AnyRemaining;
        public DateTimeOffset? FiveReset, WeekReset, AnyReset;
    }

    public static AntigravitySnapshot Parse(JsonElement root, DateTimeOffset observedAt, string source)
    {
        if (root.ValueKind != JsonValueKind.Object) return AntigravitySnapshot.Unavailable(observedAt);
        if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object) root = result;
        if (root.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.Object
            && cmd.TryGetProperty("data", out var cmdData) && cmdData.ValueKind == JsonValueKind.Object) root = cmdData;
        var pools = new Dictionary<string, Entry>();
        string? email = null, plan = null;

        if (root.TryGetProperty("userStatus", out var status) && status.ValueKind == JsonValueKind.Object)
        {
            if (status.TryGetProperty("email", out var e) && e.ValueKind == JsonValueKind.String) email = e.GetString();
            if (status.TryGetProperty("planStatus", out var ps) && ps.ValueKind == JsonValueKind.Object
                && ps.TryGetProperty("planInfo", out var pi) && pi.ValueKind == JsonValueKind.Object
                && pi.TryGetProperty("planName", out var pn) && pn.ValueKind == JsonValueKind.String) plan = pn.GetString();
            if (status.TryGetProperty("cascadeModelConfigData", out var cascade) && cascade.ValueKind == JsonValueKind.Object
                && cascade.TryGetProperty("clientModelConfigs", out var configs) && configs.ValueKind == JsonValueKind.Array)
                foreach (var model in configs.EnumerateArray()) AddModel(pools, model, observedAt);
        }

        JsonElement groups = default;
        if ((root.TryGetProperty("quotaInfo", out var qi) || root.TryGetProperty("quota_info", out qi)) && qi.ValueKind == JsonValueKind.Object && qi.TryGetProperty("groups", out var g1) && g1.ValueKind == JsonValueKind.Array) groups = g1;
        else if (root.TryGetProperty("groups", out var g2) && g2.ValueKind == JsonValueKind.Array) groups = g2;
        else if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("groups", out var g3) && g3.ValueKind == JsonValueKind.Array) groups = g3;
        if (groups.ValueKind == JsonValueKind.Array)
            foreach (var group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object) continue;
                var pool = Classify(Str(group, "groupId") + " " + Str(group, "group_id") + " " + Str(group, "displayName") + " " + Str(group, "display_name") + " " + Str(group, "name"));
                if (pool is null || !group.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array) continue;
                foreach (var bucket in buckets.EnumerateArray()) AddBucket(pools, pool, bucket, observedAt, Str(bucket, "window") + " " + Str(bucket, "id") + " " + Str(bucket, "bucketId") + " " + Str(bucket, "bucket_id"));
            }

        if (root.TryGetProperty("models", out var models))
        {
            if (models.ValueKind == JsonValueKind.Array) foreach (var model in models.EnumerateArray()) AddModel(pools, model, observedAt);
            else if (models.ValueKind == JsonValueKind.Object)
                foreach (var property in models.EnumerateObject()) AddModel(pools, property.Value, observedAt, property.Name);
        }

        var list = new List<AntigravityPoolSnapshot>();
        foreach (var id in new[] { AntigravityPools.Gemini, AntigravityPools.ClaudeGpt })
        {
            if (!pools.TryGetValue(id, out var entry)) continue;
            var five = Window(entry.FiveRemaining, FiveHourMinutes, entry.FiveReset);
            var week = Window(entry.WeekRemaining, WeeklyMinutes, entry.WeekReset);
            // An untagged bucket is placed by reset distance but only fills a missing window.
            if (entry.AnyRemaining is { } any)
            {
                var weekly = entry.AnyReset is { } r && r - observedAt > TimeSpan.FromHours(24);
                if (weekly && week is null) week = Window(any, WeeklyMinutes, entry.AnyReset);
                else if (!weekly && five is null) five = Window(any, FiveHourMinutes, entry.AnyReset);
            }
            if (week is not null && week.RemainingPercent <= 0) five = null;
            var snapshot = new AntigravityPoolSnapshot(id, AntigravityPools.DisplayName(id), five, week);
            if (snapshot.HasData) list.Add(snapshot);
        }
        return list.Count == 0 ? AntigravitySnapshot.Unavailable(observedAt) : new(observedAt, source, list, email, plan);
    }

    private static QuotaWindow? Window(double? remaining, int minutes, DateTimeOffset? reset) =>
        remaining is null ? null : new QuotaWindow(Math.Clamp((1.0 - remaining.Value) * 100.0, 0, 100), minutes, reset);

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string? Classify(string text)
    {
        text = text.ToLowerInvariant();
        if (text.Contains("gemini")) return AntigravityPools.Gemini;
        if (text.Contains("claude") || text.Contains("gpt") || text.Contains("3p") || text.Contains("sonnet") || text.Contains("opus") || text.Contains("haiku") || text.Contains("oss")) return AntigravityPools.ClaudeGpt;
        return null;
    }

    private static void AddModel(Dictionary<string, Entry> pools, JsonElement model, DateTimeOffset now, string? fallbackName = null)
    {
        if (model.ValueKind != JsonValueKind.Object) return;
        var name = Str(model, "label") + " " + Str(model, "displayName") + " " + Str(model, "name") + " " + fallbackName;
        if (model.TryGetProperty("modelOrAlias", out var alias) && alias.ValueKind == JsonValueKind.Object) name += " " + Str(alias, "model");
        var pool = Classify(name);
        if (pool is null || !model.TryGetProperty("quotaInfo", out var quota) || quota.ValueKind != JsonValueKind.Object) return;
        if (quota.TryGetProperty("buckets", out var buckets) && buckets.ValueKind == JsonValueKind.Array)
            foreach (var bucket in buckets.EnumerateArray()) AddBucket(pools, pool, bucket, now, Str(bucket, "window") + " " + Str(bucket, "bucketId"));
        else AddBucket(pools, pool, quota, now, "");
    }

    private static void AddBucket(Dictionary<string, Entry> pools, string pool, JsonElement bucket, DateTimeOffset now, string tag)
    {
        if (bucket.ValueKind != JsonValueKind.Object) return;
        if (bucket.TryGetProperty("disabled", out var dis) && dis.ValueKind == JsonValueKind.True) return;
        var reset = ParseReset(bucket, now);
        double value;
        if (bucket.TryGetProperty("remainingFraction", out var fraction) || bucket.TryGetProperty("remaining_fraction", out fraction))
        {
            if (fraction.ValueKind != JsonValueKind.Number || !fraction.TryGetDouble(out value) || !double.IsFinite(value) || value < 0 || value > 1) return;
        }
        else if (reset is not null) value = 0; // Proto3 omits 0.0 when a bucket is exhausted.
        else return;
        if (!pools.TryGetValue(pool, out var entry)) pools[pool] = entry = new();
        tag = tag.ToLowerInvariant();
        bool weekly = tag.Contains("weekly") || tag.Contains("week") || tag.Contains("7d"), five = tag.Contains("fivehour") || tag.Contains("5h") || tag.Contains("five");
        if (five && !weekly) Keep(ref entry.FiveRemaining, ref entry.FiveReset, value, reset);
        else if (weekly && !five) Keep(ref entry.WeekRemaining, ref entry.WeekReset, value, reset);
        else Keep(ref entry.AnyRemaining, ref entry.AnyReset, value, reset);
    }

    // The most constrained model decides the pool reading.
    private static void Keep(ref double? remaining, ref DateTimeOffset? reset, double value, DateTimeOffset? newReset)
    {
        if (remaining is null || value < remaining) { remaining = value; reset = newReset; }
    }

    private static DateTimeOffset? ParseReset(JsonElement bucket, DateTimeOffset now)
    {
        if (bucket.TryGetProperty("resetTime", out var reset) || bucket.TryGetProperty("reset_time", out reset))
        {
            try
            {
                if (reset.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(reset.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) && parsed.ToUnixTimeSeconds() > 0) return parsed;
                if (reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out var seconds) && seconds > 0) return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
            catch (ArgumentOutOfRangeException) { }
        }
        if ((bucket.TryGetProperty("resetInSeconds", out var rel) || bucket.TryGetProperty("reset_in_seconds", out rel))
            && rel.ValueKind == JsonValueKind.Number && rel.TryGetInt64(out var delta) && delta > 0)
            return now.AddSeconds(delta);
        return null;
    }
}
