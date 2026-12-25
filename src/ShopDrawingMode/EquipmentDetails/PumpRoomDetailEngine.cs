// =============================================================================
//  PumpRoomDetailEngine.cs — تفاصيل غرفة المضخات
// =============================================================================
using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacDuctPlugin.ShopDrawingMode.EquipmentDetails
{
    public class PumpRoomDetail
    {
        public string PumpType { get; set; }
        public double FlowLpm { get; set; }
        public double HeadM { get; set; }
        public double PowerKw { get; set; }
        public string SuctionSize { get; set; }
        public string DischargeSize { get; set; }
    }

    public static class PumpRoomDetailEngine
    {
        public static List<PumpRoomDetail> GeneratePumpRoomDetails()
        {
            try
            {
                Document doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return new List<PumpRoomDetail>();
                doc.Editor.WriteMessage("\n[PumpRoom] توليد تفاصيل غرفة المضخات...");
                var details = new List<PumpRoomDetail>
                {
                    new PumpRoomDetail { PumpType = "End Suction", FlowLpm = 500, HeadM = 70, PowerKw = 45, SuctionSize = "DN100", DischargeSize = "DN80" },
                    new PumpRoomDetail { PumpType = "Jockey Pump", FlowLpm = 25, HeadM = 80, PowerKw = 3, SuctionSize = "DN40", DischargeSize = "DN32" }
                };
                doc.Editor.WriteMessage($"\n[PumpRoom] تم توليد {details.Count} مضخة");
                return details;
            }
            catch (Exception ex)
            {
                doc?.Editor?.WriteMessage($"\n[PumpRoom] خطأ: {ex.Message}");
                return new List<PumpRoomDetail>();
            }
        }
    }
}
