// =============================================================================
//  MathUtils.cs — دوال رياضية مساعدة
// =============================================================================
using System;

namespace HvacDuctPlugin
{
    public static class MathUtils
    {
        /// <summary>
        /// تقريب إلى عدد معين من الخانات العشرية
        /// </summary>
        public static double Round(double value, int decimals = 3)
        {
            return Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// تحويل درجات إلى راديان
        /// </summary>
        public static double DegToRad(double degrees)
        {
            return degrees * Math.PI / 180.0;
        }

        /// <summary>
        /// تحويل راديان إلى درجات
        /// </summary>
        public static double RadToDeg(double radians)
        {
            return radians * 180.0 / Math.PI;
        }

        /// <summary>
        /// حساب المسافة بين نقطتين
        /// </summary>
        public static double Distance(double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1;
            double dy = y2 - y1;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// حساب الزاوية بين نقطتين
        /// </summary>
        public static double Angle(double x1, double y1, double x2, double y2)
        {
            return RadToDeg(Math.Atan2(y2 - y1, x2 - x1));
        }

        /// <summary>
        /// حساب القيمة المطلقة
        /// </summary>
        public static double Abs(double value)
        {
            return Math.Abs(value);
        }

        /// <summary>
        /// حساب الجذر التربيعي
        /// </summary>
        public static double Sqrt(double value)
        {
            return Math.Sqrt(value);
        }
    }
}
