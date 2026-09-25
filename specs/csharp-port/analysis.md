# C# port — Pre-spec analysis

Research date: 2026-09-25, against `main` at `ba0d512`.

## Problem

Everything is Python: engine, CLI, unit/integration tests, system tests, and the TUI as specced (Textual). Goal: port all of it to C#, system tests included. This doc sizes the work, lists what doesn't map 1:1, and names the decisions a spec must pin.

## Scope as it stands

| part | Python lines (wc -l) | port difficulty | main reason |
|---|---|---|---|
| [sbx/winapi.py](../../sbx/winapi.py) | 2,037 | medium, mechanical | ctypes bindings → P/Invoke; CsWin32 can generate most |
| [sbx/process.py](../../sbx/process.py) | 498 | medium | ConPTY, pipes, Job Objects, threaded I/O relay; console-input and encoding behaviour must match |
| [sbx/proxy.py](../../sbx/proxy.py) | 392 | low | asyncio → `TcpListener` + async/await |
| [sbx/cli.py](../../sbx/cli.py) | 314 | low | click → System.CommandLine or hand-rolled |
| engine, config, store, identity, mounts, tokens, network, elevation, errors | ~1,430 total | low | orchestration + JSON |
| unit/integration tests ([tests/](../../tests/), top level) | ~2,150 | medium | `mock.patch` has no C# equivalent — see Mocking seams |
| system tests ([tests/system/](../../tests/system/)) | ~1,690 | medium | pytest fixture/ordering/parametrize machinery + own ctypes host code |
| TUI | 0 (spec only: [specs/tui/spec.md](../tui/spec.md)) | unknown | framework choice — see TUI framework |
| poc scripts ([poc/](../../poc/)) | ~1,175 | n/a | spikes; see Open questions |

Not yet implemented, specced 2026-09-25: sessions and start reconciliation ([architecture.md](../architecture.md), Status line). Porting before building them avoids writing them twice.

## Relevant code & prior art

Python-coupled spots (must be redesigned, not transliterated):

- [sbx/process.py:98](../../sbx/process.py#L98), [sbx/process.py:108](../../sbx/process.py#L108) — runner re-invoked as `"<sys.executable>" -m sbx _run …`, cwd = package root so `-m sbx` resolves.
- [sbx/elevation.py:38](../../sbx/elevation.py#L38) — elevation helper = `python -m sbx _elevate` via `ShellExecuteEx runas`.
- [sbx/network.py:114](../../sbx/network.py#L114) — proxy = `python -m sbx _proxy`.
- [sbx/identity.py:90](../../sbx/identity.py#L90) — runner access grant: `sbx-user` gets read+execute on the whole Python install (`sys.base_prefix`) and the repo. With an exe this shrinks to the exe's directory — less readable surface for the sandbox user.
- [sbx/store.py:144](../../sbx/store.py#L144) — `msvcrt.locking` byte-range lock → `FileStream` with `FileShare.None` or `LockFileEx`.
- [sbx/proxy.py:108](../../sbx/proxy.py#L108) — `ProxyServer`, asyncio streams, idle watchdog.
- [tests/system/syshelp.py:26](../../tests/system/syshelp.py#L26), [tests/system/syshelp.py:43](../../tests/system/syshelp.py#L43) — system tests drive `python -m sbx`.
- [tests/system/console.py](../../tests/system/console.py), [tests/system/hostwin.py](../../tests/system/hostwin.py) — test-side ctypes (ConPTY host, Job Object PIDs, firewall/ACL queries). Deliberately never import `sbx`.
- [tests/system/conftest.py](../../tests/system/conftest.py) — opt-in gate (`SBX_SYSTEM_TESTS=1`), de-elevation via one-shot `schtasks` relaunch, session-wide install fixture, number-ordered tests with 80 (uninstall) last, `shell × via` parametrization.

Spec text naming Python (must change):

- [specs/spec.md](../spec.md) — "Interface: Python library API + CLI"; install step granting read+execute "on the Python installation and the sbx package"; tech list "Python — engine library, CLI, and TUI"; "never a Python traceback".
- [specs/architecture.md](../architecture.md) — Runtimes (every role "Python"), Contracts (Python signatures, frozen dataclasses), Logging (`logging` module), Units (`pathlib.Path`), Resolved decisions (asyncio, `msvcrt.locking`, Textual, pip packaging).
- [specs/tests.md](../tests.md) — test 100 types `python -m sbx`; test 125 "not a Python traceback"; integration-test notes on granting `sbx-user` read on the Python dir.

## Constraints & invariants

- Keep behaviour identical — the product spec (minus the Python mentions above) doesn't change. System tests are the oracle for that.
- Keep the process topology — engine CLI, runner as `sbx-user`, proxy, elevation helper, shell. Forced by `CreateProcessAsUser` needing the `sbx-user` logon session, not by Python.
- Keep test-side interop independent of product interop — system tests must not share the product's winapi code, or a shared bug passes both sides.
- Non-issue, checked: the spec's "no Windows-native TLS inside a sandbox" (.NET `HttpClient` fails under RestrictedSids) doesn't bite — only host-side engine and proxy open connections, never under a restricted token.

## Findings by area

### Interop

- CsWin32 (Microsoft source generator emitting P/Invoke from Win32 metadata) covers most calls: advapi32, kernel32, netapi32, crypt32, shell32, userenv, iphlpapi.
- Bind Link (`bindfltapi.dll`: `BfSetupFilter`, `BfRemoveMapping`) — unverified whether it's in win32metadata. Assume hand-written `[LibraryImport]`.
- ctypes `int` handles → `SafeHandle` subclasses; replaces the Python "always context-managed or closed" rule with the type system.

### Mocking seams

- Unit tests patch module functions at runtime (`mock.patch("sbx.engine.run_elevated")`, `sbx.process.resolve_shell`, `shutil.which`) — 38 patch sites across `test_cli`, `test_engine`, `test_network`, `test_proxy`.
- C# needs explicit seams: interfaces or injected delegates for elevation, runner launch, shell lookup, proxy control.
- Conflicts with architecture principle "No abstraction without a second consumer" unless a test double counts as the second consumer.

### TUI framework

| library | model | maturity | headless flow tests | screenshot compare |
|---|---|---|---|---|
| Terminal.Gui v2 | widget tree, single event loop — closest to Textual | stable 2.5.0 (2026-09-03); largest .NET TUI | fake driver; history of lifecycle bugs (#2674, #3947) | none built in found; diff the fake driver's screen buffer as text |
| Consolonia | Avalonia (XAML .NET UI framework) rendered to the terminal | younger | likely via Avalonia headless platform — inferred, not documented for Consolonia | unknown |
| SharpConsoleUI | overlapping windows on Spectre.Console | young, niche | unknown | unknown |
| Spectre.Console | rich output, prompts, live displays | mature | test console | no — not a fullscreen app framework; ruled out for the TUI, fine for CLI output |

- Unknown: an equivalent of Textual's `App.suspend()` (hand the terminal to the shell, resume on exit). Likely workaround: shut the app down, run the session, re-init and restore from state. Unverified.
- Unknown: "Waiting for admin approval…" overlay while a worker blocks on UAC — should work via `Application.Invoke()`; untested.

### System tests

- pytest features in use and C# mappings:

| pytest feature | where used | xUnit v3 | NUnit |
|---|---|---|---|
| session fixture (install once, uninstall at end) | conftest | `[assembly: AssemblyFixture]` (new in v3) | `[SetUpFixture]` |
| run in test-number order, 80 last | conftest collection hook | custom `ITestCaseOrderer` or Xunit.Extensions.Ordering | `[Order]` |
| parametrize `shell × via` | conftest | `[Theory]` + `MemberData` | `[TestCaseSource]` |
| skip all unless env var set | conftest | dynamic skip (`Assert.Skip`) | `Assert.Ignore` / `[Explicit]` |
| relaunch unprivileged via `schtasks` | conftest | plain C#, framework-independent | same |

- `console.py` / `hostwin.py` → a test-only interop project, separate from the product's.
- Test numbers in [specs/tests.md](../tests.md) are pytest names (`test_<n>_…`); keep them in C# test names so the spec cross-references survive.

### Packaging

- Self-contained single-file exe vs NativeAOT (ahead-of-time native compile). AOT: faster start — matters, since runner, proxy and elevation helper each relaunch the binary; costs source-generated JSON and trimming-safe code.
- Target .NET 10 (LTS, supported to 2028-11-14).

## Options considered

### Option A — Big bang, system tests last

- Port product to C# while Python system tests stay as the oracle (only `syshelp.py` changes to call `sbx.exe`). Then port system tests; run both suites against the C# exe until they agree; delete Python.
- Pros: a regression net exists the whole time; the ported system tests are validated against a known-good suite.
- Cons: Python and C# system tests coexist for a while.

### Option B — Big bang, everything at once

- Port product and all tests in parallel.
- Pros: shortest calendar time, no mixed-language period.
- Cons: nothing independent checks the port — a ported test and ported code can share a misreading.

### Option C — Strangler, module by module

- Replace modules one at a time behind the existing process boundaries (e.g. proxy first — it's a separate process with a TCP contract).
- Pros: small steps.
- Cons: only the process boundaries (proxy, runner, elevation helper) are natural seams; in-process modules can't mix languages cheaply. Degenerates into A after the proxy.

## Open questions for the user

- [ ] Order vs pending work — port before implementing sessions/start reconciliation (write once) or after (port a finished Python baseline)?
- [ ] Freeze Python during the port? Or keep shipping Python features and chase them?
- [ ] TUI framework — Terminal.Gui v2 subject to a spike (suspend/resume, headless screen-buffer test, UAC overlay), or evaluate Consolonia too?
- [ ] Test framework — xUnit v3 or NUnit? NUnit maps the system-test harness more directly (ordering, setup fixture); xUnit v3 is the more common .NET default.
- [ ] Mocking seams — accept interfaces/delegates for test doubles as an exception to "No abstraction without a second consumer"?
- [ ] Packaging — self-contained single-file or NativeAOT?
- [ ] CLI parsing — System.CommandLine or hand-rolled?
- [ ] poc/ scripts — port, keep as Python, or delete? `poc3_bindlink_reboot.py` backs a still-open decision (bind-link liveness).
- [ ] Repo layout — C# in this repo replacing Python, or alongside until cut-over?

## Recommendation

Option A. Python system tests are the only independent check that the port behaves identically; porting them last and running both suites side by side keeps that check alive. Spike Terminal.Gui v2 before the spec commits to it — suspend/resume is the one requirement with no confirmed answer.

## Sources

- [Terminal.Gui releases](https://github.com/tui-cs/Terminal.Gui/releases), [Terminal.Gui v2 docs](https://tui-cs.github.io/Terminal.Gui/docs/index), [FakeDriver issue #2674](https://github.com/tui-cs/Terminal.Gui/issues/2674), [v2fake issue #3947](https://github.com/gui-cs/Terminal.Gui/issues/3947)
- [Consolonia](https://github.com/Consolonia/Consolonia), [Avalonia headless xUnit](https://docs.avaloniaui.net/docs/testing/headless-xunit)
- [CsWin32](https://github.com/microsoft/cswin32), [win32metadata](https://github.com/microsoft/win32metadata), [bindfltapi exports](https://www.jesusninoc.com/dll/bindfltapi/)
- [.NET support policy](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support), [xUnit v3 what's new](https://xunit.net/docs/getting-started/v3/whats-new), [xUnit AssemblyFixtureAttribute](https://github.com/xunit/xunit/blob/main/src/xunit.v3.core/AssemblyFixtureAttribute.cs)
