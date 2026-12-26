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
            ImagePathBox.MinWidth = 200;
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
        FavoritesCountText.Text = $"Favorites: {favCount} / {ScenePreset.MaxFavoriteScenes}";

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

            var upBtn = new Button { Content = "↑", IsEnabled = i > 0 };
            upBtn.Click += (_, _) => { SwapOrder(sc, -1); RebuildLists(); };

            var dupBtn = new Button { Content = "Copy" };
            dupBtn.Click += (_, _) =>
            {
                var copy = JsonSerializer.Deserialize<ScenePreset>(JsonSerializer.Serialize(sc, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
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
            actions.Children.Add(upBtn);
            actions.Children.Add(dupBtn);
            actions.Children.Add(delBtn);

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                Grid.SetRow(swatch, 0);
                Grid.SetColumn(swatch, 0);
                Grid.SetRow(info, 0);
                Grid.SetColumn(info, 1);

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
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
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
            var nameText = new TextBlock
            {
                Text = pal.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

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

            var applyFxBtn = new Button { Content = "Use in Effects", HorizontalAlignment = HorizontalAlignment.Right };
            applyFxBtn.Click += (_, _) =>
            {
                foreach (var d in GetTargetDevices())
                {
                    d.Tuning.Effects.PaletteHex = new List<string>(pal.ColorsHex);
                    d.Mode = LightingMode.Effects;
                    d.PowerOn = true;
                }
                AppController.Current.Engine.NotifySettingsMutated();
            };

            if (_isCompact)
            {
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(nameText, 0);
                Grid.SetColumn(nameText, 0);
                Grid.SetRow(applyFxBtn, 0);
                Grid.SetColumn(applyFxBtn, 1);
                Grid.SetRow(swatchesPanel, 1);
                Grid.SetColumn(swatchesPanel, 0);
                Grid.SetColumnSpan(swatchesPanel, 2);

                row.Children.Add(nameText);
                row.Children.Add(applyFxBtn);
                row.Children.Add(swatchesPanel);
            }
            else
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(nameText, 0);
                Grid.SetColumn(swatchesPanel, 1);
                Grid.SetColumn(applyFxBtn, 2);

                row.Children.Add(nameText);
                row.Children.Add(swatchesPanel);
                row.Children.Add(applyFxBtn);
            }

            card.Child = row;
            PalettesPanel.Children.Add(card);
        }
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

    private void OnSaveCurrentClick(object sender, RoutedEventArgs e)
    {
        var dev = AppController.Current.GetSelectedDevice();
        var tuning = dev is not null
            ? JsonSerializer.Deserialize<ModeTuningSet>(JsonSerializer.Serialize(dev.Tuning, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!
            : new ModeTuningSet();

        AppController.Current.Settings.Scenes.Add(new ScenePreset
        {
            Name = $"Custom Scene {AppController.Current.Settings.Scenes.Count + 1}",
            Mode = dev?.Mode ?? LightingMode.Color,
            Brightness = dev?.Brightness ?? 80,
            Tuning = tuning,
            PreviewHex = tuning.Color.HexColor,
            SortOrder = AppController.Current.Settings.Scenes.Count
        });
        AppController.Current.Engine.SaveSettings();
        RebuildLists();
    }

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
        File.WriteAllText(outPath, JsonSerializer.Serialize(bundle, SettingsStore.JsonOptions));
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

        var bundle = JsonSerializer.Deserialize<ScenePaletteExportBundle>(File.ReadAllText(files[0]), SettingsStore.JsonOptions);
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
}
