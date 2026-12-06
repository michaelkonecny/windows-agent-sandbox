# Python → C# migration

Temporary. Delete this file together with the last Python file it lists.

Goal: carry what still applies from the Python sbx (account-per-sandbox design) into the C# MXC design (spec.md, architecture.md), then delete the Python.

Rules:
- Port behaviour and test cases, not code — the designs differ (MXC containers, no accounts, no elevation). Treat the Python as a reference for edge cases.
- Take the spec as the source of truth wherever the Python disagrees with it.
- Port each kept test case into the xUnit project named below; delete the Python test once its cases are ported or judged obsolete.
- Delete a Python file once its row is done. Delete `pyproject.toml`, `uv.lock` and `tests/conftest.py` with the last one.
- Generate Win32 calls with CsWin32 in Interop — never port `sbx/winapi.py`'s ctypes wrappers.
- Copy from `poc/` (gitignored) into the product tree; leave `poc/` in place as evidence.

## Product code (`sbx/`)

| Python file | C# destination (module) | take | drop |
| --- | --- | --- | --- |
| `proxy.py` | Proxy | SNI parsing (`parse_sni`), `CONNECT` and plain-HTTP `GET` request parsing, domain match (exact or subdomain), `ANTHROPIC_DOMAINS`, `CA_DOMAINS` (recheck the CA list — dated 2026-10-02); add `platform.claude.com` (spec, Network presets) | PID file, fixed port 47480, `ProxyControl` and policy registration, idle timeout, `run_proxy_main` |
| `config.py` | Config | parsing structure, scaffold | schema details — the spec changed them (`mode` default `ro`, `@profile/` targets, `environment`) |
| `cli.py` | SessionRunner, CLI | `encode_console_records` (console input events → VT bytes) and the console/pipe pumps → SessionRunner's VT relay; `PipedNewlines` only if piped stdin into ptybridge needs LF/CRLF → CR (check); command set → CLI per spec, CLI | `register`, `unregister`, click |
| `process.py` | Shells, SessionEnvironment | `resolve_shell` → Shells; `shell_env` → SessionEnvironment (check what still applies) | runner, named pipes, Job Objects, `RUNNER_*`, resize parsing (resize now goes host → ptybridge as `ESC ] 777 ; rows ; cols BEL`) |
| `engine.py` | Engine | start/stop/remove sequencing, as reference | registration flow |
| `errors.py` | Error policy | messages that still apply | the class hierarchy (architecture, Error policy) |
| `winapi.py` | Interop | the list on the Interop card, regenerated with CsWin32 | everything else |
| `store.py`, `mounts.py`, `identity.py`, `elevation.py`, `tokens.py`, `network.py`, `__init__.py`, `__main__.py` | — | — | all: registration store, bind links and ACL grants, accounts, UAC, tokens, firewall rules |
| `tui/*` | TUI | screens and flows as behaviour reference, once `specs/tui/spec.md` is reworked; `keys.py` (VT bytes for keys typed during a start) if type-ahead stays | Textual specifics |

## Unit tests (`tests/`)

| Python test | xUnit destination (`Sbx.Engine.Tests` unless noted) | take |
| --- | --- | --- |
| `test_proxy.py` | Proxy | SNI, `CONNECT`, `GET` parsing and domain-match cases; drop PID-file and registration cases |
| `test_config.py` | Config | cases still valid under the new schema |
| `test_cli_input_encoding.py` | SessionRunner | console input event → VT byte cases |
| `test_piped_input.py` | SessionRunner | only if `PipedNewlines` is kept |
| `test_resize_requests.py` | SessionRunner | the encoding side only (`ESC ] 777` format); in-band parsing moved to ptybridge |
| `test_cli.py` | CLI (`Sbx.Tests`) | argument, exit-code and one-line-error cases that still apply |
| `test_engine.py` | Engine | start-check and remove cases that still apply |
| `test_process.py` | Shells | shell-resolution cases; drop the rest |
| `test_store.py`, `test_mounts.py`, `test_identity.py`, `test_elevation*.py`, `test_tokens.py`, `test_network.py` | — | nothing; delete |
| `tests/tui/*` | TUI (`Sbx.Tests`) | the flow list in `test_tui_flows.py` as a checklist, once the TUI test approach is settled (architecture, Open decisions); drop the SVG snapshots and `fake_engine.py` (Textual-specific) |

## System tests (`tests/system/`) → `Sbx.SystemTests`

| Python file | take | drop |
| --- | --- | --- |
| `conftest.py` | opt-in gate (`SBX_SYSTEM_TESTS=1`), fixture projects, session-end uninstall, wiping sbx's data folder at start | de-elevation relaunch, UAC preconditions |
| `console.py` | ConPTY session the test types into (`ConsoleSession`) | ctypes structs (CsWin32 in the test project) |
| `syshelp.py` | CLI driver: run `sbx`, parse `list` / `status`, one-shot and live sessions | account, workspace and profile-path helpers |
| `probes.py` | per-shell probe snippets printing `PROBE <id> OK\|DENIED`; parse and VT-strip helpers | git-bash lookup under `C:\Program Files\Git` — use the Git bundle in the install folder |
| `hostwin.py` | `process_alive`, `parent_pids` (stop and console-close tests) | owner, elevation, Job Object, firewall, ACL and account queries |
| `test_sys_filesystem.py`, `test_sys_network.py`, `test_sys_process.py`, `test_sys_console.py`, `test_sys_lifecycle.py`, `test_sys_start.py` | cases as reference for the rewritten `tests.md` | test numbers (renumbered there) |
| `test_sys_tui.py` | after the TUI rework | — |
| `test_sys_accounts.py`, `setup_vm.py`, `README.md` | — | all |

## Other sources

| source | C# / native destination | take |
| --- | --- | --- |
| `poc/mxc-feasibility/launcher/RequestFactory.cs` | ContainerLauncher | `ContainerRequest` construction (filesystem, containment, UI, network, proxy ingress) |
| `poc/mxc-feasibility/launcher/PtyBridgeSession.cs`, `ConsoleModes.cs` | SessionRunner | VT relay with its two fixes (Notes on the SessionRunner card) |
| `poc/mxc-feasibility/launcher/JobBinding.cs`, `OptionParser.cs`, `JsonOut.cs` | — | nothing — the old proxy's job lookup and spike-only CLI |
| `poc/mxc-feasibility/ptybridge/ptybridge.c` | ptybridge | the source as is; build script for MSYS2 |
| `poc/mxc-spikes/narrow_enum.py` (`sibling_denies`) | ListingDenies | algorithm and its skips (junctions, default trees, `C:\ProgramData`) |
| `poc/poc*_bindlink*.py`, `poc/winapi.py` (tracked) | — | nothing; delete with the Python package |
