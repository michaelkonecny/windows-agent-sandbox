using Terminal.Gui.App;

namespace Sbx;

/// <summary>The production scheduler: timers on the current app's main loop; background work on the thread pool.</summary>
internal sealed class AppScheduler : ITuiScheduler
{
    /// <summary>The running app; a timer set on an earlier app (before a hand-over) never fires.</summary>
    public IApplication? App { get; set; }

    public void After(TimeSpan delay, Action action)
    {
        var app = App;
        app?.AddTimeout(delay, () =>
        {
            if (ReferenceEquals(App, app)) action();
            return false;
        });
    }

    public void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed)
    {
        var app = App ?? throw new InvalidOperationException("no running app");
        Task.Run(() =>
        {
            try
            {
                var result = work();
                app.Invoke(() => done(result));
            }
            catch (Exception e) { app.Invoke(() => failed(e)); }
        });
    }
}
