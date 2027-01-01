# MEP CAD Tool — Always-On Silent Windows Auto-Updater Agent (Runs every 5 min even when AutoCAD is CLOSED)
$ErrorActionPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$agentDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$cfgPath    = Join-Path $agentDir 'updater_config.json'
$logPath    = Join-Path $agentDir 'autoupdate_log.txt'
$markerPath = Join-Path $agentDir 'last_auto_update.txt'

function Write-Log([string]$msg) {
    try {
        Add-Content -LiteralPath $logPath -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [AGENT] $msg" -Encoding UTF8
    } catch {}
}

function Parse-NormVer([string]$v) {
    if ([string]::IsNullOrWhiteSpace($v)) { return [version]'0.0.0.0' }
    $s = $v.Trim().TrimStart('v', 'V')
    $raw = $s.Split('.')
    $p = @(0, 0, 0, 0)
    for ($i = 0; $i -lt [Math]::Min(4, $raw.Length); $i++) {
        if ($raw[$i] -match '\d+') { $p[$i] = [int]$Matches[0] }
    }
    return [version]::new($p[0], $p[1], $p[2], $p[3])
}

function Test-ValidPeDll([string]$path, [long]$minBytes) {
    try {
        if (-not (Test-Path -LiteralPath $path)) { return $false }
        $fi = Get-Item -LiteralPath $path
        if ($fi.Length -lt $minBytes) { return $false }
        $fs = [System.IO.File]::OpenRead($path)
        try {
            $b0 = $fs.ReadByte()
            $b1 = $fs.ReadByte()
            return ($b0 -eq 0x4D -and $b1 -eq 0x5A)
        } finally { $fs.Dispose() }
    } catch { return $false }
}

if (-not (Test-Path -LiteralPath $cfgPath)) { exit 0 }

$mutexName = 'Global\MepCadTool_AlwaysOnUpdater_Mutex'
$createdNew = $false
$mutex = $null
try {
    $mutex = New-Object System.Threading.Mutex($true, $mutexName, [ref]$createdNew)
    if (-not $createdNew) { exit 0 }
} catch {}

try {
    $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $manifestUrl = ($cfg.manifestUrl + '').Trim()
    $installedVer = ($cfg.installedVersion + '').Trim()
    $contentsDir = ($cfg.contentsDir + '').Trim()

    if ([string]::IsNullOrWhiteSpace($manifestUrl) -or [string]::IsNullOrWhiteSpace($contentsDir)) { exit 0 }
    if (-not (Test-Path -LiteralPath $contentsDir)) { exit 0 }

    $sep = if ($manifestUrl.Contains('?')) { '&' } else { '?' }
    $freshUrl = "$manifestUrl${sep}t=$([DateTime]::UtcNow.Ticks)"

    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add('User-Agent', "MepCadTool-Agent/$installedVer")
    $wc.Headers.Add('Cache-Control', 'no-cache')
    $jsonText = $wc.DownloadString($freshUrl)
    $wc.Dispose()

    $remote = $jsonText | ConvertFrom-Json
    $remoteVer = ($remote.version + '').Trim()
    if ([string]::IsNullOrWhiteSpace($remoteVer)) { exit 0 }

    $vCur = Parse-NormVer $installedVer
    $vRem = Parse-NormVer $remoteVer
    if ($vRem -le $vCur) { exit 0 }

    $safeVer = ($remoteVer -replace '[^0-9A-Za-z._\-]', '')
    $stageDir = Join-Path $agentDir ("Stage\" + $safeVer)
    $targets = @()
    if ($remote.dll2020Url -and (Test-Path (Join-Path $contentsDir '2020_2024'))) { $targets += ,@('2020_2024', [string]$remote.dll2020Url) }
    if ($remote.dll2025Url -and (Test-Path (Join-Path $contentsDir '2025_2026'))) { $targets += ,@('2025_2026', [string]$remote.dll2025Url) }
    if ($remote.dll2027Url -and (Test-Path (Join-Path $contentsDir '2027')))      { $targets += ,@('2027',      [string]$remote.dll2027Url) }
    if ($targets.Count -eq 0) { exit 0 }

    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    $pairs = @()
    foreach ($t in $targets) {
        $sub = $t[0]
        $url = $t[1]
        $subStage = Join-Path $stageDir $sub
        New-Item -ItemType Directory -Force -Path $subStage | Out-Null
        $stagedDll = Join-Path $subStage 'HvacDuctPlugin.dll'
        $dstDll    = Join-Path (Join-Path $contentsDir $sub) 'HvacDuctPlugin.dll'

        if (-not (Test-ValidPeDll $stagedDll 51200)) {
            $dSep = if ($url.Contains('?')) { '&' } else { '?' }
            $dlUrl = "$url${dSep}t=$([DateTime]::UtcNow.Ticks)"
            $dwc = New-Object System.Net.WebClient
            $dwc.Headers.Add('User-Agent', "MepCadTool-Agent/$installedVer")
            $dwc.DownloadFile($dlUrl, $stagedDll)
            $dwc.Dispose()
        }

        if (-not (Test-ValidPeDll $stagedDll 51200)) {
            Write-Log "Validation failed for $sub ($remoteVer). Will retry next tick."
            exit 0
        }
        $pairs += ,@($stagedDll, $dstDll)
    }

    # Check if AutoCAD is currently running
    $acadProcs = Get-Process -Name 'acad' -ErrorAction SilentlyContinue
    if ($acadProcs) {
        Write-Log "v$remoteVer downloaded & verified in Stage — waiting for AutoCAD to close."
        exit 0
    }

    # AutoCAD is CLOSED -> Apply update IMMEDIATELY!
    $allOk = $true
    foreach ($p in $pairs) {
        $copied = $false
        for ($try = 0; $try -lt 8; $try++) {
            try {
                Copy-Item -LiteralPath $p[0] -Destination $p[1] -Force -ErrorAction Stop
                $copied = $true
                break
            } catch {
                Start-Sleep -Milliseconds 700
            }
        }
        if (-not $copied) { $allOk = $false; Write-Log "Could not overwrite locked DLL: $($p[1])" }
    }

    if ($allOk) {
        $cfg.installedVersion = $remoteVer
        ($cfg | ConvertTo-Json -Depth 3) | Set-Content -LiteralPath $cfgPath -Encoding UTF8
        Set-Content -LiteralPath $markerPath -Value $remoteVer -Encoding UTF8
        Remove-Item -LiteralPath (Join-Path $agentDir 'Stage') -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log "SUCCESS: Updated AutoCAD plugin to v$remoteVer automatically while AutoCAD was closed!"
    }
}
catch {
    Write-Log "Agent error: $($_.Exception.Message)"
}
finally {
    if ($mutex) {
        try { $mutex.ReleaseMutex() } catch {}
        try { $mutex.Dispose() } catch {}
    }
}
