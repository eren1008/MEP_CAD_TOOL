// =============================================================================
//  MepClashDetection.cs — فحص التعارضات بين العناصر
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.ClashChecker
{
    public class ClashResult
    {
        public string ClashId { get; set; }
        public ObjectId Object1Id { get; set; }
        public ObjectId Object2Id { get; set; }
        public string Object1Type { get; set; }
        public string Object2Type { get; set; }
        public Point3d ClashPoint { get; set; }
        public double DistanceMm { get; set; }
        public string Severity { get; set; }
        public string Description { get; set; }
        public bool IsResolved { get; set; }
    }

    public static class MepClashDetection
    {
        public static List<ClashResult> DetectClashes(double toleranceMm = 10.0)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<ClashResult>();
                doc.Editor.WriteMessage("\n[ClashChecker] فحص التعارضات...");
                var clashes = new List<ClashResult>();
                int count = 0;
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    var entities = new List<(ObjectId id, Entity ent)>();
                    foreach (ObjectId id in ms)
                    {
                        if (tx.GetObject(id, OpenMode.ForRead) is Entity ent)
                            entities.Add((id, ent));
                    }
                    for (int i = 0; i < entities.Count; i++)
                    {
                        for (int j = i + 1; j < entities.Count; j++)
                        {
                            if (entities[i].ent.Bounds.HasValue && entities[j].ent.Bounds.HasValue)
                            {
                                double dist = entities[i].ent.Bounds.Value.MinPoint.DistanceTo(entities[j].ent.Bounds.Value.MaxPoint);
                                if (dist < toleranceMm)
                                {
                                    clashes.Add(new ClashResult
                                    {
                                        ClashId = $"CLASH-{++count:D3}",
                                        Object1Id = entities[i].id,
                                        Object2Id = entities[j].id,
                                        Object1Type = entities[i].ent.GetType().Name,
                                        Object2Type = entities[j].ent.GetType().Name,
                                        ClashPoint = entities[i].ent.Bounds.Value.MinPoint,
                                        DistanceMm = dist,
                                        Severity = dist < 5 ? "High" : "Medium",
                                        Description = $"تعارض بين {entities[i].ent.GetType().Name} و {entities[j].ent.GetType().Name}",
                                        IsResolved = false
                                    });
                                }
                            }
                        }
                    }
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[ClashChecker] تم العثور على {clashes.Count} تعارض");
                return clashes;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[ClashChecker] خطأ: {ex.Message}");
                return new List<ClashResult>();
            }
        }
    }
}
