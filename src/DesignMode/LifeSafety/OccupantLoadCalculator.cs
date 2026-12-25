// =============================================================================
//  OccupantLoadCalculator.cs — حساب حمل الإشغال (Occupant Load)
//  مطابق SBC 201 Table 1004.1.2 / NFPA 101
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin.DesignMode.LifeSafety
{
    /// <summary>
    /// بيانات حمل الإشغال لغرفة
    /// </summary>
    public class OccupantLoadResult
    {
        public string RoomId { get; set; }
        public string RoomName { get; set; }
        public string Function { get; set; }
        public double AreaSqm { get; set; }
        public double AreaPerPersonSqm { get; set; }
        public int OccupantCount { get; set; }
        public double RequiredEgressWidthMm { get; set; }
        public int RequiredExits { get; set; }
        public bool IsCompliant { get; set; }
        public string ComplianceMessage { get; set; }
    }

    /// <summary>
    /// نتيجة حساب الإشغال لجميع الغرف
    /// </summary>
    public class OccupantLoadSummary
    {
        public List<OccupantLoadResult> Rooms { get; } = new List<OccupantLoadResult>();
        public int TotalOccupantLoad => Rooms.Sum(r => r.OccupantCount);
        public int TotalRequiredExits => Rooms.Sum(r => r.RequiredExits);
        public double TotalAreaSqm { get; set; }
        public bool IsCompliant { get; set; }
        public string StatusMessage { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class OccupantLoadCalculator
    {
        /// <summary>
        /// حساب حمل الإشغال حسب SBC 201 Table 1004.1.2
        /// </summary>
        public static OccupantLoadResult CalculateForRoom(ExtractedRoom room)
        {
            var result = new OccupantLoadResult
            {
                RoomId = room.RoomId,
                RoomName = room.RoomName,
                Function = room.RoomType ?? "Business",
                AreaSqm = room.AreaSqm
            };

            // m² per person حسب نوع الاستخدام (SBC 201)
            double areaPerPerson = GetAreaPerPerson(result.Function);
            result.AreaPerPersonSqm = areaPerPerson;
            result.OccupantCount = Math.Max(1, (int)Math.Ceiling(result.AreaSqm / areaPerPerson));

            // حساب عرض المخرج المطلوب
            result.RequiredEgressWidthMm = result.OccupantCount * 5.0; // 5.0 mm/P
            result.RequiredExits = CalculateRequiredExits(result.OccupantCount, result.Function);

            // فحص التوافق
            result.IsCompliant = result.OccupantCount > 0 && result.RequiredExits >= 1;
            result.ComplianceMessage = result.IsCompliant
                ? $"✅ {result.OccupantCount} شخص | مطلوب {result.RequiredExits} مخارج"
                : $"❌ غير متوافق";

            return result;
        }

        /// <summary>
        /// حساب الإشغال لقائمة غرف
        /// </summary>
        public static OccupantLoadSummary CalculateForAllRooms(List<ExtractedRoom> rooms)
        {
            var summary = new OccupantLoadSummary { IsCompliant = true };

            foreach (var room in rooms)
            {
                var result = CalculateForRoom(room);
                summary.Rooms.Add(result);
                if (!result.IsCompliant) summary.IsCompliant = false;
            }

            summary.TotalAreaSqm = summary.Rooms.Sum(r => r.AreaSqm);
            summary.StatusMessage = summary.IsCompliant
                ? $"✅ إجمالي الإشغال: {summary.TotalOccupantLoad} شخص | مطلوب {summary.TotalRequiredExits} مخارج"
                : $"⚠️ بعض الغرف غير متوافقة";

            return summary;
        }

        /// <summary>
        /// حساب عدد المخارج المطلوبة
        /// </summary>
        private static int CalculateRequiredExits(int occupantLoad, string function)
        {
            if (occupantLoad <= 0) return 0;
            if (occupantLoad <= 50) return 1;
            if (occupantLoad <= 500) return 2;
            if (occupantLoad <= 1000) return 3;
            return (int)Math.Ceiling(occupantLoad / 500.0);
        }

        /// <summary>
        /// المساحة المطلوبة لكل شخص (m²/P) — SBC 201 Table 1004.1.2
        /// </summary>
        private static double GetAreaPerPerson(string function)
        {
            switch (function?.ToLowerInvariant())
            {
                case "assembly_standing":    return 0.65;
                case "assembly_seated":      return 0.46;
                case "business":             return 4.6;
                case "educational":          return 3.7;
                case "day_care":             return 2.3;
                case "health":               return 6.5;
                case "residential":          return 9.3;
                case "storage":              return 46.0;
                case "parking":              return 23.0;
                case "corridor":             return 10.0;
                case "stairwell":            return 10.0;
                case "elevator":             return 10.0;
                case "lobby":                return 5.0;
                case "meeting":              return 3.0;
                case "server":               return 20.0;
                case "mep":                  return 15.0;
                default:                     return 4.6;
            }
        }
    }
}
