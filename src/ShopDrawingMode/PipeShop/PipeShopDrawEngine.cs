// =============================================================================
//  PipeShopDrawEngine.cs — محرك رسم المواسير التفاعلي (True-OD Pipe Shop Drawing)
//  يدعم: SD_DRAW_PIPE, SD_PIPE_OFFSET, SD_JUMP_ROLL, SD_DROPS_RISERS,
//        SD_SPRINKLER_ARM, SD_FITTING_TEE, SD_FITTING_ELBOW
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

namespace HvacDuctPlugin.ShopDrawingMode.PipeShop
{
    public class PipeDrawOptions
    {
        public double NominalDiameterMm { get; set; } = 50.0;
        public double ElevationMm { get; set; } = 3200.0;
        public PipeElevRef ElevRef { get; set; } = PipeElevRef.BOP;
        public bool DoubleLine { get; set; } = true;
        public string Material { get; set; } = "Steel";
        public string Schedule { get; set; } = "PN20";
        public string PipeSystem { get; set; } = "Fire";
        public string PipeCategory { get; set; } = "Fire Fighting";
        public bool ShowTag { get; set; } = true;
        public bool ShowElevation { get; set; } = true;
        public double SlopePct { get; set; } = 0.0;
        public string SlopeDirection { get; set; } = "None";
        public string LayerName { get; set; }
    }

    public class PipeDrawResult
    {
        public bool Success { get; set; }
        public List<ObjectId> CreatedPipes { get; } = new List<ObjectId>();
        public List<PipeFitting> CreatedFittings { get; } = new List<PipeFitting>();
        public double TotalLengthMm { get; set; }
        public string StatusMessage { get; set; }
    }

    public class PipeShopDrawCommands
    {
        [CommandMethod("SD_DRAW_PIPE")]
        public void DrawShopPipe()
        {
            if (!GuardShopMode("SD_DRAW_PIPE")) return;

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var opts = GetDrawOptionsFromUser(ed);
            if (opts == null) return;

            var pStartRes = ed.GetPoint(new PromptPointOptions("\nPick pipe start point:"));
            if (pStartRes.Status != PromptStatus.OK) return;

            string prefix = opts.PipeSystem == "Fire" ? "FIRE" : opts.PipeSystem == "Drainage" ? "DRAIN" : "WATER";
            string layer = opts.LayerName ?? $"{prefix}-PIPE";
            short aci = opts.PipeSystem == "Fire" ? (short)1 : opts.PipeSystem == "Drainage" ? (short)6 : (short)3;
            double od = PipeFittingLibrary.GetPipeOD(opts.NominalDiameterMm, opts.Material);
            var result = new PipeDrawResult { Success = false };

            try
            {
                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    PipeLayerManager.EnsurePipeLayers(tx, db, opts.PipeSystem);

                    Point3d lastPt = new Point3d(pStartRes.Value.X, pStartRes.Value.Y, opts.ElevationMm);
                    int segCount = 0;

                    while (true)
                    {
                        var jig = new PipeSegmentJig(lastPt, layer, aci);
                        var dragRes = ed.Drag(jig);
                        if (dragRes.Status != PromptStatus.OK) break;

                        Point3d nextPt = new Point3d(jig.EndPoint.X, jig.EndPoint.Y, opts.ElevationMm);
                        double segLen = lastPt.DistanceTo(nextPt);
                        if (segLen < 1.0) break;

                        var cl = new Line(lastPt, nextPt) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, aci) };
                        result.CreatedPipes.Add(tx.AddNew(cl));
                        result.TotalLengthMm += segLen;

                        if (opts.DoubleLine && od > 1.0)
                        {
                            Vector3d dir = (nextPt - lastPt).GetNormal();
                            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0) * (od / 2.0);
                            tx.AddNew(new Line(lastPt + perp, nextPt + perp) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, aci) });
                            tx.AddNew(new Line(lastPt - perp, nextPt - perp) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, aci) });
                        }

                        if (segCount > 0)
                        {
                            var elbow = PipeFittingLibrary.CreateElbow90(od, lastPt);
                            result.CreatedFittings.Add(elbow);
                            tx.AddNew(new Circle(lastPt, Vector3d.ZAxis, od * 0.6) { Layer = $"{prefix}-FITTING" });
                        }

                        if (opts.ShowTag)
                        {
                            Point3d mid = new Point3d((lastPt.X + nextPt.X) / 2.0, (lastPt.Y + nextPt.Y) / 2.0, opts.ElevationMm);
                            tx.AddNew(new DBText
                            {
                                Position = new Point3d(mid.X, mid.Y + od * 0.8 + 40.0, opts.ElevationMm),
                                Height = 60.0,
                                TextString = $"DN{opts.NominalDiameterMm:0} (OD {od:0.#}) | {opts.ElevRef} {opts.ElevationMm:0}",
                                Layer = $"{prefix}-PIPE-TAG"
                            });
                        }

                        lastPt = nextPt;
                        segCount++;
                    }

                    if (segCount > 0)
                    {
                        result.Success = true;
                        result.StatusMessage = $"تم رسم {segCount} قطعة ماسورة DN{opts.NominalDiameterMm:0} (OD={od:0.#} mm) بطول إجمالي {result.TotalLengthMm / 1000.0:0.00} m";
                        tx.Commit();
                    }
                    else
                    {
                        tx.Abort("Cancelled");
                        result.StatusMessage = "تم الإلغاء.";
                    }
                }

                ed.WriteMessage($"\n[SD_DRAW_PIPE] {result.StatusMessage}");
            }
            catch (SysException ex)
            {
                ed.WriteMessage($"\n[SD_DRAW_PIPE] خطأ: {ex.Message}");
            }
        }

        [CommandMethod("SD_PIPE_OFFSET")]
        public void RunPipeOffset()
        {
            if (!GuardShopMode("SD_PIPE_OFFSET")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var psr = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect pipe line(s) for offset:" });
            if (psr.Status != PromptStatus.OK) return;

            var pdr = ed.GetDistance(new PromptDistanceOptions("\nOffset distance (mm):") { DefaultValue = 500.0, UseDefaultValue = true });
            if (pdr.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nOffset type [Parallel/Perpendicular]:");
            pko.Keywords.Add("Parallel");
            pko.Keywords.Add("Perpendicular");
            pko.Keywords.Default = "Parallel";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            var opts = new PipeOffsetOptions
            {
                OffsetDistanceMm = pdr.Value,
                OffsetType = pkr.StringResult == "Perpendicular" ? PipeOffsetType.Perpendicular : PipeOffsetType.Parallel,
                UseElbows = true
            };

            bool ok = PipeOffsetJumpRoll.ApplyOffset(psr.Value.GetObjectIds(), opts);
            ed.WriteMessage(ok ? "\n[SD_PIPE_OFFSET] ✅ تم تنفيذ الـ Offset بنجاح." : "\n[SD_PIPE_OFFSET] تعذر تنفيذ الـ Offset.");
        }

        [CommandMethod("SD_JUMP_ROLL")]
        public void RunJumpOrRoll()
        {
            if (!GuardShopMode("SD_JUMP_ROLL")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var peo = new PromptEntityOptions("\nSelect pipe line for Jump/Roll:");
            peo.SetRejectMessage("\nSelect a Line entity.");
            peo.AddAllowedClass(typeof(Line), true);
            var per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nOperation [Jump/Roll]:");
            pko.Keywords.Add("Jump");
            pko.Keywords.Add("Roll");
            pko.Keywords.Default = "Jump";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            bool ok;
            if (pkr.StringResult == "Roll")
            {
                var par = ed.GetDouble(new PromptDoubleOptions("\nRoll angle (degrees):") { DefaultValue = 45.0, UseDefaultValue = true });
                if (par.Status != PromptStatus.OK) return;
                ok = PipeOffsetJumpRoll.ApplyRoll(per.ObjectId, new PipeRollOptions { RollAngleDeg = par.Value });
            }
            else
            {
                var phr = ed.GetDistance(new PromptDistanceOptions("\nJump height (mm):") { DefaultValue = 400.0, UseDefaultValue = true });
                if (phr.Status != PromptStatus.OK) return;
                ok = PipeOffsetJumpRoll.ApplyJump(per.ObjectId, new PipeJumpOptions { JumpHeightMm = phr.Value });
            }

            ed.WriteMessage(ok ? "\n[SD_JUMP_ROLL] ✅ تم تنفيذ التعدية بنجاح." : "\n[SD_JUMP_ROLL] تعذر التنفيذ.");
        }

        [CommandMethod("SD_DROPS_RISERS")]
        public void RunDropsRisers()
        {
            if (!GuardShopMode("SD_DROPS_RISERS")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var ppr = ed.GetPoint(new PromptPointOptions("\nPick Drop/Riser location:"));
            if (ppr.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nType [DropDown/DropUp/RiserUp/RiserDown]:");
            pko.Keywords.Add("DropDown");
            pko.Keywords.Add("DropUp");
            pko.Keywords.Add("RiserUp");
            pko.Keywords.Add("RiserDown");
            pko.Keywords.Default = "DropDown";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            var pdr = ed.GetDistance(new PromptDistanceOptions("\nNominal Diameter DN (mm):") { DefaultValue = 65.0, UseDefaultValue = true });
            if (pdr.Status != PromptStatus.OK) return;

            DropRiserType dtype = DropRiserType.DropDown;
            if (pkr.StringResult == "DropUp") dtype = DropRiserType.DropUp;
            else if (pkr.StringResult == "RiserUp") dtype = DropRiserType.RiserUp;
            else if (pkr.StringResult == "RiserDown") dtype = DropRiserType.RiserDown;

            var data = PipeDropsRisers.CreateDropRiser(ppr.Value, new DropRiserOptions { DiameterMm = pdr.Value, Type = dtype });
            bool goingUp = dtype == DropRiserType.DropUp || dtype == DropRiserType.RiserUp;
            PipeDropsRisers.CreateRiserSymbol(ppr.Value, goingUp, pdr.Value);
            ed.WriteMessage($"\n[SD_DROPS_RISERS] ✅ تم إنشاء {data.Id} ({dtype}) بقطر DN{pdr.Value:0}.");
        }

        [CommandMethod("SD_SPRINKLER_ARM")]
        public void RunSprinklerArmover()
        {
            if (!GuardShopMode("SD_SPRINKLER_ARM")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var p1 = ed.GetPoint(new PromptPointOptions("\nPick connection point on branch pipe:"));
            if (p1.Status != PromptStatus.OK) return;

            var p2 = ed.GetPoint(new PromptPointOptions("\nPick sprinkler head location:") { BasePoint = p1.Value, UseBasePoint = true });
            if (p2.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nConnection type [Armover/ReturnBend]:");
            pko.Keywords.Add("Armover");
            pko.Keywords.Add("ReturnBend");
            pko.Keywords.Default = "Armover";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            bool ok = PipeSprinklerArmover.CreateSprinklerConnection(p1.Value, p2.Value, new SprinklerConnectionOptions
            {
                ConnectionType = pkr.StringResult == "ReturnBend" ? SprinklerConnectionType.ReturnBend : SprinklerConnectionType.Armover
            });
            ed.WriteMessage(ok ? "\n[SD_SPRINKLER_ARM] ✅ تم رسم توصيلة الرشاش." : "\n[SD_SPRINKLER_ARM] تعذر رسم التوصيلة.");
        }

        [CommandMethod("SD_FITTING_TEE")]
        public void RunFittingTee()
        {
            if (!GuardShopMode("SD_FITTING_TEE")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var ppr = ed.GetPoint(new PromptPointOptions("\nPick Tee insertion point:"));
            if (ppr.Status != PromptStatus.OK) return;

            var pdMain = ed.GetDistance(new PromptDistanceOptions("\nMain Pipe DN (mm):") { DefaultValue = 100.0, UseDefaultValue = true });
            if (pdMain.Status != PromptStatus.OK) return;

            var pdBranch = ed.GetDistance(new PromptDistanceOptions("\nBranch Pipe DN (mm):") { DefaultValue = 50.0, UseDefaultValue = true });
            if (pdBranch.Status != PromptStatus.OK) return;

            double mainOd = PipeFittingLibrary.GetPipeOD(pdMain.Value);
            double branchOd = PipeFittingLibrary.GetPipeOD(pdBranch.Value);
            var tee = Math.Abs(mainOd - branchOd) < 1.0
                ? PipeFittingLibrary.CreateTeeEqual(mainOd, ppr.Value)
                : PipeFittingLibrary.CreateTeeReducing(mainOd, branchOd, ppr.Value);

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;
                PipeLayerManager.EnsurePipeLayers(tx, tx.Database, "Fire");
                Point3d c = ppr.Value;
                double half = Math.Max(mainOd, 100.0);
                tx.AddNew(new Line(new Point3d(c.X - half, c.Y, c.Z), new Point3d(c.X + half, c.Y, c.Z)) { Layer = "FIRE-FITTING" });
                tx.AddNew(new Line(c, new Point3d(c.X, c.Y + half, c.Z)) { Layer = "FIRE-FITTING" });
                tx.AddNew(new DBText { Position = new Point3d(c.X + half * 0.4, c.Y + half * 0.4, c.Z), Height = 50.0, TextString = tee.Label, Layer = "FIRE-PIPE-TAG" });
                tx.Commit();
            }
            ed.WriteMessage($"\n[SD_FITTING_TEE] ✅ تم إدراج {tee.Label}.");
        }

        [CommandMethod("SD_FITTING_ELBOW")]
        public void RunFittingElbow()
        {
            if (!GuardShopMode("SD_FITTING_ELBOW")) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var ppr = ed.GetPoint(new PromptPointOptions("\nPick Elbow insertion point:"));
            if (ppr.Status != PromptStatus.OK) return;

            var pd = ed.GetDistance(new PromptDistanceOptions("\nPipe DN (mm):") { DefaultValue = 80.0, UseDefaultValue = true });
            if (pd.Status != PromptStatus.OK) return;

            var pko = new PromptKeywordOptions("\nElbow angle [90/45]:");
            pko.Keywords.Add("90");
            pko.Keywords.Add("45");
            pko.Keywords.Default = "90";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return;

            double od = PipeFittingLibrary.GetPipeOD(pd.Value);
            var elb = pkr.StringResult == "45"
                ? PipeFittingLibrary.CreateElbow45(od, ppr.Value)
                : PipeFittingLibrary.CreateElbow90(od, ppr.Value);

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;
                PipeLayerManager.EnsurePipeLayers(tx, tx.Database, "Fire");
                Point3d c = ppr.Value;
                double r = Math.Max(elb.RadiusMm, 50.0);
                double endAng = pkr.StringResult == "45" ? Math.PI / 4.0 : Math.PI / 2.0;
                tx.AddNew(new Arc(c, r, 0.0, endAng) { Layer = "FIRE-FITTING" });
                tx.AddNew(new DBText { Position = new Point3d(c.X + r + 30.0, c.Y + 30.0, c.Z), Height = 50.0, TextString = elb.Label, Layer = "FIRE-PIPE-TAG" });
                tx.Commit();
            }
            ed.WriteMessage($"\n[SD_FITTING_ELBOW] ✅ تم إدراج {elb.Label}.");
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

        private PipeDrawOptions GetDrawOptionsFromUser(Editor ed)
        {
            var opts = new PipeDrawOptions();
            var pdr = ed.GetDistance(new PromptDistanceOptions("\nNominal Diameter (DN):") { DefaultValue = 50, UseDefaultValue = true });
            if (pdr.Status != PromptStatus.OK) return null;
            opts.NominalDiameterMm = pdr.Value;

            var per = ed.GetDistance(new PromptDistanceOptions("\nElevation (BOP mm):") { DefaultValue = 3200, UseDefaultValue = true });
            if (per.Status != PromptStatus.OK) return null;
            opts.ElevationMm = per.Value;

            var pko = new PromptKeywordOptions("\nPipe System [Fire/Water/Drainage]:");
            pko.Keywords.Add("Fire");
            pko.Keywords.Add("Water");
            pko.Keywords.Add("Drainage");
            pko.Keywords.Default = "Fire";
            var pkr = ed.GetKeywords(pko);
            if (pkr.Status != PromptStatus.OK) return null;
            opts.PipeSystem = pkr.StringResult;

            return opts;
        }
    }

    internal class PipeSegmentJig : EntityJig
    {
        private readonly Point3d _startPt;
        private Point3d _endPt;
        public Point3d EndPoint { get { return _endPt; } }

        public PipeSegmentJig(Point3d startPt, string layer, short aci)
            : base(new Line(startPt, startPt) { Layer = layer, Color = Color.FromColorIndex(ColorMethod.ByAci, aci) })
        {
            _startPt = startPt;
            _endPt = startPt;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var jpo = new JigPromptPointOptions("\nNext pipe point (or ESC/ENTER to finish):")
            {
                BasePoint = _startPt,
                UseBasePoint = true,
                Cursor = CursorType.RubberBand
            };
            var res = prompts.AcquirePoint(jpo);
            if (res.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            if (res.Value.IsEqualTo(_endPt, new Tolerance(1e-6, 1e-6))) return SamplerStatus.NoChange;
            _endPt = res.Value;
            return SamplerStatus.OK;
        }

        protected override bool Update()
        {
            var line = Entity as Line;
            if (line == null) return false;
            line.StartPoint = _startPt;
            line.EndPoint = _endPt;
            return true;
        }
    }

    internal static class PipeLayerManager
    {
        public static void EnsurePipeLayers(TxHelper tx, Database db, string system)
        {
            string prefix = system == "Fire" ? "FIRE" : system == "Drainage" ? "DRAIN" : "WATER";
            string[] layers = { $"{prefix}-PIPE", $"{prefix}-PIPE-TAG", $"{prefix}-VALVE", $"{prefix}-FITTING" };
            short[] colors = { system == "Fire" ? (short)1 : (short)3, 7, 1, 2 };
            for (int i = 0; i < layers.Length; i++) EnsureLayer(tx, db, layers[i], colors[i]);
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
