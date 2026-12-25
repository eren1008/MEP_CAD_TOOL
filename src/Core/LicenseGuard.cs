// =============================================================================
//  LicenseGuard.cs — امتداد واجهة حارس الترخيص (Partial Class)
//  يكمّل LicenseGuard المعرّف في LicenseSystemEngine.cs بدون تكرار
// =============================================================================
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static partial class LicenseGuard
    {
        private static LicenseStatusResult _lastStatus;

        public static LicenseStatusResult GetCurrentStatus()
        {
            try
            {
                _lastStatus = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: true);
                return _lastStatus;
            }
            catch (Exception ex)
            {
                return new LicenseStatusResult
                {
                    IsValid = false,
                    IsActivated = false,
                    StatusMessage = $"خطأ في فحص الترخيص: {ex.Message}"
                };
            }
        }

        public static LicenseStatusResult LastStatus
        {
            get { return _lastStatus; }
        }

        public static bool IsLicenseExpiringSoon()
        {
            try
            {
                var status = GetCurrentStatus();
                return status != null && status.IsValid && status.Remaining.TotalDays > 0 && status.Remaining.TotalDays <= 14;
            }
            catch
            {
                return false;
            }
        }

        public static void ShowLicenseWarningIfNeeded()
        {
            try
            {
                if (!IsLicenseExpiringSoon()) return;

                var status = GetCurrentStatus();
                int daysLeft = Math.Max(1, (int)Math.Ceiling(status.Remaining.TotalDays));

                var win = new Window
                {
                    Title = "تنبيه — MEP FLOW BIM",
                    Width = 420,
                    Height = 200,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.NoResize,
                    Background = new SolidColorBrush(Color.FromRgb(28, 32, 38)),
                    Foreground = Brushes.White
                };

                var panel = new StackPanel { Margin = new Thickness(20) };
                panel.Children.Add(new TextBlock
                {
                    Text = "⚠️ تنبيه: الرخصة تنتهي قريباً",
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(255, 200, 60)),
                    Margin = new Thickness(0, 0, 0, 8)
                });
                panel.Children.Add(new TextBlock
                {
                    Text = $"متبقي {daysLeft} يوم على انتهاء الرخصة الحالية.",
                    FontSize = 13,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 16)
                });

                var btnRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right
                };

                var btnRenew = new Button
                {
                    Content = "تجديد الآن",
                    Width = 130,
                    Height = 32,
                    Background = new SolidColorBrush(Color.FromRgb(30, 117, 184)),
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontWeight = FontWeights.Bold
                };
                btnRenew.Click += (s, e) => { win.Close(); EnsureAuthorized(forceOpenDialog: true); };

                var btnDismiss = new Button
                {
                    Content = "إغلاق",
                    Width = 90,
                    Height = 32,
                    Background = new SolidColorBrush(Color.FromRgb(60, 68, 80)),
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(8, 0, 0, 0)
                };
                btnDismiss.Click += (s, e) => win.Close();

                btnRow.Children.Add(btnRenew);
                btnRow.Children.Add(btnDismiss);
                panel.Children.Add(btnRow);
                win.Content = panel;
                AcadApp.ShowModalWindow(win);
            }
            catch { }
        }
    }
}
