// =============================================================================
//  LegendAutoGenerator.cs — توليد Legend تلقائي
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.BOQ
{
    public class LegendItem
    {
        public string Symbol { get; set; }
        public string Description { get; set; }
        public string Layer { get; set; }
    }

    public static class LegendAutoGenerator
    {
        public static List<LegendItem> GenerateLegend()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<LegendItem>();
                doc.Editor.WriteMessage("\n[Legend] توليد Legend تلقائي...");
                var items = new List<LegendItem>
                {
                    new LegendItem { Symbol = "○", Description = "Sprinkler Pendent", Layer = "SD-PIPE" },
                    new LegendItem { Symbol = "◇", Description = "Valve", Layer = "SD-PIPE" },
                    new LegendItem { Symbol = "▭", Description = "Duct", Layer = "SD-DUCT" },
                    new LegendItem { Symbol = "⬡", Description = "Diffuser", Layer = "SD-DUCT" },
                    new LegendItem { Symbol = "⏚", Description = "Hanger", Layer = "SD-HANGER" }
                };
                doc.Editor.WriteMessage($"\n[Legend] تم توليد {items.Count} عنصر");
                return items;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Legend] خطأ: {ex.Message}");
                return new List<LegendItem>();
            }
        }
    }
}
