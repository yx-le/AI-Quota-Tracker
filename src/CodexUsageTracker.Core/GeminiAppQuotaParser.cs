using System.Text.Json;

namespace CodexUsageTracker.Core;

// Parses the read-only Gemini Apps GraphQL response (GEMINI_WEB_GRAPHQL/executeQuery)
// into five-hour (GXU_FIVE_HOURLY) and weekly (GXU_WEEKLY) quota windows.
public static class GeminiAppQuotaParser
{
    public const string QuerySignature = "2/dWbCvkVB0X16r9NPnxifeOAAqdCqMf0xeWvau9yPy7g=";
    public static readonly string EndpointUrl =
        "https://gemini.google.com/_/BardChatUi/graphql/schemas/GEMINI_WEB_GRAPHQL/executeQuery?query_signature="
        + Uri.EscapeDataString(QuerySignature)
        + "&variables=" + Uri.EscapeDataString("{\"g1Request\":{\"entrypoints\":[\"GEMINI_USAGE_SETTINGS_UPGRADE_BANNER\"]},\"workspaceRequest\":{\"recommendationsForSurfaceRequests\":[]}}");

    public static (UsageSnapshot Snapshot, string? ErrorCode) ParseText(string rawText, DateTimeOffset observedAt, string source = "Gemini App")
    {
        if (string.IsNullOrWhiteSpace(rawText)) return (UsageSnapshot.Unavailable(observedAt), "schema");
        var cleaned = rawText.Trim();
        // Strip Google's anti-XSSI prefix: )]}'
        if (cleaned.StartsWith(")]}'", StringComparison.Ordinal)) cleaned = cleaned[4..].TrimStart();
        if (cleaned.StartsWith('<')) return (UsageSnapshot.Unavailable(observedAt), "signin");
        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            return Parse(doc.RootElement, observedAt, source);
        }
        catch (JsonException) { return (UsageSnapshot.Unavailable(observedAt), "schema"); }
    }

    public static (UsageSnapshot Snapshot, string? ErrorCode) Parse(JsonElement root, DateTimeOffset observedAt, string source = "Gemini App")
    {
        var target = root;
        if (target.ValueKind == JsonValueKind.Array)
        {
            JsonElement? match = null;
            var count = 0;
            foreach (var item in target.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                    && d.TryGetProperty("viewer", out _))
                { match = item; count++; }
            }
            if (count != 1 || match is null) return (UsageSnapshot.Unavailable(observedAt), "schema");
            target = match.Value;
        }
        if (target.ValueKind != JsonValueKind.Object
            || !target.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("viewer", out var viewer))
            return (UsageSnapshot.Unavailable(observedAt), "schema");
        if (viewer.ValueKind == JsonValueKind.Null) return (UsageSnapshot.Unavailable(observedAt), "signin");
        if (viewer.ValueKind != JsonValueKind.Object
            || !viewer.TryGetProperty("rpcs", out var rpcs) || rpcs.ValueKind != JsonValueKind.Object
            || !rpcs.TryGetProperty("getUsageInfo", out var info) || info.ValueKind != JsonValueKind.Object
            || !info.TryGetProperty("pools", out var pools) || pools.ValueKind != JsonValueKind.Array)
            return (UsageSnapshot.Unavailable(observedAt), "schema");

        QuotaWindow? five = ParsePool(pools, "GXU_FIVE_HOURLY", 300);
        QuotaWindow? week = ParsePool(pools, "GXU_WEEKLY", 10080);
        var snap = new UsageSnapshot(observedAt, source, five, week);
        return snap.HasData ? (snap, null) : (UsageSnapshot.Unavailable(observedAt), "schema");
    }

    private static QuotaWindow? ParsePool(JsonElement pools, string poolType, int durationMinutes)
    {
        JsonElement? matched = null;
        var count = 0;
        foreach (var pool in pools.EnumerateArray())
        {
            if (pool.ValueKind == JsonValueKind.Object
                && pool.TryGetProperty("poolType", out var pt) && pt.ValueKind == JsonValueKind.String
                && pt.GetString() == poolType)
            { matched = pool; count++; }
        }
        if (count != 1 || matched is not { } item) return null;
        if (!item.TryGetProperty("percentageUsed", out var usedEl) || usedEl.ValueKind != JsonValueKind.Number
            || !usedEl.TryGetDouble(out var usedFraction) || !double.IsFinite(usedFraction) || usedFraction < 0 || usedFraction > 1)
            return null;
        DateTimeOffset? resetsAt = null;
        if (item.TryGetProperty("gxu", out var gxu) && gxu.ValueKind == JsonValueKind.Object
            && gxu.TryGetProperty("windowRefreshesAt", out var resetEl))
        {
            try
            {
                if (resetEl.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(resetEl.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                    && parsed.ToUnixTimeSeconds() > 0)
                    resetsAt = parsed;
                else if (resetEl.ValueKind == JsonValueKind.Number && resetEl.TryGetInt64(out var sec) && sec > 0)
                    resetsAt = DateTimeOffset.FromUnixTimeSeconds(sec);
            }
            catch (ArgumentOutOfRangeException) { }
        }
        return new QuotaWindow(Math.Clamp(usedFraction * 100.0, 0, 100), durationMinutes, resetsAt);
    }
}
