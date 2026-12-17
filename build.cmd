@echo off
rem Builds TwinkleNight.exe with the C# compiler that ships with Windows, then runs its tests. /q: don't wait for a key.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /target:winexe /win32manifest:app.manifest /win32icon:icon.ico /resource:icon.ico,icon.ico /out:TwinkleNight.exe TwinkleNight.cs || (echo Build failed. If Twinkle Night is running, quit it from its tray menu and try again. & (if not "%1"=="/q" pause) & exit /b 1)
.\TwinkleNight.exe --selftest > test.log
set R=%ERRORLEVEL%
type test.log
if not "%1"=="/q" pause
exit /b %R%
