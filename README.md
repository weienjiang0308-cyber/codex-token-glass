# Codex Token Glass（V2.0 终极版）

为 Windows 版 Codex 桌面端打造的独立贴附状态条与 iOS 风格交互控制面板：实时显示输出速度（`tok/s`）、Token 用量、缓存命中率，以及按天/周/月汇总的用量统计。

**独立的 Windows 桌面伴随程序**：自动贴附在官方 Codex 窗口底部，**不是 MCP 插件**，不注入、不修改、不替换官方 Codex，也**不需要 API Key**。

---

## 界面预览

![V2.0 三页总览：控制面板、用量设置、用量统计](assets/screenshots/windows/v2.0-overview.png)

*从左到右：控制面板、用量设置、用量统计（三页统一 500×932 圆角卡片与苹果风交互动画）。*

![底部彩色状态条与控制面板](assets/screenshots/windows/v2.0-panel-with-strip.png)

---

## 一键安装（推荐）

系统要求：**Windows 10/11 x64**，已安装官方 Codex 桌面端。无需另装 .NET 运行时，无需管理员权限。

1. 前往 [Releases](https://github.com/weienjiang0308-cyber/codex-token-glass/releases/latest) 下载 **`CodexTokenGlass-Setup-x64.exe`**。
2. 双击运行安装向导（**全程免管理员权限**），安装完成后自动：
   - 安装到当前用户目录 `%LOCALAPPDATA%\Programs\CodexTokenGlass`；
   - 注册当前用户开机登录自启任务（`Codex Token Glass Watcher`），后台静默运行；
   - 打开官方 Codex 窗口时自动贴附到底部，无需每次手动启动；
   - 支持在 Windows「应用和功能」中一键卸载（卸载时自动清理开机自启任务，并保留您的历史统计数据）。

### 绿色便携版 / 脚本安装

- 如需免安装便携包，可在 [Releases](https://github.com/weienjiang0308-cyber/codex-token-glass/releases/latest) 下载 `CodexTokenGlass-win-x64.zip`（内置 `CodexStatusbar.exe`、`一键安装.cmd` 与 `一键卸载.cmd`），并用 `SHA256SUMS.txt` 校验完整性。
- 命令行安装：

```powershell
.\install.ps1 -Language zh -GlassTransparency 80
```

---

## 核心功能

- **实时状态条（贴附 Codex 底部）**：实时显示 `tok/s` 输出速度、Token 总量、缓存命中率，任务运行中带彩虹流光动画与状态圆点（工作中蓝 / 就绪绿 / 等待灰），一眼分辨模型是在运行还是卡顿。
- **iOS 风格三页交互面板 + 弹簧打断动画**：
  - **控制面板**：2×2 速度方块（平均速度 / 最近一次 / 峰值 / 已计时）、当前对话名称、Token 明细、上下文占用百分比及首字延迟（TTFT）。
  - **用量设置**：上下文窗口大小与自动压缩阈值配置（带原值备份与一键恢复）、透明状态条/明细显示开关、中英文切换。
  - **用量统计**：按「本对话 / 今天 / 本周 / 本月」维度汇总总 Token、请求次数、缓存命中率、按模型与日期分组，支持导出 JSON 与本地月度归档。
- **按「模型 + 线路」分段记账**：切换模型或线路自动开启新段，互不污染；统计页保留完整总账。
- **开箱即用**：单文件自带 .NET 10 运行时与内置字体（Inter、Noto Sans SC、站酷快乐体），低分屏自动回退微软雅黑 UI 保证清晰度。

---

## 数据位置与隐私安全

- **100% 本地只读解析**：只读取本机 Codex 会话日志与窗口布局，不上传对话内容，不修改 Codex 登录凭据或模型权限。
- **程序与数据分离**（卸载/重装不丢数据）：
  - 程序文件：`%LOCALAPPDATA%\Programs\CodexTokenGlass`
  - 统计归档与设置：`%LOCALAPPDATA%\CodexStatusbar\`（含 `monthly-api-equivalent.json`、`settings.json`）
  - 外观偏好：`%USERPROFILE%\.codex\codex-token-glass\ui.json`
- 只有当你在「用量设置」页主动修改并保存上下文窗口或压缩阈值时，才会写入 Codex 配置并保留原值备份。

---

## 本地构建与打包

需要 .NET 10 SDK 与 Inno Setup 6（打包一键安装器）：

```powershell
# 仅构建单文件可执行程序
.\build.ps1 -SkipTest

# 完整测试 + 打包 CodexTokenGlass-Setup-x64.exe、便携 ZIP 与 SHA256SUMS.txt
.\package-release.ps1
```

---

## 致谢与许可

- 基于 [dongyue-19/codex-statusbar](https://github.com/dongyue-19/codex-statusbar) 修改，保留上游 MIT 许可及署名（见 `LICENSE-codex-token-overlay`）。
- 图形材质使用 [LiquidGlass](https://github.com/shayann07/liquidglass)，内置字体遵循 SIL OFL 1.1（详见 `THIRD-PARTY-NOTICES.md`）。
- 本项目以 MIT 许可开源（见 `LICENSE`）。
