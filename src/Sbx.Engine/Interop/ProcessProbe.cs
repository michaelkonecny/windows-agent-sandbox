using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Sbx.Engine;

/// <summary>Process start time, liveness and termination by PID.</summary>
internal static class ProcessProbe
{
    /// <summary>Creation time of a running process; null when no process with that PID is running.</summary>
    public static DateTimeOffset? StartTime(uint pid)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, pid);
        if (h.IsInvalid) return null;
        if (PInvoke.WaitForSingleObject(h, 0) == WAIT_EVENT.WAIT_OBJECT_0) return null;   // exited, handle kept alive by someone
        if (!PInvoke.GetProcessTimes(h, out var created, out _, out _, out _)) return null;
        long ticks = (long)(uint)created.dwHighDateTime << 32 | (uint)created.dwLowDateTime;
        return DateTimeOffset.FromFileTime(ticks).ToUniversalTime();
    }

    public static DateTimeOffset CurrentStartTime() => StartTime((uint)Environment.ProcessId)
        ?? throw new InvalidOperationException("cannot read this process's start time");

    /// <summary>Terminates the process; no-op when it's already gone.</summary>
    public static void Terminate(uint pid, uint exitCode = 1)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, pid);
        if (h.IsInvalid) return;
        if (!PInvoke.TerminateProcess(h, exitCode) && PInvoke.WaitForSingleObject(h, 0) != WAIT_EVENT.WAIT_OBJECT_0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"cannot terminate process {pid}");
    }

    /// <summary>Waits for the process to exit; true when it did (or was already gone) within <paramref name="timeout"/>.</summary>
    public static bool WaitForExit(uint pid, TimeSpan timeout)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, false, pid);
        if (h.IsInvalid) return true;
        return PInvoke.WaitForSingleObject(h, (uint)timeout.TotalMilliseconds) == WAIT_EVENT.WAIT_OBJECT_0;
    }
}
