@echo off
chcp 65001 >nul
setlocal EnableExtensions

rem ============================================================
rem  DisplayCast v0.3.0 卸载程序
rem  功能：结束进程、移除开机自启、清理配置/缓存、删除程序目录
rem ============================================================

title DisplayCast 卸载程序

echo ================================================
echo   DisplayCast 卸载程序
echo ================================================
echo.

echo [1/4] 正在结束 DisplayCast 进程...
taskkill /F /IM DisplayCast.exe >nul 2>&1
if %errorlevel%==0 (
    echo       已结束运行中的 DisplayCast 进程。
) else (
    echo       未发现正在运行的 DisplayCast 进程。
)
echo.

echo [2/4] 正在移除开机自启项...
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "DisplayCast" /f >nul 2>&1
if %errorlevel%==0 (
    echo       已移除开机自启注册表项。
) else (
    echo       未发现开机自启注册表项（可能未启用）。
)
echo.

echo [3/4] 正在清理配置与缓存数据...
set "DATA_DIR=%APPDATA%\DisplayCast"
if exist "%DATA_DIR%" (
    rd /S /Q "%DATA_DIR%" >nul 2>&1
    echo       已删除数据目录：%DATA_DIR%
) else (
    echo       数据目录不存在，无需清理。
)
echo.

echo [4/4] 正在删除程序文件...
echo       提示：请手动删除 DisplayCast.exe 所在目录，或确认删除本脚本所在目录。
set /p "CONFIRM=是否删除程序所在目录（含本卸载脚本）？(Y/N): "
if /I "%CONFIRM%"=="Y" (
    echo       正在删除程序目录...
    cd /d "%~dp0"
    cd ..
    rmdir /S /Q "%~dp0" >nul 2>&1
    echo       程序目录已删除。
) else (
    echo       已跳过删除程序目录，您可稍后手动删除。
)
echo.

echo ================================================
echo   卸载完成！
echo ================================================
echo.
pause
endlocal
