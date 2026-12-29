using System.Text.Json;

namespace ScreenSelector.Services;

/// <summary>
/// 单个显示器在配置中的相对位置信息（不包含分辨率、刷新率或缩放）。
/// </summary>
public sealed class DisplayProfileEntry
{
    public string Key { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    public bool IsPrimary { get; set; }
}

/// <summary>
/// 用户保存的自定义多屏配置（仅保存屏幕选择、主屏标志与相对位置）。
/// </summary>
public sealed class DisplayProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public List<DisplayProfileEntry> Entries { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// 记住上次扩展模式所使用的屏幕选择与相对位置。
/// </summary>
public sealed class SavedExtendSelection
{
    public List<DisplayProfileEntry> Entries { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// 记住上次「仅第二屏幕」模式所使用的外接显示器。
/// </summary>
public sealed class SavedSecondMonitorSelection
{
    public string Key { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

internal sealed class DisplayProfilesStoreData
{
    public SavedExtendSelection? LastExtend { get; set; }
    public SavedSecondMonitorSelection? LastSecondOnly { get; set; }
    public List<DisplayProfile> Profiles { get; set; } = [];
}

/// <summary>
/// 持久化保存扩展模式记忆与用户自定义配置（%LOCALAPPDATA%\ScreenSelector\display_profiles.json）。
/// </summary>
public static class DisplayProfilesService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenSelector",
        "display_profiles.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static SavedExtendSelection? LoadLastExtend()
    {
        var store = LoadStore();
        return store.LastExtend;
    }

    public static void SaveLastExtend(IEnumerable<DisplayProfileEntry> entries)
    {
        var list = entries.ToList();
        if (list.Count < 2)
            return;

        var store = LoadStore();
        store.LastExtend = new SavedExtendSelection
        {
            Entries = list,
            UpdatedAt = DateTimeOffset.Now
        };
        SaveStore(store);
    }

    public static SavedSecondMonitorSelection? LoadLastSecondOnly()
    {
        var store = LoadStore();
        return store.LastSecondOnly;
    }

    public static void SaveLastSecondOnly(string key, string friendlyName)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        var store = LoadStore();
        if (store.LastSecondOnly != null &&
            string.Equals(store.LastSecondOnly.Key, key, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(store.LastSecondOnly.FriendlyName, friendlyName, StringComparison.Ordinal))
        {
            return;
        }

        store.LastSecondOnly = new SavedSecondMonitorSelection
        {
            Key = key,
            FriendlyName = friendlyName,
            UpdatedAt = DateTimeOffset.Now
        };
        SaveStore(store);
    }

    public static List<DisplayProfile> LoadProfiles()
    {
        var store = LoadStore();
        return store.Profiles;
    }

    public static DisplayProfile AddProfile(string name, IEnumerable<DisplayProfileEntry> entries)
    {
        var profile = new DisplayProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Entries = entries.ToList(),
            CreatedAt = DateTimeOffset.Now
        };

        var store = LoadStore();
        store.Profiles.Add(profile);
        SaveStore(store);
        return profile;
    }

    public static bool DeleteProfile(string id)
    {
        var store = LoadStore();
        int removed = store.Profiles.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveStore(store);
            return true;
        }
        return false;
    }

    private static DisplayProfilesStoreData LoadStore()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new DisplayProfilesStoreData();

            var json = File.ReadAllText(FilePath);
            var data = JsonSerializer.Deserialize<DisplayProfilesStoreData>(json);
            return data ?? new DisplayProfilesStoreData();
        }
        catch
        {
            return new DisplayProfilesStoreData();
        }
    }

    private static void SaveStore(DisplayProfilesStoreData store)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(store, JsonOptions);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 忽略写入异常，不影响核心切换流程
        }
    }
}
