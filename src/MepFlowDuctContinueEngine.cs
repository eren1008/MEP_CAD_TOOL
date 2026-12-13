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
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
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
    // 1. نافذة الخيارات السريعة عند الضغط على أي صاج:
    //    (إكمال نفس المقاس / عمل سلب وتغيير المقاس / بناء صاج تاني أو تفريعة)
    // =========================================================================
    public class DuctClickActionDialog : WpfWindow
    {
        public DuctClickActionChoice Choice { get; private set; } = DuctClickActionChoice.Cancel;

        public DuctClickActionDialog(string sysName, double wMm, double hMm, double bopMm, MepDuctShape shape, bool allowFreeDraw)
        {
            Title = "MEP FLOW — Duct Quick Action (اختر الإجراء على الصاج)";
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
                Text = $"Selected Duct: {sysName}  |  {sizeTxt}  |  BOD {(bopMm >= 0 ? "+" : "")}{bopMm:0}",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 220, 255)),
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });

            root.Children.Add(BuildActionButton(
                $"1. Continue Same Size — إكمال بنفس المقاس ({sizeTxt})",
                "يمتد مباشرة من أقرب طرف للصاج بنفس المقاس والمنسوب والنظام مع كيعان مقوسة 2D و 3D",
                isPrimary: true,
                () => { Choice = DuctClickActionChoice.ContinueSameSize; DialogResult = true; Close(); }));

            root.Children.Add(BuildActionButton(
                "2. Add Reducer & Continue — عمل سلب وإكمال الصاج",
                "يفتح نافذة المسلوب المرئية (Plan & Section) ثم يرسم السلب ويكمل بالمقاس الجديد",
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
                    "يتجاهل الصاج الموجود ويبدأ رسماً حراً بالإعدادات الحالية في اللوحة الجانبية",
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
    // 2. نافذة إعداد الصاج الثاني / التفريعة (Branch / New Duct Dialog)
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
    // 3. قائمة الكليك يمين الذكية على الصاج داخل أوتوكاد (AutoCAD Right-Click Context Menu)
    //    تظهر تلقائياً فقط عند تحديد صاج، وتختفي تماماً عند تحديد الخطوط المعمارية العادية!
    // =========================================================================
    public static class MepFlowDuctContextMenuManager
    {
        private static AcadContextMenu _cme;
        private static AcadMenuItem _rootMenu;
        private static bool _registered;

        public static void Register()
        {
            if (_registered) return;
            try
            {
                _cme = new AcadContextMenu { Title = "MEP FLOW Duct" };

                _rootMenu = new AcadMenuItem("MEP FLOW Duct (إكمال / سلب / تفريعة)");

                var mSame = new AcadMenuItem("Continue Same Size (إكمال بنفس المقاس)");
                mSame.Click += (s, e) => SendCmd("MEPFLOW_CONTINUE_SAME");

                var mRed = new AcadMenuItem("Add Reducer & Continue (عمل سلب وإكمال)");
                mRed.Click += (s, e) => SendCmd("MEPFLOW_CONTINUE_REDUCER");

                var mBranch = new AcadMenuItem("Build Branch / New Duct (بناء صاج تاني / تفريعة)");
                mBranch.Click += (s, e) => SendCmd("MEPFLOW_CONTINUE_BRANCH");

                var mDrag = new AcadMenuItem("Revit Drag / Resize (سحب وتعديل المقاس)");
                mDrag.Click += (s, e) => SendCmd("MEPFLOW_REVIT_DRAG");

                var mNet = new AcadMenuItem("Select Connected Network (تحديد الشبكة كاملة)");
                mNet.Click += (s, e) => SendCmd("MEPFLOW_SELECT_NETWORK");

                _rootMenu.MenuItems.Add(mSame);
                _rootMenu.MenuItems.Add(mRed);
                _rootMenu.MenuItems.Add(mBranch);
                _rootMenu.MenuItems.Add(mDrag);
                _rootMenu.MenuItems.Add(mNet);

                _cme.MenuItems.Add(_rootMenu);
                _cme.Popup += OnContextMenuPopup;

                AcadApp.AddObjectContextMenuExtension(RXObject.GetClass(typeof(AcadLine)), _cme);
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
                    AcadApp.RemoveObjectContextMenuExtension(RXObject.GetClass(typeof(AcadLine)), _cme);
                    _cme = null;
                }
                _registered = false;
            }
            catch { }
        }

        private static void OnContextMenuPopup(object sender, EventArgs e)
        {
            if (_rootMenu == null) return;
            bool isDuctSelected = false;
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
                                if (DuctXDataHelper.TryReadDuctData(tr, doc.Database, oid, out _))
                                {
                                    isDuctSelected = true;
                                    break;
                                }
                            }
                            tr.Commit();
                        }
                    }
                }
            }
            catch { }
            _rootMenu.Visible = isDuctSelected;
        }

        private static void SendCmd(string cmd)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
                doc.SendStringToExecute(cmd + " ", true, false, false);
        }
    }

    // =========================================================================
    // 4. أوامر إكمال الصاج وعمل السلب وبناء صاج ثاني (مع دعم PickFirst الكامل!)
    // =========================================================================
    public class MepFlowDuctContinueCommands
    {
        [CommandMethod("MEPFLOW_CONTINUE_DUCT", CommandFlags.UsePickSet)]
        public void ContinueOrBranchFromDuct()
        {
            RunContinueCommand(forcedMode: null);
        }

        [CommandMethod("MEPFLOW_CONTINUE_SAME", CommandFlags.UsePickSet)]
        public void ContinueDuctSameSize()
        {
            RunContinueCommand(forcedMode: DuctClickActionChoice.ContinueSameSize);
        }

        [CommandMethod("MEPFLOW_CONTINUE_REDUCER", CommandFlags.UsePickSet)]
        public void ContinueDuctWithReducer()
        {
            RunContinueCommand(forcedMode: DuctClickActionChoice.AddReducerAndContinue);
        }

        [CommandMethod("MEPFLOW_CONTINUE_BRANCH", CommandFlags.UsePickSet)]
        public void BuildBranchOrNewDuctFromClicked()
        {
            RunContinueCommand(forcedMode: DuctClickActionChoice.BuildBranchOrNewDuct);
        }

        private void RunContinueCommand(DuctClickActionChoice? forcedMode)
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctRoutingCommand.EnsureDuctLayersExist(db);
            DuctExtraXDataHelper.EnsureInsulationLayer(db);

            ObjectId ductEntityId = ObjectId.Null;
            Point3d? pickPt = null;

            // 1. فحص هل المهندس حدد الصاج بالفعل قبل الضغط (PickFirst / Right-Click Context Menu)
            PromptSelectionResult implied = ed.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null && implied.Value.Count > 0)
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId oid in implied.Value.GetObjectIds())
                    {
                        if (DuctXDataHelper.TryReadDuctData(tr, db, oid, out _))
                        {
                            ductEntityId = oid;
                            break;
                        }
                    }
                    tr.Commit();
                }
                ed.SetImpliedSelection(Array.Empty<ObjectId>());
            }

            // 2. إذا لم يكن هناك صاج محدد مسبقاً -> يطلب اختيار الصاج بنقرة واحدة
            if (ductEntityId.IsNull)
            {
                var peo = new PromptEntityOptions("\nClick on any Duct (اضغط على الصاج للإكمال أو عمل سلب أو بناء صاج تاني): ");
                peo.SetRejectMessage("\nPlease select a Duct line.");
                peo.AddAllowedClass(typeof(AcadLine), true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;

                ductEntityId = per.ObjectId;
                pickPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
            }

            HandleClickedDuctInteractive(doc, db, ed, ductEntityId, pickPt, allowFreeDrawChoice: false, forcedMode: forcedMode, out _);
        }

        /// <summary>
        /// يكشف تلقائياً إذا نقر المستخدم على أو داخل أي صاج قائم أثناء أمر Draw Duct
        /// </summary>
        internal static bool TryFindDuctNearPoint(Database db, Point3d pt, out ObjectId ductCenterId)
        {
            ductCenterId = ObjectId.Null;
            double sc = MepFlowSettings.Current.MmToDrawing;
            double bestScore = double.MaxValue;
            var checkedCenters = new HashSet<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (!(ent is AcadLine)) continue;

                    if (!DuctXDataHelper.TryReadDuctData(tr, db, oid, out MainDuctMetadata dm)) continue;
                    if (!checkedCenters.Add(dm.CenterLineId)) continue;

                    Point3d a = dm.AxisStart, b = dm.AxisEnd;
                    double len = a.DistanceTo(b);
                    if (len < 10.0 * sc) continue;

                    Vector3d dir = (b - a).GetNormal();
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                    double along = (pt - a).DotProduct(dir);
                    double lat = Math.Abs((pt - a).DotProduct(perp));
                    double halfW = (dm.Width * 0.5) * sc;
                    double tolEdge = Math.Max(90.0 * sc, halfW * 0.25);

                    if (along >= -tolEdge && along <= len + tolEdge && lat <= halfW + tolEdge)
                    {
                        double score = lat;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            ductCenterId = dm.CenterLineId;
                        }
                    }
                }
                tr.Commit();
            }

            return !ductCenterId.IsNull;
        }

        /// <summary>
        /// المحرك الموحد لمعالجة الضغط على أي صاج:
        /// (1) إكمال بنفس المقاس، (2) عمل سلب وإكمال، (3) بناء صاج تاني / تفريعة
        /// </summary>
        internal static bool HandleClickedDuctInteractive(
            Document doc,
            Database db,
            Editor ed,
            ObjectId clickedEntityId,
            Point3d? clickPt,
            bool allowFreeDrawChoice,
            DuctClickActionChoice? forcedMode,
            out bool userChoseFreeDraw)
        {
            userChoseFreeDraw = false;
            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            MainDuctMetadata dm;
            MepBimElementData bim = null;
            bool hasBim;
            ObjectId endJointStartId = ObjectId.Null, endJointEndId = ObjectId.Null;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (!DuctXDataHelper.TryReadDuctData(tr, db, clickedEntityId, out dm))
                {
                    ed.WriteMessage("\n[MEP FLOW] Selected line does not contain duct metadata.");
                    tr.Commit();
                    return false;
                }

                hasBim = MepFlowXDataHelper.TryReadBimData(tr, db, dm.CenterLineId, out bim);
                FindDuctEndFlanges(tr, db, dm, sc, out endJointStartId, out endJointEndId);
                tr.Commit();
            }

            // استعادة بيانات النظام والشكل والعزل من الصاج المضغوط عليه
            string sysName = hasBim && !string.IsNullOrWhiteSpace(bim.SystemName)
                ? bim.SystemName : cfg.GetActiveDuctSystem().Name;
            MepSystemDef sys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, sysName, StringComparison.OrdinalIgnoreCase))
                ?? cfg.GetActiveDuctSystem();
            MepDuctShape shape = (hasBim && bim.Shape == "ROUND") ? MepDuctShape.Round
                : ((hasBim && bim.Shape == "OVAL") ? MepDuctShape.Oval : MepDuctShape.Rectangular);
            bool insulOn = hasBim && bim.InsulThickMm > 1.0;

            DuctClickActionChoice choice;
            if (forcedMode.HasValue)
            {
                choice = forcedMode.Value;
            }
            else
            {
                var dlg = new DuctClickActionDialog(sys.Name, dm.Width, dm.Height, dm.Bop, shape, allowFreeDrawChoice);
                if (AcadApp.ShowModalWindow(dlg) != true || dlg.Choice == DuctClickActionChoice.Cancel)
                    return false;
                choice = dlg.Choice;
            }

            if (choice == DuctClickActionChoice.FreeDrawHere)
            {
                userChoseFreeDraw = true;
                return false;
            }

            // مزامنة اللوحة الجانبية مع مقاس ونظام الصاج المختار
            cfg.DuctSystemName = sys.Name;
            cfg.DuctWidthMm = dm.Width;
            cfg.DuctHeightMm = dm.Height;
            if (shape == MepDuctShape.Round) cfg.DuctDiaMm = dm.Width;

            // =================================================================
            // الخيار 1 أو 2: إكمال بنفس المقاس OR عمل سلب وإكمال
            // =================================================================
            if (choice == DuctClickActionChoice.ContinueSameSize || choice == DuctClickActionChoice.AddReducerAndContinue)
            {
                bool useEnd = ResolveContinuationEnd(db, ed, dm, clickPt, sc);
                Point3d contStart = useEnd ? dm.AxisEnd : dm.AxisStart;
                Point3d otherEnd = useEnd ? dm.AxisStart : dm.AxisEnd;
                Vector3d outDir = (contStart - otherEnd).GetNormal();
                ObjectId activeEndFlangeId = useEnd ? endJointEndId : endJointStartId;

                // تجهيز PrevDuctSegRef للصاج القائم ليعمل القص وبناء الكوع المقوس 2D+3D بسلاسة لو لف 90°!
                var existingPrevRef = BuildPrevRefForExistingDuct(db, dm, otherEnd, contStart, outDir, activeEndFlangeId, sc);

                double activeW = dm.Width;
                double activeH = dm.Height;
                double activeZ = dm.Bop;
                Point3d loopStart = contStart;
                MepFlowDuctPipeCommands.PrevDuctSegRef loopPrevRef = existingPrevRef;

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

                    MepFlowDuctPipeCommands.DrawVisualReducerFitting(
                        db, contStart, outDir, oldW, oldH, activeW, activeH, oldZ, activeZ,
                        rdlg.PlanAlign, sys, sc, out Point3d redOutPt);

                    loopStart = redOutPt;
                    loopPrevRef = null; // لا نقص جسم المسلوب إذا انعطف المستخدم مباشرة بعده
                    cfg.DuctWidthMm = activeW;
                    cfg.DuctHeightMm = activeH;
                    if (shape == MepDuctShape.Round) cfg.DuctDiaMm = activeW;
                }

                MepFlowDuctPipeCommands.RunMepFlowDuctRoutingLoop(
                    doc, db, ed,
                    loopStart, outDir, hasInitialPrev: true, initialPrevRef: loopPrevRef,
                    activeW, activeH, activeZ, insulOn, sys, shape);
                return true;
            }

            // =================================================================
            // الخيار 3: بناء صاج تاني / تفريعة (Shoe 45° / Tap 90° / صاج جديد مستقل)
            // =================================================================
            if (choice == DuctClickActionChoice.BuildBranchOrNewDuct)
            {
                var bdlg = new BranchDuctOptionsDialog(dm.Width, dm.Height, dm.Bop, sys.Name);
                if (AcadApp.ShowModalWindow(bdlg) != true) return true;

                MepSystemDef brSys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, bdlg.SelectedSystemName, StringComparison.OrdinalIgnoreCase))
                    ?? sys;
                double brW = bdlg.BranchWidthMm;
                double brH = bdlg.BranchHeightMm;
                double brZ = bdlg.BranchBopMm;

                Point3d branchAnchor = clickPt.HasValue
                    ? ProjectPointOnSeg(clickPt.Value, dm.AxisStart, dm.AxisEnd)
                    : (dm.AxisStart + (dm.AxisEnd - dm.AxisStart) * 0.5);

                if (bdlg.BranchKind == DuctBranchKindChoice.NewIndependentDuct)
                {
                    Point3d newStart = clickPt ?? branchAnchor;
                    if (!clickPt.HasValue)
                    {
                        PromptPointResult pNew = ed.GetPoint($"\nPick start point for new duct ({brW:0}×{brH:0}): ");
                        if (pNew.Status != PromptStatus.OK) return true;
                        newStart = new Point3d(pNew.Value.X, pNew.Value.Y, 0.0);
                    }

                    MepFlowDuctPipeCommands.RunMepFlowDuctRoutingLoop(
                        doc, db, ed,
                        newStart, Vector3d.XAxis, hasInitialPrev: false, initialPrevRef: null,
                        brW, brH, brZ, insulOn, brSys, MepDuctShape.Rectangular);
                    return true;
                }

                // تفريعة Shoe 45° أو Tap 90° مباشرة من جدار الصاج الرئيسي!
                if (!clickPt.HasValue)
                {
                    var pTapOpts = new PromptPointOptions("\nClick takeoff point along the main duct: ");
                    PromptPointResult pTap = ed.GetPoint(pTapOpts);
                    if (pTap.Status != PromptStatus.OK) return true;
                    branchAnchor = ProjectPointOnSeg(new Point3d(pTap.Value.X, pTap.Value.Y, 0.0), dm.AxisStart, dm.AxisEnd);
                }

                var pSideOpts = new PromptPointOptions($"\nPick side / first point for branch duct ({brW:0}×{brH:0}): ")
                {
                    BasePoint = branchAnchor,
                    UseBasePoint = true
                };
                PromptPointResult pSide = ed.GetPoint(pSideOpts);
                if (pSide.Status != PromptStatus.OK) return true;
                Point3d sidePt = new Point3d(pSide.Value.X, pSide.Value.Y, 0.0);

                Vector3d mainDir = (dm.AxisEnd - dm.AxisStart).GetNormal();
                Vector3d mainPerp = DuctGeometryBuilder.Perp2D(mainDir);
                double sideSign = (sidePt - branchAnchor).DotProduct(mainPerp) >= 0.0 ? 1.0 : -1.0;
                Vector3d branchDir = mainPerp * sideSign;

                // رسم وصلة التفريعة (Shoe 45° أو Tap 90°) على جدار الصاج + إرفاق XData للـ 3D View!
                Point3d collarExitPt = DrawBranchTakeoffCollar(
                    db, branchAnchor, mainDir, branchDir, dm.Width, brW, brH, brZ,
                    bdlg.BranchKind == DuctBranchKindChoice.Shoe45Takeoff, brSys, sc);

                // إذا اختار المستخدم نقطة بعيدة على اتجاه الفرع نرسم أول قطعة فوراً ثم نكمل المسار!
                double distFromCollar = (sidePt - collarExitPt).DotProduct(branchDir);
                Point3d loopStartPt = collarExitPt;
                MepFlowDuctPipeCommands.PrevDuctSegRef initRef = null;
                bool hasInit = true;

                if (distFromCollar >= 120.0 * sc)
                {
                    Point3d firstEnd = collarExitPt + branchDir * distFromCollar;
                    initRef = DrawFirstBranchSegment(db, collarExitPt, firstEnd, branchDir, brW, brH, brZ, insulOn, brSys, sc);
                    loopStartPt = firstEnd;
                }

                MepFlowDuctPipeCommands.RunMepFlowDuctRoutingLoop(
                    doc, db, ed,
                    loopStartPt, branchDir, hasInitialPrev: hasInit, initialPrevRef: initRef,
                    brW, brH, brZ, insulOn, brSys, MepDuctShape.Rectangular);
                return true;
            }

            return false;
        }

        private static bool ResolveContinuationEnd(Database db, Editor ed, MainDuctMetadata dm, Point3d? clickPt, double sc)
        {
            if (clickPt.HasValue)
                return clickPt.Value.DistanceTo(dm.AxisEnd) <= clickPt.Value.DistanceTo(dm.AxisStart);

            // عند التشغيل من قائمة الكليك يمين (بدون clickPt): نكتشف تلقائياً الطرف المفتوح!
            bool startConnected = IsDuctEndConnected(db, dm.CenterLineId, dm.AxisStart, sc);
            bool endConnected = IsDuctEndConnected(db, dm.CenterLineId, dm.AxisEnd, sc);

            if (startConnected && !endConnected) return true;
            if (endConnected && !startConnected) return false;

            // إذا كان الطرفان مفتوحين -> نسأل المستخدم بنقرة سريعة أو Enter للافتراضي (End)
            var pko = new PromptKeywordOptions("\nContinue from which duct end? [End/Start] <End>: ");
            pko.Keywords.Add("End");
            pko.Keywords.Add("Start");
            pko.Keywords.Default = "End";
            pko.AllowNone = true;
            PromptResult pkr = ed.GetKeywords(pko);
            if (pkr.Status == PromptStatus.OK && pkr.StringResult == "Start")
                return false;
            return true;
        }

        private static bool IsDuctEndConnected(Database db, ObjectId selfCenterId, Point3d endPt, double sc)
        {
            double tol = 65.0 * sc;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased || oid == selfCenterId) continue;
                    Entity e = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (e is Arc arc && string.Equals(arc.Layer, DuctGeometryBuilder.CenterLayer, StringComparison.OrdinalIgnoreCase))
                    {
                        if (arc.StartPoint.DistanceTo(endPt) <= tol || arc.EndPoint.DistanceTo(endPt) <= tol)
                        { tr.Commit(); return true; }
                    }
                    else if (e is AcadLine ln && string.Equals(ln.Layer, DuctGeometryBuilder.CenterLayer, StringComparison.OrdinalIgnoreCase))
                    {
                        if (ln.StartPoint.DistanceTo(endPt) <= tol || ln.EndPoint.DistanceTo(endPt) <= tol)
                        { tr.Commit(); return true; }
                    }
                }
                tr.Commit();
            }
            return false;
        }

        private static void FindDuctEndFlanges(
            Transaction tr, Database db, MainDuctMetadata dm, double sc,
            out ObjectId startFlangeId, out ObjectId endFlangeId)
        {
            startFlangeId = ObjectId.Null;
            endFlangeId = ObjectId.Null;
            double expectedLen = dm.Width * sc;
            double tol = Math.Max(45.0 * sc, expectedLen * 0.25);

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == dm.CenterLineId || oid == dm.LeftLineId || oid == dm.RightLineId) continue;
                if (tr.GetObject(oid, OpenMode.ForRead) is AcadLine ln)
                {
                    if (Math.Abs(ln.Length - expectedLen) > Math.Max(30.0 * sc, expectedLen * 0.15)) continue;
                    Point3d mid = ln.StartPoint + (ln.EndPoint - ln.StartPoint) * 0.5;
                    if (mid.DistanceTo(dm.AxisStart) <= tol) startFlangeId = oid;
                    else if (mid.DistanceTo(dm.AxisEnd) <= tol) endFlangeId = oid;
                }
            }
        }

        private static MepFlowDuctPipeCommands.PrevDuctSegRef BuildPrevRefForExistingDuct(
            Database db, MainDuctMetadata dm, Point3d otherEnd, Point3d activeEnd, Vector3d outDir, ObjectId endFlangeId, double sc)
        {
            // نعيد اتجاه خطي الجدار والمحور ليكون EndPoint عند الطرف الذي سنكمل منه حتى يعمل القص (Trim) بدقة 100%!
            if (activeEnd.DistanceTo(dm.AxisStart) < activeEnd.DistanceTo(dm.AxisEnd))
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    void SwapEnds(ObjectId oid)
                    {
                        if (!oid.IsNull && !oid.IsErased && tr.GetObject(oid, OpenMode.ForWrite) is AcadLine ln)
                        {
                            Point3d tmp = ln.StartPoint;
                            ln.StartPoint = ln.EndPoint;
                            ln.EndPoint = tmp;
                        }
                    }
                    SwapEnds(dm.CenterLineId);
                    SwapEnds(dm.LeftLineId);
                    SwapEnds(dm.RightLineId);
                    tr.Commit();
                }

                // عند قلب الاتجاه يتبادل الجدار الأيسر والأيمن بالنسبة للاتجاه الجديد outDir
                return new MepFlowDuctPipeCommands.PrevDuctSegRef
                {
                    StartPt = otherEnd,
                    EndPt = activeEnd,
                    Dir = outDir,
                    WidthDrw = dm.Width * sc,
                    LeftLineId = dm.RightLineId,
                    RightLineId = dm.LeftLineId,
                    CenterLineId = dm.CenterLineId,
                    EndJointId = endFlangeId,
                    InsulLeftId = ObjectId.Null,
                    InsulRightId = ObjectId.Null
                };
            }

            return new MepFlowDuctPipeCommands.PrevDuctSegRef
            {
                StartPt = otherEnd,
                EndPt = activeEnd,
                Dir = outDir,
                WidthDrw = dm.Width * sc,
                LeftLineId = dm.LeftLineId,
                RightLineId = dm.RightLineId,
                CenterLineId = dm.CenterLineId,
                EndJointId = endFlangeId,
                InsulLeftId = ObjectId.Null,
                InsulRightId = ObjectId.Null
            };
        }

        private static Point3d DrawBranchTakeoffCollar(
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

            Vector3d upStream = -mainDir;
            Vector3d downStream = mainDir;

            Point3d wUp = wallCenter + upStream * (brHalf + shoeFlare);
            Point3d wDn = wallCenter + downStream * brHalf;
            Point3d eUp = collarEnd + upStream * brHalf;
            Point3d eDn = collarEnd + downStream * brHalf;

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

                // إرفاق XData ليظهر الكولر/التفريعة متصلاً مع الصاج الرئيسي في العرض ثلاثي الأبعاد 3D View!
                var sm = SmacnaGaugeCalculator.Calculate(brWMm, brHMm, MepDuctShape.Rectangular, MepFlowSettings.Current.DuctPressureClass, MepFlowSettings.Current.DuctMaterial);
                MepFlowXDataHelper.AttachBimData(
                    tr, db, lCl, "DUCT", sys.Name, "RECT", MepFlowSettings.Current.DuctMaterial, $"GA{sm.GaugeNumber}",
                    brWMm, brHMm, brBopMm, brBopMm, 0.0, "NONE", 0.0, sys.ColorIndex);

                tr.Commit();
            }

            return collarEnd;
        }

        private static MepFlowDuctPipeCommands.PrevDuctSegRef DrawFirstBranchSegment(
            Database db, Point3d startPt, Point3d endPt, Vector3d dir,
            double wMm, double hMm, double bopMm, bool insulOn, MepSystemDef sys, double sc)
        {
            double wDrw = wMm * sc;
            double hw = wDrw * 0.5;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            var cfg = MepFlowSettings.Current;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                var lLine = new AcadLine(startPt + perp * hw, endPt + perp * hw) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var rLine = new AcadLine(startPt - perp * hw, endPt - perp * hw) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var cLine = new AcadLine(startPt, endPt) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 };
                var jEnd = new AcadLine(endPt + perp * hw, endPt - perp * hw) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };

                foreach (Entity e in new Entity[] { lLine, rLine, cLine, jEnd })
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                DuctXDataHelper.AttachDuctData(tr, db, cLine, lLine, rLine, wMm, hMm, bopMm, dir);
                var sm = SmacnaGaugeCalculator.Calculate(wMm, hMm, MepDuctShape.Rectangular, cfg.DuctPressureClass, cfg.DuctMaterial);
                MepFlowXDataHelper.AttachBimData(
                    tr, db, cLine, "DUCT", sys.Name, "RECT", cfg.DuctMaterial, $"GA{sm.GaugeNumber}",
                    wMm, hMm, bopMm, bopMm, insulOn ? cfg.DuctInsulThickMm : 0.0,
                    insulOn ? (cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE") : "NONE",
                    0.0, sys.ColorIndex);

                if (cfg.ShowDuctTag && startPt.DistanceTo(endPt) >= 400.0 * sc)
                {
                    double ang = Math.Atan2(dir.Y, dir.X);
                    Vector3d tPerp = perp;
                    if (ang > Math.PI * 0.5 || ang <= -Math.PI * 0.5) { ang += Math.PI; tPerp = -tPerp; }
                    var mt = new MText
                    {
                        Layer = DuctGeometryBuilder.TagLayer,
                        Location = startPt + (endPt - startPt) * 0.5 + tPerp * (hw + 130.0 * sc),
                        Rotation = ang,
                        TextHeight = 95.0 * sc,
                        Attachment = AttachmentPoint.BottomCenter,
                        ColorIndex = sys.ColorIndex,
                        Contents = $"{sys.Prefix} {wMm:0}×{hMm:0} · BOD {(bopMm >= 0 ? "+" : "")}{bopMm:0}"
                    };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                }

                tr.Commit();

                return new MepFlowDuctPipeCommands.PrevDuctSegRef
                {
                    StartPt = startPt,
                    EndPt = endPt,
                    Dir = dir,
                    WidthDrw = wDrw,
                    LeftLineId = lLine.ObjectId,
                    RightLineId = rLine.ObjectId,
                    CenterLineId = cLine.ObjectId,
                    EndJointId = jEnd.ObjectId,
                    InsulLeftId = ObjectId.Null,
                    InsulRightId = ObjectId.Null
                };
            }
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
