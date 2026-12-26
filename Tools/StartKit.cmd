@echo off
setlocal
cd /d "%~dp0Installer" || exit /b 1
set "LIST=%LOCALAPPDATA%\TouchpanelDirect\Processors.json"
if exist "%LIST%" (
  TouchpanelDirect.exe "%LIST%"
) else (
  TouchpanelDirect.exe
)
if not errorlevel 1 exit /b 0
echo Check ASP.NET Core Runtime 10 x64, the extracted kit and saved processors.
pause
exit /b 1
