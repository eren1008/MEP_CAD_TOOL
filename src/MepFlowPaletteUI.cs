using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadPaletteSet = Autodesk.AutoCAD.Windows.PaletteSet;
using AcadPaletteSetStyles = Autodesk.AutoCAD.Windows.PaletteSetStyles;
using AcadDockSides = Autodesk.AutoCAD.Windows.DockSides;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public class AddCustomSystemDialog : Window
    {
        private readonly TextBox _txtName;
        private readonly TextBox _txtPrefix;
        private readonly TextBox _txtLayer;
        private readonly ComboBox _cmbColor;

        public MepSystemDef CreatedSystem { get; private set; }

        public AddCustomSystemDialog(string category)
        {
            Title = $"Add Custom {category} System (إضافة نظام وطبقات مخصصة)";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 28, 36));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = $"New {category} System & AutoCAD Layer",
                FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 220, 255)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            _txtName = MakeBox(category == "DUCT" ? "Extract Duct" : "Grey Water");
            _txtPrefix = MakeBox(category == "DUCT" ? "EXT" : "GW");
            _txtLayer = MakeBox(category == "DUCT" ? "M-DUCT-EXT" : "P-PIPE-GW");
            _cmbColor = new ComboBox { Height = 26, Margin = new Thickness(0, 2, 0, 10) };
            _cmbColor.Items.Add("Blue (5)");
            _cmbColor.Items.Add("Green (3)");
            _cmbColor.Items.Add("Red (1)");
            _cmbColor.Items.Add("Yellow (2)");
            _cmbColor.Items.Add("Cyan (4)");
            _cmbColor.Items.Add("Magenta (6)");
            _cmbColor.Items.Add("Orange (30)");
            _cmbColor.SelectedIndex = 4;

            root.Children.Add(new TextBlock { Text = "System Name:", FontSize = 11.5 });
            root.Children.Add(_txtName);
            root.Children.Add(new TextBlock { Text = "Tag Prefix (e.g. SA / CW / EXT):", FontSize = 11.5 });
            root.Children.Add(_txtPrefix);
            root.Children.Add(new TextBlock { Text = "AutoCAD Layer Name:", FontSize = 11.5 });
            root.Children.Add(_txtLayer);
            root.Children.Add(new TextBlock { Text = "Layer Color:", FontSize = 11.5 });
            root.Children.Add(_cmbColor);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button
            {
                Content = "Add System (+)", Width = 120, Height = 32, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 155, 105)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) =>
            {
                short[] colorMap = { 5, 3, 1, 2, 4, 6, 30 };
                CreatedSystem = new MepSystemDef
                {
                    Name = string.IsNullOrWhiteSpace(_txtName.Text) ? "Custom System" : _txtName.Text.Trim(),
                    Category = category,
                    Prefix = string.IsNullOrWhiteSpace(_txtPrefix.Text) ? "SYS" : _txtPrefix.Text.Trim().ToUpperInvariant(),
                    LayerName = string.IsNullOrWhiteSpace(_txtLayer.Text) ? "MEP-CUSTOM" : _txtLayer.Text.Trim().ToUpperInvariant(),
                    ColorIndex = colorMap[Math.Max(0, _cmbColor.SelectedIndex)]
                };
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 75, Height = 32,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(70, 76, 86)), Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            row.Children.Add(btnOk); row.Children.Add(btnCancel);
            root.Children.Add(row);
            Content = root;
        }

        private static TextBox MakeBox(string v) => new TextBox
        {
            Text = v, Height = 25, Margin = new Thickness(0, 2, 0, 8), Padding = new Thickness(6, 2, 6, 2),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 92, 110))
        };
    }

    /// <summary>
    /// اللوحة الجانبية الثابتة (Dockable WPF UserControl) — 7 تبويبات عمودية:
    /// [Duct] | [Pipe] | [Devices] | [Blocks] | [Takeoff] | [Hanger] | [3D Clash]
    /// </summary>
    public class MepFlowSidePanelControl : UserControl
    {
        private readonly Button[] _navBtns = new Button[7];
        private readonly UIElement[] _tabPages = new UIElement[7];
        private readonly ContentControl _pageHost;

        // Duct controls
        private ComboBox _cmbArchUnit, _cmbSizeUnit, _cmbDuctShape, _cmbDuctW, _cmbDuctH, _cmbDuctMat, _cmbDuctPress, _cmbDuctJoint, _cmbDuctSys, _cmbDuctElevRef, _cmbInsulMat, _cmbInsulPos;
        private TextBox _txtDuctElev, _txtInsulThick, _txtFlexDia;
        private CheckBox _chkDuctTag, _chkDuctElevTag, _chkDuctInsul;
        private TextBlock _lblSmacnaLive;

        // Pipe controls
        private ComboBox _cmbPipeCat, _cmbPipeSys, _cmbPipeMat, _cmbPipeJoint, _cmbPipeSched, _cmbPipeDn, _cmbPipeElevRef, _cmbSlopeDir;
        private TextBox _txtPipeElev, _txtSlopePct, _txtStartIl, _txtIlStepM;
        private CheckBox _chkPipeDouble, _chkPipeTag, _chkPipeElevTag, _chkSlopeDraw;

        // Blocks controls
        private ComboBox _cmbBlkDisc;
        private TextBox _txtBlkSearch, _txtBlkSize, _txtBlkNeck, _txtBlkTag;
        private ListBox _lstBlocks;

        // Takeoff & 3D Clash live views
        private TextBlock _lblTakeoffLive;
        private ListBox _lstClashes;
        private TextBox _txtDuctHangerM, _txtPipeHangerM, _txtRodSize, _txtClashClearMm;

        private bool _loading;

        private static readonly (string Disc, string Code, string Name, double DefSize)[] BlockCatalog =
        {
            // HVAC Outlets, Dampers & Units
            ("HVAC", "SCD", "Supply Ceiling Diffuser (4-Way)", 600),
            ("HVAC", "RCD", "Return Ceiling Diffuser", 600),
            ("HVAC", "ECD", "Exhaust Ceiling Diffuser", 600),
            ("HVAC", "SAG", "Supply Sidewall Grille", 500),
            ("HVAC", "RAG", "Return Sidewall Grille", 500),
            ("HVAC", "EAG", "Exhaust Sidewall Grille", 500),
            ("HVAC", "SMG", "Smoke Extract Grille", 600),
            ("HVAC", "VCD", "Volume Control Damper (VCD)", 400),
            ("HVAC", "FD", "Fire Damper (FD — 90 min)", 400),
            ("HVAC", "FSD", "Fire / Smoke Damper (FSD)", 400),
            ("HVAC", "AHU", "Air Handling Unit (AHU)", 1400),
            ("HVAC", "FCU", "Fan Coil Unit (FCU)", 700),
            ("HVAC", "SEF", "Smoke Extract Fan (SEF)", 900),
            ("HVAC", "JET", "Parking Jet Fan", 900),

            // Valves & Cleanout (Moved from Ribbon to System Blocks!)
            ("Valves & Cleanout", "GV", "Gate Valve (Isolation / OS&Y)", 50),
            ("Valves & Cleanout", "BFV", "Butterfly Valve", 100),
            ("Valves & Cleanout", "BV", "Ball Valve (PPR / Water)", 32),
            ("Valves & Cleanout", "CV", "Check Valve / NRV", 50),
            ("Valves & Cleanout", "PRV", "Pressure Reducing Valve (PRV)", 50),
            ("Valves & Cleanout", "STR", "Y-Strainer", 50),
            ("Valves & Cleanout", "CO_VALVE", "Pipe Inline Cleanout (CO)", 100),
            ("Valves & Cleanout", "FLG", "Flange / Union Joint", 80),
            ("Valves & Cleanout", "RISER_UP", "Pipe Riser UP", 80),
            ("Valves & Cleanout", "RISER_DN", "Pipe Riser DOWN", 80),

            // Water Supply Systems
            ("Water Supply", "WM", "Water Meter (WM)", 50),
            ("Water Supply", "WH", "Electric Water Heater (WH)", 500),
            ("Water Supply", "BP", "Booster Pump Set (BP)", 800),
            ("Water Supply", "WT", "Domestic Water Tank (WT)", 1200),
            ("Water Supply", "FIX", "Plumbing Fixture Point (WC/Lav)", 300),

            // Drainage Systems
            ("Drainage", "FD_TRAP", "Floor Drain w/ P-Trap (FD)", 100),
            ("Drainage", "FT", "Floor Trap / Gully Trap (FT)", 100),
            ("Drainage", "CO", "Floor Cleanout (FCO)", 100),
            ("Drainage", "MH", "Inspection Chamber / Manhole (MH)", 600),
            ("Drainage", "GT", "Grease Trap (GT)", 600),
            ("Drainage", "SUMP", "Drainage Sump Pit / Pump", 700),

            // Fire Fighting Systems
            ("Fire", "SPK", "Pendent Sprinkler Head (K-5.6)", 180),
            ("Fire", "FHC", "Fire Hose Cabinet (100 GPM)", 750),
            ("Fire", "ZCV", "Zone Control Valve Assembly", 100),
            ("Fire", "LV", "Landing Valve (2.5\")", 65),
            ("Fire", "FH", "Outdoor Fire Hydrant", 150)
        };

        public MepFlowSidePanelControl()
        {
            MinWidth = 315;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var mainGrid = new Grid();
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // شريط التبويبات العمودي الأيسر (7 أقسام)
            var navPanel = new StackPanel
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(15, 18, 24))
            };
            string[] navLabels = { "Duct", "Pipe", "Devices", "Blocks", "Takeoff", "Hanger", "3D\nClash" };
            for (int i = 0; i < 7; i++)
            {
                int idx = i;
                var b = new Button
                {
                    Content = navLabels[i],
                    Height = 48,
                    Margin = new Thickness(3, 3, 3, 2),
                    FontSize = 11.0,
                    FontWeight = FontWeights.Bold,
                    Foreground = WpfBrushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                b.Click += (s, e) => SwitchTab(idx);
                _navBtns[i] = b;
                navPanel.Children.Add(b);
            }

            var navBorder = new Border
            {
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(50, 58, 72)),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = navPanel
            };
            Grid.SetColumn(navBorder, 0);
            mainGrid.Children.Add(navBorder);

            _pageHost = new ContentControl();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _pageHost
            };
            Grid.SetColumn(scroll, 1);
            mainGrid.Children.Add(scroll);

            _loading = true;
            _tabPages[0] = BuildDuctPage();
            _tabPages[1] = BuildPipePage();
            _tabPages[2] = BuildDevicesPage();
            _tabPages[3] = BuildBlocksPage();
            _tabPages[4] = BuildTakeoffPage();
            _tabPages[5] = BuildHangerPage();
            _tabPages[6] = Build3DClashPage();
            _loading = false;

            Content = mainGrid;
            SwitchTab(0);
            UpdateSmacnaLiveLabel();

            MepFlowLiveResultsStore.ResultsUpdated += () =>
            {
                Dispatcher.BeginInvoke(new Action(RefreshLiveResultsViews));
            };
        }

        private void SwitchTab(int idx)
        {
            _pageHost.Content = _tabPages[idx];
            for (int i = 0; i < 7; i++)
            {
                _navBtns[i].Background = new WpfSolidColorBrush(i == idx
                    ? WpfColor.FromRgb(35, 132, 198)
                    : WpfColor.FromRgb(25, 30, 38));
            }
        }

        // =====================================================================
        // TAB 1: DUCT PAGE
        // =====================================================================
        private UIElement BuildDuctPage()
        {
            var cfg = MepFlowSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("HVAC DUCTWORK (SMACNA BIM)"));

            var uGrid = Make2Col();
            _cmbArchUnit = MakeCombo(new[] { "mm (Millimeters)", "cm (Centimeters)", "m (Meters)" }, (int)cfg.ArchUnit, SyncDuctSettings);
            _cmbSizeUnit = MakeCombo(new[] { "mm", "inch" }, (int)cfg.SizeUnit, SyncDuctSettings);
            AddPair(uGrid, 0, "Arch Unit:", _cmbArchUnit);
            AddPair(uGrid, 1, "Size Unit:", _cmbSizeUnit);
            root.Children.Add(WrapCard("Drawing & Size Units", uGrid));

            var dGrid = Make2Col();
            int r = 0;
            _cmbDuctShape = MakeCombo(new[] { "Rectangular", "Round", "Oval" }, (int)cfg.DuctShape, SyncDuctSettings);
            AddPair(dGrid, r++, "Shape:", _cmbDuctShape);

            string[] stdSizes = { "150", "200", "250", "300", "350", "400", "450", "500", "600", "700", "800", "900", "1000", "1200", "1400" };
            _cmbDuctW = MakeEditableCombo(stdSizes, cfg.DuctWidthMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            _cmbDuctH = MakeEditableCombo(stdSizes, cfg.DuctHeightMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            AddPair(dGrid, r++, "Width / Ø:", _cmbDuctW);
            AddPair(dGrid, r++, "Height H:", _cmbDuctH);

            _cmbDuctMat = MakeCombo(new[] { "Galvanized Steel", "Stainless Steel", "Aluminum", "Pre-Insulated PIR" }, 0, SyncDuctSettings);
            AddPair(dGrid, r++, "Material:", _cmbDuctMat);

            _cmbDuctPress = MakeCombo(new[] { "±1 in.wg (250 Pa)", "±2 in.wg (500 Pa)", "±3 in.wg (750 Pa)", "±4 in.wg (1000 Pa)" }, 0, SyncDuctSettings);
            AddPair(dGrid, r++, "Pressure:", _cmbDuctPress);

            _cmbDuctJoint = MakeCombo(new[] { "S & Drive", "TDF Flange", "Angle Flange", "Slip & Drive" }, 0, SyncDuctSettings);
            AddPair(dGrid, r++, "Joint:", _cmbDuctJoint);

            var sysDock = new DockPanel();
            var btnAddSys = new Button
            {
                Content = "+", Width = 26, Height = 24, Margin = new Thickness(4, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 138, 92)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            DockPanel.SetDock(btnAddSys, Dock.Right);
            btnAddSys.Click += (s, e) =>
            {
                var dlg = new AddCustomSystemDialog("DUCT");
                if (AcadApp.ShowModalWindow(dlg) == true && dlg.CreatedSystem != null)
                {
                    cfg.DuctSystems.Add(dlg.CreatedSystem);
                    _cmbDuctSys.Items.Add(dlg.CreatedSystem.Name);
                    _cmbDuctSys.SelectedIndex = _cmbDuctSys.Items.Count - 1;
                    SyncDuctSettings();
                }
            };
            _cmbDuctSys = MakeCombo(cfg.DuctSystems.Select(x => x.Name).ToArray(), 0, SyncDuctSettings);
            sysDock.Children.Add(btnAddSys);
            sysDock.Children.Add(_cmbDuctSys);
            AddPair(dGrid, r++, "System:", sysDock);

            var ductStack = new StackPanel();
            ductStack.Children.Add(dGrid);
            _lblSmacnaLive = new TextBlock
            {
                FontSize = 11.2, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 238, 175)),
                Margin = new Thickness(0, 5, 0, 2), TextWrapping = TextWrapping.Wrap
            };
            ductStack.Children.Add(_lblSmacnaLive);
            root.Children.Add(WrapCard("Duct Specs & Live SMACNA", ductStack));

            var eGrid = Make2Col();
            _txtDuctElev = MakeText(cfg.DuctElevationMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            _cmbDuctElevRef = MakeCombo(new[] { "BOD", "COD", "TOD" }, (int)cfg.DuctElevRef, SyncDuctSettings);
            AddPair(eGrid, 0, "Elevation (mm):", _txtDuctElev);
            AddPair(eGrid, 1, "Reference:", _cmbDuctElevRef);

            var elevStack = new StackPanel();
            elevStack.Children.Add(eGrid);
            _chkDuctTag = MakeCheck("Auto Tag on Duct", cfg.ShowDuctTag, SyncDuctSettings);
            _chkDuctElevTag = MakeCheck("Show BOD/COD/TOD on Tag", cfg.ShowDuctElevOnTag, SyncDuctSettings);
            elevStack.Children.Add(_chkDuctTag);
            elevStack.Children.Add(_chkDuctElevTag);
            root.Children.Add(WrapCard("Elevation & Auto Tag", elevStack));

            var iGrid = Make2Col();
            _txtInsulThick = MakeText(cfg.DuctInsulThickMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            _cmbInsulMat = MakeCombo(new[] { "Polyethylene Foam", "Fiberglass", "Elastomeric" }, 0, SyncDuctSettings);
            _cmbInsulPos = MakeCombo(new[] { "Outside (Thermal)", "Inside (Acoustic)" }, 0, SyncDuctSettings);
            AddPair(iGrid, 0, "Thickness (mm):", _txtInsulThick);
            AddPair(iGrid, 1, "Material:", _cmbInsulMat);
            AddPair(iGrid, 2, "Position:", _cmbInsulPos);

            var insStack = new StackPanel();
            _chkDuctInsul = MakeCheck("Draw Insulation While Routing", cfg.DuctInsulEnabled, SyncDuctSettings);
            insStack.Children.Add(_chkDuctInsul);
            insStack.Children.Add(iGrid);
            insStack.Children.Add(ActionBtn("Add Insulation to Selected Ducts", WpfColor.FromRgb(185, 115, 35), "MEPFLOW_ADD_DUCT_INSUL"));
            root.Children.Add(WrapCard("Duct Insulation", insStack));

            var flexRow = Make2Col();
            _txtFlexDia = MakeText(cfg.FlexDiaMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            AddPair(flexRow, 0, "Flex Ø (mm):", _txtFlexDia);
            var actStack = new StackPanel();
            actStack.Children.Add(ActionBtn("▶  Draw Duct (Curved Elbows & Menu)", WpfColor.FromRgb(32, 138, 205), "MEPFLOW_DRAW_DUCT"));
            actStack.Children.Add(flexRow);
            actStack.Children.Add(ActionBtn("Draw Flexible Connection", WpfColor.FromRgb(42, 145, 155), "MEPFLOW_DRAW_FLEX"));
            actStack.Children.Add(ActionBtn("Select Network (تحديد الشبكة كاملة)", WpfColor.FromRgb(45, 135, 90), "MEPFLOW_SELECT_NETWORK"));
            actStack.Children.Add(ActionBtn("Select Similar Ducts", WpfColor.FromRgb(70, 82, 102), "MEPFLOW_SELECT_SIMILAR"));
            root.Children.Add(WrapCard("Draw & Network Tools", actStack));

            return root;
        }

        // =====================================================================
        // TAB 2: PIPE & PLUMBING PAGE (Water & Drainage Valves/Cleanout/Accessories Included!)
        // =====================================================================
        private UIElement BuildPipePage()
        {
            var cfg = MepFlowSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("PLUMBING, WATER & DRAINAGE"));

            var pGrid = Make2Col();
            int r = 0;
            _cmbPipeCat = MakeCombo(new[] { "Water Supply", "Drainage", "Fire Fighting", "Chilled Water", "Condensate" }, 0, () =>
            {
                RefreshPipeSystemDropdown();
                SyncPipeSettings();
            });
            AddPair(pGrid, r++, "Network:", _cmbPipeCat);

            var sysDock = new DockPanel();
            var btnAdd = new Button
            {
                Content = "+", Width = 26, Height = 24, Margin = new Thickness(4, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 138, 92)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            DockPanel.SetDock(btnAdd, Dock.Right);
            btnAdd.Click += (s, e) =>
            {
                string cat = _cmbPipeCat.SelectedItem?.ToString() ?? "Water Supply";
                var dlg = new AddCustomSystemDialog(cat);
                if (AcadApp.ShowModalWindow(dlg) == true && dlg.CreatedSystem != null)
                {
                    cfg.PipeSystems.Add(dlg.CreatedSystem);
                    RefreshPipeSystemDropdown();
                    _cmbPipeSys.SelectedItem = dlg.CreatedSystem.Name;
                    SyncPipeSettings();
                }
            };
            _cmbPipeSys = new ComboBox { Height = 24 };
            _cmbPipeSys.SelectionChanged += (s, e) => SyncPipeSettings();
            sysDock.Children.Add(btnAdd);
            sysDock.Children.Add(_cmbPipeSys);
            AddPair(pGrid, r++, "System:", sysDock);

            _cmbPipeMat = MakeCombo(new[] { "PPR", "uPVC", "HDPE", "Galvanized Steel", "Black Steel", "Copper" }, 0, SyncPipeSettings);
            AddPair(pGrid, r++, "Material:", _cmbPipeMat);

            _cmbPipeJoint = MakeCombo(new[] { "Fusion Welded", "Solvent Cement", "Threaded", "Grooved", "Butt Welded", "Brazed" }, 0, SyncPipeSettings);
            AddPair(pGrid, r++, "Joint:", _cmbPipeJoint);

            _cmbPipeSched = MakeCombo(new[] { "PN20", "PN16", "SCH40", "SCH80", "SDR11", "Class 4" }, 0, SyncPipeSettings);
            AddPair(pGrid, r++, "Spec/SDR:", _cmbPipeSched);

            string[] stdDns = { "20", "25", "32", "40", "50", "65", "75", "80", "100", "110", "125", "150", "160", "200", "250" };
            _cmbPipeDn = MakeEditableCombo(stdDns, cfg.PipeNominalMm.ToString("0", CultureInfo.InvariantCulture), SyncPipeSettings);
            AddPair(pGrid, r++, "Diameter Ø:", _cmbPipeDn);

            var pipeStack = new StackPanel();
            pipeStack.Children.Add(pGrid);
            _chkPipeDouble = MakeCheck("Draw as Double-Line (True OD)", cfg.PipeDoubleLine, SyncPipeSettings);
            pipeStack.Children.Add(_chkPipeDouble);
            root.Children.Add(WrapCard("Pipe Classification & Specs", pipeStack));

            var eGrid = Make2Col();
            _txtPipeElev = MakeText(cfg.PipeElevationMm.ToString("0", CultureInfo.InvariantCulture), SyncPipeSettings);
            _cmbPipeElevRef = MakeCombo(new[] { "COP", "BOP", "IL", "TOP" }, (int)cfg.PipeElevRef, SyncPipeSettings);
            AddPair(eGrid, 0, "Elevation (mm):", _txtPipeElev);
            AddPair(eGrid, 1, "Reference:", _cmbPipeElevRef);
            var eStack = new StackPanel();
            eStack.Children.Add(eGrid);
            _chkPipeTag = MakeCheck("Auto Pipe Tag", cfg.ShowPipeTag, SyncPipeSettings);
            _chkPipeElevTag = MakeCheck("Show COP/IL on Tag", cfg.ShowPipeElevOnTag, SyncPipeSettings);
            eStack.Children.Add(_chkPipeTag);
            eStack.Children.Add(_chkPipeElevTag);
            root.Children.Add(WrapCard("Pipe Elevation & Tag", eStack));

            var sGrid = Make2Col();
            _txtSlopePct = MakeText(cfg.DrainageSlopePct.ToString("0.##", CultureInfo.InvariantCulture), SyncPipeSettings);
            _txtStartIl = MakeText(cfg.StartInvertLevelMm.ToString("0", CultureInfo.InvariantCulture), SyncPipeSettings);
            _cmbSlopeDir = MakeCombo(new[] { "High End (Falls -)", "Low End (Rises +)" }, 0, SyncPipeSettings);
            _txtIlStepM = MakeText(cfg.InvertLabelStepM.ToString("0.#", CultureInfo.InvariantCulture), SyncPipeSettings);
            AddPair(sGrid, 0, "Slope (%):", _txtSlopePct);
            AddPair(sGrid, 1, "Start IL (mm):", _txtStartIl);
            AddPair(sGrid, 2, "Start At:", _cmbSlopeDir);
            AddPair(sGrid, 3, "IL Every (m):", _txtIlStepM);

            var slopeStack = new StackPanel();
            _chkSlopeDraw = MakeCheck("Enable Drainage Slope While Drawing", cfg.SlopeWhileDrawing, SyncPipeSettings);
            slopeStack.Children.Add(_chkSlopeDraw);
            slopeStack.Children.Add(sGrid);
            slopeStack.Children.Add(ActionBtn("Apply Slope to Drawn Pipes", WpfColor.FromRgb(140, 75, 185), "MEPFLOW_APPLY_SLOPE"));
            slopeStack.Children.Add(ActionBtn("Remove Invert Levels (IL)", WpfColor.FromRgb(95, 72, 95), "MEPFLOW_REMOVE_IL"));
            root.Children.Add(WrapCard("Drainage Slope Engine (الميول)", slopeStack));

            var actStack = new StackPanel();
            actStack.Children.Add(ActionBtn("▶  Draw Pipe (Curved Elbows & Reducers)", WpfColor.FromRgb(205, 52, 52), "MEPFLOW_DRAW_PIPE"));
            actStack.Children.Add(ActionBtn("Pipe Branch (Tee / Wye 45°)", WpfColor.FromRgb(42, 128, 195), "DRAW_PIPE_BRANCH"));
            actStack.Children.Add(ActionBtn("Valves & Cleanout (GV/BFV/CV/PRV/CO)", WpfColor.FromRgb(175, 72, 48), "INSERT_PIPE_VALVE"));
            actStack.Children.Add(ActionBtn("Drainage Acc. (FD / FT / CO / MH / GT)", WpfColor.FromRgb(135, 68, 165), "INSERT_DRAIN_ACC"));
            actStack.Children.Add(ActionBtn("Water Acc. (Meter / Heater / Pump / Tank)", WpfColor.FromRgb(32, 132, 178), "INSERT_WATER_ACC"));
            actStack.Children.Add(ActionBtn("Pipe Riser (Up / Down)", WpfColor.FromRgb(58, 118, 148), "INSERT_PIPE_RISER"));
            actStack.Children.Add(ActionBtn("Place Sprinkler on Pipe (Armover/Drop)", WpfColor.FromRgb(195, 85, 35), "MEPFLOW_PLACE_SPK_ARMOVER"));
            actStack.Children.Add(ActionBtn("Select Pipe Network (تحديد الشبكة)", WpfColor.FromRgb(45, 135, 90), "MEPFLOW_SELECT_NETWORK"));
            root.Children.Add(WrapCard("Water, Drainage & Valve Tools", actStack));

            RefreshPipeSystemDropdown();
            return root;
        }

        // =====================================================================
        // TAB 3: DEVICES PAGE (HVAC Equipment, Air Terminals, Dampers, Plumbing & Fire Devices!)
        // =====================================================================
        private UIElement BuildDevicesPage()
        {
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("MEP DEVICES & EQUIPMENT"));

            // 1. HVAC Equipment & Air Terminals
            var hvacStack = new StackPanel();
            hvacStack.Children.Add(ActionBtn("AHU / FAHU / FCU (وحدات التكييف)", WpfColor.FromRgb(34, 132, 196), "INSERT_AHU"));
            hvacStack.Children.Add(ActionBtn("Smoke / Axial / Jet Fan (مراوح الدخان)", WpfColor.FromRgb(185, 65, 55), "INSERT_SEF"));
            hvacStack.Children.Add(ActionBtn("Ceiling Diffuser (SCD / RCD / ECD)", WpfColor.FromRgb(42, 145, 168), "INSERT_CEILING_DIFF"));
            hvacStack.Children.Add(ActionBtn("Sidewall Grille (SAG / RAG / EAG / SMG)", WpfColor.FromRgb(48, 128, 165), "INSERT_SIDE_GRILLE"));
            hvacStack.Children.Add(ActionBtn("Volume Control Damper (VCD)", WpfColor.FromRgb(45, 142, 95), "INSERT_VCD"));
            hvacStack.Children.Add(ActionBtn("Fire Damper (FD) — 90 min", WpfColor.FromRgb(195, 58, 48), "INSERT_FD"));
            hvacStack.Children.Add(ActionBtn("Fire / Smoke Damper (FSD)", WpfColor.FromRgb(175, 48, 72), "INSERT_FSD"));
            root.Children.Add(WrapCard("HVAC Equipment, Terminals & Dampers", hvacStack));

            // 2. Plumbing, Water Supply & Drainage Devices
            var plumbStack = new StackPanel();
            plumbStack.Children.Add(ActionBtn("Valves & Cleanout (GV / BFV / BV / CV / CO)", WpfColor.FromRgb(175, 78, 45), "INSERT_PIPE_VALVE"));
            plumbStack.Children.Add(ActionBtn("Water Devices (Booster Pump / Heater / Tank / WM)", WpfColor.FromRgb(32, 132, 185), "INSERT_WATER_ACC"));
            plumbStack.Children.Add(ActionBtn("Drainage Devices (FD / FT / CO / MH / GT / Sump)", WpfColor.FromRgb(138, 68, 165), "INSERT_DRAIN_ACC"));
            plumbStack.Children.Add(ActionBtn("Pipe Riser Symbol (Up / Down)", WpfColor.FromRgb(55, 118, 148), "INSERT_PIPE_RISER"));
            plumbStack.Children.Add(ActionBtn("Pipe Branch Fitting (Tee / Wye)", WpfColor.FromRgb(65, 102, 145), "DRAW_PIPE_BRANCH"));
            root.Children.Add(WrapCard("Plumbing, Water & Drainage Devices", plumbStack));

            // 3. Fire Protection Devices
            var fireStack = new StackPanel();
            fireStack.Children.Add(ActionBtn("Connected Sprinkler (Armover / Drop Tee)", WpfColor.FromRgb(205, 52, 52), "MEPFLOW_PLACE_SPK_ARMOVER"));
            fireStack.Children.Add(ActionBtn("Fire Valves (OS&Y / Check / Alarm / PRV)", WpfColor.FromRgb(175, 45, 45), "INSERT_FIRE_VALVE"));
            fireStack.Children.Add(ActionBtn("ZCV Assembly (Zone Control Valve)", WpfColor.FromRgb(165, 55, 45), "INSERT_ZCV"));
            fireStack.Children.Add(ActionBtn("FHC / Landing Valve / Hydrant", WpfColor.FromRgb(185, 65, 45), "INSERT_FIRE_EQ"));
            fireStack.Children.Add(ActionBtn("Fire Pump Set (Electric + Diesel + Jockey)", WpfColor.FromRgb(150, 42, 42), "INSERT_FIRE_PUMP"));
            root.Children.Add(WrapCard("Fire Protection Devices", fireStack));

            return root;
        }

        // =====================================================================
        // TAB 4: BLOCKS LIBRARY (HVAC / Valves & Cleanout / Water Supply / Drainage / Fire)
        // =====================================================================
        private UIElement BuildBlocksPage()
        {
            var cfg = MepFlowSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("SMART MEP BLOCKS LIBRARY"));

            var fGrid = Make2Col();
            _cmbBlkDisc = MakeCombo(new[] { "All", "HVAC", "Valves & Cleanout", "Water Supply", "Drainage", "Fire" }, 0, FilterBlockList);
            _txtBlkSearch = MakeText("", FilterBlockList);
            AddPair(fGrid, 0, "System:", _cmbBlkDisc);
            AddPair(fGrid, 1, "Search:", _txtBlkSearch);
            root.Children.Add(fGrid);

            _lstBlocks = new ListBox
            {
                Height = 225, Margin = new Thickness(0, 6, 0, 8),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 35, 44)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92))
            };
            _lstBlocks.SelectionChanged += (s, e) =>
            {
                if (_lstBlocks.SelectedItem is string item)
                {
                    string code = item.Split('|')[0].Trim();
                    var found = BlockCatalog.FirstOrDefault(x => x.Code == code);
                    if (!string.IsNullOrEmpty(found.Code))
                    {
                        cfg.SelectedBlockCode = found.Code;
                        cfg.SelectedBlockDiscipline = found.Disc;
                        _txtBlkSize.Text = found.DefSize.ToString("0", CultureInfo.InvariantCulture);
                        _txtBlkTag.Text = $"{found.Code}-01";
                    }
                }
            };
            root.Children.Add(_lstBlocks);

            var pGrid = Make2Col();
            _txtBlkSize = MakeText(cfg.SelectedBlockSizeMm.ToString("0", CultureInfo.InvariantCulture), SyncBlockSettings);
            _txtBlkNeck = MakeText(cfg.SelectedBlockNeckMm.ToString("0", CultureInfo.InvariantCulture), SyncBlockSettings);
            _txtBlkTag = MakeText(cfg.SelectedBlockTag, SyncBlockSettings);
            AddPair(pGrid, 0, "Size (mm):", _txtBlkSize);
            AddPair(pGrid, 1, "Neck (mm):", _txtBlkNeck);
            AddPair(pGrid, 2, "Tag Label:", _txtBlkTag);
            root.Children.Add(WrapCard("Block Properties", pGrid));

            root.Children.Add(ActionBtn("Place on Duct / Pipe (ربط بالمسار)", WpfColor.FromRgb(35, 148, 205), "MEPFLOW_PLACE_BLOCK_HOST"));
            root.Children.Add(ActionBtn("Place Free in Plan (وضع حر)", WpfColor.FromRgb(45, 138, 95), "MEPFLOW_PLACE_BLOCK_FREE"));

            FilterBlockList();
            return root;
        }

        // =====================================================================
        // TAB 5: TAKEOFF PAGE
        // =====================================================================
        private UIElement BuildTakeoffPage()
        {
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("QUANTITIES TAKEOFF & SMACNA BOQ"));

            root.Children.Add(ActionBtn("▶  Run Takeoff & Insert CAD Table", WpfColor.FromRgb(35, 155, 105), "MEPFLOW_TAKEOFF"));
            root.Children.Add(ActionBtn("Export Takeoff BOQ to Excel (CSV)", WpfColor.FromRgb(42, 122, 198), "MEPFLOW_EXPORT_TAKEOFF_CSV"));

            _lblTakeoffLive = new TextBlock
            {
                Text = "Click 'Run Takeoff' to calculate:\n• Duct Sheet Metal Area (m²) & Weight (kg SMACNA)\n• Duct Thermal/Acoustic Insulation (m²)\n• Flexible Ducts (m)\n• Pipe Lengths by System & DN (m)\n• Air Terminals, Valves, Sprinklers & Hangers",
                FontSize = 11.5, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 228, 245)),
                TextWrapping = TextWrapping.Wrap, LineHeight = 18
            };
            root.Children.Add(WrapCard("Live Takeoff Summary", _lblTakeoffLive));
            return root;
        }

        // =====================================================================
        // TAB 6: HANGER PAGE
        // =====================================================================
        private UIElement BuildHangerPage()
        {
            var cfg = MepFlowSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("AUTO DUCT & PIPE HANGERS"));

            var g = Make2Col();
            _txtDuctHangerM = MakeText(cfg.DuctHangerSpacingM.ToString("0.#", CultureInfo.InvariantCulture), SyncHangerSettings);
            _txtPipeHangerM = MakeText(cfg.PipeHangerSpacingM.ToString("0.#", CultureInfo.InvariantCulture), SyncHangerSettings);
            _txtRodSize = MakeText(cfg.HangerRodSize, SyncHangerSettings);
            AddPair(g, 0, "Duct Space (m):", _txtDuctHangerM);
            AddPair(g, 1, "Pipe Space (m):", _txtPipeHangerM);
            AddPair(g, 2, "Rod Size:", _txtRodSize);
            root.Children.Add(WrapCard("SMACNA / NFPA Support Spacing", g));

            root.Children.Add(ActionBtn("▶  Place Hangers on Selected Runs", WpfColor.FromRgb(185, 125, 35), "MEPFLOW_PLACE_HANGERS"));
            return root;
        }

        // =====================================================================
        // TAB 7: 3D VIEW & CLASH DETECTION PAGE
        // =====================================================================
        private UIElement Build3DClashPage()
        {
            var cfg = MepFlowSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("3D BIM VIEW & CLASH DETECTION"));

            var g = Make2Col();
            _txtClashClearMm = MakeText(cfg.ClashClearanceMm.ToString("0", CultureInfo.InvariantCulture), () =>
            {
                cfg.ClashClearanceMm = ParseNonNeg(_txtClashClearMm.Text, 25.0);
            });
            AddPair(g, 0, "Clearance (mm):", _txtClashClearMm);
            root.Children.Add(WrapCard("3D Clash Tolerance", g));

            root.Children.Add(ActionBtn("▶  Generate 3D Model View (Solids)", WpfColor.FromRgb(35, 145, 210), "MEPFLOW_3D_VIEW"));
            root.Children.Add(ActionBtn("⚠  Run 3D Clash Detection", WpfColor.FromRgb(205, 48, 48), "MEPFLOW_CLASH_CHECK"));
            root.Children.Add(ActionBtn("Clear 3D Model & Clash Markers", WpfColor.FromRgb(80, 86, 98), "MEPFLOW_CLEAR_3D"));

            root.Children.Add(new TextBlock
            {
                Text = "Detected 3D Clashes (Click any clash to Zoom):",
                FontSize = 11.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 195, 105)),
                Margin = new Thickness(0, 8, 0, 4)
            });

            _lstClashes = new ListBox
            {
                Height = 230,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 35, 44)),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 150, 140)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(160, 60, 60))
            };
            _lstClashes.SelectionChanged += (s, e) =>
            {
                int idx = _lstClashes.SelectedIndex;
                if (idx >= 0 && idx < MepFlowLiveResultsStore.LastClashes.Count)
                {
                    var clash = MepFlowLiveResultsStore.LastClashes[idx];
                    MepFlow3DClashAndTakeoffCommands.ZoomToClashLocation(AcadApp.DocumentManager.MdiActiveDocument, clash.Location);
                }
            };
            root.Children.Add(_lstClashes);
            return root;
        }

        // =====================================================================
        // State Synchronization & Helpers
        // =====================================================================
        private void SyncDuctSettings()
        {
            if (_loading) return;
            var cfg = MepFlowSettings.Current;
            cfg.ArchUnit = (ArchUnitMode)Math.Max(0, _cmbArchUnit.SelectedIndex);
            cfg.SizeUnit = (SizeUnitMode)Math.Max(0, _cmbSizeUnit.SelectedIndex);
            cfg.DuctShape = (MepDuctShape)Math.Max(0, _cmbDuctShape.SelectedIndex);
            cfg.DuctWidthMm = ParsePos(_cmbDuctW.Text, 500.0);
            cfg.DuctHeightMm = ParsePos(_cmbDuctH.Text, 300.0);
            if (cfg.DuctShape == MepDuctShape.Round) cfg.DuctDiaMm = cfg.DuctWidthMm;
            cfg.DuctMaterial = _cmbDuctMat.SelectedItem?.ToString() ?? "Galvanized Steel";
            cfg.DuctPressureClass = _cmbDuctPress.SelectedItem?.ToString() ?? "±1 in.wg (250 Pa)";
            cfg.DuctJointType = _cmbDuctJoint.SelectedItem?.ToString() ?? "S & Drive";
            cfg.DuctSystemName = _cmbDuctSys.SelectedItem?.ToString() ?? "Supply Air";
            cfg.DuctElevationMm = ParseAny(_txtDuctElev.Text, 3200.0);
            cfg.DuctElevRef = (DuctElevRef)Math.Max(0, _cmbDuctElevRef.SelectedIndex);
            cfg.ShowDuctTag = _chkDuctTag.IsChecked == true;
            cfg.ShowDuctElevOnTag = _chkDuctElevTag.IsChecked == true;
            cfg.DuctInsulEnabled = _chkDuctInsul.IsChecked == true;
            cfg.DuctInsulThickMm = ParsePos(_txtInsulThick.Text, 25.0);
            cfg.DuctInsulMaterial = _cmbInsulMat.SelectedItem?.ToString() ?? "Polyethylene Foam";
            cfg.DuctInsulPosition = (DuctInsulPos)Math.Max(0, _cmbInsulPos.SelectedIndex);
            cfg.FlexDiaMm = ParsePos(_txtFlexDia.Text, 250.0);

            UpdateSmacnaLiveLabel();
        }

        private void UpdateSmacnaLiveLabel()
        {
            if (_lblSmacnaLive == null) return;
            var cfg = MepFlowSettings.Current;
            var sm = SmacnaGaugeCalculator.Calculate(cfg.DuctWidthMm, cfg.DuctHeightMm, cfg.DuctShape, cfg.DuctPressureClass, cfg.DuctMaterial);
            _lblSmacnaLive.Text = $"✓ {sm.DisplaySummary}";
        }

        private void RefreshPipeSystemDropdown()
        {
            if (_cmbPipeSys == null || _cmbPipeCat == null) return;
            string cat = _cmbPipeCat.SelectedItem?.ToString() ?? "Water Supply";
            var matching = MepFlowSettings.Current.PipeSystems.Where(x => x.Category == cat).ToList();
            _cmbPipeSys.Items.Clear();
            foreach (var m in matching) _cmbPipeSys.Items.Add(m.Name);
            if (_cmbPipeSys.Items.Count > 0) _cmbPipeSys.SelectedIndex = 0;

            if (cat == "Drainage") { _cmbPipeMat.SelectedIndex = 1; _cmbPipeElevRef.SelectedIndex = 2; }
            else if (cat == "Fire Fighting") { _cmbPipeMat.SelectedIndex = 4; _cmbPipeElevRef.SelectedIndex = 0; }
            else if (cat == "Water Supply") { _cmbPipeMat.SelectedIndex = 0; _cmbPipeElevRef.SelectedIndex = 0; }
        }

        private void SyncPipeSettings()
        {
            if (_loading) return;
            var cfg = MepFlowSettings.Current;
            cfg.PipeCategory = _cmbPipeCat.SelectedItem?.ToString() ?? "Water Supply";
            if (_cmbPipeSys.SelectedItem != null) cfg.PipeSystemName = _cmbPipeSys.SelectedItem.ToString();
            cfg.PipeMaterialName = _cmbPipeMat.SelectedItem?.ToString() ?? "PPR";
            cfg.PipeJointType = _cmbPipeJoint.SelectedItem?.ToString() ?? "Fusion Welded";
            cfg.PipeSchedule = _cmbPipeSched.SelectedItem?.ToString() ?? "PN20";
            cfg.PipeNominalMm = ParsePos(_cmbPipeDn.Text, 50.0);
            cfg.PipeDoubleLine = _chkPipeDouble.IsChecked == true;
            cfg.PipeElevationMm = ParseAny(_txtPipeElev.Text, 3200.0);
            cfg.PipeElevRef = (PipeElevRef)Math.Max(0, _cmbPipeElevRef.SelectedIndex);
            cfg.ShowPipeTag = _chkPipeTag.IsChecked == true;
            cfg.ShowPipeElevOnTag = _chkPipeElevTag.IsChecked == true;
            cfg.SlopeWhileDrawing = _chkSlopeDraw.IsChecked == true;
            cfg.DrainageSlopePct = ParsePos(_txtSlopePct.Text, 1.0);
            cfg.StartInvertLevelMm = ParseAny(_txtStartIl.Text, -500.0);
            cfg.StartAtHighEnd = _cmbSlopeDir.SelectedIndex == 0;
            cfg.InvertLabelStepM = ParsePos(_txtIlStepM.Text, 5.0);
        }

        private void FilterBlockList()
        {
            if (_lstBlocks == null) return;
            string disc = _cmbBlkDisc?.SelectedItem?.ToString() ?? "All";
            string q = (_txtBlkSearch?.Text ?? "").Trim().ToUpperInvariant();
            _lstBlocks.Items.Clear();
            foreach (var b in BlockCatalog)
            {
                if (disc != "All" && b.Disc != disc) continue;
                if (!string.IsNullOrEmpty(q) && !b.Code.ToUpperInvariant().Contains(q) && !b.Name.ToUpperInvariant().Contains(q)) continue;
                _lstBlocks.Items.Add($"{b.Code,-9} | {b.Name} [{b.Disc}]");
            }
            if (_lstBlocks.Items.Count > 0) _lstBlocks.SelectedIndex = 0;
        }

        private void SyncBlockSettings()
        {
            if (_loading) return;
            var cfg = MepFlowSettings.Current;
            cfg.SelectedBlockSizeMm = ParsePos(_txtBlkSize.Text, 600.0);
            cfg.SelectedBlockNeckMm = ParsePos(_txtBlkNeck.Text, 300.0);
            cfg.SelectedBlockTag = _txtBlkTag.Text?.Trim() ?? "";
        }

        private void SyncHangerSettings()
        {
            if (_loading) return;
            var cfg = MepFlowSettings.Current;
            cfg.DuctHangerSpacingM = ParsePos(_txtDuctHangerM.Text, 2.4);
            cfg.PipeHangerSpacingM = ParsePos(_txtPipeHangerM.Text, 2.0);
            cfg.HangerRodSize = _txtRodSize.Text?.Trim() ?? "M10";
        }

        private void RefreshLiveResultsViews()
        {
            var sum = MepFlowLiveResultsStore.LastTakeoff;
            if (sum != null && _lblTakeoffLive != null && sum.Rows.Count > 0)
            {
                _lblTakeoffLive.Text =
                    $"• Duct Sheet Area : {sum.TotalDuctAreaM2:0.1} m²\n" +
                    $"• Duct Weight     : {sum.TotalDuctWeightKg:0.0} kg (SMACNA)\n" +
                    $"• Insulation Area : {sum.TotalInsulAreaM2:0.1} m²\n" +
                    $"• Flexible Ducts  : {sum.TotalFlexLenM:0.1} m\n" +
                    $"• Total Piping    : {sum.TotalPipeLenM:0.1} m\n" +
                    $"• Terminals/Eq.   : {sum.TotalBlocks} Nos  |  Hangers: {sum.TotalHangers} Nos";
            }

            if (_lstClashes != null)
            {
                _lstClashes.Items.Clear();
                if (MepFlowLiveResultsStore.LastClashes.Count == 0)
                    _lstClashes.Items.Add("✓ 0 Clashes Detected.");
                else
                    foreach (var c in MepFlowLiveResultsStore.LastClashes)
                        _lstClashes.Items.Add(c.Summary);
            }
        }

        private static void RunCadCmd(string cmd)
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
                doc.SendStringToExecute("\x03\x03" + cmd + " ", true, false, true);
        }

        private static TextBlock SectionHeader(string t) => new TextBlock
        {
            Text = t, FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(110, 215, 255)),
            Margin = new Thickness(0, 0, 0, 8)
        };

        private static Border WrapCard(string title, UIElement body)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title, FontSize = 11.2, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 110)),
                Margin = new Thickness(0, 0, 0, 5)
            });
            sp.Children.Add(body);
            return new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(29, 34, 43)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(56, 65, 80)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 7, 9, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Child = sp
            };
        }

        private static Grid Make2Col()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private static void AddPair(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 224, 236)) };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private static ComboBox MakeCombo(string[] items, int sel, Action onChange)
        {
            var cb = new ComboBox { Height = 24, FontSize = 11.2 };
            foreach (var it in items) cb.Items.Add(it);
            if (items.Length > 0) cb.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, sel));
            cb.SelectionChanged += (s, e) => onChange();
            return cb;
        }

        private static ComboBox MakeEditableCombo(string[] items, string text, Action onChange)
        {
            var cb = new ComboBox { Height = 24, IsEditable = true, FontSize = 11.2 };
            foreach (var it in items) cb.Items.Add(it);
            cb.Text = text;
            cb.SelectionChanged += (s, e) => onChange();
            cb.LostFocus += (s, e) => onChange();
            return cb;
        }

        private static TextBox MakeText(string val, Action onChange)
        {
            var tb = new TextBox
            {
                Text = val, Height = 24, FontSize = 11.2, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(5, 0, 5, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(78, 90, 108))
            };
            tb.TextChanged += (s, e) => onChange();
            return tb;
        }

        private static CheckBox MakeCheck(string text, bool isChk, Action onChange)
        {
            var ck = new CheckBox
            {
                Content = text, IsChecked = isChk, FontSize = 11.2,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 230, 240)),
                Margin = new Thickness(0, 3, 0, 3)
            };
            ck.Checked += (s, e) => onChange();
            ck.Unchecked += (s, e) => onChange();
            return ck;
        }

        private static Button ActionBtn(string label, WpfColor col, string cadCmd)
        {
            var b = new Button
            {
                Content = label, Height = 31, Margin = new Thickness(0, 3, 0, 3),
                Background = new WpfSolidColorBrush(col), Foreground = WpfBrushes.White,
                FontSize = 11.3, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => RunCadCmd(cadCmd);
            return b;
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
        private static double ParseNonNeg(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0) ? v : fb;
        private static double ParseAny(string t, double fb) =>
            double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fb;
    }

    public class MepFlowPaletteCommands
    {
        private static AcadPaletteSet _paletteSet;
        private static MepFlowSidePanelControl _panelCtrl;

        [CommandMethod("MEP_FLOW_PANEL")]
        public void ShowOrToggleMepFlowPalette()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;

            if (_paletteSet == null)
            {
                _paletteSet = new AcadPaletteSet("MEP FLOW — HVAC & Plumbing BIM", new Guid("7F3A1D4B-9C2E-4A8F-B1E6-8824D0C5A910"))
                {
                    Style = AcadPaletteSetStyles.ShowAutoHideButton | AcadPaletteSetStyles.ShowCloseButton | AcadPaletteSetStyles.Snappable,
                    DockEnabled = AcadDockSides.Left | AcadDockSides.Right
                };
                _panelCtrl = new MepFlowSidePanelControl();
                _paletteSet.AddVisual("MEP FLOW", _panelCtrl);
                _paletteSet.Dock = AcadDockSides.Left;
            }

            _paletteSet.Visible = true;
            _paletteSet.KeepFocus = false;
        }
    }
}
