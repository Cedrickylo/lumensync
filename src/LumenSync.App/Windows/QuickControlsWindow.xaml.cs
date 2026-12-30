using System.Runtime.InteropServices;
using LumenSync.App.Services;
using LumenSync.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace LumenSync.App.Windows;

public sealed partial class QuickControlsWindow : Window
{
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private const string AllDevicesTag = "__ALL__";
    private const double LogicalWidthDip = 400.0;
    private const double LogicalHeightDip = 560.0;
    private const double LogicalMarginDip = 12.0;

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private string _selectedTargetId = AllDevicesTag;
    private string _lastComboSig = string.Empty;
    private string _lastFavoritesSig = string.Empty;
    private string _miniBarLayoutKey = string.Empty;
    private SolidColorBrush[] _miniBarBrushes = Array.Empty<SolidColorBrush>();
    private double _lastRasterScale = 1.0;
    private bool _xamlRootSubscribed;
    private bool _engineSubscribed;
    private bool _suppressEvents = true;
    private bool _isAnimatingClose;
    private bool _isDisposed;
    private int _showGeneration;

    public bool IsShown { get; private set; }
    internal Border BackdropFallbackElement => BackdropFallbackLayer;

    public QuickControlsWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));
        _appWindow.IsShownInSwitchers = false;
        HideFromTaskbarNative(_hwnd);

        // Apply initial DPI-scaled physical pixel size before first show
        double initialScale = GetWindowDpiScale(_hwnd);
        _lastRasterScale = initialScale;
        _appWindow.Resize(new SizeInt32(
            (int)Math.Round(LogicalWidthDip * initialScale),
            (int)Math.Round(LogicalHeightDip * initialScale)));

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsAlwaysOnTop = AppController.Current.Settings.QuickControlsAlwaysOnTop;
        }

        string icoPath = System.IO.Path.Combine(AppController.Current.IconDirectory, "lumensync.ico");
        if (File.Exists(icoPath)) _appWindow.SetIcon(icoPath);

        KeepOnTopCheck.IsChecked = AppController.Current.Settings.QuickControlsAlwaysOnTop;
        Activated += OnWindowActivated;
        QuickRootGrid.Loaded += OnRootLoaded;

        // Touchpad & touchscreen ergonomics: smooth 2-finger wheel brightness + swipe-down to dismiss
        TouchAndPadInputHelper.AttachSmoothWheelSlider(MasterBrightnessSlider, stepPerDetent: 5.0);
        TouchAndPadInputHelper.AttachTouchSwipeDownDismiss(QuickHeaderGrid, QuickRootGrid, DismissAnimated);

        // Start hidden so warm preloads / warm cache slots never flash or steal focus
        try { _appWindow.Hide(); } catch { }

        Closed += (_, _) =>
        {
            _isDisposed = true;
            IsShown = false;
            _isAnimatingClose = false;
            Activated -= OnWindowActivated;
            QuickRootGrid.Loaded -= OnRootLoaded;
            if (_xamlRootSubscribed && QuickRootGrid.XamlRoot is not null)
            {
                QuickRootGrid.XamlRoot.Changed -= OnXamlRootChanged;
                _xamlRootSubscribed = false;
            }
            SetEngineSubscriptions(false);
            _miniBarLayoutKey = string.Empty;
            _lastFavoritesSig = string.Empty;
            _miniBarBrushes = Array.Empty<SolidColorBrush>();
            MiniLedBar.Children.Clear();
            FavoritesGrid.Children.Clear();
            AppController.Current.DetachBackdropForWindow(this);
        };
    }

    private void SetEngineSubscriptions(bool subscribe)
    {
        if (subscribe == _engineSubscribed) return;
        _engineSubscribed = subscribe;
        if (subscribe)
        {
            AppController.Current.Engine.StateChanged += OnEngineChanged;
            AppController.Current.Engine.PreviewUpdated += OnPreviewUpdated;
        }
        else
        {
            AppController.Current.Engine.StateChanged -= OnEngineChanged;
            AppController.Current.Engine.PreviewUpdated -= OnPreviewUpdated;
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (!_xamlRootSubscribed && QuickRootGrid.XamlRoot is not null)
        {
            _lastRasterScale = QuickRootGrid.XamlRoot.RasterizationScale;
            QuickRootGrid.XamlRoot.Changed += OnXamlRootChanged;
            _xamlRootSubscribed = true;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (!IsShown || _isDisposed) return;
        double newScale = sender.RasterizationScale;
        if (Math.Abs(newScale - _lastRasterScale) > 0.01)
        {
            _lastRasterScale = newScale;
            PositionRelativeToTray(anchorToTray: false, preserveCurrentMonitor: true);
        }
    }

    public void ShowAtTrayPosition(bool anchorToTray)
    {
        if (_isDisposed) return;

        _showGeneration++;
        _isAnimatingClose = false;
        IsShown = true;

        PageTransitionHelper.ResetVisualState(QuickRootGrid);
        bool pinned = AppController.Current.Settings.QuickControlsAlwaysOnTop;
        KeepOnTopCheck.IsChecked = pinned;
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = pinned;
        }

        AppController.Current.ApplyThemeToWindow(this);
        AppController.Current.ApplyBackdropToWindow(this, minimizedOrPaused: false, snapImmediately: true);
        SetEngineSubscriptions(true);
        RefreshUi();
        PositionRelativeToTray(anchorToTray, preserveCurrentMonitor: false);
        _appWindow.Show();
        Activate();
        PageTransitionHelper.AnimateWindowOpen(QuickRootGrid, isFlyout: true);
    }

    private void PositionRelativeToTray(bool anchorToTray, bool preserveCurrentMonitor)
    {
        try
        {
            GetCursorPos(out POINT cursor);
            IntPtr hMon = preserveCurrentMonitor
                ? MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST)
                : MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (hMon == IntPtr.Zero || !GetMonitorInfoW(hMon, ref mi)) return;

            double scale = GetMonitorDpiScale(hMon, _hwnd);
            _lastRasterScale = scale;

            var work = mi.rcWork;
            int workW = Math.Max(1, work.Right - work.Left);
            int workH = Math.Max(1, work.Bottom - work.Top);
            int margin = Math.Max(6, (int)Math.Round(LogicalMarginDip * scale));

            int desiredW = (int)Math.Round(LogicalWidthDip * scale);
            int desiredH = (int)Math.Round(LogicalHeightDip * scale);
            int w = Math.Min(desiredW, Math.Max(260, workW - margin * 2));
            int h = Math.Min(desiredH, Math.Max(300, workH - margin * 2));

            int x = work.Right - w - margin;
            int y = work.Bottom - h - margin;

            if (anchorToTray)
            {
                int trayCornerW = (int)Math.Round(420.0 * scale);
                int trayCornerH = (int)Math.Round(160.0 * scale);
                bool inBottomRightTray = cursor.X > work.Right - trayCornerW && cursor.Y >= work.Bottom - trayCornerH;
                if (!inBottomRightTray)
                {
                    x = Math.Clamp(cursor.X - w / 2, work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
                }

                // Support top-docked taskbars cleanly as well
                if (work.Top > mi.rcMonitor.Top && cursor.Y <= work.Top + trayCornerH)
                {
                    y = work.Top + margin;
                }
            }

            x = Math.Clamp(x, work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
            y = Math.Clamp(y, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - h - margin));

            // Move and apply target-monitor DPI-scaled physical size atomically to avoid multi-DPI jump flicker
            _appWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        catch { }
    }

    private static double GetMonitorDpiScale(IntPtr hMon, IntPtr hwnd)
    {
        try
        {
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 96)
            {
                return Math.Clamp(dpiX / 96.0, 1.0, 4.0);
            }
        }
        catch { }
        return GetWindowDpiScale(hwnd);
    }

    private static double GetWindowDpiScale(IntPtr hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96) return Math.Clamp(dpi / 96.0, 1.0, 4.0);
        }
        catch { }
        return 1.0;
    }

    public void DismissAnimated()
    {
        if (!IsShown || _isAnimatingClose || _isDisposed) return;
        _isAnimatingClose = true;
        int gen = _showGeneration;
        bool keepWarm = AppController.Current.ShouldKeepQuickControlsWarm();

        PageTransitionHelper.AnimateWindowClose(QuickRootGrid, isFlyout: true, () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (gen != _showGeneration || _isDisposed) return;
                if (keepWarm && AppController.Current.ShouldKeepQuickControlsWarm())
                {
                    ParkHidden();
                }
                else
                {
                    ClosePermanently();
                }
            });
        });
    }

    /// <summary>Hides Quick Controls into the warm cache with 0% CPU and zero Mica/DWM backdrop usage.</summary>
    public void ParkHidden()
    {
        if (_isDisposed) return;
        _showGeneration++;
        IsShown = false;
        _isAnimatingClose = false;
        SetEngineSubscriptions(false);
        AppController.Current.ApplyBackdropToWindow(this, minimizedOrPaused: true, snapImmediately: true);
        try { _appWindow.Hide(); } catch { }
        PageTransitionHelper.ResetVisualState(QuickRootGrid);
        AppController.Current.OnQuickControlsParkedHidden();
    }

    public void DismissImmediate()
    {
        if (_isDisposed) return;
        if (AppController.Current.ShouldKeepQuickControlsWarm())
        {
            ParkHidden();
        }
        else
        {
            ClosePermanently();
        }
    }

    public void ClosePermanently()
    {
        if (_isDisposed) return;
        _showGeneration++;
        _isDisposed = true;
        IsShown = false;
        _isAnimatingClose = false;
        SetEngineSubscriptions(false);
        try { Close(); } catch { }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!IsShown || _isAnimatingClose || _isDisposed) return;

        // Do not auto-dismiss while the device dropdown popup is open or when Keep on top is checked
        if (args.WindowActivationState == WindowActivationState.Deactivated
            && KeepOnTopCheck.IsChecked != true
            && !QuickDeviceCombo.IsDropDownOpen)
        {
            AppController.Current.NotifyQuickControlsDeactivatedDismiss();
            DismissAnimated();
        }
    }

    private void OnEngineChanged()
    {
        if (!IsShown || _isDisposed) return;
        DispatcherQueue.TryEnqueue(() => { if (IsShown && !_isDisposed) RefreshUi(); });
    }

    private void OnPreviewUpdated(IReadOnlyList<LightDeviceSnapshot> snaps)
    {
        if (!IsShown || _isDisposed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsShown || _isDisposed) return;
            var snap = ResolvePreviewSnapshot(snaps);
            RenderMiniBar(snap);
        });
    }

    private LightDeviceSnapshot? ResolvePreviewSnapshot(IReadOnlyList<LightDeviceSnapshot> snaps)
    {
        if (_selectedTargetId != AllDevicesTag)
            return snaps.FirstOrDefault(s => s.Id == _selectedTargetId) ?? snaps.FirstOrDefault();

        return snaps.FirstOrDefault(s => s.Status == ConnectionStatus.Connected && s.PowerOn && s.Transport == DeviceTransport.RobobloqUsb)
            ?? snaps.FirstOrDefault(s => s.Status == ConnectionStatus.Connected && s.PowerOn)
            ?? snaps.FirstOrDefault(s => s.Status == ConnectionStatus.Connected)
            ?? snaps.FirstOrDefault();
    }

    private void SyncDeviceComboIfChanged(List<LightDeviceSnapshot> snaps)
    {
        string sig = string.Join("|", snaps.Select(s => $"{s.Id}:{s.Name}:{s.Transport}"));
        if (sig == _lastComboSig || QuickDeviceCombo.IsDropDownOpen) return;

        _lastComboSig = sig;
        QuickDeviceCombo.Items.Clear();
        QuickDeviceCombo.Items.Add(new ComboBoxItem { Content = "All Lights", Tag = AllDevicesTag });

        int selIdx = 0;
        for (int i = 0; i < snaps.Count; i++)
        {
            var s = snaps[i];
            string badge = s.Transport == DeviceTransport.RobobloqUsb ? "USB" : "BLE";
            QuickDeviceCombo.Items.Add(new ComboBoxItem { Content = $"{s.Name} ({badge})", Tag = s.Id });
            if (s.Id == _selectedTargetId) selIdx = i + 1;
        }
        if (selIdx == 0 && _selectedTargetId != AllDevicesTag) _selectedTargetId = AllDevicesTag;
        QuickDeviceCombo.SelectedIndex = selIdx;
    }

    private void RefreshUi()
    {
        _suppressEvents = true;
        try
        {
            var engine = AppController.Current.Engine;
            var snaps = engine.GetDeviceSnapshots();
            SyncDeviceComboIfChanged(snaps);

            int conn = engine.ConnectedDeviceCount;
            LightDeviceSnapshot? targetSnap = ResolvePreviewSnapshot(snaps);

            if (_selectedTargetId == AllDevicesTag)
            {
                var relevant = snaps.Where(s => s.Status == ConnectionStatus.Connected).ToList();
                if (relevant.Count == 0) relevant = snaps;

                var distinctModes = relevant
                    .Select(s => s.PowerOn ? s.Mode : LightingMode.Off)
                    .Distinct()
                    .ToList();

                if (distinctModes.Count == 0)
                {
                    ActiveModeTitle.Text = "Off";
                }
                else if (distinctModes.Count == 1)
                {
                    ActiveModeTitle.Text = FormatModeName(distinctModes[0]);
                }
                else
                {
                    ActiveModeTitle.Text = string.Join(" · ", distinctModes.Select(FormatModeName));
                }

                // Highlight solid when all lights share one mode (or are synced); show outlines on all active modes when mixed/unlinked!
                bool allSameMode = distinctModes.Count == 1 && distinctModes[0] != LightingMode.Off;
                UpdateModeButtonVisuals(distinctModes, isMixedMultiMode: !allSameMode && distinctModes.Count > 1);

                ConnSubtitle.Text = conn > 0 ? $"Controlling all · {conn} light{(conn > 1 ? "s" : "")} connected" : "Not connected";
                StartStopBtn.Content = engine.AnyLightOn ? "Stop All" : "Start All";
                int avgB = engine.Settings.Devices.Count > 0 ? (int)engine.Settings.Devices.Average(d => d.Brightness) : 80;
                MasterBrightnessSlider.Value = avgB;
                BrightPctText.Text = $"{avgB}%";
            }
            else if (targetSnap is not null)
            {
                var activeMode = targetSnap.PowerOn ? targetSnap.Mode : LightingMode.Off;
                ActiveModeTitle.Text = FormatModeName(activeMode);
                UpdateModeButtonVisuals(activeMode == LightingMode.Off ? Array.Empty<LightingMode>() : new[] { activeMode }, isMixedMultiMode: false);

                ConnSubtitle.Text = $"{targetSnap.Name} · {targetSnap.Status}";
                StartStopBtn.Content = targetSnap.PowerOn ? "Stop" : "Start";
                MasterBrightnessSlider.Value = targetSnap.Brightness;
                BrightPctText.Text = $"{targetSnap.Brightness}%";
            }
            else
            {
                ActiveModeTitle.Text = "Off";
                UpdateModeButtonVisuals(Array.Empty<LightingMode>(), isMixedMultiMode: false);
            }

            FooterConnText.Text = !engine.IsConnectedToEngine
                ? "Reconnecting..."
                : (conn > 0
                    ? $"{conn} connected{(engine.IsGameModeActive ? " · Game" : "")}"
                    : (engine.IsEcoQosActive ? "Offline · Sleeping" : "Offline"));

            // Rebuild uncut 2-column Favorites grid only when favorites or target device actually changed
            var favs = engine.Settings.Scenes.Where(s => s.IsFavorite).OrderBy(s => s.SortOrder).Take(ScenePreset.MaxFavoriteScenes).ToList();
            string favSig = $"{_selectedTargetId}|{string.Join("|", favs.Select(f => $"{f.Id}:{f.Name}:{f.PreviewHex}"))}";
            if (favSig != _lastFavoritesSig)
            {
                _lastFavoritesSig = favSig;
                FavoritesGrid.Children.Clear();
                FavoritesGrid.ColumnDefinitions.Clear();
                FavoritesGrid.RowDefinitions.Clear();

                if (favs.Count == 0)
                {
                    FavoritesGrid.Children.Add(new TextBlock
                    {
                        Text = "Add favorites in Scenes & Palettes.",
                        Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
                    });
                }
                else
                {
                    FavoritesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    FavoritesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    int rows = (favs.Count + 1) / 2;
                    for (int r = 0; r < rows; r++) FavoritesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    for (int i = 0; i < favs.Count; i++)
                    {
                        var sc = favs[i];
                        RgbColor.TryParseHex(sc.PreviewHex, out var c);
                        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                        sp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B)) });
                        sp.Children.Add(new TextBlock { Text = sc.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });

                        var btn = new Button
                        {
                            Content = sp,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            MinHeight = 38,
                            Padding = new Thickness(10, 8, 10, 8)
                        };
                        string? targetDev = _selectedTargetId == AllDevicesTag ? null : _selectedTargetId;
                        btn.Click += (_, _) => _ = engine.ApplySceneAsync(sc.Id, targetDev);
                        Grid.SetRow(btn, i / 2);
                        Grid.SetColumn(btn, i % 2);
                        FavoritesGrid.Children.Add(btn);
                    }
                }
            }

            RenderMiniBar(targetSnap);
        }
        finally { _suppressEvents = false; }
    }

    private void RenderMiniBar(LightDeviceSnapshot? snap)
    {
        var cols = snap?.CurrentPreviewColors;
        bool isBle = snap?.Transport == DeviceTransport.ElkBledomBle;
        string layoutKey = isBle ? "BLE:1" : "STRIP:28";

        if (isBle)
        {
            var c = cols is { Length: > 0 } && snap!.PowerOn ? cols[0] : new RgbColor(40, 44, 56);
            var uiColor = Color.FromArgb(255, c.R, c.G, c.B);
            if (_miniBarLayoutKey != layoutKey)
            {
                _miniBarLayoutKey = layoutKey;
                MiniLedBar.Children.Clear();
                MiniLedBar.ColumnDefinitions.Clear();
                var brush = new SolidColorBrush(uiColor);
                _miniBarBrushes = new[] { brush };
                MiniLedBar.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = brush
                });
            }
            else
            {
                _miniBarBrushes[0].Color = uiColor;
            }
            return;
        }

        const int slots = 28;
        if (_miniBarLayoutKey != layoutKey)
        {
            _miniBarLayoutKey = layoutKey;
            MiniLedBar.Children.Clear();
            MiniLedBar.ColumnDefinitions.Clear();
            _miniBarBrushes = new SolidColorBrush[slots];
            for (int i = 0; i < slots; i++)
            {
                MiniLedBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var brush = new SolidColorBrush(Color.FromArgb(255, 36, 40, 50));
                _miniBarBrushes[i] = brush;
                var cell = new Border
                {
                    CornerRadius = new CornerRadius(2),
                    Background = brush
                };
                Grid.SetColumn(cell, i);
                MiniLedBar.Children.Add(cell);
            }
        }

        for (int i = 0; i < _miniBarBrushes.Length; i++)
        {
            var c = (cols is { Length: > 0 } && snap?.PowerOn == true)
                ? cols[Math.Clamp(i * cols.Length / _miniBarBrushes.Length, 0, cols.Length - 1)]
                : new RgbColor(36, 40, 50);
            _miniBarBrushes[i].Color = Color.FromArgb(255, c.R, c.G, c.B);
        }
    }

    private void OnTargetDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if ((QuickDeviceCombo.SelectedItem as ComboBoxItem)?.Tag is string id)
        {
            _selectedTargetId = id;
            DispatcherQueue.TryEnqueue(RefreshUi);
        }
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.ShowMainWindow();
    }

    private void OnEscapePressed(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        DismissAnimated();
        e.Handled = true;
    }

    private void OnPinChanged(object sender, RoutedEventArgs e)
    {
        bool pinned = KeepOnTopCheck.IsChecked == true;
        AppController.Current.Settings.QuickControlsAlwaysOnTop = pinned;
        AppController.Current.Engine.SaveSettings();
        if (_appWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = pinned;
    }

    private void OnBrightnessChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (BrightPctText is not null) BrightPctText.Text = $"{(int)e.NewValue}%";
        if (_suppressEvents) return;
        int val = (int)e.NewValue;
        if (_selectedTargetId == AllDevicesTag)
        {
            foreach (var d in AppController.Current.Settings.Devices) d.Brightness = val;
        }
        else
        {
            var dev = AppController.Current.Engine.FindDeviceConfig(_selectedTargetId);
            if (dev is not null) dev.Brightness = val;
        }
        AppController.Current.Engine.NotifyManualBrightnessEdit();
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnStartStopClick(object sender, RoutedEventArgs e)
    {
        var engine = AppController.Current.Engine;
        if (_selectedTargetId == AllDevicesTag)
        {
            _ = engine.SetAllPowerAsync(!engine.AnyLightOn);
        }
        else
        {
            var dev = engine.FindDeviceConfig(_selectedTargetId);
            if (dev is not null) _ = engine.SetDevicePowerAsync(dev.Id, !dev.PowerOn);
        }
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string modeStr && Enum.TryParse<LightingMode>(modeStr, out var mode))
        {
            var engine = AppController.Current.Engine;
            if (_selectedTargetId == AllDevicesTag) _ = engine.SetAllModeAsync(mode);
            else _ = engine.SetDeviceModeAsync(_selectedTargetId, mode);
        }
    }

    private void UpdateModeButtonVisuals(IReadOnlyCollection<LightingMode> activeModes, bool isMixedMultiMode)
    {
        (Button Btn, LightingMode Mode)[] buttons =
        {
            (QuickModeColorBtn, LightingMode.Color),
            (QuickModeScreenBtn, LightingMode.Screen),
            (QuickModeMusicBtn, LightingMode.Music),
            (QuickModeBlendBtn, LightingMode.Blend),
            (QuickModeEffectsBtn, LightingMode.Effects)
        };

        var res = Application.Current.Resources;
        var accentFill = res.TryGetValue("AccentFillColorDefaultBrush", out object af) ? af as Brush : null;
        var onAccentFg = res.TryGetValue("TextOnAccentFillColorPrimaryBrush", out object oaf) ? oaf as Brush : null;
        var accentText = res.TryGetValue("AccentTextFillColorPrimaryBrush", out object at) ? at as Brush : accentFill;
        var transparentBrush = TransparentBrush;

        foreach (var (btn, mode) in buttons)
        {
            bool isActive = activeModes.Contains(mode);
            if (!isActive)
            {
                btn.Background = transparentBrush;
                btn.BorderBrush = transparentBrush;
                btn.BorderThickness = new Thickness(1.5);
                btn.ClearValue(Control.ForegroundProperty);
            }
            else if (isMixedMultiMode)
            {
                // Unlinked lights on different modes: show crisp accent outline on each active mode
                btn.Background = transparentBrush;
                btn.BorderBrush = accentFill ?? transparentBrush;
                btn.BorderThickness = new Thickness(1.5);
                if (accentText is not null) btn.Foreground = accentText;
                else btn.ClearValue(Control.ForegroundProperty);
            }
            else
            {
                // Single light or all lights synced/same mode: full accent highlight fill
                btn.Background = accentFill ?? transparentBrush;
                btn.BorderBrush = accentFill ?? transparentBrush;
                btn.BorderThickness = new Thickness(1.5);
                if (onAccentFg is not null) btn.Foreground = onAccentFg;
                else btn.ClearValue(Control.ForegroundProperty);
            }
        }
    }

    private static string FormatModeName(LightingMode mode) => mode switch
    {
        LightingMode.Off => "Off",
        LightingMode.BleHardwareEffect => "Hardware FX",
        LightingMode.PcLoad => "PC Load",
        LightingMode.DualZone => "Dual-Tone",
        LightingMode.ReadingLight => "Reading",
        LightingMode.Gradient => "Gradient",
        LightingMode.Nightlight => "Nightlight",
        _ => mode.ToString()
    };

    private static void HideFromTaskbarNative(IntPtr hwnd)
    {
        try
        {
            const int GWL_EXSTYLE = -20;
            const long WS_EX_TOOLWINDOW = 0x00000080L;
            const long WS_EX_APPWINDOW = 0x00040000L;
            IntPtr exStyle = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            long updated = (exStyle.ToInt64() | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new IntPtr(updated));
        }
        catch { }
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
