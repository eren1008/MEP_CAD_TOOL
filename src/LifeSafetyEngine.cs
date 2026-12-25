using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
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
    public enum FireWallRating
    {
        Hour1 = 1,
        Hour2 = 2,
        Hour3 = 3,
        Hour4 = 4,
        SmokeBarrier = 0
    }

    public enum LifeSafetySymbolType
    {
        EXIT,    // Illuminated Exit Sign w/ Arrow
        EM,      // Emergency Lighting Unit
        FE,      // Portable Fire Extinguisher (ABC / CO2)
        AOR,     // Area of Refuge / Rescue Assistance
        DISCH    // Final Exit Discharge Arrow
    }

    public class OccupantSubCategory
    {
        public string Name { get; set; }
        public double FactorM2PerPerson { get; set; }
    }

    public class OccupantMainGroup
    {
        public string Code { get; set; }
        public string DisplayName { get; set; }
        public List<OccupantSubCategory> SubCategories { get; set; } = new List<OccupantSubCategory>();
    }

    public class OccupancyProtectionProfile
    {
        public string GroupCode { get; set; }
        public string GroupTitle { get; set; }
        public string ExitStairRating { get; set; }
        public string ElevatorLobbyReq { get; set; }
        public string ElevatorShaftRating { get; set; }
        public string ElectricalRoomRating { get; set; }
        public string FirePumpRoomRating { get; set; }
        public string MechBoilerRoomRating { get; set; }
        public string CorridorRatingSprk { get; set; }
        public string CorridorRatingNonSprk { get; set; }
        public double MaxTravelSprkM { get; set; }
        public double MaxTravelNonSprkM { get; set; }
        public double MaxCommonPathSprkM { get; set; }
        public double MaxCommonPathNonSprkM { get; set; }
        public double MaxDeadEndSprkM { get; set; }
        public double MaxDeadEndNonSprkM { get; set; }
        public double DefaultOccLoadFactorM2 { get; set; } = 14.0;
        public int SingleExitMaxOcc { get; set; } = 49;
        public double MinCorridorWidthMm { get; set; } = 1120.0;
    }

    /// <summary>
    /// محرك قواعد الامتثال القياسية لكود البناء السعودي (SBC 201 / SBC 801 / NFPA 101)
    /// </summary>
    public static class LifeSafetyCodeRules
    {
        public const double MinClearDoorWidthMm = 815.0; // SBC 201 Sec. 1010.1.1 (32 in clear)

        /// <summary>
        /// عدد المخارج المطلوبة حسب SBC 201 Table 1006.2.1 & Table 1006.3.2
        /// </summary>
        public static int GetRequiredExitCount(
            int totalPersons, OccupancyProtectionProfile prof, double actualCommonPathM, bool isSprinklered)
        {
            if (totalPersons > 1000) return 4;
            if (totalPersons > 500) return 3;

            int singleMax = prof != null && prof.SingleExitMaxOcc > 0 ? prof.SingleExitMaxOcc : 49;
            double maxCp = prof != null
                ? (isSprinklered ? prof.MaxCommonPathSprkM : prof.MaxCommonPathNonSprkM)
                : (isSprinklered ? 30.0 : 23.0);

            if (totalPersons > singleMax || actualCommonPathM > maxCp + 0.05)
                return 2;

            return 1;
        }

        /// <summary>
        /// معاملات عرض المسالك القياسية حسب SBC 201 Sec. 1005.3 (5.0 مم/شخص للأبواب والممرات و 7.6 مم/شخص للسلالم)
        /// </summary>
        public static void GetEgressWidthFactorsMmPerPerson(out double doorCorridorFactorMm, out double stairFactorMm)
        {
            doorCorridorFactorMm = 5.0; // 0.2 in/person
            stairFactorMm = 7.6;        // 0.3 in/person
        }

        /// <summary>
        /// أدنى عرض صافي للممر حسب SBC 201 Table 1020.2
        /// </summary>
        public static double GetMinCorridorWidthMm(OccupancyProtectionProfile prof, int totalPersons)
        {
            string code = (prof?.GroupCode ?? "B").ToUpperInvariant();
            if (code.StartsWith("I-2")) return 2440.0;
            if (code == "E" && totalPersons >= 100) return 1830.0;
            if (totalPersons < 50) return 915.0;
            return prof != null && prof.MinCorridorWidthMm > 100.0 ? prof.MinCorridorWidthMm : 1120.0;
        }

        /// <summary>
        /// اشتراط قضيب الدفع الطارئ Panic Hardware حسب SBC 201 Sec. 1010.1.10
        /// </summary>
        public static bool IsPanicHardwareRequired(string groupCode, int totalPersons)
        {
            string c = (groupCode ?? "").ToUpperInvariant();
            if (c.StartsWith("H")) return true;
            return totalPersons >= 50 && (c == "A" || c == "E");
        }

        /// <summary>
        /// تصنيف مقاومة الحريق لأبواب الغرف والسلالم حسب SBC 201 Table 716.1(2)
        /// </summary>
        public static string GetFireDoorRatingTag(FireWallRating wallRating, bool isExitOrShaftEnclosure)
        {
            if (wallRating == FireWallRating.Hour3 || wallRating == FireWallRating.Hour4)
                return "FD 180";
            if (wallRating == FireWallRating.Hour2)
                return "FD 90";
            if (wallRating == FireWallRating.Hour1)
                return isExitOrShaftEnclosure ? "FD 60" : "FD 45";
            return "SD 20";
        }

        public static FireWallRating ResolveBarrierRating(ArchSpaceKind kind, bool isHighRise)
        {
            switch (kind)
            {
                case ArchSpaceKind.ExitStair:
                case ArchSpaceKind.ElevatorShaft:
                case ArchSpaceKind.ServiceShaft:
                    return isHighRise ? FireWallRating.Hour2 : FireWallRating.Hour1;
                case ArchSpaceKind.ElectricalRoom:
                case ArchSpaceKind.FirePumpRoom:
                    return FireWallRating.Hour2;
                case ArchSpaceKind.ElevatorLobby:
                case ArchSpaceKind.MechanicalRoom:
                case ArchSpaceKind.StorageRoom:
                    return FireWallRating.Hour1;
                default:
                    return FireWallRating.SmokeBarrier;
            }
        }
    }

    /// <summary>
    /// كتالوج كود البناء السعودي (SBC 201 / SBC 801) و NFPA 101 / IBC لأحمال الإشغال ومتطلبات الحماية ومسافات الهروب
    /// </summary>
    public static class LifeSafetyCatalog
    {
        public const string Wall1HrLayer = "LS-WALL-1HR";
        public const string Wall2HrLayer = "LS-WALL-2HR";
        public const string Wall3HrLayer = "LS-WALL-3HR";
        public const string Wall4HrLayer = "LS-WALL-4HR";
        public const string SmokeBarrierLayer = "LS-SMOKE-BARRIER";
        public const string OccLoadLayer = "LS-OCC-LOAD";
        public const string TravelPassLayer = "LS-TRAVEL-PASS";
        public const string TravelFailLayer = "LS-TRAVEL-FAIL";
        public const string StairLayer = "LS-STAIR-EXIT";
        public const string SymbolLayer = "LS-SYMBOLS";
        public const string TagLayer = "LS-TAG";

        public const string AppName = "HVAC_LS_APP";

        public static readonly OccupantMainGroup[] OccupancyGroups =
        {
            new OccupantMainGroup
            {
                Code = "A",
                DisplayName = "Group A — Assembly (التجمعات والمساجد والقاعات)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Mosque / Prayer Hall — مصلى / مسجد (0.65 m²/person)", FactorM2PerPerson = 0.65 },
                    new OccupantSubCategory { Name = "Assembly Concentrated — Chairs Only / Theater (0.65 m²/person)", FactorM2PerPerson = 0.65 },
                    new OccupantSubCategory { Name = "Assembly Unconcentrated — Tables & Chairs / Dining / Café (1.40 m²/person)", FactorM2PerPerson = 1.40 },
                    new OccupantSubCategory { Name = "Standing Space / Waiting Area (0.46 m²/person)", FactorM2PerPerson = 0.46 },
                    new OccupantSubCategory { Name = "Exhibition / Gallery / Gym Floor (2.80 m²/person)", FactorM2PerPerson = 2.80 },
                    new OccupantSubCategory { Name = "Stage / Platform Area (1.40 m²/person)", FactorM2PerPerson = 1.40 }
                }
            },
            new OccupantMainGroup
            {
                Code = "I",
                DisplayName = "Group I — Institutional / Healthcare (المستشفيات والرعاية الصحية)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Hospital — Inpatient Treatment Areas (22.30 m²/person)", FactorM2PerPerson = 22.30 },
                    new OccupantSubCategory { Name = "Hospital — Sleeping / Patient Wards (11.10 m²/person)", FactorM2PerPerson = 11.10 },
                    new OccupantSubCategory { Name = "Hospital — Outpatient / Clinics / Exam Rooms (9.30 m²/person)", FactorM2PerPerson = 9.30 },
                    new OccupantSubCategory { Name = "Nursing Home / Assisted Living (11.10 m²/person)", FactorM2PerPerson = 11.10 },
                    new OccupantSubCategory { Name = "Detention / Correctional Facility (11.10 m²/person)", FactorM2PerPerson = 11.10 }
                }
            },
            new OccupantMainGroup
            {
                Code = "B",
                DisplayName = "Group B — Business (الإداري والمكاتب والبنوك)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "General Office / Admin Area — SBC 201 (14.00 m²/person)", FactorM2PerPerson = 14.00 },
                    new OccupantSubCategory { Name = "Concentrated Business / Call Center / Control Room (4.65 m²/person)", FactorM2PerPerson = 4.65 },
                    new OccupantSubCategory { Name = "Bank / Customer Service Hall (9.30 m²/person)", FactorM2PerPerson = 9.30 }
                }
            },
            new OccupantMainGroup
            {
                Code = "E",
                DisplayName = "Group E — Educational (التعليمي والمدارس والحضانات)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Classroom Area — الفصول الدراسية (1.90 m²/person)", FactorM2PerPerson = 1.90 },
                    new OccupantSubCategory { Name = "Vocational / Labs / Workshops (4.60 m²/person)", FactorM2PerPerson = 4.60 },
                    new OccupantSubCategory { Name = "Daycare / Kindergarten — حضانة أطفال (3.30 m²/person)", FactorM2PerPerson = 3.30 }
                }
            },
            new OccupantMainGroup
            {
                Code = "M",
                DisplayName = "Group M — Mercantile (التجاري والمحلات والمولات)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Retail / Sales Floor / Mall — صالات البيع (5.60 m²/person)", FactorM2PerPerson = 5.60 },
                    new OccupantSubCategory { Name = "Storage / Stock / Shipping in Retail (27.90 m²/person)", FactorM2PerPerson = 27.90 }
                }
            },
            new OccupantMainGroup
            {
                Code = "R",
                DisplayName = "Group R — Residential (السكني والفنادق والشقق)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Hotel / Motel / Dormitory / Apartment (18.60 m²/person)", FactorM2PerPerson = 18.60 }
                }
            },
            new OccupantMainGroup
            {
                Code = "F",
                DisplayName = "Group F — Factory / Industrial (المصانع والورش الإنتاجية)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Industrial / Manufacturing Floor (9.30 m²/person)", FactorM2PerPerson = 9.30 }
                }
            },
            new OccupantMainGroup
            {
                Code = "S",
                DisplayName = "Group S — Storage & Parking (المخازن والجراجات وغرف المعدات)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Parking Garage — مواقف السيارات (18.60 m²/person)", FactorM2PerPerson = 18.60 },
                    new OccupantSubCategory { Name = "Accessory Storage / Mechanical Room (27.90 m²/person)", FactorM2PerPerson = 27.90 },
                    new OccupantSubCategory { Name = "Warehouse / Bulk Storage (46.50 m²/person)", FactorM2PerPerson = 46.50 }
                }
            },
            new OccupantMainGroup
            {
                Code = "CUSTOM",
                DisplayName = "Custom — Manual Load Factor (إدخال القيمة بنفسك)",
                SubCategories = new List<OccupantSubCategory>
                {
                    new OccupantSubCategory { Name = "Enter Custom Factor (m²/person) below", FactorM2PerPerson = 10.00 }
                }
            }
        };

        public static readonly OccupancyProtectionProfile[] ProtectionProfiles =
        {
            new OccupancyProtectionProfile
            {
                GroupCode = "B",
                GroupTitle = "Group B — Business / Offices (مكاتب وإداري)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories) — Door 90 / 60 min",
                ElevatorLobbyReq = "Required if High-Rise (>23m) or >3 stories non-sprk (1-HR Smoke-Tight)",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR (Transformer / MV Switchgear) | 1-HR (Main LV Room)",
                FirePumpRoomRating = "2-HR Fire Barrier (or 1-HR if fully sprinklered per NFPA 20)",
                MechBoilerRoomRating = "1-HR Fire Barrier (or automatic sprinkler protection)",
                CorridorRatingSprk = "0-HR (Non-rated if fully sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition (Occ > 30)",
                MaxTravelSprkM = 91.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 30.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 14.0, SingleExitMaxOcc = 49, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "A",
                GroupTitle = "Group A — Assembly / Mosques / Halls (تجمعات ومساجد)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories) — Panic Hardware Req. (>=50P)",
                ElevatorLobbyReq = "Required if High-Rise (>23m) or opening into exit corridor",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR (Transformer / Generator) | 1-HR (Main LV Room)",
                FirePumpRoomRating = "2-HR Fire Barrier (Dedicated access)",
                MechBoilerRoomRating = "1-HR Fire Barrier + Fire/Smoke Dampers",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition (Occ > 30)",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 23.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 6.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 1.40, SingleExitMaxOcc = 49, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "I-2",
                GroupTitle = "Group I-2 — Hospitals / Healthcare (مستشفيات ورعاية)",
                ExitStairRating = "2-HR Fire Barrier + Smoke Compartments (min 2 per floor)",
                ElevatorLobbyReq = "1-HR Smoke-Tight Elevator Lobby Required on all patient floors",
                ElevatorShaftRating = "2-HR Fire Barrier",
                ElectricalRoomRating = "2-HR Fire Barrier (Normal & Essential/Emergency Power separated)",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier (2-HR for >400,000 BTU/h fuel-fired)",
                CorridorRatingSprk = "Smoke Partition (0-HR fire / Smoke-tight self-closing doors)",
                CorridorRatingNonSprk = "1-HR Fire Barrier (Sprinklers mandatory in new I-2)",
                MaxTravelSprkM = 61.0, MaxTravelNonSprkM = 45.0,
                MaxCommonPathSprkM = 23.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 6.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 11.10, SingleExitMaxOcc = 10, MinCorridorWidthMm = 2440.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "E",
                GroupTitle = "Group E — Educational / Schools (مدارس وتعليمي)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories) — Panic Hardware Req. (>=50P)",
                ElevatorLobbyReq = "Required if High-Rise (>23m)",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR (Transformer / Generator) | 1-HR (Main LV)",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition (Occ > 30)",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 23.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 1.90, SingleExitMaxOcc = 49, MinCorridorWidthMm = 1830.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "M",
                GroupTitle = "Group M — Mercantile / Malls / Retail (تجاري ومولات)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElevatorLobbyReq = "Required if High-Rise (>23m) or Mall Smoke Control Zone",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR (Transformer / MV) | 1-HR (LV Room)",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition (Occ > 30)",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 30.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 5.60, SingleExitMaxOcc = 49, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "R",
                GroupTitle = "Group R-1/R-2 — Hotels & Residential (فنادق وسكني)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories) + Smokeproof if >23m",
                ElevatorLobbyReq = "1-HR Elevator Lobby Required (3+ stories non-sprk or High-Rise)",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR (Transformer / Generator) | 1-HR (Main LV)",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier (Dwelling unit separation 1-HR)",
                CorridorRatingSprk = "0.5-HR (30 min) Fire Partition",
                CorridorRatingNonSprk = "1-HR Fire Partition",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 38.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 18.60, SingleExitMaxOcc = 10, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "S-1",
                GroupTitle = "Group S-1 — Moderate-Hazard Storage (مخازن ومستودعات متوسطة)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElevatorLobbyReq = "Required if High-Rise (>23m)",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR Fire Barrier",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 30.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 27.90, SingleExitMaxOcc = 29, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "S-2",
                GroupTitle = "Group S-2 — Low-Hazard Storage & Parking (مواقف سيارات ومخازن منخفضة)",
                ExitStairRating = "2-HR Fire Barrier (Enclosed Stairways)",
                ElevatorLobbyReq = "1-HR Vestibule / Lobby separating Parking from Tower",
                ElevatorShaftRating = "2-HR Fire Barrier",
                ElectricalRoomRating = "2-HR Fire Barrier",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier (2-HR Separation from Assembly/Res.)",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition",
                MaxTravelSprkM = 122.0, MaxTravelNonSprkM = 91.0,
                MaxCommonPathSprkM = 30.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 18.60, SingleExitMaxOcc = 29, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "F-1",
                GroupTitle = "Group F-1 — Factory / Industrial (مصانع وورش — خطورة متوسطة)",
                ExitStairRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElevatorLobbyReq = "Required if High-Rise (>23m)",
                ElevatorShaftRating = "2-HR (4+ stories) / 1-HR (<4 stories)",
                ElectricalRoomRating = "2-HR Fire Barrier",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "1-HR Fire Barrier",
                CorridorRatingSprk = "0-HR (Non-rated if sprinklered)",
                CorridorRatingNonSprk = "1-HR Fire Partition",
                MaxTravelSprkM = 76.0, MaxTravelNonSprkM = 61.0,
                MaxCommonPathSprkM = 30.0, MaxCommonPathNonSprkM = 23.0,
                MaxDeadEndSprkM = 15.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 9.30, SingleExitMaxOcc = 49, MinCorridorWidthMm = 1120.0
            },
            new OccupancyProtectionProfile
            {
                GroupCode = "H",
                GroupTitle = "Group H — High-Hazard Facilities (منشآت خطورة عالية — Panic Req.)",
                ExitStairRating = "2-HR Fire Barrier (or 3-HR for H-1/H-2)",
                ElevatorLobbyReq = "1-HR / 2-HR Airlock Vestibule Required",
                ElevatorShaftRating = "2-HR Fire Barrier",
                ElectricalRoomRating = "2-HR Fire Barrier (Explosion-proof if H-1/H-2)",
                FirePumpRoomRating = "2-HR Fire Barrier",
                MechBoilerRoomRating = "2-HR Fire Barrier",
                CorridorRatingSprk = "1-HR Fire Partition",
                CorridorRatingNonSprk = "1-HR Fire Partition",
                MaxTravelSprkM = 45.0, MaxTravelNonSprkM = 23.0,
                MaxCommonPathSprkM = 23.0, MaxCommonPathNonSprkM = 7.6,
                MaxDeadEndSprkM = 6.0, MaxDeadEndNonSprkM = 6.0,
                DefaultOccLoadFactorM2 = 9.30, SingleExitMaxOcc = 3, MinCorridorWidthMm = 1120.0
            }
        };

        public const string DashedWallLinetype = "LS_DASHED2";
        public const string HiddenTravelLinetype = "LS_HIDDEN2";

        public static void EnsureLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LinetypeTable ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                ObjectId dashId = EnsureCustomLinetype(tr, ltt, DashedWallLinetype, "MODON Fire Wall Dashed _ _ _", 250.0, 125.0);
                ObjectId hidId = EnsureCustomLinetype(tr, ltt, HiddenTravelLinetype, "MODON Travel Path Hidden _ _ _", 180.0, 90.0);

                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, Wall1HrLayer, 1, dashId);        // أحمر متقطع - عزل 1 ساعة (مطابق لـ MODON DXF)
                CreateLayer(tr, lt, Wall2HrLayer, 1, dashId);        // أحمر متقطع - عزل 2 ساعة (Color=1, DASHED2, W=100mm)
                CreateLayer(tr, lt, Wall3HrLayer, 6, dashId);        // ماجنتا متقطع - 3 ساعات
                CreateLayer(tr, lt, Wall4HrLayer, 1, dashId);        // أحمر متقطع - 4 ساعات
                CreateLayer(tr, lt, SmokeBarrierLayer, 114);         // أخضر هادئ - تهشير السلالم والممر المحمي
                CreateLayer(tr, lt, OccLoadLayer, 1);                // أحمر - دائرة حمل الإشغال المقسمة
                CreateLayer(tr, lt, TravelPassLayer, 116, hidId);    // أخضر زمردي متقطع (Color=116, HIDDEN2, W=125mm)
                CreateLayer(tr, lt, TravelFailLayer, 1, hidId);      // أحمر متقطع - مسار هروب متجاوز
                CreateLayer(tr, lt, StairLayer, 114);                // أخضر فاتح (Color=114) - سلالم الهروب
                CreateLayer(tr, lt, SymbolLayer, 114);               // أخضر - علامات الخروج
                CreateLayer(tr, lt, TagLayer, 7);                    // أبيض - الكتابات
                tr.Commit();
            }
        }

        private static ObjectId EnsureCustomLinetype(
            Transaction tr, LinetypeTable ltt, string name, string desc, double dashMm, double gapMm)
        {
            if (ltt.Has(name)) return ltt[name];
            ltt.UpgradeOpen();
            var rec = new LinetypeTableRecord
            {
                Name = name,
                AsciiDescription = desc,
                PatternLength = dashMm + gapMm,
                NumDashes = 2
            };
            rec.SetDashLengthAt(0, dashMm);
            rec.SetDashLengthAt(1, -gapMm);
            ObjectId id = ltt.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
            return id;
        }

        private static void CreateLayer(Transaction tr, LayerTable lt, string name, short colorIdx, ObjectId? linetypeId = null)
        {
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            if (linetypeId.HasValue && !linetypeId.Value.IsNull)
                ltr.LinetypeObjectId = linetypeId.Value;
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static string GetWallLayer(FireWallRating rating)
        {
            switch (rating)
            {
                case FireWallRating.Hour1: return Wall1HrLayer;
                case FireWallRating.Hour2: return Wall2HrLayer;
                case FireWallRating.Hour3: return Wall3HrLayer;
                case FireWallRating.Hour4: return Wall4HrLayer;
                default: return SmokeBarrierLayer;
            }
        }

        public static short GetWallColor(FireWallRating rating)
        {
            switch (rating)
            {
                case FireWallRating.Hour1: return 1;    // أحمر متقطع (مطابق لـ MODON DXF)
                case FireWallRating.Hour2: return 1;    // أحمر متقطع (Color=1, DASHED2, W=100mm)
                case FireWallRating.Hour3: return 6;    // ماجنتا
                case FireWallRating.Hour4: return 1;    // أحمر
                default: return 114;                    // أخضر هادئ
            }
        }

        public static string GetWallCode(FireWallRating rating)
        {
            switch (rating)
            {
                case FireWallRating.Hour1: return "1HR";
                case FireWallRating.Hour2: return "2HR";
                case FireWallRating.Hour3: return "3HR";
                case FireWallRating.Hour4: return "4HR";
                default: return "SB";
            }
        }

        public static void AttachXData(
            Transaction tr,
            Database db,
            Entity ent,
            string category,   // "FIRE_WALL", "OCC_LOAD", "TRAVEL_PATH", "COMMON_PATH", "DEAD_END", "STAIR", "LS_SYMBOL"
            string subType,    // "2HR", "1HR", "SB", "A", "B", "EXIT", "EM", "FE", etc.
            string label,
            double val1,       // Length(m) or Area(m2) or Distance(m)
            double val2)       // Persons count or Limit(m)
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
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, category ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, subType ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, label ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataReal, val1),
                new TypedValue((int)DxfCode.ExtendedDataReal, val2)))
            {
                ent.XData = rb;
            }
        }
    }

    // =========================================================================
    // 1. نافذة عزل الجدران ومتطلبات الحماية (Fire-Rated Walls & Protection Dialog)
    // =========================================================================
    public class FireWallRatingDialog : Window
    {
        private readonly ComboBox _cmbOccupancy;
        private readonly ComboBox _cmbElement;
        private readonly ComboBox _cmbRating;
        private readonly TextBox _txtCustomLabel;
        private readonly CheckBox _chkSprinklered;
        private readonly CheckBox _chkHighRise;
        private readonly CheckBox _chkAddTag;
        private readonly TextBlock _lblCodeAdvice;

        private bool _updating;

        public FireWallRating SelectedRating { get; private set; }
        public string ElementName { get; private set; }
        public bool AddCalloutTag { get; private set; }
        public bool DrawNewPolylineMode { get; private set; }

        public FireWallRatingDialog()
        {
            Title = "Fire-Rated Walls & Enclosure Protection (عزل الجدران والحماية)";
            Width = 560;
            SizeToContent = SizeToContent.Height;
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

            var btnSelectPl = new Button
            {
                Content = "Select Wall Polyline(s) (تحديد جدران)",
                Width = 225,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(205, 48, 48)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnSelectPl.Click += (s, e) => ConfirmAndClose(drawNew: false);

            var btnDrawPl = new Button
            {
                Content = "Draw New Wall (رسم خط جديد)",
                Width = 185,
                Height = 36,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0)
            };
            btnDrawPl.Click += (s, e) => ConfirmAndClose(drawNew: true);

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 80,
                Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnSelectPl);
            btnRow.Children.Add(btnDrawPl);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Fire-Rated Wall & Barrier Symbolizer (SBC 201 / SBC 801 / NFPA 101)",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 115, 115)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbOccupancy = new ComboBox { Height = 26 };
            foreach (var prof in LifeSafetyCatalog.ProtectionProfiles)
                _cmbOccupancy.Items.Add(prof.GroupTitle);
            _cmbOccupancy.SelectedIndex = 0;
            _cmbOccupancy.SelectionChanged += (s, e) => UpdateRecommendation();
            AddRow(grid, r++, "Building Occupancy (تصنيف الإشغال):", _cmbOccupancy);

            _cmbElement = new ComboBox { Height = 26 };
            _cmbElement.Items.Add("Exit Stair Enclosure (بئر سلم الهروب)");
            _cmbElement.Items.Add("Elevator Lobby / Vestibule (لوبي المصاعد)");
            _cmbElement.Items.Add("Elevator Hoistway Shaft (بئر المصعد)");
            _cmbElement.Items.Add("Electrical / Transformer / Generator Room (غرفة الكهرباء)");
            _cmbElement.Items.Add("Fire Pump Room (غرفة مضخات الحريق)");
            _cmbElement.Items.Add("Mechanical / Boiler / Kitchen Room (غرفة ميكانيكا / مطبخ)");
            _cmbElement.Items.Add("Hazardous Storage / Garbage Room (مخزن خطورة / قمامة)");
            _cmbElement.Items.Add("Exit Access Corridor (ممر الهروب)");
            _cmbElement.Items.Add("Occupancy / Tenant Separation Wall (جدار فصل إشغال)");
            _cmbElement.Items.Add("Smoke Compartment Barrier (حاجز دخان)");
            _cmbElement.SelectedIndex = 0;
            _cmbElement.SelectionChanged += (s, e) => UpdateRecommendation();
            AddRow(grid, r++, "Protected Space / Element (المكان):", _cmbElement);

            _cmbRating = new ComboBox { Height = 26 };
            _cmbRating.Items.Add("2-Hour Fire Barrier (عزل ساعتين — 2-HR)");
            _cmbRating.Items.Add("1-Hour Fire Barrier / Partition (عزل ساعة — 1-HR)");
            _cmbRating.Items.Add("3-Hour Fire Wall / Separation (عزل 3 ساعات — 3-HR)");
            _cmbRating.Items.Add("4-Hour Fire Wall (عزل 4 ساعات — 4-HR)");
            _cmbRating.Items.Add("Smoke Barrier / Partition (حاجز دخان — SB)");
            _cmbRating.SelectedIndex = 0;
            AddRow(grid, r++, "Fire Resistance Rating (مدة العزل):", _cmbRating);

            _txtCustomLabel = new TextBox
            {
                Text = "EXIT STAIR",
                Height = 25,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)),
                Foreground = WpfBrushes.White,
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
            };
            AddRow(grid, r++, "Wall Label / Tag (الاسم على الرسم):", _txtCustomLabel);

            root.Children.Add(grid);

            var chkRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
            _chkSprinklered = new CheckBox
            {
                Content = "Building Fully Sprinklered (مغطى بالرشاشات)",
                IsChecked = true,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 18, 0)
            };
            _chkHighRise = new CheckBox
            {
                Content = "4+ Stories / High-Rise (>23m)",
                IsChecked = true,
                Foreground = WpfBrushes.White
            };
            _chkSprinklered.Checked += (s, e) => UpdateRecommendation();
            _chkSprinklered.Unchecked += (s, e) => UpdateRecommendation();
            _chkHighRise.Checked += (s, e) => UpdateRecommendation();
            _chkHighRise.Unchecked += (s, e) => UpdateRecommendation();
            chkRow.Children.Add(_chkSprinklered);
            chkRow.Children.Add(_chkHighRise);
            root.Children.Add(chkRow);

            _chkAddTag = new CheckBox
            {
                Content = "Place Fire-Rating Callout Tag on Wall (كتابة درجة العزل على الجدار)",
                IsChecked = true,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 225, 238)),
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(_chkAddTag);

            // Code Recommendation Box
            var adviceBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 42, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 95, 115)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9)
            };
            _lblCodeAdvice = new TextBlock
            {
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(135, 235, 175)),
                TextWrapping = TextWrapping.Wrap
            };
            adviceBorder.Child = _lblCodeAdvice;
            root.Children.Add(adviceBorder);

            dock.Children.Add(root);
            Content = dock;

            UpdateRecommendation();
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private void UpdateRecommendation()
        {
            if (_updating) return;
            _updating = true;
            try
            {
                var prof = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, _cmbOccupancy.SelectedIndex)];
                int elIdx = Math.Max(0, _cmbElement.SelectedIndex);
                bool sprk = _chkSprinklered.IsChecked == true;
                bool high = _chkHighRise.IsChecked == true;

                string[] shortLabels =
                {
                    "EXIT STAIR", "ELEVATOR LOBBY", "ELEVATOR SHAFT", "ELECTRICAL ROOM",
                    "FIRE PUMP ROOM", "MECH / BOILER ROOM", "HAZARDOUS STORAGE",
                    "EXIT CORRIDOR", "OCCUPANCY SEPARATION", "SMOKE BARRIER"
                };
                _txtCustomLabel.Text = shortLabels[elIdx];

                int recRatingIdx = 0; // 0:2HR, 1:1HR, 2:3HR, 3:4HR, 4:Smoke
                string detail = "";

                switch (elIdx)
                {
                    case 0: // Exit Stair
                        recRatingIdx = high ? 0 : 1;
                        detail = $"Stair Requirement ({prof.GroupCode}): {prof.ExitStairRating}";
                        break;
                    case 1: // Elevator Lobby
                        recRatingIdx = 1;
                        detail = $"Elevator Lobby ({prof.GroupCode}): {prof.ElevatorLobbyReq}";
                        break;
                    case 2: // Elevator Shaft
                        recRatingIdx = high ? 0 : 1;
                        detail = $"Elevator Hoistway ({prof.GroupCode}): {prof.ElevatorShaftRating}";
                        break;
                    case 3: // Electrical Room
                        recRatingIdx = 0;
                        detail = $"Electrical Room ({prof.GroupCode}): {prof.ElectricalRoomRating} — Fire Dampers at duct penetrations.";
                        break;
                    case 4: // Fire Pump Room
                        recRatingIdx = 0;
                        detail = $"Fire Pump Room: {prof.FirePumpRoomRating} — Direct exterior or protected passageway access.";
                        break;
                    case 5: // Mech / Boiler / Kitchen
                        recRatingIdx = 1;
                        detail = $"Mechanical / Kitchen ({prof.GroupCode}): {prof.MechBoilerRoomRating}";
                        break;
                    case 6: // Hazardous Storage
                        recRatingIdx = (prof.GroupCode == "F-H") ? 2 : 1;
                        detail = "Hazardous / Waste Storage: 1-HR Fire Barrier + Automatic Sprinklers (2-HR/3-HR in High Hazard).";
                        break;
                    case 7: // Exit Corridor
                        recRatingIdx = (prof.GroupCode == "R" || prof.GroupCode == "F-H" || !sprk) ? 1 : 4;
                        detail = $"Corridor ({prof.GroupCode}): {(sprk ? prof.CorridorRatingSprk : prof.CorridorRatingNonSprk)}";
                        break;
                    case 8: // Occupancy Separation
                        recRatingIdx = (prof.GroupCode == "S" || prof.GroupCode == "F-H") ? 0 : 1;
                        detail = "Occupancy Separation (SBC 201 Table 508.4): 1-HR (sprinklered) or 2-HR between differing hazard groups.";
                        break;
                    case 9: // Smoke Barrier
                        recRatingIdx = 4;
                        detail = "Smoke Barrier (SBC 201 Sec. 709): Continuous membrane slab-to-slab w/ Smoke Dampers (FSD) & 20-min smoke doors.";
                        break;
                }

                _cmbRating.SelectedIndex = recRatingIdx;
                _lblCodeAdvice.Text = "SBC 201 / NFPA 101 Recommendation:\n" + detail;
            }
            finally { _updating = false; }
        }

        private void ConfirmAndClose(bool drawNew)
        {
            FireWallRating[] map =
            {
                FireWallRating.Hour2,
                FireWallRating.Hour1,
                FireWallRating.Hour3,
                FireWallRating.Hour4,
                FireWallRating.SmokeBarrier
            };
            SelectedRating = map[Math.Max(0, _cmbRating.SelectedIndex)];
            ElementName = string.IsNullOrWhiteSpace(_txtCustomLabel.Text) ? "FIRE BARRIER" : _txtCustomLabel.Text.Trim().ToUpperInvariant();
            AddCalloutTag = _chkAddTag.IsChecked == true;
            DrawNewPolylineMode = drawNew;
            DialogResult = true;
            Close();
        }
    }

    // =========================================================================
    // 2. نافذة مستشار متطلبات الحماية الشاملة حسب الإشغال (Life Safety Advisor)
    // =========================================================================
    public class LifeSafetyAdvisorDialog : Window
    {
        private readonly ComboBox _cmbOccupancy;
        private readonly CheckBox _chkSprk;
        private readonly TextBlock _lblMatrix;

        public OccupancyProtectionProfile SelectedProfile { get; private set; }
        public bool IsSprinklered { get; private set; }
        public bool RequestInsertTable { get; private set; }

        public LifeSafetyAdvisorDialog()
        {
            Title = "Life Safety Protection Requirements Advisor (متطلبات الحماية حسب الإشغال)";
            Width = 600;
            SizeToContent = SizeToContent.Height;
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

            var btnInsert = new Button
            {
                Content = "Insert Requirements Table in CAD (إدراج جدول الحماية)",
                Width = 285,
                Height = 36,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnInsert.Click += (s, e) => { RequestInsertTable = true; DialogResult = true; Close(); };

            var btnClose = new Button
            {
                Content = "Close",
                Width = 85,
                Height = 36,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0),
                IsCancel = true
            };
            btnClose.Click += (s, e) => { RequestInsertTable = false; DialogResult = false; Close(); };

            btnRow.Children.Add(btnInsert);
            btnRow.Children.Add(btnClose);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "SBC 201 / NFPA 101 Occupancy Protection & Egress Limits",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 210, 255)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            _cmbOccupancy = new ComboBox { Height = 28, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var p in LifeSafetyCatalog.ProtectionProfiles)
                _cmbOccupancy.Items.Add(p.GroupTitle);
            _cmbOccupancy.SelectedIndex = 0;
            _cmbOccupancy.SelectionChanged += (s, e) => RefreshMatrix();
            root.Children.Add(_cmbOccupancy);

            _chkSprk = new CheckBox
            {
                Content = "Building Protected with Automatic Sprinkler System (مغطى بالرشاشات)",
                IsChecked = true,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 10)
            };
            _chkSprk.Checked += (s, e) => RefreshMatrix();
            _chkSprk.Unchecked += (s, e) => RefreshMatrix();
            root.Children.Add(_chkSprk);

            var box = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 40, 50)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 90, 110)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14)
            };
            _lblMatrix = new TextBlock
            {
                FontSize = 12.5,
                Foreground = WpfBrushes.White,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20
            };
            box.Child = _lblMatrix;
            root.Children.Add(box);

            dock.Children.Add(root);
            Content = dock;
            RefreshMatrix();
        }

        private void RefreshMatrix()
        {
            var p = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, _cmbOccupancy.SelectedIndex)];
            bool sprk = _chkSprk.IsChecked == true;
            SelectedProfile = p;
            IsSprinklered = sprk;

            double travel = sprk ? p.MaxTravelSprkM : p.MaxTravelNonSprkM;
            double common = sprk ? p.MaxCommonPathSprkM : p.MaxCommonPathNonSprkM;
            double deadEnd = sprk ? p.MaxDeadEndSprkM : p.MaxDeadEndNonSprkM;
            string corr = sprk ? p.CorridorRatingSprk : p.CorridorRatingNonSprk;
            double doorFactor = sprk ? 5.0 : 7.6;

            _lblMatrix.Text =
                $"• Exit Stairways (سلالم الهروب): {p.ExitStairRating}\n" +
                $"• Elevator Lobby (لوبي المصاعد): {p.ElevatorLobbyReq}\n" +
                $"• Elevator Hoistway (بئر المصعد): {p.ElevatorShaftRating}\n" +
                $"• Electrical / Transformer Room (غرفة الكهرباء): {p.ElectricalRoomRating}\n" +
                $"• Fire Pump Room (غرفة مضخات الحريق): {p.FirePumpRoomRating}\n" +
                $"• Mechanical / Boiler Room (غرفة الميكانيكا): {p.MechBoilerRoomRating}\n" +
                $"• Exit Access Corridor (ممر الهروب): {corr}\n" +
                $"──────────────────────────────────────────────────\n" +
                $"• Max Travel Distance (أقصى مسافة هروب): {travel:0} m\n" +
                $"• Max Common Path of Travel (المسار المشترك): {common:0} m\n" +
                $"• Max Dead-End Corridor (النهاية المغلقة): {deadEnd:0} m\n" +
                $"• Egress Width Factor (عرض المخارج): {doorFactor:0.0} mm/person (Doors) | {(sprk ? "7.6" : "10.0")} mm/person (Stairs)";
        }
    }

    // =========================================================================
    // 3. نافذة حساب حمل الإشغال (Occupant Load Dialog)
    // =========================================================================
    public class OccupantLoadDialog : Window
    {
        private readonly double _roomAreaM2;
        private readonly ComboBox _cmbMainGroup;
        private readonly ComboBox _cmbSubGroup;
        private readonly TextBox _txtFactor;
        private readonly TextBox _txtRoomName;
        private readonly CheckBox _chkSprk;
        private readonly TextBlock _lblPreview;

        private bool _updating;

        public string GroupCode { get; private set; }
        public string SpaceTitle { get; private set; }
        public double LoadFactorM2PerPerson { get; private set; }
        public int ActualPersons { get; private set; }
        public int RequiredExits { get; private set; }
        public double RequiredDoorWidthMm { get; private set; }

        public OccupantLoadDialog(double roomAreaM2)
        {
            _roomAreaM2 = roomAreaM2;

            Title = "Occupant Load Calculator (حساب حمل الإشغال — SBC 201 / NFPA 101)";
            Width = 560;
            SizeToContent = SizeToContent.Height;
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

            var btnOk = new Button
            {
                Content = "Insert Occupant Load Tag (إدراج الدائرة والبيانات)",
                Width = 285,
                Height = 36,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 145, 195)),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnOk.Click += (s, e) => { RecalculateLive(); DialogResult = true; Close(); };

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 85,
                Height = 36,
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

            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Occupant Load Calculation (حساب حمل الإشغال من مساحة الـ Polyline)",
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 220, 255)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            root.Children.Add(new TextBlock
            {
                Text = $"Measured Polyline Room Area (مساحة الغرفة): {_roomAreaM2:0.00} m²  ({_roomAreaM2 * 10.76391:0.0} ft²)",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 105)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(225) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbMainGroup = new ComboBox { Height = 26 };
            foreach (var grp in LifeSafetyCatalog.OccupancyGroups)
                _cmbMainGroup.Items.Add(grp.DisplayName);
            _cmbMainGroup.SelectedIndex = 0;
            _cmbMainGroup.SelectionChanged += OnMainGroupChanged;
            AddRow(grid, r++, "Occupancy Group (الجروب الرئيسي):", _cmbMainGroup);

            _cmbSubGroup = new ComboBox { Height = 26 };
            _cmbSubGroup.SelectionChanged += OnSubGroupChanged;
            AddRow(grid, r++, "Sub-Occupancy / Use (الجروب الفرعي):", _cmbSubGroup);

            _txtFactor = MakeBox("0.65");
            AddRow(grid, r++, "Load Factor (m²/person) — معامل الحمل:", _txtFactor);

            _txtRoomName = MakeBox("PRAYER HALL");
            AddRow(grid, r++, "Space / Room Name (اسم الفراغ):", _txtRoomName);

            root.Children.Add(grid);

            _chkSprk = new CheckBox
            {
                Content = "Sprinklered Building (5.0 mm/person exit width; 7.6 mm/person if non-sprinklered)",
                IsChecked = true,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 2, 0, 10)
            };
            _chkSprk.Checked += (s, e) => RecalculateLive();
            _chkSprk.Unchecked += (s, e) => RecalculateLive();
            root.Children.Add(_chkSprk);

            var resBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 42, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 100, 125)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12)
            };
            _lblPreview = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(125, 240, 175)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20
            };
            resBox.Child = _lblPreview;
            root.Children.Add(resBox);

            dock.Children.Add(root);
            Content = dock;

            _txtFactor.TextChanged += (s, e) => RecalculateLive();
            _txtRoomName.TextChanged += (s, e) => RecalculateLive();

            PopulateSubGroups();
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

        private void OnMainGroupChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            PopulateSubGroups();
        }

        private void PopulateSubGroups()
        {
            _updating = true;
            try
            {
                var grp = LifeSafetyCatalog.OccupancyGroups[Math.Max(0, _cmbMainGroup.SelectedIndex)];
                _cmbSubGroup.Items.Clear();
                foreach (var sub in grp.SubCategories)
                    _cmbSubGroup.Items.Add(sub.Name);
                _cmbSubGroup.SelectedIndex = 0;

                if (grp.SubCategories.Count > 0)
                    _txtFactor.Text = grp.SubCategories[0].FactorM2PerPerson.ToString("0.00", CultureInfo.InvariantCulture);

                string[] defaultNames = { "PRAYER HALL", "PATIENT WARD", "OFFICE", "CLASSROOM", "RETAIL SHOP", "APARTMENT", "WORKSHOP", "PARKING", "SPACE" };
                int idx = Math.Max(0, _cmbMainGroup.SelectedIndex);
                _txtRoomName.Text = idx < defaultNames.Length ? defaultNames[idx] : "SPACE";
            }
            finally { _updating = false; }
            RecalculateLive();
        }

        private void OnSubGroupChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updating) return;
            var grp = LifeSafetyCatalog.OccupancyGroups[Math.Max(0, _cmbMainGroup.SelectedIndex)];
            int sIdx = Math.Max(0, _cmbSubGroup.SelectedIndex);
            if (sIdx < grp.SubCategories.Count)
            {
                _updating = true;
                _txtFactor.Text = grp.SubCategories[sIdx].FactorM2PerPerson.ToString("0.00", CultureInfo.InvariantCulture);
                _updating = false;
            }
            RecalculateLive();
        }

        private void RecalculateLive()
        {
            if (_updating) return;
            var grp = LifeSafetyCatalog.OccupancyGroups[Math.Max(0, _cmbMainGroup.SelectedIndex)];
            GroupCode = grp.Code;
            SpaceTitle = string.IsNullOrWhiteSpace(_txtRoomName.Text) ? "SPACE" : _txtRoomName.Text.Trim().ToUpperInvariant();

            if (!double.TryParse(_txtFactor.Text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double fac) || fac <= 0.05)
                fac = 10.0;

            LoadFactorM2PerPerson = fac;
            ActualPersons = Math.Max(1, (int)Math.Ceiling(_roomAreaM2 / fac));

            // Required Exits per SBC 201 / IBC Table 1006.2.1 / 1006.3.2
            if (ActualPersons > 1000) RequiredExits = 4;
            else if (ActualPersons > 500) RequiredExits = 3;
            else if (ActualPersons > 49) RequiredExits = 2;
            else RequiredExits = 1;

            double mmPerPerson = (_chkSprk.IsChecked == true) ? 5.0 : 7.6;
            RequiredDoorWidthMm = Math.Max(900.0, Math.Ceiling((ActualPersons * mmPerPerson) / 50.0) * 50.0);

            _lblPreview.Text =
                $"Circle Load Factor: {LoadFactorM2PerPerson:0.00} m²/person   |   Room Area: {_roomAreaM2:0.00} m²\n" +
                $"Actual Occupant Load (عدد الأشخاص الفعلي): {ActualPersons} Persons\n" +
                $"Minimum Required Exits: {RequiredExits} Exit(s)   |   Min Clear Egress Width: {RequiredDoorWidthMm:0} mm";
        }
    }

    // =========================================================================
    // 4. نماذج الغرف والممرات وأبواب السلالم + محرك حساب Travel Distance و Common Path و Dead-End
    // =========================================================================
    public class EscapeStairInfo
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public List<Point2d> Poly { get; set; } = new List<Point2d>();
        public Point3d Center { get; set; }
        public bool HasDoor { get; set; }
        public Point3d DoorPoint { get; set; }
        public List<ObjectId> DoorMarkerIds { get; } = new List<ObjectId>();
    }

    public class EgressRoomDoorInfo
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public List<Point2d> Poly { get; set; } = new List<Point2d>();
        public Point3d Center { get; set; }
        public bool HasDoor { get; set; }
        public Point3d DoorPoint { get; set; }
        public List<Point3d> DoorPoints { get; } = new List<Point3d>();
        public List<ObjectId> MarkerIds { get; } = new List<ObjectId>();

        public List<Point3d> GetAllDoors()
        {
            if (DoorPoints != null && DoorPoints.Count > 0) return DoorPoints;
            if (HasDoor) return new List<Point3d> { DoorPoint };
            return new List<Point3d>();
        }
    }

    public class EgressCorridorZone
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public List<Point2d> Poly { get; set; } = new List<Point2d>();
        public Point3d Center { get; set; }
        public List<ObjectId> MarkerIds { get; } = new List<ObjectId>();
    }

    public class SolvedTravelRoute
    {
        public int StairIndex { get; set; }
        public string StairName { get; set; }
        public Point3d DoorPoint { get; set; }
        public List<Point3d> PathPoints { get; set; } = new List<Point3d>();
        public double TotalDxM { get; set; }
        public double TotalDyM { get; set; }
        public double PathEuclideanM { get; set; }
        public double TotalLengthM => PathEuclideanM > 0.01 ? PathEuclideanM : (TotalDxM + TotalDyM);
    }

    public class WorstCaseTravelSolution
    {
        public string OriginRoomName { get; set; } = "FLOOR";
        public Point3d WorstPoint { get; set; }
        public Point3d RoomDoorPoint { get; set; }
        public bool HasRoomLeg { get; set; }
        public double RoomLegM { get; set; }
        public List<SolvedTravelRoute> Routes { get; set; } = new List<SolvedTravelRoute>();
        public double NearestExitM => Routes.Count > 0 ? Routes[0].TotalLengthM : 0.0;

        // Common Path of Travel (أطول مسار مشترك قبل التفرع لمخرجين)
        public string CommonPathRoomName { get; set; } = "";
        public List<Point3d> CommonPathPoints { get; set; } = new List<Point3d>();
        public double MaxCommonPathM { get; set; }

        // Dead-End Corridor (أطول ممر مغلق في الطرقة)
        public string DeadEndZoneName { get; set; } = "";
        public List<Point3d> DeadEndPoints { get; set; } = new List<Point3d>();
        public double MaxDeadEndM { get; set; }

        public double FloorDiagonalM { get; set; }
        public double MinStairDoorSeparationM { get; set; }
        public double MaxStairDoorSeparationM { get; set; }
        public bool UsedWallAwareGrid { get; set; }
    }

    public enum TravelDialogAction
    {
        Cancel = 0,
        PickRoomsAndDoors = 1,
        PickCorridors = 2,
        PickStairsAndDoors = 3,
        ComputeAndDrawAll = 4
    }

    /// <summary>
    /// أداة DrawJig لعرض دائرة الباب الحية وتقييدها على/داخل Polyline السلم أو الغرفة
    /// </summary>
    public class StairDoorCircleJig : DrawJig
    {
        private readonly string _targetLabel;
        private readonly List<Point2d> _poly;
        private Point3d _doorPt;

        public Point3d DoorPoint => _doorPt;

        public StairDoorCircleJig(EscapeStairInfo stair)
            : this(stair.Name, stair.Poly, stair.HasDoor ? stair.DoorPoint : stair.Center)
        {
        }

        public StairDoorCircleJig(string targetLabel, List<Point2d> poly, Point3d initialPt)
        {
            _targetLabel = targetLabel;
            _poly = poly;
            _doorPt = initialPt;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(
                $"\nClick door location on/inside {_targetLabel} polyline (حدد مكان الباب بنقرة): ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None)
                return SamplerStatus.Cancel;

            Point3d raw = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d clamped = ClampInsideOrOnPoly(raw, _poly);

            if (clamped.DistanceTo(_doorPt) < 1e-3)
                return SamplerStatus.NoChange;

            _doorPt = clamped;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            int n = _poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = _poly[i];
                Point2d b = _poly[(i + 1) % n];
                using (var edge = new Line(new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0)) { ColorIndex = 2 })
                    draw.Geometry.Draw(edge);
            }

            double r = 200.0;
            using (var c1 = new Circle(_doorPt, Vector3d.ZAxis, r) { ColorIndex = 3 })
            using (var c2 = new Circle(_doorPt, Vector3d.ZAxis, r * 0.72) { ColorIndex = 3 })
            using (var h = new Line(_doorPt - new Vector3d(r * 1.25, 0, 0), _doorPt + new Vector3d(r * 1.25, 0, 0)) { ColorIndex = 2 })
            using (var v = new Line(_doorPt - new Vector3d(0, r * 1.25, 0), _doorPt + new Vector3d(0, r * 1.25, 0)) { ColorIndex = 2 })
            {
                draw.Geometry.Draw(c1);
                draw.Geometry.Draw(c2);
                draw.Geometry.Draw(h);
                draw.Geometry.Draw(v);
            }

            return true;
        }

        public static Point3d ClampInsideOrOnPoly(Point3d rawPt, List<Point2d> poly)
        {
            if (poly == null || poly.Count < 3) return rawPt;
            if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(rawPt.X, rawPt.Y), poly))
                return rawPt;
            return WorstCaseTravelSolver.NearestPointOnPolygon(rawPt, poly);
        }
    }

    /// <summary>
    /// محرك تحليل المسارات المتعامدة على شبكة الغرف + الممرات (Corridors) + السلالم
    /// يحسب: (1) أسوأ مسافة هروب Travel Distance، (2) المسار المشترك Common Path، (3) الممر المغلق Dead-End
    /// </summary>
    public static class WorstCaseTravelSolver
    {
        private struct HeapNode
        {
            public double Dist;
            public int Row;
            public int Col;
        }

        private class MinHeap
        {
            private readonly List<HeapNode> _data = new List<HeapNode>();
            public int Count => _data.Count;

            public void Push(double dist, int r, int c)
            {
                _data.Add(new HeapNode { Dist = dist, Row = r, Col = c });
                int i = _data.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_data[p].Dist <= _data[i].Dist) break;
                    var tmp = _data[p]; _data[p] = _data[i]; _data[i] = tmp;
                    i = p;
                }
            }

            public HeapNode Pop()
            {
                var top = _data[0];
                int last = _data.Count - 1;
                _data[0] = _data[last];
                _data.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = (i << 1) + 1;
                    int r = l + 1;
                    int s = i;
                    if (l < _data.Count && _data[l].Dist < _data[s].Dist) s = l;
                    if (r < _data.Count && _data[r].Dist < _data[s].Dist) s = r;
                    if (s == i) break;
                    var tmp = _data[i]; _data[i] = _data[s]; _data[s] = tmp;
                    i = s;
                }
                return top;
            }
        }

        public static Point3d NearestPointOnPolygon(Point3d p, List<Point2d> poly)
        {
            Point2d p2 = new Point2d(p.X, p.Y);
            Point2d best = poly[0];
            double bestDist = double.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lsq = dx * dx + dy * dy;
                double t = lsq < 1e-9 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((p2.X - a.X) * dx + (p2.Y - a.Y) * dy) / lsq));
                Point2d cand = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = p2.GetDistanceTo(cand);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = cand;
                }
            }
            return new Point3d(best.X, best.Y, 0.0);
        }

        private static bool SegmentStaysInside(
            Point3d p1, Point3d p2, List<Point2d> poly, List<List<Point2d>> blockedPolys, int samples = 14)
        {
            for (int k = 1; k < samples; k++)
            {
                double t = (double)k / samples;
                double x = p1.X + (p2.X - p1.X) * t;
                double y = p1.Y + (p2.Y - p1.Y) * t;
                Point2d pt = new Point2d(x, y);

                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pt, poly))
                {
                    double dEdge = SprinklerPolygonCalculator.DistanceToEdgesMm(pt, poly);
                    if (dEdge > 45.0) return false;
                }

                if (blockedPolys != null)
                {
                    foreach (var bp in blockedPolys)
                    {
                        if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(pt, bp))
                        {
                            double ds = SprinklerPolygonCalculator.DistanceToEdgesMm(pt, bp);
                            if (ds > 45.0) return false;
                        }
                    }
                }
            }
            return true;
        }

        private static List<Point3d> SimplifyOrthogonalPath(List<Point3d> raw)
        {
            if (raw.Count <= 2) return raw;
            var simp = new List<Point3d> { raw[0] };
            for (int i = 1; i < raw.Count; i++)
            {
                Point3d p = raw[i];
                if (p.DistanceTo(simp[simp.Count - 1]) < 5.0) continue;
                if (simp.Count >= 2)
                {
                    Point3d a = simp[simp.Count - 2];
                    Point3d b = simp[simp.Count - 1];
                    bool sameX = Math.Abs(a.X - b.X) < 5.0 && Math.Abs(b.X - p.X) < 5.0;
                    bool sameY = Math.Abs(a.Y - b.Y) < 5.0 && Math.Abs(b.Y - p.Y) < 5.0;
                    if (sameX || sameY)
                    {
                        simp[simp.Count - 1] = p;
                        continue;
                    }
                }
                simp.Add(p);
            }
            return simp;
        }

        /// <summary>
        /// يجد أبعد نقطة داخل غرفة معينة عن بابها ويرسم المسار المتعامد داخل الغرفة إلى الباب
        /// </summary>
        public static List<Point3d> BuildWorstPathInsideRoom(
            List<Point2d> roomPoly, Point3d roomCenter, Point3d doorPt, double wallOffsetMm, out double legLengthM)
        {
            SprinklerPolygonCalculator.GetBounds(roomPoly, out double minX, out double minY, out double maxX, out double maxY);
            double minDim = Math.Min(maxX - minX, maxY - minY);
            // مسافة أمان واقعية 1.0 م (1000 مم) عن الجدران داخل الغرفة (أو 38% من عرض الغرفة إذا كانت ضيقة)
            double targetClear = Math.Max(300.0, wallOffsetMm);
            double safeOff = Math.Max(250.0, Math.Min(targetClear, minDim * 0.38));

            var candidates = new List<Point3d> { roomCenter };
            for (int i = 0; i < roomPoly.Count; i++)
            {
                Point2d v = roomPoly[i];
                for (int deg = 0; deg < 360; deg += 45)
                {
                    double rad = deg * Math.PI / 180.0;
                    Point2d cand2 = new Point2d(v.X + Math.Cos(rad) * safeOff * 1.42, v.Y + Math.Sin(rad) * safeOff * 1.42);
                    if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(cand2, roomPoly) &&
                        SprinklerPolygonCalculator.DistanceToEdgesMm(cand2, roomPoly) >= safeOff * 0.88)
                    {
                        candidates.Add(new Point3d(cand2.X, cand2.Y, 0.0));
                    }
                }
            }

            Point3d bestCorner = candidates[0];
            double bestDist = -1.0;
            foreach (Point3d c in candidates)
            {
                double md = Math.Abs(c.X - doorPt.X) + Math.Abs(c.Y - doorPt.Y);
                if (md > bestDist)
                {
                    bestDist = md;
                    bestCorner = c;
                }
            }

            // نقطة خروج داخلية قبل الباب بمسافة أمان لتفادي التصاق مسار الغرفة بجدار الباب
            Vector3d intoRoom = roomCenter - doorPt;
            Point3d doorApproach = intoRoom.Length > 200.0
                ? doorPt + intoRoom.GetNormal() * Math.Min(safeOff * 0.85, intoRoom.Length * 0.45)
                : doorPt;
            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(new Point2d(doorApproach.X, doorApproach.Y), roomPoly))
                doorApproach = doorPt;

            Point3d elH = new Point3d(doorApproach.X, bestCorner.Y, 0.0);
            Point3d elV = new Point3d(bestCorner.X, doorApproach.Y, 0.0);
            bool okH = SegmentStaysInside(bestCorner, elH, roomPoly, null) && SegmentStaysInside(elH, doorApproach, roomPoly, null);
            bool okV = SegmentStaysInside(bestCorner, elV, roomPoly, null) && SegmentStaysInside(elV, doorApproach, roomPoly, null);
            double clearH = okH ? SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(elH.X, elH.Y), roomPoly) : -1.0;
            double clearV = okV ? SprinklerPolygonCalculator.DistanceToEdgesMm(new Point2d(elV.X, elV.Y), roomPoly) : -1.0;

            List<Point3d> pts;
            if (clearH >= clearV && clearH > safeOff * 0.45)
                pts = SimplifyOrthogonalPath(new List<Point3d> { bestCorner, elH, doorApproach, doorPt });
            else if (clearV > safeOff * 0.45)
                pts = SimplifyOrthogonalPath(new List<Point3d> { bestCorner, elV, doorApproach, doorPt });
            else if (SegmentStaysInside(bestCorner, doorApproach, roomPoly, null))
                pts = new List<Point3d> { bestCorner, doorApproach, doorPt };
            else
                pts = new List<Point3d> { bestCorner, doorPt };

            double lenMm = 0.0;
            for (int i = 0; i < pts.Count - 1; i++)
                lenMm += pts[i].DistanceTo(pts[i + 1]);

            legLengthM = lenMm / 1000.0;
            return pts;
        }

        /// <summary>
        /// الحل الشامل للمخطط المعماري (v9.10):
        /// يستخدم الممرات (Corridors) كشبكة هروب أساسية بدون رسم أي Hatch فوقها،
        /// ويدعم الممرات المستقيمة والمائلة بأي زاوية (1°–180°) مع حركة 8 اتجاهات وتجسير جدران الأبواب (200-350مم)
        /// لضمان استخراج ورسم أسوأ مسافة هروب (Travel Distance) وأطول مسار مشترك (Common Path) دائماً!
        /// </summary>
        public static WorstCaseTravelSolution SolveCorridorAndRoomsNetwork(
            List<Point2d> floorPoly,
            List<EgressRoomDoorInfo> rooms,
            List<EgressCorridorZone> corridors,
            List<EscapeStairInfo> stairs,
            double wallOffsetMm,
            List<(Point2d A, Point2d B)> wallSegments = null,
            List<Point3d> doorPassThroughPts = null,
            double mmPerDrwUnit = 1.0)
        {
            var sol = new WorstCaseTravelSolution();
            if (stairs == null || stairs.Count == 0)
                return sol;

            double scale = mmPerDrwUnit > 1e-6 ? (1.0 / mmPerDrwUnit) : 1.0; // mm -> drawing units
            double toMeters = mmPerDrwUnit / 1000.0;
            double Mm(double mm) => mm * scale;

            bool hasRealCorridors = corridors != null && corridors.Count > 0;
            var activeCorridors = hasRealCorridors
                ? corridors
                : new List<EgressCorridorZone> { new EgressCorridorZone { Index = 1, Name = "OPEN-FLOOR", Poly = floorPoly } };

            // 1. حساب القطر الحقيقي للدور (True Polygon Diameter — بدون حشو 400مم وبدون تضخيم AABB للمباني المائلة!)
            var allAreaPts = new List<Point2d>();
            void CollectAreaPts(List<Point2d> poly)
            {
                if (poly == null) return;
                foreach (var p in poly) allAreaPts.Add(p);
            }
            if (floorPoly != null && floorPoly.Count >= 3) CollectAreaPts(floorPoly);
            if (rooms != null) foreach (var r in rooms) CollectAreaPts(r.Poly);
            foreach (var c in activeCorridors) CollectAreaPts(c.Poly);
            if (allAreaPts.Count < 2) foreach (var st in stairs) CollectAreaPts(st.Poly);
            if (allAreaPts.Count < 2) return sol;

            sol.FloorDiagonalM = ComputeTruePolygonDiameterDrw(allAreaPts) * toMeters;

            // 2. حساب التباعد بين أبواب المخارج (Min + Max: يكفي تحقق 1/3 أو 1/2 القطر بين مخرجين رئيسيين على الأقل وفق SBC 201 Sec. 1007.1.1)
            if (stairs.Count >= 2)
            {
                double minSep = double.MaxValue;
                double maxSep = 0.0;
                for (int i = 0; i < stairs.Count; i++)
                {
                    for (int j = i + 1; j < stairs.Count; j++)
                    {
                        Point3d di = stairs[i].HasDoor ? stairs[i].DoorPoint : stairs[i].Center;
                        Point3d dj = stairs[j].HasDoor ? stairs[j].DoorPoint : stairs[j].Center;
                        double sepM = di.DistanceTo(dj) * toMeters;
                        if (sepM < minSep) minSep = sepM;
                        if (sepM > maxSep) maxSep = sepM;
                    }
                }
                sol.MinStairDoorSeparationM = minSep < 1e20 ? minSep : 0.0;
                sol.MaxStairDoorSeparationM = maxSep;
            }

            // 3. بناء شبكة المشي عالية الدقة (حتى 155×155) مع احترام الجدران الحقيقية وفتح بوابات الأبواب فقط!
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in allAreaPts)
            {
                if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y;
            }
            foreach (var st in stairs)
            {
                if (st.Poly == null) continue;
                foreach (var p in st.Poly)
                {
                    if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y;
                    if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y;
                }
            }

            double pad = Mm(350.0);
            minX -= pad; minY -= pad; maxX += pad; maxY += pad;
            double w = Math.Max(Mm(1000.0), maxX - minX);
            double h = Math.Max(Mm(1000.0), maxY - minY);

            double step = Math.Max(Mm(130.0), Math.Max(w, h) / 148.0);
            int nx = Math.Max(20, Math.Min(155, (int)Math.Ceiling(w / step)));
            int ny = Math.Max(20, Math.Min(155, (int)Math.Ceiling(h / step)));
            double dx = w / nx;
            double dy = h / ny;
            double cellDiag = Math.Sqrt(dx * dx + dy * dy);

            double corrEdgeMargin = Math.Max(Mm(240.0), Math.Max(dx, dy) * 0.65);
            double doorPortalRadius = Math.Max(Mm(520.0), Math.Max(dx, dy) * 1.15);
            double stairCoreInset = Math.Max(Mm(130.0), Math.Max(dx, dy) * 0.35);

            var cellType = new byte[ny, nx]; // 0 = جدار/خارج/سلم (محظور), 1 = ممر/بوابة باب, 2 = غرفة/أرضية
            var wallClearDrw = new double[ny, nx];
            var nearDoorPortal = new bool[ny, nx];
            var centers = new Point3d[ny, nx];
            var corrPolys = activeCorridors.Where(c => c.Poly != null && c.Poly.Count >= 3).Select(c => c.Poly).ToList();

            var allDoorPortals = new List<Point3d>();
            if (doorPassThroughPts != null) allDoorPortals.AddRange(doorPassThroughPts);
            if (rooms != null)
            {
                foreach (var rm in rooms)
                    allDoorPortals.AddRange(rm.GetAllDoors());
            }
            foreach (var st in stairs)
                allDoorPortals.Add(st.HasDoor ? st.DoorPoint : st.Center);

            for (int r = 0; r < ny; r++)
            {
                for (int c = 0; c < nx; c++)
                {
                    double cx = minX + (c + 0.5) * dx;
                    double cy = minY + (r + 0.5) * dy;
                    centers[r, c] = new Point3d(cx, cy, 0.0);
                    Point2d p2 = new Point2d(cx, cy);

                    bool nearAnyStairDoor = stairs.Any(st =>
                        centers[r, c].DistanceTo(st.HasDoor ? st.DoorPoint : st.Center) <= doorPortalRadius);

                    bool strictlyInStair = !nearAnyStairDoor && stairs.Any(st =>
                        st.Poly != null && st.Poly.Count >= 3 && !st.Name.StartsWith("EXIT-") &&
                        SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, st.Poly) &&
                        SprinklerPolygonCalculator.DistanceToEdgesMm(p2, st.Poly) > stairCoreInset);

                    if (strictlyInStair) continue;

                    bool inCorridor = false;
                    foreach (var cp in corrPolys)
                    {
                        if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, cp) ||
                            SprinklerPolygonCalculator.DistanceToEdgesMm(p2, cp) <= corrEdgeMargin)
                        {
                            inCorridor = true;
                            break;
                        }
                    }

                    bool isNearAnyDoor = allDoorPortals.Any(dp => centers[r, c].DistanceTo(dp) <= doorPortalRadius);
                    nearDoorPortal[r, c] = isNearAnyDoor;

                    if (inCorridor || isNearAnyDoor)
                    {
                        cellType[r, c] = 1;
                        double bestClear = 0.0;
                        foreach (var cp in corrPolys)
                        {
                            if (SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, cp))
                            {
                                double dEdge = SprinklerPolygonCalculator.DistanceToEdgesMm(p2, cp);
                                if (dEdge > bestClear) bestClear = dEdge;
                            }
                        }
                        wallClearDrw[r, c] = bestClear;
                    }
                    else if (floorPoly != null && floorPoly.Count >= 3 &&
                             SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, floorPoly))
                    {
                        cellType[r, c] = 2;
                    }
                    else if (rooms != null && rooms.Any(rm =>
                             rm.Poly != null && rm.Poly.Count >= 3 &&
                             SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(p2, rm.Poly)))
                    {
                        cellType[r, c] = 2;
                    }
                }
            }

            // حظر الجدران الحقيقية على الشبكة (مع إبقاء بوابات الأبواب الحقيقية مفتوحة للعبور فقط — صفر اختراق للجدران!)
            bool hasWalls = wallSegments != null && wallSegments.Count > 0;
            if (hasWalls)
            {
                sol.UsedWallAwareGrid = true;
                double rastStep = Math.Max(Mm(50.0), Math.Min(dx, dy) * 0.45);
                foreach (var ws in wallSegments)
                {
                    double wdx = ws.B.X - ws.A.X;
                    double wdy = ws.B.Y - ws.A.Y;
                    double wL = Math.Sqrt(wdx * wdx + wdy * wdy);
                    if (wL < Mm(80.0)) continue;
                    int steps = Math.Max(1, (int)Math.Ceiling(wL / rastStep));
                    for (int k = 0; k <= steps; k++)
                    {
                        double t = (double)k / steps;
                        double wx = ws.A.X + wdx * t;
                        double wy = ws.A.Y + wdy * t;
                        int cc = (int)((wx - minX) / dx);
                        int rr = (int)((wy - minY) / dy);
                        if (rr >= 0 && rr < ny && cc >= 0 && cc < nx && !nearDoorPortal[rr, cc])
                            cellType[rr, cc] = 0;
                    }
                }

                // إعادة فتح بوابات الأبواب بوضوح لمرور الإنسان من الأبواب فقط
                foreach (var dp in allDoorPortals)
                {
                    int cMin = Math.Max(0, (int)((dp.X - doorPortalRadius - minX) / dx));
                    int cMax = Math.Min(nx - 1, (int)((dp.X + doorPortalRadius - minX) / dx));
                    int rMin = Math.Max(0, (int)((dp.Y - doorPortalRadius - minY) / dy));
                    int rMax = Math.Min(ny - 1, (int)((dp.Y + doorPortalRadius - minY) / dy));
                    for (int rr = rMin; rr <= rMax; rr++)
                        for (int cc = cMin; cc <= cMax; cc++)
                            if (centers[rr, cc].DistanceTo(dp) <= doorPortalRadius)
                                cellType[rr, cc] = 1;
                }
            }

            (int R, int C) NearestCell(Point3d targetPt, bool corridorOnly)
            {
                int bestR = -1, bestC = -1;
                double bestD = double.MaxValue;
                for (int r = 0; r < ny; r++)
                {
                    for (int c = 0; c < nx; c++)
                    {
                        byte t = cellType[r, c];
                        if (corridorOnly ? (t != 1) : (t == 0)) continue;
                        double d = centers[r, c].DistanceTo(targetPt);
                        if (d < bestD) { bestD = d; bestR = r; bestC = c; }
                    }
                }
                return (bestR, bestC);
            }

            int[] dr8 = { -1, 1, 0, 0, -1, -1, 1, 1 };
            int[] dc8 = { 0, 0, -1, 1, -1, 1, -1, 1 };
            double[] step8 = { dy, dy, dx, dx, cellDiag, cellDiag, cellDiag, cellDiag };

            // فحص عدم اختراق حركة قطرية لجدار في الزاوية (No Corner-Cutting Through Diagonal Walls!)
            bool CanStep8(int r, int c, int m, bool allowFloorFallback)
            {
                int nr = r + dr8[m], nc = c + dc8[m];
                if (nr < 0 || nr >= ny || nc < 0 || nc >= nx) return false;
                byte ct = cellType[nr, nc];
                if (ct == 0 || (!allowFloorFallback && ct != 1)) return false;
                if (m >= 4)
                {
                    byte cA = cellType[r + dr8[m], c];
                    byte cB = cellType[r, c + dc8[m]];
                    if (cA == 0 || cB == 0) return false;
                }
                return true;
            }

            void RunDualDijkstraFromStair(
                Point3d dpt, bool allowFloorFallback,
                out double[,] trueGeoDist, out int[,] pR, out int[,] pC, out int reachedCorridorCells)
            {
                var guided = new double[ny, nx];
                trueGeoDist = new double[ny, nx];
                pR = new int[ny, nx];
                pC = new int[ny, nx];
                for (int r = 0; r < ny; r++)
                    for (int c = 0; c < nx; c++)
                    { guided[r, c] = double.MaxValue; trueGeoDist[r, c] = double.MaxValue; pR[r, c] = -1; pC[r, c] = -1; }

                reachedCorridorCells = 0;
                var startCell = NearestCell(dpt, corridorOnly: !allowFloorFallback);
                if (startCell.R < 0) startCell = NearestCell(dpt, corridorOnly: false);
                if (startCell.R < 0) return;

                double initDist = centers[startCell.R, startCell.C].DistanceTo(dpt);
                var heap = new MinHeap();
                guided[startCell.R, startCell.C] = initDist;
                trueGeoDist[startCell.R, startCell.C] = initDist;
                heap.Push(initDist, startCell.R, startCell.C);

                double targetClearDrw = Math.Max(Mm(500.0), Mm(wallOffsetMm));

                while (heap.Count > 0)
                {
                    var cur = heap.Pop();
                    if (cur.Dist > guided[cur.Row, cur.Col] + 1e-4) continue;
                    if (cellType[cur.Row, cur.Col] == 1) reachedCorridorCells++;

                    for (int m = 0; m < 8; m++)
                    {
                        if (!CanStep8(cur.Row, cur.Col, m, allowFloorFallback)) continue;
                        int nr = cur.Row + dr8[m], nc = cur.Col + dc8[m];
                        byte ct = cellType[nr, nc];

                        // وزن معتدل لتوسيط المسار داخل الممر بدون تشويه حساب المسافة الحقيقية (trueGeoDist)!
                        double guideW = (ct == 1) ? 1.0 : 2.8;
                        if (ct == 1 && !nearDoorPortal[nr, nc])
                        {
                            double clr = wallClearDrw[nr, nc];
                            if (clr < targetClearDrw)
                            {
                                double ratio = (targetClearDrw - clr) / targetClearDrw;
                                guideW += 0.65 * ratio * ratio;
                            }
                        }

                        double nGuide = cur.Dist + step8[m] * guideW;
                        if (nGuide < guided[nr, nc])
                        {
                            guided[nr, nc] = nGuide;
                            trueGeoDist[nr, nc] = trueGeoDist[cur.Row, cur.Col] + step8[m];
                            pR[nr, nc] = cur.Row;
                            pC[nr, nc] = cur.Col;
                            heap.Push(nGuide, nr, nc);
                        }
                    }
                }
            }

            int totalCorridorCells = 0;
            for (int r = 0; r < ny; r++)
                for (int c = 0; c < nx; c++)
                    if (cellType[r, c] == 1) totalCorridorCells++;

            int kCount = stairs.Count;
            var distMaps = new double[kCount][,];
            var parentRowMaps = new int[kCount][,];
            var parentColMaps = new int[kCount][,];
            var stairDoors = new Point3d[kCount];

            for (int i = 0; i < kCount; i++)
            {
                Point3d dpt = stairs[i].HasDoor ? stairs[i].DoorPoint : stairs[i].Center;
                stairDoors[i] = dpt;

                RunDualDijkstraFromStair(dpt, allowFloorFallback: false, out var d1, out var pr1, out var pc1, out int reached1);
                if (totalCorridorCells == 0 || reached1 < Math.Max(4, totalCorridorCells * 0.40))
                {
                    RunDualDijkstraFromStair(dpt, allowFloorFallback: true, out d1, out pr1, out pc1, out _);
                }

                distMaps[i] = d1;
                parentRowMaps[i] = pr1;
                parentColMaps[i] = pc1;
            }

            // فحص خط الرؤية المحمي (Line-of-Sight) على الشبكة — يمنع تماماً اختصار الزوايا عبر الجدران والسلالم!
            bool HasClearWalkLineOfSight(Point3d a, Point3d b)
            {
                double len = a.DistanceTo(b);
                if (len < Mm(35.0)) return true;
                int samples = Math.Max(4, (int)Math.Ceiling(len / (Math.Min(dx, dy) * 0.45)));
                for (int k = 1; k < samples; k++)
                {
                    double t = (double)k / samples;
                    double sx = a.X + (b.X - a.X) * t;
                    double sy = a.Y + (b.Y - a.Y) * t;
                    int cc = (int)((sx - minX) / dx);
                    int rr = (int)((sy - minY) / dy);
                    if (rr < 0 || rr >= ny || cc < 0 || cc >= nx) return false;
                    if (cellType[rr, cc] == 0) return false;
                }
                return true;
            }

            List<Point3d> SmoothPathLineOfSight(List<Point3d> rawPts)
            {
                if (rawPts == null || rawPts.Count <= 2) return rawPts ?? new List<Point3d>();
                var dedup = new List<Point3d> { rawPts[0] };
                for (int i = 1; i < rawPts.Count; i++)
                    if (rawPts[i].DistanceTo(dedup[dedup.Count - 1]) > Mm(35.0))
                        dedup.Add(rawPts[i]);
                if (dedup.Count <= 2) return dedup;

                // String-Pulling محمي بـ Line-of-Sight: يبسط الخطوط المتعرجة دون قطع أي جدار أو زاوية ممر!
                var smoothed = new List<Point3d> { dedup[0] };
                int anchor = 0;
                while (anchor < dedup.Count - 1)
                {
                    int furthest = anchor + 1;
                    for (int j = dedup.Count - 1; j > anchor + 1; j--)
                    {
                        if (HasClearWalkLineOfSight(dedup[anchor], dedup[j]))
                        {
                            furthest = j;
                            break;
                        }
                    }
                    smoothed.Add(dedup[furthest]);
                    anchor = furthest;
                }
                return smoothed;
            }

            double ComputeEuclideanLenM(List<Point3d> pts, out double sumDxM, out double sumDyM)
            {
                double eu = 0.0;
                sumDxM = 0.0;
                sumDyM = 0.0;
                if (pts == null) return 0.0;
                for (int k = 0; k < pts.Count - 1; k++)
                {
                    eu += pts[k].DistanceTo(pts[k + 1]);
                    sumDxM += Math.Abs(pts[k + 1].X - pts[k].X);
                    sumDyM += Math.Abs(pts[k + 1].Y - pts[k].Y);
                }
                sumDxM *= toMeters;
                sumDyM *= toMeters;
                return eu * toMeters;
            }

            List<Point3d> ReconstructCorridorPath(int stairIdx, Point3d fromDoorPt, int startR, int startC)
            {
                Point3d dpt = stairDoors[stairIdx];
                var pts = new List<Point3d> { fromDoorPt };
                int cr = startR, cc = startC;
                int guard = nx * ny + 10;
                while (cr >= 0 && cc >= 0 && guard-- > 0)
                {
                    pts.Add(centers[cr, cc]);
                    int nr = parentRowMaps[stairIdx][cr, cc];
                    int nc = parentColMaps[stairIdx][cr, cc];
                    cr = nr;
                    cc = nc;
                }
                pts.Add(dpt);
                return SmoothPathLineOfSight(pts);
            }

            // الحساب الرياضي الدقيق للمسار المشترك (Exact Resampled Shared-Prefix) — يعمل بدقة 0.00م لـ 1 أو 2 أو 3 أو 4+ مخارج!
            (double SharedM, List<Point3d> SharedPts) ComputeExactCorridorCommonPath(Point3d originPt, int r0, int c0)
            {
                var allPaths = new List<(int StairIdx, double LenM, List<Point3d> Pts)>();
                for (int s = 0; s < kCount; s++)
                {
                    if (distMaps[s][r0, c0] > 1e20) continue;
                    var p = ReconstructCorridorPath(s, originPt, r0, c0);
                    double lenM = ComputeEuclideanLenM(p, out _, out _);
                    allPaths.Add((s, lenM, p));
                }
                if (allPaths.Count == 0) return (0.0, new List<Point3d> { originPt });
                allPaths = allPaths.OrderBy(x => x.LenM).ToList();

                // عند وجود مخرج واحد فقط: كامل المسار هو Common Path
                if (allPaths.Count == 1)
                    return (allPaths[0].LenM, allPaths[0].Pts);

                var bestPath = allPaths[0].Pts;
                double minSharedM = double.MaxValue;
                List<Point3d> minSharedPts = new List<Point3d> { originPt };

                double resampStep = Mm(250.0);
                double sepTol = Math.Max(Mm(650.0), Math.Max(dx, dy) * 1.8);

                for (int a = 1; a < allPaths.Count; a++)
                {
                    var sp = ComputeResampledSharedPrefix(bestPath, allPaths[a].Pts, resampStep, sepTol, toMeters);
                    if (sp.SharedM < minSharedM)
                    {
                        minSharedM = sp.SharedM;
                        minSharedPts = sp.SharedPts;
                    }
                }

                return minSharedM < 1e20 ? (minSharedM, SmoothPathLineOfSight(minSharedPts)) : (0.0, new List<Point3d> { originPt });
            }

            // 4. تقييم كل الغرف بجميع أبوابها (Multi-Door Support):
            //    - Travel Distance = أسوأ نقطة في الغرفة عبر أفضل باب لها إلى أقرب مخرج
            //    - Common Path = في الغرفة ذات الباب الواحد (أو بابين متقاربين) يشمل مسار الغرفة + الجزء المشترك بالممر
            double worstPrimaryTravel = -1.0;
            double bestCommonPath = -1.0;

            if (rooms != null && rooms.Count > 0)
            {
                foreach (var rm in rooms)
                {
                    if (rm.Poly == null || rm.Poly.Count < 3) continue;
                    var roomDoors = rm.GetAllDoors();
                    if (roomDoors.Count == 0)
                        roomDoors.Add(NearestPointOnPolygon(rm.Center, rm.Poly));

                    // تحديد هل الغرفة تمتلك مخرجين متباعدين فعلياً (>= 1/3 قطر الغرفة)
                    bool roomHasTwoSeparatedDoors = false;
                    if (roomDoors.Count >= 2)
                    {
                        double rmDiag = ComputeTruePolygonDiameterDrw(rm.Poly);
                        double maxDoorSep = 0.0;
                        for (int a = 0; a < roomDoors.Count; a++)
                            for (int b = a + 1; b < roomDoors.Count; b++)
                                maxDoorSep = Math.Max(maxDoorSep, roomDoors[a].DistanceTo(roomDoors[b]));
                        roomHasTwoSeparatedDoors = (rmDiag > Mm(1000.0) && maxDoorSep >= rmDiag / 3.0);
                    }

                    // لكل باب في الغرفة: نبني مسار الغرفة + مسارات الممر لكل المخارج، ونختار للغرفة أفضل باب يقلل مسافة الهروب!
                    List<SolvedTravelRoute> bestDoorRoutes = null;
                    Point3d bestDoorChosen = roomDoors[0];
                    Point3d bestRoomWorstPt = rm.Center;
                    double bestRoomLegM = 0.0;
                    double bestDoorMinTravel = double.MaxValue;

                    foreach (var rDoor in roomDoors)
                    {
                        var roomPts = BuildWorstPathInsideRoom(rm.Poly, rm.Center, rDoor, Mm(wallOffsetMm), out double roomLegDrwM);
                        // تصحيح وحدة طول الغرفة للوحة غير المليمترات
                        double roomLegM = ComputeEuclideanLenM(roomPts, out _, out _);

                        var cell = NearestCell(rDoor, corridorOnly: true);
                        if (cell.R < 0 || centers[cell.R, cell.C].DistanceTo(rDoor) > Math.Max(Mm(2200.0), Math.Max(dx, dy) * 3.5))
                            cell = NearestCell(rDoor, corridorOnly: false);
                        if (cell.R < 0) continue;

                        var doorRoutes = new List<SolvedTravelRoute>();
                        for (int s = 0; s < kCount; s++)
                        {
                            if (distMaps[s][cell.R, cell.C] > 1e20) continue;
                            var corrPts = ReconstructCorridorPath(s, rDoor, cell.R, cell.C);

                            var fullPts = new List<Point3d>(roomPts);
                            for (int k = 1; k < corrPts.Count; k++)
                                fullPts.Add(corrPts[k]);

                            double euM = ComputeEuclideanLenM(fullPts, out double sumX, out double sumY);
                            doorRoutes.Add(new SolvedTravelRoute
                            {
                                StairIndex = s,
                                StairName = stairs[s].Name,
                                DoorPoint = stairDoors[s],
                                PathPoints = fullPts,
                                TotalDxM = sumX,
                                TotalDyM = sumY,
                                PathEuclideanM = euM
                            });
                        }

                        doorRoutes = doorRoutes.OrderBy(rt => rt.TotalLengthM).ToList();
                        if (doorRoutes.Count > 0 && doorRoutes[0].TotalLengthM < bestDoorMinTravel)
                        {
                            bestDoorMinTravel = doorRoutes[0].TotalLengthM;
                            bestDoorRoutes = doorRoutes;
                            bestDoorChosen = rDoor;
                            bestRoomWorstPt = roomPts[0];
                            bestRoomLegM = roomLegM;
                        }

                        // حساب Common Path لهذا الباب (الغرفة ذات الباب الواحد تفرض مسارها الداخلي كمسار مشترك)
                        if (!roomHasTwoSeparatedDoors)
                        {
                            var cpCorr = ComputeExactCorridorCommonPath(rDoor, cell.R, cell.C);
                            var cpPts = new List<Point3d>(roomPts);
                            for (int k = 1; k < cpCorr.SharedPts.Count; k++)
                                cpPts.Add(cpCorr.SharedPts[k]);
                            double totalCommonM = ComputeEuclideanLenM(cpPts, out _, out _);
                            if (totalCommonM > bestCommonPath)
                            {
                                bestCommonPath = totalCommonM;
                                sol.CommonPathRoomName = rm.Name;
                                sol.MaxCommonPathM = totalCommonM;
                                sol.CommonPathPoints = cpPts;
                            }
                        }
                    }

                    if (bestDoorRoutes != null && bestDoorRoutes.Count > 0 && bestDoorRoutes[0].TotalLengthM > worstPrimaryTravel)
                    {
                        worstPrimaryTravel = bestDoorRoutes[0].TotalLengthM;
                        sol.OriginRoomName = rm.Name;
                        sol.WorstPoint = bestRoomWorstPt;
                        sol.RoomDoorPoint = bestDoorChosen;
                        sol.HasRoomLeg = true;
                        sol.RoomLegM = bestRoomLegM;
                        sol.Routes = bestDoorRoutes;
                    }
                }
            }

            // 5. فحص خلايا الممرات (مع Sub-Sampling ذكي للسرعة) لاكتشاف أطول Dead-End Corridor حقيقي عند وجود مخرجين فأكثر
            if (kCount >= 2 && hasRealCorridors)
            {
                double maxDeadEndM = 0.0;
                int stride = Math.Max(1, Math.Min(nx, ny) / 38);
                for (int r = 0; r < ny; r += stride)
                {
                    for (int c = 0; c < nx; c += stride)
                    {
                        if (cellType[r, c] != 1) continue;
                        // نتفقد فقط الخلايا البعيدة قليلاً عن أبواب السلالم
                        if (stairDoors.Any(sd => centers[r, c].DistanceTo(sd) < Mm(900.0))) continue;
                        var deInfo = ComputeExactCorridorCommonPath(centers[r, c], r, c);
                        if (deInfo.SharedM > maxDeadEndM)
                        {
                            maxDeadEndM = deInfo.SharedM;
                            sol.MaxDeadEndM = deInfo.SharedM;
                            sol.DeadEndPoints = deInfo.SharedPts;
                            sol.DeadEndZoneName = "CORRIDOR";
                        }
                    }
                }
            }

            // 6. بديل احتياطي للوحات المفتوحة بدون غرف (Open Plan)
            if (sol.Routes.Count == 0)
            {
                int bestR = -1, bestC = -1;
                double bestD = -1.0;
                for (int pass = 0; pass < 2 && bestR < 0; pass++)
                {
                    for (int r = 0; r < ny; r++)
                    {
                        for (int c = 0; c < nx; c++)
                        {
                            if (pass == 0 ? (cellType[r, c] != 1) : (cellType[r, c] == 0)) continue;
                            double nearD = double.MaxValue;
                            for (int s = 0; s < kCount; s++)
                                if (distMaps[s][r, c] < nearD) nearD = distMaps[s][r, c];
                            if (nearD < 1e20 && nearD > bestD)
                            { bestD = nearD; bestR = r; bestC = c; }
                        }
                    }
                }

                if (bestR >= 0)
                {
                    sol.OriginRoomName = hasRealCorridors ? "CORRIDOR" : "FLOOR";
                    sol.WorstPoint = centers[bestR, bestC];
                    var routes = new List<SolvedTravelRoute>();
                    for (int s = 0; s < kCount; s++)
                    {
                        if (distMaps[s][bestR, bestC] > 1e20) continue;
                        var pts = ReconstructCorridorPath(s, sol.WorstPoint, bestR, bestC);
                        double euM = ComputeEuclideanLenM(pts, out double sx, out double sy);
                        routes.Add(new SolvedTravelRoute
                        {
                            StairIndex = s,
                            StairName = stairs[s].Name,
                            DoorPoint = stairDoors[s],
                            PathPoints = pts,
                            TotalDxM = sx,
                            TotalDyM = sy,
                            PathEuclideanM = euM
                        });
                    }
                    sol.Routes = routes.OrderBy(rt => rt.TotalLengthM).ToList();

                    if (sol.MaxCommonPathM < 0.2)
                    {
                        var cpInfo = ComputeExactCorridorCommonPath(sol.WorstPoint, bestR, bestC);
                        sol.CommonPathRoomName = sol.OriginRoomName;
                        sol.MaxCommonPathM = cpInfo.SharedM;
                        sol.CommonPathPoints = cpInfo.SharedPts;
                    }
                }
            }

            return sol;
        }

        private static double ComputeTruePolygonDiameterDrw(List<Point2d> pts)
        {
            if (pts == null || pts.Count < 2) return 0.0;
            // بناء الغلاف المحدب (Andrew's Monotone Chain Convex Hull) لإيجاد القطر الحقيقي في O(N log N)
            var sorted = pts.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            var hull = new List<Point2d>();
            double Cross(Point2d o, Point2d a, Point2d b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

            foreach (var p in sorted)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0.0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lowerCount = hull.Count;
            for (int i = sorted.Count - 2; i >= 0; i--)
            {
                var p = sorted[i];
                while (hull.Count > lowerCount && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0.0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }

            double maxD = 0.0;
            for (int i = 0; i < hull.Count; i++)
                for (int j = i + 1; j < hull.Count; j++)
                {
                    double d = hull[i].GetDistanceTo(hull[j]);
                    if (d > maxD) maxD = d;
                }
            return maxD;
        }

        private static List<Point3d> ResamplePath3D(List<Point3d> pts, double stepDrw)
        {
            var res = new List<Point3d>();
            if (pts == null || pts.Count == 0) return res;
            res.Add(pts[0]);
            double safeStep = Math.Max(1e-3, stepDrw);
            for (int i = 1; i < pts.Count; i++)
            {
                Point3d a = pts[i - 1], b = pts[i];
                double d = a.DistanceTo(b);
                if (d < 1e-5) continue;
                int n = Math.Max(1, (int)Math.Ceiling(d / safeStep));
                for (int k = 1; k <= n; k++)
                {
                    double t = (double)k / n;
                    res.Add(new Point3d(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, 0.0));
                }
            }
            return res;
        }

        private static (double SharedM, List<Point3d> SharedPts) ComputeResampledSharedPrefix(
            List<Point3d> pathA, List<Point3d> pathB, double stepDrw, double sepTolDrw, double toMeters)
        {
            var ra = ResamplePath3D(pathA, stepDrw);
            var rb = ResamplePath3D(pathB, stepDrw);
            int m = Math.Min(ra.Count, rb.Count);
            if (m < 2) return (0.0, pathA != null && pathA.Count > 0 ? new List<Point3d> { pathA[0] } : new List<Point3d>());

            var shared = new List<Point3d> { ra[0] };
            double cumDrw = 0.0;

            for (int i = 1; i < m; i++)
            {
                double sep = ra[i].DistanceTo(rb[i]);
                Vector3d va = ra[i] - ra[i - 1];
                Vector3d vb = rb[i] - rb[i - 1];
                double la = va.Length, lb = vb.Length;
                double dot = (la > 1e-5 && lb > 1e-5) ? (va.DotProduct(vb) / (la * lb)) : 1.0;

                if (sep <= sepTolDrw && dot >= 0.45)
                {
                    cumDrw += la;
                    shared.Add(ra[i]);
                }
                else
                {
                    break;
                }
            }

            return (cumDrw * toMeters, shared);
        }

        /// <summary>
        /// حل احتياطي للمخططات المفتوحة بدون ممرات محددة
        /// </summary>
        public static WorstCaseTravelSolution SolveOpenFloorWorstCase(
            List<Point2d> livePoly,
            List<EgressRoomDoorInfo> rooms,
            List<EscapeStairInfo> stairs,
            double wallOffsetMm)
        {
            var fakeCorr = new List<EgressCorridorZone>
            {
                new EgressCorridorZone { Index = 1, Name = "OPEN-FLOOR", Poly = livePoly }
            };
            return SolveCorridorAndRoomsNetwork(livePoly, rooms, fakeCorr, stairs, wallOffsetMm);
        }
    }

    /// <summary>
    /// نافذة معالج السلامة المعمارية المتكامل:
    /// 1. الغرف وأبوابها [20-30 غرفة]  2. الممرات/الطرقة  3. السلالم وأبوابها  4. حساب ورسم Travel + Common Path + Dead-End
    /// </summary>
    public class TravelDistanceLimitsDialog : Window
    {
        private readonly List<Point2d> _floorPoly;
        private readonly List<EgressRoomDoorInfo> _rooms;
        private readonly List<EgressCorridorZone> _corridors;
        private readonly List<EscapeStairInfo> _stairs;

        private readonly ComboBox _cmbOccupancy;
        private readonly CheckBox _chkSprk;
        private readonly TextBox _txtMaxTravel;
        private readonly TextBox _txtMaxCommon;
        private readonly TextBox _txtMaxDeadEnd;
        private readonly CheckBox _chkShowAllStairs;
        private readonly CheckBox _chkDrawCommonAndDeadEnd;
        private readonly CheckBox _chkInsertSummary;
        private readonly TextBlock _lblLivePreview;

        public TravelDialogAction ChosenAction { get; private set; } = TravelDialogAction.Cancel;
        public int SelectedOccupancyIndex { get; set; }
        public bool IsSprinklered { get; set; } = true;
        public double MaxTravelM { get; set; } = 91.0;
        public double MaxCommonPathM { get; set; } = 30.0;
        public double MaxDeadEndM { get; set; } = 15.0;
        public bool ShowPathsToAllStairs { get; set; } = true;
        public bool DrawCommonAndDeadEnd { get; set; } = true;
        public bool InsertSummaryBox { get; set; } = true;
        public WorstCaseTravelSolution PreviewSolution { get; private set; }

        public TravelDistanceLimitsDialog(
            List<Point2d> floorPoly,
            List<EgressRoomDoorInfo> rooms,
            List<EgressCorridorZone> corridors,
            List<EscapeStairInfo> stairs,
            int occIndex,
            bool isSprk,
            double maxTravel,
            double maxCommon,
            double maxDeadEnd,
            bool showAllStairs,
            bool drawCommonDe,
            bool insertSummary)
        {
            _floorPoly = floorPoly;
            _rooms = rooms;
            _corridors = corridors;
            _stairs = stairs;
            SelectedOccupancyIndex = occIndex;
            IsSprinklered = isSprk;
            MaxTravelM = maxTravel;
            MaxCommonPathM = maxCommon;
            MaxDeadEndM = maxDeadEnd;
            ShowPathsToAllStairs = showAllStairs;
            DrawCommonAndDeadEnd = drawCommonDe;
            InsertSummaryBox = insertSummary;

            double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(floorPoly);
            bool readyToSolve = stairs.Count >= 1 && stairs.All(s => s.HasDoor);

            Title = "Life Safety Egress Analyzer — Rooms, Corridors, Stairs & Doors (SBC 201 / NFPA 101)";
            Width = 650;
            SizeToContent = SizeToContent.Height;
            MinWidth = 580;
            MaxHeight = Math.Max(660, SystemParameters.WorkArea.Height * 0.92);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };

            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var btnRun = new Button
            {
                Content = readyToSolve
                    ? "Compute & Draw Travel, Common Path & Dead-End (حساب ورسم الكل)"
                    : "Select Stairs & Doors First (حدد السلالم والأبواب أولاً)",
                Width = 420,
                Height = 38,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(readyToSolve ? WpfColor.FromRgb(35, 160, 95) : WpfColor.FromRgb(42, 122, 205)),
                Foreground = WpfBrushes.White,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                IsDefault = true
            };
            btnRun.Click += (s, e) =>
            {
                SaveFields();
                ChosenAction = readyToSolve ? TravelDialogAction.ComputeAndDrawAll : TravelDialogAction.PickStairsAndDoors;
                DialogResult = true;
                Close();
            };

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
            btnCancel.Click += (s, e) => { ChosenAction = TravelDialogAction.Cancel; DialogResult = false; Close(); };

            btnRow.Children.Add(btnRun);
            btnRow.Children.Add(btnCancel);
            btnBorder.Child = btnRow;
            dock.Children.Add(btnBorder);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var root = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Architectural Egress Analyzer (Rooms + Corridors + Escape Stairs)",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(120, 240, 175)),
                Margin = new Thickness(0, 0, 0, 3)
            });
            root.Children.Add(new TextBlock
            {
                Text = $"Overall Floor Polyline Area: {areaM2:0.0} m²  —  Select Rooms (with Doors), Corridors, and Stairs (with Doors) below:",
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(185, 215, 245)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // 1. بطاقات الخطوات الثلاث (الغرف + الطرقة + السلالم)
            root.Children.Add(BuildStepCard(
                stepTitle: $"Step 1: Rooms & Room Doors (الغرف وأبوابها المفتوحة على الطرقة) — [{rooms.Count} Room(s) Picked]",
                detailText: rooms.Count > 0
                    ? $"Registered {rooms.Count} rooms with doors ({string.Join(", ", rooms.Take(5).Select(rm => rm.Name))}{(rooms.Count > 5 ? "..." : "")})."
                    : "Pick each room polyline (e.g., 10, 20, or 30 rooms) and click its door location opening onto the corridor.",
                btnText: rooms.Count > 0 ? "Add / Re-Pick\nRooms & Doors" : "Pick Rooms\n& Doors",
                btnColor: rooms.Count > 0 ? WpfColor.FromRgb(45, 125, 95) : WpfColor.FromRgb(42, 122, 205),
                onClick: () => { SaveFields(); ChosenAction = TravelDialogAction.PickRoomsAndDoors; DialogResult = true; Close(); }));

            root.Children.Add(BuildStepCard(
                stepTitle: $"Step 2: Corridors / Hallways (الطرقة والممرات) — [{corridors.Count} Corridor(s) Picked]",
                detailText: corridors.Count > 0
                    ? $"Registered {corridors.Count} corridor polyline(s) ({corridors.Sum(c => SprinklerPolygonCalculator.ComputeAreaM2(c.Poly)):0.0} m²)."
                    : "Pick polyline(s) of the corridor(s) connecting rooms to stairs (supports 1 or multiple connected corridors).",
                btnText: corridors.Count > 0 ? "Add / Re-Pick\nCorridors" : "Pick Corridors\n(الطرقة)",
                btnColor: corridors.Count > 0 ? WpfColor.FromRgb(45, 125, 95) : WpfColor.FromRgb(42, 122, 205),
                onClick: () => { SaveFields(); ChosenAction = TravelDialogAction.PickCorridors; DialogResult = true; Close(); }));

            root.Children.Add(BuildStepCard(
                stepTitle: $"Step 3: Escape Stairs & Stair Doors (سلالم الهروب وأبوابها) — [{stairs.Count} Stair(s) Picked]",
                detailText: stairs.Count > 0
                    ? $"Registered {stairs.Count} stair(s): {string.Join(", ", stairs.Select(s => s.Name + (s.HasDoor ? " ✓" : " (No Door)")))}."
                    : "Enter number of escape stairs (2, 3, 4...), pick each stair polyline, and click its exit door circle.",
                btnText: stairs.Count > 0 ? "Re-Pick Stairs\n& Doors" : "Pick Stairs\n& Doors",
                btnColor: readyToSolve ? WpfColor.FromRgb(45, 125, 95) : WpfColor.FromRgb(205, 65, 55),
                onClick: () => { SaveFields(); ChosenAction = TravelDialogAction.PickStairsAndDoors; DialogResult = true; Close(); }));

            // 2. حدود الكود (SBC 201 / NFPA 101)
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(255) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbOccupancy = new ComboBox { Height = 26 };
            foreach (var p in LifeSafetyCatalog.ProtectionProfiles)
                _cmbOccupancy.Items.Add(p.GroupTitle);
            _cmbOccupancy.SelectedIndex = Math.Max(0, Math.Min(LifeSafetyCatalog.ProtectionProfiles.Length - 1, occIndex));
            _cmbOccupancy.SelectionChanged += (s, e) => ApplyPreset();
            AddRow(grid, r++, "Occupancy Type (تصنيف الإشغال):", _cmbOccupancy);

            _txtMaxTravel = MakeBox(maxTravel.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Max Travel Distance Limit (m):", _txtMaxTravel);

            _txtMaxCommon = MakeBox(maxCommon.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Max Common Path Limit (m):", _txtMaxCommon);

            _txtMaxDeadEnd = MakeBox(maxDeadEnd.ToString("0", CultureInfo.InvariantCulture));
            AddRow(grid, r++, "Max Dead-End Corridor Limit (m):", _txtMaxDeadEnd);

            root.Children.Add(grid);

            _chkSprk = MakeChk("Sprinklered Building (مغطى بالرشاشات — 1/3 Diagonal Stair Separation)", isSprk);
            _chkSprk.Checked += (s, e) => ApplyPreset();
            _chkSprk.Unchecked += (s, e) => ApplyPreset();

            _chkShowAllStairs = MakeChk("Draw Worst-Case Travel Paths to ALL Escape Stairs", showAllStairs);
            _chkDrawCommonAndDeadEnd = MakeChk("Auto-Detect & Draw Worst Common Path + Dead-End Corridor", drawCommonDe);
            _chkInsertSummary = MakeChk("Insert Comprehensive Egress Compliance Table next to Plan", insertSummary);

            root.Children.Add(_chkSprk);
            root.Children.Add(_chkShowAllStairs);
            root.Children.Add(_chkDrawCommonAndDeadEnd);
            root.Children.Add(_chkInsertSummary);

            // 3. المعاينة الحية للنتائج
            var resBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 39, 49)),
                BorderBrush = new WpfSolidColorBrush(readyToSolve ? WpfColor.FromRgb(55, 165, 105) : WpfColor.FromRgb(75, 90, 110)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 8, 0, 2)
            };
            _lblLivePreview = new TextBlock
            {
                FontSize = 12,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 232, 245)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19
            };
            resBox.Child = _lblLivePreview;
            root.Children.Add(resBox);

            scroll.Content = root;
            dock.Children.Add(scroll);
            Content = dock;

            _txtMaxTravel.TextChanged += (s, e) => RefreshPreview();
            _txtMaxCommon.TextChanged += (s, e) => RefreshPreview();
            _txtMaxDeadEnd.TextChanged += (s, e) => RefreshPreview();
            RefreshPreview();
        }

        private Border BuildStepCard(string stepTitle, string detailText, string btnText, WpfColor btnColor, Action onClick)
        {
            var card = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(31, 37, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 80, 100)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var dp = new DockPanel { LastChildFill = true };
            var btn = new Button
            {
                Content = btnText,
                Width = 115,
                Height = 42,
                Margin = new Thickness(10, 0, 0, 0),
                Background = new WpfSolidColorBrush(btnColor),
                Foreground = WpfBrushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0)
            };
            btn.Click += (s, e) => onClick();
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = stepTitle,
                FontSize = 12.2,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 215, 110)),
                TextWrapping = TextWrapping.Wrap
            });
            sp.Children.Add(new TextBlock
            {
                Text = detailText,
                FontSize = 11.5,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(205, 220, 238)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
            dp.Children.Add(sp);
            card.Child = dp;
            return card;
        }

        private void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private TextBox MakeBox(string val) => new TextBox
        {
            Text = val, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(42, 48, 58)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 95, 110))
        };

        private CheckBox MakeChk(string txt, bool chk) => new CheckBox
        {
            Content = txt, IsChecked = chk, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(220, 230, 240)),
            FontSize = 12, Margin = new Thickness(0, 2, 0, 2)
        };

        private void ApplyPreset()
        {
            var p = LifeSafetyCatalog.ProtectionProfiles[Math.Max(0, _cmbOccupancy.SelectedIndex)];
            bool sprk = _chkSprk.IsChecked == true;
            _txtMaxTravel.Text = (sprk ? p.MaxTravelSprkM : p.MaxTravelNonSprkM).ToString("0", CultureInfo.InvariantCulture);
            _txtMaxCommon.Text = (sprk ? p.MaxCommonPathSprkM : p.MaxCommonPathNonSprkM).ToString("0", CultureInfo.InvariantCulture);
            _txtMaxDeadEnd.Text = (sprk ? p.MaxDeadEndSprkM : p.MaxDeadEndNonSprkM).ToString("0", CultureInfo.InvariantCulture);
            RefreshPreview();
        }

        private void SaveFields()
        {
            SelectedOccupancyIndex = Math.Max(0, _cmbOccupancy.SelectedIndex);
            IsSprinklered = _chkSprk.IsChecked == true;
            MaxTravelM = ParseDbl(_txtMaxTravel.Text, 91.0);
            MaxCommonPathM = ParseDbl(_txtMaxCommon.Text, 30.0);
            MaxDeadEndM = ParseDbl(_txtMaxDeadEnd.Text, 15.0);
            ShowPathsToAllStairs = _chkShowAllStairs.IsChecked == true;
            DrawCommonAndDeadEnd = _chkDrawCommonAndDeadEnd.IsChecked == true;
            InsertSummaryBox = _chkInsertSummary.IsChecked == true;
        }

        private void RefreshPreview()
        {
            if (_stairs.Count == 0 || !_stairs.All(st => st.HasDoor))
            {
                _lblLivePreview.Text =
                    "Complete Steps 1, 2 & 3 above (Rooms + Doors, Corridors, Stairs + Doors) to compute:\n" +
                    "• Worst-Case Exit Travel Distance (Room Interior + Corridor Path to Stairs)\n" +
                    "• Maximum Common Path of Travel & Maximum Dead-End Corridor";
                return;
            }

            double maxT = ParseDbl(_txtMaxTravel.Text, 91.0);
            double maxCp = ParseDbl(_txtMaxCommon.Text, 30.0);
            double maxDe = ParseDbl(_txtMaxDeadEnd.Text, 15.0);

            PreviewSolution = WorstCaseTravelSolver.SolveCorridorAndRoomsNetwork(_floorPoly, _rooms, _corridors, _stairs, 1000.0);
            var s = PreviewSolution;

            var sb = new StringBuilder();
            bool trOk = s.NearestExitM <= maxT + 0.05;
            sb.AppendLine($"• Worst-Case Travel Distance (from {s.OriginRoomName}): {s.NearestExitM:0.00} m  [Limit {maxT:0}m — {(trOk ? "OK" : "EXCEEDS!")}]");
            for (int i = 0; i < s.Routes.Count; i++)
            {
                var rt = s.Routes[i];
                sb.AppendLine($"    → {rt.StairName}: X={rt.TotalDxM:0.0}m + Y={rt.TotalDyM:0.0}m = {rt.TotalLengthM:0.00} m");
            }
            if (s.MaxCommonPathM > 0.05)
            {
                bool cpOk = s.MaxCommonPathM <= maxCp + 0.05;
                sb.AppendLine($"• Max Common Path ({s.CommonPathRoomName}): {s.MaxCommonPathM:0.00} m  [Limit {maxCp:0}m — {(cpOk ? "OK" : "EXCEEDS!")}]");
            }
            if (s.MaxDeadEndM > 0.05)
            {
                bool deOk = s.MaxDeadEndM <= maxDe + 0.05;
                sb.AppendLine($"• Max Dead-End Corridor: {s.MaxDeadEndM:0.00} m  [Limit {maxDe:0}m — {(deOk ? "OK" : "EXCEEDS!")}]");
            }

            _lblLivePreview.Text = sb.ToString().TrimEnd();
            _lblLivePreview.Foreground = new WpfSolidColorBrush(trOk ? WpfColor.FromRgb(125, 240, 175) : WpfColor.FromRgb(255, 135, 115));
        }

        private static double ParseDbl(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0) ? v : fb;
    }

    // =========================================================================
    // 5. أوامر أوتوكاد الكاملة لتابة Life Safety
    // =========================================================================
    public class LifeSafetyCommands
    {
        private static int _commonPathCounter = 1;
        private static LifeSafetySymbolType _symType = LifeSafetySymbolType.EXIT;
        private static double _symRot = 0.0;

        // ---------------------------------------------------------------------
        // Command 1: عزل الجدران (LS_FIRE_WALL)
        // ---------------------------------------------------------------------
        [CommandMethod("LS_FIRE_WALL")]
        public void DrawOrTagFireBarrierWall()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            var dlg = new FireWallRatingDialog();
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            FireWallRating rating = dlg.SelectedRating;
            string elemName = dlg.ElementName;
            bool addTag = dlg.AddCalloutTag;

            if (dlg.DrawNewPolylineMode)
            {
                PromptPointResult p0 = ed.GetPoint($"\nPick start point for {LifeSafetyCatalog.GetWallCode(rating)} Fire Barrier ({elemName}): ");
                if (p0.Status != PromptStatus.OK) return;

                var pts = new List<Point2d> { new Point2d(p0.Value.X, p0.Value.Y) };
                Point3d last = p0.Value;

                while (true)
                {
                    var ppo = new PromptPointOptions("\nPick next wall corner (or Enter to finish): ")
                    {
                        BasePoint = last,
                        UseBasePoint = true,
                        AllowNone = true
                    };
                    PromptPointResult pr = ed.GetPoint(ppo);
                    if (pr.Status != PromptStatus.OK) break;
                    pts.Add(new Point2d(pr.Value.X, pr.Value.Y));
                    last = pr.Value;
                }

                if (pts.Count < 2) return;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var pl = new DbPolyline(pts.Count);
                    for (int i = 0; i < pts.Count; i++)
                        pl.AddVertexAt(i, pts[i], 0.0, 45.0, 45.0);

                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                    ApplyFireRatingToPolyline(tr, db, space, pl, rating, elemName, addTag);
                    tr.Commit();
                }
            }
            else
            {
                int count = 0;
                while (true)
                {
                    var peo = new PromptEntityOptions(
                        $"\nSelect Wall Polyline/Line for {LifeSafetyCatalog.GetWallCode(rating)} ({elemName}) [or Esc to finish]: ");
                    peo.SetRejectMessage("\nPlease select a Polyline or Line.");
                    peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);
                    peo.AddAllowedClass(typeof(Line), exactMatch: true);

                    PromptEntityResult per = ed.GetEntity(peo);
                    if (per.Status != PromptStatus.OK) break;

                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        Entity ent = (Entity)tr.GetObject(per.ObjectId, OpenMode.ForWrite);

                        if (ent is DbPolyline pl)
                        {
                            ApplyFireRatingToPolyline(tr, db, space, pl, rating, elemName, addTag);
                            count++;
                        }
                        else if (ent is Line ln)
                        {
                            var tempPl = new DbPolyline(2);
                            tempPl.AddVertexAt(0, new Point2d(ln.StartPoint.X, ln.StartPoint.Y), 0, 45.0, 45.0);
                            tempPl.AddVertexAt(1, new Point2d(ln.EndPoint.X, ln.EndPoint.Y), 0, 45.0, 45.0);
                            space.AppendEntity(tempPl);
                            tr.AddNewlyCreatedDBObject(tempPl, true);
                            ApplyFireRatingToPolyline(tr, db, space, tempPl, rating, elemName, addTag);
                            count++;
                        }

                        tr.Commit();
                    }
                }

                if (count > 0)
                    ed.WriteMessage($"\n[Fire Barrier] Applied {LifeSafetyCatalog.GetWallCode(rating)} ({elemName}) to {count} wall(s).");
            }
        }

        private void ApplyFireRatingToPolyline(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            DbPolyline pl,
            FireWallRating rating,
            string elemName,
            bool addTag)
        {
            string layer = LifeSafetyCatalog.GetWallLayer(rating);
            short color = LifeSafetyCatalog.GetWallColor(rating);
            string code = LifeSafetyCatalog.GetWallCode(rating);

            pl.Layer = layer;
            pl.ColorIndex = color;
            pl.ConstantWidth = 100.0;
            pl.Linetype = LifeSafetyCatalog.DashedWallLinetype;

            double totalLenMm = pl.Length;
            double totalLenM = totalLenMm / 1000.0;

            LifeSafetyCatalog.AttachXData(
                tr, db, pl, "FIRE_WALL", code, $"{code} - {elemName}", totalLenM, 0.0);

            // رسم رموز عزل الجدران القياسية (Slash Ticks / Diamonds) على طول الجدار
            double step = 850.0;
            double tickHalf = 115.0;
            Point3d bestLabelPt = pl.StartPoint;
            double bestSegLen = 0.0;

            int segCount = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
            for (int i = 0; i < segCount; i++)
            {
                Point2d a2 = pl.GetPoint2dAt(i);
                Point2d b2 = pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices);
                Point3d a = new Point3d(a2.X, a2.Y, 0.0);
                Point3d b = new Point3d(b2.X, b2.Y, 0.0);
                double segLen = a.DistanceTo(b);
                if (segLen < 120.0) continue;

                if (segLen > bestSegLen)
                {
                    bestSegLen = segLen;
                    bestLabelPt = a + ((b - a) * 0.5);
                }

                Vector3d dir = (b - a).GetNormal();
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);

                for (double d = step * 0.5; d < segLen - 80.0; d += step)
                {
                    Point3d c = a + dir * d;
                    DrawWallRatingTick(tr, space, c, dir, perp, tickHalf, rating, layer, color);
                }
            }

            if (addTag && totalLenMm > 200.0)
            {
                var mt = new MText
                {
                    Layer = LifeSafetyCatalog.TagLayer,
                    Location = bestLabelPt + new Vector3d(0, 180.0, 0),
                    TextHeight = 120.0,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = color,
                    Contents = $"{code} FIRE BARRIER\\P({elemName})"
                };
                space.AppendEntity(mt);
                tr.AddNewlyCreatedDBObject(mt, true);
            }
        }

        private static void DrawWallRatingTick(
            Transaction tr,
            BlockTableRecord space,
            Point3d c,
            Vector3d dir,
            Vector3d perp,
            double h,
            FireWallRating rating,
            string layer,
            short color)
        {
            void AddTickLine(Point3d p1, Point3d p2)
            {
                var l = new Line(p1, p2) { Layer = layer, ColorIndex = color };
                space.AppendEntity(l);
                tr.AddNewlyCreatedDBObject(l, true);
            }

            if (rating == FireWallRating.SmokeBarrier)
            {
                // معين صغير لحاجز الدخان (Smoke Barrier)
                AddTickLine(c + perp * h, c + dir * (h * 0.7));
                AddTickLine(c + dir * (h * 0.7), c - perp * h);
                AddTickLine(c - perp * h, c - dir * (h * 0.7));
                AddTickLine(c - dir * (h * 0.7), c + perp * h);
                return;
            }

            int slashCount = (int)rating; // 1, 2, 3, or 4 slashes
            double spacing = 55.0;
            double startOffset = -((slashCount - 1) * spacing) * 0.5;
            Vector3d slant = (perp + dir * 0.55).GetNormal() * h;

            for (int k = 0; k < slashCount; k++)
            {
                Point3d pos = c + dir * (startOffset + k * spacing);
                AddTickLine(pos - slant, pos + slant);
            }
        }

        // ---------------------------------------------------------------------
        // Command 2: مستشار متطلبات الحماية (LS_PROTECTION_CHECK)
        // ---------------------------------------------------------------------
        [CommandMethod("LS_PROTECTION_CHECK")]
        public void OpenLifeSafetyAdvisor()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            var dlg = new LifeSafetyAdvisorDialog();
            if (AcadApp.ShowModalWindow(dlg) != true || !dlg.RequestInsertTable || dlg.SelectedProfile == null)
                return;

            PromptPointResult ppr = ed.GetPoint("\nPick top-left corner to insert Life Safety Requirements Table: ");
            if (ppr.Status != PromptStatus.OK) return;

            InsertProtectionMatrixTable(db, new Point3d(ppr.Value.X, ppr.Value.Y, 0.0), dlg.SelectedProfile, dlg.IsSprinklered);
        }

        private void InsertProtectionMatrixTable(Database db, Point3d topLeft, OccupancyProtectionProfile p, bool sprk)
        {
            double wCol1 = 3600.0;
            double wCol2 = 5400.0;
            double totalW = wCol1 + wCol2;
            double titleH = 600.0;
            double rowH = 420.0;

            double travel = sprk ? p.MaxTravelSprkM : p.MaxTravelNonSprkM;
            double common = sprk ? p.MaxCommonPathSprkM : p.MaxCommonPathNonSprkM;
            double deadEnd = sprk ? p.MaxDeadEndSprkM : p.MaxDeadEndNonSprkM;

            var rows = new List<(string K, string V, short Color)>
            {
                ("Occupancy Classification", p.GroupTitle, 7),
                ("Sprinkler Protection Status", sprk ? "Fully Sprinklered (NFPA 13)" : "Non-Sprinklered", sprk ? (short)3 : (short)1),
                ("Exit Stairway Enclosure", p.ExitStairRating, 1),
                ("Elevator Lobby / Vestibule", p.ElevatorLobbyReq, 2),
                ("Elevator Hoistway Shaft", p.ElevatorShaftRating, 1),
                ("Electrical / Transformer Room", p.ElectricalRoomRating, 1),
                ("Fire Pump Room Enclosure", p.FirePumpRoomRating, 1),
                ("Mechanical / Boiler Room", p.MechBoilerRoomRating, 3),
                ("Exit Access Corridor Rating", sprk ? p.CorridorRatingSprk : p.CorridorRatingNonSprk, 4),
                ("Max Travel / Common / Dead-End", $"Travel: {travel:0}m  |  Common Path: {common:0}m  |  Dead-End: {deadEnd:0}m", 2),
                ("Exit Width Capacity Factors", sprk ? "Doors: 5.0 mm/person  |  Stairs: 7.6 mm/person" : "Doors: 7.6 mm/person  |  Stairs: 10.0 mm/person", 7)
            };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double x0 = topLeft.X;
                double yCur = topLeft.Y;

                AddBox(tr, space, x0, yCur - titleH, x0 + totalW, yCur, 18.0, 2);
                AddTxt(tr, space, "LIFE SAFETY & FIRE PROTECTION REQUIREMENTS (SBC 201 / NFPA 101)", new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), 175.0, AttachmentPoint.MiddleCenter, 2);
                yCur -= titleH;

                foreach (var r in rows)
                {
                    double yBot = yCur - rowH;
                    double yMid = yCur - rowH * 0.5;
                    AddLn(tr, space, x0, yBot, x0 + totalW, yBot, 8);
                    AddLn(tr, space, x0 + wCol1, yCur, x0 + wCol1, yBot, 8);
                    AddTxt(tr, space, r.K, new Point3d(x0 + 140.0, yMid, 0), 115.0, AttachmentPoint.MiddleLeft, 7);
                    AddTxt(tr, space, r.V, new Point3d(x0 + wCol1 + 140.0, yMid, 0), 110.0, AttachmentPoint.MiddleLeft, r.Color);
                    yCur = yBot;
                }

                double footerH = 340.0;
                AddBox(tr, space, x0, yCur - footerH, x0 + totalW, yCur, 10.0, 8);
                AddTxt(tr, space, "Prepared by eng.ahmed reda — Senior mechanical engineer | +966567161956", new Point3d(x0 + totalW * 0.5, yCur - footerH * 0.5, 0), 100.0, AttachmentPoint.MiddleCenter, 8);
                yCur -= footerH;

                AddBox(tr, space, x0, yCur, x0 + totalW, topLeft.Y, 20.0, 7);
                tr.Commit();
            }
        }

        // ---------------------------------------------------------------------
        // Command 3: حساب حمل الإشغال (LS_OCCUPANT_LOAD) — دائرة فيها معامل الحمل + مساحة الغرفة + عدد الأشخاص الفعلي
        // ---------------------------------------------------------------------
        [CommandMethod("LS_OCCUPANT_LOAD")]
        public void CalculateAndTagOccupantLoad()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            while (true)
            {
                var peo = new PromptEntityOptions("\nSelect closed Room Polyline to calculate Occupant Load (or Esc to exit): ");
                peo.SetRejectMessage("\nPlease select a closed Polyline (PLINE / RECTANG).");
                peo.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                List<Point2d> polyPts;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline pl = (DbPolyline)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    if (pl.NumberOfVertices < 3)
                    {
                        ed.WriteMessage("\nSelected polyline must have at least 3 vertices.");
                        continue;
                    }
                    polyPts = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                    tr.Commit();
                }

                double areaM2 = SprinklerPolygonCalculator.ComputeAreaM2(polyPts);
                if (areaM2 < 0.2)
                {
                    ed.WriteMessage("\nSelected polyline area is too small (< 0.2 m²). Check drawing units (mm).");
                    continue;
                }

                var dlg = new OccupantLoadDialog(areaM2);
                if (AcadApp.ShowModalWindow(dlg) != true) break;

                // حساب مركز الغرفة الافتراضي مع إتاحة النقر لتعديل موضع الدائرة
                SprinklerPolygonCalculator.GetBounds(polyPts, out double minX, out double minY, out double maxX, out double maxY);
                Point3d defaultCenter = new Point3d((minX + maxX) * 0.5 - 350.0, (minY + maxY) * 0.5 + 120.0, 0.0);

                var ppo = new PromptPointOptions("\nPick tag insertion point inside room (or Enter for room center): ")
                {
                    BasePoint = defaultCenter,
                    UseBasePoint = true,
                    AllowNone = true
                };
                PromptPointResult ppr = ed.GetPoint(ppo);
                if (ppr.Status == PromptStatus.Cancel) break;
                Point3d tagOrigin = ppr.Status == PromptStatus.OK ? new Point3d(ppr.Value.X, ppr.Value.Y, 0.0) : defaultCenter;

                DrawOccupantLoadSymbol(db, tagOrigin, areaM2, dlg);
                ed.WriteMessage(
                    $"\n[Occupant Load] {dlg.SpaceTitle} ({dlg.GroupCode}): Area={areaM2:0.00} m², " +
                    $"Factor={dlg.LoadFactorM2PerPerson:0.00} m²/P -> {dlg.ActualPersons} Persons.");
            }
        }

        private void DrawOccupantLoadSymbol(Database db, Point3d center, double areaM2, OccupantLoadDialog dlg)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                DrawDividedOccupantCircle(
                    tr, db, space, center, dlg.LoadFactorM2PerPerson, areaM2, dlg.ActualPersons,
                    dlg.GroupCode, dlg.SpaceTitle);
                tr.Commit();
            }
        }

        /// <summary>
        /// يرسم دائرة حمل الإشغال الحمراء المقسمة (O.L M²/P | AREA M² / OCCUPANT) مطابقة لمخطط السلامة المعتمد
        /// </summary>
        public static void DrawDividedOccupantCircle(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d center, double factorM2PerPerson, double areaM2, int actualPersons,
            string groupCode, string spaceTitle)
        {
            double r = 295.0;
            short red = 1;
            string lyr = LifeSafetyCatalog.OccLoadLayer;

            var cOuter = new Circle(center, Vector3d.ZAxis, r) { Layer = lyr, ColorIndex = red };
            space.AppendEntity(cOuter);
            tr.AddNewlyCreatedDBObject(cOuter, true);

            var hLine = new Line(new Point3d(center.X - r, center.Y, 0.0), new Point3d(center.X + r, center.Y, 0.0)) { Layer = lyr, ColorIndex = red };
            var vLine = new Line(new Point3d(center.X, center.Y, 0.0), new Point3d(center.X, center.Y + r, 0.0)) { Layer = lyr, ColorIndex = red };
            space.AppendEntity(hLine); tr.AddNewlyCreatedDBObject(hLine, true);
            space.AppendEntity(vLine); tr.AddNewlyCreatedDBObject(vLine, true);

            var txtOl = new MText
            {
                Layer = lyr,
                Location = new Point3d(center.X - r * 0.44, center.Y + r * 0.42, 0.0),
                TextHeight = 46.0,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = red,
                Contents = $"O.L\\P(M²/P)\\P{factorM2PerPerson:0.00}"
            };
            var txtArea = new MText
            {
                Layer = lyr,
                Location = new Point3d(center.X + r * 0.44, center.Y + r * 0.42, 0.0),
                TextHeight = 46.0,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = red,
                Contents = $"AREA\\P(M²)\\P{areaM2:0.00}"
            };
            var txtOcc = new MText
            {
                Layer = lyr,
                Location = new Point3d(center.X, center.Y - r * 0.44, 0.0),
                TextHeight = 52.0,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = red,
                Contents = $"OCCUPANT\\P{actualPersons}"
            };
            space.AppendEntity(txtOl); tr.AddNewlyCreatedDBObject(txtOl, true);
            space.AppendEntity(txtArea); tr.AddNewlyCreatedDBObject(txtArea, true);
            space.AppendEntity(txtOcc); tr.AddNewlyCreatedDBObject(txtOcc, true);

            LifeSafetyCatalog.AttachXData(
                tr, db, cOuter, "OCC_LOAD", groupCode ?? "B",
                $"{spaceTitle} ({factorM2PerPerson:0.00} m²/P)",
                areaM2, actualPersons);
        }

        // ---------------------------------------------------------------------
        // Command 4: حساب Travel Distance + Common Path + Dead-End (المساحة الإجمالية -> الغرف بأبوابها -> الطرقة -> السلالم بأبوابها)
        // ---------------------------------------------------------------------
        [CommandMethod("LS_TRAVEL_DISTANCE")]
        public void CalculateTravelDistanceToStairs()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            // 1. اختيار Polyline المساحة الإجمالية للدور
            var peoFloor = new PromptEntityOptions("\nStep 1 — Select overall Floor Polyline (المساحة الإجمالية للمكان): ");
            peoFloor.SetRejectMessage("\nPlease select a closed Polyline representing the overall floor.");
            peoFloor.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

            PromptEntityResult perFloor = ed.GetEntity(peoFloor);
            if (perFloor.Status != PromptStatus.OK) return;

            List<Point2d> floorPoly;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                DbPolyline pl = (DbPolyline)tr.GetObject(perFloor.ObjectId, OpenMode.ForRead);
                if (pl.NumberOfVertices < 3)
                {
                    ed.WriteMessage("\nFloor polyline must have at least 3 vertices.");
                    return;
                }
                floorPoly = SprinklerPolygonCalculator.ExtractPolygonPoints(pl);
                tr.Commit();
            }

            var rooms = new List<EgressRoomDoorInfo>();
            var corridors = new List<EgressCorridorZone>();
            var stairs = new List<EscapeStairInfo>();

            int occIdx = 0;
            bool isSprk = true;
            double maxTravel = 91.0, maxCommon = 30.0, maxDeadEnd = 15.0;
            bool showAllStairs = true, drawCommonDe = true, insertSummary = true;

            while (true)
            {
                var dlg = new TravelDistanceLimitsDialog(
                    floorPoly, rooms, corridors, stairs,
                    occIdx, isSprk, maxTravel, maxCommon, maxDeadEnd,
                    showAllStairs, drawCommonDe, insertSummary);

                bool? ok = AcadApp.ShowModalWindow(dlg);
                if (ok != true || dlg.ChosenAction == TravelDialogAction.Cancel)
                    return;

                occIdx = dlg.SelectedOccupancyIndex;
                isSprk = dlg.IsSprinklered;
                maxTravel = dlg.MaxTravelM;
                maxCommon = dlg.MaxCommonPathM;
                maxDeadEnd = dlg.MaxDeadEndM;
                showAllStairs = dlg.ShowPathsToAllStairs;
                drawCommonDe = dlg.DrawCommonAndDeadEnd;
                insertSummary = dlg.InsertSummaryBox;

                if (dlg.ChosenAction == TravelDialogAction.PickRoomsAndDoors)
                {
                    PickRoomsAndDoorsSequence(db, ed, rooms);
                    continue;
                }

                if (dlg.ChosenAction == TravelDialogAction.PickCorridors)
                {
                    PickCorridorsSequence(db, ed, corridors);
                    continue;
                }

                if (dlg.ChosenAction == TravelDialogAction.PickStairsAndDoors)
                {
                    PickStairsAndDoorsSequence(db, ed, stairs);
                    continue;
                }

                if (dlg.ChosenAction == TravelDialogAction.ComputeAndDrawAll)
                {
                    var sol = dlg.PreviewSolution ?? WorstCaseTravelSolver.SolveCorridorAndRoomsNetwork(floorPoly, rooms, corridors, stairs, 1000.0);
                    DrawCompleteEgressSolution(db, floorPoly, stairs, sol, maxTravel, maxCommon, maxDeadEnd, isSprk, showAllStairs, drawCommonDe, insertSummary);
                    ed.WriteMessage(
                        $"\n[Life Safety Egress] Worst Travel ({sol.OriginRoomName}) = {sol.NearestExitM:0.00} m | " +
                        $"Common Path = {sol.MaxCommonPathM:0.00} m | Dead-End = {sol.MaxDeadEndM:0.00} m.");
                    return;
                }
            }
        }

        private void PickRoomsAndDoorsSequence(Database db, Editor ed, List<EgressRoomDoorInfo> rooms)
        {
            var pio = new PromptIntegerOptions("\nHow many rooms to add now? (أدخل عدد الغرف مثل 10 أو 20 أو 30): ")
            {
                DefaultValue = 10,
                UseDefaultValue = true,
                LowerLimit = 1,
                UpperLimit = 150
            };
            PromptIntegerResult pir = ed.GetInteger(pio);
            if (pir.Status != PromptStatus.OK) return;

            int toAdd = pir.Value;
            for (int k = 1; k <= toAdd; k++)
            {
                int roomNum = rooms.Count + 1;
                string roomTag = $"ROOM-{roomNum:00}";

                var peoRoom = new PromptEntityOptions(
                    $"\nSelect Polyline for {roomTag} ({k} of {toAdd}) [or Esc/Enter when finished]: ");
                peoRoom.SetRejectMessage("\nPlease select a closed Polyline for the room.");
                peoRoom.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                PromptEntityResult perRoom = ed.GetEntity(peoRoom);
                if (perRoom.Status != PromptStatus.OK) break;

                List<Point2d> rPts;
                Point3d rCenter;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline rPl = (DbPolyline)tr.GetObject(perRoom.ObjectId, OpenMode.ForRead);
                    if (rPl.NumberOfVertices < 3) continue;
                    rPts = SprinklerPolygonCalculator.ExtractPolygonPoints(rPl);
                    SprinklerPolygonCalculator.GetBounds(rPts, out double x1, out double y1, out double x2, out double y2);
                    rCenter = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0);
                    tr.Commit();
                }

                var doorJig = new StairDoorCircleJig($"{roomTag} Door (الباب المفتوح على الطرقة)", rPts, rCenter);
                if (ed.Drag(doorJig).Status != PromptStatus.OK) break;

                Point3d doorPt = doorJig.DoorPoint;
                var info = new EgressRoomDoorInfo
                {
                    Index = roomNum,
                    Name = roomTag,
                    Poly = rPts,
                    Center = rCenter,
                    HasDoor = true,
                    DoorPoint = doorPt
                };

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var c1 = new Circle(doorPt, Vector3d.ZAxis, 150.0) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 4 };
                    var lbl = new MText
                    {
                        Layer = LifeSafetyCatalog.TagLayer,
                        Location = doorPt + new Vector3d(0, 185.0, 0),
                        TextHeight = 82.0,
                        Attachment = AttachmentPoint.BottomCenter,
                        ColorIndex = 4,
                        Contents = $"D-{roomNum:00}"
                    };
                    space.AppendEntity(c1); tr.AddNewlyCreatedDBObject(c1, true);
                    space.AppendEntity(lbl); tr.AddNewlyCreatedDBObject(lbl, true);
                    info.MarkerIds.Add(c1.ObjectId);
                    info.MarkerIds.Add(lbl.ObjectId);
                    tr.Commit();
                }

                rooms.Add(info);
                ed.WriteMessage($"\n  -> {roomTag} + Door D-{roomNum:00} registered.");
            }
        }

        private void PickCorridorsSequence(Database db, Editor ed, List<EgressCorridorZone> corridors)
        {
            while (true)
            {
                int cNum = corridors.Count + 1;
                string cTag = $"CORR-{cNum:00}";

                var peoCorr = new PromptEntityOptions(
                    $"\nSelect Polyline for Corridor #{cNum} (الطرقة / الممر) [or Esc/Enter when finished]: ");
                peoCorr.SetRejectMessage("\nPlease select a closed Polyline for the corridor.");
                peoCorr.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                PromptEntityResult perCorr = ed.GetEntity(peoCorr);
                if (perCorr.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline cPl = (DbPolyline)tr.GetObject(perCorr.ObjectId, OpenMode.ForRead);
                    if (cPl.NumberOfVertices < 3) continue;
                    var cPts = SprinklerPolygonCalculator.ExtractPolygonPoints(cPl);
                    SprinklerPolygonCalculator.GetBounds(cPts, out double x1, out double y1, out double x2, out double y2);
                    Point3d cCenter = new Point3d((x1 + x2) * 0.5, (y1 + y2) * 0.5, 0.0);

                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var lbl = new MText
                    {
                        Layer = LifeSafetyCatalog.TagLayer,
                        Location = cCenter,
                        TextHeight = 110.0,
                        Attachment = AttachmentPoint.MiddleCenter,
                        ColorIndex = 4,
                        Contents = cTag
                    };
                    space.AppendEntity(lbl);
                    tr.AddNewlyCreatedDBObject(lbl, true);

                    var cz = new EgressCorridorZone
                    {
                        Index = cNum,
                        Name = cTag,
                        Poly = cPts,
                        Center = cCenter
                    };
                    cz.MarkerIds.Add(lbl.ObjectId);
                    corridors.Add(cz);
                    tr.Commit();
                }

                ed.WriteMessage($"\n  -> {cTag} registered.");
            }
        }

        private void PickStairsAndDoorsSequence(Database db, Editor ed, List<EscapeStairInfo> stairs)
        {
            var pio = new PromptIntegerOptions("\nEnter number of escape stairs (عدد سلالم الهروب: 2, 3, 4...): ")
            {
                DefaultValue = stairs.Count > 0 ? stairs.Count : 2,
                UseDefaultValue = true,
                LowerLimit = 1,
                UpperLimit = 12
            };
            PromptIntegerResult pir = ed.GetInteger(pio);
            if (pir.Status != PromptStatus.OK) return;
            int stairCount = pir.Value;

            // مسح العلامات المؤقتة القديمة للسلالم قبل إعادة التحديد
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (var oldSt in stairs)
                {
                    foreach (ObjectId oid in oldSt.DoorMarkerIds)
                    {
                        if (!oid.IsNull && !oid.IsErased)
                            (tr.GetObject(oid, OpenMode.ForWrite) as Entity)?.Erase();
                    }
                }
                tr.Commit();
            }
            stairs.Clear();

            for (int s = 1; s <= stairCount; s++)
            {
                var peoStair = new PromptEntityOptions($"\nSelect Polyline for Escape Stair #{s} of {stairCount}: ");
                peoStair.SetRejectMessage("\nPlease select a Polyline for the stair enclosure.");
                peoStair.AddAllowedClass(typeof(DbPolyline), exactMatch: true);

                PromptEntityResult perStair = ed.GetEntity(peoStair);
                if (perStair.Status != PromptStatus.OK) return;

                List<Point2d> sPts;
                Point3d sCenter;
                string stairTag = $"STAIR-{s:00}";

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DbPolyline sPl = (DbPolyline)tr.GetObject(perStair.ObjectId, OpenMode.ForWrite);
                    sPts = SprinklerPolygonCalculator.ExtractPolygonPoints(sPl);
                    SprinklerPolygonCalculator.GetBounds(sPts, out double sx1, out double sy1, out double sx2, out double sy2);
                    sCenter = new Point3d((sx1 + sx2) * 0.5, (sy1 + sy2) * 0.5, 0.0);

                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    LifeSafetyCatalog.AttachXData(
                        tr, db, sPl, "STAIR", "EXIT_STAIR", stairTag,
                        SprinklerPolygonCalculator.ComputeAreaM2(sPts), s);

                    AddTxt(tr, space, stairTag, sCenter, 130.0, AttachmentPoint.MiddleCenter, 2);
                    tr.Commit();
                }

                var stInfo = new EscapeStairInfo
                {
                    Index = s,
                    Name = stairTag,
                    Poly = sPts,
                    Center = sCenter
                };
                stairs.Add(stInfo);

                // تحديد مكان باب السلم بدائرة ونقرة مباشرة بعد اختيار بولي لاين السلم
                PickSingleStairDoorWithCircle(db, ed, stInfo);
            }
        }

        private bool PickSingleStairDoorWithCircle(Database db, Editor ed, EscapeStairInfo stair)
        {
            var jig = new StairDoorCircleJig(stair);
            PromptResult res = ed.Drag(jig);
            if (res.Status != PromptStatus.OK)
                return false;

            Point3d doorPt = jig.DoorPoint;
            stair.HasDoor = true;
            stair.DoorPoint = doorPt;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId oldId in stair.DoorMarkerIds)
                {
                    if (!oldId.IsNull && !oldId.IsErased)
                        (tr.GetObject(oldId, OpenMode.ForWrite) as Entity)?.Erase();
                }
                stair.DoorMarkerIds.Clear();

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double r = 200.0;

                var c1 = new Circle(doorPt, Vector3d.ZAxis, r) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 3 };
                var c2 = new Circle(doorPt, Vector3d.ZAxis, r * 0.72) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 3 };
                var h = new Line(doorPt - new Vector3d(r * 1.15, 0, 0), doorPt + new Vector3d(r * 1.15, 0, 0)) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 2 };
                var v = new Line(doorPt - new Vector3d(0, r * 1.15, 0), doorPt + new Vector3d(0, r * 1.15, 0)) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 2 };
                var lbl = new MText
                {
                    Layer = LifeSafetyCatalog.TagLayer,
                    Location = doorPt + new Vector3d(0, r + 65.0, 0),
                    TextHeight = 95.0,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = 3,
                    Contents = $"DOOR-{stair.Index:00}"
                };

                Entity[] markerEnts = { c1, c2, h, v, lbl };
                foreach (Entity e in markerEnts)
                {
                    space.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                    stair.DoorMarkerIds.Add(e.ObjectId);
                }

                LifeSafetyCatalog.AttachXData(tr, db, c1, "LS_SYMBOL", "EXIT", $"DOOR-{stair.Name}", 0.0, 0.0);
                tr.Commit();
            }

            return true;
        }

        private void DrawCompleteEgressSolution(
            Database db,
            List<Point2d> floorPoly,
            List<EscapeStairInfo> stairs,
            WorstCaseTravelSolution sol,
            double maxTravelM,
            double maxCommonM,
            double maxDeadEndM,
            bool isSprk,
            bool showAllStairs,
            bool drawCommonAndDeadEnd,
            bool insertSummaryBox)
        {
            var routesToDraw = showAllStairs ? sol.Routes : sol.Routes.Take(1).ToList();
            Point3d originPt = sol.WorstPoint;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                bool hasDistinctCommon = drawCommonAndDeadEnd && sol.MaxCommonPathM > 0.3 && sol.CommonPathPoints.Count >= 2;
                Point3d splitPt = hasDistinctCommon
                    ? sol.CommonPathPoints[sol.CommonPathPoints.Count - 1]
                    : originPt;

                // 1. رمز نقطة البداية البنفسجية (Purple Common Path Origin Circle) أو الخضراء المقسمة
                if (hasDistinctCommon)
                {
                    DrawEgressStartCircle(tr, space, originPt, 200.0, 6, isPurpleOrigin: true);
                    if (splitPt.DistanceTo(originPt) > 250.0)
                        DrawEgressStartCircle(tr, space, splitPt, 185.0, 3, isPurpleOrigin: false);
                }
                else
                {
                    DrawEgressStartCircle(tr, space, originPt, 200.0, 3, isPurpleOrigin: false);
                }

                // 2. رسم المسار المشترك Common Path باللون البنفسجي مع الأسهم وصندوق القياس [CPT= XX.XX M]
                if (drawCommonAndDeadEnd && sol.MaxCommonPathM > 0.2 && sol.CommonPathPoints.Count >= 2)
                {
                    bool cpPass = sol.MaxCommonPathM <= maxCommonM + 0.05;
                    short cpCol = cpPass ? (short)6 : (short)1;
                    string cpLayer = cpPass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                    var cpPl = new DbPolyline(sol.CommonPathPoints.Count);
                    for (int k = 0; k < sol.CommonPathPoints.Count; k++)
                        cpPl.AddVertexAt(k, new Point2d(sol.CommonPathPoints[k].X, sol.CommonPathPoints[k].Y), 0.0, 65.0, 65.0);
                    cpPl.Layer = cpLayer;
                    cpPl.ColorIndex = cpCol;
                    cpPl.Linetype = LifeSafetyCatalog.HiddenTravelLinetype;
                    space.AppendEntity(cpPl);
                    tr.AddNewlyCreatedDBObject(cpPl, true);

                    LifeSafetyCatalog.AttachXData(
                        tr, db, cpPl, "COMMON_PATH", "COMMON PATH",
                        $"CPT ({sol.CommonPathRoomName}): {sol.MaxCommonPathM:0.00}m", sol.MaxCommonPathM, maxCommonM);

                    // اختيار أطول قطعة مستقيمة في المسار المشترك لوضع صندوق [CPT= XX.XX M]
                    int bestSeg = 0;
                    double bestSegLen = -1.0;
                    for (int s = 0; s < sol.CommonPathPoints.Count - 1; s++)
                    {
                        Point3d a = sol.CommonPathPoints[s];
                        Point3d b = sol.CommonPathPoints[s + 1];
                        DrawDirectionalArrowsAlongSegment(tr, space, a, b, cpLayer, cpCol);
                        double d = a.DistanceTo(b);
                        if (d > bestSegLen) { bestSegLen = d; bestSeg = s; }
                    }
                    PlaceBoxedInlineTravelLabel(
                        tr, space, sol.CommonPathPoints[bestSeg], sol.CommonPathPoints[bestSeg + 1],
                        $"C.P:{sol.MaxCommonPathM:0.00} M", 92.0, cpCol);
                }

                // 3. رسم مسارات Travel Distance المتعامدة باللون الأخضر مع أسهم الاتجاه وصناديق القياس [TD1 = XX.XX M]
                for (int idx = 0; idx < routesToDraw.Count; idx++)
                {
                    var rt = routesToDraw[idx];
                    if (rt.PathPoints.Count < 2) continue;

                    bool pass = rt.TotalLengthM <= maxTravelM + 0.05;
                    short greenCol = pass ? (short)116 : (short)1;
                    string layer = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                    // إذا وُجد مسار مشترك بنفسجي، نرسم الذراع الأخضر بدءاً من نقطة التفرع (splitPt) لمنع التراكب البصري مع الاحتفاظ بالطول الكامل TD1/TD2
                    var drawPts = rt.PathPoints;
                    if (hasDistinctCommon && splitPt.DistanceTo(originPt) > 300.0 && rt.PathPoints.Count >= 3)
                    {
                        int splitIdx = -1;
                        for (int k = 0; k < rt.PathPoints.Count; k++)
                        {
                            if (rt.PathPoints[k].DistanceTo(splitPt) < 280.0)
                            {
                                splitIdx = k;
                                break;
                            }
                        }
                        if (splitIdx > 0 && splitIdx < rt.PathPoints.Count - 1)
                            drawPts = rt.PathPoints.Skip(splitIdx).ToList();
                    }

                    var pl = new DbPolyline(drawPts.Count);
                    for (int k = 0; k < drawPts.Count; k++)
                        pl.AddVertexAt(k, new Point2d(drawPts[k].X, drawPts[k].Y), 0.0, 125.0, 125.0);
                    pl.Layer = layer;
                    pl.ColorIndex = greenCol;
                    pl.Linetype = LifeSafetyCatalog.HiddenTravelLinetype;
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);

                    LifeSafetyCatalog.AttachXData(
                        tr, db, pl, "TRAVEL_PATH", idx == 0 ? "PRIMARY" : "SECONDARY",
                        $"{sol.OriginRoomName} -> {rt.StairName}", rt.TotalLengthM, maxTravelM);

                    string tdPrefix = idx == 0 ? "TD1" : $"TD{idx + 1}";
                    int segCount = drawPts.Count - 1;
                    for (int s = 0; s < segCount; s++)
                    {
                        Point3d a = drawPts[s];
                        Point3d b = drawPts[s + 1];
                        double segM = a.DistanceTo(b) / 1000.0;
                        if (segM < 0.05) continue;

                        DrawDirectionalArrowsAlongSegment(tr, space, a, b, layer, greenCol);

                        if (s == segCount - 1)
                        {
                            string boxLbl = $"TD:{rt.TotalLengthM:0.00} M";
                            PlaceBoxedInlineTravelLabel(tr, space, a, b, boxLbl, 95.0, greenCol);
                            DrawEndpointArrow(tr, space, a, b, layer, greenCol);
                        }
                        else if (segM >= 2.2)
                        {
                            string legLbl = $"TD:{segM:0.00} M";
                            PlaceBoxedInlineTravelLabel(tr, space, a, b, legLbl, 88.0, greenCol);
                        }
                    }
                }

                // 4. رسم أطول ممر مغلق Dead-End Corridor إن وجد
                if (drawCommonAndDeadEnd && sol.MaxDeadEndM > 0.2 && sol.DeadEndPoints.Count >= 2)
                {
                    bool dePass = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                    short deCol = dePass ? (short)6 : (short)1;
                    var dePl = new DbPolyline(sol.DeadEndPoints.Count);
                    for (int k = 0; k < sol.DeadEndPoints.Count; k++)
                        dePl.AddVertexAt(k, new Point2d(sol.DeadEndPoints[k].X, sol.DeadEndPoints[k].Y), 0.0, 36.0, 36.0);
                    dePl.Layer = dePass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;
                    dePl.ColorIndex = deCol;
                    space.AppendEntity(dePl);
                    tr.AddNewlyCreatedDBObject(dePl, true);

                    LifeSafetyCatalog.AttachXData(
                        tr, db, dePl, "DEAD_END", "DEAD-END",
                        $"DE: {sol.MaxDeadEndM:0.00}m", sol.MaxDeadEndM, maxDeadEndM);

                    PlaceBoxedInlineTravelLabel(
                        tr, space, sol.DeadEndPoints[0], sol.DeadEndPoints[sol.DeadEndPoints.Count - 1],
                        $"DE= {sol.MaxDeadEndM:0.00} M", 85.0, deCol);
                }

                tr.Commit();
            }

            if (insertSummaryBox)
            {
                SprinklerPolygonCalculator.GetBounds(floorPoly, out double minX, out double minY, out double maxX, out double maxY);
                InsertComprehensiveEgressTable(db, new Point3d(maxX + 600.0, maxY, 0.0), sol, maxTravelM, maxCommonM, maxDeadEndM, isSprk, stairs.Count);
            }
        }

        public static void DrawEgressStartCircle(
            Transaction tr, BlockTableRecord space, Point3d pt, double radius, short color, bool isPurpleOrigin)
        {
            string lyr = LifeSafetyCatalog.SymbolLayer;
            var outer = new Circle(pt, Vector3d.ZAxis, radius) { Layer = lyr, ColorIndex = color };
            space.AppendEntity(outer); tr.AddNewlyCreatedDBObject(outer, true);

            if (isPurpleOrigin)
            {
                // دائرة بنفسجية بنقطة داخلية لبداية المسار المشترك CPT كما في مخطط السلامة
                var inner = new Circle(pt, Vector3d.ZAxis, radius * 0.35) { Layer = lyr, ColorIndex = color };
                space.AppendEntity(inner); tr.AddNewlyCreatedDBObject(inner, true);
            }
            else
            {
                // دائرة خضراء بخط رأسي قاسم لنقطة بداية/تفرع مسارات الهروب TD1/TD2
                var bisector = new Line(
                    new Point3d(pt.X, pt.Y - radius, 0.0),
                    new Point3d(pt.X, pt.Y + radius, 0.0)) { Layer = lyr, ColorIndex = color };
                space.AppendEntity(bisector); tr.AddNewlyCreatedDBObject(bisector, true);
            }
        }

        private void InsertComprehensiveEgressTable(
            Database db, Point3d topLeft, WorstCaseTravelSolution sol,
            double maxTravelM, double maxCommonM, double maxDeadEndM, bool isSprk, int stairCount)
        {
            double w1 = 3000.0, w2 = 4600.0, totalW = w1 + w2;
            double titleH = 540.0, rowH = 390.0;

            var rows = new List<(string K, string V, short Col)>();
            rows.Add(("Building Sprinkler Status", isSprk ? "Fully Sprinklered (SBC 201 / NFPA 101)" : "Non-Sprinklered", 7));
            rows.Add(("Critical Worst-Case Origin", $"{sol.OriginRoomName}  (X={sol.WorstPoint.X / 1000.0:0.0}m, Y={sol.WorstPoint.Y / 1000.0:0.0}m)", 2));

            for (int i = 0; i < sol.Routes.Count; i++)
            {
                var rt = sol.Routes[i];
                bool ok = rt.TotalLengthM <= maxTravelM + 0.05;
                string rank = i == 0 ? "1st Nearest Exit" : $"Alt Exit #{i + 1}";
                rows.Add((
                    $"{rank} ({rt.StairName})",
                    $"X={rt.TotalDxM:0.00}m + Y={rt.TotalDyM:0.00}m = {rt.TotalLengthM:0.00} m  (Limit {maxTravelM:0}m) [{(ok ? "PASS" : "FAIL")}]",
                    ok ? (i == 0 ? (short)3 : (short)30) : (short)1));
            }

            if (sol.MaxCommonPathM > 0.05)
            {
                bool cpOk = sol.MaxCommonPathM <= maxCommonM + 0.05;
                rows.Add((
                    $"Max Common Path ({sol.CommonPathRoomName})",
                    $"{sol.MaxCommonPathM:0.00} m  vs  Max Limit {maxCommonM:0} m  [{(cpOk ? "PASS" : "FAIL")}]",
                    cpOk ? (short)4 : (short)1));
            }

            if (sol.MaxDeadEndM > 0.05)
            {
                bool deOk = sol.MaxDeadEndM <= maxDeadEndM + 0.05;
                rows.Add((
                    "Max Dead-End Corridor",
                    $"{sol.MaxDeadEndM:0.00} m  vs  Max Limit {maxDeadEndM:0} m  [{(deOk ? "PASS" : "FAIL")}]",
                    deOk ? (short)6 : (short)1));
            }

            if (stairCount >= 2 && sol.FloorDiagonalM > 0.5)
            {
                double reqSep = isSprk ? (sol.FloorDiagonalM / 3.0) : (sol.FloorDiagonalM / 2.0);
                bool sepOk = sol.MinStairDoorSeparationM >= reqSep - 0.05;
                rows.Add((
                    $"Exit Separation ({(isSprk ? "1/3" : "1/2")} Diag)",
                    $"Actual = {sol.MinStairDoorSeparationM:0.00} m  vs  Min Req = {reqSep:0.00} m  [{(sepOk ? "PASS" : "CHECK")}]",
                    sepOk ? (short)3 : (short)1));
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                double x0 = topLeft.X;
                double yCur = topLeft.Y;

                AddBox(tr, space, x0, yCur - titleH, x0 + totalW, yCur, 16.0, 2);
                AddTxt(tr, space, "ARCHITECTURAL EGRESS, TRAVEL, COMMON PATH & DEAD-END SUMMARY", new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), 155.0, AttachmentPoint.MiddleCenter, 2);
                yCur -= titleH;

                foreach (var r in rows)
                {
                    double yBot = yCur - rowH;
                    double yMid = yCur - rowH * 0.5;
                    AddLn(tr, space, x0, yBot, x0 + totalW, yBot, 8);
                    AddLn(tr, space, x0 + w1, yCur, x0 + w1, yBot, 8);
                    AddTxt(tr, space, r.K, new Point3d(x0 + 110.0, yMid, 0), 105.0, AttachmentPoint.MiddleLeft, 7);
                    AddTxt(tr, space, r.V, new Point3d(x0 + w1 + 110.0, yMid, 0), 105.0, AttachmentPoint.MiddleLeft, r.Col);
                    yCur = yBot;
                }

                AddBox(tr, space, x0, yCur, x0 + totalW, topLeft.Y, 18.0, 7);
                tr.Commit();
            }
        }

        // ---------------------------------------------------------------------
        // Command 5: حساب Common Path & Dead-End Corridor (LS_COMMON_PATH)
        // ---------------------------------------------------------------------
        [CommandMethod("LS_COMMON_PATH")]
        public void MeasureCommonPathOrDeadEnd()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            bool isDeadEnd = false;
            double maxLimitM = 30.0;
            Point3d p0;

            while (true)
            {
                string modeLabel = isDeadEnd ? $"Dead-End Corridor (Limit {maxLimitM:0}m)" : $"Common Path of Travel (Limit {maxLimitM:0}m)";
                var ppo = new PromptPointOptions($"\nPick start point for {modeLabel} or ");
                ppo.Keywords.Add("Common");
                ppo.Keywords.Add("DeadEnd");
                ppo.Keywords.Add("Limit");

                PromptPointResult pr = ed.GetPoint(ppo);
                if (pr.Status == PromptStatus.Keyword)
                {
                    if (pr.StringResult == "Common") { isDeadEnd = false; maxLimitM = 30.0; }
                    else if (pr.StringResult == "DeadEnd") { isDeadEnd = true; maxLimitM = 15.0; }
                    else if (pr.StringResult == "Limit")
                        maxLimitM = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Max Allowable Length (m)", maxLimitM, true);
                    continue;
                }
                if (pr.Status != PromptStatus.OK) return;
                p0 = new Point3d(pr.Value.X, pr.Value.Y, 0.0);
                break;
            }

            var pts = new List<Point2d> { new Point2d(p0.X, p0.Y) };
            Point3d last = p0;

            while (true)
            {
                var ppoNext = new PromptPointOptions("\nPick next path point (or Enter to finish): ")
                {
                    BasePoint = last,
                    UseBasePoint = true,
                    AllowNone = true
                };
                PromptPointResult prNext = ed.GetPoint(ppoNext);
                if (prNext.Status != PromptStatus.OK) break;

                pts.Add(new Point2d(prNext.Value.X, prNext.Value.Y));
                last = new Point3d(prNext.Value.X, prNext.Value.Y, 0.0);
            }

            if (pts.Count < 2) return;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var pl = new DbPolyline(pts.Count);
                double totalMm = 0.0;
                for (int i = 0; i < pts.Count; i++)
                {
                    pl.AddVertexAt(i, pts[i], 0.0, 32.0, 32.0);
                    if (i > 0) totalMm += pts[i - 1].GetDistanceTo(pts[i]);
                }

                double totalM = totalMm / 1000.0;
                bool pass = totalM <= maxLimitM + 0.05;
                short color = !pass ? (short)1 : isDeadEnd ? (short)6 : (short)4;
                string layer = pass ? LifeSafetyCatalog.TravelPassLayer : LifeSafetyCatalog.TravelFailLayer;

                pl.Layer = layer;
                pl.ColorIndex = color;
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);

                string prefix = isDeadEnd ? $"DE-{_commonPathCounter:00}" : $"CP-{_commonPathCounter:00}";
                string title = isDeadEnd ? "DEAD-END" : "COMMON PATH";
                _commonPathCounter++;

                LifeSafetyCatalog.AttachXData(
                    tr, db, pl, isDeadEnd ? "DEAD_END" : "COMMON_PATH", title,
                    $"{prefix}: {totalM:0.00}m", totalM, maxLimitM);

                Point3d a = new Point3d(pts[0].X, pts[0].Y, 0.0);
                Point3d b = new Point3d(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, 0.0);
                string status = pass ? $"OK <= {maxLimitM:0}m" : $"EXCEEDS {maxLimitM:0}m!";
                PlaceLabelAlongSegment(tr, space, a, b, $"{prefix} ({title}): {totalM:0.00} m [{status}]", 110.0, color, false);
                DrawEndpointArrow(tr, space, new Point3d(pts[pts.Count - 2].X, pts[pts.Count - 2].Y, 0.0), b, layer, color);

                tr.Commit();
            }
        }

        // ---------------------------------------------------------------------
        // Command 6: رموز الهروب والسلامة (LS_EGRESS_SYMBOL: EXIT / EM / FE / AOR / DISCH)
        // ---------------------------------------------------------------------
        [CommandMethod("LS_EGRESS_SYMBOL")]
        public void InsertLifeSafetySymbol()
        {

            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            LifeSafetyCatalog.EnsureLayersExist(db);

            while (true)
            {
                var jig = new FreeBlockPlacementJig(
                    () => BuildSymbolLocal(_symType, isPreview: true),
                    $"\nPlace Life Safety Symbol [{_symType} | Rot {_symRot:0}°] or ",
                    _symRot, "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _symType = (LifeSafetySymbolType)(((int)_symType + 1) % 5);
                    else if (res.StringResult == "Rotate")
                        _symRot = (_symRot + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(
                        tr, db, $"LS_SYM_{_symType}",
                        () => BuildSymbolLocal(_symType, isPreview: false));

                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var blkRef = new BlockReference(jig.InsertPoint, blkDefId)
                    {
                        Rotation = _symRot * Math.PI / 180.0,
                        Layer = LifeSafetyCatalog.SymbolLayer
                    };
                    space.AppendEntity(blkRef);
                    tr.AddNewlyCreatedDBObject(blkRef, true);

                    LifeSafetyCatalog.AttachXData(
                        tr, db, blkRef, "LS_SYMBOL", _symType.ToString(), _symType.ToString(), 0.0, 0.0);

                    tr.Commit();
                }
            }
        }

        public static List<Entity> BuildSymbolLocal(LifeSafetySymbolType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short grn = 116;
            short red = 1;
            short cyan = 5;

            if (type == LifeSafetySymbolType.EXIT)
            {
                // لوحة EXIT خضراء بإطار مزدوج مطابقة لمخطط السلامة المعتمد
                AddLocalRect(ents, -220, -95, 220, 95, 16.0, isPreview, grn);
                AddLocalRect(ents, -195, -72, 195, 72, 6.0, isPreview, grn);
                if (!isPreview)
                    ents.Add(new MText { Layer = "0", Location = new Point3d(0, 0, 0), TextHeight = 95.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = grn, Contents = "EXIT" });
            }
            else if (type == LifeSafetySymbolType.EM)
            {
                // كشاف إنارة طوارئ (Twin-Spot Emergency Light)
                AddLocalRect(ents, -150, -65, 150, 65, 12.0, isPreview, grn);
                ents.Add(MakeLocalCircle(-85, 95, 38.0, isPreview, grn));
                ents.Add(MakeLocalCircle(85, 95, 38.0, isPreview, grn));
                if (!isPreview)
                    ents.Add(new MText { Layer = "0", Location = new Point3d(0, 0, 0), TextHeight = 65.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = grn, Contents = "EM" });
            }
            else if (type == LifeSafetySymbolType.FE)
            {
                // طفاية حريق يدوية (Fire Extinguisher)
                ents.Add(MakeLocalCircle(0, 0, 120.0, isPreview, red));
                ents.Add(MakeLocalThickLine(-85, -85, 85, 85, 14.0, isPreview, red));
                ents.Add(MakeLocalThickLine(-85, 85, 85, -85, 14.0, isPreview, red));
                if (!isPreview)
                    ents.Add(new MText { Layer = "0", Location = new Point3d(0, -165, 0), TextHeight = 75.0, Attachment = AttachmentPoint.TopCenter, ColorIndex = red, Contents = "FE-1" });
            }
            else if (type == LifeSafetySymbolType.AOR)
            {
                // منطقة تجمع ذوي الإعاقة (Area of Refuge)
                AddLocalRect(ents, -160, -160, 160, 160, 14.0, isPreview, cyan);
                ents.Add(MakeLocalCircle(0, 0, 105.0, isPreview, cyan));
                if (!isPreview)
                    ents.Add(new MText { Layer = "0", Location = new Point3d(0, 0, 0), TextHeight = 72.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = cyan, Contents = "AOR" });
            }
            else
            {
                // سهم الخروج النهائي إلى الشارع (Final Exit Discharge)
                FireAlarmGeometryBuilder.AddArrow(ents, -320, 0, 320, 0, 110.0, isPreview, grn);
                ents.Add(MakeLocalThickLine(320, -160, 320, 160, 16.0, isPreview, grn));
                if (!isPreview)
                    ents.Add(new MText { Layer = "0", Location = new Point3d(-40, 95, 0), TextHeight = 85.0, Attachment = AttachmentPoint.BottomCenter, ColorIndex = grn, Contents = "EXIT DISCHARGE" });
            }

            return ents;
        }

        // =====================================================================
        // دوال مساعدة للرسم والحساب الهندسي
        // =====================================================================
        private static Point3d FindNearestPointOnPolygon(Point3d p, List<Point2d> poly)
        {
            Point2d p2 = new Point2d(p.X, p.Y);
            Point2d best = poly[0];
            double bestDist = double.MaxValue;

            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = poly[i];
                Point2d b = poly[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double t = lenSq < 1e-9 ? 0.0 : Math.Max(0.0, Math.Min(1.0, ((p2.X - a.X) * dx + (p2.Y - a.Y) * dy) / lenSq));
                Point2d cand = new Point2d(a.X + t * dx, a.Y + t * dy);
                double d = p2.GetDistanceTo(cand);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = cand;
                }
            }

            return new Point3d(best.X, best.Y, 0.0);
        }


        public static void DrawDirectionalArrowsAlongSegment(
            Transaction tr, BlockTableRecord space, Point3d a, Point3d b, string layer, short color)
        {
            double len = a.DistanceTo(b);
            if (len < 700.0) return;
            Vector3d dir = (b - a).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double step = 2500.0;
            double hs = 220.0;
            // مطابق لـ New Arrow في مخطط MODON المعتمد (سهم ممتلئ Solid باللون الأخضر 84 أو الماجنتا 6)
            short arrowCol = (color == 116 || color == 3) ? (short)84 : color;

            for (double d = Math.Min(1200.0, len * 0.38); d < len - 450.0; d += step)
            {
                Point3d tip = a + dir * d;
                Point3d basePt = tip - dir * hs;
                Point3d w1 = basePt + perp * (hs * 0.46);
                Point3d w2 = basePt - perp * (hs * 0.46);
                var solid = new Solid(tip, w1, w2, w2)
                {
                    Layer = layer,
                    ColorIndex = arrowCol
                };
                space.AppendEntity(solid);
                tr.AddNewlyCreatedDBObject(solid, true);
            }
        }

        public static void PlaceBoxedInlineTravelLabel(
            Transaction tr, BlockTableRecord space, Point3d a, Point3d b, string text, double height, short color)
        {
            double len = a.DistanceTo(b);
            if (len < 400.0) return;
            Vector3d dir = (b - a).GetNormal();
            Point3d mid = a + ((b - a) * 0.5);

            double ang = Math.Atan2(dir.Y, dir.X);
            if (ang > Math.PI / 2.0 || ang <= -Math.PI / 2.0)
                ang += Math.PI;

            double boxW = Math.Max(760.0, text.Length * height * 0.68 + 140.0);
            double boxH = height * 1.85;
            double hw = boxW * 0.5;
            double hh = boxH * 0.5;
            double c = Math.Cos(ang), s = Math.Sin(ang);

            Point2d RotOff(double lx, double ly) =>
                new Point2d(mid.X + lx * c - ly * s, mid.Y + lx * s + ly * c);

            var frame = new DbPolyline(4);
            frame.AddVertexAt(0, RotOff(-hw, -hh), 0.0, 14.0, 14.0);
            frame.AddVertexAt(1, RotOff(hw, -hh), 0.0, 14.0, 14.0);
            frame.AddVertexAt(2, RotOff(hw, hh), 0.0, 14.0, 14.0);
            frame.AddVertexAt(3, RotOff(-hw, hh), 0.0, 14.0, 14.0);
            frame.Closed = true;
            frame.Layer = LifeSafetyCatalog.TagLayer;
            frame.ColorIndex = color;
            space.AppendEntity(frame);
            tr.AddNewlyCreatedDBObject(frame, true);

            var mt = new MText
            {
                Layer = LifeSafetyCatalog.TagLayer,
                Location = mid,
                Rotation = ang,
                TextHeight = height,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = color,
                Contents = text
            };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }

        public static void DrawExitWithDischargeMarker(
            Transaction tr, Database db, BlockTableRecord space,
            Point3d doorPt, Vector3d outwardDir, ObjectId exitDefId, string tagLabel)
        {
            double rot = outwardDir.Length > 0.1 ? Math.Atan2(outwardDir.Y, outwardDir.X) : 0.0;
            var bRef = new BlockReference(doorPt, exitDefId)
            {
                Layer = LifeSafetyCatalog.SymbolLayer,
                Rotation = rot
            };
            space.AppendEntity(bRef); tr.AddNewlyCreatedDBObject(bRef, true);
            LifeSafetyCatalog.AttachXData(tr, db, bRef, "LS_SYMBOL", "EXIT", tagLabel, 0.0, 0.0);

            Vector3d outN = outwardDir.Length > 0.1 ? outwardDir.GetNormal() : Vector3d.YAxis;
            Point3d pPos = doorPt + outN * 340.0;
            var pCir = new Circle(pPos, Vector3d.ZAxis, 145.0) { Layer = LifeSafetyCatalog.SymbolLayer, ColorIndex = 1 };
            var pTxt = new MText
            {
                Layer = LifeSafetyCatalog.TagLayer,
                Location = pPos,
                TextHeight = 115.0,
                Attachment = AttachmentPoint.MiddleCenter,
                ColorIndex = 1,
                Contents = "P"
            };
            space.AppendEntity(pCir); tr.AddNewlyCreatedDBObject(pCir, true);
            space.AppendEntity(pTxt); tr.AddNewlyCreatedDBObject(pTxt, true);
        }

        private static void PlaceLabelAlongSegment(
            Transaction tr, BlockTableRecord space, Point3d a, Point3d b, string text, double height, short color, bool flipSide)
        {
            double len = a.DistanceTo(b);
            if (len < 50.0) return;

            Vector3d dir = (b - a).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            Point3d mid = a + ((b - a) * 0.5);

            double ang = Math.Atan2(dir.Y, dir.X);
            if (ang > Math.PI / 2.0 || ang <= -Math.PI / 2.0)
            {
                ang += Math.PI;
                perp = -perp;
            }
            if (flipSide) perp = -perp;

            var mt = new MText
            {
                Layer = LifeSafetyCatalog.TagLayer,
                Location = mid + perp * 115.0,
                Rotation = ang,
                TextHeight = height,
                Attachment = flipSide ? AttachmentPoint.TopCenter : AttachmentPoint.BottomCenter,
                ColorIndex = color,
                Contents = text
            };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }

        private static void DrawEndpointArrow(Transaction tr, BlockTableRecord space, Point3d fromPt, Point3d toPt, string layer, short color)
        {
            if (fromPt.DistanceTo(toPt) < 120.0) return;
            Vector3d dir = (toPt - fromPt).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double hs = 140.0;
            Point3d basePt = toPt - dir * hs;

            var l1 = new Line(toPt, basePt + perp * (hs * 0.45)) { Layer = layer, ColorIndex = color };
            var l2 = new Line(toPt, basePt - perp * (hs * 0.45)) { Layer = layer, ColorIndex = color };
            space.AppendEntity(l1);
            tr.AddNewlyCreatedDBObject(l1, true);
            space.AppendEntity(l2);
            tr.AddNewlyCreatedDBObject(l2, true);
        }

        private static void AddBox(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short color)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = LifeSafetyCatalog.TagLayer;
            pl.ColorIndex = color;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddLn(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { Layer = LifeSafetyCatalog.TagLayer, ColorIndex = color };
            space.AppendEntity(l);
            tr.AddNewlyCreatedDBObject(l, true);
        }

        private static void AddTxt(Transaction tr, BlockTableRecord space, string text, Point3d loc, double height, AttachmentPoint attach, short color)
        {
            var mt = new MText
            {
                Layer = LifeSafetyCatalog.TagLayer,
                Location = loc,
                TextHeight = height,
                Attachment = attach,
                ColorIndex = color,
                Contents = text
            };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }

        private static void AddLocalRect(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            if (isPreview) pl.ColorIndex = color;
            else { pl.Layer = "0"; pl.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256); }
            ents.Add(pl);
        }

        private static DbPolyline MakeLocalThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0, thick, thick);
            if (isPreview) pl.ColorIndex = color;
            else { pl.Layer = "0"; pl.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256); }
            return pl;
        }

        private static Circle MakeLocalCircle(double cx, double cy, double r, bool isPreview, short color)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            if (isPreview) c.ColorIndex = color;
            else { c.Layer = "0"; c.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256); }
            return c;
        }
    }
}
