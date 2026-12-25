// =============================================================================
//  MepSwapElevation.cs — تغيير المنسوب (Swap Elevation) للصاج والمواسير
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public class SwapElevationOptions
    {
        public double NewElevationMm { get; set; } = 3200.0;
        public ElevationReference ElevRef { get; set; } = ElevationReference.BOP;
        public bool MoveConnectedElements { get; set; } = true;
    }

    public enum ElevationReference { BOP = 0, CL = 1, IL = 2, TOP = 3 }

    public class MepSwapElevation
    {
        [CommandMethod("SD_SWAP_ELEVATION")]
        public void SwapElevation()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_SWAP_ELEVATION");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect pipes/ducts to change elevation:" };
            var psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK) return;

            var peo = new PromptDistanceOptions("\nNew elevation (mm)") { DefaultValue = 3200, UseDefaultValue = true };
            var per = ed.GetDistance(peo);
            if (per.Status != PromptStatus.OK) return;

            double newElev = per.Value;

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;

                foreach (SelectedObject so in psr.Value)
                {
                    var line = tx.GetForWrite<Line>(so.ObjectId);
                    if (line == null) continue;

                    // Move Z to new elevation
                    line.StartPoint = new Point3d(line.StartPoint.X, line.StartPoint.Y, newElev);
                    line.EndPoint = new Point3d(line.EndPoint.X, line.EndPoint.Y, newElev);
                }

                tx.Commit();
                ed.WriteMessage($"\n[SD_SWAP_ELEVATION] تم تغيير المنسوب إلى {newElev:0} mm");
            }
        }
    }
}
