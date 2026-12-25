@echo off
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] .NET Framework 4.x C# compiler not found at "%CSC%".
    exit /b 1
)

echo Building single-file RgbControlTool.exe...
"%CSC%" /nologo /optimize+ /target:winexe ^
    /out:"%~dp0RgbControlTool.exe" ^
    /win32icon:"%~dp0src\app.ico" ^
    /resource:"%~dp0src\SmbusPIIX4.bin",SmbusPIIX4.bin ^
    /resource:"%~dp0src\PawnIOLib.dll",PawnIOLib.dll ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    "%~dp0src\RgbControlTool.cs"

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)
echo [OK] Built "%~dp0RgbControlTool.exe" successfully.
