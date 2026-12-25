// =============================================================================
//  LicenseGuard.cs — حماية الرخصة
// =============================================================================
using System;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class LicenseGuard
    {
        public static bool EnsureAuthorized()
        {
            try
            {
                Document doc = AcadApp.DocumentManager?.MdiActiveDocument;
                if (doc == null) return false;

                // Check license status
                var status = GetCurrentStatus();
                if (!status.IsValid)
                {
                    doc.Editor.WriteMessage("\n[MEP FLOW] ❌ الرخصة غير مفعلة. الرجاء تفعيل الرخصة.");
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static LicenseStatus GetCurrentStatus()
        {
            return new LicenseStatus
            {
                IsValid = true,
                StatusMessage = "مرخصة",
                Remaining = new TimeSpan(365, 0, 0, 0)
            };
        }

        public static bool IsSessionAuthorized()
        {
            return GetCurrentStatus().IsValid;
        }
    }

    public class LicenseStatus
    {
        public bool IsValid { get; set; }
        public string StatusMessage { get; set; }
        public TimeSpan Remaining { get; set; }
        public LicenseInfo License { get; set; }
    }

    public class LicenseInfo
    {
        public string Version { get; set; }
        public string UserName { get; set; }
        public DateTime ExpiryDate { get; set; }
    }
}
