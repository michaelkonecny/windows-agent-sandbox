# ptybridge

Runs bash on a Cygwin pseudo-terminal inside the container (git-bash sessions): Cygwin programs on a Windows console hang in an MXC container.

- Build: `python tools/build_ptybridge.py` — MSYS2 (`MSYSTEM=MSYS`) gcc, output `artifacts/ptybridge/ptybridge.exe`.
- Ships in the Git bundle's `usr\bin`, next to the patched `msys-2.0.dll` it runs against.
- Protocol: raw VT both ways over stdin/stdout; `ESC ] 777 ; rows ; cols BEL` on stdin sets the pty size and is stripped. Exit code = the child's.
- Stdin EOF doesn't end the child: piped scripts end with `exit`.
