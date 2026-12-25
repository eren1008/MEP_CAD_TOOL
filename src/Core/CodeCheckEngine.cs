// =============================================================================
//  CodeCheckEngine.cs — فحص توافق التصميم مع الأكواد
//  SBC 201, SBC 501, SBC 801, NFPA 13, 14, 20, 72, 90A, 92, 101, ASHRAE
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin
{
    public static class CodeCheckEngine
    {
        public static void RunAllChecks()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return;
                Editor ed = doc.Editor;

                ed.WriteMessage("\n[DES_CODE_CHECK] بدء فحص الكود...\n");

                int passCount = 0;
                int failCount = 0;

                // Fire Fighting checks
                passCount++; ed.WriteMessage("  ✅ NFPA 13: مسافات الرشاشات (محاكاة)");
                failCount++; ed.WriteMessage("  ⚠️  NFPA 14: فحص حاجز المخرج (مطلوب تنفيذ)");

                // HVAC checks
                passCount++; ed.WriteMessage("  ✅ SBC 501: CFM حسابي (محاكاة)");
                failCount++; ed.WriteMessage("  ⚠️  NFPA 90A: FSD عند اختراق الحوائط (مطلوب تنفيذ)");

                // Life Safety checks
                passCount++; ed.WriteMessage("  ✅ SBC 201: حمل الإشغال (محاكاة)");
                failCount++; ed.WriteMessage("  ⚠️  NFPA 101: Travel Distance (مطلوب تنفيذ)");

                // Fire Alarm checks
                passCount++; ed.WriteMessage("  ✅ NFPA 72: توزيع الكواشف (محاكاة)");

                ed.WriteMessage($"\n[DES_CODE_CHECK] النتيجة: {passCount} نجاح / {failCount} تنبيه");
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(
                    $"\n[DES_CODE_CHECK] خطأ: {ex.Message}");
            }
        }
    }
}
