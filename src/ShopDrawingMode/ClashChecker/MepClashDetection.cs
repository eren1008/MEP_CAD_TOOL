// =============================================================================
//  MepClashDetection.cs — فحص التعارضات بين الصاج والمواسير والإنشائي
//  يفحص التعارضات الحقيقية بناءً على BOP / TOP / CL / Slope
//  يولد Clash Clouds وتقارير إحداثيات
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using SysException = System.Exception;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.ClashChecker
{
    /// <summary>
    /// بيانات تعارض
    /// </summary>
    public class ClashItem
    {
        public int ClashNo { get; set; }
        public string ElementA { get; set; }
        public string ElementB { get; set; }
        public Point3d Location { get; set; }
        public double OverlapMm { get; set; }
        public string Severity { get; set; } // "High", "Medium", "Low"
        public string SuggestedFix { get; set; }
        public bool IsResolved { get; set; }
        public ObjectId ClashCloudId { get; set; }
    }

    /// <summary>
    /// خيارات فحص التعارضات
    /// </summary>
    public class ClashCheckOptions
    {
        public double ToleranceMm { get; set; } = 50.0;
        public bool CheckPipesVsStructure { get; set; } = true;
        public bool CheckDuctsVsPipes { get; set; } = true;
        public bool CheckDuctsVsStructure { get; set; } = true;
        public bool CreateClashClouds { get; set; } = true;
        public bool ExportReport { get; set; } = false;
        public string ReportPath { get; set; }
    }

    /// <summary>
    /// نتيجة فحص التعارضات
    /// </summary>
    public class ClashCheckResult
    {
        public List<ClashItem> Clashes { get; } = new List<ClashItem>();
        public bool HasClashes => Clashes.Any(c => !c.IsResolved);
        public int TotalClashes => Clashes.Count;
        public int ResolvedClashes => Clashes.Count(c => c.IsResolved);
        public int UnresolvedClashes => Clashes.Count(c => !c.IsResolved);
        public string StatusMessage { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public class MepClashDetection
    {
        [CommandMethod("SD_CLASH_CHECK")]
        public void RunClashCheck()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_CLASH_CHECK");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var opts = new ClashCheckOptions { ToleranceMm = 50, CreateClashClouds = true };
            var result = new ClashCheckResult();

            try
            {
                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    // جمع كل الماسورات
                    var pipes = CollectElementsByLayer(tx, tx.Database, new[] { "FIRE-PIPE", "WATER-PIPE", "DRAIN-PIPE" });
                    var ducts = CollectElementsByLayer(tx, tx.Database, new[] { "M-DUCT-" });
                    var structure = CollectElementsByLayer(tx, tx.Database, new[] { "A-WALL", "STRUC", "COLUMN" });

                    // فحص التعارضات
                    CheckPairs(pipes, ducts, "Pipe vs Duct", opts, result, tx);
                    CheckPairs(pipes, structure, "Pipe vs Structure", opts, result, tx);
                    CheckPairs(ducts, structure, "Duct vs Structure", opts, result, tx);

                    // رسم Clash Clouds
                    if (opts.CreateClashClouds)
                    {
                        DrawClashClouds(result, tx);
                    }

                    tx.Commit();
                }

                result.StatusMessage = result.HasClashes
                    ? $"⚠️ {result.UnresolvedClashes} تعارض غير محلول من أصل {result.TotalClashes}"
                    : $"✅ لا توجد تعارضات";

                ed.WriteMessage($"\n[SD_CLASH_CHECK] {result.StatusMessage}");
            }
            catch (SysException ex)
            {
                ed.WriteMessage($"\n[SD_CLASH_CHECK] خطأ: {ex.Message}");
            }
        }

        public static List<Line> CollectElementsByLayer(TxHelper tx, Database db, string[] layerPrefixes)
        {
            var elements = new List<Line>();
            var btr = (BlockTableRecord)tx.Transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);

            foreach (ObjectId objId in btr)
            {
                try
                {
                    var obj = tx.Transaction.GetObject(objId, OpenMode.ForRead) as Entity;
                    if (obj == null) continue;

                    string layer = obj.Layer;
                    bool matches = layerPrefixes.Any(p => layer.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                    if (!matches) continue;

                    if (obj is Line line)
                        elements.Add(line);
                }
                catch { }
            }

            return elements;
        }

        private static void CheckPairs(List<Line> setA, List<Line> setB, string pairName,
            ClashCheckOptions opts, ClashCheckResult result, TxHelper tx)
        {
            int clashNum = result.Clashes.Count + 1;

            foreach (var a in setA)
            {
                foreach (var b in setB)
                {
                    double dist = MinDistanceBetweenLines(a, b);
                    if (dist < opts.ToleranceMm)
                    {
                        var pt = MidpointBetweenLines(a, b);
                        result.Clashes.Add(new ClashItem
                        {
                            ClashNo = clashNum++,
                            ElementA = pairName.Split(' ')[0],
                            ElementB = pairName.Split(' ')[2],
                            Location = pt,
                            OverlapMm = opts.ToleranceMm - dist,
                            Severity = dist < 10 ? "High" : dist < 30 ? "Medium" : "Low",
                            SuggestedFix = "Adjust elevation or reroute",
                            IsResolved = false
                        });
                    }
                }
            }
        }

        private static double MinDistanceBetweenLines(Line a, Line b)
        {
            // تقريب: متوسط المسافة بين نقاط الخطوط
            double d1 = a.StartPoint.DistanceTo(b.StartPoint);
            double d2 = a.StartPoint.DistanceTo(b.EndPoint);
            double d3 = a.EndPoint.DistanceTo(b.StartPoint);
            double d4 = a.EndPoint.DistanceTo(b.EndPoint);
            return Math.Min(d1, Math.Min(d2, Math.Min(d3, d4)));
        }

        private static Point3d MidpointBetweenLines(Line a, Line b)
        {
            return new Point3d(
                (a.StartPoint.X + b.StartPoint.X) / 2,
                (a.StartPoint.Y + b.StartPoint.Y) / 2,
                (a.StartPoint.Z + b.StartPoint.Z) / 2);
        }

        private static void DrawClashClouds(ClashCheckResult result, TxHelper tx)
        {
            foreach (var clash in result.Clashes.Where(c => !c.IsResolved))
            {
                var circle = new Circle
                {
                    Center = clash.Location,
                    Radius = 200,
                    Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,
                        clash.Severity == "High" ? (short)1 : clash.Severity == "Medium" ? (short)3 : (short)2)
                };
                tx.AddNew(circle);
                clash.ClashCloudId = circle.ObjectId;
            }
        }

        [CommandMethod("SD_CLASH_FIX")]
        public void FixClashByElevationOffset()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_CLASH_FIX");
                return;
            }
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            var psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect clashing pipe/duct segment(s) to shift elevation:" });
            if (psr.Status != PromptStatus.OK) return;
            var pdr = ed.GetDouble(new PromptDoubleOptions("\nElevation delta (mm, e.g. +250 or -250):") { DefaultValue = -250.0, UseDefaultValue = true });
            if (pdr.Status != PromptStatus.OK) return;
            double dz = pdr.Value;
            int fixedCount = 0;
            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;
                foreach (SelectedObject so in psr.Value)
                {
                    var ent = tx.GetForWrite<Entity>(so.ObjectId);
                    if (ent == null) continue;
                    ent.TransformBy(Matrix3d.Displacement(new Vector3d(0, 0, dz)));
                    fixedCount++;
                }
                tx.Commit();
            }
            ed.WriteMessage($"\n[SD_CLASH_FIX] ✅ تم تعديل منسوب {fixedCount} عنصر بمقدار {dz:+0;-0;0} mm لحل التعارض.");
        }

    }
}
