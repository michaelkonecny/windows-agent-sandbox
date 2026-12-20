using Microsoft.Win32.SafeHandles;

namespace Sbx.Engine;

/// <summary>The real console of the session host.</summary>
internal sealed class SystemHostConsole : IHostConsole
{
    const uint Utf8 = 65001;

    public static SystemHostConsole Instance { get; } = new();

    public bool InputIsConsole => !Console.IsInputRedirected;
    public Stream StandardInput => Console.OpenStandardInput();
    public Stream StandardOutput => Console.OpenStandardOutput();
    public Stream StandardError => Console.OpenStandardError();

    public IDisposable PreserveModes()
    {
        var console = ConsoleHandles.Open();
        if (console is null) return new Restore(() => { });
        uint? inMode = ConsoleHandles.Mode(console.Input), outMode = ConsoleHandles.Mode(console.Output);
        uint inCp = ConsoleHandles.InputCodePage, outCp = ConsoleHandles.OutputCodePage;
        return new Restore(() =>
        {
            if (inMode is { } i) ConsoleHandles.SetMode(console.Input, i);
            if (outMode is { } o) ConsoleHandles.SetMode(console.Output, o);
            ConsoleHandles.InputCodePage = inCp;
            ConsoleHandles.OutputCodePage = outCp;
            console.Input.Dispose();
            console.Output.Dispose();
        });
    }

    public IDisposable IgnoreCtrlC()
    {
        ConsoleCancelEventHandler handler = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += handler;
        return new Restore(() => Console.CancelKeyPress -= handler);
    }

    public IDisposable Detached()
    {
        var others = ConsoleHandles.ProcessList().Where(pid => pid != (uint)Environment.ProcessId).ToList();
        // Without another process on the console, detaching would destroy it.
        if (others.Count == 0 || !ConsoleHandles.Detach()) return new Restore(() => { });
        return new Restore(() =>
        {
            if (!others.Any(ConsoleHandles.AttachTo))
                throw new ContainerException("cannot reattach to the console after starting the container");
        });
    }

    public IRawConsole EnterRawVt() =>
        new RawConsole(ConsoleHandles.Open() ?? throw new ContainerException("no console to relay"));

    sealed class Restore(Action action) : IDisposable
    {
        bool done;
        public void Dispose()
        {
            if (done) return;
            done = true;
            action();
        }
    }

    sealed class RawConsole : IRawConsole
    {
        readonly ConsoleHandles console;
        readonly uint? inMode, outMode;
        readonly uint inCp, outCp;
        readonly FileStream output;

        public RawConsole(ConsoleHandles console)
        {
            this.console = console;
            inMode = ConsoleHandles.Mode(console.Input);
            outMode = ConsoleHandles.Mode(console.Output);
            inCp = ConsoleHandles.InputCodePage;
            outCp = ConsoleHandles.OutputCodePage;
            // No processed input: Ctrl+C must reach the shell as a byte, not raise a control event here.
            ConsoleHandles.SetMode(console.Input, ConsoleHandles.EnableVirtualTerminalInput | ConsoleHandles.EnableWindowInput);
            // A bare line feed moves down only, as on a VT terminal: the pty adds carriage returns itself, and full-screen
            // programs (Claude Code) move down with bare line feeds; a console that also returned the carriage garbles them.
            ConsoleHandles.SetMode(console.Output, (outMode ?? 0) | ConsoleHandles.EnableProcessedOutput
                | ConsoleHandles.EnableVirtualTerminalProcessing | ConsoleHandles.DisableNewlineAutoReturn);
            ConsoleHandles.InputCodePage = Utf8;
            ConsoleHandles.OutputCodePage = Utf8;
            output = new FileStream(new SafeFileHandle(console.Output.DangerousGetHandle(), ownsHandle: false), FileAccess.Write, 1, false);
        }

        public (int Rows, int Cols)? WindowSize() => console.WindowSize();

        public IReadOnlyList<ConsoleEvent> ReadEvents(int timeoutMs) => console.ReadEvents(timeoutMs);

        public void Write(ReadOnlySpan<byte> bytes)
        {
            output.Write(bytes);
            output.Flush();
        }

        public void Dispose()
        {
            if (inMode is { } i) ConsoleHandles.SetMode(console.Input, i);
            if (outMode is { } o) ConsoleHandles.SetMode(console.Output, o);
            ConsoleHandles.InputCodePage = inCp;
            ConsoleHandles.OutputCodePage = outCp;
            output.Dispose();
            console.Input.Dispose();
            console.Output.Dispose();
        }
    }
}
