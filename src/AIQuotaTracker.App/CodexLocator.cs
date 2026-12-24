using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AIQuotaTracker.App;

public static class CodexLocator
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("codex");
        try
        {
            if (processes.Any(process => { try { return !process.HasExited; } catch (InvalidOperationException) { return false; } }))
                return true;
        }
        finally { foreach (var process in processes) process.Dispose(); }

        var desktop = Process.GetProcessesByName("ChatGPT");
        try
        {
            foreach (var process in desktop)
            {
                try
                {
                    if (process.HasExited) continue;
                    var path = ReadExecutablePath((uint)process.Id);
                    if (path is not null && path.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { foreach (var process in desktop) process.Dispose(); }
        return false;
    }

    private static string? ReadExecutablePath(uint pid)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(512);
            var size = sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) && size > 0 ? sb.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    public static string? Find(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = Path.Combine(directory.Trim('"'), "codex.exe");
            if (File.Exists(path)) return path;
        }
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        if (Directory.Exists(desktop))
        {
            var found = Directory.EnumerateFiles(desktop, "codex.exe", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (found is not null) return found;
        }
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai");
        if (Directory.Exists(npm)) return Directory.EnumerateFiles(npm, "codex.exe", SearchOption.AllDirectories).FirstOrDefault();
        return null;
    }
}
