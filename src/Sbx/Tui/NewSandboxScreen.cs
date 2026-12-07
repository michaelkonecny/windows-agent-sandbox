using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>New sandbox (TUI spec): 1 folder → 2a/2b/2c config → 3 ready. Nothing joins the list until the first start.</summary>
internal sealed class NewSandboxScreen(Tui tui) : TuiScreen(tui)
{
    enum Step { Folder, NoConfig, FoundConfig, OtherConfig, Ready }

    Step step = Step.Folder;
    readonly Stack<Step> back = new();
    string folder = tui.Cwd;
    string configText = "";
    string config = "";
    string? error;
    SandboxRef? listed;   // already in the list: Enter goes there
    View? focus;

    SandboxRef Ref => new(folder, Paths.Equal(config, SandboxRef.DefaultConfigPath(folder)) ? null : config);

    protected override void Fill(View content)
    {
        focus = null;
        (string title, string n) = step switch
        {
            Step.Folder => ("New sandbox — Project folder", "1/3"),
            Step.Ready => ("New sandbox — Ready", "3/3"),
            _ => ("New sandbox — Config", "2/3"),
        };
        content.Add(Ui.Label(title, 1, 0), Ui.Right(n, 0));
        int errorRow = 4;
        switch (step)
        {
            case Step.Folder:
                content.Add(Ui.Label("Folder", 1, 2));
                var f = Ui.Field(folder, 9, 2, 60, () => { });
                f.Accepting += (_, _) => { folder = f.Text; Folder(); };
                content.Add(focus = f);
                content.Add(Ui.Label("Enter to continue  Esc to go back", 1, 6));
                break;
            case Step.NoConfig:
                content.Add(Ui.Label($"No .sandbox/config.json in {folder}", 1, 2));
                content.Add(focus = Ui.Button("Initialize a new config", 2, 4, Initialize));
                content.Add(Ui.Button("Use a config from another path", 2, 5, () => Go(Step.OtherConfig)));
                content.Add(Ui.Label("Enter to choose  Esc to go back", 1, 9));
                errorRow = 7;
                break;
            case Step.FoundConfig:
                content.Add(Ui.Label($"Found {SandboxRef.DefaultConfigPath(folder)}", 1, 2));
                content.Add(focus = Ui.Button("Use this one", 2, 4, () => Chosen(SandboxRef.DefaultConfigPath(folder))));
                content.Add(Ui.Button("Choose a different path", 2, 5, () => Go(Step.OtherConfig)));
                content.Add(Ui.Label("Enter to choose  Esc to go back", 1, 9));
                errorRow = 7;
                break;
            case Step.OtherConfig:
                content.Add(Ui.Label("Config", 1, 2));
                var c = Ui.Field(configText, 9, 2, 60, () => { });
                c.Accepting += (_, _) => { configText = c.Text; OtherConfig(); };
                content.Add(focus = c);
                content.Add(Ui.Label("Enter to continue  Esc to go back", 1, 6));
                break;
            case Step.Ready:
                content.Add(Ui.Label("Folder", 1, 2), Ui.Label(folder, 9, 2));
                content.Add(Ui.Label("Config", 1, 3), Ui.Label(config, 9, 3));
                content.Add(Ui.Label(Summary(), 9, 4));
                content.Add(focus = Ui.Button("Start", 2, 6, () => Tui.StartSession(Ref)));
                content.Add(Ui.Label("start it now; adds it to the list", 22, 6));
                content.Add(Ui.Button("Edit settings", 2, 7, () => Tui.Show(new SandboxSettingsScreen(Tui, Ref, back: () => Tui.Show(this)))));
                content.Add(Ui.Label("edit the config first", 22, 7));
                content.Add(Ui.Label("Esc to go back", 1, 9));
                break;
        }
        if (error is not null) content.Add(Ui.Label(error, 1, errorRow));
        if (listed is null) return;
        foreach (var v in content.SubViews) v.CanFocus = false;   // Enter now means "go to that row"
        focus = null;
    }

    public override void Focus() => (focus ?? View).SetFocus();

    void Go(Step next)
    {
        back.Push(step);
        step = next;
        error = null;
        listed = null;
        Rebuild();
    }

    void Fail(string message, SandboxRef? existing = null)
    {
        error = message;
        listed = existing;
        Rebuild();
    }

    void Folder()
    {
        string path;
        try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder.Trim()), Tui.Cwd); }
        catch (ArgumentException) { Fail("! Folder not found"); return; }
        if (!Directory.Exists(path)) { Fail("! Folder not found"); return; }
        folder = Paths.Normalize(path);
        Go(File.Exists(SandboxRef.DefaultConfigPath(folder)) ? Step.FoundConfig : Step.NoConfig);
    }

    void OtherConfig()
    {
        string path;
        try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configText.Trim()), folder); }
        catch (ArgumentException) { Fail("! Config not found"); return; }
        if (!File.Exists(path)) { Fail("! Config not found"); return; }
        Chosen(path);
    }

    void Initialize()
    {
        string path;
        try { path = Tui.Engine.Init(folder); }
        catch (SbxException e) { Fail($"! {e.Message}"); return; }
        Chosen(path);
    }

    void Chosen(string path)
    {
        config = Path.GetFullPath(path);
        var existing = Tui.Engine.List().OfType<SandboxListing.Sandbox>()
            .FirstOrDefault(s => Paths.Equal(s.Ref.ProjectFolder, folder) && Paths.Equal(s.Ref.EffectiveConfigPath, config));
        if (existing is not null) { Fail("! Already in the list", existing.Ref); return; }
        Go(Step.Ready);
    }

    string Summary()
    {
        try
        {
            var doc = Tui.Engine.OpenConfig(config);
            int mounts = doc.Mounts.Count, vars = doc.Environment.Count;
            return $"{ShellCatalog.ConfigValue(doc.Shell)} — {ShellCatalog.FullName(doc.Shell)} · {NetworkPresets.ConfigValue(doc.Network)} · " +
                $"{mounts} {(mounts == 1 ? "mount" : "mounts")} · {vars} env {(vars == 1 ? "var" : "vars")}";
        }
        catch (SbxException e) { return $"! Config invalid: {e.Message}"; }
    }

    public override bool OnKey(Key key)
    {
        if (key == Key.Enter && listed is not null) { Tui.Show(new MainScreen(Tui, listed)); return true; }
        if (key != Key.Esc) return false;
        if (back.Count == 0) Tui.Show(new MainScreen(Tui));
        else
        {
            step = back.Pop();
            error = null;
            listed = null;
            Rebuild();
        }
        return true;
    }
}
