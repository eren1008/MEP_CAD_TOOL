using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public class MepFlowDuctPipeCommands
    {
        internal class PrevDuctSegRef
        {
            public Point3d StartPt;
            public Point3d EndPt;
            public Vector3d Dir;
            public double WidthDrw;
            public ObjectId LeftLineId;
            public ObjectId RightLineId;
            public ObjectId CenterLineId;
            public ObjectId EndJointId;
            public ObjectId InsulLeftId;
            public ObjectId InsulRightId;
            public double InsulOffsetDrw;
        }

        private class PrevPipeSegRef
        {
            public Point3d StartPt;
            public Point3d EndPt;
            public Vector3d Dir;
            public double OdDrw;
            public ObjectId CenterLineId;
            public ObjectId LeftLineId;
            public ObjectId RightLineId;
            public bool IsDoubleLine;
        }

        // =====================================================================
        // 1. رسم الصاج التفاعلي (MEPFLOW_DRAW_DUCT) بكيعان مقوسة حقيقية وقص دقيق للقطعة السابقة
        //    [Size (Visual Reducer) / Takeoff / GoUp / GoDown / EndCap / Insulation / Undo]
        // =====================================================================
        [CommandMethod("MEPFLOW_DRAW_DUCT")]
        public void DrawMepFlowDuct()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctRoutingCommand.EnsureDuctLayersExist(db);
            DuctExtraXDataHelper.EnsureInsulationLayer(db);

            var cfg = MepFlowSettings.Current;
            var sys = cfg.GetActiveDuctSystem();
            double sc = cfg.MmToDrawing;

            double curW = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctWidthMm;
            double curH = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctHeightMm;
            double curBottomZ = cfg.ComputeDuctBottomZMm();
            bool insulOn = cfg.DuctInsulEnabled;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, sys.LayerName, sys.ColorIndex);
                MepFlowXDataHelper.EnsureLayer(tr, db, DuctGeometryBuilder.TagLayer, 7);
                tr.Commit();
            }

            Point3d startPt;
            var p0Opts = new PromptPointOptions($"\n[MEP FLOW Duct: {sys.Name} {curW:0}×{curH:0} {cfg.DuctElevRef} +{cfg.DuctElevationMm:0}] Pick start point (or click existing duct) [Takeoff]: ");
            p0Opts.Keywords.Add("Takeoff");
            PromptPointResult p0Res = ed.GetPoint(p0Opts);

            if (p0Res.Status == PromptStatus.Keyword && p0Res.StringResult == "Takeoff")
            {
                if (!TryPickMainDuctTakeoffPoint(db, ed, out startPt, out double mainBop))
                    return;
                curBottomZ = mainBop;
            }
            else if (p0Res.Status == PromptStatus.OK)
            {
                startPt = new Point3d(p0Res.Value.X, p0Res.Value.Y, 0.0);

                // اكتشاف تلقائي: إذا نقر المهندس على صاج قائم -> فتح خيارات (إكمال نفس المقاس / سلب / صاج تاني)!
                if (MepFlowDuctContinueCommands.TryFindDuctNearPoint(db, startPt, out ObjectId hitDuctId))
                {
                    if (MepFlowDuctContinueCommands.HandleClickedDuctInteractive(
                        doc, db, ed, hitDuctId, startPt, allowFreeDrawChoice: true, forcedMode: null, out bool userChoseFreeDraw))
                    {
                        return;
                    }
                    if (!userChoseFreeDraw) return;
                }
            }
            else
            {
                return;
            }

            RunMepFlowDuctRoutingLoop(
                doc, db, ed,
                startPt, Vector3d.XAxis, hasInitialPrev: false, initialPrevRef: null,
                curW, curH, curBottomZ, insulOn, sys, cfg.DuctShape);
        }

        internal static void RunMepFlowDuctRoutingLoop(
            Document doc,
            Database db,
            Editor ed,
            Point3d startPt,
            Vector3d initialDir,
            bool hasInitialPrev,
            PrevDuctSegRef initialPrevRef,
            double curW,
            double curH,
            double curBottomZ,
            bool insulOn,
            MepSystemDef sys,
            MepDuctShape activeShape)
        {
            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, sys.LayerName, sys.ColorIndex);
                MepFlowXDataHelper.EnsureLayer(tr, db, DuctGeometryBuilder.TagLayer, 7);
                tr.Commit();
            }

            Point3d curPt = startPt;
            Vector3d prevDir = initialDir.Length > 1e-4 ? initialDir.GetNormal() : Vector3d.XAxis;
            bool hasPrev = hasInitialPrev;
            PrevDuctSegRef prevRef = initialPrevRef;
            var undoStack = new Stack<(List<ObjectId> Ids, Point3d PrevPt, double PrevW, double PrevH, double PrevZ, Vector3d PrevDir, bool HadPrev, PrevDuctSegRef PrevRef, Point3d? RestoredEndPt)>();

            while (true)
            {
                string insTxt = insulOn ? $"INSUL:{cfg.DuctInsulThickMm:0}mm" : "INSUL:OFF";
                var ppo = new PromptPointOptions(
                    $"\nNext duct point [{sys.Prefix} {curW:0}×{curH:0} | BOD +{curBottomZ:0} | {insTxt}] or ")
                {
                    BasePoint = curPt,
                    UseBasePoint = true,
                    AllowNone = true
                };
                ppo.Keywords.Add("Size");
                ppo.Keywords.Add("GoUp");
                ppo.Keywords.Add("GoDown");
                ppo.Keywords.Add("EndCap");
                ppo.Keywords.Add("Insulation");
                ppo.Keywords.Add("Undo");

                PromptPointResult ppr = ed.GetPoint(ppo);

                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = ppr.StringResult;
                    if (kw == "Size")
                    {
                        var rdlg = new VisualDuctReducerDialog(curW, curH, activeShape);
                        if (AcadApp.ShowModalWindow(rdlg) == true)
                        {
                            double oldW = curW, oldH = curH, oldZ = curBottomZ;
                            curW = rdlg.NewWidthMm;
                            curH = rdlg.NewHeightMm;

                            if (rdlg.SectionAlign == ReducerSectionAlign.StraightTop)
                                curBottomZ = oldZ + (oldH - curH);
                            else if (rdlg.SectionAlign == ReducerSectionAlign.Concentric)
                                curBottomZ = oldZ + (oldH - curH) * 0.5;

                            if (hasPrev)
                            {
                                var redIds = DrawVisualReducerFitting(
                                    db, curPt, prevDir, oldW, oldH, curW, curH, oldZ, curBottomZ,
                                    rdlg.PlanAlign, sys, sc, out Point3d newEndPt);
                                undoStack.Push((redIds, curPt, oldW, oldH, oldZ, prevDir, true, prevRef, null));
                                curPt = newEndPt;
                                prevRef = null;
                            }

                            cfg.DuctWidthMm = curW;
                            cfg.DuctHeightMm = curH;
                            if (activeShape == MepDuctShape.Round) cfg.DuctDiaMm = curW;
                        }
                        continue;
                    }
                    if (kw == "GoUp" || kw == "GoDown")
                    {
                        bool up = kw == "GoUp";
                        double deltaMm = DuctRoutingCommand.PromptDoubleValue(
                            ed, up ? "\nRise height ΔZ (mm)" : "\nDrop height ΔZ (mm)", 500.0, true);
                        double oldZ = curBottomZ;
                        curBottomZ = up ? (curBottomZ + deltaMm) : (curBottomZ - deltaMm);
                        var riseIds = DrawDuctRiserSymbol(db, curPt, hasPrev ? prevDir : Vector3d.XAxis, curW, curH, oldZ, curBottomZ, up, sys, sc);
                        undoStack.Push((riseIds, curPt, curW, curH, oldZ, prevDir, hasPrev, prevRef, null));
                        prevRef = null;
                        ed.WriteMessage($"\n  -> Duct {(up ? "Rose UP" : "Dropped DOWN")} to BOD {(curBottomZ >= 0 ? "+" : "")}{curBottomZ:0} mm.");
                        continue;
                    }
                    if (kw == "EndCap")
                    {
                        if (hasPrev)
                            DrawDuctEndCap(db, curPt, prevDir, curW, sys, sc);
                        break;
                    }
                    if (kw == "Insulation")
                    {
                        insulOn = !insulOn;
                        cfg.DuctInsulEnabled = insulOn;
                        ed.WriteMessage($"\n  -> Duct Insulation: {(insulOn ? $"ON ({cfg.DuctInsulThickMm:0}mm {cfg.DuctInsulPosition})" : "OFF")}");
                        continue;
                    }
                    if (kw == "Undo")
                    {
                        if (undoStack.Count > 0)
                        {
                            var last = undoStack.Pop();
                            EraseIds(db, last.Ids);
                            if (last.RestoredEndPt.HasValue && last.PrevRef != null)
                                RestoreTrimmedDuctSegment(db, last.PrevRef, last.RestoredEndPt.Value);
                            curPt = last.PrevPt;
                            curW = last.PrevW;
                            curH = last.PrevH;
                            curBottomZ = last.PrevZ;
                            prevDir = last.PrevDir;
                            hasPrev = last.HadPrev;
                            prevRef = last.PrevRef;
                        }
                        continue;
                    }
                }

                if (ppr.Status != PromptStatus.OK) break;
                Point3d nextPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
                double segLenDrw = curPt.DistanceTo(nextPt);
                if (segLenDrw < 30.0 * sc) continue;

                Vector3d dir = (nextPt - curPt).GetNormal();
                var created = new List<ObjectId>();
                Point3d? restoredEndForUndo = null;
                PrevDuctSegRef nextPrevRef = null;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    double wDrw = curW * sc;
                    double halfW = wDrw * 0.5;
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

                    // 1. رسم كوع دائري حقيقي (True Curved Radius Elbow) + قص دقيق للقطعة السابقة عند t1
                    Point3d segStart = curPt;
                    bool builtElbow = false;

                    if (hasPrev && prevRef != null && Math.Abs(prevRef.WidthDrw - wDrw) < 2.0 * sc)
                    {
                        double dot = Math.Max(-1.0, Math.Min(1.0, prevDir.DotProduct(dir)));
                        double turnAngle = Math.Acos(dot);
                        if (turnAngle > (2.0 * Math.PI / 180.0) && turnAngle < (165.0 * Math.PI / 180.0))
                        {
                            double halfTan = Math.Tan(turnAngle * 0.5);
                            double prevAvail = prevRef.StartPt.DistanceTo(curPt);
                            double maxTan = Math.Min(prevAvail, segLenDrw) - (10.0 * sc);

                            double rc = Math.Max(wDrw * 1.0, 120.0 * sc);
                            if (halfTan > 1e-5 && rc * halfTan > maxTan)
                                rc = maxTan / halfTan;

                            double minRc = wDrw * 0.60;
                            if (rc >= minRc && maxTan > 10.0 * sc)
                            {
                                double tanDist = rc * halfTan;
                                Point3d t1 = curPt - prevDir * tanDist;
                                Point3d t2 = curPt + dir * tanDist;

                                restoredEndForUndo = prevRef.EndPt;
                                TrimPreviousDuctSegment(tr, prevRef, t1);

                                var elbEnts = new List<Entity>();
                                BuildCurvedDuctElbow(
                                    elbEnts, prevDir, dir, t1, t2, wDrw, rc, sys.LayerName, sys.ColorIndex,
                                    insulOn ? cfg.DuctInsulThickMm * sc : 0.0, cfg.DuctInsulPosition, out Arc elbowCenterArc);

                                foreach (var e in elbEnts)
                                {
                                    space.AppendEntity(e);
                                    tr.AddNewlyCreatedDBObject(e, true);
                                    created.Add(e.ObjectId);
                                }
                                if (elbowCenterArc != null)
                                {
                                    var smE = SmacnaGaugeCalculator.Calculate(curW, curH, activeShape, cfg.DuctPressureClass, cfg.DuctMaterial);
                                    string scode = activeShape == MepDuctShape.Round ? "ROUND" : (activeShape == MepDuctShape.Oval ? "OVAL" : "RECT");
                                    MepFlowXDataHelper.AttachBimData(
                                        tr, db, elbowCenterArc, "DUCT_ELBOW", sys.Name, scode, cfg.DuctMaterial, $"GA{smE.GaugeNumber}",
                                        curW, curH, curBottomZ, curBottomZ,
                                        insulOn ? cfg.DuctInsulThickMm : 0.0, insulOn ? (cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE") : "NONE",
                                        0.0, sys.ColorIndex);
                                }

                                segStart = t2;
                                builtElbow = true;
                            }
                        }
                    }

                    // 2. رسم القطعة المستقيمة الجديدة من segStart إلى nextPt
                    var lLine = new AcadLine(segStart + perp * halfW, nextPt + perp * halfW) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                    var rLine = new AcadLine(segStart - perp * halfW, nextPt - perp * halfW) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                    var cLine = new AcadLine(segStart, nextPt) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 };
                    var j2 = new AcadLine(nextPt + perp * halfW, nextPt - perp * halfW) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };

                    var segEnts = new List<Entity> { lLine, rLine, cLine, j2 };
                    if (!builtElbow)
                    {
                        var j1 = new AcadLine(segStart + perp * halfW, segStart - perp * halfW) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                        segEnts.Add(j1);
                    }

                    foreach (Entity e in segEnts)
                    {
                        space.AppendEntity(e);
                        tr.AddNewlyCreatedDBObject(e, true);
                        created.Add(e.ObjectId);
                    }

                    DuctXDataHelper.AttachDuctData(tr, db, cLine, lLine, rLine, curW, curH, curBottomZ, dir);
                    var sm = SmacnaGaugeCalculator.Calculate(curW, curH, activeShape, cfg.DuctPressureClass, cfg.DuctMaterial);
                    string shapeCode = activeShape == MepDuctShape.Round ? "ROUND" : (activeShape == MepDuctShape.Oval ? "OVAL" : "RECT");
                    string insPosCode = insulOn ? (cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE") : "NONE";

                    MepFlowXDataHelper.AttachBimData(
                        tr, db, cLine, "DUCT", sys.Name, shapeCode, cfg.DuctMaterial, $"GA{sm.GaugeNumber}",
                        curW, curH, curBottomZ, curBottomZ,
                        insulOn ? cfg.DuctInsulThickMm : 0.0, insPosCode, 0.0, sys.ColorIndex);

                    ObjectId insLId = ObjectId.Null, insRId = ObjectId.Null;
                    double insOffDrw = 0.0;
                    if (insulOn && cfg.DuctInsulThickMm > 1.0)
                    {
                        var insIds = DrawDuctInsulationOverlay(
                            tr, space, segStart, nextPt, dir, wDrw, cfg.DuctInsulThickMm * sc, cfg.DuctInsulPosition,
                            out insLId, out insRId, out insOffDrw);
                        created.AddRange(insIds);
                    }

                    if (cfg.ShowDuctTag && segStart.DistanceTo(nextPt) >= 400.0 * sc)
                    {
                        cfg.DuctElevationMm = curBottomZ + (cfg.DuctElevRef == DuctElevRef.COD ? curH * 0.5 : (cfg.DuctElevRef == DuctElevRef.TOD ? curH : 0.0));
                        string tagStr = cfg.FormatDuctTag(curW, curH, activeShape);
                        var mt = CreateAlignedTag(segStart, nextPt, halfW + 130.0 * sc, 95.0 * sc, tagStr, DuctGeometryBuilder.TagLayer, sys.ColorIndex);
                        space.AppendEntity(mt);
                        tr.AddNewlyCreatedDBObject(mt, true);
                        created.Add(mt.ObjectId);
                    }

                    nextPrevRef = new PrevDuctSegRef
                    {
                        StartPt = segStart,
                        EndPt = nextPt,
                        Dir = dir,
                        WidthDrw = wDrw,
                        LeftLineId = lLine.ObjectId,
                        RightLineId = rLine.ObjectId,
                        CenterLineId = cLine.ObjectId,
                        EndJointId = j2.ObjectId,
                        InsulLeftId = insLId,
                        InsulRightId = insRId,
                        InsulOffsetDrw = insOffDrw
                    };

                    tr.Commit();
                }

                undoStack.Push((created, curPt, curW, curH, curBottomZ, prevDir, hasPrev, prevRef, restoredEndForUndo));
                curPt = nextPt;
                prevDir = dir;
                hasPrev = true;
                prevRef = nextPrevRef;
            }
        }

        // =====================================================================
        // 2. رسم الوصلة المرنة (MEPFLOW_DRAW_FLEX — Flexible Duct Connection)
        // =====================================================================
        [CommandMethod("MEPFLOW_DRAW_FLEX")]
        public void DrawFlexibleDuctConnection()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;
            double diaMm = cfg.FlexDiaMm;

            PromptPointResult p1 = ed.GetPoint($"\n[Flexible Duct Ø{diaMm:0}] Pick branch / collar start point: ");
            if (p1.Status != PromptStatus.OK) return;
            var p2Opts = new PromptPointOptions("\nPick diffuser / end connection point: ")
            {
                BasePoint = p1.Value,
                UseBasePoint = true
            };
            PromptPointResult p2 = ed.GetPoint(p2Opts);
            if (p2.Status != PromptStatus.OK) return;

            Point3d a = new Point3d(p1.Value.X, p1.Value.Y, 0.0);
            Point3d b = new Point3d(p2.Value.X, p2.Value.Y, 0.0);
            double len = a.DistanceTo(b);
            if (len < 100.0 * sc) return;

            Vector3d dir = (b - a).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double r = (diaMm * 0.5) * sc;
            double pitch = Math.Max(45.0 * sc, r * 0.55);
            int rings = Math.Max(4, (int)Math.Round(len / pitch));

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.LayerFlexDuct, 4);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                var cl = new AcadLine(a, b) { Layer = MepFlowXDataHelper.LayerFlexDuct, ColorIndex = 8 };
                space.AppendEntity(cl); tr.AddNewlyCreatedDBObject(cl, true);

                var plTop = new DbPolyline(rings + 1);
                var plBot = new DbPolyline(rings + 1);
                for (int i = 0; i <= rings; i++)
                {
                    double t = (double)i / rings;
                    Point3d baseP = a + dir * (len * t);
                    double wave = (i % 2 == 0) ? r * 1.08 : r * 0.86;
                    Point3d ptTop = baseP + perp * wave;
                    Point3d ptBot = baseP - perp * wave;
                    plTop.AddVertexAt(i, new Point2d(ptTop.X, ptTop.Y), 0, 0, 0);
                    plBot.AddVertexAt(i, new Point2d(ptBot.X, ptBot.Y), 0, 0, 0);

                    if (i > 0 && i < rings)
                    {
                        var rib = new AcadLine(ptTop, ptBot) { Layer = MepFlowXDataHelper.LayerFlexDuct, ColorIndex = 4 };
                        space.AppendEntity(rib); tr.AddNewlyCreatedDBObject(rib, true);
                    }
                }
                plTop.Layer = MepFlowXDataHelper.LayerFlexDuct; plTop.ColorIndex = 4;
                plBot.Layer = MepFlowXDataHelper.LayerFlexDuct; plBot.ColorIndex = 4;
                space.AppendEntity(plTop); tr.AddNewlyCreatedDBObject(plTop, true);
                space.AppendEntity(plBot); tr.AddNewlyCreatedDBObject(plBot, true);

                double botZ = cfg.ComputeDuctBottomZMm();
                MepFlowXDataHelper.AttachBimData(
                    tr, db, cl, "FLEX", cfg.GetActiveDuctSystem().Name, "ROUND", "Insulated Flex", $"Ø{diaMm:0}",
                    diaMm, diaMm, botZ, botZ, 25.0, "OUTSIDE", 0.0, 4);

                tr.Commit();
            }
            ed.WriteMessage($"\n[Flexible Duct] Drawn Ø{diaMm:0} mm flex connection ({len * cfg.DrawingToMm / 1000.0:0.00} m).");
        }

        // =====================================================================
        // 3. إضافة العزل للصاج المرسوم مسبقاً (MEPFLOW_ADD_DUCT_INSUL)
        // =====================================================================
        [CommandMethod("MEPFLOW_ADD_DUCT_INSUL")]
        public void AddInsulationToSelectedDucts()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;
            PromptSelectionResult psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect duct(s) to apply insulation: " });
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

            DuctExtraXDataHelper.EnsureInsulationLayer(db);
            int count = 0;
            var processedCenters = new HashSet<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (ObjectId oid in psr.Value.GetObjectIds())
                {
                    if (!MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData d) || d.Kind != "DUCT")
                        continue;
                    if (!processedCenters.Add(d.EntityId)) continue;
                    if (d.LengthMm < 20.0 * sc) continue;

                    Vector3d dir = (d.EndPt - d.StartPt).GetNormal();
                    DrawDuctInsulationOverlay(tr, space, d.StartPt, d.EndPt, dir, d.WidthMm * sc, cfg.DuctInsulThickMm * sc, cfg.DuctInsulPosition, out _, out _, out _);

                    Entity ent = tr.GetObject(d.EntityId, OpenMode.ForWrite) as Entity;
                    if (ent != null)
                    {
                        MepFlowXDataHelper.AttachBimData(
                            tr, db, ent, d.Kind, d.SystemName, d.Shape, d.Material, d.Spec,
                            d.WidthMm, d.HeightMm, d.StartZBottomMm, d.EndZBottomMm,
                            cfg.DuctInsulThickMm, cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE",
                            d.SlopePct, d.ColorIndex);
                    }
                    count++;
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n[MEP FLOW Insulation] Applied {cfg.DuctInsulThickMm:0}mm ({cfg.DuctInsulPosition}) insulation to {count} duct segment(s).");
        }

        // =====================================================================
        // 4. رسم المواسير والسباكة بكيعان مقوسة حقيقية ومسالبي أقطار ومحرك الميول الحي (MEPFLOW_DRAW_PIPE)
        // =====================================================================
        [CommandMethod("MEPFLOW_DRAW_PIPE")]
        public void DrawMepFlowPipe()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeCatalog.EnsurePipeLayersExist(db);
            var cfg = MepFlowSettings.Current;
            var sys = cfg.GetActivePipeSystem();
            double sc = cfg.MmToDrawing;

            double curDn = cfg.PipeNominalMm;
            double curOd = cfg.GetActivePipeOuterDiaMm();
            bool isSloped = cfg.SlopeWhileDrawing;
            double curElevMm = isSloped ? cfg.StartInvertLevelMm : cfg.PipeElevationMm;
            PipeElevRef activeRef = isSloped ? PipeElevRef.IL : cfg.PipeElevRef;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, sys.LayerName, sys.ColorIndex);
                MepFlowXDataHelper.EnsureLayer(tr, db, PipeCatalog.PipeTagLayer, 7);
                tr.Commit();
            }

            string slopeInfo = isSloped ? $"SLOPE {cfg.DrainageSlopePct:0.##}% | Start IL={curElevMm / 1000.0:0.00}m" : $"{activeRef} {(curElevMm >= 0 ? "+" : "")}{curElevMm:0}";
            var p0Opts = new PromptPointOptions($"\n[MEP FLOW Pipe: {sys.Name} Ø{curDn:0} | {slopeInfo}] Pick start point or [Takeoff]: ");
            p0Opts.Keywords.Add("Takeoff");
            PromptPointResult p0 = ed.GetPoint(p0Opts);

            Point3d curPt;
            if (p0.Status == PromptStatus.Keyword && p0.StringResult == "Takeoff")
            {
                if (!TryPickMainPipeTakeoffPoint(db, ed, out curPt, out double mainElevMm))
                    return;
                if (!isSloped) curElevMm = mainElevMm;
            }
            else if (p0.Status == PromptStatus.OK)
            {
                curPt = new Point3d(p0.Value.X, p0.Value.Y, 0.0);
            }
            else
            {
                return;
            }

            Vector3d prevDir = Vector3d.XAxis;
            bool hasPrev = false;
            PrevPipeSegRef prevPipe = null;
            var undoStack = new Stack<(List<ObjectId> Ids, Point3d PrevPt, double PrevDn, double PrevElev, Vector3d PrevDir, bool HadPrev, PrevPipeSegRef PrevPipe, Point3d? RestoredEndPt)>();

            while (true)
            {
                string elTxt = isSloped ? $"IL {curElevMm / 1000.0:0.00}m ({cfg.DrainageSlopePct:0.##}%)" : $"{activeRef} {(curElevMm >= 0 ? "+" : "")}{curElevMm:0}";
                var ppo = new PromptPointOptions($"\nNext pipe point [{sys.Prefix} Ø{curDn:0} | {elTxt}] or ")
                {
                    BasePoint = curPt,
                    UseBasePoint = true,
                    AllowNone = true
                };
                ppo.Keywords.Add("Size");
                ppo.Keywords.Add("GoUp");
                ppo.Keywords.Add("GoDown");
                ppo.Keywords.Add("EndCap");
                ppo.Keywords.Add("Undo");

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = ppr.StringResult;
                    if (kw == "Size")
                    {
                        double oldDn = curDn;
                        double oldOd = curOd;
                        curDn = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter new pipe nominal diameter DN (mm)", curDn, true);
                        cfg.PipeNominalMm = curDn;
                        curOd = cfg.GetActivePipeOuterDiaMm();

                        if (hasPrev && Math.Abs(oldOd - curOd) > 1.0)
                        {
                            var redIds = DrawScaledPipeReducer(
                                db, curPt, prevDir, oldOd, curOd, ToPipeBottomZ(curElevMm, activeRef, curOd),
                                sys, cfg.PipeDoubleLine, sc, out Point3d redEndPt);
                            undoStack.Push((redIds, curPt, oldDn, curElevMm, prevDir, true, prevPipe, null));
                            curPt = redEndPt;
                            prevPipe = null;
                        }
                        continue;
                    }
                    if (kw == "GoUp" || kw == "GoDown")
                    {
                        bool up = kw == "GoUp";
                        double dz = DuctRoutingCommand.PromptDoubleValue(ed, up ? "\nRise height ΔZ (mm)" : "\nDrop height ΔZ (mm)", 600.0, true);
                        double oldEl = curElevMm;
                        curElevMm = up ? (curElevMm + dz) : (curElevMm - dz);
                        var rIds = DrawPipeRiserNode(db, curPt, curOd, oldEl, curElevMm, up, sys, sc);
                        undoStack.Push((rIds, curPt, curDn, oldEl, prevDir, hasPrev, prevPipe, null));
                        prevPipe = null;
                        continue;
                    }
                    if (kw == "EndCap")
                    {
                        if (hasPrev)
                            DrawPipeEndCap(db, curPt, prevDir, curOd * sc, sys, cfg.PipeDoubleLine, sc);
                        break;
                    }
                    if (kw == "Undo")
                    {
                        if (undoStack.Count > 0)
                        {
                            var last = undoStack.Pop();
                            EraseIds(db, last.Ids);
                            if (last.RestoredEndPt.HasValue && last.PrevPipe != null)
                                RestoreTrimmedPipeSegment(db, last.PrevPipe, last.RestoredEndPt.Value);
                            curPt = last.PrevPt;
                            curDn = last.PrevDn;
                            curOd = PipeCatalog.GetOuterDiameter(cfg.ResolvePipeMaterialEnum(), curDn);
                            curElevMm = last.PrevElev;
                            prevDir = last.PrevDir;
                            hasPrev = last.HadPrev;
                            prevPipe = last.PrevPipe;
                        }
                        continue;
                    }
                }

                if (ppr.Status != PromptStatus.OK) break;
                Point3d nextPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
                double lenDrw = curPt.DistanceTo(nextPt);
                if (lenDrw < 20.0 * sc) continue;

                Vector3d dir = (nextPt - curPt).GetNormal();
                double lenM = (lenDrw * cfg.DrawingToMm) / 1000.0;
                double deltaZMm = isSloped ? (lenM * cfg.DrainageSlopePct * 10.0) * (cfg.StartAtHighEnd ? -1.0 : 1.0) : 0.0;
                double endElevMm = curElevMm + deltaZMm;

                double startBottomZ = ToPipeBottomZ(curElevMm, activeRef, curOd);
                double endBottomZ = ToPipeBottomZ(endElevMm, activeRef, curOd);

                var segIds = DrawMepFlowPipeStepWithElbow(
                    db, curPt, nextPt, prevDir, hasPrev, prevPipe,
                    curDn, curOd, startBottomZ, endBottomZ,
                    curElevMm, endElevMm, activeRef, isSloped, sys, cfg, sc,
                    out PrevPipeSegRef newPrevPipe, out Point3d? restoredPipeEnd);

                undoStack.Push((segIds, curPt, curDn, curElevMm, prevDir, hasPrev, prevPipe, restoredPipeEnd));
                curPt = nextPt;
                curElevMm = endElevMm;
                prevDir = dir;
                hasPrev = true;
                prevPipe = newPrevPipe;
            }
        }

        // =====================================================================
        // 5. تطبيق الميول على مواسير صرف مرسومة مسبقاً (MEPFLOW_APPLY_SLOPE)
        // =====================================================================
        [CommandMethod("MEPFLOW_APPLY_SLOPE")]
        public void ApplySlopeToDrawnPipes()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            PromptSelectionResult psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect drawn pipe(s) to apply drainage slope & invert levels: " });
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

            PromptPointResult pStart = ed.GetPoint($"\nPick reference start point ({(cfg.StartAtHighEnd ? "HIGH END" : "LOW END")}, Start IL = {cfg.StartInvertLevelMm / 1000.0:0.00} m): ");
            if (pStart.Status != PromptStatus.OK) return;
            Point3d refPt = new Point3d(pStart.Value.X, pStart.Value.Y, 0.0);

            int updated = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pipes = new List<MepBimElementData>();
                var seen = new HashSet<ObjectId>();

                foreach (ObjectId oid in psr.Value.GetObjectIds())
                {
                    if (MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData pd) && pd.Kind == "PIPE" && seen.Add(pd.EntityId))
                        pipes.Add(pd);
                }

                pipes = pipes.OrderBy(p => Math.Min(p.StartPt.DistanceTo(refPt), p.EndPt.DistanceTo(refPt))).ToList();
                double curIlMm = cfg.StartInvertLevelMm;
                double dirSign = cfg.StartAtHighEnd ? -1.0 : 1.0;

                foreach (var p in pipes)
                {
                    Point3d a = p.StartPt.DistanceTo(refPt) <= p.EndPt.DistanceTo(refPt) ? p.StartPt : p.EndPt;
                    Point3d b = a == p.StartPt ? p.EndPt : p.StartPt;
                    double lenM = (a.DistanceTo(b) * cfg.DrawingToMm) / 1000.0;
                    double endIlMm = curIlMm + dirSign * (lenM * cfg.DrainageSlopePct * 10.0);

                    Entity ent = tr.GetObject(p.EntityId, OpenMode.ForWrite) as Entity;
                    if (ent != null)
                    {
                        MepFlowXDataHelper.AttachBimData(
                            tr, db, ent, "PIPE", p.SystemName, "PIPE", p.Material, p.Spec,
                            p.WidthMm, p.WidthMm, curIlMm, endIlMm,
                            p.InsulThickMm, p.InsulPos, cfg.DrainageSlopePct, p.ColorIndex);
                    }

                    StampInvertLevelLabels(tr, space, a, b, curIlMm, endIlMm, cfg.DrainageSlopePct, cfg.InvertLabelStepM, p.WidthMm * sc, sc, p.ColorIndex);
                    curIlMm = endIlMm;
                    updated++;
                }
                tr.Commit();
            }

            ed.WriteMessage($"\n[Drainage Slope] Applied {cfg.DrainageSlopePct:0.##}% slope & Invert Level labels to {updated} pipe(s).");
        }

        // =====================================================================
        // 6. مسح كتابات مناسيب الصرف (MEPFLOW_REMOVE_IL)
        // =====================================================================
        [CommandMethod("MEPFLOW_REMOVE_IL")]
        public void RemoveInvertLevelLabels()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            int removed = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent is MText mt && (mt.Contents ?? "").Contains("IL="))
                    {
                        mt.UpgradeOpen();
                        mt.Erase();
                        removed++;
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n[Drainage Slope] Removed {removed} Invert Level (IL) label(s).");
        }

        // =====================================================================
        // 7. وضع رشاش متصل بالماسورة بـ Drop Tee / Armover (MEPFLOW_PLACE_SPK_ARMOVER)
        // =====================================================================
        [CommandMethod("MEPFLOW_PLACE_SPK_ARMOVER")]
        public void PlaceSprinklerConnectedToPipe()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);
            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            var peo = new PromptEntityOptions("\nSelect Fire Pipe to connect Sprinkler (Drop Tee / Armover / On Pipe): ");
            peo.AddAllowedClass(typeof(AcadLine), true);
            peo.AddAllowedClass(typeof(DbPolyline), true);
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            double pipeCopMm = cfg.PipeElevationMm;
            Point3d pipePt = per.PickedPoint;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData pm))
                {
                    pipeCopMm = pm.StartZBottomMm + pm.HeightMm * 0.5;
                    pipePt = ProjectPointOnSeg(per.PickedPoint, pm.StartPt, pm.EndPt);
                }
                tr.Commit();
            }

            var dlg = new SprinklerArmoverDialog(pipeCopMm);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            Point3d spkPt = pipePt;
            if (dlg.ConnType == SpkConnType.Armover)
            {
                var ppo = new PromptPointOptions("\nPick Sprinkler head location (Armover end point): ")
                {
                    BasePoint = pipePt,
                    UseBasePoint = true
                };
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status != PromptStatus.OK) return;
                spkPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                ObjectId spkBlk = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_SPK_PEND_0",
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(SprinklerType.PEND, 0.0, isPreview: false));

                var spRef = new BlockReference(spkPt, spkBlk)
                {
                    Layer = PipeAccessoriesBuilder.SprinklerLayer,
                    ScaleFactors = new Scale3d(sc, sc, sc)
                };
                space.AppendEntity(spRef); tr.AddNewlyCreatedDBObject(spRef, true);
                PipeAccessoryXDataHelper.Attach(tr, db, spRef, "SPRINKLER", "PEND", $"SPK-{dlg.ConnType}", 15.0, 0.0);

                double dropOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dlg.DropDnMm);
                if (dlg.ConnType == SpkConnType.Armover && pipePt.DistanceTo(spkPt) > 25.0 * sc)
                {
                    var armLn = new AcadLine(pipePt, spkPt) { Layer = PipeCatalog.SteelFireLayer, ColorIndex = 1 };
                    space.AppendEntity(armLn); tr.AddNewlyCreatedDBObject(armLn, true);
                    double armZ = pipeCopMm + dlg.RiserNippleMm;
                    MepFlowXDataHelper.AttachBimData(
                        tr, db, armLn, "PIPE", "Fire Fighting (Armover)", "PIPE", "Black Steel", $"DN{dlg.DropDnMm:0}",
                        dropOd, dropOd, armZ - dropOd * 0.5, armZ - dropOd * 0.5, 0.0, "NONE", 0.0, 1);

                    MepFlowXDataHelper.AttachBimData(
                        tr, db, spRef, "ARMOVER", "Fire Fighting (Drop)", "PIPE", "Black Steel", $"DN{dlg.DropDnMm:0}",
                        dropOd, Math.Max(100.0, armZ - dlg.CeilingElevMm), dlg.CeilingElevMm, armZ, 0.0, "NONE", 0.0, 1);
                }
                else
                {
                    MepFlowXDataHelper.AttachBimData(
                        tr, db, spRef, "ARMOVER", "Fire Fighting (Drop)", "PIPE", "Black Steel", $"DN{dlg.DropDnMm:0}",
                        dropOd, Math.Max(80.0, Math.Abs(pipeCopMm - dlg.CeilingElevMm)),
                        Math.Min(pipeCopMm, dlg.CeilingElevMm), Math.Max(pipeCopMm, dlg.CeilingElevMm), 0.0, "NONE", 0.0, 1);
                }
                tr.Commit();
            }

            ed.WriteMessage($"\n[Sprinkler Connection] Placed {dlg.ConnType} (DN{dlg.DropDnMm:0}, Pipe COP={pipeCopMm:0} -> Ceiling={dlg.CeilingElevMm:0} mm).");
        }

        // =====================================================================
        // 8. التحديد الذكي: Select Similar & Select Network
        // =====================================================================
        [CommandMethod("MEPFLOW_SELECT_SIMILAR")]
        public void SelectSimilarMepEntities()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PromptEntityResult per = ed.GetEntity("\nPick any Duct or Pipe to select all similar items on same system: ");
            if (per.Status != PromptStatus.OK) return;

            var matched = new List<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Entity seed = tr.GetObject(per.ObjectId, OpenMode.ForRead) as Entity;
                if (seed == null) return;
                string targetLayer = seed.Layer ?? "";
                bool hasBim = MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData seedBim);

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity e = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    if (hasBim && MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData eb))
                    {
                        if (eb.Kind == seedBim.Kind && string.Equals(eb.SystemName, seedBim.SystemName, StringComparison.OrdinalIgnoreCase))
                            matched.Add(oid);
                    }
                    else if (string.Equals(e.Layer, targetLayer, StringComparison.OrdinalIgnoreCase))
                    {
                        matched.Add(oid);
                    }
                }
                tr.Commit();
            }

            if (matched.Count > 0)
                ed.SetImpliedSelection(matched.ToArray());
            ed.WriteMessage($"\n[Select Similar] Selected {matched.Count} entity(ies).");
        }

        [CommandMethod("MEPFLOW_SELECT_NETWORK")]
        public void SelectConnectedMepNetwork()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PromptEntityResult per = ed.GetEntity("\nPick any Duct, Pipe, or Fitting to select the ENTIRE connected network: ");
            if (per.Status != PromptStatus.OK) return;

            double tol = 320.0 * MepFlowSettings.Current.MmToDrawing;
            var allBoxes = new List<(ObjectId Id, Extents3d Box)>();
            Extents3d seedBox = default;
            bool seedOk = false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    string u = (ent.Layer ?? "").ToUpperInvariant();
                    bool isMep = u.StartsWith("M-") || u.StartsWith("P-") || u.StartsWith("MEP-") || u.StartsWith("FA-") || u.StartsWith("CO-");
                    if (!isMep && oid != per.ObjectId) continue;

                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        allBoxes.Add((oid, ext));
                        if (oid == per.ObjectId) { seedBox = ext; seedOk = true; }
                    }
                    catch { }
                }
                tr.Commit();
            }

            if (!seedOk) return;

            var visited = new HashSet<ObjectId> { per.ObjectId };
            var queue = new Queue<Extents3d>();
            queue.Enqueue(seedBox);

            while (queue.Count > 0)
            {
                Extents3d cur = queue.Dequeue();
                double x1 = cur.MinPoint.X - tol, y1 = cur.MinPoint.Y - tol;
                double x2 = cur.MaxPoint.X + tol, y2 = cur.MaxPoint.Y + tol;

                for (int i = 0; i < allBoxes.Count; i++)
                {
                    var item = allBoxes[i];
                    if (visited.Contains(item.Id)) continue;
                    Extents3d b = item.Box;
                    if (x1 <= b.MaxPoint.X && x2 >= b.MinPoint.X && y1 <= b.MaxPoint.Y && y2 >= b.MinPoint.Y)
                    {
                        visited.Add(item.Id);
                        queue.Enqueue(b);
                    }
                }
            }

            ed.SetImpliedSelection(visited.ToArray());
            ed.WriteMessage($"\n[Select Network] Selected {visited.Count} connected network entity(ies) ready to Move/Edit together!");
        }

        // =====================================================================
        // 9. توزيع الحمالات الأوتوماتيكي للصاج والمواسير (MEPFLOW_PLACE_HANGERS)
        // =====================================================================
        [CommandMethod("MEPFLOW_PLACE_HANGERS")]
        public void PlaceAutoHangers()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;
            PromptSelectionResult psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect ducts and/or pipes to place code-compliant hangers: " });
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

            int ductHangers = 0, pipeHangers = 0;
            var seen = new HashSet<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.LayerHangerDuct, 8);
                MepFlowXDataHelper.EnsureLayer(tr, db, MepFlowXDataHelper.LayerHangerPipe, 8);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (ObjectId oid in psr.Value.GetObjectIds())
                {
                    if (!MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData d)) continue;
                    if ((d.Kind != "DUCT" && d.Kind != "PIPE") || !seen.Add(d.EntityId)) continue;

                    double lenMm = d.LengthMm * cfg.DrawingToMm;
                    double spacingMm = (d.Kind == "DUCT" ? cfg.DuctHangerSpacingM : cfg.PipeHangerSpacingM) * 1000.0;
                    if (lenMm < 400.0 || spacingMm < 300.0) continue;

                    int count = Math.Max(1, (int)Math.Floor(lenMm / spacingMm));
                    Vector3d dir = (d.EndPt - d.StartPt).GetNormal();
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                    double halfSpan = ((d.WidthMm * 0.5) + (d.Kind == "DUCT" ? 75.0 : 55.0)) * sc;
                    string lyr = d.Kind == "DUCT" ? MepFlowXDataHelper.LayerHangerDuct : MepFlowXDataHelper.LayerHangerPipe;

                    for (int k = 1; k <= count; k++)
                    {
                        double frac = (double)k / (count + 1);
                        Point3d hp = d.StartPt + (d.EndPt - d.StartPt) * frac;
                        Point3d pL = hp + perp * halfSpan;
                        Point3d pR = hp - perp * halfSpan;

                        var bar = new AcadLine(pL, pR) { Layer = lyr, ColorIndex = 8 };
                        var rodL = new Circle(pL, Vector3d.ZAxis, 24.0 * sc) { Layer = lyr, ColorIndex = 2 };
                        var rodR = new Circle(pR, Vector3d.ZAxis, 24.0 * sc) { Layer = lyr, ColorIndex = 2 };
                        space.AppendEntity(bar); tr.AddNewlyCreatedDBObject(bar, true);
                        space.AppendEntity(rodL); tr.AddNewlyCreatedDBObject(rodL, true);
                        space.AppendEntity(rodR); tr.AddNewlyCreatedDBObject(rodR, true);

                        MepFlowXDataHelper.AttachBimData(
                            tr, db, bar, "HANGER", d.SystemName, d.Kind == "DUCT" ? "TRAPEZE" : "CLEVIS",
                            cfg.HangerRodSize, d.Spec, d.WidthMm, d.HeightMm,
                            d.StartZBottomMm, d.EndZBottomMm, 0.0, "NONE", 0.0, 8);

                        if (d.Kind == "DUCT") ductHangers++;
                        else pipeHangers++;
                    }
                }
                tr.Commit();
            }

            ed.WriteMessage($"\n[MEP FLOW Hangers] Placed {ductHangers} Duct Trapeze Hanger(s) & {pipeHangers} Pipe Clevis Hanger(s) ({cfg.HangerRodSize}).");
        }

        // =====================================================================
        // 10. وضع البلوكات الذكي من مكتبة اللوحة (يشمل كافة Valves, Cleanout, Drain Acc., Water Acc., HVAC, Fire)
        // =====================================================================
        [CommandMethod("MEPFLOW_PLACE_BLOCK_FREE")]
        public void PlacePaletteBlockFree() => ExecutePaletteBlockPlacement(snapToHost: false);

        [CommandMethod("MEPFLOW_PLACE_BLOCK_HOST")]
        public void PlacePaletteBlockOnHost() => ExecutePaletteBlockPlacement(snapToHost: true);

        private void ExecutePaletteBlockPlacement(bool snapToHost)
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;
            string code = (cfg.SelectedBlockCode ?? "SCD").ToUpperInvariant();

            Point3d insertPt;
            double rotRad = 0.0;
            double hostElevZ = cfg.ComputeDuctBottomZMm();

            if (snapToHost)
            {
                var peo = new PromptEntityOptions($"\nPick Duct or Pipe to place [{code}] directly on it: ");
                peo.AddAllowedClass(typeof(AcadLine), true);
                peo.AddAllowedClass(typeof(DbPolyline), true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;

                insertPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData hm))
                    {
                        insertPt = ProjectPointOnSeg(per.PickedPoint, hm.StartPt, hm.EndPt);
                        Vector3d d = (hm.EndPt - hm.StartPt).GetNormal();
                        rotRad = Math.Atan2(d.Y, d.X);
                        hostElevZ = hm.StartZBottomMm;
                    }
                    tr.Commit();
                }
            }
            else
            {
                PromptPointResult ppr = ed.GetPoint($"\nPick placement point for [{code} — {cfg.SelectedBlockTag}]: ");
                if (ppr.Status != PromptStatus.OK) return;
                insertPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            }

            TerminalsAndEquipBuilder.EnsureLayersExist(db);
            PipeAccessoriesBuilder.EnsureLayersExist(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, DamperGeometryBuilder.VcdLayer, 3);
                MepFlowXDataHelper.EnsureLayer(tr, db, DamperGeometryBuilder.FireDamperLayer, 1);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                string layer = TerminalsAndEquipBuilder.GrilleLayer;
                short col = 5;
                double boxW = cfg.SelectedBlockSizeMm;
                double boxH = 250.0;

                Func<List<Entity>> builder;
                if (code == "SCD" || code == "RCD" || code == "ECD")
                {
                    CeilingDiffuserType dt = code == "RCD" ? CeilingDiffuserType.RCD : (code == "ECD" ? CeilingDiffuserType.ECD : CeilingDiffuserType.SCD);
                    builder = () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(dt, cfg.SelectedBlockSizeMm, cfg.SelectedBlockNeckMm, false);
                    layer = TerminalsAndEquipBuilder.GrilleLayer;
                    col = code == "RCD" ? (short)3 : (code == "ECD" ? (short)2 : (short)5);
                }
                else if (code == "SAG" || code == "RAG" || code == "EAG" || code == "SMG")
                {
                    SideGrilleType gt = code == "RAG" ? SideGrilleType.RAG : (code == "EAG" ? SideGrilleType.EAG : (code == "SMG" ? SideGrilleType.SMG : SideGrilleType.SAG));
                    builder = () => TerminalsAndEquipBuilder.BuildSideGrilleLocal(gt, cfg.SelectedBlockSizeMm, false);
                    layer = TerminalsAndEquipBuilder.GrilleLayer;
                    col = 5;
                }
                else if (code == "VCD" || code == "FD" || code == "FSD")
                {
                    DamperType dmp = code == "FD" ? DamperType.FD : (code == "FSD" ? DamperType.FSD : DamperType.VCD);
                    builder = () => DamperGeometryBuilder.BuildLocalGeometry(dmp, cfg.DuctWidthMm, false);
                    layer = code == "VCD" ? DamperGeometryBuilder.VcdLayer : DamperGeometryBuilder.FireDamperLayer;
                    col = code == "VCD" ? (short)3 : (short)1;
                    boxW = cfg.DuctWidthMm;
                }
                else if (code == "AHU" || code == "FCU" || code == "FAHU")
                {
                    AirUnitType ut = code == "FCU" ? AirUnitType.FCU : (code == "FAHU" ? AirUnitType.FAHU : AirUnitType.AHU);
                    double len = code == "FCU" ? 1100.0 : 2200.0;
                    double wid = code == "FCU" ? 700.0 : 1400.0;
                    builder = () => TerminalsAndEquipBuilder.BuildAirUnitLocal(ut, len, wid, false);
                    layer = TerminalsAndEquipBuilder.HvacEquipLayer;
                    col = 5;
                    boxW = wid;
                }
                else if (code == "SEF" || code == "JET")
                {
                    SmokeFanType ft = code == "JET" ? SmokeFanType.JET : SmokeFanType.SEF;
                    builder = () => TerminalsAndEquipBuilder.BuildSmokeFanLocal(ft, 1200.0, 900.0, false);
                    layer = TerminalsAndEquipBuilder.SmokeEquipLayer;
                    col = 1;
                    boxW = 900.0;
                }
                else if (code == "GV" || code == "BFV" || code == "BV" || code == "CV" || code == "NRV" || code == "PRV" || code == "STR" || code == "CO_VALVE" || code == "FLG")
                {
                    PipeValveType vt = code == "BFV" ? PipeValveType.BFV
                        : (code == "BV" ? PipeValveType.BV
                        : ((code == "CV" || code == "NRV") ? PipeValveType.CV
                        : (code == "PRV" ? PipeValveType.PRV
                        : (code == "STR" ? PipeValveType.STR
                        : (code == "CO_VALVE" ? PipeValveType.CO
                        : (code == "FLG" ? PipeValveType.FLG : PipeValveType.GV))))));
                    double od = cfg.GetActivePipeOuterDiaMm();
                    builder = () => PipeAccessoriesBuilder.BuildValveLocal(vt, od, false);
                    layer = PipeAccessoriesBuilder.ValveLayer;
                    col = code == "CO_VALVE" ? (short)6 : (short)1;
                    boxW = od * 2.5;
                    boxH = od * 2.0;
                }
                else if (code == "RISER_UP" || code == "RISER_DN")
                {
                    PipeRiserType rt = code == "RISER_DN" ? PipeRiserType.DN : PipeRiserType.UP;
                    double od = cfg.GetActivePipeOuterDiaMm();
                    builder = () => PipeAccessoriesBuilder.BuildRiserLocal(rt, od, false);
                    layer = PipeAccessoriesBuilder.ValveLayer;
                    col = 4;
                    boxW = od * 2.0;
                }
                else if (code == "FD_TRAP" || code == "FT" || code == "CO" || code == "MH" || code == "GT" || code == "SUMP")
                {
                    DrainAccType da = code == "FT" ? DrainAccType.FT
                        : (code == "CO" ? DrainAccType.CO
                        : (code == "MH" ? DrainAccType.MH
                        : (code == "GT" ? DrainAccType.GT
                        : (code == "SUMP" ? DrainAccType.SUMP : DrainAccType.FD))));
                    builder = () => PipeAccessoriesBuilder.BuildDrainAccLocal(da, false);
                    layer = PipeAccessoriesBuilder.DrainAccLayer;
                    col = 6;
                    boxW = code == "MH" || code == "SUMP" ? 600.0 : 300.0;
                }
                else if (code == "WM" || code == "WH" || code == "BP" || code == "WT" || code == "FIX")
                {
                    WaterAccType wa = code == "WH" ? WaterAccType.WH
                        : (code == "BP" ? WaterAccType.BP
                        : (code == "WT" ? WaterAccType.WT
                        : (code == "FIX" ? WaterAccType.FIX : WaterAccType.WM)));
                    builder = () => PipeAccessoriesBuilder.BuildWaterAccLocal(wa, false);
                    layer = PipeAccessoriesBuilder.WaterAccLayer;
                    col = 5;
                    boxW = code == "WT" || code == "BP" ? 800.0 : 350.0;
                }
                else if (code == "FHC" || code == "ZCV" || code == "LV" || code == "FH")
                {
                    FireEquipType fe = code == "ZCV" ? FireEquipType.ZCV : (code == "LV" ? FireEquipType.LV : (code == "FH" ? FireEquipType.FH : FireEquipType.FHC));
                    builder = () => PipeAccessoriesBuilder.BuildFireEquipLocal(fe, false);
                    layer = PipeAccessoriesBuilder.FireEqLayer;
                    col = 1;
                    boxW = 750.0;
                }
                else
                {
                    builder = () => PipeAccessoriesBuilder.BuildSprinklerLocal(SprinklerType.PEND, 0.0, false);
                    layer = PipeAccessoriesBuilder.SprinklerLayer;
                    col = 1;
                    boxW = 180.0;
                }

                string blkName = $"MEPFLOW_BLK_{code}_{boxW:0}";
                ObjectId blkDef = DuctTerminalsCommands.GetOrCreateBlock(tr, db, blkName, builder);
                var br = new BlockReference(insertPt, blkDef)
                {
                    Rotation = rotRad,
                    Layer = layer,
                    ScaleFactors = new Scale3d(sc, sc, sc)
                };
                space.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);

                MepFlowXDataHelper.AttachBimData(
                    tr, db, br, "BLOCK", cfg.SelectedBlockDiscipline, "BOX", code, cfg.SelectedBlockTag,
                    boxW, boxH, hostElevZ, hostElevZ, 0.0, "NONE", 0.0, col);

                if (!string.IsNullOrWhiteSpace(cfg.SelectedBlockTag))
                {
                    var mt = new MText
                    {
                        Layer = DuctGeometryBuilder.TagLayer,
                        Location = insertPt + new Vector3d(0, -(boxW * 0.5 + 140.0) * sc, 0),
                        TextHeight = 85.0 * sc,
                        Attachment = AttachmentPoint.TopCenter,
                        ColorIndex = col,
                        Contents = cfg.SelectedBlockTag
                    };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                }

                tr.Commit();
            }

            ed.WriteMessage($"\n[MEP FLOW Block] Placed [{code}] ({cfg.SelectedBlockTag}).");
        }

        // =====================================================================
        // دوال قص القطع السابقة وبناء الكيعان المقوسة الحقيقية (Duct & Pipe True Curved Elbows)
        // =====================================================================
        private static double NormalizeAngle(double angle)
        {
            double twoPi = Math.PI * 2.0;
            double r = angle % twoPi;
            return r < 0.0 ? r + twoPi : r;
        }

        private static void TrimPreviousDuctSegment(Transaction tr, PrevDuctSegRef prev, Point3d t1)
        {
            Vector3d prevPerp = DuctGeometryBuilder.Perp2D(prev.Dir);
            double halfW = prev.WidthDrw * 0.5;

            if (!prev.LeftLineId.IsNull && !prev.LeftLineId.IsErased && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                l.EndPoint = t1 + prevPerp * halfW;
            if (!prev.RightLineId.IsNull && !prev.RightLineId.IsErased && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is AcadLine r)
                r.EndPoint = t1 - prevPerp * halfW;
            if (!prev.CenterLineId.IsNull && !prev.CenterLineId.IsErased && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is AcadLine c)
                c.EndPoint = t1;
            if (!prev.EndJointId.IsNull && !prev.EndJointId.IsErased && tr.GetObject(prev.EndJointId, OpenMode.ForWrite) is Entity j)
                j.Erase();

            if (!prev.InsulLeftId.IsNull && !prev.InsulLeftId.IsErased && tr.GetObject(prev.InsulLeftId, OpenMode.ForWrite) is AcadLine il)
                il.EndPoint = t1 + prevPerp * prev.InsulOffsetDrw;
            if (!prev.InsulRightId.IsNull && !prev.InsulRightId.IsErased && tr.GetObject(prev.InsulRightId, OpenMode.ForWrite) is AcadLine ir)
                ir.EndPoint = t1 - prevPerp * prev.InsulOffsetDrw;

            prev.EndPt = t1;
        }

        private static void RestoreTrimmedDuctSegment(Database db, PrevDuctSegRef prev, Point3d origEndPt)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Vector3d prevPerp = DuctGeometryBuilder.Perp2D(prev.Dir);
                double halfW = prev.WidthDrw * 0.5;
                if (!prev.LeftLineId.IsNull && !prev.LeftLineId.IsErased && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                    l.EndPoint = origEndPt + prevPerp * halfW;
                if (!prev.RightLineId.IsNull && !prev.RightLineId.IsErased && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is AcadLine r)
                    r.EndPoint = origEndPt - prevPerp * halfW;
                if (!prev.CenterLineId.IsNull && !prev.CenterLineId.IsErased && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is AcadLine c)
                    c.EndPoint = origEndPt;
                if (!prev.InsulLeftId.IsNull && !prev.InsulLeftId.IsErased && tr.GetObject(prev.InsulLeftId, OpenMode.ForWrite) is AcadLine il)
                    il.EndPoint = origEndPt + prevPerp * prev.InsulOffsetDrw;
                if (!prev.InsulRightId.IsNull && !prev.InsulRightId.IsErased && tr.GetObject(prev.InsulRightId, OpenMode.ForWrite) is AcadLine ir)
                    ir.EndPoint = origEndPt - prevPerp * prev.InsulOffsetDrw;
                prev.EndPt = origEndPt;
                tr.Commit();
            }
        }

        private static void BuildCurvedDuctElbow(
            List<Entity> ents, Vector3d dir1, Vector3d dir2, Point3d t1, Point3d t2,
            double wDrw, double rc, string layer, short color,
            double insulThickDrw, DuctInsulPos insulPos, out Arc centerArc)
        {
            double cross = (dir1.X * dir2.Y) - (dir1.Y * dir2.X);
            Vector3d inward = cross > 0.0
                ? new Vector3d(-dir1.Y, dir1.X, 0.0).GetNormal()
                : new Vector3d(dir1.Y, -dir1.X, 0.0).GetNormal();

            Point3d center = t1 + inward * rc;
            double halfW = wDrw * 0.5;
            double rIn = Math.Max(2.0, rc - halfW);
            double rOut = rc + halfW;

            Vector3d v1 = t1 - center;
            Vector3d v2 = t2 - center;
            double phi1 = NormalizeAngle(Math.Atan2(v1.Y, v1.X));
            double phi2 = NormalizeAngle(Math.Atan2(v2.Y, v2.X));
            double startAng = cross > 0.0 ? phi1 : phi2;
            double endAng = cross > 0.0 ? phi2 : phi1;

            // أقواس الكوع المقوسة الحقيقية (الداخلي والخارجي وخط المنتصف)
            ents.Add(new Arc(center, Vector3d.ZAxis, rIn, startAng, endAng) { Layer = layer, ColorIndex = color });
            ents.Add(new Arc(center, Vector3d.ZAxis, rOut, startAng, endAng) { Layer = layer, ColorIndex = color });
            centerArc = new Arc(center, Vector3d.ZAxis, rc, startAng, endAng) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 };
            ents.Add(centerArc);

            // فلانشتا بداية ونهاية الكوع عند t1 و t2 بدقة تامة
            Vector3d u1 = v1.GetNormal();
            Vector3d u2 = v2.GetNormal();
            ents.Add(new AcadLine(center + u1 * rIn, center + u1 * rOut) { Layer = layer, ColorIndex = color });
            ents.Add(new AcadLine(center + u2 * rIn, center + u2 * rOut) { Layer = layer, ColorIndex = color });

            // أقواس العزل حول الكوع عند تفعيل العزل
            if (insulThickDrw > 0.5)
            {
                short insCol = insulPos == DuctInsulPos.Outside ? (short)30 : (short)6;
                double rInsIn = insulPos == DuctInsulPos.Outside ? Math.Max(1.0, rIn - insulThickDrw) : rIn + insulThickDrw;
                double rInsOut = insulPos == DuctInsulPos.Outside ? (rOut + insulThickDrw) : Math.Max(rInsIn + 1.0, rOut - insulThickDrw);
                ents.Add(new Arc(center, Vector3d.ZAxis, rInsIn, startAng, endAng) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
                ents.Add(new Arc(center, Vector3d.ZAxis, rInsOut, startAng, endAng) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
            }
        }

        private static List<ObjectId> DrawMepFlowPipeStepWithElbow(
            Database db, Point3d cornerPt, Point3d nextPt, Vector3d prevDir, bool hasPrev, PrevPipeSegRef prevPipe,
            double dnMm, double odMm, double startBotZ, double endBotZ,
            double startDispElev, double endDispElev, PipeElevRef eRef, bool isSloped,
            MepSystemDef sys, MepFlowSettings cfg, double sc,
            out PrevPipeSegRef newPrevPipe, out Point3d? restoredPipeEnd)
        {
            var ids = new List<ObjectId>();
            restoredPipeEnd = null;
            newPrevPipe = null;

            Vector3d dir = (nextPt - cornerPt).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double odDrw = odMm * sc;
            double halfOd = odDrw * 0.5;
            double segLenDrw = cornerPt.DistanceTo(nextPt);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                // 1. كوع مواسير دائري حقيقي (Curved Pipe Elbow + Coupling Hubs) + قص دقيق للماسورة السابقة عند t1
                Point3d segStart = cornerPt;
                if (hasPrev && prevPipe != null && Math.Abs(prevPipe.OdDrw - odDrw) < 2.0 * sc)
                {
                    double dot = Math.Max(-1.0, Math.Min(1.0, prevDir.DotProduct(dir)));
                    double turnAngle = Math.Acos(dot);
                    if (turnAngle > (2.0 * Math.PI / 180.0) && turnAngle < (165.0 * Math.PI / 180.0))
                    {
                        double halfTan = Math.Tan(turnAngle * 0.5);
                        double prevAvail = prevPipe.StartPt.DistanceTo(cornerPt);
                        double maxTan = Math.Min(prevAvail, segLenDrw) - (5.0 * sc);

                        double factor = cfg.PipeCategory == "Drainage" ? 2.0 : 1.5;
                        double rc = Math.Max(odDrw * factor, 40.0 * sc);
                        if (halfTan > 1e-5 && rc * halfTan > maxTan)
                            rc = maxTan / halfTan;

                        double minRc = Math.Max(odDrw * 0.72, 18.0 * sc);
                        if (rc >= minRc && maxTan > 5.0 * sc)
                        {
                            double tanDist = rc * halfTan;
                            Point3d t1 = cornerPt - prevDir * tanDist;
                            Point3d t2 = cornerPt + dir * tanDist;

                            restoredPipeEnd = prevPipe.EndPt;
                            TrimPreviousPipeSegment(tr, prevPipe, t1);

                            var elbEnts = new List<Entity>();
                            BuildCurvedPipeElbow(elbEnts, prevDir, dir, t1, t2, odDrw, rc, sys.LayerName, sys.ColorIndex, cfg.PipeDoubleLine, sc, out Arc pipeElbArc);
                            foreach (var e in elbEnts)
                            {
                                space.AppendEntity(e);
                                tr.AddNewlyCreatedDBObject(e, true);
                                ids.Add(e.ObjectId);
                            }
                            if (pipeElbArc != null)
                            {
                                MepFlowXDataHelper.AttachBimData(
                                    tr, db, pipeElbArc, "PIPE_ELBOW", sys.Name, "PIPE", cfg.PipeMaterialName, $"DN{dnMm:0} {cfg.PipeSchedule}",
                                    odMm, odMm, startBotZ, startBotZ, 0.0, "NONE", isSloped ? cfg.DrainageSlopePct : 0.0, sys.ColorIndex);
                            }

                            segStart = t2;
                        }
                    }
                }

                // 2. رسم الماسورة المستقيمة من segStart (بعد الكوع t2) إلى nextPt بدون أي تداخل عند الكوع
                var cLine = new AcadLine(segStart, nextPt)
                {
                    Layer = cfg.PipeDoubleLine ? PipeCatalog.PipeCenterLayer : sys.LayerName,
                    ColorIndex = cfg.PipeDoubleLine ? (short)8 : sys.ColorIndex
                };
                space.AppendEntity(cLine); tr.AddNewlyCreatedDBObject(cLine, true);
                ids.Add(cLine.ObjectId);

                AcadLine lLine = null, rLine = null;
                if (cfg.PipeDoubleLine)
                {
                    lLine = new AcadLine(segStart + perp * halfOd, nextPt + perp * halfOd) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                    rLine = new AcadLine(segStart - perp * halfOd, nextPt - perp * halfOd) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                    space.AppendEntity(lLine); tr.AddNewlyCreatedDBObject(lLine, true); ids.Add(lLine.ObjectId);
                    space.AppendEntity(rLine); tr.AddNewlyCreatedDBObject(rLine, true); ids.Add(rLine.ObjectId);
                }

                PipeXDataHelper.AttachPipeData(
                    tr, db, cLine, lLine, rLine, cfg.ResolvePipeMaterialEnum(), sys.Prefix,
                    dnMm, odMm, startBotZ + odMm * 0.5, isSloped ? cfg.DrainageSlopePct : 0.0, cfg.PipeDoubleLine, dir);

                MepFlowXDataHelper.AttachBimData(
                    tr, db, cLine, "PIPE", sys.Name, "PIPE", cfg.PipeMaterialName, $"DN{dnMm:0} {cfg.PipeSchedule}",
                    odMm, odMm, startBotZ, endBotZ, 0.0, "NONE", isSloped ? cfg.DrainageSlopePct : 0.0, sys.ColorIndex);

                if (cfg.ShowPipeTag && segStart.DistanceTo(nextPt) >= 350.0 * sc)
                {
                    string txt = cfg.FormatPipeTag(dnMm, startDispElev, eRef);
                    var mt = CreateAlignedTag(segStart, nextPt, halfOd + 110.0 * sc, 85.0 * sc, txt, PipeCatalog.PipeTagLayer, sys.ColorIndex);
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                    ids.Add(mt.ObjectId);
                }

                if (isSloped)
                {
                    var ilIds = StampInvertLevelLabels(tr, space, segStart, nextPt, startDispElev, endDispElev, cfg.DrainageSlopePct, cfg.InvertLabelStepM, odDrw, sc, sys.ColorIndex);
                    ids.AddRange(ilIds);
                }

                newPrevPipe = new PrevPipeSegRef
                {
                    StartPt = segStart,
                    EndPt = nextPt,
                    Dir = dir,
                    OdDrw = odDrw,
                    CenterLineId = cLine.ObjectId,
                    LeftLineId = lLine != null ? lLine.ObjectId : ObjectId.Null,
                    RightLineId = rLine != null ? rLine.ObjectId : ObjectId.Null,
                    IsDoubleLine = cfg.PipeDoubleLine
                };

                tr.Commit();
            }

            return ids;
        }

        private static void TrimPreviousPipeSegment(Transaction tr, PrevPipeSegRef prev, Point3d t1)
        {
            Vector3d prevPerp = DuctGeometryBuilder.Perp2D(prev.Dir);
            double halfOd = prev.OdDrw * 0.5;
            if (!prev.CenterLineId.IsNull && !prev.CenterLineId.IsErased && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is AcadLine c)
                c.EndPoint = t1;
            if (prev.IsDoubleLine)
            {
                if (!prev.LeftLineId.IsNull && !prev.LeftLineId.IsErased && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                    l.EndPoint = t1 + prevPerp * halfOd;
                if (!prev.RightLineId.IsNull && !prev.RightLineId.IsErased && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is AcadLine r)
                    r.EndPoint = t1 - prevPerp * halfOd;
            }
            prev.EndPt = t1;
        }

        private static void RestoreTrimmedPipeSegment(Database db, PrevPipeSegRef prev, Point3d origEndPt)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Vector3d prevPerp = DuctGeometryBuilder.Perp2D(prev.Dir);
                double halfOd = prev.OdDrw * 0.5;
                if (!prev.CenterLineId.IsNull && !prev.CenterLineId.IsErased && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is AcadLine c)
                    c.EndPoint = origEndPt;
                if (prev.IsDoubleLine)
                {
                    if (!prev.LeftLineId.IsNull && !prev.LeftLineId.IsErased && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                        l.EndPoint = origEndPt + prevPerp * halfOd;
                    if (!prev.RightLineId.IsNull && !prev.RightLineId.IsErased && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is AcadLine r)
                        r.EndPoint = origEndPt - prevPerp * halfOd;
                }
                prev.EndPt = origEndPt;
                tr.Commit();
            }
        }

        private static void BuildCurvedPipeElbow(
            List<Entity> ents, Vector3d dir1, Vector3d dir2, Point3d t1, Point3d t2,
            double odDrw, double rc, string layer, short color, bool isDoubleLine, double sc, out Arc centerArc)
        {
            double cross = (dir1.X * dir2.Y) - (dir1.Y * dir2.X);
            Vector3d inward = cross > 0.0
                ? new Vector3d(-dir1.Y, dir1.X, 0.0).GetNormal()
                : new Vector3d(dir1.Y, -dir1.X, 0.0).GetNormal();

            Point3d center = t1 + inward * rc;
            Vector3d v1 = t1 - center;
            Vector3d v2 = t2 - center;
            double phi1 = NormalizeAngle(Math.Atan2(v1.Y, v1.X));
            double phi2 = NormalizeAngle(Math.Atan2(v2.Y, v2.X));
            double startAng = cross > 0.0 ? phi1 : phi2;
            double endAng = cross > 0.0 ? phi2 : phi1;

            if (isDoubleLine)
            {
                double rIn = Math.Max(2.0 * sc, rc - odDrw * 0.5);
                double rOut = rc + odDrw * 0.5;
                ents.Add(new Arc(center, Vector3d.ZAxis, rIn, startAng, endAng) { Layer = layer, ColorIndex = color });
                ents.Add(new Arc(center, Vector3d.ZAxis, rOut, startAng, endAng) { Layer = layer, ColorIndex = color });
                centerArc = new Arc(center, Vector3d.ZAxis, rc, startAng, endAng) { Layer = PipeCatalog.PipeCenterLayer, ColorIndex = 8 };
                ents.Add(centerArc);
            }
            else
            {
                centerArc = new Arc(center, Vector3d.ZAxis, rc, startAng, endAng) { Layer = layer, ColorIndex = color };
                ents.Add(centerArc);
            }

            // وصلتا الكوبلنج / الكوع النظيفتان عند t1 و t2
            AddScaledPipeHub(ents, t1, dir1, odDrw, layer, color, isDoubleLine, sc);
            AddScaledPipeHub(ents, t2, dir2, odDrw, layer, color, isDoubleLine, sc);
        }

        private static void AddScaledPipeHub(
            List<Entity> ents, Point3d pt, Vector3d dir, double odDrw, string layer, short color, bool isDoubleLine, double sc)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double halfSpan = isDoubleLine ? (odDrw * 0.58) : Math.Max(odDrw * 0.42, 18.0 * sc);
            ents.Add(new AcadLine(pt + perp * halfSpan, pt - perp * halfSpan) { Layer = layer, ColorIndex = color });
        }

        private static List<ObjectId> DrawScaledPipeReducer(
            Database db, Point3d startPt, Vector3d dir, double oldOdMm, double newOdMm, double botZMm,
            MepSystemDef sys, bool isDoubleLine, double sc, out Point3d endPt)
        {
            var ids = new List<ObjectId>();
            double od1 = oldOdMm * sc;
            double od2 = newOdMm * sc;
            double redLen = Math.Max(Math.Max(od1, od2) * 1.6, 120.0 * sc);
            endPt = startPt + dir * redLen;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var ents = new List<Entity>();
                var cLine = new AcadLine(startPt, endPt)
                {
                    Layer = isDoubleLine ? PipeCatalog.PipeCenterLayer : sys.LayerName,
                    ColorIndex = isDoubleLine ? (short)8 : sys.ColorIndex
                };
                ents.Add(cLine);

                if (isDoubleLine)
                {
                    ents.Add(new AcadLine(startPt + perp * (od1 * 0.5), endPt + perp * (od2 * 0.5)) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex });
                    ents.Add(new AcadLine(startPt - perp * (od1 * 0.5), endPt - perp * (od2 * 0.5)) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex });
                }
                else
                {
                    double hh = Math.Max(Math.Max(od1, od2) * 0.45, 22.0 * sc);
                    ents.Add(new AcadLine(startPt + perp * hh, endPt) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex });
                    ents.Add(new AcadLine(startPt - perp * hh, endPt) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex });
                }

                AddScaledPipeHub(ents, startPt, dir, od1, sys.LayerName, sys.ColorIndex, isDoubleLine, sc);
                AddScaledPipeHub(ents, endPt, dir, od2, sys.LayerName, sys.ColorIndex, isDoubleLine, sc);

                foreach (var e in ents)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    ids.Add(e.ObjectId);
                }

                double maxOd = Math.Max(oldOdMm, newOdMm);
                string rSpec = string.Format(CultureInfo.InvariantCulture, "REDUCER:{0:0.##}:{1:0.##}", oldOdMm, newOdMm);
                MepFlowXDataHelper.AttachBimData(
                    tr, db, cLine, "PIPE_REDUCER", sys.Name, "PIPE", MepFlowSettings.Current.PipeMaterialName, rSpec,
                    maxOd, maxOd, botZMm, botZMm, 0.0, "NONE", 0.0, sys.ColorIndex);
                tr.Commit();
            }
            return ids;
        }

        private static void DrawPipeEndCap(Database db, Point3d pt, Vector3d dir, double odDrw, MepSystemDef sys, bool isDoubleLine, double sc)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var ents = new List<Entity>();
                AddScaledPipeHub(ents, pt, dir, odDrw, sys.LayerName, sys.ColorIndex, isDoubleLine, sc);
                AddScaledPipeHub(ents, pt + dir * (18.0 * sc), dir, odDrw * 0.85, sys.LayerName, sys.ColorIndex, isDoubleLine, sc);
                foreach (var e in ents) { space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true); }
                tr.Commit();
            }
        }

        private static bool TryPickMainDuctTakeoffPoint(Database db, Editor ed, out Point3d takeoffPt, out double mainBopMm)
        {
            takeoffPt = Point3d.Origin;
            mainBopMm = MepFlowSettings.Current.ComputeDuctBottomZMm();
            var peo = new PromptEntityOptions("\nPick main duct to take off from: ");
            peo.AddAllowedClass(typeof(AcadLine), true);
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData dm))
                {
                    takeoffPt = ProjectPointOnSeg(per.PickedPoint, dm.StartPt, dm.EndPt);
                    mainBopMm = dm.StartZBottomMm;
                }
                else
                {
                    takeoffPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                }
                tr.Commit();
            }
            return true;
        }

        private static bool TryPickMainPipeTakeoffPoint(Database db, Editor ed, out Point3d takeoffPt, out double mainElevMm)
        {
            takeoffPt = Point3d.Origin;
            mainElevMm = MepFlowSettings.Current.PipeElevationMm;
            var peo = new PromptEntityOptions("\nPick main pipe to branch / take off from: ");
            peo.AddAllowedClass(typeof(AcadLine), true);
            peo.AddAllowedClass(typeof(DbPolyline), true);
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return false;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData pm))
                {
                    takeoffPt = ProjectPointOnSeg(per.PickedPoint, pm.StartPt, pm.EndPt);
                    mainElevMm = pm.StartZBottomMm + pm.HeightMm * 0.5;
                }
                else
                {
                    takeoffPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                }
                tr.Commit();
            }
            return true;
        }

        internal static List<ObjectId> DrawVisualReducerFitting(
            Database db, Point3d startPt, Vector3d dir,
            double oldW, double oldH, double newW, double newH, double oldZ, double newZ,
            ReducerPlanAlign align, MepSystemDef sys, double sc, out Point3d endPt)
        {
            var ids = new List<ObjectId>();
            double redLenMm = Math.Max(300.0, Math.Max(Math.Abs(oldW - newW), Math.Abs(oldH - newH)) * 1.5);
            double redLen = redLenMm * sc;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            double oldHalf = (oldW * 0.5) * sc;
            double newHalf = (newW * 0.5) * sc;

            double centerShift = 0.0;
            if (align == ReducerPlanAlign.StraightLeft) centerShift = oldHalf - newHalf;
            else if (align == ReducerPlanAlign.StraightRight) centerShift = -(oldHalf - newHalf);

            Point3d pStartL = startPt + perp * oldHalf;
            Point3d pStartR = startPt - perp * oldHalf;
            endPt = startPt + dir * redLen + perp * centerShift;
            Point3d pEndL = endPt + perp * newHalf;
            Point3d pEndR = endPt - perp * newHalf;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                Entity[] ents =
                {
                    new AcadLine(pStartL, pEndL) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex },
                    new AcadLine(pStartR, pEndR) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex },
                    new AcadLine(pStartL, pStartR) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex },
                    new AcadLine(pEndL, pEndR) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex },
                    new AcadLine(startPt, endPt) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 }
                };
                foreach (var e in ents)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    ids.Add(e.ObjectId);
                }

                string dShape = MepFlowSettings.Current.DuctShape == MepDuctShape.Round ? "ROUND" : "RECT";
                string dSpec = string.Format(CultureInfo.InvariantCulture, "REDUCER:{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}", oldW, oldH, newW, newH, (int)align);
                MepFlowXDataHelper.AttachBimData(
                    tr, db, ents[4], "DUCT_REDUCER", sys.Name, dShape, MepFlowSettings.Current.DuctMaterial, dSpec,
                    Math.Max(oldW, newW), Math.Max(oldH, newH), oldZ, newZ, 0.0, "NONE", 0.0, sys.ColorIndex);
                tr.Commit();
            }
            return ids;
        }

        private static List<ObjectId> DrawDuctRiserSymbol(
            Database db, Point3d pt, Vector3d dir, double wMm, double hMm, double zFrom, double zTo,
            bool up, MepSystemDef sys, double sc)
        {
            var ids = new List<ObjectId>();
            double hw = (wMm * 0.5) * sc;
            double hh = (hMm * 0.5) * sc;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            Point3d c1 = pt - dir * hh + perp * hw;
            Point3d c2 = pt + dir * hh + perp * hw;
            Point3d c3 = pt + dir * hh - perp * hw;
            Point3d c4 = pt - dir * hh - perp * hw;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var box = new DbPolyline(4);
                box.AddVertexAt(0, new Point2d(c1.X, c1.Y), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(c2.X, c2.Y), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(c3.X, c3.Y), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(c4.X, c4.Y), 0, 0, 0);
                box.Closed = true; box.Layer = sys.LayerName; box.ColorIndex = sys.ColorIndex;

                var d1 = new AcadLine(c1, c3) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var d2 = new AcadLine(c2, c4) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lbl = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = pt + perp * (hw + 140.0 * sc),
                    TextHeight = 85.0 * sc,
                    Attachment = AttachmentPoint.MiddleLeft,
                    ColorIndex = 2,
                    Contents = $"{(up ? "UP" : "DN")} TO BOD {(zTo >= 0 ? "+" : "")}{zTo:0}"
                };

                foreach (Entity e in new Entity[] { box, d1, d2, lbl })
                {
                    space.AppendEntity(e); tr.AddNewlyCreatedDBObject(e, true);
                    ids.Add(e.ObjectId);
                }

                MepFlowXDataHelper.AttachBimData(
                    tr, db, box, "RISER", sys.Name, "RECT", MepFlowSettings.Current.DuctMaterial, up ? "UP" : "DN",
                    wMm, Math.Max(100.0, Math.Abs(zTo - zFrom) + hMm),
                    Math.Min(zFrom, zTo), Math.Max(zFrom, zTo), 0.0, "NONE", 0.0, sys.ColorIndex);
                tr.Commit();
            }
            return ids;
        }

        private static void DrawDuctEndCap(Database db, Point3d pt, Vector3d dir, double wMm, MepSystemDef sys, double sc)
        {
            double hw = (wMm * 0.5) * sc;
            double capDepth = 45.0 * sc;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pl = new DbPolyline(4);
                Point3d a = pt + perp * hw, b = pt - perp * hw;
                Point3d c = b + dir * capDepth, d = a + dir * capDepth;
                pl.AddVertexAt(0, new Point2d(a.X, a.Y), 0, 12.0 * sc, 12.0 * sc);
                pl.AddVertexAt(1, new Point2d(b.X, b.Y), 0, 12.0 * sc, 12.0 * sc);
                pl.AddVertexAt(2, new Point2d(c.X, c.Y), 0, 12.0 * sc, 12.0 * sc);
                pl.AddVertexAt(3, new Point2d(d.X, d.Y), 0, 12.0 * sc, 12.0 * sc);
                pl.Closed = true; pl.Layer = sys.LayerName; pl.ColorIndex = sys.ColorIndex;
                space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                tr.Commit();
            }
        }

        private static List<ObjectId> DrawDuctInsulationOverlay(
            Transaction tr, BlockTableRecord space, Point3d a, Point3d b, Vector3d dir,
            double wDrw, double thDrw, DuctInsulPos pos,
            out ObjectId leftId, out ObjectId rightId, out double offDrw)
        {
            var ids = new List<ObjectId>();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double halfW = wDrw * 0.5;
            offDrw = pos == DuctInsulPos.Outside ? (halfW + thDrw) : Math.Max(halfW * 0.35, halfW - thDrw);
            short col = pos == DuctInsulPos.Outside ? (short)30 : (short)6;

            var l1 = new AcadLine(a + perp * offDrw, b + perp * offDrw) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = col };
            var l2 = new AcadLine(a - perp * offDrw, b - perp * offDrw) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = col };
            space.AppendEntity(l1); tr.AddNewlyCreatedDBObject(l1, true); ids.Add(l1.ObjectId);
            space.AppendEntity(l2); tr.AddNewlyCreatedDBObject(l2, true); ids.Add(l2.ObjectId);
            leftId = l1.ObjectId;
            rightId = l2.ObjectId;

            double len = a.DistanceTo(b);
            double step = Math.Max(thDrw * 3.5, 180.0 * MepFlowSettings.Current.MmToDrawing);
            for (double d = step * 0.5; d < len - step * 0.3; d += step)
            {
                Point3d p = a + dir * d;
                var tk1 = new AcadLine(p + perp * halfW, p + perp * offDrw + dir * (thDrw * 0.7)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = col };
                var tk2 = new AcadLine(p - perp * halfW, p - perp * offDrw + dir * (thDrw * 0.7)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = col };
                space.AppendEntity(tk1); tr.AddNewlyCreatedDBObject(tk1, true); ids.Add(tk1.ObjectId);
                space.AppendEntity(tk2); tr.AddNewlyCreatedDBObject(tk2, true); ids.Add(tk2.ObjectId);
            }
            return ids;
        }

        private static List<ObjectId> StampInvertLevelLabels(
            Transaction tr, BlockTableRecord space, Point3d a, Point3d b,
            double startIlMm, double endIlMm, double slopePct, double stepM, double odDrw, double sc, short col)
        {
            var ids = new List<ObjectId>();
            double lenDrw = a.DistanceTo(b);
            double lenM = (lenDrw * MepFlowSettings.Current.DrawingToMm) / 1000.0;
            if (lenM < 0.25) return ids;

            Vector3d dir = (b - a).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double effStepM = Math.Max(1.0, stepM);
            int stations = Math.Max(1, (int)Math.Floor(lenM / effStepM));

            for (int i = 0; i <= stations; i++)
            {
                double t = stations == 0 ? 0.5 : (double)i / stations;
                if (i == 0 && stations >= 2) t = 0.08;
                if (i == stations && stations >= 2) t = 0.92;
                Point3d pt = a + dir * (lenDrw * t);
                double ilMm = startIlMm + (endIlMm - startIlMm) * t;

                var mt = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = pt - perp * (odDrw * 0.5 + 125.0 * sc),
                    TextHeight = 76.0 * sc,
                    Attachment = AttachmentPoint.TopCenter,
                    ColorIndex = 2,
                    Contents = $"IL={ilMm / 1000.0:0.00}m ({slopePct:0.#}%)"
                };
                space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                ids.Add(mt.ObjectId);
            }
            return ids;
        }

        private static List<ObjectId> DrawPipeRiserNode(
            Database db, Point3d pt, double odMm, double zFrom, double zTo, bool up, MepSystemDef sys, double sc)
        {
            var ids = new List<ObjectId>();
            double r = Math.Max(45.0, odMm * 0.5) * sc;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var cir = new Circle(pt, Vector3d.ZAxis, r) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var lbl = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = pt + new Vector3d(r + 80.0 * sc, 0, 0),
                    TextHeight = 78.0 * sc,
                    Attachment = AttachmentPoint.MiddleLeft,
                    ColorIndex = 2,
                    Contents = $"{(up ? "RISER UP" : "DROP DN")} {(zTo >= 0 ? "+" : "")}{zTo:0}"
                };
                space.AppendEntity(cir); tr.AddNewlyCreatedDBObject(cir, true); ids.Add(cir.ObjectId);
                space.AppendEntity(lbl); tr.AddNewlyCreatedDBObject(lbl, true); ids.Add(lbl.ObjectId);

                MepFlowXDataHelper.AttachBimData(
                    tr, db, cir, "RISER", sys.Name, "PIPE", MepFlowSettings.Current.PipeMaterialName, up ? "UP" : "DN",
                    odMm, Math.Max(80.0, Math.Abs(zTo - zFrom)),
                    Math.Min(zFrom, zTo), Math.Max(zFrom, zTo), 0.0, "NONE", 0.0, sys.ColorIndex);
                tr.Commit();
            }
            return ids;
        }

        private static double ToPipeBottomZ(double elevMm, PipeElevRef eRef, double odMm)
        {
            if (eRef == PipeElevRef.BOP || eRef == PipeElevRef.IL) return elevMm;
            if (eRef == PipeElevRef.TOP) return elevMm - odMm;
            return elevMm - odMm * 0.5;
        }

        private static MText CreateAlignedTag(Point3d a, Point3d b, double offset, double textH, string text, string layer, short col)
        {
            Vector3d dir = (b - a).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            Point3d mid = a + (b - a) * 0.5;
            double ang = Math.Atan2(dir.Y, dir.X);
            if (ang > Math.PI * 0.5 || ang <= -Math.PI * 0.5)
            {
                ang += Math.PI;
                perp = -perp;
            }
            return new MText
            {
                Layer = layer,
                Location = mid + perp * offset,
                Rotation = ang,
                TextHeight = textH,
                Attachment = AttachmentPoint.BottomCenter,
                ColorIndex = col,
                Contents = text
            };
        }

        private static Point3d ProjectPointOnSeg(Point3d p, Point3d a, Point3d b)
        {
            Vector3d ab = b - a;
            double l2 = ab.LengthSqrd;
            if (l2 < 1e-6) return a;
            double t = Math.Max(0.0, Math.Min(1.0, (p - a).DotProduct(ab) / l2));
            return a + ab * t;
        }

        private static void EraseIds(Database db, List<ObjectId> ids)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    if (!id.IsNull && !id.IsErased)
                        (tr.GetObject(id, OpenMode.ForWrite) as Entity)?.Erase();
                }
                tr.Commit();
            }
        }
    }
}
