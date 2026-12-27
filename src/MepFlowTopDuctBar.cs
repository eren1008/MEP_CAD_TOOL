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
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfWindow = System.Windows.Window;

namespace HvacDuctPlugin
{
    internal static class NativeAcadBarWin32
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
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        public static void ReturnFocusToAutoCad()
        {
            try
            {
                IntPtr h = AcadApp.MainWindow.Handle;
                if (h != IntPtr.Zero)
                {
                    SetForegroundWindow(h);
                    SetFocus(h);
                }
            }
            catch { }
        }
    }

    public enum TopBarMode
    {
        ReadyDuct = 0,
        SelectedDuct = 1,
        DrawingDuct = 2,
        ReadyPipe = 3,
        SelectedPipe = 4,
        DrawingPipe = 5,
        EditReducer = 6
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

    public class PendingPipeDrawUpdate
    {
        public double NewDnMm { get; set; }
        public double NewElevMm { get; set; }
        public bool ElevChanged { get; set; }
        public double NewSlopePct { get; set; }
        public bool SlopeChanged { get; set; }
    }

    /// <summary>
    /// شريط خيارات رفيع وبسيط بأسلوب الريفت (Revit Options Bar — ارتفاع 28px فقط):
    /// يلتصق مباشرة تحت أدوات الرسم (الريبون) ويعرض ويعدّل مقاس الصاج والمواسير والمسلوب ببساطة.
    /// </summary>
    public class MepSlimRevitBarWindow : WpfWindow
    {
        private readonly Border _outerBorder;
        private readonly Button _btnModeBadge;
        private readonly Button _btnDuct;
        private readonly Button _btnPipe;

        // 1. Duct (W × H | Elev | [C/L/R])
        private readonly StackPanel _ductPanel;
        private readonly ComboBox _cmbW;
        private readonly TextBlock _lblX;
        private readonly ComboBox _cmbH;
        private readonly TextBox _txtBod;
        private readonly ComboBox _cmbDrawAlign;

        // 2. Pipe (Ø | Elev | Slope%)
        private readonly StackPanel _pipePanel;
        private readonly ComboBox _cmbPipeDn;
        private readonly TextBlock _lblPipeElev;
        private readonly TextBox _txtPipeElev;
        private readonly TextBox _txtPipeSlope;

        // 3. Reducer (From → W × H | [C/L/R])
        private readonly StackPanel _reducerPanel;
        private readonly TextBlock _lblRedFrom;
        private readonly ComboBox _cmbRedNewW;
        private readonly ComboBox _cmbRedNewH;
        private readonly ComboBox _cmbRedAlign;

        private bool _updating;
        private bool _userDragged;
        private bool _userHidden = true;
        private double _origBodMm = 3200.0;
        private double _origPipeElevMm = 3200.0;
        private double _origPipeSlopePct = 0.0;
        private double _redOldW = 500.0;
        private double _redOldH = 300.0;
        private int _redSecAlign = 2;
        private double _lastAnchorX = double.NaN;
        private double _lastAnchorY = double.NaN;

        public bool AllowClose { get; set; }
        public TopBarMode CurrentMode { get; private set; } = TopBarMode.ReadyDuct;

        public event Action<bool> ManualModeSwitched;
        public event Action<double, double, double, bool, ReducerPlanAlign, ReducerSectionAlign> DuctValuesCommitted;
        public event Action<double, double, bool, double, bool> PipeValuesCommitted;
        public event Action<double, double, double, double, ReducerPlanAlign, ReducerSectionAlign> ReducerValuesCommitted;

        private static readonly string[] StdDuctSizes =
        {
            "150", "200", "250", "300", "350", "400", "450", "500",
            "550", "600", "700", "800", "900", "1000", "1200"
        };

        private static readonly string[] StdPipeDns =
        {
            "20", "25", "32", "40", "50", "65", "75", "80",
            "100", "110", "125", "150", "160", "200"
        };

        public MepSlimRevitBarWindow()
        {
            Title = "MEP Options Bar";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Height = 28;
            SizeToContent = SizeToContent.Width;
            AllowsTransparency = false;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 39, 48));
            Foreground = WpfBrushes.White;

            Closing += (s, e) =>
            {
                if (!AllowClose)
                {
                    e.Cancel = true;
                    _userHidden = true;
                    Hide();
                }
            };

            _outerBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 39, 48)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 84, 104)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 2, 4, 2)
            };

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            // مقبض سحب صغير جداً (دبل كليك لإعادته تحت أدوات الرسم)
            var grip = new TextBlock
            {
                Text = "⋮",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 134, 152)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(1, 0, 4, 0),
                Cursor = Cursors.SizeAll,
                ToolTip = "Drag to move | Double-click to snap under Ribbon"
            };
            grip.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    _userDragged = false;
                    SnapUnderDrawingTools(force: true);
                    NativeAcadBarWin32.ReturnFocusToAutoCad();
                    return;
                }
                try { _userDragged = true; DragMove(); } catch { }
            };
            row.Children.Add(grip);

            // مؤشر وضع العمل (Design / Shop Drawing) — نقرة واحدة للتبديل
            _btnModeBadge = new Button
            {
                Content = "DES",
                Height = 20,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Workspace Mode — انقر للتبديل بين وضع التصميم ووضع الشوب دروينج"
            };
            _btnModeBadge.Click += (s, e) =>
            {
                try
                {
                    WorkspaceModeManager.ToggleMode();
                    HvacDuctPlugin.UI.StatusBarModeIndicator.UpdateDisplay();
                    UpdateWorkspaceModeBadge();
                    NativeAcadBarWin32.ReturnFocusToAutoCad();
                }
                catch { }
            };
            row.Children.Add(_btnModeBadge);
            row.Children.Add(MakeSep());
            UpdateWorkspaceModeBadge();

            // تبديل بسيط وصغير: Duct | Pipe
            _btnDuct = MakeMiniTab("Duct", true, () => ManualModeSwitched?.Invoke(true));
            _btnPipe = MakeMiniTab("Pipe", false, () => ManualModeSwitched?.Invoke(false));
            row.Children.Add(_btnDuct);
            row.Children.Add(_btnPipe);
            row.Children.Add(MakeSep());

            // ---------------- 1. شريط الصاج البسيط ----------------
            _ductPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _ductPanel.Children.Add(MakeLbl("W"));
            _cmbW = MakeCompactCombo(StdDuctSizes, "500", 54, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbW);

            _lblX = MakeLbl("× H");
            _ductPanel.Children.Add(_lblX);
            _cmbH = MakeCompactCombo(StdDuctSizes, "300", 54, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbH);

            _ductPanel.Children.Add(MakeLbl("Elev"));
            _txtBod = MakeCompactBox("3200", 48, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_txtBod);

            // محاذاة السلب التلقائي (تظهر فقط أثناء الرسم)
            _cmbDrawAlign = new ComboBox
            {
                Width = 42,
                Height = 20,
                FontSize = 10.5,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(3, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Auto-Reducer Alignment: C=Concentric, L=Left, R=Right",
                Visibility = System.Windows.Visibility.Collapsed
            };
            _cmbDrawAlign.Items.Add("C");
            _cmbDrawAlign.Items.Add("L");
            _cmbDrawAlign.Items.Add("R");
            _cmbDrawAlign.SelectedIndex = 0;
            _ductPanel.Children.Add(_cmbDrawAlign);

            _ductPanel.Children.Add(MakeCheckBtn(OnDuctCommitTriggered));
            row.Children.Add(_ductPanel);

            // ---------------- 2. شريط المواسير البسيط ----------------
            _pipePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = System.Windows.Visibility.Collapsed
            };
            _pipePanel.Children.Add(MakeLbl("Ø"));
            _cmbPipeDn = MakeCompactCombo(StdPipeDns, "50", 52, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_cmbPipeDn);

            _lblPipeElev = MakeLbl("Elev");
            _pipePanel.Children.Add(_lblPipeElev);
            _txtPipeElev = MakeCompactBox("3200", 48, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_txtPipeElev);

            _pipePanel.Children.Add(MakeLbl("Slope%"));
            _txtPipeSlope = MakeCompactBox("0", 36, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_txtPipeSlope);

            _pipePanel.Children.Add(MakeCheckBtn(OnPipeCommitTriggered));
            row.Children.Add(_pipePanel);

            // ---------------- 3. شريط تعديل المسلوب البسيط ----------------
            _reducerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = System.Windows.Visibility.Collapsed
            };
            _lblRedFrom = new TextBlock
            {
                Text = "500×300 →",
                FontSize = 10.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 115)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 4, 0)
            };
            _reducerPanel.Children.Add(_lblRedFrom);

            _cmbRedNewW = MakeCompactCombo(StdDuctSizes, "400", 52, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewW);
            _reducerPanel.Children.Add(MakeLbl("×"));
            _cmbRedNewH = MakeCompactCombo(StdDuctSizes, "300", 52, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewH);

            _cmbRedAlign = new ComboBox
            {
                Width = 42,
                Height = 20,
                FontSize = 10.5,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(3, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Reducer Alignment: C=Concentric, L=Left, R=Right"
            };
            _cmbRedAlign.Items.Add("C");
            _cmbRedAlign.Items.Add("L");
            _cmbRedAlign.Items.Add("R");
            _cmbRedAlign.SelectedIndex = 0;
            _cmbRedAlign.SelectionChanged += (s, e) => { if (!_updating) OnReducerCommitTriggered(); };
            _reducerPanel.Children.Add(_cmbRedAlign);

            _reducerPanel.Children.Add(MakeCheckBtn(OnReducerCommitTriggered));
            row.Children.Add(_reducerPanel);

            // زر إغلاق الشريط (✕) — يخفي الشريط نهائياً حتى يُعاد إظهاره من زر Top Live Bar
            row.Children.Add(MakeSep());
            var btnCloseBar = new Button
            {
                Content = "✕",
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 0, 1, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(168, 48, 54)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(205, 82, 88)),
                BorderThickness = new Thickness(0.8),
                Foreground = WpfBrushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand,
                ToolTip = "Close Bar (إغلاق الشريط — أعد إظهاره من زر Top Live Bar)"
            };
            btnCloseBar.Click += (s, e) => HideByUser();
            row.Children.Add(btnCloseBar);

            _outerBorder.Child = row;
            Content = _outerBorder;
        }

        public bool IsUserHidden => _userHidden;

        public void UpdateWorkspaceModeBadge()
        {
            if (_btnModeBadge == null) return;
            bool isDesign = WorkspaceModeManager.IsDesignMode();
            _btnModeBadge.Content = isDesign ? "DESIGN" : "SHOP";
            _btnModeBadge.Background = new WpfSolidColorBrush(isDesign
                ? WpfColor.FromRgb(30, 117, 184)
                : WpfColor.FromRgb(35, 150, 95));
            _btnModeBadge.ToolTip = isDesign
                ? "وضع التصميم الاستشاري (DESIGN) — انقر للتبديل"
                : "وضع الشوب دروينج التنفيذي (SHOP DRAWING) — انقر للتبديل";
        }

        public void ForceShowUnderTools()
        {
            _userHidden = false;
            EnsureOwnedAndVisible();
            SnapUnderDrawingTools(force: true);
        }

        public void HideByUser()
        {
            _userHidden = true;
            try { if (IsVisible) Hide(); } catch { }
            NativeAcadBarWin32.ReturnFocusToAutoCad();
        }

        public void DisplayDuct(
            TopBarMode mode, string prefix, double wMm, double hMm, double bodMm,
            bool isRound, double? lengthM = null, int selCount = 1)
        {
            _updating = true;
            try
            {
                CurrentMode = mode;
                _origBodMm = bodMm;
                SetTabState(isDuct: true, isDrawing: mode == TopBarMode.DrawingDuct);

                _cmbW.Text = wMm.ToString("0", CultureInfo.InvariantCulture);
                _cmbH.Text = hMm.ToString("0", CultureInfo.InvariantCulture);
                _lblX.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.IsEnabled = !isRound;
                _txtBod.Text = bodMm.ToString("0", CultureInfo.InvariantCulture);
                _cmbDrawAlign.Visibility = mode == TopBarMode.DrawingDuct
                    ? System.Windows.Visibility.Visible
                    : System.Windows.Visibility.Collapsed;

                string lenPart = (lengthM.HasValue && lengthM.Value > 0.01) ? $" | L={lengthM.Value:0.00}m" : "";
                string cntPart = selCount > 1 ? $" ({selCount} selected)" : "";
                _outerBorder.ToolTip = $"Duct [{prefix}] {wMm:0}×{hMm:0} | BOD {bodMm:0}{lenPart}{cntPart}";

                _ductPanel.Visibility = System.Windows.Visibility.Visible;
                _pipePanel.Visibility = System.Windows.Visibility.Collapsed;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }

            EnsureOwnedAndVisible();
            SnapUnderDrawingTools(force: false);
        }

        public void DisplayPipe(
            TopBarMode mode, string prefix, string material, double dnMm, double odMm,
            double elevMm, PipeElevRef elevRef, double slopePct,
            double? lengthM = null, int selCount = 1)
        {
            _updating = true;
            try
            {
                CurrentMode = mode;
                _origPipeElevMm = elevMm;
                _origPipeSlopePct = slopePct;
                SetTabState(isDuct: false, isDrawing: mode == TopBarMode.DrawingPipe);

                _cmbPipeDn.Text = dnMm.ToString("0", CultureInfo.InvariantCulture);
                _lblPipeElev.Text = elevRef == PipeElevRef.IL ? "IL" : "Elev";
                _txtPipeElev.Text = elevMm.ToString("0", CultureInfo.InvariantCulture);
                _txtPipeSlope.Text = slopePct.ToString("0.##", CultureInfo.InvariantCulture);

                string lenPart = (lengthM.HasValue && lengthM.Value > 0.01) ? $" | L={lengthM.Value:0.00}m" : "";
                string cntPart = selCount > 1 ? $" ({selCount} selected)" : "";
                _outerBorder.ToolTip = $"Pipe [{prefix} {material}] DN{dnMm:0} (OD {odMm:0}mm) | {elevRef} {elevMm:0} | Slope {slopePct:0.##}%{lenPart}{cntPart}";

                _ductPanel.Visibility = System.Windows.Visibility.Collapsed;
                _pipePanel.Visibility = System.Windows.Visibility.Visible;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }

            EnsureOwnedAndVisible();
            SnapUnderDrawingTools(force: false);
        }

        public void DisplayReducer(double oldW, double oldH, double newW, double newH, int planAlign, int secAlign)
        {
            _updating = true;
            try
            {
                CurrentMode = TopBarMode.EditReducer;
                _redOldW = oldW;
                _redOldH = oldH;
                _redSecAlign = secAlign;
                SetTabState(isDuct: true, isDrawing: false);

                _lblRedFrom.Text = $"{oldW:0}×{oldH:0} →";
                _cmbRedNewW.Text = newW.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedNewH.Text = newH.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedAlign.SelectedIndex = Math.Max(0, Math.Min(2, planAlign));
                _outerBorder.ToolTip = $"Reducer: {oldW:0}×{oldH:0} → {newW:0}×{newH:0}";

                _ductPanel.Visibility = System.Windows.Visibility.Collapsed;
                _pipePanel.Visibility = System.Windows.Visibility.Collapsed;
                _reducerPanel.Visibility = System.Windows.Visibility.Visible;
            }
            finally { _updating = false; }

            _userHidden = false;
            EnsureOwnedAndVisible();
            SnapUnderDrawingTools(force: false);
        }

        private void SetTabState(bool isDuct, bool isDrawing)
        {
            WpfColor activeBg = isDrawing ? WpfColor.FromRgb(26, 138, 92) : WpfColor.FromRgb(30, 117, 184);
            WpfColor idleBg = WpfColor.FromRgb(44, 51, 62);
            _btnDuct.Background = new WpfSolidColorBrush(isDuct ? activeBg : idleBg);
            _btnPipe.Background = new WpfSolidColorBrush(!isDuct ? activeBg : idleBg);
            _outerBorder.BorderBrush = new WpfSolidColorBrush(isDrawing ? WpfColor.FromRgb(55, 195, 130) : WpfColor.FromRgb(70, 84, 104));
        }

        public void EnsureOwnedAndVisible()
        {
            if (_userHidden) return;
            try
            {
                IntPtr mainHwnd = AcadApp.MainWindow.Handle;
                if (mainHwnd == IntPtr.Zero || NativeAcadBarWin32.IsIconic(mainHwnd) || !NativeAcadBarWin32.IsWindowVisible(mainHwnd))
                {
                    if (IsVisible) Hide();
                    return;
                }

                var helper = new WindowInteropHelper(this);
                if (helper.Owner != mainHwnd)
                    helper.Owner = mainHwnd;

                if (!IsVisible)
                    Show();
            }
            catch { }
        }

        /// <summary>
        /// يثبّت الشريط الرفيع مباشرة تحت أدوات الرسم (الريبون) وعلى يسار لوحة الرسم بدون تغطية الـ Side Panel!
        /// </summary>
        public void SnapUnderDrawingTools(bool force)
        {
            if (_userHidden || !IsVisible) return;
            try
            {
                IntPtr mainHwnd = AcadApp.MainWindow.Handle;
                if (mainHwnd == IntPtr.Zero || NativeAcadBarWin32.IsIconic(mainHwnd) || !NativeAcadBarWin32.IsWindowVisible(mainHwnd))
                {
                    if (IsVisible) Hide();
                    return;
                }

                if (_userDragged && !force) return;

                double scaleX = 1.0, scaleY = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src?.CompositionTarget != null)
                {
                    scaleX = src.CompositionTarget.TransformFromDevice.M11;
                    scaleY = src.CompositionTarget.TransformFromDevice.M22;
                }

                double targetX = double.NaN;
                double targetY = double.NaN;

                // 1. أدق موقع ممكن: أعلى يسار نافذة الرسم النشطة (مباشرة أسفل أدوات الرسم وبجانب القائمة الجانبية)
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Window != null)
                {
                    IntPtr dwgHwnd = doc.Window.Handle;
                    if (dwgHwnd != IntPtr.Zero && NativeAcadBarWin32.GetWindowRect(dwgHwnd, out NativeAcadBarWin32.RECT dwgRc))
                    {
                        if ((dwgRc.Right - dwgRc.Left) > 200 && (dwgRc.Bottom - dwgRc.Top) > 120)
                        {
                            targetX = dwgRc.Left * scaleX + 6.0;
                            targetY = dwgRc.Top * scaleY + 2.0;
                        }
                    }
                }

                // 2. مسار احتياطي: أسفل الـ Ribbon مباشرة
                if (double.IsNaN(targetX) || double.IsNaN(targetY))
                {
                    var rib = ComponentManager.Ribbon;
                    if (rib != null && rib.ActualHeight > 20)
                    {
                        System.Windows.Point pt = rib.PointToScreen(new System.Windows.Point(0, rib.ActualHeight));
                        targetX = pt.X * scaleX + 10.0;
                        targetY = pt.Y * scaleY + 2.0;
                    }
                    else if (NativeAcadBarWin32.GetWindowRect(mainHwnd, out NativeAcadBarWin32.RECT mainRc))
                    {
                        targetX = mainRc.Left * scaleX + 12.0;
                        targetY = mainRc.Top * scaleY + 145.0;
                    }
                }

                if (!double.IsNaN(targetX) && !double.IsNaN(targetY))
                {
                    if (force || double.IsNaN(_lastAnchorX) || Math.Abs(targetX - _lastAnchorX) > 1.5 || Math.Abs(targetY - _lastAnchorY) > 1.5)
                    {
                        Left = targetX;
                        Top = targetY;
                        _lastAnchorX = targetX;
                        _lastAnchorY = targetY;
                    }
                }
            }
            catch { }
        }

        private void OnDuctCommitTriggered()
        {
            if (_updating) return;
            double w = ParsePos(_cmbW.Text, 500.0, 100.0);
            double h = _cmbH.IsEnabled ? ParsePos(_cmbH.Text, 300.0, 100.0) : w;
            double bod = ParseAny(_txtBod.Text, _origBodMm);
            bool bodChanged = Math.Abs(bod - _origBodMm) > 0.5;
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbDrawAlign.SelectedIndex);

            DuctValuesCommitted?.Invoke(w, h, bod, bodChanged, pAlign, ReducerSectionAlign.StraightBottom);
            _origBodMm = bod;
            NativeAcadBarWin32.ReturnFocusToAutoCad();
        }

        private void OnPipeCommitTriggered()
        {
            if (_updating) return;
            double dn = ParsePos(_cmbPipeDn.Text, 50.0, 12.0);
            double elev = ParseAny(_txtPipeElev.Text, _origPipeElevMm);
            bool elevChanged = Math.Abs(elev - _origPipeElevMm) > 0.5;
            double slope = Math.Max(0.0, ParseAny(_txtPipeSlope.Text, _origPipeSlopePct));
            bool slopeChanged = Math.Abs(slope - _origPipeSlopePct) > 0.01;

            PipeValuesCommitted?.Invoke(dn, elev, elevChanged, slope, slopeChanged);
            _origPipeElevMm = elev;
            _origPipeSlopePct = slope;
            NativeAcadBarWin32.ReturnFocusToAutoCad();
        }

        private void OnReducerCommitTriggered()
        {
            if (_updating) return;
            double newW = ParsePos(_cmbRedNewW.Text, 400.0, 100.0);
            double newH = ParsePos(_cmbRedNewH.Text, 300.0, 100.0);
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbRedAlign.SelectedIndex);
            var sAlign = (ReducerSectionAlign)Math.Max(0, Math.Min(2, _redSecAlign));

            ReducerValuesCommitted?.Invoke(_redOldW, _redOldH, newW, newH, pAlign, sAlign);
            NativeAcadBarWin32.ReturnFocusToAutoCad();
        }

        private static Border MakeSep() => new Border
        {
            Width = 1,
            Height = 16,
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(68, 79, 96)),
            Margin = new Thickness(4, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        private static Button MakeMiniTab(string text, bool active, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Height = 20,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = new WpfSolidColorBrush(active ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(44, 51, 62)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(68, 82, 100)),
                BorderThickness = new Thickness(0.8),
                Foreground = WpfBrushes.White,
                FontSize = 10.4,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            b.Click += (s, e) =>
            {
                onClick();
                NativeAcadBarWin32.ReturnFocusToAutoCad();
            };
            return b;
        }

        private static TextBlock MakeLbl(string text) => new TextBlock
        {
            Text = text,
            FontSize = 10.6,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 200, 218)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 3, 0)
        };

        private ComboBox MakeCompactCombo(string[] items, string initial, double w, Action onCommit)
        {
            var cb = new ComboBox
            {
                Width = w,
                Height = 20,
                FontSize = 10.8,
                IsEditable = true,
                Padding = new Thickness(3, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            foreach (var s in items) cb.Items.Add(s);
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
                    NativeAcadBarWin32.ReturnFocusToAutoCad();
                }
            };
            return cb;
        }

        private TextBox MakeCompactBox(string initial, double w, Action onCommit)
        {
            var tb = new TextBox
            {
                Text = initial,
                Width = w,
                Height = 20,
                FontSize = 10.8,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(3, 0, 3, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(45, 52, 64)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(78, 92, 112))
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
                    NativeAcadBarWin32.ReturnFocusToAutoCad();
                }
            };
            return tb;
        }

        private static Button MakeCheckBtn(Action onClick)
        {
            var b = new Button
            {
                Content = "✓",
                Width = 22,
                Height = 20,
                Margin = new Thickness(5, 0, 1, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                Foreground = WpfBrushes.White,
                FontSize = 11.0,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Apply (Enter)"
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private static double ParsePos(string t, double fb, double minVal) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= minVal && v <= 4000.0) ? v : fb;
        private static double ParseAny(string t, double fb) =>
            double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fb;
    }

    /// <summary>
    /// المدير المركزي لشريط الخيارات الرفيع بأسلوب الريفت (28px تحت أدوات الرسم)
    /// </summary>
    public static class MepTopDuctBarManager
    {
        private static MepSlimRevitBarWindow _barWin;
        private static DispatcherTimer _anchorTimer;
        private static readonly HashSet<Document> _hookedDocs = new HashSet<Document>();
        private static bool _registered;

        private static List<ObjectId> _selectedDuctIds = new List<ObjectId>();
        private static List<ObjectId> _selectedPipeIds = new List<ObjectId>();
        private static ObjectId _selectedReducerId = ObjectId.Null;

        private static bool _isDrawingDuct;
        private static bool _isDrawingPipe;
        private static bool _lastStandbyWasPipe;

        private static PendingDrawSizeUpdate _pendingDuctDrawUpdate;
        private static PendingPipeDrawUpdate _pendingPipeDrawUpdate;

        public static void Register()
        {
            if (_registered) return;
            try
            {
                AttachToDoc(AcadApp.DocumentManager.MdiActiveDocument);
                AcadApp.DocumentManager.DocumentCreated += OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated += OnDocActivated;
                _registered = true;

                // عدم إظهار الشريط تلقائياً عند فتح أوتوكاد — يظهر فقط عند الضغط على زر Top Live Bar
                _anchorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                _anchorTimer.Tick += (s, e) =>
                {
                    if (_barWin == null || _barWin.IsUserHidden) return;
                    _barWin.EnsureOwnedAndVisible();
                    _barWin.SnapUnderDrawingTools(force: false);
                };
                _anchorTimer.Start();
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_registered) return;
            try
            {
                if (_anchorTimer != null)
                {
                    _anchorTimer.Stop();
                    _anchorTimer = null;
                }
                AcadApp.DocumentManager.DocumentCreated -= OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated -= OnDocActivated;
                foreach (var d in _hookedDocs.ToList())
                {
                    try { d.ImpliedSelectionChanged -= OnImpliedSelectionChanged; } catch { }
                }
                _hookedDocs.Clear();
                if (_barWin != null)
                {
                    _barWin.AllowClose = true;
                    _barWin.Close();
                    _barWin = null;
                }
                _registered = false;
            }
            catch { }
        }

        public static void ShowDockedBar(bool ensureReadyView = false)
        {
            EnsureBarWindow();
            _barWin.ForceShowUnderTools();
            if (ensureReadyView && !_isDrawingDuct && !_isDrawingPipe)
                ShowStandbyView();
        }

        public static void ToggleDockedBar()
        {
            if (_barWin != null && !_barWin.IsUserHidden && _barWin.IsVisible)
            {
                _barWin.HideByUser();
                return;
            }

            ShowDockedBar(ensureReadyView: true);
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null && !_isDrawingDuct && !_isDrawingPipe)
                RefreshFromSelection(doc);
        }

        private static void EnsureBarWindow()
        {
            if (_barWin != null) return;
            _barWin = new MepSlimRevitBarWindow();
            _barWin.ManualModeSwitched += OnManualModeSwitched;
            _barWin.DuctValuesCommitted += OnDuctValuesCommitted;
            _barWin.PipeValuesCommitted += OnPipeValuesCommitted;
            _barWin.ReducerValuesCommitted += OnReducerValuesCommitted;
            WorkspaceModeManager.ModeChanged += _ =>
            {
                try { _barWin?.Dispatcher.BeginInvoke(new Action(() => _barWin?.UpdateWorkspaceModeBadge())); }
                catch { }
            };
        }

        private static void OnManualModeSwitched(bool toDuct)
        {
            if (_isDrawingDuct || _isDrawingPipe) return;
            _lastStandbyWasPipe = !toDuct;
            _selectedDuctIds.Clear();
            _selectedPipeIds.Clear();
            _selectedReducerId = ObjectId.Null;
            ShowStandbyView();
        }

        private static void ShowStandbyView()
        {
            if (_barWin == null || _barWin.IsUserHidden) return;
            var cfg = MepFlowSettings.Current;
            if (_lastStandbyWasPipe)
            {
                var sys = cfg.GetActivePipeSystem();
                double od = cfg.GetActivePipeOuterDiaMm();
                double elev = cfg.SlopeWhileDrawing ? cfg.StartInvertLevelMm : cfg.PipeElevationMm;
                PipeElevRef eRef = cfg.SlopeWhileDrawing ? PipeElevRef.IL : cfg.PipeElevRef;
                double slope = cfg.SlopeWhileDrawing ? cfg.DrainageSlopePct : 0.0;
                _barWin.DisplayPipe(TopBarMode.ReadyPipe, sys.Prefix, cfg.PipeMaterialName, cfg.PipeNominalMm, od, elev, eRef, slope);
            }
            else
            {
                var sys = cfg.GetActiveDuctSystem();
                double w = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctWidthMm;
                double h = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctHeightMm;
                double bod = cfg.ComputeDuctBottomZMm();
                _barWin.DisplayDuct(TopBarMode.ReadyDuct, sys.Prefix, w, h, bod, cfg.DuctShape == MepDuctShape.Round);
            }
        }

        private static void OnDocCreated(object sender, DocumentCollectionEventArgs e) => AttachToDoc(e?.Document);
        private static void OnDocActivated(object sender, DocumentCollectionEventArgs e)
        {
            AttachToDoc(e?.Document);
            if (!_isDrawingDuct && !_isDrawingPipe)
                RefreshFromSelection(e?.Document);
            _barWin?.SnapUnderDrawingTools(force: true);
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
            if (_isDrawingDuct || _isDrawingPipe) return;
            RefreshFromSelection(sender as Document ?? AcadApp.DocumentManager.MdiActiveDocument);
        }

        public static void RefreshFromSelection(Document doc)
        {
            if (_isDrawingDuct || _isDrawingPipe || doc == null) return;
            if (_barWin == null || _barWin.IsUserHidden) return;
            try
            {
                if (!string.IsNullOrEmpty(doc.CommandInProgress)) return;

                PromptSelectionResult sel = doc.Editor.SelectImplied();
                if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0)
                {
                    _selectedDuctIds.Clear();
                    _selectedPipeIds.Clear();
                    _selectedReducerId = ObjectId.Null;
                    ShowStandbyView();
                    return;
                }

                var ductIds = new List<ObjectId>();
                SmartMepDef firstDuct = null;
                var pipeIds = new List<ObjectId>();
                SmartMepDef firstPipe = null;
                double dToM = MepFlowSettings.Current.DrawingToMm / 1000.0;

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
                            else if (sd.IsStraightPipe)
                            {
                                pipeIds.Add(oid);
                                if (firstPipe == null) firstPipe = sd;
                            }
                        }
                    }
                    tr.Commit();
                }

                if (ductIds.Count > 0 && firstDuct != null)
                {
                    _selectedDuctIds = ductIds;
                    _selectedPipeIds.Clear();
                    _selectedReducerId = ObjectId.Null;
                    _lastStandbyWasPipe = false;
                    EnsureBarWindow();
                    _barWin.DisplayDuct(
                        TopBarMode.SelectedDuct,
                        firstDuct.Prefix, firstDuct.WidthMm, firstDuct.HeightMm, firstDuct.StartZBottomMm,
                        firstDuct.Shape == "ROUND",
                        lengthM: firstDuct.LengthDrw * dToM,
                        selCount: ductIds.Count);
                    return;
                }

                if (pipeIds.Count > 0 && firstPipe != null)
                {
                    _selectedPipeIds = pipeIds;
                    _selectedDuctIds.Clear();
                    _selectedReducerId = ObjectId.Null;
                    _lastStandbyWasPipe = true;
                    EnsureBarWindow();
                    firstPipe.TryParsePipeExtra(out double dnMm, out _, out double startDispElev, out _, out int eRefInt);
                    PipeElevRef eRef = (PipeElevRef)Math.Max(0, Math.Min(3, eRefInt));
                    _barWin.DisplayPipe(
                        TopBarMode.SelectedPipe,
                        firstPipe.Prefix, firstPipe.Material, dnMm, firstPipe.WidthMm,
                        startDispElev, eRef, firstPipe.SlopePct,
                        lengthM: firstPipe.LengthDrw * dToM,
                        selCount: pipeIds.Count);
                    return;
                }

                _selectedDuctIds.Clear();
                _selectedPipeIds.Clear();
                if (_barWin != null && _barWin.CurrentMode != TopBarMode.EditReducer)
                    ShowStandbyView();
            }
            catch { }
        }

        // =====================================================================
        // وضع رسم الصاج الحي (Drawing Duct Mode + Auto-Reducer)
        // =====================================================================
        public static void BeginDrawingMode(string prefix, double wMm, double hMm, double bodMm, MepDuctShape shape)
        {
            _isDrawingDuct = true;
            _isDrawingPipe = false;
            _lastStandbyWasPipe = false;
            _pendingDuctDrawUpdate = null;
            if (_barWin != null && !_barWin.IsUserHidden)
                _barWin.DisplayDuct(TopBarMode.DrawingDuct, prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void UpdateDrawingBarValues(string prefix, double wMm, double hMm, double bodMm, MepDuctShape shape)
        {
            if (!_isDrawingDuct || _barWin == null || _barWin.IsUserHidden) return;
            _barWin.DisplayDuct(TopBarMode.DrawingDuct, prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void EndDrawingMode()
        {
            _isDrawingDuct = false;
            _pendingDuctDrawUpdate = null;
            ShowStandbyView();
        }

        public static bool TryConsumePendingDrawChange(out PendingDrawSizeUpdate update)
        {
            update = _pendingDuctDrawUpdate;
            _pendingDuctDrawUpdate = null;
            return update != null;
        }

        /// <summary>
        /// استدعاء مباشر من اللوحة الجانبية عند تغيير منسوب الـ BOD أثناء رسم الصاج لتنفيذ صاعد/نازل رأسي فوراً!
        /// </summary>
        public static void RequestLiveBodChange(double newBodMm)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (!_isDrawingDuct || doc == null) return;
            var cfg = MepFlowSettings.Current;
            double w = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctWidthMm;
            double h = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctHeightMm;
            _pendingDuctDrawUpdate = new PendingDrawSizeUpdate
            {
                NewWidthMm = w,
                NewHeightMm = h,
                NewBopMm = newBodMm,
                BopChanged = true,
                PlanAlign = ReducerPlanAlign.Concentric,
                SectionAlign = ReducerSectionAlign.StraightBottom
            };
            doc.SendStringToExecute("TopSize ", true, false, false);
        }

        // =====================================================================
        // وضع رسم المواسير الحي (Drawing Pipe Mode + Auto-Pipe-Reducer)
        // =====================================================================
        public static void BeginPipeDrawingMode(string prefix, string material, double dnMm, double odMm, double elevMm, PipeElevRef eRef, double slopePct)
        {
            _isDrawingPipe = true;
            _isDrawingDuct = false;
            _lastStandbyWasPipe = true;
            _pendingPipeDrawUpdate = null;
            if (_barWin != null && !_barWin.IsUserHidden)
                _barWin.DisplayPipe(TopBarMode.DrawingPipe, prefix, material, dnMm, odMm, elevMm, eRef, slopePct);
        }

        public static void UpdatePipeDrawingBarValues(string prefix, string material, double dnMm, double odMm, double elevMm, PipeElevRef eRef, double slopePct)
        {
            if (!_isDrawingPipe || _barWin == null || _barWin.IsUserHidden) return;
            _barWin.DisplayPipe(TopBarMode.DrawingPipe, prefix, material, dnMm, odMm, elevMm, eRef, slopePct);
        }

        public static void EndPipeDrawingMode()
        {
            _isDrawingPipe = false;
            _pendingPipeDrawUpdate = null;
            ShowStandbyView();
        }

        public static bool TryConsumePendingPipeDrawChange(out PendingPipeDrawUpdate update)
        {
            update = _pendingPipeDrawUpdate;
            _pendingPipeDrawUpdate = null;
            return update != null;
        }

        // =====================================================================
        // فتح شريط تعديل المسلوب (من الكليك يمين على المسلوب بعد تحديده)
        // =====================================================================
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
                    _selectedPipeIds.Clear();
                    _selectedReducerId = reducerId;
                    EnsureBarWindow();
                    _barWin.DisplayReducer(oldW, oldH, newW, newH, planAlign, secAlign);
                }
                tr.Commit();
            }
        }

        // =====================================================================
        // معالجة التعديل القادم من الشريط الرفيع (Duct / Pipe / Reducer)
        // =====================================================================
        private static void OnDuctValuesCommitted(
            double newW, double newH, double newBod, bool bodChanged, ReducerPlanAlign planAlign, ReducerSectionAlign secAlign)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            var cfg = MepFlowSettings.Current;

            if (_isDrawingDuct && doc != null)
            {
                _pendingDuctDrawUpdate = new PendingDrawSizeUpdate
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

            if (_selectedDuctIds.Count == 0 || doc == null)
            {
                cfg.DuctWidthMm = newW;
                cfg.DuctHeightMm = newH;
                if (cfg.DuctShape == MepDuctShape.Round) cfg.DuctDiaMm = newW;
                cfg.DuctElevationMm = newBod;
                cfg.DuctElevRef = DuctElevRef.BOD;
                ShowStandbyView();
                return;
            }

            try
            {
                double sc = cfg.MmToDrawing;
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
                            double oldBodZ = def.StartZBottomMm;
                            Point3d oldS = def.GetWorldStart(br);
                            Point3d oldE = def.GetWorldEnd(br);
                            Vector3d ductDir = def.GetWorldDir(br);

                            def.WidthMm = newW;
                            def.HeightMm = def.Shape == "ROUND" ? newW : newH;
                            def.StartZBottomMm = newBod;
                            def.EndZBottomMm = newBod;

                            var sm = SmacnaGaugeCalculator.Calculate(
                                def.WidthMm, def.HeightMm,
                                def.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular,
                                cfg.DuctPressureClass, def.Material);
                            def.Spec = $"GA{sm.GaugeNumber}";

                            SmartMepBlockFactory.RebuildSmartBlock(tr, doc.Database, br, def, br.Position, br.Rotation, sc);

                            if (Math.Abs(newW - oldW) > 0.5)
                                UpdateAdjacentElbowsAndDampers(tr, doc.Database, oid, oldS, oldE, oldW, newW, def.Spec, sc);

                            // عند تغيير BOD لصاج محدد، نفحص الصاج المتصل به ونضع صاعد/نازل رأسي (UP/DN) تلقائياً عند نقطة فرق المنسوب!
                            if (Math.Abs(newBod - oldBodZ) > 1.0)
                                CreateAutoRisersForElevationChange(tr, doc.Database, oid, def, oldS, oldE, ductDir, newBod, _selectedDuctIds, sc);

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

        private static void OnPipeValuesCommitted(double newDn, double newElev, bool elevChanged, double newSlope, bool slopeChanged)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            var cfg = MepFlowSettings.Current;

            if (_isDrawingPipe && doc != null)
            {
                _pendingPipeDrawUpdate = new PendingPipeDrawUpdate
                {
                    NewDnMm = newDn,
                    NewElevMm = newElev,
                    ElevChanged = elevChanged,
                    NewSlopePct = newSlope,
                    SlopeChanged = slopeChanged
                };
                doc.SendStringToExecute("TopPipeSize ", true, false, false);
                return;
            }

            if (_selectedPipeIds.Count == 0 || doc == null)
            {
                cfg.PipeNominalMm = newDn;
                if (newSlope > 0.01)
                {
                    cfg.SlopeWhileDrawing = true;
                    cfg.DrainageSlopePct = newSlope;
                    cfg.StartInvertLevelMm = newElev;
                }
                else
                {
                    cfg.SlopeWhileDrawing = false;
                    cfg.PipeElevationMm = newElev;
                }
                ShowStandbyView();
                return;
            }

            try
            {
                double sc = cfg.MmToDrawing;
                double dToM = cfg.DrawingToMm / 1000.0;
                var validIds = new List<ObjectId>();

                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in _selectedPipeIds)
                    {
                        if (oid.IsNull || oid.IsErased) continue;
                        if (tr.GetObject(oid, OpenMode.ForWrite) is BlockReference br
                            && SmartMepDef.TryRead(br, out SmartMepDef def)
                            && def.IsStraightPipe)
                        {
                            double oldOd = def.WidthMm;
                            Point3d oldS = def.GetWorldStart(br);
                            Point3d oldE = def.GetWorldEnd(br);

                            def.TryParsePipeExtra(out _, out double ilStepM, out _, out _, out int eRefInt);
                            PipeElevRef eRef = (PipeElevRef)Math.Max(0, Math.Min(3, eRefInt));

                            PipeMaterial pMat = ResolvePipeMaterialByName(def.Material, def.SystemName);
                            double newOd = PipeCatalog.GetOuterDiameter(pMat, newDn);
                            double lenM = def.LengthDrw * dToM;
                            bool sloped = newSlope > 0.01;
                            double endDispElev = sloped ? (newElev - lenM * newSlope * 10.0) : newElev;

                            double startBotZ = ToPipeBottomZ(newElev, eRef, newOd);
                            double endBotZ = ToPipeBottomZ(endDispElev, eRef, newOd);

                            def.WidthMm = newOd;
                            def.HeightMm = newOd;
                            def.StartZBottomMm = startBotZ;
                            def.EndZBottomMm = endBotZ;
                            def.SlopePct = newSlope;
                            def.IsSloped = sloped;
                            def.Spec = $"DN{newDn:0}";
                            def.ExtraData = string.Format(
                                CultureInfo.InvariantCulture,
                                "{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}",
                                newDn, ilStepM, newElev, endDispElev, (int)eRef);

                            SmartMepBlockFactory.RebuildSmartBlock(tr, doc.Database, br, def, br.Position, br.Rotation, sc);

                            if (Math.Abs(newOd - oldOd) > 0.5)
                                UpdateAdjacentPipeElbows(tr, doc.Database, oid, oldS, oldE, oldOd, newOd, def.Spec, sc);

                            validIds.Add(oid);
                        }
                    }
                    tr.Commit();
                }

                if (validIds.Count > 0)
                {
                    doc.Editor.SetImpliedSelection(validIds.ToArray());
                    doc.Editor.UpdateScreen();
                    RefreshFromSelection(doc);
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

        private static PipeMaterial ResolvePipeMaterialByName(string matName, string sysName)
        {
            string m = (matName ?? "").ToUpperInvariant();
            string s = (sysName ?? "").ToUpperInvariant();
            if (s.Contains("FIRE")) return PipeMaterial.SteelFire;
            if (m.Contains("PVC")) return PipeMaterial.PvcDrain;
            if (m.Contains("PPR")) return PipeMaterial.PprWater;
            if (m.Contains("HDPE")) return PipeMaterial.Hdpe;
            return PipeMaterial.SteelFire;
        }

        private static double ToPipeBottomZ(double elevMm, PipeElevRef eRef, double odMm)
        {
            if (eRef == PipeElevRef.BOP || eRef == PipeElevRef.IL) return elevMm;
            if (eRef == PipeElevRef.TOP) return elevMm - odMm;
            return elevMm - odMm * 0.5;
        }

        private static void UpdateAdjacentPipeElbows(
            Transaction tr, Database db, ObjectId pipeId,
            Point3d s, Point3d e, double oldOd, double newOd, string newSpec, double sc)
        {
            double joinTol = Math.Max(45.0 * sc, (oldOd * 0.5) * sc * 0.45);
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == pipeId) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                if (!SmartMepDef.TryRead(obr, out SmartMepDef odef) || odef.Kind != "PIPE_ELBOW") continue;
                if (Math.Abs(odef.WidthMm - oldOd) > 1.5) continue;

                Point3d os = odef.GetWorldStart(obr);
                Point3d oe = odef.GetWorldEnd(obr);
                if (os.DistanceTo(s) <= joinTol || os.DistanceTo(e) <= joinTol
                    || oe.DistanceTo(s) <= joinTol || oe.DistanceTo(e) <= joinTol)
                {
                    odef.WidthMm = newOd;
                    odef.HeightMm = newOd;
                    odef.Spec = newSpec;
                    SmartMepBlockFactory.RebuildSmartBlock(tr, db, obr, odef, obr.Position, obr.Rotation, sc);
                }
            }
        }

        private static void CreateAutoRisersForElevationChange(
            Transaction tr, Database db, ObjectId movedDuctId, SmartMepDef movedDef,
            Point3d s, Point3d e, Vector3d dir, double newBodMm, List<ObjectId> selectedSet, double sc)
        {
            double joinTol = Math.Max(75.0 * sc, (movedDef.WidthMm * 0.5) * sc * 0.40);
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            bool hasRiserAtS = false, hasRiserAtE = false;

            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == movedDuctId) continue;
                if (selectedSet != null && selectedSet.Contains(oid)) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                if (!SmartMepDef.TryRead(obr, out SmartMepDef odef)) continue;
                if (odef.Kind == "RISER") continue;
                if (odef.Kind != "DUCT" && odef.Kind != "DUCT_ELBOW" && odef.Kind != "DUCT_REDUCER") continue;

                double neighborZ = odef.EndZBottomMm;
                if (Math.Abs(neighborZ - newBodMm) <= 1.0) continue;

                Point3d os = odef.GetWorldStart(obr);
                Point3d oe = odef.GetWorldEnd(obr);

                if (!hasRiserAtS && (os.DistanceTo(s) <= joinTol || oe.DistanceTo(s) <= joinTol))
                {
                    hasRiserAtS = true;
                    bool up = newBodMm > neighborZ;
                    var rDef = new SmartMepDef
                    {
                        Kind = "RISER",
                        SystemName = movedDef.SystemName,
                        Prefix = movedDef.Prefix,
                        Shape = movedDef.Shape,
                        Material = movedDef.Material,
                        Spec = up ? "UP" : "DN",
                        WidthMm = movedDef.WidthMm,
                        HeightMm = movedDef.HeightMm,
                        LengthDrw = Math.Max(200.0, Math.Min(movedDef.WidthMm * 0.65, 380.0)) * sc,
                        StartZBottomMm = neighborZ,
                        EndZBottomMm = newBodMm,
                        ColorIndex = movedDef.ColorIndex,
                        LayerName = movedDef.LayerName
                    };
                    SmartMepBlockFactory.CreateSmartBlock(tr, db, space, rDef, s, Math.Atan2(dir.Y, dir.X), sc);
                }
                else if (!hasRiserAtE && (os.DistanceTo(e) <= joinTol || oe.DistanceTo(e) <= joinTol))
                {
                    hasRiserAtE = true;
                    bool up = neighborZ > newBodMm;
                    var rDef = new SmartMepDef
                    {
                        Kind = "RISER",
                        SystemName = movedDef.SystemName,
                        Prefix = movedDef.Prefix,
                        Shape = movedDef.Shape,
                        Material = movedDef.Material,
                        Spec = up ? "UP" : "DN",
                        WidthMm = movedDef.WidthMm,
                        HeightMm = movedDef.HeightMm,
                        LengthDrw = Math.Max(200.0, Math.Min(movedDef.WidthMm * 0.65, 380.0)) * sc,
                        StartZBottomMm = newBodMm,
                        EndZBottomMm = neighborZ,
                        ColorIndex = movedDef.ColorIndex,
                        LayerName = movedDef.LayerName
                    };
                    SmartMepBlockFactory.CreateSmartBlock(tr, db, space, rDef, e, Math.Atan2(dir.Y, dir.X), sc);
                }
            }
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
    /// أوامر الشريط العلوي الرفيع وتعديل المسلوب
    /// </summary>
    public class MepFlowTopBarCommands
    {
        [CommandMethod("MEPFLOW_TOP_BAR")]
        public void ShowTopDockedBarCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            MepTopDuctBarManager.ToggleDockedBar();
        }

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
