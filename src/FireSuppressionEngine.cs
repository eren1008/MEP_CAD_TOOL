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
    public enum FireValveType
    {
        OSY,    // OS&Y Gate Valve with Tamper Switch
        BFV_TS, // Butterfly Valve with Tamper Switch
        ACV,    // Alarm Check Valve
        NRV,    // Non-Return / Check Valve
        PRV,    // Pressure Reducing Valve
        TDV,    // Inspector's Test & Drain Valve
        FS,     // Water Flow Switch
        PG      // Pressure Gauge
    }

    public enum GasSystemType
    {
        CO2,     // CO2 Total Flooding / Local Application
        FM200,   // FM-200 (HFC-227ea) Clean Agent
        NOVEC,   // Novec 1230 (FK-5-1-12) Clean Agent
        FOAM,    // Foam Bladder Tank System
        KITCHEN  // Wet Chemical Kitchen Hood System
    }

    public enum GasPanelType
    {
        GRCP, // Gas Release Control Panel
        MRS,  // Manual Release Station
        ABT,  // Abort Switch
        HS    // Evacuation Horn / Strobe
    }

    public static class FireSuppressionBuilder
    {
        public const string GasEquipLayer = "P-FIRE-GAS-EQ";

        public static void EnsureLayersExist(Database db)
        {
            PipeAccessoriesBuilder.EnsureLayersExist(db);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(GasEquipLayer))
                {
                    lt.UpgradeOpen();
                    var ltr = new LayerTableRecord
                    {
                        Name = GasEquipLayer,
                        Color = Color.FromColorIndex(ColorMethod.ByAci, 210)
                    };
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
                tr.Commit();
            }
        }

        // =====================================================================
        // 1. محابس الحريق المتخصصة (على محور الماسورة X)
        // =====================================================================
        public static List<Entity> BuildFireValveLocal(FireValveType type, double od, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 1; // أحمر
            double hL = Math.Max(od * 0.95, 90.0);
            double hW = Math.Max(od * 0.72, 60.0);

            switch (type)
            {
                case FireValveType.OSY:
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeLine(0, 0, 0, hW + 90.0, isPreview, color));
                    ents.Add(MakeThickLine(-50, hW + 90.0, 50, hW + 90.0, 14.0, isPreview, color));
                    // مربع Tamper Switch
                    AddRect(ents, 15, hW + 20, 65, hW + 65, 0.0, isPreview, color);
                    break;

                case FireValveType.BFV_TS:
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeCircle(0, 0, hW * 0.42, isPreview, color));
                    ents.Add(MakeLine(0, hW * 0.42, 0, hW + 85.0, isPreview, color));
                    AddRect(ents, -30, hW + 45, 30, hW + 85, 0.0, isPreview, color);
                    break;

                case FireValveType.ACV:
                    // Alarm Check Valve: صندوق + سهم + جرس الإنذار (Water Motor Gong)
                    AddRect(ents, -hL, -hW, hL, hW, 12.0, isPreview, color);
                    ents.Add(MakeThickLine(-hL, hW, hL, -hW, 14.0, isPreview, color));
                    ents.Add(MakeLine(0, hW, 0, hW + 75.0, isPreview, color));
                    ents.Add(MakeCircle(0, hW + 105.0, 32.0, isPreview, color));
                    break;

                case FireValveType.NRV:
                    ents.Add(MakeThickLine(-hL, -hW, -hL, hW, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(hL, -hW, hL, hW, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(-hL, hW, hL, -hW, 14.0, isPreview, color));
                    ents.Add(MakeCircle(hL, -hW, 15.0, isPreview, color));
                    AddArrow(ents, -hL * 0.65, hW + 45, hL * 0.65, hW + 45, 34.0, isPreview, color);
                    break;

                case FireValveType.PRV:
                    AddBowtie(ents, hL, hW, isPreview, color);
                    ents.Add(MakeLine(0, 0, 0, hW + 50, isPreview, color));
                    ents.Add(MakeLine(-48, hW + 50, 48, hW + 50, isPreview, color));
                    var dome = new Arc(new Point3d(0, hW + 50, 0), 48.0, 0.0, Math.PI);
                    ApplyStyle(dome, isPreview, color);
                    ents.Add(dome);
                    break;

                case FireValveType.TDV:
                    // Inspector's Test & Drain Valve
                    AddBowtie(ents, hL * 0.85, hW * 0.85, isPreview, color);
                    ents.Add(MakeLine(0, 0, 0, -(hW + 85), isPreview, color));
                    AddArrow(ents, 0, -(hW + 30), 0, -(hW + 115), 30.0, isPreview, color);
                    break;

                case FireValveType.FS:
                    // Water Flow Switch (ريشة داخل الماسورة + صندوق علوي)
                    ents.Add(MakeLine(0, -hW * 0.65, 0, hW + 40, isPreview, color));
                    AddRect(ents, -45, hW + 40, 45, hW + 110, 10.0, isPreview, color);
                    ents.Add(MakeLine(-45, hW + 40, 45, hW + 110, isPreview, color));
                    break;

                case FireValveType.PG:
                    // Pressure Gauge
                    ents.Add(MakeLine(0, 0, 0, hW + 55, isPreview, color));
                    ents.Add(MakeCircle(0, hW + 95, 42.0, isPreview, color));
                    AddArrow(ents, 0, hW + 95, 25, hW + 120, 16.0, isPreview, color);
                    break;
            }

            return ents;
        }

        // =====================================================================
        // 2. أسطوانات أنظمة الغاز والأنظمة الخاصة (CO2 / FM-200 / Novec / Foam / Kitchen)
        // =====================================================================
        public static List<Entity> BuildGasCylinderLocal(GasSystemType type, int cylCount, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 210;

            if (type == GasSystemType.FOAM)
            {
                // Foam Bladder Tank (2000x1000 mm)
                AddRect(ents, -1000, -500, 1000, 500, 16.0, isPreview, color);
                ents.Add(MakeCircle(-500, 0, 320, isPreview, color));
                ents.Add(MakeCircle(500, 0, 320, isPreview, color));
                ents.Add(MakeLine(-500, 320, 500, 320, isPreview, color));
                ents.Add(MakeLine(-500, -320, 500, -320, isPreview, color));
                AddArrow(ents, 1000, 0, 1300, 0, 60.0, isPreview, color);
                return ents;
            }

            if (type == GasSystemType.KITCHEN)
            {
                // Wet Chemical Kitchen Hood Cylinder Cabinet (600x400 mm)
                AddRect(ents, -300, -200, 300, 200, 12.0, isPreview, color);
                ents.Add(MakeCircle(-110, 0, 95, isPreview, color));
                ents.Add(MakeCircle(110, 0, 95, isPreview, color));
                ents.Add(MakeLine(-110, 95, 110, 95, isPreview, color));
                return ents;
            }

            // CO2 / FM-200 / Novec 1230 Cylinder Bank (مصفوفة أسطوانات + Manifold)
            int count = Math.Max(1, Math.Min(12, cylCount));
            double cylR = (type == GasSystemType.CO2) ? 135.0 : 185.0;
            double pitch = cylR * 2.35;
            double totalW = (count - 1) * pitch + (cylR * 2.6);
            double halfW = totalW / 2.0;
            double halfH = cylR * 1.45;

            // إطار حامل الأسطوانات (Cylinder Rack)
            AddRect(ents, -halfW, -halfH, halfW, halfH, 12.0, isPreview, color);

            // خط التجميع العلوي (Discharge Manifold)
            double manY = halfH + 95.0;
            ents.Add(MakeThickLine(-halfW, manY, halfW + 150.0, manY, 14.0, isPreview, color));
            AddArrow(ents, halfW + 150.0, manY, halfW + 340.0, manY, 45.0, isPreview, color);

            double startX = -((count - 1) * pitch) / 2.0;
            for (int i = 0; i < count; i++)
            {
                double cx = startX + (i * pitch);
                ents.Add(MakeCircle(cx, 0, cylR, isPreview, color));
                ents.Add(MakeCircle(cx, 0, cylR * 0.35, isPreview, color));
                ents.Add(MakeLine(cx, cylR, cx, manY, isPreview, color));
            }

            return ents;
        }

        // =====================================================================
        // 3. فوهات تفريغ الغاز (CO2 / FM-200 / Novec / Foam Nozzles)
        // =====================================================================
        public static List<Entity> BuildGasNozzleLocal(GasSystemType type, bool is360, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 210;
            double r = 90.0;

            ents.Add(MakeCircle(0, 0, r, isPreview, color));
            ents.Add(MakeCircle(0, 0, r * 0.4, isPreview, color));

            if (is360)
            {
                // 360° Discharge Nozzle (4 أسهم تفريغ في كل الاتجاهات)
                AddArrow(ents, r, 0, r + 120, 0, 32, isPreview, color);
                AddArrow(ents, -r, 0, -(r + 120), 0, 32, isPreview, color);
                AddArrow(ents, 0, r, 0, r + 120, 32, isPreview, color);
                AddArrow(ents, 0, -r, 0, -(r + 120), 32, isPreview, color);
            }
            else
            {
                // 180° Sidewall Nozzle (3 أسهم تفريغ للأمام +X)
                ents.Add(MakeThickLine(-r, -r, -r, r, 14.0, isPreview, color));
                AddArrow(ents, r, 0, r + 140, 0, 32, isPreview, color);
                AddArrow(ents, r * 0.7, r * 0.7, r + 110, r + 90, 28, isPreview, color);
                AddArrow(ents, r * 0.7, -r * 0.7, r + 110, -(r + 90), 28, isPreview, color);
            }

            return ents;
        }

        // =====================================================================
        // 4. لوحات ومستلزمات نظام إطفاء الغاز (GRCP / MRS / Abort / Horn-Strobe)
        // =====================================================================
        public static List<Entity> BuildGasPanelLocal(GasPanelType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short color = 210;

            switch (type)
            {
                case GasPanelType.GRCP:
                    // Gas Release Control Panel (600x260 mm)
                    AddRect(ents, -300, -130, 300, 130, 14.0, isPreview, color);
                    ents.Add(MakeLine(-300, 0, 300, 0, isPreview, color));
                    ents.Add(MakeCircle(-150, 65, 35, isPreview, color));
                    ents.Add(MakeCircle(0, 65, 35, isPreview, color));
                    ents.Add(MakeCircle(150, 65, 35, isPreview, color));
                    break;

                case GasPanelType.MRS:
                    // Manual Release Station (مربع + معين داخلي)
                    AddRect(ents, -120, -120, 120, 120, 12.0, isPreview, color);
                    ents.Add(MakeLine(0, -100, 100, 0, isPreview, color));
                    ents.Add(MakeLine(100, 0, 0, 100, isPreview, color));
                    ents.Add(MakeLine(0, 100, -100, 0, isPreview, color));
                    ents.Add(MakeLine(-100, 0, 0, -100, isPreview, color));
                    break;

                case GasPanelType.ABT:
                    // Abort Switch (مربع + دائرة + X)
                    AddRect(ents, -120, -120, 120, 120, 12.0, isPreview, color);
                    ents.Add(MakeCircle(0, 0, 75, isPreview, color));
                    ents.Add(MakeThickLine(-50, -50, 50, 50, 10.0, isPreview, color));
                    ents.Add(MakeThickLine(-50, 50, 50, -50, 10.0, isPreview, color));
                    break;

                case GasPanelType.HS:
                    // Evacuation Horn / Strobe
                    AddRect(ents, -110, -110, 110, 110, 10.0, isPreview, color);
                    ents.Add(MakeCircle(0, 0, 65, isPreview, color));
                    ents.Add(MakeLine(-160, -160, 160, 160, isPreview, color));
                    ents.Add(MakeLine(-160, 160, 160, -160, isPreview, color));
                    break;
            }

            return ents;
        }

        private static void AddBowtie(List<Entity> ents, double hL, double hW, bool isPreview, short color)
        {
            ents.Add(MakeThickLine(-hL, -hW, -hL, hW, 10.0, isPreview, color));
            ents.Add(MakeThickLine(hL, -hW, hL, hW, 10.0, isPreview, color));
            ents.Add(MakeLine(-hL, -hW, hL, hW, isPreview, color));
            ents.Add(MakeLine(-hL, hW, hL, -hW, isPreview, color));
        }

        private static void AddRect(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            if (thick > 0.0)
            {
                var pl = new DbPolyline(4);
                pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
                pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
                pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
                pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
                pl.Closed = true;
                ApplyStyle(pl, isPreview, color);
                ents.Add(pl);
            }
            else
            {
                ents.Add(MakeLine(x1, y1, x2, y1, isPreview, color));
                ents.Add(MakeLine(x2, y1, x2, y2, isPreview, color));
                ents.Add(MakeLine(x2, y2, x1, y2, isPreview, color));
                ents.Add(MakeLine(x1, y2, x1, y1, isPreview, color));
            }
        }

        private static void AddArrow(List<Entity> ents, double x1, double y1, double x2, double y2, double headSize, bool isPreview, short color)
        {
            ents.Add(MakeLine(x1, y1, x2, y2, isPreview, color));
            Vector3d dir = new Vector3d(x2 - x1, y2 - y1, 0).GetNormal();
            Vector3d perp = new Vector3d(-dir.Y, dir.X, 0);
            Point3d tip = new Point3d(x2, y2, 0);
            Point3d b = tip - (dir * headSize);
            Point3d l = b + (perp * (headSize * 0.45));
            Point3d r = b - (perp * (headSize * 0.45));
            ents.Add(MakeLine(tip.X, tip.Y, l.X, l.Y, isPreview, color));
            ents.Add(MakeLine(tip.X, tip.Y, r.X, r.Y, isPreview, color));
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            ApplyStyle(l, isPreview, color);
            return l;
        }

        private static DbPolyline MakeThickLine(double x1, double y1, double x2, double y2, double thick, bool isPreview, short color)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0, thick, thick);
            ApplyStyle(pl, isPreview, color);
            return pl;
        }

        private static Circle MakeCircle(double cx, double cy, double r, bool isPreview, short color)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r);
            ApplyStyle(c, isPreview, color);
            return c;
        }

        private static void ApplyStyle(Entity ent, bool isPreview, short color)
        {
            if (isPreview)
            {
                ent.ColorIndex = color;
            }
            else
            {
                ent.Layer = "0";
                ent.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
            }
        }
    }

    public class FireValvePlacementJig : DrawJig
    {
        private readonly MainPipeMetadata _main;
        private readonly Vector3d _pipeDir;
        private readonly Vector3d _pipePerp;
        private readonly double _pipeLen;
        private readonly double _baseAngle;
        private readonly FireValveType _type;
        private readonly bool _manualFlip;

        private Point3d _insertPt;
        private bool _isFlipped;

        public Point3d InsertPoint => _insertPt;
        public bool IsFlipped => _isFlipped;
        public double RotationAngle => _isFlipped ? _baseAngle + Math.PI : _baseAngle;

        public FireValvePlacementJig(MainPipeMetadata main, Point3d initPt, FireValveType type, bool manualFlip)
        {
            _main = main;
            Vector3d vec = main.AxisEnd - main.AxisStart;
            _pipeLen = vec.Length;
            _pipeDir = vec.GetNormal();
            _pipePerp = DuctGeometryBuilder.Perp2D(_pipeDir);
            _baseAngle = Math.Atan2(_pipeDir.Y, _pipeDir.X);

            _type = type;
            _manualFlip = manualFlip;
            _insertPt = ClampToAxis(initPt);
            _isFlipped = manualFlip;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            string sizeStr = PipeCatalog.FormatSizeText(_main.Material, _main.NominalSize);
            var opts = new JigPromptPointOptions($"\nSlide along fire pipe to place {_type} ({sizeStr}) or ");
            opts.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;

            opts.Keywords.Add("Type");
            opts.Keywords.Add("Flip");

            PromptPointResult ppr = prompts.AcquirePoint(opts);
            if (ppr.Status == PromptStatus.Keyword) return SamplerStatus.OK;
            if (ppr.Status == PromptStatus.Cancel || ppr.Status == PromptStatus.None) return SamplerStatus.Cancel;

            Point3d mousePt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
            Point3d newInsert = ClampToAxis(mousePt);

            double sideDot = (mousePt - newInsert).DotProduct(_pipePerp);
            bool mouseFlip = Math.Abs(sideDot) > 15.0 ? (sideDot < 0.0) : _isFlipped;
            bool finalFlip = _manualFlip ? !mouseFlip : mouseFlip;

            if (newInsert.DistanceTo(_insertPt) < 1e-3 && finalFlip == _isFlipped)
                return SamplerStatus.NoChange;

            _insertPt = newInsert;
            _isFlipped = finalFlip;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            List<Entity> ents = FireSuppressionBuilder.BuildFireValveLocal(_type, _main.OuterDiameter, isPreview: true);
            Matrix3d xform =
                Matrix3d.Displacement(_insertPt.GetAsVector()) *
                Matrix3d.Rotation(RotationAngle, Vector3d.ZAxis, Point3d.Origin);

            try
            {
                foreach (Entity e in ents)
                {
                    e.TransformBy(xform);
                    draw.Geometry.Draw(e);
                }
            }
            finally
            {
                foreach (Entity e in ents) e.Dispose();
            }

            return true;
        }

        private Point3d ClampToAxis(Point3d rawPt)
        {
            if (_pipeLen < 1.0) return _main.AxisStart;
            double proj = (rawPt - _main.AxisStart).DotProduct(_pipeDir);
            double margin = _pipeLen > 180.0 ? 80.0 : (_pipeLen * 0.5);
            double clamped = Math.Max(margin, Math.Min(_pipeLen - margin, proj));
            return _main.AxisStart + (_pipeDir * clamped);
        }
    }

    /// <summary>
    /// أوامر محابس الحريق والـ ZCV ومضخة الحريق وأنظمة الغاز (CO2 / FM-200 / Novec / Foam / Kitchen)
    /// </summary>
    public class FireSuppressionCommands
    {
        private static FireValveType _fvType = FireValveType.OSY;
        private static double _zcvDn = 100.0;
        private static double _zcvRot = 0.0;
        private static int _zcvCounter = 1;

        private static double _pumpGpm = 750.0;
        private static double _pumpBar = 8.0;
        private static double _pumpRot = 0.0;
        private static int _pumpCounter = 1;

        private static GasSystemType _gasType = GasSystemType.CO2;
        private static int _gasCylCount = 4;
        private static double _gasCylKg = 45.0;
        private static double _gasRot = 0.0;
        private static int _gasBankCounter = 1;

        private static bool _noz360 = true;
        private static double _nozRot = 0.0;
        private static GasPanelType _panelType = GasPanelType.GRCP;
        private static double _panelRot = 0.0;
        private static int _panelCounter = 1;

        // 1. محابس الحريق المتخصصة فوق المواسير
        [CommandMethod("INSERT_FIRE_VALVE")]
        public void InsertFireValve()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                var peo = new PromptEntityOptions($"\nSelect fire pipe to insert {_fvType} (or Esc to exit): ");
                peo.SetRejectMessage("\nPlease select a pipe drawn by the MEP Piping / Fire tool.");
                peo.AddAllowedClass(typeof(Line), exactMatch: true);

                PromptEntityResult per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) break;

                MainPipeMetadata mainMeta;
                Point3d initAxisPt;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    if (!PipeXDataHelper.TryReadPipeData(tr, db, per.ObjectId, out mainMeta))
                    {
                        ed.WriteMessage("\nSelected line has no Pipe metadata (XData).");
                        continue;
                    }
                    Line cLine = (Line)tr.GetObject(mainMeta.CenterLineId, OpenMode.ForRead);
                    Point3d raw = new Point3d(per.PickedPoint.X, per.PickedPoint.Y, 0.0);
                    initAxisPt = cLine.GetClosestPointTo(raw, extend: false);
                    tr.Commit();
                }

                bool manualFlip = false;

                while (true)
                {
                    var jig = new FireValvePlacementJig(mainMeta, initAxisPt, _fvType, manualFlip);
                    PromptResult res = ed.Drag(jig);

                    if (res.Status == PromptStatus.Keyword)
                    {
                        if (res.StringResult == "Type")
                        {
                            _fvType = (FireValveType)(((int)_fvType + 1) % 8);
                            ed.WriteMessage($"\nSwitched fire valve type to: {_fvType}");
                        }
                        else if (res.StringResult == "Flip")
                        {
                            manualFlip = !manualFlip;
                        }
                        continue;
                    }

                    if (res.Status == PromptStatus.OK)
                    {
                        CommitFireValve(db, mainMeta, _fvType, jig.InsertPoint, jig.RotationAngle, jig.IsFlipped);
                    }
                    break;
                }
            }
        }

        private void CommitFireValve(
            Database db, MainPipeMetadata main, FireValveType type, Point3d insertPt, double rot, bool isFlipped)
        {
            string blkName = $"MEP_FV_{type}_{main.OuterDiameter:0}";
            string sizeLabel = PipeCatalog.FormatSizeText(main.Material, main.NominalSize);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(
                    tr, db, blkName,
                    () => FireSuppressionBuilder.BuildFireValveLocal(type, main.OuterDiameter, isPreview: false));

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rot,
                    Layer = PipeAccessoriesBuilder.FireEqLayer
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                PipeAccessoryXDataHelper.Attach(
                    tr, db, blkRef, "FIRE_VALVE", type.ToString(), $"{type} {sizeLabel}", main.NominalSize, main.Elevation);

                Vector3d dir = (main.AxisEnd - main.AxisStart).GetNormal();
                Vector3d perp = DuctGeometryBuilder.Perp2D(dir);
                if (isFlipped) perp = -perp;

                double angle = Math.Atan2(dir.Y, dir.X);
                if (angle > Math.PI / 2.0 || angle <= -Math.PI / 2.0) angle += Math.PI;

                double offset = Math.Max(main.OuterDiameter * 0.75, 65.0) + 160.0;
                var tag = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = insertPt + (perp * offset),
                    Rotation = angle,
                    TextHeight = 90.0,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Contents = $"{type} {sizeLabel}"
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }

        // 2. مجموعة محبس التحكم للدور (Zone Control Valve Assembly - ZCV)
        [CommandMethod("INSERT_ZCV")]
        public void InsertZcvAssembly()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"ZCV-{_zcvCounter:00}";
                string sizeStr = PipeCatalog.FormatSizeText(PipeMaterial.SteelFire, _zcvDn);

                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.ZCV, isPreview: true),
                    $"\nPlace {tagCode} [{sizeStr} | Rot {_zcvRot:0}°] or ",
                    _zcvRot,
                    "Size", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Size")
                        _zcvDn = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter ZCV Size (DN: 65, 80, 100, 150)", _zcvDn, true);
                    else if (res.StringResult == "Rotate")
                        _zcvRot = (_zcvRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFireBlock(
                    db, "MEP_FEQ_ZCV_V2", PipeAccessoriesBuilder.FireEqLayer,
                    "ZCV", "ZCV", $"{tagCode} ({sizeStr})",
                    _zcvDn, 0.0, jig.InsertPoint, _zcvRot, 410.0,
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.ZCV, isPreview: false));
                _zcvCounter++;
            }
        }

        // 3. مضخة الحريق الكاملة (Fire Pump Skid: Electric + Diesel + Jockey)
        [CommandMethod("INSERT_FIRE_PUMP")]
        public void InsertFirePumpSet()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"FP-{_pumpCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.FPUMP, isPreview: true),
                    $"\nPlace Fire Pump Set [{tagCode} | {_pumpGpm:0} GPM @ {_pumpBar:0.0} Bar | Rot {_pumpRot:0}°] or ",
                    _pumpRot,
                    "Gpm", "Bar", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Gpm")
                        _pumpGpm = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Fire Pump Flow (GPM)", _pumpGpm, true);
                    else if (res.StringResult == "Bar")
                        _pumpBar = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Fire Pump Head (Bar)", _pumpBar, true);
                    else if (res.StringResult == "Rotate")
                        _pumpRot = (_pumpRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFireBlock(
                    db, "MEP_FEQ_FPUMP_V2", PipeAccessoriesBuilder.FireEqLayer,
                    "FIRE_PUMP", "FPUMP", $"{tagCode}\\P{_pumpGpm:0} GPM @ {_pumpBar:0.0} Bar",
                    _pumpGpm, _pumpBar, jig.InsertPoint, _pumpRot, 1560.0,
                    () => PipeAccessoriesBuilder.BuildFireEquipLocal(FireEquipType.FPUMP, isPreview: false));
                _pumpCounter++;
            }
        }

        // 4. أسطوانات أنظمة الغاز والأنظمة الخاصة (CO2 / FM-200 / Novec / Foam / Kitchen)
        [CommandMethod("INSERT_GAS_CYL")]
        public void InsertGasCylinderBank()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"{_gasType}-BANK-{_gasBankCounter:00}";
                string spec = _gasType == GasSystemType.FOAM
                    ? $"{_gasCylKg:0} L Bladder Tank"
                    : $"{_gasCylCount}×{_gasCylKg:0} kg";

                var jig = new FreeBlockPlacementJig(
                    () => FireSuppressionBuilder.BuildGasCylinderLocal(_gasType, _gasCylCount, isPreview: true),
                    $"\nPlace {tagCode} [{spec} | Rot {_gasRot:0}°] or ",
                    _gasRot,
                    "Type", "Count", "Cap", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    switch (res.StringResult)
                    {
                        case "Type":
                            _gasType = (GasSystemType)(((int)_gasType + 1) % 5);
                            if (_gasType == GasSystemType.CO2) { _gasCylCount = 4; _gasCylKg = 45.0; }
                            else if (_gasType == GasSystemType.FM200 || _gasType == GasSystemType.NOVEC) { _gasCylCount = 2; _gasCylKg = 120.0; }
                            else if (_gasType == GasSystemType.FOAM) { _gasCylCount = 1; _gasCylKg = 1000.0; }
                            else { _gasCylCount = 2; _gasCylKg = 15.0; }
                            ed.WriteMessage($"\nSwitched suppression system to: {_gasType}");
                            break;
                        case "Count":
                            _gasCylCount = (int)Math.Max(1, DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Cylinder Count", _gasCylCount, true));
                            break;
                        case "Cap":
                            _gasCylKg = DuctRoutingCommand.PromptDoubleValue(ed, "\nEnter Cylinder Capacity (kg or L)", _gasCylKg, true);
                            break;
                        case "Rotate":
                            _gasRot = (_gasRot + 90.0) % 360.0;
                            break;
                    }
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFireBlock(
                    db, $"MEP_GAS_{_gasType}_{_gasCylCount}", FireSuppressionBuilder.GasEquipLayer,
                    "GAS_CYL", _gasType.ToString(), $"{tagCode}\\P{spec}",
                    _gasCylCount, _gasCylKg, jig.InsertPoint, _gasRot, 480.0,
                    () => FireSuppressionBuilder.BuildGasCylinderLocal(_gasType, _gasCylCount, isPreview: false));
                _gasBankCounter++;
            }
        }

        // 5. فوهات تفريغ الغاز (CO2 / FM-200 / Novec / Foam Nozzles)
        [CommandMethod("INSERT_GAS_NOZZLE")]
        public void InsertGasNozzle()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                string pat = _noz360 ? "360°" : "180°";
                var jig = new FreeBlockPlacementJig(
                    () => FireSuppressionBuilder.BuildGasNozzleLocal(_gasType, _noz360, isPreview: true),
                    $"\nPlace {_gasType} Discharge Nozzle [{pat} | Rot {_nozRot:0}°] or ",
                    _nozRot,
                    "Type", "Pattern", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _gasType = (GasSystemType)(((int)_gasType + 1) % 5);
                    else if (res.StringResult == "Pattern")
                        _noz360 = !_noz360;
                    else if (res.StringResult == "Rotate")
                        _nozRot = (_nozRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFireBlock(
                    db, $"MEP_GNOZ_{_gasType}_{(_noz360 ? 360 : 180)}", FireSuppressionBuilder.GasEquipLayer,
                    "GAS_NOZZLE", _gasType.ToString(), $"{_gasType}-NOZ ({pat})",
                    _noz360 ? 360.0 : 180.0, 0.0, jig.InsertPoint, _nozRot, 240.0,
                    () => FireSuppressionBuilder.BuildGasNozzleLocal(_gasType, _noz360, isPreview: false));
            }
        }

        // 6. لوحات وأجهزة تحكم نظام الغاز (GRCP / MRS / Abort / Horn-Strobe)
        [CommandMethod("INSERT_GAS_PANEL")]
        public void InsertGasControlDevice()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            FireSuppressionBuilder.EnsureLayersExist(db);

            while (true)
            {
                string tagCode = $"{_panelType}-{_panelCounter:00}";
                var jig = new FreeBlockPlacementJig(
                    () => FireSuppressionBuilder.BuildGasPanelLocal(_panelType, isPreview: true),
                    $"\nPlace Gas Control Device [{tagCode} | Rot {_panelRot:0}°] or ",
                    _panelRot,
                    "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type")
                        _panelType = (GasPanelType)(((int)_panelType + 1) % 4);
                    else if (res.StringResult == "Rotate")
                        _panelRot = (_panelRot + 90.0) % 360.0;
                    continue;
                }

                if (res.Status != PromptStatus.OK) break;

                CommitFireBlock(
                    db, $"MEP_GPANEL_{_panelType}", FireSuppressionBuilder.GasEquipLayer,
                    "GAS_PANEL", _panelType.ToString(), tagCode,
                    0.0, 0.0, jig.InsertPoint, _panelRot, 220.0,
                    () => FireSuppressionBuilder.BuildGasPanelLocal(_panelType, isPreview: false));
                _panelCounter++;
            }
        }

        private void CommitFireBlock(
            Database db,
            string blockName,
            string layer,
            string category,
            string typeCode,
            string tagText,
            double v1,
            double v2,
            Point3d insertPt,
            double rotDeg,
            double tagOffset,
            Func<List<Entity>> buildEntities)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, blockName, buildEntities);

                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var blkRef = new BlockReference(insertPt, blkDefId)
                {
                    Rotation = rotDeg * Math.PI / 180.0,
                    Layer = layer
                };
                space.AppendEntity(blkRef);
                tr.AddNewlyCreatedDBObject(blkRef, true);

                PipeAccessoryXDataHelper.Attach(tr, db, blkRef, category, typeCode, tagText.Replace("\\P", " "), v1, v2);

                var tag = new MText
                {
                    Layer = PipeCatalog.PipeTagLayer,
                    Location = insertPt + new Vector3d(0, tagOffset, 0),
                    TextHeight = 110.0,
                    Attachment = AttachmentPoint.BottomCenter,
                    Contents = tagText
                };
                space.AppendEntity(tag);
                tr.AddNewlyCreatedDBObject(tag, true);

                tr.Commit();
            }
        }
    }
}
