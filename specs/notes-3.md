# Implementation notes — iteration 02-accounts

Deviations from `specs/plan.md` and things found along the way.
Earlier iterations' notes are in `notes-1.md` and `notes-2.md`.

## Start here

The iteration shipped: every sandbox runs as its own local account, and
the synthetic-SID mechanism is gone. git-bash stopped being a special
case — it now starts under the same arrangement as `cmd` and gets the
same isolation, which is what the iteration existed to fix.

Suite: 261 passed, 2 skipped, 2 xfailed. The two xfails are the ones
inherited from `notes-2.md` (Ctrl+C, system paths writable), unchanged.

Read in this order:

- The WFP backstop — wired up, and what hid it working.
- Two things found, not planned for — one a data-loss bug, one a spec
  promise nothing implemented. Both are fixed.
- Deviations from the plan — five, each small.
- Open decisions — one that needs your call.

## Two things found, not planned for

### Deleting a leftover profile deleted the project

The worst bug in the iteration, and the reason the reclaim path moved
modules.

- Symptom: creating a sandbox over one a failed destroy had left behind
  emptied the project directory. Caught by the new system scenario for
  a reclaimed account, which lost its own project and then could not
  find its config.
- Cause: `DeleteProfileW` deletes the profile directory **recursively**,
  and a leftover sandbox's bind links are still mapped inside that
  profile. Deleting the account before its mounts sent that delete
  straight through the links into the backing files.
- The old design could not hit this: mounts lived under the shared
  `sbx-user`'s profile, which destroy never deleted. Per-sandbox accounts
  make the profile something we routinely delete, so the hazard is new
  and structural rather than incidental.
- Fix: mounts always come off before the account. `Engine._remove_sandbox`
  is the single place that pairs them, used by create's reclaim, by
  destroy and by the uninstall sweep. `identity.create_account` now
  refuses an account that already exists rather than reclaiming it — it
  cannot know what is mapped inside a profile, and `identity` must not
  depend on `mounts`.
- Guarded by `test_a_leftover_account_is_reclaimed_mounts_first` (asserts
  the order of the elevated calls) and the system scenario that found it.
- Related, and deliberately conservative: `mounts.destroy` rmdirs its
  target directories rather than rmtree-ing the workspace, for the same
  reason. A recursive delete through a bind link that failed to come off
  would take the backing files.

### `~` did not point at the mounts

- Symptom: `%USERPROFILE%\probe.txt` was denied from inside a sandbox,
  and git-bash's `~` was the *host* user's home.
- Cause: the sandbox inherits the host process's environment, so
  `USERPROFILE`, `HOME`, `HOMEDRIVE` and `HOMEPATH` all still named the
  host user. `notes-2.md` saw the symptom — bash reporting
  `/c/Users/User/.bashrc: Permission denied` — and filed it under the
  open question about environment inheritance.
- Why it is not that open question: the spec's mount semantics say a
  target "resolves to `C:\Users\sbx-<name>\repo`, so the shell reaches it
  as `~/repo`". With the host's home inherited, `~/repo` does not exist.
  The promise is unimplementable without setting these four, so setting
  them is implementation, not a change of policy.
- `TEMP` is deliberately left alone. It points outside every mount, which
  is what the Mount boundary system scenario relies on. Whether the
  sandbox should get a writable temp of its own is still open.
- Everything else about environment inheritance is unchanged and still
  open.

## Deviations from the plan

- Step 2 widened slightly — `install_user`/`uninstall_user` had to go
  when the credential store became per-sandbox, so their callers
  (`engine.install`, the elevation op) moved to `create_sandbox_group` in
  step 2 rather than step 5. Leaving them importing a deleted function
  was not an option.
- Step 3 touched the mount tests: `test_mounts` checked its ACE by
  impersonating a synthetic-SID token, which step 3 removed. They read
  the backing path's DACL instead, via a new `winapi.path_dacl_sids` —
  which is what the ACE was always about, and what step 4's tests then
  built on.
- `get_token_restricted_sids` needed fixing to return nothing. With an
  empty list the buffer holds the count alone, too small for the
  `TOKEN_GROUPS` struct, so it raised `ValueError`. The empty list is now
  the ordinary case.
- Profile deletion waits. A logon leaves the profile hive loaded for a
  few seconds after the process exits, and `DeleteProfileW` fails with a
  sharing violation until it unloads. Waiting it out beats warning past
  it: a profile directory left at `C:\Users\sbx-<name>` makes the next
  logon for that name divert to `sbx-<name>.<COMPUTERNAME>`, silently,
  taking the mounts with it.
- The sandbox home lives in `identity`, not `mounts`: `process` needs
  it too, and `process → mounts` is not an edge the architecture has.
  `identity.account_home` serves both.

## Measurements

- Windows returns `ERROR_ALIAS_EXISTS` (1379) from `NetLocalGroupAdd`,
  not the documented `NERR_GroupExists` (2223). Both are accepted.
- The throwaway logon that materialises a profile costs about 0.4s, as
  `notes-2.md` predicted. Account creation and `DeleteProfileW` add more:
  the full suite went from ~3m30s to ~4m40s, and the system suite from
  ~80s to ~110s.
- A sandbox account creating named kernel objects — the thing Cygwin
  needs and a restricted token refused — now works, which is why git-bash
  starts. That is the measurement the whole iteration rests on and it is
  covered by
  `tests/test_process.py::test_git_bash_starts_with_the_same_isolation_as_any_other_shell`.

## Machine state, one time only

Pre-release records in the old `synthetic_sid` format raise `KeyError` on
read; the plan chose no migration. One such record existed on the dev
machine, along with a live bind link, orphaned synthetic-SID ACEs on its
backing path, the `sbx-user` account and 26 diverted
`sbx-user.<COMPUTERNAME>.NNN` profiles. All removed by hand, mounts
first. A full suite run now leaves no account or profile behind.

Worth knowing: until that record went, `sbx list` raised `KeyError:
'account'`. Anyone with an older store will see the same. Whether the
store should report an unreadable record rather than raising is a
question for whenever the format next changes.

## The WFP backstop, wired up after the fact

Layer 1 of the network design now exists at runtime. `sbx install` creates
the group and installs the rules against a fixed proxy port.

- The port had to stop being ephemeral first. `ProxyServer.start()` bound
  port 0 and read the result back out of `getsockname()`, so the allow
  rule would have stopped matching after any proxy restart — silently, in
  the direction that leaves every sandbox with no network while the rule
  still reads correctly. Default 8899, below where Windows' dynamic range
  starts (49152), so the OS can never hand it out.
- No netsh reservation. `add excludedportrange` only keeps a port out of
  *dynamic* allocation, which a port below the range already is, and
  neither mechanism stops a process that deliberately binds it.
- Per-sandbox ports were considered and rejected — see Proxy port in the
  spec. The proxy tells sandboxes apart by Job Object membership, not by
  the port a connection arrived on.
- Measured on a machine with internet: rules absent, a sandbox reaches
  `example.com`; rules present, it gets `WebException :: Unable to connect
  to the remote server`. So a group SID in the `-LocalUser` SDDL does
  match, which was the part worth checking rather than assuming.

### The test suite was disarming the backstop

Worth its own heading, because it hid the above for an hour.

- Symptom: a sandbox reached the internet with the rules apparently
  installed. They were not — the suite had removed them minutes earlier.
- Cause: the WFP tests installed and uninstalled under the *production*
  rule names. Running the suite on a machine where sbx was installed
  removed the backstop and left it removed. Harmless while nothing
  installed the rules; not harmless now.
- Fix: the WFP tests use rule names of their own, with a bystander rule as
  the regression guard.
- Second lesson, from the probe rather than the code: the first probe
  wrapped the request in `catch { 'BLOCKED' }`, which cannot tell a
  firewall block from PowerShell failing for its own reasons, and
  confidently reported three blocks that were not. Report the actual
  exception when measuring.

## Settled since

- `install_wfp_rules` takes its arguments. `plan.md` and
  `architecture.md` disagreed on the signature; the plan's
  `install_wfp_rules(group_sid, proxy_port)` is what shipped and what the
  architecture now records. Passing both keeps `network` a leaf over
  `winapi`: resolving the group's SID itself would mean depending on
  `identity`, and the port is the engine's to choose anyway. The engine
  gets the SID from `identity.sandbox_group_sid()`.

## Open decisions

- Whether a sandbox needs a writable temp directory of its own. `TEMP`
  still points into the host user's profile, which the sandbox cannot
  write. Tools that need scratch space will notice. Entangled with the
  older question about system paths being writable.

## Carried over, unchanged

Everything in `notes-2.md` Follow-ups except the git-bash hole, which this
iteration closed. The Ctrl+C and system-paths-writable xfails still fail
loudly if they ever start working.
