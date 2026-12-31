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
    /// محرك التحديث الصامت التلقائي بالكامل (Zero-Click / Zero-Popup / Zero-UAC):
    /// • يعمل تلقائياً في الخلفية بمجرد فتح أوتوكاد وكل 4 ساعات بدون أي تدخل من المستخدم
    /// • يفحص version.json على GitHub Releases ويحمّل ملفات الـ DLL المحدّثة بصمت ويتحقق من سلامتها (MZ Header)
    /// • يطلق مراقباً خفياً (0% CPU) ينتظر إغلاق أوتوكاد ويستبدل الـ DLL تلقائياً بدون أي نافذة أو Setup
    /// • عند فتح أوتوكاد في المرة التالية يشتغل الإصدار الجديد مباشرةً!
    /// </summary>
    public static class OnlineUpdateService
    {
        private static readonly object _syncLock = new object();
        private static bool _started = false;
        private static bool _silentCheckRunning = false;
        private static string _stagedVersion = "";
        private static Timer _periodicTimer;

        private static string LocalDataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepCadTool");

        private static string UpdateLogPath => Path.Combine(LocalDataDir, "autoupdate_log.txt");
        private static string AppliedMarkerPath => Path.Combine(LocalDataDir, "last_auto_update.txt");

        public static string StagedVersion => _stagedVersion;

        public static bool IsNewerVersion(string currentVer, string remoteVer)
        {
            if (Version.TryParse(CleanVer(currentVer), out Version cur) &&
                Version.TryParse(CleanVer(remoteVer), out Version rem))
            {
                return rem > cur;
            }
            return !string.IsNullOrWhiteSpace(remoteVer) &&
                   !string.Equals(CleanVer(currentVer), CleanVer(remoteVer), StringComparison.OrdinalIgnoreCase);
        }

        private static string CleanVer(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return "0.0.0";
            string s = v.Trim().TrimStart('v', 'V');
            string[] parts = s.Split('.');
            if (parts.Length == 2) s += ".0";
            return s;
        }

        private static void WriteUpdateLog(string message)
        {
            try
            {
                Directory.CreateDirectory(LocalDataDir);
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                File.AppendAllText(UpdateLogPath, line, Encoding.UTF8);
            }
            catch { }
        }

        /// <summary>
        /// نقطة تشغيل التحديث التلقائي الصامت — تُستدعى تلقائياً عند إقلاع أوتوكاد من PluginInit
        /// </summary>
        public static void StartSilentAutoUpdater()
        {
            lock (_syncLock)
            {
                if (_started) return;
                _started = true;
            }

            // إذا كان التحديث قد اكتمل بصمت بعد الإغلاق السابق نكتب سطراً هادئاً في سطر الأوامر فقط
            NotifyIfUpdatedOnLastClose();

            if (string.IsNullOrWhiteSpace(LicenseConfig.UpdateManifestUrl))
            {
                WriteUpdateLog("Silent updater skipped: UpdateManifestUrl is empty.");
                return;
            }

            // أول فحص صامت بعد 5 ثوانٍ من فتح أوتوكاد، ثم كل 4 ساعات تلقائياً
            _periodicTimer = new Timer(
                _ => { var ignored = RunSilentBackgroundUpdateCycleAsync(); },
                null,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromHours(4));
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

        /// <summary>
        /// دورة الفحص والتحميل والتجهيز الصامتة بالكامل في الخلفية
        /// </summary>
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
                {
                    return true;
                }

                string contentsRoot = ResolveBundleContentsDir();
                if (string.IsNullOrEmpty(contentsRoot) || !Directory.Exists(contentsRoot))
                {
                    WriteUpdateLog("Cannot locate bundle Contents directory.");
                    return false;
                }

                // تحديد ملفات الـ DLL المطلوب تحديثها بناءً على المجلدات الموجودة داخل الحزمة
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
                string stageDir = Path.Combine(LocalDataDir, "SilentStage", safeVer);
                if (Directory.Exists(stageDir))
                {
                    try { Directory.Delete(stageDir, true); } catch { }
                }
                Directory.CreateDirectory(stageDir);

                var stagedPairs = new List<(string SrcDll, string DstDll)>();
                foreach (var t in targets)
                {
                    string subStage = Path.Combine(stageDir, t.SubFolder);
                    Directory.CreateDirectory(subStage);
                    string stagedDll = Path.Combine(subStage, "HvacDuctPlugin.dll");
                    string targetDll = Path.Combine(contentsRoot, t.SubFolder, "HvacDuctPlugin.dll");

                    bool ok = await DownloadAndValidateDllAsync(t.Url, stagedDll).ConfigureAwait(false);
                    if (ok)
                    {
                        stagedPairs.Add((stagedDll, targetDll));
                    }
                    else
                    {
                        WriteUpdateLog($"Download/validation failed for {t.SubFolder} ({t.Url}). Aborting silent swap.");
                        return false;
                    }
                }

                if (stagedPairs.Count == 0)
                    return false;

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

                // التحقق الصارم من سلامة الـ DLL: حجم >= 50KB وترويسة PE صالحة ('M','Z') لمنع أي ملف تالف
                var fi = new FileInfo(destPath);
                if (!fi.Exists || fi.Length < 51200) return false;

                byte[] hdr = new byte[2];
                using (var fsCheck = new FileStream(destPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fsCheck.Read(hdr, 0, 2) != 2) return false;
                }
                return hdr[0] == 0x4D && hdr[1] == 0x5A;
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
                Directory.CreateDirectory(LocalDataDir);
                int curPid = Process.GetCurrentProcess().Id;
                string scriptPath = Path.Combine(LocalDataDir, "apply_silent_update.ps1");

                string PsEsc(string p) => (p ?? "").Replace("'", "''");

                var sb = new StringBuilder();
                sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
                sb.AppendLine($"$acadPid = {curPid}");
                sb.AppendLine($"$logFile = '{PsEsc(UpdateLogPath)}'");
                sb.AppendLine($"$markerFile = '{PsEsc(AppliedMarkerPath)}'");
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
                    sb.AppendLine("  } catch {");
                    sb.AppendLine("    Start-Sleep -Milliseconds 1200");
                    sb.AppendLine("  }");
                    sb.AppendLine("}");
                    sb.AppendLine("if ($copied) { Log \"Updated: $dst\" } else { $allOk = $false; Log \"Skipped/Locked: $dst\" }");
                }

                sb.AppendLine($"if ($allOk) {{ Set-Content -Path $markerFile -Value '{PsEsc(targetVersion)}' -Encoding UTF8; Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue; Log 'Silent update v{PsEsc(targetVersion)} applied cleanly.' }}");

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
            {
                return (false, null, "Update server URL is empty.");
            }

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
                    {
                        return (false, null, $"Update server returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
                    }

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
                    {
                        return (false, null, "Invalid version.json format returned from server.");
                    }

                    return (true, m, "");
                }
            }
            catch (System.Exception ex)
            {
                return (false, null, $"Could not connect to update server: {ex.Message}");
            }
        }

        public static async Task<string> DownloadInstallerAsync(
            string installerUrl,
            string targetVersion,
            Action<int, string> onProgress)
        {
#if NETFRAMEWORK
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
            string tempDir = Path.Combine(Path.GetTempPath(), "MepCadTool_Update");
            Directory.CreateDirectory(tempDir);
            string safeVer = Regex.Replace(targetVersion ?? "latest", @"[^0-9A-Za-z._\-]", "");
            string destPath = Path.Combine(tempDir, $"MepCadTool_Setup_v{safeVer}.exe");

            if (File.Exists(destPath))
            {
                try { File.Delete(destPath); } catch { }
            }

            var handler = new HttpClientHandler { AllowAutoRedirect = true };
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) })
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepCadTool/{LicenseConfig.CurrentVersion}");

                using (HttpResponseMessage resp = await client.GetAsync(installerUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long totalBytes = resp.Content.Headers.ContentLength ?? -1L;

                    using (Stream remoteStream = await resp.Content.ReadAsStreamAsync())
                    using (FileStream localFile = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        long readTotal = 0;
                        int bytesRead;

                        while ((bytesRead = await remoteStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            await localFile.WriteAsync(buffer, 0, bytesRead);
                            readTotal += bytesRead;

                            if (totalBytes > 0)
                            {
                                int pct = (int)Math.Min(100, (readTotal * 100L) / totalBytes);
                                double mbDone = readTotal / 1048576.0;
                                double mbTot = totalBytes / 1048576.0;
                                onProgress?.Invoke(pct, $"Downloading update... {pct}% ({mbDone:0.0} / {mbTot:0.0} MB)");
                            }
                            else
                            {
                                double mbDone = readTotal / 1048576.0;
                                onProgress?.Invoke(50, $"Downloading update... {mbDone:0.0} MB");
                            }
                        }
                    }
                }
            }

            return destPath;
        }

        public static void LaunchInstallerAndCloseHint(string installerExePath)
        {
            var psi = new ProcessStartInfo
            {
                FileName = installerExePath,
                Arguments = "/VERYSILENT /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            };
            Process.Start(psi);
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return "";
            var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            string val = m.Groups[1].Value;
            return val
                .Replace("\\n", "\n")
                .Replace("\\r", "")
                .Replace("\\t", "\t")
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\");
        }
    }

    // =========================================================================
    // نافذة حالة التحديث التلقائي الصامت (تفتح فقط إذا ضغط المستخدم على زر Update يدوياً)
    // =========================================================================
    public class AutoUpdateDialog : Window
    {
        private readonly TextBlock _lblStatus;
        private readonly TextBlock _lblVersions;
        private readonly TextBox _txtNotes;
        private readonly Button _btnCheck;
        private readonly Button _btnClose;

        private RemoteUpdateManifest _latestManifest;
        private bool _isBusy;

        public AutoUpdateDialog(RemoteUpdateManifest preloadedManifest = null)
        {
            _latestManifest = preloadedManifest;

            Title = "MEP CAD Tool — Silent Auto-Update Status";
            Width = 520;
            SizeToContent = SizeToContent.Height;
            MinWidth = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };

            root.Children.Add(new TextBlock
            {
                Text = "MEP CAD Tool — Automatic Background Updater",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });

            _lblVersions = new TextBlock
            {
                Text = $"Installed Version: v{LicenseConfig.CurrentVersion}  |  Auto-Update: ACTIVE (تلقائي بالخلفية)",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 225, 240)),
                Margin = new Thickness(0, 6, 0, 10)
            };
            root.Children.Add(_lblVersions);

            var statusBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 36, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 85, 110)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };
            _lblStatus = new TextBlock
            {
                Text = "جاري الفحص والتحديث التلقائي في الخلفية...",
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                TextWrapping = TextWrapping.Wrap
            };
            statusBorder.Child = _lblStatus;
            root.Children.Add(statusBorder);

            _txtNotes = new TextBox
            {
                Height = 105,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 82, 100)),
                Text = "..."
            };
            root.Children.Add(_txtNotes);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            _btnCheck = new Button
            {
                Content = "Check & Sync Now (فحص ومزامنة الآن)",
                Width = 225,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 150, 105)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0)
            };
            _btnCheck.Click += async (s, e) => await RunSilentSyncCheckAsync();

            _btnClose = new Button
            {
                Content = "Close",
                Width = 80,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            _btnClose.Click += (s, e) => Close();

            btnRow.Children.Add(_btnCheck);
            btnRow.Children.Add(_btnClose);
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
            _lblStatus.Text = "جاري فحص أحدث إصدار على السحابة وتجهيزه تلقائياً...";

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
            _txtNotes.Text = string.IsNullOrWhiteSpace(_latestManifest.Notes) ? "Automatic background update ready." : _latestManifest.Notes;

            if (OnlineUpdateService.IsNewerVersion(LicenseConfig.CurrentVersion, _latestManifest.Version))
            {
                bool staged = await OnlineUpdateService.RunSilentBackgroundUpdateCycleAsync();
                if (staged)
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165));
                    _lblStatus.Text = $"✅ تم تحميل الإصدار v{_latestManifest.Version} تلقائياً بالخلفية — سيُطبّق فوراً عند إغلاق أوتوكاد بدون أي تنزيل أو تثبيت يدوي!";
                }
                else
                {
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 185, 95));
                    _lblStatus.Text = $"يوجد إصدار v{_latestManifest.Version}، لكن النسخة على السيرفر لا تحتوي روابط DLL المباشرة بعد.";
                }
            }
            else
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 210, 255));
                _lblStatus.Text = $"✅ لديك أحدث إصدار (v{LicenseConfig.CurrentVersion}) — التحديث التلقائي الصامت يعمل بالخلفية.";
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
