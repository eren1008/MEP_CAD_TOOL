using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public enum ArchSpaceKind
    {
        OuterFloorBoundary,
        ExitStair,
        ElevatorShaft,
        ServiceShaft,
        ElevatorLobby,
        ElectricalRoom,
        FirePumpRoom,
        MechanicalRoom,
        StorageRoom,
        ToiletRestroom,
        Corridor,
        Mosque,
        AssemblyHall,
        Healthcare,
        Educational,
        Mercantile,
        Parking,
        Residential,
        Office,
        GenericLiveRoom
    }

    public class DetectedArchSpace
    {
        public ObjectId PolylineId { get; set; }
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();
        public Point3d Centroid { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double AreaM2 { get; set; }
        public string LayerName { get; set; }
        public string DetectedText { get; set; }
        public ArchSpaceKind Kind { get; set; }
        public string CleanTitle { get; set; }
        public string OccGroupCode { get; set; }
        public double OccLoadFactor { get; set; }
        public bool IsAutoExtracted { get; set; }
        public List<DetectedArchDoor> ConnectedDoors { get; } = new List<DetectedArchDoor>();
    }

    public class DetectedArchDoor
    {
        public ObjectId ObjectId { get; set; }
        public Point3d Position { get; set; }
        public Point3d HingePoint { get; set; }
        public Point3d StrikePoint { get; set; }
        public Vector3d SwingDirection { get; set; } = Vector3d.XAxis;
        public double WidthMm { get; set; } = 900.0;
        public double Rotation { get; set; }
        public string BlockName { get; set; }
        public string LayerName { get; set; }
        public bool DetectedByGeometry { get; set; }
        public DetectedArchSpace SwingsIntoSpace { get; set; }
        public DetectedArchSpace ApproachFromSpace { get; set; }
        public bool SwingsWithEgressTravel { get; set; } = true;
    }

    public class DetectedArchColumn
    {
        public ObjectId ObjectId { get; set; }
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();
        public Point3d Center { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public string LayerName { get; set; }
    }

    public struct ArchTextRect
    {
        public double MinX;
        public double MinY;
        public double MaxX;
        public double MaxY;
        public string Text;
    }

    public class ArchPlanScanResult
    {
        public DetectedArchSpace OuterFloor { get; set; }
        public List<DetectedArchSpace> AllSpaces { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> Corridors { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> Stairs { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> Shafts { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchColumn> Columns { get; } = new List<DetectedArchColumn>();
        public List<DetectedArchSpace> ProtectedRooms { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> LiveRooms { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchDoor> Doors { get; } = new List<DetectedArchDoor>();
        public List<ArchTextRect> ExistingTextBoxes { get; } = new List<ArchTextRect>();
        public List<(Point2d A, Point2d B)> WallSegments { get; } = new List<(Point2d A, Point2d B)>();
        public int WallEntityCount { get; set; }
        public bool ExtractedFromLooseLines { get; set; }
        public int GeometricDoorsCount { get; set; }
        public int GeometricStairsCount { get; set; }
        public int GeometricCorridorsCount { get; set; }
        public double DominantAngleRad { get; set; }
        public double DominantAngleDeg180 { get; set; } = 90.0;
        public double DetectedWallThicknessMm { get; set; } = 200.0;
        public string DetectedWallThicknessesSummary { get; set; } = "20 cm (200 mm)";
        public int ConcreteWallsCount { get; set; }
        public double PlanMinX { get; set; }
        public double PlanMinY { get; set; }
        public double PlanMaxX { get; set; }
        public double PlanMaxY { get; set; }
    }

    /// <summary>
    /// قارئ المخطط المعماري الذكي (v9.6):
    /// يستخرج الغرف والطرقة والسلالم والأبواب من الخطوط المفككة أو البلوكات ويلصق الحدود بدقة ملليمترية على الجدران الداخلية!
    /// </summary>
    public static class ArchPlanScanner
    {
        public const string ScanRoomLayer = "ARCH-SCAN-ROOM";
        public const string ScanCorridorLayer = "ARCH-SCAN-CORR";
        public const string ScanStairLayer = "ARCH-SCAN-STAIR";
        public const string ScanDoorLayer = "ARCH-SCAN-DOOR";
        public const string ScanTagLayer = "ARCH-SCAN-TAG";

        private static readonly string[] IgnoredMepPrefixes =
        {
            "M-DUCT", "M-SMOKE", "M-HVAC", "P-FIRE", "P-CHW", "P-PVC", "P-PPR", "P-HDPE",
            "P-PIPE", "P-DRAIN", "P-WATER", "FA-", "CO-", "LS-", "MEP-LEGEND", "ARCH-SCAN-"
        };

        private static readonly string[] IgnoredNonWallKeywords =
        {
            "DIM", "HATCH", "FURN", "FURNITURE", "TEXT", "ANNO", "GRID", "AXIS", "AXES",
            "CENTER", "CL-", "TITLE", "BORDER", "DEFPOINTS", "ELEC", "LIGHT", "SWITCH",
            "FIXT", "SANITARY", "TREE", "LANDSCAPE", "CAR", "VEHICLE", "SYMBOL", "TAG",
            "أثاث", "فرش", "أبعاد", "محاور", "تهشير"
        };

        private struct Seg2D
        {
            public Point2d A;
            public Point2d B;
            public double Length;
            public bool IsWallLayer;
            public string Layer;
        }

        private struct Arc2D
        {
            public Point2d Center;
            public double Radius;
            public double StartAngle;
            public double EndAngle;
            public double SweepAngle;
            public Point2d StartPt;
            public Point2d EndPt;
            public string Layer;
            public ObjectId SourceId;
        }

        public static ArchPlanScanResult Scan(
            Database db,
            IEnumerable<ObjectId> selectedIds,
            string defaultOccGroupCode,
            double defaultOccFactor,
            double? forcedGridAngleDeg = null,
            double? forcedWallThicknessMm = null)
        {
            var res = new ArchPlanScanResult
            {
                PlanMinX = double.MaxValue,
                PlanMinY = double.MaxValue,
                PlanMaxX = double.MinValue,
                PlanMaxY = double.MinValue
            };

            var textItems = new List<(Point2d Pos, string Text)>();
            var closedPolySpaces = new List<DetectedArchSpace>();
            var allSegments = new List<Seg2D>();
            var allArcs = new List<Arc2D>();
            var doorSealSegments = new List<(Point2d A, Point2d B)>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                IEnumerable<ObjectId> sourceIds = selectedIds != null ? selectedIds : space.Cast<ObjectId>();
                var idList = sourceIds.ToList();

                // 1. جمع كل العناصر (الجدران المعمارية + الجدران الخرسانية + التهشير الخرساني + البلوكات)
                foreach (ObjectId id in idList)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    CollectEntityRecursive(
                        tr, ent, Matrix3d.Identity, depth: 0,
                        textItems, closedPolySpaces, allSegments, allArcs, res.Doors, doorSealSegments, res);
                }

                tr.Commit();
            }

            // 1.2 استنتاج سماكة الجدران القياسية (15 سم / 20 سم / 25 سم) وتعميمها على الجدران الخرسانية والمعمارية
            double learnedThicknessMm = forcedWallThicknessMm.HasValue && forcedWallThicknessMm.Value >= 80.0
                ? forcedWallThicknessMm.Value
                : InferAndPromoteWallThicknesses(allSegments, res);
            res.DetectedWallThicknessMm = learnedThicknessMm;

            // 1.5 كشف أو تطبيق زاوية الشبكة المطلوبة (من 1° حتى 180° بدقة 0.1°)
            double domAngleRad;
            double angleDeg180;
            if (forcedGridAngleDeg.HasValue && forcedGridAngleDeg.Value >= 1.0 && forcedGridAngleDeg.Value <= 180.0)
            {
                angleDeg180 = forcedGridAngleDeg.Value;
                // تحويل الزاوية [1°..180°] إلى زاوية الدوران المكافئة للمحور الرئيسي
                double norm = angleDeg180 % 90.0;
                if (norm > 45.0) norm -= 90.0;
                domAngleRad = norm * Math.PI / 180.0;
            }
            else
            {
                domAngleRad = DetectDominantBuildingAngleRad(allSegments, out angleDeg180);
            }
            res.DominantAngleRad = domAngleRad;
            res.DominantAngleDeg180 = angleDeg180;

            bool isTilted = Math.Abs(domAngleRad) > (0.4 * Math.PI / 180.0);
            Point2d pivot = Point2d.Origin;

            if (isTilted && allSegments.Count > 0)
            {
                double sx = 0.0, sy = 0.0;
                int cnt = 0;
                foreach (var s in allSegments)
                {
                    sx += s.A.X + s.B.X;
                    sy += s.A.Y + s.B.Y;
                    cnt += 2;
                }
                if (cnt > 0) pivot = new Point2d(sx / cnt, sy / cnt);

                for (int i = 0; i < allSegments.Count; i++)
                {
                    var s = allSegments[i];
                    s.A = RotatePoint2d(s.A, pivot, -domAngleRad);
                    s.B = RotatePoint2d(s.B, pivot, -domAngleRad);
                    allSegments[i] = s;
                }

                for (int i = 0; i < allArcs.Count; i++)
                {
                    var a = allArcs[i];
                    a.Center = RotatePoint2d(a.Center, pivot, -domAngleRad);
                    a.StartPt = RotatePoint2d(a.StartPt, pivot, -domAngleRad);
                    a.EndPt = RotatePoint2d(a.EndPt, pivot, -domAngleRad);
                    a.StartAngle -= domAngleRad;
                    a.EndAngle -= domAngleRad;
                    allArcs[i] = a;
                }

                for (int i = 0; i < doorSealSegments.Count; i++)
                {
                    doorSealSegments[i] = (
                        RotatePoint2d(doorSealSegments[i].A, pivot, -domAngleRad),
                        RotatePoint2d(doorSealSegments[i].B, pivot, -domAngleRad));
                }

                for (int i = 0; i < textItems.Count; i++)
                {
                    textItems[i] = (RotatePoint2d(textItems[i].Pos, pivot, -domAngleRad), textItems[i].Text);
                }

                foreach (var d in res.Doors)
                {
                    Point2d p2 = RotatePoint2d(new Point2d(d.Position.X, d.Position.Y), pivot, -domAngleRad);
                    Point2d h2 = RotatePoint2d(new Point2d(d.HingePoint.X, d.HingePoint.Y), pivot, -domAngleRad);
                    Point2d s2 = RotatePoint2d(new Point2d(d.StrikePoint.X, d.StrikePoint.Y), pivot, -domAngleRad);
                    d.Position = new Point3d(p2.X, p2.Y, 0.0);
                    d.HingePoint = new Point3d(h2.X, h2.Y, 0.0);
                    d.StrikePoint = new Point3d(s2.X, s2.Y, 0.0);
                    d.Rotation -= domAngleRad;
                    d.SwingDirection = RotateVector3d(d.SwingDirection, -domAngleRad);
                }

                foreach (var col in res.Columns)
                {
                    col.Polygon = col.Polygon.Select(p => RotatePoint2d(p, pivot, -domAngleRad)).ToList();
                    Point2d c2 = RotatePoint2d(new Point2d(col.Center.X, col.Center.Y), pivot, -domAngleRad);
                    col.Center = new Point3d(c2.X, c2.Y, 0.0);
                    SprinklerPolygonCalculator.GetBounds(col.Polygon, out double cx1, out double cy1, out double cx2, out double cy2);
                    col.MinX = cx1; col.MinY = cy1; col.MaxX = cx2; col.MaxY = cy2;
                }

                foreach (var sp in closedPolySpaces)
                {
                    sp.Polygon = sp.Polygon.Select(p => RotatePoint2d(p, pivot, -domAngleRad)).ToList();
                    Point2d c2 = RotatePoint2d(new Point2d(sp.Centroid.X, sp.Centroid.Y), pivot, -domAngleRad);
                    sp.Centroid = new Point3d(c2.X, c2.Y, 0.0);
                    SprinklerPolygonCalculator.GetBounds(sp.Polygon, out double sx1, out double sy1, out double sx2, out double sy2);
                    sp.MinX = sx1; sp.MinY = sy1; sp.MaxX = sx2; sp.MaxY = sy2;
                }
            }

            // 2. كشف الأبواب الحقيقية (زاوية فتح 26° إلى 138° — يشمل أبواب 45° و 90°) وعزل ضلف الأبواب عن الجدران
            var doorLeafIndices = DetectGeometricDoorsAndRemoveLeaves(allArcs, allSegments, res.Doors, doorSealSegments, res);

            // 3. فرز الـ Polylines المغلقة الجاهزة
            DetectedArchSpace existingOuter = null;
            var interiorClosedSpaces = new List<DetectedArchSpace>();

            if (closedPolySpaces.Count > 0)
            {
                var ordered = closedPolySpaces.OrderByDescending(s => s.AreaM2).ToList();
                if (ordered.Count >= 2)
                {
                    var biggest = ordered[0];
                    int insideCount = 0;
                    for (int i = 1; i < ordered.Count; i++)
                    {
                        if (ordered[i].AreaM2 < biggest.AreaM2 * 0.85 &&
                            SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(
                                new Point2d(ordered[i].Centroid.X, ordered[i].Centroid.Y), biggest.Polygon))
                        {
                            insideCount++;
                        }
                    }
                    if (insideCount >= 2)
                    {
                        biggest.Kind = ArchSpaceKind.OuterFloorBoundary;
                        biggest.CleanTitle = "FLOOR BOUNDARY";
                        existingOuter = biggest;
                    }
                }

                foreach (var sp in ordered)
                {
                    if (sp == existingOuter) continue;
                    interiorClosedSpaces.Add(sp);
                }
            }

            // 4. استخراج الغرف والطرقات من الخطوط المفككة + لصق الحواف بدقة على خطوط الجدران المعمارية والخرسانية
            List<DetectedArchSpace> activeSpaces;
            if (interiorClosedSpaces.Count >= 2)
            {
                activeSpaces = interiorClosedSpaces;
                res.OuterFloor = existingOuter;
                res.ExtractedFromLooseLines = false;
                for (int i = 0; i < allSegments.Count; i++)
                {
                    if (!doorLeafIndices.Contains(i) && (allSegments[i].IsWallLayer || LooksLikeWindowOrGlazingLayer(allSegments[i].Layer)))
                        res.WallSegments.Add((allSegments[i].A, allSegments[i].B));
                }
            }
            else
            {
                var extracted = ExtractSpacesFromLooseLines(allSegments, doorLeafIndices, doorSealSegments, res.Doors.Count, res, out DetectedArchSpace outerExtracted);
                if (extracted.Count > 0)
                {
                    activeSpaces = extracted;
                    res.OuterFloor = existingOuter ?? outerExtracted;
                    res.ExtractedFromLooseLines = true;
                }
                else
                {
                    activeSpaces = interiorClosedSpaces;
                    res.OuterFloor = existingOuter;
                    res.ExtractedFromLooseLines = false;
                }
            }

            if (activeSpaces.Count == 0)
                return res;

            // 4.5 البحث حول محيط كل فراغ مغلق عن أماكن فتحات الأبواب في الجدران (Perimeter Doorway Opening Search)
            DetectDoorOpeningsOnEnclosedSpaces(activeSpaces, res.WallSegments, res.Doors, res);

            // 5. ربط النصوص والأبواب وتصنيف كل فراغ بدقة
            foreach (var sp in activeSpaces)
            {
                var insideTexts = textItems
                    .Where(ti =>
                        ti.Pos.X >= sp.MinX - 80.0 && ti.Pos.X <= sp.MaxX + 80.0 &&
                        ti.Pos.Y >= sp.MinY - 80.0 && ti.Pos.Y <= sp.MaxY + 80.0 &&
                        (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ti.Pos, sp.Polygon) ||
                         SprinklerPolygonCalculator.DistanceToEdgesMm(ti.Pos, sp.Polygon) <= 95.0))
                    .OrderByDescending(ti => ti.Pos.Y)
                    .ThenBy(ti => ti.Pos.X)
                    .Select(ti => ti.Text)
                    .ToList();
                sp.DetectedText = string.Join(" ", insideTexts);

                foreach (var door in res.Doors)
                {
                    Point2d dp = new Point2d(door.Position.X, door.Position.Y);
                    if (dp.X < sp.MinX - 620.0 || dp.X > sp.MaxX + 620.0 ||
                        dp.Y < sp.MinY - 620.0 || dp.Y > sp.MaxY + 620.0)
                        continue;

                    bool nearEdge = SprinklerPolygonCalculator.DistanceToEdgesMm(dp, sp.Polygon) <= 560.0;
                    bool inside = SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(dp, sp.Polygon);
                    if ((nearEdge || inside) && !sp.ConnectedDoors.Contains(door))
                        sp.ConnectedDoors.Add(door);
                }

                ClassifySpaceSmart(sp, allSegments, defaultOccGroupCode, defaultOccFactor, res);

                res.AllSpaces.Add(sp);
                if (sp.Kind == ArchSpaceKind.ExitStair)
                {
                    res.Stairs.Add(sp);
                    res.ProtectedRooms.Add(sp);
                }
                else if (sp.Kind == ArchSpaceKind.Corridor)
                {
                    res.Corridors.Add(sp);
                    res.LiveRooms.Add(sp);
                }
                else if (sp.Kind == ArchSpaceKind.ServiceShaft)
                {
                    res.Shafts.Add(sp);
                    res.ProtectedRooms.Add(sp);
                }
                else if (sp.Kind == ArchSpaceKind.ElevatorShaft ||
                         sp.Kind == ArchSpaceKind.ElevatorLobby ||
                         sp.Kind == ArchSpaceKind.ElectricalRoom ||
                         sp.Kind == ArchSpaceKind.FirePumpRoom ||
                         sp.Kind == ArchSpaceKind.MechanicalRoom ||
                         sp.Kind == ArchSpaceKind.StorageRoom)
                {
                    res.ProtectedRooms.Add(sp);
                    if (sp.Kind == ArchSpaceKind.ElevatorShaft) res.Shafts.Add(sp);
                    if (sp.Kind == ArchSpaceKind.StorageRoom || sp.Kind == ArchSpaceKind.MechanicalRoom)
                        res.LiveRooms.Add(sp);
                }
                else
                {
                    res.LiveRooms.Add(sp);
                }
            }

            // 6. ربط كل باب بالغرفتين/الممرين على جانبيه (Door-to-Door Connectivity) وتحديد اتجاه الفتح مع الهروب
            LinkDoorsToAdjacentSpaces(res);

            // 7. إعادة تدوير كافة المضلعات والأبواب والأعمدة والجدران إلى زاوية المبنى الأصلية (+domAngleRad)
            if (isTilted)
            {
                foreach (var sp in res.AllSpaces)
                {
                    sp.Polygon = sp.Polygon.Select(p => RotatePoint2d(p, pivot, domAngleRad)).ToList();
                    Point2d c2 = RotatePoint2d(new Point2d(sp.Centroid.X, sp.Centroid.Y), pivot, domAngleRad);
                    sp.Centroid = new Point3d(c2.X, c2.Y, 0.0);
                    SprinklerPolygonCalculator.GetBounds(sp.Polygon, out double sx1, out double sy1, out double sx2, out double sy2);
                    sp.MinX = sx1; sp.MinY = sy1; sp.MaxX = sx2; sp.MaxY = sy2;
                }

                if (res.OuterFloor != null)
                {
                    res.OuterFloor.Polygon = res.OuterFloor.Polygon.Select(p => RotatePoint2d(p, pivot, domAngleRad)).ToList();
                    Point2d oc2 = RotatePoint2d(new Point2d(res.OuterFloor.Centroid.X, res.OuterFloor.Centroid.Y), pivot, domAngleRad);
                    res.OuterFloor.Centroid = new Point3d(oc2.X, oc2.Y, 0.0);
                    SprinklerPolygonCalculator.GetBounds(res.OuterFloor.Polygon, out double ox1, out double oy1, out double ox2, out double oy2);
                    res.OuterFloor.MinX = ox1; res.OuterFloor.MinY = oy1; res.OuterFloor.MaxX = ox2; res.OuterFloor.MaxY = oy2;
                }

                foreach (var d in res.Doors)
                {
                    Point2d p2 = RotatePoint2d(new Point2d(d.Position.X, d.Position.Y), pivot, domAngleRad);
                    Point2d h2 = RotatePoint2d(new Point2d(d.HingePoint.X, d.HingePoint.Y), pivot, domAngleRad);
                    Point2d s2 = RotatePoint2d(new Point2d(d.StrikePoint.X, d.StrikePoint.Y), pivot, domAngleRad);
                    d.Position = new Point3d(p2.X, p2.Y, 0.0);
                    d.HingePoint = new Point3d(h2.X, h2.Y, 0.0);
                    d.StrikePoint = new Point3d(s2.X, s2.Y, 0.0);
                    d.Rotation += domAngleRad;
                    d.SwingDirection = RotateVector3d(d.SwingDirection, domAngleRad);
                }

                foreach (var col in res.Columns)
                {
                    col.Polygon = col.Polygon.Select(p => RotatePoint2d(p, pivot, domAngleRad)).ToList();
                    Point2d c2 = RotatePoint2d(new Point2d(col.Center.X, col.Center.Y), pivot, domAngleRad);
                    col.Center = new Point3d(c2.X, c2.Y, 0.0);
                    SprinklerPolygonCalculator.GetBounds(col.Polygon, out double cx1, out double cy1, out double cx2, out double cy2);
                    col.MinX = cx1; col.MinY = cy1; col.MaxX = cx2; col.MaxY = cy2;
                }

                for (int i = 0; i < res.WallSegments.Count; i++)
                {
                    res.WallSegments[i] = (
                        RotatePoint2d(res.WallSegments[i].A, pivot, domAngleRad),
                        RotatePoint2d(res.WallSegments[i].B, pivot, domAngleRad));
                }
            }

            foreach (var sp in res.AllSpaces)
                UpdatePlanBounds(res, sp.MinX, sp.MinY, sp.MaxX, sp.MaxY);

            if (res.OuterFloor == null && res.AllSpaces.Count > 0)
            {
                var outerPoly = new List<Point2d>
                {
                    new Point2d(res.PlanMinX, res.PlanMinY),
                    new Point2d(res.PlanMaxX, res.PlanMinY),
                    new Point2d(res.PlanMaxX, res.PlanMaxY),
                    new Point2d(res.PlanMinX, res.PlanMaxY)
                };
                res.OuterFloor = new DetectedArchSpace
                {
                    Polygon = outerPoly,
                    Centroid = new Point3d((res.PlanMinX + res.PlanMaxX) * 0.5, (res.PlanMinY + res.PlanMaxY) * 0.5, 0.0),
                    MinX = res.PlanMinX, MinY = res.PlanMinY, MaxX = res.PlanMaxX, MaxY = res.PlanMaxY,
                    AreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(outerPoly),
                    Kind = ArchSpaceKind.OuterFloorBoundary,
                    CleanTitle = "FLOOR BOUNDARY",
                    IsAutoExtracted = true
                };
            }

            return res;
        }

        /// <summary>
        /// يكتشف سماكات الجدران في اللوحة (مثل 15 سم = 150مم، 20 سم = 200مم، 25 سم = 250مم)
        /// ويرقّي كل زوج خطوط متوازية بهذه السماكة على أي طبقة (بما فيها الخرسانة) إلى جدار معتمد
        /// </summary>
        private static double InferAndPromoteWallThicknesses(List<Seg2D> segs, ArchPlanScanResult res)
        {
            if (segs == null || segs.Count < 4) return 200.0;

            var longIndices = new List<int>();
            for (int i = 0; i < segs.Count; i++)
                if (segs[i].Length >= 320.0) longIndices.Add(i);

            if (longIndices.Count > 1600)
                longIndices = longIndices.OrderByDescending(idx => segs[idx].Length).Take(1600).ToList();

            var bins = new Dictionary<int, double>();
            var pairs = new List<(int I, int J, int ThickBin)>();

            for (int a = 0; a < longIndices.Count; a++)
            {
                int i = longIndices[a];
                var s1 = segs[i];
                double u1x = (s1.B.X - s1.A.X) / s1.Length;
                double u1y = (s1.B.Y - s1.A.Y) / s1.Length;

                for (int b = a + 1; b < longIndices.Count; b++)
                {
                    int j = longIndices[b];
                    var s2 = segs[j];
                    double u2x = (s2.B.X - s2.A.X) / s2.Length;
                    double u2y = (s2.B.Y - s2.A.Y) / s2.Length;

                    if (Math.Abs(u1x * u2y - u1y * u2x) > 0.045) continue;

                    double perp = Math.Abs((s2.A.X - s1.A.X) * (-u1y) + (s2.A.Y - s1.A.Y) * u1x);
                    if (perp < 95.0 || perp > 360.0) continue;

                    double t1 = (s2.A.X - s1.A.X) * u1x + (s2.A.Y - s1.A.Y) * u1y;
                    double t2 = (s2.B.X - s1.A.X) * u1x + (s2.B.Y - s1.A.Y) * u1y;
                    double ov = Math.Min(s1.Length, Math.Max(t1, t2)) - Math.Max(0.0, Math.Min(t1, t2));
                    if (ov < 220.0) continue;

                    int tBin = ((int)Math.Round(perp / 10.0)) * 10;
                    bins[tBin] = (bins.TryGetValue(tBin, out double curW) ? curW : 0.0) + ov;
                    pairs.Add((i, j, tBin));
                }
            }

            if (bins.Count == 0)
            {
                res.DetectedWallThicknessesSummary = "20 cm (200 mm)";
                return 200.0;
            }

            int dominantBin = bins.OrderByDescending(kv => kv.Value).First().Key;
            double maxWeight = bins[dominantBin];
            var acceptedBins = new HashSet<int>();
            foreach (var kv in bins)
            {
                if (kv.Value >= maxWeight * 0.10)
                    acceptedBins.Add(kv.Key);
            }

            // تعميم: ترقية كل زوج خطوط متوازية بسماكة 15 / 20 / 25 سم إلى جدار معتمد بغض النظر عن اسم الطبقة
            foreach (var p in pairs)
            {
                if (!acceptedBins.Contains(p.ThickBin)) continue;
                var si = segs[p.I];
                var sj = segs[p.J];
                if (!si.IsWallLayer) { si.IsWallLayer = true; segs[p.I] = si; res.WallEntityCount++; }
                if (!sj.IsWallLayer) { sj.IsWallLayer = true; segs[p.J] = sj; res.WallEntityCount++; }
            }

            var cmLabels = acceptedBins.OrderBy(x => x).Select(mm => $"{mm / 10.0:0.#} cm").ToList();
            res.DetectedWallThicknessesSummary = string.Join(" / ", cmLabels);
            return dominantBin;
        }

        private static double DetectDominantBuildingAngleRad(List<Seg2D> segs, out double angleDeg180Out)
        {
            angleDeg180Out = 90.0;
            if (segs == null || segs.Count == 0) return 0.0;

            const int BinCount = 1800; // 0.1 deg per bin over [0, 180) deg (1° to 180° full resolution!)
            var bins = new double[BinCount];

            foreach (var s in segs)
            {
                if (s.Length < 400.0) continue;
                double ang = Math.Atan2(s.B.Y - s.A.Y, s.B.X - s.A.X);
                double deg = (ang * 180.0 / Math.PI) % 180.0;
                if (deg < 0.0) deg += 180.0;
                int idx = ((int)Math.Round(deg * 10.0)) % BinCount;
                double w = (s.Length * s.Length) * (s.IsWallLayer ? 3.0 : 1.0);
                bins[idx] += w;
            }

            int bestIdx = 0;
            double bestVal = -1.0;
            for (int i = 0; i < BinCount; i++)
            {
                if (bins[i] > bestVal) { bestVal = bins[i]; bestIdx = i; }
            }
            if (bestVal <= 0.0) return 0.0;

            double peakDeg = bestIdx * 0.1;
            double sumW = 0.0, sumD = 0.0;
            for (int i = 0; i < BinCount; i++)
            {
                double d = i * 0.1;
                double diff = d - peakDeg;
                if (diff > 90.0) diff -= 180.0;
                if (diff < -90.0) diff += 180.0;
                if (Math.Abs(diff) <= 1.8)
                {
                    sumW += bins[i];
                    sumD += bins[i] * (peakDeg + diff);
                }
            }

            double refined180 = sumW > 0.0 ? (sumD / sumW) : peakDeg;
            while (refined180 <= 0.0) refined180 += 180.0;
            while (refined180 > 180.0) refined180 -= 180.0;
            angleDeg180Out = Math.Round(refined180, 1);

            double rotDeg = refined180 % 90.0;
            if (rotDeg > 45.0) rotDeg -= 90.0;
            return rotDeg * Math.PI / 180.0;
        }

        private static Point2d RotatePoint2d(Point2d pt, Point2d pivot, double angleRad)
        {
            double c = Math.Cos(angleRad), s = Math.Sin(angleRad);
            double dx = pt.X - pivot.X, dy = pt.Y - pivot.Y;
            return new Point2d(pivot.X + dx * c - dy * s, pivot.Y + dx * s + dy * c);
        }

        private static Vector3d RotateVector3d(Vector3d v, double angleRad)
        {
            double c = Math.Cos(angleRad), s = Math.Sin(angleRad);
            return new Vector3d(v.X * c - v.Y * s, v.X * s + v.Y * c, v.Z);
        }

        /// <summary>
        /// يبحث حول محيط كل فراغ مغلق عن فتحات الأبواب في الجدران (650مم - 2450مم بدون جدار موازٍ)
        /// </summary>
        private static void DetectDoorOpeningsOnEnclosedSpaces(
            List<DetectedArchSpace> spaces,
            List<(Point2d A, Point2d B)> wallSegs,
            List<DetectedArchDoor> doors,
            ArchPlanScanResult res)
        {
            if (wallSegs == null || wallSegs.Count == 0) return;

            foreach (var sp in spaces)
            {
                var poly = sp.Polygon;
                int n = poly.Count;
                if (n < 3) continue;

                for (int i = 0; i < n; i++)
                {
                    Point2d a = poly[i];
                    Point2d b = poly[(i + 1) % n];
                    double edgeLen = a.GetDistanceTo(b);
                    if (edgeLen < 680.0) continue;

                    Vector2d u = (b - a) / edgeLen;
                    Vector3d inward3 = new Vector3d(-u.Y, u.X, 0.0);

                    double startMargin = Math.Min(160.0, edgeLen * 0.15);
                    double endMargin = edgeLen - startMargin;
                    if (endMargin - startMargin < 650.0) continue;

                    double step = 45.0;
                    double gapStartT = -1.0;

                    for (double t = startMargin; t <= endMargin + 1.0; t += step)
                    {
                        bool inGap = false;
                        if (t <= endMargin)
                        {
                            Point2d sample = a + u * t;
                            bool hasWall = HasParallelWallNearPoint(sample, u, wallSegs, maxPerpMm: 290.0);
                            inGap = !hasWall;
                        }

                        if (inGap)
                        {
                            if (gapStartT < 0.0) gapStartT = t;
                        }
                        else if (gapStartT >= 0.0)
                        {
                            double gapEndT = t - step;
                            double gapLen = gapEndT - gapStartT;
                            if (gapLen >= 650.0 && gapLen <= 2450.0)
                            {
                                Point2d pStart = a + u * gapStartT;
                                Point2d pEnd = a + u * gapEndT;
                                Point3d gapMid = new Point3d((pStart.X + pEnd.X) * 0.5, (pStart.Y + pEnd.Y) * 0.5, 0.0);

                                var existing = doors.FirstOrDefault(d => d.Position.DistanceTo(gapMid) < 620.0);
                                if (existing != null)
                                {
                                    if (!sp.ConnectedDoors.Contains(existing))
                                        sp.ConnectedDoors.Add(existing);
                                }
                                else
                                {
                                    var newDoor = new DetectedArchDoor
                                    {
                                        ObjectId = ObjectId.Null,
                                        Position = gapMid,
                                        HingePoint = new Point3d(pStart.X, pStart.Y, 0.0),
                                        StrikePoint = new Point3d(pEnd.X, pEnd.Y, 0.0),
                                        SwingDirection = inward3,
                                        WidthMm = gapLen,
                                        Rotation = Math.Atan2(u.Y, u.X),
                                        BlockName = "WALL_OPENING_DOOR",
                                        LayerName = "WALL-OPENING",
                                        DetectedByGeometry = true
                                    };
                                    doors.Add(newDoor);
                                    sp.ConnectedDoors.Add(newDoor);
                                    res.GeometricDoorsCount++;
                                }
                            }
                            gapStartT = -1.0;
                        }
                    }
                }
            }
        }

        private static bool HasParallelWallNearPoint(
            Point2d pt, Vector2d edgeDir, List<(Point2d A, Point2d B)> wallSegs, double maxPerpMm)
        {
            foreach (var ws in wallSegs)
            {
                double wdx = ws.B.X - ws.A.X;
                double wdy = ws.B.Y - ws.A.Y;
                double wL = Math.Sqrt(wdx * wdx + wdy * wdy);
                if (wL < 90.0) continue;
                double wux = wdx / wL, wuy = wdy / wL;
                if (Math.Abs(edgeDir.X * wuy - edgeDir.Y * wux) > 0.14) continue;

                double perp = Math.Abs((pt.X - ws.A.X) * (-wuy) + (pt.Y - ws.A.Y) * wux);
                if (perp > maxPerpMm) continue;

                double along = (pt.X - ws.A.X) * wux + (pt.Y - ws.A.Y) * wuy;
                if (along >= -65.0 && along <= wL + 65.0)
                    return true;
            }
            return false;
        }

        private static void RecordTextItem(
            Point3d worldPt, double textHeight, string rawText,
            List<(Point2d Pos, string Text)> textItems, ArchPlanScanResult res)
        {
            string t = CleanMText(rawText);
            if (string.IsNullOrWhiteSpace(t)) return;
            textItems.Add((new Point2d(worldPt.X, worldPt.Y), t));

            double h = Math.Max(140.0, textHeight > 10.0 ? textHeight : 220.0);
            double w = Math.Max(450.0, t.Length * h * 0.68);
            res.ExistingTextBoxes.Add(new ArchTextRect
            {
                MinX = worldPt.X - w * 0.55,
                MaxX = worldPt.X + w * 0.55,
                MinY = worldPt.Y - h * 1.15,
                MaxY = worldPt.Y + h * 1.15,
                Text = t
            });
        }

        // =====================================================================
        // 1. الجمع التكراري للعناصر وتفجير البلوكات المعمارية افتراضياً في الذاكرة
        // =====================================================================
        private static void CollectEntityRecursive(
            Transaction tr,
            Entity ent,
            Matrix3d xform,
            int depth,
            List<(Point2d Pos, string Text)> textItems,
            List<DetectedArchSpace> closedPolySpaces,
            List<Seg2D> allSegments,
            List<Arc2D> allArcs,
            List<DetectedArchDoor> doors,
            List<(Point2d A, Point2d B)> doorSeals,
            ArchPlanScanResult res)
        {
            if (ent == null || depth > 3) return;
            string lyr = (ent.Layer ?? "0").ToUpperInvariant();
            if (IsMepGeneratedLayer(lyr)) return;

            if (ent is DBText dt)
            {
                Point3d p = (dt.HorizontalMode != TextHorizontalMode.TextLeft || dt.VerticalMode != TextVerticalMode.TextBase)
                    ? dt.AlignmentPoint : dt.Position;
                RecordTextItem(p.TransformBy(xform), dt.Height, dt.TextString, textItems, res);
            }
            else if (ent is MText mt)
            {
                RecordTextItem(mt.Location.TransformBy(xform), mt.TextHeight, mt.Text, textItems, res);
            }
            else if (ent is BlockReference blk)
            {
                foreach (ObjectId attId in blk.AttributeCollection)
                {
                    if (attId.IsNull || attId.IsErased) continue;
                    if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference att)
                        RecordTextItem(att.Position.TransformBy(xform), att.Height, att.TextString, textItems, res);
                }

                string bName = GetEffectiveBlockName(tr, blk).ToUpperInvariant();
                if (LooksLikeDoor(bName, lyr))
                {
                    Point3d pos = blk.Position.TransformBy(xform);
                    double doorW = 950.0;
                    Point2d sealA, sealB;

                    if (TryExtractDoorBlockSeal(blk, xform, out Point2d sA, out Point2d sB, out double estW))
                    {
                        sealA = sA;
                        sealB = sB;
                        doorW = estW;
                        pos = new Point3d((sA.X + sB.X) * 0.5, (sA.Y + sB.Y) * 0.5, 0.0);
                    }
                    else
                    {
                        double rot = blk.Rotation;
                        Vector2d dir = new Vector2d(Math.Cos(rot), Math.Sin(rot));
                        sealA = new Point2d(pos.X - dir.X * 520.0, pos.Y - dir.Y * 520.0);
                        sealB = new Point2d(pos.X + dir.X * 520.0, pos.Y + dir.Y * 520.0);
                    }

                    if (!doors.Any(d => d.Position.DistanceTo(pos) < 300.0))
                    {
                        doors.Add(new DetectedArchDoor
                        {
                            ObjectId = blk.ObjectId,
                            Position = new Point3d(pos.X, pos.Y, 0.0),
                            HingePoint = new Point3d(sealA.X, sealA.Y, 0.0),
                            StrikePoint = new Point3d(sealB.X, sealB.Y, 0.0),
                            WidthMm = doorW,
                            Rotation = blk.Rotation,
                            BlockName = bName,
                            LayerName = blk.Layer,
                            DetectedByGeometry = false
                        });
                        doorSeals.Add((sealA, sealB));
                    }
                    return;
                }

                if (IsIgnoredNonWallLayer(lyr) || IsIgnoredNonWallLayer(bName)) return;

                try
                {
                    ObjectId btrId = blk.IsDynamicBlock ? blk.DynamicBlockTableRecord : blk.BlockTableRecord;
                    if (!btrId.IsNull && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr && !btr.IsLayout)
                    {
                        Matrix3d childXform = xform * blk.BlockTransform;
                        foreach (ObjectId childId in btr)
                        {
                            if (childId.IsNull || childId.IsErased) continue;
                            Entity childEnt = tr.GetObject(childId, OpenMode.ForRead) as Entity;
                            if (childEnt != null)
                            {
                                CollectEntityRecursive(
                                    tr, childEnt, childXform, depth + 1,
                                    textItems, closedPolySpaces, allSegments, allArcs, doors, doorSeals, res);
                            }
                        }
                    }
                }
                catch { }
            }
            else if (ent is Line ln)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                Point3d p1 = ln.StartPoint.TransformBy(xform);
                Point3d p2 = ln.EndPoint.TransformBy(xform);
                double len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                if (len < 60.0 || len > 300000.0) return;

                bool isConc = LooksLikeConcreteWallLayer(lyr);
                bool isWall = LooksLikeWallLayer(lyr) || isConc;
                if (isWall) res.WallEntityCount++;
                if (isConc) res.ConcreteWallsCount++;
                allSegments.Add(new Seg2D
                {
                    A = new Point2d(p1.X, p1.Y),
                    B = new Point2d(p2.X, p2.Y),
                    Length = len,
                    IsWallLayer = isWall,
                    Layer = lyr
                });
            }
            else if (ent is Circle cir)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                Point3d c3 = cir.Center.TransformBy(xform);
                Point3d rim3 = (cir.Center + new Vector3d(cir.Radius, 0, 0)).TransformBy(xform);
                double r = Math.Sqrt(Math.Pow(rim3.X - c3.X, 2) + Math.Pow(rim3.Y - c3.Y, 2));
                if (r >= 100.0 && r <= 650.0 && (LooksLikeColumnLayer(lyr) || r >= 150.0))
                {
                    AddColumnIfUnique(res.Columns, cir.ObjectId, c3.X - r, c3.Y - r, c3.X + r, c3.Y + r, cir.Layer ?? "0");
                }
            }
            else if (ent is Arc arc)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                try
                {
                    Point3d c3 = arc.Center.TransformBy(xform);
                    Point3d s3 = arc.StartPoint.TransformBy(xform);
                    Point3d e3 = arc.EndPoint.TransformBy(xform);
                    Point2d c2 = new Point2d(c3.X, c3.Y);
                    Point2d s2 = new Point2d(s3.X, s3.Y);
                    Point2d e2 = new Point2d(e3.X, e3.Y);
                    double r = c2.GetDistanceTo(s2);
                    if (r >= 450.0 && r <= 1600.0)
                    {
                        double sa = Math.Atan2(s2.Y - c2.Y, s2.X - c2.X);
                        double ea = Math.Atan2(e2.Y - c2.Y, e2.X - c2.X);
                        double sweep = arc.TotalAngle;
                        allArcs.Add(new Arc2D
                        {
                            Center = c2,
                            Radius = r,
                            StartAngle = sa,
                            EndAngle = ea,
                            SweepAngle = sweep,
                            StartPt = s2,
                            EndPt = e2,
                            Layer = lyr,
                            SourceId = arc.ObjectId
                        });
                    }
                }
                catch { }
            }
            else if (ent is Autodesk.AutoCAD.DatabaseServices.Solid sld)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                bool isWall = LooksLikeWallLayer(lyr) || LooksLikeConcreteWallLayer(lyr);
                if (LooksLikeConcreteWallLayer(lyr)) res.ConcreteWallsCount++;
                Point3d[] pts3 =
                {
                    sld.GetPointAt(0).TransformBy(xform),
                    sld.GetPointAt(1).TransformBy(xform),
                    sld.GetPointAt(3).TransformBy(xform),
                    sld.GetPointAt(2).TransformBy(xform)
                };
                for (int k = 0; k < 4; k++)
                {
                    Point2d a2 = new Point2d(pts3[k].X, pts3[k].Y);
                    Point2d b2 = new Point2d(pts3[(k + 1) % 4].X, pts3[(k + 1) % 4].Y);
                    double len = a2.GetDistanceTo(b2);
                    if (len >= 60.0 && len <= 300000.0)
                        allSegments.Add(new Seg2D { A = a2, B = b2, Length = len, IsWallLayer = isWall, Layer = lyr });
                }
            }
            else if (ent is Hatch hatch)
            {
                // استخراج حدود التهشير الخرساني (AR-CONC / SOLID / ANSI31 على طبقات الخرسانة أو الجدران)
                string pat = (hatch.PatternName ?? "").ToUpperInvariant();
                bool isConcHatch = LooksLikeConcreteWallLayer(lyr) || LooksLikeWallLayer(lyr) ||
                                   pat.Contains("CONC") || pat == "SOLID";
                if (!isConcHatch) return;
                if (LooksLikeConcreteWallLayer(lyr) || pat.Contains("CONC")) res.ConcreteWallsCount++;

                for (int lIdx = 0; lIdx < hatch.NumberOfLoops; lIdx++)
                {
                    try
                    {
                        HatchLoop loop = hatch.GetLoopAt(lIdx);
                        if (loop.IsPolyline && loop.Polyline != null && loop.Polyline.Count >= 2)
                        {
                            int vc = loop.Polyline.Count;
                            for (int i = 0; i < vc; i++)
                            {
                                Point2d pa = loop.Polyline[i].Vertex;
                                Point2d pb = loop.Polyline[(i + 1) % vc].Vertex;
                                Point3d p1 = new Point3d(pa.X, pa.Y, 0.0).TransformBy(xform);
                                Point3d p2 = new Point3d(pb.X, pb.Y, 0.0).TransformBy(xform);
                                double len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                                if (len >= 80.0 && len <= 300000.0)
                                    allSegments.Add(new Seg2D { A = new Point2d(p1.X, p1.Y), B = new Point2d(p2.X, p2.Y), Length = len, IsWallLayer = true, Layer = lyr });
                            }
                        }
                        else if (loop.Curves != null)
                        {
                            foreach (Curve2d cv in loop.Curves)
                            {
                                Point3d p1 = new Point3d(cv.StartPoint.X, cv.StartPoint.Y, 0.0).TransformBy(xform);
                                Point3d p2 = new Point3d(cv.EndPoint.X, cv.EndPoint.Y, 0.0).TransformBy(xform);
                                double len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                                if (len >= 80.0 && len <= 300000.0)
                                    allSegments.Add(new Seg2D { A = new Point2d(p1.X, p1.Y), B = new Point2d(p2.X, p2.Y), Length = len, IsWallLayer = true, Layer = lyr });
                            }
                        }
                    }
                    catch { }
                }
            }
            else if (ent is DbPolyline pl)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                if (pl.NumberOfVertices < 2) return;

                bool isConc = LooksLikeConcreteWallLayer(lyr);
                bool isWall = LooksLikeWallLayer(lyr) || isConc;
                if (isWall) res.WallEntityCount++;
                if (isConc) res.ConcreteWallsCount++;

                int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                for (int i = 0; i < segCount; i++)
                {
                    SegmentType st = pl.GetSegmentType(i);
                    if (st == SegmentType.Arc)
                    {
                        CircularArc2d ca = pl.GetArcSegment2dAt(i);
                        Point3d c3 = new Point3d(ca.Center.X, ca.Center.Y, 0.0).TransformBy(xform);
                        Point3d s3 = new Point3d(ca.StartPoint.X, ca.StartPoint.Y, 0.0).TransformBy(xform);
                        Point3d e3 = new Point3d(ca.EndPoint.X, ca.EndPoint.Y, 0.0).TransformBy(xform);
                        Point2d c2 = new Point2d(c3.X, c3.Y);
                        Point2d s2 = new Point2d(s3.X, s3.Y);
                        Point2d e2 = new Point2d(e3.X, e3.Y);
                        double r = c2.GetDistanceTo(s2);
                        double sweep = Math.Abs(ca.EndAngle - ca.StartAngle);
                        if (r >= 450.0 && r <= 1600.0 && sweep >= 0.9 && sweep <= 2.3)
                        {
                            allArcs.Add(new Arc2D
                            {
                                Center = c2, Radius = r,
                                StartAngle = ca.StartAngle, EndAngle = ca.EndAngle, SweepAngle = sweep,
                                StartPt = s2, EndPt = e2, Layer = lyr, SourceId = pl.ObjectId
                            });
                        }
                    }
                    else
                    {
                        Point2d pa2 = pl.GetPoint2dAt(i);
                        Point2d pb2 = pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices);
                        Point3d p1 = new Point3d(pa2.X, pa2.Y, 0.0).TransformBy(xform);
                        Point3d p2 = new Point3d(pb2.X, pb2.Y, 0.0).TransformBy(xform);
                        double len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                        if (len >= 60.0 && len <= 300000.0)
                        {
                            Point2d a2 = new Point2d(p1.X, p1.Y);
                            Point2d b2 = new Point2d(p2.X, p2.Y);
                            double segW = Math.Max(pl.GetStartWidthAt(i), pl.GetEndWidthAt(i));
                            if (segW >= 90.0 && segW <= 450.0)
                            {
                                Vector2d dir2 = (b2 - a2) / len;
                                Vector2d perp2 = new Vector2d(-dir2.Y, dir2.X) * (segW * 0.5);
                                allSegments.Add(new Seg2D { A = a2 + perp2, B = b2 + perp2, Length = len, IsWallLayer = true, Layer = lyr });
                                allSegments.Add(new Seg2D { A = a2 - perp2, B = b2 - perp2, Length = len, IsWallLayer = true, Layer = lyr });
                                res.ConcreteWallsCount++;
                            }
                            else
                            {
                                allSegments.Add(new Seg2D
                                {
                                    A = a2,
                                    B = b2,
                                    Length = len,
                                    IsWallLayer = isWall,
                                    Layer = lyr
                                });
                            }
                        }
                    }
                }

                if (pl.NumberOfVertices >= 3)
                {
                    bool isClosed = pl.Closed || pl.StartPoint.DistanceTo(pl.EndPoint) <= 50.0;
                    if (isClosed)
                    {
                        var rawPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                        var poly = rawPoly.Select(pt =>
                        {
                            Point3d tp = new Point3d(pt.X, pt.Y, 0.0).TransformBy(xform);
                            return new Point2d(tp.X, tp.Y);
                        }).ToList();

                        double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(poly);
                        SprinklerPolygonCalculator.GetBounds(poly, out double cMinX, out double cMinY, out double cMaxX, out double cMaxY);
                        double cwMm = cMaxX - cMinX;
                        double chMm = cMaxY - cMinY;
                        if (areaM2 >= 0.03 && areaM2 <= 1.45 &&
                            cwMm >= 160.0 && cwMm <= 1350.0 && chMm >= 160.0 && chMm <= 1350.0 &&
                            (LooksLikeColumnLayer(lyr) || (Math.Max(cwMm, chMm) / Math.Max(1.0, Math.Min(cwMm, chMm)) <= 4.5)))
                        {
                            AddColumnIfUnique(res.Columns, pl.ObjectId, cMinX, cMinY, cMaxX, cMaxY, pl.Layer ?? "0", poly);
                        }
                        else if (areaM2 >= 1.5 && areaM2 <= 50000.0)
                        {
                            SprinklerPolygonCalculator.GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);
                            double cx = (minX + maxX) * 0.5;
                            double cy = (minY + maxY) * 0.5;
                            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(cx, cy), poly))
                            {
                                cx = poly.Average(p => p.X);
                                cy = poly.Average(p => p.Y);
                            }

                            closedPolySpaces.Add(new DetectedArchSpace
                            {
                                PolylineId = pl.ObjectId,
                                Polygon = poly,
                                Centroid = new Point3d(cx, cy, 0.0),
                                MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                                AreaM2 = areaM2,
                                LayerName = pl.Layer ?? "0",
                                IsAutoExtracted = false
                            });
                        }
                    }
                }
            }
        }

        // =====================================================================
        // 2. كشف الأبواب الحقيقية وعزل ضلف الأبواب (Single & Double-Line Leaves) عن الجدران
        // =====================================================================
        private static HashSet<int> DetectGeometricDoorsAndRemoveLeaves(
            List<Arc2D> arcs,
            List<Seg2D> segments,
            List<DetectedArchDoor> doors,
            List<(Point2d A, Point2d B)> doorSeals,
            ArchPlanScanResult res)
        {
            var doorLeafIndices = new HashSet<int>();
            double minSweep = 26.0 * Math.PI / 180.0;
            double maxSweep = 138.0 * Math.PI / 180.0;

            foreach (var arc in arcs)
            {
                // تجاهل أقواس كابينات دورات المياه الصغيرة (550-700مم) — أبواب الغرف >= 720مم
                if (arc.Radius < 640.0 || arc.Radius > 1550.0) continue;
                if (arc.SweepAngle < minSweep || arc.SweepAngle > maxSweep) continue;

                // 1) رصد ضلفة الباب المفتوحة (خط مفرد أو خطان متوازيان بسمك 20-80مم وطول ~ R) وعزلها من الجدران
                bool leafIsStart = false;
                bool leafIsEnd = false;

                for (int idx = 0; idx < segments.Count; idx++)
                {
                    var seg = segments[idx];
                    if (seg.Length >= arc.Radius * 0.80 && seg.Length <= arc.Radius * 1.15)
                    {
                        bool aNearC = seg.A.GetDistanceTo(arc.Center) < 130.0;
                        bool bNearC = seg.B.GetDistanceTo(arc.Center) < 130.0;
                        if (aNearC || bNearC)
                        {
                            Point2d farPt = aNearC ? seg.B : seg.A;
                            if (farPt.GetDistanceTo(arc.StartPt) < 165.0)
                            {
                                leafIsStart = true;
                                doorLeafIndices.Add(idx);
                            }
                            if (farPt.GetDistanceTo(arc.EndPt) < 165.0)
                            {
                                leafIsEnd = true;
                                doorLeafIndices.Add(idx);
                            }
                        }
                    }
                    else if (seg.Length <= 105.0)
                    {
                        // قفلة طرف ضلفة الباب المزدوجة (40-80مم) عند طرف القوس أو المفصلة
                        if (seg.A.GetDistanceTo(arc.StartPt) < 135.0 || seg.B.GetDistanceTo(arc.StartPt) < 135.0 ||
                            seg.A.GetDistanceTo(arc.EndPt) < 135.0 || seg.B.GetDistanceTo(arc.EndPt) < 135.0)
                        {
                            doorLeafIndices.Add(idx);
                        }
                    }
                }

                // 2) تحديد عتبة الباب الحقيقية (Threshold):
                // إذا رُصدت ضلفة الباب عند StartPt فعتبة الباب هي EndPt قطعاً (والعكس) — بدون أي تجاوز!
                Point2d strike;
                if (leafIsStart && !leafIsEnd)
                {
                    strike = arc.EndPt;
                }
                else if (leafIsEnd && !leafIsStart)
                {
                    strike = arc.StartPt;
                }
                else
                {
                    int startWallScore = ScoreThresholdCollinearityWithWalls(arc.Center, arc.StartPt, segments, doorLeafIndices);
                    int endWallScore = ScoreThresholdCollinearityWithWalls(arc.Center, arc.EndPt, segments, doorLeafIndices);
                    if (startWallScore > endWallScore)
                        strike = arc.StartPt;
                    else if (endWallScore > startWallScore)
                        strike = arc.EndPt;
                    else
                    {
                        double dStartWall = MinDistToAnySegmentEndpoint(arc.StartPt, segments, doorLeafIndices);
                        double dEndWall = MinDistToAnySegmentEndpoint(arc.EndPt, segments, doorLeafIndices);
                        strike = dStartWall <= dEndWall ? arc.StartPt : arc.EndPt;
                    }
                }

                // دائرة الباب في منتصف عتبة الفتحة المعمارية بين الحلقين
                Point3d doorMid = new Point3d((arc.Center.X + strike.X) * 0.5, (arc.Center.Y + strike.Y) * 0.5, 0.0);
                double rot = Math.Atan2(strike.Y - arc.Center.Y, strike.X - arc.Center.X);

                // حساب اتجاه فتح الباب (SwingDirection) من منتصف قوس حركة الباب
                double midAng = arc.StartAngle + (arc.SweepAngle * 0.5);
                Point2d arcMid = new Point2d(
                    arc.Center.X + arc.Radius * Math.Cos(midAng),
                    arc.Center.Y + arc.Radius * Math.Sin(midAng));
                // التحقق أن arcMid يقع فعلاً بين StartPt و EndPt وليس في الاتجاه المعاكس
                Point2d chordMid = new Point2d((arc.StartPt.X + arc.EndPt.X) * 0.5, (arc.StartPt.Y + arc.EndPt.Y) * 0.5);
                Vector2d swingVec2 = chordMid - arc.Center;
                if (swingVec2.Length < 10.0) swingVec2 = arcMid - new Point2d(doorMid.X, doorMid.Y);
                Vector2d threshDir = strike - arc.Center;
                Vector3d swingDir3 = Vector3d.XAxis;
                if (threshDir.Length > 10.0)
                {
                    Vector2d tu = threshDir.GetNormal();
                    Vector2d perpA = new Vector2d(-tu.Y, tu.X);
                    Vector2d perpB = new Vector2d(tu.Y, -tu.X);
                    Vector2d chosenPerp = swingVec2.DotProduct(perpA) >= swingVec2.DotProduct(perpB) ? perpA : perpB;
                    swingDir3 = new Vector3d(chosenPerp.X, chosenPerp.Y, 0.0);
                }

                Vector2d dir = strike - arc.Center;
                double dLen = dir.Length;
                if (dLen > 100.0)
                {
                    Vector2d u = dir / dLen;
                    Point2d sealA = arc.Center - u * 150.0;
                    Point2d sealB = strike + u * 150.0;
                    doorSeals.Add((sealA, sealB));
                }

                if (!doors.Any(d => d.Position.DistanceTo(doorMid) < 320.0))
                {
                    doors.Add(new DetectedArchDoor
                    {
                        ObjectId = arc.SourceId,
                        Position = doorMid,
                        HingePoint = new Point3d(arc.Center.X, arc.Center.Y, 0.0),
                        StrikePoint = new Point3d(strike.X, strike.Y, 0.0),
                        SwingDirection = swingDir3,
                        WidthMm = arc.Radius,
                        Rotation = rot,
                        BlockName = "GEOM_DOOR_ARC",
                        LayerName = arc.Layer,
                        DetectedByGeometry = true
                    });
                    res.GeometricDoorsCount++;
                }
            }

            return doorLeafIndices;
        }

        private static int ScoreThresholdCollinearityWithWalls(
            Point2d hinge, Point2d candStrike, List<Seg2D> segs, HashSet<int> ignoredLeafIndices)
        {
            Vector2d v = candStrike - hinge;
            double len = v.Length;
            if (len < 100.0) return 0;
            Vector2d u = v / len;
            int score = 0;

            for (int i = 0; i < segs.Count; i++)
            {
                if (ignoredLeafIndices.Contains(i)) continue;
                var s = segs[i];
                if (s.Length < 120.0) continue;
                Vector2d wu = (s.B - s.A) / s.Length;
                if (Math.Abs(u.X * wu.Y - u.Y * wu.X) > 0.08) continue;

                double perp = Math.Abs((s.A.X - hinge.X) * (-u.Y) + (s.A.Y - hinge.Y) * u.X);
                if (perp > 140.0) continue;

                double dHinge = Math.Min(s.A.GetDistanceTo(hinge), s.B.GetDistanceTo(hinge));
                double dStrike = Math.Min(s.A.GetDistanceTo(candStrike), s.B.GetDistanceTo(candStrike));
                if (dHinge < 350.0) score += 2;
                if (dStrike < 350.0) score += 2;
            }
            return score;
        }

        private static double MinDistToAnySegmentEndpoint(Point2d pt, List<Seg2D> segs, HashSet<int> ignoredLeafIndices)
        {
            double best = double.MaxValue;
            for (int i = 0; i < segs.Count; i++)
            {
                if (ignoredLeafIndices.Contains(i)) continue;
                var s = segs[i];
                if (s.Length < 250.0) continue;
                double d1 = pt.GetDistanceTo(s.A);
                if (d1 < best) best = d1;
                double d2 = pt.GetDistanceTo(s.B);
                if (d2 < best) best = d2;
            }
            return best;
        }

        private static bool LooksLikeWindowOrGlazingLayer(string upperLayer)
        {
            return upperLayer.Contains("WIND") || upperLayer.Contains("GLAZ") ||
                   upperLayer.Contains("CURTAIN") || upperLayer.Contains("SILL") ||
                   upperLayer.Contains("شباك") || upperLayer.Contains("شبابيك") || upperLayer.Contains("زجاج");
        }

        // =====================================================================
        // 3. استخراج الغرف والطرقات من الخطوط المفككة + إغلاق الشبابيك + طرد تجاويف الجدران والهواء الخارجي
        // =====================================================================
        private static List<DetectedArchSpace> ExtractSpacesFromLooseLines(
            List<Seg2D> allSegments,
            HashSet<int> doorLeafIndices,
            List<(Point2d A, Point2d B)> doorSeals,
            int knownDoorsCount,
            ArchPlanScanResult scanResultOut,
            out DetectedArchSpace outerFloorOut)
        {
            outerFloorOut = null;
            var result = new List<DetectedArchSpace>();
            if (allSegments.Count < 4) return result;

            // استبعاد ضلف الأبواب، والاحتفاظ بالجدران + الشبابيك/الواجهات الزجاجية لإغلاق الغلاف الخارجي للمبنى تماماً!
            var cleanSegments = new List<Seg2D>();
            for (int i = 0; i < allSegments.Count; i++)
            {
                if (!doorLeafIndices.Contains(i))
                    cleanSegments.Add(allSegments[i]);
            }

            var wallAndWindowSegs = cleanSegments
                .Where(s => (s.IsWallLayer || LooksLikeWindowOrGlazingLayer(s.Layer)) && s.Length >= 90.0)
                .ToList();

            var barrierSegs = wallAndWindowSegs.Count >= 12
                ? wallAndWindowSegs
                : cleanSegments.Where(s => s.Length >= 150.0).ToList();

            if (barrierSegs.Count < 4) return result;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var s in barrierSegs)
            {
                if (s.A.X < minX) minX = s.A.X; if (s.B.X < minX) minX = s.B.X;
                if (s.A.Y < minY) minY = s.A.Y; if (s.B.Y < minY) minY = s.B.Y;
                if (s.A.X > maxX) maxX = s.A.X; if (s.B.X > maxX) maxX = s.B.X;
                if (s.A.Y > maxY) maxY = s.A.Y; if (s.B.Y > maxY) maxY = s.B.Y;
            }

            double spanX = maxX - minX;
            double spanY = maxY - minY;
            if (spanX < 1500.0 || spanY < 1500.0 || spanX > 250000.0 || spanY > 250000.0)
                return result;

            // نستخدم سد الفجوات فقط إذا كان المخطط خالياً تماماً من بلوكات أو أقواس الأبواب (حتى لا نغلق فتحات الواجهة الخارجية!)
            var extraGapSeals = knownDoorsCount == 0
                ? FindCollinearDoorwayGaps(barrierSegs)
                : new List<(Point2d A, Point2d B)>();

            double pad = 500.0;
            double gMinX = minX - pad;
            double gMinY = minY - pad;
            double gW = spanX + 2.0 * pad;
            double gH = spanY + 2.0 * pad;

            double cell = Math.Max(55.0, Math.Min(85.0, Math.Max(gW, gH) / 420.0));
            int nx = Math.Min(450, (int)Math.Ceiling(gW / cell) + 2);
            int ny = Math.Min(450, (int)Math.Ceiling(gH / cell) + 2);
            cell = Math.Max(gW / (nx - 2), gH / (ny - 2));

            var grid = new byte[ny, nx];

            void RasterizeThin(Point2d a, Point2d b)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double L = Math.Sqrt(dx * dx + dy * dy);
                int steps = Math.Max(1, (int)Math.Ceiling(L / (cell * 0.35)));
                for (int k = 0; k <= steps; k++)
                {
                    double t = (double)k / steps;
                    int c = (int)((a.X + dx * t - gMinX) / cell);
                    int r = (int)((a.Y + dy * t - gMinY) / cell);
                    if (r >= 0 && r < ny && c >= 0 && c < nx)
                        grid[r, c] = 1;
                }
            }

            foreach (var s in barrierSegs) RasterizeThin(s.A, s.B);
            foreach (var ds in doorSeals) RasterizeThin(ds.A, ds.B);
            foreach (var gs in extraGapSeals) RasterizeThin(gs.A, gs.B);

            // 1. Flood-Fill من الحواف الخارجية لفصل الهواء الخارجي عن داخل المبنى
            var label = new int[ny, nx];
            var queue = new Queue<(int R, int C)>();

            void EnqueueBorder(int r, int c)
            {
                if (grid[r, c] == 0 && label[r, c] == 0)
                {
                    label[r, c] = -1;
                    queue.Enqueue((r, c));
                }
            }
            for (int c = 0; c < nx; c++) { EnqueueBorder(0, c); EnqueueBorder(ny - 1, c); }
            for (int r = 0; r < ny; r++) { EnqueueBorder(r, 0); EnqueueBorder(r, nx - 1); }

            int[] dr4 = { -1, 1, 0, 0 };
            int[] dc4 = { 0, 0, -1, 1 };

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                for (int m = 0; m < 4; m++)
                {
                    int nr = cur.R + dr4[m], nc = cur.C + dc4[m];
                    if (nr >= 0 && nr < ny && nc >= 0 && nc < nx && grid[nr, nc] == 0 && label[nr, nc] == 0)
                    {
                        label[nr, nc] = -1;
                        queue.Enqueue((nr, nc));
                    }
                }
            }

            // 2. حساب خريطة المسافة إلى أقرب جدار/خارج (Distance Transform) لطرد تجاويف الجدران 200مم والشرائط الضيقة
            var wallDist = new int[ny, nx];
            for (int r = 0; r < ny; r++)
                for (int c = 0; c < nx; c++)
                    wallDist[r, c] = (grid[r, c] == 1 || label[r, c] == -1) ? 0 : 9999;

            for (int r = 1; r < ny - 1; r++)
            {
                for (int c = 1; c < nx - 1; c++)
                {
                    if (wallDist[r, c] == 0) continue;
                    int m = Math.Min(wallDist[r - 1, c], wallDist[r, c - 1]);
                    m = Math.Min(m, Math.Min(wallDist[r - 1, c - 1], wallDist[r - 1, c + 1]));
                    wallDist[r, c] = m + 1;
                }
            }
            for (int r = ny - 2; r >= 1; r--)
            {
                for (int c = nx - 2; c >= 1; c--)
                {
                    if (wallDist[r, c] == 0) continue;
                    int m = Math.Min(wallDist[r + 1, c], wallDist[r, c + 1]);
                    m = Math.Min(m, Math.Min(wallDist[r + 1, c + 1], wallDist[r + 1, c - 1]));
                    if (m + 1 < wallDist[r, c]) wallDist[r, c] = m + 1;
                }
            }

            // 3. دمج الجدران على استقامة واحدة قبل اللصق لضمان استقامة حواف الغرف الطويلة 100%
            var mergedWalls = MergeCollinearWallSegments(barrierSegs);
            if (scanResultOut != null)
            {
                foreach (var mw in mergedWalls)
                    scanResultOut.WallSegments.Add((mw.A, mw.B));
            }

            // 4. استخراج الغرف الحقيقية فقط (رفض أي تجويف جداري أو شريط خارجي عرضه الصافي < 800مم)
            int curId = 0;
            for (int r = 1; r < ny - 1; r++)
            {
                for (int c = 1; c < nx - 1; c++)
                {
                    if (grid[r, c] != 0 || label[r, c] != 0) continue;

                    curId++;
                    var comp = new List<(int R, int C)>();
                    label[r, c] = curId;
                    queue.Enqueue((r, c));
                    int maxInscribedSteps = 0;

                    while (queue.Count > 0)
                    {
                        var cur = queue.Dequeue();
                        comp.Add(cur);
                        if (wallDist[cur.R, cur.C] > maxInscribedSteps)
                            maxInscribedSteps = wallDist[cur.R, cur.C];

                        for (int m = 0; m < 4; m++)
                        {
                            int nr = cur.R + dr4[m], nc = cur.C + dc4[m];
                            if (nr >= 0 && nr < ny && nc >= 0 && nc < nx && grid[nr, nc] == 0 && label[nr, nc] == 0)
                            {
                                label[nr, nc] = curId;
                                queue.Enqueue((nr, nc));
                            }
                        }
                    }

                    double rawAreaM2 = (comp.Count * cell * cell) / 1000000.0;
                    double maxClearWidthMm = (maxInscribedSteps * 2 - 1) * cell;
                    if (rawAreaM2 < 1.8 || maxClearWidthMm < 800.0)
                        continue; // طرد تجاويف الجدران المزدوجة (200-350مم) والشرائط الخارجية الضيقة!

                    var rawPoly = TraceOuterContourCcw(comp, gMinX, gMinY, cell);
                    if (rawPoly.Count < 3) continue;

                    // لصق حواف المضلع على الوجه الداخلي للجدار (Inner Face Snapping) بدون القفز للوجه الخارجي
                    var poly = SnapPolygonEdgesToInnerWalls(rawPoly, mergedWalls, maxOutwardSnapMm: 250.0);
                    if (poly.Count < 3) poly = rawPoly;

                    double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(poly);
                    if (areaM2 < 1.8 || areaM2 > 50000.0) continue;

                    SprinklerPolygonCalculator.GetBounds(poly, out double bx1, out double by1, out double bx2, out double by2);
                    double avgX = gMinX + (comp.Average(p => p.C) + 0.5) * cell;
                    double avgY = gMinY + (comp.Average(p => p.R) + 0.5) * cell;
                    if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(avgX, avgY), poly))
                    {
                        var midCell = comp[comp.Count / 2];
                        avgX = gMinX + (midCell.C + 0.5) * cell;
                        avgY = gMinY + (midCell.R + 0.5) * cell;
                    }

                    result.Add(new DetectedArchSpace
                    {
                        PolylineId = ObjectId.Null,
                        Polygon = poly,
                        Centroid = new Point3d(avgX, avgY, 0.0),
                        MinX = bx1, MinY = by1, MaxX = bx2, MaxY = by2,
                        AreaM2 = areaM2,
                        LayerName = "LOOSE-LINES",
                        IsAutoExtracted = true
                    });
                }
            }

            if (result.Count > 0)
            {
                var allInteriorAndWalls = new List<(int R, int C)>();
                for (int r = 1; r < ny - 1; r++)
                    for (int c = 1; c < nx - 1; c++)
                        if (label[r, c] != -1) allInteriorAndWalls.Add((r, c));

                if (allInteriorAndWalls.Count > 10)
                {
                    var rawOuter = TraceOuterContourCcw(allInteriorAndWalls, gMinX, gMinY, cell);
                    var outerPoly = SnapPolygonEdgesToInnerWalls(rawOuter, mergedWalls, maxOutwardSnapMm: 250.0);
                    if (outerPoly.Count >= 3)
                    {
                        SprinklerPolygonCalculator.GetBounds(outerPoly, out double ox1, out double oy1, out double ox2, out double oy2);
                        outerFloorOut = new DetectedArchSpace
                        {
                            Polygon = outerPoly,
                            Centroid = new Point3d((ox1 + ox2) * 0.5, (oy1 + oy2) * 0.5, 0.0),
                            MinX = ox1, MinY = oy1, MaxX = ox2, MaxY = oy2,
                            AreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(outerPoly),
                            Kind = ArchSpaceKind.OuterFloorBoundary,
                            CleanTitle = "FLOOR BOUNDARY",
                            IsAutoExtracted = true
                        };
                    }
                }
            }

            return result;
        }

        private static List<Seg2D> MergeCollinearWallSegments(List<Seg2D> segs)
        {
            var merged = new List<Seg2D>();
            var used = new bool[segs.Count];

            for (int i = 0; i < segs.Count; i++)
            {
                if (used[i]) continue;
                var baseSeg = segs[i];
                if (baseSeg.Length < 80.0) { used[i] = true; continue; }

                double ux = (baseSeg.B.X - baseSeg.A.X) / baseSeg.Length;
                double uy = (baseSeg.B.Y - baseSeg.A.Y) / baseSeg.Length;
                double minT = 0.0;
                double maxT = baseSeg.Length;
                bool isWall = baseSeg.IsWallLayer;
                used[i] = true;

                bool grew = true;
                while (grew)
                {
                    grew = false;
                    for (int j = 0; j < segs.Count; j++)
                    {
                        if (used[j]) continue;
                        var cand = segs[j];
                        if (cand.Length < 80.0) continue;
                        double cux = (cand.B.X - cand.A.X) / cand.Length;
                        double cuy = (cand.B.Y - cand.A.Y) / cand.Length;
                        if (Math.Abs(ux * cuy - uy * cux) > 0.03) continue;

                        double perp = Math.Abs((cand.A.X - baseSeg.A.X) * (-uy) + (cand.A.Y - baseSeg.A.Y) * ux);
                        if (perp > 18.0) continue;

                        double t1 = (cand.A.X - baseSeg.A.X) * ux + (cand.A.Y - baseSeg.A.Y) * uy;
                        double t2 = (cand.B.X - baseSeg.A.X) * ux + (cand.B.Y - baseSeg.A.Y) * uy;
                        double cMin = Math.Min(t1, t2);
                        double cMax = Math.Max(t1, t2);

                        // دمج القطع المتصلة أو المفصولة بفتحة باب/عمود حتى 1450مم
                        if (cMin <= maxT + 1450.0 && cMax >= minT - 1450.0)
                        {
                            if (cMin < minT) minT = cMin;
                            if (cMax > maxT) maxT = cMax;
                            if (cand.IsWallLayer) isWall = true;
                            used[j] = true;
                            grew = true;
                        }
                    }
                }

                Point2d pA = new Point2d(baseSeg.A.X + ux * minT, baseSeg.A.Y + uy * minT);
                Point2d pB = new Point2d(baseSeg.A.X + ux * maxT, baseSeg.A.Y + uy * maxT);
                merged.Add(new Seg2D
                {
                    A = pA, B = pB, Length = maxT - minT, IsWallLayer = isWall, Layer = baseSeg.Layer
                });
            }

            return merged;
        }

        /// <summary>
        /// يلصق كل ضلع من المضلع (CCW) بأي زاوية كانت (0° أو 30° أو 45° أو 60° أو مبنى مختلط الزوايا)
        /// على الوجه الداخلي (Inner Face) لأقرب جدار معماري موازٍ له بدقة ملليمترية!
        /// </summary>
        private static List<Point2d> SnapPolygonEdgesToInnerWalls(
            List<Point2d> poly, List<Seg2D> wallSegs, double maxOutwardSnapMm)
        {
            if (poly == null || poly.Count < 3 || wallSegs == null || wallSegs.Count == 0)
                return poly;

            // تصفية خطوط التهشير المفككة القصيرة جداً داخل الجدران (< 240مم) للاعتماد على خطوط الجدران الحقيقية
            var structuralWalls = wallSegs.Where(w => w.Length >= 240.0).ToList();
            if (structuralWalls.Count < 4) structuralWalls = wallSegs;

            // 1. دمج الأضلاع القصيرة جداً (< 120مم)
            var cleaned = new List<Point2d>(poly);
            for (int pass = 0; pass < 2; pass++)
            {
                if (cleaned.Count <= 4) break;
                var nextPass = new List<Point2d>();
                int n0 = cleaned.Count;
                for (int i = 0; i < n0; i++)
                {
                    Point2d p = cleaned[i];
                    Point2d nxt = cleaned[(i + 1) % n0];
                    if (p.GetDistanceTo(nxt) < 120.0 && n0 - nextPass.Count > 4)
                        continue;
                    nextPass.Add(p);
                }
                cleaned = nextPass;
            }

            int n = cleaned.Count;
            if (n < 3) return poly;

            var edgeLines = new List<(Point2d ProjPt, double Ux, double Uy, Point2d OrigStart)>();

            for (int i = 0; i < n; i++)
            {
                Point2d a = cleaned[i];
                Point2d b = cleaned[(i + 1) % n];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double L = Math.Sqrt(dx * dx + dy * dy);
                if (L < 25.0) continue;
                double ux = dx / L, uy = dy / L;

                // الحفاظ على الزاوية الفعلية الدقيقة للضلع من 1° إلى 180° بدون إجبارها على 0° أو 90°

                // للمضلع CCW، المتجه العمودي للخارج (من داخل الغرفة نحو الجدار) هو (uy, -ux)
                double outNx = uy;
                double outNy = -ux;

                Point2d mid = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                Point2d bestProjPt = mid;
                double bestUx = ux, bestUy = uy;
                double bestScore = double.MaxValue;

                foreach (var ws in structuralWalls)
                {
                    if (ws.Length < 140.0) continue;
                    double wux = (ws.B.X - ws.A.X) / ws.Length;
                    double wuy = (ws.B.Y - ws.A.Y) / ws.Length;
                    if (ux * wux + uy * wuy < 0.0)
                    {
                        wux = -wux;
                        wuy = -wuy;
                    }

                    // التوازي ضمن ~8 درجات لأي زاوية (0°, 30°, 45°, 60°, إلخ)
                    if (Math.Abs(ux * wuy - uy * wux) > 0.14) continue;

                    double tA = (a.X - ws.A.X) * wux + (a.Y - ws.A.Y) * wuy;
                    double tB = (b.X - ws.A.X) * wux + (b.Y - ws.A.Y) * wuy;
                    double wT1 = 0.0;
                    double wT2 = (ws.B.X - ws.A.X) * wux + (ws.B.Y - ws.A.Y) * wuy;
                    if (wT1 > wT2) { double tmp = wT1; wT1 = wT2; wT2 = tmp; }

                    double overlap = Math.Min(wT2, Math.Max(tA, tB)) - Math.Max(wT1, Math.Min(tA, tB));
                    if (overlap < Math.Min(150.0, L * 0.25)) continue;

                    // المسافة الموقّعة باتجاه الخارج (+ = نحو الجدار، - = داخل الغرفة)
                    double signedOut = (ws.A.X - mid.X) * outNx + (ws.A.Y - mid.Y) * outNy;
                    if (signedOut < -55.0 || signedOut > maxOutwardSnapMm) continue;

                    double layerPenalty = ws.IsWallLayer ? 0.0 : 155.0;
                    double score = Math.Abs(signedOut - 35.0) + layerPenalty;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        double tMid = (mid.X - ws.A.X) * wux + (mid.Y - ws.A.Y) * wuy;
                        bestProjPt = new Point2d(ws.A.X + tMid * wux, ws.A.Y + tMid * wuy);
                        bestUx = wux;
                        bestUy = wuy;
                    }
                }

                edgeLines.Add((bestProjPt, bestUx, bestUy, a));
            }

            int m = edgeLines.Count;
            if (m < 3) return cleaned;

            var snapped = new List<Point2d>(m);
            for (int i = 0; i < m; i++)
            {
                var prev = edgeLines[(i - 1 + m) % m];
                var curr = edgeLines[i];
                double det = prev.Ux * curr.Uy - prev.Uy * curr.Ux;
                if (Math.Abs(det) < 1e-3)
                {
                    snapped.Add(curr.OrigStart);
                }
                else
                {
                    double rx = curr.ProjPt.X - prev.ProjPt.X;
                    double ry = curr.ProjPt.Y - prev.ProjPt.Y;
                    double t = (rx * curr.Uy - ry * curr.Ux) / det;
                    Point2d inter = new Point2d(prev.ProjPt.X + t * prev.Ux, prev.ProjPt.Y + t * prev.Uy);
                    snapped.Add(inter.GetDistanceTo(curr.OrigStart) <= 720.0 ? inter : curr.OrigStart);
                }
            }

            var finalPts = new List<Point2d>();
            int fn = snapped.Count;
            for (int i = 0; i < fn; i++)
            {
                Point2d prev = snapped[(i - 1 + fn) % fn];
                Point2d curr = snapped[i];
                Point2d nxt = snapped[(i + 1) % fn];
                if (curr.GetDistanceTo(nxt) < 25.0) continue;
                Vector2d v1 = curr - prev;
                Vector2d v2 = nxt - curr;
                if (v1.Length > 10.0 && v2.Length > 10.0 &&
                    Math.Abs((v1.X * v2.Y - v1.Y * v2.X) / (v1.Length * v2.Length)) < 0.025)
                    continue;
                finalPts.Add(curr);
            }

            return finalPts.Count >= 3 ? finalPts : cleaned;
        }

        private static List<(Point2d A, Point2d B)> FindCollinearDoorwayGaps(List<Seg2D> wallSegs)
        {
            var bridges = new List<(Point2d A, Point2d B)>();
            if (wallSegs.Count > 1400) return bridges;

            var longWalls = wallSegs.Where(s => s.Length >= 420.0).ToList();
            for (int i = 0; i < longWalls.Count; i++)
            {
                var w1 = longWalls[i];
                Vector2d d1 = (w1.B - w1.A) / w1.Length;

                for (int j = i + 1; j < longWalls.Count; j++)
                {
                    var w2 = longWalls[j];
                    Vector2d d2 = (w2.B - w2.A) / w2.Length;
                    if (Math.Abs(d1.X * d2.Y - d1.Y * d2.X) > 0.06) continue;

                    Vector2d diff = w2.A - w1.A;
                    double perpDist = Math.Abs(diff.X * (-d1.Y) + diff.Y * d1.X);
                    if (perpDist > 75.0) continue;

                    Point2d[] pts1 = { w1.A, w1.B };
                    Point2d[] pts2 = { w2.A, w2.B };
                    double bestGap = double.MaxValue;
                    Point2d bestP1 = w1.A, bestP2 = w2.A;

                    foreach (var p1 in pts1)
                    {
                        foreach (var p2 in pts2)
                        {
                            double g = p1.GetDistanceTo(p2);
                            if (g < bestGap) { bestGap = g; bestP1 = p1; bestP2 = p2; }
                        }
                    }

                    if (bestGap >= 650.0 && bestGap <= 1350.0)
                    {
                        double maxSpan = Math.Max(w1.A.GetDistanceTo(w2.B), Math.Max(w1.B.GetDistanceTo(w2.A), Math.Max(w1.A.GetDistanceTo(w2.A), w1.B.GetDistanceTo(w2.B))));
                        if (maxSpan >= w1.Length + w2.Length + bestGap * 0.65)
                        {
                            bridges.Add((bestP1, bestP2));
                        }
                    }
                }
            }
            return bridges;
        }

        private static List<Point2d> TraceOuterContourCcw(
            List<(int R, int C)> compCells, double minX, double minY, double cell)
        {
            var cellSet = new HashSet<long>();
            foreach (var p in compCells)
                cellSet.Add(((long)p.R << 32) | (uint)p.C);

            bool HasCell(int r, int c) => cellSet.Contains(((long)r << 32) | (uint)c);
            long NodeKey(int gx, int gy) => ((long)gx << 32) | (uint)gy;

            var adj = new Dictionary<long, List<(int X, int Y)>>();
            void AddEdge(int x1, int y1, int x2, int y2)
            {
                long k = NodeKey(x1, y1);
                if (!adj.TryGetValue(k, out var lst)) { lst = new List<(int, int)>(2); adj[k] = lst; }
                lst.Add((x2, y2));
            }

            foreach (var p in compCells)
            {
                int r = p.R, c = p.C;
                if (!HasCell(r - 1, c)) AddEdge(c, r, c + 1, r);
                if (!HasCell(r, c + 1)) AddEdge(c + 1, r, c + 1, r + 1);
                if (!HasCell(r + 1, c)) AddEdge(c + 1, r + 1, c, r + 1);
                if (!HasCell(r, c - 1)) AddEdge(c, r + 1, c, r);
            }

            var usedEdges = new HashSet<(long U, long V)>();
            List<(int X, int Y)> bestLoop = null;
            double bestArea = -1.0;

            foreach (var kv in adj)
            {
                int ux = (int)(kv.Key >> 32);
                int uy = (int)(kv.Key & 0xFFFFFFFF);
                foreach (var v in kv.Value)
                {
                    long vKey = NodeKey(v.X, v.Y);
                    if (usedEdges.Contains((kv.Key, vKey))) continue;

                    var loop = new List<(int X, int Y)> { (ux, uy) };
                    int curUx = ux, curUy = uy, curVx = v.X, curVy = v.Y;
                    long curUKey = kv.Key, curVKey = vKey;
                    int guard = compCells.Count * 8 + 20;

                    while (guard-- > 0)
                    {
                        usedEdges.Add((curUKey, curVKey));
                        if (curVKey == kv.Key) break;
                        loop.Add((curVx, curVy));

                        if (!adj.TryGetValue(curVKey, out var nextCandidates)) break;
                        var avail = new List<(int X, int Y)>();
                        foreach (var w in nextCandidates)
                        {
                            if (!usedEdges.Contains((curVKey, NodeKey(w.X, w.Y))))
                                avail.Add(w);
                        }
                        if (avail.Count == 0) break;

                        (int X, int Y) chosen = avail[0];
                        if (avail.Count > 1)
                        {
                            int dx = curVx - curUx;
                            int dy = curVy - curUy;
                            int rdx = dy, rdy = -dx;
                            foreach (var cand in avail)
                            {
                                if (cand.X - curVx == rdx && cand.Y - curVy == rdy)
                                {
                                    chosen = cand;
                                    break;
                                }
                            }
                        }

                        curUx = curVx; curUy = curVy; curUKey = curVKey;
                        curVx = chosen.X; curVy = chosen.Y; curVKey = NodeKey(chosen.X, chosen.Y);
                    }

                    if (loop.Count >= 4)
                    {
                        double s = 0.0;
                        int m = loop.Count;
                        for (int i = 0; i < m; i++)
                        {
                            var a = loop[i];
                            var b = loop[(i + 1) % m];
                            s += (double)a.X * b.Y - (double)b.X * a.Y;
                        }
                        double area = 0.5 * s;
                        if (area > bestArea)
                        {
                            bestArea = area;
                            bestLoop = loop;
                        }
                    }
                }
            }

            if (bestLoop == null || bestLoop.Count < 4)
                return new List<Point2d>();

            var pts = new List<Point2d>();
            int cnt = bestLoop.Count;
            for (int i = 0; i < cnt; i++)
            {
                var prev = bestLoop[(i - 1 + cnt) % cnt];
                var curr = bestLoop[i];
                var nxt = bestLoop[(i + 1) % cnt];
                long cross = (long)(curr.X - prev.X) * (nxt.Y - curr.Y) - (long)(curr.Y - prev.Y) * (nxt.X - curr.X);
                if (cross != 0)
                    pts.Add(new Point2d(minX + curr.X * cell, minY + curr.Y * cell));
            }

            if (pts.Count > 6)
            {
                Point2d p0 = pts[0];
                int farIdx = 1;
                double farDist = -1.0;
                for (int i = 1; i < pts.Count; i++)
                {
                    double d = p0.GetDistanceTo(pts[i]);
                    if (d > farDist) { farDist = d; farIdx = i; }
                }

                double eps = cell * 1.18;
                var seq1 = pts.GetRange(0, farIdx + 1);
                var seq2 = pts.GetRange(farIdx, pts.Count - farIdx);
                seq2.Add(p0);

                var h1 = SimplifyDouglasPeucker(seq1, eps);
                var h2 = SimplifyDouglasPeucker(seq2, eps);
                var merged = new List<Point2d>();
                for (int i = 0; i < h1.Count - 1; i++) merged.Add(h1[i]);
                for (int i = 0; i < h2.Count - 1; i++) merged.Add(h2[i]);
                if (merged.Count >= 3) pts = merged;
            }

            return pts;
        }

        private static List<Point2d> SimplifyDouglasPeucker(List<Point2d> seq, double eps)
        {
            if (seq.Count <= 2) return new List<Point2d>(seq);
            Point2d a = seq[0], b = seq[seq.Count - 1];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double L = Math.Sqrt(dx * dx + dy * dy);

            double maxD = -1.0;
            int maxIdx = 0;
            for (int i = 1; i < seq.Count - 1; i++)
            {
                Point2d p = seq[i];
                double d = L < 1e-6
                    ? p.GetDistanceTo(a)
                    : Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / L;
                if (d > maxD) { maxD = d; maxIdx = i; }
            }

            if (maxD > eps)
            {
                var left = SimplifyDouglasPeucker(seq.GetRange(0, maxIdx + 1), eps);
                var right = SimplifyDouglasPeucker(seq.GetRange(maxIdx, seq.Count - maxIdx), eps);
                var res = new List<Point2d>(left.Count + right.Count - 1);
                for (int i = 0; i < left.Count - 1; i++) res.Add(left[i]);
                res.AddRange(right);
                return res;
            }
            return new List<Point2d> { a, b };
        }

        // =====================================================================
        // 4. التصنيف الذكي (يشمل الحمامات ToiletRestroom وغرف الخدمات Service Room)
        // =====================================================================
        private static void ClassifySpaceSmart(
            DetectedArchSpace sp,
            List<Seg2D> allSegments,
            string defaultGroup,
            double defaultFactor,
            ArchPlanScanResult res)
        {
            string combined = ((sp.DetectedText ?? "") + " " + (sp.LayerName ?? "")).ToUpperInvariant();

            bool HasAny(params string[] keys)
            {
                foreach (string k in keys)
                    if (combined.Contains(k.ToUpperInvariant())) return true;
                return false;
            }

            if (HasAny("STAIR", "STAIRCASE", "ESCAPE", "EXIT STAIR", "سلم", "درج", "سلالم"))
            {
                sp.Kind = ArchSpaceKind.ExitStair;
                sp.CleanTitle = "EXIT STAIR";
                sp.OccGroupCode = "EXIT";
                sp.OccLoadFactor = 0.0;
                return;
            }
            if (HasAny("TOILET", "W.C", "WC", "RESTROOM", "BATH", "LAVATORY", "JANITOR", "حمام", "دورة مياه", "مغاسل"))
            {
                sp.Kind = ArchSpaceKind.ToiletRestroom;
                sp.CleanTitle = HasAny("MALE", "رجال") ? "MALE TOILET" : (HasAny("FEMALE", "نساء") ? "FEMALE TOILET" : (HasAny("JANITOR") ? "JANITOR" : "TOILET"));
                sp.OccGroupCode = "B";
                sp.OccLoadFactor = 14.00;
                return;
            }
            if (HasAny("CORRIDOR", "PASSAGE", "HALLWAY", "CIRCULATION", "ممر", "طرقة", "طرقه"))
            {
                sp.Kind = ArchSpaceKind.Corridor;
                sp.CleanTitle = "CORRIDOR";
                sp.OccGroupCode = defaultGroup;
                sp.OccLoadFactor = defaultFactor;
                return;
            }
            if (HasAny("LOBBY", "VESTIBULE", "لوبي", "بهو المصعد"))
            {
                sp.Kind = ArchSpaceKind.ElevatorLobby;
                sp.CleanTitle = "ELEVATOR LOBBY";
                sp.OccGroupCode = "B";
                sp.OccLoadFactor = 1.40;
                return;
            }
            if (HasAny("DUCT SHAFT", "MECH SHAFT", "RISER SHAFT", "MEP SHAFT", "SERVICE SHAFT", "PLUMBING SHAFT", "SHAFT", "منور", "صاعد", "دكت"))
            {
                if (!HasAny("ELEV", "LIFT", "مصعد"))
                {
                    sp.Kind = ArchSpaceKind.ServiceShaft;
                    sp.CleanTitle = "MEP SHAFT";
                    sp.OccGroupCode = "SHAFT";
                    sp.OccLoadFactor = 0.0;
                    return;
                }
            }
            if (HasAny("ELEV", "LIFT", "HOISTWAY", "مصعد", "اسانسير", "أسانسير"))
            {
                sp.Kind = ArchSpaceKind.ElevatorShaft;
                sp.CleanTitle = "ELEVATOR SHAFT";
                sp.OccGroupCode = "SHAFT";
                sp.OccLoadFactor = 0.0;
                return;
            }
            if (HasAny("PUMP", "FIRE PUMP", "مضخات", "طلمبات"))
            {
                sp.Kind = ArchSpaceKind.FirePumpRoom;
                sp.CleanTitle = "FIRE PUMP ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
                return;
            }
            if (HasAny("ELEC", "TRANSFORMER", "SWITCHGEAR", "SERVER", "DATA", "IT ROOM", "UPS", "GEN", "كهرباء", "محول", "مولد", "سيرفر"))
            {
                sp.Kind = ArchSpaceKind.ElectricalRoom;
                sp.CleanTitle = "ELECTRICAL ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
                return;
            }
            if (HasAny("MECH", "AHU", "BOILER", "CHILLER", "KITCHEN", "HVAC", "SERVICE", "SERVICES", "ميكانيكا", "مطبخ", "تكييف", "خدمات"))
            {
                sp.Kind = ArchSpaceKind.MechanicalRoom;
                sp.CleanTitle = HasAny("KITCHEN", "مطبخ") ? "KITCHEN" : (HasAny("SERVICE", "SERVICES", "خدمات") ? "SERVICE ROOM" : "MECH ROOM");
                sp.OccGroupCode = HasAny("KITCHEN", "مطبخ") ? "A" : "S";
                sp.OccLoadFactor = HasAny("KITCHEN", "مطبخ") ? 18.60 : 27.90;
                return;
            }
            if (HasAny("STORE", "STORAGE", "GARBAGE", "TRASH", "WAREHOUSE", "مخزن", "مستودع", "قمامة"))
            {
                sp.Kind = ArchSpaceKind.StorageRoom;
                sp.CleanTitle = "STORAGE ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
                return;
            }
            if (HasAny("MOSQUE", "PRAYER", "MASJID", "مسجد", "مصلى", "مصلي"))
            {
                sp.Kind = ArchSpaceKind.Mosque;
                sp.CleanTitle = "PRAYER HALL";
                sp.OccGroupCode = "A";
                sp.OccLoadFactor = 0.65;
                return;
            }
            if (HasAny("HALL", "ASSEMBLY", "THEATER", "AUDITORIUM", "DINING", "RESTAURANT", "CAF", "قاعة", "مسرح", "مطعم"))
            {
                sp.Kind = ArchSpaceKind.AssemblyHall;
                sp.CleanTitle = "ASSEMBLY HALL";
                sp.OccGroupCode = "A";
                sp.OccLoadFactor = HasAny("DINING", "RESTAURANT", "CAF", "مطعم") ? 1.40 : 0.65;
                return;
            }
            if (HasAny("HOSPITAL", "PATIENT", "WARD", "CLINIC", "EXAM", "ICU", "ER ", "مستشفى", "عيادة", "مرضى"))
            {
                sp.Kind = ArchSpaceKind.Healthcare;
                sp.CleanTitle = HasAny("CLINIC", "EXAM", "عيادة") ? "CLINIC" : "PATIENT WARD";
                sp.OccGroupCode = "I";
                sp.OccLoadFactor = HasAny("CLINIC", "EXAM", "عيادة") ? 9.30 : 11.10;
                return;
            }
            if (HasAny("CLASS", "SCHOOL", "LAB", "فصل", "مدرسة", "معمل"))
            {
                sp.Kind = ArchSpaceKind.Educational;
                sp.CleanTitle = "CLASSROOM";
                sp.OccGroupCode = "E";
                sp.OccLoadFactor = 1.90;
                return;
            }
            if (HasAny("SHOP", "RETAIL", "MALL", "SHOWROOM", "MARKET", "محل", "معرض", "تجاري"))
            {
                sp.Kind = ArchSpaceKind.Mercantile;
                sp.CleanTitle = "RETAIL AREA";
                sp.OccGroupCode = "M";
                sp.OccLoadFactor = 5.60;
                return;
            }
            if (HasAny("PARKING", "GARAGE", "BASEMENT", "موقف", "جراج", "مواقف", "قبو"))
            {
                sp.Kind = ArchSpaceKind.Parking;
                sp.CleanTitle = "PARKING ZONE";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 18.60;
                return;
            }
            if (HasAny("OFFICE", "ADMIN", "MEETING", "CONF", "مكتب", "إدارة", "ادارة", "اجتماعات"))
            {
                sp.Kind = ArchSpaceKind.Office;
                sp.CleanTitle = HasAny("MEETING", "CONF", "اجتماعات") ? "MEETING ROOM" : "OFFICE";
                sp.OccGroupCode = "B";
                sp.OccLoadFactor = HasAny("MEETING", "CONF", "اجتماعات") ? 1.40 : 14.00;
                return;
            }
            if (HasAny("BED", "APT", "HOTEL", "SUITE", "LIVING", "شقة", "غرفة نوم", "فندق"))
            {
                sp.Kind = ArchSpaceKind.Residential;
                sp.CleanTitle = "RESIDENTIAL";
                sp.OccGroupCode = "R";
                sp.OccLoadFactor = 18.60;
                return;
            }

            if (LooksLikeGeometricStair(sp, allSegments))
            {
                sp.Kind = ArchSpaceKind.ExitStair;
                sp.CleanTitle = "EXIT STAIR (AUTO)";
                sp.OccGroupCode = "EXIT";
                sp.OccLoadFactor = 0.0;
                res.GeometricStairsCount++;
                return;
            }

            if (LooksLikeGeometricCorridor(sp))
            {
                sp.Kind = ArchSpaceKind.Corridor;
                sp.CleanTitle = "CORRIDOR (AUTO)";
                sp.OccGroupCode = defaultGroup;
                sp.OccLoadFactor = defaultFactor;
                res.GeometricCorridorsCount++;
                return;
            }

            sp.Kind = ArchSpaceKind.GenericLiveRoom;
            string txtTitle = (sp.DetectedText ?? "").Trim();
            if (txtTitle.Length > 20) txtTitle = txtTitle.Substring(0, 20);
            sp.CleanTitle = string.IsNullOrWhiteSpace(txtTitle) ? "ROOM" : txtTitle.ToUpperInvariant();
            sp.OccGroupCode = defaultGroup;
            sp.OccLoadFactor = defaultFactor;
        }

        private static bool LooksLikeGeometricStair(DetectedArchSpace sp, List<Seg2D> allSegments)
        {
            if (sp.AreaM2 < 5.0 || sp.AreaM2 > 65.0) return false;

            var horzY = new List<double>();
            var vertX = new List<double>();

            foreach (var seg in allSegments)
            {
                if (seg.Length < 650.0 || seg.Length > 2500.0) continue;
                Point2d mid = new Point2d((seg.A.X + seg.B.X) * 0.5, (seg.A.Y + seg.B.Y) * 0.5);
                if (mid.X < sp.MinX + 50.0 || mid.X > sp.MaxX - 50.0 ||
                    mid.Y < sp.MinY + 50.0 || mid.Y > sp.MaxY - 50.0)
                    continue;
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(mid, sp.Polygon))
                    continue;

                if (Math.Abs(seg.A.Y - seg.B.Y) < 35.0) horzY.Add(mid.Y);
                else if (Math.Abs(seg.A.X - seg.B.X) < 35.0) vertX.Add(mid.X);
            }

            return CountRegularTreadRun(horzY) >= 6 || CountRegularTreadRun(vertX) >= 6;
        }

        private static int CountRegularTreadRun(List<double> coords)
        {
            if (coords.Count < 6) return 0;
            coords.Sort();
            int run = 1, best = 1;
            double last = coords[0];
            for (int i = 1; i < coords.Count; i++)
            {
                double gap = coords[i] - last;
                if (gap < 40.0) continue;
                if (gap >= 180.0 && gap <= 420.0)
                {
                    run++;
                    if (run > best) best = run;
                }
                else
                {
                    run = 1;
                }
                last = coords[i];
            }
            return best;
        }

        private static bool LooksLikeGeometricCorridor(DetectedArchSpace sp)
        {
            double bwM = (sp.MaxX - sp.MinX) / 1000.0;
            double bhM = (sp.MaxY - sp.MinY) / 1000.0;
            double minSide = Math.Max(0.4, Math.Min(bwM, bhM));
            double maxSide = Math.Max(bwM, bhM);
            double aspect = maxSide / minSide;

            double perimM = 0.0;
            for (int i = 0; i < sp.Polygon.Count; i++)
                perimM += sp.Polygon[i].GetDistanceTo(sp.Polygon[(i + 1) % sp.Polygon.Count]) / 1000.0;
            double avgWidthM = perimM > 1.0 ? (2.0 * sp.AreaM2 / perimM) : minSide;

            int doors = sp.ConnectedDoors.Count;
            if (doors >= 4) return true;
            if (doors >= 3 && (aspect >= 1.65 || avgWidthM <= 4.6)) return true;
            if (doors >= 2 && aspect >= 2.2 && minSide >= 1.0 && minSide <= 4.2) return true;
            return false;
        }

        private static bool TryExtractDoorBlockSeal(
            BlockReference blk, Matrix3d parentXform, out Point2d sealA, out Point2d sealB, out double widthMm)
        {
            sealA = Point2d.Origin;
            sealB = Point2d.Origin;
            widthMm = 950.0;
            try
            {
                Extents3d ext = blk.GeometricExtents;
                Point3d pMin = ext.MinPoint.TransformBy(parentXform);
                Point3d pMax = ext.MaxPoint.TransformBy(parentXform);
                double dx = Math.Abs(pMax.X - pMin.X);
                double dy = Math.Abs(pMax.Y - pMin.Y);
                double maxDim = Math.Max(dx, dy);
                if (maxDim < 450.0 || maxDim > 2600.0) return false;

                widthMm = Math.Min(1400.0, maxDim);
                double cx = (pMin.X + pMax.X) * 0.5;
                double cy = (pMin.Y + pMax.Y) * 0.5;
                double rot = blk.Rotation;
                Vector2d dir = new Vector2d(Math.Cos(rot), Math.Sin(rot));
                double half = (widthMm * 0.5) + 140.0;
                sealA = new Point2d(cx - dir.X * half, cy - dir.Y * half);
                sealB = new Point2d(cx + dir.X * half, cy + dir.Y * half);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string GetEffectiveBlockName(Transaction tr, BlockReference blk)
        {
            try
            {
                if (blk.IsDynamicBlock && !blk.DynamicBlockTableRecord.IsNull)
                {
                    if (tr.GetObject(blk.DynamicBlockTableRecord, OpenMode.ForRead) is BlockTableRecord btr)
                        return btr.Name ?? blk.Name ?? "";
                }
            }
            catch { }
            return blk.Name ?? "";
        }


        private static void LinkDoorsToAdjacentSpaces(ArchPlanScanResult res)
        {
            foreach (var door in res.Doors)
            {
                Vector3d sDir = door.SwingDirection.Length > 0.1
                    ? door.SwingDirection.GetNormal()
                    : new Vector3d(-Math.Sin(door.Rotation), Math.Cos(door.Rotation), 0.0);

                Point2d pSwing = new Point2d(door.Position.X + sDir.X * 320.0, door.Position.Y + sDir.Y * 320.0);
                Point2d pBack = new Point2d(door.Position.X - sDir.X * 320.0, door.Position.Y - sDir.Y * 320.0);

                DetectedArchSpace intoSp = FindSpaceContainingPoint(pSwing, res.AllSpaces);
                DetectedArchSpace backSp = FindSpaceContainingPoint(pBack, res.AllSpaces);

                door.SwingsIntoSpace = intoSp;
                door.ApproachFromSpace = backSp;

                if (intoSp != null && !intoSp.ConnectedDoors.Contains(door))
                    intoSp.ConnectedDoors.Add(door);
                if (backSp != null && !backSp.ConnectedDoors.Contains(door))
                    backSp.ConnectedDoors.Add(door);

                // فحص مطابقة اتجاه فتح الباب مع اتجاه الهروب (SBC 201 Section 1010.1.2.1):
                // باب سلم الهروب يجب أن يفتح لداخل السلم، وباب المخرج النهائي يفتح للخارج
                if (intoSp != null && intoSp.Kind == ArchSpaceKind.ExitStair)
                    door.SwingsWithEgressTravel = true;
                else if (backSp != null && backSp.Kind == ArchSpaceKind.ExitStair)
                    door.SwingsWithEgressTravel = false; // يفتح عكس اتجاه الهروب نحو الممر!
                else
                    door.SwingsWithEgressTravel = true;
            }
        }

        private static DetectedArchSpace FindSpaceContainingPoint(Point2d pt, List<DetectedArchSpace> spaces)
        {
            DetectedArchSpace best = null;
            double bestArea = double.MaxValue;
            foreach (var sp in spaces)
            {
                if (pt.X < sp.MinX - 80.0 || pt.X > sp.MaxX + 80.0 ||
                    pt.Y < sp.MinY - 80.0 || pt.Y > sp.MaxY + 80.0)
                    continue;
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pt, sp.Polygon) && sp.AreaM2 < bestArea)
                {
                    bestArea = sp.AreaM2;
                    best = sp;
                }
            }
            return best;
        }


        private static void UpdatePlanBounds(ArchPlanScanResult res, double x1, double y1, double x2, double y2)
        {
            if (x1 < res.PlanMinX) res.PlanMinX = x1;
            if (y1 < res.PlanMinY) res.PlanMinY = y1;
            if (x2 > res.PlanMaxX) res.PlanMaxX = x2;
            if (y2 > res.PlanMaxY) res.PlanMaxY = y2;
        }

        private static bool IsMepGeneratedLayer(string upperLayer)
        {
            foreach (string p in IgnoredMepPrefixes)
                if (upperLayer.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsIgnoredNonWallLayer(string upperName)
        {
            foreach (string k in IgnoredNonWallKeywords)
                if (upperName.Contains(k.ToUpperInvariant())) return true;
            return false;
        }

        private static bool LooksLikeDoor(string upperBlock, string upperLayer)
        {
            return upperBlock.Contains("DOOR") || upperBlock.Contains("EXIT") || upperBlock.Contains("SWING") ||
                   upperBlock.Contains("باب") || upperBlock.StartsWith("DR") || upperBlock.StartsWith("D-") ||
                   upperBlock.StartsWith("D_") || upperBlock.StartsWith("WD") ||
                   upperLayer.Contains("DOOR") || upperLayer.Contains("OPENING") || upperLayer.Contains("باب") || upperLayer.Contains("ابواب");
        }

        private static bool LooksLikeConcreteWallLayer(string upperLayer)
        {
            return upperLayer.Contains("CONC") || upperLayer.Contains("SHEAR") || upperLayer.Contains("CORE") ||
                   upperLayer.Contains("RC-W") || upperLayer.Contains("RC_W") || upperLayer.Contains("S-WALL") ||
                   upperLayer.Contains("STRUCT") || upperLayer.Contains("STR-") ||
                   upperLayer.Contains("خرسان") || upperLayer.Contains("كور");
        }

        private static bool LooksLikeWallLayer(string upperLayer)
        {
            return upperLayer.Contains("WALL") || upperLayer.Contains("PART") || upperLayer.Contains("ARCH") ||
                   LooksLikeConcreteWallLayer(upperLayer) ||
                   upperLayer.Contains("جدار") || upperLayer.Contains("حوائط") || upperLayer.Contains("حائط") || upperLayer.Contains("معماري");
        }

        private static bool LooksLikeColumnLayer(string upperLayer)
        {
            return upperLayer.Contains("COL") || upperLayer.Contains("PILLAR") ||
                   upperLayer.Contains("STRUCT") || upperLayer.Contains("STR-") ||
                   upperLayer.Contains("عمود") || upperLayer.Contains("اعمدة") || upperLayer.Contains("أعمدة");
        }

        private static void AddColumnIfUnique(
            List<DetectedArchColumn> cols,
            ObjectId oid,
            double minX, double minY, double maxX, double maxY,
            string layerName,
            List<Point2d> customPoly = null)
        {
            Point3d ctr = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
            if (cols.Any(c => c.Center.DistanceTo(ctr) < 200.0)) return;
            var poly = customPoly ?? new List<Point2d>
            {
                new Point2d(minX, minY), new Point2d(maxX, minY),
                new Point2d(maxX, maxY), new Point2d(minX, maxY)
            };
            cols.Add(new DetectedArchColumn
            {
                ObjectId = oid,
                Polygon = poly,
                Center = ctr,
                MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                WidthMm = maxX - minX,
                HeightMm = maxY - minY,
                LayerName = layerName
            });
        }

        private static string CleanMText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\\P", " ");
            s = Regex.Replace(s, @"\\[A-Za-z][^;]*;", "");
            s = s.Replace("{", "").Replace("}", "");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        public static void EnsureScanLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, ScanRoomLayer, 4);
                CreateLayer(tr, lt, ScanCorridorLayer, 3);
                CreateLayer(tr, lt, ScanStairLayer, 2);
                CreateLayer(tr, lt, ScanDoorLayer, 1);
                CreateLayer(tr, lt, ScanTagLayer, 7);
                tr.Commit();
            }
        }

        private static void CreateLayer(Transaction tr, LayerTable lt, string name, short colorIdx)
        {
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        /// <summary>
        /// يرسم حدود الغرف والطرقات والسلالم الملتصقة بالجدران + دوائر الأبواب مع إزاحة تلقائية للنصوص لمنع التداخل
        /// </summary>
        public static void DrawDetectedBoundariesOnDrawing(
            Database db,
            ArchPlanScanResult scan,
            bool drawRooms,
            bool drawCorridors,
            bool drawStairs,
            bool drawDoors)
        {
            EnsureScanLayersExist(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                int idx = 1;

                foreach (var sp in scan.AllSpaces)
                {
                    bool isStair = sp.Kind == ArchSpaceKind.ExitStair;
                    bool isCorr = sp.Kind == ArchSpaceKind.Corridor;

                    if (isStair && !drawStairs) continue;
                    if (isCorr && !drawCorridors) continue;
                    if (!isStair && !isCorr && !drawRooms) continue;
                    if (sp.Polygon.Count < 3) continue;

                    string lyr = isStair ? ScanStairLayer : (isCorr ? ScanCorridorLayer : ScanRoomLayer);
                    short col = isStair ? (short)2 : (isCorr ? (short)3 : (short)4);

                    var pl = new DbPolyline(sp.Polygon.Count);
                    for (int i = 0; i < sp.Polygon.Count; i++)
                        pl.AddVertexAt(i, sp.Polygon[i], 0.0, 22.0, 22.0);
                    pl.Closed = true;
                    pl.Layer = lyr;
                    pl.ColorIndex = col;
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);

                    // إزاحة التسمية تلقائياً إذا تقاطعت مع أي نص معماري موجود في المخطط (مثل SERVICE ROOM أو Male Toilet)
                    Point3d tagPos = FindNonOverlappingTagPoint(sp, scan.ExistingTextBoxes);
                    var mt = new MText
                    {
                        Layer = ScanTagLayer,
                        Location = tagPos,
                        TextHeight = 95.0,
                        Attachment = AttachmentPoint.MiddleCenter,
                        ColorIndex = col,
                        Contents = $"{sp.CleanTitle} #{idx:00}\\P{sp.AreaM2:0.0} m² | {sp.ConnectedDoors.Count} Door(s)"
                    };
                    space.AppendEntity(mt);
                    tr.AddNewlyCreatedDBObject(mt, true);
                    idx++;
                }

                if (drawDoors)
                {
                    int dNo = 1;
                    foreach (var door in scan.Doors)
                    {
                        var c = new Circle(door.Position, Vector3d.ZAxis, 155.0)
                        {
                            Layer = ScanDoorLayer,
                            ColorIndex = 1
                        };
                        space.AppendEntity(c);
                        tr.AddNewlyCreatedDBObject(c, true);

                        // رسم سهم اتجاه فتح الباب (Door Swing Direction Arrow)
                        Vector3d sw = door.SwingDirection.Length > 0.1
                            ? door.SwingDirection.GetNormal()
                            : new Vector3d(-Math.Sin(door.Rotation), Math.Cos(door.Rotation), 0.0);
                        Vector3d swPerp = new Vector3d(-sw.Y, sw.X, 0.0);
                        Point3d aStart = door.Position - sw * 130.0;
                        Point3d aTip = door.Position + sw * 290.0;
                        short swCol = door.SwingsWithEgressTravel ? (short)3 : (short)1;

                        var shaft = new Line(aStart, aTip) { Layer = ScanDoorLayer, ColorIndex = swCol };
                        var head1 = new Line(aTip, aTip - sw * 85.0 + swPerp * 45.0) { Layer = ScanDoorLayer, ColorIndex = swCol };
                        var head2 = new Line(aTip, aTip - sw * 85.0 - swPerp * 45.0) { Layer = ScanDoorLayer, ColorIndex = swCol };
                        space.AppendEntity(shaft); tr.AddNewlyCreatedDBObject(shaft, true);
                        space.AppendEntity(head1); tr.AddNewlyCreatedDBObject(head1, true);
                        space.AppendEntity(head2); tr.AddNewlyCreatedDBObject(head2, true);

                        string swingTag = door.SwingsIntoSpace != null
                            ? (door.SwingsIntoSpace.Kind == ArchSpaceKind.ExitStair ? "→STAIR" : (door.SwingsIntoSpace.Kind == ArchSpaceKind.Corridor ? "→CORR" : "→IN"))
                            : "";

                        var lbl = new MText
                        {
                            Layer = ScanTagLayer,
                            Location = door.Position + new Vector3d(0, 210.0, 0),
                            TextHeight = 68.0,
                            Attachment = AttachmentPoint.BottomCenter,
                            ColorIndex = swCol,
                            Contents = $"D-{dNo:00}{swingTag}"
                        };
                        space.AppendEntity(lbl);
                        tr.AddNewlyCreatedDBObject(lbl, true);
                        dNo++;
                    }
                }

                tr.Commit();
            }
        }

        private static Point3d FindNonOverlappingTagPoint(DetectedArchSpace sp, List<ArchTextRect> existingBoxes)
        {
            double[] dyOffsets = { 0.0, -340.0, 340.0, -640.0, 640.0 };
            foreach (double dy in dyOffsets)
            {
                Point3d cand = new Point3d(sp.Centroid.X, sp.Centroid.Y + dy, 0.0);
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(cand.X, cand.Y), sp.Polygon))
                    continue;

                bool overlaps = false;
                foreach (var tb in existingBoxes)
                {
                    if (cand.X >= tb.MinX - 350.0 && cand.X <= tb.MaxX + 350.0 &&
                        cand.Y >= tb.MinY - 180.0 && cand.Y <= tb.MaxY + 180.0)
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (!overlaps) return cand;
            }
            return sp.Centroid;
        }
    }

    /// <summary>
    /// نافذة معاينة نتائج المسح الذكي مع التحكم في زاوية الشبكة (1° إلى 180°) وسماكة الجدران (15 / 20 / 25 سم)
    /// </summary>
    public class ArchPlanScanPreviewDialog : Window
    {
        private readonly CheckBox _chkRooms;
        private readonly CheckBox _chkCorridors;
        private readonly CheckBox _chkStairs;
        private readonly CheckBox _chkDoors;
        private readonly TextBox _txtGridAngle;
        private readonly TextBox _txtWallThickCm;

        public bool DrawRooms { get; private set; }
        public bool DrawCorridors { get; private set; }
        public bool DrawStairs { get; private set; }
        public bool DrawDoors { get; private set; }
        public bool ReScanRequested { get; private set; }
        public double? CustomGridAngleDeg { get; private set; }
        public double? CustomWallThicknessMm { get; private set; }

        public ArchPlanScanPreviewDialog(ArchPlanScanResult scan, double? currentForcedAngle, double? currentForcedThickMm)
        {
            Title = "Smart Arch Plan Scanner — 1°–180° Grid & Concrete Walls (v9.7)";
            Width = 580;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 28, 34));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 22, 28)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnReScan = new Button
            {
                Content = "Re-Scan w/ Angle (تحديث الشبكة)",
                Width = 195,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0)
            };
            btnReScan.Click += (s, e) =>
            {
                ParseOverrides();
                ReScanRequested = true;
                DialogResult = true;
                Close();
            };

            var btnDraw = new Button
            {
                Content = "Generate Boundaries (رسم الحدود)",
                Width = 245,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 160, 95)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnDraw.Click += (s, e) =>
            {
                ParseOverrides();
                ReScanRequested = false;
                DrawRooms = _chkRooms.IsChecked == true;
                DrawCorridors = _chkCorridors.IsChecked == true;
                DrawStairs = _chkStairs.IsChecked == true;
                DrawDoors = _chkDoors.IsChecked == true;
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 80,
                Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnReScan);
            btnRow.Children.Add(btnDraw);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Architectural & Concrete Plan Scanner (1° to 180° Grid Engine)",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 225, 255)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var box = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 41, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 125, 165)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };
            box.Child = new TextBlock
            {
                FontSize = 12.2,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 235, 250)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Text =
                    $"• Active Grid Angle (زاوية الشبكة): {scan.DominantAngleDeg180:0.0}°  (Supports any angle 1° to 180°)\n" +
                    $"• Learned Wall Thicknesses (سماكة الجدران): {scan.DetectedWallThicknessesSummary}  |  Concrete Walls: {scan.ConcreteWallsCount}\n" +
                    $"• Total Spaces: {scan.AllSpaces.Count}  (Rooms: {scan.AllSpaces.Count - scan.Corridors.Count - scan.Stairs.Count}, Corridors: {scan.Corridors.Count}, Stairs: {scan.Stairs.Count})\n" +
                    $"• Doors & Wall Openings Detected (الأبواب والفتحات): {scan.Doors.Count}"
            };
            root.Children.Add(box);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

            var lblA = new TextBlock { Text = "Desired Grid Angle (1°–180° or Auto):", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            _txtGridAngle = new TextBox
            {
                Text = currentForcedAngle.HasValue ? currentForcedAngle.Value.ToString("0.#", CultureInfo.InvariantCulture) : "Auto",
                Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 52, 74)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 185, 255))
            };
            Grid.SetRow(lblA, 0); Grid.SetColumn(lblA, 0);
            Grid.SetRow(_txtGridAngle, 0); Grid.SetColumn(_txtGridAngle, 1);
            grid.Children.Add(lblA); grid.Children.Add(_txtGridAngle);

            var lblT = new TextBlock { Text = "Uniform Wall Thickness cm (15 / 20 / 25 or Auto):", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            _txtWallThickCm = new TextBox
            {
                Text = currentForcedThickMm.HasValue ? (currentForcedThickMm.Value / 10.0).ToString("0.#", CultureInfo.InvariantCulture) : "Auto",
                Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(40, 46, 56)), Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(82, 94, 110))
            };
            Grid.SetRow(lblT, 1); Grid.SetColumn(lblT, 0);
            Grid.SetRow(_txtWallThickCm, 1); Grid.SetColumn(_txtWallThickCm, 1);
            grid.Children.Add(lblT); grid.Children.Add(_txtWallThickCm);

            root.Children.Add(grid);

            _chkRooms = MakeChk("Draw Room Boundaries on layer ARCH-SCAN-ROOM (Cyan)", true);
            _chkCorridors = MakeChk("Draw Corridor Boundaries on layer ARCH-SCAN-CORR (Green)", true);
            _chkStairs = MakeChk("Draw Stair Enclosures on layer ARCH-SCAN-STAIR (Yellow)", true);
            _chkDoors = MakeChk("Draw Door Location Circles on layer ARCH-SCAN-DOOR (Red)", true);

            root.Children.Add(_chkRooms);
            root.Children.Add(_chkCorridors);
            root.Children.Add(_chkStairs);
            root.Children.Add(_chkDoors);

            dock.Children.Add(root);
            Content = dock;
        }

        private void ParseOverrides()
        {
            CustomGridAngleDeg = null;
            string aTxt = (_txtGridAngle.Text ?? "").Trim().Replace(',', '.');
            if (double.TryParse(aTxt, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg) && deg >= 1.0 && deg <= 180.0)
                CustomGridAngleDeg = deg;

            CustomWallThicknessMm = null;
            string tTxt = (_txtWallThickCm.Text ?? "").Trim().Replace(',', '.');
            if (double.TryParse(tTxt, NumberStyles.Float, CultureInfo.InvariantCulture, out double cm) && cm >= 8.0 && cm <= 50.0)
                CustomWallThicknessMm = cm * 10.0;
        }

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 240)),
            FontSize = 12, Margin = new Thickness(0, 3, 0, 3)
        };
    }

    public class ArchPlanScannerCommands
    {
        [CommandMethod("SCAN_ARCH_PLAN")]
        public void ScanLooseArchitecturalPlan()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\nScan entire drawing or select floor area? [All/Select/Angle] <All>: ");
            pko.Keywords.Add("All");
            pko.Keywords.Add("Select");
            pko.Keywords.Add("Angle");
            pko.Keywords.Default = "All";
            pko.AllowNone = true;

            double? forcedAngle = null;
            double? forcedThickMm = null;
            IEnumerable<ObjectId> targetIds = null;

            while (true)
            {
                PromptResult pkr = ed.GetKeywords(pko);
                if (pkr.Status == PromptStatus.Cancel) return;

                if (pkr.Status == PromptStatus.OK && pkr.StringResult == "Angle")
                {
                    var pdo = new PromptDoubleOptions("\nEnter Grid Angle in degrees (1 to 180) <Auto>: ")
                    {
                        AllowNone = true,
                        AllowNegative = false,
                        AllowZero = false
                    };
                    PromptDoubleResult pdr = ed.GetDouble(pdo);
                    if (pdr.Status == PromptStatus.OK && pdr.Value >= 1.0 && pdr.Value <= 180.0)
                        forcedAngle = pdr.Value;
                    continue;
                }

                if (pkr.Status == PromptStatus.OK && pkr.StringResult == "Select")
                {
                    PromptSelectionResult psr = ed.GetSelection();
                    if (psr.Status != PromptStatus.OK || psr.Value.Count == 0) return;
                    targetIds = psr.Value.GetObjectIds();
                }
                break;
            }

            while (true)
            {
                ed.WriteMessage("\n[Arch Scanner] Analyzing architectural & concrete walls (15/20/25 cm), openings & grid angle (1°–180°)...");
                ArchPlanScanResult scan = ArchPlanScanner.Scan(db, targetIds, "B", 14.0, forcedAngle, forcedThickMm);

                if (scan.AllSpaces.Count == 0)
                {
                    ed.WriteMessage("\n[Arch Scanner] No enclosed rooms found. Check that walls form enclosed boundaries and units are in mm.");
                    return;
                }

                var dlg = new ArchPlanScanPreviewDialog(scan, forcedAngle, forcedThickMm);
                if (AcadApp.ShowModalWindow(dlg) != true) return;

                if (dlg.ReScanRequested)
                {
                    forcedAngle = dlg.CustomGridAngleDeg;
                    forcedThickMm = dlg.CustomWallThicknessMm;
                    continue;
                }

                ArchPlanScanner.DrawDetectedBoundariesOnDrawing(
                    db, scan, dlg.DrawRooms, dlg.DrawCorridors, dlg.DrawStairs, dlg.DrawDoors);

                ed.WriteMessage(
                    $"\n[Arch Scanner] Complete! Grid={scan.DominantAngleDeg180:0.0}°, Wall Thick={scan.DetectedWallThicknessesSummary} | " +
                    $"{scan.AllSpaces.Count} spaces ({scan.Corridors.Count} corridor(s), {scan.Stairs.Count} stair(s), {scan.Doors.Count} door(s)).");
                return;
            }
        }
    }

    // =========================================================================
    // محمّل مخططات DXF أو اللوحة الحالية (يدعم أي زاوية شبكة من 1° إلى 180°)
    // =========================================================================
    public static class ArchPlanDxfLoader
    {
        public static ArchPlanScanResult PromptAndScanPlan(
            Database db,
            Editor ed,
            string disciplineTitle,
            out string sourceLabel)
        {
            sourceLabel = "Current Drawing";
            double? forcedAngle = null;

            while (true)
            {
                string angHint = forcedAngle.HasValue ? $"{forcedAngle.Value:0.#}°" : "Auto 1°-180°";
                var pko = new PromptKeywordOptions(
                    $"\n[{disciplineTitle}] Plan Source (Grid={angHint}) [CurrentAll/SelectArea/ImportDXF/GridAngle] <CurrentAll>: ");
                pko.Keywords.Add("CurrentAll");
                pko.Keywords.Add("SelectArea");
                pko.Keywords.Add("ImportDXF");
                pko.Keywords.Add("GridAngle");
                pko.Keywords.Default = "CurrentAll";
                pko.AllowNone = true;

                PromptResult pkr = ed.GetKeywords(pko);
                if (pkr.Status == PromptStatus.Cancel)
                    return null;

                string choice = pkr.Status == PromptStatus.OK ? pkr.StringResult : "CurrentAll";

                if (choice == "GridAngle")
                {
                    var pdo = new PromptDoubleOptions("\nEnter Grid Angle in degrees (1 to 180) <Auto>: ")
                    {
                        AllowNone = true,
                        AllowNegative = false,
                        AllowZero = false
                    };
                    PromptDoubleResult pdr = ed.GetDouble(pdo);
                    if (pdr.Status == PromptStatus.OK && pdr.Value >= 1.0 && pdr.Value <= 180.0)
                        forcedAngle = pdr.Value;
                    else
                        forcedAngle = null;
                    continue;
                }

                if (choice == "SelectArea")
                {
                    PromptSelectionResult psr = ed.GetSelection();
                    if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
                        return null;
                    sourceLabel = $"Selected Area ({psr.Value.Count} entities, Grid={angHint})";
                    ed.WriteMessage($"\n[{disciplineTitle}] Scanning selected architectural & concrete geometry...");
                    return ArchPlanScanner.Scan(db, psr.Value.GetObjectIds(), "B", 14.0, forcedAngle);
                }

                if (choice == "ImportDXF")
                {
                    var ofd = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = $"{disciplineTitle} — Select Architectural DXF File",
                        Filter = "AutoCAD DXF Files (*.dxf)|*.dxf|All Files (*.*)|*.*",
                        CheckFileExists = true
                    };
                    if (ofd.ShowDialog() != true || string.IsNullOrWhiteSpace(ofd.FileName))
                        return null;

                    string dxfPath = ofd.FileName;
                    sourceLabel = $"{System.IO.Path.GetFileName(dxfPath)} (Grid={angHint})";
                    ed.WriteMessage($"\n[{disciplineTitle}] Importing DXF '{sourceLabel}' into drawing and scanning...");

                    var importedIds = ImportDxfIntoCurrentSpace(db, ed, dxfPath);
                    if (importedIds.Count == 0)
                    {
                        ed.WriteMessage("\n[DXF Import] Could not import entities from DXF file.");
                        return null;
                    }

                    return ArchPlanScanner.Scan(db, importedIds, "B", 14.0, forcedAngle);
                }

                ed.WriteMessage($"\n[{disciplineTitle}] Scanning entire current drawing (concrete & masonry walls, doors, rooms, corridors, stairs)...");
                return ArchPlanScanner.Scan(db, null, "B", 14.0, forcedAngle);
            }
        }

        private static List<ObjectId> ImportDxfIntoCurrentSpace(Database destDb, Editor ed, string dxfPath)
        {
            var insertedIds = new List<ObjectId>();
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mep_dxf_import.log");

            try
            {
                using (var srcDb = new Database(false, true))
                {
                    srcDb.DxfIn(dxfPath, logPath);

                    double scaleToMm = 1.0;
                    if (srcDb.Insunits == UnitsValue.Meters) scaleToMm = 1000.0;
                    else if (srcDb.Insunits == UnitsValue.Centimeters) scaleToMm = 10.0;
                    else if (srcDb.Insunits == UnitsValue.Inches) scaleToMm = 25.4;
                    else if (srcDb.Insunits == UnitsValue.Feet) scaleToMm = 304.8;
                    else
                    {
                        try
                        {
                            srcDb.UpdateExt(true);
                            double span = Math.Max(srcDb.Extmax.X - srcDb.Extmin.X, srcDb.Extmax.Y - srcDb.Extmin.Y);
                            if (span > 3.0 && span < 220.0) scaleToMm = 1000.0;
                            else if (span >= 220.0 && span < 1200.0) scaleToMm = 10.0;
                        }
                        catch { }
                    }

                    string blkName = "ARCH_DXF_" + DateTime.Now.ToString("HHmmss");
                    ObjectId blkDefId = destDb.Insert(blkName, srcDb, preserveSourceDatabase: true);

                    using (Transaction tr = destDb.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(destDb.CurrentSpaceId, OpenMode.ForWrite);
                        var br = new BlockReference(Point3d.Origin, blkDefId)
                        {
                            ScaleFactors = new Scale3d(scaleToMm, scaleToMm, scaleToMm)
                        };
                        space.AppendEntity(br);
                        tr.AddNewlyCreatedDBObject(br, true);
                        insertedIds.Add(br.ObjectId);
                        tr.Commit();
                    }

                    ed.WriteMessage($"\n[DXF Import] Imported '{System.IO.Path.GetFileName(dxfPath)}' (Auto Scale = x{scaleToMm:0.##} -> mm).");
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\n[DXF Import Error] {ex.Message}");
            }

            return insertedIds;
        }
    }

    // =========================================================================
    // محرك توجيه المسارات المتعامدة مع تفادي الأعمدة والسلالم والمناور وتفضيل الطرقات وتجنب عتبات الأبواب
    // =========================================================================
    public class ObstacleAwareOrthogonalRouter
    {
        private struct Node
        {
            public double Cost;
            public int R;
            public int C;
        }

        private class MinHeap
        {
            private readonly List<Node> _a = new List<Node>();
            public int Count => _a.Count;

            public void Push(double cost, int r, int c)
            {
                _a.Add(new Node { Cost = cost, R = r, C = c });
                int i = _a.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_a[p].Cost <= _a[i].Cost) break;
                    var t = _a[p]; _a[p] = _a[i]; _a[i] = t;
                    i = p;
                }
            }

            public Node Pop()
            {
                var top = _a[0];
                int last = _a.Count - 1;
                _a[0] = _a[last];
                _a.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = (i << 1) + 1, r = l + 1, s = i;
                    if (l < _a.Count && _a[l].Cost < _a[s].Cost) s = l;
                    if (r < _a.Count && _a[r].Cost < _a[s].Cost) s = r;
                    if (s == i) break;
                    var t = _a[i]; _a[i] = _a[s]; _a[s] = t;
                    i = s;
                }
                return top;
            }
        }

        private readonly double _minX, _minY, _dx, _dy, _rotAngle;
        private readonly Point2d _pivot;
        private readonly int _nx, _ny;
        private readonly byte[,] _blocked;     // 1 = عمود أو سلم أو منور (ممنوع المرور)
        private readonly double[,] _weight;    // 0.55 داخل الطرقة (أولوية عالية)، 1.0 داخل الغرف، 2.8 فوق عتبة باب
        private readonly Point3d[,] _centers;
        private readonly List<DetectedArchColumn> _columns;
        private readonly List<DetectedArchSpace> _stairs;

        public ObstacleAwareOrthogonalRouter(ArchPlanScanResult scan, double columnClearanceMm = 180.0, bool respectWallsAndDoors = true)
        {
            _columns = scan.Columns ?? new List<DetectedArchColumn>();
            _stairs = scan.Stairs ?? new List<DetectedArchSpace>();
            var doors = scan.Doors ?? new List<DetectedArchDoor>();
            var wallSegs = scan.WallSegments ?? new List<(Point2d A, Point2d B)>();

            _rotAngle = Math.Abs(scan.DominantAngleRad) > (0.4 * Math.PI / 180.0) ? scan.DominantAngleRad : 0.0;
            _pivot = new Point2d((scan.PlanMinX + scan.PlanMaxX) * 0.5, (scan.PlanMinY + scan.PlanMaxY) * 0.5);

            double rMinX = scan.PlanMinX, rMinY = scan.PlanMinY, rMaxX = scan.PlanMaxX, rMaxY = scan.PlanMaxY;
            if (_rotAngle != 0.0 && scan.AllSpaces.Count > 0)
            {
                rMinX = double.MaxValue; rMinY = double.MaxValue; rMaxX = double.MinValue; rMaxY = double.MinValue;
                foreach (var sp in scan.AllSpaces)
                {
                    foreach (var v in sp.Polygon)
                    {
                        Point2d rv = ToLocal(v);
                        if (rv.X < rMinX) rMinX = rv.X; if (rv.Y < rMinY) rMinY = rv.Y;
                        if (rv.X > rMaxX) rMaxX = rv.X; if (rv.Y > rMaxY) rMaxY = rv.Y;
                    }
                }
            }

            double pad = 800.0;
            _minX = rMinX - pad;
            _minY = rMinY - pad;
            double w = Math.Max(2000.0, (rMaxX - rMinX) + 2.0 * pad);
            double h = Math.Max(2000.0, (rMaxY - rMinY) + 2.0 * pad);

            double step = Math.Max(160.0, Math.Max(w, h) / 96.0);
            _nx = Math.Max(16, Math.Min(115, (int)Math.Ceiling(w / step)));
            _ny = Math.Max(16, Math.Min(115, (int)Math.Ceiling(h / step)));
            _dx = w / _nx;
            _dy = h / _ny;

            _blocked = new byte[_ny, _nx];
            _weight = new double[_ny, _nx];
            _centers = new Point3d[_ny, _nx];

            for (int r = 0; r < _ny; r++)
            {
                for (int c = 0; c < _nx; c++)
                {
                    double lx = _minX + (c + 0.5) * _dx;
                    double ly = _minY + (r + 0.5) * _dy;
                    Point2d wp2 = ToWorld(new Point2d(lx, ly));
                    double cx = wp2.X, cy = wp2.Y;
                    _centers[r, c] = new Point3d(cx, cy, 0.0);
                    Point2d p2 = wp2;

                    bool isBlocked = false;
                    foreach (var col in _columns)
                    {
                        if (cx >= col.MinX - columnClearanceMm && cx <= col.MaxX + columnClearanceMm &&
                            cy >= col.MinY - columnClearanceMm && cy <= col.MaxY + columnClearanceMm)
                        {
                            isBlocked = true;
                            break;
                        }
                    }

                    if (!isBlocked)
                    {
                        foreach (var st in _stairs)
                        {
                            if (cx >= st.MinX && cx <= st.MaxX && cy >= st.MinY && cy <= st.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, st.Polygon) &&
                                SprinklerPolygonCalculator.DistanceToEdgesMm(p2, st.Polygon) > 120.0)
                            {
                                isBlocked = true;
                                break;
                            }
                        }
                    }

                    if (!isBlocked && scan.Shafts != null)
                    {
                        foreach (var sh in scan.Shafts)
                        {
                            if (cx >= sh.MinX && cx <= sh.MaxX && cy >= sh.MinY && cy <= sh.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, sh.Polygon) &&
                                SprinklerPolygonCalculator.DistanceToEdgesMm(p2, sh.Polygon) > 120.0)
                            {
                                isBlocked = true;
                                break;
                            }
                        }
                    }

                    _blocked[r, c] = isBlocked ? (byte)1 : (byte)0;

                    bool inCorr = false;
                    if (!isBlocked && scan.Corridors != null)
                    {
                        foreach (var corr in scan.Corridors)
                        {
                            if (cx >= corr.MinX && cx <= corr.MaxX && cy >= corr.MinY && cy <= corr.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, corr.Polygon))
                            {
                                inCorr = true;
                                break;
                            }
                        }
                    }

                    bool nearDoor = false;
                    if (!isBlocked)
                    {
                        foreach (var d in doors)
                        {
                            if (Math.Abs(cx - d.Position.X) <= 320.0 && Math.Abs(cy - d.Position.Y) <= 320.0)
                            {
                                nearDoor = true;
                                break;
                            }
                        }
                    }

                    _weight[r, c] = nearDoor ? 1.85 : (inCorr ? 0.50 : 1.0);
                }
            }

            // حظر جميع الجدران المعمارية (حتى لا تخترق المواسير أو الصاج أو مسارات الهروب الغرف) وفتح ممرات عند الأبواب فقط!
            if (respectWallsAndDoors && wallSegs.Count > 0)
            {
                foreach (var ws in wallSegs)
                {
                    double wdx = ws.B.X - ws.A.X;
                    double wdy = ws.B.Y - ws.A.Y;
                    double wL = Math.Sqrt(wdx * wdx + wdy * wdy);
                    if (wL < 80.0) continue;
                    int steps = Math.Max(1, (int)Math.Ceiling(wL / (Math.Min(_dx, _dy) * 0.45)));
                    for (int k = 0; k <= steps; k++)
                    {
                        double t = (double)k / steps;
                        Point2d lw = ToLocal(new Point2d(ws.A.X + wdx * t, ws.A.Y + wdy * t));
                        int cc = (int)((lw.X - _minX) / _dx);
                        int rr = (int)((lw.Y - _minY) / _dy);
                        if (rr >= 0 && rr < _ny && cc >= 0 && cc < _nx)
                            _blocked[rr, cc] = 1;
                    }
                }

                // فتح بوابات عبور عند كل باب مكتشف (عرض 520مم) ليمر الإنسان أو الفرع من الباب فقط!
                foreach (var d in doors)
                {
                    Point2d ld = ToLocal(new Point2d(d.Position.X, d.Position.Y));
                    double portalR = Math.Max(340.0, d.WidthMm * 0.48);
                    int cMin = Math.Max(0, (int)((ld.X - portalR - _minX) / _dx));
                    int cMax = Math.Min(_nx - 1, (int)((ld.X + portalR - _minX) / _dx));
                    int rMin = Math.Max(0, (int)((ld.Y - portalR - _minY) / _dy));
                    int rMax = Math.Min(_ny - 1, (int)((ld.Y + portalR - _minY) / _dy));
                    for (int rr = rMin; rr <= rMax; rr++)
                    {
                        for (int cc = cMin; cc <= cMax; cc++)
                        {
                            if (_centers[rr, cc].DistanceTo(d.Position) <= portalR)
                                _blocked[rr, cc] = 0;
                        }
                    }
                }
            }
        }

        public Point2d NudgePointAwayFromColumns(Point2d pt, List<Point2d> roomPoly, double clearanceMm = 380.0)
        {
            foreach (var col in _columns)
            {
                if (pt.X >= col.MinX - clearanceMm && pt.X <= col.MaxX + clearanceMm &&
                    pt.Y >= col.MinY - clearanceMm && pt.Y <= col.MaxY + clearanceMm)
                {
                    Point2d[] cands =
                    {
                        new Point2d(col.MaxX + clearanceMm + 50.0, pt.Y),
                        new Point2d(col.MinX - clearanceMm - 50.0, pt.Y),
                        new Point2d(pt.X, col.MaxY + clearanceMm + 50.0),
                        new Point2d(pt.X, col.MinY - clearanceMm - 50.0)
                    };
                    Point2d best = pt;
                    double bestD = double.MaxValue;
                    foreach (var cand in cands)
                    {
                        if (roomPoly != null && !SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, roomPoly))
                            continue;
                        double d = pt.GetDistanceTo(cand);
                        if (d < bestD) { bestD = d; best = cand; }
                    }
                    return best;
                }
            }
            return pt;
        }

        public List<Point3d> Route(Point3d startPt, Point3d endPt)
        {
            if (startPt.DistanceTo(endPt) < 120.0)
                return new List<Point3d> { startPt, endPt };

            var sCell = NearestFreeCell(startPt);
            var eCell = NearestFreeCell(endPt);
            if (sCell.R < 0 || eCell.R < 0)
                return DirectOrthogonal(startPt, endPt);

            var dist = new double[_ny, _nx];
            var pR = new int[_ny, _nx];
            var pC = new int[_ny, _nx];
            for (int r = 0; r < _ny; r++)
                for (int c = 0; c < _nx; c++)
                { dist[r, c] = double.MaxValue; pR[r, c] = -1; pC[r, c] = -1; }

            var heap = new MinHeap();
            dist[sCell.R, sCell.C] = 0.0;
            heap.Push(0.0, sCell.R, sCell.C);

            int[] drs = { -1, 1, 0, 0 };
            int[] dcs = { 0, 0, -1, 1 };
            double[] stepLens = { _dy, _dy, _dx, _dx };

            while (heap.Count > 0)
            {
                var cur = heap.Pop();
                if (cur.R == eCell.R && cur.C == eCell.C) break;
                if (cur.Cost > dist[cur.R, cur.C] + 1e-4) continue;

                for (int m = 0; m < 4; m++)
                {
                    int nr = cur.R + drs[m], nc = cur.C + dcs[m];
                    if (nr < 0 || nr >= _ny || nc < 0 || nc >= _nx) continue;
                    if (_blocked[nr, nc] != 0 && !(nr == eCell.R && nc == eCell.C)) continue;

                    double turnPenalty = 0.0;
                    int pr = pR[cur.R, cur.C], pc = pC[cur.R, cur.C];
                    if (pr >= 0 && ((cur.R - pr) != drs[m] || (cur.C - pc) != dcs[m]))
                        turnPenalty = 160.0;

                    double nd = cur.Cost + stepLens[m] * _weight[nr, nc] + turnPenalty;
                    if (nd < dist[nr, nc])
                    {
                        dist[nr, nc] = nd;
                        pR[nr, nc] = cur.R;
                        pC[nr, nc] = cur.C;
                        heap.Push(nd, nr, nc);
                    }
                }
            }

            if (dist[eCell.R, eCell.C] > 1e20)
                return DirectOrthogonal(startPt, endPt);

            var rev = new List<Point3d>();
            int cr = eCell.R, cc = eCell.C;
            int guard = _nx * _ny + 10;
            while (cr >= 0 && cc >= 0 && guard-- > 0)
            {
                rev.Add(_centers[cr, cc]);
                int nr = pR[cr, cc], nc = pC[cr, cc];
                cr = nr; cc = nc;
            }
            rev.Reverse();

            var localFull = new List<Point2d> { ToLocal(new Point2d(startPt.X, startPt.Y)) };
            foreach (var p in rev)
            {
                Point2d lp = ToLocal(new Point2d(p.X, p.Y));
                Point2d prev = localFull[localFull.Count - 1];
                if (Math.Abs(lp.X - prev.X) > 20.0 && Math.Abs(lp.Y - prev.Y) > 20.0)
                    localFull.Add(new Point2d(lp.X, prev.Y));
                localFull.Add(lp);
            }
            Point2d lEnd = ToLocal(new Point2d(endPt.X, endPt.Y));
            Point2d lLast = localFull[localFull.Count - 1];
            if (Math.Abs(lEnd.X - lLast.X) > 20.0 && Math.Abs(lEnd.Y - lLast.Y) > 20.0)
                localFull.Add(new Point2d(lEnd.X, lLast.Y));
            localFull.Add(lEnd);

            var worldFull = localFull.Select(lp => { var wp = ToWorld(lp); return new Point3d(wp.X, wp.Y, 0.0); }).ToList();
            return SimplifyOrthogonal(worldFull);
        }

        private Point2d ToLocal(Point2d wp)
        {
            if (_rotAngle == 0.0) return wp;
            double c = Math.Cos(-_rotAngle), s = Math.Sin(-_rotAngle);
            double dx = wp.X - _pivot.X, dy = wp.Y - _pivot.Y;
            return new Point2d(_pivot.X + dx * c - dy * s, _pivot.Y + dx * s + dy * c);
        }

        private Point2d ToWorld(Point2d lp)
        {
            if (_rotAngle == 0.0) return lp;
            double c = Math.Cos(_rotAngle), s = Math.Sin(_rotAngle);
            double dx = lp.X - _pivot.X, dy = lp.Y - _pivot.Y;
            return new Point2d(_pivot.X + dx * c - dy * s, _pivot.Y + dx * s + dy * c);
        }

        private (int R, int C) NearestFreeCell(Point3d pt)
        {
            Point2d lp = ToLocal(new Point2d(pt.X, pt.Y));
            int c0 = Math.Max(0, Math.Min(_nx - 1, (int)((lp.X - _minX) / _dx)));
            int r0 = Math.Max(0, Math.Min(_ny - 1, (int)((lp.Y - _minY) / _dy)));
            if (_blocked[r0, c0] == 0) return (r0, c0);

            int bestR = -1, bestC = -1;
            double bestD = double.MaxValue;
            for (int r = Math.Max(0, r0 - 6); r <= Math.Min(_ny - 1, r0 + 6); r++)
            {
                for (int c = Math.Max(0, c0 - 6); c <= Math.Min(_nx - 1, c0 + 6); c++)
                {
                    if (_blocked[r, c] != 0) continue;
                    double d = _centers[r, c].DistanceTo(pt);
                    if (d < bestD) { bestD = d; bestR = r; bestC = c; }
                }
            }
            return (bestR, bestC);
        }

        private static List<Point3d> DirectOrthogonal(Point3d a, Point3d b)
        {
            var pts = new List<Point3d> { a };
            if (Math.Abs(b.X - a.X) > 40.0 && Math.Abs(b.Y - a.Y) > 40.0)
                pts.Add(new Point3d(b.X, a.Y, 0.0));
            pts.Add(b);
            return pts;
        }

        private static List<Point3d> SimplifyOrthogonal(List<Point3d> raw)
        {
            if (raw.Count <= 2) return raw;
            var simp = new List<Point3d> { raw[0] };
            for (int i = 1; i < raw.Count; i++)
            {
                Point3d p = raw[i];
                if (p.DistanceTo(simp[simp.Count - 1]) < 25.0) continue;
                if (simp.Count >= 2)
                {
                    Point3d a = simp[simp.Count - 2];
                    Point3d b = simp[simp.Count - 1];
                    bool colX = Math.Abs(a.X - b.X) < 25.0 && Math.Abs(b.X - p.X) < 25.0;
                    bool colY = Math.Abs(a.Y - b.Y) < 25.0 && Math.Abs(b.Y - p.Y) < 25.0;
                    if (colX || colY)
                    {
                        simp[simp.Count - 1] = p;
                        continue;
                    }
                }
                simp.Add(p);
            }
            return simp;
        }
    }
}
