@echo off
rem restore-windows-native.cmd - the double-click way back from native Mantle: restore-windows-native.ps1 beside it,
rem with -ExecutionPolicy Bypass. Needs no Mantle. Arguments go to the script (e.g. -RestartExplorer).
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0restore-windows-native.ps1" %*
set "MANTLE_RESTORE_CODE=%ERRORLEVEL%"
echo.
if "%MANTLE_RESTORE_CODE%"=="0" (
  echo Windows is back the way it was. You can close this window.
) else (
  echo The taskbar is not confirmed back yet. Run this again, or press Ctrl+Shift+Esc,
  echo select Windows Explorer, then Restart.
)
echo.
pause
exit /b %MANTLE_RESTORE_CODE%
