using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// sbx settings (TUI spec): the user settings' launch command — edited in memory, saved with Ctrl+S; Remove all sandboxes behind a
/// confirm; where to uninstall sbx (Settings → Apps — distribution spec, Uninstall). An invalid settings file replaces the field.
/// </summary>
internal sealed class SbxSettingsScreen : TuiScreen
{
    const string Hint = "runs in every session; replaces a config's command";

    SettingsDocument? doc;
    string? error;
    bool modified;
    bool removeAllFocused;
    Label? title;
    TextField? field;
    Button? removeAll;

    public SbxSettingsScreen(Tui tui) : base(tui) => Load();

    /// <summary>Reads the settings file; true when what's shown changes.</summary>
    bool Load()
    {
        string shown = $"{doc?.Command}|{error}";
        try
        {
            doc = Tui.Engine.OpenSettings();
            error = null;
        }
        catch (SbxException e)
        {
            doc = null;
            error = $"! Settings invalid: {e.Message}";
        }
        return $"{doc?.Command}|{error}" != shown;
    }

    public override bool HasUnsavedChanges => modified;

    protected override void Fill(View content)
    {
        content.Add(title = Ui.Label(modified ? "Settings [modified]" : "Settings", 1, 0));
        field = null;
        int y = 4;
        if (doc is not null)
        {
            content.Add(Ui.Label("Launch command", 1, 2));
            field = Ui.Field(doc.Command, 17, 2, 50, () => { });
            field.TextChanged += (_, _) => CommandEdited(field.Text);
            content.Add(field, Ui.Label(Hint, 17, 3));
        }
        else y = Math.Max(y, Ui.Wrapped(content, error ?? "", 1, 2, 76));   // a long path wraps onto more rows
        content.Add(removeAll = Ui.Button("Remove all sandboxes", 2, ++y, ConfirmRemoveAll));
        removeAll.HasFocusChanged += (_, e) => removeAllFocused = e.NewValue;
        content.Add(Ui.Label("To uninstall sbx:", 1, y += 2));
        content.Add(Ui.Label("Settings > Apps > sbx", 1, ++y));
        content.Add(Ui.Label(doc is null ? "Esc back" : "Ctrl+S save  Esc back", 1, Pos.AnchorEnd(1)));
        if (field is not null) Ui.Cycle(field, removeAll);
    }

    public override void Focus()
    {
        if (field is not null && !removeAllFocused) field.SetFocus();
        else removeAll?.SetFocus();
    }

    /// <summary>Typing in the field: no rebuild, which would move the field's cursor — only the title's marker changes.</summary>
    void CommandEdited(string text)
    {
        if (doc is null || text == doc.Command) return;
        doc.Command = text;
        modified = true;
        if (title is not null) title.Text = "Settings [modified]";
    }

    public override bool OnKey(Key key)
    {
        if (key == Key.Esc) { Leave(() => Tui.Show(new MainScreen(Tui))); return true; }
        if (key == Key.S.WithCtrl && doc is not null) { Save(); return true; }
        return false;
    }

    bool Save()
    {
        try { Tui.Engine.SaveSettings(doc!); }
        catch (Exception e) when (e is SbxException or IOException or UnauthorizedAccessException)
        {
            Tui.ShowOverlay(new MessageDialog(Tui, "Can't save", e.Message));
            return false;
        }
        modified = false;
        Rebuild();
        return true;
    }

    /// <summary>Leaves via <paramref name="then"/>; with unsaved changes asks first (Cancel, Discard, Save).</summary>
    void Leave(Action then)
    {
        if (!modified) { then(); return; }
        Tui.ShowOverlay(new ConfirmDialog(Tui, "Unsaved changes", $"Save changes to {doc!.Path}?",
            ("Discard", then),
            ("Save", () => { if (Save()) then(); })));
    }

    public override void ConfirmQuit() => Leave(Tui.Exit);

    /// <summary>The 2 s tick: the settings file, unless there are unsaved edits.</summary>
    public override void Refresh()
    {
        if (!modified && Load()) Rebuild();
    }

    static string Failure(Exception e) => e is SbxException ? e.Message : $"unexpected failure ({e.GetType().Name})";

    void ConfirmRemoveAll()
    {
        int n = Tui.Engine.List().Count;
        Tui.ShowOverlay(new ConfirmDialog(Tui, "Remove all sandboxes?",
            $"Ends every session, then deletes all {n} sandbox profiles (orphans included). Project files and configs are not touched.",
            ("Remove all", () => Tui.Work("Removing…", Tui.Engine.RemoveAll,
                report =>
                {
                    Tui.Show(new MainScreen(Tui));
                    if (report.Profiles.FirstOrDefault(p => !p.Complete) is { } failed)
                        Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", CliFormat.RemoveIncomplete(failed)));
                },
                e => Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", Failure(e)))))));
    }
}
