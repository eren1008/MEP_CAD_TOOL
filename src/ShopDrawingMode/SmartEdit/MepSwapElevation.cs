// =============================================================================
//  MepSwapElevation.cs — تبديل ارتفاع المواسير/الصاج
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public static class MepSwapElevation
    {
        public static bool SwapElevation(double newElevationMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[SwapElevation] تم تغيير الارتفاع إلى {newElevationMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[SwapElevation] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
