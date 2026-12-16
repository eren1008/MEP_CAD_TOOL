using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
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
    public enum SideGrilleType
    {
        SAG, // Supply Air Grille
        LSG, // Low Supply Grille (جريلة سبلاي منخفضة — ليفل منخفض)
        RAG, // Return Air Grille
        EAG, // Exhaust Air Grille
        SMG  // Smoke Extract Grille
    }

    public enum CeilingDiffuserType
    {
        SCD, // 4-Way Supply Ceiling Diffuser
        RCD, // Return Ceiling Grille
        ECD  // Exhaust Ceiling Diffuser
    }

    public enum SmokeFanType
    {
        SEF,   // Smoke Extract Box Fan
        AXIAL, // Inline Axial Smoke Fan
        JET    // Parking Jet Fan
    }

    public enum AirUnitType
    {
        AHU,  // Air Handling Unit
        FAHU, // Fresh Air Handling Unit
        FCU   // Fan Coil Unit
    }

    /// <summary>
    /// حفظ بيانات الجريلات والمعدات داخل XData لتسهيل حصر الكميات (BOQ) لاحقاً
    /// </summary>
    public static class TerminalEquipXDataHelper
    {
        public const string TerminalAppName = "HVAC_TERM_APP";
        public const string EquipmentAppName = "HVAC_EQ_APP";

        public static void AttachTerminalData(
            Transaction tr,
            Database db,
            BlockReference blkRef,
            string category,
            string typeCode,
            double width,
            double height,
            double cfm,
            double bop)
        {
            EnsureRegApp(tr, db, TerminalAppName);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, TerminalAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, category),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, typeCode),
                new TypedValue((int)DxfCode.ExtendedDataReal, width),
                new TypedValue((int)DxfCode.ExtendedDataReal, height),
                new TypedValue((int)DxfCode.ExtendedDataReal, cfm),
                new TypedValue((int)DxfCode.ExtendedDataReal, bop)))
            {
                blkRef.XData = rb;
            }
        }

        public static void AttachEquipmentData(
            Transaction tr,
            Database db,
            BlockReference blkRef,
            string typeCode,
            string tagCode,
            double length,
            double width,
            double cfm)
        {
            EnsureRegApp(tr, db, EquipmentAppName);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, EquipmentAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, typeCode),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, tagCode),
                new TypedValue((int)DxfCode.ExtendedDataReal, length),
                new TypedValue((int)DxfCode.ExtendedDataReal, width),
                new TypedValue((int)DxfCode.ExtendedDataReal, cfm)))
            {
                blkRef.XData = rb;
            }
        }

        private static void EnsureRegApp(Transaction tr, Database db, string appName)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(appName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = appName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }
    }

    /// <summary>
    /// إنشاء الطبقات والأشكال الهندسية القياسية للجريلات ومكن سحب الدخان والـ AHU
    /// </summary>
    public static class TerminalsAndEquipBuilder
    {
        public const string GrilleLayer = "M-DUCT-GRILLE";
        public const string SmokeEquipLayer = "M-SMOKE-EQ";
        public const string HvacEquipLayer = "M-HVAC-EQ";

        public static void EnsureLayersExist(Database db)
        {
            DuctRoutingCommand.EnsureDuctLayersExist(db);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, GrilleLayer, 2);     // Yellow
                CreateLayer(tr, lt, SmokeEquipLayer, 1); // Red
                CreateLayer(tr, lt, HvacEquipLayer, 6);  // Magenta
                tr.Commit();
            }
        }

        private static void CreateLayer(Transaction tr, LayerTable lt, string name, short colorIdx)
        {
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        // =====================================================================
        // 1. الجريلات الجانبية (Sidewall Grille) - تثبت على جدار الصاج في اتجاه +Y
        // =====================================================================
        public static List<Entity> BuildSideGrilleLocal(SideGrilleType type, double width, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = type == SideGrilleType.SMG ? (short)1 : (type == SideGrilleType.LSG ? (short)4 : (short)2);

            double halfW = width / 2.0;
            double collarDepth = type == SideGrilleType.LSG ? 105.0 : 80.0;
            double flangeExt = 32.0;

            // عنق الجريل الخارج من جدار الصاج
            ents.Add(MakeLine(-halfW, 0, -halfW, collarDepth, isPreview, color));
            ents.Add(MakeLine(halfW, 0, halfW, collarDepth, isPreview, color));
            if (type == SideGrilleType.LSG)
            {
                // خط ربط خلفي + ريش مزدوجة لتمييز جريلة السبلاي المنخفضة (Low Supply Grille)
                ents.Add(MakeLine(-halfW, 0, halfW, 0, isPreview, color));
                ents.Add(MakeLine(-halfW, collarDepth - 44.0, halfW, collarDepth - 44.0, isPreview, color));
            }

            // واجهة الجريل السميكة (Grille Face)
            ents.Add(MakeThickLine(-halfW - flangeExt, collarDepth, halfW + flangeExt, collarDepth, 18.0, isPreview, color));

            // خط ريش الجريل الداخلي
            ents.Add(MakeLine(-halfW, collarDepth - 22.0, halfW, collarDepth - 22.0, isPreview, color));

            // أسهم اتجاه دفع أو سحب الهواء (3 أسهم موزعة على عرض الجريل)
            bool isSupply = (type == SideGrilleType.SAG || type == SideGrilleType.LSG);
            double arrowStartY = collarDepth + 40.0;
            double arrowLen = 130.0;
            double[] xPositions = { -width * 0.28, 0.0, width * 0.28 };

            foreach (double x in xPositions)
            {
                if (isSupply)
                    AddArrow(ents, x, arrowStartY, x, arrowStartY + arrowLen, 32.0, isPreview, color);
                else
                    AddArrow(ents, x, arrowStartY + arrowLen, x, arrowStartY, 32.0, isPreview, color);
            }

            return ents;
        }

        // =====================================================================
        // 2. جريلات السقف (Ceiling Diffuser 600x600 أو أي مقاس)
        // =====================================================================
        public static List<Entity> BuildCeilingDiffuserLocal(CeilingDiffuserType type, double outerSize, double neckSize, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = type == CeilingDiffuserType.ECD ? (short)1 : (short)2;

            double hOut = outerSize / 2.0;
            double hNeck = Math.Min(neckSize / 2.0, hOut * 0.72);

            // الإطار الخارجي للديفيوزر (600x600 قياسي لبلاطات السقف)
            AddRectangle(ents, -hOut, -hOut, hOut, hOut, 10.0, isPreview, color);

            if (type == CeilingDiffuserType.SCD)
            {
                // ديفيوزر سبلاي 4 اتجاهات: مربع العنق الداخلي + الأقطار + 4 أسهم للخارج
                AddRectangle(ents, -hNeck, -hNeck, hNeck, hNeck, 0.0, isPreview, color);
                ents.Add(MakeLine(-hOut, -hOut, -hNeck, -hNeck, isPreview, color));
                ents.Add(MakeLine(hOut, -hOut, hNeck, -hNeck, isPreview, color));
                ents.Add(MakeLine(hOut, hOut, hNeck, hNeck, isPreview, color));
                ents.Add(MakeLine(-hOut, hOut, -hNeck, hNeck, isPreview, color));

                // 4 أسهم دفع هواء للخارج
                double aStart = hOut + 25.0;
                double aEnd = hOut + 135.0;
                AddArrow(ents, 0, aStart, 0, aEnd, 30.0, isPreview, color);
                AddArrow(ents, 0, -aStart, 0, -aEnd, 30.0, isPreview, color);
                AddArrow(ents, aStart, 0, aEnd, 0, 30.0, isPreview, color);
                AddArrow(ents, -aStart, 0, -aEnd, 0, 30.0, isPreview, color);
            }
            else if (type == CeilingDiffuserType.RCD)
            {
                // جريل راجع سقف (Return): قطر رئيسي + أسهم سحب للداخل
                ents.Add(MakeLine(-hOut, -hOut, hOut, hOut, isPreview, color));
                ents.Add(MakeLine(-hOut + 45, -hOut + 45, hOut - 45, -hOut + 45, isPreview, color));
                ents.Add(MakeLine(hOut - 45, -hOut + 45, hOut - 45, hOut - 45, isPreview, color));
                ents.Add(MakeLine(hOut - 45, hOut - 45, -hOut + 45, hOut - 45, isPreview, color));
                ents.Add(MakeLine(-hOut + 45, hOut - 45, -hOut + 45, -hOut + 45, isPreview, color));

                double aStart = hOut + 135.0;
                double aEnd = hOut + 25.0;
                AddArrow(ents, 0, aStart, 0, aEnd, 30.0, isPreview, color);
                AddArrow(ents, 0, -aStart, 0, -aEnd, 30.0, isPreview, color);
            }
            else
            {
                // جريل سحب عادم (Exhaust): قطرين X + خطوط تظليل نصفية + سهم سحب
                ents.Add(MakeLine(-hOut, -hOut, hOut, hOut, isPreview, color));
                ents.Add(MakeLine(-hOut, hOut, hOut, -hOut, isPreview, color));
                ents.Add(MakeThickLine(-hOut, -hOut, hOut, hOut, 18.0, isPreview, color));

                // خطوط مائلة داخل المثلث السفلي لتمييز العادم بصرياً
                int steps = 4;
                for (int i = 1; i < steps; i++)
                {
                    double t = (double)i / steps;
                    double x = -hOut + (outerSize * t);
                    ents.Add(MakeLine(x, -hOut, hOut, -hOut + (outerSize * (1.0 - t)), isPreview, color));
                }

                double aStart = hOut + 135.0;
                double aEnd = hOut + 25.0;
                AddArrow(ents, 0, aStart, 0, aEnd, 30.0, isPreview, color);
                AddArrow(ents, 0, -aStart, 0, -aEnd, 30.0, isPreview, color);
            }

            return ents;
        }

        // =====================================================================
        // 3. مكن سحب الدخان (SEF Box Fan / Axial Smoke Fan / Jet Fan)
        // =====================================================================
        public static List<Entity> BuildSmokeFanLocal(SmokeFanType type, double length, double width, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 1; // أحمر لأنظمة سحب الدخان والحريق

            double hL = length / 2.0;
            double hW = width / 2.0;

            if (type == SmokeFanType.SEF)
            {
                // جسم مروحة سحب الدخان الصندوقية (Box Fan)
                AddRectangle(ents, -hL, -hW, hL, hW, 14.0, isPreview, color);

                // دائرة المروحة الداخلية وخطوط الطرد
                double r = Math.Min(hL, hW) * 0.65;
                ents.Add(MakeCircle(0, 0, r, isPreview, color));
                ents.Add(MakeLine(0, r, hL, r * 0.85, isPreview, color));
                ents.Add(MakeLine(0, -r, hL, -r * 0.85, isPreview, color));

                // وصلات كانفاس مرنة (Flexible Connections) عند الدخول والخروج
                double stubL = 120.0;
                double stubHW = hW * 0.65;
                AddCanvasStub(ents, -hL - stubL, -hL, stubHW, isPreview, color);
                AddCanvasStub(ents, hL, hL + stubL, stubHW, isPreview, color);

                // سهم اتجاه سحب وطرد الدخان (+X)
                AddArrow(ents, -r * 0.6, 0, r * 0.75, 0, Math.Max(45.0, r * 0.25), isPreview, color);
            }
            else if (type == SmokeFanType.AXIAL)
            {
                // مروحة محورية (Inline Axial Smoke Fan)
                AddRectangle(ents, -hL, -hW, hL, hW, 12.0, isPreview, color);

                // فلانشات الدخول والخروج البارزة
                double flange = 50.0;
                ents.Add(MakeThickLine(-hL, -hW - flange, -hL, hW + flange, 16.0, isPreview, color));
                ents.Add(MakeThickLine(hL, -hW - flange, hL, hW + flange, 16.0, isPreview, color));

                // الرمز القياسي للمروحة المحورية (مثلث/مخروط يشير لاتجاه السريان +X)
                ents.Add(MakeLine(-hL * 0.65, -hW * 0.75, hL * 0.65, 0, isPreview, color));
                ents.Add(MakeLine(-hL * 0.65, hW * 0.75, hL * 0.65, 0, isPreview, color));
                ents.Add(MakeLine(-hL * 0.65, -hW * 0.75, -hL * 0.65, hW * 0.75, isPreview, color));

                // وصلات كانفاس مرنة
                double stubL = 100.0;
                AddCanvasStub(ents, -hL - stubL, -hL, hW * 0.85, isPreview, color);
                AddCanvasStub(ents, hL, hL + stubL, hW * 0.85, isPreview, color);
            }
            else
            {
                // مروحة نفث للجراجات (Jet Fan)
                AddRectangle(ents, -hL, -hW, hL, hW, 12.0, isPreview, color);

                // كواتم الصوت عند الطرفين
                double sil = length * 0.25;
                ents.Add(MakeLine(-hL + sil, -hW, -hL + sil, hW, isPreview, color));
                ents.Add(MakeLine(hL - sil, -hW, hL - sil, hW, isPreview, color));

                // سهم الدفع القوي داخل وخارج الـ Jet Fan
                AddArrow(ents, -hL * 0.4, 0, hL * 0.45, 0, Math.Max(45.0, hW * 0.35), isPreview, color);
                AddArrow(ents, hL + 60.0, 0, hL + 360.0, 0, 55.0, isPreview, color);
            }

            return ents;
        }

        // =====================================================================
        // 4. مكن التكييف (AHU / FAHU / FCU) مع أقسام الفلتر والكويل والمروحة وخلوص الصيانة
        // =====================================================================
        public static List<Entity> BuildAirUnitLocal(AirUnitType type, double length, double width, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 6; // Magenta

            double hL = length / 2.0;
            double hW = width / 2.0;

            // الهيكل الخارجي للماكينة
            AddRectangle(ents, -hL, -hW, hL, hW, 16.0, isPreview, color);

            if (type == AirUnitType.AHU || type == AirUnitType.FAHU)
            {
                // تقسيم الماكينة إلى 3 أقسام: فلتر (25%) | كويل تبريد (30%) | مروحة (45%)
                double xSec1 = -hL + (length * 0.25);
                double xSec2 = -hL + (length * 0.55);

                ents.Add(MakeLine(xSec1, -hW, xSec1, hW, isPreview, color));
                ents.Add(MakeLine(xSec2, -hW, xSec2, hW, isPreview, color));

                // 1. رمز الفلتر (خط زجزاج عمودي داخل القسم الأول)
                double xFilter = (-hL + xSec1) / 2.0;
                double zigAmp = Math.Min(length * 0.04, 70.0);
                int zigCount = 6;
                double stepY = width / zigCount;
                for (int i = 0; i < zigCount; i++)
                {
                    double y0 = -hW + i * stepY;
                    double yMid = y0 + stepY / 2.0;
                    double y1 = y0 + stepY;
                    ents.Add(MakeLine(xFilter - zigAmp, y0, xFilter + zigAmp, yMid, isPreview, color));
                    ents.Add(MakeLine(xFilter + zigAmp, yMid, xFilter - zigAmp, y1, isPreview, color));
                }

                // 2. رمز كويل التبريد (مستطيل مائل بقطر + دائرتي مواسير)
                double xCoilMid = (xSec1 + xSec2) / 2.0;
                double coilHalfX = (xSec2 - xSec1) * 0.28;
                AddRectangle(ents, xCoilMid - coilHalfX, -hW * 0.85, xCoilMid + coilHalfX, hW * 0.85, 0.0, isPreview, color);
                ents.Add(MakeLine(xCoilMid - coilHalfX, -hW * 0.85, xCoilMid + coilHalfX, hW * 0.85, isPreview, color));
                ents.Add(MakeLine(xCoilMid - coilHalfX, hW * 0.85, xCoilMid + coilHalfX, -hW * 0.85, isPreview, color));

                // 3. رمز قسم المروحة (دائرة + سهم اتجاه الهواء +X)
                double xFanMid = (xSec2 + hL) / 2.0;
                double fanR = Math.Min((hL - xSec2) * 0.36, hW * 0.62);
                ents.Add(MakeCircle(xFanMid, 0, fanR, isPreview, color));
                ents.Add(MakeLine(xFanMid, fanR, hL, fanR * 0.85, isPreview, color));
                ents.Add(MakeLine(xFanMid, -fanR, hL, -fanR * 0.85, isPreview, color));
                AddArrow(ents, xFanMid - fanR * 0.55, 0, xFanMid + fanR * 0.65, 0, Math.Max(50.0, fanR * 0.25), isPreview, color);

                // وصلات كانفاس للدخول والخروج
                double stubL = 150.0;
                double stubHW = hW * 0.55;
                AddCanvasStub(ents, -hL - stubL, -hL, stubHW, isPreview, color);
                AddCanvasStub(ents, hL, hL + stubL, stubHW, isPreview, color);

                // منطقة خلوص الصيانة (Access Clearance) على الجانب السفلي (-Y) بخط متقطع يدوي
                double clrDepth = Math.Min(width, 1000.0);
                AddDashedLine(ents, -hL, -hW - clrDepth, hL, -hW - clrDepth, 120.0, isPreview, 8);
                AddDashedLine(ents, -hL, -hW, -hL, -hW - clrDepth, 120.0, isPreview, 8);
                AddDashedLine(ents, hL, -hW, hL, -hW - clrDepth, 120.0, isPreview, 8);
            }
            else
            {
                // وحدة Fan Coil Unit (FCU) مدمجة
                double xDiv = -hL + (length * 0.38);
                ents.Add(MakeLine(xDiv, -hW, xDiv, hW, isPreview, color));
                ents.Add(MakeLine(-hL, -hW, xDiv, hW, isPreview, color));
                ents.Add(MakeLine(-hL, hW, xDiv, -hW, isPreview, color));

                double fanX = (xDiv + hL) / 2.0;
                double r = Math.Min((hL - xDiv) * 0.38, hW * 0.55);
                ents.Add(MakeCircle(fanX, 0, r, isPreview, color));
                AddArrow(ents, fanX - r * 0.5, 0, fanX + r * 0.65, 0, Math.Max(30.0, r * 0.3), isPreview, color);

                // وصلة كانفاس للسبلاي فقط (+X)
                AddCanvasStub(ents, hL, hL + 100.0, hW * 0.65, isPreview, color);
            }

            return ents;
        }

        // =====================================================================
        // دوال الرسم المساعدة
        // =====================================================================
        private static void AddRectangle(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            if (thick > 0.0)
            {
                var pl = new DbPolyline(4);
                pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
                pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
                pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
                pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
                pl.Closed = true;
                ApplyStyle(pl, isPreview, color);
                ents.Add(pl);
            }
            else
            {
                ents.Add(MakeLine(x1, y1, x2, y1, isPreview, color));
                ents.Add(MakeLine(x2, y1, x2, y2, isPreview, color));
                ents.Add(MakeLine(x2, y2, x1, y2, isPreview, color));
                ents.Add(MakeLine(x1, y2, x1, y1, isPreview, color));
            }
        }

        private static void AddCanvasStub(List<Entity> ents, double xStart, double xEnd, double halfH, bool isPreview, short color)
        {
            ents.Add(MakeLine(xStart, -halfH, xEnd, -halfH, isPreview, color));
            ents.Add(MakeLine(xStart, halfH, xEnd, halfH, isPreview, color));
            ents.Add(MakeLine(xStart, -halfH, xStart, halfH, isPreview, color));
            ents.Add(MakeLine(xEnd, -halfH, xEnd, halfH, isPreview, color));
            // خط X داخل الكانفاس للدلالة على الوصلة المرنة
            ents.Add(MakeLine(xStart, -halfH, xEnd, halfH, isPreview, color));
            ents.Add(MakeLine(xStart, halfH, xEnd, -halfH, isPreview, color));
        }

        private static void AddArrow(List<Entity> ents, double x1, double y1, double x2, double y2, double headSize, bool isPreview, short color)
        {
            ents.Add(MakeLine(x1, y1, x2, y2, isPreview, color));
            Vector3d dir = new Vector3d(x2 - x1, y2 - y1, 0).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0);
            Point3d tip = new Point3d(x2, y2, 0);
            Point3d basePt = tip - (dir * headSize);
            Point3d leftWing = basePt + (perp * (headSize * 0.45));
            Point3d rightWing = basePt - (perp * (headSize * 0.45));

            ents.Add(MakeLine(tip.X, tip.Y, leftWing.X, leftWing.Y, isPreview, color));
            ents.Add(MakeLine(tip.X, tip.Y, rightWing.X, rightWing.Y, isPreview, color));
        }

        private static void AddDashedLine(List<Entity> ents, double x1, double y1, double x2, double y2, double dashLen, bool isPreview, short color)
        {
            Point3d p1 = new Point3d(x1, y1, 0);
            Point3d p2 = new Point3d(x2, y2, 0);
            double total = p1.DistanceTo(p2);
            if (total < 1.0) return;

            Vector3d dir = (p2 - p1).GetNormal();
            double pos = 0.0;
            while (pos < total)
            {
                double end = Math.Min(pos + dashLen, total);
                Point3d a = p1 + dir * pos;
                Point3d b = p1 + dir * end;
                ents.Add(MakeLine(a.X, a.Y, b.X, b.Y, isPreview, color));
                pos += dashLen * 1.75;
            }
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short previewColor)
        {
            var line = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ApplyStyle(line, isPreview, previewColor);
            return line;
        }

        private static DbPolyline MakeThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short previewColor)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0, thick, thick);
            ApplyStyle(pl, isPreview, previewColor);
            return pl;
        }

        private static Circle MakeCircle(double cx, double cy, double r, bool isPreview, short previewColor)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            ApplyStyle(c, isPreview, previewColor);
            return c;
        }

        private static void ApplyStyle(Entity ent, bool isPreview, short previewColor)
        {
            if (isPreview)
            {
                ent.ColorIndex = previewColor;
            }
            else
            {
                ent.Layer = "0";
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
            }
        }
    }

    // =========================================================================
    // أداة DrawJig للجريلات الجانبية الملتصقة بجدار الصاج
    // =========================================================================
    public class SideGrillePlacementJig : DrawJig
    {
        private readonly MainDuctMetadata _main;
        private readonly Vector3d _ductDir;
        private readonly Vector3d _ductPerp;
        private readonly double _ductLength;
        private readonly double _baseAngle;

        private readonly SideGrilleType _type;
        private readonly double _grilleW;
        private readonly double _grilleH;
        private readonly double _cfm;

        private Point3d _axisPt;
        private bool _negativeSide;

        public Point3d AxisPoint => _axisPt;
        public Point3d WallInsertPoint =>
            _axisPt + ((_negativeSide ? -_ductPerp : _ductPerp) * (_main.Width / 2.0));

        public Vector3d OutwardNormal => _negativeSide ? -_ductPerp : _ductPerp;
        public double RotationAngle => _negativeSide ? _baseAngle + Math.PI : _baseAngle;

        public SideGrillePlacementJig(
            MainDuctMetadata main,
            Point3d initialAxisPt,
            SideGrilleType type,
            double grilleW,
            double grilleH,
            double cfm)
        {
            _main = main;
            Vector3d vec = main.AxisEnd - main.AxisStart;
            _ductLength = vec.Length;
            _ductDir = vec.GetNormal();
            _ductPerp = DuctGeometryBuilder.Perp2D(_ductDir);
            _baseAngle = Math.Atan2(_ductDir.Y, _ductDir.X);

            _type = type;
            _grilleW = grilleW;
            _grilleH = grilleH;
            _cfm = cfm;

            _axisPt = ClampToAxis(initialAxisPt);
            _negativeSide = false;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(
                $"\nSlide along duct wall [{_type} {_grilleW:0}x{_grilleH:0} | {_cfm:0} CFM] or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Width");
            opts.Keywords.Add("Height");
            opts.Keywords.Add("Cfm");

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d mousePt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d newAxis = ClampToAxis(mousePt);

            double sideDot = (mousePt - newAxis).DotProduct(_ductPerp);
            bool newNeg = Math.Abs(sideDot) > 15.0 ? (sideDot < 0.0) : _negativeSide;

            if (newAxis.DistanceTo(_axisPt) < 1e-3 && newNeg == _negativeSide)
                return SamplerStatus.NoChange;

            _axisPt = newAxis;
            _negativeSide = newNeg;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            List<Entity> ents = TerminalsAndEquipBuilder.BuildSideGrilleLocal(_type, _grilleW, isPreview: true);
            Matrix3d xform =
                Matrix3d.Displacement(WallInsertPoint.GetAsVector()) *
                Matrix3d.Rotation(RotationAngle, Vector3d.ZAxis, Point3d.Origin);

            try
            {
                foreach (Entity e in ents)
                {
                    e.TransformBy(xform);
                    draw.Geometry.Draw(e);
                }
            }
            finally
            {
                foreach (Entity e in ents) e.Dispose();
            }

            return true;
        }

        private Point3d ClampToAxis(Point3d rawPt)
        {
            if (_ductLength < 1.0) return _main.AxisStart;
            double proj = (rawPt - _main.AxisStart).DotProduct(_ductDir);
            double margin = Math.Min(_grilleW / 2.0 + 40.0, _ductLength * 0.45);
            double clamped = Math.Max(margin, Math.Min(_ductLength - margin, proj));
            return _main.AxisStart + (_ductDir * clamped);
        }
    }

    // =========================================================================
    // أداة DrawJig عامة لتركيب ديفيوزر السقف ومكن سحب الدخان والـ AHU بحرية مع التدوير
    // =========================================================================
    public class FreeBlockPlacementJig : DrawJig
    {
        private readonly Func<List<Entity>> _geometryFactory;
        private readonly string _promptText;
        private readonly string[] _keywords;
        private readonly double _rotationRad;
        private Point3d _insertPt;

        public Point3d InsertPoint => _insertPt;

        public FreeBlockPlacementJig(
            Func<List<Entity>> geometryFactory,
            string promptText,
            double rotationDeg,
            params string[] keywords)
        {
            _geometryFactory = geometryFactory;
            _promptText = promptText;
            _rotationRad = rotationDeg * Math.PI / 180.0;
            _keywords = keywords;
            _insertPt = Point3d.Origin;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(_promptText);
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;

            foreach (string kw in _keywords)
                opts.Keywords.Add(kw);

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d pt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            if (pt.DistanceTo(_insertPt) < 1e-3) return SamplerStatus.NoChange;

            _insertPt = pt;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            List<Entity> ents = _geometryFactory();
            Matrix3d xform =
                Matrix3d.Displacement(_insertPt.GetAsVector()) *
                Matrix3d.Rotation(_rotationRad, Vector3d.ZAxis, Point3d.Origin);

            try
            {
                foreach (Entity e in ents)
                {
                    e.TransformBy(xform);
                    draw.Geometry.Draw(e);
                }
            }
            finally
            {
                foreach (Entity e in ents) e.Dispose();
            }

            return true;
        }
    }

    // =========================================================================
    // أوامر الجريلات (الجانبية + السقف)
    // =========================================================================
    // =========================================================================
    // نافذة إعدادات الجريل الجانبي (Side Grille) قبل اختيار مكانه على الصاج
    // =========================================================================
    public class SideGrilleInputDialog : Window
    {
        private readonly ComboBox _cmbType;
        private readonly TextBox _txtWidth;
        private readonly TextBox _txtHeight;
        private readonly TextBox _txtCfm;
        private readonly TextBox _txtFreeAreaPct;
        private readonly TextBox _txtMountBod;
        private readonly TextBlock _lblVelocityPreview;

        public SideGrilleType SelectedType { get; private set; }
        public double GrilleWidth { get; private set; }
        public double GrilleHeight { get; private set; }
        public double AirflowCfm { get; private set; }
        public double FreeAreaRatio { get; private set; } = 0.72;
        public double MountBodMm { get; private set; } = 600.0;
        public double ComputedFaceVelMs { get; private set; }

        public SideGrilleInputDialog(SideGrilleType defType, double defW, double defH, double defCfm, double defFreeRatio = 0.72, double defMountBodMm = 600.0)
        {
            Title = "Sidewall Grille Size, CFM & Auto Velocity (الجريل الجانبي)";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnOk = new Button
            {
                Content = "OK — Pick on Duct",
                Width = 165,
                Height = 35,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOk.Click += OnOkClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 35,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
            root.Children.Add(new TextBlock
            {
                Text = "Side Grille Size, CFM & Auto Face Velocity",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbType = new ComboBox { Height = 27 };
            _cmbType.Items.Add("SAG — Supply Air Grille");
            _cmbType.Items.Add("LSG — Low Supply Grille (جريلة سبلاي منخفضة)");
            _cmbType.Items.Add("RAG — Return Air Grille");
            _cmbType.Items.Add("EAG — Exhaust Air Grille");
            _cmbType.Items.Add("SMG — Smoke Extract Grille");
            _cmbType.SelectedIndex = (int)defType;
            _cmbType.SelectionChanged += (s, e) =>
            {
                if (_txtMountBod != null && _cmbType.SelectedIndex == (int)SideGrilleType.LSG)
                {
                    if (!double.TryParse(_txtMountBod.Text, out double curEl) || curEl > 1800.0)
                        _txtMountBod.Text = "600";
                }
                UpdateVelocityLive();
            };
            AddRow(grid, 0, "Grille Type (النوع):", _cmbType);

            _txtWidth = MakeBox(defW.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 1, "Width / العرض (mm):", _txtWidth);

            _txtHeight = MakeBox(defH.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 2, "Height / الارتفاع (mm):", _txtHeight);

            _txtCfm = MakeBox(defCfm.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 3, "Airflow Quantity (CFM):", _txtCfm);

            _txtFreeAreaPct = MakeBox((defFreeRatio * 100.0).ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 4, "Free Area Ratio (% — نسبة الفتحات):", _txtFreeAreaPct);

            _txtMountBod = MakeBox(defMountBodMm.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 5, "Low Mount BOD (منسوب التركيب mm):", _txtMountBod);

            root.Children.Add(grid);

            var velBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 41, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 110, 150)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 10, 0, 2)
            };
            _lblVelocityPreview = new TextBlock
            {
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 165)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19
            };
            velBox.Child = _lblVelocityPreview;
            root.Children.Add(velBox);

            dock.Children.Add(root);
            Content = dock;

            _txtWidth.TextChanged += (s, e) => UpdateVelocityLive();
            _txtHeight.TextChanged += (s, e) => UpdateVelocityLive();
            _txtCfm.TextChanged += (s, e) => UpdateVelocityLive();
            _txtFreeAreaPct.TextChanged += (s, e) => UpdateVelocityLive();
            UpdateVelocityLive();
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val,
            Height = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
            Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private void UpdateVelocityLive()
        {
            double wMm = ParseDbl(_txtWidth.Text, 500.0);
            double hMm = ParseDbl(_txtHeight.Text, 200.0);
            double cfm = ParseDbl(_txtCfm.Text, 600.0);
            double faPct = Math.Max(30.0, Math.Min(100.0, ParseDbl(_txtFreeAreaPct.Text, 72.0)));
            double faRatio = faPct / 100.0;

            double qM3s = cfm * 0.000471947;
            double grossArea = Math.Max(1e-5, (wMm / 1000.0) * (hMm / 1000.0));
            double grossVel = qM3s / grossArea;
            double effVel = qM3s / (grossArea * faRatio);
            double effFpm = effVel * 196.85;

            bool isSmoke = _cmbType.SelectedIndex == 3;
            double limitVel = isSmoke ? 5.0 : 3.2;
            string status = effVel <= limitVel ? "OK (Quiet / Optimal)" : $"HIGH (> {limitVel:0.0} m/s — Increase Size)";

            _lblVelocityPreview.Foreground = new WpfSolidColorBrush(
                effVel <= limitVel ? WpfColor.FromRgb(120, 240, 165) : WpfColor.FromRgb(255, 160, 100));
            _lblVelocityPreview.Text =
                $"Airflow: {cfm:0} CFM ({cfm * 0.471947:0} L/s)   |   Size: {wMm:0}×{hMm:0} mm\n" +
                $"Auto Face Velocity ({faPct:0}% Free Area): {effVel:0.0} m/s ({effFpm:0} FPM)   |   Gross: {grossVel:0.0} m/s\n" +
                $"Status: {status}";
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            SelectedType = (SideGrilleType)Math.Max(0, _cmbType.SelectedIndex);
            GrilleWidth = ParseDbl(_txtWidth.Text, 500.0);
            GrilleHeight = ParseDbl(_txtHeight.Text, 200.0);
            AirflowCfm = ParseDbl(_txtCfm.Text, 600.0);
            double faPct = Math.Max(30.0, Math.Min(100.0, ParseDbl(_txtFreeAreaPct.Text, 72.0)));
            FreeAreaRatio = faPct / 100.0;

            double qM3s = AirflowCfm * 0.000471947;
            double effArea = Math.Max(1e-5, (GrilleWidth / 1000.0) * (GrilleHeight / 1000.0) * FreeAreaRatio);
            ComputedFaceVelMs = qM3s / effArea;

            MountBodMm = double.TryParse(_txtMountBod?.Text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double mBod) ? mBod : 600.0;
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string text, double fb) =>
            (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    // =========================================================================
    // نافذة إعدادات جريل / ديفيوزر السقف (Ceiling Diffuser) قبل اختيار مكانه
    // =========================================================================
    public class CeilingDiffuserInputDialog : Window
    {
        private readonly ComboBox _cmbType;
        private readonly TextBox _txtOuter;
        private readonly TextBox _txtNeck;
        private readonly TextBox _txtCfm;
        private readonly TextBox _txtRot;

        public CeilingDiffuserType SelectedType { get; private set; }
        public double OuterSize { get; private set; }
        public double NeckSize { get; private set; }
        public double AirflowCfm { get; private set; }
        public double RotationDeg { get; private set; }

        public CeilingDiffuserInputDialog(CeilingDiffuserType defType, double defOuter, double defNeck, double defCfm, double defRot)
        {
            Title = "Ceiling Diffuser Size (مقاس جريل السقف)";
            Width = 430;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnOk = new Button
            {
                Content = "OK — Place Diffuser",
                Width = 155,
                Height = 34,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOk.Click += OnOkClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
            root.Children.Add(new TextBlock
            {
                Text = "Ceiling Diffuser Dimensions (حدد المقاس والعنق)",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cmbType = new ComboBox { Height = 27 };
            _cmbType.Items.Add("SCD — 4-Way Supply Diffuser");
            _cmbType.Items.Add("RCD — Return Ceiling Grille");
            _cmbType.Items.Add("ECD — Exhaust Ceiling Diffuser");
            _cmbType.SelectedIndex = (int)defType;
            AddRow(grid, 0, "Diffuser Type (النوع):", _cmbType);

            _txtOuter = MakeBox(defOuter.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 1, "Outer Face Size / العرض (mm):", _txtOuter);

            _txtNeck = MakeBox(defNeck.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 2, "Neck Size / العنق (mm):", _txtNeck);

            _txtCfm = MakeBox(defCfm.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 3, "Airflow (CFM):", _txtCfm);

            _txtRot = MakeBox(defRot.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, 4, "Rotation Angle (°):", _txtRot);

            root.Children.Add(grid);
            dock.Children.Add(root);
            Content = dock;
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val,
            Height = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
            Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            SelectedType = (CeilingDiffuserType)Math.Max(0, _cmbType.SelectedIndex);
            OuterSize = ParseDbl(_txtOuter.Text, 600.0);
            NeckSize = ParseDbl(_txtNeck.Text, 300.0);
            AirflowCfm = ParseDbl(_txtCfm.Text, 500.0);
            RotationDeg = double.TryParse(_txtRot.Text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double rot) ? rot : 0.0;
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string text, double fb) =>
            (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    public class DuctTerminalsCommands
    {
        private static SideGrilleType _sideType = SideGrilleType.SAG;
        private static double _sideW = 500.0;
        private static double _sideH = 200.0;
        private static double _sideCfm = 600.0;
        private static double _sideFreeRatio = 0.72;
        private static double _sideMountBodMm = 600.0;

        private static CeilingDiffuserType _ceilType = CeilingDiffuserType.SCD;
        private static double _ceilOuter = 600.0;
        private static double _ceilNeck = 300.0;
        private static double _ceilCfm = 500.0;
        private static double _ceilRot = 0.0;

        [CommandMethod("INSERT_LOW_SUPPLY_GRILLE")]
        public void InsertLowSupplyGrille()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            _sideType = SideGrilleType.LSG;
            if (_sideW < 300.0) _sideW = 600.0;
            if (_sideH < 150.0) _sideH = 300.0;
            if (_sideMountBodMm > 1800.0 || _sideMountBodMm < 0.0) _sideMountBodMm = 600.0;
            ExecuteSidewallGrilleFlow();
        }

        [CommandMethod("INSERT_SIDE_GRILLE")]
        public void InsertSidewallGrille()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            ExecuteSidewallGrilleFlow();
        }

        private void ExecuteSidewallGrilleFlow()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            TerminalsAndEquipBuilder.EnsureLayersExist(db);

            var dlg = new SideGrilleInputDialog(_sideType, _sideW, _sideH, _sideCfm, _sideFreeRatio, _sideMountBodMm);
            if (AcadApp.ShowModalWindow(dlg) != true) return;
            _sideType = dlg.SelectedType;
            _sideW = dlg.GrilleWidth;
            _sideH = dlg.GrilleHeight;
            _sideCfm = dlg.AirflowCfm;
            _sideFreeRatio = dlg.FreeAreaRatio;
            _sideMountBodMm = dlg.MountBodMm;

            double sc = MepFlowSettings.Current.MmToDrawing;

            while (true)
            {
                string lowHint = _sideType == SideGrilleType.LSG ? $" | Low BOD +{_sideMountBodMm:0}" : "";
                var peo = new PromptEntityOptions(
                    $"\nSelect duct (Smart or Classic) to mount {_sideType} ({_sideW:0}×{_sideH:0}{lowHint} | {_sideCfm:0} CFM) (or Esc to exit): ");
                peo.SetRejectMessage("\nPlease select a duct (Smart MEP FLOW Duct or Classic Duct Line).");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);
                peo.AddAllowedClass(typeof(BlockReference), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                MainDuctMetadata mainMeta = null;
                Point3d initialAxisPt = Point3d.Origin;
                bool isSmartHost = false;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    Entity pickedEnt = tr.GetObject(per.ObjectId, OpenMode.ForRead) as Entity;
                    Point3d rawPick = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);

                    if (pickedEnt is BlockReference br && SmartMepDef.TryRead(br, out SmartMepDef sd) && sd.IsStraightDuct)
                    {
                        isSmartHost = true;
                        Point3d sPt = sd.GetWorldStart(br);
                        Point3d ePt = sd.GetWorldEnd(br);
                        mainMeta = new MainDuctMetadata
                        {
                            AxisStart = sPt,
                            AxisEnd = ePt,
                            Width = sd.WidthMm * sc,
                            Height = sd.HeightMm,
                            Bop = sd.StartZBottomMm,
                            FlowDir = sd.GetWorldDir(br)
                        };
                        Vector3d ab = ePt - sPt;
                        double l2 = ab.LengthSqrd;
                        double t = l2 > 1e-6 ? Math.Max(0.0, Math.Min(1.0, (rawPick - sPt).DotProduct(ab) / l2)) : 0.5;
                        initialAxisPt = sPt + ab * t;
                    }
                    else if (DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out mainMeta))
                    {
                        Line centerLine = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                        initialAxisPt = centerLine.GetClosestPointTo(rawPick, extend: false);
                    }
                    else
                    {
                        ed.WriteMessage("\nSelected entity has no HVAC duct metadata.");
                        tr.Commit();
                        continue;
                    }
                    tr.Commit();
                }

                if (_sideH > mainMeta.Height)
                    ed.WriteMessage($"\n[Note] Grille Height ({_sideH:0}mm) > Duct Height ({mainMeta.Height:0}mm).");

                double drawScale = isSmartHost ? sc : 1.0;

                while (true)
                {
                    var jig = new SideGrillePlacementJig(mainMeta, initialAxisPt, _sideType, _sideW * drawScale, _sideH, _sideCfm);
                    PromptResult res = ed.Drag(jig);

                    if (res.Status == PromptStatus.Keyword)
                    {
                        switch (res.StringResult)
                        {
                            case "Type":
                                _sideType = (SideGrilleType)(((int)_sideType + 1) % 5);
                                ed.WriteMessage($"\nSwitched side grille type to: {_sideType}");
                                break;
                            case "Width":
                                _sideW = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Grille Width (mm)", _sideW, true);
                                break;
                            case "Height":
                                _sideH = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Grille Height (mm)", _sideH, true);
                                break;
                            case "Cfm":
                                _sideCfm = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Airflow (CFM)", _sideCfm, true);
                                break;
                        }
                        continue;
                    }

                    if (res.Status == PromptStatus.OK)
                    {
                        CommitSideGrille(db, mainMeta, jig.AxisPoint, jig.WallInsertPoint, jig.RotationAngle, jig.OutwardNormal, drawScale);
                    }
                    break;
                }
            }
        }

        private void CommitSideGrille(
            Database db,
            MainDuctMetadata main,
            Point3d axisPt,
            Point3d insertPt,
            double rotation,
            Vector3d outwardNormal,
            double drawScale)
        {
            string blockName = $"HVAC_SG_{_sideType}_{_sideW:0}";
            string targetLayer = _sideType == SideGrilleType.SMG
                ? TerminalsAndEquipBuilder.SmokeEquipLayer
                : TerminalsAndEquipBuilder.GrilleLayer;

            bool isLowSupply = _sideType == SideGrilleType.LSG;
            double effectiveBod = isLowSupply
                ? (main.Bop > _sideMountBodMm + 250.0 ? _sideMountBodMm : main.Bop)
                : main.Bop;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = GetOrCreateBlock(
                    tr, db, blockName,
                    () => TerminalsAndEquipBuilder.BuildSideGrilleLocal(_sideType, _sideW, isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                // إذا كانت الجريلة Low Supply Grille والصاج عالياً عن منسوبها، نرسم نازل رأسي تلقائياً (Drop Collar) إلى ليفل الجريلة!
                if (isLowSupply && main.Bop > _sideMountBodMm + 250.0)
                {
                    var cfg = MepFlowSettings.Current;
                    var sys = cfg.GetActiveDuctSystem();
                    double dropW = Math.Min(main.Width / Math.Max(1e-6, drawScale), Math.Max(200.0, _sideW));
                    var dropDef = new SmartMepDef
                    {
                        Kind = "RISER",
                        SystemName = sys.Name,
                        Prefix = sys.Prefix,
                        Shape = "RECT",
                        Material = cfg.DuctMaterial,
                        Spec = "DN",
                        WidthMm = dropW,
                        HeightMm = Math.Max(150.0, _sideH),
                        LengthDrw = Math.Max(200.0, Math.Min(dropW * 0.65, 340.0)) * drawScale,
                        StartZBottomMm = main.Bop,
                        EndZBottomMm = _sideMountBodMm,
                        ColorIndex = sys.ColorIndex,
                        LayerName = sys.LayerName
                    };
                    Vector3d dDir = (main.AxisEnd - main.AxisStart).GetNormal();
                    SmartMepBlockFactory.CreateSmartBlock(tr, db, space, dropDef, axisPt, Math.Atan2(dDir.Y, dDir.X), drawScale);
                }

                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rotation,
                    Layer = targetLayer,
                    ScaleFactors = new Scale3d(drawScale, drawScale, drawScale)
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                TerminalEquipXDataHelper.AttachTerminalData(
                    tr, db, blkRef, isLowSupply ? "LOW_SUPPLY_GRILLE" : "SIDE_GRILLE", _sideType.ToString(), _sideW, _sideH, _sideCfm, effectiveBod);

                // كتابة مقاس الجريلة وبياناتها بوضوح أمام الجريلة مباشرة
                Vector3d ductDir = (main.AxisEnd - main.AxisStart).GetNormal();
                double angle = Math.Atan2(ductDir.Y, ductDir.X);
                if (angle > Math.PI / 2.0 || angle <= -Math.PI / 2.0) angle += Math.PI;

                double faceVel = (_sideCfm * 0.000471947) / Math.Max(1e-5, (_sideW / 1000.0) * (_sideH / 1000.0) * _sideFreeRatio);
                Point3d tagPos = insertPt + (outwardNormal * (350.0 * drawScale));
                string tagContents = isLowSupply
                    ? $"LSG {_sideW:0}×{_sideH:0}\\PBOD {(effectiveBod >= 0 ? "+" : "")}{effectiveBod:0} | {_sideCfm:0} CFM ({faceVel:0.0} m/s)"
                    : $"{_sideType} {_sideW:0}×{_sideH:0}\\P{_sideCfm:0} CFM | V={faceVel:0.0} m/s";

                var tag = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = tagPos,
                    Rotation = angle,
                    TextHeight = 100.0 * drawScale,
                    Attachment = AttachmentPoint.MiddleCenter,
                    ColorIndex = isLowSupply ? (short)4 : (short)2,
                    Contents = tagContents
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }

        [CommandMethod("INSERT_CEILING_DIFF")]
        public void InsertCeilingDiffuser()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            TerminalsAndEquipBuilder.EnsureLayersExist(db);

            var dlg = new CeilingDiffuserInputDialog(_ceilType, _ceilOuter, _ceilNeck, _ceilCfm, _ceilRot);
            if (AcadApp.ShowModalWindow(dlg) != true) return;
            _ceilType = dlg.SelectedType;
            _ceilOuter = dlg.OuterSize;
            _ceilNeck = dlg.NeckSize;
            _ceilCfm = dlg.AirflowCfm;
            _ceilRot = dlg.RotationDeg;

            while (true)
            {
                var jig = new FreeBlockPlacementJig(
                    () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(_ceilType, _ceilOuter, _ceilNeck, isPreview: true),
                    $"\nPick ceiling diffuser center [{_ceilType} {_ceilOuter:0}x{_ceilOuter:0} (Neck {_ceilNeck:0}) | {_ceilCfm:0} CFM] or ",
                    _ceilRot,
                    "Type", "Size", "Neck", "Cfm", "Rotate");

                PromptResult res = ed.Drag(jig);

                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            _ceilType = (CeilingDiffuserType)(((int)_ceilType + 1) % 3);
                            ed.WriteMessage($"\nSwitched ceiling diffuser type to: {_ceilType}");
                            break;
                        case "Size":
                            _ceilOuter = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Outer Face Size (mm, e.g. 600)", _ceilOuter, true);
                            break;
                        case "Neck":
                            _ceilNeck = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Neck Size (mm, e.g. 300)", _ceilNeck, true);
                            break;
                        case "Cfm":
                            _ceilCfm = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Airflow (CFM)", _ceilCfm, true);
                            break;
                        case "Rotate":
                            _ceilRot = (_ceilRot + 45.0) % 360.0;
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitCeilingDiffuser(db, jig.InsertPoint);
            }
        }

        private void CommitCeilingDiffuser(Database db, Point3d insertPt)
        {
            string blockName = $"HVAC_CD_{_ceilType}_{_ceilOuter:0}_{_ceilNeck:0}";
            string targetLayer = _ceilType == CeilingDiffuserType.ECD
                ? TerminalsAndEquipBuilder.SmokeEquipLayer
                : TerminalsAndEquipBuilder.GrilleLayer;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = GetOrCreateBlock(
                    tr, db, blockName,
                    () => TerminalsAndEquipBuilder.BuildCeilingDiffuserLocal(_ceilType, _ceilOuter, _ceilNeck, isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = _ceilRot * Math.PI / 180.0,
                    Layer = targetLayer
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                TerminalEquipXDataHelper.AttachTerminalData(
                    tr, db, blkRef, "CEILING_DIFFUSER", _ceilType.ToString(), _ceilOuter, _ceilNeck, _ceilCfm, 0.0);

                var tag = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = insertPt + new Vector3d(0, -(_ceilOuter / 2.0 + 230.0), 0),
                    TextHeight = 100.0,
                    Attachment = AttachmentPoint.TopCenter,
                    Contents = $"{_ceilType} {_ceilOuter:0}x{_ceilOuter:0} (N:{_ceilNeck:0})\\P{_ceilCfm:0} CFM"
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }

        internal static ObjectId GetOrCreateBlock(
            Transaction tr,
            Database db,
            string blockName,
            Func<List<Entity>> buildEntities)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(blockName))
                return bt[blockName];

            bt.UpgradeOpen();
            var btrDef = new BlockTableRecord { Name = blockName };
            ObjectId id = bt.Add(btrDef);
            tr.AddNewlyCreatedDBObject(btrDef, true);

            foreach (Entity ent in buildEntities())
            {
                btrDef.AppendEntity(ent);
                tr.AddNewlyCreatedDBObject(ent, true);
            }
            return id;
        }
    }

    // =========================================================================
    // أوامر المعدات (مكن سحب الدخان SEF/Axial/Jet + مكن التكييف AHU/FAHU/FCU)
    // =========================================================================
    public class HvacEquipmentCommands
    {
        private static SmokeFanType _fanType = SmokeFanType.SEF;
        private static double _fanLen = 1400.0;
        private static double _fanWid = 1000.0;
        private static double _fanCfm = 12000.0;
        private static double _fanRot = 0.0;
        private static int _fanCounter = 1;

        private static AirUnitType _ahuType = AirUnitType.AHU;
        private static double _ahuLen = 3600.0;
        private static double _ahuWid = 1800.0;
        private static double _ahuCfm = 10000.0;
        private static double _ahuRot = 0.0;
        private static int _ahuCounter = 1;

        [CommandMethod("INSERT_SEF")]
        public void InsertSmokeFan()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            TerminalsAndEquipBuilder.EnsureLayersExist(db);

            while (true)
            {
                string nextTag = $"{_fanType}-{_fanCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => TerminalsAndEquipBuilder.BuildSmokeFanLocal(_fanType, _fanLen, _fanWid, isPreview: true),
                    $"\nPlace {nextTag} [{_fanLen:0}x{_fanWid:0} mm | {_fanCfm:0} CFM | Rot {_fanRot:0}°] or ",
                    _fanRot,
                    "Type", "Length", "Width", "Cfm", "Rotate");

                PromptResult res = ed.Drag(jig);

                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            _fanType = (SmokeFanType)(((int)_fanType + 1) % 3);
                            // أبعاد افتراضية ذكية حسب نوع مروحة الدخان
                            if (_fanType == SmokeFanType.SEF) { _fanLen = 1400; _fanWid = 1000; _fanCfm = 12000; }
                            else if (_fanType == SmokeFanType.AXIAL) { _fanLen = 1100; _fanWid = 800; _fanCfm = 10000; }
                            else { _fanLen = 1800; _fanWid = 450; _fanCfm = 3500; }
                            ed.WriteMessage($"\nSwitched smoke fan type to: {_fanType}");
                            break;
                        case "Length":
                            _fanLen = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Fan Length (mm)", _fanLen, true);
                            break;
                        case "Width":
                            _fanWid = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Fan Width (mm)", _fanWid, true);
                            break;
                        case "Cfm":
                            _fanCfm = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Airflow (CFM)", _fanCfm, true);
                            break;
                        case "Rotate":
                            _fanRot = (_fanRot + 90.0) % 360.0;
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitEquipment(
                    db,
                    $"HVAC_EQ_{_fanType}_{_fanLen:0}x{_fanWid:0}",
                    TerminalsAndEquipBuilder.SmokeEquipLayer,
                    _fanType.ToString(),
                    nextTag,
                    _fanLen,
                    _fanWid,
                    _fanCfm,
                    jig.InsertPoint,
                    _fanRot,
                    () => TerminalsAndEquipBuilder.BuildSmokeFanLocal(_fanType, _fanLen, _fanWid, isPreview: false));

                _fanCounter++;
            }
        }

        [CommandMethod("INSERT_AHU")]
        public void InsertAirHandlingUnit()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            TerminalsAndEquipBuilder.EnsureLayersExist(db);

            while (true)
            {
                string nextTag = $"{_ahuType}-{_ahuCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => TerminalsAndEquipBuilder.BuildAirUnitLocal(_ahuType, _ahuLen, _ahuWid, isPreview: true),
                    $"\nPlace {nextTag} [{_ahuLen:0}x{_ahuWid:0} mm | {_ahuCfm:0} CFM | Rot {_ahuRot:0}°] or ",
                    _ahuRot,
                    "Type", "Length", "Width", "Cfm", "Rotate");

                PromptResult res = ed.Drag(jig);

                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            _ahuType = (AirUnitType)(((int)_ahuType + 1) % 3);
                            // أبعاد افتراضية واقعية عند التبديل بين AHU و FAHU و FCU
                            if (_ahuType == AirUnitType.AHU) { _ahuLen = 3600; _ahuWid = 1800; _ahuCfm = 10000; }
                            else if (_ahuType == AirUnitType.FAHU) { _ahuLen = 3200; _ahuWid = 1600; _ahuCfm = 6000; }
                            else { _ahuLen = 1100; _ahuWid = 650; _ahuCfm = 800; }
                            ed.WriteMessage($"\nSwitched unit type to: {_ahuType}");
                            break;
                        case "Length":
                            _ahuLen = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Unit Length (mm)", _ahuLen, true);
                            break;
                        case "Width":
                            _ahuWid = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Unit Width (mm)", _ahuWid, true);
                            break;
                        case "Cfm":
                            _ahuCfm = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Airflow (CFM)", _ahuCfm, true);
                            break;
                        case "Rotate":
                            _ahuRot = (_ahuRot + 90.0) % 360.0;
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitEquipment(
                    db,
                    $"HVAC_EQ_{_ahuType}_{_ahuLen:0}x{_ahuWid:0}",
                    TerminalsAndEquipBuilder.HvacEquipLayer,
                    _ahuType.ToString(),
                    nextTag,
                    _ahuLen,
                    _ahuWid,
                    _ahuCfm,
                    jig.InsertPoint,
                    _ahuRot,
                    () => TerminalsAndEquipBuilder.BuildAirUnitLocal(_ahuType, _ahuLen, _ahuWid, isPreview: false));

                _ahuCounter++;
            }
        }

        private void CommitEquipment(
            Database db,
            string blockName,
            string layer,
            string typeCode,
            string tagCode,
            double length,
            double width,
            double cfm,
            Point3d insertPt,
            double rotDeg,
            Func<List<Entity>> buildEntities)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, blockName, buildEntities);

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rotDeg * Math.PI / 180.0,
                    Layer = layer
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                TerminalEquipXDataHelper.AttachEquipmentData(tr, db, blkRef, typeCode, tagCode, length, width, cfm);

                // كتابة بيانات الماكينة في الأعلى بحيث لا تتداخل مع خطوط الرسم أو خلوص الصيانة
                double rad = rotDeg * Math.PI / 180.0;
                Vector3d upVec = new Vector3d(-Math.Sin(rad), Math.Cos(rad), 0.0);
                double offset = (width / 2.0) + 240.0;

                var tag = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = insertPt + (upVec * offset),
                    TextHeight = 140.0,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Contents = $"{tagCode}\\P{cfm:0} CFM ({length:0}x{width:0})"
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }
    }
}
