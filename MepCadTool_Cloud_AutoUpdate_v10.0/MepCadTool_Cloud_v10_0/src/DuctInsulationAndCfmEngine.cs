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
                        Color = AcadColor.FromColorIndex(ColorMethod.ByAci, 3)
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

    public class DuctInsulationDialog : Window
    {
        private readonly ComboBox _cmbThickness;
        private readonly ComboBox _cmbType;
        private readonly CheckBox _chkTicks;
        private readonly CheckBox _chkUpdateTag;
        private readonly CheckBox _chkIncludeFittings;
        private readonly CheckBox _chkIncludeAccessories;

        public double ThicknessMm { get; private set; }
        public string InsulationType { get; private set; }
        public bool DrawCrossTicks { get; private set; }
        public bool UpdateDuctTag { get; private set; }
        public bool IncludeElbowsAndTransitions { get; private set; }
        public bool IncludeAccessories { get; private set; }

        public DuctInsulationDialog(
            double defaultThick,
            string defaultType,
            bool defaultTicks,
            bool defaultTag,
            bool defaultFittings,
            bool defaultAcc)
        {
            Title = "Duct, Elbows & Accessories Insulation (عزل الصاج والكيعان والإكسسوارات)";
            Width = 490;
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
                Content = "OK — Select Duct Network (تحديد الصاج)",
                Width = 245,
                Height = 36,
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
                Height = 36,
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
                Text = "Duct, Elbows, Transitions & Accessories Insulation",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 230, 165)),
                Margin = new Thickness(0, 0, 0, 4)
            });
            root.Children.Add(new TextBlock
            {
                Text = "Select an entire duct run by window or click individual ducts, elbows, reducers, and dampers.",
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(180, 200, 220)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(205) });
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

            _chkIncludeFittings = MakeChk("Insulate Elbows & Reducers/Transitions (عزل الكيعان والمساليب)", defaultFittings);
            _chkIncludeAccessories = MakeChk("Insulate Dampers & Duct Accessories (عزل الدامبرات والإكسسوارات)", defaultAcc);
            _chkTicks = MakeChk("Draw Insulation Diagonal Hatch Ticks (شرط العزل)", defaultTicks);
            _chkUpdateTag = MakeChk("Add Insulation Thickness to Duct Tag (كتابة سمك العزل)", defaultTag);

            root.Children.Add(_chkIncludeFittings);
            root.Children.Add(_chkIncludeAccessories);
            root.Children.Add(_chkTicks);
            root.Children.Add(_chkUpdateTag);

            dock.Children.Add(root);
            Content = dock;
        }

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt,
            IsChecked = chk,
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
            Margin = new Thickness(0, 3, 0, 3)
        };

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
            IncludeElbowsAndTransitions = _chkIncludeFittings.IsChecked == true;
            IncludeAccessories = _chkIncludeAccessories.IsChecked == true;
            DrawCrossTicks = _chkTicks.IsChecked == true;
            UpdateDuctTag = _chkUpdateTag.IsChecked == true;
            DialogResult = true;
            Close();
        }
    }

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

    public class DuctInsulationAndCfmCommands
    {
        private static double _lastInsulThick = 25.0;
        private static string _lastInsulType = "Fiberglass Thermal";
        private static bool _lastInsulTicks = true;
        private static bool _lastInsulTag = true;
        private static bool _lastInsulFittings = true;
        private static bool _lastInsulAcc = true;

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

            var dlg = new DuctInsulationDialog(
                _lastInsulThick, _lastInsulType, _lastInsulTicks, _lastInsulTag, _lastInsulFittings, _lastInsulAcc);
            bool? ok = AcadApp.ShowModalWindow(dlg);
            if (ok != true) return;

            _lastInsulThick = dlg.ThicknessMm;
            _lastInsulType = dlg.InsulationType;
            _lastInsulTicks = dlg.DrawCrossTicks;
            _lastInsulTag = dlg.UpdateDuctTag;
            _lastInsulFittings = dlg.IncludeElbowsAndTransitions;
            _lastInsulAcc = dlg.IncludeAccessories;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = $"\nSelect Ducts, Elbows, Transitions & Accessories to apply {_lastInsulThick:0}mm insulation (حدد الصاج والكيعان والإكسسوارات): "
            };
            PromptSelectionResult psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

            int straightCount = 0;
            int elbowCount = 0;
            int transitionCount = 0;
            int accCount = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var processedCenterIds = new HashSet<ObjectId>();
                var straightWallLineIds = new HashSet<ObjectId>();
                var selectedArcs = new List<Arc>();
                var nonMetaWallLines = new List<Line>();
                var selectedBlocks = new List<BlockReference>();

                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    if (ent is Line line)
                    {
                        if (DuctXDataHelper.TryReadDuctData(tr, db, id, out MainDuctMetadata meta))
                        {
                            straightWallLineIds.Add(meta.LeftLineId);
                            straightWallLineIds.Add(meta.RightLineId);
                            straightWallLineIds.Add(meta.CenterLineId);

                            if (processedCenterIds.Add(meta.CenterLineId))
                            {
                                ApplyInsulationToDuct(tr, db, space, meta, _lastInsulThick, _lastInsulType, _lastInsulTicks, _lastInsulTag);
                                straightCount++;
                            }
                        }
                        else if (_lastInsulFittings &&
                                 string.Equals(line.Layer, DuctGeometryBuilder.WallLayer, StringComparison.OrdinalIgnoreCase))
                        {
                            nonMetaWallLines.Add(line);
                        }
                    }
                    else if (ent is Arc arc && _lastInsulFittings &&
                             string.Equals(arc.Layer, DuctGeometryBuilder.WallLayer, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedArcs.Add(arc);
                    }
                    else if (ent is BlockReference blk && _lastInsulAcc)
                    {
                        string lyr = (blk.Layer ?? "").ToUpperInvariant();
                        if (lyr == DamperGeometryBuilder.VcdLayer.ToUpperInvariant() ||
                            lyr == DamperGeometryBuilder.FireDamperLayer.ToUpperInvariant() ||
                            lyr == TerminalsAndEquipBuilder.GrilleLayer.ToUpperInvariant() ||
                            lyr == TerminalsAndEquipBuilder.SmokeEquipLayer.ToUpperInvariant() ||
                            lyr == TerminalsAndEquipBuilder.HvacEquipLayer.ToUpperInvariant())
                        {
                            selectedBlocks.Add(blk);
                        }
                    }
                }

                if (_lastInsulFittings && selectedArcs.Count > 0)
                {
                    var usedArcs = new HashSet<ObjectId>();
                    for (int i = 0; i < selectedArcs.Count; i++)
                    {
                        Arc a1 = selectedArcs[i];
                        if (usedArcs.Contains(a1.ObjectId)) continue;

                        Arc partner = null;
                        for (int j = i + 1; j < selectedArcs.Count; j++)
                        {
                            Arc a2 = selectedArcs[j];
                            if (usedArcs.Contains(a2.ObjectId)) continue;
                            if (a1.Center.DistanceTo(a2.Center) < 15.0 &&
                                Math.Abs(a1.Radius - a2.Radius) >= 80.0 &&
                                Math.Abs(a1.TotalAngle - a2.TotalAngle) < 0.08)
                            {
                                partner = a2;
                                break;
                            }
                        }

                        if (partner != null)
                        {
                            usedArcs.Add(a1.ObjectId);
                            usedArcs.Add(partner.ObjectId);
                            Arc innerArc = a1.Radius <= partner.Radius ? a1 : partner;
                            Arc outerArc = a1.Radius <= partner.Radius ? partner : a1;
                            ApplyInsulationToElbowPair(tr, db, space, innerArc, outerArc, _lastInsulThick, _lastInsulType, _lastInsulTicks);
                            elbowCount++;
                        }
                        else
                        {
                            usedArcs.Add(a1.ObjectId);
                            ApplyInsulationToSingleArc(tr, space, a1, _lastInsulThick, outward: true, _lastInsulTicks);
                            elbowCount++;
                        }
                    }
                }

                if (_lastInsulFittings && nonMetaWallLines.Count > 0)
                {
                    var transitionSides = FindTransitionSidePairs(nonMetaWallLines, straightWallLineIds, selectedArcs);
                    foreach (var pair in transitionSides)
                    {
                        ApplyInsulationToTransitionPair(tr, db, space, pair.Item1, pair.Item2, _lastInsulThick, _lastInsulType, _lastInsulTicks);
                        transitionCount++;
                    }
                }

                if (_lastInsulAcc && selectedBlocks.Count > 0)
                {
                    foreach (BlockReference blk in selectedBlocks)
                    {
                        if (ApplyInsulationToAccessoryBlock(tr, db, space, blk, _lastInsulThick, _lastInsulType, _lastInsulTicks))
                            accCount++;
                    }
                }

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Duct Insulation] Applied {_lastInsulThick:0}mm ({_lastInsulType}): " +
                $"{straightCount} Straight Duct(s), {elbowCount} Elbow(s), {transitionCount} Transition(s), {accCount} Accessory/Damper(s).");
        }

        private void ApplyInsulationToElbowPair(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Arc innerArc,
            Arc outerArc,
            double thickMm,
            string insulType,
            bool drawTicks)
        {
            Point3d c = outerArc.Center;
            double sa = outerArc.StartAngle;
            double ea = outerArc.EndAngle;
            double sweep = outerArc.TotalAngle;

            double rOutIns = outerArc.Radius + thickMm;
            double rInIns = Math.Max(15.0, innerArc.Radius - thickMm);

            var arcOut = new Arc(c, rOutIns, sa, ea) { Layer = DuctExtraXDataHelper.InsulationLayer };
            var arcIn = new Arc(c, rInIns, sa, ea) { Layer = DuctExtraXDataHelper.InsulationLayer };
            space.AppendEntity(arcOut);
            tr.AddNewlyCreatedDBObject(arcOut, true);
            space.AppendEntity(arcIn);
            tr.AddNewlyCreatedDBObject(arcIn, true);

            Vector3d uStart = new Vector3d(Math.Cos(sa), Math.Sin(sa), 0.0);
            Vector3d uEnd = new Vector3d(Math.Cos(ea), Math.Sin(ea), 0.0);
            Entity[] caps =
            {
                new Line(c + uStart * outerArc.Radius, c + uStart * rOutIns) { Layer = DuctExtraXDataHelper.InsulationLayer },
                new Line(c + uEnd * outerArc.Radius, c + uEnd * rOutIns) { Layer = DuctExtraXDataHelper.InsulationLayer },
                new Line(c + uStart * innerArc.Radius, c + uStart * rInIns) { Layer = DuctExtraXDataHelper.InsulationLayer },
                new Line(c + uEnd * innerArc.Radius, c + uEnd * rInIns) { Layer = DuctExtraXDataHelper.InsulationLayer }
            };
            foreach (var cap in caps)
            {
                space.AppendEntity(cap);
                tr.AddNewlyCreatedDBObject(cap, true);
            }

            double widthMm = Math.Max(100.0, outerArc.Radius - innerArc.Radius);
            double midR = (outerArc.Radius + innerArc.Radius) * 0.5;
            double arcLenMm = midR * sweep;
            DuctExtraXDataHelper.AttachInsulationData(tr, db, arcOut, thickMm, insulType, widthMm, widthMm * 0.6, arcLenMm);

            if (drawTicks)
            {
                double stepArc = Math.Max(thickMm * 2.4, 95.0);
                int nOut = Math.Max(3, (int)Math.Ceiling((outerArc.Radius * sweep) / stepArc));
                double dAngOut = sweep / nOut;
                double tiltOut = (thickMm * 0.7) / Math.Max(100.0, outerArc.Radius);

                for (int k = 0; k < nOut; k++)
                {
                    double a0 = sa + (k + 0.3) * dAngOut;
                    double a1 = Math.Min(sa + sweep, a0 + tiltOut);
                    Point3d pIn = c + new Vector3d(Math.Cos(a0), Math.Sin(a0), 0.0) * outerArc.Radius;
                    Point3d pOut = c + new Vector3d(Math.Cos(a1), Math.Sin(a1), 0.0) * rOutIns;
                    var tk = new Line(pIn, pOut) { Layer = DuctExtraXDataHelper.InsulationLayer };
                    space.AppendEntity(tk);
                    tr.AddNewlyCreatedDBObject(tk, true);
                }

                if (innerArc.Radius > thickMm + 25.0)
                {
                    int nIn = Math.Max(2, (int)Math.Ceiling((innerArc.Radius * sweep) / stepArc));
                    double dAngIn = sweep / nIn;
                    double tiltIn = (thickMm * 0.6) / Math.Max(80.0, innerArc.Radius);
                    for (int k = 0; k < nIn; k++)
                    {
                        double a0 = sa + (k + 0.3) * dAngIn;
                        double a1 = Math.Min(sa + sweep, a0 + tiltIn);
                        Point3d pWall = c + new Vector3d(Math.Cos(a0), Math.Sin(a0), 0.0) * innerArc.Radius;
                        Point3d pIns = c + new Vector3d(Math.Cos(a1), Math.Sin(a1), 0.0) * rInIns;
                        var tk = new Line(pWall, pIns) { Layer = DuctExtraXDataHelper.InsulationLayer };
                        space.AppendEntity(tk);
                        tr.AddNewlyCreatedDBObject(tk, true);
                    }
                }
            }
        }

        private void ApplyInsulationToSingleArc(
            Transaction tr, BlockTableRecord space, Arc arc, double thickMm, bool outward, bool drawTicks)
        {
            double rNew = outward ? (arc.Radius + thickMm) : Math.Max(15.0, arc.Radius - thickMm);
            var insArc = new Arc(arc.Center, rNew, arc.StartAngle, arc.EndAngle) { Layer = DuctExtraXDataHelper.InsulationLayer };
            space.AppendEntity(insArc);
            tr.AddNewlyCreatedDBObject(insArc, true);

            if (drawTicks)
            {
                int n = Math.Max(3, (int)Math.Ceiling((arc.Radius * arc.TotalAngle) / Math.Max(thickMm * 2.4, 95.0)));
                double dAng = arc.TotalAngle / n;
                for (int k = 0; k < n; k++)
                {
                    double a = arc.StartAngle + (k + 0.4) * dAng;
                    Point3d p1 = arc.Center + new Vector3d(Math.Cos(a), Math.Sin(a), 0.0) * arc.Radius;
                    Point3d p2 = arc.Center + new Vector3d(Math.Cos(a + 0.03), Math.Sin(a + 0.03), 0.0) * rNew;
                    var tk = new Line(p1, p2) { Layer = DuctExtraXDataHelper.InsulationLayer };
                    space.AppendEntity(tk);
                    tr.AddNewlyCreatedDBObject(tk, true);
                }
            }
        }

        private List<(Line, Line)> FindTransitionSidePairs(
            List<Line> wallLines, HashSet<ObjectId> straightIds, List<Arc> elbowArcs)
        {
            var candidates = new List<Line>();
            foreach (Line l in wallLines)
            {
                if (straightIds.Contains(l.ObjectId)) continue;
                if (l.Length < 80.0) continue;

                bool isElbowEndCap = false;
                foreach (Arc a in elbowArcs)
                {
                    if ((l.StartPoint.DistanceTo(a.StartPoint) < 12.0 || l.EndPoint.DistanceTo(a.StartPoint) < 12.0 ||
                         l.StartPoint.DistanceTo(a.EndPoint) < 12.0 || l.EndPoint.DistanceTo(a.EndPoint) < 12.0))
                    {
                        Vector3d v1 = (l.StartPoint - a.Center);
                        Vector3d v2 = (l.EndPoint - a.Center);
                        if (v1.Length > 10.0 && v2.Length > 10.0 && Math.Abs(v1.GetNormal().CrossProduct(v2.GetNormal()).Z) < 0.05)
                        {
                            isElbowEndCap = true;
                            break;
                        }
                    }
                }
                if (!isElbowEndCap) candidates.Add(l);
            }

            var pairs = new List<(Line, Line)>();
            var used = new HashSet<ObjectId>();

            for (int i = 0; i < candidates.Count; i++)
            {
                Line a = candidates[i];
                if (used.Contains(a.ObjectId)) continue;
                Point3d midA = a.StartPoint + (a.EndPoint - a.StartPoint) * 0.5;

                Line bestB = null;
                double bestScore = double.MaxValue;

                for (int j = i + 1; j < candidates.Count; j++)
                {
                    Line b = candidates[j];
                    if (used.Contains(b.ObjectId)) continue;
                    if (Math.Abs(a.Length - b.Length) > Math.Max(25.0, a.Length * 0.12)) continue;

                    Point3d midB = b.StartPoint + (b.EndPoint - b.StartPoint) * 0.5;
                    double dist = midA.DistanceTo(midB);
                    if (dist < 100.0 || dist > 2600.0) continue;

                    double dSS = a.StartPoint.DistanceTo(b.StartPoint);
                    double dEE = a.EndPoint.DistanceTo(b.EndPoint);
                    double dSE = a.StartPoint.DistanceTo(b.EndPoint);
                    double dES = a.EndPoint.DistanceTo(b.StartPoint);

                    bool alignedSame = dSS > 90.0 && dEE > 90.0 && Math.Abs(dSS - dEE) > 15.0 && dSS < 2600.0 && dEE < 2600.0;
                    bool alignedFlip = dSE > 90.0 && dES > 90.0 && Math.Abs(dSE - dES) > 15.0 && dSE < 2600.0 && dES < 2600.0;
                    if (!alignedSame && !alignedFlip) continue;

                    if (dist < bestScore)
                    {
                        bestScore = dist;
                        bestB = b;
                    }
                }

                if (bestB != null)
                {
                    used.Add(a.ObjectId);
                    used.Add(bestB.ObjectId);
                    pairs.Add((a, bestB));
                }
            }

            return pairs;
        }

        private void ApplyInsulationToTransitionPair(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Line sideA,
            Line sideB,
            double thickMm,
            string insulType,
            bool drawTicks)
        {
            Point3d midA = sideA.StartPoint + (sideA.EndPoint - sideA.StartPoint) * 0.5;
            Point3d midB = sideB.StartPoint + (sideB.EndPoint - sideB.StartPoint) * 0.5;
            Point3d center = midA + (midB - midA) * 0.5;

            void OffsetSideOutward(Line side, bool attachMeta)
            {
                Vector3d dir = (side.EndPoint - side.StartPoint).GetNormal();
                Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                Point3d mid = side.StartPoint + (side.EndPoint - side.StartPoint) * 0.5;
                if ((mid - center).DotProduct(perp) < 0.0) perp = -perp;

                Point3d p1Out = side.StartPoint + perp * thickMm;
                Point3d p2Out = side.EndPoint + perp * thickMm;

                var insLine = new Line(p1Out, p2Out) { Layer = DuctExtraXDataHelper.InsulationLayer };
                var c1 = new Line(side.StartPoint, p1Out) { Layer = DuctExtraXDataHelper.InsulationLayer };
                var c2 = new Line(side.EndPoint, p2Out) { Layer = DuctExtraXDataHelper.InsulationLayer };
                space.AppendEntity(insLine); tr.AddNewlyCreatedDBObject(insLine, true);
                space.AppendEntity(c1); tr.AddNewlyCreatedDBObject(c1, true);
                space.AppendEntity(c2); tr.AddNewlyCreatedDBObject(c2, true);

                if (attachMeta)
                {
                    double avgW = midA.DistanceTo(midB);
                    DuctExtraXDataHelper.AttachInsulationData(tr, db, insLine, thickMm, insulType, avgW, avgW * 0.6, side.Length);
                }

                if (drawTicks)
                {
                    double step = Math.Max(thickMm * 2.2, 85.0);
                    double adv = thickMm * 0.7;
                    for (double d = step * 0.5; d < side.Length - adv; d += step)
                    {
                        Point3d q1 = side.StartPoint + dir * d;
                        Point3d q2 = side.StartPoint + dir * (d + adv) + perp * thickMm;
                        var tk = new Line(q1, q2) { Layer = DuctExtraXDataHelper.InsulationLayer };
                        space.AppendEntity(tk);
                        tr.AddNewlyCreatedDBObject(tk, true);
                    }
                }
            }

            OffsetSideOutward(sideA, attachMeta: true);
            OffsetSideOutward(sideB, attachMeta: false);
        }

        private bool ApplyInsulationToAccessoryBlock(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            BlockReference blk,
            double thickMm,
            string insulType,
            bool drawTicks)
        {
            double boxL = 220.0;
            double boxW = 300.0;
            bool gotDims = false;

            using (ResultBuffer rb = blk.GetXDataForApplication(AccessoryXDataHelper.AppName))
            {
                if (rb != null)
                {
                    var vals = rb.AsArray();
                    if (vals.Length >= 4)
                    {
                        boxW = Math.Max(150.0, Convert.ToDouble(vals[2].Value));
                        boxL = 220.0;
                        gotDims = true;
                    }
                }
            }

            if (!gotDims)
            {
                try
                {
                    Extents3d ext = blk.GeometricExtents;
                    double exW = ext.MaxPoint.X - ext.MinPoint.X;
                    double exH = ext.MaxPoint.Y - ext.MinPoint.Y;
                    if (exW < 40.0 || exH < 40.0 || exW > 6000.0 || exH > 6000.0) return false;
                    Point3d p1 = new Point3d(ext.MinPoint.X - thickMm, ext.MinPoint.Y - thickMm, 0.0);
                    Point3d p2 = new Point3d(ext.MaxPoint.X + thickMm, ext.MinPoint.Y - thickMm, 0.0);
                    Point3d p3 = new Point3d(ext.MaxPoint.X + thickMm, ext.MaxPoint.Y + thickMm, 0.0);
                    Point3d p4 = new Point3d(ext.MinPoint.X - thickMm, ext.MaxPoint.Y + thickMm, 0.0);
                    AppendInsulBox(tr, db, space, new[] { p1, p2, p3, p4 }, thickMm, insulType, exW, exH, drawTicks);
                    return true;
                }
                catch { return false; }
            }

            Point3d origin = new Point3d(blk.Position.X, blk.Position.Y, 0.0);
            Vector3d dir = new Vector3d(Math.Cos(blk.Rotation), Math.Sin(blk.Rotation), 0.0);
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            double hl = (boxL * 0.5) + thickMm;
            double hw = (boxW * 0.5) + thickMm;
            Point3d[] corners =
            {
                origin - dir * hl - perp * hw,
                origin + dir * hl - perp * hw,
                origin + dir * hl + perp * hw,
                origin - dir * hl + perp * hw
            };

            AppendInsulBox(tr, db, space, corners, thickMm, insulType, boxW, boxL, drawTicks);
            return true;
        }

        private void AppendInsulBox(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d[] corners, double thickMm, string insulType, double w, double l, bool drawTicks)
        {
            var pl = new DbPolyline(4);
            for (int i = 0; i < 4; i++)
                pl.AddVertexAt(i, new Point2d(corners[i].X, corners[i].Y), 0, 0, 0);
            pl.Closed = true;
            pl.Layer = DuctExtraXDataHelper.InsulationLayer;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);

            DuctExtraXDataHelper.AttachInsulationData(tr, db, pl, thickMm, insulType, w, w * 0.6, l);

            if (drawTicks)
            {
                Point3d center = new Point3d(
                    (corners[0].X + corners[2].X) * 0.5,
                    (corners[0].Y + corners[2].Y) * 0.5, 0.0);

                for (int i = 0; i < 4; i++)
                {
                    Point3d a = corners[i];
                    Point3d b = corners[(i + 1) % 4];
                    double segLen = a.DistanceTo(b);
                    if (segLen < thickMm * 1.5) continue;
                    Vector3d d = (b - a).GetNormal();
                    Vector3d inward = DuctGeometryBuilder.Perp2D(d);
                    Point3d mid = a + (b - a) * 0.5;
                    if ((center - mid).DotProduct(inward) < 0.0) inward = -inward;

                    double step = Math.Max(thickMm * 2.5, 95.0);
                    for (double s = step * 0.5; s < segLen - thickMm * 0.5; s += step)
                    {
                        Point3d pOut = a + d * s;
                        Point3d pIn = a + d * (s + thickMm * 0.5) + inward * thickMm;
                        var tk = new Line(pOut, pIn) { Layer = DuctExtraXDataHelper.InsulationLayer };
                        space.AppendEntity(tk);
                        tr.AddNewlyCreatedDBObject(tk, true);
                    }
                }
            }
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

            var leftInsul = new Line(p1 + perp * outerHalf, p2 + perp * outerHalf)
            {
                Layer = DuctExtraXDataHelper.InsulationLayer
            };
            var rightInsul = new Line(p1 - perp * outerHalf, p2 - perp * outerHalf)
            {
                Layer = DuctExtraXDataHelper.InsulationLayer
            };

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

            DuctExtraXDataHelper.AttachInsulationData(tr, db, leftInsul, thickMm, insulType, meta.Width, meta.Height, len);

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
