using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// مخرجات المرحلة 2 — الغرف المستخرجة بالـ DCEL + الفهرس المكاني السريع + إحصائيات الفلترة والأداء
    /// </summary>
    public class PlanarRoomExtractionResult
    {
        public PreprocessedPlanData Preprocessed { get; set; }
        public DrawingUnitContext Units { get; set; } = new DrawingUnitContext();
        public List<RevitRoomModel> Rooms { get; } = new List<RevitRoomModel>();
        public List<Point2d> OuterBoundaryPolygon { get; set; }
        public RoomSpatialIndex SpatialIndex { get; set; }

        public int RawSegmentCount { get; set; }
        public int NodedVertexCount { get; set; }
        public int PrunedDanglingNodes { get; set; }
        public int TotalClosedFacesFound { get; set; }
        public int RejectedByMinAreaCount { get; set; }
        public int RejectedWallCavityCount { get; set; }
        public int RejectedOuterShellCount { get; set; }
        public int LinkedDoorReferences { get; set; }
        public long ElapsedMs { get; set; }
    }

    /// <summary>
    /// فهرس مكاني فائق السرعة (Uniform Bounding-Box Grid) لاختبار موقع الماوس لحظياً (< 2 ms)
    /// أثناء حركة المؤشر في الوضع اليدوي (Phase 3 PointMonitor) بدون أي تقطيع.
    /// </summary>
    public class RoomSpatialIndex
    {
        private readonly List<RevitRoomModel> _rooms;
        private readonly double _minX, _minY, _cellW, _cellH;
        private readonly int _nx, _ny;
        private readonly List<int>[,] _cells;

        public RoomSpatialIndex(List<RevitRoomModel> rooms)
        {
            _rooms = rooms ?? new List<RevitRoomModel>();
            if (_rooms.Count == 0)
            {
                _nx = 1; _ny = 1; _cellW = 1.0; _cellH = 1.0;
                _cells = new List<int>[1, 1];
                return;
            }

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var r in _rooms)
            {
                if (r.MinX < minX) minX = r.MinX;
                if (r.MinY < minY) minY = r.MinY;
                if (r.MaxX > maxX) maxX = r.MaxX;
                if (r.MaxY > maxY) maxY = r.MaxY;
            }

            double spanX = Math.Max(1e-3, maxX - minX);
            double spanY = Math.Max(1e-3, maxY - minY);
            double padX = spanX * 0.02 + 1e-3;
            double padY = spanY * 0.02 + 1e-3;

            _minX = minX - padX;
            _minY = minY - padY;
            double totalW = spanX + 2.0 * padX;
            double totalH = spanY + 2.0 * padY;

            int gridDim = Math.Max(16, Math.Min(64, (int)Math.Ceiling(Math.Sqrt(_rooms.Count) * 3.0)));
            _nx = gridDim;
            _ny = gridDim;
            _cellW = totalW / _nx;
            _cellH = totalH / _ny;
            _cells = new List<int>[_ny, _nx];

            for (int i = 0; i < _rooms.Count; i++)
            {
                var r = _rooms[i];
                int c1 = ClampCell((int)Math.Floor((r.MinX - _minX) / _cellW), _nx);
                int c2 = ClampCell((int)Math.Floor((r.MaxX - _minX) / _cellW), _nx);
                int r1 = ClampCell((int)Math.Floor((r.MinY - _minY) / _cellH), _ny);
                int r2 = ClampCell((int)Math.Floor((r.MaxY - _minY) / _cellH), _ny);

                for (int gy = r1; gy <= r2; gy++)
                {
                    for (int gx = c1; gx <= c2; gx++)
                    {
                        var bucket = _cells[gy, gx];
                        if (bucket == null)
                        {
                            bucket = new List<int>(4);
                            _cells[gy, gx] = bucket;
                        }
                        bucket.Add(i);
                    }
                }
            }
        }

        public int RoomCount => _rooms.Count;

        /// <summary>
        /// يُرجع الغرفة التي تحتوي النقطة خلال < 0.05 ms (وفي حال تداخل غرفتين يُرجع الأصغر مساحة).
        /// </summary>
        public RevitRoomModel HitTest(Point2d pt)
        {
            if (_rooms.Count == 0) return null;

            int gx = (int)Math.Floor((pt.X - _minX) / _cellW);
            int gy = (int)Math.Floor((pt.Y - _minY) / _cellH);
            if (gx < 0 || gx >= _nx || gy < 0 || gy >= _ny) return null;

            var bucket = _cells[gy, gx];
            if (bucket == null || bucket.Count == 0) return null;

            RevitRoomModel best = null;
            double bestArea = double.MaxValue;

            for (int i = 0; i < bucket.Count; i++)
            {
                var rm = _rooms[bucket[i]];
                if (pt.X < rm.MinX || pt.X > rm.MaxX || pt.Y < rm.MinY || pt.Y > rm.MaxY)
                    continue;
                if (rm.AreaM2 >= bestArea) continue;

                if (RevitPlanarGraphEngine.IsPointInsidePolygon(pt, rm.Polygon))
                {
                    best = rm;
                    bestArea = rm.AreaM2;
                }
            }

            return best;
        }

        private static int ClampCell(int idx, int max) => idx < 0 ? 0 : (idx >= max ? max - 1 : idx);
    }

    /// <summary>
    /// المرحلة 2 — محرك استخراج الأوجه بالرسم البياني المستوي (DCEL / Half-Edge Minimum Cycle Basis):
    /// 1. لحام الفجوات الدقيقة (Micro-Gap Noding) + تقطيع كافة التقاطعات بدقة عبر شبكة مكانية O(N)
    /// 2. إزالة الذيول السائبة (Degree-1 Pruning) + تتبع الحلقات المغلقة الداخلية الصغرى (CCW)
    /// 3. فلتر طرد تجاويف الحوائط المزدوجة بالمساحة ونصف قطر أكبر دائرة داخلية (Polylabel Inscribed Radius < 0.35 m)
    /// 4. طرد الغلاف الخارجي المنفصل للحوائط المزدوجة (Outer Double-Line Shell Rejection)
    /// 5. ربط كل غرفة بأبوابها المتصلة (Door-to-Room Linker) + مطابقة النصوص الداخلية + الترتيب المكاني
    /// </summary>
    public static class RevitPlanarGraphEngine
    {
        private struct PolylabelCell
        {
            public double X;
            public double Y;
            public double HalfSize;
            public double Dist;     // Signed distance to polygon (>0 inside, <0 outside)
            public double MaxDist;  // Upper bound = Dist + HalfSize * sqrt(2)
        }

        private class PolylabelMaxHeap
        {
            private readonly List<PolylabelCell> _a = new List<PolylabelCell>(64);
            public int Count => _a.Count;

            public void Push(PolylabelCell item)
            {
                _a.Add(item);
                int i = _a.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_a[p].MaxDist >= _a[i].MaxDist) break;
                    var tmp = _a[p]; _a[p] = _a[i]; _a[i] = tmp;
                    i = p;
                }
            }

            public PolylabelCell Pop()
            {
                var top = _a[0];
                int last = _a.Count - 1;
                _a[0] = _a[last];
                _a.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = (i << 1) + 1, r = l + 1, best = i;
                    if (l < _a.Count && _a[l].MaxDist > _a[best].MaxDist) best = l;
                    if (r < _a.Count && _a[r].MaxDist > _a[best].MaxDist) best = r;
                    if (best == i) break;
                    var tmp = _a[i]; _a[i] = _a[best]; _a[best] = tmp;
                    i = best;
                }
                return top;
            }
        }

        private static readonly Regex PureNumericOrDimRegex = new Regex(
            @"^[\+\-]?\d+([.,]\d+)?\s*(m|mm|cm|m2|m²|ft|in|%|°|'|"")?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// نقطة الدخول الرئيسية للمرحلة 2: تستخرج جميع الغرف الصالحة وتبني الفهرس المكاني السريع.
        /// </summary>
        public static PlanarRoomExtractionResult ExtractRooms(
            PreprocessedPlanData data,
            RevitRoomSettings settings)
        {
            var sw = Stopwatch.StartNew();
            if (settings == null) settings = RevitRoomSettings.Current;

            var res = new PlanarRoomExtractionResult
            {
                Preprocessed = data,
                Units = data?.Units ?? new DrawingUnitContext()
            };

            if (data == null || data.AllArrangementSegments.Count < 3)
            {
                res.SpatialIndex = new RoomSpatialIndex(res.Rooms);
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                return res;
            }

            var units = res.Units;
            double snapTolDrw = units.MmToDrw(Math.Max(8.0, Math.Min(45.0, settings.MicroGapSnapMm)));
            double minSegDrw = units.MmToDrw(15.0);

            // 1. جمع القطع وتنظيف خطوط التهشير المفككة الكثيفة (إن وُجدت على طبقة الحوائط)
            var segs = new List<(Point2d A, Point2d B)>(data.AllArrangementSegments.Count);
            foreach (var s in data.AllArrangementSegments)
            {
                if (s.Length >= minSegDrw)
                    segs.Add((s.A, s.B));
            }
            res.RawSegmentCount = segs.Count;
            if (segs.Count < 3)
            {
                res.SpatialIndex = new RoomSpatialIndex(res.Rooms);
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                return res;
            }

            if (segs.Count > 1500)
                segs = FilterDenseExplodedHatchTicks(segs, units);

            // 2. لحام الفجوات الدقيقة بين النهايات السائبة والقطع القريبة (حتى 2.5 × MicroGapSnapMm)
            double healExtendDrw = Math.Max(snapTolDrw * 2.5, units.MmToDrw(45.0));
            HealMicroEndpointGaps(segs, healExtendDrw, snapTolDrw, units);

            // 3. تقطيع جميع التقاطعات والتراكبات بدقة رياضية عبر شبكة مكانية سريعة O(N)
            double planSpan = Math.Max(1e-3, Math.Max(data.MaxX - data.MinX, data.MaxY - data.MinY));
            double bucketDrw = Math.Max(units.MmToDrw(1500.0), planSpan / 60.0);
            var splitParams = ComputeExactIntersectionSplits(segs, bucketDrw, snapTolDrw);

            // 4. دمج الرؤوس المتقاربة ضمن snapTolDrw وبناء الرسم البياني المستوي بدون تكرار
            var verts = new List<Point2d>(segs.Count);
            var adj = BuildWeldedPlanarGraph(segs, splitParams, snapTolDrw, verts);
            res.NodedVertexCount = verts.Count;

            // 5. إزالة كافة الذيول السائبة (Degree-1 Dead-End Pruning) تكرارياً
            res.PrunedDanglingNodes = PruneDanglingEdges(adj);

            // 6. تتبع الحلقات الصغرى المغلقة بخوارزمية DCEL (Half-Edge CCW Traversal)
            var rawInteriorFaces = TraverseDcelFaces(verts, adj, units, out List<Point2d> bestOuterPoly);
            res.TotalClosedFacesFound = rawInteriorFaces.Count;
            res.OuterBoundaryPolygon = bestOuterPoly;

            // 7. فلترة ذكية: استبعاد المساحات الصغيرة + تجاويف الحوائط المزدوجة (Inscribed Radius < MinInscribedRadiusM)
            double minAreaM2 = Math.Max(0.25, settings.MinRoomAreaM2);
            double minInscribedM = Math.Max(0.15, settings.MinInscribedRadiusM);
            double polylabelEpsDrw = Math.Max(units.MmToDrw(15.0), units.MmToDrw(minInscribedM * 1000.0) * 0.04);

            var candidateRooms = new List<RevitRoomModel>(rawInteriorFaces.Count);
            int faceCounter = 0;

            foreach (var face in rawInteriorFaces)
            {
                double areaM2 = units.DrwAreaToM2(face.SignedAreaDrw);
                if (areaM2 < minAreaM2 || areaM2 > 50000.0)
                {
                    res.RejectedByMinAreaCount++;
                    continue;
                }

                // فحص أولي سريع بالعرض الهيدروليكي قبل تشغيل Polylabel لرفض الشرائح الرفيعة جداً فوراً
                double perimDrw = ComputePerimeterDrw(face.Polygon);
                double hydWidthM = units.DrwToMeters((2.0 * face.SignedAreaDrw) / Math.Max(1e-6, perimDrw));
                if (hydWidthM < minInscribedM * 1.15)
                {
                    res.RejectedWallCavityCount++;
                    continue;
                }

                var cleanPoly = SimplifyCollinearPolygon(face.Polygon, units.MmToDrw(12.0));
                if (cleanPoly.Count < 3) continue;

                // حساب المركز البصري الحقيقي + نصف قطر أكبر دائرة داخلية (Mapbox Polylabel Quadtree)
                Point2d polePt = ComputePoleOfInaccessibility(cleanPoly, polylabelEpsDrw, out double inscribedRDrw);
                double inscribedRM = units.DrwToMeters(inscribedRDrw);

                // الفلتر الحاسم لطرد تجاويف الحوائط (15-30 سم) والأعمدة الرفيعة
                if (inscribedRM < minInscribedM)
                {
                    res.RejectedWallCavityCount++;
                    continue;
                }

                GetBounds(cleanPoly, out double bx1, out double by1, out double bx2, out double by2);
                candidateRooms.Add(new RevitRoomModel
                {
                    FaceIndex = faceCounter++,
                    AreaM2 = Math.Round(areaM2, 2),
                    PerimeterM = Math.Round(units.DrwToMeters(perimDrw), 2),
                    InscribedRadiusM = Math.Round(inscribedRM, 3),
                    VisualCentroid = polePt,
                    MinX = bx1,
                    MinY = by1,
                    MaxX = bx2,
                    MaxY = by2,
                    Polygon = cleanPoly
                });
            }

            // 8. طرد الأغلفة الخارجية المنفصلة للحوائط المزدوجة (Disconnected Outer Wall Shells)
            var validRooms = RejectOuterDoubleLineShells(candidateRooms, out int rejectedShells, out List<Point2d> shellOuter);
            res.RejectedOuterShellCount = rejectedShells;
            if (shellOuter != null && (res.OuterBoundaryPolygon == null ||
                Math.Abs(ComputeSignedAreaDrw(shellOuter)) > Math.Abs(ComputeSignedAreaDrw(res.OuterBoundaryPolygon))))
            {
                res.OuterBoundaryPolygon = shellOuter;
            }

            // 9. الترتيب المكاني (من الأعلى للأسفل ثم من اليسار لليمين) + الترقيم التلقائي المبدئي
            SortRoomsTopToBottomLeftToRight(validRooms, units);
            for (int i = 0; i < validRooms.Count; i++)
            {
                validRooms[i].FaceIndex = i;
                validRooms[i].RoomNumber = settings.FormatNextRoomNumber(i);
            }

            // 10. ربط الأبواب بالغرف (Door-to-Room Linker) ومطابقة النصوص المعمارية الداخلية
            res.LinkedDoorReferences = LinkDoorsToRooms(validRooms, data.Doors, units);
            MatchRoomNamesFromTexts(validRooms, data.TextAnchors, units);

            res.Rooms.AddRange(validRooms);
            res.SpatialIndex = new RoomSpatialIndex(res.Rooms);

            sw.Stop();
            res.ElapsedMs = sw.ElapsedMilliseconds;
            return res;
        }

        // =====================================================================
        // 1. فلترة خطوط التهشير المفككة الكثيفة (Exploded Wall Hatch Filter)
        // =====================================================================
        private static List<(Point2d A, Point2d B)> FilterDenseExplodedHatchTicks(
            List<(Point2d A, Point2d B)> segs, DrawingUnitContext units)
        {
            int n = segs.Count;
            double maxTickLen = units.MmToDrw(460.0);
            double lenTol = units.MmToDrw(65.0);
            double cellSz = units.MmToDrw(360.0);
            double nearDist = units.MmToDrw(340.0);

            var isHatch = new bool[n];
            var byAng = new Dictionary<int, List<(int Idx, double Len, Point2d Mid)>>();

            for (int i = 0; i < n; i++)
            {
                double len = segs[i].A.GetDistanceTo(segs[i].B);
                if (len > maxTickLen) continue;
                double deg = Math.Atan2(segs[i].B.Y - segs[i].A.Y, segs[i].B.X - segs[i].A.X) * 180.0 / Math.PI;
                while (deg < 0.0) deg += 180.0;
                while (deg >= 180.0) deg -= 180.0;
                int angBin = ((int)(deg / 3.0)) % 60;
                Point2d mid = new Point2d((segs[i].A.X + segs[i].B.X) * 0.5, (segs[i].A.Y + segs[i].B.Y) * 0.5);
                if (!byAng.TryGetValue(angBin, out var lst)) { lst = new List<(int, double, Point2d)>(); byAng[angBin] = lst; }
                lst.Add((i, len, mid));
            }

            long BKey(int x, int y) => ((long)x << 32) | (uint)y;
            foreach (var lst in byAng.Values)
            {
                if (lst.Count < 4) continue;
                var grid = new Dictionary<long, List<(int Idx, double Len, Point2d Mid)>>();
                foreach (var it in lst)
                {
                    long k = BKey((int)Math.Floor(it.Mid.X / cellSz), (int)Math.Floor(it.Mid.Y / cellSz));
                    if (!grid.TryGetValue(k, out var b)) { b = new List<(int, double, Point2d)>(); grid[k] = b; }
                    b.Add(it);
                }
                foreach (var it in lst)
                {
                    int bx = (int)Math.Floor(it.Mid.X / cellSz);
                    int by = (int)Math.Floor(it.Mid.Y / cellSz);
                    int nearCnt = 0;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            if (!grid.TryGetValue(BKey(bx + dx, by + dy), out var b)) continue;
                            foreach (var o in b)
                            {
                                if (o.Idx != it.Idx && Math.Abs(o.Len - it.Len) <= lenTol && it.Mid.GetDistanceTo(o.Mid) <= nearDist)
                                    nearCnt++;
                            }
                        }
                    }
                    if (nearCnt >= 3) isHatch[it.Idx] = true;
                }
            }

            var kept = new List<(Point2d A, Point2d B)>(n);
            for (int i = 0; i < n; i++)
                if (!isHatch[i]) kept.Add(segs[i]);
            return kept;
        }

        // =====================================================================
        // 2. لحام الفجوات الدقيقة عند نهايات الخطوط (O(N) Spatial Grid)
        // =====================================================================
        private static void HealMicroEndpointGaps(
            List<(Point2d A, Point2d B)> segs, double maxExtendDrw, double snapTolDrw, DrawingUnitContext units)
        {
            if (segs.Count > 18000) return;
            double cellSz = Math.Max(maxExtendDrw * 6.0, units.MmToDrw(800.0));
            double minSegForExtend = units.MmToDrw(80.0);
            long Key(int x, int y) => ((long)x << 32) | (uint)y;

            var grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                int x1 = (int)Math.Floor((Math.Min(a.X, b.X) - maxExtendDrw) / cellSz);
                int x2 = (int)Math.Floor((Math.Max(a.X, b.X) + maxExtendDrw) / cellSz);
                int y1 = (int)Math.Floor((Math.Min(a.Y, b.Y) - maxExtendDrw) / cellSz);
                int y2 = (int)Math.Floor((Math.Max(a.Y, b.Y) + maxExtendDrw) / cellSz);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 150) continue;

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

            Point2d TryHealEndpoint(int selfIdx, Point2d endPt, Point2d otherPt)
            {
                Vector2d v = endPt - otherPt;
                double len = v.Length;
                if (len < minSegForExtend) return endPt;
                Vector2d u = v / len;

                long ck = Key((int)Math.Floor(endPt.X / cellSz), (int)Math.Floor(endPt.Y / cellSz));
                if (!grid.TryGetValue(ck, out var cands)) return endPt;

                // إذا كانت النهاية متصلة بالفعل بقطعة أخرى ضمن snapTolDrw لا نعدّلها
                foreach (int j in cands)
                {
                    if (j == selfIdx) continue;
                    if (DistancePointToSegment(endPt, segs[j].A, segs[j].B) <= snapTolDrw)
                        return endPt;
                }

                // 1) محاولة تمديد مستقيم حتى تقاطع قطعة قريبة (T-Junction)
                double bestT = maxExtendDrw + 1.0;
                Point2d bestHit = endPt;
                foreach (int j in cands)
                {
                    if (j == selfIdx) continue;
                    var (c, d) = segs[j];
                    double d2x = d.X - c.X, d2y = d.Y - c.Y;
                    double denom = u.X * d2y - u.Y * d2x;
                    if (Math.Abs(denom) < 1e-6) continue;
                    double rx = c.X - endPt.X, ry = c.Y - endPt.Y;
                    double t = (rx * d2y - ry * d2x) / denom;
                    double s = (rx * u.Y - ry * u.X) / denom;
                    if (t > 1e-4 && t < bestT && s >= -0.05 && s <= 1.05)
                    {
                        bestT = t;
                        bestHit = new Point2d(endPt.X + u.X * t, endPt.Y + u.Y * t);
                    }
                }

                if (bestT <= maxExtendDrw) return bestHit;

                // 2) وإلا جذب النهاية لأقرب نقطة على قطعة ضمن maxExtendDrw * 0.75
                double bestSnapD = maxExtendDrw * 0.75;
                Point2d bestProj = endPt;
                foreach (int j in cands)
                {
                    if (j == selfIdx) continue;
                    Point2d proj = ClosestPointOnSegment(endPt, segs[j].A, segs[j].B);
                    double dist = endPt.GetDistanceTo(proj);
                    if (dist < bestSnapD)
                    {
                        bestSnapD = dist;
                        bestProj = proj;
                    }
                }
                return bestProj;
            }

            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                segs[i] = (TryHealEndpoint(i, a, b), TryHealEndpoint(i, b, a));
            }
        }

        // =====================================================================
        // 3. تقسيم كافة التقاطعات والتراكبات المستقيمة (Planar Noding)
        // =====================================================================
        private static List<double>[] ComputeExactIntersectionSplits(
            List<(Point2d A, Point2d B)> segs, double bucketDrw, double snapTolDrw)
        {
            long CellKey(int gx, int gy) => ((long)gx << 32) | (uint)gy;
            var spatial = new Dictionary<long, List<int>>(segs.Count);

            for (int i = 0; i < segs.Count; i++)
            {
                var (a, b) = segs[i];
                int x1 = (int)Math.Floor((Math.Min(a.X, b.X) - snapTolDrw) / bucketDrw);
                int x2 = (int)Math.Floor((Math.Max(a.X, b.X) + snapTolDrw) / bucketDrw);
                int y1 = (int)Math.Floor((Math.Min(a.Y, b.Y) - snapTolDrw) / bucketDrw);
                int y2 = (int)Math.Floor((Math.Max(a.Y, b.Y) + snapTolDrw) / bucketDrw);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 400) continue;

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
            for (int i = 0; i < segs.Count; i++)
                splitParams[i] = new List<double> { 0.0, 1.0 };

            var checkedPairs = new HashSet<long>();
            double colPerpTol = snapTolDrw * 0.75;

            foreach (var cellList in spatial.Values)
            {
                int m = cellList.Count;
                for (int ii = 0; ii < m; ii++)
                {
                    int i = cellList[ii];
                    var (a1, b1) = segs[i];
                    double d1x = b1.X - a1.X, d1y = b1.Y - a1.Y;
                    double l1 = Math.Sqrt(d1x * d1x + d1y * d1y);
                    if (l1 < 1e-6) continue;

                    for (int jj = ii + 1; jj < m; jj++)
                    {
                        int j = cellList[jj];
                        int lo = i < j ? i : j, hi = i < j ? j : i;
                        if (!checkedPairs.Add(((long)lo << 32) | (uint)hi)) continue;

                        var (a2, b2) = segs[j];
                        double d2x = b2.X - a2.X, d2y = b2.Y - a2.Y;
                        double l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
                        if (l2 < 1e-6) continue;

                        double denom = d1x * d2y - d1y * d2x;
                        if (Math.Abs(denom) > 1e-6 * l1 * l2)
                        {
                            double rx = a2.X - a1.X, ry = a2.Y - a1.Y;
                            double t = (rx * d2y - ry * d2x) / denom;
                            double u = (rx * d1y - ry * d1x) / denom;
                            double tol1 = snapTolDrw / l1;
                            double tol2 = snapTolDrw / l2;
                            if (t >= -tol1 && t <= 1.0 + tol1 && u >= -tol2 && u <= 1.0 + tol2)
                            {
                                splitParams[i].Add(Math.Max(0.0, Math.Min(1.0, t)));
                                splitParams[j].Add(Math.Max(0.0, Math.Min(1.0, u)));
                            }
                        }
                        else
                        {
                            // تقسيم القطع المتطابقة أو المتداخلة على استقامة واحدة
                            double ux1 = d1x / l1, uy1 = d1y / l1;
                            double perp = Math.Abs((a2.X - a1.X) * (-uy1) + (a2.Y - a1.Y) * ux1);
                            if (perp <= colPerpTol)
                            {
                                double ta = ((a2.X - a1.X) * ux1 + (a2.Y - a1.Y) * uy1) / l1;
                                double tb = ((b2.X - a1.X) * ux1 + (b2.Y - a1.Y) * uy1) / l1;
                                if (ta > 1e-4 && ta < 1.0 - 1e-4) splitParams[i].Add(ta);
                                if (tb > 1e-4 && tb < 1.0 - 1e-4) splitParams[i].Add(tb);

                                double ux2 = d2x / l2, uy2 = d2y / l2;
                                double ua = ((a1.X - a2.X) * ux2 + (a1.Y - a2.Y) * uy2) / l2;
                                double ub = ((b1.X - a2.X) * ux2 + (b1.Y - a2.Y) * uy2) / l2;
                                if (ua > 1e-4 && ua < 1.0 - 1e-4) splitParams[j].Add(ua);
                                if (ub > 1e-4 && ub < 1.0 - 1e-4) splitParams[j].Add(ub);
                            }
                        }
                    }
                }
            }

            return splitParams;
        }

        // =====================================================================
        // 4. لحام الرؤوس المتقاربة وبناء الرسم البياني المستوي وإزالة الذيول السائبة
        // =====================================================================
        private static Dictionary<int, HashSet<int>> BuildWeldedPlanarGraph(
            List<(Point2d A, Point2d B)> segs,
            List<double>[] splitParams,
            double snapTolDrw,
            List<Point2d> vertsOut)
        {
            double gridStep = Math.Max(snapTolDrw * 1.25, 1e-5);
            long CellKey(int gx, int gy) => ((long)gx << 32) | (uint)gy;
            var vGrid = new Dictionary<long, List<int>>(segs.Count);

            int GetOrCreateVertex(Point2d pt)
            {
                int bx = (int)Math.Floor(pt.X / gridStep);
                int by = (int)Math.Floor(pt.Y / gridStep);
                int bestId = -1;
                double bestD = snapTolDrw + 1e-9;

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!vGrid.TryGetValue(CellKey(bx + dx, by + dy), out var cands)) continue;
                        for (int k = 0; k < cands.Count; k++)
                        {
                            int vid = cands[k];
                            double d = vertsOut[vid].GetDistanceTo(pt);
                            if (d <= snapTolDrw && d < bestD)
                            {
                                bestD = d;
                                bestId = vid;
                            }
                        }
                    }
                }

                if (bestId >= 0) return bestId;

                int id = vertsOut.Count;
                vertsOut.Add(pt);
                long ck = CellKey(bx, by);
                if (!vGrid.TryGetValue(ck, out var bucket)) { bucket = new List<int>(4); vGrid[ck] = bucket; }
                bucket.Add(id);
                return id;
            }

            var adj = new Dictionary<int, HashSet<int>>(segs.Count);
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
                    if (ts[k] - prevT < 1e-6) continue;
                    prevT = ts[k];
                    Point2d p = new Point2d(a.X + dx * ts[k], a.Y + dy * ts[k]);
                    int curV = GetOrCreateVertex(p);
                    if (curV != prevV) AddEdge(prevV, curV);
                    prevV = curV;
                }
            }

            return adj;
        }

        private static int PruneDanglingEdges(Dictionary<int, HashSet<int>> adj)
        {
            var queue = new Queue<int>();
            foreach (var kv in adj)
                if (kv.Value.Count <= 1) queue.Enqueue(kv.Key);

            int pruned = 0;
            while (queue.Count > 0)
            {
                int v = queue.Dequeue();
                if (!adj.TryGetValue(v, out var nbrs) || nbrs.Count != 1) continue;
                int u = nbrs.First();
                nbrs.Clear();
                pruned++;

                if (adj.TryGetValue(u, out var uNbrs))
                {
                    uNbrs.Remove(v);
                    if (uNbrs.Count == 1) queue.Enqueue(u);
                }
            }
            return pruned;
        }

        // =====================================================================
        // 5. تتبع الأوجه المغلقة الصغرى (DCEL Half-Edge Face Traversal)
        // =====================================================================
        private static List<(double SignedAreaDrw, List<Point2d> Polygon)> TraverseDcelFaces(
            List<Point2d> verts,
            Dictionary<int, HashSet<int>> adj,
            DrawingUnitContext units,
            out List<Point2d> bestOuterPoly)
        {
            bestOuterPoly = null;
            double bestOuterAbsArea = 0.0;
            var interiorFaces = new List<(double SignedAreaDrw, List<Point2d> Polygon)>();

            // ترتيب الحواف الخارجة عند كل عقدة عكس عقارب الساعة (-π .. +π)
            var sortedAdj = new Dictionary<int, List<int>>(adj.Count);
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
            double minOuterAreaDrw = units.M2ToDrwArea(5.0);

            foreach (var kv in sortedAdj)
            {
                int startU = kv.Key;
                var nbrs = kv.Value;
                for (int nIdx = 0; nIdx < nbrs.Count; nIdx++)
                {
                    int startV = nbrs[nIdx];
                    if (visitedHalfEdges.Contains(HeKey(startU, startV))) continue;

                    var loopIds = new List<int>(16);
                    int cu = startU, cv = startV;
                    bool closedOk = false;

                    for (int guard = 0; guard < 6000; guard++)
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

                    var poly = new List<Point2d>(loopIds.Count);
                    for (int k = 0; k < loopIds.Count; k++) poly.Add(verts[loopIds[k]]);

                    double signedArea = ComputeSignedAreaDrw(poly);
                    if (signedArea < -minOuterAreaDrw)
                    {
                        double absA = -signedArea;
                        if (absA > bestOuterAbsArea)
                        {
                            bestOuterAbsArea = absA;
                            poly.Reverse();
                            bestOuterPoly = SimplifyCollinearPolygon(poly, units.MmToDrw(12.0));
                        }
                        continue;
                    }

                    if (signedArea > 1e-6)
                        interiorFaces.Add((signedArea, poly));
                }
            }

            return interiorFaces;
        }

        // =====================================================================
        // 6. حساب المركز البصري الحقيقي + نصف قطر أكبر دائرة داخلية (Mapbox Polylabel Quadtree)
        // =====================================================================
        public static Point2d ComputePoleOfInaccessibility(
            List<Point2d> poly, double precisionDrw, out double inscribedRadiusDrw)
        {
            inscribedRadiusDrw = 0.0;
            if (poly == null || poly.Count < 3) return Point2d.Origin;

            GetBounds(poly, out double minX, out double minY, out double maxX, out double maxY);
            double width = maxX - minX;
            double height = maxY - minY;
            double cellSize = Math.Min(width, height);
            if (cellSize <= 1e-9)
                return new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);

            double eps = Math.Max(precisionDrw, cellSize * 1e-4);
            double sqrt2 = Math.Sqrt(2.0);
            double half = cellSize * 0.5;

            PolylabelCell MakeCell(double cx, double cy, double h)
            {
                double d = PointToPolygonSignedDist(new Point2d(cx, cy), poly);
                return new PolylabelCell
                {
                    X = cx,
                    Y = cy,
                    HalfSize = h,
                    Dist = d,
                    MaxDist = d + h * sqrt2
                };
            }

            // نقطة بداية: مركز الثقل الهندسي + مركز الصندوق المحيط
            Point2d centroid = ComputeAreaCentroid(poly);
            PolylabelCell best = MakeCell(centroid.X, centroid.Y, 0.0);
            PolylabelCell bboxCell = MakeCell((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0.0);
            if (bboxCell.Dist > best.Dist) best = bboxCell;

            var heap = new PolylabelMaxHeap();
            for (double x = minX; x < maxX; x += cellSize)
            {
                for (double y = minY; y < maxY; y += cellSize)
                {
                    var cell = MakeCell(x + half, y + half, half);
                    heap.Push(cell);
                    if (cell.Dist > best.Dist) best = cell;
                }
            }

            int iterGuard = 1800;
            while (heap.Count > 0 && iterGuard-- > 0)
            {
                var cell = heap.Pop();
                if (cell.Dist > best.Dist) best = cell;
                if (cell.MaxDist - best.Dist <= eps) continue;

                double nh = cell.HalfSize * 0.5;
                if (nh <= eps * 0.25) continue;

                PolylabelCell c1 = MakeCell(cell.X - nh, cell.Y - nh, nh);
                PolylabelCell c2 = MakeCell(cell.X + nh, cell.Y - nh, nh);
                PolylabelCell c3 = MakeCell(cell.X - nh, cell.Y + nh, nh);
                PolylabelCell c4 = MakeCell(cell.X + nh, cell.Y + nh, nh);

                if (c1.Dist > best.Dist) best = c1;
                if (c2.Dist > best.Dist) best = c2;
                if (c3.Dist > best.Dist) best = c3;
                if (c4.Dist > best.Dist) best = c4;

                if (c1.MaxDist - best.Dist > eps) heap.Push(c1);
                if (c2.MaxDist - best.Dist > eps) heap.Push(c2);
                if (c3.MaxDist - best.Dist > eps) heap.Push(c3);
                if (c4.MaxDist - best.Dist > eps) heap.Push(c4);
            }

            inscribedRadiusDrw = Math.Max(0.0, best.Dist);
            return new Point2d(best.X, best.Y);
        }

        // =====================================================================
        // 7. طرد الأغلفة الخارجية المنفصلة للحوائط المزدوجة (Outer Double-Line Shell Filter)
        // =====================================================================
        private static List<RevitRoomModel> RejectOuterDoubleLineShells(
            List<RevitRoomModel> candidates, out int rejectedCount, out List<Point2d> largestShellPoly)
        {
            rejectedCount = 0;
            largestShellPoly = null;
            if (candidates.Count <= 1) return candidates;

            double largestShellArea = 0.0;
            var kept = new List<RevitRoomModel>(candidates.Count);

            for (int i = 0; i < candidates.Count; i++)
            {
                var cur = candidates[i];
                int containedCount = 0;
                double containedAreaSum = 0.0;

                for (int j = 0; j < candidates.Count; j++)
                {
                    if (i == j) continue;
                    var other = candidates[j];
                    if (other.AreaM2 >= cur.AreaM2 * 0.96) continue;
                    if (other.VisualCentroid.X < cur.MinX || other.VisualCentroid.X > cur.MaxX ||
                        other.VisualCentroid.Y < cur.MinY || other.VisualCentroid.Y > cur.MaxY)
                        continue;

                    if (IsPointInsidePolygon(other.VisualCentroid, cur.Polygon))
                    {
                        containedCount++;
                        containedAreaSum += other.AreaM2;
                    }
                }

                // إذا كان المضلع يغلّف غرفتين أو أكثر (> 50% من مساحته) أو غرفة واحدة (> 68% من مساحته) فهو غلاف حائط خارجي وليس غرفة!
                bool isOuterShell =
                    (containedCount >= 2 && containedAreaSum >= cur.AreaM2 * 0.50) ||
                    (containedCount == 1 && containedAreaSum >= cur.AreaM2 * 0.68);

                if (isOuterShell)
                {
                    rejectedCount++;
                    if (cur.AreaM2 > largestShellArea)
                    {
                        largestShellArea = cur.AreaM2;
                        largestShellPoly = cur.Polygon;
                    }
                    continue;
                }

                kept.Add(cur);
            }

            return kept;
        }

        // =====================================================================
        // 8. ربط الأبواب بالغرف (Door-to-Room Linker) + مطابقة النصوص + الترتيب المكاني
        // =====================================================================
        private static int LinkDoorsToRooms(
            List<RevitRoomModel> rooms, List<DoorOpeningInfo> doors, DrawingUnitContext units)
        {
            if (rooms == null || doors == null || rooms.Count == 0 || doors.Count == 0) return 0;

            foreach (var d in doors) d.ConnectedRoomNumbers.Clear();
            foreach (var r in rooms) r.ConnectedDoors.Clear();

            double edgeTolDrw = units.MmToDrw(280.0);
            double probeOffDrw = units.MmToDrw(340.0);
            double maxProbeEdgeDist = units.MmToDrw(420.0);
            int totalLinks = 0;

            foreach (var d in doors)
            {
                Vector2d sw = d.SwingDirection.Length > 1e-4 ? d.SwingDirection.GetNormal() : Vector2d.YAxis;
                Point2d probePlus = d.MidPoint + sw * probeOffDrw;
                Point2d probeMinus = d.MidPoint - sw * probeOffDrw;
                double boxPad = edgeTolDrw + d.WidthDrw + probeOffDrw;

                foreach (var rm in rooms)
                {
                    if (d.MidPoint.X < rm.MinX - boxPad || d.MidPoint.X > rm.MaxX + boxPad ||
                        d.MidPoint.Y < rm.MinY - boxPad || d.MidPoint.Y > rm.MaxY + boxPad)
                        continue;

                    double dMidEdge = DistanceToPolygonEdges(d.MidPoint, rm.Polygon);
                    bool touchesEdge = dMidEdge <= edgeTolDrw;

                    if (!touchesEdge && dMidEdge <= maxProbeEdgeDist)
                    {
                        touchesEdge = IsPointInsidePolygon(probePlus, rm.Polygon) ||
                                      IsPointInsidePolygon(probeMinus, rm.Polygon);
                    }

                    if (!touchesEdge)
                    {
                        double dStart = DistanceToPolygonEdges(d.StartPt, rm.Polygon);
                        double dEnd = DistanceToPolygonEdges(d.EndPt, rm.Polygon);
                        if (dStart <= edgeTolDrw * 1.15 && dEnd <= edgeTolDrw * 1.15)
                            touchesEdge = true;
                    }

                    if (touchesEdge)
                    {
                        if (!rm.ConnectedDoors.Contains(d))
                        {
                            rm.ConnectedDoors.Add(d);
                            totalLinks++;
                        }
                        if (!d.ConnectedRoomNumbers.Contains(rm.RoomNumber))
                            d.ConnectedRoomNumbers.Add(rm.RoomNumber);
                    }
                }
            }

            return totalLinks;
        }

        private static void MatchRoomNamesFromTexts(
            List<RevitRoomModel> rooms, List<RoomTextAnchor> anchors, DrawingUnitContext units)
        {
            if (rooms == null || anchors == null || anchors.Count == 0) return;
            double edgeNear = units.MmToDrw(60.0);

            foreach (var rm in rooms)
            {
                var inside = new List<RoomTextAnchor>();
                foreach (var t in anchors)
                {
                    if (t.Position.X < rm.MinX - edgeNear || t.Position.X > rm.MaxX + edgeNear ||
                        t.Position.Y < rm.MinY - edgeNear || t.Position.Y > rm.MaxY + edgeNear)
                        continue;

                    if (IsPointInsidePolygon(t.Position, rm.Polygon) || DistanceToPolygonEdges(t.Position, rm.Polygon) <= edgeNear)
                        inside.Add(t);
                }

                if (inside.Count == 0)
                {
                    rm.Name = "ROOM";
                    continue;
                }

                // تفضيل النصوص الوصفية الحقيقية واستبعاد الأبعاد والأرقام المجردة
                var wordLabels = inside
                    .Where(t => !string.IsNullOrWhiteSpace(t.Text) && !PureNumericOrDimRegex.IsMatch(t.Text.Trim()))
                    .OrderByDescending(t => t.Position.Y)
                    .ThenBy(t => t.Position.X)
                    .Select(t => t.Text.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(2)
                    .ToList();

                if (wordLabels.Count > 0)
                {
                    string joined = string.Join(" ", wordLabels);
                    if (joined.Length > 36) joined = joined.Substring(0, 36).Trim();
                    rm.Name = joined;
                }
                else
                {
                    rm.Name = "ROOM";
                }
            }
        }

        /// <summary>
        /// ترتيب مكاني منطقي للغرف: من الأعلى للأسفل (تجميع صفوف) ثم من اليسار لليمين داخل كل صف!
        /// </summary>
        public static void SortRoomsTopToBottomLeftToRight(List<RevitRoomModel> rooms, DrawingUnitContext units)
        {
            if (rooms == null || rooms.Count <= 1) return;

            double avgH = rooms.Average(r => r.MaxY - r.MinY);
            double rowBand = Math.Max(units.MetersToDrw(2.2), avgH * 0.45);

            var byY = rooms.OrderByDescending(r => r.VisualCentroid.Y).ToList();
            var rows = new List<List<RevitRoomModel>>();

            foreach (var rm in byY)
            {
                if (rows.Count == 0)
                {
                    rows.Add(new List<RevitRoomModel> { rm });
                }
                else
                {
                    var curRow = rows[rows.Count - 1];
                    double anchorY = curRow[0].VisualCentroid.Y;
                    if (anchorY - rm.VisualCentroid.Y <= rowBand)
                        curRow.Add(rm);
                    else
                        rows.Add(new List<RevitRoomModel> { rm });
                }
            }

            rooms.Clear();
            foreach (var row in rows)
            {
                row.Sort((a, b) => a.VisualCentroid.X.CompareTo(b.VisualCentroid.X));
                rooms.AddRange(row);
            }
        }

        // =====================================================================
        // أدوات هندسية مستوية دقيقة (Point-in-Polygon, Signed Area, Simplify, Distances)
        // =====================================================================
        public static bool IsPointInsidePolygon(Point2d pt, List<Point2d> poly)
        {
            if (poly == null || poly.Count < 3) return false;
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Point2d pi = poly[i];
                Point2d pj = poly[j];
                if (((pi.Y > pt.Y) != (pj.Y > pt.Y)) &&
                    (pt.X < (pj.X - pi.X) * (pt.Y - pi.Y) / (pj.Y - pi.Y) + pi.X))
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        public static double DistanceToPolygonEdges(Point2d pt, List<Point2d> poly)
        {
            if (poly == null || poly.Count < 2) return double.MaxValue;
            double minD2 = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                double d2 = DistancePointToSegmentSq(pt, poly[i], poly[(i + 1) % n]);
                if (d2 < minD2) minD2 = d2;
            }
            return Math.Sqrt(minD2);
        }

        public static double PointToPolygonSignedDist(Point2d pt, List<Point2d> poly)
        {
            bool inside = false;
            double minD2 = double.MaxValue;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[j];
                if (((a.Y > pt.Y) != (b.Y > pt.Y)) &&
                    (pt.X < (b.X - a.X) * (pt.Y - a.Y) / (b.Y - a.Y) + a.X))
                {
                    inside = !inside;
                }

                double d2 = DistancePointToSegmentSq(pt, a, b);
                if (d2 < minD2) minD2 = d2;
            }
            return Math.Sqrt(minD2) * (inside ? 1.0 : -1.0);
        }

        public static double ComputeSignedAreaDrw(List<Point2d> poly)
        {
            if (poly == null || poly.Count < 3) return 0.0;
            double s = 0.0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                s += a.X * b.Y - b.X * a.Y;
            }
            return 0.5 * s;
        }

        private static double ComputePerimeterDrw(List<Point2d> poly)
        {
            if (poly == null || poly.Count < 2) return 0.0;
            double p = 0.0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
                p += poly[i].GetDistanceTo(poly[(i + 1) % n]);
            return p;
        }

        private static Point2d ComputeAreaCentroid(List<Point2d> poly)
        {
            double a6 = 0.0, cx = 0.0, cy = 0.0;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d p0 = poly[i];
                Point2d p1 = poly[(i + 1) % n];
                double cr = p0.X * p1.Y - p1.X * p0.Y;
                a6 += cr;
                cx += (p0.X + p1.X) * cr;
                cy += (p0.Y + p1.Y) * cr;
            }
            if (Math.Abs(a6) < 1e-9)
                return new Point2d(poly.Average(p => p.X), poly.Average(p => p.Y));
            return new Point2d(cx / (3.0 * a6), cy / (3.0 * a6));
        }

        private static List<Point2d> SimplifyCollinearPolygon(List<Point2d> raw, double minEdgeDrw)
        {
            var pts = new List<Point2d>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                if (pts.Count == 0 || pts[pts.Count - 1].GetDistanceTo(raw[i]) >= minEdgeDrw)
                    pts.Add(raw[i]);
            }
            if (pts.Count > 2 && pts[0].GetDistanceTo(pts[pts.Count - 1]) < minEdgeDrw)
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
                    if (v1.Length > 1e-6 && v2.Length > 1e-6)
                    {
                        double sinA = Math.Abs((v1.X * v2.Y - v1.Y * v2.X) / (v1.Length * v2.Length));
                        double dotA = (v1.X * v2.X + v1.Y * v2.Y) / (v1.Length * v2.Length);
                        if (sinA < 0.012 && dotA > 0.0) continue;
                    }
                    next.Add(curr);
                }
                pts = next;
            }
            return pts.Count >= 3 ? pts : raw;
        }

        private static void GetBounds(List<Point2d> poly, out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = double.MaxValue; minY = double.MaxValue;
            maxX = double.MinValue; maxY = double.MinValue;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2d p = poly[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        private static double DistancePointToSegment(Point2d p, Point2d a, Point2d b) =>
            Math.Sqrt(DistancePointToSegmentSq(p, a, b));

        private static double DistancePointToSegmentSq(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-12)
            {
                double ox = p.X - a.X, oy = p.Y - a.Y;
                return ox * ox + oy * oy;
            }
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            double px = p.X - (a.X + t * dx);
            double py = p.Y - (a.Y + t * dy);
            return px * px + py * py;
        }

        private static Point2d ClosestPointOnSegment(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) return a;
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            return new Point2d(a.X + t * dx, a.Y + t * dy);
        }
    }
}
