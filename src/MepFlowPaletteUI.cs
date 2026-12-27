using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)), Foreground = WpfBrushes.White,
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
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(60, 68, 80)), Foreground = WpfBrushes.White,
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
    /// اللوحة الجانبية الموحدة (Dockable WPF Side Panel) — 11 تبويباً عمودياً موحداً:
    /// [Duct] [Pipe] [Devices] [Blocks] [Fire] [Alarm] [Life Safety] [Legend] [Takeoff] [Hanger] [3D Clash]
    /// </summary>
    public class MepFlowSidePanelControl : UserControl
    {
        private const int TabCount = 12;
        private readonly Button[] _navBtns = new Button[TabCount];
        private readonly UIElement[] _tabPages = new UIElement[TabCount];
        private readonly ContentControl _pageHost;

        // Unified Neutral High-Contrast Colors
        private static readonly WpfColor NeutralBtnBg = WpfColor.FromRgb(43, 51, 64);
        private static readonly WpfColor NeutralBtnBorder = WpfColor.FromRgb(74, 87, 107);
        private static readonly WpfColor PrimaryAccentBg = WpfColor.FromRgb(30, 117, 184);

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
        private TextBox _txtBlkSearch, _txtBlkSize, _txtBlkNeck, _txtBlkElev, _txtBlkTag;
        private ListBox _lstBlocks;

        // Takeoff & 3D Clash live views
        private TextBlock _lblTakeoffLive;
        private ListBox _lstClashes;
        private TextBox _txtDuctHangerM, _txtPipeHangerM, _txtRodSize, _txtClashClearMm;

        // Revit-Style Room Boundary tab controls
        private TextBlock _lblRoomWallLayers, _lblRoomDoorLayers, _lblRoomScheduleStats;
        private TextBox _txtRoomPrefix, _txtRoomStartNum, _txtRoomMinArea, _txtRoomMaxDoorM;
        private ComboBox _cmbRoomUnits;
        private DataGrid _dgRoomSchedule;
        private bool _isEditingRoomCell;

        private bool _loading;
        private Border _modeBanner;
        private TextBlock _lblModeBanner;
        private Border _autoDesignRoomsCard;
        private Button _btnModeDesign;
        private Button _btnModeShop;

        private static readonly (string Disc, string Code, string Name, double DefSize)[] BlockCatalog =
        {
            ("HVAC", "SCD", "Supply Ceiling Diffuser (4-Way)", 600),
            ("HVAC", "RCD", "Return Ceiling Diffuser", 600),
            ("HVAC", "ECD", "Exhaust Ceiling Diffuser", 600),
            ("HVAC", "SAG", "Supply Sidewall Grille", 500),
            ("HVAC", "LSG", "Low Supply Grille (LSG — ليفل منخفض)", 600),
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

            ("Water Supply", "WM", "Water Meter (WM)", 50),
            ("Water Supply", "WH", "Electric Water Heater (WH)", 500),
            ("Water Supply", "BP", "Booster Pump Set (BP)", 800),
            ("Water Supply", "WT", "Domestic Water Tank (WT)", 1200),
            ("Water Supply", "FIX", "Plumbing Fixture Point (WC/Lav)", 300),

            ("Drainage", "FD_TRAP", "Floor Drain w/ P-Trap (FD)", 100),
            ("Drainage", "FT", "Floor Trap / Gully Trap (FT)", 100),
            ("Drainage", "CO", "Floor Cleanout (FCO)", 100),
            ("Drainage", "MH", "Inspection Chamber / Manhole (MH)", 600),
            ("Drainage", "GT", "Grease Trap (GT)", 600),
            ("Drainage", "SUMP", "Drainage Sump Pit / Pump", 700),

            ("Fire", "SPK", "Pendent Sprinkler Head (K-5.6)", 180),
            ("Fire", "FHC", "Fire Hose Cabinet (100 GPM)", 750),
            ("Fire", "ZCV", "Zone Control Valve Assembly", 100),
            ("Fire", "LV", "Landing Valve (2.5\")", 65),
            ("Fire", "FH", "Outdoor Fire Hydrant", 150)
        };

        public MepFlowSidePanelControl()
        {
            MinWidth = 320;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var mainGrid = new Grid();
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var navPanel = new StackPanel
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(15, 18, 24))
            };
            string[] navLabels =
            {
                "Duct", "Pipe", "Rooms", "Devices", "Blocks",
                "Fire", "Alarm", "Life\nSafety", "Legend",
                "Takeoff", "Hanger", "3D\nClash"
            };
            for (int i = 0; i < TabCount; i++)
            {
                int idx = i;
                var b = new Button
                {
                    Content = navLabels[i],
                    Height = 38,
                    Margin = new Thickness(3, 2.5, 3, 1.5),
                    FontSize = 10.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = WpfBrushes.White,
                    BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(48, 56, 70)),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                b.Click += (s, e) => SwitchTab(idx);
                _navBtns[i] = b;
                navPanel.Children.Add(b);
            }

            var navScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = navPanel
            };
            var navBorder = new Border
            {
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(50, 58, 72)),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = navScroll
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
            _tabPages[2] = BuildRoomsRevitPage();
            _tabPages[3] = BuildDevicesPage();
            _tabPages[4] = BuildBlocksPage();
            _tabPages[5] = BuildFireFightingTabPage();
            _tabPages[6] = BuildFireAlarmTabPage();
            _tabPages[7] = BuildLifeSafetyTabPage();
            _tabPages[8] = BuildLegendsTabPage();
            _tabPages[9] = BuildTakeoffPage();
            _tabPages[10] = BuildHangerPage();
            _tabPages[11] = Build3DClashPage();
            _loading = false;

            // Workspace Mode Top Banner (Strict Design vs Shop Drawing Switcher)
            var shellGrid = new Grid();
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bannerStack = new StackPanel();
            _lblModeBanner = new TextBlock
            {
                Text = "🏗️ DESIGN CONSULTANT MODE",
                FontSize = 11.0,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 5)
            };
            bannerStack.Children.Add(_lblModeBanner);

            var modeBtnGrid = new Grid();
            modeBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _btnModeDesign = new Button
            {
                Content = "🏗️ التصميم الاستشاري",
                Height = 26,
                Margin = new Thickness(0, 0, 3, 0),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(1),
                FontSize = 10.6,
                FontWeight = FontWeights.Bold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnModeDesign.Click += (s, e) =>
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToDesignMode();
                HvacDuctPlugin.UI.StatusBarModeIndicator.UpdateDisplay();
                ApplyWorkspaceModeVisibility();
            };
            Grid.SetColumn(_btnModeDesign, 0);
            modeBtnGrid.Children.Add(_btnModeDesign);

            _btnModeShop = new Button
            {
                Content = "🔧 الشوب دروينج",
                Height = 26,
                Margin = new Thickness(3, 0, 0, 0),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(1),
                FontSize = 10.6,
                FontWeight = FontWeights.Bold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnModeShop.Click += (s, e) =>
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToShopDrawingMode();
                HvacDuctPlugin.UI.StatusBarModeIndicator.UpdateDisplay();
                ApplyWorkspaceModeVisibility();
            };
            Grid.SetColumn(_btnModeShop, 1);
            modeBtnGrid.Children.Add(_btnModeShop);
            bannerStack.Children.Add(modeBtnGrid);

            _modeBanner = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(25, 92, 150)),
                Padding = new Thickness(8, 5, 8, 5),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(55, 70, 92)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = bannerStack
            };
            Grid.SetRow(_modeBanner, 0);
            shellGrid.Children.Add(_modeBanner);

            Grid.SetRow(mainGrid, 1);
            shellGrid.Children.Add(mainGrid);

            Content = shellGrid;
            SwitchTab(0);
            UpdateSmacnaLiveLabel();
            ApplyWorkspaceModeVisibility();

            WorkspaceModeManager.ModeChanged += _ =>
            {
                Dispatcher.BeginInvoke(new Action(ApplyWorkspaceModeVisibility));
            };

            MepFlowLiveResultsStore.ResultsUpdated += () =>
            {
                Dispatcher.BeginInvoke(new Action(RefreshLiveResultsViews));
            };
            RevitRoomLiveStore.RoomsChanged += () =>
            {
                Dispatcher.BeginInvoke(new Action(RefreshRoomScheduleGrid));
            };
            RevitRoomSettings.Current.LayerFiltersChanged += () =>
            {
                Dispatcher.BeginInvoke(new Action(RefreshRoomLayerLabels));
            };
        }

        private void SwitchTab(int idx)
        {
            _pageHost.Content = _tabPages[idx];
            for (int i = 0; i < TabCount; i++)
            {
                _navBtns[i].Background = new WpfSolidColorBrush(i == idx
                    ? PrimaryAccentBg
                    : WpfColor.FromRgb(25, 30, 38));
            }
            if (idx == 2)
            {
                RefreshRoomLayerLabels();
                if (RevitRoomLiveStore.PlacedRooms.Count == 0 && AcadApp.DocumentManager.MdiActiveDocument != null)
                    RevitRoomLiveStore.SyncFromDocument(AcadApp.DocumentManager.MdiActiveDocument);
                else
                    RefreshRoomScheduleGrid();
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
                Background = new WpfSolidColorBrush(PrimaryAccentBg), Foreground = WpfBrushes.White,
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
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 225, 175)),
                Margin = new Thickness(0, 5, 0, 2), TextWrapping = TextWrapping.Wrap
            };
            ductStack.Children.Add(_lblSmacnaLive);
            root.Children.Add(WrapCard("Duct Specs & Live SMACNA", ductStack));

            var eGrid = Make2Col();
            _txtDuctElev = MakeText(cfg.DuctElevationMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            _txtDuctElev.ToolTip = "اضغط Enter أثناء الرسم لصعود أو هبوط الصاج تلقائياً (UP/DN) حسب ليفل BOD";
            _txtDuctElev.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    SyncDuctSettings();
                    MepTopDuctBarManager.RequestLiveBodChange(cfg.ComputeDuctBottomZMm());
                }
            };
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
            insStack.Children.Add(NeutralBtn("Add Insulation to Selected Ducts", "MEPFLOW_ADD_DUCT_INSUL"));
            root.Children.Add(WrapCard("Duct Insulation", insStack));

            var flexRow = Make2Col();
            _txtFlexDia = MakeText(cfg.FlexDiaMm.ToString("0", CultureInfo.InvariantCulture), SyncDuctSettings);
            AddPair(flexRow, 0, "Flex Ø (mm):", _txtFlexDia);
            var actStack = new StackPanel();
            actStack.Children.Add(PrimaryBtn("▶  Draw Duct (2D & 3D Fittings)", "MEPFLOW_DRAW_DUCT"));
            actStack.Children.Add(flexRow);
            actStack.Children.Add(NeutralBtn("Draw Flexible Connection", "MEPFLOW_DRAW_FLEX"));
            actStack.Children.Add(NeutralBtn("Select Network (تحديد الشبكة كاملة)", "MEPFLOW_SELECT_NETWORK"));
            actStack.Children.Add(NeutralBtn("Select Similar Ducts", "MEPFLOW_SELECT_SIMILAR"));
            actStack.Children.Add(PrimaryBtn("▶  Shop Draw Duct (SD_DRAW_DUCT)", "SD_DRAW_DUCT"));
            actStack.Children.Add(NeutralBtn("Insert Duct Fitting / Damper (SD_DUCT_FITTING)", "SD_DUCT_FITTING"));
            actStack.Children.Add(NeutralBtn("Draw Duct Insulation (SD_INSULATION)", "SD_INSULATION"));
            actStack.Children.Add(NeutralBtn("Continue / Resize Duct (SD_CONTINUE_DUCT)", "SD_CONTINUE_DUCT"));
            actStack.Children.Add(NeutralBtn("Swap Elevation (SD_SWAP_ELEVATION)", "SD_SWAP_ELEVATION"));
            root.Children.Add(WrapCard("Draw & Network Tools", actStack));

            return root;
        }

        // =====================================================================
        // TAB 2: PIPE & PLUMBING PAGE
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
                Background = new WpfSolidColorBrush(PrimaryAccentBg), Foreground = WpfBrushes.White,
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
            slopeStack.Children.Add(NeutralBtn("Apply Slope to Drawn Pipes", "MEPFLOW_APPLY_SLOPE"));
            slopeStack.Children.Add(NeutralBtn("Remove Invert Levels (IL)", "MEPFLOW_REMOVE_IL"));
            root.Children.Add(WrapCard("Drainage Slope Engine (الميول)", slopeStack));

            var actStack = new StackPanel();
            actStack.Children.Add(PrimaryBtn("▶  Draw Pipe (2D & 3D Fittings)", "MEPFLOW_DRAW_PIPE"));
            actStack.Children.Add(NeutralBtn("Pipe Branch (Tee / Wye 45°)", "DRAW_PIPE_BRANCH"));
            actStack.Children.Add(NeutralBtn("Valves & Cleanout (GV/BFV/CV/PRV/CO)", "INSERT_PIPE_VALVE"));
            actStack.Children.Add(NeutralBtn("Drainage Acc. (FD / FT / CO / MH / GT)", "INSERT_DRAIN_ACC"));
            actStack.Children.Add(NeutralBtn("Water Acc. (Meter / Heater / Pump / Tank)", "INSERT_WATER_ACC"));
            actStack.Children.Add(NeutralBtn("Pipe Riser (Up / Down)", "INSERT_PIPE_RISER"));
            actStack.Children.Add(NeutralBtn("Place Sprinkler on Pipe (Armover/Drop)", "MEPFLOW_PLACE_SPK_ARMOVER"));
            actStack.Children.Add(NeutralBtn("Select Pipe Network (تحديد الشبكة)", "MEPFLOW_SELECT_NETWORK"));
            actStack.Children.Add(PrimaryBtn("▶  Shop Draw Pipe True-OD (SD_DRAW_PIPE)", "SD_DRAW_PIPE"));
            actStack.Children.Add(NeutralBtn("Pipe Offset (SD_PIPE_OFFSET)", "SD_PIPE_OFFSET"));
            actStack.Children.Add(NeutralBtn("Pipe Jump / Roll (SD_JUMP_ROLL)", "SD_JUMP_ROLL"));
            actStack.Children.Add(NeutralBtn("Drops & Risers (SD_DROPS_RISERS)", "SD_DROPS_RISERS"));
            actStack.Children.Add(NeutralBtn("Sprinkler Arm-over (SD_SPRINKLER_ARM)", "SD_SPRINKLER_ARM"));
            actStack.Children.Add(NeutralBtn("Insert Tee / Elbow (SD_FITTING_TEE)", "SD_FITTING_TEE"));
            actStack.Children.Add(NeutralBtn("Tap Branch (SD_TAP_BRANCH)", "SD_TAP_BRANCH"));
            actStack.Children.Add(NeutralBtn("Smart Pipe Tag (SD_TAG_PIPE)", "SD_TAG_PIPE"));
            actStack.Children.Add(NeutralBtn("Pump Room Shop Detail (SD_PUMP_ROOM)", "SD_PUMP_ROOM"));
            root.Children.Add(WrapCard("Water, Drainage & Valve Tools", actStack));

            RefreshPipeSystemDropdown();
            return root;
        }

        // =====================================================================
        // TAB 3: ROOM BOUNDARY (REVIT MODE) — Layer Pickers + Tools + Settings + Live Room Schedule
        // =====================================================================
        private UIElement BuildRoomsRevitPage()
        {
            var rCfg = RevitRoomSettings.Current;
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("ROOM BOUNDARY (REVIT MODE)"));

            // 1. Layer Filter Card (Pick Wall Layers / Pick Door Layers)
            var lyrStack = new StackPanel();
            var lyrBtnGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            lyrBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lyrBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            lyrBtnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var btnPickWalls = NeutralBtn("Pick Wall Layers", "PICK_WALL_LAYERS");
            var btnPickDoors = NeutralBtn("Pick Door Layers", "PICK_DOOR_LAYERS");
            Grid.SetColumn(btnPickWalls, 0);
            Grid.SetColumn(btnPickDoors, 2);
            lyrBtnGrid.Children.Add(btnPickWalls);
            lyrBtnGrid.Children.Add(btnPickDoors);
            lyrStack.Children.Add(lyrBtnGrid);

            _lblRoomWallLayers = new TextBlock
            {
                Text = $"Walls: {rCfg.WallLayersSummary}",
                FontSize = 10.6,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(165, 215, 250)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 2)
            };
            _lblRoomDoorLayers = new TextBlock
            {
                Text = $"Doors: {rCfg.DoorLayersSummary}",
                FontSize = 10.6,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(145, 230, 175)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lyrStack.Children.Add(_lblRoomWallLayers);
            lyrStack.Children.Add(_lblRoomDoorLayers);

            var btnResetLyrs = new Button
            {
                Content = "Reset Layers to Auto Detection",
                Height = 24,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 44, 54)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(68, 78, 96)),
                BorderThickness = new Thickness(1),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 215, 230)),
                FontSize = 10.6,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnResetLyrs.Click += (s, e) =>
            {
                rCfg.WallLayers.Clear();
                rCfg.DoorLayers.Clear();
                rCfg.NotifyLayerFiltersChanged();
            };
            lyrStack.Children.Add(btnResetLyrs);
            root.Children.Add(WrapCard("Wall & Door Layer Filter (95%+ Accuracy)", lyrStack));

            // 2. Main Revit Room Tools
            var toolStack = new StackPanel();
            toolStack.Children.Add(PrimaryBtn("▶  Place Rooms (Manual - Revit Hover)", "PLACE_ROOM_MANUAL"));
            toolStack.Children.Add(NeutralBtn("Auto-Detect All Rooms (Batch)", "AUTO_DETECT_ROOMS"));
            toolStack.Children.Add(NeutralBtn("Draw Room Separation Line", "DRAW_ROOM_SEPARATION"));
            root.Children.Add(WrapCard("Room Boundary Tools", toolStack));

            // 3. Settings Card (Prefix, Start Number, Min Area, Max Door Gap, Units)
            var sGrid = Make2Col();
            _txtRoomPrefix = MakeText(rCfg.RoomPrefix, SyncRoomSettings);
            _txtRoomStartNum = MakeText(rCfg.StartNumber.ToString("00", CultureInfo.InvariantCulture), SyncRoomSettings);
            _txtRoomMinArea = MakeText(rCfg.MinRoomAreaM2.ToString("0.##", CultureInfo.InvariantCulture), SyncRoomSettings);
            _txtRoomMaxDoorM = MakeText((rCfg.MaxDoorGapMm / 1000.0).ToString("0.##", CultureInfo.InvariantCulture), SyncRoomSettings);
            _cmbRoomUnits = MakeCombo(new[] { "Auto (INSUNITS)", "mm", "cm", "m" }, (int)rCfg.UnitOverride, SyncRoomSettings);

            AddPair(sGrid, 0, "Room Prefix:", _txtRoomPrefix);
            AddPair(sGrid, 1, "Start Number:", _txtRoomStartNum);
            AddPair(sGrid, 2, "Min Area (m²):", _txtRoomMinArea);
            AddPair(sGrid, 3, "Max Door (m):", _txtRoomMaxDoorM);
            AddPair(sGrid, 4, "Units:", _cmbRoomUnits);
            root.Children.Add(WrapCard("Room Detection Settings", sGrid));

            // 4. Live Room Schedule DataGrid (Click-to-Zoom + Inline Rename -> Instant CAD Tag Update)
            var schedStack = new StackPanel();
            var schedHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var btnSyncRooms = new Button
            {
                Content = "↻ Sync",
                Width = 58,
                Height = 22,
                Background = new WpfSolidColorBrush(PrimaryAccentBg),
                Foreground = WpfBrushes.White,
                FontSize = 10.6,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnSyncRooms.Click += (s, e) =>
            {
                RevitRoomLiveStore.SyncFromDocument(AcadApp.DocumentManager.MdiActiveDocument);
            };
            DockPanel.SetDock(btnSyncRooms, Dock.Right);
            schedHeader.Children.Add(btnSyncRooms);

            _lblRoomScheduleStats = new TextBlock
            {
                Text = "0 Rooms (Click row to Zoom | Double-click to Rename)",
                FontSize = 10.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 210, 235)),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            schedHeader.Children.Add(_lblRoomScheduleStats);
            schedStack.Children.Add(schedHeader);

            _dgRoomSchedule = new DataGrid
            {
                Height = 215,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(25, 30, 38)),
                RowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                AlternatingRowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(27, 32, 41)),
                Foreground = WpfBrushes.White,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = new WpfSolidColorBrush(WpfColor.FromRgb(52, 62, 78)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(64, 75, 92)),
                FontSize = 11.0
            };

            _dgRoomSchedule.Columns.Add(new DataGridTextColumn
            {
                Header = "No.",
                Binding = new Binding("RoomNumber") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = 52
            });
            _dgRoomSchedule.Columns.Add(new DataGridTextColumn
            {
                Header = "Room Name",
                Binding = new Binding("Name") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            });
            _dgRoomSchedule.Columns.Add(new DataGridTextColumn
            {
                Header = "m²",
                Binding = new Binding("AreaM2") { StringFormat = "0.0" },
                IsReadOnly = true,
                Width = 44
            });
            _dgRoomSchedule.Columns.Add(new DataGridTextColumn
            {
                Header = "Drs",
                Binding = new Binding("DoorsCount"),
                IsReadOnly = true,
                Width = 34
            });

            _dgRoomSchedule.BeginningEdit += (s, e) => { _isEditingRoomCell = true; };
            _dgRoomSchedule.CellEditEnding += (s, e) =>
            {
                _isEditingRoomCell = false;
                if (e.EditAction == DataGridEditAction.Commit && e.Row?.Item is RevitRoomModel rm)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        RevitRoomLiveStore.RenameRoomAndUpdateCadTag(
                            AcadApp.DocumentManager.MdiActiveDocument, rm, rm.RoomNumber, rm.Name);
                    }));
                }
            };
            _dgRoomSchedule.SelectionChanged += (s, e) =>
            {
                if (_isEditingRoomCell) return;
                if (_dgRoomSchedule.SelectedItem is RevitRoomModel rm)
                    RevitRoomLiveStore.ZoomToRoom(AcadApp.DocumentManager.MdiActiveDocument, rm);
            };

            schedStack.Children.Add(_dgRoomSchedule);
            root.Children.Add(WrapCard("Live Room Schedule (Rename Updates CAD Tag)", schedStack));

            // 5. Direct Feed to Existing MEP / Fire / Alarm / Life Safety Engines
            var mepStack = new StackPanel();
            mepStack.Children.Add(NeutralBtn("Run Auto HVAC on Detected Rooms", "AUTO_HVAC_FROM_ARCH"));
            mepStack.Children.Add(NeutralBtn("Run Auto Fire Fighting on Rooms", "AUTO_FIRE_FROM_ARCH"));
            mepStack.Children.Add(NeutralBtn("Run Auto Fire Alarm on Rooms", "AUTO_FA_FROM_ARCH"));
            mepStack.Children.Add(NeutralBtn("Run Auto Life Safety on Rooms", "AUTO_LS_FROM_ARCH"));
            _autoDesignRoomsCard = WrapCard("Auto-Design MEP & Safety From Rooms (Design Mode Only)", mepStack);
            root.Children.Add(_autoDesignRoomsCard);

            return root;
        }

        private void SyncRoomSettings()
        {
            if (_loading) return;
            var rCfg = RevitRoomSettings.Current;
            rCfg.RoomPrefix = string.IsNullOrWhiteSpace(_txtRoomPrefix?.Text) ? "RM-" : _txtRoomPrefix.Text.Trim();
            if (int.TryParse(_txtRoomStartNum?.Text?.Trim(), out int st) && st >= 1)
                rCfg.StartNumber = st;
            rCfg.MinRoomAreaM2 = Math.Max(0.25, ParsePos(_txtRoomMinArea?.Text, 1.5));
            rCfg.MaxDoorGapMm = Math.Max(650.0, ParsePos(_txtRoomMaxDoorM?.Text, 2.4) * 1000.0);
            if (_cmbRoomUnits != null)
                rCfg.UnitOverride = (RoomUnitOverride)Math.Max(0, _cmbRoomUnits.SelectedIndex);
        }

        private void RefreshRoomLayerLabels()
        {
            var rCfg = RevitRoomSettings.Current;
            if (_lblRoomWallLayers != null) _lblRoomWallLayers.Text = $"Walls: {rCfg.WallLayersSummary}";
            if (_lblRoomDoorLayers != null) _lblRoomDoorLayers.Text = $"Doors: {rCfg.DoorLayersSummary}";
        }

        private void RefreshRoomScheduleGrid()
        {
            if (_dgRoomSchedule == null) return;
            var snapshot = RevitRoomLiveStore.PlacedRooms.ToList();
            _dgRoomSchedule.ItemsSource = null;
            _dgRoomSchedule.ItemsSource = snapshot;
            if (_lblRoomScheduleStats != null)
            {
                double totalArea = snapshot.Sum(r => r.AreaM2);
                int totalDoors = snapshot.Sum(r => r.DoorsCount);
                _lblRoomScheduleStats.Text = snapshot.Count == 0
                    ? "0 Rooms — Place or Auto-Detect rooms above"
                    : $"{snapshot.Count} Room(s) | {totalArea:0.1} m² | {totalDoors} Door link(s)";
            }
        }

        // =====================================================================
        // TAB 3: DEVICES PAGE — Clean Dropdown (ComboBox) per System + Neutral Insert Button!
        // =====================================================================
        private UIElement BuildDevicesPage()
        {
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("MEP DEVICES BY SYSTEM"));

            root.Children.Add(BuildDeviceDropdownCard("HVAC Devices (أجهزة التكييف)", new (string Label, string Cmd)[]
            {
                ("AHU / FAHU / FCU (وحدات التكييف)", "INSERT_AHU"),
                ("Smoke / Axial / Jet Fan (مراوح الدخان)", "INSERT_SEF"),
                ("Ceiling Diffuser (SCD / RCD / ECD)", "INSERT_CEILING_DIFF"),
                ("Low Supply Grille (LSG — W×H @ Low Level)", "INSERT_LOW_SUPPLY_GRILLE"),
                ("Sidewall Grille (SAG / LSG / RAG / EAG / SMG)", "INSERT_SIDE_GRILLE"),
                ("Volume Control Damper (VCD)", "INSERT_VCD"),
                ("Fire Damper (FD — 90 min)", "INSERT_FD"),
                ("Fire / Smoke Damper (FSD)", "INSERT_FSD")
            }));

            root.Children.Add(BuildDeviceDropdownCard("Plumbing — Water & Drainage (السباكة والمياه والصرف)", new (string Label, string Cmd)[]
            {
                ("Valves & Cleanout (GV / BFV / BV / CV / PRV / CO)", "INSERT_PIPE_VALVE"),
                ("Water Devices (Meter / Heater / Booster Pump / Tank)", "INSERT_WATER_ACC"),
                ("Drainage Devices (FD / FT / CO / MH / GT / Sump)", "INSERT_DRAIN_ACC"),
                ("Pipe Riser Symbol (Up / Down)", "INSERT_PIPE_RISER"),
                ("Pipe Branch Fitting (Tee / Wye)", "DRAW_PIPE_BRANCH")
            }));

            root.Children.Add(BuildDeviceDropdownCard("Fire Protection Devices (أجهزة الحريق)", new (string Label, string Cmd)[]
            {
                ("Connected Sprinkler (Armover / Drop Tee)", "MEPFLOW_PLACE_SPK_ARMOVER"),
                ("Manual Sprinkler Head", "INSERT_SPRINKLER"),
                ("Fire Valves (OS&Y / Check / Alarm / PRV)", "INSERT_FIRE_VALVE"),
                ("ZCV Assembly (Zone Control Valve)", "INSERT_ZCV"),
                ("FHC / Landing Valve / Hydrant", "INSERT_FIRE_EQ"),
                ("Fire Pump Set (Electric + Diesel + Jockey)", "INSERT_FIRE_PUMP"),
                ("Gas Cylinders (CO2 / FM-200)", "INSERT_GAS_CYL"),
                ("Gas Nozzle", "INSERT_GAS_NOZZLE"),
                ("Gas Panel & Alarm", "INSERT_GAS_PANEL")
            }));

            root.Children.Add(BuildDeviceDropdownCard("Fire Alarm, CO & ELV Devices (الإنذار والكهرباء)", new (string Label, string Cmd)[]
            {
                ("Fire Alarm Detector (SD / HD / MD)", "INSERT_FA_DETECTOR"),
                ("FACP / Repeater Panel", "INSERT_FACP"),
                ("FA Modules (CM / MM / ISO)", "INSERT_FA_MODULE"),
                ("Siren & Manual Call Point", "INSERT_FA_NOTIF"),
                ("CO Panel (COCP)", "INSERT_CO_PANEL"),
                ("CO Sensor / Sign Device", "INSERT_CO_DEVICE"),
                ("Power Socket (13A / WP / Isolator)", "INSERT_POWER_SOCKET"),
                ("Lighting Fixture (LED / Downlight)", "INSERT_LIGHTING"),
                ("CCTV Camera (Dome / Bullet / PTZ)", "INSERT_CCTV"),
                ("Data & Telephone Outlet (RJ45 / RJ11 / Wi-Fi)", "INSERT_DATA_TEL")
            }));

            return root;
        }

        private static Border BuildDeviceDropdownCard(string cardTitle, (string Label, string Cmd)[] items)
        {
            var cb = new ComboBox { Height = 27, FontSize = 11.4, Margin = new Thickness(0, 2, 0, 6) };
            foreach (var it in items) cb.Items.Add(it.Label);
            if (items.Length > 0) cb.SelectedIndex = 0;

            var btn = new Button
            {
                Content = "Insert Selected Device",
                Height = 30,
                Background = new WpfSolidColorBrush(NeutralBtnBg),
                BorderBrush = new WpfSolidColorBrush(NeutralBtnBorder),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontSize = 11.3,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btn.Click += (s, e) =>
            {
                int idx = Math.Max(0, cb.SelectedIndex);
                if (idx < items.Length)
                    RunCadCmd(items[idx].Cmd);
            };

            var sp = new StackPanel();
            sp.Children.Add(cb);
            sp.Children.Add(btn);
            return WrapCard(cardTitle, sp);
        }

        // =====================================================================
        // TAB 4: BLOCKS LIBRARY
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
            _txtBlkElev = MakeText(cfg.SelectedBlockLowBodMm.ToString("0", CultureInfo.InvariantCulture), SyncBlockSettings);
            _txtBlkTag = MakeText(cfg.SelectedBlockTag, SyncBlockSettings);
            AddPair(pGrid, 0, "Width/Size:", _txtBlkSize);
            AddPair(pGrid, 1, "Height/Neck:", _txtBlkNeck);
            AddPair(pGrid, 2, "Low BOD:", _txtBlkElev);
            AddPair(pGrid, 3, "Tag Label:", _txtBlkTag);
            root.Children.Add(WrapCard("Block Properties", pGrid));

            root.Children.Add(PrimaryBtn("Place on Duct / Pipe (ربط بالمسار)", "MEPFLOW_PLACE_BLOCK_HOST"));
            root.Children.Add(NeutralBtn("Place Free in Plan (وضع حر)", "MEPFLOW_PLACE_BLOCK_FREE"));

            FilterBlockList();
            return root;
        }

        // =====================================================================
        // TAB 5: FIRE FIGHTING (Simple vertical stack of all Fire Fighting buttons)
        // =====================================================================
        private UIElement BuildFireFightingTabPage()
        {
            return BuildSimpleButtonStackPage("FIRE FIGHTING", new (string Label, string Cmd)[]
            {
                ("Auto Fire From Arch DXF", "AUTO_FIRE_FROM_ARCH"),
                ("Auto Fire Plan", "AUTO_FIRE_PLAN"),
                ("Auto Sprinkler Layout", "AUTO_SPRINKLER_LAYOUT"),
                ("Manual Sprinkler", "INSERT_SPRINKLER"),
                ("Fire Steel Pipe", "DRAW_PIPE_FIRE"),
                ("Pipe Branch (Tee/Wye)", "DRAW_PIPE_BRANCH"),
                ("Fire Valves", "INSERT_FIRE_VALVE"),
                ("ZCV Assembly", "INSERT_ZCV"),
                ("Fire Pump Set", "INSERT_FIRE_PUMP"),
                ("FHC / LV / Hydrant", "INSERT_FIRE_EQ"),
                ("Gas Pipe (CO2/FM200)", "DRAW_PIPE_GAS"),
                ("Gas Cylinders", "INSERT_GAS_CYL"),
                ("Gas Nozzle", "INSERT_GAS_NOZZLE"),
                ("Gas Panel & Alarm", "INSERT_GAS_PANEL"),
                ("Fire Pump Calculator", "FIRE_PUMP_CALC")
            });
        }

        // =====================================================================
        // TAB 6: FIRE ALARM, CO & ELV (Simple vertical stack of all Fire Alarm/CO/ELV buttons)
        // =====================================================================
        private UIElement BuildFireAlarmTabPage()
        {
            return BuildSimpleButtonStackPage("FIRE ALARM, CO & ELV", new (string Label, string Cmd)[]
            {
                ("Auto FA From Arch DXF", "AUTO_FA_FROM_ARCH"),
                ("Auto Fire Alarm Addressable", "AUTO_FIRE_ALARM"),
                ("Manual Detector", "INSERT_FA_DETECTOR"),
                ("FA Loop Cable", "DRAW_FA_CABLE"),
                ("FACP / Repeater", "INSERT_FACP"),
                ("Modules (CM/MM/ISO)", "INSERT_FA_MODULE"),
                ("Siren & Call Point", "INSERT_FA_NOTIF"),
                ("Auto CO System", "AUTO_CO_LAYOUT"),
                ("CO Panel (COCP)", "INSERT_CO_PANEL"),
                ("CO Devices (Sens/Sign)", "INSERT_CO_DEVICE"),
                ("CO Loop Cable", "DRAW_CO_CABLE"),
                ("Auto Power & ELV Plan", "AUTO_ELV_POWER_FROM_ARCH"),
                ("Power Sockets", "INSERT_POWER_SOCKET"),
                ("Lighting Fixtures", "INSERT_LIGHTING"),
                ("CCTV Cameras", "INSERT_CCTV"),
                ("Data & Telephone", "INSERT_DATA_TEL")
            });
        }

        // =====================================================================
        // TAB 7: LIFE SAFETY (Simple vertical stack of all Life Safety buttons)
        // =====================================================================
        private UIElement BuildLifeSafetyTabPage()
        {
            return BuildSimpleButtonStackPage("LIFE SAFETY", new (string Label, string Cmd)[]
            {
                ("AI Rebuild Arch & Auto-Design", "AI_REBUILD_AND_AUTODESIGN"),
                ("Auto LS From Arch DXF", "AUTO_LS_FROM_ARCH"),
                ("Scan Arch Plan", "SCAN_ARCH_PLAN"),
                ("Edit Arch Scan", "EDIT_ARCH_SCAN"),
                ("Build Arch Model", "BUILD_ARCH_MODEL"),
                ("Auto Life Safety Plan", "AUTO_LIFE_SAFETY_PLAN"),
                ("Fire Barrier Walls", "LS_FIRE_WALL"),
                ("Protection Advisor", "LS_PROTECTION_CHECK"),
                ("Occupant Load Tag", "LS_OCCUPANT_LOAD"),
                ("Travel Distance (X-Y Stairs)", "LS_TRAVEL_DISTANCE"),
                ("Common Path & Dead-End", "LS_COMMON_PATH"),
                ("Exit Sign & Symbols", "LS_EGRESS_SYMBOL")
            });
        }

        // =====================================================================
        // TAB 8: MEP LEGENDS (Simple vertical stack of all Legend buttons)
        // =====================================================================
        private UIElement BuildLegendsTabPage()
        {
            return BuildSimpleButtonStackPage("MEP LEGENDS", new (string Label, string Cmd)[]
            {
                ("HVAC Legend", "INSERT_LEGEND_HVAC"),
                ("MEP Piping Legend", "INSERT_LEGEND_PIPING"),
                ("Fire Fighting Legend", "INSERT_LEGEND_FIRE"),
                ("Fire Alarm Legend", "INSERT_LEGEND_FA"),
                ("CO System Legend", "INSERT_LEGEND_CO"),
                ("Life Safety Legend", "INSERT_LEGEND_LS"),
                ("Full Project Legend", "INSERT_LEGEND_ALL"),
                ("Shop Drawing Auto Legend (SD_LEGEND_AUTO)", "SD_LEGEND_AUTO")
            });
        }

        private static UIElement BuildSimpleButtonStackPage(string title, (string Label, string Cmd)[] buttons)
        {
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader(title));
            foreach (var b in buttons)
                root.Children.Add(NeutralBtn(b.Label, b.Cmd));
            return root;
        }

        // =====================================================================
        // TAB 9: TAKEOFF PAGE
        // =====================================================================
        private UIElement BuildTakeoffPage()
        {
            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(SectionHeader("QUANTITIES TAKEOFF & SMACNA BOQ"));

            root.Children.Add(PrimaryBtn("▶  Run Takeoff & Insert CAD Table", "MEPFLOW_TAKEOFF"));
            root.Children.Add(NeutralBtn("Export Takeoff BOQ to Excel (CSV)", "MEPFLOW_EXPORT_TAKEOFF_CSV"));
            root.Children.Add(NeutralBtn("Contractor Shop BOQ CSV (SD_BOQ_EXPORT)", "SD_BOQ_EXPORT"));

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
        // TAB 10: HANGER PAGE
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

            root.Children.Add(PrimaryBtn("▶  Place Hangers on Selected Runs", "MEPFLOW_PLACE_HANGERS"));
            root.Children.Add(NeutralBtn("Shop Auto Hangers (SD_PLACE_HANGERS)", "SD_PLACE_HANGERS"));
            root.Children.Add(NeutralBtn("Hanger Spec Library (SD_HANGER_TYPES)", "SD_HANGER_TYPES"));
            return root;
        }

        // =====================================================================
        // TAB 11: 3D VIEW & CLASH DETECTION PAGE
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

            root.Children.Add(PrimaryBtn("▶  Generate 3D Model View (w/ Fittings)", "MEPFLOW_3D_VIEW"));
            root.Children.Add(NeutralBtn("⚠  Run 3D Clash Detection", "MEPFLOW_CLASH_CHECK"));
            root.Children.Add(NeutralBtn("Clear 3D Model & Clash Markers", "MEPFLOW_CLEAR_3D"));
            root.Children.Add(NeutralBtn("Shop Clash Check (SD_CLASH_CHECK)", "SD_CLASH_CHECK"));
            root.Children.Add(NeutralBtn("Quick Clash Elevation Fix (SD_CLASH_FIX)", "SD_CLASH_FIX"));

            root.Children.Add(new TextBlock
            {
                Text = "Detected 3D Clashes (Click any clash to Zoom):",
                FontSize = 11.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(230, 236, 244)),
                Margin = new Thickness(0, 8, 0, 4)
            });

            _lstClashes = new ListBox
            {
                Height = 230,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 35, 44)),
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 160, 150)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(95, 70, 75))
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
            if (_txtBlkElev != null) cfg.SelectedBlockLowBodMm = ParseAny(_txtBlkElev.Text, 600.0);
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

        public void ApplyWorkspaceModeVisibility()
        {
            try
            {
                bool isDesign = WorkspaceModeManager.IsDesignMode();
                if (_lblModeBanner != null)
                {
                    _lblModeBanner.Text = isDesign
                        ? "🏗️ DESIGN CONSULTANT MODE"
                        : "🔧 SHOP DRAWING MODE (NO AUTO)";
                }
                if (_modeBanner != null)
                {
                    _modeBanner.Background = new WpfSolidColorBrush(isDesign
                        ? WpfColor.FromRgb(25, 92, 150)
                        : WpfColor.FromRgb(28, 122, 78));
                }
                if (_btnModeDesign != null)
                {
                    _btnModeDesign.Background = new WpfSolidColorBrush(isDesign ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(34, 41, 52));
                    _btnModeDesign.BorderBrush = new WpfSolidColorBrush(isDesign ? WpfColor.FromRgb(137, 180, 250) : WpfColor.FromRgb(65, 76, 94));
                }
                if (_btnModeShop != null)
                {
                    _btnModeShop.Background = new WpfSolidColorBrush(!isDesign ? WpfColor.FromRgb(35, 150, 95) : WpfColor.FromRgb(34, 41, 52));
                    _btnModeShop.BorderBrush = new WpfSolidColorBrush(!isDesign ? WpfColor.FromRgb(166, 227, 161) : WpfColor.FromRgb(65, 76, 94));
                }
                if (_autoDesignRoomsCard != null)
                {
                    _autoDesignRoomsCard.Visibility = isDesign ? Visibility.Visible : Visibility.Collapsed;
                }

                for (int i = 0; i < _tabPages.Length; i++)
                {
                    if (_tabPages[i] != null)
                        ApplyModeToSubtree(_tabPages[i]);
                }
            }
            catch { }
        }

        private static void ApplyModeToSubtree(DependencyObject node)
        {
            if (node == null) return;
            if (node is Button btn && btn.Tag is string cmd && !string.IsNullOrWhiteSpace(cmd))
            {
                btn.Visibility = WorkspaceModeManager.IsCommandAllowed(cmd)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject dep)
                    ApplyModeToSubtree(dep);
            }
        }

        private static void RunCadCmd(string cmd)
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (WorkspaceModeManager.GuardBlockedCommand(cmd)) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
                doc.SendStringToExecute("\x03\x03" + cmd + " ", true, false, true);
        }

        private static TextBlock SectionHeader(string t) => new TextBlock
        {
            Text = t, FontSize = 12.8, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 220, 250)),
            Margin = new Thickness(0, 0, 0, 8)
        };

        private static Border WrapCard(string title, UIElement body)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title, FontSize = 11.2, FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 218, 235)),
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

        private static Button PrimaryBtn(string label, string cadCmd)
        {
            var b = new Button
            {
                Content = label, Tag = cadCmd, Height = 32, Margin = new Thickness(0, 3, 0, 3),
                Background = new WpfSolidColorBrush(PrimaryAccentBg),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 155, 225)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontSize = 11.4, FontWeight = FontWeights.Bold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (s, e) => RunCadCmd(cadCmd);
            return b;
        }

        private static Button NeutralBtn(string label, string cadCmd)
        {
            var b = new Button
            {
                Content = label, Tag = cadCmd, Height = 30, Margin = new Thickness(0, 2.5, 0, 2.5),
                Background = new WpfSolidColorBrush(NeutralBtnBg),
                BorderBrush = new WpfSolidColorBrush(NeutralBtnBorder),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontSize = 11.2, FontWeight = FontWeights.SemiBold,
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
