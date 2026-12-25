// =============================================================================
//  MepSmartTapBranch.cs — أدوات التفرع الذكية (Tap & Branch)
//  إنشاء فرع من صاج/مواسير موجود مع Fitings تلقائية
// =============================================================================
using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacDuctPlugin.ShopDrawingMode.PipeShop;

using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.SmartEdit
{
    public enum TapBranchMode
    {
        TeeTakeoff = 0,
        SideBranch = 1,
        ReducingBranch = 2
    }

    public class TapBranchOptions
    {
        public TapBranchMode Mode { get; set; } = TapBranchMode.TeeTakeoff;
        public double MainDiameterMm { get; set; } = 100;
        public double BranchDiameterMm { get; set; } = 50;
        public double BranchLengthMm { get; set; } = 1000.0;
        public double BranchAngleDeg { get; set; } = 90.0;
    }

    public class MepSmartTapBranch
    {
        [CommandMethod("SD_TAP_BRANCH")]
        public void CreateTapBranch()
        {
            if (!LicenseGuard.EnsureAuthorized()) return;
            if (!WorkspaceModeManager.IsShopDrawingMode())
            {
                WorkspaceModeManager.GuardBlockedCommand("SD_TAP_BRANCH");
                return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect main pipe/duct:" };
            var psr = ed.GetSelection(pso);
            if (psr.Status != PromptStatus.OK) return;

            using (var tx = TxHelper.StartWrite(doc))
            {
                if (!tx.IsValid) return;

                foreach (SelectedObject so in psr.Value)
                {
                    var line = tx.GetForRead<Line>(so.ObjectId);
                    if (line == null) continue;

                    // Pick point on main
                    var ppo = new PromptPointOptions("\nPick tap point on pipe:");
                    ppo.BasePoint = line.StartPoint;
                    ppo.UseBasePoint = true;
                    var ppr = ed.GetPoint(ppo);
                    if (ppr.Status != PromptStatus.OK) return;

                    Point3d tapPt = ppr.Value;
                    var tee = PipeFittingLibrary.CreateTeeEqual(100, tapPt);
                    var branchLine = new Line
                    {
                        StartPoint = tapPt,
                        EndPoint = tapPt + Vector3d.YAxis * 1000,
                        Layer = line.Layer
                    };
                    tx.AddNew(branchLine);
                }

                tx.Commit();
            }
        }
    }
}
