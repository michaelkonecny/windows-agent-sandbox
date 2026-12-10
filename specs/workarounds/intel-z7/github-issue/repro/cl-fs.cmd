@echo off
rem cl /Zi (cl writes the PDB itself) vs cl /Zi /FS and /Zi /MP2 (PDB writes go through mspdbsrv.exe, which cl
rem spawns), and the /Z7 workaround (debug info in each .obj, no PDB server).
rem Env: VCVARS = path to vcvars64.bat. Work files go to a fresh folder under .\work.
call "%VCVARS%" >nul || (echo vcvars FAIL & exit /b 1)
set CL=
set _CL_=
set W=%~dp0work\%RANDOM%%RANDOM%
mkdir "%W%" && cd /d "%W%" || exit /b 1
echo int add(int a, int b) { return a + b; }> t.cpp
echo int sub(int a, int b) { return a - b; }> u.cpp
cl /nologo /c /Zi /Fdzi.pdb /Fozi.obj t.cpp >nul
echo cl /Zi      exit=%errorlevel%
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp
echo cl /Zi /FS  exit=%errorlevel%
cl /nologo /c /Zi /MP2 /Fdmp.pdb t.cpp u.cpp
echo cl /Zi /MP2 exit=%errorlevel%
cl /nologo /c /Z7 /MP2 t.cpp u.cpp >nul
echo cl /Z7 /MP2 exit=%errorlevel%
cl /nologo /c /Z7 /FS /Foz7fs.obj t.cpp >nul
echo cl /Z7 /FS  exit=%errorlevel%
