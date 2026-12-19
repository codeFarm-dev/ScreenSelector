<p align="center">
  <img src="Assets/AppIcon.png" alt="ScreenSelector Icon" width="108" />
</p>

<h1 align="center">ScreenSelector · 多屏快切</h1>

<p align="center">
  Windows 11 原生多显示器快速切换与排列工具（WinUI 3 + CCD 原生 API）
</p>

<p align="center">
  <strong>版本：</strong>V1.2.0 &nbsp;|&nbsp; <strong>作者：</strong>代码农场 &nbsp;|&nbsp; <strong>系统：</strong>Windows 10 / 11 (x64)
</p>

---

## ✨ 简介

在 Windows 11 的多屏场景下，系统自带的 `Win + P` 投影菜单只能在「仅电脑屏幕 / 复制 / 扩展 / 仅第二屏幕」之间切换，无法快速单独启用任意屏幕（例如三屏环境下只想打开 3 号屏，或只保留 1 + 3 号屏）。

**ScreenSelector（多屏快切）** 基于 **WinUI 3** 与 Windows 原生 **CCD（Connecting and Configuring Displays）API** 开发，提供类似系统「显示设置」的原生图形界面与仿 Win11 投影样式的托盘快捷菜单，实现任意显示器组合的一键开关与拖拽排列。

---

## 🚀 核心功能

- **任意组合开关屏幕**：枚举所有已连接显示器（含已断开的屏幕），独立开关或点击「仅此屏」一键切换（自动限制至少保留 1 台启用）。
- **自由 2D 拖拽排列**：按真实分辨率比例缩放显示，支持任意上下左右拖拽摆放、边缘/对齐/中心磁吸、主题色虚线参考线与自动防重叠。
- **方向键精准微调**：选中已启用显示器后支持方向键微调位置：
  - 普通方向键：`10px`
  - `Shift + 方向键`：`1px`
  - `Ctrl + 方向键`：`50px`
- **刷新率与多屏布局记忆**：自动持久化每台显示器的刷新率、完整 `TargetMode` 信号参数、分辨率、旋转/缩放及多屏相对位置；切换到不相邻的屏幕组合时自动贴合为相邻。
- **系统设置实时同步**：监听 `WM_DISPLAYCHANGE`、`WM_DPICHANGED` 与 DPI 相关 `WM_SETTINGCHANGE` 消息，在系统设置中修改分辨率、刷新率或缩放比例后自动同步刷新。
- **识别与安全回滚**：支持在各启用屏幕上弹出大号数字标识浮窗；应用新配置后提供 **15 秒确认倒计时**，未确认自动恢复原设置。
- **仿 Win11 投影样式托盘菜单**：
  - 关闭窗口自动隐藏至系统托盘，采用随系统浅色/深色任务栏实时切换的单色线条图标。
  - 右键弹出 Acrylic 圆角飞出面板：上侧动态列出所有显示器（超过 5 台自动在列表内滚动），下侧提供「扩展 / 仅第二屏幕 / 仅主屏幕」（微软 `Segoe Fluent Icons` 双屏图标），底部提供「显示主界面 / 退出」。
- **全局 `Win + O`（可自定义 `O / Y / J / B`）多屏快捷切换器**：在任意屏幕按住 `Win` 并按触发键，在所有启用屏幕右下角同时弹出菜单；按住 `Win` 连按触发键循环选择，松开 `Win` 自动执行，`Esc` 取消。
- **单实例 & 静默驻留**：全局单实例限制避免重复启动；启动时默认隐藏主界面驻留系统托盘，点击托盘左键/右键均弹出菜单，仅选择「显示主界面」打开窗口；支持记住上次窗口位置与大小（无记录时主屏居中显示）。

---

## 🛠️ 技术栈

- **界面框架**：WinUI 3（Windows App SDK `1.6.250108002`）
- **运行时**：.NET 8（`net8.0-windows10.0.19041.0`，`win-x64`，非打包模式）
- **系统 API**：`QueryDisplayConfig`、`SetDisplayConfig`、`DisplayConfigGetDeviceInfo`、`GetDpiForMonitor`、`Shell_NotifyIconW`、`SetWindowSubclass`
- **安装包工具**：Inno Setup 6.4.3（简体中文向导，`lzma2/max` 压缩）

---

## 📁 项目结构

```text
ScreenSelector/
├── Assets/
│   ├── AppIcon.png / AppIcon.ico          # 程序主图标（4:3 Fluent 单屏 + 开关）
│   ├── TrayIconLight.ico / TrayIconDark.ico # 托盘单色线条图标（深/浅任务栏自适应）
│   └── TrayIconPreview.png
├── Models/
│   └── DisplayMonitor.cs                  # 显示器数据模型
├── Services/
│   ├── DisplayConfigNative.cs             # CCD P/Invoke 声明
│   ├── DisplayService.cs                  # 显示器枚举、布局贴合与配置应用
│   ├── DisplayPreferencesService.cs       # 刷新率与相对位置持久化
│   ├── DisplayChangeWatcher.cs            # 系统显示/DPI/主题变更监听
│   ├── TrayIconService.cs                 # 原生系统托盘服务
│   └── StartupService.cs                  # 开机自启动管理
├── installer/
│   └── ScreenSelector.iss                 # Inno Setup 中文安装包脚本
├── App.xaml / App.xaml.cs
├── MainWindow.xaml / MainWindow.xaml.cs   # 主界面与拖拽/微调逻辑
├── TrayFlyoutWindow.xaml / .xaml.cs       # 仿 Win11 投影托盘右键面板
├── IdentifyWindow.cs                      # 屏幕编号识别浮窗
└── ScreenSelector.csproj
```

---

## 🔧 本地构建与打包

### Debug 编译
```powershell
dotnet restore ScreenSelector.csproj
dotnet build ScreenSelector.csproj -c Debug -p:Platform=x64 --no-restore
```

### Release 自包含发布（内置 .NET 8 与 Windows App SDK 运行时）
```powershell
dotnet publish ScreenSelector.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o publish\ScreenSelector-win-x64 --no-restore
```

### 生成单文件中文安装包
```powershell
ISCC.exe installer\ScreenSelector.iss
```
产物输出位置：`publish\ScreenSelector-Setup-V1.2.0.exe`

---

## 📦 安装与卸载

1. 运行 `ScreenSelector-Setup-V1.2.0.exe`，默认免管理员权限安装至 `%LOCALAPPDATA%\Programs\ScreenSelector`。
2. 可按需勾选「创建桌面快捷方式」与「开机自动启动（静默驻留系统托盘）」。
3. 配置文件保存位置：`%LOCALAPPDATA%\ScreenSelector\display_prefs.json`。
4. 卸载时会自动结束运行中的托盘进程并清理自启动注册表项。

---

## 👤 作者

**代码农场** · V1.2.0
