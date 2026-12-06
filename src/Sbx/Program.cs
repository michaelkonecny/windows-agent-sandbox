using System.Runtime.CompilerServices;

namespace Sbx;

public static class Program
{
    public static int Main(string[] args) => Dispatch(args, RawCommandLine.Get());

    /// <summary>Container init is dispatched first, before any engine or MXC code loads.</summary>
    internal static int Dispatch(string[] args, string rawCommandLine) =>
        args.Length > 0 && args[0] == ContainerInitCommand.Verb
            ? ContainerInitCommand.Run(rawCommandLine)
            : RunCli(args);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunCli(string[] args) => CliApp.Run(args);
}
