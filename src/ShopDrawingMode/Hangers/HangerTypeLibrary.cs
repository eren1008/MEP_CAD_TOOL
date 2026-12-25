// =============================================================================
//  HangerTypeLibrary.cs — مكتبة أنواع الحمّالات القياسية
//  يحدد الأبعاد والوزن لكل نوع حمال
// =============================================================================
using System.Collections.Generic;
using System.Linq;

namespace HvacDuctPlugin.ShopDrawingMode.Hangers
{
    /// <summary>
    /// مواصفات حمال قياسي
    /// </summary>
    public class HangerSpec
    {
        public HangerType Type { get; set; }
        public string Description { get; set; }
        public double MinPipeDiameterMm { get; set; }
        public double MaxPipeDiameterMm { get; set; }
        public double RodSizeMm { get; set; }
        public double WidthMm { get; set; }
        public double WeightKg { get; set; }
        public string Finish { get; set; } = "Galvanized";
        public string Standard { get; set; } = "SMACNA / NFPA 13";
    }

    public static class HangerTypeLibrary
    {
        private static readonly Dictionary<HangerType, HangerSpec> _specs = new Dictionary<HangerType, HangerSpec>
        {
            [HangerType.Trapeze] = new HangerSpec
            {
                Type = HangerType.Trapeze,
                Description = "Trapeze Hanger",
                MinPipeDiameterMm = 20,
                MaxPipeDiameterMm = 300,
                RodSizeMm = 10,
                WidthMm = 150,
                WeightKg = 1.2,
                Standard = "SMACNA"
            },
            [HangerType.ClevisHanger] = new HangerSpec
            {
                Type = HangerType.ClevisHanger,
                Description = "Clevis Hanger",
                MinPipeDiameterMm = 15,
                MaxPipeDiameterMm = 200,
                RodSizeMm = 10,
                WidthMm = 80,
                WeightKg = 0.5,
                Standard = "MSS SP-58"
            },
            [HangerType.AdjustableCleat] = new HangerSpec
            {
                Type = HangerType.AdjustableCleat,
                Description = "Adjustable Cleat",
                MinPipeDiameterMm = 25,
                MaxPipeDiameterMm = 150,
                RodSizeMm = 8,
                WidthMm = 60,
                WeightKg = 0.3,
                Standard = "SMACNA"
            },
            [HangerType.EyeRod] = new HangerSpec
            {
                Type = HangerType.EyeRod,
                Description = "Eye Rod",
                MinPipeDiameterMm = 15,
                MaxPipeDiameterMm = 100,
                RodSizeMm = 8,
                WidthMm = 40,
                WeightKg = 0.2,
                Standard = "SMACNA"
            },
            [HangerType.Strap] = new HangerSpec
            {
                Type = HangerType.Strap,
                Description = "Strap Hanger",
                MinPipeDiameterMm = 15,
                MaxPipeDiameterMm = 150,
                RodSizeMm = 8,
                WidthMm = 20,
                WeightKg = 0.15,
                Standard = "SMACNA"
            },
            [HangerType.Maxi] = new HangerSpec
            {
                Type = HangerType.Maxi,
                Description = "Maxi Clamp",
                MinPipeDiameterMm = 50,
                MaxPipeDiameterMm = 300,
                RodSizeMm = 12,
                WidthMm = 100,
                WeightKg = 0.8,
                Standard = "NFPA 13"
            },
            [HangerType.WallBracket] = new HangerSpec
            {
                Type = HangerType.WallBracket,
                Description = "Wall Bracket",
                MinPipeDiameterMm = 20,
                MaxPipeDiameterMm = 200,
                RodSizeMm = 10,
                WidthMm = 120,
                WeightKg = 0.6,
                Standard = "SMACNA"
            }
        };

        /// <summary>
        /// الحصول على مواصفات حمال
        /// </summary>
        public static HangerSpec GetSpec(HangerType type)
        {
            return _specs.TryGetValue(type, out var spec) ? spec : null;
        }

        /// <summary>
        /// الحصول على الحمال المناسب لقطر الماسورة
        /// </summary>
        public static HangerSpec GetBestHangerForDiameter(double diameterMm)
        {
            foreach (var spec in _specs.Values.OrderBy(s => s.WeightKg))
            {
                if (diameterMm >= spec.MinPipeDiameterMm && diameterMm <= spec.MaxPipeDiameterMm)
                    return spec;
            }
            return _specs[HangerType.Trapeze];
        }

        /// <summary>
        /// قائمة جميع الأنواع
        /// </summary>
        public static List<HangerSpec> GetAllSpecs()
        {
            return new List<HangerSpec>(_specs.Values);
        }
    }
}
