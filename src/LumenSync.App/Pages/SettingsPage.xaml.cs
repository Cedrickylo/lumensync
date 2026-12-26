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

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadSettings();
    }

    private void LoadSettings()
    {
        _suppress = true;
        var s = AppController.Current.Settings;

        SelectByTag(ThemeCombo, s.Theme.ToString());
        SelectByTag(AccentCombo, s.Accent.ToString());
        SelectByTag(DensityCombo, s.Density.ToString());

        SelectByTag(GamePolicyCombo, s.GameMode.ActivationPolicy.ToString());
        GameDxgiToggle.IsOn = s.GameMode.PreferDxgiCapture;
        GameDirectReactToggle.IsOn = s.GameMode.DirectReactCurve;
        GameThrottleBleToggle.IsOn = s.GameMode.ThrottleBleDuringGames;
        GamePauseBleToggle.IsOn = s.GameMode.PauseBleDuringGames;
        GameFpsSlider.Value = s.GameMode.GameTargetFps;
        GameWhitelistBox.Text = string.Join(", ", s.GameMode.WhitelistedProcesses);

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
        HistoryToggle.IsOn = s.RecordHistoryEnabled;

        SmoothTransitionsToggle.IsOn = s.Comfort.SmoothColorTransitions;
        TransitionMsSlider.Value = Math.Clamp(s.Comfort.ColorTransitionMs, 120, 1200);
        MaxBrightCapSlider.Value = s.Comfort.MaxBrightnessCeiling;
        MinGlowSlider.Value = s.Comfort.MinimumAmbientGlow;
        FlashSoftenToggle.IsOn = s.Comfort.FlashSofteningEnabled;
        MaxChangeSlider.Value = s.Comfort.MaxChangePerSecond;

        EcoStatusBadge.Text = PowerEfficiencyManager.IsEcoQosActive
            ? "Status: Efficiency Mode Active (EcoQoS)"
            : "Status: Standard Performance";

        _suppress = false;
    }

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

        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
            PowerEfficiencyManager.SetStartWithWindows(s.StartWithWindows, exe, s.StartMinimizedToTray);
    }

    private void OnComfortSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppress) return;
        var c = AppController.Current.Settings.Comfort;
        c.ColorTransitionMs = (int)TransitionMsSlider.Value;
        c.MaxBrightnessCeiling = (int)MaxBrightCapSlider.Value;
        c.MinimumAmbientGlow = (int)MinGlowSlider.Value;
        c.MaxChangePerSecond = MaxChangeSlider.Value;
        AppController.Current.Engine.NotifySettingsMutated();
    }

    private void OnOpenIntegrationsClick(object s, RoutedEventArgs e) => AppController.Current.NavigateToSubPage(typeof(IntegrationsPage), "Integrations");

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
            PowerEfficiencyManager.IsEcoQosActive);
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
