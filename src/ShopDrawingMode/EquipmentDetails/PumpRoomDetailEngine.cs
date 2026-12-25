// =============================================================================
//  PumpRoomDetailEngine.cs — تفاصيل غرف المضخات (Pump Room Shop Details)
//  أدوات تفاعلية بارامترية لرسم غرفة مضخات الحريق
//  Horizontal Split-Case / End-Suction / Jockey Pump
//  مع خطوط السحب والطرد وOS&Y وCheck Valve وPRV وFlow Meter وTest Line وHeaders
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using SysException = System.Exception;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.EquipmentDetails
{
    /// <summary>
    /// نوع المضخة
    /// </summary>
    public enum PumpType
    {
        EndSuction = 0,
        HorizontalSplitCase = 1,
        VerticalTurbine = 2,
        Jockey = 3,
        Booster = 4
    }

    /// <summary>
    /// بيانات غرفة مضخات
    /// </summary>
    public class PumpRoomData
    {
        public string RoomId { get; set; }
        public Point3d Origin { get; set; }
        public double WidthMm { get; set; } = 6000;
        public double DepthMm { get; set; } = 8000;
        public double HeightMm { get; set; } = 4000;
        public List<PumpData> Pumps { get; } = new List<PumpData>();
        public List<ObjectId> CreatedObjects { get; } = new List<ObjectId>();
    }

    /// <summary>
    /// بيانات مضخة
    /// </summary>
    public class PumpData
    {
        public string PumpId { get; set; }
        public PumpType Type { get; set; }
        public Point3d Location { get; set; }
        public double DiameterMm { get; set; } = 150;
        public double FlowLpm { get; set; } = 500;
        public double HeadM { get; set; } = 50;
        public double PowerKw { get; set; } = 15;
        public int Rpm { get; set; } = 1500;
        public string SuctionSizeMm { get; set; } = "200";
        public string DischargeSizeMm { get; set; } = "150";
        public bool HasOSYValve { get; set; } = true;
        public bool HasCheckValve { get; set; } = true;
        public bool HasPRV { get; set; } = false;
        public bool HasFlowMeter { get; set; } = true;
        public bool HasTestLine { get; set; } = true;
    }

    /// <summary>
    /// خيارات الغرفة
    /// </summary>
    public class PumpRoomOptions
    {
        public PumpType DefaultPumpType { get; set; } = PumpType.EndSuction;
        public double SuctionPipeDnMm { get; set; } = 200;
        public double DischargePipeDnMm { get; set; } = 150;
        public double HeaderSizeMm { get; set; } = 200;
        public bool IncludeJockeyPump { get; set; } = true;
        public int FirePumpCount { get; set; } = 2;
    }

    public class PumpRoomDetailEngine
    {
        [CommandMethod("SD_PUMP_ROOM")]
        public void CreatePumpRoom()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_PUMP_ROOM");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var ppo = new PromptPointOptions("\nPick pump room origin:");
            var ppr = ed.GetPoint(ppo);
            if (ppr.Status != PromptStatus.OK) return;

            var opts = new PumpRoomOptions { FirePumpCount = 2 };
            var room = CreatePumpRoom(ppr.Value, opts);

            ed.WriteMessage($"\n[SD_PUMP_ROOM] تم إنشاء غرفة مضخات مع {room.Pumps.Count} مضخة");
        }

        public static PumpRoomData CreatePumpRoom(Point3d origin, PumpRoomOptions opts)
        {
            var room = new PumpRoomData { Origin = origin };

            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return room;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return room;

                    Database db = tx.Database;
                    EnsureLayer(tx, db, "FIRE-PUMP-ROOM", 1);
                    EnsureLayer(tx, db, "FIRE-PUMP-ROOM-EQ", 3);
                    EnsureLayer(tx, db, "FIRE-PUMP-ROOM-PIPE", 1);
                    EnsureLayer(tx, db, "FIRE-PUMP-ROOM-TEXT", 7);

                    // Room boundary
                    double x = origin.X, y = origin.Y, z = origin.Z;
                    var roomPoly = new Polyline();
                    roomPoly.AddVertexAt(0, new Point2d(x, y), 0, 0, 0);
                    roomPoly.AddVertexAt(1, new Point2d(x + room.WidthMm, y), 0, 0, 0);
                    roomPoly.AddVertexAt(2, new Point2d(x + room.WidthMm, y + room.DepthMm), 0, 0, 0);
                    roomPoly.AddVertexAt(3, new Point2d(x, y + room.DepthMm), 0, 0, 0);
                    roomPoly.Closed = true;
                    roomPoly.Layer = "FIRE-PUMP-ROOM";
                    tx.AddNew(roomPoly);
                    room.CreatedObjects.Add(roomPoly.ObjectId);

                    // Create pumps
                    double pumpSpacing = room.WidthMm / (opts.FirePumpCount + 1);
                    for (int i = 0; i < opts.FirePumpCount; i++)
                    {
                        var pump = new PumpData
                        {
                            PumpId = $"FP-{i + 1:D2}",
                            Type = opts.DefaultPumpType,
                            Location = new Point3d(x + pumpSpacing * (i + 1), y + room.DepthMm / 2, z),
                            DiameterMm = opts.SuctionPipeDnMm
                        };
                        room.Pumps.Add(pump);
                        DrawPump(tx, pump, room);
                    }

                    // Jockey pump
                    if (opts.IncludeJockeyPump)
                    {
                        var jockey = new PumpData
                        {
                            PumpId = "JP-01",
                            Type = PumpType.Jockey,
                            Location = new Point3d(x + 500, y + room.DepthMm - 500, z),
                            DiameterMm = 50,
                            FlowLpm = 50,
                            HeadM = 80,
                            PowerKw = 2.2
                        };
                        room.Pumps.Add(jockey);
                        DrawPump(tx, jockey, room);
                    }

                    // Suction and discharge headers
                    DrawSuctionHeader(tx, room, opts);
                    DrawDischargeHeader(tx, room, opts);

                    tx.Commit();
                }
            }
            catch (SysException ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PumpRoomDetail] خطأ: {ex.Message}");
            }

            return room;
        }

        private static void DrawPump(TxHelper tx, PumpData pump, PumpRoomData room)
        {
            // Pump symbol (rectangle)
            double w = 400, h = 300;
            var pumpRect = new Polyline();
            pumpRect.AddVertexAt(0, new Point2d(pump.Location.X - w / 2, pump.Location.Y - h / 2), 0, 0, 0);
            pumpRect.AddVertexAt(1, new Point2d(pump.Location.X + w / 2, pump.Location.Y - h / 2), 0, 0, 0);
            pumpRect.AddVertexAt(2, new Point2d(pump.Location.X + w / 2, pump.Location.Y + h / 2), 0, 0, 0);
            pumpRect.AddVertexAt(3, new Point2d(pump.Location.X - w / 2, pump.Location.Y + h / 2), 0, 0, 0);
            pumpRect.Closed = true;
            pumpRect.Layer = "FIRE-PUMP-ROOM-EQ";
            tx.AddNew(pumpRect);

            // Label
            var label = new DBText
            {
                Position = new Point3d(pump.Location.X, pump.Location.Y, pump.Location.Z + h / 2 + 100),
                Height = 70,
                TextString = $"{pump.PumpId}\n{pump.Type}\n{pump.FlowLpm:0} L/min @ {pump.HeadM:0}m",
                Layer = "FIRE-PUMP-ROOM-TEXT"
            };
            tx.AddNew(label);
        }

        private static void DrawSuctionHeader(TxHelper tx, PumpRoomData room, PumpRoomOptions opts)
        {
            double y = room.Origin.Y - 500;
            var line = new Line
            {
                StartPoint = new Point3d(room.Origin.X, y, room.Origin.Z),
                EndPoint = new Point3d(room.Origin.X + room.WidthMm, y, room.Origin.Z),
                Layer = "FIRE-PUMP-ROOM-PIPE"
            };
            tx.AddNew(line);
        }

        private static void DrawDischargeHeader(TxHelper tx, PumpRoomData room, PumpRoomOptions opts)
        {
            double y = room.Origin.Y + room.DepthMm + 500;
            var line = new Line
            {
                StartPoint = new Point3d(room.Origin.X, y, room.Origin.Z),
                EndPoint = new Point3d(room.Origin.X + room.WidthMm, y, room.Origin.Z),
                Layer = "FIRE-PUMP-ROOM-PIPE"
            };
            tx.AddNew(line);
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
