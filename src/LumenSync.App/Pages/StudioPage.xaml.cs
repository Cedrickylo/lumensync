using LumenSync.App.Services;
using LumenSync.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class StudioPage : Page
{
    private const string AllLightsTag = "__ALL__";
    private StudioComposition _draft = new();
    private readonly Stack<StudioComposition> _undoStack = new();
    private string _selectedTargetTag = AllLightsTag;
    private bool _suppressTargetChange;
    private bool _isCompact;

    public StudioPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            PopulateTargetCombo();
            LoadDraftForCurrentTarget();
        };
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string targetDeviceId && !string.IsNullOrWhiteSpace(targetDeviceId))
        {
            _selectedTargetTag = targetDeviceId;
        }
        else
        {
            _selectedTargetTag = AllLightsTag;
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 760;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
            RebuildUi();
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
        }
        else
        {
            HeaderActionCol.Width = GridLength.Auto;
            Grid.SetRow(HeaderActionsPanel, 0);
            Grid.SetColumn(HeaderActionsPanel, 1);
            HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
        }
    }

    private void PopulateTargetCombo()
    {
        _suppressTargetChange = true;
        try
        {
            StudioTargetCombo.Items.Clear();
            StudioTargetCombo.Items.Add(new ComboBoxItem { Content = "Target: All Lights", Tag = AllLightsTag });
            int selectedIdx = 0;
            var devices = AppController.Current.Settings.Devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                StudioTargetCombo.Items.Add(new ComboBoxItem { Content = $"Target: {d.Name}", Tag = d.Id });
                if (d.Id == _selectedTargetTag) selectedIdx = i + 1;
            }
            if (selectedIdx == 0 && _selectedTargetTag != AllLightsTag)
            {
                _selectedTargetTag = AllLightsTag;
            }
            StudioTargetCombo.SelectedIndex = selectedIdx;
        }
        finally
        {
            _suppressTargetChange = false;
        }
    }

    private void OnTargetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTargetChange) return;
        if ((StudioTargetCombo.SelectedItem as ComboBoxItem)?.Tag is string tag)
        {
            _selectedTargetTag = tag;
            LoadDraftForCurrentTarget();
        }
    }

    private void LoadDraftForCurrentTarget()
    {
        LightDeviceConfig? dev = _selectedTargetTag == AllLightsTag
            ? AppController.Current.Settings.Devices.FirstOrDefault()
            : AppController.Current.Settings.Devices.FirstOrDefault(d => d.Id == _selectedTargetTag);

        StudioComposition? source = dev?.Tuning.Studio;
        if (dev?.SyncGroupId is string gid)
        {
            var grp = AppController.Current.Settings.SyncGroups.FirstOrDefault(g => g.Id == gid);
            if (grp is not null) source = grp.Tuning.Studio;
        }

        _draft = source?.Clone() ?? new StudioComposition();
        _undoStack.Clear();
        RebuildUi();
    }

    private void PushUndo() => _undoStack.Push(_draft.Clone());

    private void RebuildUi()
    {
        AddLayerButton.IsEnabled = _draft.Layers.Count < StudioComposition.MaxLayers;
        AddZoneButton.IsEnabled = _draft.Zones.Count < StudioComposition.MaxZones;

        LayersPanel.Children.Clear();
        for (int i = 0; i < _draft.Layers.Count; i++)
        {
            int idx = i;
            var layer = _draft.Layers[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };

            var enabled = new CheckBox { IsChecked = layer.Enabled, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center };
            enabled.Click += (_, _) => { PushUndo(); layer.Enabled = enabled.IsChecked == true; };

            var kindCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var k in Enum.GetValues<StudioLayerKind>()) kindCombo.Items.Add(k.ToString());
            kindCombo.SelectedItem = layer.Kind.ToString();
            kindCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<StudioLayerKind>(kindCombo.SelectedItem?.ToString(), out var k)) { PushUndo(); layer.Kind = k; }
            };

            var blendCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var b in Enum.GetValues<StudioBlendOp>()) blendCombo.Items.Add(b.ToString());
            blendCombo.SelectedItem = layer.BlendOp.ToString();
            blendCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<StudioBlendOp>(blendCombo.SelectedItem?.ToString(), out var b)) { PushUndo(); layer.BlendOp = b; }
            };

            var colorsBox = new TextBox { PlaceholderText = "#0EA5E9, #6366F1", Text = string.Join(", ", layer.ColorsHex) };
            colorsBox.LostFocus += (_, _) =>
            {
                PushUndo();
                layer.ColorsHex = colorsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            };

            var speedSlider = new Slider { Minimum = 0, Maximum = 2.5, StepFrequency = 0.05, Value = layer.Speed, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(speedSlider, "Layer Speed");
            speedSlider.ValueChanged += (_, e) => layer.Speed = e.NewValue;

            var delBtn = new Button { Content = "Remove" };
            delBtn.Click += (_, _) => { PushUndo(); _draft.Layers.RemoveAt(idx); RebuildUi(); };

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(enabled, 0); Grid.SetColumn(enabled, 0);
                Grid.SetRow(kindCombo, 0); Grid.SetColumn(kindCombo, 1);
                Grid.SetRow(blendCombo, 0); Grid.SetColumn(blendCombo, 2);
                Grid.SetRow(delBtn, 0); Grid.SetColumn(delBtn, 3);

                var bottomRow = new Grid { ColumnSpacing = 10 };
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                Grid.SetColumn(colorsBox, 0);
                Grid.SetColumn(speedSlider, 1);
                bottomRow.Children.Add(colorsBox);
                bottomRow.Children.Add(speedSlider);

                Grid.SetRow(bottomRow, 1);
                Grid.SetColumn(bottomRow, 0);
                Grid.SetColumnSpan(bottomRow, 4);

                grid.Children.Add(enabled);
                grid.Children.Add(kindCombo);
                grid.Children.Add(blendCombo);
                grid.Children.Add(delBtn);
                grid.Children.Add(bottomRow);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(enabled, 0);
                Grid.SetColumn(kindCombo, 1);
                Grid.SetColumn(blendCombo, 2);
                Grid.SetColumn(colorsBox, 3);
                Grid.SetColumn(speedSlider, 4);
                Grid.SetColumn(delBtn, 5);

                grid.Children.Add(enabled);
                grid.Children.Add(kindCombo);
                grid.Children.Add(blendCombo);
                grid.Children.Add(colorsBox);
                grid.Children.Add(speedSlider);
                grid.Children.Add(delBtn);
            }

            card.Child = grid;
            LayersPanel.Children.Add(card);
        }

        ZonesPanel.Children.Clear();
        for (int i = 0; i < _draft.Zones.Count; i++)
        {
            int idx = i;
            var zone = _draft.Zones[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };

            var enabled = new CheckBox { IsChecked = zone.Enabled, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center };
            enabled.Click += (_, _) => { PushUndo(); zone.Enabled = enabled.IsChecked == true; };

            var selCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in Enum.GetValues<ZoneSelectionKind>()) selCombo.Items.Add(s.ToString());
            selCombo.SelectedItem = zone.SelectionKind.ToString();
            selCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<ZoneSelectionKind>(selCombo.SelectedItem?.ToString(), out var s)) { PushUndo(); zone.SelectionKind = s; }
            };

            var rangeBox = new TextBox { PlaceholderText = "0-15", Text = $"{zone.RangeStart}-{zone.RangeEnd}" };
            rangeBox.LostFocus += (_, _) =>
            {
                var parts = rangeBox.Text.Split('-');
                if (parts.Length == 2 && int.TryParse(parts[0], out int a) && int.TryParse(parts[1], out int b))
                {
                    PushUndo(); zone.RangeStart = a; zone.RangeEnd = b;
                }
            };

            var hexBox = new TextBox { PlaceholderText = "#3B82F6", Text = zone.SolidHex };
            hexBox.LostFocus += (_, _) => { PushUndo(); zone.SolidHex = hexBox.Text.Trim(); };

            var useLayers = new CheckBox { Content = "Use Effect Layers", IsChecked = zone.UseEffectLayers };
            useLayers.Click += (_, _) => { PushUndo(); zone.UseEffectLayers = useLayers.IsChecked == true; };

            var delBtn = new Button { Content = "Remove" };
            delBtn.Click += (_, _) => { PushUndo(); _draft.Zones.RemoveAt(idx); RebuildUi(); };

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(enabled, 0); Grid.SetColumn(enabled, 0);
                Grid.SetRow(selCombo, 0); Grid.SetColumn(selCombo, 1);
                Grid.SetRow(rangeBox, 0); Grid.SetColumn(rangeBox, 2);
                Grid.SetRow(hexBox, 0); Grid.SetColumn(hexBox, 3);
                Grid.SetRow(delBtn, 0); Grid.SetColumn(delBtn, 4);

                Grid.SetRow(useLayers, 1);
                Grid.SetColumn(useLayers, 0);
                Grid.SetColumnSpan(useLayers, 5);

                grid.Children.Add(enabled);
                grid.Children.Add(selCombo);
                grid.Children.Add(rangeBox);
                grid.Children.Add(hexBox);
                grid.Children.Add(delBtn);
                grid.Children.Add(useLayers);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(enabled, 0);
                Grid.SetColumn(selCombo, 1);
                Grid.SetColumn(rangeBox, 2);
                Grid.SetColumn(hexBox, 3);
                Grid.SetColumn(useLayers, 4);
                Grid.SetColumn(delBtn, 5);

                grid.Children.Add(enabled);
                grid.Children.Add(selCombo);
                grid.Children.Add(rangeBox);
                grid.Children.Add(hexBox);
                grid.Children.Add(useLayers);
                grid.Children.Add(delBtn);
            }

            card.Child = grid;
            ZonesPanel.Children.Add(card);
        }
    }

    private void OnAddLayerClick(object sender, RoutedEventArgs e)
    {
        if (_draft.Layers.Count >= StudioComposition.MaxLayers) return;
        PushUndo();
        _draft.Layers.Add(new StudioEffectLayer { Name = $"Layer {_draft.Layers.Count + 1}" });
        RebuildUi();
    }

    private void OnAddZoneClick(object sender, RoutedEventArgs e)
    {
        if (_draft.Zones.Count >= StudioComposition.MaxZones) return;
        PushUndo();
        _draft.Zones.Add(new StudioZone { Name = $"Zone {_draft.Zones.Count + 1}", SelectionKind = ZoneSelectionKind.TopEdge });
        RebuildUi();
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (_undoStack.Count == 0) return;
        _draft = _undoStack.Pop();
        RebuildUi();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true) Frame.GoBack();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => LoadDraftForCurrentTarget();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        string targetTag = (StudioTargetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? _selectedTargetTag;
        _selectedTargetTag = targetTag;

        IEnumerable<LightDeviceConfig> targets = targetTag == AllLightsTag
            ? AppController.Current.Settings.Devices
            : AppController.Current.Settings.Devices.Where(d => d.Id == targetTag);

        var updatedGroupIds = new HashSet<string>();
        foreach (var d in targets)
        {
            d.Tuning.Studio = _draft.Clone();
            d.Mode = LightingMode.Studio;
            d.PowerOn = true;
            if (d.SyncGroupId is string gid && updatedGroupIds.Add(gid))
            {
                var grp = AppController.Current.Settings.SyncGroups.FirstOrDefault(g => g.Id == gid);
                if (grp is not null)
                {
                    grp.Tuning.Studio = _draft.Clone();
                    grp.Mode = LightingMode.Studio;
                    grp.PowerOn = true;
                }
            }
        }
        AppController.Current.Engine.NotifySettingsMutated();
    }
}
