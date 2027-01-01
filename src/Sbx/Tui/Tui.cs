using Sbx.Engine;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sbx;

/// <summary>
/// The TUI's controller (specs/tui/spec.md): keeps the current screen, the open dialog and the status line; builds the
/// window for an app; starts sessions through the <see cref="ISessionHost"/>.
/// </summary>
internal sealed class Tui(IEngine engine, ISessionHost host, ITuiScheduler scheduler, string cwd)
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan NoticeFor = TimeSpan.FromSeconds(1);

    TuiScreen? screen;
    TuiOverlay? overlay;
    Window? root;
    View? body;
    Label? status;
    string statusText = "";

    public IEngine Engine { get; } = engine;
    public ITuiScheduler Scheduler { get; } = scheduler;
    public string Cwd { get; } = cwd;

    /// <summary>A start or long engine call is under way: keys are dropped (TUI spec, Start).</summary>
    public bool Busy { get; private set; }

    /// <summary>Set once the TUI should end (Ctrl+C, uninstall).</summary>
    public bool Exited { get; private set; }

    public event Action? ExitRequested;

    public TuiScreen? Screen => screen;
    public TuiOverlay? Overlay => overlay;

    /// <summary>Builds the window for <paramref name="app"/>, showing the current screen (Welcome or main on first call).</summary>
    public Window Attach(IApplication app)
    {
        root = new Window { BorderStyle = LineStyle.Single, Arrangement = ViewArrangement.Fixed };
        Ui.InAccent(root.Border!.GetOrCreateView());
        body = new View { Width = Dim.Fill(), Height = Dim.Fill(1), CanFocus = true };
        status = new Label { Text = statusText, X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill(1) };
        root.Add(body, status);
        root.KeyDown += (_, key) => key.Handled = OnKey(key) || key == Key.Esc;   // Esc never quits the app
        app.Keyboard.KeyDown += (_, key) =>   // before any view sees the key
        {
            if (key == Key.C.WithCtrl) { key.Handled = true; Quit(); }
            else if (Busy) key.Handled = true;   // a start or long call is under way: drop it
        };
        root.IsModalChanged += (_, e) => { if (e.Value) Refocus(); };   // Begin/Run move focus; put it back
        bool first = screen is null;
        screen ??= new MainScreen(this);
        Mount(screen);
        if (overlay is not null) MountOverlay(overlay);
        Scheduler.After(RefreshEvery, Tick);   // timers die with the app; each attach starts the tick again
        if (first && !Engine.IsInstalled) FinishSetup();
        return root;
    }

    /// <summary>The install step, pending after a failed install hook or an update (distribution spec, Install step on first use).</summary>
    void FinishSetup() => Work(CliFormat.FinishingSetup, Engine.Install,
        warnings =>
        {
            Show(new MainScreen(this));
            if (warnings.Count > 0) ShowOverlay(new MessageDialog(this, "Setup finished, with warnings", string.Join("\n", warnings)));
        },
        e => ShowOverlay(new MessageDialog(this, "Can't finish setup", e is SbxException ? e.Message : $"unexpected failure ({e.GetType().Name})")));

    /// <summary>Focus where the open dialog or the current screen wants it.</summary>
    public void Refocus()
    {
        if (overlay is not null) overlay.Focus();
        else screen?.Focus();
    }

    bool OnKey(Key key)
    {
        if (Busy) return true;
        if (overlay is not null) return overlay.OnKey(key) || true;   // modal: nothing below sees keys
        return screen?.OnKey(key) ?? false;
    }

    void Tick()
    {
        if (Exited) return;
        if (!Busy) screen?.Refresh();
        Scheduler.After(RefreshEvery, Tick);
    }

    public void Show(TuiScreen next)
    {
        screen = next;
        if (root is not null) Mount(next);
    }

    void Mount(TuiScreen s)
    {
        var view = s.Build();   // new views first: focus events from the old ones being removed are ignored
        body!.RemoveAll();
        view.Enabled = overlay is null;
        body.Add(view);
        if (overlay is null) s.Focus();
    }

    /// <summary>Rebuilds a screen's views from its state (if it's the current one), keeping focus where it was.</summary>
    public void Rebuild(TuiScreen s)
    {
        if (s != screen || root is null) return;
        Mount(s);
    }

    public void ShowOverlay(TuiOverlay next)
    {
        if (overlay is not null && root is not null) root.Remove(overlay.View);
        overlay = next;
        if (root is not null) MountOverlay(next);
    }

    void MountOverlay(TuiOverlay o)
    {
        if (screen is not null) screen.View.Enabled = false;
        root!.Add(o.Build());
        o.Focus();
    }

    public void RebuildOverlay(TuiOverlay o)
    {
        if (o != overlay || root is null) return;
        root.Remove(o.View);
        MountOverlay(o);
    }

    public void CloseOverlay(TuiOverlay o)
    {
        if (o != overlay) return;
        overlay = null;
        if (root is null) return;
        root.Remove(o.View);
        if (screen is null) return;
        screen.View.Enabled = true;
        screen.Focus();
    }

    public string StatusText
    {
        get => statusText;
        set { statusText = value; if (status is not null) status.Text = value; }
    }

    /// <summary>Ctrl+C: quit, asking first when Sandbox settings has unsaved changes.</summary>
    public void Quit()
    {
        if (screen?.HasUnsavedChanges == true && overlay is null) screen.ConfirmQuit();
        else Exit();
    }

    public void Exit()
    {
        Exited = true;
        ExitRequested?.Invoke();
    }

    /// <summary>Runs <paramref name="work"/> in the background behind a progress line; keys are dropped meanwhile.</summary>
    public void Work<T>(string progress, Func<T> work, Action<T> done, Action<Exception> failed)
    {
        Busy = true;
        StatusText = progress;
        Scheduler.Background(work,
            r => { Busy = false; StatusText = ""; done(r); },
            e => { Busy = false; StatusText = ""; failed(e); });
    }

    /// <summary>
    /// Start (TUI spec): checks first; a refusal → dialog. On a running sandbox, the "another session" notice for 1 s.
    /// Then the hand-over; afterwards the main screen with <c>Session ended (exit N)</c>.
    /// </summary>
    public void StartSession(SandboxRef sandbox)
    {
        StartPlan plan;
        try { plan = Engine.PrepareStart(sandbox); }
        catch (SbxException e)
        {
            ShowOverlay(new MessageDialog(this, "Can't start", e.Message));
            return;
        }
        Busy = true;
        if (plan.AnotherSessionRunning)
        {
            StatusText = CliFormat.AnotherSession;
            Scheduler.After(NoticeFor, () => HandOver(sandbox, plan));
        }
        else HandOver(sandbox, plan);
    }

    void HandOver(SandboxRef sandbox, StartPlan plan) =>
        host.HandOver(
            () =>
            {
                foreach (string w in plan.Warnings) Console.Error.WriteLine($"warning: {w}");   // on the bare console, as sbx start does
                return Engine.RunSession(plan, CancellationToken.None);
            },
            code =>
            {
                Busy = false;
                Show(new MainScreen(this, select: sandbox));
                StatusText = $"Session ended (exit {code})";
            },
            e =>
            {
                Busy = false;
                Show(new MainScreen(this, select: sandbox));
                StatusText = "";
                if (e is SessionFailed f) ShowOverlay(new MessageDialog(this, "Session failed", f.Message, f.LogPath));
                else if (e is SbxException s) ShowOverlay(new MessageDialog(this, "Session failed", s.Message));
                else ShowOverlay(new MessageDialog(this, "Session failed", $"unexpected failure ({e.GetType().Name})"));
            });

    /// <summary>The screen text the user sees — for tests and diagnostics.</summary>
    public static string ScreenText(IApplication app) => app.Driver?.ToString() ?? "";
}
