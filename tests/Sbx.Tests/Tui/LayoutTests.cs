using System.Runtime.CompilerServices;
using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>
/// L2–L6 (L1, Welcome, retired): one 80×24 text snapshot per screen and dialog state, compared with <c>Layouts\&lt;name&gt;.txt</c>. A missing
/// baseline is written (and the test passes); set <c>SBX_UPDATE_LAYOUTS=1</c> to rewrite them all. Projects live under a
/// fixed root so the paths on screen — and so the layout — are the same on every machine.
/// </summary>
[Collection("tui")]
public sealed class LayoutTests : IDisposable
{
    const string Root = @"C:\sbxtui";
    readonly FakeEngine engine = new();
    readonly List<TuiHarness> harnesses = [];
    readonly bool usable;

    public LayoutTests()
    {
        try
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
            Directory.CreateDirectory(Root);
            usable = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { usable = false; }
        engine.ShellList =
        [
            new(ShellKind.GitBash, "git-bash", "Git Bash", @"C:\sbx\git\usr\bin\bash.exe"),
            new(ShellKind.Cmd, "cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe"),
            new(ShellKind.PowerShell, "powershell", "Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"),
            new(ShellKind.Pwsh, "pwsh", "PowerShell 7+", null),
        ];
    }

    TuiHarness Start(string? cwd = null)
    {
        if (!usable) Assert.Skip($"can't create {Root} for machine-independent paths");
        var h = new TuiHarness(engine, cwd ?? Root);
        harnesses.Add(h);
        return h;
    }

    static string Project(string name, string? config = """{ "mounts": [ { "source": ".", "mode": "rw" }, { "source": "~/.ssh", "target": "@profile/.ssh" } ], "shell": "git-bash", "network": "claude-api-only", "environment": { "CLAUDE_CODE_OAUTH_TOKEN": { "file": "~/.sbx/claude-token" }, "DOTNET_CLI_TELEMETRY_OPTOUT": "1" } }""")
    {
        string dir = Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
        if (config is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir, ".sbx"));
            File.WriteAllText(Path.Combine(dir, ".sbx", "config.json"), config);
        }
        return dir;
    }

    static SandboxListing.Sandbox Row(string folder, SandboxState? state = null, int minutesAgo = 0) =>
        new(new SandboxRef(folder, null), state ?? new SandboxState.Stopped(), DateTimeOffset.Now.AddMinutes(-minutesAgo));

    static void Snapshot(string name, string screen, [CallerFilePath] string source = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(source)!, "Layouts", name + ".txt");
        string actual = screen.TrimEnd('\n') + "\n";
        if (!File.Exists(path) || Environment.GetEnvironmentVariable("SBX_UPDATE_LAYOUTS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }
        string expected = File.ReadAllText(path).Replace("\r", "");
        Assert.True(expected == actual, $"layout {name} changed:\n--- expected\n{expected}--- actual\n{actual}");
    }

    void MainRows()
    {
        engine.Listing =
        [
            Row(Project("my-project"), new SandboxState.Running(2), 1),
            Row(Project("other"), minutesAgo: 5),
            Row(Path.Combine(Root, "old", "thing"), new SandboxState.FolderMissing(), 30),
            new SandboxListing.OrphanProfile("3f9a1c2e", 5 * 1024 * 1024),
        ];
    }

    [Fact]
    public void L2_MainScreen()
    {
        MainRows();
        Snapshot("L2-main", Start().Screen);
        engine.Listing = [];
        Snapshot("L2-main-empty", Start().Screen);
    }

    [Fact]
    public void L7_SbxSettingsModifiedAndInvalid()
    {
        engine.SettingsData = new DataFolder(Path.Combine(Root, "data"));
        Directory.CreateDirectory(engine.SettingsData.Root);
        File.WriteAllText(engine.SettingsData.Settings, """{ "command": "claude" }""");
        var modified = Start();
        modified.Press(new Key(','), Key.End);
        modified.Type(" --resume");
        Snapshot("L7-sbx-settings-modified", modified.Screen);

        File.WriteAllText(engine.SettingsData.Settings, "{ broken");
        engine.ThrowOn["open-settings"] = new ConfigException($"settings file {engine.SettingsData.Settings}: invalid JSON at line 1, column 3");
        var invalid = Start();
        invalid.Press(new Key(','));
        Snapshot("L7-sbx-settings-invalid", invalid.Screen);
    }

    [Fact]
    public void L6_MainScreenWithTheUpdateNotice()
    {
        MainRows();
        engine.UpdateNotice = "sbx 0.1.4 is available (you have 0.1.3) - run 'sbx update'";
        Snapshot("L6-main-update-notice", Start().Screen);
    }

    [Fact]
    public void L3_NewSandboxSteps()
    {
        string bare = Project("bare", config: null), app = Project("my-project");
        Project("broken", "{ not json");
        var tui = Start(bare);
        tui.Press(Key.Enter);   // + New sandbox (no rows)
        Snapshot("L3-step1", tui.Screen);
        tui.Type(@"C:\sbxtui\nope");
        tui.Press(Key.Enter);
        Snapshot("L3-step1-not-found", tui.Screen);
        tui.Type(bare);
        tui.Press(Key.Enter);
        Snapshot("L3-step2a", tui.Screen);
        tui.Press(Key.CursorDown, Key.Enter);
        Snapshot("L3-step2c", tui.Screen);

        var found = Start(app);
        found.Press(Key.Enter, Key.Enter);
        Snapshot("L3-step2b", found.Screen);
        found.Press(Key.Enter);
        Snapshot("L3-step3", found.Screen);

        var broken = Start(Path.Combine(Root, "broken"));
        broken.Press(Key.Enter, Key.Enter, Key.Enter);
        Snapshot("L3-step3-invalid", broken.Screen);
    }

    [Fact]
    public void L4_SandboxSettings()
    {
        string app = Project("my-project");
        engine.LiveSessions =
        [
            new("s1", "abc1234567", 4120, DateTimeOffset.Now, 9312, 51234, "e1"),
            new("s2", "abc1234567", 7788, DateTimeOffset.Now, 9840, 51290, "e2"),
        ];
        engine.Listing = [Row(app, new SandboxState.Running(2))];
        var running = Start();
        running.Press(Key.S);
        Snapshot("L4-settings-running", running.Screen);

        engine.Listing = [Row(app)];
        var stopped = Start();
        stopped.Press(Key.S);
        Snapshot("L4-settings-stopped", stopped.Screen);
        stopped.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown, Key.A);   // past Network and Command to the "." mount
        stopped.Type("missing");
        stopped.Press(Key.Enter);
        Snapshot("L4-add-mount-error", stopped.Screen);
        stopped.Press(Key.Esc);
        stopped.FocusRow("DOTNET_CLI_TELEMETRY_OPTOUT");
        stopped.Press(Key.A, Key.Enter);
        Snapshot("L4-add-variable-error", stopped.Screen);

        string gone = Path.Combine(app, ".sbx", "config.json");
        File.Move(gone, gone + ".bak");
        stopped.Press(Key.Esc);
        stopped.Tick();
        Snapshot("L4-settings-config-not-found", stopped.Screen);
        File.WriteAllText(gone, "{ broken");
        stopped.Tick();
        Snapshot("L4-settings-config-invalid", stopped.Screen);
    }

    [Fact]
    public void L5_SbxSettingsConfirmsDialogsAndLog()
    {
        MainRows();
        var tui = Start();
        tui.Press(new Key(','));
        Snapshot("L5-sbx-settings", tui.Screen);
        tui.Press(Key.Tab, Key.Enter);   // past the Launch command field
        Snapshot("L5-confirm-remove-all", tui.Screen);
        tui.Press(Key.Esc, Key.Esc);

        void ConfirmFor(string row, string title, string snapshot)
        {
            tui.FocusRow(row);
            tui.Press(Key.Delete);
            var screen = tui.Screen;
            Assert.Contains(title, screen);
            Snapshot(snapshot, screen);
            tui.Press(Key.Esc);
        }
        ConfirmFor("my-project", "Remove my-project?", "L5-confirm-remove-running");
        ConfirmFor("other", "Remove other?", "L5-confirm-remove-stopped");
        ConfirmFor("orphaned profile", "Remove orphaned profile 3f9a1c2e?", "L5-confirm-remove-orphan");

        var settings = Start();
        settings.Press(Key.CursorDown, Key.S, Key.CursorRight, Key.Esc);
        Snapshot("L5-confirm-unsaved", settings.Screen);

        engine.ThrowOn["prepare"] = new StartRefused(@"mount '~/.ssh': source does not exist: C:\Users\me\.ssh");
        var refused = Start();
        refused.Press(Key.CursorDown, Key.Enter);
        Snapshot("L5-refusal", refused.Screen);
        engine.ThrowOn.Remove("prepare");

        string log = Path.Combine(Root, "session-0001.log");
        File.WriteAllLines(log, Enumerable.Range(1, 40).Select(i => $"2026-12-07T01:00:{i:D2} [1234] Information Session: line {i}"));
        engine.Session = () => throw new SessionFailed($"the session failed to start (exit 0xC0000142); details in {log}", log);
        var failed = Start();
        failed.Press(Key.CursorDown, Key.Enter);
        Snapshot("L5-session-failed", failed.Screen);
        failed.Press(Key.Enter);
        Snapshot("L5-log", failed.Screen);
    }

    public void Dispose()
    {
        foreach (var h in harnesses) h.Dispose();
        try { if (usable) Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
