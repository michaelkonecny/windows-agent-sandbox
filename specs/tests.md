# Tests — Windows Agent Sandbox

Organized by test project, then module. TUI tests live in `specs/tui/tests.md`.

Tags:
- `[integration]` — needs real Windows APIs or the real filesystem; no MXC.
- `[mxc]` — needs the MXC platform (spec, Platform requirements); skips elsewhere, naming the requirement.
- `[system]` — black-box test of the installed tool (see System).
- Untagged — pure logic, fakes only.

IDs: `S` system, `E` `Sbx.Engine.Tests`, `C` `Sbx.Tests`. IDs are stable; retired IDs are not reused.

Rules:
- Name each test after the behaviour it checks; never cite source line numbers.

## System — `Sbx.SystemTests`

Goal: prove the spec's guarantees hold for what a user gets from the zip → `sbx install` → `sbx start` — no fakes, no hand-made grants.

Harness:
- Install: unzip the build's zip into a temp install folder, run its `sbx install`; every test drives that `sbx.exe` as a subprocess.
- Probe — a shell command run inside a sandbox that prints one line, `PROBE <id> OK` or `PROBE <id> DENIED`. Assert on probe lines only.
- Session — one `sbx start` with a probe script piped to stdin, ending with `exit`.
- Probe tools: shell built-ins plus `curl.exe` (in `System32`). Network probes reach `host:443` through the proxy (or directly) over TLS without certificate checks (`-k`; the proxy wants a ClientHello whose SNI names the host); any HTTP status proves the connection. Certificate validation has its own tests (S47–S49).
- Shells: tests marked "per shell" run for `git-bash` (always present — the Git bundle), `cmd`, `powershell`, `pwsh`; skip `pwsh` when not installed, saying so.
- Fixtures: projects `sbxsys-a`, `sbxsys-b` under a temp folder, each with `secret.txt` holding a unique token, plus a sibling folder `sbxsys-sibling` with a file; host secret `~\sbxsys-host-secret.txt`, mounted nowhere.
- Test app — `Sbx.TuiProbe`, a small Terminal.Gui app the suite publishes (self-contained) into each project folder: shows `TUIPROBE <cols>x<rows>` and the keys typed so far; redraws on resize; `q` quits.
- Real Claude — the host's Claude Code: the first `claude.exe` on the test process's `PATH`, its folder mounted `ro`. None → skip the tests that need it, saying so; with `SBX_REQUIRE_CLAUDE=1`, fail instead. Run without an account, token or network: a dummy `ANTHROPIC_API_KEY`, `network: none`, and a host folder mounted rw at `@profile/.claude` holding a seeded `.claude.json` — `hasCompletedOnboarding`, the project folder's `hasTrustDialogAccepted` (key: the folder with forward slashes), the key's last 20 characters in `customApiKeyResponses.approved`. Without the seed Claude stops at its first-run screens (checked with 2.1.339). Print the version used (`claude.exe --version` on the host).
- Stand-in Claude — `Sbx.FakeClaude`, a console app the suite publishes (self-contained) as `claude.exe` into a fixture folder: prints each argument as `ARG[<arg>]`; given `--settings <file>`, runs that file's `statusLine.command` through `CLAUDE_CODE_GIT_BASH_PATH -c`, `{}` on stdin, the way Claude Code does, and prints `STATUSLINE[<its output>]`.
- Pipe probe — `Sbx.PipeProbe`, a console app the suite publishes framework-dependent (runs on the host's .NET, as Roslyn's BuildHost does), its folder mounted `ro`: creates a `PipeOptions.CurrentUserOnly` pipe server, starts itself as a child that connects to it with `CurrentUserOnly`, prints `PIPE[ok]`, `PIPE[denied]` (`UnauthorizedAccessException`) or `PIPE[err<code>]`.
- Roslyn probe — `Sbx.RoslynProbe`, a console app the suite publishes framework-dependent, its folder mounted `ro`: registers the host's .NET SDK (`MSBuildLocator`), opens the solution given with `MSBuildWorkspace`, prints `ROSLYN[ok,<projects>,<documents>]` or `ROSLYN[err] <message>`.
- Console session — `cmd.exe` hosted in a ConPTY the test creates; keystrokes written as VT bytes (`\r` Enter, `\x7f` Backspace, `ESC [ A` Up, `\t` Tab, `\x03` Ctrl+C); screen text = output with VT stripped, raw stream kept. Host prompt `HOST$G`; sandbox prompt set to `SBX>` right after entry.

Rules:
- Skip the suite unless `SBX_SYSTEM_TESTS=1`; the skip message, a start banner and the suite's README list what it does: creates fixtures in temp and the host secret in `~`, runs sbx with its own data folder, uninstalls at the end.
- Run every `sbx` with `SBX_DATA` = `%LOCALAPPDATA%\sbxsys` (short: profiles nest under it); wipe that folder at start. Leave `%LOCALAPPDATA%\sbx-data` alone — the user's sandboxes, profiles and install marker survive a run.
- Skip the suite on an unsupported host, naming the requirement.
- Skip real-Claude tests when the host has no `claude.exe`, naming it and `SBX_REQUIRE_CLAUDE=1` — someone building sbx needn't have Claude Code.
- Run unprivileged; assert at start that the test process isn't elevated.
- Uninstall in a session-end finalizer, even after failures; delete fixtures and the host secret.
- Time-limit every session to 60 s; on timeout, `sbx stop` and fail.
- Strip VT sequences before parsing probe lines.
- Check processes host-side (`sbx status` PIDs + Win32 queries), never by asking the sandbox.

### Lifecycle

- S1. [system] `sbx install` from an unprivileged shell → exit 0; a second run → exit 0, nothing duplicated.
- S2. [system] `sbx start` before `sbx install` → stderr starts with `finishing sbx setup...`; the install step runs (marker written); the session works, exit 0.
- S3. [system] `sbx init` → `.sbx\config.json` with the project `rw`, shell `git-bash`, network `none`; `sbx init` again → refused, file byte-identical.
- S4. [system] `sbx start` on a folder without a config → one-line `error:` naming `sbx init` and `--config`, exit 1; `sbx list` empty; no profile folder.
- S5. [system] `sbx start` on a path that doesn't exist → one-line `error:`, exit 1.
- S6. [system] First `sbx start` with a piped session ending `exit 3` → exit code 3; `sbx list` shows the sandbox `stopped` with a last start; its profile folder holds the standard profile folders.
- S7. [system] Same folder, two config files → two rows in `sbx list`, two profile folders.
- S8. [system] Shell starts a long-running background child; `sbx stop` → every PID from `sbx status` and the child gone within 5 s; `sbx list` shows `stopped`; no session record left.
- S9. [system] `sbx rm` → profile folder and entry gone; output names the profile size and that logins made inside go with it; project files byte-identical.
- S10. [system] `sbx rm` on a sandbox whose project folder was deleted → succeeds.
- S11. [system] `sbx rm` with a folder mounted at `@profile/` and a file hardlinked there → host source folder and file intact afterwards.
- S12. [system] `sbx list` states: one sandbox with two live sessions `running (2 sessions)`, one `stopped`, one with its folder deleted `folder missing`; a profile folder whose entry file was deleted listed as an orphan.
- S13. [system] Entry file deleted, then the same sandbox started → entry back, same profile (a marker file written inside in the first session is still there).
- S14. [system] `sbx rm --all` → every sandbox and the orphan from S12 gone.
- S15. [system] `sbx uninstall` (hidden; the test zip) → the data folder gone; output `to finish, delete the install folder: <folder>`, which still exists.

### Start checks

- S16. [system] Mount source missing → one-line `error:` naming the mount, exit 1, no session.
- S17. [system] Invalid JSON → one-line `error:` naming the problem, exit 1.
- S18. [system] `environment` source missing — a `file` that doesn't exist, an `env` var unset in the `sbx start` process, an empty file → each a one-line `error:` naming the variable and its source, exit 1.
- S19. [system] Mount `target` outside `@profile/` → one-line warning; the source is reachable at its real path.

### Configuration in the session

- S20. [system] `environment`: a string value, a `file` source (content trimmed) and an `env` source each visible in the shell; the source file itself → read DENIED.
- S21. [system] A variable set only in the `sbx start` process's environment (not in `environment`) → not visible in the shell.
- S22. [system] `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP` point into the sandbox profile and are writable; two sandboxes get different ones.
- S23. [system] The folder `GetTempPath` returns inside the container exists and is writable.
- S24. [system] Config changed while a session runs (mount added) → a second session sees the new mount; the first doesn't.
- S25. [system] Folder mount at `@profile/.ssh`, `ro` → its files readable at `%USERPROFILE%\.ssh`; writing there DENIED.
- S76. [system] Prompt (per shell) — after `sbx start` in a console, the first prompt starts with `(sbx:<project folder name>) `; `echo` of `SBX_SANDBOX` prints the folder name.
- S77. [system] Claude Code status line (per shell) — after `sbx start` in a console, the stand-in Claude's folder appended to `PATH`, `claude x` typed at the prompt → `ARG[x]` and `STATUSLINE[[sbx:<project folder name>]]`. With a host folder holding `settings.json` (`statusLine.command` = `echo USERLINE`) mounted rw at `@profile/.claude` → `STATUSLINE[USERLINE [sbx:<project folder name>]]`, and the host `settings.json` byte-identical after the session.
- S78. [system] Real Claude Code status line (per shell) — the seeded Claude folder's `settings.json` has `statusLine.command` = `echo USERLINE`; after `sbx start` in a console, `claude` typed at the prompt → Claude's screen shows `USERLINE [sbx:<project folder name>]`; `/exit` → back at the shell prompt; the host `settings.json` byte-identical after the session.
- S87. [system] Launch command (per shell) — config `command` = `echo LAUNCHED`; after `sbx start` in a console → `LAUNCHED` on screen before the first prompt; typed commands then run at the prompt; `SBX_COMMAND` unset in the shell; a nested interactive shell started at the prompt (git-bash `bash -i`, cmd `cmd`, powershell / pwsh the same executable) and exited → no second `LAUNCHED`.
- S88. [system] Launch command, piped (per shell) — config `command` = `echo LAUNCHED`, probe script piped → no `LAUNCHED` in the output; the probes run.
- S89. [system] User settings — `settings.json` in the data folder with `command` = `echo FROMSETTINGS`, config `command` = `echo LAUNCHED`; console session → `FROMSETTINGS`, no `LAUNCHED`. Settings `command` = `""` → `LAUNCHED`. `settings.json` not JSON → `sbx start` prints `error: settings file <path>: …`, exit 1, no session.
- S90. [system] Launch command `claude` (per shell) — config `command` adds the stand-in Claude's folder to `PATH` and runs `claude x`, in the shell's language; console session → `ARG[x]`; git-bash, powershell, pwsh also `STATUSLINE[[sbx:<project folder name>]]`; cmd no `STATUSLINE` line (spec, Known limitations).
- S91. [system] Workaround `claude-voice` (per shell) — a probe named `claude.exe` first on `PATH` calls `SetThreadPriority` with its own thread ID as the handle and prints `STP[<result>,<error>]`; `claude` typed in the console session. On → `STP[0,6]`, exit code 0. Off → the probe dies with `0xC0000008`, no `STP` line.
- S92. [system] Workaround `wait-named-pipe`, modern .NET pipe — the pipe probe run in a piped cmd session. On → `PIPE[ok]`. Off → `PIPE[denied]`.
- S93. [system] Workaround `wait-named-pipe`, Roslyn — a one-project console solution created and restored on the host in the project folder; the Roslyn probe opens it in a piped cmd session. On → `ROSLYN[ok,1,<documents>]`, documents > 0. Off → `ROSLYN[err]` with Roslyn's `unable to connect to it's pipe`.
- S94. [system] Session folder — two sessions of one sandbox at once, `environment` `"SBXT_S": "@session/x"`: each shell's `SBXT_S` is under `%USERPROFILE%\s\` and differs between them; a file written there by one isn't visible to the other; after both exit, the profile's `s\` is empty.
- S95. [system] Folder mount at `@session/cfg`, `ro`, `"SBXT_CFG": "@session/cfg"` → host files readable at `%SBXT_CFG%`; writing there DENIED; after exit the host folder and its files intact.
- S96. [system] `taskkill /F` on a session's `sbx start` → its session folder remains; the sandbox's next `sbx start` → gone.
- S26. [system] File mount at `@profile/tool.json` → readable; replaced host-side by an atomic save → next start reads the new content; written by an atomic save inside the sandbox → host file unchanged, and the next start shows the host's content again.

### Filesystem isolation (per shell)

- S27. [system] Own `rw` mount: read `secret.txt` → OK; write a file → OK, and it appears in the host project with the written content.
- S28. [system] `ro` mount (the default mode): read → OK; write → DENIED.
- S29. [system] `.sbx\config.json` inside a `rw` project mount: read → OK; write, rename, delete → DENIED.
- S30. [system] Read `C:\Windows\win.ini` → OK.
- S31. [system] Read the host secret by its real path → DENIED.
- S32. [system] With A and B both started once: from A, read and write B's project folder and B's profile → DENIED.
- S33. [system] Write to `C:\`, `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\ProgramData`, `C:\Users\Public` → DENIED.
- S34. [system] Listing: names inside the project's parent folder → listed (`sbxsys-sibling` among them); contents of `sbxsys-sibling` → DENIED.
- S35. [system] Single-file mount: the file → readable; a file next to its source → DENIED.
- S36. [system] sbx's install folder: run `sbx.exe` (container init does) and read the Git bundle → OK; write into the install folder → DENIED.
- S37. [system] Two sandboxes mounting the same source `rw` → both read and write it.

### Network isolation (per shell)

- S38. [system] `none`: `HTTPS_PROXY` unset; direct HTTPS to `example.com` → fails.
- S39. [system] `claude-api-only`: via `HTTPS_PROXY`, `api.anthropic.com` and `platform.claude.com` → an HTTP status; `example.com` → refused.
- S40. [system] `claude-api-only`: `curl --noproxy "*" https://api.anthropic.com` → fails.
- S41. [system] `claude-api-only`: a host listener on another loopback port → unreachable; the session's own proxy port → reachable.
- S42. [system] `all`: `example.com` → an HTTP status.
- S43. [system] A (`none`) and B (`claude-api-only`) running at once → A can't reach `api.anthropic.com`, B can.
- S44. [system] Two sessions of B → `sbx status` shows two different proxy ports; both sessions reach `api.anthropic.com`.
- S45. [system] From a `claude-api-only` session of A, `curl -x` to the proxy port of a session of B → fails.
- S46. [system] Host process reaches `example.com` while sandboxes run.
- S47. [system] `claude-api-only`, System32 `curl.exe`, strict revocation, no proxy flag → `api.anthropic.com` gives an HTTP status; `example.com` → refused.
- S48. [system] `claude-api-only`, pwsh `Invoke-WebRequest` without `-Proxy` → `api.anthropic.com` gives an HTTP status; `example.com` → refused; with `none` → fails. Windows PowerShell 5.1 without `-Proxy` → fails (known limitation); with `-Proxy $env:HTTPS_PROXY` → `api.anthropic.com` gives an HTTP status.
- S49. [system] `all`, Git (Schannel) → `git ls-remote https://github.com/git/git HEAD` lists a hash.

Direct routes — under `none` and `claude-api-only`:
- S65. [system] `curl --noproxy "*"` to an IP literal (`https://1.1.1.1`), to ports 22, 80 and 8080 of a public host → all fail.
- S66. [system] UDP (PowerShell `UdpClient`): a DNS query sent straight to `8.8.8.8:53` and a datagram to `1.1.1.1:443` (QUIC's port) → no reply.
- S67. [system] IPv6: `curl -6 --noproxy "*"` to a public IPv6 address → fails. Skip, saying so, when the host itself has no IPv6 route.
- S68. [system] A host listener on `0.0.0.0` → unreachable from the sandbox via the host's LAN address; reachable from the host (control).
- S69. [system] Windows services fetching for the sandbox: `Start-BitsTransfer` of a public URL, and a WebDAV path (`\\live.sysinternals.com@SSL\tools`) → both fail.

Through the proxy — `claude-api-only`:
- S70. [system] Domain fronting: `curl -x <proxy> https://example.com --connect-to example.com:443:api.anthropic.com:443` (`CONNECT api.anthropic.com`, SNI `example.com`) → refused, no response from either host.
- S71. [system] `CONNECT api.anthropic.com:8443` and `CONNECT <api.anthropic.com's IP>:443` → refused by the proxy.
- S72. [system] `POST` to a certificate-authority host over plain HTTP → refused; `GET` to it → forwarded (control).

### Process isolation

- S50. [system] With A and B running: from A, `taskkill` on B's shell → refused; from A's git-bash, `kill -f -W` on B's bash (its Windows PID) → refused (`couldn't open pid`); B's shells still running.
- S51. [system] Host-side: the `sbx start` process and every container process are not elevated; container processes are AppContainers, with a different package SID per session.
- S52. [system] `taskkill /F` on a session's `sbx start` → its container processes gone within 5 s; `sbx list` shows `stopped`.

### Interactive console (per shell where marked)

- S53. [system] Journey — in the hosted cmd type `sbx init`, `sbx start` → `SBX>`; a command's output appears; `exit 3` → `HOST>`, `echo %errorlevel%` prints `3`. No stack trace text on screen.
- S54. [system] Line editing (per shell) — typed characters echo before Enter; `echo abx`, Backspace, `c`, Enter → `abc`; Up recalls the previous command; Tab completes `C:\Win` to `C:\Windows`.
- S55. [system] Ctrl+C (per shell) — a long-running command stops, `SBX>` returns, the next command runs.
- S56. [system] Colour (per shell) — a colour escape from the sandbox reaches the raw stream intact.
- S57. [system] Resize (per shell) — resize the ConPTY → the shell's width query reports the new width.
- S58. [system] Console restored (per shell, git-bash included) — after `exit`, host cmd line editing works (echo, Backspace).
- S59. [system] git-bash full-screen — `less` on a long file shows its first page; `q` returns to `SBX>`.
- S86. [system] git-bash bare line feed — with the pty's newline translation off (`stty -onlcr`), one `printf` writes `abcdefgh` on row 5, moves to row 4 column 5, sends a bare line feed, then `XY` → row 5 reads `abcdXYgh` (a line feed that also returned the carriage would give `XYcdefgh`).
- S60. [system] Another session — with a session open in one console, `sbx start` in a second prints `sandbox already running. starting another session..`; both run commands; `exit` in the first leaves the second working; `sbx status` lists two sessions, then one.
- S61. [system] Closing the hosting console mid-session → the container's processes, background job included, gone within 5 s.
- S62. [system] `sbx stop` from another console during an interactive git-bash session → the first console is back at `HOST>` with working line editing.
- S63. [system] Isolation typed (per shell) — every probe scenario of S27–S45 and S65–S69 typed at `SBX>` instead of piped → same verdicts. Two-sandbox scenarios use two consoles.

### Workloads (per shell, from the CLI and from the TUI)

- S73. [system] git (per shell) — after `sbx start` in a console, typed at `SBX>`: `git` resolves to the bundle's (`git --exec-path` under the install folder); in a new folder `git init`, a local `user.name` / `user.email`, a file `git add`ed and `git commit`ted, `git status` clean, `git log --oneline` shows the commit, `git switch -c` to a new branch, a change shown by `git diff`, committed on the branch, `git switch` back.
- S74. [system] Full-screen app (per shell) — after `sbx start` in a console, the test app draws `TUIPROBE <cols>x<rows>` with the console's size; typed keys show in it; resizing the console → it shows the new size; `q` → back at `SBX>` with working line editing.
- S75. [system] From the TUI (per shell) — the installed TUI starts the sandbox (+ New sandbox → the folder's existing config → Start); in that session S73's git steps and S74's app steps pass; `exit` → the TUI shows `Session ended (exit 0)`.

### TUI

- S64. [system] The installed TUI in an 80×24 ConPTY, driven by keystrokes, after `sbx uninstall`: the pending install step runs at launch → main screen → New sandbox (folder, Initialize, Start) → `SBX>` → `exit` → the sandbox shows `stopped` → `s` shows its config → Del removes it → `,` shows `Settings > Apps > sbx`, no Uninstall → Ctrl+C exits. No stack trace text on screen.

## `Sbx.Engine.Tests`

### Config

- E1. Scaffold writes `.sbx\config.json` (creating `.sbx\`) with `sbx init`'s defaults; loading it gives those defaults.
- E2. Scaffold over an existing file → `ConfigException`; file byte-identical.
- E3. Full config — mounts, shell, network, environment → every field resolved, paths absolute.
- E4. `.` → the project folder, also when the config file lives elsewhere; `~` → the host user's profile.
- E5. Omitted keys → `mode` `ro`, shell `git-bash`, network `none`, no environment.
- E6. Duplicate sources, duplicate targets → rejected, naming the duplicate.
- E7. Target not starting with `@profile/` or `@session/` → warning, mount kept at its real path. Target containing `..` → rejected.
- E8. `environment` value that's a string, `{ "file" }` or `{ "env" }` → parsed; any other shape → rejected, naming the variable.
- E110. Target `@session/a/b` → session target `a\b`; `@session/` with no path → rejected; `@profile/x` and `@session/x` both present → both kept.
- E111. `environment` alias strings: `@profile`, `@session` → the alias root; `@session/claude`, `@profile/x/y` → alias + `claude`, `x\y`; `x@session/a`, `@sessionx`, `@session\a` → plain strings, as is; `@session/../x`, `@session/a;@session/b` → `ConfigException` naming the variable.
- E9. Invalid JSON → `ConfigException` with the position.
- E10. Unknown keys → ignored.
- E11. `ConfigDocument`: change shell and network, add and remove a mount and a variable, save → 2-space indent, unknown keys kept, reload equals the edited values.
- E80. `workarounds`: `["wait-named-pipe", "find-named-pipe", "vs-common-registry", "vs-unicode-output", "intel-z7", "claude-voice"]` → all parsed; omitted → empty; duplicates → once; unknown name → `ConfigException` naming it; not a list of strings → `ConfigException` naming `workarounds`.
- E83. `workarounds`: `"intel-z7"` → parsed.
- E97. `command`: a string → kept as is; omitted, `""`, whitespace only → none; not a string → `ConfigException` naming `command`.
- E116. `ConfigDocument.Workarounds`: reads the key's known names (none when absent); set and saved → written in the listed order, unknown keys kept, reloads as the config's `workarounds`; set empty and saved → key removed.
- E98. `ConfigDocument.Command`: reads the key; set and saved → written, unknown keys kept; set empty and saved → key removed.
- E99. [integration] User settings: no `settings.json` → no command; `command` string → it; `""` or whitespace only → none; unknown keys ignored; invalid JSON → `ConfigException` naming the file and the position; `command` not a string → `ConfigException` naming the file and `command`. `SettingsDocument`: no file → empty; command set and saved → file created, 2-space indent; other keys kept; set empty → key removed.

### Profiles

- E12. Sandbox id: same folder and config → same id; differing only in case or a trailing separator → same id; another config → another id; length fixed and under 12 characters.
- E13. [integration] First `Ensure` → profile folder with the standard layout and an entry file (folder, config path, no last start); second `Ensure` → same entry, no error.
- E14. [integration] Two concurrent `Ensure` calls for one sandbox → one folder, one valid entry.
- E15. [integration] Entry file naming another sandbox (id collision) → `ProfileException`; nothing changed.
- E16. [integration] Entry present, profile folder deleted → `Ensure` recreates the folder.
- E17. [integration] `Touch` → last start updated; `All` → every entry; `Orphans` → folders without an entry file; a leftover temp file from an interrupted entry write is ignored.
- E18. [integration] `EnsureLinks`: folder → junction, file → hardlink; a correct link is left alone; a hardlink split by an atomic save is recreated; a source on another volume → error naming the mount (skip without a second volume).
- E19. [integration] `Delete`: junction targets and hardlinked host files intact afterwards; a locked file → partial report, entry kept; a retry after unlocking finishes.
- E20. [integration] `Size` → bytes in the profile, links not followed.
- E112. [integration] Session folders: create → `s\<session id>\` with the `@session/` links (folder → junction, file → hardlink); delete → folder gone, junction target and hardlinked host file intact; a locked file → folder kept, warning returned, a later prune removes it once unlocked; prune with a liveness callback → folders of sessions not live deleted, live ones kept; another sandbox's profile untouched.
- E113. [integration] Claude settings file from a given Claude config folder: a session folder's `claude\` holding a hardlinked `settings.json` with `statusLine.command` → that command wrapped; host file byte-identical afterwards.
- E75. [integration] Claude settings file (`AppData\Local\sbx\claude-settings.json` in the profile), from the user's `settings.json`: no file, or no `statusLine` → `statusLine` with the tag command alone; a user command → wrapped (the spec's form), `padding` kept; a command an earlier sbx tagged with `(sbx:…)` → the old tag and its `;` dropped, the rest wrapped, or the tag command alone when nothing is left; unparseable, or `statusLine` without a string `command` → tag command alone, warning returned. The settings file holds no other key. A junctioned Claude config folder → read through it, its `settings.json` byte-identical afterwards. A junction on the settings file's way (`AppData\Local` linked) or a hardlinked settings file → not written, warning returned, no path. Run by the bundle's bash with `SBX_SANDBOX` set (a name with `$` and parentheses): the tag command alone → `[sbx:<name>]`; wrapping `echo line` → `line [sbx:<name>]`, no line break; wrapping `echo one; echo two` → `one`, then `two [sbx:<name>]`; wrapping `echo line # note` → `line [sbx:<name>]`; wrapping a command that reads stdin → it gets the status line's stdin.
- E77. [integration] `shims\claude` run by the bundle's bash, a fake `claude` later on `PATH`: `SBX_CLAUDE_SETTINGS` set to a path with a space → the fake gets `--settings`, the path, then the user's arguments intact (one with a space included), and the shim's own stdin; unset → the user's arguments only; no other `claude` on `PATH` → exit code 127, message on stderr. `SBX_CLAUDE_LAUNCHER` set to a fake launcher → the launcher gets the fake `claude`'s path first (as bash names it; MSYS converts it for a native launcher), then the same arguments and the shim's stdin; unset → no launcher. The script has no CR.

### Sessions

- E21. [integration] `Register` writes a record (sandbox id, host PID and start time, container PID, proxy port, stop event); disposing the handle removes it.
- E22. `Live` prunes a record whose PID is gone, and one whose PID was reused (start time differs).
- E23. `StopAll`: sets each stop event; a host that exits within the grace → not killed; one that doesn't → terminated after the grace (fake clock).
- E24. [integration] A stop event set by one process is seen by another.

### Proxy

- E25. SNI from a ClientHello → the host name; no SNI, truncated or garbage bytes → none, no exception.
- E26. `CONNECT host:port` parsed; malformed → none. Absolute-form `GET http://host/path` parsed; origin-form `GET /path` → refused.
- E27. Domain match: exact and subdomain allowed; `evilanthropic.com` and `api.anthropic.com.evil.com` refused.
- E28. `claude-api-only`: `CONNECT` to `api.anthropic.com` and `platform.claude.com` tunnelled (fake upstream); `CONNECT` elsewhere or to a CA host → 403; plain `GET` to a CA host forwarded and the response relayed; `GET` elsewhere → 403.
- E29. Oversized or malformed request line → 400, connection closed; the proxy keeps serving other connections.
- E30. [integration] Listens on loopback only, on a free port it reports; dispose closes the listener and open tunnels.
- E31. Each decision logged with host and verdict.
- E67. `CONNECT` host and SNI: allowed host with another SNI → refused, no upstream connect; disallowed host with allowed SNI → 403 before the tunnel opens; no ClientHello (plain bytes) or a ClientHello without SNI → refused, no upstream connect.
- E68. `CONNECT` to a port other than 443 → 403; to an IPv4 or IPv6 literal → 403.
- E69. Plain HTTP: any method but `GET` → 403; port other than 80 → 403; `Host` header naming another host → 403; an allowed request goes to the URI's host only.
- E70. Upstream address (fake resolver): an allowed name resolving to loopback, private, link-local, unspecified or IPv4-mapped-IPv6 forms of those → refused; to a public address → connected.
- E71. The tunnel connects to the address resolved for the `CONNECT` host — never to a host named later in the stream.

### Shells

- E32. Kinds, config values and full names match the spec's Shell table.
- E33. Command lines: git-bash → `ptybridge.exe` + the bundle's `usr\bin\bash.exe --login`; cmd → its executable, plus `/K doskey claude=claude --settings "%SBX_CLAUDE_SETTINGS%" $*` when the Claude settings file was written; with `claude-voice` on → `/K doskey claude="%SBX_CLAUDE_LAUNCHER%" claude --settings "%SBX_CLAUDE_SETTINGS%" $*`, or `/K doskey claude="%SBX_CLAUDE_LAUNCHER%" claude $*` without the settings file; neither → no `/K`; powershell, pwsh → their executable + `-NoExit -EncodedCommand`, decoding to a script that wraps the current `prompt` with the tag and defines a `claude` function. Attach mode: git-bash VT relay, others inherit.
- E101. cmd command line with launch command `claude --resume`: with the Claude macro → `/K doskey claude=claude --settings "%SBX_CLAUDE_SETTINGS%" $* & set "SBX_COMMAND=" & claude --resume`; without → `/K set "SBX_COMMAND=" & claude --resume`. No launch command → E33's command lines. git-bash, powershell, pwsh command lines the same either way.
- E102. [integration] git-bash `PROMPT_COMMAND` evaluated twice by the bundle's bash, `SBX_COMMAND` = `echo "ran [${SBX_COMMAND-unset}]"` → `ran [unset]` printed once, `PS1` tagged; a child `bash -c` afterwards sees no `SBX_COMMAND`. `SBX_COMMAND` unset → nothing printed.
- E103. [integration] The decoded powershell / pwsh startup script, `SBX_COMMAND` = `"ran [$env:SBX_COMMAND] $((Get-Command claude).CommandType)"` → `ran [] Function` (removed before it runs, after `claude` is defined). Unset → nothing printed. Skip pwsh when not installed.
- E104. [integration] cmd's command line with launch command `echo one & echo [%SBXT_VALUE%]` run by `cmd.exe`, `SBXT_VALUE=two` and `SBX_COMMAND` set in its environment, `if defined SBX_COMMAND (echo still defined) else (echo not defined)` and `exit` on stdin → `one`, `[two]`, then `not defined`.
- E78. [integration] The `claude` function from the decoded powershell / pwsh script, a fake `claude.bat` on `PATH`: `SBX_CLAUDE_SETTINGS` set → `--settings`, the path, the user's arguments; unset → the user's arguments only. `SBX_CLAUDE_LAUNCHER` set to a fake launcher → the launcher gets the fake's full path first, then the same arguments. Skip pwsh when not installed.
- E34. Lookup (fake filesystem): `pwsh` in Program Files or on `PATH`; only the Store install (app execution alias, or a path under `WindowsApps`) → not found, flagged as the Store install; not installed → not found.
- E72. Platform: each release's minimum build.UBR passes, one UBR below fails, a build not in the table fails, Windows Server fails, MXC reporting no ProcessContainer fails — each naming the requirement.

### Sandbox name

- E73. Folder name when unique; full path when another folder has the same name (case ignored); config file name appended when several sandboxes share the folder — after the folder name or, when the name is shared too, the path; a single sandbox → folder name.

### Bundle

- E79. Data folder: `%LOCALAPPDATA%\sbx-data` when `SBX_DATA` is unset or empty; a full `SBX_DATA` → that folder; a relative one → `SbxException` naming the value. CLI: a relative `SBX_DATA` → `error: SBX_DATA must be a full path: <value>`, exit code 1.
- E35. Install folder = the folder of `sbx.exe`; Git bundle paths and `shims` under it; provenance file read (release tag, PortableGit checksum, runtime commit, patch).
- E36. [integration] Install runs `post-install.bat` once and writes the install marker; a second install doesn't rerun it.

### ListingDenies

- E37. One deep grant → every sibling at every ancestor level denied; ancestors and the grant not.
- E38. Two grants sharing ancestors → neither ancestor chain denied; no duplicates.
- E39. A junction among the siblings → skipped. Folders inside the read-only default trees and `C:\ProgramData` → skipped.
- E39b. A grant nested in another (`app\.sbx` in `app`) → no subfolder of the outer grant denied.

### ContainerSpecBuilder

- E40. Grants: mounts per mode; profile `rw`; `.sbx\` `ro` even inside a `rw` project mount; default trees `ro`; install folder `ro`; a `@profile/` folder mount granted with its mode; a hardlinked file mount not granted on its own.
- E41. Network: `none` / proxy at the given port / `all`; working directory = project folder; command line = `sbx.exe _container-init -- <shell command line>`.
- E42. `IsReadable`: under a grant → true; under a deny or outside every grant → false.

### SessionEnvironment

- E43. Starts from the logon block (fake): a variable only in the process environment is absent.
- E44. Profile variables point at the profile in the standard layout.
- E45. `PATH`: the bundle's `git\cmd` first for every shell, ahead of a host Git entry — for git-bash second, after the install folder's `shims`; unreadable entries dropped; the shell's folders appended; `PSModulePath` = the system module folders only.
- E46. Proxy variables only for `claude-api-only`; Claude Code variables always; `CHERE_INVOKING=1` only for git-bash.
- E74. `SBX_SANDBOX` = the given sandbox name, every shell. cmd: `PROMPT` = tag + logon `PROMPT`, or + `$P$G` when unset; a `$` in the name doubled. git-bash: `PROMPT_COMMAND` set, referencing `SBX_SANDBOX`, not the name itself. powershell, pwsh: no prompt variable. The config's `environment` overrides each.
- E47. `environment`: string as is; `file` content trimmed; `env` from the session host's environment; missing file, unset variable or empty value → `StartRefused` naming the variable and its source.
- E114. Alias strings in `environment` → full paths: `@profile` → the profile root; `@session/claude` → `<profile>\s\<session id>\claude`. Config's `CLAUDE_CONFIG_DIR` = `@session/claude` → overrides sbx's. Nothing created on disk.
- E48. `ResolvedEnvironment.ToString()` and every log line name variables only — a known secret value never appears in captured log output.
- E81. A profiler-loaded hook workaround on → `COR_ENABLE_PROFILING=1`, `COR_PROFILER` = the DLL's CLSID, `COR_PROFILER_PATH_64` / `_32` = the install folder's `workaround-hooks\x64` / `workaround-hooks\x86\workaround-hooks.dll`. Any hook workaround on → `SBX_WORKAROUND_HOOKS` = the ones on, in the listed order (`wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`, `claude-voice`, `wait-named-pipe,find-named-pipe,vs-common-registry,vs-unicode-output,claude-voice`). `wait-named-pipe` on → also `CORECLR_ENABLE_PROFILING=1`, `CORECLR_PROFILER` = the same CLSID, `CORECLR_PROFILER_PATH_64` / `_32` = the same DLLs; `find-named-pipe`, `vs-common-registry`, `vs-unicode-output` without it → no `CORECLR_*`. `claude-voice` alone → `SBX_WORKAROUND_HOOKS=claude-voice`, `SBX_CLAUDE_LAUNCHER` = the install folder's `workaround-hooks\x64\with-hooks.exe`, no `COR_*`, no `CORECLR_*`. `claude-voice` off → `SBX_CLAUDE_LAUNCHER` removed (a logon value too). None on → none of them set by sbx (a logon value of the others passes through).
- E82. Config's `environment` (case ignored) sets `COR_ENABLE_PROFILING` or any `COR_PROFILER*` with a profiler-loaded hook workaround on, `CORECLR_ENABLE_PROFILING` or any `CORECLR_PROFILER*` with `wait-named-pipe` on, `SBX_WORKAROUND_HOOKS` with any hook workaround on, or `SBX_CLAUDE_LAUNCHER` with `claude-voice` on → `StartRefused` naming the variable. Otherwise allowed (`COR_PROFILER` with only `claude-voice` on included; `CORECLR_PROFILER` with only `find-named-pipe` on included).
- E84. Workaround `intel-z7` on → `__INTEL_POST_FFLAGS` = `__INTEL_POST_CFLAGS` = `/Z7`, `ForceImportAfterCppTargets` = the install folder's `msbuild\sbx-intel-z7.targets`; the config's `environment` sets a flag variable → that value + ` /Z7`; it sets `ForceImportAfterCppTargets` (case ignored) → `StartRefused` naming it; it doesn't load the hook DLL (no `COR_*`). Off → none of them set by sbx; `ForceImportAfterCppTargets` in the config allowed.
- E85. workaround-hooks DLL, container pipe pattern (native test): `\\.\pipe\abc`, session 1, SID `S-1-15-2-1` → `\\.\pipe\Sessions?1?AppContainerNamedObjects?S-1-15-2-1?abc`, name `abc`; `\\?\pipe\abc` → same under `\\?\pipe\`; prefix case kept as given; a name with `*`, `?`, `<`, `>`, `"` or `\` (`LOCAL\abc`), an empty name, a non-pipe path, null → no pattern.
- E106. [integration] `with-hooks.exe` (built launcher, host): a test program on `PATH` given by bare name → found with `.exe` appended, gets the arguments intact (a space, a quote, a trailing backslash, an empty one), the launcher exits with its exit code (7); full path → same; full path without `.exe` → found with it appended; missing → `with-hooks: <name>: not found` on stderr, exit code 127; a `.cmd` → run as-is, its output and exit code passed through. Skip when the launcher isn't built.
- E107. workaround-hooks DLL, thread ID as handle (native test): handle value = thread ID → yes; another value, `GetCurrentThread()` (-2), null → no.
- E108. workaround-hooks launcher, argument quoting (native test): `abc` → `abc`; empty → `""`; `a b` → `"a b"`; `a"b` → `"a\"b"`; `a b\` → `"a b\\"`; `a\\"b` → `"a\\\\\"b"`; each quoted form parses back to the original with `CommandLineToArgvW`.
- E109. workaround-hooks DLL, hooks per runtime (native test): .NET Framework → every hook installable (`wait-named-pipe`, `find-named-pipe`, `vs-common-registry`, `vs-unicode-output`); modern .NET → `wait-named-pipe` only, case ignored; an unknown name → not in modern .NET.
- E86. workaround-hooks DLL, key at or below `VSCommon` (native test): `Software\Microsoft\VSCommon`, `…\VSCommon\` (trailing `\`), `…\VSCommon\ConnectedUser`, case ignored → yes; `Software\Microsoft\VSCommonX`, `Software\Microsoft`, null → no.

### ContainerLauncher

- E49. Request built from a container spec: read-only, read-write and denied paths, `EnumeratePaths`, UI enabled, network per mode with the proxied ingress settings, `InheritDefaultEnvironment` false, the given environment, no timeout.
- E50. Tier other than `BaseContainer` → refused. Unsupported platform → `NotSupportedHost` naming the requirement.
- E51. [mxc] Spawn `cmd /c exit 7` with pipes → exit code 7, output captured.
- E52. [mxc] `Kill` → the container's processes gone.

### SessionRunner

- E53. Inherit mode (fake launcher): spawned with inherited stdio; returns the exit code.
- E54. VT relay (fake launcher, fake console): console input reaches the container's stdin as VT bytes; container output reaches the console; a resize sends `ESC ] 777 ; rows ; cols BEL`; console modes restored on normal exit and when the relay throws.
- E55. Stop signalled → `Kill` called, console restored, returns.
- E56. Non-console stdin → bytes passed to the container; EOF closes its stdin.
- E57. Console input event encoding: the cases ported from the Python suite.

### Engine

- E58. `PrepareStart` refusals, each one line, nothing launched: no config (names `sbx init` and `--config`, nothing created); invalid config; mount source missing; shell not found or unreadable in the sandbox; `environment` source missing; platform unsupported.
- E59. First start creates entry and profile before the checks; a refusal after that keeps them.
- E60. `PrepareStart` with a live session → `AnotherSessionRunning`.
- E61. `RunSession`: proxy started only for `claude-api-only` and disposed after; session registered and its record removed after; last start touched.
- E76. `RunSession`: `SBX_SANDBOX` = the sandbox name over the history; the Claude settings file written before the container spawns, `SBX_CLAUDE_SETTINGS` = its path; when the write is skipped → `SBX_CLAUDE_SETTINGS` absent, cmd's command line without the macro, a warning in the session log, the session runs. The profile's Claude `settings.json` never written.
- E100. Session environment: a launch command given → `SBX_COMMAND` = it, also when the logon environment or the config's `environment` sets another value; none given → `SBX_COMMAND` absent, also when either sets it.
- E105. Launch command through the engine: user settings `command` non-empty → plan's command from `Settings`; settings empty or missing → the config's, from `Config`; neither → none; invalid `settings.json` → `StartRefused` starting `settings file <path>:`. `RunSession` with console input → container's `SBX_COMMAND` = the command; non-console input → absent. The session log names the source, never the command's text. `OpenSettings` / `SaveSettings` round-trip `settings.json` in the data folder.
- E115. `RunSession` and the session folder: exists with its `@session/` links when the fake launcher spawns, after the session's record; gone after the shell exits; gone after the stop token fires; a leftover folder of a dead session → pruned; another live session's folder → kept. Config's `CLAUDE_CONFIG_DIR` = `@session/claude` with a hardlinked `@session/claude/settings.json` → the Claude settings file wraps that file's `statusLine`.
- E62. `Stop` with no sessions → no-op result; `Remove` on a running sandbox → stops first.
- E63. `RemoveOrphan` deletes only that profile folder; `RemoveAll` covers sandboxes and orphans; `Uninstall` removes the data folder and reports the install folder.
- E64. `List`: sandbox rows with states and orphan rows as the orphan variant; `Status`: sessions with host PID, container PID, proxy port; profile size.
- E65. `Install`: warns about missing shells; unsupported host → `NotSupportedHost`.

### Interop

- E66. [integration] Junction create, inspect, remove (target intact); hardlink create and file identity; named event set and wait; process start time.

## `Sbx.Tests`

### CLI

- C1. Each command maps to its engine call and exits 0 on success; `start` exits with the shell's exit code.
- C2. `SbxException` → `error: <message>` on one line, exit 1; any other exception → one line naming the log file, exit 1, no stack trace on stderr.
- C3. Another session running → prints `sandbox already running. starting another session..`, waits 1 s (fake clock), then runs the session.
- C4. Addressing: no path → current folder; `--config` overrides the file while `.` stays the folder; a file passed as the path → one-line error naming `--config`.
- C5. `list` output: config shown only when not the default; orphans listed. `status` shows per session the `sbx start` PID, container PID, proxy port. `rm` prints the profile size and the logins notice.
- C6. Bare `sbx`: stdin or stdout not a terminal → help, exit 0; both terminals → TUI. `_container-init` hidden from help.

### ContainerInit

- C7. [integration] Creates the folder `GetTempPath` returns when missing, then runs the command line; exit code passed through.
- C8. [integration] Own failure (command can't start) → exit 125, one line on stderr.
- C9. Dispatch happens before any engine code loads — `Sbx.Engine` not loaded after `_container-init` runs in-process.
