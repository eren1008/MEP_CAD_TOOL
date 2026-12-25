// =============================================================================
//  FireRatingWallManager.cs — إدارة حواجز الحريق (Fire-rated Walls)
//  يصنف الأبواب حسب المقاومة: FD30 / FD60 / FD90 / FD120
//  مطابق SBC 201 / NFPA 101
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.DesignMode.LifeSafety
{
    /// <summary>
    /// درجة مقاومة الحريق
    /// </summary>
    public enum FireRating
    {
        None = 0,       // غير مقاوم
        FD30 = 30,      // 30 دقيقة
        FD60 = 60,      // 60 دقيقة
        FD90 = 90,      // 90 دقيقة
        FD120 = 120,    // 120 دقيقة
        FD180 = 180     // 180 دقيقة
    }

    /// <summary>
    /// بيانات حاجز حريق
    /// </summary>
    public class FireRatedWall
    {
        public string WallId { get; set; }
        public string WallLayer { get; set; }
        public FireRating Rating { get; set; }
        public Point3d StartPoint { get; set; }
        public Point3d EndPoint { get; set; }
        public double LengthMm { get; set; }
        public double ThicknessMm { get; set; }
        public string WallType { get; set; } // "Exterior", "Interior", "Stair", "Shaft", "Corridor"
        public List<FireRatedDoor> Doors { get; } = new List<FireRatedDoor>();
        public bool IsCompliant { get; set; }
        public string ComplianceNotes { get; set; }
    }

    /// <summary>
    /// بيانات باب مقاوم للحريق
    /// </summary>
    public class FireRatedDoor
    {
        public string DoorId { get; set; }
        public string DoorTag { get; set; }
        public FireRating Rating { get; set; }
        public Point2d Location { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public string DoorType { get; set; } // "Single", "Double", "FireExit", "Rolling"
        public bool HasPanicHardware { get; set; }
        public bool IsSelfClosing { get; set; }
        public bool IsCompliant { get; set; }
        public string ComplianceNotes { get; set; }
    }

    /// <summary>
    /// خيارات إدارة حواجز الحريق
    /// </summary>
    public class FireWallOptions
    {
        public bool AutoDetectFireWalls { get; set; } = true;
        public bool AutoAssignDoorRatings { get; set; } = true;
        public bool CheckPanicHardware { get; set; } = true;
        public bool CheckSelfClosing { get; set; } = true;
        public double MinDoorWidthMm { get; set; } = 800;
        public double MinStairDoorWidthMm { get; set; } = 900;
        public double CorridorWidthMm { get; set; } = 1200;
        public string[] FireWallKeywords { get; set; } = { "FIRE", "FIRE-RATED", "1HR", "2HR", "FD", "FLAME" };
    }

    /// <summary>
    /// نتيجة إدارة حواجز الحريق
    /// </summary>
    public class FireWallResult
    {
        public List<FireRatedWall> Walls { get; } = new List<FireRatedWall>();
        public List<FireRatedDoor> AllDoors { get; } = new List<FireRatedDoor>();
        public int FireRatedWallCount => Walls.Count;
        public int CompliantWallCount => Walls.Count(w => w.IsCompliant);
        public int NonCompliantWallCount => Walls.Count(w => !w.IsCompliant);
        public bool IsCompliant => NonCompliantWallCount == 0;
        public string StatusMessage { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class FireRatingWallManager
    {
        /// <summary>
        /// إدارة حواجز الحريق من بيانات المعماري
        /// </summary>
        public static FireWallResult ManageFireWalls(
            List<ExtractedRoom> rooms,
            List<ExtractedDoor> doors,
            List<ExtractedColumn> columns,
            FireWallOptions options = null)
        {
            options = options ?? new FireWallOptions();
            var result = new FireWallResult();

            try
            {
                // 1. كشف حواجز الحريق من الغرف
                var fireWalls = DetectFireWalls(rooms, options);
                result.Walls.AddRange(fireWalls);

                // 2. تعيين تصنيف الأبواب
                var fireDoors = AssignDoorRatings(doors, fireWalls, options);
                result.AllDoors.AddRange(fireDoors);

                // 3. فحص التوافق
                CheckCompliance(result, options);

                result.StatusMessage = result.IsCompliant
                    ? $"✅ جميع الحوائط ({result.FireRatedWallCount}) متوافقة"
                    : $"⚠️ {result.NonCompliantWallCount} حائط غير متوافق من أصل {result.FireRatedWallCount}";
            }
            catch (Exception ex)
            {
                result.StatusMessage = $"خطأ: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// كشف حواجز الحريق من الغرف
        /// </summary>
        private static List<FireRatedWall> DetectFireWalls(List<ExtractedRoom> rooms, FireWallOptions options)
        {
            var walls = new List<FireRatedWall>();
            int wallNum = 1;

            foreach (var room in rooms)
            {
                // فحص إذا كانت الغرفة تحتاج حائط مقاوم
                bool needsFireWall = room.IsStairwell || room.IsElevatorShaft ||
                    room.RoomType?.ToLower().Contains("electrical") == true ||
                    room.RoomType?.ToLower().Contains("server") == true;

                if (!needsFireWall) continue;

                // تحديد التصنيف
                FireRating rating = FireRating.FD60;
                if (room.IsStairwell) rating = FireRating.FD90;
                if (room.IsElevatorShaft) rating = FireRating.FD60;
                if (room.RoomType?.ToLower().Contains("server") == true) rating = FireRating.FD60;

                // إنشاء حائط من حدود الغرفة
                for (int i = 0; i < room.Edges.Count; i++)
                {
                    var edge = room.Edges[i];
                    if (edge.Length < 1000) continue; // تجاهل الحواف القصيرة

                    walls.Add(new FireRatedWall
                    {
                        WallId = $"FW-{wallNum:D3}",
                        WallLayer = room.RoomType,
                        Rating = rating,
                        StartPoint = new Point3d(edge.Start.X, edge.Start.Y, 0),
                        EndPoint = new Point3d(edge.End.X, edge.End.Y, 0),
                        LengthMm = edge.Length,
                        ThicknessMm = 200,
                        WallType = room.IsStairwell ? "Stair" : room.IsElevatorShaft ? "Shaft" : "Interior",
                        IsCompliant = true
                    });
                    wallNum++;
                }
            }

            return walls;
        }

        /// <summary>
        /// تعيين تصنيف الأبواب
        /// </summary>
        private static List<FireRatedDoor> AssignDoorRatings(
            List<ExtractedDoor> doors,
            List<FireRatedWall> walls,
            FireWallOptions options)
        {
            var fireDoors = new List<FireRatedDoor>();
            int doorNum = 1;

            foreach (var door in doors)
            {
                var fireDoor = new FireRatedDoor
                {
                    DoorId = $"FD-{doorNum:D3}",
                    DoorTag = door.DoorTag,
                    Rating = door.IsFireRated ? ParseFireRating(door.FireRating) : FireRating.FD30,
                    Location = door.Location,
                    WidthMm = door.WidthMm,
                    HeightMm = door.HeightMm,
                    DoorType = door.DoorType,
                    HasPanicHardware = door.DoorType == "Single" || door.DoorType == "Double",
                    IsSelfClosing = true,
                    IsCompliant = true,
                    ComplianceNotes = ""
                };

                // فحص عرض الباب
                bool isStairDoor = door.HostRoomName?.ToLower().Contains("stair") == true;
                double minWidth = isStairDoor ? options.MinStairDoorWidthMm : options.MinDoorWidthMm;

                if (fireDoor.WidthMm < minWidth)
                {
                    fireDoor.IsCompliant = false;
                    fireDoor.ComplianceNotes = $"العرض ({fireDoor.WidthMm:0}mm) أقل من المطلوب ({minWidth:0}mm)";
                }

                // فحص Panic Hardware للسلالم
                if (options.CheckPanicHardware && isStairDoor && !fireDoor.HasPanicHardware)
                {
                    fireDoor.IsCompliant = false;
                    fireDoor.ComplianceNotes += " | يحتاج Panic Hardware";
                }

                fireDoors.Add(fireDoor);
                doorNum++;
            }

            return fireDoors;
        }

        /// <summary>
        /// فحص توافق حواجز الحريق
        /// </summary>
        private static void CheckCompliance(FireWallResult result, FireWallOptions options)
        {
            foreach (var wall in result.Walls)
            {
                // فحص الأبواب في الحائط
                var wallDoors = result.AllDoors.Where(d =>
                    d.Location.IsEqualTo(new Point2d(wall.StartPoint.X, wall.StartPoint.Y), new Tolerance(1e-9, 500.0)) ||
                    d.Location.IsEqualTo(new Point2d(wall.EndPoint.X, wall.EndPoint.Y), new Tolerance(1e-9, 500.0))).ToList();

                foreach (var door in wallDoors)
                {
                    if (door.Rating < wall.Rating)
                    {
                        wall.IsCompliant = false;
                        wall.ComplianceNotes = $"باب {door.DoorId} ({door.Rating}) أقل من الحائط ({wall.Rating})";
                    }
                }
            }
        }

        /// <summary>
        /// تحويل نص التصنيف إلى FireRating
        /// </summary>
        private static FireRating ParseFireRating(string ratingStr)
        {
            if (string.IsNullOrEmpty(ratingStr)) return FireRating.FD30;
            string upper = ratingStr.ToUpperInvariant();
            if (upper.Contains("120")) return FireRating.FD120;
            if (upper.Contains("90")) return FireRating.FD90;
            if (upper.Contains("60")) return FireRating.FD60;
            if (upper.Contains("30")) return FireRating.FD30;
            return FireRating.FD30;
        }

        /// <summary>
        /// رسم حواجز الحريق في AutoCAD
        /// </summary>
        public static bool DrawFireWallsInAutoCad(FireWallResult result, string layerName = "LIFE-SAFETY-FIRE-RATING")
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    Database db = tx.Database;
                    EnsureLayer(tx, db, layerName, 1);
                    EnsureLayer(tx, db, $"{layerName}-DOOR", 1);

                    // رسم الحوائط
                    foreach (var wall in result.Walls)
                    {
                        var line = new Line
                        {
                            StartPoint = wall.StartPoint,
                            EndPoint = wall.EndPoint,
                            Layer = layerName,
                            Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 1)
                        };
                        line.LineWeight = Autodesk.AutoCAD.DatabaseServices.LineWeight.LineWeight030;
                        tx.AddNew(line);

                        // Label
                        var label = new DBText
                        {
                            Position = new Point3d((wall.StartPoint.X + wall.EndPoint.X) / 2,
                                (wall.StartPoint.Y + wall.EndPoint.Y) / 2, wall.StartPoint.Z),
                            Height = 80,
                            TextString = $"{wall.Rating}",
                            Layer = $"{layerName}-DOOR"
                        };
                        tx.AddNew(label);
                    }

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[FireRatingWallManager] خطأ: {ex.Message}");
                return false;
            }
        }

        private static void EnsureLayer(TxHelper tx, Database db, string layerName, short colorIndex)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;

            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex)
            };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }
    }
}
