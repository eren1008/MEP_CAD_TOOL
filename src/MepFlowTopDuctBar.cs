using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadDockSides = Autodesk.AutoCAD.Windows.DockSides;
using AcadPaletteSet = Autodesk.AutoCAD.Windows.PaletteSet;
using AcadPaletteSetStyles = Autodesk.AutoCAD.Windows.PaletteSetStyles;
using AcadTitleBarLoc = Autodesk.AutoCAD.Windows.PaletteSetTitleBarLocation;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    internal static class NativeAcadFocusHelper
    {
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
    /// الشريط العلوي الملتصق بأعلى أوتوكاد (Docked Top WPF UserControl inside PaletteSet):
    /// يظل موجوداً وثابتاً أعلى مساحة الرسم ويعرض/يعدّل معلومات الصاج (W×H, BOD, SMACNA)
    /// ومعلومات المواسير (DN, OD, Elev, Slope%) وتعديل المسلوب لحظياً.
    /// </summary>
    public class MepTopBarControl : UserControl
    {
        private readonly Button _btnTabDuct;
        private readonly Button _btnTabPipe;
        private readonly TextBlock _lblModeBadge;

        // 1. Duct panel
        private readonly StackPanel _ductPanel;
        private readonly TextBlock _lblDuctSys;
        private readonly ComboBox _cmbW;
        private readonly TextBlock _lblX;
        private readonly ComboBox _cmbH;
        private readonly TextBox _txtBod;
        private readonly TextBlock _lblDuctLen;
        private readonly TextBlock _lblSmacna;
        private readonly StackPanel _autoRedAlignWrap;
        private readonly ComboBox _cmbAutoPlanAlign;
        private readonly ComboBox _cmbAutoSecAlign;

        // 2. Pipe panel
        private readonly StackPanel _pipePanel;
        private readonly TextBlock _lblPipeSys;
        private readonly TextBlock _lblPipeMat;
        private readonly ComboBox _cmbPipeDn;
        private readonly TextBlock _lblPipeOd;
        private readonly TextBlock _lblPipeElevTitle;
        private readonly TextBox _txtPipeElev;
        private readonly TextBox _txtPipeSlope;
        private readonly TextBlock _lblPipeLen;

        // 3. Reducer panel
        private readonly StackPanel _reducerPanel;
        private readonly ComboBox _cmbRedOldW;
        private readonly ComboBox _cmbRedOldH;
        private readonly ComboBox _cmbRedNewW;
        private readonly ComboBox _cmbRedNewH;
        private readonly ComboBox _cmbRedPlan;
        private readonly ComboBox _cmbRedSec;

        private bool _updating;
        private double _origBodMm = 3200.0;
        private double _origPipeElevMm = 3200.0;
        private double _origPipeSlopePct = 0.0;

        public TopBarMode CurrentMode { get; private set; } = TopBarMode.ReadyDuct;

        public event Action<bool> ManualModeSwitched; // true = Duct, false = Pipe
        public event Action<double, double, double, bool, ReducerPlanAlign, ReducerSectionAlign> DuctValuesCommitted;
        public event Action<double, double, bool, double, bool> PipeValuesCommitted;
        public event Action<double, double, double, double, ReducerPlanAlign, ReducerSectionAlign> ReducerValuesCommitted;

        private static readonly string[] StdDuctSizes =
        {
            "150", "200", "250", "300", "350", "400", "450", "500",
            "550", "600", "700", "800", "900", "1000", "1200", "1400"
        };

        private static readonly string[] StdPipeDns =
        {
            "20", "25", "32", "40", "50", "65", "75", "80",
            "100", "110", "125", "150", "160", "200", "250"
        };

        public MepTopBarControl()
        {
            Height = 38;
            MinHeight = 34;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 27, 36));
            Foreground = WpfBrushes.White;

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 27, 36))
            };

            var mainRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 3, 8, 3)
            };

            // أزرار التبديل السريع بين الصاج والمواسير في الشريط العلوي
            _btnTabDuct = MakeSwitchBtn("Duct", true, () => ManualModeSwitched?.Invoke(true));
            _btnTabPipe = MakeSwitchBtn("Pipe", false, () => ManualModeSwitched?.Invoke(false));
            mainRow.Children.Add(_btnTabDuct);
            mainRow.Children.Add(_btnTabPipe);

            mainRow.Children.Add(MakeDivider());

            _lblModeBadge = new TextBlock
            {
                Text = "DUCT READY",
                FontSize = 11.0,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 220, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            mainRow.Children.Add(_lblModeBadge);

            // ================================================================
            // 1. لوحة معلومات الصاج (Duct Bar)
            // ================================================================
            _ductPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _lblDuctSys = new TextBlock
            {
                Text = "SA",
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 236, 248)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _ductPanel.Children.Add(_lblDuctSys);

            _ductPanel.Children.Add(MakeLbl("W:"));
            _cmbW = MakeEditableCombo(StdDuctSizes, "500", 66, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbW);

            _lblX = MakeLbl("× H:");
            _ductPanel.Children.Add(_lblX);
            _cmbH = MakeEditableCombo(StdDuctSizes, "300", 66, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_cmbH);

            _ductPanel.Children.Add(MakeLbl("BOD:"));
            _txtBod = MakeNumBox("3200", 58, OnDuctCommitTriggered);
            _ductPanel.Children.Add(_txtBod);

            _lblDuctLen = new TextBlock
            {
                Text = "",
                FontSize = 10.9,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 125)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
                Visibility = System.Windows.Visibility.Collapsed
            };
            _ductPanel.Children.Add(_lblDuctLen);

            _lblSmacna = new TextBlock
            {
                Text = "GA24",
                FontSize = 10.9,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 235, 175)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 4, 0)
            };
            _ductPanel.Children.Add(_lblSmacna);

            _autoRedAlignWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            _autoRedAlignWrap.Children.Add(MakeLbl("Reducer:"));
            _cmbAutoPlanAlign = MakeFixedCombo(new[] { "Concentric", "Straight L", "Straight R" }, 0, 86);
            _cmbAutoSecAlign = MakeFixedCombo(new[] { "Top", "Center", "Bottom" }, 2, 66);
            _autoRedAlignWrap.Children.Add(_cmbAutoPlanAlign);
            _autoRedAlignWrap.Children.Add(_cmbAutoSecAlign);
            _ductPanel.Children.Add(_autoRedAlignWrap);

            _ductPanel.Children.Add(MakeActionBtn("Apply", OnDuctCommitTriggered));
            mainRow.Children.Add(_ductPanel);

            // ================================================================
            // 2. لوحة معلومات المواسير (Pipe Bar)
            // ================================================================
            _pipePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = System.Windows.Visibility.Collapsed
            };

            _lblPipeSys = new TextBlock
            {
                Text = "CW",
                FontSize = 11.2,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(150, 225, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _pipePanel.Children.Add(_lblPipeSys);

            _lblPipeMat = new TextBlock
            {
                Text = "PPR",
                FontSize = 10.9,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(200, 214, 232)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _pipePanel.Children.Add(_lblPipeMat);

            _pipePanel.Children.Add(MakeLbl("Ø DN:"));
            _cmbPipeDn = MakeEditableCombo(StdPipeDns, "50", 62, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_cmbPipeDn);

            _lblPipeOd = new TextBlock
            {
                Text = "(OD 50)",
                FontSize = 10.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 235, 175)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 6, 0)
            };
            _pipePanel.Children.Add(_lblPipeOd);

            _lblPipeElevTitle = MakeLbl("COP:");
            _pipePanel.Children.Add(_lblPipeElevTitle);
            _txtPipeElev = MakeNumBox("3200", 58, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_txtPipeElev);

            _pipePanel.Children.Add(MakeLbl("Slope %:"));
            _txtPipeSlope = MakeNumBox("0", 44, OnPipeCommitTriggered);
            _pipePanel.Children.Add(_txtPipeSlope);

            _lblPipeLen = new TextBlock
            {
                Text = "",
                FontSize = 10.9,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 125)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
                Visibility = System.Windows.Visibility.Collapsed
            };
            _pipePanel.Children.Add(_lblPipeLen);

            _pipePanel.Children.Add(MakeActionBtn("Apply", OnPipeCommitTriggered));
            mainRow.Children.Add(_pipePanel);

            // ================================================================
            // 3. لوحة تعديل المسلوب (Reducer Bar)
            // ================================================================
            _reducerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = System.Windows.Visibility.Collapsed
            };

            _reducerPanel.Children.Add(MakeLbl("From W:"));
            _cmbRedOldW = MakeEditableCombo(StdDuctSizes, "500", 62, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedOldW);

            _reducerPanel.Children.Add(MakeLbl("×H:"));
            _cmbRedOldH = MakeEditableCombo(StdDuctSizes, "300", 62, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedOldH);

            _reducerPanel.Children.Add(MakeLbl("→ To W:"));
            _cmbRedNewW = MakeEditableCombo(StdDuctSizes, "400", 62, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewW);

            _reducerPanel.Children.Add(MakeLbl("×H:"));
            _cmbRedNewH = MakeEditableCombo(StdDuctSizes, "300", 62, OnReducerCommitTriggered);
            _reducerPanel.Children.Add(_cmbRedNewH);

            _reducerPanel.Children.Add(MakeLbl("Plan:"));
            _cmbRedPlan = MakeFixedCombo(new[] { "Concentric", "Straight L", "Straight R" }, 0, 84);
            _cmbRedPlan.SelectionChanged += (s, e) => { if (!_updating) OnReducerCommitTriggered(); };
            _reducerPanel.Children.Add(_cmbRedPlan);

            _reducerPanel.Children.Add(MakeLbl("Sec:"));
            _cmbRedSec = MakeFixedCombo(new[] { "Top", "Center", "Bottom" }, 2, 64);
            _cmbRedSec.SelectionChanged += (s, e) => { if (!_updating) OnReducerCommitTriggered(); };
            _reducerPanel.Children.Add(_cmbRedSec);

            _reducerPanel.Children.Add(MakeActionBtn("Update", OnReducerCommitTriggered));
            mainRow.Children.Add(_reducerPanel);

            scroll.Content = mainRow;
            Content = scroll;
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
                SetSwitchVisual(isDuctActive: true);

                if (mode == TopBarMode.DrawingDuct)
                {
                    _lblModeBadge.Text = "DRAW DUCT (AUTO-REDUCER)";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175));
                }
                else if (mode == TopBarMode.SelectedDuct)
                {
                    _lblModeBadge.Text = selCount > 1 ? $"SELECTED DUCTS ({selCount})" : "SELECTED DUCT";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 220, 255));
                }
                else
                {
                    _lblModeBadge.Text = "DUCT SPECS";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 205, 235));
                }

                _lblDuctSys.Text = prefix ?? "SA";
                _cmbW.Text = wMm.ToString("0", CultureInfo.InvariantCulture);
                _cmbH.Text = hMm.ToString("0", CultureInfo.InvariantCulture);
                _lblX.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.Visibility = isRound ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
                _cmbH.IsEnabled = !isRound;
                _txtBod.Text = bodMm.ToString("0", CultureInfo.InvariantCulture);

                if (lengthM.HasValue && lengthM.Value > 0.01)
                {
                    _lblDuctLen.Text = $"L: {lengthM.Value:0.00} m";
                    _lblDuctLen.Visibility = System.Windows.Visibility.Visible;
                }
                else
                {
                    _lblDuctLen.Visibility = System.Windows.Visibility.Collapsed;
                }

                UpdateSmacnaBadge(wMm, hMm, isRound);
                _autoRedAlignWrap.Visibility = mode == TopBarMode.DrawingDuct
                    ? System.Windows.Visibility.Visible
                    : System.Windows.Visibility.Collapsed;

                _ductPanel.Visibility = System.Windows.Visibility.Visible;
                _pipePanel.Visibility = System.Windows.Visibility.Collapsed;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }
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
                SetSwitchVisual(isDuctActive: false);

                if (mode == TopBarMode.DrawingPipe)
                {
                    _lblModeBadge.Text = "DRAW PIPE (AUTO-REDUCER)";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175));
                }
                else if (mode == TopBarMode.SelectedPipe)
                {
                    _lblModeBadge.Text = selCount > 1 ? $"SELECTED PIPES ({selCount})" : "SELECTED PIPE";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 220, 255));
                }
                else
                {
                    _lblModeBadge.Text = "PIPE SPECS";
                    _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 205, 235));
                }

                _lblPipeSys.Text = prefix ?? "CW";
                _lblPipeMat.Text = string.IsNullOrWhiteSpace(material) ? "PPR" : material;
                _cmbPipeDn.Text = dnMm.ToString("0", CultureInfo.InvariantCulture);
                _lblPipeOd.Text = $"(OD {odMm:0} mm)";
                _lblPipeElevTitle.Text = $"{elevRef}:";
                _txtPipeElev.Text = elevMm.ToString("0", CultureInfo.InvariantCulture);
                _txtPipeSlope.Text = slopePct.ToString("0.##", CultureInfo.InvariantCulture);

                if (lengthM.HasValue && lengthM.Value > 0.01)
                {
                    _lblPipeLen.Text = $"L: {lengthM.Value:0.00} m";
                    _lblPipeLen.Visibility = System.Windows.Visibility.Visible;
                }
                else
                {
                    _lblPipeLen.Visibility = System.Windows.Visibility.Collapsed;
                }

                _ductPanel.Visibility = System.Windows.Visibility.Collapsed;
                _pipePanel.Visibility = System.Windows.Visibility.Visible;
                _reducerPanel.Visibility = System.Windows.Visibility.Collapsed;
            }
            finally { _updating = false; }
        }

        public void DisplayReducer(double oldW, double oldH, double newW, double newH, int planAlign, int secAlign)
        {
            _updating = true;
            try
            {
                CurrentMode = TopBarMode.EditReducer;
                SetSwitchVisual(isDuctActive: true);
                _lblModeBadge.Text = "REDUCER (المسلوب)";
                _lblModeBadge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 110));

                _cmbRedOldW.Text = oldW.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedOldH.Text = oldH.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedNewW.Text = newW.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedNewH.Text = newH.ToString("0", CultureInfo.InvariantCulture);
                _cmbRedPlan.SelectedIndex = Math.Max(0, Math.Min(2, planAlign));
                _cmbRedSec.SelectedIndex = Math.Max(0, Math.Min(2, secAlign));

                _ductPanel.Visibility = System.Windows.Visibility.Collapsed;
                _pipePanel.Visibility = System.Windows.Visibility.Collapsed;
                _reducerPanel.Visibility = System.Windows.Visibility.Visible;
            }
            finally { _updating = false; }
        }

        private void SetSwitchVisual(bool isDuctActive)
        {
            _btnTabDuct.Background = new WpfSolidColorBrush(isDuctActive ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(38, 45, 57));
            _btnTabPipe.Background = new WpfSolidColorBrush(!isDuctActive ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(38, 45, 57));
        }

        private void UpdateSmacnaBadge(double wMm, double hMm, bool isRound)
        {
            var cfg = MepFlowSettings.Current;
            var sm = SmacnaGaugeCalculator.Calculate(
                wMm, hMm, isRound ? MepDuctShape.Round : MepDuctShape.Rectangular,
                cfg.DuctPressureClass, cfg.DuctMaterial);
            _lblSmacna.Text = $"GA{sm.GaugeNumber} ({sm.ThicknessMm:0.00}mm)";
        }

        private void OnDuctCommitTriggered()
        {
            if (_updating) return;
            double w = ParsePos(_cmbW.Text, 500.0, 100.0);
            double h = _cmbH.IsEnabled ? ParsePos(_cmbH.Text, 300.0, 100.0) : w;
            double bod = ParseAny(_txtBod.Text, _origBodMm);
            bool bodChanged = Math.Abs(bod - _origBodMm) > 0.5;
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbAutoPlanAlign.SelectedIndex);
            var sAlign = (ReducerSectionAlign)Math.Max(0, _cmbAutoSecAlign.SelectedIndex);

            UpdateSmacnaBadge(w, h, !_cmbH.IsEnabled);
            DuctValuesCommitted?.Invoke(w, h, bod, bodChanged, pAlign, sAlign);
            _origBodMm = bod;
            NativeAcadFocusHelper.ReturnFocusToAutoCad();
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
            NativeAcadFocusHelper.ReturnFocusToAutoCad();
        }

        private void OnReducerCommitTriggered()
        {
            if (_updating) return;
            double oldW = ParsePos(_cmbRedOldW.Text, 500.0, 100.0);
            double oldH = ParsePos(_cmbRedOldH.Text, 300.0, 100.0);
            double newW = ParsePos(_cmbRedNewW.Text, 400.0, 100.0);
            double newH = ParsePos(_cmbRedNewH.Text, 300.0, 100.0);
            var pAlign = (ReducerPlanAlign)Math.Max(0, _cmbRedPlan.SelectedIndex);
            var sAlign = (ReducerSectionAlign)Math.Max(0, _cmbRedSec.SelectedIndex);

            ReducerValuesCommitted?.Invoke(oldW, oldH, newW, newH, pAlign, sAlign);
            NativeAcadFocusHelper.ReturnFocusToAutoCad();
        }

        private static Border MakeDivider() => new Border
        {
            Width = 1,
            Height = 20,
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(65, 76, 94)),
            Margin = new Thickness(7, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        private static Button MakeSwitchBtn(string label, bool active, Action onClick)
        {
            var b = new Button
            {
                Content = label,
                Height = 23,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 3, 0),
                Background = new WpfSolidColorBrush(active ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(38, 45, 57)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(68, 82, 102)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontSize = 11.0,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };
            b.Click += (s, e) =>
            {
                onClick();
                NativeAcadFocusHelper.ReturnFocusToAutoCad();
            };
            return b;
        }

        private static TextBlock MakeLbl(string text) => new TextBlock
        {
            Text = text,
            FontSize = 11.1,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 200, 218)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 3, 0)
        };

        private ComboBox MakeEditableCombo(string[] items, string initial, double w, Action onCommit)
        {
            var cb = new ComboBox
            {
                Width = w,
                Height = 23,
                FontSize = 11.2,
                IsEditable = true,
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
                    NativeAcadFocusHelper.ReturnFocusToAutoCad();
                }
            };
            return cb;
        }

        private static ComboBox MakeFixedCombo(string[] items, int sel, double w)
        {
            var cb = new ComboBox { Width = w, Height = 23, FontSize = 10.9, Margin = new Thickness(0, 0, 4, 0) };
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
                    NativeAcadFocusHelper.ReturnFocusToAutoCad();
                }
            };
            return tb;
        }

        private static Button MakeActionBtn(string caption, Action onClick)
        {
            var b = new Button
            {
                Content = caption,
                Height = 23,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                Foreground = WpfBrushes.White,
                FontSize = 11.1,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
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
    /// المدير المركزي للشريط العلوي الملتصق (Top-Docked PaletteSet):
    /// يفتح ويلتصق تلقائياً أعلى أوتوكاد عند التشغيل، ويبقى ظاهراً دائماً لعرض وتعديل الصاج والمواسير والمساليب!
    /// </summary>
    public static class MepTopDuctBarManager
    {
        private static AcadPaletteSet _topPalette;
        private static MepTopBarControl _barCtrl;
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

                // فتح الشريط العلوي وإلصاقه تلقائياً أعلى مساحة الرسم عند فتح أوتوكاد
                ShowDockedBar(ensureReadyView: true);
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
                if (_topPalette != null)
                {
                    try { _topPalette.Visible = false; } catch { }
                    try { _topPalette.Dispose(); } catch { }
                    _topPalette = null;
                    _barCtrl = null;
                }
                _registered = false;
            }
            catch { }
        }

        public static void ShowDockedBar(bool ensureReadyView = false)
        {
            EnsureTopPalette();
            if (_topPalette != null)
            {
                _topPalette.Visible = true;
                _topPalette.KeepFocus = false;
            }
            if (ensureReadyView && !_isDrawingDuct && !_isDrawingPipe)
                ShowStandbyView();
        }

        private static void EnsureTopPalette()
        {
            if (_topPalette != null && _barCtrl != null) return;

            _topPalette = new AcadPaletteSet("MEP FLOW — Live Bar", new Guid("9B4E2F10-6C8A-4D72-A5E3-31F9C84B20E7"))
            {
                Style = AcadPaletteSetStyles.ShowCloseButton | AcadPaletteSetStyles.Snappable,
                DockEnabled = AcadDockSides.Top | AcadDockSides.Bottom,
                TitleBarLocation = AcadTitleBarLoc.Left,
                KeepFocus = false
            };

            // ضبط ارتفاع رفيع للشريط العلوي عن طريق Reflection للتوافق الكامل مع AutoCAD 2020-2027
            try
            {
                var sizeProp = typeof(AcadPaletteSet).GetProperty("Size");
                var minProp = typeof(AcadPaletteSet).GetProperty("MinimumSize");
                if (sizeProp != null)
                {
                    var sizeType = sizeProp.PropertyType;
                    minProp?.SetValue(_topPalette, Activator.CreateInstance(sizeType, new object[] { 460, 38 }));
                    sizeProp.SetValue(_topPalette, Activator.CreateInstance(sizeType, new object[] { 1080, 44 }));
                }
            }
            catch { }

            _barCtrl = new MepTopBarControl();
            _barCtrl.ManualModeSwitched += OnManualModeSwitched;
            _barCtrl.DuctValuesCommitted += OnDuctValuesCommitted;
            _barCtrl.PipeValuesCommitted += OnPipeValuesCommitted;
            _barCtrl.ReducerValuesCommitted += OnReducerValuesCommitted;

            _topPalette.AddVisual("MEP Live Bar", _barCtrl);
            _topPalette.Dock = AcadDockSides.Top;
            _topPalette.Visible = true;
            _topPalette.KeepFocus = false;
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
            EnsureTopPalette();
            var cfg = MepFlowSettings.Current;
            if (_lastStandbyWasPipe)
            {
                var sys = cfg.GetActivePipeSystem();
                double od = cfg.GetActivePipeOuterDiaMm();
                double elev = cfg.SlopeWhileDrawing ? cfg.StartInvertLevelMm : cfg.PipeElevationMm;
                PipeElevRef eRef = cfg.SlopeWhileDrawing ? PipeElevRef.IL : cfg.PipeElevRef;
                double slope = cfg.SlopeWhileDrawing ? cfg.DrainageSlopePct : 0.0;
                _barCtrl.DisplayPipe(TopBarMode.ReadyPipe, sys.Prefix, cfg.PipeMaterialName, cfg.PipeNominalMm, od, elev, eRef, slope);
            }
            else
            {
                var sys = cfg.GetActiveDuctSystem();
                double w = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctWidthMm;
                double h = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctHeightMm;
                double bod = cfg.ComputeDuctBottomZMm();
                _barCtrl.DisplayDuct(TopBarMode.ReadyDuct, sys.Prefix, w, h, bod, cfg.DuctShape == MepDuctShape.Round);
            }
        }

        private static void OnDocCreated(object sender, DocumentCollectionEventArgs e) => AttachToDoc(e?.Document);
        private static void OnDocActivated(object sender, DocumentCollectionEventArgs e)
        {
            AttachToDoc(e?.Document);
            if (!_isDrawingDuct && !_isDrawingPipe)
                RefreshFromSelection(e?.Document);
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
            try
            {
                if (!string.IsNullOrEmpty(doc.CommandInProgress)) return;

                PromptSelectionResult sel = doc.Editor.SelectImplied();
                if (sel.Status != PromptStatus.OK || sel.Value == null || sel.Value.Count == 0)
                {
                    _selectedDuctIds.Clear();
                    _selectedPipeIds.Clear();
                    _selectedReducerId = ObjectId.Null;
                    // يظل الشريط ظاهراً وملتصقاً فوق في وضع Ready (لا يختفي أبداً!)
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
                    ShowDockedBar();
                    _barCtrl.DisplayDuct(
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
                    ShowDockedBar();
                    firstPipe.TryParsePipeExtra(out double dnMm, out _, out double startDispElev, out _, out int eRefInt);
                    PipeElevRef eRef = (PipeElevRef)Math.Max(0, Math.Min(3, eRefInt));
                    _barCtrl.DisplayPipe(
                        TopBarMode.SelectedPipe,
                        firstPipe.Prefix, firstPipe.Material, dnMm, firstPipe.WidthMm,
                        startDispElev, eRef, firstPipe.SlopePct,
                        lengthM: firstPipe.LengthDrw * dToM,
                        selCount: pipeIds.Count);
                    return;
                }

                _selectedDuctIds.Clear();
                _selectedPipeIds.Clear();
                if (_barCtrl != null && _barCtrl.CurrentMode != TopBarMode.EditReducer)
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
            ShowDockedBar();
            _barCtrl.DisplayDuct(TopBarMode.DrawingDuct, prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void UpdateDrawingBarValues(string prefix, double wMm, double hMm, double bodMm, MepDuctShape shape)
        {
            if (!_isDrawingDuct) return;
            EnsureTopPalette();
            _barCtrl.DisplayDuct(TopBarMode.DrawingDuct, prefix, wMm, hMm, bodMm, shape == MepDuctShape.Round);
        }

        public static void EndDrawingMode()
        {
            _isDrawingDuct = false;
            _pendingDuctDrawUpdate = null;
            // يبقى الشريط ملتصقاً فوق ويعرض معلومات الصاج الذي تم رسمه!
            ShowStandbyView();
        }

        public static bool TryConsumePendingDrawChange(out PendingDrawSizeUpdate update)
        {
            update = _pendingDuctDrawUpdate;
            _pendingDuctDrawUpdate = null;
            return update != null;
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
            ShowDockedBar();
            _barCtrl.DisplayPipe(TopBarMode.DrawingPipe, prefix, material, dnMm, odMm, elevMm, eRef, slopePct);
        }

        public static void UpdatePipeDrawingBarValues(string prefix, string material, double dnMm, double odMm, double elevMm, PipeElevRef eRef, double slopePct)
        {
            if (!_isDrawingPipe) return;
            EnsureTopPalette();
            _barCtrl.DisplayPipe(TopBarMode.DrawingPipe, prefix, material, dnMm, odMm, elevMm, eRef, slopePct);
        }

        public static void EndPipeDrawingMode()
        {
            _isDrawingPipe = false;
            _pendingPipeDrawUpdate = null;
            // يبقى الشريط ملتصقاً فوق ويعرض معلومات المواسير التي تم رسمها!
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
                    ShowDockedBar();
                    _barCtrl.DisplayReducer(oldW, oldH, newW, newH, planAlign, secAlign);
                }
                tr.Commit();
            }
        }

        // =====================================================================
        // معالجة التعديل القادم من الشريط العلوي (Duct / Pipe / Reducer)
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
                // وضع Standby -> تحديث إعدادات الصاج النشطة مباشرة للرسم القادم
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
                            Point3d oldS = def.GetWorldStart(br);
                            Point3d oldE = def.GetWorldEnd(br);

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
                // وضع Standby -> تحديث إعدادات المواسير النشطة مباشرة للرسم القادم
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
    /// أوامر الشريط العلوي الملتصق وتعديل المسلوب
    /// </summary>
    public class MepFlowTopBarCommands
    {
        [CommandMethod("MEPFLOW_TOP_BAR")]
        public void ShowTopDockedBarCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            MepTopDuctBarManager.ShowDockedBar(ensureReadyView: true);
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
