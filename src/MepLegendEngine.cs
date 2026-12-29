using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using DbPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace HvacDuctPlugin
{
    public enum LegendSection
    {
        HVAC,
        Piping,
        FireFighting,
        FireAlarm,
        CoSystem,
        LifeSafety,
        All
    }

    public class LegendRowItem
    {
        public string SectionTitle { get; set; }
        public string SymbolKey { get; set; }
        public short SymbolColor { get; set; }
        public string Description { get; set; }
        public string SizesText { get; set; }
        public string QtyText { get; set; }
    }

    /// <summary>
    /// محرك مسح اللوحة (XData) وتوليد جداول الـ Legend بالرموز والأحجام والكميات لكل قسم
    /// </summary>
    public static class MepLegendScanner
    {
        private class DuctAgg
        {
            public HashSet<string> Sizes = new HashSet<string>();
            public double TotalLengthM;
            public double TotalAreaM2;
        }

        private class PipeAgg
        {
            public PipeMaterial Material;
            public string SubSystem;
            public HashSet<string> Sizes = new HashSet<string>();
            public double TotalLengthM;
        }

        private class BlockAgg
        {
            public string Category;
            public string TypeCode;
            public HashSet<string> Sizes = new HashSet<string>();
            public int Count;
            public double TotalCfm;
        }

        public static List<LegendRowItem> ScanDrawing(Database db, LegendSection section, bool forceStandard)
        {
            var rows = new List<LegendRowItem>();
            if (forceStandard)
            {
                AddStandardRows(rows, section);
                return rows;
            }

            var ductAgg = new DuctAgg();
            var ductInsul = new DuctAgg();
            var ductDampers = new Dictionary<string, BlockAgg>();
            var ductTerminals = new Dictionary<string, BlockAgg>();
            var ductEquips = new Dictionary<string, BlockAgg>();

            var pipingPipes = new Dictionary<string, PipeAgg>();
            var firePipes = new Dictionary<string, PipeAgg>();

            var pipingBlocks = new Dictionary<string, BlockAgg>();
            var fireBlocks = new Dictionary<string, BlockAgg>();
            var faBlocks = new Dictionary<string, BlockAgg>();
            var coBlocks = new Dictionary<string, BlockAgg>();
            double faCableLenM = 0.0;
            double coCableLenM = 0.0;

            var lsWalls = new Dictionary<string, (string Label, short Color, double TotalLenM)>();
            var lsOccGroups = new Dictionary<string, (double AreaM2, int Persons, int Rooms)>();
            double lsMaxTravelM = 0.0;
            double lsTravelLimitM = 0.0;
            int lsTravelPathsCount = 0;
            double lsMaxCommonM = 0.0;
            double lsMaxDeadEndM = 0.0;
            int lsStairCount = 0;
            var lsSymbols = new Dictionary<string, int>();

            var seenDuctCenters = new HashSet<ObjectId>();
            var seenPipeCenters = new HashSet<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);

                foreach (ObjectId id in space)
                {
                    if (id.IsNull || id.IsErased) continue;
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;

                    if (ent is Line line)
                    {
                        // 0. عزل الصاج (Duct Insulation XData)
                        using (ResultBuffer rbIns = line.GetXDataForApplication(DuctExtraXDataHelper.InsulationAppName))
                        {
                            if (rbIns != null)
                            {
                                var vi = rbIns.AsArray();
                                if (vi.Length >= 6)
                                {
                                    double thk = Convert.ToDouble(vi[1].Value);
                                    string itype = vi[2].Value?.ToString() ?? "Thermal";
                                    double dw = Convert.ToDouble(vi[3].Value);
                                    double dh = Convert.ToDouble(vi[4].Value);
                                    double dlenM = Convert.ToDouble(vi[5].Value) / 1000.0;
                                    double perimM = 2.0 * ((dw + 2.0 * thk) + (dh + 2.0 * thk)) / 1000.0;
                                    ductInsul.Sizes.Add($"{thk:0}mm {itype}");
                                    ductInsul.TotalLengthM += dlenM;
                                    ductInsul.TotalAreaM2 += (perimM * dlenM);
                                }
                            }
                        }

                        // 1. صاج التكييف (HVAC Duct Centerlines)
                        if (DuctXDataHelper.TryReadDuctData(tr, db, id, out MainDuctMetadata dm))
                        {
                            if (id == dm.CenterLineId && seenDuctCenters.Add(id))
                            {
                                double lenM = line.Length / 1000.0;
                                double perimM = 2.0 * (dm.Width + dm.Height) / 1000.0;
                                ductAgg.Sizes.Add($"{dm.Width:0}x{dm.Height:0}");
                                ductAgg.TotalLengthM += lenM;
                                ductAgg.TotalAreaM2 += (perimM * lenM);
                            }
                        }

                        // 2. المواسير (حريق + غاز + صرف PVC + مياه PPR + HDPE + حديد CHW)
                        if (PipeXDataHelper.TryReadPipeData(tr, db, id, out MainPipeMetadata pm))
                        {
                            if (id == pm.CenterLineId && seenPipeCenters.Add(id))
                            {
                                bool isFirePipe =
                                    pm.Material == PipeMaterial.GasSuppression ||
                                    (pm.Material == PipeMaterial.SteelFire && pm.SubSystem == "FF") ||
                                    pm.SubSystem == "HDPE-FF";

                                var targetDict = isFirePipe ? firePipes : pipingPipes;
                                string key = $"{(int)pm.Material}|{pm.SubSystem}";
                                if (!targetDict.TryGetValue(key, out PipeAgg agg))
                                {
                                    agg = new PipeAgg { Material = pm.Material, SubSystem = pm.SubSystem };
                                    targetDict[key] = agg;
                                }
                                agg.Sizes.Add(PipeCatalog.FormatSizeText(pm.Material, pm.NominalSize));
                                agg.TotalLengthM += (line.Length / 1000.0);
                            }
                        }
                    }
                    else if (ent is BlockReference blk)
                    {
                        // 3. دامبرات الصاج (VCD / FD / FSD)
                        using (ResultBuffer rb = blk.GetXDataForApplication(AccessoryXDataHelper.AppName))
                        {
                            if (rb != null)
                            {
                                var v = rb.AsArray();
                                if (v.Length >= 4)
                                {
                                    string t = v[1].Value?.ToString() ?? "VCD";
                                    double w = Convert.ToDouble(v[2].Value);
                                    double h = Convert.ToDouble(v[3].Value);
                                    AddBlockAgg(ductDampers, "DAMPER", t, $"{w:0}x{h:0}", 0.0);
                                }
                            }
                        }

                        // 4. الجريلات والديفيوزرات
                        using (ResultBuffer rb = blk.GetXDataForApplication(TerminalEquipXDataHelper.TerminalAppName))
                        {
                            if (rb != null)
                            {
                                var v = rb.AsArray();
                                if (v.Length >= 6)
                                {
                                    string cat = v[1].Value?.ToString() ?? "TERM";
                                    string t = v[2].Value?.ToString() ?? "SAG";
                                    double w = Convert.ToDouble(v[3].Value);
                                    double h = Convert.ToDouble(v[4].Value);
                                    double cfm = Convert.ToDouble(v[5].Value);
                                    string sz = (cat == "CEILING_DIFFUSER" || cat == "CEILING_DIFF") ? $"{w:0}x{w:0}(N:{h:0})" : $"{w:0}x{h:0}";
                                    AddBlockAgg(ductTerminals, cat, t, sz, cfm);
                                }
                            }
                        }

                        // 5. معدات التكييف والدخان (AHU / FAHU / FCU / SEF / AXIAL / JET)
                        using (ResultBuffer rb = blk.GetXDataForApplication(TerminalEquipXDataHelper.EquipmentAppName))
                        {
                            if (rb != null)
                            {
                                var v = rb.AsArray();
                                if (v.Length >= 6)
                                {
                                    string t = v[1].Value?.ToString() ?? "AHU";
                                    double l = Convert.ToDouble(v[3].Value);
                                    double w = Convert.ToDouble(v[4].Value);
                                    double cfm = Convert.ToDouble(v[5].Value);
                                    AddBlockAgg(ductEquips, "HVAC_EQ", t, $"{l:0}x{w:0}", cfm);
                                }
                            }
                        }

                        // 6. إكسسوارات ومعدات المواسير والحريق والغاز
                        using (ResultBuffer rb = blk.GetXDataForApplication(PipeAccessoryXDataHelper.AppName))
                        {
                            if (rb != null)
                            {
                                var v = rb.AsArray();
                                if (v.Length >= 6)
                                {
                                    string cat = v[1].Value?.ToString() ?? "";
                                    string t = v[2].Value?.ToString() ?? "";
                                    string lbl = v[3].Value?.ToString() ?? "";
                                    double val1 = Convert.ToDouble(v[4].Value);
                                    double val2 = Convert.ToDouble(v[5].Value);

                                    bool isFireItem =
                                        cat == "SPRINKLER" || cat == "FIRE_VALVE" || cat == "ZCV" ||
                                        cat == "FIRE_PUMP" || cat == "FIRE_EQUIP" ||
                                        cat == "GAS_CYL" || cat == "GAS_NOZZLE" || cat == "GAS_PANEL" ||
                                        ((cat == "VALVE" || cat == "RISER") && blk.Layer == PipeAccessoriesBuilder.FireEqLayer);

                                    string sz = FormatBlockSpec(cat, t, lbl, val1, val2);
                                    AddBlockAgg(isFireItem ? fireBlocks : pipingBlocks, cat, t, sz, 0.0);
                                }
                            }
                        }

                        // 6b. رموز الهروب والسلامة (Life Safety Symbols)
                        using (ResultBuffer rbLsBlk = blk.GetXDataForApplication(LifeSafetyCatalog.AppName))
                        {
                            if (rbLsBlk != null)
                            {
                                var vl = rbLsBlk.AsArray();
                                if (vl.Length >= 6)
                                {
                                    string sub = vl[2].Value?.ToString() ?? "EXIT";
                                    lsSymbols[sub] = lsSymbols.TryGetValue(sub, out int cnt) ? cnt + 1 : 1;
                                }
                            }
                        }

                        // 7. أجهزة إنذار الحريق ونظام الـ CO
                        using (ResultBuffer rbFa = blk.GetXDataForApplication(FireAlarmXDataHelper.AppName))
                        {
                            if (rbFa != null)
                            {
                                var vf = rbFa.AsArray();
                                if (vf.Length >= 8)
                                {
                                    string sys = vf[1].Value?.ToString() ?? "FA";
                                    string cat = vf[2].Value?.ToString() ?? "DETECTOR";
                                    string t = vf[3].Value?.ToString() ?? "SD";
                                    int loopNo = Convert.ToInt16(vf[4].Value);
                                    string sz = loopNo > 0 ? $"Loop {loopNo}" : "Main Panel";
                                    AddBlockAgg(sys == "CO" ? coBlocks : faBlocks, cat, t, sz, 0.0);
                                }
                            }
                        }
                    }
                    else if (ent is DbPolyline pl)
                    {
                        // كابلات إنذار الحريق ونظام الـ CO
                        using (ResultBuffer rbCab = pl.GetXDataForApplication(FireAlarmXDataHelper.AppName))
                        {
                            if (rbCab != null)
                            {
                                var vc = rbCab.AsArray();
                                if (vc.Length >= 8)
                                {
                                    string sys = vc[1].Value?.ToString() ?? "FA";
                                    string cat = vc[2].Value?.ToString() ?? "";
                                    if (cat == "CABLE")
                                    {
                                        double lenM = pl.Length / 1000.0;
                                        if (sys == "CO") coCableLenM += lenM;
                                        else faCableLenM += lenM;
                                    }
                                }
                            }
                        }

                        // بيانات Life Safety على Polylines (عزل الجدران، سلالم الهروب، مسافات الهروب، المسار المشترك)
                        using (ResultBuffer rbLsPl = pl.GetXDataForApplication(LifeSafetyCatalog.AppName))
                        {
                            if (rbLsPl != null)
                            {
                                var vl = rbLsPl.AsArray();
                                if (vl.Length >= 6)
                                {
                                    string cat = vl[1].Value?.ToString() ?? "";
                                    string sub = vl[2].Value?.ToString() ?? "";
                                    string lbl = vl[3].Value?.ToString() ?? "";
                                    double v1 = Convert.ToDouble(vl[4].Value);
                                    double v2 = Convert.ToDouble(vl[5].Value);

                                    if (cat == "FIRE_WALL")
                                    {
                                        short wCol = sub == "1HR" ? (short)3 : sub == "2HR" ? (short)1 : sub == "3HR" ? (short)6 : sub == "4HR" ? (short)210 : (short)4;
                                        if (!lsWalls.TryGetValue(lbl, out var wAgg))
                                            wAgg = (lbl, wCol, 0.0);
                                        wAgg.TotalLenM += v1;
                                        lsWalls[lbl] = wAgg;
                                    }
                                    else if (cat == "STAIR")
                                    {
                                        lsStairCount++;
                                    }
                                    else if (cat == "TRAVEL_PATH")
                                    {
                                        lsTravelPathsCount++;
                                        if (v1 > lsMaxTravelM) lsMaxTravelM = v1;
                                        if (v2 > 0) lsTravelLimitM = v2;
                                    }
                                    else if (cat == "COMMON_PATH")
                                    {
                                        if (v1 > lsMaxCommonM) lsMaxCommonM = v1;
                                    }
                                    else if (cat == "DEAD_END")
                                    {
                                        if (v1 > lsMaxDeadEndM) lsMaxDeadEndM = v1;
                                    }
                                }
                            }
                        }
                    }
                    else if (ent is Circle circ)
                    {
                        // دوائر حمل الإشغال (Occupant Load Circles)
                        using (ResultBuffer rbLsC = circ.GetXDataForApplication(LifeSafetyCatalog.AppName))
                        {
                            if (rbLsC != null)
                            {
                                var vl = rbLsC.AsArray();
                                if (vl.Length >= 6 && (vl[1].Value?.ToString() ?? "") == "OCC_LOAD")
                                {
                                    string grp = vl[2].Value?.ToString() ?? "GEN";
                                    double areaM2 = Convert.ToDouble(vl[4].Value);
                                    int persons = (int)Math.Round(Convert.ToDouble(vl[5].Value));

                                    if (!lsOccGroups.TryGetValue(grp, out var oAgg))
                                        oAgg = (0.0, 0, 0);
                                    oAgg.AreaM2 += areaM2;
                                    oAgg.Persons += persons;
                                    oAgg.Rooms += 1;
                                    lsOccGroups[grp] = oAgg;
                                }
                            }
                        }
                    }
                }

                tr.Commit();
            }

            // تجميع الصفوف حسب القسم المطلوب
            if (section == LegendSection.HVAC || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildHvacRows(rows, ductAgg, ductInsul, ductDampers, ductTerminals, ductEquips);
                if (rows.Count == before && section == LegendSection.HVAC)
                    AddStandardRows(rows, LegendSection.HVAC);
            }

            if (section == LegendSection.Piping || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildPipingRows(rows, pipingPipes, pipingBlocks);
                if (rows.Count == before && section == LegendSection.Piping)
                    AddStandardRows(rows, LegendSection.Piping);
            }

            if (section == LegendSection.FireFighting || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildFireRows(rows, firePipes, fireBlocks);
                if (rows.Count == before && section == LegendSection.FireFighting)
                    AddStandardRows(rows, LegendSection.FireFighting);
            }

            if (section == LegendSection.FireAlarm || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildFireAlarmRows(rows, faBlocks, faCableLenM);
                if (rows.Count == before && section == LegendSection.FireAlarm)
                    AddStandardRows(rows, LegendSection.FireAlarm);
            }

            if (section == LegendSection.CoSystem || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildCoSystemRows(rows, coBlocks, coCableLenM);
                if (rows.Count == before && section == LegendSection.CoSystem)
                    AddStandardRows(rows, LegendSection.CoSystem);
            }

            if (section == LegendSection.LifeSafety || section == LegendSection.All)
            {
                int before = rows.Count;
                BuildLifeSafetyRows(rows, lsWalls, lsOccGroups, lsStairCount, lsTravelPathsCount, lsMaxTravelM, lsTravelLimitM, lsMaxCommonM, lsMaxDeadEndM, lsSymbols);
                if (rows.Count == before && section == LegendSection.LifeSafety)
                    AddStandardRows(rows, LegendSection.LifeSafety);
            }

            if (rows.Count == 0 && section == LegendSection.All)
                AddStandardRows(rows, LegendSection.All);

            return rows;
        }

        private static void AddBlockAgg(Dictionary<string, BlockAgg> dict, string cat, string type, string size, double cfm)
        {
            string key = $"{cat}|{type}";
            if (!dict.TryGetValue(key, out BlockAgg agg))
            {
                agg = new BlockAgg { Category = cat, TypeCode = type };
                dict[key] = agg;
            }
            if (!string.IsNullOrWhiteSpace(size))
                agg.Sizes.Add(size);
            agg.Count++;
            agg.TotalCfm += cfm;
        }

        private static string FormatBlockSpec(string cat, string type, string lbl, double v1, double v2)
        {
            switch (cat)
            {
                case "FIRE_VALVE":
                case "VALVE":
                    return v1 > 0 ? $"DN{v1:0} / Ø{v1:0}" : "Std";
                case "ZCV":
                    return v1 > 0 ? PipeCatalog.FormatSizeText(PipeMaterial.SteelFire, v1) : "DN100";
                case "FIRE_PUMP":
                    return (v1 > 0 && v2 > 0) ? $"{v1:0} GPM @ {v2:0.0} Bar" : "E+D+J Skid";
                case "SPRINKLER":
                    return v2 > 0 ? $"K5.6 (~{v2:0.0} m²/spk)" : "K5.6 / 68°C";
                case "GAS_CYL":
                    return v1 > 0 ? $"{v1:0}×{v2:0} kg/L" : "Cylinder Bank";
                case "GAS_NOZZLE":
                    return v1 > 0 ? $"{v1:0}° Pattern" : "360°";
                case "RISER":
                    return v1 > 0 ? $"Ø{v1:0} mm" : "Std";
                default:
                    return "Standard";
            }
        }

        private static string JoinSizes(HashSet<string> sizes)
        {
            if (sizes == null || sizes.Count == 0) return "-";
            var list = sizes.OrderBy(s => s).ToList();
            if (list.Count <= 4) return string.Join(", ", list);
            return string.Join(", ", list.Take(4)) + $" (+{list.Count - 4})";
        }

        private static void BuildHvacRows(
            List<LegendRowItem> rows,
            DuctAgg ductAgg,
            DuctAgg ductInsul,
            Dictionary<string, BlockAgg> dampers,
            Dictionary<string, BlockAgg> terminals,
            Dictionary<string, BlockAgg> equips)
        {
            const string sec = "HVAC DUCTWORK & EQUIPMENT";

            if (ductAgg.TotalLengthM > 0.01)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "DUCT",
                    SymbolColor = 4,
                    Description = "Galvanized Sheet Metal Ductwork (w/ CL)",
                    SizesText = JoinSizes(ductAgg.Sizes),
                    QtyText = $"{ductAgg.TotalLengthM:0.0} m ({ductAgg.TotalAreaM2:0.0} m²)"
                });
            }

            if (ductInsul.TotalLengthM > 0.01)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "DUCT_INSUL",
                    SymbolColor = 3,
                    Description = "Duct Thermal / Acoustic Insulation",
                    SizesText = JoinSizes(ductInsul.Sizes),
                    QtyText = $"{ductInsul.TotalLengthM:0.0} m ({ductInsul.TotalAreaM2:0.0} m²)"
                });
            }

            foreach (var kv in dampers.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = a.TypeCode == "VCD" ? "VCD" : "FD",
                    SymbolColor = a.TypeCode == "VCD" ? (short)3 : (short)1,
                    Description = a.TypeCode == "VCD" ? "Volume Control Damper (VCD)"
                        : a.TypeCode == "FD" ? "Fire Damper - Fusible Link (FD)"
                        : "Motorized Fire/Smoke Damper (FSD)",
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = $"{a.Count} Nos"
                });
            }

            foreach (var kv in terminals.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                bool isCeil = a.Category == "CEILING_DIFFUSER";
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = isCeil ? "DIFFUSER" : "GRILLE",
                    SymbolColor = (a.TypeCode == "SMG" || a.TypeCode == "ECD") ? (short)1 : (short)2,
                    Description = GetTerminalName(a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = a.TotalCfm > 0 ? $"{a.Count} Nos ({a.TotalCfm:0} CFM)" : $"{a.Count} Nos"
                });
            }

            foreach (var kv in equips.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                bool isSmoke = a.TypeCode == "SEF" || a.TypeCode == "AXIAL" || a.TypeCode == "JET";
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = isSmoke ? "SMOKE_FAN" : "AHU",
                    SymbolColor = isSmoke ? (short)1 : (short)6,
                    Description = GetEquipName(a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = a.TotalCfm > 0 ? $"{a.Count} Nos ({a.TotalCfm:0} CFM)" : $"{a.Count} Nos"
                });
            }
        }

        private static void BuildPipingRows(
            List<LegendRowItem> rows,
            Dictionary<string, PipeAgg> pipes,
            Dictionary<string, BlockAgg> blocks)
        {
            const string sec = "MEP PIPING, PLUMBING & DRAINAGE";

            foreach (var kv in pipes.OrderBy(k => k.Key))
            {
                var p = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "PIPE",
                    SymbolColor = PipeCatalog.GetPreviewColor(p.Material, p.SubSystem),
                    Description = GetPipeDescription(p.Material, p.SubSystem),
                    SizesText = JoinSizes(p.Sizes),
                    QtyText = $"{p.TotalLengthM:0.0} m"
                });
            }

            foreach (var kv in blocks.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = GetBlockSymbolKey(a.Category, a.TypeCode),
                    SymbolColor = a.Category == "DRAIN_ACC" ? (short)30 : a.Category == "WATER_ACC" ? (short)5 : (short)2,
                    Description = GetPipeAccDescription(a.Category, a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = $"{a.Count} Nos"
                });
            }
        }

        private static void BuildFireRows(
            List<LegendRowItem> rows,
            Dictionary<string, PipeAgg> pipes,
            Dictionary<string, BlockAgg> blocks)
        {
            const string sec = "FIRE FIGHTING & GAS SUPPRESSION";

            foreach (var kv in pipes.OrderBy(k => k.Key))
            {
                var p = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "PIPE",
                    SymbolColor = PipeCatalog.GetPreviewColor(p.Material, p.SubSystem),
                    Description = GetPipeDescription(p.Material, p.SubSystem),
                    SizesText = JoinSizes(p.Sizes),
                    QtyText = $"{p.TotalLengthM:0.0} m"
                });
            }

            foreach (var kv in blocks.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                bool isGas = a.Category == "GAS_CYL" || a.Category == "GAS_NOZZLE" || a.Category == "GAS_PANEL";
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = GetBlockSymbolKey(a.Category, a.TypeCode),
                    SymbolColor = isGas ? (short)210 : (short)1,
                    Description = GetPipeAccDescription(a.Category, a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = $"{a.Count} Nos"
                });
            }
        }

        private static void BuildFireAlarmRows(
            List<LegendRowItem> rows,
            Dictionary<string, BlockAgg> blocks,
            double cableLenM)
        {
            const string sec = "FIRE ALARM ADDRESSABLE SYSTEM (NFPA 72)";

            foreach (var kv in blocks.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = GetFaSymbolKey(a.Category, a.TypeCode),
                    SymbolColor = a.TypeCode == "CM" ? (short)2 : a.TypeCode == "MM" ? (short)4 : a.TypeCode == "ISO" ? (short)6 : (short)1,
                    Description = GetFaDescription(a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = $"{a.Count} Nos"
                });
            }

            if (cableLenM > 0.05)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "FA_CABLE",
                    SymbolColor = 6,
                    Description = "Fire Resistant Addressable Loop Cable (2×1.5mm²)",
                    SizesText = "FRLS / Shielded",
                    QtyText = $"{cableLenM:0.0} m"
                });
            }
        }

        private static void BuildCoSystemRows(
            List<LegendRowItem> rows,
            Dictionary<string, BlockAgg> blocks,
            double cableLenM)
        {
            const string sec = "CO / NO2 GAS DETECTION SYSTEM";

            foreach (var kv in blocks.OrderBy(k => k.Key))
            {
                var a = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = GetCoSymbolKey(a.Category, a.TypeCode),
                    SymbolColor = a.TypeCode == "CO_SIGN" ? (short)2 : a.TypeCode == "CO_CM" ? (short)3 : (short)4,
                    Description = GetCoDescription(a.TypeCode),
                    SizesText = JoinSizes(a.Sizes),
                    QtyText = $"{a.Count} Nos"
                });
            }

            if (cableLenM > 0.05)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "CO_CABLE",
                    SymbolColor = 3,
                    Description = "CO Gas Detection Loop / Bus Cable (Shielded)",
                    SizesText = "RS485 / 4-20mA",
                    QtyText = $"{cableLenM:0.0} m"
                });
            }
        }

        private static string GetFaSymbolKey(string cat, string t)
        {
            if (cat == "PANEL" || t == "FACP" || t == "FARP") return "FACP";
            if (cat == "MODULE" || t == "CM" || t == "MM" || t == "ISO") return "FA_MOD";
            if (t == "SRN") return "FA_SRN";
            if (t == "MCP") return "FA_MCP";
            return "FA_DET";
        }

        private static string GetCoSymbolKey(string cat, string t)
        {
            if (cat == "PANEL" || t == "COCP") return "COCP";
            if (t == "CO_SIGN") return "CO_SIGN";
            if (t == "CO_SRN") return "FA_SRN";
            if (t == "CO_CM") return "FA_MOD";
            return "CO_SENS";
        }

        private static string GetFaDescription(string t)
        {
            switch (t)
            {
                case "SD": return "Addressable Optical Smoke Detector (SD)";
                case "HD": return "Addressable Heat Detector - ROR/Fixed (HD)";
                case "MD": return "Addressable Multi-Sensor Detector (MD)";
                case "DSD": return "Addressable Duct Smoke Detector (DSD)";
                case "FACP": return "Main Fire Alarm Control Panel (FACP)";
                case "FARP": return "Fire Alarm Repeater Panel (FARP)";
                case "CM": return "Addressable Control Module (CM)";
                case "MM": return "Addressable Monitor Module (MM)";
                case "ISO": return "Loop Fault Isolator Module (ISO)";
                case "SRN": return "Fire Alarm Siren / Horn-Strobe (SRN)";
                case "MCP": return "Addressable Manual Call Point / Break Glass (MCP)";
                case "FTJ": return "Fire Fighter Telephone Jack (FTJ)";
                default: return $"Fire Alarm Device ({t})";
            }
        }

        private static string GetCoDescription(string t)
        {
            switch (t)
            {
                case "CO": return "Addressable Carbon Monoxide Sensor (CO)";
                case "NO2": return "Addressable Nitrogen Dioxide Sensor (NO2)";
                case "CONO2": return "Dual CO / NO2 Gas Sensor (CO/NO2)";
                case "COCP": return "CO Gas Detection Control Panel (COCP)";
                case "CO_SRN": return "CO Warning Siren / Horn-Strobe";
                case "CO_SIGN": return "Illuminated Sign: HIGH CO - EVACUATE";
                case "CO_CM": return "CO Fan Interlock Relay / Control Module";
                default: return $"CO System Device ({t})";
            }
        }

        private static void BuildLifeSafetyRows(
            List<LegendRowItem> rows,
            Dictionary<string, (string Label, short Color, double TotalLenM)> walls,
            Dictionary<string, (double AreaM2, int Persons, int Rooms)> occGroups,
            int stairCount,
            int travelPathsCount,
            double maxTravelM,
            double travelLimitM,
            double maxCommonM,
            double maxDeadEndM,
            Dictionary<string, int> symbols)
        {
            const string sec = "LIFE SAFETY, EGRESS & FIRE BARRIERS (SBC 201 / NFPA 101)";

            foreach (var kv in walls.OrderBy(k => k.Key))
            {
                var w = kv.Value;
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_WALL",
                    SymbolColor = w.Color,
                    Description = $"Fire-Rated Wall / Barrier: {w.Label}",
                    SizesText = "Slab-to-Slab",
                    QtyText = $"{w.TotalLenM:0.0} m"
                });
            }

            if (occGroups.Count > 0)
            {
                double totalArea = occGroups.Values.Sum(v => v.AreaM2);
                int totalPersons = occGroups.Values.Sum(v => v.Persons);
                int totalRooms = occGroups.Values.Sum(v => v.Rooms);
                string grpSummary = string.Join(", ", occGroups.Select(k => $"Grp {k.Key}: {k.Value.Persons}P"));

                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_OCC",
                    SymbolColor = 4,
                    Description = $"Occupant Load Calculation ({totalRooms} Zones | {totalArea:0.0} m²)",
                    SizesText = grpSummary,
                    QtyText = $"{totalPersons} Persons"
                });
            }

            if (stairCount > 0)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_STAIR",
                    SymbolColor = 2,
                    Description = "Protected Escape Stairway Enclosure",
                    SizesText = "2-HR / 1-HR Rated",
                    QtyText = $"{stairCount} Stairs"
                });
            }

            if (travelPathsCount > 0)
            {
                string limStr = travelLimitM > 0 ? $"Limit <= {travelLimitM:0}m" : "X-Y Orthogonal";
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_TRAVEL",
                    SymbolColor = (travelLimitM > 0 && maxTravelM > travelLimitM) ? (short)1 : (short)3,
                    Description = $"Exit Travel Distance Paths ({travelPathsCount} Routes)",
                    SizesText = limStr,
                    QtyText = $"Max: {maxTravelM:0.0} m"
                });
            }

            if (maxCommonM > 0.05)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_TRAVEL",
                    SymbolColor = 4,
                    Description = "Common Path of Egress Travel",
                    SizesText = "SBC 201 / NFPA 101",
                    QtyText = $"Max: {maxCommonM:0.0} m"
                });
            }

            if (maxDeadEndM > 0.05)
            {
                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = "LS_TRAVEL",
                    SymbolColor = 6,
                    Description = "Dead-End Corridor Measurement",
                    SizesText = "SBC 201 / NFPA 101",
                    QtyText = $"Max: {maxDeadEndM:0.0} m"
                });
            }

            foreach (var kv in symbols.OrderBy(k => k.Key))
            {
                string desc = kv.Key == "EXIT" ? "Illuminated Exit Sign w/ Directional Arrow"
                    : kv.Key == "EM" ? "Twin-Spot Emergency Lighting Unit (EM)"
                    : kv.Key == "FE" ? "Portable Fire Extinguisher (ABC / CO2)"
                    : kv.Key == "AOR" ? "Area of Refuge / Rescue Assistance (AOR)"
                    : "Final Exit Discharge Point";

                rows.Add(new LegendRowItem
                {
                    SectionTitle = sec,
                    SymbolKey = kv.Key == "FE" ? "LS_FE" : "LS_EXIT",
                    SymbolColor = kv.Key == "FE" ? (short)1 : (short)3,
                    Description = desc,
                    SizesText = "Battery Backup",
                    QtyText = $"{kv.Value} Nos"
                });
            }
        }

        private static void AddStandardRows(List<LegendRowItem> rows, LegendSection section)
        {
            if (section == LegendSection.HVAC || section == LegendSection.All)
            {
                const string s = "HVAC DUCTWORK & EQUIPMENT (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "DUCT", SymbolColor = 4, Description = "Galvanized Sheet Metal Duct (w/ CL)", SizesText = "As Noted (mm)", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "DUCT_INSUL", SymbolColor = 3, Description = "Duct Thermal / Acoustic Insulation", SizesText = "25 / 50 mm", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "VCD", SymbolColor = 3, Description = "Volume Control Damper (VCD)", SizesText = "Match Duct", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FD", SymbolColor = 1, Description = "Fire / Fire-Smoke Damper (FD / FSD)", SizesText = "Match Duct", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "GRILLE", SymbolColor = 2, Description = "Sidewall Grille (SAG / RAG / EAG / SMG)", SizesText = "As Noted", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "DIFFUSER", SymbolColor = 2, Description = "Ceiling Diffuser (SCD / RCD / ECD)", SizesText = "600x600 (N:300)", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "SMOKE_FAN", SymbolColor = 1, Description = "Smoke Extract / Axial / Jet Fan (SEF)", SizesText = "As Scheduled", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "AHU", SymbolColor = 6, Description = "Air Handling / Fan Coil Unit (AHU/FCU)", SizesText = "As Scheduled", QtyText = "STD" });
            }

            if (section == LegendSection.Piping || section == LegendSection.All)
            {
                const string s = "MEP PIPING & PLUMBING (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 4, Description = "Chilled Water Steel Pipe (CHWS/CHWR)", SizesText = "DN25 - DN200", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 30, Description = "uPVC Drainage Pipe (WP / SP / VP / RWP)", SizesText = "Ø50 - Ø250 mm", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 5, Description = "PPR Cold Water Pipe (CW)", SizesText = "Ø20 - Ø110 mm", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 6, Description = "PPR Hot Water Pipe (HW / HWR)", SizesText = "Ø20 - Ø63 mm", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 3, Description = "HDPE Underground Pipe (Water/Drain)", SizesText = "Ø63 - Ø315 mm", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "VALVE", SymbolColor = 2, Description = "Isolation / Ball / Check Valve (GV/BV/CV)", SizesText = "Match Pipe", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "DRAIN_ACC", SymbolColor = 30, Description = "Floor Drain / Cleanout / Manhole (FD/CO/MH)", SizesText = "As Noted", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "WATER_ACC", SymbolColor = 5, Description = "Water Meter / Booster Pump / Tank", SizesText = "As Scheduled", QtyText = "STD" });
            }

            if (section == LegendSection.FireFighting || section == LegendSection.All)
            {
                const string s = "FIRE FIGHTING & GAS SUPPRESSION (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 1, Description = "Fire Fighting Steel Pipe SCH40 (FF)", SizesText = "DN25 - DN200", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "PIPE", SymbolColor = 210, Description = "Gas Suppression Seamless Pipe (CO2/FM200)", SizesText = "DN25 - DN100", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "SPRINKLER", SymbolColor = 1, Description = "Fire Sprinkler Head (PEND / UPR / SW)", SizesText = "K5.6 / 68°C", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "VALVE", SymbolColor = 1, Description = "Fire Valves (OS&Y / BFV+TS / ACV / NRV / PRV)", SizesText = "DN50 - DN150", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "ZCV", SymbolColor = 1, Description = "Zone Control Valve Assembly (ZCV)", SizesText = "DN100 (4\")", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FIRE_PUMP", SymbolColor = 1, Description = "Fire Pump Set (Electric + Diesel + Jockey)", SizesText = "As Scheduled", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FIRE_EQ", SymbolColor = 1, Description = "Fire Hose Cabinet / Landing Valve / Hydrant", SizesText = "As Noted", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "GAS_CYL", SymbolColor = 210, Description = "Gas Cylinder Bank (CO2 / FM-200 / Novec / Foam)", SizesText = "As Scheduled", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "GAS_NOZZLE", SymbolColor = 210, Description = "Gas Discharge Nozzle (360° / 180°)", SizesText = "CO2 / Clean Agent", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "GAS_PANEL", SymbolColor = 210, Description = "Gas Release Panel / Manual Release / Abort", SizesText = "GRCP / MRS / ABT", QtyText = "STD" });
            }

            if (section == LegendSection.FireAlarm || section == LegendSection.All)
            {
                const string s = "FIRE ALARM ADDRESSABLE SYSTEM (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FACP", SymbolColor = 1, Description = "Main Fire Alarm Control Panel (FACP)", SizesText = "Addressable", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_DET", SymbolColor = 1, Description = "Optical Smoke / Heat / Multi Detector (SD/HD/MD)", SizesText = "Loop Coded", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_MOD", SymbolColor = 2, Description = "Control / Monitor / Isolator Module (CM/MM/ISO)", SizesText = "Loop Coded", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_SRN", SymbolColor = 1, Description = "Fire Alarm Siren / Horn-Strobe (SRN)", SizesText = "Wall/Ceiling", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_MCP", SymbolColor = 1, Description = "Manual Call Point / Break Glass (MCP)", SizesText = "1.4m AFFL", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_CABLE", SymbolColor = 6, Description = "Fire Resistant Addressable Loop Cable", SizesText = "2×1.5mm² FRLS", QtyText = "STD" });
            }

            if (section == LegendSection.CoSystem || section == LegendSection.All)
            {
                const string s = "CO / NO2 GAS DETECTION SYSTEM (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "COCP", SymbolColor = 4, Description = "CO Gas Detection Control Panel (COCP)", SizesText = "Multi-Zone", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "CO_SENS", SymbolColor = 4, Description = "Addressable CO / NO2 Gas Sensor", SizesText = "1.5m AFFL", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "CO_SIGN", SymbolColor = 2, Description = "Illuminated Sign: HIGH CO - EVACUATE", SizesText = "Wall Mounted", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "FA_SRN", SymbolColor = 4, Description = "CO Warning Siren / Horn-Strobe", SizesText = "Wall Mounted", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "CO_CABLE", SymbolColor = 3, Description = "CO Gas Detection Shielded Bus Cable", SizesText = "RS485 / 4-20mA", QtyText = "STD" });
            }

            if (section == LegendSection.LifeSafety || section == LegendSection.All)
            {
                const string s = "LIFE SAFETY, EGRESS & FIRE BARRIERS (STANDARD)";
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_WALL", SymbolColor = 1, Description = "2-Hour Fire Barrier Wall (Stairs / Shafts / Elec. / Pump)", SizesText = "Slab-to-Slab", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_WALL", SymbolColor = 3, Description = "1-Hour Fire Barrier / Partition (Corridors / Mech.)", SizesText = "Slab-to-Slab", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_WALL", SymbolColor = 4, Description = "Smoke Barrier / Partition (w/ Smoke Dampers)", SizesText = "Smoke-Tight", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_OCC", SymbolColor = 4, Description = "Occupant Load Tag (Factor m²/P | Area | Persons)", SizesText = "SBC 201 T.1004.5", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_TRAVEL", SymbolColor = 3, Description = "Exit Travel Distance / Common Path / Dead-End", SizesText = "X-Y Orthogonal", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_EXIT", SymbolColor = 3, Description = "Illuminated Exit Sign & Emergency Light (EXIT / EM)", SizesText = "90-min Battery", QtyText = "STD" });
                rows.Add(new LegendRowItem { SectionTitle = s, SymbolKey = "LS_FE", SymbolColor = 1, Description = "Portable Fire Extinguisher (ABC / CO2)", SizesText = "Wall / Cabinet", QtyText = "STD" });
            }
        }

        private static string GetTerminalName(string t)
        {
            switch (t)
            {
                case "SAG": return "Supply Air Sidewall Grille (SAG)";
                case "RAG": return "Return Air Sidewall Grille (RAG)";
                case "EAG": return "Exhaust Air Sidewall Grille (EAG)";
                case "SMG": return "Smoke Extract Grille (SMG)";
                case "SCD": return "4-Way Supply Ceiling Diffuser (SCD)";
                case "RCD": return "Return Air Ceiling Diffuser (RCD)";
                case "ECD": return "Exhaust Air Ceiling Diffuser (ECD)";
                default: return $"Air Terminal ({t})";
            }
        }

        private static string GetEquipName(string t)
        {
            switch (t)
            {
                case "SEF": return "Smoke Extract Box Fan (SEF)";
                case "AXIAL": return "Inline Axial Smoke Fan (AXIAL)";
                case "JET": return "Parking Jet Fan (JET)";
                case "AHU": return "Air Handling Unit (AHU)";
                case "FAHU": return "Fresh Air Handling Unit (FAHU)";
                case "FCU": return "Fan Coil Unit (FCU)";
                default: return $"HVAC Equipment ({t})";
            }
        }

        private static string GetPipeDescription(PipeMaterial mat, string sub)
        {
            switch (mat)
            {
                case PipeMaterial.SteelFire:
                    if (sub == "FF") return "Fire Fighting Black Steel Pipe SCH40 (FF)";
                    if (sub == "CHWS") return "Chilled Water Supply Steel Pipe (CHWS)";
                    if (sub == "CHWR") return "Chilled Water Return Steel Pipe (CHWR)";
                    return $"Black Steel Pipe ({sub})";
                case PipeMaterial.PvcDrain:
                    if (sub == "WP") return "uPVC Waste Drainage Pipe (WP)";
                    if (sub == "SP") return "uPVC Soil Drainage Pipe (SP)";
                    if (sub == "VP") return "uPVC Vent Pipe (VP)";
                    if (sub == "RWP") return "uPVC Rain Water Pipe (RWP)";
                    return $"uPVC Drainage Pipe ({sub})";
                case PipeMaterial.PprWater:
                    if (sub == "CW") return "PPR Cold Water Supply Pipe (CW)";
                    if (sub == "HW") return "PPR Hot Water Supply Pipe (HW)";
                    return $"PPR Hot Water Return Pipe ({sub})";
                case PipeMaterial.Hdpe:
                    if (sub == "HDPE-FF") return "HDPE Underground Fire Main (HDPE-FF)";
                    if (sub == "HDPE-W") return "HDPE Underground Water Pipe (HDPE-W)";
                    return $"HDPE Pipe ({sub})";
                case PipeMaterial.GasSuppression:
                    return $"Seamless SCH80 Gas Suppression Pipe ({sub})";
                default:
                    return $"Pipe ({sub})";
            }
        }

        private static string GetPipeAccDescription(string cat, string t)
        {
            switch (cat)
            {
                case "SPRINKLER":
                    if (t == "PEND") return "Pendent Fire Sprinkler Head (PEND)";
                    if (t == "UPR") return "Upright Fire Sprinkler Head (UPR)";
                    return "Sidewall Fire Sprinkler Head (SW)";
                case "FIRE_VALVE":
                    if (t == "OSY") return "OS&Y Gate Valve w/ Tamper Switch";
                    if (t == "BFV_TS") return "Butterfly Valve w/ Tamper Switch";
                    if (t == "ACV") return "Alarm Check Valve (ACV)";
                    if (t == "NRV") return "Fire Non-Return Check Valve (NRV)";
                    if (t == "PRV") return "Fire Pressure Reducing Valve (PRV)";
                    if (t == "TDV") return "Inspector's Test & Drain Valve (TDV)";
                    if (t == "FS") return "Water Flow Switch (FS)";
                    if (t == "PG") return "Pressure Gauge (PG)";
                    return $"Fire Valve ({t})";
                case "ZCV": return "Zone Control Valve Assembly (ZCV)";
                case "FIRE_PUMP": return "Fire Pump Set (Electric + Diesel + Jockey)";
                case "FIRE_EQUIP":
                    if (t == "FHC") return "Fire Hose Cabinet (FHC)";
                    if (t == "LV") return "Fire Landing Valve 2.5\" (LV)";
                    if (t == "FBC") return "Siamese Breeching Inlet (FBC)";
                    if (t == "FH") return "Outdoor Fire Hydrant (FH)";
                    if (t == "ZCV") return "Zone Control Valve Assembly (ZCV)";
                    if (t == "FPUMP") return "Fire Pump Set (FPUMP)";
                    return $"Fire Equipment ({t})";
                case "GAS_CYL":
                    if (t == "CO2") return "CO2 Cylinder Bank & Manifold";
                    if (t == "FM200") return "FM-200 Clean Agent Cylinder Bank";
                    if (t == "NOVEC") return "Novec 1230 Clean Agent Cylinder Bank";
                    if (t == "FOAM") return "Foam Bladder Tank System";
                    return "Kitchen Hood Wet Chemical System";
                case "GAS_NOZZLE": return $"{t} Gas Discharge Nozzle";
                case "GAS_PANEL":
                    if (t == "GRCP") return "Gas Release Control Panel (GRCP)";
                    if (t == "MRS") return "Manual Release Station (MRS)";
                    if (t == "ABT") return "Gas Release Abort Switch (ABT)";
                    return "Evacuation Horn / Strobe (HS)";
                case "VALVE":
                    if (t == "GV") return "Gate Valve (GV)";
                    if (t == "BFV") return "Butterfly Valve (BFV)";
                    if (t == "BV") return "Ball Valve (BV)";
                    if (t == "CV") return "Check Valve / NRV (CV)";
                    if (t == "PRV") return "Pressure Reducing Valve (PRV)";
                    if (t == "STR") return "Y-Strainer (STR)";
                    if (t == "CO") return "Pipe Cleanout (CO)";
                    return "Flange / Union Joint (FLG)";
                case "RISER": return (t == "FF_RISER" || t == "FF_RISER_UP") ? "Fire Fighting Riser (Going UP)" : (t == "UP" ? "Pipe Riser Going UP" : "Pipe Riser Going DOWN");
                case "DRAIN_ACC":
                    if (t == "FD") return "Floor Drain (FD)";
                    if (t == "FT") return "Floor Trap / Gully (FT)";
                    if (t == "CO") return "Floor Cleanout (FCO)";
                    if (t == "MH") return "Manhole / Inspection Chamber (MH)";
                    if (t == "GT") return "Grease Trap (GT)";
                    return "Sump Pit w/ Submersible Pumps";
                case "WATER_ACC":
                    if (t == "WM") return "Water Meter (WM)";
                    if (t == "WH") return "Electric Water Heater (WH)";
                    if (t == "BP") return "Booster Pump Set (BP)";
                    if (t == "WT") return "Water Storage Tank (WT)";
                    return "Plumbing Fixture Connection";
                default:
                    return $"{cat} ({t})";
            }
        }

        private static string GetBlockSymbolKey(string cat, string type)
        {
            if (cat == "SPRINKLER") return "SPRINKLER";
            if (cat == "ZCV" || type == "ZCV") return "ZCV";
            if (cat == "FIRE_PUMP" || type == "FPUMP") return "FIRE_PUMP";
            if (cat == "FIRE_EQUIP") return "FIRE_EQ";
            if (cat == "GAS_CYL") return "GAS_CYL";
            if (cat == "GAS_NOZZLE") return "GAS_NOZZLE";
            if (cat == "GAS_PANEL") return "GAS_PANEL";
            if (cat == "RISER") return "RISER";
            if (cat == "DRAIN_ACC") return "DRAIN_ACC";
            if (cat == "WATER_ACC") return "WATER_ACC";
            return "VALVE";
        }
    }

    /// <summary>
    /// راسم جداول الـ Legend الهندسية داخل أوتوكاد بالرموز المصغرة والإطارات والخطوط
    /// </summary>
    public static class MepLegendDrawer
    {
        public const string LegendLayer = "MEP-LEGEND";

        public static void DrawLegendTable(
            Database db,
            Point3d topLeft,
            string title,
            List<LegendRowItem> rows)
        {
            EnsureLegendLayer(db);

            double colSym = 1300.0;
            double colDesc = 4000.0;
            double colSize = 2400.0;
            double colQty = 1600.0;
            double totalW = colSym + colDesc + colSize + colQty;

            double titleH = 650.0;
            double headerH = 480.0;
            double secH = 420.0;
            double rowH = 540.0;
            double footerH = 380.0;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                double x0 = topLeft.X;
                double yCur = topLeft.Y;

                // 1. شريط العنوان الرئيسي
                AddBox(tr, space, x0, yCur - titleH, x0 + totalW, yCur, 20.0, 2);
                AddText(tr, space, title, new Point3d(x0 + totalW * 0.5, yCur - titleH * 0.5, 0), 220.0, AttachmentPoint.MiddleCenter, 2);
                yCur -= titleH;

                // 2. صف رؤوس الأعمدة
                AddBox(tr, space, x0, yCur - headerH, x0 + totalW, yCur, 12.0, 7);
                double x1 = x0 + colSym;
                double x2 = x1 + colDesc;
                double x3 = x2 + colSize;
                double x4 = x3 + colQty;

                AddLine(tr, space, x1, yCur, x1, yCur - headerH, 7);
                AddLine(tr, space, x2, yCur, x2, yCur - headerH, 7);
                AddLine(tr, space, x3, yCur, x3, yCur - headerH, 7);

                AddText(tr, space, "SYMBOL", new Point3d(x0 + colSym * 0.5, yCur - headerH * 0.5, 0), 145.0, AttachmentPoint.MiddleCenter, 7);
                AddText(tr, space, "DESCRIPTION / ITEM", new Point3d(x1 + colDesc * 0.5, yCur - headerH * 0.5, 0), 145.0, AttachmentPoint.MiddleCenter, 7);
                AddText(tr, space, "SIZES / SPECS", new Point3d(x2 + colSize * 0.5, yCur - headerH * 0.5, 0), 145.0, AttachmentPoint.MiddleCenter, 7);
                AddText(tr, space, "QTY / LENGTH", new Point3d(x3 + colQty * 0.5, yCur - headerH * 0.5, 0), 145.0, AttachmentPoint.MiddleCenter, 7);
                yCur -= headerH;

                string lastSec = null;

                foreach (var item in rows)
                {
                    if (!string.IsNullOrEmpty(item.SectionTitle) && item.SectionTitle != lastSec)
                    {
                        lastSec = item.SectionTitle;
                        AddBox(tr, space, x0, yCur - secH, x0 + totalW, yCur, 10.0, 4);
                        AddText(tr, space, lastSec, new Point3d(x0 + 180.0, yCur - secH * 0.5, 0), 140.0, AttachmentPoint.MiddleLeft, 4);
                        yCur -= secH;
                    }

                    double yBot = yCur - rowH;
                    double yMid = yCur - rowH * 0.5;

                    AddLine(tr, space, x0, yBot, x4, yBot, 8);
                    AddLine(tr, space, x0, yCur, x0, yBot, 7);
                    AddLine(tr, space, x1, yCur, x1, yBot, 8);
                    AddLine(tr, space, x2, yCur, x2, yBot, 8);
                    AddLine(tr, space, x3, yCur, x3, yBot, 8);
                    AddLine(tr, space, x4, yCur, x4, yBot, 7);

                    // رسم الرمز المصغر داخل خلية الرمز
                    DrawMiniSymbol(tr, space, item.SymbolKey, new Point3d(x0 + colSym * 0.5, yMid, 0), item.SymbolColor);

                    // النصوص
                    AddText(tr, space, item.Description, new Point3d(x1 + 140.0, yMid, 0), 120.0, AttachmentPoint.MiddleLeft, 7);
                    AddText(tr, space, item.SizesText ?? "-", new Point3d(x2 + colSize * 0.5, yMid, 0), 115.0, AttachmentPoint.MiddleCenter, 7);
                    AddText(tr, space, item.QtyText ?? "-", new Point3d(x3 + colQty * 0.5, yMid, 0), 120.0, AttachmentPoint.MiddleCenter, 2);

                    yCur = yBot;
                }

                // 3. شريط التوقيع السفلي
                AddBox(tr, space, x0, yCur - footerH, x0 + totalW, yCur, 12.0, 8);
                AddText(
                    tr, space,
                    "Prepared by eng.ahmed reda — Senior mechanical engineer | +966567161956",
                    new Point3d(x0 + totalW * 0.5, yCur - footerH * 0.5, 0),
                    110.0, AttachmentPoint.MiddleCenter, 8);

                // الإطار الخارجي الكامل الثقيل
                AddBox(tr, space, x0, yCur - footerH, x0 + totalW, topLeft.Y, 22.0, 7);

                tr.Commit();
            }
        }

        private static void DrawMiniSymbol(Transaction tr, BlockTableRecord space, string key, Point3d c, short color)
        {
            double x = c.X;
            double y = c.Y;

            switch (key)
            {
                case "DUCT":
                    AddLine(tr, space, x - 420, y + 110, x + 420, y + 110, color);
                    AddLine(tr, space, x - 420, y - 110, x + 420, y - 110, color);
                    AddLine(tr, space, x - 420, y, x + 420, y, 1);
                    break;

                case "VCD":
                    AddLine(tr, space, x - 350, y + 90, x + 350, y + 90, 4);
                    AddLine(tr, space, x - 350, y - 90, x + 350, y - 90, 4);
                    AddThickLine(tr, space, x - 55, y - 110, x - 55, y + 110, 12.0, color);
                    AddThickLine(tr, space, x + 55, y - 110, x + 55, y + 110, 12.0, color);
                    AddThickLine(tr, space, x - 28, y - 72, x + 28, y - 12, 11.0, color);
                    AddThickLine(tr, space, x + 28, y + 12, x - 28, y + 72, 11.0, color);
                    AddCircle(tr, space, x, y - 42, 10.0, color);
                    AddCircle(tr, space, x, y + 42, 10.0, color);
                    AddLine(tr, space, x, y + 90, x, y + 150, color);
                    AddLine(tr, space, x, y + 150, x + 48, y + 150, color);
                    AddLine(tr, space, x, y + 150, x, y + 198, color);
                    AddThickLine(tr, space, x, y + 150, x + 55, y + 205, 12.0, color);
                    AddCircle(tr, space, x + 55, y + 205, 11.0, color);
                    break;

                case "FD":
                    AddBox(tr, space, x - 90, y - 110, x + 90, y + 110, 10.0, color);
                    AddThickLine(tr, space, x - 90, y - 110, x + 90, y + 110, 18.0, color);
                    AddCircle(tr, space, x, y + 150, 32.0, color);
                    break;

                case "GRILLE":
                    AddLine(tr, space, x - 260, y - 40, x + 260, y - 40, color);
                    AddThickLine(tr, space, x - 280, y + 30, x + 280, y + 30, 16.0, color);
                    AddLine(tr, space, x, y + 40, x, y + 160, color);
                    AddLine(tr, space, x - 140, y + 40, x - 140, y + 160, color);
                    AddLine(tr, space, x + 140, y + 40, x + 140, y + 160, color);
                    break;

                case "DIFFUSER":
                    AddBox(tr, space, x - 150, y - 150, x + 150, y + 150, 10.0, color);
                    AddBox(tr, space, x - 75, y - 75, x + 75, y + 75, 0.0, color);
                    AddLine(tr, space, x - 150, y - 150, x - 75, y - 75, color);
                    AddLine(tr, space, x + 150, y - 150, x + 75, y - 75, color);
                    AddLine(tr, space, x + 150, y + 150, x + 75, y + 75, color);
                    AddLine(tr, space, x - 150, y + 150, x - 75, y + 75, color);
                    break;

                case "SMOKE_FAN":
                    AddBox(tr, space, x - 220, y - 130, x + 220, y + 130, 12.0, color);
                    AddCircle(tr, space, x, y, 95.0, color);
                    AddLine(tr, space, x - 310, y, x - 220, y, color);
                    AddLine(tr, space, x + 220, y, x + 310, y, color);
                    break;

                case "AHU":
                    AddBox(tr, space, x - 330, y - 130, x + 330, y + 130, 12.0, color);
                    AddLine(tr, space, x - 110, y - 130, x - 110, y + 130, color);
                    AddLine(tr, space, x + 110, y - 130, x + 110, y + 130, color);
                    AddCircle(tr, space, x + 220, y, 75.0, color);
                    AddLine(tr, space, x - 110, y - 130, x + 110, y + 130, color);
                    break;

                case "PIPE":
                    AddThickLine(tr, space, x - 420, y + 50, x + 420, y + 50, 10.0, color);
                    AddThickLine(tr, space, x - 420, y - 50, x + 420, y - 50, 10.0, color);
                    AddLine(tr, space, x - 420, y, x + 420, y, 8);
                    break;

                case "VALVE":
                    AddLine(tr, space, x - 360, y, x - 150, y, color);
                    AddLine(tr, space, x + 150, y, x + 360, y, color);
                    AddThickLine(tr, space, x - 150, y - 95, x - 150, y + 95, 10.0, color);
                    AddThickLine(tr, space, x + 150, y - 95, x + 150, y + 95, 10.0, color);
                    AddLine(tr, space, x - 150, y - 95, x + 150, y + 95, color);
                    AddLine(tr, space, x - 150, y + 95, x + 150, y - 95, color);
                    AddLine(tr, space, x, y, x, y + 145, color);
                    AddThickLine(tr, space, x - 65, y + 145, x + 65, y + 145, 12.0, color);
                    break;

                case "SPRINKLER":
                    AddCircle(tr, space, x, y, 105.0, color);
                    AddCircle(tr, space, x, y, 40.0, color);
                    AddLine(tr, space, x - 165, y, x + 165, y, color);
                    AddLine(tr, space, x, y - 165, x, y + 165, color);
                    break;

                case "ZCV":
                    AddBox(tr, space, x - 280, y - 110, x + 280, y + 110, 12.0, color);
                    AddCircle(tr, space, x - 150, y, 50.0, color);
                    AddCircle(tr, space, x + 150, y, 50.0, color);
                    AddLine(tr, space, x - 50, y - 65, x + 50, y + 65, color);
                    AddLine(tr, space, x - 50, y + 65, x + 50, y - 65, color);
                    break;

                case "FIRE_PUMP":
                    AddBox(tr, space, x - 310, y - 145, x + 310, y + 145, 14.0, color);
                    AddCircle(tr, space, x - 130, y + 55, 50.0, color);
                    AddCircle(tr, space, x - 130, y - 55, 50.0, color);
                    AddBox(tr, space, x + 30, y - 80, x + 250, y + 80, 0.0, color);
                    break;

                case "FIRE_EQ":
                    AddBox(tr, space, x - 240, y - 115, x + 240, y + 115, 12.0, color);
                    AddLine(tr, space, x - 240, y - 115, x + 240, y + 115, color);
                    AddLine(tr, space, x - 240, y + 115, x + 240, y - 115, color);
                    break;

                case "GAS_CYL":
                    AddBox(tr, space, x - 290, y - 105, x + 290, y + 105, 10.0, color);
                    AddCircle(tr, space, x - 170, y, 65.0, color);
                    AddCircle(tr, space, x, y, 65.0, color);
                    AddCircle(tr, space, x + 170, y, 65.0, color);
                    AddThickLine(tr, space, x - 240, y + 145, x + 260, y + 145, 12.0, color);
                    break;

                case "GAS_NOZZLE":
                    AddCircle(tr, space, x, y, 75.0, color);
                    AddLine(tr, space, x - 180, y, x + 180, y, color);
                    AddLine(tr, space, x, y - 160, x, y + 160, color);
                    break;

                case "GAS_PANEL":
                    AddBox(tr, space, x - 190, y - 115, x + 190, y + 115, 12.0, color);
                    AddLine(tr, space, x - 190, y, x + 190, y, color);
                    AddCircle(tr, space, x - 80, y + 55, 25.0, color);
                    AddCircle(tr, space, x + 80, y + 55, 25.0, color);
                    break;

                case "DRAIN_ACC":
                    AddBox(tr, space, x - 135, y - 135, x + 135, y + 135, 12.0, color);
                    AddCircle(tr, space, x, y, 90.0, color);
                    AddLine(tr, space, x - 90, y, x + 90, y, color);
                    AddLine(tr, space, x, y - 90, x, y + 90, color);
                    break;

                case "WATER_ACC":
                    AddCircle(tr, space, x, y, 115.0, color);
                    AddThickLine(tr, space, x - 250, y, x - 115, y, 10.0, color);
                    AddThickLine(tr, space, x + 115, y, x + 250, y, 10.0, color);
                    break;

                case "DUCT_INSUL":
                    AddLine(tr, space, x - 400, y + 75, x + 400, y + 75, 4);
                    AddLine(tr, space, x - 400, y - 75, x + 400, y - 75, 4);
                    AddThickLine(tr, space, x - 400, y + 130, x + 400, y + 130, 8.0, color);
                    AddThickLine(tr, space, x - 400, y - 130, x + 400, y - 130, 8.0, color);
                    for (double dx = -340; dx <= 300; dx += 110)
                    {
                        AddLine(tr, space, x + dx, y + 75, x + dx + 55, y + 130, color);
                        AddLine(tr, space, x + dx, y - 75, x + dx + 55, y - 130, color);
                    }
                    break;

                case "FA_DET":
                    AddCircle(tr, space, x, y, 125.0, color);
                    AddCircle(tr, space, x, y, 95.0, color);
                    AddText(tr, space, "S", new Point3d(x, y, 0), 95.0, AttachmentPoint.MiddleCenter, color);
                    break;

                case "FACP":
                    AddBox(tr, space, x - 250, y - 135, x + 250, y + 135, 14.0, color);
                    AddBox(tr, space, x - 210, y + 15, x + 10, y + 105, 6.0, 4);
                    AddCircle(tr, space, x + 110, y + 75, 22.0, color);
                    AddCircle(tr, space, x + 180, y + 75, 22.0, 2);
                    AddLine(tr, space, x - 250, y - 20, x + 250, y - 20, color);
                    break;

                case "FA_MOD":
                    AddBox(tr, space, x - 125, y - 125, x + 125, y + 125, 12.0, color);
                    AddThickLine(tr, space, x + 125, y, x + 250, y, 10.0, color);
                    AddText(tr, space, "M", new Point3d(x, y, 0), 90.0, AttachmentPoint.MiddleCenter, color);
                    break;

                case "FA_SRN":
                    AddBox(tr, space, x - 150, y - 65, x - 55, y + 65, 10.0, color);
                    AddThickLine(tr, space, x - 55, y + 65, x + 90, y + 130, 12.0, color);
                    AddThickLine(tr, space, x - 55, y - 65, x + 90, y - 130, 12.0, color);
                    AddThickLine(tr, space, x + 90, y - 130, x + 90, y + 130, 12.0, color);
                    break;

                case "FA_MCP":
                    AddBox(tr, space, x - 125, y - 125, x + 125, y + 125, 14.0, color);
                    AddLine(tr, space, x, y - 95, x + 95, y, color);
                    AddLine(tr, space, x + 95, y, x, y + 95, color);
                    AddLine(tr, space, x, y + 95, x - 95, y, color);
                    AddLine(tr, space, x - 95, y, x, y - 95, color);
                    break;

                case "FA_CABLE":
                case "CO_CABLE":
                    AddThickLine(tr, space, x - 410, y, x + 410, y, 16.0, color);
                    AddLine(tr, space, x + 40, y, x - 45, y + 65, color);
                    AddLine(tr, space, x + 40, y, x - 45, y - 65, color);
                    break;

                case "COCP":
                    AddBox(tr, space, x - 240, y - 130, x + 240, y + 130, 14.0, color);
                    AddBox(tr, space, x - 200, y + 15, x + 20, y + 95, 6.0, 3);
                    AddCircle(tr, space, x + 120, y + 65, 22.0, 3);
                    AddCircle(tr, space, x + 185, y + 65, 22.0, 2);
                    break;

                case "CO_SENS":
                    AddCircle(tr, space, x, y, 125.0, color);
                    AddText(tr, space, "CO", new Point3d(x, y, 0), 82.0, AttachmentPoint.MiddleCenter, color);
                    break;

                case "CO_SIGN":
                    AddBox(tr, space, x - 250, y - 95, x + 250, y + 95, 12.0, color);
                    AddText(tr, space, "CO", new Point3d(x, y, 0), 82.0, AttachmentPoint.MiddleCenter, 4);
                    break;

                case "LS_WALL":
                    AddThickLine(tr, space, x - 410, y, x + 410, y, 22.0, color);
                    AddLine(tr, space, x - 220, y - 85, x - 140, y + 85, color);
                    AddLine(tr, space, x - 150, y - 85, x - 70, y + 85, color);
                    AddLine(tr, space, x + 100, y - 85, x + 180, y + 85, color);
                    AddLine(tr, space, x + 170, y - 85, x + 250, y + 85, color);
                    break;

                case "LS_OCC":
                    AddCircle(tr, space, x - 160, y, 105.0, 4);
                    AddBox(tr, space, x - 25, y - 95, x + 340, y + 95, 8.0, 4);
                    AddText(tr, space, "OCC", new Point3d(x + 155, y, 0), 75.0, AttachmentPoint.MiddleCenter, 3);
                    break;

                case "LS_STAIR":
                    AddBox(tr, space, x - 240, y - 130, x + 240, y + 130, 12.0, color);
                    for (double sx = -150; sx <= 150; sx += 75)
                        AddLine(tr, space, x + sx, y - 130, x + sx, y + 130, color);
                    break;

                case "LS_TRAVEL":
                    AddThickLine(tr, space, x - 380, y - 70, x + 60, y - 70, 12.0, color);
                    AddThickLine(tr, space, x + 60, y - 70, x + 60, y + 95, 12.0, color);
                    AddThickLine(tr, space, x + 60, y + 95, x + 360, y + 95, 12.0, color);
                    AddLine(tr, space, x + 360, y + 95, x + 275, y + 145, color);
                    AddLine(tr, space, x + 360, y + 95, x + 275, y + 45, color);
                    break;

                case "LS_EXIT":
                    AddBox(tr, space, x - 230, y - 95, x + 230, y + 95, 12.0, color);
                    AddText(tr, space, "EXIT", new Point3d(x, y, 0), 82.0, AttachmentPoint.MiddleCenter, color);
                    break;

                case "LS_FE":
                    AddCircle(tr, space, x, y, 110.0, color);
                    AddThickLine(tr, space, x - 75, y - 75, x + 75, y + 75, 12.0, color);
                    AddThickLine(tr, space, x - 75, y + 75, x + 75, y - 75, 12.0, color);
                    break;

                default:
                    AddCircle(tr, space, x, y, 95.0, color);
                    AddLine(tr, space, x - 70, y - 70, x + 70, y + 70, color);
                    AddLine(tr, space, x - 70, y + 70, x + 70, y - 70, color);
                    break;
            }
        }

        private static void EnsureLegendLayer(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(LegendLayer))
                {
                    lt.UpgradeOpen();
                    var ltr = new LayerTableRecord
                    {
                        Name = LegendLayer,
                        Color = Color.FromColorIndex(ColorMethod.ByAci, 7)
                    };
                    lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                }
                tr.Commit();
            }
        }

        private static void AddBox(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short color)
        {
            var pl = new DbPolyline(4);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y1), 0, thick, thick);
            pl.AddVertexAt(2, new Point2d(x2, y2), 0, thick, thick);
            pl.AddVertexAt(3, new Point2d(x1, y2), 0, thick, thick);
            pl.Closed = true;
            pl.Layer = LegendLayer;
            pl.ColorIndex = color;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddLine(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, short color)
        {
            var l = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0))
            {
                Layer = LegendLayer,
                ColorIndex = color
            };
            space.AppendEntity(l);
            tr.AddNewlyCreatedDBObject(l, true);
        }

        private static void AddThickLine(Transaction tr, BlockTableRecord space, double x1, double y1, double x2, double y2, double thick, short color)
        {
            var pl = new DbPolyline(2);
            pl.AddVertexAt(0, new Point2d(x1, y1), 0, thick, thick);
            pl.AddVertexAt(1, new Point2d(x2, y2), 0, thick, thick);
            pl.Layer = LegendLayer;
            pl.ColorIndex = color;
            space.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        private static void AddCircle(Transaction tr, BlockTableRecord space, double cx, double cy, double r, short color)
        {
            var c = new Circle(new Point3d(cx, cy, 0), Vector3d.ZAxis, r)
            {
                Layer = LegendLayer,
                ColorIndex = color
            };
            space.AppendEntity(c);
            tr.AddNewlyCreatedDBObject(c, true);
        }

        private static void AddText(Transaction tr, BlockTableRecord space, string text, Point3d loc, double height, AttachmentPoint attach, short color)
        {
            var mt = new MText
            {
                Layer = LegendLayer,
                Location = loc,
                TextHeight = height,
                Attachment = attach,
                ColorIndex = color,
                Contents = text
            };
            space.AppendEntity(mt);
            tr.AddNewlyCreatedDBObject(mt, true);
        }
    }

    public class MepLegendCommands
    {
        [CommandMethod("INSERT_LEGEND_HVAC")]
        public void InsertHvacLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.HVAC, "HVAC DUCTWORK & EQUIPMENT LEGEND"); }

        [CommandMethod("INSERT_LEGEND_PIPING")]
        public void InsertPipingLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.Piping, "MEP PIPING & PLUMBING LEGEND"); }

        [CommandMethod("INSERT_LEGEND_FIRE")]
        public void InsertFireLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.FireFighting, "FIRE FIGHTING & GAS SUPPRESSION LEGEND"); }

        [CommandMethod("INSERT_LEGEND_FA")]
        public void InsertFireAlarmLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.FireAlarm, "FIRE ALARM ADDRESSABLE LEGEND"); }

        [CommandMethod("INSERT_LEGEND_CO")]
        public void InsertCoSystemLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.CoSystem, "CO GAS DETECTION SYSTEM LEGEND"); }

        [CommandMethod("INSERT_LEGEND_LS")]
        public void InsertLifeSafetyLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.LifeSafety, "LIFE SAFETY & EGRESS LEGEND"); }

        [CommandMethod("INSERT_LEGEND_ALL")]
        public void InsertFullLegend() { if (!LicenseGuard.EnsureAuthorized()) return; RunLegend(LegendSection.All, "MASTER MEP PROJECT LEGEND"); }

        private void RunLegend(LegendSection section, string title)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            bool forceStandard = false;
            Point3d insertPt;

            while (true)
            {
                string modeLabel = forceStandard ? "Standard Template" : "Auto-Scan Drawing";
                var opts = new PromptPointOptions($"\nPick top-left corner for {title} [Mode: {modeLabel}] or ");
                opts.Keywords.Add("Standard");
                opts.Keywords.Add("Auto");

                PromptPointResult ppr = ed.GetPoint(opts);
                if (ppr.Status == PromptStatus.Keyword)
                {
                    forceStandard = (ppr.StringResult == "Standard");
                    continue;
                }
                if (ppr.Status != PromptStatus.OK) return;

                insertPt = new Point3d(ppr.Value.X, ppr.Value.Y, 0.0);
                break;
            }

            List<LegendRowItem> rows = MepLegendScanner.ScanDrawing(db, section, forceStandard);
            MepLegendDrawer.DrawLegendTable(db, insertPt, title, rows);
            ed.WriteMessage($"\n[MEP Legend] Generated '{title}' with {rows.Count} row(s).");
        }
    }
}
