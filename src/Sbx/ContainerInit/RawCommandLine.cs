using System.Runtime.InteropServices;

namespace Sbx;

/// <summary>
/// This process's command line exactly as it was started (<c>GetCommandLineW</c>). <see cref="Environment.CommandLine"/>
/// is rebuilt from the parsed arguments and loses the shell command line's quoting. Local to ContainerInit, which must
/// not load Sbx.Engine (where Interop lives).
/// </summary>
internal static partial class RawCommandLine
{
    public static string Get() => Marshal.PtrToStringUni(GetCommandLineW()) ?? Environment.CommandLine;

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCommandLineW();
}
