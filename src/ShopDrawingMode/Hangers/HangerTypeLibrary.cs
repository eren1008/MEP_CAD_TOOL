// =============================================================================
//  HangerTypeLibrary.cs — مكتبة أنواع الحمّالات
// =============================================================================
using System;
using System.Collections.Generic;

namespace HvacDuctPlugin.ShopDrawingMode.Hangers
{
    public enum HangerType { Trapeze, Clevis, Strap, Wire, Rod, Support }

    public class HangerSpec
    {
        public string Id { get; set; }
        public HangerType Type { get; set; }
        public string DescriptionEn { get; set; }
        public string DescriptionAr { get; set; }
        public double MaxLoadKg { get; set; }
        public string Material { get; set; }
        public string Standard { get; set; }
    }

    public static class HangerTypeLibrary
    {
        public static readonly List<HangerSpec> StandardHangers = new List<HangerSpec>
        {
            new HangerSpec { Id = "HGR-001", Type = HangerType.Trapeze, DescriptionEn = "Trapeze Hanger", DescriptionAr = "حمّالة ترابيز", MaxLoadKg = 50, Material = "Mild Steel", Standard = "NFPA 13" },
            new HangerSpec { Id = "HGR-002", Type = HangerType.Clevis, DescriptionEn = "Clevis Hanger", DescriptionAr = "حمّالة كليفس", MaxLoadKg = 30, Material = "Mild Steel", Standard = "SMACNA" },
            new HangerSpec { Id = "HGR-003", Type = HangerType.Strap, DescriptionEn = "Strap Hanger", DescriptionAr = "حمّالة شريطية", MaxLoadKg = 20, Material = "Galvanized", Standard = "SMACNA" },
            new HangerSpec { Id = "HGR-004", Type = HangerType.Wire, DescriptionEn = "Wire Hanger", DescriptionAr = "حمّالة سلكية", MaxLoadKg = 15, Material = "Galvanized Wire", Standard = "NFPA 13" },
            new HangerSpec { Id = "HGR-005", Type = HangerType.Rod, DescriptionEn = "Threaded Rod", DescriptionAr = "قضيب مبرد", MaxLoadKg = 100, Material = "Mild Steel", Standard = "NFPA 13" },
            new HangerSpec { Id = "HGR-006", Type = HangerType.Support, DescriptionEn = "Pipe Support", DescriptionAr = "دعامة مواسير", MaxLoadKg = 200, Material = "Mild Steel", Standard = "SMACNA" }
        };

        public static HangerSpec GetById(string id)
        {
            return StandardHangers.FirstOrDefault(h => h.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }

        public static HangerSpec GetByType(HangerType type)
        {
            return StandardHangers.FirstOrDefault(h => h.Type == type);
        }
    }
}
