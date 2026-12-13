using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    /// <summary>
    /// المرحلة 1 — المعالج الهندسي المسبق (GeometryPreprocessor):
    /// - تسطيح كامل لـ Z = 0 + استخراج Line / Polyline / Polyline2d / Mline + تفجير BlockReference و Xref في الذاكرة بدون تعديل اللوحة
    /// - كشف وحدات الرسم تلقائياً من INSUNITS (أو استدلال هندسي للوحات Unitless)
    /// - كشف الأبواب بطريقتين متكاملتين: (1) Block/Arc Swing Detector + (2) Wall-Gap Opener Detector (مع إغلاق وجهي الحائط المزدوج)
    /// - دمج الحوائط + الجسور الافتراضية للأبواب + خطوط فصل الغرف A-ROOM-SEPARATION في الترتيب المستوي الموحد
    /// </summary>
    public static class GeometryPreprocessor
    {
        private struct RawSeg
        {
            public Point2d A;
            public Point2d B;
            public string RawLayer;
            public string CleanLayer;
            public bool IsSeparation;
            public bool IsExplicitWall;
            public bool IsDoorLayer;
        }

        private struct RawArc
        {
            public Point2d Center;
            public Point2d StartPt;
            public Point2d EndPt;
            public Point2d MidPt;
            public double Radius;
            public double SweepRad;
            public string Layer;
            public ObjectId SourceId;
            public bool FromDoorBlock;
        }

        private struct PendingDoorBlockFallback
        {
            public ObjectId SourceId;
            public Point2d Position;
            public Point2d MinPt;
            public Point2d MaxPt;
            public double RotationRad;
            public string Layer;
        }

        private static readonly string[] IgnoredMepPrefixes =
        {
            "M-DUCT", "M-SMOKE", "M-HVAC", "M-HANGER", "P-FIRE", "P-CHW", "P-PVC", "P-PPR", "P-HDPE",
            "P-PIPE", "P-DRAIN", "P-WATER", "P-HANGER", "FA-", "CO-", "LS-", "E-POWER", "E-LIGHT", "ELV-",
            "MEP-", "A-ROOM-BOUNDARY", "A-ROOM-TAG", "A-DOOR-DETECTED", "ARCH-ORIGINAL-BACKUP",
            "REV-AI-CODE-CHECK", "ARCH-SCAN-"
        };

        private static readonly string[] IgnoredNonWallKeywords =
        {
            "DIM", "HATCH", "FURN", "FURNITURE", "TEXT", "ANNO", "GRID", "AXIS", "AXES",
            "CENTER", "CL-", "TITLE", "BORDER", "DEFPOINTS", "ELEC", "LIGHT", "SWITCH",
            "FIXT", "SANITARY", "TREE", "LANDSCAPE", "CAR", "VEHICLE", "SYMBOL", "TAG",
            "أثاث", "فرش", "أبعاد", "محاور", "تهشير"
        };

        /// <summary>
        /// نقطة الدخول الرئيسية للمرحلة 1: تحلل الكيانات المحددة (أو كامل Model Space) وتبني الترتيب المستوي الموحد.
        /// </summary>
        public static PreprocessedPlanData Preprocess(
            Database db,
            IEnumerable<ObjectId> selectedIds,
            RevitRoomSettings settings)
        {
            var data = new PreprocessedPlanData();
            if (db == null) return data;
            if (settings == null) settings = RevitRoomSettings.Current;

            var rawSegs = new List<RawSeg>(1024);
            var rawArcs = new List<RawArc>(128);
            var fallbackDoorBlocks = new List<PendingDoorBlockFallback>();

            double rawMinX = double.MaxValue, rawMinY = double.MaxValue;
            double rawMaxX = double.MinValue, rawMaxY = double.MinValue;

            void ExpandRaw(Point2d p)
            {
                if (p.X < rawMinX) rawMinX = p.X;
                if (p.Y < rawMinY) rawMinY = p.Y;
                if (p.X > rawMaxX) rawMaxX = p.X;
                if (p.Y > rawMaxY) rawMaxY = p.Y;
            }

            // =================================================================
            // المرور 1: استخراج كافة الهندسة الخام إلى الذاكرة (Z=0) بدون لمس اللوحة
            // =================================================================
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                List<ObjectId> targetIds;
                if (selectedIds != null)
                {
                    targetIds = selectedIds.Where(id => !id.IsNull && !id.IsErased).Distinct().ToList();
                }
                else
                {
                    targetIds = new List<ObjectId>();
                    foreach (ObjectId oid in space)
                    {
                        if (!oid.IsNull && !oid.IsErased)
                            targetIds.Add(oid);
                    }
                }

                // تضمين خطوط فصل الغرف A-ROOM-SEPARATION تلقائياً حتى لو لم تدخل في نافذة التحديد
                var idSet = new HashSet<ObjectId>(targetIds);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased || idSet.Contains(oid)) continue;
                    if (tr.GetObject(oid, OpenMode.ForRead) is Entity sepEnt &&
                        string.Equals(StripXrefPrefix(sepEnt.Layer ?? ""), RoomBoundaryLayers.SeparationLine, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIds.Add(oid);
                        idSet.Add(oid);
                    }
                }

                foreach (ObjectId oid in targetIds)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    string rawLyr = ent.Layer ?? "0";
                    if (IsLayerOffOrFrozen(tr, lt, rawLyr)) continue;

                    string cleanUpper = StripXrefPrefix(rawLyr).ToUpperInvariant();
                    if (IsIgnoredMepLayer(cleanUpper)) continue;

                    data.SourceEntityIds.Add(oid);

                    CollectEntityInMemory(
                        tr, lt, ent, Matrix3d.Identity, depth: 0,
                        parentLayerOverride: null,
                        settings: settings,
                        rawSegs: rawSegs,
                        rawArcs: rawArcs,
                        fallbackDoorBlocks: fallbackDoorBlocks,
                        textAnchors: data.TextAnchors,
                        data: data,
                        expandRaw: ExpandRaw);
                }

                tr.Commit();
            }

            if (rawSegs.Count == 0 && rawArcs.Count == 0)
                return data;

            // =================================================================
            // المرور 2: تحديد وحدة الرسم الفعلية (INSUNITS + استدلال هندسي ذكي)
            // =================================================================
            double? planSpan = (rawMaxX > rawMinX && rawMaxY > rawMinY)
                ? (double?)Math.Max(rawMaxX - rawMinX, rawMaxY - rawMinY)
                : null;

            double? medianDoorArcR = null;
            var candidateDoorArcRadii = rawArcs
                .Where(a => a.SweepRad >= 0.40 && a.SweepRad <= 2.45 && a.Radius > 1e-3)
                .Select(a => a.Radius)
                .OrderBy(r => r)
                .ToList();
            if (candidateDoorArcRadii.Count > 0)
                medianDoorArcR = candidateDoorArcRadii[candidateDoorArcRadii.Count / 2];

            DrawingUnitContext units = DrawingUnitContext.Resolve(db, settings.UnitOverride, planSpan, medianDoorArcR);
            data.Units = units;

            double minWallLenDrw = units.MmToDrw(60.0);
            double maxWallLenDrw = units.MmToDrw(350000.0);
            double minDoorDrw = units.MmToDrw(Math.Max(400.0, settings.MinDoorGapMm));
            double maxDoorDrw = units.MmToDrw(Math.Max(settings.MinDoorGapMm + 100.0, settings.MaxDoorGapMm));
            double snapTolDrw = units.MmToDrw(Math.Max(8.0, Math.Min(45.0, settings.MicroGapSnapMm)));

            // تصفية القطع الطولية الصالحة
            var validSegs = new List<RawSeg>(rawSegs.Count);
            foreach (var s in rawSegs)
            {
                double len = s.A.GetDistanceTo(s.B);
                if (len < minWallLenDrw || len > maxWallLenDrw) continue;
                validSegs.Add(s);
            }

            // =================================================================
            // المرور 3: كشف الأبواب (الطريقة 1 — Block / Arc Swing Detector)
            //           وعزل ضلف الأبواب عن الحوائط + إغلاق وجهي الحائط المزدوج!
            // =================================================================
            var excludedLeafIndices = new HashSet<int>();
            int doorSeq = 1;

            foreach (var arc in rawArcs)
            {
                if (arc.Radius < minDoorDrw * 0.72 || arc.Radius > maxDoorDrw * 1.05) continue;
                if (arc.SweepRad < (24.0 * Math.PI / 180.0) || arc.SweepRad > (145.0 * Math.PI / 180.0)) continue;

                // البحث عن ضلفة الباب المتصلة بمركز القوس وطرفي القوس
                bool leafAtStart = false;
                bool leafAtEnd = false;
                double leafTol = Math.Max(arc.Radius * 0.22, units.MmToDrw(140.0));

                for (int i = 0; i < validSegs.Count; i++)
                {
                    var seg = validSegs[i];
                    if (seg.IsSeparation) continue;
                    double sLen = seg.A.GetDistanceTo(seg.B);
                    if (sLen > arc.Radius * 1.28) continue;

                    double dA = seg.A.GetDistanceTo(arc.Center);
                    double dB = seg.B.GetDistanceTo(arc.Center);
                    if (dA > arc.Radius * 1.25 || dB > arc.Radius * 1.25) continue;

                    if (sLen >= arc.Radius * 0.62 && sLen <= arc.Radius * 1.22)
                    {
                        bool aNearC = dA <= leafTol;
                        bool bNearC = dB <= leafTol;
                        if (aNearC || bNearC)
                        {
                            Point2d farPt = aNearC ? seg.B : seg.A;
                            if (farPt.GetDistanceTo(arc.StartPt) <= leafTol * 1.25)
                            {
                                leafAtStart = true;
                                excludedLeafIndices.Add(i);
                            }
                            if (farPt.GetDistanceTo(arc.EndPt) <= leafTol * 1.25)
                            {
                                leafAtEnd = true;
                                excludedLeafIndices.Add(i);
                            }
                        }
                    }
                    else if (sLen <= units.MmToDrw(140.0))
                    {
                        // سمك ضلفة الباب القصيرة عند طرف القوس
                        if (seg.A.GetDistanceTo(arc.StartPt) <= leafTol || seg.B.GetDistanceTo(arc.StartPt) <= leafTol ||
                            seg.A.GetDistanceTo(arc.EndPt) <= leafTol || seg.B.GetDistanceTo(arc.EndPt) <= leafTol)
                        {
                            excludedLeafIndices.Add(i);
                        }
                    }
                }

                // تحديد نقطة الحلق المقابل (Strike) وطرف الضلفة المفتوحة (LeafTip)
                Point2d strikePt;
                Point2d leafTip;
                if (leafAtStart && !leafAtEnd)
                {
                    strikePt = arc.EndPt;
                    leafTip = arc.StartPt;
                }
                else if (leafAtEnd && !leafAtStart)
                {
                    strikePt = arc.StartPt;
                    leafTip = arc.EndPt;
                }
                else
                {
                    int scoreStart = ScoreWallCollinearity(arc.Center, arc.StartPt, validSegs, excludedLeafIndices, units);
                    int scoreEnd = ScoreWallCollinearity(arc.Center, arc.EndPt, validSegs, excludedLeafIndices, units);
                    if (scoreStart > scoreEnd)
                    {
                        strikePt = arc.StartPt;
                        leafTip = arc.EndPt;
                    }
                    else if (scoreEnd > scoreStart)
                    {
                        strikePt = arc.EndPt;
                        leafTip = arc.StartPt;
                    }
                    else
                    {
                        double dStart = NearestWallEndpointDist(arc.StartPt, validSegs, excludedLeafIndices, units);
                        double dEnd = NearestWallEndpointDist(arc.EndPt, validSegs, excludedLeafIndices, units);
                        strikePt = dStart <= dEnd ? arc.StartPt : arc.EndPt;
                        leafTip = dStart <= dEnd ? arc.EndPt : arc.StartPt;
                    }
                }

                // استبعاد أي خطوط متوازية لضلفة الباب المفتوحة (مثل ضلفة باب مرسومة بخطين متوازيين)
                ExcludeParallelLeafSegments(arc.Center, leafTip, strikePt, arc.Radius, validSegs, excludedLeafIndices, units);

                Vector2d jambVec = strikePt - arc.Center;
                double jambLen = jambVec.Length;
                if (jambLen < minDoorDrw * 0.65 || jambLen > maxDoorDrw * 1.15) continue;

                Point2d midPt = new Point2d((arc.Center.X + strikePt.X) * 0.5, (arc.Center.Y + strikePt.Y) * 0.5);
                if (data.Doors.Any(d => d.MidPoint.GetDistanceTo(midPt) <= minDoorDrw * 0.45))
                    continue;

                Vector2d uJamb = jambVec / jambLen;
                Vector2d pLeft = new Vector2d(-uJamb.Y, uJamb.X);
                Vector2d toLeaf = leafTip - arc.Center;
                Vector2d swingDir = toLeaf.DotProduct(pLeft) >= 0.0 ? pLeft : -pLeft;

                int doorIndex = data.Doors.Count;
                var doorInfo = new DoorOpeningInfo
                {
                    DoorId = $"D-{doorSeq++:00}",
                    StartPt = arc.Center,
                    EndPt = strikePt,
                    MidPoint = midPt,
                    WidthDrw = jambLen,
                    WidthMm = Math.Round(units.DrwToMm(jambLen), 0),
                    SwingDirection = swingDir,
                    RotationRad = Math.Atan2(uJamb.Y, uJamb.X),
                    DetectedBy = arc.FromDoorBlock ? "BlockArc" : "LooseArc",
                    SourceLayer = arc.Layer,
                    SourceEntityId = arc.SourceId
                };
                data.Doors.Add(doorInfo);
                data.DoorsFromBlocksOrArcs++;

                // إضافة الجسر الافتراضي الأول على خط الحلق (ممتد قليلاً لضمان الإغلاق الطوبولوجي)
                double ext = Math.Max(snapTolDrw * 1.8, units.MmToDrw(85.0));
                AddVirtualDoorBridge(data, arc.Center - uJamb * ext, strikePt + uJamb * ext, arc.Layer, doorIndex);

                // إغلاق الوجه المقابل للحائط المزدوج (سمك 90..380 مم خلف المفصلة) لمنع تسرب الفراغ داخل تجويف الحائط!
                double oppOffset = FindOppositeWallFaceOffset(arc.Center, strikePt, uJamb, -swingDir, validSegs, excludedLeafIndices, units);
                if (oppOffset > units.MmToDrw(80.0) && oppOffset < units.MmToDrw(400.0))
                {
                    Vector2d shift = (-swingDir) * oppOffset;
                    AddVirtualDoorBridge(data, (arc.Center - uJamb * ext) + shift, (strikePt + uJamb * ext) + shift, arc.Layer, doorIndex);
                }
            }

            // دمج الأبواب المزدوجة (Double-Leaf Doors) التي تلتقي عند نقطة Strike مشتركة لتغلق الفتحة كاملة
            MergeDoubleLeafDoors(data, units, snapTolDrw);

            // معالجة بلوكات الأبواب الموجودة على طبقات الأبواب بدون قوس (مثل الأبواب المنزلقة Sliding Doors)
            foreach (var fb in fallbackDoorBlocks)
            {
                if (data.Doors.Any(d => d.MidPoint.GetDistanceTo(fb.Position) <= minDoorDrw * 0.75))
                    continue;

                double dx = Math.Abs(fb.MaxPt.X - fb.MinPt.X);
                double dy = Math.Abs(fb.MaxPt.Y - fb.MinPt.Y);
                double span = Math.Max(dx, dy);
                if (span < minDoorDrw * 0.75 || span > maxDoorDrw * 1.1) continue;

                Vector2d u = dx >= dy ? Vector2d.XAxis : Vector2d.YAxis;
                Point2d mid = new Point2d((fb.MinPt.X + fb.MaxPt.X) * 0.5, (fb.MinPt.Y + fb.MaxPt.Y) * 0.5);
                Point2d p1 = mid - u * (span * 0.5);
                Point2d p2 = mid + u * (span * 0.5);

                int doorIndex = data.Doors.Count;
                data.Doors.Add(new DoorOpeningInfo
                {
                    DoorId = $"D-{doorSeq++:00}",
                    StartPt = p1,
                    EndPt = p2,
                    MidPoint = mid,
                    WidthDrw = span,
                    WidthMm = Math.Round(units.DrwToMm(span), 0),
                    SwingDirection = new Vector2d(-u.Y, u.X),
                    RotationRad = Math.Atan2(u.Y, u.X),
                    DetectedBy = "BlockNoArc",
                    SourceLayer = fb.Layer,
                    SourceEntityId = fb.SourceId
                });
                data.DoorsFromBlocksOrArcs++;

                double ext = Math.Max(snapTolDrw * 1.8, units.MmToDrw(85.0));
                AddVirtualDoorBridge(data, p1 - u * ext, p2 + u * ext, fb.Layer, doorIndex);
            }

            data.ExcludedDoorLeafCount = excludedLeafIndices.Count;

            // =================================================================
            // المرور 4: تجميع خطوط الحوائط النظيفة وخطوط فصل الغرف A-ROOM-SEPARATION
            // =================================================================
            bool hasExplicitWallFilter = settings.WallLayers.Count > 0;
            bool hasAnyWallLayerMatch = validSegs.Any(s => !s.IsSeparation && !s.IsDoorLayer && s.IsExplicitWall);

            for (int i = 0; i < validSegs.Count; i++)
            {
                if (excludedLeafIndices.Contains(i)) continue;
                var seg = validSegs[i];

                if (seg.IsSeparation)
                {
                    var sep = new PlanarSegment2D
                    {
                        A = seg.A,
                        B = seg.B,
                        Kind = PlanarSegmentKind.RoomSeparation,
                        SourceLayer = seg.RawLayer,
                        DoorIndex = -1
                    };
                    data.SeparationSegments.Add(sep);
                    data.ExpandBounds(sep.A);
                    data.ExpandBounds(sep.B);
                    continue;
                }

                if (seg.IsDoorLayer && !hasExplicitWallFilter)
                    continue;

                if (hasExplicitWallFilter)
                {
                    if (!seg.IsExplicitWall) continue;
                }
                else if (hasAnyWallLayerMatch)
                {
                    if (!seg.IsExplicitWall && !LooksLikeWindowOrGlazingLayer(seg.CleanLayer))
                        continue;
                }

                var wall = new PlanarSegment2D
                {
                    A = seg.A,
                    B = seg.B,
                    Kind = PlanarSegmentKind.Wall,
                    SourceLayer = seg.RawLayer,
                    DoorIndex = -1
                };
                data.WallSegments.Add(wall);
                data.ExpandBounds(wall.A);
                data.ExpandBounds(wall.B);
            }

            // =================================================================
            // المرور 5: كاشف فتحات الأبواب من الفجوات بين الحوائط (الطريقة 2 — Wall-Gap Opener)
            //           يغلق الفتحات المتقابلة على استقامة واحدة (600..2400mm) + فتحات الزوايا (Corner T-Gaps)
            // =================================================================
            DetectAndBridgeWallGapDoors(data, units, minDoorDrw, maxDoorDrw, snapTolDrw, ref doorSeq);

            // =================================================================
            // المرور 6: دمج كل العناصر في الترتيب المستوي الموحد (Planar Line Arrangement)
            // =================================================================
            data.AllArrangementSegments.Capacity =
                data.WallSegments.Count + data.DoorBridgeSegments.Count + data.SeparationSegments.Count;
            data.AllArrangementSegments.AddRange(data.WallSegments);
            data.AllArrangementSegments.AddRange(data.DoorBridgeSegments);
            data.AllArrangementSegments.AddRange(data.SeparationSegments);

            return data;
        }

        // =====================================================================
        // الاستخراج التكراري في الذاكرة (Line, Polyline, Polyline2d, Mline, Block, XREF)
        // =====================================================================
        private static void CollectEntityInMemory(
            Transaction tr,
            LayerTable lt,
            Entity ent,
            Matrix3d xform,
            int depth,
            string parentLayerOverride,
            RevitRoomSettings settings,
            List<RawSeg> rawSegs,
            List<RawArc> rawArcs,
            List<PendingDoorBlockFallback> fallbackDoorBlocks,
            List<RoomTextAnchor> textAnchors,
            PreprocessedPlanData data,
            Action<Point2d> expandRaw)
        {
            if (ent == null || depth > 6) return;

            string rawLayer = ent.Layer ?? "0";
            if (rawLayer == "0" && !string.IsNullOrEmpty(parentLayerOverride))
                rawLayer = parentLayerOverride;

            if (depth > 0 && IsLayerOffOrFrozen(tr, lt, rawLayer)) return;

            string cleanLayer = StripXrefPrefix(rawLayer).ToUpperInvariant();
            if (IsIgnoredMepLayer(cleanLayer)) return;

            bool isSeparation = string.Equals(cleanLayer, RoomBoundaryLayers.SeparationLine, StringComparison.OrdinalIgnoreCase);
            bool isDoorLayer = IsMatchingUserLayer(rawLayer, cleanLayer, settings.DoorLayers) || LooksLikeDoorLayer(cleanLayer);
            bool isExplicitWall = settings.WallLayers.Count > 0
                ? IsMatchingUserLayer(rawLayer, cleanLayer, settings.WallLayers)
                : LooksLikeWallLayer(cleanLayer);

            // 1. النصوص المعمارية (لربط أسماء الغرف في المرحلة 2)
            if (ent is DBText dt)
            {
                Point3d p = (dt.HorizontalMode != TextHorizontalMode.TextLeft || dt.VerticalMode != TextVerticalMode.TextBase)
                    ? dt.AlignmentPoint : dt.Position;
                Point3d tp = p.TransformBy(xform);
                string txt = CleanCadText(dt.TextString);
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    textAnchors.Add(new RoomTextAnchor
                    {
                        Position = new Point2d(tp.X, tp.Y),
                        Text = txt,
                        HeightDrw = dt.Height
                    });
                }
                return;
            }
            if (ent is MText mt)
            {
                Point3d tp = mt.Location.TransformBy(xform);
                string txt = CleanCadText(mt.Text);
                if (!string.IsNullOrWhiteSpace(txt))
                {
                    textAnchors.Add(new RoomTextAnchor
                    {
                        Position = new Point2d(tp.X, tp.Y),
                        Text = txt,
                        HeightDrw = mt.TextHeight
                    });
                }
                return;
            }

            // 2. البلوكات و الـ XREF (تفجير افتراضي في الذاكرة بدون تعديل اللوحة)
            if (ent is BlockReference br)
            {
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    if (attId.IsNull || attId.IsErased) continue;
                    if (tr.GetObject(attId, OpenMode.ForRead) is AttributeReference att)
                    {
                        string atxt = CleanCadText(att.TextString);
                        if (!string.IsNullOrWhiteSpace(atxt))
                        {
                            Point3d ap = att.Position.TransformBy(xform);
                            textAnchors.Add(new RoomTextAnchor
                            {
                                Position = new Point2d(ap.X, ap.Y),
                                Text = atxt,
                                HeightDrw = att.Height
                            });
                        }
                    }
                }

                ObjectId btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                if (btrId.IsNull || btrId.IsErased) return;
                if (!(tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr) || btr.IsLayout) return;

                string bName = (btr.Name ?? br.Name ?? "").ToUpperInvariant();
                if (btr.IsFromExternalReference) data.ExtractedXrefCount++;
                else data.ExtractedBlockCount++;

                bool looksLikeDoorBlock = isDoorLayer || LooksLikeDoorBlockName(bName);
                if (!btr.IsFromExternalReference && !looksLikeDoorBlock && settings.WallLayers.Count == 0 && IsIgnoredNonWallLayer(bName))
                    return;

                Matrix3d childXform = xform * br.BlockTransform;

                // إذا كان بلوك باب: نستخرج أقواس الفتح فقط (بدون إدخال ضلفة الباب أو الحلق كحوائط!)
                if (looksLikeDoorBlock && !btr.IsFromExternalReference)
                {
                    int arcsBefore = rawArcs.Count;
                    CollectDoorBlockArcsRecursive(tr, btr, childXform, rawLayer, br.ObjectId, rawArcs, depth + 1, expandRaw);
                    if (rawArcs.Count == arcsBefore)
                    {
                        // بلوك باب بدون قوس (مثلاً باب منزلق): نحتفظ بأبعاده لإنشاء جسر افتراضي لاحقاً
                        try
                        {
                            Extents3d ext = br.GeometricExtents;
                            Point3d pMin = ext.MinPoint.TransformBy(xform);
                            Point3d pMax = ext.MaxPoint.TransformBy(xform);
                            Point3d bp = br.Position.TransformBy(xform);
                            fallbackDoorBlocks.Add(new PendingDoorBlockFallback
                            {
                                SourceId = br.ObjectId,
                                Position = new Point2d(bp.X, bp.Y),
                                MinPt = new Point2d(Math.Min(pMin.X, pMax.X), Math.Min(pMin.Y, pMax.Y)),
                                MaxPt = new Point2d(Math.Max(pMin.X, pMax.X), Math.Max(pMin.Y, pMax.Y)),
                                RotationRad = br.Rotation,
                                Layer = rawLayer
                            });
                        }
                        catch { }
                    }
                    return;
                }

                // تفجير تكراري لبلوكات المبنى وملفات الـ XREF في الذاكرة
                foreach (ObjectId cid in btr)
                {
                    if (cid.IsNull || cid.IsErased) continue;
                    Entity childEnt = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                    if (childEnt != null)
                    {
                        CollectEntityInMemory(
                            tr, lt, childEnt, childXform, depth + 1,
                            parentLayerOverride: rawLayer,
                            settings: settings,
                            rawSegs: rawSegs,
                            rawArcs: rawArcs,
                            fallbackDoorBlocks: fallbackDoorBlocks,
                            textAnchors: textAnchors,
                            data: data,
                            expandRaw: expandRaw);
                    }
                }
                return;
            }

            // إذا لم يكن خط فصل ولا باب ولا على طبقة مختارة من المستخدم، استبعد طبقات الأثاث والأبعاد والتهشير
            if (!isSeparation && !isDoorLayer && !isExplicitWall && settings.WallLayers.Count == 0 && IsIgnoredNonWallLayer(cleanLayer))
                return;

            // 3. Mline (حوائط متعددة الخطوط)
            if (ent is Mline ml)
            {
                data.ExtractedMlineCount++;
                ExplodeAndCollectInMemory(
                    tr, lt, ml, xform, depth, rawLayer, settings,
                    rawSegs, rawArcs, fallbackDoorBlocks, textAnchors, data, expandRaw);
                return;
            }

            // 4. Polyline2d / Polyline3d
            if (ent is Polyline2d || ent is Polyline3d)
            {
                ExplodeAndCollectInMemory(
                    tr, lt, ent, xform, depth, rawLayer, settings,
                    rawSegs, rawArcs, fallbackDoorBlocks, textAnchors, data, expandRaw);
                return;
            }

            // 5. Line (تسطيح مباشر لـ Z = 0)
            if (ent is AcadLine ln)
            {
                Point3d p1 = ln.StartPoint.TransformBy(xform);
                Point3d p2 = ln.EndPoint.TransformBy(xform);
                Point2d a = new Point2d(p1.X, p1.Y);
                Point2d b = new Point2d(p2.X, p2.Y);
                if (a.GetDistanceTo(b) > 1e-5)
                {
                    expandRaw(a);
                    expandRaw(b);
                    rawSegs.Add(new RawSeg
                    {
                        A = a,
                        B = b,
                        RawLayer = rawLayer,
                        CleanLayer = cleanLayer,
                        IsSeparation = isSeparation,
                        IsExplicitWall = isExplicitWall,
                        IsDoorLayer = isDoorLayer
                    });
                }
                return;
            }

            // 6. Arc (قوس باب مفكك)
            if (ent is Arc arc)
            {
                TryRecordTransformedArc(arc, xform, rawLayer, arc.ObjectId, fromDoorBlock: isDoorLayer, rawArcs, expandRaw);
                return;
            }

            // 7. Polyline (خطوط وأقواس مع تسطيح Z = 0)
            if (ent is DbPolyline pl)
            {
                if (pl.NumberOfVertices < 2) return;
                int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                for (int i = 0; i < segCount; i++)
                {
                    SegmentType st = pl.GetSegmentType(i);
                    if (st == SegmentType.Arc)
                    {
                        try
                        {
                            CircularArc2d ca = pl.GetArcSegment2dAt(i);
                            Point3d c3 = new Point3d(ca.Center.X, ca.Center.Y, 0.0).TransformBy(xform);
                            Point3d s3 = new Point3d(ca.StartPoint.X, ca.StartPoint.Y, 0.0).TransformBy(xform);
                            Point3d e3 = new Point3d(ca.EndPoint.X, ca.EndPoint.Y, 0.0).TransformBy(xform);
                            Point2d midLocal = ca.EvaluatePoint(0.5);
                            Point3d m3 = new Point3d(midLocal.X, midLocal.Y, 0.0).TransformBy(xform);

                            Point2d c2 = new Point2d(c3.X, c3.Y);
                            Point2d s2 = new Point2d(s3.X, s3.Y);
                            Point2d e2 = new Point2d(e3.X, e3.Y);
                            Point2d m2 = new Point2d(m3.X, m3.Y);
                            double r = c2.GetDistanceTo(s2);
                            double sweep = ComputeArcSweepRad(c2, s2, e2, m2);
                            if (r > 1e-4 && sweep > 0.35 && sweep < 2.60)
                            {
                                expandRaw(s2);
                                expandRaw(e2);
                                rawArcs.Add(new RawArc
                                {
                                    Center = c2, StartPt = s2, EndPt = e2, MidPt = m2,
                                    Radius = r, SweepRad = sweep,
                                    Layer = rawLayer, SourceId = pl.ObjectId, FromDoorBlock = isDoorLayer
                                });
                            }
                        }
                        catch { }
                    }
                    else if (st == SegmentType.Line)
                    {
                        Point2d p1L = pl.GetPoint2dAt(i);
                        Point2d p2L = pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices);
                        Point3d p1 = new Point3d(p1L.X, p1L.Y, 0.0).TransformBy(xform);
                        Point3d p2 = new Point3d(p2L.X, p2L.Y, 0.0).TransformBy(xform);
                        Point2d a = new Point2d(p1.X, p1.Y);
                        Point2d b = new Point2d(p2.X, p2.Y);
                        if (a.GetDistanceTo(b) > 1e-5)
                        {
                            expandRaw(a);
                            expandRaw(b);
                            rawSegs.Add(new RawSeg
                            {
                                A = a,
                                B = b,
                                RawLayer = rawLayer,
                                CleanLayer = cleanLayer,
                                IsSeparation = isSeparation,
                                IsExplicitWall = isExplicitWall,
                                IsDoorLayer = isDoorLayer
                            });
                        }
                    }
                }
            }
        }

        private static void ExplodeAndCollectInMemory(
            Transaction tr, LayerTable lt, Entity ent, Matrix3d xform, int depth, string fallbackLayer,
            RevitRoomSettings settings, List<RawSeg> rawSegs, List<RawArc> rawArcs,
            List<PendingDoorBlockFallback> fallbackDoorBlocks, List<RoomTextAnchor> textAnchors,
            PreprocessedPlanData data, Action<Point2d> expandRaw)
        {
            using (var exploded = new DBObjectCollection())
            {
                try
                {
                    ent.Explode(exploded);
                    foreach (DBObject dbo in exploded)
                    {
                        try
                        {
                            if (dbo is Entity subEnt)
                            {
                                CollectEntityInMemory(
                                    tr, lt, subEnt, xform, depth + 1, fallbackLayer,
                                    settings, rawSegs, rawArcs, fallbackDoorBlocks, textAnchors, data, expandRaw);
                            }
                        }
                        finally
                        {
                            dbo?.Dispose();
                        }
                    }
                }
                catch { }
            }
        }

        private static void CollectDoorBlockArcsRecursive(
            Transaction tr, BlockTableRecord btr, Matrix3d xform, string layer, ObjectId sourceId,
            List<RawArc> rawArcs, int depth, Action<Point2d> expandRaw)
        {
            if (depth > 6) return;
            foreach (ObjectId cid in btr)
            {
                if (cid.IsNull || cid.IsErased) continue;
                Entity ce = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                if (ce is Arc arc)
                {
                    TryRecordTransformedArc(arc, xform, layer, sourceId, fromDoorBlock: true, rawArcs, expandRaw);
                }
                else if (ce is DbPolyline pl && pl.NumberOfVertices >= 2)
                {
                    int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                    for (int i = 0; i < segCount; i++)
                    {
                        if (pl.GetSegmentType(i) != SegmentType.Arc) continue;
                        try
                        {
                            CircularArc2d ca = pl.GetArcSegment2dAt(i);
                            Point3d c3 = new Point3d(ca.Center.X, ca.Center.Y, 0.0).TransformBy(xform);
                            Point3d s3 = new Point3d(ca.StartPoint.X, ca.StartPoint.Y, 0.0).TransformBy(xform);
                            Point3d e3 = new Point3d(ca.EndPoint.X, ca.EndPoint.Y, 0.0).TransformBy(xform);
                            Point2d midL = ca.EvaluatePoint(0.5);
                            Point3d m3 = new Point3d(midL.X, midL.Y, 0.0).TransformBy(xform);

                            Point2d c2 = new Point2d(c3.X, c3.Y);
                            Point2d s2 = new Point2d(s3.X, s3.Y);
                            Point2d e2 = new Point2d(e3.X, e3.Y);
                            Point2d m2 = new Point2d(m3.X, m3.Y);
                            double r = c2.GetDistanceTo(s2);
                            double sweep = ComputeArcSweepRad(c2, s2, e2, m2);
                            if (r > 1e-4 && sweep > 0.35 && sweep < 2.60)
                            {
                                expandRaw(s2);
                                expandRaw(e2);
                                rawArcs.Add(new RawArc
                                {
                                    Center = c2, StartPt = s2, EndPt = e2, MidPt = m2,
                                    Radius = r, SweepRad = sweep,
                                    Layer = layer, SourceId = sourceId, FromDoorBlock = true
                                });
                            }
                        }
                        catch { }
                    }
                }
                else if (ce is BlockReference subBr)
                {
                    try
                    {
                        ObjectId subId = subBr.IsDynamicBlock ? subBr.DynamicBlockTableRecord : subBr.BlockTableRecord;
                        if (!subId.IsNull && tr.GetObject(subId, OpenMode.ForRead) is BlockTableRecord subBtr && !subBtr.IsLayout)
                            CollectDoorBlockArcsRecursive(tr, subBtr, xform * subBr.BlockTransform, layer, sourceId, rawArcs, depth + 1, expandRaw);
                    }
                    catch { }
                }
            }
        }

        private static void TryRecordTransformedArc(
            Arc arc, Matrix3d xform, string layer, ObjectId sourceId, bool fromDoorBlock,
            List<RawArc> rawArcs, Action<Point2d> expandRaw)
        {
            try
            {
                Point3d c3 = arc.Center.TransformBy(xform);
                Point3d s3 = arc.StartPoint.TransformBy(xform);
                Point3d e3 = arc.EndPoint.TransformBy(xform);
                Point3d m3 = arc.GetPointAtDist(arc.Length * 0.5).TransformBy(xform);

                Point2d c2 = new Point2d(c3.X, c3.Y);
                Point2d s2 = new Point2d(s3.X, s3.Y);
                Point2d e2 = new Point2d(e3.X, e3.Y);
                Point2d m2 = new Point2d(m3.X, m3.Y);

                double r = c2.GetDistanceTo(s2);
                double sweep = ComputeArcSweepRad(c2, s2, e2, m2);
                if (r > 1e-4 && sweep > 0.35 && sweep < 2.60)
                {
                    expandRaw(s2);
                    expandRaw(e2);
                    rawArcs.Add(new RawArc
                    {
                        Center = c2, StartPt = s2, EndPt = e2, MidPt = m2,
                        Radius = r, SweepRad = sweep,
                        Layer = layer, SourceId = sourceId, FromDoorBlock = fromDoorBlock
                    });
                }
            }
            catch { }
        }

        private static double ComputeArcSweepRad(Point2d c, Point2d s, Point2d e, Point2d m)
        {
            double aS = Math.Atan2(s.Y - c.Y, s.X - c.X);
            double aE = Math.Atan2(e.Y - c.Y, e.X - c.X);
            double aM = Math.Atan2(m.Y - c.Y, m.X - c.X);

            double ccwSE = NormalizeTwoPi(aE - aS);
            double ccwSM = NormalizeTwoPi(aM - aS);
            if (ccwSM <= ccwSE + 1e-3)
                return ccwSE;
            return (Math.PI * 2.0) - ccwSE;
        }

        private static double NormalizeTwoPi(double a)
        {
            double twoPi = Math.PI * 2.0;
            double r = a % twoPi;
            return r < 0.0 ? r + twoPi : r;
        }

        // =====================================================================
        // الطريقة 2: كاشف فتحات الأبواب من فجوات الحوائط (Collinear & Corner T-Wall Gaps)
        // =====================================================================
        private static void DetectAndBridgeWallGapDoors(
            PreprocessedPlanData data,
            DrawingUnitContext units,
            double minDoorDrw,
            double maxDoorDrw,
            double snapTolDrw,
            ref int doorSeq)
        {
            var walls = data.WallSegments;
            if (walls.Count < 2 || walls.Count > 16000) return;

            double minSegForGap = units.MmToDrw(120.0);
            double perpColTol = units.MmToDrw(65.0);
            double existDoorTol = minDoorDrw * 0.65;
            double ext = Math.Max(snapTolDrw * 1.6, units.MmToDrw(55.0));

            // 1. بناء فهرس مكاني لنهايات الحوائط الحرة (Endpoints)
            var endpoints = new List<(Point2d Pt, Vector2d OutDir, int WallIdx)>(walls.Count * 2);
            for (int i = 0; i < walls.Count; i++)
            {
                double len = walls[i].Length;
                if (len < minSegForGap) continue;
                Vector2d u = (walls[i].B - walls[i].A) / len;
                endpoints.Add((walls[i].A, -u, i));
                endpoints.Add((walls[i].B, u, i));
            }

            double cellSz = Math.Max(maxDoorDrw, units.MmToDrw(1000.0));
            long CellKey(int x, int y) => ((long)x << 32) | (uint)y;
            var epGrid = new Dictionary<long, List<int>>();
            for (int i = 0; i < endpoints.Count; i++)
            {
                long k = CellKey((int)Math.Floor(endpoints[i].Pt.X / cellSz), (int)Math.Floor(endpoints[i].Pt.Y / cellSz));
                if (!epGrid.TryGetValue(k, out var lst)) { lst = new List<int>(8); epGrid[k] = lst; }
                lst.Add(i);
            }

            var bridgedEndpoints = new HashSet<int>();

            // (أ) فجوات الحوائط المتقابلة على استقامة واحدة (Collinear Opposite Wall Jambs)
            for (int i = 0; i < endpoints.Count; i++)
            {
                if (bridgedEndpoints.Contains(i)) continue;
                var ei = endpoints[i];
                int bx = (int)Math.Floor(ei.Pt.X / cellSz);
                int by = (int)Math.Floor(ei.Pt.Y / cellSz);

                int bestJ = -1;
                double bestDist = maxDoorDrw + 1.0;

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!epGrid.TryGetValue(CellKey(bx + dx, by + dy), out var cands)) continue;
                        foreach (int j in cands)
                        {
                            if (j <= i || bridgedEndpoints.Contains(j)) continue;
                            var ej = endpoints[j];
                            if (ej.WallIdx == ei.WallIdx) continue;

                            // يجب أن يتجه الطرفان نحو بعضهما البعض على استقامة واحدة (OutDir متعاكسان!)
                            double dirDot = ei.OutDir.DotProduct(ej.OutDir);
                            if (dirDot > -0.992) continue; // فرق زاوية > ~7°

                            Vector2d delta = ej.Pt - ei.Pt;
                            double dist = delta.Length;
                            if (dist < minDoorDrw || dist > maxDoorDrw || dist >= bestDist) continue;

                            double forward = delta.DotProduct(ei.OutDir);
                            if (forward < dist * 0.96) continue; // الفجوة أمام الطرفين وليست خلفهما

                            double perp = Math.Abs(delta.X * (-ei.OutDir.Y) + delta.Y * ei.OutDir.X);
                            if (perp > perpColTol) continue;

                            bestDist = dist;
                            bestJ = j;
                        }
                    }
                }

                if (bestJ < 0) continue;
                var partner = endpoints[bestJ];
                Point2d mid = new Point2d((ei.Pt.X + partner.Pt.X) * 0.5, (ei.Pt.Y + partner.Pt.Y) * 0.5);

                // تجاهل إذا كان مغطى بالفعل بباب من الطريقة 1 أو يوجد حائط يسد منتصف الفجوة
                if (HasWallBlockingGap(ei.Pt, partner.Pt, ei.WallIdx, partner.WallIdx, walls, units))
                    continue;

                bridgedEndpoints.Add(i);
                bridgedEndpoints.Add(bestJ);

                bool alreadyHasDoor = data.Doors.Any(d => d.MidPoint.GetDistanceTo(mid) <= existDoorTol);
                int doorIdx;
                if (alreadyHasDoor)
                {
                    // لو موجود باب من الطريقة 1 لكن الوجه الثاني للحائط ما زال مفتوحاً، نضيف جسراً فقط للوجه الثاني!
                    doorIdx = data.Doors.FindIndex(d => d.MidPoint.GetDistanceTo(mid) <= existDoorTol);
                }
                else
                {
                    Vector2d u = (partner.Pt - ei.Pt).GetNormal();
                    doorIdx = data.Doors.Count;
                    data.Doors.Add(new DoorOpeningInfo
                    {
                        DoorId = $"D-{doorSeq++:00}",
                        StartPt = ei.Pt,
                        EndPt = partner.Pt,
                        MidPoint = mid,
                        WidthDrw = bestDist,
                        WidthMm = Math.Round(units.DrwToMm(bestDist), 0),
                        SwingDirection = new Vector2d(-u.Y, u.X),
                        RotationRad = Math.Atan2(u.Y, u.X),
                        DetectedBy = "WallGap",
                        SourceLayer = walls[ei.WallIdx].SourceLayer
                    });
                    data.DoorsFromWallGaps++;
                }

                Vector2d uBridge = (partner.Pt - ei.Pt).GetNormal();
                AddVirtualDoorBridge(data, ei.Pt - uBridge * ext, partner.Pt + uBridge * ext, walls[ei.WallIdx].SourceLayer, doorIdx);
            }

            // (ب) فجوات أبواب الزوايا (Corner T-Wall Gaps: طرف حائط مفتوح أمام حائط عمودي يبعد 600..1450 مم)
            double maxCornerDoorDrw = Math.Min(maxDoorDrw, units.MmToDrw(1450.0));
            var wallGrid = new Dictionary<long, List<int>>();
            for (int w = 0; w < walls.Count; w++)
            {
                int x1 = (int)Math.Floor(Math.Min(walls[w].A.X, walls[w].B.X) / cellSz);
                int x2 = (int)Math.Floor(Math.Max(walls[w].A.X, walls[w].B.X) / cellSz);
                int y1 = (int)Math.Floor(Math.Min(walls[w].A.Y, walls[w].B.Y) / cellSz);
                int y2 = (int)Math.Floor(Math.Max(walls[w].A.Y, walls[w].B.Y) / cellSz);
                if ((long)(x2 - x1 + 1) * (y2 - y1 + 1) > 100) continue;
                for (int gx = x1; gx <= x2; gx++)
                {
                    for (int gy = y1; gy <= y2; gy++)
                    {
                        long k = CellKey(gx, gy);
                        if (!wallGrid.TryGetValue(k, out var lst)) { lst = new List<int>(8); wallGrid[k] = lst; }
                        lst.Add(w);
                    }
                }
            }

            for (int i = 0; i < endpoints.Count; i++)
            {
                if (bridgedEndpoints.Contains(i)) continue;
                var ei = endpoints[i];

                // تأكد أن الطرف حر فعلاً (لا يلامس أي حائط آخر ضمن 50مم)
                if (IsEndpointConnectedToAnotherWall(ei.Pt, ei.WallIdx, walls, wallGrid, cellSz, units.MmToDrw(55.0)))
                    continue;

                int bx = (int)Math.Floor(ei.Pt.X / cellSz);
                int by = (int)Math.Floor(ei.Pt.Y / cellSz);

                double bestT = maxCornerDoorDrw + 1.0;
                Point2d bestHit = ei.Pt;
                int bestTargetWall = -1;

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (!wallGrid.TryGetValue(CellKey(bx + dx, by + dy), out var cands)) continue;
                        foreach (int w in cands)
                        {
                            if (w == ei.WallIdx) continue;
                            var target = walls[w];
                            double tLen = target.Length;
                            if (tLen < minSegForGap) continue;

                            Vector2d wu = (target.B - target.A) / tLen;
                            // يجب أن يكون الحائط المستهدف شبه عمودي (زاوية ~75°..105°)
                            if (Math.Abs(ei.OutDir.DotProduct(wu)) > 0.25) continue;

                            double d2x = target.B.X - target.A.X;
                            double d2y = target.B.Y - target.A.Y;
                            double denom = ei.OutDir.X * d2y - ei.OutDir.Y * d2x;
                            if (Math.Abs(denom) < 1e-6) continue;

                            double rx = target.A.X - ei.Pt.X;
                            double ry = target.A.Y - ei.Pt.Y;
                            double t = (rx * d2y - ry * d2x) / denom;
                            double s = (rx * ei.OutDir.Y - ry * ei.OutDir.X) / denom;

                            if (t >= minDoorDrw && t < bestT && s >= -0.02 && s <= 1.02)
                            {
                                bestT = t;
                                bestHit = ei.Pt + ei.OutDir * t;
                                bestTargetWall = w;
                            }
                        }
                    }
                }

                if (bestTargetWall < 0) continue;
                Point2d mid = new Point2d((ei.Pt.X + bestHit.X) * 0.5, (ei.Pt.Y + bestHit.Y) * 0.5);
                if (HasWallBlockingGap(ei.Pt, bestHit, ei.WallIdx, bestTargetWall, walls, units))
                    continue;

                bool hasDoorAlready = data.Doors.Any(d => d.MidPoint.GetDistanceTo(mid) <= existDoorTol);
                int doorIdx;
                if (hasDoorAlready)
                {
                    doorIdx = data.Doors.FindIndex(d => d.MidPoint.GetDistanceTo(mid) <= existDoorTol);
                }
                else
                {
                    doorIdx = data.Doors.Count;
                    data.Doors.Add(new DoorOpeningInfo
                    {
                        DoorId = $"D-{doorSeq++:00}",
                        StartPt = ei.Pt,
                        EndPt = bestHit,
                        MidPoint = mid,
                        WidthDrw = bestT,
                        WidthMm = Math.Round(units.DrwToMm(bestT), 0),
                        SwingDirection = new Vector2d(-ei.OutDir.Y, ei.OutDir.X),
                        RotationRad = Math.Atan2(ei.OutDir.Y, ei.OutDir.X),
                        DetectedBy = "CornerGap",
                        SourceLayer = walls[ei.WallIdx].SourceLayer
                    });
                    data.DoorsFromWallGaps++;
                }

                AddVirtualDoorBridge(data, ei.Pt - ei.OutDir * ext, bestHit + ei.OutDir * ext, walls[ei.WallIdx].SourceLayer, doorIdx);
                bridgedEndpoints.Add(i);
            }
        }

        private static bool IsEndpointConnectedToAnotherWall(
            Point2d pt, int selfWallIdx, List<PlanarSegment2D> walls,
            Dictionary<long, List<int>> wallGrid, double cellSz, double tol)
        {
            long CellKey(int x, int y) => ((long)x << 32) | (uint)y;
            int bx = (int)Math.Floor(pt.X / cellSz);
            int by = (int)Math.Floor(pt.Y / cellSz);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!wallGrid.TryGetValue(CellKey(bx + dx, by + dy), out var cands)) continue;
                    foreach (int w in cands)
                    {
                        if (w == selfWallIdx) continue;
                        if (DistPointToSeg(pt, walls[w].A, walls[w].B) <= tol)
                            return true;
                    }
                }
            }
            return false;
        }

        private static bool HasWallBlockingGap(
            Point2d a, Point2d b, int skipWall1, int skipWall2, List<PlanarSegment2D> walls, DrawingUnitContext units)
        {
            Point2d mid = new Point2d((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
            double tol = units.MmToDrw(85.0);
            for (int i = 0; i < walls.Count; i++)
            {
                if (i == skipWall1 || i == skipWall2) continue;
                if (DistPointToSeg(mid, walls[i].A, walls[i].B) <= tol)
                    return true;
            }
            return false;
        }

        private static void AddVirtualDoorBridge(
            PreprocessedPlanData data, Point2d a, Point2d b, string layer, int doorIndex)
        {
            var bridge = new PlanarSegment2D
            {
                A = a,
                B = b,
                Kind = PlanarSegmentKind.VirtualDoorBridge,
                SourceLayer = layer ?? "",
                DoorIndex = doorIndex
            };
            data.DoorBridgeSegments.Add(bridge);
            data.ExpandBounds(a);
            data.ExpandBounds(b);
        }

        private static void MergeDoubleLeafDoors(PreprocessedPlanData data, DrawingUnitContext units, double snapTolDrw)
        {
            double strikeTol = units.MmToDrw(220.0);
            double ext = Math.Max(snapTolDrw * 1.6, units.MmToDrw(85.0));

            for (int i = 0; i < data.Doors.Count; i++)
            {
                for (int j = data.Doors.Count - 1; j > i; j--)
                {
                    var d1 = data.Doors[i];
                    var d2 = data.Doors[j];
                    if (d1.EndPt.GetDistanceTo(d2.EndPt) <= strikeTol &&
                        d1.MidPoint.GetDistanceTo(d2.MidPoint) <= Math.Max(d1.WidthDrw, d2.WidthDrw) * 1.45)
                    {
                        d1.EndPt = d2.StartPt;
                        d1.MidPoint = new Point2d((d1.StartPt.X + d1.EndPt.X) * 0.5, (d1.StartPt.Y + d1.EndPt.Y) * 0.5);
                        d1.WidthDrw = d1.StartPt.GetDistanceTo(d1.EndPt);
                        d1.WidthMm = Math.Round(units.DrwToMm(d1.WidthDrw), 0);
                        d1.DetectedBy = "DoubleLeafArc";

                        Vector2d u = (d1.EndPt - d1.StartPt).Length > 1e-4 ? (d1.EndPt - d1.StartPt).GetNormal() : Vector2d.XAxis;
                        AddVirtualDoorBridge(data, d1.StartPt - u * ext, d1.EndPt + u * ext, d1.SourceLayer, i);
                        data.Doors.RemoveAt(j);
                    }
                }
            }
        }

        private static void ExcludeParallelLeafSegments(
            Point2d center, Point2d leafTip, Point2d strikePt, double radius,
            List<RawSeg> segs, HashSet<int> excluded, DrawingUnitContext units)
        {
            Vector2d leafVec = leafTip - center;
            Vector2d threshVec = strikePt - center;
            if (leafVec.Length < 1e-4 || threshVec.Length < 1e-4) return;

            Vector2d leafU = leafVec.GetNormal();
            Vector2d threshU = threshVec.GetNormal();
            double perpTol = Math.Max(radius * 0.16, units.MmToDrw(130.0));

            for (int i = 0; i < segs.Count; i++)
            {
                if (excluded.Contains(i) || segs[i].IsSeparation) continue;
                var seg = segs[i];
                double len = seg.A.GetDistanceTo(seg.B);
                if (len > radius * 1.28) continue;
                if (seg.A.GetDistanceTo(center) > radius * 1.22 || seg.B.GetDistanceTo(center) > radius * 1.22) continue;

                Vector2d su = (seg.B - seg.A) / Math.Max(1e-6, len);
                bool parLeaf = Math.Abs(su.X * leafU.Y - su.Y * leafU.X) < 0.14;
                bool parThresh = Math.Abs(su.X * threshU.Y - su.Y * threshU.X) < 0.14;
                if (parLeaf && !parThresh)
                {
                    double perp = Math.Abs((seg.A.X - center.X) * (-leafU.Y) + (seg.A.Y - center.Y) * leafU.X);
                    if (perp <= perpTol)
                        excluded.Add(i);
                }
            }
        }

        private static int ScoreWallCollinearity(
            Point2d hinge, Point2d candStrike, List<RawSeg> segs, HashSet<int> excluded, DrawingUnitContext units)
        {
            Vector2d v = candStrike - hinge;
            double len = v.Length;
            if (len < 1e-4) return 0;
            Vector2d u = v / len;
            double perpTol = units.MmToDrw(140.0);
            double nearTol = units.MmToDrw(360.0);
            double minSeg = units.MmToDrw(120.0);

            int score = 0;
            for (int i = 0; i < segs.Count; i++)
            {
                if (excluded.Contains(i) || segs[i].IsSeparation) continue;
                var s = segs[i];
                double sl = s.A.GetDistanceTo(s.B);
                if (sl < minSeg) continue;
                Vector2d wu = (s.B - s.A) / sl;
                if (Math.Abs(u.X * wu.Y - u.Y * wu.X) > 0.08) continue;

                double perp = Math.Abs((s.A.X - hinge.X) * (-u.Y) + (s.A.Y - hinge.Y) * u.X);
                if (perp > perpTol) continue;

                if (Math.Min(s.A.GetDistanceTo(hinge), s.B.GetDistanceTo(hinge)) <= nearTol) score += 2;
                if (Math.Min(s.A.GetDistanceTo(candStrike), s.B.GetDistanceTo(candStrike)) <= nearTol) score += 2;
            }
            return score;
        }

        private static double NearestWallEndpointDist(
            Point2d pt, List<RawSeg> segs, HashSet<int> excluded, DrawingUnitContext units)
        {
            double best = double.MaxValue;
            double minLen = units.MmToDrw(220.0);
            for (int i = 0; i < segs.Count; i++)
            {
                if (excluded.Contains(i) || segs[i].IsSeparation) continue;
                var s = segs[i];
                if (s.A.GetDistanceTo(s.B) < minLen) continue;
                double d1 = pt.GetDistanceTo(s.A);
                if (d1 < best) best = d1;
                double d2 = pt.GetDistanceTo(s.B);
                if (d2 < best) best = d2;
            }
            return best;
        }

        private static double FindOppositeWallFaceOffset(
            Point2d hinge, Point2d strike, Vector2d uJamb, Vector2d behindDir,
            List<RawSeg> segs, HashSet<int> excluded, DrawingUnitContext units)
        {
            double minOff = units.MmToDrw(90.0);
            double maxOff = units.MmToDrw(380.0);
            double nearTol = units.MmToDrw(320.0);
            double minSeg = units.MmToDrw(180.0);
            double best = -1.0;

            for (int i = 0; i < segs.Count; i++)
            {
                if (excluded.Contains(i) || segs[i].IsSeparation) continue;
                var s = segs[i];
                double sl = s.A.GetDistanceTo(s.B);
                if (sl < minSeg) continue;
                Vector2d wu = (s.B - s.A) / sl;
                if (Math.Abs(uJamb.X * wu.Y - uJamb.Y * wu.X) > 0.08) continue;

                double off = (s.A.X - hinge.X) * behindDir.X + (s.A.Y - hinge.Y) * behindDir.Y;
                if (off < minOff || off > maxOff) continue;

                Point2d hOpp = hinge + behindDir * off;
                Point2d sOpp = strike + behindDir * off;
                if (DistPointToSeg(hOpp, s.A, s.B) <= nearTol || DistPointToSeg(sOpp, s.A, s.B) <= nearTol)
                {
                    if (best < 0.0 || off < best) best = off;
                }
            }
            return best;
        }

        private static double DistPointToSeg(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-9) return p.GetDistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            return p.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy));
        }

        // =====================================================================
        // أدوات فحص وتنظيف أسماء الطبقات والنصوص
        // =====================================================================
        public static string StripXrefPrefix(string layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return "0";
            int idx = layerName.LastIndexOf('|');
            return (idx >= 0 && idx + 1 < layerName.Length) ? layerName.Substring(idx + 1) : layerName;
        }

        private static bool IsLayerOffOrFrozen(Transaction tr, LayerTable lt, string layerName)
        {
            try
            {
                if (!string.IsNullOrEmpty(layerName) && lt.Has(layerName))
                {
                    if (tr.GetObject(lt[layerName], OpenMode.ForRead) is LayerTableRecord ltr)
                        return ltr.IsOff || ltr.IsFrozen;
                }
            }
            catch { }
            return false;
        }

        private static bool IsMatchingUserLayer(string rawLayer, string cleanUpper, HashSet<string> userLayers)
        {
            if (userLayers == null || userLayers.Count == 0) return false;
            return userLayers.Contains(rawLayer) || userLayers.Contains(cleanUpper);
        }

        private static bool IsIgnoredMepLayer(string upperLayer)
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

        private static bool LooksLikeWallLayer(string upperLayer)
        {
            return upperLayer.Contains("WALL") || upperLayer.Contains("PART") || upperLayer.Contains("ARCH") ||
                   upperLayer.Contains("CONC") || upperLayer.Contains("SHEAR") || upperLayer.Contains("CORE") ||
                   upperLayer.Contains("RC-") || upperLayer.Contains("BLOCK") || upperLayer.Contains("MASON") ||
                   upperLayer.Contains("حوائط") || upperLayer.Contains("جدار") || upperLayer.Contains("حائط") ||
                   upperLayer.Contains("خرسان") || upperLayer.Contains("معماري");
        }

        private static bool LooksLikeWindowOrGlazingLayer(string upperLayer)
        {
            return upperLayer.Contains("WIND") || upperLayer.Contains("GLAZ") ||
                   upperLayer.Contains("CURTAIN") || upperLayer.Contains("شباك") || upperLayer.Contains("زجاج");
        }

        private static bool LooksLikeDoorLayer(string upperLayer)
        {
            return upperLayer.Contains("DOOR") || upperLayer.Contains("OPENING") ||
                   upperLayer.Contains("باب") || upperLayer.Contains("ابواب") || upperLayer.Contains("أبواب");
        }

        private static bool LooksLikeDoorBlockName(string upperBlock)
        {
            return upperBlock.Contains("DOOR") || upperBlock.Contains("EXIT") || upperBlock.Contains("SWING") ||
                   upperBlock.Contains("باب") || upperBlock.StartsWith("DR") || upperBlock.StartsWith("D-") ||
                   upperBlock.StartsWith("D_");
        }

        private static string CleanCadText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\\P", " ");
            s = Regex.Replace(s, @"\\[A-Za-z][^;]*;", "");
            s = s.Replace("{", "").Replace("}", "");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        public static void EnsureSeparationLayer(Transaction tr, Database db)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(RoomBoundaryLayers.SeparationLine)) return;

            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = RoomBoundaryLayers.SeparationLine,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, 6) // Magenta واضح ومميز مثل خط فصل الغرف في الريفت
            };

            try
            {
                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (ltt.Has("DASHED")) ltr.LinetypeObjectId = ltt["DASHED"];
                else if (ltt.Has("ACAD_ISO02W100")) ltr.LinetypeObjectId = ltt["ACAD_ISO02W100"];
            }
            catch { }

            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }
    }

    // =========================================================================
    // أوامر المرحلة 1: اختيار طبقات الحوائط/الأبواب + رسم خط فصل الغرف + معاينة المعالجة المسبقة
    // =========================================================================
    public class RevitRoomBoundaryCommands
    {
        [CommandMethod("PICK_WALL_LAYERS")]
        public void PickWallLayersCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var settings = RevitRoomSettings.Current;
            var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ed.WriteMessage("\n[Pick Wall Layers] Click 1 or more wall entities to lock Wall Layers (Enter when done, or 'Clear' to reset to Auto):");
            while (true)
            {
                var peo = new PromptEntityOptions("\nPick wall entity (or [Clear/Done]): ")
                {
                    AllowNone = true
                };
                peo.Keywords.Add("Clear");
                peo.Keywords.Add("Done");
                PromptEntityResult per = ed.GetEntity(peo);

                if (per.Status == PromptStatus.Keyword)
                {
                    if (per.StringResult == "Clear")
                    {
                        settings.WallLayers.Clear();
                        settings.NotifyLayerFiltersChanged();
                        ed.WriteMessage("\n[Pick Wall Layers] Reset to Auto Architectural Wall detection.");
                        return;
                    }
                    break;
                }
                if (per.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (tr.GetObject(per.ObjectId, OpenMode.ForRead) is Entity ent && !string.IsNullOrWhiteSpace(ent.Layer))
                    {
                        string clean = GeometryPreprocessor.StripXrefPrefix(ent.Layer);
                        picked.Add(ent.Layer);
                        picked.Add(clean);
                        ed.WriteMessage($"\n  + Wall Layer added: {ent.Layer}");
                    }
                    tr.Commit();
                }
            }

            if (picked.Count > 0)
            {
                settings.WallLayers.Clear();
                foreach (var l in picked) settings.WallLayers.Add(l);
                settings.NotifyLayerFiltersChanged();
                ed.WriteMessage($"\n[Pick Wall Layers] Locked Wall Layers ({settings.WallLayers.Count}): {settings.WallLayersSummary}");
            }
        }

        [CommandMethod("PICK_DOOR_LAYERS")]
        public void PickDoorLayersCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var settings = RevitRoomSettings.Current;
            var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ed.WriteMessage("\n[Pick Door Layers] Click 1 or more door entities to lock Door Layers (Enter when done, or 'Clear' to reset):");
            while (true)
            {
                var peo = new PromptEntityOptions("\nPick door entity (or [Clear/Done]): ")
                {
                    AllowNone = true
                };
                peo.Keywords.Add("Clear");
                peo.Keywords.Add("Done");
                PromptEntityResult per = ed.GetEntity(peo);

                if (per.Status == PromptStatus.Keyword)
                {
                    if (per.StringResult == "Clear")
                    {
                        settings.DoorLayers.Clear();
                        settings.NotifyLayerFiltersChanged();
                        ed.WriteMessage("\n[Pick Door Layers] Reset to Auto Door detection.");
                        return;
                    }
                    break;
                }
                if (per.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (tr.GetObject(per.ObjectId, OpenMode.ForRead) is Entity ent && !string.IsNullOrWhiteSpace(ent.Layer))
                    {
                        string clean = GeometryPreprocessor.StripXrefPrefix(ent.Layer);
                        picked.Add(ent.Layer);
                        picked.Add(clean);
                        ed.WriteMessage($"\n  + Door Layer added: {ent.Layer}");
                    }
                    tr.Commit();
                }
            }

            if (picked.Count > 0)
            {
                settings.DoorLayers.Clear();
                foreach (var l in picked) settings.DoorLayers.Add(l);
                settings.NotifyLayerFiltersChanged();
                ed.WriteMessage($"\n[Pick Door Layers] Locked Door Layers ({settings.DoorLayers.Count}): {settings.DoorLayersSummary}");
            }
        }

        /// <summary>
        /// رسم خط فصل الغرف بأسلوب الريفت (Room Separation Line) على طبقة A-ROOM-SEPARATION لفصل المساحات المفتوحة
        /// </summary>
        [CommandMethod("DRAW_ROOM_SEPARATION")]
        public void DrawRoomSeparationLineCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                GeometryPreprocessor.EnsureSeparationLayer(tr, db);
                tr.Commit();
            }

            ed.WriteMessage($"\n[Room Separation] Drawing Revit-style Room Separation Line on layer '{RoomBoundaryLayers.SeparationLine}' (ESC/Enter to finish):");
            PromptPointResult p0 = ed.GetPoint("\nPick start point of Room Separation Line: ");
            if (p0.Status != PromptStatus.OK) return;

            Point3d prevPt = new Point3d(p0.Value.X, p0.Value.Y, 0.0);
            int drawnCount = 0;

            while (true)
            {
                var ppo = new PromptPointOptions("\nPick next point (or Enter to finish): ")
                {
                    BasePoint = prevPt,
                    UseBasePoint = true,
                    AllowNone = true
                };
                PromptPointResult pNext = ed.GetPoint(ppo);
                if (pNext.Status != PromptStatus.OK) break;

                Point3d curPt = new Point3d(pNext.Value.X, pNext.Value.Y, 0.0);
                if (prevPt.DistanceTo(curPt) < 1e-4) continue;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var ln = new AcadLine(prevPt, curPt)
                    {
                        Layer = RoomBoundaryLayers.SeparationLine,
                        ColorIndex = 6
                    };
                    space.AppendEntity(ln);
                    tr.AddNewlyCreatedDBObject(ln, true);
                    tr.Commit();
                }

                prevPt = curPt;
                drawnCount++;
            }

            if (drawnCount > 0)
                ed.WriteMessage($"\n[Room Separation] Added {drawnCount} separation line segment(s) on '{RoomBoundaryLayers.SeparationLine}'.");
        }

        /// <summary>
        /// أمر اختبار ومعاينة المرحلة 1 (يعرض الحوائط السماوية + جسور الأبواب الخضراء + خطوط الفصل الأرجوانية بـ TransientManager)
        /// </summary>
        [CommandMethod("PREVIEW_ROOM_PREPROCESS")]
        public void PreviewRoomPreprocessCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n[Phase 1 Test] Select floor plan entities (or Enter for entire drawing): ",
                AllowDuplicates = false
            };
            PromptSelectionResult psr = ed.GetSelection(pso);
            IEnumerable<ObjectId> ids = (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                ? psr.Value.GetObjectIds()
                : null;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            PreprocessedPlanData data = GeometryPreprocessor.Preprocess(db, ids, RevitRoomSettings.Current);
            sw.Stop();

            ed.WriteMessage(
                $"\n[Phase 1 Preprocessor — {sw.ElapsedMilliseconds} ms]\n" +
                $"  • Detected Units   : {data.Units.UnitLabel} (1 drw unit = {data.Units.MmPerDrawingUnit:0.##} mm)\n" +
                $"  • Wall Segments    : {data.WallSegments.Count} (from {data.ExtractedBlockCount} blocks, {data.ExtractedXrefCount} XREFs, {data.ExtractedMlineCount} Mlines)\n" +
                $"  • Doors Detected   : {data.Doors.Count} (Block/Arc: {data.DoorsFromBlocksOrArcs}, Wall-Gaps: {data.DoorsFromWallGaps}) | Door Leaves Excluded: {data.ExcludedDoorLeafCount}\n" +
                $"  • Door Bridges     : {data.DoorBridgeSegments.Count} | Separation Lines: {data.SeparationSegments.Count}\n" +
                $"  • Text Labels      : {data.TextAnchors.Count} | Total Planar Arrangement Segments: {data.AllArrangementSegments.Count}");

            if (!data.HasGeometry) return;

            var transients = new List<Entity>();
            var vp = new IntegerCollection();
            try
            {
                // إظهار الجسور الافتراضية للأبواب باللون الأخضر + دوائر عند منتصف كل باب + خطوط الفصل بالأرجواني
                double markerR = data.Units.MmToDrw(220.0);
                foreach (var b in data.DoorBridgeSegments)
                {
                    var ln = new AcadLine(new Point3d(b.A.X, b.A.Y, 0.0), new Point3d(b.B.X, b.B.Y, 0.0)) { ColorIndex = 3 };
                    TransientManager.CurrentTransientManager.AddTransient(ln, TransientDrawingMode.DirectTopmost, 128, vp);
                    transients.Add(ln);
                }
                foreach (var d in data.Doors)
                {
                    var cir = new Circle(new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0), Vector3d.ZAxis, markerR) { ColorIndex = 30 };
                    TransientManager.CurrentTransientManager.AddTransient(cir, TransientDrawingMode.DirectTopmost, 128, vp);
                    transients.Add(cir);
                }
                foreach (var sep in data.SeparationSegments)
                {
                    var ln = new AcadLine(new Point3d(sep.A.X, sep.A.Y, 0.0), new Point3d(sep.B.X, sep.B.Y, 0.0)) { ColorIndex = 6 };
                    TransientManager.CurrentTransientManager.AddTransient(ln, TransientDrawingMode.DirectTopmost, 128, vp);
                    transients.Add(ln);
                }

                ed.UpdateScreen();
                var pko = new PromptKeywordOptions("\n[Phase 1 Preview] Green lines = Virtual Door Bridges, Orange circles = Detected Doors. Press Enter/ESC to clear preview: ")
                {
                    AllowNone = true
                };
                pko.Keywords.Add("Done");
                ed.GetKeywords(pko);
            }
            finally
            {
                foreach (var ent in transients)
                {
                    try { TransientManager.CurrentTransientManager.EraseTransient(ent, vp); } catch { }
                    try { ent.Dispose(); } catch { }
                }
                ed.UpdateScreen();
            }
        }
        /// <summary>
        /// أمر اختبار ومعاينة المرحلة 2 (DCEL Planar Graph + فلتر تجاويف الحوائط + Polylabel + ربط الأبواب + الفهرس المكاني)
        /// </summary>
        [CommandMethod("PREVIEW_ROOM_FACES")]
        public void PreviewRoomFacesCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n[Phase 2 DCEL Test] Select floor plan entities (or Enter for entire drawing): ",
                AllowDuplicates = false
            };
            PromptSelectionResult psr = ed.GetSelection(pso);
            IEnumerable<ObjectId> ids = (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                ? psr.Value.GetObjectIds()
                : null;

            var swPre = System.Diagnostics.Stopwatch.StartNew();
            PreprocessedPlanData preData = GeometryPreprocessor.Preprocess(db, ids, RevitRoomSettings.Current);
            swPre.Stop();

            PlanarRoomExtractionResult res = RevitPlanarGraphEngine.ExtractRooms(preData, RevitRoomSettings.Current);

            // قياس سرعة الفهرس المكاني (1000 اختبار HitTest متتالي للتحقق أن الزمن < 2 ms!)
            double avgHitMs = 0.0;
            if (res.Rooms.Count > 0 && res.SpatialIndex != null)
            {
                var swHit = System.Diagnostics.Stopwatch.StartNew();
                for (int k = 0; k < 1000; k++)
                    res.SpatialIndex.HitTest(res.Rooms[k % res.Rooms.Count].VisualCentroid);
                swHit.Stop();
                avgHitMs = swHit.Elapsed.TotalMilliseconds / 1000.0;
            }

            ed.WriteMessage(
                $"\n[Phase 2 DCEL Planar Graph — Preprocess: {swPre.ElapsedMilliseconds} ms | DCEL + Polylabel: {res.ElapsedMs} ms | Spatial HitTest: {avgHitMs:0.000} ms/call]\n" +
                $"  • Units            : {res.Units.UnitLabel}\n" +
                $"  • Graph Noding     : {res.RawSegmentCount} segs -> {res.NodedVertexCount} vertices (Pruned {res.PrunedDanglingNodes} dead-ends)\n" +
                $"  • Faces Found      : {res.TotalClosedFacesFound} total -> {res.Rooms.Count} VALID ROOMS\n" +
                $"  • Filtered Out     : {res.RejectedWallCavityCount} Wall Cavities (InscribedR < {RevitRoomSettings.Current.MinInscribedRadiusM:0.00}m), {res.RejectedByMinAreaCount} Small (< {RevitRoomSettings.Current.MinRoomAreaM2:0.0} m²), {res.RejectedOuterShellCount} Outer Shells\n" +
                $"  • Door-to-Room     : {res.LinkedDoorReferences} Door links across {res.Rooms.Count} rooms");

            if (res.Rooms.Count == 0) return;

            var transients = new List<Entity>();
            var vp = new IntegerCollection();
            try
            {
                double lineW = res.Units.MmToDrw(35.0);
                double txtH = res.Units.MmToDrw(150.0);
                double doorR = res.Units.MmToDrw(200.0);

                foreach (var rm in res.Rooms)
                {
                    if (rm.Polygon.Count < 3) continue;
                    var pl = new DbPolyline(rm.Polygon.Count);
                    for (int i = 0; i < rm.Polygon.Count; i++)
                        pl.AddVertexAt(i, rm.Polygon[i], 0.0, lineW, lineW);
                    pl.Closed = true;
                    pl.ColorIndex = 4; // Cyan room boundary
                    TransientManager.CurrentTransientManager.AddTransient(pl, TransientDrawingMode.DirectTopmost, 128, vp);
                    transients.Add(pl);

                    // المركز البصري (Pole of Inaccessibility) + رقم الغرفة والمساحة وعدد الأبواب
                    var lbl = new MText
                    {
                        Location = new Point3d(rm.VisualCentroid.X, rm.VisualCentroid.Y, 0.0),
                        Attachment = AttachmentPoint.MiddleCenter,
                        TextHeight = txtH,
                        ColorIndex = 2,
                        Contents = $"{rm.RoomNumber} {rm.Name}\\P{rm.AreaM2:0.00} m² | Doors: {rm.DoorsCount}"
                    };
                    TransientManager.CurrentTransientManager.AddTransient(lbl, TransientDrawingMode.DirectTopmost, 128, vp);
                    transients.Add(lbl);

                    foreach (var d in rm.ConnectedDoors)
                    {
                        var linkLn = new AcadLine(
                            new Point3d(rm.VisualCentroid.X, rm.VisualCentroid.Y, 0.0),
                            new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0))
                        { ColorIndex = 3 };
                        TransientManager.CurrentTransientManager.AddTransient(linkLn, TransientDrawingMode.DirectTopmost, 128, vp);
                        transients.Add(linkLn);

                        var dCir = new Circle(new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0), Vector3d.ZAxis, doorR) { ColorIndex = 3 };
                        TransientManager.CurrentTransientManager.AddTransient(dCir, TransientDrawingMode.DirectTopmost, 128, vp);
                        transients.Add(dCir);
                    }
                }

                ed.UpdateScreen();
                var pko = new PromptKeywordOptions("\n[Phase 2 Preview] Cyan = Valid Rooms (Cavities Rejected), Yellow = Pole Centroid Tags, Green = Door Links. Press Enter/ESC to clear: ")
                {
                    AllowNone = true
                };
                pko.Keywords.Add("Done");
                ed.GetKeywords(pko);
            }
            finally
            {
                foreach (var ent in transients)
                {
                    try { TransientManager.CurrentTransientManager.EraseTransient(ent, vp); } catch { }
                    try { ent.Dispose(); } catch { }
                }
                ed.UpdateScreen();
            }
        }
    }
}
