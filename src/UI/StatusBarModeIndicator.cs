// =============================================================================
//  StatusBarModeIndicator.cs — مؤشر وضع العمل في شريط حالة أوتوكاد
//  يستخدم Autodesk.AutoCAD.Windows.Pane الرسمي دون أي تعارض في WorkspaceMode
// =============================================================================
using System;
using Autodesk.AutoCAD.Windows;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public static class StatusBarModeIndicator
    {
        private static Pane _modePane;
        private static bool _isInitialized;

        public static WorkspaceMode CurrentMode
        {
            get { return WorkspaceModeManager.CurrentMode; }
        }

        public static void Initialize()
        {
            if (_isInitialized) return;
            try
            {
                var statusBar = AcadApp.StatusBar;
                if (statusBar == null) return;

                _modePane = new Pane
                {
                    Enabled = true,
                    Visible = true,
                    Style = PaneStyles.Normal,
                    Text = GetModeLabel(WorkspaceModeManager.CurrentMode),
                    ToolTipText = "MEP CAD Tool — انقر للتبديل بين وضع التصميم الاستشاري ووضع الشوب دروينج"
                };
                _modePane.MouseDown += OnPaneMouseDown;
                statusBar.Panes.Add(_modePane);

                WorkspaceModeManager.ModeChanged -= OnWorkspaceModeChanged;
                WorkspaceModeManager.ModeChanged += OnWorkspaceModeChanged;

                _isInitialized = true;
                UpdateDisplay();
            }
            catch { }
        }

        public static void Shutdown()
        {
            try
            {
                WorkspaceModeManager.ModeChanged -= OnWorkspaceModeChanged;
                if (_modePane != null && AcadApp.StatusBar != null)
                {
                    _modePane.MouseDown -= OnPaneMouseDown;
                    AcadApp.StatusBar.Panes.Remove(_modePane);
                    _modePane.Dispose();
                    _modePane = null;
                }
                _isInitialized = false;
            }
            catch { }
        }

        private static void OnPaneMouseDown(object sender, StatusBarMouseDownEventArgs e)
        {
            try
            {
                var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                doc?.SendStringToExecute("\x03\x03MEP_MODE_SWITCH ", true, false, true);
            }
            catch { }
        }

        private static void OnWorkspaceModeChanged(WorkspaceMode mode)
        {
            UpdateDisplay();
        }

        public static void SetDesignMode()
        {
            WorkspaceModeManager.SwitchToDesignMode();
            UpdateDisplay();
        }

        public static void SetShopDrawingMode()
        {
            WorkspaceModeManager.SwitchToShopDrawingMode();
            UpdateDisplay();
        }

        public static void UpdateDisplay()
        {
            try
            {
                if (_modePane == null) return;
                _modePane.Text = GetModeLabel(WorkspaceModeManager.CurrentMode);
                AcadApp.StatusBar?.Update();
            }
            catch { }
        }

        public static void Reset()
        {
            WorkspaceModeManager.ResetMode();
            UpdateDisplay();
        }

        private static string GetModeLabel(WorkspaceMode mode)
        {
            return mode == WorkspaceMode.DesignConsultant
                ? "MEP: DESIGN MODE"
                : "MEP: SHOP DRAWING";
        }
    }
}
