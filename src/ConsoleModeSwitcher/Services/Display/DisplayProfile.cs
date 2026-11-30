namespace ConsoleModeSwitcher.Services;

public sealed class DisplayProfileFile
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<DisplayPathModel> Paths { get; set; } = new();
    public List<DisplayModeModel> Modes { get; set; } = new();
}

public sealed class DisplayPathModel
{
    public uint SourceAdapterLow { get; set; }
    public uint SourceAdapterHigh { get; set; }
    public uint SourceId { get; set; }
    public uint SourceModeIndex { get; set; }
    public uint SourceStatusFlags { get; set; }

    public uint TargetAdapterLow { get; set; }
    public uint TargetAdapterHigh { get; set; }
    public uint TargetId { get; set; }
    public uint TargetModeIndex { get; set; }
    public uint OutputTechnology { get; set; }
    public uint Rotation { get; set; }
    public uint Scaling { get; set; }
    public uint RefreshNumerator { get; set; }
    public uint RefreshDenominator { get; set; }
    public uint ScanLineOrdering { get; set; }
    public bool TargetAvailable { get; set; }
    public uint TargetStatusFlags { get; set; }
    public uint Flags { get; set; }
}

public sealed class DisplayModeModel
{
    public uint InfoType { get; set; }
    public uint Id { get; set; }
    public uint AdapterLow { get; set; }
    public uint AdapterHigh { get; set; }
    public DisplayTargetModeModel? Target { get; set; }
    public DisplaySourceModeModel? Source { get; set; }
    public DisplayMonitorModel? Monitor { get; set; }
}

public sealed class DisplayTargetModeModel
{
    public ulong PixelRate { get; set; }
    public uint HSyncNumerator { get; set; }
    public uint HSyncDenominator { get; set; }
    public uint VSyncNumerator { get; set; }
    public uint VSyncDenominator { get; set; }
    public uint ActiveWidth { get; set; }
    public uint ActiveHeight { get; set; }
    public uint TotalWidth { get; set; }
    public uint TotalHeight { get; set; }
    public uint VideoStandard { get; set; }
    public uint ScanLineOrdering { get; set; }
}

public sealed class DisplaySourceModeModel
{
    public uint Width { get; set; }
    public uint Height { get; set; }
    public uint PixelFormat { get; set; }
    public int PositionX { get; set; }
    public int PositionY { get; set; }
}

public sealed class DisplayMonitorModel
{
    public ushort EdidManufactureId { get; set; }
    public ushort EdidProductCodeId { get; set; }
    public string DevicePath { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public uint OutputTechnology { get; set; }

    public bool? HdrSupported { get; set; }
    public bool? HdrEnabled { get; set; }
    public bool? HdrActive { get; set; }
    public bool? HdrLegacy { get; set; }
}
