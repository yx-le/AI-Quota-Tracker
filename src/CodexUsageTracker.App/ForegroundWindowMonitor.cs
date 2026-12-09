using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexUsageTracker.App;

internal sealed class ForegroundWindowMonitor
{
    private IntPtr lastHwnd;
    private string lastProcessName = "";
    private string? lastExecutablePath;
    private readonly StringBuilder titleBuffer = new(256);
    private readonly StringBuilder pathBuffer = new(512);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    public string? ReadCurrentGroup()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;

        if (hwnd != lastHwnd)
        {
            lastHwnd = hwnd;
            lastProcessName = "";
            lastExecutablePath = null;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0)
            {
                lastExecutablePath = ReadExecutablePath(pid);
                if (!string.IsNullOrEmpty(lastExecutablePath))
                    lastProcessName = Path.GetFileNameWithoutExtension(lastExecutablePath);
                else
                {
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        lastProcessName = proc.ProcessName;
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }

        var title = ReadWindowTitle(hwnd);
        return ForegroundAppMatcher.Classify(lastProcessName, lastExecutablePath, title);
    }

    private string ReadWindowTitle(IntPtr hwnd)
    {
        titleBuffer.Clear();
        var len = GetWindowText(hwnd, titleBuffer, titleBuffer.Capacity);
        return len > 0 ? titleBuffer.ToString() : "";
    }

    private string? ReadExecutablePath(uint pid)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            pathBuffer.Clear();
            var size = pathBuffer.Capacity;
            return QueryFullProcessImageName(handle, 0, pathBuffer, ref size) && size > 0 ? pathBuffer.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }
}
