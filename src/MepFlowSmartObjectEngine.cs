using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum SmartGripKind
    {
        DuctStartStretch = 0,
        DuctEndStretch = 1,
        CenterMove = 2,
        DuctResizeLeft = 3,
        DuctResizeRight = 4,
        DuctContinueStart = 5,
        DuctContinueEnd = 6,
        AccSlideLeft = 7,
        AccSlideRight = 8,
        AccRotate90 = 9
    }

    public class CachedConnectedRun
    {
        public Point3d Start { get; set; }
        public Point3d End { get; set; }
        public Vector3d Dir { get; set; }
        public double LengthDrw { get; set; }
        public double WidthMm { get; set; }
        public short ColorIndex { get; set; }
        public bool TouchAtEnd { get; set; }
    }

    // =========================================================================
    // 1. مصنع الكائنات الذكية (Smart Parametric MEP Block Factory)
    //    يبني كل قطعة صاج أو كوع أو مسلوب أو ماسورة أو فليكس ككيان BlockReference واحد ذكي!
    // =========================================================================
    public static class SmartMepBlockFactory
    {
        public static BlockReference CreateSmartBlock(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            SmartMepDef def,
            Point3d worldPos,
            double worldRotRad,
            double sc)
        {
            MepFlowXDataHelper.EnsureLayer(tr, db, def.LayerName, def.ColorIndex);
            MepFlowXDataHelper.EnsureLayer(tr, db, DuctGeometryBuilder.CenterLayer, 8);
            MepFlowXDataHelper.EnsureLayer(tr, db, DuctGeometryBuilder.TagLayer, 7);
            if (def.Kind.StartsWith("PIPE"))
            {
                MepFlowXDataHelper.EnsureLayer(tr, db, PipeCatalog.PipeCenterLayer, 8);
                MepFlowXDataHelper.EnsureLayer(tr, db, PipeCatalog.PipeTagLayer, 7);
            }
            if (def.InsulThickMm > 0.5)
                MepFlowXDataHelper.EnsureLayer(tr, db, DuctExtraXDataHelper.InsulationLayer, 30);

            ObjectId btrId = CreateAnonymousBlockDef(tr, db, def, worldRotRad, sc);

            var br = new BlockReference(new Point3d(worldPos.X, worldPos.Y, 0.0), btrId)
            {
                Rotation = NormalizeAngle(worldRotRad),
                Layer = def.LayerName,
                ColorIndex = def.ColorIndex,
                ScaleFactors = new Scale3d(1.0, 1.0, 1.0)
            };

            space.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            def.AttachTo(tr, db, br);
            return br;
        }

        public static void RebuildSmartBlock(
            Transaction tr,
            Database db,
            BlockReference br,
            SmartMepDef def,
            Point3d newWorldPos,
            double newWorldRotRad,
            double sc)
        {
            if (br == null || br.IsErased) return;
            br.UpgradeOpen();
            br.Position = new Point3d(newWorldPos.X, newWorldPos.Y, 0.0);
            br.Rotation = NormalizeAngle(newWorldRotRad);
            br.ScaleFactors = new Scale3d(1.0, 1.0, 1.0);
            br.Layer = def.LayerName;
            br.ColorIndex = def.ColorIndex;

            bool needNewDef = true;
            BlockTableRecord existingBtr = null;
            if (!br.BlockTableRecord.IsNull && !br.BlockTableRecord.IsErased)
            {
                existingBtr = tr.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (existingBtr != null && !existingBtr.IsLayout && existingBtr.Name.StartsWith("*U", StringComparison.OrdinalIgnoreCase))
                {
                    ObjectIdCollection refIds = existingBtr.GetBlockReferenceIds(true, false);
                    if (refIds.Count <= 1)
                        needNewDef = false;
                }
            }

            if (needNewDef)
            {
                ObjectId newBtrId = CreateAnonymousBlockDef(tr, db, def, newWorldRotRad, sc);
                br.BlockTableRecord = newBtrId;
            }
            else if (existingBtr != null)
            {
                existingBtr.UpgradeOpen();
                foreach (ObjectId cid in existingBtr)
                {
                    if (!cid.IsNull && !cid.IsErased)
                        (tr.GetObject(cid, OpenMode.ForWrite) as Entity)?.Erase();
                }
                foreach (Entity e in BuildLocalEntities(def, newWorldRotRad, sc))
                {
                    existingBtr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }
            }

            def.AttachTo(tr, db, br);
            br.RecordGraphicsModified(true);
        }

        private static ObjectId CreateAnonymousBlockDef(
            Transaction tr, Database db, SmartMepDef def, double worldRotRad, double sc)
        {
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            var btr = new BlockTableRecord
            {
                Name = "*U",
                Origin = Point3d.Origin
            };
            ObjectId btrId = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            foreach (Entity e in BuildLocalEntities(def, worldRotRad, sc))
            {
                btr.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }
            return btrId;
        }

        private static List<Entity> BuildLocalEntities(SmartMepDef def, double worldRotRad, double sc)
        {
            if (def.Kind == "DUCT") return BuildDuctLocal(def, worldRotRad, sc);
            if (def.Kind == "DUCT_ELBOW") return BuildDuctElbowLocal(def, sc);
            if (def.Kind == "DUCT_REDUCER") return BuildDuctReducerLocal(def, sc);
            if (def.Kind == "PIPE") return BuildPipeLocal(def, worldRotRad, sc);
            if (def.Kind == "PIPE_ELBOW") return BuildPipeElbowLocal(def, sc);
            if (def.Kind == "PIPE_REDUCER") return BuildPipeReducerLocal(def, sc);
            if (def.Kind == "FLEX") return BuildFlexLocal(def, sc);
            if (def.Kind == "RISER") return BuildRiserLocal(def, sc);
            return BuildDuctLocal(def, worldRotRad, sc);
        }

        private static List<Entity> BuildDuctLocal(SmartMepDef def, double worldRotRad, double sc)
        {
            var ents = new List<Entity>();
            double len = Math.Max(20.0 * sc, def.LengthDrw);
            double wDrw = Math.Max(25.0, def.WidthMm) * sc;
            double hw = wDrw * 0.5;
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "M-DUCT-SUP" : def.LayerName;

            ents.Add(new AcadLine(new Point3d(0, hw, 0), new Point3d(len, hw, 0)) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(new Point3d(0, -hw, 0), new Point3d(len, -hw, 0)) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(new Point3d(0, 0, 0), new Point3d(len, 0, 0)) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 });

            if (def.HasStartFlange)
                ents.Add(new AcadLine(new Point3d(0, hw, 0), new Point3d(0, -hw, 0)) { Layer = lyr, ColorIndex = col });
            if (def.HasEndFlange)
                ents.Add(new AcadLine(new Point3d(len, hw, 0), new Point3d(len, -hw, 0)) { Layer = lyr, ColorIndex = col });

            if (def.InsulThickMm > 0.5 && def.InsulPos != "NONE")
            {
                bool isOut = def.InsulPos != "INSIDE";
                double th = def.InsulThickMm * sc;
                double off = isOut ? (hw + th) : Math.Max(hw * 0.35, hw - th);
                short insCol = isOut ? (short)30 : (short)6;

                ents.Add(new AcadLine(new Point3d(0, off, 0), new Point3d(len, off, 0)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
                ents.Add(new AcadLine(new Point3d(0, -off, 0), new Point3d(len, -off, 0)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });

                double step = Math.Max(th * 3.5, 180.0 * sc);
                for (double x = step * 0.5; x < len - step * 0.3; x += step)
                {
                    ents.Add(new AcadLine(new Point3d(x, hw, 0), new Point3d(x + th * 0.7, off, 0)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
                    ents.Add(new AcadLine(new Point3d(x, -hw, 0), new Point3d(x + th * 0.7, -off, 0)) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
                }
            }

            if (def.ShowTag && len >= 240.0 * sc)
            {
                bool flipped = IsAngleFlipped(worldRotRad);
                string sysPfx = string.IsNullOrWhiteSpace(def.Prefix) ? "SA" : def.Prefix.Trim().ToUpperInvariant();
                if (sysPfx == "EA") sysPfx = "EX";
                string sizeStr = def.Shape == "ROUND" ? $"Ø{def.WidthMm:0}" : $"{def.WidthMm:0}×{def.HeightMm:0}";
                string elevStr = (def.ShowElev && len >= 950.0 * sc && wDrw >= 260.0 * sc)
                    ? $" BOD {(def.StartZBottomMm >= 0 ? "+" : "")}{def.StartZBottomMm:0}"
                    : "";
                string insStr = (def.InsulThickMm > 0.5 && def.InsulPos != "NONE" && len >= 1100.0 * sc)
                    ? $" [{(def.InsulPos == "INSIDE" ? "INT" : "EXT")}]"
                    : "";
                string tagText = $"{sysPfx} {sizeStr}{elevStr}{insStr}";

                double maxHByWidth = wDrw * 0.44;
                double maxHByLen = (len * 0.82) / Math.Max(4.0, tagText.Length * 0.62);
                double textH = Math.Max(32.0 * sc, Math.Min(95.0 * sc, Math.Min(maxHByWidth, maxHByLen)));

                var mt = new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = new Point3d(len * 0.5, 0.0, 0.0),
                    Rotation = flipped ? Math.PI : 0.0,
                    TextHeight = textH,
                    Attachment = AttachmentPoint.MiddleCenter,
                    ColorIndex = col,
                    Contents = tagText
                };
                try
                {
                    mt.BackgroundFill = true;
                    mt.UseBackgroundColor = true;
                    mt.BackgroundScaleFactor = 1.15;
                }
                catch { }
                ents.Add(mt);

                double textSpan = tagText.Length * textH * 0.68;
                bool revFlow = sysPfx == "EX" || sysPfx == "EA" || sysPfx == "RA" || sysPfx == "SE";
                ents.AddRange(DuctGeometryBuilder.BuildFlowArrows(
                    Point3d.Origin, new Point3d(len, 0.0, 0.0), wDrw, textSpan, revFlow, DuctGeometryBuilder.TagLayer, col, sc));
            }
            else if (len >= 240.0 * sc)
            {
                string sysPfx = string.IsNullOrWhiteSpace(def.Prefix) ? "SA" : def.Prefix.Trim().ToUpperInvariant();
                bool revFlow = sysPfx == "EX" || sysPfx == "EA" || sysPfx == "RA" || sysPfx == "SE";
                ents.AddRange(DuctGeometryBuilder.BuildFlowArrows(
                    Point3d.Origin, new Point3d(len, 0.0, 0.0), wDrw, 0.0, revFlow, DuctGeometryBuilder.TagLayer, col, sc));
            }

            return ents;
        }

        private static List<Entity> BuildDuctElbowLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            if (!def.TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw))
                return ents;

            double wDrw = Math.Max(25.0, def.WidthMm) * sc;
            double hw = wDrw * 0.5;
            double rIn = Math.Max(2.0 * sc, rc - hw);
            double rOut = rc + hw;
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "M-DUCT-SUP" : def.LayerName;

            Point3d ctr = new Point3d(0.0, isCcw ? rc : -rc, 0.0);
            double a1 = isCcw ? (1.5 * Math.PI) : (0.5 * Math.PI);
            double a2 = isCcw ? NormalizeAngle(a1 + sweepRad) : NormalizeAngle(a1 - sweepRad);
            double sa = isCcw ? a1 : a2;
            double ea = isCcw ? a2 : a1;

            ents.Add(new Arc(ctr, Vector3d.ZAxis, rIn, sa, ea) { Layer = lyr, ColorIndex = col });
            ents.Add(new Arc(ctr, Vector3d.ZAxis, rOut, sa, ea) { Layer = lyr, ColorIndex = col });
            ents.Add(new Arc(ctr, Vector3d.ZAxis, rc, sa, ea) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 });

            Vector3d u1 = new Vector3d(Math.Cos(a1), Math.Sin(a1), 0.0);
            Vector3d u2 = new Vector3d(Math.Cos(a2), Math.Sin(a2), 0.0);
            ents.Add(new AcadLine(ctr + u1 * rIn, ctr + u1 * rOut) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(ctr + u2 * rIn, ctr + u2 * rOut) { Layer = lyr, ColorIndex = col });

            if (def.InsulThickMm > 0.5 && def.InsulPos != "NONE")
            {
                bool isOut = def.InsulPos != "INSIDE";
                double th = def.InsulThickMm * sc;
                short insCol = isOut ? (short)30 : (short)6;
                double rInsIn = isOut ? Math.Max(1.0 * sc, rIn - th) : (rIn + th);
                double rInsOut = isOut ? (rOut + th) : Math.Max(rInsIn + 1.0 * sc, rOut - th);
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rInsIn, sa, ea) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rInsOut, sa, ea) { Layer = DuctExtraXDataHelper.InsulationLayer, ColorIndex = insCol });
            }

            return ents;
        }

        private static List<Entity> BuildDuctReducerLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            def.TryParseDuctReducerParams(out double oldW, out _, out double newW, out _, out int alignInt);
            double len = Math.Max(120.0 * sc, def.LengthDrw);
            double hw1 = (oldW * 0.5) * sc;
            double hw2 = (newW * 0.5) * sc;
            double shift = 0.0;
            if (alignInt == 1) shift = hw1 - hw2;
            else if (alignInt == 2) shift = -(hw1 - hw2);

            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "M-DUCT-SUP" : def.LayerName;

            Point3d sL = new Point3d(0, hw1, 0), sR = new Point3d(0, -hw1, 0);
            Point3d eC = new Point3d(len, shift, 0);
            Point3d eL = new Point3d(len, shift + hw2, 0), eR = new Point3d(len, shift - hw2, 0);

            ents.Add(new AcadLine(sL, eL) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(sR, eR) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(sL, sR) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(eL, eR) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(Point3d.Origin, eC) { Layer = DuctGeometryBuilder.CenterLayer, ColorIndex = 8 });
            return ents;
        }

        private static List<Entity> BuildPipeLocal(SmartMepDef def, double worldRotRad, double sc)
        {
            var ents = new List<Entity>();
            double len = Math.Max(15.0 * sc, def.LengthDrw);
            double odDrw = Math.Max(12.0, def.WidthMm) * sc;
            double halfOd = odDrw * 0.5;
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "P-PPR-CW" : def.LayerName;

            ents.Add(new AcadLine(Point3d.Origin, new Point3d(len, 0, 0))
            {
                Layer = def.PipeDoubleLine ? PipeCatalog.PipeCenterLayer : lyr,
                ColorIndex = def.PipeDoubleLine ? (short)8 : col
            });

            if (def.PipeDoubleLine)
            {
                ents.Add(new AcadLine(new Point3d(0, halfOd, 0), new Point3d(len, halfOd, 0)) { Layer = lyr, ColorIndex = col });
                ents.Add(new AcadLine(new Point3d(0, -halfOd, 0), new Point3d(len, -halfOd, 0)) { Layer = lyr, ColorIndex = col });
            }

            def.TryParsePipeExtra(out double dnMm, out double ilStepM, out double startDispElev, out double endDispElev, out int eRefInt);
            bool flipped = IsAngleFlipped(worldRotRad);

            if (def.ShowTag && len >= 350.0 * sc)
            {
                PipeElevRef eRef = (PipeElevRef)Math.Max(0, Math.Min(3, eRefInt));
                string elevStr = def.ShowElev ? $" · {eRef} {(startDispElev >= 0 ? "+" : "")}{startDispElev:0}" : "";
                double tagY = (halfOd + 110.0 * sc) * (flipped ? -1.0 : 1.0);
                ents.Add(new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = new Point3d(len * 0.5, tagY, 0.0),
                    Rotation = flipped ? Math.PI : 0.0,
                    TextHeight = 85.0 * sc,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = col,
                    Contents = $"{def.Prefix} Ø{dnMm:0}{elevStr}"
                });
            }

            if (def.IsSloped)
            {
                double lenM = (len * MepFlowSettings.Current.DrawingToMm) / 1000.0;
                if (lenM >= 0.25)
                {
                    double effStepM = Math.Max(1.0, ilStepM);
                    int stations = Math.Max(1, (int)Math.Floor(lenM / effStepM));
                    double ilY = (halfOd + 125.0 * sc) * (flipped ? 1.0 : -1.0);
                    for (int i = 0; i <= stations; i++)
                    {
                        double t = stations == 0 ? 0.5 : (double)i / stations;
                        if (i == 0 && stations >= 2) t = 0.08;
                        if (i == stations && stations >= 2) t = 0.92;
                        double ilMm = startDispElev + (endDispElev - startDispElev) * t;
                        ents.Add(new MText
                        {
                            Layer = PipeCatalog.PipeTagLayer,
                            Location = new Point3d(len * t, ilY, 0.0),
                            Rotation = flipped ? Math.PI : 0.0,
                            TextHeight = 76.0 * sc,
                            Attachment = AttachmentPoint.TopCenter,
                            ColorIndex = 2,
                            Contents = $"IL={ilMm / 1000.0:0.00}m ({def.SlopePct:0.#}%)"
                        });
                    }
                }
            }

            return ents;
        }

        private static List<Entity> BuildPipeElbowLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            if (!def.TryParseElbowParams(out double rc, out double sweepRad, out bool isCcw))
                return ents;

            double odDrw = Math.Max(12.0, def.WidthMm) * sc;
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "P-PPR-CW" : def.LayerName;

            Point3d ctr = new Point3d(0.0, isCcw ? rc : -rc, 0.0);
            double a1 = isCcw ? (1.5 * Math.PI) : (0.5 * Math.PI);
            double a2 = isCcw ? NormalizeAngle(a1 + sweepRad) : NormalizeAngle(a1 - sweepRad);
            double sa = isCcw ? a1 : a2;
            double ea = isCcw ? a2 : a1;

            if (def.PipeDoubleLine)
            {
                double rIn = Math.Max(2.0 * sc, rc - odDrw * 0.5);
                double rOut = rc + odDrw * 0.5;
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rIn, sa, ea) { Layer = lyr, ColorIndex = col });
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rOut, sa, ea) { Layer = lyr, ColorIndex = col });
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rc, sa, ea) { Layer = PipeCatalog.PipeCenterLayer, ColorIndex = 8 });
            }
            else
            {
                ents.Add(new Arc(ctr, Vector3d.ZAxis, rc, sa, ea) { Layer = lyr, ColorIndex = col });
            }

            double hubHalf = def.PipeDoubleLine ? (odDrw * 0.58) : Math.Max(odDrw * 0.42, 18.0 * sc);
            Vector3d u1 = new Vector3d(Math.Cos(a1), Math.Sin(a1), 0.0);
            Vector3d u2 = new Vector3d(Math.Cos(a2), Math.Sin(a2), 0.0);
            Point3d t1 = ctr + u1 * rc;
            Point3d t2 = ctr + u2 * rc;
            ents.Add(new AcadLine(t1 + u1 * hubHalf, t1 - u1 * hubHalf) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(t2 + u2 * hubHalf, t2 - u2 * hubHalf) { Layer = lyr, ColorIndex = col });
            return ents;
        }

        private static List<Entity> BuildPipeReducerLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            def.TryParsePipeReducerParams(out double oldOd, out double newOd);
            double len = Math.Max(80.0 * sc, def.LengthDrw);
            double od1 = oldOd * sc, od2 = newOd * sc;
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "P-PPR-CW" : def.LayerName;

            ents.Add(new AcadLine(Point3d.Origin, new Point3d(len, 0, 0))
            {
                Layer = def.PipeDoubleLine ? PipeCatalog.PipeCenterLayer : lyr,
                ColorIndex = def.PipeDoubleLine ? (short)8 : col
            });

            if (def.PipeDoubleLine)
            {
                ents.Add(new AcadLine(new Point3d(0, od1 * 0.5, 0), new Point3d(len, od2 * 0.5, 0)) { Layer = lyr, ColorIndex = col });
                ents.Add(new AcadLine(new Point3d(0, -od1 * 0.5, 0), new Point3d(len, -od2 * 0.5, 0)) { Layer = lyr, ColorIndex = col });
            }
            else
            {
                double hh = Math.Max(Math.Max(od1, od2) * 0.45, 22.0 * sc);
                ents.Add(new AcadLine(new Point3d(0, hh, 0), new Point3d(len, 0, 0)) { Layer = lyr, ColorIndex = col });
                ents.Add(new AcadLine(new Point3d(0, -hh, 0), new Point3d(len, 0, 0)) { Layer = lyr, ColorIndex = col });
            }

            double h1 = def.PipeDoubleLine ? od1 * 0.58 : Math.Max(od1 * 0.42, 18.0 * sc);
            double h2 = def.PipeDoubleLine ? od2 * 0.58 : Math.Max(od2 * 0.42, 18.0 * sc);
            ents.Add(new AcadLine(new Point3d(0, h1, 0), new Point3d(0, -h1, 0)) { Layer = lyr, ColorIndex = col });
            ents.Add(new AcadLine(new Point3d(len, h2, 0), new Point3d(len, -h2, 0)) { Layer = lyr, ColorIndex = col });
            return ents;
        }

        private static List<Entity> BuildFlexLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            double len = Math.Max(60.0 * sc, def.LengthDrw);
            double r = (Math.Max(50.0, def.WidthMm) * 0.5) * sc;
            double pitch = Math.Max(45.0 * sc, r * 0.55);
            int rings = Math.Max(4, (int)Math.Round(len / pitch));

            ents.Add(new AcadLine(Point3d.Origin, new Point3d(len, 0, 0)) { Layer = MepFlowXDataHelper.LayerFlexDuct, ColorIndex = 8 });
            var plTop = new DbPolyline(rings + 1);
            var plBot = new DbPolyline(rings + 1);
            for (int i = 0; i <= rings; i++)
            {
                double x = len * i / rings;
                double wave = (i % 2 == 0) ? r * 1.08 : r * 0.86;
                plTop.AddVertexAt(i, new Point2d(x, wave), 0, 0, 0);
                plBot.AddVertexAt(i, new Point2d(x, -wave), 0, 0, 0);
                if (i > 0 && i < rings)
                    ents.Add(new AcadLine(new Point3d(x, wave, 0), new Point3d(x, -wave, 0)) { Layer = MepFlowXDataHelper.LayerFlexDuct, ColorIndex = 4 });
            }
            plTop.Layer = MepFlowXDataHelper.LayerFlexDuct; plTop.ColorIndex = 4;
            plBot.Layer = MepFlowXDataHelper.LayerFlexDuct; plBot.ColorIndex = 4;
            ents.Add(plTop);
            ents.Add(plBot);
            return ents;
        }

        private static List<Entity> BuildRiserLocal(SmartMepDef def, double sc)
        {
            var ents = new List<Entity>();
            short col = def.ColorIndex > 0 ? def.ColorIndex : (short)5;
            string lyr = string.IsNullOrWhiteSpace(def.LayerName) ? "M-DUCT-SUP" : def.LayerName;
            bool isPipe = def.Shape == "PIPE";

            if (isPipe)
            {
                double r = Math.Max(45.0, def.WidthMm * 0.5) * sc;
                ents.Add(new Circle(Point3d.Origin, Vector3d.ZAxis, r) { Layer = lyr, ColorIndex = col });
                ents.Add(new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = new Point3d(r + 80.0 * sc, 0, 0),
                    TextHeight = 78.0 * sc,
                    Attachment = AttachmentPoint.MiddleLeft,
                    ColorIndex = 2,
                    Contents = $"{(def.Spec == "UP" ? "RISER UP" : "DROP DN")} {(def.EndZBottomMm >= 0 ? "+" : "")}{def.EndZBottomMm:0}"
                });
            }
            else
            {
                bool isUp = string.Equals(def.Spec, "UP", StringComparison.OrdinalIgnoreCase);
                double hw = Math.Max(50.0, def.WidthMm * 0.5) * sc;
                double boxLen = def.LengthDrw > 40.0 * sc
                    ? def.LengthDrw
                    : Math.Max(220.0, Math.Min(def.WidthMm * 0.75, 450.0)) * sc;

                // صندوق الصاعد/النازل يبدأ من x=0 (نهاية الصاج السابق) وينتهي عند x=boxLen (بداية الصاج التالي)
                var box = new DbPolyline(4);
                box.AddVertexAt(0, new Point2d(0.0, hw), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(boxLen, hw), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(boxLen, -hw), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(0.0, -hw), 0, 0, 0);
                box.Closed = true; box.Layer = lyr; box.ColorIndex = col;
                ents.Add(box);

                if (isUp)
                {
                    // رمز صاعد للأعلى (UP): قطران X كاملان + سهم صعود واضح
                    ents.Add(new AcadLine(new Point3d(0.0, hw, 0), new Point3d(boxLen, -hw, 0)) { Layer = lyr, ColorIndex = col });
                    ents.Add(new AcadLine(new Point3d(boxLen, hw, 0), new Point3d(0.0, -hw, 0)) { Layer = lyr, ColorIndex = col });
                }
                else
                {
                    // رمز نازل للأسفل (DN): قطر رئيسي + إطار داخلي متدرج يوضح الهبوط للأسفل
                    double inset = Math.Min(boxLen * 0.16, hw * 0.25);
                    ents.Add(new AcadLine(new Point3d(0.0, hw, 0), new Point3d(boxLen, -hw, 0)) { Layer = lyr, ColorIndex = col });
                    var innerBox = new DbPolyline(4);
                    innerBox.AddVertexAt(0, new Point2d(inset, hw - inset), 0, 0, 0);
                    innerBox.AddVertexAt(1, new Point2d(boxLen - inset, hw - inset), 0, 0, 0);
                    innerBox.AddVertexAt(2, new Point2d(boxLen - inset, -(hw - inset)), 0, 0, 0);
                    innerBox.AddVertexAt(3, new Point2d(inset, -(hw - inset)), 0, 0, 0);
                    innerBox.Closed = true; innerBox.Layer = lyr; innerBox.ColorIndex = 8;
                    ents.Add(innerBox);
                }

                double dzMm = def.EndZBottomMm - def.StartZBottomMm;
                string dzPart = Math.Abs(dzMm) > 1.0 ? $" (Δ{(dzMm >= 0 ? "+" : "")}{dzMm:0})" : "";
                ents.Add(new MText
                {
                    Layer = DuctGeometryBuilder.TagLayer,
                    Location = new Point3d(boxLen * 0.5, hw + 135.0 * sc, 0),
                    TextHeight = 85.0 * sc,
                    Attachment = AttachmentPoint.BottomCenter,
                    ColorIndex = isUp ? (short)3 : (short)30,
                    Contents = $"{(isUp ? "▲ UP" : "▼ DN")} TO BOD {(def.EndZBottomMm >= 0 ? "+" : "")}{def.EndZBottomMm:0}{dzPart}"
                });
            }
            return ents;
        }

        private static double NormalizeAngle(double a)
        {
            double twoPi = Math.PI * 2.0;
            double r = a % twoPi;
            return r < 0.0 ? r + twoPi : r;
        }

        private static bool IsAngleFlipped(double rad)
        {
            double a = NormalizeAngle(rad);
            return a > (Math.PI * 0.5 + 1e-4) && a <= (Math.PI * 1.5 + 1e-4);
        }
    }

    // =========================================================================
    // 2. معاينة السحب الحية السلسة (60-FPS Rubber-Band Preview for Connected Ducts/Pipes)
    // =========================================================================
    internal static class MepSmartDragPreviewManager
    {
        private static readonly List<Entity> _previewEnts = new List<Entity>();

        public static void UpdateConnectedRunsPreview(List<CachedConnectedRun> runs, Vector3d delta, double sc)
        {
            Clear();
            if (runs == null || runs.Count == 0 || delta.Length < 1e-3) return;

            var vp = new IntegerCollection();
            foreach (var r in runs)
            {
                double along = delta.DotProduct(r.Dir);
                Vector3d side = delta - r.Dir * along;
                Point3d sNew, eNew;
                if (r.TouchAtEnd)
                {
                    sNew = r.Start + side;
                    eNew = r.End + delta;
                }
                else
                {
                    sNew = r.Start + delta;
                    eNew = r.End + side;
                }

                if (sNew.DistanceTo(eNew) < 20.0 * sc) continue;
                Vector3d perp = new Vector3d(-r.Dir.Y, r.Dir.X, 0.0);
                double hw = (r.WidthMm * 0.5) * sc;
                short col = r.ColorIndex > 0 ? r.ColorIndex : (short)4;

                AddPreviewLine(sNew + perp * hw, eNew + perp * hw, col, vp);
                AddPreviewLine(sNew - perp * hw, eNew - perp * hw, col, vp);
                AddPreviewLine(sNew, eNew, 2, vp);
            }
        }

        private static void AddPreviewLine(Point3d a, Point3d b, short col, IntegerCollection vp)
        {
            var ln = new AcadLine(a, b) { ColorIndex = col };
            try
            {
                TransientManager.CurrentTransientManager.AddTransient(ln, TransientDrawingMode.Highlight, 128, vp);
                _previewEnts.Add(ln);
            }
            catch { ln.Dispose(); }
        }

        public static void Clear()
        {
            if (_previewEnts.Count == 0) return;
            var vp = new IntegerCollection();
            foreach (var e in _previewEnts)
            {
                try { TransientManager.CurrentTransientManager.EraseTransient(e, vp); } catch { }
                try { e.Dispose(); } catch { }
            }
            _previewEnts.Clear();
        }
    }

    // =========================================================================
    // 3. أشكال المقابض الذكية بأسلوب الريفت (Custom Visual Revit Arrows & '+' Connectors)
    // =========================================================================
    public class MepSmartGripGlyph : GripData
    {
        public SmartGripKind Kind { get; set; }
        public ObjectId EntityId { get; set; }
        public Vector3d AxisDir { get; set; }
        public Point3d OrigStart { get; set; }
        public Point3d OrigEnd { get; set; }
        public double OrigLengthDrw { get; set; }
        public double OrigWidthMm { get; set; }
        public double OrigHeightMm { get; set; }
        public bool IsSmartBlock { get; set; }
        public bool IsElbow { get; set; }
        public List<CachedConnectedRun> ConnectedRuns { get; set; }

        public override bool WorldDraw(WorldDraw worldDraw, ObjectId entityId, DrawType type, Point3d? imageGripPoint, double dGripSize)
        {
            return false;
        }

        public override bool ViewportDraw(ViewportDraw vd, ObjectId entityId, DrawType type, Point3d? imageGripPoint, int gripSizeInPixels)
        {
            try
            {
                Point3d pt = imageGripPoint ?? GripPoint;
                Point2d pix = vd.Viewport.GetNumPixelsInUnitSquare(pt);
                double u = (pix.X > 1e-6) ? (Math.Max(7, gripSizeInPixels) / pix.X) : 35.0;
                double s = u * 1.35;

                Vector3d dir = AxisDir.Length > 1e-4 ? AxisDir.GetNormal() : Vector3d.XAxis;
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                bool isHotOrHover = (type == DrawType.HotGrip || type == DrawType.HoverGrip);

                if (Kind == SmartGripKind.DuctStartStretch || Kind == SmartGripKind.DuctEndStretch
                    || Kind == SmartGripKind.AccSlideLeft || Kind == SmartGripKind.AccSlideRight)
                {
                    Vector3d arrowDir = (Kind == SmartGripKind.DuctStartStretch || Kind == SmartGripKind.AccSlideLeft) ? -dir : dir;
                    Vector3d arrowPerp = new Vector3d(-arrowDir.Y, arrowDir.X, 0.0);
                    vd.SubEntityTraits.Color = isHotOrHover ? (short)1 : (short)4;
                    vd.SubEntityTraits.FillType = FillType.FillAlways;

                    using (var pts = new Point3dCollection())
                    {
                        pts.Add(pt + arrowDir * (s * 1.45));
                        pts.Add(pt - arrowDir * (s * 0.55) + arrowPerp * (s * 0.95));
                        pts.Add(pt - arrowDir * (s * 0.55) - arrowPerp * (s * 0.95));
                        vd.Geometry.Polygon(pts);
                    }
                    return true;
                }

                if (Kind == SmartGripKind.DuctResizeLeft || Kind == SmartGripKind.DuctResizeRight)
                {
                    Vector3d outDir = Kind == SmartGripKind.DuctResizeLeft ? perp : -perp;
                    vd.SubEntityTraits.Color = isHotOrHover ? (short)1 : (short)2;
                    vd.SubEntityTraits.FillType = FillType.FillAlways;

                    using (var pts = new Point3dCollection())
                    {
                        pts.Add(pt + outDir * (s * 1.35));
                        pts.Add(pt - outDir * (s * 0.45) + dir * (s * 0.85));
                        pts.Add(pt - outDir * (s * 0.45) - dir * (s * 0.85));
                        vd.Geometry.Polygon(pts);
                    }
                    return true;
                }

                if (Kind == SmartGripKind.CenterMove)
                {
                    vd.SubEntityTraits.Color = isHotOrHover ? (short)1 : (short)5;
                    vd.SubEntityTraits.FillType = FillType.FillAlways;
                    using (var pts = new Point3dCollection())
                    {
                        pts.Add(pt + dir * (s * 1.05));
                        pts.Add(pt + perp * (s * 1.05));
                        pts.Add(pt - dir * (s * 1.05));
                        pts.Add(pt - perp * (s * 1.05));
                        vd.Geometry.Polygon(pts);
                    }
                    return true;
                }

                if (Kind == SmartGripKind.DuctContinueStart || Kind == SmartGripKind.DuctContinueEnd)
                {
                    vd.SubEntityTraits.Color = isHotOrHover ? (short)2 : (short)3;
                    vd.SubEntityTraits.FillType = FillType.FillNever;
                    vd.Geometry.Circle(pt, s * 1.15, Vector3d.ZAxis);
                    vd.Geometry.WorldLine(pt - dir * (s * 0.72), pt + dir * (s * 0.72));
                    vd.Geometry.WorldLine(pt - perp * (s * 0.72), pt + perp * (s * 0.72));
                    return true;
                }

                if (Kind == SmartGripKind.AccRotate90)
                {
                    vd.SubEntityTraits.Color = isHotOrHover ? (short)2 : (short)3;
                    vd.SubEntityTraits.FillType = FillType.FillNever;
                    vd.Geometry.Circle(pt, s * 1.0, Vector3d.ZAxis);
                    vd.Geometry.WorldLine(pt - Vector3d.XAxis * (s * 0.55), pt + Vector3d.XAxis * (s * 0.55));
                    vd.Geometry.WorldLine(pt, pt + Vector3d.YAxis * (s * 0.65));
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        public override ReturnValue OnHotGrip(ObjectId entityId, Context contextFlags)
        {
            if (Kind == SmartGripKind.DuctContinueStart || Kind == SmartGripKind.DuctContinueEnd)
            {
                bool isEnd = Kind == SmartGripKind.DuctContinueEnd;
                MepSmartOverruleAndHoverHost.EnqueueConnectorClick(entityId, isEnd);
                return ReturnValue.GripHotToWarm;
            }
            if (Kind == SmartGripKind.AccRotate90)
            {
                MepSmartOverruleAndHoverHost.EnqueueRotateAccessory(entityId);
                return ReturnValue.GripHotToWarm;
            }
            return ReturnValue.Ok;
        }
    }

    internal class PendingSmartGripSync
    {
        public Document Doc { get; set; }
        public ObjectId EntityId { get; set; }
        public SmartGripKind Kind { get; set; }
        public Vector3d Offset { get; set; }
        public Vector3d AxisDir { get; set; }
        public Point3d OrigStart { get; set; }
        public Point3d OrigEnd { get; set; }
        public double OrigLengthDrw { get; set; }
        public double OrigWidthMm { get; set; }
        public double OrigHeightMm { get; set; }
    }

    // =========================================================================
    // 4. محرك المقابض التلقائي السلس (Smart Block GripOverrule — Drift-Free & Clamped!)
    // =========================================================================
    public class MepSmartBlockGripOverrule : GripOverrule
    {
        public override bool IsApplicable(RXObject overruledSubject)
        {
            if (!(overruledSubject is BlockReference br)) return false;
            try
            {
                if (SmartMepDef.TryRead(br, out _)) return true;
                if (IsMepAccessoryBlock(br)) return true;
            }
            catch { }
            return false;
        }

        internal static bool IsMepAccessoryBlock(BlockReference br)
        {
            if (br == null) return false;
            try
            {
                using (var rb1 = br.GetXDataForApplication(MepFlowXDataHelper.BimAppName))
                    if (rb1 != null) return true;
                using (var rb2 = br.GetXDataForApplication(AccessoryXDataHelper.AppName))
                    if (rb2 != null) return true;
                using (var rb3 = br.GetXDataForApplication(PipeAccessoryXDataHelper.AppName))
                    if (rb3 != null) return true;
                using (var rb4 = br.GetXDataForApplication(TerminalEquipXDataHelper.TerminalAppName))
                    if (rb4 != null) return true;
            }
            catch { }
            return false;
        }

        public override void GetGripPoints(
            Entity entity,
            GripDataCollection grips,
            double curViewUnitSize,
            int gripSize,
            Vector3d curViewDir,
            GetGripPointsFlags bitFlags)
        {
            if (!(entity is BlockReference br) || br.Database == null || br.ObjectId.IsNull)
            {
                base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
                return;
            }

            try
            {
                double sc = MepFlowSettings.Current.MmToDrawing;
                double viewGap = Math.Max(curViewUnitSize * Math.Max(14, gripSize * 2.2), 160.0 * sc);

                // (أ) الكائنات الذكية (صاج، ماسورة، فليكس، كوع، مسلوب)
                if (SmartMepDef.TryRead(br, out SmartMepDef def))
                {
                    Point3d sPt = def.GetWorldStart(br);
                    Point3d ePt = def.GetWorldEnd(br);
                    Vector3d dir = def.GetWorldDir(br);
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                    Point3d mid = def.GetWorldArcMid(br);
                    double halfW = (def.WidthMm * 0.5) * sc;

                    if (def.IsStraightDuct)
                    {
                        grips.Add(MakeGlyph(SmartGripKind.DuctStartStretch, sPt, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.DuctEndStretch, ePt, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.CenterMove, mid, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.DuctResizeLeft, mid + perp * halfW, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.DuctResizeRight, mid - perp * halfW, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));

                        return;
                    }

                    if (def.IsStraightPipe || def.IsFlex)
                    {
                        grips.Add(MakeGlyph(SmartGripKind.DuctStartStretch, sPt, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.DuctEndStretch, ePt, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        grips.Add(MakeGlyph(SmartGripKind.CenterMove, mid, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, false, null));
                        return;
                    }

                    // الكوع الذكي: نضع مقبض التحريك في منتصف القوس الحقيقي + نخزّن الدكتين/الماسورتين المتصلتين للمعاينة الحية والـ Clamping!
                    List<CachedConnectedRun> connected = null;
                    if (def.IsElbow)
                        connected = CacheElbowConnectedRuns(br.Database, br.ObjectId, def, sPt, ePt, sc);

                    grips.Add(MakeGlyph(SmartGripKind.CenterMove, mid, br.ObjectId, dir, sPt, ePt, def.LengthDrw, def.WidthMm, def.HeightMm, true, def.IsElbow, connected));
                    return;
                }

                // (ب) الاكسسوارات والدمابر والديفيوزرات والمحابس الذكية
                if (IsMepAccessoryBlock(br))
                {
                    Point3d pos = new Point3d(br.Position.X, br.Position.Y, 0.0);
                    Vector3d accDir = new Vector3d(Math.Cos(br.Rotation), Math.Sin(br.Rotation), 0.0);
                    Vector3d accPerp = new Vector3d(-accDir.Y, accDir.X, 0.0);
                    double off = Math.Min(Math.Max(viewGap, 160.0 * sc), 420.0 * sc);

                    grips.Add(MakeGlyph(SmartGripKind.CenterMove, pos, br.ObjectId, accDir, pos, pos, 0, 0, 0, false, false, null));
                    grips.Add(MakeGlyph(SmartGripKind.AccSlideLeft, pos - accDir * off, br.ObjectId, accDir, pos, pos, 0, 0, 0, false, false, null));
                    grips.Add(MakeGlyph(SmartGripKind.AccSlideRight, pos + accDir * off, br.ObjectId, accDir, pos, pos, 0, 0, 0, false, false, null));
                    grips.Add(MakeGlyph(SmartGripKind.AccRotate90, pos + accPerp * off, br.ObjectId, accDir, pos, pos, 0, 0, 0, false, false, null));
                    return;
                }
            }
            catch { }

            base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
        }

        private static List<CachedConnectedRun> CacheElbowConnectedRuns(
            Database db, ObjectId elbowId, SmartMepDef elbowDef, Point3d t1, Point3d t2, double sc)
        {
            var list = new List<CachedConnectedRun>();
            try
            {
                Transaction tr = db.TransactionManager.TopTransaction;
                if (tr == null) return list;

                bool wantPipe = elbowDef.Kind == "PIPE_ELBOW";
                double joinTol = Math.Max(65.0 * sc, (elbowDef.WidthMm * 0.5) * sc * 0.35);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);

                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased || oid == elbowId) continue;
                    if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                    if (!SmartMepDef.TryRead(obr, out SmartMepDef odef)) continue;
                    if (wantPipe ? !odef.IsStraightPipe : !odef.IsStraightDuct) continue;

                    Point3d os = odef.GetWorldStart(obr);
                    Point3d oe = odef.GetWorldEnd(obr);

                    bool touchEnd = (oe.DistanceTo(t1) <= joinTol || oe.DistanceTo(t2) <= joinTol);
                    bool touchStart = !touchEnd && (os.DistanceTo(t1) <= joinTol || os.DistanceTo(t2) <= joinTol);
                    if (!touchEnd && !touchStart) continue;

                    list.Add(new CachedConnectedRun
                    {
                        Start = os,
                        End = oe,
                        Dir = odef.GetWorldDir(obr),
                        LengthDrw = odef.LengthDrw,
                        WidthMm = odef.WidthMm,
                        ColorIndex = odef.ColorIndex,
                        TouchAtEnd = touchEnd
                    });
                    if (list.Count >= 2) break;
                }
            }
            catch { }
            return list;
        }

        public static Vector3d ClampElbowMoveDelta(Vector3d delta, List<CachedConnectedRun> connectedRuns, double sc)
        {
            if (connectedRuns == null || connectedRuns.Count == 0) return delta;
            double minLen = 60.0 * sc;
            Vector3d d = new Vector3d(delta.X, delta.Y, 0.0);

            foreach (var r in connectedRuns)
            {
                double along = d.DotProduct(r.Dir);
                if (r.TouchAtEnd)
                {
                    double newLen = r.LengthDrw + along;
                    if (newLen < minLen)
                        d = d + r.Dir * (minLen - newLen);
                }
                else
                {
                    double newLen = r.LengthDrw - along;
                    if (newLen < minLen)
                        d = d - r.Dir * (minLen - newLen);
                }
            }
            return d;
        }

        public override void MoveGripPointsAt(
            Entity entity,
            GripDataCollection grips,
            Vector3d offset,
            MoveGripPointsFlags bitFlags)
        {
            MepSmartGripGlyph glyph = null;
            foreach (GripData gd in grips)
            {
                if (gd is MepSmartGripGlyph mg) { glyph = mg; break; }
            }

            if (glyph == null || !(entity is BlockReference br))
            {
                base.MoveGripPointsAt(entity, grips, offset, bitFlags);
                return;
            }

            if (glyph.Kind == SmartGripKind.DuctContinueStart || glyph.Kind == SmartGripKind.DuctContinueEnd || glyph.Kind == SmartGripKind.AccRotate90)
                return;

            // إيقاف أي رسوم Hover مؤقتة فوراً أثناء السحب لمنع التقطيع والاهتزاز!
            MepSmartHoverManager.BeginDragSuppression();

            Vector3d dir = glyph.AxisDir.Length > 1e-4 ? glyph.AxisDir.GetNormal() : Vector3d.XAxis;
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double sc = MepFlowSettings.Current.MmToDrawing;
            double dToMm = MepFlowSettings.Current.DrawingToMm;
            Vector3d delta2d = new Vector3d(offset.X, offset.Y, 0.0);

            // ضبط الحركة دائماً بالنسبة إلى glyph.OrigStart (مطلق تماماً — لا يتراكم أبداً ولا يخرج من الرسمة!)
            if (glyph.Kind == SmartGripKind.CenterMove)
            {
                if (glyph.IsElbow && glyph.ConnectedRuns != null && glyph.ConnectedRuns.Count > 0)
                {
                    delta2d = ClampElbowMoveDelta(delta2d, glyph.ConnectedRuns, sc);
                    if (br.ObjectId.IsNull)
                        MepSmartDragPreviewManager.UpdateConnectedRunsPreview(glyph.ConnectedRuns, delta2d, sc);
                }
                Point3d targetPos = glyph.OrigStart + delta2d;
                br.Position = new Point3d(targetPos.X, targetPos.Y, br.Position.Z);
            }
            else if (glyph.Kind == SmartGripKind.AccSlideLeft || glyph.Kind == SmartGripKind.AccSlideRight)
            {
                double along = delta2d.DotProduct(dir);
                Point3d targetPos = glyph.OrigStart + dir * along;
                br.Position = new Point3d(targetPos.X, targetPos.Y, br.Position.Z);
            }
            else if (glyph.Kind == SmartGripKind.DuctEndStretch && glyph.OrigLengthDrw > 1e-3)
            {
                double along = delta2d.DotProduct(dir);
                double newLen = Math.Max(60.0 * sc, glyph.OrigLengthDrw + along);
                br.Position = new Point3d(glyph.OrigStart.X, glyph.OrigStart.Y, br.Position.Z);
                br.ScaleFactors = new Scale3d(newLen / glyph.OrigLengthDrw, 1.0, 1.0);
            }
            else if (glyph.Kind == SmartGripKind.DuctStartStretch && glyph.OrigLengthDrw > 1e-3)
            {
                double along = delta2d.DotProduct(dir);
                double clamped = Math.Min(along, glyph.OrigLengthDrw - 60.0 * sc);
                double newLen = glyph.OrigLengthDrw - clamped;
                Point3d targetPos = glyph.OrigStart + dir * clamped;
                br.Position = new Point3d(targetPos.X, targetPos.Y, br.Position.Z);
                br.ScaleFactors = new Scale3d(newLen / glyph.OrigLengthDrw, 1.0, 1.0);
            }
            else if ((glyph.Kind == SmartGripKind.DuctResizeLeft || glyph.Kind == SmartGripKind.DuctResizeRight) && glyph.OrigWidthMm > 10.0)
            {
                double sideSign = glyph.Kind == SmartGripKind.DuctResizeLeft ? 1.0 : -1.0;
                double deltaMm = delta2d.DotProduct(perp) * sideSign * dToMm * 2.0;
                double newW = Math.Max(100.0, Math.Min(3000.0, Math.Round((glyph.OrigWidthMm + deltaMm) / 50.0) * 50.0));
                br.Position = new Point3d(glyph.OrigStart.X, glyph.OrigStart.Y, br.Position.Z);
                br.ScaleFactors = new Scale3d(1.0, newW / glyph.OrigWidthMm, 1.0);
            }

            // عند تثبيت السحب على الكائن الحقيقي في اللوحة -> جدولة المزامنة الشبكية النظيفة فوراً!
            if (!br.ObjectId.IsNull && br.Database != null && delta2d.Length > 1e-4)
            {
                MepSmartDragPreviewManager.Clear();
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null && doc.Database == br.Database)
                {
                    MepSmartOverruleAndHoverHost.EnqueueGripSync(new PendingSmartGripSync
                    {
                        Doc = doc,
                        EntityId = br.ObjectId,
                        Kind = glyph.Kind,
                        Offset = delta2d,
                        AxisDir = dir,
                        OrigStart = glyph.OrigStart,
                        OrigEnd = glyph.OrigEnd,
                        OrigLengthDrw = glyph.OrigLengthDrw,
                        OrigWidthMm = glyph.OrigWidthMm,
                        OrigHeightMm = glyph.OrigHeightMm
                    });
                }
            }
        }

        private static MepSmartGripGlyph MakeGlyph(
            SmartGripKind kind, Point3d pt, ObjectId id, Vector3d dir,
            Point3d s, Point3d e, double lenDrw, double wMm, double hMm,
            bool isSmart, bool isElbow, List<CachedConnectedRun> connectedRuns)
        {
            return new MepSmartGripGlyph
            {
                GripPoint = pt,
                Kind = kind,
                EntityId = id,
                AxisDir = dir,
                OrigStart = s,
                OrigEnd = e,
                OrigLengthDrw = lenDrw,
                OrigWidthMm = wMm,
                OrigHeightMm = hMm,
                IsSmartBlock = isSmart,
                IsElbow = isElbow,
                ConnectedRuns = connectedRuns
            };
        }
    }

    // =========================================================================
    // 5. محرك الإظهار الفوري عند التمرير بالماوس (Throttled, Zero-Lag Hover Manager)
    //    يتوقف تلقائياً أثناء التحديد أو السحب لضمان أقصى سلاسة 60-FPS!
    // =========================================================================
    public static class MepSmartHoverManager
    {
        private static readonly HashSet<Document> _hookedDocs = new HashSet<Document>();
        private static readonly List<Entity> _activeTransients = new List<Entity>();
        private static ObjectId _lastHoveredId = ObjectId.Null;
        private static bool _hasImpliedSelection;
        private static bool _isDraggingGrip;
        private static int _lastTickMs;

        public static void Register()
        {
            try
            {
                AttachToDoc(AcadApp.DocumentManager.MdiActiveDocument);
                AcadApp.DocumentManager.DocumentCreated += OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated += OnDocActivated;
            }
            catch { }
        }

        public static void Unregister()
        {
            try
            {
                ClearTransients();
                MepSmartDragPreviewManager.Clear();
                AcadApp.DocumentManager.DocumentCreated -= OnDocCreated;
                AcadApp.DocumentManager.DocumentActivated -= OnDocActivated;
                foreach (var d in _hookedDocs.ToList())
                {
                    try { d.Editor.PointMonitor -= OnPointMonitor; } catch { }
                    try { d.CommandWillStart -= OnCommandWillStart; } catch { }
                    try { d.CommandEnded -= OnCommandEnded; } catch { }
                    try { d.CommandCancelled -= OnCommandEnded; } catch { }
                    try { d.ImpliedSelectionChanged -= OnImpliedSelectionChanged; } catch { }
                }
                _hookedDocs.Clear();
            }
            catch { }
        }

        public static void BeginDragSuppression()
        {
            _isDraggingGrip = true;
            if (_activeTransients.Count > 0) ClearTransients();
        }

        public static void EndDragSuppression()
        {
            _isDraggingGrip = false;
            MepSmartDragPreviewManager.Clear();
        }

        private static void OnDocCreated(object sender, DocumentCollectionEventArgs e) => AttachToDoc(e?.Document);
        private static void OnDocActivated(object sender, DocumentCollectionEventArgs e)
        {
            ClearTransients();
            MepSmartDragPreviewManager.Clear();
            _isDraggingGrip = false;
            _hasImpliedSelection = false;
            AttachToDoc(e?.Document);
        }

        private static void AttachToDoc(Document doc)
        {
            if (doc == null || _hookedDocs.Contains(doc)) return;
            try
            {
                doc.Editor.PointMonitor += OnPointMonitor;
                doc.CommandWillStart += OnCommandWillStart;
                doc.CommandEnded += OnCommandEnded;
                doc.CommandCancelled += OnCommandEnded;
                doc.ImpliedSelectionChanged += OnImpliedSelectionChanged;
                _hookedDocs.Add(doc);
            }
            catch { }
        }

        private static void OnCommandWillStart(object sender, CommandEventArgs e)
        {
            ClearTransients();
        }

        private static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            _isDraggingGrip = false;
            MepSmartDragPreviewManager.Clear();
        }

        private static void OnImpliedSelectionChanged(object sender, EventArgs e)
        {
            try
            {
                _isDraggingGrip = false;
                MepSmartDragPreviewManager.Clear();
                Document doc = sender as Document ?? AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) { _hasImpliedSelection = false; return; }
                PromptSelectionResult psr = doc.Editor.SelectImplied();
                _hasImpliedSelection = (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0);
                if (_hasImpliedSelection)
                    ClearTransients();
            }
            catch { _hasImpliedSelection = false; }
        }

        private static void OnPointMonitor(object sender, PointMonitorEventArgs e)
        {
            try
            {
                // توقف فوري بدون أي معالجة عند السحب أو وجود عنصر محدد بالفعل (0ms overhead!)
                if (_isDraggingGrip || _hasImpliedSelection)
                {
                    if (_activeTransients.Count > 0) ClearTransients();
                    return;
                }

                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null || !string.IsNullOrEmpty(doc.CommandInProgress))
                {
                    if (_activeTransients.Count > 0) ClearTransients();
                    return;
                }

                // تقنين التحديث إلى ~70 مللي ثانية لضمان سلاسة فائقة لحركة الماوس
                int now = Environment.TickCount;
                if (unchecked(now - _lastTickMs) < 70)
                    return;
                _lastTickMs = now;

                FullSubentityPath[] picked = e.Context.GetPickedEntities();
                ObjectId hitId = ObjectId.Null;
                if (picked != null && picked.Length > 0)
                {
                    foreach (var p in picked)
                    {
                        ObjectId[] ids = p.GetObjectIds();
                        if (ids != null && ids.Length > 0 && !ids[0].IsNull)
                        {
                            hitId = ids[0];
                            break;
                        }
                    }
                }

                if (hitId.IsNull || hitId.IsErased)
                {
                    if (_activeTransients.Count > 0) ClearTransients();
                    return;
                }

                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    Entity ent = tr.GetObject(hitId, OpenMode.ForRead) as Entity;
                    if (ent is BlockReference br)
                    {
                        if (SmartMepDef.TryRead(br, out SmartMepDef def))
                        {
                            double lenM = def.LengthDrw * MepFlowSettings.Current.DrawingToMm / 1000.0;
                            string sizeTxt = def.Shape == "ROUND" || def.Kind.StartsWith("PIPE")
                                ? $"Ø{def.WidthMm:0} mm" : $"{def.WidthMm:0}×{def.HeightMm:0} mm";
                            string extraHint = def.IsElbow
                                ? "Click to Drag Elbow smoothly with connected Ducts/Pipes"
                                : "Click to Drag / Stretch / Resize / + Continue";
                            e.AppendToolTipText(
                                $"MEP FLOW Smart {def.Kind} | {def.SystemName}\n" +
                                $"Size: {sizeTxt}  |  {(def.IsElbow ? $"R={def.LengthDrw * MepFlowSettings.Current.DrawingToMm:0} mm" : $"Length: {lenM:0.00} m")}  |  {def.Spec}\n" +
                                $"BOD: {(def.StartZBottomMm >= 0 ? "+" : "")}{def.StartZBottomMm:0} mm  ({extraHint})");

                            if (hitId != _lastHoveredId)
                            {
                                DrawSmartHoverGlyphs(br, def);
                                _lastHoveredId = hitId;
                            }
                            tr.Commit();
                            return;
                        }
                        else if (MepSmartBlockGripOverrule.IsMepAccessoryBlock(br))
                        {
                            e.AppendToolTipText("MEP FLOW Smart Accessory\nClick to Slide along Duct/Pipe, Move freely, or Rotate 90°");
                            if (hitId != _lastHoveredId)
                            {
                                DrawAccessoryHoverGlyphs(br);
                                _lastHoveredId = hitId;
                            }
                            tr.Commit();
                            return;
                        }
                    }
                    tr.Commit();
                }

                if (_activeTransients.Count > 0) ClearTransients();
            }
            catch { }
        }

        private static void DrawSmartHoverGlyphs(BlockReference br, SmartMepDef def)
        {
            ClearTransients();
            double sc = MepFlowSettings.Current.MmToDrawing;
            double hw = (def.WidthMm * 0.5) * sc;
            double sz = Math.Max(48.0 * sc, Math.Min(110.0 * sc, hw * 0.38));

            if (def.IsElbow)
            {
                Point3d mid = def.GetWorldArcMid(br);
                Vector3d dir = def.GetWorldDir(br);
                Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                AddDiamondTransient(mid, dir, perp, sz * 0.9, 5);
                return;
            }

            if (!def.IsStraightDuct && !def.IsStraightPipe && !def.IsFlex) return;

            Point3d s = def.GetWorldStart(br);
            Point3d e = def.GetWorldEnd(br);
            Vector3d d = def.GetWorldDir(br);
            Vector3d p = new Vector3d(-d.Y, d.X, 0.0);
            Point3d c = s + (e - s) * 0.5;

            AddArrowTransient(s, -d, sz, 4);
            AddArrowTransient(e, d, sz, 4);
            AddDiamondTransient(c, d, p, sz * 0.85, 5);

            if (def.IsStraightDuct)
            {
                AddArrowTransient(c + p * hw, p, sz * 0.85, 2);
                AddArrowTransient(c - p * hw, -p, sz * 0.85, 2);
                double pOff = Math.Max(140.0 * sc, sz * 2.2);
                AddPlusTransient(s - d * pOff, d, p, sz * 0.8, 3);
                AddPlusTransient(e + d * pOff, d, p, sz * 0.8, 3);
            }
        }

        private static void DrawAccessoryHoverGlyphs(BlockReference br)
        {
            ClearTransients();
            double sc = MepFlowSettings.Current.MmToDrawing;
            Point3d pos = new Point3d(br.Position.X, br.Position.Y, 0.0);
            Vector3d dir = new Vector3d(Math.Cos(br.Rotation), Math.Sin(br.Rotation), 0.0);
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double sz = 65.0 * sc;
            double off = 180.0 * sc;

            AddDiamondTransient(pos, dir, perp, sz * 0.8, 5);
            AddArrowTransient(pos - dir * off, -dir, sz * 0.85, 4);
            AddArrowTransient(pos + dir * off, dir, sz * 0.85, 4);
            AddCircleTransient(pos + perp * off, sz * 0.75, 3);
        }

        private static void AddArrowTransient(Point3d pt, Vector3d aDir, double sz, short colorIdx)
        {
            Vector3d p = new Vector3d(-aDir.Y, aDir.X, 0.0);
            var pl = new DbPolyline(3);
            Point3d tip = pt + aDir * (sz * 1.4);
            Point3d b1 = pt - aDir * (sz * 0.4) + p * (sz * 0.85);
            Point3d b2 = pt - aDir * (sz * 0.4) - p * (sz * 0.85);
            pl.AddVertexAt(0, new Point2d(tip.X, tip.Y), 0, sz * 0.14, sz * 0.14);
            pl.AddVertexAt(1, new Point2d(b1.X, b1.Y), 0, sz * 0.14, sz * 0.14);
            pl.AddVertexAt(2, new Point2d(b2.X, b2.Y), 0, sz * 0.14, sz * 0.14);
            pl.Closed = true;
            pl.ColorIndex = colorIdx;
            RegisterTransient(pl);
        }

        private static void AddDiamondTransient(Point3d pt, Vector3d dir, Vector3d perp, double sz, short colorIdx)
        {
            var pl = new DbPolyline(4);
            Point3d p1 = pt + dir * sz, p2 = pt + perp * sz, p3 = pt - dir * sz, p4 = pt - perp * sz;
            pl.AddVertexAt(0, new Point2d(p1.X, p1.Y), 0, sz * 0.14, sz * 0.14);
            pl.AddVertexAt(1, new Point2d(p2.X, p2.Y), 0, sz * 0.14, sz * 0.14);
            pl.AddVertexAt(2, new Point2d(p3.X, p3.Y), 0, sz * 0.14, sz * 0.14);
            pl.AddVertexAt(3, new Point2d(p4.X, p4.Y), 0, sz * 0.14, sz * 0.14);
            pl.Closed = true;
            pl.ColorIndex = colorIdx;
            RegisterTransient(pl);
        }

        private static void AddPlusTransient(Point3d pt, Vector3d dir, Vector3d perp, double sz, short colorIdx)
        {
            AddCircleTransient(pt, sz, colorIdx);
            RegisterTransient(new AcadLine(pt - dir * (sz * 0.65), pt + dir * (sz * 0.65)) { ColorIndex = colorIdx });
            RegisterTransient(new AcadLine(pt - perp * (sz * 0.65), pt + perp * (sz * 0.65)) { ColorIndex = colorIdx });
        }

        private static void AddCircleTransient(Point3d pt, double rad, short colorIdx)
        {
            RegisterTransient(new Circle(pt, Vector3d.ZAxis, rad) { ColorIndex = colorIdx });
        }

        private static void RegisterTransient(Entity ent)
        {
            try
            {
                TransientManager.CurrentTransientManager.AddTransient(
                    ent, TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());
                _activeTransients.Add(ent);
            }
            catch { ent.Dispose(); }
        }

        public static void ClearTransients()
        {
            _lastHoveredId = ObjectId.Null;
            if (_activeTransients.Count == 0) return;
            var vp = new IntegerCollection();
            foreach (var ent in _activeTransients)
            {
                try { TransientManager.CurrentTransientManager.EraseTransient(ent, vp); } catch { }
                try { ent.Dispose(); } catch { }
            }
            _activeTransients.Clear();
        }
    }

    // =========================================================================
    // 6. النواة الذكية للمزامنة الشبكية الشاملة (Elbow + Straight Duct/Pipe + Accessories + Flex)
    // =========================================================================
    internal static class MepSmartSyncKernel
    {
        private class SmartNodeInfo
        {
            public ObjectId Id;
            public BlockReference Br;
            public SmartMepDef Def;
            public Point3d S;
            public Point3d E;
            public Vector3d Dir;
        }

        public static void ApplySmartGripSync(PendingSmartGripSync op)
        {
            Database db = op.Doc.Database;
            double sc = MepFlowSettings.Current.MmToDrawing;
            double dToMm = MepFlowSettings.Current.DrawingToMm;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (op.EntityId.IsNull || op.EntityId.IsErased) { tr.Commit(); return; }
                BlockReference br = tr.GetObject(op.EntityId, OpenMode.ForWrite) as BlockReference;
                if (br == null) { tr.Commit(); return; }

                // (أ) كائن صاج / كوع / مسلوب / ماسورة / فليكس ذكي
                if (SmartMepDef.TryRead(br, out SmartMepDef def))
                {
                    Point3d oldS = op.OrigStart;
                    Point3d oldE = op.OrigEnd;
                    Vector3d dir = op.AxisDir.GetNormal();
                    Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
                    double oldW = def.WidthMm;

                    // 1. حالة تحريك كوع ذكي (DUCT_ELBOW / PIPE_ELBOW) — يسحب ويمد القطعتين المتصلتين به بسلاسة كاملة!
                    if (def.IsElbow && op.Kind == SmartGripKind.CenterMove)
                    {
                        SyncElbowMoveFullNetwork(tr, db, br, def, oldS, oldE, op.Offset, sc);
                        tr.Commit();
                        RefreshSelectionGrips(op.Doc, op.EntityId);
                        return;
                    }

                    // 2. حالة تحريك أو تطويل أو تعديل مقاس صاج أو ماسورة مستقيمة
                    Point3d newS = oldS;
                    Point3d newE = oldE;
                    Vector3d bodyMove = new Vector3d(0.0, 0.0, 0.0);
                    bool needGeometryRebuild = false;

                    if (op.Kind == SmartGripKind.DuctEndStretch)
                    {
                        double along = op.Offset.DotProduct(dir);
                        double newLen = Math.Max(60.0 * sc, op.OrigLengthDrw + along);
                        newE = oldS + dir * newLen;
                        def.LengthDrw = newLen;
                        needGeometryRebuild = true;
                    }
                    else if (op.Kind == SmartGripKind.DuctStartStretch)
                    {
                        double along = op.Offset.DotProduct(dir);
                        double clamped = Math.Min(along, op.OrigLengthDrw - 60.0 * sc);
                        double newLen = op.OrigLengthDrw - clamped;
                        newS = oldS + dir * clamped;
                        def.LengthDrw = newLen;
                        needGeometryRebuild = true;
                    }
                    else if (op.Kind == SmartGripKind.CenterMove)
                    {
                        bodyMove = op.Offset;
                        newS = oldS + bodyMove;
                        newE = oldE + bodyMove;
                        needGeometryRebuild = false; // نقل فوري بدون إعادة بناء البلوك!
                    }
                    else if (op.Kind == SmartGripKind.DuctResizeLeft || op.Kind == SmartGripKind.DuctResizeRight)
                    {
                        double sideSign = op.Kind == SmartGripKind.DuctResizeLeft ? 1.0 : -1.0;
                        double deltaMm = op.Offset.DotProduct(perp) * sideSign * dToMm * 2.0;
                        double newW = Math.Max(100.0, Math.Min(3000.0, Math.Round((op.OrigWidthMm + deltaMm) / 50.0) * 50.0));
                        def.WidthMm = newW;
                        if (def.Shape == "ROUND") def.HeightMm = newW;

                        var sm = SmacnaGaugeCalculator.Calculate(
                            def.WidthMm, def.HeightMm,
                            def.Shape == "ROUND" ? MepDuctShape.Round : MepDuctShape.Rectangular,
                            MepFlowSettings.Current.DuctPressureClass, def.Material);
                        def.Spec = $"GA{sm.GaugeNumber}";
                        needGeometryRebuild = true;
                    }

                    if (needGeometryRebuild)
                    {
                        double newRot = Math.Atan2(dir.Y, dir.X);
                        SmartMepBlockFactory.RebuildSmartBlock(tr, db, br, def, newS, newRot, sc);
                    }
                    else
                    {
                        br.UpgradeOpen();
                        br.Position = new Point3d(newS.X, newS.Y, 0.0);
                        br.ScaleFactors = new Scale3d(1.0, 1.0, 1.0);
                        br.RecordGraphicsModified(true);
                    }

                    SyncStraightRunConnectedNetwork(tr, db, br.ObjectId, def, oldS, oldE, newS, newE, oldW, bodyMove, op.Kind, sc);

                    tr.Commit();
                    RefreshSelectionGrips(op.Doc, op.EntityId);
                    return;
                }

                // (ب) اكسسوار / ديفيوزر / دامبر / محبس ذكي
                if (MepSmartBlockGripOverrule.IsMepAccessoryBlock(br))
                {
                    Vector3d disp = op.Kind == SmartGripKind.CenterMove
                        ? op.Offset
                        : op.AxisDir * op.Offset.DotProduct(op.AxisDir);

                    Point3d newPos = op.OrigStart + disp;
                    br.Position = new Point3d(newPos.X, newPos.Y, br.Position.Z);
                    br.RecordGraphicsModified(true);

                    SyncAccessoryTagAndConnectedFlex(tr, db, br.ObjectId, op.OrigStart, newPos, disp, sc);

                    tr.Commit();
                    RefreshSelectionGrips(op.Doc, op.EntityId);
                    return;
                }

                tr.Commit();
            }
        }

        private static void RefreshSelectionGrips(Document doc, ObjectId entityId)
        {
            if (doc == null || entityId.IsNull) return;
            try
            {
                doc.Editor.SetImpliedSelection(new[] { entityId });
                doc.Editor.UpdateScreen();
                MepTopDuctBarManager.RefreshFromSelection(doc);
            }
            catch { }
        }

        private static List<SmartNodeInfo> ScanSmartNetwork(Transaction tr, Database db, ObjectId skipId)
        {
            var nodes = new List<SmartNodeInfo>();
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == skipId) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                if (!SmartMepDef.TryRead(obr, out SmartMepDef odef)) continue;
                nodes.Add(new SmartNodeInfo
                {
                    Id = oid,
                    Br = obr,
                    Def = odef,
                    S = odef.GetWorldStart(obr),
                    E = odef.GetWorldEnd(obr),
                    Dir = odef.GetWorldDir(obr)
                });
            }
            return nodes;
        }

        /// <summary>
        /// تحريك الكوع الذكي مع تمديد/تقصير وانزلاق القطعتين المتصلتين به تلقائياً + استمرار الربط عند الطرفين البعيدين!
        /// </summary>
        private static void SyncElbowMoveFullNetwork(
            Transaction tr, Database db, BlockReference elbowBr, SmartMepDef elbowDef,
            Point3d oldT1, Point3d oldT2, Vector3d requestedDelta, double sc)
        {
            bool isPipeFamily = elbowDef.Kind == "PIPE_ELBOW";
            double joinTol = Math.Max(65.0 * sc, (elbowDef.WidthMm * 0.5) * sc * 0.35);
            var nodes = ScanSmartNetwork(tr, db, elbowBr.ObjectId);

            // إيجاد القطعتين المستقيمتين المتصلتين بالكوع عند oldT1 و oldT2
            var connectedRuns = new List<(SmartNodeInfo Node, bool TouchAtEnd, Point3d OldJoint)>();
            foreach (var n in nodes)
            {
                if (isPipeFamily ? !n.Def.IsStraightPipe : !n.Def.IsStraightDuct) continue;
                if (n.E.DistanceTo(oldT1) <= joinTol)
                    connectedRuns.Add((n, true, oldT1));
                else if (n.S.DistanceTo(oldT1) <= joinTol)
                    connectedRuns.Add((n, false, oldT1));
                else if (n.E.DistanceTo(oldT2) <= joinTol)
                    connectedRuns.Add((n, true, oldT2));
                else if (n.S.DistanceTo(oldT2) <= joinTol)
                    connectedRuns.Add((n, false, oldT2));
            }

            // ضبط حدود الحركة (Clamping) حتى لا تنقلب أي قطعة صاج أو تصغر عن 60 مم
            var cachedForClamp = connectedRuns.Select(c => new CachedConnectedRun
            {
                Start = c.Node.S, End = c.Node.E, Dir = c.Node.Dir,
                LengthDrw = c.Node.Def.LengthDrw, WidthMm = c.Node.Def.WidthMm,
                TouchAtEnd = c.TouchAtEnd
            }).ToList();
            Vector3d safeDelta = MepSmartBlockGripOverrule.ClampElbowMoveDelta(requestedDelta, cachedForClamp, sc);

            // تحريك الكوع نفسه بدقة تامة (بدون إعادة بناء البلوك!)
            Point3d newT1 = oldT1 + safeDelta;
            elbowBr.UpgradeOpen();
            elbowBr.Position = new Point3d(newT1.X, newT1.Y, 0.0);
            elbowBr.ScaleFactors = new Scale3d(1.0, 1.0, 1.0);
            elbowBr.RecordGraphicsModified(true);

            var visited = new HashSet<ObjectId> { elbowBr.ObjectId };

            // تحديث كل قطعة متصلة بالكوع (تطويل على محورها + إزاحة جانبية إن وُجدت + تحريك اكسسواراتها + استمرار الربط عند طرفها الآخر!)
            foreach (var c in connectedRuns)
            {
                ApplyJointDisplacementToRun(tr, db, nodes, visited, c.Node, c.TouchAtEnd, safeDelta, sc);
            }
        }

        private static void ApplyJointDisplacementToRun(
            Transaction tr, Database db, List<SmartNodeInfo> allNodes, HashSet<ObjectId> visited,
            SmartNodeInfo run, bool touchAtEnd, Vector3d jointDelta, double sc)
        {
            if (!visited.Add(run.Id)) return;
            if (jointDelta.Length < 1e-4) return;

            double along = jointDelta.DotProduct(run.Dir);
            Vector3d side = jointDelta - run.Dir * along;
            double minLen = 60.0 * sc;

            Point3d oldS = run.S;
            Point3d oldE = run.E;
            Point3d newS, newE;
            double newLen;

            if (touchAtEnd)
            {
                newS = oldS + side;
                newLen = Math.Max(minLen, run.Def.LengthDrw + along);
                newE = newS + run.Dir * newLen;
            }
            else
            {
                double clampedAlong = Math.Min(along, run.Def.LengthDrw - minLen);
                newLen = run.Def.LengthDrw - clampedAlong;
                newS = oldS + side + run.Dir * clampedAlong;
                newE = oldE + side;
            }

            bool lenChanged = Math.Abs(newLen - run.Def.LengthDrw) > 1e-3;
            run.Def.LengthDrw = newLen;
            if (lenChanged)
            {
                SmartMepBlockFactory.RebuildSmartBlock(tr, db, run.Br, run.Def, newS, run.Br.Rotation, sc);
            }
            else
            {
                run.Br.UpgradeOpen();
                run.Br.Position = new Point3d(newS.X, newS.Y, 0.0);
                run.Br.ScaleFactors = new Scale3d(1.0, 1.0, 1.0);
                run.Br.RecordGraphicsModified(true);
            }

            // تحريك الاكسسوارات والدمابر المحمولة على هذه القطعة بالإزاحة الجانبية side
            if (side.Length > 1e-3)
            {
                MoveHostedAccessoriesOnRun(tr, db, run.Id, oldS, oldE, run.Def.WidthMm, side, sc);

                // إذا كان الطرف البعيد لهذه القطعة متصلاً بكوع آخر -> نحرك الكوع البعيد بـ side ونمد القطعة المتعامدة بعده!
                Point3d farOldPt = touchAtEnd ? oldS : oldE;
                double joinTol = Math.Max(65.0 * sc, (run.Def.WidthMm * 0.5) * sc * 0.35);
                bool isPipe = run.Def.IsStraightPipe;

                foreach (var n in allNodes)
                {
                    if (visited.Contains(n.Id)) continue;
                    if (!n.Def.IsElbow) continue;
                    if (isPipe ? (n.Def.Kind != "PIPE_ELBOW") : (n.Def.Kind != "DUCT_ELBOW")) continue;

                    bool fAtS = n.S.DistanceTo(farOldPt) <= joinTol;
                    bool fAtE = !fAtS && n.E.DistanceTo(farOldPt) <= joinTol;
                    if (!fAtS && !fAtE) continue;

                    visited.Add(n.Id);
                    n.Br.UpgradeOpen();
                    n.Br.Position = new Point3d(n.S.X + side.X, n.S.Y + side.Y, 0.0);
                    n.Br.RecordGraphicsModified(true);

                    Point3d otherElbowPt = fAtS ? n.E : n.S;
                    foreach (var nextRun in allNodes)
                    {
                        if (visited.Contains(nextRun.Id)) continue;
                        if (isPipe ? !nextRun.Def.IsStraightPipe : !nextRun.Def.IsStraightDuct) continue;
                        if (nextRun.E.DistanceTo(otherElbowPt) <= joinTol)
                        {
                            ApplyJointDisplacementToRun(tr, db, allNodes, visited, nextRun, true, side, sc);
                            break;
                        }
                        if (nextRun.S.DistanceTo(otherElbowPt) <= joinTol)
                        {
                            ApplyJointDisplacementToRun(tr, db, allNodes, visited, nextRun, false, side, sc);
                            break;
                        }
                    }
                    break;
                }
            }
        }

        private static void SyncStraightRunConnectedNetwork(
            Transaction tr, Database db, ObjectId selfId, SmartMepDef selfDef,
            Point3d oldS, Point3d oldE, Point3d newS, Point3d newE, double oldWMm,
            Vector3d bodyMove, SmartGripKind kind, double sc)
        {
            bool isPipe = selfDef.IsStraightPipe;
            double joinTol = Math.Max(65.0 * sc, (oldWMm * 0.5) * sc * 0.35);
            var nodes = ScanSmartNetwork(tr, db, selfId);
            var visited = new HashSet<ObjectId> { selfId };

            // 1. الاكسسوارات المحمولة على الصاج/الماسورة
            if (kind == SmartGripKind.CenterMove && bodyMove.Length > 1e-4)
            {
                MoveHostedAccessoriesOnRun(tr, db, selfId, oldS, oldE, oldWMm, bodyMove, sc);
            }
            else if ((kind == SmartGripKind.DuctResizeLeft || kind == SmartGripKind.DuctResizeRight) && oldWMm > 10.0)
            {
                ScaleHostedDampersOnRun(tr, db, selfId, oldS, oldE, oldWMm, selfDef.WidthMm, sc);

                // تحديث عرض الأكواع الملاصقة للصاج عند تغيير مقاس الصاج بالسحب!
                if (selfDef.IsStraightDuct)
                {
                    foreach (var n in nodes)
                    {
                        if (n.Def.Kind != "DUCT_ELBOW") continue;
                        if (Math.Abs(n.Def.WidthMm - oldWMm) > 1.0) continue;
                        bool touches = n.S.DistanceTo(oldS) <= joinTol || n.S.DistanceTo(oldE) <= joinTol
                                    || n.E.DistanceTo(oldS) <= joinTol || n.E.DistanceTo(oldE) <= joinTol;
                        if (!touches) continue;
                        n.Def.WidthMm = selfDef.WidthMm;
                        n.Def.Spec = selfDef.Spec;
                        SmartMepBlockFactory.RebuildSmartBlock(tr, db, n.Br, n.Def, n.Br.Position, n.Br.Rotation, sc);
                    }
                }
                return;
            }

            // 2. تحديد الأطراف التي تحركت ومقدار إزاحة كل طرف (سواء في CenterMove أو StartStretch أو EndStretch!)
            var movedEnds = new List<(Point3d OldPt, Vector3d Delta)>();
            if (kind == SmartGripKind.CenterMove && bodyMove.Length > 1e-4)
            {
                movedEnds.Add((oldS, bodyMove));
                movedEnds.Add((oldE, bodyMove));
            }
            else if (kind == SmartGripKind.DuctStartStretch && newS.DistanceTo(oldS) > 1e-4)
            {
                movedEnds.Add((oldS, newS - oldS));
            }
            else if (kind == SmartGripKind.DuctEndStretch && newE.DistanceTo(oldE) > 1e-4)
            {
                movedEnds.Add((oldE, newE - oldE));
            }

            if (movedEnds.Count == 0) return;

            // 3. تحريك الأكواع الملاصقة للأطراف المتحركة + تمديد/تحريك القطع المتعامدة المتصلة بها (حتى مع السحب المائل!)
            foreach (var me in movedEnds)
            {
                bool foundElbow = false;
                foreach (var n in nodes)
                {
                    if (visited.Contains(n.Id) || !n.Def.IsElbow) continue;
                    if (isPipe ? (n.Def.Kind != "PIPE_ELBOW") : (n.Def.Kind != "DUCT_ELBOW")) continue;

                    bool atS = n.S.DistanceTo(me.OldPt) <= joinTol;
                    bool atE = !atS && n.E.DistanceTo(me.OldPt) <= joinTol;
                    if (!atS && !atE) continue;

                    foundElbow = true;
                    visited.Add(n.Id);
                    n.Br.UpgradeOpen();
                    n.Br.Position = new Point3d(n.S.X + me.Delta.X, n.S.Y + me.Delta.Y, 0.0);
                    n.Br.RecordGraphicsModified(true);

                    Point3d otherEnd = atS ? n.E : n.S;
                    foreach (var adj in nodes)
                    {
                        if (visited.Contains(adj.Id)) continue;
                        if (isPipe ? !adj.Def.IsStraightPipe : !adj.Def.IsStraightDuct) continue;
                        if (adj.E.DistanceTo(otherEnd) <= joinTol)
                        {
                            ApplyJointDisplacementToRun(tr, db, nodes, visited, adj, true, me.Delta, sc);
                            break;
                        }
                        if (adj.S.DistanceTo(otherEnd) <= joinTol)
                        {
                            ApplyJointDisplacementToRun(tr, db, nodes, visited, adj, false, me.Delta, sc);
                            break;
                        }
                    }
                }

                // إذا كان هناك فرع متصل مباشرة بدون كوع عند الطرف المتحرك
                if (!foundElbow)
                {
                    foreach (var adj in nodes)
                    {
                        if (visited.Contains(adj.Id)) continue;
                        if (isPipe ? !adj.Def.IsStraightPipe : !adj.Def.IsStraightDuct) continue;
                        if (adj.E.DistanceTo(me.OldPt) <= joinTol)
                            ApplyJointDisplacementToRun(tr, db, nodes, visited, adj, true, me.Delta, sc);
                        else if (adj.S.DistanceTo(me.OldPt) <= joinTol)
                            ApplyJointDisplacementToRun(tr, db, nodes, visited, adj, false, me.Delta, sc);
                    }
                }
            }
        }

        private static void MoveHostedAccessoriesOnRun(
            Transaction tr, Database db, ObjectId runId, Point3d oldS, Point3d oldE, double runWMm, Vector3d moveVec, double sc)
        {
            double oldLen = oldS.DistanceTo(oldE);
            if (oldLen < 1.0) return;
            Vector3d dir = (oldE - oldS).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double halfW = (runWMm * 0.5) * sc;

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == runId) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                if (SmartMepDef.TryRead(obr, out _)) continue;
                if (!MepSmartBlockGripOverrule.IsMepAccessoryBlock(obr)) continue;

                Point3d bp = new Point3d(obr.Position.X, obr.Position.Y, 0.0);
                double t = (bp - oldS).DotProduct(dir);
                double lat = Math.Abs((bp - oldS).DotProduct(perp));
                if (t >= -120.0 * sc && t <= oldLen + 120.0 * sc && lat <= halfW + 140.0 * sc)
                {
                    obr.UpgradeOpen();
                    obr.TransformBy(Matrix3d.Displacement(moveVec));
                    obr.RecordGraphicsModified(true);
                    SyncAccessoryTagAndConnectedFlex(tr, db, obr.ObjectId, bp, bp + moveVec, moveVec, sc);
                }
            }
        }

        private static void ScaleHostedDampersOnRun(
            Transaction tr, Database db, ObjectId runId, Point3d oldS, Point3d oldE, double oldWMm, double newWMm, double sc)
        {
            double oldLen = oldS.DistanceTo(oldE);
            if (oldLen < 1.0 || oldWMm < 10.0) return;
            Vector3d dir = (oldE - oldS).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0.0);
            double halfW = (oldWMm * 0.5) * sc;
            double ratio = newWMm / oldWMm;

            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == runId) continue;
                if (!(tr.GetObject(oid, OpenMode.ForRead) is BlockReference obr)) continue;
                if (SmartMepDef.TryRead(obr, out _)) continue;

                using (var rbAcc = obr.GetXDataForApplication(AccessoryXDataHelper.AppName))
                {
                    if (rbAcc == null) continue;
                }

                Point3d bp = new Point3d(obr.Position.X, obr.Position.Y, 0.0);
                double t = (bp - oldS).DotProduct(dir);
                double lat = Math.Abs((bp - oldS).DotProduct(perp));
                if (t >= -120.0 * sc && t <= oldLen + 120.0 * sc && lat <= halfW + 140.0 * sc)
                {
                    obr.UpgradeOpen();
                    obr.ScaleFactors = new Scale3d(obr.ScaleFactors.X, obr.ScaleFactors.Y * ratio, obr.ScaleFactors.Z);
                    obr.RecordGraphicsModified(true);
                }
            }
        }

        private static void SyncAccessoryTagAndConnectedFlex(
            Transaction tr, Database db, ObjectId accId, Point3d oldPos, Point3d newPos, Vector3d disp, double sc)
        {
            BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            double flexTol = 380.0 * sc;
            MText nearestTag = null;
            double bestTagDist = 620.0 * sc;

            foreach (ObjectId oid in space)
            {
                if (oid.IsNull || oid.IsErased || oid == accId) continue;
                Entity e = tr.GetObject(oid, OpenMode.ForRead) as Entity;
                if (e == null) continue;

                if (e is BlockReference fbr && SmartMepDef.TryRead(fbr, out SmartMepDef fdef) && fdef.IsFlex)
                {
                    Point3d fs = fdef.GetWorldStart(fbr);
                    Point3d fe = fdef.GetWorldEnd(fbr);
                    double dS = fs.DistanceTo(oldPos);
                    double dE = fe.DistanceTo(oldPos);
                    if (dS <= flexTol || dE <= flexTol)
                    {
                        Point3d pStart = (dS <= dE) ? newPos : fs;
                        Point3d pEnd = (dS <= dE) ? fe : newPos;
                        double nLen = pStart.DistanceTo(pEnd);
                        if (nLen >= 40.0 * sc)
                        {
                            double nRot = Math.Atan2(pEnd.Y - pStart.Y, pEnd.X - pStart.X);
                            fdef.LengthDrw = nLen;
                            SmartMepBlockFactory.RebuildSmartBlock(tr, db, fbr, fdef, pStart, nRot, sc);
                        }
                    }
                    continue;
                }

                if (e is MText mt && (mt.Layer == DuctGeometryBuilder.TagLayer || mt.Layer == PipeCatalog.PipeTagLayer))
                {
                    double dt = mt.Location.DistanceTo(oldPos);
                    if (dt < bestTagDist) { bestTagDist = dt; nearestTag = mt; }
                }
            }

            if (nearestTag != null)
            {
                nearestTag.UpgradeOpen();
                nearestTag.TransformBy(Matrix3d.Displacement(disp));
            }
        }
    }

    // =========================================================================
    // 7. المدير العام لتفعيل Overrules + Hover + أحداث النقر على (+) والتدوير 90°
    // =========================================================================
    public static class MepSmartOverruleAndHoverHost
    {
        private static MepSmartBlockGripOverrule _blockGripOverrule;
        private static bool _registered;
        private static bool _idleHooked;

        private static readonly Dictionary<ObjectId, PendingSmartGripSync> _pendingSyncs = new Dictionary<ObjectId, PendingSmartGripSync>();
        private static readonly HashSet<ObjectId> _pendingRotates = new HashSet<ObjectId>();
        internal static (ObjectId DuctId, bool IsEnd)? PendingConnectorClick { get; set; }

        public static void Register()
        {
            if (_registered) return;
            try
            {
                _blockGripOverrule = new MepSmartBlockGripOverrule();
                Overrule.AddOverrule(RXObject.GetClass(typeof(BlockReference)), _blockGripOverrule, true);
                Overrule.Overruling = true;
                // تم إلغاء إظهار الأسهم عند التمرير بالماوس (Hover) بناءً على طلب المستخدم — المقابض تظهر عند التحديد فقط!
                _registered = true;
            }
            catch { }
        }

        public static void Unregister()
        {
            if (!_registered) return;
            try
            {
                MepSmartHoverManager.Unregister();
                MepSmartDragPreviewManager.Clear();
                if (_idleHooked)
                {
                    AcadApp.Idle -= OnIdleFlush;
                    _idleHooked = false;
                }
                _pendingSyncs.Clear();
                _pendingRotates.Clear();
                PendingConnectorClick = null;

                if (_blockGripOverrule != null)
                {
                    Overrule.RemoveOverrule(RXObject.GetClass(typeof(BlockReference)), _blockGripOverrule);
                    _blockGripOverrule.Dispose();
                    _blockGripOverrule = null;
                }
                _registered = false;
            }
            catch { }
        }

        internal static void EnqueueGripSync(PendingSmartGripSync op)
        {
            if (op == null || op.EntityId.IsNull) return;
            _pendingSyncs[op.EntityId] = op;
            EnsureIdleHooked();
        }

        internal static void EnqueueRotateAccessory(ObjectId accId)
        {
            if (accId.IsNull) return;
            _pendingRotates.Add(accId);
            EnsureIdleHooked();
        }

        internal static void EnqueueConnectorClick(ObjectId ductId, bool isEnd)
        {
            if (ductId.IsNull) return;
            PendingConnectorClick = (ductId, isEnd);
            EnsureIdleHooked();
        }

        private static void EnsureIdleHooked()
        {
            if (_idleHooked) return;
            _idleHooked = true;
            AcadApp.Idle += OnIdleFlush;
        }

        private static void OnIdleFlush(object sender, EventArgs e)
        {
            AcadApp.Idle -= OnIdleFlush;
            _idleHooked = false;
            MepSmartHoverManager.EndDragSuppression();

            // 1. تنفيذ مزامنة السحب/التطويل/تعديل المقاس
            if (_pendingSyncs.Count > 0)
            {
                var ops = _pendingSyncs.Values.ToList();
                _pendingSyncs.Clear();
                foreach (var op in ops)
                {
                    try
                    {
                        if (op.Doc == null) continue;
                        using (op.Doc.LockDocument())
                            MepSmartSyncKernel.ApplySmartGripSync(op);
                    }
                    catch { }
                }
            }

            // 2. تنفيذ تدوير الاكسسوارات 90° بنقرة واحدة
            if (_pendingRotates.Count > 0)
            {
                var ids = _pendingRotates.ToList();
                _pendingRotates.Clear();
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    try
                    {
                        using (doc.LockDocument())
                        using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                        {
                            foreach (var id in ids)
                            {
                                if (!id.IsNull && !id.IsErased && tr.GetObject(id, OpenMode.ForWrite) is BlockReference br)
                                {
                                    br.Rotation += Math.PI * 0.5;
                                    br.RecordGraphicsModified(true);
                                }
                            }
                            tr.Commit();
                        }
                        doc.Editor.UpdateScreen();
                    }
                    catch { }
                }
            }

            // 3. تنفيذ نقرة زر (+) الأخضر على طرف الصاج
            if (PendingConnectorClick.HasValue)
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc != null)
                {
                    MepSmartHoverManager.ClearTransients();
                    doc.SendStringToExecute("\x03\x03MEPFLOW_SMART_CONNECTOR ", true, false, false);
                }
            }
        }
    }
}
