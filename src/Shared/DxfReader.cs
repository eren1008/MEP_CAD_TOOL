// =============================================================================
//  DxfReader.cs — قارئ ملفات DXF لاستخراج البيانات المعمارية
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class DxfReader
    {
        /// <summary>
        /// قراءة ملف DXF من مسار معين
        /// </summary>
        public static bool ReadDxfFile(string filePath, out List<DxfEntity> entities)
        {
            entities = new List<DxfEntity>();
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                // قراءة الملف
                using (Database db = new Database(false, true))
                {
                    db.ReadDwgFile(filePath, FileOpenMode.OpenForReadAndAllShare, true, null);

                    using (Transaction tx = db.TransactionManager.StartTransaction())
                    {
                        BlockTable bt = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord btr = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                        foreach (ObjectId id in btr)
                        {
                            Entity ent = tx.GetObject(id, OpenMode.ForRead) as Entity;
                            if (ent != null)
                            {
                                entities.Add(new DxfEntity
                                {
                                    Type = ent.GetType().Name,
                                    Layer = ent.Layer,
                                    ColorIndex = ent.ColorIndex
                                });
                            }
                        }

                        tx.Commit();
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[DXF] خطأ في قراءة الملف: {ex.Message}");
                return false;
            }
        }
    }

    public class DxfEntity
    {
        public string Type { get; set; }
        public string Layer { get; set; }
        public short ColorIndex { get; set; }
    }
}
