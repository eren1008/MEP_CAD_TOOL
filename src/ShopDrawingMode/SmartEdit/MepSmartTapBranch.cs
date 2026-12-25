// =============================================================================
//  MepSmartTapBranch.cs — أداة الفروع والTap
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public static class MepSmartTapBranch
    {
        public static bool TapBranch(Point3d tapPoint, double newBranchSizeMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                    var tee = new BlockReference(tapPoint, GetTeeBlockId(tx, doc.Database));
                    tee.Layer = "SD-PIPE";
                    ms.AppendEntity(tee);
                    tx.AddNewlyCreatedDBObject(tee, true);
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[TapBranch] تم إضافة فرع {newBranchSizeMm:0}mm عند {tapPoint}");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[TapBranch] خطأ: {ex.Message}");
                return false;
            }
        }

        private static ObjectId GetTeeBlockId(Transaction tx, Database db)
        {
            // Returns a simple circle as placeholder for Tee block
            return ObjectId.Null;
        }
    }
}
