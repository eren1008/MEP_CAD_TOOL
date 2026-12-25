// =============================================================================
//  DesignModeCommands.cs — أوامر وضع التصميم الاستشاري (DES_*)
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.DesignMode
{
    public class DesignModeCommands
    {
        [CommandMethod("DES_FIRE_NETWORK", CommandFlags.Modal)]
        public void DES_FIRE_NETWORK()
        {
            if (!GuardDesignMode("DES_FIRE_NETWORK")) return;
            try { new FireFighting.FireHydraulicNetwork().BuildFullNetwork(); }
            catch (Exception ex) { ed($"\n[DES_FIRE_NETWORK] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_SPRINKLER_LAYOUT", CommandFlags.Modal)]
        public void DES_SPRINKLER_LAYOUT()
        {
            if (!GuardDesignMode("DES_SPRINKLER_LAYOUT")) return;
            try { new FireSprinklerAutoLayout().AutoLayoutSprinklers(); }
            catch (Exception ex) { ed($"\n[DES_SPRINKLER_LAYOUT] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_HYDRAULIC_CALC", CommandFlags.Modal)]
        public void DES_HYDRAULIC_CALC()
        {
            if (!GuardDesignMode("DES_HYDRAULIC_CALC")) return;
            try { new FirePumpCalculatorEngine().CalculatePumpHead(); }
            catch (Exception ex) { ed($"\n[DES_HYDRAULIC_CALC] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_HVAC_LOAD", CommandFlags.Modal)]
        public void DES_HVAC_LOAD()
        {
            if (!GuardDesignMode("DES_HVAC_LOAD")) return;
            try { new HVAC.HvacLoadCalculator().CalculateAllRooms(); }
            catch (Exception ex) { ed($"\n[DES_HVAC_LOAD] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_DIFFUSERS", CommandFlags.Modal)]
        public void DES_DIFFUSERS()
        {
            if (!GuardDesignMode("DES_DIFFUSERS")) return;
            try { new DuctTerminalsAndEquipEngine().PlaceAllDiffusers(); }
            catch (Exception ex) { ed($"\n[DES_DIFFUSERS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_DUCT_ROUTING", CommandFlags.Modal)]
        public void DES_DUCT_ROUTING()
        {
            if (!GuardDesignMode("DES_DUCT_ROUTING")) return;
            try { new DuctRoutingEngine().AutoRouteAllDucts(); }
            catch (Exception ex) { ed($"\n[DES_DUCT_ROUTING] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_OCCUPANT_LOAD", CommandFlags.Modal)]
        public void DES_OCCUPANT_LOAD()
        {
            if (!GuardDesignMode("DES_OCCUPANT_LOAD")) return;
            try { new LifeSafety.OccupantLoadCalculator().CalculateAllRooms(); }
            catch (Exception ex) { ed($"\n[DES_OCCUPANT_LOAD] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_EGRESS_PATHS", CommandFlags.Modal)]
        public void DES_EGRESS_PATHS()
        {
            if (!GuardDesignMode("DES_EGRESS_PATHS")) return;
            try { new LifeSafety.EgressPathCalculator().CalculateAllPaths(); }
            catch (Exception ex) { ed($"\n[DES_EGRESS_PATHS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_FIRE_WALLS", CommandFlags.Modal)]
        public void DES_FIRE_WALLS()
        {
            if (!GuardDesignMode("DES_FIRE_WALLS")) return;
            try { new LifeSafety.FireRatingWallManager().RateAllWalls(); }
            catch (Exception ex) { ed($"\n[DES_FIRE_WALLS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_LS_FULL", CommandFlags.Modal)]
        public void DES_LS_FULL()
        {
            if (!GuardDesignMode("DES_LS_FULL")) return;
            try { new LifeSafetyEngine().RunFullLifeSafetyPlan(); }
            catch (Exception ex) { ed($"\n[DES_LS_FULL] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_DETECTORS", CommandFlags.Modal)]
        public void DES_DETECTORS()
        {
            if (!GuardDesignMode("DES_DETECTORS")) return;
            try { new FireAlarmAndCoEngine().PlaceDetectors(); }
            catch (Exception ex) { ed($"\n[DES_DETECTORS] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_LOOP_ADDRESSING", CommandFlags.Modal)]
        public void DES_LOOP_ADDRESSING()
        {
            if (!GuardDesignMode("DES_LOOP_ADDRESSING")) return;
            try { new FireAlarmAndCoEngine().AddressAllLoops(); }
            catch (Exception ex) { ed($"\n[DES_LOOP_ADDRESSING] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_FA_CABLE", CommandFlags.Modal)]
        public void DES_FA_CABLE()
        {
            if (!GuardDesignMode("DES_FA_CABLE")) return;
            try { new FireAlarmAndCoEngine().RouteCableTrays(); }
            catch (Exception ex) { ed($"\n[DES_FA_CABLE] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_READ_ARCH", CommandFlags.Modal)]
        public void DES_READ_ARCH()
        {
            if (!GuardDesignMode("DES_READ_ARCH")) return;
            try { new ArchPlanScanner().ScanArchitecturalPlan(); }
            catch (Exception ex) { ed($"\n[DES_READ_ARCH] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_ROOM_REVIEW", CommandFlags.Modal)]
        public void DES_ROOM_REVIEW()
        {
            if (!GuardDesignMode("DES_ROOM_REVIEW")) return;
            try { new RevitRoomCommands().ShowRoomReview(); }
            catch (Exception ex) { ed($"\n[DES_ROOM_REVIEW] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_CODE_CHECK", CommandFlags.Modal)]
        public void DES_CODE_CHECK()
        {
            if (!GuardDesignMode("DES_CODE_CHECK")) return;
            try { new CodeCheckEngine().RunAllChecks(); }
            catch (Exception ex) { ed($"\n[DES_CODE_CHECK] خطأ: {ex.Message}"); }
        }

        [CommandMethod("DES_AUTO_DESIGN_ALL", CommandFlags.Modal)]
        public void DES_AUTO_DESIGN_ALL()
        {
            if (!GuardDesignMode("DES_AUTO_DESIGN_ALL")) return;
            try
            {
                ed("\n[DES_AUTO_DESIGN_ALL] بدء التصميم الأوتوماتيكي الكامل...");
                new FireFighting.FireHydraulicNetwork().BuildFullNetwork();
                new HVAC.HvacLoadCalculator().CalculateAllRooms();
                new DuctRoutingEngine().AutoRouteAllDucts();
                new LifeSafety.EgressPathCalculator().CalculateAllPaths();
                new FireAlarmAndCoEngine().PlaceDetectors();
                ed("\n[DES_AUTO_DESIGN_ALL] ✅ اكتمل التصميم الأوتوماتيكي الكامل.");
            }
            catch (Exception ex)
            {
                ed($"\n[DES_AUTO_DESIGN_ALL] خطأ: {ex.Message}");
            }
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

        private static void ed(string msg)
        {
            try { AcadApp.DocumentManager?.MdiActiveDocument?.Editor?.WriteMessage(msg); }
            catch { }
        }
    }
}
