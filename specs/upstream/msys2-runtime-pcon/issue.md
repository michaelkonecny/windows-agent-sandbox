# Issue draft — git-for-windows/msys2-runtime

Title: Pseudo console silently disabled in an AppContainer: `setup_pseudoconsole()` gives up when `HKCU\Console` is unreadable

---

## Summary

Inside an AppContainer (here: an MXC process container ([MXC](https://github.com/microsoft/mxc)). supported since PR #148), native (non-Cygwin) console programs started from bash on a Cygwin pty never get a pseudo console.

The cause is a check in `fhandler_pty_slave::setup_pseudoconsole()`:

```cpp
  /* If the legacy console mode is enabled, pseudo console seems
     not to work as expected. To determine console mode, registry
     key ForceV2 in HKEY_CURRENT_USER\Console is checked. */
  reg_key reg (HKEY_CURRENT_USER, KEY_READ, L"Console", NULL);
  if (reg.error ())
    return false;
```

Unless explicitely permitted, an MXC process container is denied read access to `HKEY_CURRENT_USER\Console`, so `reg.error ()` evaluates to true and pseudo console support is turned off — silently.

## Why the key is read

The key is read to check `ForceV2`: 0 means the user selected "Use legacy console" in their conhost settings (a feature that's been deprecated since December 2023). Pseudo console "seems not to work as expected" in this mode and is thus disabled when the setting is active.

## Environment

- Git for Windows v2.98.0-rc0.windows.1 (PortableGit), `uname -r` = `3.6.12-2fa60dfe.x86_64`.
- Windows 11 26H2, build 26300; MXC ProcessContainer (an AppContainer with its own package SID).
- MXC v1.2.0 (`wxc-exec.exe` from the release's `mxc-release-binaries.zip`, folder `x64`).
- `HKCU\Console\ForceV2` = 1 on the host.

## Reproduce

Needs: Windows 11 with MXC support (see MXC's [OS version table](https://github.com/microsoft/mxc/blob/main/docs/backends/process-container/os-version-support.md)), [MXC v1.2.0](https://github.com/microsoft/mxc/releases/tag/v1.2.0)'s `wxc-exec.exe`, and PortableGit v2.98.0-rc0 unpacked to `C:\PortableGit` with its `post-install.bat` run once.

mintty itself can't be used for this: it crashes during startup inside an MXC container (an access violation in `msys-2.0.dll`, a separate problem). So the repro uses a minimal stand-in that does what mintty does here — run a command on a Cygwin pty and answer the terminal's cursor position query (`CSI 6n`, which `term_has_pcon_cap()` waits for):

<details><summary><code>pty-run.c</code></summary>

```c
/* pty-run: run a command on a fresh Cygwin pty and copy its output to stdout.
 * Answers cursor position queries (ESC [ 6 n) like a terminal would: Cygwin
 * sends one before giving a native program a pseudo console, and skips the
 * pseudo console when no answer comes.
 *
 * Build (MSYS2 / Git for Windows SDK, MSYS shell):  gcc -o pty-run pty-run.c
 * Usage:  pty-run <program> [args...]
 */
#define _GNU_SOURCE /* memmem */
#include <pty.h>
#include <stdio.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

int main (int argc, char **argv)
{
  if (argc < 2)
    {
      fprintf (stderr, "usage: pty-run <program> [args...]\n");
      return 2;
    }
  int master;
  pid_t pid = forkpty (&master, NULL, NULL, NULL);
  if (pid < 0)
    {
      perror ("forkpty");
      return 1;
    }
  if (pid == 0)
    {
      execvp (argv[1], argv + 1);
      perror ("execvp");
      _exit (127);
    }
  char buf[4096];
  ssize_t n;
  while ((n = read (master, buf, sizeof buf)) > 0)
    {
      if (memmem (buf, n, "\033[6n", 4))
	write (master, "\033[1;1R", 6);
      fwrite (buf, 1, n, stdout);
      fflush (stdout);
    }
  int status;
  waitpid (pid, &status, 0);
  return WIFEXITED (status) ? WEXITSTATUS (status) : 1;
}
```

</details>

1. Build it in the Git for Windows SDK (`gcc -o pty-run pty-run.c`) and copy `pty-run.exe` to `C:\PortableGit\usr\bin`, next to the `msys-2.0.dll` under test.
2. Save as `policy.json` — the container may read the PortableGit folder and create windows (without `ui`, a forked process can't load `user32.dll`):

   ```json
   {
     "version": "1.0.0",
     "containment": "processcontainer",
     "ui": { "disable": false },
     "filesystem": { "readonlyPaths": ["C:\\PortableGit"] }
   }
   ```
3. Ask a native program whether its output is a console, inside the container and outside:

   ```
   wxc-exec.exe policy.json -- C:\PortableGit\usr\bin\pty-run.exe powershell.exe -NoProfile -Command "'out=' + [Console]::IsOutputRedirected"
   C:\PortableGit\usr\bin\pty-run.exe powershell.exe -NoProfile -Command "'out=' + [Console]::IsOutputRedirected"
   ```

Results (Windows 11 26H2, build 26300):

| `msys-2.0.dll` | in the MXC container | without a container |
| --- | --- | --- |
| stock v2.98.0-rc0 (`3.6.12-2fa60dfe`) | `out=True` — pipes, no pseudo console | `out=False` |
| with the proposed fix | `out=False` | `out=False` |

With `out=True`, full-screen console programs started from bash draw nothing and hang until Ctrl+C.

Ruled out:

- `CreatePseudoConsole()` works inside the container (returns `S_OK` when called directly).
- `MSYS=enable_pcon` changes nothing; `winpty` fails in the container ("agent died").

Confirmation without a code change: after granting `ALL APPLICATION PACKAGES` read access to `HKCU\Console` on the host — and changing nothing else — stock rc0 gives native programs a pseudo console in the container, and a full-screen program draws at the terminal's size, follows resizes and exits cleanly.

## Proposed fix

Pseudo console should work when the registry key is unreadable - we should assume modern console in that case.

## Open questions

- Whether pseudo console still misbehaves under the legacy console on current Windows — Microsoft's ConPTY documentation doesn't mention it; ConPTY starts its own console host. Not needed for this fix, but perhaps the reg key check could be removed altogether.
- Whether other code paths read `HKCU` keys an AppContainer can't open; I found only this one affecting pseudo console.
