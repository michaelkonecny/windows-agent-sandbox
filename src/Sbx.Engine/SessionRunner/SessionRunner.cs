namespace Sbx.Engine;

/// <summary>Runs one session's container on the host console: spawn, connect, wait, stop. Runs in the session host.</summary>
public static class SessionRunner
{
    const int InputPollMs = 100;
    static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Blocks until the shell exits or <paramref name="stop"/> is set (then kills the container); returns the shell's exit code.
    /// <paramref name="started"/> gets the container's PID once it runs. Console modes are restored in every case.
    /// </summary>
    public static int Run(IContainerLauncher launcher, ContainerSpec spec, AttachMode mode, WaitHandle stop, Action<uint>? started = null) =>
        Run(launcher, spec, mode, stop, started, SystemHostConsole.Instance);

    internal static int Run(IContainerLauncher launcher, ContainerSpec spec, AttachMode mode, WaitHandle stop, Action<uint>? started, IHostConsole console)
    {
        using var ctrlC = console.IgnoreCtrlC();
        if (mode == AttachMode.Inherit)
        {
            using var modes = console.PreserveModes();
            using var process = launcher.Spawn(spec, Stdio.Inherit);
            started?.Invoke(process.Id);
            return WaitOrStop(process, stop);
        }

        IContainerProcess relayed;
        using (console.Detached()) relayed = launcher.Spawn(spec, Stdio.Pipes);
        using (relayed)
        {
            started?.Invoke(relayed.Id);
            return console.InputIsConsole ? RelayConsole(relayed, console, stop) : RelayPipes(relayed, console, stop);
        }
    }

    /// <summary>VT relay: host console (raw VT) ↔ ptybridge's pipes; resizes sent in-band.</summary>
    static int RelayConsole(IContainerProcess process, IHostConsole console, WaitHandle stop)
    {
        using var raw = console.EnterRawVt();
        var writeLock = new object();
        void ToConsole(ReadOnlySpan<byte> b) { lock (writeLock) raw.Write(b); }

        var output = Task.Run(() => Pump(process.Output!, ToConsole));
        var error = Task.Run(() => Pump(process.Error!, ToConsole));
        using var done = new CancellationTokenSource();
        Exception? inputFailure = null;
        var input = new Thread(() =>
        {
            try { PumpConsoleInput(raw, process.Input!, done.Token); }
            catch (Exception e) { inputFailure = e; process.Kill(); }
        }) { IsBackground = true, Name = "sbx console input" };
        input.Start();

        int exitCode;
        try { exitCode = WaitOrStop(process, stop); }
        finally
        {
            done.Cancel();
            input.Join(TimeSpan.FromSeconds(2));
            Task.WaitAll([output, error], DrainTimeout);
        }
        if (inputFailure is not null) throw new ContainerException($"console relay failed: {inputFailure.Message}");
        return exitCode;
    }

    static void PumpConsoleInput(IRawConsole raw, Stream toContainer, CancellationToken done)
    {
        var encoder = new ConsoleInputEncoder();
        (int, int)? sent = null;
        (int Rows, int Cols)? SizeIfChanged()
        {
            var now = raw.WindowSize();
            if (now is null || now == sent) return null;
            sent = now;
            return now;
        }
        void Send(byte[] bytes)
        {
            if (bytes.Length == 0) return;
            try
            {
                toContainer.Write(bytes);
                toContainer.Flush();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }   // shell gone: the wait ends the session
        }

        Send(encoder.Encode([ConsoleEvent.Resize()], SizeIfChanged));
        while (!done.IsCancellationRequested)
        {
            var events = raw.ReadEvents(InputPollMs);
            if (done.IsCancellationRequested) break;
            Send(encoder.Encode([.. events, ConsoleEvent.Resize()], SizeIfChanged));   // also polls the size: not every terminal sends resize events
        }
    }

    /// <summary>Non-console stdin: bytes through as they are; EOF closes the container's stdin.</summary>
    static int RelayPipes(IContainerProcess process, IHostConsole console, WaitHandle stop)
    {
        var output = Task.Run(() => Copy(process.Output!, console.StandardOutput));
        var error = Task.Run(() => Copy(process.Error!, console.StandardError));
        _ = Task.Run(() =>
        {
            try { Copy(console.StandardInput, process.Input!); }
            finally
            {
                try { process.Input!.Dispose(); } catch (IOException) { }
            }
        });
        int exitCode = WaitOrStop(process, stop);
        Task.WaitAll([output, error], DrainTimeout);
        return exitCode;
    }

    static int WaitOrStop(IContainerProcess process, WaitHandle stop)
    {
        var exit = process.WaitAsync(CancellationToken.None);
        int signalled = WaitHandle.WaitAny([stop, ((IAsyncResult)exit).AsyncWaitHandle]);
        if (signalled == 0 && !exit.IsCompleted)
        {
            process.Kill();
            if (!exit.Wait(KillTimeout)) throw new ContainerException("the container did not end after being killed");
        }
        return exit.GetAwaiter().GetResult();
    }

    static void Pump(Stream from, Action<ReadOnlySpan<byte>> to)
    {
        byte[] buffer = new byte[8192];
        try
        {
            int n;
            while ((n = from.Read(buffer, 0, buffer.Length)) > 0) to(buffer.AsSpan(0, n));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    static void Copy(Stream from, Stream to) => Pump(from, b =>
    {
        to.Write(b);
        to.Flush();
    });
}
