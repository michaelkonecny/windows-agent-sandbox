"""Build ptybridge.exe with MSYS2's gcc (MSYSTEM=MSYS, so it links against msys-2.0.dll).

Usage: python tools/build_ptybridge.py [--msys2 C:\\msys64] [--out artifacts/ptybridge/ptybridge.exe]

At run time ptybridge uses the Git bundle's patched msys-2.0.dll (same ABI as MSYS2's runtime).
"""

import argparse
import os
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
SOURCE = REPO / "src" / "ptybridge" / "ptybridge.c"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--msys2", default=r"C:\msys64", help="MSYS2 root (default C:\\msys64)")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "ptybridge" / "ptybridge.exe"))
    args = ap.parse_args()

    bash = Path(args.msys2) / "usr" / "bin" / "bash.exe"
    if not bash.exists():
        print(f"error: MSYS2 bash not found at {bash}", file=sys.stderr)
        return 1
    out = Path(args.out).resolve()
    out.parent.mkdir(parents=True, exist_ok=True)

    env = dict(os.environ, MSYSTEM="MSYS", CHERE_INVOKING="1")
    src = SOURCE.as_posix()
    dst = out.as_posix()
    cmd = f"gcc -O2 -Wall -o \"$(cygpath -u '{dst}')\" \"$(cygpath -u '{src}')\""
    print(f"building {out} with {bash}", flush=True)
    r = subprocess.run([str(bash), "-lc", cmd], env=env)
    if r.returncode != 0:
        print(f"error: gcc failed with exit code {r.returncode}", file=sys.stderr)
        return r.returncode
    print(f"built {out} ({out.stat().st_size} bytes)", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
