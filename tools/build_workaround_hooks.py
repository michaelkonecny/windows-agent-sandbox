"""Build the workaround-hooks DLL (src/workaround-hooks) for x64 and x86 → artifacts/workaround-hooks/{x64,x86}/workaround-hooks.dll,
and the x64 launcher → artifacts/workaround-hooks/x64/with-hooks.exe.

Usage: python tools/build_workaround_hooks.py [--out artifacts/workaround-hooks]

Phases: fetch (Detours and corprof.h at pinned versions, into artifacts/workaround-hooks-src), stubs (profiler callback
stubs generated from corprof.h), test (tests/workaround-hooks/*_test.cpp, x64, must pass), detours (nmake, per architecture),
compile (cl + link, per architecture; the launcher x64 only), notices.
Needs Visual Studio with the C++ x64/x86 tools; found with vswhere.
"""

import argparse
import os
import re
import shutil
import subprocess
import sys
import urllib.request
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
SRC = REPO / "src" / "workaround-hooks"
TESTS = REPO / "tests" / "workaround-hooks"
WORK = REPO / "artifacts" / "workaround-hooks-src"

DETOURS_REPO = "https://github.com/microsoft/Detours"
DETOURS_COMMIT = "8ec477064c39a260fb6d9916c3e602168e63c0a4"
CORPROF_URL = "https://raw.githubusercontent.com/dotnet/runtime/v8.0.0/src/coreclr/pal/prebuilt/inc/corprof.h"
RUNTIME_LICENSE_URL = "https://raw.githubusercontent.com/dotnet/runtime/v8.0.0/LICENSE.TXT"

ARCHES = {"x64": ("vcvars64.bat", "X64"), "x86": ("vcvars32.bat", "X86")}
CALLBACKS = ["ICorProfilerCallback", "ICorProfilerCallback2", "ICorProfilerCallback3"]
HAND_WRITTEN = {"Initialize", "Shutdown"}


def phase(name: str) -> None:
    print(f"== {name}", flush=True)


def run(cmd, **kw) -> None:
    if "env" in kw:   # resolve the tool on the vcvars PATH, not this process's
        path = next((v for k, v in kw["env"].items() if k.upper() == "PATH"), None)
        cmd = [shutil.which(cmd[0], path=path) or cmd[0], *cmd[1:]]
    r = subprocess.run(cmd, **kw)
    if r.returncode != 0:
        sys.exit(f"error: {cmd if isinstance(cmd, str) else ' '.join(map(str, cmd))} exited {r.returncode}")


def fetch() -> None:
    detours = WORK / "detours"
    if not (detours / ".git").exists():
        run(["git", "clone", "--quiet", DETOURS_REPO, str(detours)])
    run(["git", "-C", str(detours), "checkout", "--quiet", DETOURS_COMMIT])
    for url, name in [(CORPROF_URL, "corprof.h"), (RUNTIME_LICENSE_URL, "dotnet-runtime-LICENSE.TXT")]:
        if not (WORK / name).exists():
            urllib.request.urlretrieve(url, WORK / name)


def stubs() -> None:
    """One `return S_OK` override per callback method, from corprof.h's C++ declarations."""
    text = (WORK / "corprof.h").read_text(encoding="utf-8", errors="replace")
    lines = []
    for iface in CALLBACKS:
        m = re.search(rf"\n\s*{iface} : public \w+\s*\{{\s*public:(.*?)\n\s*\}};", text, re.S)
        if not m:
            sys.exit(f"error: {iface} not found in corprof.h")
        for name, params in re.findall(r"virtual HRESULT STDMETHODCALLTYPE (\w+)\((.*?)\) = 0;", m.group(1), re.S):
            if name in HAND_WRITTEN:
                continue
            params = re.sub(r"/\*.*?\*/", "", params)
            params = " ".join(params.split())
            lines.append(f"HRESULT STDMETHODCALLTYPE {name}({params}) override {{ return S_OK; }}")
    (WORK / "callback_stubs.inc").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"{len(lines)} callback stubs", flush=True)


def vs_env(vcvars: str) -> dict:
    vswhere = Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    vs = subprocess.run([str(vswhere), "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                         "-property", "installationPath"], capture_output=True, text=True).stdout.strip()
    if not vs:
        sys.exit("error: no Visual Studio with the C++ tools found")
    bat = Path(vs) / "VC" / "Auxiliary" / "Build" / vcvars
    out = subprocess.run(f'call "{bat}" >nul && set', shell=True, capture_output=True, text=True).stdout
    return dict(line.split("=", 1) for line in out.splitlines() if "=" in line)


def build_detours(arch: str, env: dict) -> Path:
    target = ARCHES[arch][1]
    lib = WORK / "detours" / f"lib.{target}" / "detours.lib"
    if not lib.exists():
        run(["nmake", "/nologo"], cwd=WORK / "detours" / "src", env={**env, "DETOURS_TARGET_PROCESSOR": target})
    return lib


def compile_dll(arch: str, env: dict, lib: Path, out: Path) -> None:
    obj = WORK / f"obj.{arch}"
    obj.mkdir(exist_ok=True)
    dest = out / arch
    dest.mkdir(parents=True, exist_ok=True)
    run(["cl", "/nologo", "/O2", "/MT", "/EHsc", "/W4", "/WX", "/std:c++17", "/LD", "/DUNICODE", "/D_UNICODE",
         f"/I{WORK}", f"/I{WORK / 'detours' / 'include'}", f"/Fo{obj}\\", str(SRC / "workaround-hooks.cpp"),
         "/link", f"/DEF:{SRC / 'workaround-hooks.def'}", f"/OUT:{dest / 'workaround-hooks.dll'}", f"/IMPLIB:{obj / 'workaround-hooks.lib'}",
         str(lib), "advapi32.lib"], env=env)


def compile_launcher(env: dict, lib: Path, out: Path) -> None:
    obj = WORK / "obj.launcher"
    obj.mkdir(exist_ok=True)
    run(["cl", "/nologo", "/O2", "/MT", "/EHsc", "/W4", "/WX", "/std:c++17", "/DUNICODE", "/D_UNICODE",
         f"/I{WORK / 'detours' / 'include'}", f"/Fo{obj}\\", str(SRC / "with-hooks.cpp"),
         "/link", "/SUBSYSTEM:CONSOLE", f"/OUT:{out / 'x64' / 'with-hooks.exe'}", str(lib)], env=env)


def test(env: dict) -> None:
    obj = WORK / "obj.test"
    obj.mkdir(exist_ok=True)
    for source in sorted(TESTS.glob("*_test.cpp")):
        exe = obj / (source.stem + ".exe")
        run(["cl", "/nologo", "/O2", "/MT", "/EHsc", "/W4", "/WX", "/std:c++17", "/DUNICODE", "/D_UNICODE", f"/I{SRC}",
             f"/Fo{obj}\\", f"/Fe{exe}", str(source)], env=env)
        run([str(exe)])


def notices(out: Path) -> None:
    detours_license = (WORK / "detours" / "LICENSE.md").read_text(encoding="utf-8")
    runtime_license = (WORK / "dotnet-runtime-LICENSE.TXT").read_text(encoding="utf-8")
    (out / "THIRD-PARTY-NOTICES.txt").write_text(
        f"workaround-hooks.dll and with-hooks.exe include Microsoft Detours ({DETOURS_REPO}, commit {DETOURS_COMMIT}):\n\n{detours_license}\n\n"
        f"and is built against corprof.h from .NET Runtime (v8.0.0):\n\n{runtime_license}\n", encoding="utf-8")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", default=str(REPO / "artifacts" / "workaround-hooks"))
    out = Path(ap.parse_args().out).resolve()
    WORK.mkdir(parents=True, exist_ok=True)

    phase("fetch")
    fetch()
    phase("stubs")
    stubs()
    phase("test")
    test(vs_env(ARCHES["x64"][0]))
    for arch, (vcvars, _) in ARCHES.items():
        env = vs_env(vcvars)
        phase(f"detours {arch}")
        lib = build_detours(arch, env)
        phase(f"compile {arch}")
        compile_dll(arch, env, lib, out)
        if arch == "x64":
            phase("compile launcher x64")
            compile_launcher(env, lib, out)
    phase("notices")
    notices(out)
    print(f"done: {out}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
