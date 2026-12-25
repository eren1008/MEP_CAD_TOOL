// =============================================================================
//  PipeOffsetJumpRoll.cs — أدوات تعديل مسار المواسير
//  Offset: تحريك المواسير بشكل متوازي
//  Jump: تعدية مواسير فوق/تحت أخرى
//  Roll: ثني المواسير بزاوية مائلة
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    /// <summary>
    /// نوع تعديل المسار
    /// </summary>
    public enum PipeOffsetType
    {
        Parallel = 0,      // تحريك متوازي
        Perpendicular = 1, // تحريك عمودي
        JumpOver = 2,      // تعدية فوق
        JumpUnder = 3,     // تعدية تحت
        RollUp = 4,        // ثني للأعلى
        RollDown = 5       // ثني للأسفل
    }

    /// <summary>
    /// خيارات الـ Offset
    /// </summary>
    public class PipeOffsetOptions
    {
        public double OffsetDistanceMm { get; set; } = 500.0;
        public PipeOffsetType OffsetType { get; set; } = PipeOffsetType.Parallel;
        public bool UseElbows { get; set; } = true;
        public bool AddFlanges { get; set; } = true;
        public string PipeMaterial { get; set; } = "Steel";
    }

    /// <summary>
    /// خيارات الـ Jump
    /// </summary>
    public class PipeJumpOptions
    {
        public double JumpHeightMm { get; set; } = 1000.0;
        public double ClearanceMm { get; set; } = 200.0;
        public bool UseLongRadiusElbows { get; set; } = true;
        public double VerticalSegmentLengthMm { get; set; } = 500.0;
    }

    /// <summary>
    /// خيارات الـ Roll
    /// </summary>
    public class PipeRollOptions
    {
        public double RollAngleDeg { get; set; } = 15.0;
        public double RollRadiusMm { get; set; } = 0.0; // 0 = automatic (1.5×OD)
        public bool KeepEndElevation { get; set; } = true;
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class PipeOffsetJumpRoll
    {
        /// <summary>
        /// تنفيذ Offset على مواسير محددة
        /// </summary>
        public static bool ApplyOffset(IEnumerable<ObjectId> pipeIds, PipeOffsetOptions options)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    foreach (var pipeId in pipeIds)
                    {
                        if (pipeId.IsNull) continue;
                        ApplySingleOffset(tx, pipeId, options);
                    }

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PipeOffset] خطأ: {ex.Message}");
                return false;
            }
        }

        private static void ApplySingleOffset(TxHelper tx, ObjectId pipeId, PipeOffsetOptions options)
        {
            var line = tx.GetForRead<Line>(pipeId);
            if (line == null) return;

            Point3d start = line.StartPoint;
            Point3d end = line.EndPoint;
            Vector3d dir = end - start;
            double length = dir.Length;

            // حساب اتجاه الـ Offset
            Vector3d offsetDir = Vector3d.ZAxis;
            if (options.OffsetType == PipeOffsetType.Parallel)
                offsetDir = new Vector3d(-dir.Y, dir.X, 0).GetNormal() * options.OffsetDistanceMm;
            else if (options.OffsetType == PipeOffsetType.Perpendicular)
                offsetDir = Vector3d.ZAxis * options.OffsetDistanceMm;

            // إنشاء مسار الـ Offset: Original → Elbow → Offset segment → Elbow
            if (options.UseElbows)
            {
                double od = 100; // افتراضي، يُقرأ من XData لاحقاً
                var elbow1 = PipeFittingLibrary.CreateElbow90(od, start);
                var elbow2 = PipeFittingLibrary.CreateElbow90(od, start + offsetDir);
                var offsetLine = new Line
                {
                    StartPoint = start + offsetDir,
                    EndPoint = end + offsetDir,
                    Layer = line.Layer
                };
                tx.AddNew(offsetLine);
            }
        }

        /// <summary>
        /// تنفيذ Jump (تعدية فوق/تحت)
        /// </summary>
        public static bool ApplyJump(ObjectId pipeId, PipeJumpOptions options)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    var line = tx.GetForRead<Line>(pipeId);
                    if (line == null) return false;

                    Point3d start = line.StartPoint;
                    Point3d end = line.EndPoint;
                    Vector3d dir = end - start;
                    double midX = (start.X + end.X) / 2;
                    double midY = (start.Y + end.Y) / 2;
                    double zBase = start.Z;

                    // النقاط الجديدة
                    Point3d p1 = new Point3d(start.X, start.Y, zBase);
                    Point3d p2 = new Point3d(midX - options.VerticalSegmentLengthMm / 2, midY, zBase);
                    Point3d p3 = new Point3d(midX - options.VerticalSegmentLengthMm / 2, midY, zBase + options.JumpHeightMm);
                    Point3d p4 = new Point3d(midX + options.VerticalSegmentLengthMm / 2, midY, zBase + options.JumpHeightMm);
                    Point3d p5 = new Point3d(midX + options.VerticalSegmentLengthMm / 2, midY, zBase);
                    Point3d p6 = new Point3d(end.X, end.Y, zBase);

                    // رسم المسار الجديد
                    var seg1 = new Line { StartPoint = p1, EndPoint = p2, Layer = line.Layer };
                    var seg2 = new Line { StartPoint = p2, EndPoint = p3, Layer = line.Layer };
                    var seg3 = new Line { StartPoint = p3, EndPoint = p4, Layer = line.Layer };
                    var seg4 = new Line { StartPoint = p4, EndPoint = p5, Layer = line.Layer };
                    var seg5 = new Line { StartPoint = p5, EndPoint = p6, Layer = line.Layer };

                    tx.AddNew(seg1); tx.AddNew(seg2); tx.AddNew(seg3); tx.AddNew(seg4); tx.AddNew(seg5);

                    // حذف الخط الأصلي
                    tx.GetForWrite<Line>(pipeId).Erase();

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PipeJump] خطأ: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// تنفيذ Roll (ثني بزاوية)
        /// </summary>
        public static bool ApplyRoll(ObjectId pipeId, PipeRollOptions options)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    var line = tx.GetForRead<Line>(pipeId);
                    if (line == null) return false;

                    Point3d start = line.StartPoint;
                    Point3d end = line.EndPoint;
                    Vector3d dir = end - start;
                    double length = dir.Length;
                    double angleRad = options.RollAngleDeg * Math.PI / 180.0;
                    double rollRadius = options.RollRadiusMm > 0 ? options.RollRadiusMm : length / (2 * Math.Sin(angleRad / 2));

                    // نقطة منحنى بسيطة (3-point arc)
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0).GetNormal() * Math.Tan(angleRad / 2) * rollRadius;
                    Point3d mid = new Point3d((start.X + end.X) / 2.0, (start.Y + end.Y) / 2.0, (start.Z + end.Z) / 2.0) + perp;

                    // رسم منحنى بسيط (Polyline)
                    var arc = new Arc
                    {
                        Center = mid,
                        Radius = rollRadius,
                        StartAngle = 0,
                        EndAngle = angleRad,
                        Layer = line.Layer
                    };
                    tx.AddNew(arc);

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PipeRoll] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
