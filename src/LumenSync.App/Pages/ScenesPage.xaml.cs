using System.Text.Json;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.Capture;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumenSync.App.Pages;

public sealed partial class ScenesPage : Page
{
    private const string AllDevicesTag = "__ALL__";
    private string _selectedTargetId = AllDevicesTag;
    private bool _suppressTarget = true;
    private bool _isCompact;

    private static readonly LightingMode[] EditableSceneModes =
    {
        LightingMode.Color,
        LightingMode.Effects,
        LightingMode.Gradient,
        LightingMode.DualZone,
        LightingMode.Music,
        LightingMode.Screen,
        LightingMode.Blend,
        LightingMode.ReadingLight,
        LightingMode.Nightlight,
        LightingMode.Circadian,
        LightingMode.PcLoad,
        LightingMode.Studio
    };

    public ScenesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            PopulateTargetDevices();
            ApplyResponsiveLayout();
            RebuildLists();
        };
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
            RebuildLists();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isCompact)
        {
            HeaderActionCol.Width = new GridLength(0);
            Grid.SetRow(HeaderActionsPanel, 1);
            Grid.SetColumn(HeaderActionsPanel, 0);
            HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;

            ToolbarExtraCol.Width = new GridLength(0);
            Grid.SetRow(ToolbarButtonsPanel, 1);
            Grid.SetColumn(ToolbarButtonsPanel, 0);
            Grid.SetColumnSpan(ToolbarButtonsPanel, 2);
            ToolbarButtonsPanel.HorizontalAlignment = HorizontalAlignment.Left;

            PalettesActionCol.Width = new GridLength(0);
            Grid.SetRow(ImageExtractPanel, 1);
            Grid.SetColumn(ImageExtractPanel, 0);
            ImageExtractPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            ImagePathBox.MinWidth = 0;
        }
        else
        {
            HeaderActionCol.Width = GridLength.Auto;
            Grid.SetRow(HeaderActionsPanel, 0);
            Grid.SetColumn(HeaderActionsPanel, 1);
            HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;

            ToolbarExtraCol.Width = GridLength.Auto;
            Grid.SetRow(ToolbarButtonsPanel, 0);
            Grid.SetColumn(ToolbarButtonsPanel, 2);
            Grid.SetColumnSpan(ToolbarButtonsPanel, 1);
            ToolbarButtonsPanel.HorizontalAlignment = HorizontalAlignment.Right;

            PalettesActionCol.Width = GridLength.Auto;
            Grid.SetRow(ImageExtractPanel, 0);
            Grid.SetColumn(ImageExtractPanel, 1);
            ImageExtractPanel.HorizontalAlignment = HorizontalAlignment.Right;
            ImagePathBox.MinWidth = 175;
        }
    }

    private void PopulateTargetDevices()
    {
        _suppressTarget = true;
        TargetDeviceCombo.Items.Clear();
        TargetDeviceCombo.Items.Add(new ComboBoxItem { Content = "Apply to: All Lights", Tag = AllDevicesTag });
        int selIdx = 0;
        var devs = AppController.Current.Settings.Devices;
        for (int i = 0; i < devs.Count; i++)
        {
            var d = devs[i];
            TargetDeviceCombo.Items.Add(new ComboBoxItem { Content = $"Apply to: {d.Name}", Tag = d.Id });
            if (d.Id == _selectedTargetId) selIdx = i + 1;
        }
        TargetDeviceCombo.SelectedIndex = selIdx;
        _suppressTarget = false;
    }

    private void OnTargetDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTarget) return;
        if ((TargetDeviceCombo.SelectedItem as ComboBoxItem)?.Tag is string id)
            _selectedTargetId = id;
    }

    private IEnumerable<LightDeviceConfig> GetTargetDevices()
        => _selectedTargetId == AllDevicesTag
            ? AppController.Current.Settings.Devices
            : AppController.Current.Settings.Devices.Where(d => d.Id == _selectedTargetId);

    private void RebuildLists()
    {
        SettingsStore.EnforceMaxFavorites(AppController.Current.Settings);
        int favCount = AppController.Current.Settings.Scenes.Count(s => s.IsFavorite);
        FavoritesCountNum.Text = favCount.ToString();

        string query = SearchBox.Text?.Trim() ?? "";
        bool favOnly = FavoritesFilter.IsChecked == true;
        var scenes = AppController.Current.Settings.Scenes
            .Where(s => (!favOnly || s.IsFavorite) && (string.IsNullOrEmpty(query)
                || s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.Mode.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.SortOrder)
            .ToList();

        ScenesListPanel.Children.Clear();
        for (int i = 0; i < scenes.Count; i++)
        {
            var sc = scenes[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };

            RgbColor.TryParseHex(sc.PreviewHex, out var swCol);
            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(255, swCol.R, swCol.G, swCol.B)),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = sc.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{sc.Mode} · {sc.Brightness}% {(string.IsNullOrWhiteSpace(sc.Description) ? "" : $"· {sc.Description}")}",
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"],
                TextWrapping = TextWrapping.Wrap
            });

            var hotkeyBox = new TextBox { PlaceholderText = "Ctrl+Shift+1", Text = sc.GlobalHotkey ?? "", VerticalAlignment = VerticalAlignment.Center };
            hotkeyBox.LostFocus += (_, _) =>
            {
                sc.GlobalHotkey = string.IsNullOrWhiteSpace(hotkeyBox.Text) ? null : hotkeyBox.Text.Trim();
                AppController.Current.Engine.SaveSettings();
                AppController.Current.SyncHotkeys();
            };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            var applyBtn = new Button { Content = "Apply", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            applyBtn.Click += (_, _) =>
            {
                string? target = _selectedTargetId == AllDevicesTag ? null : _selectedTargetId;
                _ = AppController.Current.Engine.ApplySceneAsync(sc.Id, target);
            };

            var favBtn = new ToggleButton { Content = sc.IsFavorite ? "★" : "☆", IsChecked = sc.IsFavorite };
            ToolTipService.SetToolTip(favBtn, sc.IsFavorite
                ? "Unpin from favorites"
                : $"Pin as favorite (max {ScenePreset.MaxFavoriteScenes})");
            favBtn.Click += (_, _) =>
            {
                bool wantFav = favBtn.IsChecked == true;
                if (wantFav)
                {
                    int currentFavs = AppController.Current.Settings.Scenes.Count(s => s.IsFavorite && s.Id != sc.Id);
                    if (currentFavs >= ScenePreset.MaxFavoriteScenes)
                    {
                        favBtn.IsChecked = false;
                        ShowStatus($"You can pin up to {ScenePreset.MaxFavoriteScenes} favorite scenes. Unfavorite one before adding another.", InfoBarSeverity.Warning);
                        return;
                    }
                }
                sc.IsFavorite = wantFav;
                AppController.Current.Engine.SaveSettings();
                AppController.Current.Engine.NotifySettingsMutated();
                RebuildLists();
            };

            var editBtn = new Button { Content = "Edit" };
            editBtn.Click += async (_, _) => await OpenSceneEditorDialogAsync(sc, isNew: false);

            var upBtn = new Button { Content = "↑", IsEnabled = i > 0 };
            upBtn.Click += (_, _) => { SwapOrder(sc, -1); RebuildLists(); };

            var dupBtn = new Button { Content = "Copy" };
            dupBtn.Click += (_, _) =>
            {
                var copy = SettingsStore.CloneScene(sc);
                copy.Id = Guid.NewGuid().ToString("N")[..8];
                copy.Name = $"{sc.Name} Copy";
                copy.IsBuiltIn = false;
                copy.IsFavorite = false;
                copy.GlobalHotkey = null;
                copy.SortOrder = AppController.Current.Settings.Scenes.Count;
                AppController.Current.Settings.Scenes.Add(copy);
                AppController.Current.Engine.SaveSettings();
                RebuildLists();
            };

            var delBtn = new Button { Content = "Delete", IsEnabled = !sc.IsBuiltIn };
            delBtn.Click += (_, _) =>
            {
                AppController.Current.Settings.Scenes.Remove(sc);
                AppController.Current.Engine.SaveSettings();
                AppController.Current.SyncHotkeys();
                RebuildLists();
            };

            actions.Children.Add(applyBtn);
            actions.Children.Add(favBtn);
            actions.Children.Add(editBtn);
            actions.Children.Add(upBtn);
            actions.Children.Add(dupBtn);
            actions.Children.Add(delBtn);

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                Grid.SetRow(swatch, 0); Grid.SetColumn(swatch, 0);
                Grid.SetRow(info, 0); Grid.SetColumn(info, 1);

                var bottomRow = new Grid { ColumnSpacing = 8 };
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(hotkeyBox, 0);
                Grid.SetColumn(actions, 1);
                bottomRow.Children.Add(hotkeyBox);
                bottomRow.Children.Add(actions);

                Grid.SetRow(bottomRow, 1);
                Grid.SetColumn(bottomRow, 0);
                Grid.SetColumnSpan(bottomRow, 2);

                grid.Children.Add(swatch);
                grid.Children.Add(info);
                grid.Children.Add(bottomRow);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(swatch, 0);
                Grid.SetColumn(info, 1);
                Grid.SetColumn(hotkeyBox, 2);
                Grid.SetColumn(actions, 3);

                grid.Children.Add(swatch);
                grid.Children.Add(info);
                grid.Children.Add(hotkeyBox);
                grid.Children.Add(actions);
            }

            card.Child = grid;
            ScenesListPanel.Children.Add(card);
        }

        // Palettes
        PalettesPanel.Children.Clear();
        foreach (var pal in AppController.Current.Settings.Palettes)
        {
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var row = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            nameStack.Children.Add(new TextBlock
            {
                Text = pal.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $"{pal.Source} · {pal.ColorsHex.Count} colors",
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
            });

            var swatchesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            foreach (var hex in pal.ColorsHex.Take(8))
            {
                if (RgbColor.TryParseHex(hex, out var c))
                {
                    var chip = new Button
                    {
                        Width = 26,
                        Height = 22,
                        Padding = new Thickness(0),
                        Background = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B)),
                        CornerRadius = new CornerRadius(4)
                    };
                    ToolTipService.SetToolTip(chip, $"Apply {hex}");
                    chip.Click += (_, _) =>
                    {
                        foreach (var d in GetTargetDevices())
                        {
                            d.Mode = LightingMode.Color;
                            d.PowerOn = true;
                            d.Tuning.Color.UseWhiteTemperature = false;
                            d.Tuning.Color.HexColor = hex;
                        }
                        AppController.Current.Engine.NotifySettingsMutated();
                    };
                    swatchesPanel.Children.Add(chip);
                }
            }

            var palActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            var applyFxBtn = new Button { Content = "Effects" };
            ToolTipService.SetToolTip(applyFxBtn, "Use this palette in Effects mode");
            applyFxBtn.Click += (_, _) =>
            {
                foreach (var d in GetTargetDevices())
                {
                    d.Tuning.Effects.PaletteId = pal.Id;
                    d.Tuning.Effects.PaletteHex = new List<string>(pal.ColorsHex);
                    d.Mode = LightingMode.Effects;
                    d.PowerOn = true;
                }
                AppController.Current.Engine.NotifySettingsMutated();
            };

            var applyMusicBtn = new Button { Content = "Music" };
            ToolTipService.SetToolTip(applyMusicBtn, "Use this palette in Music mode");
            applyMusicBtn.Click += (_, _) =>
            {
                foreach (var d in GetTargetDevices())
                {
                    d.Tuning.Music.ColorSource = MusicColorSource.Palette;
                    d.Tuning.Music.PaletteId = pal.Id;
                    d.Tuning.Music.PaletteHex = new List<string>(pal.ColorsHex);
                    d.Mode = LightingMode.Music;
                    d.PowerOn = true;
                }
                AppController.Current.Engine.NotifySettingsMutated();
            };

            var editPalBtn = new Button { Content = "Edit" };
            editPalBtn.Click += async (_, _) => await OpenPaletteEditorDialogAsync(pal, isNew: false);

            var delPalBtn = new Button
            {
                Content = "Delete",
                IsEnabled = !string.Equals(pal.Source, "BuiltIn", StringComparison.OrdinalIgnoreCase)
            };
            delPalBtn.Click += (_, _) =>
            {
                AppController.Current.Settings.Palettes.Remove(pal);
                AppController.Current.Engine.SaveSettings();
                AppController.Current.Engine.NotifySettingsMutated();
                RebuildLists();
            };

            palActions.Children.Add(applyFxBtn);
            palActions.Children.Add(applyMusicBtn);
            palActions.Children.Add(editPalBtn);
            palActions.Children.Add(delPalBtn);

            if (_isCompact)
            {
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(nameStack, 0); Grid.SetColumn(nameStack, 0);
                Grid.SetRow(palActions, 0); Grid.SetColumn(palActions, 1);
                Grid.SetRow(swatchesPanel, 1); Grid.SetColumn(swatchesPanel, 0); Grid.SetColumnSpan(swatchesPanel, 2);

                row.Children.Add(nameStack);
                row.Children.Add(palActions);
                row.Children.Add(swatchesPanel);
            }
            else
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(nameStack, 0);
                Grid.SetColumn(swatchesPanel, 1);
                Grid.SetColumn(palActions, 2);

                row.Children.Add(nameStack);
                row.Children.Add(swatchesPanel);
                row.Children.Add(palActions);
            }

            card.Child = row;
            PalettesPanel.Children.Add(card);
        }
    }

    private async void OnCreateCustomSceneClick(object sender, RoutedEventArgs e)
    {
        var draft = new ScenePreset
        {
            Name = $"Custom Scene {AppController.Current.Settings.Scenes.Count + 1}",
            Description = "",
            Mode = LightingMode.Color,
            Brightness = 80,
            PreviewHex = "#38BDF8",
            IsBuiltIn = false,
            SortOrder = AppController.Current.Settings.Scenes.Count,
            Tuning = new ModeTuningSet
            {
                Color = new ColorModeSettings { HexColor = "#38BDF8" }
            }
        };
        await OpenSceneEditorDialogAsync(draft, isNew: true);
    }

    private async void OnSaveCurrentClick(object sender, RoutedEventArgs e)
    {
        var dev = _selectedTargetId == AllDevicesTag
            ? AppController.Current.GetSelectedDevice()
            : AppController.Current.Engine.FindDeviceConfig(_selectedTargetId) ?? AppController.Current.GetSelectedDevice();

        var tuning = dev is not null ? SettingsStore.CloneTuning(dev.Tuning) : new ModeTuningSet();
        var mode = dev?.Mode ?? LightingMode.Color;
        var draft = new ScenePreset
        {
            Name = $"Custom {mode} Scene",
            Mode = mode,
            Brightness = dev?.Brightness ?? 80,
            Tuning = tuning,
            PreviewHex = tuning.Color.HexColor,
            IsBuiltIn = false,
            SortOrder = AppController.Current.Settings.Scenes.Count
        };
        await OpenSceneEditorDialogAsync(draft, isNew: true);
    }

    private async Task OpenSceneEditorDialogAsync(ScenePreset target, bool isNew)
    {
        var working = SettingsStore.CloneScene(target);
        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };

        var nameBox = new TextBox { Header = "Scene name", Text = working.Name, PlaceholderText = "e.g., Sunset Chill" };
        var descBox = new TextBox { Header = "Description (optional)", Text = working.Description, PlaceholderText = "Short description" };

        var modeCombo = new ComboBox { Header = "Lighting mode", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var m in EditableSceneModes)
            modeCombo.Items.Add(new ComboBoxItem { Content = m.ToString(), Tag = m });
        SelectComboByTag(modeCombo, working.Mode);

        // Brightness slider with fixed-width tabular readout
        var brightRow = new StackPanel { Spacing = 2 };
        var brightHeader = new Grid();
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var brightPct = new TextBlock
        {
            Text = $"{working.Brightness}%",
            Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(brightPct, 1);
        brightHeader.Children.Add(new TextBlock { Text = "Brightness", FontSize = 12.5 });
        brightHeader.Children.Add(brightPct);
        var brightSlider = new Slider { Minimum = 0, Maximum = 100, Value = working.Brightness };
        brightSlider.ValueChanged += (_, args) => brightPct.Text = $"{(int)args.NewValue}%";
        brightRow.Children.Add(brightHeader);
        brightRow.Children.Add(brightSlider);

        // Primary / Preview Color picker row
        var colorGrid = new Grid { ColumnSpacing = 8 };
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        RgbColor.TryParseHex(working.PreviewHex, out var initCol);
        var swatchBrush = new SolidColorBrush(Color.FromArgb(255, initCol.R, initCol.G, initCol.B));
        var hexBox = new TextBox { Header = "Primary / preview color (#RRGGBB)", Text = initCol.ToHex(), MaxLength = 9 };
        var swatchBtn = new Button
        {
            Width = 36,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = swatchBrush,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        ToolTipService.SetToolTip(swatchBtn, "Pick color");
        swatchBtn.Click += (_, _) =>
        {
            var cp = new ColorPicker
            {
                ColorSpectrumShape = ColorSpectrumShape.Ring,
                IsAlphaEnabled = false,
                IsColorChannelTextInputVisible = false,
                IsHexInputVisible = true,
                Color = swatchBrush.Color
            };
            bool cpReady = false;
            cp.Loaded += (_, _) => cpReady = true;
            cp.ColorChanged += (_, a) =>
            {
                if (!cpReady) return;
                swatchBrush.Color = Color.FromArgb(255, a.NewColor.R, a.NewColor.G, a.NewColor.B);
                hexBox.Text = new RgbColor(a.NewColor.R, a.NewColor.G, a.NewColor.B).ToHex();
            };
            new Flyout { Content = cp, Placement = FlyoutPlacementMode.Bottom }.ShowAt(swatchBtn);
        };
        hexBox.TextChanged += (_, _) =>
        {
            if (RgbColor.TryParseHex(hexBox.Text, out var parsed))
                swatchBrush.Color = Color.FromArgb(255, parsed.R, parsed.G, parsed.B);
        };
        Grid.SetColumn(swatchBtn, 0);
        Grid.SetColumn(hexBox, 1);
        colorGrid.Children.Add(swatchBtn);
        colorGrid.Children.Add(hexBox);

        // Effect picker (for Effects / Music modes)
        var effectCombo = new ComboBox { Header = "Built-in effect", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var fx in Enum.GetValues<BuiltInEffectKind>())
            effectCombo.Items.Add(new ComboBoxItem { Content = fx.ToString(), Tag = fx });
        SelectComboByTag(effectCombo, working.Tuning.Effects.Effect);

        // Palette picker (for Effects / Gradient / Music modes)
        var paletteCombo = new ComboBox { Header = "Color palette", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in AppController.Current.Settings.Palettes)
            paletteCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
        if (!string.IsNullOrWhiteSpace(working.Tuning.Effects.PaletteId))
            SelectComboByTag(paletteCombo, working.Tuning.Effects.PaletteId);
        else if (paletteCombo.Items.Count > 0)
            paletteCombo.SelectedIndex = 0;

        void UpdateConditionalPickers()
        {
            var selMode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag is LightingMode lm ? lm : LightingMode.Color;
            effectCombo.Visibility = selMode is LightingMode.Effects or LightingMode.Music ? Visibility.Visible : Visibility.Collapsed;
            paletteCombo.Visibility = selMode is LightingMode.Effects or LightingMode.Gradient or LightingMode.Music ? Visibility.Visible : Visibility.Collapsed;
        }
        modeCombo.SelectionChanged += (_, _) => UpdateConditionalPickers();
        UpdateConditionalPickers();

        var hotkeyBox = new TextBox { Header = "Global hotkey (optional)", Text = working.GlobalHotkey ?? "", PlaceholderText = "e.g. Ctrl+Alt+1" };
        var favCheck = new CheckBox { Content = "Pin to favorites (max 6)", IsChecked = working.IsFavorite };

        panel.Children.Add(nameBox);
        panel.Children.Add(descBox);
        panel.Children.Add(modeCombo);
        panel.Children.Add(brightRow);
        panel.Children.Add(colorGrid);
        panel.Children.Add(effectCombo);
        panel.Children.Add(paletteCombo);
        panel.Children.Add(hotkeyBox);
        panel.Children.Add(favCheck);

        var dlg = new ContentDialog
        {
            Title = isNew ? "Create Custom Scene" : $"Edit Scene — {target.Name}",
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            PrimaryButtonText = isNew ? "Create Scene" : "Save Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        var chosenMode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag is LightingMode mChosen ? mChosen : LightingMode.Color;
        string chosenHex = RgbColor.TryParseHex(hexBox.Text, out var finalRgb) ? finalRgb.ToHex() : "#38BDF8";

        working.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? "Custom Scene" : nameBox.Text.Trim();
        working.Description = descBox.Text.Trim();
        working.Mode = chosenMode;
        working.Brightness = (int)Math.Round(brightSlider.Value);
        working.PreviewHex = chosenHex;
        working.GlobalHotkey = string.IsNullOrWhiteSpace(hotkeyBox.Text) ? null : hotkeyBox.Text.Trim();
        working.UpdatedAt = DateTimeOffset.UtcNow;

        bool wantFav = favCheck.IsChecked == true;
        if (wantFav && !target.IsFavorite && AppController.Current.Settings.Scenes.Count(s => s.IsFavorite) >= ScenePreset.MaxFavoriteScenes)
        {
            wantFav = false;
            ShowStatus($"Scene saved, but max {ScenePreset.MaxFavoriteScenes} favorites already pinned.", InfoBarSeverity.Warning);
        }
        working.IsFavorite = wantFav;

        working.Tuning.Color.HexColor = chosenHex;
        working.Tuning.Color.UseWhiteTemperature = false;
        working.Tuning.DualZone.PrimaryHex = chosenHex;
        working.Tuning.Nightlight.HexColor = chosenHex;

        if ((effectCombo.SelectedItem as ComboBoxItem)?.Tag is BuiltInEffectKind fxChosen)
        {
            working.Tuning.Effects.Effect = fxChosen;
            working.Tuning.Music.ReactiveEffect = fxChosen;
        }
        if ((paletteCombo.SelectedItem as ComboBoxItem)?.Tag is string palId)
        {
            var pal = AppController.Current.Settings.Palettes.FirstOrDefault(p => p.Id == palId);
            if (pal is not null && pal.ColorsHex.Count > 0)
            {
                working.Tuning.Effects.PaletteId = pal.Id;
                working.Tuning.Effects.PaletteHex = new List<string>(pal.ColorsHex);
                working.Tuning.Gradient.PaletteId = pal.Id;
                working.Tuning.Gradient.PaletteHex = new List<string>(pal.ColorsHex);
                working.Tuning.Music.PaletteId = pal.Id;
                working.Tuning.Music.PaletteHex = new List<string>(pal.ColorsHex);
                if (chosenMode is LightingMode.Effects or LightingMode.Gradient)
                {
                    working.PreviewHex = pal.ColorsHex[0];
                }
            }
        }

        if (isNew)
        {
            working.Id = Guid.NewGuid().ToString("N")[..8];
            working.IsBuiltIn = false;
            working.SortOrder = AppController.Current.Settings.Scenes.Count;
            AppController.Current.Settings.Scenes.Add(working);
            ShowStatus($"Created custom scene '{working.Name}'.", InfoBarSeverity.Success);
        }
        else
        {
            target.Name = working.Name;
            target.Description = working.Description;
            target.Mode = working.Mode;
            target.Brightness = working.Brightness;
            target.PreviewHex = working.PreviewHex;
            target.GlobalHotkey = working.GlobalHotkey;
            target.IsFavorite = working.IsFavorite;
            target.Tuning = working.Tuning;
            target.UpdatedAt = working.UpdatedAt;
            ShowStatus($"Updated scene '{target.Name}'.", InfoBarSeverity.Success);
        }

        AppController.Current.Engine.SaveSettings();
        AppController.Current.SyncHotkeys();
        AppController.Current.Engine.NotifySettingsMutated();
        RebuildLists();
    }

    private async void OnCreateCustomPaletteClick(object sender, RoutedEventArgs e)
    {
        var draft = new ColorPalettePreset
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = $"Custom Palette {AppController.Current.Settings.Palettes.Count + 1}",
            Source = "Custom",
            ColorsHex = new List<string> { "#0EA5E9", "#8B5CF6", "#EC4899" }
        };
        await OpenPaletteEditorDialogAsync(draft, isNew: true);
    }

    private async Task OpenPaletteEditorDialogAsync(ColorPalettePreset target, bool isNew)
    {
        var colors = new List<string>(target.ColorsHex);
        if (colors.Count == 0) colors.Add("#38BDF8");

        var root = new StackPanel { Spacing = 12, MinWidth = 360 };
        var nameBox = new TextBox { Header = "Palette name", Text = target.Name, PlaceholderText = "e.g., Cyberpunk Dusk" };

        // Live gradient preview bar
        var previewBar = new Border
        {
            Height = 16,
            CornerRadius = new CornerRadius(6),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1)
        };

        var swatchesHeader = new Grid();
        swatchesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        swatchesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        swatchesHeader.Children.Add(new TextBlock { Text = "Palette colors (click a swatch to remove)", Style = (Style)Application.Current.Resources["MutedCaptionStyle"], VerticalAlignment = VerticalAlignment.Center });
        var countStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var countNum = new TextBlock { Text = colors.Count.ToString(), Width = 14, Style = (Style)Application.Current.Resources["MutedTabularNumberStyle"] };
        countStack.Children.Add(countNum);
        countStack.Children.Add(new TextBlock { Text = "/ 8", Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });
        Grid.SetColumn(countStack, 1);
        swatchesHeader.Children.Add(countStack);

        var swatchStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var hexInput = new TextBox { PlaceholderText = "#RRGGBB", Text = "#22D3EE", MaxLength = 9 };
        var picker = new ColorPicker
        {
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = false,
            Color = Color.FromArgb(255, 34, 211, 238)
        };
        bool suppressPicker = false;
        picker.ColorChanged += (_, a) =>
        {
            if (suppressPicker) return;
            suppressPicker = true;
            hexInput.Text = new RgbColor(a.NewColor.R, a.NewColor.G, a.NewColor.B).ToHex();
            suppressPicker = false;
        };
        hexInput.TextChanged += (_, _) =>
        {
            if (suppressPicker) return;
            if (RgbColor.TryParseHex(hexInput.Text, out var rgb))
            {
                suppressPicker = true;
                picker.Color = Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
                suppressPicker = false;
            }
        };

        var addColorBtn = new Button { Content = "Add Color", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };

        void RefreshPalettePreview()
        {
            countNum.Text = colors.Count.ToString();
            addColorBtn.IsEnabled = colors.Count < 8;

            var grad = new LinearGradientBrush
            {
                StartPoint = new global::Windows.Foundation.Point(0, 0.5),
                EndPoint = new global::Windows.Foundation.Point(1, 0.5)
            };
            for (int i = 0; i < colors.Count; i++)
            {
                if (RgbColor.TryParseHex(colors[i], out var c))
                {
                    double off = colors.Count == 1 ? 0 : (double)i / (colors.Count - 1);
                    grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, c.R, c.G, c.B), Offset = off });
                }
            }
            previewBar.Background = grad;

            swatchStrip.Children.Clear();
            for (int i = 0; i < colors.Count; i++)
            {
                int idx = i;
                if (!RgbColor.TryParseHex(colors[i], out var c)) continue;
                var btn = new Button
                {
                    Width = 34,
                    Height = 28,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B))
                };
                ToolTipService.SetToolTip(btn, colors.Count > 1 ? $"{colors[i]} — click to remove" : $"{colors[i]} (at least 1 color required)");
                btn.Click += (_, _) =>
                {
                    if (colors.Count <= 1) return;
                    colors.RemoveAt(idx);
                    RefreshPalettePreview();
                };
                swatchStrip.Children.Add(btn);
            }
        }

        addColorBtn.Click += (_, _) =>
        {
            if (colors.Count >= 8) return;
            string hex = RgbColor.TryParseHex(hexInput.Text, out var c)
                ? c.ToHex()
                : new RgbColor(picker.Color.R, picker.Color.G, picker.Color.B).ToHex();
            colors.Add(hex);
            RefreshPalettePreview();
        };

        var addRow = new Grid { ColumnSpacing = 8 };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(hexInput, 0);
        Grid.SetColumn(addColorBtn, 1);
        addRow.Children.Add(hexInput);
        addRow.Children.Add(addColorBtn);

        RefreshPalettePreview();

        root.Children.Add(nameBox);
        root.Children.Add(previewBar);
        root.Children.Add(swatchesHeader);
        root.Children.Add(swatchStrip);
        root.Children.Add(addRow);
        root.Children.Add(picker);

        var dlg = new ContentDialog
        {
            Title = isNew ? "Create Custom Palette" : $"Edit Palette — {target.Name}",
            Content = new ScrollViewer { Content = root, MaxHeight = 470 },
            PrimaryButtonText = isNew ? "Create Palette" : "Save Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

        string finalName = string.IsNullOrWhiteSpace(nameBox.Text) ? "Custom Palette" : nameBox.Text.Trim();
        if (isNew)
        {
            AppController.Current.Settings.Palettes.Insert(0, new ColorPalettePreset
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = finalName,
                Source = "Custom",
                ColorsHex = new List<string>(colors)
            });
            ShowStatus($"Created custom palette '{finalName}' with {colors.Count} colors.", InfoBarSeverity.Success);
        }
        else
        {
            target.Name = finalName;
            target.ColorsHex = new List<string>(colors);
            ShowStatus($"Updated palette '{target.Name}'.", InfoBarSeverity.Success);
        }

        AppController.Current.Engine.SaveSettings();
        AppController.Current.Engine.NotifySettingsMutated();
        RebuildLists();
    }

    private void SwapOrder(ScenePreset scene, int delta)
    {
        var list = AppController.Current.Settings.Scenes.OrderBy(s => s.SortOrder).ToList();
        int idx = list.IndexOf(scene);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= list.Count) return;
        (list[idx].SortOrder, list[target].SortOrder) = (list[target].SortOrder, list[idx].SortOrder);
        for (int k = 0; k < list.Count; k++) list[k].SortOrder = k;
        AppController.Current.Engine.SaveSettings();
    }

    private void OnOpenRoutinesClick(object s, RoutedEventArgs e) => AppController.Current.NavigateToSubPage(typeof(RoutinesPage), "Routines & App Profiles");
    private void OnSearchChanged(object sender, TextChangedEventArgs e) => RebuildLists();
    private void OnFilterChanged(object sender, RoutedEventArgs e) => RebuildLists();

    private async void OnExtractWallpaperClick(object sender, RoutedEventArgs e)
    {
        string? wp = ScreenSampler.GetWindowsWallpaperPath();
        if (wp is null) { ShowStatus("No static Windows wallpaper found.", InfoBarSeverity.Warning); return; }
        await ExtractAndAddPaletteAsync(wp, $"Wallpaper ({DateTime.Now:HH:mm})", "Wallpaper");
    }

    private async void OnExtractImagePathClick(object sender, RoutedEventArgs e)
    {
        string path = ImagePathBox.Text.Trim().Trim('"');
        if (!File.Exists(path)) { ShowStatus("Enter a valid PNG, JPEG, WebP, or BMP path.", InfoBarSeverity.Warning); return; }
        await ExtractAndAddPaletteAsync(path, Path.GetFileNameWithoutExtension(path), "Image");
    }

    private async Task ExtractAndAddPaletteAsync(string path, string name, string source)
    {
        var colors = await ScreenSampler.ExtractPaletteFromImageAsync(path, 6);
        if (colors.Count == 0) { ShowStatus("Could not extract colors from image.", InfoBarSeverity.Warning); return; }
        AppController.Current.Settings.Palettes.Insert(0, new ColorPalettePreset { Name = name, Source = source, ColorsHex = colors });
        AppController.Current.Engine.SaveSettings();
        RebuildLists();
        ShowStatus($"Extracted {colors.Count} colors into palette '{name}'.", InfoBarSeverity.Success);
    }

    private void OnExportBundleClick(object sender, RoutedEventArgs e)
    {
        var bundle = new ScenePaletteExportBundle
        {
            Scenes = AppController.Current.Settings.Scenes,
            Palettes = AppController.Current.Settings.Palettes
        };
        string outPath = Path.Combine(SettingsStore.DataDirectory, $"lumensync-scenes-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(outPath, JsonSerializer.Serialize(bundle, LumenSyncJsonContext.Default.ScenePaletteExportBundle));
        ShowStatus($"Exported scenes & palettes to {outPath}", InfoBarSeverity.Success);
    }

    private async void OnImportBundleClick(object sender, RoutedEventArgs e)
    {
        var files = Directory.GetFiles(SettingsStore.DataDirectory, "lumensync-scenes-*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
        if (files.Count == 0)
        {
            ShowStatus($"Place a bundle JSON in {SettingsStore.DataDirectory} (lumensync-scenes-*.json) to import.", InfoBarSeverity.Informational);
            return;
        }

        var bundle = JsonSerializer.Deserialize(File.ReadAllText(files[0]), LumenSyncJsonContext.Default.ScenePaletteExportBundle);
        if (bundle is null) return;
        var preview = SettingsStore.PreviewImport(AppController.Current.Settings, bundle);

        var dlg = new ContentDialog
        {
            Title = "Import Conflict Preview (Auto-Backup Enabled)",
            Content = $"File: {Path.GetFileName(files[0])}\nNew scenes: {preview.NewScenes.Count} · Conflicts: {preview.ConflictingScenes.Count}\nNew palettes: {preview.NewPalettes.Count} · Conflicts: {preview.ConflictingPalettes.Count}",
            PrimaryButtonText = "Keep Both",
            SecondaryButtonText = "Replace Conflicts",
            CloseButtonText = "Skip Conflicts",
            XamlRoot = XamlRoot
        };
        var res = await dlg.ShowAsync();
        var action = res switch
        {
            ContentDialogResult.Primary => SceneConflictAction.KeepBoth,
            ContentDialogResult.Secondary => SceneConflictAction.Replace,
            _ => SceneConflictAction.Skip
        };
        SettingsStore.ApplyImport(AppController.Current.Settings, bundle, action);
        AppController.Current.Engine.SaveSettings();
        RebuildLists();
        ShowStatus($"Import finished ({action}); previous library backed up automatically.", InfoBarSeverity.Success);
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusInfoBar.Message = message;
        StatusInfoBar.Severity = severity;
        StatusInfoBar.IsOpen = true;
    }

    private static void SelectComboByTag(ComboBox combo, object tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (Equals(item.Tag, tag) || item.Tag?.ToString() == tag.ToString())
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }
}
