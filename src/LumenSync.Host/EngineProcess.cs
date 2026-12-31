using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Icons;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;
using LumenSync.Hardware.Engine;
using LumenSync.Hardware.System;

namespace LumenSync.Host;

/// <summary>
/// Headless lighting engine process (<c>LumenSync.Host.exe --engine</c>).
/// Hosts <see cref="LumenSyncEngine"/>, USB HID + BLE GATT transports, CS2 GSI integration,
/// on-demand isolated Capture worker supervision, and a zero-polling Named Pipe IPC server
/// for both the Tray Supervisor and the on-demand WinUI 3 UI client.
/// </summary>
internal static class EngineProcess
{
    private sealed class ConnectedClient : IDisposable
    {
        public required NamedPipeServerStream Pipe { get; init; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public string Role { get; set; } = "ui";
        public int ProcessId { get; set; }
        public bool SubscribePreviews { get; set; }

        public void Dispose()
        {
            try { Pipe.Dispose(); } catch { }
            WriteLock.Dispose();
        }
    }

    private static readonly ConcurrentDictionary<long, ConnectedClient> _clients = new();
    private static long _nextClientId;
    private static volatile bool _isQuitting;
    private static int _stateBroadcastQueued;
    private static int _trayBroadcastQueued;
    private static int _watchedSupervisorPid;
    private static CancellationTokenSource? _supervisorWatchCts;
    private static CancellationTokenSource? _wakeUiFallbackCts;

    public static async Task<int> RunAsync(string[] args)
    {
        using var singleInstance = new Mutex(true, IpcEndpoints.EngineMutexName, out bool isNew);
        if (!isNew)
        {
            return 0;
        }

        int initialSupervisorPid = Program.ParseIntArg(args, "--supervisor-pid", 0);
        using var shutdownCts = new CancellationTokenSource();

        PowerEfficiencyManager.StartEnergySaverMonitoring(initialWaitMs: 100);

        var settings = SettingsStore.LoadOrCreate();
        await using var engine = new LumenSyncEngine(settings);

        Action<bool> onEnergySaverChanged = _ => engine.HandlePowerStatusChanged();
        PowerEfficiencyManager.EnergySaverChanged += onEnergySaverChanged;

        engine.StateChanged += () => ScheduleStateBroadcast(engine);
        engine.TrayVisualStateChanged += (_, _) => ScheduleTrayBroadcast(engine);
        engine.AppEventMonitoringChanged += _ => ScheduleTrayBroadcast(engine);
        engine.UpdateNotificationRequested += info =>
        {
            string json = JsonSerializer.Serialize(info, LumenSyncCompactJsonContext.Default.AvailableUpdateInfo);
            _ = BroadcastEventAsync("ShowUpdateNotification", json, roleFilter: "supervisor");
        };
        engine.PreviewUpdated += snaps => BroadcastPreviewBatch(snaps);
        engine.QuitRequested += () =>
        {
            _isQuitting = true;
            _ = Task.Run(async () =>
            {
                await BroadcastEventAsync("QuitRequested", null).ConfigureAwait(false);
                await Task.Delay(120).ConfigureAwait(false);
                shutdownCts.Cancel();
            });
        };

        // Start Named Pipe server immediately so Supervisor and UI can connect while USB/BLE initialize
        Task acceptTask = AcceptClientsLoopAsync(engine, shutdownCts.Token);

        if (initialSupervisorPid > 0)
        {
            WatchSupervisorPid(initialSupervisorPid, shutdownCts.Token);
        }

        await engine.StartAsync().ConfigureAwait(false);
        ScheduleStateBroadcast(engine);
        ScheduleTrayBroadcast(engine);

        try
        {
            await Task.Delay(Timeout.Infinite, shutdownCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }

        _isQuitting = true;
        PowerEfficiencyManager.EnergySaverChanged -= onEnergySaverChanged;
        PowerEfficiencyManager.StopEnergySaverMonitoring();
        _supervisorWatchCts?.Cancel();
        _supervisorWatchCts?.Dispose();
        var oldWake = Interlocked.Exchange(ref _wakeUiFallbackCts, null);
        try { oldWake?.Cancel(); } catch { }
        oldWake?.Dispose();

        foreach (var kv in _clients)
        {
            kv.Value.Dispose();
        }
        _clients.Clear();

        try { await acceptTask.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false); } catch { }
        return 0;
    }

    private static void ScheduleWakeUiEcoQosFallback(LumenSyncEngine engine, CancellationToken shutdownCt)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCt);
        var prev = Interlocked.Exchange(ref _wakeUiFallbackCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_isQuitting && !engine.IsAnyUiVisible)
                {
                    engine.RefreshPowerEfficiencyState();
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    private static void WatchSupervisorPid(int pid, CancellationToken shutdownCt)
    {
        if (pid <= 0 || pid == Volatile.Read(ref _watchedSupervisorPid)) return;
        Volatile.Write(ref _watchedSupervisorPid, pid);

        _supervisorWatchCts?.Cancel();
        _supervisorWatchCts?.Dispose();
        _supervisorWatchCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCt);
        var ct = _supervisorWatchCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch { }

            if (_isQuitting || ct.IsCancellationRequested) return;

            // Brief grace wait in case a replacement supervisor is already launching
            try { await Task.Delay(450, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            if (_isQuitting || ct.IsCancellationRequested) return;

            if (!IsMutexHeld(IpcEndpoints.SupervisorMutexName))
            {
                SettingsStore.AppendCrashLog("Engine", $"Supervisor (pid={pid}) exited unexpectedly — respawning tray supervisor.");
                TrySpawnSupervisor();
            }
        }, ct);
    }

    private static bool IsMutexHeld(string name)
    {
        try
        {
            if (Mutex.TryOpenExisting(name, out var existing))
            {
                existing.Dispose();
                return true;
            }
        }
        catch { }
        return false;
    }

    private static void TrySpawnSupervisor()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--supervisor",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
    }

    private static async Task AcceptClientsLoopAsync(LumenSyncEngine engine, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    IpcEndpoints.EnginePipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);

                long id = Interlocked.Increment(ref _nextClientId);
                var client = new ConnectedClient { Pipe = pipe };
                _clients[id] = client;
                pipe = null; // Owned by client now

                _ = Task.Run(() => ServeClientAsync(id, client, engine, ct), ct);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                SettingsStore.AppendCrashLog("Engine/IPC", $"Pipe accept error: {ex.Message}");
                try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private static async Task ServeClientAsync(long clientId, ConnectedClient client, LumenSyncEngine engine, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && client.Pipe.IsConnected)
            {
                var req = await IpcFrameCodec.ReadEnvelopeAsync(client.Pipe, ct).ConfigureAwait(false);
                if (req is null) break;
                if (req.Kind != IpcMessageKind.Request) continue;

                var resp = await DispatchRequestAsync(client, engine, req, ct).ConfigureAwait(false);
                await IpcFrameCodec.WriteEnvelopeAsync(client.Pipe, resp, client.WriteLock, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("Engine/IPC", $"Client {clientId} ({client.Role}) error: {ex.Message}");
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            bool wasUi = string.Equals(client.Role, "ui", StringComparison.OrdinalIgnoreCase);
            client.Dispose();

            // If all UI clients closed or crashed, immediately disable UI previews & allow EcoQoS + RAM trim!
            if (wasUi && !_clients.Values.Any(c => string.Equals(c.Role, "ui", StringComparison.OrdinalIgnoreCase)))
            {
                engine.SetMainWindowVisibility(false);
                engine.SetQuickControlsVisibility(false);
            }
        }
    }

    private static async Task<IpcEnvelope> DispatchRequestAsync(ConnectedClient client, LumenSyncEngine engine, IpcEnvelope req, CancellationToken ct)
    {
        try
        {
            string? payloadJson = null;

            switch (req.Method)
            {
                case "Ping":
                    payloadJson = JsonSerializer.Serialize(new IpcIntValue { Value = Environment.ProcessId }, LumenSyncCompactJsonContext.Default.IpcIntValue);
                    break;

                case "WakeUi":
                    // Immediately leave EcoQoS + IDLE priority unless Energy Saver is active,
                    // with a 3s fallback re-evaluation so a failed/cancelled UI launch never strands Engine out of EcoQoS.
                    if (PowerEfficiencyManager.IsEnergySaverActive())
                        PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
                    else
                        PowerEfficiencyManager.SetEfficiencyMode(false, dropPriorityToIdle: false, ignoreTimerResolution: true);
                    ScheduleWakeUiEcoQosFallback(engine, ct);
                    break;

                case "RegisterClient":
                    {
                        var reg = Deserialize<IpcRegisterClientRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcRegisterClientRequest);
                        if (reg is not null)
                        {
                            client.Role = string.IsNullOrWhiteSpace(reg.Role) ? "ui" : reg.Role;
                            client.ProcessId = reg.ProcessId;
                            client.SubscribePreviews = reg.SubscribePreviews;
                            if (string.Equals(client.Role, "supervisor", StringComparison.OrdinalIgnoreCase) && reg.ProcessId > 0)
                            {
                                WatchSupervisorPid(reg.ProcessId, ct);
                            }
                        }
                        if (string.Equals(client.Role, "supervisor", StringComparison.OrdinalIgnoreCase))
                        {
                            payloadJson = JsonSerializer.Serialize(engine.BuildTrayUpdateDto(), LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
                        }
                        else
                        {
                            if (PowerEfficiencyManager.IsEnergySaverActive())
                                PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
                            else
                                PowerEfficiencyManager.SetEfficiencyMode(false, dropPriorityToIdle: false, ignoreTimerResolution: true);
                            ScheduleWakeUiEcoQosFallback(engine, ct);
                            payloadJson = JsonSerializer.Serialize(engine.BuildStateSnapshotDto(), LumenSyncCompactJsonContext.Default.IpcEngineStateDto);
                        }
                        break;
                    }

                case "GetFullState":
                    payloadJson = JsonSerializer.Serialize(engine.BuildStateSnapshotDto(), LumenSyncCompactJsonContext.Default.IpcEngineStateDto);
                    break;

                case "GetTrayState":
                    payloadJson = JsonSerializer.Serialize(engine.BuildTrayUpdateDto(), LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
                    break;

                case "PushSettings":
                    {
                        var r = Deserialize<IpcPushSettingsRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcPushSettingsRequest);
                        if (r is not null)
                        {
                            engine.ApplyExternalSettings(r.Settings, r.ApplyRender, r.DebounceSave, r.SyncIntegrations);
                        }
                        break;
                    }

                case "SetAllPower":
                    {
                        var r = Deserialize<IpcPowerRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcPowerRequest);
                        if (r is not null) await engine.SetAllPowerAsync(r.On, r.Immediate).ConfigureAwait(false);
                        break;
                    }

                case "SetDevicePower":
                    {
                        var r = Deserialize<IpcPowerRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcPowerRequest);
                        if (r?.DeviceId is not null) await engine.SetDevicePowerAsync(r.DeviceId, r.On).ConfigureAwait(false);
                        break;
                    }

                case "SetDeviceMode":
                    {
                        var r = Deserialize<IpcModeRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcModeRequest);
                        if (r?.DeviceId is not null) await engine.SetDeviceModeAsync(r.DeviceId, r.Mode).ConfigureAwait(false);
                        break;
                    }

                case "SetAllMode":
                    {
                        var r = Deserialize<IpcModeRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcModeRequest);
                        if (r is not null) await engine.SetAllModeAsync(r.Mode).ConfigureAwait(false);
                        break;
                    }

                case "ApplyScene":
                    {
                        var r = Deserialize<IpcApplySceneRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcApplySceneRequest);
                        if (r is not null) await engine.ApplySceneAsync(r.SceneId, r.TargetDeviceId, r.AllowCaptureModes).ConfigureAwait(false);
                        break;
                    }

                case "RefreshUsb":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        await engine.RefreshUsbDevicesAsync(r?.Value == true).ConfigureAwait(false);
                        break;
                    }

                case "HandleUsbHotPlug":
                    await engine.HandleUsbHotPlugAsync().ConfigureAwait(false);
                    break;

                case "ScanBle":
                    {
                        var r = Deserialize<IpcIntValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcIntValue);
                        var found = await engine.ScanBleDevicesAsync(r?.Value ?? 5, ct).ConfigureAwait(false);
                        payloadJson = JsonSerializer.Serialize(new IpcDiscoveredDeviceList { Devices = found }, LumenSyncCompactJsonContext.Default.IpcDiscoveredDeviceList);
                        break;
                    }

                case "ConnectBle":
                    {
                        var dev = Deserialize<DiscoveredLightDevice>(req.PayloadJson, LumenSyncCompactJsonContext.Default.DiscoveredLightDevice);
                        bool ok = await engine.ConnectBleDeviceAsync(dev, ct).ConfigureAwait(false);
                        payloadJson = JsonSerializer.Serialize(new IpcBoolValue { Value = ok }, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        break;
                    }

                case "DisconnectDevice":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (r?.Value is not null) await engine.DisconnectDeviceAsync(r.Value).ConfigureAwait(false);
                        break;
                    }

                case "RemoveSavedDevice":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (r?.Value is not null) await engine.RemoveSavedDeviceAsync(r.Value).ConfigureAwait(false);
                        break;
                    }

                case "AutoDetectRobobloq":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        var res = r?.Value is not null
                            ? await engine.AutoDetectRobobloqHardwareAsync(r.Value).ConfigureAwait(false)
                            : (false, 65, StripSidesCoverage.ThreeSidesArch);
                        payloadJson = JsonSerializer.Serialize(new IpcAutoDetectResult
                        {
                            Detected = res.Item1,
                            LedCount = res.Item2,
                            SuggestedSides = res.Item3
                        }, LumenSyncCompactJsonContext.Default.IpcAutoDetectResult);
                        break;
                    }

                case "StartCalibration":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (r?.Value is not null) engine.StartStripCalibration(r.Value);
                        break;
                    }

                case "HighlightCalLed":
                    {
                        var r = Deserialize<IpcCalibrationLedRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcCalibrationLedRequest);
                        if (r is not null) await engine.HighlightCalibrationLedAsync(r.DeviceId, r.LedIndex, r.TotalLeds, r.Direction, r.Offset).ConfigureAwait(false);
                        break;
                    }

                case "HighlightCalSides":
                    {
                        var r = Deserialize<IpcCalibrationLedRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcCalibrationLedRequest);
                        if (r is not null) await engine.HighlightCalibrationSidesPreviewAsync(r.DeviceId, r.TotalLeds, r.Sides, r.Direction, r.Offset).ConfigureAwait(false);
                        break;
                    }

                case "EndCalibration":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        await engine.EndStripCalibrationAsync(r?.Value ?? true).ConfigureAwait(false);
                        break;
                    }

                case "SendPinOrderTest":
                    {
                        var r = Deserialize<IpcPinOrderTestRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcPinOrderTestRequest);
                        bool ok = r is not null && await engine.SendPinOrderTestColorAsync(r.DeviceId, new RgbColor(r.R, r.G, r.B)).ConfigureAwait(false);
                        payloadJson = JsonSerializer.Serialize(new IpcBoolValue { Value = ok }, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        break;
                    }

                case "ReleaseHandoff":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        string? path = r?.Value is not null ? await engine.ReleaseDeviceForHandoffAsync(r.Value).ConfigureAwait(false) : null;
                        payloadJson = JsonSerializer.Serialize(new IpcStringValue { Value = path }, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        break;
                    }

                case "ReclaimHandoff":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (r?.Value is not null) await engine.ReclaimReleasedDeviceAsync(r.Value).ConfigureAwait(false);
                        break;
                    }

                case "EnsureDefaultGroup":
                    {
                        var grp = engine.EnsureDefaultSyncGroup();
                        payloadJson = JsonSerializer.Serialize(grp, LumenSyncCompactJsonContext.Default.SyncGroupConfig);
                        break;
                    }

                case "SetSyncGroup":
                    {
                        var r = Deserialize<IpcSyncGroupAssignRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcSyncGroupAssignRequest);
                        if (r is not null) engine.SetDeviceSyncGroup(r.DeviceId, r.SyncGroupId);
                        break;
                    }

                case "SetGroupOffset":
                    {
                        var r = Deserialize<IpcGroupOffsetRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcGroupOffsetRequest);
                        if (r is not null) engine.SetDeviceGroupSyncOffset(r.DeviceId, r.OffsetMs, r.DebounceSave);
                        break;
                    }

                case "CreateSyncGroup":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        var grp = engine.CreateSyncGroup(r?.Value ?? string.Empty);
                        payloadJson = JsonSerializer.Serialize(grp, LumenSyncCompactJsonContext.Default.SyncGroupConfig);
                        break;
                    }

                case "DeleteSyncGroup":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (r?.Value is not null) engine.DeleteSyncGroup(r.Value);
                        break;
                    }

                case "ResetNightlight":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        engine.ResetNightlightTimer(r?.Value);
                        break;
                    }

                case "TriggerCue":
                    {
                        var r = Deserialize<IpcTriggerCueRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcTriggerCueRequest);
                        if (r is not null) engine.TriggerTemporaryCue(new RgbColor(r.R, r.G, r.B), r.DurationMs, r.Zone, r.Reason);
                        break;
                    }

                case "ClearHistory":
                    engine.ClearHistory();
                    break;

                case "StartRec":
                    {
                        var r = Deserialize<IpcIntValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcIntValue);
                        engine.StartSequenceRecording(r?.Value ?? 65);
                        break;
                    }

                case "StopRec":
                    {
                        string? path = engine.StopAndSaveSequenceRecording();
                        payloadJson = JsonSerializer.Serialize(new IpcStringValue { Value = path }, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        break;
                    }

                case "ListSeq":
                    {
                        var files = engine.ListSavedSequenceFiles();
                        payloadJson = JsonSerializer.Serialize(new IpcStringListValue { Items = files }, LumenSyncCompactJsonContext.Default.IpcStringListValue);
                        break;
                    }

                case "StartFocus":
                    {
                        var r = Deserialize<IpcFocusTimerRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcFocusTimerRequest);
                        if (r is not null) engine.StartFocusTimer(r.FocusMinutes, r.BreakMinutes);
                        break;
                    }

                case "StopFocus":
                    engine.StopFocusTimer();
                    break;

                case "GameEvent":
                    {
                        var r = Deserialize<IpcGameEventRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcGameEventRequest);
                        if (r is not null) engine.HandleGameEvent(r.Game, r.EventName);
                        break;
                    }

                case "ToggleGameMode":
                    engine.ToggleManualGameMode();
                    break;

                case "NotifyManualBright":
                    engine.NotifyManualBrightnessEdit();
                    break;

                case "ResumeAls":
                    engine.ResumeAmbientSensor();
                    break;

                case "SetUiVis":
                    {
                        var r = Deserialize<IpcUiVisibilityRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcUiVisibilityRequest);
                        if (r is not null)
                        {
                            if (r.IsMainWindow) engine.SetMainWindowVisibility(r.Visible);
                            else engine.SetQuickControlsVisibility(r.Visible);
                        }
                        break;
                    }

                case "SetLastNavTag":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (!string.IsNullOrWhiteSpace(r?.Value)) engine.LastMainNavTag = r.Value;
                        break;
                    }

                case "TrimMem":
                    engine.RequestBackgroundMemoryTrim();
                    break;

                case "SyncIntegrations":
                    engine.SyncIntegrationsFromSettings();
                    break;

                case "ExportCs2Config":
                    {
                        string cfg = engine.ExportCs2GsiConfig();
                        payloadJson = JsonSerializer.Serialize(new IpcStringValue { Value = cfg }, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        break;
                    }

                case "CheckForUpdates":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        var outcome = await engine.CheckForUpdatesAsync(r?.Value ?? true, ct).ConfigureAwait(false);
                        payloadJson = JsonSerializer.Serialize(outcome, LumenSyncCompactJsonContext.Default.UpdateCheckOutcome);
                        break;
                    }

                case "SkipUpdateVersion":
                    {
                        var r = Deserialize<IpcStringValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue);
                        if (!string.IsNullOrWhiteSpace(r?.Value)) engine.SkipUpdateVersion(r.Value);
                        break;
                    }

                case "DismissUpdateBanner":
                    engine.DismissAvailableUpdateBanner();
                    break;

                case "HandleSleep":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        if (r is not null) engine.HandleSystemSleep(r.Value);
                        break;
                    }

                case "HandleDisplaySleep":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        if (r is not null) engine.HandleDisplaySleep(r.Value);
                        break;
                    }

                case "HandleLock":
                    {
                        var r = Deserialize<IpcBoolValue>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue);
                        if (r is not null) engine.HandleSessionLock(r.Value);
                        break;
                    }

                case "HandlePowerStatus":
                    PowerEfficiencyManager.InvalidatePowerStatusCache();
                    engine.HandlePowerStatusChanged();
                    break;

                case "HandleTimeChanged":
                    engine.HandleSystemTimeChanged();
                    break;

                case "HandleForegroundEvent":
                    {
                        var r = Deserialize<IpcForegroundEventRequest>(req.PayloadJson, LumenSyncCompactJsonContext.Default.IpcForegroundEventRequest);
                        if (r is not null) engine.HandleForegroundOrAppEvent(new IntPtr(r.Hwnd), r.IsLaunchOrFullscreen);
                        break;
                    }

                case "RequestQuit":
                    _ = engine.RequestQuitAsync();
                    break;

                default:
                    return new IpcEnvelope { Kind = IpcMessageKind.Response, Id = req.Id, Method = req.Method, Error = $"Unknown IPC method: {req.Method}" };
            }

            return new IpcEnvelope
            {
                Kind = IpcMessageKind.Response,
                Id = req.Id,
                Method = req.Method,
                PayloadJson = payloadJson
            };
        }
        catch (Exception ex)
        {
            return new IpcEnvelope
            {
                Kind = IpcMessageKind.Response,
                Id = req.Id,
                Method = req.Method,
                Error = ex.Message
            };
        }
    }

    private static void ScheduleStateBroadcast(LumenSyncEngine engine)
    {
        if (_isQuitting || _clients.IsEmpty) return;
        ScheduleTrayBroadcast(engine);

        if (!_clients.Values.Any(c => string.Equals(c.Role, "ui", StringComparison.OrdinalIgnoreCase))) return;
        if (Interlocked.Exchange(ref _stateBroadcastQueued, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(20).ConfigureAwait(false);
            Interlocked.Exchange(ref _stateBroadcastQueued, 0);
            if (_isQuitting) return;

            var dto = engine.BuildStateSnapshotDto();
            string json = JsonSerializer.Serialize(dto, LumenSyncCompactJsonContext.Default.IpcEngineStateDto);
            await BroadcastEventAsync("StateChanged", json, roleFilter: "ui").ConfigureAwait(false);
        });
    }

    private static void ScheduleTrayBroadcast(LumenSyncEngine engine)
    {
        if (_isQuitting || _clients.IsEmpty) return;
        if (!_clients.Values.Any(c => string.Equals(c.Role, "supervisor", StringComparison.OrdinalIgnoreCase))) return;
        if (Interlocked.Exchange(ref _trayBroadcastQueued, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(25).ConfigureAwait(false);
            Interlocked.Exchange(ref _trayBroadcastQueued, 0);
            if (_isQuitting) return;

            var dto = engine.BuildTrayUpdateDto();
            string json = JsonSerializer.Serialize(dto, LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
            await BroadcastEventAsync("TrayUpdate", json, roleFilter: "supervisor").ConfigureAwait(false);
        });
    }

    private static void BroadcastPreviewBatch(IReadOnlyList<LightDeviceSnapshot> snaps)
    {
        if (_isQuitting || _clients.IsEmpty) return;
        bool hasPreviewSubscriber = false;
        foreach (var c in _clients.Values)
        {
            if (c.SubscribePreviews && c.Pipe.IsConnected)
            {
                hasPreviewSubscriber = true;
                break;
            }
        }
        if (!hasPreviewSubscriber) return;

        var batch = new IpcPreviewBatchDto { Items = new List<IpcDevicePreviewItem>(snaps.Count) };
        for (int i = 0; i < snaps.Count; i++)
        {
            var s = snaps[i];
            batch.Items.Add(new IpcDevicePreviewItem
            {
                Id = s.Id,
                Fps = s.FramesPerSecond,
                PackedRgb = IpcFrameCodec.PackRgb(s.CurrentPreviewColors)
            });
        }

        string json = JsonSerializer.Serialize(batch, LumenSyncCompactJsonContext.Default.IpcPreviewBatchDto);
        _ = BroadcastEventAsync("PreviewUpdated", json, previewSubscribersOnly: true);
    }

    private static async Task BroadcastEventAsync(string method, string? payloadJson, string? roleFilter = null, bool previewSubscribersOnly = false)
    {
        var env = new IpcEnvelope
        {
            Kind = IpcMessageKind.Event,
            Method = method,
            PayloadJson = payloadJson
        };

        foreach (var kv in _clients)
        {
            var client = kv.Value;
            if (!client.Pipe.IsConnected) continue;
            if (roleFilter is not null && !string.Equals(client.Role, roleFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (previewSubscribersOnly && !client.SubscribePreviews) continue;

            try
            {
                await IpcFrameCodec.WriteEnvelopeAsync(client.Pipe, env, client.WriteLock).ConfigureAwait(false);
            }
            catch
            {
                // Disconnected client cleaned up by ServeClientAsync
            }
        }
    }

    private static T? Deserialize<T>(string? json, global::System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        return JsonSerializer.Deserialize(json, typeInfo);
    }
}
