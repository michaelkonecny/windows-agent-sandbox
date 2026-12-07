using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.Threading;

namespace Sbx.SystemTests;

/// <summary>Host-side process queries — never asking the sandbox.</summary>
internal static unsafe class HostProcesses
{
    const uint StillActive = 259;

    /// <summary>(pid, parent pid, exe name) of every process.</summary>
    public static List<(uint Pid, uint Parent, string Name)> Snapshot()
    {
        using var snap = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        var list = new List<(uint, uint, string)>();
        var e = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
        if (!PInvoke.Process32FirstW(snap, ref e)) return list;
        do list.Add((e.th32ProcessID, e.th32ParentProcessID, e.szExeFile.ToString()));
        while (PInvoke.Process32NextW(snap, ref e));
        return list;
    }

    /// <summary>Every process below <paramref name="pid"/> (not including it).</summary>
    public static List<uint> Descendants(uint pid)
    {
        var all = Snapshot();
        var found = new List<uint>();
        var frontier = new Queue<uint>([pid]);
        while (frontier.Count > 0)
        {
            uint p = frontier.Dequeue();
            foreach (var c in all.Where(x => x.Parent == p && x.Pid != p && !found.Contains(x.Pid)))
            {
                found.Add(c.Pid);
                frontier.Enqueue(c.Pid);
            }
        }
        return found;
    }

    public static bool Alive(uint pid)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        return !h.IsInvalid && PInvoke.GetExitCodeProcess(h, out uint code) && code == StillActive;
    }

    /// <summary>Waits until none of <paramref name="pids"/> runs; returns the ones still running after <paramref name="timeout"/>.</summary>
    public static List<uint> WaitGone(IEnumerable<uint> pids, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        List<uint> alive;
        do
        {
            alive = pids.Where(Alive).ToList();
            if (alive.Count == 0) break;
            Thread.Sleep(100);
        } while (DateTime.UtcNow < until);
        return alive;
    }

    /// <summary>(elevated, AppContainer package SID or null) of a process; null when its token can't be read.</summary>
    public static (bool Elevated, string? PackageSid)? Token(uint pid)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsInvalid || !PInvoke.OpenProcessToken(h, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token)) return null;
        using (token)
        {
            TOKEN_ELEVATION elevation;
            if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenElevation, &elevation, (uint)sizeof(TOKEN_ELEVATION), out _)) return null;
            byte* buffer = stackalloc byte[256];
            string? sid = null;
            if (PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenAppContainerSid, buffer, 256, out _))
            {
                var info = (TOKEN_APPCONTAINER_INFORMATION*)buffer;
                if (info->TokenAppContainer.Value != null && PInvoke.ConvertSidToStringSid(info->TokenAppContainer, out PWSTR s))
                {
                    sid = s.ToString();
                    PInvoke.LocalFree((HLOCAL)(IntPtr)s.Value);
                }
            }
            return (elevation.TokenIsElevated != 0, sid);
        }
    }

    public static void Kill(uint pid)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, false, pid);
        if (!h.IsInvalid) PInvoke.TerminateProcess(h, 1);
    }

}
