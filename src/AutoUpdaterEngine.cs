using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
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
    }

    public static class OnlineUpdateService
    {
        private static bool _backgroundCheckDone = false;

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

        public static async Task<(bool Ok, RemoteUpdateManifest Manifest, string Error)> FetchManifestAsync()
        {
            string url = (LicenseConfig.UpdateManifestUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                return (false, null, "Update server URL is not configured yet (رابط التحديث غير مضبوط بعد في LicenseConfig.cs أو GitHub Actions).");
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

                    HttpResponseMessage resp = await client.GetAsync(freshUrl);
                    if (!resp.IsSuccessStatusCode)
                    {
                        return (false, null, $"Update server returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
                    }

                    string json = await resp.Content.ReadAsStringAsync();
                    var m = new RemoteUpdateManifest
                    {
                        Version = ExtractJsonString(json, "version"),
                        ReleaseDate = ExtractJsonString(json, "releaseDate"),
                        Notes = ExtractJsonString(json, "notes"),
                        InstallerUrl = ExtractJsonString(json, "installerUrl")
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
                Arguments = "/CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            };
            Process.Start(psi);
        }

        /// <summary>
        /// فحص صامت مرة واحدة في الخلفية عند تشغيل أوتوكاد؛ لا يزعج المستخدم إلا إذا وُجد إصدار أحدث فعلاً
        /// </summary>
        public static async void CheckQuietlyOnStartupAsync()
        {
            if (_backgroundCheckDone) return;
            _backgroundCheckDone = true;

            if (string.IsNullOrWhiteSpace(LicenseConfig.UpdateManifestUrl))
                return;

            try
            {
                await Task.Delay(4000);
                var res = await FetchManifestAsync();
                if (res.Ok && res.Manifest != null && IsNewerVersion(LicenseConfig.CurrentVersion, res.Manifest.Version))
                {
                    System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
                    {
                        try
                        {
                            var dlg = new AutoUpdateDialog(res.Manifest);
                            AcadApp.ShowModalWindow(dlg);
                        }
                        catch { }
                    });
                }
            }
            catch { }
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
    // نافذة التحديث التلقائي (WPF Dark UI — فحص، عرض الملاحظات، تحميل بشريط تقدم، وتثبيت فوري)
    // =========================================================================
    public class AutoUpdateDialog : Window
    {
        private readonly TextBlock _lblStatus;
        private readonly TextBlock _lblVersions;
        private readonly TextBox _txtNotes;
        private readonly ProgressBar _progressBar;
        private readonly TextBlock _lblProgress;
        private readonly Button _btnCheck;
        private readonly Button _btnDownload;
        private readonly Button _btnClose;

        private RemoteUpdateManifest _latestManifest;
        private bool _isBusy;

        public AutoUpdateDialog(RemoteUpdateManifest preloadedManifest = null)
        {
            _latestManifest = preloadedManifest;

            Title = "MEP CAD Tool — Online Auto-Updater (تحديث الأداة أونلاين)";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            MinWidth = 490;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };

            root.Children.Add(new TextBlock
            {
                Text = "MEP CAD Tool — Cloud Update Center (تحديث البرنامج)",
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });

            _lblVersions = new TextBlock
            {
                Text = $"Installed Version (الإصدار المثبّت حالياً): v{LicenseConfig.CurrentVersion}",
                FontSize = 12.5,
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
                Text = "Checking update server for latest release...",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                TextWrapping = TextWrapping.Wrap
            };
            statusBorder.Child = _lblStatus;
            root.Children.Add(statusBorder);

            root.Children.Add(new TextBlock
            {
                Text = "What's New / Release Notes (ما الجديد في التحديث):",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 205, 225)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _txtNotes = new TextBox
            {
                Height = 115,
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

            _progressBar = new ProgressBar
            {
                Height = 14,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Margin = new Thickness(0, 12, 0, 4),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 44, 54)),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(45, 180, 110)),
                Visibility = System.Windows.Visibility.Collapsed
            };
            root.Children.Add(_progressBar);

            _lblProgress = new TextBlock
            {
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 235, 185)),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = System.Windows.Visibility.Collapsed
            };
            root.Children.Add(_lblProgress);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0)
            };

            _btnCheck = MakeBtn("Check Again (إعادة الفحص)", 160, WpfColor.FromRgb(55, 95, 145));
            _btnCheck.Margin = new Thickness(0, 0, 8, 0);
            _btnCheck.Click += async (s, e) => await RunCheckAsync();

            _btnDownload = MakeBtn("Download & Update (تحديث الآن)", 215, WpfColor.FromRgb(35, 160, 95));
            _btnDownload.Margin = new Thickness(0, 0, 8, 0);
            _btnDownload.IsEnabled = false;
            _btnDownload.Click += OnDownloadClick;

            _btnClose = MakeBtn("Close", 80, WpfColor.FromRgb(75, 82, 94));
            _btnClose.IsCancel = true;
            _btnClose.Click += (s, e) => Close();

            btnRow.Children.Add(_btnCheck);
            btnRow.Children.Add(_btnDownload);
            btnRow.Children.Add(_btnClose);
            root.Children.Add(btnRow);

            Content = root;

            Loaded += async (s, e) =>
            {
                if (_latestManifest != null)
                    DisplayManifest(_latestManifest);
                else
                    await RunCheckAsync();
            };
        }

        private Button MakeBtn(string txt, double w, WpfColor bg) => new Button
        {
            Content = txt,
            Width = w,
            Height = 36,
            Background = new WpfSolidColorBrush(bg),
            Foreground = WpfBrushes.White,
            FontWeight = FontWeights.Bold,
            BorderThickness = new Thickness(0)
        };

        private async Task RunCheckAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            _btnCheck.IsEnabled = false;
            _btnDownload.IsEnabled = false;
            _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            _lblStatus.Text = "Connecting to cloud update server... (جاري الاتصال بالسيرفر للبحث عن تحديثات)";

            var res = await OnlineUpdateService.FetchManifestAsync();
            _isBusy = false;
            _btnCheck.IsEnabled = true;

            if (!res.Ok || res.Manifest == null)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 145, 115));
                _lblStatus.Text = res.Error;
                _txtNotes.Text = "Make sure you are connected to the internet and UpdateManifestUrl points to your GitHub Releases version.json.";
                return;
            }

            _latestManifest = res.Manifest;
            DisplayManifest(_latestManifest);
        }

        private void DisplayManifest(RemoteUpdateManifest m)
        {
            bool hasNewer = OnlineUpdateService.IsNewerVersion(LicenseConfig.CurrentVersion, m.Version);
            _lblVersions.Text = $"Installed: v{LicenseConfig.CurrentVersion}   →   Latest on Server: v{m.Version}  ({m.ReleaseDate})";
            _txtNotes.Text = string.IsNullOrWhiteSpace(m.Notes) ? "Performance improvements, bug fixes, and new MEP features." : m.Notes;

            if (hasNewer)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165));
                _lblStatus.Text = $"New Update Available: v{m.Version}! Click 'Download & Update' to upgrade automatically (يوجد إصدار جديد متاح).";
                _btnDownload.IsEnabled = !string.IsNullOrWhiteSpace(m.InstallerUrl);
            }
            else
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 210, 255));
                _lblStatus.Text = $"You are up to date! (v{LicenseConfig.CurrentVersion} هي أحدث نسخة متاحة حالياً).";
                _btnDownload.IsEnabled = false;
            }
        }

        private async void OnDownloadClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _latestManifest == null || string.IsNullOrWhiteSpace(_latestManifest.InstallerUrl))
                return;

            _isBusy = true;
            _btnCheck.IsEnabled = false;
            _btnDownload.IsEnabled = false;
            _progressBar.Visibility = System.Windows.Visibility.Visible;
            _lblProgress.Visibility = System.Windows.Visibility.Visible;
            _progressBar.Value = 0;
            _lblProgress.Text = "Starting download...";

            try
            {
                string exePath = await OnlineUpdateService.DownloadInstallerAsync(
                    _latestManifest.InstallerUrl,
                    _latestManifest.Version,
                    (pct, msg) =>
                    {
                        Dispatcher.Invoke(() =>
                        {
                            _progressBar.Value = pct;
                            _lblProgress.Text = msg;
                        });
                    });

                _progressBar.Value = 100;
                _lblProgress.Text = "Download complete! Launching updater... (اكتمل التحميل — جاري تشغيل التحديث)";

                MessageBox.Show(
                    $"Update v{_latestManifest.Version} downloaded successfully!\n\n" +
                    "The installer will now open to upgrade the plugin automatically.\n" +
                    "Please save your drawing and allow AutoCAD to close during installation so the new version loads cleanly.\n\n" +
                    "(تم تحميل التحديث بنجاح — يرجى حفظ اللوحة والموافقة على إغلاق أوتوكاد لإتمام الترقية التلقائية).",
                    "Ready to Install Update",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                OnlineUpdateService.LaunchInstallerAndCloseHint(exePath);
                Close();
            }
            catch (System.Exception ex)
            {
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 130, 110));
                _lblStatus.Text = $"Download failed: {ex.Message}";
                _btnCheck.IsEnabled = true;
                _btnDownload.IsEnabled = true;
            }
            finally
            {
                _isBusy = false;
            }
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
