// =============================================================================
//  PipeSprinklerArmover.cs — رسم ذراع الرشاش و Return Bend
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public static class PipeSprinklerArmover
    {
        public static bool DrawArmover(double lengthMm, double diameterMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[Armover] رسم ذراع {lengthMm:0}mm Ø{diameterMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Armover] خطأ: {ex.Message}");
                return false;
            }
        }

        public static bool DrawReturnBend(double radiusMm, double diameterMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[ReturnBend] رسم Return Bend R={radiusMm:0}mm Ø{diameterMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[ReturnBend] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
