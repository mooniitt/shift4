# Shift4

极简、原生、零第三方依赖的跨平台截屏、箭头标注与区域 MP4 录屏工具。

不引入 Electron / FFmpeg 等重型运行时，采用 **Monorepo 双原生架构**：
- **macOS**：纯 Swift（AppKit / QuartzCore / ScreenCaptureKit / AVFoundation / Carbon）
- **Windows**：纯 C# / .NET 8（WPF / Win32 / Media Foundation）

---

## 核心特性

- **瞬时定格，所见即所得**：支持多显示器与独立高 DPI / Retina 缩放，毫秒级定格鼠标所在屏幕，输出原屏物理分辨率图像。
- **应用窗口自动识别与穿透遮挡**：框选态鼠标悬停自动高亮应用窗口边界，单击选中后**自动穿透前方遮挡窗口**，实时预览并截取/录制干净无遮挡的目标应用本身（双击一步复制，按住拖拽无缝切换为自由框选）。
- **极简标注交互**：框选后支持四角圆弧手柄缩放、边框平移、框内绘制渐粗实心红箭头（`#FF3B30`）及撤销；移出选区边框自动变绿，点击框外即复制到剪贴板。
- **零依赖高清 MP4 录屏**：选区上方一键开录 → 3 秒穿透倒计时 → 30fps H.264 高清录制（自动排除自身红框与控制条）→ 移出选区点击即停，自动保存至桌面并复制视频文件到剪贴板，可直接粘贴发送。
- **极轻常驻后台**：仅驻留菜单栏 / 系统托盘，图标随「空闲 / 倒计时 / 录制中」状态实时切换，支持一键暂停或恢复 `Shift + 4` 快捷键。

---

## 操作与快捷键速查

| 场景 | 操作 | 效果 |
| --- | --- | --- |
| **全局触发** | `Shift + 4`（或点击托盘/菜单栏） | 空闲时开始截屏；框选中取消；倒计时取消录屏；录制中停止并保存 |
| **吸附应用窗口** | 框选态悬停窗口后 **单击** / **双击** | 单击选中并**穿透遮挡**进入标注/录屏态；双击一步直接复制无遮挡窗口 |
| **自由框选** | 任意位置 **按住拖拽**（≥ 4px） | 自由划出自定义矩形选区 |
| **全屏截取** | 框选态在空白桌面处 **双击** | 直接截取当前显示器全屏并复制到剪贴板 |
| **调整选区** | 拖拽 **四角圆弧手柄** / 拖拽 **选区边框** | 等比/自由缩放选区（最小 24×24）或整体平移选区 |
| **箭头标注** | 框选完成后在 **选区内拖拽** | 绘制渐粗实心红色箭头 |
| **撤销标注** | `Cmd + Z`（macOS）/ `Ctrl + Z`（Windows） | 撤销上一条箭头 |
| **确认复制** | **点击选区外**（边框变绿时）/ 框内双击 / `Enter` / `Space` | 高清合成箭头并复制到系统剪贴板 |
| **取消截屏** | `Esc` / 鼠标右键 / 再按 `Shift + 4` | 关闭截屏浮层 |
| **开始录屏** | 点击选区上方 **「录屏」** 胶囊按钮 | 3 秒穿透倒计时后开始录制该区域 |
| **停止录屏** | **点击选区外**（边框变绿时）/ 点 **「停止」** / `Shift + 4` | 保存 MP4 到桌面并复制视频文件到剪贴板 |
| **取消录屏** | 点控制条 **「取消」** 或右侧 **「✕」** | 中止录制并丢弃临时文件 |

---

## 双端能力与规格对比

| 项目 | macOS 端 | Windows 端 |
| --- | --- | --- |
| **系统要求** | macOS 14.0+（Apple Silicon） | Windows 10 2004 (Build 19041)+ / Windows 11 (x64) |
| **技术栈** | Swift / AppKit / ScreenCaptureKit / AVFoundation | C# / .NET 8 WPF / Win32 / Media Foundation |
| **外部依赖** | 无（纯系统框架） | 无（免装 FFmpeg，发布版自包含单文件 `.exe`） |
| **截图剪贴板** | 无损 PNG | Bitmap + 无损 PNG 双格式（兼容各类聊天与办公软件） |
| **录屏规格** | 30fps · H.264 · 2–16 Mbps 自适应码率 · 单边最高 2560px · 含光标 · 无音频 | 30fps · H.264 · 2–16 Mbps 自适应码率 · 单边最高 2560px · 含光标 · 无音频 |
| **录屏排除自身窗** | `SCContentFilter` 排除自身进程 / 独立窗口穿透捕获 | `WDA_EXCLUDEFROMCAPTURE` + 外扩 3px 边框 / `PrintWindow` 独立窗口穿透 |
| **视频输出** | 桌面 `Shift4_yyyyMMdd_HHmmss.mp4` + 写入剪贴板文件对象 | 桌面 `Shift4_yyyyMMdd_HHmmss.mp4` + 写入剪贴板文件列表（`CF_HDROP`） |

---

## 获取与使用

### Windows
1. 前往仓库的 **[Actions → Build Windows](https://github.com/mooniitt/shift4/actions/workflows/build-windows.yml)**，进入最新一次成功的构建，下载底部产物 `Shift4-win-x64` 并解压得到 `Shift4.exe`（免安装，无需额外安装 .NET 运行时）；或前往 Releases 页面下载。
2. 双击运行 `Shift4.exe`，程序将在右下角系统托盘常驻（内置单实例保护，不会重复启动）：
   - **左键单击**托盘图标：快速触发截屏 / 停止录制
   - **右键单击**托盘图标：打开菜单（截屏、暂停/恢复 `Shift+4`、退出）
3. 如首次运行出现 Windows SmartScreen 拦截（因个人项目未购买商业代码签名证书），点击 **「更多信息 → 仍要运行」** 即可。

### macOS
1. 参考下方「本地构建」编译出 `macos/Shift4.app`，可将其拖入 `/Applications` 使用。
2. 首次启动需在 **「系统设置 → 隐私与安全性 → 屏幕录制」** 中勾选允许 `Shift4`（也可通过顶部菜单栏图标内的 **「打开屏幕录制权限设置…」** 一键直达）。

---

## 本地构建与发版

### macOS 本地构建
环境要求：macOS 14.0+、已安装 Xcode Command Line Tools（`swiftc`）。

```bash
cd macos
./build.sh
# 构建产物：macos/Shift4.app（已自动本地 ad-hoc 签名）
```

### Windows 本地构建
环境要求：Windows 10/11、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```powershell
cd windows
.\build.ps1
# 构建产物：windows\dist\Shift4.exe（win-x64 自包含单文件）
```

### GitHub Actions 自动构建与发布
仓库已配置 `.github/workflows/build-windows.yml`：
- 推送代码至 `main` 分支或手动触发 `workflow_dispatch` 时，自动在 `windows-latest` 上编译并上传 `Shift4-win-x64` 产物。
- 推送 `v*` 版本标签时，自动创建 GitHub Release 并附带 `Shift4.exe`：

```bash
git tag v1.0.0
git push origin v1.0.0
```

---

## 项目结构

```text
shift4/
├── .github/workflows/
│   └── build-windows.yml               # Windows 自动编译与 Tag 发版工作流
├── macos/                              # macOS 原生 Swift 实现
│   ├── build.sh                        # 一键编译与本地签名脚本
│   ├── Resources/
│   │   ├── AppIcon.icns
│   │   └── Info.plist
│   └── Sources/
│       ├── main.swift                  # 无 Dock 图标应用入口
│       ├── AppDelegate.swift           # 菜单栏、剪贴板与主状态机
│       ├── HotKeyManager.swift         # Carbon 全局 Shift+4 快捷键
│       ├── ScreenCaptureService.swift  # ScreenCaptureKit 多屏抓拍与缓存预热
│       ├── VideoRecorderService.swift  # SCStream + AVAssetWriter H.264 录屏
│       ├── SelectionOverlayWindow.swift # CALayer 定格框选、缩放与箭头合成
│       ├── RecordingOverlay.swift      # 倒计时、红绿虚线框与悬浮控制条
│       ├── ArrowGeometry.swift         # 渐粗实心箭头矢量计算
│       └── ToastHUD.swift              # 锚定选区的轻量悬浮通知
└── windows/                            # Windows 原生 .NET 8 WPF 实现
    ├── build.ps1                       # Windows 单文件发布脚本
    ├── Shift4.csproj                   # .NET 8 (WPF + WinForms NotifyIcon)
    ├── app.manifest                    # PerMonitorV2 高 DPI 声明
    ├── Resources/
    │   └── AppIcon.ico                 # 多分辨率应用图标
    └── src/
        ├── App.xaml / App.xaml.cs      # 单实例保护、系统托盘与主状态机
        ├── Native/
        │   ├── Win32.cs                # Monitor/DPI/GDI/HotKey/Hook/Affinity 互操作
        │   └── MediaFoundation.cs      # 零依赖 Media Foundation COM 封装
        ├── Geometry/
        │   └── ArrowGeometry.cs        # 与 macOS 一致的渐粗箭头矢量构造
        ├── Services/
        │   ├── HotKeyManager.cs        # RegisterHotKey 全局 Shift+4 管理
        │   ├── GlobalMouseHook.cs      # WH_MOUSE_LL 全局鼠标监听
        │   ├── ScreenCaptureService.cs # 多屏高 DPI 瞬时定格抓屏
        │   └── VideoRecorderService.cs # 30fps H.264 区域录屏（含光标、自动回退软编）
        └── UI/
            ├── SelectionOverlayWindow.xaml / .cs # 定格框选、缩放、平移与箭头标注
            ├── RecordingOverlayController.cs     # 穿透虚线框、控制条与 3 秒倒计时
            ├── PillActionButton.cs               # 胶囊按钮与圆形关闭按钮
            └── ToastHUD.cs                       # 无焦点穿透悬浮通知
```

---

## 常见问题

- **需要输入 `$` 或 `￥` 符号时怎么办？**  
  点击菜单栏 / 系统托盘图标，选择 **「快捷键 Shift+4：已启用（点击暂停）」** 即可临时释放按键，需要时再一键恢复。
- **macOS 重新编译后提示缺少屏幕录制权限？**  
  由于本地使用 ad-hoc 签名，重新构建后系统可能视其为新签名应用；在「系统设置 → 隐私与安全性 → 屏幕录制」中选中旧的 `Shift4` 点击减号移除，再重新勾选添加即可。
- **录屏时红框和控制条会被录进去吗？**  
  不会。macOS 通过 `SCContentFilter` 排除自身进程窗口；Windows 10 2004+ / Windows 11 通过 `WDA_EXCLUDEFROMCAPTURE` 原生排除自身浮窗，同时虚线框外扩 3px 位于选区之外，保证画面干净无遮挡。
