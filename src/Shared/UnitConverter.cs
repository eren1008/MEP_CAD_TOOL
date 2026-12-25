// =============================================================================
//  UnitConverter.cs — محول الوحدات الموحد للمشروع
//  يدعم mm / cm / m لوحدة الرسم المعماري و inch للمقاسات
// =============================================================================
using System;

using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// وحدة الرسم المعمارية
    /// </summary>

    /// <summary>
    /// وحدة المقاسات (MEP)
    /// </summary>

    /// <summary>
    /// محول وحدات موحد — Single Source of Truth لكل حسابات المشروع
    /// </summary>
    public static class UnitConverter
    {
        // ===== ثوابت التحويل =====
        public const double MM_PER_CM = 10.0;
        public const double MM_PER_M = 1000.0;
        public const double MM_PER_INCH = 25.4;
        public const double CM_PER_INCH = 2.54;
        public const double INCH_PER_MM = 1.0 / 25.4;

        // ===== Arch Unit ↔ MM =====
        /// <summary>
        /// تحويل قيمة من وحدة الرسم المعمارية إلى mm
        /// </summary>
        public static double ArchUnitToMm(double value, ArchUnitMode unit)
        {
            switch (unit)
            {
                case ArchUnitMode.Centimeters: return value * MM_PER_CM;
                case ArchUnitMode.Meters:       return value * MM_PER_M;
                default:                        return value; // mm
            }
        }

        /// <summary>
        /// تحويل قيمة من mm إلى وحدة الرسم المعمارية
        /// </summary>
        public static double MmToArchUnit(double mmValue, ArchUnitMode unit)
        {
            switch (unit)
            {
                case ArchUnitMode.Centimeters: return mmValue / MM_PER_CM;
                case ArchUnitMode.Meters:       return mmValue / MM_PER_M;
                default:                        return mmValue;
            }
        }

        /// <summary>
        /// معامل تحويل mm → Drawing Unit
        /// </summary>
        public static double MmToDrawingFactor(ArchUnitMode unit)
        {
            return unit == ArchUnitMode.Meters ? 0.001
                 : unit == ArchUnitMode.Centimeters ? 0.1
                 : 1.0;
        }

        /// <summary>
        /// معامل تحويل Drawing Unit → mm
        /// </summary>
        public static double DrawingToMmFactor(ArchUnitMode unit)
        {
            return unit == ArchUnitMode.Meters ? 1000.0
                 : unit == ArchUnitMode.Centimeters ? 10.0
                 : 1.0;
        }

        // ===== Size Unit ↔ MM =====
        /// <summary>
        /// تحويل مقاس MEP من وحدة المقاسات إلى mm
        /// </summary>
        public static double SizeUnitToMm(double value, SizeUnitMode unit)
        {
            return unit == SizeUnitMode.Inches ? value * MM_PER_INCH : value;
        }

        /// <summary>
        /// تحويل مقاس MEP من mm إلى وحدة المقاسات
        /// </summary>
        public static double MmToSizeUnit(double mmValue, SizeUnitMode unit)
        {
            return unit == SizeUnitMode.Inches ? mmValue / MM_PER_INCH : mmValue;
        }

        // ===== HVAC Duct Sizes =====
        /// <summary>
        /// حجم صاج مستطيل W × H (mm)
        /// </summary>
        public static DoublePair DuctRectSize(double widthMm, double heightMm)
        {
            return new DoublePair(widthMm, heightMm);
        }

        /// <summary>
        /// حجم صاج دائري (mm)
        /// </summary>
        public static double DuctRoundSize(double diaMm)
        {
            return diaMm;
        }

        // ===== Pipe Sizes =====
        /// <summary>
        /// مقاس مواسير DN (Nominal Diameter) → قطر خارجي تقريبي (mm)
        /// جدول تقريبي لأنابيب PPR / GI / CS
        /// </summary>
        public static double PipeNominalToOD(double dnMm, string material = "PPR")
        {
            // PPR: OD ≈ DN + 5mm تقريباً (PN20)
            if (material.Contains("PPR"))
            {
                if (dnMm <= 25) return dnMm + 4;
                if (dnMm <= 50) return dnMm + 5;
                if (dnMm <= 110) return dnMm + 7;
                return dnMm + 10;
            }
            // GI / CS: Approximate OD per nominal
            if (dnMm <= 25) return 33.4;
            if (dnMm <= 32) return 42.0;
            if (dnMm <= 40) return 48.0;
            if (dnMm <= 50) return 60.0;
            if (dnMm <= 65) return 75.5;
            if (dnMm <= 80) return 88.5;
            if (dnMm <= 100) return 114.0;
            if (dnMm <= 125) return 140.0;
            if (dnMm <= 150) return 165.0;
            return dnMm * 1.2; // تقريبي للقطر الأكبر
        }

        /// <summary>
        /// حساب سماكة جدار المواسير (م تقريبي) حسب المادة وDN
        /// </summary>
        public static double PipeWallThicknessMm(double dnMm, string schedule = "PN20", string material = "PPR")
        {
            if (material.Contains("PPR"))
            {
                if (dnMm <= 20) return 3.0;
                if (dnMm <= 25) return 4.0;
                if (dnMm <= 32) return 5.4;
                if (dnMm <= 40) return 6.7;
                if (dnMm <= 50) return 8.3;
                if (dnMm <= 63) return 10.5;
                if (dnMm <= 75) return 12.5;
                if (dnMm <= 90) return 15.0;
                if (dnMm <= 110) return 18.3;
                return 22.0;
            }
            // Steel Schedule 40
            if (dnMm <= 25) return 3.68;
            if (dnMm <= 32) return 3.76;
            if (dnMm <= 40) return 3.68;
            if (dnMm <= 50) return 3.91;
            if (dnMm <= 65) return 5.16;
            if (dnMm <= 80) return 5.49;
            if (dnMm <= 100) return 5.74;
            return 6.02;
        }

        // ===== Fire Sprinkler Spacing (NFPA 13 / SBC 801) =====
        /// <summary>
        /// أقصى مسافة بين الرشاشات (mm) حسب نوع المخزن
        /// </summary>
        public static double MaxSprinklerSpacingMm(string occupancyType = "Light Hazard")
        {
            // Light Hazard: 4.6m, Ordinary: 4.0m, Extra: 3.7m (NFPA 13)
            switch (occupancyType?.ToLowerInvariant())
            {
                case "light":   return 4600;
                case "extra":   return 3700;
                case "ordinary":
                default:        return 4000;
            }
        }

        /// <summary>
        /// أقصى مسافة من الحائط للرشاش (mm) — نصف المسافة القصوى
        /// </summary>
        public static double MaxWallDistanceMm(string occupancyType = "Light Hazard")
        {
            return MaxSprinklerSpacingMm(occupancyType) / 2.0;
        }

        // ===== Life Safety — SBC 201 / NFPA 101 =====
        /// <summary>
        /// عرض الممر المطلوب لكل شخص (mm/P)
        /// أبواب: 5.0 mm/P | سلالم: 7.6 mm/P
        /// </summary>
        public static double EgressWidthPerPersonMm(bool isStair = false)
        {
            return isStair ? 7.6 : 5.0;
        }

        /// <summary>
        /// أقصى مسافة هروب مسموحة (mm) — Travel Distance
        /// </summary>
        public static double MaxTravelDistanceMm(string occupancy = "Business", bool hasSprinkler = true)
        {
            // SBC 201 Table 1020.2 approximate values
            if (hasSprinkler)
            {
                switch (occupancy?.ToLowerInvariant())
                {
                    case "assembly":  return 60000;
                    case "educational": return 45700;
                    case "health":    return 61000;
                    case "residential": return 36600;
                    case "storage":   return 27400;
                    default:          return 61000; // Business, Mercantile
                }
            }
            // Without sprinkler: 50% of above
            return MaxTravelDistanceMm(occupancy, true) * 0.5;
        }

        /// <summary>
        /// حساب حمل الإشغال (Occupant Load) — SBC 201 Table 1004.1.2
        /// </summary>
        public static int CalculateOccupantLoad(double areaSqm, string function = "Business")
        {
            // m² per person حسب نوع الاستخدام
            double areaPerPerson;
            switch (function?.ToLowerInvariant())
            {
                case "assembly_standing":    areaPerPerson = 0.65; break;
                case "assembly_seated":      areaPerPerson = 0.46; break;
                case "business":             areaPerPerson = 4.6;  break;
                case "educational":          areaPerPerson = 3.7;  break;
                case "day_care":             areaPerPerson = 2.3;  break;
                case "health":               areaPerPerson = 6.5;  break;
                case "residential":          areaPerPerson = 9.3;  break;
                case "storage":              areaPerPerson = 46.0; break;
                case "parking":              areaPerPerson = 23.0; break;
                default:                     areaPerPerson = 4.6;  break;
            }
            return Math.Max(1, (int)Math.Ceiling(areaSqm / areaPerPerson));
        }

        // ===== Elevation Helper =====
        /// <summary>
        /// حساب منسوب BOP من CL (Center Line) وقطر الماسورة
        /// </summary>
        public static double BopFromCl(double clMm, double odMm)
        {
            return clMm - odMm / 2.0;
        }

        /// <summary>
        /// حساب منسوب CL من BOP وقطر الماسورة
        /// </summary>
        public static double ClFromBop(double bopMm, double odMm)
        {
            return bopMm + odMm / 2.0;
        }

        /// <summary>
        /// حساب منسوب TOP من BOP وقطر الماسورة (Top of Pipe)
        /// </summary>
        public static double TopFromBop(double bopMm, double odMm)
        {
            return bopMm + odMm;
        }

        // ===== Point3d Helpers =====
        /// <summary>
        /// إنشاء Point3d بقيم mm مباشرة
        /// </summary>
        public static Point3d Pt3d(double xMm, double yMm, double zMm = 0)
        {
            return new Point3d(xMm, yMm, zMm);
        }

        /// <summary>
        /// حساب المسافة بين نقطتين
        /// </summary>
        public static double DistanceMm(Point3d p1, Point3d p2)
        {
            return p1.DistanceTo(p2);
        }

        /// <summary>
        /// تحويل Arc Measure (راديان) إلى درجة
        /// </summary>
        public static double RadToDeg(double rad)
        {
            return rad * 180.0 / Math.PI;
        }

        /// <summary>
        /// تحويل درجة إلى Arc Measure (راديان)
        /// </summary>
        public static double DegToRad(double deg)
        {
            return deg * Math.PI / 180.0;
        }

        // ===== Duct Insulation =====
        /// <summary>
        /// حساب مساحة العزل الخارجي (m²) لصاج مستطيل
        /// </summary>
        public static double DuctInsulationAreaSqm(double wMm, double hMm, double lenMm, double thickMm = 25)
        {
            double perimeterMm = 2.0 * (wMm + hMm);
            double areaMm2 = (perimeterMm + 2.0 * thickMm) * lenMm;
            return areaMm2 / 1e6;
        }

        /// <summary>
        /// حساب وزن العزل (kg) حسب المادة
        /// </summary>
        public static double InsulationWeightKg(double areaSqm, double thickMm = 25, string material = "Polyethylene Foam")
        {
            // كثافات تقريبية (kg/m³)
            double density = material.Contains("Fiber") ? 40.0
                           : material.Contains("Foam") ? 25.0
                           : 50.0;
            return areaSqm * (thickMm / 1000.0) * density;
        }

        // ===== SMACNA Duct Gauges =====
        /// <summary>
        /// حساب سماكة الصاج ووزنه حسب SMACNA
        /// </summary>
        public static SmacnaGaugeResult CalculateSmacnaGauge(
            double wMm, double hMm, MepDuctShape shape,
            string pressureClass = "±1 in.wg (250 Pa)",
            string material = "Galvanized Steel")
        {
            var r = SmacnaGaugeCalculator.Calculate(wMm, hMm, shape, pressureClass, material);
            return new SmacnaGaugeResult { GaugeNumber = r.GaugeNumber, ThicknessMm = r.ThicknessMm, WeightKgPerM2 = r.WeightKgPerM2 };
        }
    }

    // =========================================================================
    //  نتيجة حساب SMACNA
    // =========================================================================
    public class SmacnaGaugeResult
    {
        public int GaugeNumber { get; set; }
        public double ThicknessMm { get; set; }
        public double WeightKgPerM2 { get; set; }
        public string DisplaySummary => $"Gauge {GaugeNumber} ({ThicknessMm:0.00} mm) | {WeightKgPerM2:0.00} kg/m² (SMACNA)";
    }
}
