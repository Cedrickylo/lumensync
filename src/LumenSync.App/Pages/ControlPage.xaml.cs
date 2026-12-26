using LumenSync.App.Services;
using LumenSync.Core.Models;
using LumenSync.Core.Protocols;
using LumenSync.Hardware.Capture;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;

namespace LumenSync.App.Pages;

public sealed partial class ControlPage : Page
{
    private bool _suppressEvents = true;
    private bool _isCompactStacked;
    private bool _isEditingColorPicker;
    private Color? _lastSyncedPickerColor;
    private string? _lastSyncedHex;
    private long _ignorePickerEventsUntilTick;
    private LightingMode? _lastRenderedMode;
    private string _lastPaletteSignature = string.Empty;
    private string _previewLayoutKey = string.Empty;
    private SolidColorBrush[] _perimeterBrushes = Array.Empty<SolidColorBrush>();
    private SolidColorBrush[] _linearBarBrushes = Array.Empty<SolidColorBrush>();
    private readonly SolidColorBrush _colorHexSwatchBrush = new(Color.FromArgb(255, 255, 184, 108));
    private readonly SolidColorBrush _previewDotConnectedBrush = new(ColorHelper.FromArgb(255, 34, 197, 94));
    private readonly SolidColorBrush _previewDotDisconnectedBrush = new(ColorHelper.FromArgb(255, 100, 116, 139));
    private List<DisplayInfo> _displays = new();
    private List<WindowInfo> _windows = new();

    public void PlayDeviceSwitchAnimation()
    {
        PageTransitionHelper.AnimateSlideFadeIn(ControlLayoutGrid, fromX: 0, fromY: 14, durationMs: 200);
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        bool stacked = w < 780;
        if (stacked != _isCompactStacked)
        {
            _isCompactStacked = stacked;
            if (stacked)
            {
                InspectorCol.Width = new GridLength(0);
                PrimaryRow.Height = GridLength.Auto;
                Grid.SetRow(InspectorBorder, 1);
                Grid.SetColumn(InspectorBorder, 0);
                InspectorBorder.BorderThickness = new Thickness(0, 1, 0, 0);
                OuterCompactScroll.VerticalScrollMode = ScrollMode.Enabled;
                OuterCompactScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                LeftScroll.VerticalScrollMode = ScrollMode.Disabled;
                LeftScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                InspectorScroll.VerticalScrollMode = ScrollMode.Disabled;
                InspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                InspectorCol.Width = new GridLength(304);
                PrimaryRow.Height = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(InspectorBorder, 0);
                Grid.SetColumn(InspectorBorder, 1);
                InspectorBorder.BorderThickness = new Thickness(1, 0, 0, 0);
                OuterCompactScroll.VerticalScrollMode = ScrollMode.Disabled;
                OuterCompactScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                LeftScroll.VerticalScrollMode = ScrollMode.Enabled;
                LeftScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                InspectorScroll.VerticalScrollMode = ScrollMode.Enabled;
                InspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        // Stack mode header actions cleanly on narrow widths so Save Scene never collides with subtitle
        if (w < 540)
        {
            Grid.SetRow(ModeActionButtons, 1);
            Grid.SetColumn(ModeActionButtons, 0);
            ModeActionButtons.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            Grid.SetRow(ModeActionButtons, 0);
            Grid.SetColumn(ModeActionButtons, 1);
            ModeActionButtons.HorizontalAlignment = HorizontalAlignment.Right;
        }

        // Collapse 5-pill mode labels to icons only on very compact widths
        Visibility lblVis = (stacked ? w < 490 : w < 900) ? Visibility.Collapsed : Visibility.Visible;
        ModeLblColor.Visibility = lblVis;
        ModeLblScreen.Visibility = lblVis;
        ModeLblMusic.Visibility = lblVis;
        ModeLblBlend.Visibility = lblVis;
        ModeLblEffects.Visibility = lblVis;
    }

    private static readonly string[] QuickSwatches = { "#FFB46A", "#F5F3EE", "#38BDF8", "#6366F1", "#EC4899", "#22C55E", "#F97316", "#EF4444" };

    public ControlPage()
    {
        InitializeComponent();

        foreach (var fx in ElkBledomProtocol.HardwareEffects)
        {
            BleHardwareEffectCombo.Items.Add(new ComboBoxItem { Content = $"{fx.Name} ({fx.Category})", Tag = fx.Id });
        }

        BuildQuickSwatches();
        ColorHexSwatch.Background = _colorHexSwatchBrush;
        MainColorPicker.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnColorPickerUserInteraction), true);
        MainColorPicker.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnColorPickerUserInteraction), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnColorPickerUserInteraction(object sender, RoutedEventArgs e)
    {
        _ignorePickerEventsUntilTick = 0;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged += OnEngineStateChanged;
        AppController.Current.Engine.PreviewUpdated += OnPreviewUpdated;
        AppController.Current.SelectedDeviceChanged += OnSelectedDeviceChanged;
        RefreshSequenceList();
        LoadSelectedTargetIntoUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
        AppController.Current.Engine.PreviewUpdated -= OnPreviewUpdated;
        AppController.Current.SelectedDeviceChanged -= OnSelectedDeviceChanged;
        _previewLayoutKey = string.Empty;
        _perimeterBrushes = Array.Empty<SolidColorBrush>();
        _linearBarBrushes = Array.Empty<SolidColorBrush>();
        PreviewPerimeterCanvas.Children.Clear();
        LinearLedStrip.Children.Clear();
    }

    private void OnEngineStateChanged() => DispatcherQueue.TryEnqueue(LoadSelectedTargetIntoUi);
    private void OnSelectedDeviceChanged() => DispatcherQueue.TryEnqueue(LoadSelectedTargetIntoUi);

    private void OnPreviewUpdated(IReadOnlyList<LightDeviceSnapshot> snaps) => DispatcherQueue.TryEnqueue(() =>
    {
        var dev = AppController.Current.GetSelectedDevice();
        var snap = snaps.FirstOrDefault(s => s.Id == dev?.Id) ?? snaps.FirstOrDefault();
        if (snap is not null) RenderPreview(snap);

        if (AppController.Current.Engine.IsRecordingSequence)
            RecordStatusText.Text = $"Recording: {AppController.Current.Engine.RecordingElapsedSeconds:0.0}s / 60.0s";

        if (PcLoadLiveText is not null && InspPcLoad.Visibility == Visibility.Visible)
            PcLoadLiveText.Text = $"CPU {AppController.Current.Engine.LastCpuPercent:0}% · RAM {AppController.Current.Engine.LastRamPercent:0}%";
    });

    private ModeTuningSet? GetActiveTuning(out LightDeviceConfig? dev, out SyncGroupConfig? grp)
    {
        dev = AppController.Current.GetSelectedDevice();
        grp = null;
        if (dev is null) return null;
        string? syncGrpId = dev.SyncGroupId;
        if (syncGrpId is not null)
        {
            grp = AppController.Current.Settings.SyncGroups.FirstOrDefault(g => g.Id == syncGrpId);
            if (grp is not null) return grp.Tuning;
        }
        return dev.Tuning;
    }

    private void BuildQuickSwatches()
    {
        QuickSwatchesPanel.Children.Clear();
        foreach (string hex in QuickSwatches)
        {
            if (!RgbColor.TryParseHex(hex, out var c)) continue;
            var btn = new Button
            {
                Width = 34,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B))
            };
            ToolTipService.SetToolTip(btn, hex);
            btn.Click += (_, _) => ApplySolidHex(hex);
            QuickSwatchesPanel.Children.Add(btn);
        }
    }

    private void LoadSelectedTargetIntoUi()
    {
        _suppressEvents = true;
        try
        {
            RebuildFavoritesStrip();
            RebuildEffectPalettes();

            var tuning = GetActiveTuning(out var dev, out var grp);
            if (dev is null || tuning is null)
            {
                ModeHeadline.Text = "Ready";
                ModeSubtitle.Text = "Plug in your Robobloq USB backlight or scan for ELK-BLEDOM in Device setup.";
                SyncLinkPill.IsEnabled = false;
                RenderEmptyPreview();
                return;
            }

            SyncLinkPill.IsEnabled = true;
            SyncLinkPill.IsChecked = dev.SyncGroupId is not null;
            SyncLinkText.Text = dev.SyncGroupId is not null ? "Linked to Group" : "Independent";

            LightingMode mode = grp?.Mode ?? dev.Mode;
            if (mode == LightingMode.Off) mode = LightingMode.Color;

            UpdateModeHeadersAndVisibility(mode, tuning);

            // Color
            if (RgbColor.TryParseHex(tuning.Color.HexColor, out var col))
            {
                var uiCol = Color.FromArgb(255, col.R, col.G, col.B);
                string normalizedHex = col.ToHex();
                _lastSyncedPickerColor = uiCol;
                _lastSyncedHex = normalizedHex;

                if (mode == LightingMode.Color && !_isEditingColorPicker &&
                    (MainColorPicker.Color.R != uiCol.R || MainColorPicker.Color.G != uiCol.G || MainColorPicker.Color.B != uiCol.B))
                {
                    _ignorePickerEventsUntilTick = Environment.TickCount64 + 350;
                    MainColorPicker.Color = uiCol;
                }
                _colorHexSwatchBrush.Color = uiCol;
                if (ColorHexInputBox.FocusState == FocusState.Unfocused && ColorHexInputBox.Text != normalizedHex)
                {
                    ColorHexInputBox.Text = normalizedHex;
                }
            }
            WhiteTempToggle.IsOn = tuning.Color.UseWhiteTemperature;
            KelvinSlider.Value = tuning.Color.Kelvin;
            BiasGainR.Value = tuning.Color.BiasGainR;
            BiasGainG.Value = tuning.Color.BiasGainG;
            BiasGainB.Value = tuning.Color.BiasGainB;
            if (CalibrationNoteBox.FocusState == FocusState.Unfocused && CalibrationNoteBox.Text != tuning.Color.CalibrationNote)
            {
                CalibrationNoteBox.Text = tuning.Color.CalibrationNote;
            }

            // Screen
            SelectComboByTag(ScreenSourceCombo, tuning.Screen.SourceKind.ToString());
            if (mode == LightingMode.Screen)
            {
                PopulateCaptureTargets(tuning.Screen);
            }
            ScreenSmoothSlider.Value = tuning.Screen.Smoothing;
            BlackBarToggle.IsOn = tuning.Screen.BlackBarDetection;
            ScreenFpsSlider.Value = tuning.Screen.TargetFps;
            ScreenSaturationSlider.Value = tuning.Screen.Saturation;
            ScreenGammaSlider.Value = tuning.Screen.Gamma;
            CropLeftSlider.Value = tuning.Screen.CropLeft;
            CropTopSlider.Value = tuning.Screen.CropTop;
            CropRightSlider.Value = tuning.Screen.CropRight;
            CropBottomSlider.Value = tuning.Screen.CropBottom;
            SelectComboByTag(BleSamplingCombo, dev.Calibration.BleSamplingMode.ToString());

            // Music
            SelectComboByTag(AudioSourceCombo, tuning.Music.AudioSource.ToString());
            SelectComboByTag(MusicStyleCombo, tuning.Music.Style.ToString());
            MusicBeatSlider.Value = tuning.Music.BeatResponse;
            MusicGainSlider.Value = tuning.Music.Gain;
            MusicGateSlider.Value = tuning.Music.NoiseGate;
            MusicReleaseSlider.Value = tuning.Music.Release;

            // Blend
            BlendWeightSlider.Value = tuning.Blend.ScreenWeight;
            BlendAudioDepthSlider.Value = tuning.Blend.AudioBrightnessDepth;
            BlendFallbackToggle.IsOn = tuning.Blend.KeepRunningIfOneSourceFails;

            // Effects
            if (!string.IsNullOrWhiteSpace(tuning.Effects.PaletteId))
            {
                SelectComboByTag(EffectPaletteCombo, tuning.Effects.PaletteId);
            }
            EffectSpeedSlider.Value = tuning.Effects.Speed;
            EffectSmoothSlider.Value = tuning.Effects.Smoothing;
            EffectScaleSlider.Value = tuning.Effects.Scale;
            SelectComboByTag(EffectDirCombo, tuning.Effects.Reverse ? "Reverse" : "Forward");

            // BLE Hardware FX
            BleHardwareSpeedSlider.Value = tuning.BleHardware.Speed;
            foreach (ComboBoxItem item in BleHardwareEffectCombo.Items)
            {
                if (item.Tag is byte b && b == tuning.BleHardware.EffectId) { BleHardwareEffectCombo.SelectedItem = item; break; }
            }

            // Replay / Circadian / PC Load
            if (!string.IsNullOrWhiteSpace(tuning.Replay.SequenceFilePath))
            {
                SelectComboByTag(SavedSequenceCombo, tuning.Replay.SequenceFilePath);
            }
            ReplaySpeedSlider.Value = tuning.Replay.SpeedMultiplier;
            ReplayLoopToggle.IsOn = tuning.Replay.Loop;
            ReplayRemapToggle.IsOn = tuning.Replay.RemapToCurrentStrip;
            CircDayKelvin.Value = tuning.Circadian.DayKelvin;
            CircNightKelvin.Value = tuning.Circadian.NightKelvin;
            CircDayBright.Value = tuning.Circadian.DayBrightness;
            CircNightBright.Value = tuning.Circadian.NightBrightness;
            PcLoadMemToggle.IsOn = tuning.PcLoad.IncludeMemoryLoad;
            PcLoadBarToggle.IsOn = tuning.PcLoad.ShowAsBarMeter;

            var snap = AppController.Current.Engine.GetDeviceSnapshots().FirstOrDefault(s => s.Id == dev.Id);
            if (snap is not null) RenderPreview(snap);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void UpdateModeHeadersAndVisibility(LightingMode mode, ModeTuningSet tuning)
    {
        ModeBtnColor.IsChecked = mode == LightingMode.Color;
        ModeBtnScreen.IsChecked = mode == LightingMode.Screen;
        ModeBtnMusic.IsChecked = mode == LightingMode.Music;
        ModeBtnBlend.IsChecked = mode == LightingMode.Blend;
        ModeBtnEffects.IsChecked = mode == LightingMode.Effects;

        (string headline, string sub, string inspTitle) = mode switch
        {
            LightingMode.Color => ("Color", "Solid color and calibrated bias lighting", "Color settings"),
            LightingMode.Screen => ("Screen Sync", "Mirrors your display edges in real time", "Screen settings"),
            LightingMode.Music => ("Music Reactive", "Real-time WASAPI FFT audio visualization", "Music settings"),
            LightingMode.Blend => ("Blend", "Screen colors modulated by audio brightness", "Blend settings"),
            LightingMode.Effects => (tuning.Effects.Effect.ToString(), "Animated pattern", "Effect settings"),
            LightingMode.Studio => ("Studio Composition", "Layered effects & addressable zones", "Studio settings"),
            LightingMode.Replay => ("RGB Replay", "Offline recorded LED sequence playback", "Replay settings"),
            LightingMode.BleHardwareEffect => ("ELK Hardware FX", "Onboard Bluetooth controller pattern (0% CPU)", "Hardware pattern"),
            LightingMode.Circadian => ("Circadian Curve", "Adaptive day-to-night color temperature", "Circadian settings"),
            LightingMode.PcLoad => ("PC Load Glow", "Live CPU & memory ambient visualization", "PC Load settings"),
            _ => ("Color", "Solid color", "Settings")
        };

        ModeHeadline.Text = headline;
        ModeSubtitle.Text = sub;
        InspectorTitle.Text = inspTitle;
        PreviewModeTag.Text = headline;

        EffectCardsSection.Visibility = mode == LightingMode.Effects ? Visibility.Visible : Visibility.Collapsed;
        ColorQuickSection.Visibility = mode == LightingMode.Color ? Visibility.Visible : Visibility.Collapsed;

        InspColor.Visibility = mode == LightingMode.Color ? Visibility.Visible : Visibility.Collapsed;
        InspScreen.Visibility = mode == LightingMode.Screen ? Visibility.Visible : Visibility.Collapsed;
        if (mode == LightingMode.Screen && _displays.Count == 0) RefreshCaptureSources();
        InspMusic.Visibility = mode == LightingMode.Music ? Visibility.Visible : Visibility.Collapsed;
        InspBlend.Visibility = mode == LightingMode.Blend ? Visibility.Visible : Visibility.Collapsed;
        InspEffects.Visibility = mode == LightingMode.Effects ? Visibility.Visible : Visibility.Collapsed;
        InspBleFx.Visibility = mode == LightingMode.BleHardwareEffect ? Visibility.Visible : Visibility.Collapsed;
        InspReplay.Visibility = mode == LightingMode.Replay ? Visibility.Visible : Visibility.Collapsed;
        InspCircadian.Visibility = mode == LightingMode.Circadian ? Visibility.Visible : Visibility.Collapsed;
        InspPcLoad.Visibility = mode == LightingMode.PcLoad ? Visibility.Visible : Visibility.Collapsed;
        InspStudio.Visibility = mode == LightingMode.Studio ? Visibility.Visible : Visibility.Collapsed;

        if (_lastRenderedMode != mode)
        {
            _lastRenderedMode = mode;
            FrameworkElement? activeInspector = mode switch
            {
                LightingMode.Color => InspColor,
                LightingMode.Screen => InspScreen,
                LightingMode.Music => InspMusic,
                LightingMode.Blend => InspBlend,
                LightingMode.Effects => InspEffects,
                LightingMode.BleHardwareEffect => InspBleFx,
                LightingMode.Replay => InspReplay,
                LightingMode.Circadian => InspCircadian,
                LightingMode.PcLoad => InspPcLoad,
                LightingMode.Studio => InspStudio,
                _ => null
            };
            if (activeInspector is not null)
                PageTransitionHelper.AnimateSlideFadeIn(activeInspector, fromX: 0, fromY: 10, durationMs: 170);
        }
    }

    private void RenderEmptyPreview()
    {
        _previewLayoutKey = string.Empty;
        _perimeterBrushes = Array.Empty<SolidColorBrush>();
        _linearBarBrushes = Array.Empty<SolidColorBrush>();
        PreviewPerimeterCanvas.Children.Clear();
        LinearLedStrip.Children.Clear();
        PreviewCenterTitle.Text = "Not connected";
        PreviewCenterSub.Text = "Efficiency Mode active";
        LedRangeCaption.Text = "LED 01 → 65";
    }

    private void RenderPreview(LightDeviceSnapshot snap)
    {
        PreviewDot.Fill = snap.Status == ConnectionStatus.Connected
            ? _previewDotConnectedBrush
            : _previewDotDisconnectedBrush;
        PreviewCenterTitle.Text = snap.Mode.ToString();
        PreviewCenterSub.Text = snap.Status == ConnectionStatus.Connected
            ? (snap.PowerOn ? $"{snap.Name} · {(snap.FramesPerSecond > 0.5 ? $"{snap.FramesPerSecond:0} FPS" : "Static")}" : "Stopped")
            : "No output";

        int ledCount = Math.Clamp(snap.LedCount, 1, 127);
        LedRangeCaption.Text = snap.Transport == DeviceTransport.RobobloqUsb
            ? $"LED 01 → {ledCount} · {(int)snap.Sides} sides"
            : "ELK-BLEDOM Single Zone";

        var colors = snap.CurrentPreviewColors;
        string layoutKey = $"{(int)snap.Transport}:{ledCount}:{(int)snap.Sides}";

        if (snap.Transport == DeviceTransport.ElkBledomBle)
        {
            var c = colors.Length > 0 && snap.PowerOn ? colors[0] : new RgbColor(46, 52, 66);
            var uiColor = Color.FromArgb(255, c.R, c.G, c.B);

            if (_previewLayoutKey != layoutKey)
            {
                _previewLayoutKey = layoutKey;
                PreviewPerimeterCanvas.Children.Clear();
                LinearLedStrip.Children.Clear();
                LinearLedStrip.ColumnDefinitions.Clear();

                var barBrush = new SolidColorBrush(uiColor);
                var linearBrush = new SolidColorBrush(uiColor);
                _perimeterBrushes = new[] { barBrush };
                _linearBarBrushes = new[] { linearBrush };

                var bar = new Rectangle
                {
                    Width = 260,
                    Height = 14,
                    RadiusX = 7,
                    RadiusY = 7,
                    Fill = barBrush
                };
                Canvas.SetLeft(bar, 60);
                Canvas.SetTop(bar, 24);
                PreviewPerimeterCanvas.Children.Add(bar);

                LinearLedStrip.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = linearBrush
                });
            }
            else
            {
                _perimeterBrushes[0].Color = uiColor;
                _linearBarBrushes[0].Color = uiColor;
            }
            return;
        }

        int barSlots = Math.Min(ledCount, 48);
        if (_previewLayoutKey != layoutKey)
        {
            _previewLayoutKey = layoutKey;
            PreviewPerimeterCanvas.Children.Clear();
            LinearLedStrip.Children.Clear();
            LinearLedStrip.ColumnDefinitions.Clear();

            var pts = DeviceCalibration.ComputeStripPositions(ledCount, snap.Sides, 16f / 9f);
            double leftX = 34, topY = 16, boxW = 312, boxH = 140;

            _perimeterBrushes = new SolidColorBrush[ledCount];
            for (int i = 0; i < ledCount; i++)
            {
                var brush = new SolidColorBrush(Color.FromArgb(255, 48, 52, 66));
                _perimeterBrushes[i] = brush;
                var dot = new Rectangle
                {
                    Width = 7,
                    Height = 7,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = brush
                };
                Canvas.SetLeft(dot, leftX + pts[i].X * boxW - 3.5);
                Canvas.SetTop(dot, topY + pts[i].Y * boxH - 3.5);
                PreviewPerimeterCanvas.Children.Add(dot);
            }

            _linearBarBrushes = new SolidColorBrush[barSlots];
            for (int i = 0; i < barSlots; i++)
            {
                LinearLedStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var brush = new SolidColorBrush(Color.FromArgb(255, 34, 38, 48));
                _linearBarBrushes[i] = brush;
                var cell = new Border
                {
                    Height = 8,
                    CornerRadius = new CornerRadius(1.5),
                    Background = brush
                };
                Grid.SetColumn(cell, i);
                LinearLedStrip.Children.Add(cell);
            }
        }

        for (int i = 0; i < _perimeterBrushes.Length; i++)
        {
            var col = (colors.Length > 0 && snap.PowerOn)
                ? colors[Math.Min(i, colors.Length - 1)]
                : new RgbColor(48, 52, 66);
            _perimeterBrushes[i].Color = Color.FromArgb(255, col.R, col.G, col.B);
        }

        for (int i = 0; i < _linearBarBrushes.Length; i++)
        {
            int srcIdx = i * ledCount / _linearBarBrushes.Length;
            var col = (colors.Length > 0 && snap.PowerOn)
                ? colors[Math.Min(srcIdx, colors.Length - 1)]
                : new RgbColor(34, 38, 48);
            _linearBarBrushes[i].Color = Color.FromArgb(255, col.R, col.G, col.B);
        }
    }

    private void RebuildFavoritesStrip()
    {
        FavoritesStripPanel.Children.Clear();
        var favs = AppController.Current.Settings.Scenes.Where(s => s.IsFavorite).OrderBy(s => s.SortOrder).Take(6).ToList();
        if (favs.Count == 0)
        {
            FavoritesStripPanel.Children.Add(new TextBlock { Text = "Favorite scenes from the Scenes page appear here.", Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });
            return;
        }
        foreach (var sc in favs)
        {
            var btn = new Button { Padding = new Thickness(10, 6, 12, 6), CornerRadius = new CornerRadius(6) };
            RgbColor.TryParseHex(sc.PreviewHex, out var c);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B)) });
            sp.Children.Add(new TextBlock { Text = sc.Name, FontSize = 12.5 });
            btn.Content = sp;
            // Apply favorite scene ONLY to the currently selected light on this device page!
            btn.Click += (_, _) =>
            {
                var dev = AppController.Current.GetSelectedDevice();
                if (dev is null) return;
                if (dev.SyncGroupId is not null)
                {
                    foreach (var d in AppController.Current.Settings.Devices.Where(x => x.SyncGroupId == dev.SyncGroupId))
                        _ = AppController.Current.Engine.ApplySceneAsync(sc.Id, d.Id);
                }
                else
                {
                    _ = AppController.Current.Engine.ApplySceneAsync(sc.Id, dev.Id);
                }
            };
            FavoritesStripPanel.Children.Add(btn);
        }
    }

    private void RebuildEffectPalettes()
    {
        var pals = AppController.Current.Settings.Palettes;
        string sig = string.Join("|", pals.Select(p => $"{p.Id}:{p.Name}"));
        if (sig == _lastPaletteSignature || EffectPaletteCombo.IsDropDownOpen) return;

        _lastPaletteSignature = sig;
        EffectPaletteCombo.Items.Clear();
        foreach (var p in pals)
        {
            EffectPaletteCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
        }
        if (EffectPaletteCombo.Items.Count > 0) EffectPaletteCombo.SelectedIndex = 0;
    }

    private void ApplySolidHex(string hex)
    {
        if (!RgbColor.TryParseHex(hex, out var rgb)) return;
        ApplyColorFromInspector(rgb, syncPicker: true, syncHexBox: true, immediateSave: true);
    }

    private void ApplyColorFromInspector(RgbColor rgb, bool syncPicker, bool syncHexBox, bool immediateSave)
    {
        var tuning = GetActiveTuning(out var dev, out var grp);
        if (dev is null || tuning is null) return;

        string normalizedHex = rgb.ToHex();
        var uiCol = Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
        _lastSyncedPickerColor = uiCol;
        _lastSyncedHex = normalizedHex;

        tuning.Color.HexColor = normalizedHex;
        tuning.Color.UseWhiteTemperature = false;
        tuning.Color.BiasCalibrationActive = false;

        if (grp is not null)
        {
            grp.Mode = LightingMode.Color;
            grp.PowerOn = true;
            foreach (var d in AppController.Current.Settings.Devices.Where(x => x.SyncGroupId == grp.Id))
                d.PowerOn = true;
        }
        else
        {
            dev.Mode = LightingMode.Color;
            dev.PowerOn = true;
        }

        bool prevSuppress = _suppressEvents;
        _suppressEvents = true;
        try
        {
            _colorHexSwatchBrush.Color = uiCol;
            WhiteTempToggle.IsOn = false;
            if (syncPicker &&
                (MainColorPicker.Color.R != uiCol.R || MainColorPicker.Color.G != uiCol.G || MainColorPicker.Color.B != uiCol.B))
            {
                _ignorePickerEventsUntilTick = Environment.TickCount64 + 350;
                MainColorPicker.Color = uiCol;
            }
            if (syncHexBox)
            {
                ColorHexInputBox.Text = normalizedHex;
            }
        }
        finally
        {
            _suppressEvents = prevSuppress;
        }

        AppController.Current.Engine.NotifySettingsMutated(debounceSave: !immediateSave);
    }

    private void SetActiveMode(LightingMode mode)
    {
        var dev = AppController.Current.GetSelectedDevice();
        if (dev is null) return;
        if (dev.SyncGroupId is not null)
        {
            var grp = AppController.Current.Settings.SyncGroups.FirstOrDefault(g => g.Id == dev.SyncGroupId);
            if (grp is not null)
            {
                grp.Mode = mode;
                grp.PowerOn = true;
                AppController.Current.Engine.NotifySettingsMutated();
                return;
            }
        }
        _ = AppController.Current.Engine.SetDeviceModeAsync(dev.Id, mode);
    }

    private void OnModePillClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb && tb.Tag is string tag && Enum.TryParse<LightingMode>(tag, out var mode))
        {
            tb.IsChecked = true; // Behave like a segmented radio bar (never unchecks active mode)
            SetActiveMode(mode);
        }
    }

    private void OnExtraModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag && Enum.TryParse<LightingMode>(tag, out var mode))
            SetActiveMode(mode);
    }

    private void OnSyncLinkPillClick(object sender, RoutedEventArgs e)
    {
        var dev = AppController.Current.GetSelectedDevice();
        if (dev is null) return;
        if (SyncLinkPill.IsChecked == true)
        {
            var grp = AppController.Current.Engine.EnsureDefaultSyncGroup();
            AppController.Current.Engine.SetDeviceSyncGroup(dev.Id, grp.Id);
        }
        else
        {
            AppController.Current.Engine.SetDeviceSyncGroup(dev.Id, null);
        }
    }

    private async void OnPickScreenColorClick(object sender, RoutedEventArgs e)
    {
        EyedropperBtn.IsEnabled = false;
        try
        {
            await Task.Delay(2000);
            var picked = ScreenSampler.SamplePixelAtCursor();
            ApplySolidHex(picked.ToHex());
        }
        finally { EyedropperBtn.IsEnabled = true; }
    }

    private void OnOpenStudioInlineClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.NavigateToSubPage(typeof(StudioPage), "Studio");
    }

    private void OnEffectCardClick(object sender, RoutedEventArgs e)
    {
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if (sender is Button b && b.Tag is string tag && Enum.TryParse<BuiltInEffectKind>(tag, out var fx))
        {
            tuning.Effects.Effect = fx;
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnSaveSceneClick(object sender, RoutedEventArgs e)
    {
        var tuning = GetActiveTuning(out var dev, out var grp);
        if (dev is null || tuning is null) return;
        var json = System.Text.Json.JsonSerializer.Serialize(tuning, Core.Engine.SettingsStore.JsonOptions);
        var copy = System.Text.Json.JsonSerializer.Deserialize<ModeTuningSet>(json, Core.Engine.SettingsStore.JsonOptions) ?? new ModeTuningSet();
        AppController.Current.Settings.Scenes.Add(new ScenePreset
        {
            Name = $"Scene {AppController.Current.Settings.Scenes.Count + 1}",
            Mode = grp?.Mode ?? dev.Mode,
            Brightness = dev.Brightness,
            Tuning = copy,
            PreviewHex = copy.Color.HexColor,
            SortOrder = AppController.Current.Settings.Scenes.Count
        });
        AppController.Current.Engine.SaveSettings();
        RebuildFavoritesStrip();
    }

    private void RefreshCaptureSources()
    {
        _displays = ScreenSampler.EnumerateDisplays();
        _windows = ScreenSampler.EnumerateCapturableWindows();
        var tuning = GetActiveTuning(out _, out _);
        PopulateCaptureTargets(tuning?.Screen);
    }

    private void PopulateCaptureTargets(ScreenModeSettings? screenTuning = null)
    {
        bool prevSuppress = _suppressEvents;
        _suppressEvents = true;
        try
        {
            DisplayOrWindowCombo.Items.Clear();
            bool isWin = (ScreenSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string == "SelectedWindow";
            ComboBoxItem? matched = null;
            if (isWin)
            {
                foreach (var w in _windows)
                {
                    var item = new ComboBoxItem { Content = $"{w.Title} ({w.ProcessName})", Tag = w.Hwnd };
                    DisplayOrWindowCombo.Items.Add(item);
                    if (screenTuning is not null && w.Hwnd == screenTuning.TargetWindowHwnd)
                        matched = item;
                }
            }
            else
            {
                foreach (var d in _displays)
                {
                    var item = new ComboBoxItem { Content = d.Name, Tag = d.Index };
                    DisplayOrWindowCombo.Items.Add(item);
                    if (screenTuning is not null && d.Index == screenTuning.DisplayIndex)
                        matched = item;
                }
            }

            if (matched is not null) DisplayOrWindowCombo.SelectedItem = matched;
            else if (DisplayOrWindowCombo.Items.Count > 0) DisplayOrWindowCombo.SelectedIndex = 0;
        }
        finally
        {
            _suppressEvents = prevSuppress;
        }
    }

    private void RefreshSequenceList()
    {
        SavedSequenceCombo.Items.Clear();
        foreach (var path in AppController.Current.Engine.ListSavedSequenceFiles())
            SavedSequenceCombo.Items.Add(new ComboBoxItem { Content = System.IO.Path.GetFileNameWithoutExtension(path), Tag = path });
    }

    private void OnColorPickerChanged(ColorPicker s, ColorChangedEventArgs args)
    {
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible) return;
        if (Environment.TickCount64 < _ignorePickerEventsUntilTick) return;

        // Guard against deferred WinUI 3 ColorPicker.ColorChanged firing after page load or device switch
        var tuning = GetActiveTuning(out var dev, out var grp);
        if (dev is null || tuning is null) return;
        LightingMode activeMode = grp?.Mode ?? dev.Mode;
        if (activeMode != LightingMode.Color && activeMode != LightingMode.Off) return;

        if (_lastSyncedPickerColor is Color synced &&
            synced.R == args.NewColor.R && synced.G == args.NewColor.G && synced.B == args.NewColor.B)
        {
            return;
        }

        _isEditingColorPicker = true;
        try
        {
            var rgb = new RgbColor(args.NewColor.R, args.NewColor.G, args.NewColor.B);
            ApplyColorFromInspector(
                rgb,
                syncPicker: false,
                syncHexBox: ColorHexInputBox.FocusState == FocusState.Unfocused,
                immediateSave: false);
        }
        finally
        {
            _isEditingColorPicker = false;
        }
    }

    private void OnColorHexTextChanged(object sender, TextChangedEventArgs e)
    {
        // WinUI 3 TextBox.TextChanged can fire asynchronously after programmatic assignment on load/device switch.
        // Only apply edits that come from active user focus while the Color inspector is visible.
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible || ColorHexInputBox.FocusState == FocusState.Unfocused)
            return;

        string raw = ColorHexInputBox.Text.Trim();
        string digits = raw.StartsWith('#') ? raw[1..] : raw;
        if (digits.Length == 6 && RgbColor.TryParseHex(digits, out var rgb))
        {
            if (string.Equals(rgb.ToHex(), _lastSyncedHex, StringComparison.OrdinalIgnoreCase)) return;
            ApplyColorFromInspector(rgb, syncPicker: true, syncHexBox: false, immediateSave: true);
        }
    }

    private void OnColorHexKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitColorHexInput();
            e.Handled = true;
        }
    }

    private void OnColorHexLostFocus(object sender, RoutedEventArgs e)
    {
        CommitColorHexInput();
    }

    private void CommitColorHexInput()
    {
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible) return;

        var tuning = GetActiveTuning(out _, out _);
        if (RgbColor.TryParseHex(ColorHexInputBox.Text, out var rgb))
        {
            string normalized = rgb.ToHex();
            if (tuning is not null &&
                RgbColor.TryParseHex(tuning.Color.HexColor, out var existing) &&
                string.Equals(existing.ToHex(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                bool prevSuppressHex = _suppressEvents;
                _suppressEvents = true;
                try { ColorHexInputBox.Text = normalized; }
                finally { _suppressEvents = prevSuppressHex; }
                return;
            }
            ApplyColorFromInspector(rgb, syncPicker: true, syncHexBox: true, immediateSave: true);
            return;
        }

        if (tuning is not null && RgbColor.TryParseHex(tuning.Color.HexColor, out var current))
        {
            bool prevSuppress = _suppressEvents;
            _suppressEvents = true;
            try { ColorHexInputBox.Text = current.ToHex(); }
            finally { _suppressEvents = prevSuppress; }
        }
    }

    private void OnColorSettingChanged(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Color.UseWhiteTemperature = WhiteTempToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnColorSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Color.Kelvin = (int)KelvinSlider.Value;
        tuning.Color.BiasGainR = BiasGainR.Value;
        tuning.Color.BiasGainG = BiasGainG.Value;
        tuning.Color.BiasGainB = BiasGainB.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnColorNoteChanged(object s, TextChangedEventArgs e)
    {
        if (_suppressEvents || InspColor.Visibility != Visibility.Visible || CalibrationNoteBox.FocusState == FocusState.Unfocused) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Color.CalibrationNote = CalibrationNoteBox.Text;
        AppController.Current.Engine.SaveSettings();
    }

    private void OnScreenSettingChanged(object s, object e)
    {
        if (_suppressEvents || InspScreen.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((ScreenSourceCombo.SelectedItem as ComboBoxItem)?.Tag is string srcTag && Enum.TryParse<ScreenCaptureSourceKind>(srcTag, out var sk))
        {
            if (tuning.Screen.SourceKind != sk) { tuning.Screen.SourceKind = sk; PopulateCaptureTargets(tuning.Screen); }
        }
        tuning.Screen.BlackBarDetection = BlackBarToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnScreenTargetChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspScreen.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if (DisplayOrWindowCombo.SelectedItem is ComboBoxItem item)
        {
            if (item.Tag is int dispIdx) tuning.Screen.DisplayIndex = dispIdx;
            else if (item.Tag is long hwnd) { tuning.Screen.TargetWindowHwnd = hwnd; tuning.Screen.TargetWindowTitle = item.Content?.ToString(); }
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnScreenSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspScreen.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Screen.Smoothing = ScreenSmoothSlider.Value;
        tuning.Screen.TargetFps = (int)ScreenFpsSlider.Value;
        tuning.Screen.Saturation = ScreenSaturationSlider.Value;
        tuning.Screen.Gamma = ScreenGammaSlider.Value;
        tuning.Screen.CropLeft = CropLeftSlider.Value;
        tuning.Screen.CropTop = CropTopSlider.Value;
        tuning.Screen.CropRight = Math.Max(CropLeftSlider.Value + 0.05, CropRightSlider.Value);
        tuning.Screen.CropBottom = Math.Max(CropTopSlider.Value + 0.05, CropBottomSlider.Value);
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnBleSamplingChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspScreen.Visibility != Visibility.Visible) return;
        var dev = AppController.Current.GetSelectedDevice();
        if (dev is null) return;
        if ((BleSamplingCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<BleSyncSamplingMode>(tag, out var mode))
        {
            dev.Calibration.BleSamplingMode = mode;
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnRefreshCaptureSourcesClick(object s, RoutedEventArgs e) => RefreshCaptureSources();

    private void OnMusicSettingChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspMusic.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((AudioSourceCombo.SelectedItem as ComboBoxItem)?.Tag is string src && Enum.TryParse<AudioInputSource>(src, out var a)) tuning.Music.AudioSource = a;
        if ((MusicStyleCombo.SelectedItem as ComboBoxItem)?.Tag is string sty && Enum.TryParse<MusicVisualStyle>(sty, out var st)) tuning.Music.Style = st;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnMusicSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspMusic.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Music.BeatResponse = MusicBeatSlider.Value;
        tuning.Music.Gain = MusicGainSlider.Value;
        tuning.Music.NoiseGate = MusicGateSlider.Value;
        tuning.Music.Release = MusicReleaseSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnBlendSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspBlend.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Blend.AudioBrightnessDepth = BlendAudioDepthSlider.Value;
        tuning.Blend.ScreenWeight = BlendWeightSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnBlendSettingChanged(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspBlend.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Blend.KeepRunningIfOneSourceFails = BlendFallbackToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnEffectPaletteChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspEffects.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((EffectPaletteCombo.SelectedItem as ComboBoxItem)?.Tag is string id)
        {
            var pal = AppController.Current.Settings.Palettes.FirstOrDefault(p => p.Id == id);
            if (pal is not null && pal.ColorsHex.Count > 0)
            {
                tuning.Effects.PaletteId = id;
                tuning.Effects.PaletteHex = new List<string>(pal.ColorsHex);
                AppController.Current.Engine.NotifySettingsMutated();
            }
        }
    }

    private void OnEffectDirChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspEffects.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Effects.Reverse = (EffectDirCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Reverse";
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnEffectSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspEffects.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Effects.Speed = EffectSpeedSlider.Value;
        tuning.Effects.Smoothing = EffectSmoothSlider.Value;
        tuning.Effects.Scale = EffectScaleSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnBleHardwareEffectChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspBleFx.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((BleHardwareEffectCombo.SelectedItem as ComboBoxItem)?.Tag is byte fxId)
        {
            tuning.BleHardware.EffectId = fxId;
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnBleHardwareSpeedChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspBleFx.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.BleHardware.Speed = (int)BleHardwareSpeedSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnToggleRecordSequenceClick(object s, RoutedEventArgs e)
    {
        var engine = AppController.Current.Engine;
        if (!engine.IsRecordingSequence)
        {
            var dev = AppController.Current.GetSelectedDevice();
            engine.StartSequenceRecording(dev?.Calibration.LedCount ?? 65);
            RecordSeqButton.Content = "Stop & save recording";
            RecordStatusText.Text = "Recording live LED output...";
        }
        else
        {
            var path = engine.StopAndSaveSequenceRecording();
            RecordSeqButton.Content = "Start 60s recording";
            RecordStatusText.Text = path is not null ? $"Saved {System.IO.Path.GetFileName(path)}" : "Stopped.";
            RefreshSequenceList();
        }
    }

    private void OnReplaySettingChanged(object s, object e)
    {
        if (_suppressEvents || InspReplay.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((SavedSequenceCombo.SelectedItem as ComboBoxItem)?.Tag is string path) tuning.Replay.SequenceFilePath = path;
        tuning.Replay.Loop = ReplayLoopToggle.IsOn;
        tuning.Replay.RemapToCurrentStrip = ReplayRemapToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnReplaySliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspReplay.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Replay.SpeedMultiplier = ReplaySpeedSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnCircadianChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || InspCircadian.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Circadian.DayKelvin = (int)CircDayKelvin.Value;
        tuning.Circadian.NightKelvin = (int)CircNightKelvin.Value;
        tuning.Circadian.DayBrightness = (int)CircDayBright.Value;
        tuning.Circadian.NightBrightness = (int)CircNightBright.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnPcLoadToggled(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspPcLoad.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.PcLoad.IncludeMemoryLoad = PcLoadMemToggle.IsOn;
        tuning.PcLoad.ShowAsBarMeter = PcLoadBarToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag?.ToString() == tag) { combo.SelectedItem = item; return; }
        }
    }
}
