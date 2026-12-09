using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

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
        if (viewer.ValueKind != JsonValueKind.Object) return (UsageSnapshot.Unavailable(observedAt), "schema");
        JsonElement pools;
        if (viewer.TryGetProperty("rpcs", out var rpcs) && rpcs.ValueKind == JsonValueKind.Object
            && rpcs.TryGetProperty("getUsageInfo", out var info) && info.ValueKind == JsonValueKind.Object
            && info.TryGetProperty("pools", out var direct) && direct.ValueKind == JsonValueKind.Array)
            pools = direct;
        else if (FindPoolsArray(viewer, 0) is { } found)
            pools = found;
        else
            return (UsageSnapshot.Unavailable(observedAt), "schema");

        QuotaWindow? five = ParsePool(pools, "GXU_FIVE_HOURLY", 300);
        QuotaWindow? week = ParsePool(pools, "GXU_WEEKLY", 10080);
        var snap = new UsageSnapshot(observedAt, source, five, week);
        return snap.HasData ? (snap, null) : (UsageSnapshot.Unavailable(observedAt), "schema");
    }

    // Parses rendered text from https://gemini.google.com/usage when Google's web app
    // does not expose the legacy GEMINI_WEB_GRAPHQL executeQuery endpoint.
    public static (UsageSnapshot Snapshot, string? ErrorCode) ParsePageText(string pageText, DateTimeOffset observedAt, TimeZoneInfo? localTimeZone = null, string source = "Gemini App")
    {
        if (string.IsNullOrWhiteSpace(pageText)) return (UsageSnapshot.Unavailable(observedAt), "schema");
        var text = pageText.Replace('\u00A0', ' ').Replace("\r\n", "\n");
        var tz = localTimeZone ?? TimeZoneInfo.Local;

        var currentIdx = IndexOfHeading(text, "Current usage");
        var weeklyIdx = IndexOfHeading(text, "Weekly limit");
        if (currentIdx < 0 && weeklyIdx < 0) return (UsageSnapshot.Unavailable(observedAt), "schema");

        QuotaWindow? five = null;
        if (currentIdx >= 0)
        {
            var end = weeklyIdx > currentIdx ? weeklyIdx : text.Length;
            five = ParseSection(text[currentIdx..end], 300, observedAt, tz);
        }

        QuotaWindow? week = null;
        if (weeklyIdx >= 0)
        {
            var tail = text[weeklyIdx..];
            var stop = Regex.Match(tail, @"(?im)^(Get\s+\d+x|Upgrade|Manage\s+plan)\b");
            var section = stop.Success ? tail[..stop.Index] : tail;
            week = ParseSection(section, 10080, observedAt, tz);
        }

        var snap = new UsageSnapshot(observedAt, source, five, week);
        return snap.HasData ? (snap, null) : (UsageSnapshot.Unavailable(observedAt), "schema");
    }

    private static int IndexOfHeading(string text, string heading)
    {
        var m = Regex.Match(text, $@"(?im)^\s*{Regex.Escape(heading)}\s*$");
        return m.Success ? m.Index : text.IndexOf(heading, StringComparison.OrdinalIgnoreCase);
    }

    private static QuotaWindow? ParseSection(string section, int durationMinutes, DateTimeOffset observedAt, TimeZoneInfo tz)
    {
        double? usedPercent = null;
        var usedMatch = Regex.Match(section, @"(?i)(\d+(?:\.\d+)?)\s*%\s*used\b");
        if (usedMatch.Success && double.TryParse(usedMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var u) && u is >= 0 and <= 100)
            usedPercent = u;
        else
        {
            var remMatch = Regex.Match(section, @"(?i)(\d+(?:\.\d+)?)\s*%\s*(?:remaining|left)\b");
            if (remMatch.Success && double.TryParse(remMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r is >= 0 and <= 100)
                usedPercent = 100 - r;
        }
        if (usedPercent is null) return null;

        var resetsAt = ParseResetLine(section, observedAt, tz);
        return new QuotaWindow(Math.Clamp(usedPercent.Value, 0, 100), durationMinutes, resetsAt);
    }

    private static DateTimeOffset? ParseResetLine(string section, DateTimeOffset observedAt, TimeZoneInfo tz)
    {
        var localNow = TimeZoneInfo.ConvertTime(observedAt, tz);

        // "Resets in 2h 30m" / "Resets in 4d 3h"
        var rel = Regex.Match(section, @"(?i)Resets?\s+in\s+(?:(\d+)\s*d(?:ays?)?\s*)?(?:(\d+)\s*h(?:ours?|rs?)?\s*)?(?:(\d+)\s*m(?:in(?:ute)?s?)?)?");
        if (rel.Success && (rel.Groups[1].Success || rel.Groups[2].Success || rel.Groups[3].Success))
        {
            var d = rel.Groups[1].Success ? int.Parse(rel.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            var h = rel.Groups[2].Success ? int.Parse(rel.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            var m = rel.Groups[3].Success ? int.Parse(rel.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            return observedAt + new TimeSpan(d, h, m, 0);
        }

        // "Resets on 16 Dec at 14:09" or "Resets on Dec 16 at 2:09 PM"
        var onDate = Regex.Match(section, @"(?i)Resets?\s+(?:on\s+)?(?:(\d{1,2})\s+([A-Za-z]{3,9})|([A-Za-z]{3,9})\s+(\d{1,2}))(?:,?\s+(?:at\s+)?(\d{1,2}:\d{2}(?:\s*[AP]M)?))");
        if (onDate.Success)
        {
            var dayStr = onDate.Groups[1].Success ? onDate.Groups[1].Value : onDate.Groups[4].Value;
            var monStr = onDate.Groups[2].Success ? onDate.Groups[2].Value : onDate.Groups[3].Value;
            var timeStr = onDate.Groups[5].Value.Trim();
            if (TryParseMonthDayTime(localNow.Year, monStr, dayStr, timeStr, tz, out var candidate))
            {
                if (candidate < observedAt.AddDays(-30) && TryParseMonthDayTime(localNow.Year + 1, monStr, dayStr, timeStr, tz, out var nextYear))
                    return nextYear;
                return candidate;
            }
        }

        // "Resets at 22:09" or "Resets at 10:09 PM"
        var atTime = Regex.Match(section, @"(?i)Resets?\s+at\s+(\d{1,2}:\d{2}(?:\s*[AP]M)?)");
        if (atTime.Success && TryParseTimeOfDay(atTime.Groups[1].Value.Trim(), out var tod))
        {
            var date = localNow.Date + tod;
            var dto = new DateTimeOffset(date, tz.GetUtcOffset(date));
            if (dto <= observedAt.AddMinutes(-1))
            {
                var tomorrow = localNow.Date.AddDays(1) + tod;
                dto = new DateTimeOffset(tomorrow, tz.GetUtcOffset(tomorrow));
            }
            return dto;
        }

        return null;
    }

    private static bool TryParseMonthDayTime(int year, string monthText, string dayText, string timeText, TimeZoneInfo tz, out DateTimeOffset result)
    {
        result = default;
        if (!TryParseTimeOfDay(timeText, out var tod)) return false;
        var formats = new[] { "d MMM yyyy", "d MMMM yyyy" };
        if (!DateTime.TryParseExact($"{dayText} {monthText} {year}", formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        var dt = date.Date + tod;
        result = new DateTimeOffset(dt, tz.GetUtcOffset(dt));
        return true;
    }

    private static bool TryParseTimeOfDay(string text, out TimeSpan result)
    {
        var formats = new[] { "H:mm", "HH:mm", "h:mm tt", "h:mmtt" };
        if (DateTime.TryParseExact(text.ToUpperInvariant(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            result = dt.TimeOfDay;
            return true;
        }
        result = default;
        return false;
    }

    // Google occasionally renames or moves the wrapper objects; locate the pools array by its content instead.
    private static JsonElement? FindPoolsArray(JsonElement node, int depth)
    {
        if (depth > 8) return null;
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("poolType", out var pt) && pt.ValueKind == JsonValueKind.String
                    && pt.GetString() is "GXU_FIVE_HOURLY" or "GXU_WEEKLY")
                    return node;
            foreach (var item in node.EnumerateArray())
                if (FindPoolsArray(item, depth + 1) is { } nested) return nested;
        }
        else if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
                if (FindPoolsArray(property.Value, depth + 1) is { } nested) return nested;
        }
        return null;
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
