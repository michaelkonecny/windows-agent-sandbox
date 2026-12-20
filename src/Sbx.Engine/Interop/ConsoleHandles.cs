using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Console;

namespace Sbx.Engine;

/// <summary>The process's console opened directly (CONIN$ / CONOUT$): modes, code pages, size, input events.</summary>
internal sealed unsafe class ConsoleHandles
{
    public const uint EnableProcessedInput = 0x1, EnableLineInput = 0x2, EnableEchoInput = 0x4, EnableWindowInput = 0x8,
        EnableVirtualTerminalInput = 0x200, EnableVirtualTerminalProcessing = 0x4, EnableProcessedOutput = 0x1,
        DisableNewlineAutoReturn = 0x8;

    const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    const uint AttachParentProcess = 0xFFFFFFFF;

    ConsoleHandles(SafeFileHandle input, SafeFileHandle output) { Input = input; Output = output; }

    public SafeFileHandle Input { get; }
    public SafeFileHandle Output { get; }

    /// <summary>Opens CONIN$ and CONOUT$; null when the process has no console.</summary>
    public static ConsoleHandles? Open()
    {
        var input = OpenDevice("CONIN$");
        var output = OpenDevice("CONOUT$");
        if (input.IsInvalid || output.IsInvalid)
        {
            input.Dispose();
            output.Dispose();
            return null;
        }
        return new ConsoleHandles(input, output);
    }

    /// <summary>True when <paramref name="handle"/> is a console (not a pipe or file).</summary>
    public static bool IsConsole(SafeHandle handle) =>
        PInvoke.GetFileType(handle) == FILE_TYPE.FILE_TYPE_CHAR && PInvoke.GetConsoleMode(handle, out _);

    public static uint? Mode(SafeHandle handle) => PInvoke.GetConsoleMode(handle, out var m) ? (uint)m : null;

    public static bool SetMode(SafeHandle handle, uint mode) => PInvoke.SetConsoleMode(handle, (CONSOLE_MODE)mode);

    public static uint InputCodePage { get => PInvoke.GetConsoleCP(); set => PInvoke.SetConsoleCP(value); }

    public static uint OutputCodePage { get => PInvoke.GetConsoleOutputCP(); set => PInvoke.SetConsoleOutputCP(value); }

    /// <summary>(rows, columns) of the visible window; null when unavailable.</summary>
    public (int Rows, int Cols)? WindowSize()
    {
        if (!PInvoke.GetConsoleScreenBufferInfo(Output, out var i)) return null;
        return (i.srWindow.Bottom - i.srWindow.Top + 1, i.srWindow.Right - i.srWindow.Left + 1);
    }

    /// <summary>Waits up to <paramref name="timeoutMs"/> for input, then reads what's queued without blocking.</summary>
    public IReadOnlyList<ConsoleEvent> ReadEvents(int timeoutMs)
    {
        if (PInvoke.WaitForSingleObject(Input, (uint)timeoutMs) != WAIT_EVENT.WAIT_OBJECT_0) return [];
        if (!PInvoke.GetNumberOfConsoleInputEvents(Input, out uint pending) || pending == 0) return [];
        var records = new INPUT_RECORD[Math.Min(pending, 256)];
        if (!PInvoke.ReadConsoleInput(Input, records, out uint read))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot read console input");
        var events = new List<ConsoleEvent>((int)read);
        foreach (var r in records.AsSpan(0, (int)read))
            events.Add(r.EventType switch
            {
                (ushort)PInvoke.KEY_EVENT => ConsoleEvent.Key(r.Event.KeyEvent.uChar.UnicodeChar, r.Event.KeyEvent.bKeyDown, r.Event.KeyEvent.wRepeatCount),
                (ushort)PInvoke.WINDOW_BUFFER_SIZE_EVENT => ConsoleEvent.Resize(),
                _ => ConsoleEvent.Other(),
            });
        return events;
    }

    /// <summary>Detaches from the console (the next spawned process gets none of it).</summary>
    public static bool Detach() => PInvoke.FreeConsole();

    /// <summary>Attaches to the parent process's console.</summary>
    public static bool AttachToParent() => PInvoke.AttachConsole(AttachParentProcess);

    /// <summary>Attaches to the console of process <paramref name="pid"/>.</summary>
    public static bool AttachTo(uint pid) => PInvoke.AttachConsole(pid);

    /// <summary>PIDs of the processes attached to this process's console; empty without a console.</summary>
    public static unsafe IReadOnlyList<uint> ProcessList()
    {
        uint[] pids = new uint[64];
        uint n;
        fixed (uint* p = pids) n = PInvoke.GetConsoleProcessList(p, (uint)pids.Length);
        return n == 0 || n > pids.Length ? [] : pids[..(int)n];
    }

    static SafeFileHandle OpenDevice(string name) => PInvoke.CreateFile(name, GenericRead | GenericWrite,
        FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE, null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, 0, null);
}
