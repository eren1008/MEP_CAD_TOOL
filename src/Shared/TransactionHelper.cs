// =============================================================================
//  TransactionHelper.cs — آمن إدارة المعاملات (Transactions) في AutoCAD
//  يغلق المعاملة تلقائياً، يعالج إلغاء المستخدم، ولا يترك المعاملات مفتوحة
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    /// <summary>
    /// نتيجة إدارة المعاملة — يشير إلى نجاح/فشل/إلغاء العملية
    /// </summary>
    public enum TxResult
    {
        Committed,
        CancelledByUser,
        Failed
    }

    /// <summary>
    /// نتيجة العملية داخل المعاملة مع رسالة خطأ اختيارية
    /// </summary>
    public class TxOutcome
    {
        public TxResult Result { get; set; } = TxResult.Failed;
        public string ErrorMessage { get; private set; }
        public bool Success => Result == TxResult.Committed;
        public bool UserCancelled => Result == TxResult.CancelledByUser;

        public TxOutcome() { }

        public TxOutcome(TxResult result, string error = null)
        {
            Result = result;
            ErrorMessage = error ?? "";
        }

        public override string ToString()
        {
            return Result == TxResult.Committed ? "OK"
                 : Result == TxResult.CancelledByUser ? "Cancelled"
                 : $"Failed: {ErrorMessage}";
        }
    }

    /// <summary>
    /// مُساعد آمن لإدارة المعاملات (Transactions)
    /// — يغلق المعاملة تلقائياً حتى في حالة الخطأ أو إلغاء المستخدم
    /// — يمنع تسرب الذاكرة وترك المعاملات المفتوحة
    /// =========================================================================
    /// الاستخدام:
    ///   using (var tx = TxHelper.StartWrite(doc))
    ///   {
    ///       if (!tx.IsValid) return tx.Outcome;
    ///       // ... تعديل الكائنات ...
    ///       tx.Commit();
    ///   } // يُغلق تلقائياً هنا
    /// </summary>
    public sealed class TxHelper : IDisposable
    {
        private readonly Document _doc;
        private readonly Transaction _tx;
        private bool _disposed;
        private bool _committed;

        public bool IsValid => _tx != null && !_disposed;
        public Transaction Transaction => _tx;
        public Document Document => _doc;
        public Database Database => _doc?.Database;
        public TxOutcome Outcome { get; private set; } = new TxOutcome(TxResult.Failed);

        /// <summary>
        /// بدء معاملة كتابة (Read/Write)
        /// </summary>
        public static TxHelper StartWrite(Document doc)
        {
            if (doc == null) return null;
            try
            {
                var tx = doc.Database.TransactionManager.StartTransaction();
                return new TxHelper(doc, tx);
            }
            catch (Exception ex)
            {
                LogError("StartWrite failed", ex);
                return null;
            }
        }

        /// <summary>
        /// بدء معاملة قراءة فقط (Isolate)
        /// </summary>
        public static TxHelper StartRead(Document doc)
        {
            if (doc == null) return null;
            try
            {
                var tx = doc.Database.TransactionManager.StartTransaction();
                return new TxHelper(doc, tx, readOnly: true);
            }
            catch (Exception ex)
            {
                LogError("StartRead failed", ex);
                return null;
            }
        }

        private TxHelper(Document doc, Transaction tx, bool readOnly = false)
        {
            _doc = doc;
            _tx = tx;
            _readOnly = readOnly;
        }

        private readonly bool _readOnly;

        /// <summary>
        /// تأكيد التغييرات (Commit)
        /// </summary>
        public void Commit()
        {
            if (!IsValid || _readOnly) return;
            try
            {
                _tx.Commit();
                _committed = true;
                Outcome = new TxOutcome(TxResult.Committed);
            }
            catch (Exception ex)
            {
                LogError("Commit failed", ex);
                Abort();
                Outcome = new TxOutcome(TxResult.Failed, ex.Message);
            }
        }

        /// <summary>
        /// إلغاء المعاملة (Abort) بدون رسالة خطأ
        /// </summary>
        public void Abort()
        {
            try { _tx?.Abort(); }
            catch { /* صامت */ }
            _disposed = true;
            if (!_committed && Outcome.Result == TxResult.Failed)
                Outcome = new TxOutcome(TxResult.CancelledByUser);
        }

        /// <summary>
        /// إلغاء مع رسالة خطأ
        /// </summary>
        public void Abort(string message)
        {
            try { _tx?.Abort(); }
            catch { /* صامت */ }
            _disposed = true;
            Outcome = new TxOutcome(TxResult.Failed, message);
        }

        /// <summary>
        /// فتح كائن للكتابة مع فحص Null تلقائي
        /// </summary>
        public T GetForWrite<T>(ObjectId id) where T : DBObject
        {
            if (!IsValid || id.IsNull) return null;
            try { return _tx.GetObject(id, OpenMode.ForWrite) as T; }
            catch { return null; }
        }

        /// <summary>
        /// فتح كائن للقراءة مع فحص Null تلقائي
        /// </summary>
        public T GetForRead<T>(ObjectId id) where T : DBObject
        {
            if (!IsValid || id.IsNull) return null;
            try { return _tx.GetObject(id, OpenMode.ForRead) as T; }
            catch { return null; }
        }

        /// <summary>
        /// إضافة كائن جديد إلى مساحة الأسماء
        /// </summary>
        public ObjectId AddNew(Entity obj)
        {
            if (!IsValid || _readOnly || obj == null) return ObjectId.Null;
            try
            {
                var btr = (BlockTableRecord)_tx.GetObject(_doc.Database.CurrentSpaceId, OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(obj);
                _tx.AddNewlyCreatedDBObject(obj, true);
                return id;
            }
            catch (Exception ex)
            {
                LogError("AddNew failed", ex);
                return ObjectId.Null;
            }
        }

        /// <summary>
        /// حذف كائن بأمان
        /// </summary>
        public bool Erase(ObjectId id)
        {
            if (!IsValid || _readOnly || id.IsNull) return false;
            try
            {
                var obj = _tx.GetObject(id, OpenMode.ForWrite) as DBObject;
                if (obj == null) return false;
                obj.Erase();
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// إظهار رسالة خطأ موحدة
        /// </summary>
        private static void LogError(string context, Exception ex)
        {
            try
            {
                var ed = AcadApp.DocumentManager?.MdiActiveDocument?.Editor;
                if (ed != null)
                    ed.WriteMessage($"\n[MEP FLOW TxHelper Error] {context}: {ex.Message}");
            }
            catch { /* صامت */ }
        }

        /// <summary>
        /// التنظيف التلقائي عند انتهاء الـ using
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            try
            {
                if (!_committed && IsValid)
                {
                    try { _tx.Abort(); } catch { /* صامت */ }
                }
            }
            finally
            {
                try { _tx?.Dispose(); } catch { /* صامت */ }
                _disposed = true;
            }
        }
    }

    // =========================================================================
    //  Prompt Status Helper — فحص إلغاء المستخدم
    // =========================================================================
    public static class PromptStatusHelper
    {
        /// <summary>
        /// فحص ما إذا كان المستخدم ألغى العملية
        /// </summary>
        public static bool WasCancelled(this PromptStatus status)
        {
            return status == PromptStatus.Cancel || status == PromptStatus.Error;
        }

        /// <summary>
        /// فحص PromptResult بشكل شامل
        /// </summary>
        public static bool IsCancelled(this PromptResult result)
        {
            return result == null || result.Status.WasCancelled();
        }
    }
}
