using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace HvacDuctPlugin
{
    /// <summary>
    /// أسماء الطبقات القياسية الموحّدة لوحدة إعادة البناء المعماري الذكي والمراجعة الكودية
    /// </summary>
    public static class CleanArchLayers
    {
        public const string CleanWalls = "A-WALL-CLEAN";
        public const string RoomBoundary = "A-ROOM-BOUNDARY";
        public const string CleanDoors = "A-DOOR-CLEAN";
        public const string RoomTags = "A-ROOM-TAG";
        public const string OriginalBackup = "ARCH-ORIGINAL-BACKUP";
        public const string AiCodeReview = "REV-AI-CODE-CHECK";

        public const string RoomXDataApp = "AI_ARCH_ROOM";
        public const string DoorBlockName = "A_DOOR_CLEAN_STD";
    }

    public enum ArchSelectionMode
    {
        WindowSelection = 0,
        LayerFilter = 1
    }

    public class CleanArchRebuildOptions
    {
        public ArchSelectionMode SelectionMode { get; set; } = ArchSelectionMode.WindowSelection;
        public string LayerFilterPattern { get; set; } = "";
        public double GapToleranceMm { get; set; } = 100.0;
        public bool AutoWallThickness { get; set; } = true;
        public double CleanWallThicknessMm { get; set; } = 200.0;
        public bool DeleteOriginalArchitecture { get; set; } = true;
        public string DefaultOccupancyCode { get; set; } = "B";
        public double DefaultOccLoadFactor { get; set; } = 9.3;
    }

    public class RebuiltRoomInfo
    {
        public string RoomId { get; set; }
        public string Name { get; set; }
        public string RawDetectedText { get; set; }
        public ArchSpaceKind Kind { get; set; } = ArchSpaceKind.GenericLiveRoom;
        public bool IsCorridor { get; set; }
        public bool IsStairOrExit { get; set; }
        public double AreaM2 { get; set; }
        public double PerimeterM { get; set; }
        public Point3d VisualCentroid { get; set; }
        public List<Point2d> Polygon { get; set; } = new List<Point2d>();

        // التصنيفات الهندسية والكودية (تُحدّث من الذكاء الاصطناعي في المرحلة 2 أو من تعديل المستخدم في المرحلة 3)
        public string OccupancyGroup { get; set; } = "B";
        public string OccupancyLabel { get; set; } = "Business / Office";
        public string FireHazardClass { get; set; } = "Light";
        public string DetectorType { get; set; } = "Smoke";
        public double DesignCfmPerM2 { get; set; } = 12.0;

        // مراجع الكائنات المُعاد بناؤها في اللوحة
        public ObjectId CleanBoundaryId { get; set; } = ObjectId.Null;
        public ObjectId CleanTagId { get; set; } = ObjectId.Null;

        // شبكة الاتصال بين الغرف والطرقات والمخارج
        public List<string> ConnectedDoorIds { get; } = new List<string>();
        public List<string> ConnectedRoomIds { get; } = new List<string>();

        public string ConnectedRoomsSummary => ConnectedRoomIds.Count == 0 ? "—" : string.Join(", ", ConnectedRoomIds);
    }

    public class RebuiltDoorInfo
    {
        public string DoorId { get; set; }
        public Point3d Position { get; set; }
        public Point3d HingePoint { get; set; }
        public Point3d StrikePoint { get; set; }
        public double WidthMm { get; set; } = 900.0;
        public double RotationRad { get; set; }
        public bool FlipSwing { get; set; }
        public bool IsExteriorExit { get; set; }
        public string RoomAId { get; set; }
        public string RoomBId { get; set; }
        public ObjectId CleanBlockId { get; set; } = ObjectId.Null;
    }

    public class RebuiltWallEdge
    {
        public Point2d Start { get; set; }
        public Point2d End { get; set; }
        public double ThicknessMm { get; set; } = 200.0;
        public bool IsExterior { get; set; }
        public ObjectId CleanEntityId { get; set; } = ObjectId.Null;
    }

    public class AiCodeReviewFinding
    {
        public string Id { get; set; }
        public string Severity { get; set; } = "WARNING"; // "CRITICAL", "WARNING", "INFO"
        public string CodeRef { get; set; }               // e.g. "SBC 801 / NFPA 101 7.6"
        public string RoomId { get; set; }
        public string Title { get; set; }
        public string Details { get; set; }
        public Point3d Location { get; set; }
        public ObjectId CloudEntityId { get; set; } = ObjectId.Null;
        public ObjectId LeaderEntityId { get; set; } = ObjectId.Null;
    }

    public class HvacSystemGenProps
    {
        public bool Enabled { get; set; } = true;
        public bool UseAchMode { get; set; } = false;
        public double CfmPerM2 { get; set; } = 12.0;
        public double TargetAch { get; set; } = 6.0;
        public double CeilingHeightM { get; set; } = 3.0;
        public double MaxVelocityFpm { get; set; } = 1200.0;
        public double EqualFrictionPaPerM { get; set; } = 0.8;
        public double MaxDiffuserCfm { get; set; } = 350.0;
        public Point3d? AhuStartPoint { get; set; }
    }

    public class FireSystemGenProps
    {
        public bool Enabled { get; set; } = true;
        public string HazardClass { get; set; } = "Light"; // "Light", "Ordinary 1", "Ordinary 2", "Extra"
        public double MaxSprinklerSpacingM { get; set; } = 4.6;
        public double FhcReachM { get; set; } = 30.0;
        public Point3d? RiserPoint { get; set; }
    }

    public class FireAlarmSystemGenProps
    {
        public bool Enabled { get; set; } = true;
        public bool AutoSmokeVsHeat { get; set; } = true;
        public double Nfpa72SpacingM { get; set; } = 9.1;
        public bool PlaceMcpAndHornAtExits { get; set; } = true;
        public string LoopPrefix { get; set; } = "L1";
        public Point3d? FacpPoint { get; set; }
    }

    public class LifeSafetySystemGenProps
    {
        public bool Enabled { get; set; } = true;
        public string OccupancyCategory { get; set; } = "B";
        public bool IsSprinklered { get; set; } = true;
        public double MaxTravelDistanceM { get; set; } = 91.0;
        public List<Point3d> PickedExitDoors { get; } = new List<Point3d>();
    }

    public class MultiSystemGenConfig
    {
        public HvacSystemGenProps Hvac { get; set; } = new HvacSystemGenProps();
        public FireSystemGenProps Fire { get; set; } = new FireSystemGenProps();
        public FireAlarmSystemGenProps FireAlarm { get; set; } = new FireAlarmSystemGenProps();
        public LifeSafetySystemGenProps LifeSafety { get; set; } = new LifeSafetySystemGenProps();
        public bool GenerateBoqAndLegends { get; set; } = true;
        public bool GeneratePaperSpaceLayouts { get; set; } = true;
    }

    /// <summary>
    /// النموذج المعماري النظيف المُعاد بناؤه — المصدر الهندسي الموحّد لجميع أنظمة MEP والذكاء الاصطناعي
    /// </summary>
    public class RebuiltArchModel
    {
        public List<RebuiltRoomInfo> Rooms { get; } = new List<RebuiltRoomInfo>();
        public List<RebuiltDoorInfo> Doors { get; } = new List<RebuiltDoorInfo>();
        public List<RebuiltWallEdge> WallEdges { get; } = new List<RebuiltWallEdge>();
        public List<ObjectId> CreatedCleanEntityIds { get; } = new List<ObjectId>();
        public List<AiCodeReviewFinding> AiFindings { get; } = new List<AiCodeReviewFinding>();
        public MultiSystemGenConfig SystemConfig { get; set; } = new MultiSystemGenConfig();

        public ArchPlanScanResult SourceScan { get; set; }
        public double UsedGapToleranceMm { get; set; } = 100.0;
        public double UsedWallThicknessMm { get; set; } = 200.0;
        public int OriginalEntityCount { get; set; }
        public int DeletedOriginalCount { get; set; }
        public int BackedUpOriginalCount { get; set; }
        public int CleanWallEntityCount { get; set; }
        public bool OriginalWasDeleted { get; set; }
        public double TotalAreaM2 { get; set; }
        public double BoundsMinX { get; set; }
        public double BoundsMinY { get; set; }
        public double BoundsMaxX { get; set; }
        public double BoundsMaxY { get; set; }
    }

    /// <summary>
    /// محوّل وقارئ JSON خفيف ومستقل تماماً (يعمل على .NET 4.7 و .NET 8 و .NET 10 بدون أي حزم NuGet إضافية)
    /// </summary>
    public static class SimpleJson
    {
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 32)
                            sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:X4}", (int)ch);
                        else
                            sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string Quote(string s) => "\"" + Escape(s) + "\"";

        public static object Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int idx = 0;
            return ParseValue(json, ref idx);
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++; // skip '{'
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; break; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object val = ParseValue(s, ref i);
                if (key != null) dict[key] = val;
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                break;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // skip '['
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; break; }
                list.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                break;
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length || s[i] != '"') return null;
            i++; // skip '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && ("-+.0123456789eE".IndexOf(s[i]) >= 0)) i++;
            string tok = s.Substring(start, i - start);
            return double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0;
        }

        public static string GetStr(Dictionary<string, object> obj, string key, string fallback = "")
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v != null)
                return Convert.ToString(v, CultureInfo.InvariantCulture) ?? fallback;
            return fallback;
        }

        public static double GetDbl(Dictionary<string, object> obj, string key, double fallback = 0.0)
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v != null)
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }
    }
}
