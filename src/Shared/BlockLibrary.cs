// =============================================================================
//  BlockLibrary.cs — مكتبة البلوكات القياسية
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class BlockLibrary
    {
        private static readonly Dictionary<string, string> StandardBlocks = new Dictionary<string, string>()
        {
            { "SPRINKLER", " sprinkler_head " },
            { "DUCT-GRILLE", " duct_grille " },
            { "PIPE-VALVE", " pipe_valve " },
            { "FIRE-HYDRANT", " fire_hydrant " },
            { "EXIT-SIGN", " exit_sign " },
            { "SMOKE-DETECTOR", " smoke_detector " }
        };

        /// <summary>
        /// التحقق من وجود بلوك في الرسم
        /// </summary>
        public static bool BlockExists(string blockName)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    return bt.Has(blockName);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// إدراج بلوك في الرسم
        /// </summary>
        public static bool InsertBlock(string blockName, double x, double y, double rotation = 0)
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return false;

                using (Transaction tx = doc.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    if (!bt.Has(blockName))
                    {
                        tx.Commit();
                        return false;
                    }

                    BlockTableRecord btr = (BlockTableRecord)tx.GetObject(bt[blockName], OpenMode.ForRead);

                    BlockReference br = new BlockReference(
                        new Autodesk.AutoCAD.Geometry.Point3d(x, y, 0),
                        btr.ObjectId);
                    br.Rotation = rotation;

                    BlockTableRecord ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    ms.AppendEntity(br);
                    tx.AddNewlyCreatedDBObject(br, true);

                    tx.Commit();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
