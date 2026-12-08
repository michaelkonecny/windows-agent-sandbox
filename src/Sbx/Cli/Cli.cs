using System.CommandLine;
using Sbx.Engine;

namespace Sbx;

/// <summary>The command line: parses arguments, calls the engine, prints, returns the exit code. Never prints a stack trace.</summary>
internal sealed class Cli(IEngine engine, TextWriter output, TextWriter error, CliEnvironment env)
{
    public int Run(string[] args)
    {
        var root = BuildCommands();
        if (args.Length == 0)
        {
            if (env.InputIsTerminal && env.OutputIsTerminal)
            {
                if (engine.UpdateCheckDue) env.SpawnUpdateCheck();
                return Guard(() => env.RunTui(engine));
            }
            args = ["--help"];
        }
        var parsed = root.Parse(args);
        return parsed.Invoke(new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false });
    }

    RootCommand BuildCommands()
    {
        var root = new RootCommand("sbx - run AI agents in isolated Windows sandboxes");
        var verbose = new Option<bool>("--verbose", "-v") { Description = "Also log to stderr", Recursive = true };
        root.Add(verbose);

        Argument<string> PathArg() => new("path") { Description = "Project folder (default: current folder)", DefaultValueFactory = _ => "." };
        Option<string?> ConfigOpt() => new("--config") { Description = @"Config file (default: <path>\.sandbox\config.json)" };

        // install and uninstall: hidden — Setup's hooks do their job for users; kept for dev builds and the test zip (distribution spec, Hidden commands).
        var install = new Command("install", "One-time setup (unprivileged)") { Hidden = true };
        install.SetAction(_ => Guard(Install));
        root.Add(install);

        var initPath = PathArg();
        var init = new Command("init", @"Scaffold .sandbox\config.json") { initPath };
        init.SetAction(r => Guard(() => Init(r.GetValue(initPath)!)));
        root.Add(init);

        root.Add(Addressed("start", "Open a session; creates the sandbox on its first start", Start));
        root.Add(Addressed("stop", "End every session of the sandbox", Stop));
        root.Add(Addressed("status", "Sandbox details and its sessions", Status));

        var list = new Command("list", "Every sandbox with its state");
        list.SetAction(_ => Guard(List));
        root.Add(list);

        var rmPath = PathArg();
        var rmConfig = ConfigOpt();
        var all = new Option<bool>("--all") { Description = "Remove every sandbox, including orphaned profiles" };
        var rm = new Command("rm", "Remove the sandbox: stop it, delete its profile and history entry") { rmPath, rmConfig, all };
        rm.SetAction(r => Guard(() => r.GetValue(all) ? RemoveAll() : Remove(Address(r.GetValue(rmPath)!, r.GetValue(rmConfig)))));
        root.Add(rm);

        var uninstall = new Command("uninstall", "Remove every sandbox and sbx's data folder") { Hidden = true };
        uninstall.SetAction(_ => Guard(Uninstall));
        root.Add(uninstall);

        var update = new Command("update", "Install the newest release");
        update.SetAction(_ => Guard(Update));
        root.Add(update);

        var check = new Command(UpdateCheckProcess.Verb, "Run the daily update check (spawned in the background)") { Hidden = true };
        check.SetAction(_ => { engine.CheckForUpdate(); return 0; });
        root.Add(check);
        return root;

        Command Addressed(string name, string description, Func<SandboxRef, int> handler)
        {
            var path = PathArg();
            var config = ConfigOpt();
            var cmd = new Command(name, description) { path, config };
            cmd.SetAction(r => Guard(() => handler(Address(r.GetValue(path)!, r.GetValue(config)))));
            return cmd;
        }
    }

    /// <summary>A sandbox is its folder plus its config file; never a name.</summary>
    SandboxRef Address(string path, string? config)
    {
        string folder = Path.GetFullPath(path, env.CurrentDirectory);
        if (File.Exists(folder)) throw new SbxException($"{folder} is a file — give the project folder as the path and the file as `--config <file>`");
        return new SandboxRef(folder, config is null ? null : Path.GetFullPath(config, env.CurrentDirectory));
    }

    int Install()
    {
        foreach (string w in engine.Install()) error.WriteLine($"warning: {w}");
        output.WriteLine("sbx installed.");
        return 0;
    }

    int Init(string path)
    {
        output.WriteLine($"config created: {engine.Init(Path.GetFullPath(path, env.CurrentDirectory))}");
        return 0;
    }

    /// <summary>start, list, status: the cached update notice, and a due check spawned in the background (distribution spec, Update check).</summary>
    void AnnounceUpdates()
    {
        if (engine.UpdateNotice is { } notice) error.WriteLine(notice);
        if (engine.UpdateCheckDue) env.SpawnUpdateCheck();
    }

    int Start(SandboxRef sandbox)
    {
        AnnounceUpdates();
        if (!engine.IsInstalled)
        {
            error.WriteLine(CliFormat.FinishingSetup);   // PrepareStart runs the pending install step (~12 s)
            error.Flush();
        }
        var plan = engine.PrepareStart(sandbox);
        foreach (string w in plan.Warnings) error.WriteLine($"warning: {w}");
        if (plan.AnotherSessionRunning)
        {
            error.WriteLine(CliFormat.AnotherSession);
            error.Flush();
            env.Delay(TimeSpan.FromSeconds(1));
        }
        return engine.RunSession(plan, CancellationToken.None);
    }

    int Stop(SandboxRef sandbox)
    {
        var r = engine.Stop(sandbox);
        output.WriteLine(r.Stopped == 0 ? "sandbox not running." : $"sandbox stopped ({r.Stopped} {(r.Stopped == 1 ? "session" : "sessions")}).");
        return 0;
    }

    int Status(SandboxRef sandbox)
    {
        var s = engine.Status(sandbox);
        AnnounceUpdates();
        output.WriteLine($"folder:     {s.Ref.NormalizedFolder}");
        output.WriteLine($"config:     {s.Ref.EffectiveConfigPath}");
        if (s.Entry is null)
        {
            output.WriteLine("state:      never started");
            return 0;
        }
        output.WriteLine($"state:      {CliFormat.State(s.State)}");
        output.WriteLine($"profile:    {s.Entry.Profile.Root} ({CliFormat.Size(s.ProfileSizeBytes)})");
        output.WriteLine($"last start: {CliFormat.Time(s.Entry.LastStart)}");
        foreach (var x in s.Sessions)
            output.WriteLine($"session {x.SessionId}: sbx start PID {x.HostPid}, container PID {(x.ContainerPid == 0 ? "-" : x.ContainerPid)}, proxy port {x.ProxyPort?.ToString() ?? "-"}");
        return 0;
    }

    int List()
    {
        var rows = engine.List();
        AnnounceUpdates();
        if (rows.Count == 0)
        {
            output.WriteLine("no sandboxes.");
            return 0;
        }
        foreach (var row in rows)
        {
            switch (row)
            {
                case SandboxListing.Sandbox s:
                    string config = CliFormat.CustomConfig(s.Ref) is { } c ? $"  config {c}" : "";
                    output.WriteLine($"{s.Ref.ProjectFolder}{config}  {CliFormat.State(s.State)}  last start {CliFormat.Time(s.LastStart)}");
                    break;
                case SandboxListing.OrphanProfile o:
                    output.WriteLine($"orphaned profile {o.ProfileId}  {CliFormat.Size(o.SizeBytes)}");
                    break;
            }
        }
        return 0;
    }

    int Update()
    {
        int shown = -1;
        var r = engine.Update(
            (current, next) => output.WriteLine($"updating sbx {current} -> {next}"),
            percent =>
            {
                if (percent / 10 == shown / 10) return;   // a line per 10 %
                shown = percent;
                output.WriteLine($"downloading {percent}%");
            });
        output.WriteLine(r.Installed is { } v ? $"sbx {v} is installed - run sbx again to use it" : $"sbx {r.Current} is up to date");
        return 0;
    }

    int Remove(SandboxRef sandbox) => Report(engine.Remove(sandbox));

    int RemoveAll()
    {
        var r = engine.RemoveAll();
        if (r.Profiles.Count == 0) output.WriteLine("no sandboxes.");
        return Report(r);
    }

    int Uninstall()
    {
        var u = engine.Uninstall();
        int code = Report(u.Removed);
        if (u.DataFolderRemoved) output.WriteLine($"removed sbx's data folder {u.DataFolder}.");
        else error.WriteLine($"error: could not remove sbx's data folder {u.DataFolder}; run `sbx uninstall` again");
        output.WriteLine(u.InstalledBySetup
            ? "to remove sbx itself: Settings > Apps > sbx > Uninstall"
            : $"to finish, delete the install folder: {u.InstallFolder}");
        return u.DataFolderRemoved ? code : 1;
    }

    int Report(RemoveReport report)
    {
        foreach (var p in report.Profiles)
        {
            if (p.Complete)
                output.WriteLine($"removed {CliFormat.Removed(p)}: deleted its profile ({CliFormat.Size(p.SizeBytes)}); {CliFormat.LoginsNotice}.");
            else
                error.WriteLine($"error: {CliFormat.RemoveIncomplete(p)}");
        }
        return report.Complete ? 0 : 1;
    }

    /// <summary>Known failures: one line, exit 1. Anything else: one line naming the log, exit 1; the stack trace goes to the log only.</summary>
    int Guard(Func<int> action)
    {
        try { return action(); }
        catch (SbxException e)
        {
            error.WriteLine($"error: {e.Message}");
            return 1;
        }
        catch (Exception e)
        {
            CliApp.LogUnexpected(e);
            error.WriteLine($"error: unexpected failure ({e.GetType().Name}); details in {env.LogPath}");
            return 1;
        }
    }
}
