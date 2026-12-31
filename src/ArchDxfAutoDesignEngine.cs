using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using HvacDuctPlugin.ArchCore;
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
        private readonly TextBox _txtMaxSpksPerRiser;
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
        public int MaxSprinklersPerRiser { get; private set; } = 0;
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

            var wetList = scan.AllSpaces.Where(s => s.Kind != ArchSpaceKind.ElectricalRoom && s.Kind != ArchSpaceKind.ExitStair && s.Kind != ArchSpaceKind.ElevatorShaft && s.Kind != ArchSpaceKind.ServiceShaft).ToList();
            int wetRooms = wetList.Count;
            double totalWetAreaM2 = wetList.Sum(s => s.AreaM2);
            int recRisers = Math.Max(1, Math.Min(6, (int)Math.Ceiling(totalWetAreaM2 / 4831.0)));
            int elecRooms = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.ElectricalRoom);
            int retailShops = scan.AllSpaces.Count(s => s.Kind == ArchSpaceKind.Mercantile);

            root.Children.Add(MakeScanBanner(
                $"Source: {sourceLabel}  ({(scan.ExtractedFromLooseLines ? "Wall-Snapped Loose Lines" : "Closed Polylines")})\n" +
                $"• Wet Spaces: {wetRooms}  |  Total Wet Area: {totalWetAreaM2:0} m²  |  Recommended Risers (NFPA 13): {recRisers}\n" +
                $"• Columns Detected: {scan.Columns.Count}  |  Corridors: {scan.Corridors.Count}  |  Stairs: {scan.Stairs.Count}  |  Elec (FM-200): {elecRooms}  |  Doors: {scan.Doors.Count}"));

            var grid = Create2ColGrid(270);
            int r = 0;

            _txtRiserCount = MakeHighlightBox(recRisers.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Number of Fire Risers (عدد الصواعد 1-6):", _txtRiserCount);

            _txtMaxSpksPerRiser = MakeBox("0");
            AddRow(grid, r++, "Max Sprinklers / Riser (0=توزيع متوازن، أو 200 مثلاً):", _txtMaxSpksPerRiser);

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
            double rawMaxSpk = ParsePos(_txtMaxSpksPerRiser.Text, 0.0);
            MaxSprinklersPerRiser = rawMaxSpk >= 10.0 ? (int)Math.Round(rawMaxSpk) : 0;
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

            var fireUnits = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 180.0, respectWallsAndDoors: true, mmPerDrwUnit: fireUnits.MmPerDrawingUnit);
            var labelGuard = new LabelCollisionGuard(scan);
            ExecuteAutoFireMultiRiser(db, ed, scan, risers, router, labelGuard, dlg);
        }

        private enum WingClusterKind
        {
            DirectSingleRoom = 0,
            PerpendicularSubMain = 1,
            ParallelDeepSubMain = 2
        }

        // =====================================================================
        // هياكل المحرك الهيدروليكي الشجري الاحترافي للحريق (NFPA 13 Tree/Cross-Main Engine — v14.14)
        // =====================================================================
        private class PlacedFireSprinkler
        {
            public Point3d Pos;
            public DetectedArchSpace Room;
            public string HazardName;
            public double S;
            public double Lat;
            public int SideSign;
        }

        private class FireBranchLinePlan
        {
            public double BranchS;
            public int SideSign;
            public string HazardName;
            public List<PlacedFireSprinkler> Sprinklers = new List<PlacedFireSprinkler>();
            public double RequiredDn;
        }

        private class FireSecondaryWingPlan
        {
            public DetectedArchSpace Corridor;
            public Point3d EntryOnPrimary;
            public double TapS;
            public int SideSign;
            public Point3d AxisOrigin;
            public Vector3d AxisDir;
            public Vector3d AxisNormal;
            public List<PlacedFireSprinkler> Sprinklers = new List<PlacedFireSprinkler>();
        }

        private enum FireMainStationKind
        {
            SingleBranchTee = 0,
            OppositeCross90 = 1,
            SecondarySubMainTee = 2,
            CorridorSprinklerSprig = 3
        }

        private class FireMainStation
        {
            public FireMainStationKind Kind;
            public double TapS;
            public FireBranchLinePlan PosBranch;     // +nSpine
            public FireBranchLinePlan NegBranch;     // -nSpine
            public FireSecondaryWingPlan SecWing;    // طرقة ثانوية L / T
            public PlacedFireSprinkler CorridorSpk;  // رشاش على محور الطرقة
            public int TotalSpks =>
                (PosBranch?.Sprinklers.Count ?? 0) +
                (NegBranch?.Sprinklers.Count ?? 0) +
                (SecWing?.Sprinklers.Count ?? 0) +
                (CorridorSpk != null ? 1 : 0);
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
            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            double Mm(double mm) => units.MmToDrw(mm);
            double mmPerUnit = units.MmPerDrawingUnit;

            var elecRooms = scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.ElectricalRoom).ToList();
            var wetZones = scan.AllSpaces.Where(s =>
                s.Kind != ArchSpaceKind.ElectricalRoom &&
                s.Kind != ArchSpaceKind.ExitStair &&
                s.Kind != ArchSpaceKind.ElevatorShaft &&
                s.Kind != ArchSpaceKind.ServiceShaft &&
                s.AreaM2 >= 2.0).ToList();

            var forbiddenPolys = new List<List<Point2d>>();
            foreach (var st in scan.Stairs) if (st.Polygon?.Count >= 3) forbiddenPolys.Add(st.Polygon);
            foreach (var sh in scan.Shafts) if (sh.Polygon?.Count >= 3) forbiddenPolys.Add(sh.Polygon);
            if (dlg.ProtectElecWithFm200)
                foreach (var er in elecRooms) if (er.Polygon?.Count >= 3) forbiddenPolys.Add(er.Polygon);

            var corridorSpaces = scan.AllSpaces
                .Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby)
                .ToList();

            // 1. تحديد أماكن صناديق الحريق FHC (100 GPM) — على جدران الطرقات أو محيط الصالة المفتوحة
            var fhcLocations = new List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)>();
            if (dlg.PlaceFhc100Gpm)
            {
                double reachDrw = Mm(dlg.FhcCoverageRadiusM * 1000.0);
                var wallHostSpaces = corridorSpaces.Count > 0 ? corridorSpaces : wetZones;

                foreach (var st in scan.Stairs)
                {
                    Point3d rawAnchor;
                    if (st.ConnectedDoors.Count > 0)
                    {
                        var door = st.ConnectedDoors[0];
                        Vector3d doorAxis = new Vector3d(Math.Cos(door.Rotation), Math.Sin(door.Rotation), 0.0);
                        Point3d sA = door.Position + doorAxis * (Mm(door.WidthMm * 0.5 + 520.0));
                        Point3d sB = door.Position - doorAxis * (Mm(door.WidthMm * 0.5 + 520.0));
                        rawAnchor = IsInsideAnyCorridor(sA, corridorSpaces) ? sA : sB;
                    }
                    else
                    {
                        rawAnchor = new Point3d(st.Centroid.X, st.MinY - Mm(300.0), 0.0);
                    }

                    Point3d wallSnap = SnapStrictlyToCorridorWall(rawAnchor, wallHostSpaces, scan.Doors, Mm(220.0));
                    Point2d safe2 = router.NudgePointAwayFromColumns(new Point2d(wallSnap.X, wallSnap.Y), null, 320.0);
                    Point3d pos = new Point3d(safe2.X, safe2.Y, 0.0);
                    if (!fhcLocations.Any(f => f.Pos.DistanceTo(pos) < Mm(8500.0)))
                        fhcLocations.Add((pos, NearestRiserIndex(pos, risers), $"Wall @ {st.CleanTitle}", 0.0));
                }

                var checkPoints = new List<Point3d>();
                foreach (var sp in wetZones)
                {
                    checkPoints.Add(sp.Centroid);
                    if (sp.AreaM2 >= 800.0 && sp.Polygon != null && sp.Polygon.Count >= 3)
                    {
                        // نقاط فحص إضافية على أركان الصالة الكبيرة لضمان تغطية خرطوم 30م بالكامل
                        double inset = Mm(1500.0);
                        double xL = sp.MinX + inset, xR = sp.MaxX - inset;
                        double yB = sp.MinY + inset, yT = sp.MaxY - inset;
                        if (xR > xL && yT > yB)
                        {
                            Point2d[] corners = { new Point2d(xL, yB), new Point2d(xR, yB), new Point2d(xR, yT), new Point2d(xL, yT) };
                            foreach (var cp2 in corners)
                                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cp2, sp.Polygon))
                                    checkPoints.Add(new Point3d(cp2.X, cp2.Y, 0.0));
                        }
                    }
                }

                int guard = 0;
                while (guard++ < 12)
                {
                    Point3d uncovered = Point3d.Origin;
                    double worstWalkDrw = 0.0;
                    foreach (var cp in checkPoints)
                    {
                        double minWalk = double.MaxValue;
                        foreach (var f in fhcLocations)
                        {
                            double walkDrw = corridorSpaces.Count > 0
                                ? ComputePolylineLenMm(router.Route(f.Pos, cp))
                                : f.Pos.DistanceTo(cp);
                            if (walkDrw < minWalk) minWalk = walkDrw;
                        }
                        if (minWalk > worstWalkDrw) { worstWalkDrw = minWalk; uncovered = cp; }
                    }

                    if (fhcLocations.Count > 0 && worstWalkDrw <= reachDrw)
                        break;

                    Point3d wallTarget = uncovered;
                    if (wallHostSpaces.Count > 0)
                    {
                        var nearestHost = wallHostSpaces.OrderBy(c => c.Centroid.DistanceTo(uncovered)).First();
                        wallTarget = WorstCaseTravelSolver.NearestPointOnPolygon(uncovered, nearestHost.Polygon);
                    }

                    Point3d wallSnap = SnapStrictlyToCorridorWall(wallTarget, wallHostSpaces, scan.Doors, Mm(220.0));
                    Point2d safe2 = router.NudgePointAwayFromColumns(new Point2d(wallSnap.X, wallSnap.Y), null, 320.0);
                    Point3d pos = new Point3d(safe2.X, safe2.Y, 0.0);
                    if (fhcLocations.Any(f => f.Pos.DistanceTo(pos) < Mm(6000.0))) break;
                    fhcLocations.Add((pos, NearestRiserIndex(pos, risers), "Perimeter / Corridor (30m Reach)", 0.0));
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
                            double wDrw = corridorSpaces.Count > 0
                                ? ComputePolylineLenMm(router.Route(fhcLocations[i].Pos, cp))
                                : fhcLocations[i].Pos.DistanceTo(cp);
                            if (wDrw < bestW) { bestW = wDrw; bestIdx = i; }
                        }
                        double walkM = units.DrwToMeters(bestW);
                        if (bestW < 1e20 && walkM > maxPerFhc[bestIdx])
                            maxPerFhc[bestIdx] = walkM;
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
            int totalBranchLines = 0;
            int totalCrossFittings = 0;
            int totalSubMainWings = 0;
            int totalFm200 = 0;
            int coldSolderWarnings = 0;
            double maxNfpaZoneAreaM2 = dlg.HazardName.ToUpperInvariant().Contains("EXTRA") ? 2323.0 : 4831.0;
            var zoneStats = new List<(int RiserNo, int Rooms, double AreaM2, int Spks, int Fhcs, double MainDn, bool AreaOk)>();

            // =========================================================================
            // 2. توليد شبكة الرشاشات بالكامل أولاً مع تفادي الأعمدة بدقة ثم تقسيمها على الصواعد بدون أي تعارض!
            // =========================================================================
            double buildingAngleRad = Math.Abs(scan.DominantAngleRad) > (1.0 * Math.PI / 180.0) ? scan.DominantAngleRad : 0.0;
            var globalSprinklers = new List<PlacedFireSprinkler>();
            var roomTotalSpks = new Dictionary<DetectedArchSpace, int>();

            foreach (var rm in wetZones)
            {
                string rmHazard = (rm.Kind == ArchSpaceKind.StorageRoom || rm.Kind == ArchSpaceKind.MechanicalRoom)
                    ? "Extra Hazard" : dlg.HazardName;

                var calc = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(
                    rm.Polygon, dlg.MaxSxM, dlg.MaxSyM, buildingAngleRad, mmPerUnit);
                if (calc.Points.Count == 0) continue;

                if ((calc.Cols > 1 && calc.ActualSxM < 1.80) || (calc.Rows > 1 && calc.ActualSyM < 1.80))
                    coldSolderWarnings++;

                int addedForRm = 0;
                foreach (var p2 in calc.Points)
                {
                    Point2d safeP = router.NudgePointAwayFromColumns(p2, rm.Polygon, 380.0);
                    globalSprinklers.Add(new PlacedFireSprinkler
                    {
                        Pos = new Point3d(safeP.X, safeP.Y, 0.0),
                        Room = rm,
                        HazardName = rmHazard
                    });
                    addedForRm++;
                }
                roomTotalSpks[rm] = addedForRm;
            }

            // تقسيم الرشاشات إلى زونات مستقلة تماماً (يدعم الصالة المفتوحة 7,000م² على رايزرين أو حد 200 رشاش/رايزر!)
            var zoneSprinklers = PartitionSprinklersAcrossRisers(
                globalSprinklers, wetZones, risers, buildingAngleRad, dlg.MaxSxM, maxNfpaZoneAreaM2,
                dlg.MaxSprinklersPerRiser, units,
                out Vector3d splitAxis, out List<double> zoneDividers, out Point3d splitOrigin, out bool usedSpatialSplit);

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

                double blkScale = units.MmToDrw(1.0);
                Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);

                // رسم خطوط فاصل الزونات المنقّطة عند تقسيم المساحات الكبيرة بين عدة صواعد
                if (usedSpatialSplit && zoneDividers.Count > 0 && globalSprinklers.Count > 0)
                {
                    EnsureZoneDividerLayer(tr, db);
                    Vector3d divPerp = new Vector3d(-splitAxis.Y, splitAxis.X, 0.0);
                    double minPerp = globalSprinklers.Min(sp => (sp.Pos - splitOrigin).DotProduct(divPerp)) - Mm(1800.0);
                    double maxPerp = globalSprinklers.Max(sp => (sp.Pos - splitOrigin).DotProduct(divPerp)) + Mm(1800.0);

                    for (int di = 0; di < zoneDividers.Count; di++)
                    {
                        double divCoord = zoneDividers[di];
                        Point3d dA = splitOrigin + splitAxis * divCoord + divPerp * minPerp;
                        Point3d dB = splitOrigin + splitAxis * divCoord + divPerp * maxPerp;
                        var divLine = new DbPolyline(2);
                        divLine.AddVertexAt(0, new Point2d(dA.X, dA.Y), 0.0, Mm(45.0), Mm(45.0));
                        divLine.AddVertexAt(1, new Point2d(dB.X, dB.Y), 0.0, Mm(45.0), Mm(45.0));
                        divLine.Layer = "P-FIRE-ZONE-DIV";
                        divLine.ColorIndex = 2;
                        space.AppendEntity(divLine); tr.AddNewlyCreatedDBObject(divLine, true);

                        Point3d divMid = splitOrigin + splitAxis * divCoord + divPerp * (maxPerp + Mm(450.0));
                        PlaceGuardedTag(tr, space, "P-FIRE-ZONE-DIV", divMid,
                            $"◀ ZONE {di + 1} | ZONE {di + 2} ▶\\PFIRE RISER BOUNDARY", Mm(140.0), 2, labelGuard);
                    }
                }

                for (int rIdx = 0; rIdx < risers.Count; rIdx++)
                {
                    Point3d riserPt = risers[rIdx];
                    var allZoneSprinklers = zoneSprinklers[rIdx];
                    var zoneFhcList = fhcLocations.Where(f => f.RiserIdx == rIdx).ToList();

                    // حساب المساحة الفعلية للزون (تناسبياً إذا كانت صالة واحدة مقسّمة بين عدة صواعد!)
                    double zoneAreaM2 = 0.0;
                    var zoneRoomGroups = allZoneSprinklers.Where(s => s.Room != null).GroupBy(s => s.Room).ToList();
                    foreach (var grp in zoneRoomGroups)
                    {
                        int tot = roomTotalSpks.TryGetValue(grp.Key, out int cTot) && cTot > 0 ? cTot : grp.Count();
                        zoneAreaM2 += grp.Key.AreaM2 * ((double)grp.Count() / tot);
                    }
                    var roomsInZone = zoneRoomGroups.Select(g => g.Key).ToList();

                    // إدراج بلوكات الرشاشات الخاصة بهذا الصاعد فقط
                    foreach (var sp in allZoneSprinklers)
                    {
                        var spRef = new BlockReference(sp.Pos, spkBlkId)
                        {
                            Layer = PipeAccessoriesBuilder.SprinklerLayer,
                            ScaleFactors = blkSc3
                        };
                        space.AppendEntity(spRef); tr.AddNewlyCreatedDBObject(spRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, spRef, "SPRINKLER", "PEND", $"SPK-Z{rIdx + 1}", 15.0, 0.0);
                        totalSprinklers++;
                    }

                    int zoneSpkCount = allZoneSprinklers.Count;
                    double riserDn = zoneSpkCount > 100 ? 150.0 : (zoneSpkCount > 40 || zoneFhcList.Count >= 2 ? 100.0 : 80.0);

                    // إدراج الصاعد (FIRE RISER)
                    var rRef = new BlockReference(riserPt, riserBlkId)
                    {
                        Layer = PipeAccessoriesBuilder.FireEqLayer,
                        ScaleFactors = blkSc3
                    };
                    space.AppendEntity(rRef); tr.AddNewlyCreatedDBObject(rRef, true);
                    PipeAccessoryXDataHelper.Attach(tr, db, rRef, "RISER", "FF_RISER_UP", $"FIRE-RISER-{rIdx + 1:00} (DN{riserDn:0})", riserDn, 0.0);

                    PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, riserPt + new Vector3d(0, Mm(360.0), 0),
                        $"%%C{(riserDn >= 140 ? "6" : (riserDn >= 95 ? "4" : "3"))}\" FIRE RISER #{rIdx + 1:00}\\PZONE {rIdx + 1} ({zoneSpkCount} SPK | {zoneAreaM2:0} m²)", Mm(110.0), 1, labelGuard);

                    if (zoneSpkCount == 0)
                    {
                        zoneStats.Add((rIdx + 1, 0, 0.0, 0, zoneFhcList.Count, riserDn, true));
                        continue;
                    }

                    // تحديد هل الزون يحتاج شبكة صالة مفتوحة (خط رئيسي في المنتصف أو عدة Cross-Mains متوازية بدون أي تراكب فروع!)
                    bool isExtraZone = dlg.HazardName.ToUpperInvariant().Contains("EXTRA");
                    int maxPerBranchSide = isExtraZone ? 6 : 8;
                    bool hasZoneCorridor = corridorSpaces.Count > 0 && !usedSpatialSplit;

                    Vector3d uSpine, nSpine;
                    Point3d spineAnchor;
                    DetectedArchSpace primaryCorridor = null;

                    if (!hasZoneCorridor)
                    {
                        // صالة مفتوحة / مستودع / زون مقسّم:
                        // نختار اتجاه Cross-Main (uSpine) بحيث يكون الامتداد العمودي (الفروع) أنظف وأقل عدداً من الـ Cross-Mains
                        Vector3d ax1 = new Vector3d(Math.Cos(buildingAngleRad), Math.Sin(buildingAngleRad), 0.0).GetNormal();
                        Vector3d ax2 = new Vector3d(-ax1.Y, ax1.X, 0.0);
                        Point3d zCtr = new Point3d(
                            allZoneSprinklers.Average(x => x.Pos.X),
                            allZoneSprinklers.Average(x => x.Pos.Y), 0.0);

                        double span1 = allZoneSprinklers.Max(x => (x.Pos - zCtr).DotProduct(ax1)) - allZoneSprinklers.Min(x => (x.Pos - zCtr).DotProduct(ax1));
                        double span2 = allZoneSprinklers.Max(x => (x.Pos - zCtr).DotProduct(ax2)) - allZoneSprinklers.Min(x => (x.Pos - zCtr).DotProduct(ax2));
                        uSpine = span1 >= span2 ? ax1 : ax2;
                        if (uSpine.X < -0.05 || (Math.Abs(uSpine.X) <= 0.05 && uSpine.Y < 0.0)) uSpine = -uSpine;
                        nSpine = new Vector3d(-uSpine.Y, uSpine.X, 0.0);

                        // تنفيذ الشبكة الشجرية النظيفة للصالة المفتوحة (Riser -> FHC -> ZCV -> Feed Main -> 1..N Cross-Mains -> Branches <= 8 Spk/side -> TDV)
                        PlacedFireSprinkler openFarthest = null;
                        double openFarthestDist = -1.0;

                        DrawOpenZoneMultiCrossMainNetwork(
                            tr, db, space, rIdx, riserPt, allZoneSprinklers, zoneFhcList,
                            uSpine, nSpine, riserDn, maxPerBranchSide,
                            dlg, scan.Columns, forbiddenPolys,
                            fhcBlkId, zcvBlkId, blkSc3, pipeLayer, labelGuard, units,
                            ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                            ref openFarthest, ref openFarthestDist);

                        if (openFarthest != null)
                        {
                            Point3d tdvPt = FindSafeInsidePointForTdv(openFarthest.Pos, openFarthest.Room?.Polygon, uSpine, nSpine, Mm(420.0));
                            AppendModonFireSegment(tr, db, space, openFarthest.Pos, tdvPt, 25.0, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);
                            var tdvRef = new BlockReference(tdvPt, tdvBlkId) { Layer = PipeAccessoriesBuilder.FireEqLayer, ScaleFactors = blkSc3 };
                            space.AppendEntity(tdvRef); tr.AddNewlyCreatedDBObject(tdvRef, true);
                            PipeAccessoryXDataHelper.Attach(tr, db, tdvRef, "FIRE_VALVE", "TDV", $"TDV-Z{rIdx + 1:00} (DN25)", 25.0, dlg.PipeElevationMm);
                            PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, tdvPt + new Vector3d(0, Mm(220.0), 0),
                                $"INSPECTOR TEST (TDV-Z{rIdx + 1:00})\\PDN25 To Nearest Drain", Mm(80.0), 2, labelGuard);
                        }

                        double openMainDn = SprinklerPolygonCalculator.GetNfpaPipeDn(Math.Max(1, zoneSpkCount), dlg.HazardName);
                        bool openAreaOk = zoneAreaM2 <= maxNfpaZoneAreaM2 + 5.0;
                        zoneStats.Add((rIdx + 1, Math.Max(1, roomsInZone.Count), zoneAreaM2, zoneSpkCount, zoneFhcList.Count, openMainDn, openAreaOk));
                        continue;
                    }

                    // -----------------------------------------------------------------
                    // المسار الكلاسيكي للمباني متعددة الغرف ذات الطرقات الداخلية (Corridors)
                    // -----------------------------------------------------------------
                    ComputeCorridorSpineFrameAligned(
                        riserPt, corridorSpaces, roomsInZone, scan.DominantAngleRad, units,
                        out primaryCorridor, out spineAnchor, out uSpine, out nSpine);
                    double spineAngleRad = Math.Atan2(uSpine.Y, uSpine.X);

                    foreach (var sp in allZoneSprinklers)
                    {
                        sp.S = (sp.Pos - spineAnchor).DotProduct(uSpine);
                        sp.Lat = (sp.Pos - spineAnchor).DotProduct(nSpine);
                        sp.SideSign = sp.Lat >= 0.0 ? 1 : -1;
                    }

                    double riserOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, riserDn) * blkScale;
                    double fhcOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 65.0) * blkScale;
                    double riserLw = FireSingleLineWidth(riserDn, blkScale);
                    double fhcLw = FireSingleLineWidth(65.0, blkScale);

                    Point3d preZcvPt = spineAnchor;
                    PipeTeeMetrics preM = PipeGeometryBuilder.ComputeTeeMetrics(riserOd, fhcOd);

                    Point3d riserTarget = zoneFhcList.Count > 0 ? (preZcvPt - uSpine * preM.BodyHalfLen) : preZcvPt;
                    if (riserPt.DistanceTo(riserTarget) > Mm(120.0))
                    {
                        var riserStub = RouteSmartOrCleanOrtho(router, riserPt, riserTarget, nSpine, uSpine, allowWallFallback: true);
                        DrawTrimmedPipePolyline(tr, db, space, riserStub, riserDn, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);
                    }

                    Point3d zcvEntryStart = preZcvPt;
                    if (zoneFhcList.Count > 0)
                    {
                        Vector3d fhcTakeoffDir = nSpine;
                        var preTeeEnts = new List<Entity>();
                        preM = PipeGeometryBuilder.BuildPipeTee90Styled(
                            preTeeEnts, preZcvPt, uSpine, fhcTakeoffDir, riserOd, fhcOd, pipeLayer, dlg.DoubleLinePipes, riserLw, fhcLw);
                        foreach (var e in preTeeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d fhcTeeOutlet = preZcvPt + fhcTakeoffDir * preM.BranchOutletDist;
                        Point3d fhcSpineAnchor = preZcvPt + fhcTakeoffDir * Mm(360.0);

                        DrawPreZcvFhcCorridorNetwork(
                            tr, db, space, fhcTeeOutlet, fhcSpineAnchor, uSpine, fhcTakeoffDir, zoneFhcList,
                            fhcBlkId, blkSc3, pipeLayer, dlg.PipeElevationMm - 150.0, dlg.DoubleLinePipes, dlg.ShowFhcCoverageCircles,
                            Mm(dlg.FhcCoverageRadiusM * 1000.0), labelGuard, blkScale);

                        zcvEntryStart = preZcvPt + uSpine * preM.BodyHalfLen;
                    }

                    Vector3d spineAxis = uSpine;
                    Point3d zcvPt = preZcvPt + spineAxis * Math.Max(Mm(850.0), preM.BodyHalfLen + Mm(520.0));
                    Point3d zcvInlet = zcvPt - uSpine * Mm(180.0);
                    if (zcvEntryStart.DistanceTo(zcvInlet) > Mm(40.0) && (zcvInlet - zcvEntryStart).DotProduct(uSpine) > 0.0)
                    {
                        AppendModonFireSegment(tr, db, space, zcvEntryStart, zcvInlet, riserDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, addInchLabel: false, labelGuard: labelGuard, blkScale: blkScale);
                    }

                    var zRef = new BlockReference(zcvPt, zcvBlkId)
                    {
                        Layer = PipeAccessoriesBuilder.FireEqLayer,
                        Rotation = spineAngleRad,
                        ScaleFactors = blkSc3
                    };
                    space.AppendEntity(zRef); tr.AddNewlyCreatedDBObject(zRef, true);
                    PipeAccessoryXDataHelper.Attach(tr, db, zRef, "ZCV", "ZCV", $"ZCV-{rIdx + 1:00} (DN{riserDn:0})", riserDn, 0.0);

                    PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, zcvPt - nSpine * Mm(380.0),
                        $"ZONE CONTROL VALVE (ZCV-{rIdx + 1:00})\\P{FormatDnAsModonInch(riserDn)} B.S. SCH40", Mm(95.0), 2, labelGuard);

                    Point3d zcvOutlet = zcvPt + uSpine * Mm(340.0);
                    double zcvOutletS = (zcvOutlet - spineAnchor).DotProduct(uSpine);

                    var secWings = ExtractSecondaryCorridorWings(
                        primaryCorridor, corridorSpaces, allZoneSprinklers, spineAnchor, uSpine, nSpine, units, out var primarySpks);

                    var allStations = BuildMainCrossMainStations(
                        primarySpks, secWings, spineAnchor, uSpine, nSpine,
                        dlg.MaxSxM, dlg.MaxSyM, dlg.HazardName, forbiddenPolys, units);

                    var fwdStations = allStations.Where(st => st.TapS >= zcvOutletS - Mm(150.0)).OrderBy(st => st.TapS).ToList();
                    var bwdStations = allStations.Where(st => st.TapS < zcvOutletS - Mm(150.0)).OrderByDescending(st => st.TapS).ToList();

                    PlacedFireSprinkler farthestRemote = null;
                    double farthestRemoteDist = -1.0;

                    if (fwdStations.Count > 0 && bwdStations.Count > 0)
                    {
                        int fwdSpks = fwdStations.Sum(x => x.TotalSpks);
                        int bwdSpks = bwdStations.Sum(x => x.TotalSpks);
                        double fwdMainDn = ResolveFireSubMainDn(Math.Max(1, fwdSpks), dlg.HazardName, dlg.SubMainMode, riserDn);
                        double bwdMainDn = ResolveFireSubMainDn(Math.Max(1, bwdSpks), dlg.HazardName, dlg.SubMainMode, riserDn);
                        double splitMainDn = Math.Max(fwdMainDn, bwdMainDn);
                        double mOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, splitMainDn) * blkScale;
                        double bOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, bwdMainDn) * blkScale;

                        var splitEnts = new List<Entity>();
                        PipeTeeMetrics sm = PipeGeometryBuilder.BuildPipeTee90Styled(
                            splitEnts, zcvOutlet, uSpine, -nSpine, mOd, bOd, pipeLayer, dlg.DoubleLinePipes,
                            FireSingleLineWidth(splitMainDn, blkScale), FireSingleLineWidth(bwdMainDn, blkScale));
                        foreach (var e in splitEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d zcvBodyEnd = zcvPt + uSpine * Mm(180.0);
                        Point3d splitIn = zcvOutlet - uSpine * sm.BodyHalfLen;
                        if ((splitIn - zcvBodyEnd).DotProduct(uSpine) > Mm(15.0))
                            AppendModonFireSegment(tr, db, space, zcvBodyEnd, splitIn, splitMainDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);

                        Point3d fwdStart = zcvOutlet + uSpine * sm.BodyHalfLen;
                        DrawEngineeredFireCrossMainWing(
                            tr, db, space, fwdStart, spineAnchor, uSpine, nSpine, +1,
                            fwdStations, dlg.HazardName, dlg.SubMainMode, splitMainDn, forbiddenPolys,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, units,
                            ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                            ref farthestRemote, ref farthestRemoteDist);

                        double bwdOff = Math.Max(Mm(360.0), sm.BranchOutletDist + bOd * 1.6);
                        Point3d bwdAnchor = spineAnchor - nSpine * bwdOff;
                        Point3d bwdCorner = zcvOutlet - nSpine * bwdOff;
                        Point3d teeBrOut = zcvOutlet - nSpine * sm.BranchOutletDist;
                        double elbRc = Math.Max(bOd * 1.5, Mm(75.0));
                        double elbTrim = Math.Min(elbRc, Math.Max(bOd * 0.65, teeBrOut.DistanceTo(bwdCorner) * 0.85));
                        Point3d eT1 = bwdCorner + nSpine * elbTrim;
                        Point3d eT2 = bwdCorner - uSpine * elbTrim;

                        if ((teeBrOut - eT1).DotProduct(nSpine) > Mm(15.0))
                            AppendModonFireSegment(tr, db, space, teeBrOut, eT1, bwdMainDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);

                        var bwdElbEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(
                            bwdElbEnts, -nSpine, -uSpine, eT1, eT2, bOd, elbTrim, PipeMaterial.SteelFire,
                            pipeLayer, dlg.DoubleLinePipes, FireSingleLineWidth(bwdMainDn, blkScale));
                        foreach (var e in bwdElbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        DrawEngineeredFireCrossMainWing(
                            tr, db, space, eT2, bwdAnchor, uSpine, nSpine, -1,
                            bwdStations, dlg.HazardName, dlg.SubMainMode, bwdMainDn, forbiddenPolys,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, units,
                            ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                            ref farthestRemote, ref farthestRemoteDist);
                    }
                    else if (fwdStations.Count > 0)
                    {
                        Point3d fwdStart = zcvPt + uSpine * Mm(180.0);
                        DrawEngineeredFireCrossMainWing(
                            tr, db, space, fwdStart, spineAnchor, uSpine, nSpine, +1,
                            fwdStations, dlg.HazardName, dlg.SubMainMode, riserDn, forbiddenPolys,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, units,
                            ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                            ref farthestRemote, ref farthestRemoteDist);
                    }
                    else if (bwdStations.Count > 0)
                    {
                        int bwdSpks = bwdStations.Sum(x => x.TotalSpks);
                        double bwdMainDn = ResolveFireSubMainDn(Math.Max(1, bwdSpks), dlg.HazardName, dlg.SubMainMode, riserDn);
                        double bOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, bwdMainDn) * blkScale;
                        double uOff = Math.Max(Mm(420.0), bOd * 4.0);
                        Point3d bwdAnchor = spineAnchor - nSpine * uOff;
                        Point3d pStart = zcvPt + uSpine * Mm(180.0);
                        Point3d pC1 = zcvOutlet;
                        Point3d pC2 = zcvOutlet - nSpine * uOff;
                        Point3d pOut = pC2 - uSpine * Mm(220.0);

                        DrawTrimmedPipePolyline(tr, db, space, new List<Point3d> { pStart, pC1, pC2, pOut }, bwdMainDn, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);

                        DrawEngineeredFireCrossMainWing(
                            tr, db, space, pOut, bwdAnchor, uSpine, nSpine, -1,
                            bwdStations, dlg.HazardName, dlg.SubMainMode, bwdMainDn, forbiddenPolys,
                            pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, units,
                            ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                            ref farthestRemote, ref farthestRemoteDist);
                    }

                    if (farthestRemote != null)
                    {
                        Point3d tdvPt = FindSafeInsidePointForTdv(farthestRemote.Pos, farthestRemote.Room?.Polygon, uSpine, nSpine, Mm(420.0));
                        AppendModonFireSegment(tr, db, space, farthestRemote.Pos, tdvPt, 25.0, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);
                        var tdvRef = new BlockReference(tdvPt, tdvBlkId) { Layer = PipeAccessoriesBuilder.FireEqLayer, ScaleFactors = blkSc3 };
                        space.AppendEntity(tdvRef); tr.AddNewlyCreatedDBObject(tdvRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, tdvRef, "FIRE_VALVE", "TDV", $"TDV-Z{rIdx + 1:00} (DN25)", 25.0, dlg.PipeElevationMm);
                        PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, tdvPt + new Vector3d(0, Mm(220.0), 0),
                            $"INSPECTOR TEST (TDV-Z{rIdx + 1:00})\\PDN25 To Nearest Drain", Mm(80.0), 2, labelGuard);
                    }

                    double zoneMainDn = SprinklerPolygonCalculator.GetNfpaPipeDn(Math.Max(1, zoneSpkCount), dlg.HazardName);
                    bool areaOk = zoneAreaM2 <= maxNfpaZoneAreaM2 + 5.0;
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
                        var nRef = new BlockReference(er.Centroid, nozId) { Layer = FireSuppressionBuilder.GasEquipLayer, ScaleFactors = blkSc3 };
                        space.AppendEntity(nRef); tr.AddNewlyCreatedDBObject(nRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, nRef, "GAS_NOZZLE", "FM200", "FM200-NOZ (360°)", 360.0, 0.0);

                        Point3d cPt = new Point3d(er.MinX + Mm(420.0), er.MinY + Mm(380.0), 0.0);
                        var cRef = new BlockReference(cPt, cylId) { Layer = FireSuppressionBuilder.GasEquipLayer, ScaleFactors = blkSc3 };
                        space.AppendEntity(cRef); tr.AddNewlyCreatedDBObject(cRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, cRef, "GAS_CYL", "FM200", $"FM200-BANK-{bNo:00}", 2.0, 120.0);

                        PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, er.Centroid + new Vector3d(0, Mm(260.0), 0),
                            $"FM-200 CLEAN AGENT\\P({er.CleanTitle} — NO WATER)", Mm(95.0), 3, labelGuard);
                        totalFm200++;
                        bNo++;
                    }
                }

                // 6. جدول الحصر المعتمد للصواعد والـ ZCV وشبكة الفروع وصناديق الحريق FHC
                if (dlg.InsertZoneSchedule)
                {
                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("Hazard & Exact User Spacing", $"{dlg.HazardName} | Sx={dlg.MaxSxM:0.00}m × Sy={dlg.MaxSyM:0.00}m | Columns Avoided: {scan.Columns.Count} | Units: {units.UnitLabel}", 7),
                        ("Hydraulic Tree Architecture", $"Riser -> Pre-ZCV DN65 FHC | ZCV -> Feed Main -> {FormatFireSubMainModeLabel(dlg.SubMainMode)} -> {totalBranchLines} Shared Branch Lines ({totalCrossFittings} Crosses, {totalSubMainWings} Sub-Mains)", 4)
                    };
                    if (dlg.MaxSprinklersPerRiser > 0)
                    {
                        int needed = (int)Math.Ceiling((double)totalSprinklers / dlg.MaxSprinklersPerRiser);
                        rows.Add(("Max Sprinklers / Riser Cap", $"Target <= {dlg.MaxSprinklersPerRiser} Spk/Riser | Total {totalSprinklers} Spk (Recommended Risers: {needed})", needed > risers.Count ? (short)1 : (short)3));
                    }
                    foreach (var zs in zoneStats)
                    {
                        string areaTag = zs.AreaOk ? "OK" : $"EXCEEDS {maxNfpaZoneAreaM2:0}m²!";
                        bool capOk = dlg.MaxSprinklersPerRiser <= 0 || zs.Spks <= dlg.MaxSprinklersPerRiser;
                        string capNote = capOk ? "" : $" [OVER CAP {dlg.MaxSprinklersPerRiser}]";
                        rows.Add((
                            $"FIRE RISER #{zs.RiserNo:00} (ZCV+TDV)",
                            $"{zs.Rooms} Space(s) ({zs.AreaM2:0}m² [{areaTag}]) | {zs.Spks} Spk{capNote} (Main DN{zs.MainDn:0}) | {zs.Fhcs} FHC",
                            (zs.AreaOk && capOk) ? (short)3 : (short)1));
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

                    DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + Mm(700.0), scan.PlanMaxY, 0.0),
                        "AUTO FIRE FIGHTING MULTI-RISER, NFPA 13 BRANCH-TREE & FHC SCHEDULE", rows, PipeCatalog.PipeTagLayer);
                }

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto Fire DXF v14.18] Complete! {risers.Count} Riser(s), {scan.Columns.Count} Column(s) avoided -> " +
                $"{totalBranchLines} Shared Branch Lines ({totalCrossFittings} 4-Way Crosses, {totalSubMainWings} Sub-Mains), {totalSprinklers} Sprinklers, {fhcLocations.Count} FHC.");
        }

        private static void EnsureZoneDividerLayer(Transaction tr, Database db)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has("P-FIRE-ZONE-DIV")) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = "P-FIRE-ZONE-DIV",
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, 2)
            };
            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has("DASHED")) ltr.LinetypeObjectId = ltt["DASHED"];
            else if (ltt.Has("CENTER")) ltr.LinetypeObjectId = ltt["CENTER"];
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        /// <summary>
        /// يقسّم الرشاشات بين الصواعد المتعددة بفاصل هندسي نظيف بدون أي تداخل (يدعم الصالات المفتوحة 7000م²+ وحد الرشاشات لكل صاعد)
        /// </summary>
        private static List<List<PlacedFireSprinkler>> PartitionSprinklersAcrossRisers(
            List<PlacedFireSprinkler> allSpks,
            List<DetectedArchSpace> wetZones,
            List<Point3d> risers,
            double buildingAngleRad,
            double userSxM,
            double maxNfpaZoneAreaM2,
            int maxSpksPerRiser,
            DrawingUnitContext units,
            out Vector3d splitAxis,
            out List<double> dividerCoords,
            out Point3d splitOrigin,
            out bool usedSpatialSplit)
        {
            int nR = risers.Count;
            var result = new List<List<PlacedFireSprinkler>>(nR);
            for (int i = 0; i < nR; i++) result.Add(new List<PlacedFireSprinkler>());
            dividerCoords = new List<double>();
            Vector3d axisLoc = new Vector3d(Math.Cos(buildingAngleRad), Math.Sin(buildingAngleRad), 0.0).GetNormal();
            Point3d originLoc = allSpks.Count > 0
                ? new Point3d(allSpks.Average(s => s.Pos.X), allSpks.Average(s => s.Pos.Y), 0.0)
                : Point3d.Origin;
            splitAxis = axisLoc;
            splitOrigin = originLoc;
            usedSpatialSplit = false;

            if (allSpks.Count == 0 || nR == 0) return result;
            if (nR == 1)
            {
                result[0].AddRange(allSpks);
                return result;
            }

            bool hasOversizedRoom = wetZones.Any(r => r.AreaM2 > maxNfpaZoneAreaM2);
            bool needSpatialSplit = (wetZones.Count < nR) || hasOversizedRoom || (maxSpksPerRiser > 0);

            if (!needSpatialSplit)
            {
                foreach (var sp in allSpks)
                {
                    Point3d refPt = sp.Room != null ? sp.Room.Centroid : sp.Pos;
                    result[NearestRiserIndex(refPt, risers)].Add(sp);
                }
                if (result.All(z => z.Count > 0))
                    return result;
                for (int i = 0; i < nR; i++) result[i].Clear();
            }

            // التقسيم المكاني النظيف على طول المحور الرئيسي للفصل بين الصواعد (بدون أي تقاطع بين الزونات!)
            usedSpatialSplit = true;
            Vector3d ax1 = new Vector3d(Math.Cos(buildingAngleRad), Math.Sin(buildingAngleRad), 0.0).GetNormal();
            Vector3d ax2 = new Vector3d(-ax1.Y, ax1.X, 0.0);

            double rSpan1 = risers.Max(p => (p - originLoc).DotProduct(ax1)) - risers.Min(p => (p - originLoc).DotProduct(ax1));
            double rSpan2 = risers.Max(p => (p - originLoc).DotProduct(ax2)) - risers.Min(p => (p - originLoc).DotProduct(ax2));
            double sSpan1 = allSpks.Max(s => (s.Pos - originLoc).DotProduct(ax1)) - allSpks.Min(s => (s.Pos - originLoc).DotProduct(ax1));
            double sSpan2 = allSpks.Max(s => (s.Pos - originLoc).DotProduct(ax2)) - allSpks.Min(s => (s.Pos - originLoc).DotProduct(ax2));

            if (Math.Max(rSpan1, rSpan2) > units.MmToDrw(2000.0))
                axisLoc = rSpan1 >= rSpan2 ? ax1 : ax2;
            else
                axisLoc = sSpan1 >= sSpan2 ? ax1 : ax2;
            splitAxis = axisLoc;

            // ترتيب الصواعد على محور التقسيم مع الاحتفاظ برقم كل صاعد الأصلي
            var orderedRisers = risers
                .Select((pt, idx) => new { Pt = pt, OrigIdx = idx, Coord = (pt - originLoc).DotProduct(axisLoc) })
                .OrderBy(x => x.Coord)
                .ToList();

            // تجميع الرشاشات في شرائح صفّية نظيفة على طول محور التقسيم حتى لا نقسم منتصف صف رشاشات أبداً
            double stripTol = units.MmToDrw(Math.Max(userSxM * 1000.0 * 0.45, 700.0));
            var sortedSpks = allSpks
                .Select(s => new { Spk = s, Coord = (s.Pos - originLoc).DotProduct(axisLoc) })
                .OrderBy(x => x.Coord)
                .ToList();

            var strips = new List<(double MeanCoord, List<PlacedFireSprinkler> Items)>();
            foreach (var it in sortedSpks)
            {
                if (strips.Count == 0 || Math.Abs(it.Coord - strips[strips.Count - 1].MeanCoord) > stripTol)
                {
                    strips.Add((it.Coord, new List<PlacedFireSprinkler> { it.Spk }));
                }
                else
                {
                    var cur = strips[strips.Count - 1];
                    cur.Items.Add(it.Spk);
                    strips[strips.Count - 1] = (cur.Items.Average(p => (p.Pos - originLoc).DotProduct(axisLoc)), cur.Items);
                }
            }

            // توزيع الشرائح المتتالية على الصواعد (إما حسب حد الرشاشات MaxSprinklersPerRiser أو توزيع متوازن 100%)
            int stripCursor = 0;
            int remainingTotal = allSpks.Count;
            for (int ri = 0; ri < nR; ri++)
            {
                int targetRiserIdx = orderedRisers[ri].OrigIdx;
                int zonesLeft = nR - ri;

                if (ri == nR - 1)
                {
                    while (stripCursor < strips.Count)
                    {
                        result[targetRiserIdx].AddRange(strips[stripCursor].Items);
                        stripCursor++;
                    }
                    break;
                }

                int targetCount = maxSpksPerRiser > 0
                    ? maxSpksPerRiser
                    : (int)Math.Round((double)remainingTotal / zonesLeft);

                int acc = 0;
                int maxAllowedStripIdx = strips.Count - (zonesLeft - 1);
                while (stripCursor < maxAllowedStripIdx)
                {
                    int nextStripCnt = strips[stripCursor].Items.Count;
                    if (acc > 0)
                    {
                        if (maxSpksPerRiser > 0 && acc + nextStripCnt > maxSpksPerRiser)
                            break;
                        if (maxSpksPerRiser <= 0 && Math.Abs((acc + nextStripCnt) - targetCount) > Math.Abs(acc - targetCount))
                            break;
                    }
                    result[targetRiserIdx].AddRange(strips[stripCursor].Items);
                    acc += nextStripCnt;
                    stripCursor++;
                }

                remainingTotal = Math.Max(0, remainingTotal - acc);
                if (stripCursor > 0 && stripCursor < strips.Count)
                {
                    double divC = (strips[stripCursor - 1].MeanCoord + strips[stripCursor].MeanCoord) * 0.5;
                    dividerCoords.Add(divC);
                }
            }

            return result;
        }

        /// <summary>
        /// يزيح محور الخط الرئيسي أو خط التغذية بعيداً عن أي عمود إنشائي يقع على مساره
        /// </summary>
        private static double NudgeCoordinateAwayFromColumns(
            double targetCoord, double minSpanAlong, double maxSpanAlong,
            Point3d origin, Vector3d runAxis, Vector3d perpAxis,
            List<DetectedArchColumn> columns, DrawingUnitContext units)
        {
            if (columns == null || columns.Count == 0) return targetCoord;
            double clearDrw = units.MmToDrw(320.0);
            double cur = targetCoord;

            for (int iter = 0; iter < 4; iter++)
            {
                bool hit = false;
                double shiftPos = 0.0, shiftNeg = 0.0;
                foreach (var col in columns)
                {
                    double cRun = (col.Center - origin).DotProduct(runAxis);
                    double cHalfRun = units.MmToDrw(Math.Max(col.WidthMm, col.HeightMm) * 0.5) + clearDrw;
                    if (cRun + cHalfRun < minSpanAlong || cRun - cHalfRun > maxSpanAlong) continue;

                    double cPerp = (col.Center - origin).DotProduct(perpAxis);
                    double cHalfPerp = units.MmToDrw(Math.Max(col.WidthMm, col.HeightMm) * 0.5) + clearDrw;
                    if (Math.Abs(cur - cPerp) < cHalfPerp)
                    {
                        hit = true;
                        shiftPos = Math.Max(shiftPos, (cPerp + cHalfPerp + units.MmToDrw(120.0)) - cur);
                        shiftNeg = Math.Max(shiftNeg, cur - (cPerp - cHalfPerp - units.MmToDrw(120.0)));
                    }
                }
                if (!hit) break;
                cur += (shiftPos <= shiftNeg) ? shiftPos : -shiftNeg;
            }
            return cur;
        }

        /// <summary>
        /// محرك الشبكة الشجرية الاحترافي للصالات والمستودعات المفتوحة (مثل 7,000م²):
        /// يخرج خط رئيسي واحد (Feed Main) من الصاعد -> ZCV -> يغذي 1 أو عدة Cross-Mains متوازية بعيداً عن الأعمدة ->
        /// تفريعات عمودية متوازية (بحد أقصى 8 رشاشات لكل جهة = صفر تراكب!) حتى كل رشاش.
        /// </summary>
        private static void DrawOpenZoneMultiCrossMainNetwork(
            Transaction tr, Database db, BlockTableRecord space,
            int rIdx, Point3d riserPt,
            List<PlacedFireSprinkler> zoneSpks,
            List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)> zoneFhcList,
            Vector3d uMain, Vector3d nMain,
            double riserDn, int maxPerBranchSide,
            AutoFireFromArchDialog dlg,
            List<DetectedArchColumn> columns,
            List<List<Point2d>> forbiddenPolys,
            ObjectId fhcBlkId, ObjectId zcvBlkId, Scale3d blkSc3,
            string pipeLayer, LabelCollisionGuard labelGuard, DrawingUnitContext units,
            ref int totalBranchLines, ref int totalCrossFittings, ref int totalSubMainWings,
            ref PlacedFireSprinkler farthestRemote, ref double farthestRemoteDist)
        {
            if (zoneSpks == null || zoneSpks.Count == 0) return;

            double blkScale = units.MmToDrw(1.0);
            double Mm(double mm) => units.MmToDrw(mm);
            double riserOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, riserDn) * blkScale;
            double fhcOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 65.0) * blkScale;
            double riserLw = FireSingleLineWidth(riserDn, blkScale);
            double fhcLw = FireSingleLineWidth(65.0, blkScale);

            Point3d origin = new Point3d(zoneSpks.Average(s => s.Pos.X), zoneSpks.Average(s => s.Pos.Y), 0.0);

            // 1. فرز الرشاشات في صفوف عرضية على طول nMain لحساب عدد الـ Cross-Mains اللازمة بحيث لا يتجاوز أي فرع 8 رشاشات (أو 6 للخطورة العالية)
            double latTol = Mm(Math.Max(dlg.MaxSyM * 1000.0 * 0.45, 700.0));
            var latOrdered = zoneSpks
                .Select(s => new { Spk = s, Lat = (s.Pos - origin).DotProduct(nMain), Run = (s.Pos - origin).DotProduct(uMain) })
                .OrderBy(x => x.Lat)
                .ToList();

            var latRows = new List<(double MeanLat, List<PlacedFireSprinkler> Items)>();
            foreach (var it in latOrdered)
            {
                if (latRows.Count == 0 || Math.Abs(it.Lat - latRows[latRows.Count - 1].MeanLat) > latTol)
                {
                    latRows.Add((it.Lat, new List<PlacedFireSprinkler> { it.Spk }));
                }
                else
                {
                    var cur = latRows[latRows.Count - 1];
                    cur.Items.Add(it.Spk);
                    latRows[latRows.Count - 1] = (cur.Items.Average(p => (p.Pos - origin).DotProduct(nMain)), cur.Items);
                }
            }

            int maxRowsPerCrossMain = Math.Max(2, maxPerBranchSide * 2); // مثلاً 16 رشاشاً (8 يمين + 8 يسار) لكل Cross-Main
            int numMains = Math.Max(1, (int)Math.Ceiling((double)latRows.Count / maxRowsPerCrossMain));

            double minRunAll = latOrdered.Min(x => x.Run);
            double maxRunAll = latOrdered.Max(x => x.Run);
            double riserRun = (riserPt - origin).DotProduct(uMain);
            double riserLat = (riserPt - origin).DotProduct(nMain);

            // توجيه uMain بعيداً عن جهة الصاعد ليبدأ الخط الرئيسي من أقرب طرف للصاعد ويمتد إلى أبعد طرف
            bool startAtMinRun = Math.Abs(riserRun - minRunAll) <= Math.Abs(riserRun - maxRunAll);
            Vector3d uFlow = startAtMinRun ? uMain : -uMain;
            Vector3d nFlow = new Vector3d(-uFlow.Y, uFlow.X, 0.0);

            // إعادة حساب الإحداثيات في إطار (uFlow, nFlow)
            var spkData = zoneSpks.Select(s => new { Spk = s, Run = (s.Pos - origin).DotProduct(uFlow), Lat = (s.Pos - origin).DotProduct(nFlow) }).ToList();
            double minFlowRun = spkData.Min(x => x.Run);
            double maxFlowRun = spkData.Max(x => x.Run);

            // تجميع صفوف nFlow وتوزيعها بالتساوي على numMains من الـ Cross-Mains المتوازية
            var flowLatRows = new List<(double MeanLat, List<PlacedFireSprinkler> Items)>();
            foreach (var it in spkData.OrderBy(x => x.Lat))
            {
                if (flowLatRows.Count == 0 || Math.Abs(it.Lat - flowLatRows[flowLatRows.Count - 1].MeanLat) > latTol)
                    flowLatRows.Add((it.Lat, new List<PlacedFireSprinkler> { it.Spk }));
                else
                {
                    var cur = flowLatRows[flowLatRows.Count - 1];
                    cur.Items.Add(it.Spk);
                    flowLatRows[flowLatRows.Count - 1] = (cur.Items.Average(p => (p.Pos - origin).DotProduct(nFlow)), cur.Items);
                }
            }

            var mainPlans = new List<(double MainLat, List<PlacedFireSprinkler> Spks)>();
            int rowStart = 0;
            for (int m = 0; m < numMains; m++)
            {
                int rowsLeft = flowLatRows.Count - rowStart;
                int mainsLeft = numMains - m;
                int takeRows = (int)Math.Ceiling((double)rowsLeft / mainsLeft);
                var bandSpks = new List<PlacedFireSprinkler>();
                double bMinLat = double.MaxValue, bMaxLat = double.MinValue;
                for (int k = 0; k < takeRows && rowStart < flowLatRows.Count; k++, rowStart++)
                {
                    var rr = flowLatRows[rowStart];
                    bandSpks.AddRange(rr.Items);
                    if (rr.MeanLat < bMinLat) bMinLat = rr.MeanLat;
                    if (rr.MeanLat > bMaxLat) bMaxLat = rr.MeanLat;
                }
                if (bandSpks.Count == 0) continue;

                // وضع محور الـ Cross-Main في المنتصف الهندسي للشريحة (بين صفي الرشاشات الوسطيين حتى لا يصطدم برشاش أو عمود!)
                double midLat = (bMinLat + bMaxLat) * 0.5;
                // إذا كان عدد الصفوف فردياً نزيح قليلاً بـ 450مم ليمر نظيفاً بجانب الرشاشات
                bool hitsRow = flowLatRows.Any(r => Math.Abs(r.MeanLat - midLat) < Mm(260.0));
                if (hitsRow) midLat += Mm(450.0);

                midLat = NudgeCoordinateAwayFromColumns(midLat, minFlowRun, maxFlowRun, origin, uFlow, nFlow, columns, units);
                mainPlans.Add((midLat, bandSpks));
            }
            if (mainPlans.Count == 0) return;

            // ترتيب الـ Cross-Mains من الأقرب للصاعد إلى الأبعد على محور nFlow
            double riserFlowLat = (riserPt - origin).DotProduct(nFlow);
            bool feedFromLowLat = Math.Abs(riserFlowLat - mainPlans.First().MainLat) <= Math.Abs(riserFlowLat - mainPlans.Last().MainLat);
            if (!feedFromLowLat) mainPlans.Reverse();
            Vector3d headerDir = mainPlans.Count >= 2
                ? (mainPlans[1].MainLat >= mainPlans[0].MainLat ? nFlow : -nFlow)
                : (mainPlans[0].MainLat >= riserFlowLat ? nFlow : -nFlow);

            // خط التغذية الرئيسي (Feed Header) يمر عند بداية الزون قبل أول صف رشاشات بـ 700مم بعيداً عن الأعمدة
            double feedRun = minFlowRun - Mm(750.0);
            double minLatAll = mainPlans.Min(mp => mp.MainLat);
            double maxLatAll = mainPlans.Max(mp => mp.MainLat);
            feedRun = NudgeCoordinateAwayFromColumns(feedRun, minLatAll, maxLatAll, origin, nFlow, uFlow, columns, units);

            Point3d firstMainEntry = origin + uFlow * feedRun + nFlow * mainPlans[0].MainLat;

            // توصيل الصاعد -> Pre-ZCV FHC (إن وُجد) -> ZCV -> مدخل خط التغذية الرئيسي
            Point3d preZcvPt = riserPt + (firstMainEntry - riserPt).GetNormal() * Math.Min(Mm(950.0), riserPt.DistanceTo(firstMainEntry) * 0.25);
            if (riserPt.DistanceTo(firstMainEntry) < Mm(1600.0))
                preZcvPt = riserPt + uFlow * Mm(500.0);

            Vector3d feedStepDir = (firstMainEntry - riserPt).Length > Mm(50.0)
                ? (Math.Abs((firstMainEntry - riserPt).DotProduct(uFlow)) >= Math.Abs((firstMainEntry - riserPt).DotProduct(nFlow))
                    ? ((firstMainEntry - riserPt).DotProduct(uFlow) >= 0 ? uFlow : -uFlow)
                    : ((firstMainEntry - riserPt).DotProduct(nFlow) >= 0 ? nFlow : -nFlow))
                : uFlow;
            Vector3d feedStepPerp = new Vector3d(-feedStepDir.Y, feedStepDir.X, 0.0);
            double zcvAngle = Math.Atan2(feedStepDir.Y, feedStepDir.X);

            preZcvPt = riserPt + feedStepDir * Mm(550.0);
            PipeTeeMetrics preM = PipeGeometryBuilder.ComputeTeeMetrics(riserOd, fhcOd);
            Point3d riserStop = zoneFhcList.Count > 0 ? (preZcvPt - feedStepDir * preM.BodyHalfLen) : preZcvPt;
            if (riserPt.DistanceTo(riserStop) > Mm(50.0))
                AppendModonFireSegment(tr, db, space, riserPt, riserStop, riserDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);

            Point3d zcvInStart = preZcvPt;
            if (zoneFhcList.Count > 0)
            {
                var preTeeEnts = new List<Entity>();
                preM = PipeGeometryBuilder.BuildPipeTee90Styled(
                    preTeeEnts, preZcvPt, feedStepDir, feedStepPerp, riserOd, fhcOd, pipeLayer, dlg.DoubleLinePipes, riserLw, fhcLw);
                foreach (var e in preTeeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                Point3d fhcTeeOut = preZcvPt + feedStepPerp * preM.BranchOutletDist;
                Point3d fhcAnchor = preZcvPt + feedStepPerp * Mm(360.0);
                DrawPreZcvFhcCorridorNetwork(
                    tr, db, space, fhcTeeOut, fhcAnchor, feedStepDir, feedStepPerp, zoneFhcList,
                    fhcBlkId, blkSc3, pipeLayer, dlg.PipeElevationMm - 150.0, dlg.DoubleLinePipes, dlg.ShowFhcCoverageCircles,
                    Mm(dlg.FhcCoverageRadiusM * 1000.0), labelGuard, blkScale);
                zcvInStart = preZcvPt + feedStepDir * preM.BodyHalfLen;
            }

            Point3d zcvPt = preZcvPt + feedStepDir * Math.Max(Mm(850.0), preM.BodyHalfLen + Mm(520.0));
            Point3d zcvInlet = zcvPt - feedStepDir * Mm(180.0);
            if ((zcvInlet - zcvInStart).DotProduct(feedStepDir) > Mm(30.0))
                AppendModonFireSegment(tr, db, space, zcvInStart, zcvInlet, riserDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, false, labelGuard, blkScale);

            var zRef = new BlockReference(zcvPt, zcvBlkId)
            {
                Layer = PipeAccessoriesBuilder.FireEqLayer,
                Rotation = zcvAngle,
                ScaleFactors = blkSc3
            };
            space.AppendEntity(zRef); tr.AddNewlyCreatedDBObject(zRef, true);
            PipeAccessoryXDataHelper.Attach(tr, db, zRef, "ZCV", "ZCV", $"ZCV-{rIdx + 1:00} (DN{riserDn:0})", riserDn, 0.0);
            PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, zcvPt - feedStepPerp * Mm(380.0),
                $"ZONE CONTROL VALVE (ZCV-{rIdx + 1:00})\\P{FormatDnAsModonInch(riserDn)} B.S. SCH40", Mm(95.0), 2, labelGuard);

            Point3d zcvOut = zcvPt + feedStepDir * Mm(180.0);

            // توصيل مخرج الـ ZCV إلى نقطة بداية أول Cross-Main بمسار متعامد نظيف (بدون أي تقاطع!)
            if (zcvOut.DistanceTo(firstMainEntry) > Mm(80.0))
            {
                var feedPts = BuildClean2LegOrtho(zcvOut, firstMainEntry, uFlow, nFlow);
                DrawTrimmedPipePolyline(tr, db, space, feedPts, riserDn, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, true, labelGuard, blkScale);
            }

            // رسم كل Cross-Main (1 أو أكثر بالتوازي) + خط الهيدر الرئيسي الرابط بينها عبر مشتركات 90° وكوع أخير نظيف
            int remZoneSpks = zoneSpks.Count;
            Point3d curHeaderPt = firstMainEntry;

            for (int m = 0; m < mainPlans.Count; m++)
            {
                var mp = mainPlans[m];
                bool isLastMain = (m == mainPlans.Count - 1);
                Point3d mainTapPt = origin + uFlow * feedRun + nFlow * mp.MainLat;
                double headerDn = Math.Max(80.0, SprinklerPolygonCalculator.GetNfpaPipeDn(Math.Max(1, remZoneSpks), dlg.HazardName));
                double subMainDn = ResolveFireSubMainDn(mp.Spks.Count, dlg.HazardName, dlg.SubMainMode, headerDn);

                Point3d wingStartPt = mainTapPt;
                if (mainPlans.Count > 1)
                {
                    double hOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, headerDn) * blkScale;
                    double sOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, subMainDn) * blkScale;
                    double hLw = FireSingleLineWidth(headerDn, blkScale);
                    double sLw = FireSingleLineWidth(subMainDn, blkScale);

                    if (!isLastMain)
                    {
                        PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(hOd, sOd);
                        Point3d hInEnd = mainTapPt - headerDir * tm.BodyHalfLen;
                        if (m > 0 && (hInEnd - curHeaderPt).DotProduct(headerDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curHeaderPt, hInEnd, headerDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, blkScale);

                        var teeEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90Styled(teeEnts, mainTapPt, headerDir, uFlow, hOd, sOd, pipeLayer, dlg.DoubleLinePipes, hLw, sLw);
                        foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        curHeaderPt = mainTapPt + headerDir * tm.BodyHalfLen;
                        wingStartPt = mainTapPt + uFlow * tm.BranchOutletDist;
                    }
                    else
                    {
                        double rc = Math.Max(sOd * 1.5, Mm(75.0));
                        double avail = Math.Max(Mm(60.0), (mainTapPt - curHeaderPt).DotProduct(headerDir));
                        double trim = Math.Min(rc, Math.Max(sOd * 0.65, avail * 0.40));
                        Point3d eT1 = mainTapPt - headerDir * trim;
                        Point3d eT2 = mainTapPt + uFlow * trim;

                        if ((eT1 - curHeaderPt).DotProduct(headerDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curHeaderPt, eT1, headerDn, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, blkScale);

                        var elbEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(elbEnts, headerDir, uFlow, eT1, eT2, sOd, trim, PipeMaterial.SteelFire, pipeLayer, dlg.DoubleLinePipes, sLw);
                        foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        wingStartPt = eT2;
                    }
                    totalSubMainWings++;
                }

                // بناء محطات الفروع المشتركة على هذا الـ Cross-Main (كل فرع <= 8 رشاشات بدون أي تراكب!)
                Point3d mainAxisOrigin = origin + nFlow * mp.MainLat;
                var stations = BuildMainCrossMainStations(
                    mp.Spks, null, mainAxisOrigin, uFlow, nFlow,
                    dlg.MaxSxM, dlg.MaxSyM, dlg.HazardName, forbiddenPolys, units)
                    .OrderBy(st => st.TapS)
                    .ToList();

                DrawEngineeredFireCrossMainWing(
                    tr, db, space, wingStartPt, mainAxisOrigin, uFlow, nFlow, +1,
                    stations, dlg.HazardName, dlg.SubMainMode, subMainDn, forbiddenPolys,
                    pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes, labelGuard, units,
                    ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                    ref farthestRemote, ref farthestRemoteDist);

                remZoneSpks = Math.Max(1, remZoneSpks - mp.Spks.Count);
            }
        }

        private static double FireSingleLineWidth(double dnMm, double blkScale) =>
            (dnMm >= 65.0 ? 40.0 : 22.0) * blkScale;

        /// <summary>
        /// يحدد محور الطرقة الرئيسي بدقة 100% بمحاذاة زاوية المبنى الحقيقية عبر MinAreaRect (يدعم المباني المائلة 1°–180°!)
        /// </summary>
        private static void ComputeCorridorSpineFrameAligned(
            Point3d riserPt, List<DetectedArchSpace> corridors, List<DetectedArchSpace> rooms,
            double dominantAngleRad, DrawingUnitContext units,
            out DetectedArchSpace primaryCorr, out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine)
        {
            primaryCorr = null;
            if (corridors != null && corridors.Count > 0)
            {
                primaryCorr = corridors.OrderBy(c => c.Centroid.DistanceTo(riserPt)).First();
                if (primaryCorr.Polygon != null && primaryCorr.Polygon.Count >= 3)
                {
                    var agPts = primaryCorr.Polygon.Select(p => new HvacDuctPlugin.ArchCore.AgPt(p.X, p.Y)).ToList();
                    HvacDuctPlugin.ArchCore.AgRect mr = HvacDuctPlugin.ArchCore.AgGeom.MinAreaRect(agPts);
                    double ang = mr.AngleRad;
                    Vector3d dir = new Vector3d(Math.Cos(ang), Math.Sin(ang), 0.0);
                    // إذا كان طول الضلع الأصغر موازياً للزاوية ندور 90° ليصبح uSpine دائماً على طول الممر!
                    if (Math.Abs(dir.X) < 1e-4 && Math.Abs(dir.Y) < 1e-4) dir = Vector3d.XAxis;
                    uSpine = dir.GetNormal();
                    if (uSpine.X < -0.05 || (Math.Abs(uSpine.X) <= 0.05 && uSpine.Y < 0.0))
                        uSpine = -uSpine;
                    nSpine = new Vector3d(-uSpine.Y, uSpine.X, 0.0);

                    // إسقاط نقطة الصاعد على منتصف عرض الطرقة وتثبيتها داخل حدودها الآمنة
                    Point3d ctr = primaryCorr.Centroid;
                    Vector3d spineDir = uSpine;
                    double minS = primaryCorr.Polygon.Min(p => (new Point3d(p.X, p.Y, 0.0) - ctr).DotProduct(spineDir));
                    double maxS = primaryCorr.Polygon.Max(p => (new Point3d(p.X, p.Y, 0.0) - ctr).DotProduct(spineDir));
                    double margin = Math.Min(units.MmToDrw(400.0), (maxS - minS) * 0.25);
                    double riserS = (riserPt - ctr).DotProduct(uSpine);
                    double clampedS = Math.Max(minS + margin, Math.Min(maxS - margin, riserS));
                    spineAnchor = ctr + uSpine * clampedS;
                    return;
                }
            }

            // بديل عند عدم وجود طرقة: استخدام زاوية المبنى السائدة (DominantAngleRad)
            double a = Math.Abs(dominantAngleRad) > (1.0 * Math.PI / 180.0) ? dominantAngleRad : 0.0;
            Vector3d ax1 = new Vector3d(Math.Cos(a), Math.Sin(a), 0.0);
            Vector3d ax2 = new Vector3d(-ax1.Y, ax1.X, 0.0);
            double span1 = rooms != null && rooms.Count > 0
                ? rooms.Max(r => (r.Centroid - riserPt).DotProduct(ax1)) - rooms.Min(r => (r.Centroid - riserPt).DotProduct(ax1))
                : 10000.0;
            double span2 = rooms != null && rooms.Count > 0
                ? rooms.Max(r => (r.Centroid - riserPt).DotProduct(ax2)) - rooms.Min(r => (r.Centroid - riserPt).DotProduct(ax2))
                : 10000.0;

            uSpine = span1 >= span2 ? ax1 : ax2;
            nSpine = new Vector3d(-uSpine.Y, uSpine.X, 0.0);
            spineAnchor = riserPt;
        }

        // الاحتفاظ بالتوقيع القديم للتوافق مع ExecuteAutoHvacFromArch
        private static void ComputeCorridorSpineFrame(
            Point3d riserPt, List<DetectedArchSpace> corridors, List<DetectedArchSpace> rooms,
            out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine)
        {
            ComputeCorridorSpineFrameAligned(riserPt, corridors, rooms, 0.0, new DrawingUnitContext(), out _, out spineAnchor, out uSpine, out nSpine);
        }

        private static string FormatFireSubMainModeLabel(FireSubMainDiameterMode mode)
        {
            if (mode == FireSubMainDiameterMode.Fixed3InchDn80) return "3\" (DN80) Cross/Sub-Main";
            if (mode == FireSubMainDiameterMode.Fixed2_5InchDn65) return "2.5\" (DN65) Cross/Sub-Main";
            return "Auto NFPA 13 Schedule";
        }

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

        /// <summary>
        /// يكتشف الطرقات الثانوية (أجنحة L / T) ليخصص لكل طرقة ثانوية Sub-Main مستقل (3" / 2.5") بدل سحب فروع طويلة!
        /// </summary>
        private static List<FireSecondaryWingPlan> ExtractSecondaryCorridorWings(
            DetectedArchSpace primaryCorr,
            List<DetectedArchSpace> corridors,
            List<PlacedFireSprinkler> allSpks,
            Point3d spineAnchor, Vector3d uSpine, Vector3d nSpine,
            DrawingUnitContext units,
            out List<PlacedFireSprinkler> remainingPrimarySpks)
        {
            var wings = new List<FireSecondaryWingPlan>();
            remainingPrimarySpks = new List<PlacedFireSprinkler>(allSpks);
            if (corridors == null || corridors.Count < 2) return wings;

            double minWingLenDrw = units.MmToDrw(3500.0);
            double minLatOffDrw = units.MmToDrw(2200.0);
            double assignRadiusDrw = units.MmToDrw(6500.0);

            foreach (var sec in corridors)
            {
                if (sec == primaryCorr || sec.Polygon == null || sec.Polygon.Count < 3) continue;
                var mr = HvacDuctPlugin.ArchCore.AgGeom.MinAreaRect(sec.Polygon.Select(p => new HvacDuctPlugin.ArchCore.AgPt(p.X, p.Y)).ToList());
                if (mr.Length < minWingLenDrw) continue;

                double latC = (sec.Centroid - spineAnchor).DotProduct(nSpine);
                if (Math.Abs(latC) < minLatOffDrw) continue;

                Vector3d secDir = new Vector3d(Math.Cos(mr.AngleRad), Math.Sin(mr.AngleRad), 0.0).GetNormal();
                // توجيه محور الطرقة الثانوية بعيداً عن الطرقة الرئيسية
                Point3d nearOnPrimary = spineAnchor + uSpine * ((sec.Centroid - spineAnchor).DotProduct(uSpine));
                if ((sec.Centroid - nearOnPrimary).DotProduct(secDir) < 0.0)
                    secDir = -secDir;
                Vector3d secNorm = new Vector3d(-secDir.Y, secDir.X, 0.0);

                var members = remainingPrimarySpks.Where(sp =>
                {
                    double dSec = SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(sp.Pos.X, sp.Pos.Y), sec.Polygon);
                    bool inSec = SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(sp.Pos.X, sp.Pos.Y), sec.Polygon);
                    double dPri = primaryCorr != null
                        ? SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(sp.Pos.X, sp.Pos.Y), primaryCorr.Polygon)
                        : Math.Abs(sp.Lat);
                    return inSec || (dSec <= assignRadiusDrw && dSec < dPri * 0.92);
                }).ToList();

                if (members.Count >= 4)
                {
                    double tapS = (sec.Centroid - spineAnchor).DotProduct(uSpine);
                    Point3d entryPt = spineAnchor + uSpine * tapS;
                    var wing = new FireSecondaryWingPlan
                    {
                        Corridor = sec,
                        EntryOnPrimary = entryPt,
                        TapS = tapS,
                        SideSign = latC >= 0.0 ? 1 : -1,
                        AxisOrigin = sec.Centroid,
                        AxisDir = secDir,
                        AxisNormal = secNorm,
                        Sprinklers = members
                    };
                    wings.Add(wing);
                    var mSet = new HashSet<PlacedFireSprinkler>(members);
                    remainingPrimarySpks.RemoveAll(x => mSet.Contains(x));
                }
            }

            return wings;
        }

        /// <summary>
        /// يجمّع الرشاشات على جانبي الخط الرئيسي في خطوط فروع NFPA 13 مشتركة ومرتبة (Shared Branch Lines)
        /// ويدمج الفروع المتقابلة المتراصفة (<= 350مم) في مشترك رباعي 4-Way Cross بدون أي خطوط منفردة لكل غرفة!
        /// </summary>
        private static List<FireMainStation> BuildMainCrossMainStations(
            List<PlacedFireSprinkler> spks,
            List<FireSecondaryWingPlan> secWings,
            Point3d axisOrigin, Vector3d uAxis, Vector3d nAxis,
            double userSxM, double userSyM, string defaultHazard,
            List<List<Point2d>> forbiddenPolys,
            DrawingUnitContext units)
        {
            var stations = new List<FireMainStation>();
            double corridorCenterTol = units.MmToDrw(420.0);
            double bandTol = units.MmToDrw(Math.Min(Math.Max(userSxM * 1000.0 * 0.45, 750.0), 1450.0));
            double maxGapAlongBranch = units.MmToDrw(Math.Max(userSyM * 1000.0 * 2.25, 7600.0));
            double crossMergeTol = units.MmToDrw(380.0);

            // إعادة حساب (S, Lat) بالنسبة للمحور النشط (سواء الرئيسي أو Sub-Main)
            var posSpks = new List<PlacedFireSprinkler>();
            var negSpks = new List<PlacedFireSprinkler>();
            var onAxisSpks = new List<PlacedFireSprinkler>();

            foreach (var sp in spks)
            {
                sp.S = (sp.Pos - axisOrigin).DotProduct(uAxis);
                sp.Lat = (sp.Pos - axisOrigin).DotProduct(nAxis);
                sp.SideSign = sp.Lat >= 0.0 ? 1 : -1;

                if (Math.Abs(sp.Lat) <= corridorCenterTol)
                    onAxisSpks.Add(sp);
                else if (sp.Lat > 0.0)
                    posSpks.Add(sp);
                else
                    negSpks.Add(sp);
            }

            List<FireBranchLinePlan> GroupSideIntoBranches(List<PlacedFireSprinkler> sideList, int sideSign)
            {
                var branches = new List<FireBranchLinePlan>();
                if (sideList.Count == 0) return branches;

                var ordered = sideList.OrderBy(x => x.S).ToList();
                var rawBands = new List<List<PlacedFireSprinkler>>();
                double bandMeanS = 0.0;

                foreach (var sp in ordered)
                {
                    if (rawBands.Count == 0 || Math.Abs(sp.S - bandMeanS) > bandTol)
                    {
                        rawBands.Add(new List<PlacedFireSprinkler> { sp });
                        bandMeanS = sp.S;
                    }
                    else
                    {
                        var cur = rawBands[rawBands.Count - 1];
                        cur.Add(sp);
                        bandMeanS = cur.Average(x => x.S);
                    }
                }

                // تقسيم أي شريحة تتجاوز حد NFPA 13 للفرع (8 رشاشات، أو 6 للخطورة العالية) أو يعترضها سلم/منور/غرفة كهرباء!
                foreach (var band in rawBands)
                {
                    var byDepth = band.OrderBy(x => Math.Abs(x.Lat)).ToList();
                    var curChunk = new List<PlacedFireSprinkler>();

                    foreach (var sp in byDepth)
                    {
                        bool isExtra = string.Equals(sp.HazardName, "Extra Hazard", StringComparison.OrdinalIgnoreCase);
                        int maxPerBranch = isExtra ? 6 : 8;
                        bool mustSplit = false;

                        if (curChunk.Count >= maxPerBranch)
                        {
                            mustSplit = true;
                        }
                        else if (curChunk.Count > 0)
                        {
                            var prev = curChunk[curChunk.Count - 1];
                            if (Math.Abs(sp.Lat - prev.Lat) > maxGapAlongBranch ||
                                SegmentCrossesForbidden(prev.Pos, sp.Pos, forbiddenPolys))
                            {
                                mustSplit = true;
                            }
                        }

                        if (mustSplit && curChunk.Count > 0)
                        {
                            branches.Add(FinalizeBranchPlan(curChunk, sideSign, defaultHazard));
                            curChunk = new List<PlacedFireSprinkler>();
                        }
                        curChunk.Add(sp);
                    }

                    if (curChunk.Count > 0)
                        branches.Add(FinalizeBranchPlan(curChunk, sideSign, defaultHazard));
                }

                return branches;
            }

            var posBranches = GroupSideIntoBranches(posSpks, +1);
            var negBranches = GroupSideIntoBranches(negSpks, -1);

            // دمج أي فرعين متقابلين (+n و -n) على نفس المحطة (<= 380مم) في مشترك رباعي 4-Way Cross واحد!
            var usedNeg = new HashSet<int>();
            foreach (var pb in posBranches)
            {
                int bestNeg = -1;
                double bestDiff = crossMergeTol + 1.0;
                for (int j = 0; j < negBranches.Count; j++)
                {
                    if (usedNeg.Contains(j)) continue;
                    double diff = Math.Abs(pb.BranchS - negBranches[j].BranchS);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        bestNeg = j;
                    }
                }

                if (bestNeg >= 0)
                {
                    usedNeg.Add(bestNeg);
                    var nb = negBranches[bestNeg];
                    double sharedS = (pb.BranchS + nb.BranchS) * 0.5;
                    pb.BranchS = sharedS;
                    nb.BranchS = sharedS;
                    stations.Add(new FireMainStation
                    {
                        Kind = FireMainStationKind.OppositeCross90,
                        TapS = sharedS,
                        PosBranch = pb,
                        NegBranch = nb
                    });
                }
                else
                {
                    stations.Add(new FireMainStation
                    {
                        Kind = FireMainStationKind.SingleBranchTee,
                        TapS = pb.BranchS,
                        PosBranch = pb
                    });
                }
            }

            for (int j = 0; j < negBranches.Count; j++)
            {
                if (usedNeg.Contains(j)) continue;
                var nb = negBranches[j];
                stations.Add(new FireMainStation
                {
                    Kind = FireMainStationKind.SingleBranchTee,
                    TapS = nb.BranchS,
                    NegBranch = nb
                });
            }

            // إضافة رشاشات منتصف الطرقة كمحطات تغذية مباشرة قصيرة
            foreach (var csp in onAxisSpks)
            {
                stations.Add(new FireMainStation
                {
                    Kind = FireMainStationKind.CorridorSprinklerSprig,
                    TapS = csp.S,
                    CorridorSpk = csp
                });
            }

            // إضافة أجنحة الطرقات الثانوية (Sub-Mains 3")
            if (secWings != null)
            {
                foreach (var sw in secWings)
                {
                    stations.Add(new FireMainStation
                    {
                        Kind = FireMainStationKind.SecondarySubMainTee,
                        TapS = sw.TapS,
                        SecWing = sw
                    });
                }
            }

            return stations;
        }

        private static FireBranchLinePlan FinalizeBranchPlan(List<PlacedFireSprinkler> items, int sideSign, string defaultHazard)
        {
            string haz = items.Any(x => x.HazardName == "Extra Hazard") ? "Extra Hazard" : defaultHazard;
            double medianS = items.OrderBy(x => x.S).ElementAt(items.Count / 2).S;
            double reqDn = SprinklerPolygonCalculator.GetNfpaPipeDn(items.Count, haz);
            return new FireBranchLinePlan
            {
                BranchS = medianS,
                SideSign = sideSign,
                HazardName = haz,
                Sprinklers = items,
                RequiredDn = reqDn
            };
        }

        /// <summary>
        /// يرسم جناح Cross-Main / Sub-Main واحد رتيب بدون أي تراكب بين الكيعان والمشتركات والمساليب
        /// مع قص دقيق عند كل حافة فيتنج وتوحيد كامل لسماكات الخطوط في Single-Line وDouble-Line!
        /// </summary>
        private static void DrawEngineeredFireCrossMainWing(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d wingStartPt, Point3d spineAnchor, Vector3d uSpine, Vector3d nSpine, int wingDirSign,
            List<FireMainStation> stations,
            string hazardName, FireSubMainDiameterMode subMainMode, double feedMainDn,
            List<List<Point2d>> forbiddenPolys,
            string pipeLayer, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard,
            DrawingUnitContext units,
            ref int totalBranchLines, ref int totalCrossFittings, ref int totalSubMainWings,
            ref PlacedFireSprinkler farthestRemote, ref double farthestRemoteDist)
        {
            if (stations == null || stations.Count == 0) return;

            double blkScale = units.MmToDrw(1.0);
            double Mm(double mm) => units.MmToDrw(mm);
            Vector3d runDir = uSpine * wingDirSign;
            double startS = (wingStartPt - spineAnchor).DotProduct(uSpine);

            // ضبط التباعد الآمن بين المحطات بحيث لا يتداخل أي مشترك أو مسلوب مع التالي أبداً!
            double minClearStep = Mm(380.0);
            double prevS = startS;
            for (int i = 0; i < stations.Count; i++)
            {
                var st = stations[i];
                double minDelta = i == 0 ? Mm(180.0) : minClearStep;
                if (wingDirSign > 0)
                {
                    if (st.TapS < prevS + minDelta) st.TapS = prevS + minDelta;
                }
                else
                {
                    if (st.TapS > prevS - minDelta) st.TapS = prevS - minDelta;
                }
                prevS = st.TapS;
            }

            Point3d curMainPt = wingStartPt;
            int remSpks = stations.Sum(x => x.TotalSpks);
            double prevMainDn = ResolveFireSubMainDn(remSpks, hazardName, subMainMode, feedMainDn);

            for (int i = 0; i < stations.Count; i++)
            {
                var st = stations[i];
                bool isLast = (i == stations.Count - 1);
                double curMainDn = ResolveFireSubMainDn(remSpks, hazardName, subMainMode, feedMainDn);
                double curMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curMainDn) * blkScale;
                double curMainLw = FireSingleLineWidth(curMainDn, blkScale);

                Point3d tapPt = spineAnchor + uSpine * st.TapS;

                // 1. مسلوب متماثل نظيف فقط عند انخفاض قطر الرئيسي ووجود مسافة كافية قبل المحطة
                if (Math.Abs(prevMainDn - curMainDn) >= 5.0)
                {
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevMainDn) * blkScale;
                    double redLen = Math.Max(Mm(140.0), Math.Abs(prevOd - curMainOd) * 2.4);
                    double distAvail = (tapPt - curMainPt).DotProduct(runDir);
                    if (distAvail > redLen + Mm(180.0))
                    {
                        Point3d pRedStart = curMainPt + runDir * Mm(40.0);
                        Point3d pRedEnd = pRedStart + runDir * redLen;
                        if (curMainPt.DistanceTo(pRedStart) > Mm(15.0))
                            AppendModonFireSegment(tr, db, space, curMainPt, pRedStart, prevMainDn, elvMm, doubleLine, false, labelGuard, blkScale);

                        var redEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducerStyled(
                            redEnts, pRedStart, pRedEnd, runDir, prevOd, curMainOd, pipeLayer, doubleLine,
                            FireSingleLineWidth(prevMainDn, blkScale), curMainLw);
                        foreach (var e in redEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                        curMainPt = pRedEnd;
                    }
                }

                // 2. تنفيذ المحطة حسب نوعها (Cross 4-Way / Single Branch Tee / Secondary Sub-Main / Corridor Sprig)
                if (st.Kind == FireMainStationKind.OppositeCross90 && st.PosBranch != null && st.NegBranch != null)
                {
                    double dnPos = Math.Min(curMainDn, st.PosBranch.RequiredDn);
                    double dnNeg = Math.Min(curMainDn, st.NegBranch.RequiredDn);
                    double odPos = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnPos) * blkScale;
                    double odNeg = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnNeg) * blkScale;
                    double lwPos = FireSingleLineWidth(dnPos, blkScale);
                    double lwNeg = FireSingleLineWidth(dnNeg, blkScale);

                    PipeCrossMetrics cm = PipeGeometryBuilder.ComputeCrossMetrics(curMainOd, odPos, odNeg);
                    Point3d mainInEnd = tapPt - runDir * cm.BodyHalfLen;
                    if ((mainInEnd - curMainPt).DotProduct(runDir) > Mm(20.0))
                        AppendPipeWithGuardedTag(tr, db, space, curMainPt, mainInEnd, curMainDn, elvMm, doubleLine, labelGuard, blkScale);

                    if (!isLast)
                    {
                        var crossEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeCross90Styled(
                            crossEnts, tapPt, runDir, nSpine, curMainOd, odPos, odNeg, pipeLayer, doubleLine, curMainLw, lwPos, lwNeg);
                        foreach (var e in crossEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                        totalCrossFittings++;
                        curMainPt = tapPt + runDir * cm.BodyHalfLen;
                    }
                    else
                    {
                        // عند نهاية الخط مع فرعين متقابلين: مشترك Bullhead Tee نظيف (رئيسي عرضي + دخول من الخلف — بدون طرف مفتوح!)
                        double headOd = Math.Max(odPos, odNeg);
                        var bullEnts = new List<Entity>();
                        PipeTeeMetrics bm = PipeGeometryBuilder.BuildPipeTee90Styled(
                            bullEnts, tapPt, nSpine, -runDir, headOd, curMainOd, pipeLayer, doubleLine,
                            Math.Max(lwPos, lwNeg), curMainLw);
                        foreach (var e in bullEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d bullIn = tapPt - runDir * bm.BranchOutletDist;
                        if ((bullIn - mainInEnd).DotProduct(runDir) > Mm(10.0))
                            AppendModonFireSegment(tr, db, space, mainInEnd, bullIn, curMainDn, elvMm, doubleLine, false, labelGuard, blkScale);
                        cm.OutletDistPos = bm.BodyHalfLen;
                        cm.OutletDistNeg = bm.BodyHalfLen;
                        curMainPt = tapPt;
                    }

                    DrawSharedNfpaBranchLine(
                        tr, db, space, tapPt + nSpine * cm.OutletDistPos, tapPt, nSpine, uSpine,
                        st.PosBranch, dnPos, pipeLayer, elvMm, doubleLine, labelGuard, units,
                        wingStartPt, ref farthestRemote, ref farthestRemoteDist);
                    DrawSharedNfpaBranchLine(
                        tr, db, space, tapPt - nSpine * cm.OutletDistNeg, tapPt, -nSpine, uSpine,
                        st.NegBranch, dnNeg, pipeLayer, elvMm, doubleLine, labelGuard, units,
                        wingStartPt, ref farthestRemote, ref farthestRemoteDist);
                    totalBranchLines += 2;
                }
                else if (st.Kind == FireMainStationKind.SingleBranchTee && (st.PosBranch != null || st.NegBranch != null))
                {
                    FireBranchLinePlan br = st.PosBranch ?? st.NegBranch;
                    Vector3d bDir = nSpine * br.SideSign;
                    double brDn = Math.Min(curMainDn, br.RequiredDn);
                    double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, brDn) * blkScale;
                    double brLw = FireSingleLineWidth(brDn, blkScale);

                    Point3d brStartPt;
                    if (!isLast)
                    {
                        PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curMainOd, brOd);
                        Point3d inEnd = tapPt - runDir * tm.BodyHalfLen;
                        if ((inEnd - curMainPt).DotProduct(runDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curMainPt, inEnd, curMainDn, elvMm, doubleLine, labelGuard, blkScale);

                        var teeEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90Styled(
                            teeEnts, tapPt, runDir, bDir, curMainOd, brOd, pipeLayer, doubleLine, curMainLw, brLw);
                        foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        curMainPt = tapPt + runDir * tm.BodyHalfLen;
                        brStartPt = tapPt + bDir * tm.BranchOutletDist;
                    }
                    else
                    {
                        // آخر محطة في الجناح: كوع 90° مقوس نظيف + مسلوب إن اختلف القطر!
                        double firstLat = Math.Abs(br.Sprinklers[0].Lat);
                        double rc = Math.Max(curMainOd * 1.5, Mm(75.0));
                        double availRun = Math.Max(Mm(60.0), (tapPt - curMainPt).DotProduct(runDir));
                        double trim = Math.Min(rc, Math.Min(availRun * 0.45, Math.Max(curMainOd * 0.65, firstLat * 0.35)));
                        Point3d t1 = tapPt - runDir * trim;
                        Point3d t2 = tapPt + bDir * trim;

                        if ((t1 - curMainPt).DotProduct(runDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curMainPt, t1, curMainDn, elvMm, doubleLine, labelGuard, blkScale);

                        var elbEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(
                            elbEnts, runDir, bDir, t1, t2, curMainOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, curMainLw);
                        foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        brStartPt = t2;
                        if (Math.Abs(curMainDn - brDn) >= 5.0 && firstLat > trim + Mm(280.0))
                        {
                            double redLen = Math.Max(Mm(130.0), Math.Abs(curMainOd - brOd) * 2.2);
                            Point3d rEnd = t2 + bDir * redLen;
                            var rEnts = new List<Entity>();
                            PipeGeometryBuilder.BuildPipeReducerStyled(
                                rEnts, t2, rEnd, bDir, curMainOd, brOd, pipeLayer, doubleLine, curMainLw, brLw);
                            foreach (var e in rEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                            brStartPt = rEnd;
                        }
                        curMainPt = tapPt;
                    }

                    DrawSharedNfpaBranchLine(
                        tr, db, space, brStartPt, tapPt, bDir, uSpine,
                        br, brDn, pipeLayer, elvMm, doubleLine, labelGuard, units,
                        wingStartPt, ref farthestRemote, ref farthestRemoteDist);
                    totalBranchLines++;
                }
                else if (st.Kind == FireMainStationKind.SecondarySubMainTee && st.SecWing != null)
                {
                    // جناح طرقة ثانوية (Sub-Main 3" / 2.5") يتفرع بمشترك Tee واحد ويغذي كامل الطرقة الثانوية!
                    var sw = st.SecWing;
                    Vector3d bDir = nSpine * sw.SideSign;
                    double subDn = ResolveFireSubMainDn(sw.Sprinklers.Count, hazardName, subMainMode, curMainDn);
                    double subOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, subDn) * blkScale;
                    double subLw = FireSingleLineWidth(subDn, blkScale);

                    Point3d subEntryStart;
                    if (!isLast)
                    {
                        PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curMainOd, subOd);
                        Point3d inEnd = tapPt - runDir * tm.BodyHalfLen;
                        if ((inEnd - curMainPt).DotProduct(runDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curMainPt, inEnd, curMainDn, elvMm, doubleLine, labelGuard, blkScale);

                        var teeEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90Styled(
                            teeEnts, tapPt, runDir, bDir, curMainOd, subOd, pipeLayer, doubleLine, curMainLw, subLw);
                        foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        curMainPt = tapPt + runDir * tm.BodyHalfLen;
                        subEntryStart = tapPt + bDir * tm.BranchOutletDist;
                    }
                    else
                    {
                        double rc = Math.Max(curMainOd * 1.5, Mm(75.0));
                        double trim = Math.Min(rc, Math.Max(curMainOd * 0.65, (tapPt - curMainPt).DotProduct(runDir) * 0.45));
                        Point3d t1 = tapPt - runDir * trim;
                        Point3d t2 = tapPt + bDir * trim;
                        if ((t1 - curMainPt).DotProduct(runDir) > Mm(20.0))
                            AppendPipeWithGuardedTag(tr, db, space, curMainPt, t1, curMainDn, elvMm, doubleLine, labelGuard, blkScale);

                        var elbEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(
                            elbEnts, runDir, bDir, t1, t2, curMainOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, curMainLw);
                        foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        curMainPt = tapPt;
                        subEntryStart = t2;
                    }

                    // توصيل نظيف من مخرج المشترك إلى محور الطرقة الثانوية ثم تشغيل نفس محرك الفروع على الطرقة الثانوية!
                    Point3d secStartOnAxis = sw.AxisOrigin + sw.AxisDir * sw.Sprinklers.Min(x => (x.Pos - sw.AxisOrigin).DotProduct(sw.AxisDir));
                    if (subEntryStart.DistanceTo(secStartOnAxis) > Mm(80.0))
                    {
                        var connPts = BuildClean2LegOrtho(subEntryStart, secStartOnAxis, bDir, sw.AxisDir);
                        DrawTrimmedPipePolyline(tr, db, space, connPts, subDn, pipeLayer, elvMm, doubleLine, true, labelGuard, blkScale);
                    }

                    var secStations = BuildMainCrossMainStations(
                        sw.Sprinklers, null, secStartOnAxis, sw.AxisDir, sw.AxisNormal,
                        3.4, 3.4, hazardName, forbiddenPolys, units)
                        .OrderBy(x => x.TapS).ToList();

                    totalSubMainWings++;
                    DrawEngineeredFireCrossMainWing(
                        tr, db, space, secStartOnAxis, secStartOnAxis, sw.AxisDir, sw.AxisNormal, +1,
                        secStations, hazardName, subMainMode, subDn, forbiddenPolys,
                        pipeLayer, elvMm, doubleLine, labelGuard, units,
                        ref totalBranchLines, ref totalCrossFittings, ref totalSubMainWings,
                        ref farthestRemote, ref farthestRemoteDist);
                }
                else if (st.Kind == FireMainStationKind.CorridorSprinklerSprig && st.CorridorSpk != null)
                {
                    // رشاش يقع مباشرة داخل الطرقة على محور الخط الرئيسي (وصلة قصيرة مباشرة Ø1" بدون تفريع طويل!)
                    var csp = st.CorridorSpk;
                    if ((tapPt - curMainPt).DotProduct(runDir) > Mm(20.0))
                        AppendPipeWithGuardedTag(tr, db, space, curMainPt, tapPt, curMainDn, elvMm, doubleLine, labelGuard, blkScale);
                    curMainPt = tapPt;

                    if (tapPt.DistanceTo(csp.Pos) > Mm(65.0))
                        AppendModonFireSegment(tr, db, space, tapPt, csp.Pos, 25.0, elvMm, doubleLine, false, labelGuard, blkScale);

                    double dRem = csp.Pos.DistanceTo(wingStartPt);
                    if (dRem > farthestRemoteDist) { farthestRemoteDist = dRem; farthestRemote = csp; }
                }

                prevMainDn = curMainDn;
                remSpks = Math.Max(1, remSpks - st.TotalSpks);
            }
        }

        /// <summary>
        /// يرسم خط فرع رشاشات مشترك واحد (NFPA 13 Branch Line) عمودي على الخط الرئيسي مع:
        /// - تدرج أقطار NFPA 13 مع مساليب متماثلة في منتصف المسافة بين الرشاشات (بدون تداخل مع رمز الرشاش!)
        /// - وصلات Arm-off قصيرة Ø1" فقط لأي رشاش مزاح جانبياً عن خط الفرع بسبب عمود أو جدار غرفة
        /// </summary>
        private static void DrawSharedNfpaBranchLine(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d branchStartPt, Point3d mainAxisTap, Vector3d branchDir, Vector3d mainAxisDir,
            FireBranchLinePlan plan, double startDn,
            string pipeLayer, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard,
            DrawingUnitContext units,
            Point3d wingOriginForRemote,
            ref PlacedFireSprinkler farthestRemote, ref double farthestRemoteDist)
        {
            if (plan == null || plan.Sprinklers.Count == 0) return;

            double blkScale = units.MmToDrw(1.0);
            double Mm(double mm) => units.MmToDrw(mm);
            var spks = plan.Sprinklers;
            int totalCount = spks.Count;

            Point3d curPt = branchStartPt;
            double curDn = startDn;
            int rem = totalCount;

            for (int k = 0; k < totalCount; k++)
            {
                var sp = spks[k];
                bool isLast = (k == totalCount - 1);
                double nextDn = Math.Min(curDn, SprinklerPolygonCalculator.GetNfpaPipeDn(rem, plan.HazardName));

                // نقطة الإسقاط العمودي للرشاش على محور خط الفرع المستقيم
                double distAlong = (sp.Pos - mainAxisTap).DotProduct(branchDir);
                Point3d projPt = mainAxisTap + branchDir * Math.Max(distAlong, (branchStartPt - mainAxisTap).DotProduct(branchDir));
                double sideShift = sp.Pos.DistanceTo(projPt);

                // مسلوب متماثل نظيف في منتصف المسافة بين الرشاش السابق والرشاش الحالي عند انخفاض القطر
                if (k > 0 && Math.Abs(curDn - nextDn) >= 5.0)
                {
                    double odPrev = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curDn) * blkScale;
                    double odNext = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, nextDn) * blkScale;
                    double spkClear = Math.Max(odPrev * 0.75, Mm(90.0));
                    double redLen = Math.Max(Mm(100.0), Math.Abs(odPrev - odNext) * 2.2);
                    double segAvail = (projPt - curPt).DotProduct(branchDir);

                    if (segAvail > spkClear + redLen + Mm(90.0))
                    {
                        Point3d rStart = curPt + branchDir * spkClear;
                        Point3d rEnd = rStart + branchDir * redLen;
                        AppendModonFireSegment(tr, db, space, curPt, rStart, curDn, elvMm, doubleLine, false, labelGuard, blkScale);

                        var rEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducerStyled(
                            rEnts, rStart, rEnd, branchDir, odPrev, odNext, pipeLayer, doubleLine,
                            FireSingleLineWidth(curDn, blkScale), FireSingleLineWidth(nextDn, blkScale));
                        foreach (var e in rEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                        curPt = rEnd;
                    }
                    curDn = nextDn;
                }
                else
                {
                    curDn = nextDn;
                }

                // توصيل على محور الفرع حتى الرشاش الحالي
                if (sideShift <= Mm(75.0))
                {
                    // الرشاش واقع مباشرة على محور خط الفرع المستقيم
                    if ((projPt - curPt).DotProduct(branchDir) > Mm(25.0))
                        AppendModonFireSegment(tr, db, space, curPt, projPt, curDn, elvMm, doubleLine, addInchLabel: true, labelGuard: labelGuard, blkScale: blkScale);
                    curPt = projPt;
                }
                else if (isLast)
                {
                    // آخر رشاش مزاح جانبياً قليلاً: كوع 90° مقوس نظيف إلى الرشاش مباشرة
                    Vector3d armDir = (sp.Pos - projPt).GetNormal();
                    double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curDn) * blkScale;
                    double brLw = FireSingleLineWidth(curDn, blkScale);
                    double availAlong = Math.Max(Mm(40.0), (projPt - curPt).DotProduct(branchDir));
                    double rc = Math.Max(brOd * 1.4, Mm(55.0));
                    double trim = Math.Min(rc, Math.Min(availAlong * 0.42, sideShift * 0.42));

                    if (trim >= Math.Max(brOd * 0.60, Mm(28.0)))
                    {
                        Point3d t1 = projPt - branchDir * trim;
                        Point3d t2 = projPt + armDir * trim;
                        if ((t1 - curPt).DotProduct(branchDir) > Mm(20.0))
                            AppendModonFireSegment(tr, db, space, curPt, t1, curDn, elvMm, doubleLine, true, labelGuard, blkScale);

                        var eEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(
                            eEnts, branchDir, armDir, t1, t2, brOd, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, brLw);
                        foreach (var e in eEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        if (t2.DistanceTo(sp.Pos) > Mm(20.0))
                            AppendModonFireSegment(tr, db, space, t2, sp.Pos, 25.0, elvMm, doubleLine, false, labelGuard, blkScale);
                    }
                    else
                    {
                        if ((projPt - curPt).DotProduct(branchDir) > Mm(20.0))
                            AppendModonFireSegment(tr, db, space, curPt, projPt, curDn, elvMm, doubleLine, true, labelGuard, blkScale);
                        AppendModonFireSegment(tr, db, space, projPt, sp.Pos, 25.0, elvMm, doubleLine, false, labelGuard, blkScale);
                    }
                    curPt = projPt;
                }
                else
                {
                    // رشاش وسطي مزاح جانبياً (مثلاً بسبب عمود): مشترك Tee 90° قصير Ø1" على خط الفرع!
                    Vector3d armDir = (sp.Pos - projPt).GetNormal();
                    double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curDn) * blkScale;
                    double armOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 25.0) * blkScale;
                    PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(brOd, armOd);
                    Point3d inEnd = projPt - branchDir * tm.BodyHalfLen;

                    if ((inEnd - curPt).DotProduct(branchDir) > Mm(20.0))
                        AppendModonFireSegment(tr, db, space, curPt, inEnd, curDn, elvMm, doubleLine, true, labelGuard, blkScale);

                    var teeEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeTee90Styled(
                        teeEnts, projPt, branchDir, armDir, brOd, armOd, pipeLayer, doubleLine,
                        FireSingleLineWidth(curDn, blkScale), FireSingleLineWidth(25.0, blkScale));
                    foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                    Point3d armStart = projPt + armDir * tm.BranchOutletDist;
                    if (armStart.DistanceTo(sp.Pos) > Mm(20.0))
                        AppendModonFireSegment(tr, db, space, armStart, sp.Pos, 25.0, elvMm, doubleLine, false, labelGuard, blkScale);

                    curPt = projPt + branchDir * tm.BodyHalfLen;
                }

                double dRem = sp.Pos.DistanceTo(wingOriginForRemote);
                if (dRem > farthestRemoteDist)
                {
                    farthestRemoteDist = dRem;
                    farthestRemote = sp;
                }

                rem = Math.Max(1, rem - 1);
            }
        }

        private static bool SegmentCrossesForbidden(Point3d a, Point3d b, List<List<Point2d>> forbiddenPolys)
        {
            if (forbiddenPolys == null || forbiddenPolys.Count == 0) return false;
            Point2d pA = new Point2d(a.X, a.Y);
            Point2d pB = new Point2d(b.X, b.Y);
            foreach (var poly in forbiddenPolys)
            {
                if (poly == null || poly.Count < 3) continue;
                Point2d mid = new Point2d((pA.X + pB.X) * 0.5, (pA.Y + pB.Y) * 0.5);
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(mid, poly))
                    return true;
                int n = poly.Count;
                for (int i = 0; i < n; i++)
                {
                    if (TrySegmentIntersect2D(pA, pB, poly[i], poly[(i + 1) % n], out _))
                        return true;
                }
            }
            return false;
        }

        private static Point3d FindSafeInsidePointForTdv(
            Point3d spkPos, List<Point2d> roomPoly, Vector3d uSpine, Vector3d nSpine, double offsetDrw)
        {
            Vector3d[] dirs = { uSpine, -uSpine, nSpine, -nSpine };
            if (roomPoly != null && roomPoly.Count >= 3)
            {
                foreach (var d in dirs)
                {
                    Point3d cand = spkPos + d * offsetDrw;
                    if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(cand.X, cand.Y), roomPoly))
                        return cand;
                }
            }
            return spkPos + uSpine * (offsetDrw * 0.65);
        }

        /// <summary>
        /// شبكة صناديق الحريق قبل الـ ZCV (DN65) بدون أي تداخل عند نقطة التقسيم بين الجناحين الأمامي والخلفي!
        /// </summary>
        private static void DrawPreZcvFhcCorridorNetwork(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d fhcTeeOutlet, Point3d fhcSpineAnchor, Vector3d uSpine, Vector3d nSpine,
            List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)> fhcs,
            ObjectId fhcBlkId, Scale3d blkSc3, string pipeLayer, double elvMm, bool doubleLine,
            bool showCoverageCircles, double coverageRadiusDrw, LabelCollisionGuard labelGuard, double blkScale)
        {
            double dn = 65.0;
            double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dn) * blkScale;
            double lw = FireSingleLineWidth(dn, blkScale);

            var fwd = fhcs.Where(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine) >= 0.0)
                          .OrderBy(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine)).ToList();
            var bwd = fhcs.Where(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine) < 0.0)
                          .OrderByDescending(f => (f.Pos - fhcSpineAnchor).DotProduct(uSpine)).ToList();

            Point3d fwdStart = fhcSpineAnchor;
            Point3d bwdStart = fhcSpineAnchor;

            if (fwd.Count > 0 && bwd.Count > 0)
            {
                // مشترك Tee 90° عند fhcSpineAnchor يوزع يميناً ويساراً بدون أي تراكب!
                PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(od, od);
                Point3d stubEnd = fhcSpineAnchor - nSpine * tm.BranchOutletDist;
                if ((stubEnd - fhcTeeOutlet).DotProduct(nSpine) > 15.0 * blkScale)
                    AppendModonFireSegment(tr, db, space, fhcTeeOutlet, stubEnd, dn, elvMm, doubleLine, false, labelGuard, blkScale);

                var teeEnts = new List<Entity>();
                PipeGeometryBuilder.BuildPipeTee90Styled(teeEnts, fhcSpineAnchor, uSpine, -nSpine, od, od, pipeLayer, doubleLine, lw, lw);
                foreach (var e in teeEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                fwdStart = fhcSpineAnchor + uSpine * tm.BodyHalfLen;
                bwdStart = fhcSpineAnchor - uSpine * tm.BodyHalfLen;
            }
            else if (fwd.Count > 0 || bwd.Count > 0)
            {
                // كوع 90° نظيف يتجه نحو الجناح الوحيد
                Vector3d outDir = fwd.Count > 0 ? uSpine : -uSpine;
                double rc = Math.Max(od * 1.5, 65.0 * blkScale);
                double trim = Math.Min(rc, Math.Max(od * 0.65, fhcTeeOutlet.DistanceTo(fhcSpineAnchor) * 0.75));
                Point3d t1 = fhcSpineAnchor - nSpine * trim;
                Point3d t2 = fhcSpineAnchor + outDir * trim;

                if ((t1 - fhcTeeOutlet).DotProduct(nSpine) > 15.0 * blkScale)
                    AppendModonFireSegment(tr, db, space, fhcTeeOutlet, t1, dn, elvMm, doubleLine, false, labelGuard, blkScale);

                var elbEnts = new List<Entity>();
                PipeGeometryBuilder.BuildPipeElbowStyled(elbEnts, nSpine, outDir, t1, t2, od, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, lw);
                foreach (var e in elbEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                if (fwd.Count > 0) fwdStart = t2;
                else bwdStart = t2;
            }

            void RunFhcWing(List<(Point3d Pos, int RiserIdx, string LocationDesc, double MaxReachM)> wing, Point3d startPt, int dirSign)
            {
                Vector3d runDir = uSpine * dirSign;
                Point3d curPt = startPt;

                for (int i = 0; i < wing.Count; i++)
                {
                    var f = wing[i];
                    bool isLast = (i == wing.Count - 1);
                    double s = (f.Pos - fhcSpineAnchor).DotProduct(uSpine);
                    Point3d tapPt = fhcSpineAnchor + uSpine * s;
                    Vector3d lat = f.Pos - tapPt;
                    double latDist = lat.Length;
                    Vector3d bDir = latDist > 20.0 * blkScale ? lat.GetNormal() : nSpine;

                    if (!isLast && latDist > 180.0 * blkScale)
                    {
                        PipeTeeMetrics m = PipeGeometryBuilder.ComputeTeeMetrics(od, od);
                        Point3d endMain = tapPt - runDir * m.BodyHalfLen;
                        if ((endMain - curPt).DotProduct(runDir) > 25.0 * blkScale)
                            AppendPipeWithGuardedTag(tr, db, space, curPt, endMain, dn, elvMm, doubleLine, labelGuard, blkScale);

                        var tEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90Styled(tEnts, tapPt, runDir, bDir, od, od, pipeLayer, doubleLine, lw, lw);
                        foreach (var e in tEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }

                        Point3d bStart = tapPt + bDir * m.BranchOutletDist;
                        if (bStart.DistanceTo(f.Pos) > 25.0 * blkScale)
                            AppendModonFireSegment(tr, db, space, bStart, f.Pos, dn, elvMm, doubleLine, false, labelGuard, blkScale);

                        curPt = tapPt + runDir * m.BodyHalfLen;
                    }
                    else
                    {
                        var pts = BuildClean2LegOrtho(curPt, f.Pos, runDir, bDir);
                        DrawTrimmedPipePolyline(tr, db, space, pts, dn, pipeLayer, elvMm, doubleLine, addTag: true, labelGuard: labelGuard, blkScale: blkScale);
                        curPt = tapPt;
                    }
                }
            }

            if (fwd.Count > 0) RunFhcWing(fwd, fwdStart, +1);
            if (bwd.Count > 0) RunFhcWing(bwd, bwdStart, -1);

            int fNo = 1;
            foreach (var f in fhcs)
            {
                var fRef = new BlockReference(f.Pos, fhcBlkId)
                {
                    Layer = PipeAccessoriesBuilder.FireEqLayer,
                    ScaleFactors = blkSc3
                };
                space.AppendEntity(fRef); tr.AddNewlyCreatedDBObject(fRef, true);
                PipeAccessoryXDataHelper.Attach(tr, db, fRef, "FIRE_EQUIP", "FHC", $"FHC-{fNo:00} (100 GPM)", 65.0, 100.0);
                PlaceGuardedTag(tr, space, PipeCatalog.PipeTagLayer, f.Pos + new Vector3d(0, 270.0 * blkScale, 0),
                    $"FHC-{fNo:00} (%%C2.5\" PRE-ZCV)\\P{f.LocationDesc}", 84.0 * blkScale, 1, labelGuard);

                if (showCoverageCircles && coverageRadiusDrw > 10.0)
                {
                    var covCir = new Circle(f.Pos, Vector3d.ZAxis, coverageRadiusDrw)
                    {
                        Layer = PipeAccessoriesBuilder.FireEqLayer,
                        ColorIndex = 1
                    };
                    space.AppendEntity(covCir); tr.AddNewlyCreatedDBObject(covCir, true);
                }
                fNo++;
            }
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

        /// <summary>
        /// يختبر أولاً المسار النظيف بضلعين متعامدين؛ فإذا كان خالياً من الأعمدة والسلالم والمناور والجدران يستخدمه مباشرة،
        /// وإذا اعترضه أي عائق يشغّل موجّه A* ثلاثي المستويات للالتفاف النظيف عبر الممرات والأبواب!
        /// </summary>
        private static List<Point3d> RouteSmartOrCleanOrtho(
            ObstacleAwareOrthogonalRouter router,
            Point3d a, Point3d b, Vector3d firstAxis, Vector3d secondAxis, bool allowWallFallback = true)
        {
            var direct = BuildClean2LegOrtho(a, b, firstAxis, secondAxis);
            if (router == null) return direct;
            if (router.IsOrthogonalPathClear(direct, allowSoftWalls: false))
                return direct;

            var alt = BuildClean2LegOrtho(a, b, secondAxis, firstAxis);
            if (router.IsOrthogonalPathClear(alt, allowSoftWalls: false))
                return alt;

            return router.Route(a, b, allowWallFallback);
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
            bool addInchLabel, LabelCollisionGuard labelGuard = null, double blkScale = 1.0)
        {
            double len = p1.DistanceTo(p2);
            if (len < 20.0 * blkScale) return;

            if (!doubleLine)
            {
                string pipeLyr = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");
                double lineW = FireSingleLineWidth(dn, blkScale);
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

                if (addInchLabel && len >= 650.0 * blkScale)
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
                    Point3d txtPos = mid + perp * (lineW * 0.5 + 95.0 * blkScale);
                    bool canPlace = labelGuard == null || labelGuard.TryReserve(txtPos, 480.0 * blkScale, 210.0 * blkScale, out txtPos);
                    if (canPlace)
                    {
                        var mt = new MText
                        {
                            Layer = PipeCatalog.PipeTagLayer,
                            Location = txtPos,
                            Rotation = ang,
                            TextHeight = 140.0 * blkScale,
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
            if (addInchLabel && len >= 1800.0 * blkScale && labelGuard != null)
            {
                double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dn) * blkScale;
                Point3d mid = p1 + (p2 - p1) * 0.5;
                Vector3d dir = (p2 - p1).GetNormal();
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                bool isHorz = Math.Abs(dir.X) >= Math.Abs(dir.Y);
                double bw = (isHorz ? 1450.0 : 420.0) * blkScale;
                double bh = (isHorz ? 380.0 : 1450.0) * blkScale;
                if (labelGuard.TryReserve(mid + perp * (od * 0.5 + 220.0 * blkScale), bw, bh, out _))
                    drawTag = true;
            }

            PipeGeometryBuilder.AppendStraightPipeSegment(
                tr, db, space, p1, p2, PipeMaterial.SteelFire, "FF", dn, elvMm, true, addTag: drawTag);
        }

        private static void AppendPipeWithGuardedTag(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d p1, Point3d p2, double dn, double elvMm, bool doubleLine, LabelCollisionGuard labelGuard, double blkScale = 1.0)
        {
            AppendModonFireSegment(tr, db, space, p1, p2, dn, elvMm, doubleLine, addInchLabel: true, labelGuard: labelGuard, blkScale: blkScale);
        }

        private static void DrawTrimmedPipePolyline(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double segDn, string pipeLayer, double elvMm, bool doubleLine,
            bool addTag, LabelCollisionGuard labelGuard, double blkScale = 1.0)
        {
            if (pts == null || pts.Count < 2) return;
            double od = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, segDn) * blkScale;
            double lw = FireSingleLineWidth(segDn, blkScale);
            double rc = Math.Max(od * 1.5, 65.0 * blkScale);

            int segCount = pts.Count - 1;
            var starts = new Point3d[segCount];
            var ends = new Point3d[segCount];
            for (int i = 0; i < segCount; i++) { starts[i] = pts[i]; ends[i] = pts[i + 1]; }

            for (int i = 0; i < segCount - 1; i++)
            {
                Point3d corner = pts[i + 1];
                double l1 = starts[i].DistanceTo(corner);
                double l2 = corner.DistanceTo(ends[i + 1]);
                if (l1 < 35.0 * blkScale || l2 < 35.0 * blkScale) continue;

                Vector3d dir1 = (corner - starts[i]).GetNormal();
                Vector3d dir2 = (ends[i + 1] - corner).GetNormal();
                if (Math.Abs(dir1.X * dir2.Y - dir1.Y * dir2.X) < 0.15) continue;

                double trim = Math.Min(rc, Math.Min(l1 * 0.42, l2 * 0.42));
                if (trim < 20.0 * blkScale) continue;

                Point3d t1 = corner - dir1 * trim;
                Point3d t2 = corner + dir2 * trim;
                ends[i] = t1;
                starts[i + 1] = t2;

                var elbowEnts = new List<Entity>();
                PipeGeometryBuilder.BuildPipeElbowStyled(
                    elbowEnts, dir1, dir2, t1, t2, od, trim, PipeMaterial.SteelFire, pipeLayer, doubleLine, lw);
                foreach (var e in elbowEnts) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
            }

            bool tagged = false;
            for (int i = 0; i < segCount; i++)
            {
                double sLen = starts[i].DistanceTo(ends[i]);
                if (sLen < 20.0 * blkScale) continue;
                if (addTag && !tagged && sLen >= 1200.0 * blkScale)
                {
                    AppendPipeWithGuardedTag(tr, db, space, starts[i], ends[i], segDn, elvMm, doubleLine, labelGuard, blkScale);
                    tagged = true;
                }
                else
                {
                    AppendModonFireSegment(
                        tr, db, space, starts[i], ends[i], segDn, elvMm, doubleLine,
                        addInchLabel: !doubleLine && (sLen >= 850.0 * blkScale), labelGuard: labelGuard, blkScale: blkScale);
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

            var hvacUnits = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 240.0, respectWallsAndDoors: true, mmPerDrwUnit: hvacUnits.MmPerDrawingUnit);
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

                var hUnits = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
                double spacing = isCooling ? 4.2 : 6.0;
                var grid = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(
                    sp.Polygon, spacing, spacing, scan.DominantAngleRad, hUnits.MmPerDrawingUnit);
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
            var hvacUnitsCtx = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            ComputeCorridorSpineFrameAligned(unitPt, corridorSpaces, targets, scan.DominantAngleRad, hvacUnitsCtx, out _, out Point3d spineAnchor, out Vector3d uSpine, out Vector3d nSpine);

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
                    var stubPts = RouteSmartOrCleanOrtho(router, unitPt, spineAnchor, nSpine, uSpine, allowWallFallback: true);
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
                        wingItems, corridorSpaces, router, dlg, eqTag,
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
                        var rStub = RouteSmartOrCleanOrtho(router, retUnitPt, retSpineAnchor, nSpine, uSpine, allowWallFallback: true);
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
                            fwdRet, corridorSpaces, router, dlg, "RET", "M-DUCT-RET", 3, dlg.BopMm - 150.0,
                            isReturnSystem: true, rcdId, "RCD", TerminalsAndEquipBuilder.GrilleLayer,
                            fireRatedPolys, placedDamperPts, labelGuard,
                            ref rL, ref rP, ref rE, ref rF, ref rS);
                    }
                    if (bwdRet.Count > 0)
                    {
                        DrawHierarchicalHvacWing(
                            tr, db, space, retSpineAnchor, retSpineAnchor, uSpine, nSpine, -1,
                            bwdRet, corridorSpaces, router, dlg, "RET", "M-DUCT-RET", 3, dlg.BopMm - 150.0,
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
                        var segPts = RouteSmartOrCleanOrtho(router, curExPt, tx.Pt, uSpine, nSpine, allowWallFallback: true);
                        DrawStyledBranchWithVcd(tr, db, space, segPts, exW, exH, remExCfm, exV, dlg.BopMm - 200.0, "M-DUCT-EXH", 1);
                        curExPt = tx.Pt;
                        remExCfm = Math.Max(150.0, remExCfm - tx.Cfm);
                    }

                    ObjectId efDefId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "HVAC_EQ_REAL_TOILET_EF01",
                        () => RealisticHvacBlocksBuilder.BuildRealisticSmokeExtractFanLocal(1150.0, 950.0, 450.0, 140.0, isPreview: false));
                    var efRef = new BlockReference(efUnitPt, efDefId) { Layer = TerminalsAndEquipBuilder.SmokeEquipLayer };
                    space.AppendEntity(efRef); tr.AddNewlyCreatedDBObject(efRef, true);
                    TerminalEquipXDataHelper.AttachEquipmentData(tr, db, efRef, "SEF", "EF-01", 1100.0, 900.0, totalToiletExhaustCfm);
                    PlaceGuardedTag(tr, space, DuctGeometryBuilder.TagLayer, efUnitPt + new Vector3d(0, 620.0, 0),
                        $"EF-01 (TOILET EXHAUST)\\P{totalToiletExhaustCfm:0} CFM (10 ACH)", 105.0, 1, labelGuard);
                }

                double dynPress = 0.5 * 1.2 * mainV0 * mainV0;
                double totalEspPa = (totalStraightLossPa + totalElbows * 0.25 * dynPress + 130.0) * 1.15;
                double totalEspInWg = totalEspPa / 249.0889;

                double capturedMainW0 = mainW0;
                ObjectId eqDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, $"HVAC_EQ_REAL_ARCH_{eqTag}_{capturedMainW0:0}",
                    () => isSmoke
                        ? RealisticHvacBlocksBuilder.BuildRealisticSmokeExtractFanLocal(1650.0, 1250.0, capturedMainW0, 160.0, isPreview: false)
                        : (isPress
                            ? RealisticHvacBlocksBuilder.BuildRealisticPressurizationFanLocal(1750.0, 1300.0, capturedMainW0, 160.0, isPreview: false)
                            : RealisticHvacBlocksBuilder.BuildRealisticFahuLocal(2400.0, 1500.0, capturedMainW0, 160.0, isPreview: false)));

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
                        ("Obstacles & A* Router (v14.16)", $"Grid {router.GridWidth}×{router.GridHeight} ({router.CellSizeMm:0}mm) | {scan.Columns.Count} Col & {scan.Stairs.Count} Stair Strictly Avoided | Strict={router.TotalStrictRoutes}, WallCross={router.TotalSoftWallRoutes}, FSD={totalFsdPlaced}", 7),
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
            ObstacleAwareOrthogonalRouter router, AutoHvacFromArchDialog dlg, string tagPrefix, string wallLayer, short colorIdx, double bopMm,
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
                        tr, db, space, tapPt, branchDir, uSpine, rm, router, dlg, wallLayer, colorIdx, bopMm,
                        isReturnSystem, termBlk, termCode, termLayer, labelGuard);
                }
                else if (cl.Kind == WingClusterKind.PerpendicularSubMain)
                {
                    totalSubMainWings++;
                    DrawLinearHvacSubMainAlongAxis(
                        tr, db, space, tapPt, tapPt, branchDir, uSpine,
                        cl.Items, router, dlg, tagPrefix + "-SM", wallLayer, colorIdx, bopMm,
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
                        cl.Items, router, dlg, tagPrefix + "-SM", wallLayer, colorIdx, bopMm,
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
            List<HvacRoomTakeoffItem> members, ObstacleAwareOrthogonalRouter router, AutoHvacFromArchDialog dlg,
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
                    tr, db, space, tapPt, sideDir, subRunDir, rm, router, dlg, wallLayer, colorIdx, bopMm,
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
            ObstacleAwareOrthogonalRouter router, AutoHvacFromArchDialog dlg, string wallLayer, short colorIdx, double bopMm,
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
                    // تمرير الفرع عبر موجّه A* للالتفاف حول الأعمدة والسلالم والمناور والعبور النظيف من الممر والباب!
                    var segPts = RouteSmartOrCleanOrtho(router, cur, tPt, branchDir, runAxis, allowWallFallback: true);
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
                    MText tag = DuctGeometryBuilder.CreateDuctTag(geom.StraightStartPt, geom.StraightEndPt, wMm, hMm, bopMm);
                    string cleanPfx = string.Equals(tagPrefix, "EA", StringComparison.OrdinalIgnoreCase) ? "EX" : tagPrefix;
                    string insideTxt = $"{cleanPfx} {wMm:0}×{hMm:0}";
                    double fitH = Math.Max(35.0, Math.Min(85.0, Math.Min(wMm * 0.42, (segLenMm * 0.80) / Math.Max(4.0, insideTxt.Length * 0.62))));
                    tag.Location = mid;
                    tag.Attachment = AttachmentPoint.MiddleCenter;
                    tag.TextHeight = fitH;
                    tag.ColorIndex = colorIdx;
                    tag.Contents = insideTxt;
                    space.AppendEntity(tag); tr.AddNewlyCreatedDBObject(tag, true);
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
            string blkName = $"HVAC_{dType}_REAL_{ductW:0}";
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

            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            double Mm(double mm) => units.MmToDrw(mm);
            double blkScale = units.MmToDrw(1.0);
            Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);

            var router = new ObstacleAwareOrthogonalRouter(
                scan, columnClearanceMm: 160.0, respectWallsAndDoors: true, mmPerDrwUnit: units.MmPerDrawingUnit);
            var labelGuard = new LabelCollisionGuard(scan);

            // جمع الأجهزة مع نسبها للغرفة لترتيب اللوب غرفةً بغرفة على طول الممر (بدون تذبذب عشوائي عبر الجدران!)
            var roomDeviceGroups = new List<(DetectedArchSpace Space, Point3d DoorAnchor, List<(Point2d Pos, string Cat, string TypeCode, double Metric)> Devices)>();
            int rawDeviceTotal = 0;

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

                var grid = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(
                    sp.Polygon, sx, sy, scan.DominantAngleRad, units.MmPerDrawingUnit);
                var spDevs = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>();
                foreach (var p2 in grid.Points)
                {
                    Point2d safe = router.NudgePointAwayFromColumns(p2, sp.Polygon, 350.0);
                    spDevs.Add((safe, "DETECTOR", dType.ToString(), sx * sy));
                }
                if (spDevs.Count > 0)
                {
                    Point3d anchor = sp.ConnectedDoors.Count > 0 ? sp.ConnectedDoors[0].Position : sp.Centroid;
                    roomDeviceGroups.Add((sp, anchor, spDevs));
                    rawDeviceTotal += spDevs.Count;
                }
            }

            var corridorLooseDevices = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>();
            if (dlg.AutoPlaceMcpAndSrn)
            {
                foreach (var st in scan.Stairs)
                {
                    Point3d dPt = st.ConnectedDoors.Count > 0 ? st.ConnectedDoors[0].Position : new Point3d(st.Centroid.X, st.MinY - Mm(300.0), 0.0);
                    Point2d mcpPt = router.NudgePointAwayFromColumns(new Point2d(dPt.X + Mm(450.0), dPt.Y), null, 250.0);
                    corridorLooseDevices.Add((mcpPt, "NOTIF", "MCP", 0.0));
                    rawDeviceTotal++;
                }
            }

            if (dlg.AutoPlaceIsoAndModules)
            {
                foreach (var st in scan.Stairs)
                {
                    Point3d dPt = st.ConnectedDoors.Count > 0 ? st.ConnectedDoors[0].Position : st.Centroid;
                    corridorLooseDevices.Add((new Point2d(dPt.X - Mm(450.0), dPt.Y), "MODULE", "MM", 0.0));
                    rawDeviceTotal++;
                }
                foreach (var pr in scan.ProtectedRooms.Where(p => p.Kind == ArchSpaceKind.ElevatorShaft || p.Kind == ArchSpaceKind.MechanicalRoom))
                {
                    corridorLooseDevices.Add((new Point2d(pr.Centroid.X + Mm(350.0), pr.Centroid.Y), "MODULE", "CM", 0.0));
                    rawDeviceTotal++;
                }
            }

            if (rawDeviceTotal == 0) return;

            var allPtsFlat = roomDeviceGroups.SelectMany(g => g.Devices.Select(d => d.Pos))
                .Concat(corridorLooseDevices.Select(d => d.Pos)).ToList();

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
                LoopRouteOptimizer.ComputeOptimalStartAndEnd(floorPoly, allPtsFlat, out Point3d sAuto, out _);
                facpPt = sAuto + new Vector3d(-Mm(450.0), 0.0, 0.0);
            }

            // ترتيب اللوب بذكاء هندسي: إنهاء كل كواشف الغرفة الواحدة قبل الخروج من بابها للممر والانتقال للغرفة التالية (تقليل طول الكابل وعبور الجدران!)
            var corridorSpaces = scan.AllSpaces
                .Where(s => s.Kind == ArchSpaceKind.Corridor || s.Kind == ArchSpaceKind.ElevatorLobby)
                .ToList();
            ComputeCorridorSpineFrameAligned(
                facpPt, corridorSpaces, scan.AllSpaces, scan.DominantAngleRad, units,
                out _, out Point3d spineOrigin, out Vector3d uSpine, out Vector3d nSpine);

            var orderedAll = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>(rawDeviceTotal);
            // مسح جانبي الممر على شكل حرف U (الذهاب على جانب +nSpine والعودة على جانب -nSpine)
            var sidePosGroups = roomDeviceGroups
                .Where(g => (g.Space.Centroid - spineOrigin).DotProduct(nSpine) >= 0.0)
                .OrderBy(g => (g.DoorAnchor - spineOrigin).DotProduct(uSpine)).ToList();
            var sideNegGroups = roomDeviceGroups
                .Where(g => (g.Space.Centroid - spineOrigin).DotProduct(nSpine) < 0.0)
                .OrderByDescending(g => (g.DoorAnchor - spineOrigin).DotProduct(uSpine)).ToList();

            void AppendRoomClusterOrdered(List<(DetectedArchSpace Space, Point3d DoorAnchor, List<(Point2d Pos, string Cat, string TypeCode, double Metric)> Devices)> groups)
            {
                foreach (var g in groups)
                {
                    var rem = new List<(Point2d Pos, string Cat, string TypeCode, double Metric)>(g.Devices);
                    Point2d cur = new Point2d(g.DoorAnchor.X, g.DoorAnchor.Y);
                    while (rem.Count > 0)
                    {
                        int bestIdx = 0;
                        double bestD = double.MaxValue;
                        for (int i = 0; i < rem.Count; i++)
                        {
                            double d = cur.GetDistanceTo(rem[i].Pos);
                            if (d < bestD) { bestD = d; bestIdx = i; }
                        }
                        orderedAll.Add(rem[bestIdx]);
                        cur = rem[bestIdx].Pos;
                        rem.RemoveAt(bestIdx);
                    }
                }
            }

            AppendRoomClusterOrdered(sidePosGroups);
            foreach (var ld in corridorLooseDevices.OrderBy(d => (new Point3d(d.Pos.X, d.Pos.Y, 0.0) - spineOrigin).DotProduct(uSpine)))
                orderedAll.Add(ld);
            AppendRoomClusterOrdered(sideNegGroups);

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

                var facpRef = new BlockReference(facpPt, facpId) { Layer = FireAlarmGeometryBuilder.FaDevLayer, ScaleFactors = blkSc3 };
                space.AppendEntity(facpRef); tr.AddNewlyCreatedDBObject(facpRef, true);
                FireAlarmXDataHelper.Attach(tr, db, facpRef, "FA", "PANEL", "FACP", dlg.LoopNumber, 0, "FACP-01", 0.0);

                double covR = dlg.ShowCoverage ? Math.Min(dlg.MaxSxM, dlg.MaxSyM) * 500.0 : 0.0;

                for (int lIdx = 0; lIdx < totalLoops; lIdx++)
                {
                    int loopNo = dlg.LoopNumber + lIdx;
                    var slice = orderedAll.Skip(lIdx * perLoop).Take(perLoop).ToList();
                    if (slice.Count == 0) continue;

                    Point3d startPt = facpPt + new Vector3d(Mm(420.0), lIdx * Mm(420.0), 0.0);
                    Point3d endPt = facpPt + new Vector3d(Mm(420.0), lIdx * Mm(420.0) - Mm(240.0), 0.0);

                    ObjectId startId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, $"FA_LOOP_START_L{loopNo}", () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, $"START L{loopNo}", 2, isPreview: false));
                    ObjectId endId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, $"FA_LOOP_END_L{loopNo}", () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, $"END L{loopNo}", 2, isPreview: false));
                    var sRef = new BlockReference(startPt, startId) { Layer = FireAlarmGeometryBuilder.FaMarkerLayer, ScaleFactors = blkSc3 };
                    var eRef = new BlockReference(endPt, endId) { Layer = FireAlarmGeometryBuilder.FaMarkerLayer, ScaleFactors = blkSc3 };
                    space.AppendEntity(sRef); tr.AddNewlyCreatedDBObject(sRef, true);
                    space.AppendEntity(eRef); tr.AddNewlyCreatedDBObject(eRef, true);

                    int addr = lIdx == 0 ? dlg.StartAddress : 1;
                    int devSinceIso = 0;
                    var loopPathPts = new List<Point3d> { startPt };
                    Point3d prevPt = startPt;

                    foreach (var item in slice)
                    {
                        Point3d p3 = new Point3d(item.Pos.X, item.Pos.Y, 0.0);

                        // توجيه مسار الكابل عبر موجّه A* ثلاثي المستويات (ممرات وأبواب أولاً، بدون أعمدة ولا سلالم ولا مناور!)
                        var segPts = router.Route(prevPt, p3, allowWallFallback: true);

                        if (dlg.AutoPlaceIsoAndModules && devSinceIso >= 20)
                        {
                            // وضع عازل الأعطال ISO في منتصف المسار الفعلي الموجه (وليس في منتصف جدار أو عمود!)
                            Point3d isoPt = segPts.Count >= 2 ? segPts[segPts.Count / 2] : (prevPt + (p3 - prevPt) * 0.5);
                            var isoRef = new BlockReference(isoPt, isoId) { Layer = FireAlarmGeometryBuilder.FaDevLayer, ScaleFactors = blkSc3 };
                            space.AppendEntity(isoRef); tr.AddNewlyCreatedDBObject(isoRef, true);
                            string isoTag = $"L{loopNo}-ISO-{addr:00}";
                            FireAlarmXDataHelper.Attach(tr, db, isoRef, "FA", "MODULE", "ISO", loopNo, addr, isoTag, 0.0);
                            PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, isoPt + new Vector3d(0, -Mm(170.0), 0), isoTag, Mm(82.0), 2, labelGuard);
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
                        var dRef = new BlockReference(p3, blkId) { Layer = layer, ScaleFactors = blkSc3 };
                        space.AppendEntity(dRef); tr.AddNewlyCreatedDBObject(dRef, true);
                        FireAlarmXDataHelper.Attach(tr, db, dRef, "FA", item.Cat, item.TypeCode, loopNo, addr, codeTag, item.Metric);
                        PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, p3 + new Vector3d(0, -Mm(180.0), 0), codeTag, Mm(88.0), 7, labelGuard);

                        for (int k = 1; k < segPts.Count; k++) loopPathPts.Add(segPts[k]);
                        prevPt = p3;
                        addr++;
                        devSinceIso++;
                    }

                    var endSegs = router.Route(prevPt, endPt, allowWallFallback: true);
                    for (int k = 1; k < endSegs.Count; k++) loopPathPts.Add(endSegs[k]);

                    var cablePl = new DbPolyline(loopPathPts.Count);
                    double loopDrw = 0.0;
                    double cableW = Mm(22.0);
                    for (int i = 0; i < loopPathPts.Count; i++)
                    {
                        cablePl.AddVertexAt(i, new Point2d(loopPathPts[i].X, loopPathPts[i].Y), 0, cableW, cableW);
                        if (i > 0) loopDrw += loopPathPts[i - 1].DistanceTo(loopPathPts[i]);
                    }
                    double loopM = units.DrwToMeters(loopDrw);
                    cablePl.Layer = FireAlarmGeometryBuilder.FaCableLayer;
                    cablePl.ColorIndex = 5;
                    space.AppendEntity(cablePl); tr.AddNewlyCreatedDBObject(cablePl, true);
                    FireAlarmXDataHelper.Attach(tr, db, cablePl, "FA", "CABLE", "FA_CABLE", loopNo, 0, $"FA-LOOP-{loopNo}", loopM);
                    totalCableM += loopM;
                }

                if (dlg.AutoPlaceMcpAndSrn)
                {
                    var srnZones = scan.Corridors.Count > 0 ? scan.Corridors : scan.LiveRooms.Where(r => r.AreaM2 >= 30.0).ToList();
                    foreach (var cz in srnZones)
                    {
                        var sGrid = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(
                            cz.Polygon, 20.0, 20.0, scan.DominantAngleRad, units.MmPerDrawingUnit);
                        foreach (var sp2 in sGrid.Points)
                        {
                            srnCnt++;
                            Point3d sp3 = new Point3d(sp2.X, sp2.Y, 0.0);
                            var sRef = new BlockReference(sp3, srnId) { Layer = FireAlarmGeometryBuilder.FaDevLayer, ScaleFactors = blkSc3 };
                            space.AppendEntity(sRef); tr.AddNewlyCreatedDBObject(sRef, true);
                            string sTag = $"NAC-SRN-{srnCnt:00}";
                            FireAlarmXDataHelper.Attach(tr, db, sRef, "FA", "NOTIF", "SRN", 0, srnCnt, sTag, 0.0);
                            PlaceGuardedTag(tr, space, FireAlarmGeometryBuilder.FaTagLayer, sp3 + new Vector3d(0, Mm(190.0), 0), sTag, Mm(84.0), 1, labelGuard);
                        }
                    }
                }

                if (dlg.InsertSchedule)
                {
                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("FACP & Loop Capacity", $"FACP-01  |  {totalLoops} Loop(s) (Max 95 Dev/Loop — 20%+ Spare per SBC 801)", 2),
                        ("Detectors (NFPA 72)", $"Smoke (SD): {sdCnt}  |  Heat (HD ≤6m): {hdCnt}  |  Multi (MD ≤7m): {mdCnt} (Building-Aligned)", 3),
                        ("Notification & Initiation", $"Manual Call Points (MCP): {mcpCnt}  |  Horn/Strobes (SRN): {srnCnt}", 1),
                        ("Isolators & Interlocks", $"Fault Isolators (ISO every 20): {isoCnt}  |  Monitor/Control (MM/CM): {modCnt}", 4),
                        ("A* Obstacle-Aware Cable", $"{totalCableM:0.1} m | Grid {router.GridWidth}×{router.GridHeight} ({router.CellSizeMm:0}mm) | Door-Routed={router.TotalStrictRoutes}, WallCross={router.TotalSoftWallRoutes}", 6)
                    };
                    DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + Mm(700.0), scan.PlanMaxY, 0.0),
                        "AUTO FIRE ALARM SYSTEM FROM ARCH DXF (NFPA 72 / SBC 801)", rows, FireAlarmGeometryBuilder.FaTagLayer);
                }

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto FA DXF v14.16] Complete! {totalLoops} Loop(s), SD={sdCnt}, HD={hdCnt}, MD={mdCnt}, MCP={mcpCnt}, SRN={srnCnt}, ISO={isoCnt}, MM/CM={modCnt} | " +
                $"Router {router.GridWidth}×{router.GridHeight} (Strict={router.TotalStrictRoutes}, SoftWall={router.TotalSoftWallRoutes}).");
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
                var rmInfo = new EgressRoomDoorInfo
                {
                    Index = rNo, Name = $"{rm.CleanTitle}-{rNo:00}",
                    Poly = rm.Polygon, Center = rm.Centroid, HasDoor = true, DoorPoint = doorPt
                };
                if (rm.ConnectedDoors.Count > 0)
                {
                    foreach (var d in rm.ConnectedDoors)
                        rmInfo.DoorPoints.Add(d.Position);
                }
                else
                {
                    rmInfo.DoorPoints.Add(doorPt);
                }
                rooms.Add(rmInfo);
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
            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            double Mm(double mm) => units.MmToDrw(mm);
            double blkScale = units.MmToDrw(1.0);
            Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);

            var prof = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, Math.Min(LifeSafetyCatalog.ProtectionProfiles.Length - 1, dlg.OccupancyIndex))];
            double maxTravelM = dlg.IsSprinklered ? prof.MaxTravelSprkM : prof.MaxTravelNonSprkM;
            double maxCommonM = dlg.IsSprinklered ? prof.MaxCommonPathSprkM : prof.MaxCommonPathNonSprkM;
            double maxDeadEndM = dlg.IsSprinklered ? prof.MaxDeadEndSprkM : prof.MaxDeadEndNonSprkM;
            double defFactor = prof.DefaultOccLoadFactorM2 > 0.1 ? prof.DefaultOccLoadFactorM2 : 14.0;
            var labelGuard = new LabelCollisionGuard(scan, db);

            // ضمان وجود مخارج لحساب مسارات الهروب حتى لو لم يُرصد سلم داخلي (مخارج أرضية تلقائية)
            var activeExits = stairs.Count > 0 ? stairs : BuildFallbackExteriorExits(scan, corridors);

            // تمرير الجدران الحقيقية + كل بوابات الأبواب + وحدة الرسم لمنع اختراق مسار الهروب لأي جدار!
            var doorPortals = scan.Doors.Select(d => d.Position).ToList();
            WorstCaseTravelSolution sol = null;
            if (dlg.GenEgressPaths && activeExits.Count > 0)
            {
                var floorPoly = scan.OuterFloor?.Polygon ?? scan.AllSpaces[0].Polygon;
                sol = WorstCaseTravelSolver.SolveCorridorAndRoomsNetwork(
                    floorPoly, rooms, corridors, activeExits, 1000.0,
                    wallSegments: scan.WallSegments,
                    doorPassThroughPts: doorPortals,
                    mmPerDrwUnit: units.MmPerDrawingUnit);
            }

            int totalPersons = 0;
            int exitCountPlaced = 0, emCountPlaced = 0, feCountPlaced = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (dlg.GenFireWalls)
                {
                    // عزل الجدران بتصنيف مقاوم حقيقي وفق SBC 201 (2-HR للأبراج >=4 أدوار أو 1-HR للأدوار المنخفضة) مع تاج الباب الصحيح (FD 90 / FD 60 / FD 45)
                    FireWallRating stairRating = LifeSafetyCodeRules.ResolveBarrierRating(ArchSpaceKind.ExitStair, dlg.IsHighRise);
                    string stairDoorTag = LifeSafetyCodeRules.GetFireDoorRatingTag(stairRating, isExitOrShaftEnclosure: true);

                    foreach (var st in stairs)
                    {
                        if (st.Poly != null && st.Poly.Count >= 3 && !st.Name.StartsWith("EXIT-"))
                            DrawFireRatedLoop(tr, db, space, st.Poly, stairRating, st.Name);

                        if (st.HasDoor && !st.Name.StartsWith("EXIT-"))
                        {
                            PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, st.DoorPoint + new Vector3d(0, -Mm(240.0), 0),
                                stairDoorTag, Mm(95.0), 1, labelGuard);
                        }
                    }

                    foreach (var pr in scan.ProtectedRooms.Where(p => p.Kind != ArchSpaceKind.ExitStair))
                    {
                        FireWallRating prRating = LifeSafetyCodeRules.ResolveBarrierRating(pr.Kind, dlg.IsHighRise);
                        bool isShaft = pr.Kind == ArchSpaceKind.ElevatorShaft || pr.Kind == ArchSpaceKind.ServiceShaft;
                        string prDoorTag = LifeSafetyCodeRules.GetFireDoorRatingTag(prRating, isExitOrShaftEnclosure: isShaft);

                        DrawFireRatedLoop(tr, db, space, pr.Polygon, prRating, pr.CleanTitle);
                        foreach (var pd in pr.ConnectedDoors)
                        {
                            PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, pd.Position + new Vector3d(0, -Mm(220.0), 0),
                                prDoorTag, Mm(90.0), 1, labelGuard);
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
                        labelGuard.TryReserveWithOffsets(sp.Centroid, Vector3d.XAxis, Vector3d.YAxis, Mm(640.0), Mm(640.0), out occPos);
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
                    bool sameOriginRoom = hasCommon && sol.Routes.Count > 0 && cpOrigin.DistanceTo(sol.WorstPoint) < Mm(450.0);
                    bool hasDistinctCommon = sameOriginRoom;

                    if (hasCommon)
                    {
                        LifeSafetyCommands.DrawEgressStartCircle(tr, space, cpOrigin, Mm(200.0), 6, isPurpleOrigin: true);
                        if (sameOriginRoom && splitPt.DistanceTo(cpOrigin) > Mm(250.0))
                            LifeSafetyCommands.DrawEgressStartCircle(tr, space, splitPt, Mm(185.0), 116, isPurpleOrigin: false);
                    }
                    if (sol.Routes.Count > 0 && !sameOriginRoom)
                    {
                        LifeSafetyCommands.DrawEgressStartCircle(tr, space, sol.WorstPoint, Mm(200.0), 116, isPurpleOrigin: false);
                    }

                    // المسار المشترك Common Path باللون البنفسجي مع الأسهم وصندوق [C.P= XX.XX M]
                    if (sol.MaxCommonPathM > 0.2 && sol.CommonPathPoints.Count >= 2)
                    {
                        bool cpOk = sol.MaxCommonPathM <= maxCommonM + 0.05;
                        short cpCol = cpOk ? (short)6 : (short)1;
                        string cpLyr = cpOk ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                        var cpPl = new DbPolyline(sol.CommonPathPoints.Count);
                        for (int k = 0; k < sol.CommonPathPoints.Count; k++)
                            cpPl.AddVertexAt(k, new Point2d(sol.CommonPathPoints[k].X, sol.CommonPathPoints[k].Y), 0, Mm(65.0), Mm(65.0));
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
                            $"C.P= {sol.MaxCommonPathM:0.00} M", Mm(92.0), cpCol);
                    }

                    // مسارات الهروب الرئيسية والبديلة: TD1 للمسار الأقرب، TD2 للمسار البديل، و Seg للأجزاء الوسطى بدون لبس!
                    int routesToDraw = Math.Min(2, sol.Routes.Count);
                    for (int i = 0; i < routesToDraw; i++)
                    {
                        var rt = sol.Routes[i];
                        if (rt.PathPoints.Count < 2) continue;
                        bool pass = rt.TotalLengthM <= maxTravelM + 0.05;
                        short col = !pass ? (short)1 : (i == 0 ? (short)116 : (short)4);
                        string lyr = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                        var drawPts = rt.PathPoints;
                        if (hasDistinctCommon && splitPt.DistanceTo(sol.WorstPoint) > Mm(300.0) && rt.PathPoints.Count >= 3)
                        {
                            int splitIdx = -1;
                            for (int k = 0; k < rt.PathPoints.Count; k++)
                            {
                                if (rt.PathPoints[k].DistanceTo(splitPt) < Mm(280.0))
                                {
                                    splitIdx = k;
                                    break;
                                }
                            }
                            if (splitIdx > 0 && splitIdx < rt.PathPoints.Count - 1)
                                drawPts = rt.PathPoints.Skip(splitIdx).ToList();
                        }

                        var pl = new DbPolyline(drawPts.Count);
                        double lw = i == 0 ? Mm(115.0) : Mm(75.0);
                        for (int k = 0; k < drawPts.Count; k++)
                            pl.AddVertexAt(k, new Point2d(drawPts[k].X, drawPts[k].Y), 0, lw, lw);
                        pl.Layer = lyr; pl.ColorIndex = col; pl.Linetype = LifeSafetyCatalog.HiddenTravelLinetype;
                        space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                        LifeSafetyCatalog.AttachXData(tr, db, pl, "TRAVEL_PATH", i == 0 ? "PRIMARY" : "SECONDARY", $"{sol.OriginRoomName}->{rt.StairName}", rt.TotalLengthM, maxTravelM);

                        string tdPrefix = i == 0 ? "TD1" : $"TD{i + 1}";
                        int segCount = drawPts.Count - 1;
                        int longestSegIdx = segCount - 1;
                        double longestSegLen = -1.0;
                        for (int s = 0; s < segCount; s++)
                        {
                            Point3d a = drawPts[s];
                            Point3d b = drawPts[s + 1];
                            double segM = units.DrwToMeters(a.DistanceTo(b));
                            if (segM < 0.05) continue;
                            LifeSafetyCommands.DrawDirectionalArrowsAlongSegment(tr, space, a, b, lyr, col);
                            if (segM > longestSegLen) { longestSegLen = segM; longestSegIdx = s; }
                        }

                        // وضع الصندوق الإجمالي الواضح [TD1= XX.XX M] / [TD2= XX.XX M] على أطول ضلع في المسار
                        LifeSafetyCommands.PlaceBoxedInlineTravelLabel(
                            tr, space, drawPts[longestSegIdx], drawPts[longestSegIdx + 1],
                            $"{tdPrefix}= {rt.TotalLengthM:0.00} M ({rt.StairName})", Mm(96.0), col);
                    }

                    if (sol.MaxDeadEndM > 0.2 && sol.DeadEndPoints.Count >= 2)
                    {
                        bool deOk = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                        short deCol = deOk ? (short)6 : (short)1;
                        var dePl = new DbPolyline(sol.DeadEndPoints.Count);
                        for (int k = 0; k < sol.DeadEndPoints.Count; k++)
                            dePl.AddVertexAt(k, new Point2d(sol.DeadEndPoints[k].X, sol.DeadEndPoints[k].Y), 0, Mm(42.0), Mm(42.0));
                        dePl.Layer = deOk ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;
                        dePl.ColorIndex = deCol;
                        space.AppendEntity(dePl); tr.AddNewlyCreatedDBObject(dePl, true);
                        LifeSafetyCatalog.AttachXData(tr, db, dePl, "DEAD_END", "DEAD-END", $"DE: {sol.MaxDeadEndM:0.00}m", sol.MaxDeadEndM, maxDeadEndM);
                        LifeSafetyCommands.PlaceBoxedInlineTravelLabel(
                            tr, space, sol.DeadEndPoints[0], sol.DeadEndPoints[sol.DeadEndPoints.Count - 1],
                            $"DE= {sol.MaxDeadEndM:0.00} M", Mm(85.0), deCol);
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
                        Vector3d outDir = (st.Center - dPt).Length > Mm(10.0) ? (st.Center - dPt).GetNormal() : Vector3d.YAxis;
                        LifeSafetyCommands.DrawExitWithDischargeMarker(tr, db, space, dPt, outDir, exitDef, $"EXIT-{st.Name}");
                        exitCountPlaced++;
                    }

                    foreach (var door in scan.Doors)
                    {
                        Vector3d sw = door.SwingDirection.Length > 0.1
                            ? door.SwingDirection.GetNormal()
                            : new Vector3d(-Math.Sin(door.Rotation), Math.Cos(door.Rotation), 0.0);
                        Vector3d swPerp = new Vector3d(-sw.Y, sw.X, 0.0);
                        Point3d pStart = door.Position - sw * Mm(120.0);
                        Point3d pTip = door.Position + sw * Mm(320.0);
                        short swCol = door.SwingsWithEgressTravel ? (short)3 : (short)1;

                        var lMain = new Line(pStart, pTip) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        var lH1 = new Line(pTip, pTip - sw * Mm(95.0) + swPerp * Mm(50.0)) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        var lH2 = new Line(pTip, pTip - sw * Mm(95.0) - swPerp * Mm(50.0)) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = swCol };
                        space.AppendEntity(lMain); tr.AddNewlyCreatedDBObject(lMain, true);
                        space.AppendEntity(lH1); tr.AddNewlyCreatedDBObject(lH1, true);
                        space.AppendEntity(lH2); tr.AddNewlyCreatedDBObject(lH2, true);
                    }

                    var emZones = corridors.Count > 0 ? corridors.Select(c => c.Poly).ToList() : new List<List<Point2d>> { scan.OuterFloor?.Polygon ?? scan.AllSpaces[0].Polygon };
                    foreach (var poly in emZones)
                    {
                        var emGrid = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(poly, 12.0, 12.0, scan.DominantAngleRad, units.MmPerDrawingUnit);
                        foreach (var ep in emGrid.Points)
                        {
                            var bRef = new BlockReference(new Point3d(ep.X, ep.Y, 0.0), emDef) { Layer = LifeSafetyCatalog.SymbolLayer, ScaleFactors = blkSc3 };
                            space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                            LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "EM", "EM-LIGHT", 0.0, 0.0);
                            emCountPlaced++;
                        }
                    }

                    var fePts = new List<Point3d>();
                    foreach (var poly in emZones)
                    {
                        var feGrid = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(poly, 22.0, 22.0, scan.DominantAngleRad, units.MmPerDrawingUnit);
                        foreach (var fp2 in feGrid.Points)
                        {
                            Point3d fp3 = new Point3d(fp2.X + Mm(260.0), fp2.Y, 0.0);
                            if (fePts.Any(x => x.DistanceTo(fp3) < Mm(10000.0))) continue;
                            fePts.Add(fp3);
                            var bRef = new BlockReference(fp3, feDef) { Layer = LifeSafetyCatalog.SymbolLayer, ScaleFactors = blkSc3 };
                            space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                            LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "FE", "FE-ABC (6kg)", 0.0, 0.0);
                            feCountPlaced++;
                        }
                    }
                    foreach (var haz in scan.ProtectedRooms.Where(p => p.Kind == ArchSpaceKind.ElectricalRoom || p.Kind == ArchSpaceKind.MechanicalRoom))
                    {
                        Point3d fp3 = new Point3d(haz.MinX + Mm(260.0), haz.MinY + Mm(260.0), 0.0);
                        var bRef = new BlockReference(fp3, feDef) { Layer = LifeSafetyCatalog.SymbolLayer, ScaleFactors = blkSc3 };
                        space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
                        LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "FE", "CO2 (5kg)", 0.0, 0.0);
                        PlaceGuardedTag(tr, space, LifeSafetyCatalog.TagLayer, fp3 + new Vector3d(0, Mm(185.0), 0), "CO2", Mm(85.0), 1, labelGuard);
                        feCountPlaced++;
                    }
                }

                // =========================================================================
                // فحوصات المطابقة الكودية الكاملة وفق SBC 201 (المخارج + العرض + الفشل الفردي + قياس الممرات والأبواب)
                // =========================================================================
                int providedExits = activeExits.Count;
                double actualCommonM = sol != null ? sol.MaxCommonPathM : 0.0;
                int reqExits = LifeSafetyCodeRules.GetRequiredExitCount(totalPersons, prof, actualCommonM, dlg.IsSprinklered);
                bool exitsOk = providedExits >= reqExits;

                LifeSafetyCodeRules.GetEgressWidthFactorsMmPerPerson(out double doorFactorMm, out double stairFactorMm);
                double reqDoorWidthMm = Math.Max(LifeSafetyCodeRules.MinClearDoorWidthMm * Math.Max(1, reqExits), totalPersons * doorFactorMm);
                double reqStairWidthMm = Math.Max(1120.0 * Math.Max(1, reqExits), totalPersons * stairFactorMm);
                double reqMinCorrMm = LifeSafetyCodeRules.GetMinCorridorWidthMm(prof, totalPersons);
                bool panicReq = LifeSafetyCodeRules.IsPanicHardwareRequired(prof.GroupCode, totalPersons);

                // قياس العرض الفعلي للممرات المكتشفة من المخطط (SBC 201 Table 1020.2)
                double minMeasuredCorrMm = double.MaxValue;
                foreach (var c in corridors)
                {
                    if (c.Poly == null || c.Poly.Count < 3) continue;
                    var mr = HvacDuctPlugin.ArchCore.AgGeom.MinAreaRect(c.Poly.Select(p => new HvacDuctPlugin.ArchCore.AgPt(p.X, p.Y)).ToList());
                    double cwMm = units.DrwToMm(mr.Width);
                    if (cwMm > 200.0 && cwMm < minMeasuredCorrMm) minMeasuredCorrMm = cwMm;
                }
                bool hasCorrMeasure = minMeasuredCorrMm < 1e12;
                bool corrWidthOk = !hasCorrMeasure || minMeasuredCorrMm >= reqMinCorrMm - 20.0;

                // قياس أقل عرض باب مخرج فعلي وفحص السعة الكلية + قاعدة فقدان مخرج واحد (SBC 201 Sec. 1005.5)
                var exitDoorWidthsMm = new List<double>();
                foreach (var st in activeExits)
                {
                    var nearDoor = scan.Doors
                        .OrderBy(d => d.Position.DistanceTo(st.HasDoor ? st.DoorPoint : st.Center))
                        .FirstOrDefault();
                    double wMm = (nearDoor != null && nearDoor.Position.DistanceTo(st.HasDoor ? st.DoorPoint : st.Center) <= Mm(1200.0) && nearDoor.WidthMm >= 500.0)
                        ? nearDoor.WidthMm
                        : 915.0;
                    exitDoorWidthsMm.Add(wMm);
                }
                double minDoorMm = exitDoorWidthsMm.Count > 0 ? exitDoorWidthsMm.Min() : 915.0;
                double totalDoorWidthMm = exitDoorWidthsMm.Sum();
                double maxSingleDoorMm = exitDoorWidthsMm.Count > 0 ? exitDoorWidthsMm.Max() : 0.0;
                double remainingAfterLossMm = totalDoorWidthMm - maxSingleDoorMm;
                bool lossOfOneOk = providedExits < 2 || remainingAfterLossMm >= (reqDoorWidthMm * 0.50 - 5.0);
                bool doorWidthOk = minDoorMm >= LifeSafetyCodeRules.MinClearDoorWidthMm - 15.0 && totalDoorWidthMm >= reqDoorWidthMm - 10.0 && lossOfOneOk;

                var rows = new List<(string K, string V, short Col)>
                {
                    ("Occupancy & Sprinklers", $"{prof.GroupTitle}  |  {(dlg.IsSprinklered ? "Sprinklered" : "Non-Sprinklered")} | Wall-Aware: {(sol != null && sol.UsedWallAwareGrid ? "ON" : "AUTO")}", 7),
                    ("Occupant Load & Exits (SBC 201)", $"Total: {totalPersons}P (Single-Exit Max={prof.SingleExitMaxOcc}P)  |  Exits: {providedExits} Provided vs {reqExits} Req. [{(exitsOk ? "PASS" : "FAIL!")}]", exitsOk ? (short)3 : (short)1),
                    ("Egress Width & 50% Loss Rule", $"Doors: {totalDoorWidthMm:0}mm vs {reqDoorWidthMm:0}mm Req. (Min={minDoorMm:0}mm, 1-Loss={remainingAfterLossMm:0}mm) | Stairs >= {reqStairWidthMm:0}mm [{(doorWidthOk ? "PASS" : "CHECK")}]", doorWidthOk ? (short)3 : (short)1),
                    ("Corridor Width (Table 1020.2)", hasCorrMeasure
                        ? $"Measured Min Corridor = {minMeasuredCorrMm:0} mm  vs  Min Req = {reqMinCorrMm:0} mm  [{(corrWidthOk ? "PASS" : "NARROW!")}]"
                        : $"No Corridor Measured (Open Plan)  |  Min Req if Partitioned = {reqMinCorrMm:0} mm",
                        corrWidthOk ? (short)3 : (short)1),
                    ("Door Swing & Hardware (Sec 1010)",
                        $"{(scan.Doors.Any(d => !d.SwingsWithEgressTravel) ? "⚠ STAIR DOOR SWINGS AGAINST EGRESS! | " : "Exit Door Swings OK | ")}" +
                        $"{(panicReq ? "PANIC HARDWARE REQ. | " : "")}EXIT:{exitCountPlaced} | EM:{emCountPlaced} | FE:{feCountPlaced}",
                        scan.Doors.Any(d => !d.SwingsWithEgressTravel) ? (short)1 : (short)3)
                };

                if (sol != null)
                {
                    bool trOk = sol.NearestExitM <= maxTravelM + 0.05;
                    bool cpOk = sol.MaxCommonPathM <= maxCommonM + 0.05;
                    bool deOk = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                    rows.Add(("Worst-Case Travel Distance", $"{sol.NearestExitM:0.00} m (from {sol.OriginRoomName}) vs Limit {maxTravelM:0}m  [{(trOk ? "PASS" : "FAIL")}]", trOk ? (short)3 : (short)1));
                    rows.Add(("Max Common Path of Travel", $"{sol.MaxCommonPathM:0.00} m ({sol.CommonPathRoomName}) vs Limit {maxCommonM:0}m  [{(cpOk ? "PASS" : "FAIL")}]", cpOk ? (short)4 : (short)1));
                    rows.Add(("Max Dead-End Corridor", $"{sol.MaxDeadEndM:0.00} m  vs  Limit {maxDeadEndM:0}m  [{(deOk ? "PASS" : "FAIL")}]", deOk ? (short)6 : (short)1));

                    if (providedExits >= 2 && sol.FloorDiagonalM > 0.5)
                    {
                        double reqSep = dlg.IsSprinklered ? (sol.FloorDiagonalM / 3.0) : (sol.FloorDiagonalM / 2.0);
                        double bestPairSep = sol.MaxStairDoorSeparationM > 0.01 ? sol.MaxStairDoorSeparationM : sol.MinStairDoorSeparationM;
                        bool sepOk = bestPairSep >= reqSep - 0.05;
                        rows.Add((
                            $"Exit Separation ({(dlg.IsSprinklered ? "1/3" : "1/2")} Diag={sol.FloorDiagonalM:0.1}m)",
                            $"Best Pair = {bestPairSep:0.00} m (Min={sol.MinStairDoorSeparationM:0.00}m) vs Req = {reqSep:0.00} m  [{(sepOk ? "PASS" : "FAIL")}]",
                            sepOk ? (short)3 : (short)1));
                    }
                }

                DrawSummaryTable(tr, space, new Point3d(scan.PlanMaxX + Mm(700.0), scan.PlanMaxY, 0.0),
                    "AUTO LIFE SAFETY COMPLIANCE SUMMARY (SBC 201 / NFPA 101 / NFPA 10)", rows, LifeSafetyCatalog.TagLayer);

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto LS DXF v14.15] Complete! Exits={activeExits.Count}, Load={totalPersons}P, " +
                $"Travel={(sol != null ? sol.NearestExitM : 0.0):0.00}m/{maxTravelM:0}m, CP={(sol != null ? sol.MaxCommonPathM : 0.0):0.00}m/{maxCommonM:0}m, DE={(sol != null ? sol.MaxDeadEndM : 0.0):0.00}m/{maxDeadEndM:0}m.");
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
