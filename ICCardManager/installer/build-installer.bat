@echo off
setlocal

rem Wrapper for build-installer.ps1.
rem Usage:
rem   build-installer.bat            version is read from ICCardManager.csproj
rem   build-installer.bat 1.0.0      explicit version
rem
rem The build steps live only in build-installer.ps1. Do not write them back into
rem this file (Issue #2506): a second copy silently packed outdated manuals.
rem Keep this file ASCII only: cmd.exe misreads multibyte characters in batch files.

set "PS_ARGS="
if not "%~1"=="" set "PS_ARGS= -Version %~1"

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-installer.ps1"%PS_ARGS%
set "RESULT=%ERRORLEVEL%"
pause
exit /b %RESULT%
