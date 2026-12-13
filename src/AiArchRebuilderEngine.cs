using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfWindow = System.Windows.Window;

namespace HvacDuctPlugin
{
    // =========================================================================
    // 1. نافذة إعدادات إعادة بناء المعماري النظيف (Phase 1 Setup Dialog — Dark WPF)
    // =========================================================================
    public class AiArchRebuildOptionsDialog : WpfWindow
    {
        private readonly ComboBox _cmbSelMode;
        private readonly TextBox _txtLayerFilter;
        private readonly TextBox _txtGapTol;
        private readonly CheckBox _chkAutoWallThk;
        private readonly ComboBox _cmbWallThk;
        private readonly ComboBox _cmbOcc;
        private readonly CheckBox _chkDeleteOriginal;

        public CleanArchRebuildOptions Options { get; private set; }

        private static readonly (string Code, string Label, double Factor)[] OccPresets =
        {
            ("B", "B — Business / Offices (مكاتب وإداري)", 9.3),
            ("A-2", "A-2 — Assembly / Dining (تجمعات / مطاعم)", 1.4),
            ("M", "M — Mercantile / Retail (تجاري ومعارض)", 5.6),
            ("E", "E — Educational (تعليمي)", 1.9),
            ("I-2", "I-2 — Healthcare / Hospital (مستشفيات)", 11.1),
            ("R-2", "R-2 — Residential / Apartments (سكني)", 18.6),
            ("S-1", "S-1 — Storage / Warehouse (مستودعات)", 27.9)
        };

        public AiArchRebuildOptionsDialog()
        {
            Title = "AI Smart Arch Rebuilder — إعدادات إعادة بناء المعماري النظيف";
            Width = 510;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };

            root.Children.Add(new TextBlock
            {
                Text = "AI Smart Arch Rebuilder & Multi-System MEP Generator (Phase 1)",
                FontSize = 14.2,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 215, 255)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            root.Children.Add(new TextBlock
            {
                Text = "يحلل المعماري الفوضوي (Line / Polyline / MLine / Blocks / XREF) ويبني غرفاً وحوائط وأبواباً نظيفة على طبقات موحّدة (A-WALL-CLEAN, A-ROOM-BOUNDARY, A-DOOR-CLEAN, A-ROOM-TAG) داخل Transaction واحدة قابلة للتراجع بـ UNDO واحد.",
                FontSize = 11.0,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(195, 210, 226)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var card = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(29, 34, 43)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(56, 65, 80)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbSelMode = new ComboBox { Height = 26, FontSize = 11.5 };
            _cmbSelMode.Items.Add("Window Selection (تحديد بالنافذة في اللوحة)");
            _cmbSelMode.Items.Add("Layer Filter — Select All (كل المعماري بالطبقات)");
            _cmbSelMode.SelectedIndex = 0;
            AddRow(g, r++, "Selection Mode (طريقة التحديد):", _cmbSelMode);

            _txtLayerFilter = MakeBox("");
            _txtLayerFilter.IsEnabled = false;
            _txtLayerFilter.ToolTip = "اتركه فارغاً لتحديد كل طبقات المعماري، أو اكتب كلمات مفصولة بفاصلة مثل: WALL,DOOR,ARCH,A-";
            _cmbSelMode.SelectionChanged += (s, e) => { _txtLayerFilter.IsEnabled = _cmbSelMode.SelectedIndex == 1; };
            AddRow(g, r++, "Layer Filter (اختياري):", _txtLayerFilter);

            _txtGapTol = MakeBox("100");
            AddRow(g, r++, "Micro-Gap Tolerance (50–150 mm):", _txtGapTol);

            _cmbWallThk = new ComboBox { Height = 26, IsEditable = true, FontSize = 11.5 };
            foreach (var th in new[] { "150", "200", "250", "300" }) _cmbWallThk.Items.Add(th);
            _cmbWallThk.Text = "200";
            AddRow(g, r++, "Clean Wall Thickness (mm):", _cmbWallThk);

            _chkAutoWallThk = new CheckBox
            {
                Content = "Auto-detect wall thickness from plan (اكتشاف سماكة الحوائط تلقائياً)",
                IsChecked = true,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 224, 240)),
                FontSize = 11.2,
                Margin = new Thickness(0, 4, 0, 4)
            };
            Grid.SetRow(_chkAutoWallThk, r);
            Grid.SetColumnSpan(_chkAutoWallThk, 2);
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            g.Children.Add(_chkAutoWallThk);
            r++;

            _cmbOcc = new ComboBox { Height = 26, FontSize = 11.4 };
            foreach (var o in OccPresets) _cmbOcc.Items.Add(o.Label);
            _cmbOcc.SelectedIndex = 0;
            AddRow(g, r++, "Default Occupancy (الإشغال):", _cmbOcc);

            card.Child = g;
            root.Children.Add(card);

            // صندوق أمان حذف المعماري الأصلي (مفعّل افتراضياً حسب المواصفات)
            var safetyCard = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(40, 32, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(175, 95, 65)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var safetyStack = new StackPanel();
            _chkDeleteOriginal = new CheckBox
            {
                Content = "Delete original architecture after rebuilding rooms (حذف المعماري الأصلي بعد البناء)",
                IsChecked = true,
                FontWeight = FontWeights.Bold,
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 220, 195))
            };
            safetyStack.Children.Add(_chkDeleteOriginal);
            safetyStack.Children.Add(new TextBlock
            {
                Text = "عند عدم التفعيل يتم نقل العناصر الأصلية إلى طبقة مجمدة باسم ARCH-ORIGINAL-BACKUP. لن يتم حذف أي عنصر ما لم ينجح بناء غرفة واحدة وحائط واحد على الأقل (ويمكن التراجع بضغطة UNDO واحدة).",
                FontSize = 10.6,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 200, 190)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 4, 0, 0)
            });
            safetyCard.Child = safetyStack;
            root.Children.Add(safetyCard);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnStart = new Button
            {
                Content = "Select Plan & Rebuild Clean Arch (ابدأ البناء النظيف)",
                Width = 280,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 165, 235)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 11.8,
                IsDefault = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnStart.Click += (s, e) =>
            {
                double gap = ParseRange(_txtGapTol.Text, 100.0, 50.0, 150.0);
                double wallThk = ParseRange(_cmbWallThk.Text, 200.0, 80.0, 450.0);
                var occ = OccPresets[Math.Max(0, Math.Min(OccPresets.Length - 1, _cmbOcc.SelectedIndex))];

                Options = new CleanArchRebuildOptions
                {
                    SelectionMode = _cmbSelMode.SelectedIndex == 1 ? ArchSelectionMode.LayerFilter : ArchSelectionMode.WindowSelection,
                    LayerFilterPattern = (_txtLayerFilter.Text ?? "").Trim(),
                    GapToleranceMm = gap,
                    AutoWallThickness = _chkAutoWallThk.IsChecked == true,
                    CleanWallThicknessMm = wallThk,
                    DeleteOriginalArchitecture = _chkDeleteOriginal.IsChecked == true,
                    DefaultOccupancyCode = occ.Code,
                    DefaultOccLoadFactor = occ.Factor
                };
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 82,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(58, 66, 78)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 96, 112)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnStart);
            btnRow.Children.Add(btnCancel);
            root.Children.Add(btnRow);
            Content = root;
        }

        private static void AddRow(Grid g, int r, string lbl, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock
            {
                Text = lbl,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 230, 242))
            };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(ctrl, r); Grid.SetColumn(ctrl, 1);
            g.Children.Add(tb); g.Children.Add(ctrl);
        }

        private static TextBox MakeBox(string v) => new TextBox
        {
            Text = v,
            Height = 25,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)),
            Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(78, 90, 108))
        };

        private static double ParseRange(string t, double fb, double min, double max)
        {
            if (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return Math.Max(min, Math.Min(max, v));
            return fb;
        }
    }

    // =========================================================================
    // 2. نافذة ملخص نتائج إعادة البناء (Phase 1 Verification & Room Table)
    // =========================================================================
    public class AiArchRebuildSummaryDialog : WpfWindow
    {
        public AiArchRebuildSummaryDialog(RebuiltArchModel model)
        {
            Title = "Clean Architectural Rebuild Completed — تقرير إعادة البناء المعماري";
            Width = 760;
            Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { Margin = new Thickness(14) };

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(new TextBlock
            {
                Text = "✓ Clean Architectural Model Rebuilt Successfully (تمت إعادة بناء المعماري بنجاح)",
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 235, 175))
            });

            string origAction = model.OriginalWasDeleted
                ? $"Deleted {model.DeletedOriginalCount} original messy entity(ies) (1x UNDO restores all)"
                : $"Moved {model.BackedUpOriginalCount} original entity(ies) to frozen layer {CleanArchLayers.OriginalBackup}";

            header.Children.Add(new TextBlock
            {
                Text = $"Rooms: {model.Rooms.Count}  |  Corridors: {model.Rooms.Count(r => r.IsCorridor)}  |  Doors: {model.Doors.Count}  |  Clean Walls: {model.CleanWallEntityCount} (t={model.UsedWallThicknessMm:0}mm)  |  Total Area: {model.TotalAreaM2:0.1} m²\n{origAction}",
                FontSize = 11.4,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 220, 238)),
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            var btnClose = new Button
            {
                Content = "OK — Ready for Phase 2 (AI Review & MEP Design)",
                Height = 33,
                Padding = new Thickness(16, 0, 16, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnClose.Click += (s, e) => { DialogResult = true; Close(); };
            footer.Children.Add(btnClose);
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                ItemsSource = model.Rooms,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(28, 33, 42)),
                RowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                AlternatingRowBackground = new WpfSolidColorBrush(WpfColor.FromRgb(27, 32, 40)),
                Foreground = WpfBrushes.White,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = new WpfSolidColorBrush(WpfColor.FromRgb(54, 64, 80)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(64, 75, 92)),
                HeadersVisibility = DataGridHeadersVisibility.Column,
                FontSize = 11.3
            };

            grid.Columns.Add(new DataGridTextColumn { Header = "ID", Binding = new Binding("RoomId"), Width = 52 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Room Name", Binding = new Binding("Name"), Width = 165 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Space Kind", Binding = new Binding("Kind"), Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Area (m²)", Binding = new Binding("AreaM2") { StringFormat = "0.0" }, Width = 72 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Perim (m)", Binding = new Binding("PerimeterM") { StringFormat = "0.0" }, Width = 72 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Occ", Binding = new Binding("OccupancyGroup"), Width = 46 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Hazard", Binding = new Binding("FireHazardClass"), Width = 75 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Connected To", Binding = new Binding("ConnectedRoomsSummary"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

            dock.Children.Add(grid);
            Content = dock;
        }
    }

    // =========================================================================
    // 3. المحرك الأساسي لإعادة بناء المعماري النظيف والحذف الذري الآمن (Phase 1 Engine)
    // =========================================================================
    public static class AiArchRebuilderEngine
    {
        public static RebuiltArchModel LastRebuiltModel { get; set; }

        private struct WallSeg2D
        {
            public Point2d A;
            public Point2d B;
            public bool IsExterior;
        }

        private static readonly string[] ExcludedMepPrefixes =
        {
            "M-DUCT", "M-SMOKE", "M-HVAC", "M-HANGER", "P-FIRE", "P-CHW", "P-PVC", "P-PPR", "P-HDPE",
            "P-PIPE", "P-DRAIN", "P-WATER", "P-HANGER", "FA-", "CO-", "LS-", "E-POWER", "E-LIGHT", "ELV-",
            "MEP-", "ARCH-ORIGINAL-BACKUP", "REV-AI-CODE-CHECK"
        };

        /// <summary>
        /// جمع العناصر المعمارية الخام (إما بتحديد نافذة تفاعلي أو بفلتر طبقات على كامل Model Space)
        /// </summary>
        public static List<ObjectId> SelectSourceArchitecture(Database db, Editor ed, CleanArchRebuildOptions options)
        {
            var result = new List<ObjectId>();

            if (options.SelectionMode == ArchSelectionMode.WindowSelection)
            {
                var pso = new PromptSelectionOptions
                {
                    MessageForAdding = "\n[AI Rebuild Arch] Select architectural floor plan entities (Window Selection): "
                };
                PromptSelectionResult psr = ed.GetSelection(pso);
                if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
                    return result;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in psr.Value.GetObjectIds())
                    {
                        if (oid.IsNull || oid.IsErased) continue;
                        if (!(tr.GetObject(oid, OpenMode.ForRead) is Entity ent)) continue;
                        string lyr = StripXrefPrefix((ent.Layer ?? "0").ToUpperInvariant());
                        if (IsExcludedMepLayer(lyr)) continue;
                        result.Add(oid);
                    }
                    tr.Commit();
                }
                return result;
            }

            // وضع فلتر الطبقات (Select All matching architectural layers)
            string[] tokens = (options.LayerFilterPattern ?? "")
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim().ToUpperInvariant())
                .Where(t => t.Length > 0)
                .ToArray();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (!(tr.GetObject(oid, OpenMode.ForRead) is Entity ent)) continue;

                    string rawLyr = ent.Layer ?? "0";
                    if (lt.Has(rawLyr))
                    {
                        var ltr = (LayerTableRecord)tr.GetObject(lt[rawLyr], OpenMode.ForRead);
                        if (ltr.IsFrozen || ltr.IsOff) continue;
                    }

                    string lyr = StripXrefPrefix(rawLyr.ToUpperInvariant());
                    if (IsExcludedMepLayer(lyr)) continue;

                    if (tokens.Length > 0 && !tokens.Any(tok => lyr.Contains(tok)))
                        continue;

                    result.Add(oid);
                }
                tr.Commit();
            }

            return result;
        }

        /// <summary>
        /// التحليل + معالجة الفجوات الصغيرة + إعادة البناء النظيف + الحذف/النسخ الاحتياطي داخل Transaction واحدة!
        /// </summary>
        public static RebuiltArchModel ExecuteCleanRebuild(
            Database db,
            Editor ed,
            List<ObjectId> originalEntityIds,
            CleanArchRebuildOptions options)
        {
            if (originalEntityIds == null || originalEntityIds.Count == 0)
                return null;

            double gapTolMm = Math.Max(50.0, Math.Min(150.0, options.GapToleranceMm));

            // 1. سدّ الفجوات الدقيقة مؤقتاً بين نهايات الحوائط القريبة (<= gapTolMm) لرفع دقة استخراج الغرف
            var tempBridgeIds = CreateTemporaryGapBridges(db, originalEntityIds, gapTolMm);
            var scanIds = new List<ObjectId>(originalEntityIds.Count + tempBridgeIds.Count);
            scanIds.AddRange(originalEntityIds);
            scanIds.AddRange(tempBridgeIds);

            ArchPlanScanResult scan;
            try
            {
                scan = ArchPlanScanner.Scan(db, scanIds, options.DefaultOccupancyCode, options.DefaultOccLoadFactor);
            }
            finally
            {
                EraseTemporaryEntities(db, tempBridgeIds);
            }

            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[AI Rebuild Arch] ERROR: No valid closed rooms could be detected. Original architecture was NOT modified.");
                return null;
            }

            // تحديد سماكة الحائط القياسية الموحدة
            double wallThkMm = options.CleanWallThicknessMm;
            if (options.AutoWallThickness && scan.LearnedWallThicknessesMm != null && scan.LearnedWallThicknessesMm.Count > 0)
            {
                double learned = scan.LearnedWallThicknessesMm[0];
                if (learned >= 100.0 && learned <= 360.0)
                    wallThkMm = Math.Round(learned / 25.0) * 25.0;
            }
            wallThkMm = Math.Max(100.0, Math.Min(400.0, wallThkMm));

            // 2. تجهيز قائمة الغرف النظيفة مع حساب المركز البصري (Pole of Inaccessibility) والمحيط
            var model = new RebuiltArchModel
            {
                SourceScan = scan,
                UsedGapToleranceMm = gapTolMm,
                UsedWallThicknessMm = wallThkMm,
                OriginalEntityCount = originalEntityIds.Count,
                OriginalWasDeleted = options.DeleteOriginalArchitecture,
                BoundsMinX = scan.PlanMinX,
                BoundsMinY = scan.PlanMinY,
                BoundsMaxX = scan.PlanMaxX,
                BoundsMaxY = scan.PlanMaxY
            };

            int roomIdx = 1, corrIdx = 1, stairIdx = 1;
            var spaceToRoomMap = new Dictionary<DetectedArchSpace, RebuiltRoomInfo>();

            foreach (var sp in scan.AllSpaces)
            {
                if (sp == null || sp.Polygon == null || sp.Polygon.Count < 3 || sp.AreaM2 < 0.8)
                    continue;

                bool isCorr = sp.Kind == ArchSpaceKind.Corridor || sp.Kind == ArchSpaceKind.ElevatorLobby;
                bool isStair = sp.Kind == ArchSpaceKind.ExitStair;

                string rid = isStair ? $"S-{stairIdx++:00}" : (isCorr ? $"C-{corrIdx++:00}" : $"R-{roomIdx++:00}");
                string cleanName = BuildCleanRoomName(sp, rid);
                Point3d visualCentroid = ComputePoleOfInaccessibility(sp.Polygon);
                double perimM = ComputePerimeterM(sp.Polygon);

                var rInfo = new RebuiltRoomInfo
                {
                    RoomId = rid,
                    Name = cleanName,
                    RawDetectedText = sp.DetectedText ?? "",
                    Kind = sp.Kind,
                    IsCorridor = isCorr,
                    IsStairOrExit = isStair,
                    AreaM2 = Math.Round(sp.AreaM2, 2),
                    PerimeterM = Math.Round(perimM, 2),
                    VisualCentroid = visualCentroid,
                    Polygon = CleanPolygonVertices(sp.Polygon, 20.0),
                    OccupancyGroup = string.IsNullOrWhiteSpace(sp.OccGroupCode) ? options.DefaultOccupancyCode : sp.OccGroupCode,
                    OccupancyLabel = FormatOccupancyLabel(sp.Kind, sp.OccGroupCode),
                    FireHazardClass = InferDefaultFireHazard(sp.Kind),
                    DetectorType = InferDefaultDetectorType(sp.Kind),
                    DesignCfmPerM2 = InferDefaultCfmPerM2(sp.Kind)
                };

                model.Rooms.Add(rInfo);
                model.TotalAreaM2 += rInfo.AreaM2;
                spaceToRoomMap[sp] = rInfo;
            }

            if (model.Rooms.Count == 0)
            {
                ed.WriteMessage("\n[AI Rebuild Arch] ERROR: No valid rooms passed geometry validation. Original architecture was NOT modified.");
                return null;
            }

            // 3. تجهيز الأبواب النظيفة وربط شبكة الاتصال بين الغرف والطرقات والمخارج
            int doorIdx = 1;
            foreach (var d in scan.Doors)
            {
                if (d == null) continue;
                double wMm = Math.Max(700.0, Math.Min(2200.0, d.WidthMm > 100.0 ? d.WidthMm : 900.0));
                Point3d hinge = d.HingePoint.DistanceTo(d.StrikePoint) >= 400.0
                    ? new Point3d(d.HingePoint.X, d.HingePoint.Y, 0.0)
                    : new Point3d(d.Position.X - Math.Cos(d.Rotation) * (wMm * 0.5), d.Position.Y - Math.Sin(d.Rotation) * (wMm * 0.5), 0.0);
                Point3d strike = d.HingePoint.DistanceTo(d.StrikePoint) >= 400.0
                    ? new Point3d(d.StrikePoint.X, d.StrikePoint.Y, 0.0)
                    : new Point3d(d.Position.X + Math.Cos(d.Rotation) * (wMm * 0.5), d.Position.Y + Math.Sin(d.Rotation) * (wMm * 0.5), 0.0);

                Vector3d span = strike - hinge;
                double rotRad = span.Length > 10.0 ? Math.Atan2(span.Y, span.X) : d.Rotation;
                Point3d mid = new Point3d((hinge.X + strike.X) * 0.5, (hinge.Y + strike.Y) * 0.5, 0.0);

                Vector3d doorDir = new Vector3d(Math.Cos(rotRad), Math.Sin(rotRad), 0.0);
                Vector3d leftPerp = new Vector3d(-doorDir.Y, doorDir.X, 0.0);
                bool flipSwing = d.SwingDirection.Length > 0.1 && d.SwingDirection.DotProduct(leftPerp) < 0.0;

                // تحديد الغرفتين المتصلتين عبر هذا الباب
                FindDoorConnectedRooms(mid, leftPerp, wallThkMm, model.Rooms, out RebuiltRoomInfo roomA, out RebuiltRoomInfo roomB);

                // استعانة بالربط من الماسح إن وُجد
                if (roomA == null && d.ApproachFromSpace != null && spaceToRoomMap.TryGetValue(d.ApproachFromSpace, out var rFrom))
                    roomA = rFrom;
                if (roomB == null && d.SwingsIntoSpace != null && spaceToRoomMap.TryGetValue(d.SwingsIntoSpace, out var rInto) && rInto != roomA)
                    roomB = rInto;

                bool isExterior = (roomA != null && roomB == null) || (roomA == null && roomB != null);
                var rd = new RebuiltDoorInfo
                {
                    DoorId = $"D-{doorIdx++:00}",
                    Position = mid,
                    HingePoint = hinge,
                    StrikePoint = strike,
                    WidthMm = wMm,
                    RotationRad = rotRad,
                    FlipSwing = flipSwing,
                    IsExteriorExit = isExterior,
                    RoomAId = roomA?.RoomId ?? "",
                    RoomBId = roomB?.RoomId ?? ""
                };
                model.Doors.Add(rd);

                if (roomA != null)
                {
                    roomA.ConnectedDoorIds.Add(rd.DoorId);
                    if (roomB != null && !roomA.ConnectedRoomIds.Contains(roomB.RoomId))
                        roomA.ConnectedRoomIds.Add(roomB.RoomId);
                    else if (isExterior && !roomA.ConnectedRoomIds.Contains("EXTERIOR"))
                        roomA.ConnectedRoomIds.Add("EXTERIOR");
                }
                if (roomB != null)
                {
                    roomB.ConnectedDoorIds.Add(rd.DoorId);
                    if (roomA != null && !roomB.ConnectedRoomIds.Contains(roomA.RoomId))
                        roomB.ConnectedRoomIds.Add(roomA.RoomId);
                    else if (isExterior && !roomB.ConnectedRoomIds.Contains("EXTERIOR"))
                        roomB.ConnectedRoomIds.Add("EXTERIOR");
                }
            }

            // 4. استخراج وتنظيف وإزالة تكرار الحوائط وقص فتحات الأبواب قبل الدخول في Transaction
            List<WallSeg2D> cleanWallSegs = BuildDeduplicatedCleanWallSegments(model.Rooms, scan.OuterFloor, model.Doors, wallThkMm, gapTolMm);
            if (cleanWallSegs.Count == 0)
            {
                ed.WriteMessage("\n[AI Rebuild Arch] ERROR: Could not reconstruct clean walls. Original architecture was NOT modified.");
                return null;
            }

            // 5. تنفيذ إعادة البناء الكامل + الحذف/النسخ الاحتياطي داخل Transaction واحدة ذرية (Single UNDO!)
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureCleanLayers(tr, db);
                EnsureRoomRegApp(tr, db);

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                ObjectId doorBlkId = GetOrCreateCleanDoorBlock(tr, db);

                // (أ) بناء الحوائط النظيفة الموحدة على A-WALL-CLEAN
                foreach (var ws in cleanWallSegs)
                {
                    DbPolyline wallPl = CreateCleanWallBoxPolyline(ws.A, ws.B, wallThkMm);
                    if (wallPl == null) continue;
                    wallPl.Layer = CleanArchLayers.CleanWalls;
                    wallPl.ColorIndex = 7;
                    space.AppendEntity(wallPl);
                    tr.AddNewlyCreatedDBObject(wallPl, true);

                    model.CreatedCleanEntityIds.Add(wallPl.ObjectId);
                    model.WallEdges.Add(new RebuiltWallEdge
                    {
                        Start = ws.A,
                        End = ws.B,
                        ThicknessMm = wallThkMm,
                        IsExterior = ws.IsExterior,
                        CleanEntityId = wallPl.ObjectId
                    });
                }
                model.CleanWallEntityCount = model.WallEdges.Count;

                // (ب) بناء حدود الغرف المغلقة على A-ROOM-BOUNDARY + التاجات النظيفة على A-ROOM-TAG
                foreach (var room in model.Rooms)
                {
                    DbPolyline bPl = CreateClosedBoundaryPolyline(room.Polygon, CleanArchLayers.RoomBoundary, room.IsCorridor ? (short)3 : (room.IsStairOrExit ? (short)1 : (short)4));
                    space.AppendEntity(bPl);
                    tr.AddNewlyCreatedDBObject(bPl, true);
                    AttachRoomXData(tr, db, bPl, room);

                    room.CleanBoundaryId = bPl.ObjectId;
                    model.CreatedCleanEntityIds.Add(bPl.ObjectId);

                    double tagH = ComputeAdaptiveTagHeight(room.Polygon, room.AreaM2);
                    var mt = new MText
                    {
                        Layer = CleanArchLayers.RoomTags,
                        ColorIndex = 2,
                        Location = new Point3d(room.VisualCentroid.X, room.VisualCentroid.Y, 0.0),
                        Attachment = AttachmentPoint.MiddleCenter,
                        TextHeight = tagH,
                        Contents = $"{room.Name}\\P{room.AreaM2:0.1} m² | {room.OccupancyGroup}"
                    };
                    space.AppendEntity(mt);
                    tr.AddNewlyCreatedDBObject(mt, true);

                    room.CleanTagId = mt.ObjectId;
                    model.CreatedCleanEntityIds.Add(mt.ObjectId);
                }

                // (ج) وضع بلوكات الأبواب النظيفة الموحّدة على A-DOOR-CLEAN
                foreach (var door in model.Doors)
                {
                    var dBr = new BlockReference(door.HingePoint, doorBlkId)
                    {
                        Layer = CleanArchLayers.CleanDoors,
                        ColorIndex = door.IsExteriorExit ? (short)1 : (short)30,
                        Rotation = door.RotationRad,
                        ScaleFactors = new Scale3d(door.WidthMm, door.FlipSwing ? -door.WidthMm : door.WidthMm, 1.0)
                    };
                    space.AppendEntity(dBr);
                    tr.AddNewlyCreatedDBObject(dBr, true);

                    door.CleanBlockId = dBr.ObjectId;
                    model.CreatedCleanEntityIds.Add(dBr.ObjectId);
                }

                // بوابة الأمان الإلزامية قبل لمس أي عنصر أصلي
                if (model.Rooms.Count < 1 || model.CleanWallEntityCount < 1)
                    throw new InvalidOperationException("Clean architecture validation failed before erasing original entities.");

                // (د) حذف المعماري الأصلي أو نقله إلى طبقة النسخة الاحتياطية المجمدة ARCH-ORIGINAL-BACKUP
                var createdSet = new HashSet<ObjectId>(model.CreatedCleanEntityIds);
                var temporarilyUnlockedLayers = new List<ObjectId>();
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                if (options.DeleteOriginalArchitecture)
                {
                    foreach (ObjectId origId in originalEntityIds)
                    {
                        if (origId.IsNull || origId.IsErased || createdSet.Contains(origId)) continue;
                        try
                        {
                            Entity ent = tr.GetObject(origId, OpenMode.ForRead) as Entity;
                            if (ent == null) continue;
                            UnlockLayerIfNeeded(tr, lt, ent.LayerId, temporarilyUnlockedLayers);
                            ent.UpgradeOpen();
                            ent.Erase();
                            model.DeletedOriginalCount++;
                        }
                        catch { }
                    }
                }
                else
                {
                    ObjectId backupLayerId = EnsureLayer(tr, db, CleanArchLayers.OriginalBackup, 8);
                    foreach (ObjectId origId in originalEntityIds)
                    {
                        if (origId.IsNull || origId.IsErased || createdSet.Contains(origId)) continue;
                        try
                        {
                            Entity ent = tr.GetObject(origId, OpenMode.ForRead) as Entity;
                            if (ent == null) continue;
                            UnlockLayerIfNeeded(tr, lt, ent.LayerId, temporarilyUnlockedLayers);
                            ent.UpgradeOpen();
                            ent.Layer = CleanArchLayers.OriginalBackup;
                            ent.ColorIndex = 8;
                            model.BackedUpOriginalCount++;
                        }
                        catch { }
                    }

                    // تجميد طبقة النسخة الاحتياطية بأمان (مع التأكد أنها ليست الطبقة النشطة Clayer)
                    if (db.Clayer == backupLayerId && lt.Has("0"))
                        db.Clayer = lt["0"];
                    if (tr.GetObject(backupLayerId, OpenMode.ForWrite) is LayerTableRecord bLtr && db.Clayer != backupLayerId)
                        bLtr.IsFrozen = true;
                }

                // إعادة قفل أي طبقات تم فتح قفلها مؤقتاً
                foreach (ObjectId lyrId in temporarilyUnlockedLayers)
                {
                    if (tr.GetObject(lyrId, OpenMode.ForWrite) is LayerTableRecord ltr)
                        ltr.IsLocked = true;
                }

                tr.Commit();
            }

            LastRebuiltModel = model;
            ed.UpdateScreen();
            return model;
        }

        // =====================================================================
        // سدّ الفجوات الدقيقة المؤقت (Micro-Gap Bridging 50–150 mm)
        // =====================================================================
        private static List<ObjectId> CreateTemporaryGapBridges(Database db, List<ObjectId> selectedIds, double gapTolMm)
        {
            var bridgeIds = new List<ObjectId>();
            var endpoints = new List<(Point2d Pt, Vector2d OutDir)>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId oid in selectedIds)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    string lyr = StripXrefPrefix((ent.Layer ?? "0").ToUpperInvariant());
                    if (IsExcludedMepLayer(lyr)) continue;

                    if (ent is AcadLine ln)
                    {
                        double len = ln.Length;
                        if (len >= 120.0 && len <= 120000.0)
                        {
                            Point2d a = new Point2d(ln.StartPoint.X, ln.StartPoint.Y);
                            Point2d b = new Point2d(ln.EndPoint.X, ln.EndPoint.Y);
                            Vector2d d = (b - a).GetNormal();
                            endpoints.Add((a, -d));
                            endpoints.Add((b, d));
                        }
                    }
                    else if (ent is DbPolyline pl && !pl.Closed && pl.NumberOfVertices >= 2)
                    {
                        Point2d s0 = pl.GetPoint2dAt(0);
                        Point2d s1 = pl.GetPoint2dAt(1);
                        Point2d e1 = pl.GetPoint2dAt(pl.NumberOfVertices - 2);
                        Point2d e0 = pl.GetPoint2dAt(pl.NumberOfVertices - 1);
                        if (s0.GetDistanceTo(s1) > 50.0) endpoints.Add((s0, (s0 - s1).GetNormal()));
                        if (e0.GetDistanceTo(e1) > 50.0) endpoints.Add((e0, (e0 - e1).GetNormal()));
                    }
                }

                if (endpoints.Count >= 2 && endpoints.Count <= 8000)
                {
                    var bridges = new List<(Point2d A, Point2d B)>();
                    var used = new HashSet<int>();
                    double minGap = 2.0;

                    for (int i = 0; i < endpoints.Count; i++)
                    {
                        if (used.Contains(i)) continue;
                        var pi = endpoints[i];
                        int bestJ = -1;
                        double bestD = gapTolMm + 1.0;

                        for (int j = i + 1; j < endpoints.Count; j++)
                        {
                            if (used.Contains(j)) continue;
                            double dx = Math.Abs(endpoints[j].Pt.X - pi.Pt.X);
                            if (dx > gapTolMm) continue;
                            double dy = Math.Abs(endpoints[j].Pt.Y - pi.Pt.Y);
                            if (dy > gapTolMm) continue;
                            double d = Math.Sqrt(dx * dx + dy * dy);
                            if (d >= minGap && d <= gapTolMm && d < bestD)
                            {
                                // التحقق أن الفتحة صغيرة فعلاً وليست باباً (gapTolMm <= 150mm)
                                bestD = d;
                                bestJ = j;
                            }
                        }

                        if (bestJ >= 0)
                        {
                            used.Add(i);
                            used.Add(bestJ);
                            bridges.Add((pi.Pt, endpoints[bestJ].Pt));
                        }
                    }

                    if (bridges.Count > 0)
                    {
                        EnsureLayer(tr, db, "A-WALL-TMP-BRIDGE", 8);
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        foreach (var b in bridges)
                        {
                            var ln = new AcadLine(new Point3d(b.A.X, b.A.Y, 0.0), new Point3d(b.B.X, b.B.Y, 0.0))
                            {
                                Layer = "A-WALL-TMP-BRIDGE"
                            };
                            space.AppendEntity(ln);
                            tr.AddNewlyCreatedDBObject(ln, true);
                            bridgeIds.Add(ln.ObjectId);
                        }
                    }
                }
                tr.Commit();
            }

            return bridgeIds;
        }

        private static void EraseTemporaryEntities(Database db, List<ObjectId> ids)
        {
            if (ids == null || ids.Count == 0) return;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in ids)
                    {
                        if (!oid.IsNull && !oid.IsErased)
                            (tr.GetObject(oid, OpenMode.ForWrite) as Entity)?.Erase();
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        // =====================================================================
        // إعادة بناء الحوائط النظيفة بدون تكرار مع قص فتحات الأبواب بدقة
        // =====================================================================
        private static List<WallSeg2D> BuildDeduplicatedCleanWallSegments(
            List<RebuiltRoomInfo> rooms,
            DetectedArchSpace outerFloor,
            List<RebuiltDoorInfo> doors,
            double wallThkMm,
            double gapTolMm)
        {
            var rawEdges = new List<WallSeg2D>();

            // 1. جمع أضلاع كل الغرف النظيفة
            foreach (var r in rooms)
            {
                if (r.Polygon == null || r.Polygon.Count < 3) continue;
                for (int i = 0; i < r.Polygon.Count; i++)
                {
                    Point2d a = r.Polygon[i];
                    Point2d b = r.Polygon[(i + 1) % r.Polygon.Count];
                    if (a.GetDistanceTo(b) >= 120.0)
                        rawEdges.Add(new WallSeg2D { A = a, B = b, IsExterior = false });
                }
            }

            // 2. إضافة الغلاف الخارجي للمبنى إن وُجد
            if (outerFloor != null && outerFloor.Polygon != null && outerFloor.Polygon.Count >= 3)
            {
                var outerPts = CleanPolygonVertices(outerFloor.Polygon, 20.0);
                for (int i = 0; i < outerPts.Count; i++)
                {
                    Point2d a = outerPts[i];
                    Point2d b = outerPts[(i + 1) % outerPts.Count];
                    if (a.GetDistanceTo(b) >= 150.0)
                        rawEdges.Add(new WallSeg2D { A = a, B = b, IsExterior = true });
                }
            }

            // 3. دمج وإزالة التكرار للأضلاع المتوازية المشتركة بين الغرف المتجاورة (تصبح حائطاً واحداً نظيفاً!)
            double mergePerpTol = Math.Max(wallThkMm * 1.45, gapTolMm + 160.0);
            double endTouchTol = Math.Max(wallThkMm * 1.2, gapTolMm + 80.0);
            var merged = DeduplicateCollinearWalls(rawEdges, mergePerpTol, endTouchTol);

            // 4. قص فتحات الأبواب من الحوائط لتجلس الأبواب النظيفة في فتحات حقيقية
            var clipped = ClipWallSegmentsAtDoors(merged, doors, wallThkMm);
            return clipped;
        }

        private static List<WallSeg2D> DeduplicateCollinearWalls(List<WallSeg2D> raw, double perpTol, double endTol)
        {
            var result = new List<WallSeg2D>();
            var consumed = new bool[raw.Count];

            for (int i = 0; i < raw.Count; i++)
            {
                if (consumed[i]) continue;
                consumed[i] = true;

                Point2d a0 = raw[i].A;
                Point2d b0 = raw[i].B;
                Vector2d dir = (b0 - a0).GetNormal();
                if (dir.X < -1e-4 || (Math.Abs(dir.X) <= 1e-4 && dir.Y < 0.0))
                {
                    var tmp = a0; a0 = b0; b0 = tmp;
                    dir = -dir;
                }
                Vector2d perp = new Vector2d(-dir.Y, dir.X);

                double basePerp = a0.X * perp.X + a0.Y * perp.Y;
                double minT = a0.X * dir.X + a0.Y * dir.Y;
                double maxT = b0.X * dir.X + b0.Y * dir.Y;
                bool isExt = raw[i].IsExterior;
                double perpSum = basePerp;
                int perpCount = 1;

                bool grew = true;
                while (grew)
                {
                    grew = false;
                    for (int j = i + 1; j < raw.Count; j++)
                    {
                        if (consumed[j]) continue;
                        Vector2d dj = (raw[j].B - raw[j].A).GetNormal();
                        double dot = Math.Abs(dj.DotProduct(dir));
                        if (dot < 0.992) continue; // زاوية مختلفة (> ~7°)

                        double pA = raw[j].A.X * perp.X + raw[j].A.Y * perp.Y;
                        double pB = raw[j].B.X * perp.X + raw[j].B.Y * perp.Y;
                        double curPerp = perpSum / perpCount;
                        if (Math.Abs(pA - curPerp) > perpTol || Math.Abs(pB - curPerp) > perpTol)
                            continue;

                        double t1 = raw[j].A.X * dir.X + raw[j].A.Y * dir.Y;
                        double t2 = raw[j].B.X * dir.X + raw[j].B.Y * dir.Y;
                        double jMin = Math.Min(t1, t2);
                        double jMax = Math.Max(t1, t2);

                        // هل يتداخل أو يتصل بالمدى الحالي؟
                        if (jMin <= maxT + endTol && jMax >= minT - endTol)
                        {
                            consumed[j] = true;
                            minT = Math.Min(minT, jMin);
                            maxT = Math.Max(maxT, jMax);
                            perpSum += (pA + pB) * 0.5;
                            perpCount++;
                            if (raw[j].IsExterior) isExt = true;
                            grew = true;
                        }
                    }
                }

                if (maxT - minT >= 120.0)
                {
                    double avgPerp = perpSum / perpCount;
                    Point2d pStart = new Point2d(dir.X * minT + perp.X * avgPerp, dir.Y * minT + perp.Y * avgPerp);
                    Point2d pEnd = new Point2d(dir.X * maxT + perp.X * avgPerp, dir.Y * maxT + perp.Y * avgPerp);
                    result.Add(new WallSeg2D { A = pStart, B = pEnd, IsExterior = isExt });
                }
            }

            return result;
        }

        private static List<WallSeg2D> ClipWallSegmentsAtDoors(List<WallSeg2D> walls, List<RebuiltDoorInfo> doors, double wallThkMm)
        {
            if (doors == null || doors.Count == 0) return walls;
            var output = new List<WallSeg2D>();
            double perpTol = Math.Max(wallThkMm * 1.4, 260.0);

            foreach (var w in walls)
            {
                double segLen = w.A.GetDistanceTo(w.B);
                if (segLen < 120.0) continue;
                Vector2d dir = (w.B - w.A).GetNormal();
                Vector2d perp = new Vector2d(-dir.Y, dir.X);

                var cuts = new List<(double Start, double End)>();
                foreach (var d in doors)
                {
                    Point2d dp = new Point2d(d.Position.X, d.Position.Y);
                    Vector2d rel = dp - w.A;
                    double lat = Math.Abs(rel.DotProduct(perp));
                    if (lat > perpTol) continue;

                    double along = rel.DotProduct(dir);
                    double halfOpen = (d.WidthMm * 0.5) + 15.0;
                    if (along + halfOpen <= 30.0 || along - halfOpen >= segLen - 30.0) continue;

                    double c1 = Math.Max(0.0, along - halfOpen);
                    double c2 = Math.Min(segLen, along + halfOpen);
                    if (c2 - c1 > 100.0)
                        cuts.Add((c1, c2));
                }

                if (cuts.Count == 0)
                {
                    output.Add(w);
                    continue;
                }

                cuts.Sort((x, y) => x.Start.CompareTo(y.Start));
                double cursor = 0.0;
                foreach (var c in cuts)
                {
                    if (c.Start - cursor >= 120.0)
                    {
                        output.Add(new WallSeg2D
                        {
                            A = w.A + dir * cursor,
                            B = w.A + dir * c.Start,
                            IsExterior = w.IsExterior
                        });
                    }
                    cursor = Math.Max(cursor, c.End);
                }
                if (segLen - cursor >= 120.0)
                {
                    output.Add(new WallSeg2D
                    {
                        A = w.A + dir * cursor,
                        B = w.B,
                        IsExterior = w.IsExterior
                    });
                }
            }

            return output;
        }

        private static DbPolyline CreateCleanWallBoxPolyline(Point2d a, Point2d b, double wallThkMm)
        {
            double len = a.GetDistanceTo(b);
            if (len < 60.0) return null;
            Vector2d dir = (b - a).GetNormal();
            Vector2d perp = new Vector2d(-dir.Y, dir.X);
            double ht = wallThkMm * 0.5;

            // امتداد خفيف بمقدار نصف السماكة لإغلاق الزوايا بسلاسة
            Point2d aExt = a - dir * (ht * 0.35);
            Point2d bExt = b + dir * (ht * 0.35);

            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, aExt + perp * ht, 0, 0, 0);
            pl.AddVertexAt(1, bExt + perp * ht, 0, 0, 0);
            pl.AddVertexAt(2, bExt - perp * ht, 0, 0, 0);
            pl.AddVertexAt(3, aExt - perp * ht, 0, 0, 0);
            pl.Closed = true;
            return pl;
        }

        private static DbPolyline CreateClosedBoundaryPolyline(List<Point2d> poly, string layer, short colorIdx)
        {
            var pl = new DbPolyline(poly.Count);
            for (int i = 0; i < poly.Count; i++)
                pl.AddVertexAt(i, poly[i], 0, 0, 0);
            pl.Closed = true;
            pl.Layer = layer;
            pl.ColorIndex = colorIdx;
            return pl;
        }

        // =====================================================================
        // بلوك الباب القياسي النظيف (A_DOOR_CLEAN_STD — عرض معياري 1.0 وحدة)
        // =====================================================================
        private static ObjectId GetOrCreateCleanDoorBlock(Transaction tr, Database db)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(CleanArchLayers.DoorBlockName))
                return bt[CleanArchLayers.DoorBlockName];

            bt.UpgradeOpen();
            var btr = new BlockTableRecord
            {
                Name = CleanArchLayers.DoorBlockName,
                Origin = Point3d.Origin
            };
            ObjectId blkId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            // ضلفة الباب المفتوحة بزاوية 90° + قوس الفتح + علامات الحلق (Jambs)
            var leaf = new AcadLine(Point3d.Origin, new Point3d(0.0, 1.0, 0.0)) { Layer = "0", ColorIndex = 0 };
            var swingArc = new Arc(Point3d.Origin, Vector3d.ZAxis, 1.0, 0.0, Math.PI * 0.5) { Layer = "0", ColorIndex = 0 };
            var jambL = new AcadLine(new Point3d(0.0, -0.09, 0.0), new Point3d(0.0, 0.09, 0.0)) { Layer = "0", ColorIndex = 0 };
            var jambR = new AcadLine(new Point3d(1.0, -0.09, 0.0), new Point3d(1.0, 0.09, 0.0)) { Layer = "0", ColorIndex = 0 };

            foreach (Entity e in new Entity[] { leaf, swingArc, jambL, jambR })
            {
                btr.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }

            return blkId;
        }

        // =====================================================================
        // حساب المركز البصري الحقيقي (Pole of Inaccessibility) وتحديد اتصال الأبواب
        // =====================================================================
        public static Point3d ComputePoleOfInaccessibility(List<Point2d> poly)
        {
            if (poly == null || poly.Count < 3) return Point3d.Origin;
            SprinklerPolygonCalculator.GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);
            double w = maxX - minX, h = maxY - minY;
            if (w < 10.0 || h < 10.0)
                return new Point3d(poly[0].X, poly[0].Y, 0.0);

            Point2d best = new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);
            double bestDist = SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(best, poly)
                ? SprinklerPolygonCalculator.DistanceToEdgesMm(best, poly) : -1.0;

            double bx1 = minX, by1 = minY, bx2 = maxX, by2 = maxY;
            for (int pass = 0; pass < 3; pass++)
            {
                int gridN = pass == 0 ? 9 : 7;
                double pw = bx2 - bx1, ph = by2 - by1;
                if (pw < 20.0 || ph < 20.0) break;

                for (int r = 0; r < gridN; r++)
                {
                    double py = by1 + ph * (r + 0.5) / gridN;
                    for (int c = 0; c < gridN; c++)
                    {
                        double px = bx1 + pw * (c + 0.5) / gridN;
                        Point2d cand = new Point2d(px, py);
                        if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, poly)) continue;
                        double d = SprinklerPolygonCalculator.DistanceToEdgesMm(cand, poly);
                        if (d > bestDist)
                        {
                            bestDist = d;
                            best = cand;
                        }
                    }
                }

                double stepX = pw / gridN;
                double stepY = ph / gridN;
                bx1 = Math.Max(minX, best.X - stepX);
                bx2 = Math.Min(maxX, best.X + stepX);
                by1 = Math.Max(minY, best.Y - stepY);
                by2 = Math.Min(maxY, best.Y + stepY);
            }

            if (bestDist <= 0.0)
                best = new Point2d(poly.Average(p => p.X), poly.Average(p => p.Y));

            return new Point3d(best.X, best.Y, 0.0);
        }

        private static void FindDoorConnectedRooms(
            Point3d doorMid, Vector3d perpDir, double wallThkMm, List<RebuiltRoomInfo> rooms,
            out RebuiltRoomInfo roomA, out RebuiltRoomInfo roomB)
        {
            roomA = null;
            roomB = null;
            double probeOffset = Math.Max(wallThkMm * 1.35, 340.0);
            Point2d pPlus = new Point2d(doorMid.X + perpDir.X * probeOffset, doorMid.Y + perpDir.Y * probeOffset);
            Point2d pMinus = new Point2d(doorMid.X - perpDir.X * probeOffset, doorMid.Y - perpDir.Y * probeOffset);

            foreach (var r in rooms)
            {
                if (roomA == null && SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pPlus, r.Polygon))
                    roomA = r;
                if (roomB == null && SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pMinus, r.Polygon))
                    roomB = r;
            }

            if (roomA == roomB) roomB = null;
        }

        private static double ComputePerimeterM(List<Point2d> poly)
        {
            if (poly == null || poly.Count < 2) return 0.0;
            double pMm = 0.0;
            for (int i = 0; i < poly.Count; i++)
                pMm += poly[i].GetDistanceTo(poly[(i + 1) % poly.Count]);
            return pMm / 1000.0;
        }

        private static List<Point2d> CleanPolygonVertices(List<Point2d> raw, double minEdgeMm)
        {
            var pts = new List<Point2d>();
            if (raw == null) return pts;
            foreach (var p in raw)
            {
                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p) >= minEdgeMm)
                    pts.Add(p);
            }
            if (pts.Count >= 3 && pts[0].GetDistanceTo(pts[pts.Count - 1]) < minEdgeMm)
                pts.RemoveAt(pts.Count - 1);
            return pts.Count >= 3 ? pts : raw;
        }

        private static double ComputeAdaptiveTagHeight(List<Point2d> poly, double areaM2)
        {
            SprinklerPolygonCalculator.GetBounds(poly, out double x1, out double y1, out double x2, out double y2);
            double minDim = Math.Min(x2 - x1, y2 - y1);
            if (minDim < 1400.0 || areaM2 < 4.0) return 95.0;
            if (minDim < 2600.0 || areaM2 < 12.0) return 125.0;
            return 165.0;
        }

        // =====================================================================
        // الطبقات و XData والتصنيفات الافتراضية
        // =====================================================================
        private static void EnsureCleanLayers(Transaction tr, Database db)
        {
            EnsureLayer(tr, db, CleanArchLayers.CleanWalls, 7);
            EnsureLayer(tr, db, CleanArchLayers.RoomBoundary, 4);
            EnsureLayer(tr, db, CleanArchLayers.CleanDoors, 30);
            EnsureLayer(tr, db, CleanArchLayers.RoomTags, 2);
            EnsureLayer(tr, db, CleanArchLayers.AiCodeReview, 1);
        }

        private static ObjectId EnsureLayer(Transaction tr, Database db, string layerName, short colorIdx)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return lt[layerName];
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            ObjectId id = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }

        private static void UnlockLayerIfNeeded(Transaction tr, LayerTable lt, ObjectId layerId, List<ObjectId> unlockedList)
        {
            if (layerId.IsNull) return;
            if (tr.GetObject(layerId, OpenMode.ForRead) is LayerTableRecord ltr && ltr.IsLocked)
            {
                ltr.UpgradeOpen();
                ltr.IsLocked = false;
                unlockedList.Add(layerId);
            }
        }

        private static void EnsureRoomRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(CleanArchLayers.RoomXDataApp))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = CleanArchLayers.RoomXDataApp };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        private static void AttachRoomXData(Transaction tr, Database db, Entity ent, RebuiltRoomInfo r)
        {
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, CleanArchLayers.RoomXDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.RoomId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.Name ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.Kind.ToString()),
                new TypedValue((int)DxfCode.ExtendedDataReal, r.AreaM2),
                new TypedValue((int)DxfCode.ExtendedDataReal, r.PerimeterM),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.OccupancyGroup ?? "B"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.FireHazardClass ?? "Light"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, r.DetectorType ?? "Smoke")))
            {
                ent.XData = rb;
            }
        }

        private static string StripXrefPrefix(string upperLayer)
        {
            int idx = upperLayer.LastIndexOf('|');
            return (idx >= 0 && idx + 1 < upperLayer.Length) ? upperLayer.Substring(idx + 1) : upperLayer;
        }

        private static bool IsExcludedMepLayer(string upperLayer)
        {
            foreach (string p in ExcludedMepPrefixes)
                if (upperLayer.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string BuildCleanRoomName(DetectedArchSpace sp, string fallbackId)
        {
            if (!string.IsNullOrWhiteSpace(sp.CleanTitle)) return sp.CleanTitle.Trim();
            if (!string.IsNullOrWhiteSpace(sp.DetectedText)) return sp.DetectedText.Trim();
            return $"{sp.Kind} {fallbackId}";
        }

        private static string FormatOccupancyLabel(ArchSpaceKind kind, string occCode)
        {
            switch (kind)
            {
                case ArchSpaceKind.Corridor: return "Corridor / Egress";
                case ArchSpaceKind.ExitStair: return "Exit Stairwell";
                case ArchSpaceKind.ElectricalRoom: return "Electrical Room";
                case ArchSpaceKind.MechanicalRoom: return "Mechanical Room";
                case ArchSpaceKind.FirePumpRoom: return "Fire Pump Room";
                case ArchSpaceKind.StorageRoom: return "Storage";
                case ArchSpaceKind.ToiletRestroom: return "Restroom / WC";
                case ArchSpaceKind.Office: return "Office (Group B)";
                case ArchSpaceKind.AssemblyHall: return "Assembly (Group A)";
                case ArchSpaceKind.Healthcare: return "Healthcare (Group I-2)";
                case ArchSpaceKind.Educational: return "Educational (Group E)";
                case ArchSpaceKind.Mercantile: return "Mercantile (Group M)";
                case ArchSpaceKind.Residential: return "Residential (Group R)";
                default: return $"Group {occCode ?? "B"}";
            }
        }

        private static string InferDefaultFireHazard(ArchSpaceKind kind)
        {
            if (kind == ArchSpaceKind.StorageRoom || kind == ArchSpaceKind.Parking) return "Ordinary 2";
            if (kind == ArchSpaceKind.MechanicalRoom || kind == ArchSpaceKind.ElectricalRoom || kind == ArchSpaceKind.FirePumpRoom) return "Ordinary 1";
            return "Light";
        }

        private static string InferDefaultDetectorType(ArchSpaceKind kind)
        {
            if (kind == ArchSpaceKind.MechanicalRoom || kind == ArchSpaceKind.FirePumpRoom || kind == ArchSpaceKind.Parking)
                return "Heat";
            return "Smoke";
        }

        private static double InferDefaultCfmPerM2(ArchSpaceKind kind)
        {
            if (kind == ArchSpaceKind.AssemblyHall || kind == ArchSpaceKind.Mosque) return 22.0;
            if (kind == ArchSpaceKind.ToiletRestroom) return 18.0;
            if (kind == ArchSpaceKind.Corridor || kind == ArchSpaceKind.StorageRoom) return 6.0;
            if (kind == ArchSpaceKind.ExitStair || kind == ArchSpaceKind.ElectricalRoom) return 0.0;
            return 12.0;
        }
    }

    // =========================================================================
    // 4. نقطة دخول الأمر الرئيسي (AI_REBUILD_AND_AUTODESIGN)
    // =========================================================================
    public class AiRebuildAndDesignCommands
    {
        [CommandMethod("AI_REBUILD_AND_AUTODESIGN")]
        public void RunAiArchRebuildAndAutoDesign()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var dlg = new AiArchRebuildOptionsDialog();
            if (AcadApp.ShowModalWindow(dlg) != true || dlg.Options == null)
                return;

            List<ObjectId> sourceIds = AiArchRebuilderEngine.SelectSourceArchitecture(db, ed, dlg.Options);
            if (sourceIds.Count == 0)
            {
                ed.WriteMessage("\n[AI Rebuild Arch] No architectural entities selected.");
                return;
            }

            ed.WriteMessage($"\n[AI Rebuild Arch] Parsing {sourceIds.Count} source entities (Gap Tol = {dlg.Options.GapToleranceMm:0} mm)...");
            RebuiltArchModel model = AiArchRebuilderEngine.ExecuteCleanRebuild(db, ed, sourceIds, dlg.Options);
            if (model == null) return;

            ed.WriteMessage(
                $"\n[AI Rebuild Arch] DONE! Rebuilt {model.Rooms.Count} clean rooms ({model.TotalAreaM2:0.1} m²), " +
                $"{model.CleanWallEntityCount} clean wall segments (t={model.UsedWallThicknessMm:0}mm), {model.Doors.Count} clean doors. " +
                (model.OriginalWasDeleted
                    ? $"Deleted {model.DeletedOriginalCount} original messy entities (single UNDO restores all)."
                    : $"Backed up {model.BackedUpOriginalCount} original entities to frozen layer '{CleanArchLayers.OriginalBackup}'."));

            var summaryDlg = new AiArchRebuildSummaryDialog(model);
            AcadApp.ShowModalWindow(summaryDlg);
        }
    }
}
