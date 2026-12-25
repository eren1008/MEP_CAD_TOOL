// =============================================================================
//  MepContinueResizeEngine.cs — أداة الاستمرار وتغيير الحجم
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public static class MepContinueResizeEngine
    {
        public static bool ContinueDuct(Point3d fromPoint, Point3d toPoint, double newWidthMm, double newHeightMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    var line = new Line { StartPoint = fromPoint, EndPoint = toPoint, Layer = "SD-DUCT" };
                    ms.AppendEntity(line);
                    tx.AddNewlyCreatedDBObject(line, true);
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[Continue] تم تمديد الصاج {newWidthMm}x{newHeightMm}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Continue] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
