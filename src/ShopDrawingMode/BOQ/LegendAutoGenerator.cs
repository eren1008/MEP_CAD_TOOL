// =============================================================================
//  LegendAutoGenerator.cs — توليد Legend تلقائي للوحة الشوب دروينج
//  يولد Legend يحتوي فقط على العناصر المستخدمة فعلياً في اللوحة
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.BOQ
{
    public class LegendItem
    {
        public string Layer { get; set; }
        public string Description { get; set; }
        public short Color { get; set; }
        public string Linetype { get; set; }
        public double LineweightMm { get; set; }
        public int OccurrenceCount { get; set; }
    }

    public class LegendData
    {
        public string ProjectName { get; set; }
        public string DrawingNo { get; set; }
        public string Rev { get; set; } = "A";
        public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
        public string Scale { get; set; } = "1:100";
        public List<LegendItem> Items { get; } = new List<LegendItem>();
        public bool IsGenerated { get; set; }
    }

    public class LegendAutoGenerator
    {
        [CommandMethod("SD_LEGEND_AUTO")]
        public void GenerateLegend()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_LEGEND_AUTO");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var legend = CollectLegendFromDrawing(doc);
            if (legend.Items.Count == 0)
            {
                ed.WriteMessage("\n[SD_LEGEND_AUTO] لم يتم العثور على عناصر");
                return;
            }

            DrawLegendInDrawing(legend);
            ed.WriteMessage($"\n[SD_LEGEND_AUTO] تم توليد Legend: {legend.Items.Count} عنصر");
        }

        public static LegendData CollectLegendFromDrawing(Document doc)
        {
            var legend = new LegendData
            {
                ProjectName = Path.GetFileNameWithoutExtension(doc.Name),
                DrawingNo = "SH-001",
                IsGenerated = true
            };

            try
            {
                using (var tx = TxHelper.StartRead(doc))
                {
                    if (!tx.IsValid) return legend;

                    var btr = (BlockTableRecord)tx.Transaction.GetObject(doc.Database.CurrentSpaceId, OpenMode.ForRead);
                    var layerGroups = btr
                        .Cast<ObjectId>()
                        .Select(id => tx.Transaction.GetObject(id, OpenMode.ForRead) as Entity)
                        .Where(e => e != null)
                        .GroupBy(e => e.Layer)
                        .ToList();

                    foreach (var group in layerGroups)
                    {
                        var sample = group.First();
                        legend.Items.Add(new LegendItem
                        {
                            Layer = group.Key,
                            Description = GetLayerDescription(group.Key),
                            Color = sample.Color != null ? sample.Color.ColorIndex : (short)7,
                            Linetype = sample.Linetype ?? "Continuous",
                            LineweightMm = (int)sample.LineWeight > 0 ? (int)sample.LineWeight / 100.0 : 0.25,
                            OccurrenceCount = group.Count()
                        });
                    }
                }
            }
            catch { }

            return legend;
        }

        private static string GetLayerDescription(string layerName)
        {
            if (layerName.StartsWith("FIRE-")) return "Fire Fighting System";
            if (layerName.StartsWith("M-DUCT-")) return "HVAC Ductwork";
            if (layerName.StartsWith("WATER-")) return "Water Supply System";
            if (layerName.StartsWith("DRAIN-")) return "Drainage System";
            if (layerName.StartsWith("M-")) return "MEP System";
            if (layerName.StartsWith("A-")) return "Architectural Element";
            if (layerName.StartsWith("STRUC")) return "Structural Element";
            return "General";
        }

        private static void DrawLegendInDrawing(LegendData legend)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    Database db = tx.Database;
                    EnsureLayer(tx, db, "M-LEGEND", 7);

                    double x = 100, y = 100;
                    double lineLen = 500;
                    double textGap = 200;
                    double rowHeight = 150;

                    // Title
                    var title = new DBText
                    {
                        Position = new Point3d(x, y, 0),
                        Height = 100,
                        TextString = "LEGEND",
                        Layer = "M-LEGEND"
                    };
                    tx.AddNew(title);
                    y -= 200;

                    foreach (var item in legend.Items)
                    {
                        // Line sample
                        var line = new Line
                        {
                            StartPoint = new Point3d(x, y, 0),
                            EndPoint = new Point3d(x + lineLen, y, 0),
                            Layer = item.Layer,
                            Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, item.Color)
                        };
                        tx.AddNew(line);

                        // Text
                        var text = new DBText
                        {
                            Position = new Point3d(x + lineLen + textGap, y, 0),
                            Height = 60,
                            TextString = $"{item.Description} [{item.Layer}] ({item.OccurrenceCount})",
                            Layer = "M-LEGEND"
                        };
                        tx.AddNew(text);

                        y -= rowHeight;
                    }

                    tx.Commit();
                }
            }
            catch { }
        }

        private static void EnsureLayer(TxHelper tx, Database db, string layerName, short colorIndex)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex)
            };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }
    }
}
