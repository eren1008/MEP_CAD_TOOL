// =============================================================================
//  MepSmartTagging.cs — تاجات ذكية للمواسير والصاج
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.Tagging
{
    public class SmartTag
    {
        public string TagId { get; set; }
        public string SystemType { get; set; }
        public double DiameterMm { get; set; }
        public double ElevationMm { get; set; }
        public double SlopePercent { get; set; }
        public string Material { get; set; }
        public string TagText { get; set; }
        public ObjectId AcadObjectId { get; set; }
    }

    public static class MepSmartTagging
    {
        public static List<SmartTag> GenerateTagsForSelection(IEnumerable<ObjectId> selectedIds)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<SmartTag>();
                var tags = new List<SmartTag>();
                int count = 0;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in selectedIds)
                    {
                        if (tx.GetObject(id, OpenMode.ForRead) is Entity ent)
                        {
                            tags.Add(new SmartTag
                            {
                                TagId = $"TAG-{++count:D3}",
                                SystemType = "PIPE",
                                DiameterMm = 50.0,
                                ElevationMm = 0.0,
                                SlopePercent = 0.0,
                                Material = "Steel",
                                TagText = $"\u00d8{50} | CL:{0:0} | 0.0%",
                                AcadObjectId = id
                            });
                        }
                    }
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[Tagging] تم إنشاء {tags.Count} تاج");
                return tags;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[Tagging] خطأ: {ex.Message}");
                return new List<SmartTag>();
            }
        }
    }
}
