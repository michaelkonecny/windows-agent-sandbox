# Tests — Windows Agent Sandbox

Organized by module. Tags: `[elevation]` = needs admin, `[integration]` = needs
Windows APIs (not pure logic), `[system]` = black-box test of the installed tool
(see system).

## system

Goal: prove the isolation guarantees in spec.md hold for what a user actually gets from `sbx install` → `sbx register` → `sbx start` — no mocks, no hand-made grants.

Why: integration tests above check modules in isolation or via shortcuts (`run_elevated` mocked in `register`, `setup_test_env` granting the sandbox accounts read on the Python dir and repo). Nothing checks the assembled system against the spec's claims.

Harness:
- Location: `tests/system/`, marker `system`.
- Probe — a shell command run inside a sandbox that prints one line `PROBE <id> OK` or `PROBE <id> DENIED`. Tests assert on probe lines only, never on free-form shell output.
- Session — one `sbx start` subprocess with a probe script piped to stdin, ending with `exit` (needs test 73).
- Probe tools: shell built-ins plus `curl.exe` (ships in `System32`) — nothing that needs the host's Python inside the sandbox.
- Network probes reach `host:443` without TLS — CONNECT through the proxy (or connect directly), then plain HTTP; the server's HTTP 400 proves the connection. Windows-native TLS gets its own tests (136–138).
- Shells: isolation tests parametrized over `git-bash`, `cmd`, `powershell`, `pwsh`; skip a shell not installed, with its name in the message.
- Fixture projects: `sbxsys-a`, `sbxsys-b` under a temp dir, each with `secret.txt` holding a unique token. Host secret: `~\sbxsys-host-secret.txt`, not mounted anywhere.

Rules:
- Skip the whole suite unless `SBX_SYSTEM_TESTS=1` — the value is the acknowledgement; typing it means the runner has read what the suite does. Env var not declared → skip with a message listing the changes below.
- List the changes in the skip message, a session-start banner, and `tests/system/README.md`: creates/deletes `sbx-<name>` sandbox accounts and the `sbx-users` group, adds/removes firewall rules, creates bind links, edits ACLs on fixture dirs, uninstalls sbx at session end. Say it's meant for a disposable VM.
- Wipe leftover sbx state at session start (`sbx uninstall`, delete `%LOCALAPPDATA%\sbx`) — clean baseline instead of refusing.
- Run fully unattended — no UAC prompt may appear. Mechanism: VM provisioned once with `ConsentPromptBehaviorAdmin=0` (elevate without prompting). `sbx`'s own `runas` elevation then succeeds silently; the admin's split token (admin runs unprivileged until elevated) stays, so `start` still runs unprivileged.
- Provide `tests/system/setup_vm.py` — run once, elevated; sets `ConsentPromptBehaviorAdmin=0`, leaves `EnableLUA=1`. Never change UAC settings from the suite itself.
- Check preconditions at session start and fail fast naming the fix: `EnableLUA=1`, `ConsentPromptBehaviorAdmin=0`, current user in `Administrators`.
- Run the suite unprivileged, so `start` is proven to work without admin. If launched elevated, relaunch pytest unprivileged through `explorer.exe` (it runs as the logged-on user at Medium integrity, so its children are unelevated but can still elevate), wait for it, relay its output, exit with its exit code. Rely on `explorer.exe` only; no third-party de-elevation tools — a LIMITED scheduled task, the earlier route, could sit in `Queued` and never run.
- Assert inside the suite (after any relaunch) that the process is not elevated — guards against a relaunch that silently stayed elevated.
- Drive every step through the `sbx` CLI as a subprocess; never import `sbx`, mock, or call `setup_test_env`.
- Prefix every sandbox name with `sbxsys-` — makes leftovers identifiable.
- Uninstall in a session-scoped finalizer, even after failures; delete fixture projects and the host secret.
- Time-limit every session to 60 s; on timeout, `sbx stop` and fail.
- Strip VT escape sequences from session output before parsing probe lines — once the shell runs in a ConPTY, escapes can sit at the start of a line.
- Verify owner, elevation and process tree from the host side (`sbx status` PIDs + Win32 queries), not from inside the sandbox — `whoami` is unusable under `DISABLE_MAX_PRIVILEGE` (see notes.md).

### Lifecycle

74. [system] `sbx install` from an unprivileged shell → exit 0; the `sbx-users` group exists, firewall rules scoped to it exist; no sandbox account exists yet.
75. [system] Second `sbx install` → exit 0; same account, no duplicate firewall rules.
76. [system] `sbx init` + `sbx register` → account `sbx-sbxsys-a` exists, is in `sbx-users`, is hidden from sign-in, its password never expires, it has a profile; `<its profile>\sbxsys-a\repo` lists the project's files; `sbx list` shows `sbxsys-a` as `registered`.
77. [system] `sbx start` (unprivileged) runs a probe session → shell process owned by `sbx-sbxsys-a`, token not elevated and without RestrictedSids, shell PID in a `sbx-job-sbxsys-a-<nonce>` Job Object.
78. [system] Shell starts a long-running background child, then `sbx stop` → every PID from `sbx status` and the child are gone within 5 s; `sbx list` shows `stopped`.
79. [system] `sbx unregister` → bind links gone, the account's ACE gone from the project dir, account, its profile and stored credentials gone, record gone, project files byte-identical to before register.
110. [system] `sbx start` on a fixture folder with no sandbox → one-line `error:` naming `sbx register`, exit 1, no record added, no account created.
80. [system] `sbx uninstall` (session end) → every `sbx-` sandbox account gone along with its profile, the `sbx-users` group gone, no firewall rules scoped to it, credentials gone, proxy not running, no `sbxsys-` bind links left.

### Start reconciliation

Each test registers the sandbox, stops it, changes one thing host-side, then runs a probe session with `sbx start`. Host-side changes that need admin (removing a bind link) run elevated from the test via ctypes — the suite's no-prompt UAC setup covers them.

111. [system] Mount added to the config after register → visible in the next session; mount removed → gone from the workspace, and its source no longer carries the sandbox account's ACE.
112. [system] Mount changed (same target, new source) → the target shows the new source; the old source's ACEs are gone.
113. [system] Project dir deleted and re-created with the same files (ACEs lost) → the next session reads and writes `repo` again; both ACEs back on the dir.
114. [system] Bind link removed host-side (`BfRemoveMapping`, stands in for a reboot) → the next session lists the project's files under `repo`.
115. [system] Nothing changed since the last start → start completes without launching the elevation helper (no `_elevate` child of `sbx start`).
116. [system] Mount source deleted → one-line `error:` naming the mount, exit 1, no session started.

### Sessions

117. [system] Attach — with a session open in one hosted console, `sbx start` in a second prints `sandbox already running. attaching to it..`, reaches `SBX>` no sooner than 1 s after the notice; both consoles run commands; `exit` in the first leaves the second working; `sbx status` lists two sessions, then one.
118. [system] Attach with mounts changed in the config → one-line warning that they apply once all sessions end; the second session sees the old mounts; after both exit, the next start applies them.
119. [system] Two sessions of `sbxsys-b` (`claude-api-only`) → both reach `api.anthropic.com` via the proxy; `sbx stop` → both shells and their children gone within 5 s, `sbx list` shows `stopped`.

### Filesystem isolation (per shell)

81. [system] Read own mount's `secret.txt` → OK; write `repo\probe.txt` → OK, and the file appears in the host project dir with the written content.
82. [system] Read `C:\Windows\win.ini` → OK — system paths readable.
83. [system] Read host secret by its real path → DENIED.
84. [system] With `sbxsys-a` and `sbxsys-b` both registered: from A, read and write under B's workspace (`<B's profile>\sbxsys-b\repo`) → DENIED; same via B's host backing path → DENIED; B's profile (HOME, TEMP) → DENIED.
85. [system] Write to `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\ProgramData`, `C:\Users\Public` → DENIED — spec says system paths are read-only.
86. [system] Single-file mount (`~\sbxsys-cfg.json` → `config/tool.json`) → readable in the sandbox; a sibling file next to the source in the host home → DENIED.
87. [system] Two sandboxes mounting the same source → both read and write it; unregistering one leaves the other's mount working.

### Network isolation (per shell)

88. [system] `none`: `HTTPS_PROXY` unset; direct HTTPS to `example.com` → fails.
89. [system] `none`: HTTPS to `example.com` explicitly via the proxy port (`curl -x`) → rejected.
90. [system] `claude-api-only`: `https://api.anthropic.com` via `HTTPS_PROXY` → any HTTP status (connection made); `https://example.com` → rejected.
91. [system] `claude-api-only`: `curl --noproxy "*" https://api.anthropic.com` → fails — firewall backstop blocks direct egress.
92. [system] `all`: `https://example.com` via `HTTPS_PROXY` → any HTTP status.
93. [system] `sbxsys-a` (`none`) and `sbxsys-b` (`claude-api-only`) running at once → A blocked from `api.anthropic.com`, B allowed.
94. [system] Kill the proxy while B (`claude-api-only`) runs → B's requests fail; no fallback to direct egress.
95. [system] Host process reaches `https://example.com` while sandboxes run and after uninstall — firewall rules hit only sandbox accounts.
96. [system] A sandbox that reaches the proxy's control port (loopback isn't firewalled) can't widen its own policy or stop the proxy — control commands need the secret from the host-only PID file.
136. [system] `claude-api-only`, System32 `curl.exe` with default (strict) revocation and no proxy flag → `https://api.anthropic.com` gives an HTTP status (TLS done, revocation passed); `https://example.com` → refused by the proxy.
137. [system] `claude-api-only`, PowerShell `Invoke-WebRequest` without `-Proxy` → `https://api.anthropic.com` gives an HTTP status; `https://example.com` → refused; with preset `none` → fails (Windows proxy direct, WFP blocks).
138. [system] `all`, Git with its default Schannel backend → `git ls-remote https://github.com/git/git HEAD` lists a hash.

### Interactive console

Goal: prove `sbx start` works the way a person uses it — typed into a real cmd window — including the terminal behaviour in spec (Terminal) and every isolation guarantee above.

Harness:
- Console session — the test hosts `cmd.exe` in a ConPTY it creates (as the unprivileged host user), writes keystrokes to its input, and reads its VT output. `sbx start` therefore sees a real console. ctypes only, no third-party packages.
- Typing — keystrokes are written as the bytes a VT terminal sends: characters, `\r` for Enter, `\x7f` Backspace, `ESC [ A` Up, `\t` Tab, `\x03` Ctrl+C.
- Screen text — output with VT sequences stripped; the raw stream is kept for assertions about escapes (test 104).
- Prompts — the host cmd's prompt is set to `HOST$G`, the sandbox's to `SBX$G` right after entry (the sandbox gets its account's environment, not the host's `PROMPT`), so the test can tell which shell is waiting.
- `expect(text)` waits for text on screen; every session and every wait is bounded (60 s per session, same rule as above).
- Same opt-in gate, relaunch, preconditions, fixtures and `sbxsys-` names as the rest of the system suite.

100. [system] Journey — in the hosted cmd type `python -m sbx init`, `register`, `start` for a fixture project → `SBX>` appears; a typed command runs and its output appears; `exit 3` → `HOST>` returns and `echo %errorlevel%` prints `3`; `unregister` → exit 0. No `Traceback` appears on screen at any point.
101. [system] Addressing — `sbx start` by sandbox name and by config path both reach `SBX>`; `sbx start` of an unknown name prints a one-line error (no `Traceback`) and `%errorlevel%` is non-zero.
102. [system] Line editing (per shell) — typed characters appear before Enter; `echo abx`, Backspace, `c`, Enter → prints `abc`; Up arrow recalls the previous command; Tab completes `C:\Win` to `C:\Windows`.
103. [system] Ctrl+C (per shell) — start `ping -t 127.0.0.1` (cmd) / `ping 127.0.0.1 -t` or `sleep 600` (others) in the sandbox, send Ctrl+C → the command stops, the sandbox prompt returns, and the next command runs; the session did not end.
104. [system] Colour — a sandbox command that emits a colour escape (PowerShell `Write-Host -ForegroundColor Red x`; cmd/git-bash `printf`/`echo` of `ESC[31m`) → the raw stream shows the escape reaching the host terminal intact.
105. [system] Resize — resize the hosting ConPTY to a new width → a width query in the sandbox (`mode con` in cmd, `tput cols` in git-bash, `$Host.UI.RawUI.WindowSize.Width` in PowerShell) reports it.
106. [system] Console modes restored — after the sandbox exits, the host cmd's line editing still works (typed text echoes, Backspace edits) — the host console was not left in VT input mode.
107. [system] Isolation through the console (per shell) — re-run every probe scenario of tests 81–96 and 98 by typing the probe lines into the sandbox shell at `SBX>` instead of piping them; verdicts must match the piped runs. Scenarios needing two live sandboxes (84, 93) use two hosted consoles; host-side steps (killing the proxy in 94, ACL and file checks) stay host-side.

### Process isolation (per shell)

98. [system] Host-side env var set on the `sbx start` process → not visible in the shell; writing into `%TEMP%` and `%USERPROFILE%` → OK (they're the sandbox account's, not the host's), and they differ between two sandboxes.
99. [system] While a sandbox runs, the process and token DACLs of the runner and of its pseudo-console host (every runner child outside the sandbox's job) name only SYSTEM, the host user, and `OWNER RIGHTS` with no access — read host-side.
139. [system] With `sbxsys-a` and `sbxsys-b` running: from A, `taskkill` on B's shell PID → refused, B's shell still running; from A's git-bash, `kill -TERM` on B's bash → `Permission denied`, B's bash still running.
140. [system] From a sandbox shell, open its own runner (same account) for read/write of memory or its DACL → denied (`OWNER RIGHTS` removes the owner's implicit rights).
141. [system] Leftover account at register — an `sbx-<name>` account with sbx's comment and no record → register deletes it with its profile and succeeds; an `sbx-<name>` account without the comment → register refuses, naming the account, and leaves it untouched.

## config

1. `scaffold_config` creates `.sandbox/config.json` with valid default content (parseable by `load_config`).
2. `scaffold_config` creates the `.sandbox/` directory if it doesn't exist.
3. `scaffold_config` on a directory that already has `.sandbox/config.json` — raises `ConfigError`.
4. Parse a valid config with mounts, shell, and network — returns frozen dataclass with all fields resolved.
5. `.` in mount source resolves to the config file's parent directory.
6. `~` in mount source resolves to the current user's home directory.
7. Omitted `shell` defaults to `git_bash`; omitted `network` defaults to `none`.
8. Duplicate mount targets in the same config — rejected with a message naming the duplicate.
9. Mount source path that doesn't exist on disk — rejected with a message naming the path.
10. Invalid JSON — rejected with a clear parse error (not a Python traceback).
11. Unknown keys are ignored (forward compatibility).

## store

12. Add a record and retrieve it by project path.
13. Retrieve a record by name.
14. Add a record with a name that already exists — rejected.
15. List returns all records, empty store returns empty list.
16. Update individual fields on an existing record.
17. Remove a record — subsequent get returns None.
18. Two concurrent writers — file lock prevents corruption (one wins, other retries or errors).
135. A record stored with state `created` (written before the register rename) loads as `registered`.

## identity

19, 20. Retired with synthetic SIDs (per-sandbox accounts replace them).
21. Credential DPAPI round-trip — encrypt then decrypt returns the original password; credentials of two sandboxes are stored and read independently.
22. [elevation, integration] Create a sandbox account `sbx-<name>` — exists, member of `sbx-users`, password never expires and can't be changed by the account, hidden from sign-in, comment marks it as an sbx sandbox account, profile created.
23. [elevation, integration] Delete a sandbox account — account, profile and stored credentials gone; deleting a missing account is a no-op.
125. `is_installed` — false without the `sbx-users` group; true with it.
142. Sandbox-name rules — 16 characters accepted, 17 refused; each of `" / \ [ ] : ; | = , + * ? < > @` and space refused; leading or trailing `.` refused; letters, digits, `-`, `_`, inner `.` accepted. Each refusal names the rule.

## mounts

24. [elevation, integration] Create bind links for a sandbox — target paths exist and resolve to source content.
25. [elevation, integration] Set ACLs on backing paths — the sandbox account has read+write access; no other sandbox account has an ACE.
26. [elevation, integration] Destroy removes bind links — target paths no longer exist.
27. [elevation, integration] Destroy cleans up ACLs — the sandbox account's ACE is removed from backing paths; another sandbox's ACE on the same source stays.
28. [elevation, integration] Leftover bind link from a previous crash — create detects and cleans it up before proceeding.
121. `inspect` diff — config vs stored metadata yields `add` for a new target, `remove` for a dropped one, remove + add for a changed source; identical → `empty()`.
122. [integration] `inspect` flags `regrant` for a source missing the sandbox account's ACE and nothing for a source carrying it. Runs unprivileged.
123. [elevation, integration] `inspect` flags `relink` for a removed bind link and nothing for a live one. Runs unprivileged after the elevated setup.
124. [elevation, integration] `repair` applies every list of a `MountRepair` and rewrites the metadata — a following `inspect` is `empty()`.

## tokens

29. [integration] The sandbox token has no `RestrictedSids` and is the runner's own account.
30, 31. Retired with restricted tokens — file isolation between accounts is tests 84 and 139.
32. [integration] `DISABLE_MAX_PRIVILEGE` is set — token has no dangerous privileges.

## elevation

33. [integration] Elevated subprocess executes a trivial operation and returns the result to the caller.
34. [integration] Error in the elevated subprocess propagates as `ElevationError` to the caller.

## process

35. [integration] Runner launches as the sandbox's account via `CreateProcessWithLogonW`.
36. [integration] Runner creates a named Job Object (`sbx-job-<name>-<nonce>`) — Job Object exists and is accessible by the host user.
126. [integration] Two sessions of one sandbox → two Job Objects and two pipe pairs, no name clash; closing one session leaves the other's shell running.
37. [integration] Shell launched under the sandbox token inherits Job Object membership.
38. [integration] Child process spawned from the shell also inherits Job Object membership.
39. [integration] ConPTY relays stdin/stdout between the engine CLI and the sandboxed shell — a command typed on the CLI side produces output on the CLI side.
40. [integration] Stop terminates the Job Object — shell and all children exit.
41. [integration] Shell spawned with `HTTPS_PROXY` env var when network preset is `claude_api_only` or `all`.
42. [integration] Shell spawned without `HTTPS_PROXY` env var when network preset is `none`.
146. [integration] Runner sets the sandbox account's Windows proxy before the shell starts — `claude_api_only` / `all` → WinINet reports `127.0.0.1:<proxy port>` for that account; `none` → direct. The host user's own proxy setting is unchanged.
69. [integration] Git-bash (Cygwin/MSYS2, the default shell) starts under the sandbox token — send a command via pipe, receive output back. Skips if git-bash is not installed.
70. [integration] `start_sandbox` works with the default credentials path — verifies the flow a real user hits via `sbx install` → `sbx start` (all other tests pass an explicit temp path, sidestepping this).
71. [integration] Git-bash via `ShellKind.git_bash` through `start_sandbox` with default shell resolution — the process is assigned to the Job Object before it starts executing (created suspended, assigned, then resumed). Skips if git-bash is not installed.
72. [integration] End-to-end CLI: subprocess calls to `sbx install` → `sbx init` → `sbx register` → `sbx start` (send command, read output) → `sbx stop` → `sbx unregister`. Exercises the same flow a user hits manually.

## proxy

43. Proxy accepts a CONNECT request for an allowed domain and tunnels the connection.
44. Proxy rejects a CONNECT request for a domain not in the allowlist — returns 403.
45. Default policy (no registered sandboxes) denies all connections.
46. Proxy extracts SNI from TLS ClientHello and matches against the domain allowlist.
47. [integration] Proxy looks up source PID via `GetExtendedTcpTable` and resolves to a sandbox via `IsProcessInJob`.
48. Two sandboxes with different policies — each gets its own filtering applied correctly.
49. Proxy self-terminates after 60s with no registered sandboxes.
50. Engine registers a sandbox with the proxy over the control socket — proxy starts applying that sandbox's policy.
51. Engine deregisters a sandbox — proxy stops tracking it.
97. Control command without the proxy's secret — rejected, policy table unchanged.
144. Plain-HTTP `GET` in absolute form (`GET http://host/path`) — forwarded for a host the sandbox's policy allows, response relayed; refused with 403 for one it doesn't; `none` refuses all.
145. `claude-api-only` — plain-HTTP `GET` to `c.pki.goog`, `ocsp.digicert.com`, `x1.c.lencr.org` forwarded; `CONNECT` to those hosts refused; plain-HTTP `GET` to `example.com` refused.
148. Caller in no registered Job Object (as `lsass` is for revocation) — plain-HTTP `GET` to a CA host forwarded; plain-HTTP `GET` elsewhere and any `CONNECT` refused. A `none` session's process (registered, policy none) — CA `GET` refused.
149. `run_session` registers the session with the proxy for every preset, `none` included (policy none).

## network

52. [elevation, integration] Install WFP rules scoped to the `sbx-users` group — egress blocked for a member account, host unaffected.
53. [elevation, integration] WFP rules allow loopback traffic to the proxy port.
54. [elevation, integration] Uninstall removes WFP rules — egress no longer blocked.
55. `ensure_proxy_running` starts proxy when not running, no-ops when already running.
56. `ensure_proxy_running` detects stale PID file (proxy crashed) and starts fresh.

## engine

57. [elevation, integration] Full lifecycle: install → init → register → start → stop → unregister → uninstall — each step transitions state correctly.
58. Init scaffolds config in target directory, register reads it back successfully.
109. `register` addressing — `sbx register <folder>` reads `<folder>\.sandbox\config.json`, and no argument means the current folder; `--config <file>` overrides the file while `.` in mounts still means the folder; a file passed as the folder → one-line `error:` naming `--config`, exit 1.
59. Register with a missing config file — fails before touching system state.
60. Register with a duplicate sandbox name — rejected.
61. Start when configured shell is missing — refused with a message naming the shell.
127. Start with no record for the folder → `SandboxError` naming `sbx register`; nothing elevated, nothing launched.
128. Start before install → `SandboxError` naming `sbx install`; nothing elevated, nothing launched.
129. Start with `inspect` empty → `run_elevated` not called; with drift → called exactly once, with `repair_mounts`.
130. `prepare_start` on a running sandbox → `attaching` true, `inspect`/`repair` not called, nothing launched; `run_session` then → record holds two sessions.
131. `prepare_start` on a running sandbox whose config mounts differ → `mounts_differ` true, a warning logged, mounts untouched.
132. `session_ended` for one of two sessions → state stays `running`, that session removed and deregistered; for the last → `stopped`.
133. Record says `running` but its runner PIDs are dead → start prunes them, treats the sandbox as not running and reconciles.
62. Unregister a running sandbox — stops it first, then unregisters.
143. Register fails after the account was created (mount setup raises) → account deleted again with its profile and credentials; no record stored.
147. Register with a name differing only in case from an existing sandbox → refused as a collision; with a folder name breaking a sandbox-name rule and no `--name` → refused, the message naming the rule and `--name`.
63. List returns all sandboxes with correct states.
64. Status on a running sandbox includes live PIDs per session.
65. [integration] Install reports warnings for shells not found on the system (non-fatal).
68. [integration] `Engine.run_session` returns a handle that provides an interactive shell — send a command via pipe, receive output back.

## cli

66. Each subcommand (`install`, `init`, `register`, `start`, `stop`, `unregister`, `uninstall`, `list`, `status`) maps to the correct engine method and returns exit code 0 on success.
67. Engine error → non-zero exit code and human-readable message on stderr.
134. `sbx start` with `attaching` true prints `sandbox already running. attaching to it..` to stderr, sleeps 1 s (sleep mocked, called with 1), then calls `run_session`.
108. [integration] Runner fails before the shell runs (shell executable can't be launched) → the runner exits with its dedicated failure code, not a shell's; `sbx start` prints one line `error: ...` naming the runner log, exit code 1, no traceback.
73. [integration] `sbx start` with piped (non-console) stdin — relays stdin to the shell, returns when the shell exits (after `exit` or stdin EOF), exit code = shell's exit code. Prerequisite for system tests.

