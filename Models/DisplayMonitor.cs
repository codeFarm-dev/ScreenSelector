using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ScreenSelector.Models;

public sealed class DisplayMonitor : INotifyPropertyChanged
{
    private bool _isEnabled;
    private bool _isPrimary;
    private int _x;
    private int _y;
    private int _width;
    private int _height;
    private double _refreshRate;
    private int _scalePercent;
    private int _displayNumber;
    private bool _isSelected;

    /// <summary>
    /// 稳定标识：优先使用 Target AdapterId + TargetId 组合键
    /// </summary>
    public required string Key { get; init; }

    public required string FriendlyName { get; init; }
    public required string ConnectionType { get; init; }
    public uint OutputTechnology { get; init; }
    public bool IsInternal { get; init; }
    public bool WasSavedLayoutPrimary { get; init; }
    public string GdiDeviceName { get; set; } = string.Empty;

    public uint AdapterLowPart { get; init; }
    public int AdapterHighPart { get; init; }
    public uint TargetId { get; init; }
    public uint SourceId { get; init; }

    /// <summary>
    /// 在系统 DisplayConfig 拓扑中对应的首选路径索引（仅内部用于构造 SetDisplayConfig）
    /// </summary>
    public int PreferredPathIndex { get; set; } = -1;

    /// <summary>
    /// 默认/最大原生分辨率（用于重新启用已断开的显示器以及展示最大分辨率）
    /// </summary>
    public int PreferredWidth { get; set; } = 1920;
    public int PreferredHeight { get; set; } = 1080;
    public double PreferredRefreshRate { get; set; }

    public int DisplayNumber
    {
        get => _displayNumber;
        set
        {
            if (_displayNumber != value)
            {
                _displayNumber = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsPrimary
    {
        get => _isPrimary;
        set
        {
            if (_isPrimary != value)
            {
                _isPrimary = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public int X
    {
        get => _x;
        set
        {
            if (_x != value)
            {
                _x = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PositionText));
            }
        }
    }

    public int Y
    {
        get => _y;
        set
        {
            if (_y != value)
            {
                _y = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PositionText));
            }
        }
    }

    public int Width
    {
        get => _width;
        set
        {
            if (_width != value)
            {
                _width = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResolutionText));
            }
        }
    }

    public int Height
    {
        get => _height;
        set
        {
            if (_height != value)
            {
                _height = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResolutionText));
            }
        }
    }

    public double RefreshRate
    {
        get => _refreshRate;
        set
        {
            if (Math.Abs(_refreshRate - value) > 0.01)
            {
                _refreshRate = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResolutionText));
            }
        }
    }

    public int ScalePercent
    {
        get => _scalePercent;
        set
        {
            if (_scalePercent != value)
            {
                _scalePercent = value;
                OnPropertyChanged();
            }
        }
    }

    public string ResolutionText
    {
        get
        {
            if (Width > 0 && Height > 0)
            {
                string current = RefreshRate > 1 ? $"{Width} × {Height} · {RefreshRate:0.#} Hz" : $"{Width} × {Height}";
                if (PreferredWidth > Width || PreferredHeight > Height)
                {
                    return $"{current}（最大 {PreferredWidth} × {PreferredHeight}）";
                }
                return current;
            }
            return PreferredRefreshRate > 1
                ? $"{PreferredWidth} × {PreferredHeight} · {PreferredRefreshRate:0.#} Hz"
                : $"{PreferredWidth} × {PreferredHeight}";
        }
    }

    public string PositionText => $"({X}, {Y})";

    public string StatusText =>
        !IsEnabled ? "已断开" : (IsPrimary ? "主显示器" : "已启用");

    public DisplayMonitor Clone()
    {
        return new DisplayMonitor
        {
            Key = Key,
            FriendlyName = FriendlyName,
            ConnectionType = ConnectionType,
            OutputTechnology = OutputTechnology,
            IsInternal = IsInternal,
            WasSavedLayoutPrimary = WasSavedLayoutPrimary,
            GdiDeviceName = GdiDeviceName,
            AdapterLowPart = AdapterLowPart,
            AdapterHighPart = AdapterHighPart,
            TargetId = TargetId,
            SourceId = SourceId,
            PreferredPathIndex = PreferredPathIndex,
            PreferredWidth = PreferredWidth,
            PreferredHeight = PreferredHeight,
            PreferredRefreshRate = PreferredRefreshRate,
            DisplayNumber = DisplayNumber,
            IsEnabled = IsEnabled,
            IsPrimary = IsPrimary,
            IsSelected = IsSelected,
            X = X,
            Y = Y,
            Width = Width,
            Height = Height,
            RefreshRate = RefreshRate,
            ScalePercent = ScalePercent
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
