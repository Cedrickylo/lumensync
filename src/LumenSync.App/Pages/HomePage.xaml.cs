using LumenSync.App.Services;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace LumenSync.App.Pages;

public sealed partial class HomePage : Page
{
    private readonly Dictionary<string, Grid> _previewBarsByDevice = new();
    private readonly Dictionary<string, (string LayoutKey, SolidColorBrush[] Brushes)> _previewBrushesByDevice = new();
    private bool _suppress = true;
    private bool _isCompactLayout;

    public HomePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged += OnEngineStateChanged;
        AppController.Current.Engine.PreviewUpdated += OnPreviewUpdated;
        RefreshDashboard();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
        AppController.Current.Engine.PreviewUpdated -= OnPreviewUpdated;
        _previewBarsByDevice.Clear();
        _previewBrushesByDevice.Clear();
    }

    private void OnEngineStateChanged() => DispatcherQueue.TryEnqueue(RefreshDashboard);

    private void OnPreviewUpdated(IReadOnlyList<LightDeviceSnapshot> snaps) => DispatcherQueue.TryEnqueue(() =>
    {
        foreach (var snap in snaps)
        {
            if (_previewBarsByDevice.TryGetValue(snap.Id, out var bar))
            {
                FillPreviewBar(bar, snap);
            }
        }
    });

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompactLayout)
        {
            _isCompactLayout = compact;
            ApplyResponsiveGridLayout();
            RebuildLightCards();
        }
    }

    private void ApplyResponsiveGridLayout()
    {
        if (_isCompactLayout)
        {
            MasterRightCol.Width = new GridLength(0);
            Grid.SetRow(MasterActionsPanel, 1);
            Grid.SetColumn(MasterActionsPanel, 0);

            InfoSecondCol.Width = new GridLength(0);
            Grid.SetRow(RoutinesInfoCard, 1);
            Grid.SetColumn(RoutinesInfoCard, 0);
        }
        else
        {
            MasterRightCol.Width = GridLength.Auto;
            Grid.SetRow(MasterActionsPanel, 0);
            Grid.SetColumn(MasterActionsPanel, 1);

            InfoSecondCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(RoutinesInfoCard, 0);
            Grid.SetColumn(RoutinesInfoCard, 1);
        }
    }

    private void RefreshDashboard()
    {
        _suppress = true;
        try
        {
            var engine = AppController.Current.Engine;
            var settings = AppController.Current.Settings;
            var snaps = engine.GetDeviceSnapshots();
            int connected = engine.ConnectedDeviceCount;

            OverviewHeadline.Text = connected == 0
                ? "No lights connected"
                : $"{connected} light{(connected > 1 ? "s" : "")} connected{(engine.AnyLightOn ? " · Active" : " · Standby")}";

            EcoPillText.Text = PowerEfficiencyManager.IsEcoQosActive
                ? "Efficiency Mode: Active"
                : "Efficiency Mode: Standby";

            GamePillText.Text = engine.IsGameModeActive
                ? $"Game Mode: Active{(engine.ActiveGameProcess is not null ? $" ({engine.ActiveGameProcess})" : "")}"
                : $"Game Mode: {(settings.GameMode.ActivationPolicy == GameModeActivationPolicy.ManualOnly ? "Manual" : "Auto")}";

            HomeGameModeBtn.IsChecked = engine.IsGameModeActive;
            MasterPowerBtn.Content = engine.AnyLightOn ? "All Off" : "All On";

            int avgB = settings.Devices.Count > 0 ? (int)settings.Devices.Average(d => d.Brightness) : 80;
            MasterBrightSlider.Value = avgB;
            MasterBrightText.Text = $"{avgB}%";

            LightsCountNum.Text = settings.Devices.Count.ToString();

            // Dual-light Sync Group & Complementary Mood state
            bool allLinked = settings.Devices.Count >= 2 && settings.Devices.All(d => d.SyncGroupId is not null);
            LinkAllSyncToggle.IsChecked = allLinked;
            LinkAllSyncToggle.IsEnabled = settings.Devices.Count >= 2;
            SyncStatusTag.Text = allLinked ? "Linked in Sync Group" : "Independent";

            var bleDev = settings.Devices.FirstOrDefault(d => d.Transport == DeviceTransport.ElkBledomBle);
            ComplementaryMoodToggle.IsEnabled = bleDev is not null;
            ComplementaryMoodToggle.IsChecked = bleDev?.Calibration.BleSamplingMode == BleSyncSamplingMode.ComplementaryMood;

            // Routines & Environment status (non-jittering independent number blocks)
            if (engine.FocusTimer.IsRunning)
            {
                FocusStatusPrefix.Text = $"Focus timer: {(engine.FocusTimer.IsBreakPhase ? "Break" : "Focus")} ·";
                FocusStatusTimeNum.Text = $"{engine.FocusTimer.Remaining:mm\\:ss}";
                FocusStatusTimeNum.Visibility = Visibility.Visible;
                FocusStatusSuffix.Visibility = Visibility.Visible;
            }
            else
            {
                FocusStatusPrefix.Text = "Focus timer: Stopped";
                FocusStatusTimeNum.Visibility = Visibility.Collapsed;
                FocusStatusSuffix.Visibility = Visibility.Collapsed;
            }

            SchedCountNum.Text = settings.Schedules.Count(s => s.Enabled).ToString();
            AppRuleCountNum.Text = settings.AppRules.Count(r => r.Enabled).ToString();

            if (settings.AmbientSensor.Enabled)
            {
                AmbientStatusPrefix.Text = "Ambient sensor: Active ·";
                AmbientLuxNum.Text = engine.LatestAmbientLux.HasValue ? $"{engine.LatestAmbientLux:0} lux" : "waiting";
                AmbientLuxNum.Visibility = Visibility.Visible;
            }
            else
            {
                AmbientStatusPrefix.Text = "Ambient sensor: Off";
                AmbientLuxNum.Visibility = Visibility.Collapsed;
            }

            RebuildLightCards();
            RebuildFavorites();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void RebuildLightCards()
    {
        var snaps = AppController.Current.Engine.GetDeviceSnapshots();
        LightsCardsGrid.Children.Clear();
        LightsCardsGrid.ColumnDefinitions.Clear();
        LightsCardsGrid.RowDefinitions.Clear();
        _previewBarsByDevice.Clear();
        _previewBrushesByDevice.Clear();

        if (snaps.Count == 0)
        {
            EmptyLightsCard.Visibility = Visibility.Visible;
            return;
        }
        EmptyLightsCard.Visibility = Visibility.Collapsed;

        int cols = _isCompactLayout ? 1 : 2;
        for (int c = 0; c < cols; c++)
            LightsCardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int rows = (snaps.Count + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            LightsCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < snaps.Count; i++)
        {
            var snap = snaps[i];
            var card = BuildLightCard(snap);
            Grid.SetRow(card, i / cols);
            Grid.SetColumn(card, i % cols);
            LightsCardsGrid.Children.Add(card);
        }
    }

    private Border BuildLightCard(LightDeviceSnapshot snap)
    {
        var card = new Border { Style = (Style)Application.Current.Resources["SurfaceCardStyle"] };
        var stack = new StackPanel { Spacing = 10 };

        // Header row: status dot + name + Power toggle
        var topRow = new Grid();
        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameLine.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(snap.Status == ConnectionStatus.Connected
                ? ColorHelper.FromArgb(255, 34, 197, 94)
                : ColorHelper.FromArgb(255, 130, 140, 155))
        });
        nameLine.Children.Add(new TextBlock { Text = snap.Name, FontSize = 14.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        titleStack.Children.Add(nameLine);

        string spec = snap.Transport == DeviceTransport.RobobloqUsb
            ? $"USB · {snap.LedCount:D2} LEDs · {(int)snap.Sides} sides"
            : "Bluetooth LE · ELK";
        var specRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        specRow.Children.Add(new TextBlock
        {
            Text = $"{spec} · {(snap.PowerOn ? snap.Mode.ToString() : "Standby")}",
            Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
        });
        if (snap.PowerOn && snap.FramesPerSecond > 0.5)
        {
            specRow.Children.Add(new TextBlock { Text = "·", Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });
            specRow.Children.Add(new TextBlock
            {
                Text = $"{snap.FramesPerSecond:0} FPS",
                MinWidth = 44,
                Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"],
                TextAlignment = TextAlignment.Left
            });
        }
        titleStack.Children.Add(specRow);

        var pwr = new ToggleSwitch
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 0,
            OnContent = "",
            OffContent = "",
            IsOn = snap.PowerOn
        };
        pwr.Toggled += (_, _) =>
        {
            if (!_suppress) _ = AppController.Current.Engine.SetDevicePowerAsync(snap.Id, pwr.IsOn);
        };

        topRow.Children.Add(titleStack);
        topRow.Children.Add(pwr);
        stack.Children.Add(topRow);

        // Live color / LED strip bar
        var barBorder = new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 17, 19, 25)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6),
            Height = 20
        };
        var barGrid = new Grid { ColumnSpacing = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
        FillPreviewBar(barGrid, snap);
        _previewBarsByDevice[snap.Id] = barGrid;
        barBorder.Child = barGrid;
        stack.Children.Add(barBorder);

        // Individual Brightness slider
        var sliderRow = new Grid { ColumnSpacing = 8 };
        sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        var pctLabel = new TextBlock
        {
            Text = $"{snap.Brightness}%",
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"]
        };
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = snap.Brightness };
        slider.ValueChanged += (_, e) =>
        {
            pctLabel.Text = $"{(int)e.NewValue}%";
            if (_suppress) return;
            var cfg = AppController.Current.Engine.FindDeviceConfig(snap.Id);
            if (cfg is not null)
            {
                cfg.Brightness = (int)e.NewValue;
                AppController.Current.Engine.NotifyManualBrightnessEdit();
                AppController.Current.Engine.NotifySettingsMutated();
            }
        };
        Grid.SetColumn(slider, 0);
        Grid.SetColumn(pctLabel, 1);
        sliderRow.Children.Add(slider);
        sliderRow.Children.Add(pctLabel);
        stack.Children.Add(sliderRow);

        // Quick Action buttons
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var openBtn = new Button { Content = "Open Controls", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        openBtn.Click += (_, _) => AppController.Current.NavigateToDeviceControl(snap.Id);

        var calBtn = new Button { Content = "Calibrate" };
        calBtn.Click += (_, _) => AppController.Current.OpenDeviceCalibrationFromAnywhere(snap.Id);

        btnRow.Children.Add(openBtn);
        btnRow.Children.Add(calBtn);
        stack.Children.Add(btnRow);

        card.Child = stack;
        return card;
    }

    private void FillPreviewBar(Grid barGrid, LightDeviceSnapshot snap)
    {
        var colors = snap.CurrentPreviewColors;
        bool isBle = snap.Transport == DeviceTransport.ElkBledomBle;
        int slots = isBle ? 1 : Math.Min(Math.Max(1, snap.LedCount), 28);
        string layoutKey = isBle ? "BLE:1" : $"STRIP:{slots}";

        if (!_previewBrushesByDevice.TryGetValue(snap.Id, out var cached) || cached.LayoutKey != layoutKey)
        {
            barGrid.Children.Clear();
            barGrid.ColumnDefinitions.Clear();

            var brushes = new SolidColorBrush[slots];
            if (isBle)
            {
                var brush = new SolidColorBrush(Color.FromArgb(255, 44, 48, 60));
                brushes[0] = brush;
                barGrid.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = brush
                });
            }
            else
            {
                for (int i = 0; i < slots; i++)
                {
                    barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var brush = new SolidColorBrush(Color.FromArgb(255, 40, 44, 56));
                    brushes[i] = brush;
                    var cell = new Border
                    {
                        CornerRadius = new CornerRadius(1.5),
                        Background = brush
                    };
                    Grid.SetColumn(cell, i);
                    barGrid.Children.Add(cell);
                }
            }
            cached = (layoutKey, brushes);
            _previewBrushesByDevice[snap.Id] = cached;
        }

        if (isBle)
        {
            var c = colors.Length > 0 && snap.PowerOn ? colors[0] : new RgbColor(44, 48, 60);
            cached.Brushes[0].Color = Color.FromArgb(255, c.R, c.G, c.B);
            return;
        }

        for (int i = 0; i < cached.Brushes.Length; i++)
        {
            int srcIdx = colors.Length > 0 ? Math.Min(i * colors.Length / cached.Brushes.Length, colors.Length - 1) : 0;
            var c = (colors.Length > 0 && snap.PowerOn) ? colors[srcIdx] : new RgbColor(40, 44, 56);
            cached.Brushes[i].Color = Color.FromArgb(255, c.R, c.G, c.B);
        }
    }

    private void RebuildFavorites()
    {
        FavoriteScenesWrap.Children.Clear();
        var favs = AppController.Current.Settings.Scenes.Where(s => s.IsFavorite).OrderBy(s => s.SortOrder).Take(6).ToList();
        if (favs.Count == 0)
        {
            FavoriteScenesWrap.Children.Add(new TextBlock { Text = "Favorite scenes from Scenes & Palettes appear here.", Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });
            return;
        }
        foreach (var sc in favs)
        {
            RgbColor.TryParseHex(sc.PreviewHex, out var c);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B)) });
            sp.Children.Add(new TextBlock { Text = sc.Name, FontSize = 12.5 });
            var btn = new Button { Content = sp, Padding = new Thickness(10, 6, 12, 6), CornerRadius = new CornerRadius(6) };
            btn.Click += (_, _) => _ = AppController.Current.Engine.ApplySceneAsync(sc.Id);
            FavoriteScenesWrap.Children.Add(btn);
        }
    }

    private void OnMasterBrightnessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (MasterBrightText is not null) MasterBrightText.Text = $"{(int)e.NewValue}%";
        if (_suppress) return;
        int val = (int)e.NewValue;
        foreach (var d in AppController.Current.Settings.Devices) d.Brightness = val;
        AppController.Current.Engine.NotifyManualBrightnessEdit();
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnMasterPowerClick(object sender, RoutedEventArgs e)
        => _ = AppController.Current.Engine.SetAllPowerAsync(!AppController.Current.Engine.AnyLightOn);

    private async void OnScanAllClick(object sender, RoutedEventArgs e)
    {
        await AppController.Current.Engine.RefreshUsbDevicesAsync();
        var ble = await AppController.Current.Engine.ScanBleDevicesAsync(4);
        foreach (var b in ble) await AppController.Current.Engine.ConnectBleDeviceAsync(b);
        RefreshDashboard();
    }

    private async void OnRefreshUsbClick(object sender, RoutedEventArgs e)
    {
        await AppController.Current.Engine.RefreshUsbDevicesAsync();
        RefreshDashboard();
    }

    private async void OnScanBleClick(object sender, RoutedEventArgs e)
    {
        var ble = await AppController.Current.Engine.ScanBleDevicesAsync(5);
        foreach (var b in ble) await AppController.Current.Engine.ConnectBleDeviceAsync(b);
        RefreshDashboard();
    }

    private void OnToggleLinkAllClick(object sender, RoutedEventArgs e)
    {
        bool link = LinkAllSyncToggle.IsChecked == true;
        var grp = link ? AppController.Current.Engine.EnsureDefaultSyncGroup() : null;
        foreach (var d in AppController.Current.Settings.Devices)
        {
            AppController.Current.Engine.SetDeviceSyncGroup(d.Id, grp?.Id);
        }
        RefreshDashboard();
    }

    private void OnToggleComplementaryClick(object sender, RoutedEventArgs e)
    {
        var bleDev = AppController.Current.Settings.Devices.FirstOrDefault(d => d.Transport == DeviceTransport.ElkBledomBle);
        if (bleDev is null) return;
        bleDev.Calibration.BleSamplingMode = ComplementaryMoodToggle.IsChecked == true
            ? BleSyncSamplingMode.ComplementaryMood
            : BleSyncSamplingMode.DominantScreen;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnHomeGameModeClick(object sender, RoutedEventArgs e)
        => AppController.Current.Engine.ToggleManualGameMode();
}
