// =============================================================================
//  MepContinueResizeEngine.cs — محرك الاستمرار وتعديل المقاس
//  تحسين من MepFlowDuctContinueEngine — مصمم لوضع الشوب دروينج
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public enum ContinueMode
    {
        ContinueSame = 0,
        ContinueReducer = 1,
        ContinueBranch = 2,
        Resize = 3
    }

    public class ContinueResizeOptions
    {
        public ContinueMode Mode { get; set; } = ContinueMode.ContinueSame;
        public double NewWidthMm { get; set; } = 500;
        public double NewHeightMm { get; set; } = 300;
        public double NewDiameterMm { get; set; } = 300;
        public bool AddReducer { get; set; } = true;
        public ReducerPlanAlign PlanAlign { get; set; } = ReducerPlanAlign.Concentric;
    }

    public class MepContinueResizeEngine
    {
        [CommandMethod("SD_CONTINUE_DUCT")]
        public void ContinueDuct()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_CONTINUE_DUCT");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            // اختيار الصاج الحالي
            var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect duct to continue:" };
            var psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK) return;

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;

                foreach (SelectedObject so in psr.Value)
                {
                    var line = tx.GetForRead<Line>(so.ObjectId);
                    if (line == null) continue;

                    // الاستمرار من نهاية الصاج
                    var pko = new PromptKeywordOptions("\nContinue from [Start/End]:");
                    pko.Keywords.Add("Start"); pko.Keywords.Add("End");
                    pko.Keywords.Default = "End";
                    var pkr = ed.GetKeywords(pko);
                    if (pkr.Status != PromptStatus.OK) return;

                    Point3d fromPt = pkr.StringResult == "Start" ? line.StartPoint : line.EndPoint;
                    Point3d toPt;

                    var ppo = new PromptPointOptions("\nPick continuation point:");
                    var ppr = ed.GetPoint(ppo);
                    if (ppr.Status != PromptStatus.OK) return;
                    toPt = ppr.Value;

                    var newLine = new Line
                    {
                        StartPoint = fromPt,
                        EndPoint = toPt,
                        Layer = line.Layer,
                        Color = line.Color
                    };
                    tx.AddNew(newLine);
                }

                tx.Commit();
            }
        }
    }
}
