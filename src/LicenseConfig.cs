namespace HvacDuctPlugin
{
    /// <summary>
    /// إعدادات المطور والتحديث التلقائي وإشعارات البريد ومفتاح التحقق العام (RSA-2048 Public Key)
    /// ملاحظة: هذا الملف يحتوي على المفتاح العام فقط (آمن تماماً لرفعه على GitHub).
    /// </summary>
    public static class LicenseConfig
    {
        // رقم الإصدار الحالي للإضافة (يرتفع تلقائياً من السحابة عبر GitHub Actions عند كل تحديث)
        public const string CurrentVersion = "14.12.0";

        // رابط ملف التحديثات الأونلاين (version.json على GitHub Releases)
        // ملاحظة: عند البناء عبر GitHub Actions يتم ملء هذا الرابط تلقائياً برقم مستودعك!
        // مثال: "https://github.com/USERNAME/REPO/releases/latest/download/version.json"
        public const string UpdateManifestUrl = "";

        // رابط Google Apps Script Web App (/exec) لاستقبال طلبات التفعيل وتشغيل لوحة KeyGen أونلاين
        public const string NotificationWebhookUrl = "";

        // بريدك الإلكتروني لاستقبال طلبات التفعيل
        public const string OwnerEmail = "ahmed6389034@gmail.com";

        // رقم الواتساب للتواصل المباشر
        public const string OwnerWhatsAppDigits = "966567161956";
        public const string OwnerPhoneDisplay = "+966567161956";
        public const string OwnerDisplayName = "Eng. Ahmed Reda — Senior Mechanical Engineer";

        public const int DefaultTrialDays = 7;

        // المفتاح العام RSA-2048 (للتحقق فقط داخل الإضافة — مطابق تماماً للمفتاح الخاص في لوحة الويب Online KeyGen)
        public const string PublicKeyModulusB64 = "0Cm/8SAxfZOxh3e3eS9DZd2vOfH0xO1ew5EcN345AGN96GWEWr9T+6MkGoUE6pO+YP0MOLWPQARAYzrFtjk8mhXvtXtbTHD9i3MDrCYo/FrfFEEHrYi4QmrNh4AZb6te6JSnap26V6gSK4twuVWmQc1gibeVnlHf9U0nTd04/vJyEukzwmLuMEWvy73hkrhGQnlL+8seMc/kvVrnwnLJomyNSg2cqcxxkOaewm/Ac2f6n8bUopgW4gIIpe3AZis/WvECpxRCeaVvcVy6LNzU91XbadGmZomWzIGK+r7JKghx0tU7jjguLN1ZJTBXnvWBK4Ofs8eYML6yoTw3hGYC9Q==";
        public const string PublicKeyExponentB64 = "AQAB";
    }
}
