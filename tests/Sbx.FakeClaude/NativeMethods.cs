using System.Runtime.InteropServices;

namespace Sbx.FakeClaude;

/// <summary>What <c>--stp-probe</c> calls: Claude Code's audio module's bad <c>SetThreadPriority</c> (specs/workarounds/claude-voice/spec.md).</summary>
internal static class NativeMethods
{
    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetThreadPriority(nint thread, int priority);
}
