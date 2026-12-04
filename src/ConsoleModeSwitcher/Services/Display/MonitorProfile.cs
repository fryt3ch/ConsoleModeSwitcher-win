namespace ConsoleModeSwitcher.Services;

public sealed class AudioEndpointRef
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class MonitorProfileFile
{
    public int Version { get; set; } = 3;
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public List<MonitorConfigFile> Monitors { get; set; } = new();

    public AudioEndpointRef? AudioDevice { get; set; }
    public List<AudioEndpointRef> AudioBlacklist { get; set; } = new();

    public MonitorProfileFile Clone() => new()
    {
        Version = Version,
        Name = Name,
        CreatedUtc = CreatedUtc,
        Monitors = (Monitors ?? new List<MonitorConfigFile>())
            .Select(monitor => monitor.Clone())
            .ToList(),
        AudioDevice = AudioDevice is null
            ? null
            : new AudioEndpointRef { Id = AudioDevice.Id, Name = AudioDevice.Name },
        AudioBlacklist = (AudioBlacklist ?? new List<AudioEndpointRef>())
            .Select(device => new AudioEndpointRef { Id = device.Id, Name = device.Name })
            .ToList(),
    };
}

public sealed class MonitorConfigFile
{
    public DisplayMonitorModel Monitor { get; set; } = new();
    public uint Width { get; set; }
    public uint Height { get; set; }
    public uint RefreshHz { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public bool Primary { get; set; }
    public bool Enabled { get; set; } = true;
    public bool? HdrEnabled { get; set; }

    public MonitorConfigFile Clone() => new()
    {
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
        X = X,
        Y = Y,
        Primary = Primary,
        Enabled = Enabled,
        HdrEnabled = HdrEnabled,
    };
}

internal sealed class LegacyMonitorProfileFile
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
}
