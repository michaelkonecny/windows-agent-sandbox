using Microsoft.Mxc.Sdk.V1;

namespace Sbx.Engine;

/// <summary>Spawns containers through MXC.</summary>
public sealed class MxcContainerLauncher : IContainerLauncher
{
    readonly Func<ContainerRequest, ProbeOutput> probe;

    public MxcContainerLauncher() : this(MxcContainer.Probe) { }

    internal MxcContainerLauncher(Func<ContainerRequest, ProbeOutput> probe) => this.probe = probe;

    public IContainerProcess Spawn(ContainerSpec spec, Stdio stdio)
    {
        var request = MxcRequestFactory.Build(spec);
        CheckTier(request);
        try
        {
            var process = stdio == Stdio.Inherit
                ? MxcContainer.SpawnWithExtendedOptions(request, new SpawnExtendedOptions { Stdio = SpawnStdio.Inherit })
                : MxcContainer.Spawn(request, new SpawnOptions());
            return new MxcContainerProcess(process);
        }
        catch (MxcException e)
        {
            throw new ContainerException($"cannot start the container: {e.Message}");
        }
    }

    internal void CheckTier(ContainerRequest request)
    {
        ProbeOutput p;
        try { p = probe(request); }
        catch (MxcException e) { throw new ContainerException($"cannot probe the container: {e.Message}"); }
        if (p.Tier != IsolationTier.BaseContainer)
            throw new ContainerException($"MXC offers isolation tier {p.Tier?.ToString() ?? "none"}, sbx needs BaseContainer{(string.IsNullOrEmpty(p.Error) ? "" : $" ({p.Error})")}");
    }
}
