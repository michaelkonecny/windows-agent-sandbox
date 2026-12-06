namespace Sbx.Engine;

/// <summary>A running container's first process.</summary>
public interface IContainerProcess : IDisposable
{
    uint Id { get; }
    /// <summary>Null unless spawned with <see cref="Stdio.Pipes"/>.</summary>
    Stream? Input { get; }
    Stream? Output { get; }
    Stream? Error { get; }
    /// <summary>The exit code.</summary>
    Task<int> WaitAsync(CancellationToken ct);
    /// <summary>Ends the container and everything in it.</summary>
    void Kill();
}
