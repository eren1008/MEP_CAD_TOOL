// =============================================================================
//  FireRatingWallManager.cs — تصنيف وفحص حواجز الحريق
//  مطابق SBC 201 / NFPA 101
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.DesignMode.LifeSafety
{
    public enum FireRating { NonRated, FD30, FD60, FD90, FD120, SmokeBarrier }

    public class FireRatedWall
    {
        public ObjectId WallId { get; set; }
        public string WallLayer { get; set; }
        public FireRating Rating { get; set; }
        public string RatingLabel { get; set; }
        public List<string> DoorIds { get; } = new List<string>();
        public string Status { get; set; }
    }

    public static class FireRatingWallManager
    {
        private static readonly Dictionary<string, FireRating> LayerRatingMap = new Dictionary<string, FireRating>(StringComparer.OrdinalIgnoreCase)
        {
            { "A-WALL", FireRating.FD60 },
            { "A-WALL-FIRE", FireRating.FD90 },
            { "A-WALL-PART", FireRating.FD30 },
            { "A-WALL-SMOKE", FireRating.SmokeBarrier }
        };

        public static List<FireRatedWall> RateAllWalls()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<FireRatedWall>();
                doc.Editor.WriteMessage("\n[FireRatingWallManager] تصنيف حواجز الحريق...");
                var walls = new List<FireRatedWall>();
                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId id in ms)
                    {
                        Entity ent = tx.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        string layer = ent.Layer?.ToUpperInvariant() ?? "";
                        if (LayerRatingMap.TryGetValue(layer, out FireRating rating))
                        {
                            walls.Add(new FireRatedWall
                            {
                                WallId = id, WallLayer = layer, Rating = rating,
                                RatingLabel = rating == FireRating.SmokeBarrier ? "SMOKE BARRIER" : $"FD{rating}",
                                Status = "مصنّف"
                            });
                        }
                    }
                    tx.Commit();
                }
                doc.Editor.WriteMessage($"\n[FireRatingWallManager] تم تصنيف {walls.Count} حاجز حريق");
                return walls;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[FireRatingWallManager] خطأ: {ex.Message}");
                return new List<FireRatedWall>();
            }
        }

        public static FireRating GetRatingForLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return FireRating.NonRated;
            return LayerRatingMap.TryGetValue(layerName.ToUpperInvariant(), out FireRating rating) ? rating : FireRating.NonRated;
        }

        public static string GetRatingLabel(FireRating rating)
        {
            return rating == FireRating.SmokeBarrier ? "SMOKE BARRIER" : $"FD{rating}";
        }
    }
}
