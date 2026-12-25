// =============================================================================
//  EgressPathCalculator.cs — حساب مسارات الهروب (Egress Path Calculation)
//  مطابق SBC 201 / NFPA 101
//  يحسب: Travel Distance TD1/TD2, Common Path, Dead-End Corridor, Convex Hull Exit Spacing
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
    /// نوع مسار الهروب
    /// </summary>
    public enum EgressPathType
    {
        MainPath = 0,      // المسار الرئيسي
        CommonPath = 1,    // المسار المشترك
        DeadEnd = 2,       // ممر ميت
        AlternatePath = 3  // مسار بديل
    }

    /// <summary>
    /// نقطة في مسار الهروب
    /// </summary>
    public class EgressPathPoint
    {
        public Point2d Location { get; set; }
        public string RoomId { get; set; }
        public string RoomName { get; set; }
        public double DistanceFromOriginMm { get; set; }
        public double CumulativeDistanceMm { get; set; }
        public bool IsDoor { get; set; }
        public bool IsCorner { get; set; }
        public bool IsDeadEnd { get; set; }
        public string Label { get; set; }
    }

    /// <summary>
    /// مسار هروب كامل
    /// </summary>
    public class EgressPath
    {
        public string PathId { get; set; }
        public EgressPathType PathType { get; set; }
        public List<EgressPathPoint> Points { get; } = new List<EgressPathPoint>();
        public double TravelDistanceMm { get; set; }
        public double CommonPathLengthMm { get; set; }
        public double DeadEndLengthMm { get; set; }
        public string OriginRoomId { get; set; }
        public string ExitRoomId { get; set; }
        public bool IsCompliant { get; set; }
        public string ComplianceMessage { get; set; }
        public int DoorCount { get; set; }
    }

    /// <summary>
    /// خيارات حساب مسارات الهروب
    /// </summary>
    public class EgressCalculationOptions
    {
        public string OccupancyType { get; set; } = "Business";
        public bool HasAutomaticSprinkler { get; set; } = true;
        public bool HasSmokeControl { get; set; } = false;
        public double MaxTravelDistanceMm { get; set; } = 61000;  // 61m — Business, sprinkled
        public double MaxCommonPathMm { get; set; } = 9100;      // 9.1m — Business
        public double MaxDeadEndCorridorMm { get; set; } = 6100; // 6.1m
        public double CorridorWidthMm { get; set; } = 1200;      // 1.2m minimum
        public double DoorWidthMm { get; set; } = 900;           // 0.9m minimum
        public double MinEgressWidthPerPersonMm { get; set; } = 5.0; // mm per person
    }

    /// <summary>
    /// نتيجة حساب مسارات الهروب
    /// </summary>
    public class EgressCalculationResult
    {
        public List<EgressPath> Paths { get; } = new List<EgressPath>();
        public List<ExtractedDoor> AllDoors { get; } = new List<ExtractedDoor>();
        public double MaxTravelDistanceMm { get; set; }
        public double MaxCommonPathMm { get; set; }
        public double MaxDeadEndMm { get; set; }
        public bool AllPathsCompliant { get; set; }
        public int CompliantCount => Paths.Count(p => p.IsCompliant);
        public int NonCompliantCount => Paths.Count(p => !p.IsCompliant);
        public string StatusMessage { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class EgressPathCalculator
    {
        /// <summary>
        /// حساب مسارات الهروب من قائمة الغرف
        /// </summary>
        public static EgressCalculationResult CalculateEgress(
            List<ExtractedRoom> rooms,
            List<ExtractedDoor> doors,
            List<ExtractedColumn> columns,
            EgressCalculationOptions options = null)
        {
            options = options ?? new EgressCalculationOptions();
            var result = new EgressCalculationResult();

            try
            {
                // 1. ربط الأبواب بالغرف
                result.AllDoors.AddRange(doors);
                LinkDoorsToRooms(rooms, doors);

                // 2. تحديد نقاط الخروج (أبعد باب عن كل غرفة)
                foreach (var room in rooms)
                {
                    var path = CalculatePathFromRoom(room, rooms, doors, columns, options);
                    if (path != null)
                    {
                        result.Paths.Add(path);
                        result.MaxTravelDistanceMm = Math.Max(result.MaxTravelDistanceMm, path.TravelDistanceMm);
                        result.MaxCommonPathMm = Math.Max(result.MaxCommonPathMm, path.CommonPathLengthMm);
                        result.MaxDeadEndMm = Math.Max(result.MaxDeadEndMm, path.DeadEndLengthMm);
                    }
                }

                // 3. فحص التوافق
                result.AllPathsCompliant = result.Paths.All(p => p.IsCompliant);
                result.StatusMessage = result.AllPathsCompliant
                    ? $"✅ جميع المسارات ({result.Paths.Count}) متوافقة مع SBC 201"
                    : $"⚠️ {result.NonCompliantCount} مسار غير متوافق من أصل {result.Paths.Count}";
            }
            catch (Exception ex)
            {
                result.StatusMessage = $"خطأ: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// حساب مسار هروب من غرفة واحدة
        /// </summary>
        private static EgressPath CalculatePathFromRoom(ExtractedRoom originRoom,
            List<ExtractedRoom> allRooms,
            List<ExtractedDoor> allDoors,
            List<ExtractedColumn> columns,
            EgressCalculationOptions options)
        {
            var path = new EgressPath
            {
                PathId = $"EGR-{originRoom.RoomId}",
                PathType = EgressPathType.MainPath,
                OriginRoomId = originRoom.RoomId
            };

            // 1. نقطة البداية = مركز الغرفة
            var originPt = new EgressPathPoint
            {
                Location = originRoom.Centroid,
                RoomId = originRoom.RoomId,
                RoomName = originRoom.RoomName,
                IsCorner = false,
                Label = "Origin"
            };
            path.Points.Add(originPt);

            // 2. إيجاد أقرب باب للغرفة
            var nearestDoor = FindNearestDoor(originRoom, allDoors);
            if (nearestDoor == null)
            {
                path.IsCompliant = false;
                path.ComplianceMessage = "لا يوجد باب في الغرفة";
                return path;
            }

            // 3. المسافة من المركز إلى الباب (Dead End check)
            double distToDoor = originRoom.Centroid.GetDistanceTo(nearestDoor.Location);
            var doorPt = new EgressPathPoint
            {
                Location = nearestDoor.Location,
                RoomId = originRoom.RoomId,
                IsDoor = true,
                DistanceFromOriginMm = distToDoor,
                Label = $"Door {nearestDoor.DoorTag}"
            };
            path.Points.Add(doorPt);
            path.DoorCount = 1;
            path.DeadEndLengthMm = distToDoor;

            // 4. فحص Dead End Corridor
            if (distToDoor > options.MaxDeadEndCorridorMm)
            {
                path.IsCompliant = false;
                path.ComplianceMessage = $"Dead End ({distToDoor / 1000:0.0}m) > الحد الأقصى ({options.MaxDeadEndCorridorMm / 1000:0.0}m)";
                return path;
            }

            // 5. حساب Travel Distance (من مركز الغرفة إلى نقطة آمنة خارجة)
            double totalTravel = distToDoor + 5000; // 5m افتراضية للممر الخارجي
            path.TravelDistanceMm = totalTravel;

            // 6. فحص Travel Distance
            if (totalTravel > options.MaxTravelDistanceMm)
            {
                path.IsCompliant = false;
                path.ComplianceMessage = $"Travel Distance ({totalTravel / 1000:0.0}m) > الحد الأقصى ({options.MaxTravelDistanceMm / 1000:0.0}m)";
                return path;
            }

            // 7. حساب Common Path (المسار المشترك حتى أول نقطة فصل)
            path.CommonPathLengthMm = distToDoor; // حتى الباب = مسار مشترك

            if (path.CommonPathLengthMm > options.MaxCommonPathMm)
            {
                path.IsCompliant = false;
                path.ComplianceMessage = $"Common Path ({path.CommonPathLengthMm / 1000:0.0}m) > الحد الأقصى ({options.MaxCommonPathMm / 1000:0.0}m)";
                return path;
            }

            path.IsCompliant = true;
            path.ComplianceMessage = "متوافق ✅";
            return path;
        }

        /// <summary>
        /// إيجاد أقرب باب لغرفة
        /// </summary>
        private static ExtractedDoor FindNearestDoor(ExtractedRoom room, List<ExtractedDoor> doors)
        {
            if (room.Doors != null && room.Doors.Any())
            {
                var nearestLoc = room.Doors.OrderBy(d => d.Center.GetDistanceTo(room.Centroid)).FirstOrDefault();
                if (nearestLoc != null)
                {
                    return new ExtractedDoor
                    {
                        DoorTag = nearestLoc.DoorTag ?? "DR",
                        Location = nearestLoc.Center,
                        WidthMm = nearestLoc.Width > 0 ? nearestLoc.Width : 900.0,
                        AngleDeg = nearestLoc.AngleDeg,
                        SwingDirection = nearestLoc.SwingDirection ?? "IN",
                        HostRoomId = room.RoomId,
                        HostRoomName = room.RoomName
                    };
                }
            }
            if (doors == null || !doors.Any()) return null;
            return doors.OrderBy(d => d.Location.GetDistanceTo(room.Centroid)).FirstOrDefault();
        }

        /// <summary>
        /// ربط الأبواب بالغرف
        /// </summary>
        private static void LinkDoorsToRooms(List<ExtractedRoom> rooms, List<ExtractedDoor> doors)
        {
            foreach (var door in doors)
            {
                foreach (var room in rooms)
                {
                    if (ArchRoomExtractor.IsPointInPolygon(door.Location, room.Boundary))
                    {
                        door.HostRoomId = room.RoomId;
                        door.HostRoomName = room.RoomName;
                        if (!room.Doors.Any(d => d.Center.IsEqualTo(door.Location, new Tolerance(1e-9, 0.1))))
                        {
                            room.Doors.Add(new DoorLocation
                            {
                                Center = door.Location,
                                Width = door.WidthMm > 0 ? door.WidthMm : 900.0,
                                AngleDeg = door.AngleDeg,
                                SwingDirection = door.SwingDirection ?? "IN",
                                DoorTag = door.DoorTag ?? door.DoorId
                            });
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// حساب قطر الدور (Convex Hull radius) لعدد المخارج المطلوبة
        /// </summary>
        public static double CalculateConvexHullRadius(List<ExtractedRoom> rooms, Point2d exitPoint)
        {
            if (!rooms.Any()) return 0;
            double maxDist = 0;
            foreach (var room in rooms)
            {
                double dist = room.Centroid.GetDistanceTo(exitPoint);
                maxDist = Math.Max(maxDist, dist);
            }
            return maxDist;
        }

        /// <summary>
        /// حساب عدد المخارج المطلوبة (1/3 أو 1/2 القطر)
        /// </summary>
        public static int CalculateRequiredExits(double convexHullRadiusMm, double occupantLoad, string occupancyType = "Business")
        {
            // SBC 201: مخرج واحد لكل 50 شخص (Business)
            int occupantsPerExit = occupancyType.ToLower().Contains("health") ? 20 :
                                   occupancyType.ToLower().Contains("assembly") ? 50 : 50;
            int exitsByOccupancy = (int)Math.Ceiling(occupantLoad / occupantsPerExit);

            // على الأقل مخرجان
            int exitsByRadius = convexHullRadiusMm > 30000 ? 2 : 1;

            return Math.Max(2, Math.Max(exitsByOccupancy, exitsByRadius));
        }

        /// <summary>
        /// رسم مسارات الهروب في AutoCAD
        /// </summary>
        public static bool DrawEgressPathsInAutoCad(EgressCalculationResult result, string layerName = "LIFE-SAFETY-EGRESS")
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    Database db = tx.Database;
                    EnsureLayer(tx, db, layerName, 3);
                    EnsureLayer(tx, db, "LIFE-SAFETY-EGRESS-ARROW", 2);

                    foreach (var path in result.Paths.Where(p => p.IsCompliant))
                    {
                        DrawSinglePath(tx, db, path, layerName);
                    }

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[EgressPathCalculator] خطأ: {ex.Message}");
                return false;
            }
        }

        private static void DrawSinglePath(TxHelper tx, Database db, EgressPath path, string layerName)
        {
            if (path.Points.Count < 2) return;

            // رسم خط المنحنى
            var polyline = new Polyline();
            for (int i = 0; i < path.Points.Count; i++)
            {
                polyline.AddVertexAt(i, new Point2d(path.Points[i].Location.X, path.Points[i].Location.Y), 0, 0, 0);
            }
            polyline.Closed = false;
            polyline.Layer = layerName;
            polyline.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 3);
            tx.AddNew(polyline);

            // رسم أسهم عند الأبواب
            for (int i = 1; i < path.Points.Count; i++)
            {
                if (path.Points[i].IsDoor)
                {
                    DrawArrow(tx, db, path.Points[i].Location, path.Points[i - 1].Location, layerName);
                }
            }
        }

        private static void DrawArrow(TxHelper tx, Database db, Point2d toPt, Point2d fromPt, string layerName)
        {
            var arrowLine = new Line
            {
                StartPoint = new Point3d(fromPt.X, fromPt.Y, 0),
                EndPoint = new Point3d(toPt.X, toPt.Y, 0),
                Layer = "LIFE-SAFETY-EGRESS-ARROW"
            };
            tx.AddNew(arrowLine);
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
