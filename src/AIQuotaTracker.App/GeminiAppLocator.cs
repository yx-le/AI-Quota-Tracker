using System.Diagnostics;

namespace AIQuotaTracker.App;

public static class GeminiAppLocator
{
    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("Gemini");
        try
        {
            return processes.Any(process =>
            {
                try { return !process.HasExited; }
                catch (InvalidOperationException) { return false; }
            });
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }
}
