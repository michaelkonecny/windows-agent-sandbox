"""R1–R6 (specs/distribution/tests.md): tools/release.py's refusals and vpk command lines. No network: GitHub and
every external command are replaced; git checks run against temporary repos.

Run: python -m unittest discover -s tools/tests
"""

import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import release  # noqa: E402


def git(cwd: Path, *args: str) -> str:
    return subprocess.run(["git", *args], cwd=cwd, check=True, capture_output=True, text=True).stdout


class TempRepo:
    """A repo with one commit pushed to a bare 'origin'."""

    def __init__(self):
        self.root = Path(tempfile.mkdtemp(prefix="sbx-release-"))
        self.origin = self.root / "origin.git"
        self.work = self.root / "work"
        git(self.root, "init", "-q", "--bare", str(self.origin))
        git(self.root, "init", "-q", "-b", "main", str(self.work))
        git(self.work, "config", "user.email", "t@example.invalid")
        git(self.work, "config", "user.name", "t")
        git(self.work, "config", "commit.gpgsign", "false")
        (self.work / "a.txt").write_text("a")
        git(self.work, "add", ".")
        git(self.work, "commit", "-q", "-m", "first")
        git(self.work, "remote", "add", "origin", str(self.origin))
        git(self.work, "push", "-q", "-u", "origin", "main")

    def close(self):
        shutil.rmtree(self.root, ignore_errors=True)


class Recorder:
    """Stands in for release.run: records commands, answers nothing."""

    def __init__(self):
        self.commands: list[list[str]] = []

    def __call__(self, cmd, cwd=None, capture=False):
        self.commands.append(cmd)
        return ""

    def vpk(self, verb: str) -> list[list[str]]:
        return [c for c in self.commands if c[:3] == ["dotnet", "vpk", verb]]


class Refusals(unittest.TestCase):
    def setUp(self):
        self.repo = TempRepo()

    def tearDown(self):
        self.repo.close()

    def test_r1_uncommitted_changes_refuse_a_publish(self):
        (self.repo.work / "a.txt").write_text("changed")
        with self.assertRaises(release.Refused):
            release.check_publishable(self.repo.work)

    def test_r1_main_builds_nothing_when_refused(self):
        rec = Recorder()
        with mock.patch.object(release, "check_publishable", side_effect=release.Refused("dirty")), \
             mock.patch.object(release, "run", rec):
            self.assertEqual(1, release.main(["--publish"]))
        self.assertEqual([], rec.commands)

    def test_r2_an_unpushed_head_refuses_a_publish(self):
        (self.repo.work / "b.txt").write_text("b")
        git(self.repo.work, "add", ".")
        git(self.repo.work, "commit", "-q", "-m", "local only")
        with self.assertRaises(release.Refused):
            release.check_publishable(self.repo.work)

    def test_r2_a_clean_pushed_head_is_publishable(self):
        head = git(self.repo.work, "rev-parse", "HEAD").strip()
        self.assertEqual(head, release.check_publishable(self.repo.work))

    def test_r3_publish_with_another_pack_id_is_refused(self):
        rec = Recorder()
        with mock.patch.object(release, "run", rec):
            self.assertEqual(1, release.main(["--publish", "--pack-id", "sbx-systest", "--version", "0.0.1"]))
        self.assertEqual([], rec.commands)


class CommandLines(unittest.TestCase):
    def test_r4_vpk_pack(self):
        args = release.pack_args("sbx-systest", "0.0.2", Path(r"C:\stage"), Path(r"C:\out"))
        self.assertEqual(["dotnet", "vpk", "pack"], args[:3])
        opts = dict(zip(args[3::1], args[4::1]))
        self.assertEqual("sbx-systest", opts["--packId"])
        self.assertEqual("sbx", opts["--packTitle"])
        self.assertEqual("0.0.2", opts["--packVersion"])
        self.assertEqual("sbx.exe", opts["--mainExe"])
        self.assertEqual("win10.0.26100-x64", opts["--runtime"])
        self.assertEqual(r"C:\stage", opts["--packDir"])
        self.assertEqual(r"C:\out", opts["--outputDir"])
        self.assertEqual("StartMenuRoot", opts["--shortcuts"])
        self.assertEqual("none", opts["--delta"])
        self.assertIn("--noPortable", args)

    def test_r4_default_pack_id_is_sbx(self):
        rec = Recorder()
        with mock.patch.object(release, "run", rec):
            release.main(["--version", "0.1.0", "--out", tempfile.mkdtemp()])
        pack = rec.vpk("pack")[0]
        self.assertEqual("sbx", pack[pack.index("--packId") + 1])

    def test_r5_a_given_version_skips_the_lookup(self):
        rec = Recorder()
        with mock.patch.object(release, "run", rec), \
             mock.patch.object(release, "github_releases", side_effect=AssertionError("no lookup")):
            self.assertEqual(0, release.main(["--version", "0.0.7", "--out", tempfile.mkdtemp()]))
        self.assertEqual([], rec.vpk("download"))
        build = next(c for c in rec.commands if c[1].endswith("package.py"))
        self.assertEqual("0.0.7", build[build.index("--version") + 1])

    def test_r6_no_upload_without_publish(self):
        rec = Recorder()
        with mock.patch.object(release, "run", rec):
            release.main(["--version", "0.1.0", "--out", tempfile.mkdtemp()])
        self.assertEqual([], rec.vpk("upload"))

    def test_r6_publish_uploads_tagging_head(self):
        rec = Recorder()
        with mock.patch.object(release, "run", rec), \
             mock.patch.object(release, "check_publishable", return_value="abc123"), \
             mock.patch.object(release, "github_releases", return_value=["v0.1.0"]), \
             mock.patch.object(release, "token", return_value="tok"):
            self.assertEqual(0, release.main(["--publish", "--out", tempfile.mkdtemp()]))
        up = rec.vpk("upload")[0]
        self.assertEqual(["dotnet", "vpk", "upload", "github"], up[:4])
        opts = {up[i]: up[i + 1] for i in range(4, len(up) - 1) if up[i].startswith("--") and not up[i + 1].startswith("--")}
        self.assertEqual("v0.1.1", opts["--tag"])
        self.assertEqual("sbx 0.1.1", opts["--releaseName"])
        self.assertEqual("abc123", opts["--targetCommitish"])
        self.assertIn("--publish", up)
        self.assertEqual([], rec.vpk("download"))   # full packages only: no delta base


if __name__ == "__main__":
    unittest.main()
