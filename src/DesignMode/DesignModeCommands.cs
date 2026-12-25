// =============================================================================
//  DesignModeCommands.cs — أوامر وضع التصميم الاستشاري (DES_*)
//  مربوطة مباشرة بمحركات المشروع الحقيقية (Auto-Fire, Auto-HVAC, Auto-LS, Auto-FA)
// =============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

namespace HvacDuctPlugin.DesignMode
{
    public class DesignModeCommands
    {
        [CommandMethod("DES_FIRE_NETWORK", CommandFlags.Modal)]
        public void DES_FIRE_NETWORK()
        {
            if (!GuardDesignMode("DES_FIRE_NETWORK")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_FIRE_FROM_ARCH"); }
            catch (SysException ex) { WriteMsg($"\n[DES_FIRE_NETWORK] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_SPRINKLER_LAYOUT", CommandFlags.Modal)]
        public void DES_SPRINKLER_LAYOUT()
        {
            if (!GuardDesignMode("DES_SPRINKLER_LAYOUT")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_SPRINKLER_LAYOUT"); }
            catch (SysException ex) { WriteMsg($"\n[DES_SPRINKLER_LAYOUT] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_HYDRAULIC_CALC", CommandFlags.Modal)]
        public void DES_HYDRAULIC_CALC()
        {
            if (!GuardDesignMode("DES_HYDRAULIC_CALC")) return;
            try { SendCommand("FIRE_PUMP_CALC"); }
            catch (SysException ex) { WriteMsg($"\n[DES_HYDRAULIC_CALC] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_HVAC_LOAD", CommandFlags.Modal)]
        public void DES_HVAC_LOAD()
        {
            if (!GuardDesignMode("DES_HVAC_LOAD")) return;
            try
            {
                var roomRes = ArchRoomExtractor.ExtractRoomsFromCurrentDrawing();
                if (roomRes.Rooms.Count > 0)
                {
                    var loadRes = HVAC.HvacLoadCalculator.CalculateLoads(roomRes.Rooms);
                    WriteMsg($"\n[DES_HVAC_LOAD] {loadRes.StatusMessage}");
                    WriteMsg($"\n  Supply: {loadRes.TotalSupplyCfm:0} CFM | Return: {loadRes.TotalReturnCfm:0} CFM | Exhaust: {loadRes.TotalExhaustCfm:0} CFM | Diffusers: {loadRes.TotalDiffusers}");
                }
                else
                {
                    WriteMsg("\n[DES_HVAC_LOAD] لم يتم العثور على غرف مغلقة، جاري تشغيل AUTO_HVAC_FROM_ARCH...");
                    SendCommand("AUTO_HVAC_FROM_ARCH");
                }
            }
            catch (SysException ex) { WriteMsg($"\n[DES_HVAC_LOAD] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_DIFFUSERS", CommandFlags.Modal)]
        public void DES_DIFFUSERS()
        {
            if (!GuardDesignMode("DES_DIFFUSERS")) return;
            try { SendCommand("INSERT_CEILING_DIFF"); }
            catch (SysException ex) { WriteMsg($"\n[DES_DIFFUSERS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_DUCT_ROUTING", CommandFlags.Modal)]
        public void DES_DUCT_ROUTING()
        {
            if (!GuardDesignMode("DES_DUCT_ROUTING")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_DUCT_DESIGN"); }
            catch (SysException ex) { WriteMsg($"\n[DES_DUCT_ROUTING] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_OCCUPANT_LOAD", CommandFlags.Modal)]
        public void DES_OCCUPANT_LOAD()
        {
            if (!GuardDesignMode("DES_OCCUPANT_LOAD")) return;
            try
            {
                var roomRes = ArchRoomExtractor.ExtractRoomsFromCurrentDrawing();
                if (roomRes.Rooms.Count > 0)
                {
                    var summary = LifeSafety.OccupantLoadCalculator.CalculateForAllRooms(roomRes.Rooms);
                    WriteMsg($"\n[DES_OCCUPANT_LOAD] {summary.StatusMessage}");
                    foreach (var r in summary.Rooms)
                        WriteMsg($"\n  • {r.RoomId} ({r.RoomName}): {r.AreaSqm:0.0} m² → {r.OccupantCount} شخص | عرض مخرج: {r.RequiredEgressWidthMm:0} mm | مخارج: {r.RequiredExits}");
                }
                else
                {
                    SendCommand("LS_OCCUPANT_LOAD");
                }
            }
            catch (SysException ex) { WriteMsg($"\n[DES_OCCUPANT_LOAD] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_EGRESS_PATHS", CommandFlags.Modal)]
        public void DES_EGRESS_PATHS()
        {
            if (!GuardDesignMode("DES_EGRESS_PATHS")) return;
            try { SendCommand("LS_TRAVEL_DISTANCE"); }
            catch (SysException ex) { WriteMsg($"\n[DES_EGRESS_PATHS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_FIRE_WALLS", CommandFlags.Modal)]
        public void DES_FIRE_WALLS()
        {
            if (!GuardDesignMode("DES_FIRE_WALLS")) return;
            try { SendCommand("LS_FIRE_WALL"); }
            catch (SysException ex) { WriteMsg($"\n[DES_FIRE_WALLS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_LS_FULL", CommandFlags.Modal)]
        public void DES_LS_FULL()
        {
            if (!GuardDesignMode("DES_LS_FULL")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_LS_FROM_ARCH"); }
            catch (SysException ex) { WriteMsg($"\n[DES_LS_FULL] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_DETECTORS", CommandFlags.Modal)]
        public void DES_DETECTORS()
        {
            if (!GuardDesignMode("DES_DETECTORS")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_FA_FROM_ARCH"); }
            catch (SysException ex) { WriteMsg($"\n[DES_DETECTORS] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_LOOP_ADDRESSING", CommandFlags.Modal)]
        public void DES_LOOP_ADDRESSING()
        {
            if (!GuardDesignMode("DES_LOOP_ADDRESSING")) return;
            AutoDesignGate.Open();
            try { SendCommand("AUTO_FIRE_ALARM"); }
            catch (SysException ex) { WriteMsg($"\n[DES_LOOP_ADDRESSING] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        [CommandMethod("DES_FA_CABLE", CommandFlags.Modal)]
        public void DES_FA_CABLE()
        {
            if (!GuardDesignMode("DES_FA_CABLE")) return;
            try { SendCommand("DRAW_FA_CABLE"); }
            catch (SysException ex) { WriteMsg($"\n[DES_FA_CABLE] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_READ_ARCH", CommandFlags.Modal)]
        public void DES_READ_ARCH()
        {
            if (!GuardDesignMode("DES_READ_ARCH")) return;
            try { SendCommand("SCAN_ARCH_PLAN"); }
            catch (SysException ex) { WriteMsg($"\n[DES_READ_ARCH] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_ROOM_REVIEW", CommandFlags.Modal)]
        public void DES_ROOM_REVIEW()
        {
            if (!GuardDesignMode("DES_ROOM_REVIEW")) return;
            try
            {
                var roomRes = ArchRoomExtractor.ExtractRoomsFromCurrentDrawing();
                if (roomRes.Rooms.Count > 0)
                {
                    var dlg = new RoomReviewDialog(roomRes);
                    AcadApp.ShowModalWindow(dlg);
                }
                else
                {
                    WriteMsg("\n[DES_ROOM_REVIEW] لا توجد غرف مغلقة مستخرجة، جاري تشغيل AUTO_DETECT_ROOMS...");
                    SendCommand("AUTO_DETECT_ROOMS");
                }
            }
            catch (SysException ex) { WriteMsg($"\n[DES_ROOM_REVIEW] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_CODE_CHECK", CommandFlags.Modal)]
        public void DES_CODE_CHECK()
        {
            if (!GuardDesignMode("DES_CODE_CHECK")) return;
            try { CodeCheckEngine.RunAllChecks(); }
            catch (SysException ex) { WriteMsg($"\n[DES_CODE_CHECK] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_AUTO_DESIGN_ALL", CommandFlags.Modal)]
        public void DES_AUTO_DESIGN_ALL()
        {
            if (!GuardDesignMode("DES_AUTO_DESIGN_ALL")) return;
            AutoDesignGate.Open();
            try
            {
                WriteMsg("\n[DES_AUTO_DESIGN_ALL] تشغيل حزمة التصميم الأوتوماتيكي الكاملة من المعماري...");
                SendCommand("AI_REBUILD_AND_AUTODESIGN");
            }
            catch (SysException ex) { WriteMsg($"\n[DES_AUTO_DESIGN_ALL] خطأ: {ex.Message}"); }
            finally { AutoDesignGate.Close(); }
        }

        private static bool GuardDesignMode(string commandName)
        {
            try
            {
                if (!LicenseGuard.EnsureAuthorized()) return false;
                if (!WorkspaceModeManager.IsDesignMode())
                {
                    WorkspaceModeManager.GuardBlockedCommand(commandName);
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        private static void SendCommand(string cmd)
        {
            Document doc = AcadApp.DocumentManager?.MdiActiveDocument;
            if (doc != null) doc.SendStringToExecute("\x03\x03" + cmd + " ", true, false, true);
        }

        private static void WriteMsg(string msg)
        {
            try { AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(msg); }
            catch { }
        }
    }

    public static class CodeCheckEngine
    {
        public static void RunAllChecks()
        {
            Document doc = AcadApp.DocumentManager?.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            try
            {
                ed.WriteMessage("\n============================================================");
                ed.WriteMessage("\n[DES_CODE_CHECK] فحص حقيقي للوحة الحالية وفق SBC 201 / 501 / 801 و NFPA");
                ed.WriteMessage("\n============================================================");

                var dxfData = ArchDxfReader.ReadFromActiveDocument();
                var roomRes = ArchRoomExtractor.ExtractRooms(dxfData);
                var doorRes = ArchDoorExtractor.ExtractDoors(dxfData, roomRes);
                var colRes = ArchColumnDetector.DetectColumns(dxfData);

                int passCount = 0;
                int warnCount = 0;

                ed.WriteMessage($"\n  [المعماري] الغرف المستخرجة: {roomRes.Rooms.Count} | الأبواب: {doorRes.DetectedCount} | الأعمدة: {colRes.DetectedCount}");

                if (roomRes.Rooms.Count == 0)
                {
                    warnCount++;
                    ed.WriteMessage("\n  ⚠️  لم يتم العثور على غرف مغلقة (Closed Polylines). استخدم SCAN_ARCH_PLAN أو AUTO_DETECT_ROOMS أولاً.");
                }
                else
                {
                    var occSummary = LifeSafety.OccupantLoadCalculator.CalculateForAllRooms(roomRes.Rooms);
                    if (occSummary.IsCompliant) { passCount++; ed.WriteMessage($"\n  ✅ SBC 201 (الإشغال): {occSummary.TotalOccupantLoad} شخص | إجمالي المساحة {occSummary.TotalAreaSqm:0.0} m²"); }
                    else { warnCount++; ed.WriteMessage($"\n  ⚠️  SBC 201 (الإشغال): {occSummary.StatusMessage}"); }

                    var hvacRes = HVAC.HvacLoadCalculator.CalculateLoads(roomRes.Rooms);
                    if (hvacRes.TotalSupplyCfm > 0) { passCount++; ed.WriteMessage($"\n  ✅ SBC 501 (التكييف): Supply {hvacRes.TotalSupplyCfm:0} CFM | Exhaust {hvacRes.TotalExhaustCfm:0} CFM | Diffusers {hvacRes.TotalDiffusers}"); }
                    else { warnCount++; ed.WriteMessage("\n  ⚠️  SBC 501 (التكييف): تعذر حساب أحمال الهواء للغرف."); }

                    var egressRes = LifeSafety.EgressPathCalculator.CalculateEgress(roomRes.Rooms, doorRes.Doors, colRes.Columns);
                    if (egressRes.NonCompliantCount == 0) { passCount++; ed.WriteMessage($"\n  ✅ NFPA 101 (مسارات الهروب): أطول مسافة {egressRes.MaxTravelDistanceMm / 1000.0:0.0} m (متوافق)"); }
                    else { warnCount++; ed.WriteMessage($"\n  ⚠️  NFPA 101 (مسارات الهروب): {egressRes.NonCompliantCount} مسار يتجاوز الحد المسموح ({egressRes.MaxTravelDistanceMm / 1000.0:0.0} m)"); }

                    var fwRes = LifeSafety.FireRatingWallManager.ManageFireWalls(roomRes.Rooms, doorRes.Doors, colRes.Columns);
                    if (fwRes.NonCompliantWallCount == 0 && fwRes.AllDoors.All(d => d.IsCompliant))
                    {
                        passCount++;
                        ed.WriteMessage($"\n  ✅ SBC 201 (حواجز الحريق): {fwRes.Walls.Count} حاجز | {fwRes.AllDoors.Count} باب متوافق.");
                    }
                    else
                    {
                        warnCount++;
                        ed.WriteMessage($"\n  ⚠️  SBC 201 (حواجز الحريق): {fwRes.AllDoors.Count(d => !d.IsCompliant)} باب يحتاج مراجعة عرض أو Panic Hardware.");
                    }
                }

                var layerNames = new HashSet<string>(dxfData.Layers.Keys, StringComparer.OrdinalIgnoreCase);
                bool hasFire = layerNames.Any(l => l.ToUpperInvariant().Contains("FIRE") || l.ToUpperInvariant().Contains("SPK"));
                bool hasDuct = layerNames.Any(l => l.ToUpperInvariant().Contains("DUCT") || l.ToUpperInvariant().Contains("HVAC"));
                bool hasFa = layerNames.Any(l => l.ToUpperInvariant().Contains("FA") || l.ToUpperInvariant().Contains("ALARM"));

                if (hasFire) { passCount++; ed.WriteMessage("\n  ✅ NFPA 13: توجد طبقات مكافحة حريق في اللوحة."); }
                else { warnCount++; ed.WriteMessage("\n  ⚠️  NFPA 13: لا توجد طبقات مكافحة حريق مرسومة بعد."); }

                if (hasDuct) { passCount++; ed.WriteMessage("\n  ✅ NFPA 90A / SMACNA: توجد طبقات صاج تكييف في اللوحة."); }
                else { warnCount++; ed.WriteMessage("\n  ⚠️  NFPA 90A / SMACNA: لا توجد طبقات صاج تكييف مرسومة بعد."); }

                if (hasFa) { passCount++; ed.WriteMessage("\n  ✅ NFPA 72: توجد طبقات إنذار حريق في اللوحة."); }
                else { warnCount++; ed.WriteMessage("\n  ⚠️  NFPA 72: لا توجد طبقات إنذار حريق مرسومة بعد."); }

                ed.WriteMessage("\n------------------------------------------------------------");
                ed.WriteMessage($"\n[DES_CODE_CHECK] النتيجة النهائية: {passCount} متوافق ✅ | {warnCount} ملاحظة ⚠️\n");
            }
            catch (SysException ex)
            {
                ed.WriteMessage($"\n[DES_CODE_CHECK] خطأ أثناء الفحص: {ex.Message}");
            }
        }
    }
}
