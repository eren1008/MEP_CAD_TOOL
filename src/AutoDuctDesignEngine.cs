using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public enum AutoDuctSystemMode
    {
        SmokeExtract = 0,   // سحب دخان (SEF + SMG)
        FreshAir = 1,       // هواء نقي (FAHU + SAG)
        Pressurization = 2  // ضغط هواء (PF + SAG)
    }

    public enum AutoDuctPathMode
    {
        CustomPolyline = 0,  // مسار Polyline مرسوم لكل مروحة (تختاره بنفسك بدون مسار محيطي تلقائي)
        ShortPerimeter = 1,  // أقصر مسار بجوار حدود الـ Polyline
        LongPerimeter = 2,   // المسار الأطول حول حدود الـ Polyline
        DirectOrthogonal = 3 // مسار متعامد مباشر (L-Shape)
    }

    public enum GrilleBranchSideMode
    {
        AutoInward = 0,   // تلقائي نحو مركز المساحة
        LeftOfPath = 1,   // يسار اتجاه المسار
        RightOfPath = 2,  // يمين اتجاه المسار
        Alternating = 3   // تبادلي يمين ويسار
    }

    public enum MultiFanDialogAction
    {
        Cancel = 0,
        PickSingleFan = 1,
        PickAllThenDraw = 2,
        DrawAllNow = 3,
        PickSingleFanPolyline = 4
    }

    public enum GrilleSizingMode
    {
        ManualCount = 0, // أختار عدد الجريلات بنفسي (بدون حد أقصى 30)
        AutoByCfm = 1    // تلقائي حسب سعة الجريلة (CFM/Grille)
    }

    /// <summary>
    /// بيانات كل مروحة داخل التوزيع متعدد المراوح (المساحة + مسار الـ Polyline المخصص أو نقطتا البداية والنهاية)
    /// </summary>
    public class AutoFanUnitState
    {
        public int FanNumber { get; set; }
        public double AssignedAreaM2 { get; set; }
        public int CustomGrilleCount { get; set; } = 0; // 0 = يتبع الإعداد العام، >0 = عدد مخصص لهذه المروحة
        public bool HasPath { get; set; }
        public Point3d StartPt { get; set; }
        public Point3d EndPt { get; set; }
        public List<Point3d> CustomPathVertices { get; set; } = new List<Point3d>();
        public List<List<Point3d>> CustomRawPolylines { get; set; } = new List<List<Point3d>>();
        public Point3d CustomRootHintPt { get; set; }
        public bool HasCustomRootHint { get; set; }
        public bool HasCustomPolyline =>
            (CustomRawPolylines != null && CustomRawPolylines.Count > 0) ||
            (CustomPathVertices != null && CustomPathVertices.Count >= 2);
        public List<ObjectId> TempMarkerIds { get; } = new List<ObjectId>();
    }

    /// <summary>
    /// فرع شجري واحد داخل مسار مروحة متفرع (يدعم مسار رايح جاي أو 1 بداية و 2+ نهايات بدون أي تراكب صاج!)
    /// </summary>
    public class AutoDuctTreeBranchPlan
    {
        public int BranchId { get; set; }
        public int ParentBranchId { get; set; } = -1;
        public List<int> ChildBranchIds { get; set; } = new List<int>();
        public List<Point3d> Vertices { get; set; } = new List<Point3d>();
        public double LengthMm { get; set; }
        public int AssignedGrilleCount { get; set; }
        public double DownstreamChildCfm { get; set; }
        public double InitialCfm { get; set; }
        public double StartWidthMm { get; set; }
        public double StartHeightMm { get; set; }
        public double EndWidthMm { get; set; }
        public double EndHeightMm { get; set; }
        public bool IsStraightContinuation { get; set; }
        public List<AutoDuctRunSegment> Segments { get; set; } = new List<AutoDuctRunSegment>();
        public double StraightLossPa { get; set; }
        public int ElbowCount { get; set; }
        public int TransitionCount { get; set; }
    }

    public class AutoDuctRunSegment
    {
        public Point3d StartPt { get; set; }
        public Point3d EndPt { get; set; }
        public double LengthM { get; set; }
        public double AirflowCfm { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public double VelocityMs { get; set; }
        public double FrictionPaPerM { get; set; }
        public double StraightLossPa { get; set; }
        public bool HasGrilleAtEnd { get; set; }
        public double GrilleCfm { get; set; }
    }

    public class AutoDuctDesignResult
    {
        public int FanNumber { get; set; }
        public string FanTag { get; set; }
        public AutoDuctSystemMode SystemMode { get; set; }
        public bool IsEstimatedPath { get; set; }

        public double TotalSpaceAreaM2 { get; set; }
        public double AssignedAreaM2 { get; set; }
        public double BoxWidthM { get; set; }
        public double BoxHeightM { get; set; }
        public double CeilingHeightM { get; set; }
        public double Ach { get; set; }

        public double RunCfm { get; set; }
        public double RunLs => RunCfm * 0.471947;

        public int GrilleCount { get; set; }
        public double CfmPerGrille { get; set; }
        public SideGrilleType GrilleType { get; set; }
        public double GrilleWidthMm { get; set; }
        public double GrilleHeightMm { get; set; }
        public double GrilleFaceVelMs { get; set; }

        public List<Point3d> PolylineVertices { get; set; } = new List<Point3d>();
        public List<AutoDuctRunSegment> Segments { get; set; } = new List<AutoDuctRunSegment>();
        public List<AutoDuctTreeBranchPlan> TreeBranches { get; set; } = new List<AutoDuctTreeBranchPlan>();
        public int BranchEndCount => TreeBranches != null && TreeBranches.Count > 0 ? Math.Max(1, TreeBranches.Count(tb0 => tb0.ChildBranchIds.Count == 0)) : 1;
        public double TotalDuctLengthM { get; set; }
        public int ElbowCount { get; set; }
        public int TransitionCount { get; set; }

        public double MainWidthMm { get; set; }
        public double MainHeightMm { get; set; }
        public double MainVelMs { get; set; }
        public double MainAspectRatio => MainHeightMm > 1.0 ? (MainWidthMm / MainHeightMm) : 1.0;

        public double StraightFrictionPa { get; set; }
        public double ElbowLossPa { get; set; }
        public double TransitionLossPa { get; set; }
        public double AccessoriesLossPa { get; set; }
        public double SafetyPercent { get; set; }
        public double TotalEspPa { get; set; }
        public double TotalEspInWg => TotalEspPa / 249.0889;

        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// محرك التصميم الهيدروليكي والهندسي التلقائي للصاج لكل مروحة (SMACNA / ASHRAE) مع حساب ESP مستقل لكل مروحة
    /// </summary>
    public static class AutoDuctHydraulicEngine
    {
        /// <summary>
        /// يضمن إنشاء جميع طبقات الصاج والدامبرات والجريلات والمعدات قبل الرسم لتجنب خطأ eKeyNotFound نهائياً
        /// </summary>
        public static void EnsureAllAutoDuctLayers(Database db)
        {
            DuctRoutingCommand.EnsureDuctLayersExist(db);
            TerminalsAndEquipBuilder.EnsureLayersExist(db);
            DuctExtraXDataHelper.EnsureInsulationLayer(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayerIfMissing(tr, lt, DamperGeometryBuilder.VcdLayer, 3);
                CreateLayerIfMissing(tr, lt, DamperGeometryBuilder.FireDamperLayer, 1);
                tr.Commit();
            }
        }

        private static void CreateLayerIfMissing(Transaction tr, LayerTable lt, string name, short colorIdx)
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

        public static double SignedArea(List<Point2d> poly)
        {
            double s = 0.0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                s += (a.X * b.Y) - (b.X * a.Y);
            }
            return 0.5 * s;
        }

        public static List<Point2d> EnsureCcw(List<Point2d> raw)
        {
            var pts = new List<Point2d>();
            foreach (Point2d p in raw)
            {
                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(p) > 5.0)
                    pts.Add(p);
            }
            if (pts.Count > 1 && pts[0].GetDistanceTo(pts[pts.Count - 1]) < 5.0)
                pts.RemoveAt(pts.Count - 1);

            if (pts.Count >= 3 && SignedArea(pts) < 0.0)
                pts.Reverse();
            return pts;
        }

        public static List<Point2d> BuildInwardOffsetPolygon(List<Point2d> rawPoly, double offsetMm)
        {
            var pts = EnsureCcw(rawPoly);
            int n = pts.Count;
            if (n < 3 || offsetMm <= 10.0) return pts;

            var edges = new List<(Point2d P1, Point2d P2, double Dx, double Dy)>();
            for (int i = 0; i < n; i++)
            {
                Point2d a = pts[i];
                Point2d b = pts[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 20.0) continue;
                double ux = dx / len;
                double uy = dy / len;
                double nx = -uy;
                double ny = ux;
                edges.Add((
                    new Point2d(a.X + nx * offsetMm, a.Y + ny * offsetMm),
                    new Point2d(b.X + nx * offsetMm, b.Y + ny * offsetMm),
                    ux, uy));
            }

            int m = edges.Count;
            if (m < 3) return pts;

            var result = new List<Point2d>();
            for (int i = 0; i < m; i++)
            {
                var prev = edges[(i - 1 + m) % m];
                var curr = edges[i];

                double det = prev.Dx * (-curr.Dy) - prev.Dy * (-curr.Dx);
                if (Math.Abs(det) < 1e-5)
                {
                    result.Add(curr.P1);
                }
                else
                {
                    double rx = curr.P1.X - prev.P1.X;
                    double ry = curr.P1.Y - prev.P1.Y;
                    double t = (rx * (-curr.Dy) - ry * (-curr.Dx)) / det;
                    Point2d inter = new Point2d(prev.P1.X + t * prev.Dx, prev.P1.Y + t * prev.Dy);
                    if (inter.GetDistanceTo(curr.P1) > offsetMm * 3.2)
                        result.Add(curr.P1);
                    else
                        result.Add(inter);
                }
            }

            if (Math.Abs(SignedArea(result)) < 10000.0)
                return pts;

            return result;
        }

        private static void ProjectOntoClosedPoly(
            Point2d pt, List<Point2d> poly, out double perim, out double bestS, out Point2d bestPt)
        {
            int n = poly.Count;
            double cum = 0.0;
            double minDist = double.MaxValue;
            bestS = 0.0;
            bestPt = poly[0];

            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-5) continue;

                double t = Math.Max(0.0, Math.Min(1.0, ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / (len * len)));
                Point2d cand = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = pt.GetDistanceTo(cand);
                if (d < minDist)
                {
                    minDist = d;
                    bestS = cum + t * len;
                    bestPt = cand;
                }
                cum += len;
            }
            perim = Math.Max(1.0, cum);
        }

        private static List<Point3d> TraceForward(List<Point2d> poly, Point2d startPt, Point2d endPt)
        {
            ProjectOntoClosedPoly(startPt, poly, out double perim, out double s1, out Point2d p1);
            ProjectOntoClosedPoly(endPt, poly, out _, out double s2, out Point2d p2);

            int n = poly.Count;
            var cumVerts = new double[n + 1];
            for (int i = 0; i < n; i++)
                cumVerts[i + 1] = cumVerts[i] + poly[i].GetDistanceTo(poly[(i + 1) % n]);

            double target = s2 >= s1 ? s2 : (s2 + perim);
            var outPts = new List<Point3d> { new Point3d(p1.X, p1.Y, 0.0) };

            for (int k = 0; k < 2 * n; k++)
            {
                double sv = cumVerts[k % n] + (k >= n ? perim : 0.0);
                if (sv > s1 + 250.0 && sv < target - 250.0)
                {
                    Point2d v = poly[k % n];
                    Point3d v3 = new Point3d(v.X, v.Y, 0.0);
                    if (outPts[outPts.Count - 1].DistanceTo(v3) > 250.0)
                        outPts.Add(v3);
                }
            }

            Point3d end3 = new Point3d(p2.X, p2.Y, 0.0);
            if (outPts[outPts.Count - 1].DistanceTo(end3) > 250.0)
                outPts.Add(end3);

            return CleanPathVertices(outPts);
        }

        /// <summary>
        /// استخراج مسار Polyline مرسوم بدقة تامة بدون تغيير زواياه أو سحبه لحدود الغرفة
        /// </summary>
        public static List<Point3d> ExtractOpenPolylinePath3d(DbPolyline pl)
        {
            var raw = new List<Point3d>();
            if (pl == null || pl.NumberOfVertices < 2) return raw;
            int n = pl.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                Point2d p2 = pl.GetPoint2dAt(i);
                raw.Add(new Point3d(p2.X, p2.Y, 0.0));

                double bulge = pl.GetBulgeAt(i);
                if (Math.Abs(bulge) > 1e-6 && (i < n - 1 || pl.Closed))
                {
                    CircularArc2d arc = pl.GetArcSegment2dAt(i);
                    Point2d[] samples = arc.GetSamplePoints(8);
                    for (int k = 1; k < samples.Length - 1; k++)
                        raw.Add(new Point3d(samples[k].X, samples[k].Y, 0.0));
                }
            }
            if (pl.Closed && raw.Count >= 2 && raw[0].DistanceTo(raw[raw.Count - 1]) > 25.0)
                raw.Add(raw[0]);

            return CleanCustomPolylineVertices(raw);
        }

        public static List<Point3d> CleanCustomPolylineVertices(List<Point3d> pts)
        {
            if (pts == null || pts.Count < 2) return pts ?? new List<Point3d>();
            var dedup = new List<Point3d> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                if (pts[i].DistanceTo(dedup[dedup.Count - 1]) > 25.0)
                    dedup.Add(pts[i]);
            }
            if (dedup.Count <= 2) return dedup;

            var clean = new List<Point3d> { dedup[0] };
            for (int i = 1; i < dedup.Count - 1; i++)
            {
                Vector3d v1 = (dedup[i] - clean[clean.Count - 1]).GetNormal();
                Vector3d v2 = (dedup[i + 1] - dedup[i]).GetNormal();
                if (v1.DotProduct(v2) > 0.9995)
                    continue;
                clean.Add(dedup[i]);
            }
            clean.Add(dedup[dedup.Count - 1]);
            return clean;
        }

        private static List<Point3d> CleanPathVertices(List<Point3d> pts)
        {
            if (pts.Count <= 2) return pts;
            var clean = new List<Point3d> { pts[0] };
            for (int i = 1; i < pts.Count - 1; i++)
            {
                if (pts[i].DistanceTo(clean[clean.Count - 1]) >= 400.0 &&
                    pts[i].DistanceTo(pts[pts.Count - 1]) >= 400.0)
                {
                    clean.Add(pts[i]);
                }
            }
            clean.Add(pts[pts.Count - 1]);
            return clean;
        }

        public static List<Point3d> BuildDuctCenterlinePath(
            List<Point2d> spacePoly,
            Point3d startPt,
            Point3d endPt,
            double wallOffsetMm,
            AutoDuctPathMode pathMode)
        {
            if (pathMode == AutoDuctPathMode.DirectOrthogonal)
            {
                var direct = new List<Point3d> { startPt };
                if (Math.Abs(endPt.X - startPt.X) > 350.0 && Math.Abs(endPt.Y - startPt.Y) > 350.0)
                {
                    Point3d elbowA = new Point3d(endPt.X, startPt.Y, 0.0);
                    Point3d elbowB = new Point3d(startPt.X, endPt.Y, 0.0);
                    bool aIn = SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(elbowA.X, elbowA.Y), spacePoly);
                    direct.Add(aIn ? elbowA : elbowB);
                }
                direct.Add(endPt);
                return direct;
            }

            var offPoly = BuildInwardOffsetPolygon(spacePoly, wallOffsetMm);
            Point2d s2 = new Point2d(startPt.X, startPt.Y);
            Point2d e2 = new Point2d(endPt.X, endPt.Y);

            var fwd = TraceForward(offPoly, s2, e2);
            var revPoly = new List<Point2d>(offPoly);
            revPoly.Reverse();
            var bwd = TraceForward(revPoly, s2, e2);

            double lenFwd = ComputePathLen(fwd);
            double lenBwd = ComputePathLen(bwd);

            if (pathMode == AutoDuctPathMode.ShortPerimeter)
                return lenFwd <= lenBwd ? fwd : bwd;
            else
                return lenFwd >= lenBwd ? fwd : bwd;
        }

        private static double ComputePathLen(List<Point3d> pts)
        {
            double total = 0.0;
            for (int i = 1; i < pts.Count; i++)
                total += pts[i - 1].DistanceTo(pts[i]);
            return total;
        }

        public static void SizeRectangularDuct(
            double cfm,
            double maxVelMs,
            double maxWidthMm,
            double maxHeightMm,
            double maxAspectRatio,
            out double widthMm,
            out double heightMm,
            out double actualVelMs,
            out double frictionPaPerM)
        {
            double qM3s = Math.Max(0.05, cfm * 0.000471947);
            double reqAreaM2 = qM3s / Math.Max(1.0, maxVelMs);

            double safeAspect = Math.Max(1.5, Math.Min(5.0, maxAspectRatio));
            double effMaxW = Math.Max(300.0, Math.Min(maxWidthMm, maxHeightMm * safeAspect));

            double hMm = Math.Min(maxHeightMm, Math.Max(200.0, Math.Ceiling((Math.Sqrt(reqAreaM2 / 2.0) * 1000.0) / 50.0) * 50.0));
            double wMm = Math.Max(200.0, Math.Ceiling(((reqAreaM2 / (hMm / 1000.0)) * 1000.0) / 50.0) * 50.0);

            while ((wMm > hMm * safeAspect || wMm > effMaxW) && hMm < maxHeightMm)
            {
                hMm = Math.Min(maxHeightMm, hMm + 50.0);
                wMm = Math.Max(200.0, Math.Ceiling(((reqAreaM2 / (hMm / 1000.0)) * 1000.0) / 50.0) * 50.0);
            }

            wMm = Math.Min(effMaxW, wMm);

            if (wMm < hMm)
            {
                double tmp = wMm;
                wMm = hMm;
                hMm = tmp;
            }

            widthMm = wMm;
            heightMm = hMm;

            double a = wMm / 1000.0;
            double b = hMm / 1000.0;
            actualVelMs = qM3s / (a * b);

            double de = 1.30 * Math.Pow(a * b, 0.625) / Math.Pow(a + b, 0.25);
            double re = Math.Max(4000.0, (actualVelMs * de) / 1.5e-5);
            double eps = 0.00009;
            double logTerm = Math.Log10((eps / (3.7 * de)) + (5.74 / Math.Pow(re, 0.9)));
            double f = 0.25 / (logTerm * logTerm);
            frictionPaPerM = f * (1.0 / de) * (0.5 * 1.2 * actualVelMs * actualVelMs);
        }

        public static void SizeGrille(
            double cfmPerGrille,
            double ductHeightMm,
            AutoDuctSystemMode mode,
            double manualGrilleWMm,
            double manualGrilleHMm,
            out double grilleW,
            out double grilleH,
            out double faceVelMs)
        {
            double targetVel = mode == AutoDuctSystemMode.SmokeExtract ? 3.5 : 2.2;
            double freeAreaRatio = 0.72;
            double qM3s = Math.Max(0.02, cfmPerGrille * 0.000471947);
            double grossAreaM2 = qM3s / (targetVel * freeAreaRatio);

            double maxH = Math.Max(150.0, Math.Min(ductHeightMm - 50.0, 600.0));
            double autoH = Math.Min(maxH, Math.Max(150.0, Math.Ceiling((Math.Sqrt(grossAreaM2 * 0.5) * 1000.0) / 50.0) * 50.0));
            grilleH = manualGrilleHMm >= 50.0 ? manualGrilleHMm : autoH;

            double autoW = Math.Max(200.0, Math.Ceiling(((grossAreaM2 / (grilleH / 1000.0)) * 1000.0) / 50.0) * 50.0);
            grilleW = manualGrilleWMm >= 50.0 ? manualGrilleWMm : autoW;

            double actualGrossM2 = Math.Max(1e-5, (grilleW / 1000.0) * (grilleH / 1000.0));
            faceVelMs = qM3s / (actualGrossM2 * freeAreaRatio);
        }

        public static string GetFanPrefix(AutoDuctSystemMode mode)
        {
            if (mode == AutoDuctSystemMode.SmokeExtract) return "SEF";
            if (mode == AutoDuctSystemMode.FreshAir) return "FAHU";
            return "PF";
        }

        /// <summary>
        /// حساب التصميم الهيدروليكي والـ ESP لمروحة واحدة بناءً على مساحتها المخصصة ونقطتي البداية والنهاية
        /// </summary>
        private static void ProjectPtToSeg2d(
            Point3d pt, Point3d a, Point3d b, out double tClamped, out Point3d proj, out double dist)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lsq = dx * dx + dy * dy;
            if (lsq < 1e-6)
            {
                tClamped = 0.0;
                proj = a;
                dist = pt.DistanceTo(a);
                return;
            }
            double t = ((pt.X - a.X) * dx + (pt.Y - a.Y) * dy) / lsq;
            tClamped = Math.Max(0.0, Math.Min(1.0, t));
            proj = new Point3d(a.X + tClamped * dx, a.Y + tClamped * dy, 0.0);
            dist = pt.DistanceTo(proj);
        }

        private static bool TrySegProperIntersect2d(Point3d a, Point3d b, Point3d c, Point3d d, out Point3d hit)
        {
            hit = Point3d.Origin;
            double d1x = b.X - a.X, d1y = b.Y - a.Y;
            double d2x = d.X - c.X, d2y = d.Y - c.Y;
            double denom = d1x * d2y - d1y * d2x;
            if (Math.Abs(denom) < 1e-5) return false;
            double rx = c.X - a.X, ry = c.Y - a.Y;
            double t = (rx * d2y - ry * d2x) / denom;
            double u = (rx * d1y - ry * d1x) / denom;
            if (t > 0.004 && t < 0.996 && u > 0.004 && u < 0.996)
            {
                hit = new Point3d(a.X + t * d1x, a.Y + t * d1y, 0.0);
                return true;
            }
            return false;
        }

        /// <summary>
        /// يحوّل أي Polyline "رايح جاي" أو عدة Polylines متقاطعة (1 بداية + 2 أو أكثر نهايات) إلى شجرة صاج نظيفة خالية 100% من أي تراكب أو تكرار!
        /// </summary>
        public static List<AutoDuctTreeBranchPlan> BuildBranchingDuctTree(
            List<List<Point3d>> rawPolylines,
            Point3d? rootHint,
            out Point3d resolvedRootPt,
            out List<Point3d> leafEndPts,
            double snapTolMm = 180.0)
        {
            resolvedRootPt = Point3d.Origin;
            var localLeafEnds = new List<Point3d>();
            leafEndPts = localLeafEnds;
            var branches = new List<AutoDuctTreeBranchPlan>();
            if (rawPolylines == null || rawPolylines.Count == 0) return branches;

            // 1) جمع كل الأضلاع الأولية
            var rawSegs = new List<(Point3d A, Point3d B)>();
            foreach (var pl in rawPolylines)
            {
                if (pl == null || pl.Count < 2) continue;
                for (int i = 0; i < pl.Count - 1; i++)
                {
                    Point3d pa = new Point3d(pl[i].X, pl[i].Y, 0.0);
                    Point3d pb = new Point3d(pl[i + 1].X, pl[i + 1].Y, 0.0);
                    if (pa.DistanceTo(pb) >= 40.0)
                        rawSegs.Add((pa, pb));
                }
            }
            if (rawSegs.Count == 0) return branches;

            var allEndpoints = new List<Point3d>(rawSegs.Count * 2);
            foreach (var seg0 in rawSegs)
            {
                allEndpoints.Add(seg0.A);
                allEndpoints.Add(seg0.B);
            }

            // 2) تقسيم كل ضلع عند أي نقطة T-Junction أو تقاطع Cross أو نقطة ارتداد رايح-جاي
            var elemSegs = new List<(Point3d A, Point3d B)>();
            for (int i = 0; i < rawSegs.Count; i++)
            {
                Point3d a = rawSegs[i].A, b = rawSegs[i].B;
                double len = a.DistanceTo(b);
                var splits = new List<double> { 0.0, 1.0 };

                foreach (var ep in allEndpoints)
                {
                    ProjectPtToSeg2d(ep, a, b, out double tc, out _, out double d);
                    if (d <= snapTolMm && tc * len > snapTolMm * 0.55 && (1.0 - tc) * len > snapTolMm * 0.55)
                        splits.Add(tc);
                }

                for (int j = 0; j < rawSegs.Count; j++)
                {
                    if (i == j) continue;
                    if (TrySegProperIntersect2d(a, b, rawSegs[j].A, rawSegs[j].B, out Point3d hit))
                    {
                        ProjectPtToSeg2d(hit, a, b, out double tc, out _, out _);
                        if (tc * len > 40.0 && (1.0 - tc) * len > 40.0)
                            splits.Add(tc);
                    }
                }

                splits.Sort();
                var uniqT = new List<double> { splits[0] };
                for (int k = 1; k < splits.Count; k++)
                {
                    if ((splits[k] - uniqT[uniqT.Count - 1]) * len > 40.0)
                        uniqT.Add(splits[k]);
                }
                if (uniqT[uniqT.Count - 1] < 1.0) uniqT[uniqT.Count - 1] = 1.0;

                for (int k = 0; k < uniqT.Count - 1; k++)
                {
                    double t0 = uniqT[k], t1 = uniqT[k + 1];
                    Point3d p0 = new Point3d(a.X + t0 * (b.X - a.X), a.Y + t0 * (b.Y - a.Y), 0.0);
                    Point3d p1 = new Point3d(a.X + t1 * (b.X - a.X), a.Y + t1 * (b.Y - a.Y), 0.0);
                    if (p0.DistanceTo(p1) >= 40.0)
                        elemSegs.Add((p0, p1));
                }
            }
            if (elemSegs.Count == 0) return branches;

            // 3) لحام العقد المتقاربة وحذف الأضلاع المكررة (يلغي تماماً أي خط رايح جاي فوق نفسه!)
            var nodes = new List<Point3d>();
            int GetOrAddNode(Point3d ptIn)
            {
                int bestIdx = -1;
                double bestD = snapTolMm;
                for (int ni = 0; ni < nodes.Count; ni++)
                {
                    double d = ptIn.DistanceTo(nodes[ni]);
                    if (d <= bestD) { bestD = d; bestIdx = ni; }
                }
                if (bestIdx >= 0) return bestIdx;
                nodes.Add(ptIn);
                return nodes.Count - 1;
            }

            var adj = new Dictionary<int, List<int>>();
            var edgeKeys = new HashSet<long>();
            foreach (var es in elemSegs)
            {
                int u = GetOrAddNode(es.A);
                int v = GetOrAddNode(es.B);
                if (u == v) continue;
                int lo = Math.Min(u, v), hi = Math.Max(u, v);
                long key = ((long)lo << 20) | (long)hi;
                if (!edgeKeys.Add(key)) continue;

                if (!adj.ContainsKey(u)) adj[u] = new List<int>();
                if (!adj.ContainsKey(v)) adj[v] = new List<int>();
                adj[u].Add(v);
                adj[v].Add(u);
            }
            if (adj.Count == 0) return branches;

            // 4) تحديد عقدة بداية المروحة (Root)
            Point3d hint = rootHint.HasValue ? rootHint.Value : rawSegs[0].A;
            var leaves = adj.Where(kv => kv.Value.Count == 1).Select(kv => kv.Key).ToList();

            int rootNode = adj.Keys.OrderBy(nid => nodes[nid].DistanceTo(hint)).First();
            if (leaves.Count > 0)
            {
                int nearLeaf = leaves.OrderBy(nid => nodes[nid].DistanceTo(hint)).First();
                if (nodes[nearLeaf].DistanceTo(hint) <= nodes[rootNode].DistanceTo(hint) + 600.0)
                    rootNode = nearLeaf;
            }
            resolvedRootPt = nodes[rootNode];

            // 5) بناء شجرة موجّهة (BFS) من بداية المروحة نحو كل النهايات
            var visited = new HashSet<int> { rootNode };
            var childMap = new Dictionary<int, List<int>>();
            foreach (int nid in adj.Keys) childMap[nid] = new List<int>();

            var queue = new Queue<int>();
            queue.Enqueue(rootNode);
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                foreach (int v in adj[u])
                {
                    if (visited.Add(v))
                    {
                        childMap[u].Add(v);
                        queue.Enqueue(v);
                    }
                }
            }

            // 6) تجميع كل سلسلة بدون تفرّع (Degree == 2) في AutoDuctTreeBranchPlan واحد
            int TraceBranch(int startU, int firstV, int parentBrId, Vector3d parentEndDir, bool hasParentDir)
            {
                var pts = new List<Point3d> { nodes[startU] };
                int cur = firstV;
                while (true)
                {
                    pts.Add(nodes[cur]);
                    var chList = childMap[cur];
                    if (chList.Count == 1)
                        cur = chList[0];
                    else
                        break;
                }

                var cleanPts = CleanCustomPolylineVertices(pts);
                double brLen = ComputePathLen(cleanPts);

                bool isStraight = false;
                if (hasParentDir && cleanPts.Count >= 2)
                {
                    Vector3d brStartDir = (cleanPts[1] - cleanPts[0]).GetNormal();
                    if (brStartDir.DotProduct(parentEndDir) > 0.85)
                        isStraight = true;
                }

                int brId = branches.Count;
                var br = new AutoDuctTreeBranchPlan
                {
                    BranchId = brId,
                    ParentBranchId = parentBrId,
                    Vertices = cleanPts,
                    LengthMm = brLen,
                    IsStraightContinuation = isStraight
                };
                branches.Add(br);

                Vector3d endDir = cleanPts.Count >= 2
                    ? (cleanPts[cleanPts.Count - 1] - cleanPts[cleanPts.Count - 2]).GetNormal()
                    : Vector3d.XAxis;

                if (childMap[cur].Count == 0)
                {
                    localLeafEnds.Add(nodes[cur]);
                }
                else
                {
                    foreach (int nxt in childMap[cur])
                    {
                        int cid = TraceBranch(cur, nxt, brId, endDir, hasParentDir: true);
                        br.ChildBranchIds.Add(cid);
                    }
                }

                return brId;
            }

            foreach (int firstV in childMap[rootNode])
            {
                TraceBranch(rootNode, firstV, -1, Vector3d.XAxis, hasParentDir: false);
            }

            return branches;
        }

        private static List<AutoDuctRunSegment> BuildSegmentsAlongBranchPath(
            List<Point3d> rawPath,
            double startCfm,
            double endFloorCfm,
            int branchGrilleCount,
            double cfmPerGrille,
            bool endsAtJunction,
            double maxVelMs,
            double maxDuctWidthMm,
            double maxDuctHeightMm,
            double safeAspect,
            double reducerOffsetFromGrilleMm,
            out int elbows,
            out int transitions,
            out double straightLossPa,
            out double avgVel)
        {
            elbows = 0;
            transitions = 0;
            straightLossPa = 0.0;
            avgVel = maxVelMs * 0.8;

            var segments = new List<AutoDuctRunSegment>();
            if (rawPath == null || rawPath.Count < 2) return segments;

            double totalLenMm = ComputePathLen(rawPath);
            if (totalLenMm < 50.0) return segments;

            var cumVerts = new List<double> { 0.0 };
            var cornerDists = new List<double>();
            for (int i = 1; i < rawPath.Count; i++)
            {
                cumVerts.Add(cumVerts[i - 1] + rawPath[i - 1].DistanceTo(rawPath[i]));
                if (i < rawPath.Count - 1)
                    cornerDists.Add(cumVerts[i]);
            }

            double safeRedOff = Math.Max(100.0, reducerOffsetFromGrilleMm);
            var grilleDistances = new List<double>();

            if (branchGrilleCount > 0)
            {
                // إذا كان الفرع ينتهي عند نقطة تفرّع T-Junction نترك مسافة أمان قبل التفرّع حتى لا تتصادم الجريلة مع مسلوب الـ Take-Off
                double junctionGuard = endsAtJunction ? Math.Min(totalLenMm * 0.30, 1250.0) : 0.0;
                double usableEnd = Math.Max(totalLenMm * 0.50, totalLenMm - junctionGuard);

                if (branchGrilleCount == 1)
                {
                    grilleDistances.Add(endsAtJunction ? (usableEnd * 0.65) : totalLenMm);
                }
                else
                {
                    double firstD = Math.Min(usableEnd * 0.25, Math.Max(1100.0, usableEnd * 0.14));
                    double lastD = usableEnd;
                    if (lastD <= firstD + 300.0) firstD = usableEnd * 0.15;
                    double stepD = (lastD - firstD) / (branchGrilleCount - 1);

                    for (int g = 0; g < branchGrilleCount; g++)
                    {
                        double gd = (!endsAtJunction && g == branchGrilleCount - 1) ? totalLenMm : (firstD + g * stepD);
                        if (g < branchGrilleCount - 1 || endsAtJunction)
                        {
                            foreach (double cd in cornerDists)
                            {
                                double diff = gd - cd;
                                if (Math.Abs(diff) < 350.0)
                                    gd = diff < 0.0 ? Math.Max(firstD * 0.5, cd - 380.0) : Math.Min(usableEnd - 250.0, cd + 380.0);
                            }
                        }
                        grilleDistances.Add(gd);
                    }
                }
            }

            var milestones = new List<(double Dist, Point3d Pt, bool IsGrille, bool IsCorner)>();
            milestones.Add((0.0, rawPath[0], false, false));

            for (int i = 1; i < rawPath.Count - 1; i++)
                milestones.Add((cumVerts[i], rawPath[i], false, true));

            foreach (double gd in grilleDistances)
            {
                Point3d gp = SamplePointAlongPath(rawPath, cumVerts, gd);
                milestones.Add((gd, gp, true, false));
            }
            milestones.Add((totalLenMm, rawPath[rawPath.Count - 1], false, false));

            milestones = milestones.OrderBy(ms0 => ms0.Dist).ToList();
            var merged = new List<(double Dist, Point3d Pt, bool IsGrille, bool IsCorner)>();
            foreach (var ms in milestones)
            {
                if (merged.Count == 0)
                {
                    merged.Add(ms);
                    continue;
                }
                var last = merged[merged.Count - 1];
                double minMergeDist = Math.Min(260.0, totalLenMm / Math.Max(4.0, Math.Max(1, branchGrilleCount) * 4.0));
                bool bothGrilles = last.IsGrille && ms.IsGrille;
                if (!bothGrilles && ms.Dist - last.Dist < minMergeDist && merged.Count > 1)
                {
                    merged[merged.Count - 1] = (
                        last.IsCorner ? last.Dist : ms.Dist,
                        last.IsCorner ? last.Pt : ms.Pt,
                        last.IsGrille || ms.IsGrille,
                        last.IsCorner || ms.IsCorner);
                }
                else
                {
                    merged.Add(ms);
                }
            }

            double remainingCfm = Math.Max(endFloorCfm, startCfm);
            double prevW = 0.0, prevH = 0.0;
            double sumVel = 0.0;

            for (int i = 0; i < merged.Count - 1; i++)
            {
                Point3d pA = merged[i].Pt;
                Point3d pB = merged[i + 1].Pt;
                double segLenMm = pA.DistanceTo(pB);
                if (segLenMm < 40.0) continue;

                double segCfm = Math.Max(Math.Max(cfmPerGrille, endFloorCfm), remainingCfm);
                SizeRectangularDuct(
                    segCfm, maxVelMs, maxDuctWidthMm, maxDuctHeightMm, safeAspect,
                    out double wMm, out double hMm, out double velMs, out double dpPerM);

                if (prevW > 0.0)
                {
                    double diffW = Math.Abs(prevW - wMm);
                    double diffH = Math.Abs(prevH - hMm);
                    double neededTrans = Math.Max(300.0, Math.Max(diffW, diffH) * 1.5);
                    if ((diffW < 50.0 && diffH < 50.0) || segLenMm < neededTrans + Math.Min(250.0, safeRedOff))
                    {
                        wMm = prevW;
                        hMm = prevH;
                        double qM3s = segCfm * 0.000471947;
                        velMs = qM3s / ((wMm / 1000.0) * (hMm / 1000.0));
                    }
                    else
                    {
                        transitions++;
                    }
                }

                if (merged[i].IsCorner)
                    elbows++;

                double segLenM = segLenMm / 1000.0;
                double segLoss = segLenM * dpPerM;
                straightLossPa += segLoss;
                sumVel += velMs;

                bool hasGrille = merged[i + 1].IsGrille;
                segments.Add(new AutoDuctRunSegment
                {
                    StartPt = pA,
                    EndPt = pB,
                    LengthM = segLenM,
                    AirflowCfm = segCfm,
                    WidthMm = wMm,
                    HeightMm = hMm,
                    VelocityMs = velMs,
                    FrictionPaPerM = dpPerM,
                    StraightLossPa = segLoss,
                    HasGrilleAtEnd = hasGrille,
                    GrilleCfm = hasGrille ? cfmPerGrille : 0.0
                });

                if (hasGrille)
                    remainingCfm = Math.Max(Math.Max(cfmPerGrille, endFloorCfm), remainingCfm - cfmPerGrille);

                prevW = wMm;
                prevH = hMm;
            }

            if (segments.Count > 0)
                avgVel = sumVel / segments.Count;

            return segments;
        }

        public static AutoDuctDesignResult ComputeSingleFanDesign(
            List<Point2d> spacePoly,
            AutoFanUnitState fanState,
            double totalSpaceAreaM2,
            AutoDuctSystemMode mode,
            AutoDuctPathMode pathMode,
            double ceilingHeightM,
            double ach,
            double manualTotalSpaceCfm,
            GrilleSizingMode grilleMode,
            int manualGrilleCount,
            double targetCfmPerGrille,
            double maxVelMs,
            double maxDuctWidthMm,
            double maxDuctHeightMm,
            double maxAspectRatio,
            double wallOffsetMm,
            double safetyPercent,
            double manualGrilleWMm = 0.0,
            double manualGrilleHMm = 0.0,
            double reducerOffsetFromGrilleMm = 250.0)
        {
            SprinklerPolygonCalculator.GetBounds(spacePoly, out double minX, out double minY, out double maxX, out double maxY);
            double boxWM = (maxX - minX) / 1000.0;
            double boxHM = (maxY - minY) / 1000.0;

            double fanAreaM2 = Math.Max(1.0, fanState.AssignedAreaM2);
            double areaRatio = totalSpaceAreaM2 > 1.0 ? (fanAreaM2 / totalSpaceAreaM2) : 1.0;

            double runCfm;
            if (manualTotalSpaceCfm > 50.0)
            {
                runCfm = Math.Max(200.0, manualTotalSpaceCfm * areaRatio);
            }
            else
            {
                runCfm = Math.Max(200.0, (fanAreaM2 * ceilingHeightM * ach / 3600.0) * 2118.88);
            }

            // عدد الجريلات المرن: إما العدد المختار يدوياً للمروحة أو العدد العام (بدون حد أقصى 30) أو تلقائي حسب الـ CFM
            int grilleCount;
            if (fanState.CustomGrilleCount > 0)
            {
                grilleCount = fanState.CustomGrilleCount;
            }
            else if (grilleMode == GrilleSizingMode.ManualCount && manualGrilleCount > 0)
            {
                grilleCount = manualGrilleCount;
            }
            else
            {
                grilleCount = Math.Max(1, (int)Math.Round(runCfm / Math.Max(50.0, targetCfmPerGrille)));
            }
            grilleCount = Math.Max(1, Math.Min(500, grilleCount));
            double actualCfmPerGrille = runCfm / grilleCount;

            List<Point3d> rawPath;
            bool isEstimated = !fanState.HasPath && !fanState.HasCustomPolyline;
            if (fanState.HasCustomPolyline)
            {
                // فحص ما إذا كان المسار المختار متفرعاً (رايح جاي أو 1 بداية و 2+ نهايات) عبر محرك الشجرة الموحد
                var rawPolyList = (fanState.CustomRawPolylines != null && fanState.CustomRawPolylines.Count > 0)
                    ? fanState.CustomRawPolylines
                    : new List<List<Point3d>> { fanState.CustomPathVertices };

                Point3d? hintPt = fanState.HasCustomRootHint ? (Point3d?)fanState.CustomRootHintPt : (fanState.CustomPathVertices.Count > 0 ? (Point3d?)fanState.CustomPathVertices[0] : null);
                var treeBranches = BuildBranchingDuctTree(rawPolyList, hintPt, out _, out _);

                if (treeBranches.Count > 1)
                {
                    return ComputeBranchingTreeFanDesign(
                        spacePoly, fanState, totalSpaceAreaM2, mode, ceilingHeightM, ach,
                        runCfm, grilleCount, actualCfmPerGrille, treeBranches,
                        maxVelMs, maxDuctWidthMm, maxDuctHeightMm, maxAspectRatio,
                        safetyPercent, manualGrilleWMm, manualGrilleHMm, reducerOffsetFromGrilleMm);
                }

                // مسار Polyline فردي (بدون تفرعات أو بعد تنظيف أي ارتداد مكرر)
                rawPath = treeBranches.Count == 1
                    ? treeBranches[0].Vertices
                    : CleanCustomPolylineVertices(new List<Point3d>(fanState.CustomPathVertices));
                if (ComputePathLen(rawPath) < 400.0)
                    rawPath = new List<Point3d> { fanState.StartPt, fanState.StartPt + new Vector3d(4000.0, 0, 0) };
            }
            else if (fanState.HasPath)
            {
                var effMode = pathMode == AutoDuctPathMode.CustomPolyline ? AutoDuctPathMode.DirectOrthogonal : pathMode;
                rawPath = BuildDuctCenterlinePath(spacePoly, fanState.StartPt, fanState.EndPt, wallOffsetMm, effMode);
                if (ComputePathLen(rawPath) < 800.0)
                    rawPath = new List<Point3d> { fanState.StartPt, fanState.StartPt + new Vector3d(4000.0, 0, 0) };
            }
            else
            {
                // مسار تقديري أولي لحساب ESP معاينة قبل تحديد المسار
                double estLenMm = Math.Max(6000.0, Math.Sqrt(fanAreaM2) * 1150.0);
                rawPath = new List<Point3d>
                {
                    new Point3d(minX, minY, 0.0),
                    new Point3d(minX + estLenMm * 0.65, minY, 0.0),
                    new Point3d(minX + estLenMm * 0.65, minY + estLenMm * 0.35, 0.0)
                };
            }

            double totalLenMm = ComputePathLen(rawPath);

            var cumVerts = new List<double> { 0.0 };
            var cornerDists = new List<double>();
            for (int i = 1; i < rawPath.Count; i++)
            {
                cumVerts.Add(cumVerts[i - 1] + rawPath[i - 1].DistanceTo(rawPath[i]));
                if (i < rawPath.Count - 1)
                    cornerDists.Add(cumVerts[i]);
            }

            // توزيع الجريلات بانتظام على طول المسار بحيث تنتهي آخر جريلة قبل الغطاء النهائي بـ 25 سم (reducerOffsetFromGrilleMm)
            double safeRedOff = Math.Max(100.0, reducerOffsetFromGrilleMm);
            var grilleDistances = new List<double>();
            if (grilleCount == 1)
            {
                grilleDistances.Add(totalLenMm);
            }
            else
            {
                double firstD = Math.Min(totalLenMm * 0.22, Math.Max(1100.0, totalLenMm * 0.12));
                double lastD = totalLenMm;
                if (lastD <= firstD + 300.0) firstD = totalLenMm * 0.15;
                double stepD = (lastD - firstD) / (grilleCount - 1);
                for (int g = 0; g < grilleCount; g++)
                {
                    double gd = (g == grilleCount - 1) ? totalLenMm : (firstD + g * stepD);
                    // إبعاد أي جريلة وسطية تقع داخل منطقة الكوع مباشرة إلى الضلع المستقيم المجاور
                    if (g < grilleCount - 1)
                    {
                        foreach (double cd in cornerDists)
                        {
                            double diff = gd - cd;
                            if (Math.Abs(diff) < 350.0)
                                gd = diff < 0.0 ? Math.Max(firstD * 0.5, cd - 380.0) : Math.Min(totalLenMm - 250.0, cd + 380.0);
                        }
                    }
                    grilleDistances.Add(gd);
                }
            }

            var milestones = new List<(double Dist, Point3d Pt, bool IsGrille, bool IsCorner)>();
            milestones.Add((0.0, rawPath[0], false, false));

            for (int i = 1; i < rawPath.Count - 1; i++)
                milestones.Add((cumVerts[i], rawPath[i], false, true));

            foreach (double gd in grilleDistances)
            {
                Point3d gp = SamplePointAlongPath(rawPath, cumVerts, gd);
                milestones.Add((gd, gp, true, false));
            }
            milestones.Add((totalLenMm, rawPath[rawPath.Count - 1], false, false));

            milestones = milestones.OrderBy(m => m.Dist).ToList();
            var merged = new List<(double Dist, Point3d Pt, bool IsGrille, bool IsCorner)>();
            foreach (var m in milestones)
            {
                if (merged.Count == 0)
                {
                    merged.Add(m);
                    continue;
                }
                var last = merged[merged.Count - 1];
                double minMergeDist = Math.Min(260.0, totalLenMm / Math.Max(4.0, grilleCount * 4.0));
                bool bothGrilles = last.IsGrille && m.IsGrille;
                if (!bothGrilles && m.Dist - last.Dist < minMergeDist && merged.Count > 1)
                {
                    merged[merged.Count - 1] = (
                        last.IsCorner ? last.Dist : m.Dist,
                        last.IsCorner ? last.Pt : m.Pt,
                        last.IsGrille || m.IsGrille,
                        last.IsCorner || m.IsCorner);
                }
                else
                {
                    merged.Add(m);
                }
            }

            double safeAspect = Math.Max(1.5, Math.Min(5.0, maxAspectRatio));
            var segments = new List<AutoDuctRunSegment>();
            double remainingCfm = runCfm;
            int elbows = 0;
            int transitions = 0;
            double prevW = 0.0, prevH = 0.0;
            double straightLossPa = 0.0;
            double sumVel = 0.0;

            for (int i = 0; i < merged.Count - 1; i++)
            {
                Point3d pA = merged[i].Pt;
                Point3d pB = merged[i + 1].Pt;
                double segLenMm = pA.DistanceTo(pB);
                if (segLenMm < 40.0) continue;

                double segCfm = Math.Max(actualCfmPerGrille, remainingCfm);
                SizeRectangularDuct(
                    segCfm, maxVelMs, maxDuctWidthMm, maxDuctHeightMm, safeAspect,
                    out double wMm, out double hMm, out double velMs, out double dpPerM);

                // نضيف مسلوباً (Reducer) يبعد 25 سم (250مم) بعد الجريلة متى هبط المقاس >= 50مم وكانت القطعة كافية للمسلوب
                if (prevW > 0.0)
                {
                    double diffW = Math.Abs(prevW - wMm);
                    double diffH = Math.Abs(prevH - hMm);
                    double neededTrans = Math.Max(300.0, Math.Max(diffW, diffH) * 1.5);
                    if ((diffW < 50.0 && diffH < 50.0) || segLenMm < neededTrans + Math.Min(250.0, safeRedOff))
                    {
                        wMm = prevW;
                        hMm = prevH;
                        double qM3s = segCfm * 0.000471947;
                        velMs = qM3s / ((wMm / 1000.0) * (hMm / 1000.0));
                    }
                    else
                    {
                        transitions++;
                    }
                }

                if (merged[i].IsCorner)
                    elbows++;

                double segLenM = segLenMm / 1000.0;
                double segLoss = segLenM * dpPerM;
                straightLossPa += segLoss;
                sumVel += velMs;

                bool hasGrille = merged[i + 1].IsGrille;
                segments.Add(new AutoDuctRunSegment
                {
                    StartPt = pA,
                    EndPt = pB,
                    LengthM = segLenM,
                    AirflowCfm = segCfm,
                    WidthMm = wMm,
                    HeightMm = hMm,
                    VelocityMs = velMs,
                    FrictionPaPerM = dpPerM,
                    StraightLossPa = segLoss,
                    HasGrilleAtEnd = hasGrille,
                    GrilleCfm = hasGrille ? actualCfmPerGrille : 0.0
                });

                if (hasGrille)
                    remainingCfm = Math.Max(actualCfmPerGrille, remainingCfm - actualCfmPerGrille);

                prevW = wMm;
                prevH = hMm;
            }

            double avgVel = segments.Count > 0 ? (sumVel / segments.Count) : maxVelMs * 0.8;
            double mainW = segments.Count > 0 ? segments[0].WidthMm : 400.0;
            double mainH = segments.Count > 0 ? segments[0].HeightMm : 300.0;
            double mainV = segments.Count > 0 ? segments[0].VelocityMs : avgVel;

            double dynPress = 0.5 * 1.2 * avgVel * avgVel;
            double elbowLoss = elbows * 0.25 * dynPress;
            double transLoss = transitions * 0.15 * dynPress;
            // FSD/Damper (25) + VCD (15) + Grille (35/25) + Louver (45) + Canvas (10)
            double accLoss = (mode == AutoDuctSystemMode.SmokeExtract) ? 130.0 : 115.0;
            double subEsp = straightLossPa + elbowLoss + transLoss + accLoss;
            double totalEsp = subEsp * (1.0 + Math.Max(0.0, safetyPercent) / 100.0);

            SizeGrille(actualCfmPerGrille, mainH, mode, manualGrilleWMm, manualGrilleHMm, out double gw, out double gh, out double gVel);

            int placedGrilles = segments.Count(s => s.HasGrilleAtEnd);
            if (placedGrilles == 0) placedGrilles = grilleCount;

            var res = new AutoDuctDesignResult
            {
                FanNumber = fanState.FanNumber,
                FanTag = $"{GetFanPrefix(mode)}-{fanState.FanNumber:00}",
                SystemMode = mode,
                IsEstimatedPath = isEstimated,
                TotalSpaceAreaM2 = totalSpaceAreaM2,
                AssignedAreaM2 = fanAreaM2,
                BoxWidthM = boxWM,
                BoxHeightM = boxHM,
                CeilingHeightM = ceilingHeightM,
                Ach = ach,
                RunCfm = runCfm,
                GrilleCount = placedGrilles,
                CfmPerGrille = runCfm / Math.Max(1, placedGrilles),
                GrilleType = mode == AutoDuctSystemMode.SmokeExtract ? SideGrilleType.SMG : SideGrilleType.SAG,
                GrilleWidthMm = gw,
                GrilleHeightMm = gh,
                GrilleFaceVelMs = gVel,
                PolylineVertices = rawPath,
                Segments = segments,
                TotalDuctLengthM = totalLenMm / 1000.0,
                ElbowCount = elbows,
                TransitionCount = transitions,
                MainWidthMm = mainW,
                MainHeightMm = mainH,
                MainVelMs = mainV,
                StraightFrictionPa = straightLossPa,
                ElbowLossPa = elbowLoss,
                TransitionLossPa = transLoss,
                AccessoriesLossPa = accLoss,
                SafetyPercent = safetyPercent,
                TotalEspPa = totalEsp
            };

            if (mainV > maxVelMs + 0.8)
            {
                res.Warnings.Add($"High Vel ({mainV:0.0} m/s > {maxVelMs:0.0} m/s) — increase Fan Count or Max Duct Size.");
            }

            return res;
        }

        /// <summary>
        /// محرك التصميم الهيدروليكي الشجري لمسار مروحة متعدد الفروع (رايح جاي أو 1 بداية + 2 أو أكثر نهايات):
        /// يوزّع الجريلات على الفروع بنسبة أطوالها، يجمع الـ CFM من الأسفل للأعلى، ويحسب الـ ESP على المسار الحرج (Index Run)!
        /// </summary>
        private static AutoDuctDesignResult ComputeBranchingTreeFanDesign(
            List<Point2d> spacePoly,
            AutoFanUnitState fanState,
            double totalSpaceAreaM2,
            AutoDuctSystemMode mode,
            double ceilingHeightM,
            double ach,
            double runCfm,
            int totalGrilleCount,
            double cfmPerGrille,
            List<AutoDuctTreeBranchPlan> branches,
            double maxVelMs,
            double maxDuctWidthMm,
            double maxDuctHeightMm,
            double maxAspectRatio,
            double safetyPercent,
            double manualGrilleWMm,
            double manualGrilleHMm,
            double reducerOffsetFromGrilleMm)
        {
            SprinklerPolygonCalculator.GetBounds(spacePoly, out double minX, out double minY, out double maxX, out double maxY);
            double boxWM = (maxX - minX) / 1000.0;
            double boxHM = (maxY - minY) / 1000.0;
            double safeAspect = Math.Max(1.5, Math.Min(5.0, maxAspectRatio));

            // 1) توزيع إجمالي عدد الجريلات على الفروع بنسبة أطوالها (مع ضمان جريلة واحدة على الأقل لكل فرع نهائي)
            var eligible = new List<AutoDuctTreeBranchPlan>();
            foreach (var br in branches)
            {
                bool isLeaf = br.ChildBranchIds.Count == 0;
                // الفرع الداخلي الرئيسي (الجذع) يأخذ جريلات فقط إذا كان طوله كافياً (>= 2.2م)، وإلا تُوزع الجريلات على الأذرع
                if (isLeaf || br.LengthMm >= 2200.0)
                    eligible.Add(br);
            }
            if (eligible.Count == 0) eligible.AddRange(branches);

            int remGrilles = totalGrilleCount;
            var leafBranches = eligible.Where(eb0 => eb0.ChildBranchIds.Count == 0).ToList();
            if (remGrilles >= leafBranches.Count)
            {
                foreach (var lb in leafBranches)
                {
                    lb.AssignedGrilleCount = 1;
                    remGrilles--;
                }
            }

            if (remGrilles > 0)
            {
                double sumEligibleLen = Math.Max(1.0, eligible.Sum(eb0 => eb0.LengthMm));
                var remainders = new List<(AutoDuctTreeBranchPlan Br, double Frac)>();
                int distributed = 0;

                foreach (var eb in eligible)
                {
                    double exact = remGrilles * (eb.LengthMm / sumEligibleLen);
                    int whole = (int)Math.Floor(exact);
                    eb.AssignedGrilleCount += whole;
                    distributed += whole;
                    remainders.Add((eb, exact - whole));
                }

                int leftOver = remGrilles - distributed;
                foreach (var item in remainders.OrderByDescending(rm0 => rm0.Frac))
                {
                    if (leftOver <= 0) break;
                    item.Br.AssignedGrilleCount++;
                    leftOver--;
                }
            }

            // 2) حساب التدفق التراكمي (CFM) من الفروع النهائية صعوداً إلى الجذع الرئيسي (Post-Order)
            double ComputeSubtreeCfm(int brIdx)
            {
                var br = branches[brIdx];
                double downCfm = 0.0;
                foreach (int cid in br.ChildBranchIds)
                    downCfm += ComputeSubtreeCfm(cid);

                br.DownstreamChildCfm = downCfm;
                br.InitialCfm = downCfm + (br.AssignedGrilleCount * cfmPerGrille);
                return br.InitialCfm;
            }

            foreach (var rootBr in branches.Where(b0 => b0.ParentBranchId < 0))
                ComputeSubtreeCfm(rootBr.BranchId);

            // 3) بناء مقاطع الصاج ومقاساته لكل فرع
            var allSegments = new List<AutoDuctRunSegment>();
            double totalUniqueLenMm = 0.0;
            int totalElbows = 0;
            int totalTrans = 0;

            foreach (var br in branches)
            {
                totalUniqueLenMm += br.LengthMm;
                bool endsAtJunc = br.ChildBranchIds.Count > 0;
                double endFloor = endsAtJunc ? Math.Max(cfmPerGrille, br.DownstreamChildCfm) : cfmPerGrille;

                var segs = BuildSegmentsAlongBranchPath(
                    br.Vertices, br.InitialCfm, endFloor, br.AssignedGrilleCount, cfmPerGrille,
                    endsAtJunc, maxVelMs, maxDuctWidthMm, maxDuctHeightMm, safeAspect, reducerOffsetFromGrilleMm,
                    out int brElb, out int brTr, out double brLoss, out _);

                br.Segments = segs;
                br.ElbowCount = brElb;
                br.TransitionCount = brTr;
                br.StraightLossPa = brLoss;

                if (segs.Count > 0)
                {
                    br.StartWidthMm = segs[0].WidthMm;
                    br.StartHeightMm = segs[0].HeightMm;
                    br.EndWidthMm = segs[segs.Count - 1].WidthMm;
                    br.EndHeightMm = segs[segs.Count - 1].HeightMm;
                }
                else
                {
                    SizeRectangularDuct(Math.Max(200.0, br.InitialCfm), maxVelMs, maxDuctWidthMm, maxDuctHeightMm, safeAspect,
                        out double sw, out double sh, out _, out _);
                    br.StartWidthMm = sw; br.StartHeightMm = sh;
                    br.EndWidthMm = sw; br.EndHeightMm = sh;
                }

                totalElbows += brElb;
                totalTrans += brTr;
                allSegments.AddRange(segs);
            }

            // 4) حساب الـ ESP على المسار الحرج (Worst-Case Index Run من المروحة إلى أبعد فرع)
            double criticalStraightPa = 0.0;
            double criticalElbowPa = 0.0;
            double criticalTransPa = 0.0;
            double bestPathLoss = -1.0;

            void EvalCriticalPath(int brIdx, double accStraight, double accElb, double accTrans)
            {
                var br = branches[brIdx];
                double brAvgVel = br.Segments.Count > 0 ? br.Segments.Average(sg0 => sg0.VelocityMs) : maxVelMs * 0.75;
                double dyn = 0.5 * 1.2 * brAvgVel * brAvgVel;
                double curS = accStraight + br.StraightLossPa;
                // نضيف فقد مسلوب الـ Take-Off عند التفرّع الجانبي (C = 0.35)
                double teeLoss = (br.ParentBranchId >= 0 && !br.IsStraightContinuation) ? (0.35 * dyn) : 0.0;
                double curE = accElb + (br.ElbowCount * 0.25 * dyn) + teeLoss;
                double curT = accTrans + (br.TransitionCount * 0.15 * dyn);

                if (br.ChildBranchIds.Count == 0)
                {
                    double tot = curS + curE + curT;
                    if (tot > bestPathLoss)
                    {
                        bestPathLoss = tot;
                        criticalStraightPa = curS;
                        criticalElbowPa = curE;
                        criticalTransPa = curT;
                    }
                    return;
                }

                foreach (int cid in br.ChildBranchIds)
                    EvalCriticalPath(cid, curS, curE, curT);
            }

            foreach (var rootBr in branches.Where(b0 => b0.ParentBranchId < 0))
                EvalCriticalPath(rootBr.BranchId, 0.0, 0.0, 0.0);

            double mainW = branches[0].StartWidthMm;
            double mainH = branches[0].StartHeightMm;
            double mainV = allSegments.Count > 0 ? allSegments[0].VelocityMs : maxVelMs * 0.8;

            double accLoss = (mode == AutoDuctSystemMode.SmokeExtract) ? 130.0 : 115.0;
            double subEsp = criticalStraightPa + criticalElbowPa + criticalTransPa + accLoss;
            double totalEsp = subEsp * (1.0 + Math.Max(0.0, safetyPercent) / 100.0);

            SizeGrille(cfmPerGrille, mainH, mode, manualGrilleWMm, manualGrilleHMm, out double gw, out double gh, out double gVel);
            int placedGrilles = allSegments.Count(sg0 => sg0.HasGrilleAtEnd);
            if (placedGrilles == 0) placedGrilles = totalGrilleCount;

            var res = new AutoDuctDesignResult
            {
                FanNumber = fanState.FanNumber,
                FanTag = $"{GetFanPrefix(mode)}-{fanState.FanNumber:00}",
                SystemMode = mode,
                IsEstimatedPath = false,
                TotalSpaceAreaM2 = totalSpaceAreaM2,
                AssignedAreaM2 = Math.Max(1.0, fanState.AssignedAreaM2),
                BoxWidthM = boxWM,
                BoxHeightM = boxHM,
                CeilingHeightM = ceilingHeightM,
                Ach = ach,
                RunCfm = runCfm,
                GrilleCount = placedGrilles,
                CfmPerGrille = runCfm / Math.Max(1, placedGrilles),
                GrilleType = mode == AutoDuctSystemMode.SmokeExtract ? SideGrilleType.SMG : SideGrilleType.SAG,
                GrilleWidthMm = gw,
                GrilleHeightMm = gh,
                GrilleFaceVelMs = gVel,
                PolylineVertices = branches[0].Vertices,
                Segments = allSegments,
                TreeBranches = branches,
                TotalDuctLengthM = totalUniqueLenMm / 1000.0,
                ElbowCount = totalElbows,
                TransitionCount = totalTrans,
                MainWidthMm = mainW,
                MainHeightMm = mainH,
                MainVelMs = mainV,
                StraightFrictionPa = criticalStraightPa,
                ElbowLossPa = criticalElbowPa,
                TransitionLossPa = criticalTransPa,
                AccessoriesLossPa = accLoss,
                SafetyPercent = safetyPercent,
                TotalEspPa = totalEsp
            };

            if (mainV > maxVelMs + 0.8)
                res.Warnings.Add($"High Vel ({mainV:0.0} m/s > {maxVelMs:0.0} m/s) — increase Fan Count or Max Duct Size.");

            return res;
        }

        private static Point3d SamplePointAlongPath(List<Point3d> path, List<double> cumVerts, double targetDist)
        {
            for (int i = 0; i < path.Count - 1; i++)
            {
                if (targetDist >= cumVerts[i] && targetDist <= cumVerts[i + 1])
                {
                    double segLen = cumVerts[i + 1] - cumVerts[i];
                    if (segLen < 1e-5) return path[i];
                    double t = (targetDist - cumVerts[i]) / segLen;
                    return path[i] + ((path[i + 1] - path[i]) * t);
                }
            }
            return path[path.Count - 1];
        }
    }

    /// <summary>
    /// إعدادات جلسة التصميم متعدد المراوح (تُحفظ أثناء التنقل بين النافذة وتحديد نقاط البداية والنهاية في أوتوكاد)
    /// </summary>
    public class MultiFanSessionSettings
    {
        public AutoDuctSystemMode SystemMode { get; set; } = AutoDuctSystemMode.SmokeExtract;
        public AutoDuctPathMode PathMode { get; set; } = AutoDuctPathMode.CustomPolyline;
        public int FanCount { get; set; } = 2;
        public double Fan1AreaInputM2 { get; set; } = 1000.0;
        public double CeilingHeightM { get; set; } = 3.5;
        public double Ach { get; set; } = 10.0;
        public double ManualTotalCfm { get; set; } = 0.0;
        public GrilleSizingMode GrilleMode { get; set; } = GrilleSizingMode.ManualCount;
        public int ManualGrilleCount { get; set; } = 10;
        public double TargetCfmPerGrille { get; set; } = 1000.0;
        public double ManualGrilleWidthMm { get; set; } = 0.0;
        public double ManualGrilleHeightMm { get; set; } = 0.0;
        public double MaxVelMs { get; set; } = 10.0;
        public double MaxDuctWidthMm { get; set; } = 1600.0;
        public double MaxDuctHeightMm { get; set; } = 400.0;
        public double MaxAspectRatio { get; set; } = 4.0;
        public double WallOffsetMm { get; set; } = 850.0;
        public double BopMm { get; set; } = 3200.0;
        public double SafetyPercent { get; set; } = 15.0;
        public bool PlaceFanAtStart { get; set; } = true;
        public bool PlaceFsdAndVcd { get; set; } = true;
        public bool PlaceGrilleTakeoffAndDamper { get; set; } = true;
        public double ReducerOffsetFromGrilleMm { get; set; } = 250.0; // 25 سم من الجريلة حتى بداية المسلوب
        public GrilleBranchSideMode GrilleSideMode { get; set; } = GrilleBranchSideMode.AutoInward;
        public bool InsertSummarySchedule { get; set; } = true;
    }

    // =========================================================================
    // نافذة WPF التفاعلية متعددة المراوح (سحب دخان + هواء نقي Fresh Air + ضغط هواء)
    // إدخال مساحة واحدة فقط (مروحة 1) وحساب باقي المراوح تلقائياً (غير قابل للتعديل) + ESP لكل مروحة
    // =========================================================================
    public class AutoDuctMultiFanDialog : Window
    {
        private readonly List<Point2d> _poly;
        private readonly double _totalSpaceAreaM2;
        private readonly List<AutoFanUnitState> _fans;
        private readonly MultiFanSessionSettings _cfg;

        private readonly ComboBox _cmbSystem;
        private readonly ComboBox _cmbFanCount;
        private readonly ComboBox _cmbPathMode;

        // حقل المساحة الكلية (غير قابل للتعديل) + حقل مساحة مروحة 1 (المُدخل الوحيد) + حقل باقي المراوح (تلقائي غير قابل للتعديل)
        private readonly TextBox _txtTotalAreaRo;
        private readonly TextBox _txtFan1AreaInput;
        private readonly TextBlock _lblFan1Badge;
        private readonly TextBox _txtOtherFansAreaRo;

        private readonly ComboBox _cmbGrilleMode;
        private readonly TextBox _txtManualGrilleCount;
        private readonly TextBox _txtHeightM;
        private readonly TextBox _txtAch;
        private readonly TextBox _txtManualCfm;
        private readonly TextBox _txtCfmPerGrille;
        private readonly TextBox _txtCustomGrilleW;
        private readonly TextBox _txtCustomGrilleH;
        private readonly TextBox _txtMaxVel;
        private readonly TextBox _txtMaxDuctW;
        private readonly TextBox _txtMaxDuctH;
        private readonly TextBox _txtWallOffset;
        private readonly TextBox _txtBop;
        private readonly TextBox _txtSafety;
        private readonly TextBox _txtReducerOffsetCm;
        private readonly ComboBox _cmbGrilleSide;

        private readonly CheckBox _chkPlaceFan;
        private readonly CheckBox _chkPlaceDampers;
        private readonly CheckBox _chkGrilleTakeoffDamper;
        private readonly CheckBox _chkInsertSchedule;
        private readonly Button _btnPrimaryAction;

        private readonly StackPanel _fanCardsPanel;
        private readonly TextBlock _lblTotalFooter;

        private bool _updating;

        public MultiFanDialogAction ChosenAction { get; private set; } = MultiFanDialogAction.Cancel;
        public int SingleFanIndexToPick { get; private set; } = -1;
        public List<AutoDuctDesignResult> LatestFanResults { get; private set; } = new List<AutoDuctDesignResult>();

        public AutoDuctMultiFanDialog(
            List<Point2d> poly,
            double totalSpaceAreaM2,
            List<AutoFanUnitState> fans,
            MultiFanSessionSettings cfg)
        {
            _poly = poly;
            _totalSpaceAreaM2 = totalSpaceAreaM2;
            _fans = fans;
            _cfg = cfg;

            bool allPicked = _fans.Count > 0 && _fans.All(f => cfg.PathMode == AutoDuctPathMode.CustomPolyline ? f.HasCustomPolyline : f.HasPath);

            Title = "Multi-Fan Automatic Duct Design & ESP (Smoke Extract / Fresh Air / Pressurization)";
            Width = 700;
            Height = 740;
            MinWidth = 610;
            MinHeight = 560;
            MaxHeight = Math.Max(680, SystemParameters.WorkArea.Height * 0.92);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            // شريط الأزرار السفلي المثبّت
            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            if (!allPicked)
            {
                _btnPrimaryAction = new Button
                {
                    Content = cfg.PathMode == AutoDuctPathMode.CustomPolyline
                        ? "Pick Polyline Path for All Fans → Draw (اختيار مسار Polyline للمراوح ثم الرسم)"
                        : "Pick Start & End for All Fans → Draw (تحديد البداية والنهاية ثم الرسم)",
                    Width = 455,
                    Height = 38,
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 148, 202)),
                    Foreground = WpfBrushes.White,
                    FontSize = 12.6,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0),
                    IsDefault = true
                };
                _btnPrimaryAction.Click += (s, e) =>
                {
                    SaveSettings();
                    ChosenAction = MultiFanDialogAction.PickAllThenDraw;
                    DialogResult = true;
                    Close();
                };
                btnRow.Children.Add(_btnPrimaryAction);
            }
            else
            {
                var btnDrawNow = new Button
                {
                    Content = "Draw All Fans & ESP Schedule (رسم كل المراوح والـ ESP)",
                    Width = 335,
                    Height = 38,
                    Margin = new Thickness(0, 0, 8, 0),
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 160, 95)),
                    Foreground = WpfBrushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0),
                    IsDefault = true
                };
                btnDrawNow.Click += (s, e) =>
                {
                    SaveSettings();
                    ChosenAction = MultiFanDialogAction.DrawAllNow;
                    DialogResult = true;
                    Close();
                };

                var btnRepick = new Button
                {
                    Content = "Re-Pick All Paths",
                    Width = 125,
                    Height = 38,
                    Margin = new Thickness(0, 0, 8, 0),
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(45, 120, 195)),
                    Foreground = WpfBrushes.White,
                    FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0)
                };
                btnRepick.Click += (s, e) =>
                {
                    SaveSettings();
                    ChosenAction = MultiFanDialogAction.PickAllThenDraw;
                    DialogResult = true;
                    Close();
                };

                btnRow.Children.Add(btnDrawNow);
                btnRow.Children.Add(btnRepick);
            }

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { ChosenAction = MultiFanDialogAction.Cancel; DialogResult = false; Close(); };
            btnRow.Children.Add(btnCancel);

            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            // محتوى النافذة القابل للتمرير
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            root.Children.Add(new TextBlock
            {
                Text = "Multi-Fan Automatic Duct & ESP Designer (تصميم المراوح والصاج والـ ESP)",
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 210, 255)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            // --- القسم 1: نوع النظام وعدد المراوح ---
            var topGrid = Create2ColGrid(250);
            int r = 0;

            _cmbSystem = new ComboBox { Height = 26 };
            _cmbSystem.Items.Add("1. Smoke Extract System (سحب دخان — SEF + SMG)");
            _cmbSystem.Items.Add("2. Fresh Air System (هواء نقي — FAHU + SAG)");
            _cmbSystem.Items.Add("3. Air Pressurization System (ضغط هواء — PF + SAG)");
            _cmbSystem.SelectedIndex = (int)cfg.SystemMode;
            _cmbSystem.SelectionChanged += OnSystemChanged;
            AddRow(topGrid, r++, "HVAC System Type (نوع النظام):", _cmbSystem);

            _cmbFanCount = new ComboBox { Height = 26 };
            for (int n = 1; n <= 6; n++)
                _cmbFanCount.Items.Add(n == 1 ? "1 Fan (مروحة واحدة)" : $"{n} Fans ({n} مراوح)");
            _cmbFanCount.SelectedIndex = Math.Max(0, Math.Min(5, cfg.FanCount - 1));
            _cmbFanCount.SelectionChanged += OnFanCountChanged;
            AddRow(topGrid, r++, "Number of Fans (عدد المراوح):", _cmbFanCount);

            _cmbPathMode = new ComboBox { Height = 26 };
            _cmbPathMode.Items.Add("Custom Polyline — مسار Polyline مرسوم لكل مروحة (تختاره بنفسك)");
            _cmbPathMode.Items.Add("Follow Space Boundary — Shortest Perimeter (أقصر مسار محيطي)");
            _cmbPathMode.Items.Add("Follow Space Boundary — Long Perimeter (المسار المحيطي الكامل)");
            _cmbPathMode.Items.Add("Direct Orthogonal L-Path (مسار متعامد مباشر)");
            _cmbPathMode.SelectedIndex = Math.Max(0, Math.Min(3, (int)cfg.PathMode));
            _cmbPathMode.SelectionChanged += (s, e) =>
            {
                if (_btnPrimaryAction != null)
                {
                    _btnPrimaryAction.Content = _cmbPathMode.SelectedIndex == 0
                        ? "Pick Polyline Path for All Fans → Draw (اختيار مسار Polyline للمراوح ثم الرسم)"
                        : "Pick Start & End for All Fans → Draw (تحديد البداية والنهاية ثم الرسم)";
                }
                RecalculateAndRenderCards();
            };
            AddRow(topGrid, r++, "Duct Routing Path (مسار الصاج):", _cmbPathMode);

            root.Children.Add(WrapCard("1. System & Number of Fans (النظام وعدد المراوح)", topGrid));

            // --- القسم 2: توزيع المساحة (مدخل واحد فقط والباقي غير قابل للتعديل) ---
            var areaGrid = new Grid();
            areaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            areaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
            areaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // صف 1: المساحة الكلية (غير قابل للتعديل)
            _txtTotalAreaRo = MakeReadOnlyBox($"{_totalSpaceAreaM2:0.0} m²");
            AddAreaRow(areaGrid, 0,
                "Total Space Area (مساحة المكان):",
                _txtTotalAreaRo,
                MakeBadge("🔒 READ-ONLY — غير قابل للتعديل (Polyline)", WpfColor.FromRgb(165, 175, 190)));

            // صف 2: مساحة مروحة 1 (المُدخل الوحيد المسموح للمهندس)
            _txtFan1AreaInput = MakeEditableHighlightBox(cfg.Fan1AreaInputM2.ToString("0.0", CultureInfo.InvariantCulture));
            _lblFan1Badge = MakeBadge("✏️ INPUT ONLY — المُدخل الوحيد القابل للتعديل", WpfColor.FromRgb(105, 225, 155));
            AddAreaRow(areaGrid, 1,
                "Fan #1 Area (مساحة مروحة 1 — m²):",
                _txtFan1AreaInput,
                _lblFan1Badge);

            // صف 3: مساحة باقي المراوح تلقائياً (غير قابل للتعديل)
            _txtOtherFansAreaRo = MakeReadOnlyBox("Auto");
            AddAreaRow(areaGrid, 2,
                "Remaining Fans Area (باقي المراوح):",
                _txtOtherFansAreaRo,
                MakeBadge("🔒 AUTO — محسوب تلقائياً وغير قابل للتعديل", WpfColor.FromRgb(255, 195, 105)));

            root.Children.Add(WrapCard("2. Area Split — Single Input Only (تقسيم المساحة — إدخال مساحة مروحة 1 فقط)", areaGrid));

            // --- القسم 3: معاملات التصميم (مضغوطة في صفوف منظمة) ---
            var pGrid = new Grid();
            pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var gModeGrid = Create2ColGrid(250);
            _cmbGrilleMode = new ComboBox { Height = 26 };
            _cmbGrilleMode.Items.Add("Manual Count — أختار عدد الجريلات بنفسي (مرن بدون حد أقصى)");
            _cmbGrilleMode.Items.Add("Auto by CFM/Grille — حساب العدد تلقائياً حسب سعة الجريلة");
            _cmbGrilleMode.SelectedIndex = (int)cfg.GrilleMode;
            _cmbGrilleMode.SelectionChanged += (s, e) => { UpdateGrilleModeInputs(); RecalculateAndRenderCards(); };
            AddRow(gModeGrid, 0, "Grilles Count Mode (وضع الجريلات):", _cmbGrilleMode);
            gModeGrid.Margin = new Thickness(0, 0, 0, 5);

            _txtManualGrilleCount = MakeEditableHighlightBox(cfg.ManualGrilleCount.ToString(CultureInfo.InvariantCulture));
            _txtManualGrilleCount.Height = 24;
            _txtCfmPerGrille = MakeBox(cfg.TargetCfmPerGrille.ToString("0", CultureInfo.InvariantCulture));
            AddDoubleRow(pGrid, 0, "Grilles Count / Fan (العدد):", _txtManualGrilleCount, "CFM / Grille (لو تلقائي):", _txtCfmPerGrille);

            _txtHeightM = MakeBox(cfg.CeilingHeightM.ToString("0.0", CultureInfo.InvariantCulture));
            _txtAch = MakeBox(cfg.Ach.ToString("0.0", CultureInfo.InvariantCulture));
            AddDoubleRow(pGrid, 1, "Ceiling Height (m):", _txtHeightM, "Air Changes (ACH):", _txtAch);

            _txtManualCfm = MakeBox(cfg.ManualTotalCfm.ToString("0", CultureInfo.InvariantCulture));
            _txtMaxVel = MakeBox(cfg.MaxVelMs.ToString("0.0", CultureInfo.InvariantCulture));
            AddDoubleRow(pGrid, 2, "Total CFM Override (0=Auto):", _txtManualCfm, "Max Duct Velocity (m/s):", _txtMaxVel);

            _txtMaxDuctW = MakeBox(cfg.MaxDuctWidthMm.ToString("0", CultureInfo.InvariantCulture));
            _txtMaxDuctH = MakeBox(cfg.MaxDuctHeightMm.ToString("0", CultureInfo.InvariantCulture));
            AddDoubleRow(pGrid, 3, "Max Duct Width (mm):", _txtMaxDuctW, "Max Duct Height (mm):", _txtMaxDuctH);

            _txtWallOffset = MakeBox(cfg.WallOffsetMm.ToString("0", CultureInfo.InvariantCulture));
            _txtBop = MakeBox(cfg.BopMm.ToString("0", CultureInfo.InvariantCulture));
            AddDoubleRow(pGrid, 4, "Wall Offset Inside (mm):", _txtWallOffset, "Duct Elevation BOP (mm):", _txtBop);

            _txtCustomGrilleW = MakeEditableHighlightBox(cfg.ManualGrilleWidthMm.ToString("0", CultureInfo.InvariantCulture));
            _txtCustomGrilleW.Height = 24;
            _txtCustomGrilleH = MakeEditableHighlightBox(cfg.ManualGrilleHeightMm.ToString("0", CultureInfo.InvariantCulture));
            _txtCustomGrilleH.Height = 24;
            AddDoubleRow(pGrid, 5, "Grille Width (mm, 0=Auto):", _txtCustomGrilleW, "Grille Height (mm, 0=Auto):", _txtCustomGrilleH);

            _txtSafety = MakeBox(cfg.SafetyPercent.ToString("0", CultureInfo.InvariantCulture));
            _txtReducerOffsetCm = MakeEditableHighlightBox((cfg.ReducerOffsetFromGrilleMm / 10.0).ToString("0.#", CultureInfo.InvariantCulture));
            _txtReducerOffsetCm.Height = 24;
            AddDoubleRow(pGrid, 6, "ESP Safety Margin (%):", _txtSafety, "Reducer from Grille (سم):", _txtReducerOffsetCm);

            _cmbGrilleSide = new ComboBox { Height = 24 };
            _cmbGrilleSide.Items.Add("Auto Inward (لداخل الغرفة)");
            _cmbGrilleSide.Items.Add("Left of Path (يسار المسار)");
            _cmbGrilleSide.Items.Add("Right of Path (يمين المسار)");
            _cmbGrilleSide.Items.Add("Alternating L/R (تبادلي)");
            _cmbGrilleSide.SelectedIndex = Math.Max(0, Math.Min(3, (int)cfg.GrilleSideMode));
            var dummyNote = MakeBadge("45° Take-Off → VCD → Grille", WpfColor.FromRgb(140, 225, 180));
            AddDoubleRow(pGrid, 7, "Grille Side (جهة الجريلة):", _cmbGrilleSide, "Branch Detail:", dummyNote);

            var chkBar = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 6, 0, 0) };
            var chkRow1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            _chkPlaceFan = MakeChk("Place Fan/AHU at Start", cfg.PlaceFanAtStart);
            _chkPlaceDampers = MakeChk("Insert Main FSD/VCD", cfg.PlaceFsdAndVcd);
            _chkInsertSchedule = MakeChk("Insert Multi-Fan ESP Table", cfg.InsertSummarySchedule);
            _chkPlaceFan.Margin = new Thickness(0, 0, 14, 0);
            _chkPlaceDampers.Margin = new Thickness(0, 0, 14, 0);
            chkRow1.Children.Add(_chkPlaceFan);
            chkRow1.Children.Add(_chkPlaceDampers);
            chkRow1.Children.Add(_chkInsertSchedule);

            _chkGrilleTakeoffDamper = MakeChk("Grille Branch: مسلوب Take-Off (45°) → VCD Damper → Grille (مع مسافة 25 سم قبل مسلوب الصاج)", cfg.PlaceGrilleTakeoffAndDamper);
            _chkGrilleTakeoffDamper.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 240, 185));
            _chkGrilleTakeoffDamper.FontWeight = FontWeights.SemiBold;
            chkBar.Children.Add(chkRow1);
            chkBar.Children.Add(_chkGrilleTakeoffDamper);

            var pStack = new StackPanel();
            pStack.Children.Add(gModeGrid);
            pStack.Children.Add(pGrid);
            pStack.Children.Add(chkBar);
            root.Children.Add(WrapCard("3. Airflow, Grille & Duct Sizing Parameters (إعدادات التدفق والجريلات والـ ESP)", pStack));

            // --- القسم 4: بطاقات تقسيم المراوح بشكل مبسط ---
            _fanCardsPanel = new StackPanel();
            _lblTotalFooter = new TextBlock
            {
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            var fansWrap = new StackPanel();
            fansWrap.Children.Add(_fanCardsPanel);
            fansWrap.Children.Add(_lblTotalFooter);

            root.Children.Add(WrapCard("4. Fans Breakdown, Start/End & Individual ESP (تقسيم المراوح وحساب ESP لكل مروحة)", fansWrap));

            scroll.Content = root;
            dock.Children.Add(scroll);
            Content = dock;

            // ربط التحديث اللحظي
            _txtManualGrilleCount.TextChanged += (s, e) =>
            {
                if (_updating) return;
                foreach (var f in _fans) f.CustomGrilleCount = 0;
                RecalculateAndRenderCards();
            };
            foreach (var tb in new[] { _txtFan1AreaInput, _txtHeightM, _txtAch, _txtManualCfm, _txtCfmPerGrille, _txtCustomGrilleW, _txtCustomGrilleH, _txtMaxVel, _txtMaxDuctW, _txtMaxDuctH, _txtWallOffset, _txtBop, _txtSafety, _txtReducerOffsetCm })
                tb.TextChanged += (s, e) => RecalculateAndRenderCards();

            SyncFanListCount(cfg.FanCount);
            UpdateGrilleModeInputs();
            RecalculateAndRenderCards();
        }

        private Grid Create2ColGrid(double col0Width)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(col0Width) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private Border WrapCard(string title, UIElement body)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(130, 198, 255)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            sp.Children.Add(body);
            return new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 35, 44)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(58, 68, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = sp
            };
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private void AddAreaRow(Grid g, int r, string lbl, UIElement ctrl, UIElement badge)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(ctrl, r); Grid.SetColumn(ctrl, 1);
            Grid.SetRow(badge, r); Grid.SetColumn(badge, 2);
            g.Children.Add(tb); g.Children.Add(ctrl); g.Children.Add(badge);
        }

        private void AddDoubleRow(Grid g, int r, string l1, UIElement c1, string l2, UIElement c2)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(29) });
            var t1 = new TextBlock { Text = l1, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.8, Foreground = WpfBrushes.White };
            var t2 = new TextBlock { Text = l2, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.8, Foreground = WpfBrushes.White };
            Grid.SetRow(t1, r); Grid.SetColumn(t1, 0);
            Grid.SetRow(c1, r); Grid.SetColumn(c1, 1);
            Grid.SetRow(t2, r); Grid.SetColumn(t2, 3);
            Grid.SetRow(c2, r); Grid.SetColumn(c2, 4);
            g.Children.Add(t1); g.Children.Add(c1); g.Children.Add(t2); g.Children.Add(c2);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private TextBox MakeEditableHighlightBox(string val) => new TextBox
        {
            Text = val, Height = 26, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 54, 76)), Foreground = WpfBrushes.White,
            FontWeight = FontWeights.Bold,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 185, 255)),
            BorderThickness = new Thickness(1.6)
        };

        private TextBox MakeReadOnlyBox(string val) => new TextBox
        {
            Text = val, Height = 26, IsReadOnly = true, IsTabStop = false,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 40, 48)),
            Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 195, 210)),
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(68, 76, 88))
        };

        private TextBlock MakeBadge(string text, WpfColor color) => new TextBlock
        {
            Text = "  " + text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = new WpfSolidColorBrush(color),
            TextWrapping = TextWrapping.Wrap
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)), FontSize = 11.8
        };

        private void OnSystemChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            _updating = true;
            try
            {
                if (_cmbSystem.SelectedIndex == 0) // Smoke Extract
                {
                    _txtAch.Text = "10.0";
                    _txtCfmPerGrille.Text = "1000";
                    _txtMaxVel.Text = "10.0";
                    _txtMaxDuctW.Text = "1600";
                    _txtMaxDuctH.Text = "400";
                }
                else if (_cmbSystem.SelectedIndex == 1) // Fresh Air
                {
                    _txtAch.Text = "6.0";
                    _txtCfmPerGrille.Text = "500";
                    _txtMaxVel.Text = "6.5";
                    _txtMaxDuctW.Text = "1400";
                    _txtMaxDuctH.Text = "350";
                }
                else // Pressurization
                {
                    _txtAch.Text = "8.0";
                    _txtCfmPerGrille.Text = "650";
                    _txtMaxVel.Text = "7.5";
                    _txtMaxDuctW.Text = "1400";
                    _txtMaxDuctH.Text = "350";
                }
            }
            finally { _updating = false; }
            RecalculateAndRenderCards();
        }

        private void OnFanCountChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            int newCount = Math.Max(1, _cmbFanCount.SelectedIndex + 1);
            SyncFanListCount(newCount);

            _updating = true;
            if (newCount == 1)
            {
                _txtFan1AreaInput.Text = _totalSpaceAreaM2.ToString("0.0", CultureInfo.InvariantCulture);
            }
            else
            {
                double curF1 = ParsePos(_txtFan1AreaInput.Text, _totalSpaceAreaM2 / newCount);
                if (curF1 >= _totalSpaceAreaM2 - 1.0)
                    _txtFan1AreaInput.Text = (_totalSpaceAreaM2 / newCount).ToString("0.0", CultureInfo.InvariantCulture);
            }
            _updating = false;

            RecalculateAndRenderCards();
        }

        private void SyncFanListCount(int count)
        {
            while (_fans.Count < count)
            {
                _fans.Add(new AutoFanUnitState { FanNumber = _fans.Count + 1 });
            }
            while (_fans.Count > count)
            {
                _fans.RemoveAt(_fans.Count - 1);
            }
            for (int i = 0; i < _fans.Count; i++)
                _fans[i].FanNumber = i + 1;
        }

        private void UpdateGrilleModeInputs()
        {
            bool isManual = _cmbGrilleMode.SelectedIndex == 0;
            _txtManualGrilleCount.IsReadOnly = !isManual;
            _txtManualGrilleCount.Background = new WpfSolidColorBrush(isManual ? WpfColor.FromRgb(32, 54, 76) : WpfColor.FromRgb(36, 40, 48));
            _txtManualGrilleCount.Foreground = new WpfSolidColorBrush(isManual ? WpfColor.FromRgb(255, 255, 255) : WpfColor.FromRgb(140, 150, 165));

            _txtCfmPerGrille.IsReadOnly = isManual;
            _txtCfmPerGrille.Background = new WpfSolidColorBrush(isManual ? WpfColor.FromRgb(36, 40, 48) : WpfColor.FromRgb(32, 54, 76));
            _txtCfmPerGrille.Foreground = new WpfSolidColorBrush(isManual ? WpfColor.FromRgb(140, 150, 165) : WpfColor.FromRgb(255, 255, 255));
        }

        private void RecalculateAndRenderCards()
        {
            if (_updating) return;

            int fanCount = Math.Max(1, _cmbFanCount.SelectedIndex + 1);
            SyncFanListCount(fanCount);

            // ضبط حقل مساحة مروحة 1 (المُدخل الوحيد) مقابل باقي المراوح (تلقائي غير قابل للتعديل)
            if (fanCount == 1)
            {
                _txtFan1AreaInput.IsReadOnly = true;
                _txtFan1AreaInput.Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 40, 48));
                _lblFan1Badge.Text = "  🔒 1 Fan = 100% of Space (غير قابل للتعديل)";
                _lblFan1Badge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(165, 175, 190));

                _fans[0].AssignedAreaM2 = _totalSpaceAreaM2;
                _txtOtherFansAreaRo.Text = "0.0 m² (Single Fan)";
            }
            else
            {
                _txtFan1AreaInput.IsReadOnly = false;
                _txtFan1AreaInput.Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 54, 76));
                _lblFan1Badge.Text = "  ✏️ INPUT ONLY — المُدخل الوحيد القابل للتعديل";
                _lblFan1Badge.Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(105, 225, 155));

                double fan1Area = ParsePos(_txtFan1AreaInput.Text, _totalSpaceAreaM2 / fanCount);
                if (fan1Area > _totalSpaceAreaM2 - 1.0)
                    fan1Area = Math.Max(1.0, _totalSpaceAreaM2 - 1.0);

                double remainingArea = Math.Max(1.0, _totalSpaceAreaM2 - fan1Area);
                double eachOtherArea = remainingArea / (fanCount - 1);

                _fans[0].AssignedAreaM2 = fan1Area;
                for (int i = 1; i < fanCount; i++)
                    _fans[i].AssignedAreaM2 = eachOtherArea;

                _txtOtherFansAreaRo.Text = fanCount == 2
                    ? $"Fan #2: {eachOtherArea:0.0} m²"
                    : $"Fans #2-#{fanCount}: {eachOtherArea:0.0} m² each";
            }

            var mode = (AutoDuctSystemMode)Math.Max(0, _cmbSystem.SelectedIndex);
            var pMode = (AutoDuctPathMode)Math.Max(0, _cmbPathMode.SelectedIndex);
            double heightM = ParsePos(_txtHeightM.Text, 3.5);
            double ach = ParsePos(_txtAch.Text, 10.0);
            double manualCfm = ParseNonNeg(_txtManualCfm.Text, 0.0);
            var gMode = (GrilleSizingMode)Math.Max(0, _cmbGrilleMode.SelectedIndex);
            int manualGrilles = Math.Max(1, (int)Math.Round(ParsePos(_txtManualGrilleCount.Text, 10.0)));
            double grilleCfm = ParsePos(_txtCfmPerGrille.Text, 1000.0);
            double maxVel = ParsePos(_txtMaxVel.Text, 10.0);
            double maxW = ParsePos(_txtMaxDuctW.Text, 1600.0);
            double maxH = ParsePos(_txtMaxDuctH.Text, 400.0);
            double wallOff = ParseNonNeg(_txtWallOffset.Text, 850.0);
            double safety = ParseNonNeg(_txtSafety.Text, 15.0);
            double customGW = ParseNonNeg(_txtCustomGrilleW.Text, 0.0);
            double customGH = ParseNonNeg(_txtCustomGrilleH.Text, 0.0);

            LatestFanResults = new List<AutoDuctDesignResult>();
            _fanCardsPanel.Children.Clear();

            double grandCfm = 0.0;
            int grandGrilles = 0;

            for (int i = 0; i < _fans.Count; i++)
            {
                int idxCopy = i;
                var fan = _fans[i];
                double redOffMm = Math.Max(50.0, ParsePos(_txtReducerOffsetCm.Text, 25.0) * 10.0);
                var res = AutoDuctHydraulicEngine.ComputeSingleFanDesign(
                    _poly, fan, _totalSpaceAreaM2, mode, pMode,
                    heightM, ach, manualCfm, gMode, manualGrilles, grilleCfm, maxVel, maxW, maxH, 4.0, wallOff, safety, customGW, customGH, redOffMm);

                LatestFanResults.Add(res);
                grandCfm += res.RunCfm;
                grandGrilles += res.GrilleCount;

                // بناء بطاقة مبسطة وواضحة لكل مروحة
                var card = new Border
                {
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 43, 54)),
                    BorderBrush = new WpfSolidColorBrush(fan.HasPath ? WpfColor.FromRgb(55, 165, 110) : WpfColor.FromRgb(75, 92, 115)),
                    BorderThickness = new Thickness(1.2),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                var cardDock = new DockPanel { LastChildFill = true };

                bool isPolyMode = pMode == AutoDuctPathMode.CustomPolyline;
                bool fanReady = isPolyMode ? fan.HasCustomPolyline : fan.HasPath;
                string pickLbl = isPolyMode
                    ? (fan.HasCustomPolyline ? "Re-Pick\nPolyline ✓" : "Pick Path\nPolyline")
                    : (fan.HasPath ? "Re-Pick\nStart/End" : "Pick\nStart/End");

                var btnPick = new Button
                {
                    Content = pickLbl,
                    Width = 92,
                    Height = 36,
                    Margin = new Thickness(0, 0, 0, 4),
                    Background = new WpfSolidColorBrush(fanReady ? WpfColor.FromRgb(45, 130, 95) : WpfColor.FromRgb(42, 122, 205)),
                    Foreground = WpfBrushes.White,
                    FontSize = 11.2,
                    FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0)
                };
                btnPick.Click += (s, e) =>
                {
                    SaveSettings();
                    SingleFanIndexToPick = idxCopy;
                    ChosenAction = isPolyMode ? MultiFanDialogAction.PickSingleFanPolyline : MultiFanDialogAction.PickSingleFan;
                    DialogResult = true;
                    Close();
                };
                var rightCtrlStack = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                btnPick.Margin = new Thickness(0, 0, 0, 4);
                btnPick.Height = 36;
                rightCtrlStack.Children.Add(btnPick);

                // أزرار تعديل عدد الجريلات لكل مروحة على حدة (- / +) بمرونة كاملة
                var stepper = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                int curFanGrilles = res.GrilleCount;
                var btnMinus = new Button
                {
                    Content = "−",
                    Width = 24,
                    Height = 22,
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(65, 76, 92)),
                    Foreground = WpfBrushes.White,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0)
                };
                btnMinus.Click += (s, e) =>
                {
                    _fans[idxCopy].CustomGrilleCount = Math.Max(1, curFanGrilles - 1);
                    RecalculateAndRenderCards();
                };

                var lblStep = new TextBlock
                {
                    Text = $" {curFanGrilles}G ",
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 11.2,
                    FontWeight = FontWeights.Bold,
                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 235, 185)),
                    MinWidth = 38,
                    TextAlignment = System.Windows.TextAlignment.Center
                };

                var btnPlus = new Button
                {
                    Content = "+",
                    Width = 24,
                    Height = 22,
                    Background = new WpfSolidColorBrush(WpfColor.FromRgb(65, 76, 92)),
                    Foreground = WpfBrushes.White,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0)
                };
                btnPlus.Click += (s, e) =>
                {
                    _fans[idxCopy].CustomGrilleCount = Math.Min(500, curFanGrilles + 1);
                    RecalculateAndRenderCards();
                };

                stepper.Children.Add(btnMinus);
                stepper.Children.Add(lblStep);
                stepper.Children.Add(btnPlus);
                rightCtrlStack.Children.Add(stepper);

                DockPanel.SetDock(rightCtrlStack, Dock.Right);
                cardDock.Children.Add(rightCtrlStack);

                var infoStack = new StackPanel();
                string areaModeTag = (i == 0 && fanCount > 1) ? "[INPUT]" : "[AUTO — غير قابل للتعديل]";
                string pathStatus = fan.HasCustomPolyline
                    ? (res.TreeBranches != null && res.TreeBranches.Count > 1
                        ? $"Branching Tree ✓ ({res.TreeBranches.Count} branches / {res.BranchEndCount} ends, L = {res.TotalDuctLengthM:0.0} m)"
                        : $"Custom Polyline ✓ ({fan.CustomPathVertices.Count} pts, L = {res.TotalDuctLengthM:0.0} m)")
                    : (fan.HasPath
                        ? $"Start/End Picked ✓ (L = {res.TotalDuctLengthM:0.0} m)"
                        : $"Path Not Picked (Est. L = {res.TotalDuctLengthM:0.0} m)");

                infoStack.Children.Add(new TextBlock
                {
                    Text = $"Fan #{res.FanNumber} ({res.FanTag})  —  Area: {res.AssignedAreaM2:0.0} m² {areaModeTag}   |   {pathStatus}",
                    FontSize = 12.2,
                    FontWeight = FontWeights.Bold,
                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 220, 120)),
                    TextWrapping = TextWrapping.Wrap
                });

                // السطر المبسط المطلوب بالضبط: السعة الكلية + سعة كل جريلة + إجمالي عدد الجريلات ومقاسها
                infoStack.Children.Add(new TextBlock
                {
                    Text = $"Total Capacity: {res.RunCfm:0} CFM ({res.RunLs:0} L/s)  |  Per Grille: {res.CfmPerGrille:0} CFM  →  {res.GrilleCount} Nos ({res.GrilleType} {res.GrilleWidthMm:0}×{res.GrilleHeightMm:0} mm | V={res.GrilleFaceVelMs:0.0} m/s)",
                    FontSize = 12,
                    Foreground = WpfBrushes.White,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 1)
                });

                string espSuffix = res.IsEstimatedPath ? " [Est.]" : " [Exact]";
                infoStack.Children.Add(new TextBlock
                {
                    Text = $"Main Duct: {res.MainWidthMm:0}×{res.MainHeightMm:0} mm (V={res.MainVelMs:0.0} m/s)  |  ESP: {res.TotalEspPa:0} Pa ({res.TotalEspInWg:0.00} in.wg){espSuffix}",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165)),
                    TextWrapping = TextWrapping.Wrap
                });

                if (res.Warnings.Count > 0)
                {
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = "⚠ " + string.Join(" | ", res.Warnings),
                        FontSize = 11.2,
                        Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 165, 85)),
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                cardDock.Children.Add(infoStack);
                card.Child = cardDock;
                _fanCardsPanel.Children.Add(card);
            }

            _lblTotalFooter.Text =
                $"GRAND TOTAL ({fanCount} Fan(s) — {mode}):  Area = {_totalSpaceAreaM2:0.0} m²  |  Total Airflow = {grandCfm:0} CFM  |  Total Grilles = {grandGrilles} Nos";
        }

        private void SaveSettings()
        {
            _cfg.SystemMode = (AutoDuctSystemMode)Math.Max(0, _cmbSystem.SelectedIndex);
            _cfg.FanCount = Math.Max(1, _cmbFanCount.SelectedIndex + 1);
            _cfg.PathMode = (AutoDuctPathMode)Math.Max(0, _cmbPathMode.SelectedIndex);
            _cfg.Fan1AreaInputM2 = ParsePos(_txtFan1AreaInput.Text, _totalSpaceAreaM2 / Math.Max(1, _cfg.FanCount));
            _cfg.CeilingHeightM = ParsePos(_txtHeightM.Text, 3.5);
            _cfg.Ach = ParsePos(_txtAch.Text, 10.0);
            _cfg.ManualTotalCfm = ParseNonNeg(_txtManualCfm.Text, 0.0);
            _cfg.GrilleMode = (GrilleSizingMode)Math.Max(0, _cmbGrilleMode.SelectedIndex);
            _cfg.ManualGrilleCount = Math.Max(1, (int)Math.Round(ParsePos(_txtManualGrilleCount.Text, 10.0)));
            _cfg.TargetCfmPerGrille = ParsePos(_txtCfmPerGrille.Text, 1000.0);
            _cfg.ManualGrilleWidthMm = ParseNonNeg(_txtCustomGrilleW.Text, 0.0);
            _cfg.ManualGrilleHeightMm = ParseNonNeg(_txtCustomGrilleH.Text, 0.0);
            _cfg.MaxVelMs = ParsePos(_txtMaxVel.Text, 10.0);
            _cfg.MaxDuctWidthMm = ParsePos(_txtMaxDuctW.Text, 1600.0);
            _cfg.MaxDuctHeightMm = ParsePos(_txtMaxDuctH.Text, 400.0);
            _cfg.WallOffsetMm = ParseNonNeg(_txtWallOffset.Text, 850.0);
            _cfg.BopMm = ParseNonNeg(_txtBop.Text, 3200.0);
            _cfg.SafetyPercent = ParseNonNeg(_txtSafety.Text, 15.0);
            _cfg.PlaceFanAtStart = _chkPlaceFan.IsChecked == true;
            _cfg.PlaceFsdAndVcd = _chkPlaceDampers.IsChecked == true;
            _cfg.PlaceGrilleTakeoffAndDamper = _chkGrilleTakeoffDamper.IsChecked == true;
            _cfg.ReducerOffsetFromGrilleMm = Math.Max(50.0, Math.Min(1000.0, ParsePos(_txtReducerOffsetCm.Text, 25.0) * 10.0));
            _cfg.GrilleSideMode = (GrilleBranchSideMode)Math.Max(0, Math.Min(3, _cmbGrilleSide.SelectedIndex));
            _cfg.InsertSummarySchedule = _chkInsertSchedule.IsChecked == true;
            RecalculateAndRenderCards();
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;

        private static double ParseNonNeg(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0) ? v : fb;
    }

    // =========================================================================
    // أمر أوتوكاد: AUTO_DUCT_DESIGN (التصميم التلقائي متعدد المراوح + إصلاح eKeyNotFound)
    // =========================================================================
    public class AutoDuctDesignCommands
    {
        [CommandMethod("AUTO_DUCT_DESIGN")]
        public void RunAutomaticDuctDesign()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            // إنشاء جميع طبقات الصاج والدامبرات والجريلات والمعدات فوراً (يمنع eKeyNotFound نهائياً)
            AutoDuctHydraulicEngine.EnsureAllAutoDuctLayers(db);

            // 1. اختيار Polyline مساحة المكان بالكامل
            var peo = new PromptEntityOptions("\nSelect closed Polyline boundary of the space (مساحة المكان): ");
            peo.SetRejectMessage("\nPlease select a closed Polyline (PLINE / RECTANG).");
            peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            List<Point2d> polyPts;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                if (pl.NumberOfVertices < 3)
                {
                    ed.WriteMessage("\nPolyline must have at least 3 vertices.");
                    return;
                }
                polyPts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                tr.Commit();
            }

            double totalSpaceAreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(polyPts);
            if (totalSpaceAreaM2 < 2.0)
            {
                ed.WriteMessage("\nSelected space area is too small (< 2 m²). Check drawing units (mm).");
                return;
            }

            // 2. تجهيز إعدادات الجلسة الافتراضية (مروحة واحدة للمساحات الصغيرة أو مروحتان للمساحات > 1000 م²)
            int defaultFans = totalSpaceAreaM2 > 1000.0 ? 2 : 1;
            var cfg = new MultiFanSessionSettings
            {
                FanCount = defaultFans,
                Fan1AreaInputM2 = Math.Round(totalSpaceAreaM2 / defaultFans, 1)
            };

            var fans = new List<AutoFanUnitState>();
            for (int i = 1; i <= defaultFans; i++)
                fans.Add(new AutoFanUnitState { FanNumber = i, AssignedAreaM2 = cfg.Fan1AreaInputM2 });

            try
            {
                // 3. حلقة النافذة التفاعلية (اختيار عدد المراوح + مساحة مروحة 1 + تحديد البداية والنهاية لكل مروحة)
                while (true)
                {
                    var dlg = new AutoDuctMultiFanDialog(polyPts, totalSpaceAreaM2, fans, cfg);
                    bool? ok = AcadApp.ShowModalWindow(dlg);
                    if (ok != true || dlg.ChosenAction == MultiFanDialogAction.Cancel)
                    {
                        EraseAllTempMarkers(db, fans);
                        return;
                    }

                    if (dlg.ChosenAction == MultiFanDialogAction.PickSingleFanPolyline &&
                        dlg.SingleFanIndexToPick >= 0 && dlg.SingleFanIndexToPick < fans.Count)
                    {
                        PickPolylinePathForFan(db, ed, per.ObjectId, fans[dlg.SingleFanIndexToPick], cfg.SystemMode);
                        continue; // العودة للنافذة لعرض الطول الحقيقي والـ ESP المحدّث
                    }

                    if (dlg.ChosenAction == MultiFanDialogAction.PickSingleFan &&
                        dlg.SingleFanIndexToPick >= 0 && dlg.SingleFanIndexToPick < fans.Count)
                    {
                        PickStartAndEndForFan(db, ed, fans[dlg.SingleFanIndexToPick], cfg.SystemMode);
                        continue; // العودة للنافذة لعرض الـ ESP الحقيقي المحدّث لهذه المروحة
                    }

                    if (dlg.ChosenAction == MultiFanDialogAction.PickAllThenDraw)
                    {
                        bool allOk = true;
                        foreach (var f in fans)
                        {
                            bool picked = cfg.PathMode == AutoDuctPathMode.CustomPolyline
                                ? PickPolylinePathForFan(db, ed, per.ObjectId, f, cfg.SystemMode)
                                : PickStartAndEndForFan(db, ed, f, cfg.SystemMode);
                            if (!picked)
                            {
                                allOk = false;
                                break;
                            }
                        }
                        if (!allOk) continue;

                        // إعادة الحساب بدقة بعد تحديد كل نقاط البداية والنهاية ثم رسم كل المراوح
                        var finalResults = BuildFinalResults(polyPts, totalSpaceAreaM2, fans, cfg);
                        EraseAllTempMarkers(db, fans);
                        CommitAllFanNetworks(db, polyPts, finalResults, cfg);
                        ReportToCommandLine(ed, finalResults);
                        return;
                    }

                    if (dlg.ChosenAction == MultiFanDialogAction.DrawAllNow)
                    {
                        var finalResults = BuildFinalResults(polyPts, totalSpaceAreaM2, fans, cfg);
                        EraseAllTempMarkers(db, fans);
                        CommitAllFanNetworks(db, polyPts, finalResults, cfg);
                        ReportToCommandLine(ed, finalResults);
                        return;
                    }
                }
            }
            catch
            {
                EraseAllTempMarkers(db, fans);
                throw;
            }
        }

        private List<AutoDuctDesignResult> BuildFinalResults(
            List<Point2d> polyPts, double totalAreaM2, List<AutoFanUnitState> fans, MultiFanSessionSettings cfg)
        {
            var list = new List<AutoDuctDesignResult>();
            foreach (var f in fans)
            {
                list.Add(AutoDuctHydraulicEngine.ComputeSingleFanDesign(
                    polyPts, f, totalAreaM2, cfg.SystemMode, cfg.PathMode,
                    cfg.CeilingHeightM, cfg.Ach, cfg.ManualTotalCfm, cfg.GrilleMode, cfg.ManualGrilleCount, cfg.TargetCfmPerGrille,
                    cfg.MaxVelMs, cfg.MaxDuctWidthMm, cfg.MaxDuctHeightMm, cfg.MaxAspectRatio,
                    cfg.WallOffsetMm, cfg.SafetyPercent, cfg.ManualGrilleWidthMm, cfg.ManualGrilleHeightMm, cfg.ReducerOffsetFromGrilleMm));
            }
            return list;
        }

        private bool PickPolylinePathForFan(
            Database db, Editor ed, ObjectId spacePolyId, AutoFanUnitState fan, AutoDuctSystemMode mode)
        {
            string prefix = AutoDuctHydraulicEngine.GetFanPrefix(mode);
            string fanLabel = $"{prefix}-{fan.FanNumber:00}";

            var rawPolys = new List<List<Point3d>>();
            while (true)
            {
                rawPolys.Clear();
                var pso = new PromptSelectionOptions
                {
                    MessageForAdding = $"\n[{fanLabel} | {fan.AssignedAreaM2:0.0} m²] Select Polyline(s) / Line(s) for Fan #{fan.FanNumber} (اختر خط Polyline واحد أو عدة خطوط متفرعة 1 بداية و 2+ نهايات ثم Enter): "
                };
                var sf = new SelectionFilter(new[]
                {
                    new TypedValue((int)DxfCode.Start, "LWPOLYLINE,POLYLINE,LINE")
                });

                PromptSelectionResult psr = ed.GetSelection(pso, sf);
                if (psr.Status != PromptStatus.OK || psr.Value == null || psr.Value.Count == 0)
                    return false;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (SelectedObject so in psr.Value)
                    {
                        if (so == null || so.ObjectId.IsNull || so.ObjectId == spacePolyId) continue;
                        Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                        if (ent is DbPolyline pl)
                        {
                            var pts = AutoDuctHydraulicEngine.ExtractOpenPolylinePath3d(pl);
                            if (pts.Count >= 2) rawPolys.Add(pts);
                        }
                        else if (ent is Line ln)
                        {
                            var pts = AutoDuctHydraulicEngine.CleanCustomPolylineVertices(new List<Point3d>
                            {
                                new Point3d(ln.StartPoint.X, ln.StartPoint.Y, 0.0),
                                new Point3d(ln.EndPoint.X, ln.EndPoint.Y, 0.0)
                            });
                            if (pts.Count >= 2) rawPolys.Add(pts);
                        }
                    }
                    tr.Commit();
                }

                if (rawPolys.Count == 0)
                {
                    ed.WriteMessage("\n⚠️ لم يتم اختيار مسار صالح (تم استبعاد حدود المساحة الخارجية) — اختر خط مسار المروحة.");
                    continue;
                }

                var testTree = AutoDuctHydraulicEngine.BuildBranchingDuctTree(rawPolys, null, out _, out _);
                double totLenMm = testTree.Sum(tb0 => tb0.LengthMm);
                if (testTree.Count == 0 || totLenMm < 250.0)
                {
                    ed.WriteMessage("\n⚠️ المسار المختار قصير جداً أو غير صالح — اختر Polyline آخر.");
                    continue;
                }
                break;
            }

            // بناء الشجرة الخالية من التكرار ورسم معاينة فورية توضّح START الخضراء و END 1, END 2 الصفراء
            Point3d? curHint = null;
            var tree = AutoDuctHydraulicEngine.BuildBranchingDuctTree(rawPolys, curHint, out Point3d rootPt, out List<Point3d> leafEnds);
            DrawCustomTreeMarkers(db, fan, tree, rootPt, leafEnds, fanLabel);

            // السماح للمهندس بالضغط على مكان بداية المروحة الفعلي (أو Enter لتأكيد الدائرة الخضراء، أو Reverse)
            while (true)
            {
                var startPickOpts = new PromptPointOptions(
                    $"\n[{fanLabel}] Pick FAN START point on path — or Enter to keep GREEN 'START' (اضغط مكان المروحة على أي طرف، أو Enter للتأكيد) [Reverse]: ")
                {
                    AllowNone = true
                };
                startPickOpts.Keywords.Add("Reverse");

                PromptPointResult pStartRes = ed.GetPoint(startPickOpts);
                if (pStartRes.Status == PromptStatus.Cancel) return false;
                if (pStartRes.Status == PromptStatus.None) break;

                if (pStartRes.Status == PromptStatus.Keyword && string.Equals(pStartRes.StringResult, "Reverse", StringComparison.OrdinalIgnoreCase))
                {
                    if (leafEnds.Count > 0)
                    {
                        curHint = leafEnds[0];
                        tree = AutoDuctHydraulicEngine.BuildBranchingDuctTree(rawPolys, curHint, out rootPt, out leafEnds);
                        DrawCustomTreeMarkers(db, fan, tree, rootPt, leafEnds, fanLabel);
                    }
                    continue;
                }

                if (pStartRes.Status == PromptStatus.OK)
                {
                    curHint = new Point3d(pStartRes.Value.X, pStartRes.Value.Y, 0.0);
                    tree = AutoDuctHydraulicEngine.BuildBranchingDuctTree(rawPolys, curHint, out rootPt, out leafEnds);
                    DrawCustomTreeMarkers(db, fan, tree, rootPt, leafEnds, fanLabel);
                    break;
                }
                break;
            }

            fan.CustomRawPolylines = rawPolys;
            fan.CustomRootHintPt = rootPt;
            fan.HasCustomRootHint = true;
            fan.CustomPathVertices = tree.Count > 0 ? new List<Point3d>(tree[0].Vertices) : new List<Point3d>(rawPolys[0]);
            fan.StartPt = rootPt;
            fan.EndPt = leafEnds.Count > 0 ? leafEnds[leafEnds.Count - 1] : fan.CustomPathVertices[fan.CustomPathVertices.Count - 1];
            fan.HasPath = true;

            double totalUniqueM = tree.Sum(tb0 => tb0.LengthMm) / 1000.0;
            ed.WriteMessage(
                $"\n[{fanLabel}] ✅ Saved clean duct tree: {tree.Count} branch(es), {Math.Max(1, leafEnds.Count)} end(s), unique L = {totalUniqueM:0.1} m (zero overlapping ducts!).");
            return true;
        }

        private void DrawCustomTreeMarkers(
            Database db, AutoFanUnitState fan, List<AutoDuctTreeBranchPlan> tree,
            Point3d startPt, List<Point3d> leafEnds, string fanLabel)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EraseMarkersInTx(tr, fan.TempMarkerIds);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var ents = new List<Entity>();

                foreach (var br in tree)
                {
                    if (br.Vertices == null || br.Vertices.Count < 2) continue;
                    var previewPl = new DbPolyline(br.Vertices.Count);
                    for (int i = 0; i < br.Vertices.Count; i++)
                        previewPl.AddVertexAt(i, new Point2d(br.Vertices[i].X, br.Vertices[i].Y), 0.0, 55.0, 55.0);
                    previewPl.Layer = DuctGeometryBuilder.TagLayer;
                    previewPl.ColorIndex = 4;
                    ents.Add(previewPl);
                }

                ents.Add(new Circle(startPt, Vector3d.ZAxis, 260.0) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 3 });
                ents.Add(new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = startPt + new Vector3d(0, 310.0, 0),
                    TextHeight = 130.0,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = 3,
                    Contents = $"START (FAN) {fanLabel}"
                });

                for (int ei = 0; ei < leafEnds.Count; ei++)
                {
                    Point3d ePt = leafEnds[ei];
                    string eLbl = leafEnds.Count > 1 ? $"END #{ei + 1} {fanLabel}" : $"END {fanLabel}";
                    ents.Add(new Circle(ePt, Vector3d.ZAxis, 220.0) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 2 });
                    ents.Add(new MText
                    {
                        Layer = DuctGeometryBuilder.TagLayer,
                        Location = ePt + new Vector3d(0, 270.0, 0),
                        TextHeight = 115.0,
                        Attachment = AttachmentPoint.BottomCenter,
                        ColorIndex = 2,
                        Contents = eLbl
                    });
                }

                foreach (Entity e in ents)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    fan.TempMarkerIds.Add(e.ObjectId);
                }
                tr.Commit();
            }
        }

        private bool PickStartAndEndForFan(Database db, Editor ed, AutoFanUnitState fan, AutoDuctSystemMode mode)
        {
            string prefix = AutoDuctHydraulicEngine.GetFanPrefix(mode);
            string fanLabel = $"{prefix}-{fan.FanNumber:00}";

            PromptPointResult pStart = ed.GetPoint(
                $"\n[{fanLabel} | {fan.AssignedAreaM2:0.0} m²] Pick Duct START Point — Fan Location (نقطة بداية مروحة {fan.FanNumber}): ");
            if (pStart.Status != PromptStatus.OK) return false;
            Point3d startPt = new Point3d(pStart.Value.X, pStart.Value.Y, 0.0);

            var endOpts = new PromptPointOptions(
                $"\n[{fanLabel}] Pick Duct END Point (نقطة نهاية صاج مروحة {fan.FanNumber}): ")
            {
                BasePoint = startPt,
                UseBasePoint = true
            };
            PromptPointResult pEnd = ed.GetPoint(endOpts);
            if (pEnd.Status != PromptStatus.OK) return false;
            Point3d endPt = new Point3d(pEnd.Value.X, pEnd.Value.Y, 0.0);

            fan.CustomPathVertices.Clear();
            fan.CustomRawPolylines.Clear();
            fan.HasCustomRootHint = false;
            fan.StartPt = startPt;
            fan.EndPt = endPt;
            fan.HasPath = true;

            // رسم علامات مؤقتة توضح بداية ونهاية هذه المروحة أثناء تحديد باقي المراوح
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EraseMarkersInTx(tr, fan.TempMarkerIds);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                var cStart = new Circle(startPt, Vector3d.ZAxis, 220.0) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 3 };
                var cEnd = new Circle(endPt, Vector3d.ZAxis, 220.0) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 2 };
                var guide = new Line(startPt, endPt) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = 8 };
                var tStart = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer, Location = startPt + new Vector3d(0, 260.0, 0),
                    TextHeight = 115.0, Attachment = AttachmentPoint.BottomCenter, ColorIndex = 3, Contents = $"START {fanLabel}"
                };
                var tEnd = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer, Location = endPt + new Vector3d(0, 260.0, 0),
                    TextHeight = 115.0, Attachment = AttachmentPoint.BottomCenter, ColorIndex = 2, Contents = $"END {fanLabel}"
                };

                Entity[] ents = { cStart, cEnd, guide, tStart, tEnd };
                foreach (Entity e in ents)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    fan.TempMarkerIds.Add(e.ObjectId);
                }
                tr.Commit();
            }

            ed.WriteMessage($"\n[{fanLabel}] Start & End points saved.");
            return true;
        }

        private void EraseAllTempMarkers(Database db, List<AutoFanUnitState> fans)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (var f in fans)
                    EraseMarkersInTx(tr, f.TempMarkerIds);
                tr.Commit();
            }
        }

        private static void EraseMarkersInTx(Transaction tr, List<ObjectId> ids)
        {
            foreach (ObjectId id in ids)
            {
                if (!id.IsNull && !id.IsErased)
                {
                    var e = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                    e?.Erase();
                }
            }
            ids.Clear();
        }

        private void CommitAllFanNetworks(
            Database db,
            List<Point2d> spacePoly,
            List<AutoDuctDesignResult> fanResults,
            MultiFanSessionSettings cfg)
        {
            // ضمان وجود كل الطبقات داخل الدالة نفسها كحماية إضافية
            AutoDuctHydraulicEngine.EnsureAllAutoDuctLayers(db);

            SprinklerPolygonCalculator.GetBounds(spacePoly, out double minX, out double minY, out double maxX, out double maxY);
            Point3d spaceCenter = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (var res in fanResults)
                {
                    if (res.Segments == null || res.Segments.Count == 0) continue;
                    CommitSingleFanInTransaction(tr, db, space, spaceCenter, res, cfg);
                }

                if (cfg.InsertSummarySchedule && fanResults.Count > 0)
                {
                    InsertMultiFanScheduleTable(tr, space, new Point3d(maxX + 650.0, maxY, 0.0), fanResults, cfg.BopMm);
                }

                tr.Commit();
            }
        }

        private class CommittedDuctSegRecord
        {
            public AutoDuctRunSegment Segment;
            public DuctSegmentData DuctData;
            public bool HasTransitionAtStart;
        }

        private void CommitSingleFanInTransaction(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Point3d spaceCenter,
            AutoDuctDesignResult res,
            MultiFanSessionSettings cfg)
        {
            if (res.TreeBranches != null && res.TreeBranches.Count > 1)
            {
                CommitBranchingTreeFanInTransaction(tr, db, space, spaceCenter, res, cfg);
                return;
            }

            double bopMm = cfg.BopMm;
            bool placeFan = cfg.PlaceFanAtStart;
            bool placeDampers = cfg.PlaceFsdAndVcd;
            bool placeTakeoffAndVcd = cfg.PlaceGrilleTakeoffAndDamper;
            double reducerOffsetMm = Math.Max(50.0, cfg.ReducerOffsetFromGrilleMm);

            DuctSegmentData prevSeg = null;
            double radiusFactor = 1.0;
            var committedRecs = new List<CommittedDuctSegRecord>();

            // -----------------------------------------------------------------
            // المرحلة 1: رسم الصاج الرئيسي والأكواع والمساليب (مع قصّ الصاج بدقة عند كل كوع)
            // -----------------------------------------------------------------
            for (int i = 0; i < res.Segments.Count; i++)
            {
                var seg = res.Segments[i];
                RoutingStepGeometry geom = DuctGeometryBuilder.BuildStep(
                    seg.StartPt, seg.EndPt, seg.WidthMm, seg.HeightMm, radiusFactor, prevSeg, isPreview: false);

                if (geom.HasElbow && prevSeg != null)
                    TrimPrevDuctSegment(tr, prevSeg, geom.ElbowStartT1);

                foreach (Entity e in geom.ElbowEntities)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }
                foreach (Entity e in geom.TransitionEntities)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                if (geom.StraightLeft != null && geom.StraightRight != null && geom.StraightCenter != null)
                {
                    space.AppendEntity(geom.StraightLeft);
                    tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);
                    space.AppendEntity(geom.StraightRight);
                    tr.AddNewlyCreatedDBObject(geom.StraightRight, true);
                    space.AppendEntity(geom.StraightCenter);
                    tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                    Vector3d flowDir = (seg.EndPt - seg.StartPt).GetNormal();
                    DuctXDataHelper.AttachDuctData(
                        tr, db, geom.StraightCenter, geom.StraightLeft, geom.StraightRight,
                        seg.WidthMm, seg.HeightMm, bopMm, flowDir);
                    DuctExtraXDataHelper.AttachCfmData(tr, db, geom.StraightCenter, seg.AirflowCfm, seg.VelocityMs);

                    MText tag = DuctGeometryBuilder.CreateDuctTag(
                        geom.StraightStartPt, geom.StraightEndPt, seg.WidthMm, seg.HeightMm, bopMm);
                    tag.Contents = $"{res.FanTag}: {seg.WidthMm:0}x{seg.HeightMm:0} | BOP +{bopMm:0}\\P{seg.AirflowCfm:0} CFM | V={seg.VelocityMs:0.0} m/s";
                    space.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);

                    var curData = new DuctSegmentData
                    {
                        ActualStartPt = geom.StraightStartPt,
                        EndPt = geom.StraightEndPt,
                        Direction = flowDir,
                        Width = seg.WidthMm,
                        Height = seg.HeightMm,
                        Bop = bopMm,
                        LeftLineId = geom.StraightLeft.ObjectId,
                        RightLineId = geom.StraightRight.ObjectId,
                        CenterLineId = geom.StraightCenter.ObjectId,
                        TagId = tag.ObjectId
                    };

                    committedRecs.Add(new CommittedDuctSegRecord
                    {
                        Segment = seg,
                        DuctData = curData,
                        HasTransitionAtStart = geom.HasTransition
                    });

                    prevSeg = curData;

                    // الدامبر الرئيسي عند مخرج المروحة (FSD لدخان أو VCD لهواء نقي)
                    if (i == 0 && placeDampers && geom.StraightStartPt.DistanceTo(geom.StraightEndPt) > 450.0)
                    {
                        DamperType dType = res.SystemMode == AutoDuctSystemMode.SmokeExtract ? DamperType.FSD : DamperType.VCD;
                        Point3d dPt = geom.StraightStartPt + flowDir * 280.0;
                        double dRot = Math.Atan2(flowDir.Y, flowDir.X);
                        string dBlkName = $"HVAC_{dType}_REAL_{seg.WidthMm:0}";
                        ObjectId dDefId = DuctTerminalsCommands.GetOrCreateBlock(
                            tr, db, dBlkName,
                            () => DamperGeometryBuilder.BuildLocalGeometry(dType, seg.WidthMm, isPreview: false));
                        var dRef = new BlockReference(dPt, dDefId)
                        {
                            Rotation = dRot,
                            Layer = dType == DamperType.VCD ? DamperGeometryBuilder.VcdLayer : DamperGeometryBuilder.FireDamperLayer
                        };
                        space.AppendEntity(dRef);
                        tr.AddNewlyCreatedDBObject(dRef, true);
                        AccessoryXDataHelper.AttachDamperMetadata(tr, db, dRef, dType, seg.WidthMm, seg.HeightMm, bopMm);
                    }
                }
            }

            // غطاء نهاية الصاج (End Cap)
            if (prevSeg != null)
            {
                Vector3d endPerp = DuctGeometryBuilder.Perp2D(prevSeg.Direction) * (prevSeg.Width / 2.0);
                var endCap = new Line(prevSeg.EndPt + endPerp, prevSeg.EndPt - endPerp)
                {
                    Layer = DuctGeometryBuilder.WallLayer
                };
                space.AppendEntity(endCap);
                tr.AddNewlyCreatedDBObject(endCap, true);
            }

            // -----------------------------------------------------------------
            // المرحلة 2: رسم تفريعات الجريلات بدقة بعد قصّ الأكواع والمساليب:
            //   • مسافة 25 سم (250مم) بالضبط من الجريلة حتى بداية مسلوب الصاج الرئيسي (أو الكوع/الغطاء)
            //   • لكل جريلة: مسلوب Take-Off (45° Shoe) ← دامبر VCD ← الجريلة
            // -----------------------------------------------------------------
            int grilleSerial = 0;
            for (int rIdx = 0; rIdx < committedRecs.Count; rIdx++)
            {
                var rec = committedRecs[rIdx];
                var seg = rec.Segment;
                if (!seg.HasGrilleAtEnd) continue;

                Point3d sPt = rec.DuctData.ActualStartPt;
                Point3d ePt = rec.DuctData.EndPt;
                Vector3d flowDir = rec.DuctData.Direction;
                double availLen = sPt.DistanceTo(ePt);
                if (availLen < 120.0) continue;

                double neckW = Math.Max(150.0, res.GrilleWidthMm);
                double shoeFlare = placeTakeoffAndVcd ? Math.Min(150.0, Math.Max(100.0, neckW * 0.25)) : 0.0;

                // وضع الحافة الخلفية لرقبة الجريلة على بُعد 250 مم (25 سم) بالضبط قبل نهاية القطعة (= بداية مسلوب الصاج الرئيسي)
                double desiredCenterFromEnd = reducerOffsetMm + (neckW * 0.5);
                double minCenterFromStart = (neckW * 0.5) + shoeFlare + 30.0;
                double centerFromEnd;

                if (availLen >= desiredCenterFromEnd + minCenterFromStart)
                {
                    centerFromEnd = desiredCenterFromEnd;
                }
                else if (availLen >= neckW + shoeFlare + 60.0)
                {
                    centerFromEnd = Math.Max((neckW * 0.5) + 30.0, availLen - minCenterFromStart);
                }
                else
                {
                    centerFromEnd = availLen * 0.5;
                    shoeFlare = Math.Min(shoeFlare, Math.Max(40.0, (availLen - neckW) * 0.45));
                }

                Point3d gAxisPt = ePt - flowDir * centerFromEnd;

                Vector3d perp = DuctGeometryBuilder.Perp2D(flowDir);
                bool faceNeg;
                switch (cfg.GrilleSideMode)
                {
                    case GrilleBranchSideMode.LeftOfPath:
                        faceNeg = false;
                        break;
                    case GrilleBranchSideMode.RightOfPath:
                        faceNeg = true;
                        break;
                    case GrilleBranchSideMode.Alternating:
                        faceNeg = (grilleSerial % 2 == 1);
                        break;
                    default:
                        faceNeg = (spaceCenter - gAxisPt).DotProduct(perp) < 0.0;
                        break;
                }
                grilleSerial++;

                Vector3d outward = faceNeg ? -perp : perp;
                double baseAng = Math.Atan2(flowDir.Y, flowDir.X);
                double gRot = faceNeg ? (baseAng + Math.PI) : baseAng;
                Point3d wallPt = gAxisPt + outward * (seg.WidthMm * 0.5);

                Point3d grilleMountPt = wallPt;

                if (placeTakeoffAndVcd)
                {
                    // ① مسلوب Take-Off بزاوية 45° (SMACNA 45° Tapered Shoe Take-Off) على جدار الصاج الرئيسي
                    double takeoffLen = Math.Max(140.0, shoeFlare);
                    Point3d takeoffOutPt = wallPt + outward * takeoffLen;

                    Point3d upBase = wallPt - flowDir * (neckW * 0.5 + shoeFlare);
                    Point3d dnBase = wallPt + flowDir * (neckW * 0.5);
                    Point3d upOut = takeoffOutPt - flowDir * (neckW * 0.5);
                    Point3d dnOut = takeoffOutPt + flowDir * (neckW * 0.5);

                    var lnShoeSlant = new Line(upBase, upOut) { Layer = DuctGeometryBuilder.WallLayer };
                    var lnShoeStraight = new Line(dnBase, dnOut) { Layer = DuctGeometryBuilder.WallLayer };
                    var lnShoeFlange = new Line(upOut, dnOut) { Layer = DuctGeometryBuilder.WallLayer };
                    var lnShoeBase = new Line(upBase, dnBase) { Layer = DuctGeometryBuilder.WallLayer };

                    // ② رقبة الدامبر المستقيمة بعد الـ Take-Off + بلوك VCD Damper
                    double vcdCasingHalf = Math.Max(32.0, Math.Min(neckW * 0.14, 65.0));
                    double damperNeckLen = Math.Max(180.0, (vcdCasingHalf * 2.0) + 90.0);
                    grilleMountPt = takeoffOutPt + outward * damperNeckLen;

                    Point3d upGrille = grilleMountPt - flowDir * (neckW * 0.5);
                    Point3d dnGrille = grilleMountPt + flowDir * (neckW * 0.5);

                    var lnNeckUp = new Line(upOut, upGrille) { Layer = DuctGeometryBuilder.WallLayer };
                    var lnNeckDn = new Line(dnOut, dnGrille) { Layer = DuctGeometryBuilder.WallLayer };
                    var lnBranchCl = new Line(gAxisPt, grilleMountPt) { Layer = DuctGeometryBuilder.CenterLayer };

                    Entity[] branchEnts = { lnShoeSlant, lnShoeStraight, lnShoeFlange, lnShoeBase, lnNeckUp, lnNeckDn, lnBranchCl };
                    foreach (Entity be in branchEnts)
                    {
                        space.AppendEntity(be);
                        tr.AddNewlyCreatedDBObject(be, true);
                    }

                    // إدراج دامبر VCD مضبوط المقاس (neckW) في منتصف الرقبة بعد الـ Take-Off مباشرة
                    Point3d damperPt = takeoffOutPt + outward * (damperNeckLen * 0.5);
                    double damperRot = Math.Atan2(outward.Y, outward.X);
                    string vcdBlkName = $"HVAC_VCD_REAL_{neckW:0}";
                    ObjectId vcdDefId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, vcdBlkName,
                        () => DamperGeometryBuilder.BuildLocalGeometry(DamperType.VCD, neckW, isPreview: false));

                    var vcdRef = new BlockReference(damperPt, vcdDefId)
                    {
                        Rotation = damperRot,
                        Layer = DamperGeometryBuilder.VcdLayer
                    };
                    space.AppendEntity(vcdRef);
                    tr.AddNewlyCreatedDBObject(vcdRef, true);
                    AccessoryXDataHelper.AttachDamperMetadata(tr, db, vcdRef, DamperType.VCD, neckW, res.GrilleHeightMm, bopMm);
                }

                // ③ الجريلة الجانبية الواقعية (SMG أو SAG) بعد الدامبر مباشرة
                string gBlkName = $"HVAC_SG_REAL_{res.GrilleType}_{res.GrilleWidthMm:0}";
                ObjectId gDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, gBlkName,
                    () => RealisticHvacBlocksBuilder.BuildRealisticSideGrilleLocal(res.GrilleType, res.GrilleWidthMm, isPreview: false));

                var gRef = new BlockReference(grilleMountPt, gDefId)
                {
                    Rotation = gRot,
                    Layer = res.SystemMode == AutoDuctSystemMode.SmokeExtract
                        ? TerminalsAndEquipBuilder.SmokeEquipLayer
                        : TerminalsAndEquipBuilder.GrilleLayer
                };
                space.AppendEntity(gRef);
                tr.AddNewlyCreatedDBObject(gRef, true);

                TerminalEquipXDataHelper.AttachTerminalData(
                    tr, db, gRef, "SIDE_GRILLE", res.GrilleType.ToString(),
                    res.GrilleWidthMm, res.GrilleHeightMm, seg.GrilleCfm, bopMm);

                double tagAng = baseAng;
                if (tagAng > Math.PI / 2.0 || tagAng <= -Math.PI / 2.0) tagAng += Math.PI;
                string vcdSuffix = placeTakeoffAndVcd ? " + VCD" : "";
                var gTag = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = grilleMountPt + outward * 380.0,
                    Rotation = tagAng,
                    TextHeight = 92.0,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Contents = $"{res.GrilleType} {res.GrilleWidthMm:0}x{res.GrilleHeightMm:0}{vcdSuffix}\\P{seg.GrilleCfm:0} CFM | V={res.GrilleFaceVelMs:0.0} m/s"
                };
                space.AppendEntity(gTag);
                tr.AddNewlyCreatedDBObject(gTag, true);
            }

            // وضع بلوك المروحة / وحدة المناولة عند بداية المسار
            if (placeFan && res.Segments.Count > 0)
            {
                var firstSeg = res.Segments[0];
                Vector3d dir0 = (firstSeg.EndPt - firstSeg.StartPt).GetNormal();
                double rotRad = Math.Atan2(dir0.Y, dir0.X);

                bool isSmoke = res.SystemMode == AutoDuctSystemMode.SmokeExtract;
                bool isPress = res.SystemMode == AutoDuctSystemMode.Pressurization;
                double eqLen = isSmoke
                    ? Math.Min(2200.0, Math.Max(1350.0, firstSeg.WidthMm * 1.35))
                    : (isPress
                        ? Math.Min(2400.0, Math.Max(1500.0, firstSeg.WidthMm * 1.45))
                        : Math.Min(3400.0, Math.Max(2200.0, firstSeg.WidthMm * 1.90)));
                double eqWid = isSmoke
                    ? Math.Min(1850.0, Math.Max(1050.0, firstSeg.WidthMm * 1.25))
                    : (isPress
                        ? Math.Min(1850.0, Math.Max(1150.0, firstSeg.WidthMm * 1.30))
                        : Math.Min(2100.0, Math.Max(1300.0, firstSeg.WidthMm * 1.35)));
                double stub = 160.0;

                // وصلة القماش المرنة داخل كل بلوك تنتهي بالضبط عند x = +eqLen/2 + stub وبعرض firstSeg.WidthMm
                Point3d fanCenter = firstSeg.StartPt - dir0 * (eqLen * 0.5 + stub);
                double fanBlockRot = rotRad;

                string typeCode = isSmoke ? "SEF" : (isPress ? "PF" : "FAHU");
                string blkName = $"HVAC_EQ_REAL_{typeCode}_{eqLen:0}x{eqWid:0}_D{firstSeg.WidthMm:0}";
                double capturedDuctW = firstSeg.WidthMm;
                ObjectId fanDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, blkName,
                    () => isSmoke
                        ? RealisticHvacBlocksBuilder.BuildRealisticSmokeExtractFanLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)
                        : (isPress
                            ? RealisticHvacBlocksBuilder.BuildRealisticPressurizationFanLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)
                            : RealisticHvacBlocksBuilder.BuildRealisticFahuLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)));

                var fanRef = new BlockReference(fanCenter, fanDefId)
                {
                    Rotation = fanBlockRot,
                    Layer = isSmoke ? TerminalsAndEquipBuilder.SmokeEquipLayer : TerminalsAndEquipBuilder.HvacEquipLayer
                };
                space.AppendEntity(fanRef);
                tr.AddNewlyCreatedDBObject(fanRef, true);

                TerminalEquipXDataHelper.AttachEquipmentData(tr, db, fanRef, typeCode, res.FanTag, eqLen, eqWid, res.RunCfm);

                Vector3d tagOffset = DuctGeometryBuilder.Perp2D(dir0) * (eqWid * 0.5 + 290.0);
                var fanMText = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = fanCenter + tagOffset,
                    TextHeight = 135.0,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Contents = $"{res.FanTag} ({res.AssignedAreaM2:0.0} m²)\\P{res.RunCfm:0} CFM @ {res.TotalEspPa:0} Pa ({res.TotalEspInWg:0.00} in.wg) ESP"
                };
                space.AppendEntity(fanMText);
                tr.AddNewlyCreatedDBObject(fanMText, true);
            }
        }

        private void CommitBranchingTreeFanInTransaction(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Point3d spaceCenter,
            AutoDuctDesignResult res,
            MultiFanSessionSettings cfg)
        {
            double bopMm = cfg.BopMm;
            bool placeFan = cfg.PlaceFanAtStart;
            bool placeDampers = cfg.PlaceFsdAndVcd;
            bool placeTakeoffAndVcd = cfg.PlaceGrilleTakeoffAndDamper;
            double reducerOffsetMm = Math.Max(50.0, cfg.ReducerOffsetFromGrilleMm);

            var branches = res.TreeBranches;
            var branchStartOverride = new Dictionary<int, Point3d>();
            var branchInitPrevSeg = new Dictionary<int, DuctSegmentData>();
            var branchGrilleEndGuard = new Dictionary<int, double>();
            int grilleSerial = 0;

            // ترتيب BFS من الجذع الرئيسي إلى الفروع النهائية حتى يُرسم الجذع ومسالبه أولاً ثم تخرج منه الفروع بنظافة
            var visited = new HashSet<int>();
            var drawOrder = new List<int>();
            var q = new Queue<int>();
            foreach (var rb in branches.Where(b0 => b0.ParentBranchId < 0))
            {
                if (visited.Add(rb.BranchId)) q.Enqueue(rb.BranchId);
            }
            while (q.Count > 0)
            {
                int id0 = q.Dequeue();
                drawOrder.Add(id0);
                foreach (int cid in branches[id0].ChildBranchIds)
                {
                    if (visited.Add(cid)) q.Enqueue(cid);
                }
            }

            for (int ordIdx = 0; ordIdx < drawOrder.Count; ordIdx++)
            {
                var br = branches[drawOrder[ordIdx]];
                if (br.Segments == null || br.Segments.Count == 0) continue;

                bool isRoot = br.ParentBranchId < 0;
                bool hasChildren = br.ChildBranchIds != null && br.ChildBranchIds.Count > 0;

                // تجهيز نسخ قابلة للتعديل من نقاط البداية والنهاية لهذا الفرع حتى لا تتداخل مع وصلة الـ Take-Off عند التفرّع
                var segStarts = new List<Point3d>(br.Segments.Count);
                var segEnds = new List<Point3d>(br.Segments.Count);
                foreach (var s0 in br.Segments)
                {
                    segStarts.Add(s0.StartPt);
                    segEnds.Add(s0.EndPt);
                }

                // قص بداية الفرع إذا كان متفرعاً بـ 45° Shoe Take-Off من جدار الجذع الأب
                if (branchStartOverride.TryGetValue(br.BranchId, out Point3d forcedStart))
                {
                    Vector3d firstDir = (segEnds[0] - segStarts[0]).GetNormal();
                    double availFirst = segStarts[0].DistanceTo(segEnds[0]);
                    double shiftDist = (forcedStart - segStarts[0]).DotProduct(firstDir);
                    if (shiftDist > 10.0 && shiftDist < availFirst - 80.0)
                    {
                        segStarts[0] = forcedStart;
                    }
                    else if (shiftDist >= availFirst - 80.0 && br.Segments.Count > 1)
                    {
                        // إذا كان أول مقطع أقصر من مسافة الـ Take-Off نضبطه ليبقى نظيفاً
                        segStarts[0] = segEnds[0] - firstDir * Math.Min(availFirst * 0.5, 80.0);
                    }
                }

                // تجهيز نقطة التفرّع في نهاية هذا الفرع (Bullhead Double-Shoe End Cap أو Straight-Through Tee)
                AutoDuctTreeBranchPlan straightChild = null;
                var sideChildren = new List<AutoDuctTreeBranchPlan>();
                Point3d juncPt = segEnds[segEnds.Count - 1];
                Vector3d trunkEndDir = (segEnds[segEnds.Count - 1] - segStarts[segEnds.Count - 1]).GetNormal();
                double trunkEndW = br.Segments[br.Segments.Count - 1].WidthMm;
                double maxSideW = 0.0;
                double maxShoeFlare = 0.0;

                if (hasChildren)
                {
                    foreach (int cid in br.ChildBranchIds)
                    {
                        var cb = branches[cid];
                        if (cb.IsStraightContinuation && straightChild == null)
                            straightChild = cb;
                        else
                            sideChildren.Add(cb);
                    }

                    foreach (var scb in sideChildren)
                    {
                        double sw = Math.Max(150.0, scb.StartWidthMm);
                        if (sw > maxSideW) maxSideW = sw;
                        double sf = Math.Min(250.0, Math.Max(140.0, sw * 0.25));
                        if (sf > maxShoeFlare) maxShoeFlare = sf;
                    }

                    if (straightChild == null && sideChildren.Count > 0)
                    {
                        // حالة Bullhead / 1 بداية و 2 نهايات (مطابقة تماماً لصورة التفصيلة المرجعية):
                        // يمتد الجذع الرئيسي لما بعد الحافة السفلية لأعرض فرع بـ 160مم ويُغلق بغطاء نهاية End Cap مزدوج!
                        double capLip = 160.0;
                        double extDist = (maxSideW * 0.5) + capLip;
                        segEnds[segEnds.Count - 1] = juncPt + trunkEndDir * extDist;
                        branchGrilleEndGuard[br.BranchId] = extDist + (maxSideW * 0.5) + maxShoeFlare + reducerOffsetMm;
                    }
                    else if (straightChild != null && sideChildren.Count > 0)
                    {
                        // حالة Straight-Through Tee: يستمر الجذع بكامل عرضه لـ 25سم بعد الفرع الجانبي ثم يبدأ المسلوب
                        double scFirstLen = (straightChild.Segments != null && straightChild.Segments.Count > 0)
                            ? straightChild.Segments[0].StartPt.DistanceTo(straightChild.Segments[0].EndPt)
                            : 1000.0;
                        double extDist = Math.Min((maxSideW * 0.5) + reducerOffsetMm, Math.Max(120.0, scFirstLen * 0.45));
                        Point3d straightResumePt = juncPt + trunkEndDir * extDist;
                        segEnds[segEnds.Count - 1] = straightResumePt;
                        branchStartOverride[straightChild.BranchId] = straightResumePt;
                        branchGrilleEndGuard[br.BranchId] = extDist + (maxSideW * 0.5) + maxShoeFlare + 150.0;
                    }
                }

                // رسم مقاطع هذا الفرع (المرحلة 1)
                DuctSegmentData prevSeg = null;
                if (branchInitPrevSeg.TryGetValue(br.BranchId, out DuctSegmentData initPrev))
                    prevSeg = initPrev;

                double radiusFactor = 1.0;
                var committedRecs = new List<CommittedDuctSegRecord>();

                for (int i = 0; i < br.Segments.Count; i++)
                {
                    var seg = br.Segments[i];
                    Point3d pA = segStarts[i];
                    Point3d pB = segEnds[i];
                    if (pA.DistanceTo(pB) < 40.0) continue;

                    RoutingStepGeometry geom = DuctGeometryBuilder.BuildStep(
                        pA, pB, seg.WidthMm, seg.HeightMm, radiusFactor, prevSeg, isPreview: false);

                    if (geom.HasElbow && prevSeg != null)
                        TrimPrevDuctSegment(tr, prevSeg, geom.ElbowStartT1);

                    foreach (Entity e in geom.ElbowEntities)
                    {
                        space.AppendEntity(e);
                        tr.AddNewlyCreatedDBObject(e, true);
                    }
                    foreach (Entity e in geom.TransitionEntities)
                    {
                        space.AppendEntity(e);
                        tr.AddNewlyCreatedDBObject(e, true);
                    }

                    if (geom.StraightLeft != null && geom.StraightRight != null && geom.StraightCenter != null)
                    {
                        space.AppendEntity(geom.StraightLeft);
                        tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);
                        space.AppendEntity(geom.StraightRight);
                        tr.AddNewlyCreatedDBObject(geom.StraightRight, true);
                        space.AppendEntity(geom.StraightCenter);
                        tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                        Vector3d flowDir = (pB - pA).GetNormal();
                        DuctXDataHelper.AttachDuctData(
                            tr, db, geom.StraightCenter, geom.StraightLeft, geom.StraightRight,
                            seg.WidthMm, seg.HeightMm, bopMm, flowDir);
                        DuctExtraXDataHelper.AttachCfmData(tr, db, geom.StraightCenter, seg.AirflowCfm, seg.VelocityMs);

                        MText tag = DuctGeometryBuilder.CreateDuctTag(
                            geom.StraightStartPt, geom.StraightEndPt, seg.WidthMm, seg.HeightMm, bopMm);
                        tag.Contents = $"{res.FanTag}: {seg.WidthMm:0}x{seg.HeightMm:0} | BOP +{bopMm:0}\\P{seg.AirflowCfm:0} CFM | V={seg.VelocityMs:0.0} m/s";
                        space.AppendEntity(tag);
                        tr.AddNewlyCreatedDBObject(tag, true);

                        var curData = new DuctSegmentData
                        {
                            ActualStartPt = geom.StraightStartPt,
                            EndPt = geom.StraightEndPt,
                            Direction = flowDir,
                            Width = seg.WidthMm,
                            Height = seg.HeightMm,
                            Bop = bopMm,
                            LeftLineId = geom.StraightLeft.ObjectId,
                            RightLineId = geom.StraightRight.ObjectId,
                            CenterLineId = geom.StraightCenter.ObjectId,
                            TagId = tag.ObjectId
                        };

                        committedRecs.Add(new CommittedDuctSegRecord
                        {
                            Segment = seg,
                            DuctData = curData,
                            HasTransitionAtStart = geom.HasTransition
                        });
                        prevSeg = curData;

                        // الدامبر الرئيسي عند مخرج المروحة (على الجذع الأول فقط)
                        if (isRoot && i == 0 && placeDampers && geom.StraightStartPt.DistanceTo(geom.StraightEndPt) > 450.0)
                        {
                            DamperType dType = res.SystemMode == AutoDuctSystemMode.SmokeExtract ? DamperType.FSD : DamperType.VCD;
                            Point3d dPt = geom.StraightStartPt + flowDir * 280.0;
                            double dRot = Math.Atan2(flowDir.Y, flowDir.X);
                            string dBlkName = $"HVAC_{dType}_REAL_{seg.WidthMm:0}";
                            ObjectId dDefId = DuctTerminalsCommands.GetOrCreateBlock(
                                tr, db, dBlkName,
                                () => DamperGeometryBuilder.BuildLocalGeometry(dType, seg.WidthMm, isPreview: false));
                            var dRef = new BlockReference(dPt, dDefId)
                            {
                                Rotation = dRot,
                                Layer = dType == DamperType.VCD ? DamperGeometryBuilder.VcdLayer : DamperGeometryBuilder.FireDamperLayer
                            };
                            space.AppendEntity(dRef);
                            tr.AddNewlyCreatedDBObject(dRef, true);
                            AccessoryXDataHelper.AttachDamperMetadata(tr, db, dRef, dType, seg.WidthMm, seg.HeightMm, bopMm);
                        }
                    }
                }

                // رسم غطاء النهاية المزدوج (End Cap) عند نهاية الفرع النهائي أو نهاية الجذع في Bullhead Tee
                if (prevSeg != null && straightChild == null)
                {
                    DrawDoubleLineEndCap(tr, space, prevSeg.EndPt, prevSeg.Direction, prevSeg.Width);
                }
                else if (prevSeg != null && straightChild != null)
                {
                    branchInitPrevSeg[straightChild.BranchId] = prevSeg;
                }

                // رسم مساليب التفرّع الجانبي 45° (Tapered Shoe Take-Offs) لكل فرع جانبي يخرج من هذا الجذع
                foreach (var scb in sideChildren)
                {
                    if (scb.Vertices == null || scb.Vertices.Count < 2) continue;
                    Vector3d rawBrDir = (scb.Vertices[1] - scb.Vertices[0]).GetNormal();
                    Vector3d trunkPerp = DuctGeometryBuilder.Perp2D(trunkEndDir);
                    double sideDot = rawBrDir.DotProduct(trunkPerp);
                    Vector3d outSideDir = sideDot >= 0.0 ? trunkPerp : -trunkPerp;

                    double childW = Math.Max(150.0, scb.StartWidthMm);
                    double childFirstLen = scb.Vertices[0].DistanceTo(scb.Vertices[1]);
                    double shoeFlare = Math.Min(250.0, Math.Max(140.0, childW * 0.25));
                    double takeoffLen = Math.Min(280.0, Math.Max(170.0, shoeFlare * 1.15));

                    // حماية لو كان الفرع الجانبي قصيراً جداً
                    double maxAllowedOut = Math.Max(80.0, childFirstLen - (trunkEndW * 0.5) - 120.0);
                    if (takeoffLen > maxAllowedOut)
                    {
                        takeoffLen = maxAllowedOut;
                        shoeFlare = Math.Min(shoeFlare, takeoffLen);
                    }

                    Point3d wallPt = juncPt + outSideDir * (trunkEndW * 0.5);
                    Point3d outPt = wallPt + outSideDir * takeoffLen;

                    DrawMainBranchShoeTakeoff45(tr, space, juncPt, wallPt, outPt, trunkEndDir, outSideDir, childW, shoeFlare);
                    branchStartOverride[scb.BranchId] = outPt;
                }

                // رسم تفريعات الجريلات (المرحلة 2) على هذا الفرع مع احترام مسافة 25 سم قبل مسلوب الصاج وحماية التفرّع
                double extraEndGuard = branchGrilleEndGuard.TryGetValue(br.BranchId, out double egVal) ? egVal : 0.0;
                CommitGrillesForCommittedBranch(
                    tr, db, space, spaceCenter, res, cfg, committedRecs,
                    placeTakeoffAndVcd, reducerOffsetMm, extraEndGuard, ref grilleSerial);
            }

            // وضع بلوك المروحة / وحدة المناولة الواقعية عند بداية الجذع الرئيسي
            if (placeFan && res.Segments.Count > 0)
            {
                PlaceRealisticFanBlockAtStart(tr, db, space, res, res.Segments[0]);
            }
        }

        private static void DrawDoubleLineEndCap(
            Transaction tr, BlockTableRecord space, Point3d endPt, Vector3d flowDir, double widthMm)
        {
            Vector3d endPerp = DuctGeometryBuilder.Perp2D(flowDir) * (widthMm * 0.5);
            var capOuter = new Line(endPt + endPerp, endPt - endPerp) { Layer = DuctGeometryBuilder.WallLayer };
            Point3d innerPt = endPt - flowDir * 55.0;
            var capInner = new Line(innerPt + endPerp, innerPt - endPerp) { Layer = DuctGeometryBuilder.WallLayer };
            space.AppendEntity(capOuter); tr.AddNewlyCreatedDBObject(capOuter, true);
            space.AppendEntity(capInner); tr.AddNewlyCreatedDBObject(capInner, true);
        }

        /// <summary>
        /// يرسم مسلوب التفرّع الرئيسي 45° (SMACNA 45° Tapered Shoe Take-Off) من جدار الجذع الرئيسي نحو الفرع الجانبي
        /// مطابق تماماً لتفصيلة الشوب دروينج (ضلع مائل 45° ناحية تدفق المروحة + ضلع مستقيم 90° + فلانشة اتصال نظيفة)
        /// </summary>
        private static void DrawMainBranchShoeTakeoff45(
            Transaction tr, BlockTableRecord space,
            Point3d juncCenter, Point3d wallPt, Point3d outPt,
            Vector3d trunkFlowDir, Vector3d outSideDir,
            double branchWidthMm, double shoeFlareMm)
        {
            double halfBr = branchWidthMm * 0.5;
            Point3d upBase = wallPt - trunkFlowDir * (halfBr + shoeFlareMm);
            Point3d dnBase = wallPt + trunkFlowDir * halfBr;
            Point3d upOut = outPt - trunkFlowDir * halfBr;
            Point3d dnOut = outPt + trunkFlowDir * halfBr;

            Entity[] shoeEnts =
            {
                new Line(upBase, upOut) { Layer = DuctGeometryBuilder.WallLayer },
                new Line(dnBase, dnOut) { Layer = DuctGeometryBuilder.WallLayer },
                new Line(upOut, dnOut) { Layer = DuctGeometryBuilder.WallLayer },
                new Line(juncCenter, outPt) { Layer = DuctGeometryBuilder.CenterLayer }
            };
            foreach (Entity se in shoeEnts)
            {
                space.AppendEntity(se);
                tr.AddNewlyCreatedDBObject(se, true);
            }
        }

        private static void CommitGrillesForCommittedBranch(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Point3d spaceCenter,
            AutoDuctDesignResult res,
            MultiFanSessionSettings cfg,
            List<CommittedDuctSegRecord> committedRecs,
            bool placeTakeoffAndVcd,
            double reducerOffsetMm,
            double lastSegJunctionGuardMm,
            ref int grilleSerial)
        {
            double bopMm = cfg.BopMm;
            for (int rIdx = 0; rIdx < committedRecs.Count; rIdx++)
            {
                var rec = committedRecs[rIdx];
                var seg = rec.Segment;
                if (!seg.HasGrilleAtEnd) continue;

                Point3d sPt = rec.DuctData.ActualStartPt;
                Point3d ePt = rec.DuctData.EndPt;
                Vector3d flowDir = rec.DuctData.Direction;
                double availLen = sPt.DistanceTo(ePt);
                if (availLen < 120.0) continue;

                double neckW = Math.Max(150.0, res.GrilleWidthMm);
                double shoeFlare = placeTakeoffAndVcd ? Math.Min(150.0, Math.Max(100.0, neckW * 0.25)) : 0.0;

                double endOffset = (rIdx == committedRecs.Count - 1 && lastSegJunctionGuardMm > reducerOffsetMm)
                    ? lastSegJunctionGuardMm
                    : reducerOffsetMm;

                double desiredCenterFromEnd = endOffset + (neckW * 0.5);
                double minCenterFromStart = (neckW * 0.5) + shoeFlare + 30.0;
                double centerFromEnd;

                if (availLen >= desiredCenterFromEnd + minCenterFromStart)
                {
                    centerFromEnd = desiredCenterFromEnd;
                }
                else if (availLen >= neckW + shoeFlare + 60.0)
                {
                    centerFromEnd = Math.Max((neckW * 0.5) + 30.0, availLen - minCenterFromStart);
                }
                else
                {
                    centerFromEnd = availLen * 0.5;
                    shoeFlare = Math.Min(shoeFlare, Math.Max(40.0, (availLen - neckW) * 0.45));
                }

                Point3d gAxisPt = ePt - flowDir * centerFromEnd;

                Vector3d perp = DuctGeometryBuilder.Perp2D(flowDir);
                bool faceNeg;
                switch (cfg.GrilleSideMode)
                {
                    case GrilleBranchSideMode.LeftOfPath:
                        faceNeg = false;
                        break;
                    case GrilleBranchSideMode.RightOfPath:
                        faceNeg = true;
                        break;
                    case GrilleBranchSideMode.Alternating:
                        faceNeg = (grilleSerial % 2 == 1);
                        break;
                    default:
                        faceNeg = (spaceCenter - gAxisPt).DotProduct(perp) < 0.0;
                        break;
                }
                grilleSerial++;

                Vector3d outward = faceNeg ? -perp : perp;
                double baseAng = Math.Atan2(flowDir.Y, flowDir.X);
                double gRot = faceNeg ? (baseAng + Math.PI) : baseAng;
                Point3d wallPt = gAxisPt + outward * (seg.WidthMm * 0.5);
                Point3d grilleMountPt = wallPt;

                if (placeTakeoffAndVcd)
                {
                    double takeoffLen = Math.Max(140.0, shoeFlare);
                    Point3d takeoffOutPt = wallPt + outward * takeoffLen;

                    Point3d upBase = wallPt - flowDir * (neckW * 0.5 + shoeFlare);
                    Point3d dnBase = wallPt + flowDir * (neckW * 0.5);
                    Point3d upOut = takeoffOutPt - flowDir * (neckW * 0.5);
                    Point3d dnOut = takeoffOutPt + flowDir * (neckW * 0.5);

                    double vcdCasingHalf = Math.Max(32.0, Math.Min(neckW * 0.14, 65.0));
                    double damperNeckLen = Math.Max(180.0, (vcdCasingHalf * 2.0) + 90.0);
                    grilleMountPt = takeoffOutPt + outward * damperNeckLen;

                    Point3d upGrille = grilleMountPt - flowDir * (neckW * 0.5);
                    Point3d dnGrille = grilleMountPt + flowDir * (neckW * 0.5);

                    Entity[] branchEnts =
                    {
                        new Line(upBase, upOut) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(dnBase, dnOut) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(upOut, dnOut) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(upBase, dnBase) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(upOut, upGrille) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(dnOut, dnGrille) { Layer = DuctGeometryBuilder.WallLayer },
                        new Line(gAxisPt, grilleMountPt) { Layer = DuctGeometryBuilder.CenterLayer }
                    };
                    foreach (Entity be in branchEnts)
                    {
                        space.AppendEntity(be);
                        tr.AddNewlyCreatedDBObject(be, true);
                    }

                    Point3d damperPt = takeoffOutPt + outward * (damperNeckLen * 0.5);
                    double damperRot = Math.Atan2(outward.Y, outward.X);
                    string vcdBlkName = $"HVAC_VCD_REAL_{neckW:0}";
                    ObjectId vcdDefId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, vcdBlkName,
                        () => DamperGeometryBuilder.BuildLocalGeometry(DamperType.VCD, neckW, isPreview: false));

                    var vcdRef = new BlockReference(damperPt, vcdDefId)
                    {
                        Rotation = damperRot,
                        Layer = DamperGeometryBuilder.VcdLayer
                    };
                    space.AppendEntity(vcdRef);
                    tr.AddNewlyCreatedDBObject(vcdRef, true);
                    AccessoryXDataHelper.AttachDamperMetadata(tr, db, vcdRef, DamperType.VCD, neckW, res.GrilleHeightMm, bopMm);
                }

                string gBlkName = $"HVAC_SG_REAL_{res.GrilleType}_{res.GrilleWidthMm:0}";
                ObjectId gDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, gBlkName,
                    () => RealisticHvacBlocksBuilder.BuildRealisticSideGrilleLocal(res.GrilleType, res.GrilleWidthMm, isPreview: false));

                var gRef = new BlockReference(grilleMountPt, gDefId)
                {
                    Rotation = gRot,
                    Layer = res.SystemMode == AutoDuctSystemMode.SmokeExtract
                        ? TerminalsAndEquipBuilder.SmokeEquipLayer
                        : TerminalsAndEquipBuilder.GrilleLayer
                };
                space.AppendEntity(gRef);
                tr.AddNewlyCreatedDBObject(gRef, true);

                TerminalEquipXDataHelper.AttachTerminalData(
                    tr, db, gRef, "SIDE_GRILLE", res.GrilleType.ToString(),
                    res.GrilleWidthMm, res.GrilleHeightMm, seg.GrilleCfm, bopMm);

                double tagAng = baseAng;
                if (tagAng > Math.PI / 2.0 || tagAng <= -Math.PI / 2.0) tagAng += Math.PI;
                string vcdSuffix = placeTakeoffAndVcd ? " + VCD" : "";
                var gTag = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = grilleMountPt + outward * 380.0,
                    Rotation = tagAng,
                    TextHeight = 92.0,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Contents = $"{res.GrilleType} {res.GrilleWidthMm:0}x{res.GrilleHeightMm:0}{vcdSuffix}\\P{seg.GrilleCfm:0} CFM | V={res.GrilleFaceVelMs:0.0} m/s"
                };
                space.AppendEntity(gTag);
                tr.AddNewlyCreatedDBObject(gTag, true);
            }
        }

        private static void PlaceRealisticFanBlockAtStart(
            Transaction tr, Database db, BlockTableRecord space, AutoDuctDesignResult res, AutoDuctRunSegment firstSeg)
        {
            Vector3d dir0 = (firstSeg.EndPt - firstSeg.StartPt).GetNormal();
            double rotRad = Math.Atan2(dir0.Y, dir0.X);

            bool isSmoke = res.SystemMode == AutoDuctSystemMode.SmokeExtract;
            bool isPress = res.SystemMode == AutoDuctSystemMode.Pressurization;
            double eqLen = isSmoke
                ? Math.Min(2200.0, Math.Max(1350.0, firstSeg.WidthMm * 1.35))
                : (isPress
                    ? Math.Min(2400.0, Math.Max(1500.0, firstSeg.WidthMm * 1.45))
                    : Math.Min(3400.0, Math.Max(2200.0, firstSeg.WidthMm * 1.90)));
            double eqWid = isSmoke
                ? Math.Min(1850.0, Math.Max(1050.0, firstSeg.WidthMm * 1.25))
                : (isPress
                    ? Math.Min(1850.0, Math.Max(1150.0, firstSeg.WidthMm * 1.30))
                    : Math.Min(2100.0, Math.Max(1300.0, firstSeg.WidthMm * 1.35)));
            double stub = 160.0;

            Point3d fanCenter = firstSeg.StartPt - dir0 * (eqLen * 0.5 + stub);
            string typeCode = isSmoke ? "SEF" : (isPress ? "PF" : "FAHU");
            string blkName = $"HVAC_EQ_REAL_{typeCode}_{eqLen:0}x{eqWid:0}_D{firstSeg.WidthMm:0}";
            double capturedDuctW = firstSeg.WidthMm;

            ObjectId fanDefId = DuctTerminalsCommands.GetOrCreateBlock(
                tr, db, blkName,
                () => isSmoke
                    ? RealisticHvacBlocksBuilder.BuildRealisticSmokeExtractFanLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)
                    : (isPress
                        ? RealisticHvacBlocksBuilder.BuildRealisticPressurizationFanLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)
                        : RealisticHvacBlocksBuilder.BuildRealisticFahuLocal(eqLen, eqWid, capturedDuctW, stub, isPreview: false)));

            var fanRef = new BlockReference(fanCenter, fanDefId)
            {
                Rotation = rotRad,
                Layer = isSmoke ? TerminalsAndEquipBuilder.SmokeEquipLayer : TerminalsAndEquipBuilder.HvacEquipLayer
            };
            space.AppendEntity(fanRef);
            tr.AddNewlyCreatedDBObject(fanRef, true);

            TerminalEquipXDataHelper.AttachEquipmentData(tr, db, fanRef, typeCode, res.FanTag, eqLen, eqWid, res.RunCfm);

            Vector3d tagOffset = DuctGeometryBuilder.Perp2D(dir0) * (eqWid * 0.5 + 290.0);
            var fanMText = new MText
            {
                Layer = DuctGeometryBuilder.TagLayer,
                Location = fanCenter + tagOffset,
                TextHeight = 135.0,
                Attachment = AttachmentPoint.MiddleCenter,
                Contents = $"{res.FanTag} ({res.AssignedAreaM2:0.0} m²)\\P{res.RunCfm:0} CFM @ {res.TotalEspPa:0} Pa ({res.TotalEspInWg:0.00} in.wg) ESP"
            };
            space.AppendEntity(fanMText);
            tr.AddNewlyCreatedDBObject(fanMText, true);
        }

        private void TrimPrevDuctSegment(Transaction tr, DuctSegmentData prev, Point3d newEndT1)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(prev.Direction) * (prev.Width / 2.0);
            if (!prev.LeftLineId.IsNull && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is Line l) l.EndPoint = newEndT1 + perp;
            if (!prev.RightLineId.IsNull && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is Line r) r.EndPoint = newEndT1 - perp;
            if (!prev.CenterLineId.IsNull && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is Line c) c.EndPoint = newEndT1;
            prev.EndPt = newEndT1;
        }

        /// <summary>
        /// جدول حصر المراوح وحساب الـ ESP لكل مروحة (يوضع بجانب المخطط)
        /// </summary>
        private void InsertMultiFanScheduleTable(
            Transaction tr, BlockTableRecord space, Point3d topLeft, List<AutoDuctDesignResult> results, double bopMm)
        {
            double[] colW = { 1300.0, 1200.0, 1450.0, 2600.0, 1650.0, 1100.0, 1900.0 };
            string[] headers = { "FAN TAG", "AREA (m²)", "TOTAL CFM", "GRILLES (QTY x SIZE @ CFM)", "MAIN DUCT", "RUN (m)", "ESP (Pa / in.wg)" };
            double totalW = colW.Sum();
            double titleH = 580.0, hdrH = 440.0, rowH = 440.0, footH = 400.0;

            double x0 = topLeft.X;
            double yCur = topLeft.Y;

            // شريط العنوان
            AddTblBox(tr, space, x0, yCur - titleH, x0 + totalW, yCur, 18.0, 4);
            AddTblTxt(tr, space,
                $"MULTI-FAN AUTOMATIC DUCT & ESP SCHEDULE — {results[0].SystemMode.ToString().ToUpperInvariant()} (BOP +{bopMm:0})",
                new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), 175.0, AttachmentPoint.MiddleCenter, 4);
            yCur -= titleH;

            // رؤوس الأعمدة
            AddTblBox(tr, space, x0, yCur - hdrH, x0 + totalW, yCur, 12.0, 7);
            double cx = x0;
            for (int c = 0; c < colW.Length; c++)
            {
                if (c > 0) AddTblLine(tr, space, cx, yCur, cx, yCur - hdrH, 7);
                AddTblTxt(tr, space, headers[c], new Point3d(cx + colW[c] * 0.5, yCur - hdrH * 0.5, 0), 115.0, AttachmentPoint.MiddleCenter, 2);
                cx += colW[c];
            }
            yCur -= hdrH;

            // صفوف المراوح
            double sumArea = 0.0, sumCfm = 0.0, sumLen = 0.0;
            int sumGrilles = 0;

            foreach (var r in results)
            {
                sumArea += r.AssignedAreaM2;
                sumCfm += r.RunCfm;
                sumLen += r.TotalDuctLengthM;
                sumGrilles += r.GrilleCount;

                double yBot = yCur - rowH;
                double yMid = yCur - rowH * 0.5;
                AddTblLine(tr, space, x0, yBot, x0 + totalW, yBot, 8);

                string[] vals =
                {
                    r.FanTag,
                    $"{r.AssignedAreaM2:0.0}",
                    $"{r.RunCfm:0}",
                    $"{r.GrilleCount}x {r.GrilleType} {r.GrilleWidthMm:0}x{r.GrilleHeightMm:0} ({r.CfmPerGrille:0} CFM)",
                    $"{r.MainWidthMm:0}x{r.MainHeightMm:0}",
                    $"{r.TotalDuctLengthM:0.0}",
                    $"{r.TotalEspPa:0} Pa ({r.TotalEspInWg:0.00}\")"
                };
                short[] cols = { 2, 7, 3, 7, 4, 7, 1 };

                cx = x0;
                for (int c = 0; c < colW.Length; c++)
                {
                    if (c > 0) AddTblLine(tr, space, cx, yCur, cx, yBot, 8);
                    AddTblTxt(tr, space, vals[c], new Point3d(cx + colW[c] * 0.5, yMid, 0), 108.0, AttachmentPoint.MiddleCenter, cols[c]);
                    cx += colW[c];
                }
                yCur = yBot;
            }

            // صف الإجمالي
            double yTotBot = yCur - footH;
            double yTotMid = yCur - footH * 0.5;
            AddTblBox(tr, space, x0, yTotBot, x0 + totalW, yCur, 14.0, 3);
            AddTblTxt(tr, space,
                $"TOTAL ({results.Count} FANS):   Space Area = {sumArea:0.0} m²   |   Total Airflow = {sumCfm:0} CFM   |   Total Grilles = {sumGrilles} Nos   |   Total Duct = {sumLen:0.0} m",
                new Point3d(x0 + totalW * 0.5, yTotMid, 0), 118.0, AttachmentPoint.MiddleCenter, 3);
            yCur = yTotBot;

            // الإطار الخارجي الكامل
            AddTblBox(tr, space, x0, yCur, x0 + totalW, topLeft.Y, 20.0, 7);
        }

        private void ReportToCommandLine(Editor ed, List<AutoDuctDesignResult> results)
        {
            foreach (var r in results)
            {
                ed.WriteMessage(
                    $"\n[Auto Duct] {r.FanTag} ({r.AssignedAreaM2:0.0} m²): {r.RunCfm:0} CFM | " +
                    $"{r.GrilleCount} Grilles ({r.CfmPerGrille:0} CFM) | Main {r.MainWidthMm:0}x{r.MainHeightMm:0} | " +
                    $"ESP = {r.TotalEspPa:0} Pa ({r.TotalEspInWg:0.00} in.wg).");
            }
        }

        private static void AddTblBox(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short col)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = DuctGeometryBuilder.TagLayer;
            pl.ColorIndex = col;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddTblLine(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, short col)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { Layer = DuctGeometryBuilder.TagLayer, ColorIndex = col };
            space.AppendEntity(l);
            tr.AddNewlyCreatedDBObject(l, true);
        }

        private static void AddTblTxt(Transaction tr, BlockTableRecord space, string txt, Point3d loc, double h, AttachmentPoint att, short col)
        {
            var mt = new MText { Layer = DuctGeometryBuilder.TagLayer, Location = loc, TextHeight = h, Attachment = att, ColorIndex = col, Contents = txt };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }
    }
}
