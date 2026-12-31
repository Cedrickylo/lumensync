using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Process-agnostic lighting engine contract implemented both locally by <c>LumenSyncEngine</c>
/// (in the headless engine process) and remotely by <c>RemoteEngineClient</c> (in the WinUI 3 UI process).
/// </summary>
public interface ILumenSyncEngine : IAsyncDisposable
{
    AppSettings Settings { get; }
    FocusTimerState FocusTimer { get; }
    int ConnectedDeviceCount { get; }
    bool AnyLightOn { get; }
    bool IsRecordingSequence { get; }
    double RecordingElapsedSeconds { get; }
    bool HasHardwareLightSensor { get; }
    bool IsAlsManualOverridden { get; }
    double? LatestAmbientLux { get; }
    bool IsGameModeActive { get; }
    string? ActiveGameProcess { get; }
    double LastCpuPercent { get; }
    double LastRamPercent { get; }
    string ActiveCaptureBackend { get; }
    bool IsCalibrating { get; }
    bool IsEcoQosActive { get; }
    bool IsConnectedToEngine { get; }
    int EngineProcessId { get; }
    int CaptureProcessId { get; }
    int EngineRestartCount { get; }
    int CaptureRestartCount { get; }
    string LastMainNavTag { get; set; }
    AvailableUpdateInfo? AvailableUpdate { get; }
    UpdateCheckStatus LastUpdateCheckStatus { get; }
    string LastUpdateStatusMessage { get; }

    event Action? StateChanged;
    event Action<IReadOnlyList<LightDeviceSnapshot>>? PreviewUpdated;

    Task StartAsync();
    void SetMainWindowVisibility(bool visible);
    void SetQuickControlsVisibility(bool visible);
    void RequestBackgroundMemoryTrim();
    void ToggleManualGameMode();
    void NotifyManualBrightnessEdit();
    void ResumeAmbientSensor();

    Task RefreshUsbDevicesAsync(bool isHotPlug = false);
    Task<(bool Detected, int LedCount, StripSidesCoverage SuggestedSides)> AutoDetectRobobloqHardwareAsync(string deviceId);
    void StartStripCalibration(string deviceId);
    Task HighlightCalibrationLedAsync(string deviceId, int ledIndex, int totalLeds, StripDirection dir, int offset);
    Task HighlightCalibrationSidesPreviewAsync(string deviceId, int totalLeds, StripSidesCoverage sides, StripDirection dir, int offset);
    Task EndStripCalibrationAsync(bool restoreLighting);
    Task<bool> SendPinOrderTestColorAsync(string deviceId, RgbColor rawRgb);
    Task<string?> ReleaseDeviceForHandoffAsync(string deviceId);
    Task ReclaimReleasedDeviceAsync(string deviceId);
    Task<List<DiscoveredLightDevice>> ScanBleDevicesAsync(int seconds = 5, CancellationToken ct = default);
    Task<bool> ConnectBleDeviceAsync(DiscoveredLightDevice discovered, CancellationToken ct = default);
    Task DisconnectDeviceAsync(string deviceId);
    Task RemoveSavedDeviceAsync(string deviceId);

    LightDeviceConfig? FindDeviceConfig(string id);
    SyncGroupConfig EnsureDefaultSyncGroup();
    void SetDeviceSyncGroup(string deviceId, string? syncGroupId);
    void SetDeviceGroupSyncOffset(string deviceId, int offsetMs, bool debounceSave = true);
    SyncGroupConfig CreateSyncGroup(string name);
    void DeleteSyncGroup(string groupId);
    void ResetNightlightTimer(string? deviceId = null);

    Task SetAllPowerAsync(bool on, bool immediate = false);
    Task SetDevicePowerAsync(string deviceId, bool on);
    Task SetDeviceModeAsync(string deviceId, LightingMode mode);
    Task SetAllModeAsync(LightingMode mode);
    Task ApplySceneAsync(string sceneId, string? targetDeviceId = null, bool allowCaptureModes = true);
    void TriggerTemporaryCue(RgbColor color, int durationMs, ZoneSelectionKind zone = ZoneSelectionKind.All, string reason = "");
    void NotifySettingsMutated(bool debounceSave = false);
    void SaveSettings();
    void ClearHistory();

    void StartSequenceRecording(int ledCount = 65);
    string? StopAndSaveSequenceRecording();
    List<string> ListSavedSequenceFiles();

    void StartFocusTimer(int focusMinutes, int breakMinutes);
    void StopFocusTimer();
    void HandleGameEvent(string game, string eventName);

    List<LightDeviceSnapshot> GetDeviceSnapshots();
    void SyncIntegrationsFromSettings();
    string ExportCs2GsiConfig();
    Task<UpdateCheckOutcome> CheckForUpdatesAsync(bool isManual = true, CancellationToken ct = default);
    void SkipUpdateVersion(string version);
    void DismissAvailableUpdateBanner();
    Task RequestQuitAsync();
}
