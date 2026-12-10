@echo off
rem Does cl /Zi /FS reach an mspdbsrv already running in the same place (host, or the same container)?
rem Starts mspdbsrv, reads the server's RPC calls-in counter (rpc-probe.ps1 -Mode stats), runs cl /Zi /FS,
rem reads the counter again. A cl that reached the server adds its calls (about 27 for this file on the host).
rem Env: VCVARS = path to vcvars64.bat. Work files go to a fresh folder under .\work.
powershell -NoProfile -Command "[void][IO.Directory]::CreateDirectory([IO.Path]::GetTempPath())"
call "%VCVARS%" >nul || (echo vcvars FAIL & exit /b 1)
set CL=
set _CL_=
set PROBE=powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rpc-probe.ps1" -Mode stats
set W=%~dp0work\%RANDOM%%RANDOM%
mkdir "%W%" && cd /d "%W%" || exit /b 1
echo int add(int a, int b) { return a + b; }> t.cpp
start "" /b mspdbsrv.exe -start -shutdowntime 30
powershell -NoProfile -Command "Start-Sleep 2"
echo --- before cl
%PROBE%
cl /nologo /c /Zi /FS /Fdfs.pdb /Fofs.obj t.cpp
echo cl /Zi /FS  exit=%errorlevel%
echo --- after cl
%PROBE%
