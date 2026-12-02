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
    public enum BranchFittingType
    {
        Shoe45,
        Tap45
    }

    public class MainDuctMetadata
    {
        public double Width { get; set; }
        public double Height { get; set; }
        public double Bop { get; set; }
        public Vector3d FlowDir { get; set; }

        public ObjectId CenterLineId { get; set; }
        public ObjectId LeftLineId { get; set; }
        public ObjectId RightLineId { get; set; }
        public ObjectId PickedEntityId { get; set; }

        public Point3d AxisStart { get; set; }
        public Point3d AxisEnd { get; set; }
    }

    public static class DuctXDataHelper
    {
        public const string AppName = "HVAC_DUCT_APP";

        public static void EnsureRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(AppName))
            {
                rat.UpgradeOpen();
                var record = new RegAppTableRecord { Name = AppName };
                rat.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
            }
        }

        public static void AttachDuctData(
            Transaction tr,
            Database db,
            Line centerLine,
            Line leftLine,
            Line rightLine,
            double width,
            double height,
            double bop,
            Vector3d flowDir)
        {
            EnsureRegApp(tr, db);

            string cHandle = centerLine.Handle.ToString();
            string lHandle = leftLine.Handle.ToString();
            string rHandle = rightLine.Handle.ToString();

            AttachToSingleEntity(centerLine, width, height, bop, flowDir, cHandle, lHandle, rHandle);
            AttachToSingleEntity(leftLine, width, height, bop, flowDir, cHandle, lHandle, rHandle);
            AttachToSingleEntity(rightLine, width, height, bop, flowDir, cHandle, lHandle, rHandle);
        }

        public static void AttachToSingleEntity(
            Entity ent,
            double width,
            double height,
            double bop,
            Vector3d flowDir,
            string centerHandle,
            string leftHandle,
            string rightHandle)
        {
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                new TypedValue((int)DxfCode.ExtendedDataReal, width),
                new TypedValue((int)DxfCode.ExtendedDataReal, height),
                new TypedValue((int)DxfCode.ExtendedDataReal, bop),
                new TypedValue((int)DxfCode.ExtendedDataReal, flowDir.X),
                new TypedValue((int)DxfCode.ExtendedDataReal, flowDir.Y),
                new TypedValue((int)DxfCode.ExtendedDataHandle, centerHandle),
                new TypedValue((int)DxfCode.ExtendedDataHandle, leftHandle),
                new TypedValue((int)DxfCode.ExtendedDataHandle, rightHandle)))
            {
                ent.XData = rb;
            }
        }

        public static bool TryReadDuctData(Transaction tr, Database db, ObjectId pickedId, out MainDuctMetadata meta)
        {
            meta = null;
            Entity ent = tr.GetObject(pickedId, OpenMode.ForRead) as Entity;
            if (ent == null) return false;

            using (ResultBuffer rb = ent.GetXDataForApplication(AppName))
            {
                if (rb == null) return false;

                TypedValue[] vals = rb.AsArray();
                if (vals.Length < 9) return false;

                double width = Convert.ToDouble(vals[1].Value);
                double height = Convert.ToDouble(vals[2].Value);
                double bop = Convert.ToDouble(vals[3].Value);
                double fx = Convert.ToDouble(vals[4].Value);
                double fy = Convert.ToDouble(vals[5].Value);

                ObjectId cId = ResolveHandle(db, vals[6].Value?.ToString());
                ObjectId lId = ResolveHandle(db, vals[7].Value?.ToString());
                ObjectId rId = ResolveHandle(db, vals[8].Value?.ToString());

                if (cId.IsNull || cId.IsErased) return false;
                if (!(tr.GetObject(cId, OpenMode.ForRead) is Line centerLine)) return false;

                meta = new MainDuctMetadata
                {
                    Width = width,
                    Height = height,
                    Bop = bop,
                    FlowDir = new Vector3d(fx, fy, 0.0).GetNormal(),
                    CenterLineId = cId,
                    LeftLineId = lId,
                    RightLineId = rId,
                    PickedEntityId = pickedId,
                    AxisStart = centerLine.StartPoint,
                    AxisEnd = centerLine.EndPoint
                };
                return true;
            }
        }

        private static ObjectId ResolveHandle(Database db, string hexHandle)
        {
            if (string.IsNullOrWhiteSpace(hexHandle)) return ObjectId.Null;
            try
            {
                long val = Convert.ToInt64(hexHandle, 16);
                if (db.TryGetObjectId(new Handle(val), out ObjectId id))
                    return id;
            }
            catch { }
            return ObjectId.Null;
        }
    }

    public class BranchStepGeometry
    {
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

    public static class BranchGeometryBuilder
    {
        private const double StandardBevelDepth = 100.0;

        public static BranchStepGeometry BuildBranch(
            MainDuctMetadata main,
            Point3d axisPt,
            Point3d mousePt,
            double branchWidth,
            BranchFittingType fittingType,
            bool flipFlow,
            bool isPreview)
        {
            var result = new BranchStepGeometry();

            Vector3d flowDir = flipFlow ? -main.FlowDir : main.FlowDir;
            Vector3d perpMain = DuctGeometryBuilder.Perp2D(flowDir);

            Vector3d toMouse = mousePt - axisPt;
            Vector3d nBranch = toMouse.DotProduct(perpMain) >= 0.0 ? perpMain : -perpMain;

            Point3d pWall = axisPt + (nBranch * (main.Width / 2.0));
            result.MainWallPoint = pWall;

            Point3d branchStart;
            Vector3d branchDir;
            double branchLen;

            if (fittingType == BranchFittingType.Shoe45)
            {
                branchDir = nBranch;

                Point3d pWallDown = pWall + (flowDir * (branchWidth / 2.0));
                Point3d pWallUp = pWall - (flowDir * (branchWidth / 2.0 + StandardBevelDepth));

                Point3d pCollarDown = pWallDown + (nBranch * StandardBevelDepth);
                Point3d pCollarUp = pWall - (flowDir * (branchWidth / 2.0)) + (nBranch * StandardBevelDepth);

                branchStart = pWall + (nBranch * StandardBevelDepth);

                result.OpeningUpPt = pWallUp;
                result.OpeningDownPt = pWallDown;

                result.FittingEntities.Add(CreateLine(pWallDown, pCollarDown, DuctGeometryBuilder.WallLayer, isPreview, 2));
                result.FittingEntities.Add(CreateLine(pWallUp, pCollarUp, DuctGeometryBuilder.WallLayer, isPreview, 2));
                result.FittingEntities.Add(CreateLine(pCollarUp, pCollarDown, DuctGeometryBuilder.WallLayer, isPreview, 2));
                result.FittingEntities.Add(CreateLine(axisPt, branchStart, DuctGeometryBuilder.CenterLayer, isPreview, 1));

                double proj = (mousePt - branchStart).DotProduct(branchDir);
                branchLen = Math.Max(proj, 150.0);
            }
            else
            {
                branchDir = (flowDir + nBranch).GetNormal();

                Vector3d pTemp = DuctGeometryBuilder.Perp2D(branchDir);
                Vector3d pDown = pTemp.DotProduct(flowDir) > 0.0 ? pTemp : -pTemp;

                double halfFootprint = branchWidth / Math.Sqrt(2.0);
                Point3d pWallDown = pWall + (flowDir * halfFootprint);
                Point3d pWallUp = pWall - (flowDir * halfFootprint);

                double collarDist = (branchWidth / 2.0) + StandardBevelDepth;
                branchStart = pWall + (branchDir * collarDist);

                Point3d pCollarDown = branchStart + (pDown * (branchWidth / 2.0));
                Point3d pCollarUp = branchStart - (pDown * (branchWidth / 2.0));

                Point3d axisIntersect = pWall - (branchDir * (main.Width / Math.Sqrt(2.0)));

                result.OpeningUpPt = pWallUp;
                result.OpeningDownPt = pWallDown;

                result.FittingEntities.Add(CreateLine(pWallDown, pCollarDown, DuctGeometryBuilder.WallLayer, isPreview, 3));
                result.FittingEntities.Add(CreateLine(pWallUp, pCollarUp, DuctGeometryBuilder.WallLayer, isPreview, 3));
                result.FittingEntities.Add(CreateLine(pCollarUp, pCollarDown, DuctGeometryBuilder.WallLayer, isPreview, 3));
                result.FittingEntities.Add(CreateLine(axisIntersect, branchStart, DuctGeometryBuilder.CenterLayer, isPreview, 1));

                double proj = (mousePt - branchStart).DotProduct(branchDir);
                branchLen = Math.Max(proj, 150.0);
            }

            Point3d branchEnd = branchStart + (branchDir * branchLen);
            Vector3d perpBr = DuctGeometryBuilder.Perp2D(branchDir) * (branchWidth / 2.0);

            result.BranchDir = branchDir;
            result.StraightStartPt = branchStart;
            result.StraightEndPt = branchEnd;

            result.StraightLeft = CreateLine(branchStart + perpBr, branchEnd + perpBr, DuctGeometryBuilder.WallLayer, isPreview, 4);
            result.StraightRight = CreateLine(branchStart - perpBr, branchEnd - perpBr, DuctGeometryBuilder.WallLayer, isPreview, 4);
            result.StraightCenter = CreateLine(branchStart, branchEnd, DuctGeometryBuilder.CenterLayer, isPreview, 1);

            return result;
        }

        private static Line CreateLine(Point3d p1, Point3d p2, string layer, bool isPreview, short previewColor)
        {
            var line = new Line(p1, p2);
            if (isPreview)
                line.ColorIndex = previewColor;
            else
                line.Layer = layer;
            return line;
        }
    }

    public class BranchFittingJig : DrawJig
    {
        private readonly MainDuctMetadata _main;
        private readonly Point3d _axisPt;
        private readonly double _branchWidth;
        private readonly BranchFittingType _fittingType;
        private readonly bool _flipFlow;
        private Point3d _mousePt;

        public Point3d CurrentMousePoint => _mousePt;

        public BranchFittingJig(
            MainDuctMetadata main,
            Point3d axisPt,
            double branchWidth,
            BranchFittingType fittingType,
            bool flipFlow)
        {
            _main = main;
            _axisPt = axisPt;
            _mousePt = axisPt;
            _branchWidth = branchWidth;
            _fittingType = fittingType;
            _flipFlow = flipFlow;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string typeLabel = _fittingType == BranchFittingType.Shoe45 ? "Shoe45" : "Tap45";
            var opts = new JigPromptPointOptions(
                $"\nDrag branch side & length [{typeLabel} | W={_branchWidth:0}] or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;
            opts.BasePoint = _axisPt;
            opts.UseBasePoint = true;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Flip");
            opts.Keywords.Add("Width");
            opts.Keywords.Add("Height");

            PromptPointResult ppr = prompts.AcquirePoint(opts);

            if (ppr.Status == PromptStatus.Keyword)
                return SamplerStatus.OK;

            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None)
                return SamplerStatus.Cancel;

            Point3d candidate = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            if (candidate.DistanceTo(_mousePt) < 1e-3)
                return SamplerStatus.NoChange;

            _mousePt = candidate;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (_mousePt.DistanceTo(_axisPt) < 5.0)
                return true;

            BranchStepGeometry preview = BranchGeometryBuilder.BuildBranch(
                _main, _axisPt, _mousePt, _branchWidth, _fittingType, _flipFlow, isPreview: true);

            try
            {
                foreach (Entity ent in preview.GetAllEntities())
                    draw.Geometry.Draw(ent);
            }
            finally
            {
                preview.DisposeAll();
            }

            return true;
        }
    }

    public class DuctBranchCommand
    {
        private static double _branchWidth = 300.0;
        private static double _branchHeight = 250.0;
        private static BranchFittingType _fittingType = BranchFittingType.Shoe45;

        [CommandMethod("DRAW_DUCT_BRANCH")]
        public void DrawBranchFromMainDuct()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctRoutingCommand.EnsureDuctLayersExist(db);

            var peo = new PromptEntityOptions("\nPick main duct at branch takeoff point: ");
            peo.SetRejectMessage("\nPlease select a duct line drawn by the HVAC tool.");
            peo.AddAllowedClass(typeof(Line), exactMatch: true);

            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            MainDuctMetadata mainMeta;
            Point3d axisPt;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (!DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out mainMeta))
                {
                    ed.WriteMessage("\nSelected line has no HVAC duct metadata (XData).");
                    return;
                }

                Line mainCenter = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                Point3d rawPick = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                axisPt = mainCenter.GetClosestPointTo(rawPick, extend: false);

                tr.Commit();
            }

            if (_branchHeight > mainMeta.Height)
            {
                _branchHeight = mainMeta.Height;
                ed.WriteMessage($"\nBranch height auto-adjusted to match main duct ({_branchHeight:0} mm).");
            }

            bool flipFlow = false;
            Point3d chosenMousePt;

            while (true)
            {
                var jig = new BranchFittingJig(mainMeta, axisPt, _branchWidth, _fittingType, flipFlow);
                PromptResult dragRes = ed.Drag(jig);

                if (dragRes.Status == PromptStatus.Keyword)
                {
                    switch (dragRes.StringResult)
                    {
                        case "Type":
                            _fittingType = _fittingType == BranchFittingType.Shoe45
                                ? BranchFittingType.Tap45
                                : BranchFittingType.Shoe45;
                            break;
                        case "Flip":
                            flipFlow = !flipFlow;
                            break;
                        case "Width":
                            _branchWidth = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Branch Width (mm)", _branchWidth, true);
                            break;
                        case "Height":
                            double h = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Branch Height (mm)", _branchHeight, true);
                            if (h > mainMeta.Height)
                                ed.WriteMessage($"\nWarning: Branch height ({h:0}) exceeds main duct height ({mainMeta.Height:0}).");
                            _branchHeight = h;
                            break;
                    }
                    continue;
                }

                if (dragRes.Status != PromptStatus.OK) return;

                chosenMousePt = jig.CurrentMousePoint;
                break;
            }

            DuctSegmentData firstBranchSeg = CommitBranch(db, mainMeta, axisPt, chosenMousePt, flipFlow);

            if (firstBranchSeg != null)
            {
                new DuctRoutingCommand().ContinueRoutingFrom(
                    doc, firstBranchSeg, _branchWidth, _branchHeight, mainMeta.Bop);
            }
        }

        private DuctSegmentData CommitBranch(
            Database db,
            MainDuctMetadata main,
            Point3d axisPt,
            Point3d mousePt,
            bool flipFlow)
        {
            BranchStepGeometry geom = BranchGeometryBuilder.BuildBranch(
                main, axisPt, mousePt, _branchWidth, _fittingType, flipFlow, isPreview: false);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                TryCutOpeningInMainWall(tr, db, btr, main, geom.MainWallPoint, geom.OpeningUpPt, geom.OpeningDownPt);

                foreach (Entity ent in geom.FittingEntities)
                {
                    btr.AppendEntity(ent);
                    tr.AddNewlyCreatedDBObject(ent, true);
                }

                btr.AppendEntity(geom.StraightLeft);
                tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);

                btr.AppendEntity(geom.StraightRight);
                tr.AddNewlyCreatedDBObject(geom.StraightRight, true);

                btr.AppendEntity(geom.StraightCenter);
                tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                DuctXDataHelper.AttachDuctData(
                    tr, db,
                    geom.StraightCenter,
                    geom.StraightLeft,
                    geom.StraightRight,
                    _branchWidth, _branchHeight, main.Bop,
                    geom.BranchDir);

                MText tag = DuctGeometryBuilder.CreateDuctTag(
                    geom.StraightStartPt, geom.StraightEndPt, _branchWidth, _branchHeight, main.Bop);
                btr.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();

                return new DuctSegmentData
                {
                    ActualStartPt = geom.StraightStartPt,
                    EndPt = geom.StraightEndPt,
                    Direction = geom.BranchDir,
                    Width = _branchWidth,
                    Height = _branchHeight,
                    Bop = main.Bop,
                    LeftLineId = geom.StraightLeft.ObjectId,
                    RightLineId = geom.StraightRight.ObjectId,
                    CenterLineId = geom.StraightCenter.ObjectId,
                    TagId = tag.ObjectId
                };
            }
        }

        private void TryCutOpeningInMainWall(
            Transaction tr,
            Database db,
            BlockTableRecord btr,
            MainDuctMetadata main,
            Point3d pWall,
            Point3d openPt1,
            Point3d openPt2)
        {
            var candidates = new List<ObjectId> { main.LeftLineId, main.RightLineId, main.PickedEntityId };
            Line targetWall = null;
            bool isLeftWall = false;

            foreach (ObjectId id in candidates)
            {
                if (id.IsNull || id.IsErased || id == main.CenterLineId) continue;
                if (!(tr.GetObject(id, OpenMode.ForRead) is Line candidateLine)) continue;

                Point3d closest = candidateLine.GetClosestPointTo(pWall, extend: false);
                if (closest.DistanceTo(pWall) < 5.0)
                {
                    targetWall = candidateLine;
                    isLeftWall = (id == main.LeftLineId);
                    break;
                }
            }

            if (targetWall == null) return;

            Point3d a = targetWall.StartPoint;
            Point3d b = targetWall.EndPoint;
            double wallLen = a.DistanceTo(b);
            if (wallLen < 50.0) return;

            Vector3d wDir = (b - a).GetNormal();
            double d1 = (openPt1 - a).DotProduct(wDir);
            double d2 = (openPt2 - a).DotProduct(wDir);
            double dMin = Math.Min(d1, d2);
            double dMax = Math.Max(d1, d2);

            if (dMin <= 5.0 || dMax >= wallLen - 5.0) return;

            Point3d cut1 = a + (wDir * dMin);
            Point3d cut2 = a + (wDir * dMax);

            targetWall.UpgradeOpen();
            targetWall.EndPoint = cut1;

            var secondHalf = new Line(cut2, b) { Layer = targetWall.Layer };
            btr.AppendEntity(secondHalf);
            tr.AddNewlyCreatedDBObject(secondHalf, true);

            DuctXDataHelper.EnsureRegApp(tr, db);
            string cHandle = main.CenterLineId.Handle.ToString();
            string lHandle = isLeftWall ? secondHalf.Handle.ToString() : main.LeftLineId.Handle.ToString();
            string rHandle = !isLeftWall ? secondHalf.Handle.ToString() : main.RightLineId.Handle.ToString();

            DuctXDataHelper.AttachToSingleEntity(
                secondHalf, main.Width, main.Height, main.Bop, main.FlowDir, cHandle, lHandle, rHandle);
        }
    }
}
