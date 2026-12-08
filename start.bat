@echo off
chcp 65001 >nul
cd /d "%~dp0"

echo.
echo   ReportBox - 医院报表工具
echo   浏览器打开 http://localhost:5020   账号 admin / admin123
echo   关闭本窗口即停止服务
echo.

dotnet run --urls http://localhost:5020

echo.
echo 服务已退出，按任意键关闭。
pause >nul
