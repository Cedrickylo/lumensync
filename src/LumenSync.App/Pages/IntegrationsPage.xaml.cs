using LumenSync.App.Services;
using LumenSync.Core.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumenSync.App.Pages;

public sealed partial class IntegrationsPage : Page
{
    private bool _suppress = true;

    public IntegrationsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadUi();
    }

    private void LoadUi()
    {
        _suppress = true;
        var cfg = AppController.Current.Settings.Integrations;
        LocalApiToggle.IsOn = cfg.LocalApiEnabled;
        LocalApiCaptureToggle.IsOn = cfg.LocalApiAllowCapture;
        LocalApiPortBox.Value = cfg.LocalApiPort;
        LocalApiTokenBox.Text = string.IsNullOrWhiteSpace(cfg.LocalApiToken) ? "(Generated when enabled)" : cfg.LocalApiToken;

        PhoneRemoteToggle.IsOn = cfg.PhoneRemoteEnabled;
        PhonePortBox.Value = cfg.PhoneRemotePort;
        UpdatePairingLabel();

        Cs2Toggle.IsOn = cfg.Cs2TelemetryEnabled;
        Cs2PortBox.Value = cfg.Cs2TelemetryPort;

        RebuildPluginsList();
        _suppress = false;
    }

    private void UpdatePairingLabel()
    {
        var host = AppController.Current.Integrations;
        PairingStatusText.Text = host.ActivePairingCode is not null
            ? $"Pairing Code (5 min expiry): {host.ActivePairingCode} · Paired devices: {host.PairedPhoneCount}"
            : $"Paired devices: {host.PairedPhoneCount}";
    }

    private void RebuildPluginsList()
    {
        PluginsPanel.Children.Clear();
        var plugins = AppController.Current.Engine.LoadedPlugins;
        if (plugins.Count == 0)
        {
            PluginsPanel.Children.Add(new TextBlock
            {
                Text = $"No plugin manifests found in {SettingsStore.PluginsDirectory}",
                Style = (Style)Application.Current.Resources["MutedCaptionStyle"]
            });
            return;
        }

        foreach (var plugin in plugins)
        {
            var row = new Grid();
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = $"{plugin.Name} v{plugin.Version}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            info.Children.Add(new TextBlock { Text = plugin.Description, Style = (Style)Application.Current.Resources["MutedCaptionStyle"] });

            var toggle = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Right, IsOn = plugin.EnabledForSession, OnContent = "Enabled (Session)", OffContent = "Disabled" };
            toggle.Toggled += (_, _) => plugin.EnabledForSession = toggle.IsOn;

            row.Children.Add(info);
            row.Children.Add(toggle);
            PluginsPanel.Children.Add(row);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true) Frame.GoBack();
    }

    private void OnIntegrationChanged(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        var cfg = AppController.Current.Settings.Integrations;
        cfg.LocalApiEnabled = LocalApiToggle.IsOn;
        cfg.LocalApiAllowCapture = LocalApiCaptureToggle.IsOn;
        cfg.PhoneRemoteEnabled = PhoneRemoteToggle.IsOn;
        cfg.Cs2TelemetryEnabled = Cs2Toggle.IsOn;
        AppController.Current.Engine.SaveSettings();
        AppController.Current.Integrations.SyncListenersFromSettings();
        LoadUi();
    }

    private void OnPortChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_suppress || double.IsNaN(args.NewValue)) return;
        var cfg = AppController.Current.Settings.Integrations;
        if (!double.IsNaN(LocalApiPortBox.Value)) cfg.LocalApiPort = Math.Clamp((int)LocalApiPortBox.Value, 1024, 65535);
        if (!double.IsNaN(PhonePortBox.Value)) cfg.PhoneRemotePort = Math.Clamp((int)PhonePortBox.Value, 1024, 65535);
        if (!double.IsNaN(Cs2PortBox.Value)) cfg.Cs2TelemetryPort = Math.Clamp((int)Cs2PortBox.Value, 1024, 65535);
        AppController.Current.Engine.SaveSettings();
    }

    private void OnGeneratePairingCodeClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.Integrations.GeneratePhonePairingCode();
        UpdatePairingLabel();
    }

    private void OnRevokePairingsClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.Integrations.RevokeAllPhonePairings();
        UpdatePairingLabel();
    }

    private void OnExportCs2ConfigClick(object sender, RoutedEventArgs e)
    {
        string cfgText = AppController.Current.Integrations.ExportCs2GsiConfig();
        string path = Path.Combine(SettingsStore.DataDirectory, "gamestate_integration_lumensync.cfg");
        File.WriteAllText(path, cfgText);
        IntInfoBar.Message = $"Exported CS2 GSI config to {path}. Copy into csgo/cfg/ to activate.";
        IntInfoBar.Severity = InfoBarSeverity.Success;
        IntInfoBar.IsOpen = true;
    }

    private void OnTestCs2CueClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.HandleGameEvent("cs2", "kill");
    }

    private void OnReloadPluginsClick(object sender, RoutedEventArgs e)
    {
        AppController.Current.Engine.LoadDeclarativePlugins();
        RebuildPluginsList();
    }
}
