using System.Diagnostics;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Hardware.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            var eng = AppController.Current.Engine;
            RuntimeSummaryText.Text = $"• Runtime: .NET {Environment.Version.Major}.{Environment.Version.Minor} · OS Build {Environment.OSVersion.Version.Build} · {eng.ConnectedDeviceCount} device(s) connected";
        };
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
