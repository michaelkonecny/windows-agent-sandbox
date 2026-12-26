"""Package sbx: publish sbx.exe (self-contained single file) + the Git bundle + the shims + the workaround-hooks DLLs and launcher + the MSBuild workaround targets → artifacts/sbx-<version>.zip.

Usage: python tools/package.py [--bundle artifacts/bundle/git] [--hooks artifacts/workaround-hooks] [--out artifacts] [--version X.Y.Z] [--no-zip]

Phases: publish, assemble, zip. Needs the bundle from tools/build_bundle.py and the DLLs and launcher from tools/build_workaround_hooks.py.
"""

import argparse
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent


def phase(name: str) -> None:
    print(f"== {name}", flush=True)


def dev_version() -> str:
    """MAJOR.MINOR.0-dev from Directory.Build.props — what a build without --version reports."""
    text = (REPO / "Directory.Build.props").read_text(encoding="utf-8")
    m = re.search(r"<SbxMinorVersion>([^<]+)</SbxMinorVersion>", text)
    return f"{m.group(1) if m else '0.0'}.0-dev"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--bundle", default=str(REPO / "artifacts" / "bundle" / "git"))
    ap.add_argument("--hooks", default=str(REPO / "artifacts" / "workaround-hooks"))
    ap.add_argument("--out", default=str(REPO / "artifacts"))
    ap.add_argument("--no-zip", action="store_true", help="stop after assembling artifacts/sbx-<version>/ (tools/release.py packs that)")
    ap.add_argument("--version", help="release version (tools/release.py passes it); default MAJOR.MINOR.0-dev")
    args = ap.parse_args()

    bundle = Path(args.bundle)
    if not (bundle / "usr" / "bin" / "ptybridge.exe").exists():
        print(f"error: no Git bundle at {bundle} — run tools/build_bundle.py first", file=sys.stderr)
        return 1
    hooks = Path(args.hooks)
    if not all((hooks / arch / "workaround-hooks.dll").exists() for arch in ("x64", "x86")) or not (hooks / "x64" / "with-hooks.exe").exists():
        print(f"error: no workaround-hooks DLLs and launcher in {hooks} — run tools/build_workaround_hooks.py first", file=sys.stderr)
        return 1
    out = Path(args.out).resolve()
    v = args.version or dev_version()

    phase("publish")
    publish = out / "publish"
    if publish.exists():
        shutil.rmtree(publish)
    r = subprocess.run(["dotnet", "publish", str(REPO / "src" / "Sbx" / "Sbx.csproj"), "-c", "Release", "-o", str(publish), f"-p:Version={v}"])
    if r.returncode != 0:
        return r.returncode

    phase("assemble")
    stage = out / f"sbx-{v}"
    if stage.exists():
        shutil.rmtree(stage)
    stage.mkdir(parents=True)
    for f in publish.iterdir():
        if f.is_file() and f.suffix != ".pdb":
            shutil.copy2(f, stage / f.name)
    shutil.copytree(bundle, stage / "git")
    shutil.copytree(REPO / "src" / "shims", stage / "shims")
    shutil.copytree(hooks, stage / "workaround-hooks")
    shutil.copytree(REPO / "src" / "msbuild", stage / "msbuild")
    if b"\r" in (stage / "shims" / "claude").read_bytes():   # bash rejects a CRLF script
        print("error: src/shims/claude has CRLF line endings", file=sys.stderr)
        return 1

    if args.no_zip:
        print(f"package staged: {stage}", flush=True)
        return 0

    phase("zip")
    archive = out / f"sbx-{v}.zip"
    archive.unlink(missing_ok=True)
    files = [p for p in stage.rglob("*") if p.is_file()]
    # Empty folders matter: PortableGit needs dev\shm, dev\mqueue and tmp, which msys can't create under its virtual /dev.
    empty_dirs = [p for p in stage.rglob("*") if p.is_dir() and not any(p.iterdir())]
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as z:
        for d in empty_dirs:
            z.writestr(d.relative_to(stage).as_posix() + "/", "")
        for i, p in enumerate(files, 1):
            z.write(p, p.relative_to(stage))
            if i % 1000 == 0:
                print(f"  {i}/{len(files)} files", flush=True)
    print(f"package ready: {archive} ({archive.stat().st_size >> 20} MiB, {len(files)} files)", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
