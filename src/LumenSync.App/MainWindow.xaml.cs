using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using LumenSync.App.Dialogs;
using LumenSync.App.Pages;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace LumenSync.App;

public sealed partial class MainWindow : Window
{
    private static readonly SolidColorBrush ConnectedDotBrush = new(ColorHelper.FromArgb(255, 34, 197, 94));
    private static readonly SolidColorBrush DisconnectedDotBrush = new(ColorHelper.FromArgb(255, 130, 140, 155));
    private static readonly SolidColorBrush SidebarConnectedIconBrush = new(ColorHelper.FromArgb(255, 52, 211, 153));

    private readonly AppWindow _appWindow;
    private readonly ObservableCollection<string> _breadcrumbs = new();
    private Action? _inPageBackAction;
    private string _currentNavTag = "home";
    private string _currentRootTitle = "Home";
    private string _lastSidebarSignature = string.Empty;
    private bool _suppressNav = true;
    private bool _suppressHeader = true;
    private bool _isHiddenInTray;
    private bool _subscriptionsDetached;
    private bool _isAnimatingClose;
    private bool _forceImmediateClose;
    private bool _isUpdateDialogOpen;
    private Flyout? _activeUpdateFlyout;
    private long _lastUpdateFlyoutClosedMs;

    public string CurrentNavTag => _currentNavTag;
    public bool IsMinimizedToTaskbar { get; private set; }
    internal Border BackdropFallbackElement => BackdropFallbackLayer;

    public MainWindow(bool startMinimized = false, string initialNavTag = "home")
    {
        InitializeComponent();

        ContentFrame.CacheSize = 0;

        IntPtr hwnd = WindowNative.GetWindowHandle(this);
        WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        PowerEfficiencyManager.SetDwmTransitionsEnabled(hwnd, PageTransitionHelper.AnimationsEnabled);

        double dpiScale = GetDpiScaleForWindow(hwnd);
        int initW = (int)Math.Round(1180.0 * dpiScale);
        int initH = (int)Math.Round(760.0 * dpiScale);
        var displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
        if (displayArea is not null)
        {
            initW = Math.Min(initW, (int)(displayArea.WorkArea.Width * 0.92));
            initH = Math.Min(initH, (int)(displayArea.WorkArea.Height * 0.92));
        }
        _appWindow.Resize(new SizeInt32(initW, initH));
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Round(620.0 * dpiScale);
            presenter.PreferredMinimumHeight = (int)Math.Round(520.0 * dpiScale);
        }

        string icoPath = Path.Combine(AppController.Current.IconDirectory, "lumensync.ico");
        if (File.Exists(icoPath)) _appWindow.SetIcon(icoPath);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        PageBreadcrumbBar.ItemsSource = _breadcrumbs;

        // Touchpad & touchscreen ergonomics: smooth wheel brightness + swipe/XButton1 back navigation
        TouchAndPadInputHelper.AttachSmoothWheelSlider(HeaderBrightnessSlider, stepPerDetent: 5.0);
        TouchAndPadInputHelper.AttachBackNavigationGestures(
            RootGrid,
            canGoBack: () => _inPageBackAction is not null || ContentFrame.CanGoBack,
            goBack: GoBackFromSubPage);

        _appWindow.Changed += OnAppWindowChanged;
        _appWindow.Closing += OnAppWindowClosing;

        AppController.Current.Engine.StateChanged += OnEngineStateChanged;
        AppController.Current.SelectedDeviceChanged += OnSelectedDeviceChanged;
        Closed += (_, _) => DetachForDisposal();

        _currentNavTag = string.IsNullOrWhiteSpace(initialNavTag) ? "home" : initialNavTag;

        if (startMinimized)
        {
            _isHiddenInTray = true;
            SystemBackdrop = null;
            _appWindow.Hide();
        }
        else
        {
            RebuildSidebarItemsIfChanged(force: true);
            SelectSidebarByTag(_currentNavTag);
            NavigateToTag(_currentNavTag, forceNavigate: true);
            RefreshHeaderAndFooter();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange || sender.Presenter is not OverlappedPresenter p) return;
        bool minimized = p.State == OverlappedPresenterState.Minimized;
        if (minimized != IsMinimizedToTaskbar)
        {
            IsMinimizedToTaskbar = minimized;
            // Pause Mica backdrop compositing and live IPC preview streaming while minimized to taskbar!
            AppController.Current.ApplyBackdropToWindow(this, minimizedOrPaused: minimized, snapImmediately: true);
            AppController.Current.Engine.SetMainWindowVisibility(!minimized);
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_forceImmediateClose)
            return;

        AppController.Current.PrepareForMainWindowClosing();

        if (!PageTransitionHelper.AnimationsEnabled)
            return;

        if (_isAnimatingClose)
        {
            args.Cancel = true;
            return;
        }

        // Play lightweight GPU-composited native Fluent exit animation before closing
        args.Cancel = true;
        _isAnimatingClose = true;
        PageTransitionHelper.AnimateWindowClose(RootGrid, isFlyout: false, () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _forceImmediateClose = true;
                Close();
            });
        });
    }

    private void DetachForDisposal()
    {
        if (_subscriptionsDetached) return;
        _subscriptionsDetached = true;
        _isHiddenInTray = true;
        _appWindow.Changed -= OnAppWindowChanged;
        _appWindow.Closing -= OnAppWindowClosing;
        AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
        AppController.Current.SelectedDeviceChanged -= OnSelectedDeviceChanged;
        _inPageBackAction = null;
        if (_activeUpdateFlyout is not null)
        {
            try { _activeUpdateFlyout.Hide(); } catch { }
            _activeUpdateFlyout = null;
        }
        ContentFrame.BackStack.Clear();
        ContentFrame.Content = null;
        NavView.MenuItems.Clear();
        AppController.Current.DetachBackdropForWindow(this);
    }

    private static double GetDpiScaleForWindow(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96) return Math.Clamp(dpi / 96.0, 1.0, 4.0);
        }
        catch { }
        return 1.0;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public void HideToTray()
    {
        _isHiddenInTray = true;
        if (_activeUpdateFlyout is not null)
        {
            try { _activeUpdateFlyout.Hide(); } catch { }
            _activeUpdateFlyout = null;
        }
        _appWindow.Hide();

        // Unload active XAML page tree & Mica backdrop while hidden in tray to minimize background RAM
        _inPageBackAction = null;
        if (_activeUpdateFlyout is not null)
        {
            try { _activeUpdateFlyout.Hide(); } catch { }
            _activeUpdateFlyout = null;
        }
        ContentFrame.BackStack.Clear();
        ContentFrame.Content = null;
        AppController.Current.ApplyBackdropToWindow(this, minimizedOrPaused: true, snapImmediately: true);
    }

    public void RestoreAndBringToFront(bool isInitialShow = false)
    {
        _isHiddenInTray = false;
        IsMinimizedToTaskbar = false;
        if (!isInitialShow)
        {
            AppController.Current.ApplyBackdropToWindow(this, minimizedOrPaused: false, snapImmediately: true);
        }
        _appWindow.Show();
        Activate();
        PageTransitionHelper.AnimateWindowOpen(RootGrid, isFlyout: false);
        if (!isInitialShow)
        {
            RebuildSidebarItemsIfChanged(force: false);
            if (ContentFrame.Content is null)
            {
                SelectSidebarByTag(_currentNavTag);
                NavigateToTag(_currentNavTag, forceNavigate: true);
            }
        }
        UpdateHeaderPaddingForNavDisplayMode();
        if (!isInitialShow)
        {
            RefreshHeaderAndFooter();
        }
    }

    public void ForceClose()
    {
        _forceImmediateClose = true;
        DetachForDisposal();
        Close();
    }

    public void SelectDeviceInSidebar(string deviceId)
    {
        RebuildSidebarItemsIfChanged(force: false);
        string tag = $"device:{deviceId}";
        SelectSidebarByTag(tag);
        NavigateToTag(tag, isDrillIn: true);
    }

    public void OpenDeviceCalibration(string deviceId)
    {
        SelectSidebarByTag("devices");
        _currentNavTag = "devices";
        _currentRootTitle = "Device setup";
        ContentFrame.BackStack.Clear();
        ContentFrame.Navigate(typeof(DevicesPage), deviceId, PageTransitionHelper.GetDrillInTransition());
    }

    public void NavigateToSubPage(Type pageType, string subTitle, object? parameter = null)
    {
        _inPageBackAction = null;
        ContentFrame.Navigate(pageType, parameter, PageTransitionHelper.GetDrillInTransition());
        UpdateHeaderForSubPage(subTitle);
    }

    public void PushInPageSubView(string subTitle, Action onBackAction)
    {
        _inPageBackAction = onBackAction;
        UpdateHeaderForSubPage(subTitle);
    }

    public void PopInPageSubView()
    {
        _inPageBackAction = null;
        UpdateHeaderForCurrentTag(animateHeader: true);
    }

    private void RebuildSidebarItemsIfChanged(bool force)
    {
        var snaps = AppController.Current.Engine.GetDeviceSnapshots();
        string sig = string.Join("|", snaps.Select(s => $"{s.Id}:{s.Name}:{s.Transport}:{s.Status}:{s.SyncGroupId}"));
        if (!force && sig == _lastSidebarSignature) return;

        _suppressNav = true;
        try
        {
            _lastSidebarSignature = sig;
            NavView.MenuItems.Clear();

            // 1. Home
            NavView.MenuItems.Add(new NavigationViewItem
            {
                Content = "Home",
                Tag = "home",
                Icon = new FontIcon { Glyph = "\uE80F" }
            });

            // 2. LIGHTS (dynamic live list of every connected/saved light!)
            NavView.MenuItems.Add(new NavigationViewItemHeader { Content = "Lights" });

            if (snaps.Count == 0)
            {
                NavView.MenuItems.Add(new NavigationViewItem
                {
                    Content = "No lights connected",
                    Tag = "devices",
                    Icon = new FontIcon { Glyph = "\uE772" },
                    Opacity = 0.65
                });
            }
            else
            {
                foreach (var s in snaps)
                {
                    string glyph = s.Transport == DeviceTransport.RobobloqUsb ? "\uE7F4" : "\uE702";
                    var item = new NavigationViewItem
                    {
                        Content = s.Name,
                        Tag = $"device:{s.Id}",
                        Icon = new FontIcon
                        {
                            Glyph = glyph,
                            Foreground = s.Status == ConnectionStatus.Connected
                                ? SidebarConnectedIconBrush
                                : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                        }
                    };
                    ToolTipService.SetToolTip(item, $"{s.Name} ({s.Status})");
                    NavView.MenuItems.Add(item);
                }
            }

            // 3. WORKSPACE (clean focused lighting workspace)
            NavView.MenuItems.Add(new NavigationViewItemHeader { Content = "Workspace" });
            NavView.MenuItems.Add(new NavigationViewItem { Content = "Groups", Tag = "groups", Icon = new FontIcon { Glyph = "\uE71B" } });
            NavView.MenuItems.Add(new NavigationViewItem { Content = "Scenes & Palettes", Tag = "scenes", Icon = new FontIcon { Glyph = "\uF0E2" } });
            NavView.MenuItems.Add(new NavigationViewItem { Content = "Studio", Tag = "studio", Icon = new FontIcon { Glyph = "\uE81E" } });
            NavView.MenuItems.Add(new NavigationViewItem { Content = "Routines & Timers", Tag = "routines", Icon = new FontIcon { Glyph = "\uE823" } });

            SelectSidebarByTag(_currentNavTag);
        }
        finally
        {
            _suppressNav = false;
        }
    }

    private void SelectSidebarByTag(string tag)
    {
        bool prev = _suppressNav;
        _suppressNav = true;
        try
        {
            foreach (var obj in NavView.MenuItems)
            {
                if (obj is NavigationViewItem item && item.Tag as string == tag)
                {
                    NavView.SelectedItem = item;
                    return;
                }
            }
            foreach (var obj in NavView.FooterMenuItems)
            {
                if (obj is NavigationViewItem item && item.Tag as string == tag)
                {
                    NavView.SelectedItem = item;
                    return;
                }
            }
        }
        finally { _suppressNav = prev; }
    }

    private void NavigateToTag(string tag, bool isDrillIn = false, bool forceNavigate = false)
    {
        if (_inPageBackAction is not null)
        {
            var cleanup = _inPageBackAction;
            _inPageBackAction = null;
            cleanup();
        }

        string prevTag = _currentNavTag;
        _currentNavTag = tag;
        ContentFrame.BackStack.Clear();

        var navTransition = isDrillIn
            ? PageTransitionHelper.GetDrillInTransition()
            : PageTransitionHelper.GetEntranceTransition();

        if (tag.StartsWith("device:", StringComparison.Ordinal))
        {
            string devId = tag["device:".Length..];
            AppController.Current.SelectDevice(devId);
            var dev = AppController.Current.Engine.FindDeviceConfig(devId);
            _currentRootTitle = dev?.Name ?? "Light";

            if (forceNavigate || ContentFrame.Content is not ControlPage)
            {
                ContentFrame.Navigate(typeof(ControlPage), devId, navTransition);
            }
            else if (prevTag != tag && ContentFrame.Content is ControlPage cp)
            {
                cp.PlayDeviceSwitchAnimation();
            }

            UpdateHeaderForCurrentTag(animateHeader: prevTag != tag);
            RefreshHeaderAndFooter();
            return;
        }

        (Type pageType, string title) = tag switch
        {
            "home" => (typeof(HomePage), "Home"),
            "groups" => (typeof(GroupsPage), "Groups"),
            "scenes" => (typeof(ScenesPage), "Scenes & Palettes"),
            "studio" => (typeof(StudioPage), "Studio"),
            "routines" => (typeof(RoutinesPage), "Routines & Timers"),
            "devices" => (typeof(DevicesPage), "Device setup"),
            "settings" => (typeof(SettingsPage), "Settings"),
            "about" => (typeof(AboutPage), "About"),
            _ => (typeof(HomePage), "Home")
        };

        object? navParam = null;
        if (tag == "studio" && prevTag.StartsWith("device:", StringComparison.Ordinal))
        {
            navParam = prevTag["device:".Length..];
        }

        _currentRootTitle = title;
        if (forceNavigate || ContentFrame.Content?.GetType() != pageType || navParam is not null)
        {
            ContentFrame.Navigate(pageType, navParam, navTransition);
        }
        UpdateHeaderForCurrentTag(animateHeader: prevTag != tag);
        RefreshHeaderAndFooter();
    }

    private void UpdateHeaderForCurrentTag(bool animateHeader = false)
    {
        bool isDeviceControl = _currentNavTag.StartsWith("device:", StringComparison.Ordinal);
        ControlHeaderBar.Visibility = isDeviceControl ? Visibility.Visible : Visibility.Collapsed;
        BreadcrumbHeaderBar.Visibility = isDeviceControl ? Visibility.Collapsed : Visibility.Visible;

        if (!isDeviceControl)
        {
            _breadcrumbs.Clear();
            _breadcrumbs.Add(_currentRootTitle);
            BreadcrumbBackBtn.Visibility = Visibility.Collapsed;
            if (animateHeader) PageTransitionHelper.AnimateSlideFadeIn(BreadcrumbHeaderBar, fromX: 0, fromY: 8, durationMs: 170);
        }
        else if (animateHeader)
        {
            PageTransitionHelper.AnimateSlideFadeIn(ControlHeaderBar, fromX: 0, fromY: 8, durationMs: 170);
        }
    }

    private void UpdateHeaderForSubPage(string subTitle)
    {
        ControlHeaderBar.Visibility = Visibility.Collapsed;
        BreadcrumbHeaderBar.Visibility = Visibility.Visible;

        _breadcrumbs.Clear();
        _breadcrumbs.Add(_currentRootTitle);
        _breadcrumbs.Add(subTitle);
        BreadcrumbBackBtn.Visibility = Visibility.Visible;
        PageTransitionHelper.AnimateSlideFadeIn(BreadcrumbHeaderBar, fromX: 16, fromY: 0, durationMs: 180);
    }

    private void GoBackFromSubPage()
    {
        if (_inPageBackAction is not null)
        {
            var back = _inPageBackAction;
            _inPageBackAction = null;
            back();
            UpdateHeaderForCurrentTag(animateHeader: true);
            return;
        }

        if (ContentFrame.CanGoBack) ContentFrame.GoBack(PageTransitionHelper.GetBackTransition());
        UpdateHeaderForCurrentTag(animateHeader: true);
    }

    private void OnBreadcrumbBackClick(object sender, RoutedEventArgs e) => GoBackFromSubPage();

    private void OnBreadcrumbItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && _breadcrumbs.Count > 1) GoBackFromSubPage();
    }

    private void OnNavViewLoaded(object sender, RoutedEventArgs e)
        => UpdateHeaderPaddingForNavDisplayMode();

    private void OnNavDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
        => UpdateHeaderPaddingForNavDisplayMode();

    private void UpdateHeaderPaddingForNavDisplayMode()
    {
        bool isMinimal = NavView.DisplayMode == NavigationViewDisplayMode.Minimal;
        if (isMinimal)
        {
            // Reserve left gutter for NavigationView's floating hamburger toggle button in Minimal mode
            BreadcrumbHeaderBar.Padding = new Thickness(56, 8, 24, 6);
            BreadcrumbHeaderBar.MinHeight = 44;
            ControlHeaderBar.Padding = new Thickness(56, 0, 20, 0);
        }
        else
        {
            BreadcrumbHeaderBar.Padding = new Thickness(24, 14, 24, 6);
            BreadcrumbHeaderBar.MinHeight = 0;
            ControlHeaderBar.Padding = new Thickness(20, 0, 20, 0);
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 860;
        HeaderBrightContainer.Width = narrow ? 96 : 138;
        HeaderGameLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        HeaderStatusCluster.Visibility = e.NewSize.Width < 700 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnEngineStateChanged()
    {
        if (_isHiddenInTray) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isHiddenInTray) return;
            RebuildSidebarItemsIfChanged(force: false);
            RefreshHeaderAndFooter();
        });
    }

    private void OnSelectedDeviceChanged()
    {
        if (_isHiddenInTray) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isHiddenInTray) return;
            RefreshHeaderAndFooter();
        });
    }

    private void RefreshHeaderAndFooter()
    {
        _suppressHeader = true;
        try
        {
            var engine = AppController.Current.Engine;
            var snaps = engine.GetDeviceSnapshots();
            int connected = engine.ConnectedDeviceCount;
            bool eco = engine.IsEcoQosActive;
            bool game = engine.IsGameModeActive;

            var availUpdate = engine.AvailableUpdate;
            if (availUpdate is not null)
            {
                SidebarUpdateItem.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(SidebarUpdateItem, $"LumenSync v{availUpdate.Version} is available — click to view release notes & update");
            }
            else if (SidebarUpdateItem.Visibility == Visibility.Visible)
            {
                SidebarUpdateItem.Visibility = Visibility.Collapsed;
            }

            var selDev = AppController.Current.GetSelectedDevice();
            var activeSnap = snaps.FirstOrDefault(s => s.Id == selDev?.Id) ?? snaps.FirstOrDefault();

            HeaderLightTitle.Text = activeSnap?.Name ?? "Light";
            int b = selDev?.Brightness ?? 80;
            HeaderBrightnessSlider.Value = b;
            HeaderBrightnessPct.Text = $"{b}%";

            HeaderGameModeBtn.IsChecked = game;
            bool selectedIsOn = activeSnap?.PowerOn ?? engine.AnyLightOn;
            HeaderStartStopBtn.Content = selectedIsOn ? "Stop" : "Start";

            if (activeSnap is not null && activeSnap.Status == ConnectionStatus.Connected)
            {
                HeaderStatusDot.Fill = ConnectedDotBrush;
                HeaderStatusText.Text = activeSnap.Transport == DeviceTransport.RobobloqUsb ? "USB connected" : "BLE connected";
            }
            else
            {
                HeaderStatusDot.Fill = DisconnectedDotBrush;
                HeaderStatusText.Text = activeSnap?.Status.ToString() ?? "Not connected";
            }

            if (!engine.IsConnectedToEngine)
            {
                FooterSummaryText.Text = "Reconnecting to lighting engine...";
            }
            else if (connected == 0)
            {
                FooterSummaryText.Text = eco
                    ? "Offline · Sleeping"
                    : "Offline · Preview only";
            }
            else if (!engine.AnyLightOn)
            {
                FooterSummaryText.Text = $"{connected} light{(connected > 1 ? "s" : "")} connected · Standby";
            }
            else if (activeSnap is not null)
            {
                string sidesText = activeSnap.Transport == DeviceTransport.RobobloqUsb
                    ? $" · {activeSnap.LedCount} LEDs · {(int)activeSnap.Sides} sides"
                    : " · BLE";
                string gmText = game ? $" · Game Mode{(engine.ActiveGameProcess is not null ? $" ({engine.ActiveGameProcess})" : "")}" : "";
                FooterSummaryText.Text = $"{activeSnap.Name}{sidesText} · {activeSnap.Mode}{gmText}";
            }
        }
        finally { _suppressHeader = false; }
    }

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, SidebarUpdateItem))
        {
            if (_isUpdateDialogOpen)
            {
                _activeUpdateFlyout?.Hide();
                return;
            }
            if ((Environment.TickCount64 - _lastUpdateFlyoutClosedMs) < 220)
            {
                return;
            }
            _ = ShowUpdateDialogAsync();
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNav) return;
        if (args.SelectedItemContainer?.Tag is string tag && tag != "update")
        {
            NavigateToTag(tag);
        }
    }

    private void OnShortcutNav1(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { SelectSidebarByTag("home"); NavigateToTag("home"); e.Handled = true; }
    private void OnShortcutNav2(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { SelectSidebarByTag("scenes"); NavigateToTag("scenes"); e.Handled = true; }
    private void OnShortcutNav3(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { SelectSidebarByTag("devices"); NavigateToTag("devices"); e.Handled = true; }
    private void OnShortcutNav4(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { SelectSidebarByTag("settings"); NavigateToTag("settings"); e.Handled = true; }

    private void OnHeaderBrightnessChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (HeaderBrightnessPct is not null) HeaderBrightnessPct.Text = $"{(int)e.NewValue}%";
        if (_suppressHeader) return;

        var dev = AppController.Current.GetSelectedDevice();
        if (dev is null) return;
        dev.Brightness = (int)e.NewValue;
        AppController.Current.Engine.NotifyManualBrightnessEdit();
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnHeaderGameModeClick(object sender, RoutedEventArgs e)
        => AppController.Current.Engine.ToggleManualGameMode();

    private void OnHeaderStartStopClick(object sender, RoutedEventArgs e)
    {
        var engine = AppController.Current.Engine;
        var dev = AppController.Current.GetSelectedDevice();
        if (dev is null)
        {
            _ = engine.SetAllPowerAsync(!engine.AnyLightOn);
            return;
        }

        if (dev.SyncGroupId is not null)
        {
            var grp = engine.Settings.SyncGroups.FirstOrDefault(g => g.Id == dev.SyncGroupId);
            if (grp is not null)
            {
                bool next = !(grp.PowerOn && dev.PowerOn);
                grp.PowerOn = next;
                foreach (var d in engine.Settings.Devices.Where(x => x.SyncGroupId == grp.Id)) d.PowerOn = next;
                engine.NotifySettingsMutated();
                return;
            }
        }

        _ = engine.SetDevicePowerAsync(dev.Id, !dev.PowerOn);
    }

    private void OnQuickControlsClick(object sender, RoutedEventArgs e)
        => AppController.Current.ShowQuickControls(anchorToTray: true);

    private void OnConnectionDetailsOpening(object sender, object e)
    {
        var engine = AppController.Current.Engine;
        var snaps = engine.GetDeviceSnapshots();
        string capInfo = engine.CaptureProcessId > 0
            ? $"PID {engine.CaptureProcessId} (restarts: {engine.CaptureRestartCount})"
            : "Stopped (0 MB RAM / 0% GPU)";
        var lines = new List<string>
        {
            $"Process Isolation: UI PID {Environment.ProcessId} · Engine PID {(engine.EngineProcessId > 0 ? engine.EngineProcessId : "Reconnecting")}",
            $"Capture Worker: {capInfo}",
            $"Efficiency Mode (EcoQoS): {(engine.IsEcoQosActive ? "Active" : "Standard")}",
            $"Windows Energy Saver: {(PowerEfficiencyManager.IsEnergySaverActive() ? "Active (Reduced Footprint)" : "Off")}",
            $"Capture Backend: {engine.ActiveCaptureBackend}",
            $"Game Mode: {(engine.IsGameModeActive ? $"Active ({engine.ActiveGameProcess ?? "Manual"})" : "Off")}",
            ""
        };
        foreach (var s in snaps)
        {
            lines.Add($"{s.Name} [{s.Transport}] — {s.Status}");
            lines.Add($"  FPS: {s.FramesPerSecond:0.0} | Write: {s.Telemetry.LastWriteMs:0.2}ms (avg {s.Telemetry.AverageWriteMs:0.2}ms)");
            lines.Add($"  Writes: {s.Telemetry.WriteCount} | Errors: {s.Telemetry.WriteErrors} | Missed: {s.Telemetry.MissedDeadlines}");
        }
        ConnDetailsBody.Text = string.Join("\n", lines);

        var hist = engine.Settings.RecentHistory.TakeLast(6).Reverse().Select(h => $"{h.Timestamp.LocalDateTime:HH:mm:ss} [{h.Category}] {h.Summary}").ToList();
        ConnHistoryBody.Text = hist.Count > 0 ? string.Join("\n", hist) : "History recording is off or empty (enable in Settings).";
    }

    public async Task ShowUpdateDialogAsync(AvailableUpdateInfo? overrideUpdate = null)
    {
        if (_isUpdateDialogOpen || _subscriptionsDetached) return;

        var update = overrideUpdate ?? AppController.Current.Engine.AvailableUpdate ?? AppController.Current.Settings.Updates.CachedUpdate;
        if (update is null) return;

        // Wait briefly for RootGrid XamlRoot if invoked immediately during cold window startup
        for (int i = 0; i < 15 && RootGrid.XamlRoot is null; i++)
        {
            await Task.Delay(30);
        }
        if (RootGrid.XamlRoot is null) return;

        // Ensure the sidebar Update button is visible and laid out so the flyout anchors consistently relative to it
        if (SidebarUpdateItem.Visibility != Visibility.Visible)
        {
            SidebarUpdateItem.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(SidebarUpdateItem, $"LumenSync v{update.Version} is available — click to view release notes & update");
            NavView.UpdateLayout();
        }

        _isUpdateDialogOpen = true;
        var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var dialogContent = new UpdateDialog(update)
            {
                RequestedTheme = RootGrid.ActualTheme
            };

            bool useMica = AppController.Current.ShouldUseMicaBackdrop(minimizedOrPaused: false);
            bool highContrast = PowerEfficiencyManager.IsHighContrastActive();

            var presenterStyle = new Style(typeof(FlyoutPresenter));
            presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16)));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 488.0));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 640.0));
            presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
            presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, RootGrid.ActualTheme));

            if (useMica)
            {
                presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Colors.Transparent)));
            }
            else if (!highContrast
                && Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out object solidObj)
                && solidObj is Brush solidBrush)
            {
                presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, solidBrush));
            }

            if (Application.Current.Resources.TryGetValue("SurfaceStrokeColorFlyoutBrush", out object strokeObj)
                && strokeObj is Brush strokeBrush)
            {
                presenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, strokeBrush));
            }

            var flyout = new Flyout
            {
                Content = dialogContent,
                FlyoutPresenterStyle = presenterStyle,
                ShouldConstrainToRootBounds = false,
                LightDismissOverlayMode = LightDismissOverlayMode.Off,
                SystemBackdrop = useMica ? new MicaBackdrop { Kind = MicaKind.BaseAlt } : null
            };

            dialogContent.RequestClose += () => flyout.Hide();

            flyout.Closing += (_, args) =>
            {
                if (dialogContent.IsDownloadInProgress)
                {
                    args.Cancel = true;
                }
            };

            flyout.Closed += (_, _) =>
            {
                dialogContent.CleanupOnClosed();
                if (ReferenceEquals(_activeUpdateFlyout, flyout))
                {
                    _activeUpdateFlyout = null;
                }
                _isUpdateDialogOpen = false;
                _lastUpdateFlyoutClosedMs = Environment.TickCount64;
                if (!_subscriptionsDetached && !_isHiddenInTray)
                {
                    RefreshHeaderAndFooter();
                }
                closedTcs.TrySetResult();
            };

            _activeUpdateFlyout = flyout;

            // Anchor directly beside the sidebar Update button when the sidebar pane is visible;
            // fall back cleanly to the bottom-left anchor only if NavigationView is collapsed in Minimal mode.
            bool sidebarAnchorReady =
                (NavView.DisplayMode != NavigationViewDisplayMode.Minimal || NavView.IsPaneOpen)
                && SidebarUpdateItem.ActualWidth > 0
                && SidebarUpdateItem.ActualHeight > 0;

            FrameworkElement anchor = sidebarAnchorReady ? SidebarUpdateItem : FooterSummaryText;
            FlyoutPlacementMode placement = sidebarAnchorReady
                ? FlyoutPlacementMode.RightEdgeAlignedBottom
                : FlyoutPlacementMode.TopEdgeAlignedLeft;

            flyout.ShowAt(anchor, new FlyoutShowOptions
            {
                Placement = placement,
                ShowMode = FlyoutShowMode.Standard
            });

            await closedTcs.Task;
        }
        catch
        {
            _activeUpdateFlyout = null;
            _isUpdateDialogOpen = false;
        }
    }

    private void OnFooterExportReportClick(object sender, RoutedEventArgs e)
    {
        var engine = AppController.Current.Engine;
        string json = SettingsStore.BuildPrivacyScrubbedDiagnostics(engine.Settings, engine.GetDeviceSnapshots(), engine.IsEcoQosActive);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string dir = Directory.Exists(downloads) ? downloads : SettingsStore.DataDirectory;
        File.WriteAllText(Path.Combine(dir, $"lumensync-report-{DateTime.Now:yyyyMMdd-HHmm}.json"), json);
    }
}
