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
        internal class PrevSmartSegRef
        {
            public ObjectId BlockRefId;
            public Point3d StartPt;
            public Point3d EndPt;
            public Vector3d Dir;
            public double WidthDrw;
            public SmartMepDef Def;
        }

        // =====================================================================
        // 1. رسم الصاج الذكي (MEPFLOW_DRAW_DUCT) — كل قطعة صاج أو كوع أو مسلوب كائن واحد ذكي!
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

            double curW = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctWidthMm;
            double curH = cfg.DuctShape == MepDuctShape.Round ? cfg.DuctDiaMm : cfg.DuctHeightMm;
            double curBottomZ = cfg.ComputeDuctBottomZMm();
            bool insulOn = cfg.DuctInsulEnabled;

            Point3d startPt = Point3d.Origin;
            bool pickedStart = false;
            MepTopDuctBarManager.BeginDrawingMode(sys.Prefix, curW, curH, curBottomZ, cfg.DuctShape);

            try
            {
                while (true)
                {
                    var p0Opts = new PromptPointOptions($"\n[MEP FLOW Smart Duct: {sys.Name} {curW:0}×{curH:0} | BOD {(curBottomZ >= 0 ? "+" : "")}{curBottomZ:0}] Pick start point (or click existing duct) [Takeoff]: ");
                    p0Opts.Keywords.Add("Takeoff");
                    p0Opts.Keywords.Add("TopSize");
                    PromptPointResult p0Res = ed.GetPoint(p0Opts);

                    if (p0Res.Status == PromptStatus.Keyword && p0Res.StringResult == "TopSize")
                    {
                        if (MepTopDuctBarManager.TryConsumePendingDrawChange(out PendingDrawSizeUpdate upd))
                        {
                            curW = upd.NewWidthMm;
                            curH = cfg.DuctShape == MepDuctShape.Round ? curW : upd.NewHeightMm;
                            curBottomZ = upd.NewBopMm;
                            cfg.DuctWidthMm = curW;
                            cfg.DuctHeightMm = curH;
                            if (cfg.DuctShape == MepDuctShape.Round) cfg.DuctDiaMm = curW;
                            MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, cfg.DuctShape);
                        }
                        continue;
                    }
                    if (p0Res.Status == PromptStatus.Keyword && p0Res.StringResult == "Takeoff")
                    {
                        if (!TryPickMainDuctTakeoffPoint(db, ed, out startPt, out double mainBop))
                            return;
                        curBottomZ = mainBop;
                        pickedStart = true;
                        break;
                    }
                    if (p0Res.Status == PromptStatus.OK)
                    {
                        startPt = new Point3d(p0Res.Value.X, p0Res.Value.Y, 0.0);

                        // اكتشاف تلقائي: إذا نقر المهندس على صاج ذكي قائم -> فتح خيارات (إكمال نفس المقاس / سلب / صاج تاني)!
                        if (MepFlowDuctContinueCommands.TryFindSmartDuctNearPoint(db, startPt, out ObjectId hitDuctId))
                        {
                            MepTopDuctBarManager.EndDrawingMode();
                            if (MepFlowDuctContinueCommands.HandleClickedSmartDuct(
                                doc, db, ed, hitDuctId, startPt, forcedEndIsEnd: null, allowFreeDrawChoice: true, forcedMode: null, out bool userChoseFreeDraw))
                            {
                                return;
                            }
                            if (!userChoseFreeDraw) return;
                        }
                        pickedStart = true;
                        break;
                    }
                    return;
                }
            }
            finally
            {
                if (!pickedStart)
                    MepTopDuctBarManager.EndDrawingMode();
            }

            RunSmartDuctRoutingLoop(
                doc, db, ed,
                startPt, Vector3d.XAxis, hasInitialPrev: false, initialPrevRef: null,
                curW, curH, curBottomZ, insulOn, sys, cfg.DuctShape);
        }

        internal static void RunSmartDuctRoutingLoop(
            Document doc,
            Database db,
            Editor ed,
            Point3d startPt,
            Vector3d initialDir,
            bool hasInitialPrev,
            PrevSmartSegRef initialPrevRef,
            double curW,
            double curH,
            double curBottomZ,
            bool insulOn,
            MepSystemDef sys,
            MepDuctShape activeShape)
        {
            var cfg = MepFlowSettings.Current;
            double sc = cfg.MmToDrawing;

            Point3d curPt = startPt;
            Vector3d prevDir = initialDir.Length > 1e-4 ? initialDir.GetNormal() : Vector3d.XAxis;
            bool hasPrev = hasInitialPrev;
            PrevSmartSegRef prevRef = initialPrevRef;
            var undoStack = new Stack<(List<ObjectId> Ids, Point3d PrevPt, double PrevW, double PrevH, double PrevZ, Vector3d PrevDir, bool HadPrev, PrevSmartSegRef PrevRef, double? PrevOrigLenDrw, bool PrevOrigEndFlange)>();

            MepTopDuctBarManager.BeginDrawingMode(sys.Prefix, curW, curH, curBottomZ, activeShape);
            try
            {
            while (true)
            {
                string insTxt = insulOn ? $"INSUL:{cfg.DuctInsulThickMm:0}mm" : "INSUL:OFF";
                var ppo = new PromptPointOptions(
                    $"\nNext duct point [{sys.Prefix} {curW:0}×{curH:0} | BOD {(curBottomZ >= 0 ? "+" : "")}{curBottomZ:0} | {insTxt}] or ")
                {
                    BasePoint = curPt,
                    UseBasePoint = true,
                    AllowNone = true
                };
                ppo.Keywords.Add("Size");
                ppo.Keywords.Add("BOD");
                ppo.Keywords.Add("GoUp");
                ppo.Keywords.Add("GoDown");
                ppo.Keywords.Add("EndCap");
                ppo.Keywords.Add("Insulation");
                ppo.Keywords.Add("Undo");
                ppo.Keywords.Add("TopSize");

                PromptPointResult ppr = ed.GetPoint(ppo);

                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = ppr.StringResult;
                    if (kw == "TopSize")
                    {
                        if (MepTopDuctBarManager.TryConsumePendingDrawChange(out PendingDrawSizeUpdate upd))
                        {
                            double oldW = curW, oldH = curH, oldZ = curBottomZ;
                            double targetW = upd.NewWidthMm;
                            double targetH = activeShape == MepDuctShape.Round ? targetW : upd.NewHeightMm;
                            bool sizeChanged = Math.Abs(targetW - oldW) > 0.5 || Math.Abs(targetH - oldH) > 0.5;
                            bool bodChanged = upd.BopChanged && Math.Abs(upd.NewBopMm - oldZ) > 1.0;

                            if (sizeChanged)
                            {
                                double redTargetZ = oldZ;
                                if (!bodChanged)
                                {
                                    if (upd.SectionAlign == ReducerSectionAlign.StraightTop)
                                        redTargetZ = oldZ + (oldH - targetH);
                                    else if (upd.SectionAlign == ReducerSectionAlign.Concentric)
                                        redTargetZ = oldZ + (oldH - targetH) * 0.5;
                                }

                                if (hasPrev)
                                {
                                    var redIds = DrawSmartDuctReducer(
                                        db, curPt, prevDir, oldW, oldH, targetW, targetH, oldZ, redTargetZ,
                                        upd.PlanAlign, sys, activeShape, sc, out Point3d newEndPt);
                                    undoStack.Push((redIds, curPt, oldW, oldH, oldZ, prevDir, true, prevRef, null, true));
                                    curPt = newEndPt;
                                    prevRef = null;
                                }

                                curW = targetW;
                                curH = targetH;
                                curBottomZ = redTargetZ;
                                cfg.DuctWidthMm = curW;
                                cfg.DuctHeightMm = curH;
                                if (activeShape == MepDuctShape.Round) cfg.DuctDiaMm = curW;
                                ed.WriteMessage($"\n  -> Auto-Reducer applied: {oldW:0}×{oldH:0} -> {curW:0}×{curH:0} (BOD {(curBottomZ >= 0 ? "+" : "")}{curBottomZ:0}).");
                            }

                            if (bodChanged)
                            {
                                double fromZ = curBottomZ;
                                double toZ = upd.NewBopMm;
                                bool up = toZ > fromZ;
                                if (hasPrev)
                                {
                                    var riseIds = DrawSmartRiser(
                                        db, curPt, prevDir, curW, curH, fromZ, toZ, up, isPipe: false, sys, sc, out Point3d riserExitPt);
                                    undoStack.Push((riseIds, curPt, curW, curH, fromZ, prevDir, true, prevRef, null, true));
                                    curPt = riserExitPt;
                                    prevRef = null;
                                }
                                curBottomZ = toZ;
                                cfg.DuctElevationMm = toZ;
                                cfg.DuctElevRef = DuctElevRef.BOD;
                                ed.WriteMessage($"\n  -> Auto Vertical {(up ? "RISER UP ▲" : "DROP DOWN ▼")}: BOD {(fromZ >= 0 ? "+" : "")}{fromZ:0} -> {(toZ >= 0 ? "+" : "")}{toZ:0} mm (Δ{(toZ - fromZ >= 0 ? "+" : "")}{toZ - fromZ:0} mm).");
                            }

                            MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, activeShape);
                        }
                        continue;
                    }
                    if (kw == "BOD")
                    {
                        double newBod = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter new Duct BOD level (mm)", curBottomZ, false);
                        if (Math.Abs(newBod - curBottomZ) > 1.0)
                        {
                            double oldZ = curBottomZ;
                            bool up = newBod > oldZ;
                            if (hasPrev)
                            {
                                var riseIds = DrawSmartRiser(
                                    db, curPt, prevDir, curW, curH, oldZ, newBod, up, isPipe: false, sys, sc, out Point3d riserExitPt);
                                undoStack.Push((riseIds, curPt, curW, curH, oldZ, prevDir, true, prevRef, null, true));
                                curPt = riserExitPt;
                                prevRef = null;
                            }
                            curBottomZ = newBod;
                            cfg.DuctElevationMm = newBod;
                            cfg.DuctElevRef = DuctElevRef.BOD;
                            MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, activeShape);
                            ed.WriteMessage($"\n  -> Auto Vertical {(up ? "RISER UP ▲" : "DROP DOWN ▼")}: BOD {(oldZ >= 0 ? "+" : "")}{oldZ:0} -> {(newBod >= 0 ? "+" : "")}{newBod:0} mm.");
                        }
                        continue;
                    }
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
                                var redIds = DrawSmartDuctReducer(
                                    db, curPt, prevDir, oldW, oldH, curW, curH, oldZ, curBottomZ,
                                    rdlg.PlanAlign, sys, activeShape, sc, out Point3d newEndPt);
                                undoStack.Push((redIds, curPt, oldW, oldH, oldZ, prevDir, true, prevRef, null, true));
                                curPt = newEndPt;
                                prevRef = null;
                            }

                            cfg.DuctWidthMm = curW;
                            cfg.DuctHeightMm = curH;
                            if (activeShape == MepDuctShape.Round) cfg.DuctDiaMm = curW;
                            MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, activeShape);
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
                        var riseIds = DrawSmartRiser(db, curPt, hasPrev ? prevDir : Vector3d.XAxis, curW, curH, oldZ, curBottomZ, up, isPipe: false, sys, sc, out Point3d riserExitPt);
                        undoStack.Push((riseIds, curPt, curW, curH, oldZ, prevDir, hasPrev, prevRef, null, true));
                        curPt = riserExitPt;
                        prevRef = null;
                        MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, activeShape);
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
                            if (last.PrevOrigLenDrw.HasValue && last.PrevRef != null)
                                RestoreTrimmedSmartBlock(db, last.PrevRef, last.PrevOrigLenDrw.Value, last.PrevOrigEndFlange, sc);
                            curPt = last.PrevPt;
                            curW = last.PrevW;
                            curH = last.PrevH;
                            curBottomZ = last.PrevZ;
                            prevDir = last.PrevDir;
                            hasPrev = last.HadPrev;
                            prevRef = last.PrevRef;
                            MepTopDuctBarManager.UpdateDrawingBarValues(sys.Prefix, curW, curH, curBottomZ, activeShape);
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
                double? origPrevLenForUndo = null;
                bool origPrevEndFlange = true;
                PrevSmartSegRef nextPrevRef = null;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    double wDrw = curW * sc;
                    var sm = SmacnaGaugeCalculator.Calculate(curW, curH, activeShape, cfg.DuctPressureClass, cfg.DuctMaterial);
                    string shapeCode = activeShape == MepDuctShape.Round ? "ROUND" : (activeShape == MepDuctShape.Oval ? "OVAL" : "RECT");
                    string insPosCode = insulOn ? (cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE") : "NONE";

                    // 1. بناء كوع مقوّس ذكي (Smart Elbow BlockReference) + قص دقيق للقطعة السابقة عند t1
                    Point3d segStart = curPt;
                    bool builtElbow = false;

                    if (hasPrev && prevRef != null && !prevRef.BlockRefId.IsNull && Math.Abs(prevRef.WidthDrw - wDrw) < 2.0 * sc)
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
                                double trimmedLen = prevRef.StartPt.DistanceTo(t1);

                                origPrevLenForUndo = prevRef.Def.LengthDrw;
                                origPrevEndFlange = prevRef.Def.HasEndFlange;

                                // قص البلوك الذكي السابق بدقة عند t1
                                if (tr.GetObject(prevRef.BlockRefId, OpenMode.ForWrite) is BlockReference prevBr)
                                {
                                    prevRef.Def.LengthDrw = trimmedLen;
                                    prevRef.Def.HasEndFlange = false;
                                    SmartMepBlockFactory.RebuildSmartBlock(tr, db, prevBr, prevRef.Def, prevRef.StartPt, Math.Atan2(prevDir.Y, prevDir.X), sc);
                                    prevRef.EndPt = t1;
                                }

                                // إنشاء كوع الدكت الذكي كـ BlockReference واحد!
                                bool isCcw = ((prevDir.X * dir.Y) - (prevDir.Y * dir.X)) > 0.0;
                                var elbDef = new SmartMepDef
                                {
                                    Kind = "DUCT_ELBOW",
                                    SystemName = sys.Name,
                                    Prefix = sys.Prefix,
                                    Shape = shapeCode,
                                    Material = cfg.DuctMaterial,
                                    Spec = $"GA{sm.GaugeNumber}",
                                    WidthMm = curW,
                                    HeightMm = curH,
                                    LengthDrw = rc,
                                    StartZBottomMm = curBottomZ,
                                    EndZBottomMm = curBottomZ,
                                    InsulThickMm = insulOn ? cfg.DuctInsulThickMm : 0.0,
                                    InsulPos = insPosCode,
                                    ColorIndex = sys.ColorIndex,
                                    LayerName = sys.LayerName,
                                    ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.####}:{1:0.######}:{2}", rc, turnAngle, isCcw ? 1 : 0)
                                };
                                var elbBr = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, elbDef, t1, Math.Atan2(prevDir.Y, prevDir.X), sc);
                                created.Add(elbBr.ObjectId);

                                segStart = t2;
                                builtElbow = true;
                            }
                        }
                    }

                    // 2. إنشاء قطعة الصاج الذكية الجديدة كـ BlockReference واحد (جدران + محور + فلانشات + عزل + تاج)!
                    double actualLen = segStart.DistanceTo(nextPt);
                    var segDef = new SmartMepDef
                    {
                        Kind = "DUCT",
                        SystemName = sys.Name,
                        Prefix = sys.Prefix,
                        Shape = shapeCode,
                        Material = cfg.DuctMaterial,
                        Spec = $"GA{sm.GaugeNumber}",
                        WidthMm = curW,
                        HeightMm = curH,
                        LengthDrw = actualLen,
                        StartZBottomMm = curBottomZ,
                        EndZBottomMm = curBottomZ,
                        InsulThickMm = insulOn ? cfg.DuctInsulThickMm : 0.0,
                        InsulPos = insPosCode,
                        ColorIndex = sys.ColorIndex,
                        LayerName = sys.LayerName,
                        HasStartFlange = !builtElbow,
                        HasEndFlange = true,
                        ShowTag = cfg.ShowDuctTag,
                        ShowElev = cfg.ShowDuctElevOnTag
                    };

                    var segBr = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, segDef, segStart, Math.Atan2(dir.Y, dir.X), sc);
                    created.Add(segBr.ObjectId);

                    nextPrevRef = new PrevSmartSegRef
                    {
                        BlockRefId = segBr.ObjectId,
                        StartPt = segStart,
                        EndPt = nextPt,
                        Dir = dir,
                        WidthDrw = wDrw,
                        Def = segDef
                    };

                    tr.Commit();
                }

                undoStack.Push((created, curPt, curW, curH, curBottomZ, prevDir, hasPrev, prevRef, origPrevLenForUndo, origPrevEndFlange));
                curPt = nextPt;
                prevDir = dir;
                hasPrev = true;
                prevRef = nextPrevRef;
            }
            }
            finally
            {
                MepTopDuctBarManager.EndDrawingMode();
            }
        }

        // =====================================================================
        // 2. رسم الوصلة المرنة الذكية (MEPFLOW_DRAW_FLEX — Single Smart BlockReference)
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

            PromptPointResult p1 = ed.GetPoint($"\n[Smart Flexible Duct Ø{diaMm:0}] Pick branch / collar start point: ");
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
            if (len < 60.0 * sc) return;

            double botZ = cfg.ComputeDuctBottomZMm();
            var flexDef = new SmartMepDef
            {
                Kind = "FLEX",
                SystemName = cfg.GetActiveDuctSystem().Name,
                Prefix = "FLX",
                Shape = "ROUND",
                Material = "Insulated Flex",
                Spec = $"Ø{diaMm:0}",
                WidthMm = diaMm,
                HeightMm = diaMm,
                LengthDrw = len,
                StartZBottomMm = botZ,
                EndZBottomMm = botZ,
                InsulThickMm = 25.0,
                InsulPos = "OUTSIDE",
                ColorIndex = 4,
                LayerName = MepFlowXDataHelper.LayerFlexDuct
            };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                SmartMepBlockFactory.CreateSmartBlock(tr, db, space, flexDef, a, Math.Atan2(b.Y - a.Y, b.X - a.X), sc);
                tr.Commit();
            }
            ed.WriteMessage($"\n[Smart Flex Duct] Drawn Ø{diaMm:0} mm ({len * cfg.DrawingToMm / 1000.0:0.00} m) — auto-stretches when you drag the diffuser!");
        }

        // =====================================================================
        // 3. إضافة العزل للصاج الذكي المرسوم مسبقاً (MEPFLOW_ADD_DUCT_INSUL)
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

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId oid in psr.Value.GetObjectIds())
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (tr.GetObject(oid, OpenMode.ForWrite) is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef def)
                        && (def.Kind == "DUCT" || def.Kind == "DUCT_ELBOW"))
                    {
                        def.InsulThickMm = cfg.DuctInsulThickMm;
                        def.InsulPos = cfg.DuctInsulPosition == DuctInsulPos.Outside ? "OUTSIDE" : "INSIDE";
                        SmartMepBlockFactory.RebuildSmartBlock(tr, db, br, def, br.Position, br.Rotation, sc);
                        count++;
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n[MEP FLOW Insulation] Applied {cfg.DuctInsulThickMm:0}mm ({cfg.DuctInsulPosition}) insulation to {count} smart duct(s).");
        }

        // =====================================================================
        // 4. رسم المواسير الذكية بكيعان مقوسة ومسالبي أقطار وميول حية (MEPFLOW_DRAW_PIPE)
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

            double curSlopePct = isSloped ? cfg.DrainageSlopePct : 0.0;
            MepTopDuctBarManager.BeginPipeDrawingMode(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);

            try
            {
            Point3d curPt = Point3d.Origin;
            while (true)
            {
                string slopeInfo = isSloped ? $"SLOPE {curSlopePct:0.##}% | Start IL={curElevMm / 1000.0:0.00}m" : $"{activeRef} {(curElevMm >= 0 ? "+" : "")}{curElevMm:0}";
                var p0Opts = new PromptPointOptions($"\n[MEP FLOW Smart Pipe: {sys.Name} Ø{curDn:0} | {slopeInfo}] Pick start point or [Takeoff]: ");
                p0Opts.Keywords.Add("Takeoff");
                p0Opts.Keywords.Add("TopPipeSize");
                PromptPointResult p0 = ed.GetPoint(p0Opts);

                if (p0.Status == PromptStatus.Keyword && p0.StringResult == "TopPipeSize")
                {
                    if (MepTopDuctBarManager.TryConsumePendingPipeDrawChange(out PendingPipeDrawUpdate pu))
                    {
                        curDn = pu.NewDnMm;
                        cfg.PipeNominalMm = curDn;
                        curOd = cfg.GetActivePipeOuterDiaMm();
                        if (pu.ElevChanged) curElevMm = pu.NewElevMm;
                        if (pu.SlopeChanged)
                        {
                            curSlopePct = pu.NewSlopePct;
                            isSloped = curSlopePct > 0.01;
                            if (isSloped) { cfg.DrainageSlopePct = curSlopePct; activeRef = PipeElevRef.IL; }
                        }
                        MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
                    }
                    continue;
                }
                if (p0.Status == PromptStatus.Keyword && p0.StringResult == "Takeoff")
                {
                    if (!TryPickMainPipeTakeoffPoint(db, ed, out curPt, out double mainElevMm))
                        return;
                    if (!isSloped) curElevMm = mainElevMm;
                    MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
                    break;
                }
                if (p0.Status == PromptStatus.OK)
                {
                    curPt = new Point3d(p0.Value.X, p0.Value.Y, 0.0);
                    break;
                }
                return;
            }

            Vector3d prevDir = Vector3d.XAxis;
            bool hasPrev = false;
            PrevSmartSegRef prevPipe = null;
            var undoStack = new Stack<(List<ObjectId> Ids, Point3d PrevPt, double PrevDn, double PrevElev, Vector3d PrevDir, bool HadPrev, PrevSmartSegRef PrevPipe, double? PrevOrigLen)>();

            while (true)
            {
                string elTxt = isSloped ? $"IL {curElevMm / 1000.0:0.00}m ({curSlopePct:0.##}%)" : $"{activeRef} {(curElevMm >= 0 ? "+" : "")}{curElevMm:0}";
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
                ppo.Keywords.Add("TopPipeSize");

                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Keyword)
                {
                    string kw = ppr.StringResult;
                    if (kw == "TopPipeSize")
                    {
                        if (MepTopDuctBarManager.TryConsumePendingPipeDrawChange(out PendingPipeDrawUpdate pu))
                        {
                            double oldDn = curDn, oldOd = curOd;
                            double targetDn = pu.NewDnMm;
                            cfg.PipeNominalMm = targetDn;
                            double targetOd = cfg.GetActivePipeOuterDiaMm();

                            if (pu.ElevChanged) curElevMm = pu.NewElevMm;
                            if (pu.SlopeChanged)
                            {
                                curSlopePct = pu.NewSlopePct;
                                isSloped = curSlopePct > 0.01;
                                if (isSloped) { cfg.DrainageSlopePct = curSlopePct; activeRef = PipeElevRef.IL; }
                            }

                            if (hasPrev && Math.Abs(oldOd - targetOd) > 1.0)
                            {
                                var redIds = DrawSmartPipeReducer(db, curPt, prevDir, oldOd, targetOd, ToPipeBottomZ(curElevMm, activeRef, targetOd), sys, cfg.PipeDoubleLine, sc, out Point3d redEndPt);
                                undoStack.Push((redIds, curPt, oldDn, curElevMm, prevDir, true, prevPipe, null));
                                curPt = redEndPt;
                                prevPipe = null;
                                ed.WriteMessage($"\n  -> Auto Pipe Reducer applied: DN{oldDn:0} -> DN{targetDn:0} (OD {targetOd:0}mm).");
                            }

                            curDn = targetDn;
                            curOd = targetOd;
                            MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
                        }
                        continue;
                    }
                    if (kw == "Size")
                    {
                        double oldDn = curDn, oldOd = curOd;
                        curDn = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter new pipe nominal diameter DN (mm)", curDn, true);
                        cfg.PipeNominalMm = curDn;
                        curOd = cfg.GetActivePipeOuterDiaMm();

                        if (hasPrev && Math.Abs(oldOd - curOd) > 1.0)
                        {
                            var redIds = DrawSmartPipeReducer(db, curPt, prevDir, oldOd, curOd, ToPipeBottomZ(curElevMm, activeRef, curOd), sys, cfg.PipeDoubleLine, sc, out Point3d redEndPt);
                            undoStack.Push((redIds, curPt, oldDn, curElevMm, prevDir, true, prevPipe, null));
                            curPt = redEndPt;
                            prevPipe = null;
                        }
                        MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
                        continue;
                    }
                    if (kw == "GoUp" || kw == "GoDown")
                    {
                        bool up = kw == "GoUp";
                        double dz = DuctRoutingCommand.PromptDoubleValue(ed, up ? "\nRise height ΔZ (mm)" : "\nDrop height ΔZ (mm)", 600.0, true);
                        double oldEl = curElevMm;
                        curElevMm = up ? (curElevMm + dz) : (curElevMm - dz);
                        var rIds = DrawSmartRiser(db, curPt, hasPrev ? prevDir : Vector3d.XAxis, curOd, curOd, oldEl, curElevMm, up, isPipe: true, sys, sc, out _);
                        undoStack.Push((rIds, curPt, curDn, oldEl, prevDir, hasPrev, prevPipe, null));
                        prevPipe = null;
                        MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
                        continue;
                    }
                    if (kw == "EndCap")
                    {
                        if (hasPrev) DrawPipeEndCap(db, curPt, prevDir, curOd * sc, sys, cfg.PipeDoubleLine, sc);
                        break;
                    }
                    if (kw == "Undo")
                    {
                        if (undoStack.Count > 0)
                        {
                            var last = undoStack.Pop();
                            EraseIds(db, last.Ids);
                            if (last.PrevOrigLen.HasValue && last.PrevPipe != null)
                                RestoreTrimmedSmartBlock(db, last.PrevPipe, last.PrevOrigLen.Value, false, sc);
                            curPt = last.PrevPt;
                            curDn = last.PrevDn;
                            curOd = PipeCatalog.GetOuterDiameter(cfg.ResolvePipeMaterialEnum(), curDn);
                            curElevMm = last.PrevElev;
                            prevDir = last.PrevDir;
                            hasPrev = last.HadPrev;
                            prevPipe = last.PrevPipe;
                            MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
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
                double deltaZMm = isSloped ? (lenM * curSlopePct * 10.0) * (cfg.StartAtHighEnd ? -1.0 : 1.0) : 0.0;
                double endElevMm = curElevMm + deltaZMm;
                double startBotZ = ToPipeBottomZ(curElevMm, activeRef, curOd);
                double endBotZ = ToPipeBottomZ(endElevMm, activeRef, curOd);

                var created = new List<ObjectId>();
                double? origPrevLen = null;
                PrevSmartSegRef nextPrevPipe = null;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    double odDrw = curOd * sc;
                    Point3d segStart = curPt;

                    if (hasPrev && prevPipe != null && !prevPipe.BlockRefId.IsNull && Math.Abs(prevPipe.WidthDrw - odDrw) < 2.0 * sc)
                    {
                        double dot = Math.Max(-1.0, Math.Min(1.0, prevDir.DotProduct(dir)));
                        double turnAngle = Math.Acos(dot);
                        if (turnAngle > (2.0 * Math.PI / 180.0) && turnAngle < (165.0 * Math.PI / 180.0))
                        {
                            double halfTan = Math.Tan(turnAngle * 0.5);
                            double prevAvail = prevPipe.StartPt.DistanceTo(curPt);
                            double maxTan = Math.Min(prevAvail, lenDrw) - (5.0 * sc);
                            double factor = cfg.PipeCategory == "Drainage" ? 2.0 : 1.5;
                            double rc = Math.Max(odDrw * factor, 40.0 * sc);
                            if (halfTan > 1e-5 && rc * halfTan > maxTan) rc = maxTan / halfTan;

                            if (rc >= Math.Max(odDrw * 0.72, 18.0 * sc) && maxTan > 5.0 * sc)
                            {
                                double tanDist = rc * halfTan;
                                Point3d t1 = curPt - prevDir * tanDist;
                                Point3d t2 = curPt + dir * tanDist;
                                origPrevLen = prevPipe.Def.LengthDrw;

                                if (tr.GetObject(prevPipe.BlockRefId, OpenMode.ForWrite) is BlockReference pBr)
                                {
                                    prevPipe.Def.LengthDrw = prevPipe.StartPt.DistanceTo(t1);
                                    SmartMepBlockFactory.RebuildSmartBlock(tr, db, pBr, prevPipe.Def, prevPipe.StartPt, Math.Atan2(prevDir.Y, prevDir.X), sc);
                                    prevPipe.EndPt = t1;
                                }

                                bool isCcw = ((prevDir.X * dir.Y) - (prevDir.Y * dir.X)) > 0.0;
                                var pElbDef = new SmartMepDef
                                {
                                    Kind = "PIPE_ELBOW",
                                    SystemName = sys.Name,
                                    Prefix = sys.Prefix,
                                    Shape = "PIPE",
                                    Material = cfg.PipeMaterialName,
                                    Spec = $"DN{curDn:0} {cfg.PipeSchedule}",
                                    WidthMm = curOd,
                                    HeightMm = curOd,
                                    LengthDrw = rc,
                                    StartZBottomMm = startBotZ,
                                    EndZBottomMm = startBotZ,
                                    SlopePct = isSloped ? cfg.DrainageSlopePct : 0.0,
                                    ColorIndex = sys.ColorIndex,
                                    LayerName = sys.LayerName,
                                    PipeDoubleLine = cfg.PipeDoubleLine,
                                    ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.####}:{1:0.######}:{2}", rc, turnAngle, isCcw ? 1 : 0)
                                };
                                var pElbBr = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, pElbDef, t1, Math.Atan2(prevDir.Y, prevDir.X), sc);
                                created.Add(pElbBr.ObjectId);
                                segStart = t2;
                            }
                        }
                    }

                    double actualLen = segStart.DistanceTo(nextPt);
                    var pipeDef = new SmartMepDef
                    {
                        Kind = "PIPE",
                        SystemName = sys.Name,
                        Prefix = sys.Prefix,
                        Shape = "PIPE",
                        Material = cfg.PipeMaterialName,
                        Spec = $"DN{curDn:0} {cfg.PipeSchedule}",
                        WidthMm = curOd,
                        HeightMm = curOd,
                        LengthDrw = actualLen,
                        StartZBottomMm = startBotZ,
                        EndZBottomMm = endBotZ,
                        SlopePct = isSloped ? cfg.DrainageSlopePct : 0.0,
                        ColorIndex = sys.ColorIndex,
                        LayerName = sys.LayerName,
                        ShowTag = cfg.ShowPipeTag,
                        ShowElev = cfg.ShowPipeElevOnTag,
                        PipeDoubleLine = cfg.PipeDoubleLine,
                        IsSloped = isSloped,
                        ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}", curDn, cfg.InvertLabelStepM, curElevMm, endElevMm, (int)activeRef)
                    };

                    var pipeBr = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, pipeDef, segStart, Math.Atan2(dir.Y, dir.X), sc);
                    created.Add(pipeBr.ObjectId);

                    nextPrevPipe = new PrevSmartSegRef
                    {
                        BlockRefId = pipeBr.ObjectId,
                        StartPt = segStart,
                        EndPt = nextPt,
                        Dir = dir,
                        WidthDrw = odDrw,
                        Def = pipeDef
                    };
                    tr.Commit();
                }

                undoStack.Push((created, curPt, curDn, curElevMm, prevDir, hasPrev, prevPipe, origPrevLen));
                curPt = nextPt;
                curElevMm = endElevMm;
                prevDir = dir;
                hasPrev = true;
                prevPipe = nextPrevPipe;
                MepTopDuctBarManager.UpdatePipeDrawingBarValues(sys.Prefix, cfg.PipeMaterialName, curDn, curOd, curElevMm, activeRef, curSlopePct);
            }
            }
            finally
            {
                MepTopDuctBarManager.EndPipeDrawingMode();
            }
        }

        // =====================================================================
        // 5. تطبيق الميول على مواسير الصرف الذكية (MEPFLOW_APPLY_SLOPE)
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

            PromptSelectionResult psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect pipe(s) to apply drainage slope & invert levels: " });
            if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;

            PromptPointResult pStart = ed.GetPoint($"\nPick reference start point ({(cfg.StartAtHighEnd ? "HIGH END" : "LOW END")}, Start IL = {cfg.StartInvertLevelMm / 1000.0:0.00} m): ");
            if (pStart.Status != PromptStatus.OK) return;
            Point3d refPt = new Point3d(pStart.Value.X, pStart.Value.Y, 0.0);

            int updated = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var pipes = new List<(BlockReference Br, SmartMepDef Def, Point3d S, Point3d E)>();
                foreach (ObjectId oid in psr.Value.GetObjectIds())
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (tr.GetObject(oid, OpenMode.ForWrite) is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef def) && def.IsStraightPipe)
                        pipes.Add((br, def, def.GetWorldStart(br), def.GetWorldEnd(br)));
                }

                pipes = pipes.OrderBy(p => Math.Min(p.S.DistanceTo(refPt), p.E.DistanceTo(refPt))).ToList();
                double curIlMm = cfg.StartInvertLevelMm;
                double dirSign = cfg.StartAtHighEnd ? -1.0 : 1.0;

                foreach (var p in pipes)
                {
                    double lenM = (p.Def.LengthDrw * cfg.DrawingToMm) / 1000.0;
                    double endIlMm = curIlMm + dirSign * (lenM * cfg.DrainageSlopePct * 10.0);
                    p.Def.TryParsePipeExtra(out double dnMm, out _, out _, out _, out _);

                    p.Def.StartZBottomMm = curIlMm;
                    p.Def.EndZBottomMm = endIlMm;
                    p.Def.SlopePct = cfg.DrainageSlopePct;
                    p.Def.IsSloped = true;
                    p.Def.ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}", dnMm, cfg.InvertLabelStepM, curIlMm, endIlMm, (int)PipeElevRef.IL);

                    SmartMepBlockFactory.RebuildSmartBlock(tr, db, p.Br, p.Def, p.Br.Position, p.Br.Rotation, sc);
                    curIlMm = endIlMm;
                    updated++;
                }
                tr.Commit();
            }

            ed.WriteMessage($"\n[Drainage Slope] Applied {cfg.DrainageSlopePct:0.##}% slope & Invert Level labels to {updated} smart pipe(s).");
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
            double sc = MepFlowSettings.Current.MmToDrawing;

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
                    else if (ent is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef def) && def.IsStraightPipe && def.IsSloped)
                    {
                        def.IsSloped = false;
                        SmartMepBlockFactory.RebuildSmartBlock(tr, db, br, def, br.Position, br.Rotation, sc);
                        removed++;
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n[Drainage Slope] Cleared Invert Level (IL) labels on {removed} item(s).");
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
            peo.AddAllowedClass(typeof(BlockReference), true);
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
                    double armZ = pipeCopMm + dlg.RiserNippleMm;
                    var armDef = new SmartMepDef
                    {
                        Kind = "PIPE",
                        SystemName = "Fire Fighting (Armover)",
                        Prefix = "FF",
                        Shape = "PIPE",
                        Material = "Black Steel",
                        Spec = $"DN{dlg.DropDnMm:0}",
                        WidthMm = dropOd,
                        HeightMm = dropOd,
                        LengthDrw = pipePt.DistanceTo(spkPt),
                        StartZBottomMm = armZ - dropOd * 0.5,
                        EndZBottomMm = armZ - dropOd * 0.5,
                        ColorIndex = 1,
                        LayerName = PipeCatalog.SteelFireLayer,
                        PipeDoubleLine = false,
                        ShowTag = false
                    };
                    SmartMepBlockFactory.CreateSmartBlock(tr, db, space, armDef, pipePt, Math.Atan2(spkPt.Y - pipePt.Y, spkPt.X - pipePt.X), sc);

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
                        if (string.Equals(eb.SystemName, seedBim.SystemName, StringComparison.OrdinalIgnoreCase))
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
            ed.WriteMessage($"\n[Select Similar] Selected {matched.Count} smart entity(ies).");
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
            ed.WriteMessage($"\n[Select Network] Selected {visited.Count} connected network entity(ies)!");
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
        // 10. وضع البلوكات والاكسسوارات الذكية (Free أو Place on Smart Duct / Pipe)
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
            Point3d hostAxisPt = Point3d.Origin;
            Vector3d hostDir = Vector3d.XAxis;
            Vector3d outwardNormal = Vector3d.YAxis;
            double rotRad = 0.0;
            double hostElevZ = cfg.ComputeDuctBottomZMm();
            double hostWidthMm = cfg.DuctWidthMm;
            double hostHeightMm = cfg.DuctHeightMm;
            bool isSideGrilleCode = code == "LSG" || code == "SAG" || code == "RAG" || code == "EAG" || code == "SMG";
            bool hasHostDuct = false;

            if (snapToHost)
            {
                var peo = new PromptEntityOptions($"\nPick Smart Duct or Pipe to place [{code}] directly on it: ");
                peo.AddAllowedClass(typeof(BlockReference), true);
                peo.AddAllowedClass(typeof(AcadLine), true);
                peo.AddAllowedClass(typeof(DbPolyline), true);
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;

                Point3d rawPick = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                insertPt = rawPick;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (MepFlowXDataHelper.TryReadBimData(tr, db, per.ObjectId, out MepBimElementData hm))
                    {
                        hasHostDuct = true;
                        hostAxisPt = ProjectPointOnSeg(rawPick, hm.StartPt, hm.EndPt);
                        hostDir = (hm.EndPt - hm.StartPt).GetNormal();
                        rotRad = Math.Atan2(hostDir.Y, hostDir.X);
                        hostElevZ = hm.StartZBottomMm;
                        if (hm.WidthMm > 20.0) hostWidthMm = hm.WidthMm;
                        if (hm.HeightMm > 20.0) hostHeightMm = hm.HeightMm;

                        if (isSideGrilleCode)
                        {
                            // تركيب الجريلة على الجدار الجانبي للصاج في الجهة التي نقر عليها المهندس!
                            Vector3d perp = DuctGeometryBuilder.Perp2D(hostDir);
                            double sideDot = (rawPick - hostAxisPt).DotProduct(perp);
                            bool negSide = sideDot < 0.0;
                            outwardNormal = negSide ? -perp : perp;
                            insertPt = hostAxisPt + outwardNormal * (hostWidthMm * 0.5 * sc);
                            rotRad = negSide ? (rotRad + Math.PI) : rotRad;
                        }
                        else
                        {
                            insertPt = hostAxisPt;
                        }
                    }
                    else if (DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out MainDuctMetadata dm))
                    {
                        hasHostDuct = true;
                        hostAxisPt = ProjectPointOnSeg(rawPick, dm.AxisStart, dm.AxisEnd);
                        hostDir = (dm.AxisEnd - dm.AxisStart).GetNormal();
                        rotRad = Math.Atan2(hostDir.Y, hostDir.X);
                        hostElevZ = dm.Bop;
                        if (dm.Width > 20.0) hostWidthMm = dm.Width;
                        if (dm.Height > 20.0) hostHeightMm = dm.Height;
                        insertPt = hostAxisPt;
                    }
                    tr.Commit();
                }
            }
            else
            {
                PromptPointResult ppr = ed.GetPoint($"\nPick placement point for [{code} — {cfg.SelectedBlockTag}]: ");
                if (ppr.Status != PromptStatus.OK) return;
                insertPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
                hostAxisPt = insertPt;
            }

            TerminalsAndEquipBuilder.EnsureLayersExist(db);
            PipeAccessoriesBuilder.EnsureLayersExist(db);

            double boxW = cfg.SelectedBlockSizeMm;
            double boxH = 250.0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, DamperGeometryBuilder.VcdLayer, 3);
                MepFlowXDataHelper.EnsureLayer(tr, db, DamperGeometryBuilder.FireDamperLayer, 1);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                string layer = TerminalsAndEquipBuilder.GrilleLayer;
                short col = 5;
                bool isDamper = false;
                DamperType dmpType = DamperType.VCD;

                Func<List<Entity>> builder;
                if (code == "SCD" || code == "RCD" || code == "ECD")
                {
                    CeilingDiffuserType dt = code == "RCD" ? CeilingDiffuserType.RCD : (code == "ECD" ? CeilingDiffuserType.ECD : CeilingDiffuserType.SCD);
                    builder = () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(dt, cfg.SelectedBlockSizeMm, cfg.SelectedBlockNeckMm, false);
                    layer = TerminalsAndEquipBuilder.GrilleLayer;
                    col = code == "RCD" ? (short)3 : (code == "ECD" ? (short)2 : (short)5);
                }
                else if (code == "LSG" || code == "SAG" || code == "RAG" || code == "EAG" || code == "SMG")
                {
                    SideGrilleType gt = code == "LSG" ? SideGrilleType.LSG
                        : (code == "RAG" ? SideGrilleType.RAG
                        : (code == "EAG" ? SideGrilleType.EAG
                        : (code == "SMG" ? SideGrilleType.SMG : SideGrilleType.SAG)));
                    builder = () => RealisticHvacBlocksBuilder.BuildRealisticSideGrilleLocal(gt, cfg.SelectedBlockSizeMm, false);
                    layer = TerminalsAndEquipBuilder.GrilleLayer;
                    col = code == "LSG" ? (short)4 : (code == "SMG" ? (short)1 : (short)5);
                    boxW = cfg.SelectedBlockSizeMm;
                    boxH = cfg.SelectedBlockNeckMm;
                    if (code == "LSG")
                    {
                        double targetLowBod = cfg.SelectedBlockLowBodMm;
                        // إذا كان الصاج الحامل عالياً عن منسوب الجريلة المنخفضة، نرسم نازل رأسي تلقائياً إلى ليفل الجريلة!
                        if (hasHostDuct && hostElevZ > targetLowBod + 250.0)
                        {
                            var activeSys = cfg.GetActiveDuctSystem();
                            var dropDef = new SmartMepDef
                            {
                                Kind = "RISER",
                                SystemName = activeSys.Name,
                                Prefix = activeSys.Prefix,
                                Shape = "RECT",
                                Material = cfg.DuctMaterial,
                                Spec = "DN",
                                WidthMm = Math.Min(hostWidthMm, Math.Max(200.0, boxW)),
                                HeightMm = Math.Max(150.0, boxH),
                                LengthDrw = Math.Max(200.0, Math.Min(hostWidthMm * 0.65, 350.0)) * sc,
                                StartZBottomMm = hostElevZ,
                                EndZBottomMm = targetLowBod,
                                ColorIndex = activeSys.ColorIndex,
                                LayerName = activeSys.LayerName
                            };
                            SmartMepBlockFactory.CreateSmartBlock(tr, db, space, dropDef, hostAxisPt, Math.Atan2(hostDir.Y, hostDir.X), sc);
                        }
                        if (!hasHostDuct || hostElevZ > targetLowBod + 250.0)
                            hostElevZ = targetLowBod;
                    }
                }
                else if (code == "VCD" || code == "FD" || code == "FSD")
                {
                    isDamper = true;
                    dmpType = code == "FD" ? DamperType.FD : (code == "FSD" ? DamperType.FSD : DamperType.VCD);
                    // إذا وُضع الدامبر حراً أو أدخل المهندس مقاساً مخصصاً في Width/Size نلتزم بالمقاس المدخل بالضبط
                    bool userTypedCustomSize = cfg.SelectedBlockSizeMm >= 50.0 && Math.Abs(cfg.SelectedBlockSizeMm - 400.0) > 0.5;
                    double damperW = (!hasHostDuct || userTypedCustomSize)
                        ? Math.Max(50.0, cfg.SelectedBlockSizeMm)
                        : hostWidthMm;
                    double damperH = (!hasHostDuct || userTypedCustomSize)
                        ? Math.Max(50.0, cfg.SelectedBlockNeckMm)
                        : hostHeightMm;
                    double capturedDamperW = damperW;
                    builder = () => DamperGeometryBuilder.BuildLocalGeometry(dmpType, capturedDamperW, false);
                    layer = code == "VCD" ? DamperGeometryBuilder.VcdLayer : DamperGeometryBuilder.FireDamperLayer;
                    col = code == "VCD" ? (short)3 : (short)1;
                    boxW = damperW;
                    boxH = damperH;
                }
                else if (code == "AHU" || code == "FCU" || code == "FAHU")
                {
                    AirUnitType ut = code == "FCU" ? AirUnitType.FCU : (code == "FAHU" ? AirUnitType.FAHU : AirUnitType.AHU);
                    double len = code == "FCU" ? 1100.0 : 2400.0;
                    double wid = code == "FCU" ? 700.0 : 1450.0;
                    builder = code == "FCU"
                        ? (Func<List<Entity>>)(() => TerminalsAndEquipBuilder.BuildAirUnitLocal(ut, len, wid, false))
                        : (() => RealisticHvacBlocksBuilder.BuildRealisticFahuLocal(len, wid, Math.Min(wid * 0.65, 900.0), 150.0, false));
                    layer = TerminalsAndEquipBuilder.HvacEquipLayer;
                    col = 5;
                    boxW = wid;
                }
                else if (code == "PF")
                {
                    builder = () => RealisticHvacBlocksBuilder.BuildRealisticPressurizationFanLocal(1650.0, 1250.0, 800.0, 150.0, false);
                    layer = TerminalsAndEquipBuilder.HvacEquipLayer;
                    col = 5;
                    boxW = 1250.0;
                }
                else if (code == "SEF" || code == "JET")
                {
                    SmokeFanType ft = code == "JET" ? SmokeFanType.JET : SmokeFanType.SEF;
                    builder = code == "JET"
                        ? (Func<List<Entity>>)(() => TerminalsAndEquipBuilder.BuildSmokeFanLocal(ft, 1200.0, 900.0, false))
                        : (() => RealisticHvacBlocksBuilder.BuildRealisticSmokeExtractFanLocal(1550.0, 1200.0, 800.0, 150.0, false));
                    layer = TerminalsAndEquipBuilder.SmokeEquipLayer;
                    col = 1;
                    boxW = 1200.0;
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

                string blkName = (code == "VCD" || code == "FD" || code == "FSD" || code == "SAG" || code == "SMG" || code == "RAG" || code == "EAG" || code == "LSG" || code == "SEF" || code == "PF" || code == "FAHU" || code == "AHU") ? $"MEPFLOW_BLK_REAL_{code}_{boxW:0}" : $"MEPFLOW_BLK_{code}_{boxW:0}";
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

                if (isDamper)
                    AccessoryXDataHelper.AttachDamperMetadata(tr, db, br, dmpType, boxW, boxH, hostElevZ);

                if (isSideGrilleCode)
                {
                    double tagAngle = Math.Atan2(hostDir.Y, hostDir.X);
                    if (tagAngle > Math.PI * 0.5 || tagAngle <= -Math.PI * 0.5) tagAngle += Math.PI;
                    Point3d tagLoc = insertPt + outwardNormal * (320.0 * sc);
                    string titlePrefix = string.IsNullOrWhiteSpace(cfg.SelectedBlockTag) ? code : cfg.SelectedBlockTag;
                    string sizeTag = code == "LSG"
                        ? $"{titlePrefix} {boxW:0}×{boxH:0}\\PBOD {(hostElevZ >= 0 ? "+" : "")}{hostElevZ:0} mm (LOW)"
                        : $"{titlePrefix} {boxW:0}×{boxH:0}";
                    var mt = new MText
                    {
                        Layer = DuctGeometryBuilder.TagLayer,
                        Location = tagLoc,
                        Rotation = tagAngle,
                        TextHeight = 90.0 * sc,
                        Attachment = AttachmentPoint.MiddleCenter,
                        ColorIndex = col,
                        Contents = sizeTag
                    };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                }
                else if (!string.IsNullOrWhiteSpace(cfg.SelectedBlockTag))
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

            ed.WriteMessage($"\n[Smart MEP Block] Placed [{code}] {boxW:0}×{boxH:0} mm ({cfg.SelectedBlockTag}) — hover/click directly to Slide, Move, or Rotate 90°!");
        }

        // =====================================================================
        // دوال مساعدة لبناء المساليب والصواعد الذكية
        // =====================================================================
        internal static List<ObjectId> DrawSmartDuctReducer(
            Database db, Point3d startPt, Vector3d dir,
            double oldW, double oldH, double newW, double newH, double oldZ, double newZ,
            ReducerPlanAlign align, MepSystemDef sys, MepDuctShape shape, double sc, out Point3d endPt)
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
            endPt = startPt + dir * redLen + perp * centerShift;

            var redDef = new SmartMepDef
            {
                Kind = "DUCT_REDUCER",
                SystemName = sys.Name,
                Prefix = sys.Prefix,
                Shape = shape == MepDuctShape.Round ? "ROUND" : "RECT",
                Material = MepFlowSettings.Current.DuctMaterial,
                Spec = "REDUCER",
                WidthMm = Math.Max(oldW, newW),
                HeightMm = Math.Max(oldH, newH),
                LengthDrw = redLen,
                StartZBottomMm = oldZ,
                EndZBottomMm = newZ,
                ColorIndex = sys.ColorIndex,
                LayerName = sys.LayerName,
                ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.##}:{1:0.##}:{2:0.##}:{3:0.##}:{4}", oldW, oldH, newW, newH, (int)align)
            };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var br = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, redDef, startPt, Math.Atan2(dir.Y, dir.X), sc);
                ids.Add(br.ObjectId);
                tr.Commit();
            }
            return ids;
        }

        private static List<ObjectId> DrawSmartPipeReducer(
            Database db, Point3d startPt, Vector3d dir, double oldOdMm, double newOdMm, double botZMm,
            MepSystemDef sys, bool isDoubleLine, double sc, out Point3d endPt)
        {
            var ids = new List<ObjectId>();
            double redLen = Math.Max(Math.Max(oldOdMm, newOdMm) * 1.6 * sc, 120.0 * sc);
            endPt = startPt + dir * redLen;

            var redDef = new SmartMepDef
            {
                Kind = "PIPE_REDUCER",
                SystemName = sys.Name,
                Prefix = sys.Prefix,
                Shape = "PIPE",
                Material = MepFlowSettings.Current.PipeMaterialName,
                Spec = "REDUCER",
                WidthMm = Math.Max(oldOdMm, newOdMm),
                HeightMm = Math.Max(oldOdMm, newOdMm),
                LengthDrw = redLen,
                StartZBottomMm = botZMm,
                EndZBottomMm = botZMm,
                ColorIndex = sys.ColorIndex,
                LayerName = sys.LayerName,
                PipeDoubleLine = isDoubleLine,
                ExtraData = string.Format(CultureInfo.InvariantCulture, "{0:0.##}:{1:0.##}", oldOdMm, newOdMm)
            };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var br = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, redDef, startPt, Math.Atan2(dir.Y, dir.X), sc);
                ids.Add(br.ObjectId);
                tr.Commit();
            }
            return ids;
        }

        internal static List<ObjectId> DrawSmartRiser(
            Database db, Point3d pt, Vector3d dir, double wMm, double hMm, double zFrom, double zTo,
            bool up, bool isPipe, MepSystemDef sys, double sc, out Point3d exitPt)
        {
            var ids = new List<ObjectId>();
            Vector3d uDir = dir.Length > 1e-4 ? dir.GetNormal() : Vector3d.XAxis;
            double boxLenDrw = isPipe ? 0.0 : Math.Max(220.0, Math.Min(wMm * 0.75, 450.0)) * sc;
            exitPt = pt + uDir * boxLenDrw;

            var rDef = new SmartMepDef
            {
                Kind = "RISER",
                SystemName = sys.Name,
                Prefix = sys.Prefix,
                Shape = isPipe ? "PIPE" : "RECT",
                Material = isPipe ? MepFlowSettings.Current.PipeMaterialName : MepFlowSettings.Current.DuctMaterial,
                Spec = up ? "UP" : "DN",
                WidthMm = wMm,
                HeightMm = Math.Max(100.0, hMm),
                LengthDrw = boxLenDrw,
                StartZBottomMm = zFrom,
                EndZBottomMm = zTo,
                ColorIndex = sys.ColorIndex,
                LayerName = sys.LayerName
            };
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var br = SmartMepBlockFactory.CreateSmartBlock(tr, db, space, rDef, pt, Math.Atan2(uDir.Y, uDir.X), sc);
                ids.Add(br.ObjectId);
                tr.Commit();
            }
            return ids;
        }

        private static void RestoreTrimmedSmartBlock(Database db, PrevSmartSegRef prev, double origLenDrw, bool origEndFlange, double sc)
        {
            if (prev == null || prev.BlockRefId.IsNull || prev.BlockRefId.IsErased) return;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (tr.GetObject(prev.BlockRefId, OpenMode.ForWrite) is BlockReference br)
                {
                    prev.Def.LengthDrw = origLenDrw;
                    prev.Def.HasEndFlange = origEndFlange;
                    SmartMepBlockFactory.RebuildSmartBlock(tr, db, br, prev.Def, prev.StartPt, Math.Atan2(prev.Dir.Y, prev.Dir.X), sc);
                    prev.EndPt = prev.StartPt + prev.Dir * origLenDrw;
                }
                tr.Commit();
            }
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

        private static void DrawPipeEndCap(Database db, Point3d pt, Vector3d dir, double odDrw, MepSystemDef sys, bool isDoubleLine, double sc)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double hs = isDoubleLine ? (odDrw * 0.58) : Math.Max(odDrw * 0.42, 18.0 * sc);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var l1 = new AcadLine(pt + perp * hs, pt - perp * hs) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                var l2 = new AcadLine(pt + dir * (18.0 * sc) + perp * (hs * 0.85), pt + dir * (18.0 * sc) - perp * (hs * 0.85)) { Layer = sys.LayerName, ColorIndex = sys.ColorIndex };
                space.AppendEntity(l1); tr.AddNewlyCreatedDBObject(l1, true);
                space.AppendEntity(l2); tr.AddNewlyCreatedDBObject(l2, true);
                tr.Commit();
            }
        }

        private static bool TryPickMainDuctTakeoffPoint(Database db, Editor ed, out Point3d takeoffPt, out double mainBopMm)
        {
            takeoffPt = Point3d.Origin;
            mainBopMm = MepFlowSettings.Current.ComputeDuctBottomZMm();
            var peo = new PromptEntityOptions("\nPick main duct to take off from: ");
            peo.AddAllowedClass(typeof(BlockReference), true);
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
            peo.AddAllowedClass(typeof(BlockReference), true);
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

        private static double ToPipeBottomZ(double elevMm, PipeElevRef eRef, double odMm)
        {
            if (eRef == PipeElevRef.BOP || eRef == PipeElevRef.IL) return elevMm;
            if (eRef == PipeElevRef.TOP) return elevMm - odMm;
            return elevMm - odMm * 0.5;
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
