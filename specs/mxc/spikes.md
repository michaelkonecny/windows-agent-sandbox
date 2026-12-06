# MXC rework — spikes

Last updated: 2026-12-03

Spikes listed in [analysis.md](analysis.md) (Recommendation), run before the spec is rewritten.

| spike | verdict |
| --- | --- |
| narrower list grant | feasible: `EnumeratePaths=[C:\]` + sibling denies; shells, MSVC, Claude Code pass |
| MXC leftover ACEs | none: grants aren't ACEs |
| read-only `.sandbox\` inside the rw project | holds |
| system paths read-only without our deny ACEs (85) | holds |
| Store pwsh under a Program Files grant | holds |
| host logins linked into the profile | junction/hardlink work for read-only logins; atomic saves break hardlinks → Claude Code via `CLAUDE_CODE_OAUTH_TOKEN` |
| git credential and ssh-agent relays | feasible over pipes locked to the container's package SID |
| proxy port per sandbox | feasible: container reaches only its own proxy port |
| `gh` login inside a container | not run — `gh` isn't installed on the VM |
| NativeAOT | not run — deferred by decision (analysis, Distribution) | Machine: the experiment's VM (Windows 11 build 26300), `Microsoft.Mxc.Sdk` 1.1.0, spike launcher `poc/mxc-feasibility/bin/mxclaunch.exe`.

Run root: `C:\Users\michael\code\experiments_output\mxc-spikes` — run dirs below are relative to it. Scripts: `poc/mxc-spikes/` (gitignored).

## Narrower list grant (`C:\` name leak)

Question: can the container list only the folders it needs, instead of every name on the drive?

Runs: `narrow-enum_{none,root,home,ancestors}_rep2`, `narrow-enum_root-deny-siblings_rep2`; S3 workloads `s3_{msvc,python,dotnet}_enumroot-home-actemp-denysib_rep*` (latest rep); `deny-cost_rep1`.

| `EnumeratePaths` variant | `C:\` | `C:\Users` | `~` | `~\AppData` | `~\code` | `~\code\sandbox\specs` (off the path) | workspace's parent | ungranted sibling of the workspace | `C:\Program Files` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| none | DENIED | DENIED | DENIED | DENIED | DENIED | DENIED | DENIED | DENIED | OK |
| `[C:\]` | OK | OK | OK | OK | OK | OK | OK | OK | OK |
| `[~]` | DENIED | DENIED | OK | OK | OK | OK | OK | OK | OK |
| each ancestor of the workspace | OK | OK | OK | OK | OK | OK | OK | OK | OK |
| `[C:\]` + deny every sibling off the path ("sibling denies") | OK | OK | OK | OK | OK | DENIED | OK | DENIED | OK |

Findings:
- `EnumeratePaths` always covers everything below the folder; there's no this-folder-only form (`[~]` lists `~\code\sandbox\specs`). The SDK's `ProcessContainerFilesystemPolicy` has `EnumeratePaths` only, no flag.
- `C:\Program Files` is listable with no grant: Windows' default ACLs let AppContainers read it.
- MXC changed no DACL on the workspace, its parent, `~` or `C:\` — before, during and after a run identical (`acl.json` in each run dir). Grants aren't ACEs, so nothing is left behind on host paths. (Answers the "MXC leftover ACEs" spike.)
- Narrow listing works by subtraction: `EnumeratePaths=[C:\]` plus a `DeniedPaths` entry for every subfolder of each ancestor that isn't itself on the path to a granted folder. Names directly inside each ancestor stay visible; nothing below them.
  - Skip junctions when building the list: denying `C:\Documents and Settings` (junction → `C:\Users`) denied `C:\Users` itself.
  - Deny nothing inside the read-only default trees (`C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)`), even when they're ancestors of a grant (Git, dotnet, VS). The runs also left `C:\ProgramData` undenied (names listable; contents not readable — no `ALL APPLICATION PACKAGES` entry in its ACL). denying `C:\Program Files\WindowsPowerShell` broke Windows PowerShell's module loading (`NativeDirectoryExists` throws on access denied).
  - Build the sandbox's environment, don't inherit the host's: the host `PSModulePath` names `~\Documents\WindowsPowerShell\Modules`. The S3 runs set `PSModulePath` to the system module folders.
- S3 workloads under the narrow listing (final S3 policy + sibling denies, 122 entries): MSVC 2/2 (VsDevCmd runs tools by absolute path; clean build; incremental build through FileTracker's `GetShortPathName`), Python 2/2, .NET 2/2. Build time ratio 1.50 (one run; 1.40–1.45 before — inside run-to-run noise, not judged).
- Cost: 134 deny entries add ~175 ms per launch (median 803 ms vs 627 ms for `python -c pass`, 8 launches each).

Still visible with sibling denies: the names directly inside `C:\`, `C:\Users` (user names), `~` (top-level profile entries such as `.ssh`, `Documents`), every folder on the path to a grant (e.g. `~\code` shows all project folder names), `~\AppData\Local` (app names, on the path to per-user Python), plus whatever default ACLs already expose (`C:\Windows`, Program Files). Folders created after launch in an ancestor aren't denied until the next start.

Shells and Claude Code under the narrow listing (each feasibility driver rerun with sibling denies computed from its own final policy, 152–186 entries; run dirs `s2_{cmd,pwsh}_enumroot-psrl-denysib_rep2`, `s2_isolation_*_denysib_rep2`, `s4_git-bash_ptybridge-denysib_rep1`, `s7_{tui,print}_allow-platform-denysib_rep1`):

| workload | required checks passed / total | time to prompt, median (before → now) |
| --- | --- | --- |
| cmd interactive (100, 102 incl. Tab completion, 103 ×3, 104, 105, 106) | 8/8 | 0.5 s → 0.66 s |
| pwsh interactive | 8/8 | 1.8 s → 1.86 s |
| git-bash interactive via the pty bridge | 6/6 | 2.6 s → 2.67 s |
| isolation 82/83/84, cmd and pwsh | 6/6 each — listing B's workspace now DENIED too | — |
| Claude Code TUI, `claude -p` | 1/1, 3/3 | input prompt 9.4 s |

A first S2 attempt (`_rep1`) failed every interactive check: the launch line typed into the host cmd was 8,546 characters, over cmd's 8,191 limit ("The input line is too long"). A harness limit, not MXC's — the spike launcher now reads options from a response file (`@file`); the real sbx builds its request in-process.

The deny count grows with the number of folders on the path (here `~\code` holds ~40 projects and the spike root dozens of run dirs).

Verdict for the spec: feasible. Compute sibling denies at each start from the grant list; skip junctions and default-readable trees; build the environment from scratch. Residual leak: names one level inside each ancestor.

## Read-only `.sandbox\` inside the read-write project

Question: with `<project>\.sandbox\` granted read-only inside the project's read-write grant, can the sandbox change its own config?

Run: `ro-sandbox_rep1`. Policy: project rw, `.sandbox\` ro, read-only defaults, `EnumeratePaths=[C:\]`.

| operation from inside the sandbox | result |
| --- | --- |
| read `config.json` | OK |
| append to `config.json` | DENIED |
| create another file in `.sandbox\` | DENIED |
| delete `config.json` | DENIED |
| rename `config.json` | DENIED |
| rename the `.sandbox` folder away (to recreate it) | DENIED |
| write elsewhere in the project | OK |

Host check afterwards: `.sandbox\config.json` unchanged. Verdict: holds — the more specific read-only grant wins over the project's read-write grant, including for renaming the folder itself.

## System paths stay read-only without our deny ACEs (test 85)

Question: the per-account design added deny ACEs at install so sandboxes couldn't write `C:\Windows\Temp`, `C:\ProgramData`, `C:\Users\Public`. Needed under MXC?

Run: `sys-writes_rep2`. Policy: workspace rw, read-only defaults (`C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)`), `EnumeratePaths=[C:\]`. This VM never ran `sbx install`, so no deny ACEs exist.

Result: creating a file is DENIED in `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\Program Files (x86)`, `C:\ProgramData`, `C:\Users\Public` and `C:\`; OK in the workspace. `C:\ProgramData` and `C:\ProgramData\Microsoft\VisualStudio` are listable — through `EnumeratePaths=[C:\]`, not their ACLs.

Windows' default ACLs (icacls, this VM): `ALL APPLICATION PACKAGES` has read + execute, inherited, on `C:\Windows` (incl. System32), `C:\Program Files` and `C:\Program Files (x86)`; no entry on `C:\`, `C:\Windows\Temp`, `C:\ProgramData` (incl. VS's instance data under it), `C:\Program Files\WindowsApps`, `C:\Users`, `C:\Users\Public` or the user's profile. So S3's MSVC build didn't read VS's instance data (it couldn't); VsDevCmd evidently didn't need it (inference).

Verdict: holds. No install-time ACL change needed; supports the no-elevation decision.

## Store pwsh under a `C:\Program Files` read-only grant

Question: does granting `C:\Program Files` read-only cover Store-installed pwsh, which lives in `C:\Program Files\WindowsApps\…` with its own ACL?

Run: `pf-pwsh_rep1`. Policy: as above, no grant on pwsh's own folder.

Result: `pwsh.exe -NoProfile -c "'PWSH OK'"` → exit 0, prints `PWSH OK`.

Verdict: holds. The broad read-only defaults need no pwsh-specific grant.

## Host logins linked into the sandbox profile

Question: does a hardlink (file) or junction (folder) in the sandbox profile give the sandbox a host login under MXC's grants, do writes reach the host copy, and can the sandbox make links of its own to escape?

Runs: `links_profile-only_rep1/2`, `links_granted_rep1` (dummy files only). Profile P granted rw; `P\.claude\.credentials.json` hardlinked to host file H; `P\.ssh` junctioned to host folder K; a host secret folder S never granted. Arms: profile-only (H and K ungranted), granted (+ H rw, K ro).

| operation from inside | profile-only | granted |
| --- | --- | --- |
| read H through the hardlink | OK | OK |
| append through the hardlink (lands in H on the host) | OK | OK |
| read H by its host path | DENIED | OK |
| read a file in K through the junction | DENIED | OK |
| write into K through the junction | DENIED | DENIED (K ro) |
| atomic save over the hardlinked file (write temp, rename over) | OK — but breaks the link: H keeps the old content, P gets a new file | same |
| create a junction from P to S (`CreateJunction`) | DENIED (empty folder left, no reparse point) | DENIED |
| hardlink S's file into P | DENIED (5) | DENIED |

Findings:
- MXC checks access by path: a hardlink inside a granted folder reaches the linked file with no grant on its host path. A junction is checked against its target — the target needs its own grant.
- The sandbox can't create junctions or hardlinks to ungranted places, so links stay something only sbx makes.
- An atomic save silently splits a hardlink from the host file.

Claude Code's save method (run `claude-write-mode_rep1`, host only, scratch `CLAUDE_CONFIG_DIR`, dummy hardlinks, not logged in): `.claude.json` was rewritten by atomic replace — the link broke and the dummy host file stayed untouched. `.credentials.json` wasn't written (no login). Its refresh path isn't documented ("Claude Code manages `.credentials.json` through `/login` and `/logout`" — [Authentication](https://code.claude.com/docs/en/authentication.md)); assume the same atomic save (inference). A hardlinked Claude login would then split from the host copy at the first token refresh; if refresh tokens rotate, one side ends up logged out.

Documented alternative: `claude setup-token` — "generate a one-year OAuth token … It does not save the token anywhere; copy it and set it as the `CLAUDE_CODE_OAUTH_TOKEN` environment variable" (same page). Needs a Pro, Max, Ultra, Team or Enterprise plan. Ranks below `ANTHROPIC_API_KEY` / `ANTHROPIC_AUTH_TOKEN`, above `/login` credentials. No file, no refresh write.

Verdict for the spec:
- Junction (folder) and hardlink (file) work for logins that are only read: SSH keys, read-only config files. Grant junction targets explicitly; a hardlink needs no host-path grant.
- Don't hardlink files a tool rewrites by atomic save. For Claude Code use `CLAUDE_CODE_OAUTH_TOKEN` from `claude setup-token`, injected as an env var — the config needs a way to name a host-side token source (not the token itself).
- Remove links without following them when deleting a profile (junction: remove the link; hardlink: delete the name).

## Proxy port per sandbox

Question: with MXC's per-container proxy set to `127.0.0.1:P1`, can the container reach other loopback ports — another sandbox's proxy, or any host listener? If not, the proxy can tell sandboxes apart by the port they connect to, with no PID → job lookup.

Run: `proxy-ports_rep2`. Three host listeners; container with `--net proxy:P1` (+ the ingress settings the SDK requires) opens raw TCP to each.

| destination | result |
| --- | --- |
| P1, its own proxy | OK (host listener saw the connection) |
| P2, another listening "proxy" port | DENIED |
| P3, another listening loopback port | DENIED |

MXC's docs agree: the per-container WFP "permits the MXC client container to connect only to the configured loopback address and port" ([ProcessContainer networking](https://raw.githubusercontent.com/microsoft/mxc/main/docs/backends/process-container/networking.md)); schema.md is less clear about the no-`allowedProxyPeer` mode — the run above is that mode, and it held.

`allowedProxyPeer` (in the SDK as `ProcessContainerNetworkPolicy.AllowedProxyPeer`): names a proxy running as a packaged app or AppContainer profile, so the container can reach it "without opening general host-loopback access" (same page). Not applicable while our proxy runs as the host user, so proxied presets keep `Ingress.HostLoopback = Allow` and `Ingress.Default = Allow`. Which direction hostLoopback opens on this build isn't documented ("supported directions depend on the Windows build"); worth a later check whether host processes can connect into a proxied container's listeners.

Verdict for the spec: one proxy port per running session (or per sandbox), named in its `NetworkProxy`; the proxy maps port → policy. Drops the named-job registration and the PID lookup (`GetExtendedTcpTable`) that S5 needed.

## Credential relays over named pipes (git, ssh-agent)

Question: can the session's host process serve credentials to the sandbox over a named pipe that only that one container can open — the Dev Containers model?

Runs: `pipe-reach_rep2` (reachability), `relays_rep1` (end to end). Host stubs only — no real Git Credential Manager or ssh-agent involved (the host's `ssh-agent` service is disabled here; enabling it needs admin).

Pipe reachability (DACL as SDDL, plus a low-integrity write label, since AppContainers run at low integrity):

| pipe DACL | container X connects | container Y connects |
| --- | --- | --- |
| host user + SYSTEM only (control) | DENIED | DENIED |
| + `ALL APPLICATION PACKAGES` | OK | OK |
| + X's package SID only | OK | DENIED |

End to end (`relays_rep1`; S4 policy: patched Git bundle, per-container profile, AC temp pre-create):
- The host read the container's package SID from its process token (pid from the launcher), then created both pipes for that SID only. Pipe names were fixed before the launch and passed in env vars; the pipes appeared after the container started.
- Git: `git credential fill` inside the sandbox, `credential.helper` = a small helper that forwards git's request over the pipe → host stub answered → git printed `username=sbx-dummy` / `password=dummy-…`. The helper ran through the bundle's `sh` (git runs helpers via the shell).
- SSH: Windows OpenSSH `ssh-add -l` with `SSH_AUTH_SOCK=\\.\pipe\<name>` → stub agent got `SSH_AGENTC_REQUEST_IDENTITIES` and answered no keys → "The agent has no identities."

Not tested: forwarding to the real ssh-agent and real `git credential fill` (byte relay and a host command — no MXC involvement); git over ssh end to end. Git Bash's bundled ssh is MSYS OpenSSH, which reads `SSH_AUTH_SOCK` as a Cygwin socket path, not a pipe — point git at Windows OpenSSH (`core.sshCommand`) for the relay (inference from how MSYS ssh works, not tested).

Verdict for the spec: feasible. Per session: choose pipe names before launch, pass them in env vars, create the pipes after spawn with a DACL for the container's package SID only (never `ALL APPLICATION PACKAGES` — every container on the machine could connect). The relay lives in `sbx start`. Host prerequisite for SSH: the OpenSSH `ssh-agent` service running with keys added — one-time setup by the user, admin needed (as Dev Containers require).
