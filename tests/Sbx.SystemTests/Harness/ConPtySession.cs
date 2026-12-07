using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Console;
using Windows.Win32.System.Threading;

namespace Sbx.SystemTests;

/// <summary>
/// A console the test types into: <c>cmd.exe</c> hosted in a ConPTY (pseudo-console) the test creates. The hosted cmd sees
/// a real console, so a typed <c>sbx start</c> takes the terminal path exactly as when a person types it.
/// </summary>
/// <remarks>No Job Object around cmd — MXC launches fail inside one. <see cref="Dispose"/> kills cmd's process tree instead.</remarks>
public sealed unsafe class ConPtySession : IDisposable
{
    public const string Enter = "\r", Backspace = "\x7f", Up = "\x1b[A", Tab = "\t", CtrlC = "\x03";
    public const string HostPrompt = "HOST>";

    readonly HPCON console;
    readonly FileStream input, output;
    readonly SafeFileHandle process;
    readonly MemoryStream raw = new();
    readonly StringBuilder text = new();
    readonly Decoder decoder = Encoding.UTF8.GetDecoder();
    readonly Lock gate = new();
    string held = "";
    int position;
    bool consoleClosed, disposed;

    public uint Pid { get; }

    public ConPtySession(string cwd, short cols = 400, short rows = 50, string command = "cmd.exe /q /k prompt HOST$G")
    {
        if (!PInvoke.CreatePipe(out var ptyIn, out var inWrite, null, 0) || !PInvoke.CreatePipe(out var outRead, out var ptyOut, null, 0))
            throw new System.ComponentModel.Win32Exception();
        HPCON hpc;
        var hr = PInvoke.CreatePseudoConsole(new COORD { X = cols, Y = rows }, (HANDLE)ptyIn.DangerousGetHandle(), (HANDLE)ptyOut.DangerousGetHandle(), 0, &hpc);
        if (hr.Failed) throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{hr.Value:X8}");
        console = hpc;
        ptyIn.Dispose();
        ptyOut.Dispose();
        input = new FileStream(inWrite, FileAccess.Write, 1);
        output = new FileStream(outRead, FileAccess.Read, 1);

        nuint size = 0;
        PInvoke.InitializeProcThreadAttributeList(default, 1, 0, &size);
        byte* attrs = stackalloc byte[(int)size];
        var list = new LPPROC_THREAD_ATTRIBUTE_LIST(attrs);
        if (!PInvoke.InitializeProcThreadAttributeList(list, 1, 0, &size)) throw new System.ComponentModel.Win32Exception();
        try
        {
            // The HPCON itself, not a pointer to it.
            if (!PInvoke.UpdateProcThreadAttribute(list, 0, PInvoke.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, (void*)hpc.Value, (nuint)sizeof(nint), null, null))
                throw new System.ComponentModel.Win32Exception();
            var si = new STARTUPINFOEXW { lpAttributeList = list };
            si.StartupInfo.cb = (uint)sizeof(STARTUPINFOEXW);
            si.StartupInfo.dwFlags = STARTUPINFOW_FLAGS.STARTF_USESTDHANDLES;   // null std handles: the ConPTY's
            // Children inherit "ignore Ctrl+C"; whatever launched the tests may have set it.
            PInvoke.SetConsoleCtrlHandler(null, false);
            PROCESS_INFORMATION pi;
            fixed (char* cmdLine = command + "\0")
            fixed (char* dir = cwd)
            {
                if (!PInvoke.CreateProcess(null, new PWSTR(cmdLine), null, null, false,
                        PROCESS_CREATION_FLAGS.EXTENDED_STARTUPINFO_PRESENT, null, new PCWSTR(dir), (STARTUPINFOW*)&si, &pi))
                    throw new System.ComponentModel.Win32Exception();
            }
            PInvoke.CloseHandle(pi.hThread);
            process = new SafeFileHandle(pi.hProcess, ownsHandle: true);
            Pid = pi.dwProcessId;
        }
        finally { PInvoke.DeleteProcThreadAttributeList(list); }
        new Thread(Pump) { IsBackground = true, Name = "conpty-read" }.Start();
    }

    void Pump()
    {
        var buffer = new byte[4096];
        var chars = new char[8192];
        try
        {
            int n;
            while ((n = output.Read(buffer)) > 0)
                lock (gate)
                {
                    raw.Write(buffer, 0, n);
                    int c = decoder.GetChars(buffer, 0, n, chars, 0);
                    Feed(new string(chars, 0, c));
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    /// <summary>Strips VT incrementally, holding back a tail that may be an unfinished sequence.</summary>
    void Feed(string chunk)
    {
        string t = held + chunk;
        int esc = t.LastIndexOf('\x1b');
        if (esc >= 0 && !Vt.CompleteAt(t, esc)) { held = t[esc..]; t = t[..esc]; }
        else held = "";
        text.Append(Vt.Strip(t));
    }

    public void Type(string keys)
    {
        input.Write(Encoding.UTF8.GetBytes(keys));
        input.Flush();
    }

    public void Line(string line) => Type(line + Enter);

    /// <summary>Everything shown so far, VT stripped.</summary>
    public string Text { get { lock (gate) return text.ToString(); } }

    public byte[] Raw { get { lock (gate) return raw.ToArray(); } }

    /// <summary>
    /// Waits for <paramref name="pattern"/> (regex, multiline) on screen after the last match, and consumes up to it — later
    /// waits scan forward.
    /// </summary>
    public Match Expect(string pattern, TimeSpan? timeout = null)
    {
        var regex = new Regex(pattern, RegexOptions.Multiline);
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            string seen;
            lock (gate)
            {
                string all = text.ToString();
                var m = regex.Match(all, position);
                if (m.Success) { position = m.Index + m.Length; return m; }
                seen = all[position..];
            }
            if (DateTime.UtcNow > until)
                throw new Xunit.Sdk.XunitException($"no /{pattern}/ within {(timeout ?? TimeSpan.FromSeconds(30)).TotalSeconds} s; unconsumed screen text:\n{(seen.Length > 3000 ? seen[^3000..] : seen)}");
            Thread.Sleep(50);
        }
    }

    /// <summary>Waits for a literal <paramref name="text"/> on screen; see <see cref="Expect"/>.</summary>
    public Match ExpectText(string text, TimeSpan? timeout = null) => Expect(Regex.Escape(text), timeout);

    public void Resize(short cols, short rows)
    {
        var hr = PInvoke.ResizePseudoConsole(console, new COORD { X = cols, Y = rows });
        if (hr.Failed) throw new InvalidOperationException($"ResizePseudoConsole failed: 0x{hr.Value:X8}");
    }

    /// <summary>Waits for the hosted process to exit; false on timeout.</summary>
    public bool WaitForExit(TimeSpan timeout) =>
        PInvoke.WaitForSingleObject(process, (uint)timeout.TotalMilliseconds) == WAIT_EVENT.WAIT_OBJECT_0;

    /// <summary>Closes the pseudo-console as closing a terminal window would; processes are left to react on their own.</summary>
    public void CloseConsole()
    {
        if (consoleClosed) return;
        consoleClosed = true;
        PInvoke.ClosePseudoConsole(console);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (uint pid in HostProcesses.Descendants(Pid).Prepend(Pid)) HostProcesses.Kill(pid);
        CloseConsole();
        input.Dispose();
        output.Dispose();
        process.Dispose();
    }
}
