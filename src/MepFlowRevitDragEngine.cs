using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum MepGripKind
    {
        StartStretch = 0,
        EndStretch = 1,
        CenterMove = 2,
        ResizeLeftWall = 3,
        ResizeRightWall = 4
    }

    public class MepSmartGripData : GripData
    {
        public MepGripKind Kind { get; set; }
        public ObjectId CenterLineId { get; set; }
        public bool IsPipe { get; set; }
        public double OriginalWidthMm { get; set; }
        public double OriginalHeightMm { get; set; }
        public Vector3d OriginalDir { get; set; }
        public Point3d OriginalStart { get; set; }
        public Point3d OriginalEnd { get; set; }
    }

    internal class PendingGripSyncOp
    {
        public Document Doc { get; set; }
        public ObjectId CenterLineId { get; set; }
        public bool IsPipe { get; set; }
        public MepGripKind Kind { get; set; }
        public Vector3d Offset { get; set; }
        public double OriginalWidthMm { get; set; }
        public double OriginalHeightMm { get; set; }
        public Point3d OriginalStart { get; set; }
        public Point3d OriginalEnd { get; set; }
        public Vector3d OriginalDir { get; set; }
    }

    /// <summary>
    /// محرك مقابض أوتوكاد الذكية بأسلوب الريفت (Revit-Style Smart GripOverrule):
    /// عند تحديد أي دكت أو ماسورة بنقرة واحدة، تظهر 5 مقابض ذكية:
    /// - طرف البداية والنهاية: تطويل / تقصير الدكت بالكامل (جدران + محور + فلانشات + عزل + تاج)
    /// - مقبض المنتصف: سحب الدكت جانبياً مع تحريك الاكسسوارات والدمابر وتطويل الفروع المتصلة تلقائياً!
    /// - مقبضا الجنبين: توسيع / تضييق عرض الصاج بسحب مباشر مع تحديث المقاس والـ SMACNA والتاج تلقائياً!
    /// </summary>
    public class MepFlowRevitGripOverrule : GripOverrule
    {
        public override bool IsApplicable(RXObject overruledSubject)
        {
            if (!(overruledSubject is AcadLine ln)) return false;
            try
            {
                using (ResultBuffer rb1 = ln.GetXDataForApplication(DuctXDataHelper.AppName))
                    if (rb1 != null) return true;
                using (ResultBuffer rb2 = ln.GetXDataForApplication(PipeXDataHelper.AppName))
                    if (rb2 != null) return true;
            }
            catch { }
            return false;
        }

        public override void GetGripPoints(
            Entity entity,
            GripDataCollection grips,
            double curViewUnitSize,
            int gripSize,
            Vector3d curViewDir,
            GetGripPointsFlags bitFlags)
        {
            if (!(entity is AcadLine ln) || ln.Database == null || ln.ObjectId.IsNull)
            {
                base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                return;
            }

            try
            {
                Database db = ln.Database;
                Transaction tr = db.TransactionManager.TopTransaction;
                if (tr == null)
                {
                    base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                    return;
                }

                if (DuctXDataHelper.TryReadDuctData(tr, db, ln.ObjectId, out MainDuctMetadata dm))
                {
                    Point3d pStart = dm.AxisStart;
                    Point3d pEnd = dm.AxisEnd;
                    if (pStart.DistanceTo(pEnd) < 1.0)
                    {
                        base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                        return;
                    }

                    Vector3d dir = (pEnd - pStart).GetNormal();
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                    Point3d mid = pStart + (pEnd - pStart) * 0.5;
                    double sc = MepFlowSettings.Current.MmToDrawing;
                    double halfW = (dm.Width * 0.5) * sc;

                    // 5 مقابض ريفت: البداية، النهاية، المنتصف (تحريك)، الجدار الأيسر (تغيير عرض)، الجدار الأيمن (تغيير عرض)
                    grips.Add(MakeGrip(MepGripKind.StartStretch, pStart, dm.CenterLineId, false, dm.Width, dm.Height, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.EndStretch, pEnd, dm.CenterLineId, false, dm.Width, dm.Height, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.CenterMove, mid, dm.CenterLineId, false, dm.Width, dm.Height, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.ResizeLeftWall, mid + perp * halfW, dm.CenterLineId, false, dm.Width, dm.Height, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.ResizeRightWall, mid - perp * halfW, dm.CenterLineId, false, dm.Width, dm.Height, dir, pStart, pEnd));
                    return;
                }

                if (PipeXDataHelper.TryReadPipeData(tr, db, ln.ObjectId, out MainPipeMetadata pm))
                {
                    Point3d pStart = pm.AxisStart;
                    Point3d pEnd = pm.AxisEnd;
                    if (pStart.DistanceTo(pEnd) < 1.0)
                    {
                        base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                        return;
                    }

                    Vector3d dir = (pEnd - pStart).GetNormal();
                    Point3d mid = pStart + (pEnd - pStart) * 0.5;
                    double od = pm.OuterDiameter > 5.0 ? pm.OuterDiameter : PipeCatalog.GetOuterDiameter(pm.Material, pm.NominalSize);

                    grips.Add(MakeGrip(MepGripKind.StartStretch, pStart, pm.CenterLineId, true, od, od, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.EndStretch, pEnd, pm.CenterLineId, true, od, od, dir, pStart, pEnd));
                    grips.Add(MakeGrip(MepGripKind.CenterMove, mid, pm.CenterLineId, true, od, od, dir, pStart, pEnd));
                    return;
                }
            }
            catch { }

            base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
        }

        public override void MoveGripPointsAt(
            Entity entity,
            GripDataCollection grips,
            Vector3d offset,
            MoveGripPointsFlags bitFlags)
        {
            MepSmartGripData smart = null;
            foreach (GripData gd in grips)
            {
                if (gd is MepSmartGripData mg)
                {
                    smart = mg;
                    break;
                }
            }

            if (smart == null || !(entity is AcadLine ln))
            {
                base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                return;
            }

            Vector3d dir = smart.OriginalDir;
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            // تحريك فوري للكيان الحالي (يعمل بسلاسة في المعاينة الحية أثناء السحب!)
            if (smart.Kind == MepGripKind.StartStretch)
            {
                double along = offset.DotProduct(dir);
                ln.StartPoint = ln.StartPoint + dir * along;
            }
            else if (smart.Kind == MepGripKind.EndStretch)
            {
                double along = offset.DotProduct(dir);
                ln.EndPoint = ln.EndPoint + dir * along;
            }
            else if (smart.Kind == MepGripKind.CenterMove)
            {
                ln.StartPoint = ln.StartPoint + offset;
                ln.EndPoint = ln.EndPoint + offset;
            }
            else if (smart.Kind == MepGripKind.ResizeLeftWall || smart.Kind == MepGripKind.ResizeRightWall)
            {
                double sideSign = smart.Kind == MepGripKind.ResizeLeftWall ? 1.0 : -1.0;
                double deltaHalf = offset.DotProduct(perp) * sideSign;
                ln.TransformBy(Matrix3d.Displacement(perp * (deltaHalf * sideSign)));
            }

            // عند تثبيت السحب على الكيان الحقيقي في اللوحة -> جدولة مزامنة كامل الدكت والاكسسوارات والفروع فوراً
            if (!ln.ObjectId.IsNull && ln.Database != null && offset.Length > 1e-4)
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Database == ln.Database)
                {
                    MepFlowGripOverruleManager.EnqueueSync(new PendingGripSyncOp
                    {
                        Doc = doc,
                        CenterLineId = smart.CenterLineId,
                        IsPipe = smart.IsPipe,
                        Kind = smart.Kind,
                        Offset = offset,
                        OriginalWidthMm = smart.OriginalWidthMm,
                        OriginalHeightMm = smart.OriginalHeightMm,
                        OriginalStart = smart.OriginalStart,
                        OriginalEnd = smart.OriginalEnd,
                        OriginalDir = smart.OriginalDir
                    });
                }
            }
        }

        private static MepSmartGripData MakeGrip(
            MepGripKind kind, Point3d pt, ObjectId cId, bool isPipe,
            double wMm, double hMm, Vector3d dir, Point3d s, Point3d e)
        {
            return new MepSmartGripData
            {
                GripPoint = pt,
                Kind = kind,
                CenterLineId = cId,
                IsPipe = isPipe,
                OriginalWidthMm = wMm,
                OriginalHeightMm = hMm,
                OriginalDir = dir,
                OriginalStart = s,
                OriginalEnd = e
            };
        }
    }

    /// <summary>
    /// مدير تفعيل وإلغاء مقابض الريفت التلقائية + تنفيذ المزامنة الآمنة في حدث Idle
    /// </summary>
    public static class MepFlowGripOverruleManager
    {
        private static MepFlowRevitGripOverrule _overrule;
        private static bool _isRegistered;
        private static bool _idleHooked;
        private static readonly Dictionary<ObjectId, PendingGripSyncOp> _pendingOps = new Dictionary<ObjectId, PendingGripSyncOp>();

        public static bool IsEnabled => _isRegistered;

        public static void Register()
        {
            if (_isRegistered) return;
            try
            {
                _overrule = new MepFlowRevitGripOverrule();
                Overrule.AddOverrule(RXObject.GetClass(typeof(AcadLine)), _overrule, true);
                Overrule.Overruling = true;
                _isRegistered = true;
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_isRegistered) return;
            try
            {
                if (_idleHooked)
                {
                    AcadApp.Idle -= OnIdleProcessPendingSyncs;
                    _idleHooked = false;
                }
                _pendingOps.Clear();
                if (_overrule != null)
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(AcadLine)), _overrule);
                    _overrule.Dispose();
                    _overrule = null;
                }
                _isRegistered = false;
            }
            catch { }
        }

        internal static void EnqueueSync(PendingGripSyncOp op)
        {
            if (op == null || op.CenterLineId.IsNull) return;
            _pendingOps[op.CenterLineId] = op;
            if (!_idleHooked)
            {
                _idleHooked = true;
                AcadApp.Idle += OnIdleProcessPendingSyncs;
            }
        }

        private static void OnIdleProcessPendingSyncs(object sender, EventArgs e)
        {
            AcadApp.Idle -= OnIdleProcessPendingSyncs;
            _idleHooked = false;

            if (_pendingOps.Count == 0) return;
            var batch = _pendingOps.Values.ToList();
            _pendingOps.Clear();

            foreach (var op in batch)
            {
                try
                {
                    if (op.Doc == null) continue;
                    using (op.Doc.LockDocument())
                    {
                        MepRevitEditKernel.ApplySmartEdit(op.Doc.Database, op);
                    }
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// النواة الهندسية لتحديث الدكت/الماسورة بالكامل (الجدران + الفلانشات + العزل + التاج + الاكسسوارات + الفروع المتصلة)
    /// </summary>
    internal static class MepRevitEditKernel
    {
        public static void ApplySmartEdit(Database db, PendingGripSyncOp op)
        {
            double sc = MepFlowSettings.Current.MmToDrawing;
            double dToMm = MepFlowSettings.Current.DrawingToMm;

            Point3d oldStart = op.OriginalStart;
            Point3d oldEnd = op.OriginalEnd;
            Vector3d dir = op.OriginalDir.GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            Point3d newStart = oldStart;
            Point3d newEnd = oldEnd;
            double newWidthMm = op.OriginalWidthMm;
            double newHeightMm = op.OriginalHeightMm;
            Vector3d bodyMoveVec = new Vector3d(0.0, 0.0, 0.0);

            if (op.Kind == MepGripKind.StartStretch)
            {
                double along = op.Offset.DotProduct(dir);
                Point3d cand = oldStart + dir * along;
                if (cand.DistanceTo(oldEnd) >= 80.0 * sc)
                    newStart = cand;
            }
            else if (op.Kind == MepGripKind.EndStretch)
            {
                double along = op.Offset.DotProduct(dir);
                Point3d cand = oldEnd + dir * along;
                if (oldStart.DistanceTo(cand) >= 80.0 * sc)
                    newEnd = cand;
            }
            else if (op.Kind == MepGripKind.CenterMove)
            {
                bodyMoveVec = new Vector3d(op.Offset.X, op.Offset.Y, 0.0);
                newStart = oldStart + bodyMoveVec;
                newEnd = oldEnd + bodyMoveVec;
            }
            else if (op.Kind == MepGripKind.ResizeLeftWall || op.Kind == MepGripKind.ResizeRightWall)
            {
                double sideSign = op.Kind == MepGripKind.ResizeLeftWall ? 1.0 : -1.0;
                double deltaMm = op.Offset.DotProduct(perp) * sideSign * dToMm * 2.0;
                double rawW = Math.Max(100.0, Math.Min(3000.0, op.OriginalWidthMm + deltaMm));
                newWidthMm = Math.Max(100.0, Math.Round(rawW / 50.0) * 50.0);
            }

            ApplyGeometryToDatabase(
                db, op.CenterLineId, op.IsPipe,
                oldStart, oldEnd, op.OriginalWidthMm,
                newStart, newEnd, newWidthMm, newHeightMm,
                bodyMoveVec, op.Kind);
        }

        public static void ApplyGeometryToDatabase(
            Database db,
            ObjectId centerLineId,
            bool isPipe,
            Point3d oldStart,
            Point3d oldEnd,
            double oldWidthMm,
            Point3d newStart,
            Point3d newEnd,
            double newWidthMm,
            double newHeightMm,
            Vector3d bodyMoveVec,
            MepGripKind opKind)
        {
            if (centerLineId.IsNull || centerLineId.IsErased) return;
            double sc = MepFlowSettings.Current.MmToDrawing;
            Vector3d oldDir = (oldEnd - oldStart).GetNormal();
            Vector3d oldPerp = DuctGeometryBuilder.Perp2D(oldDir);
            Vector3d newDir = (newEnd - newStart).GetNormal();
            Vector3d newPerp = DuctGeometryBuilder.Perp2D(newDir);
            double oldHalfDrw = (oldWidthMm * 0.5) * sc;
            double newHalfDrw = (newWidthMm * 0.5) * sc;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId leftId = ObjectId.Null, rightId = ObjectId.Null;
                double bopMm = 3200.0;
                MainPipeMetadata pipeMeta = null;

                if (!isPipe && DuctXDataHelper.TryReadDuctData(tr, db, centerLineId, out MainDuctMetadata dm))
                {
                    leftId = dm.LeftLineId;
                    rightId = dm.RightLineId;
                    bopMm = dm.Bop;
                }
                else if (isPipe && PipeXDataHelper.TryReadPipeData(tr, db, centerLineId, out MainPipeMetadata pm))
                {
                    leftId = pm.LeftLineId;
                    rightId = pm.RightLineId;
                    bopMm = pm.Elevation;
                    pipeMeta = pm;
                }
                else
                {
                    tr.Commit();
                    return;
                }

                // قراءة بيانات BIM إن وجدت
                bool hasBim = MepFlowXDataHelper.TryReadBimData(tr, db, centerLineId, out MepBimElementData bim);

                // 1. تحديث خط المنتصف وخطي الجدارين بالضبط
                AcadLine cLine = tr.GetObject(centerLineId, OpenMode.ForWrite) as AcadLine;
                if (cLine == null) { tr.Commit(); return; }
                cLine.StartPoint = newStart;
                cLine.EndPoint = newEnd;

                AcadLine lLine = (!leftId.IsNull && !leftId.IsErased) ? tr.GetObject(leftId, OpenMode.ForWrite) as AcadLine : null;
                AcadLine rLine = (!rightId.IsNull && !rightId.IsErased) ? tr.GetObject(rightId, OpenMode.ForWrite) as AcadLine : null;

                if (lLine != null)
                {
                    lLine.StartPoint = newStart + newPerp * newHalfDrw;
                    lLine.EndPoint = newEnd + newPerp * newHalfDrw;
                }
                if (rLine != null)
                {
                    rLine.StartPoint = newStart - newPerp * newHalfDrw;
                    rLine.EndPoint = newEnd - newPerp * newHalfDrw;
                }

                // 2. تحديث الفلانشات عند طرفي الدكت + خطوط العزل + التاج + الاكسسوارات المحمولة على هذا الدكت!
                Point3d oldMid = oldStart + (oldEnd - oldStart) * 0.5;
                Point3d newMid = newStart + (newEnd - newStart) * 0.5;
                double oldLenDrw = oldStart.DistanceTo(oldEnd);
                double flangeTol = Math.Max(45.0 * sc, oldHalfDrw * 0.35);

                var hostedAccessories = new List<BlockReference>();
                var adjacentRuns = new List<(ObjectId CenterId, bool AdjIsPipe, bool TouchAtAdjStart, Point3d OldJointPt, Point3d NewJointPt)>();
                var seenAdj = new HashSet<ObjectId> { centerLineId };

                MText nearestTag = null;
                double bestTagDist = Math.Max(950.0 * sc, oldHalfDrw * 3.2);

                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased || oid == centerLineId || oid == leftId || oid == rightId) continue;
                    Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    // (أ) فلانشات البداية والنهاية للدكت (خطوط قصيرة عمودية عند oldStart أو oldEnd)
                    if (!isPipe && ent is AcadLine flgLn && (flgLn.Layer == (lLine?.Layer ?? cLine.Layer) || flgLn.Layer == DuctGeometryBuilder.WallLayer))
                    {
                        double flgLen = flgLn.Length;
                        if (Math.Abs(flgLen - oldWidthMm * sc) <= Math.Max(40.0 * sc, oldWidthMm * sc * 0.18))
                        {
                            Point3d fm = flgLn.StartPoint + (flgLn.EndPoint - flgLn.StartPoint) * 0.5;
                            if (fm.DistanceTo(oldStart) <= flangeTol)
                            {
                                flgLn.UpgradeOpen();
                                flgLn.StartPoint = newStart + newPerp * newHalfDrw;
                                flgLn.EndPoint = newStart - newPerp * newHalfDrw;
                                continue;
                            }
                            if (fm.DistanceTo(oldEnd) <= flangeTol)
                            {
                                flgLn.UpgradeOpen();
                                flgLn.StartPoint = newEnd + newPerp * newHalfDrw;
                                flgLn.EndPoint = newEnd - newPerp * newHalfDrw;
                                continue;
                            }
                        }
                    }

                    // (ب) خطوط العزل الموازية للدكت (M-DUCT-INSUL)
                    if (!isPipe && ent is AcadLine insLn && string.Equals(insLn.Layer, DuctExtraXDataHelper.InsulationLayer, StringComparison.OrdinalIgnoreCase))
                    {
                        if (Math.Abs(insLn.Length - oldLenDrw) <= 60.0 * sc)
                        {
                            Point3d im = insLn.StartPoint + (insLn.EndPoint - insLn.StartPoint) * 0.5;
                            double lat = (im - oldMid).DotProduct(oldPerp);
                            double along = Math.Abs((im - oldMid).DotProduct(oldDir));
                            if (along <= 80.0 * sc && Math.Abs(lat) >= oldHalfDrw * 0.4 && Math.Abs(lat) <= oldHalfDrw + 150.0 * sc)
                            {
                                double insSign = lat >= 0 ? 1.0 : -1.0;
                                double extraOff = Math.Abs(lat) - oldHalfDrw;
                                double newOff = newHalfDrw + extraOff;
                                insLn.UpgradeOpen();
                                insLn.StartPoint = newStart + newPerp * (newOff * insSign);
                                insLn.EndPoint = newEnd + newPerp * (newOff * insSign);
                                continue;
                            }
                        }
                    }

                    // (ج) التاج الخاص بالدكت أو الماسورة (M-DUCT-TAG / P-PIPE-TAG)
                    if (ent is MText mt && (mt.Layer == DuctGeometryBuilder.TagLayer || mt.Layer == PipeCatalog.PipeTagLayer))
                    {
                        double dTag = mt.Location.DistanceTo(oldMid);
                        if (dTag < bestTagDist)
                        {
                            bestTagDist = dTag;
                            nearestTag = mt;
                        }
                        continue;
                    }

                    // (د) الاكسسوارات والدمابر والديفيوزرات والمحابس المركّبة على الدكت/الماسورة (BlockReference)
                    if (ent is BlockReference br)
                    {
                        Point3d bp = new Point3d(br.Position.X, br.Position.Y, 0.0);
                        double projT = (bp - oldStart).DotProduct(oldDir);
                        double latDist = Math.Abs((bp - oldStart).DotProduct(oldPerp));
                        if (projT >= -120.0 * sc && projT <= oldLenDrw + 120.0 * sc && latDist <= oldHalfDrw + 140.0 * sc)
                        {
                            hostedAccessories.Add(br);
                        }
                        continue;
                    }

                    // (هـ) القطع المجاورة المتصلة عند طرفي الدكت/الماسورة (لتطويلها/تقصيرها تلقائياً عند السحب الجانبي زي الريفت!)
                    if (opKind == MepGripKind.CenterMove && ent is AcadLine otherLn)
                    {
                        double joinTol = Math.Max(oldWidthMm * 1.4, 220.0) * sc;
                        if (!isPipe && DuctXDataHelper.TryReadDuctData(tr, db, oid, out MainDuctMetadata odm) && seenAdj.Add(odm.CenterLineId))
                        {
                            Vector3d oDir = (odm.AxisEnd - odm.AxisStart).GetNormal();
                            if (Math.Abs(oDir.DotProduct(oldDir)) < 0.35) // دكت عمودي متصل به!
                            {
                                CheckAdjacentEndpoint(odm.CenterLineId, false, odm.AxisStart, odm.AxisEnd, oldStart, oldEnd, newStart, newEnd, joinTol, adjacentRuns);
                            }
                        }
                        else if (isPipe && PipeXDataHelper.TryReadPipeData(tr, db, oid, out MainPipeMetadata opm) && seenAdj.Add(opm.CenterLineId))
                        {
                            Vector3d oDir = (opm.AxisEnd - opm.AxisStart).GetNormal();
                            if (Math.Abs(oDir.DotProduct(oldDir)) < 0.35)
                            {
                                CheckAdjacentEndpoint(opm.CenterLineId, true, opm.AxisStart, opm.AxisEnd, oldStart, oldEnd, newStart, newEnd, joinTol, adjacentRuns);
                            }
                        }
                    }
                }

                // 3. تحريك وتحديث مقاس كل الاكسسوارات والدمابر المحمولة على الدكت/الماسورة!
                foreach (var br in hostedAccessories)
                {
                    br.UpgradeOpen();
                    if (opKind == MepGripKind.CenterMove && bodyMoveVec.Length > 1e-4)
                    {
                        br.TransformBy(Matrix3d.Displacement(bodyMoveVec));
                    }
                    else if ((opKind == MepGripKind.ResizeLeftWall || opKind == MepGripKind.ResizeRightWall) && oldWidthMm > 10.0)
                    {
                        // إذا كان دامبر (VCD/FD/FSD) يتم تحديث مقياسه ليتطابق مع عرض الصاج الجديد تلقائياً!
                        using (ResultBuffer rbAcc = br.GetXDataForApplication(AccessoryXDataHelper.AppName))
                        {
                            if (rbAcc != null)
                            {
                                double ratio = newWidthMm / oldWidthMm;
                                br.ScaleFactors = new Scale3d(
                                    br.ScaleFactors.X,
                                    br.ScaleFactors.Y * ratio,
                                    br.ScaleFactors.Z);
                            }
                        }
                    }
                    else if (opKind == MepGripKind.StartStretch || opKind == MepGripKind.EndStretch)
                    {
                        // إذا كان مخرج/إند كاب على الطرف الذي تم شده، يتحرك مع الطرف!
                        Point3d movedOldEnd = opKind == MepGripKind.StartStretch ? oldStart : oldEnd;
                        Point3d movedNewEnd = opKind == MepGripKind.StartStretch ? newStart : newEnd;
                        if (br.Position.DistanceTo(movedOldEnd) <= Math.Max(160.0 * sc, oldHalfDrw))
                            br.TransformBy(Matrix3d.Displacement(movedNewEnd - movedOldEnd));
                    }
                }

                // 4. تحديث الـ XData (HVAC_DUCT_APP + MEP_FLOW_BIM) وحساب SMACNA Gauge الجديد
                if (!isPipe)
                {
                    if (lLine != null && rLine != null)
                        DuctXDataHelper.AttachDuctData(tr, db, cLine, lLine, rLine, newWidthMm, newHeightMm, bopMm, newDir);

                    var cfg = MepFlowSettings.Current;
                    MepDuctShape dShape = (hasBim && bim.Shape == "ROUND") ? MepDuctShape.Round : MepDuctShape.Rectangular;
                    var sm = SmacnaGaugeCalculator.Calculate(newWidthMm, newHeightMm, dShape, cfg.DuctPressureClass, hasBim ? bim.Material : cfg.DuctMaterial);
                    MepFlowXDataHelper.AttachBimData(
                        tr, db, cLine, "DUCT",
                        hasBim ? bim.SystemName : cfg.GetActiveDuctSystem().Name,
                        hasBim ? bim.Shape : "RECT",
                        hasBim ? bim.Material : cfg.DuctMaterial,
                        $"GA{sm.GaugeNumber}",
                        newWidthMm, newHeightMm, bopMm, bopMm,
                        hasBim ? bim.InsulThickMm : 0.0,
                        hasBim ? bim.InsulPos : "NONE",
                        0.0,
                        hasBim ? bim.ColorIndex : (short)5);
                }
                else if (pipeMeta != null)
                {
                    PipeXDataHelper.AttachPipeData(
                        tr, db, cLine, lLine, rLine, pipeMeta.Material, pipeMeta.SubSystem,
                        pipeMeta.NominalSize, newWidthMm, pipeMeta.Elevation, pipeMeta.SlopePercent, pipeMeta.IsDoubleLine, newDir);

                    if (hasBim)
                    {
                        MepFlowXDataHelper.AttachBimData(
                            tr, db, cLine, "PIPE", bim.SystemName, "PIPE", bim.Material, bim.Spec,
                            newWidthMm, newWidthMm, bim.StartZBottomMm, bim.EndZBottomMm,
                            0.0, "NONE", bim.SlopePct, bim.ColorIndex);
                    }
                }

                // 5. إعادة تمركز التاج وتحديث المقاس تلقائياً عليه!
                if (nearestTag != null)
                {
                    nearestTag.UpgradeOpen();
                    Vector3d tagShift = newMid - oldMid;
                    if (opKind == MepGripKind.ResizeLeftWall || opKind == MepGripKind.ResizeRightWall)
                    {
                        double sideSign = (nearestTag.Location - oldMid).DotProduct(oldPerp) >= 0 ? 1.0 : -1.0;
                        tagShift += newPerp * ((newHalfDrw - oldHalfDrw) * sideSign);
                    }
                    nearestTag.Location = nearestTag.Location + tagShift;

                    if (!isPipe && (Math.Abs(newWidthMm - oldWidthMm) > 1.0 || Math.Abs(newHeightMm - (hasBim ? bim.HeightMm : newHeightMm)) > 1.0))
                    {
                        var cfg = MepFlowSettings.Current;
                        MepDuctShape sh = (hasBim && bim.Shape == "ROUND") ? MepDuctShape.Round : MepDuctShape.Rectangular;
                        string prefix = "SA";
                        if (hasBim)
                        {
                            var foundSys = cfg.DuctSystems.FirstOrDefault(s => string.Equals(s.Name, bim.SystemName, StringComparison.OrdinalIgnoreCase));
                            if (foundSys != null) prefix = foundSys.Prefix;
                        }
                        string sizePart = sh == MepDuctShape.Round ? $"Ø{newWidthMm:0}" : $"{newWidthMm:0}×{newHeightMm:0}";
                        nearestTag.Contents = $"{prefix} {sizePart} · BOD {(bopMm >= 0 ? "+" : "")}{bopMm:0}";
                    }
                }

                // 6. تطويل أو تقصير الفروع العمودية المتصلة بالدكت/الماسورة تلقائياً عند السحب الجانبي!
                foreach (var adj in adjacentRuns)
                {
                    StretchAdjacentRunInsideTr(tr, db, adj.CenterId, adj.AdjIsPipe, adj.TouchAtAdjStart, adj.NewJointPt, sc);
                }

                tr.Commit();
            }
        }

        private static void CheckAdjacentEndpoint(
            ObjectId adjCenterId, bool adjIsPipe, Point3d adjStart, Point3d adjEnd,
            Point3d oldStart, Point3d oldEnd, Point3d newStart, Point3d newEnd, double tol,
            List<(ObjectId, bool, bool, Point3d, Point3d)> output)
        {
            Vector3d aDir = (adjEnd - adjStart).GetNormal();
            double dSS = adjStart.DistanceTo(oldStart);
            double dSE = adjStart.DistanceTo(oldEnd);
            double dES = adjEnd.DistanceTo(oldStart);
            double dEE = adjEnd.DistanceTo(oldEnd);

            double minD = Math.Min(Math.Min(dSS, dSE), Math.Min(dES, dEE));
            if (minD > tol) return;

            bool touchAtAdjStart = (dSS == minD || dSE == minD);
            Point3d oldAnchor = (dSS == minD || dES == minD) ? oldStart : oldEnd;
            Point3d newAnchor = (dSS == minD || dES == minD) ? newStart : newEnd;

            // إسقاط إزاحة المحور الجديد على طول الدكت العمودي المجاور
            double stretchAlong = (newAnchor - oldAnchor).DotProduct(aDir);
            Point3d origPt = touchAtAdjStart ? adjStart : adjEnd;
            Point3d targetPt = origPt + aDir * stretchAlong;
            if (origPt.DistanceTo(targetPt) > 1e-3)
                output.Add((adjCenterId, adjIsPipe, touchAtAdjStart, origPt, targetPt));
        }

        private static void StretchAdjacentRunInsideTr(
            Transaction tr, Database db, ObjectId adjCenterId, bool isPipe, bool moveStart, Point3d newEndpoint, double sc)
        {
            if (adjCenterId.IsNull || adjCenterId.IsErased) return;
            AcadLine cLn = tr.GetObject(adjCenterId, OpenMode.ForWrite) as AcadLine;
            if (cLn == null) return;

            Point3d otherEnd = moveStart ? cLn.EndPoint : cLn.StartPoint;
            if (otherEnd.DistanceTo(newEndpoint) < 60.0 * sc) return;

            Vector3d dir = (cLn.EndPoint - cLn.StartPoint).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            if (!isPipe && DuctXDataHelper.TryReadDuctData(tr, db, adjCenterId, out MainDuctMetadata dm))
            {
                double hw = (dm.Width * 0.5) * sc;
                if (moveStart) cLn.StartPoint = newEndpoint; else cLn.EndPoint = newEndpoint;
                if (!dm.LeftLineId.IsNull && !dm.LeftLineId.IsErased && tr.GetObject(dm.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                {
                    if (moveStart) l.StartPoint = newEndpoint + perp * hw; else l.EndPoint = newEndpoint + perp * hw;
                }
                if (!dm.RightLineId.IsNull && !dm.RightLineId.IsErased && tr.GetObject(dm.RightLineId, OpenMode.ForWrite) is AcadLine r)
                {
                    if (moveStart) r.StartPoint = newEndpoint - perp * hw; else r.EndPoint = newEndpoint - perp * hw;
                }
            }
            else if (isPipe && PipeXDataHelper.TryReadPipeData(tr, db, adjCenterId, out MainPipeMetadata pm))
            {
                double halfOd = (pm.OuterDiameter * 0.5) * sc;
                if (moveStart) cLn.StartPoint = newEndpoint; else cLn.EndPoint = newEndpoint;
                if (pm.IsDoubleLine)
                {
                    if (!pm.LeftLineId.IsNull && !pm.LeftLineId.IsErased && tr.GetObject(pm.LeftLineId, OpenMode.ForWrite) is AcadLine l)
                    {
                        if (moveStart) l.StartPoint = newEndpoint + perp * halfOd; else l.EndPoint = newEndpoint + perp * halfOd;
                    }
                    if (!pm.RightLineId.IsNull && !pm.RightLineId.IsErased && tr.GetObject(pm.RightLineId, OpenMode.ForWrite) is AcadLine r)
                    {
                        if (moveStart) r.StartPoint = newEndpoint - perp * halfOd; else r.EndPoint = newEndpoint - perp * halfOd;
                    }
                }
            }
        }
    }

    // =========================================================================
    // 2. أداة السحب الحي 60-FPS بأسلوب الريفت (DrawJig) للدكت والمواسير
    // =========================================================================
    public class RevitDuctDragJig : DrawJig
    {
        private readonly Point3d _origStart, _origEnd, _basePt;
        private readonly Vector3d _dir, _perp;
        private readonly double _origW, _origH, _sc, _dToMm;
        private readonly bool _isPipe;
        private readonly List<Point3d> _hostedAccCenters;

        public MepGripKind ActiveMode { get; set; }
        public Point3d CurrentStart { get; private set; }
        public Point3d CurrentEnd { get; private set; }
        public double CurrentWidthMm { get; private set; }
        public Vector3d CurrentMoveVec { get; private set; } = new Vector3d(0.0, 0.0, 0.0);
        public string RequestedKeyword { get; private set; }

        public RevitDuctDragJig(
            Point3d origStart, Point3d origEnd, Point3d basePt,
            double origWMm, double origHMm, bool isPipe, MepGripKind mode, List<Point3d> hostedAccCenters)
        {
            _origStart = origStart;
            _origEnd = origEnd;
            _basePt = basePt;
            _dir = (origEnd - origStart).GetNormal();
            _perp = DuctGeometryBuilder.Perp2D(_dir);
            _origW = origWMm;
            _origH = origHMm;
            _isPipe = isPipe;
            _sc = MepFlowSettings.Current.MmToDrawing;
            _dToMm = MepFlowSettings.Current.DrawingToMm;
            _hostedAccCenters = hostedAccCenters ?? new List<Point3d>();

            ActiveMode = mode;
            CurrentStart = origStart;
            CurrentEnd = origEnd;
            CurrentWidthMm = origWMm;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string modeLabel = ActiveMode == MepGripKind.CenterMove ? "MOVE (تحريك + تمديد الفروع)"
                : ActiveMode == MepGripKind.StartStretch ? "STRETCH START (تطويل البداية)"
                : ActiveMode == MepGripKind.EndStretch ? "STRETCH END (تطويل النهاية)"
                : "RESIZE WIDTH (تعديل مقاس الصاج بالسحب)";

            var opts = new JigPromptPointOptions($"\n[Revit Drag: {modeLabel} | W={CurrentWidthMm:0}×{_origH:0} | L={CurrentStart.DistanceTo(CurrentEnd) * _dToMm / 1000.0:0.00}m] Drag & click or ")
            {
                BasePoint = _basePt,
                UseBasePoint = true,
                UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted
            };
            opts.Keywords.Add("Move");
            opts.Keywords.Add("StretchStart");
            opts.Keywords.Add("StretchEnd");
            if (!_isPipe)
            {
                opts.Keywords.Add("Width");
                opts.Keywords.Add("Height");
            }

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword)
            {
                RequestedKeyword = ppr.StringResult;
                return SamplerStatus.Cancel;
            }
            if (ppr.Status != PromptStatus.OK)
                return SamplerStatus.Cancel;

            Point3d cur = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Vector3d delta = cur - _basePt;

            Point3d nextS = _origStart;
            Point3d nextE = _origEnd;
            double nextW = _origW;
            Vector3d nextMove = new Vector3d(0.0, 0.0, 0.0);

            if (ActiveMode == MepGripKind.CenterMove)
            {
                nextMove = delta;
                nextS = _origStart + delta;
                nextE = _origEnd + delta;
            }
            else if (ActiveMode == MepGripKind.StartStretch)
            {
                double along = delta.DotProduct(_dir);
                Point3d cand = _origStart + _dir * along;
                if (cand.DistanceTo(_origEnd) >= 80.0 * _sc) nextS = cand;
            }
            else if (ActiveMode == MepGripKind.EndStretch)
            {
                double along = delta.DotProduct(_dir);
                Point3d cand = _origEnd + _dir * along;
                if (_origStart.DistanceTo(cand) >= 80.0 * _sc) nextE = cand;
            }
            else if (ActiveMode == MepGripKind.ResizeLeftWall || ActiveMode == MepGripKind.ResizeRightWall)
            {
                // المسافة العمودية من محور الدكت × 2 = العرض الجديد (مع تقريب لأقرب 50مم قياسي)
                double perpDistMm = Math.Abs((cur - _origStart).DotProduct(_perp)) * _dToMm;
                double rawW = Math.Max(100.0, Math.Min(3000.0, perpDistMm * 2.0));
                nextW = Math.Max(100.0, Math.Round(rawW / 50.0) * 50.0);
            }

            if (nextS.DistanceTo(CurrentStart) < 1e-3 && nextE.DistanceTo(CurrentEnd) < 1e-3 && Math.Abs(nextW - CurrentWidthMm) < 0.5)
                return SamplerStatus.NoChange;

            CurrentStart = nextS;
            CurrentEnd = nextE;
            CurrentWidthMm = nextW;
            CurrentMoveVec = nextMove;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            double hw = (CurrentWidthMm * 0.5) * _sc;
            short col = (ActiveMode == MepGripKind.ResizeLeftWall || ActiveMode == MepGripKind.ResizeRightWall) ? (short)3 : (short)4;

            using (var l1 = new AcadLine(CurrentStart + _perp * hw, CurrentEnd + _perp * hw) { ColorIndex = col })
            using (var l2 = new AcadLine(CurrentStart - _perp * hw, CurrentEnd - _perp * hw) { ColorIndex = col })
            using (var cl = new AcadLine(CurrentStart, CurrentEnd) { ColorIndex = 2 })
            using (var f1 = new AcadLine(CurrentStart + _perp * hw, CurrentStart - _perp * hw) { ColorIndex = col })
            using (var f2 = new AcadLine(CurrentEnd + _perp * hw, CurrentEnd - _perp * hw) { ColorIndex = col })
            {
                draw.Geometry.Draw(l1);
                draw.Geometry.Draw(l2);
                draw.Geometry.Draw(cl);
                draw.Geometry.Draw(f1);
                draw.Geometry.Draw(f2);
            }

            // رسم معاينة الاكسسوارات والدمابر المتحركة مع الدكت في الوقت الفعلي!
            foreach (var ac in _hostedAccCenters)
            {
                Point3d movedAc = ac + CurrentMoveVec;
                using (var c = new Circle(movedAc, Vector3d.ZAxis, Math.Max(hw * 0.65, 90.0 * _sc)) { ColorIndex = 2 })
                    draw.Geometry.Draw(c);
            }

            return true;
        }
    }

    // =========================================================================
    // 3. أداة سحب وتحريك الاكسسوارات والديفيوزرات والدمابر (Revit Accessory Slider & Flex Stretcher)
    // =========================================================================
    public class RevitAccessoryDragJig : DrawJig
    {
        private readonly Point3d _origPos;
        private readonly bool _hasHostAxis;
        private readonly Point3d _hostStart, _hostEnd;
        private readonly Vector3d _hostDir;
        private readonly double _hostLen, _previewRad;
        private readonly List<Point3d> _connectedFlexOtherEnds;

        public bool ConstrainToHost { get; set; }
        public Point3d TargetPoint { get; private set; }
        public string RequestedKeyword { get; private set; }

        public RevitAccessoryDragJig(
            Point3d origPos, bool hasHostAxis, Point3d hostStart, Point3d hostEnd,
            double previewRad, List<Point3d> connectedFlexOtherEnds)
        {
            _origPos = origPos;
            _hasHostAxis = hasHostAxis;
            _hostStart = hostStart;
            _hostEnd = hostEnd;
            _hostLen = hostStart.DistanceTo(hostEnd);
            _hostDir = _hostLen > 1e-3 ? (hostEnd - hostStart).GetNormal() : Vector3d.XAxis;
            _previewRad = Math.Max(previewRad, 120.0 * MepFlowSettings.Current.MmToDrawing);
            _connectedFlexOtherEnds = connectedFlexOtherEnds ?? new List<Point3d>();

            ConstrainToHost = hasHostAxis;
            TargetPoint = origPos;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string modeTxt = ConstrainToHost ? "SLIDE ALONG DUCT/PIPE (انزلاق على المسار)" : "FREE MOVE (تحريك حر + شد الفليكس)";
            var opts = new JigPromptPointOptions($"\n[Revit Accessory Drag: {modeTxt}] Drag to new position or ")
            {
                BasePoint = _origPos,
                UseBasePoint = true,
                UserInputControls = UserInputControls.Accept3dCoordinates
            };
            if (_hasHostAxis)
            {
                opts.Keywords.Add("Slide");
                opts.Keywords.Add("Free");
            }

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword)
            {
                RequestedKeyword = ppr.StringResult;
                return SamplerStatus.Cancel;
            }
            if (ppr.Status != PromptStatus.OK)
                return SamplerStatus.Cancel;

            Point3d raw = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d cand = raw;
            if (ConstrainToHost && _hasHostAxis && _hostLen > 1e-3)
            {
                double t = Math.Max(0.0, Math.Min(_hostLen, (raw - _hostStart).DotProduct(_hostDir)));
                cand = _hostStart + _hostDir * t;
            }

            if (cand.DistanceTo(TargetPoint) < 1e-3)
                return SamplerStatus.NoChange;

            TargetPoint = cand;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            double r = _previewRad;
            using (var c = new Circle(TargetPoint, Vector3d.ZAxis, r) { ColorIndex = 4 })
            using (var h = new AcadLine(TargetPoint - new Vector3d(r, 0, 0), TargetPoint + new Vector3d(r, 0, 0)) { ColorIndex = 2 })
            using (var v = new AcadLine(TargetPoint - new Vector3d(0, r, 0), TargetPoint + new Vector3d(0, r, 0)) { ColorIndex = 2 })
            {
                draw.Geometry.Draw(c);
                draw.Geometry.Draw(h);
                draw.Geometry.Draw(v);
            }

            // معاينة شد الوصلات المرنة (Flex Duct) المرتبطة بالديفيوزر أثناء السحب!
            foreach (var other in _connectedFlexOtherEnds)
            {
                using (var flx = new AcadLine(other, TargetPoint) { ColorIndex = 3 })
                    draw.Geometry.Draw(flx);
            }
            return true;
        }
    }

    // =========================================================================
    // 4. الأوامر المباشرة للمستخدم (Revit Drag / Stretch / Resize / Toggle Grips)
    // =========================================================================
    public class MepFlowRevitDragCommands
    {
        [CommandMethod("MEPFLOW_REVIT_DRAG")]
        public void RunRevitInteractiveDrag()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            ExecuteInteractiveDrag(initialPreferredMode: null);
        }

        [CommandMethod("MEPFLOW_STRETCH_DUCT")]
        public void RunRevitStretchOrResizeDuct()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            ExecuteInteractiveDrag(initialPreferredMode: MepGripKind.EndStretch);
        }

        [CommandMethod("MEPFLOW_RESIZE_DUCT")]
        public void RunRevitResizeDuct()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            ExecuteInteractiveDrag(initialPreferredMode: MepGripKind.ResizeLeftWall);
        }

        [CommandMethod("MEPFLOW_TOGGLE_GRIPS")]
        public void ToggleRevitSmartGrips()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (MepFlowGripOverruleManager.IsEnabled)
            {
                MepFlowGripOverruleManager.Unregister();
                doc.Editor.WriteMessage("\n[MEP FLOW] Revit-Style Smart Grips DISABLED.");
            }
            else
            {
                MepFlowGripOverruleManager.Register();
                doc.Editor.WriteMessage("\n[MEP FLOW] Revit-Style Smart Grips ENABLED! Click any Duct or Pipe to Stretch, Move, or Resize width directly.");
            }
        }

        private void ExecuteInteractiveDrag(MepGripKind? initialPreferredMode)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;
            double sc = MepFlowSettings.Current.MmToDrawing;

            while (true)
            {
                var peo = new PromptEntityOptions("\n[Revit Drag] Pick any Duct, Pipe, or Accessory (VCD/FD/Diffuser/Valve) [or Esc to finish]: ");
                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                Point3d pickPt = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);

                // التحقق هل العنصر المختار دكت أو ماسورة أم اكسسوار (BlockReference)
                bool isDuct = false, isPipe = false, isBlock = false;
                ObjectId centerId = ObjectId.Null;
                Point3d pStart = Point3d.Origin, pEnd = Point3d.Origin;
                double wMm = 400.0, hMm = 300.0;
                var hostedCenters = new List<Point3d>();

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(per.ObjectId, OpenMode.ForRead) as Entity;
                    if (ent is BlockReference)
                    {
                        isBlock = true;
                    }
                    else if (DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out MainDuctMetadata dm))
                    {
                        isDuct = true;
                        centerId = dm.CenterLineId;
                        pStart = dm.AxisStart;
                        pEnd = dm.AxisEnd;
                        wMm = dm.Width;
                        hMm = dm.Height;
                        hostedCenters = CollectHostedAccessoryCenters(tr, db, pStart, pEnd, wMm, sc);
                    }
                    else if (PipeXDataHelper.TryReadPipeData(tr, db, per.ObjectId, out MainPipeMetadata pm))
                    {
                        isPipe = true;
                        centerId = pm.CenterLineId;
                        pStart = pm.AxisStart;
                        pEnd = pm.AxisEnd;
                        wMm = pm.OuterDiameter > 5.0 ? pm.OuterDiameter : PipeCatalog.GetOuterDiameter(pm.Material, pm.NominalSize);
                        hMm = wMm;
                        hostedCenters = CollectHostedAccessoryCenters(tr, db, pStart, pEnd, wMm, sc);
                    }
                    tr.Commit();
                }

                if (isBlock)
                {
                    DragAccessoryInteractive(db, ed, per.ObjectId);
                    continue;
                }

                if (!isDuct && !isPipe)
                {
                    ed.WriteMessage("\n  -> Selected entity is not an MEP Duct, Pipe, or Accessory.");
                    continue;
                }

                // تحديد الوضع الابتدائي الذكي حسب مكان النقرة (قرب البداية = تطويل، قرب النهاية = تطويل، بالمنتصف = تحريك)
                MepGripKind mode;
                if (initialPreferredMode.HasValue)
                {
                    if (initialPreferredMode.Value == MepGripKind.EndStretch)
                        mode = pickPt.DistanceTo(pStart) < pickPt.DistanceTo(pEnd) ? MepGripKind.StartStretch : MepGripKind.EndStretch;
                    else if (initialPreferredMode.Value == MepGripKind.ResizeLeftWall && isPipe)
                        mode = MepGripKind.EndStretch;
                    else
                        mode = initialPreferredMode.Value;
                }
                else
                {
                    double len = pStart.DistanceTo(pEnd);
                    if (pickPt.DistanceTo(pStart) <= len * 0.22) mode = MepGripKind.StartStretch;
                    else if (pickPt.DistanceTo(pEnd) <= len * 0.22) mode = MepGripKind.EndStretch;
                    else mode = MepGripKind.CenterMove;
                }

                double activeH = hMm;
                while (true)
                {
                    Point3d basePt = mode == MepGripKind.StartStretch ? pStart
                        : (mode == MepGripKind.EndStretch ? pEnd : (pStart + (pEnd - pStart) * 0.5));

                    var jig = new RevitDuctDragJig(pStart, pEnd, basePt, wMm, activeH, isPipe, mode, hostedCenters);
                    PromptResult jr = ed.Drag(jig);

                    if (!string.IsNullOrEmpty(jig.RequestedKeyword))
                    {
                        string kw = jig.RequestedKeyword;
                        if (kw == "Move") { mode = MepGripKind.CenterMove; continue; }
                        if (kw == "StretchStart") { mode = MepGripKind.StartStretch; continue; }
                        if (kw == "StretchEnd") { mode = MepGripKind.EndStretch; continue; }
                        if (kw == "Width") { mode = MepGripKind.ResizeLeftWall; continue; }
                        if (kw == "Height")
                        {
                            activeH = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter new Duct Height H (mm)", activeH, true);
                            MepRevitEditKernel.ApplyGeometryToDatabase(
                                db, centerId, isPipe, pStart, pEnd, wMm, pStart, pEnd, wMm, activeH, new Vector3d(0.0, 0.0, 0.0), MepGripKind.ResizeLeftWall);
                            ed.WriteMessage($"\n  -> Updated Duct Height to {wMm:0}×{activeH:0} mm.");
                            break;
                        }
                    }

                    if (jr.Status == PromptStatus.OK)
                    {
                        MepRevitEditKernel.ApplyGeometryToDatabase(
                            db, centerId, isPipe,
                            pStart, pEnd, wMm,
                            jig.CurrentStart, jig.CurrentEnd, jig.CurrentWidthMm, activeH,
                            jig.CurrentMoveVec, mode);

                        ed.WriteMessage($"\n  -> Updated: {jig.CurrentWidthMm:0}×{activeH:0} mm | Length = {jig.CurrentStart.DistanceTo(jig.CurrentEnd) * MepFlowSettings.Current.DrawingToMm / 1000.0:0.00} m.");
                    }
                    break;
                }
            }
        }

        private static void DragAccessoryInteractive(Database db, Editor ed, ObjectId blkId)
        {
            double sc = MepFlowSettings.Current.MmToDrawing;
            Point3d origPos;
            bool hasHost = false;
            Point3d hostS = Point3d.Origin, hostE = Point3d.Origin;
            double previewRad = 180.0 * sc;
            var flexLinks = new List<(ObjectId FlexCenterId, bool MoveFlexStart, Point3d FixedEnd, double DiaMm)>();
            ObjectId nearbyTagId = ObjectId.Null;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockReference br = tr.GetObject(blkId, OpenMode.ForRead) as BlockReference;
                if (br == null) return;
                origPos = new Point3d(br.Position.X, br.Position.Y, 0.0);

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                double bestHostDist = 260.0 * sc;
                double bestTagDist = 650.0 * sc;

                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased || oid == blkId) continue;
                    Entity e = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                    if (e == null) continue;

                    if (e is AcadLine ln)
                    {
                        // كشف الوصلة المرنة (Flex Duct) المتصلة بهذا الديفيوزر
                        if (string.Equals(ln.Layer, MepFlowXDataHelper.LayerFlexDuct, StringComparison.OrdinalIgnoreCase)
                            && MepFlowXDataHelper.TryReadBimData(tr, db, oid, out MepBimElementData fBim) && fBim.Kind == "FLEX")
                        {
                            double dS = ln.StartPoint.DistanceTo(origPos);
                            double dE = ln.EndPoint.DistanceTo(origPos);
                            if (dS <= 380.0 * sc || dE <= 380.0 * sc)
                            {
                                bool mvStart = dS <= dE;
                                flexLinks.Add((oid, mvStart, mvStart ? ln.EndPoint : ln.StartPoint, fBim.WidthMm));
                            }
                            continue;
                        }

                        // كشف الدكت أو الماسورة الحاضنة للاكسسوار (للسماح بالانزلاق الدقيق عليها!)
                        if (DuctXDataHelper.TryReadDuctData(tr, db, oid, out MainDuctMetadata dm) && dm.CenterLineId == oid)
                        {
                            double dAxis = DistToSegment2D(origPos, dm.AxisStart, dm.AxisEnd);
                            if (dAxis < bestHostDist)
                            {
                                bestHostDist = dAxis;
                                hasHost = true;
                                hostS = dm.AxisStart;
                                hostE = dm.AxisEnd;
                                previewRad = (dm.Width * 0.45) * sc;
                            }
                        }
                        else if (PipeXDataHelper.TryReadPipeData(tr, db, oid, out MainPipeMetadata pm) && pm.CenterLineId == oid)
                        {
                            double dAxis = DistToSegment2D(origPos, pm.AxisStart, pm.AxisEnd);
                            if (dAxis < bestHostDist)
                            {
                                bestHostDist = dAxis;
                                hasHost = true;
                                hostS = pm.AxisStart;
                                hostE = pm.AxisEnd;
                                previewRad = Math.Max(110.0, pm.OuterDiameter * 1.4) * sc;
                            }
                        }
                    }
                    else if (e is MText mt && (mt.Layer == DuctGeometryBuilder.TagLayer || mt.Layer == PipeCatalog.PipeTagLayer))
                    {
                        double dt = mt.Location.DistanceTo(origPos);
                        if (dt < bestTagDist) { bestTagDist = dt; nearbyTagId = oid; }
                    }
                }
                tr.Commit();
            }

            bool slideMode = hasHost && flexLinks.Count == 0;
            while (true)
            {
                var jig = new RevitAccessoryDragJig(
                    origPos, hasHost, hostS, hostE, previewRad,
                    flexLinks.Select(f => f.FixedEnd).ToList())
                {
                    ConstrainToHost = slideMode
                };

                PromptResult jr = ed.Drag(jig);
                if (!string.IsNullOrEmpty(jig.RequestedKeyword))
                {
                    slideMode = jig.RequestedKeyword == "Slide";
                    continue;
                }
                if (jr.Status != PromptStatus.OK) return;

                Vector3d disp = jig.TargetPoint - origPos;
                if (disp.Length < 1e-4) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockReference br = tr.GetObject(blkId, OpenMode.ForWrite) as BlockReference;
                    if (br != null) br.TransformBy(Matrix3d.Displacement(disp));

                    if (!nearbyTagId.IsNull && !nearbyTagId.IsErased && tr.GetObject(nearbyTagId, OpenMode.ForWrite) is MText mt)
                        mt.TransformBy(Matrix3d.Displacement(disp));

                    // إعادة رسم وتمديد أي وصلة مرنة (Flex Duct) مرتبطة بالديفيوزر تلقائياً!
                    foreach (var fl in flexLinks)
                    {
                        RebuildStretchedFlexDuct(tr, db, fl.FlexCenterId, fl.FixedEnd, jig.TargetPoint, fl.DiaMm, sc);
                    }

                    tr.Commit();
                }

                ed.WriteMessage($"\n  -> Moved accessory ({disp.Length * MepFlowSettings.Current.DrawingToMm:0} mm)" +
                                (flexLinks.Count > 0 ? $" & auto-stretched {flexLinks.Count} Flex Duct(s)!" : "."));
                return;
            }
        }

        private static void RebuildStretchedFlexDuct(
            Transaction tr, Database db, ObjectId flexCenterId, Point3d fixedPt, Point3d movedPt, double diaMm, double sc)
        {
            if (flexCenterId.IsNull || flexCenterId.IsErased) return;
            AcadLine cl = tr.GetObject(flexCenterId, OpenMode.ForWrite) as AcadLine;
            if (cl == null) return;

            Point3d oldA = cl.StartPoint, oldB = cl.EndPoint;
            double oldLen = oldA.DistanceTo(oldB);
            double r = (diaMm * 0.5) * sc;

            // حذف خطوط التموج القديمة للوصلة المرنة حول نفس المحور
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == flexCenterId) continue;
                Entity e = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (e == null || !string.Equals(e.Layer, MepFlowXDataHelper.LayerFlexDuct, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    Extents3d ext = e.GeometricExtents;
                    Point3d ec = ext.MinPoint + (ext.MaxPoint - ext.MinPoint) * 0.5;
                    if (DistToSegment2D(ec, oldA, oldB) <= r * 1.45 && oldLen > 1e-3)
                    {
                        e.UpgradeOpen();
                        e.Erase();
                    }
                }
                catch { }
            }

            // تحديث محور الفليكس وإعادة رسم التموجات النظيفة نحو موقع الديفيوزر الجديد!
            cl.StartPoint = fixedPt;
            cl.EndPoint = movedPt;
            double newLen = fixedPt.DistanceTo(movedPt);
            if (newLen < 40.0 * sc) return;

            Vector3d dir = (movedPt - fixedPt).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double pitch = Math.Max(45.0 * sc, r * 0.55);
            int rings = Math.Max(4, (int)Math.Round(newLen / pitch));

            var plTop = new DbPolyline(rings + 1);
            var plBot = new DbPolyline(rings + 1);
            for (int i = 0; i <= rings; i++)
            {
                double t = (double)i / rings;
                Point3d bp = fixedPt + dir * (newLen * t);
                double wave = (i % 2 == 0) ? r * 1.08 : r * 0.86;
                Point3d ptTop = bp + perp * wave;
                Point3d ptBot = bp - perp * wave;
                plTop.AddVertexAt(i, new Point2d(ptTop.X, ptTop.Y), 0, 0, 0);
                plBot.AddVertexAt(i, new Point2d(ptBot.X, ptBot.Y), 0, 0, 0);
                if (i > 0 && i < rings)
                {
                    var rib = new AcadLine(ptTop, ptBot) { Layer = MepFlowXDataHelper.LayerFlexDuct, ColorIndex = 4 };
                    space.AppendEntity(rib); tr.AddNewlyCreatedDBObject(rib, true);
                }
            }
            plTop.Layer = MepFlowXDataHelper.LayerFlexDuct; plTop.ColorIndex = 4;
            plBot.Layer = MepFlowXDataHelper.LayerFlexDuct; plBot.ColorIndex = 4;
            space.AppendEntity(plTop); tr.AddNewlyCreatedDBObject(plTop, true);
            space.AppendEntity(plBot); tr.AddNewlyCreatedDBObject(plBot, true);
        }

        private static List<Point3d> CollectHostedAccessoryCenters(
            Transaction tr, Database db, Point3d s, Point3d e, double wMm, double sc)
        {
            var list = new List<Point3d>();
            double len = s.DistanceTo(e);
            if (len < 1.0) return list;
            Vector3d dir = (e - s).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            double hw = (wMm * 0.5) * sc;

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased) continue;
                if (tr.GetObject(oid, OpenMode.ForRead) is BlockReference br)
                {
                    Point3d p = new Point3d(br.Position.X, br.Position.Y, 0.0);
                    double t = (p - s).DotProduct(dir);
                    double lat = Math.Abs((p - s).DotProduct(perp));
                    if (t >= -120.0 * sc && t <= len + 120.0 * sc && lat <= hw + 140.0 * sc)
                        list.Add(p);
                }
            }
            return list;
        }

        private static double DistToSegment2D(Point3d p, Point3d a, Point3d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-6) return Math.Sqrt(Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2));
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2));
            double px = a.X + t * dx, py = a.Y + t * dy;
            return Math.Sqrt(Math.Pow(p.X - px, 2) + Math.Pow(p.Y - py, 2));
        }
    }
}
