namespace ConsoleModeSwitcher.Models;

public sealed class AppSettings
{
    public string Language { get; set; } = "system";
    public string Theme { get; set; } = "system";
    public string ConsoleMode { get; set; } = string.Empty;
    public string DesktopMode { get; set; } = "Desktop";

    public Dictionary<string, string> GameProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int GracePeriodSeconds { get; set; } = 300;
    public int WinHoldSeconds { get; set; } = 2;

    public bool AutoSwitch { get; set; }
    public bool RequireSteam { get; set; }
    public bool ApplyDesktopOnStart { get; set; }
    public bool DisableBigPictureIntro { get; set; }
    public bool HideSteamOnDesktopExit { get; set; }

    public bool TVControl { get; set; }
    public string HAServer { get; set; } = "http://homeassistant.local:8123";
    public string HAToken { get; set; } = string.Empty;
    public string TVEntity { get; set; } = "media_player.tv";
    public string TVSource { get; set; } = string.Empty;
    public string TVHdmiUri { get; set; } = string.Empty;
    public int TVStartupSeconds { get; set; } = 5;
    public bool TVAutoHome { get; set; }
    public bool TVAutoOff { get; set; }

    public bool MonitoringEnabled { get; set; } = true;

    public AppSettings Clone()
    {
        var clone = (AppSettings)MemberwiseClone();
        clone.GameProfiles = GameProfiles is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(GameProfiles, StringComparer.OrdinalIgnoreCase);
        return clone;
    }
}
