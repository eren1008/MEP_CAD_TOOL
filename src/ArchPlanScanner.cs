using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum ArchSpaceKind
    {
        OuterFloorBoundary,
        ExitStair,
        ElevatorShaft,
        ElevatorLobby,
        ElectricalRoom,
        FirePumpRoom,
        MechanicalRoom,
        StorageRoom,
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
    }

    public class DetectedArchDoor
    {
        public ObjectId ObjectId { get; set; }
        public Point3d Position { get; set; }
        public double Rotation { get; set; }
        public string BlockName { get; set; }
        public string LayerName { get; set; }
    }

    public class ArchPlanScanResult
    {
        public DetectedArchSpace OuterFloor { get; set; }
        public List<DetectedArchSpace> AllSpaces { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> Stairs { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> ProtectedRooms { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchSpace> LiveRooms { get; } = new List<DetectedArchSpace>();
        public List<DetectedArchDoor> Doors { get; } = new List<DetectedArchDoor>();
        public int WallEntityCount { get; set; }
        public double PlanMinX { get; set; }
        public double PlanMinY { get; set; }
        public double PlanMaxX { get; set; }
        public double PlanMaxY { get; set; }
    }

    /// <summary>
    /// قارئ المخطط المعماري الذكي (يقرأ الجدران والأبواب والغرف المغلقة والنصوص العربية والإنجليزية)
    /// </summary>
    public static class ArchPlanScanner
    {
        private static readonly string[] IgnoredMepPrefixes =
        {
            "M-DUCT", "M-SMOKE", "M-HVAC", "P-FIRE", "P-CHW", "P-PVC", "P-PPR", "P-HDPE",
            "P-PIPE", "P-DRAIN", "P-WATER", "FA-", "CO-", "LS-", "MEP-LEGEND"
        };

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

            var textItems = new List<(Point2d Pos, string Text)>();
            var candidateSpaces = new List<DetectedArchSpace>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                IEnumerable<ObjectId> sourceIds = selectedIds != null
                    ? selectedIds
                    : space.Cast<ObjectId>();

                var idList = sourceIds.ToList();

                // 1. استخراج كل النصوص + الأبواب + عدد خطوط الجدران + كل الـ Polylines المغلقة
                foreach (ObjectId id in idList)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    string lyr = (ent.Layer ?? "").ToUpperInvariant();
                    if (IsMepGeneratedLayer(lyr)) continue;

                    if (ent is DBText dt)
                    {
                        string t = CleanMText(dt.TextString);
                        if (!string.IsNullOrWhiteSpace(t))
                        {
                            Point3d p = (dt.HorizontalMode != TextHorizontalMode.TextLeft || dt.VerticalMode != TextVerticalMode.TextBase)
                                ? dt.AlignmentPoint : dt.Position;
                            textItems.Add((new Point2d(p.X, p.Y), t));
                        }
                    }
                    else if (ent is MText mt)
                    {
                        string t = CleanMText(mt.Text);
                        if (!string.IsNullOrWhiteSpace(t))
                            textItems.Add((new Point2d(mt.Location.X, mt.Location.Y), t));
                    }
                    else if (ent is BlockReference blk)
                    {
                        string bName = (blk.Name ?? "").ToUpperInvariant();
                        if (LooksLikeDoor(bName, lyr))
                        {
                            res.Doors.Add(new DetectedArchDoor
                            {
                                ObjectId = id,
                                Position = new Point3d(blk.Position.X, blk.Position.Y, 0.0),
                                Rotation = blk.Rotation,
                                BlockName = blk.Name,
                                LayerName = blk.Layer
                            });
                        }
                    }
                    else if (ent is Line)
                    {
                        if (LooksLikeWallLayer(lyr))
                            res.WallEntityCount++;
                    }
                    else if (ent is DbPolyline pl)
                    {
                        if (LooksLikeWallLayer(lyr))
                            res.WallEntityCount++;

                        if (pl.NumberOfVertices < 3) continue;
                        bool isClosed = pl.Closed || pl.StartPoint.DistanceTo(pl.EndPoint) <= 50.0;
                        if (!isClosed) continue;

                        var poly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                        double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(poly);
                        // نتجاهل الأعمدة الصغيرة جداً (< 1.5 م²) أو الإطارات العملاقة (> 50,000 م²)
                        if (areaM2 < 1.5 || areaM2 > 50000.0) continue;

                        SprinklerPolygonCalculator.GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);
                        double cx = (minX + maxX) * 0.5;
                        double cy = (minY + maxY) * 0.5;
                        // نتأكد أن مركز المربع داخل المضلع، وإلا نأخذ متوسط الرؤوس
                        if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(cx, cy), poly))
                        {
                            cx = poly.Average(p => p.X);
                            cy = poly.Average(p => p.Y);
                        }

                        if (minX < res.PlanMinX) res.PlanMinX = minX;
                        if (minY < res.PlanMinY) res.PlanMinY = minY;
                        if (maxX > res.PlanMaxX) res.PlanMaxX = maxX;
                        if (maxY > res.PlanMaxY) res.PlanMaxY = maxY;

                        candidateSpaces.Add(new DetectedArchSpace
                        {
                            PolylineId = id,
                            Polygon = poly,
                            Centroid = new Point3d(cx, cy, 0.0),
                            MinX = minX,
                            MinY = minY,
                            MaxX = maxX,
                            MaxY = maxY,
                            AreaM2 = areaM2,
                            LayerName = pl.Layer ?? "0"
                        });
                    }
                }

                tr.Commit();
            }

            if (candidateSpaces.Count == 0)
                return res;

            // 2. كشف الحدود الخارجية للدور (أكبر Polyline يحتوي بداخله على 2 غرفة أو أكثر)
            var orderedByArea = candidateSpaces.OrderByDescending(s => s.AreaM2).ToList();
            if (orderedByArea.Count >= 2)
            {
                var biggest = orderedByArea[0];
                int insideCount = 0;
                for (int i = 1; i < orderedByArea.Count; i++)
                {
                    var other = orderedByArea[i];
                    if (other.AreaM2 < biggest.AreaM2 * 0.85 &&
                        SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(other.Centroid.X, other.Centroid.Y), biggest.Polygon))
                    {
                        insideCount++;
                    }
                }
                if (insideCount >= 2)
                {
                    biggest.Kind = ArchSpaceKind.OuterFloorBoundary;
                    biggest.CleanTitle = "FLOOR BOUNDARY";
                    res.OuterFloor = biggest;
                }
            }

            // 3. ربط كل غرفة بالنصوص الموجودة بداخلها وتصنيفها تلقائياً
            foreach (var sp in orderedByArea)
            {
                if (sp == res.OuterFloor) continue;

                var insideTexts = new List<string>();
                foreach (var ti in textItems)
                {
                    if (ti.Pos.X >= sp.MinX && ti.Pos.X <= sp.MaxX &&
                        ti.Pos.Y >= sp.MinY && ti.Pos.Y <= sp.MaxY &&
                        SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ti.Pos, sp.Polygon))
                    {
                        insideTexts.Add(ti.Text);
                    }
                }

                sp.DetectedText = string.Join(" ", insideTexts);
                ClassifySpace(sp, defaultOccGroupCode, defaultOccFactor);

                res.AllSpaces.Add(sp);
                if (sp.Kind == ArchSpaceKind.ExitStair)
                {
                    res.Stairs.Add(sp);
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
                    if (sp.Kind == ArchSpaceKind.StorageRoom || sp.Kind == ArchSpaceKind.MechanicalRoom)
                        res.LiveRooms.Add(sp);
                }
                else
                {
                    res.LiveRooms.Add(sp);
                }
            }

            // إذا كان هناك Polyline واحد فقط في اللوحة (مثلاً قاعة مفتوحة واحدة بدون تقسيم داخلي)
            if (res.OuterFloor == null && res.AllSpaces.Count > 0)
            {
                res.OuterFloor = res.AllSpaces.OrderByDescending(s => s.AreaM2).First();
            }

            return res;
        }

        private static void ClassifySpace(DetectedArchSpace sp, string defaultGroup, double defaultFactor)
        {
            string combined = ((sp.DetectedText ?? "") + " " + (sp.LayerName ?? "")).ToUpperInvariant();

            bool HasAny(params string[] keys)
            {
                foreach (string k in keys)
                {
                    if (combined.Contains(k.ToUpperInvariant())) return true;
                }
                return false;
            }

            if (HasAny("STAIR", "STAIRCASE", "ESCAPE", "EXIT STAIR", "سلم", "درج", "سلالم"))
            {
                sp.Kind = ArchSpaceKind.ExitStair;
                sp.CleanTitle = "EXIT STAIR";
                sp.OccGroupCode = "EXIT";
                sp.OccLoadFactor = 0.0;
            }
            else if (HasAny("LOBBY", "VESTIBULE", "لوبي", "بهو المصعد"))
            {
                sp.Kind = ArchSpaceKind.ElevatorLobby;
                sp.CleanTitle = "ELEVATOR LOBBY";
                sp.OccGroupCode = "B";
                sp.OccLoadFactor = 1.40;
            }
            else if (HasAny("ELEV", "LIFT", "HOISTWAY", "مصعد", "اسانسير", "أسانسير"))
            {
                sp.Kind = ArchSpaceKind.ElevatorShaft;
                sp.CleanTitle = "ELEVATOR SHAFT";
                sp.OccGroupCode = "SHAFT";
                sp.OccLoadFactor = 0.0;
            }
            else if (HasAny("PUMP", "FIRE PUMP", "مضخات", "طلمبات"))
            {
                sp.Kind = ArchSpaceKind.FirePumpRoom;
                sp.CleanTitle = "FIRE PUMP ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
            }
            else if (HasAny("ELEC", "TRANSFORMER", "SWITCHGEAR", "SERVER", "DATA", "IT ROOM", "UPS", "GEN", "كهرباء", "محول", "مولد", "سيرفر"))
            {
                sp.Kind = ArchSpaceKind.ElectricalRoom;
                sp.CleanTitle = "ELECTRICAL ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
            }
            else if (HasAny("MECH", "AHU", "BOILER", "CHILLER", "KITCHEN", "HVAC", "ميكانيكا", "مطبخ", "تكييف"))
            {
                sp.Kind = ArchSpaceKind.MechanicalRoom;
                sp.CleanTitle = HasAny("KITCHEN", "مطبخ") ? "KITCHEN" : "MECH ROOM";
                sp.OccGroupCode = HasAny("KITCHEN", "مطبخ") ? "A" : "S";
                sp.OccLoadFactor = HasAny("KITCHEN", "مطبخ") ? 18.60 : 27.90;
            }
            else if (HasAny("STORE", "STORAGE", "GARBAGE", "TRASH", "WAREHOUSE", "مخزن", "مستودع", "قمامة"))
            {
                sp.Kind = ArchSpaceKind.StorageRoom;
                sp.CleanTitle = "STORAGE ROOM";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 27.90;
            }
            else if (HasAny("MOSQUE", "PRAYER", "MASJID", "مسجد", "مصلى", "مصلي"))
            {
                sp.Kind = ArchSpaceKind.Mosque;
                sp.CleanTitle = "PRAYER HALL";
                sp.OccGroupCode = "A";
                sp.OccLoadFactor = 0.65;
            }
            else if (HasAny("HALL", "ASSEMBLY", "THEATER", "AUDITORIUM", "DINING", "RESTAURANT", "CAF", "قاعة", "مسرح", "مطعم"))
            {
                sp.Kind = ArchSpaceKind.AssemblyHall;
                sp.CleanTitle = "ASSEMBLY HALL";
                sp.OccGroupCode = "A";
                sp.OccLoadFactor = HasAny("DINING", "RESTAURANT", "CAF", "مطعم") ? 1.40 : 0.65;
            }
            else if (HasAny("HOSPITAL", "PATIENT", "WARD", "CLINIC", "EXAM", "ICU", "ER ", "مستشفى", "عيادة", "مرضى"))
            {
                sp.Kind = ArchSpaceKind.Healthcare;
                sp.CleanTitle = HasAny("CLINIC", "EXAM", "عيادة") ? "CLINIC" : "PATIENT WARD";
                sp.OccGroupCode = "I";
                sp.OccLoadFactor = HasAny("CLINIC", "EXAM", "عيادة") ? 9.30 : 11.10;
            }
            else if (HasAny("CLASS", "SCHOOL", "LAB", "فصل", "مدرسة", "معمل"))
            {
                sp.Kind = ArchSpaceKind.Educational;
                sp.CleanTitle = "CLASSROOM";
                sp.OccGroupCode = "E";
                sp.OccLoadFactor = 1.90;
            }
            else if (HasAny("SHOP", "RETAIL", "MALL", "SHOWROOM", "MARKET", "محل", "معرض", "تجاري"))
            {
                sp.Kind = ArchSpaceKind.Mercantile;
                sp.CleanTitle = "RETAIL AREA";
                sp.OccGroupCode = "M";
                sp.OccLoadFactor = 5.60;
            }
            else if (HasAny("PARKING", "GARAGE", "BASEMENT", "موقف", "جراج", "مواقف", "قبو"))
            {
                sp.Kind = ArchSpaceKind.Parking;
                sp.CleanTitle = "PARKING ZONE";
                sp.OccGroupCode = "S";
                sp.OccLoadFactor = 18.60;
            }
            else if (HasAny("CORRIDOR", "PASSAGE", "HALLWAY", "ممر", "طرقة"))
            {
                sp.Kind = ArchSpaceKind.Corridor;
                sp.CleanTitle = "CORRIDOR";
                sp.OccGroupCode = defaultGroup;
                sp.OccLoadFactor = defaultFactor;
            }
            else if (HasAny("OFFICE", "ADMIN", "MEETING", "CONF", "مكتب", "إدارة", "ادارة", "اجتماعات"))
            {
                sp.Kind = ArchSpaceKind.Office;
                sp.CleanTitle = "OFFICE";
                sp.OccGroupCode = "B";
                sp.OccLoadFactor = HasAny("MEETING", "CONF", "اجتماعات") ? 1.40 : 14.00;
            }
            else if (HasAny("BED", "APT", "HOTEL", "SUITE", "LIVING", "شقة", "غرفة نوم", "فندق"))
            {
                sp.Kind = ArchSpaceKind.Residential;
                sp.CleanTitle = "RESIDENTIAL";
                sp.OccGroupCode = "R";
                sp.OccLoadFactor = 18.60;
            }
            else
            {
                sp.Kind = ArchSpaceKind.GenericLiveRoom;
                string txtTitle = (sp.DetectedText ?? "").Trim();
                if (txtTitle.Length > 20) txtTitle = txtTitle.Substring(0, 20);
                sp.CleanTitle = string.IsNullOrWhiteSpace(txtTitle) ? "SPACE" : txtTitle.ToUpperInvariant();
                sp.OccGroupCode = defaultGroup;
                sp.OccLoadFactor = defaultFactor;
            }
        }

        private static bool IsMepGeneratedLayer(string upperLayer)
        {
            foreach (string p in IgnoredMepPrefixes)
            {
                if (upperLayer.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool LooksLikeDoor(string upperBlock, string upperLayer)
        {
            return upperBlock.Contains("DOOR") || upperBlock.Contains("EXIT") || upperBlock.Contains("باب") ||
                   upperBlock.StartsWith("DR") || upperBlock.StartsWith("D-") || upperBlock.StartsWith("D_") ||
                   upperLayer.Contains("DOOR") || upperLayer.Contains("باب");
        }

        private static bool LooksLikeWallLayer(string upperLayer)
        {
            return upperLayer.Contains("WALL") || upperLayer.Contains("PART") || upperLayer.Contains("جدار") || upperLayer.Contains("حوائط");
        }

        private static string CleanMText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\\P", " ");
            s = Regex.Replace(s, @"\\[A-Za-z][^;]*;", "");
            s = s.Replace("{", "").Replace("}", "");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }
    }
}
