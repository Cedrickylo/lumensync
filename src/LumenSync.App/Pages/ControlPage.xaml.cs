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
    private sealed record EffectCardSpec(BuiltInEffectKind Kind, string Label, string[] GradientHex);

    private static readonly EffectCardSpec[] EffectCards =
    {
        new(BuiltInEffectKind.ColorFlow, "Flow", new[] { "#EF4444", "#22C55E", "#3B82F6" }),
        new(BuiltInEffectKind.Aurora, "Aurora", new[] { "#14B8A6", "#6366F1", "#EC4899" }),
        new(BuiltInEffectKind.Breathe, "Breathe", new[] { "#38BDF8", "#818CF8" }),
        new(BuiltInEffectKind.Comet, "Comet", new[] { "#1E293B", "#38BDF8", "#FFFFFF" }),
        new(BuiltInEffectKind.Ember, "Ember", new[] { "#7C2D12", "#EA580C", "#FDBA74" }),
        new(BuiltInEffectKind.RainbowWave, "Rainbow", new[] { "#EF4444", "#F59E0B", "#22C55E", "#3B82F6", "#A855F7" }),
        new(BuiltInEffectKind.OceanWave, "Ocean", new[] { "#0C4A6E", "#0EA5E9", "#A5F3FC" }),
        new(BuiltInEffectKind.CyberPulse, "Cyber", new[] { "#EC4899", "#6366F1", "#06B6D4" }),
        new(BuiltInEffectKind.Twinkle, "Twinkle", new[] { "#1E1B4B", "#818CF8", "#FFFFFF" }),
        new(BuiltInEffectKind.Plasma, "Plasma", new[] { "#9333EA", "#EC4899", "#F59E0B" }),
        new(BuiltInEffectKind.MeteorShower, "Meteors", new[] { "#0F172A", "#6366F1", "#E0F2FE" }),
        new(BuiltInEffectKind.Candlelight, "Candle", new[] { "#9A3412", "#F97316", "#FDE68A" })
    };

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
    private readonly Dictionary<BuiltInEffectKind, Button> _effectCardButtons = new();
    private readonly SolidColorBrush _colorHexSwatchBrush = new(Color.FromArgb(255, 255, 184, 108));
    private readonly SolidColorBrush _previewDotConnectedBrush = new(ColorHelper.FromArgb(255, 34, 197, 94));
    private readonly SolidColorBrush _previewDotDisconnectedBrush = new(ColorHelper.FromArgb(255, 100, 116, 139));
    private List<DisplayInfo> _displays = new();
    private List<WindowInfo> _windows = new();

    private static readonly string[] QuickSwatches = { "#FFB46A", "#F5F3EE", "#38BDF8", "#6366F1", "#EC4899", "#22C55E", "#F97316", "#EF4444" };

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
                InspectorCol.Width = new GridLength(312);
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
            BuildEffectCardsGrid();
        }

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

        Visibility lblVis = (stacked ? w < 490 : w < 900) ? Visibility.Collapsed : Visibility.Visible;
        ModeLblColor.Visibility = lblVis;
        ModeLblScreen.Visibility = lblVis;
        ModeLblMusic.Visibility = lblVis;
        ModeLblBlend.Visibility = lblVis;
        ModeLblEffects.Visibility = lblVis;
    }

    public ControlPage()
    {
        InitializeComponent();

        foreach (var fx in ElkBledomProtocol.HardwareEffects)
        {
            BleHardwareEffectCombo.Items.Add(new ComboBoxItem { Content = $"{fx.Name} ({fx.Category})", Tag = fx.Id });
        }

        foreach (var spec in EffectCards)
        {
            MusicReactiveEffectCombo.Items.Add(new ComboBoxItem { Content = spec.Label, Tag = spec.Kind.ToString() });
        }

        BuildEffectCardsGrid();
        BuildQuickSwatches();
        ColorHexSwatch.Background = _colorHexSwatchBrush;
        MainColorPicker.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnColorPickerUserInteraction), true);
        MainColorPicker.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnColorPickerUserInteraction), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void BuildEffectCardsGrid()
    {
        EffectCardsGrid.Children.Clear();
        EffectCardsGrid.ColumnDefinitions.Clear();
        EffectCardsGrid.RowDefinitions.Clear();
        _effectCardButtons.Clear();

        int cols = _isCompactStacked ? 3 : 4;
        for (int c = 0; c < cols; c++)
            EffectCardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int rows = (EffectCards.Length + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            EffectCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < EffectCards.Length; i++)
        {
            var spec = EffectCards[i];
            var brush = new LinearGradientBrush
            {
                StartPoint = new global::Windows.Foundation.Point(0, 0.5),
                EndPoint = new global::Windows.Foundation.Point(1, 0.5)
            };
            for (int g = 0; g < spec.GradientHex.Length; g++)
            {
                if (RgbColor.TryParseHex(spec.GradientHex[g], out var rc))
                {
                    double offset = spec.GradientHex.Length == 1 ? 0 : (double)g / (spec.GradientHex.Length - 1);
                    brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, rc.R, rc.G, rc.B), Offset = offset });
                }
            }

            var bar = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = brush };
            var lbl = new TextBlock { Text = spec.Label, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center };
            var sp = new StackPanel { Spacing = 6 };
            sp.Children.Add(bar);
            sp.Children.Add(lbl);

            var btn = new Button
            {
                Tag = spec.Kind.ToString(),
                Content = sp,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 10, 8, 10),
                CornerRadius = new CornerRadius(8)
            };
            btn.Click += OnEffectCardClick;
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            EffectCardsGrid.Children.Add(btn);
            _effectCardButtons[spec.Kind] = btn;
        }

        var tuning = GetActiveTuning(out _, out _);
        if (tuning is not null) UpdateEffectCardHighlight(tuning.Effects.Effect);
    }

    private void UpdateEffectCardHighlight(BuiltInEffectKind activeEffect)
    {
        var accentBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out object b) ? b as Brush : null;
        foreach (var (kind, btn) in _effectCardButtons)
        {
            if (kind == activeEffect && accentBrush is not null)
            {
                btn.BorderBrush = accentBrush;
                btn.BorderThickness = new Thickness(2);
            }
            else
            {
                btn.ClearValue(Control.BorderBrushProperty);
                btn.ClearValue(Control.BorderThicknessProperty);
            }
        }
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
        {
            RecordLiveRow.Visibility = Visibility.Visible;
            RecordStatusText.Visibility = Visibility.Collapsed;
            RecordElapsedText.Text = $"{AppController.Current.Engine.RecordingElapsedSeconds:0.0}s";
        }
        else if (RecordLiveRow.Visibility == Visibility.Visible)
        {
            RecordLiveRow.Visibility = Visibility.Collapsed;
            RecordStatusText.Visibility = Visibility.Visible;
        }

        if (InspPcLoad.Visibility == Visibility.Visible)
        {
            PcCpuPctText.Text = $"{AppController.Current.Engine.LastCpuPercent:0}%";
            PcRamPctText.Text = $"{AppController.Current.Engine.LastRamPercent:0}%";
        }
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
                Width = 38,
                Height = 36,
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
            RebuildPaletteCombos();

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
            KelvinValText.Text = $"{tuning.Color.Kelvin}K";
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
            ScreenFpsValText.Text = $"{tuning.Screen.TargetFps} FPS";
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
            SelectComboByTag(MusicColorSourceCombo, tuning.Music.ColorSource.ToString());
            SelectComboByTag(MusicReactiveEffectCombo, tuning.Music.ReactiveEffect.ToString());
            if (!string.IsNullOrWhiteSpace(tuning.Music.PaletteId))
                SelectComboByTag(MusicPaletteCombo, tuning.Music.PaletteId);
            UpdateMusicColorSourcePanels(tuning.Music.ColorSource);
            ApplySwatchVisual(MusicPrimarySwatchBtn, MusicPrimaryHexBox, tuning.Music.PrimaryHex);
            ApplySwatchVisual(MusicSecondarySwatchBtn, MusicSecondaryHexBox, tuning.Music.SecondaryHex);
            ApplySwatchVisual(MusicAccentSwatchBtn, MusicAccentHexBox, tuning.Music.BeatAccentHex);
            MusicBeatSlider.Value = tuning.Music.BeatResponse;
            MusicGainSlider.Value = tuning.Music.Gain;
            MusicGateSlider.Value = tuning.Music.NoiseGate;
            MusicReleaseSlider.Value = tuning.Music.Release;

            // Blend
            BlendWeightSlider.Value = tuning.Blend.ScreenWeight;
            BlendWeightValText.Text = $"{(int)Math.Round(tuning.Blend.ScreenWeight * 100)}%";
            BlendAudioDepthSlider.Value = tuning.Blend.AudioBrightnessDepth;
            BlendAudioValText.Text = $"{(int)Math.Round(tuning.Blend.AudioBrightnessDepth * 100)}%";
            BlendFallbackToggle.IsOn = tuning.Blend.KeepRunningIfOneSourceFails;

            // Effects
            UpdateEffectCardHighlight(tuning.Effects.Effect);
            if (!string.IsNullOrWhiteSpace(tuning.Effects.PaletteId))
            {
                SelectComboByTag(EffectPaletteCombo, tuning.Effects.PaletteId);
            }
            EffectSpeedSlider.Value = tuning.Effects.Speed;
            EffectSmoothSlider.Value = tuning.Effects.Smoothing;
            EffectScaleSlider.Value = tuning.Effects.Scale;
            SelectComboByTag(EffectDirCombo, tuning.Effects.Reverse ? "Reverse" : "Forward");

            // Gradient
            if (!string.IsNullOrWhiteSpace(tuning.Gradient.PaletteId))
                SelectComboByTag(GradientPaletteCombo, tuning.Gradient.PaletteId);
            GradientOffsetSlider.Value = tuning.Gradient.Offset;
            GradientOffsetValText.Text = $"{(int)Math.Round(tuning.Gradient.Offset * 100)}%";
            GradientReverseToggle.IsOn = tuning.Gradient.Reverse;
            GradientWrapToggle.IsOn = tuning.Gradient.SmoothWrap;

            // DualZone
            ApplySwatchVisual(DualZonePrimarySwatchBtn, DualZonePrimaryHexBox, tuning.DualZone.PrimaryHex);
            ApplySwatchVisual(DualZoneSecondarySwatchBtn, DualZoneSecondaryHexBox, tuning.DualZone.SecondaryHex);
            SelectComboByTag(DualZoneLayoutCombo, tuning.DualZone.TopVsSidesLayout ? "TopSides" : "LeftRight");
            DualZoneSplitSlider.Value = tuning.DualZone.SplitPosition;
            DualZoneSplitValText.Text = $"{(int)Math.Round(tuning.DualZone.SplitPosition * 100)}%";
            DualZoneFeatherSlider.Value = tuning.DualZone.Feather;
            DualZoneFeatherValText.Text = $"{(int)Math.Round(tuning.DualZone.Feather * 100)}%";

            // Reading Light
            ReadingKelvinSlider.Value = tuning.ReadingLight.Kelvin;
            ReadingKelvinValText.Text = $"{tuning.ReadingLight.Kelvin}K";
            ReadingFocusSlider.Value = tuning.ReadingLight.CenterFocusBoost;
            ReadingFocusValText.Text = $"{(int)Math.Round(tuning.ReadingLight.CenterFocusBoost * 100)}%";
            ReadingWarmEdgeToggle.IsOn = tuning.ReadingLight.WarmEdgeSoftening;

            // Nightlight
            NightlightBrightSlider.Value = tuning.Nightlight.BrightnessPercent;
            NightlightBrightValText.Text = $"{tuning.Nightlight.BrightnessPercent}%";
            SelectComboByTag(NightlightFadeCombo, tuning.Nightlight.SleepFadeMinutes.ToString());
            NightlightPulseToggle.IsOn = tuning.Nightlight.GentlePulse;

            // BLE Hardware FX
            BleHardwareSpeedSlider.Value = tuning.BleHardware.Speed;
            BleFxSpeedValText.Text = $"{tuning.BleHardware.Speed}%";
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
            CircDayValText.Text = $"{tuning.Circadian.DayKelvin}K";
            CircNightKelvin.Value = tuning.Circadian.NightKelvin;
            CircNightValText.Text = $"{tuning.Circadian.NightKelvin}K";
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

    private void UpdateMusicColorSourcePanels(MusicColorSource source)
    {
        MusicCustomColorsPanel.Visibility = source == MusicColorSource.CustomColors ? Visibility.Visible : Visibility.Collapsed;
        MusicReactiveEffectCombo.Visibility = source == MusicColorSource.BuiltInEffect ? Visibility.Visible : Visibility.Collapsed;
        MusicPaletteCombo.Visibility = source is MusicColorSource.Palette or MusicColorSource.BuiltInEffect ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplySwatchVisual(Button swatchBtn, TextBox hexBox, string hex)
    {
        if (RgbColor.TryParseHex(hex, out var c))
        {
            swatchBtn.Background = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B));
            string norm = c.ToHex();
            if (hexBox.FocusState == FocusState.Unfocused && hexBox.Text != norm)
                hexBox.Text = norm;
        }
    }

    private void UpdateModeHeadersAndVisibility(LightingMode mode, ModeTuningSet tuning)
    {
        ModeBtnColor.IsChecked = mode == LightingMode.Color;
        ModeBtnScreen.IsChecked = mode == LightingMode.Screen;
        ModeBtnMusic.IsChecked = mode == LightingMode.Music;
        ModeBtnBlend.IsChecked = mode == LightingMode.Blend;
        ModeBtnEffects.IsChecked = mode == LightingMode.Effects;

        // Visual cue on More button AND checkmarks inside More flyout!
        MoreItemGradient.IsChecked = mode == LightingMode.Gradient;
        MoreItemDualZone.IsChecked = mode == LightingMode.DualZone;
        MoreItemReading.IsChecked = mode == LightingMode.ReadingLight;
        MoreItemNightlight.IsChecked = mode == LightingMode.Nightlight;
        MoreItemStudio.IsChecked = mode == LightingMode.Studio;
        MoreItemReplay.IsChecked = mode == LightingMode.Replay;
        MoreItemBleFx.IsChecked = mode == LightingMode.BleHardwareEffect;
        MoreItemCircadian.IsChecked = mode == LightingMode.Circadian;
        MoreItemPcLoad.IsChecked = mode == LightingMode.PcLoad;

        bool isMoreMode = mode is LightingMode.Gradient or LightingMode.DualZone or LightingMode.ReadingLight
            or LightingMode.Nightlight or LightingMode.Studio or LightingMode.Replay
            or LightingMode.BleHardwareEffect or LightingMode.Circadian or LightingMode.PcLoad;

        if (isMoreMode)
        {
            MoreBtnLabel.Text = mode switch
            {
                LightingMode.Gradient => "Gradient",
                LightingMode.DualZone => "Dual-Tone",
                LightingMode.ReadingLight => "Reading",
                LightingMode.Nightlight => "Nightlight",
                LightingMode.Studio => "Studio",
                LightingMode.Replay => "Replay",
                LightingMode.BleHardwareEffect => "Hardware FX",
                LightingMode.Circadian => "Circadian",
                LightingMode.PcLoad => "PC Load",
                _ => "More"
            };
            MoreActiveDot.Visibility = Visibility.Visible;
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out object accObj) && accObj is Brush accBrush)
            {
                MoreModeDropDownBtn.Background = accBrush;
                MoreModeDropDownBtn.BorderBrush = accBrush;
            }
            if (Application.Current.Resources.TryGetValue("TextOnAccentFillColorPrimaryBrush", out object fgObj) && fgObj is Brush fgBrush)
            {
                MoreModeDropDownBtn.Foreground = fgBrush;
                MoreActiveDot.Fill = fgBrush;
            }
        }
        else
        {
            MoreBtnLabel.Text = "More";
            MoreActiveDot.Visibility = Visibility.Collapsed;
            MoreModeDropDownBtn.ClearValue(Control.BackgroundProperty);
            MoreModeDropDownBtn.ClearValue(Control.BorderBrushProperty);
            MoreModeDropDownBtn.ClearValue(Control.ForegroundProperty);
        }

        string effectLabel = EffectCards.FirstOrDefault(e => e.Kind == tuning.Effects.Effect)?.Label ?? tuning.Effects.Effect.ToString();

        (string headline, string sub, string inspTitle) = mode switch
        {
            LightingMode.Color => ("Color", "Solid color and calibrated bias lighting", "Color settings"),
            LightingMode.Screen => ("Screen Sync", "Mirrors your display edges in real time", "Screen settings"),
            LightingMode.Music => ("Music Reactive", "Real-time WASAPI FFT audio visualization", "Music settings"),
            LightingMode.Blend => ("Blend", "Screen colors blended with audio brightness & beats", "Blend settings"),
            LightingMode.Effects => (effectLabel, "Animated pattern", "Effect settings"),
            LightingMode.Gradient => ("Static Gradient", "Smooth multi-color palette mapped statically along your strip", "Gradient settings"),
            LightingMode.DualZone => ("Split / Dual-Tone", "Two independent colors with soft edge blending", "Dual-Tone settings"),
            LightingMode.ReadingLight => ("Focus & Reading Light", "Eye-comfort calibrated white bias lighting", "Reading settings"),
            LightingMode.Nightlight => ("Nightlight", "Low-glare warm amber glow with optional sleep fade-out", "Nightlight settings"),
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
        InspGradient.Visibility = mode == LightingMode.Gradient ? Visibility.Visible : Visibility.Collapsed;
        InspDualZone.Visibility = mode == LightingMode.DualZone ? Visibility.Visible : Visibility.Collapsed;
        InspReading.Visibility = mode == LightingMode.ReadingLight ? Visibility.Visible : Visibility.Collapsed;
        InspNightlight.Visibility = mode == LightingMode.Nightlight ? Visibility.Visible : Visibility.Collapsed;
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
                LightingMode.Gradient => InspGradient,
                LightingMode.DualZone => InspDualZone,
                LightingMode.ReadingLight => InspReading,
                LightingMode.Nightlight => InspNightlight,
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
        PreviewCenterDevice.Text = "Efficiency Mode active";
        PreviewCenterSep.Visibility = Visibility.Collapsed;
        PreviewCenterFps.Visibility = Visibility.Collapsed;
        LedRangeCaption.Text = "LED 01 → 65";
    }

    private void RenderPreview(LightDeviceSnapshot snap)
    {
        PreviewDot.Fill = snap.Status == ConnectionStatus.Connected
            ? _previewDotConnectedBrush
            : _previewDotDisconnectedBrush;
        PreviewCenterTitle.Text = snap.Mode.ToString();

        if (snap.Status != ConnectionStatus.Connected)
        {
            PreviewCenterDevice.Text = "No output";
            PreviewCenterSep.Visibility = Visibility.Collapsed;
            PreviewCenterFps.Visibility = Visibility.Collapsed;
        }
        else if (!snap.PowerOn)
        {
            PreviewCenterDevice.Text = "Stopped";
            PreviewCenterSep.Visibility = Visibility.Collapsed;
            PreviewCenterFps.Visibility = Visibility.Collapsed;
        }
        else
        {
            PreviewCenterDevice.Text = snap.Name;
            PreviewCenterSep.Visibility = Visibility.Visible;
            PreviewCenterFps.Visibility = Visibility.Visible;
            PreviewCenterFps.Text = snap.FramesPerSecond > 0.5 ? $"{snap.FramesPerSecond:0} FPS" : "Static";
        }

        int ledCount = Math.Clamp(snap.LedCount, 1, 127);
        LedRangeCaption.Text = snap.Transport == DeviceTransport.RobobloqUsb
            ? $"LED 01 → {ledCount:D2} · {(int)snap.Sides} sides"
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
            var btn = new Button { MinHeight = 38, Padding = new Thickness(12, 8, 14, 8), CornerRadius = new CornerRadius(6) };
            RgbColor.TryParseHex(sc.PreviewHex, out var c);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B)) });
            sp.Children.Add(new TextBlock { Text = sc.Name, FontSize = 12.5 });
            btn.Content = sp;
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

    private void RebuildPaletteCombos()
    {
        var pals = AppController.Current.Settings.Palettes;
        string sig = string.Join("|", pals.Select(p => $"{p.Id}:{p.Name}:{p.ColorsHex.Count}"));
        if (sig == _lastPaletteSignature || EffectPaletteCombo.IsDropDownOpen || MusicPaletteCombo.IsDropDownOpen || GradientPaletteCombo.IsDropDownOpen)
            return;

        _lastPaletteSignature = sig;
        FillPaletteCombo(EffectPaletteCombo, pals);
        FillPaletteCombo(MusicPaletteCombo, pals);
        FillPaletteCombo(GradientPaletteCombo, pals);
    }

    private static void FillPaletteCombo(ComboBox combo, List<ColorPalettePreset> pals)
    {
        string? prevTag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
        combo.Items.Clear();
        foreach (var p in pals)
        {
            combo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
        }
        if (prevTag is not null) SelectComboByTag(combo, prevTag);
        if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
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
        if (mode == LightingMode.Nightlight)
        {
            AppController.Current.Engine.ResetNightlightTimer(dev.Id);
        }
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
            tb.IsChecked = true;
            SetActiveMode(mode);
        }
    }

    private void OnExtraModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItemBase item && item.Tag is string tag && Enum.TryParse<LightingMode>(tag, out var mode))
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
        string? devId = AppController.Current.GetSelectedDevice()?.Id;
        AppController.Current.NavigateToSubPage(typeof(StudioPage), "Studio", devId);
    }

    private void OnEffectCardClick(object sender, RoutedEventArgs e)
    {
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if (sender is Button b && b.Tag is string tag && Enum.TryParse<BuiltInEffectKind>(tag, out var fx))
        {
            tuning.Effects.Effect = fx;
            UpdateEffectCardHighlight(fx);
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private async void OnSaveSceneClick(object sender, RoutedEventArgs e)
    {
        var tuning = GetActiveTuning(out var dev, out var grp);
        if (dev is null || tuning is null) return;

        var mode = grp?.Mode ?? dev.Mode;
        var nameBox = new TextBox
        {
            Header = "Scene name",
            Text = $"{mode} Scene {AppController.Current.Settings.Scenes.Count + 1}"
        };
        var descBox = new TextBox
        {
            Header = "Description (optional)",
            PlaceholderText = "e.g., Warm evening focus"
        };
        var favCheck = new CheckBox
        {
            Content = "Pin to Favorite scenes",
            IsChecked = AppController.Current.Settings.Scenes.Count(s => s.IsFavorite) < ScenePreset.MaxFavoriteScenes
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 320 };
        panel.Children.Add(nameBox);
        panel.Children.Add(descBox);
        panel.Children.Add(favCheck);

        var dlg = new ContentDialog
        {
            Title = "Save Current Scene",
            Content = panel,
            PrimaryButtonText = "Save Scene",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        var copy = Core.Engine.SettingsStore.CloneTuning(tuning);
        string previewHex = ResolvePreviewHex(mode, copy);
        bool pinFav = favCheck.IsChecked == true &&
            AppController.Current.Settings.Scenes.Count(s => s.IsFavorite) < ScenePreset.MaxFavoriteScenes;

        AppController.Current.Settings.Scenes.Add(new ScenePreset
        {
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? $"Scene {AppController.Current.Settings.Scenes.Count + 1}" : nameBox.Text.Trim(),
            Description = descBox.Text.Trim(),
            Mode = mode,
            Brightness = dev.Brightness,
            IsFavorite = pinFav,
            Tuning = copy,
            PreviewHex = previewHex,
            SortOrder = AppController.Current.Settings.Scenes.Count
        });
        AppController.Current.Engine.SaveSettings();
        RebuildFavoritesStrip();
    }

    private static string ResolvePreviewHex(LightingMode mode, ModeTuningSet t) => mode switch
    {
        LightingMode.Music => t.Music.ColorSource == MusicColorSource.CustomColors
            ? t.Music.PrimaryHex
            : (t.Music.PaletteHex.FirstOrDefault() ?? t.Music.PrimaryHex),
        LightingMode.Effects => t.Effects.PaletteHex.FirstOrDefault() ?? "#38BDF8",
        LightingMode.Gradient => t.Gradient.PaletteHex.FirstOrDefault() ?? "#8B5CF6",
        LightingMode.DualZone => t.DualZone.PrimaryHex,
        LightingMode.ReadingLight => RgbColor.FromKelvin(t.ReadingLight.Kelvin).ToHex(),
        LightingMode.Nightlight => t.Nightlight.HexColor,
        LightingMode.Color => t.Color.UseWhiteTemperature ? RgbColor.FromKelvin(t.Color.Kelvin).ToHex() : t.Color.HexColor,
        _ => t.Color.HexColor
    };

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
        if (KelvinValText is not null) KelvinValText.Text = $"{(int)KelvinSlider.Value}K";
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
        if (ScreenFpsValText is not null) ScreenFpsValText.Text = $"{(int)ScreenFpsSlider.Value} FPS";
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

    private void OnMusicColorSourceChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspMusic.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((MusicColorSourceCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<MusicColorSource>(tag, out var src))
        {
            tuning.Music.ColorSource = src;
            UpdateMusicColorSourcePanels(src);
            if (src is MusicColorSource.Palette or MusicColorSource.BuiltInEffect && tuning.Music.PaletteHex.Count == 0)
            {
                var firstPal = AppController.Current.Settings.Palettes.FirstOrDefault();
                if (firstPal is not null)
                {
                    tuning.Music.PaletteId = firstPal.Id;
                    tuning.Music.PaletteHex = new List<string>(firstPal.ColorsHex);
                }
            }
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnMusicReactiveEffectChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspMusic.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((MusicReactiveEffectCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<BuiltInEffectKind>(tag, out var fx))
        {
            tuning.Music.ReactiveEffect = fx;
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnMusicPaletteChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspMusic.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((MusicPaletteCombo.SelectedItem as ComboBoxItem)?.Tag is string id)
        {
            var pal = AppController.Current.Settings.Palettes.FirstOrDefault(p => p.Id == id);
            if (pal is not null && pal.ColorsHex.Count > 0)
            {
                tuning.Music.PaletteId = id;
                tuning.Music.PaletteHex = new List<string>(pal.ColorsHex);
                AppController.Current.Engine.NotifySettingsMutated();
            }
        }
    }

    private void OnPickMusicColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string slot) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;

        string currentHex = slot switch
        {
            "Secondary" => tuning.Music.SecondaryHex,
            "Accent" => tuning.Music.BeatAccentHex,
            _ => tuning.Music.PrimaryHex
        };

        ShowCompactColorPickerFlyout(btn, currentHex, newHex =>
        {
            if (slot == "Secondary")
            {
                tuning.Music.SecondaryHex = newHex;
                ApplySwatchVisual(MusicSecondarySwatchBtn, MusicSecondaryHexBox, newHex);
            }
            else if (slot == "Accent")
            {
                tuning.Music.BeatAccentHex = newHex;
                ApplySwatchVisual(MusicAccentSwatchBtn, MusicAccentHexBox, newHex);
            }
            else
            {
                tuning.Music.PrimaryHex = newHex;
                ApplySwatchVisual(MusicPrimarySwatchBtn, MusicPrimaryHexBox, newHex);
            }
            AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
        });
    }

    private void OnMusicHexLostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || sender is not TextBox tb || tb.Tag is not string slot) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;

        if (!RgbColor.TryParseHex(tb.Text, out var rgb)) return;
        string norm = rgb.ToHex();
        if (slot == "Secondary")
        {
            tuning.Music.SecondaryHex = norm;
            ApplySwatchVisual(MusicSecondarySwatchBtn, MusicSecondaryHexBox, norm);
        }
        else if (slot == "Accent")
        {
            tuning.Music.BeatAccentHex = norm;
            ApplySwatchVisual(MusicAccentSwatchBtn, MusicAccentHexBox, norm);
        }
        else
        {
            tuning.Music.PrimaryHex = norm;
            ApplySwatchVisual(MusicPrimarySwatchBtn, MusicPrimaryHexBox, norm);
        }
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
        if (BlendAudioValText is not null) BlendAudioValText.Text = $"{(int)Math.Round(BlendAudioDepthSlider.Value * 100)}%";
        if (BlendWeightValText is not null) BlendWeightValText.Text = $"{(int)Math.Round(BlendWeightSlider.Value * 100)}%";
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

    private void OnGradientPaletteChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspGradient.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        if ((GradientPaletteCombo.SelectedItem as ComboBoxItem)?.Tag is string id)
        {
            var pal = AppController.Current.Settings.Palettes.FirstOrDefault(p => p.Id == id);
            if (pal is not null && pal.ColorsHex.Count > 0)
            {
                tuning.Gradient.PaletteId = id;
                tuning.Gradient.PaletteHex = new List<string>(pal.ColorsHex);
                AppController.Current.Engine.NotifySettingsMutated();
            }
        }
    }

    private void OnGradientChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (GradientOffsetValText is not null) GradientOffsetValText.Text = $"{(int)Math.Round(GradientOffsetSlider.Value * 100)}%";
        if (_suppressEvents || InspGradient.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Gradient.Offset = GradientOffsetSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnGradientToggled(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspGradient.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Gradient.Reverse = GradientReverseToggle.IsOn;
        tuning.Gradient.SmoothWrap = GradientWrapToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnPickDualZoneColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string slot) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;

        string currentHex = slot == "Secondary" ? tuning.DualZone.SecondaryHex : tuning.DualZone.PrimaryHex;
        ShowCompactColorPickerFlyout(btn, currentHex, newHex =>
        {
            if (slot == "Secondary")
            {
                tuning.DualZone.SecondaryHex = newHex;
                ApplySwatchVisual(DualZoneSecondarySwatchBtn, DualZoneSecondaryHexBox, newHex);
            }
            else
            {
                tuning.DualZone.PrimaryHex = newHex;
                ApplySwatchVisual(DualZonePrimarySwatchBtn, DualZonePrimaryHexBox, newHex);
            }
            AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
        });
    }

    private void OnDualZoneHexLostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || sender is not TextBox tb || tb.Tag is not string slot) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null || !RgbColor.TryParseHex(tb.Text, out var rgb)) return;

        string norm = rgb.ToHex();
        if (slot == "Secondary")
        {
            tuning.DualZone.SecondaryHex = norm;
            ApplySwatchVisual(DualZoneSecondarySwatchBtn, DualZoneSecondaryHexBox, norm);
        }
        else
        {
            tuning.DualZone.PrimaryHex = norm;
            ApplySwatchVisual(DualZonePrimarySwatchBtn, DualZonePrimaryHexBox, norm);
        }
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnDualZoneLayoutChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspDualZone.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.DualZone.TopVsSidesLayout = (DualZoneLayoutCombo.SelectedItem as ComboBoxItem)?.Tag as string == "TopSides";
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnDualZoneSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (DualZoneSplitValText is not null) DualZoneSplitValText.Text = $"{(int)Math.Round(DualZoneSplitSlider.Value * 100)}%";
        if (DualZoneFeatherValText is not null) DualZoneFeatherValText.Text = $"{(int)Math.Round(DualZoneFeatherSlider.Value * 100)}%";
        if (_suppressEvents || InspDualZone.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.DualZone.SplitPosition = DualZoneSplitSlider.Value;
        tuning.DualZone.Feather = DualZoneFeatherSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnReadingPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string kStr && int.TryParse(kStr, out int k))
        {
            ReadingKelvinSlider.Value = k;
        }
    }

    private void OnReadingSliderChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (ReadingKelvinValText is not null) ReadingKelvinValText.Text = $"{(int)ReadingKelvinSlider.Value}K";
        if (ReadingFocusValText is not null) ReadingFocusValText.Text = $"{(int)Math.Round(ReadingFocusSlider.Value * 100)}%";
        if (_suppressEvents || InspReading.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.ReadingLight.Kelvin = (int)ReadingKelvinSlider.Value;
        tuning.ReadingLight.CenterFocusBoost = ReadingFocusSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnReadingToggled(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspReading.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.ReadingLight.WarmEdgeSoftening = ReadingWarmEdgeToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnNightlightPresetClick(object sender, RoutedEventArgs e)
    {
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null || sender is not Button b || b.Tag is not string hex) return;
        tuning.Nightlight.HexColor = hex;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnNightlightChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (NightlightBrightValText is not null) NightlightBrightValText.Text = $"{(int)NightlightBrightSlider.Value}%";
        if (_suppressEvents || InspNightlight.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Nightlight.BrightnessPercent = (int)NightlightBrightSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated(debounceSave: true);
    }

    private void OnNightlightFadeChanged(object s, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || InspNightlight.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out var dev, out _);
        if (tuning is null) return;
        if ((NightlightFadeCombo.SelectedItem as ComboBoxItem)?.Tag is string mStr && int.TryParse(mStr, out int mins))
        {
            tuning.Nightlight.SleepFadeMinutes = mins;
            AppController.Current.Engine.ResetNightlightTimer(dev?.Id);
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnNightlightToggled(object s, RoutedEventArgs e)
    {
        if (_suppressEvents || InspNightlight.Visibility != Visibility.Visible) return;
        var tuning = GetActiveTuning(out _, out _);
        if (tuning is null) return;
        tuning.Nightlight.GentlePulse = NightlightPulseToggle.IsOn;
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
        if (BleFxSpeedValText is not null) BleFxSpeedValText.Text = $"{(int)BleHardwareSpeedSlider.Value}%";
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
            RecordLiveRow.Visibility = Visibility.Visible;
            RecordStatusText.Visibility = Visibility.Collapsed;
            RecordElapsedText.Text = "0.0s";
        }
        else
        {
            var path = engine.StopAndSaveSequenceRecording();
            RecordSeqButton.Content = "Start 60s recording";
            RecordLiveRow.Visibility = Visibility.Collapsed;
            RecordStatusText.Visibility = Visibility.Visible;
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
        if (CircDayValText is not null) CircDayValText.Text = $"{(int)CircDayKelvin.Value}K";
        if (CircNightValText is not null) CircNightValText.Text = $"{(int)CircNightKelvin.Value}K";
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

    private static void ShowCompactColorPickerFlyout(FrameworkElement anchor, string initialHex, Action<string> onColorPicked)
    {
        var picker = new ColorPicker
        {
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true
        };
        if (RgbColor.TryParseHex(initialHex, out var c))
        {
            picker.Color = Color.FromArgb(255, c.R, c.G, c.B);
        }

        bool ready = false;
        picker.Loaded += (_, _) => ready = true;
        picker.ColorChanged += (_, args) =>
        {
            if (!ready) return;
            var rgb = new RgbColor(args.NewColor.R, args.NewColor.G, args.NewColor.B);
            onColorPicked(rgb.ToHex());
        };

        var flyout = new Flyout { Content = picker, Placement = FlyoutPlacementMode.Bottom };
        flyout.ShowAt(anchor);
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag?.ToString() == tag) { combo.SelectedItem = item; return; }
        }
    }
}
