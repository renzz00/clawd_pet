@echo off
rem Builds claude_pet.exe with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
rem The plugin ships the same exe in plugin\bin.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:claude.ico /out:claude_pet.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll claude_pet.cs || exit /b 1
if not exist plugin\bin mkdir plugin\bin
copy /y claude_pet.exe plugin\bin\claude_pet.exe >nul
