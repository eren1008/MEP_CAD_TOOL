// =============================================================================
//  ArchRoomExtractor.cs — استخراج حدود الغرف من المعماري
//  يحول Polylines إلى Room Boundaries مع حساب Area وCentroid وEdges
//  يدعم غرف معقدة الشكل + كشف الأبواب تلقائياً
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// بيانات غرفة مستخرجة من المعماري
    /// </summary>
    public class ExtractedRoom
    {
        public string RoomId { get; set; }
        public string RoomName { get; set; }
        public string RoomType { get; set; }
        public List<Point2d> Boundary { get; } = new List<Point2d>();
        public List<RoomEdge> Edges { get; } = new List<RoomEdge>();
        public List<DoorLocation> Doors { get; } = new List<DoorLocation>();
        public List<Point2d> ColumnsInside { get; } = new List<Point2d>();
        public double AreaSqm { get; set; }
        public double AreaSqft => AreaSqm * 10.764;
        public Point2d Centroid { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Perimeter { get; set; }
        public double BoundingCircleRadius { get; set; }
        public bool IsValid { get; set; }
        public string ValidationMessage { get; set; }
        public int NumberOfDoors { get; set; }
        public double DoorTotalWidth { get; set; }
        public bool HasColumns { get; set; }
        public bool IsStairwell { get; set; }
        public bool IsElevatorShaft { get; set; }
        public double MinEdgeLength { get; set; }
        public double MaxEdgeLength { get; set; }
    }

    /// <summary>
    /// حافة غرفة (Edge) — جزء من حدود الغرفة
    /// </summary>
    public class RoomEdge
    {
        public Point2d Start { get; set; }
        public Point2d End { get; set; }
        public double Length { get; set; }
        public double AngleDeg { get; set; }
        public string EdgeType { get; set; } // "Wall", "Door", "Column"
        public bool IsOuterBoundary { get; set; } = true;
    }

    /// <summary>
    /// موقع باب في حدود الغرفة
    /// </summary>
    public class DoorLocation
    {
        public Point2d Center { get; set; }
        public double Width { get; set; }
        public double AngleDeg { get; set; }
        public string SwingDirection { get; set; } // "IN", "OUT", "PAIR"
        public string DoorTag { get; set; }
        public RoomEdge ParentEdge { get; set; }
    }

    /// <summary>
    /// خيارات استخراج الغرف
    /// </summary>
    public class RoomExtractionOptions
    {
        public double MinRoomAreaSqm { get; set; } = 2.0;       // أقل مساحة لغرفة صالحة
        public double MaxRoomAreaSqm { get; set; } = 500.0;     // أكبر مساحة
        public double MinDoorWidthMm { get; set; } = 700.0;     // أقل عرض باب
        public double MaxDoorWidthMm { get; set; } = 2000.0;    // أكبر عرض باب
        public double DoorDetectionToleranceMm { get; set; } = 200.0; // سماحية كشف الباب
        public bool AutoDetectDoors { get; set; } = true;
        public bool AutoDetectColumns { get; set; } = true;
        public bool DetectStairwells { get; set; } = true;
        public bool DetectElevatorShafts { get; set; } = true;
        public string[] StairwellKeywords { get; set; } = { "ST", "STAIR", "S", "درج", "سلم" };
        public string[] ElevatorKeywords { get; set; } = { "ELV", "ELEV", "LIFT", "مصعد" };
        public string[] DoorKeywords { get; set; } = { "DR", "DOOR", "D", "باب" };
    }

    /// <summary>
    /// نتيجة استخراج الغرف
    /// </summary>
    public class RoomExtractionResult
    {
        public List<ExtractedRoom> Rooms { get; } = new List<ExtractedRoom>();
        public List<DxfPolylineData> UnassignedPolylines { get; } = new List<DxfPolylineData>();
        public List<DxfBlockData> DetectedDoors { get; } = new List<DxfBlockData>();
        public List<DxfBlockData> DetectedColumns { get; } = new List<DxfBlockData>();
        public List<DxfBlockData> DetectedStairs { get; } = new List<DxfBlockData>();
        public List<DxfBlockData> DetectedElevators { get; } = new List<DxfBlockData>();
        public string StatusMessage { get; set; }
        public bool HasErrors { get; set; }
        public double TotalAreaSqm { get; set; }
        public int ValidRoomCount => Rooms.Count(r => r.IsValid);
        public int InvalidRoomCount => Rooms.Count(r => !r.IsValid);
    }

    // =========================================================================
    //  محرك الاستخراج
    // =========================================================================
    public static class ArchRoomExtractor
    {
        private const double MM_PER_M = 1000.0;
        private const double MM_PER_FT = 304.8;
        private const double TOLERANCE_MM = 5.0; // سماحية 5mm للنقاط المتطابقة

        /// <summary>
        /// استخراج الغرف من بيانات DXF
        /// </summary>
        public static RoomExtractionResult ExtractRooms(DxfReadResult dxfData,
            RoomExtractionOptions options = null)
        {
            var result = new RoomExtractionResult();
            options = options ?? new RoomExtractionOptions();

            try
            {
                // 1. تصفية Polylines الصالحة كحدود غرف
                var roomPolys = dxfData.Polylines
                    .Where(p => p.Vertices.Count >= 3 && p.IsClosed)
                    .Where(p => CalcAreaSqm(p) >= options.MinRoomAreaSqm)
                    .Where(p => CalcAreaSqm(p) <= options.MaxRoomAreaSqm)
                    .OrderByDescending(p => CalcAreaSqm(p))
                    .ToList();

                if (roomPolys.Count == 0)
                {
                    result.StatusMessage = "لم يتم العثور على غرف صالحة. تحقق من أن Polylines مغلقة.";
                    result.HasErrors = true;
                    return result;
                }

                // 2. كشف الأبواب من البلوكات
                var doorBlocks = options.AutoDetectDoors
                    ? DetectDoors(dxfData.Blocks, options)
                    : new List<DxfBlockData>();
                result.DetectedDoors.AddRange(doorBlocks);

                // 3. كشف الأعمدة من البلوكات والدوائر
                var columnBlocks = options.AutoDetectColumns
                    ? DetectColumns(dxfData.Blocks, dxfData.Circles)
                    : new List<DxfBlockData>();
                result.DetectedColumns.AddRange(columnBlocks);

                // 4. كشف السلالم والمصاعد
                if (options.DetectStairwells)
                    result.DetectedStairs.AddRange(DetectByKeyword(dxfData.Blocks, options.StairwellKeywords));
                if (options.DetectElevatorShafts)
                    result.DetectedElevators.AddRange(DetectByKeyword(dxfData.Blocks, options.ElevatorKeywords));

                // 5. تحويل كل Polyline إلى غرفة
                int roomNum = 1;
                foreach (var poly in roomPolys)
                {
                    var room = CreateRoomFromPolyline(poly, roomNum, options, doorBlocks, columnBlocks);
                    result.Rooms.Add(room);
                    roomNum++;
                }

                // 6. تحديد Polylines غير المستخدمة
                var usedHandles = new HashSet<long>(roomPolys.Select(p => p.Handle));
                foreach (var poly in dxfData.Polylines)
                {
                    if (!usedHandles.Contains(poly.Handle))
                        result.UnassignedPolylines.Add(poly);
                }

                // 7. حساب الإحصائيات
                result.TotalAreaSqm = result.Rooms.Sum(r => r.AreaSqm);
                result.StatusMessage = $"تم استخراج {result.ValidRoomCount} غرفة صالحة من أصل {roomPolys.Count} ({result.InvalidRoomCount} غير صالحة)";
            }
            catch (Exception ex)
            {
                result.HasErrors = true;
                result.StatusMessage = $"خطأ في الاستخراج: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// إنشاء غرفة من Polyline واحدة
        /// </summary>
        private static ExtractedRoom CreateRoomFromPolyline(DxfPolylineData poly, int roomNum,
            RoomExtractionOptions options, List<DxfBlockData> allDoors, List<DxfBlockData> allColumns)
        {
            var room = new ExtractedRoom
            {
                RoomId = $"R{roomNum:D3}",
                RoomName = $"Room {roomNum}",
                IsValid = true
            };

            // نسخ الحدود
            room.Boundary.AddRange(poly.Vertices);
            room.Centroid = poly.Centroid;

            // حساب الحواف
            for (int i = 0; i < poly.Vertices.Count; i++)
            {
                var v1 = poly.Vertices[i];
                var v2 = poly.Vertices[(i + 1) % poly.Vertices.Count];
                var edge = new RoomEdge
                {
                    Start = v1,
                    End = v2,
                    Length = v1.GetDistanceTo(v2),
                    AngleDeg = RadToDeg(v1.GetVectorTo(v2).Angle)
                };
                room.Edges.Add(edge);
            }

            // حساب الأبعاد
            double w = poly.MaxX - poly.MinX;
            double h = poly.MaxY - poly.MinY;
            room.Width = Math.Max(w, h);
            room.Height = Math.Min(w, h);
            room.Perimeter = room.Edges.Sum(e => e.Length);
            room.MinEdgeLength = room.Edges.Min(e => e.Length);
            room.MaxEdgeLength = room.Edges.Max(e => e.Length);

            // حساب المساحة
            room.AreaSqm = CalcAreaSqm(poly);

            // نصف قطر الدائرة المحيطة (Convex Hull بسيط)
            room.BoundingCircleRadius = CalcBoundingRadius(room.Boundary);

            // كشف الأبواب على حدود الغرفة
            if (options.AutoDetectDoors)
            {
                var roomDoors = FindDoorsOnRoomBoundary(room, allDoors, options);
                room.Doors.AddRange(roomDoors);
                room.NumberOfDoors = room.Doors.Count;
                room.DoorTotalWidth = room.Doors.Sum(d => d.Width);
            }

            // كشف الأعمدة داخل الغرفة
            if (options.AutoDetectColumns)
            {
                room.ColumnsInside.AddRange(FindColumnsInsideRoom(room, allColumns));
                room.HasColumns = room.ColumnsInside.Count > 0;
            }

            // التحقق من الصلاحية
            ValidateRoom(room, options);
            return room;
        }

        /// <summary>
        /// كشف الأبواب من البلوكات
        /// </summary>
        private static List<DxfBlockData> DetectDoors(List<DxfBlockData> blocks, RoomExtractionOptions options)
        {
            var doors = new List<DxfBlockData>();
            foreach (var block in blocks)
            {
                string name = (block.Name ?? "").ToUpperInvariant();
                string attText = block.Attributes.Values.FirstOrDefault() ?? "";
                if (options.DoorKeywords.Any(k => name.Contains(k.ToUpper()) || attText.ToUpper().Contains(k.ToUpper())))
                {
                    // تقدير عرض الباب من حجم البلوك (إذا كان يحتوي "900" أو "800" في الاسم)
                    double widthMm = 900;
                    foreach (var kw in options.DoorKeywords)
                    {
                        if (name.Contains(kw.ToUpper()))
                        {
                            widthMm = options.MinDoorWidthMm;
                            break;
                        }
                    }
                    doors.Add(block);
                }
            }
            return doors;
        }

        /// <summary>
        /// كشف الأعمدة من البلوكات والدوائر
        /// </summary>
        private static List<DxfBlockData> DetectColumns(List<DxfBlockData> blocks, List<DxfCircleData> circles)
        {
            var columns = new List<DxfBlockData>();
            foreach (var block in blocks)
            {
                string name = (block.Name ?? "").ToUpperInvariant();
                if (name.Contains("COL") || name.Contains("COLUMN") || name.Contains("CLMN") ||
                    name.Contains("عمود") || name.StartsWith("C") && name.Length <= 3)
                {
                    columns.Add(block);
                }
            }
            return columns;
        }

        /// <summary>
        /// كشف كيانات حسب كلمات مفتاحية
        /// </summary>
        private static List<DxfBlockData> DetectByKeyword(List<DxfBlockData> blocks, string[] keywords)
        {
            return blocks
                .Where(b => keywords.Any(kw => (b.Name ?? "").ToUpperInvariant().Contains(kw.ToUpper())))
                .ToList();
        }

        /// <summary>
        /// إيجاد الأبواب على حدود غرفة معينة
        /// </summary>
        private static List<DoorLocation> FindDoorsOnRoomBoundary(ExtractedRoom room,
            List<DxfBlockData> allDoors, RoomExtractionOptions options)
        {
            var doors = new List<DoorLocation>();
            double tolerance = options.DoorDetectionToleranceMm;

            foreach (var doorBlock in allDoors)
            {
                Point2d doorCenter = new Point2d(doorBlock.InsertPoint.X, doorBlock.InsertPoint.Y);
                // فحص ما إذا كان الباب على بعد سماحية من حدود الغرفة
                foreach (var edge in room.Edges)
                {
                    double dist = DistToSegment(doorCenter, edge.Start, edge.End);
                    if (dist <= tolerance)
                    {
                        var door = new DoorLocation
                        {
                            Center = doorCenter,
                            Width = 900, // افتراضي، يمكن تعديله
                            AngleDeg = edge.AngleDeg,
                            ParentEdge = edge
                        };
                        doors.Add(door);
                        break;
                    }
                }
            }
            return doors;
        }

        /// <summary>
        /// إيجاد الأعمدة داخل حدود الغرفة
        /// </summary>
        private static List<Point2d> FindColumnsInsideRoom(ExtractedRoom room, List<DxfBlockData> columns)
        {
            var inside = new List<Point2d>();
            foreach (var col in columns)
            {
                Point2d pt = new Point2d(col.InsertPoint.X, col.InsertPoint.Y);
                if (IsPointInPolygon(pt, room.Boundary))
                    inside.Add(pt);
            }
            return inside;
        }

        /// <summary>
        /// التحقق من صلاحية الغرفة
        /// </summary>
        private static void ValidateRoom(ExtractedRoom room, RoomExtractionOptions options)
        {
            if (room.AreaSqm < options.MinRoomAreaSqm)
            {
                room.IsValid = false;
                room.ValidationMessage = $"المساحة ({room.AreaSqm:0.0} m²) أقل من الحد الأدنى ({options.MinRoomAreaSqm} m²)";
                return;
            }

            if (room.AreaSqm > options.MaxRoomAreaSqm)
            {
                room.IsValid = false;
                room.ValidationMessage = $"المساحة ({room.AreaSqm:0.0} m²) تتجاوز الحد الأقصى ({options.MaxRoomAreaSqm} m²)";
                return;
            }

            if (room.Boundary.Count < 3)
            {
                room.IsValid = false;
                room.ValidationMessage = "الغرفة تحتاج 3 نقاط على الأقل";
                return;
            }

            if (room.NumberOfDoors == 0 && !room.IsStairwell && !room.IsElevatorShaft)
            {
                room.IsValid = false;
                room.ValidationMessage = "لا يوجد أبواب مكتشفة";
            }
        }

        // =====================================================================
        //  دوال حسابية مساعدة
        // =====================================================================

        /// <summary>
        /// حساب مساحة Polyline بالمتر المربع
        /// </summary>
        public static double CalcAreaSqm(DxfPolylineData poly)
        {
            if (poly.Vertices.Count < 3) return 0.0;
            // Shoelace Formula
            double areaMm2 = 0;
            int n = poly.Vertices.Count;
            for (int i = 0; i < n; i++)
            {
                var v1 = poly.Vertices[i];
                var v2 = poly.Vertices[(i + 1) % n];
                areaMm2 += v1.X * v2.Y - v2.X * v1.Y;
            }
            areaMm2 = Math.Abs(areaMm2) / 2.0;
            return areaMm2 / (MM_PER_M * MM_PER_M);
        }

        /// <summary>
        /// حساب نصف قطر الدائرة المحيطة بالغرفة
        /// </summary>
        public static double CalcBoundingRadius(List<Point2d> boundary)
        {
            if (boundary.Count < 2) return 0;
            // أقصى مسافة بين أي نقطتين (تقريب Convex Hull)
            double maxDist = 0;
            for (int i = 0; i < boundary.Count; i++)
                for (int j = i + 1; j < boundary.Count; j++)
                    maxDist = Math.Max(maxDist, boundary[i].GetDistanceTo(boundary[j]));
            return maxDist / 2.0;
        }

        /// <summary>
        /// فحص ما إذا كانت النقطة داخل مضلع (Ray Casting)
        /// </summary>
        public static bool IsPointInPolygon(Point2d pt, List<Point2d> polygon)
        {
            if (polygon.Count < 3) return false;
            bool inside = false;
            int n = polygon.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var vi = polygon[i];
                var vj = polygon[j];
                if ((vi.Y > pt.Y) != (vj.Y > pt.Y) &&
                    pt.X < (vj.X - vi.X) * (pt.Y - vi.Y) / (vj.Y - vi.Y) + vi.X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>
        /// حساب المسافة من نقطة إلى مقطع مستقيم
        /// </summary>
        public static double DistToSegment(Point2d p, Point2d a, Point2d b)
        {
            Vector2d ab = b - a;
            Vector2d ap = p - a;
            double t = ap.DotProduct(ab) / (ab.Length * ab.Length);
            t = Math.Max(0, Math.Min(1, t));
            Point2d closest = a + ab * t;
            return p.GetDistanceTo(closest);
        }

        /// <summary>
        /// تحويل راديان إلى درجة
        /// </summary>
        private static double RadToDeg(double rad)
        {
            return rad * 180.0 / Math.PI;
        }

        // =====================================================================
        //  استخراج غرف من الرسم الحالي في AutoCAD
        // =====================================================================

        /// <summary>
        /// استخراج الغرف من الرسم الحالي
        /// </summary>
        public static RoomExtractionResult ExtractRoomsFromCurrentDrawing(RoomExtractionOptions options = null)
        {
            options = options ?? new RoomExtractionOptions();
            var dxfResult = ArchDxfReader.ReadFromActiveDocument();

            if (!dxfResult.Success)
            {
                return new RoomExtractionResult
                {
                    StatusMessage = dxfResult.ErrorMessage ?? "فشل قراءة الرسم",
                    HasErrors = true
                };
            }

            return ExtractRooms(dxfResult, options);
        }
    }
}
