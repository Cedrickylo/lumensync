using System.Text.Json.Serialization;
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
    public string Version { get; init; } = "1.0.0";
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
public partial class LumenSyncJsonContext : JsonSerializerContext;
