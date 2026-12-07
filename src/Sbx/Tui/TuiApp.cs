using Sbx.Engine;
using Terminal.Gui.App;

namespace Sbx;

/// <summary>
/// The fullscreen UI (specs/tui) on the real console. A session gets the bare terminal: the app is stopped and disposed,
/// the session runs, and a new app is created on the same <see cref="Tui"/> state.
/// </summary>
internal static class TuiApp
{
    public static int Run(IEngine engine)
    {
        var host = new ConsoleSessionHost();
        var scheduler = new AppScheduler();
        var tui = new Tui(engine, host, scheduler, Environment.CurrentDirectory);
        while (true)
        {
            using (IApplication app = Application.Create())
            {
                app.Init();
                scheduler.App = app;
                host.App = app;
                var root = tui.Attach(app);
                void Stop() => app.RequestStop();
                tui.ExitRequested += Stop;
                host.Report();
                if (!tui.Exited) app.Run(root);
                tui.ExitRequested -= Stop;
                root.Dispose();
                scheduler.App = null;
                host.App = null;
            }
            if (tui.Exited || !host.HasPending) return 0;
            host.RunPending();
        }
    }
}
