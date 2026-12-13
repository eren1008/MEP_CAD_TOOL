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
using AcadContextMenu = Autodesk.AutoCAD.Windows.ContextMenuExtension;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using AcadMenuItem = Autodesk.AutoCAD.Windows.MenuItem;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfWindow = System.Windows.Window;

namespace HvacDuctPlugin
{
    public enum DuctClickActionChoice
    {
        Cancel = 0,
        ContinueSameSize = 1,
        AddReducerAndContinue = 2,
        BuildBranchOrNewDuct = 3,
        FreeDrawHere = 4
    }

    public enum DuctBranchKindChoice
    {
        Shoe45Takeoff = 0,
        Tap90Collar = 1,
        NewIndependentDuct = 2
    }

    // =========================================================================
    // 1. نافذة الخيارات السريعة عند الضغط على علامة (+) الخضراء أو الصاج الذكي
    // =========================================================================
    public class DuctClickActionDialog : WpfWindow
    {
        public DuctClickActionChoice Choice { get; private set; } = DuctClickActionChoice.Cancel;

        public DuctClickActionDialog(string sysName, double wMm, double hMm, double bopMm, MepDuctShape shape, bool allowFreeDraw)
        {
            Title = "MEP FLOW Smart Duct — اختر الإجراء";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };

            string sizeTxt = shape == MepDuctShape.Round ? $"Ø{wMm:0} mm" : $"{wMm:0}×{hMm:0} mm";
            root.Children.Add(new TextBlock
            {
                Text = $"Smart Duct: {sysName}  |  {sizeTxt}  |  BOD {(bopMm >= 0 ? "+" : "")}{bopMm:0}",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 220, 255)),
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });

            root.Children.Add(BuildActionButton(
                $"1. Continue Same Size — إكمال بنفس المقاس ({sizeTxt})",
                "يمتد مباشرة من طرف الصاج ككائن ذكي متصل بنفس المقاس والمنسوب والنظام",
                isPrimary: true,
                () => { Choice = DuctClickActionChoice.ContinueSameSize; DialogResult = true; Close(); }));

            root.Children.Add(BuildActionButton(
                "2. Add Reducer & Continue — عمل سلب وإكمال الصاج",
                "يفتح نافذة المسلوب المرئية ثم يرسم السلب الذكي ويكمل بالمقاس الجديد",
                isPrimary: false,
                () => { Choice = DuctClickActionChoice.AddReducerAndContinue; DialogResult = true; Close(); }));

            root.Children.Add(BuildActionButton(
                "3. Build Branch / New Duct — بناء صاج تاني / تفريعة",
                "يرسم تفريعة (Shoe 45° / Tap 90°) من جدار الصاج أو يبدأ صاجاً جديداً بمقاس آخر",
                isPrimary: false,
                () => { Choice = DuctClickActionChoice.BuildBranchOrNewDuct; DialogResult = true; Close(); }));

            if (allowFreeDraw)
            {
                root.Children.Add(BuildActionButton(
                    "4. Start Free Duct Here — بدء صاج حر من هذه النقطة",
                    "يتجاهل الصاج القائم ويبدأ رسماً حراً بالإعدادات الحالية",
                    isPrimary: false,
                    () => { Choice = DuctClickActionChoice.FreeDrawHere; DialogResult = true; Close(); }));
            }

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(56, 63, 76)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(82, 92, 108)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { Choice = DuctClickActionChoice.Cancel; DialogResult = false; Close(); };
            root.Children.Add(btnCancel);

            Content = root;
        }

        private static Button BuildActionButton(string title, string sub, bool isPrimary, Action onClick)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.2,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White
            });
            sp.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 10.6,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 218, 232)),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            var btn = new Button
            {
                Content = sp,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 7),
                Background = new WpfSolidColorBrush(isPrimary ? WpfColor.FromRgb(30, 117, 184) : WpfColor.FromRgb(38, 45, 57)),
                BorderBrush = new WpfSolidColorBrush(isPrimary ? WpfColor.FromRgb(75, 165, 235) : WpfColor.FromRgb(74, 87, 107)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }
    }

    // =========================================================================
    // 2. نافذة إعداد التفريعة / الصاج الثاني
    // =========================================================================
    public class BranchDuctOptionsDialog : WpfWindow
    {
        private readonly ComboBox _cmbMode;
        private readonly ComboBox _cmbW;
        private readonly ComboBox _cmbH;
        private readonly ComboBox _cmbSys;
        private readonly TextBox _txtBop;

        public DuctBranchKindChoice BranchKind { get; private set; } = DuctBranchKindChoice.Shoe45Takeoff;
        public double BranchWidthMm { get; private set; }
        public double BranchHeightMm { get; private set; }
        public double BranchBopMm { get; private set; }
        public string SelectedSystemName { get; private set; }

        public BranchDuctOptionsDialog(double mainW, double mainH, double mainBop, string defaultSystem)
        {
            Title = "Build Branch / New Duct (بناء صاج تاني / تفريعة)";
            Width = 410;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            double defBrW = Math.Max(200.0, Math.Round((mainW * 0.6) / 50.0) * 50.0);
            if (defBrW >= mainW && mainW > 200.0) defBrW = mainW - 50.0;
            double defBrH = Math.Min(mainH, Math.Max(200.0, mainH));

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = $"Branch / New Duct from Main ({mainW:0}×{mainH:0} mm | BOD {(mainBop >= 0 ? "+" : "")}{mainBop:0})",
                FontSize = 12.6,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 220, 255)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbMode = new ComboBox { Height = 26 };
            _cmbMode.Items.Add("45° Shoe Takeoff (تفريعة بحذاء 45°)");
            _cmbMode.Items.Add("90° Straight Tap (تفريعة مباشرة 90°)");
            _cmbMode.Items.Add("New Independent Duct (صاج جديد مستقل)");
            _cmbMode.SelectedIndex = 0;
            AddRow(g, r++, "Connection Type:", _cmbMode);

            string[] stdSizes = { "150", "200", "250", "300", "350", "400", "450", "500", "600", "700", "800", "900", "1000", "1200" };
            _cmbW = MakeEditCombo(stdSizes, defBrW.ToString("0", CultureInfo.InvariantCulture));
            _cmbH = MakeEditCombo(stdSizes, defBrH.ToString("0", CultureInfo.InvariantCulture));
            AddRow(g, r++, "New Width W (mm):", _cmbW);
            AddRow(g, r++, "New Height H (mm):", _cmbH);

            _txtBop = new TextBox
            {
                Text = mainBop.ToString("0", CultureInfo.InvariantCulture),
                Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 92, 110))
            };
            AddRow(g, r++, "Elevation BOD (mm):", _txtBop);

            _cmbSys = new ComboBox { Height = 26 };
            int selIdx = 0;
            var systems = MepFlowSettings.Current.DuctSystems;
            for (int i = 0; i < systems.Count; i++)
            {
                _cmbSys.Items.Add(systems[i].Name);
                if (string.Equals(systems[i].Name, defaultSystem, StringComparison.OrdinalIgnoreCase))
                    selIdx = i;
            }
            if (_cmbSys.Items.Count > 0) _cmbSys.SelectedIndex = selIdx;
            AddRow(g, r++, "Duct System:", _cmbSys);

            root.Children.Add(g);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button
            {
                Content = "Start Drawing Duct (ابدأ الرسم)", Width = 195, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) =>
            {
                BranchKind = (DuctBranchKindChoice)Math.Max(0, _cmbMode.SelectedIndex);
                BranchWidthMm = ParsePos(_cmbW.Text, defBrW);
                BranchHeightMm = ParsePos(_cmbH.Text, defBrH);
                BranchBopMm = ParseAny(_txtBop.Text, mainBop);
                SelectedSystemName = _cmbSys.SelectedItem?.ToString() ?? defaultSystem;
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 80, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(60, 68, 80)), Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            row.Children.Add(btnOk); row.Children.Add(btnCancel);
            root.Children.Add(row);
            Content = root;
        }

        private static void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private static ComboBox MakeEditCombo(string[] items, string val)
        {
            var cb = new ComboBox { Height = 25, IsEditable = true };
            foreach (var it in items) cb.Items.Add(it);
            cb.Text = val;
            return cb;
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 100.0) ? v : fb;
        private static double ParseAny(string t, double fb) =>
            double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fb;
    }

    // =========================================================================
    // 3. قائمة الكليك يمين المبسّطة على الصاج والمسلوب:
    //    تظهر فقط "Draw Duct" و "Reducer (المسلوب)" لا غير!
    // =========================================================================
    public static class MepFlowDuctContextMenuManager
    {
        private static AcadContextMenu _cme;
        private static AcadMenuItem _mDrawDuct;
        private static AcadMenuItem _mDuctReducer;
        private static AcadMenuItem _mEditReducerTab;
        private static bool _registered;
        private static bool _isReducerSelected;

        public static void Register()
        {
            if (_registered) return;
            try
            {
                _cme = new AcadContextMenu { Title = "MEP FLOW" };

                _mDrawDuct = new AcadMenuItem("Draw Duct");
                _mDrawDuct.Click += (s, e) => SendCmd(_isReducerSelected ? "MEPFLOW_CONTINUE_FROM_REDUCER" : "MEPFLOW_CONTINUE_SAME");

                _mDuctReducer = new AcadMenuItem("Reducer (المسلوب)");
                _mDuctReducer.Click += (s, e) => SendCmd("MEPFLOW_CONTINUE_REDUCER");

                _mEditReducerTab = new AcadMenuItem("Reducer (تعديل المسلوب في الشريط العلوي)");
                _mEditReducerTab.Click += (s, e) => SendCmd("MEPFLOW_EDIT_REDUCER_BAR");

                _cme.MenuItems.Add(_mDrawDuct);
                _cme.MenuItems.Add(_mDuctReducer);
                _cme.MenuItems.Add(_mEditReducerTab);
                _cme.Popup += OnContextMenuPopup;

                AcadApp.AddObjectContextMenuExtension(RXObject.GetClass(typeof(BlockReference)), _cme);
                _registered = true;
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_registered) return;
            try
            {
                if (_cme != null)
                {
                    _cme.Popup -= OnContextMenuPopup;
                    AcadApp.RemoveObjectContextMenuExtension(RXObject.GetClass(typeof(BlockReference)), _cme);
                    _cme = null;
                }
                _registered = false;
            }
            catch { }
        }

        private static void OnContextMenuPopup(object sender, EventArgs e)
        {
            bool isDuct = false;
            bool isReducer = false;
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    PromptSelectionResult sel = doc.Editor.SelectImplied();
                    if (sel.Status == PromptStatus.OK && sel.Value != null && sel.Value.Count > 0)
                    {
                        using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                        {
                            foreach (ObjectId oid in sel.Value.GetObjectIds())
                            {
                                if (tr.GetObject(oid, OpenMode.ForRead) is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef sd))
                                {
                                    if (sd.IsStraightDuct) { isDuct = true; break; }
                                    if (sd.Kind == "DUCT_REDUCER") { isReducer = true; break; }
                                }
                            }
                            tr.Commit();
                        }
                    }
                }
            }
            catch { }

            _isReducerSelected = isReducer;
            if (_mDrawDuct != null) _mDrawDuct.Visible = isDuct || isReducer;
            if (_mDuctReducer != null) _mDuctReducer.Visible = isDuct;
            if (_mEditReducerTab != null) _mEditReducerTab.Visible = isReducer;
        }

        private static void SendCmd(string cmd)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
                doc.SendStringToExecute(cmd + " ", true, false, false);
        }
    }

    // =========================================================================
    // 4. أوامر التكملة المباشرة عند النقر على علامة (+) الخضراء أو الكليك يمين على الصاج
    // =========================================================================
    public class MepFlowDuctContinueCommands
    {
        [CommandMethod("MEPFLOW_SMART_CONNECTOR")]
        public void RunSmartConnectorFromPlusGrip()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            var pending = MepSmartOverruleAndHoverHost.PendingConnectorClick;
            MepSmartOverruleAndHoverHost.PendingConnectorClick = null;
            if (!pending.HasValue || pending.Value.DuctId.IsNull) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            HandleClickedSmartDuct(
                doc, doc.Database, doc.Editor,
                pending.Value.DuctId, clickPt: null,
                forcedEndIsEnd: pending.Value.IsEnd,
                allowFreeDrawChoice: false, forcedMode: null, out _);
        }

        [CommandMethod("MEPFLOW_CONTINUE_SAME", CommandFlags.UsePickSet)]
        public void ContinueDuctSameSize() => RunFromContextMenu(DuctClickActionChoice.ContinueSameSize);

        [CommandMethod("MEPFLOW_CONTINUE_REDUCER", CommandFlags.UsePickSet)]
        public void ContinueDuctWithReducer() => RunFromContextMenu(DuctClickActionChoice.AddReducerAndContinue);

        [CommandMethod("MEPFLOW_CONTINUE_BRANCH", CommandFlags.UsePickSet)]
        public void BuildBranchOrNewDuctFromClicked() => RunFromContextMenu(DuctClickActionChoice.BuildBranchOrNewDuct);

        private void RunFromContextMenu(DuctClickActionChoice forcedMode)
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ObjectId targetId = ObjectId.Null;
            Point3d? pickPt = null;

            PromptSelectionResult implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in implied.Value.GetObjectIds())
                    {
                        if (tr.GetObject(oid, OpenMode.ForRead) is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef sd) && sd.IsStraightDuct)
                        {
                            targetId = oid;
                            break;
                        }
                    }
                    tr.Commit();
                }
                ed.SetImpliedSelection(Array.Empty<ObjectId>());
            }

            if (targetId.IsNull)
            {
                var peo = new PromptEntityOptions("\nClick on Smart Duct: ");
                peo.AddAllowedClass(typeof(BlockReference), true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;
                targetId = per.ObjectId;
                pickPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
            }

            HandleClickedSmartDuct(doc, db, ed, targetId, pickPt, forcedEndIsEnd: null, allowFreeDrawChoice: false, forcedMode: forcedMode, out _);
        }

        internal static bool TryFindSmartDuctNearPoint(Database db, Point3d pt, out ObjectId smartDuctId)
        {
            smartDuctId = ObjectId.Null;
            double sc = MepFlowSettings.Current.MmToDrawing;
            double bestScore = double.MaxValue;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference br)) continue;
                    if (!SmartMepDef.TryRead(br, out SmartMepDef sd) || !sd.IsStraightDuct) continue;

                    Point3d a = sd.GetWorldStart(br);
                    Point3d b = sd.GetWorldEnd(br);
                    double len = a.DistanceTo(b);
                    if (len < 10.0 * sc) continue;

                    Vector3d dir = (b - a).GetNormal();
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                    double along = (pt - a).DotProduct(dir);
                    double lat = Math.Abs((pt - a).DotProduct(perp));
                    double hw = (sd.WidthMm * 0.5) * sc;
                    double tol = Math.Max(90.0 * sc, hw * 0.25);

                    if (along >= -tol && along <= len + tol && lat <= hw + tol && lat < bestScore)
                    {
                        bestScore = lat;
                        smartDuctId = oid;
                    }
                }
                tr.Commit();
            }
            return !smartDuctId.IsNull;
        }

        internal static bool HandleClickedSmartDuct(
            Document doc,
            Database db,
            Editor ed,
            ObjectId smartDuctId,
            Point3d? clickPt,
            bool? forcedEndIsEnd,
            bool allowFreeDrawChoice,
            DuctClickActionChoice? forcedMode,
            out bool userChoseFreeDraw)
        {
            userChoseFreeDraw = false;
            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            SmartMepDef sd = null;
            Point3d sPt = Point3d.Origin, ePt = Point3d.Origin;
            double origRot = 0.0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (!(tr.GetObject(smartDuctId, OpenMode.ForRead) is BlockReference br) || !SmartMepDef.TryRead(br, out sd) || !sd.IsStraightDuct)
                {
                    tr.Commit();
                    return false;
                }
                sPt = sd.GetWorldStart(br);
                ePt = sd.GetWorldEnd(br);
                origRot = br.Rotation;
                tr.Commit();
            }

            MepSystemDef sys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, sd.SystemName, StringComparison.OrdinalIgnoreCase))
                ?? cfg.GetActiveDuctSystem();
            MepDuctShape shape = sd.Shape == "ROUND" ? MepDuctShape.Round : (sd.Shape == "OVAL" ? MepDuctShape.Oval : MepDuctShape.Rectangular);
            bool insulOn = sd.InsulThickMm > 0.5 && sd.InsulPos != "NONE";

            DuctClickActionChoice choice;
            if (forcedMode.HasValue)
            {
                choice = forcedMode.Value;
            }
            else
            {
                var dlg = new DuctClickActionDialog(sys.Name, sd.WidthMm, sd.HeightMm, sd.StartZBottomMm, shape, allowFreeDrawChoice);
                if (AcadApp.ShowModalWindow(dlg) != true || dlg.Choice == DuctClickActionChoice.Cancel)
                    return false;
                choice = dlg.Choice;
            }

            if (choice == DuctClickActionChoice.FreeDrawHere)
            {
                userChoseFreeDraw = true;
                return false;
            }

            cfg.DuctSystemName = sys.Name;
            cfg.DuctWidthMm = sd.WidthMm;
            cfg.DuctHeightMm = sd.HeightMm;
            if (shape == MepDuctShape.Round) cfg.DuctDiaMm = sd.WidthMm;

            // (1) إكمال بنفس المقاس أو (2) عمل سلب وإكمال
            if (choice == DuctClickActionChoice.ContinueSameSize || choice == DuctClickActionChoice.AddReducerAndContinue)
            {
                bool useEnd = forcedEndIsEnd.HasValue
                    ? forcedEndIsEnd.Value
                    : (clickPt.HasValue ? (clickPt.Value.DistanceTo(ePt) <= clickPt.Value.DistanceTo(sPt)) : true);

                Point3d contStart = useEnd ? ePt : sPt;
                Point3d otherEnd = useEnd ? sPt : ePt;
                Vector3d outDir = (contStart - otherEnd).GetNormal();

                // إذا كمل من البداية نقلب اتجاه البلوك الذكي ليصبح EndPoint عند الطرف النشط فيعمل الكوع المقوس بسلاسة!
                if (!useEnd)
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        if (tr.GetObject(smartDuctId, OpenMode.ForWrite) is BlockReference br)
                        {
                            bool tmpF = sd.HasStartFlange;
                            sd.HasStartFlange = sd.HasEndFlange;
                            sd.HasEndFlange = tmpF;
                            SmartMepBlockFactory.RebuildSmartBlock(tr, db, br, sd, otherEnd, Math.Atan2(outDir.Y, outDir.X), sc);
                        }
                        tr.Commit();
                    }
                }

                var existingPrevRef = new MepFlowDuctPipeCommands.PrevSmartSegRef
                {
                    BlockRefId = smartDuctId,
                    StartPt = otherEnd,
                    EndPt = contStart,
                    Dir = outDir,
                    WidthDrw = sd.WidthMm * sc,
                    Def = sd
                };

                double activeW = sd.WidthMm, activeH = sd.HeightMm, activeZ = sd.StartZBottomMm;
                Point3d loopStart = contStart;
                MepFlowDuctPipeCommands.PrevSmartSegRef loopPrevRef = existingPrevRef;

                if (choice == DuctClickActionChoice.AddReducerAndContinue)
                {
                    var rdlg = new VisualDuctReducerDialog(activeW, activeH, shape);
                    if (AcadApp.ShowModalWindow(rdlg) != true) return true;

                    double oldW = activeW, oldH = activeH, oldZ = activeZ;
                    activeW = rdlg.NewWidthMm;
                    activeH = rdlg.NewHeightMm;
                    if (rdlg.SectionAlign == ReducerSectionAlign.StraightTop)
                        activeZ = oldZ + (oldH - activeH);
                    else if (rdlg.SectionAlign == ReducerSectionAlign.Concentric)
                        activeZ = oldZ + (oldH - activeH) * 0.5;

                    MepFlowDuctPipeCommands.DrawSmartDuctReducer(
                        db, contStart, outDir, oldW, oldH, activeW, activeH, oldZ, activeZ,
                        rdlg.PlanAlign, sys, shape, sc, out Point3d redOutPt);

                    loopStart = redOutPt;
                    loopPrevRef = null;
                    cfg.DuctWidthMm = activeW;
                    cfg.DuctHeightMm = activeH;
                    if (shape == MepDuctShape.Round) cfg.DuctDiaMm = activeW;
                }

                MepFlowDuctPipeCommands.RunSmartDuctRoutingLoop(
                    doc, db, ed,
                    loopStart, outDir, hasInitialPrev: true, initialPrevRef: loopPrevRef,
                    activeW, activeH, activeZ, insulOn, sys, shape);
                return true;
            }

            // (3) بناء صاج تاني / تفريعة (Shoe 45° / Tap 90° / صاج مستقل)
            if (choice == DuctClickActionChoice.BuildBranchOrNewDuct)
            {
                var bdlg = new BranchDuctOptionsDialog(sd.WidthMm, sd.HeightMm, sd.StartZBottomMm, sys.Name);
                if (AcadApp.ShowModalWindow(bdlg) != true) return true;

                MepSystemDef brSys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, bdlg.SelectedSystemName, StringComparison.OrdinalIgnoreCase)) ?? sys;
                double brW = bdlg.BranchWidthMm, brH = bdlg.BranchHeightMm, brZ = bdlg.BranchBopMm;

                Point3d branchAnchor = clickPt.HasValue
                    ? ProjectPointOnSeg(clickPt.Value, sPt, ePt)
                    : (sPt + (ePt - sPt) * 0.5);

                if (bdlg.BranchKind == DuctBranchKindChoice.NewIndependentDuct)
                {
                    Point3d newStart = clickPt ?? branchAnchor;
                    if (!clickPt.HasValue)
                    {
                        PromptPointResult pNew = ed.GetPoint($"\nPick start point for new smart duct ({brW:0}×{brH:0}): ");
                        if (pNew.Status != PromptStatus.OK) return true;
                        newStart = new Point3d(pNew.Value.X, pNew.Value.Y, 0.0);
                    }

                    MepFlowDuctPipeCommands.RunSmartDuctRoutingLoop(
                        doc, db, ed,
                        newStart, Vector3d.XAxis, hasInitialPrev: false, initialPrevRef: null,
                        brW, brH, brZ, insulOn, brSys, MepDuctShape.Rectangular);
                    return true;
                }

                if (!clickPt.HasValue)
                {
                    PromptPointResult pTap = ed.GetPoint("\nClick takeoff point along the main duct: ");
                    if (pTap.Status != PromptStatus.OK) return true;
                    branchAnchor = ProjectPointOnSeg(new Point3d(pTap.Value.X, pTap.Value.Y, 0.0), sPt, ePt);
                }

                var pSideOpts = new PromptPointOptions($"\nPick side / first point for branch duct ({brW:0}×{brH:0}): ")
                {
                    BasePoint = branchAnchor,
                    UseBasePoint = true
                };
                PromptPointResult pSide = ed.GetPoint(pSideOpts);
                if (pSide.Status != PromptStatus.OK) return true;
                Point3d sidePt = new Point3d(pSide.Value.X, pSide.Value.Y, 0.0);

                Vector3d mainDir = (ePt - sPt).GetNormal();
                Vector3d mainPerp = new Vector3d(-mainDir.Y, mainDir.X, 0.0);
                double sideSign = (sidePt - branchAnchor).DotProduct(mainPerp) >= 0.0 ? 1.0 : -1.0;
                Vector3d branchDir = mainPerp * sideSign;

                Point3d collarExit = DrawSmartBranchCollar(
                    db, branchAnchor, mainDir, branchDir, sd.WidthMm, brW, brH, brZ,
                    bdlg.BranchKind == DuctBranchKindChoice.Shoe45Takeoff, brSys, sc);

                double distFromCollar = (sidePt - collarExit).DotProduct(branchDir);
                Point3d loopStartPt = collarExit;
                MepFlowDuctPipeCommands.PrevSmartSegRef initRef = null;

                if (distFromCollar >= 120.0 * sc)
                {
                    Point3d firstEnd = collarExit + branchDir * distFromCollar;
                    var sm = SmacnaGaugeCalculator.Calculate(brW, brH, MepDuctShape.Rectangular, cfg.DuctPressureClass, cfg.DuctMaterial);
                    var firstDef = new SmartMepDef
                    {
                        Kind = "DUCT",
                        SystemName = brSys.Name,
                        Prefix = brSys.Prefix,
                        Shape = "RECT",
                        Material = cfg.DuctMaterial,
                        Spec = $"GA{sm.GaugeNumber}",
                        WidthMm = brW,
                        HeightMm = brH,
                        LengthDrw = collarExit.DistanceTo(firstEnd),
                        StartZBottomMm = brZ,
                        EndZBottomMm = brZ,
                        InsulThickMm = insulOn ? cfg.DuctInsulThickMm : 0.0,
                        InsulPos = insulOn ? (cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE") : "NONE",
                        ColorIndex = brSys.ColorIndex,
                        LayerName = brSys.LayerName,
                        HasStartFlange = false,
                        HasEndFlange = true,
                        ShowTag = cfg.ShowDuctTag,
                        ShowElev = cfg.ShowDuctElevOnTag
                    };
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        var fbr = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, firstDef, collarExit, Math.Atan2(branchDir.Y, branchDir.X), sc);
                        initRef = new MepFlowDuctPipeCommands.PrevSmartSegRef
                        {
                            BlockRefId = fbr.ObjectId,
                            StartPt = collarExit,
                            EndPt = firstEnd,
                            Dir = branchDir,
                            WidthDrw = brW * sc,
                            Def = firstDef
                        };
                        tr.Commit();
                    }
                    loopStartPt = firstEnd;
                }

                MepFlowDuctPipeCommands.RunSmartDuctRoutingLoop(
                    doc, db, ed,
                    loopStartPt, branchDir, hasInitialPrev: true, initialPrevRef: initRef,
                    brW, brH, brZ, insulOn, brSys, MepDuctShape.Rectangular);
                return true;
            }

            return false;
        }

        private static Point3d DrawSmartBranchCollar(
            Database db, Point3d mainAxisPt, Vector3d mainDir, Vector3d branchDir,
            double mainWMm, double brWMm, double brHMm, double brBopMm,
            bool isShoe45, MepSystemDef sys, double sc)
        {
            double mainHalf = (mainWMm * 0.5) * sc;
            double brHalf = (brWMm * 0.5) * sc;
            double collarLen = (isShoe45 ? 160.0 : 120.0) * sc;
            double shoeFlare = isShoe45 ? (100.0 * sc) : 0.0;

            Point3d wallCenter = mainAxisPt + branchDir * mainHalf;
            Point3d collarEnd = wallCenter + branchDir * collarLen;

            Point3d wUp = wallCenter - mainDir * (brHalf + shoeFlare);
            Point3d wDn = wallCenter + mainDir * brHalf;
            Point3d eUp = collarEnd - mainDir * brHalf;
            Point3d eDn = collarEnd + mainDir * brHalf;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, sys.LayerName, sys.ColorIndex);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                var lUp = new AcadLine(wUp, eUp) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lDn = new AcadLine(wDn, eDn) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lBase = new AcadLine(wUp, wDn) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lOut = new AcadLine(eUp, eDn) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lCl = new AcadLine(mainAxisPt, collarEnd) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 };

                foreach (Entity e in new Entity[] { lUp, lDn, lBase, lOut, lCl })
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                var sm = SmacnaGaugeCalculator.Calculate(brWMm, brHMm, MepDuctShape.Rectangular, MepFlowSettings.Current.DuctPressureClass, MepFlowSettings.Current.DuctMaterial);
                MepFlowXDataHelper.AttachBimData(
                    tr, db, lCl, "DUCT", sys.Name, "RECT", MepFlowSettings.Current.DuctMaterial, $"GA{sm.GaugeNumber}",
                    brWMm, brHMm, brBopMm, brBopMm, 0.0, "NONE", 0.0, sys.ColorIndex);
                tr.Commit();
            }
            return collarEnd;
        }

        private static Point3d ProjectPointOnSeg(Point3d p, Point3d a, Point3d b)
        {
            Vector3d ab = b - a;
            double l2 = ab.LengthSqrd;
            if (l2 < 1e-6) return a;
            double t = Math.Max(0.0, Math.Min(1.0, (p - a).DotProduct(ab) / l2));
            return a + ab * t;
        }
    }
}
