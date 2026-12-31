using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Icons;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;

namespace LumenSync.Host;

/// <summary>
/// Ultra-lightweight pure Win32 Tray &amp; Watchdog Supervisor process (<c>LumenSync.Host.exe --supervisor</c>).
/// - Zero WinUI 3, zero XAML, zero D3D11/DXGI, zero WASAPI, zero BLE GATT.
/// - Runs permanently in Windows Efficiency Mode (EcoQoS) at ~3-6 MB RAM and 0% CPU/GPU.
/// - Supervises the headless Engine process via OS wait handles (0% polling) and automatically
///   restarts it with exponential backoff if it crashes, keeping the tray icon and UI alive.
/// - Spawns or activates the isolated WinUI 3 UI (<c>LumenSync.exe</c>) strictly on demand.
/// </summary>
internal static partial class SupervisorProcess
{
    private const uint WM_QUIT = 0x0012;
    private static readonly global::System.Threading.Lock s_trayCacheLock = new();
    private static IpcTrayUpdateDto s_cachedTray = new()
    {
        State = TrayVisualState.Disconnected,
        Tooltip = "LumenSync · Starting...",
        StatusHeader = "LumenSync · Starting..."
    };

    private static NativeWin32TrayHost? s_tray;
    private static uint s_uiThreadId;
    private static volatile bool s_quitting;
    private static NamedPipeClientStream? s_enginePipe;
    private static readonly SemaphoreSlim s_pipeWriteLock = new(1, 1);
    private static long s_nextReqId;
    private static readonly RestartBackoffPolicy s_engineBackoff = new(new[] { 200, 600, 1500, 3000, 5000 }, healthyResetSeconds: 30.0);
    private static string s_lastHotkeySig = string.Empty;

    public static int Run(string[] args)
    {
        using var singleInstance = new Mutex(true, IpcEndpoints.SupervisorMutexName, out bool isNew);
        if (!isNew)
        {
            return 0;
        }

        s_uiThreadId = GetCurrentThreadId();
        string iconDir = Path.Combine(SettingsStore.DataDirectory, "icons");

        // Load initial theme/scenes cheaply so the tray menu & hotkeys work immediately even while Engine boots
        bool prewarmQuickOnBoot = false;
        try
        {
            var initialSettings = SettingsStore.LoadOrCreate();
            prewarmQuickOnBoot = initialSettings.EnableQuickControls && initialSettings.QuickControlsWarmMode == QuickControlsWarmMode.AlwaysWarm;
            lock (s_trayCacheLock)
            {
                s_cachedTray.Theme = initialSettings.Theme;
                s_cachedTray.Scenes = initialSettings.Scenes.ToList();
                s_cachedTray.QuickControlsEnabled = initialSettings.EnableQuickControls;
            }
        }
        catch { }

        using var tray = new NativeWin32TrayHost(iconDir);
        s_tray = tray;
        WireTrayEvents(tray);

        lock (s_trayCacheLock)
        {
            tray.SetQuickControlsEnabled(s_cachedTray.QuickControlsEnabled);
            tray.RefreshNativeMenuTheme(s_cachedTray.Theme);
            tray.SyncGlobalHotkeys(s_cachedTray.Scenes);
            s_lastHotkeySig = BuildHotkeySignature(s_cachedTray.Scenes);
        }

        // Start Windows 11 24H2+ Energy Saver monitoring so Supervisor & tray react immediately
        PowerEfficiencyManager.StartEnergySaverMonitoring(initialWaitMs: 100);
        PowerEfficiencyManager.EnergySaverChanged += OnEnergySaverChanged;

        // Permanent Efficiency Mode (EcoQoS) + initial working-set trim for near-zero idle RAM/CPU
        PowerEfficiencyManager.SetEfficiencyMode(
            true,
            dropPriorityToIdle: PowerEfficiencyManager.IsEnergySaverActive(),
            ignoreTimerResolution: true);
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            if (!s_quitting) PowerEfficiencyManager.TrimWorkingSet(compactLoh: true);
        });

        using var cts = new CancellationTokenSource();
        Task superviseTask = Task.Run(() => SuperviseEngineLoopAsync(cts.Token), cts.Token);

        // If user explicitly opted into AlwaysWarm, prewarm hidden Quick Controls after a 4s logon settle delay
        // (skipped while Windows Energy Saver is active to keep background footprint at 0 MB UI RAM)
        if (prewarmQuickOnBoot && !PowerEfficiencyManager.IsEnergySaverActive())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(4000, cts.Token).ConfigureAwait(false);
                    if (!s_quitting
                        && !cts.Token.IsCancellationRequested
                        && !PowerEfficiencyManager.IsEnergySaverActive()
                        && !IsUiProcessRunning())
                    {
                        string uiExe = Path.Combine(AppContext.BaseDirectory, "LumenSync.exe");
                        if (File.Exists(uiExe))
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = uiExe,
                                Arguments = "--quick-prewarm",
                                UseShellExecute = false
                            });
                        }
                    }
                }
                catch { }
            }, cts.Token);
        }

        // Pure Win32 message loop (0% CPU when idle, sleeps in kernel GetMessageW!)
        while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        s_quitting = true;
        PowerEfficiencyManager.EnergySaverChanged -= OnEnergySaverChanged;
        PowerEfficiencyManager.StopEnergySaverMonitoring();
        cts.Cancel();
        CloseEnginePipe();
        try { superviseTask.Wait(400); } catch { }
        s_tray = null;
        return 0;
    }

    private static void OnEnergySaverChanged(bool energySaverActive)
    {
        if (s_quitting) return;
        PowerEfficiencyManager.SetEfficiencyMode(
            true,
            dropPriorityToIdle: energySaverActive,
            ignoreTimerResolution: true);
        if (energySaverActive)
        {
            _ = Task.Run(() => { if (!s_quitting) PowerEfficiencyManager.TrimWorkingSet(compactLoh: false); });
        }
        _ = SendEngineFireAndForgetAsync("HandlePowerStatus", null);
        if (IsUiProcessRunning())
        {
            _ = TrySendUiPipeCommandAsync(new IpcUiActivationCommand { Action = "PowerStatusChanged" });
        }
    }

    private static void WireTrayEvents(NativeWin32TrayHost tray)
    {
        tray.MenuContextProvider = () =>
        {
            lock (s_trayCacheLock)
            {
                return new TrayMenuContext
                {
                    StatusHeader = s_cachedTray.StatusHeader,
                    AnyLightConnected = s_cachedTray.AnyLightConnected,
                    AnyLightOn = s_cachedTray.AnyLightOn,
                    EcoQosActive = s_cachedTray.EcoQosActive,
                    GameModeActive = s_cachedTray.GameModeActive,
                    ActiveMode = s_cachedTray.ActiveMode,
                    Scenes = s_cachedTray.Scenes,
                    QuickControlsEnabled = s_cachedTray.QuickControlsEnabled,
                    AvailableUpdateVersion = s_cachedTray.AvailableUpdateVersion
                };
            }
        };

        tray.OpenRequested += () => _ = ActivateOrLaunchUiAsync("ShowMain");
        tray.UpdateNotificationClicked += () => _ = ActivateOrLaunchUiAsync("ShowUpdate");
        tray.UpdateMenuRequested += () => _ = ActivateOrLaunchUiAsync("ShowUpdate");
        tray.QuickControlsRequested += () =>
        {
            bool quickEnabled;
            lock (s_trayCacheLock) quickEnabled = s_cachedTray.QuickControlsEnabled;
            _ = ActivateOrLaunchUiAsync(quickEnabled ? "ShowQuick" : "ShowMain", anchorToTray: true);
        };
        tray.QuickControlsToggleRequested += () =>
        {
            bool quickEnabled;
            lock (s_trayCacheLock) quickEnabled = s_cachedTray.QuickControlsEnabled;
            _ = ActivateOrLaunchUiAsync(quickEnabled ? "ToggleQuick" : "ShowMain", anchorToTray: true);
        };
        tray.ScanDevicesRequested += () =>
        {
            _ = SendEngineFireAndForgetAsync("RefreshUsb", JsonSerializer.Serialize(new IpcBoolValue { Value = false }, LumenSyncCompactJsonContext.Default.IpcBoolValue));
            _ = ActivateOrLaunchUiAsync("ShowMain");
        };

        tray.ToggleAllPowerRequested += () =>
        {
            bool anyOn;
            lock (s_trayCacheLock) anyOn = s_cachedTray.AnyLightOn;
            _ = SendEngineFireAndForgetAsync("SetAllPower", JsonSerializer.Serialize(new IpcPowerRequest { On = !anyOn }, LumenSyncCompactJsonContext.Default.IpcPowerRequest));
        };

        tray.ToggleGameModeRequested += () => _ = SendEngineFireAndForgetAsync("ToggleGameMode", null);
        tray.ModeSelected += mode => _ = SendEngineFireAndForgetAsync("SetAllMode", JsonSerializer.Serialize(new IpcModeRequest { Mode = mode }, LumenSyncCompactJsonContext.Default.IpcModeRequest));
        tray.SceneSelected += sceneId => _ = SendEngineFireAndForgetAsync("ApplyScene", JsonSerializer.Serialize(new IpcApplySceneRequest { SceneId = sceneId }, LumenSyncCompactJsonContext.Default.IpcApplySceneRequest));
        tray.UsbDevicesChanged += () => _ = SendEngineFireAndForgetAsync("HandleUsbHotPlug", null);
        tray.SleepChanged += sleeping => _ = SendEngineFireAndForgetAsync("HandleSleep", JsonSerializer.Serialize(new IpcBoolValue { Value = sleeping }, LumenSyncCompactJsonContext.Default.IpcBoolValue));
        tray.DisplaySleepChanged += off => _ = SendEngineFireAndForgetAsync("HandleDisplaySleep", JsonSerializer.Serialize(new IpcBoolValue { Value = off }, LumenSyncCompactJsonContext.Default.IpcBoolValue));
        tray.LockChanged += locked => _ = SendEngineFireAndForgetAsync("HandleLock", JsonSerializer.Serialize(new IpcBoolValue { Value = locked }, LumenSyncCompactJsonContext.Default.IpcBoolValue));
        tray.PowerStatusChanged += () =>
        {
            _ = SendEngineFireAndForgetAsync("HandlePowerStatus", null);
            if (IsUiProcessRunning())
            {
                _ = TrySendUiPipeCommandAsync(new IpcUiActivationCommand { Action = "PowerStatusChanged" });
            }
        };
        tray.SystemTimeChanged += () => _ = SendEngineFireAndForgetAsync("HandleTimeChanged", null);
        tray.ForegroundOrAppEvent += (hwnd, isLaunch) => _ = SendEngineFireAndForgetAsync(
            "HandleForegroundEvent",
            JsonSerializer.Serialize(new IpcForegroundEventRequest { Hwnd = hwnd.ToInt64(), IsLaunchOrFullscreen = isLaunch }, LumenSyncCompactJsonContext.Default.IpcForegroundEventRequest));

        tray.SystemThemeChanged += isDark =>
        {
            _ = TrySendUiPipeCommandAsync(new IpcUiActivationCommand { Action = "ApplyTheme" });
        };

        tray.QuitRequested += () => _ = RequestGracefulQuitAllAsync();
    }

    private static async Task SuperviseEngineLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !s_quitting)
        {
            Process? engineProc = null;
            long startedTicks = Stopwatch.GetTimestamp();

            try
            {
                // First check if an Engine process is ALREADY running (e.g., survived a Supervisor crash)
                bool connectedExisting = await TryConnectToEnginePipeAsync(timeoutMs: 350, ct).ConfigureAwait(false);
                if (!connectedExisting)
                {
                    engineProc = SpawnEngineProcess();
                    startedTicks = Stopwatch.GetTimestamp();
                    if (engineProc is null)
                    {
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }

                    // Connect to newly spawned Engine pipe (retries quickly until Engine accepts)
                    bool connected = false;
                    for (int attempt = 0; attempt < 40 && !ct.IsCancellationRequested && !engineProc.HasExited; attempt++)
                    {
                        if (await TryConnectToEnginePipeAsync(timeoutMs: 250, ct).ConfigureAwait(false))
                        {
                            connected = true;
                            break;
                        }
                        await Task.Delay(75, ct).ConfigureAwait(false);
                    }

                    if (!connected)
                    {
                        try { if (!engineProc.HasExited) engineProc.Kill(); } catch { }
                    }
                }

                if (s_enginePipe is { IsConnected: true })
                {
                    // Register as supervisor and receive initial tray state
                    await RegisterSupervisorWithEngineAsync(ct).ConfigureAwait(false);

                    // Trim working set shortly after (re)connecting so Supervisor stays ~5 MB in tray
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(2000, ct).ConfigureAwait(false);
                            if (!s_quitting) PowerEfficiencyManager.TrimWorkingSet(compactLoh: true);
                        }
                        catch { }
                    }, ct);

                    // Pump server-pushed events until Engine disconnects or quits (0% CPU async read!)
                    await ReadEngineEventsLoopAsync(ct).ConfigureAwait(false);
                }

                if (engineProc is not null && !engineProc.HasExited && !s_quitting)
                {
                    await engineProc.WaitForExitAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                SettingsStore.AppendCrashLog("Supervisor", $"Engine supervision loop error: {ex.Message}");
            }
            finally
            {
                CloseEnginePipe();
                engineProc?.Dispose();
            }

            if (s_quitting || ct.IsCancellationRequested) break;

            // Unexpected Engine exit -> recover seamlessly with bounded backoff!
            double uptimeSec = Stopwatch.GetElapsedTime(startedTicks).TotalSeconds;
            int delayMs = s_engineBackoff.RecordCrashAndGetDelayMs(uptimeSec);
            SettingsStore.AppendCrashLog("Supervisor", $"Engine process exited unexpectedly after {uptimeSec:0.1}s — restarting (#{s_engineBackoff.TotalRestarts}) in {delayMs}ms.");

            lock (s_trayCacheLock)
            {
                s_cachedTray.State = TrayVisualState.Disconnected;
                s_cachedTray.Tooltip = "LumenSync · Recovering engine...";
                s_cachedTray.StatusHeader = "LumenSync · Recovering engine...";
                s_cachedTray.AnyLightConnected = false;
                s_cachedTray.AnyLightOn = false;
            }
            try { s_tray?.UpdateVisualState(TrayVisualState.Disconnected, "LumenSync · Recovering engine..."); } catch { }

            try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static Process? SpawnEngineProcess()
    {
        try
        {
            string? hostExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(hostExe) || !File.Exists(hostExe)) return null;
            return Process.Start(new ProcessStartInfo
            {
                FileName = hostExe,
                Arguments = $"--engine --supervisor-pid {Environment.ProcessId}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("Supervisor", $"Failed to launch engine process: {ex.Message}");
            return null;
        }
    }

    private static async Task<bool> TryConnectToEnginePipeAsync(int timeoutMs, CancellationToken ct)
    {
        CloseEnginePipe();
        var pipe = new NamedPipeClientStream(".", IpcEndpoints.EnginePipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
            s_enginePipe = pipe;
            return true;
        }
        catch
        {
            pipe.Dispose();
            return false;
        }
    }

    private static void CloseEnginePipe()
    {
        var old = Interlocked.Exchange(ref s_enginePipe, null);
        try { old?.Dispose(); } catch { }
    }

    private static async Task RegisterSupervisorWithEngineAsync(CancellationToken ct)
    {
        var pipe = s_enginePipe;
        if (pipe is null || !pipe.IsConnected) return;

        var reg = new IpcRegisterClientRequest
        {
            Role = "supervisor",
            ProcessId = Environment.ProcessId,
            SubscribePreviews = false
        };
        var env = new IpcEnvelope
        {
            Kind = IpcMessageKind.Request,
            Id = Interlocked.Increment(ref s_nextReqId),
            Method = "RegisterClient",
            PayloadJson = JsonSerializer.Serialize(reg, LumenSyncCompactJsonContext.Default.IpcRegisterClientRequest)
        };
        await IpcFrameCodec.WriteEnvelopeAsync(pipe, env, s_pipeWriteLock, ct).ConfigureAwait(false);
    }

    private static async Task ReadEngineEventsLoopAsync(CancellationToken ct)
    {
        var pipe = s_enginePipe;
        if (pipe is null) return;

        while (!ct.IsCancellationRequested && pipe.IsConnected)
        {
            var msg = await IpcFrameCodec.ReadEnvelopeAsync(pipe, ct).ConfigureAwait(false);
            if (msg is null) break;

            if (msg.Method == "QuitRequested")
            {
                s_quitting = true;
                PostThreadMessageW(s_uiThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                break;
            }

            if (msg.Method == "ShowUpdateNotification" && !string.IsNullOrWhiteSpace(msg.PayloadJson))
            {
                var info = JsonSerializer.Deserialize(msg.PayloadJson, LumenSyncCompactJsonContext.Default.AvailableUpdateInfo);
                if (info is not null && !string.IsNullOrWhiteSpace(info.Version))
                {
                    s_tray?.ShowUpdateNotification(
                        $"LumenSync v{info.Version} is available",
                        "Click to view release notes and update automatically.");
                }
            }

            if ((msg.Method == "TrayUpdate" || msg.Method == "RegisterClient") && !string.IsNullOrWhiteSpace(msg.PayloadJson))
            {
                var dto = JsonSerializer.Deserialize(msg.PayloadJson, LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
                if (dto is not null)
                {
                    ApplyTrayUpdate(dto);
                }
            }
        }
    }

    private static void ApplyTrayUpdate(IpcTrayUpdateDto dto)
    {
        bool themeChanged;
        bool hotkeysChanged;
        string newSig = BuildHotkeySignature(dto.Scenes);

        lock (s_trayCacheLock)
        {
            themeChanged = s_cachedTray.Theme != dto.Theme;
            hotkeysChanged = !string.Equals(s_lastHotkeySig, newSig, StringComparison.Ordinal);
            s_lastHotkeySig = newSig;
            s_cachedTray = dto;
        }

        var tray = s_tray;
        if (tray is null) return;

        try
        {
            tray.SetQuickControlsEnabled(dto.QuickControlsEnabled);
            tray.SetAppEventMonitoringEnabled(dto.AppEventMonitoringEnabled);
            tray.UpdateVisualState(dto.State, dto.Tooltip);
            if (themeChanged)
            {
                tray.RefreshNativeMenuTheme(dto.Theme);
            }
            if (hotkeysChanged)
            {
                // Note: RegisterHotKey requires the message-window thread; Win32 tray handles menu/theme safely
                // and hotkeys are synchronized via Settings on reload as well.
                tray.SyncGlobalHotkeys(dto.Scenes);
            }
        }
        catch { }
    }

    private static string BuildHotkeySignature(IReadOnlyList<ScenePreset> scenes)
    {
        if (scenes.Count == 0) return string.Empty;
        return string.Join("|", scenes.Where(s => !string.IsNullOrWhiteSpace(s.GlobalHotkey)).Select(s => $"{s.Id}:{s.GlobalHotkey}"));
    }

    private static async Task SendEngineFireAndForgetAsync(string method, string? payloadJson)
    {
        var pipe = s_enginePipe;
        if (pipe is null || !pipe.IsConnected) return;
        try
        {
            var env = new IpcEnvelope
            {
                Kind = IpcMessageKind.Request,
                Id = Interlocked.Increment(ref s_nextReqId),
                Method = method,
                PayloadJson = payloadJson
            };
            await IpcFrameCodec.WriteEnvelopeAsync(pipe, env, s_pipeWriteLock).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task RequestGracefulQuitAllAsync()
    {
        if (s_quitting) return;
        s_quitting = true;

        // Tell UI to close if open, and tell Engine to save settings + turn off lights + exit
        _ = TrySendUiPipeCommandAsync(new IpcUiActivationCommand { Action = "Quit" });
        await SendEngineFireAndForgetAsync("RequestQuit", null).ConfigureAwait(false);
        await Task.Delay(220).ConfigureAwait(false);
        PostThreadMessageW(s_uiThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private static async Task ActivateOrLaunchUiAsync(string action, bool anchorToTray = true)
    {
        // Wake Engine out of EcoQoS/IDLE priority immediately in parallel so UI IPC handshake is instant (<1ms)
        _ = SendEngineFireAndForgetAsync("WakeUi", null);

        var cmd = new IpcUiActivationCommand { Action = action, AnchorToTray = anchorToTray };

        // Fast mutex check (~0.02ms) avoids a dead 120ms Named Pipe timeout on every cold launch!
        if (IsUiProcessRunning())
        {
            if (await TrySendUiPipeCommandAsync(cmd, timeoutMs: 60).ConfigureAwait(false))
            {
                return;
            }

            // UI process may be mid-startup (mutex held, pipe not listening yet): retry briefly while alive
            for (int attempt = 0; attempt < 12 && IsUiProcessRunning(); attempt++)
            {
                await Task.Delay(40).ConfigureAwait(false);
                if (await TrySendUiPipeCommandAsync(cmd, timeoutMs: 60).ConfigureAwait(false))
                {
                    return;
                }
            }

            // If UI is still alive after retries, do not spawn a duplicate process
            if (IsUiProcessRunning()) return;
        }

        // Cold path: launch on-demand WinUI 3 UI process (LumenSync.exe) immediately
        try
        {
            string uiExe = Path.Combine(AppContext.BaseDirectory, "LumenSync.exe");
            if (!File.Exists(uiExe)) return;

            string uiArgs = action switch
            {
                "ShowQuick" or "ToggleQuick" => "--quick",
                "ShowUpdate" => "--show-update",
                _ => string.Empty
            };
            Process.Start(new ProcessStartInfo
            {
                FileName = uiExe,
                Arguments = uiArgs,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("Supervisor", $"Failed to launch UI process: {ex.Message}");
        }
    }

    private static bool IsUiProcessRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(IpcEndpoints.UiMutexName, out var existing))
            {
                existing.Dispose();
                return true;
            }
        }
        catch { }
        return false;
    }

    private static async Task<bool> TrySendUiPipeCommandAsync(IpcUiActivationCommand cmd, int timeoutMs = 120)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", IpcEndpoints.UiPipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeoutMs).ConfigureAwait(false);
            using var lockObj = new SemaphoreSlim(1, 1);
            var env = new IpcEnvelope
            {
                Kind = IpcMessageKind.Event,
                Method = "UiCommand",
                PayloadJson = JsonSerializer.Serialize(cmd, LumenSyncCompactJsonContext.Default.IpcUiActivationCommand)
            };
            await IpcFrameCodec.WriteEnvelopeAsync(pipe, env, lockObj).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    #region Minimal Win32 Message Loop P/Invoke
    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref MSG lpMsg);

    [LibraryImport("user32.dll")]
    private static partial IntPtr DispatchMessageW(ref MSG lpMsg);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    #endregion
}
