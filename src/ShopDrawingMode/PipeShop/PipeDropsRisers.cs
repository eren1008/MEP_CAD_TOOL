// =============================================================================
//  PipeDropsRisers.cs — أدوات Drops & Risers
//  رسم مساقط (Drops) من السقف / مسارات صاعدة (Risers)
//  مع رموز صعود وهبوط تنفيذية ومناسيب CL/BOP/IL
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    /// <summary>
    /// نوع القطعة
    /// </summary>
    public enum DropRiserType
    {
        DropDown = 0,   // مسقط نازل
        DropUp = 1,     // مسقط صاعد
        RiserUp = 2,    // مسار صاعد (Riser)
        RiserDown = 3   // مسار نازل (Downcomer)
    }

    /// <summary>
    /// خيارات Drop/Riser
    /// </summary>
    public class DropRiserOptions
    {
        public double DiameterMm { get; set; } = 50.0;
        public double DropLengthMm { get; set; } = 1500.0;
        public double StartElevationMm { get; set; } = 3200.0; // BOP
        public double EndElevationMm { get; set; } = 500.0;
        public bool ShowElbow { get; set; } = true;
        public bool ShowValve { get; set; } = false;
        public bool ShowTag { get; set; } = true;
        public string PipeSystem { get; set; } = "Fire";
        public DropRiserType Type { get; set; } = DropRiserType.DropDown;
    }

    /// <summary>
    /// بيانات Drop/Riser
    /// </summary>
    public class DropRiserData
    {
        public string Id { get; set; }
        public DropRiserType Type { get; set; }
        public Point3d StartPoint { get; set; }
        public Point3d EndPoint { get; set; }
        public double DiameterMm { get; set; }
        public double StartElevMm { get; set; }
        public double EndElevMm { get; set; }
        public double SlopePct { get; set; }
        public List<ObjectId> CreatedObjects { get; } = new List<ObjectId>();
        public string Tag { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class PipeDropsRisers
    {
        private static int _counter = 0;

        /// <summary>
        /// إنشاء Drop أو Riser
        /// </summary>
        public static DropRiserData CreateDropRiser(Point3d startPoint, DropRiserOptions options)
        {
            options = options ?? new DropRiserOptions();
            var data = new DropRiserData
            {
                Id = $"DR-{++_counter:D3}",
                Type = options.Type,
                StartPoint = startPoint,
                DiameterMm = options.DiameterMm,
                StartElevMm = options.StartElevationMm,
                EndElevMm = options.EndElevationMm
            };

            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return data;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return data;

                    Database db = tx.Database;
                    string layer = options.PipeSystem == "Fire" ? "FIRE-PIPE" : "WATER-PIPE";

                    // حساب نقطة النهاية
                    double zEnd = options.Type == DropRiserType.DropDown || options.Type == DropRiserType.RiserDown
                        ? options.StartElevationMm - options.DropLengthMm
                        : options.StartElevationMm + options.DropLengthMm;

                    data.EndPoint = new Point3d(startPoint.X, startPoint.Y, zEnd);
                    data.EndElevMm = zEnd;
                    data.SlopePct = options.Type == DropRiserType.DropDown || options.Type == DropRiserType.RiserDown ? -100 : 100;

                    // رسم المواسير
                    EnsureLayer(tx, db, layer, 1);

                    // الخط الرأسي
                    var verticalPipe = new Line
                    {
                        StartPoint = data.StartPoint,
                        EndPoint = data.EndPoint,
                        Layer = layer
                    };
                    tx.AddNew(verticalPipe);
                    data.CreatedObjects.Add(verticalPipe.ObjectId);

                    // Elbow في النهاية
                    if (options.ShowElbow)
                    {
                        double elbowZ = data.EndPoint.Z;
                        var elbow = new Circle
                        {
                            Center = new Point3d(data.EndPoint.X, data.EndPoint.Y, elbowZ),
                            Radius = options.DiameterMm / 2,
                            Layer = layer
                        };
                        tx.AddNew(elbow);
                        data.CreatedObjects.Add(elbow.ObjectId);
                    }

                    // Tag
                    if (options.ShowTag)
                    {
                        string tagText = $"{options.Type}\nØ{options.DiameterMm:0}\nBOP {options.StartElevationMm:0}→{options.EndElevMm:0}";
                        var tag = new DBText
                        {
                            Position = new Point3d(data.StartPoint.X + 200, data.StartPoint.Y, data.StartPoint.Z),
                            Height = 60,
                            TextString = tagText,
                            Layer = $"{layer}-TAG"
                        };
                        tx.AddNew(tag);
                        data.Tag = tagText;
                    }

                    tx.Commit();
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PipeDropsRisers] خطأ: {ex.Message}");
            }

            return data;
        }

        /// <summary>
        /// إنشاء Riser symbol (رمز صعود/هبوط تنفيذي)
        /// </summary>
        public static ObjectId CreateRiserSymbol(Point3d location, bool goingUp, double diameterMm, string layer = "FIRE-PIPE")
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return ObjectId.Null;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return ObjectId.Null;

                    Database db = tx.Database;
                    EnsureLayer(tx, db, layer, 1);

                    // رسم سهم صعود/هبوط
                    double size = diameterMm * 2;
                    var arrow = new Polyline();
                    int idx = 0;

                    if (goingUp)
                    {
                        // Arrow pointing up
                        arrow.AddVertexAt(idx++, new Point2d(location.X, location.Y), 0, 0, 0);
                        arrow.AddVertexAt(idx++, new Point2d(location.X + size / 4, location.Y - size / 2), 0, 0, 0);
                        arrow.AddVertexAt(idx++, new Point2d(location.X - size / 4, location.Y - size / 2), 0, 0, 0);
                    }
                    else
                    {
                        // Arrow pointing down
                        arrow.AddVertexAt(idx++, new Point2d(location.X, location.Y), 0, 0, 0);
                        arrow.AddVertexAt(idx++, new Point2d(location.X + size / 4, location.Y + size / 2), 0, 0, 0);
                        arrow.AddVertexAt(idx++, new Point2d(location.X - size / 4, location.Y + size / 2), 0, 0, 0);
                    }
                    arrow.Closed = true;
                    arrow.Layer = layer;
                    tx.AddNew(arrow);

                    // Label
                    var label = new DBText
                    {
                        Position = new Point3d(location.X + size, location.Y, location.Z),
                        Height = 50,
                        TextString = goingUp ? "UP" : "DN",
                        Layer = $"{layer}-TAG"
                    };
                    tx.AddNew(label);

                    tx.Commit();
                    return arrow.ObjectId;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[PipeDropsRisers] خطأ: {ex.Message}");
                return ObjectId.Null;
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
