using System.Text.Json.Serialization;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

public sealed class DiagnosticsDeviceEntry
{
    public int Slot { get; init; }
    public string Transport { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Mode { get; init; } = string.Empty;
    public int LedCount { get; init; }
    public bool PowerOn { get; init; }
    public bool Grouped { get; init; }
    public double Fps { get; init; }
}

public sealed class DiagnosticsReport
{
    public string App { get; init; } = "LumenSync";
    public string Version { get; init; } = AppVersionInfo.CurrentVersion;
    public string Runtime { get; init; } = string.Empty;
    public string OsVersion { get; init; } = string.Empty;
    public bool EcoQosActive { get; init; }
    public int DeviceCount { get; init; }
    public List<DiagnosticsDeviceEntry> Devices { get; init; } = [];
    public int SceneCount { get; init; }
    public int ScheduleCount { get; init; }
    public int AppRuleCount { get; init; }
    public bool Cs2TelemetryEnabled { get; init; }
}

/// <summary>
/// Compile-time System.Text.Json source-generation context eliminating runtime JSON reflection,
/// reducing startup latency and memory usage, and enabling trim-safe publishing on .NET 11.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ModeTuningSet))]
[JsonSerializable(typeof(ScenePreset))]
[JsonSerializable(typeof(ScenePaletteExportBundle))]
[JsonSerializable(typeof(UsbHandoffBundle))]
[JsonSerializable(typeof(RgbSequenceRecording))]
[JsonSerializable(typeof(DiagnosticsReport))]
[JsonSerializable(typeof(UpdateSettings))]
[JsonSerializable(typeof(AvailableUpdateInfo))]
[JsonSerializable(typeof(UpdateCheckOutcome))]
[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(GitHubAssetDto))]
public partial class LumenSyncJsonContext : JsonSerializerContext;

/// <summary>
/// Compact (non-indented) source-generated JSON context for low-latency Named Pipe IPC
/// and compact disk storage (e.g. recorded sequences), cutting serialization CPU, memory, and I/O.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(SyncGroupConfig))]
[JsonSerializable(typeof(DiscoveredLightDevice))]
[JsonSerializable(typeof(RgbSequenceRecording))]
[JsonSerializable(typeof(IpcEnvelope))]
[JsonSerializable(typeof(IpcRegisterClientRequest))]
[JsonSerializable(typeof(IpcEngineStateDto))]
[JsonSerializable(typeof(IpcPreviewBatchDto))]
[JsonSerializable(typeof(IpcTrayUpdateDto))]
[JsonSerializable(typeof(IpcPushSettingsRequest))]
[JsonSerializable(typeof(IpcPowerRequest))]
[JsonSerializable(typeof(IpcModeRequest))]
[JsonSerializable(typeof(IpcApplySceneRequest))]
[JsonSerializable(typeof(IpcSyncGroupAssignRequest))]
[JsonSerializable(typeof(IpcGroupOffsetRequest))]
[JsonSerializable(typeof(IpcCalibrationLedRequest))]
[JsonSerializable(typeof(IpcPinOrderTestRequest))]
[JsonSerializable(typeof(IpcAutoDetectResult))]
[JsonSerializable(typeof(IpcTriggerCueRequest))]
[JsonSerializable(typeof(IpcFocusTimerRequest))]
[JsonSerializable(typeof(IpcGameEventRequest))]
[JsonSerializable(typeof(IpcUiVisibilityRequest))]
[JsonSerializable(typeof(IpcForegroundEventRequest))]
[JsonSerializable(typeof(IpcBoolValue))]
[JsonSerializable(typeof(IpcIntValue))]
[JsonSerializable(typeof(IpcStringValue))]
[JsonSerializable(typeof(IpcStringListValue))]
[JsonSerializable(typeof(IpcDiscoveredDeviceList))]
[JsonSerializable(typeof(IpcUiActivationCommand))]
[JsonSerializable(typeof(AvailableUpdateInfo))]
[JsonSerializable(typeof(UpdateCheckOutcome))]
[JsonSerializable(typeof(UpdateSettings))]
public partial class LumenSyncCompactJsonContext : JsonSerializerContext;
