using LumenSync.App.Services;
using LumenSync.Core.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LumenSync.App;

public partial class App : Application
{
    private AppController? _controller;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        SettingsStore.AppendCrashLog("UI", $"{e.Message}\r\n{e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _controller = new AppController(DispatcherQueue.GetForCurrentThread());
        _ = RunStartupSafeAsync(Program.LaunchQuickControlsOnly, Program.LaunchQuickControlsPrewarm, Program.LaunchShowUpdateDialog);
    }

    private async Task RunStartupSafeAsync(bool startQuickOnly, bool startQuickPrewarm, bool showUpdateDialog)
    {
        try
        {
            await _controller!.InitializeAsync(startQuickOnly, startQuickPrewarm, showUpdateDialog);
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("UI", $"Startup error: {ex}");
        }
    }
}
