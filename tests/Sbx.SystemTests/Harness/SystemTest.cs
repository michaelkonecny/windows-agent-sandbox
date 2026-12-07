using System.Text.RegularExpressions;

namespace Sbx.SystemTests;

/// <summary>Base of every system test class: the suite, the CLI, and parsers for <c>status</c> and <c>list</c>.</summary>
[Collection("system")]
public abstract partial class SystemTest(SystemSuite suite) : IDisposable
{
    readonly List<RunningSbx> running = [];

    protected SystemSuite Suite { get; } = suite;
    protected SbxCli Sbx => Suite.Sbx;

    /// <summary>A fresh project folder (unique name), with <c>secret.txt</c> and no config.</summary>
    protected string NewProject(string stem = "proj") => Suite.NewProject($"{stem}-{Guid.NewGuid().ToString("N")[..6]}");

    protected RunningSbx Launch(string cwd, string? script, params string[] args)
    {
        var r = RunningSbx.Launch(Sbx.Exe, cwd, script, args);
        running.Add(r);
        return r;
    }

    [GeneratedRegex(@"session \S+: sbx start PID (\d+), container PID (\d+|-), proxy port (\d+|-)")]
    private static partial Regex SessionLine();

    [GeneratedRegex(@"^profile:\s+(.+?) \(", RegexOptions.Multiline)]
    private static partial Regex ProfileLine();

    /// <summary>Live sessions of a sandbox, from <c>sbx status</c>.</summary>
    protected List<(uint Host, uint Container, int? Port)> Sessions(string project, string? config = null)
    {
        var r = config is null ? Sbx.Run(project, "status") : Sbx.Run(project, "status", "--config", config);
        r.ExpectCode(0);
        return [.. SessionLine().Matches(r.Stdout).Select(m => (
            uint.Parse(m.Groups[1].Value),
            m.Groups[2].Value == "-" ? 0u : uint.Parse(m.Groups[2].Value),
            m.Groups[3].Value == "-" ? (int?)null : int.Parse(m.Groups[3].Value)))];
    }

    /// <summary>The sandbox's profile folder, from <c>sbx status</c>; null before its first start.</summary>
    protected string? ProfileOf(string project, string? config = null)
    {
        var r = config is null ? Sbx.Run(project, "status") : Sbx.Run(project, "status", "--config", config);
        var m = ProfileLine().Match(r.Stdout);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>The <c>sbx list</c> line of a sandbox folder (or null).</summary>
    protected string? ListLine(string project) =>
        Sbx.Run(Suite.Root, "list").Stdout.Split('\n').Select(l => l.TrimEnd('\r'))
            .FirstOrDefault(l => l.StartsWith(project + "  ", StringComparison.OrdinalIgnoreCase));

    /// <summary>Waits until <paramref name="condition"/> holds (default 10 s).</summary>
    protected static bool Eventually(Func<bool> condition, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > until) return false;
            Thread.Sleep(100);
        }
        return true;
    }

    public virtual void Dispose()
    {
        foreach (var r in running) r.Dispose();
        GC.SuppressFinalize(this);
    }
}
