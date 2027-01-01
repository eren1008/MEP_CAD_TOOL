using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public class RemoteUpdateManifest
    {
        public string Version { get; set; } = "";
        public string ReleaseDate { get; set; } = "";
        public string Notes { get; set; } = "";
        public string InstallerUrl { get; set; } = "";
        public string Dll2020Url { get; set; } = "";
        public string Dll2025Url { get; set; } = "";
        public string Dll2027Url { get; set; } = "";
    }

    /// <summary>
    /// محرك التحديث الصامت التلقائي بالكامل (Always-On Windows Agent + In-App Sync):
    /// • يثبّت وكيل ويندوز خفياً (Scheduled Task كل 5 دقائق + عند تشغيل الويندوز) يعمل حتى لو كان أوتوكاد مغلقاً تماماً!
    /// • فور نشر أي إصدار جديد على GitHub (مثل 15.0.1.1) يحمّله ويستبدل ملفات الـ DLL تلقائياً بدون فتح أوتوكاد وبدون Check Update!
    /// • ولو كان أوتوكاد مفتوحاً: يفحص كل 5 دقائق بالخلفية ويحمّل النسخة ويطبّقها فور الإغلاق.
    /// </summary>
    public static class OnlineUpdateService
    {
        private const string WindowsTaskName = "MepCadTool_AlwaysOnUpdater";
        private static readonly object _syncLock = new object();
        private static bool _started = false;
        private static bool _silentCheckRunning = false;
        private static string _stagedVersion = "";
        private static Timer _periodicTimer;

        private static string SharedUpdaterDir
        {
            get
            {
                string contents = ResolveBundleContentsDir();
                if (!string.IsNullOrEmpty(contents))
                {
                    DirectoryInfo bundleDir = Directory.GetParent(contents);
                    if (bundleDir != null)
                        return Path.Combine(bundleDir.FullName, "Updater");
                }
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MepCadTool");
            }
        }

        private static string UpdateLogPath => Path.Combine(SharedUpdaterDir, "autoupdate_log.txt");
        private static string AppliedMarkerPath => Path.Combine(SharedUpdaterDir, "last_auto_update.txt");
        private static string ConfigJsonPath => Path.Combine(SharedUpdaterDir, "updater_config.json");

        public static string StagedVersion => _stagedVersion;

        public static bool IsNewerVersion(string currentVer, string remoteVer)
        {
            Version cur = NormalizeVersion(currentVer);
            Version rem = NormalizeVersion(remoteVer);
            return rem > cur;
        }

        private static Version NormalizeVersion(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return new Version(0, 0, 0, 0);
            string s = v.Trim().TrimStart('v', 'V');
            string[] raw = s.Split('.');
            int[] p = new int[4];
            for (int i = 0; i < Math.Min(4, raw.Length); i++)
            {
                Match m = Regex.Match(raw[i], @"\d+");
                if (m.Success) int.TryParse(m.Value, out p[i]);
            }
            return new Version(p[0], p[1], p[2], p[3]);
        }

        private static void WriteUpdateLog(string message)
        {
            try
            {
                Directory.CreateDirectory(SharedUpdaterDir);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                File.AppendAllText(UpdateLogPath, line, Encoding.UTF8);
            }
            catch { }
        }

        public static void StartSilentAutoUpdater()
        {
            lock (_syncLock)
            {
                if (_started) return;
                _started = true;
            }

            NotifyIfUpdatedOnLastClose();

            if (string.IsNullOrWhiteSpace(LicenseConfig.UpdateManifestUrl))
            {
                WriteUpdateLog("Silent updater skipped: UpdateManifestUrl is empty.");
                return;
            }

            Task.Run(() => EnsureWindowsBackgroundAgentInstalled());

            _periodicTimer = new Timer(
                _ => { var ignored = RunSilentBackgroundUpdateCycleAsync(); },
                null,
                TimeSpan.FromSeconds(3),
                TimeSpan.FromMinutes(5));
        }

        public static void StopBackgroundTimer()
        {
            try
            {
                _periodicTimer?.Dispose();
                _periodicTimer = null;
            }
            catch { }
        }

        public static void CheckQuietlyOnStartupAsync()
        {
            StartSilentAutoUpdater();
        }

        public static void EnsureWindowsBackgroundAgentInstalled()
        {
            try
            {
                string dir = SharedUpdaterDir;
                string contents = ResolveBundleContentsDir();
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(contents)) return;
                Directory.CreateDirectory(dir);

                string cfgJson =
                    "{\r\n" +
                    $"  \"manifestUrl\": \"{JsonEsc(LicenseConfig.UpdateManifestUrl)}\",\r\n" +
                    $"  \"installedVersion\": \"{JsonEsc(LicenseConfig.CurrentVersion)}\",\r\n" +
                    $"  \"contentsDir\": \"{JsonEsc(contents)}\"\r\n" +
                    "}\r\n";
                File.WriteAllText(ConfigJsonPath, cfgJson, new UTF8Encoding(false));

                string agentPs1 = Path.Combine(dir, "MepCadAutoUpdateAgent.ps1");
                string vbsPath = Path.Combine(dir, "RunAgentHidden.vbs");
                string regPs1 = Path.Combine(dir, "RegisterAgentTask.ps1");

                File.WriteAllText(agentPs1, GetEmbeddedAgentScript(), new UTF8Encoding(false));

                string vbsBody =
                    "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
                    "sh.Run \"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"\"" + agentPs1 + "\"\"\", 0, False\r\n";
                File.WriteAllText(vbsPath, vbsBody, Encoding.ASCII);

                string regScript =
                    "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                    $"$tn = '{WindowsTaskName}'\r\n" +
                    $"$vbs = '{vbsPath.Replace("'", "''")}'\r\n" +
                    "try {\r\n" +
                    "  $act = New-ScheduledTaskAction -Execute 'wscript.exe' -Argument \"//B //Nologo `\"$vbs`\"\"\r\n" +
                    "  $t1 = New-ScheduledTaskTrigger -AtLogOn\r\n" +
                    "  $t2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 5) -RepetitionDuration (New-TimeSpan -Days 3650)\r\n" +
                    "  $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 4)\r\n" +
                    "  Register-ScheduledTask -TaskName $tn -Action $act -Trigger @($t1,$t2) -Settings $set -Force | Out-Null\r\n" +
                    "} catch {\r\n" +
                    "  & schtasks.exe /Create /F /SC MINUTE /MO 5 /TN $tn /TR \"wscript.exe //B //Nologo `\"$vbs`\"\" | Out-Null\r\n" +
                    "}\r\n";
                File.WriteAllText(regPs1, regScript, new UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{regPs1}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process proc = Process.Start(psi))
                {
                    proc?.WaitForExit(8000);
                }
            }
            catch (System.Exception ex)
            {
                WriteUpdateLog("Background agent setup warning: " + ex.Message);
            }
        }

        private static void NotifyIfUpdatedOnLastClose()
        {
            try
            {
                if (!File.Exists(AppliedMarkerPath)) return;
                string ver = (File.ReadAllText(AppliedMarkerPath, Encoding.UTF8) ?? "").Trim();
                File.Delete(AppliedMarkerPath);
                if (!string.IsNullOrEmpty(ver))
                {
                    WriteUpdateLog($"Previous silent update confirmed live: v{ver} (Running v{LicenseConfig.CurrentVersion}).");
                    var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                    doc?.Editor?.WriteMessage($"\n[MEP CAD Tool] Updated automatically to v{LicenseConfig.CurrentVersion}.\n");
                }
            }
            catch { }
        }

        public static async Task<bool> RunSilentBackgroundUpdateCycleAsync()
        {
            lock (_syncLock)
            {
                if (_silentCheckRunning) return false;
                _silentCheckRunning = true;
            }

            try
            {
                var res = await FetchManifestAsync().ConfigureAwait(false);
                if (!res.Ok || res.Manifest == null)
                {
                    WriteUpdateLog($"Silent check skipped/offline: {res.Error}");
                    return false;
                }

                RemoteUpdateManifest m = res.Manifest;
                if (!IsNewerVersion(LicenseConfig.CurrentVersion, m.Version))
                {
                    WriteUpdateLog($"Up to date (Installed v{LicenseConfig.CurrentVersion}, Remote v{m.Version}).");
                    return false;
                }

                if (string.Equals(_stagedVersion, m.Version, StringComparison.OrdinalIgnoreCase))
                    return true;

                string contentsRoot = ResolveBundleContentsDir();
                if (string.IsNullOrEmpty(contentsRoot) || !Directory.Exists(contentsRoot))
                {
                    WriteUpdateLog("Cannot locate bundle Contents directory.");
                    return false;
                }

                var targets = new List<(string SubFolder, string Url)>();
                if (!string.IsNullOrWhiteSpace(m.Dll2020Url) && Directory.Exists(Path.Combine(contentsRoot, "2020_2024")))
                    targets.Add(("2020_2024", m.Dll2020Url));
                if (!string.IsNullOrWhiteSpace(m.Dll2025Url) && Directory.Exists(Path.Combine(contentsRoot, "2025_2026")))
                    targets.Add(("2025_2026", m.Dll2025Url));
                if (!string.IsNullOrWhiteSpace(m.Dll2027Url) && Directory.Exists(Path.Combine(contentsRoot, "2027")))
                    targets.Add(("2027", m.Dll2027Url));

                if (targets.Count == 0)
                {
                    WriteUpdateLog($"New version v{m.Version} detected, but version.json has no direct DLL URLs yet.");
                    return false;
                }

                string safeVer = Regex.Replace(m.Version ?? "latest", @"[^0-9A-Za-z._\-]", "");
                string stageDir = Path.Combine(SharedUpdaterDir, "Stage", safeVer);
                Directory.CreateDirectory(stageDir);

                var stagedPairs = new List<(string SrcDll, string DstDll)>();
                foreach (var t in targets)
                {
                    string subStage = Path.Combine(stageDir, t.SubFolder);
                    Directory.CreateDirectory(subStage);
                    string stagedDll = Path.Combine(subStage, "HvacDuctPlugin.dll");
                    string targetDll = Path.Combine(contentsRoot, t.SubFolder, "HvacDuctPlugin.dll");

                    bool ok = IsValidPeDll(stagedDll, 51200) || await DownloadAndValidateDllAsync(t.Url, stagedDll).ConfigureAwait(false);
                    if (ok) stagedPairs.Add((stagedDll, targetDll));
                    else
                    {
                        WriteUpdateLog($"Download/validation failed for {t.SubFolder} ({t.Url}).");
                        return false;
                    }
                }

                if (stagedPairs.Count == 0) return false;

                if (LaunchHiddenSwapWatcher(m.Version, stageDir, stagedPairs))
                {
                    _stagedVersion = m.Version;
                    WriteUpdateLog($"Silent update v{m.Version} downloaded ({stagedPairs.Count} target DLLs) and armed for auto-apply on AutoCAD close.");
                    return true;
                }
                return false;
            }
            catch (System.Exception ex)
            {
                WriteUpdateLog($"Silent background update error: {ex.Message}");
                return false;
            }
            finally
            {
                lock (_syncLock) { _silentCheckRunning = false; }
            }
        }

        private static string ResolveBundleContentsDir()
        {
            try
            {
                string dllPath = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(dllPath))
                {
                    DirectoryInfo verDir = Directory.GetParent(dllPath);
                    DirectoryInfo contentsDir = verDir?.Parent;
                    if (contentsDir != null && string.Equals(contentsDir.Name, "Contents", StringComparison.OrdinalIgnoreCase))
                        return contentsDir.FullName;
                }
            }
            catch { }

            string defPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", "ApplicationPlugins", "HvacDuctTool.bundle", "Contents");
            return Directory.Exists(defPath) ? defPath : "";
        }

        private static bool IsValidPeDll(string path, long minBytes)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < minBytes) return false;
                byte[] hdr = new byte[2];
                using (var fsCheck = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fsCheck.Read(hdr, 0, 2) != 2) return false;
                }
                return hdr[0] == 0x4D && hdr[1] == 0x5A;
            }
            catch { return false; }
        }

        private static async Task<bool> DownloadAndValidateDllAsync(string url, string destPath)
        {
            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string sep = url.Contains("?") ? "&" : "?";
                string freshUrl = $"{url}{sep}t={DateTime.UtcNow.Ticks}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepCadTool/{LicenseConfig.CurrentVersion}");
                    using (HttpResponseMessage resp = await client.GetAsync(freshUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return false;
                        using (Stream remote = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (FileStream fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            await remote.CopyToAsync(fs).ConfigureAwait(false);
                        }
                    }
                }
                return IsValidPeDll(destPath, 51200);
            }
            catch (System.Exception ex)
            {
                WriteUpdateLog($"DLL download error: {ex.Message}");
                return false;
            }
        }

        private static bool LaunchHiddenSwapWatcher(
            string targetVersion,
            string stageDir,
            List<(string SrcDll, string DstDll)> pairs)
        {
            try
            {
                Directory.CreateDirectory(SharedUpdaterDir);
                int curPid = Process.GetCurrentProcess().Id;
                string scriptPath = Path.Combine(SharedUpdaterDir, "apply_silent_update.ps1");

                string PsEsc(string p) => (p ?? "").Replace("'", "''");

                var sb = new StringBuilder();
                sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
                sb.AppendLine($"$acadPid = {curPid}");
                sb.AppendLine($"$logFile = '{PsEsc(UpdateLogPath)}'");
                sb.AppendLine($"$markerFile = '{PsEsc(AppliedMarkerPath)}'");
                sb.AppendLine($"$cfgFile = '{PsEsc(ConfigJsonPath)}'");
                sb.AppendLine($"$stageDir = '{PsEsc(stageDir)}'");
                sb.AppendLine("function Log($m) { Add-Content -Path $logFile -Value \"[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [SWAP] $m\" -Encoding UTF8 }");
                sb.AppendLine("try { Wait-Process -Id $acadPid -ErrorAction SilentlyContinue } catch {}");
                sb.AppendLine("Start-Sleep -Milliseconds 1400");
                sb.AppendLine("$allOk = $true");

                foreach (var pair in pairs)
                {
                    sb.AppendLine($"$src = '{PsEsc(pair.SrcDll)}'");
                    sb.AppendLine($"$dst = '{PsEsc(pair.DstDll)}'");
                    sb.AppendLine("$copied = $false");
                    sb.AppendLine("for ($i = 0; $i -lt 25; $i++) {");
                    sb.AppendLine("  try {");
                    sb.AppendLine("    if (Test-Path $src) {");
                    sb.AppendLine("      Copy-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop");
                    sb.AppendLine("      $copied = $true");
                    sb.AppendLine("      break");
                    sb.AppendLine("    }");
                    sb.AppendLine("  } catch { Start-Sleep -Milliseconds 1200 }");
                    sb.AppendLine("}");
                    sb.AppendLine("if ($copied) { Log \"Updated: $dst\" } else { $allOk = $false; Log \"Locked/Failed: $dst\" }");
                }

                sb.AppendLine("if ($allOk) {");
                sb.AppendLine($"  if (Test-Path $cfgFile) {{ try {{ $c = Get-Content $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json; $c.installedVersion = '{PsEsc(targetVersion)}'; ($c | ConvertTo-Json -Depth 3) | Set-Content $cfgFile -Encoding UTF8 }} catch {{}} }}");
                sb.AppendLine($"  Set-Content -Path $markerFile -Value '{PsEsc(targetVersion)}' -Encoding UTF8");
                sb.AppendLine("  Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue");
                sb.AppendLine($"  Log 'Silent update v{PsEsc(targetVersion)} applied cleanly.'");
                sb.AppendLine("}");

                File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
                return true;
            }
            catch (System.Exception ex)
            {
                WriteUpdateLog($"Failed to arm hidden swap watcher: {ex.Message}");
                return false;
            }
        }

        public static async Task<(bool Ok, RemoteUpdateManifest Manifest, string Error)> FetchManifestAsync()
        {
            string url = (LicenseConfig.UpdateManifestUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(url))
                return (false, null, "Update server URL is empty.");

            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string sep = url.Contains("?") ? "&" : "?";
                string freshUrl = $"{url}{sep}t={DateTime.UtcNow.Ticks}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepCadTool/{LicenseConfig.CurrentVersion}");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("Cache-Control", "no-cache");

                    HttpResponseMessage resp = await client.GetAsync(freshUrl).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return (false, null, $"Update server returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var m = new RemoteUpdateManifest
                    {
                        Version = ExtractJsonString(json, "version"),
                        ReleaseDate = ExtractJsonString(json, "releaseDate"),
                        Notes = ExtractJsonString(json, "notes"),
                        InstallerUrl = ExtractJsonString(json, "installerUrl"),
                        Dll2020Url = ExtractJsonString(json, "dll2020Url"),
                        Dll2025Url = ExtractJsonString(json, "dll2025Url"),
                        Dll2027Url = ExtractJsonString(json, "dll2027Url")
                    };

                    if (string.IsNullOrWhiteSpace(m.Version))
                        return (false, null, "Invalid version.json format.");

                    return (true, m, "");
                }
            }
            catch (System.Exception ex)
            {
                return (false, null, $"Cannot reach update server: {ex.Message}");
            }
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            return m.Groups[1].Value
                .Replace("\\n", "\n")
                .Replace("\\r", "")
                .Replace("\\t", "\t")
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\");
        }

        private static string JsonEsc(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");

        private static string GetEmbeddedAgentScript()
        {
            return @"# MEP CAD Tool — Always-On Silent Windows Auto-Updater Agent (Runs every 5 min even when AutoCAD is CLOSED)
$ErrorActionPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$agentDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$cfgPath    = Join-Path $agentDir 'updater_config.json'
$logPath    = Join-Path $agentDir 'autoupdate_log.txt'
$markerPath = Join-Path $agentDir 'last_auto_update.txt'

function Write-Log([string]$msg) {
    try {
        Add-Content -LiteralPath $logPath -Value ""[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] [AGENT] $msg"" -Encoding UTF8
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
    $freshUrl = ""$manifestUrl${sep}t=$([DateTime]::UtcNow.Ticks)""

    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add('User-Agent', ""MepCadTool-Agent/$installedVer"")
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
    $stageDir = Join-Path $agentDir (""Stage\"" + $safeVer)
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
            $dlUrl = ""$url${dSep}t=$([DateTime]::UtcNow.Ticks)""
            $dwc = New-Object System.Net.WebClient
            $dwc.Headers.Add('User-Agent', ""MepCadTool-Agent/$installedVer"")
            $dwc.DownloadFile($dlUrl, $stagedDll)
            $dwc.Dispose()
        }

        if (-not (Test-ValidPeDll $stagedDll 51200)) {
            Write-Log ""Validation failed for $sub ($remoteVer). Will retry next tick.""
            exit 0
        }
        $pairs += ,@($stagedDll, $dstDll)
    }

    # Check if AutoCAD is currently running
    $acadProcs = Get-Process -Name 'acad' -ErrorAction SilentlyContinue
    if ($acadProcs) {
        Write-Log ""v$remoteVer downloaded & verified in Stage — waiting for AutoCAD to close.""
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
        if (-not $copied) { $allOk = $false; Write-Log ""Could not overwrite locked DLL: $($p[1])"" }
    }

    if ($allOk) {
        $cfg.installedVersion = $remoteVer
        ($cfg | ConvertTo-Json -Depth 3) | Set-Content -LiteralPath $cfgPath -Encoding UTF8
        Set-Content -LiteralPath $markerPath -Value $remoteVer -Encoding UTF8
        Remove-Item -LiteralPath (Join-Path $agentDir 'Stage') -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log ""SUCCESS: Updated AutoCAD plugin to v$remoteVer automatically while AutoCAD was closed!""
    }
}
catch {
    Write-Log ""Agent error: $($_.Exception.Message)""
}
finally {
    if ($mutex) {
        try { $mutex.ReleaseMutex() } catch {}
        try { $mutex.Dispose() } catch {}
    }
}
";
        }
    }

    public class AutoUpdateDialog : Window
    {
        private readonly TextBlock _lblVersions;
        private readonly TextBlock _lblStatus;
        private readonly TextBox _txtNotes;
        private readonly Button _btnCheck;
        private RemoteUpdateManifest _latestManifest;
        private bool _isBusy;

        public AutoUpdateDialog()
        {
            Title = "MEP CAD Tool — Always-On Silent Auto-Update Status";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = "MEP CAD Tool — Always-On Silent Auto-Updater",
                FontSize = 15.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });

            _lblVersions = new TextBlock
            {
                Text = $"Installed: v{LicenseConfig.CurrentVersion}  |  Windows Agent: Every 5 min (even when AutoCAD is closed)",
                FontSize = 11.4, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 222, 240)),
                Margin = new Thickness(0, 6, 0, 10)
            };
            root.Children.Add(_lblVersions);

            _lblStatus = new TextBlock
            {
                Text = "جاري فحص ومزامنة التحديث التلقائي...",
                FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110))
            };
            root.Children.Add(new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 85, 110)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10),
                Child = _lblStatus
            });

            _txtNotes = new TextBox
            {
                Height = 95, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                Foreground = WpfBrushes.White, BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 82, 100)),
                Text = "..."
            };
            root.Children.Add(_txtNotes);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _btnCheck = new Button
            {
                Content = "Check & Sync Now (فحص ومزامنة)", Width = 210, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 150, 105)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            _btnCheck.Click += async (s, e) => await RunSilentSyncCheckAsync();

            var btnClose = new Button
            {
                Content = "Close", Width = 80, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnClose.Click += (s, e) => Close();

            btnRow.Children.Add(_btnCheck);
            btnRow.Children.Add(btnClose);
            root.Children.Add(btnRow);
            Content = root;

            Loaded += async (s, e) => await RunSilentSyncCheckAsync();
        }

        private async Task RunSilentSyncCheckAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _btnCheck.IsEnabled = false;
            _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            _lblStatus.Text = "جاري فحص أحدث إصدار وتأكيد تفعيل وكيل الويندوز الصامت...";

            var ignoreAgent = Task.Run(() => OnlineUpdateService.EnsureWindowsBackgroundAgentInstalled());

            var res = await OnlineUpdateService.FetchManifestAsync();
            if (!res.Ok || res.Manifest == null)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 145, 115));
                _lblStatus.Text = res.Error;
                _txtNotes.Text = "تأكد من الاتصال بالإنترنت.";
                _btnCheck.IsEnabled = true;
                _isBusy = false;
                return;
            }

            _latestManifest = res.Manifest;
            _lblVersions.Text = $"Installed: v{LicenseConfig.CurrentVersion}   →   Latest on Cloud: v{_latestManifest.Version} ({_latestManifest.ReleaseDate})";
            _txtNotes.Text = string.IsNullOrWhiteSpace(_latestManifest.Notes) ? "Always-On Windows Auto-Updater is active." : _latestManifest.Notes;

            if (OnlineUpdateService.IsNewerVersion(LicenseConfig.CurrentVersion, _latestManifest.Version))
            {
                bool staged = await OnlineUpdateService.RunSilentBackgroundUpdateCycleAsync();
                if (staged)
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165));
                    _lblStatus.Text = $"✅ تم تحميل الإصدار v{_latestManifest.Version} — سيُطبّق تلقائياً فور إغلاق أوتوكاد! (ووكيل الويندوز يحدّثه تلقائياً كل 5 دقائق حتى لو كان أوتوكاد مغلقاً).";
                }
                else
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 185, 95));
                    _lblStatus.Text = $"يوجد إصدار v{_latestManifest.Version}، لكن روابط DLL المباشرة غير متوفرة بعد في version.json.";
                }
            }
            else
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 210, 255));
                _lblStatus.Text = $"✅ لديك أحدث إصدار (v{LicenseConfig.CurrentVersion}) — وكيل الويندوز الصامت مفعّل ويعمل كل 5 دقائق تلقائياً حتى بدون فتح أوتوكاد.";
            }

            _btnCheck.IsEnabled = true;
            _isBusy = false;
        }
    }

    public class AutoUpdaterCommands
    {
        [CommandMethod("MEP_CHECK_UPDATE")]
        public void CheckForUpdates()
        {
            var dlg = new AutoUpdateDialog();
            AcadApp.ShowModalWindow(dlg);
        }
    }
}
