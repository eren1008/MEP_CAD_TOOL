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
using HvacDuctPlugin.UI;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using SysException = System.Exception;

// ==========================================================================
//  تسجيل جميع فئات الأوامر — AutoCAD .NET API
// ==========================================================================
[assembly: ExtensionApplication(typeof(HvacDuctPlugin.PluginInit))]
[assembly: CommandClass(typeof(HvacDuctPlugin.LicenseCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.AutoUpdaterCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowPaletteCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowDuctPipeCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlow3DClashAndTakeoffCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowDuctContinueCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepFlowTopBarCommands))]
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
[assembly: CommandClass(typeof(HvacDuctPlugin.AiRebuildAndDesignCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.RevitRoomBoundaryCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.RevitRoomPlacementCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.AutoLifeSafetyCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.AutoFireFightingPlanCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.MepLegendCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.DeveloperInfoCommands))]

// أوامر الشوب دروينج التنفيذي (SD_*)
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.PipeShop.PipeShopDrawCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.DuctShop.DuctShopDrawCommands))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.SmartEdit.MepContinueResizeEngine))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.SmartEdit.MepSmartTapBranch))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.SmartEdit.MepSwapElevation))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.Hangers.HangerAutoPlacement))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.ClashChecker.MepClashDetection))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.Tagging.MepSmartTagging))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.EquipmentDetails.PumpRoomDetailEngine))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.BOQ.ContractorBOQ))]
[assembly: CommandClass(typeof(HvacDuctPlugin.ShopDrawingMode.BOQ.LegendAutoGenerator))]

// أوامر واجهة المحوّل والتدقيق الهندسي
[assembly: CommandClass(typeof(HvacDuctPlugin.UI.WorkspaceSwitcherCommands))]

// أوامر وضع التصميم الاستشاري (DES_*)
[assembly: CommandClass(typeof(HvacDuctPlugin.DesignMode.DesignModeCommands))]

namespace HvacDuctPlugin
{
    public class PluginInit : IExtensionApplication
    {
        private static readonly HashSet<string> ProtectedTabIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "HVAC_MEP_COMBINED_TAB"
        };

        private static bool _initialized = false;
        private static readonly object _initLock = new object();

        private DispatcherTimer _tabWatcher;
        private string _lastActiveTabId = "";
        private bool _startupAuthShown = false;

        private static PluginInit _instance;
        private RibbonPanel _commonPanel;
        private RibbonPanel _aboutPanel;
        private readonly List<RibbonPanel> _designPanels = new List<RibbonPanel>();
        private readonly List<RibbonPanel> _shopPanels = new List<RibbonPanel>();

        private bool _uiBootstrapped = false;

        private static void WriteStartupLog(string msg)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MepCadTool");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "startup_log.txt");
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}";
                System.IO.File.AppendAllText(path, line);
            }
            catch { }
        }

        public void Initialize()
        {
            lock (_initLock)
            {
                if (_initialized) return;
                _instance = this;
                _initialized = true;
            }

            try
            {
                string asmLoc = System.Reflection.Assembly.GetExecutingAssembly().Location;
                WriteStartupLog($"Initialize() called | AutoCAD={AcadApp.Version} | .NET={Environment.Version} | DLL={asmLoc}");
            }
            catch { }

            try { AcadApp.Idle += OnAutoCadIdle; } catch (SysException ex) { WriteStartupLog("Idle hook error: " + ex.Message); }
            try { ComponentManager.ItemInitialized += OnComponentItemInitialized; } catch { }

            // Start watcher immediately so the Ribbon tab is guaranteed to appear even if Idle fires before Ribbon is ready
            try { StartTabAndStartupAuthWatcher(); } catch (SysException ex) { WriteStartupLog("Watcher start error: " + ex.Message); }
            try
            {
                if (ComponentManager.Ribbon != null)
                    BootstrapUiAndServices();
            }
            catch (SysException ex) { WriteStartupLog("Immediate bootstrap error: " + ex.Message); }
        }

        private void OnComponentItemInitialized(object sender, RibbonItemEventArgs e)
        {
            try
            {
                if (ComponentManager.Ribbon != null)
                {
                    ComponentManager.ItemInitialized -= OnComponentItemInitialized;
                    BootstrapUiAndServices();
                }
            }
            catch { }
        }

        private void OnAutoCadIdle(object sender, EventArgs e)
        {
            if (ComponentManager.Ribbon != null)
            {
                try { AcadApp.Idle -= OnAutoCadIdle; } catch { }
                BootstrapUiAndServices();
            }
        }

        private void BootstrapUiAndServices()
        {
            if (_uiBootstrapped)
            {
                try { EnsureAllRibbonTabs(); } catch { }
                return;
            }
            _uiBootstrapped = true;

            try { EnsureAllRibbonTabs(); } catch (SysException ex) { WriteStartupLog("EnsureAllRibbonTabs error: " + ex); }
            try { MepSmartOverruleAndHoverHost.Register(); } catch (SysException ex) { WriteStartupLog("SmartOverrule error: " + ex.Message); }
            try { MepFlowDuctContextMenuManager.Register(); } catch (SysException ex) { WriteStartupLog("ContextMenu error: " + ex.Message); }
            try { MepTopDuctBarManager.Register(); } catch (SysException ex) { WriteStartupLog("TopBar error: " + ex.Message); }
            try { MepDuctTabSelectManager.Register(); } catch (SysException ex) { WriteStartupLog("TabSelect error: " + ex.Message); }
            try { StatusBarModeIndicator.Initialize(); } catch (SysException ex) { WriteStartupLog("StatusBar error: " + ex.Message); }

            try
            {
                var doc = AcadApp.DocumentManager?.MdiActiveDocument;
                doc?.Editor?.WriteMessage($"\n[MEP CAD Tool v{LicenseConfig.CurrentVersion}] Loaded successfully (AutoCAD {AcadApp.Version}).\n");
            }
            catch { }
        }

        public static void RestoreAllTabsNow()
        {
            try { _instance?.EnsureAllRibbonTabs(); } catch { }
        }

        private void EnsureAllRibbonTabs()
        {
            if (ComponentManager.Ribbon == null) return;
            CreateHvacAndMepTab();
            WorkspaceModeManager.ApplyModeToRibbon();
        }

        private void StartTabAndStartupAuthWatcher()
        {
            if (_tabWatcher != null) return;
            _tabWatcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _tabWatcher.Tick += OnTabWatcherTick;
            _tabWatcher.Start();
        }

        private void OnTabWatcherTick(object sender, EventArgs e)
        {
            try
            {
                var curRibbon = ComponentManager.Ribbon;
                if (curRibbon != null)
                {
                    if (!_uiBootstrapped)
                        BootstrapUiAndServices();
                    else if (curRibbon.FindTab("HVAC_MEP_COMBINED_TAB") == null)
                        EnsureAllRibbonTabs();
                }

                if (!_startupAuthShown)
                {
                    _startupAuthShown = true;
                    if (!LicenseGuard.IsSessionAuthorized())
                    {
                        LicenseGuard.EnsureAuthorized();
                        _lastActiveTabId = ComponentManager.Ribbon?.ActiveTab?.Id ?? "";
                        return;
                    }
                    else if (LicenseGuard.IsLicenseExpiringSoon())
                    {
                        LicenseGuard.ShowLicenseWarningIfNeeded();
                    }
                }

                string activeId = ComponentManager.Ribbon?.ActiveTab?.Id ?? "";
                if (activeId != _lastActiveTabId)
                {
                    _lastActiveTabId = activeId;
                    if (ProtectedTabIds.Contains(activeId) && !LicenseGuard.IsSessionAuthorized())
                    {
                        LicenseGuard.EnsureAuthorized();
                    }
                }
            }
            catch { }
        }

        private void CreateHvacAndMepTab()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            const string tabId = "HVAC_MEP_COMBINED_TAB";
            if (ribbon.FindTab(tabId) != null) return;

            var tab = new RibbonTab
            {
                Title = WorkspaceModeManager.IsDesignMode()
                    ? "HVAC & MEP [DESIGN]"
                    : "HVAC & MEP [SHOP DRAWING]",
                Id = tabId
            };
            ribbon.Tabs.Add(tab);

            _designPanels.Clear();
            _shopPanels.Clear();

            var commonPanelSrc = new RibbonPanelSource { Id = "PANEL_COMMON_FLOW", Title = "MEP FLOW & Mode" };
            commonPanelSrc.Items.Add(CreateRibbonButton("MEP FLOW\nSide Panel", "MEP_FLOW_PANEL "));
            commonPanelSrc.Items.Add(CreateRibbonButton("Top Live\nBar", "MEPFLOW_TOP_BAR "));
            commonPanelSrc.Items.Add(CreateDirectRibbonButton("Switch\nMode", () => WorkspaceSwitcherCommands.OpenSwitcherDirect()));
            commonPanelSrc.Items.Add(CreateDirectRibbonButton("Design\nMode", () =>
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToDesignMode();
                StatusBarModeIndicator.UpdateDisplay();
            }));
            commonPanelSrc.Items.Add(CreateDirectRibbonButton("Shop\nDrawing", () =>
            {
                WorkspaceModeManager.UnlockMode();
                WorkspaceModeManager.SwitchToShopDrawingMode();
                StatusBarModeIndicator.UpdateDisplay();
            }));
            _commonPanel = new RibbonPanel { Source = commonPanelSrc };

            var desArchPanel = new RibbonPanelSource { Id = "PANEL_DESIGN_ARCH", Title = "Design: Arch & Auto" };
            desArchPanel.Items.Add(CreateRibbonButton("AI Rebuild\n& Auto-Design", "AI_REBUILD_AND_AUTODESIGN "));
            desArchPanel.Items.Add(CreateRibbonButton("Read Arch\nPlan", "DES_READ_ARCH "));
            desArchPanel.Items.Add(CreateRibbonButton("Room\nReview", "DES_ROOM_REVIEW "));
            _designPanels.Add(new RibbonPanel { Source = desArchPanel });

            var desMepPanel = new RibbonPanelSource { Id = "PANEL_DESIGN_MEP", Title = "Design: Fire & HVAC" };
            desMepPanel.Items.Add(CreateRibbonButton("Fire Pump\nCalc", "DES_HYDRAULIC_CALC "));
            desMepPanel.Items.Add(CreateRibbonButton("Auto Duct\nDesign", "DES_DUCT_ROUTING "));
            _designPanels.Add(new RibbonPanel { Source = desMepPanel });

            var desSafetyPanel = new RibbonPanelSource { Id = "PANEL_DESIGN_SAFETY", Title = "Design: Safety & QA" };
            desSafetyPanel.Items.Add(CreateRibbonButton("SBC Code\nCheck", "DES_CODE_CHECK "));
            desSafetyPanel.Items.Add(CreateRibbonButton("QA\nChecklist", "DES_CHECKLIST "));
            _designPanels.Add(new RibbonPanel { Source = desSafetyPanel });

            var sdPipePanel = new RibbonPanelSource { Id = "PANEL_SHOP_PIPE", Title = "Shop: Pipe Detailing" };
            sdPipePanel.Items.Add(CreateRibbonButton("Draw Pipe\nTrue-OD", "SD_DRAW_PIPE "));
            sdPipePanel.Items.Add(CreateRibbonButton("Pipe\nOffset", "SD_PIPE_OFFSET "));
            sdPipePanel.Items.Add(CreateRibbonButton("Jump /\nRoll", "SD_JUMP_ROLL "));
            sdPipePanel.Items.Add(CreateRibbonButton("Drops &\nRisers", "SD_DROPS_RISERS "));
            sdPipePanel.Items.Add(CreateRibbonButton("Sprinkler\nArm-Over", "SD_SPRINKLER_ARM "));
            sdPipePanel.Items.Add(CreateRibbonButton("Pump Room\nDetail", "SD_PUMP_ROOM "));
            _shopPanels.Add(new RibbonPanel { Source = sdPipePanel });

            var sdDuctPanel = new RibbonPanelSource { Id = "PANEL_SHOP_DUCT", Title = "Shop: Duct & Smart Edit" };
            sdDuctPanel.Items.Add(CreateRibbonButton("Draw Duct\nShop", "SD_DRAW_DUCT "));
            sdDuctPanel.Items.Add(CreateRibbonButton("Duct Fit\n& Damper", "SD_DUCT_FITTING "));
            sdDuctPanel.Items.Add(CreateRibbonButton("Duct\nInsulation", "SD_INSULATION "));
            sdDuctPanel.Items.Add(CreateRibbonButton("Continue\nDuct", "SD_CONTINUE_DUCT "));
            sdDuctPanel.Items.Add(CreateRibbonButton("Tap\nBranch", "SD_TAP_BRANCH "));
            sdDuctPanel.Items.Add(CreateRibbonButton("Swap\nElevation", "SD_SWAP_ELEVATION "));
            _shopPanels.Add(new RibbonPanel { Source = sdDuctPanel });

            var sdCoordPanel = new RibbonPanelSource { Id = "PANEL_SHOP_COORD", Title = "Shop: Coord & BOQ" };
            sdCoordPanel.Items.Add(CreateRibbonButton("Place\nHangers", "SD_PLACE_HANGERS "));
            sdCoordPanel.Items.Add(CreateRibbonButton("Clash\nCheck", "SD_CLASH_CHECK "));
            sdCoordPanel.Items.Add(CreateRibbonButton("Clash\nFix Elev", "SD_CLASH_FIX "));
            sdCoordPanel.Items.Add(CreateRibbonButton("Smart\nTagging", "SD_TAG_PIPE "));
            sdCoordPanel.Items.Add(CreateRibbonButton("Contractor\nBOQ CSV", "SD_BOQ_EXPORT "));
            sdCoordPanel.Items.Add(CreateRibbonButton("Auto\nLegend", "SD_LEGEND_AUTO "));
            _shopPanels.Add(new RibbonPanel { Source = sdCoordPanel });

            var aboutPanelSrc = new RibbonPanelSource { Id = "PANEL_COMMON_ACCOUNT", Title = "About & License" };
            aboutPanelSrc.Items.Add(CreateRibbonButton("Account\n& License", "MEP_LICENSE_LOGIN "));
            aboutPanelSrc.Items.Add(CreateRibbonButton("تحديث\nUpdate", "MEP_CHECK_UPDATE "));
            aboutPanelSrc.Items.Add(CreateRibbonButton("Show\nCard", "ABOUT_MEP_DEV "));
            _aboutPanel = new RibbonPanel { Source = aboutPanelSrc };

            ApplyPanelsToTab(tab);
        }

        public static void RefreshRibbonForWorkspaceMode()
        {
            try
            {
                if (_instance == null || ComponentManager.Ribbon == null) return;
                var tab = ComponentManager.Ribbon.FindTab("HVAC_MEP_COMBINED_TAB");
                if (tab != null) _instance.ApplyPanelsToTab(tab);
            }
            catch { }
        }

        private void ApplyPanelsToTab(RibbonTab tab)
        {
            if (tab == null || _commonPanel == null) return;
            bool isDesign = WorkspaceModeManager.IsDesignMode();
            tab.Title = isDesign ? "HVAC & MEP [DESIGN]" : "HVAC & MEP [SHOP DRAWING]";

            tab.Panels.Clear();
            tab.Panels.Add(_commonPanel);
            foreach (var p in (isDesign ? _designPanels : _shopPanels))
            {
                p.IsVisible = true;
                tab.Panels.Add(p);
            }
            if (_aboutPanel != null) tab.Panels.Add(_aboutPanel);
        }

        private RibbonButton CreateDirectRibbonButton(string text, Action onClick)
        {
            return new RibbonButton
            {
                Text = text,
                ShowText = true,
                Size = RibbonItemSize.Large,
                Orientation = Orientation.Vertical,
                CommandHandler = new DirectActionCommandHandler(onClick)
            };
        }

        private class DirectActionCommandHandler : ICommand
        {
            private readonly Action _action;
            public DirectActionCommandHandler(Action action) { _action = action; }
            public bool CanExecute(object parameter) { return true; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public void Execute(object parameter) { try { _action?.Invoke(); } catch { } }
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
                CommandHandler = new GuardedRibbonCommandHandler(command.Trim())
            };
        }

        public void Terminate()
        {
            try
            {
                AcadApp.Idle -= OnAutoCadIdle;
                ComponentManager.ItemInitialized -= OnComponentItemInitialized;
                if (_tabWatcher != null)
                {
                    _tabWatcher.Stop();
                    _tabWatcher.Tick -= OnTabWatcherTick;
                    _tabWatcher = null;
                }
            }
            catch { }

            try { StatusBarModeIndicator.Shutdown(); } catch { }
            try { MepSmartOverruleAndHoverHost.Unregister(); } catch { }
            try { MepFlowDuctContextMenuManager.Unregister(); } catch { }
            try { MepTopDuctBarManager.Unregister(); } catch { }
            try { MepDuctTabSelectManager.Unregister(); } catch { }
        }

        private class GuardedRibbonCommandHandler : ICommand
        {
            private readonly string _command;

            public GuardedRibbonCommandHandler(string command)
            {
                _command = (command ?? "").Trim();
            }

            public bool CanExecute(object parameter) { return true; }
            public event EventHandler CanExecuteChanged { add { } remove { } }

            public void Execute(object parameter)
            {
                string cmd = _command;
                if (parameter is RibbonCommandItem item && item.CommandParameter is string paramCmd)
                    cmd = paramCmd.Trim();

                if (string.IsNullOrWhiteSpace(cmd)) return;

                bool bypass = cmd.StartsWith("ABOUT_MEP_DEV", StringComparison.OrdinalIgnoreCase)
                    || cmd.StartsWith("MEP_LICENSE_LOGIN", StringComparison.OrdinalIgnoreCase)
                    || cmd.StartsWith("MEP_CHECK_UPDATE", StringComparison.OrdinalIgnoreCase)
                    || cmd.StartsWith("MEP_MODE_", StringComparison.OrdinalIgnoreCase)
                    || cmd.StartsWith("MEPFLOW_SWITCH_MODE", StringComparison.OrdinalIgnoreCase)
                    || cmd.StartsWith("MEPFLOW_STATUS", StringComparison.OrdinalIgnoreCase);

                if (!bypass)
                {
                    if (!LicenseGuard.EnsureAuthorized()) return;
                    if (WorkspaceModeManager.GuardBlockedCommand(cmd)) return;
                }

                Document doc = AcadApp.DocumentManager?.MdiActiveDocument;
                if (doc != null)
                {
                    doc.SendStringToExecute("\x03\x03" + cmd + " ", true, false, true);
                }
            }
        }
    }

    public class RibbonCommandHandler : ICommand
    {
        public bool CanExecute(object parameter) { return true; }
        public event EventHandler CanExecuteChanged { add { } remove { } }

        public void Execute(object parameter)
        {
            if (parameter is RibbonCommandItem item && item.CommandParameter is string cmd)
            {
                string trimmed = cmd.Trim();
                bool allowDirect = trimmed.StartsWith("ABOUT_MEP_DEV", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("MEP_LICENSE_LOGIN", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("MEP_CHECK_UPDATE", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("MEP_MODE_", StringComparison.OrdinalIgnoreCase);

                if (!allowDirect)
                {
                    if (!LicenseGuard.EnsureAuthorized()) return;
                    if (WorkspaceModeManager.GuardBlockedCommand(trimmed)) return;
                }

                Document doc = AcadApp.DocumentManager?.MdiActiveDocument;
                if (doc != null)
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
