using System.Diagnostics;
using System.Text;

namespace Sbx.SystemTests;

/// <summary>An <c>sbx</c> process left running (e.g. a session the test stops from outside).</summary>
public sealed class RunningSbx : IDisposable
{
    readonly Process process;
    readonly StringBuilder stdout = new(), stderr = new();
    readonly string[] args;
    readonly DateTime started = DateTime.UtcNow;

    RunningSbx(Process process, string[] args)
    {
        this.process = process;
        this.args = args;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public uint Pid => (uint)process.Id;
    public string Stdout { get { lock (stdout) return stdout.ToString(); } }

    /// <summary>Starts sbx with <paramref name="script"/> on stdin; stdin stays open until <see cref="CloseInput"/>.</summary>
    public static RunningSbx Launch(string exe, string cwd, string? script, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        var running = new RunningSbx(p, args);
        if (script is not null)
        {
            p.StandardInput.Write(script);
            p.StandardInput.Flush();
        }
        return running;
    }

    public void CloseInput() => process.StandardInput.Close();

    /// <summary>Types more of the script.</summary>
    public void Write(string text)
    {
        process.StandardInput.Write(text);
        process.StandardInput.Flush();
    }

    /// <summary>Waits until stdout contains <paramref name="text"/>.</summary>
    public void WaitForOutput(string text, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? SbxCli.SessionLimit);
        while (!Vt.Strip(Stdout).Contains(text))
        {
            if (DateTime.UtcNow > until) Assert.Fail($"no '{text}' from sbx {string.Join(' ', args)}\n--- stdout:\n{Vt.Strip(Stdout)}");
            if (process.HasExited && !Vt.Strip(Stdout).Contains(text))
            {
                Thread.Sleep(200);
                if (!Vt.Strip(Stdout).Contains(text))
                    Assert.Fail($"sbx {string.Join(' ', args)} exited ({process.ExitCode}) before '{text}'\n--- stdout:\n{Vt.Strip(Stdout)}\n--- stderr:\n{stderr}");
            }
            Thread.Sleep(100);
        }
    }

    public SbxResult Finish(TimeSpan? timeout = null)
    {
        if (!process.WaitForExit(timeout ?? SbxCli.SessionLimit))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"sbx {string.Join(' ', args)} did not finish\n--- stdout:\n{Vt.Strip(Stdout)}");
        }
        process.WaitForExit();
        lock (stderr) return new SbxResult(args, process.ExitCode, Stdout, stderr.ToString()) { Log = SbxCli.SessionLog(args, started) };
    }

    public bool HasExited => process.HasExited;

    bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        process.Dispose();
    }
}
