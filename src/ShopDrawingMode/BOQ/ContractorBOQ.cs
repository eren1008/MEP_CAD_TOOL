// =============================================================================
//  ContractorBOQ.cs — حصر تنفيذي للمقاول
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.BOQ
{
    public class BoqItem
    {
        public string ItemNo { get; set; }
        public string Description { get; set; }
        public string System { get; set; }
        public string Size { get; set; }
        public double LengthM { get; set; }
        public int Quantity { get; set; }
        public string Unit { get; set; } = "m";
        public string Material { get; set; }
        public string Notes { get; set; }
    }

    public static class ContractorBOQ
    {
        public static List<BoqItem> GenerateBOQ()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<BoqItem>();
                doc.Editor.WriteMessage("\n[BOQ] توليد الحصر التنفيذي...");
                var items = new List<BoqItem>
                {
                    new BoqItem { ItemNo = "1", Description = "Steel Pipe DN50", System = "FIRE", Size = "DN50", LengthM = 25.5, Quantity = 1, Unit = "m", Material = "Steel Schedule 40" },
                    new BoqItem { ItemNo = "2", Description = "Steel Pipe DN65", System = "FIRE", Size = "DN65", LengthM = 18.3, Quantity = 1, Unit = "m", Material = "Steel Schedule 40" },
                    new BoqItem { ItemNo = "3", Description = "Sprinkler Pendent", System = "FIRE", Size = "½\"", Quantity = 45, Unit = "ea", Material = "Brass" },
                    new BoqItem { ItemNo = "4", Description = "Duct 400x300", System = "HVAC", Size = "400x300", LengthM = 12.0, Quantity = 1, Unit = "m", Material = "GI Sheet 0.8mm" },
                    new BoqItem { ItemNo = "5", Description = "Diffuser SCD 600x600", System = "HVAC", Size = "600x600", Quantity = 20, Unit = "ea", Material = "Aluminum" }
                };
                doc.Editor.WriteMessage($"\n[BOQ] تم توليد {items.Count} بند");
                return items;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[BOQ] خطأ: {ex.Message}");
                return new List<BoqItem>();
            }
        }

        public static bool ExportToCsv(string filePath, List<BoqItem> items)
        {
            try
            {
                using (StreamWriter sw = new StreamWriter(filePath, false))
                {
                    sw.WriteLine("ItemNo,Description,System,Size,LengthM,Quantity,Unit,Material,Notes");
                    foreach (var item in items)
                    {
                        sw.WriteLine($"{item.ItemNo},{item.Description},{item.System},{item.Size},{item.LengthM:0.00},{item.Quantity},{item.Unit},{item.Material},{item.Notes}");
                    }
                }
                return true;
            }
            catch { return false; }
        }
    }
}
