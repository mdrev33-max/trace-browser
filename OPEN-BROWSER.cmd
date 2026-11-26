@echo off
setlocal
if not exist "%~dp0bin\TraceBrowser.exe" (
  echo Run build.cmd before launching Trace Browser.
  pause
  exit /b 1
)
start "" /D "%~dp0" "%~dp0bin\TraceBrowser.exe" %*
