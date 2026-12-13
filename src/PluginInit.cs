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
            "HVAC_MEP_COMBINED_TAB"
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
                MepSmartOverruleAndHoverHost.Register();
                MepFlowDuctContextMenuManager.Register();
                MepTopDuctBarManager.Register();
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
            flowPanel.Items.Add(CreateRibbonButton("Top Live\nBar", "MEPFLOW_TOP_BAR "));
            flowPanel.Items.Add(CreateRibbonButton("AI Rebuild Arch\n& Auto-Design", "AI_REBUILD_AND_AUTODESIGN "));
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

            var aboutPanel = new RibbonPanelSource { Title = "About & License" };
            tab.Panels.Add(new RibbonPanel { Source = aboutPanel });
            aboutPanel.Items.Add(CreateRibbonButton("Account\n& License", "MEP_LICENSE_LOGIN "));
            aboutPanel.Items.Add(CreateRibbonButton("تحديث\nUpdate", "MEP_CHECK_UPDATE "));

            aboutPanel.Items.Add(CreateRibbonButton("Show\nCard", "ABOUT_MEP_DEV "));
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
            MepSmartOverruleAndHoverHost.Unregister();
            MepFlowDuctContextMenuManager.Unregister();
            MepTopDuctBarManager.Unregister();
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
