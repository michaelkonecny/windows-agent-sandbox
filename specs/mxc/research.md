# MXC — research notes

Checked: 2026-11-27. Supersedes the FAQ entry in `agent-win-sandbox/README.md` ("Why doesn't Microsoft build something like this?"), which still says MXC needs an Insider build. That is no longer true.

Sources: [microsoft/mxc](https://github.com/microsoft/mxc), its releases and docs, and the issues and PRs linked below. All read live via `gh` on the date above.

## What MXC is

Role: Microsoft's SDK for policy-driven process containment (MXC = Microsoft eXecution Containers). One JSON policy (filesystem, network, UI), several backends.
- Holds: Windows `ProcessContainer` backend; Linux Bubblewrap / LXC; macOS Seatbelt; experimental MicroVM (NVX) and Windows 365 for Agents.
- Notes: SDKs for Rust, .NET and Node only, no Python. A CLI, `wxc-exec.exe`, takes a JSON request. MIT licence.

ProcessContainer — Windows backend.
- Role: runs a process inside an AppContainer (Windows' low-privilege app sandbox, identified by a package SID) created by PSEC.
- PSEC: Windows' native process-sandbox API (`CreateProcessSecurityEnvironment`).
- Holds: filesystem allow-lists, per-container WFP egress filters (WFP = Windows Filtering Platform), per-container WinHTTP proxy, `HTTP(S)_PROXY` env vars. No UAC prompt per launch.
- Notes: needs Windows 11 24H2 build 26100.9278+ or 25H2 build 26200.9278+ (the August 2026 cumulative update), 26H2 build 26300.9550+ (September 2026), or 26H1 build 28000.2804+. See `docs/backends/process-container/os-version-support.md`.
- Notes: v1.1.0 removed the old Tier 2 / Tier 3 fallbacks. Hosts without native PSEC are rejected before launch.
- Notes: not available on Windows Server SKUs. GitHub `windows-2022` / `windows-2025` runners report "PSEC is not enabled". `windows-11-arm` works (per a comment in #1061).

## Release status

| version | date | status |
|---|---|---|
| v0.6.1 – v0.9.0 | 2026-06-02 – 2026-09-29 | pre-release |
| v1.0.0 | 2026-10-07 | GA; preview disclaimer removed from README (PR #1388) |
| v1.0.1 | 2026-10-17 | stable |
| v1.1.0 | 2026-11-15 | PSEC-only ProcessContainer |
| v1.2.0 | 2026-12-05 | latest (NuGet 2026-12-04); ProcessContainer: merged stdout/stderr pipes (`SpawnStdio.MergedPipes`), relative filesystem policy paths rejected; experimental policy-preparation APIs |

## Git Bash / MSYS2 under MXC — still broken with stock Git for Windows

Symptom: every MSYS2/Cygwin program (Git Bash, `sh.exe` spawned by `git fetch`, …) dies at startup inside ProcessContainer:
```
*** fatal error - NtCreateDirectoryObject(\BaseNamedObjects\msys-2.0S5-<hash>): 0xC0000022
```
Exit code is often `0xC0000142`. Native `git status` / `git commit` work. Anything that starts an MSYS child fails.

Causes (from #1061, confirmed by several reporters):
- Runtime creates shared-object directories in global `\BaseNamedObjects`, which an AppContainer can't touch.
- Runtime's security descriptors grant only Everyone (S-1-1-0). AppContainer processes aren't covered by Everyone, so `cygwin_pid()` fails and `fork()` returns 0 to the parent. Pipelines and subshells break even once bash starts. This is the "second MSYS process dies" in #1729.
- PSEC force-relocates DLLs that weren't linked with `DYNAMICBASE` (ASLR opt-in), differently in each process. Cygwin `fork()` needs the same layout in parent and child, so fork breaks for any non-`DYNAMICBASE` msys DLL (e.g. `msys-iconv-2.dll`).

Status of fixes:

| item | what | state on 2026-11-27 |
|---|---|---|
| [mxc#1061](https://github.com/microsoft/mxc/issues/1061) | main tracking issue | open; last activity 2026-11-23 |
| [mxc#1729](https://github.com/microsoft/mxc/issues/1729) | bash starts with a patched runtime, but child MSYS processes still die | open; no replies |
| [msys2-runtime#403](https://github.com/msys2/msys2-runtime/pull/403) | runtime fix: container-private namespace, ACEs for the package SID, forced-ASLR fork remap | open, unmerged; under review by the Git for Windows maintainer; a tester reports it works |
| [git-for-windows/msys2-runtime#148](https://github.com/git-for-windows/msys2-runtime/pull/148) | same fix for Git for Windows, kept in sync with #403 | open, unmerged |
| [msys2-runtime#408](https://github.com/msys2/msys2-runtime/pull/408) | duplicate fix | closed unmerged, folded into #403 |
| [MSYS2-packages#6789](https://github.com/msys2/MSYS2-packages/pull/6789) | build msys packages with `--dynamicbase` | open; would mean rebuilding every package that depends on `msys-2.0.dll` |
| Git for Windows releases | latest 2.56.1, 2026-11-10 | predates any merge, so ships the unfixed runtime (inferred from dates and PR state) |

Workarounds available today. All are third-party or degraded:
- [xoviat/cygwin `mxc` branch](https://github.com/xoviat/cygwin/tree/mxc): patched `msys-2.0.dll` to drop into Git for Windows, plus setting the `DYNAMICBASE` flag on every image. Author reports 11/11 checks green (fork, pipelines, job control).
- [hzqmwne/msys-sandbox-compat](https://github.com/hzqmwne/msys-sandbox-compat): a shim that hooks stock MSYS2 / Git Bash so it runs under ProcessContainer. Posted 2026-11-23; untested by us.
- MinGit BusyBox build: native Win32 `sh` (ash), no MSYS runtime. Git plus `#!/bin/sh` hooks work. It isn't real bash. Needs `busybox.exe` copied as `sh.exe` (git-for-windows/git#5184), and ssh needs Windows OpenSSH.

## Fit with our sandbox (inference, not tested)

- Default shell `git-bash` and Claude Code's Bash tool both hit the MSYS2 failure. That blocks the default config until #403 / #148 merge and Git for Windows ships a release. Confidence: high.
- Our dev box (Windows 11 22H2, build 22621) can't run ProcessContainer at all. Testing needs a 24H2+ machine or VM.
- MXC isolates by AppContainer per process. Our engine isolates by a separate local account per sandbox (ACLs, bind links, group-scoped WFP rules). MSYS works under a separate account today, so our current approach keeps the default `git-bash` shell working.
- No Python SDK. Integration would go through `wxc-exec.exe` or the Node / .NET SDK.
- Overlap: MXC's per-container WFP egress and proxy cover what our network presets do.
- Watch v1.1.0's "Windows diagnostic data" note: four required telemetry events that request settings and admin policy cannot turn off.

## Using the MSYS fix ourselves (inference, not tested)

Goal: run Git Bash inside ProcessContainer before the fix ships in Git for Windows.

Evidence:
- Fix author: 11/11 checks green under MXC (fork, pipelines, file I/O, job control).
- Independent tester ran #403 in an AppContainer: pipelines, command substitution, loops work.
- Not reported by anyone: full git workflow (`git init` / `add` / `status`), Claude Code's Bash tool. #1729 lists these as broken under an earlier, unspecified fix.

How:
- Build `msys-2.0.dll` ourselves from git-for-windows/msys2-runtime#148. Don't use the third-party prebuilt DLL — it grants ALL APPLICATION PACKAGES (every AppContainer on the machine); #148 grants only the container's own package SID.
- Ship a private portable Git for Windows carrying that DLL. Never patch `C:\Program Files\Git` — that changes the host's Git Bash, and the next Git update overwrites it.
- Point Claude Code at the bundled bash via `CLAUDE_CODE_GIT_BASH_PATH` (env var not re-verified on 2026-11-27).
- Flag every MSYS DLL in the bundle as `DYNAMICBASE` if #403's fork remap doesn't cover forced ASLR. Possible because the bundle is ours.

Costs:
- Carry an unmerged fork. It may change in review; re-apply it on each Git for Windows release until it lands upstream.
- Need a Windows 11 24H2+ VM or machine to develop and test.
- Fixes bash only. No Python SDK, 24H2+ only and the always-on telemetry still apply.

Recommendation:
- Stay on separate accounts until #403 / #148 merge and a Git for Windows release ships them.
- For evidence sooner: on a 24H2 VM, run `wxc-exec.exe` with our own #148 build and a portable Git; exercise the git workflow and a Claude Code session. Define it with `/experiment` before writing engine code.

## Re-check

- Re-check #403 / #148 merge state and the next Git for Windows release notes for "AppContainer".

## Rework decisions (2026-11-27)

Goal: rework the whole project onto MXC's ProcessContainer backend, on branch `mxc` (from `user-per-sbx`).

- Bundle a private portable Git for Windows with `msys-2.0.dll` built from git-for-windows/msys2-runtime#148. Keep `git-bash` as the default shell.
- Develop and test on a Windows 11 24H2+ machine. Dev machine since 2026-12-01: 26H2 build 26300.9974, above the ProcessContainer minimum (26300.9550).
- Rewrite the project in C# with the official .NET SDK (`Microsoft.Mxc.Sdk`), decided 2026-12-01; see Language choice. Replaces the earlier plan to stay in Python with `ctypes`.
  - Launch with `SpawnStdio.Inherit`, so the sandbox shell takes over the caller's console like today.
- Order: spike (`/experiment` on the VM) → `/pre-spec-analysis` → rewrite spec and architecture → `/implement`.
- Spike covers: inherit console with the Claude Code TUI (colours, resize, Ctrl+C), `pwsh`, our #148 bash build, git workflow (`init` / `add` / `status` / `fetch`), proxy round trip, network presets.
- Keep the black-box system tests (`tests/system`) in Python. They check the rewrite against the installed tool.

## Language choice: C# (decided 2026-12-01)

Chosen: C#. Easier for the owner to review, and teammates can review it too. Comparison kept below for the record.

Checked 2026-11-27:
- Both official SDKs support attaching to the caller's console for ProcessContainer: .NET `SpawnWithExtendedOptions` + `SpawnStdio.Inherit`; Rust `spawn_with_extended_options` + `SpawnStdio::Inherit`.
- The .NET SDK binds to MXC's C API (`mxc_ffi.dll`); Microsoft maintains that binding.
- Terminal.Gui v2 is stable (v2.6.0, 2026-11-21). ratatui is 0.x (0.30.2, 2026-06-19).

| factor | Rust | C# |
|---|---|---|
| MXC SDK | native; the SDK is written in Rust, so new features likely land here first (inferred) | official; wraps the same C API; has attach-to-console |
| TUI library | ratatui: redraws the whole screen each frame (immediate mode); forms, text inputs and dialogs need add-on crates or our own code | Terminal.Gui v2: ready-made widgets, dialogs and wizards (retained mode), close to Textual |
| Distribution | one small exe, no runtime | self-contained single file (size not measured); NativeAOT support in the MXC SDK and Terminal.Gui not verified |
| Windows APIs | `windows-rs` | CsWin32 |
| Proxy | tokio / hyper | sockets / Kestrel, async/await |
| Reuse from saife | code can be lifted directly (MIT) | ideas only |
| Maintenance and review | needs Rust skills | likely matches the company's main language (inferred, not checked) |
| Build prerequisites | Rust toolchain + MSVC build tools | .NET SDK |

Leaning: C#. It optimises for maintainers, the closest TUI port and an official SDK. It gives up saife's code, a smaller binary and possibly earlier MXC features. Confidence medium. Rust wins if the team has Rust people or we want to fork saife's proxy and VM harness wholesale.

Maintainers (answered 2026-11-27): mostly the project owner plus coding agents. Team skills drop out as a factor; the owner's review becomes the oversight.

Settle with:
- Pick Rust if the owner reviews Rust comfortably (saife reuse, single exe, native SDK); otherwise pick C#. Code the reviewer can't read well is weak oversight.
- Spike: both launchers attaching to the console with the Claude Code TUI and our bash build.
- Spike: binary size and startup time of a C# NativeAOT build that uses the MXC SDK and Terminal.Gui, if AOT works at all.

Take from [saife](https://github.com/GandalfIX/saife) (MIT; solo 0.x project, so ideas only, not a dependency):
- Proxy-probe guardrail (ADR-0004): pass a session only if something inside the container reached the proxy and authenticated.
- Per-session log of the isolation tier MXC actually applied.
- Threat-model comparison of AppContainer vs separate-account isolation (`docs/design/comparison-agent-win-sandbox.md`).
