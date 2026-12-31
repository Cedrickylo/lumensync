using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime;
using System.Text.Json;
using LumenSync.App.Services;
using LumenSync.Core.Engine;
using LumenSync.Core.Ipc;

namespace LumenSync.App;

/// <summary>
/// Custom WinUI 3 entry point enabling true multi-process zero-footprint tray startup:
/// - <c>LumenSync.exe --minimized</c> starts <c>LumenSync.Host.exe --supervisor</c> and exits BEFORE
///   WinUI 3, XAML, DirectComposition, or GPU resources are ever initialized (0 MB UI RAM / 0% GPU).
/// - Normal / <c>--quick</c> launches ensure the Supervisor + Engine processes are running, signal an
///   existing UI instance via Named Pipe if already open, or start the isolated WinUI 3 UI client.
/// </summary>
public static class Program
{
    private static Mutex? s_uiSingleInstanceMutex;
    private static RemoteEngineClient? s_prewarmedEngine;

    internal static bool LaunchQuickControlsOnly { get; private set; }
    internal static bool LaunchQuickControlsPrewarm { get; private set; }
    internal static bool LaunchShowUpdateDialog { get; private set; }

    internal static RemoteEngineClient? TakePrewarmedEngine()
        => Interlocked.Exchange(ref s_prewarmedEngine, null);

    [STAThread]
    private static void Main(string[] args)
    {
        bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool startQuick = args.Any(a => a.Equals("--quick", StringComparison.OrdinalIgnoreCase));
        bool startQuickPrewarm = args.Any(a => a.Equals("--quick-prewarm", StringComparison.OrdinalIgnoreCase));
        bool startShowUpdate = args.Any(a => a.Equals("--show-update", StringComparison.OrdinalIgnoreCase));

        // Always ensure the fault-isolated Tray Supervisor + Headless Engine processes are running
        EnsureSupervisorProcessRunning();

        // Start-with-Windows minimized launch: Supervisor + Engine handle everything in tray -> exit immediately!
        if (startMinimized)
        {
            return;
        }

        s_uiSingleInstanceMutex = new Mutex(true, IpcEndpoints.UiMutexName, out bool isNewUiInstance);
        if (!isNewUiInstance)
        {
            // Prewarm request is a no-op if a UI process is already running
            if (startQuickPrewarm) return;

            // Activate the already-running UI process cleanly via Named Pipe
            string action = startShowUpdate ? "ShowUpdate" : (startQuick ? "ToggleQuick" : "ShowMain");
            TrySignalExistingUi(action);
            return;
        }

        LaunchQuickControlsOnly = startQuick;
        LaunchQuickControlsPrewarm = startQuickPrewarm;
        LaunchShowUpdateDialog = startShowUpdate;

        // Enable .NET Multicore JIT (parallel background JIT on startup; 0 MB idle RAM when closed)
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDirectory);
            ProfileOptimization.SetProfileRoot(SettingsStore.DataDirectory);
            ProfileOptimization.StartProfile((startQuick || startQuickPrewarm) ? "ui-quick.jitprofile" : "ui-main.jitprofile");
        }
        catch { }

        // Load settings & connect to Engine IPC in parallel while WinUI 3 bootstraps (~250-400ms overlap)
        var prewarmed = new RemoteEngineClient();
        prewarmed.BeginConnect();
        s_prewarmedEngine = prewarmed;

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Xaml.Application.Start(p =>
            {
                var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                    Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
        }
        finally
        {
            try { s_uiSingleInstanceMutex?.ReleaseMutex(); } catch { }
            s_uiSingleInstanceMutex?.Dispose();
        }
    }

    internal static void EnsureSupervisorProcessRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(IpcEndpoints.SupervisorMutexName, out var existing))
            {
                existing.Dispose();
                return;
            }

            string hostExe = Path.Combine(AppContext.BaseDirectory, "LumenSync.Host.exe");
            if (!File.Exists(hostExe)) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = hostExe,
                Arguments = "--supervisor",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("UI/Launcher", $"Failed to start LumenSync.Host.exe: {ex.Message}");
        }
    }

    private static void TrySignalExistingUi(string action)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", IpcEndpoints.UiPipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pipe.Connect(600);
            using var writeLock = new SemaphoreSlim(1, 1);
            var env = new IpcEnvelope
            {
                Kind = IpcMessageKind.Event,
                Method = "UiCommand",
                PayloadJson = JsonSerializer.Serialize(new IpcUiActivationCommand { Action = action, AnchorToTray = true }, LumenSyncCompactJsonContext.Default.IpcUiActivationCommand)
            };
            IpcFrameCodec.WriteEnvelopeAsync(pipe, env, writeLock).GetAwaiter().GetResult();
        }
        catch { }
    }
}
