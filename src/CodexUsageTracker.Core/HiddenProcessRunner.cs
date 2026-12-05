using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CodexUsageTracker.Core;

// Runs a console CLI and all of its descendants inside a hidden Win32 desktop
// (plus CREATE_NO_WINDOW and a Job Object) so grandchild console shells such as
// `cmd.exe /c npx.cmd ...` cannot flash windows on the user's interactive desktop.
public static class HiddenProcessRunner
{
    private const uint GenericAll = 0x10000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateSuspended = 0x00000004;
    private const uint HandleFlagInherit = 0x00000001;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const string HiddenDesktopName = "AIQuotaTracker_Hidden";

    public static Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return RunFallbackAsync(executable, arguments, cancellationToken);
        return RunHiddenDesktopAsync(executable, arguments, cancellationToken);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunHiddenDesktopAsync(
        string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var desktop = CreateDesktopW(HiddenDesktopName, null, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
            return await RunFallbackAsync(executable, arguments, cancellationToken);

        SafeFileHandle? outRead = null, outWrite = null, errRead = null, errWrite = null, inRead = null, inWrite = null;
        IntPtr jobHandle = IntPtr.Zero;
        IntPtr processHandle = IntPtr.Zero;

        try
        {
            var sa = new SecurityAttributes { nLength = Marshal.SizeOf<SecurityAttributes>(), bInheritHandle = true };
            if (!CreatePipe(out outRead, out outWrite, ref sa, 0)
                || !CreatePipe(out errRead, out errWrite, ref sa, 0)
                || !CreatePipe(out inRead, out inWrite, ref sa, 0))
            {
                throw new IOException($"Failed to create process pipes (Win32 {Marshal.GetLastWin32Error()}).");
            }

            SetHandleInformation(outRead, HandleFlagInherit, 0);
            SetHandleInformation(errRead, HandleFlagInherit, 0);
            SetHandleInformation(inWrite, HandleFlagInherit, 0);

            var si = new StartupInfo
            {
                cb = Marshal.SizeOf<StartupInfo>(),
                lpDesktop = HiddenDesktopName,
                dwFlags = StartfUseShowWindow | StartfUseStdHandles,
                wShowWindow = 0, // SW_HIDE
                hStdInput = inRead.DangerousGetHandle(),
                hStdOutput = outWrite.DangerousGetHandle(),
                hStdError = errWrite.DangerousGetHandle()
            };

            var commandLine = new StringBuilder(BuildCommandLine(executable, arguments));
            var appName = Path.IsPathRooted(executable) ? executable : null;
            var created = CreateProcessW(
                appName, commandLine, IntPtr.Zero, IntPtr.Zero,
                bInheritHandles: true, CreateNoWindow | CreateSuspended,
                IntPtr.Zero, null, ref si, out var pi);

            var createError = created ? 0 : Marshal.GetLastWin32Error();
            outWrite.Dispose(); outWrite = null;
            errWrite.Dispose(); errWrite = null;
            inRead.Dispose(); inRead = null;
            inWrite.Dispose(); inWrite = null; // Child receives immediate EOF on stdin.

            if (!created)
                throw new IOException($"Could not start process '{executable}' (Win32 {createError}).");

            processHandle = pi.hProcess;

            try
            {
                jobHandle = CreateJobObjectW(IntPtr.Zero, null);
                if (jobHandle != IntPtr.Zero)
                {
                    var limits = new JobObjectExtendedLimitInformation
                    {
                        BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose }
                    };
                    var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
                    var ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(limits, ptr, false);
                        SetInformationJobObject(jobHandle, JobObjectExtendedLimitInformationClass, ptr, (uint)size);
                    }
                    finally { Marshal.FreeHGlobal(ptr); }

                    AssignProcessToJobObject(jobHandle, processHandle);
                }

                _ = ResumeThread(pi.hThread);
            }
            finally
            {
                CloseHandle(pi.hThread);
            }

            using var outStream = new FileStream(outRead, FileAccess.Read);
            using var errStream = new FileStream(errRead, FileAccess.Read);
            outRead = null;
            errRead = null;
            using var outReader = new StreamReader(outStream, Encoding.UTF8);
            using var errReader = new StreamReader(errStream, Encoding.UTF8);

            var stdoutTask = outReader.ReadToEndAsync();
            var stderrTask = errReader.ReadToEndAsync();

            await WaitForProcessExitAsync(processHandle, jobHandle, cancellationToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var exitCode = GetExitCodeProcess(processHandle, out var code) ? unchecked((int)code) : -1;
            return (exitCode, stdout, stderr);
        }
        finally
        {
            if (jobHandle != IntPtr.Zero)
            {
                TerminateJobObject(jobHandle, 1);
                CloseHandle(jobHandle);
            }
            if (processHandle != IntPtr.Zero)
            {
                TerminateProcess(processHandle, 1);
                CloseHandle(processHandle);
            }
            outRead?.Dispose();
            outWrite?.Dispose();
            errRead?.Dispose();
            errWrite?.Dispose();
            inRead?.Dispose();
            inWrite?.Dispose();
            CloseDesktop(desktop);
        }
    }

    private static async Task WaitForProcessExitAsync(IntPtr processHandle, IntPtr jobHandle, CancellationToken cancellationToken)
    {
        var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waitHandle = new NonOwningWaitHandle(processHandle);
        RegisteredWaitHandle? registeredWait = null;

        registeredWait = ThreadPool.RegisterWaitForSingleObject(
            waitHandle,
            (_, _) => exitTcs.TrySetResult(true),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);

        using var cancelReg = cancellationToken.Register(() =>
        {
            if (jobHandle != IntPtr.Zero) TerminateJobObject(jobHandle, 1);
            TerminateProcess(processHandle, 1);
            exitTcs.TrySetCanceled(cancellationToken);
        });

        try
        {
            await exitTcs.Task;
        }
        finally
        {
            registeredWait.Unregister(null);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunFallbackAsync(
        string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start process '{executable}'.");
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        finally
        {
            if (!process.HasExited) try { process.Kill(entireProcessTree: true); } catch { }
        }
    }

    public static string BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var sb = new StringBuilder(QuoteArgument(executable));
        foreach (var arg in arguments)
        {
            sb.Append(' ').Append(QuoteArgument(arg));
        }
        return sb.ToString();
    }

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"')) return arg;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                sb.Append(ch);
            }
        }
        if (backslashes > 0) sb.Append('\\', backslashes * 2);
        return sb.Append('"').ToString();
    }

    private sealed class NonOwningWaitHandle : WaitHandle
    {
        public NonOwningWaitHandle(IntPtr handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string lpszDesktop, string? lpszDevice, IntPtr pDevmode, uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, ref SecurityAttributes lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(SafeFileHandle hObject, uint dwMask, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName, StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo, out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
