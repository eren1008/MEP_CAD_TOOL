// =============================================================================
//  WorkspaceSwitcherCommands.cs — أوامر المحول الرئيسي لوضعي العمل
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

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

        [CommandMethod("MEP_MODE_DESIGN", CommandFlags.Modal)]
        public void QuickSwitchToDesign()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                if (WorkspaceModeManager.SwitchToDesignMode())
                {
                    StatusBarModeIndicator.UpdateDisplay();
                    AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                        "\n[MEP] ✅ تم التبديل إلى وضع التصميم الاستشاري (DESIGN CONSULTANT MODE).");
                }
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_SHOP", CommandFlags.Modal)]
        public void QuickSwitchToShopDrawing()
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return;
                if (WorkspaceModeManager.SwitchToShopDrawingMode())
                {
                    StatusBarModeIndicator.UpdateDisplay();
                    AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                        "\n[MEP] ✅ تم التبديل إلى وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE) — تم حظر أوامر الأوتوماتيك.");
                }
            }
            catch { }
        }

        [CommandMethod("MEP_MODE_STATUS")]
        public void ShowModeStatus()
        {
            try
            {
                string status;
                if (WorkspaceModeManager.CurrentMode == WorkspaceMode.DesignConsultant)
                    status = "🏗️ وضع التصميم الاستشاري (DESIGN CONSULTANT MODE)";
                else if (WorkspaceModeManager.CurrentMode == WorkspaceMode.ContractorShopDrawing)
                    status = "🔧 وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE)";
                else
                    status = "⚪ وضع العمل غير مفعّل";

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
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[DES_CHECKLIST] خطأ: {ex.Message}");
            }
        }

        [CommandMethod("MEPFLOW_SWITCH_MODE", CommandFlags.Modal)]
        public void SwitchWorkspaceModeAlias()
        {
            SwitchWorkspaceMode();
        }

        [CommandMethod("MEPFLOW_STATUS")]
        public void ShowModeStatusAlias()
        {
            ShowModeStatus();
        }

    }
}
