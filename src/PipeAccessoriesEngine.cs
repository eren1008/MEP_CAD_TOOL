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
    public enum PipeValveType
    {
        GV,  // Gate Valve / OS&Y
        BFV, // Butterfly Valve
        BV,  // Ball Valve (PPR / Water)
        CV,  // Check Valve / NRV
        PRV, // Pressure Reducing Valve
        STR, // Y-Strainer
        CO,  // Cleanout (PVC Drainage)
        FLG  // Flange / Union Joint
    }

    public enum PipeRiserType
    {
        UP,
        DN
    }

    public enum SprinklerType
    {
        PEND, // Pendent Sprinkler
        UPR,  // Upright Sprinkler
        SW    // Sidewall Sprinkler
    }

    public enum FireEquipType
    {
        FHC,   // Fire Hose Cabinet
        LV,    // Landing Valve
        FBC,   // Fire Breeching Inlet (Siamese)
        FH,    // Outdoor Fire Hydrant (HDPE)
        ZCV,   // Zone Control Valve Assembly
        FPUMP  // Fire Pump Skid
    }

    public enum DrainAccType
    {
        FD,   // Floor Drain
        FT,   // Floor Trap / Gully
        CO,   // Floor Cleanout
        MH,   // Manhole / Inspection Chamber
        GT,   // Grease Trap
        SUMP  // Sump Pit
    }

    public enum WaterAccType
    {
        WM,  // Water Meter
        WH,  // Water Heater
        BP,  // Booster Pump Set
        WT,  // Water Tank
        FIX  // Plumbing Fixture Point
    }

    public static class PipeAccessoryXDataHelper
    {
        public const string AppName = "HVAC_PIPE_ACC_APP";

        public static void Attach(
            Transaction tr,
            Database db,
            BlockReference blkRef,
            string category,
            string typeCode,
            string label,
            double sizeOrLen,
            double widthOrSec)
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
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, category),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, typeCode),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, label),
                new TypedValue((int)DxfCode.ExtendedDataReal, sizeOrLen),
                new TypedValue((int)DxfCode.ExtendedDataReal, widthOrSec)))
            {
                blkRef.XData = rb;
            }
        }
    }

    public static class PipeAccessoriesBuilder
    {
        public const string ValveLayer = "P-PIPE-VALVES";
        public const string FireEqLayer = "P-FIRE-EQ";
        public const string SprinklerLayer = "P-FIRE-SPK";
        public const string DrainAccLayer = "P-DRAIN-ACC";
        public const string WaterAccLayer = "P-WATER-ACC";

        public static void EnsureLayersExist(Database db)
        {
            PipeCatalog.EnsurePipeLayersExist(db);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, ValveLayer, 2);     // Yellow
                CreateLayer(tr, lt, FireEqLayer, 1);    // Red
                CreateLayer(tr, lt, SprinklerLayer, 1); // Red
                CreateLayer(tr, lt, DrainAccLayer, 30); // Orange
                CreateLayer(tr, lt, WaterAccLayer, 5);  // Blue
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
        // 1. المحابس والإكسسوارات التي تركب مباشرة فوق الماسورة (X = محور الماسورة)
        // =====================================================================
        public static List<Entity> BuildValveLocal(PipeValveType type, double od, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = (type == PipeValveType.CO) ? (short)30 : (short)2;

            // مقياس ذكي يضمن وضوح المحبس على مواسير PPR الصغيرة ومواسير الحريق الكبيرة
            double hL = Math.Max(od * 0.90, 85.0);
            double hW = Math.Max(od * 0.70, 55.0);

            switch (type)
            {
                case PipeValveType.GV:
                    // Gate Valve / OS&Y: مثلثين متقابلين (Bowtie) + ذراع وعجلة تشغيل
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeLine(0, 0, 0, hW + 75.0, isPreview, color));
                    ents.Add(MakeThickLine(-45.0, hW + 75.0, 45.0, hW + 75.0, 14.0, isPreview, color));
                    break;

                case PipeValveType.BFV:
                    // Butterfly Valve: Bowtie + دائرة القرص في المنتصف + ذراع بزاوية
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeCircle(0, 0, hW * 0.42, isPreview, color));
                    ents.Add(MakeLine(0, hW * 0.42, 0, hW + 70.0, isPreview, color));
                    ents.Add(MakeLine(0, hW + 70.0, 55.0, hW + 70.0, isPreview, color));
                    break;

                case PipeValveType.BV:
                    // Ball Valve (قياسي لـ PPR): Bowtie + كرة مزدوجة في المنتصف + مقبض
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeCircle(0, 0, hW * 0.36, isPreview, color));
                    ents.Add(MakeCircle(0, 0, hW * 0.16, isPreview, color));
                    ents.Add(MakeLine(0, hW * 0.36, 0, hW + 60.0, isPreview, color));
                    ents.Add(MakeThickLine(0, hW + 60.0, 65.0, hW + 60.0, 12.0, isPreview, color));
                    break;

                case PipeValveType.CV:
                    // Check Valve (NRV): خطين جانبيين + خط مائل + سهم اتجاه السريان (+X)
                    ents.Add(MakeThickLine(-hL, -hW, -hL, hW, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(hL, -hW, hL, hW, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(-hL, hW, hL, -hW, 14.0, isPreview, color));
                    ents.Add(MakeCircle(hL, -hW, 14.0, isPreview, color));
                    AddArrow(ents, -hL * 0.65, hW + 45.0, hL * 0.65, hW + 45.0, 32.0, isPreview, color);
                    break;

                case PipeValveType.PRV:
                    // Pressure Reducing Valve: Bowtie + قبة الديافرام العلوية
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeLine(0, 0, 0, hW + 45.0, isPreview, color));
                    ents.Add(MakeLine(-45.0, hW + 45.0, 45.0, hW + 45.0, isPreview, color));
                    var dome = new Arc(new Point3d(0, hW + 45.0, 0), 45.0, 0.0, Math.PI);
                    ApplyStyle(dome, isPreview, color);
                    ents.Add(dome);
                    break;

                case PipeValveType.STR:
                    // Y-Strainer: مثلث المصفاة السفلي المائل + فلانشات
                    ents.Add(MakeThickLine(-hL, -hW * 0.75, -hL, hW * 0.75, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(hL, -hW * 0.75, hL, hW * 0.75, 10.0, isPreview, color));
                    ents.Add(MakeLine(-hL, 0, hL, 0, isPreview, color));
                    ents.Add(MakeThickLine(0, 0, hL * 0.85, -(hW + 65.0), 14.0, isPreview, color));
                    ents.Add(MakeLine(hL * 0.85 - 28.0, -(hW + 65.0) - 22.0, hL * 0.85 + 28.0, -(hW + 65.0) + 22.0, isPreview, color));
                    break;

                case PipeValveType.CO:
                    // Cleanout (طبة تسليك لمواسير الصرف PVC)
                    double r = Math.Max(od * 0.55, 55.0);
                    ents.Add(MakeCircle(0, 0, r, isPreview, color));
                    ents.Add(MakeThickLine(-r * 0.7, -r * 0.7, r * 0.7, r * 0.7, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(-r * 0.7, r * 0.7, r * 0.7, -r * 0.7, 10.0, isPreview, color));
                    ents.Add(MakeLine(0, r, 0, r + 60.0, isPreview, color));
                    break;

                case PipeValveType.FLG:
                    // Flange / Union / Coupler
                    double gap = 16.0;
                    ents.Add(MakeThickLine(-gap, -hW, -gap, hW, 12.0, isPreview, color));
                    ents.Add(MakeThickLine(gap, -hW, gap, hW, 12.0, isPreview, color));
                    break;
            }

            return ents;
        }

        // =====================================================================
        // 2. رمز صاعد / نازل (Pipe Riser UP / DOWN)
        // =====================================================================
        public static List<Entity> BuildRiserLocal(PipeRiserType type, double od, bool isPreview)
        {
            var ents = new List<Entity>();
            double r = Math.Max(od / 2.0, 50.0);
            short color = 2;

            ents.Add(MakeCircle(0, 0, r, isPreview, color));
            ents.Add(MakeCircle(0, 0, r * 0.78, isPreview, color));

            if (type == PipeRiserType.UP)
            {
                // نصف دائرة مخطط + نقطة مركزية للرمز الصاعد (UP)
                ents.Add(MakeThickLine(-r, 0, r, 0, 10.0, isPreview, color));
                ents.Add(MakeCircle(0, 0, r * 0.22, isPreview, color));
                for (int i = 1; i <= 3; i++)
                {
                    double y = (r * 0.75) * (i / 4.0);
                    double x = Math.Sqrt(Math.Max(1.0, (r * r) - (y * y))) * 0.85;
                    ents.Add(MakeLine(-x, y, x, y, isPreview, color));
                }
            }
            else
            {
                // علامة X كاملة للرمز النازل (DOWN)
                double d = r * 0.707;
                ents.Add(MakeThickLine(-d, -d, d, d, 10.0, isPreview, color));
                ents.Add(MakeThickLine(-d, d, d, -d, 10.0, isPreview, color));
            }

            return ents;
        }

        // =====================================================================
        // 3. رشاشات الحريق (Fire Sprinklers: Pendent / Upright / Sidewall)
        // =====================================================================
        public static List<Entity> BuildSprinklerLocal(SprinklerType type, double coverageRadiusMm, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 1; // أحمر
            double r = 65.0;

            if (type == SprinklerType.PEND)
            {
                // Pendent: دائرة + 4 شرطات محيطية
                ents.Add(MakeCircle(0, 0, r, isPreview, color));
                ents.Add(MakeCircle(0, 0, r * 0.35, isPreview, color));
                ents.Add(MakeLine(-r * 1.45, 0, r * 1.45, 0, isPreview, color));
                ents.Add(MakeLine(0, -r * 1.45, 0, r * 1.45, isPreview, color));
            }
            else if (type == SprinklerType.UPR)
            {
                // Upright: دائرة + مثلث داخلي متجه لأعلى
                ents.Add(MakeCircle(0, 0, r, isPreview, color));
                ents.Add(MakeThickLine(-r * 0.65, -r * 0.45, r * 0.65, -r * 0.45, 10.0, isPreview, color));
                ents.Add(MakeThickLine(-r * 0.65, -r * 0.45, 0, r * 0.75, 10.0, isPreview, color));
                ents.Add(MakeThickLine(r * 0.65, -r * 0.45, 0, r * 0.75, 10.0, isPreview, color));
            }
            else
            {
                // Sidewall: مثلث قذف جانبي + سهم دفع
                ents.Add(MakeThickLine(-r, -r * 0.7, -r, r * 0.7, 12.0, isPreview, color));
                ents.Add(MakeLine(-r, -r * 0.6, r * 0.9, 0, isPreview, color));
                ents.Add(MakeLine(-r, r * 0.6, r * 0.9, 0, isPreview, color));
                AddArrow(ents, r * 0.9, 0, r * 2.6, 0, 35.0, isPreview, color);
            }

            // دائرة نطاق التغطية (اختياري للمراجعة حسب الكود السعودي / NFPA 13)
            if (coverageRadiusMm > 100.0)
            {
                var cov = MakeCircle(0, 0, coverageRadiusMm, isPreview, 8);
                if (!isPreview) cov.ColorIndex = 8;
                ents.Add(cov);
            }

            return ents;
        }

        // =====================================================================
        // 4. معدات الحريق (FHC / Landing Valve / Siamese / Hydrant / ZCV / Fire Pump)
        // =====================================================================
        public static List<Entity> BuildFireEquipLocal(FireEquipType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 1; // أحمر

            switch (type)
            {
                case FireEquipType.FHC:
                    // صندوق حريق (900x300 mm)
                    AddRect(ents, -450, -150, 450, 150, 14.0, isPreview, color);
                    ents.Add(MakeLine(-450, -150, 450, 150, isPreview, color));
                    ents.Add(MakeLine(-450, 150, 450, -150, isPreview, color));
                    ents.Add(MakeCircle(0, 0, 85, isPreview, color));
                    break;

                case FireEquipType.LV:
                    // Landing Valve (2.5")
                    ents.Add(MakeCircle(0, 0, 120, isPreview, color));
                    ents.Add(MakeThickLine(-120, 0, 120, 0, 12.0, isPreview, color));
                    ents.Add(MakeThickLine(0, -120, 0, 120, 12.0, isPreview, color));
                    AddArrow(ents, 120, 0, 260, 0, 45.0, isPreview, color);
                    break;

                case FireEquipType.FBC:
                    // وصلة الدفاع المدني (Siamese Breeching Inlet 2-Way)
                    AddRect(ents, -250, -120, 250, 120, 14.0, isPreview, color);
                    ents.Add(MakeCircle(-110, 0, 70, isPreview, color));
                    ents.Add(MakeCircle(110, 0, 70, isPreview, color));
                    AddArrow(ents, 0, -260, 0, -120, 45.0, isPreview, color);
                    break;

                case FireEquipType.FH:
                    // عسكري حريق خارجي (Fire Hydrant للـ HDPE)
                    ents.Add(MakeCircle(0, 0, 180, isPreview, color));
                    ents.Add(MakeCircle(0, 0, 110, isPreview, color));
                    ents.Add(MakeThickLine(-250, 0, 250, 0, 14.0, isPreview, color));
                    ents.Add(MakeThickLine(0, -250, 0, 250, 14.0, isPreview, color));
                    break;

                case FireEquipType.ZCV:
                    BuildRealisticZcv(ents, isPreview);
                    break;

                case FireEquipType.FPUMP:
                    BuildRealisticFirePumpSet(ents, isPreview);
                    break;
            }

            return ents;
        }

        // =====================================================================
        // 5. إكسسوارات الصرف الصحي (FD / Floor Trap / CO / Manhole / Grease Trap / Sump)
        // =====================================================================
        public static List<Entity> BuildDrainAccLocal(DrainAccType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 30; // برتقالي

            switch (type)
            {
                case DrainAccType.FD:
                    // صفاية أرضية (Floor Drain 150x150)
                    AddRect(ents, -100, -100, 100, 100, 10.0, isPreview, color);
                    ents.Add(MakeCircle(0, 0, 70, isPreview, color));
                    ents.Add(MakeLine(-70, 0, 70, 0, isPreview, color));
                    ents.Add(MakeLine(0, -70, 0, 70, isPreview, color));
                    break;

                case DrainAccType.FT:
                    // سيفون أرضية (Floor Trap 200x200)
                    AddRect(ents, -110, -110, 110, 110, 12.0, isPreview, color);
                    ents.Add(MakeCircle(0, 0, 85, isPreview, color));
                    ents.Add(MakeCircle(0, 0, 40, isPreview, color));
                    break;

                case DrainAccType.CO:
                    // طبة تسليك أرضية (Floor Cleanout)
                    ents.Add(MakeCircle(0, 0, 95, isPreview, color));
                    ents.Add(MakeThickLine(-68, -68, 68, 68, 12.0, isPreview, color));
                    ents.Add(MakeThickLine(-68, 68, 68, -68, 12.0, isPreview, color));
                    break;

                case DrainAccType.MH:
                    // غرفة تفتيش (Manhole / IC 800x800 mm)
                    AddRect(ents, -400, -400, 400, 400, 18.0, isPreview, color);
                    AddRect(ents, -330, -330, 330, 330, 0.0, isPreview, color);
                    ents.Add(MakeCircle(0, 0, 260, isPreview, color));
                    ents.Add(MakeLine(-400, -400, 400, 400, isPreview, color));
                    ents.Add(MakeLine(-400, 400, 400, -400, isPreview, color));
                    break;

                case DrainAccType.GT:
                    // مصيدة شحوم (Grease Trap 1000x600 mm)
                    AddRect(ents, -500, -300, 500, 300, 16.0, isPreview, color);
                    ents.Add(MakeLine(-150, -300, -150, 180, isPreview, color));
                    ents.Add(MakeLine(150, -180, 150, 300, isPreview, color));
                    AddArrow(ents, -420, 0, 420, 0, 60.0, isPreview, color);
                    break;

                case DrainAccType.SUMP:
                    // بيارة رفع بمضختين غاطستين (Sump Pit 1200x1200 mm)
                    AddRect(ents, -600, -600, 600, 600, 18.0, isPreview, color);
                    ents.Add(MakeCircle(-240, 0, 180, isPreview, color));
                    ents.Add(MakeCircle(240, 0, 180, isPreview, color));
                    ents.Add(MakeLine(-600, -600, 600, 600, isPreview, color));
                    break;
            }

            return ents;
        }

        // =====================================================================
        // 6. إكسسوارات ومعدات المياه (Water Meter / Heater / Booster Pump / Tank / Fixture)
        // =====================================================================
        public static List<Entity> BuildWaterAccLocal(WaterAccType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 5; // أزرق

            switch (type)
            {
                case WaterAccType.WM:
                    // عداد مياه (Water Meter)
                    ents.Add(MakeCircle(0, 0, 120, isPreview, color));
                    ents.Add(MakeThickLine(-220, 0, -120, 0, 12.0, isPreview, color));
                    ents.Add(MakeThickLine(120, 0, 220, 0, 12.0, isPreview, color));
                    AddArrow(ents, -70, 0, 75, 0, 35.0, isPreview, color);
                    break;

                case WaterAccType.WH:
                    // سخان مياه كهربائي (Water Heater)
                    ents.Add(MakeCircle(0, 0, 240, isPreview, color));
                    ents.Add(MakeCircle(0, 0, 180, isPreview, color));
                    ents.Add(MakeThickLine(-170, -170, 170, 170, 12.0, isPreview, color));
                    break;

                case WaterAccType.BP:
                    // مجموعة مضخات رفع مياه (Booster Pump Set 1600x900 mm)
                    AddRect(ents, -800, -450, 800, 450, 16.0, isPreview, color);
                    ents.Add(MakeCircle(-350, 0, 180, isPreview, color));
                    ents.Add(MakeCircle(350, 0, 180, isPreview, color));
                    ents.Add(MakeLine(-800, 0, 800, 0, isPreview, color));
                    AddArrow(ents, -150, 0, 180, 0, 60.0, isPreview, color);
                    break;

                case WaterAccType.WT:
                    // خزان مياه (Water Tank 2400x1600 mm)
                    AddRect(ents, -1200, -800, 1200, 800, 20.0, isPreview, color);
                    AddRect(ents, -1080, -680, 1080, 680, 0.0, isPreview, color);
                    ents.Add(MakeLine(-1200, -800, 1200, 800, isPreview, color));
                    ents.Add(MakeLine(-1200, 800, 1200, -800, isPreview, color));
                    break;

                case WaterAccType.FIX:
                    // نقطة تغذية جهاز صحي (WC / Lavatory / Shower Point)
                    ents.Add(MakeCircle(0, 0, 80, isPreview, color));
                    ents.Add(MakeThickLine(-120, 0, 120, 0, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(0, -120, 0, 120, 10.0, isPreview, color));
                    break;
            }

            return ents;
        }

        // =====================================================================
        // دوال الرسم المساعدة
        // =====================================================================
        // =====================================================================
        // رسم واقعي لمجموعة محبس تحكم الدور (NFPA 13 Zone Control Valve Assembly)
        // =====================================================================
        private static void BuildRealisticZcv(List<Entity> ents, bool isPreview)
        {
            short red = 1;
            short yel = 2;
            short gray = 8;
            double hw = 57.0; // DN100 OD ~ 114 mm

            // 1. إطار خارجي متقطع يحدد حدود مجموعة الـ ZCV بالكامل
            AddDashedRect(ents, -790, -560, 790, 315, 70.0, isPreview, gray);

            // 2. جسم الماسورة الرئيسية (خطين بالقطر الحقيقي + خط السنتر)
            double[][] pipeSpans = { new[] { -760.0, -570.0 }, new[] { -350.0, 355.0 }, new[] { 445.0, 760.0 } };
            foreach (var sp in pipeSpans)
            {
                ents.Add(MakeLine(sp[0], hw, sp[1], hw, isPreview, red));
                ents.Add(MakeLine(sp[0], -hw, sp[1], -hw, isPreview, red));
            }
            AddDashedLine(ents, -760, 0, 760, 0, 65.0, isPreview, gray);

            // 3. فلانشات الدخول والخروج + أسهم اتجاه سريان المياه
            foreach (double fx in new[] { -760.0, 760.0 })
            {
                double innerFx = fx < 0 ? fx + 20.0 : fx - 20.0;
                ents.Add(MakeThickLine(fx, -95, fx, 95, 16.0, isPreview, red));
                ents.Add(MakeLine(innerFx, -95, innerFx, 95, isPreview, red));
                ents.Add(MakeLine(fx, 95, innerFx, 95, isPreview, red));
                ents.Add(MakeLine(fx, -95, innerFx, -95, isPreview, red));
            }
            AddArrow(ents, -715, 0, -610, 0, 30.0, isPreview, red);
            AddArrow(ents, 610, 0, 715, 0, 30.0, isPreview, red);

            // 4. محبس OS&Y Gate Valve مع Tamper Switch (OS&Y + TS) عند X = -460
            ents.Add(MakeThickLine(-570, -95, -570, 95, 14.0, isPreview, red));
            ents.Add(MakeThickLine(-350, -95, -350, 95, 14.0, isPreview, red));
            ents.Add(MakeLine(-570, -82, -350, 82, isPreview, red));
            ents.Add(MakeLine(-570, 82, -350, -82, isPreview, red));
            // قوس اليوك (Yoke) والعمود الصاعد (Rising Stem) وعجلة التشغيل (Handwheel)
            ents.Add(MakeLine(-488, 42, -476, 195, isPreview, red));
            ents.Add(MakeLine(-432, 42, -444, 195, isPreview, red));
            ents.Add(MakeThickLine(-460, 0, -460, 265, 14.0, isPreview, red));
            ents.Add(MakeThickLine(-545, 195, -375, 195, 22.0, isPreview, red));
            ents.Add(MakeThickLine(-545, 178, -545, 212, 12.0, isPreview, red));
            ents.Add(MakeThickLine(-375, 178, -375, 212, 12.0, isPreview, red));
            // صندوق حساس المراقبة (Tamper Switch - TS)
            AddRectColored(ents, -425, 105, -345, 160, 8.0, isPreview, yel);
            ents.Add(MakeLineColored(-448, 132, -425, 132, isPreview, yel));

            // 5. وصلات الجروفد (Grooved Couplings) قبل وبعد الحساسات
            foreach (double gx in new[] { -270.0, 210.0 })
            {
                AddRect(ents, gx - 16, -72, gx + 16, 72, 10.0, isPreview, red);
                ents.Add(MakeLine(gx, -72, gx, 72, isPreview, red));
            }

            // 6. عداد قياس الضغط (Pressure Gauge - PG) مع محبس العزل عند X = -150
            ents.Add(MakeLine(-150, hw, -150, 155, isPreview, red));
            ents.Add(MakeThickLine(-178, 105, -122, 105, 10.0, isPreview, red));
            ents.Add(MakeCircle(-150, 205, 50.0, isPreview, red));
            ents.Add(MakeCircle(-150, 205, 38.0, isPreview, red));
            AddArrow(ents, -150, 205, -122, 235, 16.0, isPreview, red);

            // 7. مفتاح سريان المياه (Water Flow Switch - FS) بالريشة الداخلية عند X = +60
            AddRect(ents, 15, -70, 105, 70, 8.0, isPreview, red); // طوق التثبيت (Saddle Clamp)
            ents.Add(MakeThickLine(60, hw, 60, -38, 16.0, isPreview, red)); // ريشة السريان داخل الماسورة
            ents.Add(MakeLine(60, 70, 60, 130, isPreview, red));
            AddRectColored(ents, -15, 130, 135, 235, 12.0, isPreview, yel); // الصندوق الكهربائي
            ents.Add(MakeLineColored(-15, 182, 135, 182, isPreview, yel));
            ents.Add(MakeCircleColored(60, 208, 14.0, isPreview, yel));

            // 8. خط الاختبار والتصريف (Inspector's Test & Drain + Sight Glass + Drain Funnel) عند X = +400
            ents.Add(MakeLine(355, hw, 445, hw, isPreview, red));
            ents.Add(MakeLine(355, -hw, 370, -hw, isPreview, red));
            ents.Add(MakeLine(430, -hw, 445, -hw, isPreview, red));
            ents.Add(MakeLine(370, -hw, 370, -135, isPreview, red));
            ents.Add(MakeLine(430, -hw, 430, -135, isPreview, red));

            // محبس Test & Drain بذراع التشغيل الجانبي
            ents.Add(MakeThickLine(352, -135, 448, -135, 12.0, isPreview, red));
            ents.Add(MakeThickLine(352, -245, 448, -245, 12.0, isPreview, red));
            ents.Add(MakeLine(352, -135, 448, -245, isPreview, red));
            ents.Add(MakeLine(448, -135, 352, -245, isPreview, red));
            ents.Add(MakeThickLine(400, -190, 520, -190, 14.0, isPreview, red));
            ents.Add(MakeCircle(535, -190, 16.0, isPreview, red));

            // زجاجة البيان (Sight Glass)
            AddRect(ents, 368, -345, 432, -245, 8.0, isPreview, red);
            ents.Add(MakeCircle(400, -295, 26.0, isPreview, red));
            ents.Add(MakeLine(382, -313, 418, -277, isPreview, red));

            // ماسورة التصريف وقمع الصرف المفتوح (Air Gap Drain Funnel)
            ents.Add(MakeLine(380, -345, 380, -445, isPreview, red));
            ents.Add(MakeLine(420, -345, 420, -445, isPreview, red));
            ents.Add(MakeThickLine(345, -470, 455, -470, 10.0, isPreview, red));
            ents.Add(MakeLine(345, -470, 382, -530, isPreview, red));
            ents.Add(MakeLine(455, -470, 418, -530, isPreview, red));
            AddArrow(ents, 400, -390, 400, -525, 24.0, isPreview, red);

            // 9. كتابات تعريفية داخلية واضحة لكل مكون (تُضاف في البلوك النهائي)
            if (!isPreview)
            {
                AddBlockLabel(ents, "OS&Y / TS", -460, -145, 58.0, 7);
                AddBlockLabel(ents, "PG", -150, 278, 52.0, 7);
                AddBlockLabel(ents, "FS", 60, 155, 52.0, yel);
                AddBlockLabel(ents, "TEST & DRAIN", 605, -295, 55.0, 7);
                AddBlockLabel(ents, "TO DRAIN", 575, -500, 46.0, gray);
                AddBlockLabel(ents, "ZCV ASSEMBLY", -460, -490, 68.0, 2);
            }
        }

        // =====================================================================
        // رسم واقعي لمجموعة مضخات الحريق الكاملة (NFPA 20: Electric + Diesel + Jockey + Headers + Panels)
        // =====================================================================
        private static void BuildRealisticFirePumpSet(List<Entity> ents, bool isPreview)
        {
            short red = 1;
            short yel = 2;
            short cyan = 4;
            short gray = 8;

            // 1. القاعدة الخرسانية / شاسيه المضخات (Housekeeping Concrete Pad 4160x2840 mm)
            AddRectColored(ents, -2080, -1420, 2080, 1420, 16.0, isPreview, gray);
            AddRectColored(ents, -2020, -1360, 2020, 1360, 0.0, isPreview, gray);

            // 2. هيدر السحب الرئيسي (Suction Header - يسار X = -1680)
            ents.Add(MakeThickLine(-1765, -1080, -1765, 1180, 12.0, isPreview, red));
            ents.Add(MakeThickLine(-1595, -1080, -1595, 1180, 12.0, isPreview, red));
            ents.Add(MakeThickLine(-1795, 1180, -1565, 1180, 18.0, isPreview, red));
            ents.Add(MakeThickLine(-1795, -1080, -1565, -1080, 18.0, isPreview, red));
            AddArrow(ents, -1680, 1340, -1680, 1190, 55.0, isPreview, red); // دخول من خزان الحريق

            // 3. هيدر الطرد الرئيسي (Discharge Header - يمين X = +1320)
            ents.Add(MakeThickLine(1235, -1080, 1235, 1180, 12.0, isPreview, red));
            ents.Add(MakeThickLine(1405, -1080, 1405, 1180, 12.0, isPreview, red));
            ents.Add(MakeThickLine(1205, 1180, 1435, 1180, 18.0, isPreview, red));
            ents.Add(MakeThickLine(1205, -1080, 1435, -1080, 18.0, isPreview, red));
            AddArrow(ents, 1320, 1190, 1320, 1350, 55.0, isPreview, red); // خروج للشبكة

            // فرعة اختبار التدفق (Flow Meter / Test Line) أعلى اليمين
            ents.Add(MakeLine(1405, 1080, 1740, 1080, isPreview, red));
            ents.Add(MakeLine(1405, 990, 1740, 990, isPreview, red));
            AddInlineValve(ents, 1570, 1035, 50, 42, isPreview, red);
            AddArrow(ents, 1740, 1035, 1920, 1035, 45.0, isPreview, red);

            // =================================================================
            // 4. المضخة الكهربائية الرئيسية (Electric Fire Pump - الصف العلوي Y = +720)
            // =================================================================
            double ye = 720.0;
            AddRectColored(ents, -800, ye - 240, 460, ye + 240, 8.0, isPreview, gray); // شاسيه المضخة

            // خط السحب + محبس OS&Y + مسلوب لا مركزي (Eccentric Reducer) + وصلة مرنة
            ents.Add(MakeLine(-1595, ye + 60, -1060, ye + 60, isPreview, red));
            ents.Add(MakeLine(-1595, ye - 60, -1060, ye - 60, isPreview, red));
            AddInlineValve(ents, -1340, ye, 70, 55, isPreview, red);
            ents.Add(MakeLine(-1060, ye + 60, -860, ye + 45, isPreview, red));
            ents.Add(MakeLine(-1060, ye - 60, -860, ye - 45, isPreview, red));
            ents.Add(MakeLine(-860, ye + 45, -720, ye + 45, isPreview, red));
            ents.Add(MakeLine(-860, ye - 45, -720, ye - 45, isPreview, red));

            // جسم الطلمبة الحلزوني (Centrifugal Volute Casing) + الرفاص (Impeller Hub)
            ents.Add(MakeCircle(-540, ye, 185.0, isPreview, red));
            ents.Add(MakeCircle(-540, ye, 130.0, isPreview, red));
            ents.Add(MakeCircle(-540, ye, 55.0, isPreview, red));
            ents.Add(MakeThickLine(-725, ye - 70, -725, ye + 70, 12.0, isPreview, red)); // فلانشة السحب

            // خط الطرد المماسي لأعلى ثم يميناً إلى الهيدر + Check Valve + Gauge + OS&Y
            ents.Add(MakeLine(-600, ye + 175, -600, ye + 350, isPreview, red));
            ents.Add(MakeLine(-480, ye + 175, -480, ye + 250, isPreview, red));
            ents.Add(MakeLine(-600, ye + 350, 1235, ye + 350, isPreview, red));
            ents.Add(MakeLine(-480, ye + 250, 1235, ye + 250, isPreview, red));
            AddInlineCheckValve(ents, 520, ye + 300, 60, 50, isPreview, red);
            ents.Add(MakeLine(730, ye + 350, 730, ye + 408, isPreview, red));
            ents.Add(MakeCircle(730, ye + 445, 36.0, isPreview, red));
            AddInlineValve(ents, 970, ye + 300, 65, 52, isPreview, red);

            // الكوبلنج (Shaft Coupling Guard)
            AddRect(ents, -355, ye - 55, -205, ye + 55, 10.0, isPreview, red);
            ents.Add(MakeLine(-355, ye, -205, ye, isPreview, red));
            ents.Add(MakeLine(-280, ye - 55, -280, ye + 55, isPreview, red));

            // الموتور الكهربائي بزعانف التبريد والقبة الخلفية وعلبة التوصيل
            AddRect(ents, -205, ye - 175, 270, ye + 175, 14.0, isPreview, red);
            var motorDome = new Arc(new Point3d(270, ye, 0), 175.0, -Math.PI / 2.0, Math.PI / 2.0);
            ApplyStyle(motorDome, isPreview, red);
            ents.Add(motorDome);
            for (double fy = -140.0; fy <= 140.0; fy += 35.0)
                ents.Add(MakeLine(-185, ye + fy, 250, ye + fy, isPreview, red)); // زعانف التبريد
            AddRect(ents, -15, ye - 235, 135, ye - 175, 10.0, isPreview, red); // علبة الكهرباء

            // =================================================================
            // 5. مضخة الديزل الاحتياطية (Diesel Fire Pump - الصف الأوسط Y = -220)
            // =================================================================
            double yd = -220.0;
            AddRectColored(ents, -800, yd - 255, 650, yd + 240, 8.0, isPreview, gray);

            // خط السحب + OS&Y + مسلوب لا مركزي
            ents.Add(MakeLine(-1595, yd + 60, -1060, yd + 60, isPreview, red));
            ents.Add(MakeLine(-1595, yd - 60, -1060, yd - 60, isPreview, red));
            AddInlineValve(ents, -1340, yd, 70, 55, isPreview, red);
            ents.Add(MakeLine(-1060, yd + 60, -860, yd + 45, isPreview, red));
            ents.Add(MakeLine(-1060, yd - 60, -860, yd - 45, isPreview, red));
            ents.Add(MakeLine(-860, yd + 45, -720, yd + 45, isPreview, red));
            ents.Add(MakeLine(-860, yd - 45, -720, yd - 45, isPreview, red));

            // جسم الطلمبة الحلزوني
            ents.Add(MakeCircle(-540, yd, 185.0, isPreview, red));
            ents.Add(MakeCircle(-540, yd, 130.0, isPreview, red));
            ents.Add(MakeCircle(-540, yd, 55.0, isPreview, red));
            ents.Add(MakeThickLine(-725, yd - 70, -725, yd + 70, 12.0, isPreview, red));

            // خط الطرد + Check Valve + Gauge + OS&Y
            ents.Add(MakeLine(-600, yd + 175, -600, yd + 360, isPreview, red));
            ents.Add(MakeLine(-480, yd + 175, -480, yd + 260, isPreview, red));
            ents.Add(MakeLine(-600, yd + 360, 1235, yd + 360, isPreview, red));
            ents.Add(MakeLine(-480, yd + 260, 1235, yd + 260, isPreview, red));
            AddInlineCheckValve(ents, 520, yd + 310, 60, 50, isPreview, red);
            ents.Add(MakeLine(730, yd + 360, 730, yd + 418, isPreview, red));
            ents.Add(MakeCircle(730, yd + 455, 36.0, isPreview, red));
            AddInlineValve(ents, 970, yd + 310, 65, 52, isPreview, red);

            // الكوبلنج
            AddRect(ents, -355, yd - 55, -205, yd + 55, 10.0, isPreview, red);
            ents.Add(MakeLine(-355, yd, -205, yd, isPreview, red));

            // محرك الديزل (6 سلندر + رادياتير تبريد + شكمان/كاتم صوت + تانك وقود يومي)
            AddRect(ents, -205, yd - 185, 490, yd + 185, 14.0, isPreview, red);
            for (double cx = -135.0; cx <= 425.0; cx += 100.0)
                AddRect(ents, cx - 35, yd - 105, cx + 35, yd + 105, 0.0, isPreview, red); // 6 رؤوس سلندر

            // الرادياتير (Radiator Core)
            AddRect(ents, 490, yd - 215, 615, yd + 215, 14.0, isPreview, red);
            for (double rx = 512.0; rx <= 596.0; rx += 22.0)
                ents.Add(MakeLine(rx, yd - 210, rx, yd + 210, isPreview, red));

            // كاتم صوت العادم (Exhaust Silencer / Muffler)
            AddRect(ents, -90, yd - 340, 360, yd - 245, 10.0, isPreview, red);
            ents.Add(MakeLine(0, yd - 245, 0, yd - 185, isPreview, red));
            ents.Add(MakeLine(260, yd - 245, 260, yd - 185, isPreview, red));

            // تانك السولار اليومي (Day Fuel Tank) وخط التغذية
            AddRectColored(ents, 720, yd - 325, 1140, yd - 25, 12.0, isPreview, yel);
            ents.Add(MakeCircleColored(930, yd - 175, 55.0, isPreview, yel));
            ents.Add(MakeLineColored(720, yd - 125, 615, yd - 125, isPreview, yel));
            ents.Add(MakeLineColored(720, yd - 165, 615, yd - 165, isPreview, yel));

            // =================================================================
            // 6. مضخة الجوكي الرأسية (Jockey Pump - الصف السفلي Y = -980)
            // =================================================================
            double yj = -980.0;
            ents.Add(MakeLine(-1595, yj + 30, -610, yj + 30, isPreview, red));
            ents.Add(MakeLine(-1595, yj - 30, -610, yj - 30, isPreview, red));
            AddInlineValve(ents, -1280, yj, 55, 42, isPreview, red);

            // جسم مضخة الجوكي الرأسية المتعددة المراحل (Vertical Multistage)
            ents.Add(MakeCircle(-460, yj, 150.0, isPreview, red));
            ents.Add(MakeCircle(-460, yj, 110.0, isPreview, red));
            ents.Add(MakeCircle(-460, yj, 42.0, isPreview, red));
            for (int deg = 0; deg < 360; deg += 45)
            {
                double rad = deg * Math.PI / 180.0;
                ents.Add(MakeLine(
                    -460 + 110.0 * Math.Cos(rad), yj + 110.0 * Math.Sin(rad),
                    -460 + 148.0 * Math.Cos(rad), yj + 148.0 * Math.Sin(rad),
                    isPreview, red));
            }

            // خط طرد الجوكي + Check Valve + Isolation Valve
            ents.Add(MakeLine(-310, yj + 30, 1235, yj + 30, isPreview, red));
            ents.Add(MakeLine(-310, yj - 30, 1235, yj - 30, isPreview, red));
            AddInlineCheckValve(ents, 420, yj, 55, 40, isPreview, red);
            AddInlineValve(ents, 920, yj, 55, 42, isPreview, red);

            // =================================================================
            // 7. لوحات التحكم الثلاث (ECP / DCP / JCP) على اليمين
            // =================================================================
            double[] panelYs = { ye, yd, yj };
            string[] panelNames = { "ECP", "DCP", "JCP" };
            for (int i = 0; i < 3; i++)
            {
                double py = panelYs[i];
                AddRectColored(ents, 1580, py - 210, 1940, py + 210, 14.0, isPreview, cyan);
                AddRectColored(ents, 1615, py - 175, 1905, py + 175, 0.0, isPreview, cyan);
                ents.Add(MakeCircleColored(1700, py + 85, 32.0, isPreview, cyan));
                ents.Add(MakeCircleColored(1800, py + 85, 20.0, isPreview, cyan));
                ents.Add(MakeCircleColored(1855, py + 85, 20.0, isPreview, cyan));
                ents.Add(MakeLineColored(1640, py - 20, 1880, py - 20, isPreview, cyan));
                if (!isPreview)
                    AddBlockLabel(ents, panelNames[i], 1760, py - 95, 78.0, cyan);
            }

            // 8. كتابات تعريفية واضحة داخل البلوك النهائي
            if (!isPreview)
            {
                AddBlockLabel(ents, "ELECTRIC FIRE PUMP", -100, ye - 315, 82.0, 7);
                AddBlockLabel(ents, "DIESEL FIRE PUMP", -120, yd - 420, 82.0, 7);
                AddBlockLabel(ents, "FUEL TANK", 930, yd - 385, 65.0, yel);
                AddBlockLabel(ents, "JOCKEY PUMP", -460, yj - 215, 78.0, 7);
                AddBlockLabel(ents, "SUCTION", -1680, -1245, 75.0, 2);
                AddBlockLabel(ents, "DISCHARGE", 1320, -1245, 75.0, 2);
                AddBlockLabel(ents, "TEST LINE", 1740, 1145, 60.0, 7);
            }
        }

        private static void AddInlineValve(List<Entity> ents, double cx, double cy, double hL, double hW, bool isPreview, short color)
        {
            ents.Add(MakeThickLine(cx - hL, cy - hW, cx - hL, cy + hW, 10.0, isPreview, color));
            ents.Add(MakeThickLine(cx + hL, cy - hW, cx + hL, cy + hW, 10.0, isPreview, color));
            ents.Add(MakeLine(cx - hL, cy - hW, cx + hL, cy + hW, isPreview, color));
            ents.Add(MakeLine(cx - hL, cy + hW, cx + hL, cy - hW, isPreview, color));
            ents.Add(MakeLine(cx, cy, cx, cy + hW + 50, isPreview, color));
            ents.Add(MakeThickLine(cx - 38, cy + hW + 50, cx + 38, cy + hW + 50, 12.0, isPreview, color));
        }

        private static void AddInlineCheckValve(List<Entity> ents, double cx, double cy, double hL, double hW, bool isPreview, short color)
        {
            ents.Add(MakeThickLine(cx - hL, cy - hW, cx - hL, cy + hW, 10.0, isPreview, color));
            ents.Add(MakeThickLine(cx + hL, cy - hW, cx + hL, cy + hW, 10.0, isPreview, color));
            ents.Add(MakeThickLine(cx - hL, cy + hW, cx + hL, cy - hW, 14.0, isPreview, color));
            ents.Add(MakeCircle(cx + hL, cy - hW, 12.0, isPreview, color));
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
                ents.Add(MakeLineColored(a.X, a.Y, b.X, b.Y, isPreview, color));
                pos += dashLen * 1.7;
            }
        }

        private static void AddDashedRect(List<Entity> ents, double x1, double y1, double x2, double y2, double dashLen, bool isPreview, short color)
        {
            AddDashedLine(ents, x1, y1, x2, y1, dashLen, isPreview, color);
            AddDashedLine(ents, x2, y1, x2, y2, dashLen, isPreview, color);
            AddDashedLine(ents, x2, y2, x1, y2, dashLen, isPreview, color);
            AddDashedLine(ents, x1, y2, x1, y1, dashLen, isPreview, color);
        }

        private static void AddRectColored(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            if (thick > 0.0)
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
            else
            {
                ents.Add(MakeLineColored(x1, y1, x2, y1, isPreview, color));
                ents.Add(MakeLineColored(x2, y1, x2, y2, isPreview, color));
                ents.Add(MakeLineColored(x2, y2, x1, y2, isPreview, color));
                ents.Add(MakeLineColored(x1, y2, x1, y1, isPreview, color));
            }
        }

        private static Line MakeLineColored(double x1, double y1, double x2, double y2, bool isPreview, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0))
            {
                Layer = "0",
                ColorIndex = color
            };
            return l;
        }

        private static Circle MakeCircleColored(double cx, double cy, double r, bool isPreview, short color)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r)
            {
                Layer = "0",
                ColorIndex = color
            };
            return c;
        }

        private static void AddBlockLabel(List<Entity> ents, string text, double x, double y, double height, short color)
        {
            var mt = new MText
            {
                Layer = "0",
                Location = new Point3d(x, y, 0),
                TextHeight = height,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = color,
                Contents = text
            };
            ents.Add(mt);
        }

        private static void AddBowtie(List<Entity> ents, double hL, double hW, bool isPreview, short color)
        {
            ents.Add(MakeThickLine(-hL, -hW, -hL, hW, 10.0, isPreview, color));
            ents.Add(MakeThickLine(hL, -hW, hL, hW, 10.0, isPreview, color));
            ents.Add(MakeLine(-hL, -hW, hL, hW, isPreview, color));
            ents.Add(MakeLine(-hL, hW, hL, -hW, isPreview, color));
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

        private static void AddArrow(List<Entity> ents, double x1, double y1, double x2, double y2, double headSize, bool isPreview, short color)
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

        private static void ApplyStyle(Entity ent, bool isPreview, short color)
        {
            if (isPreview)
            {
                ent.ColorIndex = color;
            }
            else
            {
                ent.Layer = "0";
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
            }
        }
    }

    // =========================================================================
    // أداة DrawJig لتمرير المحابس فوق محور الماسورة تلقائياً
    // =========================================================================
    public class PipeValvePlacementJig : DrawJig
    {
        private readonly MainPipeMetadata _main;
        private readonly Vector3d _pipeDir;
        private readonly Vector3d _pipePerp;
        private readonly double _pipeLen;
        private readonly double _baseAngle;
        private readonly PipeValveType _type;
        private readonly bool _manualFlip;

        private Point3d _insertPt;
        private bool _isFlipped;

        public Point3d InsertPoint => _insertPt;
        public bool IsFlipped => _isFlipped;
        public double RotationAngle => _isFlipped ? _baseAngle + Math.PI : _baseAngle;

        public PipeValvePlacementJig(MainPipeMetadata main, Point3d initPt, PipeValveType type, bool manualFlip)
        {
            _main = main;
            Vector3d vec = main.AxisEnd - main.AxisStart;
            _pipeLen = vec.Length;
            _pipeDir = vec.GetNormal();
            _pipePerp = DuctGeometryBuilder.Perp2D(_pipeDir);
            _baseAngle = Math.Atan2(_pipeDir.Y, _pipeDir.X);

            _type = type;
            _manualFlip = manualFlip;
            _insertPt = ClampToAxis(initPt);
            _isFlipped = manualFlip;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string sizeStr = PipeCatalog.FormatSizeText(_main.Material, _main.NominalSize);
            var opts = new JigPromptPointOptions(
                $"\nSlide along pipe to place {_type} ({sizeStr}) or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Flip");
            opts.Keywords.Add("Tag");

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d mousePt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d newInsert = ClampToAxis(mousePt);

            double sideDot = (mousePt - newInsert).DotProduct(_pipePerp);
            bool mouseFlip = Math.Abs(sideDot) > 15.0 ? (sideDot < 0.0) : _isFlipped;
            bool finalFlip = _manualFlip ? !mouseFlip : mouseFlip;

            if (newInsert.DistanceTo(_insertPt) < 1e-3 && finalFlip == _isFlipped)
                return SamplerStatus.NoChange;

            _insertPt = newInsert;
            _isFlipped = finalFlip;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            List<Entity> ents = PipeAccessoriesBuilder.BuildValveLocal(_type, _main.OuterDiameter, isPreview: true);
            Matrix3d xform =
                Matrix3d.Displacement(_insertPt.GetAsVector()) *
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
            if (_pipeLen < 1.0) return _main.AxisStart;
            double proj = (rawPt - _main.AxisStart).DotProduct(_pipeDir);
            double margin = _pipeLen > 180.0 ? 80.0 : (_pipeLen * 0.5);
            double clamped = Math.Max(margin, Math.Min(_pipeLen - margin, proj));
            return _main.AxisStart + (_pipeDir * clamped);
        }
    }

    // =========================================================================
    // أوامر المحابس والصواعد والرشاشات ومعدات الحريق والصرف والمياه
    // =========================================================================
    public class PipeAccessoriesCommands
    {
        private static bool _addValveTag = true;
        private static PipeRiserType _riserType = PipeRiserType.UP;
        private static double _riserOd = 110.0;

        private static SprinklerType _spkType = SprinklerType.PEND;
        private static double _spkCovRadius = 2300.0; // 2.3m (0 = بدون دائرة تغطية)
        private static double _spkRot = 0.0;

        private static FireEquipType _fireEqType = FireEquipType.FHC;
        private static double _fireEqRot = 0.0;
        private static int _fireEqCounter = 1;

        private static DrainAccType _drainType = DrainAccType.FD;
        private static double _drainRot = 0.0;
        private static int _drainCounter = 1;

        private static WaterAccType _waterType = WaterAccType.WM;
        private static double _waterRot = 0.0;
        private static int _waterCounter = 1;

        // 1. تركيب المحابس وطبات التسليك فوق أي ماسورة
        [CommandMethod("INSERT_PIPE_VALVE")]
        public void InsertPipeValve()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                var peo = new PromptEntityOptions("\nSelect pipe to insert valve/fitting (or Esc to exit): ");
                peo.SetRejectMessage("\nPlease select a pipe drawn by the MEP Piping tool.");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                MainPipeMetadata mainMeta;
                Point3d initAxisPt;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!PipeXDataHelper.TryReadPipeData(tr, db, per.ObjectId, out mainMeta))
                    {
                        ed.WriteMessage("\nSelected line has no MEP Pipe metadata (XData).");
                        continue;
                    }

                    Line cLine = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                    Point3d raw = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                    initAxisPt = cLine.GetClosestPointTo(raw, extend: false);
                    tr.Commit();
                }

                // اختيار افتراضي ذكي حسب نوع الماسورة
                PipeValveType currentType = mainMeta.Material == PipeMaterial.SteelFire ? PipeValveType.GV
                    : mainMeta.Material == PipeMaterial.PvcDrain ? PipeValveType.CO
                    : mainMeta.Material == PipeMaterial.PprWater ? PipeValveType.BV
                    : PipeValveType.BFV;

                bool manualFlip = false;

                while (true)
                {
                    var jig = new PipeValvePlacementJig(mainMeta, initAxisPt, currentType, manualFlip);
                    PromptResult res = ed.Drag(jig);

                    if (res.Status == PromptStatus.Keyword)
                    {
                        switch (res.StringResult)
                        {
                            case "Type":
                                currentType = (PipeValveType)(((int)currentType + 1) % 8);
                                ed.WriteMessage($"\nSwitched valve/fitting type to: {currentType}");
                                break;
                            case "Flip":
                                manualFlip = !manualFlip;
                                break;
                            case "Tag":
                                _addValveTag = !_addValveTag;
                                ed.WriteMessage($"\nAuto-Tag is now {(_addValveTag ? "ON" : "OFF")}.");
                                break;
                        }
                        continue;
                    }

                    if (res.Status == PromptStatus.OK)
                    {
                        CommitValve(db, mainMeta, currentType, jig.InsertPoint, jig.RotationAngle, jig.IsFlipped);
                    }
                    break;
                }
            }
        }

        private void CommitValve(
            Database db,
            MainPipeMetadata main,
            PipeValveType type,
            Point3d insertPt,
            double rot,
            bool isFlipped)
        {
            string blkName = $"MEP_VLV_{type}_{main.OuterDiameter:0}";
            string layer = type == PipeValveType.CO ? PipeAccessoriesBuilder.DrainAccLayer
                : main.Material == PipeMaterial.SteelFire ? PipeAccessoriesBuilder.FireEqLayer
                : PipeAccessoriesBuilder.ValveLayer;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, blkName,
                    () => PipeAccessoriesBuilder.BuildValveLocal(type, main.OuterDiameter, isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rot,
                    Layer = layer
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                string sizeLabel = PipeCatalog.FormatSizeText(main.Material, main.NominalSize);
                PipeAccessoryXDataHelper.Attach(tr, db, blkRef, "VALVE", type.ToString(), $"{type} {sizeLabel}", main.NominalSize, main.Elevation);

                if (_addValveTag)
                {
                    Vector3d dir = (main.AxisEnd - main.AxisStart).GetNormal();
                    Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                    if (isFlipped) perp = -perp;

                    double angle = Math.Atan2(dir.Y, dir.X);
                    if (angle > Math.PI / 2.0 || angle <= -Math.PI / 2.0) angle += Math.PI;

                    double offset = Math.Max(main.OuterDiameter * 0.75, 65.0) + 145.0;
                    var tag = new MText
                    {
                        Layer = PipeCatalog.PipeTagLayer,
                        Location = insertPt + (perp * offset),
                        Rotation = angle,
                        TextHeight = 90.0,
                        Attachment = AttachmentPoint.MiddleCenter,
                        Contents = $"{type} {sizeLabel}"
                    };
                    space.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);
                }

                tr.Commit();
            }
        }

        // 2. رمز صاعد / نازل (Riser UP / DOWN)
        [CommandMethod("INSERT_PIPE_RISER")]
        public void InsertPipeRiser()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildRiserLocal(_riserType, _riserOd, isPreview: true),
                    $"\nPick pipe riser point [{_riserType} Ø{_riserOd:0}] or ",
                    0.0,
                    "Type", "Size");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _riserType = _riserType == PipeRiserType.UP ? PipeRiserType.DN : PipeRiserType.UP;
                    else if (res.StringResult == "Size")
                        _riserOd = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Riser Diameter (mm)", _riserOd, true);
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFreeBlock(
                    db,
                    $"MEP_RISER_{_riserType}_{_riserOd:0}",
                    PipeAccessoriesBuilder.ValveLayer,
                    "RISER",
                    _riserType.ToString(),
                    $"{_riserType} Ø{_riserOd:0}",
                    _riserOd,
                    0.0,
                    jig.InsertPoint,
                    0.0,
                    Math.Max(_riserOd / 2.0, 50.0) + 120.0,
                    () => PipeAccessoriesBuilder.BuildRiserLocal(_riserType, _riserOd, isPreview: false));
            }
        }

        // 3. رشاشات الحريق (Sprinklers)
        [CommandMethod("INSERT_SPRINKLER")]
        public void InsertSprinkler()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                string covText = _spkCovRadius > 100.0 ? $"Cov R={_spkCovRadius / 1000.0:0.0}m" : "Cov OFF";
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(_spkType, _spkCovRadius, isPreview: true),
                    $"\nPlace Fire Sprinkler [{_spkType} | {covText} | Rot {_spkRot:0}°] or ",
                    _spkRot,
                    "Type", "Coverage", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            _spkType = (SprinklerType)(((int)_spkType + 1) % 3);
                            break;
                        case "Coverage":
                            // التبديل السريع بين 2.3م (Ordinary Hazard) و 3.0م (Light Hazard) وإخفاء الدائرة
                            if (_spkCovRadius < 100.0) _spkCovRadius = 2300.0;
                            else if (_spkCovRadius < 2500.0) _spkCovRadius = 3000.0;
                            else _spkCovRadius = 0.0;
                            break;
                        case "Rotate":
                            _spkRot = (_spkRot + 90.0) % 360.0;
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFreeBlock(
                    db,
                    $"MEP_SPK_{_spkType}_{_spkCovRadius:0}",
                    PipeAccessoriesBuilder.SprinklerLayer,
                    "SPRINKLER",
                    _spkType.ToString(),
                    $"SPK-{_spkType}",
                    _spkCovRadius,
                    0.0,
                    jig.InsertPoint,
                    _spkRot,
                    160.0,
                    () => PipeAccessoriesBuilder.BuildSprinklerLocal(_spkType, _spkCovRadius, isPreview: false));
            }
        }

        // 4. معدات الحريق (FHC / LV / Siamese / Hydrant / ZCV / Fire Pump)
        [CommandMethod("INSERT_FIRE_EQ")]
        public void InsertFireEquipment()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"{_fireEqType}-{_fireEqCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(_fireEqType, isPreview: true),
                    $"\nPlace Fire Equipment [{tagCode} | Rot {_fireEqRot:0}°] or ",
                    _fireEqRot,
                    "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _fireEqType = (FireEquipType)(((int)_fireEqType + 1) % 6);
                    else if (res.StringResult == "Rotate")
                        _fireEqRot = (_fireEqRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                double tagOff = _fireEqType == FireEquipType.FPUMP ? 1560.0 : _fireEqType == FireEquipType.ZCV ? 410.0 : 320.0;
                CommitFreeBlock(
                    db,
                    $"MEP_FEQ_{_fireEqType}_V2",
                    PipeAccessoriesBuilder.FireEqLayer,
                    "FIRE_EQUIP",
                    _fireEqType.ToString(),
                    tagCode,
                    0.0,
                    0.0,
                    jig.InsertPoint,
                    _fireEqRot,
                    tagOff,
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(_fireEqType, isPreview: false));

                _fireEqCounter++;
            }
        }

        // 5. إكسسوارات الصرف الصحي (FD / FT / CO / MH / GT / SUMP)
        [CommandMethod("INSERT_DRAIN_ACC")]
        public void InsertDrainageAccessory()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"{_drainType}-{_drainCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildDrainAccLocal(_drainType, isPreview: true),
                    $"\nPlace Drainage Acc. [{tagCode} | Rot {_drainRot:0}°] or ",
                    _drainRot,
                    "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _drainType = (DrainAccType)(((int)_drainType + 1) % 6);
                    else if (res.StringResult == "Rotate")
                        _drainRot = (_drainRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                double tagOff = (_drainType == DrainAccType.SUMP) ? 750.0
                    : (_drainType == DrainAccType.MH) ? 550.0
                    : (_drainType == DrainAccType.GT) ? 450.0
                    : 210.0;

                CommitFreeBlock(
                    db,
                    $"MEP_DRN_{_drainType}",
                    PipeAccessoriesBuilder.DrainAccLayer,
                    "DRAIN_ACC",
                    _drainType.ToString(),
                    tagCode,
                    0.0,
                    0.0,
                    jig.InsertPoint,
                    _drainRot,
                    tagOff,
                    () => PipeAccessoriesBuilder.BuildDrainAccLocal(_drainType, isPreview: false));

                _drainCounter++;
            }
        }

        // 6. إكسسوارات المياه (Water Meter / Heater / Booster Pump / Water Tank / Fixture)
        [CommandMethod("INSERT_WATER_ACC")]
        public void InsertWaterAccessory()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            PipeAccessoriesBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"{_waterType}-{_waterCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildWaterAccLocal(_waterType, isPreview: true),
                    $"\nPlace Water Acc. [{tagCode} | Rot {_waterRot:0}°] or ",
                    _waterRot,
                    "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _waterType = (WaterAccType)(((int)_waterType + 1) % 5);
                    else if (res.StringResult == "Rotate")
                        _waterRot = (_waterRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                double tagOff = (_waterType == WaterAccType.WT) ? 980.0
                    : (_waterType == WaterAccType.BP) ? 620.0
                    : (_waterType == WaterAccType.WH) ? 380.0
                    : 230.0;

                CommitFreeBlock(
                    db,
                    $"MEP_WTR_{_waterType}",
                    PipeAccessoriesBuilder.WaterAccLayer,
                    "WATER_ACC",
                    _waterType.ToString(),
                    tagCode,
                    0.0,
                    0.0,
                    jig.InsertPoint,
                    _waterRot,
                    tagOff,
                    () => PipeAccessoriesBuilder.BuildWaterAccLocal(_waterType, isPreview: false));

                _waterCounter++;
            }
        }

        private void CommitFreeBlock(
            Database db,
            string blockName,
            string layer,
            string category,
            string typeCode,
            string tagText,
            double v1,
            double v2,
            Point3d insertPt,
            double rotDeg,
            double tagOffset,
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

                PipeAccessoryXDataHelper.Attach(tr, db, blkRef, category, typeCode, tagText, v1, v2);

                var tag = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = insertPt + new Vector3d(0, tagOffset, 0),
                    TextHeight = 100.0,
                    Attachment = AttachmentPoint.BottomCenter,
                    Contents = tagText
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }
    }
}
