using System.Runtime.CompilerServices;
using Velopack;

namespace Sbx;

public static class Program
{
    public static int Main(string[] args) => Dispatch(args, RawCommandLine.Get());

    /// <summary>Container init is dispatched first, before any engine, MXC or Velopack code loads.</summary>
    internal static int Dispatch(string[] args, string rawCommandLine) =>
        args.Length > 0 && args[0] == ContainerInitCommand.Verb
            ? ContainerInitCommand.Run(rawCommandLine)
            : RunCli(args);

    /// <summary>
    /// Velopack first: run with a hook argument (<c>--veloapp-install</c> etc., distribution spec) it runs the hook and exits
    /// the process inside <c>Run()</c>. Updates apply only through <c>sbx update</c>, never on startup.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunCli(string[] args)
    {
        VelopackApp.Build()
            .SetArgs(args)
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => CliApp.RunHook("install", e => e.AfterInstall()))
            .OnBeforeUninstallFastCallback(_ => CliApp.RunHook("uninstall", e => e.BeforeUninstall()))
            .Run();
        return CliApp.Run(args);
    }
}
