using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Sbx.Engine;

/// <summary>Velopack's <see cref="UpdateManager"/>: GitHub Releases (stable only), or the folder <c>SBX_UPDATE_SOURCE</c> names.</summary>
internal sealed class VelopackReleaseSource(IUpdateSource source) : IReleaseSource
{
    public const string Repository = "https://github.com/michaelkonecny/windows-agent-sandbox";

    // Lazy: building an UpdateManager needs a locator, which VelopackApp.Run() sets (Program); one made here otherwise.
    readonly Lazy<UpdateManager> lazyManager = new(() => new UpdateManager(source, Options,
        VelopackLocator.IsCurrentSet ? VelopackLocator.Current : VelopackLocator.CreateDefaultForPlatform()));

    /// <summary>Deltas off: every update downloads the full package (distribution spec, Follow-ups — Delta updates).</summary>
    internal static UpdateOptions Options => new() { MaximumDeltasBeforeFallback = -1 };

    UpdateManager Manager => lazyManager.Value;
    UpdateInfo? found;

    public static VelopackReleaseSource FromEnvironment(Func<string, string?> variable) =>
        new(variable("SBX_UPDATE_SOURCE") is { Length: > 0 } folder
            ? new SimpleFileSource(new DirectoryInfo(folder))
            : new GithubSource(Repository, null, false));

    /// <summary>Which source was chosen (tests).</summary>
    internal IUpdateSource Source => source;

    public bool IsInstalled => Manager.IsInstalled;

    public string? CurrentVersion => Manager.CurrentVersion?.ToString();

    public string? Latest(TimeSpan timeout)
    {
        found = Manager.CheckForUpdatesAsync().WaitAsync(timeout).GetAwaiter().GetResult();
        return found?.TargetFullRelease.Version.ToString();
    }

    public string Download(Action<int> progress)
    {
        found ??= Manager.CheckForUpdatesAsync().GetAwaiter().GetResult() ?? throw new SbxException("no newer release to download");
        Manager.DownloadUpdatesAsync(found, progress).GetAwaiter().GetResult();
        return found.TargetFullRelease.Version.ToString();
    }

    public void ApplyAfterExit()
    {
        var target = found ?? throw new InvalidOperationException("nothing downloaded");
        Manager.WaitExitThenApplyUpdates(target, silent: true, restart: false);
    }
}
