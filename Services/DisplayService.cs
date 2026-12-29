using System.Runtime.InteropServices;
using ScreenSelector.Models;
using static ScreenSelector.Services.DisplayConfigNative;

namespace ScreenSelector.Services;

internal sealed record DisplaySnapshot(
    DISPLAYCONFIG_PATH_INFO[] Paths,
    DISPLAYCONFIG_MODE_INFO[] Modes);

public sealed class DisplayService
{
    private readonly DisplayPreferencesService _prefs = new();

    internal DisplaySnapshot CaptureSnapshot()
    {
        var (paths, modes) = QueryConfig(QDC_ONLY_ACTIVE_PATHS);
        SavePreferencesFromActive(paths, modes, saveLayoutPositions: paths.Length >= 2);
        return new DisplaySnapshot(paths, modes);
    }

    internal (bool Success, string Message) RestoreSnapshot(DisplaySnapshot snapshot)
    {
        int result = SetDisplayConfig(
            (uint)snapshot.Paths.Length,
            snapshot.Paths,
            (uint)snapshot.Modes.Length,
            snapshot.Modes,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);

        return result == ERROR_SUCCESS
            ? (true, "已恢复原显示设置。")
            : (false, $"恢复显示设置失败（错误码：{result}）。");
    }

    public List<DisplayMonitor> GetMonitors()
    {
        var (allPaths, allModes) = QueryConfig(QDC_ALL_PATHS);
        var (activePaths, activeModes) = QueryConfig(QDC_ONLY_ACTIVE_PATHS);

        // 先整理当前处于启用状态的目标设备
        var activeByTarget = new Dictionary<string, (DISPLAYCONFIG_PATH_INFO Path, DISPLAYCONFIG_SOURCE_MODE? SourceMode, DISPLAYCONFIG_TARGET_MODE? TargetMode)>();
        foreach (var path in activePaths)
        {
            string key = BuildKey(path.targetInfo.adapterId, path.targetInfo.id);
            DISPLAYCONFIG_SOURCE_MODE? sourceMode = null;
            DISPLAYCONFIG_TARGET_MODE? targetMode = null;

            if (path.sourceInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.sourceInfo.modeInfoIdx < activeModes.Length)
            {
                var mode = activeModes[path.sourceInfo.modeInfoIdx];
                if (mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    sourceMode = mode.sourceMode;
                }
            }

            if (path.targetInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.targetInfo.modeInfoIdx < activeModes.Length)
            {
                var mode = activeModes[path.targetInfo.modeInfoIdx];
                if (mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                {
                    targetMode = mode.targetMode;
                }
            }

            activeByTarget[key] = (path, sourceMode, targetMode);
        }

        // 记录当前活跃显示器的刷新率与分辨率；仅在多屏(>=2)状态下覆盖保存相对坐标
        SavePreferencesFromActive(activePaths, activeModes, saveLayoutPositions: activePaths.Length >= 2);

        // 从 QDC_ALL_PATHS 中挑选所有物理可用 (targetAvailable != 0) 的显示器，按 target 去重
        var seen = new HashSet<string>();
        var monitors = new List<DisplayMonitor>();

        for (int i = 0; i < allPaths.Length; i++)
        {
            var path = allPaths[i];
            if (path.targetInfo.targetAvailable == 0)
                continue;

            string key = BuildKey(path.targetInfo.adapterId, path.targetInfo.id);
            if (!seen.Add(key))
                continue;

            bool isActive = activeByTarget.TryGetValue(key, out var activeInfo);
            var effectivePath = isActive ? activeInfo.Path : path;
            var saved = _prefs.Get(key);

            var targetName = GetTargetDeviceName(effectivePath.targetInfo.adapterId, effectivePath.targetInfo.id);
            var gdiName = GetSourceGdiName(effectivePath.sourceInfo.adapterId, effectivePath.sourceInfo.id);

            string friendly = !string.IsNullOrWhiteSpace(targetName.monitorFriendlyDeviceName)
                ? targetName.monitorFriendlyDeviceName.Trim()
                : GetTechnologyName(effectivePath.targetInfo.outputTechnology);

            int width = 0, height = 0, x = 0, y = 0;
            int prefWidth = 0, prefHeight = 0;
            double prefRefresh = 0;
            bool isPrimary = false;
            double refresh = effectivePath.targetInfo.refreshRate.ToDouble();

            // 通过 DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE (type = 3) 读取原生/最大分辨率
            var preferred = GetTargetPreferredMode(effectivePath.targetInfo.adapterId, effectivePath.targetInfo.id);
            if (preferred.width > 0 && preferred.height > 0)
            {
                prefWidth = (int)preferred.width;
                prefHeight = (int)preferred.height;
                prefRefresh = preferred.targetMode.targetVideoSignalInfo.vSyncFreq.ToDouble();
            }

            if (isActive && activeInfo.SourceMode is DISPLAYCONFIG_SOURCE_MODE sm)
            {
                width = (int)sm.width;
                height = (int)sm.height;
                x = sm.position.x;
                y = sm.position.y;
                isPrimary = x == 0 && y == 0;
            }
            else if (saved != null)
            {
                // 对于当前断开的显示器，带出上次保存的相对坐标与刷新率
                if (saved.HasLayoutPosition)
                {
                    x = saved.LayoutX;
                    y = saved.LayoutY;
                }
                if (saved.RefreshRateDen > 0 && saved.RefreshRateNum > 0)
                {
                    refresh = (double)saved.RefreshRateNum / saved.RefreshRateDen;
                }
                if (prefWidth <= 0 || prefHeight <= 0)
                {
                    prefWidth = saved.Width;
                    prefHeight = saved.Height;
                }
            }
            else if (path.targetInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                     path.targetInfo.modeInfoIdx < allModes.Length)
            {
                var tm = allModes[path.targetInfo.modeInfoIdx];
                if (tm.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                {
                    if (prefWidth <= 0 || prefHeight <= 0)
                    {
                        prefWidth = (int)tm.targetMode.targetVideoSignalInfo.activeSize.cx;
                        prefHeight = (int)tm.targetMode.targetVideoSignalInfo.activeSize.cy;
                    }
                    if (prefRefresh <= 0.1)
                    {
                        prefRefresh = tm.targetMode.targetVideoSignalInfo.vSyncFreq.ToDouble();
                    }
                }
            }

            if (prefWidth <= 0 || prefHeight <= 0)
            {
                prefWidth = width > 0 ? width : 1920;
                prefHeight = height > 0 ? height : 1080;
            }
            if (refresh <= 0.1)
            {
                refresh = prefRefresh;
            }

            monitors.Add(new DisplayMonitor
            {
                Key = key,
                FriendlyName = friendly,
                ConnectionType = GetTechnologyName(effectivePath.targetInfo.outputTechnology),
                OutputTechnology = effectivePath.targetInfo.outputTechnology,
                IsInternal = IsInternalTechnology(effectivePath.targetInfo.outputTechnology) ||
                             IsInternalTechnology(targetName.outputTechnology),
                WasSavedLayoutPrimary = saved is { HasLayoutPosition: true, LayoutX: 0, LayoutY: 0 },
                GdiDeviceName = gdiName,
                AdapterLowPart = effectivePath.targetInfo.adapterId.LowPart,
                AdapterHighPart = effectivePath.targetInfo.adapterId.HighPart,
                TargetId = effectivePath.targetInfo.id,
                SourceId = effectivePath.sourceInfo.id,
                PreferredPathIndex = i,
                PreferredWidth = prefWidth,
                PreferredHeight = prefHeight,
                PreferredRefreshRate = saved is { RefreshRateDen: > 0, RefreshRateNum: > 0 }
                    ? (double)saved.RefreshRateNum / saved.RefreshRateDen
                    : prefRefresh,
                IsEnabled = isActive,
                IsPrimary = isPrimary,
                X = x,
                Y = y,
                Width = isActive ? width : 0,
                Height = isActive ? height : 0,
                RefreshRate = refresh,
                ScalePercent = isActive ? GetMonitorScalePercent(x, y, width, height) : 0
            });
        }

        // 稳定排序：优先按保存的相对布局 X/Y 排序（若无则启用屏在前），保证显示器序号在切换单屏时不乱跳！
        monitors = monitors
            .OrderBy(m => _prefs.Get(m.Key)?.HasLayoutPosition == true ? 0 : 1)
            .ThenBy(m => _prefs.Get(m.Key)?.HasLayoutPosition == true ? _prefs.Get(m.Key)!.LayoutX : (m.IsEnabled ? m.X : int.MaxValue))
            .ThenBy(m => _prefs.Get(m.Key)?.HasLayoutPosition == true ? _prefs.Get(m.Key)!.LayoutY : (m.IsEnabled ? m.Y : int.MaxValue))
            .ThenByDescending(m => m.IsEnabled)
            .ThenBy(m => m.TargetId)
            .ToList();

        for (int i = 0; i < monitors.Count; i++)
        {
            monitors[i].DisplayNumber = i + 1;
        }

        // 若当前恰好仅启用了 1 台非主屏外接显示器，同步记住为「仅第二屏幕」的上次选择
        SaveSecondOnlySelectionIfSingleExternal(monitors);

        return monitors;
    }

    /// <summary>
    /// 解析设备的基准「主屏幕」（用于「仅主屏幕」切换与菜单状态判定，不随单屏临时归零而漂移）：
    /// 1. 若存在硬件内置屏（笔记本内屏：INTERNAL / eDP / LVDS / UDI 嵌入式），内置屏恒为绝对主屏幕；
    /// 2. 台式机（无内置屏）当前处于多屏模式时，取当前活跃主显示器；
    /// 3. 台式机处于单屏模式时，优先取上次扩展模式记忆中的主显示器，再回退到保存的多屏布局原点 (0, 0)，最后回退到 1 号显示器。
    /// </summary>
    public static DisplayMonitor? ResolvePrimaryMonitor(IReadOnlyList<DisplayMonitor> monitors)
    {
        if (monitors.Count == 0)
            return null;

        // 1. 笔记本等带硬件内置屏设备：内置屏为绝对主屏幕
        var internalMon = monitors.FirstOrDefault(m => m.IsInternal);
        if (internalMon != null)
            return internalMon;

        // 2. 无内置屏（台式机）：多屏状态下当前活跃主显示器即为真实主屏
        if (monitors.Count(m => m.IsEnabled) >= 2)
        {
            var activePrimary = monitors.FirstOrDefault(m => m.IsEnabled && m.IsPrimary);
            if (activePrimary != null)
                return activePrimary;
        }

        // 3. 无内置屏且当前处于单屏模式：优先取上次扩展记忆中的主显示器
        var savedPrimaryEntry = DisplayProfilesService.LoadLastExtend()?.Entries.FirstOrDefault(e => e.IsPrimary);
        if (savedPrimaryEntry != null)
        {
            var matched = monitors.FirstOrDefault(m =>
                string.Equals(m.Key, savedPrimaryEntry.Key, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                return matched;
        }

        // 4. 再回退到上次多屏布局中位于 (0, 0) 的主屏记录
        var layoutPrimary = monitors.FirstOrDefault(m => m.WasSavedLayoutPrimary);
        if (layoutPrimary != null)
            return layoutPrimary;

        // 5. 最终回退到 1 号显示器或首台显示器
        return monitors.FirstOrDefault(m => m.DisplayNumber == 1) ?? monitors[0];
    }

    /// <summary>
    /// 解析与基准「主屏幕」绝对互斥的「第二屏幕」：
    /// 1. 先排除基准主屏幕；
    /// 2. 优先使用上次记住的「仅第二屏幕」外接显示器（若当前仍已连接且不是基准主屏）；
    /// 3. 无记忆或原屏幕未连接时，优先取编号为 2 的屏幕，否则取排除主屏后的第一台屏幕。
    /// </summary>
    public static DisplayMonitor? ResolveSecondMonitor(
        IReadOnlyList<DisplayMonitor> monitors,
        DisplayMonitor? primaryMonitor = null)
    {
        if (monitors.Count < 2)
            return null;

        primaryMonitor ??= ResolvePrimaryMonitor(monitors);
        var candidates = monitors
            .Where(m => primaryMonitor == null ||
                        !string.Equals(m.Key, primaryMonitor.Key, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (candidates.Count == 0)
            return null;

        var savedSecond = DisplayProfilesService.LoadLastSecondOnly();
        if (savedSecond != null && !string.IsNullOrWhiteSpace(savedSecond.Key))
        {
            var matched = candidates.FirstOrDefault(m =>
                string.Equals(m.Key, savedSecond.Key, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                return matched;
        }

        return candidates.FirstOrDefault(m => m.DisplayNumber == 2) ?? candidates[0];
    }

    /// <summary>
    /// 若当前仅启用了 1 台非基准主屏幕的外接显示器，则记住该屏幕为上次「仅第二屏幕」选择。
    /// </summary>
    public static void SaveSecondOnlySelectionIfSingleExternal(IReadOnlyList<DisplayMonitor> monitors)
    {
        var enabled = monitors.Where(m => m.IsEnabled).ToList();
        if (enabled.Count != 1)
            return;

        var primary = ResolvePrimaryMonitor(monitors);
        var active = enabled[0];
        if (primary != null && string.Equals(active.Key, primary.Key, StringComparison.OrdinalIgnoreCase))
            return;

        DisplayProfilesService.SaveLastSecondOnly(active.Key, active.FriendlyName);
    }

    /// <summary>
    /// 仅恢复某台显示器上次保存的相对坐标，不改动分辨率、刷新率与缩放。
    /// </summary>
    public bool TryRestoreSavedPosition(DisplayMonitor mon)
    {
        var saved = _prefs.Get(mon.Key);
        if (saved == null || !saved.HasLayoutPosition)
            return false;

        mon.X = saved.LayoutX;
        mon.Y = saved.LayoutY;
        return true;
    }

    /// <summary>
    /// 构造用于扩展记忆或自定义配置的归一化条目列表（仅包含屏幕选择、主屏标志与相对位置）。
    /// </summary>
    public static List<DisplayProfileEntry> BuildNormalizedEntries(IReadOnlyList<DisplayMonitor> monitors)
    {
        var enabled = monitors.Where(m => m.IsEnabled).ToList();
        if (enabled.Count == 0)
            return [];

        var primary = enabled.FirstOrDefault(m => m.IsPrimary) ?? enabled[0];
        int offsetX = primary.X;
        int offsetY = primary.Y;

        return enabled
            .Select(m => new DisplayProfileEntry
            {
                Key = m.Key,
                FriendlyName = m.FriendlyName,
                X = m.X - offsetX,
                Y = m.Y - offsetY,
                IsPrimary = m.Key == primary.Key
            })
            .ToList();
    }

    /// <summary>
    /// 若当前启用了至少 2 台显示器，则记住该组合为上次扩展模式选择。
    /// </summary>
    public static void SaveExtendSelectionIfMulti(IReadOnlyList<DisplayMonitor> monitors)
    {
        var entries = BuildNormalizedEntries(monitors);
        if (entries.Count >= 2)
        {
            DisplayProfilesService.SaveLastExtend(entries);
        }
    }

    /// <summary>
    /// 恢复某台显示器上次保存的相对位置和分辨率（用于重新启用已断开的屏幕）。
    /// </summary>
    public bool TryRestoreSavedLayout(DisplayMonitor mon)
    {
        var saved = _prefs.Get(mon.Key);
        if (saved == null)
            return false;

        if (saved.Width > 0 && saved.Height > 0)
        {
            mon.Width = saved.Width;
            mon.Height = saved.Height;
        }
        else if (mon.Width <= 0 || mon.Height <= 0)
        {
            mon.Width = mon.PreferredWidth;
            mon.Height = mon.PreferredHeight;
        }

        if (saved.HasLayoutPosition)
        {
            mon.X = saved.LayoutX;
            mon.Y = saved.LayoutY;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 检查已启用的显示器是否两两连通（边缘相邻）。
    /// 若已经连通，则原样保留相对位置不做任何改动；
    /// 若存在不相邻的孤立屏幕（例如 1、2、3 排列时只启用 1 和 3），则将孤立部分沿最近方向贴合到主屏幕组。
    /// </summary>
    public static void EnsureAdjacentLayout(IReadOnlyList<DisplayMonitor> enabled)
    {
        if (enabled.Count <= 1)
            return;

        static int GetW(DisplayMonitor m) => m.Width > 0 ? m.Width : Math.Max(640, m.PreferredWidth);
        static int GetH(DisplayMonitor m) => m.Height > 0 ? m.Height : Math.Max(480, m.PreferredHeight);

        static bool AreTouching(DisplayMonitor a, DisplayMonitor b)
        {
            const int tol = 4;
            int ax1 = a.X, ay1 = a.Y, ax2 = a.X + GetW(a), ay2 = a.Y + GetH(a);
            int bx1 = b.X, by1 = b.Y, bx2 = b.X + GetW(b), by2 = b.Y + GetH(b);

            bool touchVerticalEdge =
                (Math.Abs(ax2 - bx1) <= tol || Math.Abs(bx2 - ax1) <= tol) &&
                (Math.Min(ay2, by2) - Math.Max(ay1, by1) > tol);

            bool touchHorizontalEdge =
                (Math.Abs(ay2 - by1) <= tol || Math.Abs(by2 - ay1) <= tol) &&
                (Math.Min(ax2, bx2) - Math.Max(ax1, bx1) > tol);

            return touchVerticalEdge || touchHorizontalEdge;
        }

        // 以主显示器为种子做 BFS，找出已连通的主组
        var primary = enabled.FirstOrDefault(m => m.IsPrimary) ?? enabled[0];
        var connected = new List<DisplayMonitor> { primary };
        var remaining = enabled.Where(m => m.Key != primary.Key).ToList();

        bool expanded = true;
        while (expanded && remaining.Count > 0)
        {
            expanded = false;
            for (int i = remaining.Count - 1; i >= 0; i--)
            {
                if (connected.Any(c => AreTouching(c, remaining[i])))
                {
                    connected.Add(remaining[i]);
                    remaining.RemoveAt(i);
                    expanded = true;
                }
            }
        }

        // 若全部已相邻，完全不改动相对位置
        if (remaining.Count == 0)
            return;

        // 逐个将不相邻的显示器贴合到当前已连通组中最近的那块屏幕
        while (remaining.Count > 0)
        {
            // 选择离 connected 组最近的屏幕
            DisplayMonitor bestRem = remaining[0];
            DisplayMonitor bestAnchor = connected[0];
            int bestDist = int.MaxValue;

            foreach (var r in remaining)
            {
                int rcx = r.X + GetW(r) / 2;
                int rcy = r.Y + GetH(r) / 2;
                foreach (var c in connected)
                {
                    int ccx = c.X + GetW(c) / 2;
                    int ccy = c.Y + GetH(c) / 2;
                    int d = Math.Abs(rcx - ccx) + Math.Abs(rcy - ccy);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestRem = r;
                        bestAnchor = c;
                    }
                }
            }

            int rw = GetW(bestRem), rh = GetH(bestRem);
            int aw = GetW(bestAnchor), ah = GetH(bestAnchor);
            int dx = (bestRem.X + rw / 2) - (bestAnchor.X + aw / 2);
            int dy = (bestRem.Y + rh / 2) - (bestAnchor.Y + ah / 2);

            if (Math.Abs(dx) >= Math.Abs(dy))
            {
                // 水平方向更远：保持原本的 Y 对齐，左右贴合
                bestRem.X = dx >= 0 ? bestAnchor.X + aw : bestAnchor.X - rw;
            }
            else
            {
                // 垂直方向更远：保持原本的 X 对齐，上下贴合
                bestRem.Y = dy >= 0 ? bestAnchor.Y + ah : bestAnchor.Y - rh;
            }

            connected.Add(bestRem);
            remaining.Remove(bestRem);
        }
    }

    public (bool Success, string Message) ApplyConfiguration(
        IReadOnlyList<DisplayMonitor> monitors,
        bool saveModeMemory = true)
    {
        var enabled = monitors.Where(m => m.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            return (false, "至少需要保留一个启用的显示器。");
        }

        // 若启用的是多屏组合，先保证不相邻的屏幕被贴合为相邻（已相邻则原样保留）
        if (enabled.Count >= 2)
        {
            EnsureAdjacentLayout(enabled);
        }

        // 确保有且仅有一个主显示器，并将坐标归一化使其位于 (0, 0)
        var primary = enabled.FirstOrDefault(m => m.IsPrimary) ?? enabled[0];
        int offsetX = primary.X;
        int offsetY = primary.Y;

        // 保存本次多屏布局坐标（单屏切换时不覆盖之前的多屏相对位置，且不改动已记录的分辨率！）
        if (enabled.Count >= 2)
        {
            foreach (var mon in enabled)
            {
                var pref = _prefs.GetOrCreate(mon.Key);
                pref.FriendlyName = mon.FriendlyName;
                pref.HasLayoutPosition = true;
                pref.LayoutX = mon.X - offsetX;
                pref.LayoutY = mon.Y - offsetY;
            }
            _prefs.Save();
        }

        var (allPaths, _) = QueryConfig(QDC_ALL_PATHS);
        var (activePaths, activeModes) = QueryConfig(QDC_ONLY_ACTIVE_PATHS);

        // 在应用前先把当前活跃显示器的刷新率与 targetMode 记录下来
        SavePreferencesFromActive(activePaths, activeModes, saveLayoutPositions: activePaths.Length >= 2);

        // 第一次尝试：完整恢复保存的 targetMode + refreshRate
        var (status, usedSavedTargetMode) = TryApplyWithMode(
            enabled, primary, offsetX, offsetY, allPaths, activePaths, activeModes, restoreSavedTargetMode: true);

        // 如果因显卡/驱动原因导致恢复 savedTargetMode 失败，自动回退为仅保留 refreshRate 分数再试一次
        if (status != ERROR_SUCCESS && usedSavedTargetMode)
        {
            (status, _) = TryApplyWithMode(
                enabled, primary, offsetX, offsetY, allPaths, activePaths, activeModes, restoreSavedTargetMode: false);
        }

        if (status != ERROR_SUCCESS)
        {
            return (false, $"应用显示设置失败（Windows 错误码：{status}）。");
        }

        if (saveModeMemory)
        {
            if (enabled.Count >= 2)
            {
                SaveExtendSelectionIfMulti(enabled);
            }
            else if (enabled.Count == 1)
            {
                SaveSecondOnlySelectionIfSingleExternal(monitors);
            }
        }

        return (true, "显示设置已应用。");
    }

    private (int Status, bool UsedSavedTargetMode) TryApplyWithMode(
        List<DisplayMonitor> enabled,
        DisplayMonitor primary,
        int offsetX,
        int offsetY,
        DISPLAYCONFIG_PATH_INFO[] allPaths,
        DISPLAYCONFIG_PATH_INFO[] activePaths,
        DISPLAYCONFIG_MODE_INFO[] activeModes,
        bool restoreSavedTargetMode)
    {
        var usedSources = new HashSet<(LUID, uint)>();
        var selectedPaths = new List<DISPLAYCONFIG_PATH_INFO>();
        var selectedModes = new List<DISPLAYCONFIG_MODE_INFO>();
        bool usedSavedTarget = false;

        // 第一遍：先处理当前已经是激活状态的显示器，精确保留其原有 sourceId、刷新率和 targetMode
        foreach (var mon in enabled)
        {
            var existingIdx = Array.FindIndex(activePaths, p =>
                BuildKey(p.targetInfo.adapterId, p.targetInfo.id) == mon.Key);

            if (existingIdx < 0)
                continue;

            var path = activePaths[existingIdx];
            var srcKey = (path.sourceInfo.adapterId, path.sourceInfo.id);
            if (!usedSources.Add(srcKey))
                continue;

            int newX = mon.X - offsetX;
            int newY = mon.Y - offsetY;

            uint newSourceIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
            if (path.sourceInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.sourceInfo.modeInfoIdx < activeModes.Length)
            {
                var sm = activeModes[path.sourceInfo.modeInfoIdx];
                if (sm.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    // 已激活的显示器仅更新位置，绝不改动分辨率/刷新率/缩放
                    sm.sourceMode.position = new POINTL { x = newX, y = newY };
                    newSourceIdx = (uint)selectedModes.Count;
                    selectedModes.Add(sm);
                }
            }
            else
            {
                newSourceIdx = (uint)selectedModes.Count;
                selectedModes.Add(CreateSourceMode(path.sourceInfo.adapterId, path.sourceInfo.id,
                    (uint)(mon.Width > 0 ? mon.Width : mon.PreferredWidth),
                    (uint)(mon.Height > 0 ? mon.Height : mon.PreferredHeight),
                    newX, newY));
            }

            uint newTargetIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
            if (path.targetInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.targetInfo.modeInfoIdx < activeModes.Length)
            {
                var tm = activeModes[path.targetInfo.modeInfoIdx];
                if (tm.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                {
                    newTargetIdx = (uint)selectedModes.Count;
                    selectedModes.Add(tm);
                }
            }

            path.sourceInfo.modeInfoIdx = newSourceIdx;
            path.targetInfo.modeInfoIdx = newTargetIdx;
            path.flags |= DISPLAYCONFIG_PATH_ACTIVE;
            selectedPaths.Add(path);
        }

        var alreadyAddedKeys = selectedPaths
            .Select(p => BuildKey(p.targetInfo.adapterId, p.targetInfo.id))
            .ToHashSet();

        // 第二遍：处理重新启用的显示器，恢复上次保存的刷新率、分辨率、旋转、缩放与 targetMode
        foreach (var mon in enabled)
        {
            if (alreadyAddedKeys.Contains(mon.Key))
                continue;

            var candidatePaths = allPaths
                .Where(p => p.targetInfo.targetAvailable != 0 &&
                            BuildKey(p.targetInfo.adapterId, p.targetInfo.id) == mon.Key)
                .ToList();

            if (candidatePaths.Count == 0)
                return (-1, usedSavedTarget);

            var chosen = candidatePaths.FirstOrDefault(p => !usedSources.Contains((p.sourceInfo.adapterId, p.sourceInfo.id)));
            if (usedSources.Contains((chosen.sourceInfo.adapterId, chosen.sourceInfo.id)))
            {
                bool found = false;
                foreach (var cp in candidatePaths)
                {
                    if (!usedSources.Contains((cp.sourceInfo.adapterId, cp.sourceInfo.id)))
                    {
                        chosen = cp;
                        found = true;
                        break;
                    }
                }
                if (!found)
                    return (-2, usedSavedTarget);
            }

            usedSources.Add((chosen.sourceInfo.adapterId, chosen.sourceInfo.id));

            var saved = _prefs.Get(mon.Key);
            int newX = mon.X - offsetX;
            int newY = mon.Y - offsetY;
            // 重新启用已断开屏幕时，优先使用该屏幕上次实际活跃时的分辨率（不改动分辨率/刷新率/缩放）
            uint w = (uint)(saved is { Width: > 0 } ? saved.Width : (mon.Width > 0 ? mon.Width : mon.PreferredWidth));
            uint h = (uint)(saved is { Height: > 0 } ? saved.Height : (mon.Height > 0 ? mon.Height : mon.PreferredHeight));

            uint newSourceIdx = (uint)selectedModes.Count;
            selectedModes.Add(CreateSourceMode(chosen.sourceInfo.adapterId, chosen.sourceInfo.id, w, h, newX, newY));

            uint newTargetIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
            if (saved != null)
            {
                if (saved.RefreshRateNum > 0 && saved.RefreshRateDen > 0)
                {
                    chosen.targetInfo.refreshRate = new DISPLAYCONFIG_RATIONAL
                    {
                        Numerator = saved.RefreshRateNum,
                        Denominator = saved.RefreshRateDen
                    };
                }
                if (saved.Rotation > 0) chosen.targetInfo.rotation = saved.Rotation;
                if (saved.Scaling > 0) chosen.targetInfo.scaling = saved.Scaling;
                if (saved.PathScanLineOrdering > 0) chosen.targetInfo.scanLineOrdering = saved.PathScanLineOrdering;

                if (restoreSavedTargetMode && saved.HasTargetMode && saved.PixelRate > 0)
                {
                    newTargetIdx = (uint)selectedModes.Count;
                    selectedModes.Add(new DISPLAYCONFIG_MODE_INFO
                    {
                        infoType = DISPLAYCONFIG_MODE_INFO_TYPE_TARGET,
                        id = chosen.targetInfo.id,
                        adapterId = chosen.targetInfo.adapterId,
                        targetMode = new DISPLAYCONFIG_TARGET_MODE
                        {
                            targetVideoSignalInfo = new DISPLAYCONFIG_VIDEO_SIGNAL_INFO
                            {
                                pixelRate = saved.PixelRate,
                                hSyncFreq = new DISPLAYCONFIG_RATIONAL { Numerator = saved.HSyncNum, Denominator = saved.HSyncDen },
                                vSyncFreq = new DISPLAYCONFIG_RATIONAL { Numerator = saved.VSyncNum, Denominator = saved.VSyncDen },
                                activeSize = new DISPLAYCONFIG_2DREGION { cx = saved.ActiveWidth, cy = saved.ActiveHeight },
                                totalSize = new DISPLAYCONFIG_2DREGION { cx = saved.TotalWidth, cy = saved.TotalHeight },
                                videoStandard = saved.VideoStandard,
                                scanLineOrdering = saved.TargetScanLineOrdering
                            }
                        }
                    });
                    usedSavedTarget = true;
                }
            }

            chosen.sourceInfo.modeInfoIdx = newSourceIdx;
            chosen.targetInfo.modeInfoIdx = newTargetIdx;
            chosen.flags |= DISPLAYCONFIG_PATH_ACTIVE;
            selectedPaths.Add(chosen);
        }

        _ = primary;
        var pathArr = selectedPaths.ToArray();
        var modeArr = selectedModes.ToArray();

        int status = SetDisplayConfig(
            (uint)pathArr.Length,
            pathArr,
            (uint)modeArr.Length,
            modeArr,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);

        return (status, usedSavedTarget);
    }

    private void SavePreferencesFromActive(
        DISPLAYCONFIG_PATH_INFO[] activePaths,
        DISPLAYCONFIG_MODE_INFO[] activeModes,
        bool saveLayoutPositions)
    {
        bool changed = false;

        foreach (var path in activePaths)
        {
            string key = BuildKey(path.targetInfo.adapterId, path.targetInfo.id);
            var pref = _prefs.GetOrCreate(key);

            if (path.targetInfo.refreshRate.Numerator > 0 && path.targetInfo.refreshRate.Denominator > 0)
            {
                pref.RefreshRateNum = path.targetInfo.refreshRate.Numerator;
                pref.RefreshRateDen = path.targetInfo.refreshRate.Denominator;
                changed = true;
            }
            pref.Rotation = path.targetInfo.rotation;
            pref.Scaling = path.targetInfo.scaling;
            pref.PathScanLineOrdering = path.targetInfo.scanLineOrdering;

            if (path.sourceInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.sourceInfo.modeInfoIdx < activeModes.Length)
            {
                var sm = activeModes[path.sourceInfo.modeInfoIdx];
                if (sm.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    if (sm.sourceMode.width > 0 && sm.sourceMode.height > 0)
                    {
                        pref.Width = (int)sm.sourceMode.width;
                        pref.Height = (int)sm.sourceMode.height;
                    }
                    if (saveLayoutPositions)
                    {
                        pref.HasLayoutPosition = true;
                        pref.LayoutX = sm.sourceMode.position.x;
                        pref.LayoutY = sm.sourceMode.position.y;
                    }
                    changed = true;
                }
            }

            if (path.targetInfo.modeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID &&
                path.targetInfo.modeInfoIdx < activeModes.Length)
            {
                var tm = activeModes[path.targetInfo.modeInfoIdx];
                if (tm.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                {
                    var sig = tm.targetMode.targetVideoSignalInfo;
                    pref.HasTargetMode = true;
                    pref.PixelRate = sig.pixelRate;
                    pref.HSyncNum = sig.hSyncFreq.Numerator;
                    pref.HSyncDen = sig.hSyncFreq.Denominator;
                    pref.VSyncNum = sig.vSyncFreq.Numerator;
                    pref.VSyncDen = sig.vSyncFreq.Denominator;
                    pref.ActiveWidth = sig.activeSize.cx;
                    pref.ActiveHeight = sig.activeSize.cy;
                    pref.TotalWidth = sig.totalSize.cx;
                    pref.TotalHeight = sig.totalSize.cy;
                    pref.VideoStandard = sig.videoStandard;
                    pref.TargetScanLineOrdering = sig.scanLineOrdering;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            _prefs.Save();
        }
    }

    private static DISPLAYCONFIG_MODE_INFO CreateSourceMode(LUID adapterId, uint sourceId, uint width, uint height, int x, int y)
    {
        return new DISPLAYCONFIG_MODE_INFO
        {
            infoType = DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
            id = sourceId,
            adapterId = adapterId,
            sourceMode = new DISPLAYCONFIG_SOURCE_MODE
            {
                width = width,
                height = height,
                pixelFormat = DISPLAYCONFIG_PIXELFORMAT_32BPP,
                position = new POINTL { x = x, y = y }
            }
        };
    }

    private static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes) QueryConfig(uint flags)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int sizeResult = GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
            if (sizeResult != ERROR_SUCCESS)
                throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed with code {sizeResult}");

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];

            int queryResult = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (queryResult == ERROR_SUCCESS)
            {
                Array.Resize(ref paths, (int)pathCount);
                Array.Resize(ref modes, (int)modeCount);
                return (paths, modes);
            }
            if (queryResult != ERROR_INSUFFICIENT_BUFFER)
            {
                throw new InvalidOperationException($"QueryDisplayConfig failed with code {queryResult}");
            }
        }

        throw new InvalidOperationException("QueryDisplayConfig failed after multiple buffer retries.");
    }

    private static DISPLAYCONFIG_TARGET_DEVICE_NAME GetTargetDeviceName(LUID adapterId, uint targetId)
    {
        var req = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                adapterId = adapterId,
                id = targetId
            }
        };
        DisplayConfigGetDeviceInfo(ref req);
        return req;
    }

    private static DISPLAYCONFIG_TARGET_PREFERRED_MODE GetTargetPreferredMode(LUID adapterId, uint targetId)
    {
        var req = new DISPLAYCONFIG_TARGET_PREFERRED_MODE
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_PREFERRED_MODE>(),
                adapterId = adapterId,
                id = targetId
            }
        };
        int res = DisplayConfigGetDeviceInfo(ref req);
        return res == ERROR_SUCCESS ? req : default;
    }

    private static string GetSourceGdiName(LUID adapterId, uint sourceId)
    {
        var req = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = adapterId,
                id = sourceId
            }
        };
        int res = DisplayConfigGetDeviceInfo(ref req);
        return res == ERROR_SUCCESS ? req.viewGdiDeviceName : string.Empty;
    }

    private static int GetMonitorScalePercent(int x, int y, int width, int height)
    {
        try
        {
            var pt = new POINTL
            {
                x = x + Math.Max(1, width) / 2,
                y = y + Math.Max(1, height) / 2
            };
            IntPtr hMon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0)
            {
                return (int)Math.Round(dpiX * 100.0 / 96.0);
            }
        }
        catch
        {
            // 忽略不支持 GetDpiForMonitor 的旧环境
        }
        return 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINTL pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private static string BuildKey(LUID adapterId, uint targetId) =>
        $"{adapterId.HighPart:X8}:{adapterId.LowPart:X8}:{targetId}";
}
