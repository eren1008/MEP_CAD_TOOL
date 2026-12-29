// =============================================================================
//  DuctShopDrawEngine.cs — محرك رسم الصاج التنفيذي (Double-Line Duct Shop Drawing)
//  يدعم: SD_DRAW_DUCT, SD_DUCT_FITTING, SD_INSULATION
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

namespace HvacDuctPlugin.ShopDrawingMode.DuctShop
{
    public class DuctDrawOptions
    {
        public double WidthMm { get; set; } = 500;
        public double HeightMm { get; set; } = 300;
        public double ElevationMm { get; set; } = 3200;
        public DuctElevRef ElevRef { get; set; } = DuctElevRef.BOD;
        public bool DoubleLine { get; set; } = true;
        public string DuctShape { get; set; } = "Rectangular";
        public string DuctSystem { get; set; } = "Supply Air";
        public int Gauge { get; set; } = 26;
        public string Material { get; set; } = "Galvanized Steel";
        public bool ShowTag { get; set; } = true;
        public string LayerName { get; set; }
    }

    public class DuctDrawResult
    {
        public bool Success { get; set; }
        public List<ObjectId> CreatedDucts { get; } = new List<ObjectId>();
        public List<DuctFitting> CreatedFittings { get; } = new List<DuctFitting>();
        public double TotalAreaM2 { get; set; }
        public string StatusMessage { get; set; }
    }

    public class DuctShopDrawCommands
    {
        [CommandMethod("SD_DRAW_DUCT")]
        public void DrawShopDuct()
        {
            if (!GuardShopMode("SD_DRAW_DUCT")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var opts = GetDuctOptionsFromUser(ed);
            if (opts == null) return;

            var pStart = ed.GetPoint(new PromptPointOptions("\nPick duct start point:"));
            if (pStart.Status != PromptStatus.OK) return;

            string layer = opts.LayerName ?? $"M-DUCT-{opts.DuctSystem.Replace(" ", "-").ToUpperInvariant()}";
            var result = new DuctDrawResult { Success = false };

            try
            {
                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    DuctLayerManager.EnsureDuctLayers(tx, tx.Database, opts.DuctSystem);

                    Point3d lastPt = new Point3d(pStart.Value.X, pStart.Value.Y, opts.ElevationMm);
                    int segCount = 0;

                    while (true)
                    {
                        var jig = new DuctSegmentJig(lastPt, layer);
                        var dragRes = ed.Drag(jig);
                        if (dragRes.Status != PromptStatus.OK) break;

                        Point3d nextPt = new Point3d(jig.EndPoint.X, jig.EndPoint.Y, opts.ElevationMm);
                        double lenMm = lastPt.DistanceTo(nextPt);
                        if (lenMm < 1.0) break;

                        result.CreatedDucts.Add(tx.AddNew(new Line(lastPt, nextPt) { Layer = layer }));

                        if (opts.DoubleLine && opts.WidthMm > 1.0)
                        {
                            Vector3d dir = (nextPt - lastPt).GetNormal();
                            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0) * (opts.WidthMm / 2.0);
                            tx.AddNew(new Line(lastPt + perp, nextPt + perp) { Layer = layer });
                            tx.AddNew(new Line(lastPt - perp, nextPt - perp) { Layer = layer });
                        }

                        double perimM = 2.0 * (opts.WidthMm + opts.HeightMm) / 1000.0;
                        result.TotalAreaM2 += perimM * (lenMm / 1000.0);

                        if (opts.ShowTag)
                        {
                            Point3d mid = new Point3d((lastPt.X + nextPt.X) / 2.0, (lastPt.Y + nextPt.Y) / 2.0, opts.ElevationMm);
                            Vector3d segDir = (nextPt - lastPt).GetNormal();
                            double textRot = Math.Atan2(segDir.Y, segDir.X);
                            if (textRot > Math.PI / 2.0 || textRot <= -Math.PI / 2.0) textRot += Math.PI;
                            string sysPfx = GetSystemPrefix(opts.DuctSystem);
                            string tagTxt = $"{sysPfx} {opts.WidthMm:0}×{opts.HeightMm:0}";
                            double textH = Math.Max(35.0, Math.Min(90.0, Math.Min(opts.WidthMm * 0.42, (lenMm * 0.80) / Math.Max(4.0, tagTxt.Length * 0.62))));
                            var mt = new MText
                            {
                                Location = mid,
                                Rotation = textRot,
                                TextHeight = textH,
                                Attachment = AttachmentPoint.MiddleCenter,
                                Contents = tagTxt,
                                Layer = $"{layer}-TAG"
                            };
                            try { mt.BackgroundFill = true; mt.UseBackgroundColor = true; mt.BackgroundScaleFactor = 1.15; } catch { }
                            tx.AddNew(mt);

                            double estSpan = tagTxt.Length * textH * 0.68;
                            bool revSdFlow = sysPfx == "EX" || sysPfx == "RA" || sysPfx == "SE";
                            foreach (Entity arr in DuctGeometryBuilder.BuildFlowArrows(
                                lastPt, nextPt, opts.WidthMm, estSpan, revSdFlow, $"{layer}-TAG", 0, 1.0))
                            {
                                tx.AddNew(arr);
                            }
                        }
                        else
                        {
                            string sysPfx = GetSystemPrefix(opts.DuctSystem);
                            bool revSdFlow = sysPfx == "EX" || sysPfx == "RA" || sysPfx == "SE";
                            foreach (Entity arr in DuctGeometryBuilder.BuildFlowArrows(
                                lastPt, nextPt, opts.WidthMm, 0.0, revSdFlow, $"{layer}-TAG", 0, 1.0))
                            {
                                tx.AddNew(arr);
                            }
                        }

                        lastPt = nextPt;
                        segCount++;
                    }

                    if (segCount > 0)
                    {
                        result.Success = true;
                        result.StatusMessage = $"تم رسم {segCount} قطعة صاج {opts.WidthMm:0}×{opts.HeightMm:0} بمساحة {result.TotalAreaM2:0.00} m²";
                        tx.Commit();
                    }
                    else
                    {
                        tx.Abort("Cancelled");
                        result.StatusMessage = "تم الإلغاء.";
                    }
                }

                ed.WriteMessage($"\n[SD_DRAW_DUCT] {result.StatusMessage}");
            }
            catch (SysException ex)
            {
                ed.WriteMessage($"\n[SD_DRAW_DUCT] خطأ: {ex.Message}");
            }
        }

        [CommandMethod("SD_DUCT_FITTING")]
        public void InsertDuctFitting()
        {
            if (!GuardShopMode("SD_DUCT_FITTING")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var ppr = ed.GetPoint(new PromptPointOptions("\nPick duct fitting location:"));
            if (ppr.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nFitting type [Shoe/Angle45/Transition/Flex/AccessDoor/VCD/FSD/FD]:");
            pko.Keywords.Add("Shoe"); pko.Keywords.Add("Angle45"); pko.Keywords.Add("Transition");
            pko.Keywords.Add("Flex"); pko.Keywords.Add("AccessDoor");
            pko.Keywords.Add("VCD"); pko.Keywords.Add("FSD"); pko.Keywords.Add("FD");
            pko.Keywords.Default = "VCD";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            var pw = ed.GetDistance(new PromptDistanceOptions("\nDuct Width (mm):") { DefaultValue = 500, UseDefaultValue = true });
            if (pw.Status != PromptStatus.OK) return;
            var ph = ed.GetDistance(new PromptDistanceOptions("\nDuct Height (mm):") { DefaultValue = 300, UseDefaultValue = true });
            if (ph.Status != PromptStatus.OK) return;

            DuctFitting fit;
            switch (pkr.StringResult)
            {
                case "Shoe": fit = DuctFittingLibrary.CreateShoeTakeoff(pw.Value, ph.Value, pw.Value * 0.6, ph.Value * 0.8, ppr.Value); break;
                case "Angle45": fit = DuctFittingLibrary.CreateAngleTakeoff(pw.Value, ph.Value, pw.Value * 0.6, ph.Value * 0.8, ppr.Value); break;
                case "Transition": fit = DuctFittingLibrary.CreateTransition(pw.Value, ph.Value, Math.Max(150, pw.Value - 100), ph.Value, ppr.Value); break;
                case "Flex": fit = DuctFittingLibrary.CreateFlexibleConnector(pw.Value, ph.Value, ppr.Value); break;
                case "AccessDoor": fit = DuctFittingLibrary.CreateAccessDoor(pw.Value, ph.Value, ppr.Value); break;
                default: fit = DuctFittingLibrary.CreateDamper(pkr.StringResult, pw.Value, ph.Value, ppr.Value); break;
            }

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;
                DuctLayerManager.EnsureDuctLayers(tx, tx.Database, "Supply Air");
                Point3d c = ppr.Value;
                double halfW = pw.Value / 2.0;
                double halfL = Math.Max(fit.LengthMm / 2.0, 75.0);
                if (pkr.StringResult == "VCD" || pkr.StringResult == "FD" || pkr.StringResult == "FSD")
                {
                    DamperType dt = pkr.StringResult == "FSD" ? DamperType.FSD : (pkr.StringResult == "FD" ? DamperType.FD : DamperType.VCD);
                    var damperEnts = DamperGeometryBuilder.BuildLocalGeometry(dt, pw.Value, isPreview: false);
                    var disp = Matrix3d.Displacement(c - Point3d.Origin);
                    foreach (var ent in damperEnts)
                    {
                        ent.TransformBy(disp);
                        ent.Layer = dt == DamperType.VCD ? "M-DUCT-SUPPLY-AIR-FITTING" : DamperGeometryBuilder.FireDamperLayer;
                        ent.Color = Color.FromColorIndex(ColorMethod.ByAci, dt == DamperType.VCD ? (short)3 : (short)1);
                        tx.AddNew(ent);
                    }
                }
                else
                {
                    var box = new Polyline();
                    box.AddVertexAt(0, new Point2d(c.X - halfL, c.Y - halfW), 0, 0, 0);
                    box.AddVertexAt(1, new Point2d(c.X + halfL, c.Y - halfW), 0, 0, 0);
                    box.AddVertexAt(2, new Point2d(c.X + halfL, c.Y + halfW), 0, 0, 0);
                    box.AddVertexAt(3, new Point2d(c.X - halfL, c.Y + halfW), 0, 0, 0);
                    box.Closed = true;
                    box.Layer = "M-DUCT-SUPPLY-AIR-FITTING";
                    tx.AddNew(box);
                }
                tx.AddNew(new DBText
                {
                    Position = new Point3d(c.X - halfL, c.Y + halfW + 60.0, c.Z),
                    Height = 60.0,
                    TextString = fit.Label,
                    Layer = "M-DUCT-SUPPLY-AIR-TAG"
                });
                tx.Commit();
            }
            ed.WriteMessage($"\n[SD_DUCT_FITTING] ✅ تم إدراج {fit.Label}.");
        }

        [CommandMethod("SD_INSULATION")]
        public void RunDuctInsulation()
        {
            if (!GuardShopMode("SD_INSULATION")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect duct line(s) to insulate:" });
            if (psr.Status != PromptStatus.OK) return;

            var pt = ed.GetDistance(new PromptDistanceOptions("\nInsulation thickness (mm):") { DefaultValue = 25.0, UseDefaultValue = true });
            if (pt.Status != PromptStatus.OK) return;

            int okCount = 0;
            var opts = new DuctInsulationOptions { ThicknessMm = pt.Value };
            foreach (ObjectId id in psr.Value.GetObjectIds())
                if (DuctInsulationDraw.DrawInsulation(id, opts)) okCount++;
            ed.WriteMessage($"\n[SD_INSULATION] ✅ تم رسم العزل لـ {okCount} عنصر صاج بسماكة {pt.Value:0} mm.");
        }

        private static bool GuardShopMode(string cmdName)
        {
            if (!LicenseGuard.EnsureAuthorized()) return false;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand(cmdName);
                return false;
            }
            return true;
        }

        private DuctDrawOptions GetDuctOptionsFromUser(Editor ed)
        {
            var opts = new DuctDrawOptions();
            var rw = ed.GetDistance(new PromptDistanceOptions("\nDuct Width (mm):") { DefaultValue = 500, UseDefaultValue = true });
            if (rw.Status != PromptStatus.OK) return null;
            opts.WidthMm = rw.Value;

            var rh = ed.GetDistance(new PromptDistanceOptions("\nDuct Height (mm):") { DefaultValue = 300, UseDefaultValue = true });
            if (rh.Status != PromptStatus.OK) return null;
            opts.HeightMm = rh.Value;

            var re = ed.GetDistance(new PromptDistanceOptions("\nBOD Elevation (mm):") { DefaultValue = 3200, UseDefaultValue = true });
            if (re.Status != PromptStatus.OK) return null;
            opts.ElevationMm = re.Value;

            var pkoSys = new PromptKeywordOptions("\nDuct System [SA/RA/EX/FA/SE]:");
            pkoSys.Keywords.Add("SA"); pkoSys.Keywords.Add("RA"); pkoSys.Keywords.Add("EX"); pkoSys.Keywords.Add("FA"); pkoSys.Keywords.Add("SE");
            pkoSys.Keywords.Default = "SA";
            var pkrSys = ed.GetKeywords(pkoSys);
            if (pkrSys.Status == PromptStatus.OK)
                opts.DuctSystem = pkrSys.StringResult;

            return opts;
        }

        private static string GetSystemPrefix(string sys)
        {
            string s = (sys ?? "SA").Trim().ToUpperInvariant();
            if (s == "FA" || s.Contains("FRESH")) return "FA";
            if (s == "EX" || s == "EA" || s.Contains("EXHAUST")) return "EX";
            if (s == "RA" || s.Contains("RETURN")) return "RA";
            if (s == "SE" || s.Contains("SMOKE")) return "SE";
            return "SA";
        }
    }

    internal class DuctSegmentJig : EntityJig
    {
        private readonly Point3d _start;
        private Point3d _end;
        public Point3d EndPoint { get { return _end; } }

        public DuctSegmentJig(Point3d start, string layer)
            : base(new Line(start, start) { Layer = layer })
        {
            _start = start;
            _end = start;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var jpo = new JigPromptPointOptions("\nNext duct point (or ESC/ENTER to finish):")
            {
                BasePoint = _start,
                UseBasePoint = true,
                Cursor = CursorType.RubberBand
            };
            var res = prompts.AcquirePoint(jpo);
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (res.Value.IsEqualTo(_end, new Tolerance(1e-6, 1e-6))) return SamplerStatus.NoChange;
            _end = res.Value;
            return SamplerStatus.OK;
        }

        protected override bool Update()
        {
            var line = Entity as Line;
            if (line == null) return false;
            line.StartPoint = _start;
            line.EndPoint = _end;
            return true;
        }
    }

    internal static class DuctLayerManager
    {
        public static void EnsureDuctLayers(TxHelper tx, Database db, string system)
        {
            string prefix = $"M-DUCT-{system.Replace(" ", "-").ToUpperInvariant()}";
            EnsureLayer(tx, db, prefix, 3);
            EnsureLayer(tx, db, $"{prefix}-TAG", 7);
            EnsureLayer(tx, db, $"{prefix}-FITTING", 2);
        }

        private static void EnsureLayer(TxHelper tx, Database db, string layerName, short colorIndex)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord { Name = layerName, Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex) };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }
    }
}
