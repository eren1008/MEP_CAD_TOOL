// =============================================================================
//  HvacLoadCalculator.cs — حاسبة الأحمال الهوائية (CFM Calculation per Room)
//  تحسب كمية الهواء المطلوبة لكل غرفة بناءً على SBC 501 / ASHRAE
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin.DesignMode.HVAC
{
    /// <summary>
    /// نوع الخدمة في الغرفة
    /// </summary>
    public enum RoomServiceType
    {
        SupplyOnly = 0,
        ReturnOnly = 1,
        SupplyAndReturn = 2,
        ExhaustOnly = 3,
        SupplyAndExhaust = 4,
        Conditioned = 5
    }

    /// <summary>
    /// بيانات حمل هوائي لغرفة
    /// </summary>
    public class RoomAirLoad
    {
        public string RoomId { get; set; }
        public string RoomName { get; set; }
        public string RoomType { get; set; }
        public double AreaSqm { get; set; }
        public double VolumeCbm { get; set; }
        public double CeilingHeightM { get; set; }
        public int OccupantCount { get; set; }
        public RoomServiceType ServiceType { get; set; }

        // Load calculations
        public double SupplyCfm { get; set; }
        public double ReturnCfm { get; set; }
        public double ExhaustCfm { get; set; }
        public double TotalCfm => SupplyCfm + ExhaustCfm;
        public double AirChangesPerHour { get; set; }
        public double SupplyCfmPerSqm { get; set; }
        public double RequiredDiffusers { get; set; }

        // Diffuser sizing
        public double DiffuserSizeMm { get; set; } = 600;
        public string DiffuserType { get; set; } = "SCD";

        public bool IsCalculated { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>
    /// خيارات حساب الحمولة الهوائية
    /// </summary>
    public class HvacLoadOptions
    {
        public double DefaultSupplyCfmPerSqm { get; set; } = 3.5;      // CFM/m² — Office
        public double DefaultReturnRatio { get; set; } = 0.85;          // 85% return
        public double MinAirChangesPerHour { get; set; } = 4.0;
        public double MaxAirChangesPerHour { get; set; } = 12.0;
        public double OccupantCfmPerPerson { get; set; } = 20.0;        // 20 CFM/person
        public double ToiletExhaustCfmPerM2 { get; set; } = 25.0;      // 25 CFM/m²
        public double CeilingHeightDefaultM { get; set; } = 3.0;
        public string Standard { get; set; } = "ASHRAE";               // ASHRAE / SBC501
    }

    /// <summary>
    /// نتيجة حساب الحمولة
    /// </summary>
    public class HvacLoadResult
    {
        public List<RoomAirLoad> Rooms { get; } = new List<RoomAirLoad>();
        public double TotalSupplyCfm { get; set; }
        public double TotalReturnCfm { get; set; }
        public double TotalExhaustCfm { get; set; }
        public double TotalSystemCfm => TotalSupplyCfm + TotalExhaustCfm;
        public int TotalDiffusers { get; set; }
        public int TotalRooms => Rooms.Count;
        public bool IsCalculated { get; set; }
        public string StatusMessage { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class HvacLoadCalculator
    {
        private static readonly Dictionary<string, double> _cfmPerSqmByType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            // CFM per m² حسب نوع الغرفة (ASHRAE / SBC 501)
            { "Office", 3.5 },
            { "Meeting", 4.5 },
            { "Conference", 5.0 },
            { "Corridor", 1.5 },
            { "Lobby", 3.0 },
            { "Reception", 3.5 },
            { "WC", 25.0 },       // Exhaust
            { "Toilet", 25.0 },
            { "Bathroom", 25.0 },
            { "Server", 8.0 },
            { "MEP", 5.0 },
            { "Electrical", 5.0 },
            { "Stairwell", 1.0 },
            { "Elevator", 2.0 },
            { "Parking", 2.5 },
            { "Storage", 1.5 },
            { "Lab", 6.0 },
            { "Medical", 6.0 },
            { "Theater", 8.0 },
            { "Gym", 5.0 }
        };

        /// <summary>
        /// حساب الحمولة الهوائية لقائمة غرف
        /// </summary>
        public static HvacLoadResult CalculateLoads(
            List<ExtractedRoom> rooms,
            HvacLoadOptions options = null)
        {
            options = options ?? new HvacLoadOptions();
            var result = new HvacLoadResult { IsCalculated = false };

            try
            {
                foreach (var room in rooms)
                {
                    var load = CalculateSingleRoom(room, options);
                    result.Rooms.Add(load);
                }

                result.TotalSupplyCfm = result.Rooms.Sum(r => r.SupplyCfm);
                result.TotalReturnCfm = result.Rooms.Sum(r => r.ReturnCfm);
                result.TotalExhaustCfm = result.Rooms.Sum(r => r.ExhaustCfm);
                result.TotalDiffusers = result.Rooms.Sum(r => (int)Math.Ceiling(r.RequiredDiffusers));
                result.IsCalculated = true;
                result.StatusMessage = $"تم حساب {result.TotalRooms} غرفة | إجمالي الهواء: {result.TotalSystemCfm:0.0} CFM ({result.TotalSupplyCfm:0.0} تهوية + {result.TotalExhaustCfm:0.0} سحب)";
            }
            catch (Exception ex)
            {
                result.StatusMessage = $"خطأ: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// حساب حمولة غرفة واحدة
        /// </summary>
        private static RoomAirLoad CalculateSingleRoom(ExtractedRoom room, HvacLoadOptions options)
        {
            var load = new RoomAirLoad
            {
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                RoomType = room.RoomType ?? "Office",
                AreaSqm = room.AreaSqm,
                CeilingHeightM = options.CeilingHeightDefaultM,
                VolumeCbm = room.AreaSqm * options.CeilingHeightDefaultM,
                OccupantCount = UnitConverter.CalculateOccupantLoad(room.AreaSqm, room.RoomType ?? "Business"),
                IsCalculated = true
            };

            // تحديد نوع الخدمة
            bool isExhaustRoom = load.RoomType.Contains("WC") || load.RoomType.Contains("Toilet") ||
                                  load.RoomType.Contains("Bathroom") || load.RoomType.Contains("Kitchen") ||
                                  load.RoomType.Contains("Lab");

            if (isExhaustRoom)
            {
                load.ServiceType = RoomServiceType.ExhaustOnly;
                load.ExhaustCfm = load.AreaSqm * options.ToiletExhaustCfmPerM2;
                load.SupplyCfm = load.ExhaustCfm * 0.9; // Makeup air 90%
                load.ReturnCfm = 0;
            }
            else
            {
                load.ServiceType = RoomServiceType.SupplyAndReturn;

                // CFM من المنطقة المشبعة
                double cfmPerSqm = _cfmPerSqmByType.TryGetValue(load.RoomType, out double val) ? val : options.DefaultSupplyCfmPerSqm;
                load.SupplyCfmPerSqm = cfmPerSqm;
                load.SupplyCfm = load.AreaSqm * cfmPerSqm;

                // إضافة CFM للشغل (ASHRAE 62.1)
                load.SupplyCfm += load.OccupantCount * options.OccupantCfmPerPerson;

                // Air Changes Per Hour
                double volumeCfm = load.VolumeCbm * 35.315; // m³ → ft³
                load.AirChangesPerHour = (load.SupplyCfm / volumeCfm) * 60.0;
                load.AirChangesPerHour = Math.Max(options.MinAirChangesPerHour,
                    Math.Min(options.MaxAirChangesPerHour, load.AirChangesPerHour));

                // Return air
                load.ReturnCfm = load.SupplyCfm * options.DefaultReturnRatio;
            }

            // Diffuser sizing (SCD standard)
            double totalDiffuserCfm = load.SupplyCfm + load.ExhaustCfm;
            double cfmPerDiffuser = 250; // 250 CFM per SCD 600×600
            load.RequiredDiffusers = Math.Max(1, totalDiffuserCfm / cfmPerDiffuser);
            load.DiffuserSizeMm = 600;

            // Diffuser type based on room
            if (load.RoomType.Contains("Corridor") || load.RoomType.Contains("Stair"))
                load.DiffuserType = "RCD"; // Return only
            else if (isExhaustRoom)
                load.DiffuserType = "ECD"; // Exhaust
            else if (load.RoomType.Contains("Side") || load.RoomType.Contains("Perimeter"))
                load.DiffuserType = "SAG"; // Sidewall
            else
                load.DiffuserType = "SCD"; // Supply Ceiling

            return load;
        }

        /// <summary>
        /// حساب حجم الصاج المطلوب (مبسط)
        /// </summary>
        public static double CalculateDuctSizeForCfm(double cfm, double velocityMs = 7.5)
        {
            // Q = V × A → A = Q / V
            // CFM → m³/s: 1 CFM = 0.0004719 m³/s
            double qM3s = cfm * 0.0004719;
            double areaM2 = qM3s / velocityMs;
            double widthM = Math.Sqrt(areaM2 / 0.6); // aspect ratio 0.6 (H = 0.6W)
            double widthMm = widthM * 1000.0;

            // تقريب إلى مقاس قياسي
            double[] stdSizes = { 200, 250, 300, 350, 400, 450, 500, 550, 600, 700, 800, 900, 1000, 1200 };
            return stdSizes.FirstOrDefault(s => s >= widthMm);
        }
    }
}
