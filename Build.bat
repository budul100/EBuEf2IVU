@echo off
rem Wrapper for Build.ps1, all arguments are passed through (e.g. Build.bat -VersionBump minor -Push).
setlocal

where pwsh >nul 2>&1
if %errorlevel%==0 (
    set "PS=pwsh"
) else (
    set "PS=powershell"
)

%PS% -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build.ps1" %*
set "EXITCODE=%errorlevel%"

rem Keep the window open if the script was started by double click
echo %cmdcmdline% | find /i "/c" >nul && pause

exit /b %EXITCODE%
