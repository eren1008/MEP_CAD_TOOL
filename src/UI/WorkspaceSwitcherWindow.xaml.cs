using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public partial class WorkspaceSwitcherWindow : Window
    {
        public WorkspaceMode SelectedMode { get; private set; } = WorkspaceModeManager.CurrentMode;

        public WorkspaceSwitcherWindow()
        {
            InitializeComponent();
            UpdateCurrentModeDisplay();
        }

        private void UpdateCurrentModeDisplay()
        {
            if (CurrentModeText == null) return;
            bool isDesign = WorkspaceModeManager.IsDesignMode();
            CurrentModeText.Text = isDesign
                ? "🏗️ وضع التصميم الاستشاري (DESIGN CONSULTANT MODE)"
                : "🔧 وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE)";
            CurrentModeText.Foreground = isDesign
                ? new SolidColorBrush(Color.FromRgb(0x89, 0xB4, 0xFA))
                : new SolidColorBrush(Color.FromRgb(0xA6, 0xE3, 0xA1));
        }

        private void DesignMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SelectedMode = WorkspaceMode.DesignConsultant;
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToDesignMode();
                UpdateCurrentModeDisplay();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم تفعيل وضع التصميم الاستشاري (DESIGN CONSULTANT MODE).");
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ في تبديل الوضع:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ShopDrawingMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SelectedMode = WorkspaceMode.ContractorShopDrawing;
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToShopDrawingMode();
                UpdateCurrentModeDisplay();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم تفعيل وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE) — تم إخفاء وحظر أوامر الأوتوماتيك.");
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ في تبديل الوضع:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }
    }
}
