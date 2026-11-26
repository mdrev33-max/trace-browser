@echo off
setlocal
set "TRACE_COMPILER=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%TRACE_COMPILER%" set "TRACE_COMPILER=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%TRACE_COMPILER%" (
  echo The .NET Framework C# compiler was not found. Install .NET Framework 4.8.
  exit /b 1
)
if not exist "%~dp0bin" mkdir "%~dp0bin"
"%TRACE_COMPILER%" /nologo /target:winexe /optimize+ /codepage:65001 /warn:4 /out:"%~dp0bin\TraceBrowser.exe" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Net.Http.dll /reference:System.Core.dll "%~dp0src\*.cs"
if errorlevel 1 exit /b 1
copy /y "%~dp0runtime.config" "%~dp0bin\TraceBrowser.exe.config" >nul
echo Built bin\TraceBrowser.exe
