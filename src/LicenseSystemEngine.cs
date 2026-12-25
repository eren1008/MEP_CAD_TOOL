using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
        Trial = 1, // تجربة مجانية لمدة أسبوع — يعمل مرة واحدة فقط لكل جهاز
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
        public bool IsActivated { get; set; }
        public bool IsValid { get; set; }
        public bool IsExpired { get; set; }
        public bool IsClockTampered { get; set; }
        public bool TrialAlreadyConsumed { get; set; }
        public LicenseTier ActiveTier { get; set; }
        public string StatusMessage { get; set; }
        public TimeSpan Remaining { get; set; }
        public ParsedLicenseInfo License { get; set; }
        public LocalUserProfile Profile { get; set; }
    }

    /// <summary>
    /// استخراج بصمة الجهاز الفريدة (Hardware Machine ID) لربط المفتاح بجهاز كمبيوتر واحد فقط
    /// </summary>
    public static class HardwareIdProvider
    {
        private static string _cachedMachineId;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GetVolumeInformation(
            string rootPathName,
            StringBuilder volumeNameBuffer,
            int volumeNameSize,
            out uint volumeSerialNumber,
            out uint maximumComponentLength,
            out uint fileSystemFlags,
            StringBuilder fileSystemNameBuffer,
            int fileSystemNameSize);

        public static string GetMachineId()
        {
            if (!string.IsNullOrEmpty(_cachedMachineId))
                return _cachedMachineId;

            var sb = new StringBuilder();
            sb.Append("MG:").Append(ReadReg64(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Cryptography", "MachineGuid")).Append("|");
            sb.Append("CPU:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")).Append("|");
            sb.Append("MB:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct")).Append("|");
            sb.Append("SYS:").Append(ReadReg64(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName")).Append("|");
            sb.Append("VOL:").Append(GetSystemVolumeSerial()).Append("|");
            sb.Append("PC:").Append(Environment.MachineName ?? "PC");

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                string hex = BitConverter.ToString(hash).Replace("-", "").ToUpperInvariant();
                _cachedMachineId = $"MEP-{hex.Substring(0, 4)}-{hex.Substring(4, 4)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}";
            }

            return _cachedMachineId;
        }

        private static string ReadReg64(RegistryHive hive, string subKey, string valueName)
        {
            try
            {
                using (var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (var key = baseKey.OpenSubKey(subKey))
                {
                    object val = key?.GetValue(valueName);
                    return val?.ToString()?.Trim() ?? "";
                }
            }
            catch
            {
                return "";
            }
        }

        private static string GetSystemVolumeSerial()
        {
            try
            {
                string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
                if (GetVolumeInformation(root, null, 0, out uint serial, out _, out _, null, 0))
                    return serial.ToString("X8", CultureInfo.InvariantCulture);
            }
            catch { }
            return "00000000";
        }
    }

    /// <summary>
    /// التحقق التشفيري من مفتاح التفعيل (RSA-2048) بدون اشتراط إيميل + قفل تجربة مجانية واحدة لكل جهاز + دعم الترقية لـ PRO
    /// </summary>
    public static class LicenseCryptoStore
    {
        private const string RegSubKey = @"Software\MepCadTool_AhmedReda_v8";
        private static readonly string StoreFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MepCadTool_AhmedReda");
        private static readonly string StoreFile = Path.Combine(StoreFolder, "mep_auth_v8.dat");

        // ملف احتياطي مخفي لتثبيت استهلاك التجربة المجانية على هذا الجهاز حتى لو حذف المستخدم المجلد الأول
        private static readonly string BackupMarkerFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "mep_lic_state.bin");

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
                errorMessage = "Please paste your Activation KEY SN (يرجى لصق كود التفعيل).";
                return false;
            }

            string clean = keySn.Trim().Replace("\r", "").Replace("\n", "").Replace(" ", "");
            bool isV2 = clean.StartsWith("MEPSN2-", StringComparison.OrdinalIgnoreCase);
            bool isV1 = clean.StartsWith("MEPSN1-", StringComparison.OrdinalIgnoreCase);

            if (!isV2 && !isV1)
            {
                errorMessage = "Invalid KEY SN format. Must start with 'MEPSN2-' or 'MEPSN1-' (صيغة المفتاح غير صحيحة).";
                return false;
            }

            string body = clean.Substring(7);
            string[] parts = body.Split('.');
            if (parts.Length != 2)
            {
                errorMessage = "Corrupted KEY SN structure (المفتاح غير مكتمل).";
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
                errorMessage = "Invalid encoding in KEY SN (خطأ في ترميز المفتاح).";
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
                        errorMessage = "Invalid digital signature! Forged or modified KEY SN (توقيع المفتاح غير صحيح).";
                        return false;
                    }
                }
            }
            catch (System.Exception ex)
            {
                errorMessage = $"Verification error: {ex.Message}";
                return false;
            }

            // 2. قراءة بيانات المفتاح (يدعم V2 الجديدة بدون إيميل + V1 القديمة)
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
                    errorMessage = "Invalid date inside KEY SN.";
                    return false;
                }

                DateTime expiresUtc = expDateUtc.Date.AddDays(1).AddSeconds(-1);
                int days = int.TryParse(fields[5], out int d) ? d : 7;
                string keyId = fields[6].Trim();

                if (!string.Equals(keyMid, currentMid, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"This KEY SN is locked to another computer! (هذا المفتاح مخصص لجهاز آخر فقط).\nKey PC: {keyMid}\nYour PC: {currentMid}";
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
                    errorMessage = "Invalid date inside KEY SN.";
                    return false;
                }

                DateTime expiresUtc = expDateUtc.Date.AddDays(1).AddSeconds(-1);
                int days = int.TryParse(fields[6], out int d) ? d : 7;

                if (!string.Equals(keyMid, currentMid, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"This KEY SN is locked to another computer! (هذا المفتاح مخصص لجهاز آخر فقط).\nKey PC: {keyMid}\nYour PC: {currentMid}";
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
                errorMessage = "Unsupported KEY SN version.";
                return false;
            }

            if (DateTime.UtcNow > parsed.ExpiresUtc)
            {
                errorMessage = parsed.Tier == LicenseTier.Trial
                    ? $"Free 7-day trial expired on {parsed.ExpiresUtc:yyyy-MM-dd}. Upgrade to a PRO Subscription KEY SN (انتهت التجربة المجانية — للاشتراك تواصل مع م. أحمد رضا)."
                    : $"PRO Subscription expired on {parsed.ExpiresUtc:yyyy-MM-dd}. Please renew with a new PRO KEY SN (انتهى الاشتراك — يرجى التجديد).";
                return false;
            }

            return true;
        }

        /// <summary>
        /// يتحقق من جميع المواضع الثلاثة (الملف المشفر + Registry + النسخة المخفية) لمعرفة هل استهلك هذا الجهاز التجربة المجانية من قبل
        /// </summary>
        public static void ReadTrialConsumptionState(LocalUserProfile profile, out bool trialConsumed, out string consumedTrialKeyId)
        {
            trialConsumed = profile != null && profile.TrialConsumed;
            consumedTrialKeyId = profile?.TrialKeyId ?? "";

            // 1. فحص Registry
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    if (key != null)
                    {
                        string flag = key.GetValue("TrialUsed")?.ToString();
                        string tid = key.GetValue("TrialKeyId")?.ToString();
                        if (flag == "1")
                        {
                            trialConsumed = true;
                            if (string.IsNullOrEmpty(consumedTrialKeyId) && !string.IsNullOrEmpty(tid))
                                consumedTrialKeyId = tid;
                        }
                    }
                }
            }
            catch { }

            // 2. فحص النسخة المخفية في Roaming AppData
            try
            {
                if (File.Exists(BackupMarkerFile))
                {
                    byte[] raw = DecryptForThisMachine(File.ReadAllBytes(BackupMarkerFile));
                    string txt = Encoding.UTF8.GetString(raw);
                    string[] p = txt.Split('|');
                    if (p.Length >= 2 && p[0] == "TRIAL_USED")
                    {
                        trialConsumed = true;
                        if (string.IsNullOrEmpty(consumedTrialKeyId))
                            consumedTrialKeyId = p[1];
                    }
                }
            }
            catch { }
        }

        public static void MarkTrialConsumedPermanently(string trialKeyId)
        {
            string kid = string.IsNullOrWhiteSpace(trialKeyId) ? "TRIAL-USED" : trialKeyId.Trim();

            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegSubKey))
                {
                    if (key != null)
                    {
                        key.SetValue("TrialUsed", "1");
                        key.SetValue("TrialKeyId", kid);
                    }
                }
            }
            catch { }

            try
            {
                string dir = Path.GetDirectoryName(BackupMarkerFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                byte[] enc = EncryptForThisMachine(Encoding.UTF8.GetBytes($"TRIAL_USED|{kid}|{HardwareIdProvider.GetMachineId()}"));
                File.WriteAllBytes(BackupMarkerFile, enc);
                File.SetAttributes(BackupMarkerFile, FileAttributes.Hidden);
            }
            catch { }
        }

        public static void SaveProfile(LocalUserProfile profile)
        {
            if (profile == null) return;

            long nowTicks = DateTime.UtcNow.Ticks;
            if (nowTicks > profile.LastSeenUtcTicks)
                profile.LastSeenUtcTicks = nowTicks;

            var sb = new StringBuilder();
            sb.AppendLine("Email=" + Escape(profile.Email));
            sb.AppendLine("ActivatedKeySn=" + Escape(profile.ActivatedKeySn));
            sb.AppendLine("TrialConsumed=" + (profile.TrialConsumed ? "1" : "0"));
            sb.AppendLine("TrialKeyId=" + Escape(profile.TrialKeyId));
            sb.AppendLine("LastSeenUtcTicks=" + profile.LastSeenUtcTicks.ToString(CultureInfo.InvariantCulture));

            byte[] encrypted = EncryptForThisMachine(Encoding.UTF8.GetBytes(sb.ToString()));
            Directory.CreateDirectory(StoreFolder);
            File.WriteAllBytes(StoreFile, encrypted);

            SaveLastSeenToRegistry(profile.LastSeenUtcTicks);
            if (profile.TrialConsumed)
                MarkTrialConsumedPermanently(profile.TrialKeyId);
        }

        public static LocalUserProfile LoadProfile()
        {
            if (!File.Exists(StoreFile))
                return new LocalUserProfile();

            try
            {
                byte[] encrypted = File.ReadAllBytes(StoreFile);
                byte[] plain = DecryptForThisMachine(encrypted);
                string text = Encoding.UTF8.GetString(plain);

                var p = new LocalUserProfile();
                foreach (string rawLine in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int idx = rawLine.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = rawLine.Substring(0, idx);
                    string v = Unescape(rawLine.Substring(idx + 1));

                    switch (k)
                    {
                        case "Email": p.Email = v; break;
                        case "ActivatedKeySn": p.ActivatedKeySn = v; break;
                        case "TrialConsumed": p.TrialConsumed = (v == "1"); break;
                        case "TrialKeyId": p.TrialKeyId = v; break;
                        case "LastSeenUtcTicks":
                            if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long t))
                                p.LastSeenUtcTicks = t;
                            break;
                    }
                }
                return p;
            }
            catch
            {
                return new LocalUserProfile();
            }
        }

        public static LicenseStatusResult EvaluateCurrentStatus(bool updateClockIfValid)
        {
            var res = new LicenseStatusResult();
            LocalUserProfile profile = LoadProfile();
            res.Profile = profile;

            ReadTrialConsumptionState(profile, out bool trialUsed, out string consumedKeyId);
            res.TrialAlreadyConsumed = trialUsed;

            if (string.IsNullOrWhiteSpace(profile.ActivatedKeySn))
            {
                res.IsActivated = false;
                res.StatusMessage = trialUsed
                    ? "Free 7-Day Trial was already used on this PC — Upgrade to PRO Subscription to unlock."
                    : "Not Activated — Request a Free 7-Day Trial KEY SN or enter your PRO Subscription KEY SN.";
                return res;
            }

            res.IsActivated = true;

            // فحص مكافحة التلاعب بساعة الجهاز
            long regTicks = ReadLastSeenFromRegistry();
            long maxKnownTicks = Math.Max(profile.LastSeenUtcTicks, regTicks);
            long nowTicks = DateTime.UtcNow.Ticks;

            if (maxKnownTicks > 0 && nowTicks < maxKnownTicks - TimeSpan.FromHours(2).Ticks)
            {
                res.IsClockTampered = true;
                res.IsValid = false;
                res.StatusMessage = "System clock rollback detected! Restore accurate date/time (تم رصد إرجاع لتاريخ الجهاز).";
                return res;
            }

            string machineId = HardwareIdProvider.GetMachineId();
            if (!VerifyKeySn(profile.ActivatedKeySn, machineId, out ParsedLicenseInfo parsed, out string err))
            {
                res.License = parsed;
                res.ActiveTier = parsed?.Tier ?? LicenseTier.None;
                res.IsExpired = parsed != null && DateTime.UtcNow > parsed.ExpiresUtc;
                res.IsValid = false;
                res.StatusMessage = err;
                return res;
            }

            // حماية إضافية: إذا كان المفتاح المحفوظ من نوع TRIAL وكان الجهاز استهلك مفتاح TRIAL آخر مختلف سابقاً يُرفض
            if (parsed.Tier == LicenseTier.Trial && trialUsed &&
                !string.IsNullOrEmpty(consumedKeyId) &&
                !string.Equals(consumedKeyId, parsed.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                res.IsValid = false;
                res.StatusMessage = "This PC already used its one-time Free Trial! Upgrade to a PRO Subscription KEY SN.";
                return res;
            }

            res.License = parsed;
            res.ActiveTier = parsed.Tier;
            res.Remaining = parsed.ExpiresUtc - DateTime.UtcNow;

            if (res.Remaining <= TimeSpan.Zero)
            {
                res.IsExpired = true;
                res.IsValid = false;
                res.StatusMessage = parsed.Tier == LicenseTier.Trial
                    ? $"Free Trial expired on {parsed.ExpiresUtc:yyyy-MM-dd} — Upgrade to PRO Subscription."
                    : $"PRO Subscription expired on {parsed.ExpiresUtc:yyyy-MM-dd} — Renew with a new PRO KEY SN.";
                return res;
            }

            res.IsValid = true;
            string tierLabel = parsed.Tier == LicenseTier.Pro ? "PRO SUBSCRIPTION" : "FREE TRIAL (7 Days)";
            res.StatusMessage = $"{tierLabel} — {(int)res.Remaining.TotalDays}d {res.Remaining.Hours}h remaining (Expires: {parsed.ExpiresUtc:yyyy-MM-dd})";

            if (updateClockIfValid && nowTicks > maxKnownTicks + TimeSpan.FromMinutes(15).Ticks)
            {
                profile.LastSeenUtcTicks = nowTicks;
                try { SaveProfile(profile); } catch { }
            }

            return res;
        }

        private static void SaveLastSeenToRegistry(long ticks)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegSubKey))
                {
                    key?.SetValue("LastUtc", ticks.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch { }
        }

        private static long ReadLastSeenFromRegistry()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    object val = key?.GetValue("LastUtc");
                    if (val != null && long.TryParse(val.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long t))
                        return t;
                }
            }
            catch { }
            return 0;
        }

        private static byte[] DeriveMachineAesKey()
        {
            using (var sha = SHA256.Create())
            {
                string seed = "MEP_AES_LOCK_V8|" + HardwareIdProvider.GetMachineId() + "|" + LicenseConfig.OwnerWhatsAppDigits;
                return sha.ComputeHash(Encoding.UTF8.GetBytes(seed));
            }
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

        private static string Escape(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n");

        private static string Unescape(string s) =>
            (s ?? "").Replace("\\n", "\n").Replace("\\\\", "\\");
    }

    /// <summary>
    /// إرسال طلب الكود لبريد المطور عبر Google Apps Script مع التحقق الفعلي من استجابة السيرفر (ok:true)
    /// </summary>
    public static class OwnerNotificationService
    {
        public static async Task<(bool Sent, string Message)> SendKeyRequestAsync(
            string requesterEmail, string machineId, bool isProUpgrade)
        {
            string webhook = (LicenseConfig.NotificationWebhookUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(webhook))
            {
                return (false, "Webhook URL is empty in LicenseConfig.cs — use WhatsApp or Email button below.");
            }

            if (webhook.EndsWith("/dev", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Invalid Google Script URL (ends with /dev). Deploy as Web App and use the /exec URL.");
            }

            string reqType = isProUpgrade ? "PRO SUBSCRIPTION UPGRADE (اشتراك مدفوع)" : "FREE 7-DAY TRIAL (تجربة مجانية أسبوع)";

            try
            {
#if NETFRAMEWORK
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
#endif
                string json =
                    "{" +
                    $"\"email\":\"{JsonEsc(requesterEmail)}\"," +
                    $"\"machineId\":\"{JsonEsc(machineId)}\"," +
                    $"\"requestType\":\"{JsonEsc(reqType)}\"," +
                    $"\"pcName\":\"{JsonEsc(Environment.MachineName)}\"," +
                    $"\"requestDateUtc\":\"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC\"," +
                    $"\"ownerEmail\":\"{JsonEsc(LicenseConfig.OwnerEmail)}\"" +
                    "}";

                var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MepCadTool/8.2");
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    {
                        HttpResponseMessage resp = await client.PostAsync(webhook, content);
                        string body = await resp.Content.ReadAsStringAsync();

                        if (resp.IsSuccessStatusCode && body != null && body.Contains("\"ok\":true"))
                        {
                            return (true, "Request email sent to Eng. Ahmed Reda! (تم إرسال إيميل طلب الكود بنجاح — ستصلك الموافقة والـ KEY SN قريباً).");
                        }

                        if (body != null && body.Contains("\"ok\":false"))
                        {
                            return (false, $"Google Script rejected sending: {TrimSnippet(body)} — use WhatsApp/Email button below.");
                        }

                        if (body != null && (body.IndexOf("accounts.google.com", StringComparison.OrdinalIgnoreCase) >= 0 || body.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            return (false, "Google Script access is not set to 'Anyone' (يرجى ضبط نشر Google Script على Anyone + Execute as Me). Use WhatsApp below.");
                        }

                        return (false, $"Email server returned HTTP {(int)resp.StatusCode} — please use WhatsApp/Email button below.");
                    }
                }
            }
            catch (System.Exception ex)
            {
                return (false, $"Connection error ({ex.Message}) — please send via WhatsApp or Email button below.");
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

        private static string TrimSnippet(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > 140 ? s.Substring(0, 140) + "..." : s;
        }

        private static string JsonEsc(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
    }

    /// <summary>
    /// البوابة المركزية للحماية: تتحقق تلقائياً قبل أي أمر أو تبويب
    /// </summary>
    public static partial class LicenseGuard
    {
        private static bool _isDialogCurrentlyOpen = false;

        public static bool IsSessionAuthorized()
        {
            var st = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false);
            return st.IsValid;
        }

        public static bool EnsureAuthorized(bool forceOpenDialog = false)
        {
            if (!forceOpenDialog && IsSessionAuthorized())
            {
                LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: true);
                return true;
            }

            if (_isDialogCurrentlyOpen)
                return false;

            _isDialogCurrentlyOpen = true;
            try
            {
                var dlg = new MepAuthAndLicenseDialog();
                AcadApp.ShowModalWindow(dlg);
                return IsSessionAuthorized();
            }
            finally
            {
                _isDialogCurrentlyOpen = false;
            }
        }
    }

    // =========================================================================
    // نافذة التفعيل وطلب الكود المبسطة (بدون كلمة مرور وبدون شرط إيميل عند التفعيل)
    // =========================================================================
    public class MepAuthAndLicenseDialog : Window
    {
        private readonly string _machineId;
        private readonly LicenseStatusResult _initialStatus;
        private readonly TabControl _tabs;
        private readonly TabItem _tabActivate;
        private readonly TabItem _tabRequest;

        private readonly TextBox _txtActMachineId;
        private readonly TextBox _txtKeySn;
        private readonly TextBlock _lblActStatus;

        private readonly TextBox _txtReqEmail;
        private readonly TextBlock _lblReqFeedback;

        public MepAuthAndLicenseDialog()
        {
            _machineId = HardwareIdProvider.GetMachineId();
            _initialStatus = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false);
            bool needProUpgrade = _initialStatus.TrialAlreadyConsumed && !_initialStatus.IsValid;

            Title = "MEP CAD Tool — Activation & Subscription (1-PC Hardware License)";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            MinWidth = 540;
            MaxHeight = Math.Max(640, SystemParameters.WorkArea.Height * 0.92);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };

            root.Children.Add(new TextBlock
            {
                Text = "MEP, Fire Fighting, Fire Alarm & Life Safety Suite",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255))
            });
            root.Children.Add(new TextBlock
            {
                Text = $"Prepared by {LicenseConfig.OwnerDisplayName}  |  WhatsApp: {LicenseConfig.OwnerPhoneDisplay}",
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(180, 195, 215)),
                Margin = new Thickness(0, 2, 0, 10)
            });

            // Status Banner
            var banner = new Border
            {
                Background = new WpfSolidColorBrush(_initialStatus.IsValid ? WpfColor.FromRgb(22, 58, 42) : WpfColor.FromRgb(64, 30, 34)),
                BorderBrush = new WpfSolidColorBrush(_initialStatus.IsValid ? WpfColor.FromRgb(60, 180, 115) : WpfColor.FromRgb(215, 75, 75)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            banner.Child = new TextBlock
            {
                Text = $"This PC Machine ID: {_machineId}\nStatus: {_initialStatus.StatusMessage}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = WpfBrushes.White,
                TextWrapping = TextWrapping.Wrap
            };
            root.Children.Add(banner);

            _tabs = new TabControl
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 33, 42)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 78, 96))
            };

            // -----------------------------------------------------------------
            // TAB 1: ACTIVATE KEY SN (Machine ID + KEY SN فقط — بدون إيميل!)
            // -----------------------------------------------------------------
            var actStack = new StackPanel { Margin = new Thickness(14) };
            actStack.Children.Add(new TextBlock
            {
                Text = "Activate with KEY SN (يكفي Machine ID وكود التفعيل فقط)",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 240, 170)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var midGrid = CreateFormGrid(175);
            var midDock = new DockPanel();
            var btnCopyMid = MakeBtn("Copy ID", 85, 27, WpfColor.FromRgb(62, 82, 110));
            btnCopyMid.Margin = new Thickness(6, 0, 0, 0);
            btnCopyMid.Click += (s, e) => { Clipboard.SetText(_machineId); btnCopyMid.Content = "Copied!"; };
            DockPanel.SetDock(btnCopyMid, Dock.Right);

            _txtActMachineId = MakeBox(_machineId);
            _txtActMachineId.IsReadOnly = true;
            _txtActMachineId.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            _txtActMachineId.FontWeight = FontWeights.Bold;
            midDock.Children.Add(btnCopyMid);
            midDock.Children.Add(_txtActMachineId);
            AddRow(midGrid, 0, "Your Machine ID (بصمة جهازك):", midDock);
            actStack.Children.Add(midGrid);

            actStack.Children.Add(new TextBlock
            {
                Text = needProUpgrade
                    ? "Your 7-Day Free Trial has ended on this PC. Paste a PRO Subscription KEY SN below to unlock:"
                    : "Paste your 7-Day Free Trial or PRO Subscription KEY SN below (الصق كود التفعيل هنا):",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(needProUpgrade ? WpfColor.FromRgb(255, 200, 110) : WpfColor.FromRgb(215, 225, 238)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 4)
            });

            _txtKeySn = new TextBox
            {
                Height = 100,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11.5,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 40, 50)),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 240, 175)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 120, 155)),
                Text = _initialStatus.IsValid ? (_initialStatus.Profile?.ActivatedKeySn ?? "") : ""
            };
            actStack.Children.Add(_txtKeySn);

            _lblActStatus = new TextBlock
            {
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 155, 105)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8)
            };
            actStack.Children.Add(_lblActStatus);

            var actBtnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnPaste = MakeBtn("Paste Key", 105, 35, WpfColor.FromRgb(70, 85, 108));
            btnPaste.Margin = new Thickness(0, 0, 8, 0);
            btnPaste.Click += (s, e) => { if (Clipboard.ContainsText()) _txtKeySn.Text = Clipboard.GetText().Trim(); };

            var btnActivate = MakeBtn("Activate KEY SN (تفعيل الآن)", 215, 35, WpfColor.FromRgb(35, 160, 95));
            btnActivate.Click += OnActivateClick;

            actBtnRow.Children.Add(btnPaste);
            actBtnRow.Children.Add(btnActivate);
            actStack.Children.Add(actBtnRow);

            // لو انتهت التجربة المجانية نعرض زر ترقية مباشر للاشتراك المدفوع PRO
            if (needProUpgrade)
            {
                var upgBorder = new Border
                {
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 46, 62)),
                    BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 150, 220)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 12, 0, 0)
                };
                var upgDock = new DockPanel();
                var btnUpgWa = MakeBtn("Subscribe PRO (واتساب)", 170, 32, WpfColor.FromRgb(34, 155, 85));
                btnUpgWa.Click += (s, e) => OwnerNotificationService.OpenWhatsAppRequest(_initialStatus.Profile?.Email ?? "", _machineId, isProUpgrade: true);
                DockPanel.SetDock(btnUpgWa, Dock.Right);
                upgDock.Children.Add(btnUpgWa);
                upgDock.Children.Add(new TextBlock
                {
                    Text = "Want to subscribe after free trial?\nRequest a PRO KEY SN (30 / 90 / 365 Days) — unlocks immediately on this PC!",
                    FontSize = 11.5,
                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 225, 255)),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                });
                upgBorder.Child = upgDock;
                actStack.Children.Add(upgBorder);
            }

            _tabActivate = new TabItem { Header = " 1. Activate KEY SN (تفعيل) ", Content = actStack };

            // -----------------------------------------------------------------
            // TAB 2: REQUEST CODE (إدخال الإيميل فقط وإرسال طلب كود للمطور)
            // -----------------------------------------------------------------
            var reqStack = new StackPanel { Margin = new Thickness(14) };
            reqStack.Children.Add(new TextBlock
            {
                Text = needProUpgrade
                    ? "Request PRO Subscription KEY SN (طلب اشتراك مدفوع)"
                    : "Request Free 7-Day Trial KEY SN (طلب كود تجربة مجانية أسبوع)",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 220, 255)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            reqStack.Children.Add(new TextBlock
            {
                Text = needProUpgrade
                    ? "Free 7-day trial was already used on this PC. Enter your email to request a Paid PRO KEY SN (works immediately on this PC)."
                    : "Just enter your Email below — your Email & Machine ID will be sent to Eng. Ahmed Reda to receive your 7-Day KEY SN (1 Free Trial per PC).",
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 205, 225)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var reqGrid = CreateFormGrid(175);
            _txtReqEmail = MakeBox(_initialStatus.Profile?.Email ?? "");
            AddRow(reqGrid, 0, "Your Email (بريدك الإلكتروني):", _txtReqEmail);

            var reqMidBox = MakeBox(_machineId);
            reqMidBox.IsReadOnly = true;
            reqMidBox.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            reqMidBox.FontWeight = FontWeights.Bold;
            AddRow(reqGrid, 1, "PC Machine ID (بصمة الجهاز):", reqMidBox);
            reqStack.Children.Add(reqGrid);

            _lblReqFeedback = new TextBlock
            {
                FontSize = 11.8,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(130, 235, 175)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8)
            };
            reqStack.Children.Add(_lblReqFeedback);

            var reqBtnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnSendReq = MakeBtn(
                needProUpgrade ? "Send PRO Request Email (إرسال طلب اشتراك)" : "Send Free Trial Request (إرسال طلب كود أسبوع)",
                315, 36, WpfColor.FromRgb(40, 125, 210));
            btnSendReq.Click += OnSendRequestClick;
            reqBtnRow.Children.Add(btnSendReq);
            reqStack.Children.Add(reqBtnRow);

            var contactRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var btnWa = MakeBtn("WhatsApp (+966567161956)", 205, 31, WpfColor.FromRgb(34, 155, 85));
            btnWa.Click += (s, e) => OwnerNotificationService.OpenWhatsAppRequest((_txtReqEmail.Text ?? "").Trim(), _machineId, needProUpgrade);

            var btnMail = MakeBtn("Email App", 100, 31, WpfColor.FromRgb(75, 90, 115));
            btnMail.Margin = new Thickness(8, 0, 0, 0);
            btnMail.Click += (s, e) => OwnerNotificationService.OpenMailtoRequest((_txtReqEmail.Text ?? "").Trim(), _machineId, needProUpgrade);

            var btnCopy = MakeBtn("Copy Request", 110, 31, WpfColor.FromRgb(70, 78, 92));
            btnCopy.Margin = new Thickness(8, 0, 0, 0);
            btnCopy.Click += (s, e) =>
            {
                Clipboard.SetText(OwnerNotificationService.BuildRequestMessageText((_txtReqEmail.Text ?? "").Trim(), _machineId, needProUpgrade));
                _lblReqFeedback.Text = "Copied! Send it to Eng. Ahmed Reda on WhatsApp or Email.";
            };

            contactRow.Children.Add(btnWa);
            contactRow.Children.Add(btnMail);
            contactRow.Children.Add(btnCopy);
            reqStack.Children.Add(contactRow);

            _tabRequest = new TabItem
            {
                Header = needProUpgrade ? " 2. Subscribe PRO (طلب اشتراك) " : " 2. Request Free Code (طلب كود) ",
                Content = reqStack
            };

            _tabs.Items.Add(_tabActivate);
            _tabs.Items.Add(_tabRequest);
            root.Children.Add(_tabs);

            // لو أول مرة وما عنده كود يبدأ بتبويب طلب الكود، ولو عنده كود أو انتهت التجربة يفتح التفعيل
            if (!_initialStatus.IsActivated && !_initialStatus.TrialAlreadyConsumed)
                _tabs.SelectedItem = _tabRequest;
            else
                _tabs.SelectedItem = _tabActivate;

            Content = root;
        }

        private Grid CreateFormGrid(double col0W)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(col0W) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(33) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 27, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 44, 54)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 92, 110))
        };

        private Button MakeBtn(string txt, double w, double h, WpfColor bg) => new Button
        {
            Content = txt, Width = w, Height = h, Background = new WpfSolidColorBrush(bg),
            Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
        };

        private async void OnSendRequestClick(object sender, RoutedEventArgs e)
        {
            string email = (_txtReqEmail.Text ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains("@"))
            {
                _lblReqFeedback.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 140, 110));
                _lblReqFeedback.Text = "Please enter a valid Email address (يرجى إدخال بريد إلكتروني صحيح).";
                return;
            }

            var profile = LicenseCryptoStore.LoadProfile();
            profile.Email = email;
            LicenseCryptoStore.SaveProfile(profile);

            bool isProReq = _initialStatus.TrialAlreadyConsumed && !_initialStatus.IsValid;
            _lblReqFeedback.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110));
            _lblReqFeedback.Text = "Sending request to Eng. Ahmed Reda...";

            var res = await OwnerNotificationService.SendKeyRequestAsync(email, _machineId, isProReq);
            _lblReqFeedback.Foreground = new WpfSolidColorBrush(res.Sent ? WpfColor.FromRgb(120, 240, 165) : WpfColor.FromRgb(255, 180, 100));
            _lblReqFeedback.Text = res.Message;

            if (res.Sent)
            {
                _lblActStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 225, 255));
                _lblActStatus.Text = "Request sent! Once you receive the KEY SN from Eng. Ahmed Reda, paste it above and click Activate.";
                _tabs.SelectedItem = _tabActivate;
            }
        }

        private void OnActivateClick(object sender, RoutedEventArgs e)
        {
            string keyInput = (_txtKeySn.Text ?? "").Trim();

            if (!LicenseCryptoStore.VerifyKeySn(keyInput, _machineId, out ParsedLicenseInfo parsed, out string err))
            {
                _lblActStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 130, 110));
                _lblActStatus.Text = err;
                return;
            }

            var profile = LicenseCryptoStore.LoadProfile();
            LicenseCryptoStore.ReadTrialConsumptionState(profile, out bool trialAlreadyUsed, out string usedTrialKeyId);

            // منع تفعيل أي مفتاح تجربة مجانية ثانٍ على نفس الجهاز (حتى لو جاء من إيميل مختلف!)
            if (parsed.Tier == LicenseTier.Trial && trialAlreadyUsed &&
                !string.Equals(usedTrialKeyId, parsed.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                _lblActStatus.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 115, 100));
                _lblActStatus.Text =
                    "BLOCKED: This PC has already used its 1-Week Free Trial! " +
                    "A second free trial key will NOT work on this PC even with another email.\n" +
                    "(هذا الجهاز استهلك التجربة المجانية مسبقاً — للاشتراك الدائم اطلب كود PRO مدفوع من م. أحمد رضا).";
                return;
            }

            // حفظ التفعيل: إذا كان TRIAL نعلّم الجهاز كـ TrialConsumed للأبد، وإذا كان PRO يفتح الجهاز فوراً!
            profile.ActivatedKeySn = parsed.RawKeySn;
            profile.LastSeenUtcTicks = DateTime.UtcNow.Ticks;
            if (parsed.Tier == LicenseTier.Trial)
            {
                profile.TrialConsumed = true;
                profile.TrialKeyId = parsed.KeyId;
            }
            LicenseCryptoStore.SaveProfile(profile);

            string tierTitle = parsed.Tier == LicenseTier.Pro
                ? "PRO SUBSCRIPTION ACTIVATED (تم تفعيل الاشتراك المدفوع بنجاح)"
                : "7-DAY FREE TRIAL ACTIVATED (تم تفعيل التجربة المجانية لمدة أسبوع)";

            MessageBox.Show(
                $"{tierTitle}\n\n" +
                $"Machine ID: {parsed.MachineId}\n" +
                $"License Type: {parsed.Tier}\n" +
                $"Valid Until: {parsed.ExpiresUtc:yyyy-MM-dd} ({parsed.ValidDays} Days)\n\n" +
                $"All MEP, Fire Fighting, Fire Alarm, CO & Life Safety tools are now unlocked.",
                "MEP CAD Tool Activated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            DialogResult = true;
            Close();
        }
    }

    public class LicenseCommands
    {
        [CommandMethod("MEP_LICENSE_LOGIN")]
        public void OpenLicenseAndLoginDialog()
        {
            LicenseGuard.EnsureAuthorized(forceOpenDialog: true);
        }
    }
}
