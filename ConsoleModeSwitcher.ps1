param(
    [string]$ConsoleMode = "TV",
    [string]$DesktopMode = "Desktop",
    [string]$ProfilesDir = "$env:APPDATA\MonitorSwitcher\Profiles",
    [string]$Tool = ".\MonitorProfileSwitcher\MonitorSwitcher.exe",
    [string]$GameProfileConfig = ".\GameProfiles.json",

    [int]$GracePeriodSeconds = 300,
    [int]$WinHoldSeconds = 2,
    [switch]$AutoSwitch,
    [switch]$RequireSteam,
    [switch]$TVControl,
    [string]$HAServer  = "http://homeassistant.local:8123",
    [string]$HAToken,
    [string]$TVEntity  = "media_player.tv",
    [string]$TVSource,
    [string]$TVHdmiUri,
    [int]$TVStartupSeconds = 5,
    [switch]$TVAutoOff,
    [switch]$TVAutoHome
)

$consoleModeConfig = Join-Path $ProfilesDir "$ConsoleMode.xml"
$desktopModeConfig = Join-Path $ProfilesDir "$DesktopMode.xml"

if (-not [System.IO.Path]::IsPathRooted($Tool)) {
    $Tool = Join-Path $PSScriptRoot $Tool
}

if ($GameProfileConfig -and -not [System.IO.Path]::IsPathRooted($GameProfileConfig)) {
    $GameProfileConfig = Join-Path $PSScriptRoot $GameProfileConfig
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class NativeMethods {
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);
}

[StructLayout(LayoutKind.Sequential)]
public struct XINPUT_GAMEPAD {
    public ushort wButtons;
    public byte bLeftTrigger;
    public byte bRightTrigger;
    public short sThumbLX;
    public short sThumbLY;
    public short sThumbRX;
    public short sThumbRY;
}

[StructLayout(LayoutKind.Sequential)]
public struct XINPUT_STATE {
    public uint dwPacketNumber;
    public XINPUT_GAMEPAD Gamepad;
}

public class XInput {
    private delegate uint GetStateDelegate(uint dwUserIndex, ref XINPUT_STATE pState);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, IntPtr lpProcName);

    private static GetStateDelegate _getStateFn = null;
    private static bool _resolved = false;

    private static void Resolve() {
        if (_resolved) return;
        _resolved = true;

        string[] dlls = { "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll" };

        for (int i = 0; i < dlls.Length; i++) {
            IntPtr hModule = LoadLibrary(dlls[i]);
            if (hModule == IntPtr.Zero) continue;

            IntPtr fn100 = GetProcAddress(hModule, (IntPtr)100);
            if (fn100 != IntPtr.Zero) {
                _getStateFn = (GetStateDelegate)Marshal.GetDelegateForFunctionPointer(
                    fn100, typeof(GetStateDelegate));
                return;
            }

            IntPtr fn = GetProcAddress(hModule, "XInputGetState");
            if (fn != IntPtr.Zero) {
                _getStateFn = (GetStateDelegate)Marshal.GetDelegateForFunctionPointer(
                    fn, typeof(GetStateDelegate));
                return;
            }
        }
    }

    public static uint GetState(uint dwUserIndex, ref XINPUT_STATE pState) {
        if (!_resolved) Resolve();
        if (_getStateFn != null) return _getStateFn(dwUserIndex, ref pState);
        return 0x8007007E;
    }
}
'@ -ErrorAction SilentlyContinue

function Test-ControllerConnected {
    for ($i = 0; $i -lt 4; $i++) {
        $state = New-Object XINPUT_STATE
        if ([XInput]::GetState($i, [ref]$state) -eq 0) {
            return $true
        }
    }
    return $false
}

function Test-SteamBigPicture {
    $steam = Get-Process -Name "steamwebhelper" -ErrorAction SilentlyContinue
    if ($steam -and $steam.MainWindowTitle -match "Big Picture") { return $true }
    return $false
}

function Test-SteamRunning {
    return $null -ne (Get-Process -Name "steam" -ErrorAction SilentlyContinue)
}

function Test-GuideButtonPressed {
    for ($i = 0; $i -lt 4; $i++) {
        $state = New-Object XINPUT_STATE
        if ([XInput]::GetState($i, [ref]$state) -eq 0) {
            if (($state.Gamepad.wButtons -band 0x0400) -ne 0) {
                return $true
            }
        }
    }
    return $false
}

function Test-WinHeld {
    $leftWin  = [NativeMethods]::GetAsyncKeyState(0x5B)
    $rightWin = [NativeMethods]::GetAsyncKeyState(0x5C)
    return (($leftWin -band 0x8000) -ne 0) -or (($rightWin -band 0x8000) -ne 0)
}

function Invoke-HAService($domain, $service, $entity, $extraData) {
    $body = @{ entity_id = $entity }
    if ($extraData) { $body += $extraData }
    $uri = "$HAServer/api/services/$domain/$service"
    $json = $body | ConvertTo-Json -Compress -Depth 3

    try {
        $null = Invoke-RestMethod -Uri $uri -Method Post `
            -Headers @{ Authorization = "Bearer $HAToken" } `
            -Body $json `
            -ContentType "application/json" `
            -TimeoutSec 5
        return $true
    }
    catch {
        if ($_.ErrorDetails.Message) {
            Write-Host "    [!] " -ForegroundColor Red -NoNewline
            Write-Host "$($_.ErrorDetails.Message)" -ForegroundColor Red
        }
        return $false
    }
}

function Set-ConsoleMode {
    $script:bigPictureSeen    = $false
    $script:activeGameProfile = $null
    $script:activeGameKey     = $null

    if ($RequireSteam -and -not (Test-SteamRunning)) {
        Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
        Write-Host "Steam is not running — Console Mode blocked (-RequireSteam)" -ForegroundColor Yellow
        return $false
    }

    if ($TVControl) {
        Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
        Write-Host " Turning on TV..." -ForegroundColor White
        $ok = Invoke-HAService "media_player" "turn_on" $TVEntity
        if ($ok) {
            Start-Sleep -Seconds $TVStartupSeconds
            Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
            Write-Host " TV ready" -ForegroundColor Green
        }
        else {
            Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
            Write-Host "Failed to turn on TV — continuing..." -ForegroundColor Yellow
        }

        if ($TVSource) {
            Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
            Write-Host " Switching TV input to $TVSource..." -ForegroundColor White
            $ok = Invoke-HAService "media_player" "select_source" $TVEntity @{ source = $TVSource }
            if (-not $ok -and $TVHdmiUri) {
                Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
                Write-Host " select_source failed, trying play_media..." -ForegroundColor White
                $ok = Invoke-HAService "media_player" "play_media" $TVEntity @{
                    media_content_type = "app"
                    media_content_id   = $TVHdmiUri
                }
            }
            if (-not $ok) {
                Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
                Write-Host "HDMI switch failed — switch manually" -ForegroundColor Yellow
            }
        }
        elseif ($TVHdmiUri) {
            Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
            Write-Host " Switching TV input via play_media..." -ForegroundColor White
            $ok = Invoke-HAService "media_player" "play_media" $TVEntity @{
                media_content_type = "app"
                media_content_id   = $TVHdmiUri
            }
            if (-not $ok) {
                Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
                Write-Host "HDMI switch failed — switch manually" -ForegroundColor Yellow
            }
        }
    }

    Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
    Write-Host " Loading profile: " -ForegroundColor White -NoNewline
    Write-Host $ConsoleMode -ForegroundColor Green
    & $Tool -load:$consoleModeConfig
    Start-Sleep -Milliseconds 2000

    Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
    Write-Host " Launching Steam Big Picture..." -ForegroundColor White
    Start-Process "steam://open/bigpicture"
    Write-Host "  [+] " -ForegroundColor Green -NoNewline
    Write-Host "Console Mode enabled" -ForegroundColor Green
    return $true
}

function Set-DesktopMode {
    $script:activeGameProfile = $null
    $script:activeGameKey     = $null

    if (Test-SteamBigPicture) {
        Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
        Write-Host " Closing Steam Big Picture..." -ForegroundColor White
        Start-Process "steam://close/bigpicture"
    }

    if ($TVControl) {
        if ($TVAutoHome) {
            $remoteEntity = $TVEntity -replace '^media_player\.', 'remote.'
            Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
            Write-Host " Switching TV to home screen..." -ForegroundColor White
            $ok = Invoke-HAService "remote" "send_command" $remoteEntity @{ command = "HOME" }
            if (-not $ok) {
                Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
                Write-Host "send_command failed — skipping home screen" -ForegroundColor Yellow
            }
        }

        if ($TVAutoOff) {
            Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
            Write-Host " Turning off TV..." -ForegroundColor White
            Invoke-HAService "media_player" "turn_off" $TVEntity
        }
    }

    Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
    Write-Host " Loading profile: " -ForegroundColor White -NoNewline
    Write-Host $DesktopMode -ForegroundColor Blue
    & $Tool -load:$desktopModeConfig
    Start-Sleep -Milliseconds 2000

    Write-Host "  [+] " -ForegroundColor Blue -NoNewline
    Write-Host "Desktop Mode enabled" -ForegroundColor Blue
}

function Import-GameProfileConfig {
    $result = @{ AppIds = @{}; Processes = @{} }

    if (-not $GameProfileConfig) { return $result }
    if (-not (Test-Path -LiteralPath $GameProfileConfig)) { return $result }

    try {
        $raw = Get-Content -LiteralPath $GameProfileConfig -Raw -ErrorAction Stop |
            ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
        Write-Host "Failed to read game profile config: $GameProfileConfig" -ForegroundColor Yellow
        return $result
    }

    if ($null -eq $raw) { return $result }

    foreach ($prop in $raw.PSObject.Properties) {
        $key     = [string]$prop.Name
        $profile = [string]$prop.Value
        if ([string]::IsNullOrWhiteSpace($key) -or [string]::IsNullOrWhiteSpace($profile)) { continue }

        if ($key -match '^appid:(.+)$') {
            $result.AppIds[$matches[1].Trim()] = $profile.Trim()
        }
        else {
            $name = $key.Trim()
            if ($name.ToLowerInvariant().EndsWith('.exe')) {
                $name = $name.Substring(0, $name.Length - 4)
            }
            if (-not $name) { continue }
            $result.Processes[$name.ToLowerInvariant()] = $profile.Trim()
        }
    }

    return $result
}

function Get-RunningSteamAppId {
    try {
        $value = Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name 'RunningAppID' -ErrorAction Stop
        $raw = $value.RunningAppID
        if ($null -ne $raw) {
            if ($raw -is [int] -or $raw -is [int32]) {
                $bytes = [System.BitConverter]::GetBytes([int32]$raw)
                return [uint64][System.BitConverter]::ToUInt32($bytes, 0)
            }
            return [uint64]$raw
        }
    }
    catch { }
    return [uint64]0
}

function Get-ActiveGameTarget {
    if (-not $script:gameConfig) { return $null }

    $appId = Get-RunningSteamAppId
    if ($appId -gt 0) {
        $key = [string]$appId
        if ($script:gameConfig.AppIds.ContainsKey($key)) {
            return @{
                Key     = "appid:$key"
                Profile = $script:gameConfig.AppIds[$key]
            }
        }
    }

    foreach ($procName in @($script:gameConfig.Processes.Keys)) {
        $running = Get-Process -Name $procName -ErrorAction SilentlyContinue
        if ($running) {
            return @{
                Key     = $running[0].ProcessName
                Profile = $script:gameConfig.Processes[$procName]
            }
        }
    }

    return $null
}

function Update-GameProfileState {
    if (-not $lastMode) {
        $script:activeGameProfile = $null
        $script:activeGameKey     = $null
        return
    }
    if (-not $script:gameConfig) { return }

    $target = Get-ActiveGameTarget

    if ($target) {
        if ($script:activeGameKey -eq $target.Key) { return }

        if ($script:activeGameProfile -eq $target.Profile) {
            $script:activeGameKey = $target.Key
            return
        }

        $profilePath = Join-Path $ProfilesDir "$($target.Profile).xml"
        if (-not (Test-Path -LiteralPath $profilePath)) {
            Write-Host "  [!] " -ForegroundColor Yellow -NoNewline
            Write-Host "Game profile not found: $profilePath" -ForegroundColor Yellow
            $script:activeGameProfile = $target.Profile
            $script:activeGameKey     = $target.Key
            return
        }

        Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
        Write-Host " Game detected: " -ForegroundColor White -NoNewline
        Write-Host $target.Key -ForegroundColor Green -NoNewline
        Write-Host " — loading profile " -ForegroundColor White -NoNewline
        Write-Host $target.Profile -ForegroundColor Green
        & $Tool -load:$profilePath
        Start-Sleep -Milliseconds 2000
        $script:activeGameProfile = $target.Profile
        $script:activeGameKey     = $target.Key
    }
    elseif ($script:activeGameProfile) {
        Write-Host "  [*]" -ForegroundColor Cyan -NoNewline
        Write-Host " Game exited — restoring profile " -ForegroundColor White -NoNewline
        Write-Host $ConsoleMode -ForegroundColor Green
        & $Tool -load:$consoleModeConfig
        Start-Sleep -Milliseconds 2000
        $script:activeGameProfile = $null
        $script:activeGameKey     = $null
    }
}

$script:gameConfig = Import-GameProfileConfig

# ──────────────────────────────────────────────
if ($TVControl -and -not $HAToken) {
    Write-Host "  [!]" -ForegroundColor Red -NoNewline
    Write-Host " -TVControl requires -HAToken" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "  ───  " -ForegroundColor DarkCyan -NoNewline
Write-Host "Console Mode Switcher" -ForegroundColor Cyan -NoNewline
Write-Host "  ───" -ForegroundColor DarkCyan
Write-Host ""

Write-Host "    Console Mode Profile:      " -ForegroundColor DarkGray -NoNewline
Write-Host $ConsoleMode -ForegroundColor White
Write-Host "    Grace period: " -ForegroundColor DarkGray -NoNewline
Write-Host "${GracePeriodSeconds}s" -ForegroundColor White
    Write-Host "    Win override (exit): " -ForegroundColor DarkGray -NoNewline
Write-Host "hold ${WinHoldSeconds}s" -ForegroundColor White

$triggerMode = if ($AutoSwitch) { "Auto (on connect)" } else { "Guide button" }
Write-Host "    Trigger: " -ForegroundColor DarkGray -NoNewline
Write-Host $triggerMode -ForegroundColor White

if ($RequireSteam) {
    Write-Host "    Require Steam: " -ForegroundColor DarkGray -NoNewline
    Write-Host "yes" -ForegroundColor White
}

if ($TVControl) {
    $tvInfo = "$TVEntity  |  Startup: ${TVStartupSeconds}s"
    if ($TVSource) { $tvInfo += "  |  $TVSource" }
    elseif ($TVHdmiUri) { $tvInfo += "  |  play_media" }
    if ($TVAutoHome) { $tvInfo += "  |  home on exit" }
    if ($TVAutoOff) { $tvInfo += "  |  off on exit" }
    Write-Host "    TV Control: " -ForegroundColor DarkGray -NoNewline
    Write-Host $tvInfo -ForegroundColor White
}

if ($script:gameConfig) {
    $gameRuleCount = $script:gameConfig.AppIds.Count + $script:gameConfig.Processes.Count
    if ($gameRuleCount -gt 0) {
        Write-Host "    Game profiles: " -ForegroundColor DarkGray -NoNewline
        Write-Host "$gameRuleCount rule(s) from $(Split-Path -Leaf $GameProfileConfig)" -ForegroundColor White
    }
}
Write-Host ""

# ─── State ────────────────────────────────────
$lastMode            = $false
$disconnectStartTime = $null
$winHoldStartTime    = $null
$winLastShown        = -1
$manualOverride      = $false
$overrideDirection   = $null    # "desktop"
$announcedController = $false
$bigPictureSeen      = $false
$script:activeGameProfile = $null
$script:activeGameKey     = $null

if (Test-ControllerConnected) {
    if ($AutoSwitch) {
        if (Set-ConsoleMode) {
            $lastMode = $true
        }
    }
    else {
        Write-Host "  [+] " -ForegroundColor Green -NoNewline
        Write-Host "Controller detected — press Guide button to enter Console Mode" -ForegroundColor Green
        $announcedController = $true
    }
}

# ─── Main Loop ────────────────────────────────
try {
    while ($true) {

        Update-GameProfileState

        $winHeld = Test-WinHeld

        # ── Win hold tracking (exit Console Mode only) ──
        if ($winHeld -and $lastMode) {
            if ($null -eq $winHoldStartTime) {
                $winHoldStartTime = Get-Date
                Write-Host "  [WIN]" -ForegroundColor Yellow -NoNewline
                Write-Host " Hold for " -ForegroundColor DarkYellow -NoNewline
                Write-Host "${WinHoldSeconds}s" -ForegroundColor Yellow -NoNewline
                Write-Host " to exit Console Mode" -ForegroundColor DarkYellow
            }
            else {
                $winElapsed    = ((Get-Date) - $winHoldStartTime).TotalSeconds
                $winRemaining  = [math]::Max(0, $WinHoldSeconds - [math]::Floor($winElapsed))
                if ($winRemaining -ne $winLastShown) {
                    if ($winRemaining -gt 0) {
                        Write-Host "  [WIN]" -ForegroundColor Yellow -NoNewline
                        Write-Host "  " -NoNewline
                        Write-Host "$winRemaining..." -ForegroundColor DarkYellow
                    }
                    $winLastShown = $winRemaining
                }
            }
        }
        else {
            if ($null -ne $winHoldStartTime) {
                $heldFor = [math]::Round(((Get-Date) - $winHoldStartTime).TotalSeconds, 1)
                if ($heldFor -lt $WinHoldSeconds) {
                    Write-Host "  [WIN]" -ForegroundColor DarkGray -NoNewline
                    Write-Host " Released after ${heldFor}s — cancelled" -ForegroundColor DarkGray
                }
                $winHoldStartTime = $null
                $winLastShown     = -1
            }
        }

        # ── Win override trigger (exit Console Mode only) ──
        if ($lastMode -and $null -ne $winHoldStartTime -and ((Get-Date) - $winHoldStartTime).TotalSeconds -ge $WinHoldSeconds) {
            Write-Host "  [WIN]" -ForegroundColor Red -NoNewline
            Write-Host " Override triggered — exiting Console Mode" -ForegroundColor Red
            Set-DesktopMode
            $lastMode            = $false
            $disconnectStartTime = $null
            $manualOverride      = $true
            $overrideDirection   = "desktop"
            $winHoldStartTime = $null
            $winLastShown     = -1
        }

        # ── RequireSteam exit monitor ──
        if ($RequireSteam -and $lastMode) {
            if (Test-SteamBigPicture) {
                $bigPictureSeen = $true
            }

            if ($bigPictureSeen -and (-not (Test-SteamRunning) -or -not (Test-SteamBigPicture))) {
                Write-Host "  [!]" -ForegroundColor Red -NoNewline
                Write-Host " Steam / Big Picture closed — switching to Desktop Mode" -ForegroundColor Red
                Set-DesktopMode
                $lastMode            = $false
                $disconnectStartTime = $null
                $manualOverride      = $false
                $overrideDirection   = $null
                $bigPictureSeen      = $false
            }
        }

        # ── Controller check ──
        $controllerConnected = Test-ControllerConnected

        if ($manualOverride) {
            if ($overrideDirection -eq "desktop" -and -not $controllerConnected) {
                Write-Host "  [o]" -ForegroundColor DarkGray -NoNewline
                Write-Host " Manual override cleared — ready for next connect" -ForegroundColor DarkGray
                $manualOverride    = $false
                $overrideDirection = $null
            }
            if ($overrideDirection -eq "desktop" -and $controllerConnected) {
                for ($tick = 0; $tick -lt 10; $tick++) {
                    if (Test-GuideButtonPressed) {
                        Write-Host "  [G]" -ForegroundColor Green -NoNewline
                        Write-Host " Guide button detected — entering Console Mode" -ForegroundColor Green
                        if (Set-ConsoleMode) {
                            $lastMode            = $true
                            $disconnectStartTime = $null
                            $manualOverride      = $false
                            $overrideDirection   = $null
                        }
                        break
                    }
                    Start-Sleep -Milliseconds 50
                }
            }
            else {
                Start-Sleep -Milliseconds 500
            }
        }
        else {
            if ($controllerConnected) {
                if ($null -ne $disconnectStartTime) {
                    $wasGone = [math]::Round(((Get-Date) - $disconnectStartTime).TotalSeconds, 0)
                    Write-Host "  [+]" -ForegroundColor Green -NoNewline
                    Write-Host " Controller reconnected after " -ForegroundColor White -NoNewline
                    Write-Host "${wasGone}s" -ForegroundColor Green
                    $disconnectStartTime = $null
                    $announcedController = $false
                }

                if (-not $announcedController) {
                    if ($AutoSwitch) {
                        Write-Host "  [+] " -ForegroundColor Green -NoNewline
                        Write-Host "Controller detected — entering Console Mode" -ForegroundColor Green
                    }
                    else {
                        Write-Host "  [+] " -ForegroundColor Green -NoNewline
                        Write-Host "Controller detected — press Guide button to enter Console Mode" -ForegroundColor Green
                    }
                    $announcedController = $true
                }

                if (-not $lastMode) {
                    if ($AutoSwitch) {
                        if (Set-ConsoleMode) {
                            $lastMode = $true
                        }
                    }
                    else {
                        for ($tick = 0; $tick -lt 10; $tick++) {
                            if (Test-GuideButtonPressed) {
                                Write-Host "  [G]" -ForegroundColor Green -NoNewline
                                Write-Host " Guide button detected — entering Console Mode" -ForegroundColor Green
                                if (Set-ConsoleMode) {
                                    $lastMode = $true
                                }
                                break
                            }
                            Start-Sleep -Milliseconds 50
                        }
                    }
                }
                else {
                    Start-Sleep -Milliseconds 500
                }
            }
            else {
                if ($announcedController) {
                    $announcedController = $false
                }

                if ($lastMode) {
                    if ($null -eq $disconnectStartTime) {
                        $disconnectStartTime = Get-Date
                        Write-Host "  [-]" -ForegroundColor Yellow -NoNewline
                        Write-Host " Controller disconnected — " -ForegroundColor White -NoNewline
                        Write-Host "waiting ${GracePeriodSeconds}s" -ForegroundColor Yellow -NoNewline
                        Write-Host " before switching..." -ForegroundColor White
                    }
                    else {
                        $elapsed = ((Get-Date) - $disconnectStartTime).TotalSeconds
                        if ($elapsed -ge $GracePeriodSeconds) {
                            Write-Host "  [!]" -ForegroundColor Red -NoNewline
                            Write-Host " Grace period expired — switching to Desktop Mode" -ForegroundColor Red
                            Set-DesktopMode
                            $lastMode            = $false
                            $disconnectStartTime = $null
                            $announcedController = $false
                        }
                    }
                }

                Start-Sleep -Milliseconds 500
            }
        }
    }
}
finally {
    Write-Host ""
    Write-Host "  [i] " -ForegroundColor DarkGray -NoNewline
    Write-Host "Shutting down..." -ForegroundColor DarkGray
    if ($lastMode) {
        Write-Host "  [*] " -ForegroundColor Cyan -NoNewline
        Write-Host "Restoring Desktop Mode..." -ForegroundColor White
        Set-DesktopMode
    }
}
