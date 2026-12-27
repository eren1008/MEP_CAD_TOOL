using System;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

namespace HvacDuctPlugin.UI
{
    public class WorkspaceSwitcherCommands
    {
        public static void OpenSwitcherDirect()
        {
            try
            {
                var window = new WorkspaceSwitcherWindow();
                AcadApp.ShowModalWindow(window);
                StatusBarModeIndicator.UpdateDisplay();
            }
            catch (SysException ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[MEP] خطأ في فتح المحول: {ex.Message}");
            }
        }

        [CommandMethod("MEP_MODE_SWITCH", CommandFlags.Modal)]
        public void SwitchWorkspaceMode() { OpenSwitcherDirect(); }

        [CommandMethod("MEP_MODE_DESIGN", CommandFlags.Modal)]
        public void QuickSwitchToDesign()
        {
            try
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToDesignMode();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم التبديل إلى وضع التصميم الاستشاري (DESIGN CONSULTANT MODE).");
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_SHOP", CommandFlags.Modal)]
        public void QuickSwitchToShopDrawing()
        {
            try
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToShopDrawingMode();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم التبديل إلى وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE) — تم إخفاء وحظر أوامر الأوتوماتيك.");
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_STATUS")]
        public void ShowModeStatus()
        {
            try
            {
                string status = WorkspaceModeManager.IsDesignMode()
                    ? "🏗️ وضع التصميم الاستشاري (DESIGN CONSULTANT MODE)"
                    : "🔧 وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE)";
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[MEP] {status}");
            }
            catch { }
        }

        [CommandMethod("DES_CHECKLIST")]
        public void ShowChecklist()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                if (!WorkspaceModeManager.IsDesignMode())
                {
                    WorkspaceModeManager.GuardBlockedCommand("DES_CHECKLIST");
                    return;
                }
                var checklist = new EngineeringChecklistWindow();
                AcadApp.ShowModalWindow(checklist);
            }
            catch (SysException ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[DES_CHECKLIST] خطأ: {ex.Message}");
            }
        }

        [CommandMethod("MEPFLOW_SWITCH_MODE", CommandFlags.Modal)]
        public void SwitchWorkspaceModeAlias() { OpenSwitcherDirect(); }

        [CommandMethod("MEPFLOW_STATUS")]
        public void ShowModeStatusAlias() { ShowModeStatus(); }
    }
}
