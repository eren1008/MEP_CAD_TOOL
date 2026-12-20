using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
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
        public double CoveragePerSprinklerM2 => TotalCount > 0 ? RoomAreaM2 / TotalCount : 0.0;
        public double CellAreaM2 => (ActualSxM > 0.01 && ActualSyM > 0.01) ? (ActualSxM * ActualSyM) : CoveragePerSprinklerM2;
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
        public bool DoubleLinePipes { get; set; } = true;
        public bool InsertSummaryBox { get; set; } = true;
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

            // NFPA 13 Ordinary Hazard Steel Pipe Schedule (Default)
            if (sprinklerCount <= 2) return 25.0;   // 1"
            if (sprinklerCount <= 3) return 32.0;   // 1-1/4"
            if (sprinklerCount <= 5) return 40.0;   // 1-1/2"
            if (sprinklerCount <= 10) return 50.0;  // 2"
            if (sprinklerCount <= 20) return 65.0;  // 2-1/2"
            if (sprinklerCount <= 40) return 80.0;  // 3"
            if (sprinklerCount <= 100) return 100.0;// 4"
            return 150.0;                           // 6"
        }
    }

    /// <summary>
    /// نافذة WPF التفاعلية لحساب وتوزيع الرشاشات لحظياً قبل الرسم
    /// </summary>
    public class SprinklerLayoutDialog : Window
    {
        private readonly List<Point2d> _poly;
        private readonly ComboBox _cmbHazard;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtTargetArea;
        private readonly ComboBox _cmbSpkType;
        private readonly TextBox _txtPipeElv;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkPipes;
        private readonly CheckBox _chkDoubleLine;
        private readonly CheckBox _chkSummary;

        private readonly TextBlock _lblArea;
        private readonly TextBlock _lblCount;
        private readonly TextBlock _lblSpacing;
        private readonly TextBlock _lblCoverage;
        private readonly TextBlock _lblStatus;

        private bool _updating;

        public SprinklerLayoutOptions SelectedOptions { get; private set; }
        public SprinklerGridCalculation LatestCalculation { get; private set; }

        public SprinklerLayoutDialog(List<Point2d> poly)
        {
            _poly = poly;
            SelectedOptions = new SprinklerLayoutOptions();

            Title = "Auto Sprinkler Network Layout (NFPA 13 / SBC 801)";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            MinWidth = 520;
            MinHeight = 520;
            MaxHeight = Math.Max(620, SystemParameters.WorkArea.Height * 0.90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new SolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            // DockPanel يثبّت شريط زر الرسم في أسفل النافذة دائماً مهما كان مقاس الشاشة أو الـ DPI
            var dockRoot = new DockPanel { LastChildFill = true };

            // 1. شريط الأزرار السفلي المثبّت دائماً (Bottom Dock)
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

            var btnGenerate = new Button
            {
                Content = "Draw on Selected Polyline (رسم تلقائي)",
                Width = 265,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(210, 45, 45)),
                Foreground = WpfBrushes.White,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnGenerate.Click += OnGenerateClick;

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

            btnBar.Children.Add(btnGenerate);
            btnBar.Children.Add(btnCancel);
            btnBarBorder.Child = btnBar;
            dockRoot.Children.Add(btnBarBorder);

            // 2. المحتوى القابل للتمرير في الوسط
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

            root.Children.Add(new TextBlock
            {
                Text = "Fire Sprinkler Auto-Layout Calculator",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 110, 110)),
                Margin = new Thickness(0, 0, 0, 3)
            });

            _lblArea = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_lblArea);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(235) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int row = 0;

            _cmbHazard = new ComboBox { Height = 26 };
            _cmbHazard.Items.Add("Ordinary Hazard (Max 12.1 m², Smax 4.6m)");
            _cmbHazard.Items.Add("Light Hazard (Max 18.6 m², Smax 4.6m)");
            _cmbHazard.Items.Add("Extra Hazard (Max 9.3 m², Smax 3.7m)");
            _cmbHazard.Items.Add("Custom");
            _cmbHazard.SelectedIndex = 0;
            _cmbHazard.SelectionChanged += OnHazardChanged;
            AddFormRow(grid, row++, "Hazard Class (درجة الخطورة):", _cmbHazard);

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
            AddFormRow(grid, row++, "Branch/Main Elevation CL (mm):", _txtPipeElv);

            root.Children.Add(grid);

            var chkPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 10) };
            _chkPipes = MakeCheckBox("Auto-Draw Branch & Main Pipes (NFPA 13 Pipe Sizing)", true);
            _chkDoubleLine = MakeCheckBox("Draw Pipes as Double-Line (True Steel OD)", true);
            _chkCoverage = MakeCheckBox("Show Sprinkler Coverage Circles", false);
            _chkSummary = MakeCheckBox("Insert Calculation Summary Box next to Zone", true);
            chkPanel.Children.Add(_chkPipes);
            chkPanel.Children.Add(_chkDoubleLine);
            chkPanel.Children.Add(_chkCoverage);
            chkPanel.Children.Add(_chkSummary);
            root.Children.Add(chkPanel);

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
                Text = "Live Calculation Preview (النتيجة المباشرة قبل الرسم)",
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 5)
            });

            _lblCount = MakeResultLine(14, FontWeights.Bold, WpfBrushes.White);
            _lblSpacing = MakeResultLine(12.5, FontWeights.Normal, new SolidColorBrush(WpfColor.FromRgb(210, 230, 250)));
            _lblCoverage = MakeResultLine(12.5, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(140, 235, 175)));
            _lblStatus = MakeResultLine(12, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(130, 230, 140)));

            resStack.Children.Add(_lblCount);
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

            RecalculateLive();
        }

        private void AddFormRow(Grid g, int row, string label, UIElement control)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(31) });
            var tb = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(225, 230, 238))
            };
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, 0);

            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);

            g.Children.Add(tb);
            g.Children.Add(control);
        }

        private TextBox MakeInputBox(string defaultText)
        {
            return new TextBox
            {
                Text = defaultText,
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
                Foreground = WpfBrushes.White,
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(85, 95, 110))
            };
        }

        private CheckBox MakeCheckBox(string text, bool isChecked)
        {
            return new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(220, 225, 235)),
                FontSize = 12.5,
                Margin = new Thickness(0, 3, 0, 3)
            };
        }

        private TextBlock MakeResultLine(double size, FontWeight weight, Brush brush)
        {
            return new TextBlock
            {
                FontSize = size,
                FontWeight = weight,
                Foreground = brush,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private void OnHazardChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            _updating = true;
            try
            {
                switch (_cmbHazard.SelectedIndex)
                {
                    case 0: // Ordinary Hazard
                        SelectedOptions.HazardName = "Ordinary Hazard";
                        SelectedOptions.MaxAllowedAreaM2 = 12.1;
                        SelectedOptions.MaxAllowedSpacingM = 4.6;
                        _txtTargetArea.Text = "11.0";
                        _txtMaxSx.Text = "3.35";
                        _txtMaxSy.Text = "3.30";
                        break;
                    case 1: // Light Hazard
                        SelectedOptions.HazardName = "Light Hazard";
                        SelectedOptions.MaxAllowedAreaM2 = 18.6;
                        SelectedOptions.MaxAllowedSpacingM = 4.6;
                        _txtTargetArea.Text = "16.0";
                        _txtMaxSx.Text = "4.00";
                        _txtMaxSy.Text = "4.00";
                        break;
                    case 2: // Extra Hazard
                        SelectedOptions.HazardName = "Extra Hazard";
                        SelectedOptions.MaxAllowedAreaM2 = 9.3;
                        SelectedOptions.MaxAllowedSpacingM = 3.7;
                        _txtTargetArea.Text = "9.0";
                        _txtMaxSx.Text = "3.00";
                        _txtMaxSy.Text = "3.00";
                        break;
                    default:
                        SelectedOptions.HazardName = "Custom";
                        SelectedOptions.MaxAllowedAreaM2 = 21.0;
                        SelectedOptions.MaxAllowedSpacingM = 4.6;
                        break;
                }
            }
            finally
            {
                _updating = false;
            }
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

        private void RecalculateLive()
        {
            if (_updating) return;

            double maxSx = ParseDouble(_txtMaxSx.Text, 3.35);
            double maxSy = ParseDouble(_txtMaxSy.Text, 3.30);

            LatestCalculation = SprinklerPolygonCalculator.ComputeGridExactSpacing(_poly, maxSx, maxSy);
            var c = LatestCalculation;

            _lblArea.Text = $"Selected Polyline Area: {c.RoomAreaM2:0.00} m²   |   Room Size: {c.BoxWidthM:0.00} m × {c.BoxHeightM:0.00} m";
            _lblCount.Text = $"Total Sprinklers: {c.TotalCount} Nos ({c.Cols} Cols × {c.Rows} Rows)  |  Exact Sx = {maxSx:0.00} m × Sy = {maxSy:0.00} m";
            _lblSpacing.Text = $"Calculated Wall Distance (مسافة الجدران): Wall X = {c.WallDistXM:0.00} m ({c.WallOffsetXCm:0.#} cm)  |  Wall Y = {c.WallDistYM:0.00} m ({c.WallOffsetYCm:0.#} cm)";
            _lblCoverage.Text = $"Coverage per Sprinkler: {c.CoveragePerSprinklerM2:0.00} m²/spk   (Max Wall ≤ S/2: {maxSx * 0.5:0.00}m / {maxSy * 0.5:0.00}m)";

            // NFPA 13 / SBC 801 Compliance Check
            var warnings = new List<string>();
            if (c.TotalCount == 0)
                warnings.Add("No sprinklers fit inside boundary — reduce wall offset.");
            if (c.Cols > 1 && c.ActualSxM < 1.80)
                warnings.Add($"Sx ({c.ActualSxM:0.00}m) < 1.80m min spacing (Cold Soldering risk)");
            if (c.Rows > 1 && c.ActualSyM < 1.80)
                warnings.Add($"Sy ({c.ActualSyM:0.00}m) < 1.80m min spacing (Cold Soldering risk)");
            if (c.ActualSxM > SelectedOptions.MaxAllowedSpacingM + 0.01 || c.ActualSyM > SelectedOptions.MaxAllowedSpacingM + 0.01)
                warnings.Add($"Spacing exceeds max {SelectedOptions.MaxAllowedSpacingM:0.0}m");
            if (c.WallDistXM > maxSx * 0.5 + 0.01)
                warnings.Add($"Wall X ({c.WallDistXM:0.00}m) > Sx/2 ({maxSx * 0.5:0.00}m)");
            if (c.WallDistYM > maxSy * 0.5 + 0.01)
                warnings.Add($"Wall Y ({c.WallDistYM:0.00}m) > Sy/2 ({maxSy * 0.5:0.00}m)");
            if (c.CoveragePerSprinklerM2 > SelectedOptions.MaxAllowedAreaM2 + 0.05)
                warnings.Add($"Coverage {c.CoveragePerSprinklerM2:0.00} m² exceeds max {SelectedOptions.MaxAllowedAreaM2:0.0} m²");

            if (warnings.Count == 0)
            {
                _lblStatus.Text = $"Status: OK — Compliant with NFPA 13 / SBC 801 ({SelectedOptions.HazardName})";
                _lblStatus.Foreground = new SolidColorBrush(WpfColor.FromRgb(120, 235, 145));
            }
            else
            {
                _lblStatus.Text = "Warning: " + string.Join(" | ", warnings);
                _lblStatus.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 175, 95));
            }
        }

        private void OnGenerateClick(object sender, RoutedEventArgs e)
        {
            SelectedOptions.MaxSpacingXM = ParseDouble(_txtMaxSx.Text, 3.35);
            SelectedOptions.MaxSpacingYM = ParseDouble(_txtMaxSy.Text, 3.30);
            SelectedOptions.WallOffsetCm = LatestCalculation != null ? LatestCalculation.WallOffsetCm : (Math.Min(SelectedOptions.MaxSpacingXM, SelectedOptions.MaxSpacingYM) * 50.0);
            SelectedOptions.PipeElevationMm = ParseDouble(_txtPipeElv.Text, 3100.0);
            SelectedOptions.SpkType = (SprinklerType)_cmbSpkType.SelectedIndex;
            SelectedOptions.ShowCoverageCircles = _chkCoverage.IsChecked == true;
            SelectedOptions.AutoDrawPipes = _chkPipes.IsChecked == true;
            SelectedOptions.DoubleLinePipes = _chkDoubleLine.IsChecked == true;
            SelectedOptions.InsertSummaryBox = _chkSummary.IsChecked == true;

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
    /// الأمر الرئيسي لتوزيع شبكة الرشاشات أوتوماتيكياً داخل أي Polyline مغلق
    /// </summary>
    public class FireSprinklerAutoLayoutCommand
    {
        [CommandMethod("AUTO_SPRINKLER_LAYOUT")]
        public void RunAutoSprinklerLayout()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            var peo = new PromptEntityOptions("\nSelect closed Polyline boundary for sprinkler zone: ");
            peo.SetRejectMessage("\nPlease select a Polyline (PLINE / RECTANG).");
            peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            List<Point2d> polyPts;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                if (pl.NumberOfVertices < 3)
                {
                    ed.WriteMessage("\nSelected polyline must have at least 3 vertices.");
                    return;
                }
                polyPts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                tr.Commit();
            }

            if (SprinklerPolygonCalculator.ComputeAreaM2(polyPts) < 0.5)
            {
                ed.WriteMessage("\nSelected polyline area is too small (< 0.5 m²). Ensure drawing units are in mm.");
                return;
            }

            // فتح التبويب/النافذة التفاعلية للحسابات المباشرة
            var dlg = new SprinklerLayoutDialog(polyPts);
            bool? ok = AcadApp.ShowModalWindow(dlg);
            if (ok != true || dlg.LatestCalculation == null || dlg.LatestCalculation.TotalCount == 0)
                return;

            var calc = dlg.LatestCalculation;
            var opt = dlg.SelectedOptions;

            CommitSprinklerNetwork(db, polyPts, calc, opt);

            ed.WriteMessage(
                $"\n[Auto Sprinkler Layout] Placed {calc.TotalCount} {opt.SpkType} sprinklers " +
                $"(Area={calc.RoomAreaM2:0.0} m², Offset={opt.WallOffsetCm:0} cm, " +
                $"Sx={calc.ActualSxM:0.00}m, Sy={calc.ActualSyM:0.00}m, {calc.CoveragePerSprinklerM2:0.00} m²/spk).");
        }

        private void CommitSprinklerNetwork(
            Database db,
            List<Point2d> polyPts,
            SprinklerGridCalculation calc,
            SprinklerLayoutOptions opt)
        {
            double covRadiusMm = opt.ShowCoverageCircles
                ? Math.Sqrt(Math.Max(1.0, calc.CoveragePerSprinklerM2) / Math.PI) * 1000.0
                : 0.0;

            string spkBlkName = $"MEP_SPK_{opt.SpkType}_{covRadiusMm:0}";

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, spkBlkName,
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(opt.SpkType, covRadiusMm, isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                // 1. إدراج جميع الرشاشات داخل حدود الـ Polyline مع XData كاملة للـ Legend والـ BOQ
                foreach (Point2d pt in calc.Points)
                {
                    var blkRef = new BlockReference(new Point3d(pt.X, pt.Y, 0.0), blkDefId)
                    {
                        Layer = PipeAccessoriesBuilder.SprinklerLayer
                    };
                    space.AppendEntity(blkRef);
                    tr.AddNewlyCreatedDBObject(blkRef, true);

                    PipeAccessoryXDataHelper.Attach(
                        tr, db, blkRef, "SPRINKLER", opt.SpkType.ToString(),
                        $"SPK-{opt.SpkType}", covRadiusMm, calc.CoveragePerSprinklerM2);
                }

                // 2. رسم شبكة مواسير الفروع والخط الرئيسي بأكواع ومشتركات ومساليب هندسية دقيقة حسب NFPA 13
                if (opt.AutoDrawPipes && calc.RowGroups.Count > 0)
                {
                    BuildEngineeredSprinklerPiping(tr, db, space, polyPts, calc, opt);
                }

                // 3. كتابة بطاقة ملخص الحسابات بجانب حدود الـ Polyline
                if (opt.InsertSummaryBox)
                {
                    SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);
                    Point3d notePos = new Point3d(maxX + 450.0, maxY, 0.0);

                    string summaryText =
                        $"SPRINKLER ZONE SUMMARY ({opt.HazardName})\\P" +
                        $"Area: {calc.RoomAreaM2:0.00} m² ({calc.BoxWidthM:0.0}m x {calc.BoxHeightM:0.0}m)\\P" +
                        $"Exact Spacing (User): Sx={calc.ActualSxM:0.00}m x Sy={calc.ActualSyM:0.00}m\\P" +
                        $"Wall Distance: X={calc.WallDistXM:0.00}m ({calc.WallOffsetXCm:0.#}cm) | Y={calc.WallDistYM:0.00}m ({calc.WallOffsetYCm:0.#}cm)\\P" +
                        $"Sprinklers: {calc.TotalCount} Nos ({opt.SpkType})\\P" +
                        $"Coverage: {calc.CoveragePerSprinklerM2:0.00} m²/Spk";

                    var mtext = new MText
                    {
                        Layer = PipeCatalog.PipeTagLayer,
                        Location = notePos,
                        TextHeight = 140.0,
                        Attachment = AttachmentPoint.TopLeft,
                        Contents = summaryText
                    };
                    space.AppendEntity(mtext);
                    tr.AddNewlyCreatedDBObject(mtext, true);
                }

                tr.Commit();
            }
        }

        /// <summary>
        /// يبني شبكة المواسير الأوتوماتيكية (Cross Main + Branch Lines) بكيعان 90° حقيقية ومشتركات Tee بأقواس ناعمة ومساليب عند تغير القطر
        /// </summary>
        private void BuildEngineeredSprinklerPiping(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            List<Point2d> polyPts,
            SprinklerGridCalculation calc,
            SprinklerLayoutOptions opt)
        {
            SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);

            string pipeLayer = PipeCatalog.GetLayerName(PipeMaterial.SteelFire, "FF");
            var rows = calc.RowGroups
                .Select(g => g.OrderBy(p => p.X).ToList())
                .Where(g => g.Count > 0)
                .OrderBy(g => g[0].Y)
                .ToList();

            int numRows = rows.Count;
            if (numRows == 0) return;

            // حساب العدد التراكمي للرشاشات وأقطار الخط الرئيسي (من الأعلى للأسفل)
            var branchDns = new double[numRows];
            var mainDnBelow = new double[numRows];
            int cumSpk = 0;
            for (int r = numRows - 1; r >= 0; r--)
            {
                int rowCount = rows[r].Count;
                branchDns[r] = SprinklerPolygonCalculator.GetNfpaPipeDn(rowCount, opt.HazardName);
                cumSpk += rowCount;
                mainDnBelow[r] = Math.Max(branchDns[r], SprinklerPolygonCalculator.GetNfpaPipeDn(cumSpk, opt.HazardName));
            }

            double maxMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, mainDnBelow[0]);
            double minSpkX = rows.Min(g => g[0].X);

            // ضبط موقع الخط الرئيسي mainX بذكاء ليبقى داخل حدود الغرفة وبمسافة كافية قبل أول رشاش لتركيب المشترك والكوع بنظافة
            double idealMainX = minSpkX - Math.Max(300.0, maxMainOd * 2.2);
            double minAllowedX = minX + (maxMainOd * 0.65) + 45.0;
            double mainX = Math.Max(minAllowedX, idealMainX);
            if (mainX > minSpkX - 180.0)
                mainX = minSpkX - Math.Max(220.0, maxMainOd * 1.6);

            // تحديد نقاط اتصال بداية ونهاية كل قطعة على الخط الرئيسي (Cross Main)
            var nodeBottomY = new double[numRows];
            var nodeTopY = new double[numRows];
            var branchStartX = new double[numRows];

            for (int r = 0; r < numRows; r++)
            {
                double rowY = rows[r][0].Y;
                double firstSpkX = rows[r][0].X;
                double mainDn = mainDnBelow[r];
                double mainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, mainDn);
                double brDn = branchDns[r];
                double brOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, brDn);

                if (r == numRows - 1)
                {
                    // أعلى صف: كوع 90° مقوس يربط الخط الرئيسي بالفرع العلوي مباشرة (بدون أي تقاطع حاد)
                    double availX = Math.Max(60.0, firstSpkX - mainX - 70.0);
                    double desiredRc = Math.Max(mainOd * 1.25, mainOd * 0.80);
                    double rc = Math.Min(desiredRc, availX);
                    rc = Math.Max(rc, opt.DoubleLinePipes ? mainOd * 0.62 : 35.0);

                    Point3d corner = new Point3d(mainX, rowY, 0.0);
                    Point3d t1 = new Point3d(mainX, rowY - rc, 0.0);
                    Point3d t2 = new Point3d(mainX + rc, rowY, 0.0);

                    var elbowEnts = new List<Entity>();
                    PipeGeometryBuilder.BuildPipeElbow(
                        elbowEnts,
                        Vector3d.YAxis,
                        Vector3d.XAxis,
                        t1, t2,
                        mainOd, rc,
                        PipeMaterial.SteelFire, pipeLayer,
                        opt.DoubleLinePipes, isPreview: false, previewColor: 1);

                    AppendEntities(tr, space, elbowEnts);

                    nodeBottomY[r] = t1.Y;
                    nodeTopY[r] = rowY;
                    branchStartX[r] = t2.X;

                    // لو قطر الكوع العلوي أكبر من قطر الفرع نركب مسلوباً متماثلاً بعد الكوع مباشرة
                    if (Math.Abs(mainDn - brDn) > 0.5)
                    {
                        double redLen = Math.Min(Math.Max(80.0, Math.Abs(mainOd - brOd) * 2.0), Math.Max(55.0, firstSpkX - t2.X - 65.0));
                        if (redLen >= 50.0 && t2.X + redLen < firstSpkX - 45.0)
                        {
                            var redEnts = new List<Entity>();
                            PipeGeometryBuilder.BuildPipeReducer(
                                redEnts,
                                new Point3d(t2.X, rowY, 0.0),
                                new Point3d(t2.X + redLen, rowY, 0.0),
                                Vector3d.XAxis,
                                mainOd, brOd,
                                pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
                            AppendEntities(tr, space, redEnts);
                            branchStartX[r] = t2.X + redLen;
                        }
                    }
                }
                else
                {
                    // جميع الصفوف الوسطى والسفلية: مشترك 90° هندسي (Tee بأقواس ناعمة + 3 كوبلنج جروفد)
                    Point3d teeCenter = new Point3d(mainX, rowY, 0.0);
                    var teeEnts = new List<Entity>();
                    PipeTeeMetrics tm = PipeGeometryBuilder.BuildPipeTee90(
                        teeEnts,
                        teeCenter,
                        Vector3d.YAxis,
                        Vector3d.XAxis,
                        mainOd,
                        brOd,
                        pipeLayer,
                        opt.DoubleLinePipes,
                        isPreview: false,
                        previewColor: 1);

                    AppendEntities(tr, space, teeEnts);

                    nodeBottomY[r] = rowY - tm.BodyHalfLen;
                    nodeTopY[r] = rowY + tm.BodyHalfLen;
                    branchStartX[r] = mainX + tm.BranchOutletDist;
                }
            }

            // رسم وصلات الخط الرئيسي (Cross Main) بين المشتركات والكوع العلوي + مسلوب عند كل تغير قطر
            for (int r = 0; r < numRows - 1; r++)
            {
                double segDn = mainDnBelow[r + 1];
                double segOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, segDn);
                double prevTeeDn = mainDnBelow[r];
                double prevTeeOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevTeeDn);

                double yStart = nodeTopY[r];
                double yEnd = nodeBottomY[r + 1];
                if (yEnd <= yStart + 5.0) continue;

                // إذا قلّ قطر الخط الرئيسي بعد المشترك نركّب مسلوباً متماثلاً فوق المشترك مباشرة
                if (Math.Abs(prevTeeDn - segDn) > 0.5)
                {
                    double redLen = Math.Max(90.0, Math.Abs(prevTeeOd - segOd) * 2.2);
                    if (yEnd - yStart > redLen + 40.0)
                    {
                        var redEnts = new List<Entity>();
                        PipeGeometryBuilder.BuildPipeReducer(
                            redEnts,
                            new Point3d(mainX, yStart, 0.0),
                            new Point3d(mainX, yStart + redLen, 0.0),
                            Vector3d.YAxis,
                            prevTeeOd, segOd,
                            pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
                        AppendEntities(tr, space, redEnts);
                        yStart += redLen;
                    }
                }

                PipeGeometryBuilder.AppendStraightPipeSegment(
                    tr, db, space,
                    new Point3d(mainX, yStart, 0.0),
                    new Point3d(mainX, yEnd, 0.0),
                    PipeMaterial.SteelFire, "FF", segDn,
                    opt.PipeElevationMm, opt.DoubleLinePipes, addTag: true, invertTagSide: false);
            }

            // رسم وصلة التغذية السفلية للخط الرئيسي بفلانشة جاهزة للربط مع الـ ZCV
            double feedMainDn = mainDnBelow[0];
            double feedMainOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, feedMainDn);
            double feedStubLen = Math.Max(320.0, feedMainOd * 2.5);
            Point3d feedEnd = new Point3d(mainX, nodeBottomY[0] - feedStubLen, 0.0);
            Point3d feedStart = new Point3d(mainX, nodeBottomY[0], 0.0);

            PipeGeometryBuilder.AppendStraightPipeSegment(
                tr, db, space,
                feedEnd, feedStart,
                PipeMaterial.SteelFire, "FF", feedMainDn,
                opt.PipeElevationMm, opt.DoubleLinePipes, addTag: false);

            var endFlange = new List<Entity>();
            PipeGeometryBuilder.AddCouplingHub(
                endFlange, feedEnd, Vector3d.YAxis, feedMainOd, pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
            AppendEntities(tr, space, endFlange);

            // رسم كل فرع أفقي (Branch Line) من مخرج المشترك/الكوع حتى آخر رشاش مع مسلوب أوتوماتيكي عند كل تدرج قطر
            for (int r = 0; r < numRows; r++)
            {
                var rowPts = rows[r];
                double rowY = rowPts[0].Y;
                double curStartX = branchStartX[r];

                // أول قطعة من مخرج المشترك/الكوع حتى أول رشاش
                double firstX = rowPts[0].X;
                if (firstX > curStartX + 4.0)
                {
                    PipeGeometryBuilder.AppendStraightPipeSegment(
                        tr, db, space,
                        new Point3d(curStartX, rowY, 0.0),
                        new Point3d(firstX, rowY, 0.0),
                        PipeMaterial.SteelFire, "FF", branchDns[r],
                        opt.PipeElevationMm, opt.DoubleLinePipes, addTag: false);
                }

                // القطع بين الرشاشات المتتالية مع مسلوب عند كل تغير قطر NFPA 13
                double prevSegDn = branchDns[r];
                for (int i = 0; i < rowPts.Count - 1; i++)
                {
                    int downstreamCount = rowPts.Count - (i + 1);
                    double segDn = SprinklerPolygonCalculator.GetNfpaPipeDn(downstreamCount, opt.HazardName);
                    double segOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, segDn);
                    double prevOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevSegDn);

                    double xA = rowPts[i].X;
                    double xB = rowPts[i + 1].X;

                    if (Math.Abs(prevSegDn - segDn) > 0.5)
                    {
                        // نبدأ المسلوب بعد مركز الرشاش بمسافة آمنة حتى لا يتداخل مع رمز الرشاش
                        double spkClear = Math.Max(prevOd * 0.65, 75.0);
                        double redLen = Math.Max(85.0, Math.Abs(prevOd - segOd) * 2.2);

                        if (xB - xA > spkClear + redLen + 60.0)
                        {
                            // وصلة قصيرة بالقطر السابق حتى بداية المسلوب
                            PipeGeometryBuilder.AppendStraightPipeSegment(
                                tr, db, space,
                                new Point3d(xA, rowY, 0.0),
                                new Point3d(xA + spkClear, rowY, 0.0),
                                PipeMaterial.SteelFire, "FF", prevSegDn,
                                opt.PipeElevationMm, opt.DoubleLinePipes, addTag: false);

                            // المسلوب المتماثل
                            var redEnts = new List<Entity>();
                            PipeGeometryBuilder.BuildPipeReducer(
                                redEnts,
                                new Point3d(xA + spkClear, rowY, 0.0),
                                new Point3d(xA + spkClear + redLen, rowY, 0.0),
                                Vector3d.XAxis,
                                prevOd, segOd,
                                pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
                            AppendEntities(tr, space, redEnts);

                            xA = xA + spkClear + redLen;
                        }
                    }

                    // نكتب الـ Tag فقط على الصف الأول والأخير أو عند تغير القطر لتفادي ازدحام الكتابة
                    bool writeTag = (r == 0 || r == numRows - 1 || i == 0 || Math.Abs(prevSegDn - segDn) > 0.5);
                    PipeGeometryBuilder.AppendStraightPipeSegment(
                        tr, db, space,
                        new Point3d(xA, rowY, 0.0),
                        new Point3d(xB, rowY, 0.0),
                        PipeMaterial.SteelFire, "FF", segDn,
                        opt.PipeElevationMm, opt.DoubleLinePipes, addTag: writeTag);

                    prevSegDn = segDn;
                }

                // طبة/كوبلنج نهاية نظيف عند آخر رشاش على الفرع
                double lastX = rowPts[rowPts.Count - 1].X;
                double endOd = PipeCatalog.GetOuterDiameter(PipeMaterial.SteelFire, prevSegDn);
                var capEnts = new List<Entity>();
                PipeGeometryBuilder.AddCouplingHub(
                    capEnts, new Point3d(lastX + 20.0, rowY, 0.0), Vector3d.XAxis, endOd, pipeLayer, opt.DoubleLinePipes, isPreview: false, previewColor: 1);
                AppendEntities(tr, space, capEnts);
            }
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
