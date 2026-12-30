# Shift4

极简、原生、零第三方依赖的跨平台截屏、箭头标注与区域 MP4 录屏工具，同时提供 **macOS (Swift / AppKit / ScreenCaptureKit)** 与 **Windows (C# / .NET 8 WPF / Win32 / Media Foundation)** 双原生实现。

## 核心交互（双端一致）

- **全局快捷键 `Shift + 4`**：
  - 空闲态：瞬时定格鼠标所在显示器（支持多屏与独立高 DPI 缩放）。
  - 框选态：再次按 `Shift + 4` / `Esc` / 右键取消；双击直接截取当前全屏。
  - 录屏倒计时中：取消录屏；正式录屏中：停止并保存。
  - 托盘 / 菜单栏支持一键暂停或恢复快捷键（方便输入 `$` / `￥`）。
- **框选与箭头标注**：
  - 拖拽划出选区后，支持**四角圆弧手柄缩放**与**边框拖动平移**。
  - 框内拖拽绘制**渐粗实心红箭头**（`#FF3B30`），支持 `Cmd + Z`（macOS）/ `Ctrl + Z`（Windows）撤销。
  - 鼠标移出选区时边框变绿，**点击框外**（或框内双击 / `Enter` / `Space`）立即以原屏物理分辨率合成并复制到剪贴板。
- **选区 MP4 录屏**：
  - 点击选区正上方 **「录屏」** 胶囊按钮 → 3 秒穿透倒计时 → 30fps H.264 高清录屏（自动排除自身红框与控制条）。
  - 录制中移出选区边框变绿，**点击框外**、点控制条 **「停止」** 或按 `Shift + 4` 即结束。
  - 自动保存至桌面 `Shift4_yyyyMMdd_HHmmss.mp4` 并将视频文件写入系统剪贴板，可直接粘贴发送。

## 目录结构

```text
shift4/
├── macos/       # macOS 原生 Swift 版 (macOS 14.0+, Apple Silicon)
├── windows/     # Windows 原生 .NET 8 WPF 版 (Windows 10 2004+ / Windows 11)
└── .github/     # GitHub Actions Windows 自动编译与发版工作流
```

## 本地构建

### macOS
要求：macOS 14.0+、已安装 Xcode Command Line Tools（`swiftc`）。
```bash
cd macos
./build.sh
# 产物：macos/Shift4.app
```

### Windows
要求：Windows 10 2004+ / Windows 11、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。
```powershell
cd windows
.\build.ps1
# 产物：windows\dist\Shift4.exe（免安装自包含单文件）
```

> 也可直接前往仓库的 **GitHub Actions → Build Windows** 下载自动编译好的 `Shift4-win-x64`（内含免安装单文件 `Shift4.exe`）。
