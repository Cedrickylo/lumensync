using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class RoutinesPage : Page
{
    private bool _suppress = true;
    private bool _isCompact;

    public RoutinesPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            LoadAll();
        };
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
            RebuildSchedules();
            RebuildAppRules();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isCompact)
        {
            QuietCol.Width = new GridLength(0);
            Grid.SetRow(QuietHoursCard, 1);
            Grid.SetColumn(QuietHoursCard, 0);

            AlsCol0.Width = new GridLength(1, GridUnitType.Star);
            AlsCol1.Width = new GridLength(1, GridUnitType.Star);
            AlsCol2.Width = new GridLength(0);
            AlsCol3.Width = new GridLength(0);
            Grid.SetRow(AlsFileToggle, 1); Grid.SetColumn(AlsFileToggle, 0);
            Grid.SetRow(AlsResumeBtn, 1); Grid.SetColumn(AlsResumeBtn, 1);
        }
        else
        {
            QuietCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(QuietHoursCard, 0);
            Grid.SetColumn(QuietHoursCard, 1);

            AlsCol0.Width = GridLength.Auto;
            AlsCol1.Width = GridLength.Auto;
            AlsCol2.Width = GridLength.Auto;
            AlsCol3.Width = GridLength.Auto;
            Grid.SetRow(AlsFileToggle, 0); Grid.SetColumn(AlsFileToggle, 2);
            Grid.SetRow(AlsResumeBtn, 0); Grid.SetColumn(AlsResumeBtn, 3);
        }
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
        QuietMaxBrightValText.Text = $"{s.QuietHours.MaxBrightnessPercent}%";

        AlsEnableToggle.IsOn = s.AmbientSensor.Enabled;
        AlsExternalToggle.IsOn = s.AmbientSensor.UseExternalLux;
        AlsFileToggle.IsOn = s.AmbientSensor.WatchExternalLuxFile;
        ExternalLuxSlider.Value = s.AmbientSensor.ExternalLux;
        ExternalLuxValText.Text = $"{(int)Math.Round(s.AmbientSensor.ExternalLux)} lux";
        AlsSmoothSlider.Value = s.AmbientSensor.SmoothingSeconds;
        AlsSmoothValText.Text = $"{s.AmbientSensor.SmoothingSeconds}s";
        AlsResumeBtn.IsEnabled = engine.IsAlsManualOverridden;
        AlsLuxReadingText.Text = engine.LatestAmbientLux.HasValue ? $"{engine.LatestAmbientLux:0} lux" : "—";
        AlsStatusText.Text = engine.HasHardwareLightSensor
            ? $"Windows hardware light sensor detected · External file: {SettingsStore.ExternalLuxFilePath}"
            : $"No built-in Windows ambient light sensor detected — use Manual External Lux or write JSON to {SettingsStore.ExternalLuxFilePath}";

        FocusToggleBtn.Content = engine.FocusTimer.IsRunning ? "Stop Timer" : "Start Timer";
        if (engine.FocusTimer.IsRunning)
        {
            FocusStatusLabel.Text = $"{(engine.FocusTimer.IsBreakPhase ? "Break" : "Focus")} remaining:";
            FocusCountdownText.Text = $"{engine.FocusTimer.Remaining:mm\\:ss}";
            FocusCountdownText.Visibility = Visibility.Visible;
        }
        else
        {
            FocusStatusLabel.Text = "Timer stopped";
            FocusCountdownText.Visibility = Visibility.Collapsed;
        }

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
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };

            var chk = new CheckBox { IsChecked = rule.Enabled, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center };
            chk.Click += (_, _) => { rule.Enabled = chk.IsChecked == true; AppController.Current.Engine.NotifySettingsMutated(); };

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

            var targetCombo = BuildTargetDeviceCombo(rule.TargetDeviceId, newId => { rule.TargetDeviceId = newId; AppController.Current.Engine.SaveSettings(); });

            var del = new Button { Content = "Remove" };
            del.Click += (_, _) => { s.Schedules.RemoveAt(idx); AppController.Current.Engine.NotifySettingsMutated(); RebuildSchedules(); };

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(chk, 0); Grid.SetColumn(chk, 0);
                Grid.SetRow(timeBox, 0); Grid.SetColumn(timeBox, 1);
                Grid.SetRow(sceneCombo, 0); Grid.SetColumn(sceneCombo, 2);
                Grid.SetRow(del, 0); Grid.SetColumn(del, 3);

                Grid.SetRow(targetCombo, 1); Grid.SetColumn(targetCombo, 1); Grid.SetColumnSpan(targetCombo, 3);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(chk, 0);
                Grid.SetColumn(timeBox, 1);
                Grid.SetColumn(sceneCombo, 2);
                Grid.SetColumn(targetCombo, 3);
                Grid.SetColumn(del, 4);
            }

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
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };

            var chk = new CheckBox { IsChecked = rule.Enabled, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center };
            chk.Click += (_, _) => { rule.Enabled = chk.IsChecked == true; AppController.Current.Engine.NotifySettingsMutated(); };

            var procBox = new TextBox { Text = rule.ProcessName, PlaceholderText = "Process name (e.g. vlc)" };
            procBox.LostFocus += (_, _) => { rule.ProcessName = procBox.Text.Trim(); AppController.Current.Engine.SaveSettings(); };

            var sceneCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var sc in s.Scenes) sceneCombo.Items.Add(new ComboBoxItem { Content = sc.Name, Tag = sc.Id });
            sceneCombo.SelectedIndex = Math.Max(0, s.Scenes.FindIndex(x => x.Id == rule.SceneId));
            sceneCombo.SelectionChanged += (_, _) =>
            {
                if ((sceneCombo.SelectedItem as ComboBoxItem)?.Tag is string tag) { rule.SceneId = tag; AppController.Current.Engine.SaveSettings(); }
            };

            var targetCombo = BuildTargetDeviceCombo(rule.TargetDeviceId, newId => { rule.TargetDeviceId = newId; AppController.Current.Engine.SaveSettings(); });

            var del = new Button { Content = "Remove" };
            del.Click += (_, _) => { s.AppRules.RemoveAt(idx); AppController.Current.Engine.NotifySettingsMutated(); RebuildAppRules(); };

            if (_isCompact)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetRow(chk, 0); Grid.SetColumn(chk, 0);
                Grid.SetRow(procBox, 0); Grid.SetColumn(procBox, 1);
                Grid.SetRow(del, 0); Grid.SetColumn(del, 2);

                var bottomRow = new Grid { ColumnSpacing = 8 };
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(sceneCombo, 0);
                Grid.SetColumn(targetCombo, 1);
                bottomRow.Children.Add(sceneCombo);
                bottomRow.Children.Add(targetCombo);

                Grid.SetRow(bottomRow, 1); Grid.SetColumn(bottomRow, 1); Grid.SetColumnSpan(bottomRow, 2);

                grid.Children.Add(chk);
                grid.Children.Add(procBox);
                grid.Children.Add(del);
                grid.Children.Add(bottomRow);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(chk, 0);
                Grid.SetColumn(procBox, 1);
                Grid.SetColumn(sceneCombo, 2);
                Grid.SetColumn(targetCombo, 3);
                Grid.SetColumn(del, 4);

                grid.Children.Add(chk);
                grid.Children.Add(procBox);
                grid.Children.Add(sceneCombo);
                grid.Children.Add(targetCombo);
                grid.Children.Add(del);
            }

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
        if (QuietMaxBrightValText is not null) QuietMaxBrightValText.Text = $"{(int)QuietMaxBrightSlider.Value}%";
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
        als.WatchExternalLuxFile = AlsFileToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ExternalLuxValText is not null) ExternalLuxValText.Text = $"{(int)Math.Round(ExternalLuxSlider.Value)} lux";
        if (AlsSmoothValText is not null) AlsSmoothValText.Text = $"{(int)AlsSmoothSlider.Value}s";
        if (_suppress) return;
        AppController.Current.Settings.AmbientSensor.ExternalLux = ExternalLuxSlider.Value;
        AppController.Current.Settings.AmbientSensor.SmoothingSeconds = (int)AlsSmoothSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnAlsResumeClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.ResumeAmbientSensor();
        LoadAll();
    }
}
