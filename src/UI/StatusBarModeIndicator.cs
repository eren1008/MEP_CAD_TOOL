// =============================================================================
//  StatusBarModeIndicator.cs — مؤشر وضع العمل في شريط الحالة
// =============================================================================
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    /// <summary>
    /// مؤشر وضع العمل في شريط الحالة
    /// </summary>
    public class StatusBarModeIndicator
    {
        private static string _currentModeText = "📐 وضع التصميم الاستشاري";

        public static void SetDesignMode()
        {
            _currentModeText = "📐 وضع التصميم الاستشاري";
            UpdateAutoCADStatusBar();
            AcadApp.DocumentManager.MdiActiveDocument?.Editor?.WriteMessage("\n[MEP] 📐 وضع التصميم الاستشاري");
        }

        public static void SetShopDrawingMode()
        {
            _currentModeText = "🔧 وضع الشوب دروينج التنفيذي";
            UpdateAutoCADStatusBar();
            AcadApp.DocumentManager.MdiActiveDocument?.Editor?.WriteMessage("\n[MEP] 🔧 وضع الشوب دروينج التنفيذي");
        }

        public static void UpdateDisplay(string text = null, Brush brush = null)
        {
            try
            {
                if (!string.IsNullOrEmpty(text))
                {
                    _currentModeText = text;
                    UpdateAutoCADStatusBar();
                }
            }
            catch { /* صامت */ }
        }

        private static void UpdateAutoCADStatusBar()
        {
            try
            {
                // Could integrate with AutoCAD StatusBar API here in future
            }
            catch { /* صامت */ }
        }
    }
}
