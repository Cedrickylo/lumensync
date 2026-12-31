using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LumenSync.Core.Engine;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;

namespace LumenSync.App.Services;

/// <summary>
/// Out-of-process <see cref="ILumenSyncEngine"/> client running inside the WinUI 3 UI process.
/// Communicates with <c>LumenSync.Host.exe --engine</c> over a user-scoped Named Pipe and
/// automatically reconnects if the Engine restarts after a crash — keeping the UI alive and responsive.
/// </summary>
public sealed class RemoteEngineClient : ILumenSyncEngine
{
    private readonly global::System.Threading.Lock _stateLock = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<IpcEnvelope>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly TaskCompletionSource _initialConnectTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private NamedPipeClientStream? _pipe;
    private Task? _connectionLoopTask;
    private long _nextReqId;
    private long _lastLocalPushTicks;
    private int _settingsPushQueued;
    private bool _pendingPushApplyRender;
    private bool _pendingPushDebounceSave;
    private bool _pendingPushSyncIntegrations;
    private bool _everConnected;
    private bool _disposed;

    private List<LightDeviceSnapshot> _snapshots = new();
    private int _connectedDeviceCount;
    private bool _anyLightOn;
    private bool _isRecordingSequence;
    private double _recordingElapsedSeconds;
    private bool _hasHardwareLightSensor;
    private bool _isAlsManualOverridden;
    private double? _latestAmbientLux;
    private bool _isGameModeActive;
    private string? _activeGameProcess;
    private double _lastCpuPercent;
    private double _lastRamPercent;
    private string _activeCaptureBackend = "Idle";
    private bool _isCalibrating;
    private bool _isEcoQosActive;
    private volatile bool _isConnectedToEngine;
    private int _engineProcessId;
    private int _captureProcessId;
    private int _engineRestartCount;
    private int _captureRestartCount;
    private string _lastMainNavTag = "home";
    private AvailableUpdateInfo? _availableUpdate;
    private UpdateCheckStatus _lastUpdateCheckStatus = UpdateCheckStatus.None;
    private string _lastUpdateStatusMessage = string.Empty;
    private bool _desiredMainVisible;
    private bool _desiredQuickVisible;

    public AppSettings Settings { get; }
    public FocusTimerState FocusTimer { get; } = new();

    public int ConnectedDeviceCount => _connectedDeviceCount;
    public bool AnyLightOn => _anyLightOn;
    public bool IsRecordingSequence => _isRecordingSequence;
    public double RecordingElapsedSeconds => _recordingElapsedSeconds;
    public bool HasHardwareLightSensor => _hasHardwareLightSensor;
    public bool IsAlsManualOverridden => _isAlsManualOverridden;
    public double? LatestAmbientLux => _latestAmbientLux;
    public bool IsGameModeActive => _isGameModeActive;
    public string? ActiveGameProcess => _activeGameProcess;
    public double LastCpuPercent => _lastCpuPercent;
    public double LastRamPercent => _lastRamPercent;
    public string ActiveCaptureBackend => _activeCaptureBackend;
    public bool IsCalibrating => _isCalibrating;
    public bool IsEcoQosActive => _isEcoQosActive;
    public bool IsConnectedToEngine => _isConnectedToEngine;
    public int EngineProcessId => _engineProcessId;
    public int CaptureProcessId => _captureProcessId;
    public int EngineRestartCount => _engineRestartCount;
    public int CaptureRestartCount => _captureRestartCount;
    public AvailableUpdateInfo? AvailableUpdate
    {
        get { lock (_stateLock) return _availableUpdate?.Clone(); }
    }
    public UpdateCheckStatus LastUpdateCheckStatus => _lastUpdateCheckStatus;
    public string LastUpdateStatusMessage => _lastUpdateStatusMessage;

    public string LastMainNavTag
    {
        get => _lastMainNavTag;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || _lastMainNavTag == value) return;
            _lastMainNavTag = value;
            FireAndForget("SetLastNavTag", Serialize(new IpcStringValue { Value = value }, LumenSyncCompactJsonContext.Default.IpcStringValue));
        }
    }

    public event Action? StateChanged;
    public event Action<IReadOnlyList<LightDeviceSnapshot>>? PreviewUpdated;
    public event Action? QuitSignalReceived;

    public RemoteEngineClient()
    {
        // Load settings from disk immediately so first UI paint has instant themes/scenes/devices with zero blank flash
        Settings = SettingsStore.LoadOrCreate();
    }

    public void BeginConnect()
    {
        if (_connectionLoopTask is not null) return;
        _connectionLoopTask = Task.Run(() => ConnectionLoopAsync(_disposeCts.Token));
    }

    public Task StartAsync() => StartAsync(maxWaitMs: 80);

    public async Task StartAsync(int maxWaitMs)
    {
        BeginConnect();
        if (_initialConnectTcs.Task.IsCompleted) return;

        // Wait only briefly for initial live state sync (if prewarmed in Program.Main this is already done -> 0ms!)
        await Task.WhenAny(_initialConnectTcs.Task, Task.Delay(Math.Max(0, maxWaitMs))).ConfigureAwait(false);
    }

    private async Task ConnectionLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", IpcEndpoints.EnginePipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(800, ct).ConfigureAwait(false);
                _pipe = pipe;

                if (_everConnected)
                {
                    _engineRestartCount++;
                }
                _everConnected = true;
                _isConnectedToEngine = true;

                // Start reader task so RegisterClient response arrives cleanly
                Task readTask = Task.Run(() => ReadLoopAsync(pipe, ct), ct);

                var regResp = await SendRequestAsync(
                    "RegisterClient",
                    Serialize(new IpcRegisterClientRequest
                    {
                        Role = "ui",
                        ProcessId = Environment.ProcessId,
                        SubscribePreviews = true
                    }, LumenSyncCompactJsonContext.Default.IpcRegisterClientRequest),
                    timeoutMs: 3000,
                    ct).ConfigureAwait(false);

                if (regResp?.PayloadJson is not null)
                {
                    var state = JsonSerializer.Deserialize(regResp.PayloadJson, LumenSyncCompactJsonContext.Default.IpcEngineStateDto);
                    if (state is not null) ApplyStateDto(state, forceSettings: true);
                }

                // Re-send current UI window visibility flags after (re)connect
                if (_desiredMainVisible)
                {
                    FireAndForget("SetUiVis", Serialize(new IpcUiVisibilityRequest { IsMainWindow = true, Visible = true }, LumenSyncCompactJsonContext.Default.IpcUiVisibilityRequest));
                }
                if (_desiredQuickVisible)
                {
                    FireAndForget("SetUiVis", Serialize(new IpcUiVisibilityRequest { IsMainWindow = false, Visible = true }, LumenSyncCompactJsonContext.Default.IpcUiVisibilityRequest));
                }

                _initialConnectTcs.TrySetResult();
                StateChanged?.Invoke();

                await readTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Engine may be starting or recovering from a crash; ensure Supervisor is running
                EnsureSupervisorRunning();
            }
            finally
            {
                bool wasConnected = _isConnectedToEngine;
                _isConnectedToEngine = false;
                var old = Interlocked.Exchange(ref _pipe, null);
                try { old?.Dispose(); } catch { }
                FailAllPendingRequests();
                if (wasConnected && !ct.IsCancellationRequested)
                {
                    StateChanged?.Invoke();
                }
            }

            if (ct.IsCancellationRequested) break;
            try { await Task.Delay(250, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var env = await IpcFrameCodec.ReadEnvelopeAsync(pipe, ct).ConfigureAwait(false);
                if (env is null) break;

                if (env.Kind == IpcMessageKind.Response)
                {
                    if (_pending.TryRemove(env.Id, out var tcs))
                    {
                        tcs.TrySetResult(env);
                    }
                    continue;
                }

                if (env.Kind == IpcMessageKind.Event)
                {
                    HandleServerEvent(env);
                }
            }
        }
        catch { }
    }

    private void HandleServerEvent(IpcEnvelope env)
    {
        switch (env.Method)
        {
            case "StateChanged":
                if (!string.IsNullOrWhiteSpace(env.PayloadJson))
                {
                    var dto = JsonSerializer.Deserialize(env.PayloadJson, LumenSyncCompactJsonContext.Default.IpcEngineStateDto);
                    if (dto is not null)
                    {
                        ApplyStateDto(dto, forceSettings: false);
                        StateChanged?.Invoke();
                    }
                }
                break;

            case "PreviewUpdated":
                if (!string.IsNullOrWhiteSpace(env.PayloadJson))
                {
                    var batch = JsonSerializer.Deserialize(env.PayloadJson, LumenSyncCompactJsonContext.Default.IpcPreviewBatchDto);
                    if (batch is not null)
                    {
                        var updated = ApplyPreviewBatch(batch);
                        PreviewUpdated?.Invoke(updated);
                    }
                }
                break;

            case "QuitRequested":
                QuitSignalReceived?.Invoke();
                break;
        }
    }

    private void ApplyStateDto(IpcEngineStateDto dto, bool forceSettings)
    {
        lock (_stateLock)
        {
            // Avoid clobbering active local UI slider drags during the brief push roundtrip
            long lastPush = Volatile.Read(ref _lastLocalPushTicks);
            bool recentlyPushedFromUi = !forceSettings && lastPush > 0 && Stopwatch.GetElapsedTime(lastPush).TotalMilliseconds < 320.0;
            if (!recentlyPushedFromUi && dto.Settings is not null)
            {
                SettingsStore.CopySettingsInPlace(Settings, dto.Settings);
            }

            _snapshots = dto.Snapshots ?? new List<LightDeviceSnapshot>();
            FocusTimer.IsRunning = dto.FocusTimer.IsRunning;
            FocusTimer.IsBreakPhase = dto.FocusTimer.IsBreakPhase;
            FocusTimer.FocusMinutes = dto.FocusTimer.FocusMinutes;
            FocusTimer.BreakMinutes = dto.FocusTimer.BreakMinutes;
            FocusTimer.Remaining = dto.FocusTimer.Remaining;
            FocusTimer.FocusCueHex = dto.FocusTimer.FocusCueHex;
            FocusTimer.BreakCueHex = dto.FocusTimer.BreakCueHex;

            _connectedDeviceCount = dto.ConnectedDeviceCount;
            _anyLightOn = dto.AnyLightOn;
            _isRecordingSequence = dto.IsRecordingSequence;
            _recordingElapsedSeconds = dto.RecordingElapsedSeconds;
            _hasHardwareLightSensor = dto.HasHardwareLightSensor;
            _isAlsManualOverridden = dto.IsAlsManualOverridden;
            _latestAmbientLux = dto.LatestAmbientLux;
            _isGameModeActive = dto.IsGameModeActive;
            _activeGameProcess = dto.ActiveGameProcess;
            _lastCpuPercent = dto.LastCpuPercent;
            _lastRamPercent = dto.LastRamPercent;
            _activeCaptureBackend = dto.ActiveCaptureBackend;
            _isCalibrating = dto.IsCalibrating;
            _isEcoQosActive = dto.IsEcoQosActive;
            _engineProcessId = dto.EngineProcessId;
            _captureProcessId = dto.CaptureProcessId;
            _captureRestartCount = dto.CaptureRestartCount;
            if (!string.IsNullOrWhiteSpace(dto.LastMainNavTag))
            {
                _lastMainNavTag = dto.LastMainNavTag;
            }
            _availableUpdate = dto.AvailableUpdate?.Clone();
            _lastUpdateCheckStatus = dto.LastUpdateCheckStatus;
            _lastUpdateStatusMessage = dto.LastUpdateStatusMessage ?? string.Empty;
        }
    }

    private List<LightDeviceSnapshot> ApplyPreviewBatch(IpcPreviewBatchDto batch)
    {
        lock (_stateLock)
        {
            var result = new List<LightDeviceSnapshot>(_snapshots.Count);
            for (int i = 0; i < _snapshots.Count; i++)
            {
                var old = _snapshots[i];
                var match = batch.Items.FirstOrDefault(x => x.Id == old.Id);
                if (match is not null)
                {
                    var updated = new LightDeviceSnapshot
                    {
                        Id = old.Id,
                        Name = old.Name,
                        Transport = old.Transport,
                        Status = old.Status,
                        StatusMessage = old.StatusMessage,
                        PowerOn = old.PowerOn,
                        ReleasedForHandoff = old.ReleasedForHandoff,
                        Brightness = old.Brightness,
                        LedCount = old.LedCount,
                        Sides = old.Sides,
                        SyncGroupId = old.SyncGroupId,
                        GroupSyncOffsetMs = old.GroupSyncOffsetMs,
                        Mode = old.Mode,
                        FramesPerSecond = match.Fps,
                        Telemetry = old.Telemetry,
                        CurrentPreviewColors = IpcFrameCodec.UnpackRgb(match.PackedRgb)
                    };
                    _snapshots[i] = updated;
                    result.Add(updated);
                }
                else
                {
                    result.Add(old);
                }
            }
            return result;
        }
    }

    private void QueueSettingsPush(bool applyRender, bool debounceSave, bool syncIntegrations = false)
    {
        Volatile.Write(ref _lastLocalPushTicks, Stopwatch.GetTimestamp());
        lock (_stateLock)
        {
            _pendingPushApplyRender |= applyRender;
            _pendingPushSyncIntegrations |= syncIntegrations;
            _pendingPushDebounceSave = debounceSave && !_pendingPushSyncIntegrations;
        }

        if (Interlocked.Exchange(ref _settingsPushQueued, 1) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (debounceSave)
                {
                    await Task.Delay(32).ConfigureAwait(false);
                }

                IpcPushSettingsRequest req;
                lock (_stateLock)
                {
                    req = new IpcPushSettingsRequest
                    {
                        Settings = Settings,
                        ApplyRender = _pendingPushApplyRender,
                        DebounceSave = _pendingPushDebounceSave,
                        SyncIntegrations = _pendingPushSyncIntegrations
                    };
                    _pendingPushApplyRender = false;
                    _pendingPushDebounceSave = false;
                    _pendingPushSyncIntegrations = false;
                }

                string json = Serialize(req, LumenSyncCompactJsonContext.Default.IpcPushSettingsRequest);
                Interlocked.Exchange(ref _settingsPushQueued, 0);
                Volatile.Write(ref _lastLocalPushTicks, Stopwatch.GetTimestamp());
                await SendRequestAsync("PushSettings", json, timeoutMs: 2500).ConfigureAwait(false);
            }
            catch
            {
                Interlocked.Exchange(ref _settingsPushQueued, 0);
            }
        });
    }

    private async Task<IpcEnvelope?> SendRequestAsync(string method, string? payloadJson, int timeoutMs = 4000, CancellationToken ct = default)
    {
        var pipe = _pipe;
        if (pipe is null || !pipe.IsConnected) return null;

        long id = Interlocked.Increment(ref _nextReqId);
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            var env = new IpcEnvelope
            {
                Kind = IpcMessageKind.Request,
                Id = id,
                Method = method,
                PayloadJson = payloadJson
            };
            await IpcFrameCodec.WriteEnvelopeAsync(pipe, env, _writeLock, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            timeoutCts.CancelAfter(timeoutMs);
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            return null;
        }
    }

    private void FireAndForget(string method, string? payloadJson)
    {
        _ = SendRequestAsync(method, payloadJson, timeoutMs: 2000);
    }

    private void FailAllPendingRequests()
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetCanceled();
            }
        }
    }

    private static string Serialize<T>(T value, JsonTypeInfo<T> typeInfo)
        => JsonSerializer.Serialize(value, typeInfo);

    private static T? Deserialize<T>(string? json, JsonTypeInfo<T> typeInfo)
        => string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize(json, typeInfo);

    private static void EnsureSupervisorRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(IpcEndpoints.SupervisorMutexName, out var existing))
            {
                existing.Dispose();
                return;
            }
            string hostExe = Path.Combine(AppContext.BaseDirectory, "LumenSync.Host.exe");
            if (File.Exists(hostExe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = hostExe,
                    Arguments = "--supervisor",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
        }
        catch { }
    }

    #region ILumenSyncEngine Implementation
    public void SetMainWindowVisibility(bool visible)
    {
        _desiredMainVisible = visible;
        FireAndForget("SetUiVis", Serialize(new IpcUiVisibilityRequest { IsMainWindow = true, Visible = visible }, LumenSyncCompactJsonContext.Default.IpcUiVisibilityRequest));
    }

    public void SetQuickControlsVisibility(bool visible)
    {
        _desiredQuickVisible = visible;
        FireAndForget("SetUiVis", Serialize(new IpcUiVisibilityRequest { IsMainWindow = false, Visible = visible }, LumenSyncCompactJsonContext.Default.IpcUiVisibilityRequest));
    }

    public void RequestBackgroundMemoryTrim() => FireAndForget("TrimMem", null);
    public void ToggleManualGameMode() => FireAndForget("ToggleGameMode", null);
    public void NotifyManualBrightnessEdit() => FireAndForget("NotifyManualBright", null);
    public void ResumeAmbientSensor() => FireAndForget("ResumeAls", null);

    public async Task RefreshUsbDevicesAsync(bool isHotPlug = false)
        => await SendRequestAsync("RefreshUsb", Serialize(new IpcBoolValue { Value = isHotPlug }, LumenSyncCompactJsonContext.Default.IpcBoolValue), timeoutMs: 8000).ConfigureAwait(false);

    public async Task<(bool Detected, int LedCount, StripSidesCoverage SuggestedSides)> AutoDetectRobobloqHardwareAsync(string deviceId)
    {
        var resp = await SendRequestAsync("AutoDetectRobobloq", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue), timeoutMs: 6000).ConfigureAwait(false);
        var res = Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcAutoDetectResult);
        return res is not null ? (res.Detected, res.LedCount, res.SuggestedSides) : (false, 65, StripSidesCoverage.ThreeSidesArch);
    }

    public void StartStripCalibration(string deviceId)
        => FireAndForget("StartCalibration", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue));

    public async Task HighlightCalibrationLedAsync(string deviceId, int ledIndex, int totalLeds, StripDirection dir, int offset)
        => await SendRequestAsync("HighlightCalLed", Serialize(new IpcCalibrationLedRequest
        {
            DeviceId = deviceId, LedIndex = ledIndex, TotalLeds = totalLeds, Direction = dir, Offset = offset
        }, LumenSyncCompactJsonContext.Default.IpcCalibrationLedRequest)).ConfigureAwait(false);

    public async Task HighlightCalibrationSidesPreviewAsync(string deviceId, int totalLeds, StripSidesCoverage sides, StripDirection dir, int offset)
        => await SendRequestAsync("HighlightCalSides", Serialize(new IpcCalibrationLedRequest
        {
            DeviceId = deviceId, TotalLeds = totalLeds, Sides = sides, Direction = dir, Offset = offset
        }, LumenSyncCompactJsonContext.Default.IpcCalibrationLedRequest)).ConfigureAwait(false);

    public async Task EndStripCalibrationAsync(bool restoreLighting)
        => await SendRequestAsync("EndCalibration", Serialize(new IpcBoolValue { Value = restoreLighting }, LumenSyncCompactJsonContext.Default.IpcBoolValue)).ConfigureAwait(false);

    public async Task<bool> SendPinOrderTestColorAsync(string deviceId, RgbColor rawRgb)
    {
        var resp = await SendRequestAsync("SendPinOrderTest", Serialize(new IpcPinOrderTestRequest
        {
            DeviceId = deviceId, R = rawRgb.R, G = rawRgb.G, B = rawRgb.B
        }, LumenSyncCompactJsonContext.Default.IpcPinOrderTestRequest)).ConfigureAwait(false);
        return Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue)?.Value == true;
    }

    public async Task<string?> ReleaseDeviceForHandoffAsync(string deviceId)
    {
        var resp = await SendRequestAsync("ReleaseHandoff", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue), timeoutMs: 6000).ConfigureAwait(false);
        return Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue)?.Value;
    }

    public async Task ReclaimReleasedDeviceAsync(string deviceId)
        => await SendRequestAsync("ReclaimHandoff", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue), timeoutMs: 6000).ConfigureAwait(false);

    public async Task<List<DiscoveredLightDevice>> ScanBleDevicesAsync(int seconds = 5, CancellationToken ct = default)
    {
        var resp = await SendRequestAsync("ScanBle", Serialize(new IpcIntValue { Value = seconds }, LumenSyncCompactJsonContext.Default.IpcIntValue), timeoutMs: (seconds + 6) * 1000, ct).ConfigureAwait(false);
        return Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcDiscoveredDeviceList)?.Devices ?? new List<DiscoveredLightDevice>();
    }

    public async Task<bool> ConnectBleDeviceAsync(DiscoveredLightDevice discovered, CancellationToken ct = default)
    {
        var resp = await SendRequestAsync("ConnectBle", Serialize(discovered, LumenSyncCompactJsonContext.Default.DiscoveredLightDevice), timeoutMs: 12000, ct).ConfigureAwait(false);
        return Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcBoolValue)?.Value == true;
    }

    public async Task DisconnectDeviceAsync(string deviceId)
        => await SendRequestAsync("DisconnectDevice", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue), timeoutMs: 5000).ConfigureAwait(false);

    public async Task RemoveSavedDeviceAsync(string deviceId)
        => await SendRequestAsync("RemoveSavedDevice", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue), timeoutMs: 5000).ConfigureAwait(false);

    public LightDeviceConfig? FindDeviceConfig(string id)
    {
        lock (_stateLock) return Settings.Devices.FirstOrDefault(d => d.Id == id);
    }

    public SyncGroupConfig EnsureDefaultSyncGroup()
    {
        lock (_stateLock)
        {
            if (Settings.SyncGroups.Count == 0)
            {
                Settings.SyncGroups.Add(new SyncGroupConfig
                {
                    Id = "primary-group",
                    Name = "Monitor + Desk Sync Group",
                    Mode = LightingMode.Screen,
                    MasterBrightness = 100,
                    PowerOn = true
                });
            }
            FireAndForget("EnsureDefaultGroup", null);
            return Settings.SyncGroups[0];
        }
    }

    public void SetDeviceSyncGroup(string deviceId, string? syncGroupId)
    {
        lock (_stateLock)
        {
            var cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is not null) cfg.SyncGroupId = syncGroupId;
        }
        FireAndForget("SetSyncGroup", Serialize(new IpcSyncGroupAssignRequest { DeviceId = deviceId, SyncGroupId = syncGroupId }, LumenSyncCompactJsonContext.Default.IpcSyncGroupAssignRequest));
    }

    public void SetDeviceGroupSyncOffset(string deviceId, int offsetMs, bool debounceSave = true)
    {
        lock (_stateLock)
        {
            var cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is not null) cfg.GroupSyncOffsetMs = Math.Clamp(offsetMs, -500, 500);
        }
        FireAndForget("SetGroupOffset", Serialize(new IpcGroupOffsetRequest { DeviceId = deviceId, OffsetMs = offsetMs, DebounceSave = debounceSave }, LumenSyncCompactJsonContext.Default.IpcGroupOffsetRequest));
    }

    public SyncGroupConfig CreateSyncGroup(string name)
    {
        var grp = new SyncGroupConfig
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? $"Sync Group {Settings.SyncGroups.Count + 1}" : name.Trim(),
            Mode = LightingMode.Screen,
            MasterBrightness = 100,
            PowerOn = true
        };
        lock (_stateLock) Settings.SyncGroups.Add(grp);
        QueueSettingsPush(applyRender: false, debounceSave: false);
        StateChanged?.Invoke();
        return grp;
    }

    public void DeleteSyncGroup(string groupId)
    {
        lock (_stateLock)
        {
            foreach (var d in Settings.Devices.Where(x => x.SyncGroupId == groupId)) d.SyncGroupId = null;
            Settings.SyncGroups.RemoveAll(g => g.Id == groupId);
        }
        FireAndForget("DeleteSyncGroup", Serialize(new IpcStringValue { Value = groupId }, LumenSyncCompactJsonContext.Default.IpcStringValue));
    }

    public void ResetNightlightTimer(string? deviceId = null)
        => FireAndForget("ResetNightlight", Serialize(new IpcStringValue { Value = deviceId }, LumenSyncCompactJsonContext.Default.IpcStringValue));

    public async Task SetAllPowerAsync(bool on, bool immediate = false)
        => await SendRequestAsync("SetAllPower", Serialize(new IpcPowerRequest { On = on, Immediate = immediate }, LumenSyncCompactJsonContext.Default.IpcPowerRequest)).ConfigureAwait(false);

    public async Task SetDevicePowerAsync(string deviceId, bool on)
        => await SendRequestAsync("SetDevicePower", Serialize(new IpcPowerRequest { DeviceId = deviceId, On = on }, LumenSyncCompactJsonContext.Default.IpcPowerRequest)).ConfigureAwait(false);

    public async Task SetDeviceModeAsync(string deviceId, LightingMode mode)
        => await SendRequestAsync("SetDeviceMode", Serialize(new IpcModeRequest { DeviceId = deviceId, Mode = mode }, LumenSyncCompactJsonContext.Default.IpcModeRequest)).ConfigureAwait(false);

    public async Task SetAllModeAsync(LightingMode mode)
        => await SendRequestAsync("SetAllMode", Serialize(new IpcModeRequest { Mode = mode }, LumenSyncCompactJsonContext.Default.IpcModeRequest)).ConfigureAwait(false);

    public async Task ApplySceneAsync(string sceneId, string? targetDeviceId = null, bool allowCaptureModes = true)
        => await SendRequestAsync("ApplyScene", Serialize(new IpcApplySceneRequest { SceneId = sceneId, TargetDeviceId = targetDeviceId, AllowCaptureModes = allowCaptureModes }, LumenSyncCompactJsonContext.Default.IpcApplySceneRequest)).ConfigureAwait(false);

    public void TriggerTemporaryCue(RgbColor color, int durationMs, ZoneSelectionKind zone = ZoneSelectionKind.All, string reason = "")
        => FireAndForget("TriggerCue", Serialize(new IpcTriggerCueRequest { R = color.R, G = color.G, B = color.B, DurationMs = durationMs, Zone = zone, Reason = reason }, LumenSyncCompactJsonContext.Default.IpcTriggerCueRequest));

    public void NotifySettingsMutated(bool debounceSave = false) => QueueSettingsPush(applyRender: true, debounceSave: debounceSave);
    public void SaveSettings() => QueueSettingsPush(applyRender: false, debounceSave: false);
    public void ClearHistory()
    {
        lock (_stateLock) Settings.RecentHistory.Clear();
        FireAndForget("ClearHistory", null);
    }

    public void StartSequenceRecording(int ledCount = 65)
    {
        _isRecordingSequence = true;
        FireAndForget("StartRec", Serialize(new IpcIntValue { Value = ledCount }, LumenSyncCompactJsonContext.Default.IpcIntValue));
    }

    public string? StopAndSaveSequenceRecording()
    {
        _isRecordingSequence = false;
        var resp = SendRequestAsync("StopRec", null, timeoutMs: 4000).GetAwaiter().GetResult();
        return Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue)?.Value;
    }

    public List<string> ListSavedSequenceFiles()
    {
        if (!Directory.Exists(SettingsStore.SequencesDirectory)) return new List<string>();
        return Directory.EnumerateFiles(SettingsStore.SequencesDirectory)
            .Where(f => f.EndsWith(".lseq.gz", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    public void StartFocusTimer(int focusMinutes, int breakMinutes)
        => FireAndForget("StartFocus", Serialize(new IpcFocusTimerRequest { FocusMinutes = focusMinutes, BreakMinutes = breakMinutes }, LumenSyncCompactJsonContext.Default.IpcFocusTimerRequest));

    public void StopFocusTimer() => FireAndForget("StopFocus", null);

    public void HandleGameEvent(string game, string eventName)
        => FireAndForget("GameEvent", Serialize(new IpcGameEventRequest { Game = game, EventName = eventName }, LumenSyncCompactJsonContext.Default.IpcGameEventRequest));

    public List<LightDeviceSnapshot> GetDeviceSnapshots()
    {
        lock (_stateLock) return new List<LightDeviceSnapshot>(_snapshots);
    }

    public void SyncIntegrationsFromSettings() => QueueSettingsPush(applyRender: false, debounceSave: false, syncIntegrations: true);

    public string ExportCs2GsiConfig()
    {
        var resp = SendRequestAsync("ExportCs2Config", null, timeoutMs: 3000).GetAwaiter().GetResult();
        string? cfg = Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.IpcStringValue)?.Value;
        if (!string.IsNullOrWhiteSpace(cfg)) return cfg;

        // Offline fallback formatting if engine is momentarily reconnecting
        var i = Settings.Integrations;
        return $$"""
"LumenSync Telemetry v1"
{
 "uri" "http://127.0.0.1:{{i.Cs2TelemetryPort}}/cs2"
 "timeout" "5.0"
 "buffer" "0.1"
 "throttle" "0.1"
 "heartbeat" "15.0"
 "auth"
 {
   "token" "{{i.Cs2AuthToken}}"
 }
 "data"
 {
   "provider" "1"
   "round" "1"
   "player_state" "1"
   "player_match_stats" "1"
 }
}
""";
    }

    public async Task<UpdateCheckOutcome> CheckForUpdatesAsync(bool isManual = true, CancellationToken ct = default)
    {
        var resp = await SendRequestAsync(
            "CheckForUpdates",
            Serialize(new IpcBoolValue { Value = isManual }, LumenSyncCompactJsonContext.Default.IpcBoolValue),
            timeoutMs: 20000,
            ct).ConfigureAwait(false);

        var outcome = Deserialize(resp?.PayloadJson, LumenSyncCompactJsonContext.Default.UpdateCheckOutcome);
        if (outcome is not null)
        {
            lock (_stateLock)
            {
                _lastUpdateCheckStatus = outcome.Status;
                _lastUpdateStatusMessage = outcome.Message;
                if (outcome.Status == UpdateCheckStatus.UpdateAvailable && outcome.Update is not null)
                {
                    _availableUpdate = outcome.Update.Clone();
                }
                else if (outcome.Status == UpdateCheckStatus.UpToDate)
                {
                    _availableUpdate = null;
                }
            }
            StateChanged?.Invoke();
            return outcome;
        }

        return new UpdateCheckOutcome
        {
            Status = UpdateCheckStatus.Failed,
            Message = "Unable to reach the LumenSync background engine right now."
        };
    }

    public void SkipUpdateVersion(string version)
    {
        lock (_stateLock)
        {
            Settings.Updates.SkippedVersion = version;
            if (_availableUpdate is not null && string.Equals(_availableUpdate.Version, version, StringComparison.OrdinalIgnoreCase))
            {
                _availableUpdate = null;
            }
        }
        FireAndForget("SkipUpdateVersion", Serialize(new IpcStringValue { Value = version }, LumenSyncCompactJsonContext.Default.IpcStringValue));
        StateChanged?.Invoke();
    }

    public void DismissAvailableUpdateBanner()
    {
        lock (_stateLock)
        {
            _availableUpdate = null;
        }
        FireAndForget("DismissUpdateBanner", null);
        StateChanged?.Invoke();
    }

    public async Task RequestQuitAsync()
        => await SendRequestAsync("RequestQuit", null, timeoutMs: 3000).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _disposeCts.Cancel();
        FailAllPendingRequests();
        var old = Interlocked.Exchange(ref _pipe, null);
        try { old?.Dispose(); } catch { }
        if (_connectionLoopTask is not null)
        {
            try { await _connectionLoopTask.WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false); } catch { }
        }
        _writeLock.Dispose();
        _disposeCts.Dispose();
    }
    #endregion
}
