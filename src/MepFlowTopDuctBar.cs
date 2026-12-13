using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfWindow = System.Windows.Window;

namespace HvacDuctPlugin
{
    internal static class NativeAcadWin32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);
    }

    public enum TopBarMode
    {
        Hidden = 0,
        SelectedDuct = 1,
        DrawingDuct = 2,
        EditReducer = 3
    }

    public class PendingDrawSizeUpdate
    {
        public double NewWidthMm { get; set; }
        public double NewHeightMm { get; set; }
        public double NewBopMm { get; set; }
        public bool BopChanged { get; set; }
        public ReducerPlanAlign PlanAlign { get; set; } = ReducerPlanAlign.Concentric;
        public ReducerSectionAlign SectionAlign { get; set; } = ReducerSectionAlign.StraightBottom;
    }

    /// <summary>
    /// الشريط العلوي الحي (Top Duct & Reducer Bar) يظهر أعلى مساحة الرسم في أوتوكاد:
    /// - عند اختيار صاج: يعرض مقاسه ومنسوبه مع قابلية التعديل المباشر
    /// - أثناء رسم الصاج: يظهر دائماً وعند تغيير المقاس فيه يسلب الصاج تلقائياً ويكمل بالمقاس الجديد
    /// - عند الضغط بزر يمين على المسلوب بعد تحديده: يفتح تابة تعديل المسلوب في الأعلى
    /// </summary>
    public class MepTopDuctBarWindow : WpfWindow
    {
        private readonly TextBlock _lblModeBadge;
        private readonly StackPanel _ductPanel;
        private readonly StackPanel _reducerPanel;

        // Duct controls (Selection + Drawing)
        private readonly TextBlock _lblSys;
        private readonly ComboBox _cmbW;
        private readonly TextBlock _lblX;
        private readonly ComboBox _cmbH;
        private readonly TextBox _txtBod;
        private readonly TextBlock _lblSmacna;
        private readonly StackPanel _autoRedAlignWrap;
        private readonly ComboBox _cmbAutoPlanAlign;
        private readonly ComboBox _cmbAutoSecAlign;

        // Reducer controls (Right-Click -> Reducer Tab)
        private readonly ComboBox _cmbRedOldW;
        private readonly ComboBox _cmbRedOldH;
        private readonly ComboBox _cmbRedNewW;
        private readonly ComboBox _cmbRedNewH;
        private readonly ComboBox _cmbRedPlan;
        private readonly ComboBox _cmbRedSec;

        private bool _updating;
        private bool _userDragged;
        private double _origBodMm = 3200.0;
        public bool AllowClose { get; set; }
        public TopBarMode CurrentMode { get; private set; } = TopBarMode.Hidden;

        public event Action<double, double, double, bool, ReducerPlanAlign, ReducerSectionAlign> DuctValuesCommitted;
        public event Action<double, double, double, double, ReducerPlanAlign, ReducerSectionAlign> ReducerValuesCommitted;

        private static readonly string[] StdSizes =
        {
            "150", "200", "250", "300", "350", "400", "450", "500",
            "550", "600", "700", "800", "900", "1000", "1200", "1400"
        };

        public MepTopDuctBarWindow()
        {
            Title = "MEP FLOW — Live Duct Bar";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            AllowsTransparency = false;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 25, 33));
            Foreground = WpfBrushes.White;

            Closing += (s, e) =>
            {
                if (!AllowClose)
                {
                    e.Cancel = true;
                    Hide();
                }
            };

            var outer = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 28, 37)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(54, 148, 220)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5)
            };

            var mainRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var dragGrip = new TextBlock
            {
                Text = "⋮⋮",
                FontSize = 13,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(130, 148, 170)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
                Cursor = Cursors.SizeAll,
                ToolTip = "Drag bar position"
            };
            dragGrip.MouseLeftButtonDown += (s, e) =>
            {
                try { _userDragged = true; DragMove(); } catch { }
            };
            mainRow.Children.Add(dragGrip);

            _lblModeBadge = new TextBlock
            {
                Text = "DUCT",
                FontSize = 11.2,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 220, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            mainRow.Children.Add(_lblModeBadge);

            // ---------------- 1. شريط الصاج (تحديد + رسم حي) ----------------
            _ductPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _lblSys = new TextBlock
            {
                Text = "SA",
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 232, 245)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _ductPanel.Children.Add(_lblSys);

            _ductPanel.Children.Add(MakeLbl("W:"));
            _cmbW = MakeSizeCombo("500", OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbW);

            _lblX = MakeLbl("× H:");
            _ductPanel.Children.Add(_lblX);
            _cmbH = MakeSizeCombo("300", OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbH);

            _ductPanel.Children.Add(MakeLbl("BOD:"));
            _txtBod = MakeNumBox("3200", 58, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_txtBod);

            _lblSmacna = new TextBlock
            {
                Text = "GA24",
                FontSize = 10.8,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 235, 170)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 4, 0)
            };
            _ductPanel.Children.Add(_lblSmacna);

            // خيار اتجاه المسلوب التلقائي أثناء الرسم
            _autoRedAlignWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            _autoRedAlignWrap.Children.Add(MakeLbl("Reducer:"));
            _cmbAutoPlanAlign = MakeFixedCombo(new[] { "Concentric", "Straight L", "Straight R" }, 0, 88);
            _cmbAutoSecAlign = MakeFixedCombo(new[] { "Top", "Center", "Bottom" }, 2, 68);
            _autoRedAlignWrap.Children.Add(_cmbAutoPlanAlign);
            _autoRedAlignWrap.Children.Add(_cmbAutoSecAlign);
            _ductPanel.Children.Add(_autoRedAlignWrap);

            var btnApplyDuct = MakeActionBtn("Apply", OnDuctCommitTriggered);
            _ductPanel.Children.Add(btnApplyDuct);
            mainRow.Children.Add(_ductPanel);

            // ---------------- 2. شريط تعديل المسلوب (Reducer Tab) ----------------
            _reducerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = System.Windows.Visibility.Collapsed
            };

            _reducerPanel.Children.Add(MakeLbl("From W:"));
            _cmbRedOldW = MakeSizeCombo("500", OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedOldW);

            _reducerPanel.Children.Add(MakeLbl("×H:"));
            _cmbRedOldH = MakeSizeCombo("300", OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedOldH);

            _reducerPanel.Children.Add(MakeLbl("→ To W:"));
            _cmbRedNewW = MakeSizeCombo("400", OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewW);

            _reducerPanel.Children.Add(MakeLbl("×H:"));
            _cmbRedNewH = MakeSizeCombo("300", OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewH);

            _reducerPanel.Children.Add(MakeLbl("Plan:"));
            _cmbRedPlan = MakeFixedCombo(new[] { "Concentric", "Straight L", "Straight R" }, 0, 86);
            _cmbRedPlan.SelectionChanged += (s, e) => { if (!_updating) OnReducerCommitTriggered(); };
            _reducerPanel.Children.Add(_cmbRedPlan);

            _reducerPanel.Children.Add(MakeLbl("Sec:"));
            _cmbRedSec = MakeFixedCombo(new[] { "Top", "Center", "Bottom" }, 2, 68);
            _cmbRedSec.SelectionChanged += (s, e) => { if (!_updating) OnReducerCommitTriggered(); };
            _reducerPanel.Children.Add(_cmbRedSec);

            var btnApplyRed = MakeActionBtn("Update", OnReducerCommitTriggered);
            _reducerPanel.Children.Add(btnApplyRed);
            mainRow.Children.Add(_reducerPanel);

            // زر إغلاق صغير
            var btnClose = new Button
            {
                Content = "✕",
                Width = 22,
                Height = 22,
                Margin = new Thickness(8, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(45, 52, 64)),
                Foreground = WpfBrushes.LightGray,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btnClose.Click += (s, e) =>
            {
                Hide();
                FocusAutoCad();
            };
            mainRow.Children.Add(btnClose);

            outer.Child = mainRow;
            Content = outer;
        }

        public void ShowForSelectedDuct(string prefix, double wMm, double hMm, double bodMm, bool isRound, int selCount)
        {
            _updating = true;
            try
            {
                CurrentMode = TopBarMode.SelectedDuct;
                _origBodMm = bodMm;
                _lblModeBadge.Text = selCount > 1 ? $"DUCTS ({selCount})" : "SELECTED DUCT";
                _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 220, 255));
                _lblSys.Text = prefix ?? "SA";
                _cmbW.Text = wMm.ToString("0", CultureInfo.InvariantCulture);
                _cmbH.Text = hMm.ToString("0", CultureInfo.InvariantCulture);
                _lblX.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.IsEnabled = !isRound;
                _txtBod.Text = bodMm.ToString("0", CultureInfo.InvariantCulture);
                UpdateSmacnaBadge(wMm, hMm, isRound);
                _autoRedAlignWrap.Visibility = System.Windows.Visibility.Collapsed;
                _ductPanel.Visibility = System.Windows.Visibility.Visible;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }

            EnsureVisibleAtTopCenter();
        }

        public void ShowForDrawingDuct(string prefix, double wMm, double hMm, double bodMm, bool isRound)
        {
            _updating = true;
            try
            {
                CurrentMode = TopBarMode.DrawingDuct;
                _origBodMm = bodMm;
                _lblModeBadge.Text = "DRAW DUCT (AUTO-REDUCER)";
                _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175));
                _lblSys.Text = prefix ?? "SA";
                _cmbW.Text = wMm.ToString("0", CultureInfo.InvariantCulture);
                _cmbH.Text = hMm.ToString("0", CultureInfo.InvariantCulture);
                _lblX.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.IsEnabled = !isRound;
                _txtBod.Text = bodMm.ToString("0", CultureInfo.InvariantCulture);
                UpdateSmacnaBadge(wMm, hMm, isRound);
                _autoRedAlignWrap.Visibility = System.Windows.Visibility.Visible;
                _ductPanel.Visibility = System.Windows.Visibility.Visible;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }

            EnsureVisibleAtTopCenter();
        }

        public void ShowForReducerEdit(double oldW, double oldH, double newW, double newH, int planAlign, int secAlign)
        {
            _updating = true;
            try
            {
                CurrentMode = TopBarMode.EditReducer;
                _lblModeBadge.Text = "REDUCER (المسلوب)";
                _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 110));
                _cmbRedOldW.Text = oldW.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedOldH.Text = oldH.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedNewW.Text = newW.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedNewH.Text = newH.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedPlan.SelectedIndex = Math.Max(0, Math.Min(2, planAlign));
                _cmbRedSec.SelectedIndex = Math.Max(0, Math.Min(2, secAlign));
                _ductPanel.Visibility = System.Windows.Visibility.Collapsed;
                _reducerPanel.Visibility = System.Windows.Visibility.Visible;
            }
            finally { _updating = false; }

            EnsureVisibleAtTopCenter();
        }

        public void HideBar()
        {
            CurrentMode = TopBarMode.Hidden;
            if (IsVisible) Hide();
        }

        private void UpdateSmacnaBadge(double wMm, double hMm, bool isRound)
        {
            var cfg = MepFlowSettings.Current;
            var sm = SmacnaGaugeCalculator.Calculate(
                wMm, hMm, isRound ? MepDuctShape.Round : MepDuctShape.Rectangular,
                cfg.DuctPressureClass, cfg.DuctMaterial);
            _lblSmacna.Text = $"GA{sm.GaugeNumber}";
        }

        public void EnsureVisibleAtTopCenter()
        {
            try
            {
                IntPtr acadHwnd = AcadApp.MainWindow.Handle;
                var helper = new WindowInteropHelper(this);
                if (helper.Owner == IntPtr.Zero && acadHwnd != IntPtr.Zero)
                    helper.Owner = acadHwnd;

                if (!IsVisible) Show();
                UpdateLayout();

                if (!_userDragged && acadHwnd != IntPtr.Zero && NativeAcadWin32.GetWindowRect(acadHwnd, out NativeAcadWin32.RECT rc))
                {
                    double scaleX = 1.0, scaleY = 1.0;
                    var src = PresentationSource.FromVisual(this);
                    if (src?.CompositionTarget != null)
                    {
                        scaleX = src.CompositionTarget.TransformFromDevice.M11;
                        scaleY = src.CompositionTarget.TransformFromDevice.M22;
                    }

                    double acadLeft = rc.Left * scaleX;
                    double acadTop = rc.Top * scaleY;
                    double acadW = (rc.Right - rc.Left) * scaleX;
                    double myW = ActualWidth > 20 ? ActualWidth : 540;

                    Left = acadLeft + Math.Max(16, (acadW - myW) * 0.5);
                    Top = acadTop + 148;
                }
            }
            catch { }
        }

        private void OnDuctCommitTriggered()
        {
            if (_updating) return;
            double w = ParsePos(_cmbW.Text, 500.0);
            double h = _cmbH.IsEnabled ? ParsePos(_cmbH.Text, 300.0) : w;
            double bod = ParseAny(_txtBod.Text, _origBodMm);
            bool bodChanged = Math.Abs(bod - _origBodMm) > 0.5;
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbAutoPlanAlign.SelectedIndex);
            var sAlign = (ReducerSectionAlign)Math.Max(0, _cmbAutoSecAlign.SelectedIndex);

            UpdateSmacnaBadge(w, h, !_cmbH.IsEnabled);
            DuctValuesCommitted?.Invoke(w, h, bod, bodChanged, pAlign, sAlign);
            _origBodMm = bod;
            FocusAutoCad();
        }

        private void OnReducerCommitTriggered()
        {
            if (_updating) return;
            double oldW = ParsePos(_cmbRedOldW.Text, 500.0);
            double oldH = ParsePos(_cmbRedOldH.Text, 300.0);
            double newW = ParsePos(_cmbRedNewW.Text, 400.0);
            double newH = ParsePos(_cmbRedNewH.Text, 300.0);
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbRedPlan.SelectedIndex);
            var sAlign = (ReducerSectionAlign)Math.Max(0, _cmbRedSec.SelectedIndex);

            ReducerValuesCommitted?.Invoke(oldW, oldH, newW, newH, pAlign, sAlign);
            FocusAutoCad();
        }

        private static void FocusAutoCad()
        {
            try
            {
                IntPtr h = AcadApp.MainWindow.Handle;
                if (h != IntPtr.Zero)
                {
                    NativeAcadWin32.SetForegroundWindow(h);
                    NativeAcadWin32.SetFocus(h);
                }
            }
            catch { }
        }

        private TextBlock MakeLbl(string text) => new TextBlock
        {
            Text = text,
            FontSize = 11.2,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 200, 218)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 3, 0)
        };

        private ComboBox MakeSizeCombo(string initial, Action onCommit)
        {
            var cb = new ComboBox
            {
                Width = 66,
                Height = 23,
                FontSize = 11.2,
                IsEditable = true,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            foreach (var s in StdSizes) cb.Items.Add(s);
            cb.Text = initial;
            cb.DropDownClosed += (s, e) => { if (!_updating) onCommit(); };
            cb.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && !_updating)
                {
                    e.Handled = true;
                    onCommit();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    FocusAutoCad();
                }
            };
            return cb;
        }

        private ComboBox MakeFixedCombo(string[] items, int sel, double w)
        {
            var cb = new ComboBox { Width = w, Height = 23, FontSize = 11.0, Margin = new Thickness(0, 0, 4, 0) };
            foreach (var it in items) cb.Items.Add(it);
            cb.SelectedIndex = sel;
            return cb;
        }

        private TextBox MakeNumBox(string initial, double w, Action onCommit)
        {
            var tb = new TextBox
            {
                Text = initial,
                Width = w,
                Height = 23,
                FontSize = 11.2,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(4, 0, 4, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 44, 56)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 88, 108))
            };
            tb.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && !_updating)
                {
                    e.Handled = true;
                    onCommit();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    FocusAutoCad();
                }
            };
            return tb;
        }

        private Button MakeActionBtn(string caption, Action onClick)
        {
            var b = new Button
            {
                Content = caption,
                Height = 23,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                Foreground = WpfBrushes.White,
                FontSize = 11.2,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 100.0 && v <= 4000.0) ? v : fb;
        private static double ParseAny(string t, double fb) =>
            double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fb;
    }

    /// <summary>
    /// مدير الشريط العلوي (Selection Listener + Live Drawing Mode + Reducer Editor)
    /// </summary>
    public static class MepTopDuctBarManager
    {
        private static MepTopDuctBarWindow _bar;
        private static readonly HashSet<Document> _hookedDocs = new HashSet<Document>();
        private static bool _registered;

        private static List<ObjectId> _selectedDuctIds = new List<ObjectId>();
        private static ObjectId _selectedReducerId = ObjectId.Null;
        private static bool _isDrawingMode;
        private static PendingDrawSizeUpdate _pendingDrawUpdate;

        public static void Register()
        {
            if (_registered) return;
            try
            {
                AttachToDoc(AcadApp.DocumentManager.MdiActiveDocument);
                AcadApp.DocumentManager.DocumentCreated += OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated += OnDocActivated;
                _registered = true;
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_registered) return;
            try
            {
                AcadApp.DocumentManager.DocumentCreated -= OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated -= OnDocActivated;
                foreach (var d in _hookedDocs.ToList())
                {
                    try { d.ImpliedSelectionChanged -= OnImpliedSelectionChanged; } catch { }
                }
                _hookedDocs.Clear();
                if (_bar != null)
                {
                    _bar.AllowClose = true;
                    _bar.Close();
                    _bar = null;
                }
                _registered = false;
            }
            catch { }
        }

        private static MepTopDuctBarWindow EnsureBar()
        {
            if (_bar == null)
            {
                _bar = new MepTopDuctBarWindow();
                _bar.DuctValuesCommitted += OnDuctValuesCommitted;
                _bar.ReducerValuesCommitted += OnReducerValuesCommitted;
            }
            return _bar;
        }

        private static void OnDocCreated(object sender, DocumentCollectionEventArgs e) => AttachToDoc(e?.Document);
        private static void OnDocActivated(object sender, DocumentCollectionEventArgs e)
        {
            AttachToDoc(e?.Document);
            if (!_isDrawingMode) _bar?.HideBar();
        }

        private static void AttachToDoc(Document doc)
        {
            if (doc == null || _hookedDocs.Contains(doc)) return;
            try
            {
                doc.ImpliedSelectionChanged += OnImpliedSelectionChanged;
                _hookedDocs.Add(doc);
            }
            catch { }
        }

        private static void OnImpliedSelectionChanged(object sender, EventArgs e)
        {
            if (_isDrawingMode) return;
            RefreshFromSelection(sender as Document ?? AcadApp.DocumentManager.MdiActiveDocument);
        }

        public static void RefreshFromSelection(Document doc)
        {
            if (_isDrawingMode || doc == null) return;
            try
            {
                if (!string.IsNullOrEmpty(doc.CommandInProgress)) return;

                PromptSelectionResult sel = doc.Editor.SelectImplied();
                if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0)
                {
                    _selectedDuctIds.Clear();
                    _selectedReducerId = ObjectId.Null;
                    _bar?.HideBar();
                    return;
                }

                // عرض الشريط العلوي عند اختيار صاج ذكي (أما المسلوب فيُفتح شريطه عند الضغط بزر يمين بعد تحديده)
                var ductIds = new List<ObjectId>();
                SmartMepDef firstDuct = null;

                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in sel.Value.GetObjectIds())
                    {
                        if (oid.IsNull || oid.IsErased) continue;
                        if (tr.GetObject(oid, OpenMode.ForRead) is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef sd))
                        {
                            if (sd.IsStraightDuct)
                            {
                                ductIds.Add(oid);
                                if (firstDuct == null) firstDuct = sd;
                            }
                        }
                    }
                    tr.Commit();
                }

                if (ductIds.Count > 0 && firstDuct != null)
                {
                    _selectedDuctIds = ductIds;
                    _selectedReducerId = ObjectId.Null;
                    EnsureBar().ShowForSelectedDuct(firstDuct.Prefix, firstDuct.WidthMm, firstDuct.HeightMm, firstDuct.StartZBottomMm, firstDuct.Shape == "ROUND", ductIds.Count);
                    return;
                }

                _selectedDuctIds.Clear();
                if (_bar != null && _bar.CurrentMode == TopBarMode.SelectedDuct)
                    _bar.HideBar();
            }
            catch { }
        }

        // ---------------- وضع الرسم الحي (Drawing Mode + Auto-Reducer) ----------------
        public static void BeginDrawingMode(string prefix, double wMm, double hMm, double bodMm, MepDuctShape shape)
        {
            _isDrawingMode = true;
            _pendingDrawUpdate = null;
            EnsureBar().ShowForDrawingDuct(prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void UpdateDrawingBarValues(string prefix, double wMm, double hMm, double bodMm, MepDuctShape shape)
        {
            if (!_isDrawingMode) return;
            EnsureBar().ShowForDrawingDuct(prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void EndDrawingMode()
        {
            _isDrawingMode = false;
            _pendingDrawUpdate = null;
            _bar?.HideBar();
        }

        public static bool TryConsumePendingDrawChange(out PendingDrawSizeUpdate update)
        {
            update = _pendingDrawUpdate;
            _pendingDrawUpdate = null;
            return update != null;
        }

        // ---------------- فتح شريط تعديل المسلوب (من الكليك يمين على المسلوب بعد تحديده) ----------------
        public static void OpenReducerEditorBar(Database db, ObjectId reducerId)
        {
            if (reducerId.IsNull || reducerId.IsErased) return;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (tr.GetObject(reducerId, OpenMode.ForRead) is BlockReference br
                    && SmartMepDef.TryRead(br, out SmartMepDef sd)
                    && sd.Kind == "DUCT_REDUCER")
                {
                    sd.TryParseDuctReducerParams(out double oldW, out double oldH, out double newW, out double newH, out int planAlign);
                    int secAlign = 2;
                    if (Math.Abs(sd.EndZBottomMm - sd.StartZBottomMm) > 1.0)
                        secAlign = Math.Abs((sd.EndZBottomMm + newH) - (sd.StartZBottomMm + oldH)) < 2.0 ? 0 : 1;

                    _selectedDuctIds.Clear();
                    _selectedReducerId = reducerId;
                    EnsureBar().ShowForReducerEdit(oldW, oldH, newW, newH, planAlign, secAlign);
                }
                tr.Commit();
            }
        }

        // ---------------- معالجة التعديل القادم من الشريط العلوي ----------------
        private static void OnDuctValuesCommitted(
            double newW, double newH, double newBod, bool bodChanged, ReducerPlanAlign planAlign, ReducerSectionAlign secAlign)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            if (_isDrawingMode)
            {
                _pendingDrawUpdate = new PendingDrawSizeUpdate
                {
                    NewWidthMm = newW,
                    NewHeightMm = newH,
                    NewBopMm = newBod,
                    BopChanged = bodChanged,
                    PlanAlign = planAlign,
                    SectionAlign = secAlign
                };
                doc.SendStringToExecute("TopSize ", true, false, false);
                return;
            }

            if (_selectedDuctIds.Count == 0) return;

            try
            {
                double sc = MepFlowSettings.Current.MmToDrawing;
                var validIds = new List<ObjectId>();

                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in _selectedDuctIds)
                    {
                        if (oid.IsNull || oid.IsErased) continue;
                        if (tr.GetObject(oid, OpenMode.ForWrite) is BlockReference br
                            && SmartMepDef.TryRead(br, out SmartMepDef def)
                            && def.IsStraightDuct)
                        {
                            double oldW = def.WidthMm;
                            Point3d oldS = def.GetWorldStart(br);
                            Point3d oldE = def.GetWorldEnd(br);

                            def.WidthMm = newW;
                            def.HeightMm = def.Shape == "ROUND" ? newW : newH;
                            def.StartZBottomMm = newBod;
                            def.EndZBottomMm = newBod;

                            var sm = SmacnaGaugeCalculator.Calculate(
                                def.WidthMm, def.HeightMm,
                                def.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular,
                                MepFlowSettings.Current.DuctPressureClass, def.Material);
                            def.Spec = $"GA{sm.GaugeNumber}";

                            SmartMepBlockFactory.RebuildSmartBlock(tr, doc.Database, br, def, br.Position, br.Rotation, sc);

                            if (Math.Abs(newW - oldW) > 0.5)
                                UpdateAdjacentElbowsAndDampers(tr, doc.Database, oid, oldS, oldE, oldW, newW, def.Spec, sc);

                            validIds.Add(oid);
                        }
                    }
                    tr.Commit();
                }

                if (validIds.Count > 0)
                {
                    doc.Editor.SetImpliedSelection(validIds.ToArray());
                    doc.Editor.UpdateScreen();
                }
            }
            catch { }
        }

        private static void OnReducerValuesCommitted(
            double oldW, double oldH, double newW, double newH, ReducerPlanAlign planAlign, ReducerSectionAlign secAlign)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || _selectedReducerId.IsNull || _selectedReducerId.IsErased) return;

            try
            {
                double sc = MepFlowSettings.Current.MmToDrawing;
                var cfg = MepFlowSettings.Current;

                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    if (tr.GetObject(_selectedReducerId, OpenMode.ForWrite) is BlockReference br
                        && SmartMepDef.TryRead(br, out SmartMepDef def)
                        && def.Kind == "DUCT_REDUCER")
                    {
                        def.TryParseDuctReducerParams(out _, out _, out double prevOutW, out _, out _);
                        Point3d oldOutPt = def.GetWorldEnd(br);
                        Vector3d dir = def.GetWorldDir(br);

                        double oldZ = def.StartZBottomMm;
                        double newZ = oldZ;
                        if (secAlign == ReducerSectionAlign.StraightTop) newZ = oldZ + (oldH - newH);
                        else if (secAlign == ReducerSectionAlign.Concentric) newZ = oldZ + (oldH - newH) * 0.5;

                        double redLenMm = Math.Max(300.0, Math.Max(Math.Abs(oldW - newW), Math.Abs(oldH - newH)) * 1.5);
                        def.WidthMm = Math.Max(oldW, newW);
                        def.HeightMm = Math.Max(oldH, newH);
                        def.LengthDrw = redLenMm * sc;
                        def.EndZBottomMm = newZ;
                        def.ExtraData = string.Format(
                            CultureInfo.InvariantCulture,
                            "{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}",
                            oldW, oldH, newW, newH, (int)planAlign);

                        SmartMepBlockFactory.RebuildSmartBlock(tr, doc.Database, br, def, br.Position, br.Rotation, sc);
                        Point3d newOutPt = def.GetWorldEnd(br);

                        // تحديث الصاج المتصل مباشرة بمخرج المسلوب تلقائياً (المقاس والطول والمنسوب)
                        double joinTol = Math.Max(65.0 * sc, (prevOutW * 0.5) * sc * 0.35);
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead);
                        foreach (ObjectId oid in space)
                        {
                            if (oid.IsNull || oid.IsErased || oid == _selectedReducerId) continue;
                            if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference dbr)) continue;
                            if (!SmartMepDef.TryRead(dbr, out SmartMepDef ddef) || !ddef.IsStraightDuct) continue;

                            Point3d ds = ddef.GetWorldStart(dbr);
                            Point3d de = ddef.GetWorldEnd(dbr);
                            if (ds.DistanceTo(oldOutPt) <= joinTol)
                            {
                                double dLen = Math.Max(60.0 * sc, newOutPt.DistanceTo(de));
                                ddef.WidthMm = newW;
                                ddef.HeightMm = ddef.Shape == "ROUND" ? newW : newH;
                                ddef.LengthDrw = dLen;
                                ddef.StartZBottomMm = newZ;
                                ddef.EndZBottomMm = newZ;
                                var sm = SmacnaGaugeCalculator.Calculate(
                                    ddef.WidthMm, ddef.HeightMm,
                                    ddef.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular,
                                    cfg.DuctPressureClass, ddef.Material);
                                ddef.Spec = $"GA{sm.GaugeNumber}";
                                SmartMepBlockFactory.RebuildSmartBlock(tr, doc.Database, dbr, ddef, newOutPt, Math.Atan2(dir.Y, dir.X), sc);
                                break;
                            }
                        }
                    }
                    tr.Commit();
                }

                doc.Editor.SetImpliedSelection(new[] { _selectedReducerId });
                doc.Editor.UpdateScreen();
            }
            catch { }
        }

        private static void UpdateAdjacentElbowsAndDampers(
            Transaction tr, Database db, ObjectId ductId,
            Point3d s, Point3d e, double oldW, double newW, string newSpec, double sc)
        {
            double joinTol = Math.Max(65.0 * sc, (oldW * 0.5) * sc * 0.35);
            double oldLen = s.DistanceTo(e);
            Vector3d dir = oldLen > 1e-3 ? (e - s).GetNormal() : Vector3d.XAxis;
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double halfW = (oldW * 0.5) * sc;
            double ratio = oldW > 10.0 ? (newW / oldW) : 1.0;

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == ductId) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;

                if (SmartMepDef.TryRead(obr, out SmartMepDef odef))
                {
                    if (odef.Kind == "DUCT_ELBOW" && Math.Abs(odef.WidthMm - oldW) <= 1.0)
                    {
                        Point3d os = odef.GetWorldStart(obr);
                        Point3d oe = odef.GetWorldEnd(obr);
                        if (os.DistanceTo(s) <= joinTol || os.DistanceTo(e) <= joinTol
                            || oe.DistanceTo(s) <= joinTol || oe.DistanceTo(e) <= joinTol)
                        {
                            odef.WidthMm = newW;
                            odef.Spec = newSpec;
                            SmartMepBlockFactory.RebuildSmartBlock(tr, db, obr, odef, obr.Position, obr.Rotation, sc);
                        }
                    }
                    continue;
                }

                using (var rbAcc = obr.GetXDataForApplication(AccessoryXDataHelper.AppName))
                {
                    if (rbAcc == null) continue;
                }
                Point3d bp = new Point3d(obr.Position.X, obr.Position.Y, 0.0);
                double t = (bp - s).DotProduct(dir);
                double lat = Math.Abs((bp - s).DotProduct(perp));
                if (t >= -120.0 * sc && t <= oldLen + 120.0 * sc && lat <= halfW + 140.0 * sc)
                {
                    obr.UpgradeOpen();
                    obr.ScaleFactors = new Scale3d(obr.ScaleFactors.X, obr.ScaleFactors.Y * ratio, obr.ScaleFactors.Z);
                    obr.RecordGraphicsModified(true);
                }
            }
        }
    }

    /// <summary>
    /// أوامر شريط تعديل المسلوب والإكمال من المسلوب (تعمل من الكليك يمين على المسلوب)
    /// </summary>
    public class MepFlowTopBarCommands
    {
        [CommandMethod("MEPFLOW_EDIT_REDUCER_BAR", CommandFlags.UsePickSet)]
        public void OpenReducerTopBarCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ObjectId redId = FindImpliedOrPickReducer(db, ed);
            if (!redId.IsNull)
                MepTopDuctBarManager.OpenReducerEditorBar(db, redId);
        }

        [CommandMethod("MEPFLOW_CONTINUE_FROM_REDUCER", CommandFlags.UsePickSet)]
        public void ContinueDuctFromReducerCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ObjectId redId = FindImpliedOrPickReducer(db, ed);
            if (redId.IsNull) return;

            SmartMepDef sd = null;
            Point3d exitPt = Point3d.Origin;
            Vector3d outDir = Vector3d.XAxis;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (tr.GetObject(redId, OpenMode.ForRead) is BlockReference br && SmartMepDef.TryRead(br, out sd) && sd.Kind == "DUCT_REDUCER")
                {
                    exitPt = sd.GetWorldEnd(br);
                    outDir = sd.GetWorldDir(br);
                }
                tr.Commit();
            }
            if (sd == null) return;

            sd.TryParseDuctReducerParams(out _, out _, out double newW, out double newH, out _);
            var cfg = MepFlowSettings.Current;
            var sys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, sd.SystemName, StringComparison.OrdinalIgnoreCase)) ?? cfg.GetActiveDuctSystem();
            var shape = sd.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular;

            MepFlowDuctPipeCommands.RunSmartDuctRoutingLoop(
                doc, db, ed,
                exitPt, outDir, hasInitialPrev: true, initialPrevRef: null,
                newW, newH, sd.EndZBottomMm, cfg.DuctInsulEnabled, sys, shape);
        }

        private static ObjectId FindImpliedOrPickReducer(Database db, Editor ed)
        {
            PromptSelectionResult implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in implied.Value.GetObjectIds())
                    {
                        if (tr.GetObject(oid, OpenMode.ForRead) is BlockReference br
                            && SmartMepDef.TryRead(br, out SmartMepDef sd) && sd.Kind == "DUCT_REDUCER")
                        {
                            tr.Commit();
                            return oid;
                        }
                    }
                    tr.Commit();
                }
            }

            var peo = new PromptEntityOptions("\nSelect Duct Reducer (اختر المسلوب): ");
            peo.AddAllowedClass(typeof(BlockReference), true);
            PromptEntityResult per = ed.GetEntity(peo);
            return per.Status == PromptStatus.OK ? per.ObjectId : ObjectId.Null;
        }
    }
}
