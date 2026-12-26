using LumenSync.App.Services;
using LumenSync.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class RoutinesPage : Page
{
    private bool _suppress = true;

    public RoutinesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadAll();
    }

    private void LoadAll()
    {
        _suppress = true;
        var s = AppController.Current.Settings;
        var engine = AppController.Current.Engine;

        QuietHoursToggle.IsOn = s.QuietHours.Enabled;
        QuietStartHour.Value = s.QuietHours.StartHour;
        QuietEndHour.Value = s.QuietHours.EndHour;
        QuietMaxBrightSlider.Value = s.QuietHours.MaxBrightnessPercent;

        AlsEnableToggle.IsOn = s.AmbientSensor.Enabled;
        AlsExternalToggle.IsOn = s.AmbientSensor.UseExternalLux;
        ExternalLuxSlider.Value = s.AmbientSensor.ExternalLux;
        AlsStatusText.Text = engine.HasHardwareLightSensor
            ? $"Windows hardware light sensor detected. Latest reading: {(engine.LatestAmbientLux.HasValue ? $"{engine.LatestAmbientLux:0} lux" : "waiting")}"
            : "No built-in Windows ambient light sensor detected — you can still drive adaptive brightness via External Lux input.";

        FocusToggleBtn.Content = engine.FocusTimer.IsRunning ? "Stop Timer" : "Start Timer";
        FocusStatusText.Text = engine.FocusTimer.IsRunning
            ? $"{(engine.FocusTimer.IsBreakPhase ? "Break" : "Focus")} remaining: {engine.FocusTimer.Remaining:mm\\:ss}"
            : "Timer stopped";

        RebuildSchedules();
        RebuildAppRules();
        _suppress = false;
    }

    private void RebuildSchedules()
    {
        var s = AppController.Current.Settings;
        SchedulesPanel.Children.Clear();
        for (int i = 0; i < s.Schedules.Count; i++)
        {
            int idx = i;
            var rule = s.Schedules[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chk = new CheckBox { IsChecked = rule.Enabled, MinWidth = 28 };
            chk.Click += (_, _) => { rule.Enabled = chk.IsChecked == true; AppController.Current.Engine.NotifySettingsMutated(); };
            Grid.SetColumn(chk, 0);

            var timeBox = new TextBox { Text = $"{rule.Hour:D2}:{rule.Minute:D2}", PlaceholderText = "20:00" };
            timeBox.LostFocus += (_, _) =>
            {
                var p = timeBox.Text.Split(':');
                if (p.Length == 2 && int.TryParse(p[0], out int hh) && int.TryParse(p[1], out int mm))
                {
                    rule.Hour = Math.Clamp(hh, 0, 23);
                    rule.Minute = Math.Clamp(mm, 0, 59);
                    AppController.Current.Engine.SaveSettings();
                }
            };
            Grid.SetColumn(timeBox, 1);

            var sceneCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            sceneCombo.Items.Add(new ComboBoxItem { Content = "(Turn Lights Off)", Tag = "__OFF__" });
            foreach (var sc in s.Scenes)
                sceneCombo.Items.Add(new ComboBoxItem { Content = sc.Name, Tag = sc.Id });

            sceneCombo.SelectedIndex = rule.TurnOffInstead ? 0 : Math.Max(0, s.Scenes.FindIndex(x => x.Id == rule.SceneId) + 1);
            sceneCombo.SelectionChanged += (_, _) =>
            {
                if ((sceneCombo.SelectedItem as ComboBoxItem)?.Tag is string tag)
                {
                    rule.TurnOffInstead = tag == "__OFF__";
                    rule.SceneId = rule.TurnOffInstead ? "" : tag;
                    AppController.Current.Engine.SaveSettings();
                }
            };
            Grid.SetColumn(sceneCombo, 2);

            var targetCombo = BuildTargetDeviceCombo(rule.TargetDeviceId, newId => { rule.TargetDeviceId = newId; AppController.Current.Engine.SaveSettings(); });
            Grid.SetColumn(targetCombo, 3);

            var del = new Button { Content = "Remove" };
            del.Click += (_, _) => { s.Schedules.RemoveAt(idx); AppController.Current.Engine.NotifySettingsMutated(); RebuildSchedules(); };
            Grid.SetColumn(del, 4);

            grid.Children.Add(chk);
            grid.Children.Add(timeBox);
            grid.Children.Add(sceneCombo);
            grid.Children.Add(targetCombo);
            grid.Children.Add(del);
            card.Child = grid;
            SchedulesPanel.Children.Add(card);
        }
    }

    private void RebuildAppRules()
    {
        var s = AppController.Current.Settings;
        AppRulesPanel.Children.Clear();
        for (int i = 0; i < s.AppRules.Count; i++)
        {
            int idx = i;
            var rule = s.AppRules[i];
            var card = new Border { Style = (Style)Application.Current.Resources["SubtleSurfaceCardStyle"] };
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chk = new CheckBox { IsChecked = rule.Enabled, MinWidth = 28 };
            chk.Click += (_, _) => { rule.Enabled = chk.IsChecked == true; AppController.Current.Engine.NotifySettingsMutated(); };
            Grid.SetColumn(chk, 0);

            var procBox = new TextBox { Text = rule.ProcessName, PlaceholderText = "Process name (e.g. vlc)" };
            procBox.LostFocus += (_, _) => { rule.ProcessName = procBox.Text.Trim(); AppController.Current.Engine.SaveSettings(); };
            Grid.SetColumn(procBox, 1);

            var sceneCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var sc in s.Scenes) sceneCombo.Items.Add(new ComboBoxItem { Content = sc.Name, Tag = sc.Id });
            sceneCombo.SelectedIndex = Math.Max(0, s.Scenes.FindIndex(x => x.Id == rule.SceneId));
            sceneCombo.SelectionChanged += (_, _) =>
            {
                if ((sceneCombo.SelectedItem as ComboBoxItem)?.Tag is string tag) { rule.SceneId = tag; AppController.Current.Engine.SaveSettings(); }
            };
            Grid.SetColumn(sceneCombo, 2);

            var targetCombo = BuildTargetDeviceCombo(rule.TargetDeviceId, newId => { rule.TargetDeviceId = newId; AppController.Current.Engine.SaveSettings(); });
            Grid.SetColumn(targetCombo, 3);

            var del = new Button { Content = "Remove" };
            del.Click += (_, _) => { s.AppRules.RemoveAt(idx); AppController.Current.Engine.NotifySettingsMutated(); RebuildAppRules(); };
            Grid.SetColumn(del, 4);

            grid.Children.Add(chk);
            grid.Children.Add(procBox);
            grid.Children.Add(sceneCombo);
            grid.Children.Add(targetCombo);
            grid.Children.Add(del);
            card.Child = grid;
            AppRulesPanel.Children.Add(card);
        }
    }

    private static ComboBox BuildTargetDeviceCombo(string? currentDeviceId, Action<string?> onChanged)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.Items.Add(new ComboBoxItem { Content = "All Lights", Tag = "__ALL__" });
        int selIdx = 0;
        var devs = AppController.Current.Settings.Devices;
        for (int i = 0; i < devs.Count; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = devs[i].Name, Tag = devs[i].Id });
            if (devs[i].Id == currentDeviceId) selIdx = i + 1;
        }
        combo.SelectedIndex = selIdx;
        combo.SelectionChanged += (_, _) =>
        {
            string? tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
            onChanged(tag == "__ALL__" ? null : tag);
        };
        return combo;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true) Frame.GoBack();
    }

    private void OnAddScheduleClick(object sender, RoutedEventArgs e)
    {
        var s = AppController.Current.Settings;
        s.Schedules.Add(new ScheduleRule { Hour = 21, Minute = 0, SceneId = s.Scenes.FirstOrDefault()?.Id ?? "" });
        AppController.Current.Engine.NotifySettingsMutated();
        RebuildSchedules();
    }

    private void OnAddAppRuleClick(object sender, RoutedEventArgs e)
    {
        var s = AppController.Current.Settings;
        s.AppRules.Add(new AppSceneRule { ProcessName = "vlc", SceneId = s.Scenes.FirstOrDefault(x => x.Id == "cinema")?.Id ?? s.Scenes.FirstOrDefault()?.Id ?? "" });
        AppController.Current.Engine.NotifySettingsMutated();
        RebuildAppRules();
    }

    private void OnToggleFocusTimerClick(object sender, RoutedEventArgs e)
    {
        var engine = AppController.Current.Engine;
        int fm = double.IsNaN(FocusMinBox.Value) ? 25 : Math.Clamp((int)FocusMinBox.Value, 1, 180);
        int bm = double.IsNaN(BreakMinBox.Value) ? 5 : Math.Clamp((int)BreakMinBox.Value, 1, 60);
        if (engine.FocusTimer.IsRunning) engine.StopFocusTimer();
        else engine.StartFocusTimer(fm, bm);
        LoadAll();
    }

    private void OnTestCueClick(object sender, RoutedEventArgs e)
        => AppController.Current.Engine.TriggerTemporaryCue(new RgbColor(56, 189, 248), 1500, ZoneSelectionKind.All, "Test cue");

    private void OnQuietChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.QuietHours.Enabled = QuietHoursToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnQuietNumChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppress || double.IsNaN(args.NewValue)) return;
        AppController.Current.Settings.QuietHours.StartHour = (int)QuietStartHour.Value;
        AppController.Current.Settings.QuietHours.EndHour = (int)QuietEndHour.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnQuietSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.QuietHours.MaxBrightnessPercent = (int)QuietMaxBrightSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var als = AppController.Current.Settings.AmbientSensor;
        als.Enabled = AlsEnableToggle.IsOn;
        als.UseExternalLux = AlsExternalToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.AmbientSensor.ExternalLux = ExternalLuxSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }
}
