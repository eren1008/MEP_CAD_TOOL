using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;

namespace HvacDuctPlugin
{
    internal static class NativeTabSelectWin32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        public static bool IsCursorInsideDocViewport(Document doc)
        {
            try
            {
                if (doc == null || doc.Window == null) return false;
                IntPtr hWnd = doc.Window.Handle;
                if (hWnd == IntPtr.Zero) return false;
                if (!GetCursorPos(out POINT pt) || !GetWindowRect(hWnd, out RECT rc)) return false;
                return pt.X >= rc.Left && pt.X <= rc.Right && pt.Y >= rc.Top && pt.Y <= rc.Bottom;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// محرك اختيار شبكة الصاج بالكامل بزر Tab عند التمرير بالماوس (Revit-Style Tab Chain Select):
    /// - بدون أي عبء على حركة الماوس (لا يفتح Transaction أثناء التمرير، بل يحفظ العنصر/النقطة فقط)
    /// - عند الضغط على Tab أثناء وجود الماوس على أي صاج (أو داخل حدوده المزدوجة) يحدد مسار الصاج المتصل بالكامل
    ///   (صاج مستقيم + كيعان + مساليب + تفريعات + فلكس + عزل + دامبرات على نفس النظام)
    /// - يحترم Ctrl+Tab و Alt+Tab وحقول الكتابة وأوامر أوتوكاد النشطة بدون أي تعارض!
    /// </summary>
    public static class MepDuctTabSelectManager
    {
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_TAB = 0x09;

        private static readonly HashSet<Document> _hookedDocs = new HashSet<Document>();
        private static bool _registered;

        private static Document _lastHoverDoc;
        private static ObjectId _lastHoveredId = ObjectId.Null;
        private static Point3d _lastHoverWcs = Point3d.Origin;
        private static int _lastHoverTickMs;

        public static void Register()
        {
            if (_registered) return;
            try
            {
                AttachToDoc(AcadApp.DocumentManager.MdiActiveDocument);
                AcadApp.DocumentManager.DocumentCreated += OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated += OnDocActivated;
                AcadApp.PreTranslateMessage += OnPreTranslateMessage;
                _registered = true;
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_registered) return;
            try
            {
                AcadApp.PreTranslateMessage -= OnPreTranslateMessage;
                AcadApp.DocumentManager.DocumentCreated -= OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated -= OnDocActivated;
                foreach (var d in _hookedDocs.ToList())
                {
                    try { d.Editor.PointMonitor -= OnPointMonitor; } catch { }
                }
                _hookedDocs.Clear();
                _lastHoverDoc = null;
                _lastHoveredId = ObjectId.Null;
                _registered = false;
            }
            catch { }
        }

        private static void OnDocCreated(object sender, DocumentCollectionEventArgs e) => AttachToDoc(e?.Document);
        private static void OnDocActivated(object sender, DocumentCollectionEventArgs e)
        {
            _lastHoveredId = ObjectId.Null;
            AttachToDoc(e?.Document);
        }

        private static void AttachToDoc(Document doc)
        {
            if (doc == null || _hookedDocs.Contains(doc)) return;
            try
            {
                doc.Editor.PointMonitor += OnPointMonitor;
                _hookedDocs.Add(doc);
            }
            catch { }
        }

        /// <summary>
        /// تسجيل فائق السرعة (< 0.01 ms) للعنصر وموضع المؤشر تحت الماوس بدون فتح أي Transaction
        /// </summary>
        private static void OnPointMonitor(object sender, PointMonitorEventArgs e)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || !string.IsNullOrEmpty(doc.CommandInProgress)) return;

                ObjectId hitId = ObjectId.Null;
                FullSubentityPath[] picked = e.Context.GetPickedEntities();
                if (picked != null && picked.Length > 0)
                {
                    for (int i = 0; i < picked.Length; i++)
                    {
                        ObjectId[] ids = picked[i].GetObjectIds();
                        if (ids != null && ids.Length > 0 && !ids[0].IsNull && !ids[0].IsErased)
                        {
                            hitId = ids[0];
                            break;
                        }
                    }
                }

                _lastHoverDoc = doc;
                _lastHoveredId = hitId;
                _lastHoverWcs = e.Context.PointComputed ? e.Context.ComputedPoint : e.Context.RawPoint;
                _lastHoverTickMs = Environment.TickCount;
            }
            catch { }
        }

        private static void OnPreTranslateMessage(object sender, PreTranslateMessageEventArgs e)
        {
            try
            {
                MSG msg = e.Message;
                if (msg.message != WM_KEYDOWN) return;
                if (msg.wParam.ToInt64() != VK_TAB) return;

                // تجاهل التكرار التلقائي عند استمرار الضغط على Tab
                if ((msg.lParam.ToInt64() & (1L << 30)) != 0) return;

                // عدم التدخل مع Ctrl+Tab (التبديل بين اللوحات) أو Alt+Tab
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;

                // عدم التدخل إذا كان التركيز داخل مربع نص أو قائمة منسدلة في الواجهة أو الشريط العلوي
                if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is ComboBox) return;

                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
                if (!NativeTabSelectWin32.IsCursorInsideDocViewport(doc)) return;
                if (_lastHoverDoc != doc) return;

                // يجب أن يكون المؤشر قد تحرك داخل اللوحة حديثاً
                if (unchecked(Environment.TickCount - _lastHoverTickMs) > 60000) return;

                if (TrySelectHoveredDuctNetwork(doc, _lastHoveredId, _lastHoverWcs))
                {
                    e.Handled = true;
                }
            }
            catch { }
        }

        private class DuctNode
        {
            public ObjectId Id;
            public Extents3d Box;
            public bool IsSmart;
            public bool IsAccessory;
            public string SystemGroup; // مثلاً "SUP", "RET", "EXH", أو SystemName للـ Smart Ducts
            public double HalfWidthDrw;
            public List<Point2d> Ports = new List<Point2d>(3);
            public List<ObjectId> LinkedHandles = new List<ObjectId>(3);
        }

        private static bool TrySelectHoveredDuctNetwork(Document doc, ObjectId hoveredId, Point3d hoverWcs)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;
            double sc = MepFlowSettings.Current.MmToDrawing;
            Point2d cursor2 = new Point2d(hoverWcs.X, hoverWcs.Y);

            List<ObjectId> selectedIds = null;
            string systemLabel = "Duct";

            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // 1. التحقق هل العنصر تحت الماوس مباشرة هو صاج (Smart Duct أو صاج كلاسيكي M-DUCT-*)
                ObjectId seedId = ObjectId.Null;
                bool seedIsSmart = false;
                string seedSystemGroup = "";

                if (!hoveredId.IsNull && !hoveredId.IsErased && tr.GetObject(hoveredId, OpenMode.ForRead) is Entity hitEnt)
                {
                    if (TryClassifyDuctEntity(tr, db, hitEnt, out bool isSmart, out bool isAcc, out string sysGrp, out _, out _, out _))
                    {
                        if (!isAcc)
                        {
                            seedId = hoveredId;
                            seedIsSmart = isSmart;
                            seedSystemGroup = sysGrp;
                        }
                    }
                }

                // 2. مسح عناصر الصاج في المساحة الحالية (يُستخدم أيضاً لاكتشاف الصاج إذا كان الماوس في الفراغ بين خطي الصاج!)
                var nodes = new List<DuctNode>(256);
                var nodeById = new Dictionary<ObjectId, DuctNode>(256);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);

                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    if (!TryClassifyDuctEntity(tr, db, ent, out bool isSmart, out bool isAcc, out string sysGrp, out double halfWDrw, out List<Point2d> ports, out List<ObjectId> linked))
                        continue;

                    Extents3d box;
                    try { box = ent.GeometricExtents; }
                    catch { continue; }

                    var node = new DuctNode
                    {
                        Id = oid,
                        Box = box,
                        IsSmart = isSmart,
                        IsAccessory = isAcc,
                        SystemGroup = sysGrp,
                        HalfWidthDrw = halfWDrw,
                        Ports = ports,
                        LinkedHandles = linked
                    };
                    nodes.Add(node);
                    nodeById[oid] = node;
                }

                // إذا لم يصطدم الماوس بخط مباشر (مثلاً كان داخل الفراغ بين خطي الصاج المزدوج)، نبحث عن الصاج الذي يحيط بالمؤشر!
                if (seedId.IsNull)
                {
                    double bestDist = double.MaxValue;
                    double padTol = Math.Max(90.0 * sc, 0.09);

                    foreach (var n in nodes)
                    {
                        if (n.IsAccessory) continue;
                        if (cursor2.X < n.Box.MinPoint.X - padTol || cursor2.X > n.Box.MaxPoint.X + padTol ||
                            cursor2.Y < n.Box.MinPoint.Y - padTol || cursor2.Y > n.Box.MaxPoint.Y + padTol)
                            continue;

                        double dist = double.MaxValue;
                        if (n.Ports.Count >= 2)
                        {
                            double dSeg = DistPointToSeg2D(cursor2, n.Ports[0], n.Ports[1]);
                            double reach = Math.Max(n.HalfWidthDrw + 80.0 * sc, 150.0 * sc);
                            if (dSeg <= reach) dist = dSeg;
                        }
                        else if (cursor2.X >= n.Box.MinPoint.X && cursor2.X <= n.Box.MaxPoint.X &&
                                 cursor2.Y >= n.Box.MinPoint.Y && cursor2.Y <= n.Box.MaxPoint.Y)
                        {
                            dist = 0.0;
                        }

                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            seedId = n.Id;
                            seedIsSmart = n.IsSmart;
                            seedSystemGroup = n.SystemGroup;
                        }
                    }
                }

                if (seedId.IsNull || !nodeById.TryGetValue(seedId, out DuctNode seedNode))
                {
                    tr.Commit();
                    return false;
                }

                systemLabel = string.IsNullOrWhiteSpace(seedSystemGroup) ? "Duct" : seedSystemGroup;

                // 3. تتبع الشبكة المتصلة بالصاج بالكامل (System-Aware BFS — لا يقفز لنظام موازٍ آخر كالراجع/التغذية!)
                var visited = new HashSet<ObjectId> { seedNode.Id };
                var queue = new Queue<DuctNode>();
                queue.Enqueue(seedNode);

                double baseBoxTol = Math.Max(75.0 * sc, 0.075);
                double basePortTol = Math.Max(110.0 * sc, 0.11);

                while (queue.Count > 0)
                {
                    DuctNode cur = queue.Dequeue();

                    // [أ] الروابط المباشرة بالـ Handle (مثل خط المنتصف وخطي الجدار الأيمن والأيسر في الصاج المزدوج)
                    foreach (ObjectId lid in cur.LinkedHandles)
                    {
                        if (!lid.IsNull && !visited.Contains(lid) && nodeById.TryGetValue(lid, out DuctNode ln))
                        {
                            visited.Add(lid);
                            queue.Enqueue(ln);
                        }
                    }

                    // [ب] الاتصال الهندسي مع باقي قطع الصاج والكيعان والمساليب والفلكس والدامبرات على نفس النظام
                    double curPad = Math.Max(baseBoxTol, cur.IsSmart ? (cur.HalfWidthDrw * 0.25 + 45.0 * sc) : baseBoxTol);
                    double x1 = cur.Box.MinPoint.X - curPad, y1 = cur.Box.MinPoint.Y - curPad;
                    double x2 = cur.Box.MaxPoint.X + curPad, y2 = cur.Box.MaxPoint.Y + curPad;

                    for (int i = 0; i < nodes.Count; i++)
                    {
                        DuctNode cand = nodes[i];
                        if (visited.Contains(cand.Id)) continue;

                        if (!AreCompatibleDuctSystems(seedIsSmart, seedSystemGroup, cur, cand))
                            continue;

                        Extents3d cb = cand.Box;
                        if (x1 > cb.MaxPoint.X || x2 < cb.MinPoint.X || y1 > cb.MaxPoint.Y || y2 < cb.MinPoint.Y)
                            continue;

                        bool connected = false;
                        if (cur.Ports.Count >= 2 && cand.Ports.Count >= 2 && cur.IsSmart && cand.IsSmart)
                        {
                            // فحص اتصال دقيق بين أطراف الصاج الذكي (أو تفرع Shoe/Tap على جسم الصاج الرئيسي)
                            double portTol = Math.Max(basePortTol, Math.Min(cur.HalfWidthDrw, cand.HalfWidthDrw) * 0.75 + 55.0 * sc);
                            double bodyTol = Math.Max(cur.HalfWidthDrw, cand.HalfWidthDrw) + 95.0 * sc;

                            foreach (var pA in cur.Ports)
                            {
                                foreach (var pB in cand.Ports)
                                {
                                    if (pA.GetDistanceTo(pB) <= portTol) { connected = true; break; }
                                }
                                if (connected) break;
                                if (DistPointToSeg2D(pA, cand.Ports[0], cand.Ports[1]) <= bodyTol) { connected = true; break; }
                            }
                            if (!connected)
                            {
                                foreach (var pB in cand.Ports)
                                {
                                    if (DistPointToSeg2D(pB, cur.Ports[0], cur.Ports[1]) <= bodyTol) { connected = true; break; }
                                }
                            }
                        }
                        else
                        {
                            // تلامس الصاج الكلاسيكي / الفلكس / الدامبرات / العزل ضمن سماحية محكمة لا تقفز بين شبكتين متوازيتين
                            double tightTol = cand.IsAccessory || cur.IsAccessory
                                ? Math.Max(110.0 * sc, Math.Max(cur.HalfWidthDrw, cand.HalfWidthDrw) + 60.0 * sc)
                                : baseBoxTol;
                            connected =
                                (cur.Box.MinPoint.X - tightTol <= cb.MaxPoint.X) &&
                                (cur.Box.MaxPoint.X + tightTol >= cb.MinPoint.X) &&
                                (cur.Box.MinPoint.Y - tightTol <= cb.MaxPoint.Y) &&
                                (cur.Box.MaxPoint.Y + tightTol >= cb.MinPoint.Y);
                        }

                        if (connected)
                        {
                            visited.Add(cand.Id);
                            // لا نكمل التوسع عبر الاكسسوارات المعزولة حتى لا تقفز لشبكة أخرى، بل نكمل عبر الصاج والكيعان والمساليب والفلكس
                            if (!cand.IsAccessory)
                                queue.Enqueue(cand);
                        }
                    }
                }

                selectedIds = visited.ToList();
                tr.Commit();
            }

            if (selectedIds == null || selectedIds.Count == 0)
                return false;

            ed.SetImpliedSelection(selectedIds.ToArray());
            ed.UpdateScreen();
            MepTopDuctBarManager.RefreshFromSelection(doc);
            ed.WriteMessage($"\n[Tab Select] Selected entire connected duct ({selectedIds.Count} element(s) — {systemLabel}).");
            return true;
        }

        private static bool AreCompatibleDuctSystems(bool seedIsSmart, string seedGroup, DuctNode cur, DuctNode cand)
        {
            if (cand.IsAccessory) return true;
            if (string.Equals(cand.SystemGroup, "SHARED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cur.SystemGroup, "SHARED", StringComparison.OrdinalIgnoreCase))
                return true;

            if (seedIsSmart && cand.IsSmart)
            {
                if (string.Equals(seedGroup, cand.SystemGroup, StringComparison.OrdinalIgnoreCase))
                    return true;
                // السماح بضم الفلكس المتصل بنفس الشبكة
                return string.Equals(cand.SystemGroup, "FLEX", StringComparison.OrdinalIgnoreCase);
            }

            if (string.IsNullOrEmpty(seedGroup) || string.IsNullOrEmpty(cand.SystemGroup))
                return true;

            return string.Equals(seedGroup, cand.SystemGroup, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryClassifyDuctEntity(
            Transaction tr, Database db, Entity ent,
            out bool isSmart, out bool isAccessory, out string systemGroup,
            out double halfWidthDrw, out List<Point2d> ports, out List<ObjectId> linkedHandles)
        {
            isSmart = false;
            isAccessory = false;
            systemGroup = "";
            halfWidthDrw = 0.0;
            ports = new List<Point2d>(3);
            linkedHandles = new List<ObjectId>(3);

            double sc = MepFlowSettings.Current.MmToDrawing;
            string lyr = (ent.Layer ?? "").ToUpperInvariant();

            // استبعاد نصوص التاجات والحمالات من التحديد العشوائي
            if (ent is MText || ent is DBText || lyr == "M-DUCT-TAG" || lyr == "M-HANGER-DUCT")
                return false;

            // 1. صاج MEP FLOW الذكي (BlockReference مع SmartMepDef)
            if (ent is BlockReference br)
            {
                if (SmartMepDef.TryRead(br, out SmartMepDef def))
                {
                    if (def.Kind == "DUCT" || def.Kind == "DUCT_ELBOW" || def.Kind == "DUCT_REDUCER" || def.Kind == "FLEX")
                    {
                        isSmart = true;
                        systemGroup = def.Kind == "FLEX" ? "FLEX" : (def.SystemName ?? "Supply Air");
                        halfWidthDrw = Math.Max(50.0 * sc, (def.WidthMm * 0.5) * sc);

                        Point3d s = def.GetWorldStart(br);
                        Point3d e = def.GetWorldEnd(br);
                        ports.Add(new Point2d(s.X, s.Y));
                        ports.Add(new Point2d(e.X, e.Y));
                        if (def.IsElbow)
                        {
                            Point3d m = def.GetWorldArcMid(br);
                            ports.Add(new Point2d(m.X, m.Y));
                        }
                        return true;
                    }
                    return false; // لا نختار المواسير عند البحث عن صاج
                }

                // دامبرات (VCD / FD / FSD) أو مخارج هواء (Grilles/Diffusers) متصلة بالصاج
                if (lyr == "M-DUCT-ACC" || lyr == "M-DUCT-FD" || lyr == "M-DUCT-GRILLE")
                {
                    isAccessory = true;
                    systemGroup = "SHARED";
                    ports.Add(new Point2d(br.Position.X, br.Position.Y));
                    return true;
                }
                return false;
            }

            // 2. الصاج الكلاسيكي المزدوج ذو بيانات XData (HVAC_DUCT_APP)
            using (ResultBuffer rb = ent.GetXDataForApplication(DuctXDataHelper.AppName))
            {
                if (rb != null)
                {
                    TypedValue[] vals = rb.AsArray();
                    if (vals.Length >= 9)
                    {
                        double wMm = Convert.ToDouble(vals[1].Value);
                        halfWidthDrw = Math.Max(50.0 * sc, (wMm * 0.5) * sc);
                        systemGroup = ResolveClassicDuctLayerGroup(lyr);

                        TryAddHandle(db, vals[6].Value?.ToString(), linkedHandles);
                        TryAddHandle(db, vals[7].Value?.ToString(), linkedHandles);
                        TryAddHandle(db, vals[8].Value?.ToString(), linkedHandles);

                        if (ent is AcadLine ln)
                        {
                            ports.Add(new Point2d(ln.StartPoint.X, ln.StartPoint.Y));
                            ports.Add(new Point2d(ln.EndPoint.X, ln.EndPoint.Y));
                        }
                        return true;
                    }
                }
            }

            // 3. عناصر الصاج الكلاسيكية / الكيعان / المساليب / العزل / الفلكس على طبقات M-DUCT-* أو M-SMOKE-*
            if (lyr.StartsWith("M-DUCT") || lyr.StartsWith("M-SMOKE"))
            {
                systemGroup = ResolveClassicDuctLayerGroup(lyr);
                halfWidthDrw = 150.0 * sc;

                if (ent is AcadLine l)
                {
                    ports.Add(new Point2d(l.StartPoint.X, l.StartPoint.Y));
                    ports.Add(new Point2d(l.EndPoint.X, l.EndPoint.Y));
                }
                else if (ent is Arc a)
                {
                    ports.Add(new Point2d(a.StartPoint.X, a.StartPoint.Y));
                    ports.Add(new Point2d(a.EndPoint.X, a.EndPoint.Y));
                }
                else if (ent is Polyline pl && pl.NumberOfVertices >= 2)
                {
                    ports.Add(pl.GetPoint2dAt(0));
                    ports.Add(pl.GetPoint2dAt(pl.NumberOfVertices - 1));
                }
                return true;
            }

            return false;
        }

        private static string ResolveClassicDuctLayerGroup(string upperLayer)
        {
            if (upperLayer.Contains("-RET")) return "RET";
            if (upperLayer.Contains("-EXH") || upperLayer.Contains("-EXT")) return "EXH";
            if (upperLayer.Contains("-SMK") || upperLayer.StartsWith("M-SMOKE")) return "SMK";
            if (upperLayer.Contains("-FA")) return "FA";
            if (upperLayer == "M-DUCT-CL" || upperLayer == "M-DUCT-INSUL" || upperLayer == "M-DUCT-FLEX") return "SHARED";
            return "SUP";
        }

        private static void TryAddHandle(Database db, string handleHex, List<ObjectId> target)
        {
            if (string.IsNullOrWhiteSpace(handleHex)) return;
            try
            {
                if (long.TryParse(handleHex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out long val))
                {
                    if (db.TryGetObjectId(new Handle(val), out ObjectId oid) && !oid.IsNull && !oid.IsErased)
                        target.Add(oid);
                }
            }
            catch { }
        }

        private static double DistPointToSeg2D(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-9) return p.GetDistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            return p.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy));
        }
    }
}
