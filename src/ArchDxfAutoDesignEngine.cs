using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    /// <summary>
    /// حارس منع تداخل النصوص (Spatial Label Collision Guard):
    /// يتتبع كل مستطيلات النصوص المعمارية والهندسية ويمنع أي تراكب بين كتابات الصاج والمواسير والأجهزة
    /// </summary>
    public class LabelCollisionGuard
    {
        private struct Box2D
        {
            public double MinX, MinY, MaxX, MaxY;
        }

        private readonly List<Box2D> _boxes = new List<Box2D>();

        public LabelCollisionGuard(ArchPlanScanResult scan, Database db = null)
        {
            if (scan?.ExistingTextBoxes != null)
            {
                foreach (var tb in scan.ExistingTextBoxes)
                    _boxes.Add(new Box2D { MinX = tb.MinX, MinY = tb.MinY, MaxX = tb.MaxX, MaxY = tb.MaxY });
            }
            if (db != null)
            {
                try
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                        foreach (ObjectId id in space)
                        {
                            if (id.IsNull || id.IsErased) continue;
                            Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                            if (ent is MText mt)
                            {
                                double w = Math.Max(480.0, (mt.Text?.Length ?? 8) * mt.TextHeight * 0.65);
                                double h = Math.Max(180.0, mt.TextHeight * 2.4);
                                _boxes.Add(new Box2D
                                {
                                    MinX = mt.Location.X - w * 0.55, MaxX = mt.Location.X + w * 0.55,
                                    MinY = mt.Location.Y - h * 0.65, MaxY = mt.Location.Y + h * 0.65
                                });
                            }
                        }
                        tr.Commit();
                    }
                }
                catch { }
            }
        }

        public bool TryReserve(Point3d center, double widthMm, double heightMm, out Point3d chosenCenter)
        {
            chosenCenter = center;
            double hw = widthMm * 0.5;
            double hh = heightMm * 0.5;

            if (!Overlaps(center.X - hw, center.Y - hh, center.X + hw, center.Y + hh))
            {
                _boxes.Add(new Box2D { MinX = center.X - hw, MinY = center.Y - hh, MaxX = center.X + hw, MaxY = center.Y + hh });
                return true;
            }
            return false;
        }

        public bool TryReserveWithOffsets(
            Point3d basePt, Vector3d alongDir, Vector3d perpDir,
            double widthMm, double heightMm, out Point3d chosenCenter)
        {
            double[] perpShifts = { 0.0, 260.0, -260.0, 520.0, -520.0 };
            double[] alongShifts = { 0.0, 450.0, -450.0 };

            foreach (double a in alongShifts)
            {
                foreach (double p in perpShifts)
                {
                    Point3d cand = basePt + alongDir * a + perpDir * p;
                    if (TryReserve(cand, widthMm, heightMm, out chosenCenter))
                        return true;
                }
            }

            chosenCenter = basePt;
            return false;
        }

        private bool Overlaps(double x1, double y1, double x2, double y2)
        {
            foreach (var b in _boxes)
            {
                if (x1 <= b.MaxX && x2 >= b.MinX && y1 <= b.MaxY && y2 >= b.MinY)
                    return true;
            }
            return false;
        }
    }

    // =========================================================================
    // 1. AUTO FIRE FIGHTING FROM ARCH DXF
    // =========================================================================
    public enum FireSubMainDiameterMode
    {
        Fixed3InchDn80 = 0,
        Fixed2_5InchDn65 = 1,
        AutoNfpaSchedule = 2
    }

    public class AutoFireFromArchDialog : Window
    {
        private readonly ComboBox _cmbHazard;
        private readonly ComboBox _cmbSubMainSize;
        private readonly TextBox _txtRiserCount;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtFhcReachM;
        private readonly TextBox _txtPipeElv;
        private readonly CheckBox _chkDoubleLine;
        private readonly CheckBox _chkFhc100Gpm;
        private readonly CheckBox _chkFhcCoverageCircles;
        private readonly CheckBox _chkFm200Elec;
        private readonly CheckBox _chkSchedule;

        public string HazardName { get; private set; } = "Ordinary Hazard";
        public FireSubMainDiameterMode SubMainMode { get; private set; } = FireSubMainDiameterMode.Fixed3InchDn80;
        public int RiserCount { get; private set; } = 1;
        public double MaxSxM { get; private set; } = 3.40;
        public double MaxSyM { get; private set; } = 3.40;
        public double FhcCoverageRadiusM { get; private set; } = 30.0;
        public double PipeElevationMm { get; private set; } = 3100.0;
        public bool DoubleLinePipes { get; private set; } = false;
        public bool PlaceFhc100Gpm { get; private set; } = true;
        public bool ShowFhcCoverageCircles { get; private set; } = false;
        public bool ProtectElecWithFm200 { get; private set; } = true;
        public bool InsertZoneSchedule { get; private set; } = true;

        public AutoFireFromArchDialog(ArchPlanScanResult scan, string sourceLabel)
        {
            Title = "Auto Fire Fighting Design from Arch DXF (NFPA 13 / 14 / SBC 801)";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };
            MakeFooter(dock, "Next — Pick Fire Riser(s) & Draw (تحديد الصواعد والرسم)", WpfColor.FromRgb(205, 45, 45), OnOkClick, () => { DialogResult = false; Close(); });

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
            root.Children.Add(MakeTitle("Auto Fire Fighting from Architectural Plan / DXF", WpfColor.FromRgb(255, 115, 115)));

            int wetRooms = scan.AllSpaces.Count(s => s.Kind != ArchSpaceKind.ElectricalRoom && s.Kind != ArchSpaceKind.ExitStair && s.Kind != ArchSpaceKind.ElevatorShaft && s.Kind != ArchSpaceKind.ServiceShaft);
            int elecRooms = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.ElectricalRoom);
            int retailShops = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.Mercantile);

            root.Children.Add(MakeScanBanner(
                $"Source: {sourceLabel}  ({(scan.ExtractedFromLooseLines ? "Wall-Snapped Loose Lines" : "Closed Polylines")})\n" +
                $"• Wet Zones (Rooms/Corridors/Shops): {wetRooms}  (Corridors: {scan.Corridors.Count}, Shops: {retailShops})  |  Electrical (FM-200): {elecRooms}\n" +
                $"• Escape Stairs: {scan.Stairs.Count}  |  Shafts: {scan.Shafts.Count}  |  Columns Avoided: {scan.Columns.Count}  |  Doors: {scan.Doors.Count}"));

            var grid = Create2ColGrid(255);
            int r = 0;

            _txtRiserCount = MakeHighlightBox("1");
            AddRow(grid, r++, "Number of Fire Risers (عدد الصواعد 1-6):", _txtRiserCount);

            _cmbHazard = new ComboBox { Height = 26 };
            _cmbHazard.Items.Add("Ordinary Hazard — Shops/Offices/Corridors (NFPA 13: 3.4m × 3.4m)");
            _cmbHazard.Items.Add("Light Hazard — Offices/Residential/Schools (NFPA 13: 4.0m × 4.0m)");
            _cmbHazard.Items.Add("Extra Hazard — High-Piled Storage/Mech (NFPA 13: 3.0m × 3.0m)");
            _cmbHazard.SelectedIndex = 0;
            _cmbHazard.SelectionChanged += (s, e) =>
            {
                if (_cmbHazard.SelectedIndex == 0) { HazardName = "Ordinary Hazard"; _txtMaxSx.Text = "3.40"; _txtMaxSy.Text = "3.40"; }
                else if (_cmbHazard.SelectedIndex == 1) { HazardName = "Light Hazard"; _txtMaxSx.Text = "4.00"; _txtMaxSy.Text = "4.00"; }
                else { HazardName = "Extra Hazard"; _txtMaxSx.Text = "3.00"; _txtMaxSy.Text = "3.00"; }
            };
            AddRow(grid, r++, "Occupancy Hazard Class (درجة الخطورة):", _cmbHazard);

            _txtMaxSx = MakeBox("3.40");
            AddRow(grid, r++, "Exact Sprinkler Spacing Sx (m) [حسب المستخدم]:", _txtMaxSx);

            _txtMaxSy = MakeBox("3.40");
            AddRow(grid, r++, "Exact Sprinkler Spacing Sy (m) [حسب المستخدم]:", _txtMaxSy);

            _txtFhcReachM = MakeBox("30.0");
            AddRow(grid, r++, "FHC (100 GPM) Max Hose Reach (m):", _txtFhcReachM);

            _cmbSubMainSize = new ComboBox { Height = 26 };
            _cmbSubMainSize.Items.Add("3\" (DN80) Cross/Sub-Main → Room Branches (فرع رئيسي 3 بوصة على المسار — موصى به)");
            _cmbSubMainSize.Items.Add("2.5\" (DN65) Cross/Sub-Main → Room Branches (فرع رئيسي 2.5 بوصة على المسار)");
            _cmbSubMainSize.Items.Add("Auto NFPA 13 Pipe Schedule (تصغير تلقائي للقطر حسب عدد الرشاشات)");
            _cmbSubMainSize.SelectedIndex = 0;
            AddRow(grid, r++, "Sub-Main / Cross Main Size (قطر الفرع بالمسار):", _cmbSubMainSize);

            _txtPipeElv = MakeBox("3100");
            AddRow(grid, r++, "Sprinkler Main Elevation CL (mm):", _txtPipeElv);

            root.Children.Add(grid);

            _chkDoubleLine = MakeChk("Use Double-Line Pipe Mode (إلغاء التحديد = أسلوب MODON/الدفاع المدني Single-Line أحمر نظيف بالأقطار بالبوصة Ø1\"..Ø6\")", false);
            _chkFhc100Gpm = MakeChk("Auto-Place Wall-Mounted FHC (100 GPM) w/ True 30m Hose Reach & DN65 Feed", true);
            _chkFhcCoverageCircles = MakeChk("Show 30m Hose Coverage Verification Circles around FHC Cabinets", false);
            _chkFm200Elec = MakeChk("Protect Electrical / Server Rooms with FM-200 Clean Agent (No Water)", true);
            _chkSchedule = MakeChk("Insert Multi-Riser NFPA 13/14 Compliance & FHC Schedule", true);

            root.Children.Add(_chkDoubleLine);
            root.Children.Add(_chkFhc100Gpm);
            root.Children.Add(_chkFhcCoverageCircles);
            root.Children.Add(_chkFm200Elec);
            root.Children.Add(_chkSchedule);

            dock.Children.Add(root);
            Content = dock;
        }

        private void OnOkClick()
        {
            SubMainMode = (FireSubMainDiameterMode)Math.Max(0, _cmbSubMainSize.SelectedIndex);
            RiserCount = Math.Max(1, Math.Min(6, (int)Math.Round(ParsePos(_txtRiserCount.Text, 1.0))));
            MaxSxM = ParsePos(_txtMaxSx.Text, 3.40);
            MaxSyM = ParsePos(_txtMaxSy.Text, 3.40);
            FhcCoverageRadiusM = ParsePos(_txtFhcReachM.Text, 30.0);
            PipeElevationMm = ParsePos(_txtPipeElv.Text, 3100.0);
            DoubleLinePipes = _chkDoubleLine.IsChecked == true;
            PlaceFhc100Gpm = _chkFhc100Gpm.IsChecked == true;
            ShowFhcCoverageCircles = _chkFhcCoverageCircles.IsChecked == true;
            ProtectElecWithFm200 = _chkFm200Elec.IsChecked == true;
            InsertZoneSchedule = _chkSchedule.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private static Border MakeFooter(DockPanel dock, string okTxt, WpfColor okCol, Action onOk, Action onCancel) =>
            ArchDxfUiHelpers.MakeFooter(dock, okTxt, okCol, onOk, onCancel);
        private static TextBlock MakeTitle(string t, WpfColor c) => ArchDxfUiHelpers.MakeTitle(t, c);
        private static Border MakeScanBanner(string t) => ArchDxfUiHelpers.MakeScanBanner(t);
        private static Grid Create2ColGrid(double w0) => ArchDxfUiHelpers.Create2ColGrid(w0);
        private static void AddRow(Grid g, int r, string l, UIElement c) => ArchDxfUiHelpers.AddRow(g, r, l, c);
        private static TextBox MakeBox(string v) => ArchDxfUiHelpers.MakeBox(v);
        private static TextBox MakeHighlightBox(string v) => ArchDxfUiHelpers.MakeHighlightBox(v);
        private static CheckBox MakeChk(string t, bool c) => ArchDxfUiHelpers.MakeChk(t, c);
        private static double ParsePos(string t, double fb) => ArchDxfUiHelpers.ParsePos(t, fb);
    }

    // =========================================================================
    // 2. AUTO HVAC FROM ARCH DXF (Corridor Trunk + Room Branches + Parallel Return + Dedicated Toilet Exhaust)
    // =========================================================================
    public enum ArchHvacSystemChoice
    {
        CoolingSupplyReturn = 0,  // تكييف هواء (تغذية SCD + راجع RCD بشبكة راجع متوازية + سحب حمامات EF)
        SmokeExtract = 1,         // سحب دخان (SEF + SMG + FSD + ESP)
        Pressurization = 2,       // ضغط هواء سلالم الهروب واللوبي (NFPA 92 + PRD)
        FreshMakeUpAir = 3,       // هواء نقي / مساعد (FAHU)
        BasementParking = 4       // تهوية وسحب دخان قبو / مواقف (10 ACH)
    }

    public enum HvacSubMainMode
    {
        HierarchicalSubMainAuto = 0,
        HierarchicalUniformSubMain = 1,
        DirectSingleSpine = 2
    }

    public class AutoHvacFromArchDialog : Window
    {
        private readonly ComboBox _cmbSystem;
        private readonly ComboBox _cmbSubMainMode;
        private readonly TextBox _txtCfmPerM2;
        private readonly TextBox _txtHeightM;
        private readonly TextBox _txtAch;
        private readonly TextBox _txtStories;
        private readonly TextBox _txtMaxVel;
        private readonly TextBox _txtMaxDuctH;
        private readonly TextBox _txtBop;
        private readonly CheckBox _chkPickUnitLocation;
        private readonly CheckBox _chkAutoFsd;
        private readonly CheckBox _chkInsertSchedule;
        private readonly TextBlock _lblModeHint;

        public ArchHvacSystemChoice SelectedSystem { get; private set; }
        public HvacSubMainMode SubMainRoutingMode { get; private set; } = HvacSubMainMode.HierarchicalSubMainAuto;
        public double CfmPerM2 { get; private set; } = 12.0;
        public double CeilingHeightM { get; private set; } = 3.5;
        public double Ach { get; private set; } = 10.0;
        public int BuildingStories { get; private set; } = 4;
        public double MaxVelMs { get; private set; } = 7.0;
        public double MaxDuctHeightMm { get; private set; } = 350.0;
        public double BopMm { get; private set; } = 3200.0;
        public bool PickUnitLocationManually { get; private set; } = true;
        public bool AutoInsertFireSmokeDampers { get; private set; } = true;
        public bool InsertSchedule { get; private set; } = true;

        public AutoHvacFromArchDialog(ArchPlanScanResult scan, string sourceLabel)
        {
            Title = "Auto HVAC & Smoke Control from Arch DXF (SBC 501 / NFPA 90A / 92)";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };
            ArchDxfUiHelpers.MakeFooter(dock, "Auto-Design & Draw HVAC Plan (تصميم ورسم الصاج)", WpfColor.FromRgb(35, 148, 202), OnOkClick, () => { DialogResult = false; Close(); });

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
            root.Children.Add(ArchDxfUiHelpers.MakeTitle("Auto HVAC / Smoke / Pressurization from Arch DXF", WpfColor.FromRgb(105, 215, 255)));

            int toiletCount = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.ToiletRestroom);
            double totalLiveArea = scan.LiveRooms.Sum(x => x.AreaM2);
            root.Children.Add(ArchDxfUiHelpers.MakeScanBanner(
                $"Source: {sourceLabel}  |  Live Rooms: {scan.LiveRooms.Count} ({totalLiveArea:0.0} m²)  |  Toilets/Janitor (Dedicated Exhaust): {toiletCount}\n" +
                $"• Corridors (Trunk Spine): {scan.Corridors.Count}  |  Stairs: {scan.Stairs.Count}  |  Shafts: {scan.Shafts.Count}  |  Columns Avoided: {scan.Columns.Count}"));

            var grid = ArchDxfUiHelpers.Create2ColGrid(260);
            int r = 0;

            _cmbSystem = new ComboBox { Height = 27 };
            _cmbSystem.Items.Add("1. HVAC Cooling — تكييف هواء (Supply Trunk + Return Trunk + Toilet Exhaust)");
            _cmbSystem.Items.Add("2. Smoke Extract — سحب دخان (SEF + SMG + FSD + ESP)");
            _cmbSystem.Items.Add("3. Pressurization — ضغط هواء السلالم واللوبي (NFPA 92 + PRD)");
            _cmbSystem.Items.Add("4. Fresh / Make-Up Air — هواء نقي / مساعد (FAHU)");
            _cmbSystem.Items.Add("5. Basement / Parking — تهوية وسحب دخان القبو والمواقف (10 ACH)");
            _cmbSystem.SelectedIndex = 0;
            _cmbSystem.SelectionChanged += OnSystemChanged;
            ArchDxfUiHelpers.AddRow(grid, r++, "Select HVAC System (اختر النظام):", _cmbSystem);

            _txtCfmPerM2 = ArchDxfUiHelpers.MakeHighlightBox("12.0");
            ArchDxfUiHelpers.AddRow(grid, r++, "Cooling Airflow Factor (CFM / m²):", _txtCfmPerM2);

            _txtHeightM = ArchDxfUiHelpers.MakeBox("3.5");
            ArchDxfUiHelpers.AddRow(grid, r++, "Ceiling Height (m):", _txtHeightM);

            _txtAch = ArchDxfUiHelpers.MakeBox("10.0");
            ArchDxfUiHelpers.AddRow(grid, r++, "Air Changes — ACH (Smoke/Fresh/Parking):", _txtAch);

            _txtStories = ArchDxfUiHelpers.MakeBox("4");
            ArchDxfUiHelpers.AddRow(grid, r++, "Building Stories (لضغط السلالم NFPA 92):", _txtStories);

            _txtMaxVel = ArchDxfUiHelpers.MakeBox("6.5");
            ArchDxfUiHelpers.AddRow(grid, r++, "Max Main Duct Velocity (m/s):", _txtMaxVel);

            _txtMaxDuctH = ArchDxfUiHelpers.MakeBox("350");
            ArchDxfUiHelpers.AddRow(grid, r++, "Max Duct Height (mm):", _txtMaxDuctH);

            _cmbSubMainMode = new ComboBox { Height = 26 };
            _cmbSubMainMode.Items.Add("Hierarchical: Main → Sub-Main Wings → Room Branches (التوزيع الهرمي بالمسار — موصى به)");
            _cmbSubMainMode.Items.Add("Hierarchical w/ Uniform Sub-Main Size (تثبيت مقاس الـ Sub-Main بطول المسار الفرعي)");
            _cmbSubMainMode.Items.Add("Direct Single Corridor Trunk (محور رئيسي مباشر للطرقة فقط)");
            _cmbSubMainMode.SelectedIndex = 0;
            ArchDxfUiHelpers.AddRow(grid, r++, "Duct Network Routing (هيكلة الصاج والـ Sub-Main):", _cmbSubMainMode);

            _txtBop = ArchDxfUiHelpers.MakeBox("3200");
            ArchDxfUiHelpers.AddRow(grid, r++, "Duct Elevation BOP (mm):", _txtBop);

            root.Children.Add(grid);

            _lblModeHint = new TextBlock
            {
                FontSize = 11.8,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(140, 235, 185)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8)
            };
            root.Children.Add(_lblModeHint);

            _chkAutoFsd = ArchDxfUiHelpers.MakeChk("Auto-Insert Fire/Smoke Dampers (FSD/FD) at Rated Wall Penetrations (SBC 501 / NFPA 90A)", true);
            _chkPickUnitLocation = ArchDxfUiHelpers.MakeChk("Pick Fan / AHU Start Location Manually (إلغاء التحديد = الوضع تلقائياً عند المنور/الحافة)", true);
            _chkInsertSchedule = ArchDxfUiHelpers.MakeChk("Insert Auto HVAC Room-by-Room & ESP Schedule next to Plan", true);
            root.Children.Add(_chkAutoFsd);
            root.Children.Add(_chkPickUnitLocation);
            root.Children.Add(_chkInsertSchedule);

            dock.Children.Add(root);
            Content = dock;

            OnSystemChanged(null, null);
        }

        private void OnSystemChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = Math.Max(0, _cmbSystem.SelectedIndex);
            if (idx == 0)
            {
                _txtCfmPerM2.Text = "12.0"; _txtMaxVel.Text = "6.5"; _txtMaxDuctH.Text = "350";
                _lblModeHint.Text = "Cooling Mode: Corridor Supply Trunk + Return Trunk (connected to all RCDs), Double-Line Room Branches w/ VCD, and Dedicated Toilet Exhaust (EF-01 / ECD — no toilet return).";
            }
            else if (idx == 1)
            {
                _txtAch.Text = "10.0"; _txtMaxVel.Text = "10.0"; _txtMaxDuctH.Text = "400";
                _lblModeHint.Text = "Smoke Extract Mode (SEF): Corridor trunk + room extract branches avoiding columns & stairs, with FSD at fire barriers and full ESP calculation.";
            }
            else if (idx == 2)
            {
                _txtAch.Text = "8.0"; _txtMaxVel.Text = "7.5"; _txtMaxDuctH.Text = "350";
                _lblModeHint.Text = "NFPA 92 Pressurization Mode (PF): Calculates open exit door (1.0 m/s) + closed-door crack leakage across stories at 50 Pa + 15% safety, and places Barometric PRD.";
            }
            else if (idx == 3)
            {
                _txtAch.Text = "4.0"; _txtMaxVel.Text = "6.5"; _txtMaxDuctH.Text = "350";
                _lblModeHint.Text = "Fresh / Make-Up Air Mode (FAHU): Corridor trunk + room supply branches avoiding columns & stairs, with VCDs, FSDs, and ESP calculation.";
            }
            else
            {
                _txtAch.Text = "10.0"; _txtMaxVel.Text = "10.0"; _txtMaxDuctH.Text = "400";
                _lblModeHint.Text = "Basement / Parking Mode: 10 ACH smoke & CO extract layout avoiding parking columns and stair cores, with FSDs and ESP schedule.";
            }
        }

        private void OnOkClick()
        {
            SelectedSystem = (ArchHvacSystemChoice)Math.Max(0, _cmbSystem.SelectedIndex);
            SubMainRoutingMode = (HvacSubMainMode)Math.Max(0, _cmbSubMainMode.SelectedIndex);
            CfmPerM2 = ArchDxfUiHelpers.ParsePos(_txtCfmPerM2.Text, 12.0);
            CeilingHeightM = ArchDxfUiHelpers.ParsePos(_txtHeightM.Text, 3.5);
            Ach = ArchDxfUiHelpers.ParsePos(_txtAch.Text, 10.0);
            BuildingStories = Math.Max(1, Math.Min(80, (int)Math.Round(ArchDxfUiHelpers.ParsePos(_txtStories.Text, 4.0))));
            MaxVelMs = ArchDxfUiHelpers.ParsePos(_txtMaxVel.Text, 7.0);
            MaxDuctHeightMm = ArchDxfUiHelpers.ParsePos(_txtMaxDuctH.Text, 350.0);
            BopMm = ArchDxfUiHelpers.ParsePos(_txtBop.Text, 3200.0);
            AutoInsertFireSmokeDampers = _chkAutoFsd.IsChecked == true;
            PickUnitLocationManually = _chkPickUnitLocation.IsChecked == true;
            InsertSchedule = _chkInsertSchedule.IsChecked == true;
            DialogResult = true;
            Close();
        }
    }

    // =========================================================================
    // 3. AUTO FIRE ALARM FROM ARCH DXF
    // =========================================================================
    public class AutoFaFromArchDialog : Window
    {
        private readonly TextBox _txtLoopNo;
        private readonly TextBox _txtStartAddr;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly CheckBox _chkAutoMcpSrn;
        private readonly CheckBox _chkAutoIsoMod;
        private readonly CheckBox _chkPickFacp;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkSchedule;

        public int LoopNumber { get; private set; } = 1;
        public int StartAddress { get; private set; } = 1;
        public double MaxSxM { get; private set; } = 7.5;
        public double MaxSyM { get; private set; } = 7.5;
        public bool AutoPlaceMcpAndSrn { get; private set; } = true;
        public bool AutoPlaceIsoAndModules { get; private set; } = true;
        public bool PickFacpManually { get; private set; } = false;
        public bool ShowCoverage { get; private set; } = false;
        public bool InsertSchedule { get; private set; } = true;

        public AutoFaFromArchDialog(ArchPlanScanResult scan, string sourceLabel)
        {
            Title = "Auto Fire Alarm System from Arch DXF (NFPA 72 & SBC 801 Sec. 907)";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };
            ArchDxfUiHelpers.MakeFooter(dock, "Auto-Design & Draw Fire Alarm Loop (رسم نظام الإنذار)", WpfColor.FromRgb(205, 45, 45), OnOkClick, () => { DialogResult = false; Close(); });

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
            root.Children.Add(ArchDxfUiHelpers.MakeTitle("Auto Addressable Fire Alarm from Arch DXF", WpfColor.FromRgb(255, 115, 115)));

            int heatRooms = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.MechanicalRoom || s.Kind == ArchSpaceKind.FirePumpRoom);
            int multiRooms = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.Parking || s.Kind == ArchSpaceKind.StorageRoom);
            int smokeRooms = Math.Max(0, scan.AllSpaces.Count - heatRooms - multiRooms);

            root.Children.Add(ArchDxfUiHelpers.MakeScanBanner(
                $"Source: {sourceLabel}  |  Auto-Detected Spaces: {scan.AllSpaces.Count}\n" +
                $"• NFPA 72 Spacing: Smoke (SD ≤ 9.1m): {smokeRooms}  |  Heat (HD ≤ 6.0m): {heatRooms}  |  Multi (MD ≤ 7.0m): {multiRooms}\n" +
                $"• Corridors: {scan.Corridors.Count}  |  Stairs (MCP/MM): {scan.Stairs.Count}  |  Auto Loop Split > 95 Devices (20% Spare)"));

            var grid = ArchDxfUiHelpers.Create2ColGrid(245);
            int r = 0;

            _txtLoopNo = ArchDxfUiHelpers.MakeHighlightBox("1");
            ArchDxfUiHelpers.AddRow(grid, r++, "Starting Loop # (رقم اللوب الأول):", _txtLoopNo);

            _txtStartAddr = ArchDxfUiHelpers.MakeBox("1");
            ArchDxfUiHelpers.AddRow(grid, r++, "Starting Address (أول عنوان):", _txtStartAddr);

            _txtMaxSx = ArchDxfUiHelpers.MakeBox("7.50");
            ArchDxfUiHelpers.AddRow(grid, r++, "Smoke Detector Max Sx (m, ≤ 9.1m):", _txtMaxSx);

            _txtMaxSy = ArchDxfUiHelpers.MakeBox("7.50");
            ArchDxfUiHelpers.AddRow(grid, r++, "Smoke Detector Max Sy (m, ≤ 9.1m):", _txtMaxSy);

            root.Children.Add(grid);

            _chkAutoMcpSrn = ArchDxfUiHelpers.MakeChk("Auto-Place Manual Call Points (MCP at Stairs) & Horn/Strobes (SRN in Corridors — SBC 801)", true);
            _chkAutoIsoMod = ArchDxfUiHelpers.MakeChk("Auto-Place Isolator Modules (ISO every 20 devices) + Monitor/Control Modules (MM/CM)", true);
            _chkPickFacp = ArchDxfUiHelpers.MakeChk("Pick FACP / Loop Start Location Manually (إلغاء = الوضع تلقائياً عند المدخل/السلم)", false);
            _chkCoverage = ArchDxfUiHelpers.MakeChk("Show Detector Coverage Circles", false);
            _chkSchedule = ArchDxfUiHelpers.MakeChk("Insert Auto Fire Alarm Compliance & Loop Summary Schedule", true);

            root.Children.Add(_chkAutoMcpSrn);
            root.Children.Add(_chkAutoIsoMod);
            root.Children.Add(_chkPickFacp);
            root.Children.Add(_chkCoverage);
            root.Children.Add(_chkSchedule);

            dock.Children.Add(root);
            Content = dock;
        }

        private void OnOkClick()
        {
            LoopNumber = Math.Max(1, (int)Math.Round(ArchDxfUiHelpers.ParsePos(_txtLoopNo.Text, 1.0)));
            StartAddress = Math.Max(1, (int)Math.Round(ArchDxfUiHelpers.ParsePos(_txtStartAddr.Text, 1.0)));
            MaxSxM = Math.Min(9.1, ArchDxfUiHelpers.ParsePos(_txtMaxSx.Text, 7.5));
            MaxSyM = Math.Min(9.1, ArchDxfUiHelpers.ParsePos(_txtMaxSy.Text, 7.5));
            AutoPlaceMcpAndSrn = _chkAutoMcpSrn.IsChecked == true;
            AutoPlaceIsoAndModules = _chkAutoIsoMod.IsChecked == true;
            PickFacpManually = _chkPickFacp.IsChecked == true;
            ShowCoverage = _chkCoverage.IsChecked == true;
            InsertSchedule = _chkSchedule.IsChecked == true;
            DialogResult = true;
            Close();
        }
    }

    // =========================================================================
    // 4. AUTO LIFE SAFETY FROM ARCH DXF
    // =========================================================================
    public enum AutoLsArchAction
    {
        Cancel = 0,
        ConfirmOrAddStairs = 1,
        ConfirmOrAddCorridors = 2,
        ConfirmOrAddRooms = 3,
        GenerateFullLifeSafety = 4
    }

    public class AutoLsFromArchConfirmDialog : Window
    {
        private readonly ComboBox _cmbOccupancy;
        private readonly CheckBox _chkSprk;
        private readonly CheckBox _chkHighRise;
        private readonly CheckBox _chkWalls;
        private readonly CheckBox _chkOcc;
        private readonly CheckBox _chkTravel;
        private readonly CheckBox _chkSymbols;

        public AutoLsArchAction ChosenAction { get; private set; } = AutoLsArchAction.Cancel;
        public int OccupancyIndex { get; private set; }
        public bool IsSprinklered { get; private set; } = true;
        public bool IsHighRise { get; private set; } = false;
        public bool GenFireWalls { get; private set; } = true;
        public bool GenOccupantLoad { get; private set; } = true;
        public bool GenEgressPaths { get; private set; } = true;
        public bool GenSymbols { get; private set; } = true;

        public AutoLsFromArchConfirmDialog(
            string sourceLabel,
            ArchPlanScanResult scan,
            List<EgressRoomDoorInfo> rooms,
            List<EgressCorridorZone> corridors,
            List<EscapeStairInfo> stairs,
            int occIdx,
            bool sprk,
            bool highRise)
        {
            Title = "Auto Life Safety from Arch DXF — Confirm Detected Elements (SBC 201 / NFPA 101)";
            Width = 650;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };
            ArchDxfUiHelpers.MakeFooter(
                dock,
                "Confirm & Draw Full Life Safety Plan (تأكيد ورسم السلامة المعمارية)",
                WpfColor.FromRgb(35, 160, 95),
                () => { SaveSelections(); ChosenAction = AutoLsArchAction.GenerateFullLifeSafety; DialogResult = true; Close(); },
                () => { ChosenAction = AutoLsArchAction.Cancel; DialogResult = false; Close(); });

            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
            root.Children.Add(ArchDxfUiHelpers.MakeTitle("Auto Life Safety from Arch DXF — Review & Confirm", WpfColor.FromRgb(120, 240, 175)));

            root.Children.Add(ArchDxfUiHelpers.MakeScanBanner(
                $"Source: {sourceLabel}  |  Auto-Detected from Plan:\n" +
                $"• Escape Stairs: {stairs.Count}  |  Corridors (الطرقة): {corridors.Count}  |  Rooms w/ Doors: {rooms.Count}  |  Protected Rooms: {scan.ProtectedRooms.Count}\n" +
                $"Review detected items below. Click any step to add/confirm missing Stairs, Corridors, or Doors, OR click Confirm to draw immediately!"));

            root.Children.Add(BuildConfirmRow(
                $"1. Escape Stairs & Stair Doors (السلالم وأبوابها): {stairs.Count} Confirmed",
                stairs.Count > 0 ? string.Join(", ", stairs.Select(s => s.Name)) : "No stairs auto-detected yet — click to pick stairs & doors!",
                "Add / Confirm\nStairs",
                stairs.Count > 0 ? WpfColor.FromRgb(45, 125, 95) : WpfColor.FromRgb(205, 65, 55),
                () => { SaveSelections(); ChosenAction = AutoLsArchAction.ConfirmOrAddStairs; DialogResult = true; Close(); }));

            root.Children.Add(BuildConfirmRow(
                $"2. Corridors / Hallways (الطرقات والممرات): {corridors.Count} Confirmed",
                corridors.Count > 0 ? $"{corridors.Count} corridor polyline(s) ready for Travel, Common Path & Dead-End routing." : "No corridor auto-detected — click to pick corridor(s) if floor is partitioned.",
                "Add / Confirm\nCorridors",
                corridors.Count > 0 ? WpfColor.FromRgb(45, 125, 95) : WpfColor.FromRgb(42, 122, 205),
                () => { SaveSelections(); ChosenAction = AutoLsArchAction.ConfirmOrAddCorridors; DialogResult = true; Close(); }));

            root.Children.Add(BuildConfirmRow(
                $"3. Rooms & Room Doors (الغرف وأبوابها): {rooms.Count} Confirmed",
                rooms.Count > 0 ? $"{rooms.Count} room(s) linked with doors onto corridors." : "Click to pick additional rooms & doors if needed.",
                "Add / Confirm\nRooms",
                WpfColor.FromRgb(55, 105, 155),
                () => { SaveSelections(); ChosenAction = AutoLsArchAction.ConfirmOrAddRooms; DialogResult = true; Close(); }));

            var grid = ArchDxfUiHelpers.Create2ColGrid(235);
            _cmbOccupancy = new ComboBox { Height = 26 };
            foreach (var p in LifeSafetyCatalog.ProtectionProfiles)
                _cmbOccupancy.Items.Add(p.GroupTitle);
            _cmbOccupancy.SelectedIndex = Math.Max(0, Math.Min(LifeSafetyCatalog.ProtectionProfiles.Length - 1, occIdx));
            ArchDxfUiHelpers.AddRow(grid, 0, "Primary Building Occupancy (الإشغال):", _cmbOccupancy);
            root.Children.Add(grid);

            _chkSprk = ArchDxfUiHelpers.MakeChk("Sprinklered Building (مبنى مغطى بالرشاشات — SBC 201 / NFPA 101)", sprk);
            _chkHighRise = ArchDxfUiHelpers.MakeChk("High-Rise Building (>= 4 Stories — 2-HR Stair/Shaft Barriers)", highRise);
            _chkWalls = ArchDxfUiHelpers.MakeChk("Draw Fire-Rated Barrier Walls (Stairs, Shafts, Elec, Pump, Mech)", true);
            _chkOcc = ArchDxfUiHelpers.MakeChk("Draw Occupant Load Circles + Exit Count & Width Capacity Check (SBC 201)", true);
            _chkTravel = ArchDxfUiHelpers.MakeChk("Compute & Draw Travel Distance, Common Path, Dead-End & Exit Separation", true);
            _chkSymbols = ArchDxfUiHelpers.MakeChk("Place Real EXIT Signs, EM Emergency Lights & NFPA 10 Fire Extinguishers (FE)", true);

            root.Children.Add(_chkSprk);
            root.Children.Add(_chkHighRise);
            root.Children.Add(_chkWalls);
            root.Children.Add(_chkOcc);
            root.Children.Add(_chkTravel);
            root.Children.Add(_chkSymbols);

            dock.Children.Add(root);
            Content = dock;
        }

        private Border BuildConfirmRow(string title, string detail, string btnLabel, WpfColor col, Action onClick)
        {
            var border = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 80, 100)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6)
            };
            var dp = new DockPanel { LastChildFill = true };
            var btn = new Button
            {
                Content = btnLabel, Width = 110, Height = 38, Margin = new Thickness(10, 0, 0, 0),
                Background = new WpfSolidColorBrush(col), Foreground = WpfBrushes.White,
                FontSize = 11.2, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            btn.Click += (s, e) => onClick();
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)) });
            sp.Children.Add(new TextBlock { Text = detail, FontSize = 11.2, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(200, 218, 236)), TextWrapping = TextWrapping.Wrap });
            dp.Children.Add(sp);
            border.Child = dp;
            return border;
        }

        private void SaveSelections()
        {
            OccupancyIndex = Math.Max(0, _cmbOccupancy.SelectedIndex);
            IsSprinklered = _chkSprk.IsChecked == true;
            IsHighRise = _chkHighRise.IsChecked == true;
            GenFireWalls = _chkWalls.IsChecked == true;
            GenOccupantLoad = _chkOcc.IsChecked == true;
            GenEgressPaths = _chkTravel.IsChecked == true;
            GenSymbols = _chkSymbols.IsChecked == true;
        }
    }

    internal static class ArchDxfUiHelpers
    {
        public static Border MakeFooter(DockPanel dock, string okTxt, WpfColor okCol, Action onOk, Action onCancel)
        {
            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

            var btnOk = new Button
            {
                Content = okTxt, MinWidth = 310, Padding = new Thickness(14, 0, 14, 0), Height = 38,
                Margin = new Thickness(0, 0, 10, 0), Background = new WpfSolidColorBrush(okCol),
                Foreground = WpfBrushes.White, FontSize = 13, FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) => onOk();

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 85, Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => onCancel();

            row.Children.Add(btnOk);
            row.Children.Add(btnCancel);
            btnBorder.Child = row;
            dock.Children.Add(btnBorder);
            return btnBorder;
        }

        public static TextBlock MakeTitle(string t, WpfColor c) => new TextBlock
        {
            Text = t, FontSize = 16, FontWeight = FontWeights.Bold,
            Foreground = new WpfSolidColorBrush(c), Margin = new Thickness(0, 0, 0, 8)
        };

        public static Border MakeScanBanner(string txt)
        {
            var b = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 40, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 120, 160)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            b.Child = new TextBlock
            {
                Text = txt, FontSize = 11.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 232, 248)),
                TextWrapping = TextWrapping.Wrap, LineHeight = 18
            };
            return b;
        }

        public static Grid Create2ColGrid(double col0W)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(col0W) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        public static void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        public static TextBox MakeBox(string v) => new TextBox
        {
            Text = v, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(40, 46, 56)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(82, 94, 110))
        };

        public static TextBox MakeHighlightBox(string v) => new TextBox
        {
            Text = v, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 52, 74)), Foreground = WpfBrushes.White,
            FontWeight = FontWeights.Bold, BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 185, 255)),
            BorderThickness = new Thickness(1.5)
        };

        public static CheckBox MakeChk(string t, bool c) => new CheckBox
        {
            Content = t, IsChecked = c, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 230, 240)),
            FontSize = 12, Margin = new Thickness(0, 2.5, 0, 2.5)
        };

        public static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    // =========================================================================
    // الأوامر الأربعة المحدّثة: Auto Design from Arch DXF (v9.2 — Trunk-and-Branch + Zero Overlap)
    // =========================================================================
    public class ArchDxfAutoDesignCommands
    {
        // =====================================================================
        // COMMAND 1: AUTO_FIRE_FROM_ARCH (Corridor Cross-Main + Room Branches + Wall-Mounted FHC)
        // =====================================================================
        [CommandMethod("AUTO_FIRE_FROM_ARCH")]
        public void RunAutoFireFromArchDxf()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeCatalog.EnsurePipeLayersExist(db);
            PipeAccessoriesBuilder.EnsureLayersExist(db);
            FireSuppressionBuilder.EnsureLayersExist(db);

            ArchPlanScanResult scan = ArchPlanDxfLoader.PromptAndScanPlan(db, ed, "Auto Fire from Arch DXF", out string srcLabel);
            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto Fire DXF] No enclosed spaces found. Check DXF/drawing units (mm).");
                return;
            }

            var dlg = new AutoFireFromArchDialog(scan, srcLabel);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            var risers = new List<Point3d>();
            for (int r = 1; r <= dlg.RiserCount; r++)
            {
                PromptPointResult ppr = ed.GetPoint(
                    $"\nPick location for Fire Riser #{r} of {dlg.RiserCount} (مكان الصاعد رقم {r} داخل المبنى): ");
                if (ppr.Status != PromptStatus.OK) return;
                risers.Add(new Point3d(ppr.Value.X, ppr.Value.Y, 0.0));
            }

            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 180.0);
            var labelGuard = new LabelCollisionGuard(scan);
            ExecuteAutoFireMultiRiser(db, ed, scan, risers, router, labelGuard, dlg);
        }

        private void ExecuteAutoFireMultiRiser(
            Database db,
            Editor ed,
            ArchPlanScanResult scan,
            List<Point3d> risers,
            ObstacleAwareOrthogonalRouter router,
            LabelCollisionGuard labelGuard,
            AutoFireFromArchDialog dlg)
        {
            var elecRooms = scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.ElectricalRoom).ToList();
            var wetZones = scan.AllSpaces.Where(s =>
                s.Kind != ArchSpaceKind.ElectricalRoom &&
                s.Kind != ArchSpaceKind.ExitStair &&
                s.Kind != ArchSpaceKind.ElevatorShaft &&
                s.Kind != ArchSpaceKind.ServiceShaft &&
                s.AreaM2 >= 2.0).ToList();

            var zoneRooms = new List<List<DetectedArchSpace>>();
            for (int i = 0; i < risers.Count; i++) zoneRooms.Add(new List<DetectedArchSpace>());
            foreach (var rm in wetZones)
                zoneRooms[NearestRiserIndex(rm.Centroid, risers)].Add(rm);

            var corridorSpaces = scan.AllSpaces
                .Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby)
                .ToList();

            // =========================================================================
            // 1. تحديد أماكن صناديق الحريق FHC (100 GPM) حصرياً على جدران الطرقات الواسعة (>= 1100مم)
            //    عند مخارج السلالم أولاً ثم في منتصف الطرقة فقط (ممنوع تماماً داخل المكاتب أو الحمامات!)
            // =========================================================================
            var fhcLocations = new List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)>();
            if (dlg.PlaceFhc100Gpm)
            {
                double reachMm = dlg.FhcCoverageRadiusM * 1000.0;

                // [1] صندوق 100 GPM على جدار الطرقة بجانب باب كل سلم هروب (SBC 801 Sec. 905)
                foreach (var st in scan.Stairs)
                {
                    Point3d rawAnchor;
                    if (st.ConnectedDoors.Count > 0)
                    {
                        var door = st.ConnectedDoors[0];
                        Vector3d doorAxis = new Vector3d(Math.Cos(door.Rotation), Math.Sin(door.Rotation), 0.0);
                        Point3d sA = door.Position + doorAxis * (door.WidthMm * 0.5 + 520.0);
                        Point3d sB = door.Position - doorAxis * (door.WidthMm * 0.5 + 520.0);
                        rawAnchor = IsInsideAnyCorridor(sA, corridorSpaces) ? sA : sB;
                    }
                    else
                    {
                        rawAnchor = new Point3d(st.Centroid.X, st.MinY - 300.0, 0.0);
                    }

                    Point3d wallSnap = SnapStrictlyToCorridorWall(rawAnchor, corridorSpaces, scan.Doors, 220.0);
                    Point2d safe2 = router.NudgePointAwayFromColumns(new Point2d(wallSnap.X, wallSnap.Y), null, 320.0);
                    Point3d pos = new Point3d(safe2.X, safe2.Y, 0.0);
                    if (!fhcLocations.Any(f => f.Pos.DistanceTo(pos) < 8500.0))
                        fhcLocations.Add((pos, NearestRiserIndex(pos, risers), $"Corridor @ {st.CleanTitle}", 0.0));
                }

                // [2] فحص مدى تغطية الخرطوم <= 30م وإضافة صناديق على جدار الطرقة فقط عند الحاجة
                var checkPoints = new List<Point3d>();
                foreach (var sp in scan.AllSpaces)
                {
                    if (sp.Kind == ArchSpaceKind.ExitStair || sp.Kind == ArchSpaceKind.ElevatorShaft || sp.Kind == ArchSpaceKind.ServiceShaft)
                        continue;
                    checkPoints.Add(sp.Centroid);
                }

                int guard = 0;
                while (guard++ < 10)
                {
                    Point3d uncovered = Point3d.Origin;
                    double worstWalkMm = 0.0;
                    foreach (var cp in checkPoints)
                    {
                        double minWalk = double.MaxValue;
                        foreach (var f in fhcLocations)
                        {
                            double walkMm = ComputePolylineLenMm(router.Route(f.Pos, cp));
                            if (walkMm < minWalk) minWalk = walkMm;
                        }
                        if (minWalk > worstWalkMm) { worstWalkMm = minWalk; uncovered = cp; }
                    }

                    if (fhcLocations.Count > 0 && worstWalkMm <= reachMm)
                        break;

                    Point3d corrTarget = uncovered;
                    if (corridorSpaces.Count > 0)
                    {
                        var nearestCorr = corridorSpaces.OrderBy(c => c.Centroid.DistanceTo(uncovered)).First();
                        corrTarget = WorstCaseTravelSolver.NearestPointOnPolygon(uncovered, nearestCorr.Polygon);
                    }

                    Point3d wallSnap = SnapStrictlyToCorridorWall(corrTarget, corridorSpaces, scan.Doors, 220.0);
                    Point2d safe2 = router.NudgePointAwayFromColumns(new Point2d(wallSnap.X, wallSnap.Y), null, 320.0);
                    Point3d pos = new Point3d(safe2.X, safe2.Y, 0.0);
                    if (fhcLocations.Any(f => f.Pos.DistanceTo(pos) < 6000.0)) break;
                    fhcLocations.Add((pos, NearestRiserIndex(pos, risers), "Corridor Mid-Zone (30m Reach)", 0.0));
                }

                if (fhcLocations.Count > 0)
                {
                    var maxPerFhc = new double[fhcLocations.Count];
                    foreach (var cp in checkPoints)
                    {
                        int bestIdx = 0;
                        double bestW = double.MaxValue;
                        for (int i = 0; i < fhcLocations.Count; i++)
                        {
                            double wMm = ComputePolylineLenMm(router.Route(fhcLocations[i].Pos, cp));
                            if (wMm < bestW) { bestW = wMm; bestIdx = i; }
                        }
                        if (bestW < 1e20 && bestW / 1000.0 > maxPerFhc[bestIdx])
                            maxPerFhc[bestIdx] = bestW / 1000.0;
                    }
                    for (int i = 0; i < fhcLocations.Count; i++)
                    {
                        var cur = fhcLocations[i];
                        fhcLocations[i] = (cur.Pos, cur.RiserIdx, cur.LocationDesc, maxPerFhc[i]);
                    }
                }
            }

            string pipeLayer = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");
            int totalSprinklers = 0;
            int totalFm200 = 0;
            int coldSolderWarnings = 0;
            double maxNfpaZoneAreaM2 = dlg.HazardName.ToUpperInvariant().Contains("EXTRA") ? 2323.0 : 4831.0;
            var zoneStats = new List<(int RiserNo, int Rooms, double AreaM2, int Spks, int Fhcs, double MainDn, bool AreaOk)>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId spkBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_SPK_PEND_0",
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(SprinklerType.PEND, 0.0, isPreview: false));
                ObjectId fhcBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_FF_FHC",
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.FHC, isPreview: false));
                ObjectId zcvBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_FF_ZCV",
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.ZCV, isPreview: false));
                ObjectId tdvBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_FV_TDV_25",
                    () => FireSuppressionBuilder.BuildFireValveLocal(FireValveType.TDV, PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 25.0), isPreview: false));
                ObjectId riserBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_RISER_FF_DN100",
                    () => PipeAccessoriesBuilder.BuildRiserLocal(PipeRiserType.UP, PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 100.0), isPreview: false));

                for (int rIdx = 0; rIdx < risers.Count; rIdx++)
                {
                    Point3d riserPt = risers[rIdx];
                    var roomsInZone = zoneRooms[rIdx];
                    var zoneFhcList = fhcLocations.Where(f => f.RiserIdx == rIdx).ToList();
                    double zoneAreaM2 = roomsInZone.Sum(rm => rm.AreaM2);

                    // -----------------------------------------------------------------
                    // [أ] تحديد محور الطرقة الرئيسي (Corridor Spine Axis) حول هذا الصاعد
                    // -----------------------------------------------------------------
                    ComputeCorridorSpineFrame(riserPt, corridorSpaces, roomsInZone, out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine);

                    // -----------------------------------------------------------------
                    // [ب] توزيع الرشاشات داخل كل غرفة + بناء شبكة الغرفة النظيفة بأقطار NFPA 13 ومشتركات Tee 90°
                    // -----------------------------------------------------------------
                    int zoneSpkCount = 0;
                    var roomTakeoffs = new List<(DetectedArchSpace Room, Point3d HeaderFeedPt, Point3d RemoteEndPt, int SpkCount, double BranchDn, double SpineS, int SideSign)>();

                    foreach (var rm in roomsInZone)
                    {
                        string rmHazard = (rm.Kind == ArchSpaceKind.StorageRoom || rm.Kind == ArchSpaceKind.MechanicalRoom)
                            ? "Extra Hazard" : dlg.HazardName;
                        double sx = dlg.MaxSxM;
                        double sy = dlg.MaxSyM;

                        var calc = SprinklerPolygonCalculator.ComputeGridExactSpacing(rm.Polygon, sx, sy);
                        if (calc.Points.Count == 0) continue;

                        if ((calc.Cols > 1 && calc.ActualSxM < 1.80) || (calc.Rows > 1 && calc.ActualSyM < 1.80))
                            coldSolderWarnings++;

                        var nudgedRows = new List<List<Point3d>>();
                        foreach (var row in calc.RowGroups)
                        {
                            var nr = new List<Point3d>();
                            foreach (var p2 in row)
                            {
                                Point2d safeP = router.NudgePointAwayFromColumns(p2, rm.Polygon, 380.0);
                                Point3d sp3 = new Point3d(safeP.X, safeP.Y, 0.0);
                                var spRef = new BlockReference(sp3, spkBlkId) { Layer = PipeAccessoriesBuilder.SprinklerLayer };
                                space.AppendEntity(spRef); tr.AddNewlyCreatedDBObject(spRef, true);
                                PipeAccessoryXDataHelper.Attach(tr, db, spRef, "SPRINKLER", "PEND", $"SPK-Z{rIdx + 1}", 15.0, 0.0);
                                nr.Add(sp3);
                                zoneSpkCount++;
                                totalSprinklers++;
                            }
                            if (nr.Count > 0) nudgedRows.Add(nr);
                        }

                        if (nudgedRows.Count == 0) continue;

                        int rmSpks = nudgedRows.Sum(x => x.Count);
                        double rmBrDn = SprinklerPolygonCalculator.GetNfpaPipeDn(rmSpks, rmHazard);

                        // نقطة الاتصال المتوقعة على محور الطرقة لهذه الغرفة
                        Point3d doorRef = rm.ConnectedDoors.Count > 0 ? rm.ConnectedDoors[0].Position : rm.Centroid;
                        double sProj = (doorRef - spineAnchor).DotProduct(uSpine);
                        Point3d spineNearPt = spineAnchor + uSpine * sProj;
                        double sideDot = (rm.Centroid - spineNearPt).DotProduct(nSpine);
                        int sideSign = sideDot >= 0.0 ? 1 : -1;

                        // رسم خطوط الرشاشات داخل الغرفة مع هيدر جانبي واحد ومشتركات Tee 90° مقصوصة بدقة
                        Point3d roomFeedPt = DrawCleanRoomSprinklerBranches(
                            tr, db, space, nudgedRows, spineNearPt, rmHazard, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, out Point3d remoteSpk);

                        double feedS = (roomFeedPt - spineAnchor).DotProduct(uSpine);
                        roomTakeoffs.Add((rm, roomFeedPt, remoteSpk, rmSpks, rmBrDn, feedS, sideSign));
                    }

                    double riserDn = zoneSpkCount > 100 ? 150.0 : (zoneSpkCount > 40 || zoneFhcList.Count >= 2 ? 100.0 : 80.0);

                    // -----------------------------------------------------------------
                    // [ج] التسلسل الهيدروليكي الصحيح 100% (NFPA 13 / NFPA 14 / SBC 801):
                    //     1) الصاعد الرئيسي FIRE RISER
                    //     2) مشترك Tee 90° قبل الـ ZCV -> خط صناديق الحريق DN65 موازي في الطرقة بإزاحة +260مم
                    //     3) محبس التحكم بالزون ZCV على بُعد 750مم بعد تفريعة الصناديق
                    //     4) خط رئيسي واحد مستقيم في الطرقة (جناح أمامي + جناح خلفي) بمشتركات Tee 90° واضحة ومقصوصة لكل غرفة!
                    // -----------------------------------------------------------------
                    var rRef = new BlockReference(riserPt, riserBlkId) { Layer = PipeAccessoriesBuilder.FireEqLayer };
                    space.AppendEntity(rRef); tr.AddNewlyCreatedDBObject(rRef, true);
                    PipeAccessoryXDataHelper.Attach(tr, db, rRef, "RISER", "FF_RISER_UP", $"FIRE-RISER-{rIdx + 1:00} (DN{riserDn:0})", riserDn, 0.0);

                    // نقطة دخول الصاعد على محور الطرقة (Pre-ZCV Tee Point)
                    Point3d preZcvPt = spineAnchor;
                    if (riserPt.DistanceTo(preZcvPt) > 120.0)
                    {
                        var riserStub = BuildClean2LegOrtho(riserPt, preZcvPt, nSpine, uSpine);
                        DrawTrimmedPipePolyline(tr, db, space, riserStub, riserDn, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard);
                    }

                    // 1) تفريعة صناديق الحريق FHC (DN65) قبل الـ ZCV مباشرة عبر Tee 90° واضح!
                    double riserOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, riserDn);
                    double fhcOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 65.0);
                    Point3d zcvEntryStart = preZcvPt;

                    if (zoneFhcList.Count > 0)
                    {
                        Vector3d fhcTakeoffDir = nSpine; // إزاحة خط الصناديق 260مم جانباً عن خط الرشاشات لعدم التداخل!
                        var preTeeEnts = new List<Entity>();
                        PipeTeeMetrics preM = PipeGeometryBuilder.BuildPipeTee90(
                            preTeeEnts, preZcvPt, uSpine, fhcTakeoffDir, riserOd, fhcOd, pipeLayer, dlg.DoubleLinePipes, false, 1);
                        foreach (var e in preTeeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d fhcTeeOutlet = preZcvPt + fhcTakeoffDir * preM.BranchOutletDist;
                        Point3d fhcSpineAnchor = preZcvPt + fhcTakeoffDir * 280.0;
                        if (fhcTeeOutlet.DistanceTo(fhcSpineAnchor) > 25.0)
                        {
                            PipeGeometryBuilder.AppendStraightPipeSegment(
                                tr, db, space, fhcTeeOutlet, fhcSpineAnchor, PipeMaterial.SteelFire, "FF", 65.0, dlg.PipeElevationMm - 150.0, dlg.DoubleLinePipes, addTag: false);
                        }

                        // رسم شبكة تغذية صناديق الحريق DN65 الموازية في الطرقة بمشتركات Tee 90° واضحة
                        DrawPreZcvFhcCorridorNetwork(
                            tr, db, space, fhcSpineAnchor, uSpine, fhcTakeoffDir, zoneFhcList,
                            fhcBlkId, pipeLayer, dlg.PipeElevationMm - 150.0, dlg.DoubleLinePipes, labelGuard);

                        zcvEntryStart = preZcvPt + uSpine * preM.BodyHalfLen;
                    }

                    // 2) تركيب مجموعة محبس التحكم بالزون ZCV بعد تفريعة الصناديق بـ 850مم
                    Point3d zcvPt = preZcvPt + uSpine * 850.0;
                    if (zcvEntryStart.DistanceTo(zcvPt) > 60.0)
                    {
                        PipeGeometryBuilder.AppendStraightPipeSegment(
                            tr, db, space, zcvEntryStart, zcvPt, PipeMaterial.SteelFire, "FF", riserDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, addTag: false);
                    }

                    var zRef = new BlockReference(zcvPt, zcvBlkId)
                    {
                        Layer = PipeAccessoriesBuilder.FireEqLayer,
                        Rotation = Math.Atan2(uSpine.Y, uSpine.X)
                    };
                    space.AppendEntity(zRef); tr.AddNewlyCreatedDBObject(zRef, true);
                    PipeAccessoryXDataHelper.Attach(tr, db, zRef, "ZCV", "ZCV", $"ZCV-{rIdx + 1:00} (DN{riserDn:0})", riserDn, 0.0);

                    PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, riserPt + new Vector3d(0, 360.0, 0),
                        $"%%C{(riserDn >= 140 ? "6" : (riserDn >= 95 ? "4" : "3"))}\" FIRE RISER #{rIdx + 1:00}\\PTO SPRINKLER SYSTEM", 105.0, 1, labelGuard);
                    PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, zcvPt - nSpine * 360.0,
                        $"ZONE CONTROL VALVE (ZCV-{rIdx + 1:00})\\P{FormatDnAsModonInch(riserDn)} B.S. SCH40", 95.0, 2, labelGuard);

                    // 3) تقسيم الغرف إلى جناحين رتيبين (أمامي +uSpine وخلفي -uSpine) بدءاً من مخرج الـ ZCV
                    //    بدون أي تراجع أو مواسير مكررة متراكبة!
                    double zcvS = (zcvPt - spineAnchor).DotProduct(uSpine);
                    Point3d zcvOutlet = zcvPt + uSpine * 340.0;

                    var fwdWing = roomTakeoffs.Where(t => t.SpineS >= zcvS).OrderBy(t => t.SpineS).ToList();
                    var bwdWing = roomTakeoffs.Where(t => t.SpineS < zcvS).OrderByDescending(t => t.SpineS).ToList();

                    Point3d farthestRemoteSpk = zcvOutlet;
                    double farthestRemoteDist = -1.0;

                    if (fwdWing.Count > 0)
                    {
                        DrawHierarchicalFireWing(
                            tr, db, space, zcvOutlet, spineAnchor, uSpine, nSpine, +1,
                            fwdWing, corridorSpaces, dlg.HazardName, dlg.SubMainMode, riserDn,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard,
                            ref farthestRemoteSpk, ref farthestRemoteDist);
                    }

                    if (bwdWing.Count > 0)
                    {
                        // تفريعة الجناح الخلفي من بعد الـ ZCV بإزاحة جانبية نظيفة -260مم لتفادي الرجوع فوق الـ ZCV!
                        Point3d bwdAnchor = spineAnchor - nSpine * 260.0;
                        Point3d bwdStart = zcvOutlet - nSpine * 260.0;
                        int bwdSpks = bwdWing.Sum(x => x.SpkCount);
                        double bwdMainDn = ResolveFireSubMainDn(Math.Max(1, bwdSpks), dlg.HazardName, dlg.SubMainMode, riserDn);

                        if (fwdWing.Count > 0)
                        {
                            double fwdMainDn = ResolveFireSubMainDn(Math.Max(1, fwdWing.Sum(x => x.SpkCount)), dlg.HazardName, dlg.SubMainMode, riserDn);
                            double mOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, Math.Max(fwdMainDn, bwdMainDn));
                            double bOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, bwdMainDn);
                            var splitTeeEnts = new List<Entity>();
                            PipeTeeMetrics sm = PipeGeometryBuilder.BuildPipeTee90(
                                splitTeeEnts, zcvOutlet, uSpine, -nSpine, mOd, bOd, pipeLayer, dlg.DoubleLinePipes, false, 1);
                            foreach (var e in splitTeeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                            Point3d tOut = zcvOutlet - nSpine * sm.BranchOutletDist;
                            if (tOut.DistanceTo(bwdStart) > 20.0)
                            {
                                AppendModonFireSegment(tr, db, space, tOut, bwdStart, bwdMainDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, addInchLabel: false);
                            }
                        }
                        else
                        {
                            DrawTrimmedPipePolyline(tr, db, space, new List<Point3d> { zcvOutlet, bwdStart }, bwdMainDn, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard);
                        }

                        DrawHierarchicalFireWing(
                            tr, db, space, bwdStart, bwdAnchor, uSpine, nSpine, -1,
                            bwdWing, corridorSpaces, dlg.HazardName, dlg.SubMainMode, riserDn,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard,
                            ref farthestRemoteSpk, ref farthestRemoteDist);
                    }

                    // 4) محبس الاختبار والتصريف (TDV DN25) عند أبعد رشاش هيدروليكياً بالزون
                    if (roomTakeoffs.Count > 0)
                    {
                        Point3d tdvPt = farthestRemoteSpk + uSpine * 420.0;
                        PipeGeometryBuilder.AppendStraightPipeSegment(
                            tr, db, space, farthestRemoteSpk, tdvPt, PipeMaterial.SteelFire, "FF", 25.0, dlg.PipeElevationMm, dlg.DoubleLinePipes, addTag: false);
                        var tdvRef = new BlockReference(tdvPt, tdvBlkId) { Layer = PipeAccessoriesBuilder.FireEqLayer };
                        space.AppendEntity(tdvRef); tr.AddNewlyCreatedDBObject(tdvRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, tdvRef, "FIRE_VALVE", "TDV", $"TDV-Z{rIdx + 1:00} (DN25)", 25.0, dlg.PipeElevationMm);
                        PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, tdvPt + new Vector3d(0, 220.0, 0),
                            $"INSPECTOR TEST (TDV-Z{rIdx + 1:00})\\PDN To Nearest Drain Point", 80.0, 2, labelGuard);
                    }

                    double zoneMainDn = SprinklerPolygonCalculator.GetNfpaPipeDn(Math.Max(1, zoneSpkCount), dlg.HazardName);
                    bool areaOk = zoneAreaM2 <= maxNfpaZoneAreaM2;
                    zoneStats.Add((rIdx + 1, roomsInZone.Count, zoneAreaM2, zoneSpkCount, zoneFhcList.Count, zoneMainDn, areaOk));
                }

                // 5. حماية غرف الكهرباء والسيرفرات بغاز نظيف FM-200
                if (dlg.ProtectElecWithFm200 && elecRooms.Count > 0)
                {
                    ObjectId nozId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "GAS_NOZ_FM200_360",
                        () => FireSuppressionBuilder.BuildGasNozzleLocal(GasSystemType.FM200, true, isPreview: false));
                    ObjectId cylId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "GAS_CYL_FM200_2",
                        () => FireSuppressionBuilder.BuildGasCylinderLocal(GasSystemType.FM200, 2, isPreview: false));

                    int bNo = 1;
                    foreach (var er in elecRooms)
                    {
                        var nRef = new BlockReference(er.Centroid, nozId) { Layer = FireSuppressionBuilder.GasEquipLayer };
                        space.AppendEntity(nRef); tr.AddNewlyCreatedDBObject(nRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, nRef, "GAS_NOZZLE", "FM200", "FM200-NOZ (360°)", 360.0, 0.0);

                        Point3d cPt = new Point3d(er.MinX + 420.0, er.MinY + 380.0, 0.0);
                        var cRef = new BlockReference(cPt, cylId) { Layer = FireSuppressionBuilder.GasEquipLayer };
                        space.AppendEntity(cRef); tr.AddNewlyCreatedDBObject(cRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, cRef, "GAS_CYL", "FM200", $"FM200-BANK-{bNo:00}", 2.0, 120.0);

                        PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, er.Centroid + new Vector3d(0, 260.0, 0),
                            $"FM-200 CLEAN AGENT\\P({er.CleanTitle} — NO WATER)", 95.0, 3, labelGuard);
                        totalFm200++;
                        bNo++;
                    }
                }

                // 6. جدول الحصر المعتمد للصواعد والـ ZCV وصناديق الحريق FHC
                if (dlg.InsertZoneSchedule)
                {
                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("Hazard & Exact User Spacing", $"{dlg.HazardName} | User Exact Sx={dlg.MaxSxM:0.00}m × Sy={dlg.MaxSyM:0.00}m (Auto Wall Distance)", 7),
                        ("Hydraulic Hierarchy", $"Riser -> Pre-ZCV DN65 FHC | ZCV -> Cross Main ({FormatFireSubMainModeLabel(dlg.SubMainMode)}) -> Sub-Main Wings -> Room Connections", 4)
                    };
                    foreach (var zs in zoneStats)
                    {
                        string areaTag = zs.AreaOk ? "OK" : $"EXCEEDS {maxNfpaZoneAreaM2:0}m²!";
                        rows.Add((
                            $"FIRE RISER #{zs.RiserNo:00} (ZCV+TDV)",
                            $"{zs.Rooms} Zones ({zs.AreaM2:0}m² [{areaTag}]) | {zs.Spks} Spk (DN{zs.MainDn:0}) | {zs.Fhcs} FHC",
                            zs.AreaOk ? (short)3 : (short)1));
                    }
                    for (int i = 0; i < fhcLocations.Count; i++)
                    {
                        var f = fhcLocations[i];
                        bool reachOk = f.MaxReachM <= dlg.FhcCoverageRadiusM + 0.5;
                        rows.Add((
                            $"FHC-{i + 1:00} (100 GPM — Pre-ZCV DN65)",
                            $"{f.LocationDesc} | Riser #{f.RiserIdx + 1:00} | Max Walk Reach = {f.MaxReachM:0.1}m / {dlg.FhcCoverageRadiusM:0}m [{(reachOk ? "PASS" : "CHECK")}]",
                            reachOk ? (short)3 : (short)2));
                    }
                    if (coldSolderWarnings > 0)
                        rows.Add(("NFPA 13 Spacing Check", $"⚠ {coldSolderWarnings} narrow room(s) have S < 1.80m — verify Cold Soldering baffle", 1));
                    if (totalFm200 > 0)
                        rows.Add(("Clean Agent Rooms (FM-200)", $"{totalFm200} Electrical / Server Room(s) Protected", 6));

                    DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + 700.0, scan.PlanMaxY, 0.0),
                        "AUTO FIRE FIGHTING MULTI-RISER, ZCV, TEE TAKEOFF & FHC SCHEDULE", rows, PipeCatalog.PipeTagLayer);
                }

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto Fire DXF] Complete! {risers.Count} Riser(s) -> Pre-ZCV FHC DN65 ({fhcLocations.Count} FHC) + ZCV -> " +
                $"Monotonic Corridor Cross-Main w/ Trimmed 90° Tees, {totalSprinklers} Sprinklers, {totalFm200} FM-200 room(s).");
        }

        /// <summary>
        /// يحدد محور الطرقة الرئيسي (Origin + Unit Direction + Normal) لتنظيم الخط الرئيسي بدون أي تعرّج أو تراكب
        /// </summary>
        private static void ComputeCorridorSpineFrame(
            Point3d riserPt, List<DetectedArchSpace> corridors, List<DetectedArchSpace> rooms,
            out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine)
        {
            if (corridors != null && corridors.Count > 0)
            {
                var corr = corridors.OrderBy(c => c.Centroid.DistanceTo(riserPt)).First();
                double cw = corr.MaxX - corr.MinX;
                double ch = corr.MaxY - corr.MinY;
                if (cw >= ch)
                {
                    uSpine = Vector3d.XAxis;
                    nSpine = Vector3d.YAxis;
                    double midY = (corr.MinY + corr.MaxY) * 0.5;
                    double clampedX = Math.Max(corr.MinX + 400.0, Math.Min(corr.MaxX - 400.0, riserPt.X));
                    spineAnchor = new Point3d(clampedX, midY, 0.0);
                }
                else
                {
                    uSpine = Vector3d.YAxis;
                    nSpine = Vector3d.XAxis;
                    double midX = (corr.MinX + corr.MaxX) * 0.5;
                    double clampedY = Math.Max(corr.MinY + 400.0, Math.Min(corr.MaxY - 400.0, riserPt.Y));
                    spineAnchor = new Point3d(midX, clampedY, 0.0);
                }
                return;
            }

            // إذا لم توجد طرقة منفصلة، نأخذ الاتجاه الأطول لتوزيع الغرف
            double spanX = rooms.Count > 0 ? rooms.Max(r => r.MaxX) - rooms.Min(r => r.MinX) : 10000.0;
            double spanY = rooms.Count > 0 ? rooms.Max(r => r.MaxY) - rooms.Min(r => r.MinY) : 10000.0;
            uSpine = spanX >= spanY ? Vector3d.XAxis : Vector3d.YAxis;
            nSpine = spanX >= spanY ? Vector3d.YAxis : Vector3d.XAxis;
            spineAnchor = riserPt;
        }

        private static string FormatFireSubMainModeLabel(FireSubMainDiameterMode mode)
        {
            if (mode == FireSubMainDiameterMode.Fixed3InchDn80) return "3\" (DN80) Fixed Sub-Main";
            if (mode == FireSubMainDiameterMode.Fixed2_5InchDn65) return "2.5\" (DN65) Fixed Sub-Main";
            return "Auto NFPA 13 Schedule";
        }

        /// <summary>
        /// يحسب قطر الخط الرئيسي / الفرعي (Cross Main / Sub-Main) وفق اختيار المهندس (3" ثابت / 2.5" ثابت / Auto NFPA 13)
        /// </summary>
        private static double ResolveFireSubMainDn(
            int remSpks, string hazardName, FireSubMainDiameterMode mode, double feedMainDn)
        {
            double nfpaDn = SprinklerPolygonCalculator.GetNfpaPipeDn(Math.Max(1, remSpks), hazardName);
            if (mode == FireSubMainDiameterMode.Fixed3InchDn80)
                return Math.Min(Math.Max(80.0, feedMainDn), Math.Max(80.0, nfpaDn));
            if (mode == FireSubMainDiameterMode.Fixed2_5InchDn65)
                return Math.Min(Math.Max(65.0, feedMainDn), Math.Max(65.0, nfpaDn));
            return nfpaDn;
        }

        private enum WingClusterKind
        {
            DirectSingleRoom = 0,
            PerpendicularSubMain = 1,
            ParallelDeepSubMain = 2
        }

        private class FireRoomTakeoffItem
        {
            public DetectedArchSpace Room;
            public Point3d HeaderFeedPt;
            public Point3d RemoteEndPt;
            public int SpkCount;
            public double BranchDn;
            public double SpineS;
            public double LatN;
            public int SideSign;
        }

        private class FireWingCluster
        {
            public WingClusterKind Kind;
            public double TapS;
            public int SideSign;
            public double SubMainLatN;
            public List<FireRoomTakeoffItem> Items = new List<FireRoomTakeoffItem>();
            public int TotalSpks => Items.Sum(x => x.SpkCount);
        }

        /// <summary>
        /// يجمع الغرف على المسار تلقائياً في أجنحة وخطوط فرعية (Sub-Mains) بدلاً من مد فرع منفرد من الرئيسي لكل غرفة:
        /// 1. أجنحة الطرقات الثانوية (L/T-Corridors) -> فرع Sub-Main (3") يمشي بطول الطرقة الثانوية ويغذي غرفها بالتتابع.
        /// 2. الغرف المتراصة بعمق خلف بعضها على نفس المحور -> فرع Sub-Main عمودي واحد يدخل ويغذي الغرفة الأمامية ثم الخلفية.
        /// 3. الصف الخلفي العميق (3 غرف فأكثر) -> فرع Sub-Main موازٍ واحد بدلاً من فروع طويلة متوازية!
        /// 4. الغرف المباشرة على الطرقة الرئيسية -> وصلة قصيرة مباشرة من خط الطرقة الرئيسي (3").
        /// </summary>
        private static List<FireWingCluster> BuildHierarchicalFireClusters(
            List<FireRoomTakeoffItem> wingItems,
            Point3d spineAnchor,
            Vector3d uSpine,
            Vector3d nSpine,
            List<DetectedArchSpace> corridors,
            int wingDirSign)
        {
            var clusters = new List<FireWingCluster>();
            var used = new HashSet<FireRoomTakeoffItem>();

            // 1. أجنحة الطرقات الثانوية المتعامدة أو الفرعية (إن وُجدت أكثر من طرقة في المخطط)
            if (corridors != null && corridors.Count >= 2)
            {
                var primaryCorr = corridors.OrderBy(c => Math.Abs((c.Centroid - spineAnchor).DotProduct(nSpine))).First();
                foreach (var secCorr in corridors)
                {
                    if (secCorr == primaryCorr) continue;
                    double secLat = (secCorr.Centroid - spineAnchor).DotProduct(nSpine);
                    if (Math.Abs(secLat) < 1800.0) continue;

                    var secMembers = wingItems.Where(it =>
                        !used.Contains(it) &&
                        (it.HeaderFeedPt.DistanceTo(secCorr.Centroid) < Math.Max(secCorr.MaxX - secCorr.MinX, secCorr.MaxY - secCorr.MinY) * 0.75 ||
                         SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(it.Room.Centroid.X, it.Room.Centroid.Y), secCorr.Polygon) <= 4500.0))
                        .ToList();

                    if (secMembers.Count >= 2)
                    {
                        bool secIsPerp = Math.Abs(secCorr.MaxX - secCorr.MinX) < Math.Abs(secCorr.MaxY - secCorr.MinY)
                            ? Math.Abs(uSpine.X) > 0.5
                            : Math.Abs(uSpine.Y) > 0.5;

                        int side = secLat >= 0.0 ? 1 : -1;
                        if (secIsPerp)
                        {
                            double tapS = (secCorr.Centroid - spineAnchor).DotProduct(uSpine);
                            secMembers = secMembers.OrderBy(x => Math.Abs(x.LatN)).ToList();
                            clusters.Add(new FireWingCluster
                            {
                                Kind = WingClusterKind.PerpendicularSubMain,
                                TapS = tapS,
                                SideSign = side,
                                SubMainLatN = secLat,
                                Items = secMembers
                            });
                        }
                        else
                        {
                            secMembers = wingDirSign > 0
                                ? secMembers.OrderBy(x => x.SpineS).ToList()
                                : secMembers.OrderByDescending(x => x.SpineS).ToList();
                            clusters.Add(new FireWingCluster
                            {
                                Kind = WingClusterKind.ParallelDeepSubMain,
                                TapS = secMembers[0].SpineS,
                                SideSign = side,
                                SubMainLatN = secLat,
                                Items = secMembers
                            });
                        }
                        foreach (var m in secMembers) used.Add(m);
                    }
                }
            }

            // 2. الغرف المتراصة بعمق على نفس المحور العمودي (صف أمامي + صف خلفي في نفس الشريحة ±4.2م)
            foreach (int side in new[] { 1, -1 })
            {
                var sideItems = wingItems
                    .Where(it => !used.Contains(it) && it.SideSign == side)
                    .OrderBy(it => it.SpineS)
                    .ToList();

                int i = 0;
                while (i < sideItems.Count)
                {
                    var grp = new List<FireRoomTakeoffItem> { sideItems[i] };
                    int j = i + 1;
                    while (j < sideItems.Count && (sideItems[j].SpineS - grp[0].SpineS) <= 4200.0)
                    {
                        grp.Add(sideItems[j]);
                        j++;
                    }

                    double minLat = grp.Min(x => Math.Abs(x.LatN));
                    double maxLat = grp.Max(x => Math.Abs(x.LatN));
                    if (grp.Count >= 2 && (maxLat - minLat) >= 2200.0)
                    {
                        grp = grp.OrderBy(x => Math.Abs(x.LatN)).ToList();
                        double avgS = grp.Average(x => x.SpineS);
                        clusters.Add(new FireWingCluster
                        {
                            Kind = WingClusterKind.PerpendicularSubMain,
                            TapS = avgS,
                            SideSign = side,
                            SubMainLatN = grp[grp.Count - 1].LatN,
                            Items = grp
                        });
                        foreach (var m in grp) used.Add(m);
                        i = j;
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            // 3. الصف الخلفي العميق الموازي للطرقة (3 غرف عميقة فأكثر على نفس الجهة ببعد >= 5.8م)
            foreach (int side in new[] { 1, -1 })
            {
                var deep = wingItems
                    .Where(it => !used.Contains(it) && it.SideSign == side && Math.Abs(it.LatN) >= 5800.0)
                    .ToList();

                if (deep.Count >= 3)
                {
                    deep = wingDirSign > 0
                        ? deep.OrderBy(x => x.SpineS).ToList()
                        : deep.OrderByDescending(x => x.SpineS).ToList();

                    double spanS = Math.Abs(deep[deep.Count - 1].SpineS - deep[0].SpineS);
                    if (spanS >= 6000.0)
                    {
                        double avgLat = deep.Average(x => x.LatN);
                        clusters.Add(new FireWingCluster
                        {
                            Kind = WingClusterKind.ParallelDeepSubMain,
                            TapS = deep[0].SpineS,
                            SideSign = side,
                            SubMainLatN = avgLat,
                            Items = deep
                        });
                        foreach (var m in deep) used.Add(m);
                    }
                }
            }

            // 4. الغرف المباشرة المطلة على الطرقة الرئيسية
            foreach (var it in wingItems)
            {
                if (used.Contains(it)) continue;
                clusters.Add(new FireWingCluster
                {
                    Kind = WingClusterKind.DirectSingleRoom,
                    TapS = it.SpineS,
                    SideSign = it.SideSign,
                    SubMainLatN = it.LatN,
                    Items = new List<FireRoomTakeoffItem> { it }
                });
            }

            return wingDirSign > 0
                ? clusters.OrderBy(c => c.TapS).ToList()
                : clusters.OrderByDescending(c => c.TapS).ToList();
        }

        /// <summary>
        /// المحرك الهرمي الثلاثي للفاير:
        /// Main Corridor Cross-Main (3" / 2.5" / Auto) -> Sub-Main Wings (3") -> Sequential Room Connections (1" - 2")!
        /// </summary>
        private static void DrawHierarchicalFireWing(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d wingStartPt, Point3d spineAnchor, Vector3d uSpine, Vector3d nSpine, int wingDirSign,
            List<(DetectedArchSpace Room, Point3d HeaderFeedPt, Point3d RemoteEndPt, int SpkCount, double BranchDn, double SpineS, int SideSign)> rawWing,
            List<DetectedArchSpace> corridors,
            string hazardName, FireSubMainDiameterMode subMainMode, double feedMainDn,
            string pipeLayer, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard,
            ref Point3d farthestRemoteSpk, ref double farthestRemoteDist)
        {
            Vector3d runDir = uSpine * wingDirSign;
            double startS = (wingStartPt - spineAnchor).DotProduct(uSpine);

            var items = rawWing.Select(r => new FireRoomTakeoffItem
            {
                Room = r.Room,
                HeaderFeedPt = r.HeaderFeedPt,
                RemoteEndPt = r.RemoteEndPt,
                SpkCount = r.SpkCount,
                BranchDn = r.BranchDn,
                SpineS = r.SpineS,
                LatN = (r.HeaderFeedPt - spineAnchor).DotProduct(nSpine),
                SideSign = r.SideSign
            }).ToList();

            var clusters = BuildHierarchicalFireClusters(items, spineAnchor, uSpine, nSpine, corridors, wingDirSign);
            if (clusters.Count == 0) return;

            // تباعد تلقائي بين أي مشتركين متقابلين على الرئيسي (>= 460مم) لمنع تراكب الـ Tees
            double lastS = startS;
            foreach (var cl in clusters)
            {
                if (wingDirSign > 0)
                {
                    if (cl.TapS < lastS + 460.0) cl.TapS = lastS + 460.0;
                }
                else
                {
                    if (cl.TapS > lastS - 460.0) cl.TapS = lastS - 460.0;
                }
                lastS = cl.TapS;
            }

            Point3d curMainPt = wingStartPt;
            int remSpks = clusters.Sum(c => c.TotalSpks);
            double prevMainDn = ResolveFireSubMainDn(remSpks, hazardName, subMainMode, feedMainDn);

            for (int i = 0; i < clusters.Count; i++)
            {
                var cl = clusters[i];
                bool isLast = (i == clusters.Count - 1);
                double curMainDn = ResolveFireSubMainDn(remSpks, hazardName, subMainMode, feedMainDn);
                double curMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curMainDn);

                // قطر التفريعة الخارجة من الخط الرئيسي:
                // إذا كان جناح Sub-Main (عدة غرف على المسار) يأخذ قطر الـ Sub-Main (3" / 2.5" / NFPA)،
                // وإذا كانت غرفة واحدة مباشرة يأخذ وصلة الغرفة حسب NFPA 13 (1" - 2")!
                double takeoffDn = cl.Kind == WingClusterKind.DirectSingleRoom
                    ? Math.Min(curMainDn, cl.Items[0].BranchDn)
                    : ResolveFireSubMainDn(cl.TotalSpks, hazardName, subMainMode, curMainDn);
                double takeoffOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, takeoffDn);

                Point3d tapPt = spineAnchor + uSpine * cl.TapS;

                // مخفض Concentric Reducer نظيف فقط إذا تغيّر القطر فعلياً
                if (Math.Abs(prevMainDn - curMainDn) >= 5.0 && curMainPt.DistanceTo(tapPt) > 480.0)
                {
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevMainDn);
                    double redLen = Math.Max(150.0, Math.Abs(prevOd - curMainOd) * 2.2);
                    Point3d pRedEnd = curMainPt + runDir * redLen;
                    var redEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeReducer(redEnts, curMainPt, pRedEnd, runDir, prevOd, curMainOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in redEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    curMainPt = pRedEnd;
                }

                Vector3d branchDir = nSpine * cl.SideSign;
                double absLat = Math.Abs(cl.Kind == WingClusterKind.DirectSingleRoom ? cl.Items[0].LatN : cl.SubMainLatN);

                Point3d takeoffStartPt;
                if (!isLast && absLat >= 180.0)
                {
                    PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curMainOd, takeoffOd);
                    Point3d mainInEnd = tapPt - runDir * tm.BodyHalfLen;
                    if (curMainPt.DistanceTo(mainInEnd) > 35.0 && (mainInEnd - curMainPt).DotProduct(runDir) > 0.0)
                        AppendPipeWithGuardedTag(tr, db, space, curMainPt, mainInEnd, curMainDn, elvMm, doubleLine, labelGuard);

                    var teeEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeTee90(teeEnts, tapPt, runDir, branchDir, curMainOd, takeoffOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                    curMainPt = tapPt + runDir * tm.BodyHalfLen;
                    takeoffStartPt = tapPt + branchDir * tm.BranchOutletDist;
                }
                else if (absLat >= 180.0)
                {
                    double rc = Math.Max(curMainOd * 1.5, 75.0);
                    double trim = Math.Min(rc, Math.Min(curMainPt.DistanceTo(tapPt) * 0.45, absLat * 0.45));
                    Point3d t1 = tapPt - runDir * trim;
                    Point3d t2 = tapPt + branchDir * trim;

                    if (curMainPt.DistanceTo(t1) > 35.0 && (t1 - curMainPt).DotProduct(runDir) > 0.0)
                        AppendPipeWithGuardedTag(tr, db, space, curMainPt, t1, curMainDn, elvMm, doubleLine, labelGuard);

                    var elbEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbow(elbEnts, runDir, branchDir, t1, t2, curMainOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, false, 1);
                    foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                    if (Math.Abs(curMainDn - takeoffDn) >= 5.0 && absLat > 420.0)
                    {
                        double redLen = Math.Max(140.0, Math.Abs(curMainOd - takeoffOd) * 2.2);
                        Point3d rEnd = t2 + branchDir * redLen;
                        var rEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducer(rEnts, t2, rEnd, branchDir, curMainOd, takeoffOd, pipeLayer, doubleLine, false, 1);
                        foreach (var e in rEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                        takeoffStartPt = rEnd;
                    }
                    else
                    {
                        takeoffStartPt = t2;
                    }
                    curMainPt = tapPt;
                }
                else
                {
                    if (curMainPt.DistanceTo(tapPt) > 35.0)
                        AppendPipeWithGuardedTag(tr, db, space, curMainPt, tapPt, curMainDn, elvMm, doubleLine, labelGuard);
                    curMainPt = tapPt;
                    takeoffStartPt = tapPt;
                }

                // تنفيذ الجناح الفرعي (Sub-Main 3") أو وصلة الغرفة المباشرة
                if (cl.Kind == WingClusterKind.DirectSingleRoom)
                {
                    var rmItem = cl.Items[0];
                    if (takeoffStartPt.DistanceTo(rmItem.HeaderFeedPt) > 45.0)
                    {
                        var brPts = BuildClean2LegOrtho(takeoffStartPt, rmItem.HeaderFeedPt, branchDir, uSpine);
                        DrawTrimmedPipePolyline(tr, db, space, brPts, takeoffDn, pipeLayer, elvMm, doubleLine, addTag: true, labelGuard: labelGuard);
                    }
                }
                else if (cl.Kind == WingClusterKind.PerpendicularSubMain)
                {
                    // فرع Sub-Main (3" / 2.5") يمشي عمودياً على المسار ويغذّي كل غرفة بالتتابع عبر Tee 90° قصير!
                    DrawLinearFireSubMainAlongAxis(
                        tr, db, space, takeoffStartPt, tapPt, branchDir, uSpine,
                        cl.Items, takeoffDn, hazardName, subMainMode, pipeLayer, elvMm, doubleLine, labelGuard);
                }
                else
                {
                    // فرع Sub-Main موازٍ يغذي الصف الخلفي العميق من الغرف بالتتابع عبر خط واحد بدلاً من فروع متوازية!
                    Point3d subElbowPt = tapPt + nSpine * cl.SubMainLatN;
                    if (takeoffStartPt.DistanceTo(subElbowPt) > 60.0)
                    {
                        AppendPipeWithGuardedTag(tr, db, space, takeoffStartPt, subElbowPt, takeoffDn, elvMm, doubleLine, labelGuard);
                    }
                    DrawLinearFireSubMainAlongAxis(
                        tr, db, space, subElbowPt, subElbowPt, runDir, nSpine,
                        cl.Items, takeoffDn, hazardName, subMainMode, pipeLayer, elvMm, doubleLine, labelGuard);
                }

                foreach (var it in cl.Items)
                {
                    double dRem = it.RemoteEndPt.DistanceTo(wingStartPt);
                    if (dRem > farthestRemoteDist)
                    {
                        farthestRemoteDist = dRem;
                        farthestRemoteSpk = it.RemoteEndPt;
                    }
                }

                prevMainDn = curMainDn;
                remSpks = Math.Max(1, remSpks - cl.TotalSpks);
            }
        }

        /// <summary>
        /// يرسم خط Sub-Main واحد (مثلاً Ø3" DN80) على طول محور الجناح الفرعي ويأخذ منه وصلات محلية (1" - 2") لكل غرفة على المسار!
        /// </summary>
        private static void DrawLinearFireSubMainAlongAxis(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d startPt, Point3d axisOrigin, Vector3d subRunDir, Vector3d subNormalDir,
            List<FireRoomTakeoffItem> members, double subMainStartDn, string hazardName, FireSubMainDiameterMode subMainMode,
            string pipeLayer, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard)
        {
            if (members == null || members.Count == 0) return;

            var ordered = members
                .OrderBy(m => (m.HeaderFeedPt - axisOrigin).DotProduct(subRunDir))
                .ToList();

            Point3d curPt = startPt;
            double lastCoord = (startPt - axisOrigin).DotProduct(subRunDir);
            int remSpks = ordered.Sum(x => x.SpkCount);
            double prevSubDn = subMainStartDn;

            for (int k = 0; k < ordered.Count; k++)
            {
                var rm = ordered[k];
                bool isLast = (k == ordered.Count - 1);
                double curSubDn = ResolveFireSubMainDn(remSpks, hazardName, subMainMode, subMainStartDn);
                double curSubOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curSubDn);
                double localBrDn = Math.Min(curSubDn, rm.BranchDn);
                double localBrOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, localBrDn);

                double along = (rm.HeaderFeedPt - axisOrigin).DotProduct(subRunDir);
                if (along < lastCoord + 360.0) along = lastCoord + 360.0;
                lastCoord = along;

                Point3d tapPt = axisOrigin + subRunDir * along;

                if (Math.Abs(prevSubDn - curSubDn) >= 5.0 && curPt.DistanceTo(tapPt) > 420.0)
                {
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevSubDn);
                    double redLen = Math.Max(140.0, Math.Abs(prevOd - curSubOd) * 2.2);
                    Point3d pRed = curPt + subRunDir * redLen;
                    var rEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeReducer(rEnts, curPt, pRed, subRunDir, prevOd, curSubOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in rEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    curPt = pRed;
                }

                double latOff = (rm.HeaderFeedPt - tapPt).DotProduct(subNormalDir);
                Vector3d sideDir = latOff >= 0.0 ? subNormalDir : -subNormalDir;
                double absOff = Math.Abs(latOff);

                Point3d localStart;
                if (!isLast && absOff >= 150.0)
                {
                    PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curSubOd, localBrOd);
                    Point3d inEnd = tapPt - subRunDir * tm.BodyHalfLen;
                    if (curPt.DistanceTo(inEnd) > 35.0 && (inEnd - curPt).DotProduct(subRunDir) > 0.0)
                        AppendPipeWithGuardedTag(tr, db, space, curPt, inEnd, curSubDn, elvMm, doubleLine, labelGuard);

                    var teeEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeTee90(teeEnts, tapPt, subRunDir, sideDir, curSubOd, localBrOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                    curPt = tapPt + subRunDir * tm.BodyHalfLen;
                    localStart = tapPt + sideDir * tm.BranchOutletDist;
                }
                else if (absOff >= 150.0)
                {
                    double rc = Math.Max(curSubOd * 1.4, 65.0);
                    double trim = Math.Min(rc, Math.Min(curPt.DistanceTo(tapPt) * 0.45, absOff * 0.45));
                    Point3d t1 = tapPt - subRunDir * trim;
                    Point3d t2 = tapPt + sideDir * trim;

                    if (curPt.DistanceTo(t1) > 35.0 && (t1 - curPt).DotProduct(subRunDir) > 0.0)
                        AppendPipeWithGuardedTag(tr, db, space, curPt, t1, curSubDn, elvMm, doubleLine, labelGuard);

                    var elbEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbow(elbEnts, subRunDir, sideDir, t1, t2, curSubOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, false, 1);
                    foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                    curPt = tapPt;
                    localStart = t2;
                }
                else
                {
                    if (curPt.DistanceTo(tapPt) > 35.0)
                        AppendPipeWithGuardedTag(tr, db, space, curPt, tapPt, curSubDn, elvMm, doubleLine, labelGuard);
                    curPt = tapPt;
                    localStart = tapPt;
                }

                if (localStart.DistanceTo(rm.HeaderFeedPt) > 40.0)
                {
                    var brPts = BuildClean2LegOrtho(localStart, rm.HeaderFeedPt, sideDir, subRunDir);
                    DrawTrimmedPipePolyline(tr, db, space, brPts, localBrDn, pipeLayer, elvMm, doubleLine, addTag: true, labelGuard: labelGuard);
                }

                prevSubDn = curSubDn;
                remSpks = Math.Max(1, remSpks - rm.SpkCount);
            }
        }

        private static void DrawPreZcvFhcCorridorNetwork(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d fhcSpineAnchor, Vector3d uSpine, Vector3d nSpine,
            List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)> fhcs,
            ObjectId fhcBlkId, string pipeLayer, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard)
        {
            double dn = 65.0;
            double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dn);

            // ترتيب الصناديق على جناحين (أمامي +uSpine وخلفي -uSpine)
            var fwd = fhcs.Where(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine) >= 0.0)
                          .OrderBy(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine)).ToList();
            var bwd = fhcs.Where(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine) < 0.0)
                          .OrderByDescending(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine)).ToList();

            void RunFhcWing(List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)> wing, int dirSign)
            {
                Vector3d runDir = uSpine * dirSign;
                Point3d curPt = fhcSpineAnchor;

                for (int i = 0; i < wing.Count; i++)
                {
                    var f = wing[i];
                    bool isLast = (i == wing.Count - 1);
                    double s = (f.Pos - fhcSpineAnchor).DotProduct(uSpine);
                    Point3d tapPt = fhcSpineAnchor + uSpine * s;
                    Vector3d lat = f.Pos - tapPt;
                    double latDist = lat.Length;
                    Vector3d bDir = latDist > 20.0 ? lat.GetNormal() : nSpine;

                    if (!isLast && latDist > 180.0)
                    {
                        PipeTeeMetrics m = PipeGeometryBuilder.ComputeTeeMetrics(od, od);
                        Point3d endMain = tapPt - runDir * m.BodyHalfLen;
                        if (curPt.DistanceTo(endMain) > 35.0 && (endMain - curPt).DotProduct(runDir) > 0.0)
                            AppendPipeWithGuardedTag(tr, db, space, curPt, endMain, dn, elvMm, doubleLine, labelGuard);

                        var tEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90(tEnts, tapPt, runDir, bDir, od, od, pipeLayer, doubleLine, false, 1);
                        foreach (var e in tEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d bStart = tapPt + bDir * m.BranchOutletDist;
                        if (bStart.DistanceTo(f.Pos) > 30.0)
                            PipeGeometryBuilder.AppendStraightPipeSegment(tr, db, space, bStart, f.Pos, PipeMaterial.SteelFire, "FF", dn, elvMm, doubleLine, addTag: false);

                        curPt = tapPt + runDir * m.BodyHalfLen;
                    }
                    else
                    {
                        var pts = BuildClean2LegOrtho(curPt, f.Pos, runDir, bDir);
                        DrawTrimmedPipePolyline(tr, db, space, pts, dn, pipeLayer, elvMm, doubleLine, addTag: true, labelGuard: labelGuard);
                        curPt = tapPt;
                    }
                }
            }

            if (fwd.Count > 0) RunFhcWing(fwd, +1);
            if (bwd.Count > 0) RunFhcWing(bwd, -1);

            int fNo = 1;
            foreach (var f in fhcs)
            {
                var fRef = new BlockReference(f.Pos, fhcBlkId) { Layer = PipeAccessoriesBuilder.FireEqLayer };
                space.AppendEntity(fRef); tr.AddNewlyCreatedDBObject(fRef, true);
                PipeAccessoryXDataHelper.Attach(tr, db, fRef, "FIRE_EQUIP", "FHC", $"FHC-{fNo:00} (100 GPM)", 65.0, 100.0);
                PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, f.Pos + new Vector3d(0, 270.0, 0),
                    $"FHC-{fNo:00} (%%C2.5\" PRE-ZCV)\\P{f.LocationDesc}", 84.0, 1, labelGuard);
                fNo++;
            }
        }

        /// <summary>
        /// يرسم خطوط الرشاشات داخل الغرفة بانتظام هندسي تام:
        /// - صف واحد: خط مستقيم واحد متدرج القطر بدون أي هيدر إضافي
        /// - صفان فأكثر: هيدر جانبي واحد على جهة الطرقة مع مشتركات Tee 90° مقصوصة بدقة وكوعين عند الطرفين!
        /// </summary>
        private static Point3d DrawCleanRoomSprinklerBranches(
            Transaction tr, Database db, BlockTableRecord space,
            List<List<Point3d>> rows, Point3d corridorAnchor, string hazardName, string pipeLayer, double elvMm, bool doubleLine,
            out Point3d farthestSpkOut)
        {
            double avgX = rows.SelectMany(r => r).Average(p => p.X);
            bool feedLeft = corridorAnchor.X <= avgX;
            double headerX = feedLeft
                ? rows.SelectMany(r => r).Min(p => p.X) - 320.0
                : rows.SelectMany(r => r).Max(p => p.X) + 320.0;

            var sortedRows = rows.OrderBy(r => r[0].Y).ToList();
            farthestSpkOut = sortedRows[0][0];
            double bestRemDist = -1.0;

            // إذا كان بالغرفة رشاش واحد فقط أو صف واحد فقط، نوصله مباشرة بدون أي هيدر زائد!
            if (sortedRows.Count == 1)
            {
                var ordered = feedLeft ? sortedRows[0].OrderBy(p => p.X).ToList() : sortedRows[0].OrderByDescending(p => p.X).ToList();
                int rem = ordered.Count;
                for (int k = 0; k < ordered.Count - 1; k++)
                {
                    double dn = SprinklerPolygonCalculator.GetNfpaPipeDn(rem, hazardName);
                    AppendModonFireSegment(
                        tr, db, space, ordered[k], ordered[k + 1], dn, elvMm, doubleLine, addInchLabel: true);
                    rem = Math.Max(1, rem - 1);
                }
                farthestSpkOut = ordered[ordered.Count - 1];
                return ordered[0];
            }

            // عدة صفوف داخل غرفة كبيرة: هيدر جانبي واحد مقصوص بدقة عند كل Tee 90°
            int totalSpks = sortedRows.Sum(r => r.Count);
            double hdrDn = SprinklerPolygonCalculator.GetNfpaPipeDn(totalSpks, hazardName);
            double hdrOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, hdrDn);
            Vector3d branchDir = feedLeft ? Vector3d.XAxis : -Vector3d.XAxis;
            var rowTiePts = new List<Point3d>();

            for (int i = 0; i < sortedRows.Count; i++)
            {
                var ordered = feedLeft ? sortedRows[i].OrderBy(p => p.X).ToList() : sortedRows[i].OrderByDescending(p => p.X).ToList();
                Point3d tie = new Point3d(headerX, ordered[0].Y, 0.0);
                rowTiePts.Add(tie);

                double rowStartDn = SprinklerPolygonCalculator.GetNfpaPipeDn(ordered.Count, hazardName);
                double rowStartOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, rowStartDn);
                Point3d rowStartPt = tie;

                if (i > 0 && i < sortedRows.Count - 1)
                {
                    var teeEnts = new List<Entity>();
                    PipeTeeMetrics m = PipeGeometryBuilder.BuildPipeTee90(
                        teeEnts, tie, Vector3d.YAxis, branchDir, hdrOd, rowStartOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    rowStartPt = tie + branchDir * m.BranchOutletDist;
                }
                else
                {
                    // كوع 90° عند الصف الأول والأخير
                    Vector3d inHdrDir = i == 0 ? -Vector3d.YAxis : Vector3d.YAxis;
                    double rc = Math.Max(rowStartOd * 1.5, 55.0);
                    double trim = Math.Min(rc, 120.0);
                    Point3d t1 = tie - inHdrDir * trim;
                    Point3d t2 = tie + branchDir * trim;
                    var elbEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbow(
                        elbEnts, inHdrDir, branchDir, t1, t2, rowStartOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, false, 1);
                    foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    rowStartPt = t2;
                }

                int rem = ordered.Count;
                Point3d prev = rowStartPt;
                foreach (var sp in ordered)
                {
                    double dn = SprinklerPolygonCalculator.GetNfpaPipeDn(rem, hazardName);
                    if (prev.DistanceTo(sp) > 25.0)
                    {
                        AppendModonFireSegment(
                            tr, db, space, prev, sp, dn, elvMm, doubleLine, addInchLabel: true);
                    }
                    double dFromAnchor = sp.DistanceTo(corridorAnchor);
                    if (dFromAnchor > bestRemDist) { bestRemDist = dFromAnchor; farthestSpkOut = sp; }
                    prev = sp;
                    rem = Math.Max(1, rem - 1);
                }
            }

            // رسم قطع الهيدر الرأسي المقصوصة بين كل مشترك Tee والآخر
            for (int i = 0; i < rowTiePts.Count - 1; i++)
            {
                double r1Od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, SprinklerPolygonCalculator.GetNfpaPipeDn(sortedRows[i].Count, hazardName));
                double r2Od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, SprinklerPolygonCalculator.GetNfpaPipeDn(sortedRows[i + 1].Count, hazardName));
                double trimBot = i == 0 ? Math.Min(Math.Max(r1Od * 1.5, 55.0), 120.0) : PipeGeometryBuilder.ComputeTeeMetrics(hdrOd, r1Od).BodyHalfLen;
                double trimTop = (i + 1 == rowTiePts.Count - 1) ? Math.Min(Math.Max(r2Od * 1.5, 55.0), 120.0) : PipeGeometryBuilder.ComputeTeeMetrics(hdrOd, r2Od).BodyHalfLen;

                Point3d pA = rowTiePts[i] + Vector3d.YAxis * trimBot;
                Point3d pB = rowTiePts[i + 1] - Vector3d.YAxis * trimTop;
                if (pB.Y > pA.Y + 25.0)
                {
                    AppendModonFireSegment(
                        tr, db, space, pA, pB, hdrDn, elvMm, doubleLine, addInchLabel: true);
                }
            }

            return rowTiePts.OrderBy(p => p.DistanceTo(corridorAnchor)).First();
        }

        private static List<Point3d> BuildClean2LegOrtho(Point3d a, Point3d b, Vector3d firstAxis, Vector3d secondAxis)
        {
            Vector3d diff = b - a;
            double d1 = diff.DotProduct(firstAxis);
            double d2 = diff.DotProduct(secondAxis);
            var pts = new List<Point3d> { a };
            if (Math.Abs(d1) > 45.0 && Math.Abs(d2) > 45.0)
                pts.Add(a + firstAxis * d1);
            pts.Add(b);
            return pts;
        }

        public static string FormatDnAsModonInch(double dnMm)
        {
            if (dnMm <= 26.0) return "%%C1\"";
            if (dnMm <= 34.0) return "%%C1.25\"";
            if (dnMm <= 42.0) return "%%C1.5\"";
            if (dnMm <= 54.0) return "%%C2\"";
            if (dnMm <= 68.0) return "%%C2.5\"";
            if (dnMm <= 85.0) return "%%C3\"";
            if (dnMm <= 105.0) return "%%C4\"";
            if (dnMm <= 130.0) return "%%C5\"";
            return "%%C6\"";
        }

        private static void AppendModonFireSegment(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d p1, Point3d p2, double dn, double elvMm, bool doubleLine,
            bool addInchLabel, LabelCollisionGuard labelGuard = null)
        {
            double len = p1.DistanceTo(p2);
            if (len < 30.0) return;

            if (!doubleLine)
            {
                // أسلوب مخطط MODON / الدفاع المدني المعتمد (Single-Line Bold Red ColorIndex=10: Cross Main 40mm, Branch 22mm)
                string pipeLyr = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");
                double lineW = dn >= 65.0 ? 40.0 : 22.0;
                var pl = new DbPolyline(2);
                pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), 0.0, lineW, lineW);
                pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0.0, lineW, lineW);
                pl.Layer = pipeLyr;
                pl.ColorIndex = 10;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);
                PipeXDataHelper.EnsureRegApp(tr, db);
                string plHandle = pl.Handle.ToString();
                PipeXDataHelper.AttachToEntity(
                    pl, PipeMaterial.SteelFire, "FF", dn,
                    PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dn),
                    elvMm, 0.0, false, (p2 - p1).GetNormal(), plHandle, "0", "0");

                if (addInchLabel && len >= 550.0)
                {
                    Point3d mid = p1 + (p2 - p1) * 0.5;
                    Vector3d dir = (p2 - p1).GetNormal();
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                    double ang = Math.Atan2(dir.Y, dir.X);
                    if (ang > Math.PI * 0.5 || ang <= -Math.PI * 0.5)
                    {
                        ang += Math.PI;
                        perp = -perp;
                    }
                    Point3d txtPos = mid + perp * (lineW * 0.5 + 95.0);
                    bool canPlace = labelGuard == null || labelGuard.TryReserve(txtPos, 480.0, 210.0, out txtPos);
                    if (canPlace)
                    {
                        var mt = new MText
                        {
                            Layer = PipeCatalog.PipeTagLayer,
                            Location = txtPos,
                            Rotation = ang,
                            TextHeight = 145.0,
                            Attachment = AttachmentPoint.BottomCenter,
                            ColorIndex = 10,
                            Contents = FormatDnAsModonInch(dn)
                        };
                        space.AppendEntity(mt);
                        tr.AddNewlyCreatedDBObject(mt, true);
                    }
                }
                return;
            }

            bool drawTag = false;
            if (addInchLabel && len >= 1800.0 && labelGuard != null)
            {
                double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dn);
                Point3d mid = p1 + (p2 - p1) * 0.5;
                Vector3d dir = (p2 - p1).GetNormal();
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                bool isHorz = Math.Abs(dir.X) >= Math.Abs(dir.Y);
                double bw = isHorz ? 1450.0 : 420.0;
                double bh = isHorz ? 380.0 : 1450.0;
                if (labelGuard.TryReserve(mid + perp * (od * 0.5 + 220.0), bw, bh, out _))
                    drawTag = true;
            }

            PipeGeometryBuilder.AppendStraightPipeSegment(
                tr, db, space, p1, p2, PipeMaterial.SteelFire, "FF", dn, elvMm, true, addTag: drawTag);
        }

        private static void AppendPipeWithGuardedTag(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d p1, Point3d p2, double dn, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard)
        {
            AppendModonFireSegment(tr, db, space, p1, p2, dn, elvMm, doubleLine, addInchLabel: true, labelGuard: labelGuard);
        }

        private static void DrawTrimmedPipePolyline(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double segDn, string pipeLayer, double elvMm, bool doubleLine,
            bool addTag, LabelCollisionGuard labelGuard)
        {
            if (pts == null || pts.Count < 2) return;
            double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, segDn);
            double rc = Math.Max(od * 1.5, 65.0);

            int segCount = pts.Count - 1;
            var starts = new Point3d[segCount];
            var ends = new Point3d[segCount];
            for (int i = 0; i < segCount; i++) { starts[i] = pts[i]; ends[i] = pts[i + 1]; }

            for (int i = 0; i < segCount - 1; i++)
            {
                Point3d corner = pts[i + 1];
                double l1 = starts[i].DistanceTo(corner);
                double l2 = corner.DistanceTo(ends[i + 1]);
                if (l1 < 40.0 || l2 < 40.0) continue;

                Vector3d dir1 = (corner - starts[i]).GetNormal();
                Vector3d dir2 = (ends[i + 1] - corner).GetNormal();
                if (Math.Abs(dir1.X * dir2.Y - dir1.Y * dir2.X) < 0.2) continue;

                double trim = Math.Min(rc, Math.Min(l1 * 0.42, l2 * 0.42));
                if (trim < 25.0) continue;

                Point3d t1 = corner - dir1 * trim;
                Point3d t2 = corner + dir2 * trim;
                ends[i] = t1;
                starts[i + 1] = t2;

                var elbowEnts = new List<Entity>();
                PipeGeometryBuilder.BuildPipeElbow(
                    elbowEnts, dir1, dir2, t1, t2, od, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, false, 1);
                foreach (var e in elbowEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
            }

            bool tagged = false;
            for (int i = 0; i < segCount; i++)
            {
                if (starts[i].DistanceTo(ends[i]) < 30.0) continue;
                if (addTag && !tagged && starts[i].DistanceTo(ends[i]) >= 1800.0)
                {
                    AppendPipeWithGuardedTag(tr, db, space, starts[i], ends[i], segDn, elvMm, doubleLine, labelGuard);
                    tagged = true;
                }
                else
                {
                    AppendModonFireSegment(
                        tr, db, space, starts[i], ends[i], segDn, elvMm, doubleLine, addInchLabel: !doubleLine && (starts[i].DistanceTo(ends[i]) >= 850.0), labelGuard: labelGuard);
                }
            }
        }

        private static bool IsInsideAnyCorridor(Point3d pt, List<DetectedArchSpace> corridors)
        {
            Point2d p2 = new Point2d(pt.X, pt.Y);
            foreach (var c in corridors)
            {
                if (pt.X >= c.MinX && pt.X <= c.MaxX && pt.Y >= c.MinY && pt.Y <= c.MaxY &&
                    SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, c.Polygon))
                    return true;
            }
            return false;
        }

        private static Point3d SnapStrictlyToCorridorWall(
            Point3d targetPt, List<DetectedArchSpace> corridors, List<DetectedArchDoor> doors, double insetMm)
        {
            if (corridors == null || corridors.Count == 0)
                return targetPt;

            // تفضيل الطرقات ذات العرض الصافي >= 1100مم (استبعاد أي تجويف ضيق أو غرفة صغيرة)
            var wideCorrs = corridors.Where(c =>
            {
                double perimM = 0.0;
                for (int i = 0; i < c.Polygon.Count; i++)
                    perimM += c.Polygon[i].GetDistanceTo(c.Polygon[(i + 1) % c.Polygon.Count]) / 1000.0;
                double avgW = perimM > 1.0 ? (2.0 * c.AreaM2 / perimM) : 0.0;
                return avgW >= 1.1;
            }).ToList();

            var pool = wideCorrs.Count > 0 ? wideCorrs : corridors;
            var corr = pool.OrderBy(c => c.Centroid.DistanceTo(targetPt)).First();
            Point3d edgePt = WorstCaseTravelSolver.NearestPointOnPolygon(targetPt, corr.Polygon);

            Vector3d inward = corr.Centroid - edgePt;
            Point3d candidate = inward.Length > 40.0
                ? edgePt + inward.GetNormal() * Math.Min(insetMm, inward.Length * 0.35)
                : corr.Centroid;

            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(candidate.X, candidate.Y), corr.Polygon))
                candidate = corr.Centroid;

            if (doors != null)
            {
                foreach (var d in doors)
                {
                    if (candidate.DistanceTo(d.Position) < 680.0)
                    {
                        Vector3d doorAxis = new Vector3d(Math.Cos(d.Rotation), Math.Sin(d.Rotation), 0.0);
                        Point3d s1 = candidate + doorAxis * 800.0;
                        Point3d s2 = candidate - doorAxis * 800.0;
                        if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(s1.X, s1.Y), corr.Polygon))
                            candidate = s1;
                        else if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(s2.X, s2.Y), corr.Polygon))
                            candidate = s2;
                    }
                }
            }

            return candidate;
        }

        private static Point3d FindNearestCorridorSpinePoint(Point3d doorOrRoomPt, ArchPlanScanResult scan, Point3d fallbackAnchor)
        {
            var corrs = scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby).ToList();
            if (corrs.Count == 0)
                return new Point3d((doorOrRoomPt.X + fallbackAnchor.X) * 0.5, doorOrRoomPt.Y, 0.0);

            var corr = corrs.OrderBy(c => c.Centroid.DistanceTo(doorOrRoomPt)).First();
            Point3d edgePt = WorstCaseTravelSolver.NearestPointOnPolygon(doorOrRoomPt, corr.Polygon);
            double corrW = corr.MaxX - corr.MinX;
            double corrH = corr.MaxY - corr.MinY;

            if (corrW >= corrH)
            {
                double midY = (corr.MinY + corr.MaxY) * 0.5;
                double clampedX = Math.Max(corr.MinX + 350.0, Math.Min(corr.MaxX - 350.0, edgePt.X));
                Point2d cand = new Point2d(clampedX, midY);
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, corr.Polygon))
                    return new Point3d(clampedX, midY, 0.0);
            }
            else
            {
                double midX = (corr.MinX + corr.MaxX) * 0.5;
                double clampedY = Math.Max(corr.MinY + 350.0, Math.Min(corr.MaxY - 350.0, edgePt.Y));
                Point2d cand = new Point2d(midX, clampedY);
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, corr.Polygon))
                    return new Point3d(midX, clampedY, 0.0);
            }

            Vector3d inward = corr.Centroid - edgePt;
            return inward.Length > 50.0 ? edgePt + inward.GetNormal() * Math.Min(650.0, inward.Length * 0.5) : corr.Centroid;
        }

        private static double ComputePolylineLenMm(List<Point3d> pts)
        {
            double tot = 0.0;
            if (pts == null) return tot;
            for (int i = 0; i < pts.Count - 1; i++)
                tot += pts[i].DistanceTo(pts[i + 1]);
            return tot;
        }

        private static int NearestRiserIndex(Point3d pt, List<Point3d> risers)
        {
            int best = 0;
            double bestD = double.MaxValue;
            for (int i = 0; i < risers.Count; i++)
            {
                double d = pt.DistanceTo(risers[i]);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // =====================================================================
        // COMMAND 2: AUTO_HVAC_FROM_ARCH (Corridor Trunk + Room Branches + Return Ducts + Toilet Exhaust + Zero Tag Overlap)
        // =====================================================================
        [CommandMethod("AUTO_HVAC_FROM_ARCH")]
        public void RunAutoHvacFromArchDxf()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            AutoDuctHydraulicEngine.EnsureAllAutoDuctLayers(db);

            ArchPlanScanResult scan = ArchPlanDxfLoader.PromptAndScanPlan(db, ed, "Auto HVAC from Arch DXF", out string srcLabel);
            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto HVAC DXF] No enclosed rooms found. Check DXF/drawing units (mm).");
                return;
            }

            var dlg = new AutoHvacFromArchDialog(scan, srcLabel);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            Point3d unitStartPt;
            if (dlg.PickUnitLocationManually)
            {
                PromptPointResult ppr = ed.GetPoint("\nPick Fan / AHU Start Location (مكان المعدة أو المنور): ");
                if (ppr.Status != PromptStatus.OK) return;
                unitStartPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            }
            else if (scan.Shafts.Count > 0)
            {
                unitStartPt = scan.Shafts[0].Centroid;
            }
            else
            {
                unitStartPt = new Point3d(scan.PlanMinX + 600.0, (scan.PlanMinY + scan.PlanMaxY) * 0.5, 0.0);
            }

            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 240.0);
            var labelGuard = new LabelCollisionGuard(scan);
            ExecuteAutoHvacFromArch(db, ed, scan, unitStartPt, router, labelGuard, dlg);
        }

        private void ExecuteAutoHvacFromArch(
            Database db,
            Editor ed,
            ArchPlanScanResult scan,
            Point3d unitPt,
            ObstacleAwareOrthogonalRouter router,
            LabelCollisionGuard labelGuard,
            AutoHvacFromArchDialog dlg)
        {
            bool isCooling = dlg.SelectedSystem == ArchHvacSystemChoice.CoolingSupplyReturn;
            bool isSmoke = dlg.SelectedSystem == ArchHvacSystemChoice.SmokeExtract || dlg.SelectedSystem == ArchHvacSystemChoice.BasementParking;
            bool isPress = dlg.SelectedSystem == ArchHvacSystemChoice.Pressurization;

            // فصل الحمامات وغرف الخدمات الملوثة (ToiletRestroom) عن هواء التكييف والراجع (SBC 501 / ASHRAE 62.1)
            var toiletSpaces = isCooling
                ? scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.ToiletRestroom && s.AreaM2 >= 2.0).ToList()
                : new List<DetectedArchSpace>();

            List<DetectedArchSpace> targets;
            if (isPress)
            {
                targets = scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.ExitStair || s.Kind == ArchSpaceKind.ElevatorLobby).ToList();
                if (targets.Count == 0) targets = scan.Stairs.Count > 0 ? scan.Stairs : scan.AllSpaces.Take(2).ToList();
            }
            else if (isCooling)
            {
                targets = scan.LiveRooms.Where(s =>
                    s.Kind != ArchSpaceKind.ExitStair &&
                    s.Kind != ArchSpaceKind.ElevatorShaft &&
                    s.Kind != ArchSpaceKind.ServiceShaft &&
                    s.Kind != ArchSpaceKind.ElectricalRoom &&
                    s.Kind != ArchSpaceKind.FirePumpRoom &&
                    s.Kind != ArchSpaceKind.ToiletRestroom &&
                    s.AreaM2 >= 4.0).ToList();
            }
            else
            {
                targets = scan.LiveRooms.Where(s => s.AreaM2 >= 4.0).ToList();
                if (targets.Count == 0) targets = scan.AllSpaces;
            }

            var roomLoads = new List<(DetectedArchSpace Space, double Cfm, List<Point3d> Terminals)>();
            double totalCfm = 0.0;

            foreach (var sp in targets)
            {
                double cfm;
                if (isPress)
                {
                    if (sp.Kind == ArchSpaceKind.ExitStair)
                    {
                        int stories = Math.Max(1, dlg.BuildingStories);
                        double qOpenM3s = 2.0 * 1.0;
                        double qClosedM3s = Math.Max(0, stories - 1) * (0.025 * 0.827 * Math.Sqrt(50.0));
                        cfm = (qOpenM3s + qClosedM3s) * 2118.88 * 1.15;
                    }
                    else
                    {
                        cfm = Math.Max(800.0, (sp.AreaM2 * dlg.CeilingHeightM * dlg.Ach / 3600.0) * 2118.88);
                    }
                }
                else if (isCooling)
                {
                    double factor = dlg.CfmPerM2;
                    if (sp.Kind == ArchSpaceKind.Corridor) factor = Math.Max(5.0, dlg.CfmPerM2 * 0.5);
                    else if (sp.Kind == ArchSpaceKind.Mercantile) factor = dlg.CfmPerM2 * 1.35;
                    else if (sp.Kind == ArchSpaceKind.AssemblyHall || sp.Kind == ArchSpaceKind.Mosque) factor = dlg.CfmPerM2 * 1.65;
                    cfm = Math.Max(200.0, sp.AreaM2 * factor);
                }
                else
                {
                    cfm = Math.Max(250.0, (sp.AreaM2 * dlg.CeilingHeightM * dlg.Ach / 3600.0) * 2118.88);
                }

                double spacing = isCooling ? 4.2 : 6.0;
                var grid = SprinklerPolygonCalculator.ComputeGridAutoOffset(sp.Polygon, spacing, spacing);
                var termPts = new List<Point3d>();
                foreach (var p2 in grid.Points)
                {
                    Point2d safe = router.NudgePointAwayFromColumns(p2, sp.Polygon, 420.0);
                    termPts.Add(new Point3d(safe.X, safe.Y, 0.0));
                }
                if (termPts.Count == 0) termPts.Add(sp.Centroid);

                roomLoads.Add((sp, cfm, termPts));
                totalCfm += cfm;
            }

            if (roomLoads.Count == 0)
            {
                ed.WriteMessage("\n[Auto HVAC DXF] No suitable rooms detected for the chosen system.");
                return;
            }

            // =========================================================================
            // الهيكلة الشجرية الهرمية للصاج (Main Trunk -> Sub-Main Wings -> Room Branches w/ VCD):
            // 1) تحديد محور الطرقة الرئيسي + تقسيم الغرف إلى جناحين رتيبين (+uSpine / -uSpine) بدون أي تعرّج!
            // 2) تجميع الغرف العميقة / الطرقات الثانوية في خطوط Sub-Main فرعية واحدة بدلاً من مد فرع منفرد لكل غرفة!
            // 3) ربط ديفيوزرات كل غرفة على خط فرعي متسلسل واحد داخل الغرفة + شبكة راجع متكاملة متصلة بـ AHU-01!
            // =========================================================================
            var corridorSpaces = scan.AllSpaces
                .Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby)
                .ToList();
            ComputeCorridorSpineFrame(unitPt, corridorSpaces, targets, out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine);

            var allHvacItems = new List<HvacRoomTakeoffItem>(roomLoads.Count);
            foreach (var rl in roomLoads)
            {
                Point3d doorRef = rl.Space.ConnectedDoors.Count > 0 ? rl.Space.ConnectedDoors[0].Position : rl.Space.Centroid;
                double sDoor = (doorRef - spineAnchor).DotProduct(uSpine);
                Point3d spineNear = spineAnchor + uSpine * sDoor;
                Point3d roomHeader = rl.Terminals.OrderBy(t => t.DistanceTo(spineNear)).First();
                double feedS = (roomHeader - spineAnchor).DotProduct(uSpine);
                double latN = (roomHeader - spineAnchor).DotProduct(nSpine);

                allHvacItems.Add(new HvacRoomTakeoffItem
                {
                    Space = rl.Space,
                    Cfm = rl.Cfm,
                    Terminals = rl.Terminals,
                    RoomHeaderPt = roomHeader,
                    SpineS = feedS,
                    LatN = latN,
                    SideSign = latN >= 0.0 ? 1 : -1
                });
            }

            double totalLengthM = 0.0;
            double totalStraightLossPa = 0.0;
            int totalSupplyTerms = allHvacItems.Sum(x => x.Terminals.Count);
            int totalReturnTerms = 0;
            int totalToiletExhaustTerms = 0;
            double totalToiletExhaustCfm = 0.0;
            int totalFsdPlaced = 0;
            int totalPrdPlaced = 0;
            int totalElbows = 0;
            int totalSubMainWings = 0;

            AutoDuctHydraulicEngine.SizeRectangularDuct(
                totalCfm, dlg.MaxVelMs, 1600.0, dlg.MaxDuctHeightMm, 4.0,
                out double mainW0, out double mainH0, out double mainV0, out _);

            string eqTypeCode = isSmoke ? "SEF" : (isPress ? "PF" : (isCooling ? "AHU" : "FAHU"));
            string eqTag = $"{eqTypeCode}-01";

            var fireRatedPolys = new List<List<Point2d>>();
            if (dlg.AutoInsertFireSmokeDampers)
            {
                foreach (var pr in scan.ProtectedRooms) fireRatedPolys.Add(pr.Polygon);
                foreach (var corr in scan.Corridors) fireRatedPolys.Add(corr.Polygon);
            }
            var placedDamperPts = new List<Point3d>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureCustomDuctLayer(tr, db, "M-DUCT-RET", 3);   // أخضر: صاج الراجع
                EnsureCustomDuctLayer(tr, db, "M-DUCT-EXH", 1);   // أحمر: صاج السحب/الحمامات

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId scdId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "HVAC_CD_SCD_600x300",
                    () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(CeilingDiffuserType.SCD, 600.0, 300.0, isPreview: false));
                ObjectId rcdId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "HVAC_CD_RCD_600x300",
                    () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(CeilingDiffuserType.RCD, 600.0, 300.0, isPreview: false));
                ObjectId ecdId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "HVAC_CD_ECD_600x300",
                    () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(CeilingDiffuserType.ECD, 600.0, 300.0, isPreview: false));

                ObjectId termBlk = isSmoke ? ecdId : scdId;
                string termCode = isSmoke ? "ECD" : "SCD";
                string termLayer = isSmoke ? TerminalsAndEquipBuilder.SmokeEquipLayer : TerminalsAndEquipBuilder.GrilleLayer;
                string supplyWallLyr = isSmoke ? "M-DUCT-EXH" : DuctGeometryBuilder.WallLayer;
                short supplyCol = isSmoke ? (short)1 : (short)4;

                // 1. توصيل الماكينة (AHU/FAHU/SEF) إلى نقطة محور الطرقة الرئيسي (spineAnchor)
                if (unitPt.DistanceTo(spineAnchor) >= 220.0)
                {
                    var stubPts = BuildClean2LegOrtho(unitPt, spineAnchor, nSpine, uSpine);
                    DrawStyledDuctRun(
                        tr, db, space, stubPts, mainW0, mainH0, totalCfm, mainV0, dlg.BopMm,
                        supplyWallLyr, supplyCol, eqTag, dlg.AutoInsertFireSmokeDampers, fireRatedPolys, placedDamperPts,
                        labelGuard, ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, addTag: true);
                }

                // 2. تقسيم الغرف إلى جناح أمامي (+uSpine) وجناح خلفي (-uSpine) ورسم Main Trunk -> Sub-Main Wings -> Room Branches!
                var fwdHvac = allHvacItems.Where(x => x.SpineS >= 0.0).OrderBy(x => x.SpineS).ToList();
                var bwdHvac = allHvacItems.Where(x => x.SpineS < 0.0).OrderByDescending(x => x.SpineS).ToList();

                var returnItems = new List<HvacRoomTakeoffItem>();

                void ProcessSupplyWing(List<HvacRoomTakeoffItem> wingItems, int dirSign)
                {
                    if (wingItems.Count == 0) return;

                    DrawHierarchicalHvacWing(
                        tr, db, space,
                        spineAnchor, spineAnchor, uSpine, nSpine, dirSign,
                        wingItems, corridorSpaces, dlg, eqTag,
                        supplyWallLyr, supplyCol, dlg.BopMm,
                        isReturnSystem: false,
                        termBlk, termCode, termLayer,
                        fireRatedPolys, placedDamperPts, labelGuard,
                        ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, ref totalSubMainWings);

                    // تجهيز ديفيوزرات الراجع RCD في وضع التكييف + PRD في وضع ضغط السلالم
                    foreach (var it in wingItems)
                    {
                        if (isCooling && it.Space.Kind != ArchSpaceKind.Corridor)
                        {
                            Point2d ret2 = new Point2d(
                                it.Space.Centroid.X + Math.Min(900.0, (it.Space.MaxX - it.Space.MinX) * 0.22),
                                it.Space.Centroid.Y);
                            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ret2, it.Space.Polygon))
                                ret2 = new Point2d(it.Space.Centroid.X, it.Space.Centroid.Y);
                            ret2 = router.NudgePointAwayFromColumns(ret2, it.Space.Polygon, 420.0);
                            Point3d rPt = new Point3d(ret2.X, ret2.Y, 0.0);
                            if (it.Terminals.Any(tp => tp.DistanceTo(rPt) < 750.0))
                                rPt = new Point3d(rPt.X, rPt.Y + 850.0, 0.0);

                            double retCfm = it.Cfm * 0.90;
                            var rRef = new BlockReference(rPt, rcdId) { Layer = TerminalsAndEquipBuilder.GrilleLayer };
                            space.AppendEntity(rRef); tr.AddNewlyCreatedDBObject(rRef, true);
                            TerminalEquipXDataHelper.AttachTerminalData(tr, db, rRef, "CEILING_DIFFUSER", "RCD", 600.0, 300.0, retCfm, dlg.BopMm - 150.0);
                            PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, rPt + new Vector3d(0, -390.0, 0),
                                $"RCD 600x600\\P{retCfm:0} CFM (RET)", 76.0, 3, labelGuard);

                            returnItems.Add(new HvacRoomTakeoffItem
                            {
                                Space = it.Space,
                                Cfm = retCfm,
                                Terminals = new List<Point3d> { rPt },
                                RoomHeaderPt = rPt,
                                SpineS = (rPt - spineAnchor).DotProduct(uSpine),
                                LatN = (rPt - spineAnchor).DotProduct(nSpine),
                                SideSign = (rPt - spineAnchor).DotProduct(nSpine) >= 0.0 ? 1 : -1
                            });
                            totalReturnTerms++;
                        }

                        if (isPress && it.Space.Kind == ArchSpaceKind.ExitStair)
                        {
                            Point3d prdPt = new Point3d(it.Space.MaxX - 280.0, it.Space.MaxY - 280.0, 0.0);
                            InsertDamperBlockOnDuct(tr, db, space, prdPt, Vector3d.XAxis, DamperType.VCD, 400.0, 300.0, dlg.BopMm);
                            PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, prdPt + new Vector3d(0, 260.0, 0),
                                "PRD (BAROMETRIC RELIEF\\P50 Pa MAX — NFPA 92)", 80.0, 2, labelGuard);
                            totalPrdPlaced++;
                        }
                    }
                }

                ProcessSupplyWing(fwdHvac, +1);
                ProcessSupplyWing(bwdHvac, -1);

                // 3. شبكة صاج الراجع المتكاملة المتوازية (Return Main Trunk -> Sub-Main -> RCDs) متصلة بالكامل بـ AHU-01!
                if (isCooling && returnItems.Count > 0)
                {
                    double retOffsetMm = Math.Max(650.0, mainW0 * 0.75 + 220.0);
                    Point3d retUnitPt = unitPt - nSpine * retOffsetMm;
                    Point3d retSpineAnchor = spineAnchor - nSpine * retOffsetMm;
                    double totalRetCfm = returnItems.Sum(x => x.Cfm);
                    AutoDuctHydraulicEngine.SizeRectangularDuct(
                        Math.Max(200.0, totalRetCfm), Math.Min(6.0, dlg.MaxVelMs), 1400.0, dlg.MaxDuctHeightMm, 4.0,
                        out double retMainW, out double retMainH, out double retMainV, out _);

                    if (retUnitPt.DistanceTo(retSpineAnchor) >= 220.0)
                    {
                        var rStub = BuildClean2LegOrtho(retUnitPt, retSpineAnchor, nSpine, uSpine);
                        double dummyL = 0, dummyP = 0; int dummyE = 0, dummyF = 0;
                        DrawStyledDuctRun(
                            tr, db, space, rStub, retMainW, retMainH, totalRetCfm, retMainV, dlg.BopMm - 150.0,
                            "M-DUCT-RET", 3, "RET", false, fireRatedPolys, placedDamperPts,
                            labelGuard, ref dummyL, ref dummyP, ref dummyE, ref dummyF, addTag: true);
                    }

                    var fwdRet = returnItems.Where(x => x.SpineS >= 0.0).OrderBy(x => x.SpineS).ToList();
                    var bwdRet = returnItems.Where(x => x.SpineS < 0.0).OrderByDescending(x => x.SpineS).ToList();
                    double rL = 0, rP = 0; int rE = 0, rF = 0, rS = 0;

                    if (fwdRet.Count > 0)
                    {
                        DrawHierarchicalHvacWing(
                            tr, db, space, retSpineAnchor, retSpineAnchor, uSpine, nSpine, +1,
                            fwdRet, corridorSpaces, dlg, "RET", "M-DUCT-RET", 3, dlg.BopMm - 150.0,
                            isReturnSystem: true, rcdId, "RCD", TerminalsAndEquipBuilder.GrilleLayer,
                            fireRatedPolys, placedDamperPts, labelGuard,
                            ref rL, ref rP, ref rE, ref rF, ref rS);
                    }
                    if (bwdRet.Count > 0)
                    {
                        DrawHierarchicalHvacWing(
                            tr, db, space, retSpineAnchor, retSpineAnchor, uSpine, nSpine, -1,
                            bwdRet, corridorSpaces, dlg, "RET", "M-DUCT-RET", 3, dlg.BopMm - 150.0,
                            isReturnSystem: true, rcdId, "RCD", TerminalsAndEquipBuilder.GrilleLayer,
                            fireRatedPolys, placedDamperPts, labelGuard,
                            ref rL, ref rP, ref rE, ref rF, ref rS);
                    }
                }

                // 4. نظام سحب هواء الحمامات المستقل عبر خط Sub-Main واحد متسلسل (EF-01 + ECD) بدلاً من فروع متوازية!
                if (isCooling && toiletSpaces.Count > 0)
                {
                    Point3d efUnitPt = scan.Shafts.Count > 0
                        ? scan.Shafts[0].Centroid + new Vector3d(0, -450.0, 0)
                        : unitPt + new Vector3d(0, -1800.0, 0);

                    var toiletRuns = new List<(Point3d Pt, double Cfm)>();
                    foreach (var tSp in toiletSpaces)
                    {
                        double exCfm = Math.Max(180.0, (tSp.AreaM2 * dlg.CeilingHeightM * 10.0 / 3600.0) * 2118.88);
                        totalToiletExhaustCfm += exCfm;

                        var tGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(tSp.Polygon, 3.5, 3.5);
                        var exPts = tGrid.Points.Count > 0
                            ? tGrid.Points.Select(p => new Point3d(p.X, p.Y, 0.0)).ToList()
                            : new List<Point3d> { tSp.Centroid };

                        double cfmPerEx = exCfm / exPts.Count;
                        foreach (var ep in exPts)
                        {
                            var eRef = new BlockReference(ep, ecdId) { Layer = TerminalsAndEquipBuilder.SmokeEquipLayer };
                            space.AppendEntity(eRef); tr.AddNewlyCreatedDBObject(eRef, true);
                            TerminalEquipXDataHelper.AttachTerminalData(tr, db, eRef, "CEILING_DIFFUSER", "ECD", 600.0, 300.0, cfmPerEx, dlg.BopMm - 200.0);
                            PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, ep + new Vector3d(0, -380.0, 0),
                                $"ECD 600x600\\P{cfmPerEx:0} CFM (EXH)", 75.0, 1, labelGuard);
                            totalToiletExhaustTerms++;
                            toiletRuns.Add((ep, cfmPerEx));
                        }
                    }

                    // ربط جميع مخارج الحمامات على خط Sub-Main سحب واحد متسلسل حتى المروحة EF-01
                    var orderedEx = toiletRuns.OrderBy(x => x.Pt.DistanceTo(efUnitPt)).ToList();
                    double remExCfm = totalToiletExhaustCfm;
                    Point3d curExPt = efUnitPt;
                    foreach (var tx in orderedEx)
                    {
                        AutoDuctHydraulicEngine.SizeRectangularDuct(
                            Math.Max(150.0, remExCfm), 5.5, 500.0, 250.0, 3.0, out double exW, out double exH, out double exV, out _);
                        var segPts = BuildClean2LegOrtho(curExPt, tx.Pt, uSpine, nSpine);
                        DrawStyledBranchWithVcd(tr, db, space, segPts, exW, exH, remExCfm, exV, dlg.BopMm - 200.0, "M-DUCT-EXH", 1);
                        curExPt = tx.Pt;
                        remExCfm = Math.Max(150.0, remExCfm - tx.Cfm);
                    }

                    ObjectId efDefId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "HVAC_EQ_TOILET_EF01",
                        () => TerminalsAndEquipBuilder.BuildSmokeFanLocal(SmokeFanType.SEF, 1100.0, 900.0, isPreview: false));
                    var efRef = new BlockReference(efUnitPt, efDefId) { Layer = TerminalsAndEquipBuilder.SmokeEquipLayer };
                    space.AppendEntity(efRef); tr.AddNewlyCreatedDBObject(efRef, true);
                    TerminalEquipXDataHelper.AttachEquipmentData(tr, db, efRef, "SEF", "EF-01", 1100.0, 900.0, totalToiletExhaustCfm);
                    PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, efUnitPt + new Vector3d(0, 620.0, 0),
                        $"EF-01 (TOILET EXHAUST)\\P{totalToiletExhaustCfm:0} CFM (10 ACH)", 105.0, 1, labelGuard);
                }

                double dynPress = 0.5 * 1.2 * mainV0 * mainV0;
                double totalEspPa = (totalStraightLossPa + totalElbows * 0.25 * dynPress + 130.0) * 1.15;
                double totalEspInWg = totalEspPa / 249.0889;

                ObjectId eqDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, $"HVAC_EQ_ARCH_{eqTag}",
                    () => isSmoke
                        ? TerminalsAndEquipBuilder.BuildSmokeFanLocal(SmokeFanType.SEF, 1600.0, 1200.0, isPreview: false)
                        : TerminalsAndEquipBuilder.BuildAirUnitLocal(isCooling ? AirUnitType.AHU : AirUnitType.FAHU, 2200.0, 1400.0, isPreview: false));

                var eqRef = new BlockReference(unitPt, eqDefId)
                {
                    Layer = isSmoke ? TerminalsAndEquipBuilder.SmokeEquipLayer : TerminalsAndEquipBuilder.HvacEquipLayer
                };
                space.AppendEntity(eqRef); tr.AddNewlyCreatedDBObject(eqRef, true);
                TerminalEquipXDataHelper.AttachEquipmentData(tr, db, eqRef, eqTypeCode, eqTag, 2000.0, 1300.0, totalCfm);

                PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, unitPt + new Vector3d(0, 950.0, 0),
                    $"{eqTag} ({dlg.SelectedSystem})\\P{totalCfm:0} CFM @ {totalEspPa:0} Pa ({totalEspInWg:0.00} in.wg) ESP", 125.0, 2, labelGuard);

                if (dlg.InsertSchedule)
                {
                    string routeModeTxt = dlg.SubMainRoutingMode == HvacSubMainMode.HierarchicalUniformSubMain
                        ? $"Hierarchical Uniform Sub-Main ({totalSubMainWings} Wing Sub-Main(s))"
                        : (dlg.SubMainRoutingMode == HvacSubMainMode.HierarchicalSubMainAuto
                            ? $"Hierarchical Main -> Sub-Main Wings ({totalSubMainWings} Wing Sub-Main(s)) -> Room Branches"
                            : "Direct Single Corridor Trunk");
                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("HVAC System & Unit", $"{dlg.SelectedSystem}  |  Unit: {eqTag} ({(isPress ? $"{dlg.BuildingStories} Stories NFPA 92" : "SBC 501")})", 4),
                        ("Ductwork Hierarchy", routeModeTxt, 3),
                        ("Obstacles & Fire Dampers", $"{scan.Columns.Count} Column(s) & {scan.Stairs.Count} Stair(s) Avoided | FSD Placed: {totalFsdPlaced}", 7),
                        ("Main Supply / Extract Flow", $"{totalCfm:0} CFM  ({totalCfm * 0.471947:0} L/s)  across {allHvacItems.Count} Space(s)", 3),
                        ("Main Trunk Duct & Velocity", $"{mainW0:0} × {mainH0:0} mm  (BOP +{dlg.BopMm:0} mm, V = {mainV0:0.0} m/s)", 4),
                        ("Air Terminals Breakdown", $"{totalSupplyTerms} {(isSmoke ? "ECD" : "SCD")} + {totalReturnTerms} RCD" + (totalToiletExhaustTerms > 0 ? $" + {totalToiletExhaustTerms} Toilet ECD (EF-01: {totalToiletExhaustCfm:0} CFM)" : "") + (totalPrdPlaced > 0 ? $" + {totalPrdPlaced} PRD" : ""), 7),
                        ("Calculated Fan ESP (w/ 15% SF)", $"{totalEspPa:0} Pa  ({totalEspInWg:0.00} in.wg)  |  Trunk Run = {totalLengthM:0.0} m", 2)
                    };
                    DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + 700.0, scan.PlanMaxY, 0.0),
                        $"AUTO HVAC DESIGN FROM ARCH DXF — {eqTag}", rows, DuctGeometryBuilder.TagLayer);
                }

                tr.Commit();
            }

            ed.WriteMessage($"\n[Auto HVAC DXF] Complete! {eqTag}: {totalCfm:0} CFM | Sub-Main Wings={totalSubMainWings}, Supply={totalSupplyTerms}, Return={totalReturnTerms}, ToiletExh={totalToiletExhaustTerms} ({totalToiletExhaustCfm:0} CFM), FSD={totalFsdPlaced}.");
        }

        private class HvacRoomTakeoffItem
        {
            public DetectedArchSpace Space;
            public double Cfm;
            public List<Point3d> Terminals;
            public Point3d RoomHeaderPt;
            public double SpineS;
            public double LatN;
            public int SideSign;
        }

        private class HvacWingCluster
        {
            public WingClusterKind Kind;
            public double TapS;
            public int SideSign;
            public double SubMainLatN;
            public List<HvacRoomTakeoffItem> Items = new List<HvacRoomTakeoffItem>();
            public double TotalCfm => Items.Sum(x => x.Cfm);
        }

        private static List<HvacWingCluster> BuildHierarchicalHvacClusters(
            List<HvacRoomTakeoffItem> wingItems,
            Point3d spineAnchor, Vector3d uSpine, Vector3d nSpine,
            List<DetectedArchSpace> corridors, int wingDirSign, HvacSubMainMode mode)
        {
            var clusters = new List<HvacWingCluster>();
            if (mode == HvacSubMainMode.DirectSingleSpine)
            {
                foreach (var it in wingItems)
                {
                    clusters.Add(new HvacWingCluster
                    {
                        Kind = WingClusterKind.DirectSingleRoom,
                        TapS = it.SpineS,
                        SideSign = it.SideSign,
                        SubMainLatN = it.LatN,
                        Items = new List<HvacRoomTakeoffItem> { it }
                    });
                }
                return wingDirSign > 0 ? clusters.OrderBy(c => c.TapS).ToList() : clusters.OrderByDescending(c => c.TapS).ToList();
            }

            var used = new HashSet<HvacRoomTakeoffItem>();

            // 1. أجنحة الطرقات الثانوية (L / T Corridors)
            if (corridors != null && corridors.Count >= 2)
            {
                var primaryCorr = corridors.OrderBy(c => Math.Abs((c.Centroid - spineAnchor).DotProduct(nSpine))).First();
                foreach (var secCorr in corridors)
                {
                    if (secCorr == primaryCorr) continue;
                    double secLat = (secCorr.Centroid - spineAnchor).DotProduct(nSpine);
                    if (Math.Abs(secLat) < 1800.0) continue;

                    var secMembers = wingItems.Where(it =>
                        !used.Contains(it) &&
                        (it.RoomHeaderPt.DistanceTo(secCorr.Centroid) < Math.Max(secCorr.MaxX - secCorr.MinX, secCorr.MaxY - secCorr.MinY) * 0.75 ||
                         SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(it.Space.Centroid.X, it.Space.Centroid.Y), secCorr.Polygon) <= 4500.0))
                        .ToList();

                    if (secMembers.Count >= 2)
                    {
                        bool secIsPerp = Math.Abs(secCorr.MaxX - secCorr.MinX) < Math.Abs(secCorr.MaxY - secCorr.MinY)
                            ? Math.Abs(uSpine.X) > 0.5
                            : Math.Abs(uSpine.Y) > 0.5;
                        int side = secLat >= 0.0 ? 1 : -1;

                        if (secIsPerp)
                        {
                            double tapS = (secCorr.Centroid - spineAnchor).DotProduct(uSpine);
                            clusters.Add(new HvacWingCluster
                            {
                                Kind = WingClusterKind.PerpendicularSubMain,
                                TapS = tapS, SideSign = side, SubMainLatN = secLat,
                                Items = secMembers.OrderBy(x => Math.Abs(x.LatN)).ToList()
                            });
                        }
                        else
                        {
                            var ord = wingDirSign > 0
                                ? secMembers.OrderBy(x => x.SpineS).ToList()
                                : secMembers.OrderByDescending(x => x.SpineS).ToList();
                            clusters.Add(new HvacWingCluster
                            {
                                Kind = WingClusterKind.ParallelDeepSubMain,
                                TapS = ord[0].SpineS, SideSign = side, SubMainLatN = secLat,
                                Items = ord
                            });
                        }
                        foreach (var m in secMembers) used.Add(m);
                    }
                }
            }

            // 2. الغرف المتراصة بعمق خلف بعضها على نفس الشريحة (±4.2م) -> خط Sub-Main عمودي واحد
            foreach (int side in new[] { 1, -1 })
            {
                var sideItems = wingItems.Where(it => !used.Contains(it) && it.SideSign == side).OrderBy(it => it.SpineS).ToList();
                int i = 0;
                while (i < sideItems.Count)
                {
                    var grp = new List<HvacRoomTakeoffItem> { sideItems[i] };
                    int j = i + 1;
                    while (j < sideItems.Count && (sideItems[j].SpineS - grp[0].SpineS) <= 4200.0)
                    {
                        grp.Add(sideItems[j]);
                        j++;
                    }
                    double minLat = grp.Min(x => Math.Abs(x.LatN));
                    double maxLat = grp.Max(x => Math.Abs(x.LatN));
                    if (grp.Count >= 2 && (maxLat - minLat) >= 2200.0)
                    {
                        grp = grp.OrderBy(x => Math.Abs(x.LatN)).ToList();
                        clusters.Add(new HvacWingCluster
                        {
                            Kind = WingClusterKind.PerpendicularSubMain,
                            TapS = grp.Average(x => x.SpineS),
                            SideSign = side,
                            SubMainLatN = grp[grp.Count - 1].LatN,
                            Items = grp
                        });
                        foreach (var m in grp) used.Add(m);
                        i = j;
                    }
                    else i++;
                }
            }

            // 3. الصف الخلفي العميق الموازي للطرقة (3 غرف عميقة فأكثر >= 5.8م) -> خط Sub-Main موازٍ واحد
            foreach (int side in new[] { 1, -1 })
            {
                var deep = wingItems.Where(it => !used.Contains(it) && it.SideSign == side && Math.Abs(it.LatN) >= 5800.0).ToList();
                if (deep.Count >= 3)
                {
                    deep = wingDirSign > 0 ? deep.OrderBy(x => x.SpineS).ToList() : deep.OrderByDescending(x => x.SpineS).ToList();
                    if (Math.Abs(deep[deep.Count - 1].SpineS - deep[0].SpineS) >= 6000.0)
                    {
                        clusters.Add(new HvacWingCluster
                        {
                            Kind = WingClusterKind.ParallelDeepSubMain,
                            TapS = deep[0].SpineS, SideSign = side, SubMainLatN = deep.Average(x => x.LatN),
                            Items = deep
                        });
                        foreach (var m in deep) used.Add(m);
                    }
                }
            }

            // 4. الغرف المباشرة المطلة على الطرقة الرئيسية
            foreach (var it in wingItems)
            {
                if (used.Contains(it)) continue;
                clusters.Add(new HvacWingCluster
                {
                    Kind = WingClusterKind.DirectSingleRoom,
                    TapS = it.SpineS, SideSign = it.SideSign, SubMainLatN = it.LatN,
                    Items = new List<HvacRoomTakeoffItem> { it }
                });
            }

            return wingDirSign > 0 ? clusters.OrderBy(c => c.TapS).ToList() : clusters.OrderByDescending(c => c.TapS).ToList();
        }

        private static void DrawHierarchicalHvacWing(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d wingStartPt, Point3d spineAnchor, Vector3d uSpine, Vector3d nSpine, int wingDirSign,
            List<HvacRoomTakeoffItem> wingItems, List<DetectedArchSpace> corridors,
            AutoHvacFromArchDialog dlg, string tagPrefix, string wallLayer, short colorIdx, double bopMm,
            bool isReturnSystem, ObjectId termBlk, string termCode, string termLayer,
            List<List<Point2d>> fireRatedPolys, List<Point3d> placedDamperPts, LabelCollisionGuard labelGuard,
            ref double totalLengthM, ref double totalStraightLossPa, ref int totalElbows, ref int totalFsdPlaced, ref int totalSubMainWings)
        {
            Vector3d runDir = uSpine * wingDirSign;
            var clusters = BuildHierarchicalHvacClusters(wingItems, spineAnchor, uSpine, nSpine, corridors, wingDirSign, dlg.SubMainRoutingMode);
            if (clusters.Count == 0) return;

            double startS = (wingStartPt - spineAnchor).DotProduct(uSpine);
            double lastS = startS;
            foreach (var cl in clusters)
            {
                if (wingDirSign > 0)
                {
                    if (cl.TapS < lastS + 520.0) cl.TapS = lastS + 520.0;
                }
                else
                {
                    if (cl.TapS > lastS - 520.0) cl.TapS = lastS - 520.0;
                }
                lastS = cl.TapS;
            }

            Point3d curMainPt = wingStartPt;
            double remCfm = clusters.Sum(c => c.TotalCfm);
            DuctSegmentData prevMainSeg = null;

            foreach (var cl in clusters)
            {
                AutoDuctHydraulicEngine.SizeRectangularDuct(
                    Math.Max(200.0, remCfm), dlg.MaxVelMs, 1600.0, dlg.MaxDuctHeightMm, 4.0,
                    out double mainW, out double mainH, out double mainV, out double mainDp);

                Point3d tapPt = spineAnchor + uSpine * cl.TapS;
                if (curMainPt.DistanceTo(tapPt) >= 180.0)
                {
                    prevMainSeg = AppendStyledDuctStep(
                        tr, db, space, curMainPt, tapPt, mainW, mainH, remCfm, mainV, mainDp, bopMm,
                        prevMainSeg, wallLayer, colorIdx, tagPrefix,
                        !isReturnSystem && dlg.AutoInsertFireSmokeDampers, fireRatedPolys, placedDamperPts,
                        labelGuard, ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, addTag: true);
                    curMainPt = tapPt;
                }

                Vector3d branchDir = nSpine * cl.SideSign;
                if (cl.Kind == WingClusterKind.DirectSingleRoom)
                {
                    var rm = cl.Items[0];
                    DrawSingleRoomHvacBranchAndTerminals(
                        tr, db, space, tapPt, branchDir, uSpine, rm, dlg, wallLayer, colorIdx, bopMm,
                        isReturnSystem, termBlk, termCode, termLayer, labelGuard);
                }
                else if (cl.Kind == WingClusterKind.PerpendicularSubMain)
                {
                    totalSubMainWings++;
                    DrawLinearHvacSubMainAlongAxis(
                        tr, db, space, tapPt, tapPt, branchDir, uSpine,
                        cl.Items, dlg, tagPrefix + "-SM", wallLayer, colorIdx, bopMm,
                        isReturnSystem, termBlk, termCode, termLayer,
                        fireRatedPolys, placedDamperPts, labelGuard,
                        ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced);
                }
                else
                {
                    totalSubMainWings++;
                    Point3d subElbowPt = tapPt + nSpine * cl.SubMainLatN;
                    AutoDuctHydraulicEngine.SizeRectangularDuct(
                        Math.Max(200.0, cl.TotalCfm), Math.Min(6.0, dlg.MaxVelMs), 1000.0, Math.Min(300.0, dlg.MaxDuctHeightMm), 4.0,
                        out double smW0, out double smH0, out double smV0, out double smDp0);

                    DuctSegmentData smPrev = null;
                    if (tapPt.DistanceTo(subElbowPt) >= 180.0)
                    {
                        smPrev = AppendStyledDuctStep(
                            tr, db, space, tapPt, subElbowPt, smW0, smH0, cl.TotalCfm, smV0, smDp0, bopMm,
                            null, wallLayer, colorIdx, tagPrefix + "-SM",
                            !isReturnSystem && dlg.AutoInsertFireSmokeDampers, fireRatedPolys, placedDamperPts,
                            labelGuard, ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, addTag: true);
                    }

                    DrawLinearHvacSubMainAlongAxis(
                        tr, db, space, subElbowPt, subElbowPt, runDir, nSpine,
                        cl.Items, dlg, tagPrefix + "-SM", wallLayer, colorIdx, bopMm,
                        isReturnSystem, termBlk, termCode, termLayer,
                        fireRatedPolys, placedDamperPts, labelGuard,
                        ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced,
                        initialPrevSeg: smPrev);
                }

                remCfm = Math.Max(200.0, remCfm - cl.TotalCfm);
            }
        }

        /// <summary>
        /// يرسم خط صاج فرعي رئيسي (Sub-Main Duct) بطول الجناح ويأخذ منه وصلات محلية (مع VCD) لكل غرفة بالتتابع!
        /// </summary>
        private static void DrawLinearHvacSubMainAlongAxis(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d startPt, Point3d axisOrigin, Vector3d subRunDir, Vector3d subNormalDir,
            List<HvacRoomTakeoffItem> members, AutoHvacFromArchDialog dlg,
            string tagPrefix, string wallLayer, short colorIdx, double bopMm,
            bool isReturnSystem, ObjectId termBlk, string termCode, string termLayer,
            List<List<Point2d>> fireRatedPolys, List<Point3d> placedDamperPts, LabelCollisionGuard labelGuard,
            ref double totalLengthM, ref double totalStraightLossPa, ref int totalElbows, ref int totalFsdPlaced,
            DuctSegmentData initialPrevSeg = null)
        {
            if (members == null || members.Count == 0) return;

            var ordered = members.OrderBy(m => (m.RoomHeaderPt - axisOrigin).DotProduct(subRunDir)).ToList();
            double totalClusterCfm = ordered.Sum(x => x.Cfm);
            AutoDuctHydraulicEngine.SizeRectangularDuct(
                Math.Max(200.0, totalClusterCfm), Math.Min(6.0, dlg.MaxVelMs), 1000.0, Math.Min(300.0, dlg.MaxDuctHeightMm), 4.0,
                out double uniformW, out double uniformH, out double uniformV, out double uniformDp);

            Point3d curPt = startPt;
            double lastCoord = (startPt - axisOrigin).DotProduct(subRunDir);
            double remCfm = totalClusterCfm;
            DuctSegmentData prevSeg = initialPrevSeg;

            foreach (var rm in ordered)
            {
                double subW, subH, subV, subDp;
                if (dlg.SubMainRoutingMode == HvacSubMainMode.HierarchicalUniformSubMain)
                {
                    subW = uniformW; subH = uniformH; subV = uniformV; subDp = uniformDp;
                }
                else
                {
                    AutoDuctHydraulicEngine.SizeRectangularDuct(
                        Math.Max(200.0, remCfm), Math.Min(6.0, dlg.MaxVelMs), 1000.0, Math.Min(300.0, dlg.MaxDuctHeightMm), 4.0,
                        out subW, out subH, out subV, out subDp);
                }

                double along = (rm.RoomHeaderPt - axisOrigin).DotProduct(subRunDir);
                if (along < lastCoord + 420.0) along = lastCoord + 420.0;
                lastCoord = along;

                Point3d tapPt = axisOrigin + subRunDir * along;
                if (curPt.DistanceTo(tapPt) >= 180.0)
                {
                    prevSeg = AppendStyledDuctStep(
                        tr, db, space, curPt, tapPt, subW, subH, remCfm, subV, subDp, bopMm,
                        prevSeg, wallLayer, colorIdx, tagPrefix,
                        !isReturnSystem && dlg.AutoInsertFireSmokeDampers, fireRatedPolys, placedDamperPts,
                        labelGuard, ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, addTag: true);
                    curPt = tapPt;
                }

                double sideOff = (rm.RoomHeaderPt - tapPt).DotProduct(subNormalDir);
                Vector3d sideDir = sideOff >= 0.0 ? subNormalDir : -subNormalDir;
                DrawSingleRoomHvacBranchAndTerminals(
                    tr, db, space, tapPt, sideDir, subRunDir, rm, dlg, wallLayer, colorIdx, bopMm,
                    isReturnSystem, termBlk, termCode, termLayer, labelGuard);

                remCfm = Math.Max(200.0, remCfm - rm.Cfm);
            }
        }

        /// <summary>
        /// يخرج فرع غرفة واحد (مع VCD) من الخط الرئيسي أو الـ Sub-Main ويصل ديفيوزرات الغرفة بالتسلسل على خط واحد نظيف!
        /// </summary>
        private static void DrawSingleRoomHvacBranchAndTerminals(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d tapPt, Vector3d branchDir, Vector3d runAxis, HvacRoomTakeoffItem rm,
            AutoHvacFromArchDialog dlg, string wallLayer, short colorIdx, double bopMm,
            bool isReturnSystem, ObjectId termBlk, string termCode, string termLayer,
            LabelCollisionGuard labelGuard)
        {
            double cfmPerTerm = rm.Cfm / Math.Max(1, rm.Terminals.Count);

            if (!isReturnSystem)
            {
                foreach (var tPt in rm.Terminals)
                {
                    var tRef = new BlockReference(tPt, termBlk) { Layer = termLayer };
                    space.AppendEntity(tRef); tr.AddNewlyCreatedDBObject(tRef, true);
                    TerminalEquipXDataHelper.AttachTerminalData(tr, db, tRef, "CEILING_DIFFUSER", termCode, 600.0, 300.0, cfmPerTerm, bopMm);
                    PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, tPt + new Vector3d(0, -390.0, 0),
                        $"{termCode} 600x600\\P{cfmPerTerm:0} CFM", 78.0, 7, labelGuard);
                }
            }

            // ترتيب ديفيوزرات الغرفة بالتتابع من الأقرب لنقطة الدخول حتى الأبعد (سلسلة واحدة بدون فروع متوازية متشابكة!)
            var chain = new List<Point3d>();
            var remainingTerms = new List<Point3d>(rm.Terminals);
            Point3d anchor = tapPt;
            while (remainingTerms.Count > 0)
            {
                int bestIdx = 0;
                double bestD = double.MaxValue;
                for (int i = 0; i < remainingTerms.Count; i++)
                {
                    double d = anchor.DistanceTo(remainingTerms[i]);
                    if (d < bestD) { bestD = d; bestIdx = i; }
                }
                chain.Add(remainingTerms[bestIdx]);
                anchor = remainingTerms[bestIdx];
                remainingTerms.RemoveAt(bestIdx);
            }

            double remRoomCfm = rm.Cfm;
            Point3d cur = tapPt;
            bool firstLeg = true;

            foreach (var tPt in chain)
            {
                AutoDuctHydraulicEngine.SizeRectangularDuct(
                    Math.Max(150.0, remRoomCfm), Math.Min(4.8, dlg.MaxVelMs), 600.0, 250.0, 3.0,
                    out double brW, out double brH, out double brV, out _);

                if (cur.DistanceTo(tPt) >= 220.0)
                {
                    var segPts = BuildClean2LegOrtho(cur, tPt, branchDir, runAxis);
                    DrawStyledBranchWithVcd(tr, db, space, segPts, brW, brH, remRoomCfm, brV, bopMm, wallLayer, colorIdx, placeVcd: firstLeg);
                    firstLeg = false;
                }
                cur = tPt;
                remRoomCfm = Math.Max(150.0, remRoomCfm - cfmPerTerm);
            }
        }

        private static void DrawStyledDuctRun(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double wMm, double hMm, double cfm, double velMs, double bopMm,
            string wallLayer, short colorIdx, string tagPrefix,
            bool autoFsd, List<List<Point2d>> fireRatedPolys, List<Point3d> placedDamperPts,
            LabelCollisionGuard labelGuard,
            ref double totalLengthM, ref double totalStraightLossPa, ref int totalElbows, ref int totalFsdPlaced,
            bool addTag)
        {
            DuctSegmentData prev = null;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                if (pts[i].DistanceTo(pts[i + 1]) < 180.0) continue;
                prev = AppendStyledDuctStep(
                    tr, db, space, pts[i], pts[i + 1], wMm, hMm, cfm, velMs, 0.85, bopMm,
                    prev, wallLayer, colorIdx, tagPrefix, autoFsd, fireRatedPolys, placedDamperPts,
                    labelGuard, ref totalLengthM, ref totalStraightLossPa, ref totalElbows, ref totalFsdPlaced, addTag);
            }
        }

        private static DuctSegmentData AppendStyledDuctStep(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d pA, Point3d pB, double wMm, double hMm, double cfm, double velMs, double dpPerM, double bopMm,
            DuctSegmentData prevSeg, string wallLayer, short colorIdx, string tagPrefix,
            bool autoFsd, List<List<Point2d>> fireRatedPolys, List<Point3d> placedDamperPts,
            LabelCollisionGuard labelGuard,
            ref double totalLengthM, ref double totalStraightLossPa, ref int totalElbows, ref int totalFsdPlaced,
            bool addTag)
        {
            double segLenMm = pA.DistanceTo(pB);
            if (segLenMm < 180.0) return prevSeg;

            RoutingStepGeometry geom = DuctGeometryBuilder.BuildStep(pA, pB, wMm, hMm, 1.0, prevSeg, isPreview: false);
            if (geom.HasElbow && prevSeg != null)
            {
                TrimPrevDuctSeg(tr, prevSeg, geom.ElbowStartT1);
                totalElbows++;
            }

            foreach (Entity e in geom.ElbowEntities)
            {
                if (!string.IsNullOrEmpty(wallLayer)) { e.Layer = wallLayer; e.ColorIndex = colorIdx; }
                space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
            }
            foreach (Entity e in geom.TransitionEntities)
            {
                if (!string.IsNullOrEmpty(wallLayer)) { e.Layer = wallLayer; e.ColorIndex = colorIdx; }
                space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
            }

            if (geom.StraightLeft != null && geom.StraightRight != null && geom.StraightCenter != null)
            {
                if (!string.IsNullOrEmpty(wallLayer))
                {
                    geom.StraightLeft.Layer = wallLayer; geom.StraightLeft.ColorIndex = colorIdx;
                    geom.StraightRight.Layer = wallLayer; geom.StraightRight.ColorIndex = colorIdx;
                }
                space.AppendEntity(geom.StraightLeft); tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);
                space.AppendEntity(geom.StraightRight); tr.AddNewlyCreatedDBObject(geom.StraightRight, true);
                space.AppendEntity(geom.StraightCenter); tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                Vector3d dir = (pB - pA).GetNormal();
                DuctXDataHelper.AttachDuctData(tr, db, geom.StraightCenter, geom.StraightLeft, geom.StraightRight, wMm, hMm, bopMm, dir);
                DuctExtraXDataHelper.AttachCfmData(tr, db, geom.StraightCenter, cfm, velMs);

                if (addTag && segLenMm >= 1400.0)
                {
                    Point3d mid = geom.StraightStartPt + (geom.StraightEndPt - geom.StraightStartPt) * 0.5;
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                    bool isHorz = Math.Abs(dir.X) >= Math.Abs(dir.Y);
                    double bw = isHorz ? 1650.0 : 420.0;
                    double bh = isHorz ? 380.0 : 1650.0;
                    if (labelGuard.TryReserveWithOffsets(mid + perp * (wMm * 0.5 + 240.0), dir, perp, bw, bh, out Point3d tagLoc))
                    {
                        MText tag = DuctGeometryBuilder.CreateDuctTag(geom.StraightStartPt, geom.StraightEndPt, wMm, hMm, bopMm);
                        tag.Location = tagLoc;
                        tag.TextHeight = 90.0;
                        tag.ColorIndex = colorIdx;
                        tag.Contents = $"{tagPrefix}: {wMm:0}x{hMm:0} | +{bopMm:0}\\P{cfm:0} CFM ({velMs:0.0}m/s)";
                        space.AppendEntity(tag); tr.AddNewlyCreatedDBObject(tag, true);
                    }
                }

                if (autoFsd && fireRatedPolys != null && fireRatedPolys.Count > 0)
                {
                    var hits = FindWallPenetrationPoints(geom.StraightStartPt, geom.StraightEndPt, fireRatedPolys);
                    foreach (Point3d hitPt in hits)
                    {
                        if (placedDamperPts.Any(p => p.DistanceTo(hitPt) < 900.0)) continue;
                        placedDamperPts.Add(hitPt);
                        InsertDamperBlockOnDuct(tr, db, space, hitPt, dir, DamperType.FSD, wMm, hMm, bopMm);
                        totalFsdPlaced++;
                    }
                }

                double lenM = segLenMm / 1000.0;
                totalLengthM += lenM;
                totalStraightLossPa += lenM * dpPerM;

                return new DuctSegmentData
                {
                    ActualStartPt = geom.StraightStartPt,
                    EndPt = geom.StraightEndPt,
                    Direction = dir,
                    Width = wMm, Height = hMm, Bop = bopMm,
                    LeftLineId = geom.StraightLeft.ObjectId,
                    RightLineId = geom.StraightRight.ObjectId,
                    CenterLineId = geom.StraightCenter.ObjectId
                };
            }

            return prevSeg;
        }

        private static void DrawStyledBranchWithVcd(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double brW, double brH, double brCfm, double brV, double bopMm,
            string wallLayer, short colorIdx, bool placeVcd = true)
        {
            if (pts == null || pts.Count < 2) return;
            DuctSegmentData prev = null;
            bool vcdPlaced = !placeVcd;

            for (int i = 0; i < pts.Count - 1; i++)
            {
                if (pts[i].DistanceTo(pts[i + 1]) < 140.0) continue;
                RoutingStepGeometry g = DuctGeometryBuilder.BuildStep(pts[i], pts[i + 1], brW, brH, 1.0, prev, isPreview: false);
                if (g.HasElbow && prev != null) TrimPrevDuctSeg(tr, prev, g.ElbowStartT1);
                foreach (Entity e in g.ElbowEntities)
                {
                    if (!string.IsNullOrEmpty(wallLayer)) { e.Layer = wallLayer; e.ColorIndex = colorIdx; }
                    space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
                }
                foreach (Entity e in g.TransitionEntities)
                {
                    if (!string.IsNullOrEmpty(wallLayer)) { e.Layer = wallLayer; e.ColorIndex = colorIdx; }
                    space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
                }

                if (g.StraightLeft != null && g.StraightRight != null && g.StraightCenter != null)
                {
                    if (!string.IsNullOrEmpty(wallLayer))
                    {
                        g.StraightLeft.Layer = wallLayer; g.StraightLeft.ColorIndex = colorIdx;
                        g.StraightRight.Layer = wallLayer; g.StraightRight.ColorIndex = colorIdx;
                    }
                    space.AppendEntity(g.StraightLeft); tr.AddNewlyCreatedDBObject(g.StraightLeft, true);
                    space.AppendEntity(g.StraightRight); tr.AddNewlyCreatedDBObject(g.StraightRight, true);
                    space.AppendEntity(g.StraightCenter); tr.AddNewlyCreatedDBObject(g.StraightCenter, true);

                    Vector3d dir = (pts[i + 1] - pts[i]).GetNormal();
                    DuctXDataHelper.AttachDuctData(tr, db, g.StraightCenter, g.StraightLeft, g.StraightRight, brW, brH, bopMm, dir);
                    DuctExtraXDataHelper.AttachCfmData(tr, db, g.StraightCenter, brCfm, brV);

                    if (!vcdPlaced && g.StraightStartPt.DistanceTo(g.StraightEndPt) > 360.0)
                    {
                        Point3d vPt = g.StraightStartPt + dir * 220.0;
                        InsertDamperBlockOnDuct(tr, db, space, vPt, dir, DamperType.VCD, brW, brH, bopMm);
                        vcdPlaced = true;
                    }

                    prev = new DuctSegmentData
                    {
                        ActualStartPt = g.StraightStartPt, EndPt = g.StraightEndPt, Direction = dir,
                        Width = brW, Height = brH, Bop = bopMm,
                        LeftLineId = g.StraightLeft.ObjectId, RightLineId = g.StraightRight.ObjectId, CenterLineId = g.StraightCenter.ObjectId
                    };
                }
            }
        }

        private static void EnsureCustomDuctLayer(Transaction tr, Database db, string layerName, short colorIdx)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        private static void DrawDoubleLineBranchWithVcd(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double brW, double brH, double brCfm, double brV, double bopMm)
        {
            if (pts == null || pts.Count < 2) return;
            DuctSegmentData prev = null;
            bool vcdPlaced = false;

            for (int i = 0; i < pts.Count - 1; i++)
            {
                if (pts[i].DistanceTo(pts[i + 1]) < 140.0) continue;
                RoutingStepGeometry g = DuctGeometryBuilder.BuildStep(pts[i], pts[i + 1], brW, brH, 1.0, prev, isPreview: false);
                if (g.HasElbow && prev != null) TrimPrevDuctSeg(tr, prev, g.ElbowStartT1);
                foreach (Entity e in g.ElbowEntities) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                foreach (Entity e in g.TransitionEntities) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                if (g.StraightLeft != null && g.StraightRight != null && g.StraightCenter != null)
                {
                    space.AppendEntity(g.StraightLeft); tr.AddNewlyCreatedDBObject(g.StraightLeft, true);
                    space.AppendEntity(g.StraightRight); tr.AddNewlyCreatedDBObject(g.StraightRight, true);
                    space.AppendEntity(g.StraightCenter); tr.AddNewlyCreatedDBObject(g.StraightCenter, true);

                    Vector3d dir = (pts[i + 1] - pts[i]).GetNormal();
                    DuctXDataHelper.AttachDuctData(tr, db, g.StraightCenter, g.StraightLeft, g.StraightRight, brW, brH, bopMm, dir);
                    DuctExtraXDataHelper.AttachCfmData(tr, db, g.StraightCenter, brCfm, brV);

                    if (!vcdPlaced && g.StraightStartPt.DistanceTo(g.StraightEndPt) > 360.0)
                    {
                        Point3d vPt = g.StraightStartPt + dir * 220.0;
                        InsertDamperBlockOnDuct(tr, db, space, vPt, dir, DamperType.VCD, brW, brH, bopMm);
                        vcdPlaced = true;
                    }

                    prev = new DuctSegmentData
                    {
                        ActualStartPt = g.StraightStartPt, EndPt = g.StraightEndPt, Direction = dir,
                        Width = brW, Height = brH, Bop = bopMm,
                        LeftLineId = g.StraightLeft.ObjectId, RightLineId = g.StraightRight.ObjectId, CenterLineId = g.StraightCenter.ObjectId
                    };
                }
            }
        }

        private static void InsertDamperBlockOnDuct(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d pt, Vector3d dir, DamperType dType, double ductW, double ductH, double bopMm)
        {
            string blkName = $"HVAC_{dType}_{ductW:0}";
            ObjectId defId = DuctTerminalsCommands.GetOrCreateBlock(
                tr, db, blkName, () => DamperGeometryBuilder.BuildLocalGeometry(dType, ductW, isPreview: false));
            var dRef = new BlockReference(pt, defId)
            {
                Rotation = Math.Atan2(dir.Y, dir.X),
                Layer = dType == DamperType.VCD ? DamperGeometryBuilder.VcdLayer : DamperGeometryBuilder.FireDamperLayer
            };
            space.AppendEntity(dRef); tr.AddNewlyCreatedDBObject(dRef, true);
            AccessoryXDataHelper.AttachDamperMetadata(tr, db, dRef, dType, ductW, ductH, bopMm);
        }

        private static List<Point3d> FindWallPenetrationPoints(Point3d a, Point3d b, List<List<Point2d>> wallPolys)
        {
            var hits = new List<Point3d>();
            foreach (var poly in wallPolys)
            {
                if (poly == null || poly.Count < 3) continue;
                int n = poly.Count;
                for (int i = 0; i < n; i++)
                {
                    Point2d c = poly[i];
                    Point2d d = poly[(i + 1) % n];
                    if (TrySegmentIntersect2D(new Point2d(a.X, a.Y), new Point2d(b.X, b.Y), c, d, out Point2d hit2))
                    {
                        Point3d h3 = new Point3d(hit2.X, hit2.Y, 0.0);
                        if (h3.DistanceTo(a) > 150.0 && h3.DistanceTo(b) > 150.0)
                            hits.Add(h3);
                    }
                }
            }
            return hits;
        }

        private static bool TrySegmentIntersect2D(Point2d p1, Point2d p2, Point2d p3, Point2d p4, out Point2d hit)
        {
            hit = Point2d.Origin;
            double d1x = p2.X - p1.X, d1y = p2.Y - p1.Y;
            double d2x = p4.X - p3.X, d2y = p4.Y - p3.Y;
            double denom = d1x * d2y - d1y * d2x;
            if (Math.Abs(denom) < 1e-6) return false;
            double rx = p3.X - p1.X, ry = p3.Y - p1.Y;
            double t = (rx * d2y - ry * d2x) / denom;
            double u = (rx * d1y - ry * d1x) / denom;
            if (t >= 0.05 && t <= 0.95 && u >= 0.0 && u <= 1.0)
            {
                hit = new Point2d(p1.X + t * d1x, p1.Y + t * d1y);
                return true;
            }
            return false;
        }

        private static void TrimPrevDuctSeg(Transaction tr, DuctSegmentData prev, Point3d newEnd)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(prev.Direction) * (prev.Width / 2.0);
            if (!prev.LeftLineId.IsNull && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is Line l) l.EndPoint = newEnd + perp;
            if (!prev.RightLineId.IsNull && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is Line r) r.EndPoint = newEnd - perp;
            if (!prev.CenterLineId.IsNull && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is Line c) c.EndPoint = newEnd;
        }

        // =====================================================================
        // COMMAND 3: AUTO_FA_FROM_ARCH
        // =====================================================================
        [CommandMethod("AUTO_FA_FROM_ARCH")]
        public void RunAutoFireAlarmFromArchDxf()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            ArchPlanScanResult scan = ArchPlanDxfLoader.PromptAndScanPlan(db, ed, "Auto Fire Alarm from Arch DXF", out string srcLabel);
            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto FA DXF] No enclosed spaces found. Check DXF/drawing units (mm).");
                return;
            }

            var dlg = new AutoFaFromArchDialog(scan, srcLabel);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 160.0);
            var labelGuard = new LabelCollisionGuard(scan);

            var loopDevices = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>();

            foreach (var sp in scan.AllSpaces)
            {
                if (sp.Kind == ArchSpaceKind.ElevatorShaft || sp.Kind == ArchSpaceKind.ServiceShaft) continue;
                FireDetectorType dType = FireDetectorType.SD;
                double sx = dlg.MaxSxM;
                double sy = dlg.MaxSyM;

                if (sp.Kind == ArchSpaceKind.MechanicalRoom || sp.Kind == ArchSpaceKind.FirePumpRoom)
                {
                    dType = FireDetectorType.HD;
                    sx = Math.Min(sx, 6.0);
                    sy = Math.Min(sy, 6.0);
                }
                else if (sp.Kind == ArchSpaceKind.Parking || sp.Kind == ArchSpaceKind.StorageRoom)
                {
                    dType = FireDetectorType.MD;
                    sx = Math.Min(sx, 7.0);
                    sy = Math.Min(sy, 7.0);
                }

                var grid = SprinklerPolygonCalculator.ComputeGridAutoOffset(sp.Polygon, sx, sy);
                foreach (var p2 in grid.Points)
                {
                    Point2d safe = router.NudgePointAwayFromColumns(p2, sp.Polygon, 350.0);
                    loopDevices.Add((safe, "DETECTOR", dType.ToString(), sx * sy));
                }
            }

            if (dlg.AutoPlaceMcpAndSrn)
            {
                foreach (var st in scan.Stairs)
                {
                    Point3d dPt = st.ConnectedDoors.Count > 0 ? st.ConnectedDoors[0].Position : new Point3d(st.Centroid.X, st.MinY - 300.0, 0.0);
                    Point2d mcpPt = router.NudgePointAwayFromColumns(new Point2d(dPt.X + 450.0, dPt.Y), null, 250.0);
                    loopDevices.Add((mcpPt, "NOTIF", "MCP", 0.0));
                }
            }

            if (dlg.AutoPlaceIsoAndModules)
            {
                foreach (var st in scan.Stairs)
                {
                    Point3d dPt = st.ConnectedDoors.Count > 0 ? st.ConnectedDoors[0].Position : st.Centroid;
                    loopDevices.Add((new Point2d(dPt.X - 450.0, dPt.Y), "MODULE", "MM", 0.0));
                }
                foreach (var pr in scan.ProtectedRooms.Where(p => p.Kind == ArchSpaceKind.ElevatorShaft || p.Kind == ArchSpaceKind.MechanicalRoom))
                {
                    loopDevices.Add((new Point2d(pr.Centroid.X + 350.0, pr.Centroid.Y), "MODULE", "CM", 0.0));
                }
            }

            if (loopDevices.Count == 0) return;

            Point3d facpPt;
            if (dlg.PickFacpManually)
            {
                PromptPointResult ppr = ed.GetPoint("\nPick FACP Location (مكان لوحة إنذار الحريق الرئيسية): ");
                if (ppr.Status != PromptStatus.OK) return;
                facpPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            }
            else
            {
                var floorPoly = scan.OuterFloor?.Polygon ?? scan.AllSpaces[0].Polygon;
                LoopRouteOptimizer.ComputeOptimalStartAndEnd(floorPoly, loopDevices.Select(d => d.Pos).ToList(), out Point3d sAuto, out _);
                facpPt = sAuto + new Vector3d(-450.0, 0.0, 0.0);
            }

            var orderedPts = LoopRouteOptimizer.OptimizeMultiRoomDetectorOrder(
                facpPt, loopDevices.Select(d => d.Pos).ToList(), facpPt);
            var orderedAll = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>();
            var usedIdx = new HashSet<int>();
            foreach (var pt in orderedPts)
            {
                int match = -1;
                double bd = double.MaxValue;
                for (int i = 0; i < loopDevices.Count; i++)
                {
                    if (usedIdx.Contains(i)) continue;
                    double d = loopDevices[i].Pos.GetDistanceTo(pt);
                    if (d < bd) { bd = d; match = i; }
                }
                if (match >= 0) { usedIdx.Add(match); orderedAll.Add(loopDevices[match]); }
            }

            const int MaxDevicesPerLoop = 95;
            int totalLoops = Math.Max(1, (int)Math.Ceiling((double)orderedAll.Count / MaxDevicesPerLoop));
            int perLoop = (int)Math.Ceiling((double)orderedAll.Count / totalLoops);

            int sdCnt = 0, hdCnt = 0, mdCnt = 0, mcpCnt = 0, srnCnt = 0, isoCnt = 0, modCnt = 0;
            double totalCableM = 0.0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId facpId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_PANEL_FACP", () => FireAlarmGeometryBuilder.BuildFirePanelLocal(FirePanelType.FACP, isPreview: false));
                ObjectId mcpId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_NOTIF_MCP", () => FireAlarmGeometryBuilder.BuildFireNotifLocal(FireNotifType.MCP, isPreview: false));
                ObjectId srnId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_NOTIF_SRN", () => FireAlarmGeometryBuilder.BuildFireNotifLocal(FireNotifType.SRN, isPreview: false));
                ObjectId isoId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_MOD_ISO", () => FireAlarmGeometryBuilder.BuildFireModuleLocal(FireModuleType.ISO, isPreview: false));
                ObjectId mmId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_MOD_MM", () => FireAlarmGeometryBuilder.BuildFireModuleLocal(FireModuleType.MM, isPreview: false));
                ObjectId cmId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "FA_MOD_CM", () => FireAlarmGeometryBuilder.BuildFireModuleLocal(FireModuleType.CM, isPreview: false));

                var facpRef = new BlockReference(facpPt, facpId) { Layer = FireAlarmGeometryBuilder.FaDevLayer };
                space.AppendEntity(facpRef); tr.AddNewlyCreatedDBObject(facpRef, true);
                FireAlarmXDataHelper.Attach(tr, db, facpRef, "FA", "PANEL", "FACP", dlg.LoopNumber, 0, "FACP-01", 0.0);

                double covR = dlg.ShowCoverage ? Math.Min(dlg.MaxSxM, dlg.MaxSyM) * 500.0 : 0.0;

                for (int lIdx = 0; lIdx < totalLoops; lIdx++)
                {
                    int loopNo = dlg.LoopNumber + lIdx;
                    var slice = orderedAll.Skip(lIdx * perLoop).Take(perLoop).ToList();
                    if (slice.Count == 0) continue;

                    Point3d startPt = facpPt + new Vector3d(420.0, lIdx * 420.0, 0.0);
                    Point3d endPt = facpPt + new Vector3d(420.0, lIdx * 420.0 - 240.0, 0.0);

                    ObjectId startId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, $"FA_LOOP_START_L{loopNo}", () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, $"START L{loopNo}", 2, isPreview: false));
                    ObjectId endId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, $"FA_LOOP_END_L{loopNo}", () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, $"END L{loopNo}", 2, isPreview: false));
                    var sRef = new BlockReference(startPt, startId) { Layer = FireAlarmGeometryBuilder.FaMarkerLayer };
                    var eRef = new BlockReference(endPt, endId) { Layer = FireAlarmGeometryBuilder.FaMarkerLayer };
                    space.AppendEntity(sRef); tr.AddNewlyCreatedDBObject(sRef, true);
                    space.AppendEntity(eRef); tr.AddNewlyCreatedDBObject(eRef, true);

                    int addr = lIdx == 0 ? dlg.StartAddress : 1;
                    int devSinceIso = 0;
                    var loopPathPts = new List<Point3d> { startPt };
                    Point3d prevPt = startPt;

                    foreach (var item in slice)
                    {
                        Point3d p3 = new Point3d(item.Pos.X, item.Pos.Y, 0.0);

                        if (dlg.AutoPlaceIsoAndModules && devSinceIso >= 20)
                        {
                            Point3d isoPt = prevPt + (p3 - prevPt) * 0.5;
                            var isoRef = new BlockReference(isoPt, isoId) { Layer = FireAlarmGeometryBuilder.FaDevLayer };
                            space.AppendEntity(isoRef); tr.AddNewlyCreatedDBObject(isoRef, true);
                            string isoTag = $"L{loopNo}-ISO-{addr:00}";
                            FireAlarmXDataHelper.Attach(tr, db, isoRef, "FA", "MODULE", "ISO", loopNo, addr, isoTag, 0.0);
                            PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, isoPt + new Vector3d(0, -170.0, 0), isoTag, 82.0, 2, labelGuard);
                            isoCnt++;
                            addr++;
                            devSinceIso = 0;
                        }

                        ObjectId blkId;
                        string layer;
                        if (item.Cat == "DETECTOR")
                        {
                            FireDetectorType dt = item.TypeCode == "HD" ? FireDetectorType.HD : (item.TypeCode == "MD" ? FireDetectorType.MD : FireDetectorType.SD);
                            if (dt == FireDetectorType.SD) sdCnt++;
                            else if (dt == FireDetectorType.HD) hdCnt++;
                            else mdCnt++;
                            blkId = DuctTerminalsCommands.GetOrCreateBlock(
                                tr, db, $"FA_DET_{dt}_{covR:0}", () => FireAlarmGeometryBuilder.BuildFireDetectorLocal(dt, covR, isPreview: false));
                            layer = FireAlarmGeometryBuilder.FaDetLayer;
                        }
                        else if (item.TypeCode == "MCP")
                        {
                            mcpCnt++;
                            blkId = mcpId;
                            layer = FireAlarmGeometryBuilder.FaDevLayer;
                        }
                        else
                        {
                            modCnt++;
                            blkId = item.TypeCode == "MM" ? mmId : cmId;
                            layer = FireAlarmGeometryBuilder.FaDevLayer;
                        }

                        string codeTag = $"L{loopNo}-{item.TypeCode}-{addr:00}";
                        var dRef = new BlockReference(p3, blkId) { Layer = layer };
                        space.AppendEntity(dRef); tr.AddNewlyCreatedDBObject(dRef, true);
                        FireAlarmXDataHelper.Attach(tr, db, dRef, "FA", item.Cat, item.TypeCode, loopNo, addr, codeTag, item.Metric);
                        PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, p3 + new Vector3d(0, -180.0, 0), codeTag, 88.0, 7, labelGuard);

                        var segPts = router.Route(prevPt, p3);
                        for (int k = 1; k < segPts.Count; k++) loopPathPts.Add(segPts[k]);
                        prevPt = p3;
                        addr++;
                        devSinceIso++;
                    }

                    var endSegs = router.Route(prevPt, endPt);
                    for (int k = 1; k < endSegs.Count; k++) loopPathPts.Add(endSegs[k]);

                    var cablePl = new DbPolyline(loopPathPts.Count);
                    double loopMm = 0.0;
                    for (int i = 0; i < loopPathPts.Count; i++)
                    {
                        cablePl.AddVertexAt(i, new Point2d(loopPathPts[i].X, loopPathPts[i].Y), 0, 22.0, 22.0);
                        if (i > 0) loopMm += loopPathPts[i - 1].DistanceTo(loopPathPts[i]);
                    }
                    cablePl.Layer = FireAlarmGeometryBuilder.FaCableLayer;
                    cablePl.ColorIndex = 5;
                    space.AppendEntity(cablePl); tr.AddNewlyCreatedDBObject(cablePl, true);
                    FireAlarmXDataHelper.Attach(tr, db, cablePl, "FA", "CABLE", "FA_CABLE", loopNo, 0, $"FA-LOOP-{loopNo}", loopMm / 1000.0);
                    totalCableM += loopMm / 1000.0;
                }

                if (dlg.AutoPlaceMcpAndSrn)
                {
                    var srnZones = scan.Corridors.Count > 0 ? scan.Corridors : scan.LiveRooms.Where(r => r.AreaM2 >= 30.0).ToList();
                    foreach (var cz in srnZones)
                    {
                        var sGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(cz.Polygon, 20.0, 20.0);
                        foreach (var sp2 in sGrid.Points)
                        {
                            srnCnt++;
                            Point3d sp3 = new Point3d(sp2.X, sp2.Y, 0.0);
                            var sRef = new BlockReference(sp3, srnId) { Layer = FireAlarmGeometryBuilder.FaDevLayer };
                            space.AppendEntity(sRef); tr.AddNewlyCreatedDBObject(sRef, true);
                            string sTag = $"NAC-SRN-{srnCnt:00}";
                            FireAlarmXDataHelper.Attach(tr, db, sRef, "FA", "NOTIF", "SRN", 0, srnCnt, sTag, 0.0);
                            PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, sp3 + new Vector3d(0, 190.0, 0), sTag, 84.0, 1, labelGuard);
                        }
                    }
                }

                if (dlg.InsertSchedule)
                {
                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("FACP & Loop Capacity", $"FACP-01  |  {totalLoops} Loop(s) (Max 95 Dev/Loop — 20%+ Spare per SBC 801)", 2),
                        ("Detectors (NFPA 72)", $"Smoke (SD): {sdCnt}  |  Heat (HD ≤6m): {hdCnt}  |  Multi (MD ≤7m): {mdCnt}", 3),
                        ("Notification & Initiation", $"Manual Call Points (MCP): {mcpCnt}  |  Horn/Strobes (SRN): {srnCnt}", 1),
                        ("Isolators & Interlocks", $"Fault Isolators (ISO every 20): {isoCnt}  |  Monitor/Control (MM/CM): {modCnt}", 4),
                        ("Optimized Loop Cable", $"{totalCableM:0.0} m (Columns & Stairs Auto-Avoided)", 6)
                    };
                    DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + 700.0, scan.PlanMaxY, 0.0),
                        "AUTO FIRE ALARM SYSTEM FROM ARCH DXF (NFPA 72 / SBC 801)", rows, FireAlarmGeometryBuilder.FaTagLayer);
                }

                tr.Commit();
            }

            ed.WriteMessage($"\n[Auto FA DXF] Complete! {totalLoops} Loop(s), SD={sdCnt}, HD={hdCnt}, MD={mdCnt}, MCP={mcpCnt}, SRN={srnCnt}, ISO={isoCnt}, MM/CM={modCnt}.");
        }

        // =====================================================================
        // COMMAND 4: AUTO_LS_FROM_ARCH
        // =====================================================================
        [CommandMethod("AUTO_LS_FROM_ARCH")]
        public void RunAutoLifeSafetyFromArchDxf()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            ArchPlanScanResult scan = ArchPlanDxfLoader.PromptAndScanPlan(db, ed, "Auto Life Safety from Arch DXF", out string srcLabel);
            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto LS DXF] No enclosed spaces found. Check DXF/drawing units (mm).");
                return;
            }

            var corrAndLobbies = scan.AllSpaces
                .Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby)
                .ToList();
            var corridors = corrAndLobbies.Select((c, i) => new EgressCorridorZone
            {
                Index = i + 1, Name = $"CORR-{i + 1:00}", Poly = c.Polygon, Center = c.Centroid
            }).ToList();

            var stairs = scan.Stairs.Select((st, i) => new EscapeStairInfo
            {
                Index = i + 1,
                Name = $"STAIR-{i + 1:00}",
                Poly = st.Polygon,
                Center = st.Centroid,
                HasDoor = true,
                DoorPoint = st.ConnectedDoors.Count > 0
                    ? st.ConnectedDoors[0].Position
                    : (corridors.Count > 0 ? WorstCaseTravelSolver.NearestPointOnPolygon(corridors[0].Center, st.Polygon) : st.Centroid)
            }).ToList();

            // إذا لم يُرصد سلم هروب (مثلاً في الدور الأرضي أو سلم مائل غير معنون)، نرصد مخارج الطوارئ الخارجية تلقائياً!
            if (stairs.Count == 0)
            {
                var autoExits = BuildFallbackExteriorExits(scan, corridors);
                stairs.AddRange(autoExits);
            }

            var rooms = new List<EgressRoomDoorInfo>();
            int rNo = 1;
            foreach (var rm in scan.LiveRooms.Where(x => x.Kind != ArchSpaceKind.Corridor && x.Kind != ArchSpaceKind.ElevatorLobby && x.AreaM2 >= 3.0))
            {
                Point3d doorPt = rm.ConnectedDoors.Count > 0
                    ? rm.ConnectedDoors[0].Position
                    : (corridors.Count > 0 ? WorstCaseTravelSolver.NearestPointOnPolygon(corridors[0].Center, rm.Polygon) : rm.Centroid);
                rooms.Add(new EgressRoomDoorInfo
                {
                    Index = rNo, Name = $"{rm.CleanTitle}-{rNo:00}",
                    Poly = rm.Polygon, Center = rm.Centroid, HasDoor = true, DoorPoint = doorPt
                });
                rNo++;
            }

            int occIdx = 0;
            bool isSprk = true;
            bool isHighRise = false;

            while (true)
            {
                var dlg = new AutoLsFromArchConfirmDialog(srcLabel, scan, rooms, corridors, stairs, occIdx, isSprk, isHighRise);
                if (AcadApp.ShowModalWindow(dlg) != true || dlg.ChosenAction == AutoLsArchAction.Cancel)
                    return;

                occIdx = dlg.OccupancyIndex;
                isSprk = dlg.IsSprinklered;
                isHighRise = dlg.IsHighRise;

                if (dlg.ChosenAction == AutoLsArchAction.ConfirmOrAddStairs) { PickExtraStairWithDoor(db, ed, stairs); continue; }
                if (dlg.ChosenAction == AutoLsArchAction.ConfirmOrAddCorridors) { PickExtraCorridor(db, ed, corridors); continue; }
                if (dlg.ChosenAction == AutoLsArchAction.ConfirmOrAddRooms) { PickExtraRoomWithDoor(db, ed, rooms); continue; }

                if (dlg.ChosenAction == AutoLsArchAction.GenerateFullLifeSafety)
                {
                    ExecuteConfirmedLifeSafetyPlan(db, ed, scan, rooms, corridors, stairs, dlg);
                    return;
                }
            }
        }

        private void PickExtraStairWithDoor(Database db, Editor ed, List<EscapeStairInfo> stairs)
        {
            while (true)
            {
                var peo = new PromptEntityOptions($"\nPick additional Escape Stair Polyline (currently {stairs.Count}) [or Esc/Enter to return]: ");
                peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                List<Point2d> pts;
                Point3d ctr;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    if (pl.NumberOfVertices < 3) continue;
                    pts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                    SprinklerPolygonCalculator.GetBounds(pts, out double x1, out double y1, out double x2, out double y2);
                    ctr = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0);
                    tr.Commit();
                }

                string tag = $"STAIR-{stairs.Count + 1:00}";
                var jig = new StairDoorCircleJig($"{tag} Exit Door", pts, ctr);
                if (ed.Drag(jig).Status != PromptStatus.OK) break;

                stairs.Add(new EscapeStairInfo
                {
                    Index = stairs.Count + 1, Name = tag, Poly = pts, Center = ctr, HasDoor = true, DoorPoint = jig.DoorPoint
                });
                ed.WriteMessage($"\n  -> Confirmed {tag} + Door.");
            }
        }

        private void PickExtraCorridor(Database db, Editor ed, List<EgressCorridorZone> corridors)
        {
            while (true)
            {
                var peo = new PromptEntityOptions($"\nPick additional Corridor Polyline (currently {corridors.Count}) [or Esc/Enter to return]: ");
                peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    if (pl.NumberOfVertices < 3) continue;
                    var pts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                    SprinklerPolygonCalculator.GetBounds(pts, out double x1, out double y1, out double x2, out double y2);
                    corridors.Add(new EgressCorridorZone
                    {
                        Index = corridors.Count + 1, Name = $"CORR-{corridors.Count + 1:00}",
                        Poly = pts, Center = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0)
                    });
                    tr.Commit();
                }
                ed.WriteMessage($"\n  -> Confirmed CORR-{corridors.Count:00}.");
            }
        }

        private void PickExtraRoomWithDoor(Database db, Editor ed, List<EgressRoomDoorInfo> rooms)
        {
            while (true)
            {
                var peo = new PromptEntityOptions($"\nPick additional Room Polyline (currently {rooms.Count}) [or Esc/Enter to return]: ");
                peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                List<Point2d> pts;
                Point3d ctr;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    if (pl.NumberOfVertices < 3) continue;
                    pts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                    SprinklerPolygonCalculator.GetBounds(pts, out double x1, out double y1, out double x2, out double y2);
                    ctr = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0);
                    tr.Commit();
                }

                string tag = $"ROOM-{rooms.Count + 1:00}";
                var jig = new StairDoorCircleJig($"{tag} Door", pts, ctr);
                if (ed.Drag(jig).Status != PromptStatus.OK) break;

                rooms.Add(new EgressRoomDoorInfo
                {
                    Index = rooms.Count + 1, Name = tag, Poly = pts, Center = ctr, HasDoor = true, DoorPoint = jig.DoorPoint
                });
                ed.WriteMessage($"\n  -> Confirmed {tag} + Door.");
            }
        }

        private void ExecuteConfirmedLifeSafetyPlan(
            Database db, Editor ed, ArchPlanScanResult scan,
            List<EgressRoomDoorInfo> rooms, List<EgressCorridorZone> corridors, List<EscapeStairInfo> stairs,
            AutoLsFromArchConfirmDialog dlg)
        {
            var prof = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, Math.Min(LifeSafetyCatalog.ProtectionProfiles.Length - 1, dlg.OccupancyIndex))];
            double maxTravelM = dlg.IsSprinklered ? prof.MaxTravelSprkM : prof.MaxTravelNonSprkM;
            double maxCommonM = dlg.IsSprinklered ? prof.MaxCommonPathSprkM : prof.MaxCommonPathNonSprkM;
            double maxDeadEndM = dlg.IsSprinklered ? prof.MaxDeadEndSprkM : prof.MaxDeadEndNonSprkM;
            double defFactor = prof.GroupCode == "A" ? 0.65 : prof.GroupCode == "E" ? 1.90 : prof.GroupCode == "M" ? 5.60 : 14.0;
            var labelGuard = new LabelCollisionGuard(scan, db);

            // ضمان وجود مخارج لحساب مسارات الهروب حتى لو لم يُرصد سلم داخلي (مخارج أرضية تلقائية)
            var activeExits = stairs.Count > 0 ? stairs : BuildFallbackExteriorExits(scan, corridors);

            WorstCaseTravelSolution sol = null;
            if (dlg.GenEgressPaths && activeExits.Count > 0)
            {
                var floorPoly = scan.OuterFloor?.Polygon ?? scan.AllSpaces[0].Polygon;
                // الالتزام بالممرات كجزء أساسي من شبكة الهروب بدون رسم أي Hatch فوقها!
                sol = WorstCaseTravelSolver.SolveCorridorAndRoomsNetwork(floorPoly, rooms, corridors, activeExits, 1000.0);
            }

            int totalPersons = 0;
            int exitCountPlaced = 0, emCountPlaced = 0, feCountPlaced = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (dlg.GenFireWalls)
                {
                    // عزل الجدران باللون الأحمر المتقطع السميك (ColorIndex = 1, LS_DASHED2, W = 100mm) — بدون أي Hatch Area على الممرات أو السلالم!
                    foreach (var st in stairs)
                    {
                        if (st.Poly != null && st.Poly.Count >= 3 && !st.Name.StartsWith("EXIT-"))
                            DrawFireRatedLoop(tr, db, space, st.Poly, FireWallRating.Hour2, st.Name);

                        if (st.HasDoor)
                        {
                            PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, st.DoorPoint + new Vector3d(0, -240.0, 0),
                                "FD 90", 95.0, 1, labelGuard);
                        }
                    }

                    foreach (var pr in scan.ProtectedRooms.Where(p => p.Kind != ArchSpaceKind.ExitStair))
                    {
                        DrawFireRatedLoop(tr, db, space, pr.Polygon, FireWallRating.Hour2, pr.CleanTitle);
                        foreach (var pd in pr.ConnectedDoors)
                        {
                            PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, pd.Position + new Vector3d(0, -220.0, 0),
                                "FD 90", 90.0, 1, labelGuard);
                        }
                    }
                }

                if (dlg.GenOccupantLoad)
                {
                    foreach (var sp in scan.LiveRooms)
                    {
                        if (sp.AreaM2 < 2.5 || sp.Kind == ArchSpaceKind.Corridor || sp.Kind == ArchSpaceKind.ElevatorLobby) continue;
                        double fac = sp.Kind == ArchSpaceKind.GenericLiveRoom ? defFactor : sp.OccLoadFactor;
                        if (fac <= 0.01) fac = defFactor;
                        int persons = Math.Max(1, (int)Math.Ceiling(sp.AreaM2 / fac));
                        totalPersons += persons;

                        Point3d occPos = sp.Centroid;
                        labelGuard.TryReserveWithOffsets(sp.Centroid, Vector3d.XAxis, Vector3d.YAxis, 640.0, 640.0, out occPos);
                        if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(occPos.X, occPos.Y), sp.Polygon))
                            occPos = sp.Centroid;

                        LifeSafetyCommands.DrawDividedOccupantCircle(
                            tr, db, space, occPos, fac, sp.AreaM2, persons, sp.OccGroupCode ?? prof.GroupCode, sp.CleanTitle);
                    }
                }

                if (sol != null && (sol.Routes.Count > 0 || sol.CommonPathPoints.Count >= 2))
                {
                    bool hasCommon = sol.MaxCommonPathM > 0.2 && sol.CommonPathPoints.Count >= 2;
                    Point3d cpOrigin = hasCommon ? sol.CommonPathPoints[0] : sol.WorstPoint;
                    Point3d splitPt = hasCommon ? sol.CommonPathPoints[sol.CommonPathPoints.Count - 1] : sol.WorstPoint;
                    bool sameOriginRoom = hasCommon && sol.Routes.Count > 0 && cpOrigin.DistanceTo(sol.WorstPoint) < 450.0;
                    bool hasDistinctCommon = sameOriginRoom;

                    if (hasCommon)
                    {
                        LifeSafetyCommands.DrawEgressStartCircle(tr, space, cpOrigin, 200.0, 6, isPurpleOrigin: true);
                        if (sameOriginRoom && splitPt.DistanceTo(cpOrigin) > 250.0)
                            LifeSafetyCommands.DrawEgressStartCircle(tr, space, splitPt, 185.0, 116, isPurpleOrigin: false);
                    }
                    if (sol.Routes.Count > 0 && !sameOriginRoom)
                    {
                        LifeSafetyCommands.DrawEgressStartCircle(tr, space, sol.WorstPoint, 200.0, 116, isPurpleOrigin: false);
                    }

                    // المسار المشترك Common Path باللون البنفسجي مع الأسهم وصندوق [CPT= XX.XX M]
                    if (sol.MaxCommonPathM > 0.2 && sol.CommonPathPoints.Count >= 2)
                    {
                        bool cpOk = sol.MaxCommonPathM <= maxCommonM + 0.05;
                        short cpCol = cpOk ? (short)6 : (short)1;
                        string cpLyr = cpOk ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                        var cpPl = new DbPolyline(sol.CommonPathPoints.Count);
                        for (int k = 0; k < sol.CommonPathPoints.Count; k++)
                            cpPl.AddVertexAt(k, new Point2d(sol.CommonPathPoints[k].X, sol.CommonPathPoints[k].Y), 0, 65.0, 65.0);
                        cpPl.Layer = cpLyr;
                        cpPl.ColorIndex = cpCol;
                        cpPl.Linetype = LifeSafetyCatalog.HiddenTravelLinetype;
                        space.AppendEntity(cpPl); tr.AddNewlyCreatedDBObject(cpPl, true);
                        LifeSafetyCatalog.AttachXData(tr, db, cpPl, "COMMON_PATH", "COMMON PATH", $"CPT: {sol.MaxCommonPathM:0.00}m", sol.MaxCommonPathM, maxCommonM);

                        int bestSeg = 0;
                        double bestSegLen = -1.0;
                        for (int s = 0; s < sol.CommonPathPoints.Count - 1; s++)
                        {
                            Point3d a = sol.CommonPathPoints[s];
                            Point3d b = sol.CommonPathPoints[s + 1];
                            LifeSafetyCommands.DrawDirectionalArrowsAlongSegment(tr, space, a, b, cpLyr, cpCol);
                            double d = a.DistanceTo(b);
                            if (d > bestSegLen) { bestSegLen = d; bestSeg = s; }
                        }
                        LifeSafetyCommands.PlaceBoxedInlineTravelLabel(
                            tr, space, sol.CommonPathPoints[bestSeg], sol.CommonPathPoints[bestSeg + 1],
                            $"C.P:{sol.MaxCommonPathM:0.00} M", 92.0, cpCol);
                    }

                    // مسارات الهروب الرئيسية والبديلة باللون الأخضر مع الأسهم وصناديق [TD1= XX.XX M] / [TD2= XX.XX M]
                    for (int i = 0; i < sol.Routes.Count; i++)
                    {
                        var rt = sol.Routes[i];
                        if (rt.PathPoints.Count < 2) continue;
                        bool pass = rt.TotalLengthM <= maxTravelM + 0.05;
                        short col = !pass ? (short)1 : (short)116;
                        string lyr = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                        var drawPts = rt.PathPoints;
                        if (hasDistinctCommon && splitPt.DistanceTo(sol.WorstPoint) > 300.0 && rt.PathPoints.Count >= 3)
                        {
                            int splitIdx = -1;
                            for (int k = 0; k < rt.PathPoints.Count; k++)
                            {
                                if (rt.PathPoints[k].DistanceTo(splitPt) < 280.0)
                                {
                                    splitIdx = k;
                                    break;
                                }
                            }
                            if (splitIdx > 0 && splitIdx < rt.PathPoints.Count - 1)
                                drawPts = rt.PathPoints.Skip(splitIdx).ToList();
                        }

                        var pl = new DbPolyline(drawPts.Count);
                        for (int k = 0; k < drawPts.Count; k++)
                            pl.AddVertexAt(k, new Point2d(drawPts[k].X, drawPts[k].Y), 0, 125.0, 125.0);
                        pl.Layer = lyr; pl.ColorIndex = col; pl.Linetype = LifeSafetyCatalog.HiddenTravelLinetype;
                        space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                        LifeSafetyCatalog.AttachXData(tr, db, pl, "TRAVEL_PATH", i == 0 ? "PRIMARY" : "SECONDARY", $"{sol.OriginRoomName}->{rt.StairName}", rt.TotalLengthM, maxTravelM);

                        string tdPrefix = i == 0 ? "TD1" : $"TD{i + 1}";
                        int segCount = drawPts.Count - 1;
                        for (int s = 0; s < segCount; s++)
                        {
                            Point3d a = drawPts[s];
                            Point3d b = drawPts[s + 1];
                            double segM = a.DistanceTo(b) / 1000.0;
                            if (segM < 0.05) continue;

                            LifeSafetyCommands.DrawDirectionalArrowsAlongSegment(tr, space, a, b, lyr, col);

                            if (s == segCount - 1)
                            {
                                LifeSafetyCommands.PlaceBoxedInlineTravelLabel(tr, space, a, b, $"TD:{rt.TotalLengthM:0.00} M", 98.0, col);
                            }
                            else if (segM >= 2.2)
                            {
                                LifeSafetyCommands.PlaceBoxedInlineTravelLabel(tr, space, a, b, $"TD:{segM:0.00} M", 92.0, col);
                            }
                        }
                    }

                    if (sol.MaxDeadEndM > 0.2 && sol.DeadEndPoints.Count >= 2)
                    {
                        bool deOk = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                        short deCol = deOk ? (short)6 : (short)1;
                        var dePl = new DbPolyline(sol.DeadEndPoints.Count);
                        for (int k = 0; k < sol.DeadEndPoints.Count; k++)
                            dePl.AddVertexAt(k, new Point2d(sol.DeadEndPoints[k].X, sol.DeadEndPoints[k].Y), 0, 36.0, 36.0);
                        dePl.Layer = deOk ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;
                        dePl.ColorIndex = deCol;
                        space.AppendEntity(dePl); tr.AddNewlyCreatedDBObject(dePl, true);
                        LifeSafetyCatalog.AttachXData(tr, db, dePl, "DEAD_END", "DEAD-END", $"DE: {sol.MaxDeadEndM:0.00}m", sol.MaxDeadEndM, maxDeadEndM);
                        LifeSafetyCommands.PlaceBoxedInlineTravelLabel(
                            tr, space, sol.DeadEndPoints[0], sol.DeadEndPoints[sol.DeadEndPoints.Count - 1],
                            $"DE= {sol.MaxDeadEndM:0.00} M", 85.0, deCol);
                    }
                }

                if (dlg.GenSymbols)
                {
                    ObjectId exitDef = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_EXIT", () => LifeSafetyCommands.BuildSymbolLocal(LifeSafetySymbolType.EXIT, isPreview: false));
                    ObjectId emDef = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_EM", () => LifeSafetyCommands.BuildSymbolLocal(LifeSafetySymbolType.EM, isPreview: false));
                    ObjectId feDef = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_FE", () => LifeSafetyCommands.BuildSymbolLocal(LifeSafetySymbolType.FE, isPreview: false));

                    foreach (var st in activeExits)
                    {
                        Point3d dPt = st.HasDoor ? st.DoorPoint : st.Center;
                        Vector3d outDir = (st.Center - dPt).Length > 10.0 ? (st.Center - dPt).GetNormal() : Vector3d.YAxis;
                        LifeSafetyCommands.DrawExitWithDischargeMarker(tr, db, space, dPt, outDir, exitDef, $"EXIT-{st.Name}");
                        exitCountPlaced++;
                    }

                    // رسم أسهم اتجاه فتح جميع الأبواب (Door Swing Direction Arrows) وفحص مطابقتها لاتجاه الهروب (SBC 201)
                    foreach (var door in scan.Doors)
                    {
                        Vector3d sw = door.SwingDirection.Length > 0.1
                            ? door.SwingDirection.GetNormal()
                            : new Vector3d(-Math.Sin(door.Rotation), Math.Cos(door.Rotation), 0.0);
                        Vector3d swPerp = new Vector3d(-sw.Y, sw.X, 0.0);
                        Point3d pStart = door.Position - sw * 120.0;
                        Point3d pTip = door.Position + sw * 320.0;
                        short swCol = door.SwingsWithEgressTravel ? (short)3 : (short)1;

                        var lMain = new Line(pStart, pTip) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        var lH1 = new Line(pTip, pTip - sw * 95.0 + swPerp * 50.0) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        var lH2 = new Line(pTip, pTip - sw * 95.0 - swPerp * 50.0) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        space.AppendEntity(lMain); tr.AddNewlyCreatedDBObject(lMain, true);
                        space.AppendEntity(lH1); tr.AddNewlyCreatedDBObject(lH1, true);
                        space.AppendEntity(lH2); tr.AddNewlyCreatedDBObject(lH2, true);
                    }

                    var emZones = corridors.Count > 0 ? corridors.Select(c => c.Poly).ToList() : new List<List<Point2d>> { scan.OuterFloor?.Polygon ?? scan.AllSpaces[0].Polygon };
                    foreach (var poly in emZones)
                    {
                        var emGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(poly, 12.0, 12.0);
                        foreach (var ep in emGrid.Points)
                        {
                            var bRef = new BlockReference(new Point3d(ep.X, ep.Y, 0.0), emDef) { Layer = LifeSafetyCatalog.SymbolLayer };
                            space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                            LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "EM", "EM-LIGHT", 0.0, 0.0);
                            emCountPlaced++;
                        }
                    }

                    var fePts = new List<Point3d>();
                    foreach (var poly in emZones)
                    {
                        var feGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(poly, 22.0, 22.0);
                        foreach (var fp2 in feGrid.Points)
                        {
                            Point3d fp3 = new Point3d(fp2.X + 260.0, fp2.Y, 0.0);
                            if (fePts.Any(x => x.DistanceTo(fp3) < 10000.0)) continue;
                            fePts.Add(fp3);
                            var bRef = new BlockReference(fp3, feDef) { Layer = LifeSafetyCatalog.SymbolLayer };
                            space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                            LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "FE", "FE-ABC (6kg)", 0.0, 0.0);
                            feCountPlaced++;
                        }
                    }
                    foreach (var haz in scan.ProtectedRooms.Where(p => p.Kind == ArchSpaceKind.ElectricalRoom || p.Kind == ArchSpaceKind.MechanicalRoom))
                    {
                        Point3d fp3 = new Point3d(haz.MinX + 260.0, haz.MinY + 260.0, 0.0);
                        var bRef = new BlockReference(fp3, feDef) { Layer = LifeSafetyCatalog.SymbolLayer };
                        space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                        LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "FE", "CO2 (5kg)", 0.0, 0.0);
                        PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, fp3 + new Vector3d(0, 185.0, 0), "CO2", 85.0, 1, labelGuard);
                        feCountPlaced++;
                    }
                }

                int reqExits = totalPersons > 1000 ? 4 : (totalPersons > 500 ? 3 : (totalPersons >= 50 ? 2 : 1));
                bool exitsOk = stairs.Count >= reqExits;
                double doorFactorMm = dlg.IsSprinklered ? 5.0 : 7.6;
                double stairFactorMm = dlg.IsSprinklered ? 7.6 : 10.0;
                double reqDoorWidthMm = Math.Max(915.0 * Math.Max(1, stairs.Count), totalPersons * doorFactorMm);
                double reqStairWidthMm = Math.Max(1120.0 * Math.Max(1, stairs.Count), totalPersons * stairFactorMm);
                bool panicReq = totalPersons >= 50 && (prof.GroupCode == "A" || prof.GroupCode == "E" || prof.GroupCode == "H");

                var rows = new List<(string K, string V, short Col)>
                {
                    ("Occupancy & Sprinklers", $"{prof.GroupTitle}  |  {(dlg.IsSprinklered ? "Sprinklered" : "Non-Sprinklered")}", 7),
                    ("Occupant Load & Exits (SBC 201)", $"Total: {totalPersons} Persons  |  Stairs: {stairs.Count} Provided vs {reqExits} Required [{(exitsOk ? "PASS" : "FAIL!")}]", exitsOk ? (short)3 : (short)1),
                    ("Min Aggregate Egress Width", $"Doors >= {reqDoorWidthMm:0} mm ({doorFactorMm:0.0} mm/P)  |  Stairs >= {reqStairWidthMm:0} mm ({stairFactorMm:0.0} mm/P)", 4),
                    ("Door Swing & Hardware (SBC 201)",
                        $"{(scan.Doors.Any(d => !d.SwingsWithEgressTravel) ? "⚠ STAIR DOOR SWINGS AGAINST EGRESS! | " : "All Exit Doors Swing w/ Egress OK | ")}" +
                        $"{(panicReq ? "PANIC HARDWARE REQ. | " : "")}EXIT: {exitCountPlaced} | EM: {emCountPlaced} | FE: {feCountPlaced}",
                        scan.Doors.Any(d => !d.SwingsWithEgressTravel) ? (short)1 : (short)3)
                };

                if (sol != null)
                {
                    bool trOk = sol.NearestExitM <= maxTravelM + 0.05;
                    bool cpOk = sol.MaxCommonPathM <= maxCommonM + 0.05;
                    bool deOk = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                    rows.Add(("Worst-Case Travel Distance", $"{sol.NearestExitM:0.00} m (from {sol.OriginRoomName}) vs Limit {maxTravelM:0}m  [{(trOk ? "PASS" : "FAIL")}]", trOk ? (short)3 : (short)1));
                    rows.Add(("Max Common Path of Travel", $"{sol.MaxCommonPathM:0.00} m  vs  Limit {maxCommonM:0}m  [{(cpOk ? "PASS" : "FAIL")}]", cpOk ? (short)4 : (short)1));
                    rows.Add(("Max Dead-End Corridor", $"{sol.MaxDeadEndM:0.00} m  vs  Limit {maxDeadEndM:0}m  [{(deOk ? "PASS" : "FAIL")}]", deOk ? (short)6 : (short)1));

                    if (stairs.Count >= 2 && sol.FloorDiagonalM > 0.5)
                    {
                        double reqSep = dlg.IsSprinklered ? (sol.FloorDiagonalM / 3.0) : (sol.FloorDiagonalM / 2.0);
                        bool sepOk = sol.MinStairDoorSeparationM >= reqSep - 0.05;
                        rows.Add((
                            $"Exit Separation ({(dlg.IsSprinklered ? "1/3" : "1/2")} Diag)",
                            $"Actual = {sol.MinStairDoorSeparationM:0.00} m  vs  Min Req = {reqSep:0.00} m  [{(sepOk ? "PASS" : "CHECK")}]",
                            sepOk ? (short)3 : (short)1));
                    }
                }

                DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + 700.0, scan.PlanMaxY, 0.0),
                    "AUTO LIFE SAFETY COMPLIANCE SUMMARY (SBC 201 / NFPA 101 / NFPA 10)", rows, LifeSafetyCatalog.TagLayer);

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto LS DXF] Complete! Stairs={stairs.Count}, Total Load={totalPersons}P, " +
                $"EXIT={exitCountPlaced}, EM={emCountPlaced}, FE={feCountPlaced}, Worst Travel={(sol != null ? sol.NearestExitM : 0.0):0.0}m.");
        }

        /// <summary>
        /// يكتشف مخارج الطوارئ الخارجية تلقائياً عندما لا يحتوي الدور على سلم هروب داخلي (مثل الدور الأرضي)
        /// حتى تُحسب وتُرسم مسارات Travel Distance و Common Path دائماً دون توقف!
        /// </summary>
        private static List<EscapeStairInfo> BuildFallbackExteriorExits(
            ArchPlanScanResult scan, List<EgressCorridorZone> corridors)
        {
            var exits = new List<EscapeStairInfo>();
            var outerPoly = scan.OuterFloor?.Polygon;
            var exitCandidates = new List<Point3d>();

            // 1. البحث عن أبواب خارجية (تقع على محيط الدور الخارجي أو مفتوحة على الخارج من جهة واحدة)
            foreach (var d in scan.Doors)
            {
                bool isExterior = (d.SwingsIntoSpace == null || d.ApproachFromSpace == null);
                if (!isExterior && outerPoly != null && outerPoly.Count >= 3)
                    isExterior = SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(d.Position.X, d.Position.Y), outerPoly) <= 650.0;
                if (isExterior)
                    exitCandidates.Add(d.Position);
            }

            // اختيار أبعد بابين/مخرجين عن بعضهما (يمثلان المخرج الرئيسي والمخرج البديل)
            if (exitCandidates.Count >= 2)
            {
                Point3d pA = exitCandidates[0], pB = exitCandidates[1];
                double bestSep = -1.0;
                for (int i = 0; i < exitCandidates.Count; i++)
                {
                    for (int j = i + 1; j < exitCandidates.Count; j++)
                    {
                        double dist = exitCandidates[i].DistanceTo(exitCandidates[j]);
                        if (dist > bestSep) { bestSep = dist; pA = exitCandidates[i]; pB = exitCandidates[j]; }
                    }
                }
                exits.Add(MakePointExit(1, "EXIT-01", pA));
                if (bestSep > 2000.0) exits.Add(MakePointExit(2, "EXIT-02", pB));
                return exits;
            }
            if (exitCandidates.Count == 1)
            {
                exits.Add(MakePointExit(1, "EXIT-01", exitCandidates[0]));
                return exits;
            }

            // 2. إذا لم تُرصد أبواب خارجية، نأخذ أبعد نقطتين على أطراف الممر أو محيط الدور كمخرجين تلقائيين
            var polySrc = (corridors != null && corridors.Count > 0 && corridors[0].Poly != null && corridors[0].Poly.Count >= 3)
                ? corridors[0].Poly
                : (outerPoly ?? scan.AllSpaces[0].Polygon);

            if (polySrc != null && polySrc.Count >= 2)
            {
                Point2d a = polySrc[0], b = polySrc[1];
                double maxD = -1.0;
                for (int i = 0; i < polySrc.Count; i++)
                {
                    for (int j = i + 1; j < polySrc.Count; j++)
                    {
                        double d = polySrc[i].GetDistanceTo(polySrc[j]);
                        if (d > maxD) { maxD = d; a = polySrc[i]; b = polySrc[j]; }
                    }
                }
                exits.Add(MakePointExit(1, "EXIT-01", new Point3d(a.X, a.Y, 0.0)));
                if (maxD > 3000.0) exits.Add(MakePointExit(2, "EXIT-02", new Point3d(b.X, b.Y, 0.0)));
            }

            return exits;
        }

        private static EscapeStairInfo MakePointExit(int idx, string name, Point3d pt)
        {
            const double r = 220.0;
            return new EscapeStairInfo
            {
                Index = idx,
                Name = name,
                Center = pt,
                HasDoor = true,
                DoorPoint = pt,
                Poly = new List<Point2d>
                {
                    new Point2d(pt.X - r, pt.Y - r),
                    new Point2d(pt.X + r, pt.Y - r),
                    new Point2d(pt.X + r, pt.Y + r),
                    new Point2d(pt.X - r, pt.Y + r)
                }
            };
        }

        private static void DrawFireRatedLoop(
            Transaction tr, Database db, BlockTableRecord space, List<Point2d> poly, FireWallRating rating, string label)
        {
            if (poly == null || poly.Count < 3) return;
            string lyr = LifeSafetyCatalog.GetWallLayer(rating);
            short col = LifeSafetyCatalog.GetWallColor(rating);
            string code = LifeSafetyCatalog.GetWallCode(rating);

            var pl = new DbPolyline(poly.Count);
            double lenMm = 0.0;
            for (int i = 0; i < poly.Count; i++)
            {
                pl.AddVertexAt(i, poly[i], 0, 100.0, 100.0);
                lenMm += poly[i].GetDistanceTo(poly[(i + 1) % poly.Count]);
            }
            pl.Closed = true;
            pl.Layer = lyr;
            pl.ColorIndex = col;
            pl.Linetype = LifeSafetyCatalog.DashedWallLinetype;
            space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
            LifeSafetyCatalog.AttachXData(tr, db, pl, "FIRE_WALL", code, $"{code} - {label}", lenMm / 1000.0, 0.0);
        }

        private static void PlaceGuardedTag(
            Transaction tr, BlockTableRecord space, string layer, Point3d loc, string text, double h, short col, LabelCollisionGuard guard)
        {
            double estW = Math.Max(450.0, 14 * h * 0.62);
            double estH = h * 2.5;
            Point3d finalLoc = loc;
            if (guard != null)
                guard.TryReserveWithOffsets(loc, Vector3d.XAxis, Vector3d.YAxis, estW, estH, out finalLoc);

            var mt = new MText
            {
                Layer = layer, Location = finalLoc, TextHeight = h,
                Attachment = AttachmentPoint.MiddleCenter, ColorIndex = col, Contents = text
            };
            space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
        }

        private static void DrawSummaryTable(
            Transaction tr, BlockTableRecord space, Point3d topLeft,
            string title, List<(string K, string V, short Col)> rows, string layer)
        {
            double w1 = 3050.0, w2 = 5350.0, totalW = w1 + w2;
            double titleH = 520.0, rowH = 380.0;
            double x0 = topLeft.X, yCur = topLeft.Y;

            void AddBox(double a, double b, double c, double d, double th, short col)
            {
                var pl = new DbPolyline(4);
                pl.AddVertexAt(0, new Point2d(a, b), 0, th, th);
                pl.AddVertexAt(1, new Point2d(c, b), 0, th, th);
                pl.AddVertexAt(2, new Point2d(c, d), 0, th, th);
                pl.AddVertexAt(3, new Point2d(a, d), 0, th, th);
                pl.Closed = true; pl.Layer = layer; pl.ColorIndex = col;
                space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
            }
            void AddTxt(string t, double x, double y, double h, AttachmentPoint att, short col)
            {
                var mt = new MText { Layer = layer, Location = new Point3d(x, y, 0), TextHeight = h, Attachment = att, ColorIndex = col, Contents = t };
                space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
            }

            AddBox(x0, yCur - titleH, x0 + totalW, yCur, 16.0, 2);
            AddTxt(title, x0 + totalW * 0.5, yCur - titleH * 0.5, 145.0, AttachmentPoint.MiddleCenter, 2);
            yCur -= titleH;

            foreach (var r in rows)
            {
                double yBot = yCur - rowH, yMid = yCur - rowH * 0.5;
                var hl = new Line(new Point3d(x0, yBot, 0), new Point3d(x0 + totalW, yBot, 0)) { Layer = layer, ColorIndex = 8 };
                var vl = new Line(new Point3d(x0 + w1, yCur, 0), new Point3d(x0 + w1, yBot, 0)) { Layer = layer, ColorIndex = 8 };
                space.AppendEntity(hl); tr.AddNewlyCreatedDBObject(hl, true);
                space.AppendEntity(vl); tr.AddNewlyCreatedDBObject(vl, true);

                AddTxt(r.K, x0 + 110.0, yMid, 102.0, AttachmentPoint.MiddleLeft, 7);
                AddTxt(r.V, x0 + w1 + 110.0, yMid, 102.0, AttachmentPoint.MiddleLeft, r.Col);
                yCur = yBot;
            }

            AddBox(x0, yCur, x0 + totalW, topLeft.Y, 18.0, 7);
        }
    }
}
