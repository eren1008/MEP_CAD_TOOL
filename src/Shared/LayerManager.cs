// =============================================================================
//  LayerManager.cs — إدارة الطبقات القياسية
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Colors;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class LayerManager
    {
        private static readonly Dictionary<string, (short colorIndex, string lineType)> StandardLayers
            = new Dictionary<string, short, string>()
        {
            { "ARCH-WALL", (7, "Continuous") },
            { "ARCH-COLUMN", (7, "Continuous") },
            { "ARCH-DOOR", (7, "Continuous") },
            { "ARCH-GRID", (9, "Continuous") },
            { "SD-PIPE", (3, "Continuous") },
            { "SD-DUCT", (4, "Continuous") },
            { "SD-HANGER", (6, "Continuous") },
            { "SD-INSUL", (8, "Continuous") },
            { "DES-FIRE", (1, "Continuous") },
            { "DES-HVAC", (5, "Continuous") },
            { "DES-LS", (2, "Continuous") },
            { "DES-FA", (7, "Dashed") }
        };

        /// <summary>
        /// إنشاء طبقة قياسية إذا لم تكن موجودة
        /// </summary>
        public static void EnsureStandardLayer(string layerName, short colorIndex, string lineType)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    LayerTable lt = (LayerTable)tx.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    
                    if (!lt.Has(layerName))
                    {
                        lt.UpgradeOpen();
                        LayerTableRecord ltr = new LayerTableRecord
                        {
                            Name = layerName,
                            Color = Color.FromColorIndex(ColorMethod.ByColor, colorIndex)
                        };
                        lt.Add(ltr);
                        tx.AddNewlyCreatedDBObject(ltr, true);
                    }

                    tx.Commit();
                }
            }
            catch { /* صامت */ }
        }

        /// <summary>
        /// تطبيق طبقة على كائن
        /// </summary>
        public static void ApplyLayer(Entity entity, string layerName)
        {
            try
            {
                entity.Layer = layerName;
            }
            catch { /* صامت */ }
        }
    }
}
