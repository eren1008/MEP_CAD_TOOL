using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum DamperType
    {
        VCD,
        FD,
        FSD
    }

    public static class AccessoryXDataHelper
    {
        public const string AppName = "HVAC_ACC_APP";

        public static void AttachDamperMetadata(
            Transaction tr,
            Database db,
            BlockReference blkRef,
            DamperType type,
            double width,
            double height,
            double bop)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(AppName))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = AppName };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }

            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, type.ToString()),
                new TypedValue((int)DxfCode.ExtendedDataReal, width),
                new TypedValue((int)DxfCode.ExtendedDataReal, height),
                new TypedValue((int)DxfCode.ExtendedDataReal, bop)))
            {
                blkRef.XData = rb;
            }
        }
    }

    public static class DamperGeometryBuilder
    {
        public const string VcdLayer = "M-DUCT-ACC";
        public const string FireDamperLayer = "M-DUCT-FD";

        public static List<Entity> BuildLocalGeometry(DamperType type, double width, bool isPreview)
        {
            var entities = new List<Entity>();
            double halfW = width / 2.0;

            if (type == DamperType.VCD)
            {
                // Realistic Multi-Blade Flanged VCD — EXACT width [-halfW, +halfW] = width mm (no oversized flanges)
                double casingHalf = Math.Max(32.0, Math.Min(width * 0.14, 65.0));
                double frameThick = Math.Max(6.0, Math.Min(width * 0.024, 12.0));

                // 1) Exact-width flanged casing body (strictly width mm from -halfW to +halfW)
                entities.Add(MakeLine(-casingHalf, -halfW, casingHalf, -halfW, isPreview, 3));
                entities.Add(MakeLine(-casingHalf, halfW, casingHalf, halfW, isPreview, 3));
                entities.Add(MakeThickLine(-casingHalf, -halfW, -casingHalf, halfW, frameThick, isPreview, 3));
                entities.Add(MakeThickLine(casingHalf, -halfW, casingHalf, halfW, frameThick, isPreview, 3));

                double lipOff = Math.Max(10.0, casingHalf * 0.28);
                entities.Add(MakeLine(-casingHalf + lipOff, -halfW, -casingHalf + lipOff, halfW, isPreview, 8));
                entities.Add(MakeLine(casingHalf - lipOff, -halfW, casingHalf - lipOff, halfW, isPreview, 8));

                // 2) Multi-blade opposed aerofoil vanes + pivot pins + linkage rod
                int bladeCount = width < 260.0 ? 2 : (width < 520.0 ? 2 : (width < 850.0 ? 3 : (width < 1200.0 ? 4 : 5)));
                double span = width * 0.86;
                double pitch = span / bladeCount;
                double bladeHalfLen = Math.Min(pitch * 0.42, casingHalf * 1.05);
                double bladeTiltRad = 35.0 * Math.PI / 180.0;
                double dxB = bladeHalfLen * Math.Sin(bladeTiltRad);
                double dyB = bladeHalfLen * Math.Cos(bladeTiltRad);
                double pinR = Math.Max(5.0, Math.Min(width * 0.022, 12.0));
                double bladeThick = Math.Max(6.0, Math.Min(width * 0.022, 11.0));

                double firstTipY = 0.0, lastTipY = 0.0;
                for (int i = 0; i < bladeCount; i++)
                {
                    double cy = -span * 0.5 + pitch * (i + 0.5);
                    double sign = (bladeCount > 1 && (i % 2 == 1)) ? -1.0 : 1.0;
                    entities.Add(MakeThickLine(-dxB * sign, cy - dyB, dxB * sign, cy + dyB, bladeThick, isPreview, 3));
                    entities.Add(MakeCircle(0.0, cy, pinR, isPreview, 3));
                    if (i == 0) firstTipY = cy;
                    lastTipY = cy;
                }
                if (bladeCount > 1)
                    entities.Add(MakeLine(dxB * 0.55, firstTipY, dxB * 0.55, lastTipY, isPreview, 8));

                // 3) Compact External Quadrant Regulator (0°–90°) + Locking Lever Handle
                double shaftLen = Math.Max(28.0, Math.Min(width * 0.14, 65.0));
                double quadCenterY = halfW + shaftLen;
                double quadR = Math.Max(24.0, Math.Min(width * 0.11, 50.0));

                double collarW = Math.Max(12.0, pinR * 1.4);
                double collarH = Math.Max(10.0, shaftLen * 0.35);
                entities.Add(MakeLine(-collarW, halfW, collarW, halfW, isPreview, 3));
                entities.Add(MakeLine(-collarW, halfW + collarH, collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeLine(-collarW, halfW, -collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeLine(collarW, halfW, collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeThickLine(0.0, halfW + collarH, 0.0, quadCenterY, Math.Max(5.0, frameThick * 0.75), isPreview, 3));
                entities.Add(MakeCircle(0.0, quadCenterY, pinR * 1.05, isPreview, 3));

                entities.Add(MakeArc(0.0, quadCenterY, quadR, 0.0, Math.PI * 0.5, isPreview, 3));
                entities.Add(MakeLine(0.0, quadCenterY, quadR, quadCenterY, isPreview, 3));
                entities.Add(MakeLine(0.0, quadCenterY, 0.0, quadCenterY + quadR, isPreview, 3));

                double leverLen = quadR * 1.32;
                double lx = leverLen * Math.Cos(Math.PI * 0.25);
                double ly = quadCenterY + leverLen * Math.Sin(Math.PI * 0.25);
                entities.Add(MakeThickLine(0.0, quadCenterY, lx, ly, Math.Max(7.0, frameThick * 0.9), isPreview, 3));
                entities.Add(MakeCircle(lx, ly, Math.Max(8.0, pinR * 1.15), isPreview, 3));
            }
            else
            {
                double sleeveHalfLen = 75.0;
                short colorIdx = 1;

                entities.Add(MakeLine(-sleeveHalfLen, -halfW, sleeveHalfLen, -halfW, isPreview, colorIdx));
                entities.Add(MakeLine(-sleeveHalfLen, halfW, sleeveHalfLen, halfW, isPreview, colorIdx));
                entities.Add(MakeLine(-sleeveHalfLen, -halfW, -sleeveHalfLen, halfW, isPreview, colorIdx));
                entities.Add(MakeLine(sleeveHalfLen, -halfW, sleeveHalfLen, halfW, isPreview, colorIdx));
                entities.Add(MakeThickLine(-sleeveHalfLen, -halfW, sleeveHalfLen, halfW, 20.0, isPreview, colorIdx));

                double stemLen = 90.0;
                entities.Add(MakeLine(0, halfW, 0, halfW + stemLen, isPreview, colorIdx));

                if (type == DamperType.FD)
                {
                    entities.Add(MakeCircle(0, halfW + stemLen + 25.0, 25.0, isPreview, colorIdx));
                }
                else
                {
                    double boxHalf = 40.0;
                    double cy = halfW + stemLen + boxHalf;
                    entities.Add(MakeLine(-boxHalf, cy - boxHalf, boxHalf, cy - boxHalf, isPreview, colorIdx));
                    entities.Add(MakeLine(-boxHalf, cy + boxHalf, boxHalf, cy + boxHalf, isPreview, colorIdx));
                    entities.Add(MakeLine(-boxHalf, cy - boxHalf, -boxHalf, cy + boxHalf, isPreview, colorIdx));
                    entities.Add(MakeLine(boxHalf, cy - boxHalf, boxHalf, cy + boxHalf, isPreview, colorIdx));
                    entities.Add(MakeLine(-boxHalf, cy - boxHalf, boxHalf, cy + boxHalf, isPreview, colorIdx));
                    entities.Add(MakeLine(-boxHalf, cy + boxHalf, boxHalf, cy - boxHalf, isPreview, colorIdx));
                }
            }

            return entities;
        }

        public static MText CreateDamperTag(
            Point3d insertPt,
            Vector3d ductDir,
            double width,
            double height,
            DamperType type,
            bool flippedSide)
        {
            Vector3d perp = DuctGeometryBuilder.Perp2D(ductDir);
            if (flippedSide) perp = -perp;

            double angle = Math.Atan2(ductDir.Y, ductDir.X);
            double textAngle = angle;

            if (textAngle > Math.PI / 2.0 || textAngle <= -Math.PI / 2.0)
                textAngle += Math.PI;

            double offsetDist = (width / 2.0) + (type == DamperType.VCD ? 290.0 : 260.0);
            Point3d tagPos = insertPt + (perp * offsetDist);

            return new MText
            {
                Layer = DuctGeometryBuilder.TagLayer,
                Location = tagPos,
                Rotation = textAngle,
                TextHeight = 110.0,
                Attachment = AttachmentPoint.MiddleCenter,
                Contents = $"{type} {width:0}x{height:0}"
            };
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short previewColor)
        {
            var line = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ApplyStyle(line, isPreview, previewColor);
            return line;
        }

        private static DbPolyline MakeThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short previewColor)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0.0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0.0, thick, thick);
            ApplyStyle(pl, isPreview, previewColor);
            return pl;
        }

        private static Circle MakeCircle(double cx, double cy, double r, bool isPreview, short previewColor)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            ApplyStyle(c, isPreview, previewColor);
            return c;
        }

        private static Arc MakeArc(double cx, double cy, double r, double startAngle, double endAngle, bool isPreview, short previewColor)
        {
            var a = new Arc(new Point3d(cx, cy, 0), r, startAngle, endAngle);
            ApplyStyle(a, isPreview, previewColor);
            return a;
        }

        private static void ApplyStyle(Entity ent, bool isPreview, short previewColor)
        {
            if (isPreview)
            {
                ent.ColorIndex = previewColor;
            }
            else
            {
                ent.Layer = "0";
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
            }
        }
    }

    public class DamperPlacementJig : DrawJig
    {
        private readonly MainDuctMetadata _main;
        private readonly Vector3d _ductDir;
        private readonly Vector3d _ductPerp;
        private readonly double _ductLength;
        private readonly double _baseAngle;

        private readonly DamperType _type;
        private readonly bool _manualFlip;

        private Point3d _insertPt;
        private bool _isFlipped;

        public Point3d InsertPoint => _insertPt;
        public bool IsFlipped => _isFlipped;
        public double RotationAngle => _isFlipped ? _baseAngle + Math.PI : _baseAngle;

        public DamperPlacementJig(MainDuctMetadata main, Point3d initialAxisPt, DamperType type, bool manualFlip)
        {
            _main = main;
            Vector3d segVec = main.AxisEnd - main.AxisStart;
            _ductLength = segVec.Length;
            _ductDir = segVec.GetNormal();
            _ductPerp = DuctGeometryBuilder.Perp2D(_ductDir);
            _baseAngle = Math.Atan2(_ductDir.Y, _ductDir.X);

            _type = type;
            _manualFlip = manualFlip;
            _insertPt = ClampToDuctAxis(initialAxisPt);
            _isFlipped = manualFlip;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var opts = new JigPromptPointOptions(
                $"\nSlide along duct to place {_type} ({_main.Width:0}x{_main.Height:0}) or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates
                                   | UserInputControls.NullResponseAccepted;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Flip");
            opts.Keywords.Add("Tag");
            opts.Keywords.Add("Width");

            PromptPointResult ppr = prompts.AcquirePoint(opts);

            if (ppr.Status == PromptStatus.Keyword)
                return SamplerStatus.OK;

            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None)
                return SamplerStatus.Cancel;

            Point3d mousePt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d newInsert = ClampToDuctAxis(mousePt);

            double sideDot = (mousePt - newInsert).DotProduct(_ductPerp);
            bool mouseFlipped = Math.Abs(sideDot) > 15.0 ? (sideDot < 0.0) : _isFlipped;
            bool finalFlip = _manualFlip ? !mouseFlipped : mouseFlipped;

            if (newInsert.DistanceTo(_insertPt) < 1e-3 && finalFlip == _isFlipped)
                return SamplerStatus.NoChange;

            _insertPt = newInsert;
            _isFlipped = finalFlip;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            List<Entity> previewEnts = DamperGeometryBuilder.BuildLocalGeometry(_type, _main.Width, isPreview: true);

            Matrix3d transform =
                Matrix3d.Displacement(_insertPt.GetAsVector()) *
                Matrix3d.Rotation(RotationAngle, Vector3d.ZAxis, Point3d.Origin);

            try
            {
                foreach (Entity ent in previewEnts)
                {
                    ent.TransformBy(transform);
                    draw.Geometry.Draw(ent);
                }
            }
            finally
            {
                foreach (Entity ent in previewEnts)
                    ent.Dispose();
            }

            return true;
        }

        private Point3d ClampToDuctAxis(Point3d rawPt)
        {
            if (_ductLength < 1.0) return _main.AxisStart;

            double proj = (rawPt - _main.AxisStart).DotProduct(_ductDir);
            double margin = _ductLength > 220.0 ? 100.0 : (_ductLength * 0.5);
            double clamped = Math.Max(margin, Math.Min(_ductLength - margin, proj));

            return _main.AxisStart + (_ductDir * clamped);
        }
    }

    public class DuctAccessoriesCommands
    {
        private static bool _addTag = true;

        [CommandMethod("INSERT_VCD")]
        public void InsertVolumeDamper() { if (!LicenseGuard.EnsureAuthorized()) return; RunDamperCommand(DamperType.VCD); }

        [CommandMethod("INSERT_FD")]
        public void InsertFireDamper() { if (!LicenseGuard.EnsureAuthorized()) return; RunDamperCommand(DamperType.FD); }

        [CommandMethod("INSERT_FSD")]
        public void InsertFireSmokeDamper() { if (!LicenseGuard.EnsureAuthorized()) return; RunDamperCommand(DamperType.FSD); }

        private void RunDamperCommand(DamperType initialType)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            DuctRoutingCommand.EnsureDuctLayersExist(db);
            EnsureAccessoryLayersExist(db);

            DamperType currentType = initialType;

            while (true)
            {
                var peo = new PromptEntityOptions(
                    $"\nSelect duct to insert {currentType} (or Esc to exit): ");
                peo.SetRejectMessage("\nPlease select a duct line drawn by the HVAC tool.");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                MainDuctMetadata mainMeta;
                Point3d initialAxisPt;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!DuctXDataHelper.TryReadDuctData(tr, db, per.ObjectId, out mainMeta))
                    {
                        ed.WriteMessage("\nSelected line has no HVAC duct metadata (XData).");
                        continue;
                    }

                    Line centerLine = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                    Point3d rawPick = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                    initialAxisPt = centerLine.GetClosestPointTo(rawPick, extend: false);

                    tr.Commit();
                }

                bool manualFlip = false;

                while (true)
                {
                    var jig = new DamperPlacementJig(mainMeta, initialAxisPt, currentType, manualFlip);
                    PromptResult dragRes = ed.Drag(jig);

                    if (dragRes.Status == PromptStatus.Keyword)
                    {
                        switch (dragRes.StringResult)
                        {
                            case "Type":
                                currentType = (DamperType)(((int)currentType + 1) % 3);
                                ed.WriteMessage($"\nSwitched damper type to: {currentType}");
                                break;
                            case "Flip":
                                manualFlip = !manualFlip;
                                break;
                            case "Tag":
                                _addTag = !_addTag;
                                ed.WriteMessage($"\nAuto-Tag is now {(_addTag ? "ON" : "OFF")}.");
                                break;
                            case "Width":
                                var pwo = new PromptDoubleOptions($"\nEnter {currentType} Width (mm)")
                                {
                                    DefaultValue = mainMeta.Width,
                                    UseDefaultValue = true,
                                    AllowZero = false,
                                    AllowNegative = false
                                };
                                var pwr = ed.GetDouble(pwo);
                                if (pwr.Status == PromptStatus.OK && pwr.Value >= 50.0)
                                    mainMeta.Width = pwr.Value;
                                break;
                        }
                        continue;
                    }

                    if (dragRes.Status == PromptStatus.OK)
                    {
                        CommitDamperBlock(db, mainMeta, currentType, jig.InsertPoint, jig.RotationAngle, jig.IsFlipped);
                    }

                    break;
                }
            }
        }

        private void CommitDamperBlock(
            Database db,
            MainDuctMetadata main,
            DamperType type,
            Point3d insertPt,
            double rotation,
            bool isFlipped)
        {
            string blockName = $"HVAC_{type}_EXACT_{main.Width:0}";
            string targetLayer = type == DamperType.VCD
                ? DamperGeometryBuilder.VcdLayer
                : DamperGeometryBuilder.FireDamperLayer;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId blkDefId;

                if (!bt.Has(blockName))
                {
                    bt.UpgradeOpen();
                    var btrDef = new BlockTableRecord { Name = blockName };
                    blkDefId = bt.Add(btrDef);
                    tr.AddNewlyCreatedDBObject(btrDef, true);

                    List<Entity> localEnts = DamperGeometryBuilder.BuildLocalGeometry(type, main.Width, isPreview: false);
                    foreach (Entity ent in localEnts)
                    {
                        btrDef.AppendEntity(ent);
                        tr.AddNewlyCreatedDBObject(ent, true);
                    }
                }
                else
                {
                    blkDefId = bt[blockName];
                }

                BlockTableRecord currentSpace = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rotation,
                    Layer = targetLayer
                };

                currentSpace.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                AccessoryXDataHelper.AttachDamperMetadata(tr, db, blkRef, type, main.Width, main.Height, main.Bop);

                if (_addTag)
                {
                    Vector3d ductDir = (main.AxisEnd - main.AxisStart).GetNormal();
                    MText tag = DamperGeometryBuilder.CreateDamperTag(
                        insertPt, ductDir, main.Width, main.Height, type, isFlipped);
                    currentSpace.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);
                }

                tr.Commit();
            }
        }

        private void EnsureAccessoryLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                CreateLayerIfMissing(tr, lt, DamperGeometryBuilder.VcdLayer, 3);
                CreateLayerIfMissing(tr, lt, DamperGeometryBuilder.FireDamperLayer, 1);

                tr.Commit();
            }
        }

        private void CreateLayerIfMissing(Transaction tr, LayerTable lt, string name, short colorIndex)
        {
            if (lt.Has(name)) return;

            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }
    }
}
