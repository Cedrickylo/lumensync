using LumenSync.App.Services;
using LumenSync.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class StudioPage : Page
{
    private StudioComposition _draft = new();
    private readonly Stack<StudioComposition> _undoStack = new();

    public StudioPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadFromActiveDevice();
    }

    private void LoadFromActiveDevice()
    {
        StudioTargetCombo.Items.Clear();
        StudioTargetCombo.Items.Add(new ComboBoxItem { Content = "Target: All Lights", Tag = "__ALL__" });
        foreach (var d in AppController.Current.Settings.Devices)
            StudioTargetCombo.Items.Add(new ComboBoxItem { Content = $"Target: {d.Name}", Tag = d.Id });
        StudioTargetCombo.SelectedIndex = 0;

        var dev = AppController.Current.Settings.Devices.FirstOrDefault();
        _draft = dev?.Tuning.Studio.Clone() ?? new StudioComposition();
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
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var enabled = new CheckBox { IsChecked = layer.Enabled, MinWidth = 28 };
            enabled.Click += (_, _) => { PushUndo(); layer.Enabled = enabled.IsChecked == true; };
            Grid.SetColumn(enabled, 0);

            var kindCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var k in Enum.GetValues<StudioLayerKind>()) kindCombo.Items.Add(k.ToString());
            kindCombo.SelectedItem = layer.Kind.ToString();
            kindCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<StudioLayerKind>(kindCombo.SelectedItem?.ToString(), out var k)) { PushUndo(); layer.Kind = k; }
            };
            Grid.SetColumn(kindCombo, 1);

            var blendCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var b in Enum.GetValues<StudioBlendOp>()) blendCombo.Items.Add(b.ToString());
            blendCombo.SelectedItem = layer.BlendOp.ToString();
            blendCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<StudioBlendOp>(blendCombo.SelectedItem?.ToString(), out var b)) { PushUndo(); layer.BlendOp = b; }
            };
            Grid.SetColumn(blendCombo, 2);

            var colorsBox = new TextBox { PlaceholderText = "#0EA5E9, #6366F1", Text = string.Join(", ", layer.ColorsHex) };
            colorsBox.LostFocus += (_, _) =>
            {
                PushUndo();
                layer.ColorsHex = colorsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            };
            Grid.SetColumn(colorsBox, 3);

            var speedSlider = new Slider { Minimum = 0, Maximum = 2.5, StepFrequency = 0.05, Value = layer.Speed };
            ToolTipService.SetToolTip(speedSlider, "Layer Speed");
            speedSlider.ValueChanged += (_, e) => layer.Speed = e.NewValue;
            Grid.SetColumn(speedSlider, 4);

            var delBtn = new Button { Content = "Remove" };
            delBtn.Click += (_, _) => { PushUndo(); _draft.Layers.RemoveAt(idx); RebuildUi(); };
            Grid.SetColumn(delBtn, 5);

            grid.Children.Add(enabled);
            grid.Children.Add(kindCombo);
            grid.Children.Add(blendCombo);
            grid.Children.Add(colorsBox);
            grid.Children.Add(speedSlider);
            grid.Children.Add(delBtn);
            card.Child = grid;
            LayersPanel.Children.Add(card);
        }

        ZonesPanel.Children.Clear();
        for (int i = 0; i < _draft.Zones.Count; i++)
        {
            int idx = i;
            var zone = _draft.Zones[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var enabled = new CheckBox { IsChecked = zone.Enabled, MinWidth = 28 };
            enabled.Click += (_, _) => { PushUndo(); zone.Enabled = enabled.IsChecked == true; };
            Grid.SetColumn(enabled, 0);

            var selCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in Enum.GetValues<ZoneSelectionKind>()) selCombo.Items.Add(s.ToString());
            selCombo.SelectedItem = zone.SelectionKind.ToString();
            selCombo.SelectionChanged += (_, _) =>
            {
                if (Enum.TryParse<ZoneSelectionKind>(selCombo.SelectedItem?.ToString(), out var s)) { PushUndo(); zone.SelectionKind = s; }
            };
            Grid.SetColumn(selCombo, 1);

            var rangeBox = new TextBox { PlaceholderText = "0-15", Text = $"{zone.RangeStart}-{zone.RangeEnd}" };
            rangeBox.LostFocus += (_, _) =>
            {
                var parts = rangeBox.Text.Split('-');
                if (parts.Length == 2 && int.TryParse(parts[0], out int a) && int.TryParse(parts[1], out int b))
                {
                    PushUndo(); zone.RangeStart = a; zone.RangeEnd = b;
                }
            };
            Grid.SetColumn(rangeBox, 2);

            var hexBox = new TextBox { PlaceholderText = "#3B82F6", Text = zone.SolidHex };
            hexBox.LostFocus += (_, _) => { PushUndo(); zone.SolidHex = hexBox.Text.Trim(); };
            Grid.SetColumn(hexBox, 3);

            var useLayers = new CheckBox { Content = "Use Effect Layers", IsChecked = zone.UseEffectLayers };
            useLayers.Click += (_, _) => { PushUndo(); zone.UseEffectLayers = useLayers.IsChecked == true; };
            Grid.SetColumn(useLayers, 4);

            var delBtn = new Button { Content = "Remove" };
            delBtn.Click += (_, _) => { PushUndo(); _draft.Zones.RemoveAt(idx); RebuildUi(); };
            Grid.SetColumn(delBtn, 5);

            grid.Children.Add(enabled);
            grid.Children.Add(selCombo);
            grid.Children.Add(rangeBox);
            grid.Children.Add(hexBox);
            grid.Children.Add(useLayers);
            grid.Children.Add(delBtn);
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

    private void OnCancelClick(object sender, RoutedEventArgs e) => LoadFromActiveDevice();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        string targetTag = (StudioTargetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "__ALL__";
        IEnumerable<LightDeviceConfig> targets = targetTag == "__ALL__"
            ? AppController.Current.Settings.Devices
            : AppController.Current.Settings.Devices.Where(d => d.Id == targetTag);

        foreach (var d in targets)
        {
            d.Tuning.Studio = _draft.Clone();
            d.Mode = LightingMode.Studio;
            d.PowerOn = true;
        }
        AppController.Current.Engine.NotifySettingsMutated();
    }
}
