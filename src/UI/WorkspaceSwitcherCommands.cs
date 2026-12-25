// =============================================================================
//  WorkspaceSwitcherCommands.cs — أوامر المحول الرئيسي لوضعي العمل
// =============================================================================
using System;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public class WorkspaceSwitcherCommands
    {
        [CommandMethod("MEP_MODE_SWITCH", CommandFlags.Modal)]
        public void SwitchWorkspaceMode()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                var window = new WorkspaceSwitcherWindow
                {
                    Owner = Application.Current?.MainWindow
                };
                window.ShowDialog();
                StatusBarModeIndicator.UpdateDisplay();
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[MEP] خطأ في فتح المحول: {ex.Message}");
            }
        }

        [CommandMethod("MEP_MODE_DESIGN", CommandFlags.Modal)]
        public void QuickSwitchToDesign()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                WorkspaceModeManager.SetMode(WorkspaceMode.DesignConsultant);
                StatusBarModeIndicator.SetDesignMode();
                AcadApp.DocumentManager.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم التبديل إلى وضع التصميم الاستشاري");
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_SHOP", CommandFlags.Modal)]
        public void QuickSwitchToShopDrawing()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                WorkspaceModeManager.SetMode(WorkspaceMode.ContractorShopDrawing);
                StatusBarModeIndicator.SetShopDrawingMode();
                AcadApp.DocumentManager.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم التبديل إلى وضع الشوب دروينج التنفيذي");
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_STATUS")]
        public void ShowModeStatus()
        {
            try
            {
                string status = WorkspaceModeManager.CurrentMode == WorkspaceMode.DesignConsultant
                    ? "🏗️ وضع التصميم الاستشاري (DESIGN CONSULTANT MODE)"
                    : "🔧 وضع الشوب دروينج (CONTRACTOR SHOP DRAWING MODE)";
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[MEP] {status}");
            }
            catch { }
        }
    }
}
