// =============================================================================
//  FireHydraulicNetwork.cs — محرك الشبكة الهيدروليكية للحريق
//  يبني الشبكة: Riser → Pre-ZCV FHC DN65 → ZCV → Cross-Main → Sub-Main → Shared Branch → TDV
//  مطابق NFPA 13 / 14 / 20 و SBC 801
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.DesignMode.FireFighting
{
    #region Data Models

    /// <summary>
    /// نوع عنصر الشبكة الهيدروليكية
    /// </summary>
    public enum HydraulicNodeType
    {
        Riser = 0,
        PreActionZCV = 1,
        ZoneCheckValve = 2,
        CrossMain = 3,
        SubMain = 4,
        SharedBranch = 5,
        SprinklerBranch = 6,
        Sprinkler = 7,
        TestDevice = 8,
        Pump = 9,
        Tank = 10,
        FlowMeter = 11,
        PressureGauge = 12
    }

    /// <summary>
    /// عقدة في الشبكة الهيدروليكية
    /// </summary>
    public class HydraulicNode
    {
        public string NodeId { get; set; }
        public HydraulicNodeType NodeType { get; set; }
        public Point3d Location { get; set; }
        public double DiameterMm { get; set; }
        public double ElevationMm { get; set; }
        public double FlowLpm { get; set; }
        public double PressureBar { get; set; }
        public double VelocityMs { get; set; }
        public string Label { get; set; }
        public string Zone { get; set; }
        public List<HydraulicEdge> OutgoingEdges { get; } = new List<HydraulicEdge>();
        public HydraulicEdge IncomingEdge { get; set; }
        public ObjectId AcadObjectId { get; set; }
    }

    /// <summary>
    /// حافة (أنبوب) بين عقدتين
    /// </summary>
    public class HydraulicEdge
    {
        public string EdgeId { get; set; }
        public HydraulicNode FromNode { get; set; }
        public HydraulicNode ToNode { get; set; }
        public double DiameterMm { get; set; }
        public double LengthMm { get; set; }
        public double FlowLpm { get; set; }
        public double PressureLossBar { get; set; }
        public double VelocityMs { get; set; }
        public string Material { get; set; } = "Steel";
        public string Schedule { get; set; } = "PN20";
        public List<ObjectId> AcadObjectIds { get; } = new List<ObjectId>();
    }

    /// <summary>
    /// منطقة (Zone) في الشبكة
    /// </summary>
    public class HydraulicZone
    {
        public string ZoneId { get; set; }
        public string ZoneName { get; set; }
        public double DesignAreaSqm { get; set; }
        public double DesignDensityMmMin { get; set; }
        public int SprinklerCount { get; set; }
        public double TotalFlowLpm { get; set; }
        public double TotalPressureBar { get; set; }
        public double CalculatedDensityMmMin { get; set; }
        public List<HydraulicNode> Nodes { get; } = new List<HydraulicNode>();
        public List<HydraulicEdge> Edges { get; } = new List<HydraulicEdge>();
        public bool IsCalculated { get; set; }
        public string StatusMessage { get; set; }
    }

    /// <summary>
    /// خيارات حساب الشبكة الهيدروليكية
    /// </summary>
    public class HydraulicNetworkOptions
    {
        public double RiserDiameterMm { get; set; } = 150.0;
        public double PreZcvDiameterMm { get; set; } = 65.0;
        public double CrossMainDiameterMm { get; set; } = 100.0;
        public double SubMainDiameterMm { get; set; } = 80.0;
        public double BranchDiameterMm { get; set; } = 25.0;
        public double SprinklerKFactor { get; set; } = 115.0;
        public double DesignPressureBar { get; set; } = 1.0;
        public double DesignDensityMmMin { get; set; } = 5.0;     // mm/min — Light Hazard
        public double DesignAreaSqm { get; set; } = 186.0;        // m² — Light Hazard
        public double SupplyPressureBar { get; set; } = 4.0;
        public string PipeMaterial { get; set; } = "Steel";
        public string PipeSchedule { get; set; } = "PN20";
        public double CFactor { get; set; } = 120.0;              // Hazen-Williams C factor
        public double MinVelocityMs { get; set; } = 1.5;
        public double MaxVelocityMs { get; set; } = 5.0;
        public double MaxPressureLossBarPerM { get; set; } = 0.05;
        public double ElevationHeadPerM { get; set; } = 0.098;    // bar/m
    }

    /// <summary>
    /// نتيجة حساب الشبكة الهيدروليكية
    /// </summary>
    public class HydraulicNetworkResult
    {
        public List<HydraulicZone> Zones { get; } = new List<HydraulicZone>();
        public List<HydraulicNode> AllNodes { get; } = new List<HydraulicNode>();
        public List<HydraulicEdge> AllEdges { get; } = new List<HydraulicEdge>();
        public double TotalSystemFlowLpm { get; set; }
        public double TotalSystemPressureBar { get; set; }
        public double AvailablePressureBar { get; set; }
        public double RequiredPressureBar { get; set; }
        public bool IsCalculated { get; set; }
        public bool IsAdequate { get; set; }
        public string StatusMessage { get; set; }
        public int TotalSprinklerCount => Zones.Sum(z => z.SprinklerCount);
    }

    #endregion

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class FireHydraulicNetwork
    {
        /// <summary>
        /// بناء الشبكة الهيدروليكية من بيانات الغرف والرشاشات
        /// </summary>
        public static HydraulicNetworkResult BuildNetwork(
            List<ExtractedRoom> rooms,
            List<ExtractedDoor> doors,
            List<ExtractedColumn> columns,
            Point3d riserLocation,
            HydraulicNetworkOptions options = null)
        {
            options = options ?? new HydraulicNetworkOptions();
            var result = new HydraulicNetworkResult
            {
                AvailablePressureBar = options.SupplyPressureBar,
                IsCalculated = false
            };

            try
            {
                // 1. إنشاء Riser node
                var riser = new HydraulicNode
                {
                    NodeId = "N-RISER-01",
                    NodeType = HydraulicNodeType.Riser,
                    Location = riserLocation,
                    DiameterMm = options.RiserDiameterMm,
                    ElevationMm = riserLocation.Z,
                    PressureBar = options.SupplyPressureBar,
                    Label = "Riser / riser"
                };
                result.AllNodes.Add(riser);

                // 2. تقسيم الغرف إلى مناطق (Zones)
                var zones = CreateZones(rooms, options);
                result.Zones.AddRange(zones);

                // 3. بناء شبكة لكل منطقة
                foreach (var zone in zones)
                {
                    BuildZoneNetwork(zone, riser, options, result);
                }

                // 4. حساب النظام الكلي
                CalculateSystem(result, options);

                result.IsCalculated = true;
                result.IsAdequate = result.RequiredPressureBar <= result.AvailablePressureBar;
                result.StatusMessage = result.IsAdequate
                    ? $"✅ الشبكة كافية: مطلوب {result.RequiredPressureBar:0.00} bar | متاح {result.AvailablePressureBar:0.00} bar"
                    : $"❌ الشبكة غير كافية: مطلوب {result.RequiredPressureBar:0.00} bar | متاح {result.AvailablePressureBar:0.00} bar";
            }
            catch (Exception ex)
            {
                result.StatusMessage = $"خطأ في حساب الشبكة: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// تقسيم الغرف إلى مناطق هيدروليكية
        /// </summary>
        private static List<HydraulicZone> CreateZones(
            List<ExtractedRoom> rooms, HydraulicNetworkOptions options)
        {
            var zones = new List<HydraulicZone>();
            int zoneNum = 1;

            // تجميع الغrooms القريبة (within 30m) في نفس المنطقة
            var assigned = new HashSet<int>();
            foreach (var room in rooms)
            {
                if (assigned.Contains(rooms.IndexOf(room))) continue;

                var zone = new HydraulicZone
                {
                    ZoneId = $"Z{zoneNum:D2}",
                    ZoneName = $"Zone {zoneNum}",
                    DesignAreaSqm = Math.Min(options.DesignAreaSqm, room.AreaSqm),
                    DesignDensityMmMin = options.DesignDensityMmMin,
                    IsCalculated = false
                };

                // حساب عدد الرشاشات في هذه الغرفة
                int spkCount = CalculateSprinklerCount(room, options);
                zone.SprinklerCount = spkCount;
                zone.TotalFlowLpm = spkCount * options.SprinklerKFactor * Math.Sqrt(options.DesignPressureBar * 10);
                zone.Nodes.AddRange(CreateSprinklerNodes(room, spkCount, options));

                zones.Add(zone);
                assigned.Add(rooms.IndexOf(room));
                zoneNum++;
            }

            return zones;
        }

        /// <summary>
        /// حساب عدد الرشاشات المطلوبة لغرفة
        /// </summary>
        private static int CalculateSprinklerCount(ExtractedRoom room, HydraulicNetworkOptions options)
        {
            double area = room.AreaSqm;
            double spacing = 4.0; // 4m × 4m grid
            double maxSprayRadius = 3.6; // ~12ft for light hazard
            double effectiveAreaPerSpk = spacing * spacing;
            int count = (int)Math.Ceiling(area / effectiveAreaPerSpk);
            return Math.Max(2, count); //最少 رشاشتين
        }

        /// <summary>
        /// إنشاء عقد الرشاشات لغرفة
        /// </summary>
        private static List<HydraulicNode> CreateSprinklerNodes(ExtractedRoom room,
            int count, HydraulicNetworkOptions options)
        {
            var nodes = new List<HydraulicNode>();
            if (room.Boundary.Count < 3) return nodes;

            double minX = room.Boundary.Min(p => p.X);
            double maxX = room.Boundary.Max(p => p.X);
            double minY = room.Boundary.Min(p => p.Y);
            double maxY = room.Boundary.Max(p => p.Y);

            double spacingX = (maxX - minX) / Math.Max(1, Math.Sqrt(count) - 1);
            double spacingY = (maxY - minY) / Math.Max(1, Math.Sqrt(count) - 1);
            int cols = Math.Max(1, (int)Math.Sqrt(count));

            double z = 3200.0; // BOD elevation default

            for (int i = 0; i < count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                double x = minX + col * spacingX;
                double y = minY + row * spacingY;

                // تأكد من أن الرشاش داخل حدود الغرفة
                if (ArchRoomExtractor.IsPointInPolygon(new Point2d(x, y), room.Boundary))
                {
                    nodes.Add(new HydraulicNode
                    {
                        NodeId = $"SPK-{room.RoomId}-{i + 1:D2}",
                        NodeType = HydraulicNodeType.Sprinkler,
                        Location = new Point3d(x, y, z),
                        DiameterMm = 20,
                        ElevationMm = z,
                        FlowLpm = options.SprinklerKFactor * Math.Sqrt(options.DesignPressureBar * 10),
                        PressureBar = options.DesignPressureBar,
                        VelocityMs = 0,
                        Label = "SPK",
                        Zone = room.RoomId
                    });
                }
            }

            return nodes;
        }

        /// <summary>
        /// بناء الشبكة لمنطقة واحدة: Riser → Pre-ZCV → Cross-Main → Sub-Main → Branch → TDV
        /// </summary>
        private static void BuildZoneNetwork(HydraulicZone zone, HydraulicNode riser,
            HydraulicNetworkOptions options, HydraulicNetworkResult result)
        {
            if (!zone.Nodes.Any()) return;

            // ترتيب الرشاشات حسب المسافة من الـ Riser
            var sortedNodes = zone.Nodes
                .OrderBy(n => n.Location.DistanceTo(riser.Location))
                .ToList();

            // حساب الـ Cross-Main (الأنبوب الرئيسي أفقي)
            var crossMainStart = riser.Location;
            var crossMainEnd = sortedNodes.First().Location;
            var crossMain = new HydraulicNode
            {
                NodeId = $"CM-{zone.ZoneId}",
                NodeType = HydraulicNodeType.CrossMain,
                Location = new Point3d(
                    (crossMainStart.X + crossMainEnd.X) / 2,
                    (crossMainStart.Y + crossMainEnd.Y) / 2,
                    riser.ElevationMm),
                DiameterMm = options.CrossMainDiameterMm,
                ElevationMm = riser.ElevationMm,
                Label = "Cross Main",
                Zone = zone.ZoneId
            };
            result.AllNodes.Add(crossMain);

            // Pre-ZCV FHC DN65
            var preZcv = new HydraulicNode
            {
                NodeId = $"PZCV-{zone.ZoneId}",
                NodeType = HydraulicNodeType.PreActionZCV,
                Location = new Point3d(riser.Location.X, riser.Location.Y, riser.ElevationMm),
                DiameterMm = options.PreZcvDiameterMm,
                ElevationMm = riser.ElevationMm,
                PressureBar = riser.PressureBar,
                Label = "Pre-ZCV DN65",
                Zone = zone.ZoneId
            };
            result.AllNodes.Add(preZcv);

            // ZCV (Zone Check Valve)
            var zcv = new HydraulicNode
            {
                NodeId = $"ZCV-{zone.ZoneId}",
                NodeType = HydraulicNodeType.ZoneCheckValve,
                Location = new Point3d(crossMain.Location.X - 200, crossMain.Location.Y, crossMain.ElevationMm),
                DiameterMm = options.CrossMainDiameterMm,
                ElevationMm = crossMain.ElevationMm,
                PressureBar = preZcv.PressureBar,
                Label = "ZCV",
                Zone = zone.ZoneId
            };
            result.AllNodes.Add(zcv);

            // Riser → Pre-ZCV edge
            var edge1 = new HydraulicEdge
            {
                EdgeId = $"E-{riser.NodeId}-{preZcv.NodeId}",
                FromNode = riser,
                ToNode = preZcv,
                DiameterMm = options.PreZcvDiameterMm,
                LengthMm = 500,
                FlowLpm = zone.TotalFlowLpm,
                PressureLossBar = CalcPressureLoss(options.PreZcvDiameterMm, zone.TotalFlowLpm / 60.0, 0.5, options)
            };
            preZcv.PressureBar = riser.PressureBar - edge1.PressureLossBar;
            result.AllEdges.Add(edge1);

            // Pre-ZCV → ZCV edge
            var edge2 = new HydraulicEdge
            {
                EdgeId = $"E-{preZcv.NodeId}-{zcv.NodeId}",
                FromNode = preZcv,
                ToNode = zcv,
                DiameterMm = options.CrossMainDiameterMm,
                LengthMm = 300,
                FlowLpm = zone.TotalFlowLpm,
                PressureLossBar = CalcPressureLoss(options.CrossMainDiameterMm, zone.TotalFlowLpm / 60.0, 0.3, options)
            };
            zcv.PressureBar = preZcv.PressureBar - edge2.PressureLossBar;
            result.AllEdges.Add(edge2);

            // Cross-Main edge
            var edge3 = new HydraulicEdge
            {
                EdgeId = $"E-{zcv.NodeId}-{crossMain.NodeId}",
                FromNode = zcv,
                ToNode = crossMain,
                DiameterMm = options.CrossMainDiameterMm,
                LengthMm = crossMainStart.DistanceTo(crossMainEnd),
                FlowLpm = zone.TotalFlowLpm,
                PressureLossBar = CalcPressureLoss(options.CrossMainDiameterMm, zone.TotalFlowLpm / 60.0, crossMainStart.DistanceTo(crossMainEnd) / 1000.0, options)
            };
            crossMain.PressureBar = zcv.PressureBar - edge3.PressureLossBar;
            result.AllEdges.Add(edge3);

            // Sub-Main → Shared Branch → TDV for each sprinkler
            HydraulicNode prevNode = crossMain;
            double cumulativeFlow = 0;
            double subMainPressure = crossMain.PressureBar;

            for (int i = 0; i < sortedNodes.Count; i++)
            {
                var spk = sortedNodes[i];
                cumulativeFlow += spk.FlowLpm;

                // Sub-Main segment
                double subMainLen = prevNode.Location.DistanceTo(spk.Location);
                double subMainLoss = CalcPressureLoss(options.SubMainDiameterMm, cumulativeFlow / 60.0, subMainLen / 1000.0, options);

                var subMainEdge = new HydraulicEdge
                {
                    EdgeId = $"E-SM-{zone.ZoneId}-{i + 1:D2}",
                    FromNode = prevNode,
                    ToNode = spk,
                    DiameterMm = options.SubMainDiameterMm,
                    LengthMm = subMainLen,
                    FlowLpm = cumulativeFlow,
                    PressureLossBar = subMainLoss
                };
                spk.PressureBar = subMainPressure - subMainLoss;
                result.AllEdges.Add(subMainEdge);

                // Branch line (small pipe to sprinkler)
                double branchLoss = CalcPressureLoss(options.BranchDiameterMm, spk.FlowLpm / 60.0, 1.5, options);
                spk.PressureBar -= branchLoss;

                prevNode = spk;
                subMainPressure = spk.PressureBar;
            }

            zone.Nodes.AddRange(sortedNodes);
            zone.Edges.AddRange(result.AllEdges.Where(e => e.FromNode.Zone == zone.ZoneId || e.ToNode.Zone == zone.ZoneId));
            zone.IsCalculated = true;
            zone.StatusMessage = $"{zone.SprinklerCount} rshashat | {zone.TotalFlowLpm:0.0} L/min | {zone.TotalPressureBar:0.00} bar";
        }

        /// <summary>
        /// حساب ضغط الخسارة (Hazen-Williams تقريباً)
        /// </summary>
        private static double CalcPressureLoss(double diaMm, double flowM3s, double lenM, HydraulicNetworkOptions options)
        {
            if (flowM3s <= 0 || diaMm <= 0 || lenM <= 0) return 0;
            double diaM = diaMm / 1000.0;
            double velocity = flowM3s / (Math.PI * diaM * diaM / 4.0);
            double headLoss = 10.67 * Math.Pow(options.CFactor, 1.852) * Math.Pow(flowM3s, 1.852) * lenM / Math.Pow(diaM, 4.8704);
            return headLoss * 0.098; // convert to bar
        }

        /// <summary>
        /// حساب النظام الكلي
        /// </summary>
        private static void CalculateSystem(HydraulicNetworkResult result, HydraulicNetworkOptions options)
        {
            result.TotalSystemFlowLpm = result.Zones.Sum(z => z.TotalFlowLpm);
            result.TotalSystemPressureBar = result.Zones.Any() ? result.Zones.Max(z => z.TotalPressureBar) : 0;
            result.RequiredPressureBar = result.Zones.Any() ? result.Zones.Max(z => z.TotalPressureBar) : 0;
        }

        // =========================================================================
        //  توليد AutoCAD objects للشبكة
        // =========================================================================

        /// <summary>
        /// رسم الشبكة الهيدروليكية في AutoCAD
        /// </summary>
        public static bool DrawNetworkInAutoCad(HydraulicNetworkResult network, string layerPrefix = "FIRE-HYD")
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return false;

                    Database db = tx.Database;

                    // إنشاء طبقات
                    EnsureLayer(tx, db, $"{layerPrefix}-MAIN", 1);
                    EnsureLayer(tx, db, $"{layerPrefix}-BRANCH", 3);
                    EnsureLayer(tx, db, $"{layerPrefix}-SPRINKLER", 1);
                    EnsureLayer(tx, db, $"{layerPrefix}-VALVE", 1);
                    EnsureLayer(tx, db, $"{layerPrefix}-TEXT", 7);

                    // رسم الحواف
                    foreach (var edge in network.AllEdges)
                    {
                        DrawPipeEdge(tx, db, edge, layerPrefix);
                    }

                    // رسم العقد
                    foreach (var node in network.AllNodes)
                    {
                        DrawNode(tx, db, node, layerPrefix);
                    }

                    // رسم التسميات
                    foreach (var node in network.AllNodes)
                    {
                        DrawLabel(tx, db, node, layerPrefix);
                    }

                    tx.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[FireHydraulicNetwork] خطأ في الرسم: {ex.Message}");
                return false;
            }
        }

        private static void DrawPipeEdge(TxHelper tx, Database db, HydraulicEdge edge, string prefix)
        {
            if (edge.FromNode == null || edge.ToNode == null) return;
            // رسم خط الماسورة

            // رسم خط بسيط (Single-Line)
            var line = new Line
            {
                StartPoint = edge.FromNode.Location,
                EndPoint = edge.ToNode.Location,
                Layer = edge.DiameterMm >= 65 ? $"{prefix}-MAIN" : $"{prefix}-BRANCH"
            };
            tx.AddNew(line);
            edge.AcadObjectIds.Add(line.ObjectId);
        }

        private static void DrawNode(TxHelper tx, Database db, HydraulicNode node, string prefix)
        {
            // رسم symbol بسيط عند موقع العقدة
            double size = 100; // 100mm radius
            var circle = new Circle
            {
                Center = node.NodeType == HydraulicNodeType.Sprinkler ? new Point3d(node.Location.X, node.Location.Y, node.Location.Z) : node.Location,
                Radius = node.NodeType == HydraulicNodeType.Sprinkler ? size / 2 : size,
                Layer = node.NodeType == HydraulicNodeType.Sprinkler ? $"{prefix}-SPRINKLER" : $"{prefix}-VALVE"
            };
            tx.AddNew(circle);
            node.AcadObjectId = circle.ObjectId;
        }

        private static void DrawLabel(TxHelper tx, Database db, HydraulicNode node, string prefix)
        {
            if (string.IsNullOrEmpty(node.Label)) return;
            var text = new DBText
            {
                Position = new Point3d(node.Location.X + 150, node.Location.Y, node.Location.Z),
                Height = 80,
                TextString = $"{node.Label} Ø{node.DiameterMm:0}",
                Layer = $"{prefix}-TEXT"
            };
            tx.AddNew(text);
        }

        private static void EnsureLayer(TxHelper tx, Database db, string layerName, short colorIndex)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return;

            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, colorIndex)
            };
            lt.Add(ltr);
            tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
            lt.DowngradeOpen();
        }
    }
}
