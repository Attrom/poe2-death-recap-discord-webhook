@echo off
rem Builds dist\DeathRecapPoster.exe with the C# compiler that comes with Windows (.NET Framework 4.8).
rem Nothing needs to be installed. "build.cmd test" also builds and runs the tests.
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo The .NET Framework 4 C# compiler wasn't found.
  exit /b 1
)
if not exist build mkdir build
if not exist ..\dist mkdir ..\dist
set "OPTS=/nologo /codepage:65001 /warn:4 /nowarn:1591"
set "REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll"
rem The pictures of the texts the death screen is recognized by (see src\DeathScreen.cs).
set "RES=/resource:res\death-summary.png,DeathRecapPoster.res.death-summary.png /resource:res\you-have-died.png,DeathRecapPoster.res.you-have-died.png"

"%CSC%" %OPTS% /target:exe /out:build\makeicon.exe /r:System.Drawing.dll tools\MakeIcon.cs src\AppIcon.cs || exit /b 1
build\makeicon.exe build\app.ico || exit /b 1

"%CSC%" %OPTS% /target:winexe /optimize+ /out:..\dist\DeathRecapPoster.exe /win32icon:build\app.ico /win32manifest:app.manifest %REFS% %RES% src\*.cs || exit /b 1
echo Built dist\DeathRecapPoster.exe

if /i "%~1"=="test" (
  "%CSC%" %OPTS% /target:exe /out:build\tests.exe /main:DeathRecapPoster.Tests.TestProgram /win32manifest:app.manifest %REFS% %RES% src\*.cs tests\Tests.cs || exit /b 1
  build\tests.exe %2 %3 || exit /b 1
)
