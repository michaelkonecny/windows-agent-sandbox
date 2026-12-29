using System.Text.Json.Nodes;
using Sbx.Engine;
using Terminal.Gui.Input;

namespace Sbx.Tests;

/// <summary>T28–T37, T46, T50: Sandbox settings.</summary>
public sealed class SandboxSettingsTests : TuiTest
{
    const string Config = """
        {
          "mounts": [ { "source": ".", "mode": "rw" } ],
          "shell": "git-bash",
          "network": "none",
          "environment": { "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "TOKEN": { "file": "~/.sbx/token" }, "GH": { "env": "GH_TOKEN" } },
          "keepMe": 42
        }
        """;

    string project = "";

    string ConfigPath => Path.Combine(project, ".sbx", "config.json");

    /// <summary>Main screen → s on the only sandbox.</summary>
    TuiHarness Open(SandboxState? state = null, string config = Config)
    {
        project = Project("app", config);
        Engine.Listing = [Row(project, state)];
        Engine.ShellList =
        [
            new(ShellKind.GitBash, "git-bash", "Git Bash", @"C:\sbx\git\usr\bin\bash.exe"),
            new(ShellKind.Cmd, "cmd", "Command Prompt", @"C:\Windows\System32\cmd.exe"),
            new(ShellKind.PowerShell, "powershell", "Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"),
            new(ShellKind.Pwsh, "pwsh", "PowerShell 7+", null),
        ];
        var tui = Start();
        tui.Press(Key.S);
        Assert.Contains("Sandbox settings — app", tui.Screen);
        return tui;
    }

    [Fact]
    public void T28_SandboxSectionAndSessionsOnlyWhileRunning()
    {
        Engine.LiveSessions =
        [
            new("s1", "abc1234567", 4120, DateTimeOffset.Now, 9312, 51234, "e1"),
            new("s2", "abc1234567", 7788, DateTimeOffset.Now, 9840, null, "e2"),
        ];
        var running = Open(Running(2)).Screen;
        Assert.Contains($"Folder   {project}", running);
        Assert.Contains("Profile  240 MB", running);
        Assert.Contains("Sessions", running);
        Assert.Contains("sbx PID 4120   container PID 9312   proxy port 51234", running);
        Assert.Contains("sbx PID 7788   container PID 9840   proxy port -", running);
        Assert.Contains("running (2 sessions)", running);

        Engine.Listing = [Row(project)];
        var tui = Start();
        tui.Press(Key.S);
        Assert.DoesNotContain("Sessions", tui.Screen);
    }

    [Fact]
    public void T29_ShellCyclesEveryKindAndMarksMissingOnes()
    {
        var tui = Open();
        Assert.Contains("Shell    < git-bash — Git Bash >", tui.Screen);
        tui.Press(Key.CursorRight);
        Assert.Contains("Shell    < cmd — Command Prompt >", tui.Screen);
        tui.Press(Key.CursorRight, Key.CursorRight);
        Assert.Contains("Shell    < pwsh — PowerShell 7+ > (not found)", tui.Screen);
        tui.Press(Key.CursorRight);
        Assert.Contains("Shell    < git-bash — Git Bash >", tui.Screen);
        tui.Press(Key.CursorLeft);
        Assert.Contains("< pwsh — PowerShell 7+ >", tui.Screen);
    }

    [Fact]
    public void T30_NetworkCyclesThePresets()
    {
        var tui = Open();
        tui.Press(Key.CursorDown);
        Assert.Contains("Network  < none >", tui.Screen);
        tui.Press(Key.CursorRight);
        Assert.Contains("Network  < claude-api-only >", tui.Screen);
        tui.Press(Key.CursorRight);
        Assert.Contains("Network  < all >", tui.Screen);
        tui.Press(Key.CursorRight);
        Assert.Contains("Network  < none >", tui.Screen);
    }

    [Fact]
    public void T31_MountModeTogglesAndDelRemoves()
    {
        var tui = Open();
        tui.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown);   // past Network and Command to the "." mount
        Assert.Matches(@"\.\s+rw", LineWith(tui.Screen, "rw") ?? "");
        tui.Press(Key.CursorLeft);
        Assert.Matches(@"\.\s+ro", LineWith(tui.Screen, " ro") ?? tui.Screen);

        tui.Press(Key.Delete);

        Assert.Null(LineWith(tui.Screen, " ro"));
        Assert.Contains("Config [modified]", tui.Screen);
    }

    [Fact]
    public void T46_CommandFieldEditsAndSavesTheConfigsLaunchCommand()
    {
        var tui = Open();
        Assert.Equal("Command", LineWith(tui.Screen, "Command")!.Trim('│', ' '));   // empty when the config has none
        tui.Press(Key.CursorDown, Key.CursorDown);   // Shell → Network → Command
        tui.Type("claude");
        Assert.Contains("Config [modified]", tui.Screen);

        tui.Press(Key.S.WithCtrl);

        Assert.Contains("save-config", Engine.Calls);
        Assert.DoesNotContain("[modified]", tui.Screen);
        var saved = JsonNode.Parse(File.ReadAllText(ConfigPath))!;
        Assert.Equal("claude", saved["command"]!.GetValue<string>());
        Assert.Equal(42, saved["keepMe"]!.GetValue<int>());
    }

    [Fact]
    public void T46_EmptiedCommandFieldRemovesTheKeyOnSave()
    {
        var tui = Open(config: Config.Replace("\"keepMe\": 42", "\"keepMe\": 42, \"command\": \"claude\""));
        Assert.Contains("claude", LineWith(tui.Screen, "Command") ?? "");
        tui.Press(Key.CursorDown, Key.CursorDown, Key.End);
        for (int i = 0; i < "claude".Length; i++) tui.Press(Key.Backspace);
        Assert.Contains("Config [modified]", tui.Screen);

        tui.Press(Key.S.WithCtrl);

        Assert.Null(JsonNode.Parse(File.ReadAllText(ConfigPath))!["command"]);
    }

    [Theory]
    [InlineData("missing", "", "! Source not found")]
    [InlineData("here", "~/x", "! Target must start with @profile/ or @session/")]
    [InlineData("here", "@sessionx/a", "! Target must start with @profile/ or @session/")]
    [InlineData("here", "@profile/../x", "! Target must not contain ..")]
    [InlineData("here", "@session/../x", "! Target must not contain ..")]
    [InlineData(".", "", "! Already mounted")]
    public void T32_AddMountRefusesWithTheReason(string source, string target, string reason)
    {
        var tui = Open();
        Directory.CreateDirectory(Path.Combine(project, "here"));
        tui.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown, Key.A);   // the "." mount
        Assert.Contains("Add mount", tui.Screen);

        tui.Type(source);
        tui.Press(Key.Tab, Key.Tab);
        tui.Type(target);
        tui.Press(Key.Enter);

        AssertOn(tui.Screen, reason);
        Assert.Contains("Add mount", tui.Screen);
    }

    [Fact]
    public void T32_AddMountDuplicateTargetAndAValidOne()
    {
        var tui = Open(config: """{ "mounts": [ { "source": ".", "mode": "rw" }, { "source": "keys", "target": "@profile/.ssh" } ], "shell": "cmd" }""");
        Directory.CreateDirectory(Path.Combine(project, "keys"));
        Directory.CreateDirectory(Path.Combine(project, "other"));
        tui.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown, Key.A);   // the "." mount
        tui.Type("other");
        tui.Press(Key.Tab, Key.Tab);
        tui.Type("@profile/.ssh");
        tui.Press(Key.Enter);
        AssertOn(tui.Screen, "! Target already used: @profile/.ssh");

        tui.Press(Key.Esc);
        tui.Press(Key.A);
        tui.Type("other");
        tui.Press(Key.Tab, Key.CursorRight, Key.Tab);   // mode rw
        tui.Type("@profile/other");
        tui.Press(Key.Enter);

        var screen = tui.Screen;
        Assert.DoesNotContain("Enter to add", screen);   // the dialog closed
        Assert.Matches(@"other\s+rw\s+@profile/other", LineWith(screen, "@profile/other"));
    }

    [Fact]
    public void T32_AddMountAcceptsASessionTarget()
    {
        var tui = Open();
        Directory.CreateDirectory(Path.Combine(project, "cfg"));
        tui.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown, Key.A);   // the "." mount
        tui.Type("cfg");
        tui.Press(Key.Tab, Key.Tab);
        tui.Type("@session/cfg");
        tui.Press(Key.Enter);

        var screen = tui.Screen;
        Assert.DoesNotContain("Enter to add", screen);   // the dialog closed
        Assert.Matches(@"cfg\s+ro\s+@session/cfg", LineWith(screen, "@session/cfg"));
    }

    [Theory]
    [InlineData("", "! Name is empty")]
    [InlineData("A=B", "! Name must not contain =")]
    [InlineData("GH", "! Already in the list: GH")]
    public void T33_AddVariableRefusesWithTheReason(string name, string reason)
    {
        var tui = Open();
        tui.FocusRow("GH");
        tui.Press(Key.A);
        Assert.Contains("Add variable", tui.Screen);
        Assert.Contains(AddVariableDialog.TokenHint, tui.Screen);

        tui.Type(name);
        tui.Press(Key.Enter);

        AssertOn(tui.Screen, reason);
    }

    [Fact]
    public void T33_AddVariableSourcesShowAsSources()
    {
        var tui = Open();
        tui.FocusRow("TOKEN");   // scrolls the environment into view
        Assert.Contains("file: ~/.sbx/token", tui.Screen);
        tui.FocusRow("GH");
        AssertOn(tui.Screen, "env: GH_TOKEN");
        tui.Press(Key.A);
        tui.Type("NEW_ONE");
        tui.Press(Key.Tab, Key.CursorRight, Key.CursorRight, Key.Tab);   // kind env
        Assert.Contains("host env var to read at each start", tui.Screen);
        tui.Type("HOST_VAR");
        tui.Press(Key.Enter);

        Assert.Matches(@"NEW_ONE\s+env: HOST_VAR", LineWith(tui.Screen, "NEW_ONE"));
    }

    [Fact]
    public void T34_ChangesMarkTheConfigAndCtrlSSavesKeepingUnknownKeys()
    {
        var tui = Open();
        tui.Press(Key.CursorRight);
        Assert.Contains("Config [modified]", tui.Screen);

        tui.Press(Key.S.WithCtrl);

        Assert.Contains("save-config", Engine.Calls);
        Assert.DoesNotContain("[modified]", tui.Screen);
        var saved = JsonNode.Parse(File.ReadAllText(ConfigPath))!;
        Assert.Equal("cmd", saved["shell"]!.GetValue<string>());
        Assert.Equal(42, saved["keepMe"]!.GetValue<int>());
        Assert.Contains("\n  \"mounts\"", File.ReadAllText(ConfigPath).Replace("\r", ""));   // 2-space indent
    }

    [Fact]
    public void T35_EscWithUnsavedChangesAsks()
    {
        var tui = Open();
        tui.Press(Key.CursorRight);

        tui.Press(Key.Esc);
        Assert.Contains("Unsaved changes", tui.Screen);
        tui.Press(Key.Enter);   // Cancel
        Assert.Contains("Config [modified]", tui.Screen);

        tui.Press(Key.Esc, Key.CursorRight, Key.Enter);   // Discard
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.Contains("\"git-bash\"", File.ReadAllText(ConfigPath));

        tui.Press(Key.S, Key.CursorRight, Key.Esc, Key.CursorRight, Key.CursorRight, Key.Enter);   // Save
        Assert.Contains("Sandboxes", tui.Screen);
        Assert.Contains("\"cmd\"", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void T36_MissingOrInvalidConfigReplacesTheSectionUntilFixed()
    {
        var tui = Open();
        File.Move(ConfigPath, ConfigPath + ".bak");
        tui.Tick();
        AssertOn(tui.Screen, "! Config not found: ");
        Assert.DoesNotContain("Shell ", tui.Screen);

        File.WriteAllText(ConfigPath, "{ broken");
        tui.Tick();
        Assert.Contains("! Config invalid:", tui.Screen);

        File.Move(ConfigPath + ".bak", ConfigPath, overwrite: true);
        tui.Tick();
        Assert.Contains("Shell    < git-bash — Git Bash >", tui.Screen);
    }

    [Fact]
    public void T37_ConfigChangedOnDiskShowsUnlessThereAreUnsavedEdits()
    {
        var tui = Open();
        File.WriteAllText(ConfigPath, Config.Replace("\"none\"", "\"all\""));
        tui.Tick();
        Assert.Contains("Network  < all >", tui.Screen);

        tui.Press(Key.CursorRight);   // edit: shell → cmd
        File.WriteAllText(ConfigPath, Config.Replace("\"none\"", "\"claude-api-only\""));
        tui.Tick();
        var screen = tui.Screen;
        Assert.Contains("Shell    < cmd — Command Prompt >", screen);
        Assert.Contains("Network  < all >", screen);
    }

    const string WorkaroundConfig = """
        { "mounts": [ { "source": ".", "mode": "rw" } ], "shell": "git-bash", "network": "none", "workarounds": ["claude-voice", "wait-named-pipe"], "keepMe": 42 }
        """;

    /// <summary>Shell → Network → Command → the "." mount → + Add mount → + Add variable → the first workaround row.</summary>
    static readonly Key[] ToFirstWorkaround = [.. Enumerable.Repeat(Key.CursorDown, 6)];

    string[]? SavedWorkarounds() =>
        JsonNode.Parse(File.ReadAllText(ConfigPath))!["workarounds"]?.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    [Fact]
    public void T50_WorkaroundRowsShowEveryWorkaroundInOrderWithItsPurposeAndState()
    {
        var tui = Open(config: WorkaroundConfig);
        tui.Press([.. ToFirstWorkaround, .. Enumerable.Repeat(Key.CursorDown, 5)]);   // the last row, so every row is on screen

        string[] rows =
        [
            @"\[x\] wait-named-pipe\s+MSBuild and Roslyn named pipes",
            @"\[ \] find-named-pipe\s+Visual Studio ServiceHub",
            @"\[ \] vs-common-registry\s+Visual Studio sign-in packages",
            @"\[ \] vs-unicode-output\s+VS C\+\+ full links \(link\.exe\)",
            @"\[ \] intel-z7\s+Intel compiler debug info",
            @"\[x\] claude-voice\s+Claude Code /voice",
        ];
        var lines = tui.Screen.Split('\n');
        var at = rows.Select(r => Array.FindIndex(lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, r))).ToArray();
        Assert.All(at, i => Assert.True(i >= 0, tui.Screen));
        Assert.Equal(at.Order(), at);
        Assert.DoesNotContain("[modified]", tui.Screen);
    }

    [Fact]
    public void T50_ArrowsAndSpaceFlipARowAndSaveWritesTheListedOrder()
    {
        var tui = Open(config: WorkaroundConfig);
        tui.Press(ToFirstWorkaround);
        tui.Press(Key.CursorRight);                          // wait-named-pipe off
        Assert.Contains("Config [modified]", tui.Screen);
        tui.Press(Key.CursorDown, Key.Space);                // find-named-pipe on
        tui.Press(Key.CursorDown, Key.CursorDown, Key.CursorDown, Key.CursorLeft);   // intel-z7 on

        tui.Press(Key.S.WithCtrl);

        Assert.Contains("save-config", Engine.Calls);
        Assert.DoesNotContain("[modified]", tui.Screen);
        Assert.Equal(["find-named-pipe", "intel-z7", "claude-voice"], SavedWorkarounds()!);
        Assert.Equal(42, JsonNode.Parse(File.ReadAllText(ConfigPath))!["keepMe"]!.GetValue<int>());
    }

    [Fact]
    public void T50_AllWorkaroundsTurnedOffRemoveTheKeyOnSave()
    {
        var tui = Open(config: WorkaroundConfig);
        tui.Press(ToFirstWorkaround);
        tui.Press(Key.Space);                                // wait-named-pipe off
        tui.Press([.. Enumerable.Repeat(Key.CursorDown, 5), Key.Space]);   // claude-voice off

        tui.Press(Key.S.WithCtrl);

        Assert.Null(SavedWorkarounds());
        Assert.Equal(42, JsonNode.Parse(File.ReadAllText(ConfigPath))!["keepMe"]!.GetValue<int>());
    }
}
