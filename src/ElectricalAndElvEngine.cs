using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace HvacDuctPlugin
{
    public enum PowerSocketType
    {
        SINGLE_13A,   // Single Switched Socket 13A
        DUPLEX_13A,   // Twin / Duplex Socket 13A
        WP_SOCKET,    // Weatherproof IP65 Socket (Toilets / Kitchen / Outdoor)
        FLOOR_BOX,    // Floor Power + Data Box (Meeting Rooms)
        ISOLATOR_3P   // 3-Phase Disconnect Switch / Isolator (HVAC / Pumps)
    }

    public enum LightingFixtureType
    {
        LED_60x60,    // Recessed LED Panel 600x600mm (36W)
        DOWNLIGHT,    // Recessed LED Downlight (18W — Corridors / Toilets)
        LINEAR_BATTEN,// Surface/Suspended Linear LED (40W — Storage / Elec / Mech)
        WP_BATTEN,    // Waterproof IP65 LED Batten (Wet / Parking)
        EXIT_EM       // Maintained Emergency / Exit Luminaire
    }

    public enum CctvDeviceType
    {
        DOME_CAM,     // Indoor Fixed Dome IP Camera (PoE)
        BULLET_CAM,   // Outdoor / Corridor Bullet IP Camera (IR)
        PTZ_CAM,      // Speed Dome PTZ Camera (360° Hall / Lobby)
        NVR_RACK      // CCTV NVR & PoE Switch Cabinet
    }

    public enum DataTelDeviceType
    {
        DATA_RJ45,    // Single Data Outlet Cat6 (RJ45)
        DATA_TEL_DUAL,// Dual Data + Telephone Outlet (RJ45 + RJ11)
        TEL_RJ11,     // Dedicated Telephone Outlet (RJ11)
        WIFI_AP,      // Ceiling Wireless Access Point (Wi-Fi 6)
        IDF_RACK      // Telecom / Data IDF Patch Cabinet
    }

    public static class ElectricalElvBuilder
    {
        public const string PowerLayer = "E-POWER-SOCKETS";
        public const string LightingLayer = "E-LIGHTING";
        public const string CctvLayer = "ELV-CCTV";
        public const string DataTelLayer = "ELV-DATA-TEL";
        public const string ElvCableLayer = "ELV-CABLES";
        public const string ElvTagLayer = "ELV-TAG";

        public static void EnsureLayersExist(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                CreateLayer(tr, lt, PowerLayer, 1);      // أحمر - برايز القوى Power Sockets
                CreateLayer(tr, lt, LightingLayer, 2);   // أصفر - وحدات الإنارة Lighting
                CreateLayer(tr, lt, CctvLayer, 4);       // سماوي - كاميرات المراقبة CCTV
                CreateLayer(tr, lt, DataTelLayer, 3);    // أخضر - مخارج الداتا والتليفون Data & Tel
                CreateLayer(tr, lt, ElvCableLayer, 6);   // ماجنتا - مسارات كابلات ELV
                CreateLayer(tr, lt, ElvTagLayer, 7);     // أبيض - الكتابات
                tr.Commit();
            }
        }

        private static void CreateLayer(Transaction tr, LayerTable lt, string name, short colorIdx)
        {
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = name,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
        }

        public static List<Entity> BuildPowerSocketLocal(PowerSocketType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short col = 1; // Red

            if (type == PowerSocketType.ISOLATOR_3P)
            {
                AddRect(ents, -150, -150, 150, 150, 14.0, isPreview, col);
                ents.Add(MakeLine(-150, -150, 150, 150, isPreview, col));
                if (!isPreview)
                    ents.Add(MakeText("3P-ISO", 0, 0, 68.0, col));
                return ents;
            }

            if (type == PowerSocketType.FLOOR_BOX)
            {
                AddRect(ents, -140, -140, 140, 140, 12.0, isPreview, col);
                AddRect(ents, -100, -100, 100, 100, 6.0, isPreview, col);
                if (!isPreview)
                    ents.Add(MakeText("FB", 0, 0, 72.0, col));
                return ents;
            }

            // Standard architectural half-circle wall outlet symbol (Single / Duplex / WP)
            var arc = new Arc(Point3d.Origin, Vector3d.ZAxis, 125.0, 0.0, Math.PI);
            StyleEnt(arc, isPreview, col);
            ents.Add(arc);
            ents.Add(MakeLine(-140, 0, 140, 0, isPreview, col));
            ents.Add(MakeLine(0, 125, 0, 215, isPreview, col));

            if (type == PowerSocketType.DUPLEX_13A)
                ents.Add(MakeLine(-45, 125, -45, 215, isPreview, col));

            if (type == PowerSocketType.WP_SOCKET && !isPreview)
                ents.Add(MakeText("WP", 0, 55, 58.0, col));

            return ents;
        }

        public static List<Entity> BuildLightingLocal(LightingFixtureType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short col = 2; // Yellow

            if (type == LightingFixtureType.LED_60x60)
            {
                AddRect(ents, -300, -300, 300, 300, 14.0, isPreview, col);
                ents.Add(MakeLine(-300, -300, 300, 300, isPreview, col));
                ents.Add(MakeLine(-300, 300, 300, -300, isPreview, col));
            }
            else if (type == LightingFixtureType.DOWNLIGHT)
            {
                var c1 = new Circle(Point3d.Origin, Vector3d.ZAxis, 130.0);
                var c2 = new Circle(Point3d.Origin, Vector3d.ZAxis, 85.0);
                StyleEnt(c1, isPreview, col);
                StyleEnt(c2, isPreview, col);
                ents.Add(c1);
                ents.Add(c2);
            }
            else if (type == LightingFixtureType.LINEAR_BATTEN || type == LightingFixtureType.WP_BATTEN)
            {
                AddRect(ents, -600, -90, 600, 90, 12.0, isPreview, col);
                ents.Add(MakeLine(-600, 0, 600, 0, isPreview, col));
                if (type == LightingFixtureType.WP_BATTEN && !isPreview)
                    ents.Add(MakeText("WP", 0, 0, 65.0, col));
            }
            else
            {
                AddRect(ents, -220, -95, 220, 95, 14.0, isPreview, 3);
                if (!isPreview)
                    ents.Add(MakeText("EM", 0, 0, 82.0, 3));
            }
            return ents;
        }

        public static List<Entity> BuildCctvLocal(CctvDeviceType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short col = 4; // Cyan

            if (type == CctvDeviceType.NVR_RACK)
            {
                AddRect(ents, -240, -180, 240, 180, 16.0, isPreview, col);
                ents.Add(MakeLine(-240, 60, 240, 60, isPreview, col));
                ents.Add(MakeLine(-240, -60, 240, -60, isPreview, col));
                if (!isPreview)
                    ents.Add(MakeText("NVR", 0, 0, 78.0, col));
                return ents;
            }

            if (type == CctvDeviceType.DOME_CAM || type == CctvDeviceType.PTZ_CAM)
            {
                var c1 = new Circle(Point3d.Origin, Vector3d.ZAxis, 135.0);
                var c2 = new Circle(Point3d.Origin, Vector3d.ZAxis, 75.0);
                StyleEnt(c1, isPreview, col);
                StyleEnt(c2, isPreview, col);
                ents.Add(c1);
                ents.Add(c2);
                // Viewing cone
                ents.Add(MakeLine(110, 75, 240, 145, isPreview, col));
                ents.Add(MakeLine(110, -75, 240, -145, isPreview, col));
                if (!isPreview)
                    ents.Add(MakeText(type == CctvDeviceType.PTZ_CAM ? "PTZ" : "CAM", 0, 0, 56.0, col));
            }
            else
            {
                // Bullet Camera
                AddRect(ents, -150, -75, 110, 75, 12.0, isPreview, col);
                ents.Add(MakeLine(110, -50, 195, -85, isPreview, col));
                ents.Add(MakeLine(110, 50, 195, 85, isPreview, col));
                ents.Add(MakeLine(195, -85, 195, 85, isPreview, col));
            }
            return ents;
        }

        public static List<Entity> BuildDataTelLocal(DataTelDeviceType type, bool isPreview)
        {
            var ents = new List<Entity>();
            short col = 3; // Green

            if (type == DataTelDeviceType.IDF_RACK)
            {
                AddRect(ents, -260, -180, 260, 180, 16.0, isPreview, col);
                ents.Add(MakeLine(-260, -180, 260, 180, isPreview, col));
                if (!isPreview)
                    ents.Add(MakeText("IDF", 0, 0, 82.0, col));
                return ents;
            }

            if (type == DataTelDeviceType.WIFI_AP)
            {
                var c = new Circle(Point3d.Origin, Vector3d.ZAxis, 135.0);
                StyleEnt(c, isPreview, col);
                ents.Add(c);
                var a1 = new Arc(Point3d.Origin, Vector3d.ZAxis, 185.0, Math.PI * 0.2, Math.PI * 0.8);
                var a2 = new Arc(Point3d.Origin, Vector3d.ZAxis, 235.0, Math.PI * 0.2, Math.PI * 0.8);
                StyleEnt(a1, isPreview, col);
                StyleEnt(a2, isPreview, col);
                ents.Add(a1);
                ents.Add(a2);
                if (!isPreview)
                    ents.Add(MakeText("AP", 0, 0, 68.0, col));
                return ents;
            }

            // Standard Triangle Telecom/Data Symbol (TIA-568 / BICSI)
            var tri = new DbPolyline(3);
            tri.AddVertexAt(0, new Point2d(-125, 0), 0, 12.0, 12.0);
            tri.AddVertexAt(1, new Point2d(125, 0), 0, 12.0, 12.0);
            tri.AddVertexAt(2, new Point2d(0, 215), 0, 12.0, 12.0);
            tri.Closed = true;
            StyleEnt(tri, isPreview, col);
            ents.Add(tri);

            if (type == DataTelDeviceType.DATA_TEL_DUAL)
            {
                var tri2 = new DbPolyline(3);
                tri2.AddVertexAt(0, new Point2d(-125, 0), 0, 10.0, 10.0);
                tri2.AddVertexAt(1, new Point2d(125, 0), 0, 10.0, 10.0);
                tri2.AddVertexAt(2, new Point2d(0, -185), 0, 10.0, 10.0);
                tri2.Closed = true;
                StyleEnt(tri2, isPreview, col);
                ents.Add(tri2);
            }

            if (!isPreview)
            {
                string lbl = type == DataTelDeviceType.DATA_RJ45 ? "D" : (type == DataTelDeviceType.TEL_RJ11 ? "T" : "D/T");
                ents.Add(MakeText(lbl, 0, 72, 62.0, col));
            }
            return ents;
        }

        private static void StyleEnt(Entity e, bool isPreview, short col)
        {
            if (isPreview) e.ColorIndex = col;
            else { e.Layer = "0"; e.Color = AcadColor.FromColorIndex(ColorMethod.ByLayer, 256); }
        }

        private static void AddRect(List<Entity> ents, double x1, double y1, double x2, double y2, double thick, bool isPreview, short col)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            StyleEnt(pl, isPreview, col);
            ents.Add(pl);
        }

        private static Line MakeLine(double x1, double y1, double x2, double y2, bool isPreview, short col)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            StyleEnt(l, isPreview, col);
            return l;
        }

        private static MText MakeText(string txt, double x, double y, double h, short col) => new MText
        {
            Layer = "0",
            Location = new Point3d(x, y, 0),
            TextHeight = h,
            Attachment = AttachmentPoint.MiddleCenter,
            ColorIndex = col,
            Contents = txt
        };
    }

    public class AutoElvPowerDialog : Window
    {
        private readonly CheckBox _chkPower;
        private readonly CheckBox _chkLighting;
        private readonly CheckBox _chkCctv;
        private readonly CheckBox _chkDataTel;
        private readonly CheckBox _chkCables;
        private readonly CheckBox _chkSchedule;
        private readonly TextBox _txtSocketSpacingM;
        private readonly TextBox _txtLightSpacingM;

        public bool GenPower { get; private set; } = true;
        public bool GenLighting { get; private set; } = true;
        public bool GenCctv { get; private set; } = true;
        public bool GenDataTel { get; private set; } = true;
        public bool GenCables { get; private set; } = true;
        public bool GenSchedule { get; private set; } = true;
        public double SocketSpacingM { get; private set; } = 3.6;
        public double LightSpacingM { get; private set; } = 3.2;

        public AutoElvPowerDialog(ArchPlanScanResult scan, string sourceLabel)
        {
            Title = "Auto Power, Lighting, CCTV, Data & Tel Design from Arch Plan (SBC 401 / TIA-568)";
            Width = 610;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 32));
            Foreground = WpfBrushes.White;

            var dock = new DockPanel { LastChildFill = true };
            var btnBorder = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(16, 20, 26)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 75, 92)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10)
            };
            DockPanel.SetDock(btnBorder, Dock.Bottom);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

            var btnOk = new Button
            {
                Content = "Generate Power, Lighting, CCTV, Data & Tel Plan (توليد المخطط)",
                MinWidth = 370, Height = 38, Margin = new Thickness(0, 0, 10, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(35, 155, 115)),
                Foreground = WpfBrushes.White, FontSize = 13, FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0), IsDefault = true
            };
            btnOk.Click += (s, e) =>
            {
                GenPower = _chkPower.IsChecked == true;
                GenLighting = _chkLighting.IsChecked == true;
                GenCctv = _chkCctv.IsChecked == true;
                GenDataTel = _chkDataTel.IsChecked == true;
                GenCables = _chkCables.IsChecked == true;
                GenSchedule = _chkSchedule.IsChecked == true;
                SocketSpacingM = ParsePos(_txtSocketSpacingM.Text, 3.6);
                LightSpacingM = ParsePos(_txtLightSpacingM.Text, 3.2);
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel", Width = 85, Height = 38,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(75, 82, 94)),
                Foreground = WpfBrushes.White, BorderThickness = new Thickness(0), IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            row.Children.Add(btnOk); row.Children.Add(btnCancel);
            btnBorder.Child = row;
            dock.Children.Add(btnBorder);

            var root = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
            root.Children.Add(new TextBlock
            {
                Text = "Auto Electrical & ELV Systems (Power, Lighting, CCTV, Data & Telephone)",
                FontSize = 15.5, FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 225, 255)),
                Margin = new Thickness(0, 0, 0, 8)
            });

            string srcMode = scan.UsedPreScannedLayers ? "Edited ARCH-SCAN Layers (حدود معدّلة من المستخدم)" : sourceLabel;
            var banner = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(32, 40, 52)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(65, 120, 160)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            banner.Child = new TextBlock
            {
                Text = $"Source: {srcMode}  |  Spaces: {scan.AllSpaces.Count} (Rooms: {scan.LiveRooms.Count}, Corridors: {scan.Corridors.Count}, Stairs: {scan.Stairs.Count}, Doors: {scan.Doors.Count})",
                FontSize = 11.8, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(215, 232, 248)),
                TextWrapping = TextWrapping.Wrap
            };
            root.Children.Add(banner);

            _chkPower = MakeChk("1. Power Sockets (برايز القوى 13A Duplex / WP IP65 / 3P-Isolators) along Room Walls", true);
            _chkLighting = MakeChk("2. Lighting Fixtures (وحدات الإنارة LED 60x60 / Downlights / Waterproof)", true);
            _chkCctv = MakeChk("3. CCTV Surveillance Cameras (كاميرات مراقبة Dome / Bullet + NVR Rack)", true);
            _chkDataTel = MakeChk("4. Data & Telephone Outlets (مخارج شبكة Cat6 RJ45 + Tel RJ11 + Wi-Fi AP + IDF Rack)", true);
            _chkCables = MakeChk("5. Draw Home-Run ELV Cables (CCTV / Data / Tel) to IDF & NVR Racks", true);
            _chkSchedule = MakeChk("6. Insert Electrical & ELV Quantities Schedule (جدول حصر الكميات)", true);

            root.Children.Add(_chkPower);
            root.Children.Add(_chkLighting);
            root.Children.Add(_chkCctv);
            root.Children.Add(_chkDataTel);
            root.Children.Add(_chkCables);
            root.Children.Add(_chkSchedule);

            var grid = new Grid { Margin = new Thickness(0, 8, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

            _txtSocketSpacingM = MakeBox("3.6");
            _txtLightSpacingM = MakeBox("3.2");
            AddGridRow(grid, 0, "Wall Power Socket Spacing (m):", _txtSocketSpacingM);
            AddGridRow(grid, 1, "Lighting Grid Spacing Sx/Sy (m):", _txtLightSpacingM);
            root.Children.Add(grid);

            dock.Children.Add(root);
            Content = dock;
        }

        private static CheckBox MakeChk(string t, bool c) => new CheckBox
        {
            Content = t, IsChecked = c, Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(225, 232, 242)),
            FontSize = 12, Margin = new Thickness(0, 2.5, 0, 2.5)
        };

        private static TextBox MakeBox(string v) => new TextBox
        {
            Text = v, Height = 24, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(40, 46, 56)), Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(82, 94, 110))
        };

        private static void AddGridRow(Grid g, int r, string l, UIElement c)
        {
            var tb = new TextBlock { Text = l, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private static double ParsePos(string t, double fb) =>
            (double.TryParse(t?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0.3) ? v : fb;
    }

    public class ElectricalElvCommands
    {
        private static PowerSocketType _sockType = PowerSocketType.DUPLEX_13A;
        private static LightingFixtureType _ltgType = LightingFixtureType.LED_60x60;
        private static CctvDeviceType _cctvType = CctvDeviceType.DOME_CAM;
        private static DataTelDeviceType _dataType = DataTelDeviceType.DATA_TEL_DUAL;
        private static double _rotDeg = 0.0;

        private static int _sockCounter = 1;
        private static int _ltgCounter = 1;
        private static int _cctvCounter = 1;
        private static int _dataCounter = 1;

        [CommandMethod("INSERT_POWER_SOCKET")]
        public void InsertPowerSocket()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            PlaceInteractiveElvDevice(
                "Power Socket", ElectricalElvBuilder.PowerLayer,
                () => ElectricalElvBuilder.BuildPowerSocketLocal(_sockType, true),
                () => ElectricalElvBuilder.BuildPowerSocketLocal(_sockType, false),
                () => $"PWR_{_sockType}",
                () => { _sockType = (PowerSocketType)(((int)_sockType + 1) % 5); },
                () => $"P-{_sockCounter++:00}");
        }

        [CommandMethod("INSERT_LIGHTING")]
        public void InsertLightingFixture()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            PlaceInteractiveElvDevice(
                "Lighting Fixture", ElectricalElvBuilder.LightingLayer,
                () => ElectricalElvBuilder.BuildLightingLocal(_ltgType, true),
                () => ElectricalElvBuilder.BuildLightingLocal(_ltgType, false),
                () => $"LTG_{_ltgType}",
                () => { _ltgType = (LightingFixtureType)(((int)_ltgType + 1) % 5); },
                () => $"L-{_ltgCounter++:00}");
        }

        [CommandMethod("INSERT_CCTV")]
        public void InsertCctvCamera()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            PlaceInteractiveElvDevice(
                "CCTV Camera", ElectricalElvBuilder.CctvLayer,
                () => ElectricalElvBuilder.BuildCctvLocal(_cctvType, true),
                () => ElectricalElvBuilder.BuildCctvLocal(_cctvType, false),
                () => $"CCTV_{_cctvType}",
                () => { _cctvType = (CctvDeviceType)(((int)_cctvType + 1) % 4); },
                () => $"CAM-{_cctvCounter++:00}");
        }

        [CommandMethod("INSERT_DATA_TEL")]
        public void InsertDataTelOutlet()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            PlaceInteractiveElvDevice(
                "Data & Telephone", ElectricalElvBuilder.DataTelLayer,
                () => ElectricalElvBuilder.BuildDataTelLocal(_dataType, true),
                () => ElectricalElvBuilder.BuildDataTelLocal(_dataType, false),
                () => $"ELV_{_dataType}",
                () => { _dataType = (DataTelDeviceType)(((int)_dataType + 1) % 5); },
                () => $"DT-{_dataCounter++:00}");
        }

        private void PlaceInteractiveElvDevice(
            string title, string layer,
            Func<List<Entity>> previewBuilder, Func<List<Entity>> finalBuilder,
            Func<string> blkNameGetter, Action cycleType, Func<string> tagGetter)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;
            ElectricalElvBuilder.EnsureLayersExist(db);

            while (true)
            {
                string bName = blkNameGetter();
                var jig = new FreeBlockPlacementJig(
                    previewBuilder,
                    $"\nPlace {title} [{bName} | Rot {_rotDeg:0}°] or ",
                    _rotDeg, "Type", "Rotate");

                PromptResult res = ed.Drag(jig);
                if (res.Status == PromptStatus.Keyword)
                {
                    if (res.StringResult == "Type") cycleType();
                    else if (res.StringResult == "Rotate") _rotDeg = (_rotDeg + 90.0) % 360.0;
                    continue;
                }
                if (res.Status != PromptStatus.OK) break;

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId blkDefId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, bName, finalBuilder);
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var br = new BlockReference(jig.InsertPoint, blkDefId)
                    {
                        Rotation = _rotDeg * Math.PI / 180.0,
                        Layer = layer
                    };
                    space.AppendEntity(br); tr.AddNewlyCreatedDBObject(br, true);

                    string tag = tagGetter();
                    FireAlarmXDataHelper.Attach(tr, db, br, "ELV", title.ToUpperInvariant(), bName, 1, 0, tag, 0.0);

                    var mt = new MText
                    {
                        Layer = ElectricalElvBuilder.ElvTagLayer,
                        Location = jig.InsertPoint + new Vector3d(0, -190.0, 0),
                        TextHeight = 82.0,
                        Attachment = AttachmentPoint.TopCenter,
                        Contents = tag
                    };
                    space.AppendEntity(mt); tr.AddNewlyCreatedDBObject(mt, true);
                    tr.Commit();
                }
            }
        }

        [CommandMethod("AUTO_ELV_POWER_FROM_ARCH")]
        public void RunAutoElvAndPowerFromArch()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ElectricalElvBuilder.EnsureLayersExist(db);

            ArchPlanScanResult scan = ArchPlanDxfLoader.PromptAndScanPlan(db, ed, "Auto Power, Lighting, CCTV, Data & Tel", out string srcLabel);
            if (scan == null || scan.AllSpaces.Count == 0)
            {
                ed.WriteMessage("\n[Auto ELV/Power] No enclosed spaces found. Run SCAN_ARCH_PLAN first or check units (mm).");
                return;
            }

            var dlg = new AutoElvPowerDialog(scan, srcLabel);
            if (AcadApp.ShowModalWindow(dlg) != true) return;

            var router = new ObstacleAwareOrthogonalRouter(scan, columnClearanceMm: 160.0);
            var guard = new LabelCollisionGuard(scan, db);

            int pwrCnt = 0, ltgCnt = 0, cctvCnt = 0, dataCnt = 0, telCnt = 0, wifiCnt = 0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                ObjectId sockDupId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "PWR_DUPLEX_13A", () => ElectricalElvBuilder.BuildPowerSocketLocal(PowerSocketType.DUPLEX_13A, false));
                ObjectId sockWpId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "PWR_WP_SOCKET", () => ElectricalElvBuilder.BuildPowerSocketLocal(PowerSocketType.WP_SOCKET, false));
                ObjectId sockIsoId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "PWR_ISOLATOR_3P", () => ElectricalElvBuilder.BuildPowerSocketLocal(PowerSocketType.ISOLATOR_3P, false));
                ObjectId sockFbId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "PWR_FLOOR_BOX", () => ElectricalElvBuilder.BuildPowerSocketLocal(PowerSocketType.FLOOR_BOX, false));

                ObjectId ltg60Id = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "LTG_LED_60x60", () => ElectricalElvBuilder.BuildLightingLocal(LightingFixtureType.LED_60x60, false));
                ObjectId ltgDlId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "LTG_DOWNLIGHT", () => ElectricalElvBuilder.BuildLightingLocal(LightingFixtureType.DOWNLIGHT, false));
                ObjectId ltgWpId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "LTG_WP_BATTEN", () => ElectricalElvBuilder.BuildLightingLocal(LightingFixtureType.WP_BATTEN, false));

                ObjectId camDomeId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "CCTV_DOME_CAM", () => ElectricalElvBuilder.BuildCctvLocal(CctvDeviceType.DOME_CAM, false));
                ObjectId camBulletId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "CCTV_BULLET_CAM", () => ElectricalElvBuilder.BuildCctvLocal(CctvDeviceType.BULLET_CAM, false));
                ObjectId nvrId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "CCTV_NVR_RACK", () => ElectricalElvBuilder.BuildCctvLocal(CctvDeviceType.NVR_RACK, false));

                ObjectId dataDualId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "ELV_DATA_TEL_DUAL", () => ElectricalElvBuilder.BuildDataTelLocal(DataTelDeviceType.DATA_TEL_DUAL, false));
                ObjectId dataRj45Id = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "ELV_DATA_RJ45", () => ElectricalElvBuilder.BuildDataTelLocal(DataTelDeviceType.DATA_RJ45, false));
                ObjectId wifiId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "ELV_WIFI_AP", () => ElectricalElvBuilder.BuildDataTelLocal(DataTelDeviceType.WIFI_AP, false));
                ObjectId idfId = DuctTerminalsCommands.GetOrCreateBlock(tr, db, "ELV_IDF_RACK", () => ElectricalElvBuilder.BuildDataTelLocal(DataTelDeviceType.IDF_RACK, false));

                // تحديد موقع غرفة السيرفر / الكهرباء لوضع كبائن IDF و NVR
                var techRoom = scan.ProtectedRooms.FirstOrDefault(r => r.Kind == ArchSpaceKind.ElectricalRoom || r.Kind == ArchSpaceKind.MechanicalRoom)
                               ?? scan.AllSpaces[0];
                Point3d idfPt = new Point3d(techRoom.MinX + 420.0, techRoom.MinY + 420.0, 0.0);
                Point3d nvrPt = new Point3d(techRoom.MinX + 1050.0, techRoom.MinY + 420.0, 0.0);

                var elvCableTargets = new List<Point3d>();

                if (dlg.GenDataTel)
                {
                    var r1 = new BlockReference(idfPt, idfId) { Layer = ElectricalElvBuilder.DataTelLayer };
                    space.AppendEntity(r1); tr.AddNewlyCreatedDBObject(r1, true);
                    FireAlarmXDataHelper.Attach(tr, db, r1, "ELV", "RACK", "IDF-01", 1, 0, "IDF-RACK-01", 0.0);
                }
                if (dlg.GenCctv)
                {
                    var r2 = new BlockReference(nvrPt, nvrId) { Layer = ElectricalElvBuilder.CctvLayer };
                    space.AppendEntity(r2); tr.AddNewlyCreatedDBObject(r2, true);
                    FireAlarmXDataHelper.Attach(tr, db, r2, "ELV", "RACK", "NVR-01", 1, 0, "NVR-RACK-01", 0.0);
                }

                double sockStepMm = dlg.SocketSpacingM * 1000.0;

                foreach (var sp in scan.AllSpaces)
                {
                    if (sp.Kind == ArchSpaceKind.ElevatorShaft || sp.Kind == ArchSpaceKind.ServiceShaft)
                        continue;

                    // 1. وحدات الإنارة (Lighting Grid)
                    if (dlg.GenLighting)
                    {
                        double lStep = (sp.Kind == ArchSpaceKind.Corridor || sp.Kind == ArchSpaceKind.ToiletRestroom)
                            ? Math.Max(2.6, dlg.LightSpacingM) : dlg.LightSpacingM;
                        var lGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(sp.Polygon, lStep, lStep);
                        ObjectId lBlk = sp.Kind == ArchSpaceKind.ToiletRestroom ? ltgDlId
                                      : (sp.Kind == ArchSpaceKind.Parking || sp.Kind == ArchSpaceKind.MechanicalRoom || sp.Kind == ArchSpaceKind.FirePumpRoom ? ltgWpId : ltg60Id);

                        foreach (var lp2 in lGrid.Points)
                        {
                            Point2d safe = router.NudgePointAwayFromColumns(lp2, sp.Polygon, 320.0);
                            Point3d p3 = new Point3d(safe.X, safe.Y, 0.0);
                            var lr = new BlockReference(p3, lBlk) { Layer = ElectricalElvBuilder.LightingLayer };
                            space.AppendEntity(lr); tr.AddNewlyCreatedDBObject(lr, true);
                            ltgCnt++;
                            FireAlarmXDataHelper.Attach(tr, db, lr, "ELV", "LIGHTING", "LED", 1, ltgCnt, $"L-{ltgCnt:00}", 36.0);
                        }
                    }

                    // 2. برايز القوى على الجدران الداخلية (Power Sockets) بعيداً عن فتحات الأبواب
                    if (dlg.GenPower && sp.Kind != ArchSpaceKind.ExitStair && sp.Kind != ArchSpaceKind.Corridor)
                    {
                        bool isWetOrMech = sp.Kind == ArchSpaceKind.ToiletRestroom || sp.Kind == ArchSpaceKind.MechanicalRoom || sp.Kind == ArchSpaceKind.FirePumpRoom;
                        ObjectId sBlk = (sp.Kind == ArchSpaceKind.MechanicalRoom || sp.Kind == ArchSpaceKind.FirePumpRoom)
                            ? sockIsoId : (isWetOrMech ? sockWpId : sockDupId);

                        int pn = sp.Polygon.Count;
                        for (int i = 0; i < pn; i++)
                        {
                            Point2d a = sp.Polygon[i];
                            Point2d b = sp.Polygon[(i + 1) % pn];
                            double eLen = a.GetDistanceTo(b);
                            if (eLen < 1400.0) continue;

                            Vector2d u = (b - a) / eLen;
                            // للمضلع CCW المتجه للداخل هو (-u.Y, u.X)
                            Vector2d inN = new Vector2d(-u.Y, u.X);
                            double rot = Math.Atan2(u.Y, u.X);

                            int countOnEdge = Math.Max(1, (int)Math.Floor((eLen - 600.0) / sockStepMm));
                            if (sp.Kind == ArchSpaceKind.ToiletRestroom) countOnEdge = 1;

                            for (int k = 1; k <= countOnEdge; k++)
                            {
                                double t = (eLen * k) / (countOnEdge + 1);
                                Point2d wallPt = a + u * t + inN * 95.0;
                                Point3d p3 = new Point3d(wallPt.X, wallPt.Y, 0.0);

                                // تجنب عتبات الأبواب (>= 650مم)
                                if (scan.Doors.Any(d => d.Position.DistanceTo(p3) < 680.0)) continue;
                                if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(wallPt, sp.Polygon)) continue;

                                var sr = new BlockReference(p3, sBlk) { Layer = ElectricalElvBuilder.PowerLayer, Rotation = rot };
                                space.AppendEntity(sr); tr.AddNewlyCreatedDBObject(sr, true);
                                pwrCnt++;
                                FireAlarmXDataHelper.Attach(tr, db, sr, "ELV", "POWER", "SOCKET_13A", 1, pwrCnt, $"P-{pwrCnt:00}", 250.0);
                            }
                        }

                        // صندوق أرضي (Floor Box) في غرف الاجتماعات والقاعات الكبيرة
                        if (sp.CleanTitle.Contains("MEETING") || sp.AreaM2 >= 35.0)
                        {
                            var fbRef = new BlockReference(sp.Centroid, sockFbId) { Layer = ElectricalElvBuilder.PowerLayer };
                            space.AppendEntity(fbRef); tr.AddNewlyCreatedDBObject(fbRef, true);
                            pwrCnt++;
                        }
                    }

                    // 3. مخارج الداتا والتليفون والواي فاي (Data RJ45 + Tel RJ11 + WiFi AP)
                    if (dlg.GenDataTel && (sp.Kind == ArchSpaceKind.Office || sp.Kind == ArchSpaceKind.GenericLiveRoom ||
                                           sp.Kind == ArchSpaceKind.Healthcare || sp.Kind == ArchSpaceKind.Educational ||
                                           sp.Kind == ArchSpaceKind.Mercantile))
                    {
                        int desks = Math.Max(1, Math.Min(6, (int)Math.Floor(sp.AreaM2 / 11.0)));
                        for (int d = 0; d < desks; d++)
                        {
                            double ang = (2.0 * Math.PI * d) / desks;
                            double rOff = Math.Min(1100.0, Math.Min(sp.MaxX - sp.MinX, sp.MaxY - sp.MinY) * 0.25);
                            Point2d dp2 = new Point2d(sp.Centroid.X + Math.Cos(ang) * rOff, sp.Centroid.Y + Math.Sin(ang) * rOff);
                            if (!SprinklerPolygonCalculator.IsPointInsideOrNearBoundary(dp2, sp.Polygon))
                                dp2 = new Point2d(sp.Centroid.X, sp.Centroid.Y);

                            Point3d dp3 = new Point3d(dp2.X, dp2.Y, 0.0);
                            var dr = new BlockReference(dp3, dataDualId) { Layer = ElectricalElvBuilder.DataTelLayer };
                            space.AppendEntity(dr); tr.AddNewlyCreatedDBObject(dr, true);
                            dataCnt++;
                            telCnt++;
                            elvCableTargets.Add(dp3);
                            FireAlarmXDataHelper.Attach(tr, db, dr, "ELV", "DATA_TEL", "RJ45_RJ11", 1, dataCnt, $"D/T-{dataCnt:00}", 0.0);
                        }
                    }

                    // نقاط Wi-Fi Access Points في الممرات والقاعات والمكاتب الكبيرة
                    if (dlg.GenDataTel && (sp.Kind == ArchSpaceKind.Corridor || sp.AreaM2 >= 45.0))
                    {
                        var wGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(sp.Polygon, 16.0, 16.0);
                        foreach (var wp2 in wGrid.Points)
                        {
                            Point3d wp3 = new Point3d(wp2.X, wp2.Y + 280.0, 0.0);
                            var wr = new BlockReference(wp3, wifiId) { Layer = ElectricalElvBuilder.DataTelLayer };
                            space.AppendEntity(wr); tr.AddNewlyCreatedDBObject(wr, true);
                            wifiCnt++;
                            elvCableTargets.Add(wp3);
                            FireAlarmXDataHelper.Attach(tr, db, wr, "ELV", "WIFI", "WIFI_AP", 1, wifiCnt, $"AP-{wifiCnt:00}", 0.0);
                        }
                    }

                    // 4. كاميرات المراقبة CCTV في الطرقات واللوبي وعند مداخل السلالم والغرف الحساسة
                    if (dlg.GenCctv && (sp.Kind == ArchSpaceKind.Corridor || sp.Kind == ArchSpaceKind.ElevatorLobby ||
                                        sp.Kind == ArchSpaceKind.Parking || sp.Kind == ArchSpaceKind.ElectricalRoom))
                    {
                        var cGrid = SprinklerPolygonCalculator.ComputeGridAutoOffset(sp.Polygon, 14.0, 14.0);
                        ObjectId cBlk = sp.Kind == ArchSpaceKind.Corridor ? camBulletId : camDomeId;
                        foreach (var cp2 in cGrid.Points)
                        {
                            Point3d cp3 = new Point3d(cp2.X, cp2.Y, 0.0);
                            var cr = new BlockReference(cp3, cBlk) { Layer = ElectricalElvBuilder.CctvLayer };
                            space.AppendEntity(cr); tr.AddNewlyCreatedDBObject(cr, true);
                            cctvCnt++;
                            elvCableTargets.Add(cp3);
                            FireAlarmXDataHelper.Attach(tr, db, cr, "ELV", "CCTV", "IP_CAM", 1, cctvCnt, $"CAM-{cctvCnt:00}", 0.0);
                        }
                    }
                }

                // 5. رسم مسارات كابلات ELV (CCTV + Data/Tel) من الغرف والممرات إلى كابينة IDF
                double totalElvCableM = 0.0;
                if (dlg.GenCables && elvCableTargets.Count > 0)
                {
                    foreach (var tgt in elvCableTargets)
                    {
                        var pts = router.Route(idfPt, tgt);
                        if (pts.Count < 2) continue;
                        var cPl = new DbPolyline(pts.Count);
                        double lenMm = 0.0;
                        for (int i = 0; i < pts.Count; i++)
                        {
                            cPl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 14.0, 14.0);
                            if (i > 0) lenMm += pts[i - 1].DistanceTo(pts[i]);
                        }
                        cPl.Layer = ElectricalElvBuilder.ElvCableLayer;
                        cPl.ColorIndex = 6;
                        space.AppendEntity(cPl); tr.AddNewlyCreatedDBObject(cPl, true);
                        totalElvCableM += lenMm / 1000.0;
                    }
                }

                if (dlg.GenSchedule)
                {
                    double w1 = 3100.0, w2 = 5200.0, totalW = w1 + w2;
                    double titleH = 520.0, rowH = 380.0;
                    double x0 = scan.PlanMaxX + 700.0, yCur = scan.PlanMaxY;

                    var rows = new List<(string K, string V, short Col)>
                    {
                        ("Power Sockets (SBC 401)", $"{pwrCnt} Outlet(s) — 13A Duplex / IP65 WP / 3P-Isolators", 1),
                        ("Lighting Luminaires", $"{ltgCnt} Fixture(s) — LED 600x600 / Downlights / Waterproof", 2),
                        ("CCTV Surveillance System", $"{cctvCnt} IP Camera(s) (Dome/Bullet PoE) + NVR-01 Rack", 4),
                        ("Data, Tel & Wi-Fi Network", $"{dataCnt} Cat6 Data (RJ45) | {telCnt} Tel (RJ11) | {wifiCnt} Wi-Fi AP + IDF-01", 3),
                        ("ELV Structured Cabling", $"{totalElvCableM:0.0} m (Cat6 / Coax Home-Run to IDF/NVR)", 6)
                    };

                    var hdrBox = new DbPolyline(4);
                    hdrBox.AddVertexAt(0, new Point2d(x0, yCur - titleH), 0, 16, 16);
                    hdrBox.AddVertexAt(1, new Point2d(x0 + totalW, yCur - titleH), 0, 16, 16);
                    hdrBox.AddVertexAt(2, new Point2d(x0 + totalW, yCur), 0, 16, 16);
                    hdrBox.AddVertexAt(3, new Point2d(x0, yCur), 0, 16, 16);
                    hdrBox.Closed = true; hdrBox.Layer = ElectricalElvBuilder.ElvTagLayer; hdrBox.ColorIndex = 2;
                    space.AppendEntity(hdrBox); tr.AddNewlyCreatedDBObject(hdrBox, true);

                    var hTxt = new MText { Layer = ElectricalElvBuilder.ElvTagLayer, Location = new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), TextHeight = 145.0, Attachment = AttachmentPoint.MiddleCenter, ColorIndex = 2, Contents = "AUTO POWER, LIGHTING, CCTV, DATA & TEL SCHEDULE" };
                    space.AppendEntity(hTxt); tr.AddNewlyCreatedDBObject(hTxt, true);
                    yCur -= titleH;

                    foreach (var r in rows)
                    {
                        double yBot = yCur - rowH, yMid = yCur - rowH * 0.5;
                        var hl = new Line(new Point3d(x0, yBot, 0), new Point3d(x0 + totalW, yBot, 0)) { Layer = ElectricalElvBuilder.ElvTagLayer, ColorIndex = 8 };
                        var vl = new Line(new Point3d(x0 + w1, yCur, 0), new Point3d(x0 + w1, yBot, 0)) { Layer = ElectricalElvBuilder.ElvTagLayer, ColorIndex = 8 };
                        space.AppendEntity(hl); tr.AddNewlyCreatedDBObject(hl, true);
                        space.AppendEntity(vl); tr.AddNewlyCreatedDBObject(vl, true);

                        var t1 = new MText { Layer = ElectricalElvBuilder.ElvTagLayer, Location = new Point3d(x0 + 110, yMid, 0), TextHeight = 102, Attachment = AttachmentPoint.MiddleLeft, ColorIndex = 7, Contents = r.K };
                        var t2 = new MText { Layer = ElectricalElvBuilder.ElvTagLayer, Location = new Point3d(x0 + w1 + 110, yMid, 0), TextHeight = 102, Attachment = AttachmentPoint.MiddleLeft, ColorIndex = r.Col, Contents = r.V };
                        space.AppendEntity(t1); tr.AddNewlyCreatedDBObject(t1, true);
                        space.AppendEntity(t2); tr.AddNewlyCreatedDBObject(t2, true);
                        yCur = yBot;
                    }
                }

                tr.Commit();
            }

            ed.WriteMessage(
                $"\n[Auto Power & ELV] Complete! Power={pwrCnt}, Lighting={ltgCnt}, CCTV={cctvCnt}, Data={dataCnt}, Tel={telCnt}, Wi-Fi AP={wifiCnt}.");
        }
    }
}
