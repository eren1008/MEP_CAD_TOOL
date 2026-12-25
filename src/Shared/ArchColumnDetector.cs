// =============================================================================
//  ArchColumnDetector.cs — كشف الأعمدة الإنشائية من المعماري
//  يستخدم الدوائر، البلوكات، واصطفاف النقاط لاكتشاف الأعمدة
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// بيانات عمود إنشائي مستخرج
    /// </summary>
    public class ExtractedColumn
    {
        public string ColumnId { get; set; }
        public string ColumnTag { get; set; }
        public Point2d Location { get; set; }
        public double DiameterMm { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public string Shape { get; set; } // "Circular", "Rectangular", "Square"
        public string Material { get; set; } // "RC", "Steel", "Composite"
        public string SourceLayer { get; set; }
        public string SourceBlockName { get; set; }
        public double Confidence { get; set; }
        public bool IsStructural { get; set; }
        public bool NeedsReview { get; set; }
    }

    /// <summary>
    /// خيارات كشف الأعمدة
    /// </summary>
    public class ColumnDetectionOptions
    {
        public double MinColumnSizeMm { get; set; } = 200.0;
        public double MaxColumnSizeMm { get; set; } = 1200.0;
        public double GridSnapMm { get; set; } = 100.0;     // سماحية محاذاة الشبكة
        public bool DetectFromCircles { get; set; } = true;
        public bool DetectFromBlocks { get; set; } = true;
        public bool DetectFromRectangles { get; set; } = true;
        public bool DetectGridPattern { get; set; } = true;
        public double MergeDistanceMm { get; set; } = 200.0;  // مسافة دمج الأعمدة المتكررة
    }

    /// <summary>
    /// نتيجة كشف الأعمدة
    /// </summary>
    public class ColumnDetectionResult
    {
        public List<ExtractedColumn> Columns { get; } = new List<ExtractedColumn>();
        public List<Point2d> GridPoints { get; } = new List<Point2d>();
        public double GridSpacingX { get; set; }
        public double GridSpacingY { get; set; }
        public string StatusMessage { get; set; }
        public bool HasErrors { get; set; }
        public int DetectedCount => Columns.Count;
        public int CircularCount => Columns.Count(c => c.Shape == "Circular");
        public int RectangularCount => Columns.Count(c => c.Shape == "Rectangular");
    }

    // =========================================================================
    //  محرك كشف الأعمدة
    // =========================================================================
    public static class ArchColumnDetector
    {
        private const double TOLERANCE = 1e-4;

        /// <summary>
        /// كشف الأعمدة من بيانات DXF
        /// </summary>
        public static ColumnDetectionResult DetectColumns(DxfReadResult dxfData,
            ColumnDetectionOptions options = null)
        {
            var result = new ColumnDetectionResult();
            options = options ?? new ColumnDetectionOptions();

            try
            {
                var candidates = new List<ExtractedColumn>();
                int colNum = 1;

                // 1. كشف من الدوائر (أعمدة دائرية)
                if (options.DetectFromCircles)
                {
                    foreach (var circle in dxfData.Circles)
                    {
                        double diaMm = circle.Diameter;
                        if (diaMm >= options.MinColumnSizeMm && diaMm <= options.MaxColumnSizeMm)
                        {
                            candidates.Add(new ExtractedColumn
                            {
                                ColumnId = $"C{colNum:D3}",
                                ColumnTag = "CIRC",
                                Location = circle.Center,
                                DiameterMm = diaMm,
                                WidthMm = diaMm,
                                HeightMm = diaMm,
                                Shape = "Circular",
                                Material = "RC",
                                SourceLayer = circle.Layer,
                                Confidence = 0.9,
                                IsStructural = true,
                                NeedsReview = false
                            });
                            colNum++;
                        }
                    }
                }

                // 2. كشف من البلوكات
                if (options.DetectFromBlocks)
                {
                    foreach (var block in dxfData.Blocks)
                    {
                        string name = (block.Name ?? "").ToUpperInvariant();
                        if (name.Contains("COL") || name.Contains("COLUMN") || name.Contains("CLMN") ||
                            name.Contains("عمود") || (name.StartsWith("C") && name.Length <= 4))
                        {
                            double sizeMm = EstimateColumnSizeFromBlock(block);
                            if (sizeMm >= options.MinColumnSizeMm && sizeMm <= options.MaxColumnSizeMm)
                            {
                                candidates.Add(new ExtractedColumn
                                {
                                    ColumnId = $"C{colNum:D3}",
                                    ColumnTag = block.Name ?? "COL",
                                    Location = new Point2d(block.InsertPoint.X, block.InsertPoint.Y),
                                    DiameterMm = sizeMm,
                                    WidthMm = sizeMm,
                                    HeightMm = sizeMm,
                                    Shape = sizeMm < 600 ? "Circular" : "Rectangular",
                                    Material = "RC",
                                    SourceLayer = block.Layer,
                                    SourceBlockName = block.Name,
                                    Confidence = 0.85,
                                    IsStructural = true,
                                    NeedsReview = false
                                });
                                colNum++;
                            }
                        }
                    }
                }

                // 3. كشف من المستطيلات (Polylines مستطيلة صغيرة)
                if (options.DetectFromRectangles)
                {
                    foreach (var poly in dxfData.Polylines)
                    {
                        if (!poly.IsClosed || poly.Vertices.Count != 4) continue;
                        double w = poly.Width;
                        double h = poly.Height;
                        double aspectRatio = Math.Max(w, h) / Math.Min(w, h);

                        if (aspectRatio < 2.5 && w >= options.MinColumnSizeMm && w <= options.MaxColumnSizeMm &&
                            h >= options.MinColumnSizeMm && h <= options.MaxColumnSizeMm)
                        {
                            bool alreadyDetected = candidates.Any(c =>
                                c.Location.IsEqualTo(poly.Centroid, new Tolerance(1e-9, options.MergeDistanceMm)));

                            if (!alreadyDetected)
                            {
                                candidates.Add(new ExtractedColumn
                                {
                                    ColumnId = $"C{colNum:D3}",
                                    ColumnTag = "RECT",
                                    Location = poly.Centroid,
                                    WidthMm = w,
                                    HeightMm = h,
                                    DiameterMm = Math.Min(w, h),
                                    Shape = w == h ? "Square" : "Rectangular",
                                    Material = "RC",
                                    SourceLayer = poly.Layer,
                                    Confidence = 0.7,
                                    IsStructural = true,
                                    NeedsReview = true
                                });
                                colNum++;
                            }
                        }
                    }
                }

                // 4. كشف نمط الشبكة (Grid Pattern)
                if (options.DetectGridPattern && candidates.Count >= 4)
                {
                    DetectGridPattern(candidates, result, options);
                }

                // 5. دمج الأعمدة المتكررة
                MergeDuplicateColumns(candidates, options.MergeDistanceMm);

                result.Columns.AddRange(candidates);
                result.StatusMessage = $"تم كشف {result.DetectedCount} عمود ({result.CircularCount} دائري، {result.RectangularCount} مستطيل)";
            }
            catch (Exception ex)
            {
                result.HasErrors = true;
                result.StatusMessage = $"خطأ في كشف الأعمدة: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// تقدير حجم العمود من بيانات البلوك
        /// </summary>
        private static double EstimateColumnSizeFromBlock(DxfBlockData block)
        {
            // من أبعاد البلوك (إذا كان يحتوي الحجم في الاسم)
            string name = (block.Name ?? "").ToUpperInvariant();
            foreach (var part in name.Split('_', '-', ' '))
            {
                if (double.TryParse(part, out double size))
                {
                    if (size > 100 && size < 2000)
                        return size;
                }
            }
            return 500; // افتراضي
        }

        /// <summary>
        /// كشف نمط الشبكة من الأعمدة
        /// </summary>
        private static void DetectGridPattern(List<ExtractedColumn> candidates,
            ColumnDetectionResult result, ColumnDetectionOptions options)
        {
            if (candidates.Count < 4) return;

            // حساب المسافات المتكررة
            var xCoords = candidates.Select(c => c.Location.X).Distinct().OrderBy(x => x).ToList();
            var yCoords = candidates.Select(c => c.Location.Y).Distinct().OrderBy(y => y).ToList();

            // حساب المسافات (Differences)
            var xDiffs = new List<double>();
            var yDiffs = new List<double>();

            for (int i = 1; i < xCoords.Count; i++)
                xDiffs.Add(Math.Abs(xCoords[i] - xCoords[i - 1]));
            for (int i = 1; i < yCoords.Count; i++)
                yDiffs.Add(Math.Abs(yCoords[i] - yCoords[i - 1]));

            // أكثر المسافات تكراراً
            if (xDiffs.Any())
            {
                result.GridSpacingX = FindMostCommon(xDiffs, options.GridSnapMm);
                result.GridPoints.AddRange(candidates.Select(c => c.Location));
            }
            if (yDiffs.Any())
            {
                result.GridSpacingY = FindMostCommon(yDiffs, options.GridSnapMm);
            }
        }

        /// <summary>
        /// إيجاد القيمة الأكثر تكراراً مع سماحية
        /// </summary>
        private static double FindMostCommon(List<double> values, double snapMm)
        {
            if (!values.Any()) return 0;
            var grouped = values.GroupBy(v => Math.Round(v / snapMm) * snapMm)
                                .OrderByDescending(g => g.Count());
            return grouped.First().Key;
        }

        /// <summary>
        /// دمج الأعمدة المتكررة (في نفس الموقع تقريباً)
        /// </summary>
        private static void MergeDuplicateColumns(List<ExtractedColumn> columns, double mergeDistMm)
        {
            for (int i = columns.Count - 1; i >= 0; i--)
            {
                for (int j = i - 1; j >= 0; j--)
                {
                    if (columns[i].Location.IsEqualTo(columns[j].Location, new Tolerance(1e-9, mergeDistMm)))
                    {
                        // الاحتفاظ بالأفضل ثقةً
                        if (columns[i].Confidence > columns[j].Confidence)
                            columns.RemoveAt(j);
                        else
                            columns.RemoveAt(i);
                        break;
                    }
                }
            }
        }
    }
}
