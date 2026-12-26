using LumenSync.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LumenSync.App;

public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;
    private AppController? _controller;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenSync");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(
                Path.Combine(logDir, "crash.log"),
                $"[{DateTimeOffset.Now:O}] {e.Message}\r\n{e.Exception}\r\n\r\n");
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(true, @"Local\LumenSync_SingleInstance_Mutex", out bool isNewInstance);
        if (!isNewInstance)
        {
            // Wake the already-running tray instance and bring its window to the front!
            LumenSync.Hardware.System.NativeWin32TrayHost.TrySignalExistingInstanceToShow();
            Exit();
            return;
        }

        bool launchedMinimized = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _controller = new AppController(DispatcherQueue.GetForCurrentThread());
        // Manual launch opens the window; --minimized (used by Start with Windows) starts silently in the tray
        _ = RunStartupSafeAsync(launchedMinimized);
    }

    private async Task RunStartupSafeAsync(bool startMinimized)
    {
        try
        {
            await _controller!.InitializeAsync(startMinimized);
        }
        catch (Exception ex)
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenSync");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "crash.log"),
                    $"[{DateTimeOffset.Now:O}] Startup error: {ex}\r\n\r\n");
            }
            catch { }
        }
    }
}
