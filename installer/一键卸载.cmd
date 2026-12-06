@echo off
setlocal
chcp 65001 >nul
set "TARGET=%LOCALAPPDATA%\Programs\CodexTokenGlass"
echo 正在停止 Codex Token Glass 并移除开机自动启动...
if exist "%TARGET%\setup-helper.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%TARGET%\setup-helper.ps1" -Action Uninstall -InstallDir "%TARGET%"
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup-helper.ps1" -Action Uninstall -InstallDir "%TARGET%"
)
if exist "%TARGET%" rmdir /s /q "%TARGET%"
echo.
echo 卸载完成！已移除程序文件与开机自启任务（保留您的 Codex 账号与对话配置）。
pause
