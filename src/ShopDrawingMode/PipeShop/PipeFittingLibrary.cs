// =============================================================================
//  PipeFittingLibrary.cs — مكتبة الفيتنجات للمواسير
//  أنواع: 90° Elbow, 45° Elbow, Tee (Equal/Reducing), 4-Way Cross,
//         Concentric/Eccentric Reducer, Cap, Flange, Grooved Coupling
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    /// <summary>
    /// نوع الفيتنج
    /// </summary>
    public enum FittingType
    {
        Elbow90 = 0,
        Elbow45 = 1,
        TeeEqual = 2,
        TeeReducing = 3,
        Cross4Way = 4,
        ReducerConcentric = 5,
        ReducerEccentric = 6,
        Cap = 7,
        Flange = 8,
        GroovedCoupling = 9,
        Union = 10,
        Nipple = 11,
        ReturnBend = 12,
        FlexibleHose = 13
    }

    /// <summary>
    /// بيانات فيتنج مواسير
    /// </summary>
    public class PipeFitting
    {
        public string FittingId { get; set; }
        public FittingType Type { get; set; }
        public double MainDiameterMm { get; set; }
        public double BranchDiameterMm { get; set; }
        public double LengthMm { get; set; }
        public double RadiusMm { get; set; }
        public Point3d Location { get; set; }
        public double RotationDeg { get; set; }
        public string Material { get; set; } = "Steel";
        public string Schedule { get; set; } = "PN20";
        public string Label { get; set; }
        public ObjectId AcadObjectId { get; set; }
        public List<ObjectId> ComponentIds { get; } = new List<ObjectId>();
        public Dictionary<string, string> Properties { get; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// خيارات إنشاء الفيتنج
    /// </summary>
    public class FittingOptions
    {
        public double ElbowRadiusMultiplier { get; set; } = 1.0;   // 1.0 = Standard, 1.5 = Long Radius
        public bool UseGroovedFittings { get; set; } = false;
        public bool AddFlanges { get; set; } = true;
        public double TeeBranchLengthMm { get; set; } = 100.0;
        public string Standard { get; set; } = "ASME B16.9";
    }

    // =========================================================================
    //  مكتبة الفيتنجات
    // =========================================================================
    public static class PipeFittingLibrary
    {
        private static int _fittingCounter = 0;

        /// <summary>
        /// إنشاء فيتنج 90° Elbow
        /// </summary>
        public static PipeFitting CreateElbow90(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            opts = opts ?? new FittingOptions();
            double r = odMm * opts.ElbowRadiusMultiplier;
            double len = 1.5 * odMm * opts.ElbowRadiusMultiplier; // arc length approximation

            return new PipeFitting
            {
                FittingId = $"F-EL90-{++_fittingCounter:D3}",
                Type = FittingType.Elbow90,
                MainDiameterMm = odMm,
                BranchDiameterMm = odMm,
                LengthMm = len,
                RadiusMm = r,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"EL90 Ø{odMm:0}",
                Properties = { ["Angle"] = "90°", ["Radius"] = $"{r:0}mm" }
            };
        }

        /// <summary>
        /// إنشاء فيتنج 45° Elbow
        /// </summary>
        public static PipeFitting CreateElbow45(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            opts = opts ?? new FittingOptions();
            double r = odMm * opts.ElbowRadiusMultiplier;
            double len = odMm * opts.ElbowRadiusMultiplier * 0.785; // 45° arc

            return new PipeFitting
            {
                FittingId = $"F-EL45-{++_fittingCounter:D3}",
                Type = FittingType.Elbow45,
                MainDiameterMm = odMm,
                BranchDiameterMm = odMm,
                LengthMm = len,
                RadiusMm = r,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"EL45 Ø{odMm:0}",
                Properties = { ["Angle"] = "45°", ["Radius"] = $"{r:0}mm" }
            };
        }

        /// <summary>
        /// إنشاء Tee متساوي
        /// </summary>
        public static PipeFitting CreateTeeEqual(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            opts = opts ?? new FittingOptions();
            return new PipeFitting
            {
                FittingId = $"F-TEE-{++_fittingCounter:D3}",
                Type = FittingType.TeeEqual,
                MainDiameterMm = odMm,
                BranchDiameterMm = odMm,
                LengthMm = opts.TeeBranchLengthMm,
                RadiusMm = odMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"TEE Ø{odMm:0}",
                Properties = { ["Type"] = "Equal" }
            };
        }

        /// <summary>
        /// إنشاء Tee متناقص
        /// </summary>
        public static PipeFitting CreateTeeReducing(double mainOdMm, double branchOdMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            opts = opts ?? new FittingOptions();
            return new PipeFitting
            {
                FittingId = $"F-TR-{++_fittingCounter:D3}",
                Type = FittingType.TeeReducing,
                MainDiameterMm = mainOdMm,
                BranchDiameterMm = branchOdMm,
                LengthMm = opts.TeeBranchLengthMm,
                RadiusMm = mainOdMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"TEE Ø{mainOdMm:0}×Ø{branchOdMm:0}",
                Properties = { ["Type"] = "Reducing", ["Main"] = $"{mainOdMm:0}", ["Branch"] = $"{branchOdMm:0}" }
            };
        }

        /// <summary>
        /// إنشاء 4-Way Cross
        /// </summary>
        public static PipeFitting CreateCross4Way(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            return new PipeFitting
            {
                FittingId = $"F-CRS-{++_fittingCounter:D3}",
                Type = FittingType.Cross4Way,
                MainDiameterMm = odMm,
                BranchDiameterMm = odMm,
                LengthMm = odMm,
                RadiusMm = odMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"CROSS Ø{odMm:0}",
                Properties = { ["Type"] = "4-Way" }
            };
        }

        /// <summary>
        /// إنشاء Reducer متمركز
        /// </summary>
        public static PipeFitting CreateReducerConcentric(double largeOdMm, double smallOdMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            double len = (largeOdMm - smallOdMm) * 2.5;
            return new PipeFitting
            {
                FittingId = $"F-RC-{++_fittingCounter:D3}",
                Type = FittingType.ReducerConcentric,
                MainDiameterMm = largeOdMm,
                BranchDiameterMm = smallOdMm,
                LengthMm = len,
                RadiusMm = largeOdMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"RED-C Ø{largeOdMm:0}→{smallOdMm:0}",
                Properties = { ["Type"] = "Concentric" }
            };
        }

        /// <summary>
        /// إنشاء Reducer مائلاً (Eccentric)
        /// </summary>
        public static PipeFitting CreateReducerEccentric(double largeOdMm, double smallOdMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            double len = (largeOdMm - smallOdMm) * 2.5;
            return new PipeFitting
            {
                FittingId = $"F-RE-{++_fittingCounter:D3}",
                Type = FittingType.ReducerEccentric,
                MainDiameterMm = largeOdMm,
                BranchDiameterMm = smallOdMm,
                LengthMm = len,
                RadiusMm = largeOdMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"RED-E Ø{largeOdMm:0}→{smallOdMm:0}",
                Properties = { ["Type"] = "Eccentric" }
            };
        }

        /// <summary>
        /// إنشاء Cap
        /// </summary>
        public static PipeFitting CreateCap(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            return new PipeFitting
            {
                FittingId = $"F-CAP-{++_fittingCounter:D3}",
                Type = FittingType.Cap,
                MainDiameterMm = odMm,
                BranchDiameterMm = 0,
                LengthMm = odMm * 0.5,
                RadiusMm = odMm / 2,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"CAP Ø{odMm:0}",
                Properties = { ["Type"] = "Cap" }
            };
        }

        /// <summary>
        /// إنشاء Flange
        /// </summary>
        public static PipeFitting CreateFlange(double odMm, Point3d location, double rotationDeg = 0, FittingOptions opts = null)
        {
            return new PipeFitting
            {
                FittingId = $"F-FLG-{++_fittingCounter:D3}",
                Type = FittingType.Flange,
                MainDiameterMm = odMm,
                BranchDiameterMm = odMm,
                LengthMm = 15,
                RadiusMm = odMm / 2 + 20,
                Location = location,
                RotationDeg = rotationDeg,
                Label = $"FLG Ø{odMm:0}",
                Properties = { ["Type"] = "Flange PN16" }
            };
        }

        /// <summary>
        /// حساب قطر الماسورة OD من DN
        /// </summary>
        public static double GetPipeOD(double dnMm, string material = "Steel")
        {
            if (material.Contains("PPR"))
            {
                if (dnMm <= 25) return dnMm + 4;
                if (dnMm <= 50) return dnMm + 5;
                if (dnMm <= 110) return dnMm + 7;
                return dnMm + 10;
            }
            // Steel nominal diameters
            if (dnMm <= 25) return 33.4;
            if (dnMm <= 32) return 42.0;
            if (dnMm <= 40) return 48.0;
            if (dnMm <= 50) return 60.0;
            if (dnMm <= 65) return 75.5;
            if (dnMm <= 80) return 88.5;
            if (dnMm <= 100) return 114.0;
            if (dnMm <= 125) return 140.0;
            if (dnMm <= 150) return 165.0;
            if (dnMm <= 200) return 219.0;
            return dnMm * 1.2;
        }

        /// <summary>
        /// الحصول على سماكة الحائط للماسورة
        /// </summary>
        public static double GetPipeWallThickness(double odMm, string schedule = "PN20", string material = "Steel")
        {
            if (material.Contains("PPR"))
            {
                if (odMm <= 29) return 3.0;
                if (odMm <= 55) return 4.0;
                if (odMm <= 117) return 6.0;
                return 8.0;
            }
            // Steel Schedule 40 approximate
            if (odMm <= 33.4) return 3.68;
            if (odMm <= 48.0) return 3.68;
            if (odMm <= 60.0) return 3.91;
            if (odMm <= 75.5) return 5.16;
            if (odMm <= 88.5) return 5.49;
            if (odMm <= 114.0) return 5.74;
            if (odMm <= 140.0) return 6.02;
            if (odMm <= 165.0) return 7.11;
            return 8.0;
        }
    }
}
