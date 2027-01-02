@echo off
rem JSP 65,535 byte limit audit - launcher.
rem Keep this file ASCII. Read the Japanese messages from comments in JspAudit.ps1 as text.
setlocal DisableDelayedExpansion
set "JSPAUDIT_HOME=%~dp0"
set "JSPAUDIT_ARGS="
if not "%~1"=="" set "JSPAUDIT_ARGS=1"
rem A PowerShell 7 parent passes on its own module path, which breaks the built-in modules of 5.1. Unset means default.
set "PSModulePath="
set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if defined PROCESSOR_ARCHITEW6432 set "PS_EXE=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS_EXE%" goto :nops
if not exist "%~dp0JspAudit.ps1" goto :nofile

rem Scripts are disabled by default on Windows clients. An inline -Command is not subject to that policy, so check first and explain.
rem 10: disabled by the Windows default / 11: same, with arguments / 12: decided by the organization / 13: files are marked as downloaded
rem 14: Windows PowerShell needs the UTF-8 BOM before it can parse the entry script.
"%PS_EXE%" -NoProfile -Command ^
    "$c = 0; $p = Get-ExecutionPolicy; $file = Join-Path $env:JSPAUDIT_HOME 'JspAudit.ps1';" ^
    "$z = Get-Content -LiteralPath $file -Stream Zone.Identifier -ErrorAction SilentlyContinue;" ^
    "$g = Get-ExecutionPolicy -List | Where-Object { $_.Scope -like '*Policy' -and $_.ExecutionPolicy -ne 'Undefined' };" ^
    "if ($p -eq 'AllSigned' -or ($p -eq 'Restricted' -and $g)) { $c = 12 }" ^
    "elseif ($p -ne 'Bypass' -and $z -match 'ZoneId=[34]') { $c = 13 }" ^
    "elseif (((Get-Content -LiteralPath $file -Encoding Byte -TotalCount 3) -join ',') -ne ((0xEF, 0xBB, 0xBF) -join ',')) { $c = 14 }" ^
    "elseif ($p -eq 'Restricted') { $c = 10; if ($env:JSPAUDIT_ARGS) { $c = 11 } }; exit $c"
set "JSPAUDIT_MESSAGE=%ERRORLEVEL%"
if not "%JSPAUDIT_MESSAGE%"=="0" (
    call :message
    if "%JSPAUDIT_MESSAGE%"=="10" goto :ask
    goto :blocked
)

"%PS_EXE%" -NoProfile -STA -File "%~dp0JspAudit.ps1" %*
set "RC=%ERRORLEVEL%"
rem With arguments this is a command line run: just return the exit code.
if defined JSPAUDIT_ARGS goto :end
goto :check

:ask
"%SystemRoot%\System32\choice.exe" /C YN /N /M "[Y/N] "
if errorlevel 2 goto :declined
rem This process only. Nothing is changed permanently, and a group policy still takes precedence.
"%PS_EXE%" -NoProfile -STA -ExecutionPolicy RemoteSigned -File "%~dp0JspAudit.ps1"
set "RC=%ERRORLEVEL%"

:check
if "%RC%"=="0" goto :end
set "JSPAUDIT_MESSAGE=help"
call :message
goto :wait

:blocked
set "RC=5"
if "%JSPAUDIT_MESSAGE%"=="14" set "RC=4"
if defined JSPAUDIT_ARGS goto :end

:wait
echo.
pause
goto :end

:declined
set "RC=5"
goto :end

:nops
echo Windows PowerShell 5.1 was not found: "%PS_EXE%"
set "RC=5"
goto :wait

:nofile
echo JspAudit.ps1 was not found next to this file. Extract the whole ZIP file first, then run Start-JspAudit.bat again.
set "RC=4"
goto :wait

:end
exit /b %RC%

:message
rem The script itself may be blocked. Only print the selected comment, never evaluate its contents.
"%PS_EXE%" -NoProfile -Command "$show = $false; Get-Content -LiteralPath (Join-Path $env:JSPAUDIT_HOME 'JspAudit.ps1') -Encoding UTF8 | ForEach-Object { if ($_ -match '^\[startup-(\w+)\]$') { $show = $Matches[1] -eq $env:JSPAUDIT_MESSAGE } elseif ($_ -eq '#>') { $show = $false } elseif ($show) { Write-Host $_ } }; if ($env:JSPAUDIT_MESSAGE -eq 'help') { Write-Host ('exit code = ' + $env:RC + ' / execution policy = ' + (Get-ExecutionPolicy)) }"
exit /b
