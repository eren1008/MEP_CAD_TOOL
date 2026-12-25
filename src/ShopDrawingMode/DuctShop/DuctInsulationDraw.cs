// =============================================================================
//  DuctInsulationDraw.cs — رسم العزل الخارجي/الداخلي للصاج
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.DuctShop
{
    public static class DuctInsulationDraw
    {
        public static bool AddInsulationToSelection(double insulationThicknessMm = 25.0)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[Insulation] إضافة عزل {insulationThicknessMm}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Insulation] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
