using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Microsoft.Win32;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public enum LicenseTier
    {
        None = 0,
        Trial = 1, // تجربة مجانية لمدة 7 أيام — تعمل مرة واحدة فقط لكل جهاز (تفعيل تلقائي فوري)
        Pro = 2    // اشتراك مدفوع — يفتح الجهاز بعد انتهاء التجربة وقابل للتجديد
    }

    public class ParsedLicenseInfo
    {
        public string Version { get; set; }
        public LicenseTier Tier { get; set; }
        public string MachineId { get; set; }
        public string UserEmail { get; set; }
        public string UserName { get; set; }
        public string KeyId { get; set; }
        public DateTime IssuedUtc { get; set; }
        public DateTime ExpiresUtc { get; set; }
        public int ValidDays { get; set; }
        public string RawKeySn { get; set; }
    }

    public class LocalUserProfile
    {
        public string Email { get; set; } = "";
        public string ActivatedKeySn { get; set; } = "";
        public bool TrialConsumed { get; set; }
        public string TrialKeyId { get; set; } = "";
        public long LastSeenUtcTicks { get; set; }
    }

    public class LicenseStatusResult
    {
        public bool IsValid { get; set; }
        public bool IsActivated { get; set; }
        public bool IsExpired { get; set; }
        public bool IsClockTampered { get; set; }
        public bool TrialAlreadyConsumed { get; set; }
        public LicenseTier Tier { get; set; }
        public string StatusMessage { get; set; } = "";
        public TimeSpan Remaining { get; set; }
        public ParsedLicenseInfo License { get; set; }
        public LocalUserProfile Profile { get; set; }
    }

    public class AutoCadKeyRequestOutcome
    {
        public bool Sent { get; set; }
        public bool AutoActivated { get; set; }
        public bool TrialAlreadyUsedOnServer { get; set; }
        public string AutoKeySn { get; set; } = "";
        public string ExpiryDate { get; set; } = "";
        public string Message { get; set; } = "";
    }

    /// <summary>
    /// استخراج بصمة الجهاز الفريدة لأوتوكاد (MEP-XXXX-XXXX-XXXX-XXXX) — متطابقة 100% مع الإصدارات السابقة
    /// </summary>
    public static class HardwareIdProvider
    {
        private static string _cachedMachineId;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GetVolumeInformation(
            string rootPathName, StringBuilder volumeNameBuffer, int volumeNameSize,
            out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
            StringBuilder fileSystemNameBuffer, int nFileSystemNameSize);

        public static string GetMachineId()
        {
            if (!string.IsNullOrEmpty(_cachedMachineId)) return _cachedMachineId;
            try
            {
                var sb = new StringBuilder();
                sb.Append("MG:").Append(ReadReg64(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Cryptography", "MachineGuid")).Append("|");
                sb.Append("CPU:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")).Append("|");
                sb.Append("MB:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct")).Append("|");
                sb.Append("SYS:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName")).Append("|");
                sb.Append("VOL:").Append(GetSystemVolumeSerial());

                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                    string hex = BitConverter.ToString(hash).Replace("-", "").Substring(0, 16);
                    _cachedMachineId = $"MEP-{hex.Substring(0, 4)}-{hex.Substring(4, 4)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}";
                }
            }
            catch
            {
                _cachedMachineId = "MEP-0000-0000-0000-0000";
            }
            return _cachedMachineId;
        }

        private static string ReadReg64(RegistryHive hive, string subKey, string valueName)
        {
            try
            {
                using (var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (var k = baseKey.OpenSubKey(subKey))
                {
                    return k?.GetValue(valueName)?.ToString()?.Trim() ?? "";
                }
            }
            catch { return ""; }
        }

        private static string GetSystemVolumeSerial()
        {
            try
            {
                string root = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrEmpty(root)) root = @"C:\";
                var volName = new StringBuilder(261);
                var fsName = new StringBuilder(261);
                if (GetVolumeInformation(root, volName, volName.Capacity, out uint serial, out _, out _, fsName, fsName.Capacity))
                    return serial.ToString("X8");
            }
            catch { }
            return "00000000";
        }
    }

    public static class LicenseCryptoStore
    {
        private const string RegSubKey = @"Software\MepCadTool\State";
        private static readonly string StoreFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MepCadTool");
        private static readonly string StoreFile = Path.Combine(StoreFolder, "mep_auth_v8.dat");
        private static readonly string BackupMarkerFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".mep_cad_sys_idx");

        public static bool VerifyKeySn(
            string keySn,
            string expectedMachineId,
            out ParsedLicenseInfo parsed,
            out string errorMessage)
        {
            parsed = null;
            errorMessage = "";

            if (string.IsNullOrWhiteSpace(keySn))
            {
                errorMessage = "يرجى لصق كود التفعيل (Please paste your Activation KEY SN).";
                return false;
            }

            string clean = keySn.Trim().Replace("\r", "").Replace("\n", "").Replace(" ", "");
            bool isV2 = clean.StartsWith("MEPSN2-", StringComparison.OrdinalIgnoreCase);
            bool isV1 = clean.StartsWith("MEPSN1-", StringComparison.OrdinalIgnoreCase);

            if (!isV2 && !isV1)
            {
                errorMessage = "صيغة المفتاح غير صحيحة — يجب أن يبدأ بـ 'MEPSN2-' أو 'MEPSN1-'.";
                return false;
            }

            string body = clean.Substring(7);
            string[] parts = body.Split('.');
            if (parts.Length != 2)
            {
                errorMessage = "المفتاح غير مكتمل (Corrupted KEY SN).";
                return false;
            }

            byte[] payloadBytes;
            byte[] sigBytes;
            try
            {
                payloadBytes = FromBase64Url(parts[0]);
                sigBytes = FromBase64Url(parts[1]);
            }
            catch
            {
                errorMessage = "خطأ في ترميز المفتاح (Invalid Base64Url).";
                return false;
            }

            // 1. التحقق من التوقيع الرقمي RSA-2048 بالمفتاح العام فقط
            try
            {
                var pubParams = new RSAParameters
                {
                    Modulus = Convert.FromBase64String(LicenseConfig.PublicKeyModulusB64),
                    Exponent = Convert.FromBase64String(LicenseConfig.PublicKeyExponentB64)
                };

                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.ImportParameters(pubParams);
                    bool validSig = rsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    if (!validSig)
                    {
                        errorMessage = "توقيع المفتاح غير صحيح أو مزوّر (Invalid RSA Signature).";
                        return false;
                    }
                }
            }
            catch (System.Exception ex)
            {
                errorMessage = $"Verification error: {ex.Message}";
                return false;
            }

            // 2. قراءة بيانات المفتاح (يدعم V2 و V1)
            string payloadStr = Encoding.UTF8.GetString(payloadBytes);
            string[] fields = payloadStr.Split('|');
            string currentMid = (expectedMachineId ?? HardwareIdProvider.GetMachineId()).Trim().ToUpperInvariant();

            if (fields.Length >= 7 && fields[0] == "V2")
            {
                // V2|TRIAL or PRO|MACHINE_ID|ISSUE_YYYYMMDD|EXPIRY_YYYYMMDD|DAYS|KEY_ID
                string tierStr = fields[1].Trim().ToUpperInvariant();
                LicenseTier tier = tierStr == "PRO" ? LicenseTier.Pro : LicenseTier.Trial;
                string keyMid = fields[2].Trim().ToUpperInvariant();

                if (!DateTime.TryParseExact(fields[3], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime issuedUtc) ||
                    !DateTime.TryParseExact(fields[4], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime expDateUtc))
                {
                    errorMessage = "تاريخ المفتاح غير صالح.";
                    return false;
                }

                DateTime expiresUtc = expDateUtc.Date.AddDays(1).AddSeconds(-1);
                int days = int.TryParse(fields[5], out int d) ? d : 7;
                string keyId = fields[6].Trim();

                if (!string.Equals(keyMid, currentMid, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"هذا المفتاح مخصص لجهاز آخر فقط!\nKey PC: {keyMid}\nYour PC: {currentMid}";
                    return false;
                }

                parsed = new ParsedLicenseInfo
                {
                    Version = "V2",
                    Tier = tier,
                    MachineId = keyMid,
                    UserEmail = "",
                    UserName = "",
                    KeyId = keyId,
                    IssuedUtc = issuedUtc,
                    ExpiresUtc = expiresUtc,
                    ValidDays = days,
                    RawKeySn = clean
                };
            }
            else if (fields.Length >= 7 && fields[0] == "V1")
            {
                // V1|MACHINE_ID|EMAIL|NAME|ISSUE_YYYYMMDD|EXPIRY_YYYYMMDD|DAYS
                string keyMid = fields[1].Trim().ToUpperInvariant();
                string keyEmail = fields[2].Trim().ToLowerInvariant();
                string keyName = fields[3].Trim();

                if (!DateTime.TryParseExact(fields[4], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime issuedUtc) ||
                    !DateTime.TryParseExact(fields[5], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime expDateUtc))
                {
                    errorMessage = "تاريخ المفتاح غير صالح.";
                    return false;
                }

                DateTime expiresUtc = expDateUtc.Date.AddDays(1).AddSeconds(-1);
                int days = int.TryParse(fields[6], out int d) ? d : 7;

                if (!string.Equals(keyMid, currentMid, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"هذا المفتاح مخصص لجهاز آخر فقط!\nKey PC: {keyMid}\nYour PC: {currentMid}";
                    return false;
                }

                parsed = new ParsedLicenseInfo
                {
                    Version = "V1",
                    Tier = days <= 10 ? LicenseTier.Trial : LicenseTier.Pro,
                    MachineId = keyMid,
                    UserEmail = keyEmail,
                    UserName = keyName,
                    KeyId = $"V1-{fields[4]}-{fields[5]}",
                    IssuedUtc = issuedUtc,
                    ExpiresUtc = expiresUtc,
                    ValidDays = days,
                    RawKeySn = clean
                };
            }
            else
            {
                errorMessage = "إصدار المفتاح غير مدعوم.";
                return false;
            }

            if (DateTime.UtcNow > parsed.ExpiresUtc)
            {
                errorMessage = parsed.Tier == LicenseTier.Trial
                    ? $"انتهت فترة التجربة المجانية بتاريخ {parsed.ExpiresUtc:yyyy-MM-dd}. اطلب كود PRO للاستمرار."
                    : $"انتهى الاشتراك بتاريخ {parsed.ExpiresUtc:yyyy-MM-dd}. يرجى التجديد.";
                return false;
            }

            return true;
        }

        public static bool ApplyAndSaveVerifiedKey(
            string keySn, string email, out ParsedLicenseInfo parsed, out string errorMessage)
        {
            string mid = HardwareIdProvider.GetMachineId();
            if (!VerifyKeySn(keySn, mid, out parsed, out errorMessage))
                return false;

            var prof = LoadProfile();
            ReadTrialConsumptionState(prof, out bool trialUsed, out string consumedKid);
            if (parsed.Tier == LicenseTier.Trial && trialUsed &&
                !string.IsNullOrEmpty(consumedKid) &&
                !string.Equals(consumedKid, parsed.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "تم استهلاك التجربة المجانية (7 أيام) مسبقاً على هذا الجهاز — يرجى إدخال كود PRO.";
                return false;
            }

            string cleanEmail = OwnerNotificationService.SanitizeEmail(email);
            if (!string.IsNullOrEmpty(cleanEmail))
                prof.Email = cleanEmail;

            prof.ActivatedKeySn = parsed.RawKeySn;
            prof.LastSeenUtcTicks = DateTime.UtcNow.Ticks;
            if (parsed.Tier == LicenseTier.Trial)
            {
                prof.TrialConsumed = true;
                prof.TrialKeyId = parsed.KeyId;
                MarkTrialConsumedPermanently(parsed.KeyId);
            }
            SaveProfile(prof);
            return true;
        }

        public static void ReadTrialConsumptionState(LocalUserProfile profile, out bool trialConsumed, out string consumedTrialKeyId)
        {
            trialConsumed = profile != null && profile.TrialConsumed;
            consumedTrialKeyId = profile?.TrialKeyId ?? "";

            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    if (key != null)
                    {
                        if (key.GetValue("TC") is int v && v == 1) trialConsumed = true;
                        string tk = key.GetValue("TK") as string;
                        if (!string.IsNullOrEmpty(tk)) consumedTrialKeyId = tk;
                    }
                }
            }
            catch { }

            try
            {
                if (File.Exists(BackupMarkerFile))
                {
                    string plain = Encoding.UTF8.GetString(DecryptForThisMachine(File.ReadAllBytes(BackupMarkerFile)));
                    if (plain.StartsWith("MEP_TRIAL_USED|", StringComparison.Ordinal))
                    {
                        trialConsumed = true;
                        string[] sp = plain.Split('|');
                        if (sp.Length >= 2 && !string.IsNullOrEmpty(sp[1])) consumedTrialKeyId = sp[1];
                    }
                }
            }
            catch { }
        }

        public static void MarkTrialConsumedPermanently(string trialKeyId)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegSubKey))
                {
                    key?.SetValue("TC", 1, RegistryValueKind.DWord);
                    key?.SetValue("TK", trialKeyId ?? "", RegistryValueKind.String);
                }
            }
            catch { }

            try
            {
                byte[] enc = EncryptForThisMachine(Encoding.UTF8.GetBytes($"MEP_TRIAL_USED|{trialKeyId ?? ""}|{DateTime.UtcNow:yyyyMMdd}"));
                File.WriteAllBytes(BackupMarkerFile, enc);
                File.SetAttributes(BackupMarkerFile, FileAttributes.Hidden);
            }
            catch { }
        }

        public static void SaveProfile(LocalUserProfile profile)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"EMAIL={Escape(profile.Email)}");
            sb.AppendLine($"KEY={Escape(profile.ActivatedKeySn)}");
            sb.AppendLine($"TRIAL_USED={(profile.TrialConsumed ? "1" : "0")}");
            sb.AppendLine($"TRIAL_KID={Escape(profile.TrialKeyId)}");
            sb.AppendLine($"LAST_TICKS={profile.LastSeenUtcTicks}");

            Directory.CreateDirectory(StoreFolder);
            File.WriteAllBytes(StoreFile, EncryptForThisMachine(Encoding.UTF8.GetBytes(sb.ToString())));
            SaveLastSeenToRegistry(profile.LastSeenUtcTicks);
        }

        public static LocalUserProfile LoadProfile()
        {
            var p = new LocalUserProfile();
            try
            {
                if (!File.Exists(StoreFile)) return p;
                string txt = Encoding.UTF8.GetString(DecryptForThisMachine(File.ReadAllBytes(StoreFile)));
                foreach (string line in txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = line.Substring(0, idx).Trim();
                    string v = Unescape(line.Substring(idx + 1));
                    if (k == "EMAIL") p.Email = v;
                    else if (k == "KEY") p.ActivatedKeySn = v;
                    else if (k == "TRIAL_USED") p.TrialConsumed = (v == "1");
                    else if (k == "TRIAL_KID") p.TrialKeyId = v;
                    else if (k == "LAST_TICKS" && long.TryParse(v, out long t)) p.LastSeenUtcTicks = t;
                }
            }
            catch { }
            return p;
        }

        public static LicenseStatusResult EvaluateCurrentStatus(bool updateClockIfValid)
        {
            var res = new LicenseStatusResult();
            var profile = LoadProfile();
            res.Profile = profile;

            ReadTrialConsumptionState(profile, out bool trialUsed, out string consumedKeyId);
            res.TrialAlreadyConsumed = trialUsed;

            if (string.IsNullOrWhiteSpace(profile.ActivatedKeySn))
            {
                res.IsActivated = false;
                res.StatusMessage = trialUsed
                    ? "تم استهلاك التجربة المجانية (7 أيام) على هذا الجهاز — يرجى الترقية إلى PRO."
                    : "جاهز للتفعيل التلقائي الفوري لمدة 7 أيام مجاناً بدون انتظار!";
                return res;
            }

            res.IsActivated = true;
            long regTicks = ReadLastSeenFromRegistry();
            long maxSeenTicks = Math.Max(profile.LastSeenUtcTicks, regTicks);
            if (maxSeenTicks > 0 && DateTime.UtcNow.Ticks < maxSeenTicks - TimeSpan.FromHours(12).Ticks)
            {
                res.IsClockTampered = true;
                res.StatusMessage = "تم اكتشاف ترجيع ساعة النظام! يرجى تصحيح تاريخ الجهاز.";
                return res;
            }

            if (!VerifyKeySn(profile.ActivatedKeySn, HardwareIdProvider.GetMachineId(), out ParsedLicenseInfo parsed, out string err))
            {
                res.IsValid = false;
                res.IsExpired = err.Contains("انتهت") || err.Contains("انتهى");
                res.StatusMessage = err;
                return res;
            }

            if (parsed.Tier == LicenseTier.Trial && trialUsed &&
                !string.IsNullOrEmpty(consumedKeyId) &&
                !string.Equals(consumedKeyId, parsed.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                res.IsValid = false;
                res.StatusMessage = "التجربة المجانية تعمل مرة واحدة فقط لهذا الجهاز — يرجى الترقية لـ PRO.";
                return res;
            }

            res.IsValid = true;
            res.Tier = parsed.Tier;
            res.License = parsed;
            res.Remaining = parsed.ExpiresUtc - DateTime.UtcNow;
            int daysLeft = Math.Max(1, (int)Math.Ceiling(res.Remaining.TotalDays));
            res.StatusMessage = parsed.Tier == LicenseTier.Trial
                ? $"مفعّل (تجربة 7 أيام) — متبقي {daysLeft} يوم (حتى {parsed.ExpiresUtc:yyyy-MM-dd})"
                : $"مفعّل PRO — متبقي {daysLeft} يوم (حتى {parsed.ExpiresUtc:yyyy-MM-dd})";

            if (updateClockIfValid)
            {
                profile.LastSeenUtcTicks = Math.Max(maxSeenTicks, DateTime.UtcNow.Ticks);
                SaveProfile(profile);
            }
            return res;
        }

        private static void SaveLastSeenToRegistry(long ticks)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegSubKey))
                    key?.SetValue("LS", ticks.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
            }
            catch { }
        }

        private static long ReadLastSeenFromRegistry()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    if (key?.GetValue("LS") is string s && long.TryParse(s, out long t)) return t;
                }
            }
            catch { }
            return 0;
        }

        private static byte[] DeriveMachineAesKey()
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes("MEPCAD_AUTH_V8|" + HardwareIdProvider.GetMachineId()));
        }

        private static byte[] EncryptForThisMachine(byte[] plain)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = DeriveMachineAesKey();
                aes.GenerateIV();
                using (var ms = new MemoryStream())
                {
                    ms.Write(aes.IV, 0, aes.IV.Length);
                    using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(plain, 0, plain.Length);
                        cs.FlushFinalBlock();
                    }
                    return ms.ToArray();
                }
            }
        }

        private static byte[] DecryptForThisMachine(byte[] cipher)
        {
            using (var aes = Aes.Create())
            {
                aes.Key = DeriveMachineAesKey();
                byte[] iv = new byte[16];
                Array.Copy(cipher, 0, iv, 0, 16);
                aes.IV = iv;
                using (var ms = new MemoryStream())
                {
                    using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Write))
                    {
                        cs.Write(cipher, 16, cipher.Length - 16);
                        cs.FlushFinalBlock();
                    }
                    return ms.ToArray();
                }
            }
        }

        private static byte[] FromBase64Url(string s)
        {
            string b64 = s.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }
            return Convert.FromBase64String(b64);
        }

        private static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n");
        private static string Unescape(string s) => (s ?? "").Replace("\\n", "\n").Replace("\\\\", "\\");
    }

    public static class OwnerNotificationService
    {
        public static string SanitizeEmail(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (char.IsWhiteSpace(ch) || ch == '\u200E' || ch == '\u200F' || ch == '\uFEFF' ||
                    (ch >= '\u202A' && ch <= '\u202E') || (ch >= '\u2066' && ch <= '\u2069'))
                    continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim().ToLowerInvariant();
        }

        public static bool IsValidEmailBasic(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            int at = email.IndexOf('@');
            if (at <= 0 || at != email.LastIndexOf('@')) return false;
            int dot = email.IndexOf('.', at + 1);
            return dot > at + 1 && dot < email.Length - 1;
        }

        public static async Task<(bool Sent, string Message)> SendKeyRequestAsync(
            string requesterEmail, string machineId, bool isProUpgrade)
        {
            var r = await RequestAutoTrialOrProAsync(requesterEmail, machineId, isProUpgrade).ConfigureAwait(false);
            return (r.Sent, r.Message);
        }

        /// <summary>
        /// تفعيل تلقائي فوري لمدة 7 أيام بدون تدخل المالك للأجهزة الجديدة، أو إرسال طلب PRO للمالك
        /// </summary>
        public static async Task<AutoCadKeyRequestOutcome> RequestAutoTrialOrProAsync(
            string requesterEmail, string machineId, bool isProUpgrade)
        {
            string cleanEmail = SanitizeEmail(requesterEmail);
            if (isProUpgrade && !IsValidEmailBasic(cleanEmail))
            {
                return new AutoCadKeyRequestOutcome
                {
                    Sent = false,
                    Message = "⚠️ لطلب اشتراك PRO أدخل بريدك الإلكتروني الصحيح أولاً (مثال: name@gmail.com)."
                };
            }

            if (!isProUpgrade && !IsValidEmailBasic(cleanEmail))
                cleanEmail = "";

            string webhook = (LicenseConfig.NotificationWebhookUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(webhook))
            {
                return new AutoCadKeyRequestOutcome
                {
                    Sent = false,
                    Message = "⚠️ رابط التفعيل (NOTIFICATION_WEBHOOK_URL) غير مضاف في GitHub Secrets — أضفه وأعد البناء أو استخدم WhatsApp أدناه."
                };
            }

            if (webhook.EndsWith("/dev", StringComparison.OrdinalIgnoreCase))
            {
                return new AutoCadKeyRequestOutcome
                {
                    Sent = false,
                    Message = "⚠️ رابط Apps Script ينتهي بـ /dev — يجب استخدام رابط /exec من Deploy Web App."
                };
            }

            string reqType = isProUpgrade
                ? "PRO SUBSCRIPTION UPGRADE (اشتراك مدفوع)"
                : "AUTO 7-DAY TRIAL (تفعيل تجربة 7 أيام تلقائياً)";

            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string json =
                    "{" +
                    $"\"email\":\"{JsonEsc(cleanEmail)}\"," +
                    $"\"machineId\":\"{JsonEsc(machineId)}\"," +
                    $"\"requestType\":\"{JsonEsc(reqType)}\"," +
                    $"\"isProUpgrade\":{(isProUpgrade ? "true" : "false")}," +
                    $"\"pcName\":\"{JsonEsc(Environment.MachineName)}\"," +
                    $"\"product\":\"MEP CAD Tool for AutoCAD\"," +
                    $"\"requestDateUtc\":\"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC\"," +
                    $"\"ownerEmail\":\"{JsonEsc(LicenseConfig.OwnerEmail)}\"" +
                    "}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"MepCadTool/{LicenseConfig.CurrentVersion}");
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    {
                        HttpResponseMessage resp = await client.PostAsync(webhook, content).ConfigureAwait(false);
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if (resp.IsSuccessStatusCode && body != null && JsonHasBoolTrue(body, "ok"))
                        {
                            if (JsonHasBoolTrue(body, "autoActivated"))
                            {
                                string autoKey = ExtractJsonString(body, "keySn");
                                string expStr = ExtractJsonString(body, "expiryDate");
                                if (!string.IsNullOrWhiteSpace(autoKey))
                                {
                                    return new AutoCadKeyRequestOutcome
                                    {
                                        Sent = true,
                                        AutoActivated = true,
                                        AutoKeySn = autoKey,
                                        ExpiryDate = expStr,
                                        Message = $"✅ تم تفعيل التجربة المجانية (7 أيام) تلقائياً بنجاح حتى {expStr}!"
                                    };
                                }
                            }

                            if (JsonHasBoolTrue(body, "trialAlreadyUsed"))
                            {
                                string errTxt = ExtractJsonString(body, "error");
                                return new AutoCadKeyRequestOutcome
                                {
                                    Sent = true,
                                    AutoActivated = false,
                                    TrialAlreadyUsedOnServer = true,
                                    Message = string.IsNullOrWhiteSpace(errTxt)
                                        ? "⚠️ تم استهلاك التجربة المجانية (7 أيام) مسبقاً على هذا الجهاز — يرجى طلب اشتراك PRO."
                                        : "⚠️ " + errTxt
                                };
                            }

                            return new AutoCadKeyRequestOutcome
                            {
                                Sent = true,
                                AutoActivated = false,
                                Message = "✅ تم إرسال طلب اشتراك PRO إلى م. أحمد رضا — سيصلك الكود على إيميلك قريباً."
                            };
                        }

                        if (body != null && (body.IndexOf("accounts.google.com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                             body.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            return new AutoCadKeyRequestOutcome
                            {
                                Sent = false,
                                Message = "⚠️ صلاحية Google Apps Script ليست مضبوطة على (Anyone) — عدّلها من Deploy ثم Manage deployments."
                            };
                        }

                        if (body != null && body.Contains("\"ok\":false"))
                        {
                            string srvErr = ExtractJsonString(body, "error");
                            return new AutoCadKeyRequestOutcome
                            {
                                Sent = false,
                                Message = $"❌ السيرفر رفض الطلب: {(string.IsNullOrWhiteSpace(srvErr) ? "Unknown error" : srvErr)}"
                            };
                        }

                        return new AutoCadKeyRequestOutcome
                        {
                            Sent = false,
                            Message = $"تعذر الاتصال بالسيرفر (HTTP {(int)resp.StatusCode}) — تأكد من الإنترنت أو استخدم WhatsApp أدناه."
                        };
                    }
                }
            }
            catch (System.Exception ex)
            {
                return new AutoCadKeyRequestOutcome
                {
                    Sent = false,
                    Message = $"خطأ اتصال ({ex.Message}) — تأكد من الإنترنت أو استخدم WhatsApp أدناه."
                };
            }
        }

        public static string BuildRequestMessageText(string requesterEmail, string machineId, bool isProUpgrade)
        {
            string kind = isProUpgrade ? "PRO SUBSCRIPTION UPGRADE (طلب اشتراك مدفوع)" : "FREE 7-DAY TRIAL (طلب كود تجربة مجانية أسبوع)";
            return
                $"=== MEP CAD TOOL — {kind} ===\r\n" +
                $"Email: {requesterEmail}\r\n" +
                $"Machine ID: {machineId}\r\n" +
                $"PC Name: {Environment.MachineName}\r\n" +
                $"Date: {DateTime.Now:yyyy-MM-dd HH:mm}\r\n" +
                "==============================================";
        }

        public static void OpenWhatsAppRequest(string requesterEmail, string machineId, bool isProUpgrade)
        {
            string msg = BuildRequestMessageText(requesterEmail, machineId, isProUpgrade);
            string url = $"https://wa.me/{LicenseConfig.OwnerWhatsAppDigits}?text={Uri.EscapeDataString(msg)}";
            OpenUrl(url);
        }

        public static void OpenMailtoRequest(string requesterEmail, string machineId, bool isProUpgrade)
        {
            string kind = isProUpgrade ? "PRO Subscription" : "Free 7-Day Trial";
            string subject = $"MEP CAD Tool {kind} Request ({machineId})";
            string body = BuildRequestMessageText(requesterEmail, machineId, isProUpgrade);
            string url = $"mailto:{LicenseConfig.OwnerEmail}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
            OpenUrl(url);
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private static bool JsonHasBoolTrue(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return false;
            return Regex.IsMatch(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*true\\b", RegexOptions.IgnoreCase);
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
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }

    public static partial class LicenseGuard
    {
        private static bool _isDialogCurrentlyOpen = false;
        private static bool _autoTrialAttemptedThisSession = false;

        public static bool IsSessionAuthorized()
        {
            return LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false).IsValid;
        }

        public static bool EnsureAuthorized(bool forceOpenDialog = false)
        {
            var status = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: true);
            if (status.IsValid && !forceOpenDialog) return true;

            // تفعيل تلقائي فوري لمدة 7 أيام للأجهزة الجديدة بدون أي تدخل من المالك!
            if (!forceOpenDialog && !status.IsActivated && !status.TrialAlreadyConsumed && !_autoTrialAttemptedThisSession)
            {
                _autoTrialAttemptedThisSession = true;
                try
                {
                    string mid = HardwareIdProvider.GetMachineId();
                    var outcome = Task.Run(() =>
                        OwnerNotificationService.RequestAutoTrialOrProAsync(status.Profile?.Email ?? "", mid, isProUpgrade: false)
                    ).GetAwaiter().GetResult();

                    if (outcome != null && outcome.AutoActivated && !string.IsNullOrWhiteSpace(outcome.AutoKeySn))
                    {
                        if (LicenseCryptoStore.ApplyAndSaveVerifiedKey(outcome.AutoKeySn, status.Profile?.Email ?? "", out ParsedLicenseInfo parsed, out _))
                        {
                            try
                            {
                                var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                                doc?.Editor?.WriteMessage($"\n[MEP CAD Tool] Free 7-day trial auto-activated until {parsed.ExpiresUtc:yyyy-MM-dd}.\n");
                            }
                            catch { }

                            MessageBox.Show(
                                $"✅ مرحباً بك في MEP CAD Tool!\n\nتم تفعيل الفترة التجريبية المجانية (7 أيام) تلقائياً على جهازك.\nصالح حتى: {parsed.ExpiresUtc:yyyy-MM-dd}",
                                "Auto Trial Activated — 7 Days Free",
                                MessageBoxButton.OK,
                                MessageBoxImage.Information);
                            return true;
                        }
                    }
                    else if (outcome != null && outcome.TrialAlreadyUsedOnServer)
                    {
                        LicenseCryptoStore.MarkTrialConsumedPermanently("SERVER_USED");
                        status = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false);
                    }
                }
                catch { }
            }

            if (_isDialogCurrentlyOpen) return status.IsValid;
            _isDialogCurrentlyOpen = true;
            try
            {
                var dlg = new MepAuthAndLicenseDialog(status);
                AcadApp.ShowModalWindow(dlg);
            }
            finally
            {
                _isDialogCurrentlyOpen = false;
            }
            return LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false).IsValid;
        }
    }

    public class MepAuthAndLicenseDialog : Window
    {
        private readonly string _machineId;
        private bool _trialConsumed;
        private readonly TextBox _txtEmail;
        private readonly TextBox _txtKeySn;
        private readonly TextBlock _lblStatus;
        private readonly Button _btnSendReq;

        public MepAuthAndLicenseDialog(LicenseStatusResult status)
        {
            _machineId = HardwareIdProvider.GetMachineId();
            _trialConsumed = status != null && status.TrialAlreadyConsumed;

            Title = "MEP CAD Tool (AutoCAD) — Activation & License";
            Width = 540;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(18) };

            root.Children.Add(new TextBlock
            {
                Text = "MEP CAD Tool — Activation (تفعيل البرنامج)",
                FontSize = 16, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            root.Children.Add(new TextBlock
            {
                Text = $"{LicenseConfig.OwnerDisplayName}  |  v{LicenseConfig.CurrentVersion}",
                FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 110)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var midCard = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 38, 48)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 95, 130)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 10)
            };
            var midDock = new DockPanel();
            var btnCopyMid = new Button
            {
                Content = "Copy ID", Width = 78, Height = 26,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 120, 195)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0)
            };
            btnCopyMid.Click += (s, e) => { Clipboard.SetText(_machineId); btnCopyMid.Content = "Copied!"; };
            DockPanel.SetDock(btnCopyMid, Dock.Right);
            midDock.Children.Add(btnCopyMid);
            midDock.Children.Add(new TextBlock
            {
                Text = $"Machine ID:  {_machineId}",
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 13.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175)),
                VerticalAlignment = VerticalAlignment.Center
            });
            midCard.Child = midDock;
            root.Children.Add(midCard);

            root.Children.Add(new TextBlock
            {
                Text = _trialConsumed
                    ? "1. بريدك الإلكتروني لاستلام كود اشتراك PRO (Your Email):"
                    : "1. بريدك الإلكتروني (اختياري لتجربة 7 أيام التلقائية الفورية):",
                FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 4)
            });
            _txtEmail = new TextBox
            {
                Text = OwnerNotificationService.SanitizeEmail(status?.Profile?.Email ?? ""),
                FlowDirection = FlowDirection.LeftToRight,
                Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 44, 54)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 95, 115)), Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(_txtEmail);

            var reqRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            _btnSendReq = new Button
            {
                Content = _trialConsumed
                    ? "📧 طلب كود اشتراك PRO (إرسال للمالك)"
                    : "🚀 تفعيل تجربة 7 أيام مجاناً الآن (فوري وتلقائي)",
                Width = 295, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 145, 115)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            _btnSendReq.Click += OnSendRequestClick;

            var btnWa = new Button
            {
                Content = "WhatsApp", Width = 90, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(37, 155, 85)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0)
            };
            btnWa.Click += (s, e) => OwnerNotificationService.OpenWhatsAppRequest(_txtEmail.Text.Trim(), _machineId, _trialConsumed);

            var btnMail = new Button
            {
                Content = "Email", Width = 75, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(70, 82, 100)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0)
            };
            btnMail.Click += (s, e) => OwnerNotificationService.OpenMailtoRequest(_txtEmail.Text.Trim(), _machineId, _trialConsumed);

            reqRow.Children.Add(_btnSendReq);
            reqRow.Children.Add(btnWa);
            reqRow.Children.Add(btnMail);
            root.Children.Add(reqRow);

            root.Children.Add(new TextBlock { Text = "2. أو الصق كود التفعيل PRO هنا (MEPSN2-...):", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 4) });
            _txtKeySn = new TextBox
            {
                Text = status?.Profile?.ActivatedKeySn ?? "",
                FlowDirection = FlowDirection.LeftToRight,
                Height = 64, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Padding = new Thickness(8, 6, 8, 6),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.2,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 44, 54)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 95, 115)), Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_txtKeySn);

            _lblStatus = new TextBlock
            {
                Text = status?.StatusMessage ?? "",
                FontSize = 11.6, TextWrapping = TextWrapping.Wrap,
                Foreground = new WpfSolidColorBrush(status != null && status.IsValid ? WpfColor.FromRgb(120, 240, 165) : WpfColor.FromRgb(255, 200, 100)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            root.Children.Add(_lblStatus);

            var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnActivate = new Button
            {
                Content = "Activate Now (تفعيل الآن)", Width = 190, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnActivate.Click += OnActivateClick;

            var btnClose = new Button
            {
                Content = "Close", Width = 90, Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnClose.Click += (s, e) => Close();

            bottomRow.Children.Add(btnActivate);
            bottomRow.Children.Add(btnClose);
            root.Children.Add(bottomRow);

            Content = root;
        }

        private async void OnSendRequestClick(object sender, RoutedEventArgs e)
        {
            try
            {
                string email = OwnerNotificationService.SanitizeEmail(_txtEmail.Text);
                _txtEmail.Text = email;

                if (_trialConsumed && !OwnerNotificationService.IsValidEmailBasic(email))
                {
                    _lblStatus.Text = "⚠️ لطلب اشتراك PRO أدخل بريدك الإلكتروني الصحيح أولاً (مثال: name@gmail.com).";
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 165, 90));
                    return;
                }

                _btnSendReq.IsEnabled = false;
                _lblStatus.Text = _trialConsumed
                    ? "جاري إرسال طلب اشتراك PRO وبصمة جهازك (Machine ID)..."
                    : "جاري التفعيل التلقائي الفوري للتجربة المجانية (7 أيام)...";
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));

                var res = await OwnerNotificationService.RequestAutoTrialOrProAsync(email, _machineId, _trialConsumed);

                Dispatcher.Invoke(() =>
                {
                    _btnSendReq.IsEnabled = true;

                    if (res.AutoActivated && !string.IsNullOrWhiteSpace(res.AutoKeySn))
                    {
                        _txtKeySn.Text = res.AutoKeySn;
                        if (LicenseCryptoStore.ApplyAndSaveVerifiedKey(res.AutoKeySn, email, out ParsedLicenseInfo parsed, out string applyErr))
                        {
                            MessageBox.Show(
                                $"✅ تم تفعيل التجربة المجانية (7 أيام) تلقائياً بنجاح!\nصالح حتى: {parsed.ExpiresUtc:yyyy-MM-dd}",
                                "Auto Trial Activated", MessageBoxButton.OK, MessageBoxImage.Information);
                            DialogResult = true;
                            Close();
                            return;
                        }
                        _lblStatus.Text = "❌ " + applyErr;
                        _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 125, 125));
                        return;
                    }

                    if (res.TrialAlreadyUsedOnServer)
                    {
                        _trialConsumed = true;
                        LicenseCryptoStore.MarkTrialConsumedPermanently("SERVER_USED");
                        _btnSendReq.Content = "📧 طلب كود اشتراك PRO (إرسال للمالك)";
                    }

                    _lblStatus.Text = res.Message;
                    _lblStatus.Foreground = new WpfSolidColorBrush(res.Sent && !res.TrialAlreadyUsedOnServer
                        ? WpfColor.FromRgb(120, 240, 165)
                        : WpfColor.FromRgb(255, 175, 95));
                });
            }
            catch (System.Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    _lblStatus.Text = "❌ خطأ غير متوقع: " + ex.Message;
                    _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 125, 125));
                    _btnSendReq.IsEnabled = true;
                });
            }
        }

        private void OnActivateClick(object sender, RoutedEventArgs e)
        {
            string key = _txtKeySn.Text.Trim();
            if (!LicenseCryptoStore.ApplyAndSaveVerifiedKey(key, _txtEmail.Text, out ParsedLicenseInfo parsed, out string err))
            {
                _lblStatus.Text = "❌ " + err;
                _lblStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 125, 125));
                return;
            }

            MessageBox.Show(
                $"✅ تم تفعيل MEP CAD Tool بنجاح!\nالباقة: {parsed.Tier}\nصالح حتى: {parsed.ExpiresUtc:yyyy-MM-dd}",
                "Activation Successful", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
    }

    public class LicenseCommands
    {
        [CommandMethod("MEP_LICENSE_LOGIN")]
        public void OpenLicenseDialog()
        {
            LicenseGuard.EnsureAuthorized(forceOpenDialog: true);
        }
    }
}
