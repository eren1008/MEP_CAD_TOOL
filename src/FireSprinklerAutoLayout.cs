using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

namespace HvacDuctPlugin
{
    public class SprinklerGridCalculation
    {
        public double RoomAreaM2 { get; set; }
        public double BoxWidthM { get; set; }
        public double BoxHeightM { get; set; }
        public double WallOffsetCm { get; set; }
        public double WallOffsetXCm { get; set; }
        public double WallOffsetYCm { get; set; }
        public double WallDistXM => WallOffsetXCm / 100.0;
        public double WallDistYM => WallOffsetYCm / 100.0;

        public int Cols { get; set; }
        public int Rows { get; set; }
        public double ActualSxM { get; set; }
        public double ActualSyM { get; set; }

        public List<Point2d> Points { get; set; } = new List<Point2d>();
        public List<List<Point2d>> RowGroups { get; set; } = new List<List<Point2d>>();

        public int TotalCount => Points.Count;
        public bool TooManySprinklers { get; set; }
        public long EstimatedGridCount { get; set; }
        public double CoveragePerSprinklerM2 => TotalCount > 0 ? RoomAreaM2 / TotalCount : 0.0;
        public double CellAreaM2 => (ActualSxM > 0.01 && ActualSyM > 0.01) ? (ActualSxM * ActualSyM) : CoveragePerSprinklerM2;
    }

    public enum FirePipeLabelUnit
    {
        Inch = 0,
        Millimeters = 1,
        Both = 2
    }

    public class SprinklerLayoutOptions
    {
        public string HazardName { get; set; } = "Ordinary Hazard";
        public double MaxAllowedAreaM2 { get; set; } = 12.1;
        public double MaxAllowedSpacingM { get; set; } = 4.6;
        public double WallOffsetCm { get; set; } = 40.0;
        public double MaxSpacingXM { get; set; } = 3.4;
        public double MaxSpacingYM { get; set; } = 3.3;
        public SprinklerType SpkType { get; set; } = SprinklerType.PEND;
        public double PipeElevationMm { get; set; } = 3100.0;
        public bool ShowCoverageCircles { get; set; } = false;
        public bool AutoDrawPipes { get; set; } = true;
        public bool DoubleLinePipes { get; set; } = false;
        public bool InsertSummaryBox { get; set; } = true;

        // Multi-Riser Equal Split & 3-Tier Hydraulic Tree (Feed Main -> Sub-Mains every 10-20m -> Branch Lines)
        public int RiserCount { get; set; } = 1;
        public double SubMainSpacingM { get; set; } = 15.0;
        public double MinSubMainDnMm { get; set; } = 0.0;  // 0=Auto Schedule (1"..6"), 80=Min 3", 65=Min 2.5"
        public int SplitAxisMode { get; set; } = 0;        // 0=Auto, 1=Vertical (L/R), 2=Horizontal (B/T)
        public bool PlaceZcvAndTdv { get; set; } = true;
        public double MmPerDrawingUnit { get; set; } = 1.0;
        public string DrawingUnitLabel { get; set; } = "mm";
        public FirePipeLabelUnit PipeLabelUnit { get; set; } = FirePipeLabelUnit.Inch;
        public bool LabelEveryPipeSegment { get; set; } = true;

        // Multi-Polyline / Multi-Zone support
        public bool RisersPerPolyline { get; set; } = true;
        public List<int> PerPolylineRiserCounts { get; set; } = new List<int>();

        // Obstacles & Column Blocks (قراءة الأعمدة كبلوك مرة واحدة + حواجز اختيارية)
        public bool AutoReadColumnBlocks { get; set; } = false;
        public int ColumnBlockMatchMode { get; set; } = 0; // 0=Same Block Name, 1=Same Layer, 2=Window Select All
        public bool UseObstacles { get; set; } = false;
        public int ObstacleCount { get; set; } = 0;
        public double ObstacleClearanceMm { get; set; } = 250.0;

        // Non-rectangular / Angled Polyline alignment & strict inside-boundary pipe routing
        public bool AlignToPolylineAngle { get; set; } = true;
        public bool StrictInsidePolylineRouting { get; set; } = true;
    }

    public class FireObstacleZone
    {
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double AreaM2 { get; set; }
        public bool IsColumn { get; set; }
    }

    /// <summary>
    /// محرك الحساب الهندسي لشبكة الرشاشات داخل أي Polyline مغلق (مستطيل أو غير منتظم)
    /// </summary>
    public static class SprinklerPolygonCalculator
    {
        public static List<Point2d> ExtractPolygonPoints(DbPolyline pl)
        {
            var pts = new List<Point2d>();
            int n = pl.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                Point2d p1 = pl.GetPoint2dAt(i);
                pts.Add(p1);

                double bulge = pl.GetBulgeAt(i);
                if (Math.Abs(bulge) > 1e-6 && (i < n - 1 || pl.Closed))
                {
                    int nextIdx = (i + 1) % n;
                    CircularArc2d arc = pl.GetArcSegment2dAt(i);
                    Point2d[] samples = arc.GetSamplePoints(10);
                    for (int k = 1; k < samples.Length - 1; k++)
                        pts.Add(samples[k]);
                }
            }
            return pts;
        }

        public static double ComputeAreaM2(List<Point2d> poly)
        {
            if (poly.Count < 3) return 0.0;
            double sum = 0.0;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % poly.Count];
                sum += (a.X * b.Y) - (b.X * a.Y);
            }
            return Math.Abs(sum) * 0.5 / 1_000_000.0; // mm^2 -> m^2
        }

        public static void GetBounds(List<Point2d> poly, out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = double.MaxValue;
            minY = double.MaxValue;
            maxX = double.MinValue;
            maxY = double.MinValue;
            foreach (Point2d p in poly)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        public static bool IsPointInsideOrNearBoundary(Point2d pt, List<Point2d> poly)
        {
            // Ray casting algorithm + small tolerance so points right on offset boundary pass cleanly
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;

                bool intersect = ((yi > pt.Y) != (yj > pt.Y)) &&
                    (pt.X < (xj - xi) * (pt.Y - yi) / ((yj - yi) == 0 ? 1e-9 : (yj - yi)) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        public static double DistanceToEdgesMm(Point2d pt, List<Point2d> poly)
        {
            double minDist = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double d = PointToSegmentDist(pt, a, b);
                if (d < minDist) minDist = d;
            }
            return minDist;
        }

        /// <summary>
        /// يكتشف الزاوية السائدة لأطول أضلاع الـ Polyline (بوحدة الراديان ضمن [-45°, +45°)) لمحاذاة الشبكة والمواسير للأشكال المائلة وغير القائمة
        /// </summary>
        public static double DetectDominantEdgeAngleRad(List<Point2d> poly)
        {
            if (poly == null || poly.Count < 3) return 0.0;
            var binWeight = new Dictionary<int, double>();
            var binSumSin = new Dictionary<int, double>();
            var binSumCos = new Dictionary<int, double>();

            int n = poly.Count;
            double quarterPi = Math.PI * 0.25;
            double halfPi = Math.PI * 0.5;

            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-4) continue;

                double ang = Math.Atan2(dy, dx);
                while (ang >= quarterPi) ang -= halfPi;
                while (ang < -quarterPi) ang += halfPi;

                int bin = (int)Math.Round((ang * 180.0 / Math.PI) * 2.0);
                if (!binWeight.ContainsKey(bin))
                {
                    binWeight[bin] = 0.0;
                    binSumSin[bin] = 0.0;
                    binSumCos[bin] = 0.0;
                }
                binWeight[bin] += len;
                binSumSin[bin] += len * Math.Sin(ang * 4.0);
                binSumCos[bin] += len * Math.Cos(ang * 4.0);
            }

            if (binWeight.Count == 0) return 0.0;
            int bestBin = binWeight.OrderByDescending(kv => kv.Value).First().Key;
            double avgAng = Math.Atan2(binSumSin[bestBin], binSumCos[bestBin]) * 0.25;
            if (Math.Abs(avgAng) < (0.6 * Math.PI / 180.0)) return 0.0;
            return avgAng;
        }

        private static double PointToSegmentDist(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq < 1e-9) return p.GetDistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq));
            double px = a.X + t * dx;
            double py = a.Y + t * dy;
            double ex = p.X - px;
            double ey = p.Y - py;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        /// <summary>
        /// التوزيع الدقيق بالمسافات التي أدخلها المستخدم (Exact User Sx × Sy بدون فرض تقليص إجباري)
        /// ثم حساب مسافات الجدران الناتجة تلقائياً (Wall X و Wall Y) بدقة ملليمترية!
        /// </summary>
        public static SprinklerGridCalculation ComputeGridExactSpacing(
            List<Point2d> poly,
            double userSxM,
            double userSyM)
        {
            GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);

            double widthMm = Math.Max(200.0, maxX - minX);
            double heightMm = Math.Max(200.0, maxY - minY);
            double areaM2 = ComputeAreaM2(poly);

            double exactSxMm = Math.Max(300.0, userSxM * 1000.0);
            double exactSyMm = Math.Max(300.0, userSyM * 1000.0);

            int nx = Math.Max(1, (int)Math.Ceiling(widthMm / exactSxMm));
            double wallXMm = (widthMm - (nx - 1) * exactSxMm) * 0.5;
            while (nx > 1 && wallXMm < 100.0)
            {
                nx--;
                wallXMm = (widthMm - (nx - 1) * exactSxMm) * 0.5;
            }
            if (nx == 1) wallXMm = widthMm * 0.5;

            int ny = Math.Max(1, (int)Math.Ceiling(heightMm / exactSyMm));
            double wallYMm = (heightMm - (ny - 1) * exactSyMm) * 0.5;
            while (ny > 1 && wallYMm < 100.0)
            {
                ny--;
                wallYMm = (heightMm - (ny - 1) * exactSyMm) * 0.5;
            }
            if (ny == 1) wallYMm = heightMm * 0.5;

            var calc = new SprinklerGridCalculation
            {
                RoomAreaM2 = areaM2,
                BoxWidthM = widthMm / 1000.0,
                BoxHeightM = heightMm / 1000.0,
                WallOffsetXCm = wallXMm / 10.0,
                WallOffsetYCm = wallYMm / 10.0,
                WallOffsetCm = Math.Max(wallXMm, wallYMm) / 10.0,
                Cols = nx,
                Rows = ny,
                ActualSxM = nx > 1 ? exactSxMm / 1000.0 : widthMm / 1000.0,
                ActualSyM = ny > 1 ? exactSyMm / 1000.0 : heightMm / 1000.0
            };

            long estGrid = (long)nx * ny;
            calc.EstimatedGridCount = estGrid;
            if (estGrid > 15000)
            {
                calc.TooManySprinklers = true;
                return calc;
            }

            for (int r = 0; r < ny; r++)
            {
                double y = minY + wallYMm + (r * exactSyMm);
                var rowPts = new List<Point2d>();

                for (int c = 0; c < nx; c++)
                {
                    double x = minX + wallXMm + (c * exactSxMm);
                    var pt = new Point2d(x, y);

                    if (IsPointInsideOrNearBoundary(pt, poly))
                    {
                        calc.Points.Add(pt);
                        rowPts.Add(pt);
                    }
                }

                if (rowPts.Count > 0)
                    calc.RowGroups.Add(rowPts);
            }

            if (calc.Points.Count == 0 && poly.Count > 0)
            {
                Point2d center = new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                if (!IsPointInsideOrNearBoundary(center, poly))
                    center = new Point2d(poly.Average(p => p.X), poly.Average(p => p.Y));
                calc.Points.Add(center);
                calc.RowGroups.Add(new List<Point2d> { center });
                calc.Cols = 1;
                calc.Rows = 1;
            }

            return calc;
        }

        /// <summary>
        /// التوزيع الهندسي الدقيق للرشاشات (Exact User Sx × Sy) بمحاذاة زاوية المبنى الفعلية (1°–180°)
        /// وبوعي كامل بوحدة الرسم (mm / cm / m) حتى تنتظم صفوف الرشاشات مع محاور الممر والجدران!
        /// </summary>
        public static SprinklerGridCalculation ComputeGridExactSpacingAligned(
            List<Point2d> poly,
            double userSxM,
            double userSyM,
            double angleRad,
            double mmPerDrwUnit = 1.0)
        {
            if (poly == null || poly.Count < 3)
                return new SprinklerGridCalculation();

            double scale = mmPerDrwUnit > 1e-6 ? (1.0 / mmPerDrwUnit) : 1.0; // mm -> drawing units
            if (Math.Abs(angleRad) < (0.8 * Math.PI / 180.0) && Math.Abs(mmPerDrwUnit - 1.0) < 1e-4)
                return ComputeGridExactSpacing(poly, userSxM, userSyM);

            // تدوير المضلع إلى إحداثيات المبنى المحلية (-angleRad)
            double cx = poly.Average(p => p.X);
            double cy = poly.Average(p => p.Y);
            double cosM = Math.Cos(-angleRad), sinM = Math.Sin(-angleRad);
            double cosP = Math.Cos(angleRad), sinP = Math.Sin(angleRad);

            var localPoly = new List<Point2d>(poly.Count);
            foreach (var p in poly)
            {
                double dx = p.X - cx, dy = p.Y - cy;
                localPoly.Add(new Point2d(dx * cosM - dy * sinM, dx * sinM + dy * cosM));
            }

            GetBounds(localPoly, out double minX, out double minY, out double maxX, out double maxY);
            double widthDrw = Math.Max(200.0 * scale, maxX - minX);
            double heightDrw = Math.Max(200.0 * scale, maxY - minY);
            double widthMm = widthDrw * mmPerDrwUnit;
            double heightMm = heightDrw * mmPerDrwUnit;
            double areaM2 = ComputeAreaM2(localPoly) * (mmPerDrwUnit * mmPerDrwUnit);

            double exactSxDrw = Math.Max(300.0, userSxM * 1000.0) * scale;
            double exactSyDrw = Math.Max(300.0, userSyM * 1000.0) * scale;
            double minWallDrw = 100.0 * scale;

            int nx = Math.Max(1, (int)Math.Ceiling(widthDrw / exactSxDrw));
            double wallXDrw = (widthDrw - (nx - 1) * exactSxDrw) * 0.5;
            while (nx > 1 && wallXDrw < minWallDrw)
            {
                nx--;
                wallXDrw = (widthDrw - (nx - 1) * exactSxDrw) * 0.5;
            }
            if (nx == 1) wallXDrw = widthDrw * 0.5;

            int ny = Math.Max(1, (int)Math.Ceiling(heightDrw / exactSyDrw));
            double wallYDrw = (heightDrw - (ny - 1) * exactSyDrw) * 0.5;
            while (ny > 1 && wallYDrw < minWallDrw)
            {
                ny--;
                wallYDrw = (heightDrw - (ny - 1) * exactSyDrw) * 0.5;
            }
            if (ny == 1) wallYDrw = heightDrw * 0.5;

            var calc = new SprinklerGridCalculation
            {
                RoomAreaM2 = areaM2,
                BoxWidthM = widthMm / 1000.0,
                BoxHeightM = heightMm / 1000.0,
                WallOffsetXCm = (wallXDrw * mmPerDrwUnit) / 10.0,
                WallOffsetYCm = (wallYDrw * mmPerDrwUnit) / 10.0,
                WallOffsetCm = Math.Max(wallXDrw, wallYDrw) * mmPerDrwUnit / 10.0,
                Cols = nx,
                Rows = ny,
                ActualSxM = nx > 1 ? (exactSxDrw * mmPerDrwUnit) / 1000.0 : widthMm / 1000.0,
                ActualSyM = ny > 1 ? (exactSyDrw * mmPerDrwUnit) / 1000.0 : heightMm / 1000.0
            };

            Point2d ToWorld(double lx, double ly) =>
                new Point2d(cx + lx * cosP - ly * sinP, cy + lx * sinP + ly * cosP);

            long estGrid = (long)nx * ny;
            calc.EstimatedGridCount = estGrid;
            if (estGrid > 15000)
            {
                calc.TooManySprinklers = true;
                return calc;
            }

            for (int r = 0; r < ny; r++)
            {
                double ly = minY + wallYDrw + (r * exactSyDrw);
                var rowPts = new List<Point2d>();
                for (int c = 0; c < nx; c++)
                {
                    double lx = minX + wallXDrw + (c * exactSxDrw);
                    var lpt = new Point2d(lx, ly);
                    if (IsPointInsideOrNearBoundary(lpt, localPoly))
                    {
                        Point2d wpt = ToWorld(lx, ly);
                        calc.Points.Add(wpt);
                        rowPts.Add(wpt);
                    }
                }
                if (rowPts.Count > 0)
                    calc.RowGroups.Add(rowPts);
            }

            if (calc.Points.Count == 0)
            {
                Point2d center = ToWorld((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                if (!IsPointInsideOrNearBoundary(center, poly))
                    center = new Point2d(cx, cy);
                calc.Points.Add(center);
                calc.RowGroups.Add(new List<Point2d> { center });
                calc.Cols = 1;
                calc.Rows = 1;
            }

            return calc;
        }

        /// <summary>
        /// حساب شبكة الرشاشات من مسافتي Sx و Sy فقط مع حساب مسافة الجدار تلقائياً (<= Sx/2 و Sy/2) وضمان أعداد صحيحة بدون كسور
        /// </summary>
        public static SprinklerGridCalculation ComputeGridAutoOffset(
            List<Point2d> poly,
            double maxSpacingXM,
            double maxSpacingYM)
        {
            GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);

            double widthMm = Math.Max(200.0, maxX - minX);
            double heightMm = Math.Max(200.0, maxY - minY);
            double areaM2 = ComputeAreaM2(poly);

            double maxSxMm = Math.Max(1000.0, maxSpacingXM * 1000.0);
            double maxSyMm = Math.Max(1000.0, maxSpacingYM * 1000.0);

            int nx = Math.Max(1, (int)Math.Ceiling(widthMm / maxSxMm));
            int ny = Math.Max(1, (int)Math.Ceiling(heightMm / maxSyMm));

            double actualSxMm = widthMm / nx;
            double actualSyMm = heightMm / ny;
            double autoOffXMm = Math.Max(100.0, actualSxMm * 0.5);
            double autoOffYMm = Math.Max(100.0, actualSyMm * 0.5);

            var calc = new SprinklerGridCalculation
            {
                RoomAreaM2 = areaM2,
                BoxWidthM = widthMm / 1000.0,
                BoxHeightM = heightMm / 1000.0,
                WallOffsetXCm = autoOffXMm / 10.0,
                WallOffsetYCm = autoOffYMm / 10.0,
                WallOffsetCm = Math.Min(autoOffXMm, autoOffYMm) / 10.0,
                Cols = nx,
                Rows = ny,
                ActualSxM = actualSxMm / 1000.0,
                ActualSyM = actualSyMm / 1000.0
            };

            for (int r = 0; r < ny; r++)
            {
                double y = minY + autoOffYMm + (r * actualSyMm);
                var rowPts = new List<Point2d>();

                for (int c = 0; c < nx; c++)
                {
                    double x = minX + autoOffXMm + (c * actualSxMm);
                    var pt = new Point2d(x, y);

                    if (IsPointInsideOrNearBoundary(pt, poly))
                    {
                        calc.Points.Add(pt);
                        rowPts.Add(pt);
                    }
                }

                if (rowPts.Count > 0)
                    calc.RowGroups.Add(rowPts);
            }

            if (calc.Points.Count == 0 && poly.Count > 0)
            {
                Point2d center = new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                if (!IsPointInsideOrNearBoundary(center, poly))
                    center = new Point2d(poly.Average(p => p.X), poly.Average(p => p.Y));
                calc.Points.Add(center);
                calc.RowGroups.Add(new List<Point2d> { center });
                calc.Cols = 1;
                calc.Rows = 1;
            }

            return calc;
        }

        public static SprinklerGridCalculation ComputeGrid(
            List<Point2d> poly,
            double wallOffsetCm,
            double maxSpacingXM,
            double maxSpacingYM)
        {
            if (wallOffsetCm <= 0.0)
                return ComputeGridAutoOffset(poly, maxSpacingXM, maxSpacingYM);

            GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);

            double widthMm = Math.Max(1.0, maxX - minX);
            double heightMm = Math.Max(1.0, maxY - minY);
            double areaM2 = ComputeAreaM2(poly);

            double offsetMm = Math.Max(100.0, wallOffsetCm * 10.0);
            double maxSxMm = Math.Max(1000.0, maxSpacingXM * 1000.0);
            double maxSyMm = Math.Max(1000.0, maxSpacingYM * 1000.0);

            double effX = widthMm - (2.0 * offsetMm);
            double effY = heightMm - (2.0 * offsetMm);

            int nx;
            double actualSxMm;
            double startX;
            if (effX <= 50.0)
            {
                nx = 1;
                actualSxMm = 0.0;
                startX = (minX + maxX) * 0.5;
            }
            else
            {
                nx = Math.Max(2, (int)Math.Ceiling(effX / maxSxMm) + 1);
                actualSxMm = effX / (nx - 1);
                startX = minX + offsetMm;
            }

            int ny;
            double actualSyMm;
            double startY;
            if (effY <= 50.0)
            {
                ny = 1;
                actualSyMm = 0.0;
                startY = (minY + maxY) * 0.5;
            }
            else
            {
                ny = Math.Max(2, (int)Math.Ceiling(effY / maxSyMm) + 1);
                actualSyMm = effY / (ny - 1);
                startY = minY + offsetMm;
            }

            var calc = new SprinklerGridCalculation
            {
                RoomAreaM2 = areaM2,
                BoxWidthM = widthMm / 1000.0,
                BoxHeightM = heightMm / 1000.0,
                WallOffsetCm = wallOffsetCm,
                Cols = nx,
                Rows = ny,
                ActualSxM = actualSxMm / 1000.0,
                ActualSyM = actualSyMm / 1000.0
            };

            double minEdgeAllowance = offsetMm * 0.85;

            for (int r = 0; r < ny; r++)
            {
                double y = startY + (r * actualSyMm);
                var rowPts = new List<Point2d>();

                for (int c = 0; c < nx; c++)
                {
                    double x = startX + (c * actualSxMm);
                    var pt = new Point2d(x, y);

                    if (IsPointInsideOrNearBoundary(pt, poly) && DistanceToEdgesMm(pt, poly) >= minEdgeAllowance)
                    {
                        calc.Points.Add(pt);
                        rowPts.Add(pt);
                    }
                }

                if (rowPts.Count > 0)
                    calc.RowGroups.Add(rowPts);
            }

            return calc;
        }

        /// <summary>
        /// جدول مقاسات مواسير الرشاشات القياسي حسب NFPA 13 (Ordinary Hazard Pipe Schedule)
        /// </summary>
        public static double GetNfpaPipeDn(int sprinklerCount)
        {
            return GetNfpaPipeDn(sprinklerCount, "Ordinary Hazard");
        }

        /// <summary>
        /// جدول مقاسات مواسير الرشاشات حسب NFPA 13 Pipe Schedule لكل درجة خطورة (Light / Ordinary / Extra Hazard)
        /// </summary>
        public static double GetNfpaPipeDn(int sprinklerCount, string hazardName)
        {
            string h = (hazardName ?? "").ToUpperInvariant();
            if (h.Contains("LIGHT"))
            {
                // NFPA 13 Light Hazard Steel Pipe Schedule
                if (sprinklerCount <= 2) return 25.0;    // 1"
                if (sprinklerCount <= 3) return 32.0;    // 1-1/4"
                if (sprinklerCount <= 5) return 40.0;    // 1-1/2"
                if (sprinklerCount <= 10) return 50.0;   // 2"
                if (sprinklerCount <= 30) return 65.0;   // 2-1/2"
                if (sprinklerCount <= 60) return 80.0;   // 3"
                if (sprinklerCount <= 100) return 100.0; // 4"
                return 150.0;                            // 6"
            }
            if (h.Contains("EXTRA"))
            {
                // NFPA 13 Extra Hazard Steel Pipe Schedule
                if (sprinklerCount <= 1) return 25.0;    // 1"
                if (sprinklerCount <= 2) return 32.0;    // 1-1/4"
                if (sprinklerCount <= 5) return 40.0;    // 1-1/2"
                if (sprinklerCount <= 8) return 50.0;    // 2"
                if (sprinklerCount <= 15) return 65.0;   // 2-1/2"
                if (sprinklerCount <= 27) return 80.0;   // 3"
                if (sprinklerCount <= 55) return 100.0;  // 4"
                if (sprinklerCount <= 90) return 125.0;  // 5"
                return 150.0;                            // 6"
            }

            return GetUserSchedulePipeDn(sprinklerCount);
        }

        /// <summary>
        /// جدول مقاسات المواسير المعتمد حسب عدد الرشاشات بالترتيب الدقيق:
        /// 1-2: 1" (25mm) | 3-4: 1.25" (32mm) | 5: 1.5" (40mm) | 6-10: 2" (50mm) |
        /// 11-20: 2.5" (65mm) | 21-40: 3" (80mm) | 41-100: 4" (100mm) | >100: 6" (150mm)
        /// </summary>
        public static double GetUserSchedulePipeDn(int sprinklerCount)
        {
            if (sprinklerCount <= 2) return 25.0;    // 1"   (25 mm)
            if (sprinklerCount <= 4) return 32.0;    // 1.25"(32 mm)
            if (sprinklerCount <= 5) return 40.0;    // 1.5" (40 mm)
            if (sprinklerCount <= 10) return 50.0;   // 2"   (50 mm)
            if (sprinklerCount <= 20) return 65.0;   // 2.5" (65 mm)
            if (sprinklerCount <= 40) return 80.0;   // 3"   (80 mm)
            if (sprinklerCount <= 100) return 100.0; // 4"   (100 mm)
            return 150.0;                            // 6"   (150 mm)
        }
    }

    /// <summary>
    /// نافذة WPF التفاعلية لحساب وتوزيع الرشاشات لحظياً (تدعم Polyline واحد أو عدة مناطق/مخططات + تعدد الصواعد + التفريع كل 10–20 م)
    /// </summary>
    public class SprinklerLayoutDialog : Window
    {
        private readonly List<List<Point2d>> _polylines;
        private double _mmPerDrwUnit;
        private readonly ComboBox _cmbUnit;
        private readonly ComboBox _cmbHazard;
        private readonly ComboBox _cmbMultiZoneMode;
        private readonly TextBlock _lblRiserPrompt;
        private readonly TextBox _txtRiserCount;
        private readonly TextBox _txtSubMainSpacing;
        private readonly ComboBox _cmbSubMainDn;
        private readonly ComboBox _cmbPipeLabelUnit;
        private readonly ComboBox _cmbSplitMode;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtTargetArea;
        private readonly ComboBox _cmbSpkType;
        private readonly TextBox _txtPipeElv;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkPipes;
        private readonly CheckBox _chkDoubleLine;
        private readonly CheckBox _chkZcvTdv;
        private readonly CheckBox _chkSummary;
        private readonly CheckBox _chkAlignAngle;
        private readonly CheckBox _chkAutoColBlocks;
        private readonly ComboBox _cmbColMatchMode;
        private readonly CheckBox _chkUseObstacles;
        private readonly TextBox _txtObstacleCount;
        private readonly TextBox _txtObstacleClearance;
        private readonly Button _btnGenerate;

        private readonly TextBlock _lblArea;
        private readonly TextBlock _lblCount;
        private readonly TextBlock _lblRiserPlan;
        private readonly TextBlock _lblSpacing;
        private readonly TextBlock _lblCoverage;
        private readonly TextBlock _lblStatus;

        private bool _updating;

        public SprinklerLayoutOptions SelectedOptions { get; private set; }
        public SprinklerGridCalculation LatestCalculation { get; private set; }
        public List<SprinklerGridCalculation> LatestCalculations { get; private set; } = new List<SprinklerGridCalculation>();

        public SprinklerLayoutDialog(List<Point2d> poly, double mmPerDrwUnit = 1.0)
            : this(new List<List<Point2d>> { poly }, mmPerDrwUnit)
        {
        }

        public SprinklerLayoutDialog(List<List<Point2d>> polylines, double mmPerDrwUnit = 1.0)
        {
            _polylines = (polylines != null && polylines.Count > 0)
                ? polylines
                : new List<List<Point2d>>();
            _mmPerDrwUnit = mmPerDrwUnit > 1e-6 ? mmPerDrwUnit : 1.0;
            SelectedOptions = new SprinklerLayoutOptions();
            bool isMulti = _polylines.Count > 1;

            Title = isMulti
                ? $"Auto Sprinkler Layout — {_polylines.Count} Zones / Polylines (NFPA 13 / SBC 801)"
                : "Auto Sprinkler Network Layout — Multi-Riser & 3-Tier Tree (NFPA 13 / SBC 801)";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            MinWidth = 560;
            MinHeight = 600;
            MaxHeight = Math.Max(700, SystemParameters.WorkArea.Height * 0.92);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new SolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dockRoot = new DockPanel { LastChildFill = true };

            var btnBarBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 12, 16, 12)
            };
            DockPanel.SetDock(btnBarBorder, Dock.Bottom);

            var btnBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _btnGenerate = new Button
            {
                Content = "Next — Pick Riser(s) & Draw (تحديد الصواعد والرسم)",
                Width = 360,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(210, 45, 45)),
                Foreground = WpfBrushes.White,
                FontSize = 13.0,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnGenerate.Click += OnGenerateClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 95,
                Height = 38,
                Background = new SolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                FontSize = 13,
                BorderThickness = new Thickness(0),
                IsCancel = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnBar.Children.Add(_btnGenerate);
            btnBar.Children.Add(btnCancel);
            btnBarBorder.Child = btnBar;
            dockRoot.Children.Add(btnBarBorder);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

            root.Children.Add(new TextBlock
            {
                Text = isMulti
                    ? $"Fire Sprinkler Auto-Layout — {_polylines.Count} Selected Zones / Polylines"
                    : "Fire Sprinkler Auto-Layout — Multi-Riser Equal Split & Sub-Mains",
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 110, 110)),
                Margin = new Thickness(0, 0, 0, 3)
            });

            _lblArea = new TextBlock
            {
                FontSize = 12.0,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_lblArea);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(275) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int row = 0;

            _cmbUnit = new ComboBox { Height = 26 };
            _cmbUnit.Items.Add("Millimeters — mm (1 m = 1000 CAD units)");
            _cmbUnit.Items.Add("Centimeters — cm (1 m = 100 CAD units)");
            _cmbUnit.Items.Add("Meters — m (1 m = 1 CAD unit)");
            _cmbUnit.SelectedIndex = Math.Abs(_mmPerDrwUnit - 1000.0) < 1.0 ? 2 : (Math.Abs(_mmPerDrwUnit - 10.0) < 0.5 ? 1 : 0);
            _cmbUnit.SelectionChanged += OnUnitChanged;
            AddFormRow(grid, row++, "Drawing Unit (وحدة رسم اللوحة):", _cmbUnit);

            _cmbHazard = new ComboBox { Height = 26 };
            _cmbHazard.Items.Add("Ordinary Hazard (Max 12.1 m², Smax 4.6m)");
            _cmbHazard.Items.Add("Light Hazard (Max 18.6 m², Smax 4.6m)");
            _cmbHazard.Items.Add("Extra Hazard (Max 9.3 m², Smax 3.7m)");
            _cmbHazard.Items.Add("Custom");
            _cmbHazard.SelectedIndex = 0;
            _cmbHazard.SelectionChanged += OnHazardChanged;
            AddFormRow(grid, row++, "Hazard Class (درجة الخطورة):", _cmbHazard);

            if (isMulti)
            {
                _cmbMultiZoneMode = new ComboBox { Height = 26 };
                _cmbMultiZoneMode.Items.Add("Per Polyline — كل منطقة تُقسَّم بصواعدها المستقلة (موصى به)");
                _cmbMultiZoneMode.Items.Add("Shared Total — صواعد مشتركة تقسّم الإجمالي بالتساوي");
                _cmbMultiZoneMode.SelectedIndex = 0;
                _cmbMultiZoneMode.SelectionChanged += OnMultiZoneModeChanged;
                AddFormRow(grid, row++, "Multi-Zone Mode (نظام توزيع المناطق):", _cmbMultiZoneMode);
            }

            string initRiserText = ComputeRecommendedRiserText();
            _txtRiserCount = MakeInputBox(initRiserText);
            _txtRiserCount.Background = new SolidColorBrush(WpfColor.FromRgb(58, 34, 34));
            _txtRiserCount.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(235, 95, 95));
            _txtRiserCount.FontWeight = FontWeights.Bold;
            _lblRiserPrompt = AddFormRow(
                grid,
                row++,
                isMulti
                    ? "Risers per Polyline (لكل منطقة، أو 2,1):"
                    : "Number of Fire Risers (عدد الصواعد 1-6):",
                _txtRiserCount);

            _txtSubMainSpacing = MakeInputBox("15.0");
            _txtSubMainSpacing.Background = new SolidColorBrush(WpfColor.FromRgb(34, 48, 64));
            _txtSubMainSpacing.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(105, 175, 240));
            AddFormRow(grid, row++, "Sub-Main Spacing (مسافة التفريعة كل 10-20 م):", _txtSubMainSpacing);

            _cmbSubMainDn = new ComboBox { Height = 26 };
            _cmbSubMainDn.Items.Add("Auto Pipe Schedule (تدرّج حسب الجدول: 1\" حتى 6\" / 25–150mm)");
            _cmbSubMainDn.Items.Add("Min 3\" (80mm) Sub-Mains → Branch Lines");
            _cmbSubMainDn.Items.Add("Min 2.5\" (65mm) Sub-Mains → Branch Lines");
            _cmbSubMainDn.SelectedIndex = 0;
            AddFormRow(grid, row++, "Sub-Main Sizing (تحجيم التفريعة الرئيسية):", _cmbSubMainDn);

            _cmbPipeLabelUnit = new ComboBox { Height = 26 };
            _cmbPipeLabelUnit.Items.Add("Inch — بالبوصة (Ø1\", Ø1.25\", Ø1.5\", Ø2\", Ø2.5\", Ø3\", Ø4\", Ø6\")");
            _cmbPipeLabelUnit.Items.Add("Millimeters — بالمليمتر (Ø25mm, Ø32mm, Ø40mm, Ø50mm, Ø65mm, Ø80mm, Ø100mm, Ø150mm)");
            _cmbPipeLabelUnit.Items.Add("Both — بالبوصة والمليمتر معاً (Ø2\" / 50mm)");
            _cmbPipeLabelUnit.SelectedIndex = 0;
            AddFormRow(grid, row++, "Pipe Size Label (كتابة القطر فوق الماسورة):", _cmbPipeLabelUnit);

            _cmbSplitMode = new ComboBox { Height = 26 };
            _cmbSplitMode.Items.Add("Auto — حسب مواقع الصواعد / أطول ضلع");
            _cmbSplitMode.Items.Add("Vertical Split — تقسيم رأسي (يمين / يسار)");
            _cmbSplitMode.Items.Add("Horizontal Split — تقسيم أفقي (أعلى / أسفل)");
            _cmbSplitMode.SelectedIndex = 0;
            AddFormRow(grid, row++, "Zone Split Axis (اتجاه تقسيم الصواعد):", _cmbSplitMode);

            var targetRowPanel = new DockPanel();
            var btnFit = new Button
            {
                Content = "Auto-Fit",
                Width = 75,
                Height = 26,
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(50, 115, 185)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0)
            };
            DockPanel.SetDock(btnFit, Dock.Right);
            btnFit.Click += OnAutoFitClick;
            _txtTargetArea = MakeInputBox("11.0");
            targetRowPanel.Children.Add(btnFit);
            targetRowPanel.Children.Add(_txtTargetArea);
            AddFormRow(grid, row++, "Target Area / Sprinkler (m²):", targetRowPanel);

            _txtMaxSx = MakeInputBox("3.35");
            AddFormRow(grid, row++, "Max Spacing X (m):", _txtMaxSx);

            _txtMaxSy = MakeInputBox("3.30");
            AddFormRow(grid, row++, "Max Spacing Y (m):", _txtMaxSy);

            _cmbSpkType = new ComboBox { Height = 26 };
            _cmbSpkType.Items.Add("Pendent (PEND)");
            _cmbSpkType.Items.Add("Upright (UPR)");
            _cmbSpkType.Items.Add("Sidewall (SW)");
            _cmbSpkType.SelectedIndex = 0;
            AddFormRow(grid, row++, "Sprinkler Head Type:", _cmbSpkType);

            _txtPipeElv = MakeInputBox("3100");
            AddFormRow(grid, row++, "Main & Branch Elevation CL (mm):", _txtPipeElv);

            root.Children.Add(grid);

            var chkPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 10) };
            _chkPipes = MakeCheckBox("Auto-Draw 3-Tier Network (Riser → Feed Main → Sub-Mains every 10–20m → Branches)", true);
            _chkDoubleLine = MakeCheckBox("Draw Pipes as Double-Line (إلغاء التحديد = Single-Line أحمر نظيف بالأقطار)", false);
            _chkZcvTdv = MakeCheckBox("Place ZCV on each Riser Feed Main & TDV DN25 at Farthest Sprinkler", true);
            _chkCoverage = MakeCheckBox("Show Sprinkler Coverage Circles", false);
            _chkAlignAngle = MakeCheckBox("Respect Non-Rectangular Polyline & Auto-Align Angle (احترام حدود الأشكال غير القائمة والانحراف معها)", true);
            _chkSummary = MakeCheckBox("Insert Multi-Riser Calculation & Zone Schedule Box", true);
            chkPanel.Children.Add(_chkPipes);
            chkPanel.Children.Add(_chkDoubleLine);
            chkPanel.Children.Add(_chkZcvTdv);
            chkPanel.Children.Add(_chkAlignAngle);
            chkPanel.Children.Add(_chkCoverage);
            chkPanel.Children.Add(_chkSummary);
            root.Children.Add(chkPanel);

            // بند الأعمدة كبلوك مرة واحدة + الحواجز الاختيارية داخل الـ Polyline
            var obsBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(42, 34, 24)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(225, 160, 60)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var obsStack = new StackPanel();
            obsStack.Children.Add(new TextBlock
            {
                Text = "🚧 الأعمدة كبلوك والحواجز / Column Blocks & Obstacles (اختياري)",
                FontWeight = FontWeights.Bold,
                FontSize = 12.2,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 200, 95)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _chkAutoColBlocks = MakeCheckBox("قراءة الأعمدة كبلوك مرة واحدة (يفكّك بلوك الأعمدة المجمّع أو يقرأ كل البلوكات المطابقة داخل الـ Polyline)", false);
            obsStack.Children.Add(_chkAutoColBlocks);

            var obsGrid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            obsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            obsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbColMatchMode = new ComboBox { Height = 26, IsEnabled = false };
            _cmbColMatchMode.Items.Add("Same Block Name — كل الأعمدة بنفس اسم البلوك (ضغطة واحدة)");
            _cmbColMatchMode.Items.Add("Same Layer — كل البلوكات على نفس طبقة العمود (ضغطة واحدة)");
            _cmbColMatchMode.Items.Add("Window Select All — تحديد كل الأعمدة والحواجز بنافذة واحدة");
            _cmbColMatchMode.SelectedIndex = 0;
            AddFormRow(obsGrid, 0, "طريقة قراءة الأعمدة (Column Mode):", _cmbColMatchMode);

            _chkUseObstacles = MakeCheckBox("حواجز إضافية بالعدد (مناور / غرف / فتحات — Polyline أو Circle أو Block)", false);
            obsStack.Children.Add(obsGrid);
            obsStack.Children.Add(_chkUseObstacles);

            var obsGrid2 = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            obsGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            obsGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _txtObstacleCount = MakeInputBox("1");
            _txtObstacleCount.IsEnabled = false;
            AddFormRow(obsGrid2, 0, "عدد الحواجز الإضافية (1-50):", _txtObstacleCount);

            _txtObstacleClearance = MakeInputBox("250");
            _txtObstacleClearance.IsEnabled = false;
            AddFormRow(obsGrid2, 1, "مسافة الأمان حول العمود/الحاجز (mm):", _txtObstacleClearance);

            obsStack.Children.Add(obsGrid2);
            obsBorder.Child = obsStack;
            root.Children.Add(obsBorder);

            var resBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(36, 42, 52)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(75, 90, 110)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 4)
            };

            var resStack = new StackPanel();
            resStack.Children.Add(new TextBlock
            {
                Text = "Live Calculation Preview (النتيجة المباشرة وتقسيم الصواعد قبل الرسم)",
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 5)
            });

            _lblCount = MakeResultLine(13.2, FontWeights.Bold, WpfBrushes.White);
            _lblRiserPlan = MakeResultLine(12.0, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(125, 225, 255)));
            _lblSpacing = MakeResultLine(11.8, FontWeights.Normal, new SolidColorBrush(WpfColor.FromRgb(210, 230, 250)));
            _lblCoverage = MakeResultLine(11.8, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(140, 235, 175)));
            _lblStatus = MakeResultLine(11.8, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(130, 230, 140)));

            resStack.Children.Add(_lblCount);
            resStack.Children.Add(_lblRiserPlan);
            resStack.Children.Add(_lblSpacing);
            resStack.Children.Add(_lblCoverage);
            resStack.Children.Add(_lblStatus);
            resBorder.Child = resStack;
            root.Children.Add(resBorder);

            scroll.Content = root;
            dockRoot.Children.Add(scroll);
            Content = dockRoot;

            _txtMaxSx.TextChanged += (s, e) => RecalculateLive();
            _txtMaxSy.TextChanged += (s, e) => RecalculateLive();
            _txtRiserCount.TextChanged += (s, e) => RecalculateLive();
            _txtSubMainSpacing.TextChanged += (s, e) => RecalculateLive();
            _chkPipes.Checked += (s, e) => UpdateGenerateButtonLabel();
            _chkPipes.Unchecked += (s, e) => UpdateGenerateButtonLabel();
            Action syncObsControls = () =>
            {
                bool colOn = _chkAutoColBlocks.IsChecked == true;
                bool obsOn = _chkUseObstacles.IsChecked == true;
                _cmbColMatchMode.IsEnabled = colOn;
                _txtObstacleCount.IsEnabled = obsOn;
                _txtObstacleClearance.IsEnabled = colOn || obsOn;
                UpdateGenerateButtonLabel();
            };
            _chkAutoColBlocks.Checked += (s, e) => syncObsControls();
            _chkAutoColBlocks.Unchecked += (s, e) => syncObsControls();
            _chkUseObstacles.Checked += (s, e) => syncObsControls();
            _chkUseObstacles.Unchecked += (s, e) => syncObsControls();
            _chkAlignAngle.Checked += (s, e) => RecalculateLive();
            _chkAlignAngle.Unchecked += (s, e) => RecalculateLive();

            UpdateGenerateButtonLabel();
            RecalculateLive();
        }

        private bool IsPerPolylineMode => _polylines.Count <= 1 || _cmbMultiZoneMode == null || _cmbMultiZoneMode.SelectedIndex == 0;

        private string ComputeRecommendedRiserText()
        {
            if (_polylines.Count == 0) return "1";
            double sqScale = _mmPerDrwUnit * _mmPerDrwUnit;
            if (!IsPerPolylineMode)
            {
                double totalA = _polylines.Sum(p => SprinklerPolygonCalculator.ComputeAreaM2(p) * sqScale);
                int totR = Math.Max(1, Math.Min(12, (int)Math.Ceiling(totalA / 4831.0)));
                return totR.ToString(CultureInfo.InvariantCulture);
            }

            var recs = new List<int>();
            foreach (var pl in _polylines)
            {
                double a = SprinklerPolygonCalculator.ComputeAreaM2(pl) * sqScale;
                recs.Add(Math.Max(1, Math.Min(6, (int)Math.Ceiling(a / 4831.0))));
            }
            if (recs.All(v => v == recs[0]))
                return recs[0].ToString(CultureInfo.InvariantCulture);
            return string.Join(",", recs.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        }

        private List<int> ParsePerPolylineRiserCounts(string text, int polyCount)
        {
            var list = new List<int>(polyCount);
            string raw = (text ?? "").Trim();
            if (raw.Contains(",") || raw.Contains("/") || raw.Contains(";"))
            {
                string[] toks = raw.Split(new[] { ',', '/', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int lastVal = 1;
                for (int i = 0; i < polyCount; i++)
                {
                    if (i < toks.Length && int.TryParse(toks[i].Trim(), out int v) && v >= 1)
                        lastVal = Math.Max(1, Math.Min(6, v));
                    list.Add(lastVal);
                }
                return list;
            }

            int single = Math.Max(1, Math.Min(6, (int)Math.Round(ParseDouble(raw, 1.0))));
            for (int i = 0; i < polyCount; i++) list.Add(single);
            return list;
        }

        private void OnMultiZoneModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_lblRiserPrompt != null)
            {
                _lblRiserPrompt.Text = IsPerPolylineMode
                    ? "Risers per Polyline (لكل منطقة، أو 2,1):"
                    : "Total Fire Risers (إجمالي الصواعد 1-12):";
            }
            _updating = true;
            if (_txtRiserCount != null)
                _txtRiserCount.Text = ComputeRecommendedRiserText();
            _updating = false;
            RecalculateLive();
        }

        private void UpdateGenerateButtonLabel()
        {
            if (_btnGenerate == null) return;
            bool hasObs = (_chkUseObstacles != null && _chkUseObstacles.IsChecked == true) || (_chkAutoColBlocks != null && _chkAutoColBlocks.IsChecked == true);
            if (_chkPipes.IsChecked == true)
            {
                if (hasObs)
                    _btnGenerate.Content = "Next — Pick Obstacles, Risers & Draw (تحديد الحواجز والصواعد)";
                else
                    _btnGenerate.Content = _polylines.Count > 1
                        ? $"Next — Pick Risers for {_polylines.Count} Zones (تحديد الصواعد والرسم)"
                        : "Next — Pick Riser(s) & Draw (تحديد الصواعد والرسم)";
            }
            else
            {
                _btnGenerate.Content = hasObs
                    ? "Next — Pick Obstacles & Draw Sprinklers (تحديد الحواجز والرشاشات)"
                    : (_polylines.Count > 1
                        ? $"Draw Sprinklers in {_polylines.Count} Zones (رسم الرشاشات فقط)"
                        : "Draw Sprinkler Heads Only (رسم الرشاشات فقط)");
            }
        }

        private TextBlock AddFormRow(Grid g, int row, string label, UIElement control)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });

            var tb = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(220, 226, 234))
            };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);
            g.Children.Add(tb);

            if (control is FrameworkElement fe)
                fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return tb;
        }

        private static TextBox MakeInputBox(string text)
        {
            return new TextBox
            {
                Text = text,
                Height = 26,
                Padding = new Thickness(6, 2, 6, 2),
                Background = new SolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
                Foreground = WpfBrushes.White,
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(85, 98, 118)),
                FontSize = 12.5
            };
        }

        private static CheckBox MakeCheckBox(string text, bool isChecked)
        {
            return new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(225, 232, 240)),
                FontSize = 12,
                Margin = new Thickness(0, 3, 0, 3)
            };
        }

        private static TextBlock MakeResultLine(double size, FontWeight weight, Brush brush)
        {
            return new TextBlock
            {
                FontSize = size,
                FontWeight = weight,
                Foreground = brush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        private void OnUnitChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_cmbUnit == null) return;
            _mmPerDrwUnit = _cmbUnit.SelectedIndex == 2 ? 1000.0 : (_cmbUnit.SelectedIndex == 1 ? 10.0 : 1.0);
            _updating = true;
            if (_txtRiserCount != null)
                _txtRiserCount.Text = ComputeRecommendedRiserText();
            _updating = false;
            RecalculateLive();
        }

        private void OnHazardChanged(object sender, SelectionChangedEventArgs e)
        {
            _updating = true;
            switch (_cmbHazard.SelectedIndex)
            {
                case 0:
                    SelectedOptions.HazardName = "Ordinary Hazard";
                    SelectedOptions.MaxAllowedAreaM2 = 12.1;
                    SelectedOptions.MaxAllowedSpacingM = 4.6;
                    _txtTargetArea.Text = "11.0";
                    _txtMaxSx.Text = "3.35";
                    _txtMaxSy.Text = "3.30";
                    break;
                case 1:
                    SelectedOptions.HazardName = "Light Hazard";
                    SelectedOptions.MaxAllowedAreaM2 = 18.6;
                    SelectedOptions.MaxAllowedSpacingM = 4.6;
                    _txtTargetArea.Text = "16.0";
                    _txtMaxSx.Text = "4.00";
                    _txtMaxSy.Text = "4.00";
                    break;
                case 2:
                    SelectedOptions.HazardName = "Extra Hazard";
                    SelectedOptions.MaxAllowedAreaM2 = 9.3;
                    SelectedOptions.MaxAllowedSpacingM = 3.7;
                    _txtTargetArea.Text = "8.8";
                    _txtMaxSx.Text = "3.00";
                    _txtMaxSy.Text = "2.95";
                    break;
                default:
                    SelectedOptions.HazardName = "Custom";
                    SelectedOptions.MaxAllowedAreaM2 = 21.0;
                    SelectedOptions.MaxAllowedSpacingM = 4.6;
                    break;
            }
            _updating = false;
            RecalculateLive();
        }

        private void OnAutoFitClick(object sender, RoutedEventArgs e)
        {
            double targetArea = ParseDouble(_txtTargetArea.Text, 11.0);
            if (targetArea < 2.0) targetArea = 2.0;
            double side = Math.Min(SelectedOptions.MaxAllowedSpacingM, Math.Sqrt(targetArea));

            _updating = true;
            _txtMaxSx.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _txtMaxSy.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _updating = false;
            RecalculateLive();
        }

        private static double NormalizeSpacingMeters(double rawVal)
        {
            if (rawVal >= 100.0) return rawVal / 1000.0;
            return rawVal;
        }

        private static string FormatEqualSplit(int total, int nR)
        {
            int count = Math.Max(1, nR);
            int b = total / count;
            int rem = total % count;
            var ps = new List<string>(count);
            for (int idx = 0; idx < count; idx++)
                ps.Add((b + (idx < rem ? 1 : 0)).ToString(CultureInfo.InvariantCulture));
            return string.Join("+", ps);
        }

        private void RecalculateLive()
        {
            if (_updating || _polylines.Count == 0) return;

            double maxSx = NormalizeSpacingMeters(ParseDouble(_txtMaxSx.Text, 3.35));
            double maxSy = NormalizeSpacingMeters(ParseDouble(_txtMaxSy.Text, 3.30));
            double subSpM = Math.Max(6.0, Math.Min(30.0, ParseDouble(_txtSubMainSpacing.Text, 15.0)));

            double stepXCad = (maxSx * 1000.0) / _mmPerDrwUnit;
            double stepYCad = (maxSy * 1000.0) / _mmPerDrwUnit;
            string unitTag = Math.Abs(_mmPerDrwUnit - 1000.0) < 1.0 ? "m" : (Math.Abs(_mmPerDrwUnit - 10.0) < 0.5 ? "cm" : "mm");

            LatestCalculations = new List<SprinklerGridCalculation>(_polylines.Count);
            bool anyTooMany = false;
            long maxEst = 0;
            bool alignAngle = _chkAlignAngle == null || _chkAlignAngle.IsChecked == true;
            foreach (var pl in _polylines)
            {
                double polyAng = alignAngle ? SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(pl) : 0.0;
                var gc = SprinklerPolygonCalculator.ComputeGridExactSpacingAligned(pl, maxSx, maxSy, polyAng, _mmPerDrwUnit);
                LatestCalculations.Add(gc);
                if (gc.TooManySprinklers)
                {
                    anyTooMany = true;
                    if (gc.EstimatedGridCount > maxEst) maxEst = gc.EstimatedGridCount;
                }
            }
            LatestCalculation = LatestCalculations[0];

            double totalAreaM2 = LatestCalculations.Sum(x => x.RoomAreaM2);
            int totalSpks = LatestCalculations.Sum(x => x.TotalCount);

            if (_polylines.Count == 1)
            {
                SprinklerPolygonCalculator.GetBounds(_polylines[0], out double pMinX, out double pMinY, out double pMaxX, out double pMaxY);
                double rawW = pMaxX - pMinX;
                double rawH = pMaxY - pMinY;
                _lblArea.Text = $"Polyline: {rawW:0.#} × {rawH:0.#} CAD ({unitTag})  →  Real: {LatestCalculation.BoxWidthM:0.00} m × {LatestCalculation.BoxHeightM:0.00} m  |  Area: {LatestCalculation.RoomAreaM2:0.00} m²";
            }
            else
            {
                _lblArea.Text = $"Selected {_polylines.Count} Polylines ({unitTag})  |  Combined Area: {totalAreaM2:0.0} m²  |  Total Sprinklers: {totalSpks} Nos";
            }

            if (anyTooMany)
            {
                _lblCount.Text = $"⚠️ الوحدة غير مطابقة! الشبكة ستنتج {maxEst:N0}+ رشاش";
                _lblRiserPlan.Text = $"الخطوة الحالية: {stepXCad:0.#} × {stepYCad:0.#} وحدة رسم — غيّر (Drawing Unit) بالأعلى إلى mm أو cm أو m!";
                _lblSpacing.Text = "";
                _lblCoverage.Text = "";
                _lblStatus.Text = "Status: BLOCKED — اختر وحدة الرسم الصحيحة بالأعلى قبل الرسم";
                _lblStatus.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 105, 105));
                if (_btnGenerate != null) _btnGenerate.IsEnabled = false;
                return;
            }
            if (_btnGenerate != null) _btnGenerate.IsEnabled = true;

            double maxZoneArea = SelectedOptions.HazardName.ToUpperInvariant().Contains("EXTRA") ? 2323.0 : 4831.0;
            var warnings = new List<string>();

            if (_polylines.Count == 1)
            {
                var c = LatestCalculation;
                int nRisers = Math.Max(1, Math.Min(6, (int)Math.Round(ParseDouble(_txtRiserCount.Text, 1.0))));
                double areaPerRiser = c.RoomAreaM2 / nRisers;

                _lblCount.Text = $"Total Sprinklers: {c.TotalCount} Nos ({c.Cols} Cols × {c.Rows} Rows)  |  Step: {maxSx:0.00}m ({stepXCad:0.#} {unitTag}) × {maxSy:0.00}m ({stepYCad:0.#} {unitTag})";
                _lblRiserPlan.Text = $"Equal Riser Split ({nRisers} Riser(s)): [{FormatEqualSplit(c.TotalCount, nRisers)}] Spk (~{areaPerRiser:0} m²/Riser)  |  Sub-Mains every {subSpM:0.#} m";
                _lblSpacing.Text = $"Wall Distance: Wall X = {c.WallDistXM:0.00} m ({c.WallOffsetXCm:0.#} cm)  |  Wall Y = {c.WallDistYM:0.00} m ({c.WallOffsetYCm:0.#} cm)";
                _lblCoverage.Text = $"Coverage: {c.CoveragePerSprinklerM2:0.00} m²/spk  |  Tree: Riser → ZCV → Feed Main → Sub-Mains ({subSpM:0.#}m) → Branches";

                if (c.TotalCount == 0) warnings.Add("No sprinklers fit inside boundary.");
                if (areaPerRiser > maxZoneArea + 1.0)
                    warnings.Add($"Zone area ({areaPerRiser:0} m²) > NFPA 13 limit ({maxZoneArea:0} m²) — increase Risers to {(int)Math.Ceiling(c.RoomAreaM2 / maxZoneArea)}");
                if (c.Cols > 1 && c.ActualSxM < 1.80) warnings.Add($"Sx ({c.ActualSxM:0.00}m) < 1.80m");
                if (c.Rows > 1 && c.ActualSyM < 1.80) warnings.Add($"Sy ({c.ActualSyM:0.00}m) < 1.80m");
                if (c.ActualSxM > SelectedOptions.MaxAllowedSpacingM + 0.01 || c.ActualSyM > SelectedOptions.MaxAllowedSpacingM + 0.01)
                    warnings.Add($"Spacing > max {SelectedOptions.MaxAllowedSpacingM:0.0}m");
                if (c.CoveragePerSprinklerM2 > SelectedOptions.MaxAllowedAreaM2 + 0.05)
                    warnings.Add($"Coverage {c.CoveragePerSprinklerM2:0.00} m² > max {SelectedOptions.MaxAllowedAreaM2:0.0} m²");
            }
            else
            {
                double avgCov = totalSpks > 0 ? (totalAreaM2 / totalSpks) : 0.0;
                _lblCount.Text = $"Total: {totalSpks} Sprinklers across {_polylines.Count} Zones  |  Step: {maxSx:0.00}m ({stepXCad:0.#} {unitTag}) × {maxSy:0.00}m ({stepYCad:0.#} {unitTag})";

                if (IsPerPolylineMode)
                {
                    var perCounts = ParsePerPolylineRiserCounts(_txtRiserCount.Text, _polylines.Count);
                    int sumRisers = perCounts.Sum();
                    var zoneLines = new List<string>();
                    for (int zi = 0; zi < LatestCalculations.Count; zi++)
                    {
                        var zc = LatestCalculations[zi];
                        int zr = perCounts[zi];
                        double zAreaPerR = zc.RoomAreaM2 / zr;
                        if (zi < 4)
                            zoneLines.Add($"Z{zi + 1}: {zc.TotalCount} Spk [{FormatEqualSplit(zc.TotalCount, zr)}] ({zc.RoomAreaM2:0}m²)");
                        if (zAreaPerR > maxZoneArea + 1.0)
                            warnings.Add($"Z{zi + 1} ({zAreaPerR:0}m²/Riser > {maxZoneArea:0}m²)");
                    }
                    if (LatestCalculations.Count > 4)
                        zoneLines.Add($"+{LatestCalculations.Count - 4} more...");

                    _lblRiserPlan.Text = $"Per-Polyline Equal Split ({sumRisers} Total Risers): " + string.Join(" | ", zoneLines);
                }
                else
                {
                    int totRisers = Math.Max(1, Math.Min(12, (int)Math.Round(ParseDouble(_txtRiserCount.Text, 2.0))));
                    double areaPerR = totalAreaM2 / totRisers;
                    _lblRiserPlan.Text = $"Shared Equal Split ({totRisers} Risers): [{FormatEqualSplit(totalSpks, totRisers)}] Spk (~{areaPerR:0} m²/Riser)";
                    if (areaPerR > maxZoneArea + 1.0)
                        warnings.Add($"Area/Riser ({areaPerR:0}m²) > NFPA 13 limit ({maxZoneArea:0}m²)");
                }

                _lblSpacing.Text = $"Sub-Mains every {subSpM:0.#} m  |  Avg Coverage: {avgCov:0.00} m²/spk";
                _lblCoverage.Text = "Tree per Riser: Riser → ZCV → Feed Main → Sub-Mains → Branch Lines (Diameter above every pipe)";
                if (totalSpks == 0) warnings.Add("No sprinklers fit inside selected polylines.");
            }

            if (warnings.Count == 0)
            {
                _lblStatus.Text = $"Status: OK — Compliant with NFPA 13 / SBC 801 ({SelectedOptions.HazardName})";
                _lblStatus.Foreground = new SolidColorBrush(WpfColor.FromRgb(120, 235, 145));
            }
            else
            {
                _lblStatus.Text = "Note: " + string.Join(" | ", warnings);
                _lblStatus.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 175, 95));
            }
        }

        private void OnGenerateClick(object sender, RoutedEventArgs e)
        {
            SelectedOptions.MaxSpacingXM = NormalizeSpacingMeters(ParseDouble(_txtMaxSx.Text, 3.35));
            SelectedOptions.MaxSpacingYM = NormalizeSpacingMeters(ParseDouble(_txtMaxSy.Text, 3.30));
            SelectedOptions.MmPerDrawingUnit = _mmPerDrwUnit;
            SelectedOptions.DrawingUnitLabel = Math.Abs(_mmPerDrwUnit - 1000.0) < 1.0 ? "m" : (Math.Abs(_mmPerDrwUnit - 10.0) < 0.5 ? "cm" : "mm");
            SelectedOptions.WallOffsetCm = LatestCalculation != null ? LatestCalculation.WallOffsetCm : (Math.Min(SelectedOptions.MaxSpacingXM, SelectedOptions.MaxSpacingYM) * 50.0);
            SelectedOptions.PipeElevationMm = ParseDouble(_txtPipeElv.Text, 3100.0);
            SelectedOptions.SpkType = (SprinklerType)_cmbSpkType.SelectedIndex;
            SelectedOptions.ShowCoverageCircles = _chkCoverage.IsChecked == true;
            SelectedOptions.AutoDrawPipes = _chkPipes.IsChecked == true;
            SelectedOptions.DoubleLinePipes = _chkDoubleLine.IsChecked == true;
            SelectedOptions.PlaceZcvAndTdv = _chkZcvTdv.IsChecked == true;
            SelectedOptions.InsertSummaryBox = _chkSummary.IsChecked == true;

            SelectedOptions.RisersPerPolyline = IsPerPolylineMode;
            if (SelectedOptions.RisersPerPolyline)
            {
                SelectedOptions.PerPolylineRiserCounts = ParsePerPolylineRiserCounts(_txtRiserCount.Text, Math.Max(1, _polylines.Count));
                SelectedOptions.RiserCount = SelectedOptions.PerPolylineRiserCounts[0];
            }
            else
            {
                SelectedOptions.RiserCount = Math.Max(1, Math.Min(12, (int)Math.Round(ParseDouble(_txtRiserCount.Text, 2.0))));
                SelectedOptions.PerPolylineRiserCounts = new List<int> { SelectedOptions.RiserCount };
            }

            SelectedOptions.SubMainSpacingM = Math.Max(6.0, Math.Min(30.0, ParseDouble(_txtSubMainSpacing.Text, 15.0)));
            SelectedOptions.MinSubMainDnMm = _cmbSubMainDn.SelectedIndex == 1 ? 80.0 : (_cmbSubMainDn.SelectedIndex == 2 ? 65.0 : 0.0);
            SelectedOptions.PipeLabelUnit = (FirePipeLabelUnit)Math.Max(0, Math.Min(2, _cmbPipeLabelUnit.SelectedIndex));
            SelectedOptions.LabelEveryPipeSegment = true;
            SelectedOptions.SplitAxisMode = Math.Max(0, _cmbSplitMode.SelectedIndex);
            SelectedOptions.AlignToPolylineAngle = _chkAlignAngle == null || _chkAlignAngle.IsChecked == true;
            SelectedOptions.StrictInsidePolylineRouting = true;
            SelectedOptions.AutoReadColumnBlocks = _chkAutoColBlocks != null && _chkAutoColBlocks.IsChecked == true;
            SelectedOptions.ColumnBlockMatchMode = _cmbColMatchMode != null ? Math.Max(0, _cmbColMatchMode.SelectedIndex) : 0;
            SelectedOptions.UseObstacles = _chkUseObstacles != null && _chkUseObstacles.IsChecked == true;
            SelectedOptions.ObstacleCount = SelectedOptions.UseObstacles
                ? Math.Max(1, Math.Min(50, (int)Math.Round(ParseDouble(_txtObstacleCount.Text, 1.0))))
                : 0;
            SelectedOptions.ObstacleClearanceMm = Math.Max(50.0, Math.Min(1500.0, ParseDouble(_txtObstacleClearance.Text, 250.0)));

            RecalculateLive();
            DialogResult = true;
            Close();
        }

        private static double ParseDouble(string text, double fallback)
        {
            if (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0)
                return v;
            return fallback;
        }
    }

    /// <summary>
    /// الأمر الرئيسي لتوزيع شبكة الرشاشات أوتوماتيكياً داخل Polyline واحد أو عدة مناطق/مخططات مع تعدد الصواعد المتساوي والتفريع كل 10–20 م
    /// </summary>
    public class FireSprinklerAutoLayoutCommand
    {
        private class RiserZoneReport
        {
            public int RiserNo;
            public int SprinklerCount;
            public double ApproxAreaM2;
            public double FeedMainDn;
            public int SubMainCount;
            public int BranchLineCount;
            public int CrossCount;
            public int ObstacleBypassCount;
        }

        private class FireObstacleRouterContext
        {
            public List<FireObstacleZone> Obstacles { get; } = new List<FireObstacleZone>();
            public List<Point2d> OuterPoly { get; set; }
            public bool StrictInsidePoly { get; set; } = true;
            public double WallInsetDrw { get; set; }
            public double ClearanceDrw { get; set; }
            public double LaneStepDrw { get; set; }
            public Vector3d AxisU { get; set; } = Vector3d.XAxis;
            public Vector3d AxisN { get; set; } = Vector3d.YAxis;
            public Dictionary<long, int> LaneCounters { get; } = new Dictionary<long, int>();
            public int BypassCount { get; set; }
            public FireZoneAStarGrid GridRouter { get; set; }
            public bool HasObstacles => Obstacles.Count > 0;
            public bool NeedsRouting => HasObstacles || (StrictInsidePoly && OuterPoly != null && OuterPoly.Count >= 3);
        }

        [CommandMethod("AUTO_SPRINKLER_LAYOUT")]
        public void RunAutoSprinklerLayout()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeCatalog.EnsurePipeLayersExist(db);
            PipeAccessoriesBuilder.EnsureLayersExist(db);
            FireSuppressionBuilder.EnsureLayersExist(db);

            // 1. سؤال المهندس أولاً: كم مخطط أو Polyline تريد؟ (1 = منطقة واحدة، 2+ = عدة مناطق)
            var pCountOpts = new PromptIntegerOptions(
                "\nEnter number of Zones / Polylines (كم مخطط أو Polyline تريد؟ 1 لمنطقة واحدة أو 2+ لعدة مناطق): ")
            {
                DefaultValue = 1,
                UseDefaultValue = true,
                LowerLimit = 1,
                UpperLimit = 20,
                AllowZero = false,
                AllowNegative = false
            };
            PromptIntegerResult pCountRes = ed.GetInteger(pCountOpts);
            if (pCountRes.Status != PromptStatus.OK) return;
            int requestedPolys = pCountRes.Value;

            var polyIds = new List<ObjectId>();
            var obstacleIds = new List<ObjectId>();
            var polyList = new List<List<Point2d>>();

            try
            {
                // 2. اختيار كل Polyline مغلق واحد تلو الآخر مع تظليله بصرياً للتأكيد
                for (int idx = 1; idx <= requestedPolys; idx++)
                {
                    while (true)
                    {
                        string promptMsg = requestedPolys == 1
                            ? "\nSelect closed Polyline boundary for sprinkler zone: "
                            : $"\nSelect closed Polyline #{idx} of {requestedPolys} (اختر حدود المنطقة رقم {idx}): ";

                        var peo = new PromptEntityOptions(promptMsg);
                        peo.SetRejectMessage("\nPlease select a Polyline (PLINE / RECTANG).");
                        peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                        PromptEntityResult per = ed.GetEntity(peo);
                        if (per.Status != PromptStatus.OK) return;

                        if (polyIds.Contains(per.ObjectId))
                        {
                            ed.WriteMessage("\n⚠️ هذا الـ Polyline تم اختياره بالفعل — اختر منطقة أخرى.");
                            continue;
                        }

                        List<Point2d> pts = null;
                        using (Transaction tr = db.TransactionManager.StartTransaction())
                        {
                            DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                            if (pl.NumberOfVertices < 3)
                            {
                                ed.WriteMessage("\nSelected polyline must have at least 3 vertices.");
                                continue;
                            }
                            pts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                            double rawA = SprinklerPolygonCalculator.ComputeAreaM2(pts) * 1_000_000.0;
                            if (rawA < 0.25)
                            {
                                ed.WriteMessage("\nSelected polyline is degenerate or empty. Pick another.");
                                continue;
                            }
                            pl.Highlight();
                            tr.Commit();
                        }

                        polyIds.Add(per.ObjectId);
                        polyList.Add(pts);
                        break;
                    }
                }

                // إزالة التظليل مؤقتاً قبل فتح النافذة التفاعلية
                SetHighlightForIds(db, polyIds, highlight: false);

                // استنتاج وحدة الرسم من أكبر بُعد لـ Polyline منفرد (وليس المسافة بين المخططات!)
                double maxSingleSpan = 0.0;
                foreach (var pts in polyList)
                {
                    SprinklerPolygonCalculator.GetBounds(pts, out double x1, out double y1, out double x2, out double y2);
                    double sp = Math.Max(x2 - x1, y2 - y1);
                    if (sp > maxSingleSpan) maxSingleSpan = sp;
                }
                DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride, maxSingleSpan);

                // 3. فتح النافذة التفاعلية لحساب جميع المناطق وضبط المسافات وعدد الصواعد ووحدة الأقطار
                var dlg = new SprinklerLayoutDialog(polyList, units.MmPerDrawingUnit);
                bool? ok = AcadApp.ShowModalWindow(dlg);
                if (ok != true || dlg.LatestCalculations == null || dlg.LatestCalculations.Count == 0)
                    return;

                var calcs = dlg.LatestCalculations;
                var opt = dlg.SelectedOptions;
                if (calcs.Any(x => x.TooManySprinklers) || calcs.Sum(x => x.TotalCount) == 0)
                    return;

                units = DrawingUnitContext.FromMmPerUnit(opt.MmPerDrawingUnit, opt.DrawingUnitLabel);

                // 3.5 قراءة الأعمدة كبلوك مرة واحدة + الحواجز الإضافية الاختيارية
                var obstacles = new List<FireObstacleZone>();
                int colBlocksRead = 0;
                int nudgedByCols = 0;
                int removedByBarriers = 0;

                double maxZoneAreaM2 = Math.Max(20.0, calcs.Max(x => x.RoomAreaM2));
                double dupTolDrw = units.MmToDrw(100.0);
                double nearTolDrw = units.MmToDrw(600.0);

                // [أ] قراءة الأعمدة كبلوك دفعة واحدة — تفكيك ما بداخل البلوك إلى أعمدة فردية (تجاهل المساحة الكلية الفارغة للبلوك!)
                if (opt.AutoReadColumnBlocks)
                {
                    if (opt.ColumnBlockMatchMode == 2)
                    {
                        var pso = new PromptSelectionOptions
                        {
                            MessageForAdding = "\n[تحديد بنافذة] حدد جميع الأعمدة (Blocks) والحواجز (Polylines/Circles/Hatches) دفعة واحدة ثم اضغط Enter: "
                        };
                        var sf = new SelectionFilter(new[]
                        {
                            new TypedValue((int)DxfCode.Start, "INSERT,LWPOLYLINE,POLYLINE,CIRCLE,HATCH,SOLID")
                        });
                        PromptSelectionResult psr = ed.GetSelection(pso, sf);
                        if (psr.Status == PromptStatus.Cancel) return;
                        if (psr.Status == PromptStatus.OK && psr.Value != null)
                        {
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                foreach (SelectedObject so in psr.Value)
                                {
                                    if (so == null || so.ObjectId.IsNull || polyIds.Contains(so.ObjectId) || obstacleIds.Contains(so.ObjectId))
                                        continue;
                                    Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                                    bool treatCol = (ent is BlockReference || ent is Circle || ent is Solid);
                                    var extracted = ExtractObstaclesFromEntity(tr, db, ent, units, treatCol, maxZoneAreaM2);
                                    int addedFromEnt = 0;
                                    foreach (var oz in extracted)
                                    {
                                        if (IsObstacleNearAnyPolyline(oz, polyList, nearTolDrw) &&
                                            !IsDuplicateObstacle(obstacles, oz, dupTolDrw))
                                        {
                                            obstacles.Add(oz);
                                            if (oz.IsColumn) colBlocksRead++;
                                            addedFromEnt++;
                                        }
                                    }
                                    if (addedFromEnt > 0)
                                    {
                                        obstacleIds.Add(so.ObjectId);
                                        try { ent.Highlight(); } catch { }
                                    }
                                }
                                tr.Commit();
                            }
                            ed.WriteMessage($"\n[تحديد بنافذة] ✅ تم تفكيك واستخراج {obstacles.Count} عمود/حاجز فردي داخل حدود المنطقة!");
                        }
                    }
                    else
                    {
                        var peoCol = new PromptEntityOptions(
                            "\nSelect ONE Column Block (اختر بلوك الأعمدة أو بلوك عمود واحد — سيقرأ كل الأعمدة الفردية بداخله/المطابقة له، أو Enter للتخطي): ")
                        {
                            AllowNone = true
                        };
                        peoCol.SetRejectMessage("\nPlease select a BlockReference (بلوك أعمدة).");
                        peoCol.AddAllowedClass(typeof(BlockReference), exactMatch: true);

                        PromptEntityResult perCol = ed.GetEntity(peoCol);
                        if (perCol.Status == PromptStatus.Cancel) return;
                        if (perCol.Status == PromptStatus.OK)
                        {
                            string sampleBlkName = "";
                            string sampleLayer = "";
                            int matchedBlockRefs = 0;
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                if (tr.GetObject(perCol.ObjectId, OpenMode.ForRead) is BlockReference sampleBr)
                                {
                                    sampleBlkName = GetEffectiveBlockName(tr, sampleBr);
                                    sampleLayer = sampleBr.Layer ?? "0";
                                }

                                BlockTableRecord curSpace = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                                foreach (ObjectId oid in curSpace)
                                {
                                    if (oid.IsNull || oid.IsErased || polyIds.Contains(oid) || obstacleIds.Contains(oid))
                                        continue;
                                    if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference candBr))
                                        continue;

                                    bool matched = opt.ColumnBlockMatchMode == 1
                                        ? string.Equals(candBr.Layer ?? "", sampleLayer, StringComparison.OrdinalIgnoreCase)
                                        : string.Equals(GetEffectiveBlockName(tr, candBr), sampleBlkName, StringComparison.OrdinalIgnoreCase);
                                    if (!matched) continue;

                                    matchedBlockRefs++;
                                    var extractedCols = ExtractObstaclesFromEntity(tr, db, candBr, units, treatAsColumns: true, maxZoneAreaM2: maxZoneAreaM2);
                                    int addedHere = 0;
                                    foreach (var oz in extractedCols)
                                    {
                                        if (IsObstacleNearAnyPolyline(oz, polyList, nearTolDrw) &&
                                            !IsDuplicateObstacle(obstacles, oz, dupTolDrw))
                                        {
                                            obstacles.Add(oz);
                                            colBlocksRead++;
                                            addedHere++;
                                        }
                                    }
                                    if (addedHere > 0)
                                    {
                                        obstacleIds.Add(oid);
                                        try { candBr.Highlight(); } catch { }
                                    }
                                }
                                tr.Commit();
                            }

                            string matchDesc = opt.ColumnBlockMatchMode == 1 ? $"الطبقة '{sampleLayer}'" : $"البلوك '{sampleBlkName}'";
                            ed.WriteMessage(
                                $"\n[قراءة الأعمدة كبلوك مرة واحدة] ✅ تم فحص {matchedBlockRefs} بلوك من {matchDesc} واستخراج {colBlocksRead} عمود فردي فعلي داخل حدود المنطقة (بدون حجب الفراغات بين الأعمدة)!");
                        }
                    }
                }

                // [ب] حواجز إضافية بالاختيار اليدوي (Polyline / Circle / BlockReference / Hatch)
                if (opt.UseObstacles && opt.ObstacleCount > 0)
                {
                    ed.WriteMessage($"\n[حواجز / Obstacles] اختر حتى {opt.ObstacleCount} حاجز (Polyline مغلق أو Circle أو Block أو Hatch) — أو اضغط Enter للاكتفاء:");
                    for (int oi = 1; oi <= opt.ObstacleCount; oi++)
                    {
                        bool donePickingObstacles = false;
                        while (true)
                        {
                            var peoObs = new PromptEntityOptions(
                                $"\nSelect Obstacle #{oi} of {opt.ObstacleCount} — Polyline/Circle/Block/Hatch (اختر الحاجز رقم {oi} — أو Enter للاكتفاء): ")
                            {
                                AllowNone = true
                            };
                            peoObs.SetRejectMessage("\nPlease select a closed Polyline, Circle, Hatch, or BlockReference.");
                            peoObs.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
                            peoObs.AddAllowedClass(typeof(Circle), exactMatch: true);
                            peoObs.AddAllowedClass(typeof(BlockReference), exactMatch: true);
                            peoObs.AddAllowedClass(typeof(Hatch), exactMatch: true);

                            PromptEntityResult perObs = ed.GetEntity(peoObs);
                            if (perObs.Status == PromptStatus.Cancel) return;
                            if (perObs.Status == PromptStatus.None)
                            {
                                donePickingObstacles = true;
                                break;
                            }
                            if (perObs.Status != PromptStatus.OK) break;

                            if (polyIds.Contains(perObs.ObjectId))
                            {
                                ed.WriteMessage("\n⚠️ لا يمكن اختيار حدود المنطقة الخارجية نفسها كحاجز — اختر حاجزاً داخل المنطقة.");
                                continue;
                            }
                            if (obstacleIds.Contains(perObs.ObjectId))
                            {
                                ed.WriteMessage("\n⚠️ هذا الحاجز تم اختياره بالفعل — اختر حاجزاً آخر أو اضغط Enter.");
                                continue;
                            }

                            int addedObs = 0;
                            using (Transaction tr = db.TransactionManager.StartTransaction())
                            {
                                Entity ent = tr.GetObject(perObs.ObjectId, OpenMode.ForRead) as Entity;
                                var extractedObs = ExtractObstaclesFromEntity(tr, db, ent, units, treatAsColumns: false, maxZoneAreaM2: maxZoneAreaM2);
                                foreach (var oz in extractedObs)
                                {
                                    if (!IsDuplicateObstacle(obstacles, oz, dupTolDrw))
                                    {
                                        obstacles.Add(oz);
                                        addedObs++;
                                    }
                                }
                                if (addedObs > 0)
                                    try { ent.Highlight(); } catch { }
                                tr.Commit();
                            }

                            if (addedObs > 0)
                            {
                                obstacleIds.Add(perObs.ObjectId);
                                break;
                            }
                            ed.WriteMessage("\n⚠️ لم يتم العثور على شكل مغلق صالح داخل هذا العنصر — اختر عنصراً آخر أو اضغط Enter.");
                        }

                        if (donePickingObstacles) break;
                    }
                }

                // [ج] معالجة الرشاشات مع الأعمدة والحواجز قبل التقسيم المتساوي على الصواعد
                if (obstacles.Count > 0)
                {
                    double colNudgeClr = Math.Max(units.MmToDrw(opt.ObstacleClearanceMm), units.MmToDrw(300.0));
                    double barrierBuf = Math.Min(units.MmToDrw(opt.ObstacleClearanceMm), units.MmToDrw(120.0));
                    var colOnly = obstacles.Where(o => o.IsColumn).ToList();
                    var barrierOnly = obstacles.Where(o => !o.IsColumn).ToList();

                    for (int ci = 0; ci < calcs.Count; ci++)
                    {
                        var gc = calcs[ci];
                        var zonePoly = polyList[ci];
                        var cleanedPts = new List<Point2d>(gc.Points.Count);

                        foreach (Point2d pt in gc.Points)
                        {
                            if (barrierOnly.Count > 0 && IsPointInsideAnyObstacle(pt, barrierOnly, barrierBuf))
                            {
                                removedByBarriers++;
                                continue;
                            }

                            Point2d finalPt = pt;
                            if (colOnly.Count > 0 && IsPointInsideAnyObstacle(finalPt, colOnly, colNudgeClr * 0.85))
                            {
                                if (TryNudgeSprinklerAwayFromColumns(finalPt, zonePoly, obstacles, colNudgeClr, out Point2d safePt))
                                {
                                    finalPt = safePt;
                                    nudgedByCols++;
                                }
                                else
                                {
                                    removedByBarriers++;
                                    continue;
                                }
                            }
                            cleanedPts.Add(finalPt);
                        }
                        gc.Points = cleanedPts;

                        double barrierAreaInside = 0.0;
                        foreach (var oz in barrierOnly)
                        {
                            Point2d oCtr = new Point2d((oz.MinX + oz.MaxX) * 0.5, (oz.MinY + oz.MaxY) * 0.5);
                            if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(oCtr, zonePoly))
                                barrierAreaInside += oz.AreaM2;
                        }
                        if (barrierAreaInside > 0.0 && gc.RoomAreaM2 > barrierAreaInside)
                            gc.RoomAreaM2 -= barrierAreaInside;
                    }

                    ed.WriteMessage(
                        $"\n[الأعمدة والحواجز] ✅ {obstacles.Count} عائق ({colOnly.Count} عمود، {barrierOnly.Count} حاجز) | " +
                        $"إزاحة {nudgedByCols} رشاش عن الأعمدة، استبعاد {removedByBarriers} داخل الحواجز — المواسير ستلتف حولها وتحترم حدود الـ Polyline.");
                    SetHighlightForIds(db, obstacleIds, highlight: false);
                }

                if (calcs.Sum(x => x.TotalCount) == 0)
                {
                    ed.WriteMessage("\n⚠️ لا توجد رشاشات صالحة بعد استبعاد الحواجز.");
                    return;
                }

                // 4. تحديد أماكن الصواعد ثم توزيع كل منطقة بنفس المحرك ثلاثي المستويات وبأقطار الجدول
                var allReports = new List<RiserZoneReport>();

                if (polyList.Count == 1 || opt.RisersPerPolyline)
                {
                    var perZoneRisers = new List<List<Point3d>>(polyList.Count);
                    var perZoneStartNo = new List<int>(polyList.Count);
                    int globalRiserNo = 1;

                    for (int pIdx = 0; pIdx < polyList.Count; pIdx++)
                    {
                        var zRisers = new List<Point3d>();
                        perZoneStartNo.Add(globalRiserNo);

                        if (opt.AutoDrawPipes)
                        {
                            int nR = (opt.PerPolylineRiserCounts != null && pIdx < opt.PerPolylineRiserCounts.Count)
                                ? Math.Max(1, Math.Min(6, opt.PerPolylineRiserCounts[pIdx]))
                                : Math.Max(1, Math.Min(6, opt.RiserCount));

                            SprinklerPolygonCalculator.GetBounds(polyList[pIdx], out double pMinX, out double pMinY, out double pMaxX, out double pMaxY);

                            // تظليل المنطقة النشطة أثناء اختيار مواقع صواعدها
                            if (polyList.Count > 1)
                                SetHighlightForIds(db, new[] { polyIds[pIdx] }, highlight: true);

                            for (int r = 1; r <= nR; r++)
                            {
                                string msg = polyList.Count == 1
                                    ? $"\nPick location for Fire Riser #{r} of {nR} (حدد مكان الصاعد رقم {r} — أو Enter للموقع التلقائي): "
                                    : $"\n[Zone {pIdx + 1}/{polyList.Count} — {calcs[pIdx].TotalCount} Spk] Pick Fire Riser #{r}/{nR} (Global Riser #{globalRiserNo:00}) — أو Enter للتلقائي: ";

                                var ppo = new PromptPointOptions(msg) { AllowNone = true };
                                PromptPointResult ppr = ed.GetPoint(ppo);
                                if (ppr.Status == PromptStatus.Cancel) return;

                                if (ppr.Status == PromptStatus.OK)
                                {
                                    zRisers.Add(new Point3d(ppr.Value.X, ppr.Value.Y, 0.0));
                                }
                                else
                                {
                                    double t = (r - 0.5) / nR;
                                    double rx = pMinX + (pMaxX - pMinX) * t;
                                    double ry = pMinY + units.MmToDrw(350.0);
                                    zRisers.Add(new Point3d(rx, ry, 0.0));
                                }
                                globalRiserNo++;
                            }

                            if (polyList.Count > 1)
                                SetHighlightForIds(db, new[] { polyIds[pIdx] }, highlight: false);
                        }

                        perZoneRisers.Add(zRisers);
                    }

                    for (int pIdx = 0; pIdx < polyList.Count; pIdx++)
                    {
                        string zoneHeader = polyList.Count > 1 ? $"ZONE #{pIdx + 1:00}" : null;
                        var rep = CommitSprinklerNetwork(
                            db, polyList[pIdx], calcs[pIdx], opt, perZoneRisers[pIdx], units,
                            perZoneStartNo[pIdx], zoneHeader, obstacles);
                        allReports.AddRange(rep);
                    }
                }
                else
                {
                    // وضع الصواعد المشتركة (Shared Total): تجميع رشاشات كل المناطق وتقسيمها بالتساوي التام على إجمالي الصواعد
                    var combinedPts = new List<Point2d>();
                    var combinedPolyBounds = new List<Point2d>();
                    foreach (var gc in calcs) combinedPts.AddRange(gc.Points);
                    foreach (var pl in polyList) combinedPolyBounds.AddRange(pl);

                    SprinklerPolygonCalculator.GetBounds(combinedPolyBounds, out double cMinX, out double cMinY, out double cMaxX, out double cMaxY);
                    var combinedCalc = new SprinklerGridCalculation
                    {
                        RoomAreaM2 = calcs.Sum(x => x.RoomAreaM2),
                        BoxWidthM = units.DrwToMeters(cMaxX - cMinX),
                        BoxHeightM = units.DrwToMeters(cMaxY - cMinY),
                        ActualSxM = calcs[0].ActualSxM,
                        ActualSyM = calcs[0].ActualSyM,
                        Points = combinedPts
                    };
                    var combinedBoxPoly = new List<Point2d>
                    {
                        new Point2d(cMinX, cMinY), new Point2d(cMaxX, cMinY),
                        new Point2d(cMaxX, cMaxY), new Point2d(cMinX, cMaxY)
                    };

                    var sharedRisers = new List<Point3d>();
                    if (opt.AutoDrawPipes)
                    {
                        int nR = Math.Max(1, Math.Min(12, opt.RiserCount));
                        for (int r = 1; r <= nR; r++)
                        {
                            var ppo = new PromptPointOptions(
                                $"\n[Shared Across {polyList.Count} Polylines — {combinedPts.Count} Spk] Pick Fire Riser #{r}/{nR} — أو Enter للتلقائي: ")
                            {
                                AllowNone = true
                            };
                            PromptPointResult ppr = ed.GetPoint(ppo);
                            if (ppr.Status == PromptStatus.Cancel) return;
                            if (ppr.Status == PromptStatus.OK)
                                sharedRisers.Add(new Point3d(ppr.Value.X, ppr.Value.Y, 0.0));
                            else
                            {
                                double t = (r - 0.5) / nR;
                                sharedRisers.Add(new Point3d(cMinX + (cMaxX - cMinX) * t, cMinY + units.MmToDrw(350.0), 0.0));
                            }
                        }
                    }

                    var rep = CommitSprinklerNetwork(
                        db, combinedBoxPoly, combinedCalc, opt, sharedRisers, units,
                        startRiserNo: 1, zoneTitle: $"COMBINED ({polyList.Count} ZONES)", obstacles: obstacles);
                    allReports.AddRange(rep);
                }

                int grandSpks = calcs.Sum(x => x.TotalCount);
                double grandArea = calcs.Sum(x => x.RoomAreaM2);
                string splitSummary = allReports.Count > 0
                    ? string.Join(" | ", allReports.Select(rp => $"Riser #{rp.RiserNo:00}: {rp.SprinklerCount} Spk ({rp.SubMainCount} Sub-Mains, {rp.BranchLineCount} Branches)"))
                    : $"{grandSpks} Spk";

                ed.WriteMessage(
                    $"\n[Auto Sprinkler Layout] Done! {polyList.Count} Polyline(s) | Total={grandSpks} {opt.SpkType} sprinklers " +
                    $"(Area={grandArea:0.0} m², Sub-Main Spacing={opt.SubMainSpacingM:0.#}m, Obstacles={obstacles.Count}) -> {splitSummary}");
            }
            finally
            {
                SetHighlightForIds(db, polyIds, highlight: false);
                SetHighlightForIds(db, obstacleIds, highlight: false);
            }
        }

        private static void SetHighlightForIds(Database db, IEnumerable<ObjectId> ids, bool highlight)
        {
            if (ids == null) return;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        if (id.IsNull || id.IsErased) continue;
                        if (tr.GetObject(id, OpenMode.ForRead) is Entity ent)
                        {
                            if (highlight) ent.Highlight();
                            else ent.Unhighlight();
                        }
                    }
                    tr.Commit();
                }
            }
            catch { }
        }

        private List<RiserZoneReport> CommitSprinklerNetwork(
            Database db,
            List<Point2d> polyPts,
            SprinklerGridCalculation calc,
            SprinklerLayoutOptions opt,
            List<Point3d> risers,
            DrawingUnitContext units,
            int startRiserNo = 1,
            string zoneTitle = null,
            List<FireObstacleZone> obstacles = null)
        {
            var reports = new List<RiserZoneReport>();
            double blkScale = units.MmToDrw(1.0);
            Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);
            double Mm(double mm) => units.MmToDrw(mm);

            double covRadiusMm = opt.ShowCoverageCircles
                ? Math.Sqrt(Math.Max(1.0, calc.CoveragePerSprinklerM2) / Math.PI) * 1000.0
                : 0.0;

            string spkBlkName = $"MEP_SPK_{opt.SpkType}_{covRadiusMm:0}";
            string pipeLayer = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");

            List<List<Point2d>> equalZones;
            List<List<Point2d>> dividerPolys;
            double polyAngleRad = opt.AlignToPolylineAngle
                ? SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(polyPts)
                : 0.0;

            if (opt.AutoDrawPipes && risers != null && risers.Count >= 1)
            {
                equalZones = PartitionSprinklersEqually(
                    calc.Points, polyPts, risers, opt.MaxSpacingXM, opt.MaxSpacingYM, opt.SplitAxisMode, units,
                    out dividerPolys, polyAngleRad);
            }
            else
            {
                equalZones = new List<List<Point2d>> { new List<Point2d>(calc.Points) };
                dividerPolys = new List<List<Point2d>>();
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, spkBlkName,
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(opt.SpkType, covRadiusMm, isPreview: false));
                ObjectId riserBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_RISER_FF_DN100",
                    () => PipeAccessoriesBuilder.BuildRiserLocal(PipeRiserType.UP, PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 100.0), isPreview: false));
                ObjectId zcvBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_FF_ZCV",
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.ZCV, isPreview: false));
                ObjectId tdvBlkId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, "PIPE_FV_TDV_25",
                    () => FireSuppressionBuilder.BuildFireValveLocal(FireValveType.TDV, PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, 25.0), isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (dividerPolys.Count > 0)
                {
                    EnsureZoneDividerLayer(tr, db);
                    for (int d = 0; d < dividerPolys.Count; d++)
                    {
                        var dPts = dividerPolys[d];
                        if (dPts.Count < 2) continue;
                        var dPl = new DbPolyline(dPts.Count);
                        for (int k = 0; k < dPts.Count; k++)
                            dPl.AddVertexAt(k, dPts[k], 0.0, Mm(45.0), Mm(45.0));
                        dPl.Layer = "P-FIRE-ZONE-DIV";
                        dPl.ColorIndex = 2;
                        space.AppendEntity(dPl);
                        tr.AddNewlyCreatedDBObject(dPl, true);

                        Point2d topPt = dPts[dPts.Count - 1];
                        int leftR = startRiserNo + d;
                        int rightR = startRiserNo + d + 1;
                        var divTag = new MText
                        {
                            Layer = "P-FIRE-ZONE-DIV",
                            Location = new Point3d(topPt.X, topPt.Y + Mm(380.0), 0.0),
                            TextHeight = Mm(140.0),
                            Attachment = AttachmentPoint.BottomCenter,
                            ColorIndex = 2,
                            Contents = $"◀ RISER #{leftR:00} | RISER #{rightR:00} ▶\\PEQUAL RISER BOUNDARY"
                        };
                        space.AppendEntity(divTag);
                        tr.AddNewlyCreatedDBObject(divTag, true);
                    }
                }

                for (int zIdx = 0; zIdx < equalZones.Count; zIdx++)
                {
                    var zPts = equalZones[zIdx];
                    int curRiserNo = startRiserNo + zIdx;

                    foreach (Point2d pt in zPts)
                    {
                        var blkRef = new BlockReference(new Point3d(pt.X, pt.Y, 0.0), blkDefId)
                        {
                            Layer = PipeAccessoriesBuilder.SprinklerLayer,
                            ScaleFactors = blkSc3
                        };
                        space.AppendEntity(blkRef);
                        tr.AddNewlyCreatedDBObject(blkRef, true);

                        PipeAccessoryXDataHelper.Attach(
                            tr, db, blkRef, "SPRINKLER", opt.SpkType.ToString(),
                            $"SPK-R{curRiserNo:00}-{opt.SpkType}", covRadiusMm, calc.CoveragePerSprinklerM2);
                    }

                    if (opt.AutoDrawPipes && risers != null && zIdx < risers.Count && zPts.Count > 0)
                    {
                        double zoneAreaM2 = calc.TotalCount > 0
                            ? calc.RoomAreaM2 * ((double)zPts.Count / calc.TotalCount)
                            : 0.0;

                        var obsCtx = new FireObstacleRouterContext
                        {
                            OuterPoly = polyPts,
                            StrictInsidePoly = opt.StrictInsidePolylineRouting,
                            WallInsetDrw = Mm(180.0),
                            ClearanceDrw = Mm(opt.ObstacleClearanceMm),
                            LaneStepDrw = Mm(180.0)
                        };
                        if (obstacles != null && obstacles.Count > 0)
                            obsCtx.Obstacles.AddRange(obstacles);

                        var rp = BuildThreeTierZonePiping(
                            tr, db, space,
                            curRiserNo, risers[zIdx], zPts, polyPts, zoneAreaM2,
                            opt, pipeLayer, riserBlkId, zcvBlkId, tdvBlkId, blkSc3, units, obsCtx);
                        reports.Add(rp);
                    }
                }

                if (opt.InsertSummaryBox)
                {
                    SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);
                    Point3d notePos = new Point3d(maxX + Mm(550.0), maxY, 0.0);

                    string hdrPrefix = string.IsNullOrWhiteSpace(zoneTitle) ? "" : $"{zoneTitle} — ";
                    var summaryLines = new List<string>
                    {
                        $"{hdrPrefix}AUTO SPRINKLER MULTI-RISER SUMMARY ({opt.HazardName})",
                        $"Area: {calc.RoomAreaM2:0.00} m² ({calc.BoxWidthM:0.0}m × {calc.BoxHeightM:0.0}m) | Units: {units.UnitLabel}",
                        $"Exact Spacing: Sx={calc.ActualSxM:0.00}m × Sy={calc.ActualSyM:0.00}m | Coverage: {calc.CoveragePerSprinklerM2:0.00} m²/Spk",
                        $"Total Sprinklers: {calc.TotalCount} Nos ({opt.SpkType}) | Sub-Main Spacing: {opt.SubMainSpacingM:0.#} m",
                        "Hydraulic Tree: Riser → ZCV → Feed Main → Sub-Mains → Branch Lines (No direct heads on Feed Main)",
                        (obstacles != null && obstacles.Count > 0)
                            ? $"Obstacles Avoided: {obstacles.Count} Barrier(s) (Clearance {opt.ObstacleClearanceMm:0} mm — 90° Elbow Detours)"
                            : "Obstacles: None"
                    };

                    foreach (var rp in reports)
                    {
                        summaryLines.Add(
                            $"• RISER #{rp.RiserNo:00}: {rp.SprinklerCount} Spk (~{rp.ApproxAreaM2:0} m²) | Feed Main {FormatPipeDiameter(rp.FeedMainDn, opt.PipeLabelUnit)} | " +
                            $"{rp.SubMainCount} Sub-Main(s) | {rp.BranchLineCount} Branch Lines ({rp.CrossCount} Crosses)");
                    }

                    var mtext = new MText
                    {
                        Layer = PipeCatalog.PipeTagLayer,
                        Location = notePos,
                        TextHeight = Mm(135.0),
                        Attachment = AttachmentPoint.TopLeft,
                        Contents = string.Join("\\P", summaryLines)
                    };
                    space.AppendEntity(mtext);
                    tr.AddNewlyCreatedDBObject(mtext, true);
                }

                tr.Commit();
            }

            return reports;
        }

        private static List<List<Point2d>> PartitionSprinklersEqually(
            List<Point2d> allPts,
            List<Point2d> polyPts,
            List<Point3d> risers,
            double sxM,
            double syM,
            int splitAxisMode,
            DrawingUnitContext units,
            out List<List<Point2d>> dividerPolys,
            double polyAngleRad = 0.0)
        {
            int nR = Math.Max(1, risers.Count);
            var zones = new List<List<Point2d>>(nR);
            for (int zi = 0; zi < nR; zi++) zones.Add(new List<Point2d>());
            var divs = new List<List<Point2d>>();
            dividerPolys = divs;

            if (allPts == null || allPts.Count == 0) return zones;
            if (nR == 1)
            {
                zones[0].AddRange(allPts);
                return zones;
            }

            Vector2d ax1 = new Vector2d(Math.Cos(polyAngleRad), Math.Sin(polyAngleRad));
            Vector2d ax2 = new Vector2d(-ax1.Y, ax1.X);
            Point2d orig = new Point2d(allPts.Average(pt0 => pt0.X), allPts.Average(pt0 => pt0.Y));

            double Proj1(Point2d pArg) => (pArg.X - orig.X) * ax1.X + (pArg.Y - orig.Y) * ax1.Y;
            double Proj2(Point2d pArg) => (pArg.X - orig.X) * ax2.X + (pArg.Y - orig.Y) * ax2.Y;
            Point2d FromLocal(double c1, double c2) =>
                new Point2d(orig.X + ax1.X * c1 + ax2.X * c2, orig.Y + ax1.Y * c1 + ax2.Y * c2);

            double pMin1 = polyPts.Min(pp => Proj1(pp)), pMax1 = polyPts.Max(pp => Proj1(pp));
            double pMin2 = polyPts.Min(pp => Proj2(pp)), pMax2 = polyPts.Max(pp => Proj2(pp));
            double boxW = pMax1 - pMin1;
            double boxH = pMax2 - pMin2;

            double rSpan1 = risers.Max(rp => Proj1(new Point2d(rp.X, rp.Y))) - risers.Min(rp => Proj1(new Point2d(rp.X, rp.Y)));
            double rSpan2 = risers.Max(rp => Proj2(new Point2d(rp.X, rp.Y))) - risers.Min(rp => Proj2(new Point2d(rp.X, rp.Y)));

            bool splitAlong1;
            if (splitAxisMode == 1)
                splitAlong1 = true;
            else if (splitAxisMode == 2)
                splitAlong1 = false;
            else
            {
                if (Math.Max(rSpan1, rSpan2) > units.MmToDrw(2000.0))
                    splitAlong1 = rSpan1 >= rSpan2;
                else
                    splitAlong1 = boxW >= boxH;
            }

            Func<Point2d, double> keyOf = pKey => splitAlong1 ? Proj1(pKey) : Proj2(pKey);
            Func<Point2d, double> perpOf = pPerp => splitAlong1 ? Proj2(pPerp) : Proj1(pPerp);
            Func<double, double, Point2d> toWorld = (kvArg, prArg) => splitAlong1 ? FromLocal(kvArg, prArg) : FromLocal(prArg, kvArg);
            double perpMin = splitAlong1 ? pMin2 : pMin1;
            double perpMax = splitAlong1 ? pMax2 : pMax1;

            var orderedRisers = risers
                .Select((rPt, rIdx) => new { Pt = rPt, OrigIdx = rIdx, Key = keyOf(new Point2d(rPt.X, rPt.Y)) })
                .OrderBy(rx => rx.Key)
                .ToList();

            double stripTol = units.MmToDrw(Math.Max((splitAlong1 ? sxM : syM) * 1000.0 * 0.42, 450.0));
            var sortedRaw = allPts.OrderBy(sp0 => keyOf(sp0)).ToList();

            var strips = new List<(double MeanKey, List<Point2d> Pts)>();
            foreach (Point2d pt in sortedRaw)
            {
                double kv = keyOf(pt);
                if (strips.Count == 0 || Math.Abs(kv - strips[strips.Count - 1].MeanKey) > stripTol)
                {
                    strips.Add((kv, new List<Point2d> { pt }));
                }
                else
                {
                    var cur = strips[strips.Count - 1];
                    cur.Pts.Add(pt);
                    double newMean = cur.Pts.Average(q0 => keyOf(q0));
                    strips[strips.Count - 1] = (newMean, cur.Pts);
                }
            }

            var orderedAll = new List<(Point2d Pt, int StripIdx, double StripKey, double PerpCoord)>(allPts.Count);
            for (int si = 0; si < strips.Count; si++)
            {
                var stPts = strips[si].Pts.OrderBy(q1 => perpOf(q1)).ToList();
                foreach (var pt in stPts)
                    orderedAll.Add((pt, si, strips[si].MeanKey, perpOf(pt)));
            }

            int total = orderedAll.Count;
            int baseCount = total / nR;
            int remainder = total % nR;
            int cursor = 0;
            double pad = units.MmToDrw(350.0);

            for (int ri = 0; ri < nR; ri++)
            {
                int take = baseCount + (ri < remainder ? 1 : 0);
                int targetRiserIdx = orderedRisers[ri].OrigIdx;

                for (int kk = 0; kk < take && cursor < total; kk++, cursor++)
                    zones[targetRiserIdx].Add(orderedAll[cursor].Pt);

                if (ri < nR - 1 && cursor > 0 && cursor < total)
                {
                    var lastItem = orderedAll[cursor - 1];
                    var nextItem = orderedAll[cursor];
                    var divPts = new List<Point2d>();

                    if (lastItem.StripIdx != nextItem.StripIdx)
                    {
                        double midKey = (lastItem.StripKey + nextItem.StripKey) * 0.5;
                        divPts.Add(toWorld(midKey, perpMin - pad));
                        divPts.Add(toWorld(midKey, perpMax + pad));
                    }
                    else
                    {
                        double halfStep = units.MmToDrw((splitAlong1 ? sxM : syM) * 500.0);
                        double kLeft = lastItem.StripIdx > 0
                            ? (strips[lastItem.StripIdx - 1].MeanKey + lastItem.StripKey) * 0.5
                            : lastItem.StripKey - halfStep;
                        double kRight = lastItem.StripIdx < strips.Count - 1
                            ? (lastItem.StripKey + strips[lastItem.StripIdx + 1].MeanKey) * 0.5
                            : lastItem.StripKey + halfStep;
                        double midPerp = (lastItem.PerpCoord + nextItem.PerpCoord) * 0.5;

                        divPts.Add(toWorld(kRight, perpMin - pad));
                        divPts.Add(toWorld(kRight, midPerp));
                        divPts.Add(toWorld(kLeft, midPerp));
                        divPts.Add(toWorld(kLeft, perpMax + pad));
                    }

                    divs.Add(divPts);
                }
            }

            return zones;
        }

        private RiserZoneReport BuildThreeTierZonePiping(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            int riserNo,
            Point3d riserPt,
            List<Point2d> zonePts,
            List<Point2d> polyPts,
            double zoneAreaM2,
            SprinklerLayoutOptions opt,
            string pipeLayer,
            ObjectId riserBlkId,
            ObjectId zcvBlkId,
            ObjectId tdvBlkId,
            Scale3d blkSc3,
            DrawingUnitContext units,
            FireObstacleRouterContext obsCtx = null)
        {
            double blkScale = units.MmToDrw(1.0);
            double Mm(double mm) => units.MmToDrw(mm);
            int totalZoneSpks = zonePts.Count;

            double feedMainStartDn = Math.Max(
                opt.MinSubMainDnMm,
                SprinklerPolygonCalculator.GetUserSchedulePipeDn(totalZoneSpks));

            var report = new RiserZoneReport
            {
                RiserNo = riserNo,
                SprinklerCount = totalZoneSpks,
                ApproxAreaM2 = zoneAreaM2,
                FeedMainDn = feedMainStartDn
            };

            // 1. بلوك الصاعد (FIRE RISER) والتسمية
            var rRef = new BlockReference(riserPt, riserBlkId)
            {
                Layer = PipeAccessoriesBuilder.FireEqLayer,
                ScaleFactors = blkSc3
            };
            space.AppendEntity(rRef);
            tr.AddNewlyCreatedDBObject(rRef, true);
            PipeAccessoryXDataHelper.Attach(
                tr, db, rRef, "RISER", "FF_RISER_UP",
                $"FIRE-RISER-{riserNo:00} ({FormatPipeDiameter(feedMainStartDn, opt.PipeLabelUnit)})", feedMainStartDn, 0.0);

            var rTag = new MText
            {
                Layer = PipeCatalog.PipeTagLayer,
                Location = riserPt + new Vector3d(0.0, Mm(380.0), 0.0),
                TextHeight = Mm(115.0),
                Attachment = AttachmentPoint.BottomCenter,
                ColorIndex = 1,
                Contents = $"FIRE RISER #{riserNo:00} ({FormatPipeDiameter(feedMainStartDn, opt.PipeLabelUnit)})\\PZONE {riserNo}: {totalZoneSpks} SPK (~{zoneAreaM2:0} m²)"
            };
            space.AppendEntity(rTag);
            tr.AddNewlyCreatedDBObject(rTag, true);

            // 2. محاور الشبكة بمحاذاة زاوية ميل الـ Polyline الحقيقية (يدعم الأشكال المائلة وغير القائمة بالكامل!)
            double polyAng = opt.AlignToPolylineAngle ? SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(polyPts) : 0.0;
            Vector3d baseAx1 = new Vector3d(Math.Cos(polyAng), Math.Sin(polyAng), 0.0).GetNormal();
            Vector3d baseAx2 = new Vector3d(-baseAx1.Y, baseAx1.X, 0.0);

            Point3d origin = new Point3d(zonePts.Average(zp => zp.X), zonePts.Average(zp => zp.Y), 0.0);
            double minZ1 = zonePts.Min(zp => (new Point3d(zp.X, zp.Y, 0.0) - origin).DotProduct(baseAx1));
            double maxZ1 = zonePts.Max(zp => (new Point3d(zp.X, zp.Y, 0.0) - origin).DotProduct(baseAx1));
            double minZ2 = zonePts.Min(zp => (new Point3d(zp.X, zp.Y, 0.0) - origin).DotProduct(baseAx2));
            double maxZ2 = zonePts.Max(zp => (new Point3d(zp.X, zp.Y, 0.0) - origin).DotProduct(baseAx2));
            double span1 = maxZ1 - minZ1;
            double span2 = maxZ2 - minZ2;

            bool feedAlong1 = span1 >= span2;
            Vector3d feedAxis0 = feedAlong1 ? baseAx1 : baseAx2;
            Vector3d subAxis0 = feedAlong1 ? baseAx2 : baseAx1;

            double minSubSpk = feedAlong1 ? minZ2 : minZ1;
            double maxSubSpk = feedAlong1 ? maxZ2 : maxZ1;
            double polyMinSub = polyPts.Min(pp => (new Point3d(pp.X, pp.Y, 0.0) - origin).DotProduct(subAxis0));
            double polyMaxSub = polyPts.Max(pp => (new Point3d(pp.X, pp.Y, 0.0) - origin).DotProduct(subAxis0));

            double riserSub0 = (riserPt - origin).DotProduct(subAxis0);
            bool feedAtMinSubSide = Math.Abs(riserSub0 - minSubSpk) <= Math.Abs(riserSub0 - maxSubSpk);
            Vector3d uSub = feedAtMinSubSide ? subAxis0 : -subAxis0;

            double minFeed0 = feedAlong1 ? minZ1 : minZ2;
            double maxFeed0 = feedAlong1 ? maxZ1 : maxZ2;
            double riserFeed0 = (riserPt - origin).DotProduct(feedAxis0);
            bool startAtMinFeed = Math.Abs(riserFeed0 - minFeed0) <= Math.Abs(riserFeed0 - maxFeed0);
            Vector3d uFeed = startAtMinFeed ? feedAxis0 : -feedAxis0;

            if (obsCtx != null)
            {
                obsCtx.AxisU = uFeed;
                obsCtx.AxisN = uSub;
            }

            double feedMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, feedMainStartDn) * blkScale;
            double wallGap = feedAtMinSubSide ? (minSubSpk - polyMinSub) : (polyMaxSub - maxSubSpk);
            double desiredClearFromHeads = Math.Max(Mm(420.0), feedMainOd * 2.8);
            double feedOffsetFromHeads = wallGap > Mm(650.0)
                ? Math.Min(desiredClearFromHeads, wallGap * 0.55)
                : desiredClearFromHeads;

            double feedSubCoordInAxis0 = feedAtMinSubSide
                ? (minSubSpk - feedOffsetFromHeads)
                : (maxSubSpk + feedOffsetFromHeads);
            Point3d feedAxisOrigin = origin + subAxis0 * feedSubCoordInAxis0;

            // 3. تقسيم رشاشات الزون إلى تفريعات رئيسية (Sub-Mains) كل SubMainSpacingM (10–20 م)
            double spkFeedStepMm = (feedAlong1 ? opt.MaxSpacingXM : opt.MaxSpacingYM) * 1000.0;
            double bandTol = Mm(Math.Max(spkFeedStepMm * 0.42, 450.0));

            var projPts = zonePts
                .Select(p =>
                {
                    Point3d p3 = new Point3d(p.X, p.Y, 0.0);
                    return new
                    {
                        Pt = p3,
                        FeedCoord = (p3 - feedAxisOrigin).DotProduct(uFeed),
                        SubCoord = (p3 - feedAxisOrigin).DotProduct(uSub)
                    };
                })
                .OrderBy(x => x.FeedCoord)
                .ToList();

            var feedBands = new List<(double MeanFeed, List<Point3d> Pts)>();
            foreach (var item in projPts)
            {
                if (feedBands.Count == 0 || Math.Abs(item.FeedCoord - feedBands[feedBands.Count - 1].MeanFeed) > bandTol)
                {
                    feedBands.Add((item.FeedCoord, new List<Point3d> { item.Pt }));
                }
                else
                {
                    var cur = feedBands[feedBands.Count - 1];
                    cur.Pts.Add(item.Pt);
                    double newMean = cur.Pts.Average(q => (q - feedAxisOrigin).DotProduct(uFeed));
                    feedBands[feedBands.Count - 1] = (newMean, cur.Pts);
                }
            }

            double zoneFeedSpanM = units.DrwToMeters(
                Math.Max(0.0, projPts.Max(x => x.FeedCoord) - projPts.Min(x => x.FeedCoord)) + Mm(spkFeedStepMm));

            bool isExtra = opt.HazardName.ToUpperInvariant().Contains("EXTRA");
            int maxHeadsPerBranchSide = isExtra ? 6 : 8;
            int minSubMainsByCode = Math.Max(1, (int)Math.Ceiling((double)feedBands.Count / (maxHeadsPerBranchSide * 2)));
            int subMainsByUserSpacing = Math.Max(1, (int)Math.Ceiling(zoneFeedSpanM / Math.Max(6.0, opt.SubMainSpacingM)));
            int numSubMains = Math.Max(minSubMainsByCode, subMainsByUserSpacing);
            numSubMains = Math.Min(numSubMains, Math.Max(1, feedBands.Count));

            var subMainPlans = new List<(double SubFeedCoord, List<Point3d> Pts)>();
            int bandCursor = 0;
            for (int sm = 0; sm < numSubMains; sm++)
            {
                int bandsLeft = feedBands.Count - bandCursor;
                int smsLeft = numSubMains - sm;
                int takeBands = Math.Max(1, (int)Math.Ceiling((double)bandsLeft / smsLeft));

                var bayBands = new List<(double MeanFeed, List<Point3d> Pts)>();
                var bayPts = new List<Point3d>();
                for (int k = 0; k < takeBands && bandCursor < feedBands.Count; k++, bandCursor++)
                {
                    bayBands.Add(feedBands[bandCursor]);
                    bayPts.AddRange(feedBands[bandCursor].Pts);
                }
                if (bayPts.Count == 0) continue;

                double subFeedCoord;
                if (bayBands.Count >= 2)
                {
                    int midIdx = bayBands.Count / 2;
                    subFeedCoord = (bayBands[midIdx - 1].MeanFeed + bayBands[midIdx].MeanFeed) * 0.5;
                }
                else
                {
                    subFeedCoord = bayBands[0].MeanFeed - Mm(420.0);
                }

                subMainPlans.Add((subFeedCoord, bayPts));
            }
            if (subMainPlans.Count == 0) return report;

            subMainPlans = subMainPlans.OrderBy(x => x.SubFeedCoord).ToList();
            report.SubMainCount = subMainPlans.Count;

            // حساب نقطة بداية كل تفريعة رئيسية (Sub-Main Tap) داخل حدود الـ Polyline بدقة (تتبع الكسرات والأضلاع المائلة!)
            var subMainTaps = new List<Point3d>(subMainPlans.Count);
            for (int smIdx = 0; smIdx < subMainPlans.Count; smIdx++)
            {
                var smPlan = subMainPlans[smIdx];
                double bayMinSub = smPlan.Pts.Min(q => (q - feedAxisOrigin).DotProduct(uSub));
                double desiredTapSub = Math.Max(0.0, bayMinSub - desiredClearFromHeads);
                Point3d bayCtr = new Point3d(smPlan.Pts.Average(q => q.X), smPlan.Pts.Average(q => q.Y), 0.0);
                Point3d rawTap = feedAxisOrigin + uFeed * smPlan.SubFeedCoord + uSub * desiredTapSub;
                Point3d safeTap = EnsurePointStrictlyInsideZone(rawTap, bayCtr, uSub, uFeed, obsCtx, Mm(240.0));
                subMainTaps.Add(safeTap);
            }

            // 4. توصيل الصاعد (Riser) -> ZCV -> مدخل الخط الرئيسي (Feed Main) داخل حدود الـ Polyline وحول الحواجز
            Point3d firstSubTap = subMainTaps[0];
            Point3d firstBayCtr = new Point3d(subMainPlans[0].Pts.Average(q => q.X), subMainPlans[0].Pts.Average(q => q.Y), 0.0);
            Point3d feedApproachPt = firstSubTap - uFeed * Math.Max(Mm(1100.0), feedMainOd * 4.5);
            Point3d zcvPt = feedApproachPt + uFeed * Mm(480.0);

            if (obsCtx != null && obsCtx.NeedsRouting)
            {
                if (!IsPointStrictlyValidInside(zcvPt, obsCtx, Mm(240.0)) || !IsPointStrictlyValidInside(feedApproachPt, obsCtx, Mm(220.0)))
                {
                    Point3d safeRiserEntry = EnsurePointStrictlyInsideZone(riserPt, firstBayCtr, uSub, uFeed, obsCtx, Mm(240.0));
                    Vector3d toFirst = firstSubTap - safeRiserEntry;
                    if (toFirst.Length > Mm(900.0))
                    {
                        Vector3d dirToFirst = toFirst.GetNormal();
                        zcvPt = EnsurePointStrictlyInsideZone(safeRiserEntry + dirToFirst * Mm(520.0), firstBayCtr, uSub, uFeed, obsCtx, Mm(240.0));
                        feedApproachPt = EnsurePointStrictlyInsideZone(zcvPt - uFeed * Mm(320.0), firstBayCtr, uSub, uFeed, obsCtx, Mm(200.0));
                    }
                    else
                    {
                        zcvPt = EnsurePointStrictlyInsideZone(zcvPt, firstBayCtr, uSub, uFeed, obsCtx, Mm(220.0));
                        feedApproachPt = EnsurePointStrictlyInsideZone(feedApproachPt, firstBayCtr, uSub, uFeed, obsCtx, Mm(200.0));
                    }
                }
            }

            var riserRoute = RoutePathStrictlyInside(riserPt, opt.PlaceZcvAndTdv ? (zcvPt - uFeed * Mm(180.0)) : firstSubTap, uSub, uFeed, obsCtx, feedMainOd);
            double zcvAngleRad = Math.Atan2(uFeed.Y, uFeed.X);

            if (opt.PlaceZcvAndTdv)
            {
                DrawTrimmedFirePolyline(tr, db, space, riserRoute, feedMainStartDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, true, blkScale, opt.PipeLabelUnit);

                var zRef = new BlockReference(zcvPt, zcvBlkId)
                {
                    Layer = PipeAccessoriesBuilder.FireEqLayer,
                    Rotation = zcvAngleRad,
                    ScaleFactors = blkSc3
                };
                space.AppendEntity(zRef);
                tr.AddNewlyCreatedDBObject(zRef, true);
                PipeAccessoryXDataHelper.Attach(tr, db, zRef, "ZCV", "ZCV", $"ZCV-{riserNo:00} ({FormatPipeDiameter(feedMainStartDn, opt.PipeLabelUnit)})", feedMainStartDn, 0.0);

                var zTag = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = zcvPt - uSub * Mm(360.0),
                    TextHeight = Mm(95.0),
                    Attachment = AttachmentPoint.MiddleCenter,
                    ColorIndex = 2,
                    Contents = $"ZCV-{riserNo:00}\\P{FormatPipeDiameter(feedMainStartDn, opt.PipeLabelUnit)} B.S. SCH40"
                };
                space.AppendEntity(zTag);
                tr.AddNewlyCreatedDBObject(zTag, true);
            }
            else
            {
                DrawTrimmedFirePolyline(tr, db, space, riserRoute, feedMainStartDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, true, blkScale, opt.PipeLabelUnit);
            }

            Point3d curFeedPt = opt.PlaceZcvAndTdv ? (zcvPt + uFeed * Mm(180.0)) : firstSubTap;
            int remFeedSpks = totalZoneSpks;
            double prevFeedDn = feedMainStartDn;

            Point3d farthestSpk = zonePts.Select(p => new Point3d(p.X, p.Y, 0.0)).OrderByDescending(p => p.DistanceTo(riserPt)).First();

            // 5. الخط الرئيسي (Feed Main) -> التفريعات الرئيسية (Sub-Mains) مع احترام حدود الـ Polyline والانحراف معها
            for (int sm = 0; sm < subMainPlans.Count; sm++)
            {
                var plan = subMainPlans[sm];
                bool isLastSubMain = (sm == subMainPlans.Count - 1);
                Point3d tapPt = subMainTaps[sm];

                double curFeedDn = Math.Max(
                    opt.MinSubMainDnMm,
                    SprinklerPolygonCalculator.GetUserSchedulePipeDn(Math.Max(1, remFeedSpks)));
                curFeedDn = Math.Min(prevFeedDn, curFeedDn);

                double subMainDn = ResolveSubMainDn(plan.Pts.Count, opt.HazardName, opt.MinSubMainDnMm, curFeedDn);
                double curFeedOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curFeedDn) * blkScale;
                double subOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, subMainDn) * blkScale;
                double curFeedLw = FireLineWidth(curFeedDn, blkScale);
                double subLw = FireLineWidth(subMainDn, blkScale);

                if (sm > 0 && Math.Abs(prevFeedDn - curFeedDn) >= 5.0)
                {
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevFeedDn) * blkScale;
                    double redLen = Math.Max(Mm(140.0), Math.Abs(prevOd - curFeedOd) * 2.4);
                    double avail = (tapPt - curFeedPt).DotProduct(uFeed);
                    double feedLatDiff = Math.Abs((tapPt - curFeedPt).DotProduct(uSub));
                    Point3d chkFRedEnd = curFeedPt + uFeed * (Mm(60.0) + redLen);
                    bool feedRedClear = feedLatDiff < Mm(25.0) && IsSegmentStrictlyClear(curFeedPt, chkFRedEnd, obsCtx, prevOd * 0.5);
                    if (feedRedClear && avail > redLen + Mm(200.0))
                    {
                        Point3d rStart = curFeedPt + uFeed * Mm(60.0);
                        Point3d rEnd = rStart + uFeed * redLen;
                        AppendFirePipeSeg(tr, db, space, curFeedPt, rStart, prevFeedDn, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit);
                        var redEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducerStyled(
                            redEnts, rStart, rEnd, uFeed, prevOd, curFeedOd, pipeLayer, opt.DoubleLinePipes,
                            FireLineWidth(prevFeedDn, blkScale), curFeedLw);
                        AppendEntities(tr, space, redEnts);
                        curFeedPt = rEnd;
                    }
                }

                Point3d subStartPt;
                if (!isLastSubMain)
                {
                    PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curFeedOd, subOd);
                    Point3d teeIn = tapPt - uFeed * tm.BodyHalfLen;
                    ConnectPipeAvoidingObstacles(tr, db, space, curFeedPt, teeIn, uFeed, uSub, curFeedDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, true, blkScale, opt.PipeLabelUnit, obsCtx);

                    var teeEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeTee90Styled(
                        teeEnts, tapPt, uFeed, uSub, curFeedOd, subOd, pipeLayer, opt.DoubleLinePipes, curFeedLw, subLw);
                    AppendEntities(tr, space, teeEnts);

                    curFeedPt = tapPt + uFeed * tm.BodyHalfLen;
                    subStartPt = tapPt + uSub * tm.BranchOutletDist;
                }
                else
                {
                    double rc = Math.Max(curFeedOd * 1.4, Mm(80.0));
                    double avail = Math.Max(Mm(60.0), (tapPt - curFeedPt).DotProduct(uFeed));
                    double trim = Math.Min(rc, Math.Max(curFeedOd * 0.65, avail * 0.40));
                    Point3d t1 = tapPt - uFeed * trim;
                    Point3d t2 = tapPt + uSub * trim;

                    ConnectPipeAvoidingObstacles(tr, db, space, curFeedPt, t1, uFeed, uSub, curFeedDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, true, blkScale, opt.PipeLabelUnit, obsCtx);

                    var elbEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbowStyled(
                        elbEnts, uFeed, uSub, t1, t2, curFeedOd, trim, PipeMaterial.SteelFire, pipeLayer, opt.DoubleLinePipes, curFeedLw);
                    AppendEntities(tr, space, elbEnts);

                    subStartPt = t2;

                    if (Math.Abs(curFeedDn - subMainDn) >= 5.0)
                    {
                        double redLen = Math.Max(Mm(120.0), Math.Abs(curFeedOd - subOd) * 2.2);
                        double minFirstSub = plan.Pts.Min(q => (q - tapPt).DotProduct(uSub));
                        if (minFirstSub > trim + redLen + Mm(120.0))
                        {
                            Point3d rEnd = t2 + uSub * redLen;
                            var rEnts = new List<Entity>();
                            PipeGeometryBuilder.BuildPipeReducerStyled(
                                rEnts, t2, rEnd, uSub, curFeedOd, subOd, pipeLayer, opt.DoubleLinePipes, curFeedLw, subLw);
                            AppendEntities(tr, space, rEnts);
                            subStartPt = rEnd;
                        }
                    }
                }

                // 6. المستوى الثاني والثالث: Sub-Main -> Branch Lines -> الرشاشات
                int subBranches = 0;
                int subCrosses = 0;
                DrawSubMainAndBranches(
                    tr, db, space,
                    subStartPt, tapPt, uSub, uFeed,
                    plan.Pts, subMainDn, opt, pipeLayer, blkScale, units,
                    ref subBranches, ref subCrosses, obsCtx);

                report.BranchLineCount += subBranches;
                report.CrossCount += subCrosses;

                prevFeedDn = curFeedDn;
                remFeedSpks = Math.Max(1, remFeedSpks - plan.Pts.Count);
            }

            // 7. محبس الاختبار والتصريف (TDV DN25) عند أبعد رشاش هيدروليكياً
            if (opt.PlaceZcvAndTdv)
            {
                Point3d tdvPt = FindSafeTdvPoint(farthestSpk, polyPts, uFeed, uSub, Mm(420.0), obsCtx);
                AppendFirePipeRouted(tr, db, space, farthestSpk, tdvPt, 25.0, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit, obsCtx);
                var tdvRef = new BlockReference(tdvPt, tdvBlkId)
                {
                    Layer = PipeAccessoriesBuilder.FireEqLayer,
                    ScaleFactors = blkSc3
                };
                space.AppendEntity(tdvRef);
                tr.AddNewlyCreatedDBObject(tdvRef, true);
                PipeAccessoryXDataHelper.Attach(tr, db, tdvRef, "FIRE_VALVE", "TDV", $"TDV-Z{riserNo:00} (DN25)", 25.0, opt.PipeElevationMm);

                var tdvTag = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = tdvPt + uSub * Mm(220.0),
                    TextHeight = Mm(80.0),
                    Attachment = AttachmentPoint.MiddleCenter,
                    ColorIndex = 2,
                    Contents = $"TDV-Z{riserNo:00} ({FormatPipeDiameter(25.0, opt.PipeLabelUnit)})"
                };
                space.AppendEntity(tdvTag);
                tr.AddNewlyCreatedDBObject(tdvTag, true);
            }

            if (obsCtx != null) report.ObstacleBypassCount = obsCtx.BypassCount;
            return report;
        }

        private static void DrawSubMainAndBranches(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d subStartPt, Point3d subAxisOrigin, Vector3d uSub, Vector3d uBranchPos,
            List<Point3d> bayPts, double startSubDn,
            SprinklerLayoutOptions opt, string pipeLayer, double blkScale, DrawingUnitContext units,
            ref int branchCount, ref int crossCount, FireObstacleRouterContext obsCtx = null)
        {
            if (bayPts == null || bayPts.Count == 0) return;

            double Mm(double mm) => units.MmToDrw(mm);
            double rowTol = Mm(Math.Max(Math.Min(opt.MaxSpacingXM, opt.MaxSpacingYM) * 1000.0 * 0.40, 420.0));

            var ordered = bayPts
                .Select(p => new
                {
                    Pt = p,
                    SubS = (p - subAxisOrigin).DotProduct(uSub),
                    SideD = (p - subAxisOrigin).DotProduct(uBranchPos)
                })
                .OrderBy(x => x.SubS)
                .ToList();

            var stations = new List<(double MeanS, List<Point3d> PosSide, List<Point3d> NegSide)>();
            foreach (var it in ordered)
            {
                if (stations.Count == 0 || Math.Abs(it.SubS - stations[stations.Count - 1].MeanS) > rowTol)
                {
                    var pos = new List<Point3d>();
                    var neg = new List<Point3d>();
                    if (it.SideD >= 0.0) pos.Add(it.Pt); else neg.Add(it.Pt);
                    stations.Add((it.SubS, pos, neg));
                }
                else
                {
                    var cur = stations[stations.Count - 1];
                    if (it.SideD >= 0.0) cur.PosSide.Add(it.Pt); else cur.NegSide.Add(it.Pt);
                    int cnt = cur.PosSide.Count + cur.NegSide.Count;
                    double meanS = (cur.PosSide.Sum(q => (q - subAxisOrigin).DotProduct(uSub)) +
                                    cur.NegSide.Sum(q => (q - subAxisOrigin).DotProduct(uSub))) / cnt;
                    stations[stations.Count - 1] = (meanS, cur.PosSide, cur.NegSide);
                }
            }

            Point3d curSubPt = subStartPt;
            int remSpks = bayPts.Count;
            double prevSubDn = startSubDn;

            for (int i = 0; i < stations.Count; i++)
            {
                var st = stations[i];
                bool isLast = (i == stations.Count - 1);
                Point3d tapPt = subAxisOrigin + uSub * st.MeanS;
                bool tapShifted = false;
                if (obsCtx != null && obsCtx.NeedsRouting && !IsPointStrictlyValidInside(tapPt, obsCtx, Mm(180.0), obsMarginOverrideDrw: Mm(100.0)))
                {
                    var rowAll = new List<Point3d>(st.PosSide.Count + st.NegSide.Count);
                    rowAll.AddRange(st.PosSide);
                    rowAll.AddRange(st.NegSide);
                    Point3d rowCtr = rowAll.Count > 0
                        ? new Point3d(rowAll.Average(q => q.X), rowAll.Average(q => q.Y), 0.0)
                        : tapPt;
                    tapPt = EnsurePointStrictlyInsideZone(tapPt, rowCtr, uBranchPos, uSub, obsCtx, Mm(200.0));
                    tapShifted = true;
                }

                List<Point3d> posList;
                List<Point3d> negList;
                if (tapShifted)
                {
                    var combinedRow = new List<Point3d>(st.PosSide.Count + st.NegSide.Count);
                    combinedRow.AddRange(st.PosSide);
                    combinedRow.AddRange(st.NegSide);
                    posList = combinedRow.Where(p => (p - tapPt).DotProduct(uBranchPos) >= 0.0).OrderBy(p => (p - tapPt).DotProduct(uBranchPos)).ToList();
                    negList = combinedRow.Where(p => (p - tapPt).DotProduct(uBranchPos) < 0.0).OrderBy(p => (p - tapPt).DotProduct(-uBranchPos)).ToList();
                }
                else
                {
                    posList = st.PosSide.OrderBy(p => (p - tapPt).DotProduct(uBranchPos)).ToList();
                    negList = st.NegSide.OrderBy(p => (p - tapPt).DotProduct(-uBranchPos)).ToList();
                }
                int stTotal = posList.Count + negList.Count;
                if (stTotal == 0) continue;

                double curSubDn = Math.Min(prevSubDn, ResolveSubMainDn(remSpks, opt.HazardName, opt.MinSubMainDnMm, startSubDn));
                double curSubOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curSubDn) * blkScale;
                double curSubLw = FireLineWidth(curSubDn, blkScale);

                if (i > 0 && Math.Abs(prevSubDn - curSubDn) >= 5.0)
                {
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevSubDn) * blkScale;
                    double redLen = Math.Max(Mm(110.0), Math.Abs(prevOd - curSubOd) * 2.2);
                    double avail = (tapPt - curSubPt).DotProduct(uSub);
                    double latDiff = Math.Abs((tapPt - curSubPt).DotProduct(uBranchPos));
                    Point3d chkRedEnd = curSubPt + uSub * (Mm(45.0) + redLen);
                    bool redClear = latDiff < Mm(25.0) && IsSegmentStrictlyClear(curSubPt, chkRedEnd, obsCtx, prevOd * 0.5);
                    if (redClear && avail > redLen + Mm(160.0))
                    {
                        Point3d rStart = curSubPt + uSub * Mm(45.0);
                        Point3d rEnd = rStart + uSub * redLen;
                        AppendFirePipeSeg(tr, db, space, curSubPt, rStart, prevSubDn, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit);
                        var rEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducerStyled(
                            rEnts, rStart, rEnd, uSub, prevOd, curSubOd, pipeLayer, opt.DoubleLinePipes,
                            FireLineWidth(prevSubDn, blkScale), curSubLw);
                        AppendEntities(tr, space, rEnts);
                        curSubPt = rEnd;
                    }
                }

                bool writeSubTag = opt.LabelEveryPipeSegment || (i == 0 || i == stations.Count / 2);

                if (posList.Count > 0 && negList.Count > 0)
                {
                    double dnPos = Math.Min(curSubDn, SprinklerPolygonCalculator.GetUserSchedulePipeDn(posList.Count));
                    double dnNeg = Math.Min(curSubDn, SprinklerPolygonCalculator.GetUserSchedulePipeDn(negList.Count));
                    double odPos = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnPos) * blkScale;
                    double odNeg = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnNeg) * blkScale;
                    double lwPos = FireLineWidth(dnPos, blkScale);
                    double lwNeg = FireLineWidth(dnNeg, blkScale);

                    PipeCrossMetrics cm = PipeGeometryBuilder.ComputeCrossMetrics(curSubOd, odPos, odNeg);
                    Point3d inEnd = tapPt - uSub * cm.BodyHalfLen;
                    ConnectPipeAvoidingObstacles(tr, db, space, curSubPt, inEnd, uSub, uBranchPos, curSubDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, writeSubTag, blkScale, opt.PipeLabelUnit, obsCtx);

                    if (!isLast)
                    {
                        var crossEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeCross90Styled(
                            crossEnts, tapPt, uSub, uBranchPos, curSubOd, odPos, odNeg, pipeLayer, opt.DoubleLinePipes, curSubLw, lwPos, lwNeg);
                        AppendEntities(tr, space, crossEnts);
                        crossCount++;
                        curSubPt = tapPt + uSub * cm.BodyHalfLen;
                    }
                    else
                    {
                        double headOd = Math.Max(odPos, odNeg);
                        var bullEnts = new List<Entity>();
                        PipeTeeMetrics bm = PipeGeometryBuilder.BuildPipeTee90Styled(
                            bullEnts, tapPt, uBranchPos, -uSub, headOd, curSubOd, pipeLayer, opt.DoubleLinePipes,
                            Math.Max(lwPos, lwNeg), curSubLw);
                        AppendEntities(tr, space, bullEnts);

                        Point3d bullIn = tapPt - uSub * bm.BranchOutletDist;
                        if ((bullIn - inEnd).DotProduct(uSub) > Mm(10.0))
                            AppendFirePipeSeg(tr, db, space, inEnd, bullIn, curSubDn, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit);
                        cm.OutletDistPos = bm.BodyHalfLen;
                        cm.OutletDistNeg = bm.BodyHalfLen;
                        curSubPt = tapPt;
                    }

                    DrawSingleBranchLine(tr, db, space, tapPt + uBranchPos * cm.OutletDistPos, tapPt, uBranchPos, posList, dnPos, opt, pipeLayer, blkScale, units, writeTag: opt.LabelEveryPipeSegment || (i == 0 || isLast), obsCtx: obsCtx);
                    DrawSingleBranchLine(tr, db, space, tapPt - uBranchPos * cm.OutletDistNeg, tapPt, -uBranchPos, negList, dnNeg, opt, pipeLayer, blkScale, units, writeTag: opt.LabelEveryPipeSegment || (i == 0 || isLast), obsCtx: obsCtx);
                    branchCount += 2;
                }
                else
                {
                    bool isPos = posList.Count > 0;
                    var bList = isPos ? posList : negList;
                    Vector3d bDir = isPos ? uBranchPos : -uBranchPos;
                    double brDn = Math.Min(curSubDn, SprinklerPolygonCalculator.GetUserSchedulePipeDn(bList.Count));
                    double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, brDn) * blkScale;
                    double brLw = FireLineWidth(brDn, blkScale);

                    Point3d brStart;
                    if (!isLast)
                    {
                        PipeTeeMetrics tm = PipeGeometryBuilder.ComputeTeeMetrics(curSubOd, brOd);
                        Point3d inEnd = tapPt - uSub * tm.BodyHalfLen;
                        ConnectPipeAvoidingObstacles(tr, db, space, curSubPt, inEnd, uSub, uBranchPos, curSubDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, writeSubTag, blkScale, opt.PipeLabelUnit, obsCtx);

                        var teeEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeTee90Styled(
                            teeEnts, tapPt, uSub, bDir, curSubOd, brOd, pipeLayer, opt.DoubleLinePipes, curSubLw, brLw);
                        AppendEntities(tr, space, teeEnts);

                        curSubPt = tapPt + uSub * tm.BodyHalfLen;
                        brStart = tapPt + bDir * tm.BranchOutletDist;
                    }
                    else
                    {
                        double rc = Math.Max(curSubOd * 1.4, Mm(65.0));
                        double avail = Math.Max(Mm(50.0), (tapPt - curSubPt).DotProduct(uSub));
                        double trim = Math.Min(rc, Math.Max(curSubOd * 0.65, avail * 0.40));
                        Point3d t1 = tapPt - uSub * trim;
                        Point3d t2 = tapPt + bDir * trim;

                        ConnectPipeAvoidingObstacles(tr, db, space, curSubPt, t1, uSub, uBranchPos, curSubDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, writeSubTag, blkScale, opt.PipeLabelUnit, obsCtx);

                        var elbEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeElbowStyled(
                            elbEnts, uSub, bDir, t1, t2, curSubOd, trim, PipeMaterial.SteelFire, pipeLayer, opt.DoubleLinePipes, curSubLw);
                        AppendEntities(tr, space, elbEnts);

                        brStart = t2;
                        curSubPt = tapPt;
                    }

                    DrawSingleBranchLine(tr, db, space, brStart, tapPt, bDir, bList, brDn, opt, pipeLayer, blkScale, units, writeTag: opt.LabelEveryPipeSegment || (i == 0 || isLast), obsCtx: obsCtx);
                    branchCount++;
                }

                prevSubDn = curSubDn;
                remSpks = Math.Max(1, remSpks - stTotal);
            }
        }

        private static void DrawSingleBranchLine(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d brStartPt, Point3d tapOrigin, Vector3d brDir,
            List<Point3d> heads, double startDn,
            SprinklerLayoutOptions opt, string pipeLayer, double blkScale, DrawingUnitContext units,
            bool writeTag, FireObstacleRouterContext obsCtx = null)
        {
            if (heads == null || heads.Count == 0) return;
            double Mm(double mm) => units.MmToDrw(mm);

            Point3d curPt = brStartPt;
            double curDn = startDn;
            int total = heads.Count;
            Vector3d brPerp = new Vector3d(-brDir.Y, brDir.X, 0.0);

            for (int k = 0; k < total; k++)
            {
                int rem = total - k;
                double nextDn = Math.Min(curDn, SprinklerPolygonCalculator.GetUserSchedulePipeDn(rem));

                double distAlong = (heads[k] - tapOrigin).DotProduct(brDir);
                double minDist = (brStartPt - tapOrigin).DotProduct(brDir);
                Point3d projPt = tapOrigin + brDir * Math.Max(distAlong, minDist);
                double sideShift = heads[k].DistanceTo(projPt);

                // إذا تمت إزاحة الرشاش جانبياً عن عمود، وكانت النقطة المسقطة projPt داخل العمود أو قريبة جداً منه:
                // نوجّه الفرع بشكل متعامد 90° مباشرة إلى موقع الرشاش الفعلي heads[k] بدون إدخال أي ماسورة داخل العمود!
                bool projBlocked = obsCtx != null && obsCtx.HasObstacles &&
                    IsPointInsideAnyObstacle(new Point2d(projPt.X, projPt.Y), obsCtx.Obstacles, Math.Min(obsCtx.ClearanceDrw, Mm(140.0)));
                bool routeDirectlyToHead = sideShift > Mm(50.0) && projBlocked;
                Point3d targetPt = routeDirectlyToHead ? heads[k] : projPt;
                double curLatShift = Math.Abs((targetPt - curPt).DotProduct(brPerp));

                if (k > 0 && Math.Abs(curDn - nextDn) >= 5.0 && curLatShift < Mm(25.0))
                {
                    double odPrev = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curDn) * blkScale;
                    double odNext = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, nextDn) * blkScale;
                    double spkClear = Math.Max(odPrev * 0.70, Mm(80.0));
                    double redLen = Math.Max(Mm(90.0), Math.Abs(odPrev - odNext) * 2.2);
                    double avail = (targetPt - curPt).DotProduct(brDir);

                    Point3d chkBrRedEnd = curPt + brDir * (spkClear + redLen);
                    bool brRedClear = IsSegmentStrictlyClear(curPt, chkBrRedEnd, obsCtx, odPrev * 0.5);
                    if (brRedClear && avail > spkClear + redLen + Mm(75.0))
                    {
                        Point3d rStart = curPt + brDir * spkClear;
                        Point3d rEnd = rStart + brDir * redLen;
                        AppendFirePipeSeg(tr, db, space, curPt, rStart, curDn, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit);
                        var rEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducerStyled(
                            rEnts, rStart, rEnd, brDir, odPrev, odNext, pipeLayer, opt.DoubleLinePipes,
                            FireLineWidth(curDn, blkScale), FireLineWidth(nextDn, blkScale));
                        AppendEntities(tr, space, rEnts);
                        curPt = rEnd;
                    }
                }
                curDn = nextDn;

                bool showSegTag = writeTag;
                if (curLatShift > Mm(25.0))
                {
                    ConnectPipeAvoidingObstacles(tr, db, space, curPt, targetPt, brDir, brPerp, curDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, showSegTag, blkScale, opt.PipeLabelUnit, obsCtx);
                }
                else if ((targetPt - curPt).DotProduct(brDir) > Mm(15.0))
                {
                    AppendFirePipeRouted(tr, db, space, curPt, targetPt, curDn, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, showSegTag, blkScale, opt.PipeLabelUnit, obsCtx);
                }

                if (!routeDirectlyToHead && sideShift > Mm(50.0))
                    AppendFirePipeRouted(tr, db, space, projPt, heads[k], 25.0, pipeLayer, opt.PipeElevationMm, opt.DoubleLinePipes, false, blkScale, opt.PipeLabelUnit, obsCtx);

                curPt = targetPt;
            }

            double endOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, curDn) * blkScale;
            var capEnts = new List<Entity>();
            PipeGeometryBuilder.AddCouplingHub(
                capEnts, curPt + brDir * Mm(20.0), brDir, endOd, pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
            AppendEntities(tr, space, capEnts);
        }

        private static double ResolveSubMainDn(int spkCount, string hazardName, double minSubMainDnMm, double feedMainDn)
        {
            double nfpaDn = SprinklerPolygonCalculator.GetUserSchedulePipeDn(Math.Max(1, spkCount));
            if (minSubMainDnMm > 1.0)
                return Math.Min(Math.Max(minSubMainDnMm, feedMainDn), Math.Max(minSubMainDnMm, nfpaDn));
            return Math.Min(feedMainDn, nfpaDn);
        }

        private static double FireLineWidth(double dnMm, double blkScale)
        {
            return (dnMm >= 100.0 ? 48.0 : (dnMm >= 65.0 ? 36.0 : 20.0)) * blkScale;
        }

        private static string FormatDnInch(double dnMm)
        {
            if (dnMm >= 140.0) return "Ø6\"";
            if (dnMm >= 120.0) return "Ø5\"";
            if (dnMm >= 95.0) return "Ø4\"";
            if (dnMm >= 75.0) return "Ø3\"";
            if (dnMm >= 60.0) return "Ø2.5\"";
            if (dnMm >= 48.0) return "Ø2\"";
            if (dnMm >= 38.0) return "Ø1.5\"";
            if (dnMm >= 30.0) return "Ø1.25\"";
            return "Ø1\"";
        }

        private static string FormatDnMm(double dnMm)
        {
            if (dnMm >= 140.0) return "Ø150mm";
            if (dnMm >= 120.0) return "Ø125mm";
            if (dnMm >= 95.0) return "Ø100mm";
            if (dnMm >= 75.0) return "Ø80mm";
            if (dnMm >= 60.0) return "Ø65mm";
            if (dnMm >= 48.0) return "Ø50mm";
            if (dnMm >= 38.0) return "Ø40mm";
            if (dnMm >= 30.0) return "Ø32mm";
            return "Ø25mm";
        }

        private static string FormatPipeDiameter(double dnMm, FirePipeLabelUnit unit)
        {
            if (unit == FirePipeLabelUnit.Millimeters)
                return FormatDnMm(dnMm);
            if (unit == FirePipeLabelUnit.Both)
                return $"{FormatDnInch(dnMm)} ({FormatDnMm(dnMm).TrimStart('Ø')})";
            return FormatDnInch(dnMm);
        }

        private static void AppendFirePipeSeg(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d p1, Point3d p2, double dnMm, double elvMm, bool doubleLine,
            bool addTag, double blkScale, FirePipeLabelUnit labelUnit = FirePipeLabelUnit.Inch)
        {
            double len = p1.DistanceTo(p2);
            if (len < 15.0 * blkScale) return;

            string pipeLyr = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");
            double odMm = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnMm);
            double odDrw = odMm * blkScale;
            Vector3d dir = (p2 - p1).GetNormal();

            if (doubleLine)
            {
                Vector3d perp = DuctGeometryBuilder.Perp2D(dir) * (odDrw * 0.5);
                var leftLn = new Line(p1 + perp, p2 + perp) { Layer = pipeLyr };
                var rightLn = new Line(p1 - perp, p2 - perp) { Layer = pipeLyr };
                var cl = new Line(p1, p2) { Layer = PipeCatalog.PipeCenterLayer };
                space.AppendEntity(leftLn); tr.AddNewlyCreatedDBObject(leftLn, true);
                space.AppendEntity(rightLn); tr.AddNewlyCreatedDBObject(rightLn, true);
                space.AppendEntity(cl); tr.AddNewlyCreatedDBObject(cl, true);

                PipeXDataHelper.AttachPipeData(
                    tr, db, cl, leftLn, rightLn,
                    PipeMaterial.SteelFire, "FF", dnMm, odMm, elvMm, 0.0, true, dir);
            }
            else
            {
                double lw = FireLineWidth(dnMm, blkScale);
                var pl = new DbPolyline(2);
                pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), 0.0, lw, lw);
                pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0.0, lw, lw);
                pl.Layer = pipeLyr;
                pl.ColorIndex = 10;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);

                PipeXDataHelper.EnsureRegApp(tr, db);
                string plHandle = pl.Handle.ToString();
                PipeXDataHelper.AttachToEntity(
                    pl, PipeMaterial.SteelFire, "FF", dnMm, odMm, elvMm, 0.0, false, dir, plHandle, "0", "0");
            }

            if (addTag && len >= 350.0 * blkScale)
            {
                Point3d mid = p1 + (p2 - p1) * 0.5;
                Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                double ang = Math.Atan2(dir.Y, dir.X);
                if (ang > Math.PI * 0.5 || ang <= -Math.PI * 0.5)
                {
                    ang += Math.PI;
                    perp = -perp;
                }

                string lbl = FormatPipeDiameter(dnMm, labelUnit);
                double maxFitH = (len * 0.65) / Math.Max(3.0, lbl.Length * 0.62);
                double textH = Math.Max(46.0 * blkScale, Math.Min(86.0 * blkScale, maxFitH));
                double halfPipe = doubleLine ? (odDrw * 0.5) : (FireLineWidth(dnMm, blkScale) * 0.5);
                double off = halfPipe + Math.Max(65.0 * blkScale, textH * 0.70);

                var mt = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = mid + perp * off,
                    Rotation = ang,
                    TextHeight = textH,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = 7,
                    Contents = lbl
                };
                try
                {
                    mt.BackgroundFill = true;
                    mt.UseBackgroundColor = true;
                    mt.BackgroundScaleFactor = 1.12;
                }
                catch { }
                space.AppendEntity(mt);
                tr.AddNewlyCreatedDBObject(mt, true);
            }
        }

        private static List<Point3d> BuildClean2LegOrtho(Point3d a, Point3d b, Vector3d firstAxis, Vector3d secondAxis, double minLeg)
        {
            Vector3d diff = b - a;
            double d1 = diff.DotProduct(firstAxis);
            double d2 = diff.DotProduct(secondAxis);
            var pts = new List<Point3d> { a };
            if (Math.Abs(d1) > minLeg && Math.Abs(d2) > minLeg)
                pts.Add(a + firstAxis * d1);
            pts.Add(b);
            return pts;
        }

        private static void DrawTrimmedFirePolyline(
            Transaction tr, Database db, BlockTableRecord space,
            List<Point3d> pts, double dnMm, string pipeLayer, double elvMm, bool doubleLine,
            bool addTag, double blkScale, FirePipeLabelUnit labelUnit = FirePipeLabelUnit.Inch)
        {
            if (pts == null || pts.Count < 2) return;
            double odDrw = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnMm) * blkScale;
            double lw = FireLineWidth(dnMm, blkScale);
            double rc = Math.Max(odDrw * 1.5, 70.0 * blkScale);

            int segCount = pts.Count - 1;
            var starts = new Point3d[segCount];
            var ends = new Point3d[segCount];
            for (int i = 0; i < segCount; i++) { starts[i] = pts[i]; ends[i] = pts[i + 1]; }

            for (int i = 1; i < pts.Count - 1; i++)
            {
                Vector3d v1 = pts[i] - pts[i - 1];
                Vector3d v2 = pts[i + 1] - pts[i];
                double l1 = v1.Length, l2 = v2.Length;
                if (l1 < 30.0 * blkScale || l2 < 30.0 * blkScale) continue;
                Vector3d d1 = v1.GetNormal(), d2 = v2.GetNormal();
                double dot = Math.Max(-1.0, Math.Min(1.0, d1.DotProduct(d2)));
                double turnAngle = Math.Acos(dot);
                if (turnAngle < (6.0 * Math.PI / 180.0) || turnAngle > (172.0 * Math.PI / 180.0)) continue;

                double tanHalf = Math.Tan(turnAngle * 0.5);
                if (tanHalf < 1e-4) continue;
                double desiredTan = rc * tanHalf;
                double tanDist = Math.Min(desiredTan, Math.Min(l1, l2) * 0.42);
                double effRc = tanDist / tanHalf;
                if (tanDist < 12.0 * blkScale || effRc < odDrw * 0.55) continue;

                Point3d t1 = pts[i] - d1 * tanDist;
                Point3d t2 = pts[i] + d2 * tanDist;
                ends[i - 1] = t1;
                starts[i] = t2;

                var elbEnts = new List<Entity>();
                PipeGeometryBuilder.BuildPipeElbowStyled(
                    elbEnts, d1, d2, t1, t2, odDrw, effRc, PipeMaterial.SteelFire, pipeLayer, doubleLine, lw);
                AppendEntities(tr, space, elbEnts);
            }

            for (int i = 0; i < segCount; i++)
            {
                if (starts[i].DistanceTo(ends[i]) > 15.0 * blkScale)
                    AppendFirePipeSeg(tr, db, space, starts[i], ends[i], dnMm, elvMm, doubleLine, addTag, blkScale, labelUnit);
            }
        }

        // =====================================================================
        // دوال قراءة بلوكات الأعمدة مرة واحدة + استخراج البصمة الهندسية الدقيقة
        // =====================================================================
        private static string GetEffectiveBlockName(Transaction tr, BlockReference br)
        {
            if (br == null) return "";
            try
            {
                ObjectId btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                if (!btrId.IsNull && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)
                    return btr.Name ?? "";
            }
            catch { }
            return br.Name ?? "";
        }

        private static bool IsEntityLayerVisible(Transaction tr, Database db, string layerName)
        {
            if (string.IsNullOrEmpty(layerName) || db == null) return true;
            try
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName) && tr.GetObject(lt[layerName], OpenMode.ForRead) is LayerTableRecord ltr)
                    return !ltr.IsOff && !ltr.IsFrozen;
            }
            catch { }
            return true;
        }

        private static List<Point2d> TransformPolygon2d(List<Point2d> localPts, Matrix3d xf)
        {
            if (localPts == null || localPts.Count < 3) return null;
            var res = new List<Point2d>(localPts.Count);
            foreach (var p in localPts)
            {
                Point3d tp = new Point3d(p.X, p.Y, 0.0).TransformBy(xf);
                res.Add(new Point2d(tp.X, tp.Y));
            }
            return res;
        }

        private static List<Point2d> ExtractSolidPolygonTransformed(Solid sol, Matrix3d xf)
        {
            if (sol == null) return null;
            try
            {
                var raw = new List<Point2d>(4);
                for (short vi = 0; vi < 4; vi++)
                {
                    Point3d tp = sol.GetPointAt(vi).TransformBy(xf);
                    Point2d p2 = new Point2d(tp.X, tp.Y);
                    if (!raw.Any(q => q.GetDistanceTo(p2) < 1e-4))
                        raw.Add(p2);
                }
                if (raw.Count < 3) return null;
                // ترتيب الزوايا دائرياً حول المركز لتجنب الترتيب المتقاطع (bowtie Z-order) في AutoCAD Solid
                double cx = raw.Average(q => q.X);
                double cy = raw.Average(q => q.Y);
                return raw.OrderBy(q => Math.Atan2(q.Y - cy, q.X - cx)).ToList();
            }
            catch { return null; }
        }

        private static List<List<Point2d>> ExtractHatchLoopsTransformed(Hatch ht, Matrix3d xf)
        {
            var loopsOut = new List<List<Point2d>>();
            if (ht == null) return loopsOut;
            try
            {
                int loopCount = ht.NumberOfLoops;
                for (int li = 0; li < loopCount; li++)
                {
                    HatchLoop loop = ht.GetLoopAt(li);
                    if (loop == null) continue;
                    var pts = new List<Point2d>();

                    if (loop.IsPolyline && loop.Polyline != null)
                    {
                        var bvc = loop.Polyline;
                        for (int k = 0; k < bvc.Count; k++)
                        {
                            Point2d v = bvc[k].Vertex;
                            Point3d tp = new Point3d(v.X, v.Y, 0.0).TransformBy(xf);
                            Point2d p2 = new Point2d(tp.X, tp.Y);
                            if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p2) > 1e-4)
                                pts.Add(p2);
                        }
                    }
                    else if (loop.Curves != null)
                    {
                        foreach (Curve2d c2d in loop.Curves)
                        {
                            if (c2d == null) continue;
                            if (c2d is CircularArc2d arc2d)
                            {
                                Point2d[] samples = arc2d.GetSamplePoints(8);
                                foreach (var sp in samples)
                                {
                                    Point3d tp = new Point3d(sp.X, sp.Y, 0.0).TransformBy(xf);
                                    Point2d p2 = new Point2d(tp.X, tp.Y);
                                    if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p2) > 1e-4)
                                        pts.Add(p2);
                                }
                            }
                            else
                            {
                                Point3d tp1 = new Point3d(c2d.StartPoint.X, c2d.StartPoint.Y, 0.0).TransformBy(xf);
                                Point2d p2a = new Point2d(tp1.X, tp1.Y);
                                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p2a) > 1e-4)
                                    pts.Add(p2a);

                                Point3d tp2 = new Point3d(c2d.EndPoint.X, c2d.EndPoint.Y, 0.0).TransformBy(xf);
                                Point2d p2b = new Point2d(tp2.X, tp2.Y);
                                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p2b) > 1e-4)
                                    pts.Add(p2b);
                            }
                        }
                    }

                    if (pts.Count >= 2 && pts[0].GetDistanceTo(pts[pts.Count - 1]) <= 1e-3)
                        pts.RemoveAt(pts.Count - 1);
                    if (pts.Count >= 3)
                        loopsOut.Add(pts);
                }
            }
            catch { }
            return loopsOut;
        }

        private static bool TryBuildValidatedObstacle(
            List<Point2d> worldPts, DrawingUnitContext units, bool hintedColumn, bool treatAsColumns, double maxZoneAreaM2,
            out FireObstacleZone obsZone)
        {
            obsZone = null;
            if (worldPts == null || worldPts.Count < 3) return false;

            SprinklerPolygonCalculator.GetBounds(worldPts, out double ox1, out double oy1, out double ox2, out double oy2);
            double wMm = (ox2 - ox1) * units.MmPerDrawingUnit;
            double hMm = (oy2 - oy1) * units.MmPerDrawingUnit;
            double oArea = SprinklerPolygonCalculator.ComputeAreaM2(worldPts) * units.MmPerDrawingUnit * units.MmPerDrawingUnit;

            if (wMm < 60.0 || hMm < 60.0 || oArea < 0.008) return false;

            double minDimMm = Math.Min(wMm, hMm);
            double maxDimMm = Math.Max(wMm, hMm);

            if (treatAsColumns)
            {
                // رفض أي إطار خارجي كبير للمبنى أو حدود الدور داخل البلوك (لا يحجب الفراغ الكلي للبلوك أبداً!)
                double colAreaCap = Math.Min(12.0, Math.Max(6.0, maxZoneAreaM2 * 0.20));
                if (oArea > colAreaCap) return false;
                if (wMm > 4500.0 && hMm > 4500.0) return false;
                if (maxDimMm > 14000.0) return false;
            }
            else
            {
                if (maxZoneAreaM2 > 1.0 && oArea > maxZoneAreaM2 * 0.85) return false;
            }

            bool isColSize = (oArea <= 5.5 && maxDimMm <= 2600.0) || (hintedColumn && oArea <= 6.5 && minDimMm <= 2200.0 && maxDimMm <= 3200.0);
            obsZone = new FireObstacleZone
            {
                Polygon = worldPts,
                MinX = ox1, MinY = oy1, MaxX = ox2, MaxY = oy2,
                AreaM2 = oArea,
                IsColumn = isColSize
            };
            return true;
        }

        /// <summary>
        /// تجميع الخطوط المنفصلة (Unjoined Lines) داخل بلوك الأعمدة إلى أعمدة فردية بدقة مع حساب أصغر مستطيل محيط مائل (Min-Area OBB)
        /// لتجاهل خطوط المحاور الطويلة وتجاهل الخطوط القطرية X داخل الأعمدة!
        /// </summary>
        private static List<List<Point2d>> ClusterLooseLinesIntoColumnPolygons(
            List<(Point2d A, Point2d B)> rawSegs, DrawingUnitContext units)
        {
            var result = new List<List<Point2d>>();
            if (rawSegs == null || rawSegs.Count < 3) return result;

            double minSegDrw = units.MmToDrw(40.0);
            double maxSegDrw = units.MmToDrw(3800.0);
            double connTol = units.MmToDrw(35.0);

            var segs = new List<(Point2d A, Point2d B, double MinX, double MinY, double MaxX, double MaxY)>();
            foreach (var seg0 in rawSegs)
            {
                double len = seg0.A.GetDistanceTo(seg0.B);
                if (len < minSegDrw || len > maxSegDrw) continue;
                segs.Add((
                    seg0.A, seg0.B,
                    Math.Min(seg0.A.X, seg0.B.X) - connTol,
                    Math.Min(seg0.A.Y, seg0.B.Y) - connTol,
                    Math.Max(seg0.A.X, seg0.B.X) + connTol,
                    Math.Max(seg0.A.Y, seg0.B.Y) + connTol));
            }
            if (segs.Count < 3) return result;

            segs = segs.OrderBy(segIt => segIt.MinX).ToList();
            int segCount = segs.Count;
            var parent = new int[segCount];
            for (int idx0 = 0; idx0 < segCount; idx0++) parent[idx0] = idx0;

            int FindRoot(int nodeIdx)
            {
                while (parent[nodeIdx] != nodeIdx)
                {
                    parent[nodeIdx] = parent[parent[nodeIdx]];
                    nodeIdx = parent[nodeIdx];
                }
                return nodeIdx;
            }

            for (int idxA = 0; idxA < segCount; idxA++)
            {
                var si = segs[idxA];
                for (int idxB = idxA + 1; idxB < segCount; idxB++)
                {
                    var sj = segs[idxB];
                    if (sj.MinX > si.MaxX) break;
                    if (sj.MaxY < si.MinY || sj.MinY > si.MaxY) continue;

                    if (si.A.GetDistanceTo(sj.A) <= connTol || si.A.GetDistanceTo(sj.B) <= connTol ||
                        si.B.GetDistanceTo(sj.A) <= connTol || si.B.GetDistanceTo(sj.B) <= connTol)
                    {
                        int rootA = FindRoot(idxA), rootB = FindRoot(idxB);
                        if (rootA != rootB) parent[rootA] = rootB;
                    }
                }
            }

            var groups = new Dictionary<int, List<(Point2d A, Point2d B)>>();
            for (int idx0 = 0; idx0 < segCount; idx0++)
            {
                int rootId = FindRoot(idx0);
                if (!groups.TryGetValue(rootId, out var grp))
                {
                    grp = new List<(Point2d A, Point2d B)>();
                    groups[rootId] = grp;
                }
                grp.Add((segs[idx0].A, segs[idx0].B));
            }

            double minDimDrw = units.MmToDrw(80.0);
            double maxDimDrw = units.MmToDrw(3600.0);

            foreach (var grp in groups.Values)
            {
                if (grp.Count < 3 || grp.Count > 120) continue;
                var pts = new List<Point2d>(grp.Count * 2);
                var candAngles = new List<double>();
                foreach (var seg in grp)
                {
                    pts.Add(seg.A);
                    pts.Add(seg.B);
                    double segAng = Math.Atan2(seg.B.Y - seg.A.Y, seg.B.X - seg.A.X);
                    while (segAng >= Math.PI * 0.5) segAng -= Math.PI * 0.5;
                    while (segAng < 0.0) segAng += Math.PI * 0.5;
                    if (!candAngles.Any(candA => Math.Abs(candA - segAng) < 0.02))
                        candAngles.Add(segAng);
                }
                if (candAngles.Count == 0) candAngles.Add(0.0);

                // اختيار الزاوية ذات أصغر مساحة محيطة (Min-Area OBB) حتى لا تنحرف بسبب الخطوط القطرية X داخل العمود
                double bestArea = double.MaxValue;
                List<Point2d> bestBox = null;
                double bestW = 0.0, bestH = 0.0;

                foreach (double tryAng in candAngles)
                {
                    double cm = Math.Cos(-tryAng), sm = Math.Sin(-tryAng);
                    double cp = Math.Cos(tryAng), sp = Math.Sin(tryAng);
                    double lx0 = double.MaxValue, ly0 = double.MaxValue;
                    double lx1 = double.MinValue, ly1 = double.MinValue;
                    foreach (var ptItem in pts)
                    {
                        double lx = ptItem.X * cm - ptItem.Y * sm;
                        double ly = ptItem.X * sm + ptItem.Y * cm;
                        if (lx < lx0) lx0 = lx;
                        if (lx > lx1) lx1 = lx;
                        if (ly < ly0) ly0 = ly;
                        if (ly > ly1) ly1 = ly;
                    }
                    double boxW = lx1 - lx0, boxH = ly1 - ly0;
                    double boxArea = boxW * boxH;
                    if (boxArea < bestArea)
                    {
                        bestArea = boxArea;
                        bestW = boxW;
                        bestH = boxH;
                        bestBox = new List<Point2d>
                        {
                            new Point2d(lx0 * cp - ly0 * sp, lx0 * sp + ly0 * cp),
                            new Point2d(lx1 * cp - ly0 * sp, lx1 * sp + ly0 * cp),
                            new Point2d(lx1 * cp - ly1 * sp, lx1 * sp + ly1 * cp),
                            new Point2d(lx0 * cp - ly1 * sp, lx0 * sp + ly1 * cp)
                        };
                    }
                }

                if (bestBox != null && bestW >= minDimDrw && bestH >= minDimDrw && bestW <= maxDimDrw && bestH <= maxDimDrw)
                    result.Add(bestBox);
            }

            return result;
        }

        private static void ExtractObstaclesFromBlockRecursive(
            Transaction tr, Database db, BlockReference br, Matrix3d parentXf,
            DrawingUnitContext units, bool treatAsColumns, double maxZoneAreaM2,
            List<FireObstacleZone> outZones, int depth)
        {
            if (br == null || depth > 6) return;
            if (!IsEntityLayerVisible(tr, db, br.Layer)) return;

            Matrix3d curXf = parentXf * br.BlockTransform;
            ObjectId btrId = br.BlockTableRecord;
            if (btrId.IsNull) return;
            if (!(tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)) return;

            var localZones = new List<FireObstacleZone>();
            var looseLines = new List<(Point2d A, Point2d B)>();
            double closeTolDrw = units.MmToDrw(45.0);
            double dupTolDrw = units.MmToDrw(100.0);

            foreach (ObjectId cid in btr)
            {
                if (cid.IsNull || cid.IsErased) continue;
                if (!(tr.GetObject(cid, OpenMode.ForRead) is Entity ce)) continue;

                // تجاهل النصوص والأبعاد والرموز والطبقات المخفية/المجمدة
                if (ce is DBText || ce is MText || ce is AttributeDefinition || ce is AttributeReference ||
                    ce is Dimension || ce is Leader || ce is MLeader || ce is Xline || ce is Ray ||
                    ce is DBPoint || ce is Viewport || ce is Wipeout)
                    continue;

                if (!string.Equals(ce.Layer, "0", StringComparison.OrdinalIgnoreCase) && !IsEntityLayerVisible(tr, db, ce.Layer))
                    continue;

                if (ce is BlockReference nestedBr)
                {
                    ExtractObstaclesFromBlockRecursive(tr, db, nestedBr, curXf, units, treatAsColumns, maxZoneAreaM2, localZones, depth + 1);
                }
                else if (ce is DbPolyline pl && pl.NumberOfVertices >= 3)
                {
                    bool isClosedLoop = pl.Closed || pl.StartPoint.DistanceTo(pl.EndPoint) <= closeTolDrw;
                    if (isClosedLoop)
                    {
                        var wPts = TransformPolygon2d(SprinklerPolygonCalculator.ExtractPolygonPoints(pl), curXf);
                        if (TryBuildValidatedObstacle(wPts, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                            !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                            localZones.Add(oz);
                    }
                    else
                    {
                        for (int vi = 0; vi < pl.NumberOfVertices - 1; vi++)
                        {
                            Point2d va = pl.GetPoint2dAt(vi), vb = pl.GetPoint2dAt(vi + 1);
                            Point3d ta = new Point3d(va.X, va.Y, 0.0).TransformBy(curXf);
                            Point3d tb = new Point3d(vb.X, vb.Y, 0.0).TransformBy(curXf);
                            looseLines.Add((new Point2d(ta.X, ta.Y), new Point2d(tb.X, tb.Y)));
                        }
                    }
                }
                else if (ce is Polyline2d pl2d)
                {
                    var rawPts = new List<Point2d>();
                    try
                    {
                        foreach (ObjectId vId in pl2d)
                        {
                            if (tr.GetObject(vId, OpenMode.ForRead) is Vertex2d v2d)
                            {
                                Point3d tp = v2d.Position.TransformBy(curXf);
                                rawPts.Add(new Point2d(tp.X, tp.Y));
                            }
                        }
                    }
                    catch { }
                    if (rawPts.Count >= 3 && (pl2d.Closed || rawPts[0].GetDistanceTo(rawPts[rawPts.Count - 1]) <= closeTolDrw))
                    {
                        if (TryBuildValidatedObstacle(rawPts, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                            !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                            localZones.Add(oz);
                    }
                }
                else if (ce is Circle oc && oc.Radius > 1e-4)
                {
                    var cPts = new List<Point2d>(16);
                    for (int segIdx = 0; segIdx < 16; segIdx++)
                    {
                        double ang = (2.0 * Math.PI * segIdx) / 16.0;
                        Point3d lp = new Point3d(oc.Center.X + oc.Radius * Math.Cos(ang), oc.Center.Y + oc.Radius * Math.Sin(ang), 0.0);
                        Point3d tp = lp.TransformBy(curXf);
                        cPts.Add(new Point2d(tp.X, tp.Y));
                    }
                    if (TryBuildValidatedObstacle(cPts, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                        !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                        localZones.Add(oz);
                }
                else if (ce is Solid sol)
                {
                    var sPts = ExtractSolidPolygonTransformed(sol, curXf);
                    if (TryBuildValidatedObstacle(sPts, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                        !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                        localZones.Add(oz);
                }
                else if (ce is Hatch ht)
                {
                    var hLoops = ExtractHatchLoopsTransformed(ht, curXf);
                    foreach (var hLoop in hLoops)
                    {
                        if (TryBuildValidatedObstacle(hLoop, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                            !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                            localZones.Add(oz);
                    }
                }
                else if (ce is Line ln)
                {
                    Point3d ta = ln.StartPoint.TransformBy(curXf);
                    Point3d tb = ln.EndPoint.TransformBy(curXf);
                    looseLines.Add((new Point2d(ta.X, ta.Y), new Point2d(tb.X, tb.Y)));
                }
            }

            if (looseLines.Count >= 3)
            {
                var lineBoxes = ClusterLooseLinesIntoColumnPolygons(looseLines, units);
                foreach (var lb in lineBoxes)
                {
                    if (TryBuildValidatedObstacle(lb, units, true, treatAsColumns, maxZoneAreaM2, out var oz) &&
                        !IsDuplicateObstacle(localZones, oz, dupTolDrw))
                        localZones.Add(oz);
                }
            }

            // حل احتياطي فقط إذا كان البلوك نفسه عموداً مفرداً صغيراً (<= 2.6م × 2.6م) — ممنوع تماماً أخذ حدود البلوك الكبير!
            if (localZones.Count == 0)
            {
                try
                {
                    double lMinX = double.MaxValue, lMinY = double.MaxValue;
                    double lMaxX = double.MinValue, lMaxY = double.MinValue;
                    bool hasGeom = false;
                    foreach (ObjectId cid in btr)
                    {
                        if (cid.IsNull || cid.IsErased) continue;
                        if (tr.GetObject(cid, OpenMode.ForRead) is Entity ce)
                        {
                            if (ce is DBText || ce is MText || ce is AttributeDefinition || ce is Dimension || ce is Xline || ce is Ray)
                                continue;
                            try
                            {
                                Extents3d ex = ce.GeometricExtents;
                                if (ex.MinPoint.X < lMinX) lMinX = ex.MinPoint.X;
                                if (ex.MinPoint.Y < lMinY) lMinY = ex.MinPoint.Y;
                                if (ex.MaxPoint.X > lMaxX) lMaxX = ex.MaxPoint.X;
                                if (ex.MaxPoint.Y > lMaxY) lMaxY = ex.MaxPoint.Y;
                                hasGeom = true;
                            }
                            catch { }
                        }
                    }

                    if (hasGeom && (lMaxX - lMinX) > 1e-4 && (lMaxY - lMinY) > 1e-4)
                    {
                        Point3d c0 = new Point3d(lMinX, lMinY, 0.0).TransformBy(curXf);
                        Point3d c1 = new Point3d(lMaxX, lMinY, 0.0).TransformBy(curXf);
                        Point3d c2 = new Point3d(lMaxX, lMaxY, 0.0).TransformBy(curXf);
                        Point3d c3 = new Point3d(lMinX, lMaxY, 0.0).TransformBy(curXf);
                        var boxPts = new List<Point2d>
                        {
                            new Point2d(c0.X, c0.Y), new Point2d(c1.X, c1.Y),
                            new Point2d(c2.X, c2.Y), new Point2d(c3.X, c3.Y)
                        };
                        SprinklerPolygonCalculator.GetBounds(boxPts, out double bx1, out double by1, out double bx2, out double by2);
                        double bwMm = (bx2 - bx1) * units.MmPerDrawingUnit;
                        double bhMm = (by2 - by1) * units.MmPerDrawingUnit;
                        if (bwMm <= 2600.0 && bhMm <= 2600.0 &&
                            TryBuildValidatedObstacle(boxPts, units, true, treatAsColumns, maxZoneAreaM2, out var oz))
                        {
                            localZones.Add(oz);
                        }
                    }
                }
                catch { }
            }

            foreach (var z in localZones)
            {
                if (!IsDuplicateObstacle(outZones, z, dupTolDrw))
                    outZones.Add(z);
            }
        }

        private static List<FireObstacleZone> ExtractObstaclesFromEntity(
            Transaction tr, Database db, Entity ent, DrawingUnitContext units, bool treatAsColumns, double maxZoneAreaM2)
        {
            var results = new List<FireObstacleZone>();
            if (ent == null) return results;

            if (ent is BlockReference br)
            {
                ExtractObstaclesFromBlockRecursive(tr, db, br, Matrix3d.Identity, units, treatAsColumns, maxZoneAreaM2, results, 0);
                return results;
            }

            if (ent is Hatch ht)
            {
                var hLoops = ExtractHatchLoopsTransformed(ht, Matrix3d.Identity);
                double dupTol = units.MmToDrw(100.0);
                foreach (var hLoop in hLoops)
                {
                    if (TryBuildValidatedObstacle(hLoop, units, treatAsColumns, treatAsColumns, maxZoneAreaM2, out var oz) &&
                        !IsDuplicateObstacle(results, oz, dupTol))
                        results.Add(oz);
                }
                return results;
            }

            List<Point2d> oPts = null;
            bool hintedCol = false;

            if (ent is DbPolyline opl && opl.NumberOfVertices >= 3)
            {
                oPts = SprinklerPolygonCalculator.ExtractPolygonPoints(opl);
            }
            else if (ent is Polyline2d opl2)
            {
                oPts = new List<Point2d>();
                try
                {
                    foreach (ObjectId vId in opl2)
                    {
                        if (tr.GetObject(vId, OpenMode.ForRead) is Vertex2d v2d)
                            oPts.Add(new Point2d(v2d.Position.X, v2d.Position.Y));
                    }
                }
                catch { }
            }
            else if (ent is Circle oc && oc.Radius > 1e-4)
            {
                oPts = new List<Point2d>(16);
                for (int segIdx = 0; segIdx < 16; segIdx++)
                {
                    double ang = (2.0 * Math.PI * segIdx) / 16.0;
                    oPts.Add(new Point2d(oc.Center.X + oc.Radius * Math.Cos(ang), oc.Center.Y + oc.Radius * Math.Sin(ang)));
                }
                hintedCol = true;
            }
            else if (ent is Solid sol)
            {
                oPts = ExtractSolidPolygonTransformed(sol, Matrix3d.Identity);
                hintedCol = true;
            }

            if (TryBuildValidatedObstacle(oPts, units, hintedCol, treatAsColumns, maxZoneAreaM2, out var singleOz))
                results.Add(singleOz);

            return results;
        }

        private static bool IsObstacleNearAnyPolyline(FireObstacleZone oz, List<List<Point2d>> polyList, double tolDrw)
        {
            if (oz == null || polyList == null || polyList.Count == 0) return false;
            Point2d ctr = new Point2d((oz.MinX + oz.MaxX) * 0.5, (oz.MinY + oz.MaxY) * 0.5);
            foreach (var pl in polyList)
            {
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ctr, pl) ||
                    SprinklerPolygonCalculator.DistanceToEdgesMm(ctr, pl) <= tolDrw)
                    return true;
                foreach (var v in oz.Polygon)
                {
                    if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(v, pl))
                        return true;
                }
            }
            return false;
        }

        private static bool IsDuplicateObstacle(List<FireObstacleZone> existing, FireObstacleZone cand, double tolDrw)
        {
            if (existing == null || cand == null) return false;
            Point2d c2 = new Point2d((cand.MinX + cand.MaxX) * 0.5, (cand.MinY + cand.MaxY) * 0.5);
            double cW = Math.Max(1e-4, cand.MaxX - cand.MinX);
            double cH = Math.Max(1e-4, cand.MaxY - cand.MinY);
            double cArea = cW * cH;

            foreach (var e in existing)
            {
                double ix = Math.Min(cand.MaxX, e.MaxX) - Math.Max(cand.MinX, e.MinX);
                double iy = Math.Min(cand.MaxY, e.MaxY) - Math.Max(cand.MinY, e.MinY);
                if (ix <= 0.0 || iy <= 0.0) continue;

                double eW = Math.Max(1e-4, e.MaxX - e.MinX);
                double eH = Math.Max(1e-4, e.MaxY - e.MinY);
                double eArea = eW * eH;
                double overlapRatio = (ix * iy) / Math.Min(cArea, eArea);

                if (overlapRatio >= 0.55)
                    return true;

                Point2d e2 = new Point2d((e.MinX + e.MaxX) * 0.5, (e.MinY + e.MaxY) * 0.5);
                double minSide = Math.Min(Math.Min(cW, cH), Math.Min(eW, eH));
                if (c2.GetDistanceTo(e2) < Math.Min(tolDrw, minSide * 0.35))
                    return true;
            }
            return false;
        }

        private static bool TryNudgeSprinklerAwayFromColumns(
            Point2d pt, List<Point2d> zonePoly, List<FireObstacleZone> obstacles, double clrDrw, out Point2d safePt)
        {
            safePt = pt;
            FireObstacleZone hit = null;
            foreach (var obs in obstacles)
            {
                if (pt.X >= obs.MinX - clrDrw && pt.X <= obs.MaxX + clrDrw &&
                    pt.Y >= obs.MinY - clrDrw && pt.Y <= obs.MaxY + clrDrw &&
                    (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pt, obs.Polygon) ||
                     SprinklerPolygonCalculator.DistanceToEdgesMm(pt, obs.Polygon) <= clrDrw))
                {
                    hit = obs;
                    break;
                }
            }
            if (hit == null) return true;

            double off = clrDrw * 1.12;
            Point2d[] cands =
            {
                new Point2d(hit.MaxX + off, pt.Y),
                new Point2d(hit.MinX - off, pt.Y),
                new Point2d(pt.X, hit.MaxY + off),
                new Point2d(pt.X, hit.MinY - off),
                new Point2d(hit.MaxX + off, hit.MaxY + off),
                new Point2d(hit.MinX - off, hit.MaxY + off),
                new Point2d(hit.MaxX + off, hit.MinY - off),
                new Point2d(hit.MinX - off, hit.MinY - off)
            };

            double bestDist = double.MaxValue;
            bool found = false;
            foreach (var cand in cands)
            {
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand, zonePoly))
                    continue;
                if (IsPointInsideAnyObstacle(cand, obstacles, clrDrw * 0.96))
                    continue;
                double d = pt.GetDistanceTo(cand);
                if (d < bestDist)
                {
                    bestDist = d;
                    safePt = cand;
                    found = true;
                }
            }
            return found;
        }

        // =====================================================================
        // محرك احترام حدود الـ Polyline (الأشكال غير القائمة) + تفادي الأعمدة والحواجز بكيعان دقيقة
        // =====================================================================
        private static bool SegmentsProperlyIntersect(Point2d a, Point2d b, Point2d c, Point2d d)
        {
            double Cross(Point2d o, Point2d p, Point2d q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
            double d1 = Cross(c, d, a);
            double d2 = Cross(c, d, b);
            double d3 = Cross(a, b, c);
            double d4 = Cross(a, b, d);
            return (((d1 > 1e-5 && d2 < -1e-5) || (d1 < -1e-5 && d2 > 1e-5)) &&
                    ((d3 > 1e-5 && d4 < -1e-5) || (d3 < -1e-5 && d4 > 1e-5)));
        }

        private static bool IsPointInsideAnyObstacle(Point2d pt, List<FireObstacleZone> obstacles, double marginDrw)
        {
            if (obstacles == null || obstacles.Count == 0) return false;
            foreach (var obs in obstacles)
            {
                if (pt.X < obs.MinX - marginDrw || pt.X > obs.MaxX + marginDrw ||
                    pt.Y < obs.MinY - marginDrw || pt.Y > obs.MaxY + marginDrw)
                    continue;
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pt, obs.Polygon))
                    return true;
                if (marginDrw > 1e-4 && SprinklerPolygonCalculator.DistanceToEdgesMm(pt, obs.Polygon) <= marginDrw)
                    return true;
            }
            return false;
        }

        private static bool IsPointStrictlyValidInside(Point3d pt, FireObstacleRouterContext obsCtx, double wallInsetDrw, double obsMarginOverrideDrw = -1.0)
        {
            if (obsCtx == null) return true;
            Point2d p2 = new Point2d(pt.X, pt.Y);
            if (obsCtx.StrictInsidePoly && obsCtx.OuterPoly != null && obsCtx.OuterPoly.Count >= 3)
            {
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, obsCtx.OuterPoly))
                    return false;
                if (wallInsetDrw > 1e-4 && SprinklerPolygonCalculator.DistanceToEdgesMm(p2, obsCtx.OuterPoly) < wallInsetDrw * 0.65)
                    return false;
            }
            double obsMargin = obsMarginOverrideDrw >= 0.0 ? obsMarginOverrideDrw : Math.Min(obsCtx.ClearanceDrw * 0.85, obsCtx.WallInsetDrw * 0.75);
            if (obsCtx.HasObstacles && IsPointInsideAnyObstacle(p2, obsCtx.Obstacles, obsMargin))
                return false;
            return true;
        }

        private static Point3d EnsurePointStrictlyInsideZone(
            Point3d rawPt, Point3d interiorRef, Vector3d perpAxis, Vector3d alongAxis,
            FireObstacleRouterContext obsCtx, double wallInsetDrw)
        {
            if (obsCtx == null || !obsCtx.NeedsRouting) return rawPt;
            Point3d cur = rawPt;

            if (obsCtx.StrictInsidePoly && obsCtx.OuterPoly != null && obsCtx.OuterPoly.Count >= 3)
            {
                Point2d c2 = new Point2d(cur.X, cur.Y);
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(c2, obsCtx.OuterPoly) ||
                    SprinklerPolygonCalculator.DistanceToEdgesMm(c2, obsCtx.OuterPoly) < wallInsetDrw * 0.65)
                {
                    Vector3d toIn = interiorRef - cur;
                    if (toIn.Length > 1e-3)
                    {
                        for (int step = 1; step <= 24; step++)
                        {
                            double t = (double)step / 24.0;
                            Point3d cand = cur + toIn * t;
                            Point2d cp2 = new Point2d(cand.X, cand.Y);
                            if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cp2, obsCtx.OuterPoly) &&
                                SprinklerPolygonCalculator.DistanceToEdgesMm(cp2, obsCtx.OuterPoly) >= wallInsetDrw * 0.75)
                            {
                                cur = cand;
                                break;
                            }
                        }
                    }
                    Point2d chk2 = new Point2d(cur.X, cur.Y);
                    if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(chk2, obsCtx.OuterPoly))
                        cur = interiorRef;
                }
            }

            if (obsCtx.HasObstacles && IsPointInsideAnyObstacle(new Point2d(cur.X, cur.Y), obsCtx.Obstacles, obsCtx.ClearanceDrw))
            {
                Point3d nudged = NudgePointOutsideObstacles(cur, perpAxis, obsCtx);
                if (!IsPointStrictlyValidInside(nudged, obsCtx, wallInsetDrw * 0.5))
                    nudged = NudgePointOutsideObstacles(cur, alongAxis, obsCtx);
                if (IsPointStrictlyValidInside(nudged, obsCtx, 0.0))
                    cur = nudged;
            }

            return cur;
        }

        private static double GetObstacleTriggerClearance(FireObstacleRouterContext obsCtx)
        {
            if (obsCtx == null) return 0.0;
            // نُفعّل الالتفاف حول العمود فقط إذا كان هناك تعارض حقيقي أو مسافة أقل من 110مم من جسم العمود (حتى لا تنحرف الماسورة المستقيمة بدون داعٍ)
            return Math.Min(obsCtx.ClearanceDrw, Math.Max(obsCtx.WallInsetDrw * 0.62, obsCtx.ClearanceDrw * 0.48));
        }

        private static bool SegmentIntersectsAnyObstacle(Point3d p1, Point3d p2, FireObstacleRouterContext obsCtx, double extraMarginDrw, double overrideBaseClrDrw = -1.0)
        {
            if (obsCtx == null || !obsCtx.HasObstacles) return false;
            Vector3d vec = p2 - p1;
            double len = vec.Length;
            if (len < 1e-4) return false;
            Vector3d u = vec.GetNormal();
            Vector3d v = new Vector3d(-u.Y, u.X, 0.0);
            double baseClr = overrideBaseClrDrw >= 0.0 ? overrideBaseClrDrw : GetObstacleTriggerClearance(obsCtx);
            double clr = baseClr + extraMarginDrw;

            foreach (var obs in obsCtx.Obstacles)
            {
                double uMin = double.MaxValue, uMax = double.MinValue;
                double vMin = double.MaxValue, vMax = double.MinValue;
                foreach (var pt in obs.Polygon)
                {
                    double dx = pt.X - p1.X, dy = pt.Y - p1.Y;
                    double pu = dx * u.X + dy * u.Y;
                    double pv = dx * v.X + dy * v.Y;
                    if (pu < uMin) uMin = pu;
                    if (pu > uMax) uMax = pu;
                    if (pv < vMin) vMin = pv;
                    if (pv > vMax) vMax = pv;
                }
                if (uMax + clr > 1e-3 && uMin - clr < len - 1e-3 && vMin - clr < -1e-3 && vMax + clr > 1e-3)
                    return true;
            }
            return false;
        }

        private static bool SegmentExitsOuterPoly(Point3d p1, Point3d p2, FireObstacleRouterContext obsCtx)
        {
            if (obsCtx == null || !obsCtx.StrictInsidePoly || obsCtx.OuterPoly == null || obsCtx.OuterPoly.Count < 3)
                return false;

            var poly = obsCtx.OuterPoly;
            Point2d a2 = new Point2d(p1.X, p1.Y);
            Point2d b2 = new Point2d(p2.X, p2.Y);

            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                if (SegmentsProperlyIntersect(a2, b2, poly[i], poly[(i + 1) % n]))
                    return true;
            }

            double len = p1.DistanceTo(p2);
            double stepLen = Math.Max(obsCtx.WallInsetDrw * 2.0, len / 18.0);
            int samples = Math.Max(2, Math.Min(24, (int)Math.Ceiling(len / Math.Max(stepLen, 1e-3))));
            for (int k = 1; k < samples; k++)
            {
                double t = (double)k / samples;
                Point2d mp = new Point2d(p1.X + (p2.X - p1.X) * t, p1.Y + (p2.Y - p1.Y) * t);
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(mp, poly))
                    return true;
            }
            return false;
        }

        private static bool IsSegmentStrictlyClear(Point3d p1, Point3d p2, FireObstacleRouterContext obsCtx, double extraMarginDrw)
        {
            if (obsCtx == null || !obsCtx.NeedsRouting) return true;
            if (SegmentExitsOuterPoly(p1, p2, obsCtx)) return false;
            if (SegmentIntersectsAnyObstacle(p1, p2, obsCtx, extraMarginDrw)) return false;
            return true;
        }

        private static bool IsPolylineStrictlyClear(List<Point3d> pts, FireObstacleRouterContext obsCtx, double extraMarginDrw)
        {
            if (pts == null || pts.Count < 2) return true;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                if (!IsSegmentStrictlyClear(pts[i], pts[i + 1], obsCtx, extraMarginDrw))
                    return false;
            }
            return true;
        }

        private static Point3d NudgePointOutsideObstacles(Point3d pt, Vector3d perpAxis, FireObstacleRouterContext obsCtx)
        {
            if (obsCtx == null || !obsCtx.HasObstacles) return pt;
            Vector3d pDir = perpAxis.GetNormal();
            double clr = obsCtx.ClearanceDrw;
            Point3d cur = pt;

            for (int iter = 0; iter < 4; iter++)
            {
                FireObstacleZone hit = null;
                foreach (var obs in obsCtx.Obstacles)
                {
                    Point2d p2 = new Point2d(cur.X, cur.Y);
                    if (p2.X >= obs.MinX - clr && p2.X <= obs.MaxX + clr &&
                        p2.Y >= obs.MinY - clr && p2.Y <= obs.MaxY + clr &&
                        (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, obs.Polygon) ||
                         SprinklerPolygonCalculator.DistanceToEdgesMm(p2, obs.Polygon) <= clr))
                    {
                        hit = obs;
                        break;
                    }
                }
                if (hit == null) return cur;

                double minP = double.MaxValue, maxP = double.MinValue;
                foreach (var v in hit.Polygon)
                {
                    double proj = (v.X - cur.X) * pDir.X + (v.Y - cur.Y) * pDir.Y;
                    if (proj < minP) minP = proj;
                    if (proj > maxP) maxP = proj;
                }

                Point3d candPos = cur + pDir * (maxP + clr + obsCtx.LaneStepDrw * 0.4);
                Point3d candNeg = cur + pDir * (minP - clr - obsCtx.LaneStepDrw * 0.4);
                bool posIn = obsCtx.OuterPoly == null || SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(candPos.X, candPos.Y), obsCtx.OuterPoly);
                bool negIn = obsCtx.OuterPoly == null || SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(candNeg.X, candNeg.Y), obsCtx.OuterPoly);

                if (posIn && !negIn) cur = candPos;
                else if (negIn && !posIn) cur = candNeg;
                else cur = (candPos.DistanceTo(pt) <= candNeg.DistanceTo(pt)) ? candPos : candNeg;
            }
            return cur;
        }

        /// <summary>
        /// شبكة A* موجّهة بمحور الـ Polyline الحقيقي: تضمن بقاء كل ماسورة 100% داخل الـ Polyline وخارج كل الأعمدة والحواجز
        /// مع تنعيم Line-of-Sight لتتبع الأضلاع المائلة وغير القائمة بخطوط مستقيمة وكيعان دقيقة بدون تدرج!
        /// </summary>
        private class FireZoneAStarGrid
        {
            private readonly Point2d _pivot;
            private readonly double _cosM, _sinM, _cosP, _sinP;
            private readonly double _minX, _minY, _dx, _dy;
            private readonly int _nx, _ny;
            private readonly bool[,] _walkable;
            private readonly int[,] _stamp;
            private readonly double[,] _gCost;
            private readonly int[,] _pR, _pC;
            private readonly sbyte[,] _pDir;
            private int _curStamp;

            public FireZoneAStarGrid(FireObstacleRouterContext ctx)
            {
                var poly = ctx.OuterPoly;
                double ang = Math.Atan2(ctx.AxisU.Y, ctx.AxisU.X);
                _pivot = new Point2d(poly.Average(pt0 => pt0.X), poly.Average(pt0 => pt0.Y));
                _cosM = Math.Cos(-ang); _sinM = Math.Sin(-ang);
                _cosP = Math.Cos(ang); _sinP = Math.Sin(ang);

                double lMinX = double.MaxValue, lMinY = double.MaxValue;
                double lMaxX = double.MinValue, lMaxY = double.MinValue;
                foreach (var pv in poly)
                {
                    Point2d lp = ToLocal(pv);
                    if (lp.X < lMinX) lMinX = lp.X;
                    if (lp.Y < lMinY) lMinY = lp.Y;
                    if (lp.X > lMaxX) lMaxX = lp.X;
                    if (lp.Y > lMaxY) lMaxY = lp.Y;
                }

                double pad = Math.Max(ctx.WallInsetDrw * 2.0, (lMaxX - lMinX) * 0.02);
                _minX = lMinX - pad;
                _minY = lMinY - pad;
                double w = Math.Max(1e-2, (lMaxX - lMinX) + 2.0 * pad);
                double h = Math.Max(1e-2, (lMaxY - lMinY) + 2.0 * pad);

                double cellTarget = Math.Max(ctx.WallInsetDrw * 0.9, Math.Max(w, h) / 210.0);
                _nx = Math.Max(20, Math.Min(230, (int)Math.Ceiling(w / Math.Max(cellTarget, 1e-4))));
                _ny = Math.Max(20, Math.Min(230, (int)Math.Ceiling(h / Math.Max(cellTarget, 1e-4))));
                _dx = w / _nx;
                _dy = h / _ny;

                _walkable = new bool[_ny, _nx];
                _stamp = new int[_ny, _nx];
                _gCost = new double[_ny, _nx];
                _pR = new int[_ny, _nx];
                _pC = new int[_ny, _nx];
                _pDir = new sbyte[_ny, _nx];

                double edgeGuard = Math.Min(ctx.WallInsetDrw * 0.55, Math.Min(_dx, _dy) * 0.45);
                double obsGuard = ctx.ClearanceDrw * 0.85;

                for (int r = 0; r < _ny; r++)
                {
                    double ly = _minY + (r + 0.5) * _dy;
                    for (int c = 0; c < _nx; c++)
                    {
                        double lx = _minX + (c + 0.5) * _dx;
                        Point2d wp = ToWorld(new Point2d(lx, ly));
                        if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(wp, poly))
                            continue;
                        if (edgeGuard > 1e-4 && SprinklerPolygonCalculator.DistanceToEdgesMm(wp, poly) < edgeGuard)
                            continue;
                        if (ctx.HasObstacles && IsPointInsideAnyObstacle(wp, ctx.Obstacles, obsGuard))
                            continue;
                        _walkable[r, c] = true;
                    }
                }
            }

            private Point2d ToLocal(Point2d w)
            {
                double dx = w.X - _pivot.X, dy = w.Y - _pivot.Y;
                return new Point2d(dx * _cosM - dy * _sinM, dx * _sinM + dy * _cosM);
            }

            private Point2d ToWorld(Point2d l)
            {
                return new Point2d(_pivot.X + l.X * _cosP - l.Y * _sinP, _pivot.Y + l.X * _sinP + l.Y * _cosP);
            }

            private Point3d CellCenterWorld(int r, int c)
            {
                Point2d wp = ToWorld(new Point2d(_minX + (c + 0.5) * _dx, _minY + (r + 0.5) * _dy));
                return new Point3d(wp.X, wp.Y, 0.0);
            }

            private bool FindNearestWalkable(Point3d worldPt, out int outR, out int outC)
            {
                Point2d lp = ToLocal(new Point2d(worldPt.X, worldPt.Y));
                int c0 = Math.Max(0, Math.Min(_nx - 1, (int)((lp.X - _minX) / _dx)));
                int r0 = Math.Max(0, Math.Min(_ny - 1, (int)((lp.Y - _minY) / _dy)));
                if (_walkable[r0, c0]) { outR = r0; outC = c0; return true; }

                for (int rad = 1; rad <= 14; rad++)
                {
                    double bestD = double.MaxValue;
                    int bR = -1, bC = -1;
                    for (int dr = -rad; dr <= rad; dr++)
                    {
                        for (int dc = -rad; dc <= rad; dc++)
                        {
                            if (Math.Abs(dr) != rad && Math.Abs(dc) != rad) continue;
                            int rr = r0 + dr, cc = c0 + dc;
                            if (rr < 0 || rr >= _ny || cc < 0 || cc >= _nx) continue;
                            if (!_walkable[rr, cc]) continue;
                            double d = dr * dr + dc * dc;
                            if (d < bestD) { bestD = d; bR = rr; bC = cc; }
                        }
                    }
                    if (bR >= 0) { outR = bR; outC = bC; return true; }
                }
                outR = r0; outC = c0;
                return false;
            }

            public List<Point3d> Route(Point3d pStart, Point3d pEnd, FireObstacleRouterContext ctx, double pipeOdDrw)
            {
                if (!FindNearestWalkable(pStart, out int sr, out int sc) ||
                    !FindNearestWalkable(pEnd, out int tr, out int tc))
                    return BuildClean2LegOrtho(pStart, pEnd, ctx.AxisU, ctx.AxisN, Math.Max(pipeOdDrw, 25.0));

                _curStamp++;
                int stamp = _curStamp;

                // حركة متعامدة 100% (4 اتجاهات فقط: 0° و 90° و 180° و 270° على محاور الـ Polyline) — ممنوع تماماً المسارات المائلة العشوائية!
                int[] dR = { 0, 0, 1, -1 };
                int[] dC = { 1, -1, 0, 0 };

                var heapF = new List<double>(512);
                var heapR = new List<int>(512);
                var heapC = new List<int>(512);

                void PushNode(double fVal, int rowVal, int colVal)
                {
                    int idx0 = heapF.Count;
                    heapF.Add(fVal); heapR.Add(rowVal); heapC.Add(colVal);
                    while (idx0 > 0)
                    {
                        int par = (idx0 - 1) >> 1;
                        if (heapF[par] <= heapF[idx0]) break;
                        double tf = heapF[par]; heapF[par] = heapF[idx0]; heapF[idx0] = tf;
                        int tr0 = heapR[par]; heapR[par] = heapR[idx0]; heapR[idx0] = tr0;
                        int tc0 = heapC[par]; heapC[par] = heapC[idx0]; heapC[idx0] = tc0;
                        idx0 = par;
                    }
                }

                bool PopNode(out int rowVal, out int colVal)
                {
                    int cnt = heapF.Count;
                    if (cnt == 0) { rowVal = 0; colVal = 0; return false; }
                    rowVal = heapR[0]; colVal = heapC[0];
                    int last = cnt - 1;
                    heapF[0] = heapF[last]; heapR[0] = heapR[last]; heapC[0] = heapC[last];
                    heapF.RemoveAt(last); heapR.RemoveAt(last); heapC.RemoveAt(last);
                    int idx0 = 0;
                    while (true)
                    {
                        int lc = (idx0 << 1) + 1;
                        int rc = lc + 1;
                        int smIdx = idx0;
                        if (lc < last && heapF[lc] < heapF[smIdx]) smIdx = lc;
                        if (rc < last && heapF[rc] < heapF[smIdx]) smIdx = rc;
                        if (smIdx == idx0) break;
                        double tf = heapF[idx0]; heapF[idx0] = heapF[smIdx]; heapF[smIdx] = tf;
                        int tr0 = heapR[idx0]; heapR[idx0] = heapR[smIdx]; heapR[smIdx] = tr0;
                        int tc0 = heapC[idx0]; heapC[idx0] = heapC[smIdx]; heapC[smIdx] = tc0;
                        idx0 = smIdx;
                    }
                    return true;
                }

                _stamp[sr, sc] = stamp;
                _gCost[sr, sc] = 0.0;
                _pR[sr, sc] = -1;
                _pC[sr, sc] = -1;
                _pDir[sr, sc] = -1;
                PushNode(Math.Abs(tr - sr) + Math.Abs(tc - sc), sr, sc);

                bool reached = false;
                int guard = 0;
                int maxExpand = _nx * _ny;

                while (PopNode(out int cr, out int cc) && guard++ < maxExpand)
                {
                    if (cr == tr && cc == tc) { reached = true; break; }
                    double curG = _gCost[cr, cc];
                    sbyte curDir = _pDir[cr, cc];

                    for (int dirIdx = 0; dirIdx < 4; dirIdx++)
                    {
                        int nr = cr + dR[dirIdx], nc = cc + dC[dirIdx];
                        if (nr < 0 || nr >= _ny || nc < 0 || nc >= _nx) continue;
                        if (!_walkable[nr, nc]) continue;

                        // عقوبة الانعطاف تضمن أقل عدد ممكن من الكيعان 90° وتمنع التدرّج (stair-stepping)
                        double turnPen = (curDir >= 0 && curDir != dirIdx) ? 0.75 : 0.0;
                        double ng = curG + 1.0 + turnPen;
                        if (_stamp[nr, nc] != stamp || ng < _gCost[nr, nc] - 1e-9)
                        {
                            _stamp[nr, nc] = stamp;
                            _gCost[nr, nc] = ng;
                            _pR[nr, nc] = cr;
                            _pC[nr, nc] = cc;
                            _pDir[nr, nc] = (sbyte)dirIdx;
                            double hDist = Math.Abs(tr - nr) + Math.Abs(tc - nc);
                            PushNode(ng + hDist, nr, nc);
                        }
                    }
                }

                if (!reached)
                    return BuildClean2LegOrtho(pStart, pEnd, ctx.AxisU, ctx.AxisN, Math.Max(pipeOdDrw, 25.0));

                var raw = new List<Point3d>();
                int br = tr, bc = tc;
                while (br >= 0 && bc >= 0)
                {
                    raw.Add(CellCenterWorld(br, bc));
                    int pr = _pR[br, bc], pc = _pC[br, bc];
                    br = pr; bc = pc;
                }
                raw.Reverse();

                // تبسيط نقاط الشبكة إلى زوايا 90° فقط، مع ربط البداية والنهاية بشكل متعامد 90° (وليس بخط مائل إلى مركز الخلية!)
                var orthoGrid = SimplifyOrthogonalPolyline(raw, Math.Min(_dx, _dy) * 0.25);
                var snapped = SnapEndpointsOrthogonally(pStart, pEnd, orthoGrid, ctx.AxisU, ctx.AxisN);
                return TightenOrthogonalPath(snapped, ctx, pipeOdDrw * 0.40);
            }
        }

        /// <summary>
        /// يضبط أول وآخر ضلع في المسار المتعامد بحيث ينطلق من pStart وينتهي عند pEnd بزاوية 90° نظيفة بدون أي خط مائل
        /// </summary>
        private static List<Point3d> SnapEndpointsOrthogonally(
            Point3d pStart, Point3d pEnd, List<Point3d> gridCorners, Vector3d axisU, Vector3d axisN)
        {
            if (gridCorners == null || gridCorners.Count < 2)
                return BuildClean2LegOrtho(pStart, pEnd, axisU, axisN, 15.0);

            var pts = new List<Point3d>(gridCorners);

            // ضبط بداية المسار على إحداثي pStart مع الحفاظ على تعامد أول ضلع
            Vector3d seg0 = pts[1] - pts[0];
            if (seg0.Length > 1e-3)
            {
                bool alongU = Math.Abs(seg0.GetNormal().DotProduct(axisU)) >= 0.7;
                Vector3d runAx = alongU ? axisU : axisN;
                double dRun = (pts[1] - pStart).DotProduct(runAx);
                Point3d alignedNext = pStart + runAx * dRun;
                pts[0] = pStart;
                pts[1] = alignedNext;
            }
            else
            {
                pts[0] = pStart;
            }

            // ضبط نهاية المسار على إحداثي pEnd مع الحفاظ على تعامد آخر ضلع
            int last = pts.Count - 1;
            Vector3d segLast = pts[last] - pts[last - 1];
            if (segLast.Length > 1e-3 && last >= 2)
            {
                bool alongU = Math.Abs(segLast.GetNormal().DotProduct(axisU)) >= 0.7;
                Vector3d runAx = alongU ? axisU : axisN;
                double dRun = (pts[last - 1] - pEnd).DotProduct(runAx);
                Point3d alignedPrev = pEnd + runAx * dRun;
                pts[last - 1] = alignedPrev;
                pts[last] = pEnd;
            }
            else
            {
                pts[last] = pEnd;
            }

            // التأكد أن كل ضلعين متتاليين متعامدان 100% على (axisU, axisN)
            var strictlyOrtho = new List<Point3d> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                Point3d prev = strictlyOrtho[strictlyOrtho.Count - 1];
                Point3d cur = pts[i];
                double dU = (cur - prev).DotProduct(axisU);
                double dN = (cur - prev).DotProduct(axisN);
                if (Math.Abs(dU) > 5.0 && Math.Abs(dN) > 5.0)
                    strictlyOrtho.Add(prev + axisU * dU);
                strictlyOrtho.Add(cur);
            }
            return SimplifyOrthogonalPolyline(strictlyOrtho, 15.0);
        }

        /// <summary>
        /// يختصر أي تعرجات متعامدة زائدة إلى زوايا 90° نظيفة (L-Bend) بدون إنشاء أي خطوط مائلة على الإطلاق!
        /// </summary>
        private static List<Point3d> TightenOrthogonalPath(List<Point3d> pts, FireObstacleRouterContext obsCtx, double extraMarginDrw)
        {
            if (pts == null || pts.Count <= 2) return pts;
            Vector3d axU = obsCtx != null ? obsCtx.AxisU : Vector3d.XAxis;
            Vector3d axN = obsCtx != null ? obsCtx.AxisN : Vector3d.YAxis;
            double tol = Math.Max(extraMarginDrw * 0.4, 15.0);

            var cur = SimplifyOrthogonalPolyline(pts, tol);
            bool improved = true;
            int pass = 0;

            while (improved && cur.Count > 3 && pass++ < 8)
            {
                improved = false;
                for (int i = 0; i < cur.Count - 2; i++)
                {
                    for (int j = cur.Count - 1; j >= i + 2; j--)
                    {
                        Point3d a = cur[i], b = cur[j];
                        // جرّب استبدال السلسلة بين i و j بضلع مستقيم متعامد أو زاوية 90° واحدة فقط (L-Corner)
                        double dU = (b - a).DotProduct(axU);
                        double dN = (b - a).DotProduct(axN);

                        if ((Math.Abs(dU) < tol || Math.Abs(dN) < tol) && IsSegmentStrictlyClear(a, b, obsCtx, extraMarginDrw))
                        {
                            var next = new List<Point3d>();
                            for (int k = 0; k <= i; k++) next.Add(cur[k]);
                            for (int k = j; k < cur.Count; k++) next.Add(cur[k]);
                            cur = SimplifyOrthogonalPolyline(next, tol);
                            improved = true;
                            break;
                        }

                        if (j >= i + 3)
                        {
                            Point3d corner1 = a + axU * dU;
                            Point3d corner2 = a + axN * dN;
                            if (IsSegmentStrictlyClear(a, corner1, obsCtx, extraMarginDrw) &&
                                IsSegmentStrictlyClear(corner1, b, obsCtx, extraMarginDrw))
                            {
                                var next = new List<Point3d>();
                                for (int k = 0; k <= i; k++) next.Add(cur[k]);
                                next.Add(corner1);
                                for (int k = j; k < cur.Count; k++) next.Add(cur[k]);
                                cur = SimplifyOrthogonalPolyline(next, tol);
                                improved = true;
                                break;
                            }
                            if (IsSegmentStrictlyClear(a, corner2, obsCtx, extraMarginDrw) &&
                                IsSegmentStrictlyClear(corner2, b, obsCtx, extraMarginDrw))
                            {
                                var next = new List<Point3d>();
                                for (int k = 0; k <= i; k++) next.Add(cur[k]);
                                next.Add(corner2);
                                for (int k = j; k < cur.Count; k++) next.Add(cur[k]);
                                cur = SimplifyOrthogonalPolyline(next, tol);
                                improved = true;
                                break;
                            }
                        }
                    }
                    if (improved) break;
                }
            }
            return cur;
        }

        private static List<Point3d> RouteSegmentAroundObstacles(
            Point3d p1, Point3d p2, FireObstacleRouterContext obsCtx, double pipeOdDrw, int depth = 0)
        {
            if (obsCtx == null || !obsCtx.HasObstacles || depth > 2)
                return new List<Point3d> { p1, p2 };

            Vector3d vec = p2 - p1;
            double len = vec.Length;
            if (len < 1e-3) return new List<Point3d> { p1, p2 };

            Vector3d u = vec.GetNormal();
            Vector3d v = new Vector3d(-u.Y, u.X, 0.0);

            // triggerClr: مسافة تفعيل الالتفاف (التعارض الفعلي)، bypassClr: مسافة الأمان الكاملة عند الالتفاف بـ 4 كيعان 90°
            double triggerClr = GetObstacleTriggerClearance(obsCtx) + pipeOdDrw * 0.5;
            double bypassClr = Math.Max(obsCtx.ClearanceDrw, triggerClr) + pipeOdDrw * 0.55 + Math.Max(pipeOdDrw * 0.15, 1.0);
            double minEndLeg = Math.Max(pipeOdDrw * 0.9, obsCtx.WallInsetDrw * 0.35);

            var hits = new List<(double UMin, double UMax, double VMin, double VMax, int ObsIdx)>();
            for (int oi = 0; oi < obsCtx.Obstacles.Count; oi++)
            {
                var obs = obsCtx.Obstacles[oi];
                double uMin = double.MaxValue, uMax = double.MinValue;
                double vMin = double.MaxValue, vMax = double.MinValue;
                foreach (var pt in obs.Polygon)
                {
                    double dx = pt.X - p1.X, dy = pt.Y - p1.Y;
                    double pu = dx * u.X + dy * u.Y;
                    double pv = dx * v.X + dy * v.Y;
                    if (pu < uMin) uMin = pu;
                    if (pu > uMax) uMax = pu;
                    if (pv < vMin) vMin = pv;
                    if (pv > vMax) vMax = pv;
                }

                // فحص التعارض بمسافة التفعيل الحقيقية
                if (uMax + triggerClr > 1e-3 && uMin - triggerClr < len - 1e-3 &&
                    vMin - triggerClr < -1e-3 && vMax + triggerClr > 1e-3)
                {
                    hits.Add((uMin - bypassClr, uMax + bypassClr, vMin - bypassClr, vMax + bypassClr, oi));
                }
            }

            if (hits.Count == 0)
                return new List<Point3d> { p1, p2 };

            hits = hits.OrderBy(h => h.UMin).ToList();

            // دمج الأعمدة المتقاربة على نفس الخط في التفاف واحد نظيف بـ 4 كيعان 90° بدلاً من تكرار الكيعان
            var merged = new List<(double UMin, double UMax, double VMin, double VMax, int ObsIdx)> { hits[0] };
            for (int hi = 1; hi < hits.Count; hi++)
            {
                var prev = merged[merged.Count - 1];
                var cur = hits[hi];
                if (cur.UMin <= prev.UMax + Math.Max(bypassClr * 1.5, obsCtx.LaneStepDrw * 1.5))
                {
                    merged[merged.Count - 1] = (
                        prev.UMin,
                        Math.Max(prev.UMax, cur.UMax),
                        Math.Min(prev.VMin, cur.VMin),
                        Math.Max(prev.VMax, cur.VMax),
                        prev.ObsIdx);
                }
                else
                {
                    merged.Add(cur);
                }
            }

            var rawPts = new List<Point3d> { p1 };
            double laneStep = Math.Max(obsCtx.LaneStepDrw, pipeOdDrw * 2.2);

            foreach (var h in merged)
            {
                Point3d testPosMid = p1 + u * ((h.UMin + h.UMax) * 0.5) + v * h.VMax;
                Point3d testNegMid = p1 + u * ((h.UMin + h.UMax) * 0.5) + v * h.VMin;

                bool posInPoly = obsCtx.OuterPoly == null || SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(testPosMid.X, testPosMid.Y), obsCtx.OuterPoly);
                bool negInPoly = obsCtx.OuterPoly == null || SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(testNegMid.X, testNegMid.Y), obsCtx.OuterPoly);

                double scorePos = Math.Abs(h.VMax) + (posInPoly ? 0.0 : len * 5.0);
                double scoreNeg = Math.Abs(h.VMin) + (negInPoly ? 0.0 : len * 5.0);

                Point3d pPosA = p1 + u * Math.Max(0.0, h.UMin) + v * h.VMax;
                Point3d pPosB = p1 + u * Math.Min(len, h.UMax) + v * h.VMax;
                Point3d pNegA = p1 + u * Math.Max(0.0, h.UMin) + v * h.VMin;
                Point3d pNegB = p1 + u * Math.Min(len, h.UMax) + v * h.VMin;
                if (SegmentIntersectsAnyObstacle(pPosA, pPosB, obsCtx, 0.0)) scorePos += len * 1.5;
                if (SegmentIntersectsAnyObstacle(pNegA, pNegB, obsCtx, 0.0)) scoreNeg += len * 1.5;

                int side = scorePos <= scoreNeg ? 1 : -1;

                int orientBucket = Math.Abs(u.X) >= Math.Abs(u.Y) ? 0 : 1;
                long laneKey = ((long)h.ObsIdx << 4) | ((long)orientBucket << 1) | (side > 0 ? 1L : 0L);
                obsCtx.LaneCounters.TryGetValue(laneKey, out int laneIdx);
                obsCtx.LaneCounters[laneKey] = laneIdx + 1;
                double stagger = Math.Min(laneIdx, 4) * laneStep;

                double uA = Math.Max(minEndLeg, h.UMin - stagger);
                double uB = Math.Min(len - minEndLeg, h.UMax + stagger);
                if (uB <= uA + minEndLeg * 0.4)
                {
                    uA = Math.Min(len * 0.25, Math.Max(minEndLeg * 0.5, h.UMin));
                    uB = Math.Max(len * 0.75, Math.Min(len - minEndLeg * 0.5, h.UMax));
                    if (uB <= uA + 10.0) continue;
                }

                double vBypass = side > 0 ? (h.VMax + stagger) : (h.VMin - stagger);

                Point3d c1 = p1 + u * uA;
                Point3d c2 = c1 + v * vBypass;
                Point3d c3 = p1 + u * uB + v * vBypass;
                Point3d c4 = p1 + u * uB;

                rawPts.Add(c1);
                rawPts.Add(c2);
                rawPts.Add(c3);
                rawPts.Add(c4);
                obsCtx.BypassCount++;
            }

            rawPts.Add(p2);

            var refined = new List<Point3d> { rawPts[0] };
            for (int i = 0; i < rawPts.Count - 1; i++)
            {
                if (rawPts[i].DistanceTo(rawPts[i + 1]) < 1e-3) continue;
                var sub = RouteSegmentAroundObstacles(rawPts[i], rawPts[i + 1], obsCtx, pipeOdDrw, depth + 1);
                for (int k = 1; k < sub.Count; k++)
                    refined.Add(sub[k]);
            }

            return SimplifyOrthogonalPolyline(refined, Math.Max(15.0 * (pipeOdDrw > 1e-4 ? pipeOdDrw / 35.0 : 1.0), 1e-3));
        }

        private static List<Point3d> RouteSegmentStrictlyInside(
            Point3d p1, Point3d p2, FireObstacleRouterContext obsCtx, double pipeOdDrw)
        {
            if (obsCtx == null || !obsCtx.NeedsRouting)
                return new List<Point3d> { p1, p2 };

            if (IsSegmentStrictlyClear(p1, p2, obsCtx, pipeOdDrw * 0.5))
                return new List<Point3d> { p1, p2 };

            // الأولوية الأولى دائماً: التفاف متعامد نظيف بـ 4 كيعان 90° حول الأعمدة والحواجز طالما المسار داخل الـ Polyline
            if (!SegmentExitsOuterPoly(p1, p2, obsCtx) && obsCtx.HasObstacles)
            {
                var detour = RouteSegmentAroundObstacles(p1, p2, obsCtx, pipeOdDrw, 0);
                if (detour.Count > 2)
                {
                    bool staysInPoly = true;
                    for (int i = 0; i < detour.Count - 1; i++)
                    {
                        if (SegmentExitsOuterPoly(detour[i], detour[i + 1], obsCtx))
                        {
                            staysInPoly = false;
                            break;
                        }
                    }
                    // نتحقق من عدم اصطدام المسار الملتف بجسم عمود/حاجز آخر فقط (بدون رفضه بسبب هامش زائد عند البداية والنهاية)
                    if (staysInPoly && IsPolylineStrictlyClear(detour, obsCtx, pipeOdDrw * 0.15))
                        return detour;
                }
            }

            // الأولوية الثانية (عند الخروج من حدود Polyline غير قائم أو تداخل حواجز معقدة): شبكة A* متعامدة 100% (90° فقط)
            if (obsCtx.OuterPoly != null && obsCtx.OuterPoly.Count >= 3)
            {
                if (obsCtx.GridRouter == null)
                    obsCtx.GridRouter = new FireZoneAStarGrid(obsCtx);

                var gridPath = obsCtx.GridRouter.Route(p1, p2, obsCtx, pipeOdDrw);
                if (gridPath != null && gridPath.Count >= 2)
                {
                    if (gridPath.Count > 2) obsCtx.BypassCount++;
                    return gridPath;
                }
            }

            return RouteSegmentAroundObstacles(p1, p2, obsCtx, pipeOdDrw, 0);
        }

        private static List<Point3d> RoutePathStrictlyInside(
            Point3d a, Point3d b, Vector3d firstAxis, Vector3d secondAxis,
            FireObstacleRouterContext obsCtx, double pipeOdDrw)
        {
            if (obsCtx == null || !obsCtx.NeedsRouting)
                return BuildClean2LegOrtho(a, b, firstAxis, secondAxis, Math.Max(pipeOdDrw, 25.0));

            double minLeg = Math.Max(pipeOdDrw, obsCtx.WallInsetDrw * 0.25);
            var legA = BuildClean2LegOrtho(a, b, firstAxis, secondAxis, minLeg);
            if (IsPolylineStrictlyClear(legA, obsCtx, pipeOdDrw * 0.45))
                return legA;

            var legB = BuildClean2LegOrtho(a, b, secondAxis, firstAxis, minLeg);
            if (IsPolylineStrictlyClear(legB, obsCtx, pipeOdDrw * 0.45))
                return legB;

            // توجيه كل ضلع من المسار المتعامد بشكل مستقل بـ 90° قبل اللجوء لـ A*
            var routedLegsA = new List<Point3d> { legA[0] };
            bool legsAOk = true;
            for (int i = 0; i < legA.Count - 1; i++)
            {
                var sub = RouteSegmentStrictlyInside(legA[i], legA[i + 1], obsCtx, pipeOdDrw);
                if (sub == null || sub.Count < 2) { legsAOk = false; break; }
                for (int k = 1; k < sub.Count; k++) routedLegsA.Add(sub[k]);
            }
            if (legsAOk && routedLegsA.Count >= 2)
                return TightenOrthogonalPath(routedLegsA, obsCtx, pipeOdDrw * 0.35);

            return RouteSegmentStrictlyInside(a, b, obsCtx, pipeOdDrw);
        }

        private static List<Point3d> SimplifyOrthogonalPolyline(List<Point3d> pts, double tol)
        {
            if (pts == null || pts.Count <= 2) return pts;
            var dedup = new List<Point3d> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                if (pts[i].DistanceTo(dedup[dedup.Count - 1]) > tol)
                    dedup.Add(pts[i]);
            }
            if (dedup.Count <= 2) return dedup;

            var clean = new List<Point3d> { dedup[0] };
            for (int i = 1; i < dedup.Count - 1; i++)
            {
                Vector3d v1 = (dedup[i] - clean[clean.Count - 1]).GetNormal();
                Vector3d v2 = (dedup[i + 1] - dedup[i]).GetNormal();
                if (Math.Abs(v1.DotProduct(v2)) > 0.999)
                    continue;
                clean.Add(dedup[i]);
            }
            clean.Add(dedup[dedup.Count - 1]);
            return clean;
        }

        private static void AppendFirePipeRouted(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d p1, Point3d p2, double dnMm, string pipeLayer, double elvMm, bool doubleLine,
            bool addTag, double blkScale, FirePipeLabelUnit labelUnit, FireObstacleRouterContext obsCtx)
        {
            double len = p1.DistanceTo(p2);
            if (len < 15.0 * blkScale) return;

            if (obsCtx == null || !obsCtx.NeedsRouting)
            {
                AppendFirePipeSeg(tr, db, space, p1, p2, dnMm, elvMm, doubleLine, addTag, blkScale, labelUnit);
                return;
            }

            double odDrw = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnMm) * blkScale;
            var path = RouteSegmentStrictlyInside(p1, p2, obsCtx, odDrw);
            if (path.Count <= 2)
                AppendFirePipeSeg(tr, db, space, p1, p2, dnMm, elvMm, doubleLine, addTag, blkScale, labelUnit);
            else
                DrawTrimmedFirePolyline(tr, db, space, path, dnMm, pipeLayer, elvMm, doubleLine, addTag, blkScale, labelUnit);
        }

        private static void ConnectPipeAvoidingObstacles(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d fromPt, Point3d toPt, Vector3d primaryAxis, Vector3d perpAxis,
            double dnMm, string pipeLayer, double elvMm, bool doubleLine,
            bool addTag, double blkScale, FirePipeLabelUnit labelUnit, FireObstacleRouterContext obsCtx)
        {
            if (fromPt.DistanceTo(toPt) <= 15.0 * blkScale) return;

            double odDrw = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, dnMm) * blkScale;
            double dPerp = Math.Abs((toPt - fromPt).DotProduct(perpAxis));
            if (dPerp > 25.0 * blkScale)
            {
                var routed = RoutePathStrictlyInside(fromPt, toPt, primaryAxis, perpAxis, obsCtx, odDrw);
                DrawTrimmedFirePolyline(tr, db, space, routed, dnMm, pipeLayer, elvMm, doubleLine, addTag, blkScale, labelUnit);
            }
            else
            {
                AppendFirePipeRouted(tr, db, space, fromPt, toPt, dnMm, pipeLayer, elvMm, doubleLine, addTag, blkScale, labelUnit, obsCtx);
            }
        }

        private static Point3d FindSafeTdvPoint(
            Point3d spkPos, List<Point2d> poly, Vector3d ax1, Vector3d ax2, double off, FireObstacleRouterContext obsCtx = null)
        {
            Vector3d[] dirs = { ax1, -ax1, ax2, -ax2 };
            foreach (var d in dirs)
            {
                Point3d cand = spkPos + d * off;
                Point2d c2 = new Point2d(cand.X, cand.Y);
                if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(c2, poly) &&
                    (obsCtx == null || !IsPointInsideAnyObstacle(c2, obsCtx.Obstacles, obsCtx.ClearanceDrw * 0.5)))
                    return cand;
            }
            return spkPos + ax1 * off;
        }

        private static void EnsureZoneDividerLayer(Transaction tr, Database db)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has("P-FIRE-ZONE-DIV")) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = "P-FIRE-ZONE-DIV",
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, 2)
            };
            LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has("DASHED")) ltr.LinetypeObjectId = ltt["DASHED"];
            else if (ltt.Has("CENTER")) ltr.LinetypeObjectId = ltt["CENTER"];
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        private static void AppendEntities(Transaction tr, BlockTableRecord space, List<Entity> entities)
        {
            foreach (Entity e in entities)
            {
                space.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }
        }
    }
}
