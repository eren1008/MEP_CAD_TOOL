// =============================================================================
//  EngineeringChecklistWindow.xaml.cs — Code-Behind
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.UI
{
    public partial class EngineeringChecklistWindow : Window
    {
        public EngineeringChecklistWindow()
        {
            InitializeComponent();
        }

        private void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string filePath = Path.Combine(desktop, "EngineeringChecklist.csv");

                using (StreamWriter sw = new StreamWriter(filePath, false))
                {
                    sw.WriteLine("Item,Status,Notes");
                    sw.WriteLine("NFPA 13 Sprinkler Spacing,,");
                    sw.WriteLine("Hydraulic Network,,");
                    sw.WriteLine("Cold Soldering,,");
                    sw.WriteLine("HVAC CFM Load,,");
                    sw.WriteLine("Duct Sizing Equal Friction,,");
                    sw.WriteLine("VCD/FSD Installation,,");
                    sw.WriteLine("Occupant Load Calculation,,");
                    sw.WriteLine("Egress Paths,,");
                    sw.WriteLine("Fire Rated Walls,,");
                    sw.WriteLine("Fire Alarm Detectors,,");
                    sw.WriteLine("Loop Addressing,,");
                }

                MessageBox.Show("تم تصدير القائمة إلى:\n" + filePath, "نجاح",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ في التصدير: {ex.Message}", "خطأ",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
