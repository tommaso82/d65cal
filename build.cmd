@echo off
setlocal
cd /d "%~dp0"
if not exist ".temp" mkdir ".temp"
if not exist "verifiche" mkdir "verifiche"
if not exist "sessioni" mkdir "sessioni"
if not exist "letture" mkdir "letture"
set "TEMP=%CD%\.temp"
set "TMP=%TEMP%"
set "COMPLUS_EnableDiagnostics=0"
set "FW=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%FW%\csc.exe"
set "WPF=%FW%\WPF"
set "OPTS=/noconfig /nostdlib+ /nologo /codepage:65001 /optimize+ /platform:x64 /r:mscorlib.dll,System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.Xaml.dll,%WPF%\WindowsBase.dll,%WPF%\PresentationCore.dll,%WPF%\PresentationFramework.dll"
set "CORE=src\Core\*.cs src\Hardware\*.cs src\Calibration\*.cs src\WpfUi\*.cs"

echo [1/3] Compilazione D65Cal.exe (WPF nativo x64)...
"%CSC%" %OPTS% /target:winexe /main:D65Cal.AppMain /out:D65Cal.exe %CORE% || exit /b 1

echo [2/3] Compilazione Test.exe...
"%CSC%" %OPTS% /target:exe /main:D65Cal.Tests /out:Test.exe %CORE% src\Tests\*.cs || exit /b 1

echo [3/3] Esecuzione test automatici...
Test.exe
exit /b %errorlevel%
