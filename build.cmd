@echo off
rem Builds TaskbarWidgets.exe from the .cs files in src\ using the C# compiler that ships with Windows.
rem Usage:  build.cmd          build, then (re)start the widget
rem         build.cmd nostart  build only, to TaskbarWidgets.new.exe (leaves a running copy alone)
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set MD=%WINDIR%\System32\WinMetadata
rem always compile to the side first, so a failed build leaves the running widget alone
set OUT=TaskbarWidgets.new.exe
"%FW%\csc.exe" -nologo -target:winexe -optimize+ -warn:3 -out:%OUT% -win32manifest:src\app.manifest -win32icon:src\icon\app.ico ^
  -r:"%FW%\WPF\PresentationCore.dll" -r:"%FW%\WPF\PresentationFramework.dll" -r:"%FW%\WPF\WindowsBase.dll" ^
  -r:"%FW%\System.Xaml.dll" -r:"%FW%\System.Web.Extensions.dll" -r:"%FW%\System.Runtime.dll" -r:"%FW%\System.Security.dll" ^
  -r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  -r:"%MD%\Windows.Foundation.winmd" -r:"%MD%\Windows.Media.winmd" -r:"%MD%\Windows.Storage.winmd" ^
  -resource:fonts\Montserrat-Regular.ttf,Montserrat-Regular.ttf -resource:fonts\Montserrat-Medium.ttf,Montserrat-Medium.ttf ^
  -resource:fonts\Montserrat-SemiBold.ttf,Montserrat-SemiBold.ttf -resource:fonts\OFL.txt,OFL.txt ^
  -recurse:src\*.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED - nothing was changed. Fix the errors above and run build.cmd again.
  exit /b 1
)
echo Built %OUT%
if /i "%1"=="nostart" exit /b 0
taskkill /im TaskbarWidgets.exe /f >nul 2>&1
set TRIES=0
:swap
ping -n 2 127.0.0.1 >nul 2>&1
move /y TaskbarWidgets.new.exe TaskbarWidgets.exe >nul 2>&1
if not errorlevel 1 goto started
set /a TRIES+=1
if %TRIES% lss 10 goto swap
echo Could not replace TaskbarWidgets.exe (still in use). The new build is TaskbarWidgets.new.exe.
rem the old copy was stopped above, so start it again rather than leave no widget running
if exist TaskbarWidgets.exe start "" "%~dp0TaskbarWidgets.exe"
exit /b 1
:started
echo Installed TaskbarWidgets.exe
start "" "%~dp0TaskbarWidgets.exe"
exit /b 0
