// =============================================================================
//  DuctShopDrawEngine.cs — محرك رسم الصاج للشوب دروينج
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.DuctShop
{
    public static class DuctShopDrawEngine
    {
        public static bool DrawDuct(double widthMm, double heightMm, double lengthMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[DuctShop] رسم صاج {widthMm:0}×{heightMm:0}mm طول {lengthMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[DuctShop] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
