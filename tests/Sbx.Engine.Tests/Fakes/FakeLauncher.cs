using System.IO.Pipes;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>A launcher that records how it was asked to spawn and hands out one <see cref="FakeContainerProcess"/>.</summary>
internal sealed class FakeLauncher : IContainerLauncher
{
    public FakeContainerProcess Process { get; } = new();
    public Stdio? SpawnedWith { get; private set; }
    public ContainerSpec? Spec { get; private set; }
    public Action? OnSpawn { get; set; }

    public IContainerProcess Spawn(ContainerSpec spec, Stdio stdio)
    {
        OnSpawn?.Invoke();
        SpawnedWith = stdio;
        Spec = spec;
        return Process;
    }
}
