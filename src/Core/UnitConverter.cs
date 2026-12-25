// =============================================================================
//  UnitConverter.cs — تحويل الوحدات
// =============================================================================
using System;

namespace HvacDuctPlugin
{
    public static class UnitConverter
    {
        /// <summary>
        /// تحويل من mm إلى m
        /// </summary>
        public static double MmToM(double mm)
        {
            return mm / 1000.0;
        }

        /// <summary>
        /// تحويل من m إلى mm
        /// </summary>
        public static double MToMm(double m)
        {
            return m * 1000.0;
        }

        /// <summary>
        /// تحويل من cm إلى mm
        /// </summary>
        public static double CmToMm(double cm)
        {
            return cm * 10.0;
        }

        /// <summary>
        /// تحويل من mm إلى cm
        /// </summary>
        public static double MmToCm(double mm)
        {
            return mm / 10.0;
        }

        /// <summary>
        /// تحويل CFM إلى L/s
        /// </summary>
        public static double CfmToLps(double cfm)
        {
            return cfm * 0.471947;
        }

        /// <summary>
        /// تحويل L/s إلى CFM
        /// </summary>
        public static double LpsToCfm(double lps)
        {
            return lps / 0.471947;
        }

        /// <summary>
        /// تحويل Pa إلى mm water column
        /// </summary>
        public static double PaToMmWater(double pa)
        {
            return pa / 9.80665;
        }
    }
}
