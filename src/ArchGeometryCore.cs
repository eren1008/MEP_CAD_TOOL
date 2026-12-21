// =============================================================================
//  ArchGeometryCore.cs   (MepCadTool v14.13 - Architectural Core)
//  محرك هندسي صرف (بدون أي اعتماد على AutoCAD) لقراءة المخطط المعماري:
//   1) AgWallFilter  : فرز الجدران الحقيقية هندسياً (أزواج خطوط متوازية) بدل الاعتماد على اسم الـ Layer
//                      -> يتجاهل درجات السلم والأثاث والتهشير حتى لو كانت على نفس طبقة الجدران.
//   2) AgPlanar      : استخراج الغرف كوجوه مستوية (Planar Faces) بدقة المتجهات، بلا أي سقف لعدد القطع
//                      ولا تحويل إلى شبكة (Raster) => لا مزيد من حدود "السلالم" على المباني المائلة.
//   3) AgGeom        : OBB (أصغر مستطيل محيط مائل)، قطب عدم الوصول، عرض هيدروليكي، إلخ.
//   4) AgCorridor    : تصنيف ممر / غرفة / ردهة بالشكل + اتصال الأبواب (وليس بالمستطيل المحاذي للمحاور).
//   5) AgGraph       : ربط كل باب بالغرفتين على جانبيه وبناء رسم الاتصال بين الفراغات.
//  الوحدات: مليمتر.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;

namespace HvacDuctPlugin.ArchCore
{
    public struct AgPt
    {
        public double X, Y;
        public AgPt(double x, double y) { X = x; Y = y; }
        public double DistTo(AgPt o) { double dx = X - o.X, dy = Y - o.Y; return Math.Sqrt(dx * dx + dy * dy); }
        public static AgPt operator +(AgPt a, AgPt b) { return new AgPt(a.X + b.X, a.Y + b.Y); }
        public static AgPt operator -(AgPt a, AgPt b) { return new AgPt(a.X - b.X, a.Y - b.Y); }
        public static AgPt operator *(AgPt a, double k) { return new AgPt(a.X * k, a.Y * k); }
    }

    public sealed class AgSeg
    {
        public AgPt A, B;
        public string Layer;
        public AgSeg(AgPt a, AgPt b, string layer = null) { A = a; B = b; Layer = layer; }
        public double Length { get { return A.DistTo(B); } }
    }

    public struct AgRect
    {
        public AgPt Center;
        public double UX, UY;          // اتجاه الضلع الطويل
        public double LengthMm, WidthMm;
        public double AngleDeg { get { return Math.Atan2(UY, UX) * 180.0 / Math.PI; } }
        public double AngleRad { get { return Math.Atan2(UY, UX); } }
        public double Length { get { return LengthMm; } }
        public double Width { get { return WidthMm; } }
    }

    public sealed class AgFace
    {
        public List<AgPt> Poly = new List<AgPt>();
        public double AreaM2;
        public double PerimeterMm;
        public AgPt Pole;               // أبعد نقطة عن الجدران (مركز آمن للنص/الرش)
        public double InradiusMm;       // نصف قطر أكبر دائرة داخلية
        public double HydWidthMm;       // 2A/P  ~ العرض الفعلي للشريط
        public double Elongation;       // A / HydWidth^2  (مستقل عن الدوران)
        public AgRect Obb;
        public double MinX, MinY, MaxX, MaxY;
        public int Id;
    }

    public sealed class AgOptions
    {
        public double SnapMm = 20.0;              // دمج الرؤوس
        public double JoinTolMm = 22.0;           // سماحية التقاطع/اللحام
        public double HealMm = 150.0;             // تمديد الأطراف السائبة لملاقاة جدار
        public double MinWallSegMm = 200.0;       // أقصر قطعة تُعتبر وجه جدار
        public double WallMinThkMm = 60.0;
        public double WallMaxThkMm = 520.0;
        public double KeepUnpairedLongMm = 1500.0; // خط مفرد طويل (جدار بخط واحد)
        public bool UseWallFilter = true;
        public double MinAreaM2 = 1.2;
        public double MaxAreaM2 = 45000.0;
        public double MinInradiusMm = 300.0;
        public double MinHydWidthMm = 450.0;
    }

    public sealed class AgReport
    {
        public int InputSegs, KeptSegs, WallFaceSegs, UnpairedLong, EndCaps, LadderRejected;
        public List<AgSeg> KeptWalls;
        public int Healed, Vertices, Edges, FacesRaw, FacesKept, RejectedSliver, RejectedSmall, RejectedHuge;
        public override string ToString()
        {
            return string.Format("in={0} kept={1} (pairs={2} long={3} caps={4} ladders={5}) healed={6} V={7} E={8} faces raw/kept={9}/{10} sliver={11} small={12}",
                InputSegs, KeptSegs, WallFaceSegs, UnpairedLong, EndCaps, LadderRejected, Healed, Vertices, Edges, FacesRaw, FacesKept, RejectedSliver, RejectedSmall);
        }
    }

    // -------------------------------------------------------------------------
    //  شبكة مكانية: تُسجّل القطعة في كل الخلايا التي تمر بها (حتى القطع الطويلة جداً والمائلة)
    // -------------------------------------------------------------------------
    internal sealed class AgGrid
    {
        private readonly double _cell;
        private readonly Dictionary<long, List<int>> _d = new Dictionary<long, List<int>>();
        public AgGrid(double cell) { _cell = cell; }
        private static long Key(int x, int y) { return ((long)x << 32) | (uint)y; }
        private int C(double v) { return (int)Math.Floor(v / _cell); }

        public void Insert(int id, AgPt a, AgPt b, double pad)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Ceiling(len / (_cell * 0.4)));
            var seen = new HashSet<long>();
            for (int k = 0; k <= steps; k++)
            {
                double t = (double)k / steps;
                double px = a.X + dx * t, py = a.Y + dy * t;
                int x0 = C(px - pad), x1 = C(px + pad), y0 = C(py - pad), y1 = C(py + pad);
                for (int gx = x0; gx <= x1; gx++)
                    for (int gy = y0; gy <= y1; gy++)
                    {
                        long key = Key(gx, gy);
                        if (!seen.Add(key)) continue;
                        List<int> l;
                        if (!_d.TryGetValue(key, out l)) { l = new List<int>(6); _d[key] = l; }
                        l.Add(id);
                    }
            }
        }

        public IEnumerable<List<int>> Cells { get { return _d.Values; } }

        public void Query(AgPt p, double r, HashSet<int> into)
        {
            int x0 = C(p.X - r), x1 = C(p.X + r), y0 = C(p.Y - r), y1 = C(p.Y + r);
            for (int gx = x0; gx <= x1; gx++)
                for (int gy = y0; gy <= y1; gy++)
                {
                    List<int> l;
                    if (_d.TryGetValue(Key(gx, gy), out l)) foreach (int i in l) into.Add(i);
                }
        }
    }

    // -------------------------------------------------------------------------
    //  هندسة مساعدة
    // -------------------------------------------------------------------------
    public static class AgGeom
    {
        public static double SignedArea2(IList<AgPt> p)
        {
            double s = 0; int n = p.Count;
            for (int i = 0; i < n; i++) { var a = p[i]; var b = p[(i + 1) % n]; s += a.X * b.Y - b.X * a.Y; }
            return s;
        }

        public static double DistToSegment(AgPt p, AgPt a, AgPt b, out double t)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) { t = 0; return p.DistTo(a); }
            t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2;
            double tc = t < 0 ? 0 : (t > 1 ? 1 : t);
            double qx = a.X + dx * tc, qy = a.Y + dy * tc;
            double ex = p.X - qx, ey = p.Y - qy;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        public static bool PointInPoly(IList<AgPt> poly, double x, double y)
        {
            bool inside = false; int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var pi = poly[i]; var pj = poly[j];
                if (((pi.Y > y) != (pj.Y > y)) && (x < (pj.X - pi.X) * (y - pi.Y) / (pj.Y - pi.Y) + pi.X))
                    inside = !inside;
            }
            return inside;
        }

        public static double SignedDistToPoly(IList<AgPt> poly, double x, double y)
        {
            double best = double.MaxValue; int n = poly.Count; double t;
            var p = new AgPt(x, y);
            for (int i = 0; i < n; i++)
            {
                double d = DistToSegment(p, poly[i], poly[(i + 1) % n], out t);
                if (d < best) best = d;
            }
            return PointInPoly(poly, x, y) ? best : -best;
        }

        // قطب عدم الوصول: أبعد نقطة داخل المضلع عن أي جدار (تحسين تدريجي على شبكة)
        public static AgPt PoleOfInaccessibility(IList<AgPt> poly, out double radius)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in poly) { if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y; if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y; }
            double w = maxX - minX, h = maxY - minY;
            double step = Math.Max(w, h) / 24.0;
            AgPt best = new AgPt((minX + maxX) / 2, (minY + maxY) / 2);
            double bestD = SignedDistToPoly(poly, best.X, best.Y);
            double x0 = minX, x1 = maxX, y0 = minY, y1 = maxY;
            for (int iter = 0; iter < 7; iter++)
            {
                for (double x = x0; x <= x1 + 1e-9; x += step)
                    for (double y = y0; y <= y1 + 1e-9; y += step)
                    {
                        double d = SignedDistToPoly(poly, x, y);
                        if (d > bestD) { bestD = d; best = new AgPt(x, y); }
                    }
                x0 = best.X - step; x1 = best.X + step; y0 = best.Y - step; y1 = best.Y + step;
                step /= 3.0;
                if (step < 2.0) break;
            }
            radius = bestD;
            return best;
        }

        public static List<AgPt> Simplify(List<AgPt> p, double angTolDeg = 0.6, double minEdge = 1.0)
        {
            var q = new List<AgPt>(p);
            bool changed = true;
            int guard = 0;
            while (changed && q.Count > 3 && guard++ < 50)
            {
                changed = false;
                var r = new List<AgPt>(q.Count);
                int n = q.Count;
                for (int i = 0; i < n; i++)
                {
                    var a = q[(i - 1 + n) % n]; var b = q[i]; var c = q[(i + 1) % n];
                    double v1x = b.X - a.X, v1y = b.Y - a.Y, v2x = c.X - b.X, v2y = c.Y - b.Y;
                    double l1 = Math.Sqrt(v1x * v1x + v1y * v1y), l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                    if (l1 < minEdge || l2 < minEdge) { changed = true; continue; }
                    double cross = (v1x * v2y - v1y * v2x) / (l1 * l2);
                    double dot = (v1x * v2x + v1y * v2y) / (l1 * l2);
                    if (Math.Abs(cross) < Math.Sin(angTolDeg * Math.PI / 180.0) && dot > 0) { changed = true; continue; } // على استقامة واحدة
                    if (dot < -0.9999) { changed = true; continue; } // ذيل راجع (Spike)
                    r.Add(b);
                }
                if (r.Count < 3) break;
                if (r.Count != q.Count) changed = true;
                q = r;
            }
            return q;
        }

        // أصغر مستطيل محيط (مائل) - أحد أضلاع المضلع يكون موازياً لضلعه
        public static AgRect MinAreaRect(IList<AgPt> poly)
        {
            AgRect best = new AgRect(); double bestArea = double.MaxValue; int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % n];
                double dx = b.X - a.X, dy = b.Y - a.Y; double l = Math.Sqrt(dx * dx + dy * dy);
                if (l < 1e-6) continue;
                double ux = dx / l, uy = dy / l, vx = -uy, vy = ux;
                double mnU = double.MaxValue, mxU = double.MinValue, mnV = double.MaxValue, mxV = double.MinValue;
                foreach (var p in poly)
                {
                    double pu = p.X * ux + p.Y * uy, pv = p.X * vx + p.Y * vy;
                    if (pu < mnU) mnU = pu; if (pu > mxU) mxU = pu; if (pv < mnV) mnV = pv; if (pv > mxV) mxV = pv;
                }
                double area = (mxU - mnU) * (mxV - mnV);
                if (area < bestArea)
                {
                    bestArea = area;
                    double cu = (mnU + mxU) / 2, cv = (mnV + mxV) / 2;
                    double L = mxU - mnU, W = mxV - mnV;
                    var rect = new AgRect { Center = new AgPt(cu * ux + cv * vx, cu * uy + cv * vy) };
                    if (L >= W) { rect.UX = ux; rect.UY = uy; rect.LengthMm = L; rect.WidthMm = W; }
                    else { rect.UX = vx; rect.UY = vy; rect.LengthMm = W; rect.WidthMm = L; }
                    best = rect;
                }
            }
            return best;
        }
    }

    // -------------------------------------------------------------------------
    //  1) فرز الجدران هندسياً
    // -------------------------------------------------------------------------
    public static class AgWallFilter
    {
        public static List<AgSeg> Filter(IList<AgSeg> input, AgOptions o, AgReport rep)
        {
            int n = input.Count;
            var ux = new double[n]; var uy = new double[n]; var len = new double[n];
            for (int i = 0; i < n; i++)
            {
                double dx = input[i].B.X - input[i].A.X, dy = input[i].B.Y - input[i].A.Y;
                len[i] = Math.Sqrt(dx * dx + dy * dy);
                if (len[i] > 1e-9) { ux[i] = dx / len[i]; uy[i] = dy / len[i]; }
            }

            var grid = new AgGrid(1200.0);
            for (int i = 0; i < n; i++)
                if (len[i] >= o.MinWallSegMm) grid.Insert(i, input[i].A, input[i].B, 0.0);

            var left = new int[n]; var right = new int[n];
            var seenPairs = new HashSet<long>();
            const double SinTol = 0.035; // ~2 deg
            foreach (var cell in grid.Cells)
            {
                int m = cell.Count;
                for (int ii = 0; ii < m; ii++)
                {
                    int i = cell[ii];
                    for (int jj = ii + 1; jj < m; jj++)
                    {
                        int j = cell[jj];
                        int lo = i < j ? i : j, hi = i < j ? j : i;
                        long pk = ((long)lo << 32) | (uint)hi;
                        if (!seenPairs.Add(pk)) continue;
                        double cr = ux[i] * uy[j] - uy[i] * ux[j];
                        if (Math.Abs(cr) > SinTol) continue;
                        // المسافة العمودية من منتصف j إلى الخط i
                        var si = input[i]; var sj = input[j];
                        double mx = (sj.A.X + sj.B.X) * 0.5 - si.A.X, my = (sj.A.Y + sj.B.Y) * 0.5 - si.A.Y;
                        double d = mx * (-uy[i]) + my * ux[i];
                        double ad = Math.Abs(d);
                        if (ad < o.WallMinThkMm || ad > o.WallMaxThkMm) continue;
                        // التراكب على امتداد i
                        double ti0 = 0, ti1 = len[i];
                        double tj0 = (sj.A.X - si.A.X) * ux[i] + (sj.A.Y - si.A.Y) * uy[i];
                        double tj1 = (sj.B.X - si.A.X) * ux[i] + (sj.B.Y - si.A.Y) * uy[i];
                        if (tj0 > tj1) { double tmp = tj0; tj0 = tj1; tj1 = tmp; }
                        double ov = Math.Min(ti1, tj1) - Math.Max(ti0, tj0);
                        double need = Math.Min(150.0, 0.4 * Math.Min(len[i], len[j]));
                        if (ov < need) continue;
                        if (d > 0) { left[i]++; right[j]++; } else { right[i]++; left[j]++; }
                    }
                }
            }

            var keep = new bool[n];
            var isFace = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (len[i] < o.MinWallSegMm) continue;
                bool paired = (left[i] + right[i]) > 0;
                bool ladder = left[i] > 0 && right[i] > 0 && len[i] < 2500.0;   // درجات سلم/تهشير: شركاء على الجانبين
                if (ladder) { rep.LadderRejected++; continue; }
                if (paired) { keep[i] = true; isFace[i] = true; rep.WallFaceSegs++; }
                else if (len[i] >= o.KeepUnpairedLongMm) { keep[i] = true; rep.UnpairedLong++; }
            }

            // أغطية نهايات الجدران (قطع قصيرة تصل بين وجهين)
            var ends = new AgGrid(120.0);
            var endOwner = new List<int>();
            var endPts = new List<AgPt>();
            for (int i = 0; i < n; i++)
                if (isFace[i])
                {
                    endPts.Add(input[i].A); endOwner.Add(i); ends.Insert(endPts.Count - 1, input[i].A, input[i].A, 0.0);
                    endPts.Add(input[i].B); endOwner.Add(i); ends.Insert(endPts.Count - 1, input[i].B, input[i].B, 0.0);
                }
            var tmpSet = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                if (keep[i] || len[i] < 20.0 || len[i] > o.WallMaxThkMm + 80.0) continue;
                int oa = NearOwner(ends, endPts, endOwner, input[i].A, 45.0, tmpSet, -1);
                if (oa < 0) continue;
                int ob = NearOwner(ends, endPts, endOwner, input[i].B, 45.0, tmpSet, oa);
                if (ob < 0 || ob == oa) continue;
                keep[i] = true; rep.EndCaps++;
            }

            var res = new List<AgSeg>();
            for (int i = 0; i < n; i++) if (keep[i]) res.Add(input[i]);
            rep.KeptSegs = res.Count;
            return res;
        }

        private static int NearOwner(AgGrid g, List<AgPt> pts, List<int> owner, AgPt p, double r, HashSet<int> tmp, int exclude)
        {
            tmp.Clear(); g.Query(p, r, tmp);
            foreach (int k in tmp)
                if (pts[k].DistTo(p) <= r && owner[k] != exclude) return owner[k];
            return -1;
        }
    }

    // -------------------------------------------------------------------------
    //  2) الاستخراج المستوي للغرف
    // -------------------------------------------------------------------------
    public static class AgPlanar
    {
        // forced: قطع لا تمر عبر فرز الجدران أبداً (أختام الأبواب، جسور الفجوات، حدود يرسمها المستخدم)
        public static List<AgFace> ExtractRooms(IList<AgSeg> input, IList<AgSeg> forced, AgOptions o, AgReport rep, out AgFace outer)
        {
            outer = null;
            if (o == null) o = new AgOptions();
            if (rep == null) rep = new AgReport();
            rep.InputSegs = input.Count;

            List<AgSeg> segs = o.UseWallFilter ? AgWallFilter.Filter(input, o, rep) : new List<AgSeg>(input);
            if (!o.UseWallFilter) rep.KeptSegs = segs.Count;
            rep.KeptWalls = new List<AgSeg>(segs);
            if (forced != null) segs.AddRange(forced);
            segs = segs.Where(s => s.Length > 1.0).ToList();
            if (segs.Count < 4) return new List<AgFace>();

            // نسخ قابلة للتعديل لنقاط البداية/النهاية (للحام)
            int n = segs.Count;
            var A = new AgPt[n]; var B = new AgPt[n];
            for (int i = 0; i < n; i++) { A[i] = segs[i].A; B[i] = segs[i].B; }

            HealDanglingEnds(A, B, o, rep);

            // ---- تقسيم القطع عند التقاطعات و T-Junctions و التراكب ----
            var grid = new AgGrid(1000.0);
            double pad = o.JoinTolMm + 2.0;
            for (int i = 0; i < n; i++) grid.Insert(i, A[i], B[i], pad);

            var splits = new List<double>[n];
            for (int i = 0; i < n; i++) splits[i] = new List<double> { 0.0, 1.0 };
            var seen = new HashSet<long>();
            foreach (var cell in grid.Cells)
            {
                int m = cell.Count;
                for (int ii = 0; ii < m; ii++)
                    for (int jj = ii + 1; jj < m; jj++)
                    {
                        int i = cell[ii], j = cell[jj];
                        int lo = i < j ? i : j, hi = i < j ? j : i;
                        long pk = ((long)lo << 32) | (uint)hi;
                        if (!seen.Add(pk)) continue;
                        SplitPair(A, B, i, j, splits, o);
                    }
            }

            // ---- بناء الرسم البياني ----
            var verts = new List<AgPt>();
            var vgrid = new Dictionary<long, List<int>>();
            double vc = Math.Max(2.0 * o.SnapMm, 8.0);
            Func<int, int, long> vkey = (x, y) => ((long)x << 32) | (uint)y;
            Func<AgPt, int> getV = p =>
            {
                int bx = (int)Math.Floor(p.X / vc), by = (int)Math.Floor(p.Y / vc);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        List<int> c;
                        if (!vgrid.TryGetValue(vkey(bx + dx, by + dy), out c)) continue;
                        foreach (int id in c) if (verts[id].DistTo(p) <= o.SnapMm) return id;
                    }
                int nid = verts.Count; verts.Add(p);
                long k = vkey(bx, by);
                List<int> bucket;
                if (!vgrid.TryGetValue(k, out bucket)) { bucket = new List<int>(3); vgrid[k] = bucket; }
                bucket.Add(nid);
                return nid;
            };

            var adj = new Dictionary<int, HashSet<int>>();
            Action<int, int> addEdge = (u, v) =>
            {
                if (u == v) return;
                HashSet<int> su, sv;
                if (!adj.TryGetValue(u, out su)) { su = new HashSet<int>(); adj[u] = su; }
                if (!adj.TryGetValue(v, out sv)) { sv = new HashSet<int>(); adj[v] = sv; }
                su.Add(v); sv.Add(u);
            };

            for (int i = 0; i < n; i++)
            {
                var ts = splits[i]; ts.Sort();
                double dx = B[i].X - A[i].X, dy = B[i].Y - A[i].Y;
                int prev = getV(A[i]); double pt = 0.0;
                for (int k = 1; k < ts.Count; k++)
                {
                    if (ts[k] - pt < 1e-6) continue;
                    pt = ts[k];
                    int cur = getV(new AgPt(A[i].X + dx * ts[k], A[i].Y + dy * ts[k]));
                    if (cur != prev) addEdge(prev, cur);
                    prev = cur;
                }
            }
            rep.Vertices = verts.Count;

            // ---- إزالة الأطراف السائبة ----
            var q = new Queue<int>();
            foreach (var kv in adj) if (kv.Value.Count <= 1) q.Enqueue(kv.Key);
            while (q.Count > 0)
            {
                int v = q.Dequeue();
                HashSet<int> nb;
                if (!adj.TryGetValue(v, out nb) || nb.Count != 1) { if (nb != null && nb.Count == 0) { } continue; }
                int u = nb.First(); nb.Clear();
                HashSet<int> un;
                if (adj.TryGetValue(u, out un)) { un.Remove(v); if (un.Count == 1) q.Enqueue(u); }
            }

            int edges = 0;
            var sorted = new Dictionary<int, List<int>>();
            foreach (var kv in adj)
            {
                if (kv.Value.Count < 2) continue;
                edges += kv.Value.Count;
                var vp = verts[kv.Key];
                var lst = kv.Value.ToList();
                var keyAng = new Dictionary<int, double>();
                foreach (int w in lst) keyAng[w] = Math.Atan2(verts[w].Y - vp.Y, verts[w].X - vp.X);
                lst.Sort((p1, p2) => keyAng[p1].CompareTo(keyAng[p2]));
                sorted[kv.Key] = lst;
            }
            rep.Edges = edges / 2;

            // ---- تتبع الوجوه ----
            var faces = new List<AgFace>();
            var visited = new HashSet<long>();
            Func<int, int, long> hk = (u, v) => ((long)u << 32) | (uint)v;
            double bestOuter = 0.0; List<AgPt> bestOuterPoly = null;
            int guardMax = Math.Max(1000, edges + 10);

            foreach (var kv in sorted)
            {
                int su = kv.Key;
                foreach (int sv in kv.Value)
                {
                    if (visited.Contains(hk(su, sv))) continue;
                    var loop = new List<int>();
                    int cu = su, cv = sv; bool closed = false;
                    for (int g = 0; g < guardMax; g++)
                    {
                        long key = hk(cu, cv);
                        if (!visited.Add(key)) { closed = (cu == su && cv == sv); break; }
                        loop.Add(cu);
                        List<int> nbrs;
                        if (!sorted.TryGetValue(cv, out nbrs)) break;
                        int idx = nbrs.IndexOf(cu);
                        if (idx < 0) break;
                        int nxt = nbrs[(idx - 1 + nbrs.Count) % nbrs.Count];
                        cu = cv; cv = nxt;
                    }
                    if (!closed || loop.Count < 3) continue;
                    rep.FacesRaw++;

                    var poly = new List<AgPt>(loop.Count);
                    foreach (int id in loop) poly.Add(verts[id]);
                    poly = AgGeom.Simplify(poly);
                    if (poly.Count < 3) continue;
                    double a2 = AgGeom.SignedArea2(poly);
                    double areaM2 = 0.5 * a2 / 1e6;

                    if (areaM2 < -5.0)   // المحيط الخارجي لمجموعة الجدران
                    {
                        double ab = -areaM2;
                        if (ab > bestOuter && ab < o.MaxAreaM2) { bestOuter = ab; var rp = new List<AgPt>(poly); rp.Reverse(); bestOuterPoly = rp; }
                        continue;
                    }
                    if (areaM2 <= 0) continue;
                    if (areaM2 < o.MinAreaM2) { rep.RejectedSmall++; continue; }
                    if (areaM2 > o.MaxAreaM2) { rep.RejectedHuge++; continue; }

                    double per = 0; for (int k = 0; k < poly.Count; k++) per += poly[k].DistTo(poly[(k + 1) % poly.Count]);
                    double hyd = (a2) / Math.Max(1.0, per);   // 2A/P
                    if (hyd < o.MinHydWidthMm) { rep.RejectedSliver++; continue; }

                    double rad; AgPt pole = AgGeom.PoleOfInaccessibility(poly, out rad);
                    if (rad < o.MinInradiusMm) { rep.RejectedSliver++; continue; }

                    var f = new AgFace { Poly = poly, AreaM2 = areaM2, PerimeterMm = per, Pole = pole, InradiusMm = rad, HydWidthMm = hyd };
                    f.Elongation = (areaM2 * 1e6) / Math.Max(1.0, hyd * hyd);
                    f.Obb = AgGeom.MinAreaRect(poly);
                    f.MinX = poly.Min(p => p.X); f.MaxX = poly.Max(p => p.X); f.MinY = poly.Min(p => p.Y); f.MaxY = poly.Max(p => p.Y);
                    f.Id = faces.Count;
                    faces.Add(f);
                }
            }

            if (bestOuterPoly != null)
            {
                bestOuterPoly = AgGeom.Simplify(bestOuterPoly);
                outer = new AgFace { Poly = bestOuterPoly, AreaM2 = bestOuter, Id = -1 };
                outer.MinX = bestOuterPoly.Min(p => p.X); outer.MaxX = bestOuterPoly.Max(p => p.X);
                outer.MinY = bestOuterPoly.Min(p => p.Y); outer.MaxY = bestOuterPoly.Max(p => p.Y);
            }
            rep.FacesKept = faces.Count;
            return faces;
        }

        // تمديد الأطراف غير المدعومة (لا يلامسها شيء) حتى أقرب جدار خلال HealMm على نفس الاتجاه
        private static void HealDanglingEnds(AgPt[] A, AgPt[] B, AgOptions o, AgReport rep)
        {
            int n = A.Length;
            var grid = new AgGrid(600.0);
            for (int i = 0; i < n; i++) grid.Insert(i, A[i], B[i], o.HealMm + 5.0);
            var tmp = new HashSet<int>();
            double tol = o.JoinTolMm;
            for (int i = 0; i < n; i++)
            {
                for (int end = 0; end < 2; end++)
                {
                    AgPt p = end == 0 ? A[i] : B[i];
                    AgPt other = end == 0 ? B[i] : A[i];
                    double dx = p.X - other.X, dy = p.Y - other.Y; double l = Math.Sqrt(dx * dx + dy * dy);
                    if (l < 1e-6) continue;
                    dx /= l; dy /= l;
                    tmp.Clear(); grid.Query(p, o.HealMm + 5.0, tmp);
                    bool supported = false; double bestT = double.MaxValue; AgPt bestPt = p;
                    foreach (int j in tmp)
                    {
                        if (j == i) continue;
                        double t;
                        if (AgGeom.DistToSegment(p, A[j], B[j], out t) <= tol) { supported = true; break; }
                        // تقاطع الشعاع (p + s*d) مع القطعة j
                        double ex = B[j].X - A[j].X, ey = B[j].Y - A[j].Y;
                        double den = dx * ey - dy * ex;
                        if (Math.Abs(den) < 1e-9) continue;
                        double rx = A[j].X - p.X, ry = A[j].Y - p.Y;
                        double s = (rx * ey - ry * ex) / den;
                        double u = (rx * dy - ry * dx) / den;
                        double el = Math.Sqrt(ex * ex + ey * ey);
                        double uTol = 6.0 / Math.Max(1.0, el);
                        if (s > 0 && s <= o.HealMm && u >= -uTol && u <= 1.0 + uTol && s < bestT)
                        { bestT = s; bestPt = new AgPt(p.X + dx * s, p.Y + dy * s); }
                    }
                    if (!supported && bestT <= o.HealMm)
                    {
                        if (end == 0) A[i] = bestPt; else B[i] = bestPt;
                        rep.Healed++;
                    }
                }
            }
        }

        private static void SplitPair(AgPt[] A, AgPt[] B, int i, int j, List<double>[] splits, AgOptions o)
        {
            double d1x = B[i].X - A[i].X, d1y = B[i].Y - A[i].Y, d2x = B[j].X - A[j].X, d2y = B[j].Y - A[j].Y;
            double l1 = Math.Sqrt(d1x * d1x + d1y * d1y), l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
            if (l1 < 1e-6 || l2 < 1e-6) return;
            double tol = o.JoinTolMm;
            double cross = (d1x * d2y - d1y * d2x) / (l1 * l2);

            if (Math.Abs(cross) > 1e-4)
            {
                double den = d1x * d2y - d1y * d2x;
                double rx = A[j].X - A[i].X, ry = A[j].Y - A[i].Y;
                double t = (rx * d2y - ry * d2x) / den;
                double u = (rx * d1y - ry * d1x) / den;
                double t1 = tol / l1, t2 = tol / l2;
                if (t >= -t1 && t <= 1 + t1 && u >= -t2 && u <= 1 + t2)
                {
                    splits[i].Add(Math.Max(0.0, Math.Min(1.0, t)));
                    splits[j].Add(Math.Max(0.0, Math.Min(1.0, u)));
                }
            }
            else
            {
                // شبه متوازيتين: أضف إسقاط الأطراف إن كانت على الخط الآخر (تراكب على استقامة واحدة)
                AddEndProjection(A, B, i, j, splits, tol);
                AddEndProjection(A, B, j, i, splits, tol);
                return;
            }
            // T-Junction: طرف قطعة يلمس جسم الأخرى ضمن السماحية
            AddEndProjection(A, B, i, j, splits, tol);
            AddEndProjection(A, B, j, i, splits, tol);
        }

        // يضيف نقطة تقسيم على القطعة 'on' عند إسقاط أطراف القطعة 'of' إن كانت ضمن السماحية
        private static void AddEndProjection(AgPt[] A, AgPt[] B, int of, int on, List<double>[] splits, double tol)
        {
            double t;
            if (AgGeom.DistToSegment(A[of], A[on], B[on], out t) <= tol && t > 0.0005 && t < 0.9995) splits[on].Add(t);
            if (AgGeom.DistToSegment(B[of], A[on], B[on], out t) <= tol && t > 0.0005 && t < 0.9995) splits[on].Add(t);
        }
    }

    // -------------------------------------------------------------------------
    //  3) رسم الاتصال (غرف <-> أبواب) + 4) تصنيف الممرات
    // -------------------------------------------------------------------------
    public sealed class AgDoor
    {
        public AgPt Mid, Hinge, Strike;
        public double WidthMm = 900.0;
        public int FaceA = -1, FaceB = -1;    // الغرفتان على جانبي الباب (-1 = خارج/غير مغلق)
        public bool IsExterior { get { return (FaceA < 0) != (FaceB < 0); } }
        public bool IsFloating { get { return FaceA < 0 && FaceB < 0; } }   // باب لا يلامس أي غرفة => تحذير
    }

    public enum AgSpaceClass { Room, Corridor, Lobby }

    public sealed class AgSpaceInfo
    {
        public AgFace Face;
        public AgSpaceClass Class = AgSpaceClass.Room;
        public int DoorCount;
        public int NeighbourCount;
        public double Confidence;
        public string Why;
    }

    public static class AgGraph
    {
        // يربط الأبواب بالغرف: نأخذ نقطتين على جانبي عتبة الباب ونبحث عن الوجه الحاوي لكل منهما
        public static void LinkDoors(IList<AgFace> faces, IList<AgDoor> doors, double probeMm = 420.0)
        {
            foreach (var d in doors)
            {
                double ux = d.Strike.X - d.Hinge.X, uy = d.Strike.Y - d.Hinge.Y;
                double l = Math.Sqrt(ux * ux + uy * uy);
                if (l < 1e-6) { ux = 1; uy = 0; } else { ux /= l; uy /= l; }
                double nx = -uy, ny = ux;
                d.FaceA = FindFace(faces, d.Mid.X + nx * probeMm, d.Mid.Y + ny * probeMm);
                d.FaceB = FindFace(faces, d.Mid.X - nx * probeMm, d.Mid.Y - ny * probeMm);
                if (d.FaceA < 0 || d.FaceB < 0)
                {   // محاولة ثانية بمسافة أبعد (جدار سميك)
                    double p2 = probeMm * 1.8;
                    if (d.FaceA < 0) d.FaceA = FindFace(faces, d.Mid.X + nx * p2, d.Mid.Y + ny * p2);
                    if (d.FaceB < 0) d.FaceB = FindFace(faces, d.Mid.X - nx * p2, d.Mid.Y - ny * p2);
                }
                if (d.FaceA == d.FaceB) d.FaceB = -1;
            }
        }

        private static int FindFace(IList<AgFace> faces, double x, double y)
        {
            int best = -1; double bestArea = double.MaxValue;
            foreach (var f in faces)
            {
                if (x < f.MinX || x > f.MaxX || y < f.MinY || y > f.MaxY) continue;
                if (AgGeom.PointInPoly(f.Poly, x, y) && f.AreaM2 < bestArea) { best = f.Id; bestArea = f.AreaM2; }
            }
            return best;
        }

        public static List<AgSpaceInfo> Classify(IList<AgFace> faces, IList<AgDoor> doors, Func<AgFace, string> labelOf = null)
        {
            var infos = new List<AgSpaceInfo>();
            var nbrs = new Dictionary<int, HashSet<int>>();
            var dcount = new Dictionary<int, int>();
            foreach (var f in faces) { nbrs[f.Id] = new HashSet<int>(); dcount[f.Id] = 0; }
            foreach (var d in doors)
            {
                if (d.FaceA >= 0) dcount[d.FaceA]++;
                if (d.FaceB >= 0) dcount[d.FaceB]++;
                if (d.FaceA >= 0 && d.FaceB >= 0) { nbrs[d.FaceA].Add(d.FaceB); nbrs[d.FaceB].Add(d.FaceA); }
            }
            foreach (var f in faces)
            {
                var si = new AgSpaceInfo { Face = f, DoorCount = dcount[f.Id], NeighbourCount = nbrs[f.Id].Count };
                string label = labelOf != null ? labelOf(f) : null;
                bool okWidth = f.HydWidthMm >= 900.0 && f.HydWidthMm <= 3600.0;
                bool strip = okWidth && ((f.Elongation >= 6.0 && f.Obb.WidthMm > 0 && f.Obb.LengthMm / f.Obb.WidthMm >= 2.2) || f.Elongation >= 8.5);
                bool labelCorr = label != null && (label.ToUpperInvariant().Contains("CORRIDOR") || label.ToUpperInvariant().Contains("PASSAGE") || label.Contains("ممر") || label.Contains("كوريدور"));
                bool labelRoom = label != null && label.Length > 0 && !labelCorr && !(label.ToUpperInvariant().Contains("LOBBY") || label.Contains("ردهة"));
                if (labelCorr) { si.Class = AgSpaceClass.Corridor; si.Confidence = 0.95; si.Why = "label"; }
                else if (strip && si.NeighbourCount >= 2 && !labelRoom) { si.Class = AgSpaceClass.Corridor; si.Confidence = 0.9; si.Why = "strip+graph"; }
                else if (strip && si.DoorCount >= 3 && !labelRoom) { si.Class = AgSpaceClass.Corridor; si.Confidence = 0.7; si.Why = "strip+doors"; }
                else if (!strip && f.AreaM2 >= 12.0 && si.NeighbourCount >= 4 && !labelRoom) { si.Class = AgSpaceClass.Lobby; si.Confidence = 0.6; si.Why = "hub"; }
                else { si.Class = AgSpaceClass.Room; si.Confidence = 0.8; si.Why = strip ? "long-room(single-access)" : "compact"; }
                infos.Add(si);
            }
            return infos;
        }
    }
}
