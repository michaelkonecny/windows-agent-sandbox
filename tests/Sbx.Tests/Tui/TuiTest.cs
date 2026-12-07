using Sbx.Engine;

namespace Sbx.Tests;

/// <summary>Base of TUI tests: a temp folder for projects and configs, listing builders, the harness.</summary>
[Collection("tui")]
public abstract class TuiTest : IDisposable
{
    readonly List<TuiHarness> harnesses = [];

    protected string Temp { get; } = Directory.CreateTempSubdirectory("sbx-tui-").FullName;

    internal FakeEngine Engine { get; } = new();

    internal TuiHarness Start(string? cwd = null)
    {
        var h = new TuiHarness(Engine, cwd ?? Temp);
        harnesses.Add(h);
        return h;
    }

    /// <summary>A project folder under the temp folder, optionally with a default config.</summary>
    protected string Project(string name, string? config = """{ "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "git-bash", "network": "none" }""")
    {
        string dir = Directory.CreateDirectory(Path.Combine(Temp, name)).FullName;
        if (config is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir, ".sandbox"));
            File.WriteAllText(Path.Combine(dir, ".sandbox", "config.json"), config);
        }
        return dir;
    }

    internal static SandboxListing.Sandbox Row(string folder, SandboxState? state = null, int minutesAgo = 0, string? config = null) =>
        new(new SandboxRef(folder, config), state ?? new SandboxState.Stopped(), DateTimeOffset.Now.AddMinutes(-minutesAgo));

    internal static SandboxListing.OrphanProfile Orphan(string id, long size = 1024) => new(id, size);

    internal static SandboxState Running(int n) => new SandboxState.Running(n);

    /// <summary>Confirm dialogs wrap their message at this width.</summary>
    internal const int ConfirmWidth = 50;
    /// <summary>Message dialogs wrap their message at this width.</summary>
    internal const int MessageWidth = 70;

    /// <summary>Asserts <paramref name="text"/> is on screen as a dialog shows it, wrapped at <paramref name="width"/>.</summary>
    internal static void AssertShows(string screen, string text, int width)
    {
        foreach (string line in MessageDialog.Wrap(text, width).Where(l => l.Length > 0))
            Assert.Contains(line, screen);
    }

    /// <summary>Asserts <paramref name="text"/> is on screen; prints the screen when it isn't.</summary>
    internal static void AssertOn(string screen, string text) => Assert.True(screen.Contains(text), $"no '{text}' on screen:\n{screen}");

    /// <summary>The screen line containing <paramref name="text"/> (or null).</summary>
    internal static string? LineWith(string screen, string text) => screen.Split('\n').FirstOrDefault(l => l.Contains(text));

    public void Dispose()
    {
        foreach (var h in harnesses) h.Dispose();
        try { Directory.Delete(Temp, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}
