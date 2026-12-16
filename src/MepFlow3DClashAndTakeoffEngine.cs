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
using DbRegion = Autodesk.AutoCAD.DatabaseServices.Region;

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
        // 1. العرض ثلاثي الأبعاد الحقيقي للدكتات والمواسير والفيتنج (الكيعان والمساليب والصواعد)
        // =====================================================================
        [CommandMethod("MEPFLOW_3D_VIEW")]
        public void Generate3DModelView()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\n[MEP FLOW 3D View] Generate 3D Solids (Ducts, Pipes & Fittings) for [All/Select] <All>: ");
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
            var elements = CollectAllBimElementsWithFittings(db, targetIds);
            if (elements.Count == 0)
            {
                ed.WriteMessage("\n[MEP FLOW 3D] No ducts, pipes, or fittings found. Draw using MEP FLOW or Duct/Pipe commands first.");
                return;
            }

            double sc = MepFlowSettings.Current.MmToDrawing;
            int solidsCreated = 0;
            int fittingsCreated = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.Layer3DModel, 7);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (var el in elements)
                {
                    if (el.Kind == "HANGER") continue;
                    try
                    {
                        var solids = Build3DSolidsForElement(el, sc);
                        if (solids == null || solids.Count == 0) continue;
                        short col = el.ColorIndex > 0 ? el.ColorIndex : (short)5;
                        foreach (var solid in solids)
                        {
                            solid.Layer = MepFlowXDataHelper.Layer3DModel;
                            solid.ColorIndex = col;
                            space.AppendEntity(solid);
                            tr.AddNewlyCreatedDBObject(solid, true);
                            solidsCreated++;
                        }
                        if (el.Kind == "DUCT_ELBOW" || el.Kind == "PIPE_ELBOW" || el.Kind == "DUCT_REDUCER" || el.Kind == "PIPE_REDUCER")
                            fittingsCreated++;
                    }
                    catch { }
                }

                tr.Commit();
            }

            ed.WriteMessage($"\n[MEP FLOW 3D View] Generated {solidsCreated} true 3D Solid(s) including {fittingsCreated} 3D Fitting(s) (Elbows & Reducers) on layer '{MepFlowXDataHelper.Layer3DModel}'.");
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
            var elements = CollectAllBimElementsWithFittings(db, targetIds)
                .Where(e => e.Kind == "DUCT" || e.Kind == "PIPE" || e.Kind == "FLEX" || e.Kind == "ARMOVER"
                         || e.Kind == "DUCT_ELBOW" || e.Kind == "PIPE_ELBOW" || e.Kind == "DUCT_REDUCER" || e.Kind == "PIPE_REDUCER")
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

                    // تجاهل اتصال عناصر نفس النظام ونفس العائلة (مثل دكت متصل بكوعه أو مسلوبه)
                    bool sameFamily = BaseFamily(a.Kind) == BaseFamily(b.Kind)
                                      && string.Equals(a.SystemName, b.SystemName, StringComparison.OrdinalIgnoreCase);
                    if (sameFamily) continue;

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
        // جمع كافة العناصر + الاكتشاف التلقائي للكيعان والمساليب القديمة (التي رُسمت قبل v13.2!)
        // =====================================================================
        private static List<MepBimElementData> CollectAllBimElementsWithFittings(Database db, IEnumerable<ObjectId> targetIds)
        {
            var list = new List<MepBimElementData>();
            var seen = new HashSet<ObjectId>();
            double sc = MepFlowSettings.Current.MmToDrawing;
            double snapTol = Math.Max(45.0 * sc, 0.045);

            var candidateArcs = new List<(ObjectId Id, Arc Arc, string Layer)>();
            var candidateCenterLines = new List<(ObjectId Id, Point3d A, Point3d B, string Layer)>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                IEnumerable<ObjectId> ids = targetIds != null ? targetIds : space.Cast<ObjectId>();

                foreach (ObjectId oid in ids)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData d) && seen.Add(d.EntityId))
                    {
                        list.Add(d);
                        continue;
                    }

                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    string uLyr = (ent.Layer ?? "").ToUpperInvariant();

                    if (ent is Arc arc && (uLyr == DuctGeometryBuilder.CenterLayer || uLyr == PipeCatalog.PipeCenterLayer || uLyr.StartsWith("P-") || uLyr.StartsWith("M-DUCT")))
                    {
                        candidateArcs.Add((oid, arc, uLyr));
                    }
                    else if (ent is AcadLine ln && (uLyr == DuctGeometryBuilder.CenterLayer || uLyr == PipeCatalog.PipeCenterLayer))
                    {
                        candidateCenterLines.Add((oid, ln.StartPoint, ln.EndPoint, uLyr));
                    }
                }

                // 1. ربط أي قوس محور كوع (Arc) مرسوم سابقاً بدون XData مع الدكت أو الماسورة الملاصقة له
                var straightHosts = list.Where(e => e.Kind == "DUCT" || e.Kind == "PIPE").ToList();
                foreach (var ca in candidateArcs)
                {
                    if (seen.Contains(ca.Id)) continue;
                    Point3d aStart = ca.Arc.StartPoint;
                    Point3d aEnd = ca.Arc.EndPoint;

                    MepBimElementData host1 = FindHostTouchingPoint(straightHosts, aStart, snapTol);
                    MepBimElementData host2 = FindHostTouchingPoint(straightHosts, aEnd, snapTol);
                    MepBimElementData host = host1 ?? host2;
                    if (host == null) continue;

                    // للتحقق أنه قوس المحور (وليس قوس الجدار الداخلي/الخارجي): يجب أن يلامس طرفاه محوري القطعتين!
                    if (ca.Layer != DuctGeometryBuilder.CenterLayer && ca.Layer != PipeCatalog.PipeCenterLayer)
                    {
                        if (host1 == null || host2 == null) continue;
                    }

                    seen.Add(ca.Id);
                    list.Add(new MepBimElementData
                    {
                        EntityId = ca.Id,
                        Kind = host.Kind == "PIPE" ? "PIPE_ELBOW" : "DUCT_ELBOW",
                        SystemName = host.SystemName,
                        Shape = host.Shape,
                        Material = host.Material,
                        Spec = host.Spec,
                        WidthMm = host.WidthMm,
                        HeightMm = host.HeightMm,
                        StartZBottomMm = host.StartZBottomMm,
                        EndZBottomMm = host.EndZBottomMm,
                        InsulThickMm = host.InsulThickMm,
                        InsulPos = host.InsulPos,
                        SlopePct = host.SlopePct,
                        StartPt = aStart,
                        EndPt = aEnd,
                        IsArc = true,
                        ArcCenter = ca.Arc.Center,
                        ArcRadius = ca.Arc.Radius,
                        ArcStartAngle = ca.Arc.StartAngle,
                        ArcEndAngle = ca.Arc.EndAngle,
                        ColorIndex = host.ColorIndex,
                        LayerName = host.LayerName
                    });
                }

                // 2. ربط أي خط محور مسلوب قديم (Line على M-DUCT-CL أو P-PIPE-CL بدون XData)
                foreach (var cl in candidateCenterLines)
                {
                    if (seen.Contains(cl.Id)) continue;
                    var h1 = FindHostTouchingPoint(straightHosts, cl.A, snapTol);
                    var h2 = FindHostTouchingPoint(straightHosts, cl.B, snapTol);
                    if (h1 == null || h2 == null || h1.EntityId == h2.EntityId || h1.Kind != h2.Kind) continue;

                    seen.Add(cl.Id);
                    if (h1.Kind == "DUCT")
                    {
                        string rSpec = string.Format(CultureInfo.InvariantCulture, "REDUCER:{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:0", h1.WidthMm, h1.HeightMm, h2.WidthMm, h2.HeightMm);
                        list.Add(new MepBimElementData
                        {
                            EntityId = cl.Id, Kind = "DUCT_REDUCER", SystemName = h1.SystemName, Shape = h1.Shape,
                            Material = h1.Material, Spec = rSpec,
                            WidthMm = Math.Max(h1.WidthMm, h2.WidthMm), HeightMm = Math.Max(h1.HeightMm, h2.HeightMm),
                            StartZBottomMm = h1.StartZBottomMm, EndZBottomMm = h2.StartZBottomMm,
                            StartPt = cl.A, EndPt = cl.B, ColorIndex = h1.ColorIndex, LayerName = h1.LayerName
                        });
                    }
                    else
                    {
                        string rSpec = string.Format(CultureInfo.InvariantCulture, "REDUCER:{0:0.##}:{1:0.##}", h1.WidthMm, h2.WidthMm);
                        list.Add(new MepBimElementData
                        {
                            EntityId = cl.Id, Kind = "PIPE_REDUCER", SystemName = h1.SystemName, Shape = "PIPE",
                            Material = h1.Material, Spec = rSpec,
                            WidthMm = Math.Max(h1.WidthMm, h2.WidthMm), HeightMm = Math.Max(h1.WidthMm, h2.WidthMm),
                            StartZBottomMm = h1.StartZBottomMm, EndZBottomMm = h2.StartZBottomMm,
                            StartPt = cl.A, EndPt = cl.B, ColorIndex = h1.ColorIndex, LayerName = h1.LayerName
                        });
                    }
                }

                tr.Commit();
            }
            return list;
        }

        private static MepBimElementData FindHostTouchingPoint(List<MepBimElementData> hosts, Point3d pt, double tol)
        {
            Point2d p2 = new Point2d(pt.X, pt.Y);
            foreach (var h in hosts)
            {
                if (new Point2d(h.StartPt.X, h.StartPt.Y).GetDistanceTo(p2) <= tol ||
                    new Point2d(h.EndPt.X, h.EndPt.Y).GetDistanceTo(p2) <= tol)
                    return h;
            }
            return null;
        }

        // =====================================================================
        // محرك توليد المجسمات ثلاثية الأبعاد (Straight + Curved Elbows + Tapered Reducers + Risers)
        // =====================================================================
        private static List<Solid3d> Build3DSolidsForElement(MepBimElementData el, double sc)
        {
            var res = new List<Solid3d>();
            double wDrw = Math.Max(15.0, el.WidthMm) * sc;
            double hDrw = Math.Max(15.0, el.HeightMm) * sc;

            // 1. كوع دكت أو كوع ماسورة مقوّس ثلاثي الأبعاد حقيقي!
            if ((el.Kind == "DUCT_ELBOW" || el.Kind == "PIPE_ELBOW") && el.IsArc && el.ArcRadius > 2.0 * sc)
            {
                bool isRound = el.Kind == "PIPE_ELBOW" || el.Shape == "ROUND";
                if (!isRound)
                {
                    Solid3d exactRectElbow = BuildExactRectangularElbowSolid3D(el, wDrw, hDrw, sc);
                    if (exactRectElbow != null) { res.Add(exactRectElbow); return res; }
                }

                // كوع دائري سلس (مواسير أو دكت دائري) — أسطوانات + كرات مدمجة بـ BoolUnite
                return BuildSmoothCurvedRoundElbowSolids3D(el, wDrw * 0.5, sc);
            }

            // 2. مسلوب دكت ثلاثي الأبعاد (Rectangular Tapered Extrusion / Multi-Slice أو Round Frustum)
            if (el.Kind == "DUCT_REDUCER")
            {
                return BuildDuctReducerSolids3D(el, sc);
            }

            // 3. مسلوب ماسورة مخروطي ثلاثي الأبعاد حقيقي (CreateFrustum)
            if (el.Kind == "PIPE_REDUCER")
            {
                Solid3d pipeRed = BuildPipeReducerSolid3D(el, sc);
                if (pipeRed != null) { res.Add(pipeRed); return res; }
            }

            // 4. صاعد عمودي (Riser) أو نازل رشاش (Armover Drop)
            if (el.Kind == "RISER" || el.Kind == "ARMOVER")
            {
                double zBot = Math.Min(el.StartZBottomMm, el.EndZBottomMm) * sc;
                double ductHDrw = (el.Shape == "PIPE" || el.Shape == "ROUND") ? wDrw : Math.Max(100.0 * sc, Math.Min(hDrw, wDrw));
                double zH = Math.Max(120.0 * sc, Math.Abs(el.EndZBottomMm - el.StartZBottomMm) * sc + ductHDrw);
                var s = new Solid3d();
                double shaftLen = el.StartPt.DistanceTo(el.EndPt);

                if (el.Shape == "PIPE" || el.Shape == "ROUND")
                {
                    s.CreateFrustum(zH, wDrw * 0.5, wDrw * 0.5, wDrw * 0.5);
                    Point3d ctr = new Point3d(el.StartPt.X, el.StartPt.Y, zBot + zH * 0.5);
                    s.TransformBy(Matrix3d.Displacement(ctr - Point3d.Origin));
                }
                else
                {
                    double bx = shaftLen > 20.0 * sc ? shaftLen : wDrw;
                    s.CreateBox(bx, wDrw, zH);
                    double rot = shaftLen > 20.0 * sc ? Math.Atan2(el.EndPt.Y - el.StartPt.Y, el.EndPt.X - el.StartPt.X) : 0.0;
                    if (Math.Abs(rot) > 1e-5)
                        s.TransformBy(Matrix3d.Rotation(rot, Vector3d.ZAxis, Point3d.Origin));
                    Point3d mid = shaftLen > 20.0 * sc ? (el.StartPt + (el.EndPt - el.StartPt) * 0.5) : el.StartPt;
                    Point3d ctr = new Point3d(mid.X, mid.Y, zBot + zH * 0.5);
                    s.TransformBy(Matrix3d.Displacement(ctr - Point3d.Origin));
                }
                res.Add(s);
                return res;
            }

            // 5. صندوق بلوك / ديفيوزر / محبس
            if (el.Kind == "BLOCK")
            {
                var s = new Solid3d();
                s.CreateBox(wDrw, wDrw, hDrw);
                Point3d ctr = new Point3d(el.StartPt.X, el.StartPt.Y, el.StartZBottomMm * sc + hDrw * 0.5);
                s.TransformBy(Matrix3d.Displacement(ctr - Point3d.Origin));
                res.Add(s);
                return res;
            }

            // 6. دكت أو ماسورة أو فليكس مستقيم بميل حقيقي 3D
            Point3d p1 = new Point3d(el.StartPt.X, el.StartPt.Y, (el.StartZBottomMm + el.HeightMm * 0.5) * sc);
            Point3d p2 = new Point3d(el.EndPt.X, el.EndPt.Y, (el.EndZBottomMm + el.HeightMm * 0.5) * sc);
            Vector3d axis = p2 - p1;
            double len = axis.Length;
            if (len < 5.0 * sc) return res;

            if (el.Shape == "PIPE" || el.Shape == "ROUND" || el.Kind == "PIPE" || el.Kind == "FLEX")
                res.Add(MakeAlignedCylinder(p1, p2, wDrw * 0.5, wDrw * 0.5));
            else
                res.Add(MakeAlignedBox(p1, p2, wDrw, hDrw));

            return res;
        }

        private static Solid3d BuildExactRectangularElbowSolid3D(MepBimElementData el, double wDrw, double hDrw, double sc)
        {
            double sweep = el.ArcEndAngle - el.ArcStartAngle;
            while (sweep <= 0.0) sweep += Math.PI * 2.0;
            if (sweep < 0.02 || sweep > Math.PI * 1.95) return null;

            double rIn = Math.Max(2.0 * sc, el.ArcRadius - wDrw * 0.5);
            double rOut = el.ArcRadius + wDrw * 0.5;
            double bulge = Math.Tan(sweep * 0.25);

            double c1 = Math.Cos(el.ArcStartAngle), s1 = Math.Sin(el.ArcStartAngle);
            double c2 = Math.Cos(el.ArcEndAngle), s2 = Math.Sin(el.ArcEndAngle);
            double cx = el.ArcCenter.X, cy = el.ArcCenter.Y;

            // بناء قطاع حلقي مغلق دقيق (Annular Sector Polyline) ثم بثقه عمودياً بارتفاع الدكت H!
            using (var pl = new DbPolyline(4))
            {
                pl.AddVertexAt(0, new Point2d(cx + rIn * c1, cy + rIn * s1), 0.0, 0.0, 0.0);
                pl.AddVertexAt(1, new Point2d(cx + rOut * c1, cy + rOut * s1), bulge, 0.0, 0.0);
                pl.AddVertexAt(2, new Point2d(cx + rOut * c2, cy + rOut * s2), 0.0, 0.0, 0.0);
                pl.AddVertexAt(3, new Point2d(cx + rIn * c2, cy + rIn * s2), -bulge, 0.0, 0.0);
                pl.Closed = true;
                pl.Elevation = el.StartZBottomMm * sc;

                try
                {
                    using (var curves = new DBObjectCollection())
                    {
                        curves.Add(pl);
                        using (DBObjectCollection regions = DbRegion.CreateFromCurves(curves))
                        {
                            if (regions != null && regions.Count > 0 && regions[0] is DbRegion reg)
                            {
                                var solid = new Solid3d();
                                solid.Extrude(reg, hDrw, 0.0);
                                foreach (DBObject obj in regions) obj.Dispose();
                                return solid;
                            }
                        }
                    }
                }
                catch { }
            }

            // بديل احتياطي آمن: شرائح متصلة على طول القوس
            int slices = Math.Max(8, (int)Math.Ceiling(sweep / (Math.PI / 18.0)));
            double zCtr = (el.StartZBottomMm + el.HeightMm * 0.5) * sc;
            Solid3d combined = null;
            for (int k = 0; k < slices; k++)
            {
                double a1 = el.ArcStartAngle + sweep * k / slices;
                double a2 = el.ArcStartAngle + sweep * (k + 1) / slices;
                Point3d pA = new Point3d(cx + el.ArcRadius * Math.Cos(a1), cy + el.ArcRadius * Math.Sin(a1), zCtr);
                Point3d pB = new Point3d(cx + el.ArcRadius * Math.Cos(a2), cy + el.ArcRadius * Math.Sin(a2), zCtr);
                var seg = MakeAlignedBox(pA, pB, wDrw, hDrw);
                if (combined == null) combined = seg;
                else { try { combined.BooleanOperation(BooleanOperationType.BoolUnite, seg); } catch { seg.Dispose(); } }
            }
            return combined;
        }

        private static List<Solid3d> BuildSmoothCurvedRoundElbowSolids3D(MepBimElementData el, double radDrw, double sc)
        {
            var outList = new List<Solid3d>();
            double sweep = el.ArcEndAngle - el.ArcStartAngle;
            while (sweep <= 0.0) sweep += Math.PI * 2.0;
            if (sweep < 0.02 || sweep > Math.PI * 1.95) return outList;

            int slices = Math.Max(8, (int)Math.Ceiling(sweep / (Math.PI / 24.0)));
            double zStartCtr = (el.StartZBottomMm + el.HeightMm * 0.5) * sc;
            double zEndCtr = (el.EndZBottomMm + el.HeightMm * 0.5) * sc;
            double cx = el.ArcCenter.X, cy = el.ArcCenter.Y;

            Solid3d unified = null;
            for (int k = 0; k < slices; k++)
            {
                double t1 = (double)k / slices;
                double t2 = (double)(k + 1) / slices;
                double a1 = el.ArcStartAngle + sweep * t1;
                double a2 = el.ArcStartAngle + sweep * t2;

                Point3d p1 = new Point3d(cx + el.ArcRadius * Math.Cos(a1), cy + el.ArcRadius * Math.Sin(a1), zStartCtr + (zEndCtr - zStartCtr) * t1);
                Point3d p2 = new Point3d(cx + el.ArcRadius * Math.Cos(a2), cy + el.ArcRadius * Math.Sin(a2), zStartCtr + (zEndCtr - zStartCtr) * t2);

                Solid3d cyl = MakeAlignedCylinder(p1, p2, radDrw, radDrw);
                Solid3d joint = new Solid3d();
                joint.CreateSphere(radDrw);
                joint.TransformBy(Matrix3d.Displacement(p1 - Point3d.Origin));

                if (unified == null)
                {
                    unified = cyl;
                    TryUniteOrAppend(ref unified, joint, outList);
                }
                else
                {
                    TryUniteOrAppend(ref unified, cyl, outList);
                    TryUniteOrAppend(ref unified, joint, outList);
                }

                if (k == slices - 1)
                {
                    Solid3d endSph = new Solid3d();
                    endSph.CreateSphere(radDrw);
                    endSph.TransformBy(Matrix3d.Displacement(p2 - Point3d.Origin));
                    TryUniteOrAppend(ref unified, endSph, outList);
                }
            }

            if (unified != null) outList.Insert(0, unified);
            return outList;
        }

        private static List<Solid3d> BuildDuctReducerSolids3D(MepBimElementData el, double sc)
        {
            var outList = new List<Solid3d>();
            double oldW = el.WidthMm, oldH = el.HeightMm, newW = el.WidthMm, newH = el.HeightMm;

            // فك تشفير أبعاد المسلوب الدقيقة: REDUCER:oldW:oldH:newW:newH:align
            if (!string.IsNullOrEmpty(el.Spec) && el.Spec.StartsWith("REDUCER:"))
            {
                var parts = el.Spec.Split(':');
                if (parts.Length >= 5)
                {
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out oldW);
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out oldH);
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out newW);
                    double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out newH);
                }
            }

            Point3d p1 = new Point3d(el.StartPt.X, el.StartPt.Y, (el.StartZBottomMm + oldH * 0.5) * sc);
            Point3d p2 = new Point3d(el.EndPt.X, el.EndPt.Y, (el.EndZBottomMm + newH * 0.5) * sc);
            if (p1.DistanceTo(p2) < 5.0 * sc) return outList;

            if (el.Shape == "ROUND")
            {
                outList.Add(MakeAlignedCylinder(p1, p2, (oldW * 0.5) * sc, (newW * 0.5) * sc));
                return outList;
            }

            // إذا كان الارتفاع والمنسوب ثابتين -> بثق شبه منحرف دقيق بـ Region.Extrude (مجسم مسلوب واحد 100% مطابق للـ 2D!)
            if (Math.Abs(oldH - newH) < 1.0 && Math.Abs(el.StartZBottomMm - el.EndZBottomMm) < 1.0)
            {
                Vector3d dir2D = new Vector3d(el.EndPt.X - el.StartPt.X, el.EndPt.Y - el.StartPt.Y, 0.0);
                if (dir2D.Length > 2.0 * sc)
                {
                    dir2D = dir2D.GetNormal();
                    Vector3d perp = new Vector3d(-dir2D.Y, dir2D.X, 0.0);
                    double hw1 = (oldW * 0.5) * sc;
                    double hw2 = (newW * 0.5) * sc;
                    Point3d sL = el.StartPt + perp * hw1, sR = el.StartPt - perp * hw1;
                    Point3d eL = el.EndPt + perp * hw2, eR = el.EndPt - perp * hw2;

                    using (var pl = new DbPolyline(4))
                    {
                        pl.AddVertexAt(0, new Point2d(sL.X, sL.Y), 0, 0, 0);
                        pl.AddVertexAt(1, new Point2d(eL.X, eL.Y), 0, 0, 0);
                        pl.AddVertexAt(2, new Point2d(eR.X, eR.Y), 0, 0, 0);
                        pl.AddVertexAt(3, new Point2d(sR.X, sR.Y), 0, 0, 0);
                        pl.Closed = true;
                        pl.Elevation = el.StartZBottomMm * sc;

                        try
                        {
                            using (var curves = new DBObjectCollection())
                            {
                                curves.Add(pl);
                                using (DBObjectCollection regions = DbRegion.CreateFromCurves(curves))
                                {
                                    if (regions != null && regions.Count > 0 && regions[0] is DbRegion reg)
                                    {
                                        var solid = new Solid3d();
                                        solid.Extrude(reg, oldH * sc, 0.0);
                                        foreach (DBObject obj in regions) obj.Dispose();
                                        outList.Add(solid);
                                        return outList;
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            // إذا تغير الارتفاع أيضاً -> دمج 10 شرائح متدرجة بانسيابية في العرض والارتفاع والمنسوب!
            const int Steps = 10;
            Solid3d merged = null;
            for (int k = 0; k < Steps; k++)
            {
                double tA = (double)k / Steps;
                double tB = (double)(k + 1) / Steps;
                double tM = (tA + tB) * 0.5;
                double wM = (oldW + (newW - oldW) * tM) * sc;
                double hM = (oldH + (newH - oldH) * tM) * sc;
                Point3d sA = p1 + (p2 - p1) * tA;
                Point3d sB = p1 + (p2 - p1) * tB;
                var box = MakeAlignedBox(sA, sB, wM, hM);
                if (merged == null) merged = box;
                else TryUniteOrAppend(ref merged, box, outList);
            }
            if (merged != null) outList.Insert(0, merged);
            return outList;
        }

        private static Solid3d BuildPipeReducerSolid3D(MepBimElementData el, double sc)
        {
            double oldOd = el.WidthMm, newOd = el.WidthMm;
            if (!string.IsNullOrEmpty(el.Spec) && el.Spec.StartsWith("REDUCER:"))
            {
                var parts = el.Spec.Split(':');
                if (parts.Length >= 3)
                {
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out oldOd);
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out newOd);
                }
            }
            Point3d p1 = new Point3d(el.StartPt.X, el.StartPt.Y, (el.StartZBottomMm + oldOd * 0.5) * sc);
            Point3d p2 = new Point3d(el.EndPt.X, el.EndPt.Y, (el.EndZBottomMm + newOd * 0.5) * sc);
            if (p1.DistanceTo(p2) < 5.0 * sc) return null;
            return MakeAlignedCylinder(p1, p2, (oldOd * 0.5) * sc, (newOd * 0.5) * sc);
        }

        private static Solid3d MakeAlignedCylinder(Point3d p1, Point3d p2, double rStart, double rEnd)
        {
            Vector3d axis = p2 - p1;
            double len = axis.Length;
            Point3d mid = p1 + axis * 0.5;
            Vector3d uAxis = axis.GetNormal();

            var cyl = new Solid3d();
            cyl.CreateFrustum(len, Math.Max(1e-3, rStart), Math.Max(1e-3, rStart), Math.Max(1e-3, rEnd));

            Vector3d refUp = Math.Abs(uAxis.Z) < 0.92 ? Vector3d.ZAxis : Vector3d.XAxis;
            Vector3d xAx = refUp.CrossProduct(uAxis).GetNormal();
            Vector3d yAx = uAxis.CrossProduct(xAx).GetNormal();
            Matrix3d mat = Matrix3d.AlignCoordinateSystem(
                Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                mid, xAx, yAx, uAxis);
            cyl.TransformBy(mat);
            return cyl;
        }

        private static Solid3d MakeAlignedBox(Point3d p1, Point3d p2, double wDrw, double hDrw)
        {
            Vector3d axis = p2 - p1;
            double len = axis.Length;
            Point3d mid = p1 + axis * 0.5;
            Vector3d uAxis = axis.GetNormal();

            var box = new Solid3d();
            box.CreateBox(Math.Max(1e-3, len), Math.Max(1e-3, wDrw), Math.Max(1e-3, hDrw));

            Vector3d refUp = Math.Abs(uAxis.Z) < 0.92 ? Vector3d.ZAxis : Vector3d.XAxis;
            Vector3d yAx = refUp.CrossProduct(uAxis).GetNormal();
            Vector3d zAx = uAxis.CrossProduct(yAx).GetNormal();
            Matrix3d mat = Matrix3d.AlignCoordinateSystem(
                Point3d.Origin, Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis,
                mid, uAxis, yAx, zAx);
            box.TransformBy(mat);
            return box;
        }

        private static void TryUniteOrAppend(ref Solid3d mainSolid, Solid3d part, List<Solid3d> fallbackList)
        {
            try
            {
                mainSolid.BooleanOperation(BooleanOperationType.BoolUnite, part);
                part.Dispose();
            }
            catch
            {
                fallbackList.Add(part);
            }
        }

        private static string BaseFamily(string kind)
        {
            if (kind.StartsWith("DUCT") || kind == "FLEX") return "DUCT";
            if (kind.StartsWith("PIPE") || kind == "ARMOVER") return "PIPE";
            return kind;
        }

        private static bool TryCompute3DSegmentClash(
            MepBimElementData a, MepBimElementData b, double drawingToMm, double clearanceMm,
            out Point3d hitPt2D, out double hitZMm, out double overlapMm)
        {
            hitPt2D = Point3d.Origin;
            hitZMm = 0.0;
            overlapMm = 0.0;

            double aMinZ = a.MinZMm, aMaxZ = a.MaxZMm;
            double bMinZ = b.MinZMm, bMaxZ = b.MaxZMm;
            if (aMaxZ + clearanceMm < bMinZ || bMaxZ + clearanceMm < aMinZ)
                return false;

            ClosestPointsBetweenSegments2D(a.StartPt, a.EndPt, b.StartPt, b.EndPt, out Point3d cA, out Point3d cB, out double tA, out double tB);
            double distXYMm = cA.DistanceTo(cB) * drawingToMm;
            double halfSumW = (a.WidthMm * 0.5) + (b.WidthMm * 0.5) + clearanceMm;
            if (distXYMm >= halfSumW) return false;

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
            var elements = CollectAllBimElementsWithFittings(db, targetIds);
            double dToM = MepFlowSettings.Current.DrawingToMm / 1000.0;

            var ductGroups = new Dictionary<string, (double AreaM2, double WeightKg, double InsulM2, string Gauge)>();
            var pipeGroups = new Dictionary<string, double>();
            var blockGroups = new Dictionary<string, int>();

            foreach (var el in elements)
            {
                double lenM = el.LengthMm * dToM;
                if (el.Kind == "DUCT" || el.Kind == "DUCT_ELBOW" || el.Kind == "DUCT_REDUCER")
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
                else if (el.Kind == "PIPE" || el.Kind == "PIPE_ELBOW" || el.Kind == "PIPE_REDUCER")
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
            e.Kind.StartsWith("PIPE") || e.Shape == "ROUND" ? $"Ø{e.WidthMm:0}" : $"{e.WidthMm:0}×{e.HeightMm:0}";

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
