# Issue draft — git-for-windows/msys2-runtime

Title: Pseudo console silently disabled in an AppContainer: `setup_pseudoconsole()` gives up when `HKCU\Console` is unreadable

---

## Summary

Inside an AppContainer (here: a process container of Microsoft's [MXC](https://github.com/microsoft/mxc) sandbox, supported since #148), native (non-Cygwin) console programs started from bash on a Cygwin pty never get a pseudo console. They get the pty's pipes instead: plain output works, but anything that needs a console — full-screen programs, `[Console]::IsOutputRedirected` checks, interactive CLIs that want raw mode — hangs or misbehaves.

The cause is the first check in `fhandler_pty_slave::setup_pseudoconsole()`:

```cpp
  /* If the legacy console mode is enabled, pseudo console seems
     not to work as expected. To determine console mode, registry
     key ForceV2 in HKEY_CURRENT_USER\Console is checked. */
  reg_key reg (HKEY_CURRENT_USER, KEY_READ, L"Console", NULL);
  if (reg.error ())
    return false;
```

An AppContainer is denied read access to `HKEY_CURRENT_USER\Console`, so `reg.error ()` is set and pseudo console support is turned off — silently, without the `termios_printf` the `ForceV2 == 0` branch emits.

## Why the key is read

Only to check `ForceV2`: 0 means the user ticked "Use legacy console", a mode in which pseudo console "seems not to work as expected" (comment above; the check dates from the 2020 pseudo console work). A missing `ForceV2` already counts as 1 (`reg.get_dword (L"ForceV2", 1)`), i.e. the modern console. Nothing else from the key is used. An unreadable key is the one case where the code gives up instead of assuming the default.

## Environment

- Git for Windows v2.98.0-rc0.windows.1 (PortableGit), `uname -r` = `3.6.12-2fa60dfe.x86_64`.
- Windows 11 26H2, build 26300; MXC ProcessContainer (an AppContainer with its own package SID).
- bash runs on a Cygwin pty created inside the container by a small `forkpty()` helper; the helper relays the pty over pipes to the host console.
- `HKCU\Console\ForceV2` = 1 on the host.

## Reproduce

In bash on a Cygwin pty, inside the AppContainer:

```sh
$ reg query 'HKCU\Console' //v ForceV2
ERROR: Access is denied.
$ powershell -NoProfile -c '"out=" + [Console]::IsOutputRedirected + " in=" + [Console]::IsInputRedirected'
out=True in=True
$ ./some-full-screen-console-app.exe      # e.g. any Terminal.Gui / curses-style program: draws nothing, hangs until Ctrl+C
```

Ruled out:

- `CreatePseudoConsole()` works inside the container (returns `S_OK` when called directly).
- The terminal answers `CSI 6n` (the `term_has_pcon_cap()` probe): a cursor position report arrives in about 100 ms.
- `MSYS=enable_pcon` changes nothing; `winpty` fails in the container ("agent died").

Confirmation: after granting `ALL APPLICATION PACKAGES` read access to `HKCU\Console` on the host — and changing nothing else — the same programs get a pseudo console: `IsOutputRedirected` is False, and a full-screen program draws at the terminal's size, follows resizes and exits cleanly.

## Proposed fix

Treat an unreadable key like a missing `ForceV2` value — the default, non-legacy console mode:

```cpp
  reg_key reg (HKEY_CURRENT_USER, KEY_READ, L"Console", NULL);
  if (!reg.error () && reg.get_dword (L"ForceV2", 1) == 0)
```

A machine with the legacy console enabled keeps its readable `ForceV2 = 0` and the existing behaviour. Pull request: (link once opened).

## Open questions

- Whether pseudo console still misbehaves under the legacy console on current Windows — Microsoft's ConPTY documentation doesn't mention it; ConPTY starts its own console host. Not needed for this fix, which keeps the check.
- Whether other code paths read `HKCU` keys an AppContainer can't open; we found only this one affecting pseudo console.
