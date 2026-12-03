using ConsoleModeSwitcher.Services;

namespace ConsoleModeSwitcher.Models;

public sealed class MonitorOption
{
    public required uint AdapterLow { get; init; }
    public required uint AdapterHigh { get; init; }
    public required uint TargetId { get; init; }
    public required string DisplayName { get; init; }
    public required DisplayMonitorModel Identity { get; init; }
    public bool HdrSupported { get; init; }
    public bool IsActive { get; init; }
    public uint CurrentWidth { get; init; }
    public uint CurrentHeight { get; init; }
    public uint CurrentRefreshHz { get; init; }
    public required IReadOnlyList<DisplayModeOption> Modes { get; init; }

    public override string ToString() => DisplayName;
}

public sealed class DisplayModeOption
{
    public required uint Width { get; init; }
    public required uint Height { get; init; }
    public required uint RefreshHz { get; init; }

    public string ResolutionText => $"{Width} × {Height}";
    public string RefreshText => $"{RefreshHz} Hz";

    public override string ToString() => ResolutionText;
}
