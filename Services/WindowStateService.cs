using System.Text.Json;

namespace ScreenSelector.Services;

public sealed class SavedWindowState
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>
/// 持久化保存主窗口上次的位置和大小（%LOCALAPPDATA%\ScreenSelector\window_state.json）。
/// </summary>
public static class WindowStateService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenSelector",
        "window_state.json");

    public static SavedWindowState? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;

            var json = File.ReadAllText(FilePath);
            var state = JsonSerializer.Deserialize<SavedWindowState>(json);
            if (state == null || state.Width < 300 || state.Height < 250)
                return null;

            return state;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(int x, int y, int width, int height)
    {
        if (width < 300 || height < 250)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = JsonSerializer.Serialize(new SavedWindowState
            {
                X = x,
                Y = y,
                Width = width,
                Height = height
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 忽略写入异常
        }
    }
}
