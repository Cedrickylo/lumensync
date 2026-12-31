using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Icons;
using LumenSync.Core.Models;

namespace LumenSync.Core.Ipc;

public static class IpcEndpoints
{
    public static int SessionId => Process.GetCurrentProcess().SessionId;

    public static string EnginePipeName => $"LumenSync_Engine_v1_S{SessionId}";
    public static string UiPipeName => $"LumenSync_Ui_v1_S{SessionId}";
    public static string SupervisorMutexName => $@"Local\LumenSync_Supervisor_Mutex_S{SessionId}";
    public static string EngineMutexName => $@"Local\LumenSync_Engine_Mutex_S{SessionId}";
    public static string UiMutexName => $@"Local\LumenSync_UI_Mutex_S{SessionId}";

    public static string CaptureShmName(int enginePid, int generation) => $"Local\\LumenSync_CapShm_{enginePid}_{generation}";
    public static string CaptureReqEventName(int enginePid, int generation) => $"Local\\LumenSync_CapReq_{enginePid}_{generation}";
    public static string CaptureRespEventName(int enginePid, int generation) => $"Local\\LumenSync_CapResp_{enginePid}_{generation}";
    public static string CaptureAudioWakeEventName(int enginePid, int generation) => $"Local\\LumenSync_CapAudWake_{enginePid}_{generation}";
    public static string CaptureReadyEventName(int enginePid, int generation) => $"Local\\LumenSync_CapReady_{enginePid}_{generation}";
}

public enum IpcMessageKind
{
    Request = 0,
    Response = 1,
    Event = 2
}

public sealed class IpcEnvelope
{
    public IpcMessageKind Kind { get; set; }
    public long Id { get; set; }
    public string Method { get; set; } = string.Empty;
    public string? PayloadJson { get; set; }
    public string? Error { get; set; }
}

public sealed class IpcRegisterClientRequest
{
    public string Role { get; set; } = "ui"; // "ui" or "supervisor"
    public int ProcessId { get; set; }
    public bool SubscribePreviews { get; set; }
}

public sealed class IpcEngineStateDto
{
    public AppSettings Settings { get; set; } = new();
    public List<LightDeviceSnapshot> Snapshots { get; set; } = new();
    public FocusTimerState FocusTimer { get; set; } = new();
    public int ConnectedDeviceCount { get; set; }
    public bool AnyLightOn { get; set; }
    public bool IsRecordingSequence { get; set; }
    public double RecordingElapsedSeconds { get; set; }
    public bool HasHardwareLightSensor { get; set; }
    public bool IsAlsManualOverridden { get; set; }
    public double? LatestAmbientLux { get; set; }
    public bool IsGameModeActive { get; set; }
    public string? ActiveGameProcess { get; set; }
    public double LastCpuPercent { get; set; }
    public double LastRamPercent { get; set; }
    public string ActiveCaptureBackend { get; set; } = "Idle";
    public bool IsCalibrating { get; set; }
    public bool IsEcoQosActive { get; set; }
    public int EngineProcessId { get; set; }
    public int CaptureProcessId { get; set; }
    public int CaptureRestartCount { get; set; }
    public TrayVisualState TrayState { get; set; } = TrayVisualState.Disconnected;
    public string TrayTooltip { get; set; } = "LumenSync · Offline";
    public bool AppEventMonitoringEnabled { get; set; }
    public string LastMainNavTag { get; set; } = "home";
    public AvailableUpdateInfo? AvailableUpdate { get; set; }
    public UpdateCheckStatus LastUpdateCheckStatus { get; set; } = UpdateCheckStatus.None;
    public string LastUpdateStatusMessage { get; set; } = string.Empty;
}

public sealed class IpcDevicePreviewItem
{
    public string Id { get; set; } = string.Empty;
    public double Fps { get; set; }
    public byte[] PackedRgb { get; set; } = Array.Empty<byte>();
}

public sealed class IpcPreviewBatchDto
{
    public List<IpcDevicePreviewItem> Items { get; set; } = new();
}

public sealed class IpcTrayUpdateDto
{
    public TrayVisualState State { get; set; }
    public string Tooltip { get; set; } = string.Empty;
    public bool AppEventMonitoringEnabled { get; set; }
    public AppThemePreference Theme { get; set; }
    public List<ScenePreset> Scenes { get; set; } = new();
    public bool AnyLightConnected { get; set; }
    public bool AnyLightOn { get; set; }
    public bool EcoQosActive { get; set; }
    public bool GameModeActive { get; set; }
    public LightingMode ActiveMode { get; set; }
    public string StatusHeader { get; set; } = string.Empty;
    public bool QuickControlsEnabled { get; set; } = true;
    public string? AvailableUpdateVersion { get; set; }
}

public sealed class IpcPushSettingsRequest
{
    public AppSettings Settings { get; set; } = new();
    public bool ApplyRender { get; set; } = true;
    public bool DebounceSave { get; set; }
    public bool SyncIntegrations { get; set; }
}

public sealed class IpcPowerRequest
{
    public string? DeviceId { get; set; }
    public bool On { get; set; }
    public bool Immediate { get; set; }
}

public sealed class IpcModeRequest
{
    public string? DeviceId { get; set; }
    public LightingMode Mode { get; set; }
}

public sealed class IpcApplySceneRequest
{
    public string SceneId { get; set; } = string.Empty;
    public string? TargetDeviceId { get; set; }
    public bool AllowCaptureModes { get; set; } = true;
}

public sealed class IpcSyncGroupAssignRequest
{
    public string DeviceId { get; set; } = string.Empty;
    public string? SyncGroupId { get; set; }
}

public sealed class IpcGroupOffsetRequest
{
    public string DeviceId { get; set; } = string.Empty;
    public int OffsetMs { get; set; }
    public bool DebounceSave { get; set; } = true;
}

public sealed class IpcCalibrationLedRequest
{
    public string DeviceId { get; set; } = string.Empty;
    public int LedIndex { get; set; }
    public int TotalLeds { get; set; }
    public StripDirection Direction { get; set; }
    public int Offset { get; set; }
    public StripSidesCoverage Sides { get; set; }
}

public sealed class IpcPinOrderTestRequest
{
    public string DeviceId { get; set; } = string.Empty;
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }
}

public sealed class IpcAutoDetectResult
{
    public bool Detected { get; set; }
    public int LedCount { get; set; }
    public StripSidesCoverage SuggestedSides { get; set; }
}

public sealed class IpcTriggerCueRequest
{
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }
    public int DurationMs { get; set; }
    public ZoneSelectionKind Zone { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class IpcFocusTimerRequest
{
    public int FocusMinutes { get; set; }
    public int BreakMinutes { get; set; }
}

public sealed class IpcGameEventRequest
{
    public string Game { get; set; } = string.Empty;
    public string EventName { get; set; } = string.Empty;
}

public sealed class IpcUiVisibilityRequest
{
    public bool IsMainWindow { get; set; }
    public bool Visible { get; set; }
}

public sealed class IpcForegroundEventRequest
{
    public long Hwnd { get; set; }
    public bool IsLaunchOrFullscreen { get; set; }
}

public sealed class IpcBoolValue
{
    public bool Value { get; set; }
}

public sealed class IpcIntValue
{
    public int Value { get; set; }
}

public sealed class IpcStringValue
{
    public string? Value { get; set; }
}

public sealed class IpcStringListValue
{
    public List<string> Items { get; set; } = new();
}

public sealed class IpcDiscoveredDeviceList
{
    public List<DiscoveredLightDevice> Devices { get; set; } = new();
}

public sealed class IpcUiActivationCommand
{
    public string Action { get; set; } = "ShowMain"; // "ShowMain", "ShowQuick", "ToggleQuick", "ShowUpdate", "Quit", "ApplyTheme"
    public bool AnchorToTray { get; set; } = true;
}

/// <summary>
/// Length-prefixed binary framing over Named Pipes using compile-time source-generated JSON.
/// Zero reflection, bounded frame size, async cancellation-safe, and pooled write buffers.
/// </summary>
public static class IpcFrameCodec
{
    public const int MaxFrameBytes = 8 * 1024 * 1024;

    public static async Task WriteEnvelopeAsync(Stream stream, IpcEnvelope envelope, SemaphoreSlim writeLock, CancellationToken ct = default)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(envelope, LumenSyncCompactJsonContext.Default.IpcEnvelope);
        if (payload.Length > MaxFrameBytes)
            throw new InvalidOperationException($"IPC frame too large: {payload.Length} bytes");

        byte[] lenBuf = ArrayPool<byte>.Shared.Rent(4);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(lenBuf.AsSpan(0, 4), payload.Length);
            await writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(lenBuf.AsMemory(0, 4), ct).ConfigureAwait(false);
                await stream.WriteAsync(payload.AsMemory(), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(lenBuf);
        }
    }

    public static async Task<IpcEnvelope?> ReadEnvelopeAsync(Stream stream, CancellationToken ct = default)
    {
        byte[] lenBuf = ArrayPool<byte>.Shared.Rent(4);
        int length;
        try
        {
            if (!await ReadExactAsync(stream, lenBuf.AsMemory(0, 4), ct).ConfigureAwait(false))
                return null;
            length = BinaryPrimitives.ReadInt32LittleEndian(lenBuf.AsSpan(0, 4));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(lenBuf);
        }

        if (length <= 0 || length > MaxFrameBytes)
            return null;

        byte[] payload = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (!await ReadExactAsync(stream, payload.AsMemory(0, length), ct).ConfigureAwait(false))
                return null;
            return JsonSerializer.Deserialize(payload.AsSpan(0, length), LumenSyncCompactJsonContext.Default.IpcEnvelope);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (n <= 0) return false;
            offset += n;
        }
        return true;
    }

    public static byte[] PackRgb(ReadOnlySpan<RgbColor> colors)
    {
        if (colors.Length == 0) return Array.Empty<byte>();
        var bytes = new byte[colors.Length * 3];
        for (int i = 0; i < colors.Length; i++)
        {
            int o = i * 3;
            bytes[o] = colors[i].R;
            bytes[o + 1] = colors[i].G;
            bytes[o + 2] = colors[i].B;
        }
        return bytes;
    }

    public static RgbColor[] UnpackRgb(byte[]? packed)
    {
        if (packed is null || packed.Length < 3) return Array.Empty<RgbColor>();
        int count = packed.Length / 3;
        var colors = new RgbColor[count];
        for (int i = 0; i < count; i++)
        {
            int o = i * 3;
            colors[i] = new RgbColor(packed[o], packed[o + 1], packed[o + 2]);
        }
        return colors;
    }
}
