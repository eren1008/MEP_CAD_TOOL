using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public class AutoFirePlanDialog : Window
    {
        private readonly ComboBox _cmbHazard;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtPipeElv;
        private readonly CheckBox _chkDrawPipes;
        private readonly CheckBox _chkDoubleLine;
        private readonly CheckBox _chkCleanAgentElec;
        private readonly CheckBox _chkPlaceFhcZcv;
        private readonly CheckBox _chkLegend;

        public string HazardName { get; private set; } = "Ordinary Hazard";
        public double MaxSpacingXM { get; private set; }
        public double MaxSpacingYM { get; private set; }
        public double PipeElevationMm { get; private set; }
        public bool AutoDrawPipes { get; private set; }
        public bool DoubleLinePipes { get; private set; }
        public bool ProtectElecWithCleanAgent { get; private set; }
        public bool PlaceFhcAndZcv { get; private set; }
        public bool GenerateFireLegend { get; private set; }

        public AutoFirePlanDialog(ArchPlanScanResult scan, int wetRoomCount, int elecCount)
        {
            Title = "Automatic Fire Fighting Plan Designer (تصميم الحريق التلقائي للمخطط)";
            Width = 590;
            SizeToContent = SizeToContent.Height;
            MinWidth = 530;
            MaxHeight = Math.Max(640, SystemParameters.WorkArea.Height * 0.90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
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
                Content = "Generate Full Fire Fighting Plan (رسم شبكة الحريق كاملة)",
                Width = 335,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(205, 45, 45)),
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
                Text = "Automatic Fire Fighting Plan Design (NFPA 13 / 14 / SBC 801)",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 115, 115)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var scanBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 42, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(185, 70, 70)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };
            scanBox.Child = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(230, 235, 245)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Text =
                    $"Architectural Plan Scan ({(scan.ExtractedFromLooseLines ? "Auto-Extracted from Loose Lines" : "Closed Polylines")}):\n" +
                    $"• Wet Sprinkler Rooms Detected: {wetRoomCount} Rooms\n" +
                    $"• Electrical / Server Rooms (Auto Clean Agent / No-Water): {elecCount} Rooms\n" +
                    $"• Corridors: {scan.Corridors.Count}  |  Escape Stairs (FHC/ZCV): {scan.Stairs.Count}  |  Doors: {scan.Doors.Count}"
            };
            root.Children.Add(scanBox);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbHazard = new ComboBox { Height = 26 };
            _cmbHazard.Items.Add("Ordinary Hazard (Max 12.1 m²/spk — Smax 3.4m)");
            _cmbHazard.Items.Add("Light Hazard (Max 18.6 m²/spk — Smax 4.1m)");
            _cmbHazard.Items.Add("Extra Hazard (Max 9.3 m²/spk — Smax 3.0m)");
            _cmbHazard.SelectedIndex = 0;
            _cmbHazard.SelectionChanged += (s, e) =>
            {
                if (_cmbHazard.SelectedIndex == 0) { HazardName = "Ordinary Hazard"; _txtMaxSx.Text = "3.40"; _txtMaxSy.Text = "3.40"; }
                else if (_cmbHazard.SelectedIndex == 1) { HazardName = "Light Hazard"; _txtMaxSx.Text = "4.10"; _txtMaxSy.Text = "4.10"; }
                else { HazardName = "Extra Hazard"; _txtMaxSx.Text = "3.00"; _txtMaxSy.Text = "3.00"; }
            };
            AddRow(grid, r++, "Default Fire Hazard Class:", _cmbHazard);

            _txtMaxSx = MakeBox("3.40");
            AddRow(grid, r++, "Exact Sprinkler Spacing Sx (m) [حسب المستخدم]:", _txtMaxSx);

            _txtMaxSy = MakeBox("3.40");
            AddRow(grid, r++, "Exact Sprinkler Spacing Sy (m) [حسب المستخدم]:", _txtMaxSy);

            _txtPipeElv = MakeBox("3100");
            AddRow(grid, r++, "Fire Pipe Elevation CL (mm):", _txtPipeElv);

            root.Children.Add(grid);

            _chkDrawPipes = MakeChk("Auto-Draw Branch & Cross-Main Pipes w/ Elbows, Tees & Reducers (NFPA 13)", true);
            _chkDoubleLine = MakeChk("Draw Pipes as Double-Line (True Steel OD)", true);
            _chkCleanAgentElec = MakeChk("Auto-Protect Electrical / Server Rooms with FM-200 / CO2 Nozzles (Skip Water)", true);
            _chkPlaceFhcZcv = MakeChk("Auto-Place Fire Hose Cabinets (FHC) & ZCV Assembly at Escape Stairs", true);
            _chkLegend = MakeChk("Auto-Generate Fire Fighting Legend next to Plan", true);

            root.Children.Add(_chkDrawPipes);
            root.Children.Add(_chkDoubleLine);
            root.Children.Add(_chkCleanAgentElec);
            root.Children.Add(_chkPlaceFhcZcv);
            root.Children.Add(_chkLegend);

            dock.Children.Add(root);
            Content = dock;
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 240)),
            FontSize = 12, Margin = new Thickness(0, 3, 0, 3)
        };

        private void OnRunClick(object sender, RoutedEventArgs e)
        {
            MaxSpacingXM = ParsePos(_txtMaxSx.Text, 3.40);
            MaxSpacingYM = ParsePos(_txtMaxSy.Text, 3.40);
            PipeElevationMm = ParsePos(_txtPipeElv.Text, 3100.0);
            AutoDrawPipes = _chkDrawPipes.IsChecked == true;
            DoubleLinePipes = _chkDoubleLine.IsChecked == true;
            ProtectElecWithCleanAgent = _chkCleanAgentElec.IsChecked == true;
            PlaceFhcAndZcv = _chkPlaceFhcZcv.IsChecked == true;
            GenerateFireLegend = _chkLegend.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    public class AutoFireFightingPlanCommands
    {
        [CommandMethod("AUTO_FIRE_PLAN")]
        public void RunAutomaticFireFightingPlan()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            var pko = new PromptKeywordOptions("\nScan entire architectural plan or select floor area for Fire Fighting? [All/Select] <All>: ");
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
                ed.WriteMessage("\n[Auto Fire Plan] No enclosed rooms were detected from Polylines or loose walls. Check drawing units (mm).");
                return;
            }

            var elecRooms = scan.AllSpaces.Where(s => s.Kind == ArchSpaceKind.ElectricalRoom).ToList();
            var wetRooms = scan.AllSpaces.Where(s =>
                s.Kind != ArchSpaceKind.ElectricalRoom &&
                s.Kind != ArchSpaceKind.ElevatorShaft &&
                s.Kind != ArchSpaceKind.ExitStair &&
                s.AreaM2 >= 2.0).ToList();

            var dlg = new AutoFirePlanDialog(scan, wetRooms.Count, elecRooms.Count);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            int totalSprinklers = 0;
            int fhcPlaced = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                string pipeLayer = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");

                ObjectId spkBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "MEP_SPK_PEND_0",
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(SprinklerType.PEND, 0.0, isPreview: false));

                // 1. توزيع الرشاشات وشبكة المواسير بالكيعان والمشتركات داخل كل غرفة مائية
                foreach (var room in wetRooms)
                {
                    var calc = SprinklerPolygonCalculator.ComputeGridExactSpacing(room.Polygon, dlg.MaxSpacingXM, dlg.MaxSpacingYM);
                    if (calc.TotalCount == 0) continue;

                    foreach (Point2d pt in calc.Points)
                    {
                        var br = new BlockReference(new Point3d(pt.X, pt.Y, 0.0), spkBlkId)
                        {
                            Layer = PipeAccessoriesBuilder.SprinklerLayer
                        };
                        space.AppendEntity(br);
                        tr.AddNewlyCreatedDBObject(br, true);

                        PipeAccessoryXDataHelper.Attach(
                            tr, db, br, "SPRINKLER", "PEND", "SPK-PEND", 0.0, calc.CoveragePerSprinklerM2);
                        totalSprinklers++;
                    }

                    if (dlg.AutoDrawPipes && calc.RowGroups.Count > 0)
                    {
                        DrawRoomSprinklerTree(tr, db, space, room.Polygon, calc, pipeLayer, dlg.PipeElevationMm, dlg.DoubleLinePipes);
                    }
                }

                // 2. حماية غرف الكهرباء والسيرفرات بأنظمة الغاز النظيف (FM-200) بدلاً من الماء
                if (dlg.ProtectElecWithCleanAgent && elecRooms.Count > 0)
                {
                    ObjectId nozId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "MEP_GNOZ_FM200_360",
                        () => FireSuppressionBuilder.BuildGasNozzleLocal(GasSystemType.FM200, true, isPreview: false));
                    ObjectId cylId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "MEP_GAS_FM200_2",
                        () => FireSuppressionBuilder.BuildGasCylinderLocal(GasSystemType.FM200, 2, isPreview: false));

                    int bankNo = 1;
                    foreach (var er in elecRooms)
                    {
                        var nozRef = new BlockReference(er.Centroid, nozId) { Layer = FireSuppressionBuilder.GasEquipLayer };
                        space.AppendEntity(nozRef);
                        tr.AddNewlyCreatedDBObject(nozRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, nozRef, "GAS_NOZZLE", "FM200", "FM200-NOZ (360°)", 360.0, 0.0);

                        Point3d cylPt = new Point3d(er.MinX + 450.0, er.MinY + 350.0, 0.0);
                        var cylRef = new BlockReference(cylPt, cylId) { Layer = FireSuppressionBuilder.GasEquipLayer };
                        space.AppendEntity(cylRef);
                        tr.AddNewlyCreatedDBObject(cylRef, true);
                        PipeAccessoryXDataHelper.Attach(tr, db, cylRef, "GAS_CYL", "FM200", $"FM200-BANK-{bankNo:00}", 2.0, 120.0);

                        var tag = new MText
                        {
                            Layer = PipeCatalog.PipeTagLayer,
                            Location = er.Centroid + new Vector3d(0, 240.0, 0),
                            TextHeight = 105.0,
                            Attachment = AttachmentPoint.BottomCenter,
                            ColorIndex = 210,
                            Contents = $"FM-200 CLEAN AGENT ZONE\\P(NO WATER SPRINKLERS)"
                        };
                        space.AppendEntity(tag);
                        tr.AddNewlyCreatedDBObject(tag, true);
                        bankNo++;
                    }
                }

                // 3. وضع صناديق الحريق FHC عند كل سلم هروب + مجموعة ZCV عند أول سلم رئيسي
                if (dlg.PlaceFhcAndZcv)
                {
                    ObjectId fhcId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "MEP_FEQ_FHC_V2",
                        () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.FHC, isPreview: false));
                    ObjectId zcvId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, "MEP_FEQ_ZCV_V2",
                        () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.ZCV, isPreview: false));

                    var anchorPoints = scan.Stairs.Count > 0
                        ? scan.Stairs.Select(s => new Point3d(s.Centroid.X, s.MinY - 260.0, 0.0)).ToList()
                        : new List<Point3d> { new Point3d(scan.PlanMinX + 600.0, scan.PlanMinY + 600.0, 0.0) };

                    for (int i = 0; i < anchorPoints.Count; i++)
                    {
                        Point3d pt = anchorPoints[i];
                        var fhcRef = new BlockReference(pt, fhcId) { Layer = PipeAccessoriesBuilder.FireEqLayer };
                        space.AppendEntity(fhcRef);
                        tr.AddNewlyCreatedDBObject(fhcRef, true);
                        fhcPlaced++;
                        PipeAccessoryXDataHelper.Attach(tr, db, fhcRef, "FIRE_EQUIP", "FHC", $"FHC-{fhcPlaced:00}", 0.0, 0.0);

                        var fTag = new MText
                        {
                            Layer = PipeCatalog.PipeTagLayer,
                            Location = pt + new Vector3d(0, 230.0, 0),
                            TextHeight = 100.0,
                            Attachment = AttachmentPoint.BottomCenter,
                            Contents = $"FHC-{fhcPlaced:00}"
                        };
                        space.AppendEntity(fTag);
                        tr.AddNewlyCreatedDBObject(fTag, true);

                        if (i == 0)
                        {
                            Point3d zcvPt = pt + new Vector3d(1350.0, 0, 0);
                            var zcvRef = new BlockReference(zcvPt, zcvId) { Layer = PipeAccessoriesBuilder.FireEqLayer };
                            space.AppendEntity(zcvRef);
                            tr.AddNewlyCreatedDBObject(zcvRef, true);
                            PipeAccessoryXDataHelper.Attach(tr, db, zcvRef, "ZCV", "ZCV", "ZCV-01 (DN100)", 100.0, 0.0);

                            var zTag = new MText
                            {
                                Layer = PipeCatalog.PipeTagLayer,
                                Location = zcvPt + new Vector3d(0, 410.0, 0),
                                TextHeight = 105.0,
                                Attachment = AttachmentPoint.BottomCenter,
                                Contents = "ZCV-01 (DN100)"
                            };
                            space.AppendEntity(zTag);
                            tr.AddNewlyCreatedDBObject(zTag, true);
                        }
                    }
                }

                tr.Commit();
            }

            if (dlg.GenerateFireLegend)
            {
                Point3d legPt = new Point3d(scan.PlanMaxX + 1200.0, scan.PlanMaxY, 0.0);
                var rows = MepLegendScanner.ScanDrawing(db, LegendSection.FireFighting, forceStandard: false);
                MepLegendDrawer.DrawLegendTable(db, legPt, "AUTO FIRE FIGHTING & GAS LEGEND", rows);
            }

            ed.WriteMessage(
                $"\n[Auto Fire Plan] Complete! Placed {totalSprinklers} sprinklers across {wetRooms.Count} wet rooms, " +
                $"{elecRooms.Count} Clean Agent rooms, {fhcPlaced} FHC(s), and ZCV-01.");
        }

        private static void DrawRoomSprinklerTree(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point2d> polyPts, SprinklerGridCalculation calc,
            string pipeLayer, double pipeElvMm, bool doubleLine)
        {
            SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);

            var rows = calc.RowGroups
                .Select(g => g.OrderBy(p => p.X).ToList())
                .Where(g => g.Count > 0)
                .OrderBy(g => g[0].Y)
                .ToList();
            int numRows = rows.Count;
            if (numRows == 0) return;

            var branchDns = new double[numRows];
            var mainDnBelow = new double[numRows];
            int cumSpk = 0;
            for (int r = numRows - 1; r >= 0; r--)
            {
                branchDns[r] = SprinklerPolygonCalculator.GetNfpaPipeDn(rows[r].Count);
                cumSpk += rows[r].Count;
                mainDnBelow[r] = Math.Max(branchDns[r], SprinklerPolygonCalculator.GetNfpaPipeDn(cumSpk));
            }

            double maxMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, mainDnBelow[0]);
            double minSpkX = rows.Min(g => g[0].X);
            double mainX = Math.Max(minX + maxMainOd * 0.65 + 40.0, minSpkX - Math.Max(260.0, maxMainOd * 1.8));
            if (mainX > minSpkX - 160.0) mainX = minSpkX - 180.0;

            var nodeBotY = new double[numRows];
            var nodeTopY = new double[numRows];
            var brStartX = new double[numRows];

            for (int r = 0; r < numRows; r++)
            {
                double rowY = rows[r][0].Y;
                double firstSpkX = rows[r][0].X;
                double mainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, mainDnBelow[r]);
                double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, branchDns[r]);

                if (r == numRows - 1)
                {
                    double rc = Math.Max(doubleLine ? mainOd * 0.62 : 35.0, Math.Min(mainOd * 1.2, Math.Max(55.0, firstSpkX - mainX - 65.0)));
                    Point3d t1 = new Point3d(mainX, rowY - rc, 0.0);
                    Point3d t2 = new Point3d(mainX + rc, rowY, 0.0);
                    var ents = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbow(ents, Vector3d.YAxis, Vector3d.XAxis, t1, t2, mainOd, rc, PipeMaterial.SteelFire, pipeLayer, doubleLine, false, 1);
                    foreach (var e in ents) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    nodeBotY[r] = t1.Y;
                    nodeTopY[r] = rowY;
                    brStartX[r] = t2.X;
                }
                else
                {
                    var ents = new List<Entity>();
                    PipeTeeMetrics tm = PipeGeometryBuilder.BuildPipeTee90(ents, new Point3d(mainX, rowY, 0.0), Vector3d.YAxis, Vector3d.XAxis, mainOd, brOd, pipeLayer, doubleLine, false, 1);
                    foreach (var e in ents) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                    nodeBotY[r] = rowY - tm.BodyHalfLen;
                    nodeTopY[r] = rowY + tm.BodyHalfLen;
                    brStartX[r] = mainX + tm.BranchOutletDist;
                }
            }

            // Cross-Main vertical segments
            for (int r = 0; r < numRows - 1; r++)
            {
                double yA = nodeTopY[r], yB = nodeBotY[r + 1];
                if (yB <= yA + 5.0) continue;
                PipeGeometryBuilder.AppendStraightPipeSegment(
                    tr, db, space, new Point3d(mainX, yA, 0), new Point3d(mainX, yB, 0),
                    PipeMaterial.SteelFire, "FF", mainDnBelow[r + 1], pipeElvMm, doubleLine, addTag: (r == 0));
            }

            // Branch horizontal segments
            for (int r = 0; r < numRows; r++)
            {
                var rowPts = rows[r];
                double rowY = rowPts[0].Y;
                if (rowPts[0].X > brStartX[r] + 4.0)
                {
                    PipeGeometryBuilder.AppendStraightPipeSegment(
                        tr, db, space, new Point3d(brStartX[r], rowY, 0), new Point3d(rowPts[0].X, rowY, 0),
                        PipeMaterial.SteelFire, "FF", branchDns[r], pipeElvMm, doubleLine, addTag: false);
                }
                for (int i = 0; i < rowPts.Count - 1; i++)
                {
                    double dn = SprinklerPolygonCalculator.GetNfpaPipeDn(rowPts.Count - (i + 1));
                    PipeGeometryBuilder.AppendStraightPipeSegment(
                        tr, db, space, new Point3d(rowPts[i].X, rowY, 0), new Point3d(rowPts[i + 1].X, rowY, 0),
                        PipeMaterial.SteelFire, "FF", dn, pipeElvMm, doubleLine, addTag: (r == 0 && i == 0));
                }
            }
        }
    }
}
