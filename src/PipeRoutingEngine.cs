using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum PipeMaterial
    {
        SteelFire = 0,
        PvcDrain = 1,
        PprWater = 2,
        Hdpe = 3,
        GasSuppression = 4
    }

    public class PipeSegmentData
    {
        public Point3d ActualStartPt { get; set; }
        public Point3d EndPt { get; set; }
        public Vector3d Direction { get; set; }
        public PipeMaterial Material { get; set; }
        public string SubSystem { get; set; }
        public double NominalSize { get; set; }
        public double OuterDiameter { get; set; }
        public double Elevation { get; set; }
        public double SlopePercent { get; set; }
        public bool IsDoubleLine { get; set; }

        public ObjectId LeftLineId { get; set; }
        public ObjectId RightLineId { get; set; }
        public ObjectId CenterLineId { get; set; }
        public ObjectId TagId { get; set; }
    }

    public class MainPipeMetadata
    {
        public PipeMaterial Material { get; set; }
        public string SubSystem { get; set; }
        public double NominalSize { get; set; }
        public double OuterDiameter { get; set; }
        public double Elevation { get; set; }
        public double SlopePercent { get; set; }
        public bool IsDoubleLine { get; set; }
        public Vector3d FlowDir { get; set; }

        public ObjectId CenterLineId { get; set; }
        public ObjectId LeftLineId { get; set; }
        public ObjectId RightLineId { get; set; }
        public ObjectId PickedEntityId { get; set; }

        public Point3d AxisStart { get; set; }
        public Point3d AxisEnd { get; set; }
    }

    public class PipeStepGeometry
    {
        public bool HasElbow { get; set; }
        public Point3d ElbowStartT1 { get; set; }
        public Point3d ElbowEndT2 { get; set; }

        public bool HasReducer { get; set; }
        public Point3d StraightStartPt { get; set; }
        public Point3d StraightEndPt { get; set; }

        public List<Entity> ElbowEntities { get; } = new List<Entity>();
        public List<Entity> ReducerEntities { get; } = new List<Entity>();

        public Line StraightLeft { get; set; }
        public Line StraightRight { get; set; }
        public Line StraightCenter { get; set; }

        public IEnumerable<Entity> GetAllEntities()
        {
            foreach (var e in ElbowEntities) yield return e;
            foreach (var e in ReducerEntities) yield return e;
            if (StraightLeft != null) yield return StraightLeft;
            if (StraightRight != null) yield return StraightRight;
            if (StraightCenter != null) yield return StraightCenter;
        }

        public void DisposeAll()
        {
            foreach (var e in GetAllEntities())
                e.Dispose();
        }
    }

    /// <summary>
    /// كتالوج الأقطار القياسية (OD الحقيقي) والأنظمة والألوان لكل نوع مواسير
    /// </summary>
    public static class PipeCatalog
    {
        public const string SteelFireLayer = "P-FIRE-STEEL";
        public const string SteelChwLayer = "P-CHW-STEEL";
        public const string PvcDrainLayer = "P-PVC-DRAIN";
        public const string PprColdLayer = "P-PPR-CW";
        public const string PprHotLayer = "P-PPR-HW";
        public const string HdpeLayer = "P-HDPE-PIPE";
        public const string GasPipeLayer = "P-FIRE-GAS";
        public const string PipeCenterLayer = "P-PIPE-CL";
        public const string PipeTagLayer = "P-PIPE-TAG";

        private static readonly Dictionary<int, (double Od, string InchLabel)> SteelTable =
            new Dictionary<int, (double, string)>
            {
                { 15, (21.3, "1/2\"") },
                { 20, (26.7, "3/4\"") },
                { 25, (33.4, "1\"") },
                { 32, (42.2, "1-1/4\"") },
                { 40, (48.3, "1-1/2\"") },
                { 50, (60.3, "2\"") },
                { 65, (73.0, "2-1/2\"") },
                { 80, (88.9, "3\"") },
                { 100, (114.3, "4\"") },
                { 125, (141.3, "5\"") },
                { 150, (168.3, "6\"") },
                { 200, (219.1, "8\"") },
                { 250, (273.0, "10\"") },
                { 300, (323.9, "12\"") }
            };

        public static double GetOuterDiameter(PipeMaterial mat, double nominalSize)
        {
            if (mat == PipeMaterial.SteelFire || mat == PipeMaterial.GasSuppression)
            {
                int dn = (int)Math.Round(nominalSize);
                if (SteelTable.TryGetValue(dn, out var info))
                    return info.Od;
                return Math.Max(20.0, nominalSize * 1.12);
            }
            return Math.Max(16.0, nominalSize);
        }

        public static string FormatSizeText(PipeMaterial mat, double nominalSize)
        {
            if (mat == PipeMaterial.SteelFire || mat == PipeMaterial.GasSuppression)
            {
                int dn = (int)Math.Round(nominalSize);
                if (SteelTable.TryGetValue(dn, out var info))
                    return $"DN{dn} ({info.InchLabel})";
                return $"DN{dn}";
            }
            return $"Ø{nominalSize:0}";
        }

        public static string[] GetSubSystems(PipeMaterial mat)
        {
            switch (mat)
            {
                case PipeMaterial.SteelFire: return new[] { "FF", "CHWS", "CHWR", "STL" };
                case PipeMaterial.PvcDrain: return new[] { "WP", "SP", "VP", "RWP" };
                case PipeMaterial.PprWater: return new[] { "CW", "HW", "HWR" };
                case PipeMaterial.Hdpe: return new[] { "HDPE-FF", "HDPE-W", "HDPE-D" };
                case PipeMaterial.GasSuppression: return new[] { "CO2", "FM200", "NOVEC", "FOAM" };
                default: return new[] { "PIPE" };
            }
        }

        public static string GetMaterialPrefix(PipeMaterial mat)
        {
            switch (mat)
            {
                case PipeMaterial.SteelFire: return "STL";
                case PipeMaterial.PvcDrain: return "uPVC";
                case PipeMaterial.PprWater: return "PPR";
                case PipeMaterial.Hdpe: return "HDPE";
                case PipeMaterial.GasSuppression: return "SCH80";
                default: return "PIPE";
            }
        }

        public static string GetLayerName(PipeMaterial mat, string subSystem)
        {
            switch (mat)
            {
                case PipeMaterial.SteelFire:
                    return (subSystem == "CHWS" || subSystem == "CHWR" || subSystem == "STL") ? SteelChwLayer : SteelFireLayer;
                case PipeMaterial.PvcDrain:
                    return PvcDrainLayer;
                case PipeMaterial.PprWater:
                    return (subSystem == "HW" || subSystem == "HWR") ? PprHotLayer : PprColdLayer;
                case PipeMaterial.Hdpe:
                    return HdpeLayer;
                case PipeMaterial.GasSuppression:
                    return GasPipeLayer;
                default:
                    return SteelFireLayer;
            }
        }

        public static short GetPreviewColor(PipeMaterial mat, string subSystem)
        {
            switch (mat)
            {
                case PipeMaterial.SteelFire:
                    return (subSystem == "CHWS" || subSystem == "CHWR" || subSystem == "STL") ? (short)4 : (short)1;
                case PipeMaterial.PvcDrain:
                    return 30;
                case PipeMaterial.PprWater:
                    return (subSystem == "HW" || subSystem == "HWR") ? (short)6 : (short)5;
                case PipeMaterial.Hdpe:
                    return 3;
                case PipeMaterial.GasSuppression:
                    return 210;
                default:
                    return 7;
            }
        }

        public static double GetDefaultElbowFactor(PipeMaterial mat)
        {
            switch (mat)
            {
                case PipeMaterial.PprWater: return 1.15;
                case PipeMaterial.PvcDrain: return 1.60;
                default: return 1.50;
            }
        }

        public static void EnsurePipeLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);

                if (!ltt.Has("CENTER"))
                {
                    try { db.LoadLineTypeFile("CENTER", "acadiso.lin"); }
                    catch { }
                }

                CreateLayer(tr, lt, ltt, SteelFireLayer, 1, null);
                CreateLayer(tr, lt, ltt, SteelChwLayer, 4, null);
                CreateLayer(tr, lt, ltt, PvcDrainLayer, 30, null);
                CreateLayer(tr, lt, ltt, PprColdLayer, 5, null);
                CreateLayer(tr, lt, ltt, PprHotLayer, 6, null);
                CreateLayer(tr, lt, ltt, HdpeLayer, 3, null);
                CreateLayer(tr, lt, ltt, GasPipeLayer, 210, null);
                CreateLayer(tr, lt, ltt, PipeCenterLayer, 8, "CENTER");
                CreateLayer(tr, lt, ltt, PipeTagLayer, 7, null);

                tr.Commit();
            }
        }

        private static void CreateLayer(
            Transaction tr, LayerTable lt, LinetypeTable ltt, string name, short colorIdx, string linetype)
        {
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            if (!string.IsNullOrEmpty(linetype) && ltt.Has(linetype))
                ltr.LinetypeObjectId = ltt[linetype];
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }
    }

    public static class PipeXDataHelper
    {
        public const string AppName = "HVAC_PIPE_APP";

        public static void EnsureRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(AppName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = AppName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        public static void AttachPipeData(
            Transaction tr,
            Database db,
            Line centerLine,
            Line leftLine,
            Line rightLine,
            PipeMaterial material,
            string subSystem,
            double nominalSize,
            double outerDiameter,
            double elevation,
            double slopePercent,
            bool isDoubleLine,
            Vector3d flowDir)
        {
            EnsureRegApp(tr, db);

            string cHandle = centerLine.Handle.ToString();
            string lHandle = leftLine != null ? leftLine.Handle.ToString() : "0";
            string rHandle = rightLine != null ? rightLine.Handle.ToString() : "0";

            AttachToEntity(centerLine, material, subSystem, nominalSize, outerDiameter, elevation, slopePercent, isDoubleLine, flowDir, cHandle, lHandle, rHandle);
            if (leftLine != null)
                AttachToEntity(leftLine, material, subSystem, nominalSize, outerDiameter, elevation, slopePercent, isDoubleLine, flowDir, cHandle, lHandle, rHandle);
            if (rightLine != null)
                AttachToEntity(rightLine, material, subSystem, nominalSize, outerDiameter, elevation, slopePercent, isDoubleLine, flowDir, cHandle, lHandle, rHandle);
        }

        public static void AttachToEntity(
            Entity ent,
            PipeMaterial material,
            string subSystem,
            double nominalSize,
            double outerDiameter,
            double elevation,
            double slopePercent,
            bool isDoubleLine,
            Vector3d flowDir,
            string cHandle,
            string lHandle,
            string rHandle)
        {
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)material),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, subSystem ?? "PIPE"),
                new TypedValue((int)DxfCode.ExtendedDataReal, nominalSize),
                new TypedValue((int)DxfCode.ExtendedDataReal, outerDiameter),
                new TypedValue((int)DxfCode.ExtendedDataReal, elevation),
                new TypedValue((int)DxfCode.ExtendedDataReal, slopePercent),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)(isDoubleLine ? 1 : 0)),
                new TypedValue((int)DxfCode.ExtendedDataReal, flowDir.X),
                new TypedValue((int)DxfCode.ExtendedDataReal, flowDir.Y),
                new TypedValue((int)DxfCode.ExtendedDataHandle, cHandle),
                new TypedValue((int)DxfCode.ExtendedDataHandle, lHandle),
                new TypedValue((int)DxfCode.ExtendedDataHandle, rHandle)))
            {
                ent.XData = rb;
            }
        }

        public static bool TryReadPipeData(Transaction tr, Database db, ObjectId pickedId, out MainPipeMetadata meta)
        {
            meta = null;
            Entity ent = tr.GetObject(pickedId, OpenMode.ForRead) as Entity;
            if (ent == null) return false;

            using (ResultBuffer rb = ent.GetXDataForApplication(AppName))
            {
                if (rb == null) return false;
                TypedValue[] v = rb.AsArray();
                if (v.Length < 13) return false;

                PipeMaterial mat = (PipeMaterial)Convert.ToInt16(v[1].Value);
                string sub = v[2].Value?.ToString() ?? "PIPE";
                double nom = Convert.ToDouble(v[3].Value);
                double od = Convert.ToDouble(v[4].Value);
                double elv = Convert.ToDouble(v[5].Value);
                double slope = Convert.ToDouble(v[6].Value);
                bool dbl = Convert.ToInt16(v[7].Value) != 0;
                double fx = Convert.ToDouble(v[8].Value);
                double fy = Convert.ToDouble(v[9].Value);

                ObjectId cId = ResolveHandle(db, v[10].Value?.ToString());
                ObjectId lId = ResolveHandle(db, v[11].Value?.ToString());
                ObjectId rId = ResolveHandle(db, v[12].Value?.ToString());

                if (cId.IsNull || cId.IsErased) return false;
                if (!(tr.GetObject(cId, OpenMode.ForRead) is Line centerLine)) return false;

                meta = new MainPipeMetadata
                {
                    Material = mat,
                    SubSystem = sub,
                    NominalSize = nom,
                    OuterDiameter = od,
                    Elevation = elv,
                    SlopePercent = slope,
                    IsDoubleLine = dbl,
                    FlowDir = new Vector3d(fx, fy, 0.0).GetNormal(),
                    CenterLineId = cId,
                    LeftLineId = lId,
                    RightLineId = rId,
                    PickedEntityId = pickedId,
                    AxisStart = centerLine.StartPoint,
                    AxisEnd = centerLine.EndPoint
                };
                return true;
            }
        }

        private static ObjectId ResolveHandle(Database db, string hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex == "0") return ObjectId.Null;
            try
            {
                long val = Convert.ToInt64(hex, 16);
                if (db.TryGetObjectId(new Handle(val), out ObjectId id))
                    return id;
            }
            catch { }
            return ObjectId.Null;
        }
    }

    /// <summary>
    /// أبعاد المشترك القياسي (Tee 90°) لتنسيق قص جدران الماسورة الرئيسية بدقة
    /// </summary>
    public struct PipeTeeMetrics
    {
        public double MainHalf;
        public double BranchHalf;
        public double FilletRadius;
        public double BodyHalfLen;      // نصف طول جسم المشترك على طول الماسورة الرئيسية
        public double BranchStubLen;    // طول رقبة المخرج من جدار الماسورة الرئيسية حتى الكوبلنج
        public double BranchOutletDist; // المسافة من محور الماسورة الرئيسية حتى مخرج المشترك
    }

    public struct PipeCrossMetrics
    {
        public double MainHalf;
        public double BranchHalfPos;
        public double BranchHalfNeg;
        public double FilletRadiusPos;
        public double FilletRadiusNeg;
        public double BodyHalfLen;
        public double OutletDistPos;
        public double OutletDistNeg;
    }

    public static class PipeGeometryBuilder
    {
        public static double NormalizeAngle(double angle)
        {
            double twoPi = Math.PI * 2.0;
            double r = angle % twoPi;
            return r < 0 ? r + twoPi : r;
        }

        /// <summary>
        /// يحسب زاوية البداية والنهاية للقوس الأقصر (عكس عقارب الساعة في أوتوكاد) بدقة لكل الزوايا
        /// </summary>
        public static void ComputeShortArcAngles(Point3d center, Point3d pA, Point3d pB, out double startAng, out double endAng)
        {
            Vector3d v1 = pA - center;
            Vector3d v2 = pB - center;
            double a1 = NormalizeAngle(Math.Atan2(v1.Y, v1.X));
            double a2 = NormalizeAngle(Math.Atan2(v2.Y, v2.X));
            double cross = (v1.X * v2.Y) - (v1.Y * v2.X);

            if (cross >= 0.0)
            {
                startAng = a1;
                endAng = a2;
            }
            else
            {
                startAng = a2;
                endAng = a1;
            }
        }

        public static PipeTeeMetrics ComputeTeeMetrics(double mainOd, double branchOd)
        {
            double uScale = mainOd < 2.0 ? 0.001 : (mainOd < 12.0 ? 0.1 : 1.0);
            double mh = mainOd / 2.0;
            double bh = branchOd / 2.0;
            double fr = Math.Min(Math.Min(bh * 0.45, mh * 0.45), 26.0 * uScale);
            fr = Math.Max(fr, 6.0 * uScale);

            double bodyHalf = bh + fr + Math.Max(mainOd * 0.22, 22.0 * uScale);
            double stubLen = fr + Math.Max(branchOd * 0.48, 32.0 * uScale);

            return new PipeTeeMetrics
            {
                MainHalf = mh,
                BranchHalf = bh,
                FilletRadius = fr,
                BodyHalfLen = bodyHalf,
                BranchStubLen = stubLen,
                BranchOutletDist = mh + stubLen
            };
        }

        /// <summary>
        /// يرسم وصلة كوبلنج جروفد / فلانشة حقيقية (مربع الكوبلنج + خط الفاصل) عند أي زاوية
        /// </summary>
        public static void AddCouplingHub(
            List<Entity> ents,
            Point3d centerPt,
            Vector3d axisDir,
            double od,
            string layer,
            bool isDoubleLine,
            bool isPreview,
            short previewColor)
        {
            Vector3d dir = axisDir.GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);

            double uScale = od < 2.0 ? 0.001 : (od < 12.0 ? 0.1 : 1.0);
            if (!isDoubleLine)
            {
                double tick = Math.Max(od * 0.42, 28.0 * uScale);
                ents.Add(MakeLine(centerPt - perp * tick, centerPt + perp * tick, layer, isPreview, previewColor));
                return;
            }

            double halfCross = (od / 2.0) + Math.Max(od * 0.14, 9.0 * uScale);
            double halfAxial = Math.Max(od * 0.08, 7.0 * uScale);

            Point3d p1 = centerPt - dir * halfAxial + perp * halfCross;
            Point3d p2 = centerPt + dir * halfAxial + perp * halfCross;
            Point3d p3 = centerPt + dir * halfAxial - perp * halfCross;
            Point3d p4 = centerPt - dir * halfAxial - perp * halfCross;

            ents.Add(MakeLine(p1, p2, layer, isPreview, previewColor));
            ents.Add(MakeLine(p2, p3, layer, isPreview, previewColor));
            ents.Add(MakeLine(p3, p4, layer, isPreview, previewColor));
            ents.Add(MakeLine(p4, p1, layer, isPreview, previewColor));
            // خط الفاصل الأوسط للكوبلنج
            ents.Add(MakeLine(centerPt + perp * halfCross, centerPt - perp * halfCross, layer, isPreview, previewColor));
        }

        /// <summary>
        /// يرسم مشترك 90° هندسي دقيق (بأقواس تدرج ناعمة + فتح جدار الماسورة + 3 كوبلنج جروفد)
        /// </summary>
        public static PipeTeeMetrics BuildPipeTee90(
            List<Entity> ents,
            Point3d axisPt,
            Vector3d mainDir,
            Vector3d branchDir,
            double mainOd,
            double branchOd,
            string pipeLayer,
            bool isDoubleLine,
            bool isPreview,
            short previewColor)
        {
            Vector3d mDir = mainDir.GetNormal();
            Vector3d bDir = branchDir.GetNormal();
            PipeTeeMetrics m = ComputeTeeMetrics(mainOd, branchOd);

            Point3d mainStart = axisPt - mDir * m.BodyHalfLen;
            Point3d mainEnd = axisPt + mDir * m.BodyHalfLen;
            Point3d branchOutlet = axisPt + bDir * m.BranchOutletDist;

            if (isDoubleLine)
            {
                // 1. الجدار المقابل المتصل من بداية المشترك لنهايته
                Point3d opp1 = mainStart - bDir * m.MainHalf;
                Point3d opp2 = mainEnd - bDir * m.MainHalf;
                ents.Add(MakeLine(opp1, opp2, pipeLayer, isPreview, previewColor));

                // 2. الجدار القريب مقسوم بدقة لفتح مخرج الفرعة مع ترك مسافة لقوسي الـ Fillet
                Point3d nw1a = mainStart + bDir * m.MainHalf;
                Point3d nw1b = axisPt - mDir * (m.BranchHalf + m.FilletRadius) + bDir * m.MainHalf;
                Point3d nw2a = axisPt + mDir * (m.BranchHalf + m.FilletRadius) + bDir * m.MainHalf;
                Point3d nw2b = mainEnd + bDir * m.MainHalf;

                ents.Add(MakeLine(nw1a, nw1b, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(nw2a, nw2b, pipeLayer, isPreview, previewColor));

                // 3. قوسا الانتقال الناعمين (Throat Fillets) + جدران رقبة المخرج
                Point3d br1a = axisPt - mDir * m.BranchHalf + bDir * (m.MainHalf + m.FilletRadius);
                Point3d br1b = branchOutlet - mDir * m.BranchHalf;
                Point3d c1 = axisPt - mDir * (m.BranchHalf + m.FilletRadius) + bDir * (m.MainHalf + m.FilletRadius);
                ComputeShortArcAngles(c1, nw1b, br1a, out double s1, out double e1);
                ents.Add(MakeArc(c1, m.FilletRadius, s1, e1, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(br1a, br1b, pipeLayer, isPreview, previewColor));

                Point3d br2a = axisPt + mDir * m.BranchHalf + bDir * (m.MainHalf + m.FilletRadius);
                Point3d br2b = branchOutlet + mDir * m.BranchHalf;
                Point3d c2 = axisPt + mDir * (m.BranchHalf + m.FilletRadius) + bDir * (m.MainHalf + m.FilletRadius);
                ComputeShortArcAngles(c2, nw2a, br2a, out double s2, out double e2);
                ents.Add(MakeArc(c2, m.FilletRadius, s2, e2, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(br2a, br2b, pipeLayer, isPreview, previewColor));

                // 4. ثلاث وصلات كوبلنج/فلانشات على أطراف المشترك الثلاثة
                AddCouplingHub(ents, mainStart, mDir, mainOd, pipeLayer, true, isPreview, previewColor);
                AddCouplingHub(ents, mainEnd, mDir, mainOd, pipeLayer, true, isPreview, previewColor);
                AddCouplingHub(ents, branchOutlet, bDir, branchOd, pipeLayer, true, isPreview, previewColor);

                // 5. خطوط السنتر داخل جسم المشترك
                ents.Add(MakeLine(mainStart, mainEnd, PipeCatalog.PipeCenterLayer, isPreview, 8));
                ents.Add(MakeLine(axisPt, branchOutlet, PipeCatalog.PipeCenterLayer, isPreview, 8));
            }
            else
            {
                ents.Add(MakeLine(mainStart, mainEnd, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(axisPt, branchOutlet, pipeLayer, isPreview, previewColor));
                AddCouplingHub(ents, mainStart, mDir, mainOd, pipeLayer, false, isPreview, previewColor);
                AddCouplingHub(ents, mainEnd, mDir, mainOd, pipeLayer, false, isPreview, previewColor);
                AddCouplingHub(ents, branchOutlet, bDir, branchOd, pipeLayer, false, isPreview, previewColor);
            }

            return m;
        }

        /// <summary>
        /// يرسم كوعاً هندسياً مقوساً بزاوية حرة مع وصلتي الكوبلنج على الطرفين
        /// </summary>
        public static void BuildPipeElbow(
            List<Entity> ents,
            Vector3d dir1,
            Vector3d dir2,
            Point3d t1,
            Point3d t2,
            double od,
            double rc,
            PipeMaterial mat,
            string pipeLayer,
            bool isDoubleLine,
            bool isPreview,
            short previewColor)
        {
            double cross = (dir1.X * dir2.Y) - (dir1.Y * dir2.X);
            Vector3d inward = cross > 0
                ? new Vector3d(-dir1.Y, dir1.X, 0.0).GetNormal()
                : new Vector3d(dir1.Y, -dir1.X, 0.0).GetNormal();

            Point3d center = t1 + (inward * rc);
            Vector3d v1 = t1 - center;
            Vector3d v2 = t2 - center;
            double phi1 = NormalizeAngle(Math.Atan2(v1.Y, v1.X));
            double phi2 = NormalizeAngle(Math.Atan2(v2.Y, v2.X));

            double startAng = cross > 0 ? phi1 : phi2;
            double endAng = cross > 0 ? phi2 : phi1;

            if (isDoubleLine)
            {
                if (rc >= od * 0.56)
                {
                    double rIn = Math.Max(3.0, rc - (od / 2.0));
                    double rOut = rc + (od / 2.0);

                    ents.Add(MakeArc(center, rIn, startAng, endAng, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeArc(center, rOut, startAng, endAng, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeArc(center, rc, startAng, endAng, PipeCatalog.PipeCenterLayer, isPreview, 8));
                }
                else
                {
                    // كوع مشطوف نظيف عند المسافات الضيقة جداً بدلاً من قوس داخلي مشوّه أو مقلوب!
                    Vector3d u1 = dir1.GetNormal();
                    Vector3d u2 = dir2.GetNormal();
                    Vector3d p1n = DuctGeometryBuilder.Perp2D(u1);
                    Vector3d p2n = DuctGeometryBuilder.Perp2D(u2);
                    double hw = od * 0.5;
                    Point3d corner = IntersectLines2D(t1, u1, t2, u2, (t1 + (t2 - t1) * 0.5));
                    Point3d cL = IntersectLines2D(t1 + p1n * hw, u1, t2 + p2n * hw, u2, corner + p1n * hw);
                    Point3d cR = IntersectLines2D(t1 - p1n * hw, u1, t2 - p2n * hw, u2, corner - p1n * hw);
                    ents.Add(MakeLine(t1 + p1n * hw, cL, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeLine(cL, t2 + p2n * hw, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeLine(t1 - p1n * hw, cR, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeLine(cR, t2 - p2n * hw, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeLine(cL, cR, pipeLayer, isPreview, previewColor));
                    ents.Add(MakeLine(t1, corner, PipeCatalog.PipeCenterLayer, isPreview, 8));
                    ents.Add(MakeLine(corner, t2, PipeCatalog.PipeCenterLayer, isPreview, 8));
                }

                // كوبلنج جروفد/فلانشة حقيقي على مدخل ومخرج الكوع
                AddCouplingHub(ents, t1, dir1, od, pipeLayer, true, isPreview, previewColor);
                AddCouplingHub(ents, t2, dir2, od, pipeLayer, true, isPreview, previewColor);
            }
            else
            {
                ents.Add(MakeArc(center, rc, startAng, endAng, pipeLayer, isPreview, previewColor));
                AddCouplingHub(ents, t1, dir1, od, pipeLayer, false, isPreview, previewColor);
                AddCouplingHub(ents, t2, dir2, od, pipeLayer, false, isPreview, previewColor);
            }
        }

        /// <summary>
        /// يرسم مسلوباً متماثلاً (Concentric Reducer) مع وصلتي كوبلنج على الطرفين
        /// </summary>
        public static void BuildPipeReducer(
            List<Entity> ents,
            Point3d pStart,
            Point3d pEnd,
            Vector3d dir,
            double od1,
            double od2,
            string pipeLayer,
            bool isDoubleLine,
            bool isPreview,
            short previewColor)
        {
            Vector3d d = dir.GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(d);

            if (isDoubleLine)
            {
                double h1 = od1 / 2.0;
                double h2 = od2 / 2.0;

                Point3d sL = pStart + perp * h1;
                Point3d sR = pStart - perp * h1;
                Point3d eL = pEnd + perp * h2;
                Point3d eR = pEnd - perp * h2;

                ents.Add(MakeLine(sL, eL, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(sR, eR, pipeLayer, isPreview, previewColor));
                AddCouplingHub(ents, pStart, d, od1, pipeLayer, true, isPreview, previewColor);
                AddCouplingHub(ents, pEnd, d, od2, pipeLayer, true, isPreview, previewColor);
                ents.Add(MakeLine(pStart, pEnd, PipeCatalog.PipeCenterLayer, isPreview, 8));
            }
            else
            {
                double halfH = Math.Max(Math.Max(od1, od2) * 0.45, 35.0);
                ents.Add(MakeLine(pStart, pEnd, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(pStart + perp * halfH, pStart - perp * halfH, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(pStart + perp * halfH, pEnd, pipeLayer, isPreview, previewColor));
                ents.Add(MakeLine(pStart - perp * halfH, pEnd, pipeLayer, isPreview, previewColor));
            }
        }

        public static PipeStepGeometry BuildStep(
            Point3d cornerPt,
            Point3d targetPt,
            PipeMaterial mat,
            string subSystem,
            double newNomSize,
            double newOd,
            bool isDoubleLine,
            PipeSegmentData prevSeg,
            bool isPreview)
        {
            var result = new PipeStepGeometry();
            Vector3d rawVec = targetPt - cornerPt;
            double totalLen = rawVec.Length;
            if (totalLen < 1.0) return result;

            Vector3d dir2 = rawVec.GetNormal();
            Point3d currentStart = cornerPt;

            double activeOd = prevSeg != null ? prevSeg.OuterDiameter : newOd;
            double activeNom = prevSeg != null ? prevSeg.NominalSize : newNomSize;
            string pipeLayer = PipeCatalog.GetLayerName(mat, subSystem);
            short previewColor = PipeCatalog.GetPreviewColor(mat, subSystem);

            // 1. حساب الكوع التلقائي بمرونة ذكية (يتقلص نصف القطر تلقائياً في الأماكن الضيقة بدلاً من إلغاء الكوع)
            if (prevSeg != null)
            {
                Vector3d dir1 = prevSeg.Direction;
                double dot = Math.Max(-1.0, Math.Min(1.0, dir1.DotProduct(dir2)));
                double turnAngle = Math.Acos(dot);

                if (turnAngle > (2.0 * Math.PI / 180.0) && turnAngle < (165.0 * Math.PI / 180.0))
                {
                    double tanHalf = Math.Tan(turnAngle / 2.0);
                    double prevAvail = prevSeg.ActualStartPt.DistanceTo(cornerPt);
                    double maxTanAllowed = Math.Min(prevAvail, totalLen) - 8.0;

                    double desiredRc = Math.Max(activeOd * PipeCatalog.GetDefaultElbowFactor(mat), isDoubleLine ? activeOd * 0.85 : 80.0);
                    double minRc = isDoubleLine ? (activeOd * 0.65) : 35.0;
                    double maxRcBySpace = maxTanAllowed / Math.Max(0.05, tanHalf);

                    if (maxRcBySpace >= minRc)
                    {
                        double rc = Math.Min(desiredRc, maxRcBySpace);
                        double tanDist = rc * tanHalf;

                        Point3d t1 = cornerPt - (dir1 * tanDist);
                        Point3d t2 = cornerPt + (dir2 * tanDist);

                        result.HasElbow = true;
                        result.ElbowStartT1 = t1;
                        result.ElbowEndT2 = t2;

                        BuildPipeElbow(result.ElbowEntities, dir1, dir2, t1, t2, activeOd, rc, mat, pipeLayer, isDoubleLine, isPreview, 2);
                        currentStart = t2;
                    }
                }
            }

            // 2. حساب المسلوب التلقائي (Reducer) عند تغير القطر
            bool sizeChanged = prevSeg != null && Math.Abs(newNomSize - activeNom) > 0.5;
            double remLen = currentStart.DistanceTo(targetPt);

            if (sizeChanged)
            {
                double redLen = Math.Max(95.0, Math.Abs(newOd - activeOd) * 2.2);
                if (remLen >= redLen + 15.0)
                {
                    Point3d redEnd = currentStart + (dir2 * redLen);
                    result.HasReducer = true;
                    BuildPipeReducer(result.ReducerEntities, currentStart, redEnd, dir2, activeOd, newOd, pipeLayer, isDoubleLine, isPreview, 3);
                    currentStart = redEnd;
                }
            }

            // 3. بناء الماسورة المستقيمة
            if (currentStart.DistanceTo(targetPt) > 1.0)
            {
                result.StraightStartPt = currentStart;
                result.StraightEndPt = targetPt;

                if (isDoubleLine)
                {
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir2) * (newOd / 2.0);
                    result.StraightLeft = MakeLine(currentStart + perp, targetPt + perp, pipeLayer, isPreview, previewColor);
                    result.StraightRight = MakeLine(currentStart - perp, targetPt - perp, pipeLayer, isPreview, previewColor);
                    result.StraightCenter = MakeLine(currentStart, targetPt, PipeCatalog.PipeCenterLayer, isPreview, 8);
                }
                else
                {
                    result.StraightCenter = MakeLine(currentStart, targetPt, pipeLayer, isPreview, previewColor);
                }
            }

            return result;
        }

        public static MText CreatePipeTag(
            Point3d startPt,
            Point3d endPt,
            PipeMaterial mat,
            string subSystem,
            double nominalSize,
            double od,
            double elevation,
            double slopePercent,
            bool invertTagSide = false)
        {
            Vector3d dir = (endPt - startPt).GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
            Point3d midPt = startPt + ((endPt - startPt) * 0.5);

            double angle = Math.Atan2(dir.Y, dir.X);
            double textAngle = angle;

            if (textAngle > Math.PI / 2.0 || textAngle <= -Math.PI / 2.0)
            {
                textAngle += Math.PI;
                perp = -perp;
            }

            if (invertTagSide)
                perp = -perp;

            Point3d tagPos = midPt + (perp * (Math.Max(od / 2.0, 45.0) + 110.0));
            string sizeLabel = PipeCatalog.FormatSizeText(mat, nominalSize);
            string elvPrefix = (mat == PipeMaterial.PvcDrain || mat == PipeMaterial.Hdpe) ? "IL" : "CL";
            string elvSign = elevation >= 0 ? "+" : "";

            string line1 = mat == PipeMaterial.PvcDrain
                ? $"{PipeCatalog.GetMaterialPrefix(mat)} {sizeLabel} {subSystem} ({slopePercent:0.##}%)"
                : $"{subSystem} {PipeCatalog.GetMaterialPrefix(mat)} {sizeLabel}";
            string line2 = $"{elvPrefix} {elvSign}{elevation:0}";

            return new MText
            {
                Layer = PipeCatalog.PipeTagLayer,
                Location = tagPos,
                Rotation = textAngle,
                TextHeight = 90.0,
                Attachment = invertTagSide ? AttachmentPoint.TopCenter : AttachmentPoint.BottomCenter,
                Contents = $"{line1}\\P{line2}"
            };
        }

        /// <summary>
        /// دالة مساعدة لرسم قطعة ماسورة مستقيمة مباشرة داخل Transaction (تُستخدم في التوزيع التلقائي للرشاشات)
        /// </summary>
        public static void AppendStraightPipeSegment(
            Transaction tr,
            Database db,
            BlockTableRecord btr,
            Point3d p1,
            Point3d p2,
            PipeMaterial mat,
            string subSystem,
            double nomSize,
            double elevation,
            bool isDoubleLine,
            bool addTag,
            bool invertTagSide = false)
        {
            if (p1.DistanceTo(p2) < 5.0) return;

            double od = PipeCatalog.GetOuterDiameter(mat, nomSize);
            string pipeLayer = PipeCatalog.GetLayerName(mat, subSystem);
            Vector3d dir = (p2 - p1).GetNormal();

            Line leftLine = null;
            Line rightLine = null;
            Line centerLine;

            if (isDoubleLine)
            {
                Vector3d perp = DuctGeometryBuilder.Perp2D(dir) * (od / 2.0);
                leftLine = new Line(p1 + perp, p2 + perp) { Layer = pipeLayer };
                rightLine = new Line(p1 - perp, p2 - perp) { Layer = pipeLayer };
                centerLine = new Line(p1, p2) { Layer = PipeCatalog.PipeCenterLayer };

                btr.AppendEntity(leftLine);
                tr.AddNewlyCreatedDBObject(leftLine, true);
                btr.AppendEntity(rightLine);
                tr.AddNewlyCreatedDBObject(rightLine, true);
            }
            else
            {
                centerLine = new Line(p1, p2) { Layer = pipeLayer };
            }

            btr.AppendEntity(centerLine);
            tr.AddNewlyCreatedDBObject(centerLine, true);

            PipeXDataHelper.AttachPipeData(
                tr, db, centerLine, leftLine, rightLine,
                mat, subSystem, nomSize, od, elevation, 0.0, isDoubleLine, dir);

            if (addTag && p1.DistanceTo(p2) >= 750.0)
            {
                MText tag = CreatePipeTag(p1, p2, mat, subSystem, nomSize, od, elevation, 0.0, invertTagSide);
                btr.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);
            }
        }

        private static Point3d IntersectLines2D(Point3d p1, Vector3d d1, Point3d p2, Vector3d d2, Point3d fallback)
        {
            double det = d1.X * d2.Y - d1.Y * d2.X;
            if (Math.Abs(det) < 1e-6) return fallback;
            double rx = p2.X - p1.X, ry = p2.Y - p1.Y;
            double t = (rx * d2.Y - ry * d2.X) / det;
            return new Point3d(p1.X + d1.X * t, p1.Y + d1.Y * t, 0.0);
        }

        private static DbPolyline MakeBoldPolylineSeg(Point3d a, Point3d b, double width, string layer, short colorIdx)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(a.X, a.Y), 0.0, width, width);
            pl.AddVertexAt(1, new Point2d(b.X, b.Y), 0.0, width, width);
            pl.Layer = layer;
            if (colorIdx > 0) pl.ColorIndex = colorIdx;
            return pl;
        }

        private static DbPolyline MakeBoldArcPolyline(Point3d p1, Point3d p2, double bulge, double width, string layer, short colorIdx)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), bulge, width, width);
            pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0.0, width, width);
            pl.Layer = layer;
            if (colorIdx > 0) pl.ColorIndex = colorIdx;
            return pl;
        }

        private static void AddStyledSingleTick(List<Entity> ents, Point3d centerPt, Vector3d axisDir, double od, double lineW, string layer, short colorIdx)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(axisDir.GetNormal());
            double tickHalf = Math.Max(od * 0.42, lineW * 1.15);
            var ln = new Line(centerPt - perp * tickHalf, centerPt + perp * tickHalf) { Layer = layer };
            if (colorIdx > 0) ln.ColorIndex = colorIdx;
            ents.Add(ln);
        }

        public static PipeCrossMetrics ComputeCrossMetrics(double mainOd, double brOdPos, double brOdNeg)
        {
            PipeTeeMetrics mp = ComputeTeeMetrics(mainOd, brOdPos);
            PipeTeeMetrics mn = ComputeTeeMetrics(mainOd, brOdNeg);
            return new PipeCrossMetrics
            {
                MainHalf = mp.MainHalf,
                BranchHalfPos = mp.BranchHalf,
                BranchHalfNeg = mn.BranchHalf,
                FilletRadiusPos = mp.FilletRadius,
                FilletRadiusNeg = mn.FilletRadius,
                BodyHalfLen = Math.Max(mp.BodyHalfLen, mn.BodyHalfLen),
                OutletDistPos = mp.BranchOutletDist,
                OutletDistNeg = mn.BranchOutletDist
            };
        }

        /// <summary>
        /// مشترك 90° احترافي متطابق السماكة واللون في وضع Single-Line (MODON) ووضع Double-Line (BIM)!
        /// </summary>
        public static PipeTeeMetrics BuildPipeTee90Styled(
            List<Entity> ents,
            Point3d axisPt,
            Vector3d mainDir,
            Vector3d branchDir,
            double mainOd,
            double branchOd,
            string pipeLayer,
            bool isDoubleLine,
            double mainLineW,
            double branchLineW,
            short singleLineColor = 10)
        {
            if (isDoubleLine || mainLineW <= 0.1)
                return BuildPipeTee90(ents, axisPt, mainDir, branchDir, mainOd, branchOd, pipeLayer, isDoubleLine, false, 1);

            Vector3d mDir = mainDir.GetNormal();
            Vector3d bDir = branchDir.GetNormal();
            PipeTeeMetrics m = ComputeTeeMetrics(mainOd, branchOd);
            Point3d mainStart = axisPt - mDir * m.BodyHalfLen;
            Point3d mainEnd = axisPt + mDir * m.BodyHalfLen;
            Point3d branchOutlet = axisPt + bDir * m.BranchOutletDist;

            ents.Add(MakeBoldPolylineSeg(mainStart, mainEnd, mainLineW, pipeLayer, singleLineColor));
            ents.Add(MakeBoldPolylineSeg(axisPt, branchOutlet, branchLineW, pipeLayer, singleLineColor));
            AddStyledSingleTick(ents, mainStart, mDir, mainOd, mainLineW, pipeLayer, singleLineColor);
            AddStyledSingleTick(ents, mainEnd, mDir, mainOd, mainLineW, pipeLayer, singleLineColor);
            AddStyledSingleTick(ents, branchOutlet, bDir, branchOd, branchLineW, pipeLayer, singleLineColor);
            return m;
        }

        /// <summary>
        /// مشترك رباعي (4-Way Cross 90°) هندسي متماثل للفرعين المتقابلين على الخط الرئيسي (NFPA 13 Cross-Main)!
        /// </summary>
        public static PipeCrossMetrics BuildPipeCross90Styled(
            List<Entity> ents,
            Point3d axisPt,
            Vector3d mainDir,
            Vector3d posBranchDir,
            double mainOd,
            double brOdPos,
            double brOdNeg,
            string pipeLayer,
            bool isDoubleLine,
            double mainLineW,
            double brLineWPos,
            double brLineWNeg,
            short singleLineColor = 10)
        {
            Vector3d mDir = mainDir.GetNormal();
            Vector3d bPos = posBranchDir.GetNormal();
            Vector3d bNeg = -bPos;
            PipeCrossMetrics cm = ComputeCrossMetrics(mainOd, brOdPos, brOdNeg);

            Point3d mainStart = axisPt - mDir * cm.BodyHalfLen;
            Point3d mainEnd = axisPt + mDir * cm.BodyHalfLen;
            Point3d outPos = axisPt + bPos * cm.OutletDistPos;
            Point3d outNeg = axisPt + bNeg * cm.OutletDistNeg;

            if (!isDoubleLine)
            {
                if (mainLineW > 0.1)
                {
                    ents.Add(MakeBoldPolylineSeg(mainStart, mainEnd, mainLineW, pipeLayer, singleLineColor));
                    ents.Add(MakeBoldPolylineSeg(axisPt, outPos, brLineWPos, pipeLayer, singleLineColor));
                    ents.Add(MakeBoldPolylineSeg(axisPt, outNeg, brLineWNeg, pipeLayer, singleLineColor));
                    AddStyledSingleTick(ents, mainStart, mDir, mainOd, mainLineW, pipeLayer, singleLineColor);
                    AddStyledSingleTick(ents, mainEnd, mDir, mainOd, mainLineW, pipeLayer, singleLineColor);
                    AddStyledSingleTick(ents, outPos, bPos, brOdPos, brLineWPos, pipeLayer, singleLineColor);
                    AddStyledSingleTick(ents, outNeg, bNeg, brOdNeg, brLineWNeg, pipeLayer, singleLineColor);
                }
                else
                {
                    ents.Add(MakeLine(mainStart, mainEnd, pipeLayer, false, 1));
                    ents.Add(MakeLine(outNeg, outPos, pipeLayer, false, 1));
                    AddCouplingHub(ents, mainStart, mDir, mainOd, pipeLayer, false, false, 1);
                    AddCouplingHub(ents, mainEnd, mDir, mainOd, pipeLayer, false, false, 1);
                    AddCouplingHub(ents, outPos, bPos, brOdPos, pipeLayer, false, false, 1);
                    AddCouplingHub(ents, outNeg, bNeg, brOdNeg, pipeLayer, false, false, 1);
                }
                return cm;
            }

            // Double-Line 4-Way Cross: 4 أقواس انتقال ناعمة + 4 جدران فروع + 4 كوبلنج جروفد!
            void AddSideBranchWalls(Vector3d bDir, double bHalf, double fr, Point3d brOut)
            {
                Point3d nw1a = mainStart + bDir * cm.MainHalf;
                Point3d nw1b = axisPt - mDir * (bHalf + fr) + bDir * cm.MainHalf;
                Point3d nw2a = axisPt + mDir * (bHalf + fr) + bDir * cm.MainHalf;
                Point3d nw2b = mainEnd + bDir * cm.MainHalf;
                if (nw1a.DistanceTo(nw1b) > 0.5) ents.Add(MakeLine(nw1a, nw1b, pipeLayer, false, 1));
                if (nw2a.DistanceTo(nw2b) > 0.5) ents.Add(MakeLine(nw2a, nw2b, pipeLayer, false, 1));

                Point3d br1a = axisPt - mDir * bHalf + bDir * (cm.MainHalf + fr);
                Point3d br1b = brOut - mDir * bHalf;
                Point3d c1 = axisPt - mDir * (bHalf + fr) + bDir * (cm.MainHalf + fr);
                ComputeShortArcAngles(c1, nw1b, br1a, out double s1, out double e1);
                ents.Add(MakeArc(c1, fr, s1, e1, pipeLayer, false, 1));
                ents.Add(MakeLine(br1a, br1b, pipeLayer, false, 1));

                Point3d br2a = axisPt + mDir * bHalf + bDir * (cm.MainHalf + fr);
                Point3d br2b = brOut + mDir * bHalf;
                Point3d c2 = axisPt + mDir * (bHalf + fr) + bDir * (cm.MainHalf + fr);
                ComputeShortArcAngles(c2, nw2a, br2a, out double s2, out double e2);
                ents.Add(MakeArc(c2, fr, s2, e2, pipeLayer, false, 1));
                ents.Add(MakeLine(br2a, br2b, pipeLayer, false, 1));
            }

            AddSideBranchWalls(bPos, cm.BranchHalfPos, cm.FilletRadiusPos, outPos);
            AddSideBranchWalls(bNeg, cm.BranchHalfNeg, cm.FilletRadiusNeg, outNeg);

            AddCouplingHub(ents, mainStart, mDir, mainOd, pipeLayer, true, false, 1);
            AddCouplingHub(ents, mainEnd, mDir, mainOd, pipeLayer, true, false, 1);
            AddCouplingHub(ents, outPos, bPos, brOdPos, pipeLayer, true, false, 1);
            AddCouplingHub(ents, outNeg, bNeg, brOdNeg, pipeLayer, true, false, 1);

            ents.Add(MakeLine(mainStart, mainEnd, PipeCatalog.PipeCenterLayer, false, 8));
            ents.Add(MakeLine(outNeg, outPos, PipeCatalog.PipeCenterLayer, false, 8));
            return cm;
        }

        /// <summary>
        /// كوع مقوس متطابق السماكة واللون في Single-Line (Polyline Arc بـ Bulge حقيقي) وDouble-Line!
        /// </summary>
        public static void BuildPipeElbowStyled(
            List<Entity> ents,
            Vector3d dir1,
            Vector3d dir2,
            Point3d t1,
            Point3d t2,
            double od,
            double rc,
            PipeMaterial mat,
            string pipeLayer,
            bool isDoubleLine,
            double lineW,
            short singleLineColor = 10)
        {
            if (isDoubleLine || lineW <= 0.1)
            {
                BuildPipeElbow(ents, dir1, dir2, t1, t2, od, rc, mat, pipeLayer, isDoubleLine, false, 1);
                return;
            }

            Vector3d u1 = dir1.GetNormal();
            Vector3d u2 = dir2.GetNormal();
            double cross = (u1.X * u2.Y) - (u1.Y * u2.X);
            double dot = Math.Max(-1.0, Math.Min(1.0, u1.DotProduct(u2)));
            double sweep = Math.Acos(dot);
            if (sweep < 0.03)
            {
                ents.Add(MakeBoldPolylineSeg(t1, t2, lineW, pipeLayer, singleLineColor));
                return;
            }

            double bulge = Math.Tan(sweep * 0.25) * (cross >= 0.0 ? 1.0 : -1.0);
            ents.Add(MakeBoldArcPolyline(t1, t2, bulge, lineW, pipeLayer, singleLineColor));
            AddStyledSingleTick(ents, t1, u1, od, lineW, pipeLayer, singleLineColor);
            AddStyledSingleTick(ents, t2, u2, od, lineW, pipeLayer, singleLineColor);
        }

        /// <summary>
        /// مسلوب متماثل (Concentric Reducer) متطابق السماكة واللون في Single-Line (MODON) وDouble-Line!
        /// </summary>
        public static void BuildPipeReducerStyled(
            List<Entity> ents,
            Point3d pStart,
            Point3d pEnd,
            Vector3d dir,
            double od1,
            double od2,
            string pipeLayer,
            bool isDoubleLine,
            double lineW1,
            double lineW2,
            short singleLineColor = 10)
        {
            if (isDoubleLine || lineW1 <= 0.1)
            {
                BuildPipeReducer(ents, pStart, pEnd, dir, od1, od2, pipeLayer, isDoubleLine, false, 1);
                return;
            }

            Vector3d d = dir.GetNormal();
            Vector3d perp = DuctGeometryBuilder.Perp2D(d);
            double halfH = Math.Max(Math.Max(od1, od2) * 0.52, Math.Max(lineW1, lineW2) * 1.45);
            double narrowH = Math.Max(lineW2 * 0.55, halfH * 0.35);

            // رمز مسلوب واضح ونظيف (شبه منحرف من القطر الأكبر للأصغر + خط مركزي عريض + علامتا وصل)
            Point3d sL = pStart + perp * halfH, sR = pStart - perp * halfH;
            Point3d eL = pEnd + perp * narrowH, eR = pEnd - perp * narrowH;
            var poly = new DbPolyline(4);
            poly.AddVertexAt(0, new Point2d(sL.X, sL.Y), 0.0, lineW2 * 0.45, lineW2 * 0.45);
            poly.AddVertexAt(1, new Point2d(eL.X, eL.Y), 0.0, lineW2 * 0.45, lineW2 * 0.45);
            poly.AddVertexAt(2, new Point2d(eR.X, eR.Y), 0.0, lineW2 * 0.45, lineW2 * 0.45);
            poly.AddVertexAt(3, new Point2d(sR.X, sR.Y), 0.0, lineW2 * 0.45, lineW2 * 0.45);
            poly.Closed = true;
            poly.Layer = pipeLayer;
            if (singleLineColor > 0) poly.ColorIndex = singleLineColor;
            ents.Add(poly);

            ents.Add(MakeBoldPolylineSeg(pStart, pEnd, (lineW1 + lineW2) * 0.5, pipeLayer, singleLineColor));
            AddStyledSingleTick(ents, pStart, d, od1, lineW1, pipeLayer, singleLineColor);
            AddStyledSingleTick(ents, pEnd, d, od2, lineW2, pipeLayer, singleLineColor);
        }

        public static Line MakeLine(Point3d p1, Point3d p2, string layer, bool isPreview, short previewColor)
        {
            var l = new Line(p1, p2);
            if (isPreview) l.ColorIndex = previewColor;
            else l.Layer = layer;
            return l;
        }

        public static Arc MakeArc(Point3d c, double r, double sAng, double eAng, string layer, bool isPreview, short previewColor)
        {
            var a = new Arc(c, r, sAng, eAng);
            if (isPreview) a.ColorIndex = previewColor;
            else a.Layer = layer;
            return a;
        }
    }

    public class PipeSegmentJig : DrawJig
    {
        private readonly Point3d _startPt;
        private readonly PipeMaterial _mat;
        private readonly string _subSystem;
        private readonly double _nomSize;
        private readonly double _od;
        private readonly double _slope;
        private readonly bool _isDoubleLine;
        private readonly PipeSegmentData _prevSeg;
        private Point3d _currentPt;

        public Point3d CurrentPoint => _currentPt;

        public PipeSegmentJig(
            Point3d startPt,
            PipeMaterial mat,
            string subSystem,
            double nomSize,
            double od,
            double slope,
            bool isDoubleLine,
            PipeSegmentData prevSeg)
        {
            _startPt = startPt;
            _currentPt = startPt;
            _mat = mat;
            _subSystem = subSystem;
            _nomSize = nomSize;
            _od = od;
            _slope = slope;
            _isDoubleLine = isDoubleLine;
            _prevSeg = prevSeg;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string modeLabel = _isDoubleLine ? "2-Line" : "1-Line";
            string sizeStr = PipeCatalog.FormatSizeText(_mat, _nomSize);
            string slopeInfo = _mat == PipeMaterial.PvcDrain ? $" | Slope={_slope:0.##}%" : "";

            var opts = new JigPromptPointOptions(
                $"\nPick next pipe point [{_subSystem} {sizeStr} | {modeLabel}{slopeInfo}] or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;
            opts.BasePoint = _startPt;
            opts.UseBasePoint = true;

            opts.Keywords.Add("Size");
            opts.Keywords.Add("Level");
            opts.Keywords.Add("Sub");
            opts.Keywords.Add("Mode");
            if (_mat == PipeMaterial.PvcDrain)
                opts.Keywords.Add("Slope");

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d pt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            if (pt.DistanceTo(_currentPt) < 1e-3) return SamplerStatus.NoChange;

            _currentPt = pt;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            if (_currentPt.DistanceTo(_startPt) < 1.0) return true;

            PipeStepGeometry preview = PipeGeometryBuilder.BuildStep(
                _startPt, _currentPt, _mat, _subSystem, _nomSize, _od, _isDoubleLine, _prevSeg, isPreview: true);

            try
            {
                foreach (Entity e in preview.GetAllEntities())
                    draw.Geometry.Draw(e);
            }
            finally
            {
                preview.DisposeAll();
            }

            return true;
        }
    }

    public class PipeRoutingCommand
    {
        private static readonly Dictionary<PipeMaterial, (string Sub, double Size, double Elv, double Slope, bool Dbl)> State =
            new Dictionary<PipeMaterial, (string, double, double, double, bool)>
            {
                { PipeMaterial.SteelFire,      ("FF",      100.0,  3100.0, 0.0, true) },
                { PipeMaterial.PvcDrain,       ("WP",      110.0,  2800.0, 1.5, true) },
                { PipeMaterial.PprWater,       ("CW",       32.0,  2950.0, 0.0, true) },
                { PipeMaterial.Hdpe,           ("HDPE-FF", 160.0, -1200.0, 0.0, true) },
                { PipeMaterial.GasSuppression, ("CO2",      50.0,  3100.0, 0.0, true) }
            };

        [CommandMethod("DRAW_PIPE_FIRE")]
        public void DrawSteelFirePipe()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            var st = State[PipeMaterial.SteelFire];
            st.Sub = "FF";
            State[PipeMaterial.SteelFire] = st;
            StartPipeCommand(PipeMaterial.SteelFire);
        }

        [CommandMethod("DRAW_PIPE_STEEL")]
        public void DrawChilledSteelPipe()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            var st = State[PipeMaterial.SteelFire];
            if (st.Sub == "FF") st.Sub = "CHWS";
            State[PipeMaterial.SteelFire] = st;
            StartPipeCommand(PipeMaterial.SteelFire);
        }

        [CommandMethod("DRAW_PIPE_PVC")]
        public void DrawPvcDrainPipe() { if (!LicenseGuard.EnsureAuthorized()) return; StartPipeCommand(PipeMaterial.PvcDrain); }

        [CommandMethod("DRAW_PIPE_PPR")]
        public void DrawPprWaterPipe() { if (!LicenseGuard.EnsureAuthorized()) return; StartPipeCommand(PipeMaterial.PprWater); }

        [CommandMethod("DRAW_PIPE_HDPE")]
        public void DrawHdpePipe() { if (!LicenseGuard.EnsureAuthorized()) return; StartPipeCommand(PipeMaterial.Hdpe); }

        [CommandMethod("DRAW_PIPE_GAS")]
        public void DrawGasSuppressionPipe() { if (!LicenseGuard.EnsureAuthorized()) return; StartPipeCommand(PipeMaterial.GasSuppression); }

        private void StartPipeCommand(PipeMaterial mat)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeCatalog.EnsurePipeLayersExist(db);
            var st = State[mat];

            PromptPointResult startRes = ed.GetPoint(
                $"\nPick {PipeCatalog.GetMaterialPrefix(mat)} Start Point ({st.Sub} {PipeCatalog.FormatSizeText(mat, st.Size)}, Elv {st.Elv:0}): ");
            if (startRes.Status != PromptStatus.OK) return;

            Point3d startPt = new Point3d(startRes.Value.X, startRes.Value.Y, 0.0);
            RunPipeLoop(doc, mat, startPt, prevSeg: null);
        }

        public void ContinueRoutingFrom(Document doc, PipeSegmentData initialSeg)
        {
            State[initialSeg.Material] = (
                initialSeg.SubSystem,
                initialSeg.NominalSize,
                initialSeg.Elevation,
                initialSeg.SlopePercent,
                initialSeg.IsDoubleLine);

            RunPipeLoop(doc, initialSeg.Material, initialSeg.EndPt, initialSeg);
        }

        private void RunPipeLoop(Document doc, PipeMaterial mat, Point3d currentStart, PipeSegmentData prevSeg)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;

            while (true)
            {
                var st = State[mat];
                double od = PipeCatalog.GetOuterDiameter(mat, st.Size);

                var jig = new PipeSegmentJig(currentStart, mat, st.Sub, st.Size, od, st.Slope, st.Dbl, prevSeg);
                PromptResult dragRes = ed.Drag(jig);

                if (dragRes.Status == PromptStatus.Keyword)
                {
                    switch (dragRes.StringResult)
                    {
                        case "Size":
                            string hint = (mat == PipeMaterial.SteelFire || mat == PipeMaterial.GasSuppression)
                                ? "DN: 25,32,40,50,65,80,100,150,200"
                                : mat == PipeMaterial.PvcDrain ? "mm: 50,75,110,160,200,250"
                                : mat == PipeMaterial.PprWater ? "mm: 20,25,32,40,50,63,75,90,110"
                                : "mm: 63,90,110,160,200,250,315";
                            st.Size = DuctRoutingCommand.PromptDoubleValue(ed, $"\nEnter Pipe Size ({hint})", st.Size, true);
                            break;
                        case "Level":
                            st.Elv = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Pipe Elevation (mm)", st.Elv, false);
                            break;
                        case "Slope":
                            st.Slope = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Pipe Slope (%)", st.Slope, false);
                            break;
                        case "Mode":
                            st.Dbl = !st.Dbl;
                            ed.WriteMessage($"\nPipe drawing mode: {(st.Dbl ? "Double-Line (True OD)" : "Single-Line (Schematic)")}");
                            break;
                        case "Sub":
                            string[] subs = PipeCatalog.GetSubSystems(mat);
                            int idx = Array.IndexOf(subs, st.Sub);
                            st.Sub = subs[(idx + 1) % subs.Length];
                            ed.WriteMessage($"\nSwitched sub-system to: {st.Sub}");
                            break;
                    }
                    State[mat] = st;
                    continue;
                }

                if (dragRes.Status != PromptStatus.OK) break;

                Point3d nextPt = jig.CurrentPoint;
                if (nextPt.DistanceTo(currentStart) < 5.0) continue;

                prevSeg = CommitPipeStep(db, mat, st.Sub, st.Size, od, st.Elv, st.Slope, st.Dbl, currentStart, nextPt, prevSeg);
                currentStart = nextPt;
            }
        }

        private PipeSegmentData CommitPipeStep(
            Database db,
            PipeMaterial mat,
            string subSystem,
            double nomSize,
            double od,
            double elevation,
            double slope,
            bool isDoubleLine,
            Point3d startPt,
            Point3d endPt,
            PipeSegmentData prevSeg)
        {
            PipeStepGeometry geom = PipeGeometryBuilder.BuildStep(
                startPt, endPt, mat, subSystem, nomSize, od, isDoubleLine, prevSeg, isPreview: false);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                if (geom.HasElbow && prevSeg != null)
                    TrimPreviousPipeSegment(tr, prevSeg, geom.ElbowStartT1);

                foreach (Entity e in geom.ElbowEntities)
                {
                    btr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                foreach (Entity e in geom.ReducerEntities)
                {
                    btr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }

                PipeSegmentData newSeg = prevSeg;
                if (geom.StraightCenter != null)
                {
                    if (geom.StraightLeft != null)
                    {
                        btr.AppendEntity(geom.StraightLeft);
                        tr.AddNewlyCreatedDBObject(geom.StraightLeft, true);
                    }
                    if (geom.StraightRight != null)
                    {
                        btr.AppendEntity(geom.StraightRight);
                        tr.AddNewlyCreatedDBObject(geom.StraightRight, true);
                    }
                    btr.AppendEntity(geom.StraightCenter);
                    tr.AddNewlyCreatedDBObject(geom.StraightCenter, true);

                    Vector3d flowDir = (endPt - startPt).GetNormal();
                    PipeXDataHelper.AttachPipeData(
                        tr, db,
                        geom.StraightCenter,
                        geom.StraightLeft,
                        geom.StraightRight,
                        mat, subSystem, nomSize, od, elevation, slope, isDoubleLine, flowDir);

                    MText tag = PipeGeometryBuilder.CreatePipeTag(
                        geom.StraightStartPt, geom.StraightEndPt, mat, subSystem, nomSize, od, elevation, slope);
                    btr.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);

                    newSeg = new PipeSegmentData
                    {
                        ActualStartPt = geom.StraightStartPt,
                        EndPt = geom.StraightEndPt,
                        Direction = flowDir,
                        Material = mat,
                        SubSystem = subSystem,
                        NominalSize = nomSize,
                        OuterDiameter = od,
                        Elevation = elevation,
                        SlopePercent = slope,
                        IsDoubleLine = isDoubleLine,
                        LeftLineId = geom.StraightLeft != null ? geom.StraightLeft.ObjectId : ObjectId.Null,
                        RightLineId = geom.StraightRight != null ? geom.StraightRight.ObjectId : ObjectId.Null,
                        CenterLineId = geom.StraightCenter.ObjectId,
                        TagId = tag.ObjectId
                    };
                }

                tr.Commit();
                return newSeg;
            }
        }

        private void TrimPreviousPipeSegment(Transaction tr, PipeSegmentData prev, Point3d newEndT1)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(prev.Direction) * (prev.OuterDiameter / 2.0);

            if (!prev.LeftLineId.IsNull && tr.GetObject(prev.LeftLineId, OpenMode.ForWrite) is Line lLine)
                lLine.EndPoint = newEndT1 + perp;

            if (!prev.RightLineId.IsNull && tr.GetObject(prev.RightLineId, OpenMode.ForWrite) is Line rLine)
                rLine.EndPoint = newEndT1 - perp;

            if (!prev.CenterLineId.IsNull && tr.GetObject(prev.CenterLineId, OpenMode.ForWrite) is Line cLine)
                cLine.EndPoint = newEndT1;

            if (!prev.TagId.IsNull && tr.GetObject(prev.TagId, OpenMode.ForWrite) is MText oldTag)
            {
                Point3d midPt = prev.ActualStartPt + ((newEndT1 - prev.ActualStartPt) * 0.5);
                Vector3d perpDir = DuctGeometryBuilder.Perp2D(prev.Direction);
                double angle = Math.Atan2(prev.Direction.Y, prev.Direction.X);
                if (angle > Math.PI / 2.0 || angle <= -Math.PI / 2.0)
                    perpDir = -perpDir;

                oldTag.Location = midPt + (perpDir * (Math.Max(prev.OuterDiameter / 2.0, 45.0) + 110.0));
            }
        }
    }
}
