// =============================================================================
//  AcadCompat.cs — C# 7.3 Compatibility Helpers for AutoCAD .NET Plugin
// =============================================================================
using System;
using System.Collections.Generic;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class AcadCompat
    {
        public static int AcadVersion
        {
            get
            {
                try
                {
                    Version ver = AcadApp.Version;
                    return ver != null ? ver.Major : 0;
                }
                catch { return 0; }
            }
        }

        public static bool Is2025OrLater { get { return AcadVersion >= 25; } }
        public static bool Is2027OrLater { get { return AcadVersion >= 26; } }

        public static string GetNetTargetVersion()
        {
            if (Is2027OrLater) return "net10.0-windows";
            if (Is2025OrLater) return "net8.0-windows";
            return "net47";
        }

        public static string GetAcadInstallPath()
        {
            try
            {
                string loc = System.Reflection.Assembly.GetExecutingAssembly().Location;
                return string.IsNullOrEmpty(loc) ? "" : System.IO.Path.GetDirectoryName(loc);
            }
            catch { return ""; }
        }
    }

    public struct DoublePair
    {
        public double First;
        public double Second;
        public DoublePair(double a, double b) { First = a; Second = b; }
        public override string ToString() { return $"({First:0.##}, {Second:0.##})"; }
    }

    public struct SimpleXYZ
    {
        public double X;
        public double Y;
        public double Z;
        public SimpleXYZ(double x, double y, double z) { X = x; Y = y; Z = z; }
        public override string ToString() { return $"({X:0.##}, {Y:0.##}, {Z:0.##})"; }
    }

    public static class ListCompat
    {
        public static T LastOrDefault<T>(IList<T> list) where T : class
        {
            if (list == null || list.Count == 0) return null;
            return list[list.Count - 1];
        }

        public static T LastOrDefaultValue<T>(IList<T> list) where T : struct
        {
            if (list == null || list.Count == 0) return default(T);
            return list[list.Count - 1];
        }

        public static void RemoveWhere<T>(IList<T> list, Func<T, bool> predicate)
        {
            if (list == null || predicate == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (predicate(list[i]))
                    list.RemoveAt(i);
            }
        }
    }
}
