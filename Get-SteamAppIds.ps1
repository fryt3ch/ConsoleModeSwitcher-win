param(
    [string]$SteamPath = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath,
    [switch]$AsObject
)

if (-not $SteamPath -or -not (Test-Path -LiteralPath $SteamPath)) {
    Write-Error "Steam installation not found. Pass -SteamPath explicitly."
    exit 1
}

function Get-InstalledSteamApps {
    param([string]$Root)

    $rows = New-Object System.Collections.Generic.List[object]
    $libraries = @($Root)
    $libraryFile = Join-Path $Root 'steamapps\libraryfolders.vdf'

    if (Test-Path -LiteralPath $libraryFile) {
        $content = Get-Content -LiteralPath $libraryFile -Raw
        $libraries += [regex]::Matches($content, '"path"\s+"([^"]+)"') | ForEach-Object {
            $_.Groups[1].Value -replace '\\\\', '\'
        }
    }

    $libraries | Sort-Object -Unique | ForEach-Object {
        $steamApps = Join-Path $_ 'steamapps'
        if (Test-Path -LiteralPath $steamApps) {
            Get-ChildItem -LiteralPath $steamApps -Filter 'appmanifest_*.acf' -ErrorAction SilentlyContinue | ForEach-Object {
                $text  = Get-Content -LiteralPath $_.FullName -Raw
                $appId = [regex]::Match($text, '"appid"\s+"(\d+)"').Groups[1].Value
                $name  = [regex]::Match($text, '"name"\s+"([^"]*)"').Groups[1].Value
                if ($appId) {
                    $rows.Add([pscustomobject]@{
                        AppID  = [uint64]$appId
                        Name   = $name
                        Source = 'Steam'
                    })
                }
            }
        }
    }

    return $rows
}

function Read-ShortcutVdf {
    param([string]$Path)

    $script:vdfBytes = [System.IO.File]::ReadAllBytes($Path)
    $script:vdfPos   = 0

    function Read-CString {
        $sb = New-Object System.Text.StringBuilder
        while ($script:vdfPos -lt $script:vdfBytes.Length) {
            $c = $script:vdfBytes[$script:vdfPos]
            $script:vdfPos++
            if ($c -eq 0) { break }
            [void]$sb.Append([char]$c)
        }
        return $sb.ToString()
    }

    function Read-BinaryNode {
        $node = [ordered]@{}
        while ($true) {
            if ($script:vdfPos -ge $script:vdfBytes.Length) { break }
            $type = $script:vdfBytes[$script:vdfPos]
            $script:vdfPos++
            if ($type -eq 0x08) { break }
            $key = Read-CString
            switch ($type) {
                0x00 { $node[$key] = Read-BinaryNode }
                0x01 { $node[$key] = Read-CString }
                0x02 { $node[$key] = [BitConverter]::ToInt32($script:vdfBytes, $script:vdfPos); $script:vdfPos += 4 }
                0x03 { $node[$key] = [BitConverter]::ToSingle($script:vdfBytes, $script:vdfPos); $script:vdfPos += 4 }
                0x07 { $node[$key] = [BitConverter]::ToUInt64($script:vdfBytes, $script:vdfPos); $script:vdfPos += 8 }
                0x0A { $node[$key] = [BitConverter]::ToInt64($script:vdfBytes, $script:vdfPos); $script:vdfPos += 8 }
                default { $node[$key] = $null }
            }
        }
        return $node
    }

    $script:vdfPos = 1
    $null = Read-CString
    return Read-BinaryNode
}

function Get-ShortcutApps {
    param([string]$Root)

    $rows = New-Object System.Collections.Generic.List[object]
    $activeUser = (Get-ItemProperty 'HKCU:\Software\Valve\Steam\ActiveProcess' -ErrorAction SilentlyContinue).ActiveUser
    $files = @()

    if ($activeUser) {
        $files += Join-Path $Root "userdata\$activeUser\config\shortcuts.vdf"
    }
    else {
        $userData = Join-Path $Root 'userdata'
        if (Test-Path -LiteralPath $userData) {
            $files += Get-ChildItem -LiteralPath $userData -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                Join-Path $_.FullName 'config\shortcuts.vdf'
            }
        }
    }

    $files | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object {
        $data = Read-ShortcutVdf -Path $_
        foreach ($key in $data.Keys) {
            $shortcut = $data[$key]
            $rawAppId = $shortcut['appid']
            if ($null -eq $rawAppId) { continue }

            $appId = [BitConverter]::ToUInt32([BitConverter]::GetBytes([int32]$rawAppId), 0)
            $rows.Add([pscustomobject]@{
                AppID  = [uint64]$appId
                Name   = [string]$shortcut['AppName']
                Source = 'Shortcut'
            })
        }
    }

    return $rows
}

$all = New-Object System.Collections.Generic.List[object]

Get-InstalledSteamApps -Root $SteamPath | ForEach-Object { $all.Add($_) }
Get-ShortcutApps -Root $SteamPath | ForEach-Object { $all.Add($_) }

$result = $all | Sort-Object AppID -Unique | Sort-Object Source, Name

if (-not $result) {
    Write-Host "No Steam games or shortcuts found." -ForegroundColor Yellow
    return
}

if ($AsObject) {
    $result
}
else {
    $result | Format-Table -AutoSize
}
