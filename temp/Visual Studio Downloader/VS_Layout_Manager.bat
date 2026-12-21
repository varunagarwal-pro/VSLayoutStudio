@echo off
setlocal
title Visual Studio Offline Layout Manager
rem Usage: VS_Layout_Manager.bat [Update^|Check^|Verify^|Fix^|Clean^|Status] [extra switches]
rem Example: VS_Layout_Manager.bat Update -KeepVersion
set "ACTION=%~1"
if "%ACTION%"=="" set "ACTION=Update"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0VS_Layout_Manager.ps1" -Action %ACTION% %2 %3 %4 %5 %6
set "RC=%ERRORLEVEL%"
echo.
echo Finished with exit code %RC%.
pause
exit /b %RC%
