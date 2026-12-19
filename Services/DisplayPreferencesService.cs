using System.Text.Json;

namespace ScreenSelector.Services;

public sealed class SavedMonitorPreference
{
    public string Key { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;

    // 上次在多屏布局中的相对坐标与分辨率
    public bool HasLayoutPosition { get; set; }
    public int LayoutX { get; set; }
    public int LayoutY { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    // 刷新率与显示属性（精确保留分子/分母）
    public uint RefreshRateNum { get; set; }
    public uint RefreshRateDen { get; set; }
    public uint Rotation { get; set; } = 1;
    public uint Scaling { get; set; } = 1;
    public uint PathScanLineOrdering { get; set; } = 1;

    // 完整的 TargetMode 信号参数（用于重新启用时恢复准确刷新率）
    public bool HasTargetMode { get; set; }
    public ulong PixelRate { get; set; }
    public uint HSyncNum { get; set; }
    public uint HSyncDen { get; set; }
    public uint VSyncNum { get; set; }
    public uint VSyncDen { get; set; }
    public uint ActiveWidth { get; set; }
    public uint ActiveHeight { get; set; }
    public uint TotalWidth { get; set; }
    public uint TotalHeight { get; set; }
    public uint VideoStandard { get; set; }
    public uint TargetScanLineOrdering { get; set; }
}

/// <summary>
/// 持久化保存每台显示器的刷新率、分辨率与多屏相对位置（%LOCALAPPDATA%\ScreenSelector\display_prefs.json）。
/// </summary>
public sealed class DisplayPreferencesService
{
    private readonly string _filePath;
    private readonly Dictionary<string, SavedMonitorPreference> _prefs = new(StringComparer.OrdinalIgnoreCase);

    public DisplayPreferencesService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ScreenSelector");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "display_prefs.json");
        Load();
    }

    public SavedMonitorPreference? Get(string key) =>
        _prefs.TryGetValue(key, out var pref) ? pref : null;

    public SavedMonitorPreference GetOrCreate(string key)
    {
        if (!_prefs.TryGetValue(key, out var pref))
        {
            pref = new SavedMonitorPreference { Key = key };
            _prefs[key] = pref;
        }
        return pref;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_prefs.Values.ToList(), new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(_filePath, json);
        }
        catch
        {
            // 忽略偏好写入异常，不影响核心切换流程
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return;

            var json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<SavedMonitorPreference>>(json);
            if (list == null)
                return;

            foreach (var item in list)
            {
                if (!string.IsNullOrWhiteSpace(item.Key))
                {
                    _prefs[item.Key] = item;
                }
            }
        }
        catch
        {
            // 忽略损坏的旧缓存文件
        }
    }
}
