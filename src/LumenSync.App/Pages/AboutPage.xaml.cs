using System.Diagnostics;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class AboutPage : Page
{
    private bool _isCompact;
    private bool _isCheckingUpdates;

    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            VersionBadgeText.Text = $"v{AppVersionInfo.CurrentVersion}";
            var eng = AppController.Current.Engine;
            RuntimeSummaryText.Text = $"• Runtime: .NET {Environment.Version.Major}.{Environment.Version.Minor} · OS Build {Environment.OSVersion.Version.Build} · {eng.ConnectedDeviceCount} device(s) connected";
            RefreshUpdateButtonState();
            eng.StateChanged += OnEngineStateChanged;
        };
        Unloaded += (_, _) =>
        {
            AppController.Current.Engine.StateChanged -= OnEngineStateChanged;
        };
    }

    private void OnEngineStateChanged()
    {
        DispatcherQueue.TryEnqueue(RefreshUpdateButtonState);
    }

    private void RefreshUpdateButtonState()
    {
        if (_isCheckingUpdates) return;
        var avail = AppController.Current.Engine.AvailableUpdate;
        if (avail is not null)
        {
            AboutCheckUpdateText.Text = $"Update available (v{avail.Version})";
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out object styleObj) && styleObj is Style accentStyle)
            {
                AboutCheckUpdateBtn.Style = accentStyle;
            }
        }
        else
        {
            AboutCheckUpdateText.Text = "Check for updates";
            AboutCheckUpdateBtn.Style = null;
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_isCheckingUpdates) return;

        var existing = AppController.Current.Engine.AvailableUpdate;
        if (existing is not null)
        {
            await AppController.Current.ShowUpdateDialogAsync(existing);
            RefreshUpdateButtonState();
            return;
        }

        _isCheckingUpdates = true;
        AboutCheckUpdateBtn.IsEnabled = false;
        AboutUpdateSpinner.Visibility = Visibility.Visible;
        AboutUpdateSpinner.IsActive = true;
        AboutCheckUpdateText.Text = "Checking...";

        try
        {
            var outcome = await AppController.Current.Engine.CheckForUpdatesAsync(isManual: true);
            switch (outcome.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when outcome.Update is not null:
                    AboutInfoBar.IsOpen = false;
                    await AppController.Current.ShowUpdateDialogAsync(outcome.Update);
                    break;
                case UpdateCheckStatus.UpToDate:
                    AboutInfoBar.Severity = InfoBarSeverity.Success;
                    AboutInfoBar.Message = outcome.Message;
                    AboutInfoBar.IsOpen = true;
                    break;
                case UpdateCheckStatus.OfflineSkipped:
                    AboutInfoBar.Severity = InfoBarSeverity.Informational;
                    AboutInfoBar.Message = outcome.Message;
                    AboutInfoBar.IsOpen = true;
                    break;
                default:
                    AboutInfoBar.Severity = InfoBarSeverity.Warning;
                    AboutInfoBar.Message = string.IsNullOrWhiteSpace(outcome.Message)
                        ? "Couldn't check for updates right now. Try again later."
                        : outcome.Message;
                    AboutInfoBar.IsOpen = true;
                    break;
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            AboutUpdateSpinner.IsActive = false;
            AboutUpdateSpinner.Visibility = Visibility.Collapsed;
            AboutCheckUpdateBtn.IsEnabled = true;
            RefreshUpdateButtonState();
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 820;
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
            BrandActionsCol.Width = new GridLength(0);
            Grid.SetRow(BrandActionsPanel, 1);
            Grid.SetColumn(BrandActionsPanel, 0);
            Grid.SetColumnSpan(BrandActionsPanel, 2);
            BrandActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;

            ArchSecondCol.Width = new GridLength(0);
            Grid.SetRow(SupportedHardwareCard, 1);
            Grid.SetColumn(SupportedHardwareCard, 0);

            ShortcutsSecondCol.Width = new GridLength(0);
            Grid.SetRow(PrivacyCard, 1);
            Grid.SetColumn(PrivacyCard, 0);
        }
        else
        {
            BrandActionsCol.Width = GridLength.Auto;
            Grid.SetRow(BrandActionsPanel, 0);
            Grid.SetColumn(BrandActionsPanel, 2);
            Grid.SetColumnSpan(BrandActionsPanel, 1);
            BrandActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;

            ArchSecondCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(SupportedHardwareCard, 0);
            Grid.SetColumn(SupportedHardwareCard, 1);

            ShortcutsSecondCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(PrivacyCard, 0);
            Grid.SetColumn(PrivacyCard, 1);
        }
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.DataDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", SettingsStore.DataDirectory) { UseShellExecute = true });
    }

    private void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        var eng = AppController.Current.Engine;
        string json = SettingsStore.BuildPrivacyScrubbedDiagnostics(eng.Settings, eng.GetDeviceSnapshots(), eng.IsEcoQosActive);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string dir = Directory.Exists(downloads) ? downloads : SettingsStore.DataDirectory;
        string path = Path.Combine(dir, $"lumensync-report-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, json);
        AboutInfoBar.Message = $"Privacy-scrubbed diagnostics saved to {path}";
        AboutInfoBar.IsOpen = true;
    }
}
