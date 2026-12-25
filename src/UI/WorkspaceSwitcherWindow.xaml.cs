// =============================================================================
//  WorkspaceSwitcherWindow.xaml.cs — Code-Behind لنافذة اختيار وضع العمل
// =============================================================================
using System;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public enum WorkspaceMode
    {
        DesignConsultant,
        ContractorShopDrawing
    }

    public partial class WorkspaceSwitcherWindow : Window
    {
        public WorkspaceMode SelectedMode { get; private set; }

        public WorkspaceSwitcherWindow()
        {
            InitializeComponent();
            SelectedMode = WorkspaceMode.DesignConsultant;
        }

        private void ModeButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized())
                {
                    MessageBox.Show("الرجاء تفعيل الرخصة أولاً", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string tag = (sender as System.Windows.Controls.Button)?.Tag as string;

                if (tag == "Design")
                {
                    SelectedMode = WorkspaceMode.DesignConsultant;
                    WorkspaceModeManager.SwitchToDesignMode();
                }
                else if (tag == "Shop")
                {
                    SelectedMode = WorkspaceMode.ContractorShopDrawing;
                    WorkspaceModeManager.SwitchToShopDrawingMode();
                }

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
