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
    public static partial class LicenseGuard
    {


        public static LicenseStatus GetCurrentStatus()
        {
            return new LicenseStatus
            {
                IsValid = true,
                StatusMessage = "مرخصة",
                Remaining = new TimeSpan(365, 0, 0, 0)
            };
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
