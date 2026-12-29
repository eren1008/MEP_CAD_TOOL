using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    /// <summary>
    /// يحتفظ ببيانات آخر قطعة صاج تم رسمها لقصها تلقائياً عند تركيب كوع
    /// </summary>
    public class DuctSegmentData
    {
        public Point3d ActualStartPt { get; set; }
        public Point3d EndPt { get; set; }
        public Vector3d Direction { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Bop { get; set; }

        public ObjectId LeftLineId { get; set; }
        public ObjectId RightLineId { get; set; }
        public ObjectId CenterLineId { get; set; }
        public ObjectId TagId { get; set; }
    }

    /// <summary>
    /// نتيجة الحساب الهندسي لخطوة الرسم الحالية (كوع + مسلوب + صاج مستقيم)
    /// </summary>
    public class RoutingStepGeometry
    {
        public bool HasElbow { get; set; }
        public Point3d ElbowStartT1 { get; set; }
        public Point3d ElbowEndT2 { get; set; }

        public bool HasTransition { get; set; }
        public Point3d StraightStartPt { get; set; }
        public Point3d StraightEndPt { get; set; }

        public List<Entity> ElbowEntities { get; } = new List<Entity>();
        public List<Entity> TransitionEntities { get; } = new List<Entity>();

        public Line StraightLeft { get; set; }
        public Line StraightRight { get; set; }
        public Line StraightCenter { get; set; }

        public IEnumerable<Entity> GetAllEntities()
        {
            foreach (var e in ElbowEntities) yield return e;
            foreach (var e in TransitionEntities) yield return e;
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

    /// <summary>
    /// المحرك الهندسي المشترك بين المعاينة الحية (DrawJig) والرسم الفعلي في Database
    /// </summary>
    public static class DuctGeometryBuilder
    {
        public const string WallLayer = "M-DUCT-WALL";
        public const string CenterLayer = "M-DUCT-CL";
        public const string TagLayer = "M-DUCT-TAG";

        public static Vector3d Perp2D(Vector3d dir) =>
            new Vector3d(-dir.Y, dir.X, 0.0).GetNormal();

        private static double NormalizeAngle(double angle)
        {
            double twoPi = Math.PI * 2.0;
            double res = angle % twoPi;
            return res < 0 ? res + twoPi : res;
        }

        public static RoutingStepGeometry BuildStep(
            Point3d cornerPt,
            Point3d targetPt,
            double newWidth,
            double newHeight,
            double radiusFactor,
            DuctSegmentData prevSeg,
            bool isPreview)
        {
            var result = new RoutingStepGeometry();
            Vector3d rawVec = targetPt - cornerPt;
            double totalLen = rawVec.Length;
            if (totalLen < 1.0) return result;

            Vector3d dir2 = rawVec.GetNormal();
            Point3d currentStart = cornerPt;
            double activeWidth = prevSeg != null ? prevSeg.Width : newWidth;
            double activeHeight = prevSeg != null ? prevSeg.Height : newHeight;

            // 1. حساب الكوع (Elbow) عند تغير الاتجاه
            if (prevSeg != null)
            {
                Vector3d dir1 = prevSeg.Direction;
                double dot = Math.Max(-1.0, Math.Min(1.0, dir1.DotProduct(dir2)));
                double turnAngle = Math.Acos(dot);

                if (turnAngle > (2.0 * Math.PI / 180.0) && turnAngle < (165.0 * Math.PI / 180.0))
                {
                    double rc = Math.Max(activeWidth * radiusFactor, activeWidth * 0.65);
                    double tanDist = rc * Math.Tan(turnAngle / 2.0);
                    double prevAvailLen = prevSeg.ActualStartPt.DistanceTo(cornerPt);

                    if (prevAvailLen >= tanDist + 10.0 && totalLen >= tanDist + 10.0)
                    {
                        Point3d t1 = cornerPt - (dir1 * tanDist);
                        Point3d t2 = cornerPt + (dir2 * tanDist);

                        result.HasElbow = true;
                        result.ElbowStartT1 = t1;
                        result.ElbowEndT2 = t2;

                        BuildElbowGeometry(result.ElbowEntities, dir1, dir2, t1, t2, activeWidth, rc, isPreview);
                        currentStart = t2;
                    }
                }
            }

            // 2. حساب المسلوب (Transition) عند تغير العرض أو الارتفاع
            bool sizeChanged = prevSeg != null &&
                               (Math.Abs(newWidth - activeWidth) > 0.5 || Math.Abs(newHeight - activeHeight) > 0.5);

            double remainingLen = currentStart.DistanceTo(targetPt);

            if (sizeChanged)
            {
                double maxDiff = Math.Max(Math.Abs(newWidth - activeWidth), Math.Abs(newHeight - activeHeight));
                double transLen = Math.Max(300.0, maxDiff * 1.5);

                if (remainingLen >= transLen + 20.0)
                {
                    Point3d transEnd = currentStart + (dir2 * transLen);
                    result.HasTransition = true;
                    BuildTransitionGeometry(result.TransitionEntities, currentStart, transEnd, dir2, activeWidth, newWidth, isPreview);
                    currentStart = transEnd;
                }
            }

            // 3. بناء الصاج المستقيم المتبقي بالمقاس الجديد
            if (currentStart.DistanceTo(targetPt) > 1.0)
            {
                Vector3d perp = Perp2D(dir2) * (newWidth / 2.0);
                result.StraightStartPt = currentStart;
                result.StraightEndPt = targetPt;

                result.StraightLeft = CreateStyledLine(currentStart + perp, targetPt + perp, WallLayer, isPreview, 4);
                result.StraightRight = CreateStyledLine(currentStart - perp, targetPt - perp, WallLayer, isPreview, 4);
                result.StraightCenter = CreateStyledLine(currentStart, targetPt, CenterLayer, isPreview, 1);
            }

            return result;
        }

        private static void BuildElbowGeometry(
            List<Entity> targetList,
            Vector3d dir1,
            Vector3d dir2,
            Point3d t1,
            Point3d t2,
            double width,
            double rc,
            bool isPreview)
        {
            double cross = (dir1.X * dir2.Y) - (dir1.Y * dir2.X);
            Vector3d inwardNormal = cross > 0
                ? new Vector3d(-dir1.Y, dir1.X, 0.0).GetNormal()
                : new Vector3d(dir1.Y, -dir1.X, 0.0).GetNormal();

            Point3d center = t1 + (inwardNormal * rc);
            double rIn = rc - (width / 2.0);
            double rOut = rc + (width / 2.0);

            Vector3d v1 = t1 - center;
            Vector3d v2 = t2 - center;
            double phi1 = NormalizeAngle(Math.Atan2(v1.Y, v1.X));
            double phi2 = NormalizeAngle(Math.Atan2(v2.Y, v2.X));

            double startAng = cross > 0 ? phi1 : phi2;
            double endAng = cross > 0 ? phi2 : phi1;

            targetList.Add(CreateStyledArc(center, rIn, startAng, endAng, WallLayer, isPreview, 2));
            targetList.Add(CreateStyledArc(center, rOut, startAng, endAng, WallLayer, isPreview, 2));
            targetList.Add(CreateStyledArc(center, rc, startAng, endAng, CenterLayer, isPreview, 1));

            Vector3d u1 = v1.GetNormal();
            Vector3d u2 = v2.GetNormal();
            targetList.Add(CreateStyledLine(center + u1 * rIn, center + u1 * rOut, WallLayer, isPreview, 2));
            targetList.Add(CreateStyledLine(center + u2 * rIn, center + u2 * rOut, WallLayer, isPreview, 2));
        }

        private static void BuildTransitionGeometry(
            List<Entity> targetList,
            Point3d pStart,
            Point3d pEnd,
            Vector3d dir,
            double w1,
            double w2,
            bool isPreview)
        {
            Vector3d perp = Perp2D(dir);
            Point3d sLeft = pStart + perp * (w1 / 2.0);
            Point3d sRight = pStart - perp * (w1 / 2.0);
            Point3d eLeft = pEnd + perp * (w2 / 2.0);
            Point3d eRight = pEnd - perp * (w2 / 2.0);

            targetList.Add(CreateStyledLine(sLeft, eLeft, WallLayer, isPreview, 3));
            targetList.Add(CreateStyledLine(sRight, eRight, WallLayer, isPreview, 3));
            targetList.Add(CreateStyledLine(sLeft, sRight, WallLayer, isPreview, 3));
            targetList.Add(CreateStyledLine(eLeft, eRight, WallLayer, isPreview, 3));
            targetList.Add(CreateStyledLine(pStart, pEnd, CenterLayer, isPreview, 1));
        }

        public static MText CreateDuctTag(Point3d startPt, Point3d endPt, double width, double height, double bop)
        {
            Vector3d vec = endPt - startPt;
            double segLen = vec.Length;
            Vector3d dir = segLen > 1e-6 ? vec.GetNormal() : Vector3d.XAxis;
            Point3d midPt = startPt + (vec * 0.5);

            double textAngle = Math.Atan2(dir.Y, dir.X);
            if (textAngle > Math.PI / 2.0 || textAngle <= -Math.PI / 2.0)
                textAngle += Math.PI;

            string pfx = "SA";
            try
            {
                var sys = MepFlowSettings.Current?.GetActiveDuctSystem();
                if (sys != null && !string.IsNullOrWhiteSpace(sys.Prefix))
                    pfx = sys.Prefix.Trim().ToUpperInvariant();
                if (pfx == "EA") pfx = "EX";
            }
            catch { }

            string txt = $"{pfx} {width:0}×{height:0}";
            double maxHByWidth = Math.Max(35.0, width * 0.42);
            double maxHByLen = segLen > 100.0 ? (segLen * 0.80) / Math.Max(4.0, txt.Length * 0.62) : maxHByWidth;
            double textH = Math.Max(35.0, Math.Min(95.0, Math.Min(maxHByWidth, maxHByLen)));

            var mt = new MText
            {
                Layer = TagLayer,
                Location = midPt,
                Rotation = textAngle,
                TextHeight = textH,
                Attachment = AttachmentPoint.MiddleCenter,
                Contents = txt
            };
            try
            {
                mt.BackgroundFill = true;
                mt.UseBackgroundColor = true;
                mt.BackgroundScaleFactor = 1.15;
            }
            catch { }
            return mt;
        }

        public static List<Entity> BuildFlowArrows(
            Point3d startPt,
            Point3d endPt,
            double width,
            double textSpanAlongAxis,
            bool reverseFlow,
            string layer,
            short colorIndex,
            double scale = 1.0)
        {
            var arrows = new List<Entity>();
            Vector3d vec = endPt - startPt;
            double segLen = vec.Length;
            if (segLen < 220.0 * scale || width < 60.0 * scale) return arrows;

            Vector3d dir = vec.GetNormal();
            Vector3d flowDir = reverseFlow ? -dir : dir;
            double endPad = Math.Max(90.0 * scale, Math.Min(width * 0.25, 180.0 * scale));
            double textHalf = textSpanAlongAxis > 1.0 ? (textSpanAlongAxis * 0.5 + Math.Max(80.0 * scale, width * 0.15)) : 0.0;

            var stations = new List<double>();
            double arrowLen;
            if (textHalf > 1.0)
            {
                double sideClear = (segLen * 0.5 - textHalf) - endPad;
                if (sideClear < 130.0 * scale) return arrows;

                arrowLen = Math.Max(110.0 * scale, Math.Min(260.0 * scale, Math.Min(width * 0.65, sideClear * 0.68)));
                stations.Add(segLen - endPad - sideClear * 0.5);
                if (segLen >= 2400.0 * scale && sideClear >= 280.0 * scale)
                    stations.Add(endPad + sideClear * 0.5);
            }
            else
            {
                double usable = segLen - 2.0 * endPad;
                if (usable < 130.0 * scale) return arrows;
                arrowLen = Math.Max(110.0 * scale, Math.Min(260.0 * scale, Math.Min(width * 0.65, usable * 0.68)));
                stations.Add(segLen * 0.5);
            }

            double headLen = arrowLen * 0.44;
            double headW = Math.Max(42.0 * scale, Math.Min(width * 0.36, headLen * 0.95));
            double shaftW = Math.Max(6.0 * scale, Math.Min(16.0 * scale, headW * 0.22));
            double halfLen = arrowLen * 0.5;
            double z = startPt.Z;

            foreach (double s in stations)
            {
                Point3d center = startPt + dir * s;
                Point3d tail = center - flowDir * halfLen;
                Point3d tip = center + flowDir * halfLen;
                Point3d neck = tip - flowDir * headLen;

                var pl = new Autodesk.AutoCAD.DatabaseServices.Polyline(3);
                pl.AddVertexAt(0, new Point2d(tail.X, tail.Y), 0.0, shaftW, shaftW);
                pl.AddVertexAt(1, new Point2d(neck.X, neck.Y), 0.0, headW, 0.0);
                pl.AddVertexAt(2, new Point2d(tip.X, tip.Y), 0.0, 0.0, 0.0);
                pl.Elevation = z;
                pl.Layer = string.IsNullOrWhiteSpace(layer) ? TagLayer : layer;
                if (colorIndex > 0) pl.ColorIndex = colorIndex;
                arrows.Add(pl);
            }

            return arrows;
        }

        private static Line CreateStyledLine(Point3d p1, Point3d p2, string layer, bool isPreview, short previewColor)
        {
            var line = new Line(p1, p2);
            if (isPreview)
                line.ColorIndex = previewColor;
            else
                line.Layer = layer;
            return line;
        }

        private static Arc CreateStyledArc(Point3d center, double radius, double startAng, double endAng, string layer, bool isPreview, short previewColor)
        {
            var arc = new Arc(center, radius, startAng, endAng);
            if (isPreview)
                arc.ColorIndex = previewColor;
            else
                arc.Layer = layer;
            return arc;
        }
    }

    /// <summary>
    /// أداة DrawJig لعرض الصاج والكوع والمسلوب بشكل حي مع حركة الماوس
    /// </summary>
    public class DuctSegmentJig : DrawJig
    {
        private readonly Point3d _startPt;
        private readonly double _width;
        private readonly double _height;
        private readonly double _radiusFactor;
        private readonly DuctSegmentData _prevSeg;
        private Point3d _currentPt;

        public Point3d CurrentPoint => _currentPt;

        public DuctSegmentJig(
            Point3d startPt,
            double width,
            double height,
            double radiusFactor,
            DuctSegmentData prevSeg)
        {
            _startPt = startPt;
            _currentPt = startPt;
            _width = width;
            _height = height;
            _radiusFactor = radiusFactor;
            _prevSeg = prevSeg;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(
                $"\nPick next point [W={_width:0} H={_height:0}] or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;
            opts.BasePoint = _startPt;
            opts.UseBasePoint = true;

            opts.Keywords.Add("Width");
            opts.Keywords.Add("Height");
            opts.Keywords.Add("Level");
            opts.Keywords.Add("Radius");

            PromptPointResult ppr = prompts.AcquirePoint(opts);

            if (ppr.Status == PromptStatus.Keyword)
                return SamplerStatus.OK;

            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None)
                return SamplerStatus.Cancel;

            Point3d candidate = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            if (candidate.DistanceTo(_currentPt) < 1e-3)
                return SamplerStatus.NoChange;

            _currentPt = candidate;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (_currentPt.DistanceTo(_startPt) < 1.0)
                return true;

            RoutingStepGeometry preview = DuctGeometryBuilder.BuildStep(
                _startPt, _currentPt, _width, _height, _radiusFactor, _prevSeg, isPreview: true);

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

    /// <summary>
    /// الأمر الرئيسي للرسم المستمر داخل أوتوكاد
    /// </summary>
    public class DuctRoutingCommand
    {
        private static double _width = 600.0;
        private static double _height = 300.0;
        private static double _bop = 3200.0;
        private static double _radiusFactor = 1.0;

        [CommandMethod("DRAW_DUCT_CONT")]
        public void DrawContinuousDuct()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            EnsureDuctLayersExist(db);

            PromptPointResult startRes = ed.GetPoint(
                $"\nPick Duct Start Point (Current: {_width:0}x{_height:0}, BOP +{_bop:0}): ");
            if (startRes.Status != PromptStatus.OK) return;

            Point3d currentStart = new Point3d(startRes.Value.X, startRes.Value.Y, 0.0);
            RunRoutingLoop(doc, currentStart, prevSeg: null);
        }

        public void ContinueRoutingFrom(
            Document doc,
            DuctSegmentData initialSeg,
            double width,
            double height,
            double bop)
        {
            _width = width;
            _height = height;
            _bop = bop;
            RunRoutingLoop(doc, initialSeg.EndPt, initialSeg);
        }

        private void RunRoutingLoop(Document doc, Point3d currentStart, DuctSegmentData prevSeg)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;

            while (true)
            {
                var jig = new DuctSegmentJig(currentStart, _width, _height, _radiusFactor, prevSeg);
                PromptResult dragRes = ed.Drag(jig);

                if (dragRes.Status == PromptStatus.Keyword)
                {
                    switch (dragRes.StringResult)
                    {
                        case "Width":
                            _width = PromptDoubleValue(ed, "\nEnter New Duct Width (mm)", _width, mustBePositive: true);
                            break;
                        case "Height":
                            _height = PromptDoubleValue(ed, "\nEnter New Duct Height (mm)", _height, mustBePositive: true);
                            break;
                        case "Level":
                            _bop = PromptDoubleValue(ed, "\nEnter New Bottom Elevation BOP (mm)", _bop, mustBePositive: false);
                            break;
                        case "Radius":
                            double rf = PromptDoubleValue(ed, "\nEnter Elbow Radius Factor (1.0 or 1.5)", _radiusFactor, mustBePositive: true);
                            _radiusFactor = rf <= 0.55 ? 1.0 : rf;
                            break;
                    }
                    continue;
                }

                if (dragRes.Status != PromptStatus.OK)
                    break;

                Point3d nextPt = jig.CurrentPoint;
                if (nextPt.DistanceTo(currentStart) < 10.0)
                    continue;

                prevSeg = CommitRoutingStep(db, currentStart, nextPt, prevSeg);
                currentStart = nextPt;
            }
        }

        private DuctSegmentData CommitRoutingStep(
            Database db,
            Point3d startPt,
            Point3d endPt,
            DuctSegmentData prevSeg)
        {
            RoutingStepGeometry geom = DuctGeometryBuilder.BuildStep(
                startPt, endPt, _width, _height, _radiusFactor, prevSeg, isPreview: false);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (geom.HasElbow && prevSeg != null)
                    TrimPreviousSegment(tr, prevSeg, geom.ElbowStartT1);

                foreach (Entity ent in geom.ElbowEntities)
                {
                    btr.AppendEntity(ent);
                    tr.AddNewlyCreatedDBObject(ent, true);
                }

                foreach (Entity ent in geom.TransitionEntities)
                {
                    btr.AppendEntity(ent);
                    tr.AddNewlyCreatedDBObject(ent, true);
                }

                DuctSegmentData newSeg = prevSeg;
                if (geom.StraightLeft != null && geom.StraightRight != null && geom.StraightCenter != null)
                {
                    btr.AppendEntity(geom.StraightLeft);
                    tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);

                    btr.AppendEntity(geom.StraightRight);
                    tr.AddNewlyCreatedDBObject(geom.StraightRight, true);

                    btr.AppendEntity(geom.StraightCenter);
                    tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                    Vector3d flowDir = (endPt - startPt).GetNormal();
                    DuctXDataHelper.AttachDuctData(
                        tr, db,
                        geom.StraightCenter,
                        geom.StraightLeft,
                        geom.StraightRight,
                        _width, _height, _bop,
                        flowDir);

                    MText tag = DuctGeometryBuilder.CreateDuctTag(
                        geom.StraightStartPt, geom.StraightEndPt, _width, _height, _bop);
                    btr.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);

                    double estTagW = (tag.Contents ?? "").Length * tag.TextHeight * 0.68;
                    string dcPfx = "SA";
                    try { dcPfx = (MepFlowSettings.Current?.GetActiveDuctSystem()?.Prefix ?? "SA").Trim().ToUpperInvariant(); } catch { }
                    bool dcRev = dcPfx == "EX" || dcPfx == "EA" || dcPfx == "RA" || dcPfx == "SE";
                    foreach (Entity arr in DuctGeometryBuilder.BuildFlowArrows(
                        geom.StraightStartPt, geom.StraightEndPt, _width, estTagW, dcRev, DuctGeometryBuilder.TagLayer, 0, 1.0))
                    {
                        btr.AppendEntity(arr);
                        tr.AddNewlyCreatedDBObject(arr, true);
                    }

                    newSeg = new DuctSegmentData
                    {
                        ActualStartPt = geom.StraightStartPt,
                        EndPt = geom.StraightEndPt,
                        Direction = flowDir,
                        Width = _width,
                        Height = _height,
                        Bop = _bop,
                        LeftLineId = geom.StraightLeft.ObjectId,
                        RightLineId = geom.StraightRight.ObjectId,
                        CenterLineId = geom.StraightCenter.ObjectId,
                        TagId = tag.ObjectId
                    };
                }

                tr.Commit();
                return newSeg;
            }
        }

        private void TrimPreviousSegment(Transaction tr, DuctSegmentData prev, Point3d newEndT1)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(prev.Direction) * (prev.Width / 2.0);

            if (!prev.LeftLineId.IsNull && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is Line lLine)
                lLine.EndPoint = newEndT1 + perp;

            if (!prev.RightLineId.IsNull && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is Line rLine)
                rLine.EndPoint = newEndT1 - perp;

            if (!prev.CenterLineId.IsNull && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is Line cLine)
                cLine.EndPoint = newEndT1;

            if (!prev.TagId.IsNull && tr.GetObject(prev.TagId, OpenMode.ForWrite) is MText oldTag)
            {
                Point3d midPt = prev.ActualStartPt + ((newEndT1 - prev.ActualStartPt) * 0.5);
                Vector3d perpDir = DuctGeometryBuilder.Perp2D(prev.Direction);
                double angle = Math.Atan2(prev.Direction.Y, prev.Direction.X);
                if (angle > Math.PI / 2.0 || angle <= -Math.PI / 2.0)
                    perpDir = -perpDir;

                oldTag.Location = midPt;
            }
        }

        public static void EnsureDuctLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                if (!ltt.Has("CENTER"))
                {
                    try { db.LoadLineTypeFile("CENTER", "acadiso.lin"); }
                    catch { }
                }

                CreateLayerIfMissing(tr, lt, ltt, DuctGeometryBuilder.WallLayer, 4, null);
                CreateLayerIfMissing(tr, lt, ltt, DuctGeometryBuilder.CenterLayer, 1, "CENTER");
                CreateLayerIfMissing(tr, lt, ltt, DuctGeometryBuilder.TagLayer, 7, null);

                tr.Commit();
            }
        }

        private static void CreateLayerIfMissing(
            Transaction tr, LayerTable lt, LinetypeTable ltt, string name, short colorIndex, string linetype)
        {
            if (lt.Has(name)) return;

            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex)
            };

            if (!string.IsNullOrEmpty(linetype) && ltt.Has(linetype))
                ltr.LinetypeObjectId = ltt[linetype];

            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static double PromptDoubleValue(Editor ed, string message, double defaultVal, bool mustBePositive)
        {
            var opts = new PromptDoubleOptions(message)
            {
                DefaultValue = defaultVal,
                UseDefaultValue = true,
                AllowZero = !mustBePositive,
                AllowNegative = !mustBePositive
            };

            PromptDoubleResult res = ed.GetDouble(opts);
            return res.Status == PromptStatus.OK ? res.Value : defaultVal;
        }
    }
}
