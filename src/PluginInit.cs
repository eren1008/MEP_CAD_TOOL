using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(HvacDuctPlugin.PluginInit))]
[assembly: CommandClass(typeof(HvacDuctPlugin.LicenseCommands))]

[assembly: CommandClass(typeof(HvacDuctPlugin.AutoUpdaterCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowPaletteCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowDuctPipeCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlow3DClashAndTakeoffCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DuctRoutingCommand))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DuctBranchCommand))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DuctAccessoriesCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DuctTerminalsCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.HvacEquipmentCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DuctInsulationAndCfmCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.PipeRoutingCommand))]
[assembly: CommandClass(typeof(HvacDuctPlugin.PipeBranchCommand))]
[assembly: CommandClass(typeof(HvacDuctPlugin.PipeAccessoriesCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.FireSprinklerAutoLayoutCommand))]
[assembly: CommandClass(typeof(HvacDuctPlugin.FireSuppressionCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.FirePumpCalculatorCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.FireAlarmAndCoCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ElectricalElvCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.LifeSafetyCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.AutoDuctDesignCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ArchPlanScannerCommands))]

[assembly: CommandClass(typeof(HvacDuctPlugin.ArchDxfAutoDesignCommands))]

[assembly: CommandClass(typeof(HvacDuctPlugin.AutoLifeSafetyCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.AutoFireFightingPlanCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepLegendCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DeveloperInfoCommands))]

namespace HvacDuctPlugin
{
    public class PluginInit : IExtensionApplication
    {
        private static readonly HashSet<string> ProtectedTabIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "HVAC_MEP_COMBINED_TAB",
            "FIRE_FIGHTING_TAB",
            "FIRE_ALARM_CO_TAB",
            "LIFE_SAFETY_TAB",
            "MEP_LEGENDS_TAB"
        };

        private DispatcherTimer _tabWatcher;
        private string _lastActiveTabId = "";
        private bool _startupAuthShown = false;

        private static PluginInit _instance;

        public void Initialize()
        {
            _instance = this;
            AcadApp.Idle += OnAutoCadIdle;
        }

        private void OnAutoCadIdle(object sender, EventArgs e)
        {
            if (ComponentManager.Ribbon != null)
            {
                AcadApp.Idle -= OnAutoCadIdle;
                EnsureAllRibbonTabs();
                StartTabAndStartupAuthWatcher();
                OnlineUpdateService.CheckQuietlyOnStartupAsync();
            }
        }

        public static void RestoreAllTabsNow()
        {
            try { _instance?.EnsureAllRibbonTabs(); } catch { }
        }

        private void EnsureAllRibbonTabs()
        {
            if (ComponentManager.Ribbon == null) return;
            CreateHvacAndMepTab();
            CreateFireFightingTab();
            CreateFireAlarmAndCoTab();
            CreateLifeSafetyTab();
            CreateLegendsTab();
        }

        /// <summary>
        /// يفتح شاشة تسجيل الدخول/التفعيل تلقائياً عند فتح البرنامج لأول مرة، وكذلك عند الضغط على أي تبويب من تبويبات الإضافة
        /// </summary>
        private void StartTabAndStartupAuthWatcher()
        {
            _tabWatcher = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };

            _tabWatcher.Tick += (s, e) =>
            {
                try
                {
                    // استعادة تلقائية للتبويبات الخمسة إذا أعاد أوتوكاد 2027 تحميل الـ Ribbon أو بدّل الـ Workspace
                    var curRibbon = ComponentManager.Ribbon;
                    if (curRibbon != null && curRibbon.FindTab("HVAC_MEP_COMBINED_TAB") == null)
                    {
                        EnsureAllRibbonTabs();
                    }

                    if (!_startupAuthShown)
                    {
                        _startupAuthShown = true;
                        if (!LicenseGuard.IsSessionAuthorized())
                        {
                            _tabWatcher.Stop();
                            LicenseGuard.EnsureAuthorized();
                            _lastActiveTabId = ComponentManager.Ribbon?.ActiveTab?.Id ?? "";
                            _tabWatcher.Start();
                            return;
                        }
                    }

                    string activeId = ComponentManager.Ribbon?.ActiveTab?.Id ?? "";
                    if (activeId != _lastActiveTabId)
                    {
                        _lastActiveTabId = activeId;
                        if (ProtectedTabIds.Contains(activeId) && !LicenseGuard.IsSessionAuthorized())
                        {
                            _tabWatcher.Stop();
                            LicenseGuard.EnsureAuthorized();
                            _tabWatcher.Start();
                        }
                    }
                }
                catch { }
            };

            _tabWatcher.Start();
        }

        // =====================================================================
        // التابة الأولى: HVAC & MEP
        // =====================================================================
        private void CreateHvacAndMepTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "HVAC_MEP_COMBINED_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = "HVAC & MEP",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            var flowPanel = new RibbonPanelSource { Title = "MEP FLOW BIM" };
            tab.Panels.Add(new RibbonPanel { Source = flowPanel });
            flowPanel.Items.Add(CreateRibbonButton("MEP FLOW\nSide Panel", "MEP_FLOW_PANEL "));
            flowPanel.Items.Add(CreateRibbonButton("3D BIM\nView", "MEPFLOW_3D_VIEW "));
            flowPanel.Items.Add(CreateRibbonButton("3D Clash\nCheck", "MEPFLOW_CLASH_CHECK "));
            flowPanel.Items.Add(CreateRibbonButton("Select\nNetwork", "MEPFLOW_SELECT_NETWORK "));
            flowPanel.Items.Add(CreateRibbonButton("SMACNA\nTakeoff", "MEPFLOW_TAKEOFF "));

            var ductPanel = new RibbonPanelSource { Title = "Duct Routing" };
            tab.Panels.Add(new RibbonPanel { Source = ductPanel });
            ductPanel.Items.Add(CreateRibbonButton("Auto HVAC\nFrom Arch DXF", "AUTO_HVAC_FROM_ARCH "));

            ductPanel.Items.Add(CreateRibbonButton("Auto Duct\nDesign", "AUTO_DUCT_DESIGN "));
            ductPanel.Items.Add(CreateRibbonButton("Draw\nDuct", "DRAW_DUCT_CONT "));
            ductPanel.Items.Add(CreateRibbonButton("Duct CFM\n& Velocity", "TAG_DUCT_CFM "));
            ductPanel.Items.Add(CreateRibbonButton("Duct\nInsulation", "ADD_DUCT_INSULATION "));
            ductPanel.Items.Add(CreateRibbonButton("Branch\n(Shoe/Tap)", "DRAW_DUCT_BRANCH "));

            var ductAccPanel = new RibbonPanelSource { Title = "Duct Acc." };
            tab.Panels.Add(new RibbonPanel { Source = ductAccPanel });
            ductAccPanel.Items.Add(CreateRibbonButton("Volume\nDamper", "INSERT_VCD "));
            ductAccPanel.Items.Add(CreateRibbonButton("Fire\nDamper", "INSERT_FD "));
            ductAccPanel.Items.Add(CreateRibbonButton("Fire/Smoke\nDamper", "INSERT_FSD "));

            var termPanel = new RibbonPanelSource { Title = "Air Terminals" };
            tab.Panels.Add(new RibbonPanel { Source = termPanel });
            termPanel.Items.Add(CreateRibbonButton("Side\nGrille", "INSERT_SIDE_GRILLE "));
            termPanel.Items.Add(CreateRibbonButton("Ceiling\nDiffuser", "INSERT_CEILING_DIFF "));

            var hvacEqPanel = new RibbonPanelSource { Title = "HVAC Equip." };
            tab.Panels.Add(new RibbonPanel { Source = hvacEqPanel });
            hvacEqPanel.Items.Add(CreateRibbonButton("Smoke Fan\n(SEF/Jet)", "INSERT_SEF "));
            hvacEqPanel.Items.Add(CreateRibbonButton("AHU /\nFCU", "INSERT_AHU "));

            var pipePanel = new RibbonPanelSource { Title = "MEP Piping" };
            tab.Panels.Add(new RibbonPanel { Source = pipePanel });
            pipePanel.Items.Add(CreateRibbonButton("Steel /\nCHW Pipe", "DRAW_PIPE_STEEL "));
            pipePanel.Items.Add(CreateRibbonButton("PVC\nDrainage", "DRAW_PIPE_PVC "));
            pipePanel.Items.Add(CreateRibbonButton("PPR\nWater", "DRAW_PIPE_PPR "));
            pipePanel.Items.Add(CreateRibbonButton("HDPE\nPipe", "DRAW_PIPE_HDPE "));
            pipePanel.Items.Add(CreateRibbonButton("Pipe Branch\n(Tee/Wye)", "DRAW_PIPE_BRANCH "));

            var valvePanel = new RibbonPanelSource { Title = "Valves & Drain" };
            tab.Panels.Add(new RibbonPanel { Source = valvePanel });
            valvePanel.Items.Add(CreateRibbonButton("Valves &\nCleanout", "INSERT_PIPE_VALVE "));
            valvePanel.Items.Add(CreateRibbonButton("Pipe Riser\n(Up/Down)", "INSERT_PIPE_RISER "));
            valvePanel.Items.Add(CreateRibbonButton("Drain Acc.\n(FD/MH/CO)", "INSERT_DRAIN_ACC "));
            valvePanel.Items.Add(CreateRibbonButton("Water Acc.\n(Pump/WM)", "INSERT_WATER_ACC "));

            var aboutPanel = new RibbonPanelSource { Title = "About & License" };
            tab.Panels.Add(new RibbonPanel { Source = aboutPanel });
            aboutPanel.Items.Add(CreateRibbonButton("Account\n& License", "MEP_LICENSE_LOGIN "));
            aboutPanel.Items.Add(CreateRibbonButton("تحديث\nUpdate", "MEP_CHECK_UPDATE "));

            aboutPanel.Items.Add(CreateRibbonButton("Show\nCard", "ABOUT_MEP_DEV "));
        }

        // =====================================================================
        // التابة الثانية: Fire Fighting
        // =====================================================================
        private void CreateFireFightingTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "FIRE_FIGHTING_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = "Fire Fighting",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            var spkPanel = new RibbonPanelSource { Title = "Sprinkler Network" };
            tab.Panels.Add(new RibbonPanel { Source = spkPanel });
            spkPanel.Items.Add(CreateRibbonButton("Auto Fire\nFrom Arch DXF", "AUTO_FIRE_FROM_ARCH "));

            spkPanel.Items.Add(CreateRibbonButton("Auto Fire\nPlan", "AUTO_FIRE_PLAN "));
            spkPanel.Items.Add(CreateRibbonButton("Auto Sprinkler\nLayout", "AUTO_SPRINKLER_LAYOUT "));
            spkPanel.Items.Add(CreateRibbonButton("Manual\nSprinkler", "INSERT_SPRINKLER "));
            spkPanel.Items.Add(CreateRibbonButton("Fire Steel\nPipe", "DRAW_PIPE_FIRE "));
            spkPanel.Items.Add(CreateRibbonButton("Pipe Branch\n(Tee/Wye)", "DRAW_PIPE_BRANCH "));

            var ffEqPanel = new RibbonPanelSource { Title = "Fire Valves & Equipment" };
            tab.Panels.Add(new RibbonPanel { Source = ffEqPanel });
            ffEqPanel.Items.Add(CreateRibbonButton("Fire\nValves", "INSERT_FIRE_VALVE "));
            ffEqPanel.Items.Add(CreateRibbonButton("ZCV\nAssembly", "INSERT_ZCV "));
            ffEqPanel.Items.Add(CreateRibbonButton("Fire\nPump Set", "INSERT_FIRE_PUMP "));
            ffEqPanel.Items.Add(CreateRibbonButton("FHC / LV\nHydrant", "INSERT_FIRE_EQ "));

            var gasPanel = new RibbonPanelSource { Title = "CO2 & Gas Systems" };
            tab.Panels.Add(new RibbonPanel { Source = gasPanel });
            gasPanel.Items.Add(CreateRibbonButton("Gas Pipe\n(CO2/FM200)", "DRAW_PIPE_GAS "));
            gasPanel.Items.Add(CreateRibbonButton("Gas\nCylinders", "INSERT_GAS_CYL "));
            gasPanel.Items.Add(CreateRibbonButton("Gas\nNozzle", "INSERT_GAS_NOZZLE "));
            gasPanel.Items.Add(CreateRibbonButton("Gas Panel\n& Alarm", "INSERT_GAS_PANEL "));

            var calcPanel = new RibbonPanelSource { Title = "Pump Calculator" };
            tab.Panels.Add(new RibbonPanel { Source = calcPanel });
            calcPanel.Items.Add(CreateRibbonButton("Fire Pump\nCalculator", "FIRE_PUMP_CALC "));
        }

        // =====================================================================
        // التابة الثالثة: Fire Alarm System
        // =====================================================================
        private void CreateFireAlarmAndCoTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "FIRE_ALARM_CO_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = "Fire Alarm System",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            var faAutoPanel = new RibbonPanelSource { Title = "Fire Alarm Addressable" };
            tab.Panels.Add(new RibbonPanel { Source = faAutoPanel });
            faAutoPanel.Items.Add(CreateRibbonButton("Auto FA\nFrom Arch DXF", "AUTO_FA_FROM_ARCH "));

            faAutoPanel.Items.Add(CreateRibbonButton("Auto Fire Alarm\nAddressable", "AUTO_FIRE_ALARM "));
            faAutoPanel.Items.Add(CreateRibbonButton("Manual\nDetector", "INSERT_FA_DETECTOR "));
            faAutoPanel.Items.Add(CreateRibbonButton("FA Loop\nCable", "DRAW_FA_CABLE "));

            var faDevPanel = new RibbonPanelSource { Title = "FA Panel & Devices" };
            tab.Panels.Add(new RibbonPanel { Source = faDevPanel });
            faDevPanel.Items.Add(CreateRibbonButton("FACP /\nRepeater", "INSERT_FACP "));
            faDevPanel.Items.Add(CreateRibbonButton("Modules\n(CM/MM/ISO)", "INSERT_FA_MODULE "));
            faDevPanel.Items.Add(CreateRibbonButton("Siren &\nCall Point", "INSERT_FA_NOTIF "));

            var coPanel = new RibbonPanelSource { Title = "CO Gas System" };
            tab.Panels.Add(new RibbonPanel { Source = coPanel });
            coPanel.Items.Add(CreateRibbonButton("Auto CO\nSystem", "AUTO_CO_LAYOUT "));
            coPanel.Items.Add(CreateRibbonButton("CO Panel\n(COCP)", "INSERT_CO_PANEL "));
            coPanel.Items.Add(CreateRibbonButton("CO Devices\n(Sens/Sign)", "INSERT_CO_DEVICE "));
            coPanel.Items.Add(CreateRibbonButton("CO Loop\nCable", "DRAW_CO_CABLE "));

            var elvPanel = new RibbonPanelSource { Title = "Power, LTG & ELV" };
            tab.Panels.Add(new RibbonPanel { Source = elvPanel });
            elvPanel.Items.Add(CreateRibbonButton("Auto Power\n& ELV Plan", "AUTO_ELV_POWER_FROM_ARCH "));
            elvPanel.Items.Add(CreateRibbonButton("Power\nSockets", "INSERT_POWER_SOCKET "));
            elvPanel.Items.Add(CreateRibbonButton("Lighting\nFixtures", "INSERT_LIGHTING "));
            elvPanel.Items.Add(CreateRibbonButton("CCTV\nCameras", "INSERT_CCTV "));
            elvPanel.Items.Add(CreateRibbonButton("Data &\nTelephone", "INSERT_DATA_TEL "));
        }

        // =====================================================================
        // التابة الرابعة: Life Safety
        // =====================================================================
        private void CreateLifeSafetyTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "LIFE_SAFETY_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = "Life Safety",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            var wallPanel = new RibbonPanelSource { Title = "Fire Rating & Walls" };
            tab.Panels.Add(new RibbonPanel { Source = wallPanel });
            wallPanel.Items.Add(CreateRibbonButton("Auto LS\nFrom Arch DXF", "AUTO_LS_FROM_ARCH "));

            wallPanel.Items.Add(CreateRibbonButton("Scan Arch\nPlan", "SCAN_ARCH_PLAN "));
            wallPanel.Items.Add(CreateRibbonButton("Edit Arch\nScan", "EDIT_ARCH_SCAN "));
            wallPanel.Items.Add(CreateRibbonButton("Build Arch\nModel", "BUILD_ARCH_MODEL "));

            wallPanel.Items.Add(CreateRibbonButton("Auto Life\nSafety Plan", "AUTO_LIFE_SAFETY_PLAN "));
            wallPanel.Items.Add(CreateRibbonButton("Fire Barrier\nWalls", "LS_FIRE_WALL "));
            wallPanel.Items.Add(CreateRibbonButton("Protection\nAdvisor", "LS_PROTECTION_CHECK "));

            var occPanel = new RibbonPanelSource { Title = "Occupant Load" };
            tab.Panels.Add(new RibbonPanel { Source = occPanel });
            occPanel.Items.Add(CreateRibbonButton("Occupant\nLoad Tag", "LS_OCCUPANT_LOAD "));

            var egressPanel = new RibbonPanelSource { Title = "Egress & Travel Distance" };
            tab.Panels.Add(new RibbonPanel { Source = egressPanel });
            egressPanel.Items.Add(CreateRibbonButton("Travel Distance\n(X-Y Stairs)", "LS_TRAVEL_DISTANCE "));
            egressPanel.Items.Add(CreateRibbonButton("Common Path\n& Dead-End", "LS_COMMON_PATH "));

            var symPanel = new RibbonPanelSource { Title = "Egress Symbols" };
            tab.Panels.Add(new RibbonPanel { Source = symPanel });
            symPanel.Items.Add(CreateRibbonButton("Exit Sign &\nSymbols", "LS_EGRESS_SYMBOL "));
        }

        // =====================================================================
        // التابة الخامسة: MEP Legends
        // =====================================================================
        private void CreateLegendsTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "MEP_LEGENDS_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = "MEP Legends",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            var secPanel = new RibbonPanelSource { Title = "Discipline Legends" };
            tab.Panels.Add(new RibbonPanel { Source = secPanel });
            secPanel.Items.Add(CreateRibbonButton("HVAC\nLegend", "INSERT_LEGEND_HVAC "));
            secPanel.Items.Add(CreateRibbonButton("MEP Piping\nLegend", "INSERT_LEGEND_PIPING "));
            secPanel.Items.Add(CreateRibbonButton("Fire Fighting\nLegend", "INSERT_LEGEND_FIRE "));
            secPanel.Items.Add(CreateRibbonButton("Fire Alarm\nLegend", "INSERT_LEGEND_FA "));
            secPanel.Items.Add(CreateRibbonButton("CO System\nLegend", "INSERT_LEGEND_CO "));
            secPanel.Items.Add(CreateRibbonButton("Life Safety\nLegend", "INSERT_LEGEND_LS "));

            var masterPanel = new RibbonPanelSource { Title = "Master Legend" };
            tab.Panels.Add(new RibbonPanel { Source = masterPanel });
            masterPanel.Items.Add(CreateRibbonButton("Full Project\nLegend", "INSERT_LEGEND_ALL "));
        }

        private RibbonButton CreateRibbonButton(string text, string command)
        {
            return new RibbonButton
            {
                Text = text,
                ShowText = true,
                Size = RibbonItemSize.Large,
                Orientation = Orientation.Vertical,
                CommandParameter = command,
                CommandHandler = new RibbonCommandHandler()
            };
        }

        public void Terminate()
        {
            if (_tabWatcher != null)
            {
                _tabWatcher.Stop();
                _tabWatcher = null;
            }
        }
    }

    public class RibbonCommandHandler : ICommand
    {
        public bool CanExecute(object parameter) => true;

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }

        public void Execute(object parameter)
        {
            string cmd = null;

            if (parameter is RibbonCommandItem item && item.CommandParameter is string paramCmd)
                cmd = paramCmd;
            else if (parameter is string directCmd)
                cmd = directCmd;

            if (string.IsNullOrWhiteSpace(cmd))
                return;

            string trimmed = cmd.Trim();

            // السماح لزر About وزر License بالفتح مباشرة، وفرض تسجيل الدخول والتفعيل على كل الأزرار الأخرى
            if (!string.Equals(trimmed, "ABOUT_MEP_DEV", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "MEP_LICENSE_LOGIN", StringComparison.OrdinalIgnoreCase) &&

                !string.Equals(trimmed, "MEP_CHECK_UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                if (!LicenseGuard.EnsureAuthorized())
                    return;
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                doc.SendStringToExecute("\x03\x03" + trimmed + " ", true, false, true);
            }
        }
    }

    public class DeveloperInfoCommands
    {
        [CommandMethod("ABOUT_MEP_DEV")]
        public void ShowDeveloperCard()
        {
            var licStatus = LicenseCryptoStore.EvaluateCurrentStatus(updateClockIfValid: false);

            var win = new Window
            {
                Title = "About - Eng. Ahmed Reda",
                Width = 460,
                Height = 315,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(28, 32, 38))
            };

            var root = new StackPanel
            {
                Margin = new Thickness(24),
                VerticalAlignment = VerticalAlignment.Center
            };

            root.Children.Add(new TextBlock
            {
                Text = "Prepared by eng.ahmed reda",
                Foreground = Brushes.White,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Senior mechanical engineer",
                Foreground = new SolidColorBrush(Color.FromRgb(120, 200, 255)),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });

            root.Children.Add(new TextBlock
            {
                Text = "+966567161956",
                Foreground = new SolidColorBrush(Color.FromRgb(230, 230, 230)),
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Hello world ĂĦmęd Řęďà",
                Foreground = new SolidColorBrush(Color.FromRgb(255, 210, 100)),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            });

            root.Children.Add(new TextBlock
            {
                Text = $"Version: v{LicenseConfig.CurrentVersion}\nLicense: {licStatus.StatusMessage}",
                Foreground = new SolidColorBrush(licStatus.IsValid ? Color.FromRgb(120, 240, 165) : Color.FromRgb(255, 145, 115)),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var copyBtn = new Button
            {
                Content = "Copy Info",
                Width = 105,
                Height = 32,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(Color.FromRgb(45, 125, 210)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0)
            };
            copyBtn.Click += (s, e) =>
            {
                Clipboard.SetText(
                    "Prepared by eng.ahmed reda\r\n" +
                    "Senior mechanical engineer\r\n" +
                    "+966567161956\r\n" +
                    "Hello world ĂĦmęd Řęďà");
                copyBtn.Content = "Copied!";
            };

            var licBtn = new Button
            {
                Content = "License / Login",
                Width = 115,
                Height = 32,
                Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(Color.FromRgb(35, 150, 95)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0)
            };
            licBtn.Click += (s, e) => { win.Close(); LicenseGuard.EnsureAuthorized(forceOpenDialog: true); };

            var closeBtn = new Button
            {
                Content = "Close",
                Width = 85,
                Height = 32,
                Background = new SolidColorBrush(Color.FromRgb(70, 76, 86)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0)
            };
            closeBtn.Click += (s, e) => win.Close();

            btnRow.Children.Add(copyBtn);
            btnRow.Children.Add(licBtn);
            btnRow.Children.Add(closeBtn);
            root.Children.Add(btnRow);

            win.Content = root;
            AcadApp.ShowModalWindow(win);
        }
    }
}
