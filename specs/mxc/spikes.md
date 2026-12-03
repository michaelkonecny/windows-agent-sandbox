# MXC rework — spikes

Last updated: 2026-12-03

Spikes listed in [analysis.md](analysis.md) (Recommendation), run before the spec is rewritten. Machine: the experiment's VM (Windows 11 build 26300), `Microsoft.Mxc.Sdk` 1.1.0, spike launcher `poc/mxc-feasibility/bin/mxclaunch.exe`.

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
  - Deny nothing inside default-readable trees (`C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)`, `C:\ProgramData`), even when they're ancestors of a grant (Git, dotnet, VS): denying `C:\Program Files\WindowsPowerShell` broke Windows PowerShell's module loading (`NativeDirectoryExists` throws on access denied).
  - Build the sandbox's environment, don't inherit the host's: the host `PSModulePath` names `~\Documents\WindowsPowerShell\Modules`. The S3 runs set `PSModulePath` to the system module folders.
- S3 workloads under the narrow listing (final S3 policy + sibling denies, 122 entries): MSVC 2/2 (VsDevCmd runs tools by absolute path; clean build; incremental build through FileTracker's `GetShortPathName`), Python 2/2, .NET 2/2. Build time ratio 1.50 (one run; 1.40–1.45 before — inside run-to-run noise, not judged).
- Cost: 134 deny entries add ~175 ms per launch (median 803 ms vs 627 ms for `python -c pass`, 8 launches each).

Still visible with sibling denies: the names directly inside `C:\`, `C:\Users` (user names), `~` (top-level profile entries such as `.ssh`, `Documents`), every folder on the path to a grant (e.g. `~\code` shows all project folder names), `~\AppData\Local` (app names, on the path to per-user Python), plus whatever default ACLs already expose (`C:\Windows`, Program Files). Folders created after launch in an ancestor aren't denied until the next start.

Not tested: Tab completion (102) and cmd interactive use under the narrow listing (only VsDevCmd's absolute-path calls); pwsh, git-bash and Claude Code under it.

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

Result: creating a file is DENIED in `C:\Windows`, `C:\Windows\Temp`, `C:\Program Files`, `C:\Program Files (x86)`, `C:\ProgramData`, `C:\Users\Public` and `C:\`; OK in the workspace. `C:\ProgramData` and `C:\ProgramData\Microsoft\VisualStudio` are listable (S3's MSVC build reads VS's instance data there without a grant).

Verdict: holds. No install-time ACL change needed; supports the no-elevation decision.

## Store pwsh under a `C:\Program Files` read-only grant

Question: does granting `C:\Program Files` read-only cover Store-installed pwsh, which lives in `C:\Program Files\WindowsApps\…` with its own ACL?

Run: `pf-pwsh_rep1`. Policy: as above, no grant on pwsh's own folder.

Result: `pwsh.exe -NoProfile -c "'PWSH OK'"` → exit 0, prints `PWSH OK`.

Verdict: holds. The broad read-only defaults need no pwsh-specific grant.
