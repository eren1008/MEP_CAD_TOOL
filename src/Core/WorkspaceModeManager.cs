// =============================================================================
//  WorkspaceModeManager.cs — الفصل الصارم بين وضعي العمل
//  DESIGN CONSULTANT MODE  (DES_* / AUTO_* / AI_*) ← التصميم الاستشاري والتوليد الأوتوماتيكي
//  CONTRACTOR SHOP DRAWING MODE (SD_* / MEPFLOW_*) ← الشوب دروينج التنفيذي فقط (ممنوع الأوتوماتيك)
// =============================================================================
using System;
using System.Collections.Generic;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public enum WorkspaceMode
    {
        DesignConsultant = 0,
        ContractorShopDrawing = 1
    }

    [Serializable]
    public class WorkspaceModeProfile
    {
        public WorkspaceMode Mode { get; set; }
        public string DisplayNameAr { get; set; }
        public string DisplayNameEn { get; set; }
        public string DescriptionAr { get; set; }
        public Color AccentColor { get; set; }
        public List<string> AllowedCommandPrefixes { get; set; }
        public List<string> AllowedCommandIds { get; set; }
        public List<string> ForbiddenCommandPrefixes { get; set; }
        public List<string> ForbiddenCommandIds { get; set; }

        public static WorkspaceModeProfile DesignProfile()
        {
            return new WorkspaceModeProfile
            {
                Mode = WorkspaceMode.DesignConsultant,
                DisplayNameAr = "وضع التصميم الاستشاري",
                DisplayNameEn = "Design Consultant Mode",
                DescriptionAr = "أدوات التصميم والتوليد الأوتوماتيكي للمخططات — Design / Permit Drawings",
                AccentColor = Color.FromRgb(30, 117, 184),
                AllowedCommandPrefixes = new List<string>
                {
                    "DES_", "AUTO_", "AI_", "ARCH_", "SCAN_ARCH_", "EDIT_ARCH_", "BUILD_ARCH_",
                    "LS_", "FIRE_", "INSERT_", "DRAW_", "ADD_", "TAG_", "PICK_", "PREVIEW_",
                    "PLACE_", "MEPFLOW_", "MEP_"
                },
                AllowedCommandIds = new List<string>
                {
                    "ABOUT_MEP_DEV", "MEP_LICENSE_LOGIN", "MEP_CHECK_UPDATE",
                    "MEP_FLOW_PANEL", "MEPFLOW_TOP_BAR", "MEP_MODE_SWITCH",
                    "MEP_MODE_DESIGN", "MEP_MODE_SHOP", "MEP_MODE_STATUS",
                    "MEPFLOW_SWITCH_MODE", "MEPFLOW_STATUS"
                },
                ForbiddenCommandPrefixes = new List<string> { "SD_" },
                ForbiddenCommandIds = new List<string>()
            };
        }

        public static WorkspaceModeProfile ShopDrawingProfile()
        {
            return new WorkspaceModeProfile
            {
                Mode = WorkspaceMode.ContractorShopDrawing,
                DisplayNameAr = "وضع الشوب دروينج التنفيذي",
                DisplayNameEn = "Contractor Shop Drawing Mode",
                DescriptionAr = "أدوات الرسم التفاعلي الدقيق للشوب دروينج — بدون توليد أوتوماتيكي للمخططات",
                AccentColor = Color.FromRgb(35, 150, 95),
                AllowedCommandPrefixes = new List<string>
                {
                    "SD_", "MEPFLOW_", "MEP_MODE_", "DRAW_", "INSERT_", "ADD_", "TAG_",
                    "PICK_", "PREVIEW_", "SCAN_ARCH_", "EDIT_ARCH_", "BUILD_ARCH_", "LS_"
                },
                AllowedCommandIds = new List<string>
                {
                    "ABOUT_MEP_DEV", "MEP_LICENSE_LOGIN", "MEP_CHECK_UPDATE",
                    "MEP_FLOW_PANEL", "MEPFLOW_TOP_BAR", "MEP_MODE_SWITCH",
                    "MEP_MODE_DESIGN", "MEP_MODE_SHOP", "MEP_MODE_STATUS",
                    "MEPFLOW_SWITCH_MODE", "MEPFLOW_STATUS", "PLACE_ROOM_MANUAL",
                    "FIRE_PUMP_CALC"
                },
                ForbiddenCommandPrefixes = new List<string>
                {
                    "AUTO_", "DES_", "AI_"
                },
                ForbiddenCommandIds = new List<string>
                {
                    "AI_REBUILD_AND_AUTODESIGN",
                    "AUTO_HVAC_FROM_ARCH",
                    "AUTO_DUCT_DESIGN",
                    "AUTO_FIRE_FROM_ARCH",
                    "AUTO_FIRE_PLAN",
                    "AUTO_SPRINKLER_LAYOUT",
                    "AUTO_LS_FROM_ARCH",
                    "AUTO_LIFE_SAFETY_PLAN",
                    "AUTO_FA_FROM_ARCH",
                    "AUTO_FIRE_ALARM",
                    "AUTO_CO_LAYOUT",
                    "AUTO_ELV_POWER_FROM_ARCH",
                    "AUTO_DETECT_ROOMS"
                }
            };
        }

        public bool IsCommandAllowed(string commandId)
        {
            if (string.IsNullOrWhiteSpace(commandId))
                return false;

            string upperCmd = commandId.Trim().TrimStart('_').ToUpperInvariant();

            foreach (string forbidden in ForbiddenCommandIds)
            {
                if (string.Equals(upperCmd, forbidden.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            foreach (string prefix in ForbiddenCommandPrefixes)
            {
                if (upperCmd.StartsWith(prefix.Trim().ToUpperInvariant(), StringComparison.Ordinal))
                    return false;
            }

            foreach (string id in AllowedCommandIds)
            {
                if (string.Equals(upperCmd, id.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            foreach (string prefix in AllowedCommandPrefixes)
            {
                if (upperCmd.StartsWith(prefix.Trim().ToUpperInvariant(), StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
    }

    public static class WorkspaceModeManager
    {
        private static WorkspaceMode _currentMode = WorkspaceMode.DesignConsultant;
        private static bool _modeLocked = false;
        private static WorkspaceModeProfile _currentProfile = WorkspaceModeProfile.DesignProfile();

        public static WorkspaceMode CurrentMode
        {
            get { return _currentMode; }
            private set { _currentMode = value; }
        }

        public static WorkspaceModeProfile CurrentProfile
        {
            get
            {
                if (_currentProfile == null)
                    _currentProfile = WorkspaceModeProfile.DesignProfile();
                return _currentProfile;
            }
        }

        public static bool IsModeLocked
        {
            get { return _modeLocked; }
        }

        public static event Action<WorkspaceMode> ModeChanged;

        public static bool SetMode(WorkspaceMode mode)
        {
            return mode == WorkspaceMode.DesignConsultant
                ? SwitchToDesignMode()
                : SwitchToShopDrawingMode();
        }

        public static void ResetMode()
        {
            _modeLocked = false;
            SwitchToDesignMode();
        }

        public static bool SwitchToDesignMode()
        {
            if (_modeLocked)
            {
                ShowModeLockMessage();
                return false;
            }

            _currentMode = WorkspaceMode.DesignConsultant;
            _currentProfile = WorkspaceModeProfile.DesignProfile();
            ApplyModeToRibbon();
            ModeChanged?.Invoke(WorkspaceMode.DesignConsultant);
            return true;
        }

        public static bool SwitchToShopDrawingMode()
        {
            if (_modeLocked)
            {
                ShowModeLockMessage();
                return false;
            }

            _currentMode = WorkspaceMode.ContractorShopDrawing;
            _currentProfile = WorkspaceModeProfile.ShopDrawingProfile();
            AutoDesignGate.Close();
            ApplyModeToRibbon();
            ModeChanged?.Invoke(WorkspaceMode.ContractorShopDrawing);
            return true;
        }

        public static bool IsCommandAllowed(string commandId)
        {
            return CurrentProfile.IsCommandAllowed(commandId);
        }

        public static bool IsAutoDesignCommand(string commandId)
        {
            if (string.IsNullOrWhiteSpace(commandId)) return false;
            string u = commandId.Trim().TrimStart('_').ToUpperInvariant();
            return u.StartsWith("AUTO_", StringComparison.Ordinal)
                || u.StartsWith("DES_", StringComparison.Ordinal)
                || u.StartsWith("AI_", StringComparison.Ordinal);
        }

        public static bool IsShopDrawingOnlyCommand(string commandId)
        {
            if (string.IsNullOrWhiteSpace(commandId)) return false;
            string u = commandId.Trim().TrimStart('_').ToUpperInvariant();
            return u.StartsWith("SD_", StringComparison.Ordinal);
        }

        public static void LockMode() { _modeLocked = true; }
        public static void UnlockMode() { _modeLocked = false; }

        public static void ApplyModeToRibbon()
        {
            try
            {
                var ribbon = ComponentManager.Ribbon;
                if (ribbon == null) return;

                bool isDesign = IsDesignMode();
                foreach (RibbonTab tab in ribbon.Tabs)
                {
                    if (tab.Id == "HVAC_MEP_COMBINED_TAB")
                    {
                        tab.Title = isDesign
                            ? "HVAC & MEP [DESIGN]"
                            : "HVAC & MEP [SHOP DRAWING]";

                        foreach (RibbonPanel panel in tab.Panels)
                        {
                            string pid = panel?.Source?.Id ?? "";
                            if (pid.StartsWith("PANEL_DESIGN_", StringComparison.OrdinalIgnoreCase))
                                panel.IsVisible = isDesign;
                            else if (pid.StartsWith("PANEL_SHOP_", StringComparison.OrdinalIgnoreCase))
                                panel.IsVisible = !isDesign;
                            else
                                panel.IsVisible = true;
                        }
                    }
                }
            }
            catch { }
        }

        private static void ShowModeLockMessage()
        {
            try
            {
                var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                doc?.Editor?.WriteMessage(
                    "\n[MEP FLOW] لا يمكن تبديل الوضع أثناء تنفيذ أمر. الرجاء إنهاء الأمر الحالي أولاً.");
            }
            catch { }
        }

        public static string GetCurrentModeDisplayName() { return CurrentProfile.DisplayNameAr; }
        public static Color GetCurrentModeColor() { return CurrentProfile.AccentColor; }
        public static bool IsDesignMode() { return _currentMode == WorkspaceMode.DesignConsultant; }
        public static bool IsShopDrawingMode() { return _currentMode == WorkspaceMode.ContractorShopDrawing; }

        public static bool GuardBlockedCommand(string commandId)
        {
            if (!IsCommandAllowed(commandId))
            {
                string reason = GetForbiddenReason(commandId);
                try
                {
                    var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                    if (doc != null)
                    {
                        doc.Editor.WriteMessage($"\n[MEP FLOW] ⛔ الأمر '{commandId}' محظور في الوضع الحالي ({GetCurrentModeDisplayName()}).");
                        doc.Editor.WriteMessage($"\n   السبب: {reason}");
                        doc.Editor.WriteMessage("\n   للتبديل بين وضعي العمل استخدم الأمر: MEP_MODE_SWITCH");
                    }
                }
                catch { }
                return true;
            }
            return false;
        }

        private static string GetForbiddenReason(string commandId)
        {
            string upperCmd = commandId.Trim().TrimStart('_').ToUpperInvariant();
            foreach (string prefix in CurrentProfile.ForbiddenCommandPrefixes)
            {
                if (upperCmd.StartsWith(prefix.Trim().ToUpperInvariant(), StringComparison.Ordinal))
                    return $"الأوامر التي تبدأ بـ '{prefix}' محظورة في {GetCurrentModeDisplayName()}";
            }
            foreach (string id in CurrentProfile.ForbiddenCommandIds)
            {
                if (string.Equals(upperCmd, id.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase))
                    return $"الأمر '{id}' محظور في {GetCurrentModeDisplayName()}";
            }
            return "غير مسموح في الوضع الحالي";
        }
    }

    public static class AutoDesignGate
    {
        public static bool IsOpen { get; private set; }
        public static void Open() { IsOpen = true; }
        public static void Close() { IsOpen = false; }
        public static void Reset() { IsOpen = false; }

        public static bool EnsureOpen(string commandName)
        {
            if (IsOpen && WorkspaceModeManager.IsDesignMode())
                return true;

            try
            {
                var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                doc?.Editor?.WriteMessage(
                    $"\n[MEP] ❌ الأمر '{commandName}' مسموح به فقط في وضع التصميم الاستشاري. استخدم MEP_MODE_SWITCH للتبديل.");
            }
            catch { }

            return false;
        }
    }
}
