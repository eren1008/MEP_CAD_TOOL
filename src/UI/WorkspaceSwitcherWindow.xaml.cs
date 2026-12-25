// =============================================================================
//  WorkspaceSwitcherWindow.xaml.cs — نافذة اختيار وضع العمل
// =============================================================================
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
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
                if (!WorkspaceModeManager.SwitchToDesignMode()) return;

                UpdateCurrentModeDisplay();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم تفعيل وضع التصميم الاستشاري (DESIGN CONSULTANT MODE).");

                DialogResult = true;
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
                if (!WorkspaceModeManager.SwitchToShopDrawingMode()) return;

                UpdateCurrentModeDisplay();
                StatusBarModeIndicator.UpdateDisplay();
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    "\n[MEP] ✅ تم تفعيل وضع الشوب دروينج التنفيذي (CONTRACTOR SHOP DRAWING MODE) — تم إخفاء وحظر جميع أوامر التوليد الأوتوماتيكي.");

                DialogResult = true;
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
