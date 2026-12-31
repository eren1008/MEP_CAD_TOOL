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
            double w = Math.Max(100.0, width);
            double halfW = w * 0.5;

            if (type == DamperType.VCD)
            {
                // Realistic Multi-Blade Opposed Aerofoil VCD — EXACT width [-halfW, +halfW] = width mm
                double casingHalf = Math.Max(36.0, Math.Min(w * 0.14, 68.0));
                double frameThick = Math.Max(6.0, Math.Min(w * 0.022, 12.0));

                // 1) Exact-width flanged casing body with inner gasket/flange ribs
                entities.Add(MakeLine(-casingHalf, -halfW, casingHalf, -halfW, isPreview, 3));
                entities.Add(MakeLine(-casingHalf, halfW, casingHalf, halfW, isPreview, 3));
                entities.Add(MakeThickLine(-casingHalf, -halfW, -casingHalf, halfW, frameThick, isPreview, 3));
                entities.Add(MakeThickLine(casingHalf, -halfW, casingHalf, halfW, frameThick, isPreview, 3));

                double lipOff = Math.Max(10.0, casingHalf * 0.28);
                entities.Add(MakeLine(-casingHalf + lipOff, -halfW, -casingHalf + lipOff, halfW, isPreview, 8));
                entities.Add(MakeLine(casingHalf - lipOff, -halfW, casingHalf - lipOff, halfW, isPreview, 8));

                // 2) Double-line aerofoil opposed blades + central pivot shafts + linkage tie rod
                int bladeCount = w < 480.0 ? 2 : (w < 820.0 ? 3 : (w < 1180.0 ? 4 : 5));
                double span = w * 0.86;
                double pitch = span / bladeCount;
                double bladeHalfLen = Math.Min(pitch * 0.43, casingHalf * 0.96);
                double bladeTiltRad = 32.0 * Math.PI / 180.0;
                double dxB = bladeHalfLen * Math.Sin(bladeTiltRad);
                double dyB = bladeHalfLen * Math.Cos(bladeTiltRad);
                double foilHalf = Math.Max(3.5, Math.Min(6.5, w * 0.012));
                double px = -Math.Cos(bladeTiltRad) * foilHalf;
                double py = Math.Sin(bladeTiltRad) * foilHalf;
                double pinR = Math.Max(5.0, Math.Min(w * 0.022, 11.0));

                double firstTipY = 0.0, lastTipY = 0.0;
                for (int i = 0; i < bladeCount; i++)
                {
                    double cy = -span * 0.5 + pitch * (i + 0.5);
                    double sign = (bladeCount > 1 && (i % 2 == 1)) ? -1.0 : 1.0;
                    double x1 = -dxB * sign, y1 = cy - dyB;
                    double x2 = dxB * sign, y2 = cy + dyB;

                    // Aerofoil diamond profile for each opposed blade
                    entities.Add(MakeLine(x1, y1, px * sign, cy + py, isPreview, 3));
                    entities.Add(MakeLine(px * sign, cy + py, x2, y2, isPreview, 3));
                    entities.Add(MakeLine(x2, y2, -px * sign, cy - py, isPreview, 3));
                    entities.Add(MakeLine(-px * sign, cy - py, x1, y1, isPreview, 3));
                    entities.Add(MakeCircle(0.0, cy, pinR, isPreview, 3));

                    if (i == 0) firstTipY = cy;
                    lastTipY = cy;
                }
                if (bladeCount > 1)
                    entities.Add(MakeLine(dxB * 0.55, firstTipY, dxB * 0.55, lastTipY, isPreview, 8));

                // 3) External Graduated Quadrant Regulator (0°–90°) + Locking Wing-Nut Lever Handle
                double shaftLen = Math.Max(32.0, Math.Min(w * 0.14, 65.0));
                double quadCenterY = halfW + shaftLen;
                double quadR = Math.Max(26.0, Math.Min(w * 0.11, 52.0));

                double collarW = Math.Max(13.0, pinR * 1.45);
                double collarH = Math.Max(11.0, shaftLen * 0.35);
                entities.Add(MakeLine(-collarW, halfW, collarW, halfW, isPreview, 3));
                entities.Add(MakeLine(-collarW, halfW + collarH, collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeLine(-collarW, halfW, -collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeLine(collarW, halfW, collarW, halfW + collarH, isPreview, 3));
                entities.Add(MakeThickLine(0.0, halfW + collarH, 0.0, quadCenterY, Math.Max(5.0, frameThick * 0.75), isPreview, 3));
                entities.Add(MakeCircle(0.0, quadCenterY, pinR * 1.05, isPreview, 3));

                entities.Add(MakeArc(0.0, quadCenterY, quadR, 0.0, Math.PI * 0.5, isPreview, 3));
                entities.Add(MakeLine(0.0, quadCenterY, quadR, quadCenterY, isPreview, 3));
                entities.Add(MakeLine(0.0, quadCenterY, 0.0, quadCenterY + quadR, isPreview, 3));

                // Graduation ticks at 15°, 30°, 45°, 60°, 75°
                for (int deg = 15; deg <= 75; deg += 15)
                {
                    double ar = deg * Math.PI / 180.0;
                    entities.Add(MakeLine(
                        quadR * 0.80 * Math.Cos(ar), quadCenterY + quadR * 0.80 * Math.Sin(ar),
                        quadR * Math.Cos(ar), quadCenterY + quadR * Math.Sin(ar), isPreview, 8));
                }

                double leverLen = quadR * 1.36;
                double lx = leverLen * Math.Cos(Math.PI * 0.25);
                double ly = quadCenterY + leverLen * Math.Sin(Math.PI * 0.25);
                entities.Add(MakeThickLine(0.0, quadCenterY, lx, ly, Math.Max(7.0, frameThick * 0.90), isPreview, 3));
                entities.Add(MakeCircle(lx, ly, Math.Max(8.0, pinR * 1.15), isPreview, 3));
            }
            else
            {
                // Realistic UL 555 / UL 555S Fire Damper (FD) & Motorized Fire-Smoke Damper (FSD)
                short col = 1;
                double sl = Math.Max(70.0, Math.Min(w * 0.16, 95.0));
                double flangeExt = Math.Max(22.0, Math.Min(w * 0.06, 38.0));
                double wallThick = Math.Max(6.0, Math.Min(w * 0.020, 11.0));

                // 1) Heavy fire-rated sleeve + fire-wall L-profile retaining angle flanges
                entities.Add(MakeLine(-sl, -halfW, sl, -halfW, isPreview, col));
                entities.Add(MakeLine(-sl, halfW, sl, halfW, isPreview, col));
                entities.Add(MakeThickLine(-sl, -halfW, -sl, halfW, wallThick, isPreview, col));
                entities.Add(MakeThickLine(sl, -halfW, sl, halfW, wallThick, isPreview, col));

                double angX = sl * 0.72;
                entities.Add(MakeThickLine(-angX, -halfW - flangeExt, -angX, halfW + flangeExt, wallThick * 0.9, isPreview, col));
                entities.Add(MakeThickLine(angX, -halfW - flangeExt, angX, halfW + flangeExt, wallThick * 0.9, isPreview, col));
                entities.Add(MakeLine(-sl, -halfW - flangeExt, -angX, -halfW - flangeExt, isPreview, col));
                entities.Add(MakeLine(-sl, halfW + flangeExt, -angX, halfW + flangeExt, isPreview, col));
                entities.Add(MakeLine(angX, -halfW - flangeExt, sl, -halfW - flangeExt, isPreview, col));
                entities.Add(MakeLine(angX, halfW + flangeExt, sl, halfW + flangeExt, isPreview, col));

                // 2) Double-line steel fire barrier diagonal bar (universal UL/SMACNA FD/FSD signature)
                double barW = Math.Max(8.0, Math.Min(14.0, w * 0.022));
                double dxDiag = sl * 0.64;
                double dyDiag = halfW - 6.0;
                entities.Add(MakeThickLine(-dxDiag, -dyDiag, dxDiag, dyDiag, barW, isPreview, col));
                entities.Add(MakeLine(-dxDiag + barW * 0.9, -dyDiag, dxDiag, dyDiag - barW * 0.9, isPreview, 8));
                entities.Add(MakeLine(-dxDiag, -dyDiag + barW * 0.9, dxDiag - barW * 0.9, dyDiag, isPreview, 8));

                if (type == DamperType.FD)
                {
                    // Curtain-blade folded stack on -Y side
                    double stackH = Math.Min(48.0, w * 0.11);
                    for (int k = 0; k < 4; k++)
                    {
                        double yk = -halfW + (k + 0.5) * (stackH / 4.0);
                        entities.Add(MakeLine(-sl * 0.45, yk, sl * 0.45, yk, isPreview, col));
                    }

                    // External Fusible Link Assembly (74°C) on +Y side
                    double stemLen = Math.Max(52.0, Math.Min(w * 0.13, 82.0));
                    double cy = halfW + flangeExt + stemLen * 0.65;
                    double lHalfW = 28.0;
                    double lHalfH = 17.0;
                    entities.Add(MakeThickLine(0.0, halfW, 0.0, cy - lHalfH, Math.Max(5.0, wallThick * 0.75), isPreview, col));
                    entities.Add(MakeLine(-lHalfW, cy - lHalfH, lHalfW, cy - lHalfH, isPreview, col));
                    entities.Add(MakeLine(-lHalfW, cy + lHalfH, lHalfW, cy + lHalfH, isPreview, col));
                    entities.Add(MakeLine(-lHalfW, cy - lHalfH, -lHalfW, cy + lHalfH, isPreview, col));
                    entities.Add(MakeLine(lHalfW, cy - lHalfH, lHalfW, cy + lHalfH, isPreview, col));
                    entities.Add(MakeCircle(-11.0, cy, 7.0, isPreview, col));
                    entities.Add(MakeCircle(11.0, cy, 7.0, isPreview, col));
                    entities.Add(MakeLine(-18.0, cy, 18.0, cy, isPreview, col));
                }
                else
                {
                    // FSD: Multi-blade 3V smoke vanes inside sleeve + Belimo-style Spring-Return Motorized Actuator
                    int nBlades = w < 650.0 ? 3 : 4;
                    double span = w * 0.78;
                    double pitch = span / nBlades;
                    for (int i = 0; i < nBlades; i++)
                    {
                        double by = -span * 0.5 + pitch * (i + 0.5);
                        entities.Add(MakeCircle(0.0, by, 6.5, isPreview, col));
                        entities.Add(MakeLine(-sl * 0.34, by - pitch * 0.16, sl * 0.34, by + pitch * 0.16, isPreview, 8));
                    }

                    // Thermal-break stand-off bracket + drive shaft
                    double standOff = Math.Max(34.0, Math.Min(w * 0.08, 52.0));
                    double ay0 = halfW + flangeExt + standOff;
                    double actW = Math.Max(96.0, Math.Min(w * 0.22, 134.0));
                    double actH = Math.Max(74.0, Math.Min(w * 0.16, 98.0));

                    entities.Add(MakeLine(-18.0, halfW + flangeExt, -18.0, ay0, isPreview, col));
                    entities.Add(MakeLine(18.0, halfW + flangeExt, 18.0, ay0, isPreview, col));
                    entities.Add(MakeThickLine(0.0, halfW, 0.0, ay0 + actH * 0.25, Math.Max(6.0, wallThick * 0.85), isPreview, col));

                    // Actuator housing (outer + inner bezel)
                    entities.Add(MakeLine(-actW * 0.5, ay0, actW * 0.5, ay0, isPreview, col));
                    entities.Add(MakeLine(-actW * 0.5, ay0 + actH, actW * 0.5, ay0 + actH, isPreview, col));
                    entities.Add(MakeLine(-actW * 0.5, ay0, -actW * 0.5, ay0 + actH, isPreview, col));
                    entities.Add(MakeLine(actW * 0.5, ay0, actW * 0.5, ay0 + actH, isPreview, col));

                    double inset = 8.0;
                    entities.Add(MakeLine(-actW * 0.5 + inset, ay0 + inset, actW * 0.5 - inset, ay0 + inset, isPreview, 8));
                    entities.Add(MakeLine(-actW * 0.5 + inset, ay0 + actH - inset, actW * 0.5 - inset, ay0 + actH - inset, isPreview, 8));
                    entities.Add(MakeLine(-actW * 0.5 + inset, ay0 + inset, -actW * 0.5 + inset, ay0 + actH - inset, isPreview, 8));
                    entities.Add(MakeLine(actW * 0.5 - inset, ay0 + inset, actW * 0.5 - inset, ay0 + actH - inset, isPreview, 8));

                    // Motor drum with crisp 'M' vector strokes
                    double mcx = -actW * 0.16;
                    double mcy = ay0 + actH * 0.50;
                    double mr = actH * 0.29;
                    entities.Add(MakeCircle(mcx, mcy, mr, isPreview, col));
                    double mw = mr * 0.45, mh = mr * 0.52;
                    entities.Add(MakeLine(mcx - mw, mcy - mh, mcx - mw, mcy + mh, isPreview, col));
                    entities.Add(MakeLine(mcx - mw, mcy + mh, mcx, mcy - mh * 0.15, isPreview, col));
                    entities.Add(MakeLine(mcx, mcy - mh * 0.15, mcx + mw, mcy + mh, isPreview, col));
                    entities.Add(MakeLine(mcx + mw, mcy + mh, mcx + mw, mcy - mh, isPreview, col));

                    // Open/Closed Position Indicator Dial
                    double dcx = actW * 0.25;
                    double dcy = ay0 + actH * 0.50;
                    double dr = actH * 0.19;
                    entities.Add(MakeCircle(dcx, dcy, dr, isPreview, col));
                    entities.Add(MakeThickLine(dcx, dcy, dcx + dr * 0.72, dcy + dr * 0.72, 4.0, isPreview, col));

                    // Side Electrical Conduit / Junction Box Stub
                    double stubW = 24.0;
                    entities.Add(MakeLine(actW * 0.5, ay0 + actH * 0.30, actW * 0.5 + stubW, ay0 + actH * 0.30, isPreview, col));
                    entities.Add(MakeLine(actW * 0.5, ay0 + actH * 0.70, actW * 0.5 + stubW, ay0 + actH * 0.70, isPreview, col));
                    entities.Add(MakeLine(actW * 0.5 + stubW, ay0 + actH * 0.30, actW * 0.5 + stubW, ay0 + actH * 0.70, isPreview, col));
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
            string blockName = $"HVAC_{type}_REAL_{main.Width:0}";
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

    /// <summary>
    /// مولّد البلوكات الميكانيكية الواقعية عالية الدقة (مراوح سحب الدخان SEF + مراوح ضغط الهواء PF + وحدات FAHU + جريلات جانبية Side Grilles)
    /// </summary>
    public static class RealisticHvacBlocksBuilder
    {
        /// <summary>
        /// جريلة جانبية حقيقية (SMACNA Double-Deflection Side Grille):
        /// رقبة تثبيت مطابقة لعرض الصاج + إطار ألمنيوم خارجي مشطوف 45° + ريش توجيه هوائية + أسهم اتجاه تدفق نظيفة
        /// </summary>
        public static List<Entity> BuildRealisticSideGrilleLocal(SideGrilleType type, double width, bool isPreview)
        {
            var ents = new List<Entity>();
            double w = Math.Max(150.0, width);
            double hw = w * 0.5;
            bool isSupply = (type == SideGrilleType.SAG);
            short pCol = isSupply ? (short)5 : (type == SideGrilleType.SMG ? (short)1 : (type == SideGrilleType.LSG ? (short)4 : (short)3));

            double collarD = Math.Max(48.0, Math.Min(w * 0.14, 75.0));
            double frameD = Math.Max(36.0, Math.Min(w * 0.09, 52.0));
            double lip = Math.Max(22.0, Math.Min(w * 0.06, 34.0));
            double frameThick = Math.Max(6.0, Math.Min(w * 0.018, 10.0));

            // 1) رقبة التثبيت الخلفية (تتصل مباشرة بنهاية الدامبر VCD عند y=0 بعرض [-hw, +hw])
            AddRect(ents, -hw, 0.0, hw, collarD, isPreview, pCol);
            ents.Add(MakeLine(-hw, collarD * 0.36, hw, collarD * 0.36, isPreview, 8));

            // 2) الإطار الخارجي المشطوف 45° (Extruded Aluminum Bevel Frame)
            double yF0 = collarD;
            double yF1 = collarD + frameD;
            AddThickRect(ents, -hw - lip, yF0, hw + lip, yF1, frameThick, isPreview, pCol);

            double innerHw = Math.Max(40.0, hw - Math.Max(10.0, lip * 0.45));
            double yI0 = yF0 + 8.0;
            double yI1 = yF1 - 8.0;
            AddRect(ents, -innerHw, yI0, innerHw, yI1, isPreview, pCol);

            // خطوط الشطف 45° في أركان الإطار
            ents.Add(MakeLine(-hw - lip, yF0, -innerHw, yI0, isPreview, pCol));
            ents.Add(MakeLine(hw + lip, yF0, innerHw, yI0, isPreview, pCol));
            ents.Add(MakeLine(-hw - lip, yF1, -innerHw, yI1, isPreview, pCol));
            ents.Add(MakeLine(hw + lip, yF1, innerHw, yI1, isPreview, pCol));

            // 3) ريش التوجيه الهوائية (Aerofoil Louver Vanes) + قضيب الربط الأوسط
            int bladeCount = Math.Max(5, Math.Min(22, (int)Math.Round((innerHw * 2.0) / 38.0)));
            double step = (innerHw * 2.0) / (bladeCount + 1);
            ents.Add(MakeLine(-innerHw, (yI0 + yI1) * 0.5, innerHw, (yI0 + yI1) * 0.5, isPreview, 8));

            for (int i = 1; i <= bladeCount; i++)
            {
                double bx = -innerHw + i * step;
                double tilt;
                if (isSupply)
                    tilt = bx < -1.0 ? -9.0 : (bx > 1.0 ? 9.0 : 0.0);
                else
                    tilt = bx < -1.0 ? 7.0 : (bx > 1.0 ? -7.0 : 0.0);

                ents.Add(MakeLine(bx - tilt * 0.5, yI0, bx + tilt * 0.5, yI1, isPreview, pCol));
            }

            // 4) أسهم اتجاه التدفق المعمارية النظيفة (خارج للـ Supply SAG وداخل للـ Exhaust/Smoke SMG)
            double fy0 = yF1 + 18.0;
            double fLen = Math.Max(58.0, Math.Min(110.0, w * 0.22));
            double[] fracs = { -0.32, 0.0, 0.32 };
            foreach (double frac in fracs)
            {
                double fx = hw * frac;
                double spread = frac * (fLen * 0.44);
                double x1, y1, x2, y2;
                if (isSupply)
                {
                    x1 = fx; y1 = fy0;
                    x2 = fx + spread; y2 = fy0 + fLen;
                }
                else
                {
                    x1 = fx + spread; y1 = fy0 + fLen;
                    x2 = fx; y2 = fy0;
                }
                AddArrow(ents, x1, y1, x2, y2, Math.Max(14.0, Math.Min(22.0, fLen * 0.24)), isPreview, pCol);
            }

            return ents;
        }

        /// <summary>
        /// مروحة سحب دخان حقيقية مقاومة للحريق (SEF — 400°C/2hr Box Axial Smoke Extract Fan):
        /// جسم مزدوج الجدار معزول + 4 قواعد عزل اهتزاز + مروحة محورية 8 ريش + باب صيانة وصندوق عزل + وصلة قماش مرنة بالضبط على عرض الصاج + لوفر طرد
        /// </summary>
        public static List<Entity> BuildRealisticSmokeExtractFanLocal(
            double eqLen, double eqWid, double ductW, double stubLen, bool isPreview)
        {
            var ents = new List<Entity>();
            double hl = Math.Max(500.0, eqLen * 0.5);
            double hw = Math.Max(400.0, eqWid * 0.5);
            double stub = Math.Max(100.0, stubLen);
            double ins = Math.Min(55.0, eqWid * 0.055);
            double wallT = Math.Max(10.0, Math.Min(18.0, eqWid * 0.015));
            short col = 1;

            // 1) الصندوق الخارجي المعزول المقاوم للحريق (Double-Skin Acoustic / Fire-Rated Cabinet)
            AddThickRect(ents, -hl, -hw, hl, hw, wallT, isPreview, col);
            AddRect(ents, -hl + ins, -hw + ins, hl - ins, hw - ins, isPreview, 8);

            // 4 قواعد عزل اهتزاز زنبركية في الأركان (Spring Vibration Isolator Pads)
            double pad = Math.Min(90.0, eqWid * 0.085);
            double[] signs = { -1.0, 1.0 };
            foreach (double sx in signs)
            {
                foreach (double sy in signs)
                {
                    double px = sx * (hl - pad * 0.72);
                    double py = sy * (hw + pad * 0.46);
                    AddRect(ents, px - pad * 0.55, py - pad * 0.40, px + pad * 0.55, py + pad * 0.40, isPreview, col);
                    ents.Add(MakeCircle(px, py, pad * 0.22, isPreview, col));
                }
            }

            // 2) الأسطوانة الداخلية للمروحة المحورية + الصرة المركزية + 8 ريش مائلة (Axial Impeller)
            double rDrum = Math.Min(hl - ins * 2.1, hw - ins * 1.7) * 0.88;
            double rHub = rDrum * 0.30;
            ents.Add(MakeCircle(0.0, 0.0, rDrum, isPreview, col));
            ents.Add(MakeCircle(0.0, 0.0, rDrum * 0.92, isPreview, 8));
            ents.Add(MakeCircle(0.0, 0.0, rHub, isPreview, col));
            ents.Add(MakeCircle(0.0, 0.0, rHub * 0.45, isPreview, col));

            for (int k = 0; k < 8; k++)
            {
                double a = k * (2.0 * Math.PI / 8.0);
                double aTip = a + 0.22;
                ents.Add(MakeLine(rHub * Math.Cos(a), rHub * Math.Sin(a), rDrum * 0.88 * Math.Cos(aTip), rDrum * 0.88 * Math.Sin(aTip), isPreview, col));
                double a2 = a + 0.14;
                ents.Add(MakeLine(rHub * Math.Cos(a2), rHub * Math.Sin(a2), rDrum * 0.88 * Math.Cos(aTip + 0.08), rDrum * 0.88 * Math.Sin(aTip + 0.08), isPreview, 8));
            }

            // باب الصيانة الجانبي (-Y) + صندوق المفتاح العازل الخارجي (Isolator Switch Box على +Y)
            AddRect(ents, -hl * 0.36, -hw - 50.0, hl * 0.36, -hw, isPreview, col);
            ents.Add(MakeLine(-hl * 0.18, -hw - 50.0, -hl * 0.18, -hw, isPreview, 8));
            ents.Add(MakeLine(hl * 0.18, -hw - 50.0, hl * 0.18, -hw, isPreview, 8));
            AddRect(ents, hl * 0.40, hw, hl * 0.72, hw + 88.0, isPreview, col);
            ents.Add(MakeLine(hl * 0.40, hw, hl * 0.72, hw + 88.0, isPreview, 8));

            // 3) جهة السحب (+X): وصلة قماش مرنة مقاومة للحريق (Flexible Canvas Connector) تتصل بدقة بعرض الصاج ductW عند x = hl + stub
            double dhw = Math.Max(100.0, Math.Min(hw - ins, ductW * 0.5));
            double fhw = Math.Min(hw - ins, Math.Max(dhw * 1.05, dhw + 35.0));
            AddFlexibleCanvasTransition(ents, hl, hl + stub, fhw, dhw, isPreview, col);

            // 4) جهة الطرد (-X): غرفة طرد بلوفر خارجي + أسهم طرد واضحة (للخارج -X)
            double disD = stub * 0.90;
            AddRect(ents, -hl - disD, -fhw, -hl, fhw, isPreview, col);
            for (int k = 1; k <= 5; k++)
            {
                double yk = -fhw + (2.0 * fhw) * (k / 6.0);
                ents.Add(MakeLine(-hl - disD * 0.76, yk - 20.0, -hl - disD * 0.24, yk + 20.0, isPreview, 8));
            }
            AddArrow(ents, -hl - disD - 25.0, -fhw * 0.42, -hl - disD - 155.0, -fhw * 0.42, 26.0, isPreview, col);
            AddArrow(ents, -hl - disD - 25.0, fhw * 0.42, -hl - disD - 155.0, fhw * 0.42, 26.0, isPreview, col);

            return ents;
        }

        /// <summary>
        /// مروحة ضغط هواء حقيقية للسلالم والممرات (PF — Centrifugal Pressurization Fan on Steel Skid):
        /// شاسيه فولاذي بقواعد عزل اهتزاز + فلتر هواء نقي متعرج + حلزونة مروحة طرد مركزي 10 ريش + محرك كهربائي مضلّع + جراب سيور V-Belt + وصلة مرنة
        /// </summary>
        public static List<Entity> BuildRealisticPressurizationFanLocal(
            double eqLen, double eqWid, double ductW, double stubLen, bool isPreview)
        {
            var ents = new List<Entity>();
            double hl = Math.Max(550.0, eqLen * 0.5);
            double hw = Math.Max(450.0, eqWid * 0.5);
            double stub = Math.Max(100.0, stubLen);
            double rail = Math.Min(65.0, eqWid * 0.06);
            double wallT = Math.Max(10.0, Math.Min(16.0, eqWid * 0.014));
            short col = 5;

            // 1) شاسيه فولاذي ثقيل بقضبان جانبية + 4 قواعد عزل اهتزاز
            AddThickRect(ents, -hl, -hw, hl, hw, wallT, isPreview, col);
            ents.Add(MakeLine(-hl, -hw + rail, hl, -hw + rail, isPreview, 8));
            ents.Add(MakeLine(-hl, hw - rail, hl, hw - rail, isPreview, 8));

            double pad = Math.Min(85.0, eqWid * 0.078);
            double[] signs = { -1.0, 1.0 };
            foreach (double sx in signs)
            {
                foreach (double sy in signs)
                {
                    double px = sx * (hl - pad * 0.70);
                    double py = sy * (hw + pad * 0.42);
                    AddRect(ents, px - pad * 0.50, py - pad * 0.36, px + pad * 0.50, py + pad * 0.36, isPreview, col);
                    ents.Add(MakeCircle(px, py, pad * 0.20, isPreview, col));
                }
            }

            // 2) قسم سحب الهواء النقي وفلتر G4 المتعرج (-X)
            double filtX = -hl + eqLen * 0.22;
            ents.Add(MakeLine(filtX, -hw + rail, filtX, hw - rail, isPreview, col));
            int zf = 7;
            double fSpan = (hw - rail) * 1.84;
            for (int k = 0; k < zf; k++)
            {
                double y1 = -fSpan * 0.5 + fSpan * (k / (double)zf);
                double y2 = -fSpan * 0.5 + fSpan * ((k + 0.5) / (double)zf);
                double y3 = -fSpan * 0.5 + fSpan * ((k + 1.0) / (double)zf);
                ents.Add(MakeLine(-hl + 42.0, y1, filtX - 32.0, y2, isPreview, col));
                ents.Add(MakeLine(filtX - 32.0, y2, -hl + 42.0, y3, isPreview, col));
            }
            // أسهم سحب الهواء النقي للداخل (+X)
            AddArrow(ents, -hl - 145.0, -fSpan * 0.26, -hl - 20.0, -fSpan * 0.26, 24.0, isPreview, col);
            AddArrow(ents, -hl - 145.0, fSpan * 0.26, -hl - 20.0, fSpan * 0.26, 24.0, isPreview, col);

            // 3) حلزونة المروحة الطاردة المركزية (Centrifugal Scroll Housing) + عجلة 10 ريش منحنية للخلف
            double fcx = eqLen * 0.14;
            double fcy = eqWid * 0.12;
            double rSc = Math.Min(eqLen * 0.24, eqWid * 0.30);
            ents.Add(MakeCircle(fcx, fcy, rSc, isPreview, col));
            ents.Add(MakeCircle(fcx, fcy, rSc * 0.78, isPreview, 8));
            ents.Add(MakeCircle(fcx, fcy, rSc * 0.26, isPreview, col));
            for (int k = 0; k < 10; k++)
            {
                double a = k * (2.0 * Math.PI / 10.0);
                ents.Add(MakeLine(
                    fcx + rSc * 0.26 * Math.Cos(a), fcy + rSc * 0.26 * Math.Sin(a),
                    fcx + rSc * 0.76 * Math.Cos(a - 0.32), fcy + rSc * 0.76 * Math.Sin(a - 0.32), isPreview, col));
            }

            // مخرج الحلزونة المماسّي نحو فلانشة الدفع (+X)
            double dhw = Math.Max(100.0, Math.Min(hw - rail, ductW * 0.5));
            double fhw = Math.Min(hw - rail, Math.Max(dhw * 1.05, dhw + 35.0));
            ents.Add(MakeLine(fcx, fcy + rSc, hl, Math.Min(hw - rail, Math.Max(fhw, fcy + rSc * 0.85)), isPreview, col));
            ents.Add(MakeLine(fcx + rSc * 0.55, fcy - rSc * 0.83, hl, -fhw, isPreview, col));

            // 4) المحرك الكهربائي المضلّع (Finned TEFC Motor) + جراب السيور (V-Belt Drive Guard)
            double mcx = -eqLen * 0.10;
            double mcy = -eqWid * 0.27;
            double ml = eqLen * 0.24;
            double mw = eqWid * 0.20;
            AddRect(ents, mcx - ml * 0.5, mcy - mw * 0.5, mcx + ml * 0.5, mcy + mw * 0.5, isPreview, col);
            for (int k = 1; k <= 5; k++)
            {
                double rx = mcx - ml * 0.42 + (ml * 0.84) * (k / 6.0);
                ents.Add(MakeLine(rx, mcy - mw * 0.48, rx, mcy + mw * 0.48, isPreview, 8));
            }
            // البكرات وجراب السيور النظيف بين عمود المحرك وعمود المروحة
            double p1x = mcx + ml * 0.56, p1y = mcy;
            double p2x = fcx, p2y = fcy;
            double rPul1 = mw * 0.24, rPul2 = rSc * 0.16;
            ents.Add(MakeCircle(p1x, p1y, rPul1, isPreview, col));
            ents.Add(MakeCircle(p2x, p2y, rPul2, isPreview, col));
            double bdx = p2x - p1x, bdy = p2y - p1y;
            double blen = Math.Max(1.0, Math.Sqrt(bdx * bdx + bdy * bdy));
            double bnx = -bdy / blen, bny = bdx / blen;
            ents.Add(MakeLine(p1x + bnx * rPul1, p1y + bny * rPul1, p2x + bnx * rPul2, p2y + bny * rPul2, isPreview, col));
            ents.Add(MakeLine(p1x - bnx * rPul1, p1y - bny * rPul1, p2x - bnx * rPul2, p2y - bny * rPul2, isPreview, col));

            // 5) وصلة القماش المرنة (Flexible Canvas Connector) على الدفع (+X) مطابقة لعرض الصاج ductW عند x = hl + stub
            AddFlexibleCanvasTransition(ents, hl, hl + stub, fhw, dhw, isPreview, col);

            return ents;
        }

        /// <summary>
        /// وحدة معالجة هواء نقي حقيقية (FAHU / AHU — Modular Double-Skin Air Handling Unit):
        /// لوفر ودامبر سحب ← فلتر مزدوج متعرج ← كويل تبريد بمواسير CHW ← مروحة دفع ومحرك ← وصلة مرنة مطابقة لعرض الصاج
        /// </summary>
        public static List<Entity> BuildRealisticFahuLocal(
            double eqLen, double eqWid, double ductW, double stubLen, bool isPreview)
        {
            var ents = new List<Entity>();
            double hl = Math.Max(700.0, eqLen * 0.5);
            double hw = Math.Max(480.0, eqWid * 0.5);
            double stub = Math.Max(100.0, stubLen);
            double ins = Math.Min(55.0, eqWid * 0.045);
            double wallT = Math.Max(10.0, Math.Min(18.0, eqWid * 0.013));
            short col = 4;

            // 1) الغلاف المعزول مزدوج الجدار + فواصل القطاعات الأربعة
            AddThickRect(ents, -hl, -hw, hl, hw, wallT, isPreview, col);
            AddRect(ents, -hl + ins, -hw + ins, hl - ins, hw - ins, isPreview, 8);

            double[] xs =
            {
                -hl + ins,
                -hl + eqLen * 0.18,
                -hl + eqLen * 0.40,
                -hl + eqLen * 0.62,
                hl - ins
            };
            for (int i = 1; i < xs.Length - 1; i++)
                ents.Add(MakeLine(xs[i], -hw + ins, xs[i], hw - ins, isPreview, col));

            // أبواب الصيانة على جانب الخدمة (-Y)
            for (int i = 0; i < xs.Length - 1; i++)
            {
                double xm = (xs[i] + xs[i + 1]) * 0.5;
                double dw = (xs[i + 1] - xs[i]) * 0.55;
                AddRect(ents, xm - dw * 0.5, -hw - 28.0, xm + dw * 0.5, -hw, isPreview, col);
            }

            // قطاع 1: لوفر ودامبر هواء نقي
            for (int k = 1; k <= 5; k++)
            {
                double yk = -hw + ins + (2.0 * (hw - ins)) * (k / 6.0);
                ents.Add(MakeLine(xs[0] + 24.0, yk - 20.0, xs[1] - 24.0, yk + 20.0, isPreview, col));
            }
            AddArrow(ents, -hl - 150.0, -hw * 0.35, -hl - 20.0, -hw * 0.35, 24.0, isPreview, col);
            AddArrow(ents, -hl - 150.0, hw * 0.35, -hl - 20.0, hw * 0.35, 24.0, isPreview, col);

            // قطاع 2: فلاتر كيسية/متعرجة (Bag & Pre-Filter Bank)
            int zf = 6;
            double fSpan = 2.0 * (hw - ins - 30.0);
            for (int k = 0; k < zf; k++)
            {
                double y1 = -fSpan * 0.5 + fSpan * (k / (double)zf);
                double y2 = -fSpan * 0.5 + fSpan * ((k + 0.5) / (double)zf);
                double y3 = -fSpan * 0.5 + fSpan * ((k + 1.0) / (double)zf);
                ents.Add(MakeLine(xs[1] + 32.0, y1, xs[2] - 32.0, y2, isPreview, col));
                ents.Add(MakeLine(xs[2] - 32.0, y2, xs[1] + 32.0, y3, isPreview, col));
            }

            // قطاع 3: كويل التبريد المضلّع + مواسير CHW Supply/Return على +Y
            double cx0 = xs[2] + 42.0, cx1 = xs[3] - 42.0;
            double cy0 = -hw + ins + 34.0, cy1 = hw - ins - 34.0;
            AddRect(ents, cx0, cy0, cx1, cy1, isPreview, col);
            for (int k = 1; k <= 5; k++)
            {
                double fx = cx0 + (cx1 - cx0) * (k / 6.0);
                ents.Add(MakeLine(fx, cy0, fx, cy1, isPreview, 8));
            }
            ents.Add(MakeLine(cx0, cy0, cx1, cy1, isPreview, col));
            double cmx = (cx0 + cx1) * 0.5;
            ents.Add(MakeLine(cmx - 55.0, hw, cmx - 55.0, hw + 45.0, isPreview, col));
            ents.Add(MakeCircle(cmx - 55.0, hw + 65.0, 20.0, isPreview, col));
            ents.Add(MakeLine(cmx + 55.0, hw, cmx + 55.0, hw + 45.0, isPreview, col));
            ents.Add(MakeCircle(cmx + 55.0, hw + 65.0, 20.0, isPreview, col));

            // قطاع 4: مروحة الدفع المركزية + المحرك
            double fcx = (xs[3] + xs[4]) * 0.5 + 30.0;
            double fcy = hw * 0.14;
            double rf = Math.Min((xs[4] - xs[3]) * 0.35, (hw - ins) * 0.52);
            ents.Add(MakeCircle(fcx, fcy, rf, isPreview, col));
            ents.Add(MakeCircle(fcx, fcy, rf * 0.30, isPreview, col));
            for (int k = 0; k < 8; k++)
            {
                double a = k * (2.0 * Math.PI / 8.0);
                ents.Add(MakeLine(
                    fcx + rf * 0.30 * Math.Cos(a), fcy + rf * 0.30 * Math.Sin(a),
                    fcx + rf * 0.88 * Math.Cos(a - 0.25), fcy + rf * 0.88 * Math.Sin(a - 0.25), isPreview, col));
            }
            AddRect(ents, fcx - rf * 0.78, -hw + ins + 42.0, fcx + rf * 0.35, -hw + ins + 220.0, isPreview, col);

            // وصلة القماش المرنة عند الدفع (+X) مطابقة لعرض الصاج ductW عند x = hl + stub
            double dhw = Math.Max(100.0, Math.Min(hw - ins, ductW * 0.5));
            double fhw = Math.Min(hw - ins, Math.Max(dhw * 1.05, dhw + 35.0));
            AddFlexibleCanvasTransition(ents, hl, hl + stub, fhw, dhw, isPreview, col);

            return ents;
        }

        private static void AddFlexibleCanvasTransition(
            List<Entity> ents, double xStart, double xEnd, double halfWStart, double halfWEnd, bool isPreview, short col)
        {
            double dx = xEnd - xStart;
            ents.Add(MakeLine(xStart, -halfWStart, xEnd, -halfWEnd, isPreview, col));
            ents.Add(MakeLine(xStart, halfWStart, xEnd, halfWEnd, isPreview, col));
            ents.Add(MakeThickLine(xEnd, -halfWEnd, xEnd, halfWEnd, 10.0, isPreview, col));

            int pleats = 5;
            double xA = xStart + dx * 0.26;
            double xB = xStart + dx * 0.74;
            double hwMid = (halfWStart + halfWEnd) * 0.48;
            for (int k = 0; k < pleats; k++)
            {
                double y1 = -hwMid + (2.0 * hwMid) * (k / (double)pleats);
                double y2 = -hwMid + (2.0 * hwMid) * ((k + 0.5) / (double)pleats);
                double y3 = -hwMid + (2.0 * hwMid) * ((k + 1.0) / (double)pleats);
                ents.Add(MakeLine(xA, y1, xB, y2, isPreview, 8));
                ents.Add(MakeLine(xB, y2, xA, y3, isPreview, 8));
            }
        }

        private static void AddArrow(List<Entity> ents, double x1, double y1, double x2, double y2, double headLen, bool isPreview, short col)
        {
            ents.Add(MakeLine(x1, y1, x2, y2, isPreview, col));
            double dx = x2 - x1, dy = y2 - y1;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-3) return;
            double ux = dx / len, uy = dy / len;
            double vx = -uy, vy = ux;
            double hw = headLen * 0.42;
            ents.Add(MakeLine(x2, y2, x2 - ux * headLen + vx * hw, y2 - uy * headLen + vy * hw, isPreview, col));
            ents.Add(MakeLine(x2, y2, x2 - ux * headLen - vx * hw, y2 - uy * headLen - vy * hw, isPreview, col));
        }

        private static void AddRect(List<Entity> ents, double x1, double y1, double x2, double y2, bool isPreview, short col)
        {
            ents.Add(MakeLine(x1, y1, x2, y1, isPreview, col));
            ents.Add(MakeLine(x2, y1, x2, y2, isPreview, col));
            ents.Add(MakeLine(x2, y2, x1, y2, isPreview, col));
            ents.Add(MakeLine(x1, y2, x1, y1, isPreview, col));
        }

        private static void AddThickRect(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short col)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0.0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0.0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0.0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0.0, thick, thick);
            pl.Closed = true;
            ApplyStyle(pl, isPreview, col);
            ents.Add(pl);
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short col)
        {
            var ln = new Line(new Point3d(x1, y1, 0.0), new Point3d(x2, y2, 0.0));
            ApplyStyle(ln, isPreview, col);
            return ln;
        }

        private static DbPolyline MakeThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short col)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0.0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0.0, thick, thick);
            ApplyStyle(pl, isPreview, col);
            return pl;
        }

        private static Circle MakeCircle(double cx, double cy, double r, bool isPreview, short col)
        {
            var c = new Circle(new Point3d(cx, cy, 0.0), Vector3d.ZAxis, r);
            ApplyStyle(c, isPreview, col);
            return c;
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

}
