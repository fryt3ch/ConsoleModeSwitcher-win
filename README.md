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

<img width="1229" height="928" alt="Screenshot 2026-12-01 200406" src="https://github.com/user-attachments/assets/6f317512-3631-422c-81e0-8f1d2271283c" />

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
<img width="1229" height="928" alt="Screenshot 2026-12-01 200406" src="https://github.com/user-attachments/assets/32dedfe6-aebf-43cc-b2f0-f4a78b0cbccb" />

- **Interface** — language (System / Russian / English)
- Grace period (seconds) and Win-key hold time
- Auto switch on controller connect, Require Steam
- **Apply desktop mode on start** — apply the saved Desktop profile at startup unless
  Console Mode starts automatically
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
<img width="1251" height="935" alt="Screenshot 2026-12-01 200426" src="https://github.com/user-attachments/assets/5ecd028f-58fc-48d4-aa3a-448932b42c2e" />


Display profiles are stored in `%APPDATA%\ConsoleModeSwitcher\profiles` as JSON files and
capture the full Windows display configuration (topology, positions, resolution, refresh
rate, rotation, scaling, primary display, active outputs, monitor identity and HDR state
when supported).

- **Create from current** — capture the current layout under the entered name.
- **Set as Console mode** — use the selected profile when entering Console Mode.
- **Remove from Console mode** — unassign the profile. Console Mode is then blocked until
  another profile is assigned.
- **Rename** / **Delete** — manage profiles. Profiles used by Console or a game rule
  cannot be deleted until they are reassigned.
- **Apply** — apply the selected profile immediately.
- Hover over a profile to see its parameters (monitors, resolution, refresh rate,
  position, primary display, pixel format, pixel clock, EDID and HDR state).
- Profiles are marked with **Console** and **In use** badges so you can see their roles
  at a glance.

The app keeps the desktop profile up to date automatically: right before entering
Console Mode it captures the current display configuration and saves it to
`profiles/Desktop.json` (only when the file is missing or the layout has changed). This
system Desktop profile is hidden from the profile list, created on first launch and
locked while the app is running, so it cannot be deleted or edited externally; it also
cannot be renamed. Console Mode is blocked until a Console profile is assigned.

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

1. Configure Windows display settings for the desired console layout.
2. Open **Settings → Profiles**, enter a name and press **Create from current**.
3. Select the profile and press **Set as Console mode**.

The desktop layout is captured automatically before each switch to Console Mode, so it
does not need to be created or assigned manually.

HDR is applied after the display layout, best-effort, when the monitor and OS support it
(Windows 11 uses the modern CCD HDR API, Windows 10 falls back to advanced color).
Profiles created before the HDR update need to be recreated to include HDR state.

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

## Extra: disable the Steam Big Picture intro video

```powershell
$steamPath = "C:\Program Files (x86)\Steam"
$blankIntroUrl = "https://github.com/fryt3ch/ConsoleModeSwitcher-win/releases/download/Extra/bigpicture_startup_blank.webm"
$moviesPath = "$steamPath\config\uioverrides\movies"

New-Item -ItemType Directory -Path $moviesPath -Force -ErrorAction SilentlyContinue
Invoke-WebRequest -Uri $blankIntroUrl -OutFile "$moviesPath\bigpicture_startup.webm"
```

Restart Steam afterwards.

## License

MIT
