// =============================================================================
//  PipeShopDrawEngine.cs — محرك رسم المواسير للشوب دروينج
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public static class PipeShopDrawEngine
    {
        public static bool DrawPipe(double diameterMm, double lengthMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[PipeShop] رسم مواسير Ø{diameterMm:0}mm طول {lengthMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[PipeShop] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
