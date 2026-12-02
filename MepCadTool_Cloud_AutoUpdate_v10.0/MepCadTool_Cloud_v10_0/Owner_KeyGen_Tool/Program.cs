using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MepLicenseKeyGen
{
    public static class OwnerPrivateKey
    {
        // =========================================================================
        // سرّي وخاص بالمهندس أحمد رضا فقط — لا تشارك هذا المجلد أو ملف الـ EXE مع العملاء!
        // =========================================================================
        public const string Modulus  = "0Cm/8SAxfZOxh3e3eS9DZd2vOfH0xO1ew5EcN345AGN96GWEWr9T+6MkGoUE6pO+YP0MOLWPQARAYzrFtjk8mhXvtXtbTHD9i3MDrCYo/FrfFEEHrYi4QmrNh4AZb6te6JSnap26V6gSK4twuVWmQc1gibeVnlHf9U0nTd04/vJyEukzwmLuMEWvy73hkrhGQnlL+8seMc/kvVrnwnLJomyNSg2cqcxxkOaewm/Ac2f6n8bUopgW4gIIpe3AZis/WvECpxRCeaVvcVy6LNzU91XbadGmZomWzIGK+r7JKghx0tU7jjguLN1ZJTBXnvWBK4Ofs8eYML6yoTw3hGYC9Q==";
        public const string Exponent = "AQAB";
        public const string D        = "Ryhub7vkjxvkzP00n91zOag9VR6L4KGQCmRZc/LXA3X/PWkuhGLxD40mM1aTZqjYpIj8G4qdDHInnIQjv/Xy7G1hQvWHMStS0M+hSsDEs/dQWLkeKckZy8J8vbwhddXsHK9sR3rhj0Np6q7A+un3ankNbiZuo+8zEsSsEeb0q9mQg1eHiJ4AoNzqUJk/MYGUfGGhLpN20n51ubrR1U9FXSKQvvabKvjWyseU93M542rzg6kJiU1PKlxrFsYIxl21ScC9afgiYVE55jHqZZVUqx5avP8qzvpO6F6GnwjmfeOCz+SxWakVsaRUcg8TfXVLs1Uf4w53bw5yOQSxETUJJQ==";
        public const string P        = "/KL0AA7ooMEnC1rCvQ3dZaTZgI5C0byEesNZP1h228vGcLk1uEWTKYS47S5B+FxxAHVoFApnFWXUr4raRNkUwP9FepTuxKrO+/Op+jc9jAmXO5zwCzfsvX5MIFB5gaOIgxwmiiq3GXYFD0w8BgnXtkZ9S+fbqCS3G4f7Ar3GkxM=";
        public const string Q        = "0u84ZPYdNwnhnrL3PKrIr4aNOw5oBi6vBV7plgmv7nlHgitDq6ZOZrvI9K2UNbDGSZCls1jAESfCSHFlAh9wnHaLzuM4g3KgQA2W89gNWOYH9vBdAk85YLVMaHEeNzubXFzk9QhhSW4oPhK8JgQ5VHUlAaU/nL/S9ywB6SoPStc=";
        public const string DP       = "nX2cLFke7e/bPjnTQnXdOdsdeAW3Y/Zog/s5rMKiPfz3dRgQhBJjXjON8NWwbHp8O3P1cODXSECV6OTfkqHdTT8VeghUHKf6pphMs14ycRUdgR0hi2zOmYadQFvKk2V12X34DJP6VtX664FzvbPvFIM24tXkWhqhR3lqolfZ7Z8=";
        public const string DQ       = "ZofBcdHwAYDcGrgDVYnuYuOUYtBt4BNxH7sy76tlyRVKnQtKqXT9RxKga86z7CUxPTECWlsZgT1CQtRbtNxzcJpu+vGX1s0w9/GjHoQ2eK/Xz0Cm9ShtS4TUzy+s8EwZCJxe7nxUTc0t4n5Y1mHXPCZ1Boe8lATqFxtdEmlPZaE=";
        public const string InverseQ = "46k/BPvSn5vqrvf4Rb+AqNWkaPMsRNScvRJtlDJ5Gg3gcTvhU8TgerE8dmPCXA2/+9cRP2505ORtryXNVvWVvSiRLkcT5D0RtyJVOoyUtiPhkoCyP2UHUG4nuQBOhjY/zWFCJLMrTVa7Y+XM4j8IOZYe2/bqyFjq/WXUqNs+eHs=";
    }

    public class KeyGenWindow : Window
    {
        private readonly TextBox _txtPasteRequest;
        private readonly TextBox _txtMachineId;
        private readonly ComboBox _cmbKeyType;
        private readonly ComboBox _cmbDays;
        private readonly TextBox _txtCustomDays;
        private readonly TextBox _txtNoteEmail;
        private readonly TextBox _txtUserPhone;
        private readonly TextBox _txtOutputKey;
        private readonly TextBlock _lblStatus;

        private string _lastReplyMessage = "";

        public KeyGenWindow()
        {
            Title = "MEP CAD Tool — Owner KeyGen v8.2 (TRIAL 7-Day / PRO Subscription)";
            Width = 680;
            Height = 720;
            MinWidth = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(22, 26, 32));
            Foreground = Brushes.White;

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var root = new StackPanel { Margin = new Thickness(18) };

            root.Children.Add(new TextBlock
            {
                Text = "MEP CAD Tool — KEY SN Generator (TRIAL & PRO)",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 210, 100))
            });
            root.Children.Add(new TextBlock
            {
                Text = "PRIVATE OWNER TOOL — Only Machine ID is required (No Email needed). TRIAL = 1-Time 7 Days/PC | PRO = Paid Subscription (Unlocks Expired Trials & Renewable).",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(185, 210, 235)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 12)
            });

            // 1. Auto-Extract Box
            root.Children.Add(new TextBlock
            {
                Text = "1. Paste User Request (Email or WhatsApp text) to Auto-Extract Machine ID:",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(135, 205, 255)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            var pasteDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var btnParse = MakeBtn("Auto-Extract\n(استخراج)", 115, 58, Color.FromRgb(45, 118, 196));
            btnParse.Margin = new Thickness(8, 0, 0, 0);
            btnParse.Click += OnParseRequestClick;
            DockPanel.SetDock(btnParse, Dock.Right);

            _txtPasteRequest = new TextBox
            {
                Height = 58,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(6),
                Background = new SolidColorBrush(Color.FromRgb(34, 40, 50)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(75, 88, 108))
            };
            pasteDock.Children.Add(btnParse);
            pasteDock.Children.Add(_txtPasteRequest);
            root.Children.Add(pasteDock);

            // 2. Main Fields (ONLY Machine ID is mandatory!)
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(225) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _txtMachineId = MakeBox("");
            _txtMachineId.Foreground = new SolidColorBrush(Color.FromRgb(255, 215, 110));
            _txtMachineId.FontWeight = FontWeights.Bold;
            AddRow(grid, 0, "PC Machine ID (إلزامي — بصمة الجهاز):", _txtMachineId);

            _cmbKeyType = new ComboBox { Height = 28 };
            _cmbKeyType.Items.Add("TRIAL — Free 7-Day Trial (تجربة مجانية أسبوع — مرة واحدة فقط للجهاز)");
            _cmbKeyType.Items.Add("PRO — Paid Subscription (اشتراك مدفوع — يفتح الجهاز بعد انتهاء التجربة وقابل للتجديد)");
            _cmbKeyType.SelectedIndex = 0;
            _cmbKeyType.SelectionChanged += OnKeyTypeChanged;
            AddRow(grid, 1, "License Type (نوع المفتاح):", _cmbKeyType);

            var durPanel = new DockPanel();
            _txtCustomDays = MakeBox("7");
            _txtCustomDays.Width = 75;
            _txtCustomDays.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(_txtCustomDays, Dock.Right);

            _cmbDays = new ComboBox { Height = 28 };
            _cmbDays.SelectionChanged += OnDaysPresetChanged;
            durPanel.Children.Add(_txtCustomDays);
            durPanel.Children.Add(_cmbDays);
            AddRow(grid, 2, "Validity Days (مدة الصلاحية بالأيام):", durPanel);

            _txtNoteEmail = MakeBox("");
            AddRow(grid, 3, "Requester Email (اختياري للسجل فقط):", _txtNoteEmail);

            _txtUserPhone = MakeBox("");
            AddRow(grid, 4, "WhatsApp Number (اختياري للرد السريع):", _txtUserPhone);

            root.Children.Add(grid);

            var btnGen = MakeBtn("Generate Machine-Locked KEY SN (توليد المفتاح)", 620, 42, Color.FromRgb(35, 160, 95));
            btnGen.FontSize = 14;
            btnGen.HorizontalAlignment = HorizontalAlignment.Stretch;
            btnGen.Width = double.NaN;
            btnGen.Click += OnGenerateClick;
            root.Children.Add(btnGen);

            root.Children.Add(new TextBlock
            {
                Text = "Generated KEY SN (ارسل هذا الكود للعميل — يعمل على هذا الجهاز فقط):",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(120, 240, 165)),
                Margin = new Thickness(0, 12, 0, 4)
            });

            _txtOutputKey = new TextBox
            {
                Height = 115,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Background = new SolidColorBrush(Color.FromRgb(30, 36, 46)),
                Foreground = new SolidColorBrush(Color.FromRgb(140, 245, 180)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(65, 140, 100))
            };
            root.Children.Add(_txtOutputKey);

            _lblStatus = new TextBlock
            {
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(255, 215, 110)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 10)
            };
            root.Children.Add(_lblStatus);

            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCopyKey = MakeBtn("Copy KEY SN", 130, 34, Color.FromRgb(45, 122, 205));
            btnCopyKey.Click += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(_txtOutputKey.Text))
                {
                    Clipboard.SetText(_txtOutputKey.Text);
                    _lblStatus.Text = "KEY SN copied! (تم نسخ المفتاح).";
                }
            };

            var btnCopyReply = MakeBtn("Copy Reply Message", 170, 34, Color.FromRgb(65, 95, 130));
            btnCopyReply.Margin = new Thickness(8, 0, 0, 0);
            btnCopyReply.Click += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(_lastReplyMessage))
                {
                    Clipboard.SetText(_lastReplyMessage);
                    _lblStatus.Text = "Full reply message copied! (تم نسخ رسالة الرد كاملة).";
                }
            };

            var btnWaReply = MakeBtn("Send via WhatsApp", 150, 34, Color.FromRgb(32, 150, 82));
            btnWaReply.Margin = new Thickness(8, 0, 0, 0);
            btnWaReply.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(_lastReplyMessage)) return;
                string digits = Regex.Replace(_txtUserPhone.Text ?? "", @"[^0-9]", "");
                string url = string.IsNullOrEmpty(digits)
                    ? $"https://wa.me/?text={Uri.EscapeDataString(_lastReplyMessage)}"
                    : $"https://wa.me/{digits}?text={Uri.EscapeDataString(_lastReplyMessage)}";
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            };

            actionRow.Children.Add(btnCopyKey);
            actionRow.Children.Add(btnCopyReply);
            actionRow.Children.Add(btnWaReply);
            root.Children.Add(actionRow);

            scroll.Content = root;
            Content = scroll;

            PopulateDurationPresets();
        }

        private void OnKeyTypeChanged(object sender, SelectionChangedEventArgs e)
        {
            PopulateDurationPresets();
        }

        private void PopulateDurationPresets()
        {
            bool isPro = _cmbKeyType.SelectedIndex == 1;
            _cmbDays.Items.Clear();
            if (!isPro)
            {
                _cmbDays.Items.Add("7 Days — 1 Week Free Trial (أسبوع واحد)");
                _cmbDays.Items.Add("3 Days — Short Demo (3 أيام)");
                _cmbDays.SelectedIndex = 0;
                _txtCustomDays.Text = "7";
            }
            else
            {
                _cmbDays.Items.Add("30 Days — 1 Month PRO (شهر)");
                _cmbDays.Items.Add("90 Days — 3 Months PRO (3 شهور)");
                _cmbDays.Items.Add("180 Days — 6 Months PRO (6 شهور)");
                _cmbDays.Items.Add("365 Days — 1 Year PRO (سنة)");
                _cmbDays.Items.Add("3650 Days — Lifetime PRO (دائم)");
                _cmbDays.SelectedIndex = 0;
                _txtCustomDays.Text = "30";
            }
        }

        private void OnDaysPresetChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_cmbDays.SelectedIndex < 0) return;
            bool isPro = _cmbKeyType.SelectedIndex == 1;
            int[] map = isPro ? new[] { 30, 90, 180, 365, 3650 } : new[] { 7, 3 };
            if (_cmbDays.SelectedIndex < map.Length)
                _txtCustomDays.Text = map[_cmbDays.SelectedIndex].ToString(CultureInfo.InvariantCulture);
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(35) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Brushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 27, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new SolidColorBrush(Color.FromRgb(38, 44, 54)), Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(82, 95, 115))
        };

        private Button MakeBtn(string txt, double w, double h, Color bg) => new Button
        {
            Content = txt, Width = w, Height = h, Background = new SolidColorBrush(bg),
            Foreground = Brushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
        };

        private void OnParseRequestClick(object sender, RoutedEventArgs e)
        {
            string raw = _txtPasteRequest.Text ?? "";
            var mMid = Regex.Match(raw, @"MEP-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}-[A-F0-9]{4}", RegexOptions.IgnoreCase);
            if (mMid.Success) _txtMachineId.Text = mMid.Value.ToUpperInvariant();

            var mEmail = Regex.Match(raw, @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}");
            if (mEmail.Success) _txtNoteEmail.Text = mEmail.Value.ToLowerInvariant();

            if (raw.IndexOf("PRO", StringComparison.OrdinalIgnoreCase) >= 0 || raw.Contains("اشتراك مدفوع"))
                _cmbKeyType.SelectedIndex = 1;
            else
                _cmbKeyType.SelectedIndex = 0;

            _lblStatus.Text = "Extracted Machine ID & Request Type! Click Generate KEY SN.";
        }

        private void OnGenerateClick(object sender, RoutedEventArgs e)
        {
            string mid = (_txtMachineId.Text ?? "").Trim().ToUpperInvariant().Replace("|", "");
            if (!mid.StartsWith("MEP-") || mid.Length < 12)
            {
                _lblStatus.Text = "Please enter a valid PC Machine ID (starts with MEP-).";
                return;
            }

            bool isPro = _cmbKeyType.SelectedIndex == 1;
            string tierCode = isPro ? "PRO" : "TRIAL";

            if (!int.TryParse(_txtCustomDays.Text?.Trim(), out int days) || days < 1)
                days = isPro ? 30 : 7;

            DateTime issuedUtc = DateTime.UtcNow.Date;
            DateTime expiryUtc = issuedUtc.AddDays(days);
            string keyId = $"{tierCode}-{issuedUtc:yyyyMMdd}-{Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant()}";

            // صيغة V2 بدون إيميل: V2|TRIAL or PRO|MACHINE_ID|ISSUE|EXPIRY|DAYS|KEY_ID
            string payload = $"V2|{tierCode}|{mid}|{issuedUtc:yyyyMMdd}|{expiryUtc:yyyyMMdd}|{days}|{keyId}";
            byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);

            var privParams = new RSAParameters
            {
                Modulus = Convert.FromBase64String(OwnerPrivateKey.Modulus),
                Exponent = Convert.FromBase64String(OwnerPrivateKey.Exponent),
                D = Convert.FromBase64String(OwnerPrivateKey.D),
                P = Convert.FromBase64String(OwnerPrivateKey.P),
                Q = Convert.FromBase64String(OwnerPrivateKey.Q),
                DP = Convert.FromBase64String(OwnerPrivateKey.DP),
                DQ = Convert.FromBase64String(OwnerPrivateKey.DQ),
                InverseQ = Convert.FromBase64String(OwnerPrivateKey.InverseQ)
            };

            byte[] sigBytes;
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.ImportParameters(privParams);
                sigBytes = rsa.SignData(payloadBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            string keySn = $"MEPSN2-{ToBase64Url(payloadBytes)}.{ToBase64Url(sigBytes)}";
            _txtOutputKey.Text = keySn;

            string arKind = isPro ? $"اشتراك مدفوع (PRO) لمدة {days} يوم" : $"تجربة مجانية لمدة {days} يوم (مرة واحدة للجهاز)";
            _lastReplyMessage =
                $"مرحباً،\r\n" +
                $"تم إصدار مفتاح التفعيل الخاص ببرنامج MEP CAD Tool ({arKind}) لجهازك فقط ({mid}) وحتى تاريخ {expiryUtc:yyyy-MM-dd}:\r\n\r\n" +
                $"{keySn}\r\n\r\n" +
                $"الصق المفتاح في خانة (1. Activate KEY SN) داخل أوتوكاد واضغط Activate.\r\n" +
                $"— Eng. Ahmed Reda (+966567161956)";

            LogIssuedLicense(tierCode, keyId, mid, (_txtNoteEmail.Text ?? "").Trim(), issuedUtc, expiryUtc, days, keySn);
            _lblStatus.Text = $"{tierCode} KEY SN Generated! Locked to {mid} — Valid {days} days (until {expiryUtc:yyyy-MM-dd}) | ID: {keyId}";
        }

        private static string ToBase64Url(byte[] data) =>
            Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        private static void LogIssuedLicense(string tier, string keyId, string mid, string emailNote, DateTime issued, DateTime expiry, int days, string keySn)
        {
            try
            {
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Issued_Licenses_Log.csv");
                bool exists = File.Exists(logPath);
                using (var sw = new StreamWriter(logPath, append: true, Encoding.UTF8))
                {
                    if (!exists)
                        sw.WriteLine("Timestamp,Type,KeyID,MachineID,EmailNote,IssuedDate,ExpiryDate,Days,KeySN");
                    sw.WriteLine($"\"{DateTime.Now:yyyy-MM-dd HH:mm}\",\"{tier}\",\"{keyId}\",\"{mid}\",\"{emailNote}\",\"{issued:yyyy-MM-dd}\",\"{expiry:yyyy-MM-dd}\",{days},\"{keySn}\"");
                }
            }
            catch { }
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application();
            app.Run(new KeyGenWindow());
        }
    }
}
