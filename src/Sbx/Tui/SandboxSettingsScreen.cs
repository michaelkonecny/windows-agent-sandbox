using System.Drawing;
using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace Sbx;

/// <summary>
/// Sandbox settings (TUI spec): the sandbox, its live sessions, and its config — edited in memory, saved with Ctrl+S.
/// A missing or invalid config replaces the Config section until it is fixed on disk.
/// </summary>
internal sealed class SandboxSettingsScreen : TuiScreen
{
    readonly SandboxRef sandbox;
    readonly Action back;
    readonly IReadOnlyList<ShellInfo> shells;
    SandboxStatus? status;
    ConfigDocument? doc;
    string? configError;
    string readText = "";
    bool modified;
    string focusId = "shell";
    string? restoreId;
    string shownStatus = "";
    View? scroll;
    View? configHeader;

    public SandboxSettingsScreen(Tui tui, SandboxRef sandbox, Action back) : base(tui)
    {
        this.sandbox = sandbox;
        this.back = back;
        shells = tui.Engine.Shells();
        LoadStatus();
        LoadConfig();
    }

    string ConfigPath => sandbox.EffectiveConfigPath;

    public override bool HasUnsavedChanges => modified;

    void LoadStatus()
    {
        try { status = Tui.Engine.Status(sandbox); }
        catch (SbxException) { status = null; }
    }

    string StatusSignature() => status is null ? "" :
        $"{(status.Entry is null ? "never" : CliFormat.State(status.State))}|{status.ProfileSizeBytes}|" +
        string.Join(",", status.Sessions.Select(s => $"{s.HostPid}/{s.ContainerPid}/{s.ProxyPort}"));

    /// <summary>Reads the config file; true when what's shown changes.</summary>
    bool LoadConfig()
    {
        if (!File.Exists(ConfigPath))
        {
            bool changed = configError is null || !configError.StartsWith("! Config not found");
            doc = null;
            configError = $"! Config not found: {ConfigPath}";
            readText = "";
            return changed;
        }
        string text;
        try { text = File.ReadAllText(ConfigPath); }
        catch (IOException) { return false; }   // mid-save; next tick
        if (text == readText && (doc is not null || configError is not null)) return false;
        readText = text;
        try
        {
            doc = Tui.Engine.OpenConfig(ConfigPath);
            configError = null;
        }
        catch (SbxException e)
        {
            doc = null;
            configError = $"! Config invalid: {e.Message}";
        }
        return true;
    }

    string Name => MainScreen.Names([sandbox])[sandbox];

    protected override void Fill(View content)
    {
        restoreId = focusId;   // adding the views moves focus; Focus puts it back
        string state = status is null || status.Entry is null ? "never started" : CliFormat.State(status.State);
        content.Add(Ui.Label($"Sandbox settings — {Name}", 1, 0), Ui.Right(state, 0));
        scroll = new View { X = 0, Y = 2, Width = Dim.Fill(), Height = Dim.Fill(3), CanFocus = true, TabStop = TabBehavior.TabGroup };
        content.Add(scroll);
        int y = 0;
        void Line(string text, int x = 1) => y = Ui.Wrapped(scroll, text, x, y, 76 - x);
        void Pair(string key, string value, int x = 3)   // a long value continues under itself
        {
            int width = 76 - x - key.Length;
            for (int i = 0; i == 0 || i < value.Length; i += width)
                scroll.Add(Ui.Label((i == 0 ? key : new string(' ', key.Length)) + value[i..Math.Min(value.Length, i + width)], x, y++));
        }

        Line("Sandbox");
        Pair("Folder   ", sandbox.NormalizedFolder);
        Pair("Config   ", ConfigPath);
        Line($"Profile  {(status?.Entry is null ? "not created yet" : CliFormat.Size(status.ProfileSizeBytes))}", 3);
        if (status is { State: SandboxState.Running } && status.Sessions.Count > 0)
        {
            y++;
            Line("Sessions");
            foreach (var s in status.Sessions)
                Line($"sbx PID {s.HostPid,-6} container PID {(s.ContainerPid == 0 ? "-" : s.ContainerPid.ToString()),-6} proxy port {s.ProxyPort?.ToString() ?? "-"}", 3);
        }
        y++;
        if (doc is null)
        {
            int colon = (configError ?? "").IndexOf(": ", StringComparison.Ordinal);
            if (colon < 0) Line(configError ?? "");
            else Pair(configError![..(colon + 2)], configError[(colon + 2)..], 1);
            content.Add(Ui.Label("Esc to go back", 1, Pos.AnchorEnd(1)));
        }
        else
        {
            scroll.Add(configHeader = Ui.Label(modified ? "Config [modified]" : "Config", 1, y++));
            var shell = shells.FirstOrDefault(s => s.Kind == doc.Shell);
            Row("shell", $"Shell    < {ShellCatalog.ConfigValue(doc.Shell)} — {ShellCatalog.FullName(doc.Shell)} >{(shell is { Found: false } ? " (not found)" : "")}", 3, y++);
            Row("network", $"Network  < {NetworkPresets.ConfigValue(doc.Network)} >", 3, y++);
            scroll.Add(Ui.Label("Command", 3, y));
            var command = Ui.Field(doc.Command, 12, y++, 40, () => { });
            command.TextChanged += (_, _) => CommandEdited(command.Text);
            Add("command", command);
            Line("Mounts", 3);
            Line($"{"source",-32}{"mode",-6}target", 5);
            var mounts = doc.Mounts;
            for (int i = 0; i < mounts.Count; i++)
                Row($"mount:{i}", $"{mounts[i].Source,-32}{ConfigJsonMode(mounts[i].Mode),-6}{mounts[i].Target}", 5, y++);
            Add("addmount", Ui.Button("+ Add mount", 4, y++, AddMount));
            Line("Environment", 3);
            foreach (var (name, value) in doc.Environment)
                Row($"env:{name}", $"{name,-32}{Shown(value)}", 5, y++);
            Add("addvar", Ui.Button("+ Add variable", 4, y++, AddVariable));
            Line("Workarounds (experimental)", 3);
            var on = doc.Workarounds;
            foreach (var w in Enum.GetValues<Workaround>())
                Row($"workaround:{Workarounds.ConfigValue(w)}", $"[{(on.Contains(w) ? "x" : " ")}] {Workarounds.ConfigValue(w),-20}{Purpose(w)}", 5, y++);
            content.Add(Ui.Label("Changes apply to sessions started after saving", 1, Pos.AnchorEnd(2)));
            content.Add(Ui.Label("←/→ change  a add  Del remove  Ctrl+S save  Esc back", 1, Pos.AnchorEnd(1)));
        }
        scroll.SetContentSize(new Size(76, y));
        shownStatus = StatusSignature();
    }

    static string ConfigJsonMode(MountMode mode) => mode == MountMode.ReadWrite ? "rw" : "ro";

    /// <summary>A variable's value as shown: a string as is, a source as <c>file: …</c> / <c>env: …</c> — never what it holds.</summary>
    public static string Shown(EnvValue value) => value switch
    {
        EnvValue.Literal l => l.Value,
        EnvValue.File f => $"file: {f.Path}",
        EnvValue.Env e => $"env: {e.Name}",
        _ => "",
    };

    /// <summary>A workaround's purpose as its row shows it (TUI spec, Sandbox settings).</summary>
    static string Purpose(Workaround w) => w switch
    {
        Workaround.WaitNamedPipe => "MSBuild and Roslyn named pipes",
        Workaround.FindNamedPipe => "Visual Studio ServiceHub",
        Workaround.VsCommonRegistry => "Visual Studio sign-in packages",
        Workaround.VsUnicodeOutput => "VS C++ full links (link.exe)",
        Workaround.IntelZ7 => "Intel compiler debug info",
        Workaround.ClaudeVoice => "Claude Code /voice",
        _ => "",
    };

    /// <summary>Turns the workaround on its focused row on or off.</summary>
    bool FlipWorkaround(string id)
    {
        if (!id.StartsWith("workaround:") || !Workarounds.TryParse(id["workaround:".Length..], out var w)) return false;
        var on = doc!.Workarounds;
        doc.Workarounds = on.Contains(w) ? [.. on.Where(x => x != w)] : [.. on, w];
        Changed();
        return true;
    }

    void Row(string id, string text, int x, int y) => Add(id, Ui.Row(text, x, y));

    void Add(string id, View v)
    {
        v.Data = id;
        v.HasFocusChanged += (_, e) =>
        {
            if (!e.NewValue || v.SuperView != scroll) return;   // ignore views of an earlier build
            focusId = id;
            Reveal(v);
        };
        scroll!.Add(v);
    }

    /// <summary>Scrolls the settings so <paramref name="v"/> is visible.</summary>
    void Reveal(View v)
    {
        if (scroll is null) return;
        var vp = scroll.Viewport;
        int top = v.Frame.Y;
        if (top < vp.Y) scroll.Viewport = vp with { Y = top };
        else if (top >= vp.Y + vp.Height && vp.Height > 0) scroll.Viewport = vp with { Y = top - vp.Height + 1 };
    }

    View? Focused => scroll?.SubViews.FirstOrDefault(v => v.HasFocus);

    public override void Focus()
    {
        if (scroll is null) return;
        string want = restoreId ?? focusId;
        restoreId = null;
        var target = scroll.SubViews.FirstOrDefault(v => Equals(v.Data, want))
            ?? scroll.SubViews.FirstOrDefault(v => v.CanFocus);
        if (target is null) View.SetFocus();
        else target.SetFocus();
    }

    void Changed()
    {
        modified = true;
        Rebuild();
    }

    /// <summary>Typing in the Command field: no rebuild, which would move the field's cursor — only the section marker changes.</summary>
    void CommandEdited(string text)
    {
        if (doc is null || text == doc.Command) return;
        doc.Command = text;
        modified = true;
        if (configHeader is not null) configHeader.Text = "Config [modified]";
    }

    public override bool OnKey(Key key)
    {
        if (key == Key.Esc) { Leave(back); return true; }
        if (doc is null) return false;
        if (key == Key.S.WithCtrl) { Save(); return true; }
        string id = Focused?.Data as string ?? "";
        if (key == Key.CursorLeft || key == Key.CursorRight)
        {
            int step = key == Key.CursorRight ? 1 : -1;
            if (id == "shell") { doc.Shell = Cycle(ShellCatalog.All, doc.Shell, step); Changed(); return true; }
            if (id == "network") { doc.Network = Cycle(Enum.GetValues<NetworkPreset>(), doc.Network, step); Changed(); return true; }
            if (id.StartsWith("mount:"))
            {
                int i = int.Parse(id[6..]);
                doc.SetMountMode(i, doc.Mounts[i].Mode == MountMode.ReadWrite ? MountMode.ReadOnly : MountMode.ReadWrite);
                Changed();
                return true;
            }
            return FlipWorkaround(id);
        }
        if (key == Key.Space) return FlipWorkaround(id);
        if (key == Key.Delete)
        {
            if (id.StartsWith("mount:")) { doc.RemoveMount(int.Parse(id[6..])); focusId = "addmount"; Changed(); return true; }
            if (id.StartsWith("env:")) { doc.RemoveVariable(id[4..]); focusId = "addvar"; Changed(); return true; }
            return false;
        }
        if (key == Key.A)
        {
            if (id.StartsWith("mount") || id == "addmount" || id is "shell" or "network") { AddMount(); return true; }
            if (id.StartsWith("env") || id == "addvar") { AddVariable(); return true; }
        }
        return false;
    }

    static T Cycle<T>(IReadOnlyList<T> all, T current, int step)
    {
        int i = all.ToList().IndexOf(current);
        return all[((i + step) % all.Count + all.Count) % all.Count];
    }

    void AddMount() => Tui.ShowOverlay(new AddMountDialog(Tui, sandbox.NormalizedFolder, doc!.Mounts, m =>
    {
        doc.AddMount(m);
        focusId = $"mount:{doc.Mounts.Count - 1}";
        Changed();
    }));

    void AddVariable() => Tui.ShowOverlay(new AddVariableDialog(Tui, doc!.Environment.Select(v => v.Key).ToList(), (name, value) =>
    {
        doc.SetVariable(name, value);
        focusId = $"env:{name}";
        Changed();
    }));

    bool Save()
    {
        try { Tui.Engine.SaveConfig(doc!); }
        catch (SbxException e)
        {
            Tui.ShowOverlay(new MessageDialog(Tui, "Can't save", e.Message));
            return false;
        }
        catch (IOException e)
        {
            Tui.ShowOverlay(new MessageDialog(Tui, "Can't save", e.Message));
            return false;
        }
        modified = false;
        readText = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";
        Rebuild();
        return true;
    }

    /// <summary>Leaves via <paramref name="then"/>; with unsaved changes asks first (Cancel, Discard, Save).</summary>
    void Leave(Action then)
    {
        if (!modified) { then(); return; }
        Tui.ShowOverlay(new ConfirmDialog(Tui, "Unsaved changes", $"Save changes to {ConfigPath}?",
            ("Discard", then),
            ("Save", () => { if (Save()) then(); })));
    }

    public override void ConfirmQuit() => Leave(Tui.Exit);

    /// <summary>The 2 s tick: sessions and size; the config file unless there are unsaved edits.</summary>
    public override void Refresh()
    {
        LoadStatus();
        bool changed = StatusSignature() != shownStatus;
        if (!modified) changed |= LoadConfig();
        if (changed) Rebuild();
    }
}
