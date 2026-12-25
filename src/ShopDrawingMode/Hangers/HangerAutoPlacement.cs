// =============================================================================
//  HangerAutoPlacement.cs — توزيع تلقائي للحملات على مسارات الصاج/المواسير
//  مطابق NFPA 13 / SMACNA بمسافات قابلة للتعديل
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

namespace HvacDuctPlugin.ShopDrawingMode.Hangers
{
    /// <summary>
    /// نوع الحمال
    /// </summary>
    public enum HangerType
    {
        Trapeze = 0,           // Trapeze hanger (عرضي)
        ClevisHanger = 1,      // Clevis hanger
        AdjustableCleat = 2,   // Adjustable cleat
        EyeRod = 3,            // Eye rod
        Strap = 4,             // Strap hanger
        Maxi = 5,              // Maxi clamp
        WallBracket = 6        // Wall bracket
    }

    /// <summary>
    /// بيانات حمال
    /// </summary>
    public class HangerData
    {
        public string HangerId { get; set; }
        public HangerType Type { get; set; }
        public Point3d Location { get; set; }
        public double PipeDiameterMm { get; set; }
        public double RodSizeMm { get; set; } = 10.0;
        public double SpacingMm { get; set; } = 3000.0;
        public double ElevationMm { get; set; }
        public string LoadGroup { get; set; } = "A";
        public bool IsSupportingSprinkler { get; set; } = false;
        public ObjectId AcadObjectId { get; set; }
    }

    /// <summary>
    /// خيارات التوزيع
    /// </summary>
    public class HangerPlacementOptions
    {
        public double MaxSpacingMm { get; set; } = 3000.0;
        public double MinSpacingMm { get; set; } = 1500.0;
        public double RodSizeMm { get; set; } = 10.0;
        public HangerType DefaultHangerType { get; set; } = HangerType.Trapeze;
        public bool PlaceAtChanges { get; set; } = true;
        public bool PlaceAtJoints { get; set; } = true;
        public double PipeDiameterMm { get; set; } = 100.0;
    }

    public class HangerAutoPlacement
    {
        [CommandMethod("SD_PLACE_HANGERS")]
        public void PlaceHangers()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_PLACE_HANGERS");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect pipes/ducts for hanger placement:" };
            var psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK) return;

            var opts = new HangerPlacementOptions { MaxSpacingMm = 3000, PipeDiameterMm = 100 };

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;

                EnsureHangerLayer(tx, tx.Database);
                int count = 0;
                foreach (SelectedObject so in psr.Value)
                {
                    var line = tx.GetForRead<Line>(so.ObjectId);
                    if (line == null) continue;

                    double len = line.StartPoint.DistanceTo(line.EndPoint);
                    int hangerCount = (int)Math.Ceiling(len / opts.MaxSpacingMm);

                    for (int i = 0; i < hangerCount; i++)
                    {
                        double t = (i + 1) / (double)(hangerCount + 1);
                        Point3d pt = line.StartPoint + (line.EndPoint - line.StartPoint) * t;
                        pt = new Point3d(pt.X, pt.Y, line.StartPoint.Z);

                        var hanger = new Circle
                        {
                            Center = pt,
                            Radius = 50,
                            Layer = "M-HANGER",
                            Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7)
                        };
                        tx.AddNew(hanger);
                        count++;
                    }
                }

                tx.Commit();
                ed.WriteMessage($"\n[SD_PLACE_HANGERS] تم توزيع {count} حمال");
            }
        }

        [CommandMethod("SD_HANGER_TYPES")]
        public void ShowHangerTypes()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_HANGER_TYPES");
                return;
            }
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            ed.WriteMessage("\n=== مكتبة الحمّالات القياسية (SMACNA / NFPA 13) ===");
            foreach (var spec in HangerTypeLibrary.GetAllSpecs())
                ed.WriteMessage($"\n  • {spec.Description} ({spec.Standard}): Ø{spec.MinPipeDiameterMm:0}–Ø{spec.MaxPipeDiameterMm:0} mm | Rod M{spec.RodSizeMm:0} | {spec.WeightKg:0.00} kg");
            var pdr = ed.GetDistance(new PromptDistanceOptions("\nEnter Pipe/Duct size (mm) for recommendation:") { DefaultValue = 100.0, UseDefaultValue = true });
            if (pdr.Status == PromptStatus.OK)
            {
                var best = HangerTypeLibrary.GetBestHangerForDiameter(pdr.Value);
                ed.WriteMessage($"\n[SD_HANGER_TYPES] ✅ المقترح لقطر {pdr.Value:0} mm: {best.Description} (Rod M{best.RodSizeMm:0}, {best.Standard})");
            }
        }

        private static void EnsureHangerLayer(TxHelper tx, Database db)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has("M-HANGER")) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = "M-HANGER", Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7) };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }

    }
}
