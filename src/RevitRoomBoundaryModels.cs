using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// أسماء الطبقات القياسية لمحرك حدود الغرف بأسلوب الريفت (Revit-Style Room Boundary Engine)
    /// </summary>
    public static class RoomBoundaryLayers
    {
        public const string SeparationLine = "A-ROOM-SEPARATION";
        public const string RoomBoundary = "A-ROOM-BOUNDARY";
        public const string DoorDetected = "A-DOOR-DETECTED";
        public const string RoomTag = "A-ROOM-TAG";
        public const string OriginalBackup = "ARCH-ORIGINAL-BACKUP";
        public const string RoomXDataApp = "REVIT_ROOM_APP";
    }

    public enum RoomUnitOverride
    {
        Auto = 0,
        Millimeters = 1,
        Centimeters = 2,
        Meters = 3
    }

    public enum PlanarSegmentKind
    {
        Wall = 0,
        VirtualDoorBridge = 1,
        RoomSeparation = 2
    }

    /// <summary>
    /// سياق وحدات الرسم الذكي — يتكيّف تلقائياً مع INSUNITS (mm / cm / m / inch / feet)
    /// أو يقدّر الوحدة هندسياً بدقة إذا كانت اللوحة Unitless حتى لا يُحسب 2400mm كأنه 2400m أبداً!
    /// </summary>
    public class DrawingUnitContext
    {
        /// <summary>عدد الملليمترات في وحدة رسم واحدة (mm=1, cm=10, m=1000, in=25.4, ft=304.8)</summary>
        public double MmPerDrawingUnit { get; private set; } = 1.0;

        /// <summary>عدد وحدات الرسم في المتر الواحد (mm=1000, cm=100, m=1)</summary>
        public double DrawingUnitsPerMeter => 1000.0 / MmPerDrawingUnit;

        public string UnitLabel { get; private set; } = "mm";
        public bool WasAutoInferred { get; private set; }

        public double MmToDrw(double mm) => mm / MmPerDrawingUnit;
        public double DrwToMm(double drw) => drw * MmPerDrawingUnit;
        public double MetersToDrw(double meters) => (meters * 1000.0) / MmPerDrawingUnit;
        public double DrwToMeters(double drw) => (drw * MmPerDrawingUnit) / 1000.0;
        public double DrwAreaToM2(double areaDrw2) => areaDrw2 * (MmPerDrawingUnit * MmPerDrawingUnit) / 1000000.0;
        public double M2ToDrwArea(double areaM2) => areaM2 * 1000000.0 / (MmPerDrawingUnit * MmPerDrawingUnit);

        public static DrawingUnitContext FromMmPerUnit(double mmPerDrawingUnit, string label = null)
        {
            double m = mmPerDrawingUnit > 1e-6 ? mmPerDrawingUnit : 1.0;
            string lbl = !string.IsNullOrWhiteSpace(label)
                ? label
                : (Math.Abs(m - 1000.0) < 1.0 ? "m" : (Math.Abs(m - 10.0) < 0.5 ? "cm" : "mm"));
            return new DrawingUnitContext { MmPerDrawingUnit = m, UnitLabel = lbl };
        }

        public static DrawingUnitContext Resolve(
            Database db,
            RoomUnitOverride unitOverride,
            double? sampleSpanDrw = null,
            double? medianDoorArcRadiusDrw = null)
        {
            if (unitOverride == RoomUnitOverride.Millimeters)
                return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm" };
            if (unitOverride == RoomUnitOverride.Centimeters)
                return new DrawingUnitContext { MmPerDrawingUnit = 10.0, UnitLabel = "cm" };
            if (unitOverride == RoomUnitOverride.Meters)
                return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m" };

            double span = (sampleSpanDrw.HasValue && sampleSpanDrw.Value > 1e-3) ? sampleSpanDrw.Value : 0.0;

            if (db != null)
            {
                switch (db.Insunits)
                {
                    case UnitsValue.Millimeters:
                        // فحص هندسي: إذا كان البوليلاين 1.5 إلى 350 وحدة فقط مع INSUNITS=mm فالرسم الفعلي بالمتر!
                        if (span >= 1.5 && span <= 350.0)
                            return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m (Auto-Fix from mm)", WasAutoInferred = true };
                        return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (INSUNITS)" };

                    case UnitsValue.Centimeters:
                        if (span > 50000.0)
                            return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Auto-Fix from cm)", WasAutoInferred = true };
                        if (span >= 1.5 && span < 150.0)
                            return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m (Auto-Fix from cm)", WasAutoInferred = true };
                        return new DrawingUnitContext { MmPerDrawingUnit = 10.0, UnitLabel = "cm (INSUNITS)" };

                    case UnitsValue.Meters:
                        // فحص هندسي حاسم: إذا كانت اللوحة INSUNITS=Meters لكن البوليلاين > 1500 وحدة (مثلاً 10,000 أو 100,000) فالرسم بالملليمتر وليس بالكيلومتر!
                        if (span > 1500.0)
                            return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Auto-Fix from m)", WasAutoInferred = true };
                        return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m (INSUNITS)" };

                    case UnitsValue.Inches:
                        return new DrawingUnitContext { MmPerDrawingUnit = 25.4, UnitLabel = "in (INSUNITS)" };
                    case UnitsValue.Feet:
                        return new DrawingUnitContext { MmPerDrawingUnit = 304.8, UnitLabel = "ft (INSUNITS)" };
                }
            }

            // للوحات Unitless: الاستدلال أولاً من أنصاف أقطار أقواس الأبواب (أدق مقياس معماري: 0.6..1.8m)
            if (medianDoorArcRadiusDrw.HasValue && medianDoorArcRadiusDrw.Value > 1e-4)
            {
                double r = medianDoorArcRadiusDrw.Value;
                if (r >= 0.45 && r <= 2.4)
                    return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m (Auto)", WasAutoInferred = true };
                if (r >= 45.0 && r <= 240.0)
                    return new DrawingUnitContext { MmPerDrawingUnit = 10.0, UnitLabel = "cm (Auto)", WasAutoInferred = true };
                if (r >= 450.0 && r <= 2400.0)
                    return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Auto)", WasAutoInferred = true };
            }

            // ثم الاستدلال من الأبعاد الكلية لمسقط المبنى أو الـ Polyline
            if (span > 1e-3)
            {
                if (span >= 1.5 && span <= 400.0)
                    return new DrawingUnitContext { MmPerDrawingUnit = 1000.0, UnitLabel = "m (Auto)", WasAutoInferred = true };
                if (span >= 1500.0)
                    return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Auto)", WasAutoInferred = true };
                if (span > 400.0 && span < 1500.0)
                {
                    if (MepFlowSettings.Current != null && MepFlowSettings.Current.ArchUnit == ArchUnitMode.Centimeters)
                        return new DrawingUnitContext { MmPerDrawingUnit = 10.0, UnitLabel = "cm (Auto)", WasAutoInferred = true };
                    return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Auto)", WasAutoInferred = true };
                }
            }

            return new DrawingUnitContext { MmPerDrawingUnit = 1.0, UnitLabel = "mm (Default)", WasAutoInferred = true };
        }
    }

    /// <summary>
    /// الإعدادات الحية لمحرك حدود الغرف بأسلوب الريفت (مشتركة بين الأوامر والواجهة)
    /// </summary>
    public class RevitRoomSettings
    {
        public static RevitRoomSettings Current { get; } = new RevitRoomSettings();

        public string RoomPrefix { get; set; } = "RM-";
        public int StartNumber { get; set; } = 1;
        public double MinRoomAreaM2 { get; set; } = 1.5;
        public double MinInscribedRadiusM { get; set; } = 0.35;
        public double MinDoorGapMm { get; set; } = 600.0;
        public double MaxDoorGapMm { get; set; } = 2400.0;
        public double MicroGapSnapMm { get; set; } = 20.0;
        public RoomUnitOverride UnitOverride { get; set; } = RoomUnitOverride.Auto;

        /// <summary>طبقات الحوائط المختارة من اللوحة عبر Pick Wall Layers (فارغة = تصفية ذكية تلقائية)</summary>
        public HashSet<string> WallLayers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>طبقات الأبواب المختارة من اللوحة عبر Pick Door Layers</summary>
        public HashSet<string> DoorLayers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string WallLayersSummary => WallLayers.Count == 0
            ? "Auto Architectural Walls"
            : string.Join(", ", WallLayers.OrderBy(x => x));

        public string DoorLayersSummary => DoorLayers.Count == 0
            ? "Auto Door Blocks & Arcs"
            : string.Join(", ", DoorLayers.OrderBy(x => x));

        public event Action LayerFiltersChanged;

        public void NotifyLayerFiltersChanged()
        {
            try { LayerFiltersChanged?.Invoke(); } catch { }
        }

        public string FormatNextRoomNumber(int seqIndexZeroBased)
        {
            int num = Math.Max(1, StartNumber + seqIndexZeroBased);
            string pref = string.IsNullOrWhiteSpace(RoomPrefix) ? "RM-" : RoomPrefix.Trim();
            return $"{pref}{num:00}";
        }
    }

    /// <summary>
    /// قطعة خطية مستوية (Z=0) داخل الترتيب المستوي (Planar Line Arrangement)
    /// </summary>
    public struct PlanarSegment2D
    {
        public Point2d A;
        public Point2d B;
        public PlanarSegmentKind Kind;
        public string SourceLayer;
        public int DoorIndex; // >= 0 فقط إذا كانت جسراً افتراضياً لباب

        public double Length => A.GetDistanceTo(B);
    }

    /// <summary>
    /// بيانات فتحة باب مكتشفة (من بلوك/قوس أو من فجوة بين حائطين)
    /// </summary>
    public class DoorOpeningInfo
    {
        public string DoorId { get; set; }
        public Point2d StartPt { get; set; }          // المفصلة أو أحد الحلقين (Hinge / Jamb A)
        public Point2d EndPt { get; set; }            // الحلق المقابل (Strike / Jamb B)
        public Point2d MidPoint { get; set; }
        public double WidthDrw { get; set; }
        public double WidthMm { get; set; }
        public Vector2d SwingDirection { get; set; } = Vector2d.YAxis;
        public double RotationRad { get; set; }
        public string DetectedBy { get; set; } = "BlockArc"; // "BlockArc", "LooseArc", "WallGap", "CornerGap"
        public string SourceLayer { get; set; } = "";
        public ObjectId SourceEntityId { get; set; } = ObjectId.Null;
        public List<string> ConnectedRoomNumbers { get; } = new List<string>();
    }

    /// <summary>
    /// نص معماري داخلي مستخرج من اللوحة لمطابقته مع الغرف كاسم افتراضي
    /// </summary>
    public struct RoomTextAnchor
    {
        public Point2d Position;
        public string Text;
        public double HeightDrw;
    }

    /// <summary>
    /// نموذج الغرفة القياسي الموحّد (مخرج المرحلة 2 و 3 ومصدر بيانات محركات MEP والحريق والسلامة)
    /// </summary>
    public class RevitRoomModel
    {
        public int FaceIndex { get; set; }
        public string RoomNumber { get; set; } = "RM-01";
        public string Name { get; set; } = "ROOM";
        public double AreaM2 { get; set; }
        public double PerimeterM { get; set; }
        public double InscribedRadiusM { get; set; }
        public Point2d VisualCentroid { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();
        public List<DoorOpeningInfo> ConnectedDoors { get; } = new List<DoorOpeningInfo>();

        public bool IsPlaced { get; set; }
        public ObjectId BoundaryEntityId { get; set; } = ObjectId.Null;
        public ObjectId TagEntityId { get; set; } = ObjectId.Null;
        public List<ObjectId> DoorMarkerIds { get; } = new List<ObjectId>();

        public int DoorsCount => ConnectedDoors.Count;
        public string AreaDisplay => $"{AreaM2:0.00} m²";
    }

    /// <summary>
    /// مخرجات المرحلة 1 (GeometryPreprocessor):
    /// جميع خطوط الحوائط النظيفة + الجسور الافتراضية للأبواب + خطوط فصل الغرف + النصوص الداخلية
    /// </summary>
    public class PreprocessedPlanData
    {
        public DrawingUnitContext Units { get; set; } = new DrawingUnitContext();
        public List<PlanarSegment2D> WallSegments { get; } = new List<PlanarSegment2D>();
        public List<PlanarSegment2D> DoorBridgeSegments { get; } = new List<PlanarSegment2D>();
        public List<PlanarSegment2D> SeparationSegments { get; } = new List<PlanarSegment2D>();
        public List<PlanarSegment2D> AllArrangementSegments { get; } = new List<PlanarSegment2D>();
        public List<DoorOpeningInfo> Doors { get; } = new List<DoorOpeningInfo>();
        public List<RoomTextAnchor> TextAnchors { get; } = new List<RoomTextAnchor>();
        public List<ObjectId> SourceEntityIds { get; } = new List<ObjectId>();

        public double MinX { get; set; } = double.MaxValue;
        public double MinY { get; set; } = double.MaxValue;
        public double MaxX { get; set; } = double.MinValue;
        public double MaxY { get; set; } = double.MinValue;

        public int ExtractedBlockCount { get; set; }
        public int ExtractedXrefCount { get; set; }
        public int ExtractedMlineCount { get; set; }
        public int ExcludedDoorLeafCount { get; set; }
        public int DoorsFromBlocksOrArcs { get; set; }
        public int DoorsFromWallGaps { get; set; }

        public bool HasGeometry => WallSegments.Count + SeparationSegments.Count >= 3;

        public void ExpandBounds(Point2d p)
        {
            if (p.X < MinX) MinX = p.X;
            if (p.Y < MinY) MinY = p.Y;
            if (p.X > MaxX) MaxX = p.X;
            if (p.Y > MaxY) MaxY = p.Y;
        }
    }
}
