using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// Add mount (TUI spec): source, mode, optional <c>@profile/</c> or <c>@session/</c> target. Refuses — with the reason in the dialog — a source
/// that doesn't exist, a bad target, or a source or target already in the list.
/// </summary>
internal sealed class AddMountDialog(Tui tui, string projectFolder, IReadOnlyList<ConfigMount> existing, Action<ConfigMount> added) : TuiOverlay(tui)
{
    string source = "", target = "";
    MountMode mode = MountMode.ReadOnly;
    string? error;
    TextField? sourceField, targetField;
    View? modeRow;
    string focus = "source";
    string? restore;

    protected override int Width => 66;

    protected override void Fill(View box)
    {
        restore = focus;   // adding the views moves focus; Focus puts it back
        box.Add(Ui.Label("Add mount", 1, 0));
        box.Add(Ui.Label("Source", 1, 2), sourceField = Ui.Field(source, 9, 2, Width - 12, Submit));
        box.Add(Ui.Label("Mode", 1, 3), modeRow = Ui.Row($"< {(mode == MountMode.ReadWrite ? "rw" : "ro")} >", 9, 3));
        box.Add(Ui.Label("Target", 1, 4), targetField = Ui.Field(target, 9, 4, Width - 12, Submit));
        box.Add(Ui.Label("optional — where it appears in the sandbox profile", 9, 5));
        if (error is not null) box.Add(Ui.Label(error, 1, 7));
        box.Add(Ui.Hints("Enter to add  Esc to cancel", 1, 9));
        Ui.Cycle(sourceField, modeRow, targetField);
        sourceField.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "source"; };
        modeRow.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "mode"; };
        targetField.HasFocusChanged += (_, e) => { if (e.NewValue) focus = "target"; };
    }

    public override void Focus() => ((restore ?? focus) switch { "mode" => modeRow, "target" => targetField, _ => sourceField } as View)!.SetFocus();

    void Keep()
    {
        source = sourceField!.Text;
        target = targetField!.Text;
    }

    public override bool OnKey(Key key)
    {
        if ((key == Key.CursorLeft || key == Key.CursorRight) && modeRow!.HasFocus)
        {
            Keep();
            mode = mode == MountMode.ReadWrite ? MountMode.ReadOnly : MountMode.ReadWrite;
            Rebuild();
            return true;
        }
        if (key == Key.Enter) { Submit(); return true; }
        return base.OnKey(key);
    }

    void Submit()
    {
        Keep();
        error = Check();
        if (error is not null) { Rebuild(); return; }
        Close();
        added(new ConfigMount(source.Trim(), mode, target.Trim() is { Length: > 0 } t ? t : null));
    }

    string? Check()
    {
        string s = source.Trim(), t = target.Trim();
        if (s.Length == 0) return "! Source is empty";
        string? full = Resolve(s);
        if (full is null || (!Directory.Exists(full) && !File.Exists(full))) return $"! Source not found: {s}";
        if (t.Length > 0)
        {
            if (!AliasPath.HasPrefix(t)) return "! Target must start with @profile/ or @session/";
            if (t.Replace('\\', '/').Split('/').Contains("..")) return "! Target must not contain ..";
        }
        if (existing.Any(m => Resolve(m.Source) is { } other && Paths.Equal(other, full))) return $"! Already mounted: {s}";
        if (t.Length > 0 && existing.Any(m => string.Equals(m.Target?.TrimEnd('/'), t.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            return $"! Target already used: {t}";
        return null;
    }

    /// <summary>A mount source as the config resolves it: <c>~</c> = the user's profile; relative = the project folder.</summary>
    string? Resolve(string s)
    {
        try
        {
            if (s == "~" || s.StartsWith("~/") || s.StartsWith(@"~\"))
                s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), s.Length > 2 ? s[2..] : "");
            return Path.GetFullPath(s, projectFolder);
        }
        catch (ArgumentException) { return null; }
    }
}
