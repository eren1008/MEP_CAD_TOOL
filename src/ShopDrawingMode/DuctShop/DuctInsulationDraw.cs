// =============================================================================
//  DuctInsulationDraw.cs — رسم العزل الخارجي/الداخلي للصاج
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.DuctShop
{
    public class DuctInsulationOptions
    {
        public double ThicknessMm { get; set; } = 25.0;
        public string Material { get; set; } = "Polyethylene Foam";
        public DuctInsulPos Position { get; set; } = DuctInsulPos.Outside;
        public bool DrawVaporBarrier { get; set; } = true;
        public bool DrawProtectiveJacket { get; set; } = false;
    }

    public static class DuctInsulationDraw
    {
        public static bool DrawInsulation(ObjectId ductId, DuctInsulationOptions opts)
        {
            opts = opts ?? new DuctInsulationOptions();
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;
                    var line = tx.GetForRead<Line>(ductId);
                    if (line == null) return false;

                    string layer = "M-DUCT-INSULATION";
                    DuctLayerManager.EnsureDuctLayers(tx, tx.Database, "Insulation");

                    Vector3d dir = line.EndPoint - line.StartPoint;
                    if (dir.Length < 1.0) return false;
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0).GetNormal() * opts.ThicknessMm;

                    tx.AddNew(new Line(line.StartPoint + perp, line.EndPoint + perp) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, 9) });
                    tx.AddNew(new Line(line.StartPoint - perp, line.EndPoint - perp) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, 9) });

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage($"\n[DuctInsulation] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
