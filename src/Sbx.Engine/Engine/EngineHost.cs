using Microsoft.Extensions.Logging;

namespace Sbx.Engine;

/// <summary>Everything the engine reaches outside itself; tests swap in fakes.</summary>
internal sealed record EngineHost(
    DataFolder Data,
    InstallLayout Install,
    IShellHost ShellHost,
    Action PlatformCheck,
    IContainerLauncher Launcher,
    IHostConsole Console,
    ILoggerFactory Logs,
    Func<ILogger, CancellationToken, Task<SessionProxy>> StartProxy,
    Func<IReadOnlyDictionary<string, string>> LogonEnvironment,
    IReleaseSource Releases,
    IUserPathStore UserPath,
    Func<DateTimeOffset> Now,
    Func<string, string?> Variable)
{
    public static EngineHost Default(ILoggerFactory logs) => new(
        DataFolder.Default(),
        InstallLayout.Current(),
        DiskShellHost.Instance,
        ContainerPlatform.Check,
        new MxcContainerLauncher(),
        SystemHostConsole.Instance,
        logs,
        (log, ct) => SessionProxy.StartAsync(NetworkPreset.ClaudeApiOnly, log, ct),
        Sbx.Engine.LogonEnvironment.ForCurrentUser,
        VelopackReleaseSource.FromEnvironment(Environment.GetEnvironmentVariable),
        RegistryUserPathStore.Instance,
        () => DateTimeOffset.UtcNow,
        Environment.GetEnvironmentVariable);
}
