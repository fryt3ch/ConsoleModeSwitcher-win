namespace ConsoleModeSwitcher.Services;

public sealed class MonitorProfileFile
{
    public int Version { get; set; } = 2;
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DisplayMonitorModel Monitor { get; set; } = new();
    public uint Width { get; set; }
    public uint Height { get; set; }
    public uint RefreshHz { get; set; }
    public bool? HdrEnabled { get; set; }

    public MonitorProfileFile Clone() => new()
    {
        Version = Version,
        Name = Name,
        CreatedUtc = CreatedUtc,
        Monitor = new DisplayMonitorModel
        {
            EdidManufactureId = Monitor.EdidManufactureId,
            EdidProductCodeId = Monitor.EdidProductCodeId,
            DevicePath = Monitor.DevicePath,
            FriendlyName = Monitor.FriendlyName,
            OutputTechnology = Monitor.OutputTechnology,
            HdrSupported = Monitor.HdrSupported,
            HdrEnabled = Monitor.HdrEnabled,
            HdrActive = Monitor.HdrActive,
            HdrLegacy = Monitor.HdrLegacy,
        },
        Width = Width,
        Height = Height,
        RefreshHz = RefreshHz,
        HdrEnabled = HdrEnabled,
    };
}
