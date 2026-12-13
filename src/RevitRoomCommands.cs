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
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadColor = Autodesk.AutoCAD.Colors.Color;
using AcadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfWindow = System.Windows.Window;

namespace HvacDuctPlugin
{
    // =========================================================================
    // 1. محرك المعاينة الحية بأسلوب الريفت (TransientManager Preview Engine)
    //    يرسم حدود الغرفة السماوية العريضة + تعبئة زرقاء شبه شفافة (Hatch) +
    //    إضاءة أبواب الغرفة بالأخضر/البرتقالي مع عرض الباب، وتحذير أحمر للتكرار!
    // =========================================================================
    internal sealed class RevitRoomTransientPreviewer : IDisposable
    {
        private readonly List<Entity> _active = new List<Entity>(32);
        private readonly IntegerCollection _vpIds = new IntegerCollection();
        private bool _disposed;

        public void Clear()
        {
            if (_active.Count == 0) return;
            var tm = TransientManager.CurrentTransientManager;
            for (int i = 0; i < _active.Count; i++)
            {
                try { tm.EraseTransient(_active[i], _vpIds); } catch { }
                try { _active[i].Dispose(); } catch { }
            }
            _active.Clear();
        }

        public void ShowSingleRoomHover(
            RevitRoomModel room,
            DrawingUnitContext units,
            string nextRoomNumber,
            bool isAlreadyPlaced)
        {
            Clear();
            if (room == null || room.Polygon == null || room.Polygon.Count < 3) return;

            AddRoomVisuals(room, units, isAlreadyPlaced ? room.RoomNumber : nextRoomNumber, isAlreadyPlaced, showDetailedDoorLabels: true);
        }

        public void ShowBatchRoomsPreview(
            List<RevitRoomModel> rooms,
            DrawingUnitContext units)
        {
            Clear();
            if (rooms == null || rooms.Count == 0) return;

            bool showDoorWidths = rooms.Count <= 35;
            foreach (var rm in rooms)
            {
                if (rm == null || rm.Polygon == null || rm.Polygon.Count < 3) continue;
                AddRoomVisuals(rm, units, rm.RoomNumber, rm.IsPlaced, showDetailedDoorLabels: showDoorWidths);
            }
        }

        private void AddRoomVisuals(
            RevitRoomModel room,
            DrawingUnitContext units,
            string displayRoomNumber,
            bool isAlreadyPlaced,
            bool showDetailedDoorLabels)
        {
            var tm = TransientManager.CurrentTransientManager;
            double outlineW = units.MmToDrw(48.0);
            double doorLineW = units.MmToDrw(42.0);
            double doorCircleR = units.MmToDrw(180.0);
            double doorTextH = units.MmToDrw(95.0);
            double badgeTextH = ComputeAdaptiveTagHeightDrw(room, units);

            // 1. تعبئة شبه شفافة (أزرق سماوي للغرفة المتاحة، أو أحمر تحذيري إذا كانت موضوعة مسبقاً)
            try
            {
                var pts2d = new Point2dCollection();
                var bulges = new DoubleCollection();
                for (int i = 0; i < room.Polygon.Count; i++)
                {
                    pts2d.Add(room.Polygon[i]);
                    bulges.Add(0.0);
                }
                pts2d.Add(room.Polygon[0]);
                bulges.Add(0.0);

                var hatch = new Hatch
                {
                    Normal = Vector3d.ZAxis,
                    Elevation = 0.0,
                    Associative = false,
                    Color = isAlreadyPlaced
                        ? AcadColor.FromRgb(235, 55, 55)
                        : AcadColor.FromRgb(35, 148, 245),
                    Transparency = new Transparency((byte)(isAlreadyPlaced ? 95 : 78))
                };
                hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                hatch.AppendLoop(HatchLoopTypes.Default, pts2d, bulges);
                hatch.EvaluateHatch(true);

                tm.AddTransient(hatch, TransientDrawingMode.Main, 128, _vpIds);
                _active.Add(hatch);
            }
            catch { }

            // 2. حدود الغرفة العريضة (سماوي لامع Cyan للغرفة الجاهزة، أو أحمر للتكرار)
            try
            {
                var pl = new DbPolyline(room.Polygon.Count);
                for (int i = 0; i < room.Polygon.Count; i++)
                    pl.AddVertexAt(i, room.Polygon[i], 0.0, outlineW, outlineW);
                pl.Closed = true;
                pl.ColorIndex = isAlreadyPlaced ? (short)1 : (short)4;

                tm.AddTransient(pl, TransientDrawingMode.DirectTopmost, 128, _vpIds);
                _active.Add(pl);
            }
            catch { }

            // 3. إضاءة كل باب متصل بهذه الغرفة (خط الفتحة أخضر + دائرة برتقالية + مقاس عرض الباب)
            foreach (var d in room.ConnectedDoors)
            {
                try
                {
                    var openPl = new DbPolyline(2);
                    openPl.AddVertexAt(0, d.StartPt, 0.0, doorLineW, doorLineW);
                    openPl.AddVertexAt(1, d.EndPt, 0.0, doorLineW, doorLineW);
                    openPl.ColorIndex = isAlreadyPlaced ? (short)1 : (short)3; // Green (3)
                    tm.AddTransient(openPl, TransientDrawingMode.DirectTopmost, 128, _vpIds);
                    _active.Add(openPl);

                    var cir = new Circle(new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0), Vector3d.ZAxis, doorCircleR)
                    {
                        ColorIndex = isAlreadyPlaced ? (short)1 : (short)30 // Bright Orange (30)
                    };
                    tm.AddTransient(cir, TransientDrawingMode.DirectTopmost, 128, _vpIds);
                    _active.Add(cir);

                    if (showDetailedDoorLabels)
                    {
                        string wLabel = units.MmPerDrawingUnit >= 999.0
                            ? $"{d.WidthMm / 1000.0:0.00}m"
                            : $"{d.WidthMm:0}mm";
                        var dTxt = new MText
                        {
                            Location = new Point3d(d.MidPoint.X, d.MidPoint.Y + doorCircleR * 1.35, 0.0),
                            Attachment = AttachmentPoint.BottomCenter,
                            TextHeight = doorTextH,
                            ColorIndex = isAlreadyPlaced ? (short)1 : (short)3,
                            Contents = $"{d.DoorId} ({wLabel})"
                        };
                        tm.AddTransient(dTxt, TransientDrawingMode.DirectTopmost, 128, _vpIds);
                        _active.Add(dTxt);
                    }
                }
                catch { }
            }

            // 4. بطاقة معاينة مركزية في المركز البصري للغرفة (Pole of Inaccessibility)
            try
            {
                string titleLine = isAlreadyPlaced
                    ? $"[PLACED] {displayRoomNumber}"
                    : $"{displayRoomNumber} — {room.Name}";
                var badge = new MText
                {
                    Location = new Point3d(room.VisualCentroid.X, room.VisualCentroid.Y, 0.0),
                    Attachment = AttachmentPoint.MiddleCenter,
                    TextHeight = badgeTextH,
                    ColorIndex = isAlreadyPlaced ? (short)1 : (short)2,
                    Contents = $"{titleLine}\\P{room.AreaM2:0.00} m² | Doors: {room.DoorsCount}"
                };
                tm.AddTransient(badge, TransientDrawingMode.DirectTopmost, 128, _vpIds);
                _active.Add(badge);
            }
            catch { }
        }

        internal static double ComputeAdaptiveTagHeightDrw(RevitRoomModel room, DrawingUnitContext units)
        {
            double minSideDrw = Math.Min(room.MaxX - room.MinX, room.MaxY - room.MinY);
            double minSideMm = units.DrwToMm(minSideDrw);
            double hMm = 155.0;
            if (minSideMm < 1500.0 || room.AreaM2 < 4.0) hMm = 95.0;
            else if (minSideMm < 2600.0 || room.AreaM2 < 12.0) hMm = 125.0;
            return units.MmToDrw(hMm);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
        }
    }

    // =========================================================================
    // 2. محرك التثبيت والحفظ بـ XData وربط المقابض (Persistence & Handle Linker)
    //    يثبّت حدود الغرفة (A-ROOM-BOUNDARY) وعلامات الأبواب (A-DOOR-DETECTED)
    //    وتاج الغرفة في المركز البصري (A-ROOM-TAG) داخل Transaction نظيفة.
    // =========================================================================
    public static class RevitRoomPersistenceEngine
    {
        public static void EnsureRoomOutputLayers(Transaction tr, Database db)
        {
            EnsureLayer(tr, db, RoomBoundaryLayers.RoomBoundary, 4);   // Cyan
            EnsureLayer(tr, db, RoomBoundaryLayers.DoorDetected, 3);   // Green
            EnsureLayer(tr, db, RoomBoundaryLayers.RoomTag, 2);        // Yellow
            GeometryPreprocessor.EnsureSeparationLayer(tr, db);
            EnsureRegApp(tr, db);
        }

        private static ObjectId EnsureLayer(Transaction tr, Database db, string layerName, short colorIdx)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName)) return lt[layerName];
            lt.UpgradeOpen();
            var ltr = new LayerTableRecord
            {
                Name = layerName,
                Color = AcadColor.FromColorIndex(ColorMethod.ByAci, colorIdx)
            };
            ObjectId id = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }

        private static void EnsureRegApp(Transaction tr, Database db)
        {
            RegAppTable rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (!rat.Has(RoomBoundaryLayers.RoomXDataApp))
            {
                rat.UpgradeOpen();
                var rec = new RegAppTableRecord { Name = RoomBoundaryLayers.RoomXDataApp };
                rat.Add(rec);
                tr.AddNewlyCreatedDBObject(rec, true);
            }
        }

        /// <summary>
        /// تثبيت غرفة واحدة داخل معاملة مفتوحة (مُستخدم في الوضع اليدوي والوضع الأوتوماتيكي على حد سواء).
        /// </summary>
        public static void CommitSingleRoomInTransaction(
            Transaction tr,
            Database db,
            BlockTableRecord space,
            RevitRoomModel room,
            DrawingUnitContext units,
            Dictionary<string, ObjectId> sharedDoorMarkerCache)
        {
            if (room == null || room.Polygon == null || room.Polygon.Count < 3) return;

            double polyW = units.MmToDrw(28.0);
            double doorLineW = units.MmToDrw(30.0);
            double doorCirR = units.MmToDrw(150.0);
            double doorTxtH = units.MmToDrw(80.0);

            // 1. إنشاء حد الغرفة المغلق على A-ROOM-BOUNDARY
            var pl = new DbPolyline(room.Polygon.Count);
            for (int i = 0; i < room.Polygon.Count; i++)
                pl.AddVertexAt(i, room.Polygon[i], 0.0, polyW, polyW);
            pl.Closed = true;
            pl.Layer = RoomBoundaryLayers.RoomBoundary;
            pl.ColorIndex = 4;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
            room.BoundaryEntityId = pl.ObjectId;

            // 2. إنشاء علامات الأبواب المرتبطة على A-DOOR-DETECTED (مع منع تكرار الباب المشترك بين غرفتين)
            var doorHandles = new List<string>();
            room.DoorMarkerIds.Clear();

            foreach (var d in room.ConnectedDoors)
            {
                string doorKey = !string.IsNullOrEmpty(d.DoorId)
                    ? d.DoorId
                    : $"{Math.Round(d.MidPoint.X, 2)}:{Math.Round(d.MidPoint.Y, 2)}";

                if (sharedDoorMarkerCache != null && sharedDoorMarkerCache.TryGetValue(doorKey, out ObjectId existingDoorId) && !existingDoorId.IsNull && !existingDoorId.IsErased)
                {
                    room.DoorMarkerIds.Add(existingDoorId);
                    doorHandles.Add(existingDoorId.Handle.ToString());
                    continue;
                }

                // خط فتحة الباب + دائرة الباب + علامة اتجاه الفتح + عرض الباب
                var openPl = new DbPolyline(2);
                openPl.AddVertexAt(0, d.StartPt, 0.0, doorLineW, doorLineW);
                openPl.AddVertexAt(1, d.EndPt, 0.0, doorLineW, doorLineW);
                openPl.Layer = RoomBoundaryLayers.DoorDetected;
                openPl.ColorIndex = 3;
                space.AppendEntity(openPl);
                tr.AddNewlyCreatedDBObject(openPl, true);

                var dCir = new Circle(new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0), Vector3d.ZAxis, doorCirR)
                {
                    Layer = RoomBoundaryLayers.DoorDetected,
                    ColorIndex = 30
                };
                space.AppendEntity(dCir);
                tr.AddNewlyCreatedDBObject(dCir, true);

                Vector2d sw = d.SwingDirection.Length > 1e-4 ? d.SwingDirection.GetNormal() : Vector2d.YAxis;
                var swingTick = new AcadLine(
                    new Point3d(d.MidPoint.X, d.MidPoint.Y, 0.0),
                    new Point3d(d.MidPoint.X + sw.X * doorCirR * 1.8, d.MidPoint.Y + sw.Y * doorCirR * 1.8, 0.0))
                {
                    Layer = RoomBoundaryLayers.DoorDetected,
                    ColorIndex = 3
                };
                space.AppendEntity(swingTick);
                tr.AddNewlyCreatedDBObject(swingTick, true);

                string wTxt = units.MmPerDrawingUnit >= 999.0
                    ? $"{d.WidthMm / 1000.0:0.00}m"
                    : $"{d.WidthMm:0}mm";
                var dLbl = new MText
                {
                    Layer = RoomBoundaryLayers.DoorDetected,
                    Location = new Point3d(d.MidPoint.X, d.MidPoint.Y + doorCirR * 1.25, 0.0),
                    Attachment = AttachmentPoint.BottomCenter,
                    TextHeight = doorTxtH,
                    ColorIndex = 3,
                    Contents = $"{d.DoorId} ({wTxt})"
                };
                space.AppendEntity(dLbl);
                tr.AddNewlyCreatedDBObject(dLbl, true);

                // ربط XData للباب مع معرفه وعرضه والغرف المتصلة
                AttachDoorXData(dCir, d, room.RoomNumber, pl.Handle.ToString());

                if (sharedDoorMarkerCache != null)
                    sharedDoorMarkerCache[doorKey] = dCir.ObjectId;

                room.DoorMarkerIds.Add(dCir.ObjectId);
                doorHandles.Add(dCir.Handle.ToString());
            }

            // 3. وضع تاج الغرفة النظيف على A-ROOM-TAG في المركز البصري (Pole of Inaccessibility)
            double tagH = RevitRoomTransientPreviewer.ComputeAdaptiveTagHeightDrw(room, units);
            var tag = new MText
            {
                Layer = RoomBoundaryLayers.RoomTag,
                ColorIndex = 2,
                Location = new Point3d(room.VisualCentroid.X, room.VisualCentroid.Y, 0.0),
                Attachment = AttachmentPoint.MiddleCenter,
                TextHeight = tagH,
                Contents = FormatRoomTagContents(room)
            };
            space.AppendEntity(tag);
            tr.AddNewlyCreatedDBObject(tag, true);
            room.TagEntityId = tag.ObjectId;

            // 4. حفظ بيانات الغرفة وربط المقابض (TagHandle + DoorHandles) داخل XData
            AttachRoomXData(pl, room, tag.Handle.ToString(), string.Join(",", doorHandles));
            room.IsPlaced = true;
        }

        public static string FormatRoomTagContents(RevitRoomModel room)
        {
            string num = string.IsNullOrWhiteSpace(room.RoomNumber) ? "RM-01" : room.RoomNumber.Trim();
            string name = string.IsNullOrWhiteSpace(room.Name) ? "ROOM" : room.Name.Trim();
            return $"{num}\\P{name}\\P{room.AreaM2:0.00} m²";
        }

        public static void AttachRoomXData(Entity boundaryEnt, RevitRoomModel room, string tagHandle, string doorHandlesCsv)
        {
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomBoundaryLayers.RoomXDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "ROOM"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.RoomNumber ?? "RM-01"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Name ?? "ROOM"),
                new TypedValue((int)DxfCode.ExtendedDataReal, room.AreaM2),
                new TypedValue((int)DxfCode.ExtendedDataReal, room.PerimeterM),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, room.DoorsCount),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, tagHandle ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, doorHandlesCsv ?? "")))
            {
                boundaryEnt.XData = rb;
            }
        }

        private static void AttachDoorXData(Entity doorEnt, DoorOpeningInfo d, string roomNumber, string roomBoundaryHandle)
        {
            string roomsList = d.ConnectedRoomNumbers.Count > 0
                ? string.Join(",", d.ConnectedRoomNumbers)
                : roomNumber;
            using (var rb = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomBoundaryLayers.RoomXDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "DOOR"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, d.DoorId ?? "D-01"),
                new TypedValue((int)DxfCode.ExtendedDataReal, d.WidthMm),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomsList ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomBoundaryHandle ?? "")))
            {
                doorEnt.XData = rb;
            }
        }

        /// <summary>
        /// فحص الغرف الموضوعة مسبقاً على طبقة A-ROOM-BOUNDARY لمنع التكرار واستكمال الترقيم تلقائياً
        /// </summary>
        public static int MarkAlreadyPlacedRoomsFromDrawing(
            Database db,
            List<RevitRoomModel> extractedRooms,
            RevitRoomSettings settings,
            out int nextSeqIndexZeroBased)
        {
            nextSeqIndexZeroBased = 0;
            int alreadyPlacedCount = 0;
            string prefix = string.IsNullOrWhiteSpace(settings.RoomPrefix) ? "RM-" : settings.RoomPrefix.Trim();
            int maxExistingNum = settings.StartNumber - 1;

            var existingPolys = new List<(Point2d Centroid, string Num, string Name, ObjectId PolyId, ObjectId TagId)>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId oid in space)
                {
                    if (oid.IsNull || oid.IsErased) continue;
                    if (!(tr.GetObject(oid, OpenMode.ForRead) is DbPolyline pl)) continue;
                    if (!string.Equals(pl.Layer, RoomBoundaryLayers.RoomBoundary, StringComparison.OrdinalIgnoreCase)) continue;
                    if (pl.NumberOfVertices < 3) continue;

                    var pts = new List<Point2d>(pl.NumberOfVertices);
                    for (int i = 0; i < pl.NumberOfVertices; i++) pts.Add(pl.GetPoint2dAt(i));
                    double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y);

                    string rNum = "";
                    string rName = "ROOM";
                    ObjectId tagId = ObjectId.Null;

                    using (ResultBuffer rb = pl.GetXDataForApplication(RoomBoundaryLayers.RoomXDataApp))
                    {
                        if (rb != null)
                        {
                            TypedValue[] v = rb.AsArray();
                            if (v.Length >= 8 && string.Equals(v[1].Value?.ToString(), "ROOM", StringComparison.OrdinalIgnoreCase))
                            {
                                rNum = v[2].Value?.ToString() ?? "";
                                rName = v[3].Value?.ToString() ?? "ROOM";
                                string tagHStr = v[7].Value?.ToString() ?? "";
                                if (long.TryParse(tagHStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hVal))
                                {
                                    if (db.TryGetObjectId(new Handle(hVal), out ObjectId foundTagId) && !foundTagId.IsErased)
                                        tagId = foundTagId;
                                }
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(rNum) && rNum.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string numPart = rNum.Substring(prefix.Length);
                        if (int.TryParse(numPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > maxExistingNum)
                            maxExistingNum = n;
                    }

                    existingPolys.Add((new Point2d(cx, cy), rNum, rName, oid, tagId));
                }
                tr.Commit();
            }

            foreach (var rm in extractedRooms)
            {
                foreach (var ex in existingPolys)
                {
                    if (RevitPlanarGraphEngine.IsPointInsidePolygon(ex.Centroid, rm.Polygon))
                    {
                        rm.IsPlaced = true;
                        if (!string.IsNullOrEmpty(ex.Num)) rm.RoomNumber = ex.Num;
                        if (!string.IsNullOrEmpty(ex.Name)) rm.Name = ex.Name;
                        rm.BoundaryEntityId = ex.PolyId;
                        rm.TagEntityId = ex.TagId;
                        alreadyPlacedCount++;
                        break;
                    }
                }
            }

            nextSeqIndexZeroBased = Math.Max(0, (maxExistingNum + 1) - settings.StartNumber);
            return alreadyPlacedCount;
        }

        /// <summary>
        /// عزل أو حذف المعماري الأصلي بأمان داخل نفس الـ Transaction (للتراجع بـ UNDO واحد)
        /// </summary>
        public static int HandleOriginalArchitectureInTransaction(
            Transaction tr,
            Database db,
            List<ObjectId> sourceEntityIds,
            HashSet<ObjectId> protectedCreatedIds,
            bool deleteOriginal)
        {
            if (sourceEntityIds == null || sourceEntityIds.Count == 0) return 0;

            int affected = 0;
            var unlockedLayers = new List<ObjectId>();
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            ObjectId backupLayerId = deleteOriginal
                ? ObjectId.Null
                : EnsureLayer(tr, db, RoomBoundaryLayers.OriginalBackup, 8);

            foreach (ObjectId origId in sourceEntityIds)
            {
                if (origId.IsNull || origId.IsErased) continue;
                if (protectedCreatedIds != null && protectedCreatedIds.Contains(origId)) continue;

                try
                {
                    Entity ent = tr.GetObject(origId, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    // عدم حذف خطوط فصل الغرف أو طبقات الغرف النظيفة
                    string uLyr = (ent.Layer ?? "").ToUpperInvariant();
                    if (uLyr == RoomBoundaryLayers.RoomBoundary ||
                        uLyr == RoomBoundaryLayers.DoorDetected ||
                        uLyr == RoomBoundaryLayers.RoomTag ||
                        uLyr == RoomBoundaryLayers.SeparationLine)
                        continue;

                    if (!ent.LayerId.IsNull && tr.GetObject(ent.LayerId, OpenMode.ForRead) is LayerTableRecord ltr && ltr.IsLocked)
                    {
                        ltr.UpgradeOpen();
                        ltr.IsLocked = false;
                        unlockedLayers.Add(ent.LayerId);
                    }

                    ent.UpgradeOpen();
                    if (deleteOriginal)
                    {
                        ent.Erase();
                    }
                    else
                    {
                        ent.Layer = RoomBoundaryLayers.OriginalBackup;
                        ent.ColorIndex = 8;
                    }
                    affected++;
                }
                catch { }
            }

            if (!deleteOriginal && !backupLayerId.IsNull)
            {
                if (db.Clayer == backupLayerId && lt.Has("0"))
                    db.Clayer = lt["0"];
                if (tr.GetObject(backupLayerId, OpenMode.ForWrite) is LayerTableRecord bLtr && db.Clayer != backupLayerId)
                    bLtr.IsFrozen = true;
            }

            foreach (ObjectId lid in unlockedLayers)
            {
                if (tr.GetObject(lid, OpenMode.ForWrite) is LayerTableRecord ltr)
                    ltr.IsLocked = true;
            }

            return affected;
        }
    }

    // =========================================================================
    // 3. المخزن الحي للغرف (Live Room Schedule Store + Instant Rename + Zoom + MEP Bridge)
    // =========================================================================
    public static class RevitRoomLiveStore
    {
        public static List<RevitRoomModel> PlacedRooms { get; } = new List<RevitRoomModel>();
        public static DrawingUnitContext LastUnits { get; set; } = new DrawingUnitContext();
        public static event Action RoomsChanged;

        public static void RegisterPlacedRoom(RevitRoomModel room, DrawingUnitContext units)
        {
            if (room == null) return;
            if (units != null) LastUnits = units;
            int idx = PlacedRooms.FindIndex(r => r.BoundaryEntityId == room.BoundaryEntityId && !room.BoundaryEntityId.IsNull);
            if (idx >= 0) PlacedRooms[idx] = room;
            else PlacedRooms.Add(room);
            NotifyChanged();
        }

        public static void ReplacePlacedRooms(IEnumerable<RevitRoomModel> rooms, DrawingUnitContext units)
        {
            if (units != null) LastUnits = units;
            PlacedRooms.Clear();
            if (rooms != null) PlacedRooms.AddRange(rooms.Where(r => r != null && r.IsPlaced));
            NotifyChanged();
        }

        public static void NotifyChanged()
        {
            try { RoomsChanged?.Invoke(); } catch { }
        }

        /// <summary>
        /// إعادة قراءة كل الغرف المثبتة في اللوحة الحالية من طبقة A-ROOM-BOUNDARY لتحديث الجدول الحي في الواجهة
        /// </summary>
        public static void SyncFromDrawing(Database db)
        {
            if (db == null) return;
            var units = DrawingUnitContext.Resolve(db, RevitRoomSettings.Current.UnitOverride);
            LastUnits = units;
            var loaded = new List<RevitRoomModel>();

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    foreach (ObjectId oid in space)
                    {
                        if (oid.IsNull || oid.IsErased) continue;
                        if (!(tr.GetObject(oid, OpenMode.ForRead) is DbPolyline pl)) continue;
                        if (!string.Equals(pl.Layer, RoomBoundaryLayers.RoomBoundary, StringComparison.OrdinalIgnoreCase)) continue;
                        if (pl.NumberOfVertices < 3) continue;

                        var pts = new List<Point2d>(pl.NumberOfVertices);
                        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            Point2d p = pl.GetPoint2dAt(i);
                            pts.Add(p);
                            if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y;
                            if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y;
                        }

                        var rm = new RevitRoomModel
                        {
                            BoundaryEntityId = oid,
                            Polygon = pts,
                            MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                            VisualCentroid = RevitPlanarGraphEngine.ComputePoleOfInaccessibility(pts, units.MmToDrw(25.0), out double rDrw),
                            InscribedRadiusM = Math.Round(units.DrwToMeters(rDrw), 3),
                            AreaM2 = Math.Round(units.DrwAreaToM2(Math.Abs(RevitPlanarGraphEngine.ComputeSignedAreaDrw(pts))), 2),
                            IsPlaced = true
                        };

                        using (ResultBuffer rb = pl.GetXDataForApplication(RoomBoundaryLayers.RoomXDataApp))
                        {
                            if (rb != null)
                            {
                                TypedValue[] v = rb.AsArray();
                                if (v.Length >= 8 && string.Equals(v[1].Value?.ToString(), "ROOM", StringComparison.OrdinalIgnoreCase))
                                {
                                    rm.RoomNumber = v[2].Value?.ToString() ?? "RM-01";
                                    rm.Name = v[3].Value?.ToString() ?? "ROOM";
                                    rm.AreaM2 = Convert.ToDouble(v[4].Value);
                                    rm.PerimeterM = Convert.ToDouble(v[5].Value);
                                    int dCount = Convert.ToInt32(v[6].Value);
                                    string tagHStr = v[7].Value?.ToString() ?? "";
                                    if (long.TryParse(tagHStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hVal))
                                    {
                                        if (db.TryGetObjectId(new Handle(hVal), out ObjectId foundTagId) && !foundTagId.IsErased)
                                            rm.TagEntityId = foundTagId;
                                    }
                                    string doorHStr = v.Length >= 9 ? (v[8].Value?.ToString() ?? "") : "";
                                    if (!string.IsNullOrWhiteSpace(doorHStr))
                                    {
                                        foreach (string hs in doorHStr.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                                        {
                                            if (long.TryParse(hs.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long dh) &&
                                                db.TryGetObjectId(new Handle(dh), out ObjectId dId) && !dId.IsErased)
                                            {
                                                rm.DoorMarkerIds.Add(dId);
                                                if (tr.GetObject(dId, OpenMode.ForRead) is Circle dc)
                                                {
                                                    rm.ConnectedDoors.Add(new DoorOpeningInfo
                                                    {
                                                        DoorId = $"D-{rm.ConnectedDoors.Count + 1:00}",
                                                        MidPoint = new Point2d(dc.Center.X, dc.Center.Y),
                                                        WidthMm = 900.0,
                                                        SourceEntityId = dId
                                                    });
                                                }
                                            }
                                        }
                                    }
                                    while (rm.ConnectedDoors.Count < dCount)
                                        rm.ConnectedDoors.Add(new DoorOpeningInfo { DoorId = $"D-{rm.ConnectedDoors.Count + 1:00}" });
                                }
                            }
                        }

                        loaded.Add(rm);
                    }
                    tr.Commit();
                }
            }
            catch { }

            loaded = loaded.OrderBy(r => r.RoomNumber, StringComparer.OrdinalIgnoreCase).ToList();
            ReplacePlacedRooms(loaded, units);
        }

        /// <summary>
        /// تعديل اسم أو رقم الغرفة من الجدول الحي وتحديث التاج والـ XData في أوتوكاد لحظياً!
        /// </summary>
        public static bool RenameRoomAndUpdateCadTag(Document doc, RevitRoomModel room, string newNumber, string newName)
        {
            if (doc == null || room == null) return false;
            room.RoomNumber = string.IsNullOrWhiteSpace(newNumber) ? room.RoomNumber : newNumber.Trim();
            room.Name = string.IsNullOrWhiteSpace(newName) ? "ROOM" : newName.Trim();

            try
            {
                using (doc.LockDocument())
                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    string tagHandle = "";
                    if (!room.TagEntityId.IsNull && !room.TagEntityId.IsErased &&
                        tr.GetObject(room.TagEntityId, OpenMode.ForWrite) is MText mt)
                    {
                        mt.Contents = RevitRoomPersistenceEngine.FormatRoomTagContents(room);
                        tagHandle = mt.Handle.ToString();
                    }

                    if (!room.BoundaryEntityId.IsNull && !room.BoundaryEntityId.IsErased &&
                        tr.GetObject(room.BoundaryEntityId, OpenMode.ForWrite) is DbPolyline pl)
                    {
                        string doorHandles = string.Join(",", room.DoorMarkerIds.Where(id => !id.IsNull && !id.IsErased).Select(id => id.Handle.ToString()));
                        RevitRoomPersistenceEngine.AttachRoomXData(pl, room, tagHandle, doorHandles);
                    }

                    tr.Commit();
                }
                doc.Editor.UpdateScreen();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void SyncFromDocument(Document doc)
        {
            if (doc == null) return;
            try
            {
                using (doc.LockDocument())
                    SyncFromDrawing(doc.Database);
            }
            catch { }
        }

        public static void ZoomToRoom(Document doc, RevitRoomModel room)
        {
            if (doc == null || room == null) return;
            double padX = Math.Max((room.MaxX - room.MinX) * 0.35, LastUnits.MmToDrw(900.0));
            double padY = Math.Max((room.MaxY - room.MinY) * 0.35, LastUnits.MmToDrw(900.0));
            double w = Math.Max(LastUnits.MmToDrw(1800.0), (room.MaxX - room.MinX) + 2.0 * padX);
            double h = Math.Max(LastUnits.MmToDrw(1400.0), (room.MaxY - room.MinY) + 2.0 * padY);
            double cx = (room.MinX + room.MaxX) * 0.5;
            double cy = (room.MinY + room.MaxY) * 0.5;

            try
            {
                using (doc.LockDocument())
                using (ViewTableRecord view = doc.Editor.GetCurrentView())
                {
                    Matrix3d wcsToDcs =
                        Matrix3d.Rotation(-view.ViewTwist, Vector3d.ZAxis, Point3d.Origin) *
                        Matrix3d.WorldToPlane(view.ViewDirection) *
                        Matrix3d.Displacement(Point3d.Origin - view.Target);

                    Point3d dcsCenter = new Point3d(cx, cy, 0.0).TransformBy(wcsToDcs);
                    double aspect = view.Height > 1e-6 ? (view.Width / view.Height) : 1.6;
                    if (w / h > aspect) h = w / aspect;
                    else w = h * aspect;

                    view.CenterPoint = new Point2d(dcsCenter.X, dcsCenter.Y);
                    view.Width = w;
                    view.Height = h;
                    doc.Editor.SetCurrentView(view);
                }
                doc.Editor.UpdateScreen();
            }
            catch
            {
                string p1 = $"{(room.MinX - padX).ToString("0.###", CultureInfo.InvariantCulture)},{(room.MinY - padY).ToString("0.###", CultureInfo.InvariantCulture)}";
                string p2 = $"{(room.MaxX + padX).ToString("0.###", CultureInfo.InvariantCulture)},{(room.MaxY + padY).ToString("0.###", CultureInfo.InvariantCulture)}";
                doc.SendStringToExecute($"_ZOOM _W {p1} {p2} ", true, false, false);
            }
        }
    }

    // =========================================================================
    // 4. نافذة تأكيد الوضع الأوتوماتيكي (Auto-Detect All Rooms Confirmation — Dark WPF)
    // =========================================================================
    public class AutoDetectRoomsConfirmDialog : WpfWindow
    {
        private readonly TextBox _txtPrefix;
        private readonly TextBox _txtStartNum;
        private readonly CheckBox _chkHandleOriginal;
        private readonly ComboBox _cmbOriginalAction;

        public string RoomPrefix { get; private set; }
        public int StartNumber { get; private set; }
        public bool HandleOriginalArchitecture { get; private set; }
        public bool DeleteOriginalArchitecture { get; private set; }

        public AutoDetectRoomsConfirmDialog(PlanarRoomExtractionResult extraction, RevitRoomSettings settings)
        {
            Title = "Auto-Detect All Rooms — تأكيد توليد الغرف والأبواب (Revit Mode)";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(22, 26, 33));
            Foreground = WpfBrushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = $"Detected {extraction.Rooms.Count} Rooms and {extraction.Preprocessed.Doors.Count} Doors — Confirm?",
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(115, 225, 255)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            double totalArea = extraction.Rooms.Sum(r => r.AreaM2);
            var statsBox = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(29, 34, 43)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(56, 65, 80)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 10),
                Child = new TextBlock
                {
                    FontSize = 11.3,
                    Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(210, 224, 240)),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18,
                    Text =
                        $"• Valid Rooms (Sorted Top→Bottom, Left→Right): {extraction.Rooms.Count}  (Total Area: {totalArea:0.1} m²)\n" +
                        $"• Linked Doors: {extraction.Preprocessed.Doors.Count} ({extraction.LinkedDoorReferences} room-door links)  |  Units: {extraction.Units.UnitLabel}\n" +
                        $"• Wall Cavities Rejected: {extraction.RejectedWallCavityCount}  |  Outer Shells Rejected: {extraction.RejectedOuterShellCount}\n" +
                        $"• Live preview is highlighted in AutoCAD (Cyan = Rooms, Green/Orange = Doors)."
                }
            };
            root.Children.Add(statsBox);

            var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _txtPrefix = MakeBox(settings.RoomPrefix);
            _txtStartNum = MakeBox(settings.StartNumber.ToString("00", CultureInfo.InvariantCulture));
            AddRow(g, 0, "Room Number Prefix:", _txtPrefix);
            AddRow(g, 1, "Start Number:", _txtStartNum);
            root.Children.Add(g);

            var optCard = new Border
            {
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(34, 38, 46)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 88, 108)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var optStack = new StackPanel();
            _chkHandleOriginal = new CheckBox
            {
                Content = "Isolate or delete original messy architecture after creating rooms",
                IsChecked = false,
                Foreground = new WpfSolidColorBrush(WpfColor.FromRgb(235, 220, 195)),
                FontSize = 11.3,
                FontWeight = FontWeights.SemiBold
            };
            _cmbOriginalAction = new ComboBox
            {
                Height = 25,
                Margin = new Thickness(20, 6, 0, 0),
                IsEnabled = false,
                FontSize = 11.2
            };
            _cmbOriginalAction.Items.Add("Move original architecture to frozen layer ARCH-ORIGINAL-BACKUP (Safe)");
            _cmbOriginalAction.Items.Add("Delete original architecture permanently (Single UNDO restores all)");
            _cmbOriginalAction.SelectedIndex = 0;

            _chkHandleOriginal.Checked += (s, e) => _cmbOriginalAction.IsEnabled = true;
            _chkHandleOriginal.Unchecked += (s, e) => _cmbOriginalAction.IsEnabled = false;

            optStack.Children.Add(_chkHandleOriginal);
            optStack.Children.Add(_cmbOriginalAction);
            optCard.Child = optStack;
            root.Children.Add(optCard);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button
            {
                Content = $"Confirm & Create {extraction.Rooms.Count} Rooms (تثبيت الكل)",
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(30, 117, 184)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(75, 165, 235)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                FontWeight = FontWeights.Bold,
                IsDefault = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnOk.Click += (s, e) =>
            {
                RoomPrefix = string.IsNullOrWhiteSpace(_txtPrefix.Text) ? "RM-" : _txtPrefix.Text.Trim();
                StartNumber = int.TryParse(_txtStartNum.Text?.Trim(), out int n) && n >= 1 ? n : 1;
                HandleOriginalArchitecture = _chkHandleOriginal.IsChecked == true;
                DeleteOriginalArchitecture = HandleOriginalArchitecture && _cmbOriginalAction.SelectedIndex == 1;
                DialogResult = true;
                Close();
            };

            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 82,
                Height = 34,
                Background = new WpfSolidColorBrush(WpfColor.FromRgb(58, 66, 78)),
                BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(85, 96, 112)),
                BorderThickness = new Thickness(1),
                Foreground = WpfBrushes.White,
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };

            btnRow.Children.Add(btnOk);
            btnRow.Children.Add(btnCancel);
            root.Children.Add(btnRow);
            Content = root;
        }

        private static void AddRow(Grid g, int r, string lbl, UIElement c)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            var tb = new TextBlock { Text = lbl, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.4, Foreground = WpfBrushes.White };
            Grid.SetRow(tb, r); Grid.SetColumn(tb, 0);
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            g.Children.Add(tb); g.Children.Add(c);
        }

        private static TextBox MakeBox(string v) => new TextBox
        {
            Text = v,
            Height = 24,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0),
            Background = new WpfSolidColorBrush(WpfColor.FromRgb(38, 45, 56)),
            Foreground = WpfBrushes.White,
            BorderBrush = new WpfSolidColorBrush(WpfColor.FromRgb(78, 90, 108))
        };
    }

    // =========================================================================
    // 5. أوامر المرحلة 3:
    //    - Mode A: PLACE_ROOM_MANUAL (معاينة الريفت الحية قبل النقر عبر PointMonitor + TransientManager)
    //    - Mode B: AUTO_DETECT_ROOMS (توليد أوتوماتيكي مرتب مكانياً في Transaction واحدة)
    // =========================================================================
    public class RevitRoomPlacementCommands
    {
        // =====================================================================
        // Mode A — Manual Placement Mode (Exact Revit Room Tool Experience)
        // =====================================================================
        [CommandMethod("PLACE_ROOM_MANUAL")]
        public void PlaceRoomsManualRevitMode()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var settings = RevitRoomSettings.Current;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n[Place Rooms - Revit Mode] Select floor plan entities (or press Enter for entire drawing): ",
                AllowDuplicates = false
            };
            PromptSelectionResult psr = ed.GetSelection(pso);
            IEnumerable<ObjectId> ids = (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                ? psr.Value.GetObjectIds()
                : null;

            ed.WriteMessage("\n[Place Rooms] Computing Planar Graph room boundaries & virtual door bridges...");
            PreprocessedPlanData preData = GeometryPreprocessor.Preprocess(db, ids, settings);
            PlanarRoomExtractionResult extraction = RevitPlanarGraphEngine.ExtractRooms(preData, settings);

            if (extraction.Rooms.Count == 0)
            {
                ed.WriteMessage("\n[Place Rooms] No enclosed rooms detected. Tip: Use PICK_WALL_LAYERS to isolate wall layers or DRAW_ROOM_SEPARATION for open spaces.");
                return;
            }

            // فحص الغرف الموضوعة مسبقاً لمنع التكرار وتكملة الترقيم التسلسلي
            int prePlaced = RevitRoomPersistenceEngine.MarkAlreadyPlacedRoomsFromDrawing(
                db, extraction.Rooms, settings, out int nextSeqIdx);

            ed.WriteMessage(
                $"\n[Place Rooms - Revit Mode Ready in {extraction.ElapsedMs} ms] " +
                $"Found {extraction.Rooms.Count} room(s) ({prePlaced} already placed) & {preData.Doors.Count} door(s) [{extraction.Units.UnitLabel}].\n" +
                $"Move mouse inside any room to preview boundary + doors, Left-Click to place, ESC/Enter to finish.");

            var previewer = new RevitRoomTransientPreviewer();
            var sharedDoorMarkers = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            string customNameOverride = null;
            int placedThisSession = 0;

            int lastHoveredFace = -2;
            bool lastHoveredPlaced = false;
            string lastHoveredNum = "";

            PointMonitorEventHandler hoverHandler = (sender, e) =>
            {
                try
                {
                    Point3d wp = e.Context.PointComputed ? e.Context.ComputedPoint : e.Context.RawPoint;
                    RevitRoomModel hit = extraction.SpatialIndex.HitTest(new Point2d(wp.X, wp.Y));

                    if (hit == null)
                    {
                        if (lastHoveredFace != -1)
                        {
                            previewer.Clear();
                            lastHoveredFace = -1;
                        }
                        return;
                    }

                    string nextNum = settings.FormatNextRoomNumber(nextSeqIdx);
                    if (hit.IsPlaced)
                    {
                        e.AppendToolTipText($"[ALREADY PLACED] {hit.RoomNumber} — {hit.Name}\nArea: {hit.AreaM2:0.00} m² | Doors: {hit.DoorsCount}");
                    }
                    else
                    {
                        string dispName = !string.IsNullOrWhiteSpace(customNameOverride) ? customNameOverride : hit.Name;
                        e.AppendToolTipText($"{nextNum} | {dispName}\nArea: {hit.AreaM2:0.00} m² | Doors: {hit.DoorsCount}");
                    }

                    // نعيد بناء الرسوم المؤقتة فقط عند انتقال المؤشر لغرفة مختلفة (استجابة < 0.05 ms بدون اهتزاز!)
                    if (hit.FaceIndex != lastHoveredFace || hit.IsPlaced != lastHoveredPlaced || (!hit.IsPlaced && nextNum != lastHoveredNum))
                    {
                        previewer.ShowSingleRoomHover(hit, extraction.Units, nextNum, hit.IsPlaced);
                        lastHoveredFace = hit.FaceIndex;
                        lastHoveredPlaced = hit.IsPlaced;
                        lastHoveredNum = nextNum;
                    }
                }
                catch { }
            };

            ed.PointMonitor += hoverHandler;
            try
            {
                while (true)
                {
                    string nextNum = settings.FormatNextRoomNumber(nextSeqIdx);
                    string namePrompt = string.IsNullOrWhiteSpace(customNameOverride) ? "Auto" : customNameOverride;
                    var ppo = new PromptPointOptions($"\nClick inside room to place [{nextNum} | Name:{namePrompt}] or ")
                    {
                        AllowNone = true
                    };
                    ppo.Keywords.Add("Prefix");
                    ppo.Keywords.Add("StartNum");
                    ppo.Keywords.Add("Name");

                    PromptPointResult ppr = ed.GetPoint(ppo);

                    if (ppr.Status == PromptStatus.Keyword)
                    {
                        string kw = ppr.StringResult;
                        if (kw == "Prefix")
                        {
                            var psoStr = new PromptStringOptions($"\nEnter Room Prefix <{settings.RoomPrefix}>: ") { AllowSpaces = false };
                            PromptResult pr = ed.GetString(psoStr);
                            if (pr.Status == PromptStatus.OK && !string.IsNullOrWhiteSpace(pr.StringResult))
                                settings.RoomPrefix = pr.StringResult.Trim();
                            lastHoveredFace = -2;
                        }
                        else if (kw == "StartNum")
                        {
                            var pio = new PromptIntegerOptions($"\nEnter Next Room Number <{settings.StartNumber + nextSeqIdx}>: ")
                            {
                                AllowNegative = false,
                                AllowZero = false,
                                DefaultValue = settings.StartNumber + nextSeqIdx
                            };
                            PromptIntegerResult pir = ed.GetInteger(pio);
                            if (pir.Status == PromptStatus.OK && pir.Value >= 1)
                            {
                                settings.StartNumber = pir.Value;
                                nextSeqIdx = 0;
                            }
                            lastHoveredFace = -2;
                        }
                        else if (kw == "Name")
                        {
                            var psoName = new PromptStringOptions("\nEnter custom Room Name for next click (or empty for Auto): ") { AllowSpaces = true };
                            PromptResult pr = ed.GetString(psoName);
                            if (pr.Status == PromptStatus.OK)
                                customNameOverride = string.IsNullOrWhiteSpace(pr.StringResult) ? null : pr.StringResult.Trim();
                            lastHoveredFace = -2;
                        }
                        continue;
                    }

                    if (ppr.Status != PromptStatus.OK) break;

                    Point2d clickPt = new Point2d(ppr.Value.X, ppr.Value.Y);
                    RevitRoomModel target = extraction.SpatialIndex.HitTest(clickPt);
                    if (target == null)
                    {
                        ed.WriteMessage("\n  ! Click inside an enclosed room boundary (outside any valid room).");
                        continue;
                    }

                    if (target.IsPlaced)
                    {
                        ed.WriteMessage($"\n  ! Room {target.RoomNumber} ({target.Name}) is already placed here — duplicate prevented.");
                        continue;
                    }

                    target.RoomNumber = nextNum;
                    if (!string.IsNullOrWhiteSpace(customNameOverride))
                    {
                        target.Name = customNameOverride;
                        customNameOverride = null; // تُستخدم للغرفة الحالية ثم يعود للاكتشاف التلقائي
                    }

                    using (Transaction tr = db.TransactionManager.StartTransaction())
                    {
                        RevitRoomPersistenceEngine.EnsureRoomOutputLayers(tr, db);
                        BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        RevitRoomPersistenceEngine.CommitSingleRoomInTransaction(tr, db, space, target, extraction.Units, sharedDoorMarkers);
                        tr.Commit();
                    }

                    RevitRoomLiveStore.RegisterPlacedRoom(target, extraction.Units);
                    nextSeqIdx++;
                    placedThisSession++;

                    // تحديث فوري للمعاينة إلى اللون الأحمر (Placed) لتأكيد التثبيت
                    previewer.Clear();
                    lastHoveredFace = -2;
                    ed.UpdateScreen();
                    ed.WriteMessage($"\n  ✓ Placed {target.RoomNumber} — {target.Name} ({target.AreaM2:0.00} m², {target.DoorsCount} door(s)).");
                }
            }
            finally
            {
                // إزالة المراقب ومسح جميع الـ Transients بشكل مضمون 100% عند ESC أو أي خطأ!
                try { ed.PointMonitor -= hoverHandler; } catch { }
                try { previewer.Dispose(); } catch { }
                try { ed.UpdateScreen(); } catch { }
            }

            if (placedThisSession > 0)
            {
                ed.WriteMessage($"\n[Place Rooms] Completed! Placed {placedThisSession} room(s) on '{RoomBoundaryLayers.RoomBoundary}' & '{RoomBoundaryLayers.RoomTag}'.");
            }
        }

        // =====================================================================
        // Mode B — Automatic All-Rooms Mode (Batch Spatially Sorted + Single UNDO)
        // =====================================================================
        [CommandMethod("AUTO_DETECT_ROOMS")]
        public void AutoDetectAllRoomsCommand()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var settings = RevitRoomSettings.Current;

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = "\n[Auto-Detect Rooms] Select floor plan entities (or press Enter for entire drawing): ",
                AllowDuplicates = false
            };
            PromptSelectionResult psr = ed.GetSelection(pso);
            IEnumerable<ObjectId> ids = (psr.Status == PromptStatus.OK && psr.Value != null && psr.Value.Count > 0)
                ? psr.Value.GetObjectIds()
                : null;

            ed.WriteMessage("\n[Auto-Detect Rooms] Running Planar Graph (DCEL) + Virtual Door Bridging + Wall-Cavity Filter...");
            PreprocessedPlanData preData = GeometryPreprocessor.Preprocess(db, ids, settings);
            PlanarRoomExtractionResult extraction = RevitPlanarGraphEngine.ExtractRooms(preData, settings);

            if (extraction.Rooms.Count == 0)
            {
                ed.WriteMessage("\n[Auto-Detect Rooms] No valid rooms detected. Tip: Run PICK_WALL_LAYERS first or verify drawing units (INSUNITS).");
                return;
            }

            var previewer = new RevitRoomTransientPreviewer();
            bool confirmed = false;
            bool handleOriginal = false;
            bool deleteOriginal = false;

            try
            {
                // إظهار معاينة حية لجميع الغرف والأبواب قبل تأكيد المستخدم!
                previewer.ShowBatchRoomsPreview(extraction.Rooms, extraction.Units);
                ed.UpdateScreen();

                var dlg = new AutoDetectRoomsConfirmDialog(extraction, settings);
                if (AcadApp.ShowModalWindow(dlg) == true)
                {
                    confirmed = true;
                    settings.RoomPrefix = dlg.RoomPrefix;
                    settings.StartNumber = dlg.StartNumber;
                    handleOriginal = dlg.HandleOriginalArchitecture;
                    deleteOriginal = dlg.DeleteOriginalArchitecture;

                    // إعادة الترقيم التسلسلي بالبادئة والرقم الجديدين (مرتّبة من الأعلى للأسفل ثم اليسار لليمين)
                    for (int i = 0; i < extraction.Rooms.Count; i++)
                        extraction.Rooms[i].RoomNumber = settings.FormatNextRoomNumber(i);
                }
            }
            finally
            {
                previewer.Dispose();
                ed.UpdateScreen();
            }

            if (!confirmed) return;

            int createdRooms = 0;
            int affectedOriginal = 0;
            var sharedDoorMarkers = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            var createdProtectedIds = new HashSet<ObjectId>();

            // تثبيت كافة الغرف والأبواب والتاجات (+ العزل/الحذف الاختياري للمعماري الأصلي) داخل Transaction واحدة!
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                RevitRoomPersistenceEngine.EnsureRoomOutputLayers(tr, db);
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (var rm in extraction.Rooms)
                {
                    RevitRoomPersistenceEngine.CommitSingleRoomInTransaction(tr, db, space, rm, extraction.Units, sharedDoorMarkers);
                    if (!rm.BoundaryEntityId.IsNull) createdProtectedIds.Add(rm.BoundaryEntityId);
                    if (!rm.TagEntityId.IsNull) createdProtectedIds.Add(rm.TagEntityId);
                    foreach (var dId in rm.DoorMarkerIds)
                        if (!dId.IsNull) createdProtectedIds.Add(dId);
                    createdRooms++;
                }

                // بوابة الأمان: لا يُلمس المعماري الأصلي إلا عند تأكيد المستخدم ووجود غرفة واحدة صالحة على الأقل
                if (handleOriginal && createdRooms >= 1)
                {
                    affectedOriginal = RevitRoomPersistenceEngine.HandleOriginalArchitectureInTransaction(
                        tr, db, preData.SourceEntityIds, createdProtectedIds, deleteOriginal);
                }

                tr.Commit();
            }

            RevitRoomLiveStore.ReplacePlacedRooms(extraction.Rooms, extraction.Units);
            ed.UpdateScreen();

            string origNote = handleOriginal
                ? (deleteOriginal
                    ? $" | Deleted {affectedOriginal} original entities (1x UNDO restores all)."
                    : $" | Isolated {affectedOriginal} original entities to frozen layer '{RoomBoundaryLayers.OriginalBackup}'.")
                : "";

            ed.WriteMessage(
                $"\n[Auto-Detect Rooms] SUCCESS! Created {createdRooms} Rooms ({extraction.Rooms.Sum(r => r.AreaM2):0.1} m²) & " +
                $"{sharedDoorMarkers.Count} Door marker(s) in a single Transaction (1x UNDO){origNote}");
        }
    }
}
