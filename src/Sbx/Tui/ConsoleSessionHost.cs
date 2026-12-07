using Terminal.Gui.App;

namespace Sbx;

/// <summary>
/// The production hand-over: stops the running app (which gives the terminal back), lets <see cref="TuiApp"/> run the
/// session on the bare console, and reports the result once the next app is up.
/// </summary>
internal sealed class ConsoleSessionHost : ISessionHost
{
    (Func<int> Session, Action<int> Done, Action<Exception> Failed)? pending;

    public IApplication? App { get; set; }

    /// <summary>The result of the last session, to report once the TUI is drawable again.</summary>
    public Action? Completion { get; private set; }

    public bool HasPending => pending is not null;

    public void HandOver(Func<int> session, Action<int> done, Action<Exception> failed)
    {
        pending = (session, done, failed);
        App?.RequestStop();
    }

    /// <summary>Runs the pending session on the console (no app running).</summary>
    public void RunPending()
    {
        var (session, done, failed) = pending!.Value;
        pending = null;
        ConsoleInput.Flush();
        try
        {
            int code = session();
            Completion = () => done(code);
        }
        catch (Exception e) { Completion = () => failed(e); }
    }

    public void Report()
    {
        var c = Completion;
        Completion = null;
        c?.Invoke();
    }
}
