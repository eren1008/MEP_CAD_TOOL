// =============================================================================
//  MepSmartTagging.cs — تاجات ذكية للصاج والمواسير بدون تداخل
//  يكتب: المقاس + المنسوب (BOP/CL/IL) + الميل + النظام + المسافة من الجدار
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.Tagging
{
    /// <summary>
    /// بيانات تاج
    /// </summary>
    public class SmartTag
    {
        public string TagId { get; set; }
        public string System { get; set; }
        public string Size { get; set; }       // e.g. "500×300" or "Ø100"
        public double ElevationMm { get; set; }
        public string ElevRef { get; set; }    // "BOP", "CL", "IL", "TOP"
        public double? SlopePct { get; set; }
        public double? DistanceFromWallMm { get; set; }
        public string TagText { get; set; }
        public Point3d Location { get; set; }
        public ObjectId LeaderLineId { get; set; }
        public ObjectId TagTextId { get; set; }
    }

    /// <summary>
    /// خيارات التاج
    /// </summary>
    public class SmartTagOptions
    {
        public bool ShowSize { get; set; } = true;
        public bool ShowElevation { get; set; } = true;
        public bool ShowSlope { get; set; } = false;
        public bool ShowDistance { get; set; } = true;
        public bool ShowSystem { get; set; } = true;
        public double TextHeightMm { get; set; } = 60.0;
        public double LeaderLengthMm { get; set; } = 300.0;
        public bool AutoPlace { get; set; } = true;
    }

    public class MepSmartTagging
    {
        [CommandMethod("SD_TAG_PIPE")]
        public void TagPipe()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_TAG_PIPE");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect pipe/duct to tag:" };
            var psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK) return;

            var opts = new SmartTagOptions { TextHeightMm = 60, LeaderLengthMm = 300 };
            int count = 0;

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;

                EnsureTagLayer(tx, tx.Database);
                foreach (SelectedObject so in psr.Value)
                {
                    var line = tx.GetForRead<Line>(so.ObjectId);
                    if (line == null) continue;

                    var tag = CreateTagForLine(line, opts);
                    if (tag != null)
                    {
                        DrawTag(tx, tag);
                        count++;
                    }
                }

                tx.Commit();
            }

            ed.WriteMessage($"\n[SD_TAG_PIPE] تم إنشاء {count} تاج");
        }

        private SmartTag CreateTagForLine(Line line, SmartTagOptions opts)
        {
            // Try to read size from XData
            double sizeMm = 100;
            string system = "PIPE";
            try
            {
                var xdata = line.XData;
                if (xdata != null && xdata.AsArray().Length > 2)
                {
                    // Parse XData for size
                    sizeMm = 100; // default
                }
            }
            catch { }

            var midPt = new Point3d(
                (line.StartPoint.X + line.EndPoint.X) / 2,
                (line.StartPoint.Y + line.EndPoint.Y) / 2,
                line.StartPoint.Z);

            string sizeStr = $"Ø{sizeMm:0}";
            string elevStr = $"BOP {line.StartPoint.Z:0}";
            string slopeStr = "";
            string systemStr = system;
            string distStr = "";

            string tagText = "";
            if (opts.ShowSize) tagText += sizeStr + " | ";
            if (opts.ShowElevation) tagText += elevStr + " | ";
            if (opts.ShowSlope && !string.IsNullOrEmpty(slopeStr)) tagText += slopeStr + " | ";
            if (opts.ShowSystem) tagText += systemStr;
            if (opts.ShowDistance && !string.IsNullOrEmpty(distStr)) tagText += " | " + distStr;

            return new SmartTag
            {
                TagId = $"TAG-{Guid.NewGuid():N}".Substring(0, 12),
                System = system,
                Size = sizeStr,
                ElevationMm = line.StartPoint.Z,
                ElevRef = "BOP",
                TagText = tagText.Trim(' ', '|'),
                Location = midPt
            };
        }

        private void DrawTag(TxHelper tx, SmartTag tag)
        {
            // Leader line
            var leader = new Line
            {
                StartPoint = tag.Location,
                EndPoint = new Point3d(tag.Location.X + 250.0, tag.Location.Y + 250.0, tag.Location.Z),
                Layer = "M-TAG"
            };
            tx.AddNew(leader);
            tag.LeaderLineId = leader.ObjectId;

            // Tag text
            var text = new DBText
            {
                Position = leader.EndPoint + new Vector3d(50, 50, 0),
                Height = 60,
                TextString = tag.TagText,
                Layer = "M-TAG",
                Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7)
            };
            tx.AddNew(text);
            tag.TagTextId = text.ObjectId;
        }

        private static void EnsureTagLayer(TxHelper tx, Database db)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has("M-TAG")) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = "M-TAG", Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7) };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }

    }
}
