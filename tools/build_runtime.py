"""Build the Git bundle's msys-2.0.dll: git-for-windows/msys2-runtime at a pinned commit + tools/runtime-patches.

Usage: python tools/build_runtime.py [--msys2 C:\\msys64] [--src DIR] [--out DIR]

Needs MSYS2 with: msys2-devel base-devel autotools cocom diffutils gcc gettext-devel libiconv-devel make
mingw-w64-cross-crt mingw-w64-cross-gcc mingw-w64-cross-zlib perl zlib-devel xmlto docbook-xsl libzstd-devel.
Output: <out>/msys-2.0.dll and <out>/msys-runtime.json (its build record). Phases: fetch, patch, configure, make, install.
A clean build takes 10-20 minutes.
"""

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
SOURCE_URL = "https://github.com/git-for-windows/msys2-runtime"
# The runtime commit of Git for Windows v2.98.0-rc0.windows.1 (its `uname -r` reads 3.6.12-2fa60dfe): the merge of PR #148.
BASE_COMMIT = "2fa60dfed72f45387dbc5be45752a4a6f80642d1"
# Workaround until upstream ships it: git-for-windows/msys2-runtime#152. Then drop this script (architecture, Git bundle).
PATCHES = REPO / "tools" / "runtime-patches"


def phase(name: str) -> None:
    print(f"== {name}", flush=True)


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def git(src: Path, *args: str) -> None:
    subprocess.run(["git", "-C", str(src), *args], check=True)


def msys(bash: Path, src: Path, command: str, log: Path) -> None:
    """Runs a command in an MSYS2 login shell in src; output to log, a progress line every ~30 s."""
    env = dict(os.environ, MSYSTEM="MSYS", CHERE_INVOKING="1")
    start = last = time.monotonic()
    lines = 0
    with log.open("a", encoding="utf-8", errors="replace") as out, subprocess.Popen(
        [str(bash), "-lc", command], cwd=src, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        text=True, encoding="utf-8", errors="replace",
    ) as p:
        for line in p.stdout:  # type: ignore[union-attr]
            out.write(line)
            lines += 1
            now = time.monotonic()
            if now - last > 30:
                print(f"  {lines} lines of output, {(now - start) / 60:.1f} min elapsed", flush=True)
                last = now
    if p.returncode != 0:
        raise SystemExit(f"error: `{command}` failed with exit code {p.returncode} — see {log}")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--msys2", default=r"C:\msys64", help="MSYS2 root (default C:\\msys64)")
    ap.add_argument("--src", default=str(REPO / "artifacts" / "runtime-src"), help="source checkout (wiped to the pinned commit)")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "runtime"))
    args = ap.parse_args()

    bash = Path(args.msys2) / "usr" / "bin" / "bash.exe"
    if not bash.exists():
        print(f"error: MSYS2 bash not found at {bash}", file=sys.stderr)
        return 1
    src, out = Path(args.src).resolve(), Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    log = out / "build.log"
    log.write_text("", encoding="utf-8")

    phase("fetch")
    if not (src / ".git").exists():
        subprocess.run(["git", "clone", "--filter=blob:none", SOURCE_URL, str(src)], check=True)
    git(src, "fetch", "--quiet", "origin", BASE_COMMIT)
    git(src, "checkout", "--quiet", "--force", "--detach", BASE_COMMIT)
    git(src, "clean", "-fdxq")

    phase("patch")
    patches = sorted(PATCHES.glob("*.patch"))
    for patch in patches:
        print(f"  {patch.name}", flush=True)
        git(src, "apply", "--whitespace=nowarn", str(patch))

    phase("configure")
    msys(bash, src, "(cd winsup && ./autogen.sh)", log)
    msys(bash, src, f"./configure --disable-dependency-tracking --with-msys2-runtime-commit={BASE_COMMIT}", log)

    phase("make")
    msys(bash, src, "make -j$(nproc)", log)

    phase("install")
    dest = src / "_dest"
    msys(bash, src, f"make DESTDIR=\"$(cygpath -u '{dest.as_posix()}')\" install", log)
    built = dest / "usr" / "bin" / "msys-2.0.dll"
    if not built.exists():
        print(f"error: {built} missing after install — see {log}", file=sys.stderr)
        return 1
    dll = out / "msys-2.0.dll"
    shutil.copy2(built, dll)
    record = {
        "source": SOURCE_URL,
        "baseCommit": BASE_COMMIT,
        "patches": [{"name": p.name, "sha256": sha256(p)} for p in patches],
        "dllSha256": sha256(dll),
    }
    (out / "msys-runtime.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    print(f"runtime ready: {dll} ({dll.stat().st_size} bytes)", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
