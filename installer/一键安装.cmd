@echo off
setlocal
chcp 65001 >nul
set "SRC=%~dp0"
set "TARGET=%LOCALAPPDATA%\Programs\CodexTokenGlass"
echo 正在安装 Codex Token Glass 到 %TARGET% 并配置开机自动启动...
powershell -NoProfile -ExecutionPolicy Bypass -Command "& '%SRC%setup-helper.ps1' -Action StopExisting -InstallDir '%TARGET%'; New-Item -ItemType Directory -Path '%TARGET%' -Force | Out-Null; Copy-Item -Path '%SRC%*' -Destination '%TARGET%' -Recurse -Force; & '%TARGET%\setup-helper.ps1' -Action Configure -InstallDir '%TARGET%' -EnableAutoStart"
if errorlevel 1 (
    echo.
    echo 安装未完成，请查看上方提示信息。
    pause
    exit /b 1
)
echo.
echo 安装完成！Codex Token Glass 已设为开机自动启动并已在后台运行。
echo 打开 Codex 桌面端即可看到状态条。
pause
