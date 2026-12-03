using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;

namespace HvacDuctPlugin
{
    public enum FireSystemCalcMode
    {
        SprinklersOnly = 0,
        FhcOnly = 1,
        Combined = 2,
        HydrantOnly = 3
    }

    public enum Nfpa14HydraulicCase
    {
        AutoByAreaAndSystem = 0,
        BasicVerticalRiser = 1,      // الصاعد الرأسي: Q = 500 GPM, Hr = 6.9 bar (100 psi)
        BasicHorizontalRiser = 2,    // الصاعد الأفقي: Q = 750 GPM, Hr = 6.9 bar (100 psi)
        Case1_Under80k_NonSprk = 3,  // الحالة 1: Area <= 80,000 ft2، بدون رشاشات + خراطيم فقط (حد أقصى 1250 GPM)
        Case2_Under80k_Sprk = 4,     // الحالة 2: Area <= 80,000 ft2، رشاشات + خراطيم (حد أقصى 1000 GPM)
        Case3_Over80k_NonSprk = 5,   // الحالة 3: Area > 80,000 ft2، بدون رشاشات + خراطيم فقط (500+500+250، حد أقصى 1250 GPM)
        Case4_Over80k_Sprk = 6,      // الحالة 4: Area > 80,000 ft2، رشاشات + خراطيم (500+500+250، حد أقصى 1000 GPM)
        Special_HighLowZone = 7      // حالة خاصة: 2 Part High & Low Zones (Area <= 80,000 ft2، بدون رشاشات)
    }

    public class OccupancyPreset
    {
        public string DisplayName { get; set; }
        public string HazardClass { get; set; }
        public double DensityGpmFt2 { get; set; }
        public double DesignAreaFt2 { get; set; }
        public double DefaultSpkAreaM2 { get; set; }
        public double NfpaHoseAllowanceGpm { get; set; }
        public int DurationMinutes { get; set; }
    }

    public class PipeSizeItem
    {
        public string Label { get; set; }
        public double NominalDn { get; set; }
        public double InternalDiameterIn { get; set; }
    }

    public class FirePumpCalcResult
    {
        public FireSystemCalcMode Mode { get; set; }
        public string OccupancyName { get; set; }
        public string HazardClass { get; set; }
        public double DensityGpmFt2 { get; set; }
        public double DensityMmMin => DensityGpmFt2 * 40.7458;
        public double DesignAreaFt2 { get; set; }
        public double DesignAreaM2 => DesignAreaFt2 / 10.76391;

        // Sprinkler branch
        public double KFactor { get; set; }
        public double AreaPerSpkM2 { get; set; }
        public int OperatingSprinklers { get; set; }
        public double TheoreticalHeadPsi { get; set; }
        public double GoverningSpkHeadPsi { get; set; } // >= 7 psi
        public double SingleSpkFlowGpm { get; set; }
        public double SprinklerFlowGpm { get; set; }
        public double NfpaHoseAllowanceGpm { get; set; }
        public bool DirectAlgebraicSum { get; set; }

        // FHC / Standpipe branch (NFPA 14)
        public string FhcClassName { get; set; }
        public Nfpa14HydraulicCase Nfpa14Case { get; set; }
        public string Nfpa14CaseSummary { get; set; }
        public double FloorAreaFt2 { get; set; }
        public int FhcCount { get; set; }
        public double FhcFlowGpm { get; set; }
        public double FhcResidualPsi { get; set; }

        // External Fire Hydrant branch (عسكري الحريق)
        public bool IncludeHydrant { get; set; }
        public int HydrantCount { get; set; }
        public double FlowPerHydrantGpm { get; set; }
        public double HydrantFlowGpm { get; set; }
        public double HydrantResidualPsi { get; set; }

        // Hydraulics
        public double HighestFloorHeightM { get; set; }
        public double PipeLengthM { get; set; }
        public double FittingsPercent { get; set; }
        public double EquivalentLengthFt { get; set; }
        public string PipeSizeLabel { get; set; }
        public double PipeIdIn { get; set; }
        public double CFactor { get; set; }
        public double VelocityMs { get; set; }
        public double VelocityFps { get; set; }

        // Pressures
        public double GoverningResidualPsi { get; set; }
        public string GoverningSource { get; set; }
        public double StaticHeadPsi { get; set; }
        public double FrictionLossPsi { get; set; }
        public double SafetyMarginPercent { get; set; }
        public double TotalHeadPsi { get; set; }
        public double TotalHeadBar => TotalHeadPsi / 14.50377;
        public double TotalHeadMeters => TotalHeadPsi / 1.422334;

        // Totals & NFPA 20 Selection
        public double TotalFlowGpm { get; set; }
        public double TotalFlowLpm => TotalFlowGpm * 3.78541;
        public int Nfpa20RatedGpm { get; set; }
        public double RatedHeadBar { get; set; }
        public double RatedHeadPsi => RatedHeadBar * 14.50377;

        public int JockeyGpm { get; set; }
        public double JockeyBar { get; set; }

        public double EstimatedMotorHp { get; set; }
        public double EstimatedMotorKw { get; set; }

        public int DurationMinutes { get; set; }
        public double TankVolumeGallons { get; set; }
        public double TankVolumeM3 => TankVolumeGallons * 0.00378541;

        public List<string> Warnings { get; } = new List<string>();
    }

    public static class FirePumpHydraulicCalculator
    {
        public static readonly OccupancyPreset[] Presets =
        {
            new OccupancyPreset
            {
                DisplayName = "Offices / Hotels / Schools / Residential / Hospitals (مكاتب / فنادق / مدارس / سكني)",
                HazardClass = "Light Hazard (خطورة خفيفة)",
                DensityGpmFt2 = 0.10,
                DesignAreaFt2 = 1500.0,
                DefaultSpkAreaM2 = 18.6,
                NfpaHoseAllowanceGpm = 100.0,
                DurationMinutes = 30
            },
            new OccupancyPreset
            {
                DisplayName = "Car Parking / Mechanical Rooms / Commercial Kitchens (جراجات / غرف ميكانيكا / مطابخ)",
                HazardClass = "Ordinary Hazard Group 1 - OH1 (خطورة متوسطة 1)",
                DensityGpmFt2 = 0.15,
                DesignAreaFt2 = 1500.0,
                DefaultSpkAreaM2 = 12.1,
                NfpaHoseAllowanceGpm = 250.0,
                DurationMinutes = 60
            },
            new OccupancyPreset
            {
                DisplayName = "Retail / Malls / Workshops / General Warehouses (مولات / محلات / ورش / مخازن)",
                HazardClass = "Ordinary Hazard Group 2 - OH2 (خطورة متوسطة 2)",
                DensityGpmFt2 = 0.20,
                DesignAreaFt2 = 1500.0,
                DefaultSpkAreaM2 = 12.1,
                NfpaHoseAllowanceGpm = 250.0,
                DurationMinutes = 60
            },
            new OccupancyPreset
            {
                DisplayName = "Woodworking / Plastics / Printing / High Storage (نجارة / بلاستيك / تخزين عالي)",
                HazardClass = "Extra Hazard Group 1 - EH1 (خطورة عالية 1)",
                DensityGpmFt2 = 0.30,
                DesignAreaFt2 = 2500.0,
                DefaultSpkAreaM2 = 9.3,
                NfpaHoseAllowanceGpm = 500.0,
                DurationMinutes = 90
            },
            new OccupancyPreset
            {
                DisplayName = "Flammable Liquids / Spray Painting / Foam (سوائل قابلة للاشتعال / دهانات)",
                HazardClass = "Extra Hazard Group 2 - EH2 (خطورة عالية 2)",
                DensityGpmFt2 = 0.40,
                DesignAreaFt2 = 2500.0,
                DefaultSpkAreaM2 = 9.3,
                NfpaHoseAllowanceGpm = 500.0,
                DurationMinutes = 120
            }
        };

        public static readonly PipeSizeItem[] PipeSizes =
        {
            new PipeSizeItem { Label = "DN50 (2\" SCH40 - ID 52.5mm)",  NominalDn = 50,  InternalDiameterIn = 2.067 },
            new PipeSizeItem { Label = "DN65 (2.5\" SCH40 - ID 62.7mm)", NominalDn = 65, InternalDiameterIn = 2.469 },
            new PipeSizeItem { Label = "DN80 (3\" SCH40 - ID 77.9mm)",  NominalDn = 80,  InternalDiameterIn = 3.068 },
            new PipeSizeItem { Label = "DN100 (4\" SCH40 - ID 102.3mm)", NominalDn = 100, InternalDiameterIn = 4.026 },
            new PipeSizeItem { Label = "DN150 (6\" SCH40 - ID 154.1mm)", NominalDn = 150, InternalDiameterIn = 6.065 },
            new PipeSizeItem { Label = "DN200 (8\" SCH40 - ID 202.7mm)", NominalDn = 200, InternalDiameterIn = 7.981 },
            new PipeSizeItem { Label = "DN250 (10\" SCH40 - ID 254.5mm)", NominalDn = 250, InternalDiameterIn = 10.020 }
        };

        // شامل 350 GPM لضمان اختيار دقيق عند الجمع الجبري (مثلاً 250 رشاشات + 100 صندوق واحد = 350 GPM) بدون فرض مضخة أكبر
        private static readonly int[] Nfpa20StandardRatings =
        {
            25, 50, 100, 150, 200, 250, 300, 350, 400, 450, 500, 750, 1000, 1250, 1500, 2000, 2500, 3000
        };

        public static FirePumpCalcResult Calculate(
            FireSystemCalcMode mode,
            OccupancyPreset preset,
            double densityGpmFt2,
            double designAreaFt2,
            double kFactor,
            double areaPerSpkM2,
            double hydraulicImbalancePct,
            int fhcTypeIndex, // 0: Class II 1.5" (100 GPM/cab), 1: Class I/III 2.5" Standpipe (NFPA 14 Cases @ 6.9 bar), 2: Class II 1.5" Light (65 GPM/cab)
            int fhcCount,
            Nfpa14HydraulicCase nfpa14Case,
            double floorAreaFt2,
            bool nfpa14FullySprinkleredCap,
            bool directAlgebraicSum,
            bool includeHydrant,
            int hydrantCount,
            double flowPerHydrantGpm,
            double hydrantResidualPsi,
            double highestFloorHeightM,
            double pipeLengthM,
            double fittingsPct,
            PipeSizeItem pipeSize,
            double cFactor,
            double safetyMarginPct,
            int durationMinutes)
        {
            var r = new FirePumpCalcResult
            {
                Mode = mode,
                OccupancyName = preset.DisplayName,
                HazardClass = preset.HazardClass,
                DensityGpmFt2 = Math.Max(0.05, densityGpmFt2),
                DesignAreaFt2 = Math.Max(500.0, designAreaFt2),
                KFactor = Math.Max(2.8, kFactor),
                AreaPerSpkM2 = Math.Max(4.0, areaPerSpkM2),
                NfpaHoseAllowanceGpm = preset.NfpaHoseAllowanceGpm,
                DirectAlgebraicSum = directAlgebraicSum,
                Nfpa14Case = nfpa14Case,
                FloorAreaFt2 = Math.Max(100.0, floorAreaFt2),
                FhcCount = Math.Max(1, fhcCount),
                IncludeHydrant = includeHydrant || mode == FireSystemCalcMode.HydrantOnly,
                HydrantCount = Math.Max(1, hydrantCount),
                FlowPerHydrantGpm = Math.Max(100.0, flowPerHydrantGpm),
                HydrantResidualPsi = Math.Max(20.0, hydrantResidualPsi),
                HighestFloorHeightM = Math.Max(0.0, highestFloorHeightM),
                PipeLengthM = Math.Max(1.0, pipeLengthM),
                FittingsPercent = Math.Max(0.0, fittingsPct),
                PipeSizeLabel = pipeSize.Label,
                PipeIdIn = pipeSize.InternalDiameterIn,
                CFactor = Math.Max(60.0, cFactor),
                SafetyMarginPercent = Math.Max(0.0, safetyMarginPct),
                DurationMinutes = Math.Max(15, durationMinutes)
            };

            // 1. حساب فرع الرشاشات (NFPA 13)
            double areaPerSpkFt2 = r.AreaPerSpkM2 * 10.76391;
            double reqHeadFlow = r.DensityGpmFt2 * areaPerSpkFt2;
            r.TheoreticalHeadPsi = Math.Pow(reqHeadFlow / r.KFactor, 2.0);
            r.GoverningSpkHeadPsi = Math.Max(7.0, r.TheoreticalHeadPsi); // شرط NFPA 13 حد أدنى 7 psi
            r.SingleSpkFlowGpm = r.KFactor * Math.Sqrt(r.GoverningSpkHeadPsi);
            r.OperatingSprinklers = Math.Max(1, (int)Math.Ceiling(r.DesignAreaFt2 / areaPerSpkFt2));

            double rawSpkFlow = Math.Max(r.DensityGpmFt2 * r.DesignAreaFt2, r.OperatingSprinklers * r.SingleSpkFlowGpm);
            r.SprinklerFlowGpm = rawSpkFlow * (1.0 + Math.Max(0.0, hydraulicImbalancePct) / 100.0);

            // 2. حساب فرع صناديق الحريق / الصواعد (NFPA 14 — كافة الحالات المرجعية)
            if (fhcTypeIndex == 0)
            {
                r.FhcClassName = "Class II — 1.5\" FHC (65 psi / 4.5 bar | 100 GPM per cabinet)";
                r.FhcResidualPsi = 65.0;
                // في الجمع الجبري: صندوق واحد = 100 GPM، صندوقين = 200 GPM (أو حسب عدد الصناديق الفعالة التي يحددها المهندس)
                r.FhcFlowGpm = r.FhcCount * 100.0;
                r.Nfpa14CaseSummary = $"Class II FHC ({r.FhcCount} Cabinet(s) × 100 GPM = {r.FhcFlowGpm:0} GPM @ 4.5 bar)";
            }
            else if (fhcTypeIndex == 1)
            {
                r.FhcClassName = "Class I / III — 2.5\" Standpipe / Landing Valve (100 psi / 6.9 bar)";
                r.FhcResidualPsi = 100.0; // 6.9 bar
                r.FhcFlowGpm = EvaluateNfpa14StandpipeCase(
                    nfpa14Case, r.FhcCount, r.FloorAreaFt2,
                    isSprinklered: (mode == FireSystemCalcMode.Combined || nfpa14FullySprinkleredCap),
                    out string caseSummary);
                r.Nfpa14CaseSummary = caseSummary;
            }
            else
            {
                r.FhcClassName = "Class II — 1.5\" Light Hose Reel (65 psi / 4.5 bar | 65 GPM/cab)";
                r.FhcResidualPsi = 65.0;
                r.FhcFlowGpm = r.FhcCount * 65.0;
                r.Nfpa14CaseSummary = $"Light Hose Reel ({r.FhcCount} × 65 GPM = {r.FhcFlowGpm:0} GPM @ 4.5 bar)";
            }

            // 3. حساب فرع عساكر الحريق الخارجية (Fire Hydrants — NFPA 24 / SBC 801)
            if (r.IncludeHydrant)
            {
                r.HydrantFlowGpm = r.HydrantCount * r.FlowPerHydrantGpm;
            }
            else
            {
                r.HydrantFlowGpm = 0.0;
            }

            // 4. تحديد التدفق الكلي والضغط الحاكم حسب حالة النظام
            if (mode == FireSystemCalcMode.SprinklersOnly)
            {
                r.TotalFlowGpm = r.SprinklerFlowGpm + r.HydrantFlowGpm;
                r.GoverningResidualPsi = r.IncludeHydrant
                    ? Math.Max(r.GoverningSpkHeadPsi, r.HydrantResidualPsi)
                    : r.GoverningSpkHeadPsi;
                r.GoverningSource = r.IncludeHydrant && r.HydrantResidualPsi > r.GoverningSpkHeadPsi
                    ? $"External Fire Hydrant ({r.HydrantResidualPsi:0} psi) + Sprinklers ({r.GoverningSpkHeadPsi:0.0} psi)"
                    : $"Most Remote Sprinkler Head ({r.GoverningSpkHeadPsi:0.0} psi >= 7 psi NFPA 13)";
            }
            else if (mode == FireSystemCalcMode.FhcOnly)
            {
                r.TotalFlowGpm = r.FhcFlowGpm + r.HydrantFlowGpm;
                r.GoverningResidualPsi = r.IncludeHydrant
                    ? Math.Max(r.FhcResidualPsi, r.HydrantResidualPsi)
                    : r.FhcResidualPsi;
                r.GoverningSource = $"NFPA 14 Standpipe/FHC ({r.FhcResidualPsi:0} psi / {r.FhcResidualPsi / 14.50377:0.1} bar)" +
                                    (r.IncludeHydrant ? $" + Hydrant ({r.HydrantFlowGpm:0} GPM)" : "");
            }
            else if (mode == FireSystemCalcMode.HydrantOnly)
            {
                r.TotalFlowGpm = r.HydrantFlowGpm;
                r.GoverningResidualPsi = r.HydrantResidualPsi;
                r.GoverningSource = $"External Fire Hydrant ({r.HydrantCount} × {r.FlowPerHydrantGpm:0} GPM @ {r.HydrantResidualPsi:0} psi / {r.HydrantResidualPsi / 14.50377:0.1} bar)";
            }
            else
            {
                // الحالة المجمّعة (Combined: رشاشات + صناديق حريق + عسكري حريق اختياري)
                if (fhcTypeIndex == 1 && !directAlgebraicSum)
                {
                    // قاعدة NFPA 14 للمباني المغطاة بالكامل بالرشاشات مع Standpipe Class I/III:
                    // القيمة الأكبر بين (تدفق الصواعد NFPA 14) أو (الرشاشات + سماحية الخراطيم NFPA 13) + أي عسكري خارجي
                    double spkPlusAllow = r.SprinklerFlowGpm + r.NfpaHoseAllowanceGpm;
                    r.TotalFlowGpm = Math.Max(r.FhcFlowGpm, spkPlusAllow) + r.HydrantFlowGpm;
                }
                else if (directAlgebraicSum)
                {
                    // الجمع الجبري المباشر تماماً كما يختار المهندس (مثال: 250 رشاشات + 100 صندوق واحد = 350 GPM بدون فرض قيمة أكبر!)
                    r.TotalFlowGpm = r.SprinklerFlowGpm + r.FhcFlowGpm + r.HydrantFlowGpm;
                }
                else
                {
                    // تطبيق الحد الأدنى لسماحية خراطيم NFPA 13 عند إلغاء الجمع الجبري المباشر
                    double hosePart = Math.Max(r.FhcFlowGpm, r.NfpaHoseAllowanceGpm);
                    if (r.FhcFlowGpm < r.NfpaHoseAllowanceGpm)
                        r.Warnings.Add($"NFPA 13 hose allowance ({r.NfpaHoseAllowanceGpm:0} GPM) applied instead of {r.FhcFlowGpm:0} GPM — check 'Direct Algebraic Sum' for exact sum.");
                    r.TotalFlowGpm = r.SprinklerFlowGpm + hosePart + r.HydrantFlowGpm;
                }

                double maxRes = Math.Max(r.GoverningSpkHeadPsi, r.FhcResidualPsi);
                if (r.IncludeHydrant) maxRes = Math.Max(maxRes, r.HydrantResidualPsi);
                r.GoverningResidualPsi = maxRes;

                if (r.IncludeHydrant && r.HydrantResidualPsi >= r.FhcResidualPsi && r.HydrantResidualPsi >= r.GoverningSpkHeadPsi)
                    r.GoverningSource = $"External Fire Hydrant ({r.HydrantResidualPsi:0} psi) + Combined System";
                else if (r.FhcResidualPsi >= r.GoverningSpkHeadPsi)
                    r.GoverningSource = $"Highest FHC/Standpipe ({r.FhcResidualPsi:0} psi / {r.FhcResidualPsi / 14.50377:0.1} bar) — satisfies Sprinklers ({r.GoverningSpkHeadPsi:0.0} psi)";
                else
                    r.GoverningSource = $"Highest Remote Sprinkler ({r.GoverningSpkHeadPsi:0.0} psi)";
            }

            // 5. الحسابات الهيدروليكية: الضغط الاستاتيكي + الفواقد بالاحتكاك (Hazen-Williams)
            r.StaticHeadPsi = r.HighestFloorHeightM * 1.422334;
            r.EquivalentLengthFt = r.PipeLengthM * 3.28084 * (1.0 + r.FittingsPercent / 100.0);

            double pfPerFt = (4.52 * Math.Pow(Math.Max(1.0, r.TotalFlowGpm), 1.85)) /
                             (Math.Pow(r.CFactor, 1.85) * Math.Pow(r.PipeIdIn, 4.87));
            r.FrictionLossPsi = pfPerFt * r.EquivalentLengthFt;

            r.VelocityFps = (0.4085 * r.TotalFlowGpm) / (r.PipeIdIn * r.PipeIdIn);
            r.VelocityMs = r.VelocityFps * 0.3048;

            double subTotalPsi = r.GoverningResidualPsi + r.StaticHeadPsi + r.FrictionLossPsi;
            r.TotalHeadPsi = subTotalPsi * (1.0 + r.SafetyMarginPercent / 100.0);

            // 6. اختيار المضخة القياسية وفق NFPA 20 + الجوكي + قدرة الموتور + حجم الخزان
            r.Nfpa20RatedGpm = PickNfpa20Rating(r.TotalFlowGpm);
            r.RatedHeadBar = Math.Ceiling(r.TotalHeadBar * 2.0) / 2.0; // تقريب لأقرب 0.5 بار أعلى
            if (r.RatedHeadBar < 2.0) r.RatedHeadBar = 2.0;

            r.JockeyGpm = Math.Max(10, (int)(Math.Ceiling((r.Nfpa20RatedGpm * 0.03) / 5.0) * 5.0));
            if (r.JockeyGpm > 50) r.JockeyGpm = 50;
            r.JockeyBar = r.RatedHeadBar + 0.7;

            r.EstimatedMotorHp = (r.Nfpa20RatedGpm * r.RatedHeadPsi) / (1714.0 * 0.70);
            r.EstimatedMotorKw = r.EstimatedMotorHp * 0.7457;

            r.TankVolumeGallons = r.TotalFlowGpm * r.DurationMinutes;

            // تنبيهات هندسية ذكية
            if (r.VelocityMs > 6.0)
                r.Warnings.Add($"High velocity ({r.VelocityMs:0.00} m/s > 6.0 m/s) — increase main pipe size!");
            else if (r.VelocityMs > 4.5)
                r.Warnings.Add($"Elevated velocity ({r.VelocityMs:0.00} m/s) — consider next pipe diameter to cut friction loss.");

            if (r.TotalHeadBar > 12.0)
                r.Warnings.Add($"System head ({r.TotalHeadBar:0.0} bar) > 12 bar (175 psi) — verify high-pressure fittings or PRV on lower floors.");

            return r;
        }

        /// <summary>
        /// محرك حالات الحسابات الهيدروليكية لصناديق الحريق والصواعد وفق NFPA 14 (مطابق 100% للملخص المرجعي)
        /// </summary>
        public static double EvaluateNfpa14StandpipeCase(
            Nfpa14HydraulicCase selectedCase,
            int riserCount,
            double floorAreaFt2,
            bool isSprinklered,
            out string summary)
        {
            int risers = Math.Max(1, riserCount);

            if (selectedCase == Nfpa14HydraulicCase.BasicVerticalRiser)
            {
                summary = "NFPA 14 Basic 1 — Vertical Riser (2×250 = 500 GPM @ 6.9 bar / 100 psi)";
                return 500.0;
            }
            if (selectedCase == Nfpa14HydraulicCase.BasicHorizontalRiser)
            {
                summary = "NFPA 14 Basic 2 — Horizontal Standpipe (3×250 = 750 GPM @ 6.9 bar / 100 psi)";
                return 750.0;
            }
            if (selectedCase == Nfpa14HydraulicCase.Special_HighLowZone)
            {
                double q = Math.Min(1250.0, 500.0 + Math.Max(0, risers - 1) * 250.0);
                summary = $"NFPA 14 Special — 2-Part High/Low Zones (Area ≤ 80,000 ft², Non-Sprk): Q={q:0} GPM @ 6.9 bar (Note: 2nd riser outlet from any floor)";
                return q;
            }

            // التحديد التلقائي أو الصريح للحالات 1 / 2 / 3 / 4
            bool over80k = selectedCase == Nfpa14HydraulicCase.Case3_Over80k_NonSprk ||
                           selectedCase == Nfpa14HydraulicCase.Case4_Over80k_Sprk ||
                           (selectedCase == Nfpa14HydraulicCase.AutoByAreaAndSystem && floorAreaFt2 > 80000.0);

            bool sprkCap = selectedCase == Nfpa14HydraulicCase.Case2_Under80k_Sprk ||
                           selectedCase == Nfpa14HydraulicCase.Case4_Over80k_Sprk ||
                           (selectedCase == Nfpa14HydraulicCase.AutoByAreaAndSystem && isSprinklered);

            // حالة خاصة شائعة في المنشآت الأفقية الكبيرة (> 19,000 ft² بدون رشاشات وصاعد أفقي واحد): 750 GPM
            if (selectedCase == Nfpa14HydraulicCase.AutoByAreaAndSystem && risers == 1 && !sprkCap && floorAreaFt2 > 19000.0)
            {
                summary = $"NFPA 14 Horizontal / Large Single Zone (Area {floorAreaFt2:0} ft² > 19,000 ft², Non-Sprk): Q = 750 GPM @ 6.9 bar";
                return 750.0;
            }

            double cap = sprkCap ? 1000.0 : 1250.0;
            double rawFlow;
            string caseNo;

            if (!over80k)
            {
                // الحالة 1 و 2: Area <= 80,000 ft² -> 500 من الصاعد الأبعد + 250 لكل صاعد إضافي
                rawFlow = 500.0 + Math.Max(0, risers - 1) * 250.0;
                caseNo = sprkCap ? "Case 2 (≤80,000 ft², Sprk)" : "Case 1 (≤80,000 ft², Non-Sprk)";
            }
            else
            {
                // الحالة 3 و 4: Area > 80,000 ft² -> 500 من الصاعد الأبعد + 500 من الصاعد الثاني + 250 لكل صاعد إضافي
                if (risers == 1) rawFlow = 500.0;
                else rawFlow = 500.0 + 500.0 + Math.Max(0, risers - 2) * 250.0;
                caseNo = sprkCap ? "Case 4 (>80,000 ft², Sprk)" : "Case 3 (>80,000 ft², Non-Sprk)";
            }

            double finalQ = Math.Min(cap, rawFlow);
            summary = $"NFPA 14 {caseNo}: {risers} Riser(s) -> Q = {finalQ:0} GPM (Max {cap:0}) @ 6.9 bar (100 psi)";
            return finalQ;
        }

        private static int PickNfpa20Rating(double flowGpm)
        {
            foreach (int rating in Nfpa20StandardRatings)
            {
                if (rating >= flowGpm - 0.5)
                    return rating;
            }
            return (int)(Math.Ceiling(flowGpm / 500.0) * 500.0);
        }

        public static string BuildTextReport(FirePumpCalcResult r)
        {
            var sb = new StringBuilder();
            sb.AppendLine("==========================================================");
            sb.AppendLine("  FIRE PUMP SIZING & HYDRAULIC LOAD CALCULATION (NFPA)");
            sb.AppendLine("==========================================================");
            string modeStr = r.Mode == FireSystemCalcMode.SprinklersOnly ? "Sprinklers Only (NFPA 13)"
                : r.Mode == FireSystemCalcMode.FhcOnly ? "Fire Hose Cabinets / Standpipe Only (NFPA 14)"
                : r.Mode == FireSystemCalcMode.HydrantOnly ? "External Fire Hydrants Only (NFPA 24)"
                : "Combined System: Sprinklers + FHC/Standpipe" + (r.IncludeHydrant ? " + Fire Hydrant" : "");
            sb.AppendLine($"System Mode        : {modeStr}");
            sb.AppendLine($"Occupancy / Hazard : {r.HazardClass}");

            if (r.Mode == FireSystemCalcMode.SprinklersOnly || r.Mode == FireSystemCalcMode.Combined)
            {
                sb.AppendLine($"Spray Density      : {r.DensityGpmFt2:0.00} gpm/ft² ({r.DensityMmMin:0.0} mm/min)");
                sb.AppendLine($"Design Area        : {r.DesignAreaFt2:0} ft² ({r.DesignAreaM2:0.0} m²)");
                sb.AppendLine($"Sprinkler Head     : K={r.KFactor:0.0}, Area={r.AreaPerSpkM2:0.0} m²/spk, Operating={r.OperatingSprinklers} Nos");
                sb.AppendLine($"End-Head Pressure  : {r.GoverningSpkHeadPsi:0.0} psi (NFPA 13 Min = 7.0 psi)");
                sb.AppendLine($"Sprinkler Flow     : {r.SprinklerFlowGpm:0.0} GPM");
            }

            if (r.Mode == FireSystemCalcMode.FhcOnly || r.Mode == FireSystemCalcMode.Combined)
            {
                sb.AppendLine($"FHC / Standpipe    : {r.Nfpa14CaseSummary}");
                sb.AppendLine($"FHC Demand         : {r.FhcFlowGpm:0.0} GPM @ {r.FhcResidualPsi:0} psi ({r.FhcResidualPsi / 14.50377:0.1} bar)");
            }

            if (r.IncludeHydrant)
            {
                sb.AppendLine($"Fire Hydrants      : {r.HydrantCount} × {r.FlowPerHydrantGpm:0} GPM = {r.HydrantFlowGpm:0.0} GPM @ {r.HydrantResidualPsi:0} psi");
            }

            sb.AppendLine("----------------------------------------------------------");
            sb.AppendLine($"Highest Fire Floor : {r.HighestFloorHeightM:0.0} m  -> Static Head = {r.StaticHeadPsi:0.0} psi ({r.StaticHeadPsi / 14.50377:0.00} bar)");
            sb.AppendLine($"Pipe Run & Size    : {r.PipeLengthM:0} m (+{r.FittingsPercent:0}% fittings = {r.EquivalentLengthFt:0.0} ft eq.), {r.PipeSizeLabel}, C={r.CFactor:0}");
            sb.AppendLine($"Friction Loss      : {r.FrictionLossPsi:0.0} psi ({r.FrictionLossPsi / 14.50377:0.00} bar) | Velocity = {r.VelocityMs:0.00} m/s");
            sb.AppendLine($"Governing Residual : {r.GoverningResidualPsi:0.0} psi ({r.GoverningSource})");
            sb.AppendLine($"Safety Margin      : +{r.SafetyMarginPercent:0}%");
            sb.AppendLine("==========================================================");
            sb.AppendLine($"CALCULATED DUTY    : {r.TotalFlowGpm:0.0} GPM ({r.TotalFlowLpm:0} L/min) @ {r.TotalHeadPsi:0.0} psi ({r.TotalHeadBar:0.00} bar / {r.TotalHeadMeters:0.0} m)");
            sb.AppendLine($"NFPA 20 MAIN PUMP  : {r.Nfpa20RatedGpm} GPM @ {r.RatedHeadBar:0.0} Bar ({r.RatedHeadPsi:0} psi) [Electric + Diesel]");
            sb.AppendLine($"JOCKEY PUMP        : {r.JockeyGpm} GPM @ {r.JockeyBar:0.0} Bar");
            sb.AppendLine($"EST. MOTOR POWER   : {r.EstimatedMotorKw:0.0} kW ({r.EstimatedMotorHp:0.0} HP @ 70% eff.)");
            sb.AppendLine($"FIRE WATER TANK    : {r.TankVolumeM3:0.0} m³ ({r.TankVolumeGallons:0} US Gal) for {r.DurationMinutes} min");
            sb.AppendLine("==========================================================");
            sb.AppendLine("Prepared by eng.ahmed reda — Senior mechanical engineer | +966567161956");
            return sb.ToString();
        }
    }

    /// <summary>
    /// نافذة حاسبة مضخة الحريق المستقلة (WPF) داخل تابة Fire Fighting — شاملة NFPA 13 / NFPA 14 / Fire Hydrant / NFPA 20
    /// </summary>
    public class FirePumpCalculatorDialog : Window
    {
        private readonly ComboBox _cmbMode;
        private readonly ComboBox _cmbOccupancy;
        private readonly TextBox _txtDensity;
        private readonly TextBox _txtDesignArea;
        private readonly ComboBox _cmbKFactor;
        private readonly TextBox _txtSpkArea;
        private readonly TextBox _txtImbalance;

        private readonly ComboBox _cmbFhcType;
        private readonly ComboBox _cmbNfpa14Case;
        private readonly TextBox _txtFloorAreaFt2;
        private readonly TextBox _txtFhcCount;
        private readonly CheckBox _chkFullySprinklered;
        private readonly CheckBox _chkDirectAlgebraic;

        private readonly CheckBox _chkIncludeHydrant;
        private readonly TextBox _txtHydrantCount;
        private readonly ComboBox _cmbHydrantFlow;
        private readonly TextBox _txtHydrantPsi;

        private readonly TextBox _txtHeightM;
        private readonly TextBox _txtPipeLenM;
        private readonly TextBox _txtFittingsPct;
        private readonly ComboBox _cmbPipeSize;
        private readonly ComboBox _cmbCFactor;
        private readonly TextBox _txtSafetyPct;
        private readonly TextBox _txtDurationMin;

        private readonly Border _spkSectionBorder;
        private readonly Border _fhcSectionBorder;
        private readonly Border _hydrantSectionBorder;

        private readonly TextBlock _lblHazardSummary;
        private readonly TextBlock _lblDemandSummary;
        private readonly TextBlock _lblHeadBreakdown;
        private readonly TextBlock _lblMainPump;
        private readonly TextBlock _lblJockeyAndTank;
        private readonly TextBlock _lblWarnings;

        private bool _updating;
        public FirePumpCalcResult LatestResult { get; private set; }
        public bool RequestInsertToCad { get; private set; }

        public FirePumpCalculatorDialog()
        {
            Title = "Fire Pump Sizing, NFPA 14 Standpipe & Fire Hydrant Calculator (v12.0)";
            Width = 685;
            Height = 760;
            MinWidth = 600;
            MinHeight = 580;
            MaxHeight = Math.Max(680, SystemParameters.WorkArea.Height * 0.93);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new SolidColorBrush(WpfColor.FromRgb(24, 28, 34));
            Foreground = WpfBrushes.White;

            var dockRoot = new DockPanel { LastChildFill = true };

            // 1. شريط الأزرار السفلي المثبّت دائماً
            var bottomBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(18, 22, 27)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(65, 75, 90)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(bottomBorder, Dock.Bottom);

            var btnBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnCopy = new Button
            {
                Content = "Copy Report (نسخ التقرير)",
                Width = 175, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(42, 118, 196)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0)
            };
            btnCopy.Click += (s, e) =>
            {
                if (LatestResult != null)
                {
                    Clipboard.SetText(FirePumpHydraulicCalculator.BuildTextReport(LatestResult));
                    btnCopy.Content = "Copied! (تم النسخ)";
                }
            };

            var btnInsert = new Button
            {
                Content = "Insert Table in CAD (إدراج باللوحة)",
                Width = 215, Height = 36, Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(WpfColor.FromRgb(205, 48, 48)),
                Foreground = WpfBrushes.White, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0)
            };
            btnInsert.Click += (s, e) => { RequestInsertToCad = true; DialogResult = true; Close(); };

            var btnClose = new Button
            {
                Content = "Close", Width = 85, Height = 36,
                Background = new SolidColorBrush(WpfColor.FromRgb(72, 78, 88)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnClose.Click += (s, e) => { RequestInsertToCad = false; DialogResult = false; Close(); };

            btnBar.Children.Add(btnCopy);
            btnBar.Children.Add(btnInsert);
            btnBar.Children.Add(btnClose);
            bottomBorder.Child = btnBar;
            dockRoot.Children.Add(bottomBorder);

            // 2. المحتوى القابل للتمرير
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            root.Children.Add(new TextBlock
            {
                Text = "Fire Pump, NFPA 14 Standpipe & Fire Hydrant Calculator",
                FontSize = 17, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 110, 110)),
                Margin = new Thickness(0, 0, 0, 3)
            });

            root.Children.Add(new TextBlock
            {
                Text = "NFPA 13 / NFPA 14 (Vertical, Horizontal 750 GPM, ≤80k & >80k ft² Cases, High/Low Zones) / Fire Hydrant / NFPA 20",
                FontSize = 11.5, Foreground = new SolidColorBrush(WpfColor.FromRgb(175, 195, 220)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9)
            });

            // --- القسم 1: نوع النظام والنشاط ---
            var sysGrid = CreateFormGrid();
            int rIdx = 0;

            _cmbMode = new ComboBox { Height = 27 };
            _cmbMode.Items.Add("1. Sprinklers Only (شبكة رشاشات فقط — Min 7 psi)");
            _cmbMode.Items.Add("2. FHC / Standpipe Only (صناديق حريق وصواعد فقط — NFPA 14)");
            _cmbMode.Items.Add("3. Combined: Sprinklers + FHC / Standpipe (+ Hydrant اختياري)");
            _cmbMode.Items.Add("4. External Fire Hydrants Only (عساكر الحريق الخارجية فقط)");
            _cmbMode.SelectedIndex = 2;
            _cmbMode.SelectionChanged += (s, e) => { UpdateSectionVisibility(); RecalculateLive(); };
            AddRow(sysGrid, rIdx++, "System Case (حالة النظام):", _cmbMode);

            _cmbOccupancy = new ComboBox { Height = 27 };
            foreach (var p in FirePumpHydraulicCalculator.Presets)
                _cmbOccupancy.Items.Add(p.DisplayName);
            _cmbOccupancy.SelectedIndex = 1;
            _cmbOccupancy.SelectionChanged += OnOccupancyChanged;
            AddRow(sysGrid, rIdx++, "Building Activity (نوع النشاط):", _cmbOccupancy);

            root.Children.Add(WrapSection("1. System & Occupancy Classification (النظام ونوع النشاط)", sysGrid));

            // --- القسم 2: بيانات الرشاشات (NFPA 13) ---
            var spkGrid = CreateFormGrid();
            int sRow = 0;

            _txtDensity = MakeBox("0.15");
            AddRow(spkGrid, sRow++, "Spray Density (gpm/ft²) — كثافة الرش:", _txtDensity);

            _txtDesignArea = MakeBox("1500");
            AddRow(spkGrid, sRow++, "Remote Design Area (ft²) — مساحة التصميم:", _txtDesignArea);

            _cmbKFactor = new ComboBox { Height = 26 };
            _cmbKFactor.Items.Add("K-5.6 (Standard 1/2\" — K80 Metric)");
            _cmbKFactor.Items.Add("K-8.0 (Large Orifice 3/4\" — K115 Metric)");
            _cmbKFactor.Items.Add("K-11.2 (ELO — K160 Metric)");
            _cmbKFactor.Items.Add("K-14.0 (ESFR / Storage — K200 Metric)");
            _cmbKFactor.SelectedIndex = 0;
            _cmbKFactor.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(spkGrid, sRow++, "Sprinkler Type / K-Factor (نوع الرشاش):", _cmbKFactor);

            _txtSpkArea = MakeBox("12.1");
            AddRow(spkGrid, sRow++, "Coverage Area / Sprinkler (m²):", _txtSpkArea);

            _txtImbalance = MakeBox("10");
            AddRow(spkGrid, sRow++, "Hydraulic Imbalance Factor (%):", _txtImbalance);

            _spkSectionBorder = WrapSection("2. Sprinkler Demand Parameters (NFPA 13 — Min 7 psi)", spkGrid);
            root.Children.Add(_spkSectionBorder);

            // --- القسم 3: بيانات صناديق الحريق والصواعد (NFPA 14 — مطابقة للصورة المرجعية) ---
            var fhcGrid = CreateFormGrid();
            int fRow = 0;

            _cmbFhcType = new ComboBox { Height = 26 };
            _cmbFhcType.Items.Add("Class II — 1.5\" FHC (65 psi / 4.5 bar | 100 GPM per cabinet)");
            _cmbFhcType.Items.Add("Class I/III — 2.5\" Standpipe / Landing Valve (100 psi / 6.9 bar — NFPA 14)");
            _cmbFhcType.Items.Add("Class II — 1.5\" Light Hose Reel (65 psi / 4.5 bar | 65 GPM/cab)");
            _cmbFhcType.SelectedIndex = 0;
            _cmbFhcType.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(fhcGrid, fRow++, "FHC / Standpipe Class (نوع الصندوق):", _cmbFhcType);

            _cmbNfpa14Case = new ComboBox { Height = 26 };
            _cmbNfpa14Case.Items.Add("Auto by Floor Area & Sprinklers (تلقائي حسب المساحة والنظام)");
            _cmbNfpa14Case.Items.Add("Basic 1: Vertical Riser — صاعد رأسي (Q=500 GPM, Hr=6.9 bar)");
            _cmbNfpa14Case.Items.Add("Basic 2: Horizontal Riser — صاعد أفقي (Q=750 GPM, Hr=6.9 bar)");
            _cmbNfpa14Case.Items.Add("Case 1: Area ≤ 80,000 ft² — بدون رشاشات + خراطيم فقط (Max 1250 GPM)");
            _cmbNfpa14Case.Items.Add("Case 2: Area ≤ 80,000 ft² — رشاشات + خراطيم (Max 1000 GPM)");
            _cmbNfpa14Case.Items.Add("Case 3: Area > 80,000 ft² — بدون رشاشات (500+500+250, Max 1250 GPM)");
            _cmbNfpa14Case.Items.Add("Case 4: Area > 80,000 ft² — رشاشات + خراطيم (500+500+250, Max 1000 GPM)");
            _cmbNfpa14Case.Items.Add("Special: 2-Part High & Low Zones (Area ≤ 80,000 ft² بدون رشاشات)");
            _cmbNfpa14Case.SelectedIndex = 0;
            _cmbNfpa14Case.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(fhcGrid, fRow++, "NFPA 14 Standpipe Case (حالة الكود):", _cmbNfpa14Case);

            _txtFloorAreaFt2 = MakeBox("15000");
            AddRow(fhcGrid, fRow++, "Largest Floor Area (ft²) — مساحة الدور:", _txtFloorAreaFt2);

            _txtFhcCount = MakeBox("1");
            AddRow(fhcGrid, fRow++, "Active Cabinets / Risers (عدد الصناديق/الصواعد):", _txtFhcCount);

            _chkDirectAlgebraic = new CheckBox
            {
                Content = "Direct Algebraic Sum in Combined Mode (الجمع الجبري المباشر: رش + صناديق + عسكري بدون فرض زيادة)",
                IsChecked = true,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(135, 240, 175)),
                FontSize = 11.8, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 2)
            };
            _chkDirectAlgebraic.Checked += (s, e) => RecalculateLive();
            _chkDirectAlgebraic.Unchecked += (s, e) => RecalculateLive();

            _chkFullySprinklered = new CheckBox
            {
                Content = "Building Fully Sprinklered (Apply NFPA 14 1000 GPM Cap instead of 1250 GPM)",
                IsChecked = true,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(215, 225, 238)),
                FontSize = 11.8, Margin = new Thickness(0, 2, 0, 2)
            };
            _chkFullySprinklered.Checked += (s, e) => RecalculateLive();
            _chkFullySprinklered.Unchecked += (s, e) => RecalculateLive();

            var fhcStack = new StackPanel();
            fhcStack.Children.Add(fhcGrid);
            fhcStack.Children.Add(_chkDirectAlgebraic);
            fhcStack.Children.Add(_chkFullySprinklered);

            _fhcSectionBorder = WrapSection("3. FHC & NFPA 14 Standpipe Cases (صناديق الحريق وحالات NFPA 14)", fhcStack);
            root.Children.Add(_fhcSectionBorder);

            // --- القسم 4: عسكري الحريق الخارجي (External Fire Hydrant) ---
            var hydrGrid = CreateFormGrid();
            int hyRow = 0;

            _chkIncludeHydrant = new CheckBox
            {
                Content = "Include External Fire Hydrant Demand (إضافة عسكري حريق خارجي للشبكة)",
                IsChecked = false,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5)
            };
            _chkIncludeHydrant.Checked += (s, e) => RecalculateLive();
            _chkIncludeHydrant.Unchecked += (s, e) => RecalculateLive();

            _txtHydrantCount = MakeBox("1");
            AddRow(hydrGrid, hyRow++, "Active Fire Hydrants (عدد عساكر الحريق):", _txtHydrantCount);

            _cmbHydrantFlow = new ComboBox { Height = 26 };
            _cmbHydrantFlow.Items.Add("250 GPM per Hydrant (1× 2.5\" Outlet — SBC 801 / Standard)");
            _cmbHydrantFlow.Items.Add("500 GPM per Hydrant (2× 2.5\" Outlets — Industrial / High Hazard)");
            _cmbHydrantFlow.SelectedIndex = 0;
            _cmbHydrantFlow.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(hydrGrid, hyRow++, "Flow per Fire Hydrant (تدفق العسكري):", _cmbHydrantFlow);

            _txtHydrantPsi = MakeBox("65");
            AddRow(hydrGrid, hyRow++, "Hydrant Residual Pressure (psi — 65 أو 100):", _txtHydrantPsi);

            var hydrStack = new StackPanel();
            hydrStack.Children.Add(_chkIncludeHydrant);
            hydrStack.Children.Add(hydrGrid);
            _hydrantSectionBorder = WrapSection("4. External Fire Hydrant (عسكري الحريق الخارجي — NFPA 24 / SBC 801)", hydrStack);
            root.Children.Add(_hydrantSectionBorder);

            // --- القسم 5: الارتفاع وفواقد الاحتكاك ---
            var hydGrid = CreateFormGrid();
            int hRow = 0;

            _txtHeightM = MakeBox("15");
            AddRow(hydGrid, hRow++, "Highest Fire Floor Elevation (m) — الارتفاع:", _txtHeightM);

            _txtPipeLenM = MakeBox("100");
            AddRow(hydGrid, hRow++, "Approx. Pipe Run to Farthest Point (m):", _txtPipeLenM);

            _txtFittingsPct = MakeBox("25");
            AddRow(hydGrid, hRow++, "Fittings & Valves Equivalent Length (%):", _txtFittingsPct);

            _cmbPipeSize = new ComboBox { Height = 26 };
            foreach (var ps in FirePumpHydraulicCalculator.PipeSizes)
                _cmbPipeSize.Items.Add(ps.Label);
            _cmbPipeSize.SelectedIndex = 3; // DN100 (4") default
            _cmbPipeSize.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(hydGrid, hRow++, "Main Pipe Diameter (مقاس الماسورة الرئيسية):", _cmbPipeSize);

            _cmbCFactor = new ComboBox { Height = 26 };
            _cmbCFactor.Items.Add("C = 120 (Wet Black Steel SCH40 — Standard)");
            _cmbCFactor.Items.Add("C = 100 (Dry Steel / Pre-Action System)");
            _cmbCFactor.Items.Add("C = 150 (HDPE / CPVC / Copper)");
            _cmbCFactor.SelectedIndex = 0;
            _cmbCFactor.SelectionChanged += (s, e) => RecalculateLive();
            AddRow(hydGrid, hRow++, "Pipe Roughness C-Factor (هازن ويليامز):", _cmbCFactor);

            _txtSafetyPct = MakeBox("10");
            AddRow(hydGrid, hRow++, "Safety Factor on Total Head (%):", _txtSafetyPct);

            _txtDurationMin = MakeBox("60");
            AddRow(hydGrid, hRow++, "Water Supply Duration (min) — زمن التخزين:", _txtDurationMin);

            root.Children.Add(WrapSection("5. Building Height & Friction Loss (الارتفاع وفقد الضغط)", hydGrid));

            // --- بطاقة النتائج الحية (Live Results Card) ---
            var resBorder = new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(32, 39, 49)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(205, 65, 65)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 4, 0, 4)
            };

            var resStack = new StackPanel();
            resStack.Children.Add(new TextBlock
            {
                Text = "Live Fire Pump Duty Point & NFPA 20 Selection (نتائج حساب المضخة)",
                FontSize = 13.5, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 210, 100)),
                Margin = new Thickness(0, 0, 0, 5)
            });

            _lblHazardSummary = MakeResultText(11.8, FontWeights.Normal, new SolidColorBrush(WpfColor.FromRgb(185, 215, 245)));
            _lblDemandSummary = MakeResultText(12.2, FontWeights.SemiBold, WpfBrushes.White);
            _lblHeadBreakdown = MakeResultText(11.8, FontWeights.Normal, new SolidColorBrush(WpfColor.FromRgb(215, 225, 235)));
            _lblMainPump = MakeResultText(14.5, FontWeights.Bold, new SolidColorBrush(WpfColor.FromRgb(120, 240, 155)));
            _lblJockeyAndTank = MakeResultText(12.2, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(140, 215, 255)));
            _lblWarnings = MakeResultText(11.8, FontWeights.SemiBold, new SolidColorBrush(WpfColor.FromRgb(255, 175, 90)));

            resStack.Children.Add(_lblHazardSummary);
            resStack.Children.Add(_lblDemandSummary);
            resStack.Children.Add(_lblHeadBreakdown);
            resStack.Children.Add(_lblMainPump);
            resStack.Children.Add(_lblJockeyAndTank);
            resStack.Children.Add(_lblWarnings);
            resBorder.Child = resStack;
            root.Children.Add(resBorder);

            scroll.Content = root;
            dockRoot.Children.Add(scroll);
            Content = dockRoot;

            foreach (var tb in new[]
            {
                _txtDensity, _txtDesignArea, _txtSpkArea, _txtImbalance,
                _txtFloorAreaFt2, _txtFhcCount, _txtHydrantCount, _txtHydrantPsi,
                _txtHeightM, _txtPipeLenM, _txtFittingsPct, _txtSafetyPct, _txtDurationMin
            })
            {
                tb.TextChanged += (s, e) => RecalculateLive();
            }

            UpdateSectionVisibility();
            RecalculateLive();
        }

        private Grid CreateFormGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private Border WrapSection(string title, UIElement body)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title, FontSize = 12.2, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(130, 195, 255)),
                Margin = new Thickness(0, 0, 0, 5)
            });
            sp.Children.Add(body);

            return new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(31, 36, 44)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(60, 70, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(12, 8, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Child = sp
            };
        }

        private void AddRow(Grid g, int row, string label, UIElement ctrl)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var tb = new TextBlock
            {
                Text = label, VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.8, Foreground = new SolidColorBrush(WpfColor.FromRgb(225, 232, 240))
            };
            Grid.SetRow(tb, row); Grid.SetColumn(tb, 0);
            Grid.SetRow(ctrl, row); Grid.SetColumn(ctrl, 1);
            g.Children.Add(tb); g.Children.Add(ctrl);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new SolidColorBrush(WpfColor.FromRgb(42, 49, 60)), Foreground = WpfBrushes.White,
            BorderBrush = new SolidColorBrush(WpfColor.FromRgb(82, 94, 112))
        };

        private TextBlock MakeResultText(double size, FontWeight weight, Brush brush) => new TextBlock
        {
            FontSize = size, FontWeight = weight, Foreground = brush,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2)
        };

        private void OnOccupancyChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            int idx = Math.Max(0, _cmbOccupancy.SelectedIndex);
            var p = FirePumpHydraulicCalculator.Presets[idx];

            _updating = true;
            try
            {
                _txtDensity.Text = p.DensityGpmFt2.ToString("0.00", CultureInfo.InvariantCulture);
                _txtDesignArea.Text = p.DesignAreaFt2.ToString("0", CultureInfo.InvariantCulture);
                _txtSpkArea.Text = p.DefaultSpkAreaM2.ToString("0.0", CultureInfo.InvariantCulture);
                _txtDurationMin.Text = p.DurationMinutes.ToString(CultureInfo.InvariantCulture);
            }
            finally { _updating = false; }
            RecalculateLive();
        }

        private void UpdateSectionVisibility()
        {
            var mode = (FireSystemCalcMode)Math.Max(0, _cmbMode.SelectedIndex);
            _spkSectionBorder.Visibility = (mode == FireSystemCalcMode.SprinklersOnly || mode == FireSystemCalcMode.Combined)
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            _fhcSectionBorder.Visibility = (mode == FireSystemCalcMode.FhcOnly || mode == FireSystemCalcMode.Combined)
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (mode == FireSystemCalcMode.HydrantOnly)
                _chkIncludeHydrant.IsChecked = true;
        }

        private void RecalculateLive()
        {
            if (_updating) return;

            var mode = (FireSystemCalcMode)Math.Max(0, _cmbMode.SelectedIndex);
            var preset = FirePumpHydraulicCalculator.Presets[Math.Max(0, _cmbOccupancy.SelectedIndex)];

            double[] kVals = { 5.6, 8.0, 11.2, 14.0 };
            double kFactor = kVals[Math.Max(0, _cmbKFactor.SelectedIndex)];

            double[] cVals = { 120.0, 100.0, 150.0 };
            double cFactor = cVals[Math.Max(0, _cmbCFactor.SelectedIndex)];

            var pipeSize = FirePumpHydraulicCalculator.PipeSizes[Math.Max(0, _cmbPipeSize.SelectedIndex)];
            double hydFlowEach = _cmbHydrantFlow.SelectedIndex == 1 ? 500.0 : 250.0;

            LatestResult = FirePumpHydraulicCalculator.Calculate(
                mode: mode,
                preset: preset,
                densityGpmFt2: ParseDbl(_txtDensity.Text, preset.DensityGpmFt2),
                designAreaFt2: ParseDbl(_txtDesignArea.Text, preset.DesignAreaFt2),
                kFactor: kFactor,
                areaPerSpkM2: ParseDbl(_txtSpkArea.Text, preset.DefaultSpkAreaM2),
                hydraulicImbalancePct: ParseDblNonNeg(_txtImbalance.Text, 10.0),
                fhcTypeIndex: Math.Max(0, _cmbFhcType.SelectedIndex),
                fhcCount: (int)Math.Max(1, Math.Round(ParseDbl(_txtFhcCount.Text, 1.0))),
                nfpa14Case: (Nfpa14HydraulicCase)Math.Max(0, _cmbNfpa14Case.SelectedIndex),
                floorAreaFt2: ParseDbl(_txtFloorAreaFt2.Text, 15000.0),
                nfpa14FullySprinkleredCap: _chkFullySprinklered.IsChecked == true,
                directAlgebraicSum: _chkDirectAlgebraic.IsChecked == true,
                includeHydrant: _chkIncludeHydrant.IsChecked == true,
                hydrantCount: (int)Math.Max(1, Math.Round(ParseDbl(_txtHydrantCount.Text, 1.0))),
                flowPerHydrantGpm: hydFlowEach,
                hydrantResidualPsi: ParseDbl(_txtHydrantPsi.Text, 65.0),
                highestFloorHeightM: ParseDblNonNeg(_txtHeightM.Text, 15.0),
                pipeLengthM: ParseDbl(_txtPipeLenM.Text, 100.0),
                fittingsPct: ParseDblNonNeg(_txtFittingsPct.Text, 25.0),
                pipeSize: pipeSize,
                cFactor: cFactor,
                safetyMarginPct: ParseDblNonNeg(_txtSafetyPct.Text, 10.0),
                durationMinutes: (int)Math.Max(15, Math.Round(ParseDbl(_txtDurationMin.Text, preset.DurationMinutes))));

            var r = LatestResult;

            _lblHazardSummary.Text =
                $"Classification: {r.HazardClass}  |  Density: {r.DensityGpmFt2:0.00} gpm/ft² ({r.DensityMmMin:0.0} mm/min)  |  Area: {r.DesignAreaFt2:0} ft² ({r.DesignAreaM2:0.0} m²)";

            if (r.Mode == FireSystemCalcMode.SprinklersOnly)
            {
                _lblDemandSummary.Text =
                    $"Sprinkler Demand: {r.SprinklerFlowGpm:0.0} GPM ({r.OperatingSprinklers} heads @ {r.GoverningSpkHeadPsi:0.0} psi)" +
                    (r.IncludeHydrant ? $" + Hydrant ({r.HydrantFlowGpm:0} GPM) = {r.TotalFlowGpm:0.0} GPM" : "");
            }
            else if (r.Mode == FireSystemCalcMode.FhcOnly)
            {
                _lblDemandSummary.Text =
                    $"{r.Nfpa14CaseSummary}" + (r.IncludeHydrant ? $"  +  Hydrant ({r.HydrantFlowGpm:0} GPM)  →  Total = {r.TotalFlowGpm:0.0} GPM" : "");
            }
            else if (r.Mode == FireSystemCalcMode.HydrantOnly)
            {
                _lblDemandSummary.Text =
                    $"Fire Hydrant Demand: {r.HydrantCount} × {r.FlowPerHydrantGpm:0} GPM = {r.HydrantFlowGpm:0.0} GPM @ {r.HydrantResidualPsi:0} psi ({r.HydrantResidualPsi / 14.50377:0.1} bar)";
            }
            else
            {
                string hydPart = r.IncludeHydrant ? $" + Hydrant ({r.HydrantFlowGpm:0} GPM)" : "";
                string sumTag = r.DirectAlgebraicSum ? "Algebraic Sum" : "NFPA 13/14";
                _lblDemandSummary.Text =
                    $"Combined ({sumTag}): Spk ({r.SprinklerFlowGpm:0.0}) + FHC ({r.FhcFlowGpm:0.0}){hydPart}  →  Total = {r.TotalFlowGpm:0.0} GPM\n" +
                    $"Standpipe / FHC Basis: {r.Nfpa14CaseSummary}";
            }

            _lblHeadBreakdown.Text =
                $"Head: Residual {r.GoverningResidualPsi:0.0} psi + Static {r.StaticHeadPsi:0.0} psi ({r.HighestFloorHeightM:0.#}m) + Friction {r.FrictionLossPsi:0.0} psi (v={r.VelocityMs:0.00} m/s) + {r.SafetyMarginPercent:0}% = {r.TotalHeadPsi:0.0} psi ({r.TotalHeadBar:0.00} bar)";

            _lblMainPump.Text =
                $"NFPA 20 Recommended Pump:  {r.Nfpa20RatedGpm} GPM  @  {r.RatedHeadBar:0.0} Bar ({r.RatedHeadPsi:0} psi)   [Calc: {r.TotalFlowGpm:0.0} GPM @ {r.TotalHeadBar:0.00} Bar]";

            _lblJockeyAndTank.Text =
                $"Jockey: {r.JockeyGpm} GPM @ {r.JockeyBar:0.0} Bar   |   Motor: ~{r.EstimatedMotorKw:0.0} kW ({r.EstimatedMotorHp:0.0} HP)   |   Fire Tank ({r.DurationMinutes} min): {r.TankVolumeM3:0.0} m³ ({r.TankVolumeGallons:0} Gal)";

            if (r.Warnings.Count > 0)
            {
                _lblWarnings.Text = "Note / Warning: " + string.Join(" | ", r.Warnings);
                _lblWarnings.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 175, 90));
                _lblWarnings.Visibility = System.Windows.Visibility.Visible;
            }
            else
            {
                _lblWarnings.Text = "Hydraulics OK — Flow, Velocity & Residual Pressures satisfy NFPA 13 / 14 / 20 / 24.";
                _lblWarnings.Foreground = new SolidColorBrush(WpfColor.FromRgb(120, 235, 150));
                _lblWarnings.Visibility = System.Windows.Visibility.Visible;
            }
        }

        private static double ParseDbl(string text, double fallback)
        {
            if (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0)
                return v;
            return fallback;
        }

        private static double ParseDblNonNeg(string text, double fallback)
        {
            if (double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0)
                return v;
            return fallback;
        }
    }

    public class FirePumpCalculatorCommands
    {
        [CommandMethod("FIRE_PUMP_CALC")]
        public void OpenFirePumpCalculator()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var dlg = new FirePumpCalculatorDialog();
            bool? ok = AcadApp.ShowModalWindow(dlg);

            if (ok == true && dlg.RequestInsertToCad && dlg.LatestResult != null)
            {
                PromptPointResult ppr = ed.GetPoint("\nPick top-left corner to place Fire Pump Calculation Summary Table: ");
                if (ppr.Status != PromptStatus.OK) return;

                InsertCalcSheetInCad(db, new Point3d(ppr.Value.X, ppr.Value.Y, 0.0), dlg.LatestResult);
                ed.WriteMessage($"\n[Fire Pump Calc] Inserted calculation table ({dlg.LatestResult.Nfpa20RatedGpm} GPM @ {dlg.LatestResult.RatedHeadBar:0.0} Bar).");
            }
        }

        private void InsertCalcSheetInCad(Database db, Point3d topLeft, FirePumpCalcResult r)
        {
            PipeCatalog.EnsurePipeLayersExist(db);

            double wCol1 = 3600.0;
            double wCol2 = 5200.0;
            double totalW = wCol1 + wCol2;
            double titleH = 600.0;
            double rowH = 420.0;

            string modeLabel = r.Mode == FireSystemCalcMode.SprinklersOnly ? "Sprinklers Only (NFPA 13)"
                : r.Mode == FireSystemCalcMode.FhcOnly ? "FHC / Standpipe Only (NFPA 14)"
                : r.Mode == FireSystemCalcMode.HydrantOnly ? "External Fire Hydrants Only (NFPA 24)"
                : "Combined: Sprinklers + FHC/Standpipe" + (r.IncludeHydrant ? " + Fire Hydrant" : "");

            var rows = new List<(string K, string V, short Color)>
            {
                ("System Mode", modeLabel, 7),
                ("Hazard Class", r.HazardClass, 7),
                ("Sprinkler Demand (NFPA 13)", (r.Mode == FireSystemCalcMode.FhcOnly || r.Mode == FireSystemCalcMode.HydrantOnly) ? "N/A" : $"{r.SprinklerFlowGpm:0.0} GPM ({r.OperatingSprinklers} heads, K={r.KFactor:0.0} @ {r.GoverningSpkHeadPsi:0.0} psi)", 7),
                ("Standpipe / FHC (NFPA 14)", (r.Mode == FireSystemCalcMode.SprinklersOnly || r.Mode == FireSystemCalcMode.HydrantOnly) ? "N/A" : r.Nfpa14CaseSummary, 7),
                ("External Fire Hydrant", r.IncludeHydrant ? $"{r.HydrantCount} × {r.FlowPerHydrantGpm:0} GPM = {r.HydrantFlowGpm:0.0} GPM @ {r.HydrantResidualPsi:0} psi" : "N/A", 7),
                ("Highest Fire Floor / Static", $"{r.HighestFloorHeightM:0.0} m  ->  Static Head = {r.StaticHeadPsi:0.0} psi ({r.StaticHeadPsi / 14.50377:0.00} bar)", 7),
                ("Pipe Run & Friction Loss", $"{r.PipeLengthM:0}m (+{r.FittingsPercent:0}% fit.), C={r.CFactor:0} -> {r.FrictionLossPsi:0.0} psi (v={r.VelocityMs:0.00} m/s)", 7),
                ("Calculated Duty Point", $"{r.TotalFlowGpm:0.0} GPM ({r.TotalFlowLpm:0} L/min) @ {r.TotalHeadPsi:0.0} psi ({r.TotalHeadBar:0.00} Bar)", 2),
                ("NFPA 20 Main Pump (E+D)", $"{r.Nfpa20RatedGpm} GPM @ {r.RatedHeadBar:0.0} Bar ({r.RatedHeadPsi:0} psi)  |  ~{r.EstimatedMotorKw:0.0} kW ({r.EstimatedMotorHp:0.0} HP)", 3),
                ("Jockey Pump & Fire Tank", $"Jockey: {r.JockeyGpm} GPM @ {r.JockeyBar:0.0} Bar  |  Tank ({r.DurationMinutes}m): {r.TankVolumeM3:0.0} m³", 4)
            };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double x0 = topLeft.X;
                double yCur = topLeft.Y;

                AddBox(tr, space, x0, yCur - titleH, x0 + totalW, yCur, 18.0, 1);
                AddText(tr, space, "FIRE PUMP, NFPA 14 STANDPIPE & HYDRANT CALCULATION SHEET", new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), 175.0, AttachmentPoint.MiddleCenter, 2);
                yCur -= titleH;

                foreach (var row in rows)
                {
                    double yBot = yCur - rowH;
                    double yMid = yCur - rowH * 0.5;
                    AddLine(tr, space, x0, yBot, x0 + totalW, yBot, 8);
                    AddLine(tr, space, x0 + wCol1, yCur, x0 + wCol1, yBot, 8);
                    AddText(tr, space, row.K, new Point3d(x0 + 140.0, yMid, 0), 112.0, AttachmentPoint.MiddleLeft, 7);
                    AddText(tr, space, row.V, new Point3d(x0 + wCol1 + 140.0, yMid, 0), 108.0, AttachmentPoint.MiddleLeft, row.Color);
                    yCur = yBot;
                }

                double footerH = 340.0;
                AddBox(tr, space, x0, yCur - footerH, x0 + totalW, yCur, 10.0, 8);
                AddText(tr, space, "Prepared by eng.ahmed reda — Senior mechanical engineer | +966567161956", new Point3d(x0 + totalW * 0.5, yCur - footerH * 0.5, 0), 100.0, AttachmentPoint.MiddleCenter, 8);
                yCur -= footerH;

                AddBox(tr, space, x0, yCur, x0 + totalW, topLeft.Y, 20.0, 7);
                tr.Commit();
            }
        }

        private static void AddBox(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short color)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true; pl.Layer = PipeCatalog.PipeTagLayer; pl.ColorIndex = color;
            space.AppendEntity(pl); tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddLine(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { Layer = PipeCatalog.PipeTagLayer, ColorIndex = color };
            space.AppendEntity(l); tr.AddNewlyCreatedDBObject(l, true);
        }

        private static void AddText(Transaction tr, BlockTableRecord space, string text, Point3d loc, double height, AttachmentPoint attach, short color)
        {
            var mt = new MText { Layer = PipeCatalog.PipeTagLayer, Location = loc, TextHeight = height, Attachment = attach, ColorIndex = color, Contents = text };
            space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
        }
    }
}
