using System.ComponentModel;

namespace ConsoleModeSwitcher.Models;

public sealed class AudioDeviceOption
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public bool IsAvailable { get; init; } = true;

    public override string ToString() => DisplayName;
}

public sealed class AudioDeviceChoice : INotifyPropertyChanged
{
    private bool _isBlacklisted;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public bool IsAvailable { get; init; } = true;

    public bool IsBlacklisted
    {
        get => _isBlacklisted;
        set
        {
            if (_isBlacklisted == value)
            {
                return;
            }

            _isBlacklisted = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBlacklisted)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
