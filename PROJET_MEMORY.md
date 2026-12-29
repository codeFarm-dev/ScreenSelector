# ScreenSelector - 项目记忆 (PROJET_MEMORY.md)

## 1. 项目概述
- **项目名称**：ScreenSelector（中文名：**多屏快切**）
- **远程仓库**：`https://github.com/codeFarm-dev/ScreenSelector.git`
- **定位**：Windows 11 原生多显示器快速切换与排列工具（类似系统“显示设置”图形界面）。
- **核心痛点**：解决 Windows `Win+P` 投影菜单只能在“仅主屏 / 复制 / 扩展 / 仅第二屏”间切换，无法快速单独启用任意屏幕（例如只开 3 号屏、只开 1+3 号屏）的问题。
- **技术栈**：C# + WinUI 3（Windows App SDK 1.6）+ .NET 8（`net8.0-windows10.0.19041.0`），非打包模式（`WindowsPackageType=None`），直接调用 `user32.dll` 的 CCD（Connecting and Configuring Displays）原生 API。

## 2. 环境与约定（遵循 `D:\workspace\readme.txt`）
- **.NET SDK**：使用 `D:\workspace\env\dotnet\dotnet.exe`（当前版本 `8.0.428`），系统 PATH 中无 SDK，只有 Runtime 8.0.34。
- **NuGet 缓存**：`NUGET_PACKAGES=D:\workspace\env\nuget\packages`（避免占用 C 盘空间）。
- **备用代理**：如拉包较慢可使用 `http://Variazioni:Rubbishcar_37@selink.site:61000`。
- **同步忽略**：`bin/`、`obj/` 等构建产物建议保持不进版本管理/同步。

## 3. 架构与模块
- `ScreenSelector.csproj`：WinUI 3 .NET 8 非打包项目配置（`x64`）。
- `app.manifest`：Per-Monitor V2 DPI 感知与 Windows 10/11 兼容性声明。
- `App.xaml` / `App.xaml.cs`：应用入口与 WinUI 3 资源初始化。
- `Models/DisplayMonitor.cs`：显示器视图模型/数据模型（唯一标识、序号、友好名称、连接技术、启用状态、主屏标志、像素坐标与分辨率、刷新率、缩放/旋转）。
- `Services/DisplayConfigNative.cs`：CCD P/Invoke 结构体、枚举与函数声明（`QueryDisplayConfig`, `SetDisplayConfig`, `DisplayConfigGetDeviceInfo`）。
- `Services/DisplayService.cs`：显示器枚举、拓扑去重与匹配、快照与恢复、布局规范化（主屏归零 `(0,0)`、连通性检测与不相邻自动贴合）、保留刷新率/分辨率与相对位置的配置应用。
- `Services/DisplayPreferencesService.cs`：将每台显示器的刷新率分数、完整 `TargetMode` 信号参数、分辨率、旋转/缩放及多屏相对坐标持久化保存到 `%LOCALAPPDATA%\ScreenSelector\display_prefs.json`。
- `Services/DisplayChangeWatcher.cs`：通过 `comctl32.dll` `SetWindowSubclass` 在主窗口监听 `WM_DISPLAYCHANGE`、`WM_DPICHANGED` 与 DPI 相关 `WM_SETTINGCHANGE` 消息，实时感知系统显示设置变更。
- `Services/StartupService.cs`：通过当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 管理开机自启动（无需管理员权限，启动参数携带 `--minimized` 静默驻留系统托盘）。
- `Services/WinOHotkeyService.cs`：全局 `WH_KEYBOARD_LL` 低级键盘钩子，拦截 `Win + O`（抑制系统保留行为并防止松开 `Win` 弹出开始菜单），支持按住 `Win` 连按 `O` 循环切换、`松开 Win` 自动提交、`Esc` 取消。
- `Services/WindowStateService.cs`：将主窗口上次的位置与大小持久化至 `%LOCALAPPDATA%\ScreenSelector\window_state.json`。
- `Services/HotkeySettingsService.cs`：持久化保存快捷菜单触发字母键（`Win + O / Y / J / B`，默认 `O`）至 `%LOCALAPPDATA%\ScreenSelector\hotkey_settings.json`。
- `Services/DisplayProfilesService.cs`：持久化保存扩展模式记忆（上次扩展模式启用的屏幕组合、主屏与相对位置）及用户自定义多屏配置至 `%LOCALAPPDATA%\ScreenSelector\display_profiles.json`（不保存分辨率、刷新率与缩放）。
- `MainWindow.xaml` / `MainWindow.xaml.cs`：Mica 材质主窗口，包含：
  - 交互式多屏排列画布（按真实分辨率比例缩放、拖拽排序、边缘自动吸附、点击选中）；
  - 屏幕启用/断开开关列表（禁止关闭最后一块启用屏幕、一键设为主屏）；
  - 快捷操作（识别、刷新、撤销更改、应用）；
  - 应用后 15 秒安全回滚倒计时对话框（保留 / 恢复）。
- `IdentifyWindow.cs`：无边框置顶数字标识浮窗，用于在各启用屏幕上临时显示大号编号。
- `Services/TrayIconService.cs`：零第三方依赖的 Win32 原生系统托盘图标服务（`Shell_NotifyIconW`），支持左键/双击恢复主窗口、右键弹出 Win11 投影风格飞出面板及 Explorer 重启自动恢复图标。
- `TrayFlyoutWindow.xaml` / `TrayFlyoutWindow.xaml.cs`：仿 Windows 11 投影（`Win+P`）菜单样式的 Acrylic 材质圆角飞出面板。上侧动态列出所有已连接显示器（点击仅在该屏显示），下侧提供「扩展」「仅第二屏幕」「仅主屏幕」（带左侧蓝色竖条选中指示），底部为「显示主界面」和「退出」，失焦或按 `Esc` 自动收起。
- `Assets/AppIcon.png` / `Assets/AppIcon.ico`：自绘 Windows 11 Fluent 风格单屏 + 切换开关图标（含 `16`~`256` 多尺寸透明 PNG-in-ICO），用于 EXE 图标、快捷方式与主窗口图标。
- `Assets/TrayIconLight.ico` / `Assets/TrayIconDark.ico`：单独绘制的 Windows 11 系统托盘单色线条图标（线条显示器 + 线条圆形电源开关，含 `16`~`64` 多尺寸透明帧），随系统任务栏浅色/深色主题自动切换（并在 `ImmersiveColorSet` 主题变更时实时更新）。

## 4. 构建与运行
- 本地 `NuGet.Config` 已显式指定 `https://api.nuget.org/v3/index.json`（避免系统未配置包源导致 `NU1100`）。
- 构建命令（PowerShell）：
  ```powershell
  $env:DOTNET_ROOT='D:\workspace\env\dotnet'
  $env:NUGET_PACKAGES='D:\workspace\env\nuget\packages'
  & 'D:\workspace\env\dotnet\dotnet.exe' restore 'd:\workspace\dev\ScreenSelector\ScreenSelector.csproj' --packages 'D:\workspace\env\nuget\packages'
  & 'D:\workspace\env\dotnet\dotnet.exe' build 'd:\workspace\dev\ScreenSelector\ScreenSelector.csproj' -c Debug -p:Platform=x64 --no-restore
  ```
- 输出路径：`d:\workspace\dev\ScreenSelector\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\ScreenSelector.exe`
- 打包方式：`WindowsPackageType=None` + `WindowsAppSDKSelfContained=true`（非打包模式，无需安装 MSIX 或单独安装 Windows App Runtime）。
- **Release 独立发布命令**：
  ```powershell
  $env:DOTNET_ROOT='D:\workspace\env\dotnet'
  $env:NUGET_PACKAGES='D:\workspace\env\nuget\packages'
  & 'D:\workspace\env\dotnet\dotnet.exe' publish 'd:\workspace\dev\ScreenSelector\ScreenSelector.csproj' -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o 'd:\workspace\dev\ScreenSelector\publish\ScreenSelector-win-x64' --no-restore
  ```
- 发布产物：
  - 安装包：`d:\workspace\dev\ScreenSelector\publish\ScreenSelector-Setup-V1.0.0.exe`（约 `42.6 MB`，Inno Setup 6.4.3 `lzma2/max` 压缩，免管理员权限默认安装至 `%LOCALAPPDATA%\Programs\ScreenSelector`）
  - 目录：`d:\workspace\dev\ScreenSelector\publish\ScreenSelector-win-x64\`（约 `159.4 MB`，已内置 .NET 8 与 Windows App SDK 运行时，零环境依赖）
  - 压缩包：`d:\workspace\dev\ScreenSelector\publish\ScreenSelector-win-x64.zip`（约 `60.9 MB`）
- **Inno Setup 安装包打包**：
  - 工具路径：`D:\workspace\env\InnoSetup\ISCC.exe`（6.4.3）
  - 脚本路径：`d:\workspace\dev\ScreenSelector\installer\ScreenSelector.iss`
  - 命令：`& 'D:\workspace\env\InnoSetup\ISCC.exe' 'd:\workspace\dev\ScreenSelector\installer\ScreenSelector.iss'`
  - **发布上传约定**：每次打包完成后，默认将生成的 `ScreenSelector-Setup-V*.exe` 上传复制至 `\\Mark5\程序安装\tools`。
- **默认安装包上传目录**：每次打包生成安装包（`ScreenSelector-Setup-V*.exe`）后，默认自动上传一份至共享目录 `\\Mark5\程序安装\tools`。

## 5. 变更记录
- **2026-12-19**：初始化项目，确认 `D:\workspace\env\dotnet`（.NET SDK 8.0.428）和 `D:\workspace\env\nuget\packages` 环境；采用 WinUI 3 + .NET 8 + CCD 原生 API 方案搭建项目骨架。
- **2026-12-19**：完成全部核心模块（`DisplayConfigNative.cs`、`DisplayService.cs`、`DisplayMonitor.cs`、`IdentifyWindow.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`NuGet.Config`），修复 `DisplaySnapshot` 可访问性与 WinAppSDK 1.6 不支持 `PreferredMinimumWidth/Height` 两处编译问题，`dotnet build` 成功（0 警告 0 错误）。
- **2026-12-19**：修复两项体验与识别问题：
  1. **自由 2D 拖拽 + 可视化边缘吸附**：将排列画布高度增至 `320` 并在缩放计算时留出四周拖拽余量（解决单排显示器撑满高度导致无法上下拖动的问题）；新增 `20px` 边缘/对齐/中心吸附与主题色虚线参考线，松手时自动防重叠并像素级精确贴合。
  2. **原生/最大分辨率准确识别**：新增 `DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE`（`type = 3`）读取每台显示器（含已断开状态）的原生分辨率与刷新率，解决如 Lecoo K2718Q 断开或非原生模式下被回退为 `1920 × 1080` 的问题；当前分辨率低于最大分辨率时同步展示 `（最大 W × H）`。
- **2026-12-19**：实机诊断确认 `DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE` 的枚举值为 `3`（误写为 `9` 导致返回 `ERROR_INVALID_PARAMETER = 87`）。修正后实机返回：`Mi Monitor = 1920×1080 @ 60Hz`，`LECOO K2718Q = 2560×1440 @ 59.95Hz`。
- **2026-12-19**：新增方向键微调选中显示器位置功能（`RootGrid_PreviewKeyDown`）：普通方向键 `10px`，`Shift+方向键` `1px`，`Ctrl+方向键` `50px`；拦截焦点的方向键导航并跳过自动吸附回弹，避免微调被拉回，弹窗打开时自动禁用。
- **2026-12-19**：绘制并集成 Windows 11 Fluent 风格图标（`Assets/AppIcon.png` + `Assets/AppIcon.ico`），设置 `ApplicationIcon`、`appWindow.SetIcon` 与托盘图标；新增关闭窗口隐藏到系统托盘功能（`Services/TrayIconService.cs`），右键托盘菜单动态列出所有已连接显示器（点击立即仅在该屏幕显示）、打开主窗口与退出按钮，`dotnet build` 成功（0 警告 0 错误）。
- **2026-12-19**：修复方向键微调及拖拽松手时 `ToggleSwitch` 闪烁问题：改为局部刷新画布与详情文本（`UpdateMonitorDetailTexts`），不再销毁重建显示器列表控件。
- **2026-12-19**：简化图标设计为单个圆角显示器 + 右下角 Windows 11 风格开启状态切换开关徽章（`Assets/AppIcon.png`、`Assets/AppIcon.ico`），重新嵌入并编译通过。
- **2026-12-19**：将托盘右键菜单重绘为仿 Windows 11 投影（`Win+P`）样式的 WinUI 3 Acrylic 圆角飞出面板（`TrayFlyoutWindow.xaml` / `.cs`）：上侧列出所有显示器（点击即仅显示该屏），下侧提供「扩展」「仅第二屏幕」「仅主屏幕」，底部改为「显示主界面」与「退出」，`dotnet build` 成功（0 警告 0 错误）。
- **2026-12-19**：新增 `DisplayPreferencesService.cs` 持久化每台显示器的刷新率、完整 `TargetMode` 信号参数、分辨率与多屏相对位置；切换屏幕时自动恢复原刷新率（含失败自动降级重试策略）；仅在多屏状态下保存相对位置并据此稳定显示器编号；新增 `EnsureAdjacentLayout` 连通性检查，已相邻的屏幕组合原样保留相对位置，仅在切换到不相邻的屏幕组合时自动贴合为相邻，重新编译通过（0 警告 0 错误）。
- **2026-12-19**：修复点击选中显示器时 `ToggleSwitch` 闪烁问题：新增 `_monitorCards` 与 `UpdateMonitorSelectionStyles()`，在 `SelectMonitor` 中原地更新卡片边框高亮，不再销毁重建显示器列表。
- **2026-12-19**：新增系统显示设置实时同步机制：通过 `DisplayChangeWatcher.cs`（`WM_DISPLAYCHANGE` / `WM_DPICHANGED` / `WM_SETTINGCHANGE`）配合 `500ms` 防抖定时器自动刷新配置，并在窗口切回前台且无未保存修改时同步最新状态；同时通过 `GetDpiForMonitor` 读取并展示每台启用显示器的缩放比例（如 `125%`），重新编译通过（0 警告 0 错误）。
- **2026-12-19**：优化托盘右键飞出面板（`TrayFlyoutWindow`）交互视觉：改用自定义 `Border` 替代默认 `Button` 模板，避免 WinUI 默认 `PointerOver` 状态覆盖选中样式；未选中项悬浮/按下呈现清晰的柔和 Fluent 高亮，选中项始终保留主题蓝描边、左侧蓝色竖条、右侧对勾与蓝底色，悬浮时仅柔和加深底色。底部「显示主界面」「退出」同步优化悬浮与按压反馈。
- **2026-12-19**：调整托盘飞出面板高度策略：窗口高度按实际显示器数量自适应，仅显示器列表区域设置 `MaxHeight="292"`（最多完整显示 5 台显示器），超过 5 台时仅在显示器列表内滚动；下侧模式区（扩展 / 仅第二屏幕 / 仅主屏幕）与底部操作栏始终固定可见。
- **2026-12-19**：修复 5 台以内仍可能出现滚动条的问题：改为直接对 `HeaderBorder`、`MonitorsSection`、`ModesContainer`、`FooterBorder` 调用 `Measure` 精确计算窗口高度；`<= 5` 台时强制关闭滚动条并自适应撑高窗口，`> 5` 台时锁定 5 行高度并仅在显示器列表内启用滚动条。
- **2026-12-19**：修复右键面板分割线上方最后一台显示器悬浮样式被裁切的问题：统一 `MonitorsSection` 底部内边距为 `8`、行间距为 `4`，并增加 `+6px` 逻辑高度余量防止 DPI 取整裁切边框。
- **2026-12-19**：右键面板模式图标改为微软 `Segoe Fluent Icons` 原生图标组合（仿 Windows 11 系统投影菜单）：标题图标使用 `Project`（`EBC6`），「扩展 / 仅第二屏幕 / 仅主屏幕」使用 `DeviceLaptopNoPic`（`E7F8`）+ `TVMonitor`（`E7F4`）双屏明暗组合，并统一左侧图标列宽为 `42px` 对齐。
- **2026-12-19**：主窗口默认宽度由 `940` 调整为 `700`（`700 × 800`）。
- **2026-12-19**：新增开机自启动功能（`Services/StartupService.cs`），主窗口底部增加「开机自启动」开关，写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 并附带 `--minimized` 参数实现开机静默驻留托盘（无需管理员权限），重新编译通过（0 警告 0 错误）。
- **2026-12-19**：完成 Release 自包含发布（`win-x64`，内置 .NET 8 + Windows App SDK 运行时），输出至 `publish\ScreenSelector-win-x64\`（`159.4 MB`）并打包为 `publish\ScreenSelector-win-x64.zip`（`60.9 MB`）。
- **2026-12-19**：新增「关于」弹窗（主界面右上角「关于」图标按钮，含悬停提示），展示使用方法说明、版本号 `V1.0.0` 与作者 `代码农场`，同步写入 `ScreenSelector.csproj` 版本/作者元数据并重新发布 `ScreenSelector-win-x64` 与 `.zip`。
- **2026-12-19**：安装 Inno Setup 6.4.3 至 `D:\workspace\env\InnoSetup\`，编写 `installer\ScreenSelector.iss`，生成单文件安装包 `publish\ScreenSelector-Setup-V1.0.0.exe`（`42.6 MB`），支持免管理员安装、桌面快捷方式、开机自启动选项、覆盖安装/卸载前自动结束进程及清理自启动注册表项。
- **2026-12-19**：单独重绘系统托盘图标为 Windows 11 系统托盘同款单色线条风格（线条显示器 + 圆形电源开关，透明切口隔离），生成深色任务栏白色版 `TrayIconLight.ico` 与浅色任务栏深色版 `TrayIconDark.ico`，支持随 `SystemUsesLightTheme` 和 `WM_SETTINGCHANGE(ImmersiveColorSet)` 实时切换；重新发布并更新 `ScreenSelector-win-x64.zip` 与 `ScreenSelector-Setup-V1.0.0.exe`。
- **2026-12-19**：系统托盘图标调整为 `4:3` 比例平滑抗锯齿线条版本（保留纯 `#000000` / `#FFFFFF` 与 `GetSystemMetricsForDpi` 精准加载），并重新发布更新 `ScreenSelector-win-x64.zip` 与 `ScreenSelector-Setup-V1.0.0.exe`。
- **2026-12-19**：程序主图标 `Assets/AppIcon.png` / `Assets/AppIcon.ico` 同步重绘为 `4:3` 比例单屏 + 开启开关风格，与系统托盘图标视觉统一，重新发布更新全部产物。
- **2026-12-19**：确定中文名称为 **「多屏快切」**，统一更新窗口标题、托盘提示、右键面板标题、关于弹窗、`ScreenSelector.csproj` 的 `Product` 与 Inno Setup `AppVerName`，并重新发布全部产物。
- **2026-12-19**：为 Inno Setup 6.4.3 下载官方 `is-6_4_3` `ChineseSimplified.isl`，将 `installer\ScreenSelector.iss` 安装向导、附加选项、快捷方式与完成启动项全部中文化，重新生成 `publish\ScreenSelector-Setup-V1.0.0.exe`（`42.6 MB`）。
- **2026-12-19**：创建 `.gitignore` 与 `README.md`，初始化 Git 仓库并推送至 `https://github.com/codeFarm-dev/ScreenSelector.git`。
- **2026-12-19**：新增全局 **`Win + O`** 多屏快捷切换器（`Services/WinOHotkeyService.cs` + `TrayFlyoutWindow` 切换器模式）：按住 `Win` 并按 `O` 在所有当前启用显示器右下角同时弹出面板（留 `12px` 边距，仿 Win11 投影菜单位置）；按住 `Win` 不放连按 `O` 依次循环选中所有显示器与「扩展 / 仅第二屏幕 / 仅主屏幕」；松开 `Win` 自动执行选中项（并抑制误弹开始菜单），按 `Esc` 取消；同步更新「关于」弹窗说明，`dotnet build` 成功（0 警告 0 错误）。
- **2026-12-19**：调整系统托盘图标点击逻辑（`TrayIconService.cs`）：左键、双击与右键点击均统一弹出快捷菜单，仅在菜单中选择「显示主界面」时打开主窗口。
- **2026-12-19**：修复 `Win + O` 菜单循环切换选中项时菜单项上下抖动的问题（`TrayFlyoutWindow.xaml.cs`）：固定显示器行高为 `56px`、模式行高为 `42px`，左侧竖条与右侧对勾始终占位并仅切换 `Opacity`，同时统一标题 `FontWeight` 避免字重变化引发基线跳动。
- **2026-12-19**：调整启动行为（`App.xaml.cs`）：无论是否携带 `--minimized` 参数，程序启动时默认均隐藏主界面静默驻留系统托盘，仅在托盘菜单点击「显示主界面」时打开主窗口。
- **2026-12-19**：新增主窗口位置与大小记忆（`Services/WindowStateService.cs`）：显示时优先恢复上次保存且仍在可见屏幕范围内的位置与大小；无记录或位置失效时自动在主屏幕工作区居中显示（默认 `700 × 800`）。
- **2026-12-19**：版本号升级至 **`V1.1.0`**（同步更新 `ScreenSelector.csproj`、关于弹窗、`installer\ScreenSelector.iss`、`README.md`），重新发布 `ScreenSelector-win-x64-V1.1.0.zip` 与中文安装包 `publish\ScreenSelector-Setup-V1.1.0.exe`。
- **2026-12-19**：主界面底部「开机自启动」改为水平同行布局，文案简化为「自启动」，重新发布更新 `V1.1.0` 全部产物。
- **2026-12-19**：移除主界面底部提示文字，新增快捷菜单快捷键自定义（固定 `Win +` 字母下拉框，默认 `O`，可选 `O / Y / J / B`）；新增 `HotkeySettingsService.cs` 持久化配置，`WinOHotkeyService` 支持运行时动态切换按键并同步更新弹出面板提示文案，重新打包 `V1.1.0`。
- **2026-12-19**：收紧主界面底部栏高度为 `32px`（压缩 `ComboBox`、`ToggleSwitch` 与底边距），并重新打包更新 `V1.1.0`。
- **2026-12-19**：新增全局单实例限制（`App.xaml.cs` 中使用命名互斥体 `Local\ScreenSelector_SingleInstance_Mutex`，重复启动时直接静默退出避免多托盘/多钩子冲突）；版本号升级至 **`V1.2.0`**（同步更新 `ScreenSelector.csproj`、关于弹窗、`installer\ScreenSelector.iss`、`README.md`），打包发布 `ScreenSelector-win-x64-V1.2.0.zip` 与中文安装包 `publish\ScreenSelector-Setup-V1.2.0.exe`。
- **2026-12-19**：修复主界面已连接显示器列表切换选中项时其他卡片上下偏移 1px 的问题（`MainWindow.xaml.cs`）：统一固定所有卡片 `BorderThickness="1.5"`，选中切换仅更改 `BorderBrush`，并重新打包 `V1.2.0`。
- **2026-12-19**：移除主界面操作栏左侧「已选：xxx」提示文字（保留按钮右对齐占位），并重新打包更新 `V1.2.0`。
- **2026-12-20**：重新在 `D:\workspace\env\InnoSetup` 安装 Inno Setup 6.4.3（来源 NuGet `Tools.InnoSetup 6.4.3`）及 `is-6_4_3` `ChineseSimplified.isl` 语言包；执行 `V1.2.2` Release 独立发布（`publish\ScreenSelector-win-x64\`，`159.47 MB`）并使用 `ISCC.exe` 重新编译生成中文安装包 `publish\ScreenSelector-Setup-V1.2.2.exe`（`42.65 MB`）。
- **2026-12-20**：新增 `Services/DisplayProfilesService.cs`，实现：① **扩展模式记忆**（由扩展模式切到其他模式或成功应用多屏时自动记住启用的屏幕、主屏与相对位置，切回扩展时仅恢复所记屏幕，避免强制启用全部已连接屏幕导致报错）；② **自定义配置保存**（主界面新增「保存配置」按钮与「已保存的配置」列表，支持自定义名称保存当前屏幕选择、主屏与相对位置，并可载入或删除；配置同步展示在系统托盘菜单与 `Win+O` 快捷切换菜单中，支持循环选中与一键应用）；③ **保护显示参数**：`DisplayService` 中已激活显示器应用时仅更新坐标，不再覆写分辨率、刷新率与缩放；重新启用已断开显示器时优先使用系统实时采集的偏好参数，配置与扩展记忆均不记录/修改分辨率、刷新率与缩放。Debug 编译通过（0 警告 0 错误）。
- **2026-12-20**：版本号升级至 **`V1.3.0`**（同步更新 `ScreenSelector.csproj`、关于弹窗、`installer\ScreenSelector.iss`、`README.md`），执行 Release 独立发布并使用 Inno Setup 6.4.3 编译生成中文安装包 `publish\ScreenSelector-Setup-V1.3.0.exe`（`42.67 MB`）。
- **2026-12-20**：调整托盘菜单与 `Win+O` 快捷切换菜单布局顺序，将「已保存的配置」移动至单屏列表与「扩展 / 仅第二屏幕 / 仅主屏幕」之间，并同步调整 `MainWindow` 中的快捷键循环索引；修复菜单项选中时出现斜线伪影的渲染问题（分离 `Border` 填充层与描边层并使用 `BackgroundSizing="OuterBorderEdge"`、移除左侧竖条负边距、启用 `UseLayoutRounding="True"`）。重新发布并编译生成 `publish\ScreenSelector-Setup-V1.3.2.exe`（`42.66 MB`）。
- **2026-12-20**：确认菜单顺序为单屏列表 → 已保存的配置 → 扩展/仅第二屏/仅主屏；将「已保存的配置」最大可见行数由 `4` 调整为 `5`（与单屏列表一致，超过 `5` 个显示滚动条）；将选中项背景/描边与左侧指示竖条由圆角 `Border` 改用原生 D2D `Rectangle`（`RadiusX/RadiusY` + `UseLayoutRounding`）以彻底消除斜线伪影；版本号升级至 **`V1.3.3`**，重新发布并编译生成 `publish\ScreenSelector-Setup-V1.3.3.exe`（`42.67 MB`）。
- **2026-12-20**：根据实机截图进一步确认斜线伪影为跨多行的共线双倍透明接缝（仅在半透明填充上显现，随填充色变蓝/变灰）；将 `TrayFlyoutWindow` 菜单项与底部按钮的选中/悬浮/按下背景和边框改为视觉一致的不透明（`Alpha=255`）Fluent 色值（菜单底板保留 `DesktopAcrylicBackdrop` 亚克力透视）；版本号升级至 **`V1.3.4`**，重新发布并编译生成 `publish\ScreenSelector-Setup-V1.3.4.exe`（`42.66 MB`）。
- **2026-12-20**：新增约定——每次打包完成后默认将安装包上传至 `\\Mark5\程序安装\tools`，并已将 `ScreenSelector-Setup-V1.3.4.exe` 复制至该共享目录。
- **2026-12-29**：执行 `git fetch origin` 确认 `origin/main` 与本地 `HEAD`（`09275ca`）一致无新提交（保留本地未提交的 `V1.3.4` 变更）；执行 `dotnet restore` + Release 独立发布并重新编译生成 `publish\ScreenSelector-Setup-V1.3.4.exe`（`42.66 MB`），已上传至 `\\Mark5\程序安装\tools\ScreenSelector-Setup-V1.3.4.exe`。
- **2026-12-29**：在托盘菜单底部操作栏新增「息屏」按钮（布局：`显示主界面` | `息屏` | `退出`，图标 `\uE708`，带悬停提示），点击隐藏菜单后延迟 `250ms` 通过 `PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, SC_MONITORPOWER, 2)` 触发物理息屏，晃动鼠标或按键盘即自动唤醒；同步将底部按钮按下态改为不透明 Fluent 色值。版本号升级至 **`V1.3.5`**，编译生成 `publish\ScreenSelector-Setup-V1.3.5.exe`（`42.67 MB`）并已上传至 `\\Mark5\程序安装\tools\ScreenSelector-Setup-V1.3.5.exe`。
- **2026-12-29**：提交代码（`ae7412c`，未包含临时备份目录 `Assets - 副本/` 与 `*_Arrows.*` 备用图标）、创建并推送标签 `v1.3.5` 至 GitHub，并发布 GitHub Release：`https://github.com/codeFarm-dev/ScreenSelector/releases/tag/v1.3.5`（附件 `ScreenSelector-Setup-V1.3.5.exe`，`42.67 MB`）。
- **2026-12-29**：优化托盘及 `Win+O` 快捷弹出菜单视觉与动效（`TrayFlyoutWindow`）：① 切换为 Windows 11 原生 `DesktopAcrylicController`（`Thin` 实时半透明毛玻璃，常驻 `IsInputActive=true`）并保留 DWM 原生 1px 抗锯齿细边框与 8px 圆角阴影（移除 XAML 重复外框）；② 严格跟随 Windows 状态栏亮暗色（`SystemUsesLightTheme`）与系统主题色（`UISettings`），并在 `ImmersiveColorSet` 变更时实时同步；③ 唤出/收起动画升级为 Windows 11 控制中心同款 Fluent 非线性贝塞尔曲线（`FastOutSlowIn` / `Accelerate`），并通过 `DWMWA_TRANSITIONS_FORCEDISABLED` 消除收起末尾停顿。版本号升级至 **`V1.3.6`**，编译发布并生成 `publish\ScreenSelector-Setup-V1.3.6.exe`，已上传至 `\\Mark5\程序安装\tools\ScreenSelector-Setup-V1.3.6.exe` 并发布 GitHub Release `v1.3.6`。
- **2026-12-29**：修复托盘菜单与 `Win+O` 菜单两处动效细节：① 在 `TrayFlyoutWindow` 通过 `SetWindowSubclass` 拦截 `WM_NCACTIVATE` 保持非客户区阴影与边框的激活视觉状态，消除点击外部失焦收起时阴影先突然变淡再下滑的割裂感；② 将 `Win+O` 快捷菜单改为直接复用托盘右键菜单实例 `_trayFlyoutWindow` 及启动预热的常驻窗口池 `_extraSwitcherFlyouts`，关闭统一 `HideFlyout()` 不再销毁重建，彻底消除 `Win+O` 弹出时先闪黑框的问题。版本号升级至 **`V1.3.7`**，打包发布并上传至共享目录与 GitHub Release `v1.3.7`。
- **2026-12-20**：修复多屏/三屏笔记本环境下「仅第二屏幕」和「仅主屏幕」可能同时被选中，以及单外接屏状态下点击「仅主屏幕」无法切回笔记本内屏的问题：
  1. 在 `DisplayConfigNative.cs` / `DisplayMonitor.cs` / `DisplayService.cs` 新增硬件内置屏识别（`INTERNAL` / `eDP` / `LVDS` / `UDI 嵌入式`），统一提供 `DisplayService.ResolvePrimaryMonitor` 与 `ResolveSecondMonitor`：笔记本设备始终以内置屏为绝对主屏幕；台式机（无内置屏）按当前多屏主屏 → 上次扩展记忆主屏 → 多屏布局原点 `(0,0)` → 1 号屏顺序确定主屏；「第二屏幕」先排除基准主屏再选择，确保与「主屏幕」绝对互斥。
  2. 同步更新 `TrayFlyoutWindow.xaml.cs` 与 `MainWindow.xaml.cs`（菜单高亮、托盘切换与 `Win+O` 快捷切换器）统一调用上述解析逻辑。
  3. 版本号升级至 **`V1.3.1`**，编译发布并生成中文安装包 `publish\ScreenSelector-Setup-V1.3.1.exe`（`42.66 MB`），并上传至默认共享目录 `\\Mark5\程序安装\tools\ScreenSelector-Setup-V1.3.1.exe`。
- **2026-12-20**：新增「仅第二屏幕」模式的上次外接屏选择记忆（`DisplayProfilesService.LastSecondOnly` + `DisplayService.SaveSecondOnlySelectionIfSingleExternal`）：每当单屏显示任意非基准主屏幕的外接显示器时（含托盘/快捷键切换、主界面应用确认、或外部系统切换后同步），自动记住该外接屏；下次点击「仅第二屏幕」优先恢复所记忆的外接屏（若未连接则自动回退到其他外接屏，始终与主屏互斥）；主界面 15 秒回滚确认取消时不会污染记忆。版本号升级至 **`V1.3.2`**，编译打包生成 `publish\ScreenSelector-Setup-V1.3.2.exe`（`42.66 MB`）并上传至 `\\Mark5\程序安装\tools\ScreenSelector-Setup-V1.3.2.exe`。
