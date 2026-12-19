@echo off
setlocal EnableExtensions DisableDelayedExpansion

set "EXIT_CODE=1"
set "SCRIPT_DIR=%~dp0"
set "PS_SCRIPT=%SCRIPT_DIR%deploy_local.ps1"

if not exist "%PS_SCRIPT%" (
    echo ERROR: Could not find "%PS_SCRIPT%".
    goto :finish
)

set "PS_EXE="
if defined SystemRoot (
    if exist "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" (
        set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
    )
)

if not defined PS_EXE (
    for /f "usebackq delims=" %%I in (`where powershell.exe 2^>nul`) do (
        if not defined PS_EXE set "PS_EXE=%%I"
    )
)

if not defined PS_EXE (
    for /f "usebackq delims=" %%I in (`where pwsh.exe 2^>nul`) do (
        if not defined PS_EXE set "PS_EXE=%%I"
    )
)

if not defined PS_EXE (
    echo ERROR: Could not locate powershell.exe or pwsh.exe.
    echo Install Windows PowerShell 5.1 or PowerShell 7+ and try again.
    goto :finish
)

"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%PS_SCRIPT%" %*
set "EXIT_CODE=%ERRORLEVEL%"

:finish
setlocal EnableDelayedExpansion
if defined cmdcmdline (
    set "RAW_CMD=!cmdcmdline:"=#!"
    if /i not "!RAW_CMD!"=="!RAW_CMD: /c ##=!" (
        echo.
        pause
    )
)
endlocal
endlocal & exit /b %EXIT_CODE%
