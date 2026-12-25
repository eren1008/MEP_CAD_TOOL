// =============================================================================
//  TxHelper.cs — مساعد آمن للمعاملات (Transactions)
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class TxHelper
    {
        /// <summary>
        /// فتح معاملة بأمان مع معالجة إلغاء المستخدم
        /// </summary>
        public static bool Open(Document doc, string transactionName, out Transaction tx)
        {
            tx = null;
            try
            {
                if (doc == null) return false;
                tx = doc.TransactionManager.StartTransaction();
                tx.CommandLineHint = transactionName;
                return true;
            }
            catch (Exception ex)
            {
                doc.Editor.WriteMessage($"\n[TxHelper] خطأ في فتح المعاملة: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// إنهاء المعاملة بأمان
        /// </summary>
        public static void Commit(Transaction tx)
        {
            try
            {
                tx?.Commit();
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[TxHelper] خطأ في حفظ المعاملة: {ex.Message}");
            }
        }

        /// <summary>
        /// Dispose آمن للمعاملة
        /// </summary>
        public static void Dispose(Transaction tx)
        {
            try
            {
                tx?.Dispose();
            }
            catch { /* صامت */ }
        }
    
        public sealed class WriteScope : System.IDisposable
        {
            public Transaction Transaction { get; }
            public Database Database { get; }
            private readonly BlockTableRecord _space;
            private bool _committed;

            public WriteScope(Document doc)
            {
                Database = doc.Database;
                Transaction = Database.TransactionManager.StartTransaction();
                _space = (BlockTableRecord)Transaction.GetObject(Database.CurrentSpaceId, OpenMode.ForWrite);
            }

            public ObjectId AddNew(Entity ent)
            {
                if (ent == null) return ObjectId.Null;
                ObjectId id = _space.AppendEntity(ent);
                Transaction.AddNewlyCreatedDBObject(ent, true);
                return id;
            }

            public void Commit()
            {
                if (!_committed)
                {
                    Transaction.Commit();
                    _committed = true;
                }
            }

            public void Dispose()
            {
                if (Transaction != null) Transaction.Dispose();
            }
        }

        public static WriteScope StartWrite(Document doc)
        {
            return new WriteScope(doc);
        }
}
}
