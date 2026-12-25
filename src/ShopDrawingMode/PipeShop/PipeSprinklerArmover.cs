// =============================================================================
//  PipeSprinklerArmover.cs — توصيل الرشاشات بالذراع (Arm-over / Return Bend)
//  مع ارتفاعات CL/BOP/IL دقيقة وميل Slope%
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    /// <summary>
    /// نوع التوصيل
    /// </summary>
    public enum SprinklerConnectionType
    {
        Armover = 0,         // ذراع جانبي
        ReturnBend = 1,      // منحنى رجوع
        FlexibleHose = 2,    // خرطة مرنة
        DirectOnPipe = 3     // مباشر على المواسير
    }

    /// <summary>
    /// خيارات توصيل الرشاش
    /// </summary>
    public class SprinklerConnectionOptions
    {
        public double SprinklerSpacingMm { get; set; } = 3600.0;
        public double ArmoverLengthMm { get; set; } = 600.0;
        public double ReturnBendRadiusMm { get; set; } = 100.0;
        public double FlexibleHoseLengthMm { get; set; } = 900.0;
        public SprinklerConnectionType ConnectionType { get; set; } = SprinklerConnectionType.Armover;
        public double BopElevationMm { get; set; } = 3200.0;
        public double SlopePct { get; set; } = 0.0;
        public bool ShowTag { get; set; } = true;
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class PipeSprinklerArmover
    {
        private static int _counter = 0;

        /// <summary>
        /// إنشاء توصيل رشاش من خط المواسير الرئيسي
        /// </summary>
        public static bool CreateSprinklerConnection(Point3d pipeCenter, Point3d sprinklerLocation,
            SprinklerConnectionOptions options)
        {
            options = options ?? new SprinklerConnectionOptions();
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    Database db = tx.Database;
                    string layer = "FIRE-SPRINKLER";
                    EnsureLayer(tx, db, layer, 1);
                    EnsureLayer(tx, db, $"{layer}-TAG", 7);

                    double od = 25; // 25mm branch pipe
                    double bop = options.BopElevationMm;

                    if (options.ConnectionType == SprinklerConnectionType.Armover)
                    {
                        // Arm-over: drop from main + horizontal arm + elbow + flexible hose
                        var drop = new Line
                        {
                            StartPoint = new Point3d(pipeCenter.X, pipeCenter.Y, bop),
                            EndPoint = new Point3d(pipeCenter.X, pipeCenter.Y, bop - 200),
                            Layer = layer
                        };
                        tx.AddNew(drop);

                        var arm = new Line
                        {
                            StartPoint = new Point3d(pipeCenter.X, pipeCenter.Y, bop - 200),
                            EndPoint = new Point3d(sprinklerLocation.X, sprinklerLocation.Y, bop - 200),
                            Layer = layer
                        };
                        tx.AddNew(arm);

                        // Flexible hose tag
                        if (options.ShowTag)
                        {
                            var tag = new DBText
                            {
                                Position = new Point3d(sprinklerLocation.X + 100, sprinklerLocation.Y, bop - 200),
                                Height = 40,
                                TextString = $"SPK\nØ{od:0}\nBOP {bop:0}",
                                Layer = $"{layer}-TAG"
                            };
                            tx.AddNew(tag);
                        }
                    }
                    else if (options.ConnectionType == SprinklerConnectionType.ReturnBend)
                    {
                        // Return bend: drop + 180° bend back
                        var drop = new Line
                        {
                            StartPoint = new Point3d(pipeCenter.X, pipeCenter.Y, bop),
                            EndPoint = new Point3d(pipeCenter.X, pipeCenter.Y, bop - 300),
                            Layer = layer
                        };
                        tx.AddNew(drop);

                        var bend = new Circle
                        {
                            Center = new Point3d(pipeCenter.X, pipeCenter.Y, bop - 300),
                            Radius = options.ReturnBendRadiusMm,
                            Layer = layer
                        };
                        tx.AddNew(bend);
                    }

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[SprinklerArmover] خطأ: {ex.Message}");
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
