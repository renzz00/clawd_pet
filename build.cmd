@echo off
rem Builds claude_pet.exe with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
rem The plugin ships it twice: bin\claude_pet.exe is the pet, bin\clawd-hook.exe is what hooks.json runs on Windows
rem (macOS and Linux run the bin\clawd-hook script instead). Quit Clawd first: the plugin runs those copies.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:claude.ico /out:claude_pet.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll claude_pet.cs || exit /b 1
if not exist plugin\bin mkdir plugin\bin
copy /y claude_pet.exe plugin\bin\claude_pet.exe >nul || exit /b 1
copy /y claude_pet.exe plugin\bin\clawd-hook.exe >nul || exit /b 1
