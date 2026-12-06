using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public class MepClashItem
    {
        public int ClashNo { get; set; }
        public string ElementA { get; set; }
        public string ElementB { get; set; }
        public double ElevationMm { get; set; }
        public double OverlapMm { get; set; }
        public Point3d Location { get; set; }
        public string Summary => $"#{ClashNo:00}: {ElementA} × {ElementB} @ Z={(ElevationMm >= 0 ? "+" : "")}{ElevationMm:0}mm (Overlap {OverlapMm:0}mm)";
    }

    public class MepTakeoffRow
    {
        public string Category { get; set; }
        public string Description { get; set; }
        public string Quantity { get; set; }
        public string Unit { get; set; }
        public string SpecNote { get; set; }
    }

    public class MepTakeoffSummary
    {
        public double TotalDuctAreaM2 { get; set; }
        public double TotalDuctWeightKg { get; set; }
        public double TotalInsulAreaM2 { get; set; }
        public double TotalFlexLenM { get; set; }
        public double TotalPipeLenM { get; set; }
        public int TotalBlocks { get; set; }
        public int TotalHangers { get; set; }
        public List<MepTakeoffRow> Rows { get; } = new List<MepTakeoffRow>();
    }

    public static class MepFlowLiveResultsStore
    {
        public static List<MepClashItem> LastClashes { get; } = new List<MepClashItem>();
        public static MepTakeoffSummary LastTakeoff { get; set; } = new MepTakeoffSummary();
        public static event Action ResultsUpdated;
        public static void NotifyUpdated() => ResultsUpdated?.Invoke();
    }

    public class MepFlow3DClashAndTakeoffCommands
    {
        // =====================================================================
        // 1. العرض ثلاثي الأبعاد الحقيقي داخل أوتوكاد (MEPFLOW_3D_VIEW & MEPFLOW_CLEAR_3D)
        // =====================================================================
        [CommandMethod("MEPFLOW_3D_VIEW")]
        public void Generate3DModelView()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\n[MEP FLOW 3D View] Generate 3D Solids for [All/Select] <All>: ");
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

            ClearLayerEntities(db, MepFlowXDataHelper.Layer3DModel);
            var elements = CollectAllBimElements(db, targetIds);
            if (elements.Count == 0)
            {
                ed.WriteMessage("\n[MEP FLOW 3D] No ducts or pipes with BIM metadata found. Draw using MEP FLOW or existing Duct/Pipe commands first.");
                return;
            }

            double sc = MepFlowSettings.Current.MmToDrawing;
            int solidsCreated = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.Layer3DModel, 7);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (var el in elements)
                {
                    if (el.Kind == "HANGER") continue;
                    try
                    {
                        Solid3d solid = Build3DSolidForElement(el, sc);
                        if (solid == null) continue;
                        solid.Layer = MepFlowXDataHelper.Layer3DModel;
                        solid.ColorIndex = el.ColorIndex > 0 ? el.ColorIndex : (short)5;
                        space.AppendEntity(solid);
                        tr.AddNewlyCreatedDBObject(solid, true);
                        solidsCreated++;
                    }
                    catch { }
                }

                tr.Commit();
            }

            ed.WriteMessage($"\n[MEP FLOW 3D View] Generated {solidsCreated} true 3D Solid(s) on layer '{MepFlowXDataHelper.Layer3DModel}'. Orbit (Shift+MiddleMouse) or switch to SW Isometric to inspect in 3D!");
        }

        [CommandMethod("MEPFLOW_CLEAR_3D")]
        public void Clear3DModelView()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            int n1 = ClearLayerEntities(doc.Database, MepFlowXDataHelper.Layer3DModel);
            int n2 = ClearLayerEntities(doc.Database, MepFlowXDataHelper.Layer3DClash);
            doc.Editor.WriteMessage($"\n[MEP FLOW 3D] Cleared {n1} 3D model solid(s) and {n2} clash marker(s).");
        }

        // =====================================================================
        // 2. كشف التعارضات ثلاثية الأبعاد (MEPFLOW_CLASH_CHECK)
        // =====================================================================
        [CommandMethod("MEPFLOW_CLASH_CHECK")]
        public void Run3DClashDetection()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\n[MEP FLOW 3D Clash] Check clashes across [All/Select] <All>: ");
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

            ClearLayerEntities(db, MepFlowXDataHelper.Layer3DClash);
            var elements = CollectAllBimElements(db, targetIds)
                .Where(e => e.Kind == "DUCT" || e.Kind == "PIPE" || e.Kind == "FLEX" || e.Kind == "ARMOVER")
                .ToList();

            MepFlowLiveResultsStore.LastClashes.Clear();
            if (elements.Count < 2)
            {
                MepFlowLiveResultsStore.NotifyUpdated();
                ed.WriteMessage("\n[3D Clash] Need at least 2 MEP ducts/pipes to run clash detection.");
                return;
            }

            double sc = MepFlowSettings.Current.MmToDrawing;
            double dToMm = MepFlowSettings.Current.DrawingToMm;
            double clearanceMm = Math.Max(0.0, MepFlowSettings.Current.ClashClearanceMm);

            int clashNo = 0;
            for (int i = 0; i < elements.Count; i++)
            {
                var a = elements[i];
                for (int j = i + 1; j < elements.Count; j++)
                {
                    var b = elements[j];

                    // لا نعتبر اتصال قطعتين متتاليتين من نفس النظام ونفس النوع تعارضاً!
                    bool sameKindAndSys = a.Kind == b.Kind && string.Equals(a.SystemName, b.SystemName, StringComparison.OrdinalIgnoreCase);
                    if (sameKindAndSys) continue;

                    if (!TryCompute3DSegmentClash(a, b, dToMm, clearanceMm, out Point3d hit2D, out double hitZMm, out double overlapMm))
                        continue;

                    clashNo++;
                    MepFlowLiveResultsStore.LastClashes.Add(new MepClashItem
                    {
                        ClashNo = clashNo,
                        ElementA = $"{a.SystemName} ({FormatDim(a)})",
                        ElementB = $"{b.SystemName} ({FormatDim(b)})",
                        ElevationMm = hitZMm,
                        OverlapMm = overlapMm,
                        Location = new Point3d(hit2D.X, hit2D.Y, hitZMm * sc)
                    });
                }
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.Layer3DClash, 1);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (var c in MepFlowLiveResultsStore.LastClashes)
                {
                    Point3d p2 = new Point3d(c.Location.X, c.Location.Y, 0.0);
                    double rad = 260.0 * sc;

                    // دائرة تحذير حمراء في 2D + كرة حمراء 3D في موقع الكلاش الحقيقي بالمنسوب Z!
                    var cir = new Circle(p2, Vector3d.ZAxis, rad) { Layer = MepFlowXDataHelper.Layer3DClash, ColorIndex = 1 };
                    var cross1 = new AcadLine(p2 - new Vector3d(rad, rad, 0), p2 + new Vector3d(rad, rad, 0)) { Layer = MepFlowXDataHelper.Layer3DClash, ColorIndex = 1 };
                    var cross2 = new AcadLine(p2 - new Vector3d(rad, -rad, 0), p2 + new Vector3d(rad, -rad, 0)) { Layer = MepFlowXDataHelper.Layer3DClash, ColorIndex = 1 };
                    var mt = new MText
                    {
                        Layer = MepFlowXDataHelper.Layer3DClash,
                        Location = p2 + new Vector3d(rad * 1.15, rad * 0.5, 0),
                        TextHeight = 95.0 * sc,
                        Attachment = AttachmentPoint.BottomLeft,
                        ColorIndex = 1,
                        Contents = $"CLASH #{c.ClashNo:00} (Z={c.ElevationMm:0}mm)\\P{c.ElementA}\\P× {c.ElementB}"
                    };

                    space.AppendEntity(cir); tr.AddNewlyCreatedDBObject(cir, true);
                    space.AppendEntity(cross1); tr.AddNewlyCreatedDBObject(cross1, true);
                    space.AppendEntity(cross2); tr.AddNewlyCreatedDBObject(cross2, true);
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);

                    try
                    {
                        var sphere = new Solid3d();
                        sphere.CreateSphere(Math.Max(140.0, c.OverlapMm * 0.65) * sc);
                        sphere.TransformBy(Matrix3d.Displacement(c.Location - Point3d.Origin));
                        sphere.Layer = MepFlowXDataHelper.Layer3DClash;
                        sphere.ColorIndex = 1;
                        space.AppendEntity(sphere); tr.AddNewlyCreatedDBObject(sphere, true);
                    }
                    catch { }
                }
                tr.Commit();
            }

            MepFlowLiveResultsStore.NotifyUpdated();
            ed.WriteMessage(
                clashNo == 0
                    ? $"\n[MEP FLOW 3D Clash] ✓ ZERO CLASHES FOUND across {elements.Count} MEP element(s) (Clearance = {clearanceMm:0} mm)!"
                    : $"\n[MEP FLOW 3D Clash] ⚠ Found {clashNo} 3D CLASH(ES)! Marked in RED on layer '{MepFlowXDataHelper.Layer3DClash}'. Click any clash in the side panel to zoom directly to it.");
        }

        // =====================================================================
        // 3. الحصر التلقائي للكميات (MEPFLOW_TAKEOFF & MEPFLOW_EXPORT_TAKEOFF_CSV)
        // =====================================================================
        [CommandMethod("MEPFLOW_TAKEOFF")]
        public void RunMepFlowTakeoff()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\n[MEP FLOW Takeoff] Calculate quantities for [All/Select] <All>: ");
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

            var summary = ComputeTakeoff(db, targetIds);
            MepFlowLiveResultsStore.LastTakeoff = summary;
            MepFlowLiveResultsStore.NotifyUpdated();

            ed.WriteMessage(
                $"\n[MEP FLOW Takeoff] Duct Area={summary.TotalDuctAreaM2:0.1} m² ({summary.TotalDuctWeightKg:0.0} kg SMACNA) | " +
                $"Insul={summary.TotalInsulAreaM2:0.1} m² | Flex={summary.TotalFlexLenM:0.1} m | Pipes={summary.TotalPipeLenM:0.1} m | " +
                $"Blocks={summary.TotalBlocks} | Hangers={summary.TotalHangers}.");

            var pIns = new PromptKeywordOptions("\nInsert Takeoff BOQ Table into CAD drawing? [Yes/No] <Yes>: ");
            pIns.Keywords.Add("Yes");
            pIns.Keywords.Add("No");
            pIns.Keywords.Default = "Yes";
            pIns.AllowNone = true;
            PromptResult rIns = ed.GetKeywords(pIns);
            if (rIns.Status == PromptStatus.OK && rIns.StringResult == "No") return;
            if (rIns.Status == PromptStatus.Cancel) return;

            PromptPointResult ptRes = ed.GetPoint("\nPick top-left corner to insert MEP Takeoff BOQ Table: ");
            if (ptRes.Status != PromptStatus.OK) return;

            InsertTakeoffTableInCad(db, new Point3d(ptRes.Value.X, ptRes.Value.Y, 0.0), summary);
        }

        [CommandMethod("MEPFLOW_EXPORT_TAKEOFF_CSV")]
        public void ExportTakeoffCsv()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            var summary = MepFlowLiveResultsStore.LastTakeoff;
            if (summary == null || summary.Rows.Count == 0)
                summary = ComputeTakeoff(doc.Database, null);

            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export MEP FLOW Takeoff BOQ to CSV (Excel)",
                Filter = "CSV File (*.csv)|*.csv",
                FileName = $"MEP_Takeoff_BOQ_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };
            if (sfd.ShowDialog() != true || string.IsNullOrWhiteSpace(sfd.FileName)) return;

            var sb = new StringBuilder();
            sb.AppendLine("Category,Item Description,Quantity,Unit,Specification / SMACNA Note");
            foreach (var r in summary.Rows)
                sb.AppendLine($"\"{r.Category}\",\"{r.Description}\",\"{r.Quantity}\",\"{r.Unit}\",\"{r.SpecNote}\"");

            File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
            ed.WriteMessage($"\n[MEP FLOW Takeoff] Exported BOQ CSV successfully to: {sfd.FileName}");
        }

        public static void ZoomToClashLocation(Document doc, Point3d loc)
        {
            if (doc == null) return;
            double sc = MepFlowSettings.Current.MmToDrawing;
            double r = 1800.0 * sc;
            string p1 = $"{(loc.X - r).ToString("0.##", CultureInfo.InvariantCulture)},{(loc.Y - r).ToString("0.##", CultureInfo.InvariantCulture)}";
            string p2 = $"{(loc.X + r).ToString("0.##", CultureInfo.InvariantCulture)},{(loc.Y + r).ToString("0.##", CultureInfo.InvariantCulture)}";
            doc.SendStringToExecute($"_ZOOM _W {p1} {p2} ", true, false, false);
        }

        // =====================================================================
        // محركات الحساب الهندسي 3D + Clash + BOQ
        // =====================================================================
        private static List<MepBimElementData> CollectAllBimElements(Database db, IEnumerable<ObjectId> targetIds)
        {
            var list = new List<MepBimElementData>();
            var seen = new HashSet<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                IEnumerable<ObjectId> ids = targetIds != null ? targetIds : space.Cast<ObjectId>();
                foreach (ObjectId oid in ids)
                {
                    if (MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData d) && seen.Add(d.EntityId))
                        list.Add(d);
                }
                tr.Commit();
            }
            return list;
        }

        private static Solid3d Build3DSolidForElement(MepBimElementData el, double sc)
        {
            double wDrw = Math.Max(15.0, el.WidthMm) * sc;
            double hDrw = Math.Max(15.0, el.HeightMm) * sc;

            // 1. صاعد عمودي (Riser) أو نازل رشاش (Armover Drop)
            if (el.Kind == "RISER" || el.Kind == "ARMOVER")
            {
                double zBot = Math.Min(el.StartZBottomMm, el.EndZBottomMm) * sc;
                double zH = Math.Max(80.0 * sc, Math.Abs(el.EndZBottomMm - el.StartZBottomMm) * sc + hDrw * 0.25);
                var s = new Solid3d();
                if (el.Shape == "PIPE" || el.Shape == "ROUND")
                    s.CreateFrustum(zH, wDrw * 0.5, wDrw * 0.5, wDrw * 0.5);
                else
                    s.CreateBox(wDrw, wDrw, zH);

                Point3d ctr = new Point3d(el.StartPt.X, el.StartPt.Y, zBot + zH * 0.5);
                s.TransformBy(Matrix3d.Displacement(ctr - Point3d.Origin));
                return s;
            }

            // 2. صندوق بلوك / ديفيوزر / محبس
            if (el.Kind == "BLOCK")
            {
                var s = new Solid3d();
                s.CreateBox(wDrw, wDrw, hDrw);
                Point3d ctr = new Point3d(el.StartPt.X, el.StartPt.Y, el.StartZBottomMm * sc + hDrw * 0.5);
                s.TransformBy(Matrix3d.Displacement(ctr - Point3d.Origin));
                return s;
            }

            // 3. دكت أو ماسورة أو فليكس بميل حقيقي 3D (StartPt@Z1 -> EndPt@Z2)
            Point3d p1 = new Point3d(el.StartPt.X, el.StartPt.Y, (el.StartZBottomMm + el.HeightMm * 0.5) * sc);
            Point3d p2 = new Point3d(el.EndPt.X, el.EndPt.Y, (el.EndZBottomMm + el.HeightMm * 0.5) * sc);
            Vector3d axis = p2 - p1;
            double len = axis.Length;
            if (len < 10.0 * sc) return null;

            Point3d mid = p1 + axis * 0.5;
            Vector3d uAxis = axis.GetNormal();

            if (el.Shape == "PIPE" || el.Shape == "ROUND" || el.Kind == "PIPE" || el.Kind == "FLEX")
            {
                var cyl = new Solid3d();
                double rad = wDrw * 0.5;
                cyl.CreateFrustum(len, rad, rad, rad);

                // توجيه محور Z المحلي للأسطوانة ليطابق متجه الماسورة 3D (uAxis) تماماً حتى في الصرف المائل!
                Vector3d refUp = Math.Abs(uAxis.Z) < 0.92 ? Vector3d.ZAxis : Vector3d.XAxis;
                Vector3d xAx = refUp.CrossProduct(uAxis).GetNormal();
                Vector3d yAx = uAxis.CrossProduct(xAx).GetNormal();
                Matrix3d mat = Matrix3d.AlignCoordinateSystem(
                    Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                    mid, xAx, yAx, uAxis);
                cyl.TransformBy(mat);
                return cyl;
            }
            else
            {
                // دكت مستطيل / بيضاوي: X المحلي = الطول، Y المحلي = العرض، Z المحلي = الارتفاع
                var box = new Solid3d();
                box.CreateBox(len, wDrw, hDrw);
                Vector3d refUp = Math.Abs(uAxis.Z) < 0.92 ? Vector3d.ZAxis : Vector3d.XAxis;
                Vector3d yAx = refUp.CrossProduct(uAxis).GetNormal();
                Vector3d zAx = uAxis.CrossProduct(yAx).GetNormal();
                Matrix3d mat = Matrix3d.AlignCoordinateSystem(
                    Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                    mid, uAxis, yAx, zAx);
                box.TransformBy(mat);
                return box;
            }
        }

        private static bool TryCompute3DSegmentClash(
            MepBimElementData a, MepBimElementData b, double drawingToMm, double clearanceMm,
            out Point3d hitPt2D, out double hitZMm, out double overlapMm)
        {
            hitPt2D = Point3d.Origin;
            hitZMm = 0.0;
            overlapMm = 0.0;

            // فحص سريع بالارتفاع Z أولاً (إذا كانا على منسوبين منفصلين تماماً لا يوجد تعارض!)
            double aMinZ = a.MinZMm, aMaxZ = a.MaxZMm;
            double bMinZ = b.MinZMm, bMaxZ = b.MaxZMm;
            if (aMaxZ + clearanceMm < bMinZ || bMaxZ + clearanceMm < aMinZ)
                return false;

            // أقرب نقطتين في المستوى الأفقي XY بين محوري العنصرين
            ClosestPointsBetweenSegments2D(a.StartPt, a.EndPt, b.StartPt, b.EndPt, out Point3d cA, out Point3d cB, out double tA, out double tB);
            double distXYMm = cA.DistanceTo(cB) * drawingToMm;
            double halfSumW = (a.WidthMm * 0.5) + (b.WidthMm * 0.5) + clearanceMm;
            if (distXYMm >= halfSumW) return false;

            // التحقق الدقيق من المنسوب Z عند نقطة التقاطع الفعلية (tA, tB) لمراعاة المواسير المائلة!
            double zBotA = a.StartZBottomMm + (a.EndZBottomMm - a.StartZBottomMm) * tA;
            double zTopA = zBotA + a.HeightMm;
            double zBotB = b.StartZBottomMm + (b.EndZBottomMm - b.StartZBottomMm) * tB;
            double zTopB = zBotB + b.HeightMm;

            double zOverlap = Math.Min(zTopA, zTopB) - Math.Max(zBotA, zBotB) + clearanceMm;
            if (zOverlap <= 0.0) return false;

            hitPt2D = cA + (cB - cA) * 0.5;
            hitZMm = (Math.Max(zBotA, zBotB) + Math.Min(zTopA, zTopB)) * 0.5;
            overlapMm = Math.Min(halfSumW - distXYMm, zOverlap);
            return true;
        }

        private static void ClosestPointsBetweenSegments2D(
            Point3d p1, Point3d q1, Point3d p2, Point3d q2,
            out Point3d c1, out Point3d c2, out double s, out double t)
        {
            double d1x = q1.X - p1.X, d1y = q1.Y - p1.Y;
            double d2x = q2.X - p2.X, d2y = q2.Y - p2.Y;
            double rx = p1.X - p2.X, ry = p1.Y - p2.Y;
            double a = d1x * d1x + d1y * d1y;
            double e = d2x * d2x + d2y * d2y;
            double f = d2x * rx + d2y * ry;

            if (a <= 1e-6 && e <= 1e-6) { s = 0; t = 0; }
            else if (a <= 1e-6) { s = 0; t = Math.Max(0, Math.Min(1, f / e)); }
            else
            {
                double c = d1x * rx + d1y * ry;
                if (e <= 1e-6) { t = 0; s = Math.Max(0, Math.Min(1, -c / a)); }
                else
                {
                    double b = d1x * d2x + d1y * d2y;
                    double denom = a * e - b * b;
                    s = Math.Abs(denom) > 1e-6 ? Math.Max(0, Math.Min(1, (b * f - c * e) / denom)) : 0.0;
                    t = (b * s + f) / e;
                    if (t < 0.0) { t = 0.0; s = Math.Max(0, Math.Min(1, -c / a)); }
                    else if (t > 1.0) { t = 1.0; s = Math.Max(0, Math.Min(1, (b - c) / a)); }
                }
            }
            c1 = new Point3d(p1.X + d1x * s, p1.Y + d1y * s, 0.0);
            c2 = new Point3d(p2.X + d2x * t, p2.Y + d2y * t, 0.0);
        }

        public static MepTakeoffSummary ComputeTakeoff(Database db, IEnumerable<ObjectId> targetIds)
        {
            var sum = new MepTakeoffSummary();
            var elements = CollectAllBimElements(db, targetIds);
            double dToM = MepFlowSettings.Current.DrawingToMm / 1000.0;

            var ductGroups = new Dictionary<string, (double AreaM2, double WeightKg, double InsulM2, string Gauge)>();
            var pipeGroups = new Dictionary<string, double>();
            var blockGroups = new Dictionary<string, int>();

            foreach (var el in elements)
            {
                double lenM = el.LengthMm * dToM;
                if (el.Kind == "DUCT")
                {
                    double perimM = el.Shape == "ROUND"
                        ? (Math.PI * el.WidthMm / 1000.0)
                        : (2.0 * (el.WidthMm + el.HeightMm) / 1000.0);
                    double areaM2 = perimM * lenM;
                    var sm = SmacnaGaugeCalculator.Calculate(el.WidthMm, el.HeightMm,
                        el.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular,
                        MepFlowSettings.Current.DuctPressureClass, el.Material);
                    double wtKg = areaM2 * sm.WeightKgPerM2;
                    double insM2 = el.InsulThickMm > 0.5 ? areaM2 * 1.08 : 0.0;

                    sum.TotalDuctAreaM2 += areaM2;
                    sum.TotalDuctWeightKg += wtKg;
                    sum.TotalInsulAreaM2 += insM2;

                    string key = $"{el.SystemName} — Gauge {sm.GaugeNumber} ({el.Material})";
                    if (ductGroups.TryGetValue(key, out var cur))
                        ductGroups[key] = (cur.AreaM2 + areaM2, cur.WeightKg + wtKg, cur.InsulM2 + insM2, $"GA{sm.GaugeNumber}");
                    else
                        ductGroups[key] = (areaM2, wtKg, insM2, $"GA{sm.GaugeNumber}");
                }
                else if (el.Kind == "FLEX")
                {
                    sum.TotalFlexLenM += lenM;
                }
                else if (el.Kind == "PIPE")
                {
                    sum.TotalPipeLenM += lenM;
                    string key = $"{el.SystemName} | {el.Material} | {el.Spec}";
                    pipeGroups[key] = pipeGroups.TryGetValue(key, out double cur) ? cur + lenM : lenM;
                }
                else if (el.Kind == "BLOCK" || el.Kind == "ARMOVER")
                {
                    sum.TotalBlocks++;
                    string key = $"{el.SystemName} — {el.Material} ({el.Spec})";
                    blockGroups[key] = blockGroups.TryGetValue(key, out int cur) ? cur + 1 : 1;
                }
                else if (el.Kind == "HANGER")
                {
                    sum.TotalHangers++;
                }
            }

            foreach (var kv in ductGroups.OrderBy(k => k.Key))
                sum.Rows.Add(new MepTakeoffRow { Category = "HVAC DUCT", Description = kv.Key, Quantity = $"{kv.Value.AreaM2:0.1}", Unit = "m²", SpecNote = $"Weight: {kv.Value.WeightKg:0.0} kg | Insul: {kv.Value.InsulM2:0.1} m²" });

            if (sum.TotalFlexLenM > 0.05)
                sum.Rows.Add(new MepTakeoffRow { Category = "HVAC FLEX", Description = "Insulated Flexible Ducts", Quantity = $"{sum.TotalFlexLenM:0.1}", Unit = "m", SpecNote = "Acoustic / Thermal Flex" });

            foreach (var kv in pipeGroups.OrderBy(k => k.Key))
                sum.Rows.Add(new MepTakeoffRow { Category = "PIPING", Description = kv.Key, Quantity = $"{kv.Value:0.1}", Unit = "m", SpecNote = "Include +10% fittings allowance" });

            foreach (var kv in blockGroups.OrderBy(k => k.Key))
                sum.Rows.Add(new MepTakeoffRow { Category = "BLOCKS / EQ", Description = kv.Key, Quantity = $"{kv.Value}", Unit = "Nos", SpecNote = "Terminals / Valves / Sprinklers" });

            if (sum.TotalHangers > 0)
                sum.Rows.Add(new MepTakeoffRow { Category = "SUPPORTS", Description = "Duct Trapeze & Pipe Clevis Hangers", Quantity = $"{sum.TotalHangers}", Unit = "Nos", SpecNote = MepFlowSettings.Current.HangerRodSize });

            return sum;
        }

        private static void InsertTakeoffTableInCad(Database db, Point3d topLeft, MepTakeoffSummary sum)
        {
            double sc = MepFlowSettings.Current.MmToDrawing;
            double w1 = 1800 * sc, w2 = 4200 * sc, w3 = 1200 * sc, w4 = 900 * sc, w5 = 2900 * sc;
            double totW = w1 + w2 + w3 + w4 + w5;
            double titleH = 520 * sc, rowH = 340 * sc;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, DuctGeometryBuilder.TagLayer, 7);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double x0 = topLeft.X, yCur = topLeft.Y;

                void Box(double a, double b, double c, double d, short col)
                {
                    var pl = new DbPolyline(4);
                    pl.AddVertexAt(0, new Point2d(a, b), 0, 12 * sc, 12 * sc);
                    pl.AddVertexAt(1, new Point2d(c, b), 0, 12 * sc, 12 * sc);
                    pl.AddVertexAt(2, new Point2d(c, d), 0, 12 * sc, 12 * sc);
                    pl.AddVertexAt(3, new Point2d(a, d), 0, 12 * sc, 12 * sc);
                    pl.Closed = true; pl.Layer = DuctGeometryBuilder.TagLayer; pl.ColorIndex = col;
                    space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                }
                void Txt(string s, double x, double y, double h, AttachmentPoint att, short col)
                {
                    var mt = new MText { Layer = DuctGeometryBuilder.TagLayer, Location = new Point3d(x, y, 0), TextHeight = h * sc, Attachment = att, ColorIndex = col, Contents = s };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                }

                Box(x0, yCur - titleH, x0 + totW, yCur, 4);
                Txt("MEP FLOW — QUANTITIES TAKEOFF & SMACNA BOQ SCHEDULE", x0 + totW * 0.5, yCur - titleH * 0.5, 145, AttachmentPoint.MiddleCenter, 2);
                yCur -= titleH;

                Box(x0, yCur - rowH, x0 + totW, yCur, 7);
                Txt("CATEGORY", x0 + 90 * sc, yCur - rowH * 0.5, 95, AttachmentPoint.MiddleLeft, 2);
                Txt("DESCRIPTION", x0 + w1 + 90 * sc, yCur - rowH * 0.5, 95, AttachmentPoint.MiddleLeft, 2);
                Txt("QTY", x0 + w1 + w2 + w3 * 0.5, yCur - rowH * 0.5, 95, AttachmentPoint.MiddleCenter, 2);
                Txt("UNIT", x0 + w1 + w2 + w3 + w4 * 0.5, yCur - rowH * 0.5, 95, AttachmentPoint.MiddleCenter, 2);
                Txt("SPEC / SMACNA", x0 + w1 + w2 + w3 + w4 + 90 * sc, yCur - rowH * 0.5, 95, AttachmentPoint.MiddleLeft, 2);
                yCur -= rowH;

                foreach (var r in sum.Rows)
                {
                    double yBot = yCur - rowH, yMid = yCur - rowH * 0.5;
                    var hl = new AcadLine(new Point3d(x0, yBot, 0), new Point3d(x0 + totW, yBot, 0)) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 8 };
                    space.AppendEntity(hl); tr.AddNewlyCreatedDBObject(hl, true);

                    Txt(r.Category, x0 + 90 * sc, yMid, 88, AttachmentPoint.MiddleLeft, 4);
                    Txt(r.Description, x0 + w1 + 90 * sc, yMid, 88, AttachmentPoint.MiddleLeft, 7);
                    Txt(r.Quantity, x0 + w1 + w2 + w3 * 0.5, yMid, 92, AttachmentPoint.MiddleCenter, 3);
                    Txt(r.Unit, x0 + w1 + w2 + w3 + w4 * 0.5, yMid, 88, AttachmentPoint.MiddleCenter, 7);
                    Txt(r.SpecNote, x0 + w1 + w2 + w3 + w4 + 90 * sc, yMid, 84, AttachmentPoint.MiddleLeft, 2);
                    yCur = yBot;
                }

                Box(x0, yCur, x0 + totW, topLeft.Y, 4);
                tr.Commit();
            }
        }

        private static string FormatDim(MepBimElementData e) =>
            e.Kind == "PIPE" || e.Shape == "ROUND" ? $"Ø{e.WidthMm:0}" : $"{e.WidthMm:0}×{e.HeightMm:0}";

        private static int ClearLayerEntities(Database db, string layerName)
        {
            int count = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (ObjectId id in space)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent != null && string.Equals(ent.Layer, layerName, StringComparison.OrdinalIgnoreCase))
                    {
                        ent.UpgradeOpen();
                        ent.Erase();
                        count++;
                    }
                }
                tr.Commit();
            }
            return count;
        }
    }
}
