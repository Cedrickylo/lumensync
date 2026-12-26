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
    private const string AllDevicesTag = "__ALL__";

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private string _selectedTargetId = AllDevicesTag;
    private string _lastComboSig = string.Empty;
    private string _miniBarLayoutKey = string.Empty;
    private SolidColorBrush[] _miniBarBrushes = Array.Empty<SolidColorBrush>();
    private bool _suppressEvents = true;
    private bool _isClosing;

    public QuickControlsWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));
        _appWindow.IsShownInSwitchers = false;
        HideFromTaskbarNative(_hwnd);
        _appWindow.Resize(new SizeInt32(400, 560));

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

        AppController.Current.Engine.StateChanged += OnEngineChanged;
        AppController.Current.Engine.PreviewUpdated += OnPreviewUpdated;
        Closed += (_, _) =>
        {
            _isClosing = true;
            Activated -= OnWindowActivated;
            AppController.Current.Engine.StateChanged -= OnEngineChanged;
            AppController.Current.Engine.PreviewUpdated -= OnPreviewUpdated;
            _miniBarLayoutKey = string.Empty;
            _miniBarBrushes = Array.Empty<SolidColorBrush>();
            MiniLedBar.Children.Clear();
            FavoritesGrid.Children.Clear();
        };

        RefreshUi();
    }

    public void ShowAtTrayPosition(bool anchorToTray)
    {
        RefreshUi();
        PositionRelativeToTray(anchorToTray);
        _appWindow.Show();
        Activate();
        PageTransitionHelper.AnimateSlideFadeIn(QuickRootGrid, fromX: 0, fromY: 14, durationMs: 185);
    }

    private void PositionRelativeToTray(bool anchorToTray)
    {
        try
        {
            GetCursorPos(out POINT cursor);
            IntPtr hMon = MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (hMon == IntPtr.Zero || !GetMonitorInfoW(hMon, ref mi)) return;

            var work = mi.rcWork;
            int w = _appWindow.Size.Width > 0 ? _appWindow.Size.Width : 400;
            int h = _appWindow.Size.Height > 0 ? _appWindow.Size.Height : 560;
            const int margin = 12;

            int x = work.Right - w - margin;
            int y = work.Bottom - h - margin;

            if (anchorToTray)
            {
                x = Math.Clamp(cursor.X - w / 2, work.Left + margin, work.Right - w - margin);
                if (cursor.X > work.Right - 420 && cursor.Y >= work.Bottom - 160)
                    x = work.Right - w - margin;
                if (y < work.Top + margin) y = work.Top + margin;
            }

            _appWindow.Move(new PointInt32(x, y));
        }
        catch { }
    }

    private void DismissWindow()
    {
        if (_isClosing) return;
        _isClosing = true;
        Close();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        // Do not auto-dismiss while the device dropdown popup is open or when Keep on top is checked
        if (args.WindowActivationState == WindowActivationState.Deactivated
            && KeepOnTopCheck.IsChecked != true
            && !QuickDeviceCombo.IsDropDownOpen)
        {
            DismissWindow();
        }
    }

    private void OnEngineChanged()
    {
        if (_isClosing) return;
        DispatcherQueue.TryEnqueue(() => { if (!_isClosing) RefreshUi(); });
    }

    private void OnPreviewUpdated(IReadOnlyList<LightDeviceSnapshot> snaps)
    {
        if (_isClosing) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosing) return;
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

            FooterConnText.Text = conn > 0 ? $"{conn} connected{(engine.IsGameModeActive ? " · Game" : "")}" : "Disconnected · Eco";

            // Rebuild uncut 2-column Favorites grid
            FavoritesGrid.Children.Clear();
            FavoritesGrid.ColumnDefinitions.Clear();
            FavoritesGrid.RowDefinitions.Clear();

            var favs = engine.Settings.Scenes.Where(s => s.IsFavorite).OrderBy(s => s.SortOrder).Take(ScenePreset.MaxFavoriteScenes).ToList();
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
                        Padding = new Thickness(10, 7, 10, 7)
                    };
                    string? targetDev = _selectedTargetId == AllDevicesTag ? null : _selectedTargetId;
                    btn.Click += (_, _) => _ = engine.ApplySceneAsync(sc.Id, targetDev);
                    Grid.SetRow(btn, i / 2);
                    Grid.SetColumn(btn, i % 2);
                    FavoritesGrid.Children.Add(btn);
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
        DismissWindow();
        AppController.Current.ShowMainWindow();
    }

    private void OnEscapePressed(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        DismissWindow();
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
        AppController.Current.Engine.NotifySettingsMutated();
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
        var transparentBrush = new SolidColorBrush(Colors.Transparent);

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
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
