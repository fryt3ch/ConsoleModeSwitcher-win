# Console Mode Switcher

<p align="center">
  <img src="https://img.shields.io/badge/Windows-✓-0078D6?style=flat-square&logo=windows" alt="Windows" />
  <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Avalonia-12-8B44AC?style=flat-square" alt="Avalonia" />
  <img src="https://img.shields.io/badge/License-MIT-yellow?style=flat-square" alt="License: MIT" />
</p>

<p align="center">
  <b>Switch to Console Mode by pressing the Xbox Guide button.</b><br/>
  A background tray application that detects your gamepad, waits for the Guide button,
  applies the matching display profile and launches Steam Big Picture.<br/>
  Optionally controls your TV (power, HDMI input, home screen) through <b>Home Assistant</b>.
</p>

<p align="center"><b>Windows 10 1809+ / Windows 11 only.</b></p>

<img width="1027" height="855" alt="Screenshot 2026-12-04 023413" src="https://github.com/user-attachments/assets/6a4df7df-2a24-4e14-90ac-b70a7c405792" />

---

## How it works

The application runs in the system tray and polls controller presence in the background.

| Event | Action |
|-------|--------|
| **Controller connected** | Waits for the Guide button (unless *Auto switch* is enabled) |
| **Guide button pressed** | Turns on TV (if enabled), switches HDMI, loads the console profile, launches Steam Big Picture |
| **Controller disconnected + grace period** | Switches TV to home screen / off (optional), loads the desktop profile |
| **Win key held** | Exits Console Mode and returns to the desktop |
| **Console Mode active + mapped game launched** | Loads that game's monitor profile |
| **Mapped game exits** | Restores the console profile |

On launch, Console Mode Switcher opens the Settings window and keeps running in the tray.
Use `--hidden` to start it in the background without opening a window.

## Installation

Download the self-contained release archive, extract it anywhere and run
`ConsoleModeSwitcher.exe`. Nothing else needs to be installed — the .NET runtime and
Avalonia are bundled (no Windows App SDK required).

Display profiles are managed by the app itself — no extra tools are required.

## Launch options

| Command | Behavior |
|---------|----------|
| `ConsoleModeSwitcher.exe` | Opens Settings and keeps running in the tray |
| `ConsoleModeSwitcher.exe --hidden` | Starts in the tray without opening a window |

Autostart uses `--hidden`.

## Tray menu
<img width="283" height="200" alt="Screenshot 2026-12-01 200451" src="https://github.com/user-attachments/assets/ea3abaa4-4753-4dfe-9e57-86a739f3999c" />

Right-click the tray icon:

1. **Status: On / Off** — enables or disables the automatic switching logic.
   Turning it off while in Console Mode restores the desktop profile first.
2. **Switch to Console Mode / Desktop Mode** — manually switch to the other mode
   (the label reflects the current mode).
3. **Settings** — open the settings window.
4. **Exit** — stop the app (restores the desktop profile if needed).

Left-click the tray icon to open settings. The tooltip shows the current state.

## Settings

The UI is available in **Russian** and **English**. By default it follows the Windows
display language; you can pick a language in **Settings → General → Interface**.
Changing the language applies immediately and is saved automatically.

Hover over labels for short explanations — details live in tooltips to keep the form compact.

### General
<img width="1027" height="855" alt="Screenshot 2026-12-04 023413" src="https://github.com/user-attachments/assets/6a4df7df-2a24-4e14-90ac-b70a7c405792" />

- **Interface** — language (System / Russian / English)
- Grace period (seconds) and Win-key hold time
- Auto switch on controller connect, Require Steam
- **Apply desktop mode on start** — apply the saved Desktop profile at startup unless
  Console Mode starts automatically
- **Disable Steam Big Picture intro** — replaces the Big Picture startup video with a
  blank one; turning it off restores the original video. Restart Steam to apply.
- **Move Steam to tray when leaving Console Mode** — hides the Steam window after
  switching back to Desktop Mode. Steam keeps running in the notification area.
- **Start with Windows** (autostart via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, launched with `--hidden`)

The console display profile is assigned on the **Profiles** tab (see below). The desktop
profile is managed by the app automatically and no longer needs to be selected.

The **Data folder** button (bottom-left) opens `%APPDATA%\ConsoleModeSwitcher` in Explorer.

### TV Control
<img width="1251" height="935" alt="Screenshot 2026-12-01 200426" src="https://github.com/user-attachments/assets/429fecb3-792a-43be-a781-732e1d3bde49" />


- Home Assistant server and long-lived access token
- TV entity, HDMI source and/or HDMI deep-link URI
- Delay after TV power-on, switch to home screen / turn off on exit

> TV Control requires a token. Android/Google TV integrations usually do not support
> `select_source`; use the HDMI URI (`play_media`) instead.

### Game Profiles
<img width="1429" height="938" alt="Screenshot 2026-12-01 200430" src="https://github.com/user-attachments/assets/44be1503-9a85-4bef-ae45-92f10bfb26e5" />


Per-game monitor profiles. While Console Mode is active, the app watches Steam's
`RunningAppID` and, for non-Steam games, process names.

- Pick a game from the **Steam game** dropdown (installed games and non-Steam shortcuts
  are discovered automatically) — this creates an `appid:<id>` rule.
- Or type a process name (e.g. `EldenRing.exe`) for games started outside Steam.
- Choose the monitor profile and press **Add**. Remove rules with **Remove**.

Rules are stored in `config.json` under `gameProfiles`:

```json
{
  "language": "system",
  "consoleMode": "TV_4K_120",
  "gameProfiles": {
    "appid:1091500": "1440p",
    "EldenRing": "1440p"
  }
}
```

The Steam list refreshes automatically every second while the tab is open (incremental:
only changed `appmanifest` files are re-read). Game profiles are only applied in Console
Mode. Create the referenced display profile first (e.g. a `1440p` profile with the TV set
to 2560×1440).

### Profiles
<img width="1151" height="883" alt="Screenshot 2026-12-04 021657" src="https://github.com/user-attachments/assets/48e13667-64a3-46b9-8ce3-629709c92ab3" />
<img width="1074" height="879" alt="Screenshot 2026-12-04 021652" src="https://github.com/user-attachments/assets/1051992f-6c8c-4648-b73c-23e4a8f45654" />


A profile describes a set of displays with their resolution, refresh rate, HDR state and
position in the virtual desktop. Displays are arranged on a canvas by dragging, like in
Windows display settings. One enabled display must be the **primary** (placed at 0,0);
displays that are not enabled in the profile are turned off when it is applied.

- **Display layout** — enable the displays you want, drag them to arrange them (they snap
  to edges and cannot overlap), and choose the primary display.
- **Resolution / Refresh rate** — configured per selected display.
- **HDR** — per display, only available when that display supports HDR.
- **Audio** — audio output to switch to when the profile is applied, or **Do not change**.
  The **blacklist** lists devices that block the switch: if the current default output is
  one of them, the switch is skipped and happens later, as soon as that device disconnects
  (checked while Console Mode is active).
- **Save** — create a new profile or update the selected one.
- **New** — start from the current Windows layout.
- **Duplicate** — copy the selected profile into the editor under a new name; press
  **Save** to create it.
- **Set as Console mode** — use the profile when entering Console Mode. The profile is
  saved first if needed.
- **Remove from Console mode** — unassign the profile. Console Mode is then blocked until
  another profile is assigned.
- **Delete** — remove a profile. Profiles used by Console or a game rule cannot be
  deleted until they are reassigned.
- **Apply** — apply the profile immediately.
- Profiles are marked with **Console** and **In use** badges so you can see their roles
  at a glance.

The app keeps the desktop profile up to date automatically: right before entering
Console Mode it captures the current full display configuration and saves it to
`profiles/Desktop.json` (only when the file is missing or the layout has changed). This
system Desktop profile is hidden from the profile list, created on first launch and
locked while the app is running, so it cannot be deleted or edited externally; it also
cannot be renamed. Console Mode is blocked until a Console profile is assigned.

Profiles created by older versions are upgraded automatically on startup. Old full-layout
profiles are converted to the multi-display format preserving all their monitors,
positions and modes; the original files are backed up to `profiles/legacy-backup`.

### Log
<img width="1090" height="890" alt="Screenshot 2026-12-01 200436" src="https://github.com/user-attachments/assets/fba8caa1-f459-4668-acd7-ca1399b86a98" />


The rightmost **Log** tab shows a live view of the current log (last 2000 lines, refreshed
automatically). **Export log** saves the current `app.log` to a file of your choice.
Green status messages disappear after 3 seconds; errors stay until the next action.

## Files and logs

| Path | Purpose |
|------|---------|
| `%APPDATA%\ConsoleModeSwitcher\config.json` | Application settings and per-game rules |
| `%APPDATA%\ConsoleModeSwitcher\profiles\*.json` | Display profiles |
| `%APPDATA%\ConsoleModeSwitcher\profiles\Desktop.json` | Automatically maintained desktop profile |
| `%APPDATA%\ConsoleModeSwitcher\logs\app.log` | Log file |

## Creating display profiles

1. Open **Settings → Profiles** and press **New** (starts from the current Windows
   layout) or select a profile and press **Duplicate**.
2. Enable the displays that should be used and disable the rest.
3. Drag displays on the canvas to arrange them; select one and press **Make primary**.
4. For the selected display choose the resolution, refresh rate and optionally HDR.
5. Optionally expand **Audio**, choose the output device and blacklist devices that
   should postpone the switch while they are active.
6. Enter a name and press **Save**.
7. Select the profile and press **Set as Console mode**.

The desktop layout is captured automatically before each switch to Console Mode, so it
does not need to be created or assigned manually.

HDR is applied after the display layout, best-effort, when the monitor and OS support it
(Windows 11 uses the modern CCD HDR API, Windows 10 falls back to advanced color).

Each profile file stores the display layout, per-display modes and audio settings, for
example:

```json
{
  "version": 3,
  "name": "TV [2160p / 120]",
  "monitors": [
    {
      "monitor": {
        "devicePath": "\\\\?\\DISPLAY#TCL9653#...",
        "friendlyName": "Beyond TV",
        "edidManufactureId": 42300,
        "edidProductCodeId": 38451,
        "outputTechnology": 5
      },
      "width": 3840,
      "height": 2160,
      "refreshHz": 120,
      "x": 0,
      "y": 0,
      "primary": true,
      "enabled": true,
      "hdrEnabled": false
    }
  ],
  "audioDevice": {
    "id": "{0.0.0.00000000}.{700ccf97-6a1c-4de8-b392-a9e4275ff405}",
    "name": "Beyond TV (NVIDIA High Definition Audio)"
  },
  "audioBlacklist": [
    {
      "id": "{0.0.0.00000000}.{f0e8d93e-8a4f-46bc-aef7-a52e203496da}",
      "name": "Headphones (soundcore Space Q45)"
    }
  ]
}
```

Audio is set for the **Console**, **Multimedia** and **Communications** roles. When leaving
Console Mode the previous default output is restored, but only if the profile actually
changed it (so a "Do not change" profile never overrides a manual selection).

DPI scaling and SDR white level are not part of the profile: Windows has no reliable
public API to restore per-monitor scaling programmatically.

## Home Assistant setup

1. In your HA profile, create a **Long-Lived Access Token** and paste it into Settings.
2. Find the TV entity in **Developer Tools → States** (e.g. `media_player.living_room_tv`).
3. For HDMI switching on Android/Google TV, use the deep-link URI with `play_media`.
   Known TCL Google TV URIs:

   | Input | URI |
   |-------|-----|
   | HDMI 1 | `content://android.media.tv/passthrough/com.tcl.tvinput%2F.passthroughinput.TvPassThroughService%2FHW1413744128` |
   | HDMI 2 | `content://android.media.tv/passthrough/com.tcl.tvinput%2F.passthroughinput.TvPassThroughService%2FHW1413744129` |
   | HDMI 3 | `content://android.media.tv/passthrough/com.tcl.tvinput%2F.passthroughinput.TvPassThroughService%2FHW1413744130` |

   Find your own URI with `adb shell dumpsys tv input`.
4. "Home on exit" uses `remote.send_command` with `HOME`; the remote entity is derived
   from the media player entity (`media_player.x` → `remote.x`).

## Guide button support

The Guide button is read through the undocumented `XInputGetState` ordinal #100 in
`xinput1_3.dll`, which is part of the
[DirectX End-User Runtime (June 2010)](https://www.microsoft.com/en-us/download/details.aspx?id=8109).

If the Guide button does not work, install the DirectX runtime or enable
*Auto switch* in Settings.

## Build from source

Requires the .NET 10 SDK (Windows).

```powershell
dotnet build src/ConsoleModeSwitcher/ConsoleModeSwitcher.csproj -c Release
```

Self-contained, trimmed distribution (users install nothing):

```powershell
dotnet publish src/ConsoleModeSwitcher/ConsoleModeSwitcher.csproj `
  -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=false `
  -o publish
```

Result: about **46 MB** unpacked / **~20 MB** zipped. Trimming is enabled for Release in
the project; use `-p:PublishTrimmed=false` if you need to disable it.

Zip the `publish` folder and distribute it.

## License

MIT
