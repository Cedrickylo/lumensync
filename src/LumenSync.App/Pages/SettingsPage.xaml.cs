using System.Diagnostics;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace LumenSync.App.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _suppress = true;
    private bool _isCompact;
    private bool _isCheckingUpdates;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            LoadSettings();
            AppController.Current.Engine.StateChanged += OnEngineStateChanged;
        };
        Unloaded += (_, _) =>
        {
            AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
        };
    }

    private void OnEngineStateChanged()
    {
        DispatcherQueue.TryEnqueue(RefreshUpdateSectionStatus);
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 740;
        if (compact != _isCompact)
        {
            _isCompact = compact;
            ApplyResponsiveLayout();
        }
    }

    private void ApplyResponsiveLayout()
    {
        if (_isCompact)
        {
            AppearCol2.Width = new GridLength(0);
            Grid.SetRow(DensityCombo, 1); Grid.SetColumn(DensityCombo, 0);

            GameCol1.Width = new GridLength(1, GridUnitType.Star);
            GameCol2.Width = new GridLength(0);
            Grid.SetColumnSpan(GamePolicyCombo, 2);
            Grid.SetRow(GameDxgiToggle, 1); Grid.SetColumn(GameDxgiToggle, 0);
            Grid.SetRow(GameDirectReactToggle, 1); Grid.SetColumn(GameDirectReactToggle, 1);

            GameAdvCol2.Width = new GridLength(0);
            Grid.SetRow(GameFpsPanel, 1); Grid.SetColumn(GameFpsPanel, 0); Grid.SetColumnSpan(GameFpsPanel, 2);

            ComfortCol0a.Width = new GridLength(1, GridUnitType.Star);
            ComfortCol1.Width = new GridLength(0);
            Grid.SetRow(TransitionMsPanel, 1); Grid.SetColumn(TransitionMsPanel, 0);
            ComfortCol0b.Width = new GridLength(1, GridUnitType.Star);
            ComfortCol3.Width = new GridLength(0);
            Grid.SetRow(MaxChangePanel, 1); Grid.SetColumn(MaxChangePanel, 0);

            DiagExtraCol.Width = new GridLength(0);
            Grid.SetRow(DiagSecondaryButtons, 1); Grid.SetColumn(DiagSecondaryButtons, 0);

            UpdateCustomCol.Width = new GridLength(0);
            Grid.SetRow(UpdateCustomDaysBox, 1); Grid.SetColumn(UpdateCustomDaysBox, 0);
        }
        else
        {
            AppearCol2.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(DensityCombo, 0); Grid.SetColumn(DensityCombo, 2);

            GameCol1.Width = GridLength.Auto;
            GameCol2.Width = GridLength.Auto;
            Grid.SetColumnSpan(GamePolicyCombo, 1);
            Grid.SetRow(GameDxgiToggle, 0); Grid.SetColumn(GameDxgiToggle, 1);
            Grid.SetRow(GameDirectReactToggle, 0); Grid.SetColumn(GameDirectReactToggle, 2);

            GameAdvCol2.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(GameFpsPanel, 0); Grid.SetColumn(GameFpsPanel, 2); Grid.SetColumnSpan(GameFpsPanel, 1);

            ComfortCol0a.Width = GridLength.Auto;
            ComfortCol1.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(TransitionMsPanel, 0); Grid.SetColumn(TransitionMsPanel, 1);
            ComfortCol0b.Width = GridLength.Auto;
            ComfortCol3.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(MaxChangePanel, 0); Grid.SetColumn(MaxChangePanel, 1);

            DiagExtraCol.Width = GridLength.Auto;
            Grid.SetRow(DiagSecondaryButtons, 0); Grid.SetColumn(DiagSecondaryButtons, 1);

            UpdateCustomCol.Width = new GridLength(200);
            Grid.SetRow(UpdateCustomDaysBox, 0); Grid.SetColumn(UpdateCustomDaysBox, 1);
        }
    }

    private void LoadSettings()
    {
        _suppress = true;
        var s = AppController.Current.Settings;

        SelectByTag(ThemeCombo, s.Theme.ToString());
        SelectByTag(AccentCombo, s.Accent.ToString());
        SelectByTag(DensityCombo, s.Density.ToString());
        MicaBackdropToggle.IsOn = s.EnableMicaBackdrop;

        SelectByTag(GamePolicyCombo, s.GameMode.ActivationPolicy.ToString());
        GameDxgiToggle.IsOn = s.GameMode.PreferDxgiCapture;
        GameDirectReactToggle.IsOn = s.GameMode.DirectReactCurve;
        GameThrottleBleToggle.IsOn = s.GameMode.ThrottleBleDuringGames;
        GamePauseBleToggle.IsOn = s.GameMode.PauseBleDuringGames;
        GameFpsSlider.Value = s.GameMode.GameTargetFps;
        GameFpsValText.Text = $"{s.GameMode.GameTargetFps} FPS";
        GameWhitelistBox.Text = string.Join(", ", s.GameMode.WhitelistedProcesses);
        Cs2Toggle.IsOn = s.Integrations.Cs2TelemetryEnabled;
        Cs2PortBox.Value = s.Integrations.Cs2TelemetryPort;

        EcoQosToggle.IsOn = s.EnableEcoQosWhenDisconnected;
        TrimMemToggle.IsOn = s.TrimMemoryInTray;
        BatteryCapToggle.IsOn = s.BatterySaverFpsCap;
        SleepOffToggle.IsOn = s.TurnOffOnSleepOrLock;
        DisplaySleepOffToggle.IsOn = s.TurnOffOnDisplaySleep;
        LockOffToggle.IsOn = s.TurnOffOnLock;
        QuitOffToggle.IsOn = s.TurnOffOnQuit;
        MinToTrayToggle.IsOn = s.MinimizeToTrayOnClose;
        StartupToggle.IsOn = s.StartWithWindows;
        StartMinToggle.IsOn = s.StartMinimizedToTray;
        RestoreStateToggle.IsOn = s.RestoreLastStateOnStartup;
        QuickControlsEnabledToggle.IsOn = s.EnableQuickControls;
        QuickWarmModeCombo.IsEnabled = s.EnableQuickControls;
        SelectByTag(QuickWarmModeCombo, s.QuickControlsWarmMode.ToString());
        HistoryToggle.IsOn = s.RecordHistoryEnabled;

        SmoothTransitionsToggle.IsOn = s.Comfort.SmoothColorTransitions;
        TransitionMsSlider.Value = Math.Clamp(s.Comfort.ColorTransitionMs, 120, 1200);
        TransitionMsValText.Text = $"{(int)TransitionMsSlider.Value} ms";
        MaxBrightCapSlider.Value = s.Comfort.MaxBrightnessCeiling;
        MaxBrightCapValText.Text = $"{s.Comfort.MaxBrightnessCeiling}%";
        MinGlowSlider.Value = s.Comfort.MinimumAmbientGlow;
        MinGlowValText.Text = $"{s.Comfort.MinimumAmbientGlow}%";
        FlashSoftenToggle.IsOn = s.Comfort.FlashSofteningEnabled;
        MaxChangeSlider.Value = s.Comfort.MaxChangePerSecond;
        MaxChangeValText.Text = $"{(int)s.Comfort.MaxChangePerSecond} RGB/s";

        EcoStatusBadge.Text = AppController.Current.Engine.IsEcoQosActive
            ? "Status: Efficiency Mode Active (EcoQoS)"
            : "Status: Standard Performance";

        s.Updates ??= new UpdateSettings();
        UpdateCurrentVersionText.Text = $"v{AppVersionInfo.CurrentVersion}";
        SelectByTag(UpdateFrequencyCombo, s.Updates.Frequency.ToString());
        UpdateCustomDaysBox.Value = Math.Clamp(s.Updates.CustomIntervalDays, 1, 365);
        UpdateCustomDaysBox.Visibility = s.Updates.Frequency == UpdateCheckFrequency.Custom ? Visibility.Visible : Visibility.Collapsed;
        RefreshUpdateSectionStatus();

        _suppress = false;
    }

    private void RefreshUpdateSectionStatus()
    {
        var eng = AppController.Current.Engine;
        var upd = AppController.Current.Settings.Updates ?? new UpdateSettings();
        string lastChecked = upd.LastCheckedUtc.HasValue
            ? $"Last checked {upd.LastCheckedUtc.Value.LocalDateTime:MMM d, yyyy 'at' h:mm tt}"
            : "Never checked";

        var avail = eng.AvailableUpdate;
        if (avail is not null)
        {
            UpdateStatusCaption.Text = $"Update v{avail.Version} is available · {lastChecked}.";
            ViewAvailableUpdateBtn.Content = $"View v{avail.Version} & update";
            ViewAvailableUpdateBtn.Visibility = Visibility.Visible;
        }
        else
        {
            string modeNote = upd.Frequency == UpdateCheckFrequency.Off
                ? "Automatic checks off (manual only)"
                : $"Checks stable GitHub Releases every {upd.GetEffectiveIntervalDays()} day{(upd.GetEffectiveIntervalDays() == 1 ? "" : "s")} · Skipped silently when offline";
            UpdateStatusCaption.Text = $"{lastChecked} · {modeNote}.";
            ViewAvailableUpdateBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnUpdateFrequencyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((UpdateFrequencyCombo.SelectedItem as ComboBoxItem)?.Tag is string tag
            && Enum.TryParse<UpdateCheckFrequency>(tag, out var freq))
        {
            var upd = AppController.Current.Settings.Updates ??= new UpdateSettings();
            upd.Frequency = freq;
            UpdateCustomDaysBox.Visibility = freq == UpdateCheckFrequency.Custom ? Visibility.Visible : Visibility.Collapsed;
            AppController.Current.Engine.SaveSettings();
            RefreshUpdateSectionStatus();
        }
    }

    private void OnUpdateCustomDaysChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppress || double.IsNaN(args.NewValue)) return;
        var upd = AppController.Current.Settings.Updates ??= new UpdateSettings();
        upd.CustomIntervalDays = Math.Clamp((int)Math.Round(args.NewValue), 1, 365);
        AppController.Current.Engine.SaveSettings();
        RefreshUpdateSectionStatus();
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates) return;
        _isCheckingUpdates = true;
        CheckUpdatesBtn.IsEnabled = false;
        CheckUpdatesSpinner.Visibility = Visibility.Visible;
        CheckUpdatesSpinner.IsActive = true;
        CheckUpdatesBtnText.Text = "Checking...";

        try
        {
            var outcome = await AppController.Current.Engine.CheckForUpdatesAsync(isManual: true);
            RefreshUpdateSectionStatus();

            switch (outcome.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when outcome.Update is not null:
                    SettingsInfoBar.IsOpen = false;
                    await AppController.Current.ShowUpdateDialogAsync(outcome.Update);
                    break;
                case UpdateCheckStatus.UpToDate:
                    SettingsInfoBar.Severity = InfoBarSeverity.Success;
                    SettingsInfoBar.Message = outcome.Message;
                    SettingsInfoBar.IsOpen = true;
                    break;
                case UpdateCheckStatus.OfflineSkipped:
                    SettingsInfoBar.Severity = InfoBarSeverity.Informational;
                    SettingsInfoBar.Message = outcome.Message;
                    SettingsInfoBar.IsOpen = true;
                    break;
                default:
                    SettingsInfoBar.Severity = InfoBarSeverity.Warning;
                    SettingsInfoBar.Message = string.IsNullOrWhiteSpace(outcome.Message)
                        ? "Couldn't check for updates right now. Try again later."
                        : outcome.Message;
                    SettingsInfoBar.IsOpen = true;
                    break;
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            CheckUpdatesSpinner.IsActive = false;
            CheckUpdatesSpinner.Visibility = Visibility.Collapsed;
            CheckUpdatesBtnText.Text = "Check for updates";
            CheckUpdatesBtn.IsEnabled = true;
            RefreshUpdateSectionStatus();
        }
    }

    private void OnViewAvailableUpdateClick(object sender, RoutedEventArgs e)
        => _ = AppController.Current.ShowUpdateDialogAsync();

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((ThemeCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<AppThemePreference>(tag, out var theme))
        {
            AppController.Current.Settings.Theme = theme;
            AppController.Current.Engine.SaveSettings();
            AppController.Current.ApplyThemeEverywhere();
        }
    }

    private void OnAccentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((AccentCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<AccentColorPreference>(tag, out var acc))
        {
            AppController.Current.Settings.Accent = acc;
            AppController.Current.Engine.SaveSettings();
            AppController.Current.ApplyThemeEverywhere();
        }
    }

    private void OnDensityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((DensityCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<UiDensityPreference>(tag, out var d))
        {
            AppController.Current.Settings.Density = d;
            AppController.Current.Engine.SaveSettings();
        }
    }

    private void OnMicaBackdropToggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.EnableMicaBackdrop = MicaBackdropToggle.IsOn;
        AppController.Current.Engine.SaveSettings();
        AppController.Current.ApplyBackdropEverywhere();
    }

    private void OnQuickControlsEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        bool enabled = QuickControlsEnabledToggle.IsOn;
        AppController.Current.Settings.EnableQuickControls = enabled;
        QuickWarmModeCombo.IsEnabled = enabled;
        AppController.Current.Engine.SaveSettings();
        AppController.Current.ApplyQuickControlsPreference();
    }

    private void OnQuickWarmModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((QuickWarmModeCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<QuickControlsWarmMode>(tag, out var mode))
        {
            AppController.Current.Settings.QuickControlsWarmMode = mode;
            AppController.Current.Engine.SaveSettings();
            AppController.Current.ApplyQuickControlsPreference();
        }
    }

    private void OnGamePolicyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if ((GamePolicyCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<GameModeActivationPolicy>(tag, out var pol))
        {
            AppController.Current.Settings.GameMode.ActivationPolicy = pol;
            AppController.Current.Engine.NotifySettingsMutated();
        }
    }

    private void OnGameFpsChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (GameFpsValText is not null) GameFpsValText.Text = $"{(int)GameFpsSlider.Value} FPS";
        if (_suppress) return;
        AppController.Current.Settings.GameMode.GameTargetFps = (int)GameFpsSlider.Value;
        AppController.Current.Engine.SaveSettings();
    }

    private void OnGameWhitelistLostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.GameMode.WhitelistedProcesses = GameWhitelistBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        AppController.Current.Engine.SaveSettings();
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var s = AppController.Current.Settings;
        s.EnableEcoQosWhenDisconnected = EcoQosToggle.IsOn;
        s.TrimMemoryInTray = TrimMemToggle.IsOn;
        s.BatterySaverFpsCap = BatteryCapToggle.IsOn;
        s.TurnOffOnSleepOrLock = SleepOffToggle.IsOn;
        s.TurnOffOnDisplaySleep = DisplaySleepOffToggle.IsOn;
        s.TurnOffOnLock = LockOffToggle.IsOn;
        s.TurnOffOnQuit = QuitOffToggle.IsOn;
        s.MinimizeToTrayOnClose = MinToTrayToggle.IsOn;
        s.RestoreLastStateOnStartup = RestoreStateToggle.IsOn;
        s.RecordHistoryEnabled = HistoryToggle.IsOn;
        if (!s.RecordHistoryEnabled) AppController.Current.Engine.ClearHistory();

        s.GameMode.PreferDxgiCapture = GameDxgiToggle.IsOn;
        s.GameMode.DirectReactCurve = GameDirectReactToggle.IsOn;
        s.GameMode.ThrottleBleDuringGames = GameThrottleBleToggle.IsOn;
        s.GameMode.PauseBleDuringGames = GamePauseBleToggle.IsOn;

        s.Comfort.SmoothColorTransitions = SmoothTransitionsToggle.IsOn;
        s.Comfort.FlashSofteningEnabled = FlashSoftenToggle.IsOn;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var s = AppController.Current.Settings;
        s.StartWithWindows = StartupToggle.IsOn;
        s.StartMinimizedToTray = StartMinToggle.IsOn;
        AppController.Current.Engine.SaveSettings();

        // When starting minimized to tray, launch the lightweight headless Supervisor directly
        // so Windows startup NEVER loads WinUI 3 / XAML / GPU!
        string hostExe = Path.Combine(AppContext.BaseDirectory, "LumenSync.Host.exe");
        string? uiExe = Environment.ProcessPath;
        if (s.StartMinimizedToTray && File.Exists(hostExe))
        {
            PowerEfficiencyManager.SetStartWithWindows(s.StartWithWindows, hostExe, startMinimized: false);
        }
        else if (!string.IsNullOrWhiteSpace(uiExe))
        {
            PowerEfficiencyManager.SetStartWithWindows(s.StartWithWindows, uiExe, s.StartMinimizedToTray);
        }
    }

    private void OnComfortSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (TransitionMsValText is not null) TransitionMsValText.Text = $"{(int)TransitionMsSlider.Value} ms";
        if (MaxBrightCapValText is not null) MaxBrightCapValText.Text = $"{(int)MaxBrightCapSlider.Value}%";
        if (MinGlowValText is not null) MinGlowValText.Text = $"{(int)MinGlowSlider.Value}%";
        if (MaxChangeValText is not null) MaxChangeValText.Text = $"{(int)MaxChangeSlider.Value} RGB/s";
        if (_suppress) return;
        var c = AppController.Current.Settings.Comfort;
        c.ColorTransitionMs = (int)TransitionMsSlider.Value;
        c.MaxBrightnessCeiling = (int)MaxBrightCapSlider.Value;
        c.MinimumAmbientGlow = (int)MinGlowSlider.Value;
        c.MaxChangePerSecond = MaxChangeSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnCs2Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        AppController.Current.Settings.Integrations.Cs2TelemetryEnabled = Cs2Toggle.IsOn;
        AppController.Current.Engine.SyncIntegrationsFromSettings();
    }

    private void OnCs2PortChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppress || double.IsNaN(args.NewValue)) return;
        AppController.Current.Settings.Integrations.Cs2TelemetryPort = Math.Clamp((int)args.NewValue, 1024, 65535);
        AppController.Current.Engine.SaveSettings();
    }

    private void OnExportCs2ConfigClick(object sender, RoutedEventArgs e)
    {
        string cfgText = AppController.Current.Engine.ExportCs2GsiConfig();
        string path = Path.Combine(SettingsStore.DataDirectory, "gamestate_integration_lumensync.cfg");
        File.WriteAllText(path, cfgText);
        SettingsInfoBar.Message = $"Exported CS2 GSI config to {path}. Copy into csgo/cfg/ to activate.";
        SettingsInfoBar.Severity = InfoBarSeverity.Success;
        SettingsInfoBar.IsOpen = true;
    }

    private void OnTestCs2CueClick(object sender, RoutedEventArgs e)
        => AppController.Current.Engine.HandleGameEvent("cs2", "kill");

    private void OnClearHistoryClick(object s, RoutedEventArgs e)
    {
        AppController.Current.Engine.ClearHistory();
        SettingsInfoBar.Message = "Local state history cleared.";
        SettingsInfoBar.Severity = InfoBarSeverity.Informational;
        SettingsInfoBar.IsOpen = true;
    }

    private void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        string json = SettingsStore.BuildPrivacyScrubbedDiagnostics(
            AppController.Current.Settings,
            AppController.Current.Engine.GetDeviceSnapshots(),
            AppController.Current.Engine.IsEcoQosActive);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string dir = Directory.Exists(downloads) ? downloads : SettingsStore.DataDirectory;
        string path = Path.Combine(dir, $"lumensync-report-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, json);
        SettingsInfoBar.Message = $"Privacy-scrubbed troubleshooting report saved to {path}";
        SettingsInfoBar.Severity = InfoBarSeverity.Success;
        SettingsInfoBar.IsOpen = true;
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.DataDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", SettingsStore.DataDirectory) { UseShellExecute = true });
    }

    private void OnQuitClick(object sender, RoutedEventArgs e) => _ = AppController.Current.QuitApplicationAsync();

    private static void SelectByTag(ComboBox cb, string tag)
    {
        foreach (ComboBoxItem i in cb.Items)
        {
            if (i.Tag?.ToString() == tag) { cb.SelectedItem = i; return; }
        }
    }
}
