using System.Diagnostics;
using System.Text.Json;

namespace CodexUsageTracker.Core;

// Runs the official Antigravity CLI (`agy -p /usage --output-format json`) —
// the same pattern as Codex app-server: uses your existing Antigravity sign-in,
// consumes no model quota, and needs no OAuth client secret.
public sealed class AntigravityCliSource
{
    public async Task<AntigravitySnapshot> ReadAsync(string executable, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var (_, rawStdout, _) = await HiddenProcessRunner.RunAsync(executable, new[] { "-p", "/usage", "--output-format", "json" }, token);
        var stdout = rawStdout.Trim();
        if (stdout.Length == 0) return AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
        // Some CLI versions emit a status line before the JSON object.
        var startIdx = stdout.IndexOf('{');
        var endIdx = stdout.LastIndexOf('}');
        if (startIdx < 0 || endIdx <= startIdx) return AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
        using var document = JsonDocument.Parse(stdout[startIdx..(endIdx + 1)]);
        return AntigravityQuotaParser.Parse(document.RootElement, DateTimeOffset.UtcNow, "Antigravity CLI");
    }

    public static ProcessStartInfo BuildStartInfo(string executable)
    {
        // UseShellExecute = false ignores ProcessStartInfo.WindowStyle on Windows;
        // CreateNoWindow = true (CREATE_NO_WINDOW) is required to prevent console flashes.
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var arg in new[] { "-p", "/usage", "--output-format", "json" }) start.ArgumentList.Add(arg);
        return start;
    }
}
