namespace Sbx.Engine;

/// <summary>Fixed facts per shell kind: names, container command line, attach mode, folders, variables.</summary>
internal static class ShellCatalog
{
    public static IReadOnlyList<ShellKind> All { get; } = Enum.GetValues<ShellKind>();

    public static string ConfigValue(ShellKind kind) => kind switch
    {
        ShellKind.GitBash => "git-bash",
        ShellKind.Cmd => "cmd",
        ShellKind.PowerShell => "powershell",
        ShellKind.Pwsh => "pwsh",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string FullName(ShellKind kind) => kind switch
    {
        ShellKind.GitBash => "Git Bash",
        ShellKind.Cmd => "Command Prompt",
        ShellKind.PowerShell => "PowerShell 5.1",
        ShellKind.Pwsh => "PowerShell 7+",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool TryParse(string value, out ShellKind kind)
    {
        foreach (var k in All)
            if (ConfigValue(k) == value) { kind = k; return true; }
        kind = default;
        return false;
    }

    public static AttachMode Attach(ShellKind kind) => kind == ShellKind.GitBash ? AttachMode.VtRelay : AttachMode.Inherit;

    /// <summary>
    /// The command line the container init starts; <paramref name="executable"/> as found by <see cref="ShellLocator"/>.
    /// <paramref name="claudeSettings"/>: the Claude settings file was written — cmd then gets the <c>claude</c> macro.
    /// <paramref name="launchCommand"/>: the launch command, set in <c>SBX_COMMAND</c> — cmd gets it verbatim; the other shells' startup
    /// hooks read the variable themselves.
    /// <paramref name="claudeLauncher"/>: workaround <c>claude-voice</c> is on — cmd's macro starts <c>claude</c> through <c>SBX_CLAUDE_LAUNCHER</c>;
    /// the other shells' wrappers read the variable themselves.
    /// </summary>
    public static string CommandLine(ShellKind kind, string executable, InstallLayout install, bool claudeSettings, string? launchCommand = null,
        bool claudeLauncher = false) =>
        kind switch
        {
            ShellKind.GitBash => $"{Quote(install.PtyBridgeExe)} {Quote(executable)} --login",
            ShellKind.PowerShell or ShellKind.Pwsh => $"{Quote(executable)} -NoExit -EncodedCommand {EncodedStartup}",
            ShellKind.Cmd when claudeSettings || claudeLauncher || launchCommand is not null => $"{Quote(executable)} /K " + string.Join(" & ",
                new[]
                {
                    claudeSettings || claudeLauncher ? CmdClaudeMacro(claudeSettings, claudeLauncher) : null,
                    launchCommand is null ? null : $"{CmdClearLaunchCommand} & {launchCommand}",
                }.OfType<string>()),
            _ => Quote(executable),
        };

    /// <summary>
    /// Spec, Claude Code status line: a macro, so Ctrl+C in Claude Code brings no "Terminate batch job" prompt. The launcher, when
    /// there is one, finds <c>claude</c> on PATH itself.
    /// </summary>
    static string CmdClaudeMacro(bool settings, bool launcher) =>
        "doskey claude=" + (launcher ? "\"%SBX_CLAUDE_LAUNCHER%\" " : "") + "claude" + (settings ? " --settings \"%SBX_CLAUDE_SETTINGS%\"" : "") + " $*";

    /// <summary>
    /// Spec, Launch command technical design: removes the variable; the command follows verbatim, so cmd parses it as a typed line —
    /// <c>%SBX_COMMAND%</c> would expand only once, leaving a <c>%VAR%</c> inside the command as written.
    /// </summary>
    const string CmdClearLaunchCommand = "set \"SBX_COMMAND=\"";

    /// <summary>
    /// Runs after the profiles load. Spec, Shell prompt: wraps whatever <c>prompt</c> they left, reading the name at prompt time.
    /// Spec, Claude Code status line: <c>claude</c> runs the first <c>claude</c> application with the settings file, when there is one,
    /// through the launcher when <c>SBX_CLAUDE_LAUNCHER</c> is set (workaround <c>claude-voice</c>).
    /// Spec, Launch command technical design: runs <c>SBX_COMMAND</c> in the global scope, as if typed, after removing it.
    /// </summary>
    const string Startup =
        "$global:__sbxPrompt = $function:prompt; function global:prompt { \"(sbx:$env:SBX_SANDBOX) \" + (& $global:__sbxPrompt) }; " +
        "function global:claude { $c = Get-Command claude -CommandType Application -ErrorAction Stop | Select-Object -First 1; " +
        "$s = @(); if ($env:SBX_CLAUDE_SETTINGS) { $s = '--settings', $env:SBX_CLAUDE_SETTINGS }; " +
        "if ($env:SBX_CLAUDE_LAUNCHER) { & $env:SBX_CLAUDE_LAUNCHER $c.Source @s @args } else { & $c @s @args } }; " +
        "if ($env:SBX_COMMAND) { $__sbxCommand = $env:SBX_COMMAND; Remove-Item Env:SBX_COMMAND; " +
        "try { Invoke-Expression $__sbxCommand } finally { Remove-Variable __sbxCommand } }";

    static readonly string EncodedStartup = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Startup));

    /// <summary>Folders put ahead of everything on the session's PATH.</summary>
    public static IReadOnlyList<string> LeadingFolders(ShellKind kind, InstallLayout install) =>
        kind == ShellKind.GitBash ? [install.Shims] : [];

    /// <summary>
    /// Spec, Shell prompt: tags PS1 before each prompt unless already tagged; the tag expands <c>SBX_SANDBOX</c>, so the name is never parsed as prompt escapes.
    /// Spec, Launch command technical design: before the first prompt, runs <c>SBX_COMMAND</c> once, unset first so shells started later don't run it.
    /// </summary>
    const string BashPromptCommand = "case \"$PS1\" in \"(sbx:\"*) ;; *) PS1='(sbx:${SBX_SANDBOX}) '\"$PS1\" ;; esac; " +
        "if [ -n \"${SBX_COMMAND-}\" ]; then __sbx_command=$SBX_COMMAND; unset SBX_COMMAND; eval \"$__sbx_command\"; unset __sbx_command; fi";

    /// <summary>Folders appended to the session's PATH.</summary>
    public static IReadOnlyList<string> Folders(ShellKind kind, string executable, InstallLayout install) => kind == ShellKind.GitBash
        ? [Path.Combine(install.GitRoot, "cmd"), Path.Combine(install.GitRoot, "ucrt64", "bin"), Path.Combine(install.GitRoot, "usr", "bin")]
        : [Path.GetDirectoryName(executable)!];

    /// <summary>Shell-specific session variables, prompt variables included; <paramref name="logonPrompt"/> is the logon environment's <c>PROMPT</c>.</summary>
    public static IReadOnlyDictionary<string, string> Variables(ShellKind kind, string sandboxName, string? logonPrompt) => kind switch
    {
        ShellKind.GitBash => new Dictionary<string, string> { ["CHERE_INVOKING"] = "1", ["PROMPT_COMMAND"] = BashPromptCommand },
        ShellKind.Cmd => new Dictionary<string, string> { ["PROMPT"] = $"(sbx:{sandboxName.Replace("$", "$$")}) {logonPrompt ?? "$P$G"}" },
        _ => new Dictionary<string, string>(),
    };

    static string Quote(string path) => $"\"{path}\"";
}
