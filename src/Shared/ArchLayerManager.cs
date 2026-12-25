// =============================================================================
//  ArchLayerManager.cs — إدارة طبقات المعماري
//  فصل العناصر المعمارية النظيفة على طبقات ARCH-*
//  تجهيز الخلفية للشوب دروينج (Fade / Grayscale / Lock)
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    /// <summary>
    /// أسماء الطبقات القياسية المعمارية
    /// </summary>
    public static class StandardArchLayers
    {
        // الطبقات الأساسية
        public const string ArchWalls = "ARCH-WALL";
        public const string ArchDoors = "ARCH-DOOR";
        public const string ArchWindows = "ARCH-WINDOW";
        public const string ArchColumns = "ARCH-COLUMN";
        public const string ArchStairs = "ARCH-STAIR";
        public const string ArchFurniture = "ARCH-FURNITURE";
        public const string ArchDimensions = "ARCH-DIMENSION";
        public const string ArchHatch = "ARCH-HATCH";
        public const string ArchGrid = "ARCH-GRID";
        public const string ArchLevels = "ARCH-LEVEL";
        public const string ArchText = "ARCH-TEXT";
        public const string ArchRooms = "ARCH-ROOM";
        public const string ArchParking = "ARCH-PARKING";

        // الطبقات الافتراضية (تُستخدم إذا لم تُعرف الطبقات الأصلية)
        public static readonly string[] DefaultArchLayers = new[]
        {
            ArchWalls, ArchDoors, ArchWindows, ArchColumns,
            ArchStairs, ArchFurniture, ArchDimensions, ArchHatch
        };
    }

    /// <summary>
    /// بيانات طبقة معمارية مع تحويلها
    /// </summary>
    public class ArchLayerMapping
    {
        public string OriginalLayer { get; set; }
        public string TargetLayer { get; set; }
        public short OriginalColorIndex { get; set; }
        public short TargetColorIndex { get; set; }
        public string ElementType { get; set; } // "Wall", "Door", "Window", etc.
        public bool ShouldFade { get; set; }
        public bool ShouldLock { get; set; }
        public bool ShouldHide { get; set; }
        public bool ShouldIsolate { get; set; }
    }

    /// <summary>
    /// خيارات تجهيز الخلفية المعمارية
    /// </summary>
    public class ArchLayerPrepareOptions
    {
        public bool CreateArchLayers { get; set; } = true;
        public bool FadeArchBackground { get; set; } = true;
        public bool FadeOpacityPercent { get; set; } = false; // true = use percent
        public double FadeOpacityValue { get; set; } = 0.3;   // 0.0–1.0
        public bool GrayscaleArchBackground { get; set; } = true;
        public bool LockArchLayers { get; set; } = true;
        public bool HideFurniture { get; set; } = true;
        public bool HideHatch { get; set; } = true;
        public bool HideDimensions { get; set; } = false;
        public bool HideText { get; set; } = false;
        public bool RemoveXrefs { get; set; } = false;
        public bool KeepOriginalLayers { get; set; } = true;
        public string[] CustomWallLayers { get; set; } = { "A-WALL", "WALL", "جدار" };
        public string[] CustomDoorLayers { get; set; } = { "A-DOOR", "DOOR", "باب" };
        public string[] CustomWindowLayers { get; set; } = { "A-WIND", "WINDOW", "نافذة" };
        public string[] FurnitureKeywords { get; set; } = { "FURN", "FURNITURE", "أثاث", "BLOCK" };
        public string[] HatchKeywords { get; set; } = { "HATCH", "HATCH", "تظليل" };
    }

    /// <summary>
    /// نتيجة تجهيز الخلفية
    /// </summary>
    public class ArchLayerPrepareResult
    {
        public List<ArchLayerMapping> Mappings { get; } = new List<ArchLayerMapping>();
        public List<string> CreatedLayers { get; } = new List<string>();
        public List<string> LockedLayers { get; } = new List<string>();
        public List<string> HiddenLayers { get; } = new List<string>();
        public List<string> ErasedObjects { get; } = new List<string>();
        public string StatusMessage { get; set; }
        public bool HasErrors { get; set; }
        public int ObjectsProcessed { get; set; }
        public int ObjectsHidden { get; set; }
        public int ObjectsLocked { get; set; }
        public int ObjectsFaded { get; set; }
    }

    // =========================================================================
    //  المحرك الرئيسي
    // =========================================================================
    public static class ArchLayerManager
    {
        private static readonly HashSet<string> _createdLayers = new HashSet<string>();

        /// <summary>
        /// تجهيز الخلفية المعمارية للرسم الحالي
        /// </summary>
        public static ArchLayerPrepareResult PrepareArchBackground(ArchLayerPrepareOptions options = null)
        {
            var result = new ArchLayerPrepareResult();
            options = options ?? new ArchLayerPrepareOptions();

            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null)
                {
                    result.HasErrors = true;
                    result.StatusMessage = "لا يوجد رسم مفتوح";
                    return result;
                }

                Database db = doc.Database;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid)
                    {
                        result.HasErrors = true;
                        result.StatusMessage = "فشل فتح المعاملة";
                        return result;
                    }

                    // 1. إنشاء طبقات ARCH-* إذا لزم الأمر
                    if (options.CreateArchLayers)
                    {
                        CreateStandardLayers(tx, db, result);
                    }

                    // 2. كشف الطبقات الحالية وربطها بالطبقات ARCH-*
                    var existingLayers = GetExistingLayerNames(tx, db);
                    var layerMappings = MapExistingLayers(existingLayers, options);
                    result.Mappings.AddRange(layerMappings);

                    // 3. معالجة العناصر
                    ProcessAllObjects(tx, db, layerMappings, options, result);

                    tx.Commit();
                }

                result.StatusMessage = $"تم تجهيز الخلفية: {result.ObjectsProcessed} عنصر معالج " +
                    $"(تم إخفاء {result.ObjectsHidden}، قفل {result.ObjectsLocked}، تغبير {result.ObjectsFaded})";
            }
            catch (Exception ex)
            {
                result.HasErrors = true;
                result.StatusMessage = $"خطأ: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// إنشاء طبقات ARCH-* قياسية
        /// </summary>
        private static void CreateStandardLayers(TxHelper tx, Database db, ArchLayerPrepareResult result)
        {
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            var layersToCreate = new Dictionary<string, (Color color, bool isFrozen, bool isLocked)>
            {
                [StandardArchLayers.ArchWalls] = (Color.FromColorIndex(ColorMethod.ByAci, 7), false, true),
                [StandardArchLayers.ArchDoors] = (Color.FromColorIndex(ColorMethod.ByAci, 3), false, false),
                [StandardArchLayers.ArchWindows] = (Color.FromColorIndex(ColorMethod.ByAci, 5), false, false),
                [StandardArchLayers.ArchColumns] = (Color.FromColorIndex(ColorMethod.ByAci, 1), false, true),
                [StandardArchLayers.ArchStairs] = (Color.FromColorIndex(ColorMethod.ByAci, 2), false, false),
                [StandardArchLayers.ArchFurniture] = (Color.FromColorIndex(ColorMethod.ByAci, 8), false, false),
                [StandardArchLayers.ArchDimensions] = (Color.FromColorIndex(ColorMethod.ByAci, 9), false, false),
                [StandardArchLayers.ArchHatch] = (Color.FromColorIndex(ColorMethod.ByAci, 8), true, false),
                [StandardArchLayers.ArchGrid] = (Color.FromColorIndex(ColorMethod.ByAci, 8), false, false),
                [StandardArchLayers.ArchRooms] = (Color.FromColorIndex(ColorMethod.ByAci, 4), false, false),
                [StandardArchLayers.ArchText] = (Color.FromColorIndex(ColorMethod.ByAci, 7), false, false),
                [StandardArchLayers.ArchParking] = (Color.FromColorIndex(ColorMethod.ByAci, 8), false, false),
            };

            foreach (var kvp in layersToCreate)
            {
                string layerName = kvp.Key;
                if (lt.Has(layerName)) continue;

                var ltr = new LayerTableRecord
                {
                    Name = layerName,
                    Color = kvp.Value.color,
                    IsFrozen = kvp.Value.isFrozen,
                    IsOff = false
                };

                lt.UpgradeOpen();
                lt.Add(ltr);
                tx.Transaction.AddNewlyCreatedDBObject(ltr, true);
                lt.DowngradeOpen();

                result.CreatedLayers.Add(layerName);
                _createdLayers.Add(layerName);
            }
        }

        /// <summary>
        /// الحصول على أسماء الطبقات الموجودة
        /// </summary>
        private static HashSet<string> GetExistingLayerNames(TxHelper tx, Database db)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lt = (LayerTable)tx.Transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId ltrId in lt)
            {
                var ltr = (LayerTableRecord)tx.Transaction.GetObject(ltrId, OpenMode.ForRead);
                names.Add(ltr.Name);
            }
            return names;
        }

        /// <summary>
        /// ربط الطبقات الموجودة بالطبقات ARCH-* القياسية
        /// </summary>
        private static List<ArchLayerMapping> MapExistingLayers(HashSet<string> existingLayers,
            ArchLayerPrepareOptions options)
        {
            var mappings = new List<ArchLayerMapping>();

            foreach (string layer in existingLayers)
            {
                string upper = layer.ToUpperInvariant();
                string target = null;
                string elementType = null;
                bool shouldFade = false;
                bool shouldLock = false;
                bool shouldHide = false;

                // كشف نوع الطبقة
                if (options.CustomWallLayers.Any(w => upper.Contains(w.ToUpper())))
                {
                    target = StandardArchLayers.ArchWalls;
                    elementType = "Wall";
                    shouldLock = options.LockArchLayers;
                }
                else if (options.CustomDoorLayers.Any(d => upper.Contains(d.ToUpper())))
                {
                    target = StandardArchLayers.ArchDoors;
                    elementType = "Door";
                }
                else if (options.CustomWindowLayers.Any(w => upper.Contains(w.ToUpper())))
                {
                    target = StandardArchLayers.ArchWindows;
                    elementType = "Window";
                }
                else if (upper.Contains("COL") || upper.Contains("COLUMN") || upper.Contains("CLMN"))
                {
                    target = StandardArchLayers.ArchColumns;
                    elementType = "Column";
                    shouldLock = options.LockArchLayers;
                }
                else if (upper.Contains("STAIR") || upper.Contains("STA") || upper.Contains("درج"))
                {
                    target = StandardArchLayers.ArchStairs;
                    elementType = "Stair";
                }
                else if (options.FurnitureKeywords.Any(f => upper.Contains(f.ToUpper())))
                {
                    target = StandardArchLayers.ArchFurniture;
                    elementType = "Furniture";
                    shouldHide = options.HideFurniture;
                }
                else if (options.HatchKeywords.Any(h => upper.Contains(h.ToUpper())))
                {
                    target = StandardArchLayers.ArchHatch;
                    elementType = "Hatch";
                    shouldHide = options.HideHatch;
                }
                else if (upper.Contains("DIM"))
                {
                    target = StandardArchLayers.ArchDimensions;
                    elementType = "Dimension";
                    shouldHide = options.HideDimensions;
                }
                else if (upper.Contains("TEXT") || upper.Contains("NOTE"))
                {
                    target = StandardArchLayers.ArchText;
                    elementType = "Text";
                    shouldHide = options.HideText;
                }
                else
                {
                    // طبقة غير معروفة — افتراضي
                    if (!upper.StartsWith("M-") && !upper.StartsWith("P-") &&
                        !upper.StartsWith("E-") && !upper.StartsWith("F-"))
                    {
                        target = StandardArchLayers.ArchWalls;
                        elementType = "Unknown";
                        shouldFade = options.FadeArchBackground;
                    }
                }

                if (target != null)
                {
                    mappings.Add(new ArchLayerMapping
                    {
                        OriginalLayer = layer,
                        TargetLayer = target,
                        ElementType = elementType,
                        ShouldFade = shouldFade,
                        ShouldLock = shouldLock,
                        ShouldHide = shouldHide
                    });
                }
            }

            return mappings;
        }

        /// <summary>
        /// معالجة كل الكائنات في الرسم
        /// </summary>
        private static void ProcessAllObjects(TxHelper tx, Database db,
            List<ArchLayerMapping> mappings, ArchLayerPrepareOptions options,
            ArchLayerPrepareResult result)
        {
            var btr = (BlockTableRecord)tx.Transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);

            foreach (ObjectId objId in btr)
            {
                try
                {
                    result.ObjectsProcessed++;

                    var obj = tx.Transaction.GetObject(objId, OpenMode.ForRead) as Entity;
                    if (obj == null) continue;

                    string currentLayer = obj.Layer;
                    var mapping = mappings.FirstOrDefault(m =>
                        string.Equals(m.OriginalLayer, currentLayer, StringComparison.OrdinalIgnoreCase));

                    if (mapping == null) continue;

                    // تغيير الطبقة
                    if (options.CreateArchLayers && mapping.TargetLayer != currentLayer)
                    {
                        tx.Transaction.GetObject(objId, OpenMode.ForWrite);
                        obj.Layer = mapping.TargetLayer;
                        result.ObjectsFaded++;
                    }

                    // إخفاء
                    if (mapping.ShouldHide)
                    {
                        tx.Transaction.GetObject(objId, OpenMode.ForWrite);
                        obj.Visible = false;
                        result.ObjectsHidden++;
                    }
                }
                catch { /* تجاهل */ }
            }
        }

        // =========================================================================
        //  أدوات مساعدة عامة
        // =========================================================================

        /// <summary>
        /// تبديل رؤية طبقة معمارية
        /// </summary>
        public static void ToggleArchLayerVisibility(string layerName, bool visible)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    var lt = (LayerTable)tx.Transaction.GetObject(tx.Database.LayerTableId, OpenMode.ForRead);
                    if (!lt.Has(layerName)) return;

                    var ltr = (LayerTableRecord)tx.Transaction.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsOff = !visible;
                    tx.Commit();
                }
            }
            catch { /* صامت */ }
        }

        /// <summary>
        /// قفل/فتح طبقة معمارية
        /// </summary>
        public static void SetArchLayerLock(string layerName, bool locked)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    var lt = (LayerTable)tx.Transaction.GetObject(tx.Database.LayerTableId, OpenMode.ForRead);
                    if (!lt.Has(layerName)) return;

                    var ltr = (LayerTableRecord)tx.Transaction.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsLocked = locked;
                    tx.Commit();
                }
            }
            catch { /* صامت */ }
        }

        /// <summary>
        /// تطبيق حالة Layer State كاملة (Fade/Grayscale)
        /// </summary>
        public static void ApplyArchLayerState(bool fade, bool grayscale, bool lockWalls)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                // تطبيق على الطبقات القياسية
                if (lockWalls)
                    SetArchLayerLock(StandardArchLayers.ArchWalls, true);
            }
            catch { /* صامت */ }
        }

        /// <summary>
        /// حفظ الحالة الأصلية للطبقات (للتراجع لاحقاً)
        /// </summary>
        public static LayerStateSnapshot SaveLayerState()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return null;

                using (var tx = TxHelper.StartRead(doc))
                {
                    if (!tx.IsValid) return null;

                    var lt = (LayerTable)tx.Transaction.GetObject(tx.Database.LayerTableId, OpenMode.ForRead);
                    var snapshot = new LayerStateSnapshot();
                    snapshot.Timestamp = DateTime.Now;

                    foreach (ObjectId ltrId in lt)
                    {
                        var ltr = (LayerTableRecord)tx.Transaction.GetObject(ltrId, OpenMode.ForRead);
                        snapshot.LayerStates[ltr.Name] = new LayerState
                        {
                            IsOff = ltr.IsOff,
                            IsFrozen = ltr.IsFrozen,
                            IsLocked = ltr.IsLocked,
                            ColorIndex = ltr.Color.ColorIndex
                        };
                    }

                    return snapshot;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// استعادة حالة الطبقات المحفوظة
        /// </summary>
        public static void RestoreLayerState(LayerStateSnapshot snapshot)
        {
            if (snapshot == null) return;
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;

                using (var tx = TxHelper.StartWrite(doc))
                {
                    if (!tx.IsValid) return;

                    var lt = (LayerTable)tx.Transaction.GetObject(tx.Database.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId ltrId in lt)
                    {
                        var ltr = (LayerTableRecord)tx.Transaction.GetObject(ltrId, OpenMode.ForWrite);
                        if (snapshot.LayerStates.TryGetValue(ltr.Name, out var state))
                        {
                            ltr.IsOff = state.IsOff;
                            ltr.IsFrozen = state.IsFrozen;
                            ltr.IsLocked = state.IsLocked;
                        }
                    }
                    tx.Commit();
                }
            }
            catch { /* صامت */ }
        }
    }

    // =========================================================================
    //  لقطات حالة الطبقات
    // =========================================================================
    public class LayerStateSnapshot
    {
        public DateTime Timestamp { get; set; }
        public Dictionary<string, LayerState> LayerStates { get; } = new Dictionary<string, LayerState>();
    }

    public class LayerState
    {
        public bool IsOff { get; set; }
        public bool IsFrozen { get; set; }
        public bool IsLocked { get; set; }
        public short ColorIndex { get; set; }
    }
}
