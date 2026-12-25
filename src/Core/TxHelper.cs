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
    }
}
