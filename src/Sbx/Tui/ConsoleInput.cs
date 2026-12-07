using System.Runtime.InteropServices;

namespace Sbx;

/// <summary>Drops keys typed into the console before a session takes it (TUI spec, Start).</summary>
internal static partial class ConsoleInput
{
    const int StdInput = -10;

    public static void Flush() => FlushConsoleInputBuffer(GetStdHandle(StdInput));

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushConsoleInputBuffer(nint handle);
}
