# MXC rework — Pre-spec analysis

Last updated: 2026-12-03

## Problem

sbx isolates each sandbox by a separate local Windows account, bind links, NTFS grants and group-scoped WFP rules (WFP = Windows Filtering Platform, kernel network filtering), in Python. The rework moves it onto MXC's ProcessContainer backend in C# (decided in [research.md](research.md), Rework decisions). The feasibility experiment answered Yes, with workarounds ([results.md](experiment-feasibility/results.md), Answer). Most of [spec.md](../spec.md)'s Technical design no longer applies, and several user-facing rules change. This doc maps what survives and lists the decisions the spec needs.

Terms:
- AppContainer — Windows' low-privilege app sandbox. Each process tree gets a package SID; access needs an explicit grant to that SID.
- ProcessContainer — MXC's Windows backend: runs a process in an AppContainer created by PSEC (Windows' native process-sandbox API), with MXC's filesystem, network and UI policy.
- Moniker — the AppContainer's profile name (`sandbox.{guid}`). New on every launch, even with a fixed container name (S3 readings).
- AC temp — `%LOCALAPPDATA%\Packages\<moniker>\AC\Temp`, what `GetTempPath` returns inside an AppContainer whatever `TEMP` says. MXC doesn't create it.
- `EnumeratePaths` — MXC filesystem field granting list rights. On `C:\` it covers the whole drive tree (S2 readings).

## Relevant code & prior art

- [specs/spec.md](../spec.md) — current spec (per-account model, approved 2026-10-02).
- [specs/architecture.md](../architecture.md) — 13 Python modules; `identity`, `mounts`, `tokens`, `elevation`, most of `network` and `process` are per-account machinery.
- [specs/tests.md](../tests.md) — system checks 74–141 (Python, black-box), unit tests per module.
- [specs/mxc/research.md](research.md) — MXC facts, Git Bash fix status, language choice (C#), take-aways from saife.
- [specs/mxc/experiment-feasibility/results.md](experiment-feasibility/results.md) — stage verdicts, workarounds, spec findings (Answer section lists them).
- [poc/mxc-feasibility/launcher](../../poc/mxc-feasibility/launcher) — spike launcher (C#): request building, `--pty-bridge` relay, job binding. Gitignored; spike quality, not production code.
- [poc/mxc-feasibility/ptybridge/ptybridge.c](../../poc/mxc-feasibility/ptybridge/ptybridge.c) — Cygwin pty helper that makes interactive Git Bash work.
- [sbx/proxy.py](../../sbx/proxy.py) — proxy; ran unchanged in S5 with MXC's per-container proxy setting and a launcher-created named job.
- [tests/system](../../tests/system) — ConPTY harness (`console.py`), probes (`probes.py`); reused by every spike driver.
- `Microsoft.Mxc.Sdk` 1.1.0 README (NuGet package) — also documents a lifecycle API (provision / start / exec / stop / deprovision) for the IsolationSession and WSLC backends, not ProcessContainer. See Options considered.

## Constraints & invariants

From the experiment (each is required, not optional):
- Enable UI (`UiPolicy.Disable=false`); disabled UI makes console programs fail 0xC0000142.
- Grant `EnumeratePaths=[C:\]`. No deny on any ancestor of the workspace — breaks `GetShortPathName` and MSBuild.
- Give each container a home dir with a standard Windows profile layout and a short path; point `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `NUGET_PACKAGES` into it.
- Create the AC temp dir as the container's first step — the launcher can't, the moniker is per launch.
- Proxied network presets require `Ingress.Default=Allow` and `Ingress.HostLoopback=Allow` (SDK rejects otherwise), and forbid egress allow rules alongside the proxy.
- Proxied presets block loopback between processes of one container; no SDK 1.1.0 exception.
- Git Bash needs: `msys-2.0.dll` built from git-for-windows/msys2-runtime#148, `usr\bin\bash.exe --login` (not `bin\bash.exe`), `post-install.bat` at install time, and the pty bridge for interactive use.
- `claude-api-only` needs `platform.claude.com`.
- Grant per-user tools read-only by exact install dir, never the whole profile (design rule, kept).

Platform:
- Windows 11 24H2 build 26100.9278+ / 25H2 26200.9278+ / 26H1 28000.2804+; no Windows Server (research.md).
- Four MXC telemetry events can't be turned off (research.md).
- Closing the hosting console ends the container and its background jobs within 2 s (S9).
- ICMP unusable in the container (`ping` fails, S2).

Kept from today's spec:
- Threat model: accidental damage and leakage, not a skilled adversary (Non-goals).
- Black-box system tests stay in Python (research.md).

## Spec section map

| spec.md section | verdict | what changes |
| --- | --- | --- |
| Goal | keep | — |
| Architecture (engine + TUI) | keep, restate | C# engine library + CLI; Terminal.Gui v2 TUI |
| Sandbox lifecycle | change | No accounts, bind links, group or WFP rules. Install: Git bundle + checks, likely no elevation. Register: record + home dir. Start: build MXC request, launch. See open questions |
| Configuration — mounts | change | Mounts become grants at real host paths: `source` + `mode` (`rw`/`ro`). `target` only for links into the sandbox profile (login reuse) |
| Configuration — shell | change | `git-bash` = bundled PortableGit with the patched runtime, not `C:\Program Files\Git` |
| Configuration — network presets | change | `none`: MXC egress deny. `claude-api-only`: MXC per-container proxy → our proxy, + `platform.claude.com`. `all`: MXC egress allow, no proxy (proxy blocks in-container loopback) |
| Filesystem isolation | change | AppContainer per session + MXC grants. Reads limited to the grant list (today: whatever a standard user can read). Names on the whole drive visible |
| Network isolation | change | Backstop is MXC's per-container WFP egress, not our group-scoped rules |
| User-facing — CLI | keep mostly | Same verbs; `install`/`register`/`unregister`/`uninstall` likely lose elevation |
| User-facing — Start reconciliation | drop mostly | No bind links or ACEs to repair; start reads the config fresh. Keep: install ran, mount source exists, shell found |
| User-facing — Terminal | keep | cmd/pwsh/powershell: `SpawnStdio.Inherit` gives it natively; git-bash: pty bridge |
| User-facing — TUI | keep | Port to Terminal.Gui; `specs/tui/spec.md` unaffected in substance (not re-read) |
| Edge cases | change | Account and bind-link cases go; mount-source and name rules stay (name length cap of 16 was for account names — can relax) |
| Technical design — all subsections | replace | New: request building, home layout, AC temp step, Git bundle, launcher relay, proxy routing |
| Assumptions validated / API findings | replace | Point to results.md |
| Tech stack | replace | C#, `Microsoft.Mxc.Sdk` 1.1.0, Terminal.Gui v2; proxy in C# |
| Follow-ups | keep + add | Add: detached sessions, Fortran check, sleep/resume on a physical machine |
| Known limitations | change | Revocation-path exfiltration stays (if preset keeps CA hosts); ICMP/DNS items change — container has no ICMP, DNS only via proxy (S6 direct route had none); add name-listing leak, telemetry, console-close kills, in-container loopback under `claude-api-only` |
| Non-goals | change | Drop "Container or VM-based isolation"; AppContainer is now the mechanism |

[tests.md](../tests.md) system checks, by the same lens: keep in meaning 81–98 and 100–107 (paths change: real paths, no `repo` target), 136–139; reshape 74–80 (no accounts), 110, 117–119; drop 99, 111–116, 140, 141. Unit tests are rewritten for the C# modules.

## Options considered

### Backend A — ProcessContainer, one container per session (as in the experiment)

- Sketch: each `sbx start` builds a `ContainerRequest` from the config and spawns the shell with `SpawnStdio.Inherit` (or the bridge for git-bash). A second `sbx start` is a second container with the same policy and home.
- Pros: what the experiment proved, every stage. No elevation per launch. Per-session AppContainer SID means sessions can't touch each other's processes either.
- Cons: no persistent container object — "running sandbox" is a set of live sessions sbx tracks itself (named jobs, as S5/S8). Fresh moniker per session: AC temp step every time.

### Backend B — IsolationSession lifecycle (provision / start / exec / stop / deprovision)

- Sketch: matches register / start / stop / unregister by name. Runs as an OS-assigned agent user account.
- Rejected. Per MXC's docs (`docs/development/architecture/backends/isolation-session/state-aware-rust.md`, `oneshot.md`, read 2026-12-03): every filesystem policy field is rejected ("no host-folder-sharing primitive"); network unrestricted with no filter; proxy and rules rejected; gated on a Windows preview feature flag; GUI apps and long-running daemons unsupported. Fails mounts, network presets, S3 GUI and S9.

### Mounts — real paths vs a stable workspace path

- A — Real paths: grant the host paths; the shell starts in the project dir. Simple; what the experiment ran. Config `target` dropped (or ignored with a warning).
- B — Junctions in the sandbox home pointing at the sources, so paths stay `<home>\<name>\repo`. Keeps the current layout. Unknown whether a junction grant is honoured through MXC's policy (not tested); adds back state to repair.
- Lean: A.

### Network routing per sandbox — PID lookup vs a proxy port per sandbox

- A — Keep PID → named job lookup (S5, unchanged proxy). Proven.
- B — One proxy port per sandbox; MXC's per-container proxy URL names it; no PID lookup, no job registration. Needs a check that a container can't reach another sandbox's port (S5's optional 96 found the control port unreachable — suggests the proxy egress rule pins the one endpoint, not verified for a second proxy port).
- Lean: A for the first cut (proven), B worth a spike — it drops the job registry and the PID race.
- Spiked 2026-12-03 ([spikes.md](spikes.md), Proxy port per sandbox): a container reaches only its own proxy port. Lean now: B.

## Open questions for the user

Each with my lean; the spec needs an answer.

- [x] Mount targets — decided 2026-12-03: drop `target`. Mounts become `{source, mode: rw|ro}` grants at real host paths; the shell starts in the project dir. Why: no recorded use case ever needed relocation — `target` came from the devcontainer analogy in [draft.md](../draft.md) and the first shared-account design. Real paths keep absolute paths valid on both sides (venvs, build caches, tool output) and need no link state. Config migration: ignore `target` with a warning. Amended the same day — see Login reuse: `target` returns, restricted to the sandbox profile.
- [x] Config tampering — decided 2026-12-03: grant `<project>\.sandbox\` read-only inside the read-write project grant, so the sandbox can't edit its own config (mounts, network, shell) for the next start. Why: `.sandbox/config.json` sits in the rw project mount; today a mount change at least raises UAC at start, under MXC nothing would. Rejected: approved copy + confirm prompt (more state, a prompt per change), config outside the project (breaks committing it). Needs a spike: MXC's more-specific-grant-wins for ro inside rw (seen for rw/ro inside a deny in S2, not this case).
- [x] Store — decided 2026-12-03: keep one central JSON store under `%LOCALAPPDATA%\sbx`, outside every grant. No account, ACE, bind-link or mount metadata; state comes from live sessions.
- [x] Lifecycle — decided 2026-12-03: no registered sandboxes. A sandbox is a (project folder, config file) pair; `sbx start` creates its history entry and home on first use, `sbx rm` removes it. Store = history of those pairs: folder, config path, home dir, last start. `register`, `unregister`, `--name` and the name rules (16-char cap, charset, case-insensitive uniqueness) go. Start still needs a config (`.sandbox/config.json` or `--config`), so a mistyped folder errors instead of creating a sandbox — answers the worry behind the reverted create-into-start merge (99e0ba7 → a90f8f6).
- [x] Sandbox profile — decided 2026-12-03: one per (folder, config) pair. Sandbox profile = a dir sbx creates and owns, laid out like a Windows profile, that `USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP` point at: tool settings, logins made inside the sandbox, `git config --global`, package caches. Replaces the sandbox account's Windows profile (`C:\Users\sbx-<name>`), which no longer exists. Persistent across starts. Writable because tools need it (TEMP, .NET first-run marker, package caches, Claude Code state — S3, S7); the host user's real profile stays ungranted (check 83).
- [x] Login reuse — decided 2026-12-03: some host logins may be reused, cherry-picked per sandbox in the config. Amended by the spikes ([spikes.md](spikes.md), Host logins linked into the sandbox profile): hardlinks break when a tool saves by atomic replace, and Claude Code does (seen for `.claude.json`). Claude Code's login comes in as `CLAUDE_CODE_OAUTH_TOKEN` (one-year token from `claude setup-token`) instead of a linked `.credentials.json` — the spec needs a config form for naming a host-side token source. Links stay for logins that are only read (SSH keys).
  - Files (Claude Code's `~\.claude\.credentials.json`, SSH-style key files): a mount may set `target` under the sandbox profile (`@profile/...`); sbx makes the host file or dir appear there by hardlink (file) or junction (dir), so writes such as a token refresh land in the host file. No copy-in. Project mounts keep real paths, no `target`. Only the named file is granted — never `~\.claude` (hooks, settings).
  - Credentials not stored as files — follow VS Code Dev Containers ([Sharing Git credentials](https://code.visualstudio.com/remote/advancedcontainers/sharing-git-credentials)): relay, don't hand over. Per-sandbox switches: git credential relay (helper in the sandbox → `sbx start` → host `git credential fill`, i.e. Git Credential Manager; covers GitHub and Azure DevOps git over HTTPS) and ssh-agent relay (`sbx start` → host OpenSSH agent; the private key never enters the sandbox). Relays live only while the session's `sbx start` runs. Consider limiting relayed requests to hosts the network preset allows.
  - gh, az and other CLIs: log in inside the sandbox (kept in its sandbox profile), or token env vars. Dev Containers offer nothing more.
  - Wanted: Claude Code, SSH, git over HTTPS, Azure DevOps, GitHub `gh`.
- [x] Addressing — decided 2026-12-03: the CLI addresses a sandbox only by path — project folder (default: current dir) plus `--config` when not the default `.sandbox/config.json`. The TUI shows each entry by folder name when unique, otherwise distinguishes by path.
- [x] `sbx rm` — decided 2026-12-03: `sbx rm [path] [--config file]` stops that sandbox's sessions, deletes its sandbox profile and history entry, printing what goes (size; logins made inside). Works when the project folder no longer exists. `sbx rm --all` removes every entry and profile, including orphans.
- [x] Profile bookkeeping — decided 2026-12-03: all profiles live under one sbx-owned root, `%LOCALAPPDATA%\sbx\p\<id>\` (`<id>` short and random — MAX_PATH, S3). The store is the index; the root is the backstop: an `rm --all` sweep covers every store entry plus any dir under `p\` without one (crash between creating a profile and writing its entry, lost store, half-failed delete). `sbx list` flags entries whose folder is missing and orphan profile dirs. Deleting never follows links: a junction is removed as a link, a hardlink loses only its name, so host logins survive — needs its own test.
- [x] Install elevation — decided 2026-12-03: no verb needs elevation. Nothing machine-wide remains (no group, no WFP rules, no system-path deny ACEs). Pending one check: test 85 (writes to system paths) still DENIED without our ACEs — the experiment's policy didn't run 85.
- [x] `C:\` name listing — decided 2026-12-03: spike a narrower grant before the spec fixes it: list rights on each ancestor of the needed paths only (`C:\`, `C:\Users`, `C:\Users\<user>`, …), if MXC can grant listing without covering descendants, and check cmd by absolute path, Tab completion and MSBuild still work. If no narrower form works, back to the owner (fallback: accept and document). Spiked 2026-12-03 ([spikes.md](spikes.md), Narrower list grant): `EnumeratePaths` has no this-folder-only form, but `EnumeratePaths=[C:\]` + a deny on every subfolder off the path to the grants works — shells, MSVC, Claude Code pass; ~175 ms per launch for ~130 denies. Adopted; residual leak: names one level inside each ancestor.
- [x] Claude Code config — settled by Sandbox profile and Login reuse: Claude's config dir lives in the sandbox profile; the host login file may be hardlinked in; host `~\.claude` (hooks, settings) is never granted. Still unknown: whether logging in from inside a container works under `claude-api-only` (which hosts it needs).
- [x] In-container loopback under `claude-api-only` — deferred 2026-12-03: likely a real problem (no `dotnet test`, Playwright or local servers under that preset), but out of the first cut. Spec lists it as a known limitation and a follow-up; revisit when MXC adds a loopback exception, or with a proxy-less preset pinned by IP.
- [x] Detached sessions — decided 2026-12-03: follow-up. Closing the terminal ends the session (as today; S9 measured < 2 s). A later detached mode needs a background host process owning the container plus a reconnectable pseudo-console.
- [x] Sessions — decided 2026-12-03: every `sbx start` is a separate container with the same grants and sandbox profile. Sessions share files, not processes (own AppContainer SID each). Each session reads the current config — 118's warning goes. Keep a notice that another session is starting; `sbx stop` ends every session of the (folder, config) pair.
- [x] Start reconciliation — decided 2026-12-03: reduce to config parses, mount sources exist, shell found, and profile links for reused logins present (recreated if missing). Bind-link and ACE repair (111–115) go.
- [x] Read access — decided 2026-12-03: broad read-only defaults, documented in the spec: `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)` (close to today's standard-user reads; Program Files rarely holds secrets). Per-user tools (e.g. Python under `AppData\Local\Programs`) come in as read-only mounts — mounts carry `mode`, so no new key. Spikes: does the Program Files grant reach `WindowsApps` (Store pwsh, own ACL); does `ProgramData` belong in the defaults (VS installer data). `GetAvailableToolsPolicy` discovery not used.
- [x] Git Bash bundle — decided 2026-12-03: ship PortableGit (checksum-verified) + `msys-2.0.dll` from #148 + `ptybridge.exe` in sbx's per-user install dir; install runs `post-install.bat` once. Rebuild per Git for Windows release with the recorded script; CI later. When #148 ships upstream, grant the host Git read-only instead — `ptybridge` likely stays (the ConPTY hang is a separate defect). Check licence obligations (Git, patched runtime) before distributing outside the team.
- [x] Distribution — decided 2026-12-03: self-contained single-file .NET exe (+ MXC native DLLs) first; NativeAOT spike later (MXC SDK and Terminal.Gui AOT support unverified).

## Recommendation

Go with ProcessContainer, one container per session, real-path project mounts, PID-lookup proxy routing (port-per-sandbox as a spike), a sandbox profile per (folder, config) with cherry-picked host logins linked in or relayed, a history store instead of registered sandboxes, no elevation anywhere. Write the spec from the section map above; carry every workaround in Constraints as a spec requirement with its experiment reference, so the next MXC or Git release can be checked against it.

Spikes before or during `/architecture`: narrower list grant (ancestors only) instead of `EnumeratePaths=[C:\]`; Program Files grant vs `WindowsApps`, and whether `ProgramData` is needed; hardlink (file) and junction (dir) into the sandbox profile honoured under MXC grants, incl. a Claude Code token refresh writing through; git credential relay; ssh-agent relay; `gh` login inside a container (keyring vs file fallback); ro `<project>\.sandbox\` inside the rw project grant holds; test 85 without our ACEs; non-recursive `EnumeratePaths` on ancestors; proxy port per sandbox; Claude Code login inside a container; whether MXC leaves ACEs on granted paths after a session (not inspected in the experiment).
