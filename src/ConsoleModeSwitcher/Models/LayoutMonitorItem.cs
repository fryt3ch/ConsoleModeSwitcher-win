using System.ComponentModel;

namespace ConsoleModeSwitcher.Models;

public sealed class LayoutMonitorItem : INotifyPropertyChanged
{
    private bool _enabled;
    private bool _primary;
    private bool _hdrEnabled;
    private uint _width;
    private uint _height;
    private uint _refreshHz;
    private int _x;
    private int _y;
    private MonitorOption? _device;
    private string _displayName = string.Empty;
    private bool _isConnected;

    public required DisplayMonitorModel Monitor { get; init; }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (string.Equals(_displayName, value, StringComparison.Ordinal))
            {
                return;
            }

            _displayName = value;
            Raise(nameof(DisplayName));
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (_isConnected == value)
            {
                return;
            }

            _isConnected = value;
            Raise(nameof(IsConnected));
        }
    }

    public MonitorOption? Device
    {
        get => _device;
        set
        {
            _device = value;
            Raise(nameof(Modes));
            Raise(nameof(HdrSupported));
        }
    }

    public IReadOnlyList<DisplayModeOption> Modes =>
        _device?.Modes ?? Array.Empty<DisplayModeOption>();

    public bool HdrSupported => _device?.HdrSupported == true || Monitor.HdrSupported == true;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            Raise(nameof(Enabled));
        }
    }

    public bool Primary
    {
        get => _primary;
        set
        {
            if (_primary == value)
            {
                return;
            }

            _primary = value;
            Raise(nameof(Primary));
        }
    }

    public bool HdrEnabled
    {
        get => _hdrEnabled;
        set
        {
            if (_hdrEnabled == value)
            {
                return;
            }

            _hdrEnabled = value;
            Raise(nameof(HdrEnabled));
        }
    }

    public uint Width
    {
        get => _width;
        set
        {
            if (_width == value)
            {
                return;
            }

            _width = value;
            Raise(nameof(Width));
        }
    }

    public uint Height
    {
        get => _height;
        set
        {
            if (_height == value)
            {
                return;
            }

            _height = value;
            Raise(nameof(Height));
        }
    }

    public uint RefreshHz
    {
        get => _refreshHz;
        set
        {
            if (_refreshHz == value)
            {
                return;
            }

            _refreshHz = value;
            Raise(nameof(RefreshHz));
        }
    }

    public int X
    {
        get => _x;
        set
        {
            if (_x == value)
            {
                return;
            }

            _x = value;
            Raise(nameof(X));
        }
    }

    public int Y
    {
        get => _y;
        set
        {
            if (_y == value)
            {
                return;
            }

            _y = value;
            Raise(nameof(Y));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
