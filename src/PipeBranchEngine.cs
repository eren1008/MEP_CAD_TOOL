using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public enum PipeBranchType
    {
        Tee90,
        Wye45
    }

    public class PipeBranchStepGeometry
    {
        public PipeBranchType BranchType { get; set; }
        public Point3d AxisPoint { get; set; }
        public Vector3d MainDir { get; set; }
        public Vector3d NormalToBranch { get; set; }
        public double TeeBodyHalfLen { get; set; }

        public Point3d MainWallPoint { get; set; }
        public Point3d OpeningUpPt { get; set; }
        public Point3d OpeningDownPt { get; set; }

        public Point3d StraightStartPt { get; set; }
        public Point3d StraightEndPt { get; set; }
        public Vector3d BranchDir { get; set; }

        public List<Entity> FittingEntities { get; } = new List<Entity>();
        public Line StraightLeft { get; set; }
        public Line StraightRight { get; set; }
        public Line StraightCenter { get; set; }

        public IEnumerable<Entity> GetAllEntities()
        {
            foreach (var e in FittingEntities) yield return e;
            if (StraightLeft != null) yield return StraightLeft;
            if (StraightRight != null) yield return StraightRight;
            if (StraightCenter != null) yield return StraightCenter;
        }

        public void DisposeAll()
        {
            foreach (var e in GetAllEntities())
                e.Dispose();
        }
    }

    public static class PipeBranchGeometryBuilder
    {
        public static PipeBranchStepGeometry BuildBranch(
            MainPipeMetadata main,
            Point3d axisPt,
            Point3d mousePt,
            double branchOd,
            PipeBranchType branchType,
            bool flipFlow,
            bool isPreview)
        {
            var result = new PipeBranchStepGeometry
            {
                BranchType = branchType,
                AxisPoint = axisPt
            };

            Vector3d flowDir = flipFlow ? -main.FlowDir : main.FlowDir;
            Vector3d perpMain = DuctGeometryBuilder.Perp2D(flowDir);

            Vector3d toMouse = mousePt - axisPt;
            Vector3d nBranch = toMouse.DotProduct(perpMain) >= 0.0 ? perpMain : -perpMain;

            result.MainDir = flowDir;
            result.NormalToBranch = nBranch;

            string pipeLayer = PipeCatalog.GetLayerName(main.Material, main.SubSystem);
            short previewColor = PipeCatalog.GetPreviewColor(main.Material, main.SubSystem);

            double mainHalf = main.OuterDiameter / 2.0;
            double brHalf = branchOd / 2.0;

            Point3d pWall = axisPt + (nBranch * mainHalf);
            result.MainWallPoint = pWall;

            Point3d branchStart;
            Vector3d branchDir;
            double branchLen;

            if (branchType == PipeBranchType.Tee90)
            {
                branchDir = nBranch;
                // استخدام المحرك الموحد للمشترك القياسي بأقواس التدرج والـ 3 كوبلنج
                PipeTeeMetrics metrics = PipeGeometryBuilder.BuildPipeTee90(
                    result.FittingEntities,
                    axisPt,
                    flowDir,
                    nBranch,
                    main.OuterDiameter,
                    branchOd,
                    pipeLayer,
                    main.IsDoubleLine,
                    isPreview,
                    2);

                result.TeeBodyHalfLen = metrics.BodyHalfLen;
                result.OpeningUpPt = pWall - (flowDir * metrics.BodyHalfLen);
                result.OpeningDownPt = pWall + (flowDir * metrics.BodyHalfLen);
                branchStart = axisPt + (nBranch * metrics.BranchOutletDist);

                double proj = (mousePt - branchStart).DotProduct(branchDir);
                branchLen = Math.Max(proj, 100.0);
            }
            else
            {
                // مشترك 45° Wye بوصلات كوبلنج/جلب قياسية على الأطراف الثلاثة
                branchDir = (flowDir + nBranch).GetNormal();
                Vector3d pTemp = DuctGeometryBuilder.Perp2D(branchDir);
                Vector3d pDown = pTemp.DotProduct(flowDir) > 0.0 ? pTemp : -pTemp;

                double halfFootprint = branchOd / Math.Sqrt(2.0);
                Point3d pWallDown = pWall + (flowDir * halfFootprint);
                Point3d pWallUp = pWall - (flowDir * halfFootprint);
                result.OpeningUpPt = pWallUp;
                result.OpeningDownPt = pWallDown;

                double collarDist = brHalf + Math.Max(branchOd * 0.72, 65.0);
                branchStart = pWall + (branchDir * collarDist);
                Point3d axisIntersect = pWall - (branchDir * (main.OuterDiameter / Math.Sqrt(2.0)));

                if (main.IsDoubleLine)
                {
                    Point3d cDown = branchStart + (pDown * brHalf);
                    Point3d cUp = branchStart - (pDown * brHalf);

                    result.FittingEntities.Add(PipeGeometryBuilder.MakeLine(pWallDown, cDown, pipeLayer, isPreview, 3));
                    result.FittingEntities.Add(PipeGeometryBuilder.MakeLine(pWallUp, cUp, pipeLayer, isPreview, 3));
                    PipeGeometryBuilder.AddCouplingHub(result.FittingEntities, branchStart, branchDir, branchOd, pipeLayer, true, isPreview, 3);

                    double wyeBodyHalf = halfFootprint + Math.Max(main.OuterDiameter * 0.25, 25.0);
                    PipeGeometryBuilder.AddCouplingHub(result.FittingEntities, axisPt - flowDir * wyeBodyHalf, flowDir, main.OuterDiameter, pipeLayer, true, isPreview, 3);
                    PipeGeometryBuilder.AddCouplingHub(result.FittingEntities, axisPt + flowDir * wyeBodyHalf, flowDir, main.OuterDiameter, pipeLayer, true, isPreview, 3);

                    result.FittingEntities.Add(PipeGeometryBuilder.MakeLine(axisIntersect, branchStart, PipeCatalog.PipeCenterLayer, isPreview, 8));
                }
                else
                {
                    result.FittingEntities.Add(PipeGeometryBuilder.MakeLine(axisIntersect, branchStart, pipeLayer, isPreview, 3));
                    PipeGeometryBuilder.AddCouplingHub(result.FittingEntities, branchStart, branchDir, branchOd, pipeLayer, false, isPreview, 3);
                }

                double proj = (mousePt - branchStart).DotProduct(branchDir);
                branchLen = Math.Max(proj, 100.0);
            }

            Point3d branchEnd = branchStart + (branchDir * branchLen);
            result.BranchDir = branchDir;
            result.StraightStartPt = branchStart;
            result.StraightEndPt = branchEnd;

            if (main.IsDoubleLine)
            {
                Vector3d perpBr = DuctGeometryBuilder.Perp2D(branchDir) * brHalf;
                result.StraightLeft = PipeGeometryBuilder.MakeLine(branchStart + perpBr, branchEnd + perpBr, pipeLayer, isPreview, previewColor);
                result.StraightRight = PipeGeometryBuilder.MakeLine(branchStart - perpBr, branchEnd - perpBr, pipeLayer, isPreview, previewColor);
                result.StraightCenter = PipeGeometryBuilder.MakeLine(branchStart, branchEnd, PipeCatalog.PipeCenterLayer, isPreview, 8);
            }
            else
            {
                result.StraightCenter = PipeGeometryBuilder.MakeLine(branchStart, branchEnd, pipeLayer, isPreview, previewColor);
            }

            return result;
        }
    }

    public class PipeBranchJig : DrawJig
    {
        private readonly MainPipeMetadata _main;
        private readonly Point3d _axisPt;
        private readonly double _branchNomSize;
        private readonly double _branchOd;
        private readonly PipeBranchType _branchType;
        private readonly bool _flipFlow;
        private Point3d _mousePt;

        public Point3d CurrentMousePoint => _mousePt;

        public PipeBranchJig(
            MainPipeMetadata main,
            Point3d axisPt,
            double branchNomSize,
            double branchOd,
            PipeBranchType branchType,
            bool flipFlow)
        {
            _main = main;
            _axisPt = axisPt;
            _mousePt = axisPt;
            _branchNomSize = branchNomSize;
            _branchOd = branchOd;
            _branchType = branchType;
            _flipFlow = flipFlow;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string typeLabel = _branchType == PipeBranchType.Wye45 ? "Wye45" : "Tee90";
            string sizeLabel = PipeCatalog.FormatSizeText(_main.Material, _branchNomSize);

            var opts = new JigPromptPointOptions(
                $"\nDrag pipe branch [{typeLabel} | {sizeLabel}] or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;
            opts.BasePoint = _axisPt;
            opts.UseBasePoint = true;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Size");
            opts.Keywords.Add("Flip");

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d pt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            if (pt.DistanceTo(_mousePt) < 1e-3) return SamplerStatus.NoChange;

            _mousePt = pt;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (_mousePt.DistanceTo(_axisPt) < 3.0) return true;

            PipeBranchStepGeometry preview = PipeBranchGeometryBuilder.BuildBranch(
                _main, _axisPt, _mousePt, _branchOd, _branchType, _flipFlow, isPreview: true);

            try
            {
                foreach (Entity e in preview.GetAllEntities())
                    draw.Geometry.Draw(e);
            }
            finally
            {
                preview.DisposeAll();
            }

            return true;
        }
    }

    public class PipeBranchCommand
    {
        [CommandMethod("DRAW_PIPE_BRANCH")]
        public void DrawPipeBranch()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeCatalog.EnsurePipeLayersExist(db);

            var peo = new PromptEntityOptions("\nPick main pipe at branch takeoff point: ");
            peo.SetRejectMessage("\nPlease select a pipe drawn by the MEP Piping tool.");
            peo.AddAllowedClass(typeof(Line), exactMatch: true);

            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            MainPipeMetadata mainMeta;
            Point3d axisPt;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (!PipeXDataHelper.TryReadPipeData(tr, db, per.ObjectId, out mainMeta))
                {
                    ed.WriteMessage("\nSelected line has no MEP Pipe metadata (XData).");
                    return;
                }

                Line centerLine = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                Point3d rawPick = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                axisPt = centerLine.GetClosestPointTo(rawPick, extend: false);
                tr.Commit();
            }

            PipeBranchType branchType = mainMeta.Material == PipeMaterial.PvcDrain
                ? PipeBranchType.Wye45
                : PipeBranchType.Tee90;

            double branchNomSize = mainMeta.NominalSize;
            bool flipFlow = false;
            Point3d chosenMousePt;

            while (true)
            {
                double branchOd = PipeCatalog.GetOuterDiameter(mainMeta.Material, branchNomSize);
                var jig = new PipeBranchJig(mainMeta, axisPt, branchNomSize, branchOd, branchType, flipFlow);
                PromptResult res = ed.Drag(jig);

                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            branchType = branchType == PipeBranchType.Tee90 ? PipeBranchType.Wye45 : PipeBranchType.Tee90;
                            break;
                        case "Flip":
                            flipFlow = !flipFlow;
                            break;
                        case "Size":
                            branchNomSize = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Branch Pipe Size", branchNomSize, true);
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) return;

                chosenMousePt = jig.CurrentMousePoint;
                break;
            }

            double finalOd = PipeCatalog.GetOuterDiameter(mainMeta.Material, branchNomSize);
            PipeSegmentData firstSeg = CommitPipeBranch(db, mainMeta, axisPt, chosenMousePt, branchNomSize, finalOd, branchType, flipFlow);

            if (firstSeg != null)
            {
                new PipeRoutingCommand().ContinueRoutingFrom(doc, firstSeg);
            }
        }

        private PipeSegmentData CommitPipeBranch(
            Database db,
            MainPipeMetadata main,
            Point3d axisPt,
            Point3d mousePt,
            double branchNom,
            double branchOd,
            PipeBranchType branchType,
            bool flipFlow)
        {
            PipeBranchStepGeometry geom = PipeBranchGeometryBuilder.BuildBranch(
                main, axisPt, mousePt, branchOd, branchType, flipFlow, isPreview: false);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (main.IsDoubleLine)
                {
                    // قص جدران الماسورة الرئيسية بدقة عبر مسح كل الجدران الموازية المارة بموضع المشترك
                    CutMainPipeWallsCleanly(tr, db, btr, main, geom);
                }

                foreach (Entity e in geom.FittingEntities)
                {
                    btr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                if (geom.StraightLeft != null)
                {
                    btr.AppendEntity(geom.StraightLeft);
                    tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);
                }
                if (geom.StraightRight != null)
                {
                    btr.AppendEntity(geom.StraightRight);
                    tr.AddNewlyCreatedDBObject(geom.StraightRight, true);
                }
                btr.AppendEntity(geom.StraightCenter);
                tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                PipeXDataHelper.AttachPipeData(
                    tr, db,
                    geom.StraightCenter,
                    geom.StraightLeft,
                    geom.StraightRight,
                    main.Material, main.SubSystem, branchNom, branchOd,
                    main.Elevation, main.SlopePercent, main.IsDoubleLine, geom.BranchDir);

                MText tag = PipeGeometryBuilder.CreatePipeTag(
                    geom.StraightStartPt, geom.StraightEndPt,
                    main.Material, main.SubSystem, branchNom, branchOd, main.Elevation, main.SlopePercent);
                btr.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();

                return new PipeSegmentData
                {
                    ActualStartPt = geom.StraightStartPt,
                    EndPt = geom.StraightEndPt,
                    Direction = geom.BranchDir,
                    Material = main.Material,
                    SubSystem = main.SubSystem,
                    NominalSize = branchNom,
                    OuterDiameter = branchOd,
                    Elevation = main.Elevation,
                    SlopePercent = main.SlopePercent,
                    IsDoubleLine = main.IsDoubleLine,
                    LeftLineId = geom.StraightLeft != null ? geom.StraightLeft.ObjectId : ObjectId.Null,
                    RightLineId = geom.StraightRight != null ? geom.StraightRight.ObjectId : ObjectId.Null,
                    CenterLineId = geom.StraightCenter.ObjectId,
                    TagId = tag.ObjectId
                };
            }
        }

        /// <summary>
        /// يقص جدران الماسورة الرئيسية بدقة سواء كانت الفرعة الأولى أو العاشرة على نفس الماسورة
        /// </summary>
        private void CutMainPipeWallsCleanly(
            Transaction tr,
            Database db,
            BlockTableRecord btr,
            MainPipeMetadata main,
            PipeBranchStepGeometry geom)
        {
            string pipeLayer = PipeCatalog.GetLayerName(main.Material, main.SubSystem);
            double mh = main.OuterDiameter / 2.0;

            Point3d nearWallCenter = geom.AxisPoint + geom.NormalToBranch * mh;
            Point3d farWallCenter = geom.AxisPoint - geom.NormalToBranch * mh;

            if (geom.BranchType == PipeBranchType.Tee90)
            {
                // في حالة Tee 90°: جسم المشترك يرسم الجدارين بالكامل بين -BodyHalfLen و +BodyHalfLen
                // لذا نقص الجدار القريب والبعيد عند حدود الكوبلنج بالضبط بدون أي خطوط متقاطعة أو مكررة
                Point3d nCutA = nearWallCenter - geom.MainDir * geom.TeeBodyHalfLen;
                Point3d nCutB = nearWallCenter + geom.MainDir * geom.TeeBodyHalfLen;
                CutWallSegmentsMatchingPoint(tr, db, btr, main, pipeLayer, nearWallCenter, nCutA, nCutB);

                Point3d fCutA = farWallCenter - geom.MainDir * geom.TeeBodyHalfLen;
                Point3d fCutB = farWallCenter + geom.MainDir * geom.TeeBodyHalfLen;
                CutWallSegmentsMatchingPoint(tr, db, btr, main, pipeLayer, farWallCenter, fCutA, fCutB);
            }
            else
            {
                // في حالة Wye 45°: نقص الجدار القريب فقط عند فتحة الـ Wye
                CutWallSegmentsMatchingPoint(tr, db, btr, main, pipeLayer, nearWallCenter, geom.OpeningUpPt, geom.OpeningDownPt);
            }
        }

        private void CutWallSegmentsMatchingPoint(
            Transaction tr,
            Database db,
            BlockTableRecord btr,
            MainPipeMetadata main,
            string pipeLayer,
            Point3d wallMidPt,
            Point3d cutPt1,
            Point3d cutPt2)
        {
            // نجمع الخطوط المرشحة أولاً قبل تعديل الـ BlockTableRecord
            var matchingIds = new List<ObjectId>();

            foreach (ObjectId id in btr)
            {
                if (id.IsNull || id.IsErased || id == main.CenterLineId) continue;
                if (!(tr.GetObject(id, OpenMode.ForRead) is Line cand)) continue;
                if (!string.Equals(cand.Layer, pipeLayer, StringComparison.OrdinalIgnoreCase)) continue;
                if (cand.Length < 10.0) continue;

                Vector3d cDir = (cand.EndPoint - cand.StartPoint).GetNormal();
                if (Math.Abs(cDir.DotProduct(main.FlowDir)) < 0.995) continue;

                Point3d closest = cand.GetClosestPointTo(wallMidPt, extend: false);
                if (closest.DistanceTo(wallMidPt) <= 3.0)
                    matchingIds.Add(id);
            }

            foreach (ObjectId id in matchingIds)
            {
                Line wall = (Line)tr.GetObject(id, OpenMode.ForWrite);
                Point3d a = wall.StartPoint;
                Point3d b = wall.EndPoint;
                double len = a.DistanceTo(b);
                if (len < 10.0) continue;

                Vector3d wDir = (b - a).GetNormal();
                double d1 = (cutPt1 - a).DotProduct(wDir);
                double d2 = (cutPt2 - a).DotProduct(wDir);
                double dMin = Math.Min(d1, d2);
                double dMax = Math.Max(d1, d2);

                // لا يوجد تقاطع فعلي
                if (dMax <= 1.0 || dMin >= len - 1.0) continue;

                bool keepFirst = dMin > 3.0;
                bool keepSecond = dMax < len - 3.0;

                if (keepFirst && keepSecond)
                {
                    Point3d c1 = a + wDir * dMin;
                    Point3d c2 = a + wDir * dMax;
                    wall.EndPoint = c1;

                    var secondHalf = new Line(c2, b) { Layer = wall.Layer };
                    btr.AppendEntity(secondHalf);
                    tr.AddNewlyCreatedDBObject(secondHalf, true);

                    PipeXDataHelper.EnsureRegApp(tr, db);
                    string cH = main.CenterLineId.Handle.ToString();
                    string lH = main.LeftLineId.IsNull ? "0" : main.LeftLineId.Handle.ToString();
                    string rH = main.RightLineId.IsNull ? "0" : main.RightLineId.Handle.ToString();
                    PipeXDataHelper.AttachToEntity(
                        secondHalf, main.Material, main.SubSystem, main.NominalSize, main.OuterDiameter,
                        main.Elevation, main.SlopePercent, main.IsDoubleLine, main.FlowDir, cH, lH, rH);
                }
                else if (keepFirst)
                {
                    wall.EndPoint = a + wDir * dMin;
                }
                else if (keepSecond)
                {
                    wall.StartPoint = a + wDir * dMax;
                }
                else
                {
                    wall.Erase();
                }
            }
        }
    }
}
