// =============================================================================
//  ArchDoorExtractor.cs — استخراج الأبواب من المعماري
//  يستخدم كلاً من البلوكات والنصوص والخطوط لكشف الأبواب
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// بيانات باب مستخرج
    /// </summary>
    public class ExtractedDoor
    {
        public string DoorId { get; set; }
        public string DoorTag { get; set; }
        public string DoorType { get; set; } // "Single", "Double", "Sliding", "Revolving"
        public Point2d Location { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public double AngleDeg { get; set; }
        public string SwingDirection { get; set; } // "IN", "OUT", "PAIR", "SLIDING"
        public string HostWallLayer { get; set; }
        public string HostRoomId { get; set; }
        public string HostRoomName { get; set; }
        public bool IsFireRated { get; set; }
        public string FireRating { get; set; } // "FD30", "FD60", "FD90", "FD120"
        public string SourceLayer { get; set; }
        public string SourceBlockName { get; set; }
        public double Confidence { get; set; } // 0.0 - 1.0
        public bool NeedsReview { get; set; }
    }

    /// <summary>
    /// خيارات كشف الأبواب
    /// </summary>
    public class DoorExtractionOptions
    {
        public double MinWidthMm { get; set; } = 600.0;
        public double MaxWidthMm { get; set; } = 2400.0;
        public double MinHeightMm { get; set; } = 1800.0;
        public double MaxHeightMm { get; set; } = 3000.0;
        public double SearchRadiusMm { get; set; } = 500.0;
        public bool DetectFromBlocks { get; set; } = true;
        public bool DetectFromLines { get; set; } = true;
        public bool DetectFromText { get; set; } = true;
        public string[] DoorKeywords { get; set; } = {
            "DR", "DOOR", "D", "باب", "ب", "DR1", "DR2", "DR3",
            "SD", "SLIDING", "FD", "FIRE", "ELV", "ELEV", "LIFT", "مصعد"
        };
        public string[] WidthPatterns { get; set; } = { "800", "900", "1000", "1200" };
    }

    /// <summary>
    /// نتيجة استخراج الأبواب
    /// </summary>
    public class DoorExtractionResult
    {
        public List<ExtractedDoor> Doors { get; } = new List<ExtractedDoor>();
        public List<DxfBlockData> UnprocessedBlocks { get; } = new List<DxfBlockData>();
        public List<DxfLineData> UnprocessedLines { get; } = new List<DxfLineData>();
        public string StatusMessage { get; set; }
        public bool HasErrors { get; set; }
        public int DetectedCount => Doors.Count;
        public int NeedsReviewCount => Doors.Count(d => d.NeedsReview);
        public int FireRatedCount => Doors.Count(d => d.IsFireRated);
    }

    // =========================================================================
    //  محرك استخراج الأبواب
    // =========================================================================
    public static class ArchDoorExtractor
    {
        /// <summary>
        /// استخراج الأبواب من بيانات DXF
        /// </summary>
        public static DoorExtractionResult ExtractDoors(DxfReadResult dxfData,
            RoomExtractionResult rooms = null, DoorExtractionOptions options = null)
        {
            var result = new DoorExtractionResult();
            options = options ?? new DoorExtractionOptions();

            try
            {
                int doorNum = 1;

                // 1. كشف من البلوكات
                if (options.DetectFromBlocks)
                {
                    foreach (var block in dxfData.Blocks)
                    {
                        if (IsDoorBlock(block, options))
                        {
                            var door = CreateDoorFromBlock(block, doorNum, options);
                            result.Doors.Add(door);
                            doorNum++;
                        }
                        else
                        {
                            result.UnprocessedBlocks.Add(block);
                        }
                    }
                }

                // 2. كشف من الخطوط (أبواب بدون بلوكات)
                if (options.DetectFromLines)
                {
                    var lineDoors = DetectDoorsFromLines(dxfData.Lines, rooms, options);
                    foreach (var door in lineDoors)
                    {
                        door.DoorId = $"D{doorNum:D3}";
                        result.Doors.Add(door);
                        doorNum++;
                    }
                }

                // 3. كشف من النصوص
                if (options.DetectFromText)
                {
                    var textDoors = DetectDoorsFromText(dxfData.Texts, dxfData.Blocks, options);
                    foreach (var door in textDoors)
                    {
                        if (!result.Doors.Any(d => d.Location.IsEqualTo(door.Location, new Tolerance(1e-9, 0.1))))
                        {
                            door.DoorId = $"D{doorNum:D3}";
                            result.Doors.Add(door);
                            doorNum++;
                        }
                    }
                }

                // 4. ربط الأبواب بالغرف
                if (rooms != null && rooms.Rooms.Any())
                {
                    foreach (var door in result.Doors)
                    {
                        var hostRoom = rooms.Rooms.FirstOrDefault(r =>
                            ArchRoomExtractor.IsPointInPolygon(door.Location, r.Boundary));
                        if (hostRoom != null)
                        {
                            door.HostRoomId = hostRoom.RoomId;
                            door.HostRoomName = hostRoom.RoomName;
                        }
                    }
                }

                result.StatusMessage = $"تم كشف {result.Doors.Count} باب ({result.FireRatedCount} مقاومة حريق، {result.NeedsReviewCount} تحتاج مراجعة)";
            }
            catch (Exception ex)
            {
                result.HasErrors = true;
                result.StatusMessage = $"خطأ في كشف الأبواب: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// فحص ما إذا كان البلوك يمثل باباً
        /// </summary>
        private static bool IsDoorBlock(DxfBlockData block, DoorExtractionOptions options)
        {
            string name = (block.Name ?? "").ToUpperInvariant();
            return options.DoorKeywords.Any(kw => name.Contains(kw.ToUpper()));
        }

        /// <summary>
        /// إنشاء باب من بيانات بلوك
        /// </summary>
        private static ExtractedDoor CreateDoorFromBlock(DxfBlockData block, int doorNum, DoorExtractionOptions options)
        {
            var door = new ExtractedDoor
            {
                DoorId = $"D{doorNum:D3}",
                DoorTag = block.Name ?? "DOOR",
                SourceBlockName = block.Name,
                SourceLayer = block.Layer,
                Location = new Point2d(block.InsertPoint.X, block.InsertPoint.Y),
                AngleDeg = block.RotationDeg,
                Confidence = 0.8,
                NeedsReview = false
            };

            // تقدير العرض من حجم البلوك
            door.WidthMm = Math.Abs(block.ScaleX) * 900; // افتراضي 900mm
            door.HeightMm = 2100; // ارتفاع باب قياسي

            // فحص المقاومة للحريق
            string upperName = (block.Name ?? "").ToUpperInvariant();
            if (upperName.Contains("FD30")) { door.IsFireRated = true; door.FireRating = "FD30"; }
            else if (upperName.Contains("FD60")) { door.IsFireRated = true; door.FireRating = "FD60"; }
            else if (upperName.Contains("FD90")) { door.IsFireRated = true; door.FireRating = "FD90"; }
            else if (upperName.Contains("FD120")) { door.IsFireRated = true; door.FireRating = "FD120"; }
            else if (upperName.Contains("FD")) { door.IsFireRated = true; door.FireRating = "FD"; }

            // فحص نوع الباب
            if (upperName.Contains("SLID") || upperName.Contains("COIL"))
            {
                door.DoorType = "Sliding";
                door.SwingDirection = "SLIDING";
            }
            else if (upperName.Contains("PAIR") || upperName.Contains("DBL") || door.WidthMm > 1500)
            {
                door.DoorType = "Double";
                door.SwingDirection = "PAIR";
            }
            else if (upperName.Contains("REV"))
            {
                door.DoorType = "Revolving";
                door.SwingDirection = "REVOLVE";
            }
            else
            {
                door.DoorType = "Single";
                door.SwingDirection = "IN";
            }

            // علامة تحتاج مراجعة
            if (door.WidthMm < options.MinWidthMm || door.WidthMm > options.MaxWidthMm)
                door.NeedsReview = true;

            return door;
        }

        /// <summary>
        /// كشف أبواب من الخطوط المستقيمة
        /// </summary>
        private static List<ExtractedDoor> DetectDoorsFromLines(List<DxfLineData> lines,
            RoomExtractionResult rooms, DoorExtractionOptions options)
        {
            var doors = new List<ExtractedDoor>();
            var processed = new HashSet<long>();

            // البحث عن أزواج خطوط متوازية (فتحة باب بين جدارين)
            for (int i = 0; i < lines.Count; i++)
            {
                if (processed.Contains(lines[i].Handle)) continue;
                for (int j = i + 1; j < lines.Count; j++)
                {
                    if (processed.Contains(lines[j].Handle)) continue;

                    double dist = DistToLine(lines[i], lines[j]);
                    double lenI = lines[i].Length;
                    double lenJ = lines[j].Length;

                    // خطان متوازيان على بعد باب تقريباً
                    if (dist >= options.MinWidthMm - 100 && dist <= options.MaxWidthMm + 100 &&
                        Math.Abs(lenI - lenJ) < 200 && lenI > 500)
                    {
                        var midI = MidPoint(lines[i].StartPoint, lines[i].EndPoint);
                        var midJ = MidPoint(lines[j].StartPoint, lines[j].EndPoint);

                        var door = new ExtractedDoor
                        {
                            DoorId = $"D-DETECTED",
                            DoorTag = "DOOR-LINE",
                            DoorType = "Single",
                            Location = new Point2d((midI.X + midJ.X) / 2, (midI.Y + midJ.Y) / 2),
                            WidthMm = Math.Round(dist, 0),
                            HeightMm = 2100,
                            AngleDeg = lines[i].AngleDeg,
                            SwingDirection = "IN",
                            SourceLayer = lines[i].Layer,
                            Confidence = 0.4,
                            NeedsReview = true
                        };

                        doors.Add(door);
                        processed.Add(lines[i].Handle);
                        processed.Add(lines[j].Handle);
                    }
                }
            }

            return doors;
        }

        /// <summary>
        /// كشف أبواب من النصوص القريبة من الفتحات
        /// </summary>
        private static List<ExtractedDoor> DetectDoorsFromText(List<DxfTextData> texts,
            List<DxfBlockData> blocks, DoorExtractionOptions options)
        {
            var doors = new List<ExtractedDoor>();
            foreach (var text in texts)
            {
                string upperText = (text.Text ?? "").ToUpperInvariant();
                if (options.DoorKeywords.Any(kw => upperText.Contains(kw.ToUpper())))
                {
                    var door = new ExtractedDoor
                    {
                        DoorId = "D-TXT",
                        DoorTag = text.Text.Trim(),
                        DoorType = "Unknown",
                        Location = text.Position,
                        WidthMm = options.MinWidthMm,
                        HeightMm = text.Height * 1000,
                        AngleDeg = text.RotationDeg,
                        SourceLayer = text.Layer,
                        Confidence = 0.5,
                        NeedsReview = true
                    };
                    doors.Add(door);
                }
            }
            return doors;
        }

        // =====================================================================
        //  دوال مساعدة
        // =====================================================================

        private static double DistToLine(DxfLineData l1, DxfLineData l2)
        {
            // متوسط المسافة بين الخطوط المتوازية
            double d1 = DistPointToLine(l1.StartPoint, l2.StartPoint, l2.EndPoint);
            double d2 = DistPointToLine(l1.EndPoint, l2.StartPoint, l2.EndPoint);
            return (d1 + d2) / 2.0;
        }

        private static double DistPointToLine(Point2d pt, Point2d a, Point2d b)
        {
            return ArchRoomExtractor.DistToSegment(pt, a, b);
        }

        private static Point2d MidPoint(Point2d a, Point2d b)
        {
            return new Point2d((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
        }
    }
}
