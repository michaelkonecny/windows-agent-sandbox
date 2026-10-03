# Implementation Notes — one local account per sandbox

Deviations from `plan.md` and the spec, and follow-ups noticed while implementing phase 6.

## Deviations

- Legacy records — the plan said no migration. Records from the shared-account model still load (`account` empty, `legacy` true, workspace root `C:\Users\sbx-user`): `start` refuses them with a message to re-register, `unregister` and `uninstall` clean them up, and `uninstall_cleanup` also removes a leftover `sbx-user` with its runner grants. Needed so a dev machine with old sandboxes (and the system suite's wipe) can get to a clean state; no automatic conversion.
- Credentials file — one DPAPI blob holding `{account: password}`; the old single-pair format reads as one entry. Written by the elevated helper at register.
- `delete_sandbox_account` refuses to touch an account without sbx's marker (logs, returns) — the spec only says leftovers with the marker are replaced; this keeps unregister/uninstall from ever deleting someone else's `sbx-<x>` account.
- Name rule messages end with ` — choose another with --name` (`identity.NAME_HINT`); `Engine.name_problem` strips it for the TUI.
- `setup_test_env` (integration shortcut) now creates the group, its runner grants and one sandbox account; integration tests delete the account with `unregister_sandbox`.
- System test 130 now runs just before 80 (it uninstalls and reinstalls, which drops the session-scoped sandboxes 81–141 use).
- Fixed on the way: `winapi.get_token_restricted_sids` read past the buffer for an empty list.
- Found by the first full system run (2026-10-02), each fixed in its own commit:
  - The shell's children got a default DACL the proxy (host user) couldn't open, so every cmd/PowerShell connection was denied as "no policy" — children now get the shell's DACL (spec updated).
  - Profile deletion right after a session hit a sharing violation and left the folder; each re-register then got a new suffixed profile (`.VM-UNSENSITIVE.NNN`) — now retried for up to 30 s, then the folder removed.
  - A leftover account's bind links weren't taken down before the account was replaced.
  - A runner dying before connecting made `start` wait, or hang closing pipes with connects pending — now fails fast.
- Found by the second full run (6 failed / 132 passed), each fixed in its own commit:
  - Schannel checks revocation from `lsass`, outside any sandbox's Job Object, so the proxy refused it as "no policy". Your call: plain-HTTP GET to the CA hosts passes for any caller outside every job; every session now registers with the proxy (`none` included, policy none) so sandbox processes can't pass as outside callers. Spec updated.
  - WinINet's cache stays open briefly after logoff; the profile folder survived — its removal is now retried too.
  - TUI: keys typed between Enter and the start worker were lost (`echo` arrived as `ho`) — collection now starts at the Enter.
  - Tests only: 77 checks the shell with `whoami` (the host can't open its token), 138's pattern, 141's `net user` password (over 14 characters it prompts Y/N and hangs).
- Verification (2026-10-03): rerun of the affected tests plus the 74–80 chain — all pass (138 after a second pattern fix). The rest of the suite passed in the second full run.

## Follow-ups

- Runner log — `C:\Users\Public\sbx-runner.log` sits in a folder `sbx-users` may not create files in (system-dir lock); a runner writes it only if the file already exists. One log shared by every sandbox account. A per-account log (in the profile) or a host-created file would be cleaner.
- Orphaned proxy — a proxy whose PID file is gone (here: deleted by the system suite's wipe while an old proxy still ran) keeps the fixed port 47480; new proxies can't bind, and every start then fails with "proxy failed to start within 5 seconds". Sessions killed without deregistering also keep a proxy from ever idling out. `stop_proxy` (uninstall) could fall back to terminating the port's listener when it's an `sbx _proxy` process.
- Cygwin process DACLs — processes the Cygwin runtime creates (bash, sleep, MSYS tools like `/usr/bin/ssh`) carry Cygwin's own DACLs, which the unelevated host can't open. Stop and status work through the Job Object, but the proxy can't attribute connections from MSYS-runtime programs (native ones like git and curl are fine). System test 77 uses cmd for owner/elevation checks because of this.
- Locked profile folders — after the clean-up on 2026-10-02, `C:\Users\sbx-user`, `sbx-piped-7696` (two) and `sbx-sbxsys-c.VM-UNSENSITIVE.010` couldn't be removed (in use); likely gone after a reboot.
- Phase 3 (managed-machine policy check) is still to be run by you; a failure there means revisiting this work.
- Python 3.13+ owner-only temp dirs — pytest's `tmp_path` grants only `OWNER RIGHTS`; files an elevated helper writes there are unreadable to the unelevated test. Tests that hand such paths to elevated ops use a plainly created temp folder instead.
