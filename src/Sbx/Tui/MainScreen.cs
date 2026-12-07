using Sbx.Engine;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// Main screen: sandboxes (most recent start first), then orphaned profiles, then <c>+ New sandbox</c>; hints follow the
/// selected row.
/// </summary>
internal sealed class MainScreen : TuiScreen
{
    const string NewSandbox = "+ New sandbox";

    IReadOnlyList<SandboxListing> rows = [];
    readonly List<Button> buttons = [];
    Label? hints1, hints2;
    View? list;
    object? selected;   // SandboxRef, orphan id (string) or NewSandbox
    object? restore;
    string shown = "";

    public MainScreen(Tui tui, SandboxRef? select = null) : base(tui)
    {
        selected = select;
        Load();
    }

    void Load() => rows = Order(Tui.Engine.List());

    static List<SandboxListing> Order(IReadOnlyList<SandboxListing> listing) =>
    [
        .. listing.OfType<SandboxListing.Sandbox>().OrderByDescending(s => s.LastStart ?? DateTimeOffset.MinValue),
        .. listing.OfType<SandboxListing.OrphanProfile>(),
    ];

    static object Key(SandboxListing row) => row switch
    {
        SandboxListing.Sandbox s => s.Ref,
        SandboxListing.OrphanProfile o => o.ProfileId,
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    static bool Same(object? a, object? b) => (a, b) switch
    {
        (SandboxRef x, SandboxRef y) => Paths.Equal(x.ProjectFolder, y.ProjectFolder) && Paths.Equal(x.EffectiveConfigPath, y.EffectiveConfigPath),
        _ => Equals(a, b),
    };

    /// <summary>Row names (TUI spec): folder name; the path when another folder has the same name; plus the config file's name when several sandboxes share the folder.</summary>
    public static Dictionary<SandboxRef, string> Names(IEnumerable<SandboxRef> refs)
    {
        var list = refs.ToList();
        var names = new Dictionary<SandboxRef, string>();
        foreach (var r in list)
        {
            string folder = r.NormalizedFolder;
            string leaf = Leaf(folder);
            bool nameShared = list.Any(o => !Paths.Equal(o.ProjectFolder, r.ProjectFolder) && string.Equals(Leaf(o.NormalizedFolder), leaf, StringComparison.OrdinalIgnoreCase));
            bool folderShared = list.Count(o => Paths.Equal(o.ProjectFolder, r.ProjectFolder)) > 1;
            string name = nameShared ? folder : leaf;
            names[r] = folderShared ? $"{name} ({Path.GetFileName(r.EffectiveConfigPath)})" : name;
        }
        return names;
    }

    static string Leaf(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } l ? l : folder;

    protected override void Fill(View content)
    {
        buttons.Clear();
        restore = selected;   // adding the views moves focus (and so the selection); Focus puts it back
        content.Add(Ui.Label(Ui.Logo, 1, 0));
        content.Add(Ui.Label("Sandboxes", 1, Ui.LogoHeight + 1));
        list = new View { X = 0, Y = Ui.LogoHeight + 3, Width = Dim.Fill(), Height = Dim.Fill(3), CanFocus = true };
        content.Add(list);
        int y = 0;
        var names = Names(rows.OfType<SandboxListing.Sandbox>().Select(s => s.Ref));
        foreach (var row in rows)
        {
            var (label, state) = row switch
            {
                SandboxListing.Sandbox s => (names[s.Ref], CliFormat.State(s.State)),
                SandboxListing.OrphanProfile o => ($"orphaned profile {o.ProfileId}", "orphan"),
                _ => throw new ArgumentOutOfRangeException(nameof(row)),
            };
            var b = Ui.Button(Fit(label, RowWidth - 7 - state.Length), 2, y, () => Enter(row));
            Track(b, Key(row));
            list.Add(b, Ui.Right(state, y));
            y++;
        }
        if (rows.Count == 0) list.Add(Ui.Label("[no sandboxes]", 3, y++));
        var add = Ui.Button(NewSandbox, 2, y, () => Tui.Show(new NewSandboxScreen(Tui)));
        Track(add, NewSandbox);
        list.Add(add);
        list.SetContentSize(new System.Drawing.Size(RowWidth, y + 1));
        content.Add(hints1 = Ui.Label("", 1, Pos.AnchorEnd(2)), hints2 = Ui.Label("", 1, Pos.AnchorEnd(1)));
        shown = Signature();
        Hints();
    }

    const int RowWidth = 78;

    /// <summary>Elides a long name from the left so its row fits: <c>…\one\app</c>.</summary>
    public static string Fit(string name, int width) => name.Length <= width ? name : "…" + name[^(width - 1)..];

    void Track(Button b, object key)
    {
        b.Data = key;
        buttons.Add(b);
        b.HasFocusChanged += (_, e) =>
        {
            if (!e.NewValue || !buttons.Contains(b)) return;
            selected = key;
            Hints();
            Reveal(b);
        };
    }

    /// <summary>Scrolls the list so <paramref name="row"/> is visible (more rows than fit).</summary>
    void Reveal(View row)
    {
        if (list is null) return;
        var vp = list.Viewport;
        int top = row.Frame.Y;
        if (top < vp.Y) list.Viewport = vp with { Y = top };
        else if (vp.Height > 0 && top >= vp.Y + vp.Height) list.Viewport = vp with { Y = top - vp.Height + 1 };
    }

    public override void Focus()
    {
        var want = restore ?? selected;
        restore = null;
        var target = buttons.FirstOrDefault(b => Same(b.Data, want)) ?? buttons[0];
        target.SetFocus();
        selected = target.Data;
        Hints();
    }

    SandboxListing? Selected => rows.FirstOrDefault(r => Same(Key(r), selected));

    void Hints()
    {
        if (hints1 is null || hints2 is null) return;
        (hints1.Text, hints2.Text) = Selected switch
        {
            SandboxListing.Sandbox { State: SandboxState.Running } => ("Enter start  x stop  s settings  Del remove", ", sbx settings"),
            SandboxListing.Sandbox => ("Enter start  s settings  Del remove", ", sbx settings"),
            SandboxListing.OrphanProfile => ("Del remove", ", sbx settings"),
            _ => rows.Count == 0 ? (", sbx settings", "") : ("Enter new sandbox", ", sbx settings"),
        };
    }

    void Enter(SandboxListing row)
    {
        if (row is SandboxListing.Sandbox s) Tui.StartSession(s.Ref);
    }

    public override bool OnKey(Key key)
    {
        if (key.AsRune.Value == ',') { Tui.Show(new SbxSettingsScreen(Tui)); return true; }
        switch (Selected)
        {
            case SandboxListing.Sandbox { State: SandboxState.Running } s when key == Terminal.Gui.Input.Key.X:
                Stop(s.Ref);
                return true;
            case SandboxListing.Sandbox s when key == Terminal.Gui.Input.Key.S:
                Tui.Show(new SandboxSettingsScreen(Tui, s.Ref, back: () => Tui.Show(new MainScreen(Tui, s.Ref))));
                return true;
            case SandboxListing row when key == Terminal.Gui.Input.Key.Delete:
                ConfirmRemove(row);
                return true;
        }
        return false;
    }

    void Stop(SandboxRef r)
    {
        try { Tui.Engine.Stop(r); }
        catch (SbxException e) { Tui.ShowOverlay(new MessageDialog(Tui, "Can't stop", e.Message)); }
        Refresh();
    }

    void ConfirmRemove(SandboxListing row)
    {
        var names = Names(rows.OfType<SandboxListing.Sandbox>().Select(s => s.Ref));
        switch (row)
        {
            case SandboxListing.Sandbox s:
                string size = CliFormat.Size(Tui.Engine.Status(s.Ref).ProfileSizeBytes);
                string message = s.State is SandboxState.Running running
                    ? $"Ends its {running.Sessions} running sessions, then deletes its sandbox profile ({size})."
                    : $"Deletes its sandbox profile ({size}); {CliFormat.LoginsNotice}. Project files and config are not touched.";
                Tui.ShowOverlay(new ConfirmDialog(Tui, $"Remove {names[s.Ref]}?", message, ("Remove", () => Remove(row, () => Tui.Engine.Remove(s.Ref)))));
                break;
            case SandboxListing.OrphanProfile o:
                Tui.ShowOverlay(new ConfirmDialog(Tui, $"Remove orphaned profile {o.ProfileId}?",
                    $"Deletes the profile folder ({CliFormat.Size(o.SizeBytes)}). No sandbox refers to it.",
                    ("Remove", () => Remove(row, () => Tui.Engine.RemoveOrphan(o.ProfileId)))));
                break;
        }
    }

    void Remove(SandboxListing row, Func<RemoveReport> remove)
    {
        int at = rows.ToList().IndexOf(row);
        Tui.Work("Removing…", remove,
            report =>
            {
                if (report.Profiles.FirstOrDefault(p => !p.Complete) is { } failed)
                {
                    Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", CliFormat.RemoveIncomplete(failed)));
                    Refresh();
                    return;
                }
                Load();
                selected = at < rows.Count ? Key(rows[at]) : rows.Count > 0 ? Key(rows[^1]) : NewSandbox;
                Rebuild();
            },
            e =>
            {
                Tui.ShowOverlay(new MessageDialog(Tui, "Can't remove", e is SbxException ? e.Message : $"unexpected failure ({e.GetType().Name})"));
                Refresh();
            });
    }

    string Signature() => string.Join("|", rows.Select(r => r switch
    {
        SandboxListing.Sandbox s => $"{s.Ref.NormalizedFolder}>{s.Ref.EffectiveConfigPath}>{CliFormat.State(s.State)}",
        SandboxListing.OrphanProfile o => o.ProfileId,
        _ => "",
    }));

    /// <summary>The 2 s tick: reload; rebuild only when something changed, keeping the selection.</summary>
    public override void Refresh()
    {
        Load();
        if (Signature() != shown) Rebuild();   // focus returns to the selected row, or the first one if it's gone
    }
}
