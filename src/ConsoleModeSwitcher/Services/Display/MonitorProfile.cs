namespace ConsoleModeSwitcher.Services;

public sealed class AudioEndpointRef
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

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

    public AudioEndpointRef? AudioDevice { get; set; }
    public List<AudioEndpointRef> AudioBlacklist { get; set; } = new();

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
        AudioDevice = AudioDevice is null
            ? null
            : new AudioEndpointRef { Id = AudioDevice.Id, Name = AudioDevice.Name },
        AudioBlacklist = (AudioBlacklist ?? new List<AudioEndpointRef>())
            .Select(device => new AudioEndpointRef { Id = device.Id, Name = device.Name })
            .ToList(),
    };
}
