// =============================================================================
//  PipeDropsRisers.cs — رسم Drops و Risers تنفيذية
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public static class PipeDropsRisers
    {
        public static bool DrawDrop(double x, double y, double fromElevMm, double toElevMm, double diameterMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    var line = new Line { StartPoint = new Point3d(x, y, fromElevMm), EndPoint = new Point3d(x, y, toElevMm), Layer = "SD-PIPE" };
                    ms.AppendEntity(line);
                    tx.AddNewlyCreatedDBObject(line, true);
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[Drop] Drop Ø{diameterMm:0}mm from {fromElevMm:0} to {toElevMm:0}");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Drop] خطأ: {ex.Message}");
                return false;
            }
        }

        public static bool DrawRiser(double x, double y, double fromElevMm, double toElevMm, double diameterMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    var line = new Line { StartPoint = new Point3d(x, y, fromElevMm), EndPoint = new Point3d(x, y, toElevMm), Layer = "SD-PIPE" };
                    line.ColorIndex = 1;
                    ms.AppendEntity(line);
                    tx.AddNewlyCreatedDBObject(line, true);
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[Riser] Riser Ø{diameterMm:0}mm from {fromElevMm:0} to {toElevMm:0}");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Riser] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
