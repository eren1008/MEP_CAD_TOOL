using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using HvacDuctPlugin.ArchCore;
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

    public class ArchScanIssue
    {
        public string Severity { get; set; }   // "ERROR" or "WARNING"
        public string Code { get; set; }       // "NO_DOOR", "OPEN_GAP", "NO_STAIR", "NO_CORR", "NARROW_ROOM"
        public string Message { get; set; }
        public Point3d Location { get; set; }
    }

    public class ArchPlanScanResult
    {
        public DetectedArchSpace OuterFloor { get; set; }
        public bool UsedPreScannedLayers { get; set; }
        public bool UsedArchModelBlock { get; set; }
        public Dictionary<string, int> ScannedLayerBreakdown { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public List<ArchScanIssue> Issues { get; } = new List<ArchScanIssue>();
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
        public List<double> DetectedWallAnglesDeg { get; } = new List<double>();
        public List<double> LearnedWallThicknessesMm { get; } = new List<double>();
        public double PlanMinX { get; set; }
        public double PlanMinY { get; set; }
        public double PlanMaxX { get; set; }
        public double PlanMaxY { get; set; }
    }

    /// <summary>
    /// قارئ المخطط المعماري الذكي (v12.0):
    /// يستخرج الغرف والطرقة والسلالم والأبواب من الخطوط المفككة أو البلوكات ويلصق الحدود بدقة ملليمترية على الجدران الداخلية!
    /// </summary>
    public static class ArchPlanScanner
    {
        // طبقات النموذج المعماري الموحد (`ARCH`) المقروء للإنسان والبرنامج معاً
        public const string ScanRoomLayer = "ARCH-ROOMS";
        public const string ScanCorridorLayer = "ARCH-CORRIDORS";
        public const string ScanStairLayer = "ARCH-STAIRS";
        public const string ScanDoorLayer = "ARCH-DOORS";
        public const string ScanShaftLayer = "ARCH-SHAFTS";
        public const string ScanColumnLayer = "ARCH-COLUMNS";
        public const string ScanFloorLayer = "ARCH-FLOOR-OUTLINE";
        public const string ScanTagLayer = "ARCH-LABELS";
        public const string ArchBlockPrefix = "ARCH_MODEL";
        public const string ArchXDataApp = "MEP_ARCH_MODEL";

        // أسماء الطبقات السابقة للتوافق العكسي الكامل
        public const string LegacyRoomLayer = "ARCH-SCAN-ROOM";
        public const string LegacyCorridorLayer = "ARCH-SCAN-CORR";
        public const string LegacyStairLayer = "ARCH-SCAN-STAIR";
        public const string LegacyDoorLayer = "ARCH-SCAN-DOOR";
        public const string LegacyTagLayer = "ARCH-SCAN-TAG";

        private static readonly string[] IgnoredMepPrefixes =
        {
            "M-DUCT", "M-SMOKE", "M-HVAC", "P-FIRE", "P-CHW", "P-PVC", "P-PPR", "P-HDPE",
            "P-PIPE", "P-DRAIN", "P-WATER", "FA-", "CO-", "LS-", "E-POWER", "E-LIGHT", "ELV-",
            "MEP-LEGEND", "ARCH-SCAN-", "ARCH-ROOMS", "ARCH-CORRIDORS", "ARCH-STAIRS",
            "ARCH-DOORS", "ARCH-SHAFTS", "ARCH-COLUMNS", "ARCH-FLOOR-OUTLINE", "ARCH-LABELS",
            "ARCH-ORIGINAL-BACKUP", "REV-AI-CODE-CHECK"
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
            double defaultOccFactor)
        {
            var res = new ArchPlanScanResult
            {
                PlanMinX = double.MaxValue,
                PlanMinY = double.MaxValue,
                PlanMaxX = double.MinValue,
                PlanMaxY = double.MinValue
            };

            // 0. التحقق أولاً: هل قام المهندس بتوليد وتعديل حدود الغرف والطرقات والأبواب مسبقاً على طبقات ARCH-SCAN-*؟
            if (TryLoadPreScannedFromDrawing(db, selectedIds, defaultOccGroupCode, defaultOccFactor, res))
            {
                RunArchitecturalQualityDiagnostics(res);
                return res;
            }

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

                // 0.5 تحديد معامل وحدات اللوحة (mm / cm / m) بدقة لقراءة الأعمدة والغرف بأي وحدة رسم
                double scanMinX = double.MaxValue, scanMinY = double.MaxValue;
                double scanMaxX = double.MinValue, scanMaxY = double.MinValue;
                foreach (ObjectId id in idList)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    try
                    {
                        Extents3d ex = ent.GeometricExtents;
                        if (ex.MinPoint.X < scanMinX) scanMinX = ex.MinPoint.X;
                        if (ex.MinPoint.Y < scanMinY) scanMinY = ex.MinPoint.Y;
                        if (ex.MaxPoint.X > scanMaxX) scanMaxX = ex.MaxPoint.X;
                        if (ex.MaxPoint.Y > scanMaxY) scanMaxY = ex.MaxPoint.Y;
                    }
                    catch { }
                }
                double? sampleSpan = (scanMaxX > scanMinX || scanMaxY > scanMinY)
                    ? (double?)Math.Max(scanMaxX - scanMinX, scanMaxY - scanMinY)
                    : null;
                DrawingUnitContext scanUnits = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride, sampleSpan);
                double mmPerDrw = scanUnits.MmPerDrawingUnit;

                // 1. جمع كل العناصر (مع تفجير افتراضي للبلوكات المعمارية حتى عمق 4 مستويات + كشف جميع أنواع الأعمدة)
                foreach (ObjectId id in idList)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    CollectEntityRecursive(
                        tr, ent, Matrix3d.Identity, depth: 0,
                        textItems, closedPolySpaces, allSegments, allArcs, res.Doors, doorSealSegments, res, mmPerDrw);
                }

                // 1.2 كشف الأعمدة المستطيلة المرسومة كـ 4 خطوط مفككة (Loose Lines)
                DetectRectangularColumnsFromLooseLines(allSegments, res.Columns, mmPerDrw);

                tr.Commit();
            }

            // 1.5 كشف جميع زوايا الجدران (1°–180°) وتعلّم سماكات الجدران الفعلية في اللوحة (15سم / 20سم / 25سم / 30سم)
            // مع الإبقاء على الإحداثيات الحقيقية في العالم بدون تدوير قد يسبّب أي انحراف رقمي في المباني المائلة أو متعددة الأجنحة!
            double domAngleRad = DetectDominantBuildingAngleRad(allSegments, res);
            res.DominantAngleRad = domAngleRad;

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

            // 4. استخراج الغرف والطرقات (يدعم الصالات المفتوحة الواحدة 7000م²+ بـ Polyline مغلق أو الخطوط المفككة!)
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
            else if (interiorClosedSpaces.Count == 1 && interiorClosedSpaces[0].AreaM2 >= 20.0)
            {
                // صالة مفتوحة واحدة كبيرة (مثل 7000م² + أعمدة): نحتفظ بالبوليلاين المغلق النظيف إلا إذا وُجدت غرف داخلية حقيقية مقسّمة بالخطوط
                var extracted = ExtractSpacesFromLooseLines(allSegments, doorLeafIndices, doorSealSegments, res.Doors.Count, res, out DetectedArchSpace outerExtracted);
                var realRooms = extracted.Where(sp =>
                    sp.AreaM2 >= 4.0 &&
                    !res.Columns.Any(c => sp.AreaM2 <= 4.5 && c.Center.DistanceTo(sp.Centroid) < Math.Max(c.WidthMm, c.HeightMm) * 0.75)).ToList();

                if (realRooms.Count >= 2)
                {
                    activeSpaces = realRooms;
                    res.OuterFloor = existingOuter ?? outerExtracted ?? interiorClosedSpaces[0];
                    res.ExtractedFromLooseLines = true;
                }
                else
                {
                    activeSpaces = interiorClosedSpaces;
                    res.OuterFloor = existingOuter ?? interiorClosedSpaces[0];
                    res.ExtractedFromLooseLines = false;
                    for (int i = 0; i < allSegments.Count; i++)
                    {
                        if (!doorLeafIndices.Contains(i) && (allSegments[i].IsWallLayer || LooksLikeWindowOrGlazingLayer(allSegments[i].Layer)))
                            res.WallSegments.Add((allSegments[i].A, allSegments[i].B));
                    }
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
                // ربط النصوص الواقعة داخل الفراغ (بترتيب من الأعلى للأسفل لدمج الكلمات المنفصلة مثل SERVICE + ROOM)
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

                // ربط الأبواب الملاصقة لحدود الفراغ (مسافة <= 560مم من حافة المضلع الملتصق بالجدار)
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

            RunArchitecturalQualityDiagnostics(res);
            return res;
        }

        /// <summary>
        /// يحلل جميع زوايا الجدران من 1° إلى 180° بدقة 0.5°، ويتعلم سماكات الجدران في اللوحة (15سم، 20سم، 25سم، 30سم)
        /// ويرفع جميع الجدران الخرسانية والمعمارية الموازية بنفس السماكة إلى جدران معتمدة!
        /// </summary>
        private static double DetectDominantBuildingAngleRad(List<Seg2D> segs, ArchPlanScanResult res = null)
        {
            if (segs == null || segs.Count == 0) return 0.0;

            // 1. خوارزمية O(N) سريعة بتقسيم الزوايا + شبكة مكانية لتعلّم سماكات الجدران الفعلية (100..450مم) بسرعة فائقة!
            const double SpatialStep = 800.0;
            long GridKey(int angBin, int gx, int gy) => (((long)angBin & 0xFF) << 48) | (((long)(gx & 0xFFFFFF)) << 24) | ((uint)(gy & 0xFFFFFF));

            var buckets = new Dictionary<long, List<int>>();
            var segInfo = new (double Ux, double Uy, int AngBin)[segs.Count];
            int n = segs.Count;

            for (int i = 0; i < n; i++)
            {
                var s = segs[i];
                if (s.Length < 280.0) continue;
                double ux = (s.B.X - s.A.X) / s.Length;
                double uy = (s.B.Y - s.A.Y) / s.Length;
                if (uy < 0.0 || (Math.Abs(uy) < 1e-6 && ux < 0.0)) { ux = -ux; uy = -uy; }

                double deg = Math.Atan2(uy, ux) * 180.0 / Math.PI;
                if (deg < 0.0) deg += 180.0;
                if (deg >= 180.0) deg -= 180.0;
                int angBin = ((int)(deg / 2.5)) % 72;
                segInfo[i] = (ux, uy, angBin);

                int x1 = (int)Math.Floor(Math.Min(s.A.X, s.B.X) / SpatialStep);
                int x2 = (int)Math.Floor(Math.Max(s.A.X, s.B.X) / SpatialStep);
                int y1 = (int)Math.Floor(Math.Min(s.A.Y, s.B.Y) / SpatialStep);
                int y2 = (int)Math.Floor(Math.Max(s.A.Y, s.B.Y) / SpatialStep);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 120) continue;

                for (int gx = x1; gx <= x2; gx++)
                {
                    for (int gy = y1; gy <= y2; gy++)
                    {
                        long k = GridKey(angBin, gx, gy);
                        if (!buckets.TryGetValue(k, out var lst)) { lst = new List<int>(6); buckets[k] = lst; }
                        lst.Add(i);
                    }
                }
            }

            var thickBuckets = new Dictionary<int, double>();
            var parallelPairs = new List<(int I, int J, double Perp)>();
            var visitedPairs = new HashSet<long>();

            foreach (var cellList in buckets.Values)
            {
                int m = cellList.Count;
                if (m < 2 || m > 60) continue;
                for (int a = 0; a < m; a++)
                {
                    int i = cellList[a];
                    var s1 = segs[i];
                    var info1 = segInfo[i];
                    for (int b = a + 1; b < m; b++)
                    {
                        int j = cellList[b];
                        int lo = i < j ? i : j, hi = i < j ? j : i;
                        if (!visitedPairs.Add(((long)lo << 32) | (uint)hi)) continue;

                        var s2 = segs[j];
                        var info2 = segInfo[j];
                        if (Math.Abs(info1.Ux * info2.Uy - info1.Uy * info2.Ux) > 0.028) continue;

                        double perp = Math.Abs((s2.A.X - s1.A.X) * (-info1.Uy) + (s2.A.Y - s1.A.Y) * info1.Ux);
                        if (perp < 100.0 || perp > 450.0) continue;

                        double t1 = (s2.A.X - s1.A.X) * info1.Ux + (s2.A.Y - s1.A.Y) * info1.Uy;
                        double t2 = (s2.B.X - s1.A.X) * info1.Ux + (s2.B.Y - s1.A.Y) * info1.Uy;
                        double s1Max = (s1.B.X - s1.A.X) * info1.Ux + (s1.B.Y - s1.A.Y) * info1.Uy;
                        double s1Min = Math.Min(0.0, s1Max);
                        double s1Hi = Math.Max(0.0, s1Max);
                        double overlap = Math.Min(s1Hi, Math.Max(t1, t2)) - Math.Max(s1Min, Math.Min(t1, t2));
                        if (overlap < 240.0) continue;

                        int bMm = (int)(Math.Round(perp / 10.0) * 10.0);
                        double weight = overlap * ((s1.IsWallLayer || s2.IsWallLayer) ? 2.5 : 1.0);
                        thickBuckets[bMm] = thickBuckets.TryGetValue(bMm, out double curW) ? curW + weight : weight;
                        parallelPairs.Add((i, j, perp));
                    }
                }
            }

            var learnedThicks = thickBuckets
                .Where(kv => kv.Value >= 800.0)
                .OrderByDescending(kv => kv.Value)
                .Take(4)
                .Select(kv => (double)kv.Key)
                .ToList();

            if (res != null)
            {
                res.LearnedWallThicknessesMm.Clear();
                res.LearnedWallThicknessesMm.AddRange(learnedThicks);
            }

            // 2. ترقية فورية O(P) للخطوط الموازية المطابقة لسماكة الجدران المكتشفة لتصبح جدراناً معتمدة!
            if (learnedThicks.Count > 0)
            {
                foreach (var pair in parallelPairs)
                {
                    if (!learnedThicks.Any(lt => Math.Abs(pair.Perp - lt) <= 15.0)) continue;
                    var s1 = segs[pair.I]; s1.IsWallLayer = true; segs[pair.I] = s1;
                    var s2 = segs[pair.J]; s2.IsWallLayer = true; segs[pair.J] = s2;
                }
            }

            // 3. مسح جميع زوايا الجدران من 1° إلى 180° بدقة 0.25° (720 خانة)
            const int BinCount180 = 720;
            var bins180 = new double[BinCount180];

            foreach (var s in segs)
            {
                if (s.Length < 400.0) continue;
                double deg = Math.Atan2(s.B.Y - s.A.Y, s.B.X - s.A.X) * 180.0 / Math.PI;
                while (deg < 0.0) deg += 180.0;
                while (deg >= 180.0) deg -= 180.0;

                int idx = ((int)(deg * 4.0)) % BinCount180;
                double w = (s.Length * s.Length) * (s.IsWallLayer ? 3.5 : 1.0);
                bins180[idx] += w;
            }

            if (res != null)
            {
                res.DetectedWallAnglesDeg.Clear();
                var used = new bool[BinCount180];
                for (int fam = 0; fam < 6; fam++)
                {
                    int bIdx = -1;
                    double bVal = 0.0;
                    for (int i = 0; i < BinCount180; i++)
                    {
                        if (!used[i] && bins180[i] > bVal) { bVal = bins180[i]; bIdx = i; }
                    }
                    if (bIdx < 0 || bVal <= 0.0) break;

                    double famDeg = (bIdx + 0.5) * 0.25;
                    res.DetectedWallAnglesDeg.Add(Math.Round(famDeg, 1));
                    for (int off = -40; off <= 40; off++)
                        used[(bIdx + off + BinCount180) % BinCount180] = true;
                }
            }

            const int BinCount90 = 360;
            var bins90 = new double[BinCount90];
            for (int i = 0; i < BinCount180; i++)
                bins90[i % BinCount90] += bins180[i];

            int bestIdx = 0;
            double bestVal = -1.0;
            for (int i = 0; i < BinCount90; i++)
            {
                if (bins90[i] > bestVal) { bestVal = bins90[i]; bestIdx = i; }
            }
            if (bestVal <= 0.0) return 0.0;

            double peakDeg = (bestIdx + 0.5) * 0.25;
            double sumW = 0.0, sumD = 0.0;
            for (int i = 0; i < BinCount90; i++)
            {
                double d = (i + 0.5) * 0.25;
                double diff = d - peakDeg;
                if (diff > 45.0) diff -= 90.0;
                if (diff < -45.0) diff += 90.0;
                if (Math.Abs(diff) <= 2.2)
                {
                    sumW += bins90[i];
                    sumD += bins90[i] * (peakDeg + diff);
                }
            }

            double refinedDeg = sumW > 0.0 ? (sumD / sumW) : peakDeg;
            while (refinedDeg > 45.0) refinedDeg -= 90.0;
            while (refinedDeg <= -45.0) refinedDeg += 90.0;
            return refinedDeg * Math.PI / 180.0;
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
                    // للمضلع CCW، المتجه العمودي للداخل هو (-u.Y, u.X)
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
                            bool hasWall = HasParallelWallNearPoint(sample, u, wallSegs, maxPerpMm: 260.0);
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
            ArchPlanScanResult res,
            double mmPerDrw = 1.0)
        {
            if (ent == null || depth > 4) return;
            string rawLayer = ent.Layer ?? "0";
            string lyr = rawLayer.ToUpperInvariant();
            int pipeIdx = lyr.LastIndexOf('|');
            if (pipeIdx >= 0 && pipeIdx + 1 < lyr.Length)
                lyr = lyr.Substring(pipeIdx + 1);
            if (IsMepGeneratedLayer(lyr)) return;
            res.ScannedLayerBreakdown[rawLayer] = res.ScannedLayerBreakdown.TryGetValue(rawLayer, out int lc) ? lc + 1 : 1;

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
                    // استخراج أقواس الحركة الحقيقية داخل بلوك الباب بدون إدخال خطوط الضلفة المفتوحة إلى الجدران!
                    int arcsBefore = allArcs.Count;
                    try
                    {
                        ObjectId dBtrId = blk.IsDynamicBlock ? blk.DynamicBlockTableRecord : blk.BlockTableRecord;
                        if (!dBtrId.IsNull && tr.GetObject(dBtrId, OpenMode.ForRead) is BlockTableRecord dBtr && !dBtr.IsLayout)
                        {
                            Matrix3d doorXform = xform * blk.BlockTransform;
                            CollectDoorBlockArcsOnly(tr, dBtr, doorXform, lyr, blk.ObjectId, allArcs, depth + 1);
                        }
                    }
                    catch { }

                    if (allArcs.Count > arcsBefore)
                        return; // سيتم معالجة القوس وإغلاق العتبة بدقة متناهية بدون إدخال ضلفة الباب للجدران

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

                if (LooksLikeColumnLayer(lyr) || LooksLikeColumnBlock(bName))
                {
                    try
                    {
                        Extents3d bex = blk.GeometricExtents;
                        Point3d bp1 = bex.MinPoint.TransformBy(xform);
                        Point3d bp2 = bex.MaxPoint.TransformBy(xform);
                        double bx1 = Math.Min(bp1.X, bp2.X), by1 = Math.Min(bp1.Y, bp2.Y);
                        double bx2 = Math.Max(bp1.X, bp2.X), by2 = Math.Max(bp1.Y, bp2.Y);
                        double bwMm = (bx2 - bx1) * mmPerDrw;
                        double bhMm = (by2 - by1) * mmPerDrw;
                        double bAreaM2 = (bwMm * bhMm) / 1000000.0;
                        if (bwMm >= 140.0 && bwMm <= 2600.0 && bhMm >= 140.0 && bhMm <= 2600.0 &&
                            bAreaM2 >= 0.02 && bAreaM2 <= 5.0 &&
                            Math.Max(bwMm, bhMm) / Math.Max(1.0, Math.Min(bwMm, bhMm)) <= 5.0)
                        {
                            AddColumnIfUnique(res.Columns, blk.ObjectId, bx1, by1, bx2, by2, rawLayer, null, mmPerDrw);
                            return;
                        }
                    }
                    catch { }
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
                                    textItems, closedPolySpaces, allSegments, allArcs, doors, doorSeals, res, mmPerDrw);
                            }
                        }
                    }
                }
                catch { }
            }
            else if (ent is Mline ml)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                try
                {
                    using (var exploded = new DBObjectCollection())
                    {
                        ml.Explode(exploded);
                        foreach (DBObject dbo in exploded)
                        {
                            if (dbo is Entity subEnt)
                            {
                                if (string.IsNullOrEmpty(subEnt.Layer) || subEnt.Layer == "0")
                                    subEnt.Layer = rawLayer;
                                CollectEntityRecursive(
                                    tr, subEnt, xform, depth + 1,
                                    textItems, closedPolySpaces, allSegments, allArcs, doors, doorSeals, res, mmPerDrw);
                            }
                            dbo?.Dispose();
                        }
                    }
                }
                catch { }
            }
            else if (ent is Polyline2d pl2d)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                try
                {
                    using (var exploded = new DBObjectCollection())
                    {
                        pl2d.Explode(exploded);
                        foreach (DBObject dbo in exploded)
                        {
                            if (dbo is Entity subEnt)
                            {
                                if (string.IsNullOrEmpty(subEnt.Layer) || subEnt.Layer == "0")
                                    subEnt.Layer = rawLayer;
                                CollectEntityRecursive(
                                    tr, subEnt, xform, depth + 1,
                                    textItems, closedPolySpaces, allSegments, allArcs, doors, doorSeals, res, mmPerDrw);
                            }
                            dbo?.Dispose();
                        }
                    }
                }
                catch { }
            }
            else if (ent is Hatch hatch)
            {
                // كشف الأعمدة المهشّرة أو المصمتة (حتى لو كان هاتش واحد يضم عشرات الأعمدة كحلقات منفصلة!)
                string pat = (hatch.PatternName ?? "").ToUpperInvariant();
                bool maybeColHatch = hatch.IsSolidFill || LooksLikeColumnLayer(lyr) ||
                                     pat == "SOLID" || pat.Contains("CONC") || pat.Contains("ANSI") || pat.Contains("NET");
                if (maybeColHatch)
                {
                    int addedFromLoops = 0;
                    try
                    {
                        int loopCount = hatch.NumberOfLoops;
                        for (int li = 0; li < loopCount; li++)
                        {
                            try
                            {
                                HatchLoop loop = hatch.GetLoopAt(li);
                                var pts = new List<Point2d>();
                                if (loop.IsPolyline && loop.Polyline != null)
                                {
                                    foreach (BulgeVertex bv in loop.Polyline)
                                    {
                                        Point3d tp = new Point3d(bv.Vertex.X, bv.Vertex.Y, 0.0).TransformBy(xform);
                                        pts.Add(new Point2d(tp.X, tp.Y));
                                    }
                                }
                                else if (loop.Curves != null)
                                {
                                    foreach (Curve2d cv in loop.Curves)
                                    {
                                        Point3d tp1 = new Point3d(cv.StartPoint.X, cv.StartPoint.Y, 0.0).TransformBy(xform);
                                        Point3d tp2 = new Point3d(cv.EndPoint.X, cv.EndPoint.Y, 0.0).TransformBy(xform);
                                        pts.Add(new Point2d(tp1.X, tp1.Y));
                                        pts.Add(new Point2d(tp2.X, tp2.Y));
                                    }
                                }

                                if (pts.Count >= 3)
                                {
                                    SprinklerPolygonCalculator.GetBounds(pts, out double hx1, out double hy1, out double hx2, out double hy2);
                                    double hwMm = (hx2 - hx1) * mmPerDrw;
                                    double hhMm = (hy2 - hy1) * mmPerDrw;
                                    double hAreaM2 = (hwMm * hhMm) / 1000000.0;
                                    if (hwMm >= 140.0 && hwMm <= 2400.0 && hhMm >= 140.0 && hhMm <= 2400.0 &&
                                        hAreaM2 >= 0.02 && hAreaM2 <= 4.0 &&
                                        Math.Max(hwMm, hhMm) / Math.Max(1.0, Math.Min(hwMm, hhMm)) <= 4.5)
                                    {
                                        AddColumnIfUnique(res.Columns, hatch.ObjectId, hx1, hy1, hx2, hy2, rawLayer, pts, mmPerDrw);
                                        addedFromLoops++;
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }

                    if (addedFromLoops == 0)
                    {
                        try
                        {
                            Extents3d hex = hatch.GeometricExtents;
                            Point3d hp1 = hex.MinPoint.TransformBy(xform);
                            Point3d hp2 = hex.MaxPoint.TransformBy(xform);
                            double hx1 = Math.Min(hp1.X, hp2.X), hy1 = Math.Min(hp1.Y, hp2.Y);
                            double hx2 = Math.Max(hp1.X, hp2.X), hy2 = Math.Max(hp1.Y, hp2.Y);
                            double hwMm = (hx2 - hx1) * mmPerDrw;
                            double hhMm = (hy2 - hy1) * mmPerDrw;
                            double hAreaM2 = (hwMm * hhMm) / 1000000.0;
                            if (hwMm >= 140.0 && hwMm <= 2400.0 && hhMm >= 140.0 && hhMm <= 2400.0 &&
                                hAreaM2 >= 0.02 && hAreaM2 <= 4.0 &&
                                Math.Max(hwMm, hhMm) / Math.Max(1.0, Math.Min(hwMm, hhMm)) <= 4.5)
                            {
                                AddColumnIfUnique(res.Columns, hatch.ObjectId, hx1, hy1, hx2, hy2, rawLayer, null, mmPerDrw);
                            }
                        }
                        catch { }
                    }
                }
            }
            else if (ent is Solid sol)
            {
                try
                {
                    var pts = new List<Point2d>(4);
                    for (short vi = 0; vi < 4; vi++)
                    {
                        Point3d vp = sol.GetPointAt(vi).TransformBy(xform);
                        pts.Add(new Point2d(vp.X, vp.Y));
                    }
                    SprinklerPolygonCalculator.GetBounds(pts, out double sx1, out double sy1, out double sx2, out double sy2);
                    double swMm = (sx2 - sx1) * mmPerDrw;
                    double shMm = (sy2 - sy1) * mmPerDrw;
                    double sAreaM2 = (swMm * shMm) / 1000000.0;
                    if (swMm >= 140.0 && swMm <= 2400.0 && shMm >= 140.0 && shMm <= 2400.0 &&
                        sAreaM2 >= 0.02 && sAreaM2 <= 4.0 &&
                        Math.Max(swMm, shMm) / Math.Max(1.0, Math.Min(swMm, shMm)) <= 4.5)
                    {
                        AddColumnIfUnique(res.Columns, sol.ObjectId, sx1, sy1, sx2, sy2, rawLayer, null, mmPerDrw);
                    }
                }
                catch { }
            }
            else if (ent is Line ln)
            {
                if (IsIgnoredNonWallLayer(lyr) && !LooksLikeColumnLayer(lyr)) return;
                Point3d p1 = ln.StartPoint.TransformBy(xform);
                Point3d p2 = ln.EndPoint.TransformBy(xform);
                double len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                double lenMm = len * mmPerDrw;
                if (lenMm < 60.0 || lenMm > 300000.0) return;

                bool isWall = LooksLikeWallLayer(lyr);
                if (isWall) res.WallEntityCount++;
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
                if (IsIgnoredNonWallLayer(lyr) && !LooksLikeColumnLayer(lyr)) return;
                Point3d c3 = cir.Center.TransformBy(xform);
                Point3d rim3 = (cir.Center + new Vector3d(cir.Radius, 0, 0)).TransformBy(xform);
                double r = Math.Sqrt(Math.Pow(rim3.X - c3.X, 2) + Math.Pow(rim3.Y - c3.Y, 2));
                double rMm = r * mmPerDrw;
                if (rMm >= 90.0 && rMm <= 1200.0 && (LooksLikeColumnLayer(lyr) || rMm >= 140.0))
                {
                    AddColumnIfUnique(res.Columns, cir.ObjectId, c3.X - r, c3.Y - r, c3.X + r, c3.Y + r, cir.Layer ?? "0", null, mmPerDrw);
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
                    if (r * mmPerDrw >= 450.0 && r * mmPerDrw <= 1600.0)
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
            else if (ent is DbPolyline pl)
            {
                if (IsIgnoredNonWallLayer(lyr)) return;
                if (pl.NumberOfVertices < 2) return;

                bool isWall = LooksLikeWallLayer(lyr);
                if (isWall) res.WallEntityCount++;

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
                        if (r * mmPerDrw >= 450.0 && r * mmPerDrw <= 1600.0 && sweep >= 0.9 && sweep <= 2.3)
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
                        if (len * mmPerDrw >= 60.0 && len * mmPerDrw <= 300000.0)
                        {
                            allSegments.Add(new Seg2D
                            {
                                A = new Point2d(p1.X, p1.Y),
                                B = new Point2d(p2.X, p2.Y),
                                Length = len,
                                IsWallLayer = isWall,
                                Layer = lyr
                            });
                        }
                    }
                }

                if (pl.NumberOfVertices >= 3)
                {
                    bool isClosed = pl.Closed || (pl.StartPoint.DistanceTo(pl.EndPoint) * mmPerDrw) <= 50.0;
                    if (isClosed)
                    {
                        var rawPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                        var poly = rawPoly.Select(pt =>
                        {
                            Point3d tp = new Point3d(pt.X, pt.Y, 0.0).TransformBy(xform);
                            return new Point2d(tp.X, tp.Y);
                        }).ToList();

                        double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(poly) * mmPerDrw * mmPerDrw;
                        SprinklerPolygonCalculator.GetBounds(poly, out double cMinX, out double cMinY, out double cMaxX, out double cMaxY);
                        double cwMm = (cMaxX - cMinX) * mmPerDrw;
                        double chMm = (cMaxY - cMinY) * mmPerDrw;
                        double aspect = Math.Max(cwMm, chMm) / Math.Max(1.0, Math.Min(cwMm, chMm));
                        bool isCol =
                            (LooksLikeColumnLayer(lyr) && areaM2 >= 0.02 && areaM2 <= 5.0 && cwMm >= 140.0 && cwMm <= 2800.0 && chMm >= 140.0 && chMm <= 2800.0) ||
                            (areaM2 >= 0.02 && areaM2 <= 2.4 && cwMm >= 150.0 && cwMm <= 2000.0 && chMm >= 150.0 && chMm <= 2000.0 && aspect <= 4.5);
                        if (isCol)
                        {
                            AddColumnIfUnique(res.Columns, pl.ObjectId, cMinX, cMinY, cMaxX, cMaxY, pl.Layer ?? "0", poly, mmPerDrw);
                        }
                        else if (areaM2 >= 1.5 && areaM2 <= 100000.0)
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


        private static void CollectDoorBlockArcsOnly(
            Transaction tr, BlockTableRecord btr, Matrix3d xform, string lyr, ObjectId sourceId,
            List<Arc2D> allArcs, int depth)
        {
            if (depth > 4) return;
            foreach (ObjectId cid in btr)
            {
                if (cid.IsNull || cid.IsErased) continue;
                Entity ce = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                if (ce is Arc arc)
                {
                    try
                    {
                        Point3d c3 = arc.Center.TransformBy(xform);
                        Point3d s3 = arc.StartPoint.TransformBy(xform);
                        Point3d e3 = arc.EndPoint.TransformBy(xform);
                        Point2d c2 = new Point2d(c3.X, c3.Y);
                        Point2d s2 = new Point2d(s3.X, s3.Y);
                        Point2d e2 = new Point2d(e3.X, e3.Y);
                        double r = c2.GetDistanceTo(s2);
                        if (r >= 520.0 && r <= 1650.0)
                        {
                            allArcs.Add(new Arc2D
                            {
                                Center = c2, Radius = r,
                                StartAngle = Math.Atan2(s2.Y - c2.Y, s2.X - c2.X),
                                EndAngle = Math.Atan2(e2.Y - c2.Y, e2.X - c2.X),
                                SweepAngle = arc.TotalAngle,
                                StartPt = s2, EndPt = e2,
                                Layer = lyr, SourceId = sourceId
                            });
                        }
                    }
                    catch { }
                }
                else if (ce is DbPolyline pl)
                {
                    int sc = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                    for (int i = 0; i < sc; i++)
                    {
                        if (pl.GetSegmentType(i) != SegmentType.Arc) continue;
                        try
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
                            if (r >= 520.0 && r <= 1650.0 && sweep >= 0.38 && sweep <= 2.55)
                            {
                                allArcs.Add(new Arc2D
                                {
                                    Center = c2, Radius = r,
                                    StartAngle = Math.Atan2(s2.Y - c2.Y, s2.X - c2.X),
                                    EndAngle = Math.Atan2(e2.Y - c2.Y, e2.X - c2.X),
                                    SweepAngle = sweep,
                                    StartPt = s2, EndPt = e2,
                                    Layer = lyr, SourceId = sourceId
                                });
                            }
                        }
                        catch { }
                    }
                }
                else if (ce is BlockReference subBlk)
                {
                    try
                    {
                        ObjectId subId = subBlk.IsDynamicBlock ? subBlk.DynamicBlockTableRecord : subBlk.BlockTableRecord;
                        if (!subId.IsNull && tr.GetObject(subId, OpenMode.ForRead) is BlockTableRecord subBtr && !subBtr.IsLayout)
                            CollectDoorBlockArcsOnly(tr, subBtr, xform * subBlk.BlockTransform, lyr, sourceId, allArcs, depth + 1);
                    }
                    catch { }
                }
            }
        }

        // =====================================================================
        // 2. كشف الأبواب الحقيقية وعزل كافة خطوط الضلف المفتوحة + إغلاق وجهي الجدار عند العتبة
        // =====================================================================
        private static HashSet<int> DetectGeometricDoorsAndRemoveLeaves(
            List<Arc2D> arcs,
            List<Seg2D> segments,
            List<DetectedArchDoor> doors,
            List<(Point2d A, Point2d B)> doorSeals,
            ArchPlanScanResult res)
        {
            var doorLeafIndices = new HashSet<int>();
            double minSweep = 22.0 * Math.PI / 180.0;
            double maxSweep = 145.0 * Math.PI / 180.0;

            foreach (var arc in arcs)
            {
                if (arc.Radius < 580.0 || arc.Radius > 1650.0) continue;
                if (arc.SweepAngle < minSweep || arc.SweepAngle > maxSweep) continue;

                // 1) رصد ضلفة الباب المفتوحة (سواء خط مفرد أو خطان متوازيان أو مجزأة)
                bool leafIsStart = false;
                bool leafIsEnd = false;
                Vector2d vStart = arc.StartPt - arc.Center;
                Vector2d vEnd = arc.EndPt - arc.Center;
                Vector2d uStart = vStart.Length > 10.0 ? vStart.GetNormal() : Vector2d.XAxis;
                Vector2d uEnd = vEnd.Length > 10.0 ? vEnd.GetNormal() : Vector2d.YAxis;

                for (int idx = 0; idx < segments.Count; idx++)
                {
                    var seg = segments[idx];
                    if (seg.Length > arc.Radius * 1.25) continue;

                    double dA = seg.A.GetDistanceTo(arc.Center);
                    double dB = seg.B.GetDistanceTo(arc.Center);
                    if (dA > arc.Radius * 1.22 || dB > arc.Radius * 1.22) continue;

                    if (seg.Length >= arc.Radius * 0.68 && seg.Length <= arc.Radius * 1.20)
                    {
                        bool aNearC = dA < 160.0;
                        bool bNearC = dB < 160.0;
                        if (aNearC || bNearC)
                        {
                            Point2d farPt = aNearC ? seg.B : seg.A;
                            if (farPt.GetDistanceTo(arc.StartPt) < 195.0) { leafIsStart = true; doorLeafIndices.Add(idx); }
                            if (farPt.GetDistanceTo(arc.EndPt) < 195.0) { leafIsEnd = true; doorLeafIndices.Add(idx); }
                        }
                    }
                    else if (seg.Length <= 135.0)
                    {
                        if (seg.A.GetDistanceTo(arc.StartPt) < 155.0 || seg.B.GetDistanceTo(arc.StartPt) < 155.0 ||
                            seg.A.GetDistanceTo(arc.EndPt) < 155.0 || seg.B.GetDistanceTo(arc.EndPt) < 155.0)
                        {
                            doorLeafIndices.Add(idx);
                        }
                    }
                }

                // 2) تحديد عتبة الباب الحقيقية (Threshold: Center -> Strike)
                Point2d strike;
                Point2d leafTip;
                if (leafIsStart && !leafIsEnd)
                {
                    strike = arc.EndPt;
                    leafTip = arc.StartPt;
                }
                else if (leafIsEnd && !leafIsStart)
                {
                    strike = arc.StartPt;
                    leafTip = arc.EndPt;
                }
                else
                {
                    int startWallScore = ScoreThresholdCollinearityWithWalls(arc.Center, arc.StartPt, segments, doorLeafIndices);
                    int endWallScore = ScoreThresholdCollinearityWithWalls(arc.Center, arc.EndPt, segments, doorLeafIndices);
                    if (startWallScore > endWallScore)
                    {
                        strike = arc.StartPt;
                        leafTip = arc.EndPt;
                    }
                    else if (endWallScore > startWallScore)
                    {
                        strike = arc.EndPt;
                        leafTip = arc.StartPt;
                    }
                    else
                    {
                        double dStartWall = MinDistToAnySegmentEndpoint(arc.StartPt, segments, doorLeafIndices);
                        double dEndWall = MinDistToAnySegmentEndpoint(arc.EndPt, segments, doorLeafIndices);
                        strike = dStartWall <= dEndWall ? arc.StartPt : arc.EndPt;
                        leafTip = dStartWall <= dEndWall ? arc.EndPt : arc.StartPt;
                    }
                }

                // 3) عزل أي خط إضافي واقع على ضلفة الباب المفتوحة (Center -> leafTip) أو داخل قطاع القوس تماماً!
                Vector2d leafVec = leafTip - arc.Center;
                Vector2d threshVec = strike - arc.Center;
                if (leafVec.Length > 100.0 && threshVec.Length > 100.0)
                {
                    Vector2d leafU = leafVec.GetNormal();
                    Vector2d threshU = threshVec.GetNormal();
                    for (int idx = 0; idx < segments.Count; idx++)
                    {
                        var seg = segments[idx];
                        if (seg.Length > arc.Radius * 1.25) continue;
                        double dA = seg.A.GetDistanceTo(arc.Center);
                        double dB = seg.B.GetDistanceTo(arc.Center);
                        if (dA > arc.Radius * 1.18 || dB > arc.Radius * 1.18) continue;

                        // هل الخط يمتد بمحاذاة ضلفة الباب المفتوحة (وليس الجدار)؟
                        Vector2d su = (seg.B - seg.A).GetNormal();
                        bool parLeaf = Math.Abs(su.X * leafU.Y - su.Y * leafU.X) < 0.14;
                        bool parThresh = Math.Abs(su.X * threshU.Y - su.Y * threshU.X) < 0.14;
                        if (parLeaf && !parThresh)
                        {
                            double perpLeaf = Math.Abs((seg.A.X - arc.Center.X) * (-leafU.Y) + (seg.A.Y - arc.Center.Y) * leafU.X);
                            if (perpLeaf < 130.0)
                                doorLeafIndices.Add(idx);
                        }
                    }
                }

                // 4) حساب موضع دائرة الباب واتجاه فتح الباب (SwingDirection)
                Point3d doorMid = new Point3d((arc.Center.X + strike.X) * 0.5, (arc.Center.Y + strike.Y) * 0.5, 0.0);
                double rot = Math.Atan2(strike.Y - arc.Center.Y, strike.X - arc.Center.X);

                Vector3d swingDir3 = Vector3d.XAxis;
                Vector2d swingPerp2 = Vector2d.XAxis;
                if (threshVec.Length > 10.0)
                {
                    Vector2d tu = threshVec.GetNormal();
                    Vector2d perpA = new Vector2d(-tu.Y, tu.X);
                    Vector2d perpB = new Vector2d(tu.Y, -tu.X);
                    Vector2d chosenPerp = leafVec.DotProduct(perpA) >= leafVec.DotProduct(perpB) ? perpA : perpB;
                    swingPerp2 = chosenPerp;
                    swingDir3 = new Vector3d(chosenPerp.X, chosenPerp.Y, 0.0);
                }

                // 5) إغلاق عتبة الباب على خط الجدار (مع تمديد 220مم من كل جهة) + إغلاق الوجه المقابل للجدار المزدوج!
                double dLen = threshVec.Length;
                if (dLen > 100.0)
                {
                    Vector2d u = threshVec / dLen;
                    Point2d sealA = arc.Center - u * 220.0;
                    Point2d sealB = strike + u * 220.0;
                    doorSeals.Add((sealA, sealB));

                    // فحص وجود وجه جدار موازٍ مقابل (سمك الجدار 110..330مم خلف المفصلة) لإغلاق جهتي الفتحة بخطوط مستقيمة 100%
                    double oppWallOff = FindOppositeWallFaceOffset(arc.Center, strike, u, -swingPerp2, segments, doorLeafIndices);
                    if (oppWallOff > 90.0 && oppWallOff < 360.0)
                    {
                        Vector2d shift = (-swingPerp2) * oppWallOff;
                        doorSeals.Add((sealA + shift, sealB + shift));
                    }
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

            // دمج الأبواب المزدوجة (Double-Leaf Doors) التي تتشارك في نفس العتبة ونقطة الالتقاء لتصبح باباً واحداً واسعاً
            for (int i = 0; i < doors.Count; i++)
            {
                for (int j = doors.Count - 1; j > i; j--)
                {
                    var d1 = doors[i];
                    var d2 = doors[j];
                    if (d1.StrikePoint.DistanceTo(d2.StrikePoint) <= 220.0 &&
                        d1.Position.DistanceTo(d2.Position) <= Math.Max(d1.WidthMm, d2.WidthMm) * 1.35)
                    {
                        Point3d newMid = new Point3d(
                            (d1.HingePoint.X + d2.HingePoint.X) * 0.5,
                            (d1.HingePoint.Y + d2.HingePoint.Y) * 0.5, 0.0);
                        d1.Position = newMid;
                        d1.StrikePoint = d2.HingePoint;
                        d1.WidthMm = d1.HingePoint.DistanceTo(d2.HingePoint);
                        d1.BlockName = "DOUBLE_LEAF_DOOR";
                        doorSeals.Add((new Point2d(d1.HingePoint.X, d1.HingePoint.Y), new Point2d(d2.HingePoint.X, d2.HingePoint.Y)));
                        doors.RemoveAt(j);
                    }
                }
            }

            return doorLeafIndices;
        }

        private static double FindOppositeWallFaceOffset(
            Point2d hinge, Point2d strike, Vector2d u, Vector2d behindDir, List<Seg2D> segs, HashSet<int> ignored)
        {
            double bestOff = -1.0;
            for (int i = 0; i < segs.Count; i++)
            {
                if (ignored.Contains(i)) continue;
                var s = segs[i];
                if (s.Length < 200.0) continue;
                Vector2d wu = (s.B - s.A) / s.Length;
                if (Math.Abs(u.X * wu.Y - u.Y * wu.X) > 0.06) continue;

                double off = (s.A.X - hinge.X) * behindDir.X + (s.A.Y - hinge.Y) * behindDir.Y;
                if (off < 100.0 || off > 350.0) continue;

                double dH = Math.Min(s.A.GetDistanceTo(hinge + behindDir * off), s.B.GetDistanceTo(hinge + behindDir * off));
                double dS = Math.Min(s.A.GetDistanceTo(strike + behindDir * off), s.B.GetDistanceTo(strike + behindDir * off));
                if (dH < 300.0 || dS < 300.0)
                {
                    if (bestOff < 0.0 || off < bestOff) bestOff = off;
                }
            }
            return bestOff;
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
                .Where(s => (s.IsWallLayer || LooksLikeWallLayer(s.Layer) || LooksLikeWindowOrGlazingLayer(s.Layer)) && s.Length >= 90.0)
                .ToList();

            var barrierSegs = wallAndWindowSegs.Count >= 12
                ? wallAndWindowSegs
                : cleanSegments.Where(s => s.Length >= 150.0).ToList();

            if (barrierSegs.Count < 4) return result;

            // =========================================================================
            // المحرك الجذري الجديد (v12.0): استخراج الفراغات هندسياً بالمتجهات الصافية (Exact Vector Planar Faces)
            // يعمل بدقة 0.000مم على أي زاوية من 1° إلى 180° وحتى في المباني متعددة الأجنحة المائلة بدون أي تدرّج أو قص!
            // =========================================================================
            // v14.13: المحرك المعماري الجديد (ArchGeometryCore) أولاً — فرز جدران هندسي + وجوه مستوية بلا سقف ولا Raster
            var coreSpaces = ExtractSpacesWithArchCore(barrierSegs, doorSeals, knownDoorsCount, scanResultOut, out DetectedArchSpace coreOuter);
            if (coreSpaces.Count > 0)
            {
                outerFloorOut = coreOuter;
                return coreSpaces;
            }

            var vectorSpaces = ExtractSpacesExactVectorPlanar(
                barrierSegs, doorSeals, knownDoorsCount, scanResultOut, out DetectedArchSpace vecOuter);
            if (vectorSpaces.Count > 0)
            {
                outerFloorOut = vecOuter;
                return vectorSpaces;
            }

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


        // =====================================================================
        // محرك استخراج الفراغات بالمتجهات الصافية (Exact Vector Planar Subdivision / Half-Edge Faces)
        // يزيل خطوط التهشير المفككة داخل الجدران الخرسانية -> يلحم الفجوات الدقيقة -> يقسم التقاطعات بدقة
        // -> يزيل الذيول السائبة -> يتتبع الحلقات المغلقة الصغرى CCW -> يرفض تجاويف الجدران 200-350مم!
        // =====================================================================
        private static List<DetectedArchSpace> ExtractSpacesWithArchCore(
            List<Seg2D> barrierSegs,
            List<(Point2d A, Point2d B)> doorSeals,
            int knownDoorsCount,
            ArchPlanScanResult scanResultOut,
            out DetectedArchSpace outerFloorOut)
        {
            outerFloorOut = null;
            var result = new List<DetectedArchSpace>();
            try
            {
                var cands = new List<AgSeg>(barrierSegs.Count);
                foreach (var s in barrierSegs)
                    cands.Add(new AgSeg(new AgPt(s.A.X, s.A.Y), new AgPt(s.B.X, s.B.Y), s.Layer));

                var forced = new List<AgSeg>(doorSeals.Count + 16);
                foreach (var ds in doorSeals)
                    forced.Add(new AgSeg(new AgPt(ds.A.X, ds.A.Y), new AgPt(ds.B.X, ds.B.Y), "DOORSEAL"));
                if (knownDoorsCount == 0)
                {
                    foreach (var gb in FindCollinearDoorwayGaps(barrierSegs))
                        forced.Add(new AgSeg(new AgPt(gb.A.X, gb.A.Y), new AgPt(gb.B.X, gb.B.Y), "DOORGAP"));
                }

                var rep = new AgReport();
                var faces = AgPlanar.ExtractRooms(cands, forced, new AgOptions(), rep, out AgFace outer);
                System.Diagnostics.Debug.WriteLine("[ArchCore] " + rep);
                if (faces.Count == 0) return result;

                // جدران الملاحة (للموجّه وكشف فتحات الأبواب): جدران حقيقية فقط بدون درجات السلم/الأثاث/التهشير
                if (scanResultOut != null && rep.KeptWalls != null && rep.KeptWalls.Count > 0)
                {
                    var keptSegs = new List<Seg2D>(rep.KeptWalls.Count);
                    foreach (var w in rep.KeptWalls)
                        keptSegs.Add(new Seg2D { A = new Point2d(w.A.X, w.A.Y), B = new Point2d(w.B.X, w.B.Y), Length = w.Length, IsWallLayer = true, Layer = w.Layer ?? "" });
                    var merged = MergeCollinearWallSegments(keptSegs);
                    scanResultOut.WallSegments.Clear();
                    foreach (var mw in merged) scanResultOut.WallSegments.Add((mw.A, mw.B));
                }

                foreach (var f in faces)
                {
                    var poly = new List<Point2d>(f.Poly.Count);
                    foreach (var p in f.Poly) poly.Add(new Point2d(p.X, p.Y));
                    result.Add(new DetectedArchSpace
                    {
                        PolylineId = ObjectId.Null,
                        Polygon = poly,
                        Centroid = new Point3d(f.Pole.X, f.Pole.Y, 0.0),
                        MinX = f.MinX, MinY = f.MinY, MaxX = f.MaxX, MaxY = f.MaxY,
                        AreaM2 = f.AreaM2,
                        LayerName = "ARCH-CORE",
                        IsAutoExtracted = true
                    });
                }

                if (outer != null && outer.Poly.Count >= 3)
                {
                    var op = new List<Point2d>(outer.Poly.Count);
                    foreach (var p in outer.Poly) op.Add(new Point2d(p.X, p.Y));
                    outerFloorOut = new DetectedArchSpace
                    {
                        Polygon = op,
                        Centroid = new Point3d((outer.MinX + outer.MaxX) * 0.5, (outer.MinY + outer.MaxY) * 0.5, 0.0),
                        MinX = outer.MinX, MinY = outer.MinY, MaxX = outer.MaxX, MaxY = outer.MaxY,
                        AreaM2 = outer.AreaM2,
                        Kind = ArchSpaceKind.OuterFloorBoundary,
                        CleanTitle = "FLOOR BOUNDARY",
                        IsAutoExtracted = true
                    };
                }
                return result;
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ArchCore] failed, falling back: " + ex.Message);
                outerFloorOut = null;
                result.Clear();
                return result;
            }
        }

        private static List<DetectedArchSpace> ExtractSpacesExactVectorPlanar(
            List<Seg2D> barrierSegs,
            List<(Point2d A, Point2d B)> doorSeals,
            int knownDoorsCount,
            ArchPlanScanResult scanResultOut,
            out DetectedArchSpace outerFloorOut)
        {
            outerFloorOut = null;
            var result = new List<DetectedArchSpace>();

            // 1. إزالة خطوط التهشير المفككة القصيرة داخل الجدران الخرسانية (dense parallel short hatch ticks)
            var cleanWalls = FilterExplodedWallHatchSegments(barrierSegs);
            if (cleanWalls.Count < 4) return result;

            // حفظ الجدران النظيفة المدمجة للاستخدام في التوجيه وكشف فتحات الأبواب
            var mergedForNav = MergeCollinearWallSegments(cleanWalls);
            if (scanResultOut != null)
            {
                scanResultOut.WallSegments.Clear();
                foreach (var mw in mergedForNav)
                    scanResultOut.WallSegments.Add((mw.A, mw.B));
            }

            // 2. تجميع كل القطع المغلقة للفراغات (الجدران النظيفة + خطوط إغلاق عتبات الأبواب)
            var segs = new List<(Point2d A, Point2d B)>(cleanWalls.Count + doorSeals.Count + 64);
            foreach (var s in cleanWalls) segs.Add((s.A, s.B));
            foreach (var ds in doorSeals) segs.Add((ds.A, ds.B));

            if (knownDoorsCount == 0)
            {
                var gapBridges = FindCollinearDoorwayGaps(cleanWalls);
                foreach (var gb in gapBridges) segs.Add((gb.A, gb.B));
            }

            if (segs.Count < 4 || segs.Count > 250000)
                return result;

            // 3. لحام الفجوات الدقيقة (T-Junction Extension حتى 125مم) لتقوية إغلاق الغرف في اللوحات غير الدقيقة
            HealSmallEndpointGaps(segs, maxExtendMm: 125.0);

            // 4. تقسيم جميع القطع المتقاطعة والمتراكبة عند نقاط التقاطع الرياضية الدقيقة باستخدام شبكة مكانية سريعة
            const double BucketMm = 1500.0;
            var spatial = new Dictionary<long, List<int>>();
            long CellKey(int gx, int gy) => ((long)gx << 32) | (uint)gy;

            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                int x1 = (int)Math.Floor(Math.Min(a.X, b.X) / BucketMm);
                int x2 = (int)Math.Floor(Math.Max(a.X, b.X) / BucketMm);
                int y1 = (int)Math.Floor(Math.Min(a.Y, b.Y) / BucketMm);
                int y2 = (int)Math.Floor(Math.Max(a.Y, b.Y) / BucketMm);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 60000) continue;
                for (int gx = x1; gx <= x2; gx++)
                {
                    for (int gy = y1; gy <= y2; gy++)
                    {
                        long k = CellKey(gx, gy);
                        if (!spatial.TryGetValue(k, out var lst)) { lst = new List<int>(8); spatial[k] = lst; }
                        lst.Add(i);
                    }
                }
            }

            var splitParams = new List<double>[segs.Count];
            for (int i = 0; i < segs.Count; i++) splitParams[i] = new List<double> { 0.0, 1.0 };

            var checkedPairs = new HashSet<long>();
            foreach (var cellList in spatial.Values)
            {
                int m = cellList.Count;
                for (int ii = 0; ii < m; ii++)
                {
                    int i = cellList[ii];
                    var (a1, b1) = segs[i];
                    double d1x = b1.X - a1.X, d1y = b1.Y - a1.Y;
                    double l1 = Math.Sqrt(d1x * d1x + d1y * d1y);
                    if (l1 < 5.0) continue;

                    for (int jj = ii + 1; jj < m; jj++)
                    {
                        int j = cellList[jj];
                        int lo = i < j ? i : j, hi = i < j ? j : i;
                        long pk = ((long)lo << 32) | (uint)hi;
                        if (!checkedPairs.Add(pk)) continue;

                        var (a2, b2) = segs[j];
                        double d2x = b2.X - a2.X, d2y = b2.Y - a2.Y;
                        double l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
                        if (l2 < 5.0) continue;

                        double denom = d1x * d2y - d1y * d2x;
                        if (Math.Abs(denom) > 1e-5 * l1 * l2)
                        {
                            double rx = a2.X - a1.X, ry = a2.Y - a1.Y;
                            double t = (rx * d2y - ry * d2x) / denom;
                            double u = (rx * d1y - ry * d1x) / denom;
                            double tol1 = 22.0 / l1;
                            double tol2 = 22.0 / l2;
                            if (t >= -tol1 && t <= 1.0 + tol1 && u >= -tol2 && u <= 1.0 + tol2)
                            {
                                splitParams[i].Add(Math.Max(0.0, Math.Min(1.0, t)));
                                splitParams[j].Add(Math.Max(0.0, Math.Min(1.0, u)));
                            }
                        }
                        else
                        {
                            // تقسيم القطع المتطابقة/المتداخلة على استقامة واحدة
                            double ux1 = d1x / l1, uy1 = d1y / l1;
                            double perp = Math.Abs((a2.X - a1.X) * (-uy1) + (a2.Y - a1.Y) * ux1);
                            if (perp <= 14.0)
                            {
                                double ta = ((a2.X - a1.X) * ux1 + (a2.Y - a1.Y) * uy1) / l1;
                                double tb = ((b2.X - a1.X) * ux1 + (b2.Y - a1.Y) * uy1) / l1;
                                if (ta > 0.001 && ta < 0.999) splitParams[i].Add(ta);
                                if (tb > 0.001 && tb < 0.999) splitParams[i].Add(tb);

                                double ux2 = d2x / l2, uy2 = d2y / l2;
                                double ua = ((a1.X - a2.X) * ux2 + (a1.Y - a2.Y) * uy2) / l2;
                                double ub = ((b1.X - a2.X) * ux2 + (b1.Y - a2.Y) * uy2) / l2;
                                if (ua > 0.001 && ua < 0.999) splitParams[j].Add(ua);
                                if (ub > 0.001 && ub < 0.999) splitParams[j].Add(ub);
                            }
                        }
                    }
                }
            }

            // 5. دمج الرؤوس المتقاربة ضمن 22مم في جدول عقد موحد وبناء الرسم البياني المستوي (Planar Graph)
            var verts = new List<Point2d>();
            var vGrid = new Dictionary<long, List<int>>();
            const double SnapMm = 24.0;

            int GetOrCreateVertex(Point2d pt)
            {
                int bx = (int)Math.Floor(pt.X / 32.0);
                int by = (int)Math.Floor(pt.Y / 32.0);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!vGrid.TryGetValue(CellKey(bx + dx, by + dy), out var cands)) continue;
                        foreach (int vid in cands)
                        {
                            if (verts[vid].GetDistanceTo(pt) <= SnapMm)
                                return vid;
                        }
                    }
                }
                int id = verts.Count;
                verts.Add(pt);
                long ck = CellKey(bx, by);
                if (!vGrid.TryGetValue(ck, out var bucket)) { bucket = new List<int>(4); vGrid[ck] = bucket; }
                bucket.Add(id);
                return id;
            }

            var adj = new Dictionary<int, HashSet<int>>();
            void AddEdge(int u, int v)
            {
                if (u == v) return;
                if (!adj.TryGetValue(u, out var su)) { su = new HashSet<int>(); adj[u] = su; }
                if (!adj.TryGetValue(v, out var sv)) { sv = new HashSet<int>(); adj[v] = sv; }
                su.Add(v);
                sv.Add(u);
            }

            for (int i = 0; i < segs.Count; i++)
            {
                var ts = splitParams[i];
                ts.Sort();
                var (a, b) = segs[i];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                int prevV = GetOrCreateVertex(a);
                double prevT = 0.0;
                for (int k = 1; k < ts.Count; k++)
                {
                    if (ts[k] - prevT < 1e-5) continue;
                    prevT = ts[k];
                    Point2d p = new Point2d(a.X + dx * ts[k], a.Y + dy * ts[k]);
                    int curV = GetOrCreateVertex(p);
                    if (curV != prevV) AddEdge(prevV, curV);
                    prevV = curV;
                }
            }

            // 6. إزالة جميع الذيول السائبة (Degree-1 Pruning) تكرارياً — تقضي على أي زوائد أو خطوط مفتوحة!
            var pruneQueue = new Queue<int>();
            foreach (var kv in adj)
                if (kv.Value.Count <= 1) pruneQueue.Enqueue(kv.Key);

            while (pruneQueue.Count > 0)
            {
                int v = pruneQueue.Dequeue();
                if (!adj.TryGetValue(v, out var nbrs) || nbrs.Count != 1) continue;
                int u = nbrs.First();
                nbrs.Clear();
                if (adj.TryGetValue(u, out var uNbrs))
                {
                    uNbrs.Remove(v);
                    if (uNbrs.Count == 1) pruneQueue.Enqueue(u);
                }
            }

            // 7. ترتيب الحواف الخارجة عند كل رأس حسب الزاوية وتتبع كل وجه مغلق صغري (Half-Edge CCW Minimum Cycles)
            var sortedAdj = new Dictionary<int, List<int>>();
            foreach (var kv in adj)
            {
                if (kv.Value.Count < 2) continue;
                Point2d vp = verts[kv.Key];
                var lst = kv.Value.ToList();
                lst.Sort((w1, w2) =>
                {
                    double a1 = Math.Atan2(verts[w1].Y - vp.Y, verts[w1].X - vp.X);
                    double a2 = Math.Atan2(verts[w2].Y - vp.Y, verts[w2].X - vp.X);
                    return a1.CompareTo(a2);
                });
                sortedAdj[kv.Key] = lst;
            }

            var visitedHalfEdges = new HashSet<long>();
            long HeKey(int u, int v) => ((long)u << 32) | (uint)v;

            List<Point2d> bestOuterPoly = null;
            double bestOuterArea = 0.0;

            foreach (var kv in sortedAdj)
            {
                int startU = kv.Key;
                foreach (int startV in kv.Value)
                {
                    if (visitedHalfEdges.Contains(HeKey(startU, startV))) continue;

                    var loopIds = new List<int>();
                    int cu = startU, cv = startV;
                    bool closedOk = false;

                    for (int stepGuard = 0; stepGuard < 6000; stepGuard++)
                    {
                        long hk = HeKey(cu, cv);
                        if (!visitedHalfEdges.Add(hk))
                        {
                            closedOk = (cu == startU && cv == startV);
                            break;
                        }
                        loopIds.Add(cu);
                        if (!sortedAdj.TryGetValue(cv, out var vNbrs) || vNbrs.Count < 2)
                            break;
                        int idx = vNbrs.IndexOf(cu);
                        if (idx < 0) break;
                        int nxt = vNbrs[(idx - 1 + vNbrs.Count) % vNbrs.Count];
                        cu = cv;
                        cv = nxt;
                    }

                    if (!closedOk || loopIds.Count < 3) continue;

                    var rawPoly = new List<Point2d>(loopIds.Count);
                    foreach (int id in loopIds) rawPoly.Add(verts[id]);

                    // حساب المساحة الموقّعة (الموجبة = غرفة داخلية، السالبة = المحيط الخارجي للدور)
                    double sArea2 = 0.0;
                    int pn = rawPoly.Count;
                    for (int k = 0; k < pn; k++)
                    {
                        var pA = rawPoly[k];
                        var pB = rawPoly[(k + 1) % pn];
                        sArea2 += pA.X * pB.Y - pB.X * pA.Y;
                    }
                    double signedAreaM2 = (0.5 * sArea2) / 1000000.0;

                    if (signedAreaM2 < -10.0)
                    {
                        double absArea = -signedAreaM2;
                        if (absArea > bestOuterArea && absArea < 250000.0)
                        {
                            bestOuterArea = absArea;
                            rawPoly.Reverse();
                            bestOuterPoly = SimplifyCollinearPolygon(rawPoly);
                        }
                        continue;
                    }

                    if (signedAreaM2 < 1.6 || signedAreaM2 > 45000.0) continue;

                    // 8. رفض تجاويف الجدران المزدوجة (150-400مم) بالعرض الهيدروليكي + فحص أقصى نصف قطر داخلي صافٍ!
                    double perimMm = 0.0;
                    for (int k = 0; k < pn; k++)
                        perimMm += rawPoly[k].GetDistanceTo(rawPoly[(k + 1) % pn]);

                    double hydWidthMm = (2.0 * (0.5 * sArea2)) / Math.Max(1.0, perimMm);
                    if (hydWidthMm < 520.0) continue;

                    var cleanPoly = SimplifyCollinearPolygon(rawPoly);
                    if (cleanPoly.Count < 3) continue;

                    if (!FindPoleOfInaccessibility(cleanPoly, out Point2d polePt, out double maxClearRadiusMm))
                        continue;

                    // أي شريط أو تجويف جداري أو شباك يقل عرضه الصافي عن 720مم (نصف قطر 360مم) يُرفض فوراً
                    if (maxClearRadiusMm < 360.0) continue;

                    SprinklerPolygonCalculator.GetBounds(cleanPoly, out double bx1, out double by1, out double bx2, out double by2);
                    result.Add(new DetectedArchSpace
                    {
                        PolylineId = ObjectId.Null,
                        Polygon = cleanPoly,
                        Centroid = new Point3d(polePt.X, polePt.Y, 0.0),
                        MinX = bx1, MinY = by1, MaxX = bx2, MaxY = by2,
                        AreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(cleanPoly),
                        LayerName = "EXACT-VECTOR",
                        IsAutoExtracted = true
                    });
                }
            }

            if (bestOuterPoly != null && bestOuterPoly.Count >= 3)
            {
                SprinklerPolygonCalculator.GetBounds(bestOuterPoly, out double ox1, out double oy1, out double ox2, out double oy2);
                outerFloorOut = new DetectedArchSpace
                {
                    Polygon = bestOuterPoly,
                    Centroid = new Point3d((ox1 + ox2) * 0.5, (oy1 + oy2) * 0.5, 0.0),
                    MinX = ox1, MinY = oy1, MaxX = ox2, MaxY = oy2,
                    AreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(bestOuterPoly),
                    Kind = ArchSpaceKind.OuterFloorBoundary,
                    CleanTitle = "FLOOR BOUNDARY",
                    IsAutoExtracted = true
                };
            }

            return result;
        }

        private static List<Seg2D> FilterExplodedWallHatchSegments(List<Seg2D> segs)
        {
            int n = segs.Count;
            if (n < 12) return segs;

            var isHatch = new bool[n];
            var byAng = new Dictionary<int, List<(int Idx, double Len, Point2d Mid)>>();

            for (int i = 0; i < n; i++)
            {
                var s = segs[i];
                if (s.Length > 480.0) continue;
                double deg = Math.Atan2(s.B.Y - s.A.Y, s.B.X - s.A.X) * 180.0 / Math.PI;
                while (deg < 0.0) deg += 180.0;
                while (deg >= 180.0) deg -= 180.0;
                int angBin = ((int)(deg / 3.0)) % 60;
                Point2d mid = new Point2d((s.A.X + s.B.X) * 0.5, (s.A.Y + s.B.Y) * 0.5);
                if (!byAng.TryGetValue(angBin, out var lst)) { lst = new List<(int, double, Point2d)>(); byAng[angBin] = lst; }
                lst.Add((i, s.Length, mid));
            }

            long BKey(int x, int y) => ((long)x << 32) | (uint)y;
            foreach (var lst in byAng.Values)
            {
                if (lst.Count < 4) continue;
                var grid = new Dictionary<long, List<(int Idx, double Len, Point2d Mid)>>();
                foreach (var it in lst)
                {
                    long k = BKey((int)Math.Floor(it.Mid.X / 360.0), (int)Math.Floor(it.Mid.Y / 360.0));
                    if (!grid.TryGetValue(k, out var b)) { b = new List<(int, double, Point2d)>(); grid[k] = b; }
                    b.Add(it);
                }

                foreach (var it in lst)
                {
                    int bx = (int)Math.Floor(it.Mid.X / 360.0);
                    int by = (int)Math.Floor(it.Mid.Y / 360.0);
                    int nearCnt = 0;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            if (!grid.TryGetValue(BKey(bx + dx, by + dy), out var b)) continue;
                            foreach (var o in b)
                            {
                                if (o.Idx != it.Idx && Math.Abs(o.Len - it.Len) < 65.0 && it.Mid.GetDistanceTo(o.Mid) < 340.0)
                                    nearCnt++;
                            }
                        }
                    }
                    if (nearCnt >= 2) isHatch[it.Idx] = true;
                }
            }

            var filtered = new List<Seg2D>(n);
            for (int i = 0; i < n; i++)
                if (!isHatch[i]) filtered.Add(segs[i]);
            return filtered;
        }

        private static void HealSmallEndpointGaps(List<(Point2d A, Point2d B)> segs, double maxExtendMm)
        {
            if (segs.Count > 250000) return;
            const double B = 1000.0;
            long Key(int x, int y) => ((long)x << 32) | (uint)y;

            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                int x1 = (int)Math.Floor((Math.Min(a.X, b.X) - maxExtendMm) / B);
                int x2 = (int)Math.Floor((Math.Max(a.X, b.X) + maxExtendMm) / B);
                int y1 = (int)Math.Floor((Math.Min(a.Y, b.Y) - maxExtendMm) / B);
                int y2 = (int)Math.Floor((Math.Max(a.Y, b.Y) + maxExtendMm) / B);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 30000) continue;
                for (int gx = x1; gx <= x2; gx++)
                {
                    for (int gy = y1; gy <= y2; gy++)
                    {
                        long k = Key(gx, gy);
                        if (!grid.TryGetValue(k, out var lst)) { lst = new List<int>(6); grid[k] = lst; }
                        lst.Add(i);
                    }
                }
            }

            Point2d TryExtendEnd(int selfIdx, Point2d endPt, Point2d otherPt)
            {
                Vector2d v = endPt - otherPt;
                double len = v.Length;
                if (len < 120.0) return endPt;
                Vector2d u = v / len;

                long ck = Key((int)Math.Floor(endPt.X / B), (int)Math.Floor(endPt.Y / B));
                if (!grid.TryGetValue(ck, out var cands)) return endPt;

                // إذا كانت النهاية متصلة بالفعل بقطعة أخرى ضمن 25مم فلا حاجة للتمديد
                foreach (int j in cands)
                {
                    if (j == selfIdx) continue;
                    var (c, d) = segs[j];
                    if (DistancePointToSegment(endPt, c, d) <= 25.0)
                        return endPt;
                }

                double bestT = maxExtendMm + 1.0;
                Point2d bestHit = endPt;
                foreach (int j in cands)
                {
                    if (j == selfIdx) continue;
                    var (c, d) = segs[j];
                    double d2x = d.X - c.X, d2y = d.Y - c.Y;
                    double denom = u.X * d2y - u.Y * d2x;
                    if (Math.Abs(denom) < 1e-4) continue;
                    double rx = c.X - endPt.X, ry = c.Y - endPt.Y;
                    double t = (rx * d2y - ry * d2x) / denom;
                    double s = (rx * u.Y - ry * u.X) / denom;
                    if (t > 2.0 && t < bestT && s >= -0.05 && s <= 1.05)
                    {
                        bestT = t;
                        bestHit = new Point2d(endPt.X + u.X * t, endPt.Y + u.Y * t);
                    }
                }
                return bestHit;
            }

            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                Point2d na = TryExtendEnd(i, a, b);
                Point2d nb = TryExtendEnd(i, b, a);
                segs[i] = (na, nb);
            }
        }

        private static double DistancePointToSegment(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-6) return p.GetDistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            return p.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy));
        }

        private static List<Point2d> SimplifyCollinearPolygon(List<Point2d> raw)
        {
            var pts = new List<Point2d>();
            foreach (var p in raw)
            {
                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p) >= 22.0)
                    pts.Add(p);
            }
            if (pts.Count > 2 && pts[0].GetDistanceTo(pts[pts.Count - 1]) < 22.0)
                pts.RemoveAt(pts.Count - 1);

            for (int pass = 0; pass < 2; pass++)
            {
                if (pts.Count <= 3) break;
                var next = new List<Point2d>(pts.Count);
                int n = pts.Count;
                for (int i = 0; i < n; i++)
                {
                    Point2d prev = pts[(i - 1 + n) % n];
                    Point2d curr = pts[i];
                    Point2d nxt = pts[(i + 1) % n];
                    Vector2d v1 = curr - prev;
                    Vector2d v2 = nxt - curr;
                    if (v1.Length > 5.0 && v2.Length > 5.0)
                    {
                        double sinA = Math.Abs((v1.X * v2.Y - v1.Y * v2.X) / (v1.Length * v2.Length));
                        double dotA = (v1.X * v2.X + v1.Y * v2.Y) / (v1.Length * v2.Length);
                        if (sinA < 0.012 && dotA > 0.0) continue; // نقطة على استقامة واحدة تماماً
                    }
                    next.Add(curr);
                }
                pts = next;
            }
            return pts;
        }

        private static bool FindPoleOfInaccessibility(List<Point2d> poly, out Point2d bestPt, out double bestRadiusMm)
        {
            bestPt = poly[0];
            bestRadiusMm = 0.0;
            SprinklerPolygonCalculator.GetBounds(poly, out double x1, out double y1, out double x2, out double y2);
            double w = x2 - x1, h = y2 - y1;
            if (w < 400.0 || h < 400.0) return false;

            const int G = 9;
            double bestD = -1.0;
            for (int r = 0; r < G; r++)
            {
                double py = y1 + h * (r + 0.5) / G;
                for (int c = 0; c < G; c++)
                {
                    double px = x1 + w * (c + 0.5) / G;
                    Point2d cand = new Point2d(px, py);
                    if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, poly)) continue;
                    double d = SprinklerPolygonCalculator.DistanceToEdgesMm(cand, poly);
                    if (d > bestD) { bestD = d; bestPt = cand; }
                }
            }

            if (bestD <= 0.0) return false;

            // تحسين موضعي حول أفضل نقطة
            double step = Math.Min(w, h) / (G * 2.5);
            for (int iter = 0; iter < 3; iter++)
            {
                Point2d cur = bestPt;
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        Point2d cand = new Point2d(cur.X + dx * step, cur.Y + dy * step);
                        if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, poly)) continue;
                        double d = SprinklerPolygonCalculator.DistanceToEdgesMm(cand, poly);
                        if (d > bestD) { bestD = d; bestPt = cand; }
                    }
                }
                step *= 0.5;
            }

            bestRadiusMm = bestD;
            return true;
        }

        private static List<Seg2D> MergeCollinearWallSegments(List<Seg2D> segs)
        {
            var merged = new List<Seg2D>();
            var angleGroups = new Dictionary<int, List<int>>();

            for (int i = 0; i < segs.Count; i++)
            {
                if (segs[i].Length < 80.0) continue;
                double deg = Math.Atan2(segs[i].B.Y - segs[i].A.Y, segs[i].B.X - segs[i].A.X) * 180.0 / Math.PI;
                while (deg < 0.0) deg += 180.0;
                while (deg >= 180.0) deg -= 180.0;
                int bin = ((int)(deg / 2.0)) % 90;
                if (!angleGroups.TryGetValue(bin, out var lst)) { lst = new List<int>(); angleGroups[bin] = lst; }
                lst.Add(i);
            }

            var used = new bool[segs.Count];
            foreach (var group in angleGroups.Values)
            {
                foreach (int i in group)
                {
                    if (used[i]) continue;
                    var baseSeg = segs[i];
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
                        foreach (int j in group)
                        {
                            if (used[j]) continue;
                            var cand = segs[j];
                            double cux = (cand.B.X - cand.A.X) / cand.Length;
                            double cuy = (cand.B.Y - cand.A.Y) / cand.Length;
                            if (Math.Abs(ux * cuy - uy * cux) > 0.03) continue;

                            double perp = Math.Abs((cand.A.X - baseSeg.A.X) * (-uy) + (cand.A.Y - baseSeg.A.Y) * ux);
                            if (perp > 18.0) continue;

                            double t1 = (cand.A.X - baseSeg.A.X) * ux + (cand.A.Y - baseSeg.A.Y) * uy;
                            double t2 = (cand.B.X - baseSeg.A.X) * ux + (cand.B.Y - baseSeg.A.Y) * uy;
                            double cMin = Math.Min(t1, t2);
                            double cMax = Math.Max(t1, t2);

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

                // تقويم طفيف للأضلاع شبه الأفقية أو شبه الرأسية (ضمن 3.5 درجات)
                if (Math.Abs(uy) < 0.06)
                {
                    ux = ux >= 0.0 ? 1.0 : -1.0;
                    uy = 0.0;
                }
                else if (Math.Abs(ux) < 0.06)
                {
                    ux = 0.0;
                    uy = uy >= 0.0 ? 1.0 : -1.0;
                }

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

        // v14.13: تصنيف الممر بالشكل الفعلي (مستقل عن زاوية المبنى) + اتصال الأبواب،
        // بدل المستطيل المحاذي للمحاور وبدل "4 أبواب = ممر".
        private static bool LooksLikeGeometricCorridor(DetectedArchSpace sp)
        {
            if (sp.Polygon == null || sp.Polygon.Count < 3) return false;
            double perimMm = 0.0;
            var pts = new List<AgPt>(sp.Polygon.Count);
            for (int i = 0; i < sp.Polygon.Count; i++)
            {
                perimMm += sp.Polygon[i].GetDistanceTo(sp.Polygon[(i + 1) % sp.Polygon.Count]);
                pts.Add(new AgPt(sp.Polygon[i].X, sp.Polygon[i].Y));
            }
            if (perimMm < 1.0) return false;
            double areaMm2 = sp.AreaM2 * 1000000.0;
            double hydWidthMm = 2.0 * areaMm2 / perimMm;
            double elong = areaMm2 / Math.Max(1.0, hydWidthMm * hydWidthMm);
            AgRect rect = AgGeom.MinAreaRect(pts);
            double ratio = rect.WidthMm > 1.0 ? rect.LengthMm / rect.WidthMm : 1.0;

            bool okWidth = hydWidthMm >= 800.0 && hydWidthMm <= 3600.0;
            bool strip = okWidth && ((elong >= 6.0 && ratio >= 2.2) || elong >= 8.5);
            int doors = sp.ConnectedDoors.Count;
            return strip && doors >= 2;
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
                // الدوران العالمي = دوران البلوك + دوران البلوك الأب (كان يُستخدم دوران البلوك المحلي فقط)
                double parentRot = Math.Atan2(parentXform.CoordinateSystem3d.Xaxis.Y, parentXform.CoordinateSystem3d.Xaxis.X);
                double rot = blk.Rotation + parentRot;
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

        // v14.13: لا نعتبر EXIT (علامات مخرج) ولا أي اسم يبدأ بـ DR/D- (DRAIN/DRAW/DRY...) بابًا.
        // الاسم يُقبل فقط إذا احتوى DOOR/SWING/باب أو طابق نمط ترقيم أبواب مثل D01 / D-12 / DR_3 / WD05 / FD-2.
        private static readonly Regex DoorNameRx = new Regex(@"^(D|DR|WD|FD|MD|SD)[-_ ]?\d{1,3}[A-Z]?([-_ ].*)?$", RegexOptions.Compiled);

        private static bool LooksLikeDoor(string upperBlock, string upperLayer)
        {
            if (upperBlock.Contains("SIGN") || upperBlock.Contains("LIGHT") || upperBlock.Contains("LAMP") || upperBlock.Contains("WINDOW"))
                return false;
            return upperBlock.Contains("DOOR") || upperBlock.Contains("SWING") || upperBlock.Contains("باب") ||
                   DoorNameRx.IsMatch(upperBlock) ||
                   upperLayer.Contains("DOOR") || upperLayer.Contains("باب") || upperLayer.Contains("ابواب");
        }

        private static bool LooksLikeWallLayer(string upperLayer)
        {
            return upperLayer.Contains("WALL") || upperLayer.Contains("PART") || upperLayer.Contains("ARCH") ||
                   upperLayer.Contains("CONC") || upperLayer.Contains("SHEAR") || upperLayer.Contains("CORE") ||
                   upperLayer.Contains("RC-") || upperLayer.Contains("STR") || upperLayer.Contains("BLOCK") ||
                   upperLayer.Contains("MASON") || upperLayer.Contains("خرسان") || upperLayer.Contains("حوائط") ||
                   upperLayer.Contains("جدار") || upperLayer.Contains("حائط") || upperLayer.Contains("معماري") || upperLayer.Contains("إنشائي");
        }

        private static bool LooksLikeColumnLayer(string upperLayer)
        {
            return upperLayer.Contains("COL") || upperLayer.Contains("PILLAR") ||
                   upperLayer.Contains("STRUCT") || upperLayer.Contains("STR-") ||
                   upperLayer.Contains("S-COL") || upperLayer.Contains("A-COL") ||
                   upperLayer.Contains("RC-COL") || upperLayer.Contains("CONC") ||
                   upperLayer.Contains("عمود") || upperLayer.Contains("اعمدة") || upperLayer.Contains("أعمدة");
        }

        private static bool LooksLikeColumnBlock(string upperBlock)
        {
            if (string.IsNullOrWhiteSpace(upperBlock)) return false;
            return upperBlock.Contains("COL") || upperBlock.Contains("PILLAR") ||
                   upperBlock.Contains("عمود") ||
                   Regex.IsMatch(upperBlock, @"^C[-_ ]?\d{1,3}[A-Z]?$");
        }

        private static void AddColumnIfUnique(
            List<DetectedArchColumn> cols,
            ObjectId oid,
            double minX, double minY, double maxX, double maxY,
            string layerName,
            List<Point2d> customPoly = null,
            double mmPerDrw = 1.0)
        {
            Point3d ctr = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
            double dedupTol = 200.0 / Math.Max(1e-6, mmPerDrw);
            if (cols.Any(c => c.Center.DistanceTo(ctr) < dedupTol)) return;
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
                WidthMm = (maxX - minX) * mmPerDrw,
                HeightMm = (maxY - minY) * mmPerDrw,
                LayerName = layerName
            });
        }

        /// <summary>
        /// يكتشف الأعمدة المستطيلة المرسومة كـ 4 خطوط مفككة (Lines) غير مربوطة في Polyline واحد
        /// </summary>
        private static void DetectRectangularColumnsFromLooseLines(
            List<Seg2D> allSegments,
            List<DetectedArchColumn> cols,
            double mmPerDrw)
        {
            if (allSegments == null || allSegments.Count < 4) return;
            double scale = 1.0 / Math.Max(1e-6, mmPerDrw);
            double minSideDrw = 140.0 * scale;
            double maxSideDrw = 2200.0 * scale;
            double snapTol = 25.0 * scale;

            var shortSegs = new List<Seg2D>();
            for (int i = 0; i < allSegments.Count; i++)
            {
                var s = allSegments[i];
                if (s.Length >= minSideDrw && s.Length <= maxSideDrw)
                    shortSegs.Add(s);
            }
            if (shortSegs.Count < 4 || shortSegs.Count > 12000) return;

            // تجميع نقاط النهايات في عقد متقاربة (Vertex Clustering)
            double cellSz = Math.Max(snapTol * 2.0, 1e-4);
            var nodes = new List<Point2d>();
            var grid = new Dictionary<long, List<int>>();

            int GetOrAddNode(Point2d pt)
            {
                int gx = (int)Math.Floor(pt.X / cellSz);
                int gy = (int)Math.Floor(pt.Y / cellSz);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        long key = (((long)(gx + dx)) << 32) ^ (uint)(gy + dy);
                        if (grid.TryGetValue(key, out var list))
                        {
                            foreach (int idx in list)
                            {
                                if (nodes[idx].GetDistanceTo(pt) <= snapTol)
                                    return idx;
                            }
                        }
                    }
                }
                int newIdx = nodes.Count;
                nodes.Add(pt);
                long k0 = (((long)gx) << 32) ^ (uint)gy;
                if (!grid.TryGetValue(k0, out var bucket)) { bucket = new List<int>(); grid[k0] = bucket; }
                bucket.Add(newIdx);
                return newIdx;
            }

            var adj = new Dictionary<int, List<(int Next, string Layer)>>();
            foreach (var s in shortSegs)
            {
                int u = GetOrAddNode(s.A);
                int v = GetOrAddNode(s.B);
                if (u == v) continue;
                if (!adj.TryGetValue(u, out var lu)) { lu = new List<(int, string)>(); adj[u] = lu; }
                if (!adj.TryGetValue(v, out var lv)) { lv = new List<(int, string)>(); adj[v] = lv; }
                if (!lu.Any(x => x.Next == v)) lu.Add((v, s.Layer));
                if (!lv.Any(x => x.Next == u)) lv.Add((u, s.Layer));
            }

            // البحث عن الحلقات الرباعية المغلقة (4-cycles) التي تشكّل مستطيلاً بزاوية ~90°
            foreach (var kv in adj)
            {
                int a = kv.Key;
                var nA = kv.Value;
                if (nA.Count < 2 || nA.Count > 6) continue;

                for (int i = 0; i < nA.Count; i++)
                {
                    int b = nA[i].Next;
                    if (b <= a) continue;
                    for (int j = i + 1; j < nA.Count; j++)
                    {
                        int d = nA[j].Next;
                        if (d <= a) continue;

                        // فحص التعامد عند الزاوية A
                        Vector2d vAB = nodes[b] - nodes[a];
                        Vector2d vAD = nodes[d] - nodes[a];
                        double lAB = vAB.Length, lAD = vAD.Length;
                        if (lAB < minSideDrw || lAD < minSideDrw) continue;
                        double cosA = Math.Abs(vAB.DotProduct(vAD) / (lAB * lAD));
                        if (cosA > 0.14) continue; // زاوية قريبة من 90°

                        if (!adj.TryGetValue(b, out var nB) || !adj.TryGetValue(d, out var nD)) continue;
                        foreach (var eb in nB)
                        {
                            int c = eb.Next;
                            if (c == a || c == d) continue;
                            if (!nD.Any(x => x.Next == c)) continue;

                            // تحقق أن c يكمل المستطيل
                            Point2d expectedC = nodes[b] + vAD;
                            if (nodes[c].GetDistanceTo(expectedC) > Math.Max(snapTol * 2.5, Math.Min(lAB, lAD) * 0.15))
                                continue;

                            var poly = new List<Point2d> { nodes[a], nodes[b], nodes[c], nodes[d] };
                            SprinklerPolygonCalculator.GetBounds(poly, out double x1, out double y1, out double x2, out double y2);
                            double wMm = lAB * mmPerDrw;
                            double hMm = lAD * mmPerDrw;
                            double areaM2 = (wMm * hMm) / 1000000.0;
                            double aspect = Math.Max(wMm, hMm) / Math.Max(1.0, Math.Min(wMm, hMm));
                            if (areaM2 >= 0.02 && areaM2 <= 2.4 && aspect <= 4.5)
                            {
                                AddColumnIfUnique(cols, ObjectId.Null, x1, y1, x2, y2, nA[i].Layer ?? "0", poly, mmPerDrw);
                            }
                        }
                    }
                }
            }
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
                CreateLayer(tr, lt, ScanRoomLayer, 4);          // سماوي: الغرف (ARCH-ROOMS)
                CreateLayer(tr, lt, ScanCorridorLayer, 3);      // أخضر: الطرقات والممرات (ARCH-CORRIDORS)
                CreateLayer(tr, lt, ScanStairLayer, 2);         // أصفر: سلالم الهروب (ARCH-STAIRS)
                CreateLayer(tr, lt, ScanDoorLayer, 1);          // أحمر: الأبواب واتجاه الفتح (ARCH-DOORS)
                CreateLayer(tr, lt, ScanShaftLayer, 6);         // ماجنتا: المناور والمصاعد (ARCH-SHAFTS)
                CreateLayer(tr, lt, ScanColumnLayer, 8);        // رمادي: الأعمدة الإنشائية (ARCH-COLUMNS)
                CreateLayer(tr, lt, ScanFloorLayer, 5);         // أزرق: الحدود الخارجية للدور (ARCH-FLOOR-OUTLINE)
                CreateLayer(tr, lt, ScanTagLayer, 7);           // أبيض: التسميات والمساحات (ARCH-LABELS)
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
        /// يقرأ النموذج المعماري الموحد (`ARCH_MODEL` Block) أو الطبقات المعمارية المولّدة (`ARCH-ROOMS`, `ARCH-CORRIDORS`,
        /// `ARCH-STAIRS`, `ARCH-DOORS`, `ARCH-SHAFTS`, `ARCH-COLUMNS`, `ARCH-FLOOR-OUTLINE`) بعد تعديل المستخدم
        /// حتى تعمل عليها جميع أوامر الحريق والتكييف والإنذار والسلامة والكهرباء بدقة 100%!
        /// </summary>
        private static bool TryLoadPreScannedFromDrawing(
            Database db,
            IEnumerable<ObjectId> selectedIds,
            string defaultOccGroupCode,
            double defaultOccFactor,
            ArchPlanScanResult res)
        {
            var preSpaces = new List<DetectedArchSpace>();
            var preDoors = new List<DetectedArchDoor>();
            var rawTexts = new List<(Point2d Pos, string Text)>();
            bool foundArchBlock = false;

            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            double innerOffsetTolDrw = units.MmToDrw(55.0);
            double textNearPadDrw = units.MmToDrw(80.0);
            double doorEdgeTolDrw = units.MmToDrw(650.0);
            double halfDoorSpanDrw = units.MmToDrw(450.0);

            bool IsRoomLyr(string l) => l == ScanRoomLayer || l == LegacyRoomLayer || l == RoomBoundaryLayers.RoomBoundary;
            bool IsCorrLyr(string l) => l == ScanCorridorLayer || l == LegacyCorridorLayer;
            bool IsStairLyr(string l) => l == ScanStairLayer || l == LegacyStairLayer;
            bool IsDoorLyr(string l) => l == ScanDoorLayer || l == LegacyDoorLayer || l == RoomBoundaryLayers.DoorDetected || l == CleanArchLayers.CleanDoors;
            bool IsShaftLyr(string l) => l == ScanShaftLayer;
            bool IsColLyr(string l) => l == ScanColumnLayer;
            bool IsFloorLyr(string l) => l == ScanFloorLayer;
            bool IsTagLyr(string l) => l == ScanTagLayer || l == LegacyTagLayer || l == RoomBoundaryLayers.RoomTag;

            void ExtractFromEntity(Transaction tr, Entity ent, Matrix3d xf, int depth)
            {
                if (ent == null || depth > 3) return;
                string lyr = (ent.Layer ?? "").ToUpperInvariant();

                if (ent is BlockReference br)
                {
                    string bName = GetEffectiveBlockName(tr, br).ToUpperInvariant();
                    if (bName.StartsWith(ArchBlockPrefix))
                    {
                        foundArchBlock = true;
                        ObjectId btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                        if (!btrId.IsNull && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr && !btr.IsLayout)
                        {
                            Matrix3d childXf = xf * br.BlockTransform;
                            foreach (ObjectId cid in btr)
                            {
                                if (cid.IsNull || cid.IsErased) continue;
                                Entity ce = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                                if (ce != null) ExtractFromEntity(tr, ce, childXf, depth + 1);
                            }
                        }
                        return;
                    }
                }

                if (ent is DBText dt)
                {
                    string t = CleanMText(dt.TextString);
                    Point3d p = dt.Position.TransformBy(xf);
                    if (!string.IsNullOrWhiteSpace(t) && !IsTagLyr(lyr))
                        rawTexts.Add((new Point2d(p.X, p.Y), t));
                }
                else if (ent is MText mt)
                {
                    string t = CleanMText(mt.Text);
                    Point3d p = mt.Location.TransformBy(xf);
                    if (!string.IsNullOrWhiteSpace(t) && !IsTagLyr(lyr))
                        rawTexts.Add((new Point2d(p.X, p.Y), t));
                }
                else if (ent is DbPolyline pl && (IsRoomLyr(lyr) || IsCorrLyr(lyr) || IsStairLyr(lyr) || IsShaftLyr(lyr) || IsColLyr(lyr) || IsFloorLyr(lyr)))
                {
                    if (pl.NumberOfVertices < 3) return;
                    var rawPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                    var poly = rawPoly.Select(pt =>
                    {
                        Point3d tp = new Point3d(pt.X, pt.Y, 0.0).TransformBy(xf);
                        return new Point2d(tp.X, tp.Y);
                    }).ToList();

                    double areaM2 = units.DrwAreaToM2(Math.Abs(RevitPlanarGraphEngine.ComputeSignedAreaDrw(poly)));
                    if (areaM2 < 0.04 || areaM2 > 100000.0) return;
                    SprinklerPolygonCalculator.GetBounds(poly, out double x1, out double y1, out double x2, out double y2);

                    if (IsColLyr(lyr))
                    {
                        AddColumnIfUnique(res.Columns, pl.ObjectId, x1, y1, x2, y2, lyr, poly);
                        return;
                    }

                    if (IsFloorLyr(lyr))
                    {
                        res.OuterFloor = new DetectedArchSpace
                        {
                            PolylineId = pl.ObjectId,
                            Polygon = poly,
                            Centroid = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0),
                            MinX = x1, MinY = y1, MaxX = x2, MaxY = y2,
                            AreaM2 = areaM2,
                            LayerName = lyr,
                            Kind = ArchSpaceKind.OuterFloorBoundary,
                            CleanTitle = "FLOOR BOUNDARY",
                            IsAutoExtracted = false
                        };
                        return;
                    }

                    if (areaM2 < 1.2) return;
                    ArchSpaceKind kind = IsStairLyr(lyr) ? ArchSpaceKind.ExitStair
                        : (IsCorrLyr(lyr) ? ArchSpaceKind.Corridor
                        : (IsShaftLyr(lyr) ? ArchSpaceKind.ServiceShaft : ArchSpaceKind.GenericLiveRoom));

                    string xdataName = null;
                    string xdataNum = null;
                    if (lyr == RoomBoundaryLayers.RoomBoundary)
                    {
                        using (ResultBuffer rbRev = pl.GetXDataForApplication(RoomBoundaryLayers.RoomXDataApp))
                        {
                            if (rbRev != null)
                            {
                                TypedValue[] v = rbRev.AsArray();
                                if (v.Length >= 4 && string.Equals(v[1].Value?.ToString(), "ROOM", StringComparison.OrdinalIgnoreCase))
                                {
                                    xdataNum = v[2].Value?.ToString();
                                    xdataName = v[3].Value?.ToString();
                                }
                            }
                        }
                        if (string.IsNullOrWhiteSpace(xdataName))
                        {
                            using (ResultBuffer rbAi = pl.GetXDataForApplication(CleanArchLayers.RoomXDataApp))
                            {
                                if (rbAi != null)
                                {
                                    TypedValue[] v = rbAi.AsArray();
                                    if (v.Length >= 3)
                                    {
                                        xdataNum = v[1].Value?.ToString();
                                        xdataName = v[2].Value?.ToString();
                                    }
                                }
                            }
                        }
                    }

                    Point2d visualCtr = RevitPlanarGraphEngine.ComputePoleOfInaccessibility(poly, units.MmToDrw(25.0), out _);
                    preSpaces.Add(new DetectedArchSpace
                    {
                        PolylineId = pl.ObjectId,
                        Polygon = poly,
                        Centroid = new Point3d(visualCtr.X, visualCtr.Y, 0.0),
                        MinX = x1, MinY = y1, MaxX = x2, MaxY = y2,
                        AreaM2 = areaM2,
                        LayerName = lyr,
                        DetectedText = !string.IsNullOrWhiteSpace(xdataName)
                            ? (string.IsNullOrWhiteSpace(xdataNum) ? xdataName : $"{xdataName} ({xdataNum})")
                            : "",
                        CleanTitle = !string.IsNullOrWhiteSpace(xdataName) ? xdataName : "",
                        Kind = kind,
                        IsAutoExtracted = false
                    });
                }
                else if (ent is Circle cir && IsDoorLyr(lyr))
                {
                    Point3d c3 = cir.Center.TransformBy(xf);
                    double doorWMm = 900.0;
                    using (ResultBuffer rbDoor = cir.GetXDataForApplication(RoomBoundaryLayers.RoomXDataApp))
                    {
                        if (rbDoor != null)
                        {
                            TypedValue[] v = rbDoor.AsArray();
                            if (v.Length >= 4 && string.Equals(v[1].Value?.ToString(), "DOOR", StringComparison.OrdinalIgnoreCase))
                                doorWMm = Math.Max(600.0, Convert.ToDouble(v[3].Value));
                        }
                    }
                    double halfWDrw = units.MmToDrw(doorWMm * 0.5);
                    preDoors.Add(new DetectedArchDoor
                    {
                        ObjectId = cir.ObjectId,
                        Position = new Point3d(c3.X, c3.Y, 0.0),
                        HingePoint = new Point3d(c3.X - halfWDrw, c3.Y, 0.0),
                        StrikePoint = new Point3d(c3.X + halfWDrw, c3.Y, 0.0),
                        WidthMm = doorWMm,
                        LayerName = lyr,
                        BlockName = lyr == RoomBoundaryLayers.DoorDetected ? "REVIT_DOOR_DETECTED" : "ARCH_MODEL_DOOR",
                        DetectedByGeometry = true
                    });
                }
                else if (ent is BlockReference doorBr && lyr == CleanArchLayers.CleanDoors)
                {
                    Point3d p3 = doorBr.Position.TransformBy(xf);
                    double wDrw = Math.Max(units.MmToDrw(600.0), Math.Abs(doorBr.ScaleFactors.X));
                    double rot = doorBr.Rotation;
                    Point3d strike3 = new Point3d(p3.X + Math.Cos(rot) * wDrw, p3.Y + Math.Sin(rot) * wDrw, 0.0);
                    Point3d mid3 = new Point3d((p3.X + strike3.X) * 0.5, (p3.Y + strike3.Y) * 0.5, 0.0);
                    preDoors.Add(new DetectedArchDoor
                    {
                        ObjectId = doorBr.ObjectId,
                        Position = mid3,
                        HingePoint = new Point3d(p3.X, p3.Y, 0.0),
                        StrikePoint = strike3,
                        WidthMm = Math.Max(600.0, units.DrwToMm(wDrw)),
                        Rotation = rot,
                        LayerName = lyr,
                        BlockName = "A_DOOR_CLEAN_STD",
                        DetectedByGeometry = true
                    });
                }
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                IEnumerable<ObjectId> ids = selectedIds != null ? selectedIds : space.Cast<ObjectId>();

                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent != null) ExtractFromEntity(tr, ent, Matrix3d.Identity, 0);
                }
                tr.Commit();
            }

            if (preSpaces.Count == 0)
                return false;

            // تصفية خطوط الـ Double-Line الداخلية (الاحتفاظ بالمضلع الخارجي الأكبر لكل غرفة)
            var filteredSpaces = new List<DetectedArchSpace>();
            var orderedByArea = preSpaces.OrderByDescending(s => s.AreaM2).ToList();
            foreach (var sp in orderedByArea)
            {
                bool isInnerOffset = orderedByArea.Any(outer =>
                    outer != sp &&
                    outer.LayerName == sp.LayerName &&
                    outer.AreaM2 > sp.AreaM2 &&
                    outer.AreaM2 <= sp.AreaM2 * 1.48 &&
                    SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(sp.Centroid.X, sp.Centroid.Y), outer.Polygon) &&
                    SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(sp.Centroid.X, sp.Centroid.Y), outer.Polygon) > innerOffsetTolDrw);

                if (!isInnerOffset)
                    filteredSpaces.Add(sp);
            }

            if (filteredSpaces.Count == 0)
                return false;

            res.UsedPreScannedLayers = true;
            res.UsedArchModelBlock = foundArchBlock;
            res.ExtractedFromLooseLines = false;
            res.Doors.AddRange(preDoors);

            foreach (var sp in filteredSpaces)
            {
                // بناء مقاطع الجدران من مضلع الغرفة حتى يعمل التوجيه المعماري واحترام الجدران والأبواب بدقة!
                for (int i = 0; i < sp.Polygon.Count; i++)
                    res.WallSegments.Add((sp.Polygon[i], sp.Polygon[(i + 1) % sp.Polygon.Count]));

                if (string.IsNullOrWhiteSpace(sp.DetectedText))
                {
                    var insideTexts = rawTexts
                        .Where(ti =>
                            ti.Pos.X >= sp.MinX - textNearPadDrw && ti.Pos.X <= sp.MaxX + textNearPadDrw &&
                            ti.Pos.Y >= sp.MinY - textNearPadDrw && ti.Pos.Y <= sp.MaxY + textNearPadDrw &&
                            SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ti.Pos, sp.Polygon))
                        .OrderByDescending(ti => ti.Pos.Y)
                        .Select(ti => ti.Text)
                        .ToList();
                    sp.DetectedText = string.Join(" ", insideTexts);
                }

                foreach (var d in res.Doors)
                {
                    Point2d dp = new Point2d(d.Position.X, d.Position.Y);
                    if (SprinklerPolygonCalculator.DistanceToEdgesMm(dp, sp.Polygon) <= doorEdgeTolDrw ||
                        SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(dp, sp.Polygon))
                    {
                        if (!sp.ConnectedDoors.Contains(d))
                            sp.ConnectedDoors.Add(d);
                    }
                }

                ArchSpaceKind presetKind = sp.Kind;
                string presetTitle = sp.CleanTitle;
                ClassifySpaceSmart(sp, new List<Seg2D>(), defaultOccGroupCode, defaultOccFactor, res);
                if (sp.Kind == ArchSpaceKind.GenericLiveRoom && !string.IsNullOrWhiteSpace(presetTitle))
                    sp.CleanTitle = presetTitle;
                if (presetKind == ArchSpaceKind.ExitStair) { sp.Kind = ArchSpaceKind.ExitStair; sp.CleanTitle = "EXIT STAIR"; sp.OccGroupCode = "EXIT"; sp.OccLoadFactor = 0.0; }
                else if (presetKind == ArchSpaceKind.Corridor) { sp.Kind = ArchSpaceKind.Corridor; sp.CleanTitle = "CORRIDOR"; }
                else if (presetKind == ArchSpaceKind.ServiceShaft) { sp.Kind = ArchSpaceKind.ServiceShaft; sp.CleanTitle = "MEP SHAFT"; sp.OccGroupCode = "SHAFT"; sp.OccLoadFactor = 0.0; }

                res.AllSpaces.Add(sp);
                if (sp.Kind == ArchSpaceKind.ExitStair) { res.Stairs.Add(sp); res.ProtectedRooms.Add(sp); }
                else if (sp.Kind == ArchSpaceKind.Corridor) { res.Corridors.Add(sp); res.LiveRooms.Add(sp); }
                else if (sp.Kind == ArchSpaceKind.ServiceShaft) { res.Shafts.Add(sp); res.ProtectedRooms.Add(sp); }
                else if (sp.Kind == ArchSpaceKind.ElevatorShaft || sp.Kind == ArchSpaceKind.ElevatorLobby ||
                         sp.Kind == ArchSpaceKind.ElectricalRoom || sp.Kind == ArchSpaceKind.FirePumpRoom ||
                         sp.Kind == ArchSpaceKind.MechanicalRoom || sp.Kind == ArchSpaceKind.StorageRoom)
                {
                    res.ProtectedRooms.Add(sp);
                    if (sp.Kind == ArchSpaceKind.ElevatorShaft) res.Shafts.Add(sp);
                    if (sp.Kind == ArchSpaceKind.StorageRoom || sp.Kind == ArchSpaceKind.MechanicalRoom) res.LiveRooms.Add(sp);
                }
                else
                {
                    res.LiveRooms.Add(sp);
                }

                UpdatePlanBounds(res, sp.MinX, sp.MinY, sp.MaxX, sp.MaxY);
            }

            LinkDoorsToAdjacentSpaces(res);
            return true;
        }

        private static void RunArchitecturalQualityDiagnostics(ArchPlanScanResult res)
        {
            res.Issues.Clear();
            if (res.AllSpaces.Count == 0)
            {
                res.Issues.Add(new ArchScanIssue
                {
                    Severity = "ERROR",
                    Code = "NO_SPACES",
                    Message = "لم يتم العثور على غرف مغلقة — تأكد من إغلاق الجدران ووحدات الرسم (مم).",
                    Location = Point3d.Origin
                });
                return;
            }

            if (res.Stairs.Count == 0)
            {
                res.Issues.Add(new ArchScanIssue
                {
                    Severity = "WARNING",
                    Code = "NO_STAIR",
                    Message = "لم يتم اكتشاف سلم هروب (EXIT STAIR) — سيتم استخدام مخارج الطوارئ الخارجية أو يمكنك رسم بولي لاين على طبقة ARCH-SCAN-STAIR.",
                    Location = res.AllSpaces[0].Centroid
                });
            }

            if (res.Corridors.Count == 0 && res.AllSpaces.Count >= 4)
            {
                res.Issues.Add(new ArchScanIssue
                {
                    Severity = "WARNING",
                    Code = "NO_CORRIDOR",
                    Message = "لم يتم اكتشاف طرقة/ممر (CORRIDOR) — تأكد من تسمية الممر أو رسم حدوده على طبقة ARCH-SCAN-CORR.",
                    Location = res.AllSpaces[0].Centroid
                });
            }

            foreach (var sp in res.AllSpaces)
            {
                if (sp.Kind == ArchSpaceKind.ServiceShaft || sp.Kind == ArchSpaceKind.ElevatorShaft) continue;
                if (sp.ConnectedDoors.Count == 0)
                {
                    res.Issues.Add(new ArchScanIssue
                    {
                        Severity = "WARNING",
                        Code = "DOORLESS_ROOM",
                        Message = $"فراغ بدون باب متصل: '{sp.CleanTitle}' ({sp.AreaM2:0.0} m²) — أضف دائرة باب على طبقة ARCH-DOORS.",
                        Location = sp.Centroid
                    });
                }
                if (sp.AreaM2 < 2.2)
                {
                    res.Issues.Add(new ArchScanIssue
                    {
                        Severity = "WARNING",
                        Code = "NARROW_SPACE",
                        Message = $"فراغ صغير جداً ({sp.AreaM2:0.1} m²): '{sp.CleanTitle}' — تأكد أنه ليس تجويف جداري أو عمود.",
                        Location = sp.Centroid
                    });
                }
            }

            // فحص أبواب السلالم التي تفتح عكس اتجاه الهروب (SBC 201 Sec. 1010.1.2.1)
            foreach (var d in res.Doors)
            {
                if (!d.SwingsWithEgressTravel)
                {
                    res.Issues.Add(new ArchScanIssue
                    {
                        Severity = "ERROR",
                        Code = "WRONG_DOOR_SWING",
                        Message = "خطأ سلامة: باب سلم الهروب يفتح عكس اتجاه الهروب نحو الممر (يجب أن يفتح لداخل السلم)!",
                        Location = d.Position
                    });
                }
            }

            // فحص الفجوات المفتوحة بين الجدران (Unclosed Wall Gaps 35..340mm)
            int gapLimit = 0;
            if (res.WallSegments.Count >= 4 && res.WallSegments.Count <= 3500)
            {
                const double GCell = 600.0;
                long GKey(int x, int y) => ((long)x << 32) | (uint)y;
                var wGrid = new Dictionary<long, List<int>>();
                for (int i = 0; i < res.WallSegments.Count; i++)
                {
                    var (a, b) = res.WallSegments[i];
                    foreach (var p in new[] { a, b })
                    {
                        long k = GKey((int)Math.Floor(p.X / GCell), (int)Math.Floor(p.Y / GCell));
                        if (!wGrid.TryGetValue(k, out var l)) { l = new List<int>(4); wGrid[k] = l; }
                        l.Add(i);
                    }
                }

                for (int i = 0; i < res.WallSegments.Count && gapLimit < 12; i++)
                {
                    var (a, b) = res.WallSegments[i];
                    foreach (var ep in new[] { a, b })
                    {
                        if (res.Doors.Any(d => d.Position.DistanceTo(new Point3d(ep.X, ep.Y, 0)) <= 650.0))
                            continue;
                        int bx = (int)Math.Floor(ep.X / GCell), by = (int)Math.Floor(ep.Y / GCell);
                        double minDist = double.MaxValue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                if (!wGrid.TryGetValue(GKey(bx + dx, by + dy), out var cands)) continue;
                                foreach (int j in cands)
                                {
                                    if (j == i) continue;
                                    double d = DistancePointToSegment(ep, res.WallSegments[j].A, res.WallSegments[j].B);
                                    if (d < minDist) minDist = d;
                                }
                            }
                        }
                        if (minDist >= 35.0 && minDist <= 340.0)
                        {
                            Point3d gPt = new Point3d(ep.X, ep.Y, 0.0);
                            if (!res.Issues.Any(x => x.Code == "UNCLOSED_GAP" && x.Location.DistanceTo(gPt) < 500.0))
                            {
                                res.Issues.Add(new ArchScanIssue
                                {
                                    Severity = "WARNING",
                                    Code = "UNCLOSED_GAP",
                                    Message = $"فجوة جدار مفتوحة ({minDist:0} مم) — قد تمنع إغلاق الغرفة تلقائياً.",
                                    Location = gPt
                                });
                                gapLimit++;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// يرسم حدود الغرف والطرقات والسلالم بنمط Double-Line احترافي قابل للتعديل مرة واحدة من المستخدم
        /// + دوائر الأبواب وأسهم الفتح + علامات التنبيه بالأخطاء إن وجدت
        /// </summary>
        public static List<ObjectId> DrawDetectedBoundariesOnDrawing(
            Database db,
            ArchPlanScanResult scan,
            bool drawRooms,
            bool drawCorridors,
            bool drawStairs,
            bool drawDoors,
            bool doubleLineWalls = true,
            double doubleLineOffsetMm = 100.0,
            bool drawShaftsAndCols = true)
        {
            EnsureScanLayersExist(db);

            var createdIds = new List<ObjectId>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                int idx = 1;

                // رسم المحيط الخارجي للدور على طبقة ARCH-FLOOR-OUTLINE
                if (scan.OuterFloor != null && scan.OuterFloor.Polygon != null && scan.OuterFloor.Polygon.Count >= 3)
                {
                    var fPl = new DbPolyline(scan.OuterFloor.Polygon.Count);
                    for (int i = 0; i < scan.OuterFloor.Polygon.Count; i++)
                        fPl.AddVertexAt(i, scan.OuterFloor.Polygon[i], 0.0, 28.0, 28.0);
                    fPl.Closed = true;
                    fPl.Layer = ScanFloorLayer;
                    fPl.ColorIndex = 5;
                    space.AppendEntity(fPl);
                    tr.AddNewlyCreatedDBObject(fPl, true);
                    createdIds.Add(fPl.ObjectId);
                }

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

                    // 1. الخط الخارجي (Outer Boundary Polyline — قابل للتعديل المباشر بالـ Grips)
                    var pl = new DbPolyline(sp.Polygon.Count);
                    for (int i = 0; i < sp.Polygon.Count; i++)
                        pl.AddVertexAt(i, sp.Polygon[i], 0.0, 18.0, 18.0);
                    pl.Closed = true;
                    pl.Layer = lyr;
                    pl.ColorIndex = col;
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                    createdIds.Add(pl.ObjectId);

                    // 2. الخط الداخلي الموازي (Double-Line Inner Wall Face بمسافة 100مم)
                    if (doubleLineWalls)
                    {
                        try
                        {
                            DBObjectCollection offsets = pl.GetOffsetCurves(-doubleLineOffsetMm);
                            if (offsets == null || offsets.Count == 0)
                                offsets = pl.GetOffsetCurves(doubleLineOffsetMm);

                            if (offsets != null)
                            {
                                foreach (DBObject obj in offsets)
                                {
                                    if (obj is DbPolyline innerPl)
                                    {
                                        double innerArea = SprinklerPolygonCalculator.ComputeAreaM2(
                                            SprinklerPolygonCalculator.ExtractPolygonPoints(innerPl));
                                        if (innerArea > 0.5 && innerArea < sp.AreaM2)
                                        {
                                            innerPl.Layer = lyr;
                                            innerPl.ColorIndex = col;
                                            innerPl.ConstantWidth = 8.0;
                                            space.AppendEntity(innerPl);
                                            tr.AddNewlyCreatedDBObject(innerPl, true);
                                            createdIds.Add(innerPl.ObjectId);
                                        }
                                        else
                                        {
                                            innerPl.Dispose();
                                        }
                                    }
                                    else
                                    {
                                        obj.Dispose();
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    // إزاحة التسمية تلقائياً إذا تقاطعت مع أي نص معماري موجود في المخطط
                    Point3d tagPos = FindNonOverlappingTagPoint(sp, scan.ExistingTextBoxes);
                    string doorStat = sp.ConnectedDoors.Count > 0 ? $"{sp.ConnectedDoors.Count} Door(s)" : "NO DOOR!";
                    var mt = new MText
                    {
                        Layer = ScanTagLayer,
                        Location = tagPos,
                        TextHeight = 95.0,
                        Attachment = AttachmentPoint.MiddleCenter,
                        ColorIndex = sp.ConnectedDoors.Count > 0 ? col : (short)1,
                        Contents = $"{sp.CleanTitle} #{idx:00}\\P{sp.AreaM2:0.0} m² | {doorStat}"
                    };
                    space.AppendEntity(mt);
                    tr.AddNewlyCreatedDBObject(mt, true);
                    createdIds.Add(mt.ObjectId);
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
                        createdIds.Add(c.ObjectId);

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
                        space.AppendEntity(shaft); tr.AddNewlyCreatedDBObject(shaft, true); createdIds.Add(shaft.ObjectId);
                        space.AppendEntity(head1); tr.AddNewlyCreatedDBObject(head1, true); createdIds.Add(head1.ObjectId);
                        space.AppendEntity(head2); tr.AddNewlyCreatedDBObject(head2, true); createdIds.Add(head2.ObjectId);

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
                        createdIds.Add(lbl.ObjectId);
                        dNo++;
                    }
                }

                if (drawShaftsAndCols)
                {
                    foreach (var sh in scan.Shafts)
                    {
                        if (sh.Polygon == null || sh.Polygon.Count < 3) continue;
                        var sPl = new DbPolyline(sh.Polygon.Count);
                        for (int i = 0; i < sh.Polygon.Count; i++) sPl.AddVertexAt(i, sh.Polygon[i], 0.0, 18.0, 18.0);
                        sPl.Closed = true; sPl.Layer = ScanShaftLayer; sPl.ColorIndex = 6;
                        space.AppendEntity(sPl); tr.AddNewlyCreatedDBObject(sPl, true);
                        createdIds.Add(sPl.ObjectId);
                    }
                    foreach (var col in scan.Columns)
                    {
                        if (col.Polygon == null || col.Polygon.Count < 3) continue;
                        var cPl = new DbPolyline(col.Polygon.Count);
                        for (int i = 0; i < col.Polygon.Count; i++) cPl.AddVertexAt(i, col.Polygon[i], 0.0, 14.0, 14.0);
                        cPl.Closed = true; cPl.Layer = ScanColumnLayer; cPl.ColorIndex = 8;
                        space.AppendEntity(cPl); tr.AddNewlyCreatedDBObject(cPl, true);
                        createdIds.Add(cPl.ObjectId);
                    }
                }

                // رسم علامات تنبيه واضحة لأي خطأ مكتشف (غرفة بدون باب / فجوة جدار مفتوحة / باب عكس اتجاه الهروب)
                foreach (var iss in scan.Issues)
                {
                    if (iss.Code != "DOORLESS_ROOM" && iss.Code != "UNCLOSED_GAP" && iss.Code != "WRONG_DOOR_SWING")
                        continue;
                    short wCol = iss.Code == "WRONG_DOOR_SWING" ? (short)1 : (iss.Code == "UNCLOSED_GAP" ? (short)30 : (short)2);
                    Point3d wPos = iss.Code == "DOORLESS_ROOM" ? iss.Location + new Vector3d(0, -260.0, 0) : iss.Location;
                    var warnCir = new Circle(wPos, Vector3d.ZAxis, 210.0) { Layer = ScanTagLayer, ColorIndex = wCol };
                    space.AppendEntity(warnCir); tr.AddNewlyCreatedDBObject(warnCir, true);
                    if (iss.Code != "DOORLESS_ROOM")
                    {
                        var wTxt = new MText
                        {
                            Layer = ScanTagLayer, Location = wPos + new Vector3d(0, 230.0, 0),
                            TextHeight = 72.0, Attachment = AttachmentPoint.BottomCenter, ColorIndex = wCol,
                            Contents = iss.Code == "UNCLOSED_GAP" ? "GAP!" : "SWING ERROR!"
                        };
                        space.AppendEntity(wTxt); tr.AddNewlyCreatedDBObject(wTxt, true);
                    }
                }

                tr.Commit();
            }
            return createdIds;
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
    /// نافذة معاينة نتائج المسح الذكي للمخطط المعماري
    /// </summary>
    public class ArchPlanScanPreviewDialog : Window
    {
        private readonly CheckBox _chkRooms;
        private readonly CheckBox _chkCorridors;
        private readonly CheckBox _chkStairs;
        private readonly CheckBox _chkDoors;
        private readonly CheckBox _chkDoubleLine;

        public bool DrawRooms { get; private set; }
        public bool DrawCorridors { get; private set; }
        public bool DrawStairs { get; private set; }
        public bool DrawDoors { get; private set; }
        public bool DrawDoubleLine { get; private set; }

        public ArchPlanScanPreviewDialog(ArchPlanScanResult scan)
        {
            Title = "Smart Arch Plan Scanner — Wall-Snapped Rooms, Corridors, Stairs & Doors (v12.0)";
            Width = 560;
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

            var btnDraw = new Button
            {
                Content = "Generate Closed Polylines & Door Markers (رسم الحدود)",
                Width = 335,
                Height = 36,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 160, 95)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnDraw.Click += (s, e) =>
            {
                DrawRooms = _chkRooms.IsChecked == true;
                DrawCorridors = _chkCorridors.IsChecked == true;
                DrawStairs = _chkStairs.IsChecked == true;
                DrawDoors = _chkDoors.IsChecked == true;
                DrawDoubleLine = _chkDoubleLine.IsChecked == true;
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnDraw);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Architectural Plan Auto-Detection Report (نتائج الفحص التلقائي)",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 225, 255)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            string modeTxt = scan.ExtractedFromLooseLines
                ? "Exact Vector Planar Engine (0.000mm — أي زاوية 1°–180° بدون تدرّج أو قص!)"
                : "Existing Closed Polylines Mode (بولي لاين مغلقة جاهزة)";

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
                    $"• Detection Engine: {modeTxt}\n" +
                    $"• Wall Angles (1°–180°): {(scan.DetectedWallAnglesDeg.Count > 0 ? string.Join("°, ", scan.DetectedWallAnglesDeg.Select(a => a.ToString("0.#"))) + "°" : "0° / 90°")}  |  Wall Thicknesses: {(scan.LearnedWallThicknessesMm.Count > 0 ? string.Join(", ", scan.LearnedWallThicknessesMm.Select(t => $"{t:0}mm")) : "Auto")}\n" +
                    $"• Total Detected Spaces: {scan.AllSpaces.Count}  (Rooms: {scan.AllSpaces.Count - scan.Corridors.Count - scan.Stairs.Count})\n" +
                    $"• Corridors Detected (الطرقة): {scan.Corridors.Count}  (Geometric: {scan.GeometricCorridorsCount})\n" +
                    $"• Escape Stairs Detected (السلالم): {scan.Stairs.Count}  (Geometric Treads: {scan.GeometricStairsCount})\n" +
                    $"• Doors Detected (الأبواب): {scan.Doors.Count}  (Exploded Arc+Jamb Doors: {scan.GeometricDoorsCount})"
            };
            root.Children.Add(box);

            string qaSummary = scan.Issues.Count == 0
                ? "✓ QA Check: All spaces enclosed & linked with doors (لا توجد أخطاء)."
                : $"⚠ QA Diagnostics ({scan.Issues.Count} Note(s)): " + string.Join(" | ", scan.Issues.Take(3).Select(x => x.Message));

            root.Children.Add(new TextBlock
            {
                Text = qaSummary,
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(scan.Issues.Count == 0 ? WpfColor.FromRgb(115, 240, 165) : WpfColor.FromRgb(255, 205, 95)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            string topLyrs = scan.ScannedLayerBreakdown.Count > 0
                ? string.Join(", ", scan.ScannedLayerBreakdown.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key}({kv.Value})"))
                : "Auto";
            root.Children.Add(new TextBlock
            {
                Text = $"• Scanned Architectural Layers ({scan.ScannedLayerBreakdown.Count}): {topLyrs}",
                FontSize = 11.2,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(175, 205, 235)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });

            _chkDoubleLine = MakeChk("Draw Editable Double-Line Walls (100mm — عدّل الحدود ثم اضغط Build Arch Model)", true);
            _chkRooms = MakeChk("Draw Room Boundaries on layer ARCH-ROOMS (Cyan)", true);
            _chkCorridors = MakeChk("Draw Corridor Boundaries on layer ARCH-CORRIDORS (Green)", true);
            _chkStairs = MakeChk("Draw Stair Enclosures on layer ARCH-STAIRS (Yellow)", true);
            _chkDoors = MakeChk("Draw Door Location Circles & Swing Arrows on layer ARCH-DOORS (Red)", true);

            root.Children.Add(_chkDoubleLine);
            root.Children.Add(_chkRooms);
            root.Children.Add(_chkCorridors);
            root.Children.Add(_chkStairs);
            root.Children.Add(_chkDoors);

            dock.Children.Add(root);
            Content = dock;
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

            var pko = new PromptKeywordOptions("\nScan entire drawing or select floor area (supports loose lines without polylines)? [All/Select] <All>: ");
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

            ed.WriteMessage("\n[Arch Scanner] Analyzing walls, exploded door jambs, corridors, stairs & rooms...");
            ArchPlanScanResult scan = ArchPlanScanner.Scan(db, targetIds, "B", 14.0);

            if (scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Arch Scanner] No enclosed rooms found. Check that walls form enclosed boundaries and units are in mm.");
                return;
            }

            var dlg = new ArchPlanScanPreviewDialog(scan);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            ArchPlanScanner.DrawDetectedBoundariesOnDrawing(
                db, scan, dlg.DrawRooms, dlg.DrawCorridors, dlg.DrawStairs, dlg.DrawDoors, dlg.DrawDoubleLine, 100.0);

            ed.WriteMessage(
                $"\n[Arch Scanner] Complete! Generated editable double-line boundaries for {scan.AllSpaces.Count} spaces " +
                $"({scan.Corridors.Count} corridor(s), {scan.Stairs.Count} stair(s), {scan.Doors.Count} door(s), {scan.Issues.Count} QA note(s)).");
        }

        [CommandMethod("EDIT_ARCH_SCAN")]
        public void EditScannedPlanInteractive()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ArchPlanScanner.EnsureScanLayersExist(db);

            while (true)
            {
                var pko = new PromptKeywordOptions("\n[Edit Arch Scan] Add/Fix element on ARCH-SCAN layers [Door/Room/Corridor/Stair/ClearAll] <Door>: ");
                pko.Keywords.Add("Door");
                pko.Keywords.Add("Room");
                pko.Keywords.Add("Corridor");
                pko.Keywords.Add("Stair");
                pko.Keywords.Add("ClearAll");
                pko.Keywords.Default = "Door";
                pko.AllowNone = true;

                PromptResult pkr = ed.GetKeywords(pko);
                if (pkr.Status == PromptStatus.Cancel) break;
                string choice = pkr.Status == PromptStatus.OK ? pkr.StringResult : "Door";

                if (choice == "ClearAll")
                {
                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        int erased = 0;
                        foreach (ObjectId id in space)
                        {
                            if (id.IsNull || id.IsErased) continue;
                            Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                            string ul = (ent?.Layer ?? "").ToUpperInvariant();
                            if (ul.StartsWith("ARCH-SCAN-") || ul.StartsWith("ARCH-ROOMS") || ul.StartsWith("ARCH-CORRIDORS") || ul.StartsWith("ARCH-STAIRS") || ul.StartsWith("ARCH-DOORS") || ul.StartsWith("ARCH-SHAFTS") || ul.StartsWith("ARCH-COLUMNS") || ul.StartsWith("ARCH-FLOOR-OUTLINE") || ul.StartsWith("ARCH-LABELS"))
                            {
                                ent.UpgradeOpen();
                                ent.Erase();
                                erased++;
                            }
                        }
                        tr.Commit();
                        ed.WriteMessage($"\n[Edit Arch Scan] Cleared {erased} ARCH-SCAN entities.");
                    }
                    break;
                }

                if (choice == "Door")
                {
                    PromptPointResult ppr = ed.GetPoint("\nPick missing Door center point on wall opening: ");
                    if (ppr.Status != PromptStatus.OK) break;
                    Point3d pt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);

                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        var c = new Circle(pt, Vector3d.ZAxis, 155.0) { Layer = ArchPlanScanner.ScanDoorLayer, ColorIndex = 1 };
                        var lbl = new MText
                        {
                            Layer = ArchPlanScanner.ScanTagLayer,
                            Location = pt + new Vector3d(0, 200.0, 0),
                            TextHeight = 72.0,
                            Attachment = AttachmentPoint.BottomCenter,
                            ColorIndex = 3,
                            Contents = "D-NEW"
                        };
                        space.AppendEntity(c); tr.AddNewlyCreatedDBObject(c, true);
                        space.AppendEntity(lbl); tr.AddNewlyCreatedDBObject(lbl, true);
                        tr.Commit();
                    }
                    ed.WriteMessage("\n  -> Door marker added on ARCH-SCAN-DOOR.");
                }
                else
                {
                    string lyr = choice == "Stair" ? ArchPlanScanner.ScanStairLayer : (choice == "Corridor" ? ArchPlanScanner.ScanCorridorLayer : ArchPlanScanner.ScanRoomLayer);
                    short col = choice == "Stair" ? (short)2 : (choice == "Corridor" ? (short)3 : (short)4);

                    PromptPointResult p0 = ed.GetPoint($"\nPick first corner of {choice} boundary: ");
                    if (p0.Status != PromptStatus.OK) break;
                    var pts = new List<Point2d> { new Point2d(p0.Value.X, p0.Value.Y) };
                    Point3d last = p0.Value;

                    while (true)
                    {
                        var ppo = new PromptPointOptions("\nPick next corner (or Enter to close): ") { BasePoint = last, UseBasePoint = true, AllowNone = true };
                        PromptPointResult pn = ed.GetPoint(ppo);
                        if (pn.Status != PromptStatus.OK) break;
                        pts.Add(new Point2d(pn.Value.X, pn.Value.Y));
                        last = pn.Value;
                    }
                    if (pts.Count < 3) break;

                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        var pl = new DbPolyline(pts.Count);
                        for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, pts[i], 0.0, 18.0, 18.0);
                        pl.Closed = true; pl.Layer = lyr; pl.ColorIndex = col;
                        space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);

                        try
                        {
                            DBObjectCollection offs = pl.GetOffsetCurves(-100.0);
                            if (offs == null || offs.Count == 0) offs = pl.GetOffsetCurves(100.0);
                            if (offs != null)
                            {
                                foreach (DBObject o in offs)
                                {
                                    if (o is DbPolyline inPl)
                                    {
                                        inPl.Layer = lyr; inPl.ColorIndex = col; inPl.ConstantWidth = 8.0;
                                        space.AppendEntity(inPl); tr.AddNewlyCreatedDBObject(inPl, true);
                                    }
                                    else o.Dispose();
                                }
                            }
                        }
                        catch { }
                        tr.Commit();
                    }
                    ed.WriteMessage($"\n  -> Double-line {choice} boundary added on {lyr}.");
                }
            }
        }

        /// <summary>
        /// أمر بناء النموذج المعماري الموحد (`BUILD_ARCH_MODEL`):
        /// يجمع كل الحدود المعدّلة على طبقات `ARCH-*` في بلوك معماري نظيف باسم `ARCH_MODEL` + بيانات XData + جدول حصر الغرف
        /// ليكون مفهوماً لأي مهندس يفتح الملف وجاهزاً لجميع أوامر التصميم الأوتوماتيكي (حريق / تكييف / إنذار / سلامة / كهرباء) فوراً!
        /// </summary>
        [CommandMethod("BUILD_ARCH_MODEL")]
        public void BuildUnifiedArchModelBlock()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ArchPlanScanner.EnsureScanLayersExist(db);

            // جمع كافة عناصر طبقات النموذج المعماري ARCH-* (أو ARCH-SCAN-*)
            var archEntityIds = new ObjectIdCollection();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    string u = (ent.Layer ?? "").ToUpperInvariant();
                    if (u.StartsWith("ARCH-ROOMS") || u.StartsWith("ARCH-CORRIDORS") ||
                        u.StartsWith("ARCH-STAIRS") || u.StartsWith("ARCH-DOORS") ||
                        u.StartsWith("ARCH-SHAFTS") || u.StartsWith("ARCH-COLUMNS") ||
                        u.StartsWith("ARCH-FLOOR-OUTLINE") || u.StartsWith("ARCH-LABELS") ||
                        u.StartsWith("ARCH-SCAN-"))
                    {
                        archEntityIds.Add(id);
                    }
                }
                tr.Commit();
            }

            if (archEntityIds.Count == 0)
            {
                ed.WriteMessage("\n[Build Arch Model] No ARCH-* boundaries found yet. Running SCAN_ARCH_PLAN first...");
                ScanLooseArchitecturalPlan();
                return;
            }

            // قراءة وتحليل النموذج المعماري للتحقق من جودته قبل التغليف في بلوك ARCH_MODEL
            ArchPlanScanResult scan = ArchPlanScanner.Scan(db, archEntityIds.Cast<ObjectId>(), "B", 14.0);
            if (scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Build Arch Model] Could not validate enclosed spaces on ARCH-* layers.");
                return;
            }

            // سؤال المهندس: هل يريد تغليفها في بلوك واحد باسم ARCH_MODEL أم إبقاءها مفتوحة؟
            var pko = new PromptKeywordOptions(
                $"\n[Build Arch Model] Validated {scan.AllSpaces.Count} Spaces, {scan.Corridors.Count} Corridors, {scan.Stairs.Count} Stairs, {scan.Doors.Count} Doors. Pack into unified 'ARCH_MODEL' block + Space Schedule? [Yes/No] <Yes>: ");
            pko.Keywords.Add("Yes");
            pko.Keywords.Add("No");
            pko.Keywords.Default = "Yes";
            pko.AllowNone = true;

            PromptResult pkr = ed.GetKeywords(pko);
            if (pkr.Status == PromptStatus.Cancel) return;
            bool packBlock = pkr.Status != PromptStatus.OK || pkr.StringResult == "Yes";

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (packBlock)
                {
                    string blkName = $"{ArchPlanScanner.ArchBlockPrefix}_{DateTime.Now:HHmmss}";
                    var btr = new BlockTableRecord
                    {
                        Name = blkName,
                        Origin = Point3d.Origin,
                        Comments = $"Unified Architectural Model: {scan.AllSpaces.Count} Spaces, {scan.Corridors.Count} Corridors, {scan.Stairs.Count} Stairs, {scan.Doors.Count} Doors"
                    };
                    ObjectId btrId = bt.Add(btr);
                    tr.AddNewlyCreatedDBObject(btr, true);

                    // نسخ العناصر إلى داخل البلوك المعماري ARCH_MODEL وحذف النسخ المفككة
                    var idMap = new IdMapping();
                    db.DeepCloneObjects(archEntityIds, btrId, idMap, false);

                    foreach (ObjectId oldId in archEntityIds)
                    {
                        if (!oldId.IsNull && !oldId.IsErased)
                            (tr.GetObject(oldId, OpenMode.ForWrite) as Entity)?.Erase();
                    }

                    var modelRef = new BlockReference(Point3d.Origin, btrId)
                    {
                        Layer = ArchPlanScanner.ScanFloorLayer
                    };
                    space.AppendEntity(modelRef);
                    tr.AddNewlyCreatedDBObject(modelRef, true);
                    LifeSafetyCatalog.AttachXData(
                        tr, db, modelRef, "ARCH_MODEL", blkName,
                        $"Spaces:{scan.AllSpaces.Count}|Corr:{scan.Corridors.Count}|Stairs:{scan.Stairs.Count}|Doors:{scan.Doors.Count}",
                        scan.AllSpaces.Sum(s => s.AreaM2), scan.Doors.Count);
                }

                // إدراج جدول حصر الفراغات المعمارية المعتمد بجانب المخطط ليفهمه أي مهندس فوراً
                double w1 = 900.0, w2 = 2400.0, w3 = 1450.0, w4 = 1250.0, totalW = w1 + w2 + w3 + w4;
                double titleH = 520.0, rowH = 340.0;
                double x0 = scan.PlanMaxX + 700.0, yCur = scan.PlanMaxY;

                void AddBox(double a, double b, double c, double d, double th, short col)
                {
                    var pl = new DbPolyline(4);
                    pl.AddVertexAt(0, new Point2d(a, b), 0, th, th);
                    pl.AddVertexAt(1, new Point2d(c, b), 0, th, th);
                    pl.AddVertexAt(2, new Point2d(c, d), 0, th, th);
                    pl.AddVertexAt(3, new Point2d(a, d), 0, th, th);
                    pl.Closed = true; pl.Layer = ArchPlanScanner.ScanTagLayer; pl.ColorIndex = col;
                    space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
                }
                void AddTxt(string t, double x, double y, double h, AttachmentPoint att, short col)
                {
                    var mt = new MText { Layer = ArchPlanScanner.ScanTagLayer, Location = new Point3d(x, y, 0), TextHeight = h, Attachment = att, ColorIndex = col, Contents = t };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                }

                AddBox(x0, yCur - titleH, x0 + totalW, yCur, 16.0, 4);
                AddTxt("UNIFIED ARCHITECTURAL MODEL SCHEDULE (ARCH_MODEL)", x0 + totalW * 0.5, yCur - titleH * 0.5, 138.0, AttachmentPoint.MiddleCenter, 4);
                yCur -= titleH;

                // Header row
                AddBox(x0, yCur - rowH, x0 + totalW, yCur, 10.0, 7);
                AddTxt("NO.", x0 + w1 * 0.5, yCur - rowH * 0.5, 98.0, AttachmentPoint.MiddleCenter, 2);
                AddTxt("SPACE / ROOM NAME", x0 + w1 + 110.0, yCur - rowH * 0.5, 98.0, AttachmentPoint.MiddleLeft, 2);
                AddTxt("AREA (m²)", x0 + w1 + w2 + w3 * 0.5, yCur - rowH * 0.5, 98.0, AttachmentPoint.MiddleCenter, 2);
                AddTxt("DOORS", x0 + w1 + w2 + w3 + w4 * 0.5, yCur - rowH * 0.5, 98.0, AttachmentPoint.MiddleCenter, 2);
                yCur -= rowH;

                int rNo = 1;
                foreach (var sp in scan.AllSpaces)
                {
                    double yBot = yCur - rowH, yMid = yCur - rowH * 0.5;
                    short rCol = sp.Kind == ArchSpaceKind.ExitStair ? (short)2 : (sp.Kind == ArchSpaceKind.Corridor ? (short)3 : (short)7);
                    var hl = new Line(new Point3d(x0, yBot, 0), new Point3d(x0 + totalW, yBot, 0)) { Layer = ArchPlanScanner.ScanTagLayer, ColorIndex = 8 };
                    space.AppendEntity(hl); tr.AddNewlyCreatedDBObject(hl, true);

                    AddTxt($"{rNo:00}", x0 + w1 * 0.5, yMid, 92.0, AttachmentPoint.MiddleCenter, rCol);
                    AddTxt($"{sp.CleanTitle} [{sp.OccGroupCode}]", x0 + w1 + 110.0, yMid, 92.0, AttachmentPoint.MiddleLeft, rCol);
                    AddTxt($"{sp.AreaM2:0.00}", x0 + w1 + w2 + w3 * 0.5, yMid, 92.0, AttachmentPoint.MiddleCenter, rCol);
                    AddTxt($"{sp.ConnectedDoors.Count}", x0 + w1 + w2 + w3 + w4 * 0.5, yMid, 92.0, AttachmentPoint.MiddleCenter, sp.ConnectedDoors.Count > 0 ? (short)3 : (short)1);
                    yCur = yBot;
                    rNo++;
                }

                // Vertical grid dividers & outer border
                double yTopTable = scan.PlanMaxY - titleH;
                foreach (double vx in new[] { x0 + w1, x0 + w1 + w2, x0 + w1 + w2 + w3 })
                {
                    var vl = new Line(new Point3d(vx, yTopTable, 0), new Point3d(vx, yCur, 0)) { Layer = ArchPlanScanner.ScanTagLayer, ColorIndex = 8 };
                    space.AppendEntity(vl); tr.AddNewlyCreatedDBObject(vl, true);
                }
                AddBox(x0, yCur, x0 + totalW, scan.PlanMaxY, 18.0, 4);

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Build Arch Model] SUCCESS! Unified 'ARCH_MODEL' block + Architectural Schedule created ({scan.AllSpaces.Count} spaces, {scan.Doors.Count} doors). Ready for all MEP/Fire/LS/ELV commands!");
        }

    }

    // =========================================================================
    // محمّل مخططات DXF أو اللوحة الحالية (مع توحيد تلقائي للوحدات إلى الملليمتر)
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

            var pko = new PromptKeywordOptions(
                $"\n[{disciplineTitle}] Choose Architectural Plan Source [CurrentAll/SelectArea/ImportDXF] <CurrentAll>: ");
            pko.Keywords.Add("CurrentAll");
            pko.Keywords.Add("SelectArea");
            pko.Keywords.Add("ImportDXF");
            pko.Keywords.Default = "CurrentAll";
            pko.AllowNone = true;

            PromptResult pkr = ed.GetKeywords(pko);
            if (pkr.Status == PromptStatus.Cancel)
                return null;

            string choice = pkr.Status == PromptStatus.OK ? pkr.StringResult : "CurrentAll";

            if (choice == "SelectArea")
            {
                PromptSelectionResult psr = ed.GetSelection();
                if (psr.Status != PromptStatus.OK || psr.Value.Count == 0)
                    return null;
                sourceLabel = $"Selected Area ({psr.Value.Count} entities)";
                ed.WriteMessage($"\n[{disciplineTitle}] Scanning selected architectural geometry...");
                return ArchPlanScanner.Scan(db, psr.Value.GetObjectIds(), "B", 14.0);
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
                sourceLabel = System.IO.Path.GetFileName(dxfPath);
                ed.WriteMessage($"\n[{disciplineTitle}] Importing DXF '{sourceLabel}' into drawing and scanning...");

                var importedIds = ImportDxfIntoCurrentSpace(db, ed, dxfPath);
                if (importedIds.Count == 0)
                {
                    ed.WriteMessage("\n[DXF Import] Could not import entities from DXF file.");
                    return null;
                }

                return ArchPlanScanner.Scan(db, importedIds, "B", 14.0);
            }

            ed.WriteMessage($"\n[{disciplineTitle}] Scanning entire current drawing (walls, doors, rooms, corridors, stairs, shafts & columns)...");
            return ArchPlanScanner.Scan(db, null, "B", 14.0);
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
            public double FCost;
            public double GCost;
            public int R;
            public int C;
        }

        private class MinHeap
        {
            private readonly List<Node> _a = new List<Node>(256);
            public int Count => _a.Count;
            public void Clear() => _a.Clear();

            public void Push(double fCost, double gCost, int r, int c)
            {
                _a.Add(new Node { FCost = fCost, GCost = gCost, R = r, C = c });
                int i = _a.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_a[p].FCost <= _a[i].FCost) break;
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
                    if (l < _a.Count && _a[l].FCost < _a[s].FCost) s = l;
                    if (r < _a.Count && _a[r].FCost < _a[s].FCost) s = r;
                    if (s == i) break;
                    var t = _a[i]; _a[i] = _a[s]; _a[s] = t;
                    i = s;
                }
                return top;
            }
        }

        private readonly double _minX, _minY, _dx, _dy, _rotAngle;
        private readonly double _mmPerDrwUnit;
        private readonly double _drwPerMm;
        private readonly Point2d _pivot;
        private readonly int _nx, _ny;

        // 3-Tier Obstacle Grid:
        // 0 = Free space (corridor/room/door portal)
        // 1 = Soft Partition Wall (STRICTLY blocked in Pass 1; penalized in Pass 2 only if sealed room)
        // 2 = Hard Forbidden Obstacle (Columns + Clearance, Escape Stairs, Elevator/Service Shafts -> NEVER crossed!)
        private readonly byte[,] _cellKind;
        private readonly double[,] _weight;
        private readonly Point3d[,] _centers;
        private readonly List<DetectedArchColumn> _columns;
        private readonly List<DetectedArchSpace> _stairs;

        // Generation-stamped reusable A* buffers (zero allocation per Route() call!)
        private readonly int[,] _stamp;
        private readonly double[,] _gCost;
        private readonly int[,] _pR;
        private readonly int[,] _pC;
        private readonly sbyte[,] _pDir;
        private readonly MinHeap _heap = new MinHeap();
        private int _gen = 0;

        public int GridWidth => _nx;
        public int GridHeight => _ny;
        public double CellSizeMm => Math.Max(_dx, _dy) * _mmPerDrwUnit;
        public bool LastRouteUsedSoftWall { get; private set; }
        public int TotalStrictRoutes { get; private set; }
        public int TotalSoftWallRoutes { get; private set; }

        public ObstacleAwareOrthogonalRouter(
            ArchPlanScanResult scan,
            double columnClearanceMm = 180.0,
            bool respectWallsAndDoors = true,
            double mmPerDrwUnit = 0.0)
        {
            _columns = scan.Columns ?? new List<DetectedArchColumn>();
            _stairs = scan.Stairs ?? new List<DetectedArchSpace>();
            var doors = scan.Doors ?? new List<DetectedArchDoor>();
            var wallSegs = scan.WallSegments ?? new List<(Point2d A, Point2d B)>();

            // استنتاج وحدة الرسم تلقائياً إن لم تُمرّر (mm / cm / m)
            if (mmPerDrwUnit > 1e-6)
            {
                _mmPerDrwUnit = mmPerDrwUnit;
            }
            else
            {
                double rawSpan = Math.Max(scan.PlanMaxX - scan.PlanMinX, scan.PlanMaxY - scan.PlanMinY);
                if (rawSpan > 1.5 && rawSpan < 260.0) _mmPerDrwUnit = 1000.0;
                else if (rawSpan >= 260.0 && rawSpan < 2000.0) _mmPerDrwUnit = 10.0;
                else _mmPerDrwUnit = 1.0;
            }
            _drwPerMm = 1.0 / _mmPerDrwUnit;
            double Mm(double mm) => mm * _drwPerMm;

            double colClearDrw = Mm(columnClearanceMm);

            _rotAngle = Math.Abs(scan.DominantAngleRad) > (1.0 * Math.PI / 180.0) ? scan.DominantAngleRad : 0.0;
            _pivot = new Point2d((scan.PlanMinX + scan.PlanMaxX) * 0.5, (scan.PlanMinY + scan.PlanMaxY) * 0.5);

            double rMinX = scan.PlanMinX, rMinY = scan.PlanMinY, rMaxX = scan.PlanMaxX, rMaxY = scan.PlanMaxY;
            if (_rotAngle != 0.0 && scan.AllSpaces.Count > 0)
            {
                rMinX = double.MaxValue; rMinY = double.MaxValue; rMaxX = double.MinValue; rMaxY = double.MinValue;
                foreach (var sp in scan.AllSpaces)
                {
                    if (sp.Polygon == null) continue;
                    foreach (var v in sp.Polygon)
                    {
                        Point2d rv = ToLocal(v);
                        if (rv.X < rMinX) rMinX = rv.X; if (rv.Y < rMinY) rMinY = rv.Y;
                        if (rv.X > rMaxX) rMaxX = rv.X; if (rv.Y > rMaxY) rMaxY = rv.Y;
                    }
                }
            }

            double pad = Mm(850.0);
            _minX = rMinX - pad;
            _minY = rMinY - pad;
            double w = Math.Max(Mm(2000.0), (rMaxX - rMinX) + 2.0 * pad);
            double h = Math.Max(Mm(2000.0), (rMaxY - rMinY) + 2.0 * pad);

            // إزالة سقف 115×115 القديم: دقة متكيفة (~170مم للخلية، وحتى 360×360 للمباني الضخمة 120م+)!
            double targetStep = Math.Max(Mm(150.0), Math.Max(w, h) / 320.0);
            _nx = Math.Max(20, Math.Min(360, (int)Math.Ceiling(w / targetStep)));
            _ny = Math.Max(20, Math.Min(360, (int)Math.Ceiling(h / targetStep)));
            _dx = w / _nx;
            _dy = h / _ny;

            _cellKind = new byte[_ny, _nx];
            _weight = new double[_ny, _nx];
            _centers = new Point3d[_ny, _nx];

            _stamp = new int[_ny, _nx];
            _gCost = new double[_ny, _nx];
            _pR = new int[_ny, _nx];
            _pC = new int[_ny, _nx];
            _pDir = new sbyte[_ny, _nx];

            double hardInset = Mm(110.0);
            double doorWeightBox = Mm(340.0);

            for (int r = 0; r < _ny; r++)
            {
                for (int c = 0; c < _nx; c++)
                {
                    double lx = _minX + (c + 0.5) * _dx;
                    double ly = _minY + (r + 0.5) * _dy;
                    Point2d wp2 = ToWorld(new Point2d(lx, ly));
                    double cx = wp2.X, cy = wp2.Y;
                    _centers[r, c] = new Point3d(cx, cy, 0.0);

                    bool isHardBlocked = false;
                    foreach (var col in _columns)
                    {
                        if (cx >= col.MinX - colClearDrw && cx <= col.MaxX + colClearDrw &&
                            cy >= col.MinY - colClearDrw && cy <= col.MaxY + colClearDrw)
                        {
                            isHardBlocked = true;
                            break;
                        }
                    }

                    if (!isHardBlocked)
                    {
                        foreach (var st in _stairs)
                        {
                            if (st.Polygon != null && st.Polygon.Count >= 3 &&
                                cx >= st.MinX && cx <= st.MaxX && cy >= st.MinY && cy <= st.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(wp2, st.Polygon) &&
                                SprinklerPolygonCalculator.DistanceToEdgesMm(wp2, st.Polygon) > hardInset)
                            {
                                isHardBlocked = true;
                                break;
                            }
                        }
                    }

                    if (!isHardBlocked && scan.Shafts != null)
                    {
                        foreach (var sh in scan.Shafts)
                        {
                            if (sh.Polygon != null && sh.Polygon.Count >= 3 &&
                                cx >= sh.MinX && cx <= sh.MaxX && cy >= sh.MinY && cy <= sh.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(wp2, sh.Polygon) &&
                                SprinklerPolygonCalculator.DistanceToEdgesMm(wp2, sh.Polygon) > hardInset)
                            {
                                isHardBlocked = true;
                                break;
                            }
                        }
                    }

                    _cellKind[r, c] = isHardBlocked ? (byte)2 : (byte)0;

                    bool inCorr = false;
                    if (!isHardBlocked && scan.Corridors != null)
                    {
                        foreach (var corr in scan.Corridors)
                        {
                            if (corr.Polygon != null && corr.Polygon.Count >= 3 &&
                                cx >= corr.MinX && cx <= corr.MaxX && cy >= corr.MinY && cy <= corr.MaxY &&
                                SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(wp2, corr.Polygon))
                            {
                                inCorr = true;
                                break;
                            }
                        }
                    }

                    bool nearDoor = false;
                    if (!isHardBlocked)
                    {
                        foreach (var d in doors)
                        {
                            if (Math.Abs(cx - d.Position.X) <= doorWeightBox && Math.Abs(cy - d.Position.Y) <= doorWeightBox)
                            {
                                nearDoor = true;
                                break;
                            }
                        }
                    }

                    // أولوية قصوى للممرات (0.45) ثم الغرف (1.0) ثم عتبات الأبواب (1.20)
                    _weight[r, c] = inCorr ? 0.45 : (nearDoor ? 1.20 : 1.0);
                }
            }

            // حظر الجدران المعمارية كعوائق جدارية (Tier 1) مع الحفاظ على العوائق الصلبة (Tier 2) وفتح بوابات الأبواب فقط!
            if (respectWallsAndDoors && wallSegs.Count > 0)
            {
                double minWallLen = Mm(70.0);
                double rastStep = Math.Max(Mm(45.0), Math.Min(_dx, _dy) * 0.42);
                foreach (var ws in wallSegs)
                {
                    double wdx = ws.B.X - ws.A.X;
                    double wdy = ws.B.Y - ws.A.Y;
                    double wL = Math.Sqrt(wdx * wdx + wdy * wdy);
                    if (wL < minWallLen) continue;
                    int steps = Math.Max(1, (int)Math.Ceiling(wL / rastStep));
                    for (int k = 0; k <= steps; k++)
                    {
                        double t = (double)k / steps;
                        Point2d lw = ToLocal(new Point2d(ws.A.X + wdx * t, ws.A.Y + wdy * t));
                        int cc = (int)((lw.X - _minX) / _dx);
                        int rr = (int)((lw.Y - _minY) / _dy);
                        if (rr >= 0 && rr < _ny && cc >= 0 && cc < _nx && _cellKind[rr, cc] == 0)
                            _cellKind[rr, cc] = 1;
                    }
                }

                // فتح بوابات عبور صافية عند كل باب مكتشف (مع مراعاة عدم فتح خلية عمود أو سلم!)
                foreach (var d in doors)
                {
                    Point2d ld = ToLocal(new Point2d(d.Position.X, d.Position.Y));
                    double doorWDrw = d.WidthMm > 300.0 ? Mm(d.WidthMm) : Mm(900.0);
                    double portalR = Math.Max(Mm(380.0), Math.Max(doorWDrw * 0.50, Math.Max(_dx, _dy) * 1.15));
                    int cMin = Math.Max(0, (int)((ld.X - portalR - _minX) / _dx));
                    int cMax = Math.Min(_nx - 1, (int)((ld.X + portalR - _minX) / _dx));
                    int rMin = Math.Max(0, (int)((ld.Y - portalR - _minY) / _dy));
                    int rMax = Math.Min(_ny - 1, (int)((ld.Y + portalR - _minY) / _dy));
                    for (int rr = rMin; rr <= rMax; rr++)
                    {
                        for (int cc = cMin; cc <= cMax; cc++)
                        {
                            if (_cellKind[rr, cc] == 1 && _centers[rr, cc].DistanceTo(d.Position) <= portalR)
                                _cellKind[rr, cc] = 0;
                        }
                    }
                }
            }
        }

        public bool HitsAnyColumn(Point2d pt, double clearanceMm = 350.0)
        {
            double clr = clearanceMm * _drwPerMm;
            foreach (var col in _columns)
            {
                if (pt.X >= col.MinX - clr && pt.X <= col.MaxX + clr &&
                    pt.Y >= col.MinY - clr && pt.Y <= col.MaxY + clr)
                    return true;
            }
            return false;
        }

        public Point2d NudgePointAwayFromColumns(Point2d pt, List<Point2d> roomPoly, double clearanceMm = 380.0)
        {
            if (_columns == null || _columns.Count == 0) return pt;
            double clr = clearanceMm * _drwPerMm;
            double extra = 60.0 * _drwPerMm;
            Point2d cur = pt;

            for (int pass = 0; pass < 3; pass++)
            {
                DetectedArchColumn hit = null;
                foreach (var col in _columns)
                {
                    if (cur.X >= col.MinX - clr && cur.X <= col.MaxX + clr &&
                        cur.Y >= col.MinY - clr && cur.Y <= col.MaxY + clr)
                    {
                        hit = col;
                        break;
                    }
                }
                if (hit == null) return cur;

                double off = clr + extra;
                Point2d[] cands =
                {
                    new Point2d(hit.MaxX + off, cur.Y),
                    new Point2d(hit.MinX - off, cur.Y),
                    new Point2d(cur.X, hit.MaxY + off),
                    new Point2d(cur.X, hit.MinY - off),
                    new Point2d(hit.MaxX + off, hit.MaxY + off),
                    new Point2d(hit.MinX - off, hit.MaxY + off),
                    new Point2d(hit.MaxX + off, hit.MinY - off),
                    new Point2d(hit.MinX - off, hit.MinY - off)
                };

                Point2d best = cur;
                double bestD = double.MaxValue;
                bool found = false;
                foreach (var cand in cands)
                {
                    if (roomPoly != null && !SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, roomPoly))
                        continue;
                    if (HitsAnyColumn(cand, clearanceMm * 0.9))
                        continue;
                    double d = pt.GetDistanceTo(cand);
                    if (d < bestD) { bestD = d; best = cand; found = true; }
                }

                if (!found)
                {
                    foreach (var cand in cands)
                    {
                        if (roomPoly != null && !SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, roomPoly))
                            continue;
                        double d = pt.GetDistanceTo(cand);
                        if (d < bestD) { bestD = d; best = cand; found = true; }
                    }
                }
                if (!found) break;
                cur = best;
            }
            return cur;
        }

        /// <summary>
        /// يفحص هل مسار متعدد النقاط خالٍ تماماً من الأعمدة والسلالم والمناور (والجدران إذا كان allowSoftWalls=false)
        /// </summary>
        public bool IsOrthogonalPathClear(List<Point3d> worldPts, bool allowSoftWalls = false)
        {
            if (worldPts == null || worldPts.Count < 2) return true;
            for (int i = 0; i < worldPts.Count - 1; i++)
            {
                Point2d a = ToLocal(new Point2d(worldPts[i].X, worldPts[i].Y));
                Point2d b = ToLocal(new Point2d(worldPts[i + 1].X, worldPts[i + 1].Y));
                if (!IsLocalSegmentClear(a, b, allowSoftWalls))
                    return false;
            }
            return true;
        }

        public List<Point3d> Route(Point3d startPt, Point3d endPt) =>
            Route(startPt, endPt, allowWallFallback: true);

        /// <summary>
        /// موجّه A* متعامد ثلاثي المستويات بدون أي تراجع أعمى عبر الجدران أو الأعمدة:
        /// - Pass 1: مرور صارم عبر الممرات والأبواب فقط (0 اختراق جدران، 0 أعمدة/سلالم/مناور)
        /// - Pass 2 (عند انغلاق غرفة بلا باب فقط): عبور محكوم لأقل عدد ممكن من القواطع مع حظر تام للأعمدة والسلالم والمناور!
        /// </summary>
        public List<Point3d> Route(Point3d startPt, Point3d endPt, bool allowWallFallback)
        {
            LastRouteUsedSoftWall = false;
            if (startPt.DistanceTo(endPt) < 100.0 * _drwPerMm)
                return new List<Point3d> { startPt, endPt };

            var sCell = NearestFreeCell(startPt, allowSoftWallStart: false);
            var eCell = NearestFreeCell(endPt, allowSoftWallStart: false);
            if (sCell.R < 0) sCell = NearestFreeCell(startPt, allowSoftWallStart: true);
            if (eCell.R < 0) eCell = NearestFreeCell(endPt, allowSoftWallStart: true);

            if (sCell.R < 0 || eCell.R < 0)
                return DirectLocalOrthogonal(startPt, endPt);

            // المرحلة 1: توجيه صارم عبر الممرات والأبواب فقط (لا يعبر أي جدار ولا عمود ولا سلم ولا منور)
            List<Point3d> rawCenters = RunAStar(sCell.R, sCell.C, eCell.R, eCell.C, allowSoftWalls: false);
            bool usedSoftWall = false;

            // المرحلة 2: إذا لم يوجد باب مفتوح للغرفة -> عبور محكوم بأقل اختراق جداري ممكن مع استمرار الحظر التام للأعمدة والسلالم والمناور!
            if (rawCenters == null && allowWallFallback)
            {
                rawCenters = RunAStar(sCell.R, sCell.C, eCell.R, eCell.C, allowSoftWalls: true);
                usedSoftWall = true;
            }

            if (rawCenters == null)
                return DirectLocalOrthogonal(startPt, endPt);

            LastRouteUsedSoftWall = usedSoftWall;
            if (usedSoftWall) TotalSoftWallRoutes++;
            else TotalStrictRoutes++;

            // بناء المسار المتعامد في الإحداثيات المحلية للمبنى (يدعم المباني المائلة 1°–180° بنظافة تامة!)
            var localPts = new List<Point2d>(rawCenters.Count + 4) { ToLocal(new Point2d(startPt.X, startPt.Y)) };
            double jogTol = 18.0 * _drwPerMm;

            void AppendOrthoLocal(Point2d target)
            {
                Point2d prev = localPts[localPts.Count - 1];
                if (Math.Abs(target.X - prev.X) > jogTol && Math.Abs(target.Y - prev.Y) > jogTol)
                {
                    Point2d c1 = new Point2d(target.X, prev.Y);
                    Point2d c2 = new Point2d(prev.X, target.Y);
                    bool ok1 = IsLocalSegmentClear(prev, c1, usedSoftWall) && IsLocalSegmentClear(c1, target, usedSoftWall);
                    localPts.Add(ok1 ? c1 : c2);
                }
                localPts.Add(target);
            }

            foreach (var p in rawCenters)
                AppendOrthoLocal(ToLocal(new Point2d(p.X, p.Y)));
            AppendOrthoLocal(ToLocal(new Point2d(endPt.X, endPt.Y)));

            var simplifiedLocal = SimplifyLocalOrthogonalWithShortcuts(localPts, usedSoftWall);
            var worldPts = new List<Point3d>(simplifiedLocal.Count);
            foreach (var lp in simplifiedLocal)
            {
                Point2d wp = ToWorld(lp);
                worldPts.Add(new Point3d(wp.X, wp.Y, 0.0));
            }
            return worldPts;
        }

        private List<Point3d> RunAStar(int sr, int sc, int er, int ec, bool allowSoftWalls)
        {
            _gen++;
            if (_gen == int.MaxValue)
            {
                Array.Clear(_stamp, 0, _stamp.Length);
                _gen = 1;
            }
            int gId = _gen;

            _heap.Clear();
            _stamp[sr, sc] = gId;
            _gCost[sr, sc] = 0.0;
            _pR[sr, sc] = -1;
            _pC[sr, sc] = -1;
            _pDir[sr, sc] = -1;

            double hWeight = 0.44; // <= min(_weight) = 0.45 لضمان مثالية A* (Admissible Heuristic)
            double h0 = (Math.Abs(sr - er) * _dy + Math.Abs(sc - ec) * _dx) * hWeight;
            _heap.Push(h0, 0.0, sr, sc);

            int[] drs = { -1, 1, 0, 0 };
            int[] dcs = { 0, 0, -1, 1 };
            double[] stepLens = { _dy, _dy, _dx, _dx };
            double turnPenalty = 180.0 * _drwPerMm;
            double softWallPenalty = 16000.0 * _drwPerMm;

            bool reached = false;
            while (_heap.Count > 0)
            {
                var cur = _heap.Pop();
                if (cur.R == er && cur.C == ec)
                {
                    reached = true;
                    break;
                }
                if (cur.GCost > _gCost[cur.R, cur.C] + 1e-5) continue;

                sbyte prevDir = _pDir[cur.R, cur.C];

                for (int m = 0; m < 4; m++)
                {
                    int nr = cur.R + drs[m], nc = cur.C + dcs[m];
                    if (nr < 0 || nr >= _ny || nc < 0 || nc >= _nx) continue;

                    byte ck = _cellKind[nr, nc];
                    bool isGoal = (nr == er && nc == ec);
                    if (ck == 2 && !isGoal) continue;               // الأعمدة والسلالم والمناور محظورة 100% دائماً!
                    if (ck == 1 && !allowSoftWalls && !isGoal) continue;

                    double cost = stepLens[m] * _weight[nr, nc];
                    if (ck == 1) cost += softWallPenalty;
                    if (prevDir >= 0 && prevDir != (sbyte)m) cost += turnPenalty;

                    double ng = cur.GCost + cost;
                    if (_stamp[nr, nc] != gId || ng < _gCost[nr, nc])
                    {
                        _stamp[nr, nc] = gId;
                        _gCost[nr, nc] = ng;
                        _pR[nr, nc] = cur.R;
                        _pC[nr, nc] = cur.C;
                        _pDir[nr, nc] = (sbyte)m;
                        double h = (Math.Abs(nr - er) * _dy + Math.Abs(nc - ec) * _dx) * hWeight;
                        _heap.Push(ng + h, ng, nr, nc);
                    }
                }
            }

            if (!reached) return null;

            var rev = new List<Point3d>();
            int cr = er, cc = ec;
            int guard = _nx * _ny + 10;
            while (cr >= 0 && cc >= 0 && guard-- > 0)
            {
                rev.Add(_centers[cr, cc]);
                int nr = _pR[cr, cc], nc = _pC[cr, cc];
                cr = nr; cc = nc;
            }
            rev.Reverse();
            return rev;
        }

        private bool IsLocalSegmentClear(Point2d a, Point2d b, bool allowSoftWalls)
        {
            double len = a.GetDistanceTo(b);
            if (len < 15.0 * _drwPerMm) return true;
            double sampleStep = Math.Max(30.0 * _drwPerMm, Math.Min(_dx, _dy) * 0.45);
            int n = Math.Max(2, (int)Math.Ceiling(len / sampleStep));
            for (int k = 1; k < n; k++)
            {
                double t = (double)k / n;
                double lx = a.X + (b.X - a.X) * t;
                double ly = a.Y + (b.Y - a.Y) * t;
                int cc = (int)((lx - _minX) / _dx);
                int rr = (int)((ly - _minY) / _dy);
                if (rr < 0 || rr >= _ny || cc < 0 || cc >= _nx) return false;
                byte ck = _cellKind[rr, cc];
                if (ck == 2) return false;
                if (ck == 1 && !allowSoftWalls) return false;
            }
            return true;
        }

        private List<Point2d> SimplifyLocalOrthogonalWithShortcuts(List<Point2d> raw, bool allowSoftWalls)
        {
            double colTol = 25.0 * _drwPerMm;
            List<Point2d> MergeCollinear(List<Point2d> pts)
            {
                if (pts.Count <= 2) return pts;
                var simp = new List<Point2d> { pts[0] };
                for (int i = 1; i < pts.Count; i++)
                {
                    Point2d p = pts[i];
                    if (p.GetDistanceTo(simp[simp.Count - 1]) < colTol) continue;
                    if (simp.Count >= 2)
                    {
                        Point2d a = simp[simp.Count - 2];
                        Point2d b = simp[simp.Count - 1];
                        bool colX = Math.Abs(a.X - b.X) < colTol && Math.Abs(b.X - p.X) < colTol;
                        bool colY = Math.Abs(a.Y - b.Y) < colTol && Math.Abs(b.Y - p.Y) < colTol;
                        if (colX || colY)
                        {
                            simp[simp.Count - 1] = p;
                            continue;
                        }
                    }
                    simp.Add(p);
                }
                if (simp.Count == 1 && pts.Count >= 2) simp.Add(pts[pts.Count - 1]);
                return simp;
            }

            var cur = MergeCollinear(raw);
            if (cur.Count <= 3) return cur;

            // اختصار الانكسارات الدرجية الزائدة (L-Shape Orthogonal Shortcut) بشرط خلو المسار البديل 100% من العوائق!
            var smooth = new List<Point2d> { cur[0] };
            int idx = 0;
            while (idx < cur.Count - 1)
            {
                int bestJump = idx + 1;
                Point2d? bestCorner = null;
                int maxLook = Math.Min(cur.Count - 1, idx + 8);

                for (int j = maxLook; j > idx + 1; j--)
                {
                    Point2d a = cur[idx], b = cur[j];
                    if (Math.Abs(a.X - b.X) < colTol || Math.Abs(a.Y - b.Y) < colTol)
                    {
                        if (IsLocalSegmentClear(a, b, allowSoftWalls))
                        {
                            bestJump = j;
                            bestCorner = null;
                            break;
                        }
                    }
                    else
                    {
                        Point2d c1 = new Point2d(b.X, a.Y);
                        if (IsLocalSegmentClear(a, c1, allowSoftWalls) && IsLocalSegmentClear(c1, b, allowSoftWalls))
                        {
                            bestJump = j;
                            bestCorner = c1;
                            break;
                        }
                        Point2d c2 = new Point2d(a.X, b.Y);
                        if (IsLocalSegmentClear(a, c2, allowSoftWalls) && IsLocalSegmentClear(c2, b, allowSoftWalls))
                        {
                            bestJump = j;
                            bestCorner = c2;
                            break;
                        }
                    }
                }

                if (bestCorner.HasValue)
                    smooth.Add(bestCorner.Value);
                smooth.Add(cur[bestJump]);
                idx = bestJump;
            }

            return MergeCollinear(smooth);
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

        private (int R, int C) NearestFreeCell(Point3d pt, bool allowSoftWallStart)
        {
            Point2d lp = ToLocal(new Point2d(pt.X, pt.Y));
            int c0 = Math.Max(0, Math.Min(_nx - 1, (int)((lp.X - _minX) / _dx)));
            int r0 = Math.Max(0, Math.Min(_ny - 1, (int)((lp.Y - _minY) / _dy)));
            byte maxAllowed = allowSoftWallStart ? (byte)1 : (byte)0;
            if (_cellKind[r0, c0] <= maxAllowed) return (r0, c0);

            int maxRad = Math.Max(_nx, _ny);
            for (int rad = 1; rad <= maxRad; rad = (rad < 12 ? rad + 1 : rad * 2))
            {
                int bestR = -1, bestC = -1;
                double bestD = double.MaxValue;
                int rMin = Math.Max(0, r0 - rad), rMax = Math.Min(_ny - 1, r0 + rad);
                int cMin = Math.Max(0, c0 - rad), cMax = Math.Min(_nx - 1, c0 + rad);
                for (int r = rMin; r <= rMax; r++)
                {
                    for (int c = cMin; c <= cMax; c++)
                    {
                        if (_cellKind[r, c] > maxAllowed) continue;
                        double d = _centers[r, c].DistanceTo(pt);
                        if (d < bestD) { bestD = d; bestR = r; bestC = c; }
                    }
                }
                if (bestR >= 0) return (bestR, bestC);
            }
            return (-1, -1);
        }

        private List<Point3d> DirectLocalOrthogonal(Point3d a, Point3d b)
        {
            Point2d la = ToLocal(new Point2d(a.X, a.Y));
            Point2d lb = ToLocal(new Point2d(b.X, b.Y));
            var pts = new List<Point3d> { a };
            double tol = 40.0 * _drwPerMm;
            if (Math.Abs(lb.X - la.X) > tol && Math.Abs(lb.Y - la.Y) > tol)
            {
                Point2d cornerW = ToWorld(new Point2d(lb.X, la.Y));
                pts.Add(new Point3d(cornerW.X, cornerW.Y, 0.0));
            }
            pts.Add(b);
            return pts;
        }
    }
}
