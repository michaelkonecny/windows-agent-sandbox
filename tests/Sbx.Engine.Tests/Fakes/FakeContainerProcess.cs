using System.IO.Pipes;
using System.Text;
using Sbx.Engine;

namespace Sbx.Engine.Tests;

/// <summary>Container process with real pipes: test writes container output, reads what the runner sent to its stdin.</summary>
internal sealed class FakeContainerProcess : IContainerProcess
{
    readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly AnonymousPipeServerStream outServer = new(PipeDirection.Out);
    readonly AnonymousPipeServerStream errServer = new(PipeDirection.Out);
    readonly CapturingStream input = new();

    public FakeContainerProcess()
    {
        Output = new AnonymousPipeClientStream(PipeDirection.In, outServer.ClientSafePipeHandle);
        Error = new AnonymousPipeClientStream(PipeDirection.In, errServer.ClientSafePipeHandle);
        input.Received += OnInput;
    }

    public uint Id => 4242;
    public Stream? Input => input;
    public Stream? Output { get; }
    public Stream? Error { get; }
    public bool Killed { get; private set; }
    public bool InputClosed => input.Closed;
    public byte[] InputBytes => input.Bytes;
    public int KillExitCode { get; set; } = 1;

    /// <summary>Exits with <paramref name="code"/> once stdin received <paramref name="marker"/>.</summary>
    public void ExitWhenInputContains(string marker, int code) { exitMarker = Encoding.UTF8.GetBytes(marker); exitCode = code; }
    byte[]? exitMarker;
    int exitCode;

    public void WriteOutput(string text) { outServer.Write(Encoding.UTF8.GetBytes(text)); outServer.Flush(); }

    public void Exit(int code)
    {
        outServer.Dispose();
        errServer.Dispose();
        exit.TrySetResult(code);
    }

    public Task<int> WaitAsync(CancellationToken ct) => exit.Task.WaitAsync(ct);

    public void Kill() { Killed = true; Exit(KillExitCode); }

    public void Dispose() { }

    void OnInput()
    {
        if (exitMarker is not null && input.Bytes.AsSpan().IndexOf(exitMarker) >= 0) Exit(exitCode);
    }

    sealed class CapturingStream : Stream
    {
        readonly MemoryStream buffer = new();
        public event Action? Received;
        public bool Closed { get; private set; }
        public byte[] Bytes { get { lock (buffer) return buffer.ToArray(); } }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c)
        {
            if (Closed) throw new ObjectDisposedException(nameof(CapturingStream));
            lock (buffer) buffer.Write(b, o, c);
            Received?.Invoke();
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}
