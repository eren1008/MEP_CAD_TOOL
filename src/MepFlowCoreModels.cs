using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfLine = System.Windows.Shapes.Line;
using WpfPolygon = System.Windows.Shapes.Polygon;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public enum ArchUnitMode { Millimeters = 0, Centimeters = 1, Meters = 2 }
    public enum SizeUnitMode { Millimeters = 0, Inches = 1 }
    public enum MepDuctShape { Rectangular = 0, Round = 1, Oval = 2 }
    public enum DuctElevRef { BOD = 0, COD = 1, TOD = 2 }
    public enum PipeElevRef { COP = 0, BOP = 1, IL = 2, TOP = 3 }
    public enum DuctInsulPos { Outside = 0, InsideAcoustic = 1 }
    public enum ReducerPlanAlign { Concentric = 0, StraightLeft = 1, StraightRight = 2 }
    public enum ReducerSectionAlign { StraightTop = 0, Concentric = 1, StraightBottom = 2 }
    public enum SpkConnType { DropTee = 0, Armover = 1, DirectOnPipe = 2 }

    public class MepSystemDef
    {
        public string Name { get; set; }
        public string Category { get; set; }     // "DUCT" or "WATER" / "DRAINAGE" / "FIRE" / "CHW" / "CONDENSATE"
        public string LayerName { get; set; }
        public string Prefix { get; set; }
        public short ColorIndex { get; set; }
    }

    public class SmacnaResult
    {
        public int GaugeNumber { get; set; }
        public double ThicknessMm { get; set; }
        public double WeightKgPerM2 { get; set; }
        public string DisplaySummary => $"Gauge {GaugeNumber} ({ThicknessMm:0.00} mm)  |  {WeightKgPerM2:0.00} kg/m² (SMACNA)";
    }

    /// <summary>
    /// حاسبة سماكة ووزن الصاج القياسية وفق جداول SMACNA (تتحدث لحظياً مع تغيير أبعاد الصاج وفئة الضغط)
    /// </summary>
    public static class SmacnaGaugeCalculator
    {
        public static SmacnaResult Calculate(double widthMm, double heightMm, MepDuctShape shape, string pressureClass, string material)
        {
            double maxSideMm = shape == MepDuctShape.Round ? widthMm : Math.Max(widthMm, heightMm);
            double maxSideIn = maxSideMm / 25.4;

            bool highPress = (pressureClass ?? "").Contains("3") || (pressureClass ?? "").Contains("4") || (pressureClass ?? "").Contains("750") || (pressureClass ?? "").Contains("1000");
            bool medPress = (pressureClass ?? "").Contains("2") || (pressureClass ?? "").Contains("500");

            int ga;
            if (maxSideIn <= 12.0) ga = highPress ? 24 : 26;
            else if (maxSideIn <= 30.0) ga = highPress ? 22 : (medPress ? 24 : 24);
            else if (maxSideIn <= 54.0) ga = highPress ? 20 : 22;
            else if (maxSideIn <= 84.0) ga = highPress ? 18 : 20;
            else ga = highPress ? 16 : 18;

            double thickMm;
            switch (ga)
            {
                case 26: thickMm = 0.55; break;
                case 24: thickMm = 0.70; break;
                case 22: thickMm = 0.85; break;
                case 20: thickMm = 1.00; break;
                case 18: thickMm = 1.31; break;
                default: thickMm = 1.61; break;
            }

            // الكثافة مع معامل وصلات/ثني SMACNA (~1.03)
            double densityKgM3 = 7850.0;
            string m = (material ?? "").ToUpperInvariant();
            if (m.Contains("ALUM")) densityKgM3 = 2700.0;
            else if (m.Contains("STAINLESS")) densityKgM3 = 8000.0;
            else if (m.Contains("PIR") || m.Contains("PRE-INSUL")) densityKgM3 = 1850.0;

            double wtKgM2 = (thickMm / 1000.0) * densityKgM3 * 1.026;
            return new SmacnaResult
            {
                GaugeNumber = ga,
                ThicknessMm = thickMm,
                WeightKgPerM2 = wtKgM2
            };
        }
    }

    /// <summary>
    /// الإعدادات الحية المشتركة بين اللوحة الجانبية (MEP FLOW Dockable Palette) وأوامر الرسم والحصر و3D
    /// </summary>
    public class MepFlowSettings
    {
        public static MepFlowSettings Current { get; } = new MepFlowSettings();

        // 1. Units
        public ArchUnitMode ArchUnit { get; set; } = ArchUnitMode.Millimeters;
        public SizeUnitMode SizeUnit { get; set; } = SizeUnitMode.Millimeters;

        /// <summary>
        /// معامل تحويل الملليمتر إلى وحدة اللوحة المعمارية (mm=1.0, cm=0.1, m=0.001)
        /// </summary>
        public double MmToDrawing => ArchUnit == ArchUnitMode.Meters ? 0.001 : (ArchUnit == ArchUnitMode.Centimeters ? 0.1 : 1.0);
        public double DrawingToMm => ArchUnit == ArchUnitMode.Meters ? 1000.0 : (ArchUnit == ArchUnitMode.Centimeters ? 10.0 : 1.0);

        // 2. Duct State
        public MepDuctShape DuctShape { get; set; } = MepDuctShape.Rectangular;
        public double DuctWidthMm { get; set; } = 500.0;
        public double DuctHeightMm { get; set; } = 300.0;
        public double DuctDiaMm { get; set; } = 300.0;
        public string DuctMaterial { get; set; } = "Galvanized Steel";
        public string DuctPressureClass { get; set; } = "±1 in.wg (250 Pa)";
        public string DuctJointType { get; set; } = "S & Drive";
        public string DuctSystemName { get; set; } = "Supply Air";
        public double DuctElevationMm { get; set; } = 3200.0;
        public DuctElevRef DuctElevRef { get; set; } = DuctElevRef.BOD;
        public bool ShowDuctTag { get; set; } = true;
        public bool ShowDuctElevOnTag { get; set; } = true;
        public bool DuctInsulEnabled { get; set; } = false;
        public double DuctInsulThickMm { get; set; } = 25.0;
        public string DuctInsulMaterial { get; set; } = "Polyethylene Foam";
        public DuctInsulPos DuctInsulPosition { get; set; } = DuctInsulPos.Outside;
        public double FlexDiaMm { get; set; } = 250.0;

        // 3. Pipe & Plumbing State
        public string PipeCategory { get; set; } = "Water Supply";
        public string PipeSystemName { get; set; } = "Cold Water (CW)";
        public string PipeMaterialName { get; set; } = "PPR";
        public string PipeJointType { get; set; } = "Fusion Welded";
        public string PipeSchedule { get; set; } = "PN20";
        public double PipeNominalMm { get; set; } = 50.0;
        public bool PipeDoubleLine { get; set; } = true;
        public double PipeElevationMm { get; set; } = 3200.0;
        public PipeElevRef PipeElevRef { get; set; } = PipeElevRef.COP;
        public bool ShowPipeTag { get; set; } = true;
        public bool ShowPipeElevOnTag { get; set; } = true;

        // Drainage Slope State
        public bool SlopeWhileDrawing { get; set; } = false;
        public double DrainageSlopePct { get; set; } = 1.0;
        public double StartInvertLevelMm { get; set; } = -500.0;
        public bool StartAtHighEnd { get; set; } = true;
        public double InvertLabelStepM { get; set; } = 5.0;

        // 4. Hanger & 3D Clash State
        public double DuctHangerSpacingM { get; set; } = 2.4;
        public double PipeHangerSpacingM { get; set; } = 2.0;
        public string HangerRodSize { get; set; } = "M10 Threaded Rod";
        public double ClashClearanceMm { get; set; } = 25.0;

        // 5. Blocks Library State
        public string SelectedBlockCode { get; set; } = "SCD";
        public string SelectedBlockDiscipline { get; set; } = "HVAC";
        public double SelectedBlockSizeMm { get; set; } = 600.0;
        public double SelectedBlockNeckMm { get; set; } = 300.0;
        public string SelectedBlockTag { get; set; } = "SCD-01";
        public double SelectedBlockFlowCfm { get; set; } = 350.0;
        public double SelectedBlockLowBodMm { get; set; } = 600.0;

        public List<MepSystemDef> DuctSystems { get; } = new List<MepSystemDef>
        {
            new MepSystemDef { Name = "Supply Air", Category = "DUCT", LayerName = "M-DUCT-SUP", Prefix = "SA", ColorIndex = 5 },
            new MepSystemDef { Name = "Return Air", Category = "DUCT", LayerName = "M-DUCT-RET", Prefix = "RA", ColorIndex = 3 },
            new MepSystemDef { Name = "Exhaust Air", Category = "DUCT", LayerName = "M-DUCT-EXH", Prefix = "EA", ColorIndex = 2 },
            new MepSystemDef { Name = "Fresh Air", Category = "DUCT", LayerName = "M-DUCT-FA", Prefix = "FA", ColorIndex = 4 },
            new MepSystemDef { Name = "Smoke Extract", Category = "DUCT", LayerName = "M-DUCT-SMK", Prefix = "SE", ColorIndex = 1 }
        };

        public List<MepSystemDef> PipeSystems { get; } = new List<MepSystemDef>
        {
            new MepSystemDef { Name = "Cold Water (CW)", Category = "Water Supply", LayerName = "P-PPR-CW", Prefix = "CW", ColorIndex = 5 },
            new MepSystemDef { Name = "Hot Water (HW)", Category = "Water Supply", LayerName = "P-PPR-HW", Prefix = "HW", ColorIndex = 30 },
            new MepSystemDef { Name = "Hot Water Return (HWR)", Category = "Water Supply", LayerName = "P-PPR-HWR", Prefix = "HWR", ColorIndex = 2 },
            new MepSystemDef { Name = "Soil Pipe (SP)", Category = "Drainage", LayerName = "P-PVC-SOIL", Prefix = "SP", ColorIndex = 6 },
            new MepSystemDef { Name = "Waste Pipe (WP)", Category = "Drainage", LayerName = "P-PVC-WASTE", Prefix = "WP", ColorIndex = 3 },
            new MepSystemDef { Name = "Vent Pipe (VP)", Category = "Drainage", LayerName = "P-PVC-VENT", Prefix = "VP", ColorIndex = 4 },
            new MepSystemDef { Name = "Storm Drain (RWP)", Category = "Drainage", LayerName = "P-PVC-STORM", Prefix = "RWP", ColorIndex = 140 },
            new MepSystemDef { Name = "Fire Fighting (FF)", Category = "Fire Fighting", LayerName = "P-FIRE-STEEL", Prefix = "FF", ColorIndex = 1 },
            new MepSystemDef { Name = "Chilled Supply (CHWS)", Category = "Chilled Water", LayerName = "P-CHW-SUP", Prefix = "CHWS", ColorIndex = 4 },
            new MepSystemDef { Name = "Chilled Return (CHWR)", Category = "Chilled Water", LayerName = "P-CHW-RET", Prefix = "CHWR", ColorIndex = 150 },
            new MepSystemDef { Name = "Condensate Drain (CD)", Category = "Condensate", LayerName = "P-COND-DRAIN", Prefix = "CD", ColorIndex = 3 }
        };

        public MepSystemDef GetActiveDuctSystem()
        {
            return DuctSystems.FirstOrDefault(s => string.Equals(s.Name, DuctSystemName, StringComparison.OrdinalIgnoreCase))
                   ?? DuctSystems[0];
        }

        public MepSystemDef GetActivePipeSystem()
        {
            return PipeSystems.FirstOrDefault(s => string.Equals(s.Name, PipeSystemName, StringComparison.OrdinalIgnoreCase))
                   ?? PipeSystems[0];
        }

        public double ComputeDuctBottomZMm()
        {
            double h = DuctShape == MepDuctShape.Round ? DuctDiaMm : DuctHeightMm;
            if (DuctElevRef == DuctElevRef.BOD) return DuctElevationMm;
            if (DuctElevRef == DuctElevRef.COD) return DuctElevationMm - h * 0.5;
            return DuctElevationMm - h;
        }

        public double ComputePipeCenterZMm(double odMm)
        {
            if (PipeElevRef == PipeElevRef.COP) return PipeElevationMm;
            if (PipeElevRef == PipeElevRef.BOP || PipeElevRef == PipeElevRef.IL) return PipeElevationMm + odMm * 0.5;
            return PipeElevationMm - odMm * 0.5;
        }

        public PipeMaterial ResolvePipeMaterialEnum()
        {
            string m = (PipeMaterialName ?? "").ToUpperInvariant();
            if (PipeCategory == "Fire Fighting") return PipeMaterial.SteelFire;
            if (m.Contains("PVC")) return PipeMaterial.PvcDrain;
            if (m.Contains("PPR")) return PipeMaterial.PprWater;
            if (m.Contains("HDPE")) return PipeMaterial.Hdpe;
            return PipeMaterial.SteelFire;
        }

        public double GetActivePipeOuterDiaMm()
        {
            return PipeCatalog.GetOuterDiameter(ResolvePipeMaterialEnum(), PipeNominalMm);
        }

        public string FormatDuctTag(double wMm, double hMm, MepDuctShape shape)
        {
            string sizeStr;
            if (SizeUnit == SizeUnitMode.Inches)
            {
                if (shape == MepDuctShape.Round) sizeStr = $"Ø{Math.Round(wMm / 25.4):0}\"";
                else sizeStr = $"{Math.Round(wMm / 25.4):0}\"×{Math.Round(hMm / 25.4):0}\"";
            }
            else
            {
                if (shape == MepDuctShape.Round) sizeStr = $"Ø{wMm:0}";
                else sizeStr = $"{wMm:0}×{hMm:0}";
            }

            var sys = GetActiveDuctSystem();
            string elevPart = ShowDuctElevOnTag ? $" · {DuctElevRef} {(DuctElevationMm >= 0 ? "+" : "")}{DuctElevationMm:0}" : "";
            string insPart = DuctInsulEnabled ? $" [{(DuctInsulPosition == DuctInsulPos.Outside ? "EXT" : "INT")} {DuctInsulThickMm:0}mm]" : "";
            return $"{sys.Prefix} {sizeStr}{elevPart}{insPart}";
        }

        public string FormatPipeTag(double dnMm, double elevMm, PipeElevRef eRef)
        {
            string sizeStr = SizeUnit == SizeUnitMode.Inches
                ? $"Ø{FormatInch(dnMm)}\""
                : $"Ø{dnMm:0}";
            var sys = GetActivePipeSystem();
            string elevPart = ShowPipeElevOnTag ? $" · {eRef} {(elevMm >= 0 ? "+" : "")}{elevMm:0}" : "";
            return $"{sys.Prefix} {sizeStr}{elevPart}";
        }

        private static string FormatInch(double mm)
        {
            double inch = mm / 25.4;
            if (Math.Abs(inch - 0.5) < 0.15) return "1/2";
            if (Math.Abs(inch - 0.75) < 0.15) return "3/4";
            if (Math.Abs(inch - 1.25) < 0.15) return "1-1/4";
            if (Math.Abs(inch - 1.5) < 0.15) return "1-1/2";
            if (Math.Abs(inch - 2.5) < 0.2) return "2-1/2";
            return Math.Round(inch).ToString("0", CultureInfo.InvariantCulture);
        }
    }

    public class MepBimElementData
    {
        public ObjectId EntityId { get; set; }
        public string Kind { get; set; }           // "DUCT", "PIPE", "FLEX", "BLOCK", "HANGER", "ARMOVER"
        public string SystemName { get; set; }
        public string Shape { get; set; }          // "RECT", "ROUND", "OVAL", "PIPE", "BOX"
        public string Material { get; set; }
        public string Spec { get; set; }           // Gauge or Schedule
        public double WidthMm { get; set; }        // or OD mm for pipes/round ducts
        public double HeightMm { get; set; }       // or OD mm
        public double StartZBottomMm { get; set; }
        public double EndZBottomMm { get; set; }
        public double InsulThickMm { get; set; }
        public string InsulPos { get; set; }
        public double SlopePct { get; set; }
        public Point3d StartPt { get; set; }
        public Point3d EndPt { get; set; }
        public bool IsArc { get; set; }
        public Point3d ArcCenter { get; set; }
        public double ArcRadius { get; set; }
        public double ArcStartAngle { get; set; }
        public double ArcEndAngle { get; set; }
        public short ColorIndex { get; set; }
        public string LayerName { get; set; }
        public double LengthMm => IsArc ? ComputeArcLen() : StartPt.DistanceTo(EndPt);
        private double ComputeArcLen()
        {
            double sw = ArcEndAngle - ArcStartAngle;
            while (sw <= 0.0) sw += Math.PI * 2.0;
            return ArcRadius * sw;
        }
        public double MinZMm => Math.Min(StartZBottomMm, EndZBottomMm);
        public double MaxZMm => Math.Max(StartZBottomMm, EndZBottomMm) + HeightMm;
    }


    /// <summary>
    /// تعريف الكائن الذكي الموحد (Smart Parametric MEP Object Definition) المحفوظ داخل كل BlockReference
    /// </summary>
    public class SmartMepDef
    {
        public const string SmartAppName = "MEP_SMART_DEF";

        public string Kind { get; set; }           // "DUCT", "DUCT_ELBOW", "DUCT_REDUCER", "PIPE", "PIPE_ELBOW", "PIPE_REDUCER", "FLEX", "RISER"
        public string SystemName { get; set; }
        public string Prefix { get; set; }
        public string Shape { get; set; }          // "RECT", "ROUND", "OVAL", "PIPE"
        public string Material { get; set; }
        public string Spec { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public double LengthDrw { get; set; }      // Straight length in drawing units (or ArcRadius for Elbows)
        public double StartZBottomMm { get; set; }
        public double EndZBottomMm { get; set; }
        public double InsulThickMm { get; set; }
        public string InsulPos { get; set; }       // "NONE", "OUTSIDE", "INSIDE"
        public double SlopePct { get; set; }
        public short ColorIndex { get; set; }
        public string LayerName { get; set; }
        public int Flags { get; set; }             // bit0=StartFlange, bit1=EndFlange, bit2=ShowTag, bit3=ShowElev, bit4=PipeDoubleLine, bit5=IsSloped
        public string ExtraData { get; set; }      // Elbow: "RC:SWEEP_RAD:IS_CCW" | Reducer: "oldW:oldH:newW:newH:align" | Pipe: "DN:IL_STEP:START_DISP:END_DISP:EREF"

        public bool HasStartFlange { get => (Flags & 1) != 0; set => Flags = value ? (Flags | 1) : (Flags & ~1); }
        public bool HasEndFlange { get => (Flags & 2) != 0; set => Flags = value ? (Flags | 2) : (Flags & ~2); }
        public bool ShowTag { get => (Flags & 4) != 0; set => Flags = value ? (Flags | 4) : (Flags & ~4); }
        public bool ShowElev { get => (Flags & 8) != 0; set => Flags = value ? (Flags | 8) : (Flags & ~8); }
        public bool PipeDoubleLine { get => (Flags & 16) != 0; set => Flags = value ? (Flags | 16) : (Flags & ~16); }
        public bool IsSloped { get => (Flags & 32) != 0; set => Flags = value ? (Flags | 32) : (Flags & ~32); }

        public bool IsStraightDuct => Kind == "DUCT";
        public bool IsStraightPipe => Kind == "PIPE";
        public bool IsFlex => Kind == "FLEX";
        public bool IsElbow => Kind == "DUCT_ELBOW" || Kind == "PIPE_ELBOW";
        public bool IsReducer => Kind == "DUCT_REDUCER" || Kind == "PIPE_REDUCER";

        public static void EnsureRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(SmartAppName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = SmartAppName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        public void AttachTo(Transaction tr, Database db, Entity ent)
        {
            EnsureRegApp(tr, db);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, SmartAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Kind ?? "DUCT"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, SystemName ?? "Supply Air"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Prefix ?? "SA"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Shape ?? "RECT"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Material ?? "Galvanized Steel"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, Spec ?? "GA24"),
                new TypedValue((int)DxfCode.ExtendedDataReal, WidthMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, HeightMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, LengthDrw),
                new TypedValue((int)DxfCode.ExtendedDataReal, StartZBottomMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, EndZBottomMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, InsulThickMm),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, InsulPos ?? "NONE"),
                new TypedValue((int)DxfCode.ExtendedDataReal, SlopePct),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, ColorIndex),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, LayerName ?? "M-DUCT-SUP"),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, Flags),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, ExtraData ?? "")))
            {
                ent.XData = rb;
            }
        }

        public static bool TryRead(Entity ent, out SmartMepDef def)
        {
            def = null;
            if (ent == null) return false;
            try
            {
                using (ResultBuffer rb = ent.GetXDataForApplication(SmartAppName))
                {
                    if (rb == null) return false;
                    TypedValue[] v = rb.AsArray();
                    if (v.Length < 19) return false;
                    def = new SmartMepDef
                    {
                        Kind = v[1].Value?.ToString() ?? "DUCT",
                        SystemName = v[2].Value?.ToString() ?? "Supply Air",
                        Prefix = v[3].Value?.ToString() ?? "SA",
                        Shape = v[4].Value?.ToString() ?? "RECT",
                        Material = v[5].Value?.ToString() ?? "",
                        Spec = v[6].Value?.ToString() ?? "",
                        WidthMm = Convert.ToDouble(v[7].Value),
                        HeightMm = Convert.ToDouble(v[8].Value),
                        LengthDrw = Convert.ToDouble(v[9].Value),
                        StartZBottomMm = Convert.ToDouble(v[10].Value),
                        EndZBottomMm = Convert.ToDouble(v[11].Value),
                        InsulThickMm = Convert.ToDouble(v[12].Value),
                        InsulPos = v[13].Value?.ToString() ?? "NONE",
                        SlopePct = Convert.ToDouble(v[14].Value),
                        ColorIndex = Convert.ToInt16(v[15].Value),
                        LayerName = v[16].Value?.ToString() ?? ent.Layer ?? "0",
                        Flags = Convert.ToInt32(v[17].Value),
                        ExtraData = v[18].Value?.ToString() ?? ""
                    };
                    return true;
                }
            }
            catch { return false; }
        }

        public Point3d GetWorldStart(BlockReference br) => new Point3d(br.Position.X, br.Position.Y, 0.0);

        public Vector3d GetWorldDir(BlockReference br) => new Vector3d(Math.Cos(br.Rotation), Math.Sin(br.Rotation), 0.0);

        public Point3d GetWorldEnd(BlockReference br)
        {
            Point3d s = GetWorldStart(br);
            if (IsElbow && TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw))
            {
                Vector3d d1 = GetWorldDir(br);
                Vector3d inw = isCcw ? new Vector3d(-d1.Y, d1.X, 0.0) : new Vector3d(d1.Y, -d1.X, 0.0);
                Point3d ctr = s + inw * rc;
                Vector3d v1 = s - ctr;
                double a1 = Math.Atan2(v1.Y, v1.X);
                double a2 = isCcw ? (a1 + sweepRad) : (a1 - sweepRad);
                return new Point3d(ctr.X + rc * Math.Cos(a2), ctr.Y + rc * Math.Sin(a2), 0.0);
            }
            if (IsReducer && Kind == "DUCT_REDUCER" && TryParseDuctReducerParams(out double oW, out _, out double nW, out _, out int alignInt))
            {
                double sc = MepFlowSettings.Current.MmToDrawing;
                Vector3d d = GetWorldDir(br);
                Vector3d perp = new Vector3d(-d.Y, d.X, 0.0);
                double shift = 0.0;
                if (alignInt == 1) shift = (oW - nW) * 0.5 * sc;
                else if (alignInt == 2) shift = -(oW - nW) * 0.5 * sc;
                return s + d * LengthDrw + perp * shift;
            }
            return s + GetWorldDir(br) * LengthDrw;
        }

        public Point3d GetWorldArcMid(BlockReference br)
        {
            Point3d s = GetWorldStart(br);
            if (IsElbow && TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw))
            {
                Vector3d d1 = GetWorldDir(br);
                Vector3d inw = isCcw ? new Vector3d(-d1.Y, d1.X, 0.0) : new Vector3d(d1.Y, -d1.X, 0.0);
                Point3d ctr = s + inw * rc;
                Vector3d v1 = s - ctr;
                double a1 = Math.Atan2(v1.Y, v1.X);
                double aMid = isCcw ? (a1 + sweepRad * 0.5) : (a1 - sweepRad * 0.5);
                return new Point3d(ctr.X + rc * Math.Cos(aMid), ctr.Y + rc * Math.Sin(aMid), 0.0);
            }
            Point3d e = GetWorldEnd(br);
            return s + (e - s) * 0.5;
        }

        public Vector3d GetWorldExitDir(BlockReference br)
        {
            if (IsElbow && TryParseElbowParams(out _, out double sweepRad, out bool isCcw))
            {
                double rot2 = isCcw ? (br.Rotation + sweepRad) : (br.Rotation - sweepRad);
                return new Vector3d(Math.Cos(rot2), Math.Sin(rot2), 0.0);
            }
            return GetWorldDir(br);
        }

        public bool TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw)
        {
            rc = LengthDrw; sweepRad = Math.PI * 0.5; isCcw = true;
            if (string.IsNullOrEmpty(ExtraData)) return false;
            var p = ExtraData.Split(':');
            if (p.Length < 3) return false;
            if (!double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out rc)) return false;
            if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out sweepRad)) return false;
            isCcw = p[2] == "1";
            return rc > 1e-3 && sweepRad > 1e-3;
        }

        public bool TryParseDuctReducerParams(out double oldW, out double oldH, out double newW, out double newH, out int alignInt)
        {
            oldW = WidthMm; oldH = HeightMm; newW = WidthMm; newH = HeightMm; alignInt = 0;
            if (string.IsNullOrEmpty(ExtraData)) return false;
            var p = ExtraData.Split(':');
            if (p.Length < 5) return false;
            bool ok = double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out oldW)
                   && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out oldH)
                   && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out newW)
                   && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out newH)
                   && int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out alignInt);
            return ok;
        }

        public bool TryParsePipeReducerParams(out double oldOd, out double newOd)
        {
            oldOd = WidthMm; newOd = WidthMm;
            if (string.IsNullOrEmpty(ExtraData)) return false;
            var p = ExtraData.Split(':');
            if (p.Length < 2) return false;
            return double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out oldOd)
                && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out newOd);
        }

        public bool TryParsePipeExtra(out double dnMm, out double ilStepM, out double startDispElev, out double endDispElev, out int eRefInt)
        {
            dnMm = WidthMm; ilStepM = 5.0; startDispElev = StartZBottomMm; endDispElev = EndZBottomMm; eRefInt = 0;
            if (string.IsNullOrEmpty(ExtraData)) return false;
            var p = ExtraData.Split(':');
            if (p.Length < 5) return false;
            return double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out dnMm)
                && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ilStepM)
                && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out startDispElev)
                && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out endDispElev)
                && int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out eRefInt);
        }
    }

    /// <summary>
    /// محرك حفظ وقراءة بيانات الـ BIM الكاملة (`MEP_FLOW_BIM`) مع دعم قراءة البيانات القديمة (`HVAC_DUCT_APP`, `HVAC_PIPE_APP`)
    /// </summary>
    public static class MepFlowXDataHelper
    {
        public const string BimAppName = "MEP_FLOW_BIM";
        public const string Layer3DModel = "MEP-3D-MODEL";
        public const string Layer3DClash = "MEP-3D-CLASH";
        public const string LayerFlexDuct = "M-DUCT-FLEX";
        public const string LayerHangerDuct = "M-HANGER-DUCT";
        public const string LayerHangerPipe = "P-HANGER-PIPE";

        public static void EnsureLayer(Transaction tr, Database db, string layerName, short colorIdx)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return;
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static void EnsureRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(BimAppName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = BimAppName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        public static void AttachBimData(
            Transaction tr, Database db, Entity ent,
            string kind, string systemName, string shape, string material, string spec,
            double widthMm, double heightMm, double startZBottomMm, double endZBottomMm,
            double insulThickMm, string insulPos, double slopePct, short colorIndex)
        {
            EnsureRegApp(tr, db);
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, BimAppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, kind ?? "DUCT"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, systemName ?? "Supply Air"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, shape ?? "RECT"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, material ?? "Galvanized Steel"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, spec ?? "GA24"),
                new TypedValue((int)DxfCode.ExtendedDataReal, widthMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, heightMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, startZBottomMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, endZBottomMm),
                new TypedValue((int)DxfCode.ExtendedDataReal, insulThickMm),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, insulPos ?? "NONE"),
                new TypedValue((int)DxfCode.ExtendedDataReal, slopePct),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, colorIndex)))
            {
                ent.XData = rb;
            }
        }

        public static bool TryReadBimData(Transaction tr, Database db, ObjectId oid, out MepBimElementData data)
        {
            data = null;
            if (oid.IsNull || oid.IsErased) return false;
            Entity ent = tr.GetObject(oid, OpenMode.ForRead) as Entity;
            if (ent == null) return false;

            // 0. قراءة الكائنات الذكية الجديدة (Smart Parametric BlockReference — v14.0+)
            if (ent is BlockReference smartBr && SmartMepDef.TryRead(smartBr, out SmartMepDef sd))
            {
                Point3d ws = sd.GetWorldStart(smartBr);
                Point3d we = sd.GetWorldEnd(smartBr);
                bool isArc = false;
                Point3d arcCtr = Point3d.Origin;
                double arcRad = 0.0, arcSa = 0.0, arcEa = 0.0;

                if (sd.IsElbow && sd.TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw))
                {
                    isArc = true;
                    arcRad = rc;
                    Vector3d d1 = sd.GetWorldDir(smartBr);
                    Vector3d inw = isCcw ? new Vector3d(-d1.Y, d1.X, 0.0) : new Vector3d(d1.Y, -d1.X, 0.0);
                    arcCtr = ws + inw * rc;
                    Vector3d v1 = ws - arcCtr;
                    Vector3d v2 = we - arcCtr;
                    double phi1 = Math.Atan2(v1.Y, v1.X); if (phi1 < 0) phi1 += Math.PI * 2.0;
                    double phi2 = Math.Atan2(v2.Y, v2.X); if (phi2 < 0) phi2 += Math.PI * 2.0;
                    arcSa = isCcw ? phi1 : phi2;
                    arcEa = isCcw ? phi2 : phi1;
                }

                string specVal = sd.Spec;
                if (sd.Kind == "DUCT_REDUCER" && !string.IsNullOrEmpty(sd.ExtraData))
                    specVal = "REDUCER:" + sd.ExtraData;
                else if (sd.Kind == "PIPE_REDUCER" && !string.IsNullOrEmpty(sd.ExtraData))
                    specVal = "REDUCER:" + sd.ExtraData;

                data = new MepBimElementData
                {
                    EntityId = oid,
                    Kind = sd.Kind,
                    SystemName = sd.SystemName,
                    Shape = sd.Shape,
                    Material = sd.Material,
                    Spec = specVal,
                    WidthMm = sd.WidthMm,
                    HeightMm = sd.HeightMm,
                    StartZBottomMm = sd.StartZBottomMm,
                    EndZBottomMm = sd.EndZBottomMm,
                    InsulThickMm = sd.InsulThickMm,
                    InsulPos = sd.InsulPos,
                    SlopePct = sd.SlopePct,
                    ColorIndex = sd.ColorIndex,
                    StartPt = ws,
                    EndPt = we,
                    IsArc = isArc,
                    ArcCenter = arcCtr,
                    ArcRadius = arcRad,
                    ArcStartAngle = arcSa,
                    ArcEndAngle = arcEa,
                    LayerName = sd.LayerName
                };
                return true;
            }

            // 1. محاولة القراءة من طبقة بيانات MEP FLOW الجديدة
            using (ResultBuffer rb = ent.GetXDataForApplication(BimAppName))
            {
                if (rb != null)
                {
                    TypedValue[] v = rb.AsArray();
                    if (v.Length >= 14)
                    {
                        Point3d p1 = Point3d.Origin, p2 = Point3d.Origin;
                        bool isArc = false;
                        Point3d arcCenter = Point3d.Origin;
                        double arcRad = 0.0, arcSa = 0.0, arcEa = 0.0;

                        if (ent is AcadLine ln) { p1 = ln.StartPoint; p2 = ln.EndPoint; }
                        else if (ent is Arc arc)
                        {
                            isArc = true;
                            p1 = arc.StartPoint;
                            p2 = arc.EndPoint;
                            arcCenter = arc.Center;
                            arcRad = arc.Radius;
                            arcSa = arc.StartAngle;
                            arcEa = arc.EndAngle;
                        }
                        else if (ent is Circle cir) { p1 = cir.Center; p2 = cir.Center; }
                        else if (ent is DbPolyline pl && pl.NumberOfVertices >= 2) { p1 = pl.StartPoint; p2 = pl.EndPoint; }
                        else if (ent is BlockReference br) { p1 = br.Position; p2 = br.Position; }
                        else return false;

                        data = new MepBimElementData
                        {
                            EntityId = oid,
                            Kind = v[1].Value?.ToString() ?? "DUCT",
                            SystemName = v[2].Value?.ToString() ?? "Supply Air",
                            Shape = v[3].Value?.ToString() ?? "RECT",
                            Material = v[4].Value?.ToString() ?? "",
                            Spec = v[5].Value?.ToString() ?? "",
                            WidthMm = Convert.ToDouble(v[6].Value),
                            HeightMm = Convert.ToDouble(v[7].Value),
                            StartZBottomMm = Convert.ToDouble(v[8].Value),
                            EndZBottomMm = Convert.ToDouble(v[9].Value),
                            InsulThickMm = Convert.ToDouble(v[10].Value),
                            InsulPos = v[11].Value?.ToString() ?? "NONE",
                            SlopePct = Convert.ToDouble(v[12].Value),
                            ColorIndex = Convert.ToInt16(v[13].Value),
                            StartPt = p1,
                            EndPt = p2,
                            IsArc = isArc,
                            ArcCenter = arcCenter,
                            ArcRadius = arcRad,
                            ArcStartAngle = arcSa,
                            ArcEndAngle = arcEa,
                            LayerName = ent.Layer ?? "0"
                        };
                        return true;
                    }
                }
            }

            // 2. قراءة الدكتات القديمة (HVAC_DUCT_APP) على خط المنتصف فقط لمنع التكرار
            if (ent is AcadLine clDuct && DuctXDataHelper.TryReadDuctData(tr, db, oid, out MainDuctMetadata dm) && dm.CenterLineId == oid)
            {
                var sm = SmacnaGaugeCalculator.Calculate(dm.Width, dm.Height, MepDuctShape.Rectangular, "±1 in.wg", "Galvanized Steel");
                data = new MepBimElementData
                {
                    EntityId = oid,
                    Kind = "DUCT",
                    SystemName = GuessSystemFromLayer(ent.Layer, "Supply Air"),
                    Shape = "RECT",
                    Material = "Galvanized Steel",
                    Spec = $"GA{sm.GaugeNumber}",
                    WidthMm = dm.Width,
                    HeightMm = dm.Height,
                    StartZBottomMm = dm.Bop,
                    EndZBottomMm = dm.Bop,
                    InsulThickMm = 0.0,
                    InsulPos = "NONE",
                    SlopePct = 0.0,
                    StartPt = clDuct.StartPoint,
                    EndPt = clDuct.EndPoint,
                    ColorIndex = 5,
                    LayerName = ent.Layer ?? "M-DUCT-CL"
                };
                return true;
            }

            // 3. قراءة المواسير القديمة (HVAC_PIPE_APP) على خط المنتصف فقط
            if ((ent is AcadLine || ent is DbPolyline) && PipeXDataHelper.TryReadPipeData(tr, db, oid, out MainPipeMetadata pm) && pm.CenterLineId == oid)
            {
                double od = pm.OuterDiameter > 5.0 ? pm.OuterDiameter : PipeCatalog.GetOuterDiameter(pm.Material, pm.NominalSize);
                double lenM = pm.AxisStart.DistanceTo(pm.AxisEnd) / 1000.0;
                double dropMm = pm.SlopePercent > 0.0 ? lenM * pm.SlopePercent * 10.0 : 0.0;
                double zStartBot = pm.Elevation - od * 0.5;
                data = new MepBimElementData
                {
                    EntityId = oid,
                    Kind = "PIPE",
                    SystemName = string.IsNullOrWhiteSpace(pm.SubSystem) ? pm.Material.ToString() : pm.SubSystem,
                    Shape = "PIPE",
                    Material = pm.Material.ToString(),
                    Spec = $"DN{pm.NominalSize:0}",
                    WidthMm = od,
                    HeightMm = od,
                    StartZBottomMm = zStartBot,
                    EndZBottomMm = zStartBot - dropMm,
                    InsulThickMm = 0.0,
                    InsulPos = "NONE",
                    SlopePct = pm.SlopePercent,
                    StartPt = pm.AxisStart,
                    EndPt = pm.AxisEnd,
                    ColorIndex = pm.Material == PipeMaterial.SteelFire ? (short)1 : (pm.Material == PipeMaterial.PvcDrain ? (short)6 : (short)4),
                    LayerName = ent.Layer ?? "P-PIPE-CL"
                };
                return true;
            }

            return false;
        }

        private static string GuessSystemFromLayer(string layer, string fallback)
        {
            string u = (layer ?? "").ToUpperInvariant();
            if (u.Contains("RET")) return "Return Air";
            if (u.Contains("EXH")) return "Exhaust Air";
            if (u.Contains("FA") || u.Contains("FRESH")) return "Fresh Air";
            if (u.Contains("SMK") || u.Contains("SMOKE")) return "Smoke Extract";
            return fallback;
        }
    }

    // =========================================================================
    // نافذة المسلوب المرئية (Visual Duct Reducer Dialog — Plan & Section Alignment)
    // =========================================================================
    public class VisualDuctReducerDialog : Window
    {
        private readonly TextBox _txtNewW;
        private readonly TextBox _txtNewH;
        private readonly Border[] _planCards = new Border[3];
        private readonly Border[] _secCards = new Border[3];

        public double NewWidthMm { get; private set; }
        public double NewHeightMm { get; private set; }
        public ReducerPlanAlign PlanAlign { get; private set; } = ReducerPlanAlign.Concentric;
        public ReducerSectionAlign SectionAlign { get; private set; } = ReducerSectionAlign.StraightBottom;

        public VisualDuctReducerDialog(double curW, double curH, MepDuctShape shape)
        {
            Title = "Change Duct Size / Visual Reducer (تغيير مقاس الصاج والمسلوب)";
            Width = 510;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 28, 36));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = "Change Size — Visual Reducer Alignment (المسقط الأفقي والقطاع الرأسي)",
                FontSize = 14.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 215, 255)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var dimGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            dimGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dimGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            dimGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _txtNewW = MakeInput(curW.ToString("0", CultureInfo.InvariantCulture));
            _txtNewH = MakeInput(curH.ToString("0", CultureInfo.InvariantCulture));

            var spW = new StackPanel();
            spW.Children.Add(new TextBlock { Text = shape == MepDuctShape.Round ? "New Diameter (mm):" : "New Width W (mm):", FontSize = 11.5, Foreground = WpfBrushes.LightGray });
            spW.Children.Add(_txtNewW);
            Grid.SetColumn(spW, 0);
            dimGrid.Children.Add(spW);

            var spH = new StackPanel { Visibility = shape == MepDuctShape.Round ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible };
            spH.Children.Add(new TextBlock { Text = "New Height H (mm):", FontSize = 11.5, Foreground = WpfBrushes.LightGray });
            spH.Children.Add(_txtNewH);
            Grid.SetColumn(spH, 2);
            dimGrid.Children.Add(spH);
            root.Children.Add(dimGrid);

            root.Children.Add(new TextBlock { Text = "Plan Alignment (اتجاه المسلوب في المسقط الأفقي):", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) });
            var planRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
            string[] planTitles = { "Concentric\n(متماثل)", "Straight Left\n(مستقيم يسار)", "Straight Right\n(مستقيم يمين)" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                _planCards[i] = BuildReducerCard(planTitles[i], isPlan: true, mode: i, () => SelectPlan(idx));
                planRow.Children.Add(_planCards[i]);
            }
            root.Children.Add(planRow);

            root.Children.Add(new TextBlock { Text = "Section Alignment (القطاع الرأسي — الحفاظ على المنسوب):", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) });
            var secRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 14) };
            string[] secTitles = { "Straight Top\n(ثبات TOD)", "Concentric\n(ثبات COD)", "Straight Bottom\n(ثبات BOD)" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                _secCards[i] = BuildReducerCard(secTitles[i], isPlan: false, mode: i, () => SelectSection(idx));
                secRow.Children.Add(_secCards[i]);
            }
            root.Children.Add(secRow);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button
            {
                Content = "Apply Size & Reducer (تطبيق)", Width = 195, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 148, 205)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) =>
            {
                NewWidthMm = ParsePos(_txtNewW.Text, curW);
                NewHeightMm = shape == MepDuctShape.Round ? NewWidthMm : ParsePos(_txtNewH.Text, curH);
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 80, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(70, 76, 86)), Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            root.Children.Add(btnRow);

            Content = root;
            SelectPlan(0);
            SelectSection(2);
        }

        private Border BuildReducerCard(string caption, bool isPlan, int mode, Action onClick)
        {
            var cnv = new Canvas { Width = 96, Height = 46, Margin = new Thickness(0, 4, 0, 4) };
            var stroke = new WpfSolidColorBrush(WpfColor.FromRgb(110, 215, 255));
            var fill = new WpfSolidColorBrush(WpfColor.FromArgb(45, 70, 175, 255));

            // رسم شكل المسلوب التوضيحي داخل الـ Canvas
            double y1Top = 6, y1Bot = 40;
            double y2Top, y2Bot;
            if (mode == 0) { y2Top = isPlan ? 14 : 6; y2Bot = isPlan ? 32 : 24; }
            else if (mode == 1) { y2Top = isPlan ? 6 : 14; y2Bot = isPlan ? 24 : 32; }
            else { y2Top = 22; y2Bot = 40; }

            var poly = new WpfPolygon
            {
                Stroke = stroke, StrokeThickness = 1.6, Fill = fill,
                Points = new PointCollection
                {
                    new System.Windows.Point(8, y1Top), new System.Windows.Point(34, y1Top),
                    new System.Windows.Point(62, y2Top), new System.Windows.Point(88, y2Top),
                    new System.Windows.Point(88, y2Bot), new System.Windows.Point(62, y2Bot),
                    new System.Windows.Point(34, y1Bot), new System.Windows.Point(8, y1Bot)
                }
            };
            cnv.Children.Add(poly);

            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(cnv);
            sp.Children.Add(new TextBlock
            {
                Text = caption, FontSize = 11, TextAlignment = System.Windows.TextAlignment.Center,
                Foreground = WpfBrushes.White
            });

            var card = new Border
            {
                Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(6),
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 38, 48)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92)),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = sp
            };
            card.MouseLeftButtonUp += (s, e) => onClick();
            return card;
        }

        private void SelectPlan(int idx)
        {
            PlanAlign = (ReducerPlanAlign)idx;
            for (int i = 0; i < 3; i++)
            {
                _planCards[i].BorderBrush = new WpfSolidColorBrush(i == idx ? WpfColor.FromRgb(60, 195, 255) : WpfColor.FromRgb(65, 75, 92));
                _planCards[i].Background = new WpfSolidColorBrush(i == idx ? WpfColor.FromRgb(34, 58, 82) : WpfColor.FromRgb(32, 38, 48));
            }
        }

        private void SelectSection(int idx)
        {
            SectionAlign = (ReducerSectionAlign)idx;
            for (int i = 0; i < 3; i++)
            {
                _secCards[i].BorderBrush = new WpfSolidColorBrush(i == idx ? WpfColor.FromRgb(85, 235, 165) : WpfColor.FromRgb(65, 75, 92));
                _secCards[i].Background = new WpfSolidColorBrush(i == idx ? WpfColor.FromRgb(30, 62, 52) : WpfColor.FromRgb(32, 38, 48));
            }
        }

        private static TextBox MakeInput(string v) => new TextBox
        {
            Text = v, Height = 27, Margin = new Thickness(0, 3, 0, 0), Padding = new Thickness(6, 3, 6, 3),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 92, 110))
        };

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 50.0) ? v : fb;
    }

    // =========================================================================
    // نافذة توصيل الرشاش بالماسورة (Sprinkler Armover / Drop Tee / On-Pipe Dialog)
    // =========================================================================
    public class SprinklerArmoverDialog : Window
    {
        private readonly ComboBox _cmbType;
        private readonly TextBox _txtCeilingElv;
        private readonly TextBox _txtRiserNipple;
        private readonly TextBox _txtArmLen;
        private readonly TextBox _txtDropDn;

        public SpkConnType ConnType { get; private set; } = SpkConnType.Armover;
        public double CeilingElevMm { get; private set; } = 2800.0;
        public double RiserNippleMm { get; private set; } = 150.0;
        public double ArmLengthMm { get; private set; } = 600.0;
        public double DropDnMm { get; private set; } = 25.0;

        public SprinklerArmoverDialog(double pipeElevMm)
        {
            Title = "Sprinkler Connection to Pipe (توصيل الرشاش بالماسورة — 2D & 3D)";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(24, 28, 36));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = $"Sprinkler-to-Pipe Connection (Pipe COP = +{pipeElevMm:0} mm)",
                FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(255, 115, 115)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int r = 0;
            _cmbType = new ComboBox { Height = 26 };
            _cmbType.Items.Add("Drop Tee (نازل مباشر من الماسورة)");
            _cmbType.Items.Add("Armover (Riser Nipple + Arm + Drop — NFPA 13)");
            _cmbType.Items.Add("Direct On Pipe (رشاش علوي/مباشر على الماسورة)");
            _cmbType.SelectedIndex = 1;
            AddRow(g, r++, "Connection Style (طريقة التوصيل):", _cmbType);

            _txtCeilingElv = MakeBox(Math.Max(2200.0, pipeElevMm - 400.0).ToString("0", CultureInfo.InvariantCulture));
            AddRow(g, r++, "False Ceiling Elevation (mm):", _txtCeilingElv);

            _txtRiserNipple = MakeBox("150");
            AddRow(g, r++, "Riser Nipple Height (mm):", _txtRiserNipple);

            _txtArmLen = MakeBox("600");
            AddRow(g, r++, "Armover Length (mm):", _txtArmLen);

            _txtDropDn = MakeBox("25");
            AddRow(g, r++, "Drop Pipe Diameter DN (mm):", _txtDropDn);

            root.Children.Add(g);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button
            {
                Content = "Place Connected Sprinkler", Width = 185, Height = 34, Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(205, 48, 48)), Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) =>
            {
                ConnType = (SpkConnType)Math.Max(0, _cmbType.SelectedIndex);
                CeilingElevMm = ParseVal(_txtCeilingElv.Text, pipeElevMm - 400.0);
                RiserNippleMm = ParseVal(_txtRiserNipple.Text, 150.0);
                ArmLengthMm = ParseVal(_txtArmLen.Text, 600.0);
                DropDnMm = ParseVal(_txtDropDn.Text, 25.0);
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 80, Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(70, 76, 86)), Foreground = WpfBrushes.White,
                BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            row.Children.Add(btnOk); row.Children.Add(btnCancel);
            root.Children.Add(row);
            Content = root;
        }

        private static void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.8, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private static TextBox MakeBox(string v) => new TextBox
        {
            Text = v, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(80, 92, 110))
        };

        private static double ParseVal(string t, double fb) =>
            double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fb;
    }
}
