using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;

namespace HvacDuctPlugin
{
    public static class DuctExtraXDataHelper
    {
        public const string InsulationAppName = "HVAC_DUCT_INSUL_APP";
        public const string CfmAppName = "HVAC_DUCT_CFM_APP";
        public const string InsulationLayer = "M-DUCT-INSUL";

        public static void EnsureInsulationLayer(Database db)
        {
            DuctRoutingCommand.EnsureDuctLayersExist(db);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                if (!ltt.Has("DASHED"))
                {
                    try { db.LoadLineTypeFile("DASHED", "acadiso.lin"); }
                    catch { }
                }

                if (!lt.Has(InsulationLayer))
                {
                    lt.UpgradeOpen();
                    var ltr = new LayerTableRecord
                    {
                        Name = InsulationLayer,
                        Color = AcadColor.FromColorIndex(ColorMethod.ByAci, 3) // أخضر مميز للعزل
                    };
                    if (ltt.Has("DASHED"))
                        ltr.LinetypeObjectId = ltt["DASHED"];
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }

                tr.Commit();
            }
        }

        public static void AttachInsulationData(
            Transaction tr,
            Database db,
            Entity ent,
            double thicknessMm,
            string insulType,
            double ductW,
            double ductH,
            double ductLenMm)
        {
            EnsureRegApp(tr, db, InsulationAppName);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, InsulationAppName),
                new TypedValue((int)DxfCode.ExtendedDataReal, thicknessMm),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, insulType ?? "Thermal"),
                new TypedValue((int)DxfCode.ExtendedDataReal, ductW),
                new TypedValue((int)DxfCode.ExtendedDataReal, ductH),
                new TypedValue((int)DxfCode.ExtendedDataReal, ductLenMm)))
            {
                ent.XData = rb;
            }
        }

        public static void AttachCfmData(
            Transaction tr,
            Database db,
            Entity ent,
            double cfm,
            double velocityMs)
        {
            EnsureRegApp(tr, db, CfmAppName);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, CfmAppName),
                new TypedValue((int)DxfCode.ExtendedDataReal, cfm),
                new TypedValue((int)DxfCode.ExtendedDataReal, velocityMs)))
            {
                ent.XData = rb;
            }
        }

        private static void EnsureRegApp(Transaction tr, Database db, string appName)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(appName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = appName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        /// <summary>
        /// يبحث عن الـ MText الخاص بقطعة الصاج لتحديثه بإضافة الـ CFM والسرعة أو العزل بجوار المقاس والليفل
        /// </summary>
        public static MText FindNearestDuctTag(Transaction tr, BlockTableRecord space, MainDuctMetadata meta)
        {
            Point3d midPt = meta.AxisStart + ((meta.AxisEnd - meta.AxisStart) * 0.5);
            double searchRadius = Math.Max(meta.Width + 650.0, 900.0);
            string sizePrefix = $"{meta.Width:0}x{meta.Height:0}";

            MText bestMatch = null;
            double bestDist = double.MaxValue;

            foreach (ObjectId id in space)
            {
                if (id.IsNull || id.IsErased) continue;
                if (!(tr.GetObject(id, OpenMode.ForRead) is MText mt)) continue;
                if (!string.Equals(mt.Layer, DuctGeometryBuilder.TagLayer, StringComparison.OrdinalIgnoreCase)) continue;

                double d = mt.Location.DistanceTo(midPt);
                if (d > searchRadius) continue;

                string txt = mt.Contents ?? "";
                if (txt.Contains(sizePrefix) && d < bestDist)
                {
                    bestDist = d;
                    bestMatch = mt;
                }
            }

            return bestMatch;
        }
    }

    // =========================================================================
    // 1. نافذة عزل الصاج (Duct Insulation Dialog)
    // =========================================================================
    public class DuctInsulationDialog : Window
    {
        private readonly ComboBox _cmbThickness;
        private readonly ComboBox _cmbType;
        private readonly CheckBox _chkTicks;
        private readonly CheckBox _chkUpdateTag;

        public double ThicknessMm { get; private set; }
        public string InsulationType { get; private set; }
        public bool DrawCrossTicks { get; private set; }
        public bool UpdateDuctTag { get; private set; }

        public DuctInsulationDialog(double defaultThick, string defaultType, bool defaultTicks, bool defaultTag)
        {
            Title = "Duct Insulation Settings (عزل الصاج)";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnOk = new Button
            {
                Content = "OK — Select Duct(s)",
                Width = 165,
                Height = 34,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(40, 155, 90)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOk.Click += OnOkClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
            root.Children.Add(new TextBlock
            {
                Text = "Duct Thermal / Acoustic Insulation (عزل الصاج)",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 230, 165)),
                Margin = new Thickness(0, 0, 0, 12)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbThickness = new ComboBox { Height = 28, IsEditable = true };
            _cmbThickness.Items.Add("25");
            _cmbThickness.Items.Add("38");
            _cmbThickness.Items.Add("40");
            _cmbThickness.Items.Add("50");
            _cmbThickness.Items.Add("75");
            _cmbThickness.Text = defaultThick.ToString("0", CultureInfo.InvariantCulture);
            AddRow(grid, 0, "Insulation Thickness (mm):", _cmbThickness);

            _cmbType = new ComboBox { Height = 28 };
            _cmbType.Items.Add("Fiberglass Thermal");
            _cmbType.Items.Add("Elastomeric Rubber");
            _cmbType.Items.Add("Acoustic Lining");
            _cmbType.Items.Add("Fire-Rated Wrap");
            int typeIdx = _cmbType.Items.IndexOf(defaultType);
            _cmbType.SelectedIndex = typeIdx >= 0 ? typeIdx : 0;
            AddRow(grid, 1, "Insulation Type (نوع العزل):", _cmbType);

            root.Children.Add(grid);

            _chkTicks = new CheckBox
            {
                Content = "Draw Insulation Diagonal Hatch Ticks (شرط العزل)",
                IsChecked = defaultTicks,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
                Margin = new Thickness(0, 4, 0, 4)
            };
            _chkUpdateTag = new CheckBox
            {
                Content = "Add Insulation Thickness to Duct Tag (كتابة سمك العزل)",
                IsChecked = defaultTag,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
                Margin = new Thickness(0, 2, 0, 4)
            };

            root.Children.Add(_chkTicks);
            root.Children.Add(_chkUpdateTag);

            dock.Children.Add(root);
            Content = dock;
        }

        private void AddRow(Grid g, int row, string lbl, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            var tb = new TextBlock
            {
                Text = lbl,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 240))
            };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            Grid.SetRow(ctrl, row);
            Grid.SetColumn(ctrl, 1);
            g.Children.Add(tb);
            g.Children.Add(ctrl);
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            if (!double.TryParse(_cmbThickness.Text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double thk) || thk <= 0)
                thk = 25.0;

            ThicknessMm = thk;
            InsulationType = _cmbType.SelectedItem?.ToString() ?? "Fiberglass Thermal";
            DrawCrossTicks = _chkTicks.IsChecked == true;
            UpdateDuctTag = _chkUpdateTag.IsChecked == true;
            DialogResult = true;
            Close();
        }
    }

    // =========================================================================
    // 2. نافذة إضافة الـ CFM والسرعة على الصاج (Duct CFM & Velocity Dialog)
    // =========================================================================
    public class DuctCfmVelocityDialog : Window
    {
        private readonly TextBox _txtCfm;
        private readonly TextBox _txtVelMs;
        private readonly CheckBox _chkAutoCalcVel;
        private readonly TextBlock _lblPreview;

        public double AirflowCfm { get; private set; }
        public double VelocityMs { get; private set; }
        public bool AutoCalculateVelocityFromDuct { get; private set; }

        public DuctCfmVelocityDialog(double defaultCfm, double defaultVelMs, bool defaultAutoCalc)
        {
            Title = "Duct Airflow (CFM) & Velocity (كمية الهواء والسرعة)";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnOk = new Button
            {
                Content = "OK — Select Duct(s)",
                Width = 165,
                Height = 34,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOk.Click += OnOkClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
            root.Children.Add(new TextBlock
            {
                Text = "Add CFM & Velocity to Duct Tag",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 205, 255)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _txtCfm = MakeBox(defaultCfm.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 0, "Airflow Quantity (CFM):", _txtCfm);

            _txtVelMs = MakeBox(defaultVelMs.ToString("0.0", CultureInfo.InvariantCulture));
            AddRow(grid, 1, "Air Velocity (m/s):", _txtVelMs);

            root.Children.Add(grid);

            _chkAutoCalcVel = new CheckBox
            {
                Content = "Auto-calculate actual Velocity from selected duct size (W×H)",
                IsChecked = defaultAutoCalc,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
                Margin = new Thickness(0, 4, 0, 8)
            };
            _chkAutoCalcVel.Checked += (s, e) => { _txtVelMs.IsEnabled = false; UpdatePreview(); };
            _chkAutoCalcVel.Unchecked += (s, e) => { _txtVelMs.IsEnabled = true; UpdatePreview(); };
            _txtVelMs.IsEnabled = !defaultAutoCalc;
            root.Children.Add(_chkAutoCalcVel);

            _lblPreview = new TextBlock
            {
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            root.Children.Add(_lblPreview);

            _txtCfm.TextChanged += (s, e) => UpdatePreview();
            _txtVelMs.TextChanged += (s, e) => UpdatePreview();
            UpdatePreview();

            dock.Children.Add(root);
            Content = dock;
        }

        private void AddRow(Grid g, int row, string lbl, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var tb = new TextBlock
            {
                Text = lbl,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 240))
            };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            Grid.SetRow(ctrl, row);
            Grid.SetColumn(ctrl, 1);
            g.Children.Add(tb);
            g.Children.Add(ctrl);
        }

        private TextBox MakeBox(string text)
        {
            return new TextBox
            {
                Text = text,
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
            };
        }

        private void UpdatePreview()
        {
            double cfm = ParseDbl(_txtCfm.Text, 1200.0);
            double vel = ParseDbl(_txtVelMs.Text, 5.5);
            double ls = cfm * 0.471947;
            double fpm = vel * 196.85;
            if (_chkAutoCalcVel.IsChecked == true)
                _lblPreview.Text = $"Preview: {cfm:0} CFM ({ls:0} L/s) | Velocity will be auto-calculated from duct W×H";
            else
                _lblPreview.Text = $"Preview: {cfm:0} CFM ({ls:0} L/s) | V = {vel:0.0} m/s ({fpm:0} FPM)";
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            AirflowCfm = ParseDbl(_txtCfm.Text, 1200.0);
            VelocityMs = ParseDbl(_txtVelMs.Text, 5.5);
            AutoCalculateVelocityFromDuct = _chkAutoCalcVel.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string text, double fallback)
        {
            if (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0)
                return v;
            return fallback;
        }
    }

    // =========================================================================
    // أوامر أوتوكاد: عزل الصاج + إضافة CFM والسرعة على الصاج
    // =========================================================================
    public class DuctInsulationAndCfmCommands
    {
        private static double _lastInsulThick = 25.0;
        private static string _lastInsulType = "Fiberglass Thermal";
        private static bool _lastInsulTicks = true;
        private static bool _lastInsulTag = true;

        private static double _lastCfm = 1200.0;
        private static double _lastVelMs = 5.5;
        private static bool _lastAutoCalcVel = false;

        [CommandMethod("ADD_DUCT_INSULATION")]
        public void AddDuctInsulation()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctExtraXDataHelper.EnsureInsulationLayer(db);

            var dlg = new DuctInsulationDialog(_lastInsulThick, _lastInsulType, _lastInsulTicks, _lastInsulTag);
            bool? ok = AcadApp.ShowModalWindow(dlg);
            if (ok != true) return;

            _lastInsulThick = dlg.ThicknessMm;
            _lastInsulType = dlg.InsulationType;
            _lastInsulTicks = dlg.DrawCrossTicks;
            _lastInsulTag = dlg.UpdateDuctTag;

            int count = 0;
            while (true)
            {
                var peo = new PromptEntityOptions(
                    $"\nSelect duct to apply {_lastInsulThick:0}mm insulation ({_lastInsulType}) [or Esc to finish]: ");
                peo.SetRejectMessage("\nPlease select a duct line drawn by the HVAC tool.");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out MainDuctMetadata meta))
                    {
                        ed.WriteMessage("\nSelected line has no HVAC duct metadata (XData).");
                        continue;
                    }

                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    ApplyInsulationToDuct(tr, db, space, meta, _lastInsulThick, _lastInsulType, _lastInsulTicks, _lastInsulTag);
                    tr.Commit();
                    count++;
                }
            }

            if (count > 0)
                ed.WriteMessage($"\n[Duct Insulation] Applied {_lastInsulThick:0}mm ({_lastInsulType}) to {count} duct segment(s).");
        }

        private void ApplyInsulationToDuct(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            MainDuctMetadata meta,
            double thickMm,
            string insulType,
            bool drawTicks,
            bool updateTag)
        {
            Point3d p1 = meta.AxisStart;
            Point3d p2 = meta.AxisEnd;
            double len = p1.DistanceTo(p2);
            if (len < 10.0) return;

            Vector3d dir = (p2 - p1).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            double wallHalf = meta.Width / 2.0;
            double outerHalf = wallHalf + thickMm;

            // خطا العزل الخارجيان على جانبي الصاج
            var leftInsul = new Line(p1 + perp * outerHalf, p2 + perp * outerHalf)
            {
                Layer = DuctExtraXDataHelper.InsulationLayer
            };
            var rightInsul = new Line(p1 - perp * outerHalf, p2 - perp * outerHalf)
            {
                Layer = DuctExtraXDataHelper.InsulationLayer
            };

            // إغلاق طرفي العزل
            var capStartL = new Line(p1 + perp * wallHalf, p1 + perp * outerHalf) { Layer = DuctExtraXDataHelper.InsulationLayer };
            var capStartR = new Line(p1 - perp * wallHalf, p1 - perp * outerHalf) { Layer = DuctExtraXDataHelper.InsulationLayer };
            var capEndL = new Line(p2 + perp * wallHalf, p2 + perp * outerHalf) { Layer = DuctExtraXDataHelper.InsulationLayer };
            var capEndR = new Line(p2 - perp * wallHalf, p2 - perp * outerHalf) { Layer = DuctExtraXDataHelper.InsulationLayer };

            Entity[] baseEnts = { leftInsul, rightInsul, capStartL, capStartR, capEndL, capEndR };
            foreach (Entity e in baseEnts)
            {
                space.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }

            // تخزين بيانات العزل في XData على الخط الأيسر فقط (لكي لا تتضاعف المساحة في الـ Legend)
            DuctExtraXDataHelper.AttachInsulationData(tr, db, leftInsul, thickMm, insulType, meta.Width, meta.Height, len);

            // شرطات تهشير مائلة بين جدار الصاج وحد العزل
            if (drawTicks)
            {
                double step = Math.Max(thickMm * 2.2, 85.0);
                double diagAdvance = thickMm * 0.75;
                for (double d = step * 0.5; d < len - diagAdvance; d += step)
                {
                    Point3d axisHere = p1 + dir * d;
                    Point3d axisNext = p1 + dir * (d + diagAdvance);

                    var tickL = new Line(axisHere + perp * wallHalf, axisNext + perp * outerHalf)
                    {
                        Layer = DuctExtraXDataHelper.InsulationLayer
                    };
                    var tickR = new Line(axisHere - perp * wallHalf, axisNext - perp * outerHalf)
                    {
                        Layer = DuctExtraXDataHelper.InsulationLayer
                    };
                    space.AppendEntity(tickL);
                    tr.AddNewlyCreatedDBObject(tickL, true);
                    space.AppendEntity(tickR);
                    tr.AddNewlyCreatedDBObject(tickR, true);
                }
            }

            if (updateTag)
            {
                string insulNote = $"INSUL {thickMm:0}mm";
                MText existing = DuctExtraXDataHelper.FindNearestDuctTag(tr, space, meta);
                if (existing != null)
                {
                    existing.UpgradeOpen();
                    string cur = existing.Contents ?? "";
                    if (!cur.Contains("INSUL"))
                    {
                        existing.Contents = cur + $"\\P{insulNote}";
                    }
                }
                else
                {
                    Point3d midPt = p1 + ((p2 - p1) * 0.5);
                    double ang = Math.Atan2(dir.Y, dir.X);
                    Vector3d tagPerp = perp;
                    if (ang > Math.PI / 2.0 || ang <= -Math.PI / 2.0)
                    {
                        ang += Math.PI;
                        tagPerp = -tagPerp;
                    }

                    var tag = new MText
                    {
                        Layer = DuctGeometryBuilder.TagLayer,
                        Location = midPt + tagPerp * (outerHalf + 140.0),
                        Rotation = ang,
                        TextHeight = 110.0,
                        Attachment = AttachmentPoint.BottomCenter,
                        Contents = $"{meta.Width:0}x{meta.Height:0}\\PBOP +{meta.Bop:0}\\P{insulNote}"
                    };
                    space.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);
                }
            }
        }

        [CommandMethod("TAG_DUCT_CFM")]
        public void TagDuctCfmAndVelocity()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctRoutingCommand.EnsureDuctLayersExist(db);

            var dlg = new DuctCfmVelocityDialog(_lastCfm, _lastVelMs, _lastAutoCalcVel);
            bool? ok = AcadApp.ShowModalWindow(dlg);
            if (ok != true) return;

            _lastCfm = dlg.AirflowCfm;
            _lastVelMs = dlg.VelocityMs;
            _lastAutoCalcVel = dlg.AutoCalculateVelocityFromDuct;

            int count = 0;
            while (true)
            {
                string velHint = _lastAutoCalcVel ? "Auto V" : $"{_lastVelMs:0.0} m/s";
                var peo = new PromptEntityOptions(
                    $"\nSelect duct to label [{_lastCfm:0} CFM | {velHint}] (or Esc to finish): ");
                peo.SetRejectMessage("\nPlease select a duct line drawn by the HVAC tool.");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out MainDuctMetadata meta))
                    {
                        ed.WriteMessage("\nSelected line has no HVAC duct metadata (XData).");
                        continue;
                    }

                    double velToUse = _lastVelMs;
                    if (_lastAutoCalcVel)
                    {
                        double areaM2 = (meta.Width / 1000.0) * (meta.Height / 1000.0);
                        if (areaM2 > 1e-5)
                            velToUse = (_lastCfm * 0.000471947) / areaM2;
                    }

                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    Line centerLine = (Line)tr.GetObject(meta.CenterLineId, OpenMode.ForWrite);
                    DuctExtraXDataHelper.AttachCfmData(tr, db, centerLine, _lastCfm, velToUse);

                    string cfmLine = $"{_lastCfm:0} CFM | V={velToUse:0.0} m/s";
                    MText existing = DuctExtraXDataHelper.FindNearestDuctTag(tr, space, meta);

                    if (existing != null)
                    {
                        existing.UpgradeOpen();
                        string cur = existing.Contents ?? "";
                        // تحديث سطر الـ CFM إذا كان موجوداً سابقاً أو إضافته بجوار المقاس والليفل
                        string[] parts = cur.Split(new[] { "\\P" }, StringSplitOptions.None);
                        var rebuilt = new List<string>();
                        bool replaced = false;
                        foreach (string part in parts)
                        {
                            if (part.Contains("CFM"))
                            {
                                rebuilt.Add(cfmLine);
                                replaced = true;
                            }
                            else
                            {
                                rebuilt.Add(part);
                            }
                        }
                        if (!replaced) rebuilt.Add(cfmLine);
                        existing.Contents = string.Join("\\P", rebuilt);
                    }
                    else
                    {
                        MText newTag = DuctGeometryBuilder.CreateDuctTag(
                            meta.AxisStart, meta.AxisEnd, meta.Width, meta.Height, meta.Bop);
                        newTag.Contents += $"\\P{cfmLine}";
                        space.AppendEntity(newTag);
                        tr.AddNewlyCreatedDBObject(newTag, true);
                    }

                    tr.Commit();
                    count++;
                    ed.WriteMessage($"\nTagged duct ({meta.Width:0}x{meta.Height:0}) with {_lastCfm:0} CFM | V={velToUse:0.0} m/s.");
                }
            }

            if (count > 0)
                ed.WriteMessage($"\n[Duct CFM/Velocity] Updated {count} duct tag(s).");
        }
    }
}
