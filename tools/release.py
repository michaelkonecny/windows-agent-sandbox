"""Build the next sbx release as a Velopack release (Setup.exe + update packages); --publish uploads it to GitHub Releases.

Usage: python tools/release.py [--publish] [--pack-id ID] [--version X.Y.Z] [--out DIR] [--bundle DIR]

Phases: version, build (tools/package.py), download (previous release, the delta base), pack (vpk), upload (--publish only).
Needs: `dotnet tool restore` (vpk), the Git bundle (tools/build_bundle.py). Token for --publish: GH_TOKEN, else `gh auth token`.
Test releases: --pack-id sbx-systest --version 0.0.1 --out <dir> (never published). See specs/distribution/spec.md, Release.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
REPO_URL = "https://github.com/michaelkonecny/windows-agent-sandbox"
RUNTIME = "win10.0.26100-x64"   # Setup refuses Windows below build 26100 and non-x64 CPUs
START = time.monotonic()


class Refused(Exception):
    """A publish refusal: one line, exit 1, nothing built or uploaded."""


def phase(name: str) -> None:
    print(f"== {name} ({int(time.monotonic() - START)} s elapsed)", flush=True)


def run(cmd: list[str], cwd: Path = REPO, capture: bool = False) -> str:
    """Every external command goes through here (tests replace it)."""
    r = subprocess.run(cmd, cwd=cwd, text=True, capture_output=capture)
    if r.returncode != 0:
        raise SystemExit(f"error: {' '.join(cmd[:3])} ... failed (exit {r.returncode})" + (f": {r.stderr.strip()}" if capture else ""))
    return r.stdout if capture else ""


def github_releases() -> list[str]:
    """Tags of the repo's published releases (tests replace it)."""
    req = urllib.request.Request(REPO_URL.replace("github.com", "api.github.com/repos") + "/releases?per_page=100",
                                 headers={"Accept": "application/vnd.github+json", "User-Agent": "sbx-release"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return [r["tag_name"] for r in json.load(resp) if not r.get("draft")]


def minor_version() -> str:
    text = (REPO / "Directory.Build.props").read_text(encoding="utf-8")
    return re.search(r"<SbxMinorVersion>([^<]+)</SbxMinorVersion>", text).group(1)


def next_version(minor: str, tags: list[str]) -> str:
    """The newest release with the same MAJOR.MINOR, plus 1 in PATCH; .0 when there is none."""
    patches = [int(m.group(1)) for t in tags if (m := re.fullmatch(rf"v{re.escape(minor)}\.(\d+)", t))]
    return f"{minor}.{max(patches) + 1 if patches else 0}"


def check_publishable(repo: Path) -> str:
    """Refuses a dirty tree or an unpushed HEAD; returns HEAD's sha (the tag's target)."""
    if run(["git", "status", "--porcelain"], cwd=repo, capture=True).strip():
        raise Refused("uncommitted changes - the release tag must name exactly what was built")
    head = run(["git", "rev-parse", "HEAD"], cwd=repo, capture=True).strip()
    if not run(["git", "branch", "-r", "--contains", head], cwd=repo, capture=True).strip():
        raise Refused("HEAD isn't on origin - push first; GitHub can't tag an unpushed commit")
    return head


def pack_args(pack_id: str, version: str, stage: Path, out: Path) -> list[str]:
    return ["dotnet", "vpk", "pack", "--packId", pack_id, "--packTitle", "sbx", "--packVersion", version,
            "--packDir", str(stage), "--mainExe", "sbx.exe", "--noPortable", "--runtime", RUNTIME, "--outputDir", str(out),
            "--shortcuts", "StartMenuRoot"]   # a Start menu entry opens the TUI; no desktop icon for a CLI


def upload_args(version: str, head: str, out: Path, token: str) -> list[str]:
    return ["dotnet", "vpk", "upload", "github", "--repoUrl", REPO_URL, "--token", token, "--outputDir", str(out),
            "--publish", "--tag", f"v{version}", "--releaseName", f"sbx {version}", "--targetCommitish", head]


def token() -> str:
    return os.environ.get("GH_TOKEN") or run(["gh", "auth", "token"], capture=True).strip()


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--publish", action="store_true", help="upload as GitHub Release v<version>")
    ap.add_argument("--pack-id", default="sbx", help="Velopack app id; another one installs side by side (tests)")
    ap.add_argument("--version", help="take this version; skips the version lookup and the delta-base download")
    ap.add_argument("--out", default=str(REPO / "artifacts" / "releases"), help="Velopack output; its previous package is the delta base")
    ap.add_argument("--bundle", help="Git bundle folder, passed to tools/package.py")
    args = ap.parse_args(argv)
    out = Path(args.out).resolve()
    try:
        if args.publish and args.pack_id != "sbx":
            raise Refused("--publish only with --pack-id sbx - test releases never reach GitHub")
        head = check_publishable(REPO) if args.publish else None

        phase("version")
        version = args.version or next_version(minor_version(), github_releases())
        print(f"  version {version}", flush=True)

        phase("build")
        build = [sys.executable, str(REPO / "tools" / "package.py"), "--version", version, "--no-zip"]
        if args.bundle: build += ["--bundle", args.bundle]
        run(build)
        stage = REPO / "artifacts" / f"sbx-{version}"

        out.mkdir(parents=True, exist_ok=True)
        if not args.version:
            phase("download")
            run(["dotnet", "vpk", "download", "github", "--repoUrl", REPO_URL, "--outputDir", str(out)])

        phase("pack")
        run(pack_args(args.pack_id, version, stage, out))

        if args.publish:
            phase("upload")
            run(upload_args(version, head, out, token()))
        print(f"release {version} ready in {out}{' and published' if args.publish else ''}", flush=True)
        return 0
    except Refused as e:
        print(f"error: {e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
