"""Build the Git bundle: PortableGit (checksum-verified) + patched msys-2.0.dll + ptybridge.exe + provenance.

Usage: python tools/build_bundle.py [--portable-git PATH] [--runtime-dll PATH] [--ptybridge PATH] [--out DIR]

Output: <out>/git/ — the folder sbx expects next to sbx.exe. Phases: fetch, verify, extract, overlay, provenance.
"""

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent

GIT_VERSION = "2.56.1"
PORTABLE_GIT = f"PortableGit-{GIT_VERSION}-64-bit.7z.exe"
PORTABLE_GIT_URL = f"https://github.com/git-for-windows/git/releases/download/v{GIT_VERSION}.windows.1/{PORTABLE_GIT}"
PORTABLE_GIT_SHA256 = "9dd04a608ceb5f6ab32a73709e0ecb159d211da71b697c45ff81f6dd0c6b49c7"

# The patched runtime built from git-for-windows/msys2-runtime PR #148 (feasibility spike); its build record sits beside it.
DEFAULT_RUNTIME_DLL = REPO / "poc" / "mxc-feasibility" / "git" / "usr" / "bin" / "msys-2.0.dll"
DEFAULT_RUNTIME_RECORD = REPO / "poc" / "mxc-feasibility" / "git" / "msys-runtime.json"


def phase(name: str) -> None:
    print(f"== {name}", flush=True)


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_suffix(dest.suffix + ".part")
    with urllib.request.urlopen(url) as r, tmp.open("wb") as f:
        total = int(r.headers.get("Content-Length") or 0)
        done, last, start = 0, 0.0, time.monotonic()
        while chunk := r.read(1 << 20):
            f.write(chunk)
            done += len(chunk)
            now = time.monotonic()
            if now - last > 5:
                pct = f"{100 * done / total:.0f}%" if total else ""
                print(f"  {done >> 20}/{total >> 20} MiB {pct}, {now - start:.0f} s elapsed", flush=True)
                last = now
    tmp.replace(dest)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--portable-git", help=f"local {PORTABLE_GIT}; default: download to artifacts/cache")
    ap.add_argument("--runtime-dll", default=str(DEFAULT_RUNTIME_DLL), help="patched msys-2.0.dll")
    ap.add_argument("--runtime-record", default=str(DEFAULT_RUNTIME_RECORD), help="its build record (msys-runtime.json)")
    ap.add_argument("--ptybridge", default=str(REPO / "artifacts" / "ptybridge" / "ptybridge.exe"))
    ap.add_argument("--out", default=str(REPO / "artifacts" / "bundle"))
    args = ap.parse_args()

    phase("fetch")
    installer = Path(args.portable_git) if args.portable_git else REPO / "artifacts" / "cache" / PORTABLE_GIT
    if not installer.exists():
        if args.portable_git:
            print(f"error: {installer} not found", file=sys.stderr)
            return 1
        print(f"  downloading {PORTABLE_GIT_URL}", flush=True)
        download(PORTABLE_GIT_URL, installer)

    phase("verify")
    got = sha256(installer)
    if got != PORTABLE_GIT_SHA256:
        print(f"error: {installer} sha256 {got}, want {PORTABLE_GIT_SHA256}", file=sys.stderr)
        return 1
    runtime_dll, runtime_record = Path(args.runtime_dll), Path(args.runtime_record)
    record = json.loads(runtime_record.read_text(encoding="utf-8"))
    dll_sha = sha256(runtime_dll)
    if dll_sha.upper() != record["patched_dll_sha256"].upper():
        print(f"error: {runtime_dll} sha256 {dll_sha} doesn't match its build record", file=sys.stderr)
        return 1
    ptybridge = Path(args.ptybridge)
    if not ptybridge.exists():
        print(f"error: {ptybridge} missing — run tools/build_ptybridge.py first", file=sys.stderr)
        return 1

    phase("extract")
    out = Path(args.out).resolve()
    git = out / "git"
    if git.exists():
        shutil.rmtree(git)
    git.mkdir(parents=True)
    # PortableGit is a 7-Zip self-extractor: -o<dir> -y extracts without questions.
    r = subprocess.run([str(installer), f"-o{git}", "-y"])
    if r.returncode != 0 or not (git / "usr" / "bin" / "bash.exe").exists():
        print(f"error: extracting {installer} failed (exit {r.returncode})", file=sys.stderr)
        return 1

    phase("overlay")
    shutil.copy2(runtime_dll, git / "usr" / "bin" / "msys-2.0.dll")
    shutil.copy2(ptybridge, git / "usr" / "bin" / "ptybridge.exe")

    phase("provenance")
    provenance = {
        "gitForWindowsVersion": GIT_VERSION,
        "portableGitSha256": PORTABLE_GIT_SHA256,
        "runtimeSource": record.get("source", "git-for-windows/msys2-runtime PR #148"),
        "runtimeCommit": record["head_sha"],
    }
    (git / "sbx-bundle.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
    print(f"bundle ready: {git}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
