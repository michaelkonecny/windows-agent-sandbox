namespace Sbx.Engine;

/// <summary>Spawns containers; the only way a container starts.</summary>
public interface IContainerLauncher
{
    /// <summary>Refuses any isolation tier but BaseContainer (<see cref="ContainerException"/>).</summary>
    IContainerProcess Spawn(ContainerSpec spec, Stdio stdio);
}
