using System.Text.Json;

namespace ScreenSelector.Services;

public sealed class SavedHotkeySettings
{
    public string Letter { get; set; } = "O";
}

/// <summary>
/// 持久化保存快捷菜单的全局触发字母键（Win + 字母，默认 O）。
/// </summary>
public static class HotkeySettingsService
{
    public static readonly string[] AllowedLetters = ["O", "Y", "J", "B"];

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenSelector",
        "hotkey_settings.json");

    public static string LoadLetter()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var data = JsonSerializer.Deserialize<SavedHotkeySettings>(json);
                if (!string.IsNullOrWhiteSpace(data?.Letter))
                {
                    string upper = data.Letter.Trim().ToUpperInvariant();
                    if (AllowedLetters.Contains(upper))
                        return upper;
                }
            }
        }
        catch
        {
            // 忽略读取异常
        }
        return "O";
    }

    public static void SaveLetter(string letter)
    {
        try
        {
            string upper = letter.Trim().ToUpperInvariant();
            if (!AllowedLetters.Contains(upper))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(new SavedHotkeySettings { Letter = upper },
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 忽略写入异常
        }
    }
}
