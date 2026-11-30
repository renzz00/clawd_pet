@echo off
rem Installs the clawd_pet plugin into Claude Code (your user settings). Starts with the next Claude Code session.
rem Claude Code keeps reading a local marketplace from its folder, so the plugin is copied somewhere permanent first:
rem after this, the unzipped folder (and the zip) can be deleted.
setlocal
set "SRC=%~dp0."
set "DEST=%LOCALAPPDATA%\claude_pet\marketplace"

if exist "%DEST%" rmdir /s /q "%DEST%" 2>nul
if exist "%DEST%\plugin\bin\claude_pet.exe" (
  echo Clawd is running from the old copy: right-click him, Quit, then run this again.
  exit /b 1
)
mkdir "%DEST%\.claude-plugin" || exit /b 1
copy /y "%SRC%\.claude-plugin\marketplace.json" "%DEST%\.claude-plugin\" >nul || exit /b 1
xcopy /e /i /q /y "%SRC%\plugin" "%DEST%\plugin" >nul || exit /b 1

rem A downloaded zip marks every file as "from the internet"; unblock them so Windows doesn't stop Clawd from starting.
powershell -NoProfile -Command "Get-ChildItem -LiteralPath '%DEST%' -Recurse -File | Unblock-File"

where claude >nul 2>nul
if errorlevel 1 (
  echo Copied to %DEST%
  echo Claude Code's command line ^(claude^) isn't on PATH. Finish from inside Claude Code instead:
  echo   /plugin marketplace add "%DEST%"
  echo   /plugin install clawd_pet@clawd_pet-local
  exit /b 1
)

claude plugin install clawd_pet --marketplace "%DEST%" || exit /b 1
echo.
echo Installed. Clawd comes out when your next Claude Code session starts.
