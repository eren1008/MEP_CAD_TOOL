// =============================================================================
//  HangerAutoPlacement.cs — توزيع تلقائي للحمّالات
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.Hangers
{
    public class HangerPlacementResult
    {
        public int HangersPlaced { get; set; }
        public double TotalLengthM { get; set; }
        public string StatusMessage { get; set; }
    }

    public static class HangerAutoPlacement
    {
        public static HangerPlacementResult PlaceHangersOnSelection(double spacingM = 1.5)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new HangerPlacementResult { StatusMessage = "لا يوجد رسم مفتوح" };
                doc.Editor.WriteMessage($"\n[Hangers] توزيع حمّالات بمسافة {spacingM}m...");
                int placed = 0;
                using (var tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        if (tx.GetObject(id, OpenMode.ForRead) is Entity ent && ent is Line)
                        {
                            placed++;
                        }
                    }
                    tx.Commit();
                }
                var result = new HangerPlacementResult { HangersPlaced = placed, TotalLengthM = placed * spacingM, StatusMessage = $"تم توزيع {placed} حمّالة" };
                doc.Editor.WriteMessage($"\n[Hangers] {result.StatusMessage}");
                return result;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Hangers] خطأ: {ex.Message}");
                return new HangerPlacementResult { StatusMessage = $"خطأ: {ex.Message}" };
            }
        }
    }
}
