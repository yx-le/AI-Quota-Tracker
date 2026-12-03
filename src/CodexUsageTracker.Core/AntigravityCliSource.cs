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
        // Give agy a hidden console (SW_HIDE) rather than CREATE_NO_WINDOW:
        // with CREATE_NO_WINDOW, any console child spawned by agy has no console
        // to inherit and Windows flashes a new visible terminal window every refresh.
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var arg in new[] { "-p", "/usage", "--output-format", "json" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Antigravity CLI could not start.");
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token);
            var stdout = (await stdoutTask).Trim();
            _ = await stderrTask;
            if (stdout.Length == 0) return AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
            // Some CLI versions emit a status line before the JSON object.
            var startIdx = stdout.IndexOf('{');
            var endIdx = stdout.LastIndexOf('}');
            if (startIdx < 0 || endIdx <= startIdx) return AntigravitySnapshot.Unavailable(DateTimeOffset.UtcNow);
            using var document = JsonDocument.Parse(stdout[startIdx..(endIdx + 1)]);
            return AntigravityQuotaParser.Parse(document.RootElement, DateTimeOffset.UtcNow, "Antigravity CLI");
        }
        finally
        {
            if (!process.HasExited) try { process.Kill(entireProcessTree: true); } catch { }
        }
    }
}
