// =============================================================================
//  PipeFittingLibrary.cs — مكتبة الفيتنجات للمواسير
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public enum PipeFittingType { Tee90, Tee45, Elbow90, Elbow45, Cross4Way, ReducerConcentric, ReducerEccentric, Cap, Union, Flange, GroovedCoupling }

    public class PipeFitting
    {
        public string FittingId { get; set; }
        public PipeFittingType Type { get; set; }
        public double MainDiameterMm { get; set; }
        public double BranchDiameterMm { get; set; }
        public double AngleDeg { get; set; }
        public Point3d Location { get; set; }
        public double RotationDeg { get; set; }
        public string Material { get; set; } = "Steel";
        public string Schedule { get; set; } = "PN20";
        public string Label { get; set; }
    }

    public static class PipeFittingLibrary
    {
        private static int _counter = 0;

        public static PipeFitting CreateTee90(double mainDn, double branchDn, Point3d location)
        {
            return new PipeFitting { FittingId = $"PF-T90-{++_counter:D3}", Type = PipeFittingType.Tee90, MainDiameterMm = mainDn, BranchDiameterMm = branchDn, AngleDeg = 90, Location = location, Label = $"T90 Ø{mainDn:0}/Ø{branchDn:0}" };
        }

        public static PipeFitting CreateElbow90(double diameterMm, Point3d location, double rotationDeg = 0)
        {
            return new PipeFitting { FittingId = $"PF-E90-{++_counter:D3}", Type = PipeFittingType.Elbow90, MainDiameterMm = diameterMm, AngleDeg = 90, Location = location, RotationDeg = rotationDeg, Label = $"E90 Ø{diameterMm:0}" };
        }

        public static PipeFitting CreateElbow45(double diameterMm, Point3d location, double rotationDeg = 0)
        {
            return new PipeFitting { FittingId = $"PF-E45-{++_counter:D3}", Type = PipeFittingType.Elbow45, MainDiameterMm = diameterMm, AngleDeg = 45, Location = location, RotationDeg = rotationDeg, Label = $"E45 Ø{diameterMm:0}" };
        }

        public static PipeFitting CreateReducer(double fromDn, double toDn, Point3d location, bool eccentric = false)
        {
            return new PipeFitting { FittingId = $"PF-R{(eccentric ? "E" : "C")}-{++_counter:D3}", Type = eccentric ? PipeFittingType.ReducerEccentric : PipeFittingType.ReducerConcentric, MainDiameterMm = fromDn, BranchDiameterMm = toDn, Location = location, Label = $"RED Ø{fromDn:0}→{toDn:0}" };
        }

        public static PipeFitting CreateCross4Way(double mainDn, double branchDn, Point3d location)
        {
            return new PipeFitting { FittingId = $"PF-C4W-{++_counter:D3}", Type = PipeFittingType.Cross4Way, MainDiameterMm = mainDn, BranchDiameterMm = branchDn, Location = location, Label = $"4W Ø{mainDn:0}" };
        }
    }
}
