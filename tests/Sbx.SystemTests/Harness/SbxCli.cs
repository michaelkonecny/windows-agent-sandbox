using System.Diagnostics;
using System.Text;

namespace Sbx.SystemTests;

/// <summary>Runs the installed sbx.exe as a subprocess; every session is time-limited.</summary>
public sealed class SbxCli(string exe)
{
    public static readonly TimeSpan SessionLimit = TimeSpan.FromSeconds(60);

    public string Exe { get; } = exe;

    public SbxResult Run(string cwd, params string[] args) => Run(cwd, null, null, args);

    /// <summary>Runs sbx with <paramref name="stdin"/> piped (or an empty stdin). On timeout: <c>sbx stop</c>, kill, fail.</summary>
    public SbxResult Run(string cwd, string? stdin, IDictionary<string, string?>? env, params string[] args)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        if (env is not null)
            foreach (var (k, v) in env)
            {
                if (v is null) psi.Environment.Remove(k);
                else psi.Environment[k] = v;
            }

        var started = DateTime.UtcNow;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        try
        {
            if (stdin is not null) p.StandardInput.Write(stdin);
            p.StandardInput.Close();
        }
        catch (IOException) { }   // sbx exited before reading (a refusal)

        if (!p.WaitForExit(SessionLimit))
        {
            Run(cwd, "stop");
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail($"sbx {string.Join(' ', args)} ran longer than {SessionLimit.TotalSeconds} s\n--- stdout so far:\n{(stdout.IsCompleted ? Vt.Strip(stdout.Result) : "")}");
        }
        p.WaitForExit();
        return new SbxResult(args, p.ExitCode, stdout.Result, stderr.Result) { Log = SessionLog(args, started) };
    }

    /// <summary>The log of the session a <c>start</c> just ran: the newest session log written since it began.</summary>
    internal static string? SessionLog(string[] args, DateTime started)
    {
        string logs = Path.Combine(SystemSuite.DataFolder, "logs");
        if (args.Length == 0 || args[0] != "start" || !Directory.Exists(logs)) return null;
        var newest = new DirectoryInfo(logs).EnumerateFiles("session-*.log")
            .Where(f => f.LastWriteTimeUtc >= started).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        return newest is null ? null : File.ReadAllText(newest.FullName);
    }

    /// <summary>One piped session: the shell's preamble, <paramref name="lines"/>, then <c>exit 0</c>.</summary>
    public SbxResult Session(Shell shell, string project, IEnumerable<string> lines, IDictionary<string, string?>? env = null, string? config = null)
    {
        string nl = shell.Name == "git-bash" ? "\n" : "\r\n";
        string script = string.Join(nl, shell.Preamble().Concat(lines).Append("exit 0")) + nl;
        string[] args = config is null ? ["start"] : ["start", "--config", config];
        return Run(project, script, env, args);
    }
}
