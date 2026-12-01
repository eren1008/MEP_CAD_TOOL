using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    public class AutoLifeSafetyDialog : Window
    {
        private readonly ArchPlanScanResult _scan;
        private readonly ComboBox _cmbDefaultOcc;
        private readonly CheckBox _chkSprk;
        private readonly CheckBox _chkHighRise;
        private readonly CheckBox _chkAutoWalls;
        private readonly CheckBox _chkAutoOcc;
        private readonly CheckBox _chkAutoTravel;
        private readonly CheckBox _chkAutoSymbols;
        private readonly CheckBox _chkAutoLegend;
        private readonly TextBlock _lblScanReport;

        public OccupancyProtectionProfile SelectedProfile { get; private set; }
        public bool IsSprinklered { get; private set; }
        public bool IsHighRise { get; private set; }
        public bool GenFireWalls { get; private set; }
        public bool GenOccupantLoad { get; private set; }
        public bool GenTravelPaths { get; private set; }
        public bool GenExitSymbols { get; private set; }
        public bool GenLegendAndSchedule { get; private set; }

        public AutoLifeSafetyDialog(ArchPlanScanResult scan)
        {
            _scan = scan;

            Title = "Automatic Life Safety Plan Generator (تصميم لوحة Life Safety تلقائياً)";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            MinWidth = 540;
            MaxHeight = Math.Max(640, SystemParameters.WorkArea.Height * 0.90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 28, 34));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 22, 28)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnRun = new Button
            {
                Content = "Generate Full Life Safety Sheet (توليد اللوحة كاملة)",
                Width = 315,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 160, 95)),
                Foreground = WpfBrushes.White,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnRun.Click += OnRunClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnRun);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Architectural Plan Auto-Scan → Full Life Safety Drawing",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            // Scan Summary Box
            var scanBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 41, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(70, 115, 145)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };

            _lblScanReport = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 235, 250)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Text =
                    $"Detected Plan Summary ({(scan.ExtractedFromLooseLines ? "Loose Lines Auto-Extracted!" : "Closed Polylines")}):\n" +
                    $"• Detected Rooms & Zones: {scan.AllSpaces.Count}  |  Corridors (الطرقة): {scan.Corridors.Count}\n" +
                    $"• Escape Stairs: {scan.Stairs.Count}  (Geom: {scan.GeometricStairsCount})  |  Protected Rooms: {scan.ProtectedRooms.Count}\n" +
                    $"• Architectural Doors: {scan.Doors.Count}  (Exploded Arcs: {scan.GeometricDoorsCount})  |  Walls: {scan.WallEntityCount}"
            };
            scanBox.Child = _lblScanReport;
            root.Children.Add(scanBox);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbDefaultOcc = new ComboBox { Height = 27 };
            foreach (var p in LifeSafetyCatalog.ProtectionProfiles)
                _cmbDefaultOcc.Items.Add(p.GroupTitle);
            _cmbDefaultOcc.SelectedIndex = 0;
            gAddRow(grid, 0, "Default Building Occupancy (تصنيف المبنى):", _cmbDefaultOcc);
            root.Children.Add(grid);

            var flagsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
            _chkSprk = MakeChk("Building Fully Sprinklered (مغطى بالرشاشات)", true);
            _chkSprk.Margin = new Thickness(0, 0, 18, 0);
            _chkHighRise = MakeChk("4+ Stories / High-Rise (2-HR Stairs/Shafts)", true);
            flagsRow.Children.Add(_chkSprk);
            flagsRow.Children.Add(_chkHighRise);
            root.Children.Add(flagsRow);

            root.Children.Add(new TextBlock
            {
                Text = "Automatic Deliverables to Generate (العناصر المولّدة تلقائياً):",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                Margin = new Thickness(0, 4, 0, 4)
            });

            _chkAutoWalls = MakeChk("1. Auto Fire-Rated Wall Enclosures (2-HR Stairs/Shafts/Elec/Pump & 1-HR Mech/Lobby)", true);
            _chkAutoOcc = MakeChk("2. Auto Occupant Load Tags (Circle + Room Area + Actual Persons on every room)", true);
            _chkAutoTravel = MakeChk("3. Auto X-Y Travel Distance Paths (from farthest room points to nearest 2 stairs)", true);
            _chkAutoSymbols = MakeChk("4. Auto Exit Signs (EXIT), Emergency Lights (EM) & Fire Extinguishers (FE) at Doors/Stairs", true);
            _chkAutoLegend = MakeChk("5. Auto Life Safety Requirements Table + Full Life Safety Legend next to Plan", true);

            root.Children.Add(_chkAutoWalls);
            root.Children.Add(_chkAutoOcc);
            root.Children.Add(_chkAutoTravel);
            root.Children.Add(_chkAutoSymbols);
            root.Children.Add(_chkAutoLegend);

            dock.Children.Add(root);
            Content = dock;
        }

        private void gAddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 240)),
            FontSize = 12, Margin = new Thickness(0, 3, 0, 3)
        };

        private void OnRunClick(object sender, RoutedEventArgs e)
        {
            SelectedProfile = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, _cmbDefaultOcc.SelectedIndex)];
            IsSprinklered = _chkSprk.IsChecked == true;
            IsHighRise = _chkHighRise.IsChecked == true;
            GenFireWalls = _chkAutoWalls.IsChecked == true;
            GenOccupantLoad = _chkAutoOcc.IsChecked == true;
            GenTravelPaths = _chkAutoTravel.IsChecked == true;
            GenExitSymbols = _chkAutoSymbols.IsChecked == true;
            GenLegendAndSchedule = _chkAutoLegend.IsChecked == true;
            DialogResult = true;
            Close();
        }
    }

    public class AutoLifeSafetyCommands
    {
        [CommandMethod("AUTO_LIFE_SAFETY_PLAN")]
        public void RunAutomaticLifeSafetyPlan()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            // خيار مسح اللوحة بالكامل أو تحديد منطقة المخطط بنافذة
            var pko = new PromptKeywordOptions("\nScan entire architectural drawing or select floor plan area? [All/Select] <All>: ");
            pko.Keywords.Add("All");
            pko.Keywords.Add("Select");
            pko.Keywords.Default = "All";
            pko.AllowNone = true;

            PromptResult pkr = ed.GetKeywords(pko);
            if (pkr.Status == PromptStatus.Cancel) return;

            IEnumerable<ObjectId> targetIds = null;
            if (pkr.Status == PromptStatus.OK && pkr.StringResult == "Select")
            {
                PromptSelectionResult psr = ed.GetSelection();
                if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;
                targetIds = psr.Value.GetObjectIds();
            }

            ArchPlanScanResult scan = ArchPlanScanner.Scan(db, targetIds, "B", 14.0);
            if (scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto Life Safety] No enclosed rooms (>= 1.6 m²) were detected from Polylines or loose walls. Check drawing units (mm).");
                return;
            }

            var dlg = new AutoLifeSafetyDialog(scan);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            ExecuteAutoLifeSafetySheet(db, scan, dlg);

            ed.WriteMessage(
                $"\n[Auto Life Safety] Complete! Processed {scan.AllSpaces.Count} spaces, {scan.Stairs.Count} stairs, {scan.Doors.Count} doors.");
        }

        private void ExecuteAutoLifeSafetySheet(Database db, ArchPlanScanResult scan, AutoLifeSafetyDialog dlg)
        {
            var prof = dlg.SelectedProfile;
            double maxTravelM = dlg.IsSprinklered ? prof.MaxTravelSprkM : prof.MaxTravelNonSprkM;

            // تعيين معامل الحمل الافتراضي حسب الإشغال المختار للغرف غير المصنفة بالاسم
            double defaultFactor = GetDefaultLoadFactorForProfile(prof.GroupCode);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                // 1. عزل الجدران التلقائي لكل الغرف المحمية (سلالم، مصاعد، لوبي، كهرباء، مضخات، ميكانيكا، مخازن)
                if (dlg.GenFireWalls)
                {
                    foreach (var sp in scan.ProtectedRooms)
                    {
                        FireWallRating rating = ResolveFireWallRating(sp.Kind, dlg.IsHighRise);
                        DrawFireRatedBoundaryCopy(tr, db, space, sp.Polygon, rating, sp.CleanTitle);
                    }
                }

                // 2. حساب حمل الإشغال التلقائي لكل غرفة حية (دائرة + مساحة الغرفة + عدد الأشخاص)
                if (dlg.GenOccupantLoad)
                {
                    foreach (var sp in scan.LiveRooms)
                    {
                        if (sp.AreaM2 < 2.5) continue;
                        double fac = sp.Kind == ArchSpaceKind.GenericLiveRoom ? defaultFactor : sp.OccLoadFactor;
                        string grp = sp.Kind == ArchSpaceKind.GenericLiveRoom ? prof.GroupCode : sp.OccGroupCode;
                        if (fac <= 0.1) fac = defaultFactor;

                        int persons = Math.Max(1, (int)Math.Ceiling(sp.AreaM2 / fac));
                        DrawAutoOccupantTag(tr, db, space, sp.Centroid, sp.CleanTitle, grp, fac, sp.AreaM2, persons);
                    }
                }

                // 3. مسارات الهروب التلقائية عبر الغرف وأبوابها والطرقة إلى السلالم (Travel Distance + Common Path + Dead-End)
                if (dlg.GenTravelPaths && scan.Stairs.Count > 0)
                {
                    if (scan.Corridors.Count > 0)
                    {
                        var roomInfos = new List<EgressRoomDoorInfo>();
                        int rn = 1;
                        foreach (var rm in scan.LiveRooms.Where(x => x.Kind != ArchSpaceKind.Corridor && x.AreaM2 >= 4.0))
                        {
                            Point3d rDoor = rm.ConnectedDoors.Count > 0
                                ? rm.ConnectedDoors[0].Position
                                : NearestEdgePoint(scan.Corridors[0].Centroid, rm.Polygon);
                            roomInfos.Add(new EgressRoomDoorInfo
                            {
                                Index = rn, Name = $"{rm.CleanTitle}-{rn:00}",
                                Poly = rm.Polygon, Center = rm.Centroid, HasDoor = true, DoorPoint = rDoor
                            });
                            rn++;
                        }

                        var corrInfos = scan.Corridors.Select((c, ci) => new EgressCorridorZone
                        {
                            Index = ci + 1, Name = $"CORR-{ci + 1:00}", Poly = c.Polygon, Center = c.Centroid
                        }).ToList();

                        var stairInfos = scan.Stairs.Select((st, si) => new EscapeStairInfo
                        {
                            Index = si + 1,
                            Name = $"STAIR-{si + 1:00}",
                            Poly = st.Polygon,
                            Center = st.Centroid,
                            HasDoor = true,
                            DoorPoint = st.ConnectedDoors.Count > 0
                                ? st.ConnectedDoors[0].Position
                                : NearestEdgePoint(scan.Corridors[0].Centroid, st.Polygon)
                        }).ToList();

                        var sol = WorstCaseTravelSolver.SolveCorridorAndRoomsNetwork(
                            scan.OuterFloor?.Polygon ?? scan.Corridors[0].Polygon,
                            roomInfos, corrInfos, stairInfos, 300.0);

                        for (int ri = 0; ri < sol.Routes.Count; ri++)
                        {
                            var rt = sol.Routes[ri];
                            if (rt.PathPoints.Count < 2) continue;
                            bool pass = rt.TotalLengthM <= maxTravelM + 0.05;
                            short col = !pass ? (short)1 : (ri == 0 ? (short)3 : (short)30);
                            string lyr = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                            var pl = new DbPolyline(rt.PathPoints.Count);
                            for (int k = 0; k < rt.PathPoints.Count; k++)
                                pl.AddVertexAt(k, new Point2d(rt.PathPoints[k].X, rt.PathPoints[k].Y), 0, ri == 0 ? 40.0 : 28.0, ri == 0 ? 40.0 : 28.0);
                            pl.Layer = lyr;
                            pl.ColorIndex = col;
                            space.AppendEntity(pl);
                            tr.AddNewlyCreatedDBObject(pl, true);

                            LifeSafetyCatalog.AttachXData(tr, db, pl, "TRAVEL_PATH", ri == 0 ? "PRIMARY" : "SECONDARY",
                                $"{sol.OriginRoomName}->{rt.StairName}", rt.TotalLengthM, maxTravelM);

                            Point3d mid = rt.PathPoints[rt.PathPoints.Count / 2];
                            AddTxt(tr, space, $"{sol.OriginRoomName}->{rt.StairName}: {rt.TotalLengthM:0.0}m [{(pass ? "OK" : "EXCEEDS!")}]",
                                mid + new Vector3d(0, 140.0, 0), 95.0, AttachmentPoint.BottomCenter, col);
                        }

                        if (sol.MaxDeadEndM > 0.3 && sol.DeadEndPoints.Count >= 2)
                        {
                            double maxDeM = dlg.IsSprinklered ? prof.MaxDeadEndSprkM : prof.MaxDeadEndNonSprkM;
                            bool dePass = sol.MaxDeadEndM <= maxDeM + 0.05;
                            var dePl = new DbPolyline(sol.DeadEndPoints.Count);
                            for (int k = 0; k < sol.DeadEndPoints.Count; k++)
                                dePl.AddVertexAt(k, new Point2d(sol.DeadEndPoints[k].X, sol.DeadEndPoints[k].Y), 0, 30.0, 30.0);
                            dePl.Layer = dePass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;
                            dePl.ColorIndex = dePass ? (short)6 : (short)1;
                            space.AppendEntity(dePl);
                            tr.AddNewlyCreatedDBObject(dePl, true);
                            LifeSafetyCatalog.AttachXData(tr, db, dePl, "DEAD_END", "DEAD-END", $"DE: {sol.MaxDeadEndM:0.00}m", sol.MaxDeadEndM, maxDeM);
                            AddTxt(tr, space, $"DEAD-END: {sol.MaxDeadEndM:0.0}m [{(dePass ? "OK" : "EXCEEDS!")}]",
                                sol.DeadEndPoints[0] + new Vector3d(0, -180.0, 0), 95.0, AttachmentPoint.TopCenter, dePass ? (short)6 : (short)1);
                        }
                    }
                    else
                    {
                        var criticalRooms = scan.LiveRooms
                            .Where(r => r.AreaM2 >= 8.0)
                            .OrderByDescending(r => r.AreaM2)
                            .Take(6)
                            .ToList();

                        int pIdx = 1;
                        foreach (var room in criticalRooms)
                        {
                            Point3d worstPt = FindFarthestCornerFromStairs(room, scan.Stairs);
                            DrawAutoTravelRoutes(tr, db, space, scan.OuterFloor?.Polygon ?? room.Polygon, scan.Stairs, worstPt, $"P-{pIdx:00}", maxTravelM);
                            pIdx++;
                        }
                    }
                }

                // 4. رموز الهروب والسلامة التلقائية (EXIT / EM / FE) عند السلالم والأبواب
                if (dlg.GenExitSymbols)
                {
                    ObjectId exitId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_EXIT", () => BuildMiniLifeSymbol(LifeSafetySymbolType.EXIT));
                    ObjectId emId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_EM", () => BuildMiniLifeSymbol(LifeSafetySymbolType.EM));
                    ObjectId feId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "LS_SYM_FE", () => BuildMiniLifeSymbol(LifeSafetySymbolType.FE));

                    // عند كل سلم هروب نضع علامة EXIT + كشاف طوارئ EM + طفاية حريق FE
                    foreach (var st in scan.Stairs)
                    {
                        Point3d exitPos = new Point3d(st.Centroid.X, st.MinY - 220.0, 0.0);
                        AppendLsBlock(tr, db, space, exitId, exitPos, 0.0, "EXIT");
                        AppendLsBlock(tr, db, space, emId, new Point3d(st.Centroid.X, st.MaxY + 200.0, 0.0), 0.0, "EM");
                        AppendLsBlock(tr, db, space, feId, new Point3d(st.MaxX + 220.0, st.Centroid.Y, 0.0), 0.0, "FE");
                    }

                    // عند الأبواب المعمارية المكتشفة نضع علامات EXIT (بحد أقصى بدون تكدس < 2.5م)
                    var placedExitPts = new List<Point3d>();
                    foreach (var st in scan.Stairs) placedExitPts.Add(st.Centroid);

                    foreach (var door in scan.Doors)
                    {
                        if (placedExitPts.Any(p => p.DistanceTo(door.Position) < 2500.0)) continue;
                        AppendLsBlock(tr, db, space, exitId, door.Position + new Vector3d(0, 180.0, 0), door.Rotation, "EXIT");
                        placedExitPts.Add(door.Position);
                    }
                }

                tr.Commit();
            }

            // 5. توليد الـ Life Safety Legend التلقائي بجانب المخطط بالكامل
            if (dlg.GenLegendAndSchedule)
            {
                Point3d legendPt = new Point3d(scan.PlanMaxX + 1200.0, scan.PlanMaxY, 0.0);
                var rows = MepLegendScanner.ScanDrawing(db, LegendSection.LifeSafety, forceStandard: false);
                MepLegendDrawer.DrawLegendTable(db, legendPt, "AUTO LIFE SAFETY & EGRESS LEGEND", rows);
            }
        }

        private static FireWallRating ResolveFireWallRating(ArchSpaceKind kind, bool highRise)
        {
            switch (kind)
            {
                case ArchSpaceKind.ExitStair:
                case ArchSpaceKind.ElevatorShaft:
                    return highRise ? FireWallRating.Hour2 : FireWallRating.Hour1;
                case ArchSpaceKind.ElectricalRoom:
                case ArchSpaceKind.FirePumpRoom:
                    return FireWallRating.Hour2;
                case ArchSpaceKind.ElevatorLobby:
                case ArchSpaceKind.MechanicalRoom:
                case ArchSpaceKind.StorageRoom:
                    return FireWallRating.Hour1;
                default:
                    return FireWallRating.SmokeBarrier;
            }
        }

        private static double GetDefaultLoadFactorForProfile(string groupCode)
        {
            switch (groupCode)
            {
                case "A": return 1.40;
                case "I-2": return 11.10;
                case "E": return 1.90;
                case "M": return 5.60;
                case "R": return 18.60;
                case "S": return 18.60;
                case "F-H": return 9.30;
                default: return 14.00;
            }
        }

        private static void DrawFireRatedBoundaryCopy(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            List<Point2d> poly,
            FireWallRating rating,
            string label)
        {
            string layer = LifeSafetyCatalog.GetWallLayer(rating);
            short color = LifeSafetyCatalog.GetWallColor(rating);
            string code = LifeSafetyCatalog.GetWallCode(rating);

            var pl = new DbPolyline(poly.Count);
            for (int i = 0; i < poly.Count; i++)
                pl.AddVertexAt(i, poly[i], 0.0, 48.0, 48.0);
            pl.Closed = true;
            pl.Layer = layer;
            pl.ColorIndex = color;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);

            double totalLenM = pl.Length / 1000.0;
            LifeSafetyCatalog.AttachXData(tr, db, pl, "FIRE_WALL", code, $"{code} - {label}", totalLenM, 0.0);

            int slashCount = Math.Max(1, (int)rating);
            double step = 900.0;
            double tickHalf = 110.0;

            for (int i = 0; i < poly.Count; i++)
            {
                Point3d a = new Point3d(poly[i].X, poly[i].Y, 0.0);
                Point3d b = new Point3d(poly[(i + 1) % poly.Count].X, poly[(i + 1) % poly.Count].Y, 0.0);
                double segLen = a.DistanceTo(b);
                if (segLen < 200.0) continue;

                Vector3d dir = (b - a).GetNormal();
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                Vector3d slant = (perp + dir * 0.55).GetNormal() * tickHalf;

                for (double d = step * 0.5; d < segLen - 80.0; d += step)
                {
                    Point3d c = a + dir * d;
                    double spacing = 55.0;
                    double startOff = -((slashCount - 1) * spacing) * 0.5;
                    for (int k = 0; k < slashCount; k++)
                    {
                        Point3d pos = c + dir * (startOff + k * spacing);
                        var tk = new Line(pos - slant, pos + slant) { Layer = layer, ColorIndex = color };
                        space.AppendEntity(tk);
                        tr.AddNewlyCreatedDBObject(tk, true);
                    }
                }
            }

            SprinklerPolygonCalculator.GetBounds(poly, out double x1, out double y1, out double x2, out double y2);
            var mt = new MText
            {
                Layer = LifeSafetyCatalog.TagLayer,
                Location = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0),
                TextHeight = 115.0,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = color,
                Contents = $"{label}\\P({code} FIRE BARRIER)"
            };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }

        private static void DrawAutoOccupantTag(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d center, string title, string grpCode, double factor, double areaM2, int persons)
        {
            // ضبط حجم الرمز ديناميكياً ليناسب الغرف الصغيرة والكبيرة
            double scale = areaM2 < 20.0 ? 0.65 : areaM2 > 120.0 ? 1.15 : 0.90;
            double r = 240.0 * scale;
            double boxX1 = center.X + r + 45.0 * scale;
            double boxX2 = center.X + r + 1020.0 * scale;
            double topY = center.Y + r;
            double botY = center.Y - r;
            double pBot = botY - 210.0 * scale;

            var cOuter = new Circle(center, Vector3d.ZAxis, r) { Layer = LifeSafetyCatalog.OccLoadLayer, ColorIndex = 4 };
            space.AppendEntity(cOuter);
            tr.AddNewlyCreatedDBObject(cOuter, true);

            LifeSafetyCatalog.AttachXData(tr, db, cOuter, "OCC_LOAD", grpCode, $"{title} ({factor:0.00} m²/P)", areaM2, persons);

            AddTxt(tr, space, $"{factor:0.00}", new Point3d(center.X, center.Y + 45.0 * scale, 0), 92.0 * scale, AttachmentPoint.MiddleCenter, 7);
            AddTxt(tr, space, "m²/P", new Point3d(center.X, center.Y - 62.0 * scale, 0), 75.0 * scale, AttachmentPoint.MiddleCenter, 4);

            AddLn(tr, space, center.X + r, center.Y, boxX1, center.Y, 4);
            AddBox(tr, space, boxX1, botY, boxX2, topY, 10.0 * scale, 4);
            AddLn(tr, space, boxX1, center.Y, boxX2, center.Y, 4);

            double midX = (boxX1 + boxX2) * 0.5;
            AddTxt(tr, space, $"{title} [{grpCode}]", new Point3d(midX, (center.Y + topY) * 0.5, 0), 82.0 * scale, AttachmentPoint.MiddleCenter, 2);
            AddTxt(tr, space, $"Area: {areaM2:0.0} m²", new Point3d(midX, (center.Y + botY) * 0.5, 0), 88.0 * scale, AttachmentPoint.MiddleCenter, 7);

            AddBox(tr, space, center.X - r, pBot, boxX2, botY - 20.0 * scale, 12.0 * scale, 3);
            AddTxt(tr, space, $"OCCUPANTS: {persons} P", new Point3d((center.X - r + boxX2) * 0.5, (pBot + botY - 20.0 * scale) * 0.5, 0), 92.0 * scale, AttachmentPoint.MiddleCenter, 3);
        }

        private static Point3d FindFarthestCornerFromStairs(DetectedArchSpace room, List<DetectedArchSpace> stairs)
        {
            Point3d bestPt = room.Centroid;
            double maxMinDist = -1.0;

            foreach (Point2d v in room.Polygon)
            {
                // إزاحة بسيطة 450 مم للداخل عن الركن
                Vector3d toC = (room.Centroid - new Point3d(v.X, v.Y, 0.0));
                Point3d testPt = toC.Length > 600.0
                    ? new Point3d(v.X, v.Y, 0.0) + toC.GetNormal() * 450.0
                    : room.Centroid;

                double minD = stairs.Min(s => testPt.DistanceTo(s.Centroid));
                if (minD > maxMinDist)
                {
                    maxMinDist = minD;
                    bestPt = testPt;
                }
            }
            return bestPt;
        }

        private static void DrawAutoTravelRoutes(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point2d> floorPoly, List<DetectedArchSpace> stairs,
            Point3d personPt, string pTag, double maxTravelM)
        {
            var ranked = new List<(DetectedArchSpace Stair, Point3d Target, Point3d Elbow, double DxM, double DyM, double TotM)>();
            foreach (var st in stairs)
            {
                Point3d target = NearestEdgePoint(personPt, st.Polygon);
                double dx = Math.Abs(target.X - personPt.X) / 1000.0;
                double dy = Math.Abs(target.Y - personPt.Y) / 1000.0;
                Point3d elA = new Point3d(target.X, personPt.Y, 0.0);
                Point3d elB = new Point3d(personPt.X, target.Y, 0.0);
                bool aIn = SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(elA.X, elA.Y), floorPoly);
                ranked.Add((st, target, aIn ? elA : elB, dx, dy, dx + dy));
            }

            var top2 = ranked.OrderBy(r => r.TotM).Take(2).ToList();
            for (int i = 0; i < top2.Count; i++)
            {
                var rt = top2[i];
                bool pass = rt.TotM <= maxTravelM + 0.05;
                short col = !pass ? (short)1 : (i == 0 ? (short)3 : (short)30);
                string lyr = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                var pl = new DbPolyline(3);
                pl.AddVertexAt(0, new Point2d(personPt.X, personPt.Y), 0, 30.0, 30.0);
                pl.AddVertexAt(1, new Point2d(rt.Elbow.X, rt.Elbow.Y), 0, 30.0, 30.0);
                pl.AddVertexAt(2, new Point2d(rt.Target.X, rt.Target.Y), 0, 30.0, 30.0);
                pl.Layer = lyr;
                pl.ColorIndex = col;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);

                LifeSafetyCatalog.AttachXData(tr, db, pl, "TRAVEL_PATH", i == 0 ? "PRIMARY" : "SECONDARY", $"{pTag}->{rt.Stair.CleanTitle}", rt.TotM, maxTravelM);

                Point3d mid = rt.Elbow + ((rt.Target - rt.Elbow) * 0.5);
                string status = pass ? "OK" : "EXCEEDS!";
                AddTxt(tr, space, $"{pTag}: X({rt.DxM:0.0})+Y({rt.DyM:0.0})={rt.TotM:0.0}m [{status}]", mid + new Vector3d(0, 120.0, 0), 95.0, AttachmentPoint.BottomCenter, col);
            }
        }

        private static Point3d NearestEdgePoint(Point3d p, List<Point2d> poly)
        {
            Point2d p2 = new Point2d(p.X, p.Y);
            Point2d best = poly[0];
            double bestD = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2d a = poly[i], b = poly[(i + 1) % poly.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y, lsq = dx * dx + dy * dy;
                double t = lsq < 1e-9 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((p2.X - a.X) * dx + (p2.Y - a.Y) * dy) / lsq));
                Point2d c = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = p2.GetDistanceTo(c);
                if (d < bestD) { bestD = d; best = c; }
            }
            return new Point3d(best.X, best.Y, 0.0);
        }

        private static void AppendLsBlock(
            Transaction tr, Database db, BlockTableRecord space, ObjectId blkDefId, Point3d pos, double rot, string symCode)
        {
            var br = new BlockReference(pos, blkDefId) { Rotation = rot, Layer = LifeSafetyCatalog.SymbolLayer };
            space.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            LifeSafetyCatalog.AttachXData(tr, db, br, "LS_SYMBOL", symCode, symCode, 0.0, 0.0);
        }

        private static List<Entity> BuildMiniLifeSymbol(LifeSafetySymbolType type)
        {
            var ents = new List<Entity>();
            if (type == LifeSafetySymbolType.EXIT)
            {
                var pl = MakeRectLocal(-240, -95, 240, 95, 14.0);
                ents.Add(pl);
                FireAlarmGeometryBuilder.AddArrow(ents, 80, 0, 210, 0, 50.0, false, 3);
                ents.Add(new MText { Layer = "0", Location = new Point3d(-60, 0, 0), TextHeight = 88.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = 3, Contents = "EXIT" });
            }
            else if (type == LifeSafetySymbolType.EM)
            {
                ents.Add(MakeRectLocal(-140, -60, 140, 60, 12.0));
                ents.Add(new Circle(new Point3d(-80, 90, 0), Vector3d.ZAxis, 35.0) { Layer = "0" });
                ents.Add(new Circle(new Point3d(80, 90, 0), Vector3d.ZAxis, 35.0) { Layer = "0" });
                ents.Add(new MText { Layer = "0", Location = Point3d.Origin, TextHeight = 62.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = 3, Contents = "EM" });
            }
            else
            {
                ents.Add(new Circle(Point3d.Origin, Vector3d.ZAxis, 115.0) { Layer = "0", ColorIndex = 1 });
                ents.Add(new MText { Layer = "0", Location = Point3d.Origin, TextHeight = 75.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = 1, Contents = "FE" });
            }
            return ents;
        }

        private static DbPolyline MakeRectLocal(double x1, double y1, double x2, double y2, double thick)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = "0";
            return pl;
        }

        private static void AddBox(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short col)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = LifeSafetyCatalog.OccLoadLayer;
            pl.ColorIndex = col;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddLn(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, short col)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { Layer = LifeSafetyCatalog.OccLoadLayer, ColorIndex = col };
            space.AppendEntity(l);
            tr.AddNewlyCreatedDBObject(l, true);
        }

        private static void AddTxt(Transaction tr, BlockTableRecord space, string txt, Point3d loc, double h, AttachmentPoint att, short col)
        {
            var mt = new MText { Layer = LifeSafetyCatalog.TagLayer, Location = loc, TextHeight = h, Attachment = att, ColorIndex = col, Contents = txt };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }
    }
}
