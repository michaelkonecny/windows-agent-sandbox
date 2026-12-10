@echo off
rem cl /Zi (cl writes the PDB itself) vs cl /Zi /FS (PDB writes go through mspdbsrv.exe, which cl spawns).
rem Env: VCVARS = path to vcvars64.bat. Work files go to a fresh folder under .\work.
powershell -NoProfile -Command "[void][IO.Directory]::CreateDirectory([IO.Path]::GetTempPath())"
call "%VCVARS%" >nul || (echo vcvars FAIL & exit /b 1)
set CL=
set _CL_=
set W=%~dp0work\%RANDOM%%RANDOM%
mkdir "%W%" && cd /d "%W%" || exit /b 1
echo int add(int a, int b) { return a + b; }> t.cpp
cl /nologo /c /Zi /Fdzi.pdb /Fozi.obj t.cpp >nul
echo cl /Zi      exit=%errorlevel%
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp
echo cl /Zi /FS  exit=%errorlevel%
