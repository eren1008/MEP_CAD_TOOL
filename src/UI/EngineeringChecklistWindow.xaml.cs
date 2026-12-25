// =============================================================================
//  EngineeringChecklistWindow.xaml.cs — قائمة التدقيق الهندسي
// =============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HvacDuctPlugin.UI
{
    public partial class EngineeringChecklistWindow : Window
    {
        private readonly List<CheckBox> _checkBoxes = new List<CheckBox>();

        public EngineeringChecklistWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                LoadChecklistItems();
                UpdateProgress();
            };
        }

        private void LoadChecklistItems()
        {
            _checkBoxes.Clear();
            foreach (var cb in FindVisualChildren<CheckBox>(this))
            {
                _checkBoxes.Add(cb);
            }
        }

        private void CheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateProgress();
        }

        private void UpdateProgress()
        {
            if (ProgressText == null) return;
            if (_checkBoxes.Count == 0) LoadChecklistItems();

            int total = _checkBoxes.Count;
            int completed = _checkBoxes.Count(c => c.IsChecked == true);
            int pct = total > 0 ? (completed * 100 / total) : 0;
            ProgressText.Text = $"{completed} / {total} مكتمل ({pct}%)";
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            SetAllCheckboxes(true);
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            SetAllCheckboxes(false);
        }

        private void SetAllCheckboxes(bool isChecked)
        {
            if (_checkBoxes.Count == 0) LoadChecklistItems();
            foreach (var cb in _checkBoxes)
            {
                cb.IsChecked = isChecked;
            }
            UpdateProgress();
        }

        private void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_checkBoxes.Count == 0) LoadChecklistItems();
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string path = Path.Combine(desktop, $"Engineering_Checklist_{DateTime.Now:yyyyMMdd_HHmm}.csv");

                using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("Tag,Item,Status");
                    foreach (var cb in _checkBoxes)
                    {
                        string tag = cb.Tag != null ? cb.Tag.ToString() : "";
                        string text = cb.Content != null ? cb.Content.ToString().Replace("\"", "'") : "";
                        string status = cb.IsChecked == true ? "PASS" : "PENDING";
                        writer.WriteLine($"{tag},\"{text}\",{status}");
                    }
                }

                MessageBox.Show($"تم تصدير قائمة التدقيق بنجاح:\n{path}", "تصدير CSV", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ في التصدير:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
        {
            if (depObj == null) yield break;
            int count = VisualTreeHelper.GetChildrenCount(depObj);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(depObj, i);
                if (child is T typed)
                    yield return typed;

                foreach (T childOfChild in FindVisualChildren<T>(child))
                    yield return childOfChild;
            }
        }
    }

    public class CheckItem : INotifyPropertyChanged
    {
        public string Tag { get; set; }
        public string Text { get; set; }
        public string Category { get; set; }
        private bool _isChecked;

        public bool IsChecked
        {
            get { return _isChecked; }
            set { _isChecked = value; OnPropertyChanged("IsChecked"); }
        }

        public string Remarks { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
