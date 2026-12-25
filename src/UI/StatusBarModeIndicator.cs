// =============================================================================
//  StatusBarModeIndicator.cs — مؤشر وضع العمل في شريط الحالة
// =============================================================================
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public class StatusBarModeIndicator
n    {
        private static TextBlock _modeTextBlock;
        private static Border _modeBorder;

        public static void SetDesignMode()
        {
            UpdateDisplay("📐 وضع التصميم", Brushes.CornflowerBlue);
        }

        public static void SetShopDrawingMode()
        {
            UpdateDisplay("🔧 وضع الشوب دروينج", Brushes.LightGreen);
        }

        public static void UpdateDisplay(string text = null, Brush brush = null)
        {
            try
            {
                // تحديث شريط الحالة
                string modeText = text ?? (WorkspaceModeManager.IsDesignMode() ? "📐 وضع التصميم" : "🔧 وضع الشوب دروينج");
                
                // يمكن إضافة عنصر إلى شريط الحالة هنا
                // يتطلب تكامل مع AutoCAD Status Bar API
            }
            catch { /* صامت */ }
        }
    }
}
