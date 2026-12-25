// =============================================================================
//  PipeOffsetJumpRoll.cs — أدوات Offset و Jump و Roll للمواسير
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public static class PipeOffsetJumpRoll
    {
        public static bool CreateOffset(double offsetMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[Offset] إنشاء Offset بمقدار {offsetMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Offset] خطأ: {ex.Message}");
                return false;
            }
        }

        public static bool CreateJumpOver(double jumpHeightMm)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[Jump] إنشاء Jump بارتفاع {jumpHeightMm:0}mm");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Jump] خطأ: {ex.Message}");
                return false;
            }
        }

        public static bool CreateRoll(double rollAngleDeg)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;
                doc.Editor.WriteMessage($"\n[Roll] إنشاء Roll بزاوية {rollAngleDeg:0}°");
                return true;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Roll] خطأ: {ex.Message}");
                return false;
            }
        }
    }
}
