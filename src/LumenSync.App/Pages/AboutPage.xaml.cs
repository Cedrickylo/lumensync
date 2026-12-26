using System.Diagnostics;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Hardware.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class AboutPage : Page
{
    private bool _isCompact;

    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout();
            var eng = AppController.Current.Engine;
            RuntimeSummaryText.Text = $"• Runtime: .NET {Environment.Version.Major}.{Environment.Version.Minor} · OS Build {Environment.OSVersion.Version.Build} · {eng.ConnectedDeviceCount} device(s) connected";
        };
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 720;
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
        string json = SettingsStore.BuildPrivacyScrubbedDiagnostics(eng.Settings, eng.GetDeviceSnapshots(), PowerEfficiencyManager.IsEcoQosActive);
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string dir = Directory.Exists(downloads) ? downloads : SettingsStore.DataDirectory;
        string path = Path.Combine(dir, $"lumensync-report-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, json);
        AboutInfoBar.Message = $"Privacy-scrubbed diagnostics saved to {path}";
        AboutInfoBar.IsOpen = true;
    }
}
