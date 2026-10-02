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

## Follow-ups

- Runner log — `C:\Users\Public\sbx-runner.log` sits in a folder `sbx-users` may not create files in (system-dir lock); a runner writes it only if the file already exists. One log shared by every sandbox account. A per-account log (in the profile) or a host-created file would be cleaner.
- Runner crash vs host wait — while the WinINet bug crashed the runner (heap corruption), the host side of `start_sandbox` waited far beyond its pipe-connect timeout. Worth a look: a runner that dies before connecting should fail the start promptly.
- Phase 3 (managed-machine policy check) is still to be run by you; a failure there means revisiting this work.
- Python 3.13+ owner-only temp dirs — pytest's `tmp_path` grants only `OWNER RIGHTS`; files an elevated helper writes there are unreadable to the unelevated test. Tests that hand such paths to elevated ops use a plainly created temp folder instead.
