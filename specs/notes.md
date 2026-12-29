# Implementation Notes — Windows Agent Sandbox

Deviations from `plan.md` and follow-ups noticed during implementation.

# C# / MXC rewrite (`plan.md`, December 2026)

Sections below this one are from the earlier Python implementation; kept for history.

## Deviations from the architecture contract

- `SessionRegistry.Register(sandboxId, proxyPort)`, then `SessionHandle.SetContainerPid` — the container PID isn't known until MXC spawns, after the session must already be registered (the proxy port is in the record).
- `IEngine.Install()` returns warnings (missing shells, e.g. Store-only pwsh) for the CLI to print.
- `StartPlan.ShellExecutable` is internal — the CLI doesn't need it; the engine's tests do.
- Container init (`sbx _container-init`) has its own `LibraryImport` of `GetCommandLineW` rather than the engine's Interop — .NET rebuilds `Environment.CommandLine` from argv, which loses the shell command line's exact quoting; init must stay small and load nothing else.
- Platform check: build.UBR from MXC's os-version table *and* MXC reporting ProcessContainer (spec Platform requirements, researched 2026-12-07).
- Git bundle: PortableGit 2.56.1 uses the `ucrt64` layout (not `mingw64`); shell folders and PATH follow it.
- Bundle install: `post-install.bat` always ends with errorlevel 1 ("The batch file cannot be found" — it deletes itself), so success = the file is gone. It runs with PATH limited to the bundle's folders — otherwise `copy-dlls` finds the host's Git and targets `C:\Program Files\Git`. `IsInstalled` also requires the file gone.
- `<project>\.sbx` is granted read-only only when it exists — MXC refuses grants of missing paths (0x80070003).
- System test probes speak TLS (`curl -k`), not plain HTTP — the proxy requires a ClientHello whose SNI names the CONNECT host, so plain HTTP to :443 is refused. tests.md Harness updated.
- S48 split: Windows PowerShell 5.1's `Invoke-WebRequest` reads WinINet's per-user proxy, not MXC's per-container WinHTTP proxy nor `HTTPS_PROXY`, so it goes direct and is blocked. Spec now says WinHTTP (not "WinHTTP/WinINet") and lists it as a known limitation; S48 expects pwsh to work bare and Windows PowerShell to need `-Proxy`. Needs your review.

## TUI deviations (specs/tui/spec.md, still marked draft)

- Logo only on Welcome and the main screen — the other mockups show a title line instead of `SBX`.
- Dialogs are boxes drawn inside the window (the screen below disabled), not Terminal.Gui modal runs — keeps tests headless and the hand-over simple.
- Main screen: long names elide from the left (`…\one\app`); elsewhere long paths wrap. With `+ New sandbox` selected the hint reads `Enter new sandbox` (spec silent).
- Sandbox settings before a first start: state `never started`, profile `not created yet` (spec silent).
- Wording the spec doesn't give: add-mount reasons (`! Source not found: …`, `! Target must start with @profile/`, `! Target must not contain ..`, `! Already mounted: …`, `! Target already used: …`), add-variable reasons (`! Name is empty`, `! Name must not contain =`, `! Already in the list: …`), the `file` kind hint (`file to read at each start`).
- `TextView` is obsolete in Terminal.Gui 2.6; the log view is a plain view scrolled with ↑/↓/PgUp/PgDn.

## Follow-ups (C# rewrite)

- TUI scroll markers (`▲ more` / `▼ more`): now in the TUI spec (General, Scrolling) and tui tests T40; not implemented yet.

- git-bash prompt shows `MSYS` (MSYSTEM unset); set `MSYSTEM=UCRT64` in the shell variables?
- ptybridge: EOF on piped stdin doesn't end bash — piped scripts must end with `exit`.
- `Microsoft.Mxc.Sdk` upgraded 1.1.0 → 1.2.0 (released 2026-12-04); full system suite on 1.2.0: 143 passed, 0 failed, 42 skipped (pwsh, IPv6), 12 min 58 s. Its merged stdout/stderr pipe (`SpawnStdio.MergedPipes`) could replace the two pumps in the git-bash console relay; not used — ptybridge already merges bash's output, and piped `sbx start` must keep stderr separate.
- .NET 10 `Directory.Delete(recursive)` fails on junctions in-process; sbx and the tests use their own link-safe deletes.
- Container init costs ~140 ms per start (median 292 ms vs 151 ms for bare cmd).
- `HOMEDRIVE` / `HOMEPATH` are left as the host's (spec names neither).
- A git-bash session once exited `0xC0000142` with no output, twice in one system-test run; not reproduced since. System-test results now carry the session log.

# Python implementation (before the rewrite)

## Deviations

- ConPTY (restored) — was briefly replaced with pipe-redirected I/O after it produced zero
  output and was dropped for anonymous pipes (runner↔shell) relayed over named
  pipes (engine↔runner). The recorded cause, "restricted tokens / ctypes
  marshalling", was wrong. Branch `worktree-conpty-spec` (commit `4417636`)
  found two bugs in our code, both confirmed by A/B test:
  1. `PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE` takes the HPCON by value; we passed
     a pointer. Every call succeeded and the child silently used the parent's
     console.
  2. A child that inherits std handles writes to them, not to its
     pseudo-console — so under redirected stdio (pytest, CI) output bypassed
     the ConPTY. Launch with `STARTF_USESTDHANDLES` and NULL std handles.
  That branch then drove the shell through ConPTY under a restricted token.
  Ported onto main, on top of main's token and DACL design. Two new
  constraints: the runner must create the pseudo-console before locking its
  default DACL (CreatePseudoConsole fails with access denied after), and it
  then locks conhost too; a console has no EOF, so piped stdin ending types
  `exit`. Finding conhost: the runner's children by parent PID, filtered to
  ones it can open and created after it — PIDs are reused, so a stale process
  whose dead parent had the runner's PID matched and made the lock fail
  intermittently. Children also inherit "ignore Ctrl+C"; the runner clears
  it before creating the shell, or Ctrl+C in the sandbox does nothing.

- Shell launched without `CREATE_NO_WINDOW` — restricted tokens cannot create a
  new console subsystem. The shell inherits the runner's hidden console instead.
  `SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX)` suppresses
  error dialogs in the runner.

- `whoami` unusable under `DISABLE_MAX_PRIVILEGE` — returns "Access is denied".
  Tests use `echo %username%` with explicit `USERNAME` env var instead.

- `RestrictedSids` includes `Everyone` — added alongside per-sandbox SID and
  `BUILTIN\Users` to prevent `STATUS_DLL_INIT_FAILED` during process
  initialization.

- WFP rules via PowerShell instead of ctypes WFP APIs — plan specified
  `FwpmEngineOpen0`, `FwpmFilterAdd0`, etc. First attempt used `netsh
  advfirewall firewall`, but netsh doesn't support per-user rule scoping.
  Switched to PowerShell `New-NetFirewallRule` with `-LocalUser` SDDL
  parameter for proper per-user scoping. Simpler than ctypes WFP bindings,
  same security effect.

- `GetExtendedTcpTable` byte order — the plan didn't mention this, but
  `dwLocalAddr` in `MIB_TCPROW_OWNER_PID` stores IP addresses in network byte
  order read as native (little-endian) DWORDs. Must use `struct.unpack("<I",
  ...)` not `"!I"`.

- Restricted SIDs no longer skipped for Cygwin/MSYS2 — earlier, git-bash
  ran with privilege stripping only, which gave it no filesystem isolation
  between sandboxes (found by system test 84 once mounts became readable).
  Root causes: `user32` init needs the logon SID (desktop DACL), and
  Cygwin's signal pipe DACL names only the account SID. Both SIDs are now
  in every shell's RestrictedSids; mounts grant the `sbx-users` group
  instead of the account (see spec, Mount setup).

- Token and shell DACLs no longer NULL — the earlier NULL token DACL and
  NULL default DACL let any process, including another sandbox's shell,
  open a sandbox's processes with full access. Replaced by explicit DACLs
  (see spec, Process launch mechanism). Integration tests 29-42 and 69-71
  still pass with them.

- Shell no longer inherits the runner's pipe ends — `create_pipe` made
  both ends inheritable, so the shell held its own stdin write end and
  never saw EOF. Needed for scriptable `sbx start` (test 73).

- Runner DACLs locked — Windows' defaults granted `sbx-user` full access to
  the runner process (unrestricted token) and read to its logon SID, both in
  every sandbox's RestrictedSids. The runner now locks its process, thread,
  token and default DACL to SYSTEM + host user (test 99).

- Phase 7 (start reconciliation, sessions) — `plan.md` is gitignored, so
  its Phase 7 section lives only in the local copy.
- `mounts.differs` — added for the attach warning (config vs metadata only,
  no ACE or link checks); now in the architecture's mounts contract.
- Missing mount source — the config error now names the mount target as
  well as the path (`mount 'data': source does not exist: ...`), so a
  start refused for it names the mount (test 116).
- `sbx status` — the flat `pids:` line is gone; each session prints
  `session <id>: [runner PID, job members...]`. The system helpers parse it.
- Store records written before sessions (`pids` / `job_handle`) load with no
  sessions; start prunes their stale `running` state.
- `setup_test_env` (integration-test shortcut) now also creates the
  `sbx-users` group — start's mount checks look it up, and after a system
  run's uninstall the group is gone.
- `process.stop_sandbox(name)` / `sandbox_pids(name)` became `stop_job(job)`
  / `session_pids(job)` — a sandbox no longer has one Job Object.

## Accepted limitations

- No Windows-native TLS in sandboxes (see spec, Known limitations) —
  Schannel's `AcquireCredentialsHandle` returns `SEC_E_NO_CREDENTIALS` for
  any token with RestrictedSids. Reproduced with System32 curl: adding every
  normal group SID (Authenticated Users, INTERACTIVE, LOCAL, RESTRICTED,
  SYSTEM, Administrators, ...) to RestrictedSids didn't help; only dropping
  RestrictedSids did, and neither privilege stripping nor the token DACLs
  mattered. System tests probe connectivity with CONNECT + plain HTTP instead
  of TLS.

### Schannel under restricted tokens (2026-10-02)

Question: is there one denied object we could grant to make Schannel work (option 1)?
- Process Monitor trace of System32 curl failing in a sandbox: lsass touched no file or registry key during curl's lifetime; curl's only `ACCESS DENIED`s were the Safer policy key and `WinSock2\Parameters`, neither TLS-related.
- In-process `AcquireCredentialsHandle` (Schannel, outbound) while impersonating a copy of an admin token: plain → `SEC_E_OK`; restricted with RestrictedSids = all 16 SIDs the token already has → `SEC_E_NO_CREDENTIALS`; same but `WRITE_RESTRICTED` → `SEC_E_NO_CREDENTIALS`.
- A RestrictedSids list holding every SID can't deny anything the normal check allows, so no grant can fix it. Inferred: LSA's Schannel refuses restricted tokens as such (not documented, not seen inside lsass).

- Which tools still work, in a sandbox with network `all` (Git 2.54.0, its curl 8.19.0, Python 3.14):
  - `git ls-remote https://github.com/git/git HEAD` → Schannel error, exit 128 — Git's system config sets `http.sslBackend = schannel`.
  - `git -c http.sslBackend=openssl ls-remote …` → exit 0 (Git ships `libcurl-openssl-4.dll`).
  - Git's `curl.exe` → same Schannel error; `curl -V` lists Schannel as its only TLS backend.
  - Python `urllib` HTTPS → status 200, OpenSSL 3.0.19.

Conclusion: neither grants nor write-restricted tokens make TLS work.

### No RestrictedSids on the real code path (user-per-sbx phase 1, 2026-10-02)

Throwaway branch: runner built the shell token with `DISABLE_MAX_PRIVILEGE` but no RestrictedSids (DACLs, Job Object, env block, proxy unchanged). Sandbox: cmd shell, network `claude-api-only`, still the shared `sbx-user`.

| tool | `api.anthropic.com`, restricted | `api.anthropic.com`, no RestrictedSids | `example.com`, both |
|---|---|---|---|
| System32 curl `--ssl-revoke-best-effort` | `SEC_E_NO_CREDENTIALS` | HTTP 404 (TLS done) | proxy 403 |
| `Invoke-WebRequest -Proxy $env:HTTPS_PROXY` | connection closed in TLS | HTTP 404 | proxy 403 |
| Git, default Schannel backend | `SEC_E_NO_CREDENTIALS` | 404 "repository not found" | proxy 403 |

Pass: dropping RestrictedSids alone makes Schannel work through the proxy; the allowlist still holds.

Side findings, independent of the account model:
- WinINet/WinHTTP clients (Windows PowerShell 5.1 `Invoke-WebRequest` without `-Proxy`, .NET Framework) ignore `HTTPS_PROXY`, go direct, and are blocked by WFP ("Unable to connect").
- Certificate revocation (CRL/OCSP) fetched by CryptoAPI ignores `HTTPS_PROXY` too; strict clients (System32 curl's default) fail with `CRYPT_E_REVOCATION_OFFLINE`.

### Isolation between two accounts (user-per-sbx phase 2, 2026-10-02)

`poc/user_per_sbx_proto.py`, elevated: accounts `sbx-p1`, `sbx-p2` (never-expiring passwords, hidden from sign-in, in a test group), folders with protected DACLs per account, probes via `CreateProcessWithLogonW` (full standard-user token, no privilege stripping). All checks pass:

| check | result |
|---|---|
| files | p1 reads its own folder; can't list or read p2's ("File Not Found" / "Access is denied"); reverse holds |
| processes | p2's `taskkill` on p1's process refused; process kept running |
| Cygwin signalling | p2's `kill -TERM` on p1's bash → `Permission denied`, bash survives. `kill -0` succeeds across accounts — it only tests existence, not permission |
| profiles | HOME/TEMP: `C:\Users\sbx-p1\…` vs `C:\Users\sbx-p2\…` |
| TLS | System32 curl → HTTP 404 for both (direct, no firewall rule) |
| firewall rule naming the group | `New-NetFirewallRule -LocalUser 'D:(A;;CC;;;<group SID>)'` accepted; blocks both accounts, host unaffected |
| first logon (profile creation) | 0.5–0.7 s; later logons 0.2 s |

Cleanup removed accounts, profiles, group, folders, rule.

### Windows proxy setting and certificate revocation (user-per-sbx phase 2b, 2026-10-02)

`poc/user_per_sbx_revocation_spike.py`, elevated: one throwaway account, group egress blocked by a firewall rule, a logging proxy on loopback (CONNECT + plain-HTTP forwarding).

- Writing `ProxyEnable`/`ProxyServer` under the account's `Internet Settings` key isn't enough — `Invoke-WebRequest` still went direct ("Unable to connect"). Setting it through the WinINet API (`InternetSetOption`, `INTERNET_OPTION_PER_CONNECTION_OPTION`, as the account — `poc/set_wininet_proxy.ps1`) works: `Invoke-WebRequest https://github.com` → 200 with no `-Proxy`.
- Certificate revocation follows that setting. With the account's revocation cache cleared (`certutil -urlcache * delete`), System32 curl with default (strict) revocation: github.com 200 after `GET http://ocsp.sectigo.com/…`; wikipedia.org 200 after `GET http://x1.c.lencr.org/`, `x2…`, `ye…`, `ye2.c.lencr.org/96.crl`; api.anthropic.com 404, no fetch (stapled or cached). Revocation requests are plain-HTTP GETs — the sbx proxy (CONNECT only today) would need plain-HTTP forwarding.
- www.microsoft.com failed with `server closed abruptly (missing close_notify)` and no revocation request — attributed to the spike's minimal proxy; inconclusive.
- Revocation endpoints of the `claude-api-only` domains' certificates (2026-10-02): api.anthropic.com — Google Trust Services (`c.pki.goog`, `i.pki.goog`); sentry.io — DigiCert (`ocsp.digicert.com`, `crl3/crl4.digicert.com`, `cacerts.digicert.com`); statsigapi.net — Let's Encrypt (`yr2.c.lencr.org`, `yr2.i.lencr.org`). Remaining routes need a token without RestrictedSids — one account per sandbox, or AppContainer.

## Spikes

### Bind links across reboot (poc3)

`poc/poc3_bindlink_reboot.py` — questions in spec, Assumptions to validate.

Before reboot (Windows 11 22621, 2026-09-25), PoC link `C:\sbx-poc3\virtual` and the real `test-oneapi/repo` mount:
- Live link → `os.stat(virtual)` has the backing dir's `st_ino`/`st_dev`; so does the unprivileged probe (LIMITED scheduled task).
- Host user, unprivileged, can list `C:\Users\sbx-user\<name>\<target>` — the check needs no elevation at the real layout.
- Marker file in the backing dir visible through the virtual path, elevated and unprivileged.

After reboot (same machine, 2026-09-25):
- Both links dead — PoC link and the real `test-oneapi/repo` mount. The virtual path is the empty placeholder dir; marker not visible.
- `st_ino` of the virtual path no longer matches the backing dir's — elevated, and under a filtered token (Administrators deny-only, `LUA_TOKEN`); a control read of `C:\Windows\System32\config` was denied, so the filter took.
- Placeholder dirs inherit `Users`/`Everyone` read from `C:\Users\sbx-user\<name>`, so an unprivileged host process can stat them — dead links are detectable without elevation.
- Not observed: a Medium-integrity process (the filtered token kept High integrity). Inferred to behave the same — the placeholder DACL grants `Users` read and no mandatory label blocks reads.
- A LIMITED scheduled task (the system suite's de-elevation route) stayed `Queued` after the reboot and never ran; the spike switched to token impersonation.

Conclusion: `BfSetupFilter` mappings (flags 0) don't survive a reboot. Liveness check: `(st_ino, st_dev)` of virtual path == backing path. Existing sandboxes on the dev VM (`test-oneapi`) are broken until start reconciliation ships — or `destroy` + `create`.

## Follow-ups

- Cygwin objects name the account SID — processes and shared memory a
  git-bash sandbox creates grant `sbx-user`, which every sandbox's token
  passes. One git-bash sandbox can signal another's processes. Filesystem
  isolation is unaffected.
- Shared account profile — HOME/TEMP of `sbx-user` is shared by all
  sandboxes.
- Other world-writable system dirs (e.g. subfolders of `C:\Users\Public`,
  `C:\Windows\Tasks`) stay writable; only the three locked roots are denied.
- Mount sources with an OWNER RIGHTS ACE (e.g. dirs from Python 3.13+
  `tempfile.mkdtemp`) — files the sandbox creates there are owned by
  `sbx-user` and unreadable to the host.
- Security review — the runner/shell boundary (runner holds an unrestricted
  `sbx-user` token; `sbx-user` is in every sandbox's RestrictedSids) was
  hardened and checked host-side only (test 99), never probed from inside a
  sandbox. Worth an independent review.

- Concurrent `sbx` writes — the store takes a non-blocking lock, so two
  starts writing at the same instant (attach racing the first session's
  bookkeeping) fail with "store is locked" instead of waiting. Rare;
  pre-existing. A short retry loop in `Store._locked` would fix it.
- LIMITED scheduled tasks right after a reboot — during the poc3 spike one
  sat in `Queued` for minutes after boot; later it ran normally. The system
  suite's de-elevation relaunch uses the same mechanism.
- TUI — implemented; see `specs/tui/notes.md`.
- Custom network presets — deferred per spec.
- Log capture and forwarding — deferred per spec.

## `@session` alias (2026-12-29)

- No deviation from the spec.
- Test run: engine 473 passed (1 skipped, second volume); `Sbx.Tests` 122 passed; system S94–S96, S22, S25, S52, ConfigSession and Lifecycle groups passed. S77/S78 cmd fail as before (the known doskey failure, `workarounds/claude-voice/notes.md`). S78 is flaky with Claude Code 2.1.358 (git-bash failed once, powershell once, each passing on the other run): the new auto-mode notice is on screen and no status line is drawn. Same code path as before: S78 sets no `CLAUDE_CONFIG_DIR`.
- Follow-up: a `@session/` file mount on another volume than the profile fails at session start (`SessionFailed`), not as a start refusal: `PrepareStart` only checks `@profile/` links. Same message either way.
- Follow-up: S78's real-Claude seed may need the auto-mode notice dismissed (a `.claude.json` key) for the status line to show again.
