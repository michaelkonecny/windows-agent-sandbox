"""Build the Git bundle: PortableGit (checksum-verified) + patched msys-2.0.dll + ptybridge.exe + provenance.

Usage: python tools/build_bundle.py [--portable-git PATH] [--runtime DIR] [--ptybridge PATH] [--out DIR]

Run tools/build_runtime.py and tools/build_ptybridge.py first.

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

# Pre-release: the first Git for Windows whose runtime runs in an AppContainer (msys2-runtime PR #148).
GIT_TAG = "v2.98.0-rc0.windows.1"
GIT_VERSION = "2.98.0-rc0"
PORTABLE_GIT = f"PortableGit-{GIT_VERSION}-64-bit.7z.exe"
PORTABLE_GIT_URL = f"https://github.com/git-for-windows/git/releases/download/{GIT_TAG}/{PORTABLE_GIT}"
PORTABLE_GIT_SHA256 = "fc8b99722345eb6919713b455cd9054776f173f58c1304775f50936bb119cd99"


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
    ap.add_argument("--runtime", default=str(REPO / "artifacts" / "runtime"), help="tools/build_runtime.py output")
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
    runtime = Path(args.runtime)
    runtime_dll, runtime_record = runtime / "msys-2.0.dll", runtime / "msys-runtime.json"
    if not runtime_dll.exists() or not runtime_record.exists():
        print(f"error: {runtime_dll} or its build record missing — run tools/build_runtime.py first", file=sys.stderr)
        return 1
    record = json.loads(runtime_record.read_text(encoding="utf-8"))
    if sha256(runtime_dll) != record["dllSha256"]:
        print(f"error: {runtime_dll} doesn't match its build record", file=sys.stderr)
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
        "gitForWindowsTag": GIT_TAG,
        "portableGitSha256": PORTABLE_GIT_SHA256,
        "runtimeCommit": record["baseCommit"],
        "runtimePatches": [p["name"] for p in record["patches"]],
    }
    (git / "sbx-bundle.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
    print(f"bundle ready: {git}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
