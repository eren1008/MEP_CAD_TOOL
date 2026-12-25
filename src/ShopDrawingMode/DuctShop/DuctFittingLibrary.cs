// =============================================================================
//  DuctFittingLibrary.cs — مكتبة الفيتنجات للصاج
//  أنواع: Takeoff (Shoe/45°/Pants), Transition (Concentric/Eccentric),
//          Flexible Connector, Canvas, Access Door, VCD, FSD, FD
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin.ShopDrawingMode.DuctShop
{
    /// <summary>
    /// نوع فيتنج الصاج
    /// </summary>
    public enum DuctFittingType
    {
        ShoeTakeoff = 0,
        Angle45Takeoff = 1,
        PantsTakeoff = 2,
        Splitter = 3,
        TransitionConcentric = 4,
        TransitionEccentric = 5,
        FlexibleConnector = 6,
        CanvasConnector = 7,
        AccessDoor = 8,
        VCD = 9,
        FSD = 10,
        FD = 11,
        EndCap = 12
    }

    /// <summary>
    /// بيانات فيتنج صاج
    /// </summary>
    public class DuctFitting
    {
        public string FittingId { get; set; }
        public DuctFittingType Type { get; set; }
        public double MainWidthMm { get; set; }
        public double MainHeightMm { get; set; }
        public double BranchWidthMm { get; set; }
        public double BranchHeightMm { get; set; }
        public double LengthMm { get; set; }
        public Point3d Location { get; set; }
        public double RotationDeg { get; set; }
        public string Material { get; set; } = "Galvanized Steel";
        public int Gauge { get; set; } = 26;
        public string Label { get; set; }
        public ObjectId AcadObjectId { get; set; }
    }

    // =========================================================================
    //  مكتبة الفيتنجات
    // =========================================================================
    public static class DuctFittingLibrary
    {
        private static int _counter = 0;

        public static DuctFitting CreateShoeTakeoff(double mainW, double mainH, double branchW, double branchH,
            Point3d location, double rotationDeg = 0)
        {
            return new DuctFitting
            {
                FittingId = $"DF-SHOE-{++_counter:D3}",
                Type = DuctFittingType.ShoeTakeoff,
                MainWidthMm = mainW, MainHeightMm = mainH,
                BranchWidthMm = branchW, BranchHeightMm = branchH,
                LengthMm = Math.Max(mainW, mainH) * 0.5,
                Location = location, RotationDeg = rotationDeg,
                Label = $"SHOE {mainW:0}×{mainH:0}→{branchW:0}×{branchH:0}"
            };
        }

        public static DuctFitting CreateAngleTakeoff(double mainW, double mainH, double branchW, double branchH,
            Point3d location, double rotationDeg = 0)
        {
            return new DuctFitting
            {
                FittingId = $"DF-45-{++_counter:D3}",
                Type = DuctFittingType.Angle45Takeoff,
                MainWidthMm = mainW, MainHeightMm = mainH,
                BranchWidthMm = branchW, BranchHeightMm = branchH,
                LengthMm = Math.Sqrt(Math.Pow(mainW - branchW, 2) + Math.Pow(mainH - branchH, 2)) / 2,
                Location = location, RotationDeg = rotationDeg,
                Label = $"45° TO {branchW:0}×{branchH:0}"
            };
        }

        public static DuctFitting CreateTransition(double w1, double h1, double w2, double h2,
            Point3d location, bool eccentric = false)
        {
            double len = Math.Max(Math.Abs(w1 - w2), Math.Abs(h1 - h2)) * 2.5;
            return new DuctFitting
            {
                FittingId = $"DF-TR{(eccentric ? "E" : "C")}-{++_counter:D3}",
                Type = eccentric ? DuctFittingType.TransitionEccentric : DuctFittingType.TransitionConcentric,
                MainWidthMm = w1, MainHeightMm = h1,
                BranchWidthMm = w2, BranchHeightMm = h2,
                LengthMm = len, Location = location,
                Label = $"TR {(eccentric ? "E" : "C")} {w1:0}×{h1:0}→{w2:0}×{h2:0}"
            };
        }

        public static DuctFitting CreateFlexibleConnector(double w, double h, Point3d location)
        {
            return new DuctFitting
            {
                FittingId = $"DF-FLEX-{++_counter:D3}",
                Type = DuctFittingType.FlexibleConnector,
                MainWidthMm = w, MainHeightMm = h,
                BranchWidthMm = w, BranchHeightMm = h,
                LengthMm = 200, Location = location,
                Label = $"FLEX {w:0}×{h:0}",
                Material = "Canvas/Fabric"
            };
        }

        public static DuctFitting CreateAccessDoor(double w, double h, Point3d location)
        {
            return new DuctFitting
            {
                FittingId = $"DF-AD-{++_counter:D3}",
                Type = DuctFittingType.AccessDoor,
                MainWidthMm = w, MainHeightMm = h,
                BranchWidthMm = 0, BranchHeightMm = 0,
                LengthMm = 0, Location = location,
                Label = $"AD {w:0}×{h:0}"
            };
        }

        public static DuctFitting CreateDamper(string type, double w, double h, Point3d location)
        {
            DuctFittingType fittingType = type == "FSD" ? DuctFittingType.FSD : type == "FD" ? DuctFittingType.FD : DuctFittingType.VCD;
            return new DuctFitting
            {
                FittingId = $"DF-{type}-{++_counter:D3}",
                Type = fittingType,
                MainWidthMm = w, MainHeightMm = h,
                BranchWidthMm = 0, BranchHeightMm = 0,
                LengthMm = 100, Location = location,
                Label = $"{type} {w:0}×{h:0}"
            };
        }
    }
}
