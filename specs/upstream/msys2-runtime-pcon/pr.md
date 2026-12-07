# Pull request draft — git-for-windows/msys2-runtime

Base: `main` (at `2fa60dfe`, the merge of #148). Head: branch `pcon-unreadable-console-key` — commit "Cygwin: pty: don't give up on pseudo console when HKCU\Console is unreadable" (`tools/runtime-patches/0001-*.patch` in sbx).

Title: Cygwin: pty: don't give up on pseudo console when HKCU\Console is unreadable

---

Fixes #(issue number).

`setup_pseudoconsole()` opens `HKEY_CURRENT_USER\Console` only to read `ForceV2`, which is 0 when the legacy console mode is enabled. When the key can't be opened at all, it returned false — silently disabling pseudo console.

In an AppContainer (e.g. an MXC process container, supported since #148), opening that key is denied. Every native console program started from a Cygwin pty then gets the pty's pipes instead of a pseudo console, and full-screen console programs hang.

This change treats an unreadable key like a missing `ForceV2` value: the default, non-legacy console mode. Machines with the legacy console enabled still have a readable `ForceV2 = 0` and keep today's behaviour.

Tested:

- Inside an MXC ProcessContainer (Windows 11 26H2, Git for Windows v2.98.0-rc0 with this patch, `HKCU\Console` unreadable): a full-screen console program started from bash on a Cygwin pty draws at the terminal size, shows typed keys, follows two resizes and exits back to the prompt. Without the patch it draws nothing and hangs, and `[Console]::IsOutputRedirected` is True.
- Same container, with the patch: line editing, Ctrl+C, colour, resize, `less`, and git (init, commit, branch, diff) still work in bash.
- Outside a container: unchanged (the key is readable there).

Before pushing:

- [ ] Add your sign-off: `git commit --amend -s` (the commit has none yet).
- [ ] Fork git-for-windows/msys2-runtime, push the branch, open the PR against `main`, and link the issue.
