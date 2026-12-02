@echo off
rem Builds dist\clawd_pet.zip: the plugin (with plugin\bin\claude_pet.exe as it is now), its marketplace and install.cmd.
rem Run build.cmd first if you changed claude_pet.cs.
cd /d "%~dp0"
if not exist plugin\bin\claude_pet.exe (echo plugin\bin\claude_pet.exe is missing: run build.cmd first & exit /b 1)
if not exist plugin\bin\clawd-hook.exe (echo plugin\bin\clawd-hook.exe is missing: run build.cmd first & exit /b 1)
if exist dist rmdir /s /q dist
mkdir dist\clawd_pet\.claude-plugin
copy /y .claude-plugin\marketplace.json dist\clawd_pet\.claude-plugin\ >nul
xcopy /e /i /q /y plugin dist\clawd_pet\plugin >nul
copy /y install.cmd dist\clawd_pet\ >nul
rem Windows' own tar writes the zip with forward-slash paths, which every unzip tool reads
tar -a -c -f dist\clawd_pet.zip -C dist clawd_pet || exit /b 1
rmdir /s /q dist\clawd_pet
echo dist\clawd_pet.zip
