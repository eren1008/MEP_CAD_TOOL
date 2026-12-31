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
using Autodesk.AutoCAD.GraphicsInterface;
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
    public enum FireDetectorType
    {
        SD,  // Optical Smoke Detector
        HD,  // Heat Detector (ROR / Fixed)
        MD,  // Multi-Sensor (Smoke + Heat)
        DSD  // Duct Smoke Detector
    }

    public enum FireModuleType
    {
        CM,  // Control Module
        MM,  // Monitor Module
        ISO  // Fault Isolator Module
    }

    public enum FireNotifType
    {
        SRN, // Siren / Horn-Strobe
        MCP, // Manual Call Point (Break Glass)
        FTJ  // Fire Telephone Jack
    }

    public enum FirePanelType
    {
        FACP, // Main Fire Alarm Control Panel
        FARP  // Fire Alarm Repeater Panel
    }

    public enum CoDeviceType
    {
        CO,     // Carbon Monoxide Sensor
        NO2,    // Nitrogen Dioxide Sensor
        CONO2,  // Dual CO + NO2 Sensor
        CO_SRN, // CO Warning Siren / Horn-Strobe
        CO_SIGN,// CO Illuminated Evacuation Sign
        CO_CM   // CO Fan Interlock Control Module
    }

    /// <summary>
    /// حفظ بيانات جميع أجهزة وكابلات إنذار الحريق ونظام الـ CO في XData لتوليد الـ Legend والـ BOQ
    /// </summary>
    public static class FireAlarmXDataHelper
    {
        public const string AppName = "HVAC_FA_APP";

        public static void Attach(
            Transaction tr,
            Database db,
            Entity ent,
            string systemCode,   // "FA" or "CO"
            string category,     // "DETECTOR", "PANEL", "MODULE", "NOTIF", "CABLE"
            string typeCode,     // "SD", "HD", "MD", "FACP", "CM", "MM", "SRN", "MCP", "CO", "COCP", etc.
            int loopNo,
            int addressNo,
            string tagText,
            double metricVal)    // coverage m2 or cable length m
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(AppName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = AppName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }

            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, systemCode ?? "FA"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, category ?? "DETECTOR"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, typeCode ?? "SD"),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)loopNo),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)addressNo),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, tagText ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataReal, metricVal)))
            {
                ent.XData = rb;
            }
        }
    }

    /// <summary>
    /// إنشاء طبقات وأشكال بلوكات إنذار الحريق ونظام الـ CO القياسية الواقعية
    /// </summary>
    public static class FireAlarmGeometryBuilder
    {
        public const string FaDetLayer = "FA-DETECTORS";
        public const string FaDevLayer = "FA-DEVICES";
        public const string FaCableLayer = "FA-LOOP-CABLE";
        public const string FaMarkerLayer = "FA-START-END";
        public const string FaTagLayer = "FA-TAG";

        public const string CoSensLayer = "CO-SENSORS";
        public const string CoDevLayer = "CO-DEVICES";
        public const string CoCableLayer = "CO-LOOP-CABLE";
        public const string CoTagLayer = "CO-TAG";

        public static void EnsureLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, FaDetLayer, 1);     // أحمر - حساسات الحريق
                CreateLayer(tr, lt, FaDevLayer, 1);     // أحمر - اللوحة والموديولات والسرينة
                CreateLayer(tr, lt, FaCableLayer, 6);   // ماجنتا - مسار لوب الحريق
                CreateLayer(tr, lt, FaMarkerLayer, 2);  // أصفر - دوائر البداية والنهاية
                CreateLayer(tr, lt, FaTagLayer, 7);     // أبيض - التكويد

                CreateLayer(tr, lt, CoSensLayer, 4);    // سماوي - حساسات CO
                CreateLayer(tr, lt, CoDevLayer, 4);     // سماوي - لوحة وأجهزة CO
                CreateLayer(tr, lt, CoCableLayer, 3);   // أخضر - مسار كابل CO
                CreateLayer(tr, lt, CoTagLayer, 7);     // أبيض - تكويد CO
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
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        // =====================================================================
        // 1. دوائر البداية والنهاية (Start / End Loop Circles)
        // =====================================================================
        public static List<Entity> BuildStartEndCircleLocal(bool isStart, string label, short color, bool isPreview)
        {
            var ents = new List<Entity>();
            double r = 175.0;
            ents.Add(MakeCircle(0, 0, r, isPreview, color));
            ents.Add(MakeCircle(0, 0, r * 0.78, isPreview, color));

            if (isStart)
            {
                // سهم دخول داخل دائرة البداية
                AddArrow(ents, -r * 0.55, 0, r * 0.55, 0, 55.0, isPreview, color);
            }
            else
            {
                // مربع/نقطة إنهاء داخل دائرة النهاية
                AddRect(ents, -60, -60, 60, 60, 14.0, isPreview, color);
            }

            if (!isPreview && !string.IsNullOrEmpty(label))
            {
                AddBlockText(ents, label, 0, r + 95.0, 95.0, color);
            }

            return ents;
        }

        // =====================================================================
        // 2. حساسات إنذار الحريق (SD Smoke / HD Heat / MD Multi / DSD Duct Smoke)
        // =====================================================================
        public static List<Entity> BuildFireDetectorLocal(FireDetectorType type, double covRadiusMm, bool isPreview)
        {
            var ents = new List<Entity>();
            short red = 1;
            double r = 135.0;

            if (type == FireDetectorType.DSD)
            {
                // Duct Smoke Detector (صندوق مستطيل على الصاج + أنبوب سحب عينات)
                AddRect(ents, -190, -110, 190, 110, 12.0, isPreview, red);
                ents.Add(MakeCircle(0, 0, 68.0, isPreview, red));
                ents.Add(MakeThickLine(0, -110, 0, -240, 12.0, isPreview, red));
                if (!isPreview) AddBlockText(ents, "DSD", 0, 0, 68.0, 7);
            }
            else
            {
                // دائرتان متحدتا المركز (رمز الحساس المعتمد)
                ents.Add(MakeCircle(0, 0, r, isPreview, red));
                ents.Add(MakeCircle(0, 0, r * 0.80, isPreview, red));

                if (type == FireDetectorType.SD)
                {
                    if (!isPreview) AddBlockText(ents, "S", 0, 0, 110.0, red);
                    else ents.Add(MakeLine(-55, 0, 55, 0, isPreview, red));
                }
                else if (type == FireDetectorType.HD)
                {
                    // مثلث حراري علوي صغير + حرف H
                    ents.Add(MakeLine(-45, 72, 45, 72, isPreview, red));
                    ents.Add(MakeLine(-45, 72, 0, 108, isPreview, red));
                    ents.Add(MakeLine(45, 72, 0, 108, isPreview, red));
                    if (!isPreview) AddBlockText(ents, "H", 0, -15, 100.0, red);
                }
                else // MD Multi-Sensor
                {
                    ents.Add(MakeLine(-r * 0.56, -r * 0.56, r * 0.56, r * 0.56, isPreview, red));
                    if (!isPreview) AddBlockText(ents, "M", 0, 0, 100.0, red);
                }
            }

            if (covRadiusMm > 200.0)
            {
                var cov = MakeCircle(0, 0, covRadiusMm, isPreview, 8);
                if (!isPreview) cov.ColorIndex = 8;
                ents.Add(cov);
            }

            return ents;
        }

        // =====================================================================
        // 3. لوحة إنذار الحريق الرئيسية FACP / Repeater FARP (تصميم واقعي)
        // =====================================================================
        public static List<Entity> BuildFirePanelLocal(FirePanelType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short red = 1;
            short yel = 2;
            short cyan = 4;

            double hw = type == FirePanelType.FACP ? 420.0 : 320.0;
            double hh = type == FirePanelType.FACP ? 240.0 : 185.0;

            // الهيكل الخارجي للوحة
            AddRect(ents, -hw, -hh, hw, hh, 18.0, isPreview, red);
            AddRect(ents, -hw + 32, -hh + 32, hw - 32, hh - 32, 0.0, isPreview, red);

            // شاشة LCD العلوية اليسرى
            AddRectColored(ents, -hw + 65, 25, 35, hh - 62, 8.0, isPreview, cyan);

            // مؤشرات LED للحالة (Fire / Fault / Power / Supervisory)
            double ledStartX = 90.0;
            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    double lx = ledStartX + c * 68.0;
                    double ly = hh - 88.0 - r * 62.0;
                    if (lx < hw - 55.0)
                        ents.Add(MakeCircleColored(lx, ly, 18.0, isPreview, r == 0 ? red : yel));
                }
            }

            // فاصل منطقة الأزرار والبطاريات
            ents.Add(MakeLine(-hw + 32, -20, hw - 32, -20, isPreview, red));

            // أزرار التحكم السفلية (Acknowledge / Silence / Reset / Evacuate)
            for (int b = 0; b < 4; b++)
            {
                double bx = -hw + 95 + b * 120.0;
                if (bx + 65 < hw - 45)
                    AddRect(ents, bx, -115, bx + 75, -55, 0.0, isPreview, red);
            }

            if (!isPreview)
            {
                string title = type == FirePanelType.FACP ? "FACP" : "FARP";
                AddBlockText(ents, title, -hw + 205, (25 + hh - 62) * 0.5, 82.0, cyan);
                AddBlockText(ents, type == FirePanelType.FACP ? "FIRE ALARM PANEL" : "REPEATER PANEL", 0, -hh + 62, 56.0, 7);
            }

            return ents;
        }

        // =====================================================================
        // 4. موديولات النظام (Control Module CM / Monitor Module MM / Isolator ISO)
        // =====================================================================
        public static List<Entity> BuildFireModuleLocal(FireModuleType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = type == FireModuleType.CM ? (short)2 : type == FireModuleType.MM ? (short)4 : (short)6;
            double h = 135.0;

            AddRect(ents, -h, -h, h, h, 14.0, isPreview, color);
            AddRect(ents, -h + 24, -h + 24, h - 24, h - 24, 0.0, isPreview, color);

            if (type == FireModuleType.CM)
            {
                // سهم خروج أمر تحكم (Relay Output)
                AddArrow(ents, h, 0, h + 115, 0, 38.0, isPreview, color);
                if (!isPreview) AddBlockText(ents, "CM", 0, 0, 88.0, color);
            }
            else if (type == FireModuleType.MM)
            {
                // سهم دخول إشارة مراقبة (Contact Input)
                AddArrow(ents, -(h + 115), 0, -h, 0, 38.0, isPreview, color);
                if (!isPreview) AddBlockText(ents, "MM", 0, 0, 88.0, color);
            }
            else
            {
                // عازل أعطال (Fault Isolator)
                ents.Add(MakeCircle(0, 0, h * 0.72, isPreview, color));
                ents.Add(MakeThickLine(-h, 0, -(h + 75), 0, 10.0, isPreview, color));
                ents.Add(MakeThickLine(h, 0, h + 75, 0, 10.0, isPreview, color));
                if (!isPreview) AddBlockText(ents, "ISO", 0, 0, 74.0, color);
            }

            return ents;
        }

        // =====================================================================
        // 5. السرينة وكاسر الزجاج وتليفون الحريق (Siren / Call Point / Fire Phone)
        // =====================================================================
        public static List<Entity> BuildFireNotifLocal(FireNotifType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short red = 1;

            if (type == FireNotifType.SRN)
            {
                // سرينة + فلاش (Horn / Strobe): جسم السماعة المخروطي + موجات الصوت + ومضات الفلاش
                AddRect(ents, -135, -75, -45, 75, 12.0, isPreview, red);
                ents.Add(MakeThickLine(-45, 75, 95, 145, 14.0, isPreview, red));
                ents.Add(MakeThickLine(-45, -75, 95, -145, 14.0, isPreview, red));
                ents.Add(MakeThickLine(95, -145, 95, 145, 14.0, isPreview, red));

                // أقواس موجات الصوت
                var w1 = new Arc(new Point3d(95, 0, 0), 65.0, -Math.PI / 3.0, Math.PI / 3.0);
                var w2 = new Arc(new Point3d(95, 0, 0), 115.0, -Math.PI / 3.0, Math.PI / 3.0);
                ApplyStyle(w1, isPreview, red);
                ApplyStyle(w2, isPreview, red);
                ents.Add(w1);
                ents.Add(w2);

                // رمز الفلاش العلوي (Strobe)
                AddRect(ents, -105, 75, -15, 135, 8.0, isPreview, 2);
                ents.Add(MakeLine(-60, 145, -60, 195, isPreview, 2));
                ents.Add(MakeLine(-115, 140, -150, 180, isPreview, 2));
                ents.Add(MakeLine(-5, 140, 30, 180, isPreview, 2));
            }
            else if (type == FireNotifType.MCP)
            {
                // كاسر زجاج (Manual Call Point / Break Glass)
                double h = 135.0;
                AddRect(ents, -h, -h, h, h, 16.0, isPreview, red);
                // معين داخلي + خط الكسر المركزي
                ents.Add(MakeLine(0, -100, 100, 0, isPreview, red));
                ents.Add(MakeLine(100, 0, 0, 100, isPreview, red));
                ents.Add(MakeLine(0, 100, -100, 0, isPreview, red));
                ents.Add(MakeLine(-100, 0, 0, -100, isPreview, red));
                ents.Add(MakeThickLine(-55, 0, 55, 0, 14.0, isPreview, red));
                if (!isPreview) AddBlockText(ents, "MCP", 0, -h - 65, 65.0, red);
            }
            else
            {
                // Fire Telephone Jack
                double h = 125.0;
                AddRect(ents, -h, -h, h, h, 12.0, isPreview, red);
                ents.Add(MakeCircle(0, 0, 75.0, isPreview, red));
                if (!isPreview) AddBlockText(ents, "FTJ", 0, 0, 72.0, red);
            }

            return ents;
        }

        // =====================================================================
        // 6. لوحة نظام كشف غاز أول أكسيد الكربون (COCP)
        // =====================================================================
        public static List<Entity> BuildCoPanelLocal(bool isPreview)
        {
            var ents = new List<Entity>();
            short cyan = 4;
            short grn = 3;
            short yel = 2;

            double hw = 380.0;
            double hh = 220.0;
            AddRect(ents, -hw, -hh, hw, hh, 16.0, isPreview, cyan);
            AddRect(ents, -hw + 28, -hh + 28, hw - 28, hh - 28, 0.0, isPreview, cyan);

            // شاشة قراءة تركيز PPM
            AddRectColored(ents, -hw + 60, 20, 40, hh - 55, 8.0, isPreview, grn);

            // مؤشرات تشغيل مراوح السحب (Stage 1 / Stage 2 / Alarm)
            ents.Add(MakeCircleColored(130, 125, 22.0, isPreview, grn));
            ents.Add(MakeCircleColored(215, 125, 22.0, isPreview, yel));
            ents.Add(MakeCircleColored(300, 125, 22.0, isPreview, 1));
            ents.Add(MakeLine(-hw + 28, -18, hw - 28, -18, isPreview, cyan));

            if (!isPreview)
            {
                AddBlockText(ents, "COCP", -hw + 200, (20 + hh - 55) * 0.5, 78.0, grn);
                AddBlockText(ents, "CO GAS CONTROL PANEL", 0, -hh + 68, 56.0, 7);
            }

            return ents;
        }

        // =====================================================================
        // 7. حساسات وأجهزة نظام الـ CO (CO / NO2 / Dual / Siren / Sign / CM)
        // =====================================================================
        public static List<Entity> BuildCoDeviceLocal(CoDeviceType type, double covRadiusMm, bool isPreview)
        {
            var ents = new List<Entity>();
            short cyan = 4;
            short grn = 3;

            if (type == CoDeviceType.CO || type == CoDeviceType.NO2 || type == CoDeviceType.CONO2)
            {
                double r = 155.0;
                // شكل مثمّن/دائري مزدوج مميز لحساسات الغاز
                ents.Add(MakeCircle(0, 0, r, isPreview, cyan));
                AddOctagon(ents, 0, 0, r * 0.82, 10.0, isPreview, grn);
                string lbl = type == CoDeviceType.CO ? "CO" : type == CoDeviceType.NO2 ? "NO2" : "CO/NO2";
                if (!isPreview) AddBlockText(ents, lbl, 0, 0, type == CoDeviceType.CONO2 ? 62.0 : 88.0, cyan);

                if (covRadiusMm > 200.0)
                {
                    var cov = MakeCircle(0, 0, covRadiusMm, isPreview, 8);
                    if (!isPreview) cov.ColorIndex = 8;
                    ents.Add(cov);
                }
            }
            else if (type == CoDeviceType.CO_SRN)
            {
                // سرينة وفلاش تحذير CO
                AddRect(ents, -135, -75, -45, 75, 12.0, isPreview, cyan);
                ents.Add(MakeThickLine(-45, 75, 95, 145, 14.0, isPreview, cyan));
                ents.Add(MakeThickLine(-45, -75, 95, -145, 14.0, isPreview, cyan));
                ents.Add(MakeThickLine(95, -145, 95, 145, 14.0, isPreview, cyan));
                var w1 = new Arc(new Point3d(95, 0, 0), 75.0, -Math.PI / 3.0, Math.PI / 3.0);
                ApplyStyle(w1, isPreview, grn);
                ents.Add(w1);
                if (!isPreview) AddBlockText(ents, "CO", -90, 0, 52.0, grn);
            }
            else if (type == CoDeviceType.CO_SIGN)
            {
                // لوحة تحذير مضيئة: HIGH CO — EVACUATE
                AddRect(ents, -280, -105, 280, 105, 14.0, isPreview, 2);
                AddRect(ents, -250, -78, 250, 78, 0.0, isPreview, cyan);
                ents.Add(MakeLine(-220, 120, -255, 165, isPreview, 2));
                ents.Add(MakeLine(0, 120, 0, 170, isPreview, 2));
                ents.Add(MakeLine(220, 120, 255, 165, isPreview, 2));
                if (!isPreview) AddBlockText(ents, "HIGH CO SIGN", 0, 0, 62.0, 2);
            }
            else // CO_CM
            {
                double h = 135.0;
                AddRect(ents, -h, -h, h, h, 14.0, isPreview, grn);
                AddArrow(ents, h, 0, h + 115, 0, 38.0, isPreview, grn);
                if (!isPreview) AddBlockText(ents, "CO-CM", 0, 0, 66.0, grn);
            }

            return ents;
        }

        // =====================================================================
        // دوال الرسم المساعدة
        // =====================================================================
        private static void AddOctagon(List<Entity> ents, double cx, double cy, double r, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(8);
            for (int i = 0; i < 8; i++)
            {
                double a = (Math.PI / 8.0) + i * (Math.PI / 4.0);
                pl.AddVertexAt(i, new Point2d(cx + r * Math.Cos(a), cy + r * Math.Sin(a)), 0, thick, thick);
            }
            pl.Closed = true;
            ApplyStyle(pl, isPreview, color);
            ents.Add(pl);
        }

        public static void AddArrow(List<Entity> ents, double x1, double y1, double x2, double y2, double headSize, bool isPreview, short color)
        {
            ents.Add(MakeLine(x1, y1, x2, y2, isPreview, color));
            Vector3d dir = new Vector3d(x2 - x1, y2 - y1, 0).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0);
            Point3d tip = new Point3d(x2, y2, 0);
            Point3d b = tip - (dir * headSize);
            Point3d l = b + (perp * (headSize * 0.45));
            Point3d r = b - (perp * (headSize * 0.45));
            ents.Add(MakeLine(tip.X, tip.Y, l.X, l.Y, isPreview, color));
            ents.Add(MakeLine(tip.X, tip.Y, r.X, r.Y, isPreview, color));
        }

        private static void AddRect(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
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

        private static void AddRectColored(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = "0";
            pl.ColorIndex = color;
            ents.Add(pl);
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ApplyStyle(l, isPreview, color);
            return l;
        }

        private static DbPolyline MakeThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0, thick, thick);
            ApplyStyle(pl, isPreview, color);
            return pl;
        }

        private static Circle MakeCircle(double cx, double cy, double r, bool isPreview, short color)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            ApplyStyle(c, isPreview, color);
            return c;
        }

        private static Circle MakeCircleColored(double cx, double cy, double r, bool isPreview, short color)
        {
            return new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r) { Layer = "0", ColorIndex = color };
        }

        private static void AddBlockText(List<Entity> ents, string text, double x, double y, double h, short color)
        {
            ents.Add(new MText
            {
                Layer = "0",
                Location = new Point3d(x, y, 0),
                TextHeight = h,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = color,
                Contents = text
            });
        }

        private static void ApplyStyle(Entity ent, bool isPreview, short color)
        {
            if (isPreview)
            {
                ent.ColorIndex = color;
            }
            else
            {
                ent.Layer = "0";
                ent.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256);
            }
        }
    }

    /// <summary>
    /// محرك التوزيع المنتظم وترتيب مسار اللوب النظيف (Aligned Uniform Grid + Serpentine S-Pattern + Zero-Wrap Cable Routing)
    /// يمنع الالتفاف ودوران الخطوط حول الحساسات ويضمن توزيعاً متماثلاً 100% لأنظمة Fire Alarm و CO
    /// </summary>
    public static class LoopRouteOptimizer
    {
        public static double ManhattanMm(Point2d a, Point2d b) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

        /// <summary>
        /// حساب شبكة توزيع منتظمة ومتماثلة بالكامل (Uniform Balanced Grid) بمحاذاة زاوية الـ Polyline الحقيقية
        /// وبوعي كامل بوحدة الرسم (mm / cm / m):
        /// • عند wallOffsetCm &lt;= 0: توزيع متماثل بمسافة S/2 من الجدران و S منتظمة بين كل الحساسات (معيار NFPA 72 / CO)
        /// • عند wallOffsetCm &gt; 0: توزيع منتظم مع الالتزام بإزاحة الجدار المحددة
        /// </summary>
        public static SprinklerGridCalculation ComputeUniformBalancedGridAligned(
            List<Point2d> poly,
            double maxSpacingXM,
            double maxSpacingYM,
            double wallOffsetCm = 0.0,
            double mmPerDrwUnit = 1.0,
            double? forcedAngleRad = null)
        {
            if (poly == null || poly.Count < 3)
                return new SprinklerGridCalculation();

            double mmPerUnit = mmPerDrwUnit > 1e-6 ? mmPerDrwUnit : 1.0;
            double scale = 1.0 / mmPerUnit; // mm -> drawing units
            double angleRad = forcedAngleRad.HasValue
                ? forcedAngleRad.Value
                : SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(poly);

            double cx = poly.Average(pt0 => pt0.X);
            double cy = poly.Average(pt0 => pt0.Y);
            double cosM = Math.Cos(-angleRad), sinM = Math.Sin(-angleRad);
            double cosP = Math.Cos(angleRad), sinP = Math.Sin(angleRad);

            var localPoly = new List<Point2d>(poly.Count);
            foreach (var p in poly)
            {
                double dx = p.X - cx, dy = p.Y - cy;
                localPoly.Add(new Point2d(dx * cosM - dy * sinM, dx * sinM + dy * cosM));
            }

            SprinklerPolygonCalculator.GetBounds(localPoly, out double minX, out double minY, out double maxX, out double maxY);
            double widthDrw = Math.Max(100.0 * scale, maxX - minX);
            double heightDrw = Math.Max(100.0 * scale, maxY - minY);
            double widthMm = widthDrw * mmPerUnit;
            double heightMm = heightDrw * mmPerUnit;
            double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(localPoly) * (mmPerUnit * mmPerUnit);

            double maxSxDrw = Math.Max(500.0, maxSpacingXM * 1000.0) * scale;
            double maxSyDrw = Math.Max(500.0, maxSpacingYM * 1000.0) * scale;

            int nx, ny;
            double startX, startY, stepXDrw, stepYDrw;
            double wallXDrw, wallYDrw;

            if (wallOffsetCm <= 0.5)
            {
                // التوزيع المتماثل المثالي (Uniform S/2): كل الحساسات متساوية البعد تماماً عن بعضها وعن الجدران
                nx = Math.Max(1, (int)Math.Ceiling(widthDrw / maxSxDrw));
                ny = Math.Max(1, (int)Math.Ceiling(heightDrw / maxSyDrw));
                stepXDrw = widthDrw / nx;
                stepYDrw = heightDrw / ny;
                wallXDrw = stepXDrw * 0.5;
                wallYDrw = stepYDrw * 0.5;
                startX = minX + wallXDrw;
                startY = minY + wallYDrw;
            }
            else
            {
                double offDrw = Math.Max(100.0, wallOffsetCm * 10.0) * scale;
                double effX = widthDrw - 2.0 * offDrw;
                double effY = heightDrw - 2.0 * offDrw;

                if (effX <= 100.0 * scale)
                {
                    nx = 1;
                    stepXDrw = widthDrw;
                    wallXDrw = widthDrw * 0.5;
                    startX = (minX + maxX) * 0.5;
                }
                else
                {
                    nx = Math.Max(2, (int)Math.Ceiling(effX / maxSxDrw) + 1);
                    stepXDrw = effX / (nx - 1);
                    wallXDrw = offDrw;
                    startX = minX + offDrw;
                }

                if (effY <= 100.0 * scale)
                {
                    ny = 1;
                    stepYDrw = heightDrw;
                    wallYDrw = heightDrw * 0.5;
                    startY = (minY + maxY) * 0.5;
                }
                else
                {
                    ny = Math.Max(2, (int)Math.Ceiling(effY / maxSyDrw) + 1);
                    stepYDrw = effY / (ny - 1);
                    wallYDrw = offDrw;
                    startY = minY + offDrw;
                }
            }

            var calc = new SprinklerGridCalculation
            {
                RoomAreaM2 = areaM2,
                BoxWidthM = widthMm / 1000.0,
                BoxHeightM = heightMm / 1000.0,
                WallOffsetXCm = (wallXDrw * mmPerUnit) / 10.0,
                WallOffsetYCm = (wallYDrw * mmPerUnit) / 10.0,
                WallOffsetCm = Math.Min(wallXDrw, wallYDrw) * mmPerUnit / 10.0,
                Cols = nx,
                Rows = ny,
                ActualSxM = nx > 1 ? (stepXDrw * mmPerUnit) / 1000.0 : (widthMm / 1000.0),
                ActualSyM = ny > 1 ? (stepYDrw * mmPerUnit) / 1000.0 : (heightMm / 1000.0)
            };

            long est = (long)nx * ny;
            calc.EstimatedGridCount = est;
            if (est > 15000)
            {
                calc.TooManySprinklers = true;
                return calc;
            }

            Point2d ToWorld(double lx, double ly) =>
                new Point2d(cx + lx * cosP - ly * sinP, cy + lx * sinP + ly * cosP);

            double minEdgeGuard = wallOffsetCm > 0.5
                ? Math.Min(wallXDrw, wallYDrw) * 0.40
                : Math.Min(150.0 * scale, Math.Min(stepXDrw, stepYDrw) * 0.12);

            for (int r = 0; r < ny; r++)
            {
                double ly = startY + (r * stepYDrw);
                var rowPts = new List<Point2d>();

                for (int c = 0; c < nx; c++)
                {
                    double lx = startX + (c * stepXDrw);
                    var lpt = new Point2d(lx, ly);

                    if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(lpt, localPoly) &&
                        SprinklerPolygonCalculator.DistanceToEdgesMm(lpt, localPoly) >= minEdgeGuard)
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
                Point2d ctr = ToWorld((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(ctr, poly))
                    ctr = new Point2d(cx, cy);
                calc.Points.Add(ctr);
                calc.RowGroups.Add(new List<Point2d> { ctr });
                calc.Cols = 1;
                calc.Rows = 1;
            }

            return calc;
        }

        /// <summary>
        /// يرتب نقاط الشبكة المنتظمة بمسار S-Pattern (متعرّج منتظم صفاً بصف أو عموداً بعمود) بدون أي التفاف أو عشوائية
        /// </summary>
        public static List<Point2d> BuildSnakePath(
            SprinklerGridCalculation calc,
            Point3d startPt,
            Point3d endPt,
            double angleRad = 0.0)
        {
            if (calc == null || calc.Points == null || calc.Points.Count == 0)
                return new List<Point2d>();
            return BuildCleanSerpentineOrder(calc.Points, startPt, endPt, angleRad);
        }

        /// <summary>
        /// ترتيب متعرّج منتظم (Serpentine S-Pattern) يجرب الصفوف والأعمدة في اتجاهات الدخول الأربعة ويختار أقصر مسار بلا تقاطع أو التفاف
        /// </summary>
        public static List<Point2d> BuildCleanSerpentineOrder(
            List<Point2d> pts,
            Point3d startPt,
            Point3d endPt,
            double angleRad = 0.0)
        {
            if (pts == null || pts.Count == 0) return new List<Point2d>();
            if (pts.Count == 1) return new List<Point2d> { pts[0] };

            double ux = Math.Cos(angleRad), uy = Math.Sin(angleRad);
            double nx = -uy, ny = ux;

            double ProjU(Point2d ptIn) => ptIn.X * ux + ptIn.Y * uy;
            double ProjN(Point2d ptIn) => ptIn.X * nx + ptIn.Y * ny;
            double RotManh(Point2d ptA, Point2d ptB) => Math.Abs(ProjU(ptA) - ProjU(ptB)) + Math.Abs(ProjN(ptA) - ProjN(ptB));

            Point2d s2 = new Point2d(startPt.X, startPt.Y);
            Point2d e2 = new Point2d(endPt.X, endPt.Y);

            List<List<Point2d>> GroupIntoStrips(bool byRow)
            {
                var tagged = new List<(double Key, double Along, Point2d Pt)>(pts.Count);
                foreach (var pt in pts)
                {
                    double k = byRow ? ProjN(pt) : ProjU(pt);
                    double al = byRow ? ProjU(pt) : ProjN(pt);
                    tagged.Add((k, al, pt));
                }
                tagged.Sort((tA, tB) => tA.Key.CompareTo(tB.Key));

                double minGap = double.MaxValue;
                for (int i = 0; i < tagged.Count - 1; i++)
                {
                    double g = tagged[i + 1].Key - tagged[i].Key;
                    if (g > 1e-2 && g < minGap)
                        minGap = g;
                }
                // نحسب تسامح التجميع كنسبة من أصغر خطوة فعلية بين الصفوف (يدعم mm و cm و m تلقائياً)
                double spanKey = tagged[tagged.Count - 1].Key - tagged[0].Key;
                double tol = minGap < double.MaxValue * 0.5
                    ? Math.Max(minGap * 0.42, spanKey * 0.015)
                    : Math.Max(spanKey * 0.05, 0.2);

                // إذا كانت الفجوة الصغرى مجرد اهتزاز بسيط (< 8% من العرض الكلي) نوسّع قليلاً للعثور على الخطوة الحقيقية
                if (spanKey > 1e-3 && minGap < spanKey * 0.08)
                {
                    double robustGap = double.MaxValue;
                    for (int i = 0; i < tagged.Count - 1; i++)
                    {
                        double g = tagged[i + 1].Key - tagged[i].Key;
                        if (g >= spanKey * 0.08 && g < robustGap)
                            robustGap = g;
                    }
                    if (robustGap < double.MaxValue * 0.5)
                        tol = robustGap * 0.42;
                }

                var strips = new List<(double MeanKey, List<(double Along, Point2d Pt)> Items)>();
                foreach (var item in tagged)
                {
                    if (strips.Count == 0 || Math.Abs(item.Key - strips[strips.Count - 1].MeanKey) > tol)
                    {
                        strips.Add((item.Key, new List<(double Along, Point2d Pt)> { (item.Along, item.Pt) }));
                    }
                    else
                    {
                        var cur = strips[strips.Count - 1];
                        cur.Items.Add((item.Along, item.Pt));
                        double sumK = 0.0;
                        foreach (var sub in cur.Items)
                            sumK += (byRow ? ProjN(sub.Pt) : ProjU(sub.Pt));
                        strips[strips.Count - 1] = (sumK / cur.Items.Count, cur.Items);
                    }
                }

                var outStrips = new List<List<Point2d>>(strips.Count);
                foreach (var st in strips)
                {
                    st.Items.Sort((sA, sB) => sA.Along.CompareTo(sB.Along));
                    var rowPts = new List<Point2d>(st.Items.Count);
                    foreach (var it in st.Items) rowPts.Add(it.Pt);
                    outStrips.Add(rowPts);
                }
                return outStrips;
            }

            List<Point2d> bestOrder = null;
            double bestScore = double.MaxValue;

            for (int mode = 0; mode < 2; mode++)
            {
                var baseStrips = GroupIntoStrips(mode == 0);
                if (baseStrips.Count == 0) continue;

                for (int revStrips = 0; revStrips < 2; revStrips++)
                {
                    var stList = new List<List<Point2d>>(baseStrips);
                    if (revStrips == 1) stList.Reverse();

                    for (int startRev = 0; startRev < 2; startRev++)
                    {
                        var ord = new List<Point2d>(pts.Count);
                        for (int idx = 0; idx < stList.Count; idx++)
                        {
                            bool goRev = (startRev == 1) ? (idx % 2 == 0) : (idx % 2 == 1);
                            if (goRev)
                            {
                                for (int k = stList[idx].Count - 1; k >= 0; k--)
                                    ord.Add(stList[idx][k]);
                            }
                            else
                            {
                                for (int k = 0; k < stList[idx].Count; k++)
                                    ord.Add(stList[idx][k]);
                            }
                        }

                        double cost = RotManh(s2, ord[0]) + RotManh(ord[ord.Count - 1], e2);
                        for (int k = 0; k < ord.Count - 1; k++)
                            cost += RotManh(ord[k], ord[k + 1]);

                        if (cost < bestScore)
                        {
                            bestScore = cost;
                            bestOrder = ord;
                        }
                    }
                }
            }

            return bestOrder ?? new List<Point2d>(pts);
        }

        /// <summary>
        /// يرتب الغرف المتعددة أولاً كوحدات متماسكة ثم يرتب الحساسات داخل كل غرفة بمسار S-Pattern نظيف
        /// (يمنع القفز من غرفة لأخرى والعودة إليها، ويمنع التفاف الكابلات حول الحساسات!)
        /// </summary>
        public static List<Point2d> OptimizeRoomGroupedOrder(
            Point3d startPt,
            List<FireAlarmRoomPlan> rooms,
            Point3d endPt,
            double floorAngleRad = 0.0)
        {
            if (rooms == null || rooms.Count == 0)
                return new List<Point2d>();

            var nonEmpty = rooms.Where(rm => rm != null && rm.Detectors != null && rm.Detectors.Count > 0).ToList();
            if (nonEmpty.Count == 0) return new List<Point2d>();
            if (nonEmpty.Count == 1)
                return BuildCleanSerpentineOrder(nonEmpty[0].Detectors, startPt, endPt, floorAngleRad);

            // 1. ترتيب الغرف حسب مراكزها (Nearest + 2-Opt على الغرف فقط)
            var roomCenters = new List<Point2d>(nonEmpty.Count);
            foreach (var rm in nonEmpty)
            {
                double rx = rm.Detectors.Average(dp0 => dp0.X);
                double ry = rm.Detectors.Average(dp0 => dp0.Y);
                roomCenters.Add(new Point2d(rx, ry));
            }

            var orderedRoomIndices = OrderIndicesShortestPath(
                new Point2d(startPt.X, startPt.Y),
                roomCenters,
                new Point2d(endPt.X, endPt.Y));

            // 2. داخل كل غرفة نرتب الحساسات بمسار S-Pattern نظيف من نقطة الدخول من الغرفة السابقة نحو الغرفة التالية
            var result = new List<Point2d>();
            Point3d curEntry = startPt;

            for (int rIdx = 0; rIdx < orderedRoomIndices.Count; rIdx++)
            {
                var rm = nonEmpty[orderedRoomIndices[rIdx]];
                Point3d nextTarget = (rIdx + 1 < orderedRoomIndices.Count)
                    ? new Point3d(roomCenters[orderedRoomIndices[rIdx + 1]].X, roomCenters[orderedRoomIndices[rIdx + 1]].Y, 0.0)
                    : endPt;

                double rmAng = rm.Polygon != null && rm.Polygon.Count >= 3
                    ? SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(rm.Polygon)
                    : floorAngleRad;

                var rmOrd = BuildCleanSerpentineOrder(rm.Detectors, curEntry, nextTarget, rmAng);
                result.AddRange(rmOrd);
                if (rmOrd.Count > 0)
                {
                    Point2d lastPt = rmOrd[rmOrd.Count - 1];
                    curEntry = new Point3d(lastPt.X, lastPt.Y, 0.0);
                }
            }

            return result;
        }

        private static List<int> OrderIndicesShortestPath(Point2d s2, List<Point2d> pts, Point2d e2)
        {
            int n = pts.Count;
            if (n == 0) return new List<int>();
            if (n == 1) return new List<int> { 0 };

            var remaining = new HashSet<int>();
            for (int i = 0; i < n; i++) remaining.Add(i);

            var order = new List<int>(n);
            Point2d cur = s2;
            while (remaining.Count > 0)
            {
                int bestIdx = -1;
                double bestD = double.MaxValue;
                foreach (int idx in remaining)
                {
                    double d = ManhattanMm(cur, pts[idx]);
                    if (d < bestD) { bestD = d; bestIdx = idx; }
                }
                order.Add(bestIdx);
                remaining.Remove(bestIdx);
                cur = pts[bestIdx];
            }

            double PathCost(List<int> ord)
            {
                double total = ManhattanMm(s2, pts[ord[0]]);
                for (int k = 0; k < ord.Count - 1; k++)
                    total += ManhattanMm(pts[ord[k]], pts[ord[k + 1]]);
                total += ManhattanMm(pts[ord[ord.Count - 1]], e2);
                return total;
            }

            if (n >= 3 && n <= 120)
            {
                bool improved = true;
                int guard = 0;
                while (improved && guard++ < 40)
                {
                    improved = false;
                    double bestCost = PathCost(order);
                    for (int i = 0; i < n - 1; i++)
                    {
                        for (int j = i + 1; j < n; j++)
                        {
                            var cand = new List<int>(n);
                            for (int a = 0; a < i; a++) cand.Add(order[a]);
                            for (int b = j; b >= i; b--) cand.Add(order[b]);
                            for (int c = j + 1; c < n; c++) cand.Add(order[c]);

                            double cc = PathCost(cand);
                            if (cc + 1e-3 < bestCost)
                            {
                                order = cand;
                                bestCost = cc;
                                improved = true;
                            }
                        }
                    }
                }
            }
            return order;
        }

        /// <summary>
        /// يحافظ على التوافق الخلفي مع بقية الملفات ويستخدم مسار S-Pattern النظيف بدلاً من الترتيب العشوائي الملتف
        /// </summary>
        public static List<Point2d> OptimizeMultiRoomDetectorOrder(
            Point3d startPt,
            List<Point2d> detectors,
            Point3d endPt,
            double angleRad = 0.0)
        {
            return BuildCleanSerpentineOrder(detectors, startPt, endPt, angleRad);
        }

        /// <summary>
        /// يحسب أفضل نقطتي بداية ونهاية تلقائياً على حافة المساحة الإجمالية لتوفير طول كابل اللوب (مع دعم وحدات الرسم)
        /// </summary>
        public static void ComputeOptimalStartAndEnd(
            List<Point2d> floorPoly,
            List<Point2d> detectors,
            out Point3d bestStart,
            out Point3d bestEnd,
            double mmPerDrwUnit = 1.0)
        {
            double sc = mmPerDrwUnit > 1e-6 ? (1.0 / mmPerDrwUnit) : 1.0;
            SprinklerPolygonCalculator.GetBounds(floorPoly, out double minX, out double minY, out double maxX, out double maxY);
            Point2d anchor;
            if (detectors != null && detectors.Count > 0)
            {
                anchor = detectors.OrderBy(det0 => SprinklerPolygonCalculator.DistanceToEdgesMm(det0, floorPoly)).First();
            }
            else
            {
                anchor = new Point2d(minX + 600.0 * sc, (minY + maxY) * 0.5);
            }

            Point2d edgePt = FindClosestBoundaryPoint(anchor, floorPoly);
            Vector2d inward = (anchor - edgePt);
            if (inward.Length > 50.0 * sc)
                edgePt = edgePt + inward.GetNormal() * Math.Min(380.0 * sc, inward.Length * 0.35);

            Vector2d tangent = inward.Length > 5.0 * sc
                ? new Vector2d(-inward.GetNormal().Y, inward.GetNormal().X)
                : new Vector2d(1.0, 0.0);

            bestStart = new Point3d(edgePt.X, edgePt.Y, 0.0);
            Point2d endCand = edgePt + tangent * (700.0 * sc);
            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(endCand, floorPoly))
                endCand = edgePt - tangent * (700.0 * sc);
            bestEnd = new Point3d(endCand.X, endCand.Y, 0.0);
        }

        private static Point2d FindClosestBoundaryPoint(Point2d p, List<Point2d> poly)
        {
            Point2d best = poly[0];
            double bestD = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % poly.Count];
                double dx = b.X - a.X, dy = b.Y - a.Y, lsq = dx * dx + dy * dy;
                double t = lsq < 1e-9 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lsq));
                Point2d c = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = p.GetDistanceTo(c);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        public static double EstimateCableLengthMeters(
            Point3d startPt, List<Point2d> orderedPts, Point3d endPt, double mmPerDrwUnit = 1.0)
        {
            double mmPerUnit = mmPerDrwUnit > 1e-6 ? mmPerDrwUnit : 1.0;
            if (orderedPts == null || orderedPts.Count == 0)
                return ((Math.Abs(startPt.X - endPt.X) + Math.Abs(startPt.Y - endPt.Y)) * mmPerUnit) / 1000.0;

            double totalDrw = 0.0;
            Point3d prev = startPt;
            foreach (Point2d p in orderedPts)
            {
                Point3d cur = new Point3d(p.X, p.Y, 0.0);
                totalDrw += Math.Abs(cur.X - prev.X) + Math.Abs(cur.Y - prev.Y);
                prev = cur;
            }
            totalDrw += Math.Abs(endPt.X - prev.X) + Math.Abs(endPt.Y - prev.Y);
            return (totalDrw * mmPerUnit) / 1000.0;
        }

        private static double PointToSegDist2d(Point2d p, Point2d a, Point2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double lsq = dx * dx + dy * dy;
            if (lsq < 1e-9) return p.GetDistanceTo(a);
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lsq));
            return p.GetDistanceTo(new Point2d(a.X + t * dx, a.Y + t * dy));
        }

        private static bool SegmentsProperlyCross(Point2d a, Point2d b, Point2d c, Point2d d)
        {
            double Cross(Point2d o, Point2d p, Point2d q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
            double d1 = Cross(c, d, a), d2 = Cross(c, d, b);
            double d3 = Cross(a, b, c), d4 = Cross(a, b, d);
            return (((d1 > 1e-5 && d2 < -1e-5) || (d1 < -1e-5 && d2 > 1e-5)) &&
                    ((d3 > 1e-5 && d4 < -1e-5) || (d3 < -1e-5 && d4 > 1e-5)));
        }

        /// <summary>
        /// يرسم مسار كابل اللوب المتعامد النظيف بدون أي التفاف أو دوران حول الحساسات:
        /// • يقص الكابل بدقة عند حافة دائرة كل حساس (لا يدخل فوق النص داخل الحساس أبداً)
        /// • يختار زاوية الكوع (L-Bend) التي لا تمر على أي حساس آخر ولا تتقاطع مع الكابلات المرسومة
        /// • إذا كان خط العودة إلى END سيمر عبر حساسات، يلتف بنظافة من ممر خارجي موازٍ بدون أي تراكب!
        /// </summary>
        public static double DrawAddressableLoopCable(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            Point3d startPt,
            List<Point2d> orderedDetectors,
            Point3d endPt,
            string cableLayer,
            string systemCode,
            int loopNo,
            short arrowColor,
            double mmPerDrwUnit = 1.0,
            double angleRad = 0.0,
            double detectorRadiusMm = 140.0)
        {
            double mmPerUnit = mmPerDrwUnit > 1e-6 ? mmPerDrwUnit : 1.0;
            double sc = 1.0 / mmPerUnit;
            double detTrimDrw = detectorRadiusMm * sc;
            double startEndTrimDrw = 175.0 * sc;
            double cableWidthDrw = 22.0 * sc;
            double colTolDrw = 260.0 * sc;
            double clearCheckDrw = detTrimDrw * 2.05;
            double laneClearDrw = Math.Max(550.0 * sc, detTrimDrw * 3.8);

            double ux = Math.Cos(angleRad), uy = Math.Sin(angleRad);
            double nx = -uy, ny = ux;

            double ProjU(Point2d ptIn) => ptIn.X * ux + ptIn.Y * uy;
            double ProjN(Point2d ptIn) => ptIn.X * nx + ptIn.Y * ny;
            Point2d FromUN(double u, double v) => new Point2d(u * ux + v * nx, u * uy + v * ny);

            var allDets = orderedDetectors ?? new List<Point2d>();
            var nodes = new List<Point2d>(allDets.Count + 2) { new Point2d(startPt.X, startPt.Y) };
            nodes.AddRange(allDets);
            nodes.Add(new Point2d(endPt.X, endPt.Y));

            double uMin = nodes.Min(np0 => ProjU(np0));
            double uMax = nodes.Max(np0 => ProjU(np0));
            double vMin = nodes.Min(np0 => ProjN(np0));
            double vMax = nodes.Max(np0 => ProjN(np0));

            var drawnSegs = new List<(Point2d A, Point2d B)>();

            int ScoreSegment(Point2d segA, Point2d segB, Point2d ignoreA, Point2d ignoreB)
            {
                int penalty = 0;
                double igTol = 40.0 * sc;
                foreach (var d in allDets)
                {
                    if (d.GetDistanceTo(ignoreA) < igTol || d.GetDistanceTo(ignoreB) < igTol)
                        continue;
                    if (PointToSegDist2d(d, segA, segB) < clearCheckDrw)
                        penalty += 100;
                }
                foreach (var seg in drawnSegs)
                {
                    if (SegmentsProperlyCross(segA, segB, seg.A, seg.B))
                        penalty += 25;
                }
                return penalty;
            }

            int ScorePath(List<Point2d> path, Point2d igA, Point2d igB)
            {
                int pen = 0;
                for (int k = 0; k < path.Count - 1; k++)
                    pen += ScoreSegment(path[k], path[k + 1], igA, igB);
                return pen;
            }

            double PathLenDrw(List<Point2d> path)
            {
                double tot = 0.0;
                for (int k = 0; k < path.Count - 1; k++)
                    tot += path[k].GetDistanceTo(path[k + 1]);
                return tot;
            }

            double totalLenDrw = 0.0;

            for (int idx = 0; idx < nodes.Count - 1; idx++)
            {
                Point2d a = nodes[idx];
                Point2d b = nodes[idx + 1];
                if (a.GetDistanceTo(b) < 25.0 * sc) continue;

                double ua = ProjU(a), va = ProjN(a);
                double ub = ProjU(b), vb = ProjN(b);
                double du = Math.Abs(ub - ua), dv = Math.Abs(vb - va);

                List<Point2d> chosenPath = null;

                // 1) إذا كانت النقطتان على نفس الصف أو العمود -> خط مستقيم واحد نظيف بدون أي كسرات!
                if (du <= colTolDrw || dv <= colTolDrw)
                {
                    var straight = new List<Point2d> { a, b };
                    if (ScorePath(straight, a, b) == 0)
                        chosenPath = straight;
                }

                // 2) تجربة كوعين متعامدين نظيفين (L-Bend) مع تجنب المرور على أي حساس أو تقاطع مع خط مرسوم
                if (chosenPath == null)
                {
                    Point2d c1 = FromUN(ub, va);
                    Point2d c2 = FromUN(ua, vb);
                    var p1 = new List<Point2d> { a, c1, b };
                    var p2 = new List<Point2d> { a, c2, b };
                    int s1 = ScorePath(p1, a, b);
                    int s2 = ScorePath(p2, a, b);

                    if (s1 < 100 || s2 < 100)
                    {
                        if (s1 < s2) chosenPath = p1;
                        else if (s2 < s1) chosenPath = p2;
                        else chosenPath = (du >= dv) ? p1 : p2;
                    }
                    else
                    {
                        // 3) إذا كان المسار المباشر يقطع حساسات وسطية (مثلاً خط العودة إلى END): ممر محيطي نظيف خارج الحساسات!
                        var lanes = new List<List<Point2d>>
                        {
                            new List<Point2d> { a, FromUN(ua, vMin - laneClearDrw), FromUN(ub, vMin - laneClearDrw), b },
                            new List<Point2d> { a, FromUN(ua, vMax + laneClearDrw), FromUN(ub, vMax + laneClearDrw), b },
                            new List<Point2d> { a, FromUN(uMin - laneClearDrw, va), FromUN(uMin - laneClearDrw, vb), b },
                            new List<Point2d> { a, FromUN(uMax + laneClearDrw, va), FromUN(uMax + laneClearDrw, vb), b }
                        };

                        double bestMetric = double.MaxValue;
                        foreach (var lp in lanes)
                        {
                            int pen = ScorePath(lp, a, b);
                            double metric = pen * 100000.0 + PathLenDrw(lp);
                            if (metric < bestMetric)
                            {
                                bestMetric = metric;
                                chosenPath = lp;
                            }
                        }
                    }
                }

                // تنظيف النقاط المتكررة أو المتقاربة جداً
                var cleanPts = new List<Point2d> { chosenPath[0] };
                for (int k = 1; k < chosenPath.Count; k++)
                {
                    if (chosenPath[k].GetDistanceTo(cleanPts[cleanPts.Count - 1]) > 15.0 * sc)
                        cleanPts.Add(chosenPath[k]);
                }
                if (cleanPts.Count < 2) continue;

                // تسجيل الأضلاع الأصلية لاكتشاف التقاطع لاحقاً
                for (int k = 0; k < cleanPts.Count - 1; k++)
                    drawnSegs.Add((cleanPts[k], cleanPts[k + 1]));

                // قص طرفي الوصلة عند محيط دائرة الحساس / START / END حتى لا يدخل الكابل داخل رمز الحساس!
                double rStart = (idx == 0) ? startEndTrimDrw : detTrimDrw;
                double rEnd = (idx == nodes.Count - 2) ? startEndTrimDrw : detTrimDrw;

                double dFirst = cleanPts[0].GetDistanceTo(cleanPts[1]);
                if (dFirst > rStart + 15.0 * sc)
                {
                    Vector2d v0 = (cleanPts[1] - cleanPts[0]).GetNormal();
                    cleanPts[0] = cleanPts[0] + v0 * rStart;
                }

                int lastI = cleanPts.Count - 1;
                double dLast = cleanPts[lastI - 1].GetDistanceTo(cleanPts[lastI]);
                if (dLast > rEnd + 15.0 * sc)
                {
                    Vector2d vLast = (cleanPts[lastI] - cleanPts[lastI - 1]).GetNormal();
                    cleanPts[lastI] = cleanPts[lastI] - vLast * rEnd;
                }

                var pl = new DbPolyline(cleanPts.Count);
                double hopLenDrw = 0.0;
                for (int k = 0; k < cleanPts.Count; k++)
                {
                    pl.AddVertexAt(k, cleanPts[k], 0.0, cableWidthDrw, cableWidthDrw);
                    if (k > 0) hopLenDrw += cleanPts[k - 1].GetDistanceTo(cleanPts[k]);
                }
                pl.Layer = cableLayer;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);

                double hopLenM = (hopLenDrw * mmPerUnit) / 1000.0;
                totalLenDrw += hopLenDrw;
                FireAlarmXDataHelper.Attach(
                    tr, db, pl, systemCode, "CABLE",
                    systemCode == "CO" ? "CO_CABLE" : "FA_CABLE",
                    loopNo, 0, $"{systemCode}-LOOP-{loopNo}", hopLenM);

                // رسم سهم اتجاه نظيف على منتصف أطول ضلع في الوصلة فقط (بعيداً عن دوائر الحساسات)
                int bestSegIdx = -1;
                double bestSegLen = 900.0 * sc;
                for (int k = 0; k < cleanPts.Count - 1; k++)
                {
                    double sl = cleanPts[k].GetDistanceTo(cleanPts[k + 1]);
                    if (sl > bestSegLen) { bestSegLen = sl; bestSegIdx = k; }
                }
                if (bestSegIdx >= 0)
                {
                    Point2d sa = cleanPts[bestSegIdx];
                    Point2d sb = cleanPts[bestSegIdx + 1];
                    Point3d mid = new Point3d((sa.X + sb.X) * 0.5, (sa.Y + sb.Y) * 0.5, 0.0);
                    Vector3d dir = new Vector3d(sb.X - sa.X, sb.Y - sa.Y, 0.0).GetNormal();
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                    double hs = 85.0 * sc;
                    Point3d tip = mid + dir * (hs * 0.5);
                    Point3d back = tip - dir * hs;

                    var w1 = new Line(tip, back + perp * (hs * 0.45)) { Layer = cableLayer, ColorIndex = arrowColor };
                    var w2 = new Line(tip, back - perp * (hs * 0.45)) { Layer = cableLayer, ColorIndex = arrowColor };
                    space.AppendEntity(w1); tr.AddNewlyCreatedDBObject(w1, true);
                    space.AppendEntity(w2); tr.AddNewlyCreatedDBObject(w2, true);
                }
            }

            return (totalLenDrw * mmPerUnit) / 1000.0;
        }
    }

    // =========================================================================
    // نافذة WPF التفاعلية لتوزيع إنذار الحريق (Auto Fire Alarm Addressable)
    // =========================================================================
    public class AutoFireAlarmDialog : Window
    {
        private readonly List<Point2d> _poly;
        private readonly Point3d _startPt;
        private readonly Point3d _endPt;

        private readonly ComboBox _cmbActivity;
        private readonly ComboBox _cmbDetType;
        private readonly TextBox _txtOffsetCm;
        private readonly TextBox _txtTargetArea;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtLoopNo;
        private readonly TextBox _txtStartAddr;

        private readonly CheckBox _chkDrawCable;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkSummary;

        private readonly TextBlock _lblRoom;
        private readonly TextBlock _lblCount;
        private readonly TextBlock _lblSpacing;
        private readonly TextBlock _lblCoding;
        private readonly TextBlock _lblCable;

        private bool _updating;

        public FireDetectorType SelectedDetectorType { get; private set; }
        public string ActivityLabel { get; private set; } = "Offices / General";
        public double WallOffsetCm { get; private set; }
        public int LoopNumber { get; private set; }
        public int StartAddress { get; private set; }
        public bool DrawLoopCable { get; private set; }
        public bool ShowCoverageCircles { get; private set; }
        public bool InsertSummaryBox { get; private set; }
        public SprinklerGridCalculation LatestCalc { get; private set; }
        public List<Point2d> LatestOrderedPts { get; private set; }

        public AutoFireAlarmDialog(List<Point2d> poly, Point3d startPt, Point3d endPt, int defaultLoop, int defaultStartAddr)
        {
            _poly = poly;
            _startPt = startPt;
            _endPt = endPt;

            Title = "Auto Fire Alarm Addressable Layout (NFPA 72 / SBC 801)";
            Width = 570;
            SizeToContent = SizeToContent.Height;
            MinWidth = 520;
            MaxHeight = Math.Max(640, SystemParameters.WorkArea.Height * 0.90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(26, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(20, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnDraw = new Button
            {
                Content = "Draw Fire Alarm Loop (رسم تلقائي)",
                Width = 250,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(205, 45, 45)),
                Foreground = WpfBrushes.White,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnDraw.Click += OnDrawClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 90,
                Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnDraw);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Addressable Fire Alarm Auto-Layout (توزيع الحساسات ومسار اللوب)",
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 110, 110)),
                Margin = new Thickness(0, 0, 0, 3)
            });

            _lblRoom = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_lblRoom);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbActivity = new ComboBox { Height = 26 };
            _cmbActivity.Items.Add("Offices / Rooms / Corridors (Smoke — 7.5m × 7.5m)");
            _cmbActivity.Items.Add("Open Hall / Retail / High Ceiling (Smoke — 6.5m × 6.5m)");
            _cmbActivity.Items.Add("Kitchen / Mechanical / Generator (Heat — 6.0m × 6.0m)");
            _cmbActivity.Items.Add("Parking / Storage / Multi-Hazard (Multi — 7.0m × 7.0m)");
            _cmbActivity.Items.Add("Custom (مخصص)");
            _cmbActivity.SelectedIndex = 0;
            _cmbActivity.SelectionChanged += OnActivityChanged;
            AddRow(grid, r++, "Room Activity (نوع النشاط):", _cmbActivity);

            _cmbDetType = new ComboBox { Height = 26 };
            _cmbDetType.Items.Add("SD — Optical Smoke Detector (حساس دخان)");
            _cmbDetType.Items.Add("HD — Heat Detector ROR/Fixed (حساس حرارة)");
            _cmbDetType.Items.Add("MD — Multi-Sensor Smoke+Heat (حساس مزدوج)");
            _cmbDetType.SelectedIndex = 0;
            _cmbDetType.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(grid, r++, "Detector Type (نوع الحساس):", _cmbDetType);

            _txtOffsetCm = MakeBox("100");
            AddRow(grid, r++, "Wall Offset from Polyline (cm):", _txtOffsetCm);

            var fitPanel = new DockPanel();
            var btnFit = new Button
            {
                Content = "Auto-Fit",
                Width = 75,
                Height = 25,
                Margin = new Thickness(6, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(50, 115, 185)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0)
            };
            DockPanel.SetDock(btnFit, Dock.Right);
            btnFit.Click += OnAutoFitClick;
            _txtTargetArea = MakeBox("56.0");
            fitPanel.Children.Add(btnFit);
            fitPanel.Children.Add(_txtTargetArea);
            AddRow(grid, r++, "Target Coverage / Detector (m²):", fitPanel);

            _txtMaxSx = MakeBox("7.50");
            AddRow(grid, r++, "Max Spacing X (m):", _txtMaxSx);

            _txtMaxSy = MakeBox("7.50");
            AddRow(grid, r++, "Max Spacing Y (m):", _txtMaxSy);

            _txtLoopNo = MakeBox(defaultLoop.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Addressable Loop # (رقم اللوب):", _txtLoopNo);

            _txtStartAddr = MakeBox(defaultStartAddr.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Starting Device Address (أول رقم):", _txtStartAddr);

            root.Children.Add(grid);

            _chkDrawCable = MakeChk("Draw Loop Routing Cable (Start Circle → Detectors → End Circle)", true);
            _chkCoverage = MakeChk("Show Detector Coverage Circles", false);
            _chkSummary = MakeChk("Insert Room Summary Box next to Zone", true);
            root.Children.Add(_chkDrawCable);
            root.Children.Add(_chkCoverage);
            root.Children.Add(_chkSummary);

            var resBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(36, 42, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 90, 110)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 8, 0, 2)
            };

            var resStack = new StackPanel();
            resStack.Children.Add(new TextBlock
            {
                Text = "Live Addressable Loop Preview (المعاينة قبل الرسم)",
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _lblCount = MakeRes(13.5, FontWeights.Bold, WpfBrushes.White);
            _lblSpacing = MakeRes(12.5, FontWeights.Normal, new WpfSolidColorBrush(WpfColor.FromRgb(210, 230, 250)));
            _lblCoding = MakeRes(12.5, FontWeights.SemiBold, new WpfSolidColorBrush(WpfColor.FromRgb(130, 235, 175)));
            _lblCable = MakeRes(12, FontWeights.Normal, new WpfSolidColorBrush(WpfColor.FromRgb(235, 195, 255)));

            resStack.Children.Add(_lblCount);
            resStack.Children.Add(_lblSpacing);
            resStack.Children.Add(_lblCoding);
            resStack.Children.Add(_lblCable);
            resBorder.Child = resStack;
            root.Children.Add(resBorder);

            scroll.Content = root;
            dock.Children.Add(scroll);
            Content = dock;

            foreach (var tb in new[] { _txtOffsetCm, _txtMaxSx, _txtMaxSy, _txtLoopNo, _txtStartAddr })
                tb.TextChanged += (s, e) => RecalculateLive();

            RecalculateLive();
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(31) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
            FontSize = 12, Margin = new Thickness(0, 2, 0, 2)
        };

        private TextBlock MakeRes(double sz, FontWeight fw, WpfBrush br) => new TextBlock
        {
            FontSize = sz, FontWeight = fw, Foreground = br, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2)
        };

        private void OnActivityChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            _updating = true;
            try
            {
                switch (_cmbActivity.SelectedIndex)
                {
                    case 0:
                        ActivityLabel = "Offices / General";
                        _cmbDetType.SelectedIndex = 0; // SD
                        _txtTargetArea.Text = "56.0";
                        _txtMaxSx.Text = "7.50";
                        _txtMaxSy.Text = "7.50";
                        break;
                    case 1:
                        ActivityLabel = "Open Hall / High Ceiling";
                        _cmbDetType.SelectedIndex = 0; // SD
                        _txtTargetArea.Text = "42.0";
                        _txtMaxSx.Text = "6.50";
                        _txtMaxSy.Text = "6.50";
                        break;
                    case 2:
                        ActivityLabel = "Kitchen / Mechanical";
                        _cmbDetType.SelectedIndex = 1; // HD
                        _txtTargetArea.Text = "36.0";
                        _txtMaxSx.Text = "6.00";
                        _txtMaxSy.Text = "6.00";
                        break;
                    case 3:
                        ActivityLabel = "Parking / Storage";
                        _cmbDetType.SelectedIndex = 2; // MD
                        _txtTargetArea.Text = "49.0";
                        _txtMaxSx.Text = "7.00";
                        _txtMaxSy.Text = "7.00";
                        break;
                    default:
                        ActivityLabel = "Custom Zone";
                        break;
                }
            }
            finally { _updating = false; }
            RecalculateLive();
        }

        private void OnAutoFitClick(object sender, RoutedEventArgs e)
        {
            double targetArea = ParseDbl(_txtTargetArea.Text, 56.0);
            double side = Math.Max(2.0, Math.Min(9.1, Math.Sqrt(targetArea)));
            _updating = true;
            _txtMaxSx.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _txtMaxSy.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _updating = false;
            RecalculateLive();
        }

        private void RecalculateLive()
        {
            if (_updating) return;
            double offsetCm = ParseDbl(_txtOffsetCm.Text, 100.0);
            double maxSx = ParseDbl(_txtMaxSx.Text, 7.50);
            double maxSy = ParseDbl(_txtMaxSy.Text, 7.50);
            int loopNo = (int)Math.Max(1, Math.Round(ParseDbl(_txtLoopNo.Text, 1)));
            int startAddr = (int)Math.Max(1, Math.Round(ParseDbl(_txtStartAddr.Text, 1)));
            var detType = (FireDetectorType)Math.Max(0, _cmbDetType.SelectedIndex);

            double polyAng = SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(_poly);
            LatestCalc = LoopRouteOptimizer.ComputeUniformBalancedGridAligned(_poly, maxSx, maxSy, offsetCm, 1.0, polyAng);
            LatestOrderedPts = LoopRouteOptimizer.BuildSnakePath(LatestCalc, _startPt, _endPt, polyAng);
            double estCableM = LoopRouteOptimizer.EstimateCableLengthMeters(_startPt, LatestOrderedPts, _endPt, 1.0);

            var c = LatestCalc;
            _lblRoom.Text = $"Selected Polyline Area: {c.RoomAreaM2:0.00} m²   |   Bounding: {c.BoxWidthM:0.00} m × {c.BoxHeightM:0.00} m";
            _lblCount.Text = $"Detectors: {c.TotalCount} Nos ({detType})   |   Grid: {c.Cols} Cols × {c.Rows} Rows   |   Offset: {offsetCm:0} cm";
            _lblSpacing.Text = $"Exact Spacing: Sx = {c.ActualSxM:0.00} m × Sy = {c.ActualSyM:0.00} m   |   Coverage: {c.CoveragePerSprinklerM2:0.0} m²/det";

            if (c.TotalCount > 0)
            {
                int endAddr = startAddr + c.TotalCount - 1;
                _lblCoding.Text = $"Loop Coding: L{loopNo}-{detType}-{startAddr:00}  →  L{loopNo}-{detType}-{endAddr:00}  (Next Room starts at {endAddr + 1:00})";
            }
            else
            {
                _lblCoding.Text = "Warning: No detectors fit inside boundary — reduce wall offset.";
            }
            _lblCable.Text = $"Estimated Loop Cable Length (Start → End): ~{estCableM:0.0} m";
        }

        private void OnDrawClick(object sender, RoutedEventArgs e)
        {
            SelectedDetectorType = (FireDetectorType)Math.Max(0, _cmbDetType.SelectedIndex);
            WallOffsetCm = ParseDbl(_txtOffsetCm.Text, 100.0);
            LoopNumber = (int)Math.Max(1, Math.Round(ParseDbl(_txtLoopNo.Text, 1)));
            StartAddress = (int)Math.Max(1, Math.Round(ParseDbl(_txtStartAddr.Text, 1)));
            DrawLoopCable = _chkDrawCable.IsChecked == true;
            ShowCoverageCircles = _chkCoverage.IsChecked == true;
            InsertSummaryBox = _chkSummary.IsChecked == true;
            RecalculateLive();
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    // =========================================================================
    // نافذة WPF التفاعلية لتوزيع نظام كشف غاز الـ CO (Auto CO Layout)
    // =========================================================================
    public class AutoCoSystemDialog : Window
    {
        private readonly List<Point2d> _poly;
        private readonly Point3d _startPt;
        private readonly Point3d _endPt;
        private readonly double _mmPerDrwUnit;
        private readonly double _polyAngleRad;

        private readonly ComboBox _cmbPreset;
        private readonly ComboBox _cmbSensorType;
        private readonly TextBox _txtOffsetCm;
        private readonly TextBox _txtTargetArea;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtLoopNo;
        private readonly TextBox _txtStartAddr;

        private readonly CheckBox _chkDrawCable;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkSummary;

        private readonly TextBlock _lblRoom;
        private readonly TextBlock _lblCount;
        private readonly TextBlock _lblSpacing;
        private readonly TextBlock _lblCoding;
        private readonly TextBlock _lblCable;

        private bool _updating;

        public CoDeviceType SelectedSensorType { get; private set; }
        public string ZoneLabel { get; private set; } = "Underground Car Parking";
        public double WallOffsetCm { get; private set; }
        public int LoopNumber { get; private set; }
        public int StartAddress { get; private set; }
        public bool DrawLoopCable { get; private set; }
        public bool ShowCoverageCircles { get; private set; }
        public bool InsertSummaryBox { get; private set; }
        public SprinklerGridCalculation LatestCalc { get; private set; }
        public List<Point2d> LatestOrderedPts { get; private set; }

        public AutoCoSystemDialog(List<Point2d> poly, Point3d startPt, Point3d endPt, int defaultLoop, int defaultStartAddr, double mmPerDrwUnit = 1.0)
        {
            _poly = poly;
            _startPt = startPt;
            _endPt = endPt;
            _mmPerDrwUnit = mmPerDrwUnit > 1e-6 ? mmPerDrwUnit : 1.0;
            _polyAngleRad = SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(poly);

            Title = "Auto CO / NO2 Gas Detection Layout (نظام كشف غاز CO)";
            Width = 570;
            SizeToContent = SizeToContent.Height;
            MinWidth = 520;
            MaxHeight = Math.Max(640, SystemParameters.WorkArea.Height * 0.90);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 30, 36));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(18, 24, 30)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 80, 95)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnDraw = new Button
            {
                Content = "Draw CO Detection Loop (رسم تلقائي)",
                Width = 255,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 150, 130)),
                Foreground = WpfBrushes.White,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnDraw.Click += OnDrawClick;

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 90,
                Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnDraw);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "CO / NO2 Gas Detection Auto-Layout (توزيع حساسات الـ CO)",
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(90, 225, 210)),
                Margin = new Thickness(0, 0, 0, 3)
            });

            _lblRoom = new TextBlock
            {
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_lblRoom);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbPreset = new ComboBox { Height = 26 };
            _cmbPreset.Items.Add("Underground Car Parking — Standard (CO — 15m × 15m)");
            _cmbPreset.Items.Add("Enclosed / High-Traffic Parking (CO — 12m × 12m)");
            _cmbPreset.Items.Add("Loading Bay / Diesel Vehicles (CO/NO2 — 12m × 12m)");
            _cmbPreset.Items.Add("Generator / Boiler / Mechanical Room (CO — 10m × 10m)");
            _cmbPreset.Items.Add("Custom (مخصص)");
            _cmbPreset.SelectedIndex = 0;
            _cmbPreset.SelectionChanged += OnPresetChanged;
            AddRow(grid, r++, "Zone Activity (نوع المنطقة):", _cmbPreset);

            _cmbSensorType = new ComboBox { Height = 26 };
            _cmbSensorType.Items.Add("CO — Carbon Monoxide Sensor (حساس CO)");
            _cmbSensorType.Items.Add("NO2 — Nitrogen Dioxide Sensor (حساس NO2)");
            _cmbSensorType.Items.Add("CO/NO2 — Dual Gas Sensor (حساس مزدوج)");
            _cmbSensorType.SelectedIndex = 0;
            _cmbSensorType.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(grid, r++, "Sensor Type (نوع الحساس):", _cmbSensorType);

            _txtOffsetCm = MakeBox("0");
            AddRow(grid, r++, "Wall Offset cm (0 = منتظم S/2 تلقائي):", _txtOffsetCm);

            var fitPanel = new DockPanel();
            var btnFit = new Button
            {
                Content = "Auto-Fit",
                Width = 75,
                Height = 25,
                Margin = new Thickness(6, 0, 0, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(45, 130, 165)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0)
            };
            DockPanel.SetDock(btnFit, Dock.Right);
            btnFit.Click += OnAutoFitClick;
            _txtTargetArea = MakeBox("225.0");
            fitPanel.Children.Add(btnFit);
            fitPanel.Children.Add(_txtTargetArea);
            AddRow(grid, r++, "Target Coverage / Sensor (m²):", fitPanel);

            _txtMaxSx = MakeBox("15.00");
            AddRow(grid, r++, "Max Spacing X (m):", _txtMaxSx);

            _txtMaxSy = MakeBox("15.00");
            AddRow(grid, r++, "Max Spacing Y (m):", _txtMaxSy);

            _txtLoopNo = MakeBox(defaultLoop.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "CO Loop / Zone # (رقم اللوب):", _txtLoopNo);

            _txtStartAddr = MakeBox(defaultStartAddr.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Starting Sensor Address (أول رقم):", _txtStartAddr);

            root.Children.Add(grid);

            _chkDrawCable = MakeChk("Draw CO Loop Routing Cable (Start Circle → Sensors → End Circle)", true);
            _chkCoverage = MakeChk("Show CO Coverage Radius Circles", false);
            _chkSummary = MakeChk("Insert CO Zone Summary Box next to Zone", true);
            root.Children.Add(_chkDrawCable);
            root.Children.Add(_chkCoverage);
            root.Children.Add(_chkSummary);

            var resBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 42, 50)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 110, 115)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 8, 0, 2)
            };

            var resStack = new StackPanel();
            resStack.Children.Add(new TextBlock
            {
                Text = "Live CO Loop Preview (المعاينة قبل الرسم)",
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _lblCount = MakeRes(13.5, FontWeights.Bold, WpfBrushes.White);
            _lblSpacing = MakeRes(12.5, FontWeights.Normal, new WpfSolidColorBrush(WpfColor.FromRgb(210, 230, 250)));
            _lblCoding = MakeRes(12.5, FontWeights.SemiBold, new WpfSolidColorBrush(WpfColor.FromRgb(115, 235, 185)));
            _lblCable = MakeRes(12, FontWeights.Normal, new WpfSolidColorBrush(WpfColor.FromRgb(145, 225, 255)));

            resStack.Children.Add(_lblCount);
            resStack.Children.Add(_lblSpacing);
            resStack.Children.Add(_lblCoding);
            resStack.Children.Add(_lblCable);
            resBorder.Child = resStack;
            root.Children.Add(resBorder);

            scroll.Content = root;
            dock.Children.Add(scroll);
            Content = dock;

            foreach (var tb in new[] { _txtOffsetCm, _txtMaxSx, _txtMaxSy, _txtLoopNo, _txtStartAddr })
                tb.TextChanged += (s, e) => RecalculateLive();

            RecalculateLive();
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(31) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
            FontSize = 12, Margin = new Thickness(0, 2, 0, 2)
        };

        private TextBlock MakeRes(double sz, FontWeight fw, WpfBrush br) => new TextBlock
        {
            FontSize = sz, FontWeight = fw, Foreground = br, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2)
        };

        private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            _updating = true;
            try
            {
                switch (_cmbPreset.SelectedIndex)
                {
                    case 0:
                        ZoneLabel = "Underground Car Parking";
                        _cmbSensorType.SelectedIndex = 0;
                        _txtTargetArea.Text = "225.0";
                        _txtMaxSx.Text = "15.00";
                        _txtMaxSy.Text = "15.00";
                        break;
                    case 1:
                        ZoneLabel = "Enclosed / High-Traffic Parking";
                        _cmbSensorType.SelectedIndex = 0;
                        _txtTargetArea.Text = "144.0";
                        _txtMaxSx.Text = "12.00";
                        _txtMaxSy.Text = "12.00";
                        break;
                    case 2:
                        ZoneLabel = "Loading Bay / Diesel Zone";
                        _cmbSensorType.SelectedIndex = 2; // CONO2
                        _txtTargetArea.Text = "144.0";
                        _txtMaxSx.Text = "12.00";
                        _txtMaxSy.Text = "12.00";
                        break;
                    case 3:
                        ZoneLabel = "Generator / Mechanical Room";
                        _cmbSensorType.SelectedIndex = 0;
                        _txtTargetArea.Text = "100.0";
                        _txtMaxSx.Text = "10.00";
                        _txtMaxSy.Text = "10.00";
                        break;
                    default:
                        ZoneLabel = "Custom CO Zone";
                        break;
                }
            }
            finally { _updating = false; }
            RecalculateLive();
        }

        private void OnAutoFitClick(object sender, RoutedEventArgs e)
        {
            double targetArea = ParseDbl(_txtTargetArea.Text, 225.0);
            double side = Math.Max(3.0, Math.Min(25.0, Math.Sqrt(targetArea)));
            _updating = true;
            _txtMaxSx.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _txtMaxSy.Text = side.ToString("0.00", CultureInfo.InvariantCulture);
            _updating = false;
            RecalculateLive();
        }

        private void RecalculateLive()
        {
            if (_updating) return;
            double offsetCm = ParseNonNeg(_txtOffsetCm.Text, 0.0);
            double maxSx = ParseDbl(_txtMaxSx.Text, 15.0);
            double maxSy = ParseDbl(_txtMaxSy.Text, 15.0);
            int loopNo = (int)Math.Max(1, Math.Round(ParseDbl(_txtLoopNo.Text, 1)));
            int startAddr = (int)Math.Max(1, Math.Round(ParseDbl(_txtStartAddr.Text, 1)));
            var sensType = (CoDeviceType)Math.Max(0, _cmbSensorType.SelectedIndex);
            string codePrefix = sensType == CoDeviceType.CO ? "CO" : sensType == CoDeviceType.NO2 ? "NO2" : "CONO2";

            LatestCalc = LoopRouteOptimizer.ComputeUniformBalancedGridAligned(_poly, maxSx, maxSy, offsetCm, _mmPerDrwUnit, _polyAngleRad);
            LatestOrderedPts = LoopRouteOptimizer.BuildSnakePath(LatestCalc, _startPt, _endPt, _polyAngleRad);
            double estCableM = LoopRouteOptimizer.EstimateCableLengthMeters(_startPt, LatestOrderedPts, _endPt, _mmPerDrwUnit);

            var c = LatestCalc;
            string offDesc = offsetCm <= 0.5 ? $"Auto S/2 ({c.WallOffsetXCm:0}×{c.WallOffsetYCm:0} cm)" : $"{offsetCm:0} cm";
            _lblRoom.Text = $"Selected Polyline Area: {c.RoomAreaM2:0.00} m²   |   Bounding: {c.BoxWidthM:0.00} m × {c.BoxHeightM:0.00} m";
            _lblCount.Text = $"Sensors: {c.TotalCount} Nos ({codePrefix})   |   Uniform Grid: {c.Cols} Cols × {c.Rows} Rows   |   Wall: {offDesc}";
            _lblSpacing.Text = $"Exact Spacing: Sx = {c.ActualSxM:0.00} m × Sy = {c.ActualSyM:0.00} m   |   Coverage: {c.CoveragePerSprinklerM2:0.0} m²/sensor";

            if (c.TotalCount > 0)
            {
                int endAddr = startAddr + c.TotalCount - 1;
                _lblCoding.Text = $"CO Coding: {codePrefix}-L{loopNo}-{startAddr:00}  →  {codePrefix}-L{loopNo}-{endAddr:00}  (Next Zone starts at {endAddr + 1:00})";
            }
            else
            {
                _lblCoding.Text = "Warning: No sensors fit inside boundary — reduce wall offset.";
            }
            _lblCable.Text = $"Estimated CO Cable Length (Start → End): ~{estCableM:0.0} m";
        }

        private void OnDrawClick(object sender, RoutedEventArgs e)
        {
            SelectedSensorType = (CoDeviceType)Math.Max(0, _cmbSensorType.SelectedIndex);
            WallOffsetCm = ParseNonNeg(_txtOffsetCm.Text, 0.0);
            LoopNumber = (int)Math.Max(1, Math.Round(ParseDbl(_txtLoopNo.Text, 1)));
            StartAddress = (int)Math.Max(1, Math.Round(ParseDbl(_txtStartAddr.Text, 1)));
            DrawLoopCable = _chkDrawCable.IsChecked == true;
            ShowCoverageCircles = _chkCoverage.IsChecked == true;
            InsertSummaryBox = _chkSummary.IsChecked == true;
            RecalculateLive();
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;

        private static double ParseNonNeg(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0) ? v : fb;
    }

    public class FireAlarmRoomPlan
    {
        public int RoomNumber { get; set; }
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();
        public double AreaM2 { get; set; }
        public List<Point2d> Detectors { get; set; } = new List<Point2d>();
    }

    /// <summary>
    /// نافذة إعدادات التوزيع الأوتوماتيكي لإنذار الحريق على مستوى المخطط والغرف المتعددة (10 غرف فأكثر)
    /// </summary>
    public class MultiRoomFireAlarmDialog : Window
    {
        private readonly double _totalFloorAreaM2;
        private readonly ComboBox _cmbActivity;
        private readonly ComboBox _cmbDetType;
        private readonly TextBox _txtRoomCount;
        private readonly TextBox _txtMaxSx;
        private readonly TextBox _txtMaxSy;
        private readonly TextBox _txtLoopNo;
        private readonly TextBox _txtStartAddr;
        private readonly CheckBox _chkAutoStartEnd;
        private readonly CheckBox _chkDrawCable;
        private readonly CheckBox _chkCoverage;
        private readonly CheckBox _chkSummary;

        private bool _updating;

        public FireDetectorType SelectedDetectorType { get; private set; }
        public string ActivityLabel { get; private set; } = "Offices / Rooms";
        public int TargetRoomCount { get; private set; } = 10;
        public double MaxSxM { get; private set; } = 7.50;
        public double MaxSyM { get; private set; } = 7.50;
        public int LoopNumber { get; private set; } = 1;
        public int StartAddress { get; private set; } = 1;
        public bool AutoPlaceStartEnd { get; private set; } = true;
        public bool DrawLoopCable { get; private set; } = true;
        public bool ShowCoverageCircles { get; private set; } = false;
        public bool InsertSummaryBox { get; private set; } = true;

        public MultiRoomFireAlarmDialog(double floorAreaM2, int defLoop, int defStartAddr)
        {
            _totalFloorAreaM2 = floorAreaM2;

            Title = "Auto Fire Alarm Addressable — Multi-Room Loop Designer (NFPA 72)";
            Width = 570;
            SizeToContent = SizeToContent.Height;
            MinWidth = 520;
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
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnStart = new Button
            {
                Content = "Next — Pick Rooms (تحديد الغرف ورسم اللوب)",
                Width = 285,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(205, 45, 45)),
                Foreground = WpfBrushes.White,
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnStart.Click += OnConfirmClick;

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
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnStart);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Multi-Room Addressable Fire Alarm Loop Designer",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 110, 110)),
                Margin = new Thickness(0, 0, 0, 3)
            });
            root.Children.Add(new TextBlock
            {
                Text = $"Overall Space Area: {_totalFloorAreaM2:0.0} m²  —  Select rooms one by one; 1 centered detector is placed if room fits Sx×Sy, or a full grid if larger.",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(245) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _txtRoomCount = MakeBox("10");
            _txtRoomCount.Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 54, 76));
            _txtRoomCount.BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 185, 255));
            _txtRoomCount.FontWeight = FontWeights.Bold;
            AddRow(grid, r++, "Number of Rooms to Pick (عدد الغرف):", _txtRoomCount);

            _cmbActivity = new ComboBox { Height = 26 };
            _cmbActivity.Items.Add("Offices / Rooms / Corridors (Smoke — 7.5m × 7.5m)");
            _cmbActivity.Items.Add("Open Hall / High Ceiling (Smoke — 6.5m × 6.5m)");
            _cmbActivity.Items.Add("Kitchen / Mechanical / Elec. (Heat — 6.0m × 6.0m)");
            _cmbActivity.Items.Add("Parking / Storage (Multi — 7.0m × 7.0m)");
            _cmbActivity.SelectedIndex = 0;
            _cmbActivity.SelectionChanged += OnActivityChanged;
            AddRow(grid, r++, "Occupancy / Activity (النشاط):", _cmbActivity);

            _cmbDetType = new ComboBox { Height = 26 };
            _cmbDetType.Items.Add("SD — Optical Smoke Detector (حساس دخان)");
            _cmbDetType.Items.Add("HD — Heat Detector ROR/Fixed (حساس حرارة)");
            _cmbDetType.Items.Add("MD — Multi-Sensor Smoke+Heat (حساس مزدوج)");
            _cmbDetType.SelectedIndex = 0;
            AddRow(grid, r++, "Detector Type (نوع الحساس):", _cmbDetType);

            _txtMaxSx = MakeBox("7.50");
            AddRow(grid, r++, "Max Coverage Spacing Sx (m):", _txtMaxSx);

            _txtMaxSy = MakeBox("7.50");
            AddRow(grid, r++, "Max Coverage Spacing Sy (m):", _txtMaxSy);

            _txtLoopNo = MakeBox(defLoop.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Addressable Loop # (رقم اللوب):", _txtLoopNo);

            _txtStartAddr = MakeBox(defStartAddr.ToString(CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Starting Device Address (أول عنوان):", _txtStartAddr);

            root.Children.Add(grid);

            _chkAutoStartEnd = MakeChk("Auto-Place START & END Loop Circles at Most Economical Edge (تحديد البداية والنهاية تلقائياً بأفضل مسار موفر)", true);
            _chkDrawCable = MakeChk("Draw Clean Orthogonal Loop Cable Connecting All Rooms (رسم مسار اللوب المنتظم)", true);
            _chkCoverage = MakeChk("Show Detector Coverage Circles", false);
            _chkSummary = MakeChk("Insert Multi-Room Fire Alarm Schedule next to Plan", true);

            root.Children.Add(_chkAutoStartEnd);
            root.Children.Add(_chkDrawCable);
            root.Children.Add(_chkCoverage);
            root.Children.Add(_chkSummary);

            dock.Children.Add(root);
            Content = dock;
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 228, 238)),
            FontSize = 12, Margin = new Thickness(0, 3, 0, 3)
        };

        private void OnActivityChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            _updating = true;
            try
            {
                switch (_cmbActivity.SelectedIndex)
                {
                    case 0: ActivityLabel = "Offices / Rooms"; _cmbDetType.SelectedIndex = 0; _txtMaxSx.Text = "7.50"; _txtMaxSy.Text = "7.50"; break;
                    case 1: ActivityLabel = "Open Hall"; _cmbDetType.SelectedIndex = 0; _txtMaxSx.Text = "6.50"; _txtMaxSy.Text = "6.50"; break;
                    case 2: ActivityLabel = "Kitchen / Mech."; _cmbDetType.SelectedIndex = 1; _txtMaxSx.Text = "6.00"; _txtMaxSy.Text = "6.00"; break;
                    default: ActivityLabel = "Parking / Storage"; _cmbDetType.SelectedIndex = 2; _txtMaxSx.Text = "7.00"; _txtMaxSy.Text = "7.00"; break;
                }
            }
            finally { _updating = false; }
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            TargetRoomCount = Math.Max(1, Math.Min(100, (int)Math.Round(ParseDbl(_txtRoomCount.Text, 10))));
            SelectedDetectorType = (FireDetectorType)Math.Max(0, _cmbDetType.SelectedIndex);
            MaxSxM = ParseDbl(_txtMaxSx.Text, 7.50);
            MaxSyM = ParseDbl(_txtMaxSy.Text, 7.50);
            LoopNumber = (int)Math.Max(1, Math.Round(ParseDbl(_txtLoopNo.Text, 1)));
            StartAddress = (int)Math.Max(1, Math.Round(ParseDbl(_txtStartAddr.Text, 1)));
            AutoPlaceStartEnd = _chkAutoStartEnd.IsChecked == true;
            DrawLoopCable = _chkDrawCable.IsChecked == true;
            ShowCoverageCircles = _chkCoverage.IsChecked == true;
            InsertSummaryBox = _chkSummary.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private static double ParseDbl(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    // =========================================================================
    // جميع أوامر تابة Fire Alarm System & CO Gas Detection
    // =========================================================================
    public class FireAlarmAndCoCommands
    {
        private static readonly Dictionary<int, int> FaNextAddrByLoop = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> CoNextAddrByLoop = new Dictionary<int, int>();
        private static int _lastFaLoop = 1;
        private static int _lastCoLoop = 1;

        private static FireDetectorType _manDetType = FireDetectorType.SD;
        private static FirePanelType _panelType = FirePanelType.FACP;
        private static double _panelRot = 0.0;
        private static int _facpCounter = 1;

        private static FireModuleType _modType = FireModuleType.CM;
        private static double _modRot = 0.0;

        private static FireNotifType _notifType = FireNotifType.SRN;
        private static double _notifRot = 0.0;
        private static int _notifCounter = 1;

        private static double _cocpRot = 0.0;
        private static int _cocpCounter = 1;

        private static CoDeviceType _coDevType = CoDeviceType.CO;
        private static double _coDevRot = 0.0;

        private static int GetNextAddr(Dictionary<int, int> map, int loop) => map.TryGetValue(loop, out int n) ? n : 1;
        private static void SetNextAddr(Dictionary<int, int> map, int loop, int nextVal) => map[loop] = nextVal;

        // =====================================================================
        // 1. AUTO_FIRE_ALARM: تحديد المساحة الإجمالية -> تحديد عدد الغرف -> التقاط Room 1..N -> توزيع ذكي ومسار موفر
        // =====================================================================
        [CommandMethod("AUTO_FIRE_ALARM")]
        public void RunAutoFireAlarmLayout()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            // 1. أولاً: تحديد Polyline للمساحة الإجمالية للمكان
            var peoFloor = new PromptEntityOptions("\nStep 1 — Select overall Floor / Zone Polyline (المساحة الإجمالية للمكان): ");
            peoFloor.SetRejectMessage("\nPlease select a closed Polyline (PLINE / RECTANG).");
            peoFloor.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
            PromptEntityResult perFloor = ed.GetEntity(peoFloor);
            if (perFloor.Status != PromptStatus.OK) return;

            List<Point2d> floorPoly;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DbPolyline pl = (DbPolyline)tr.GetObject(perFloor.ObjectId, OpenMode.ForRead);
                if (pl.NumberOfVertices < 3)
                {
                    ed.WriteMessage("\nPolyline must have at least 3 vertices.");
                    return;
                }
                floorPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                tr.Commit();
            }

            SprinklerPolygonCalculator.GetBounds(floorPoly, out double fMinX, out double fMinY, out double fMaxX, out double fMaxY);
            double floorSpan = Math.Max(fMaxX - fMinX, fMaxY - fMinY);
            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride, floorSpan);

            double floorAreaM2 = SprinklerPolygonCalculator.ComputeAreaM2(floorPoly) * (units.MmPerDrawingUnit * units.MmPerDrawingUnit);
            if (floorAreaM2 < 0.5)
            {
                ed.WriteMessage("\nSelected polyline area is too small (< 0.5 m²).");
                return;
            }

            double floorAngleRad = SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(floorPoly);

            // 2. فتح نافذة تحديد عدد الغرف ونوع الحساسات والمسافات
            int defAddr = GetNextAddr(FaNextAddrByLoop, _lastFaLoop);
            var dlg = new MultiRoomFireAlarmDialog(floorAreaM2, _lastFaLoop, defAddr);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            _lastFaLoop = dlg.LoopNumber;
            var rooms = new List<FireAlarmRoomPlan>();
            var allDetectors = new List<Point2d>();

            // 3. التقاط الغرف واحدة تلو الأخرى (Room 1, Room 2, ..., Room N)
            for (int r = 1; r <= dlg.TargetRoomCount; r++)
            {
                var peoRoom = new PromptEntityOptions(
                    $"\nPick Polyline for Room #{r} of {dlg.TargetRoomCount} (or Esc/Enter to distribute across whole zone): ");
                peoRoom.SetRejectMessage("\nPlease select a closed Polyline for the room.");
                peoRoom.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                PromptEntityResult perRoom = ed.GetEntity(peoRoom);
                if (perRoom.Status != PromptStatus.OK)
                    break;

                List<Point2d> roomPoly;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline rpl = (DbPolyline)tr.GetObject(perRoom.ObjectId, OpenMode.ForRead);
                    if (rpl.NumberOfVertices < 3) continue;
                    roomPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(rpl);
                    tr.Commit();
                }

                // توزيع منتظم متماثل (Uniform S/2) بمحاذاة زاوية الغرفة ووحدة الرسم الفعلية
                var calc = LoopRouteOptimizer.ComputeUniformBalancedGridAligned(
                    roomPoly, dlg.MaxSxM, dlg.MaxSyM, wallOffsetCm: 0.0, mmPerDrwUnit: units.MmPerDrawingUnit);
                if (calc.Points.Count == 0) continue;

                rooms.Add(new FireAlarmRoomPlan
                {
                    RoomNumber = r,
                    Polygon = roomPoly,
                    AreaM2 = calc.RoomAreaM2,
                    Detectors = new List<Point2d>(calc.Points)
                });
                allDetectors.AddRange(calc.Points);

                ed.WriteMessage($"\n  -> Room #{r} ({calc.RoomAreaM2:0.0} m²): Placed {calc.Points.Count} {dlg.SelectedDetectorType} detector(s) ({calc.Cols}×{calc.Rows}, {calc.ActualSxM:0.00}m×{calc.ActualSyM:0.00}m).");
            }

            // إذا لم يختر المستخدم غرفاً فرعية (ضغط Enter فوراً)، نوزع شبكة منتظمة متماثلة على كامل المساحة الإجمالية
            if (rooms.Count == 0)
            {
                var fallbackCalc = LoopRouteOptimizer.ComputeUniformBalancedGridAligned(
                    floorPoly, dlg.MaxSxM, dlg.MaxSyM, wallOffsetCm: 0.0, mmPerDrwUnit: units.MmPerDrawingUnit, forcedAngleRad: floorAngleRad);
                rooms.Add(new FireAlarmRoomPlan
                {
                    RoomNumber = 1,
                    Polygon = floorPoly,
                    AreaM2 = fallbackCalc.RoomAreaM2,
                    Detectors = new List<Point2d>(fallbackCalc.Points)
                });
                allDetectors.AddRange(fallbackCalc.Points);
            }

            // 4. تحديد دائرتي Start & End (إما تلقائياً بأفضل مسار موفر أو يدوياً)
            Point3d startPt, endPt;
            if (dlg.AutoPlaceStartEnd)
            {
                LoopRouteOptimizer.ComputeOptimalStartAndEnd(floorPoly, allDetectors, out startPt, out endPt, units.MmPerDrawingUnit);
            }
            else
            {
                var startJig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, "START", 2, isPreview: true),
                    "\nPick Loop START Circle location (مكان دائرة بداية اللوب): ", 0.0);
                if (ed.Drag(startJig).Status != PromptStatus.OK) return;
                startPt = startJig.InsertPoint;

                var endJig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, "END", 2, isPreview: true),
                    "\nPick Loop END Circle location (مكان دائرة نهاية اللوب): ", 0.0);
                if (ed.Drag(endJig).Status != PromptStatus.OK) return;
                endPt = endJig.InsertPoint;
            }

            // 5. ترتيب الحساسات بمسار S-Pattern منتظم غرفةً بغرفة بدون أي التفاف أو دوران حول الحساسات
            var orderedDetectors = LoopRouteOptimizer.OptimizeRoomGroupedOrder(startPt, rooms, endPt, floorAngleRad);
            CommitMultiRoomFireAlarm(db, floorPoly, rooms, orderedDetectors, startPt, endPt, dlg, units, floorAngleRad);

            int nextAfter = dlg.StartAddress + orderedDetectors.Count;
            SetNextAddr(FaNextAddrByLoop, dlg.LoopNumber, nextAfter);

            ed.WriteMessage(
                $"\n[Auto Fire Alarm] Complete! {rooms.Count} Room(s), {orderedDetectors.Count} {dlg.SelectedDetectorType} detectors " +
                $"(L{dlg.LoopNumber}-{dlg.SelectedDetectorType}-{dlg.StartAddress:00} to {nextAfter - 1:00} | Units: {units.UnitLabel}).");
        }

        private void CommitMultiRoomFireAlarm(
            Database db,
            List<Point2d> floorPoly,
            List<FireAlarmRoomPlan> rooms,
            List<Point2d> orderedDetectors,
            Point3d startPt,
            Point3d endPt,
            MultiRoomFireAlarmDialog dlg,
            DrawingUnitContext units,
            double floorAngleRad)
        {
            var detType = dlg.SelectedDetectorType;
            int loopNo = dlg.LoopNumber;
            int addr = dlg.StartAddress;
            double covRadiusMm = dlg.ShowCoverageCircles ? Math.Min(dlg.MaxSxM, dlg.MaxSyM) * 500.0 : 0.0;
            double blkScale = units.MmToDrw(1.0);
            Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);

            string detBlkName = $"FA_DET_{detType}_{covRadiusMm:0}";
            string startBlkName = $"FA_LOOP_START_L{loopNo}";
            string endBlkName = $"FA_LOOP_END_L{loopNo}";

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId startId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, startBlkName,
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, $"START L{loopNo}", 2, isPreview: false));
                ObjectId endId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, endBlkName,
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, $"END L{loopNo}", 2, isPreview: false));

                var startRef = new BlockReference(startPt, startId)
                {
                    Layer = FireAlarmGeometryBuilder.FaMarkerLayer,
                    ScaleFactors = blkSc3
                };
                var endRef = new BlockReference(endPt, endId)
                {
                    Layer = FireAlarmGeometryBuilder.FaMarkerLayer,
                    ScaleFactors = blkSc3
                };
                space.AppendEntity(startRef); tr.AddNewlyCreatedDBObject(startRef, true);
                space.AppendEntity(endRef); tr.AddNewlyCreatedDBObject(endRef, true);

                ObjectId detId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, detBlkName,
                    () => FireAlarmGeometryBuilder.BuildFireDetectorLocal(detType, covRadiusMm, isPreview: false));

                double avgCovM2 = dlg.MaxSxM * dlg.MaxSyM;
                int curAddr = addr;
                foreach (Point2d p in orderedDetectors)
                {
                    Point3d pt = new Point3d(p.X, p.Y, 0.0);
                    string codeTag = $"L{loopNo}-{detType}-{curAddr:00}";

                    var blkRef = new BlockReference(pt, detId)
                    {
                        Layer = FireAlarmGeometryBuilder.FaDetLayer,
                        ScaleFactors = blkSc3
                    };
                    space.AppendEntity(blkRef);
                    tr.AddNewlyCreatedDBObject(blkRef, true);

                    FireAlarmXDataHelper.Attach(
                        tr, db, blkRef, "FA", "DETECTOR", detType.ToString(),
                        loopNo, curAddr, codeTag, avgCovM2);

                    var tag = new MText
                    {
                        Layer = FireAlarmGeometryBuilder.FaTagLayer,
                        Location = pt + new Vector3d(0, -175.0 * blkScale, 0),
                        TextHeight = 105.0 * blkScale,
                        Attachment = AttachmentPoint.TopCenter,
                        Contents = codeTag
                    };
                    space.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);

                    curAddr++;
                }

                double cableLenM = 0.0;
                if (dlg.DrawLoopCable)
                {
                    cableLenM = LoopRouteOptimizer.DrawAddressableLoopCable(
                        tr, db, space, startPt, orderedDetectors, endPt,
                        FireAlarmGeometryBuilder.FaCableLayer, "FA", loopNo, 6,
                        units.MmPerDrawingUnit, floorAngleRad, detectorRadiusMm: 135.0);
                }

                if (dlg.InsertSummaryBox)
                {
                    SprinklerPolygonCalculator.GetBounds(floorPoly, out double minX, out double minY, out double maxX, out double maxY);
                    double totalRoomsArea = rooms.Sum(rm => rm.AreaM2);
                    string summary =
                        $"MULTI-ROOM FIRE ALARM LOOP SUMMARY ({dlg.ActivityLabel})\\P" +
                        $"Rooms Covered: {rooms.Count} Rooms (Total {totalRoomsArea:0.0} m² | Units: {units.UnitLabel})\\P" +
                        $"Loop: L{loopNo} | Devices: {orderedDetectors.Count} Nos ({detType})\\P" +
                        $"Addresses: L{loopNo}-{detType}-{addr:00} to L{loopNo}-{detType}-{curAddr - 1:00}\\P" +
                        $"Clean Serpentine Loop Cable: {cableLenM:0.0} m";

                    var mt = new MText
                    {
                        Layer = FireAlarmGeometryBuilder.FaTagLayer,
                        Location = new Point3d(maxX + 450.0 * blkScale, maxY, 0.0),
                        TextHeight = 135.0 * blkScale,
                        Attachment = AttachmentPoint.TopLeft,
                        Contents = summary
                    };
                    space.AppendEntity(mt);
                    tr.AddNewlyCreatedDBObject(mt, true);
                }

                tr.Commit();
            }
        }

        // =====================================================================
        // 2. AUTO_CO_LAYOUT: توزيع حساسات نظام الـ CO المنتظم ومسار اللوب النظيف تلقائياً
        // =====================================================================
        [CommandMethod("AUTO_CO_LAYOUT")]
        public void RunAutoCoSystemLayout()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            var peo = new PromptEntityOptions("\nSelect closed Polyline boundary for CO Gas Detection zone: ");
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
                    ed.WriteMessage("\nPolyline must have at least 3 vertices.");
                    return;
                }
                polyPts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                tr.Commit();
            }

            SprinklerPolygonCalculator.GetBounds(polyPts, out double pMinX, out double pMinY, out double pMaxX, out double pMaxY);
            double polySpan = Math.Max(pMaxX - pMinX, pMaxY - pMinY);
            DrawingUnitContext units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride, polySpan);
            double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(polyPts) * (units.MmPerDrawingUnit * units.MmPerDrawingUnit);

            if (areaM2 < 1.0)
            {
                ed.WriteMessage("\nSelected polyline area is too small.");
                return;
            }

            double polyAngleRad = SprinklerPolygonCalculator.DetectDominantEdgeAngleRad(polyPts);

            var startJig = new FreeBlockPlacementJig(
                () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, "CO-S", 3, isPreview: true),
                "\nPick CO Loop START Circle location (دائرة بداية كابل CO): ",
                0.0);
            if (ed.Drag(startJig).Status != PromptStatus.OK) return;
            Point3d startPt = startJig.InsertPoint;

            var endJig = new FreeBlockPlacementJig(
                () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, "CO-E", 3, isPreview: true),
                "\nPick CO Loop END Circle location (دائرة نهاية كابل CO): ",
                0.0);
            if (ed.Drag(endJig).Status != PromptStatus.OK) return;
            Point3d endPt = endJig.InsertPoint;

            int defAddr = GetNextAddr(CoNextAddrByLoop, _lastCoLoop);
            var dlg = new AutoCoSystemDialog(polyPts, startPt, endPt, _lastCoLoop, defAddr, units.MmPerDrawingUnit);
            if (AcadApp.ShowModalWindow(dlg) != true || dlg.LatestCalc == null || dlg.LatestOrderedPts == null || dlg.LatestOrderedPts.Count == 0)
                return;

            _lastCoLoop = dlg.LoopNumber;
            CommitAutoCoLayout(db, polyPts, startPt, endPt, dlg, units, polyAngleRad);

            int nextAfter = dlg.StartAddress + dlg.LatestOrderedPts.Count;
            SetNextAddr(CoNextAddrByLoop, dlg.LoopNumber, nextAfter);

            ed.WriteMessage(
                $"\n[Auto CO System] Placed {dlg.LatestOrderedPts.Count} {dlg.SelectedSensorType} sensors " +
                $"(Loop {dlg.LoopNumber}, Addr {dlg.StartAddress:00} to {nextAfter - 1:00} | Units: {units.UnitLabel}).");
        }

        private void CommitAutoCoLayout(
            Database db,
            List<Point2d> polyPts,
            Point3d startPt,
            Point3d endPt,
            AutoCoSystemDialog dlg,
            DrawingUnitContext units,
            double polyAngleRad)
        {
            var calc = dlg.LatestCalc;
            var ordered = dlg.LatestOrderedPts;
            var sensType = dlg.SelectedSensorType;
            int loopNo = dlg.LoopNumber;
            int addr = dlg.StartAddress;
            string prefix = sensType == CoDeviceType.CO ? "CO" : sensType == CoDeviceType.NO2 ? "NO2" : "CONO2";

            double blkScale = units.MmToDrw(1.0);
            Scale3d blkSc3 = new Scale3d(blkScale, blkScale, blkScale);

            double covRadiusMm = dlg.ShowCoverageCircles
                ? Math.Sqrt(Math.Max(1.0, calc.CoveragePerSprinklerM2) / Math.PI) * 1000.0
                : 0.0;

            string sensBlkName = $"CO_SENS_{sensType}_{covRadiusMm:0}";
            string startBlkName = $"CO_LOOP_START_L{loopNo}";
            string endBlkName = $"CO_LOOP_END_L{loopNo}";

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId startId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, startBlkName,
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(true, $"CO-S L{loopNo}", 3, isPreview: false));
                ObjectId endId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, endBlkName,
                    () => FireAlarmGeometryBuilder.BuildStartEndCircleLocal(false, $"CO-E L{loopNo}", 3, isPreview: false));

                var startRef = new BlockReference(startPt, startId)
                {
                    Layer = FireAlarmGeometryBuilder.CoCableLayer,
                    ScaleFactors = blkSc3
                };
                var endRef = new BlockReference(endPt, endId)
                {
                    Layer = FireAlarmGeometryBuilder.CoCableLayer,
                    ScaleFactors = blkSc3
                };
                space.AppendEntity(startRef);
                tr.AddNewlyCreatedDBObject(startRef, true);
                space.AppendEntity(endRef);
                tr.AddNewlyCreatedDBObject(endRef, true);

                ObjectId sensId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, sensBlkName,
                    () => FireAlarmGeometryBuilder.BuildCoDeviceLocal(sensType, covRadiusMm, isPreview: false));

                int curAddr = addr;
                foreach (Point2d p in ordered)
                {
                    Point3d pt = new Point3d(p.X, p.Y, 0.0);
                    string codeTag = $"{prefix}-L{loopNo}-{curAddr:00}";

                    var blkRef = new BlockReference(pt, sensId)
                    {
                        Layer = FireAlarmGeometryBuilder.CoSensLayer,
                        ScaleFactors = blkSc3
                    };
                    space.AppendEntity(blkRef);
                    tr.AddNewlyCreatedDBObject(blkRef, true);

                    FireAlarmXDataHelper.Attach(
                        tr, db, blkRef, "CO", "DETECTOR", sensType.ToString(),
                        loopNo, curAddr, codeTag, calc.CoveragePerSprinklerM2);

                    var tag = new MText
                    {
                        Layer = FireAlarmGeometryBuilder.CoTagLayer,
                        Location = pt + new Vector3d(0, -195.0 * blkScale, 0),
                        TextHeight = 115.0 * blkScale,
                        Attachment = AttachmentPoint.TopCenter,
                        Contents = codeTag
                    };
                    space.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);

                    curAddr++;
                }

                double cableLenM = 0.0;
                if (dlg.DrawLoopCable)
                {
                    cableLenM = LoopRouteOptimizer.DrawAddressableLoopCable(
                        tr, db, space, startPt, ordered, endPt,
                        FireAlarmGeometryBuilder.CoCableLayer, "CO", loopNo, 3,
                        units.MmPerDrawingUnit, polyAngleRad, detectorRadiusMm: 155.0);
                }

                if (dlg.InsertSummaryBox)
                {
                    SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);
                    string summary =
                        $"CO GAS DETECTION SUMMARY ({dlg.ZoneLabel})\\P" +
                        $"Area: {calc.RoomAreaM2:0.0} m² ({calc.BoxWidthM:0.0}m x {calc.BoxHeightM:0.0}m | Units: {units.UnitLabel})\\P" +
                        $"Loop: L{loopNo} | Sensors: {ordered.Count} Nos ({prefix}) | Grid: {calc.Cols}×{calc.Rows}\\P" +
                        $"Addresses: {prefix}-L{loopNo}-{addr:00} to {prefix}-L{loopNo}-{curAddr - 1:00}\\P" +
                        $"Uniform Spacing: {calc.ActualSxM:0.00}m x {calc.ActualSyM:0.00}m ({calc.CoveragePerSprinklerM2:0.0} m²/sensor)\\P" +
                        $"Clean CO Loop Cable: {cableLenM:0.0} m";

                    var mt = new MText
                    {
                        Layer = FireAlarmGeometryBuilder.CoTagLayer,
                        Location = new Point3d(maxX + 450.0 * blkScale, maxY, 0.0),
                        TextHeight = 140.0 * blkScale,
                        Attachment = AttachmentPoint.TopLeft,
                        Contents = summary
                    };
                    space.AppendEntity(mt);
                    tr.AddNewlyCreatedDBObject(mt, true);
                }

                tr.Commit();
            }
        }

        // =====================================================================
        // 3. أجهزة إنذار الحريق اليدوية: حساس فردي / لوحة FACP / موديولات / سرينة وكاسر زجاج / كابل
        // =====================================================================
        [CommandMethod("INSERT_FA_DETECTOR")]
        public void InsertManualFireDetector()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                int addr = GetNextAddr(FaNextAddrByLoop, _lastFaLoop);
                string tagText = $"L{_lastFaLoop}-{_manDetType}-{addr:00}";

                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildFireDetectorLocal(_manDetType, 0.0, isPreview: true),
                    $"\nPlace Detector [{tagText}] or ",
                    0.0, "Type", "Loop", "Addr");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _manDetType = (FireDetectorType)(((int)_manDetType + 1) % 4);
                    else if (res.StringResult == "Loop")
                        _lastFaLoop = (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Loop #", _lastFaLoop, true));
                    else if (res.StringResult == "Addr")
                        SetNextAddr(FaNextAddrByLoop, _lastFaLoop, (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Device Address #", addr, true)));
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                CommitDeviceBlock(
                    db, $"FA_DET_{_manDetType}_0", FireAlarmGeometryBuilder.FaDetLayer, FireAlarmGeometryBuilder.FaTagLayer,
                    "FA", "DETECTOR", _manDetType.ToString(), _lastFaLoop, addr, tagText, 0.0,
                    jig.InsertPoint, 0.0, -185.0,
                    () => FireAlarmGeometryBuilder.BuildFireDetectorLocal(_manDetType, 0.0, isPreview: false));

                SetNextAddr(FaNextAddrByLoop, _lastFaLoop, addr + 1);
            }
        }

        [CommandMethod("INSERT_FACP")]
        public void InsertFacpPanel()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagText = $"{_panelType}-{_facpCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildFirePanelLocal(_panelType, isPreview: true),
                    $"\nPlace Fire Alarm Panel [{tagText} | Rot {_panelRot:0}°] or ",
                    _panelRot, "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _panelType = _panelType == FirePanelType.FACP ? FirePanelType.FARP : FirePanelType.FACP;
                    else if (res.StringResult == "Rotate")
                        _panelRot = (_panelRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                CommitDeviceBlock(
                    db, $"FA_PANEL_{_panelType}", FireAlarmGeometryBuilder.FaDevLayer, FireAlarmGeometryBuilder.FaTagLayer,
                    "FA", "PANEL", _panelType.ToString(), 0, _facpCounter, tagText, 0.0,
                    jig.InsertPoint, _panelRot, 310.0,
                    () => FireAlarmGeometryBuilder.BuildFirePanelLocal(_panelType, isPreview: false));
                _facpCounter++;
            }
        }

        [CommandMethod("INSERT_FA_MODULE")]
        public void InsertFireModule()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                int addr = GetNextAddr(FaNextAddrByLoop, _lastFaLoop);
                string tagText = $"L{_lastFaLoop}-{_modType}-{addr:00}";

                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildFireModuleLocal(_modType, isPreview: true),
                    $"\nPlace Module [{tagText} | Rot {_modRot:0}°] or ",
                    _modRot, "Type", "Loop", "Addr", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _modType = (FireModuleType)(((int)_modType + 1) % 3);
                    else if (res.StringResult == "Loop")
                        _lastFaLoop = (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Loop #", _lastFaLoop, true));
                    else if (res.StringResult == "Addr")
                        SetNextAddr(FaNextAddrByLoop, _lastFaLoop, (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Module Address #", addr, true)));
                    else if (res.StringResult == "Rotate")
                        _modRot = (_modRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                CommitDeviceBlock(
                    db, $"FA_MOD_{_modType}", FireAlarmGeometryBuilder.FaDevLayer, FireAlarmGeometryBuilder.FaTagLayer,
                    "FA", "MODULE", _modType.ToString(), _lastFaLoop, addr, tagText, 0.0,
                    jig.InsertPoint, _modRot, -195.0,
                    () => FireAlarmGeometryBuilder.BuildFireModuleLocal(_modType, isPreview: false));

                SetNextAddr(FaNextAddrByLoop, _lastFaLoop, addr + 1);
            }
        }

        [CommandMethod("INSERT_FA_NOTIF")]
        public void InsertFireNotification()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                int addr = _notifType == FireNotifType.MCP ? GetNextAddr(FaNextAddrByLoop, _lastFaLoop) : _notifCounter;
                string tagText = _notifType == FireNotifType.MCP
                    ? $"L{_lastFaLoop}-MCP-{addr:00}"
                    : $"{_notifType}-{addr:00}";

                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildFireNotifLocal(_notifType, isPreview: true),
                    $"\nPlace Fire Alarm Device [{tagText} | Rot {_notifRot:0}°] or ",
                    _notifRot, "Type", "Loop", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _notifType = (FireNotifType)(((int)_notifType + 1) % 3);
                    else if (res.StringResult == "Loop")
                        _lastFaLoop = (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Loop #", _lastFaLoop, true));
                    else if (res.StringResult == "Rotate")
                        _notifRot = (_notifRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                CommitDeviceBlock(
                    db, $"FA_NOTIF_{_notifType}", FireAlarmGeometryBuilder.FaDevLayer, FireAlarmGeometryBuilder.FaTagLayer,
                    "FA", "NOTIF", _notifType.ToString(), _lastFaLoop, addr, tagText, 0.0,
                    jig.InsertPoint, _notifRot, -230.0,
                    () => FireAlarmGeometryBuilder.BuildFireNotifLocal(_notifType, isPreview: false));

                if (_notifType == FireNotifType.MCP)
                    SetNextAddr(FaNextAddrByLoop, _lastFaLoop, addr + 1);
                else
                    _notifCounter++;
            }
        }

        // =====================================================================
        // 4. لوحة وأجهزة نظام الـ CO اليدوية
        // =====================================================================
        [CommandMethod("INSERT_CO_PANEL")]
        public void InsertCoPanel()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagText = $"COCP-{_cocpCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildCoPanelLocal(isPreview: true),
                    $"\nPlace CO Control Panel [{tagText} | Rot {_cocpRot:0}°] or ",
                    _cocpRot, "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword && res.StringResult == "Rotate")
                {
                    _cocpRot = (_cocpRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                CommitDeviceBlock(
                    db, "CO_PANEL_COCP", FireAlarmGeometryBuilder.CoDevLayer, FireAlarmGeometryBuilder.CoTagLayer,
                    "CO", "PANEL", "COCP", 0, _cocpCounter, tagText, 0.0,
                    jig.InsertPoint, _cocpRot, 290.0,
                    () => FireAlarmGeometryBuilder.BuildCoPanelLocal(isPreview: false));
                _cocpCounter++;
            }
        }

        [CommandMethod("INSERT_CO_DEVICE")]
        public void InsertCoDevice()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            while (true)
            {
                int addr = GetNextAddr(CoNextAddrByLoop, _lastCoLoop);
                string tagText = $"{_coDevType}-L{_lastCoLoop}-{addr:00}";

                var jig = new FreeBlockPlacementJig(
                    () => FireAlarmGeometryBuilder.BuildCoDeviceLocal(_coDevType, 0.0, isPreview: true),
                    $"\nPlace CO Device [{tagText} | Rot {_coDevRot:0}°] or ",
                    _coDevRot, "Type", "Loop", "Addr", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _coDevType = (CoDeviceType)(((int)_coDevType + 1) % 6);
                    else if (res.StringResult == "Loop")
                        _lastCoLoop = (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter CO Loop #", _lastCoLoop, true));
                    else if (res.StringResult == "Addr")
                        SetNextAddr(CoNextAddrByLoop, _lastCoLoop, (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter CO Address #", addr, true)));
                    else if (res.StringResult == "Rotate")
                        _coDevRot = (_coDevRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                string cat = (_coDevType == CoDeviceType.CO || _coDevType == CoDeviceType.NO2 || _coDevType == CoDeviceType.CONO2)
                    ? "DETECTOR"
                    : _coDevType == CoDeviceType.CO_CM ? "MODULE" : "NOTIF";

                CommitDeviceBlock(
                    db, $"CO_DEV_{_coDevType}", FireAlarmGeometryBuilder.CoDevLayer, FireAlarmGeometryBuilder.CoTagLayer,
                    "CO", cat, _coDevType.ToString(), _lastCoLoop, addr, tagText, 0.0,
                    jig.InsertPoint, _coDevRot, -210.0,
                    () => FireAlarmGeometryBuilder.BuildCoDeviceLocal(_coDevType, 0.0, isPreview: false));

                SetNextAddr(CoNextAddrByLoop, _lastCoLoop, addr + 1);
            }
        }

        // =====================================================================
        // 5. رسم كابلات الربط بين الغرف واللوحات (FA Loop Cable / CO Cable)
        // =====================================================================
        [CommandMethod("DRAW_FA_CABLE")]
        public void DrawFireAlarmCable() { if (!LicenseGuard.EnsureAuthorized()) return; DrawSystemCable("FA", FireAlarmGeometryBuilder.FaCableLayer, _lastFaLoop); }

        [CommandMethod("DRAW_CO_CABLE")]
        public void DrawCoSystemCable() { if (!LicenseGuard.EnsureAuthorized()) return; DrawSystemCable("CO", FireAlarmGeometryBuilder.CoCableLayer, _lastCoLoop); }

        private void DrawSystemCable(string sysCode, string layer, int loopNo)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireAlarmGeometryBuilder.EnsureLayersExist(db);

            PromptPointResult p0 = ed.GetPoint($"\nPick {sysCode} Loop-{loopNo} Cable Start Point: ");
            if (p0.Status != PromptStatus.OK) return;

            var pts = new List<Point2d> { new Point2d(p0.Value.X, p0.Value.Y) };
            Point3d lastPt = p0.Value;

            while (true)
            {
                var ppo = new PromptPointOptions($"\nPick next {sysCode} cable point (or Enter to finish): ")
                {
                    BasePoint = lastPt,
                    UseBasePoint = true,
                    AllowNone = true
                };
                PromptPointResult pr = ed.GetPoint(ppo);
                if (pr.Status != PromptStatus.OK) break;

                pts.Add(new Point2d(pr.Value.X, pr.Value.Y));
                lastPt = pr.Value;
            }

            if (pts.Count < 2) return;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pl = new DbPolyline(pts.Count);
                double lenMm = 0.0;
                for (int i = 0; i < pts.Count; i++)
                {
                    pl.AddVertexAt(i, pts[i], 0.0, 22.0, 22.0);
                    if (i > 0) lenMm += pts[i - 1].GetDistanceTo(pts[i]);
                }
                pl.Layer = layer;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);

                FireAlarmXDataHelper.Attach(
                    tr, db, pl, sysCode, "CABLE",
                    sysCode == "CO" ? "CO_CABLE" : "FA_CABLE",
                    loopNo, 0, $"{sysCode}-L{loopNo}", lenMm / 1000.0);

                tr.Commit();
                ed.WriteMessage($"\n[{sysCode} Cable] Drawn {lenMm / 1000.0:0.0} m on Loop {loopNo}.");
            }
        }

        private void CommitDeviceBlock(
            Database db,
            string blockName,
            string layer,
            string tagLayer,
            string sysCode,
            string cat,
            string typeCode,
            int loopNo,
            int addrNo,
            string tagText,
            double metricVal,
            Point3d insertPt,
            double rotDeg,
            double tagOffsetY,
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

                FireAlarmXDataHelper.Attach(tr, db, blkRef, sysCode, cat, typeCode, loopNo, addrNo, tagText, metricVal);

                var tag = new MText
                {
                    Layer = tagLayer,
                    Location = insertPt + new Vector3d(0, tagOffsetY, 0),
                    TextHeight = 105.0,
                    Attachment = tagOffsetY >= 0 ? AttachmentPoint.BottomCenter : AttachmentPoint.TopCenter,
                    Contents = tagText
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }
    }
}
