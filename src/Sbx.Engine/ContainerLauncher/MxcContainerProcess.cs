using Microsoft.Mxc.Sdk.V1;

namespace Sbx.Engine;

/// <summary>An MXC process behind <see cref="IContainerProcess"/>. Streams are taken once, at construction — fetched later they
/// raced with the wait and sometimes never arrived (spike launcher).</summary>
internal sealed class MxcContainerProcess : IContainerProcess
{
    readonly MxcProcess process;

    public MxcContainerProcess(MxcProcess process)
    {
        this.process = process;
        Input = process.StandardInput;
        Output = process.StandardOutput;
        Error = process.StandardError;
    }

    public uint Id => process.Id;
    public Stream? Input { get; }
    public Stream? Output { get; }
    public Stream? Error { get; }

    public async Task<int> WaitAsync(CancellationToken ct) => (await process.WaitAsync(ct)).ExitCode;

    public void Kill()
    {
        try { process.Kill(); }
        catch (MxcException) { }   // already gone
    }

    public void Dispose() => process.Dispose();
}
