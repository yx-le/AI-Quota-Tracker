using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CodexUsageTracker.App;

public sealed record AntigravityServer(int Pid, string CsrfToken, IReadOnlyList<(string Host, int Port)> Endpoints);

// Finds the user's own running Antigravity language server. Read-only, current-user only,
// and quietly returns nothing when Windows denies access.
public static class AntigravityLocator
{
    private static readonly string[] ProcessNames = { "Antigravity", "language_server_windows_x64", "agy" };

    public static string? FindCli(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        var names = new[] { "agy.exe", "agy.cmd" };
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var name in names)
            {
                var path = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(path)) return path;
            }
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Antigravity"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Antigravity"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm")
        };
        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var name in names)
            {
                try
                {
                    var found = Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (found is not null) return found;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    public static bool IsRunning()
    {
        foreach (var name in ProcessNames)
        {
            var processes = Process.GetProcessesByName(name);
            try { if (processes.Any(process => { try { return !process.HasExited; } catch (InvalidOperationException) { return false; } })) return true; }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    public static IReadOnlyList<AntigravityServer> DiscoverLocalServers()
    {
        var result = new List<AntigravityServer>();
        var envAddr = Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS");
        var envToken = Environment.GetEnvironmentVariable("ANTIGRAVITY_CSRF_TOKEN");
        if (!string.IsNullOrWhiteSpace(envAddr) && !string.IsNullOrWhiteSpace(envToken))
        {
            var trimmed = envAddr.Trim();
            var colon = trimmed.LastIndexOf(':');
            if (colon > 0 && int.TryParse(trimmed[(colon + 1)..], out var envPort) && envPort is > 0 and <= 65535)
                result.Add(new AntigravityServer(0, envToken.Trim(), new[] { (trimmed[..colon], envPort) }));
        }

        var processes = Process.GetProcesses();
        try
        {
            var listening = ListeningLoopbackPorts();
            foreach (var process in processes)
            {
                try
                {
                    var name = process.ProcessName;
                    if (!name.Contains("language_server", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("antigravity", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("agy", StringComparison.OrdinalIgnoreCase)) continue;
                    var command = ReadCommandLine(process.Id);
                    var match = command is null ? null : Regex.Match(command, @"--csrf[_-]token[ =]+""?([^\s""]+)""?", RegexOptions.IgnoreCase);
                    if (match is not { Success: true }) continue;
                    var endpoints = listening.Where(item => item.Pid == process.Id).Select(item => (item.Host, item.Port)).ToList();
                    foreach (Match portMatch in Regex.Matches(command!, @"--(?:extension_server_port|port|listen_port|https_port|http_port)[ =]+(\d+)", RegexOptions.IgnoreCase))
                        if (int.TryParse(portMatch.Groups[1].Value, out var cmdPort) && cmdPort is > 0 and <= 65535)
                            endpoints.Add(("127.0.0.1", cmdPort));
                    var distinct = endpoints.Distinct().ToArray();
                    if (distinct.Length > 0) result.Add(new AntigravityServer(process.Id, match.Groups[1].Value, distinct));
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return result;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int size, out int returned);
    private const uint QueryLimited = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    // ProcessCommandLineInformation (Win8.1+) returns the command line directly from the kernel
    // using only PROCESS_QUERY_LIMITED_INFORMATION, without needing PROCESS_VM_READ or PEB offsets.
    private static string? ReadCommandLine(int pid)
    {
        var handle = OpenProcess(QueryLimited, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var size = 4096;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out var needed);
                    if (status == 0)
                    {
                        var length = Marshal.ReadInt16(buffer) & 0xFFFF;
                        var textPtr = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                        return length > 0 && textPtr != IntPtr.Zero ? Marshal.PtrToStringUni(textPtr, length / 2) : null;
                    }
                    if (needed > size && needed <= 65536) { size = needed; continue; }
                    return null;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);

    private static List<(int Pid, string Host, int Port)> ListeningLoopbackPorts()
    {
        var found = new List<(int, string, int)>();
        // IPv4 (AF_INET = 2), MIB_TCPROW_OWNER_PID = 24 bytes
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        if (size > 0)
        {
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(memory, ref size, false, 2, 3, 0) == 0)
                {
                    var count = Marshal.ReadInt32(memory);
                    for (var i = 0; i < count; i++)
                    {
                        var row = memory + 4 + i * 24;
                        var address = (uint)Marshal.ReadInt32(row, 4);
                        var rawPort = (uint)Marshal.ReadInt32(row, 8) & 0xFFFF;
                        var pid = Marshal.ReadInt32(row, 20);
                        if (address is not (0x0100007F or 0)) continue;
                        found.Add((pid, "127.0.0.1", (int)(((rawPort & 0xFF) << 8) | (rawPort >> 8))));
                    }
                }
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        // IPv6 (AF_INET6 = 23), MIB_TCP6ROW_OWNER_PID = 56 bytes
        size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 23, 3, 0);
        if (size > 0)
        {
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(memory, ref size, false, 23, 3, 0) == 0)
                {
                    var count = Marshal.ReadInt32(memory);
                    var addr = new byte[16];
                    for (var i = 0; i < count; i++)
                    {
                        var row = memory + 4 + i * 56;
                        Marshal.Copy(row, addr, 0, 16);
                        var zeros = true; for (var b = 0; b < 15; b++) if (addr[b] != 0) { zeros = false; break; }
                        if (!zeros || addr[15] is not (0 or 1)) continue;
                        var rawPort = (uint)Marshal.ReadInt32(row, 20) & 0xFFFF;
                        var pid = Marshal.ReadInt32(row, 52);
                        found.Add((pid, "[::1]", (int)(((rawPort & 0xFF) << 8) | (rawPort >> 8))));
                    }
                }
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        return found;
    }
}
