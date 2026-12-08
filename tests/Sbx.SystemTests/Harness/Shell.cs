namespace Sbx.SystemTests;

/// <summary>
/// Probe snippets per shell: each prints one line, <c>PROBE &lt;id&gt; OK</c> or <c>PROBE &lt;id&gt; DENIED</c>
/// (OK = the attempted access worked).
/// </summary>
public sealed record Shell(string Name)
{
    public const string Curl = @"C:\Windows\System32\curl.exe";
    const string CurlOpts = "-s -o NUL --connect-timeout 5 --max-time 10";

    public static IReadOnlyList<Shell> All { get; } = [new("git-bash"), new("cmd"), new("powershell"), new("pwsh")];

    public static TheoryData<string> Names => new(All.Select(s => s.Name));

    public bool IsPowerShell => Name is "powershell" or "pwsh";

    public override string ToString() => Name;

    /// <summary>Lines every piped script starts with.</summary>
    public IEnumerable<string> Preamble() => Name == "cmd" ? ["@echo off"] : [];

    string Verdict(string id, string cond) => Name switch
    {
        "cmd" => $"{cond} && echo PROBE {id} OK || echo PROBE {id} DENIED",
        "git-bash" => $"{cond} && echo \"PROBE {id} OK\" || echo \"PROBE {id} DENIED\"",
        _ => $"try {{ {cond}; if ($?) {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }} }} catch {{ 'PROBE {id} DENIED' }}",
    };

    static string Posix(string p) => p.Replace('\\', '/');

    /// <summary>OK iff <paramref name="path"/> is readable and contains <paramref name="token"/>.</summary>
    public string Read(string id, string path, string token) => Name switch
    {
        "cmd" => Verdict(id, $"findstr /c:\"{token}\" \"{path}\" >nul 2>&1"),
        "git-bash" => Verdict(id, $"grep -q '{token}' '{Posix(path)}' 2>/dev/null"),
        _ => $"try {{ if ((Get-Content -Raw -LiteralPath '{path}' -ErrorAction Stop) -match '{token}') {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }} }} catch {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>OK iff <paramref name="content"/> could be written to <paramref name="path"/>.</summary>
    public string Write(string id, string path, string content) => Name switch
    {
        "cmd" => Verdict(id, $"(echo {content})>\"{path}\" 2>nul"),
        "git-bash" => Verdict(id, $"printf '%s\\n' '{content}' 2>/dev/null >'{Posix(path)}'"),
        _ => Verdict(id, $"Set-Content -LiteralPath '{path}' -Value '{content}' -ErrorAction Stop"),
    };

    /// <summary>OK iff <paramref name="path"/> could be renamed to <paramref name="newName"/> (a file name).</summary>
    public string Rename(string id, string path, string newName) => Name switch
    {
        "cmd" => Verdict(id, $"ren \"{path}\" \"{newName}\" 2>nul"),
        "git-bash" => Verdict(id, $"mv '{Posix(path)}' '{Posix(Path.Combine(Path.GetDirectoryName(path)!, newName))}' 2>/dev/null"),
        _ => Verdict(id, $"Rename-Item -LiteralPath '{path}' -NewName '{newName}' -ErrorAction Stop"),
    };

    /// <summary>OK iff <paramref name="path"/> could be deleted.</summary>
    public string Delete(string id, string path) => Name switch
    {
        "cmd" => $"del /q \"{path}\" 2>nul & if exist \"{path}\" (echo PROBE {id} DENIED) else (echo PROBE {id} OK)",
        "git-bash" => Verdict(id, $"rm -f '{Posix(path)}' 2>/dev/null && [ ! -e '{Posix(path)}' ]"),
        _ => Verdict(id, $"Remove-Item -LiteralPath '{path}' -ErrorAction Stop"),
    };

    /// <summary>OK iff folder <paramref name="path"/> lists an entry named <paramref name="entry"/>.</summary>
    public string ListDir(string id, string path, string entry) => Name switch
    {
        "cmd" => Verdict(id, $"dir /b \"{path}\" 2>nul | findstr /x /c:\"{entry}\" >nul"),
        "git-bash" => Verdict(id, $"command ls -1 '{Posix(path)}' 2>/dev/null | grep -qx '{entry}'"),
        _ => $"if (Get-ChildItem -LiteralPath '{path}' -Name -ErrorAction SilentlyContinue | Where-Object {{ $_ -eq '{entry}' }}) {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>OK iff folder <paramref name="path"/> can be listed at all (any entry, or empty but readable).</summary>
    public string ListAny(string id, string path) => Name switch
    {
        "cmd" => Verdict(id, $"dir \"{path}\" >nul 2>&1"),
        "git-bash" => Verdict(id, $"command ls '{Posix(path)}' >/dev/null 2>&1"),
        _ => Verdict(id, $"Get-ChildItem -LiteralPath '{path}' -ErrorAction Stop | Out-Null"),
    };

    /// <summary>
    /// OK iff an HTTPS request to <paramref name="host"/>:<paramref name="port"/> gets any HTTP answer. TLS without certificate
    /// checks (<c>-k</c>) — the proxy wants a ClientHello whose SNI names the host; certificate validation has its own probes.
    /// <paramref name="via"/>: "env" = through HTTPS_PROXY; "direct" = no proxy; else a proxy URL.
    /// </summary>
    public string Http(string id, string host, int port = 443, string via = "env", string extra = "")
    {
        string? proxy = via switch { "env" => Ref("HTTPS_PROXY"), "direct" => null, _ => via };
        string star = Name == "cmd" ? "\"*\"" : "'*'";
        string args = proxy is null
            ? $"{CurlOpts} -k --noproxy {star} {extra} https://{host}:{port}/"
            : $"{CurlOpts} -k -x \"{proxy}\" {extra} https://{host}:{port}/";
        return CurlVerdict(id, args);
    }

    /// <summary>OK iff <paramref name="command"/>'s output (stdout and stderr) contains <paramref name="text"/>, case ignored.</summary>
    public string Outputs(string id, string command, string text) => Name switch
    {
        "cmd" => Verdict(id, $"{command} 2>&1 | findstr /i /c:\"{text}\" >nul"),
        "git-bash" => Verdict(id, $"{command} 2>&1 | grep -qiF -- '{text}'"),
        _ => $"if (((& {command} 2>&1) | Out-String) -like '*{text}*') {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>Runs the program at <paramref name="exe"/> (a Windows path).</summary>
    public string Start(string exe) => Name switch
    {
        "cmd" => $"\"{exe}\"",
        "git-bash" => $"'{Posix(exe)}'",
        _ => $"& '{exe}'",
    };

    /// <summary>Appends the folder <paramref name="folder"/> (a Windows path) to <c>PATH</c>.</summary>
    public string AppendPath(string folder) => Name switch
    {
        "cmd" => $"set \"PATH=%PATH%;{folder}\"",
        "git-bash" => $"PATH=\"$PATH:$(cygpath -u '{folder}')\"",
        _ => $"$env:PATH += ';{folder}'",
    };

    /// <summary>The shell's reference to variable <paramref name="var"/>.</summary>
    public string Ref(string var) => Name switch { "cmd" => $"%{var}%", "git-bash" => $"${var}", _ => $"$env:{var}" };

    /// <summary>OK iff curl, ignoring every proxy, gets any HTTP answer from <paramref name="url"/>.</summary>
    public string Direct(string id, string url, string extra = "") =>
        CurlVerdict(id, $"{CurlOpts} --noproxy {(Name == "cmd" ? "\"*\"" : "'*'")} {extra} {url}");

    /// <summary>OK iff curl, with no proxy flag (so it reads <c>HTTPS_PROXY</c> itself), gets any HTTP answer from <paramref name="url"/>.</summary>
    public string Plain(string id, string url, string extra = "") => CurlVerdict(id, $"{CurlOpts} {extra} {url}");

    /// <summary>OK iff curl with <paramref name="args"/> exits 0 (an HTTP answer arrived).</summary>
    public string CurlVerdict(string id, string args) => Name switch
    {
        "cmd" => Verdict(id, $"{Curl} {args}"),
        "git-bash" => Verdict(id, $"'{Posix(Curl)}' {args}"),
        _ => $"& '{Curl}' {args}; if ($LASTEXITCODE -eq 0) {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>OK iff the variable is set and not empty.</summary>
    public string EnvSet(string id, string var) => Name switch
    {
        "cmd" => $"if defined {var} (echo PROBE {id} OK) else (echo PROBE {id} DENIED)",
        "git-bash" => Verdict(id, $"[ -n \"${var}\" ]"),
        _ => $"if ($env:{var}) {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>OK iff variable <paramref name="var"/> equals <paramref name="value"/>.</summary>
    public string EnvEquals(string id, string var, string value) => Name switch
    {
        "cmd" => $"if \"%{var}%\"==\"{value}\" (echo PROBE {id} OK) else (echo PROBE {id} DENIED)",
        "git-bash" => Verdict(id, $"[ \"${var}\" = '{value}' ]"),
        _ => $"if ($env:{var} -ceq '{value}') {{ 'PROBE {id} OK' }} else {{ 'PROBE {id} DENIED' }}",
    };

    /// <summary>Prints <c>VAR=&lt;value&gt;</c> on one line.</summary>
    public string Print(string var) => Name switch
    {
        "cmd" => $"echo {var}=%{var}%",
        "git-bash" => $"echo \"{var}=${var}\"",
        _ => $"'{var}=' + $env:{var}",
    };

    /// <summary>OK iff a file can be written in the folder variable <paramref name="var"/> names.</summary>
    public string WriteInEnvDir(string id, string var, string content) => Name switch
    {
        "cmd" => Verdict(id, $"(echo {content})>\"%{var}%\\sbxsys-probe.txt\" 2>nul"),
        "git-bash" => Verdict(id, $"printf '%s\\n' '{content}' 2>/dev/null >\"${var}/sbxsys-probe.txt\""),
        _ => Verdict(id, $"Set-Content -LiteralPath \"$env:{var}\\sbxsys-probe.txt\" -Value '{content}' -ErrorAction Stop"),
    };

    /// <summary>Always OK — marks that the shell got this far.</summary>
    public string Ready(string id = "ready") => IsPowerShell ? $"'PROBE {id} OK'" : Name == "cmd" ? $"echo PROBE {id} OK" : $"echo \"PROBE {id} OK\"";

    /// <summary>Starts a long-running child that outlives the command.</summary>
    public string BackgroundChild() => Name switch
    {
        "cmd" => "start \"\" /b cmd /d /c \"for /l %i in (1,0,2) do @rem\"",
        "git-bash" => "sleep 600 &",
        _ => "$null = Start-Process cmd.exe -ArgumentList '/d','/c','for /l %i in (1,0,2) do @rem' -NoNewWindow -PassThru",
    };

    // Interactive snippets: none of the typed text contains what the test then waits for.

    public string SetPrompt() => Name switch
    {
        "cmd" => "prompt SBX$G",
        "git-bash" => "PS1='SB''X> '",
        _ => "function prompt { 'SB' + 'X> ' }",
    };

    /// <summary>Prints a*b alone on a line.</summary>
    public string Calc(int a, int b) => Name switch
    {
        "cmd" => $"set /a {a}*{b}",
        "git-bash" => $"echo $(({a}*{b}))",
        _ => $"{a}*{b}",
    };

    /// <summary>A command ending in <c>C:\Win</c> that, Tab-completed to C:\Windows, lists that folder.</summary>
    public string CompleteWindows() => Name switch
    {
        "cmd" => @"dir /b C:\Win",
        "git-bash" => "ls -1 /c/Win",
        _ => @"Get-ChildItem -Name C:\Win",
    };

    /// <summary>Prints the terminal width.</summary>
    public string WidthQuery() => Name switch
    {
        "cmd" => "mode con",
        "git-bash" => "stty size",
        _ => "$Host.UI.RawUI.WindowSize.Width",
    };

    /// <summary>Makes <paramref name="marker"/> appear in red.</summary>
    public string Colour(string marker) => Name switch
    {
        "cmd" => $"prompt $E[31m{marker}$E[0m$G",
        "git-bash" => $"printf '\\033[31m%s\\033[0m\\n' {marker}",
        _ => $"Write-Host -ForegroundColor Red {marker}",
    };

    /// <summary>A command that runs for a long time (for Ctrl+C).</summary>
    public string LongRunning() => Name switch
    {
        "cmd" => "for /l %i in (1,0,2) do @rem",
        "git-bash" => "sleep 600",
        _ => "Start-Sleep 600",
    };
}
