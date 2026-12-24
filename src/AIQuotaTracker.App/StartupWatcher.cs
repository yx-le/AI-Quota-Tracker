using System.Diagnostics;
using System.Windows.Threading;

namespace AIQuotaTracker.App;

internal sealed class StartupWatcher : IDisposable
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool wasRunning;
    public StartupWatcher() { timer.Tick += Tick; timer.Start(); Tick(null, EventArgs.Empty); }
    private void Tick(object? sender, EventArgs e)
    {
        if (!StartupRegistration.IsEnabled) { Application.Current.Shutdown(); return; }
        var running = CodexLocator.IsRunning() || AntigravityLocator.IsRunning() || GeminiAppLocator.IsRunning();
        if (running && !wasRunning)
        {
            if (Mutex.TryOpenExisting(@"Local\AIQuotaTracker", out var active)) active.Dispose();
            else
            {
                try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true }); }
                catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { return; }
            }
        }
        wasRunning = running;
    }
    public void Dispose() => timer.Stop();
}
