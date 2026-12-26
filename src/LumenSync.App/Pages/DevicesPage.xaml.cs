using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.Devices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace LumenSync.App.Pages;

public sealed partial class DevicesPage : Page
{
    private string? _editingDeviceId;
    private string? _pendingCalibrateDeviceId;
    private bool _suppress = true;
    private bool _isCompact;

    public DevicesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            RebuildDevicesList();
            LoadAlsUi();
            if (!string.IsNullOrEmpty(_pendingCalibrateDeviceId))
            {
                string id = _pendingCalibrateDeviceId;
                _pendingCalibrateDeviceId = null;
                OpenCalibrationView(id);
            }
            else
            {
                CloseCalibrationView(restore: false);
            }
        };
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
            RebuildDevicesList();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isCompact)
        {
            MainHeaderActionCol.Width = new GridLength(0);
            Grid.SetRow(MainHeaderActions, 1); Grid.SetColumn(MainHeaderActions, 0);
            MainHeaderActions.HorizontalAlignment = HorizontalAlignment.Left;

            AlsBtnCol.Width = new GridLength(0);
            Grid.SetRow(AlsResumeBtn, 1); Grid.SetColumn(AlsResumeBtn, 0);

            CalHeaderActionCol.Width = new GridLength(0);
            Grid.SetRow(CalHeaderActions, 1); Grid.SetColumn(CalHeaderActions, 0);
            CalHeaderActions.HorizontalAlignment = HorizontalAlignment.Left;

            AutoDetectCol.Width = new GridLength(0);
            Grid.SetRow(AutoDetectBtn, 1); Grid.SetColumn(AutoDetectBtn, 0);
            AutoDetectBtn.HorizontalAlignment = HorizontalAlignment.Left;

            UsbBasicCol2.Width = new GridLength(0);
            UsbBasicCol3.Width = new GridLength(0);
            Grid.SetRow(DirectionCombo, 1); Grid.SetColumn(DirectionCombo, 0);
            Grid.SetRow(StartOffsetBox, 1); Grid.SetColumn(StartOffsetBox, 1);

            StripTestBtnCol.Width = new GridLength(1, GridUnitType.Star);
            StripTestSliderCol.Width = new GridLength(0);
            Grid.SetRow(StepLedSlider, 1); Grid.SetColumn(StepLedSlider, 0);

            ManualCol3.Width = new GridLength(0);
            ManualCol4.Width = new GridLength(0);
            Grid.SetRow(BottomLedsBox, 1); Grid.SetColumn(BottomLedsBox, 0);
            Grid.SetRow(MonitorIdxBox, 1); Grid.SetColumn(MonitorIdxBox, 1);

            BlePinOrderCol.Width = new GridLength(0);
            Grid.SetRow(ChannelOrderCombo, 1); Grid.SetColumn(ChannelOrderCombo, 0);

            BleMatCol2.Width = new GridLength(0);
            BleMatCol3.Width = new GridLength(0);
            Grid.SetRow(MatGainB, 1); Grid.SetColumn(MatGainB, 0);
            Grid.SetRow(MatGamma, 1); Grid.SetColumn(MatGamma, 1);
        }
        else
        {
            MainHeaderActionCol.Width = GridLength.Auto;
            Grid.SetRow(MainHeaderActions, 0); Grid.SetColumn(MainHeaderActions, 1);
            MainHeaderActions.HorizontalAlignment = HorizontalAlignment.Right;

            AlsBtnCol.Width = GridLength.Auto;
            Grid.SetRow(AlsResumeBtn, 0); Grid.SetColumn(AlsResumeBtn, 2);

            CalHeaderActionCol.Width = GridLength.Auto;
            Grid.SetRow(CalHeaderActions, 0); Grid.SetColumn(CalHeaderActions, 1);
            CalHeaderActions.HorizontalAlignment = HorizontalAlignment.Right;

            AutoDetectCol.Width = GridLength.Auto;
            Grid.SetRow(AutoDetectBtn, 0); Grid.SetColumn(AutoDetectBtn, 1);
            AutoDetectBtn.HorizontalAlignment = HorizontalAlignment.Right;

            UsbBasicCol2.Width = new GridLength(1, GridUnitType.Star);
            UsbBasicCol3.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(DirectionCombo, 0); Grid.SetColumn(DirectionCombo, 2);
            Grid.SetRow(StartOffsetBox, 0); Grid.SetColumn(StartOffsetBox, 3);

            StripTestBtnCol.Width = GridLength.Auto;
            StripTestSliderCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(StepLedSlider, 0); Grid.SetColumn(StepLedSlider, 1);

            ManualCol3.Width = new GridLength(1, GridUnitType.Star);
            ManualCol4.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(BottomLedsBox, 0); Grid.SetColumn(BottomLedsBox, 3);
            Grid.SetRow(MonitorIdxBox, 0); Grid.SetColumn(MonitorIdxBox, 4);

            BlePinOrderCol.Width = GridLength.Auto;
            Grid.SetRow(ChannelOrderCombo, 0); Grid.SetColumn(ChannelOrderCombo, 1);

            BleMatCol2.Width = new GridLength(1, GridUnitType.Star);
            BleMatCol3.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(MatGainB, 0); Grid.SetColumn(MatGainB, 2);
            Grid.SetRow(MatGamma, 0); Grid.SetColumn(MatGamma, 3);
        }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string devId && !string.IsNullOrEmpty(devId))
        {
            _pendingCalibrateDeviceId = devId;
        }
    }

    private void LoadAlsUi()
    {
        _suppress = true;
        var s = AppController.Current.Settings.AmbientSensor;
        var eng = AppController.Current.Engine;
        AlsEnableToggle.IsOn = s.Enabled;
        AlsFileToggle.IsOn = s.WatchExternalLuxFile;
        AlsExternalSlider.Value = s.ExternalLux;
        AlsSmoothSlider.Value = s.SmoothingSeconds;
        AlsResumeBtn.IsEnabled = eng.IsAlsManualOverridden;
        AlsStatusText.Text = eng.HasHardwareLightSensor
            ? $"Windows hardware light sensor detected · Latest: {(eng.LatestAmbientLux.HasValue ? $"{eng.LatestAmbientLux:0} lux" : "waiting")} · External file: {SettingsStore.ExternalLuxFilePath}"
            : $"No built-in light sensor detected · Use manual lux or write JSON to {SettingsStore.ExternalLuxFilePath}";
        _suppress = false;
    }

    private void RebuildDevicesList()
    {
        var snaps = AppController.Current.Engine.GetDeviceSnapshots();
        DevicesListPanel.Children.Clear();

        if (snaps.Count == 0)
        {
            DevicesListPanel.Children.Add(new TextBlock
            {
                Text = "No lights configured yet. Plug in your Robobloq USB monitor light or click Scan Bluetooth LE for ELK-BLEDOM.",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
            });
            return;
        }

        foreach (var snap in snaps)
        {
            var cfg = AppController.Current.Engine.FindDeviceConfig(snap.Id);
            if (cfg is null) continue;

            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };

            var left = new StackPanel { Spacing = 3 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(snap.Status == ConnectionStatus.Connected
                    ? ColorHelper.FromArgb(255, 34, 197, 94)
                    : ColorHelper.FromArgb(255, 130, 140, 155))
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = snap.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            left.Children.Add(titleRow);

            string spec = snap.Transport == DeviceTransport.RobobloqUsb
                ? $"USB · {snap.LedCount} LEDs · {(int)snap.Sides} sides"
                : $"BLE · {cfg.Calibration.ChannelOrder} · {cfg.Calibration.BleSamplingMode}";
            string grpText = snap.SyncGroupId is not null ? "Linked to Sync Group" : "Independent";
            string detail = $"{spec} · {snap.Status} · {grpText}";
            if (!string.IsNullOrWhiteSpace(snap.StatusMessage)) detail += $" · {snap.StatusMessage}";
            left.Children.Add(new TextBlock
            {
                Text = detail,
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            // Calibration is ONLY opened when user explicitly clicks Calibrate!
            var calBtn = new Button { Content = "Calibrate" };
            calBtn.Click += (_, _) => OpenCalibrationView(snap.Id);

            var grpBtn = new ToggleButton { Content = snap.SyncGroupId is not null ? "Linked" : "Link Group", IsChecked = snap.SyncGroupId is not null };
            grpBtn.Click += (_, _) =>
            {
                if (grpBtn.IsChecked == true)
                {
                    var grp = AppController.Current.Engine.EnsureDefaultSyncGroup();
                    AppController.Current.Engine.SetDeviceSyncGroup(snap.Id, grp.Id);
                }
                else
                {
                    AppController.Current.Engine.SetDeviceSyncGroup(snap.Id, null);
                }
                RebuildDevicesList();
            };

            var connBtn = new Button { Content = cfg.ReleasedForHandoff ? "Reclaim" : (snap.Status == ConnectionStatus.Connected ? "Disconnect" : "Connect") };
            connBtn.Click += async (_, _) =>
            {
                if (cfg.ReleasedForHandoff) await AppController.Current.Engine.ReclaimReleasedDeviceAsync(snap.Id);
                else if (snap.Status == ConnectionStatus.Connected) await AppController.Current.Engine.DisconnectDeviceAsync(snap.Id);
                else if (cfg.Transport == DeviceTransport.RobobloqUsb) await AppController.Current.Engine.RefreshUsbDevicesAsync();
                else await AppController.Current.Engine.ConnectBleDeviceAsync(new DiscoveredLightDevice(cfg.Id, cfg.Name, cfg.Transport, cfg.AddressOrPath, 1));
                RebuildDevicesList();
            };

            var rmBtn = new Button { Content = "Forget" };
            rmBtn.Click += async (_, _) =>
            {
                await AppController.Current.Engine.RemoveSavedDeviceAsync(snap.Id);
                RebuildDevicesList();
            };

            actions.Children.Add(calBtn);
            actions.Children.Add(grpBtn);
            actions.Children.Add(connBtn);
            actions.Children.Add(rmBtn);

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(left, 0);
                Grid.SetRow(actions, 1);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(left, 0);
                Grid.SetColumn(actions, 1);
            }

            grid.Children.Add(left);
            grid.Children.Add(actions);
            card.Child = grid;
            DevicesListPanel.Children.Add(card);
        }
    }

    private void OpenCalibrationView(string deviceId)
    {
        var cfg = AppController.Current.Engine.FindDeviceConfig(deviceId);
        if (cfg is null) return;
        _editingDeviceId = deviceId;
        _suppress = true;

        CalibrationHeader.Text = $"Calibrate — {cfg.Name}";
        UsbCalibrationSection.Visibility = cfg.Transport == DeviceTransport.RobobloqUsb ? Visibility.Visible : Visibility.Collapsed;
        BleCalibrationSection.Visibility = cfg.Transport == DeviceTransport.ElkBledomBle ? Visibility.Visible : Visibility.Collapsed;

        SelectByTag(SidesCombo, cfg.Calibration.Sides.ToString());
        LedCountBox.Value = cfg.Calibration.LedCount;
        SelectByTag(DirectionCombo, cfg.Calibration.Direction.ToString());
        StartOffsetBox.Value = cfg.Calibration.StartOffset;
        StepLedSlider.Maximum = Math.Max(1, cfg.Calibration.LedCount - 1);
        ManualEdgesToggle.IsOn = cfg.Calibration.UseManualEdgeCounts;
        LeftLedsBox.Value = cfg.Calibration.LeftLeds;
        TopLedsBox.Value = cfg.Calibration.TopLeds;
        RightLedsBox.Value = cfg.Calibration.RightLeds;
        BottomLedsBox.Value = cfg.Calibration.BottomLeds;
        MonitorIdxBox.Value = cfg.Calibration.MonitorIndex;

        SelectByTag(ChannelOrderCombo, cfg.Calibration.ChannelOrder.ToString());
        SelectByTag(ElkVariantCombo, cfg.Calibration.ElkVariant.ToString());
        BleMaxHzBox.Value = cfg.Calibration.BleMaxHz;
        BleDeltaBox.Value = cfg.Calibration.BleDeltaThreshold;
        MatGainR.Value = cfg.Calibration.ColorMatrix.GainR;
        MatGainG.Value = cfg.Calibration.ColorMatrix.GainG;
        MatGainB.Value = cfg.Calibration.ColorMatrix.GainB;
        MatGamma.Value = cfg.Calibration.ColorMatrix.Gamma;

        MainDevicesView.Visibility = Visibility.Collapsed;
        CalibrationView.Visibility = Visibility.Visible;
        PageTransitionHelper.AnimateSlideFadeIn(CalibrationView, fromX: 32, fromY: 0, durationMs: 220);
        _suppress = false;

        AppController.Current.PushInPageSubView($"Calibrate — {cfg.Name}", () => CloseCalibrationView(restore: true));
    }

    private void CloseCalibrationView(bool restore)
    {
        bool wasOpen = CalibrationView.Visibility == Visibility.Visible;
        if (restore && AppController.Current.Engine.IsCalibrating)
        {
            _ = AppController.Current.Engine.EndStripCalibrationAsync(restoreLighting: true);
        }
        CalibrationView.Visibility = Visibility.Collapsed;
        MainDevicesView.Visibility = Visibility.Visible;
        if (wasOpen) PageTransitionHelper.AnimateSlideFadeIn(MainDevicesView, fromX: -24, fromY: 0, durationMs: 200);
        _editingDeviceId = null;
    }

    private void OnCancelCalibrationClick(object sender, RoutedEventArgs e)
    {
        CloseCalibrationView(restore: true);
        AppController.Current.PopInPageSubView();
    }

    private async void OnSaveCalibrationClick(object sender, RoutedEventArgs e)
    {
        if (_editingDeviceId is null) return;
        var cfg = AppController.Current.Engine.FindDeviceConfig(_editingDeviceId);
        if (cfg is null) return;

        cfg.Calibration.LedCount = SafeInt(LedCountBox, cfg.Calibration.LedCount, 1, 127);
        if ((SidesCombo.SelectedItem as ComboBoxItem)?.Tag is string sideTag && Enum.TryParse<StripSidesCoverage>(sideTag, out var sides))
            cfg.Calibration.Sides = sides;
        if ((DirectionCombo.SelectedItem as ComboBoxItem)?.Tag is string dirTag && Enum.TryParse<StripDirection>(dirTag, out var dir))
            cfg.Calibration.Direction = dir;
        cfg.Calibration.StartOffset = SafeInt(StartOffsetBox, 0, 0, 126);
        cfg.Calibration.UseManualEdgeCounts = ManualEdgesToggle.IsOn;
        if (cfg.Calibration.UseManualEdgeCounts)
        {
            cfg.Calibration.LeftLeds = SafeInt(LeftLedsBox, 0, 0, 127);
            cfg.Calibration.TopLeds = SafeInt(TopLedsBox, 0, 0, 127);
            cfg.Calibration.RightLeds = SafeInt(RightLedsBox, 0, 0, 127);
            cfg.Calibration.BottomLeds = SafeInt(BottomLedsBox, 0, 0, 127);
        }
        else
        {
            cfg.Calibration.RecalculateDefaultEdges();
        }
        cfg.Calibration.MonitorIndex = SafeInt(MonitorIdxBox, 0, 0, 15);

        if ((ChannelOrderCombo.SelectedItem as ComboBoxItem)?.Tag is string co && Enum.TryParse<ChannelOrder>(co, out var order))
            cfg.Calibration.ChannelOrder = order;
        if ((ElkVariantCombo.SelectedItem as ComboBoxItem)?.Tag is string ev && Enum.TryParse<ElkProtocolVariant>(ev, out var variant))
            cfg.Calibration.ElkVariant = variant;

        cfg.Calibration.BleMaxHz = SafeInt(BleMaxHzBox, 18, 4, 30);
        cfg.Calibration.BleDeltaThreshold = SafeInt(BleDeltaBox, 2, 0, 16);
        cfg.Calibration.ColorMatrix.GainR = MatGainR.Value;
        cfg.Calibration.ColorMatrix.GainG = MatGainG.Value;
        cfg.Calibration.ColorMatrix.GainB = MatGainB.Value;
        cfg.Calibration.ColorMatrix.Gamma = MatGamma.Value;

        await AppController.Current.Engine.EndStripCalibrationAsync(restoreLighting: true);
        AppController.Current.Engine.NotifySettingsMutated();
        CloseCalibrationView(restore: false);
        AppController.Current.PopInPageSubView();
        RebuildDevicesList();
        ShowInfo($"Saved calibration for {cfg.Name} ({cfg.Calibration.LedCount} LEDs, {(int)cfg.Calibration.Sides} sides).", InfoBarSeverity.Success);
    }

    private async void OnAutoDetectRobobloqClick(object sender, RoutedEventArgs e)
    {
        if (_editingDeviceId is null) return;
        AutoDetectBtn.IsEnabled = false;
        try
        {
            var (detected, leds, sides) = await AppController.Current.Engine.AutoDetectRobobloqHardwareAsync(_editingDeviceId);
            if (detected)
            {
                LedCountBox.Value = leds;
                SelectByTag(SidesCombo, sides.ToString());
                ShowInfo($"Auto-detected {leds} LEDs from Robobloq controller (suggested {(int)sides} sides).", InfoBarSeverity.Success);
            }
            else
            {
                ShowInfo("Controller did not return an explicit LED count reply; keeping your current LED count and 3-side default. Use the physical strip test below to verify.", InfoBarSeverity.Informational);
            }
        }
        finally { AutoDetectBtn.IsEnabled = true; }
    }

    private void OnSidesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((SidesCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<StripSidesCoverage>(tag, out var sides))
        {
            var tmp = new DeviceCalibration { LedCount = SafeInt(LedCountBox, 65, 1, 127), Sides = sides };
            tmp.RecalculateDefaultEdges();
            LeftLedsBox.Value = tmp.LeftLeds;
            TopLedsBox.Value = tmp.TopLeds;
            RightLedsBox.Value = tmp.RightLeds;
            BottomLedsBox.Value = tmp.BottomLeds;
        }
    }

    private async void OnTestLed1Click(object sender, RoutedEventArgs e)
    {
        if (_editingDeviceId is null) return;
        var dir = (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag as string == "CounterClockwise" ? StripDirection.CounterClockwise : StripDirection.Clockwise;
        await AppController.Current.Engine.HighlightCalibrationLedAsync(_editingDeviceId, 0, SafeInt(LedCountBox, 65, 1, 127), dir, SafeInt(StartOffsetBox, 0, 0, 126));
    }

    private async void OnTestSidesClick(object sender, RoutedEventArgs e)
    {
        if (_editingDeviceId is null) return;
        var sides = Enum.TryParse<StripSidesCoverage>((SidesCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var s) ? s : StripSidesCoverage.ThreeSidesArch;
        var dir = (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag as string == "CounterClockwise" ? StripDirection.CounterClockwise : StripDirection.Clockwise;
        await AppController.Current.Engine.HighlightCalibrationSidesPreviewAsync(_editingDeviceId, SafeInt(LedCountBox, 65, 1, 127), sides, dir, SafeInt(StartOffsetBox, 0, 0, 126));
    }

    private async void OnStepLedSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppress || _editingDeviceId is null) return;
        var dir = (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag as string == "CounterClockwise" ? StripDirection.CounterClockwise : StripDirection.Clockwise;
        await AppController.Current.Engine.HighlightCalibrationLedAsync(_editingDeviceId, (int)e.NewValue, SafeInt(LedCountBox, 65, 1, 127), dir, SafeInt(StartOffsetBox, 0, 0, 126));
    }

    private async void OnReleaseHandoffClick(object sender, RoutedEventArgs e)
    {
        if (_editingDeviceId is null) return;
        string? path = await AppController.Current.Engine.ReleaseDeviceForHandoffAsync(_editingDeviceId);
        CloseCalibrationView(restore: false);
        AppController.Current.PopInPageSubView();
        RebuildDevicesList();
        if (path is not null) ShowInfo($"Strip released and handoff exported to {path}", InfoBarSeverity.Success);
    }

    private void OnPinTestRedClick(object s, RoutedEventArgs e) { if (_editingDeviceId is not null) _ = AppController.Current.Engine.SendPinOrderTestColorAsync(_editingDeviceId, new RgbColor(255, 0, 0)); }
    private void OnPinTestGreenClick(object s, RoutedEventArgs e) { if (_editingDeviceId is not null) _ = AppController.Current.Engine.SendPinOrderTestColorAsync(_editingDeviceId, new RgbColor(0, 255, 0)); }
    private void OnPinTestBlueClick(object s, RoutedEventArgs e) { if (_editingDeviceId is not null) _ = AppController.Current.Engine.SendPinOrderTestColorAsync(_editingDeviceId, new RgbColor(0, 0, 255)); }

    private static int SafeInt(NumberBox box, int fallback, int min, int max)
        => double.IsNaN(box.Value) || double.IsInfinity(box.Value) ? fallback : Math.Clamp((int)Math.Round(box.Value), min, max);

    private void OnAlsToggled(object s, RoutedEventArgs e)
    {
        if (_suppress) return;
        var als = AppController.Current.Settings.AmbientSensor;
        als.Enabled = AlsEnableToggle.IsOn;
        als.WatchExternalLuxFile = AlsFileToggle.IsOn;
        als.UseExternalLux = !AppController.Current.Engine.HasHardwareLightSensor && !als.WatchExternalLuxFile;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        var als = AppController.Current.Settings.AmbientSensor;
        als.ExternalLux = AlsExternalSlider.Value;
        als.SmoothingSeconds = (int)AlsSmoothSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsResumeClick(object s, RoutedEventArgs e)
    {
        AppController.Current.Engine.ResumeAmbientSensor();
        LoadAlsUi();
    }

    private async void OnRefreshUsbClick(object sender, RoutedEventArgs e)
    {
        await AppController.Current.Engine.RefreshUsbDevicesAsync();
        RebuildDevicesList();
        ShowInfo($"USB refresh complete. {AppController.Current.Engine.ConnectedDeviceCount} device(s) connected.", InfoBarSeverity.Informational);
    }

    private async void OnScanBleClick(object sender, RoutedEventArgs e)
    {
        ScanBleButton.IsEnabled = false;
        ScanBleButton.Content = "Scanning (5s)...";
        BleDiscoveryPanel.Children.Clear();
        try
        {
            var found = await AppController.Current.Engine.ScanBleDevicesAsync(5);
            BleDiscoveryCard.Visibility = Visibility.Visible;
            if (found.Count == 0)
            {
                BleDiscoveryPanel.Children.Add(new TextBlock
                {
                    Text = "No ELK-BLEDOM strips found nearby. Ensure Bluetooth is on and the strip is not currently held by a phone app.",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
                });
                return;
            }
            foreach (var dev in found)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = dev.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                info.Children.Add(new TextBlock { Text = $"{dev.AddressOrPath} · {dev.SignalRssi} dBm", Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });
                Grid.SetColumn(info, 0);

                var btn = new Button { Content = "Connect (Independent)", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
                btn.Click += async (_, _) =>
                {
                    btn.IsEnabled = false; btn.Content = "Connecting...";
                    bool ok = await AppController.Current.Engine.ConnectBleDeviceAsync(dev);
                    btn.Content = ok ? "Connected" : "Retry"; btn.IsEnabled = !ok;
                    RebuildDevicesList();
                };
                Grid.SetColumn(btn, 1);
                row.Children.Add(info); row.Children.Add(btn);
                BleDiscoveryPanel.Children.Add(row);
            }
        }
        finally
        {
            ScanBleButton.IsEnabled = true;
            ScanBleButton.Content = "Scan Bluetooth LE";
        }
    }

    private void ShowInfo(string msg, InfoBarSeverity sev)
    {
        DeviceInfoBar.Message = msg;
        DeviceInfoBar.Severity = sev;
        DeviceInfoBar.IsOpen = true;
    }

    private static void SelectByTag(ComboBox cb, string tag)
    {
        foreach (ComboBoxItem i in cb.Items)
        {
            if (i.Tag?.ToString() == tag) { cb.SelectedItem = i; return; }
        }
    }
}
