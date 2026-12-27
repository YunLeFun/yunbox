# 云匣 YunBox · Windows 原生客户端

基于 **WinUI 3 + Windows App SDK 1.8（C# / .NET 10）** 构建的 Windows 11 原生桌面客户端，镜像 `apps/macos` 的分层架构，复用 `packages/cli` 的版本化 JSON 协议。

## 结构

- `src/YunBox.Core`：独立于 UI 的核心层（可 `dotnet test`），包含 CLI JSON 模型、进程运行器与 Windows PATH/Git 环境适配、OID 内容导出与差异读取、SHA-256 检查缓存、最近/固定仓库、推送历史与被拦截记录、双语词条。
- `src/YunBox.Desktop`：WinUI 3 Fluent Design 2 原生桌面客户端：
  - **视觉与交互**：Mica / Acrylic 材质、一体化自定义标题栏、跟随系统/浅色/深色即时切换、中英双语、高分屏 PerMonitorV2 DPI、拖拽打开仓库、快捷键（`Ctrl+O` / `Ctrl+R` / `Ctrl+Shift+C` / `Ctrl+1..9`）。
  - **功能对等 macOS**：多仓库侧边栏（最近被拦截 / 已固定 / 最近仓库）、Git pack 与 LFS 预算概览卡片、文件明细筛选与搜索、**图片对比（并排 / 滑块 / 切换）**、**文本差异（统一 / 分栏）**、素材类型与 LFS 规则预设、腾讯云 COS / Cloudflare R2 / AWS S3 / MinIO 存储接入与 AI 提示词复制、推送保护历史、4 步新手引导。
  - **Windows 系统级体验**：原生 Win32 系统托盘图标（红点指示禁推状态）+ 24h 时间轴与 7 天概览 Flyout；独立原生推送确认弹窗（`YunBox.Desktop.exe --confirm`），已与 `packages/cli/src/confirm.ts` 打通，支持脱离主界面弹出确认并在找不到可执行文件时自动回退终端提示。
- `tests/YunBox.Core.Tests`：单元测试 + 真实 CLI 与临时 Git 仓库的集成测试。

## 构建与运行

前置要求：**.NET 10 SDK**、**Node.js 22.18+ / 24.11+ / 26+**、**Git for Windows** 和 **Git LFS**。已启用 `WindowsAppSDKSelfContained=true`，运行时无需额外安装 Windows App Runtime。

```powershell
# 前置：先构建 CLI（Core 集成测试与 Debug 运行都依赖 packages/cli/dist/cli.mjs）
pnpm install --frozen-lockfile
pnpm -r --filter '!@yunbox/docs' run build

# 运行 Core 单元测试与真实 CLI 集成测试
dotnet test apps/windows/YunBox.sln

# 构建 Debug
dotnet build apps/windows/YunBox.sln -p:Platform=x64 -c Debug

# 完整打包（生成品牌 ICO + 构建 CLI + 发布 WinUI 3 + 拷贝 cli/dist）
pwsh -File script/build_windows.ps1 -Configuration Release -Run
```

> 若要在终端 `git push` 时自动唤起原生确认窗，可将 `YUNBOX_DESKTOP_BIN` 指向发布目录中的 `YunBox.Desktop.exe`，或安装到 `%LOCALAPPDATA%\Programs\YunBox\YunBox.Desktop.exe`。
