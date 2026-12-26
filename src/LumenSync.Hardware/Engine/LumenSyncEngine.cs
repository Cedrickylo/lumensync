using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Icons;
using LumenSync.Core.Models;
using LumenSync.Hardware.Audio;
using LumenSync.Hardware.Capture;
using LumenSync.Hardware.Devices;
using LumenSync.Hardware.Sensors;
using LumenSync.Hardware.System;

namespace LumenSync.Hardware.Engine;

/// <summary>
/// Unified background lighting engine driving Robobloq USB HID strips (1/2/3/4 sides, auto-detect)
/// and ELK-BLEDOM BLE strips (independent by default, manual Sync Groups, complementary mood).
/// Features automatic EcoQoS Efficiency Mode, DXGI Game Mode, Circadian & PC Load modes,
/// Guided Strip Calibration, Ambient Light Sensor smoothing, and Cross-Host USB Handoff.
/// </summary>
public sealed class LumenSyncEngine : IAsyncDisposable
{
    private sealed class DeviceTransitionState
    {
        public RgbColor[] StartDisplayColors { get; init; } = Array.Empty<RgbColor>();
        public double StartTimeSec { get; init; }
        public double DurationSec { get; init; }
        public bool PowerOffAtEnd { get; init; }
    }

    private readonly global::System.Threading.Lock _stateLock = new();
    private readonly SemaphoreSlim _usbRefreshLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ILightDeviceTransport> _transports = new();
    private readonly ConcurrentDictionary<string, RgbColor[]> _prevColors = new();
    private readonly ConcurrentDictionary<string, RgbColor[]> _previewColors = new();
    private readonly ConcurrentDictionary<string, DeviceColorSmoother> _smoothers = new();
    private readonly ConcurrentDictionary<string, SyncDelayBuffer> _syncDelayBuffers = new();
    private readonly ConcurrentDictionary<string, double> _nightlightStartSec = new();
    private readonly ConcurrentDictionary<string, DeviceTransitionState> _transitions = new();
    private readonly ConcurrentDictionary<string, double> _deviceFps = new();
    private readonly ConcurrentDictionary<string, long> _lastFrameTicks = new();
    private CancellationTokenSource? _usbHotPlugRetryCts;
    private CancellationTokenSource? _debouncedSaveCts;
    private CancellationTokenSource? _trimMemoryCts;

    private readonly ScreenSampler _screenSampler = new();
    private readonly WasapiAudioCapturer _audioCapturer = new();
    private readonly AudioFftAnalyzer _fftAnalyzer = new();
    private readonly AmbientAndAppWatcher _sensorWatcher = new();
    private readonly SystemTelemetryWatcher _telemetryWatcher = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // RGB Sequence recording (up to 60s of LED output)
    private bool _isRecordingSequence;
    private double _recordingStartSec;
    private RgbSequenceRecording? _activeRecording;
    private readonly Dictionary<string, RgbSequenceRecording> _loadedSequences = new();

    // Guided Interactive Strip Calibration (pauses scene, 5-min safety timeout)
    private string? _calibratingDeviceId;
    private DateTimeOffset _calibrationExpiresAt;

    // Routines, timers, cues, Game Mode, ALS override
    private readonly List<TemporaryColorCue> _activeCues = new();
    private DateTime _lastScheduleCheckMinute = DateTime.MinValue;
    private string? _lastForegroundProc;
    private bool _isSleeping;
    private bool _isLocked;
    private bool _isDisplayOff;
    private bool _isMainWindowVisible = true;
    private bool _isQuickControlsVisible;
    private bool IsAnyUiVisible => _isMainWindowVisible || _isQuickControlsVisible;
    private bool _autoGameDetected;
    private string? _detectedGameProc;
    private bool _alsManualOverride;
    private DateTime _lastRoutineTick = DateTime.UtcNow;

    private CancellationTokenSource? _loopCts;
    private Task? _renderTask;
    private bool _disposed;

    public AppSettings Settings { get; }
    public FocusTimerState FocusTimer { get; } = new();
    public bool IsRecordingSequence => _isRecordingSequence;
    public double RecordingElapsedSeconds => _isRecordingSequence ? Math.Min(RgbSequenceRecording.MaxDurationSeconds, _clock.Elapsed.TotalSeconds - _recordingStartSec) : 0;
    public bool HasHardwareLightSensor => _sensorWatcher.HasHardwareLightSensor;
    public bool IsAlsManualOverridden => _alsManualOverride;
    public double? LatestAmbientLux { get; private set; }
    public bool IsGameModeActive => Settings.GameMode.ManualEnabled || _autoGameDetected;
    public string? ActiveGameProcess => _detectedGameProc;
    public double LastCpuPercent => _telemetryWatcher.LastCpuPercent;
    public double LastRamPercent => _telemetryWatcher.LastRamPercent;
    public string ActiveCaptureBackend => _screenSampler.ActiveBackendName;
    public bool IsCalibrating => _calibratingDeviceId is not null;

    public event Action? StateChanged;
    public event Action<IReadOnlyList<LightDeviceSnapshot>>? PreviewUpdated;
    public event Action<TrayVisualState, string>? TrayVisualStateChanged;

    public LumenSyncEngine(AppSettings settings)
    {
        Settings = settings;
    }

    public int ConnectedDeviceCount => _transports.Values.Count(t => t.Status == ConnectionStatus.Connected);

    public bool AnyLightOn
    {
        get
        {
            lock (_stateLock)
            {
                foreach (var cfg in Settings.Devices)
                {
                    if (cfg.ReleasedForHandoff) continue;
                    if (!_transports.TryGetValue(cfg.Id, out var tr) || tr.Status != ConnectionStatus.Connected)
                        continue;
                    var (power, mode, _, _) = ResolveEffectiveTarget(cfg);
                    if (power && mode != LightingMode.Off)
                        return true;
                }
                return false;
            }
        }
    }

    public async Task StartAsync()
    {
        RecordHistory("Lifecycle", "LumenSync engine started");
        await RefreshUsbDevicesAsync().ConfigureAwait(false);
        await TryReconnectSavedBleDevicesAsync().ConfigureAwait(false);
        EvaluatePowerAndLoopState();
    }

    public void SetMainWindowVisibility(bool visible)
    {
        _isMainWindowVisible = visible;
        EvaluatePowerAndLoopState();
        if (!IsAnyUiVisible && Settings.TrimMemoryInTray)
        {
            RequestBackgroundMemoryTrim();
        }
        else if (IsAnyUiVisible)
        {
            CancelPendingMemoryTrim();
        }
    }

    public void SetQuickControlsVisibility(bool visible)
    {
        _isQuickControlsVisible = visible;
        EvaluatePowerAndLoopState();
        if (visible)
        {
            CancelPendingMemoryTrim();
            PreviewUpdated?.Invoke(GetDeviceSnapshots());
        }
        else if (!IsAnyUiVisible && Settings.TrimMemoryInTray)
        {
            RequestBackgroundMemoryTrim();
        }
    }

    public void RequestBackgroundMemoryTrim()
    {
        if (IsAnyUiVisible || !Settings.TrimMemoryInTray) return;

        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _trimMemoryCts?.Cancel();
            _trimMemoryCts?.Dispose();
            _trimMemoryCts = new CancellationTokenSource();
            cts = _trimMemoryCts;
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                // Give unloaded WinUI 3 pages/windows a moment to detach before compacting + trimming
                await Task.Delay(400, token).ConfigureAwait(false);
                if (!IsAnyUiVisible && !token.IsCancellationRequested)
                {
                    PowerEfficiencyManager.TrimWorkingSet(compactLoh: true);
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    private void CancelPendingMemoryTrim()
    {
        lock (_stateLock)
        {
            _trimMemoryCts?.Cancel();
            _trimMemoryCts?.Dispose();
            _trimMemoryCts = null;
        }
    }

    public void ToggleManualGameMode()
    {
        Settings.GameMode.ManualEnabled = !Settings.GameMode.ManualEnabled;
        SaveSettings();
        RecordHistory("GameMode", Settings.GameMode.ManualEnabled ? "Game Mode enabled manually" : "Game Mode disabled manually");
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void NotifyManualBrightnessEdit()
    {
        if (Settings.AmbientSensor.Enabled)
        {
            _alsManualOverride = true;
        }
    }

    public void ResumeAmbientSensor()
    {
        _alsManualOverride = false;
        NotifySettingsMutated();
    }

    #region Separate Lifecycle Handlers (Sleep, Display Sleep, Lock)
    public void HandleSystemSleep(bool sleeping)
    {
        _isSleeping = sleeping;
        if (sleeping)
        {
            RecordHistory("Lifecycle", "System sleep entered");
            _audioCapturer.Stop();
            if (Settings.TurnOffOnSleepOrLock) TurnAllConnectedOffFireAndForget();
            if (Settings.EnableEcoQosWhenDisconnected) PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true);
        }
        else
        {
            RecordHistory("Lifecycle", "System resumed from sleep");
            _lastScheduleCheckMinute = DateTime.Now; // Skip missed schedules on wake
            _ = ResumeAfterPauseAsync();
        }
    }

    public void HandleDisplaySleep(bool displayOff)
    {
        _isDisplayOff = displayOff;
        if (displayOff && Settings.TurnOffOnDisplaySleep)
        {
            RecordHistory("Lifecycle", "Display powered off — pausing lights");
            _audioCapturer.Stop();
            TurnAllConnectedOffFireAndForget();
            EvaluatePowerAndLoopState();
        }
        else if (!displayOff && !_isSleeping && !_isLocked)
        {
            _ = ResumeAfterPauseAsync();
        }
    }

    public void HandleSessionLock(bool locked)
    {
        _isLocked = locked;
        if (locked && Settings.TurnOffOnLock)
        {
            RecordHistory("Lifecycle", "Session locked — turning lights off");
            _audioCapturer.Stop();
            TurnAllConnectedOffFireAndForget();
            EvaluatePowerAndLoopState();
        }
        else if (!locked && !_isSleeping)
        {
            _ = ResumeAfterPauseAsync();
        }
    }

    private void TurnAllConnectedOffFireAndForget()
    {
        _ = Task.Run(async () =>
        {
            foreach (var kv in _transports)
            {
                var cfg = FindDeviceConfig(kv.Key);
                if (cfg is not null && kv.Value.Status == ConnectionStatus.Connected)
                {
                    await kv.Value.SendPowerAsync(false, cfg.Calibration).ConfigureAwait(false);
                }
            }
        });
    }

    private async Task ResumeAfterPauseAsync()
    {
        await RefreshUsbDevicesAsync().ConfigureAwait(false);
        if (Settings.RestoreLastStateOnStartup)
        {
            await ApplyAllStaticStatesAsync().ConfigureAwait(false);
        }
        EvaluatePowerAndLoopState();
    }
    #endregion

    public async Task HandleUsbHotPlugAsync()
    {
        // Immediately exit EcoQoS so USB re-enumeration & resume run at full speed
        PowerEfficiencyManager.SetEfficiencyMode(false);

        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _usbHotPlugRetryCts?.Cancel();
            _usbHotPlugRetryCts?.Dispose();
            _usbHotPlugRetryCts = new CancellationTokenSource();
            cts = _usbHotPlugRetryCts;
        }
        var ct = cts.Token;

        await RefreshUsbDevicesAsync(isHotPlug: true).ConfigureAwait(false);

        // Short retries in case Windows HID driver finishes exposing the interface 150-600ms after DBT_DEVICEARRIVAL
        int[] retryDelaysMs = { 220, 550 };
        foreach (int delay in retryDelaysMs)
        {
            if (!HasDisconnectedSavedUsbDevice()) break;
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            await RefreshUsbDevicesAsync(isHotPlug: true).ConfigureAwait(false);
        }
    }

    private bool HasDisconnectedSavedUsbDevice()
    {
        lock (_stateLock)
        {
            return Settings.Devices.Any(d =>
                d.Transport == DeviceTransport.RobobloqUsb &&
                !d.ReleasedForHandoff &&
                (!_transports.TryGetValue(d.Id, out var tr) || tr.Status != ConnectionStatus.Connected));
        }
    }

    public async Task RefreshUsbDevicesAsync(bool isHotPlug = false)
    {
        await _usbRefreshLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var discovered = RobobloqHidTransport.EnumerateDevices();
            var matchedIds = new HashSet<string>();
            var resolvedList = new List<(LightDeviceConfig Cfg, DiscoveredLightDevice Dev)>();

            int usbCount = 0;
            foreach (var dev in discovered)
            {
                if (usbCount >= 8) break;
                usbCount++;

                var cfg = ResolveOrAdoptUsbDeviceConfig(dev, matchedIds);
                matchedIds.Add(cfg.Id);
                resolvedList.Add((cfg, dev));
            }

            foreach (var existing in _transports.Values.Where(t => t.Transport == DeviceTransport.RobobloqUsb).ToList())
            {
                if (!matchedIds.Contains(existing.Id))
                {
                    if (_transports.TryRemove(existing.Id, out var removed))
                    {
                        _transitions.TryRemove(existing.Id, out _);
                        _smoothers.TryRemove(existing.Id, out _);
                        _previewColors[existing.Id] = new[] { RgbColor.Black };
                        await removed.DisposeAsync().ConfigureAwait(false);
                        RecordHistory("USB", $"{existing.Name} disconnected");
                    }
                }
            }

            var newlyConnected = new List<(LightDeviceConfig Cfg, ILightDeviceTransport Tr)>();
            foreach (var (cfg, dev) in resolvedList)
            {
                if (cfg.ReleasedForHandoff) continue; // Respect cross-host USB handoff release across reconnect/restart

                bool needsNewTransport = !_transports.TryGetValue(cfg.Id, out var existingTr)
                    || !string.Equals(existingTr.AddressOrPath, dev.AddressOrPath, StringComparison.OrdinalIgnoreCase);

                if (needsNewTransport)
                {
                    if (_transports.TryRemove(cfg.Id, out var oldTr))
                    {
                        await oldTr.DisposeAsync().ConfigureAwait(false);
                    }

                    var transport = new RobobloqHidTransport(cfg.Id, cfg.Name, dev.AddressOrPath)
                    {
                        // Skip 50ms inquiry wait on fast resume if hardware was already calibrated/detected
                        SkipInquiryOnConnect = cfg.Calibration.AutoDetectedHardware
                    };
                    transport.StatusChanged += OnTransportStatusChanged;
                    _transports[cfg.Id] = transport;

                    bool ok = await transport.ConnectAsync().ConfigureAwait(false);
                    if (ok)
                    {
                        if (transport.HardwareInquirySucceeded && !cfg.Calibration.AutoDetectedHardware)
                        {
                            cfg.Calibration.LedCount = transport.DetectedLedCount;
                            cfg.Calibration.MonitorInches = transport.DetectedMonitorInches;
                            cfg.Calibration.AutoDetectedHardware = true;
                            cfg.Calibration.RecalculateDefaultEdges();
                            SaveSettings();
                        }
                        _previewColors[cfg.Id] = new[] { RgbColor.Black };
                        newlyConnected.Add((cfg, transport));
                        RecordHistory("USB", $"{cfg.Name} {(isHotPlug ? "quick-resumed" : "connected")} ({cfg.Calibration.LedCount} LEDs, {(int)cfg.Calibration.Sides} sides)");
                    }
                }
                else if (existingTr is not null && existingTr.Status != ConnectionStatus.Connected)
                {
                    if (existingTr is RobobloqHidTransport rob)
                        rob.SkipInquiryOnConnect = cfg.Calibration.AutoDetectedHardware;

                    bool ok = await existingTr.ConnectAsync().ConfigureAwait(false);
                    if (ok)
                    {
                        _previewColors[cfg.Id] = new[] { RgbColor.Black };
                        newlyConnected.Add((cfg, existingTr));
                        RecordHistory("USB", $"{cfg.Name} quick-resumed");
                    }
                }
            }

            // On hot-plug, resume ONLY newly connected/reconnected strips cleanly (smooth fade-in from black);
            // on full startup/manual refresh, apply all static states.
            if (isHotPlug)
            {
                foreach (var (cfg, tr) in newlyConnected)
                {
                    await PushStaticStateForDeviceAsync(cfg, tr, immediate: false, forceFromBlack: true).ConfigureAwait(false);
                }
            }
            else
            {
                await ApplyAllStaticStatesAsync().ConfigureAwait(false);
            }

            EvaluatePowerAndLoopState();
            StateChanged?.Invoke();
        }
        finally
        {
            _usbRefreshLock.Release();
        }
    }

    private LightDeviceConfig ResolveOrAdoptUsbDeviceConfig(DiscoveredLightDevice dev, HashSet<string> alreadyMatchedIds)
    {
        lock (_stateLock)
        {
            var exact = Settings.Devices.FirstOrDefault(d => d.Id == dev.Id);
            if (exact is not null)
            {
                exact.AddressOrPath = dev.AddressOrPath;
                return exact;
            }

            // If user plugged the same Robobloq strip into a different USB port, adopt the existing disconnected USB profile
            var adoptable = Settings.Devices.FirstOrDefault(d =>
                d.Transport == DeviceTransport.RobobloqUsb &&
                !alreadyMatchedIds.Contains(d.Id) &&
                (!_transports.TryGetValue(d.Id, out var tr) || tr.Status != ConnectionStatus.Connected));

            if (adoptable is not null)
            {
                adoptable.AddressOrPath = dev.AddressOrPath;
                SaveSettings();
                return adoptable;
            }
        }
        return EnsureDeviceConfig(dev);
    }

    public async Task<(bool Detected, int LedCount, StripSidesCoverage SuggestedSides)> AutoDetectRobobloqHardwareAsync(string deviceId)
    {
        var cfg = FindDeviceConfig(deviceId);
        if (cfg is null) return (false, 65, StripSidesCoverage.ThreeSidesArch);

        if (_transports.TryGetValue(deviceId, out var tr) && tr is RobobloqHidTransport usb && usb.Status == ConnectionStatus.Connected)
        {
            var (ok, leds, inches) = await usb.ProbeHardwareAsync().ConfigureAwait(false);
            if (ok)
            {
                var suggestedSides = leds >= 92 ? StripSidesCoverage.FourSidesFull : StripSidesCoverage.ThreeSidesArch;
                cfg.Calibration.LedCount = leds;
                cfg.Calibration.MonitorInches = inches;
                cfg.Calibration.Sides = suggestedSides;
                cfg.Calibration.AutoDetectedHardware = true;
                cfg.Calibration.RecalculateDefaultEdges();
                SaveSettings();
                StateChanged?.Invoke();
                return (true, leds, suggestedSides);
            }
        }
        return (false, cfg.Calibration.LedCount, cfg.Calibration.Sides);
    }

    #region Guided Strip Calibration & ELK Pin-Order Wizard
    public void StartStripCalibration(string deviceId)
    {
        _calibratingDeviceId = deviceId;
        _calibrationExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        RecordHistory("Calibration", "Started guided strip calibration");
        StateChanged?.Invoke();
    }

    public async Task HighlightCalibrationLedAsync(string deviceId, int ledIndex, int totalLeds, StripDirection dir, int offset)
    {
        if (!_transports.TryGetValue(deviceId, out var tr) || tr.Status != ConnectionStatus.Connected) return;
        var cfg = FindDeviceConfig(deviceId);
        if (cfg is null) return;

        _calibratingDeviceId = deviceId;
        _calibrationExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);

        int n = Math.Clamp(totalLeds, 1, 127);
        var logical = new RgbColor[n];
        for (int i = 0; i < n; i++) logical[i] = new RgbColor(10, 14, 22);
        int idx = Math.Clamp(ledIndex, 0, n - 1);
        logical[idx] = new RgbColor(255, 196, 80); // Bright warm gold marker for LED #idx
        if (idx == 0) logical[0] = new RgbColor(56, 220, 140); // Emerald marker for LED #1

        var physical = new RgbColor[n];
        var tempCal = new DeviceCalibration { LedCount = n, Direction = dir, StartOffset = offset };
        EffectRenderer.ApplyStripGeometry(logical, physical, tempCal);
        await tr.SendFrameAsync(physical, tempCal).ConfigureAwait(false);
        _previewColors[deviceId] = logical;
        PreviewUpdated?.Invoke(GetDeviceSnapshots());
    }

    public async Task HighlightCalibrationSidesPreviewAsync(string deviceId, int totalLeds, StripSidesCoverage sides, StripDirection dir, int offset)
    {
        if (!_transports.TryGetValue(deviceId, out var tr) || tr.Status != ConnectionStatus.Connected) return;
        _calibratingDeviceId = deviceId;
        _calibrationExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);

        int n = Math.Clamp(totalLeds, 1, 127);
        var positions = DeviceCalibration.ComputeStripPositions(n, sides, 16f / 9f);
        var logical = new RgbColor[n];
        for (int i = 0; i < n; i++)
        {
            var (x, y) = positions[i];
            if (i == 0) logical[i] = new RgbColor(255, 255, 255); // LED 1 = White
            else if (y <= 0.02f) logical[i] = new RgbColor(56, 189, 248);  // Top = Sky Blue
            else if (x >= 0.98f) logical[i] = new RgbColor(34, 197, 94);   // Right = Green
            else if (y >= 0.98f) logical[i] = new RgbColor(245, 158, 11);  // Bottom = Amber
            else logical[i] = new RgbColor(239, 68, 68);                   // Left = Red
        }

        var physical = new RgbColor[n];
        var tempCal = new DeviceCalibration { LedCount = n, Direction = dir, StartOffset = offset };
        EffectRenderer.ApplyStripGeometry(logical, physical, tempCal);
        await tr.SendFrameAsync(physical, tempCal).ConfigureAwait(false);
        _previewColors[deviceId] = logical;
        PreviewUpdated?.Invoke(GetDeviceSnapshots());
    }

    public async Task EndStripCalibrationAsync(bool restoreLighting)
    {
        _calibratingDeviceId = null;
        if (restoreLighting)
        {
            await ApplyAllStaticStatesAsync().ConfigureAwait(false);
        }
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    /// <summary>Sends an unmapped raw RGB test color to ELK-BLEDOM for the 5-second RGB Pin-Order Wizard.</summary>
    public async Task<bool> SendPinOrderTestColorAsync(string deviceId, RgbColor rawRgb)
    {
        if (!_transports.TryGetValue(deviceId, out var tr) || tr.Status != ConnectionStatus.Connected) return false;
        var cfg = FindDeviceConfig(deviceId);
        if (cfg is null) return false;
        await tr.SendPowerAsync(true, cfg.Calibration).ConfigureAwait(false);
        return await tr.SendRawColorAsync(rawRgb, cfg.Calibration).ConfigureAwait(false);
    }
    #endregion

    #region Cross-Host USB Handoff Release / Reclaim
    public async Task<string?> ReleaseDeviceForHandoffAsync(string deviceId)
    {
        var cfg = FindDeviceConfig(deviceId);
        if (cfg is null) return null;

        cfg.ReleasedForHandoff = true;
        cfg.PowerOn = false;
        SaveSettings();

        if (_transports.TryGetValue(deviceId, out var tr))
        {
            if (tr.Status == ConnectionStatus.Connected)
            {
                await tr.SendPowerAsync(false, cfg.Calibration).ConfigureAwait(false);
            }
            await tr.DisconnectAsync().ConfigureAwait(false);
        }

        var bundle = new UsbHandoffBundle
        {
            DeviceName = cfg.Name,
            Calibration = cfg.Calibration,
            ActiveScene = new ScenePreset { Name = $"{cfg.Name} Handoff", Mode = cfg.Mode, Brightness = cfg.Brightness, Tuning = cfg.Tuning }
        };
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string targetDir = Directory.Exists(downloads) ? downloads : SettingsStore.DataDirectory;
        string path = Path.Combine(targetDir, $"lumensync-handoff-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(bundle, LumenSyncJsonContext.Default.UsbHandoffBundle));

        RecordHistory("Handoff", $"Released {cfg.Name} and exported handoff bundle");
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
        return path;
    }

    public async Task ReclaimReleasedDeviceAsync(string deviceId)
    {
        var cfg = FindDeviceConfig(deviceId);
        if (cfg is null) return;
        cfg.ReleasedForHandoff = false;
        cfg.PowerOn = true;
        SaveSettings();
        RecordHistory("Handoff", $"Reclaimed {cfg.Name}");
        await RefreshUsbDevicesAsync().ConfigureAwait(false);
    }
    #endregion

    public async Task<List<DiscoveredLightDevice>> ScanBleDevicesAsync(int seconds = 5, CancellationToken ct = default)
    {
        PowerEfficiencyManager.SetEfficiencyMode(false);
        var found = await ElkBledomBleTransport.ScanNearbyAsync(TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 12)), ct).ConfigureAwait(false);
        EvaluatePowerAndLoopState();
        return found;
    }

    public async Task<bool> ConnectBleDeviceAsync(DiscoveredLightDevice discovered, CancellationToken ct = default)
    {
        if (!ElkBledomBleTransport.TryParseBluetoothAddress(discovered.AddressOrPath, out ulong btAddr))
            return false;

        var cfg = EnsureDeviceConfig(discovered);
        cfg.ReleasedForHandoff = false;

        if (!_transports.TryGetValue(discovered.Id, out var transport))
        {
            transport = new ElkBledomBleTransport(discovered.Id, cfg.Name, btAddr);
            transport.StatusChanged += OnTransportStatusChanged;
            _transports[discovered.Id] = transport;
        }

        bool ok = await transport.ConnectAsync(ct).ConfigureAwait(false);
        if (ok)
        {
            transport.Telemetry.BleRssiDbm = discovered.SignalRssi;
            SaveSettings();
            await PushStaticStateForDeviceAsync(cfg, transport).ConfigureAwait(false);
            RecordHistory("BLE", $"{cfg.Name} connected");
        }
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
        return ok;
    }

    public async Task DisconnectDeviceAsync(string deviceId)
    {
        if (_transports.TryGetValue(deviceId, out var transport))
        {
            var cfg = FindDeviceConfig(deviceId);
            if (cfg is not null && transport.Status == ConnectionStatus.Connected)
            {
                await transport.SendPowerAsync(false, cfg.Calibration).ConfigureAwait(false);
            }
            await transport.DisconnectAsync().ConfigureAwait(false);
        }
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public async Task RemoveSavedDeviceAsync(string deviceId)
    {
        if (_transports.TryRemove(deviceId, out var transport))
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
        lock (_stateLock)
        {
            Settings.Devices.RemoveAll(d => d.Id == deviceId);
        }
        SaveSettings();
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    private Task TryReconnectSavedBleDevicesAsync()
    {
        List<LightDeviceConfig> bleSaved;
        lock (_stateLock)
        {
            bleSaved = Settings.Devices
                .Where(d => d.Transport == DeviceTransport.ElkBledomBle && d.AutoReconnect && !d.ReleasedForHandoff)
                .ToList();
        }

        foreach (var cfg in bleSaved)
        {
            if (ElkBledomBleTransport.TryParseBluetoothAddress(cfg.AddressOrPath, out ulong addr))
            {
                var transport = new ElkBledomBleTransport(cfg.Id, cfg.Name, addr);
                transport.StatusChanged += OnTransportStatusChanged;
                _transports[cfg.Id] = transport;
                _ = Task.Run(async () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    bool ok = await transport.ConnectAsync(cts.Token).ConfigureAwait(false);
                    if (ok)
                    {
                        await PushStaticStateForDeviceAsync(cfg, transport).ConfigureAwait(false);
                    }
                    EvaluatePowerAndLoopState();
                    StateChanged?.Invoke();
                });
            }
        }
        return Task.CompletedTask;
    }

    public LightDeviceConfig EnsureDeviceConfig(DiscoveredLightDevice dev)
    {
        lock (_stateLock)
        {
            var existing = Settings.Devices.FirstOrDefault(d => d.Id == dev.Id);
            if (existing is not null)
            {
                existing.AddressOrPath = dev.AddressOrPath;
                return existing;
            }

            var cal = new DeviceCalibration
            {
                LedCount = dev.DefaultLedCount,
                Sides = StripSidesCoverage.ThreeSidesArch // Default 3 sides per user choice
            };
            cal.RecalculateDefaultEdges();

            var cfg = new LightDeviceConfig
            {
                Id = dev.Id,
                Name = dev.Name,
                Transport = dev.Transport,
                AddressOrPath = dev.AddressOrPath,
                PowerOn = true,
                Brightness = 80,
                SyncGroupId = null, // Independent by default!
                Mode = LightingMode.Color,
                Calibration = cal
            };
            Settings.Devices.Add(cfg);
            SaveSettings();
            return cfg;
        }
    }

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
            return Settings.SyncGroups[0];
        }
    }

    public void SetDeviceSyncGroup(string deviceId, string? syncGroupId)
    {
        lock (_stateLock)
        {
            var cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is null) return;
            cfg.SyncGroupId = syncGroupId;
        }
        _syncDelayBuffers.TryRemove(deviceId, out _);
        SaveSettings();
        _ = ApplyAllStaticStatesAsync();
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void SetDeviceGroupSyncOffset(string deviceId, int offsetMs, bool debounceSave = true)
    {
        lock (_stateLock)
        {
            var cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is null) return;
            cfg.GroupSyncOffsetMs = Math.Clamp(offsetMs, -500, 500);
        }
        NotifySettingsMutated(debounceSave);
    }

    public SyncGroupConfig CreateSyncGroup(string name)
    {
        SyncGroupConfig grp;
        lock (_stateLock)
        {
            grp = new SyncGroupConfig
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = string.IsNullOrWhiteSpace(name) ? $"Sync Group {Settings.SyncGroups.Count + 1}" : name.Trim(),
                Mode = LightingMode.Screen,
                MasterBrightness = 100,
                PowerOn = true
            };
            Settings.SyncGroups.Add(grp);
        }
        SaveSettings();
        StateChanged?.Invoke();
        return grp;
    }

    public void DeleteSyncGroup(string groupId)
    {
        lock (_stateLock)
        {
            foreach (var d in Settings.Devices.Where(x => x.SyncGroupId == groupId))
            {
                d.SyncGroupId = null;
                _syncDelayBuffers.TryRemove(d.Id, out _);
            }
            Settings.SyncGroups.RemoveAll(g => g.Id == groupId);
        }
        SaveSettings();
        _ = ApplyAllStaticStatesAsync();
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void ResetNightlightTimer(string? deviceId = null)
    {
        if (deviceId is null) _nightlightStartSec.Clear();
        else _nightlightStartSec.TryRemove(deviceId, out _);
    }

    public async Task SetAllPowerAsync(bool on, bool immediate = false)
    {
        if (!on) _calibratingDeviceId = null; // Stop cancels calibration restoration (DynamicLight parity)
        lock (_stateLock)
        {
            foreach (var d in Settings.Devices)
            {
                if (on && d.ReleasedForHandoff) continue; // Group Start skips released strips
                d.PowerOn = on;
            }
            foreach (var g in Settings.SyncGroups) g.PowerOn = on;
        }
        SaveSettings();
        RecordHistory("Power", on ? "All lights started" : "All lights stopped");
        await ApplyAllStaticStatesAsync(immediate).ConfigureAwait(false);
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public async Task SetDevicePowerAsync(string deviceId, bool on)
    {
        LightDeviceConfig? cfg;
        lock (_stateLock)
        {
            cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is null) return;
            cfg.PowerOn = on;
            if (on && cfg.ReleasedForHandoff) cfg.ReleasedForHandoff = false;
        }
        SaveSettings();
        if (_transports.TryGetValue(deviceId, out var transport) && transport.Status == ConnectionStatus.Connected)
        {
            await PushStaticStateForDeviceAsync(cfg, transport).ConfigureAwait(false);
        }
        EvaluatePowerAndLoopState();
        PreviewUpdated?.Invoke(GetDeviceSnapshots());
        StateChanged?.Invoke();
    }

    public async Task SetDeviceModeAsync(string deviceId, LightingMode mode)
    {
        LightDeviceConfig? cfg;
        lock (_stateLock)
        {
            cfg = Settings.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (cfg is null) return;
            cfg.Mode = mode;
            if (mode != LightingMode.Off) cfg.PowerOn = true;
        }
        SaveSettings();
        RecordHistory("Mode", $"{cfg.Name} -> {mode}");
        if (_transports.TryGetValue(deviceId, out var transport) && transport.Status == ConnectionStatus.Connected)
        {
            await PushStaticStateForDeviceAsync(cfg, transport).ConfigureAwait(false);
        }
        EvaluatePowerAndLoopState();
        PreviewUpdated?.Invoke(GetDeviceSnapshots());
        StateChanged?.Invoke();
    }

    public async Task SetAllModeAsync(LightingMode mode)
    {
        lock (_stateLock)
        {
            foreach (var d in Settings.Devices)
            {
                if (d.ReleasedForHandoff) continue;
                d.Mode = mode;
                if (mode != LightingMode.Off) d.PowerOn = true;
            }
            foreach (var g in Settings.SyncGroups)
            {
                g.Mode = mode;
                if (mode != LightingMode.Off) g.PowerOn = true;
            }
        }
        SaveSettings();
        await ApplyAllStaticStatesAsync().ConfigureAwait(false);
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public async Task ApplySceneAsync(string sceneId, string? targetDeviceId = null, bool allowCaptureModes = true)
    {
        ScenePreset? scene;
        lock (_stateLock)
        {
            scene = Settings.Scenes.FirstOrDefault(s =>
                s.Id.Equals(sceneId, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Equals(sceneId, StringComparison.OrdinalIgnoreCase));
            if (scene is null) return;

            bool isCapture = scene.Mode is LightingMode.Screen or LightingMode.Music or LightingMode.Blend;
            if (isCapture && !allowCaptureModes) return;

            byte[] tuningCopyUtf8 = JsonSerializer.SerializeToUtf8Bytes(scene.Tuning, LumenSyncJsonContext.Default.ModeTuningSet);

            IEnumerable<LightDeviceConfig> targets = targetDeviceId is not null
                ? Settings.Devices.Where(d => d.Id == targetDeviceId)
                : Settings.Devices.Where(d => !d.ReleasedForHandoff);

            foreach (var d in targets)
            {
                d.PowerOn = true;
                d.Mode = scene.Mode;
                d.Brightness = scene.Brightness;
                d.Tuning = JsonSerializer.Deserialize(tuningCopyUtf8, LumenSyncJsonContext.Default.ModeTuningSet) ?? new ModeTuningSet();
            }

            if (targetDeviceId is null)
            {
                foreach (var g in Settings.SyncGroups)
                {
                    g.PowerOn = true;
                    g.Mode = scene.Mode;
                    g.Tuning = JsonSerializer.Deserialize(tuningCopyUtf8, LumenSyncJsonContext.Default.ModeTuningSet) ?? new ModeTuningSet();
                }
            }
        }

        SaveSettings();
        RecordHistory("Scene", $"Applied scene '{scene.Name}'");
        await ApplyAllStaticStatesAsync().ConfigureAwait(false);
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void TriggerTemporaryCue(RgbColor color, int durationMs, ZoneSelectionKind zone = ZoneSelectionKind.All, string reason = "")
    {
        if (Settings.QuietHours.SuppressTemporaryCues && Settings.QuietHours.IsActiveAt(TimeOnly.FromDateTime(DateTime.Now)))
            return;

        lock (_stateLock)
        {
            _activeCues.Add(new TemporaryColorCue
            {
                Color = color,
                ExpiresAt = DateTimeOffset.UtcNow.AddMilliseconds(Math.Clamp(durationMs, 150, 15000)),
                Zone = zone,
                Reason = reason
            });
        }
        EvaluatePowerAndLoopState();
    }

    public void NotifySettingsMutated(bool debounceSave = false)
    {
        if (debounceSave)
        {
            ScheduleDebouncedSave();
        }
        else
        {
            CancelDebouncedSave();
            SaveSettings();
        }
        _ = ApplyAllStaticStatesAsync();
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    private void ScheduleDebouncedSave()
    {
        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _debouncedSaveCts?.Cancel();
            _debouncedSaveCts?.Dispose();
            _debouncedSaveCts = new CancellationTokenSource();
            cts = _debouncedSaveCts;
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(320, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    SaveSettings();
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    private void CancelDebouncedSave()
    {
        lock (_stateLock)
        {
            _debouncedSaveCts?.Cancel();
            _debouncedSaveCts?.Dispose();
            _debouncedSaveCts = null;
        }
    }

    public void SaveSettings()
    {
        lock (_stateLock)
        {
            SettingsStore.Save(Settings);
        }
    }

    public void RecordHistory(string category, string summary)
    {
        if (!Settings.RecordHistoryEnabled) return;
        lock (_stateLock)
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-7);
            Settings.RecentHistory.RemoveAll(h => h.Timestamp < cutoff);
            Settings.RecentHistory.Add(new StateHistoryEntry { Timestamp = DateTimeOffset.UtcNow, Category = category, Summary = summary });
            while (Settings.RecentHistory.Count > 200) Settings.RecentHistory.RemoveAt(0);
        }
    }

    public void ClearHistory()
    {
        lock (_stateLock) Settings.RecentHistory.Clear();
        SaveSettings();
    }

    #region RGB Sequence Recording & Replay (60s offline capture)
    public void StartSequenceRecording(int ledCount = 65)
    {
        _activeRecording = new RgbSequenceRecording
        {
            Name = $"Sequence {DateTime.Now:yyyy-MM-dd HH-mm}",
            LedCount = Math.Clamp(ledCount, 1, 127),
            RecordedAt = DateTimeOffset.UtcNow
        };
        _recordingStartSec = _clock.Elapsed.TotalSeconds;
        _isRecordingSequence = true;
        StateChanged?.Invoke();
    }

    public string? StopAndSaveSequenceRecording()
    {
        if (!_isRecordingSequence || _activeRecording is null) return null;
        _isRecordingSequence = false;
        _activeRecording.DurationSeconds = Math.Min(RgbSequenceRecording.MaxDurationSeconds, _clock.Elapsed.TotalSeconds - _recordingStartSec);

        Directory.CreateDirectory(SettingsStore.SequencesDirectory);
        string safeName = $"seq_{DateTime.Now:yyyyMMdd_HHmmss}.json";
        string path = Path.Combine(SettingsStore.SequencesDirectory, safeName);
        File.WriteAllText(path, JsonSerializer.Serialize(_activeRecording, LumenSyncJsonContext.Default.RgbSequenceRecording));
        _loadedSequences[path] = _activeRecording;
        _activeRecording = null;
        StateChanged?.Invoke();
        return path;
    }

    public List<string> ListSavedSequenceFiles()
    {
        if (!Directory.Exists(SettingsStore.SequencesDirectory)) return new List<string>();
        return Directory.GetFiles(SettingsStore.SequencesDirectory, "*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }
    #endregion

    #region Focus Timer & Declarative Plugins
    public void StartFocusTimer(int focusMinutes, int breakMinutes)
    {
        FocusTimer.FocusMinutes = Math.Clamp(focusMinutes, 1, 180);
        FocusTimer.BreakMinutes = Math.Clamp(breakMinutes, 1, 60);
        FocusTimer.IsBreakPhase = false;
        FocusTimer.Remaining = TimeSpan.FromMinutes(FocusTimer.FocusMinutes);
        FocusTimer.IsRunning = true;
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void StopFocusTimer()
    {
        FocusTimer.IsRunning = false;
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    public void HandleGameEvent(string game, string eventName)
    {
        if (game.Equals("cs2", StringComparison.OrdinalIgnoreCase) && Settings.Integrations.Cs2TelemetryEnabled)
        {
            (RgbColor col, int ms, ZoneSelectionKind zone) = eventName.ToLowerInvariant() switch
            {
                "damage" => (new RgbColor(239, 68, 68), 600, ZoneSelectionKind.All),
                "kill" => (new RgbColor(34, 197, 94), 700, ZoneSelectionKind.TopEdge),
                "round_start" => (new RgbColor(56, 189, 248), 900, ZoneSelectionKind.All),
                "bomb_planted" => (new RgbColor(245, 158, 11), 1400, ZoneSelectionKind.BottomEdge),
                "bomb_exploded" => (new RgbColor(255, 80, 20), 1500, ZoneSelectionKind.All),
                _ => (RgbColor.Black, 0, ZoneSelectionKind.All)
            };
            if (ms > 0) TriggerTemporaryCue(col, ms, zone, $"cs2:{eventName}");
        }
    }
    #endregion

    public List<LightDeviceSnapshot> GetDeviceSnapshots()
    {
        lock (_stateLock)
        {
            var list = new List<LightDeviceSnapshot>(Settings.Devices.Count);
            foreach (var cfg in Settings.Devices)
            {
                _transports.TryGetValue(cfg.Id, out var tr);
                _previewColors.TryGetValue(cfg.Id, out var prev);
                _deviceFps.TryGetValue(cfg.Id, out var fps);

                var (power, mode, bright, _) = ResolveEffectiveTarget(cfg);
                var telemetry = tr?.Telemetry ?? new ConnectionTelemetry();
                telemetry.CaptureBackend = _screenSampler.ActiveBackendName;
                telemetry.AudioEndpoint = _audioCapturer.IsRunning ? "WASAPI Active" : "Idle";

                list.Add(new LightDeviceSnapshot
                {
                    Id = cfg.Id,
                    Name = cfg.Name,
                    Transport = cfg.Transport,
                    Status = cfg.ReleasedForHandoff ? ConnectionStatus.Disconnected : (tr?.Status ?? ConnectionStatus.Disconnected),
                    StatusMessage = cfg.ReleasedForHandoff ? "Released for USB handoff" : tr?.LastError,
                    PowerOn = power && !cfg.ReleasedForHandoff,
                    ReleasedForHandoff = cfg.ReleasedForHandoff,
                    Brightness = bright,
                    LedCount = cfg.Transport == DeviceTransport.RobobloqUsb ? cfg.Calibration.LedCount : 1,
                    Sides = cfg.Calibration.Sides,
                    SyncGroupId = cfg.SyncGroupId,
                    GroupSyncOffsetMs = cfg.GroupSyncOffsetMs,
                    Mode = mode,
                    FramesPerSecond = fps,
                    Telemetry = telemetry,
                    CurrentPreviewColors = prev ?? Array.Empty<RgbColor>()
                });
            }
            return list;
        }
    }

    private void OnTransportStatusChanged(ILightDeviceTransport transport, ConnectionStatus status)
    {
        if (status == ConnectionStatus.Disconnected)
        {
            _transitions.TryRemove(transport.Id, out _);
            _smoothers.TryRemove(transport.Id, out _);
            _previewColors[transport.Id] = new[] { RgbColor.Black };
        }
        EvaluatePowerAndLoopState();
        StateChanged?.Invoke();
    }

    private void BeginDeviceTransition(string deviceId, bool powerOffAtEnd = false, bool forceFromBlack = false, double? durationOverrideSec = null)
    {
        RgbColor[] start;
        if (forceFromBlack)
        {
            start = new[] { RgbColor.Black };
        }
        else if (_previewColors.TryGetValue(deviceId, out var existing) && existing.Length > 0)
        {
            start = (RgbColor[])existing.Clone();
        }
        else
        {
            start = new[] { RgbColor.Black };
        }

        double defaultSec = Math.Clamp(Settings.Comfort.ColorTransitionMs, 80, 2000) / 1000.0;
        double dur = durationOverrideSec ?? (powerOffAtEnd ? Math.Min(defaultSec, 0.34) : defaultSec);

        _transitions[deviceId] = new DeviceTransitionState
        {
            StartDisplayColors = start,
            StartTimeSec = _clock.Elapsed.TotalSeconds,
            DurationSec = Math.Max(0.06, dur),
            PowerOffAtEnd = powerOffAtEnd
        };
    }

    private static bool IsArrayAllBlack(RgbColor[]? arr)
    {
        if (arr is null || arr.Length == 0) return true;
        for (int i = 0; i < arr.Length; i++)
        {
            if (arr[i].R > 0 || arr[i].G > 0 || arr[i].B > 0) return false;
        }
        return true;
    }

    private static RgbColor SampleTransitionStart(RgbColor[] start, int index, int totalLeds)
    {
        if (start.Length == 0) return RgbColor.Black;
        if (start.Length == 1) return start[0];
        if (start.Length == totalLeds) return start[index];
        int mapped = Math.Clamp(index * start.Length / Math.Max(1, totalLeds), 0, start.Length - 1);
        return start[mapped];
    }

    private void EvaluatePowerAndLoopState()
    {
        int connected = ConnectedDeviceCount;
        bool anyOn = AnyLightOn;
        bool pausedByPower = _isSleeping || (_isLocked && Settings.TurnOffOnLock) || (_isDisplayOff && Settings.TurnOffOnDisplaySleep);

        bool needsDynamicLoop = !_transitions.IsEmpty;
        bool needsRoutinesTick = false;

        lock (_stateLock)
        {
            needsRoutinesTick = Settings.Schedules.Any(s => s.Enabled)
                             || Settings.AppRules.Any(r => r.Enabled)
                             || Settings.AmbientSensor.Enabled
                             || Settings.GameMode.ActivationPolicy != GameModeActivationPolicy.ManualOnly
                             || FocusTimer.IsRunning
                             || _activeCues.Count > 0;

            if (!needsDynamicLoop)
            {
                foreach (var cfg in Settings.Devices)
                {
                    if (cfg.ReleasedForHandoff) continue;
                    if (!_transports.TryGetValue(cfg.Id, out var tr) || tr.Status != ConnectionStatus.Connected)
                        continue;

                    var (power, mode, _, _) = ResolveEffectiveTarget(cfg);
                    if (power && mode is LightingMode.Screen or LightingMode.Music or LightingMode.Blend
                        or LightingMode.Effects or LightingMode.Studio or LightingMode.Replay
                        or LightingMode.Circadian or LightingMode.PcLoad or LightingMode.Nightlight)
                    {
                        needsDynamicLoop = true;
                        break;
                    }
                }
            }
        }

        TrayVisualState trayState;
        string tooltip;
        if (connected == 0)
        {
            trayState = TrayVisualState.Disconnected;
            tooltip = Settings.EnableEcoQosWhenDisconnected
                ? "LumenSync — Disconnected (Efficiency Mode)"
                : "LumenSync — No lights connected";
        }
        else if (!anyOn)
        {
            trayState = TrayVisualState.ConnectedStandby;
            tooltip = $"LumenSync — {connected} light{(connected > 1 ? "s" : "")} in standby";
        }
        else
        {
            trayState = TrayVisualState.ConnectedActive;
            string gm = IsGameModeActive ? " · Game Mode" : "";
            tooltip = $"LumenSync — {connected} light{(connected > 1 ? "s" : "")} active{gm}";
        }
        TrayVisualStateChanged?.Invoke(trayState, tooltip);

        bool shouldUseEcoQos = Settings.EnableEcoQosWhenDisconnected && (connected == 0 || pausedByPower || (!needsDynamicLoop && !IsAnyUiVisible));
        PowerEfficiencyManager.SetEfficiencyMode(shouldUseEcoQos, dropPriorityToIdle: shouldUseEcoQos && !IsAnyUiVisible);

        bool shouldRunLoop = !pausedByPower && connected > 0 && (needsDynamicLoop || needsRoutinesTick);
        if (shouldRunLoop)
        {
            EnsureRenderLoopStarted();
        }
        else
        {
            StopRenderLoop();
            _audioCapturer.Stop();
            if (_screenSampler.HasActiveResources)
            {
                _screenSampler.ReleaseIdleResources();
            }
        }
    }

    private (bool PowerOn, LightingMode Mode, int Brightness, ModeTuningSet Tuning) ResolveEffectiveTarget(LightDeviceConfig cfg)
    {
        if (cfg.SyncGroupId is not null)
        {
            var grp = Settings.SyncGroups.FirstOrDefault(g => g.Id == cfg.SyncGroupId);
            if (grp is not null)
            {
                int scaledBright = (int)Math.Round(cfg.Brightness * (grp.MasterBrightness / 100.0));
                return (grp.PowerOn && cfg.PowerOn, grp.Mode, scaledBright, grp.Tuning);
            }
        }
        return (cfg.PowerOn, cfg.Mode, cfg.Brightness, cfg.Tuning);
    }

    private async Task ApplyAllStaticStatesAsync(bool immediate = false)
    {
        List<(LightDeviceConfig Cfg, ILightDeviceTransport Tr)> pairs = new();
        lock (_stateLock)
        {
            foreach (var cfg in Settings.Devices)
            {
                if (cfg.ReleasedForHandoff || cfg.Id == _calibratingDeviceId) continue;
                if (_transports.TryGetValue(cfg.Id, out var tr) && tr.Status == ConnectionStatus.Connected)
                {
                    pairs.Add((cfg, tr));
                }
            }
        }

        foreach (var (cfg, tr) in pairs)
        {
            await PushStaticStateForDeviceAsync(cfg, tr, immediate).ConfigureAwait(false);
        }
    }

    private async Task PushStaticStateForDeviceAsync(LightDeviceConfig cfg, ILightDeviceTransport tr, bool immediate = false, bool forceFromBlack = false)
    {
        var (power, mode, brightness, tuning) = ResolveEffectiveTarget(cfg);
        int effectiveBright = ApplyAmbientAndQuietHours(brightness);
        bool smooth = !immediate && Settings.Comfort.SmoothColorTransitions;

        if (!power || mode == LightingMode.Off)
        {
            bool currentlyLit = _previewColors.TryGetValue(cfg.Id, out var curPrev) && !IsArrayAllBlack(curPrev);
            if (smooth && currentlyLit)
            {
                BeginDeviceTransition(cfg.Id, powerOffAtEnd: true);
                EnsureRenderLoopStarted();
                return;
            }

            _transitions.TryRemove(cfg.Id, out _);
            await tr.SendPowerAsync(false, cfg.Calibration).ConfigureAwait(false);
            _previewColors[cfg.Id] = new[] { RgbColor.Black };
            return;
        }

        // Always wake hardware power state first (fixes ELK-BLEDOB staying off when powered on in Screen/Music/Blend/Effects!)
        await tr.SendPowerAsync(true, cfg.Calibration).ConfigureAwait(false);

        if (mode == LightingMode.BleHardwareEffect && tr.Transport == DeviceTransport.ElkBledomBle)
        {
            _transitions.TryRemove(cfg.Id, out _);
            await tr.SendBrightnessAsync(Math.Min(effectiveBright, Settings.Comfort.MaxBrightnessCeiling), cfg.Calibration).ConfigureAwait(false);
            await tr.SendHardwareEffectAsync(tuning.BleHardware.EffectId, tuning.BleHardware.Speed).ConfigureAwait(false);
            return;
        }

        if (smooth)
        {
            if (tr.Transport == DeviceTransport.ElkBledomBle)
            {
                await tr.SendBrightnessAsync(Math.Min(effectiveBright, Settings.Comfort.MaxBrightnessCeiling), cfg.Calibration).ConfigureAwait(false);
            }
            BeginDeviceTransition(cfg.Id, powerOffAtEnd: false, forceFromBlack: forceFromBlack);
            EnsureRenderLoopStarted();
            return;
        }

        _transitions.TryRemove(cfg.Id, out _);
        if (mode is LightingMode.Color or LightingMode.Gradient or LightingMode.DualZone or LightingMode.ReadingLight)
        {
            int ledCount = cfg.Transport == DeviceTransport.RobobloqUsb ? Math.Clamp(cfg.Calibration.LedCount, 1, 127) : 1;
            var rawBuf = new RgbColor[ledCount];
            int dummyBright = effectiveBright;
            RenderDeviceLogicalColors(cfg, mode, tuning, null, null, new Dictionary<string, RgbColor>(), null, _clock.Elapsed.TotalSeconds, rawBuf, ref dummyBright);

            var prev = _prevColors.GetOrAdd(cfg.Id, _ => new RgbColor[ledCount]);
            if (prev.Length != ledCount) { prev = new RgbColor[ledCount]; _prevColors[cfg.Id] = prev; }

            var previewArr = new RgbColor[ledCount];
            double previewScale = Math.Min(effectiveBright, Settings.Comfort.MaxBrightnessCeiling) / 100.0;
            for (int i = 0; i < ledCount; i++) previewArr[i] = rawBuf[i].Scale(previewScale);

            EffectRenderer.ApplyPostProcessing(rawBuf, prev, effectiveBright, Settings.Comfort, cfg.Calibration, 0.05, applyChannelRemap: true);
            if (cfg.Transport == DeviceTransport.RobobloqUsb)
            {
                var physical = new RgbColor[ledCount];
                EffectRenderer.ApplyStripGeometry(rawBuf, physical, cfg.Calibration);
                await tr.SendFrameAsync(physical, cfg.Calibration).ConfigureAwait(false);
            }
            else
            {
                await tr.SendSolidAsync(rawBuf[0], cfg.Calibration).ConfigureAwait(false);
            }
            _previewColors[cfg.Id] = previewArr;
        }
        else if (tr.Transport == DeviceTransport.ElkBledomBle)
        {
            // Push immediate brightness & wake frame so ELK-BLEDOB illuminates right away before first dynamic loop tick
            await tr.SendBrightnessAsync(Math.Min(effectiveBright, Settings.Comfort.MaxBrightnessCeiling), cfg.Calibration).ConfigureAwait(false);
            if (_prevColors.TryGetValue(cfg.Id, out var prevCol) && prevCol.Length > 0 && (prevCol[0].R + prevCol[0].G + prevCol[0].B) > 0)
            {
                await tr.SendSolidAsync(prevCol[0], cfg.Calibration).ConfigureAwait(false);
            }
            else
            {
                var wakeColor = EffectRenderer.ResolveSolidColor(tuning.Color).Scale(Math.Min(effectiveBright, Settings.Comfort.MaxBrightnessCeiling) / 100.0);
                await tr.SendSolidAsync(wakeColor, cfg.Calibration).ConfigureAwait(false);
            }
        }
    }

    private void EnsureRenderLoopStarted()
    {
        if (_renderTask is { IsCompleted: false }) return;
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _renderTask = Task.Run(() => RenderLoopAsync(token), token);
    }

    private void StopRenderLoop()
    {
        if (_loopCts is not null)
        {
            try { _loopCts.Cancel(); } catch { }
            _loopCts.Dispose();
            _loopCts = null;
            _renderTask = null;
        }
    }

    private async Task RenderLoopAsync(CancellationToken ct)
    {
        var audioSamples = new float[AudioFftAnalyzer.FftSize];
        var active = new List<(LightDeviceConfig Cfg, ILightDeviceTransport Tr, bool Power, LightingMode Mode, int Bright, ModeTuningSet Tuning)>(8);
        var groupAverages = new Dictionary<string, RgbColor>(4);
        var groupMinOffsetMs = new Dictionary<string, int>(4);
        var logicalBuf = new RgbColor[127];
        var targetDispBuf = new RgbColor[127];
        var smoothedDispBuf = new RgbColor[127];
        var delayedDispBuf = new RgbColor[127];
        var physicalBuf = new RgbColor[127];
        var gameBleCal = new DeviceCalibration();
        var cueZone = new StudioZone();
        double lastLoopSec = _clock.Elapsed.TotalSeconds;
        double lastScreenCaptureSec = -10.0;
        SampledScreenGrid? cachedScreenGrid = null;
        long lastPreviewPush = 0;

        while (!ct.IsCancellationRequested)
        {
            double nowSec = _clock.Elapsed.TotalSeconds;
            double dt = Math.Clamp(nowSec - lastLoopSec, 0.005, 0.25);
            lastLoopSec = nowSec;

            // Calibration 5-minute unattended safety timeout (DynamicLight parity)
            if (_calibratingDeviceId is not null && DateTimeOffset.UtcNow >= _calibrationExpiresAt)
            {
                await EndStripCalibrationAsync(restoreLighting: true).ConfigureAwait(false);
            }

            if ((DateTime.UtcNow - _lastRoutineTick).TotalSeconds >= 1.0)
            {
                _lastRoutineTick = DateTime.UtcNow;
                TickRoutinesAndSensors(1.0);
            }

            active.Clear();
            bool anyScreen = false;
            bool anyAudio = false;
            bool anyPcLoad = false;
            AudioInputSource audioSrc = AudioInputSource.SystemLoopback;
            ScreenModeSettings? primaryScreenSettings = null;
            MusicModeSettings? primaryMusicSettings = null;
            int targetFps = 30;

            lock (_stateLock)
            {
                foreach (var cfg in Settings.Devices)
                {
                    if (cfg.ReleasedForHandoff || cfg.Id == _calibratingDeviceId) continue;
                    if (!_transports.TryGetValue(cfg.Id, out var tr) || tr.Status != ConnectionStatus.Connected)
                        continue;
                    var t = ResolveEffectiveTarget(cfg);
                    active.Add((cfg, tr, t.PowerOn, t.Mode, t.Brightness, t.Tuning));

                    if (!t.PowerOn) continue;
                    if (t.Mode is LightingMode.Screen or LightingMode.Blend)
                    {
                        anyScreen = true;
                        primaryScreenSettings ??= t.Tuning.Screen;
                        targetFps = Math.Max(targetFps, Math.Clamp(t.Tuning.Screen.TargetFps, 10, 60));
                    }
                    if (t.Mode is LightingMode.Music or LightingMode.Blend)
                    {
                        anyAudio = true;
                        audioSrc = t.Tuning.Music.AudioSource;
                        primaryMusicSettings ??= t.Tuning.Music;
                    }
                    if (t.Mode == LightingMode.PcLoad) anyPcLoad = true;
                }
            }

            if (active.Count == 0)
            {
                await Task.Delay(250, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (ct.IsCancellationRequested) break;
                continue;
            }

            bool gameMode = IsGameModeActive;
            bool onBattery = Settings.BatterySaverFpsCap && PowerEfficiencyManager.IsOnBatteryPower();
            int captureFps = targetFps;
            if (gameMode)
            {
                captureFps = Math.Clamp(Settings.GameMode.GameTargetFps, 15, 60);
            }
            if (onBattery)
            {
                captureFps = Math.Min(captureFps, 20);
            }

            // Decouple LED interpolation rate (55-60 FPS on AC, 30 FPS on battery) from screen capture FPS
            // so smooth spring color transitions glide effortlessly with zero stepping or extra capture CPU cost!
            int renderFps = Math.Max(captureFps, onBattery ? 30 : 55);
            if (!_transitions.IsEmpty && !onBattery)
            {
                renderFps = Math.Max(renderFps, 55);
            }

            if (anyPcLoad)
            {
                _telemetryWatcher.SampleSystemLoad();
            }

            SampledScreenGrid? screenGrid = null;
            if (anyScreen && primaryScreenSettings is not null)
            {
                double captureInterval = 1.0 / Math.Max(10, captureFps);
                if (cachedScreenGrid is null || (nowSec - lastScreenCaptureSec) >= captureInterval - 0.002)
                {
                    cachedScreenGrid = _screenSampler.Capture(primaryScreenSettings, preferDxgi: Settings.GameMode.PreferDxgiCapture || gameMode);
                    lastScreenCaptureSec = nowSec;
                }
                screenGrid = cachedScreenGrid;
            }
            else
            {
                cachedScreenGrid = null;
                if (_screenSampler.HasActiveResources)
                {
                    _screenSampler.ReleaseIdleResources();
                }
            }

            AudioAnalysisFrame? audioFrame = null;
            if (anyAudio && primaryMusicSettings is not null)
            {
                _audioCapturer.EnsureStarted(audioSrc);
                _audioCapturer.CopyLatestMonoSamples(audioSamples);
                audioFrame = _fftAnalyzer.Analyze(audioSamples, _audioCapturer.SampleRate, primaryMusicSettings);
            }
            else if (_audioCapturer.IsRunning)
            {
                _audioCapturer.Stop();
            }

            TemporaryColorCue? activeCue = null;
            lock (_stateLock)
            {
                var utcNow = DateTimeOffset.UtcNow;
                _activeCues.RemoveAll(c => c.ExpiresAt <= utcNow);
                activeCue = _activeCues.Count > 0 ? _activeCues[^1] : null;
            }

            groupAverages.Clear();
            groupMinOffsetMs.Clear();
            foreach (var item in active)
            {
                if (item.Cfg.SyncGroupId is string gid)
                {
                    int off = Math.Clamp(item.Cfg.GroupSyncOffsetMs, -500, 500);
                    groupMinOffsetMs[gid] = groupMinOffsetMs.TryGetValue(gid, out int curMin) ? Math.Min(curMin, off) : off;
                }
            }
            RgbColor? primaryRobobloqAvg = null;
            bool anyTransitionCompleted = false;

            // Process Robobloq USB strips before ELK-BLEDOM BLE strips in-place (zero LINQ allocations)
            active.Sort(static (a, b) =>
                (a.Cfg.Transport == DeviceTransport.RobobloqUsb ? 0 : 1)
                .CompareTo(b.Cfg.Transport == DeviceTransport.RobobloqUsb ? 0 : 1));

            foreach (var item in active)
            {
                _transitions.TryGetValue(item.Cfg.Id, out var transition);

                // Smooth fade-to-off transition handling (reuses pre-allocated frame buffers)
                if (transition is { PowerOffAtEnd: true })
                {
                    int offLeds = item.Cfg.Transport == DeviceTransport.RobobloqUsb
                        ? Math.Clamp(item.Cfg.Calibration.LedCount, 1, 127)
                        : 1;
                    double rawT = transition.DurationSec <= 0.001
                        ? 1.0
                        : Math.Clamp((nowSec - transition.StartTimeSec) / transition.DurationSec, 0.0, 1.0);
                    double easedT = 1.0 - Math.Pow(1.0 - rawT, 3.0);

                    var offPrev = _prevColors.GetOrAdd(item.Cfg.Id, _ => new RgbColor[offLeds]);
                    if (offPrev.Length != offLeds) { offPrev = new RgbColor[offLeds]; _prevColors[item.Cfg.Id] = offPrev; }

                    for (int i = 0; i < offLeds; i++)
                    {
                        var startCol = SampleTransitionStart(transition.StartDisplayColors, i, offLeds);
                        var blended = RgbColor.Lerp(startCol, RgbColor.Black, easedT);
                        smoothedDispBuf[i] = blended;
                        offPrev[i] = blended;
                        logicalBuf[i] = item.Cfg.Calibration.ColorMatrix.Apply(blended).RemapChannels(item.Cfg.Calibration.ChannelOrder);
                    }

                    UpdatePreviewColorsInPlace(item.Cfg.Id, smoothedDispBuf.AsSpan(0, offLeds));

                    if (item.Cfg.Transport == DeviceTransport.RobobloqUsb)
                    {
                        EffectRenderer.ApplyStripGeometry(logicalBuf.AsSpan(0, offLeds), physicalBuf.AsSpan(0, offLeds), item.Cfg.Calibration);
                        await item.Tr.SendFrameAsync(physicalBuf.AsMemory(0, offLeds), item.Cfg.Calibration, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await item.Tr.SendSolidAsync(logicalBuf[0], item.Cfg.Calibration, ct).ConfigureAwait(false);
                    }

                    if (rawT >= 1.0)
                    {
                        _transitions.TryRemove(item.Cfg.Id, out _);
                        _smoothers.GetOrAdd(item.Cfg.Id, _ => new DeviceColorSmoother()).ResetTo(RgbColor.Black, offLeds);
                        await item.Tr.SendPowerAsync(false, item.Cfg.Calibration, ct).ConfigureAwait(false);
                        _previewColors[item.Cfg.Id] = new[] { RgbColor.Black };
                        anyTransitionCompleted = true;
                    }
                    continue;
                }

                if (!item.Power || item.Mode is LightingMode.Off or LightingMode.BleHardwareEffect)
                    continue;

                if (item.Mode != LightingMode.Nightlight)
                    _nightlightStartSec.TryRemove(item.Cfg.Id, out _);

                if (item.Mode is LightingMode.Color or LightingMode.Gradient or LightingMode.DualZone or LightingMode.ReadingLight
                    && activeCue is null && transition is null)
                    continue;

                // Game Mode BLE wireless discipline: optionally pause BLE chatter during games
                if (gameMode && item.Cfg.Transport == DeviceTransport.ElkBledomBle && Settings.GameMode.PauseBleDuringGames)
                    continue;

                int ledCount = item.Cfg.Transport == DeviceTransport.RobobloqUsb
                    ? Math.Clamp(item.Cfg.Calibration.LedCount, 1, 127)
                    : 1;

                Array.Clear(logicalBuf, 0, ledCount);
                int overrideBright = item.Bright;
                RenderDeviceLogicalColors(item.Cfg, item.Mode, item.Tuning, screenGrid, audioFrame, groupAverages, primaryRobobloqAvg, nowSec, logicalBuf.AsSpan(0, ledCount), ref overrideBright);

                if (activeCue is not null)
                {
                    cueZone.SelectionKind = activeCue.Zone;
                    for (int i = 0; i < ledCount; i++)
                    {
                        if (EffectRenderer.ZoneContainsLed(cueZone, i, ledCount, item.Cfg.Calibration))
                            logicalBuf[i] = activeCue.Color;
                    }
                }

                if (item.Cfg.Transport == DeviceTransport.RobobloqUsb)
                {
                    long ar = 0, ag = 0, ab = 0;
                    for (int i = 0; i < ledCount; i++) { ar += logicalBuf[i].R; ag += logicalBuf[i].G; ab += logicalBuf[i].B; }
                    var avg = new RgbColor((byte)(ar / ledCount), (byte)(ag / ledCount), (byte)(ab / ledCount));
                    primaryRobobloqAvg ??= avg;
                    if (item.Cfg.SyncGroupId is not null) groupAverages[item.Cfg.SyncGroupId] = avg;
                }

                if (_isRecordingSequence && _activeRecording is not null && item.Cfg.Transport == DeviceTransport.RobobloqUsb)
                {
                    double elapsed = nowSec - _recordingStartSec;
                    if (elapsed >= RgbSequenceRecording.MaxDurationSeconds)
                    {
                        StopAndSaveSequenceRecording();
                    }
                    else
                    {
                        byte[] packed = new byte[ledCount * 3];
                        for (int i = 0; i < ledCount; i++)
                        {
                            packed[i * 3 + 0] = logicalBuf[i].R;
                            packed[i * 3 + 1] = logicalBuf[i].G;
                            packed[i * 3 + 2] = logicalBuf[i].B;
                        }
                        _activeRecording.LedCount = ledCount;
                        _activeRecording.Frames.Add(new RgbSequenceFrame { TimeSeconds = elapsed, PackedRgb = packed });
                    }
                }

                int effectiveBright = ApplyAmbientAndQuietHours(overrideBright);
                var prev = _prevColors.GetOrAdd(item.Cfg.Id, _ => new RgbColor[ledCount]);
                if (prev.Length != ledCount)
                {
                    prev = new RgbColor[ledCount];
                    _prevColors[item.Cfg.Id] = prev;
                }

                var smoother = _smoothers.GetOrAdd(item.Cfg.Id, _ => new DeviceColorSmoother());
                bool capturePreview = !gameMode || !Settings.GameMode.PauseUiPreviewWhileGaming;

                int relDelayMs = 0;
                if (item.Cfg.SyncGroupId is string delayGid && groupMinOffsetMs.TryGetValue(delayGid, out int minOff))
                {
                    relDelayMs = Math.Clamp(item.Cfg.GroupSyncOffsetMs - minOff, 0, 1000);
                }
                double relDelaySec = relDelayMs / 1000.0;

                if (transition is not null)
                {
                    // Smooth cubic ease-out color/brightness/mode crossfade from StartDisplayColors -> target
                    double rawT = transition.DurationSec <= 0.001
                        ? 1.0
                        : Math.Clamp((nowSec - transition.StartTimeSec) / transition.DurationSec, 0.0, 1.0);
                    double easedT = 1.0 - Math.Pow(1.0 - rawT, 3.0);

                    int cappedBright = Math.Min(Math.Clamp(effectiveBright, 0, 100), Math.Clamp(Settings.Comfort.MaxBrightnessCeiling, 10, 100));
                    double targetScale = cappedBright / 100.0;
                    byte minGlow = (byte)Math.Clamp(Math.Round(Settings.Comfort.MinimumAmbientGlow / 100.0 * 255.0), 0, 51);

                    for (int i = 0; i < ledCount; i++)
                    {
                        var tgt = logicalBuf[i].Scale(targetScale);
                        if (minGlow > 0 && tgt.R < minGlow && tgt.G < minGlow && tgt.B < minGlow)
                            tgt = new RgbColor(Math.Max(tgt.R, minGlow), Math.Max(tgt.G, minGlow), Math.Max(tgt.B, minGlow));

                        var startCol = SampleTransitionStart(transition.StartDisplayColors, i, ledCount);
                        var blended = RgbColor.Lerp(startCol, tgt, easedT);
                        smoothedDispBuf[i] = blended;
                        prev[i] = blended;
                    }

                    smoother.SyncFromDisplay(smoothedDispBuf.AsSpan(0, ledCount));

                    ReadOnlySpan<RgbColor> dispOut = smoothedDispBuf.AsSpan(0, ledCount);
                    if (relDelayMs > 0)
                    {
                        var delayBuf = _syncDelayBuffers.GetOrAdd(item.Cfg.Id, _ => new SyncDelayBuffer());
                        delayBuf.PushAndSample(nowSec, dispOut, relDelaySec, delayedDispBuf.AsSpan(0, ledCount));
                        dispOut = delayedDispBuf.AsSpan(0, ledCount);
                    }
                    else if (_syncDelayBuffers.TryRemove(item.Cfg.Id, out var oldDelay))
                    {
                        oldDelay.Clear();
                    }

                    for (int i = 0; i < ledCount; i++)
                    {
                        logicalBuf[i] = item.Cfg.Calibration.ColorMatrix.Apply(dispOut[i]).RemapChannels(item.Cfg.Calibration.ChannelOrder);
                    }

                    if (capturePreview)
                    {
                        UpdatePreviewColorsInPlace(item.Cfg.Id, dispOut);
                    }

                    if ((nowSec - transition.StartTimeSec) >= transition.DurationSec + relDelaySec)
                    {
                        _transitions.TryRemove(item.Cfg.Id, out _);
                        anyTransitionCompleted = true;
                    }
                }
                else
                {
                    // Compute post-brightness target display RGBs cleanly (no pre/post-brightness mismatch!)
                    int cappedBright = Math.Min(Math.Clamp(effectiveBright, 0, 100), Math.Clamp(Settings.Comfort.MaxBrightnessCeiling, 10, 100));
                    double targetScale = cappedBright / 100.0;
                    byte minGlow = (byte)Math.Clamp(Math.Round(Settings.Comfort.MinimumAmbientGlow / 100.0 * 255.0), 0, 51);

                    for (int i = 0; i < ledCount; i++)
                    {
                        var c = logicalBuf[i].Scale(targetScale);
                        if (minGlow > 0 && c.R < minGlow && c.G < minGlow && c.B < minGlow)
                            c = new RgbColor(Math.Max(c.R, minGlow), Math.Max(c.G, minGlow), Math.Max(c.B, minGlow));
                        targetDispBuf[i] = c;
                    }

                    // Critically damped float spring smoother: eliminates first-frame color jumps on sudden screen cuts!
                    double smoothTimeSec = 0.0;
                    if (item.Mode is LightingMode.Screen or LightingMode.Blend)
                    {
                        double slider = Math.Clamp(item.Tuning.Screen.Smoothing, 0.0, 0.95);
                        double baseTime = DeviceColorSmoother.SliderToSmoothTimeSeconds(slider);
                        if (gameMode && Settings.GameMode.DirectReactCurve)
                        {
                            smoothTimeSec = Math.Min(0.11, baseTime);
                        }
                        else if (Settings.Comfort.SmoothColorTransitions && slider > 0.01)
                        {
                            double comfortFloor = Math.Clamp(Settings.Comfort.ColorTransitionMs, 80, 2000) / 1000.0 * 0.72;
                            smoothTimeSec = Math.Max(baseTime, comfortFloor);
                        }
                        else
                        {
                            smoothTimeSec = baseTime;
                        }
                    }
                    else if (item.Mode == LightingMode.Effects)
                    {
                        smoothTimeSec = DeviceColorSmoother.SliderToSmoothTimeSeconds(item.Tuning.Effects.Smoothing);
                    }
                    else if (item.Mode is LightingMode.PcLoad or LightingMode.Circadian or LightingMode.Studio or LightingMode.Nightlight)
                    {
                        smoothTimeSec = Settings.Comfort.SmoothColorTransitions ? 0.28 : 0.0;
                    }

                    double maxSpeed = Settings.Comfort.FlashSofteningEnabled
                        ? Math.Max(20.0, Settings.Comfort.MaxChangePerSecond)
                        : double.PositiveInfinity;

                    smoother.Step(targetDispBuf.AsSpan(0, ledCount), smoothedDispBuf.AsSpan(0, ledCount), smoothTimeSec, dt, maxSpeed);

                    ReadOnlySpan<RgbColor> dispOut = smoothedDispBuf.AsSpan(0, ledCount);
                    if (relDelayMs > 0)
                    {
                        var delayBuf = _syncDelayBuffers.GetOrAdd(item.Cfg.Id, _ => new SyncDelayBuffer());
                        delayBuf.PushAndSample(nowSec, dispOut, relDelaySec, delayedDispBuf.AsSpan(0, ledCount));
                        dispOut = delayedDispBuf.AsSpan(0, ledCount);
                    }
                    else if (_syncDelayBuffers.TryRemove(item.Cfg.Id, out var oldDelay))
                    {
                        oldDelay.Clear();
                    }

                    for (int i = 0; i < ledCount; i++)
                    {
                        prev[i] = dispOut[i];
                        logicalBuf[i] = item.Cfg.Calibration.ColorMatrix.Apply(dispOut[i]).RemapChannels(item.Cfg.Calibration.ChannelOrder);
                    }

                    if (capturePreview)
                    {
                        UpdatePreviewColorsInPlace(item.Cfg.Id, dispOut);
                    }
                }

                var calForSend = item.Cfg.Calibration;
                if (gameMode && item.Cfg.Transport == DeviceTransport.ElkBledomBle && Settings.GameMode.ThrottleBleDuringGames)
                {
                    // Temporarily cap BLE rate during games so wireless peripherals get zero interference (reuses pre-allocated instance)
                    gameBleCal.ElkVariant = item.Cfg.Calibration.ElkVariant;
                    gameBleCal.BleMaxHz = Math.Min(item.Cfg.Calibration.BleMaxHz, Settings.GameMode.GameBleMaxHz);
                    gameBleCal.BleDeltaThreshold = Math.Max(item.Cfg.Calibration.BleDeltaThreshold, 4);
                    calForSend = gameBleCal;
                }

                bool sent;
                if (item.Cfg.Transport == DeviceTransport.RobobloqUsb)
                {
                    EffectRenderer.ApplyStripGeometry(logicalBuf.AsSpan(0, ledCount), physicalBuf.AsSpan(0, ledCount), item.Cfg.Calibration);
                    sent = await item.Tr.SendFrameAsync(physicalBuf.AsMemory(0, ledCount), item.Cfg.Calibration, ct).ConfigureAwait(false);
                }
                else
                {
                    sent = await item.Tr.SendSolidAsync(logicalBuf[0], calForSend, ct).ConfigureAwait(false);
                }

                if (sent)
                {
                    long ts = Stopwatch.GetTimestamp();
                    if (_lastFrameTicks.TryGetValue(item.Cfg.Id, out long prevTs) && ts > prevTs)
                    {
                        double instFps = (double)Stopwatch.Frequency / (ts - prevTs);
                        _deviceFps[item.Cfg.Id] = _deviceFps.TryGetValue(item.Cfg.Id, out var oldFps)
                            ? oldFps * 0.8 + instFps * 0.2
                            : instFps;
                    }
                    _lastFrameTicks[item.Cfg.Id] = ts;
                }
            }

            long previewNow = Stopwatch.GetTimestamp();
            bool shouldEmitPreview = IsAnyUiVisible && (!gameMode || !Settings.GameMode.PauseUiPreviewWhileGaming);
            if (shouldEmitPreview && (anyTransitionCompleted || (previewNow - lastPreviewPush) > Stopwatch.Frequency / 18))
            {
                lastPreviewPush = previewNow;
                PreviewUpdated?.Invoke(GetDeviceSnapshots());
            }

            if (anyTransitionCompleted)
            {
                // Re-evaluate whether the render loop can now stop and re-enter EcoQoS
                EvaluatePowerAndLoopState();
            }

            int delayMs = Math.Clamp(1000 / Math.Max(10, renderFps), 14, 100);
            double frameElapsedMs = (_clock.Elapsed.TotalSeconds - nowSec) * 1000.0;
            if (frameElapsedMs > delayMs * 1.8)
            {
                foreach (var tr in _transports.Values) tr.Telemetry.MissedDeadlines++;
            }

            int sleepMs = Math.Max(4, delayMs - (int)frameElapsedMs);
            await Task.Delay(sleepMs, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ct.IsCancellationRequested) break;
        }
    }

    private void RenderDeviceLogicalColors(
        LightDeviceConfig cfg,
        LightingMode mode,
        ModeTuningSet tuning,
        SampledScreenGrid? screenGrid,
        AudioAnalysisFrame? audioFrame,
        Dictionary<string, RgbColor> groupAverages,
        RgbColor? primaryRobobloqAvg,
        double nowSec,
        Span<RgbColor> leds,
        ref int overrideBrightness)
    {
        switch (mode)
        {
            case LightingMode.Color:
                leds.Fill(EffectRenderer.ResolveSolidColor(tuning.Color));
                break;

            case LightingMode.Screen:
                if (screenGrid is { HasValidFrame: true })
                {
                    if (cfg.Transport == DeviceTransport.ElkBledomBle)
                    {
                        RgbColor? grpAvg = cfg.SyncGroupId is not null && groupAverages.TryGetValue(cfg.SyncGroupId, out var ga)
                            ? ga : primaryRobobloqAvg;
                        leds[0] = ScreenSampler.SampleForBle(screenGrid, cfg.Calibration.BleSamplingMode, tuning.Screen, grpAvg);
                    }
                    else
                    {
                        ScreenSampler.MapGridToStrip(screenGrid, cfg.Calibration, tuning.Screen, leds);
                    }
                }
                break;

            case LightingMode.Music:
                if (audioFrame.HasValue)
                {
                    AudioFftAnalyzer.RenderMusic(audioFrame.Value, tuning.Music, nowSec, leds);
                }
                break;

            case LightingMode.Blend:
                bool hasScr = screenGrid is { HasValidFrame: true };
                bool hasAud = audioFrame.HasValue;

                if (hasScr)
                {
                    if (cfg.Transport == DeviceTransport.ElkBledomBle)
                    {
                        RgbColor? grpAvg = cfg.SyncGroupId is not null && groupAverages.TryGetValue(cfg.SyncGroupId, out var ga)
                            ? ga : primaryRobobloqAvg;
                        leds[0] = ScreenSampler.SampleForBle(screenGrid!, cfg.Calibration.BleSamplingMode, tuning.Screen, grpAvg);
                    }
                    else
                    {
                        ScreenSampler.MapGridToStrip(screenGrid!, cfg.Calibration, tuning.Screen, leds);
                    }

                    if (hasAud)
                    {
                        double screenWeight = Math.Clamp(tuning.Blend.ScreenWeight, 0.1, 1.0);
                        if (screenWeight < 0.995)
                        {
                            Span<RgbColor> musicBuf = leds.Length <= 128 ? stackalloc RgbColor[leds.Length] : new RgbColor[leds.Length];
                            AudioFftAnalyzer.RenderMusic(audioFrame!.Value, tuning.Music, nowSec, musicBuf);
                            for (int i = 0; i < leds.Length; i++)
                                leds[i] = RgbColor.Lerp(musicBuf[i], leds[i], screenWeight);
                        }

                        double depth = Math.Clamp(tuning.Blend.AudioBrightnessDepth, 0, 1);
                        double audioMod = (1.0 - depth) + depth * Math.Clamp(audioFrame!.Value.RmsLevel * 0.9 + audioFrame.Value.BeatIntensity * 0.45, 0.1, 1.35);
                        for (int i = 0; i < leds.Length; i++) leds[i] = leds[i].Scale(audioMod);
                    }
                }
                else if (hasAud && tuning.Blend.KeepRunningIfOneSourceFails)
                {
                    AudioFftAnalyzer.RenderMusic(audioFrame!.Value, tuning.Music, nowSec, leds);
                }
                break;

            case LightingMode.Effects:
                EffectRenderer.RenderBuiltInEffect(tuning.Effects, nowSec, leds);
                break;

            case LightingMode.Studio:
                EffectRenderer.RenderStudio(tuning.Studio, cfg.Calibration, nowSec, leds);
                break;

            case LightingMode.Replay:
                RenderSequenceReplay(tuning.Replay, nowSec, leds);
                break;

            case LightingMode.Circadian:
                EffectRenderer.RenderCircadian(tuning.Circadian, DateTime.Now, leds, out int circadianBright);
                overrideBrightness = circadianBright;
                break;

            case LightingMode.PcLoad:
                EffectRenderer.RenderPcLoad(tuning.PcLoad, _telemetryWatcher.LastCpuPercent, _telemetryWatcher.LastRamPercent, leds);
                break;

            case LightingMode.Gradient:
                EffectRenderer.RenderGradient(tuning.Gradient, leds);
                break;

            case LightingMode.DualZone:
                EffectRenderer.RenderDualZone(tuning.DualZone, cfg.Calibration, leds);
                break;

            case LightingMode.ReadingLight:
                EffectRenderer.RenderReadingLight(tuning.ReadingLight, cfg.Calibration, leds);
                break;

            case LightingMode.Nightlight:
                {
                    double startSec = _nightlightStartSec.GetOrAdd(cfg.Id, _ => nowSec);
                    EffectRenderer.RenderNightlight(tuning.Nightlight, nowSec, Math.Max(0.0, nowSec - startSec), leds, out int nightBright, out bool fadeComplete);
                    overrideBrightness = nightBright;
                    if (fadeComplete)
                    {
                        _nightlightStartSec.TryRemove(cfg.Id, out _);
                        _ = SetDevicePowerAsync(cfg.Id, false);
                    }
                }
                break;
        }
    }

    private void RenderSequenceReplay(ReplayModeSettings replay, double nowSec, Span<RgbColor> leds)
    {
        if (string.IsNullOrWhiteSpace(replay.SequenceFilePath) || !File.Exists(replay.SequenceFilePath))
            return;

        if (!_loadedSequences.TryGetValue(replay.SequenceFilePath, out var seq))
        {
            try
            {
                seq = JsonSerializer.Deserialize(File.ReadAllText(replay.SequenceFilePath), LumenSyncJsonContext.Default.RgbSequenceRecording);
                if (seq is not null) _loadedSequences[replay.SequenceFilePath] = seq;
            }
            catch { return; }
        }
        if (seq is null || seq.Frames.Count == 0) return;

        double start = Math.Clamp(replay.TrimStartSeconds, 0, seq.DurationSeconds);
        double end = Math.Clamp(replay.TrimEndSeconds, start + 0.1, Math.Max(start + 0.1, seq.DurationSeconds));
        double span = Math.Max(0.1, end - start);
        double t = nowSec * Math.Clamp(replay.SpeedMultiplier, 0.1, 4.0);
        double pos = replay.Loop ? start + (t % span) : Math.Min(end, start + t);
        seq.SampleAt(pos, leds, replay.RemapToCurrentStrip);
    }

    private void TickRoutinesAndSensors(double dtSeconds)
    {
        // 1. Auto-detect Fullscreen / Whitelisted Games for Game Mode
        if (Settings.GameMode.ActivationPolicy != GameModeActivationPolicy.ManualOnly)
        {
            bool wasGame = _autoGameDetected;
            _autoGameDetected = _telemetryWatcher.IsGameCurrentlyFocused(Settings.GameMode, out _detectedGameProc);
            if (_autoGameDetected != wasGame)
            {
                RecordHistory("GameMode", _autoGameDetected ? $"Auto-engaged Game Mode ({_detectedGameProc})" : "Exited auto Game Mode");
                StateChanged?.Invoke();
            }
        }
        else
        {
            _autoGameDetected = false;
        }

        // 2. Ambient light sensor (hardware, external JSON file, or manual external lux with exponential smoothing)
        if (Settings.AmbientSensor.Enabled)
        {
            double? rawLux = null;
            if (Settings.AmbientSensor.WatchExternalLuxFile)
                rawLux = _telemetryWatcher.TryReadExternalLuxFile(Settings.AmbientSensor, dtSeconds);
            else if (Settings.AmbientSensor.UseExternalLux)
                rawLux = _telemetryWatcher.ApplyExponentialSmoothing(Settings.AmbientSensor.ExternalLux, Settings.AmbientSensor.SmoothingSeconds, dtSeconds);
            else
            {
                var hw = _sensorWatcher.TryReadHardwareLux();
                if (hw.HasValue) rawLux = _telemetryWatcher.ApplyExponentialSmoothing(hw.Value, Settings.AmbientSensor.SmoothingSeconds, dtSeconds);
            }
            LatestAmbientLux = rawLux;
        }

        // 3. Focus / Break timer
        if (FocusTimer.IsRunning)
        {
            FocusTimer.Remaining -= TimeSpan.FromSeconds(1);
            if (FocusTimer.Remaining <= TimeSpan.Zero)
            {
                FocusTimer.IsBreakPhase = !FocusTimer.IsBreakPhase;
                FocusTimer.Remaining = TimeSpan.FromMinutes(FocusTimer.IsBreakPhase ? FocusTimer.BreakMinutes : FocusTimer.FocusMinutes);
                RgbColor.TryParseHex(FocusTimer.IsBreakPhase ? FocusTimer.BreakCueHex : FocusTimer.FocusCueHex, out var cueCol);
                TriggerTemporaryCue(cueCol, 3000, ZoneSelectionKind.All, FocusTimer.IsBreakPhase ? "Break started" : "Focus started");
                StateChanged?.Invoke();
            }
        }

        // 4. Weekday Schedules (offline scenes only)
        var now = DateTime.Now;
        if (now.Minute != _lastScheduleCheckMinute.Minute || now.Hour != _lastScheduleCheckMinute.Hour)
        {
            _lastScheduleCheckMinute = now;
            List<ScheduleRule> due;
            lock (_stateLock)
            {
                due = Settings.Schedules
                    .Where(s => s.Enabled && s.MatchesDay(now.DayOfWeek) && s.Hour == now.Hour && s.Minute == now.Minute)
                    .ToList();
            }

            foreach (var rule in due)
            {
                if (rule.TurnOffInstead)
                {
                    _ = rule.TargetDeviceId is null ? SetAllPowerAsync(false) : SetDevicePowerAsync(rule.TargetDeviceId, false);
                }
                else if (!string.IsNullOrWhiteSpace(rule.SceneId))
                {
                    _ = ApplySceneAsync(rule.SceneId, rule.TargetDeviceId, allowCaptureModes: false);
                }
            }
        }

        // 5. Foreground application / Game & Media profiles
        bool hasAppRules;
        lock (_stateLock) hasAppRules = Settings.AppRules.Any(r => r.Enabled);
        if (hasAppRules)
        {
            var proc = AmbientAndAppWatcher.GetForegroundProcessName();
            if (!string.IsNullOrWhiteSpace(proc) && !proc.Equals(_lastForegroundProc, StringComparison.OrdinalIgnoreCase))
            {
                _lastForegroundProc = proc;
                AppSceneRule? matched;
                lock (_stateLock)
                {
                    matched = Settings.AppRules.FirstOrDefault(r =>
                        r.Enabled && !string.IsNullOrWhiteSpace(r.ProcessName) &&
                        proc.Equals(r.ProcessName, StringComparison.OrdinalIgnoreCase));
                }
                if (matched is not null)
                {
                    _ = ApplySceneAsync(matched.SceneId, matched.TargetDeviceId, allowCaptureModes: true);
                }
            }
        }
    }

    private int ApplyAmbientAndQuietHours(int requestedBrightness)
    {
        int b = Math.Clamp(requestedBrightness, 0, 100);

        if (Settings.AmbientSensor.Enabled && !_alsManualOverride)
        {
            if (LatestAmbientLux.HasValue)
            {
                double lux = LatestAmbientLux.Value;
                double t = Math.Clamp((lux - Settings.AmbientSensor.MinLux) / Math.Max(1.0, Settings.AmbientSensor.MaxLux - Settings.AmbientSensor.MinLux), 0, 1);
                double factor = (Settings.AmbientSensor.MinBrightnessPercent + t * (Settings.AmbientSensor.MaxBrightnessPercent - Settings.AmbientSensor.MinBrightnessPercent)) / 100.0;
                b = (int)Math.Round(b * factor);
            }
            else
            {
                b = (int)Math.Round(b * (Settings.AmbientSensor.FallbackBrightnessPercent / 100.0));
            }
        }

        if (Settings.QuietHours.IsActiveAt(TimeOnly.FromDateTime(DateTime.Now)))
        {
            b = Math.Min(b, Settings.QuietHours.MaxBrightnessPercent);
        }

        return Math.Clamp(b, 0, 100);
    }

    private void UpdatePreviewColorsInPlace(string deviceId, ReadOnlySpan<RgbColor> source)
    {
        if (!_previewColors.TryGetValue(deviceId, out var dst) || dst.Length != source.Length)
        {
            dst = new RgbColor[source.Length];
            _previewColors[deviceId] = dst;
        }
        source.CopyTo(dst);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingMemoryTrim();
        CancelDebouncedSave();
        _usbHotPlugRetryCts?.Cancel();
        _usbHotPlugRetryCts?.Dispose();
        StopRenderLoop();
        _audioCapturer.Dispose();
        _screenSampler.Dispose();
        foreach (var tr in _transports.Values)
        {
            await tr.DisposeAsync().ConfigureAwait(false);
        }
        _transports.Clear();
        _usbRefreshLock.Dispose();
    }
}
