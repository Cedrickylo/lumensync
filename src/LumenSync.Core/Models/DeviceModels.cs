using System.Collections.Concurrent;

namespace LumenSync.Core.Models;

public readonly record struct DiscoveredLightDevice(
    string Id,
    string Name,
    DeviceTransport Transport,
    string AddressOrPath,
    int DefaultLedCount,
    int SignalRssi = 0);

public enum DeviceTransport
{
    RobobloqUsb = 0,
    ElkBledomBle = 1
}

public enum ConnectionStatus
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Error = 3
}

public enum StripDirection
{
    Clockwise = 0,
    CounterClockwise = 1
}

public enum StripSidesCoverage
{
    OneSideTop = 1,
    TwoSidesLeftRight = 2,
    ThreeSidesArch = 3,      // Default (Left, Top, Right — matching DynamicLight)
    FourSidesFull = 4        // Full perimeter (Left, Top, Right, Bottom)
}

public enum BleSyncSamplingMode
{
    DominantScreen = 0,
    BottomEdge = 1,
    TopEdge = 2,
    LeftEdge = 3,
    RightEdge = 4,
    SyncGroupAverage = 5,
    ComplementaryMood = 6    // Softened complementary/ambient shadow tint of Robobloq/Screen
}

public enum ElkProtocolVariant
{
    Auto = 0,
    Standard7E00 = 1,
    Standard7E07 = 2
}

public sealed class DeviceCalibration
{
    private static readonly ConcurrentDictionary<(int Count, StripSidesCoverage Sides, int AspectBits), (float X, float Y)[]> PositionCache = new();

    // Robobloq addressable strip parameters (1-127 LEDs)
    public int LedCount { get; set; } = 65;
    public StripSidesCoverage Sides { get; set; } = StripSidesCoverage.ThreeSidesArch;
    public bool AutoDetectedHardware { get; set; } = false;
    public bool UseManualEdgeCounts { get; set; } = false;
    public int TopLeds { get; set; } = 29;
    public int RightLeds { get; set; } = 18;
    public int BottomLeds { get; set; } = 0;
    public int LeftLeds { get; set; } = 18;
    public StripDirection Direction { get; set; } = StripDirection.Clockwise;
    public int StartOffset { get; set; } = 0;
    public int MonitorIndex { get; set; } = 0;
    public double MonitorInches { get; set; } = 27.0;

    // Color calibration & BLE hardware options
    public ChannelOrder ChannelOrder { get; set; } = ChannelOrder.Rgb;
    public ColorCorrectionMatrix ColorMatrix { get; set; } = ColorCorrectionMatrix.Identity();
    public ElkProtocolVariant ElkVariant { get; set; } = ElkProtocolVariant.Auto;
    public BleSyncSamplingMode BleSamplingMode { get; set; } = BleSyncSamplingMode.DominantScreen;
    public int BleMaxHz { get; set; } = 18;
    public int BleDeltaThreshold { get; set; } = 2;
    public string CalibrationNotes { get; set; } = string.Empty;

    /// <summary>
    /// Returns a cached read-only span of normalized (x, y) perimeter coordinates (0..1) to avoid
    /// per-frame array allocations during Screen Sync.
    /// </summary>
    public static ReadOnlySpan<(float X, float Y)> GetCachedStripPositions(int count, StripSidesCoverage sides, float aspect = 16f / 9f)
    {
        int clampedCount = Math.Clamp(count, 1, 127);
        float clampedAspect = Math.Clamp(aspect, 0.5f, 4.0f);
        int aspectBits = BitConverter.SingleToInt32Bits(clampedAspect);
        return PositionCache.GetOrAdd(
            (clampedCount, sides, aspectBits),
            static key => ComputeStripPositions(key.Count, key.Sides, BitConverter.Int32BitsToSingle(key.AspectBits)));
    }

    /// <summary>
    /// Computes normalized (x, y) perimeter coordinates (0..1) around a display with the given aspect ratio,
    /// supporting 1, 2, 3, or 4 sides (proportional aspect-ratio math matching DynamicLight lighting.rs).
    /// </summary>
    public static (float X, float Y)[] ComputeStripPositions(int count, StripSidesCoverage sides, float aspect = 16f / 9f)
    {
        count = Math.Clamp(count, 1, 127);
        aspect = Math.Clamp(aspect, 0.5f, 4.0f);
        var pts = new (float X, float Y)[count];

        switch (sides)
        {
            case StripSidesCoverage.OneSideTop:
                for (int i = 0; i < count; i++)
                {
                    float t = (i + 0.5f) / count;
                    pts[i] = (t, 0.0f);
                }
                break;

            case StripSidesCoverage.TwoSidesLeftRight:
                int half = count / 2;
                int rightCount = count - half;
                for (int i = 0; i < count; i++)
                {
                    if (i < half)
                    {
                        float t = (i + 0.5f) / Math.Max(1, half);
                        pts[i] = (0.0f, 1.0f - t); // Left: bottom -> top
                    }
                    else
                    {
                        float t = (i - half + 0.5f) / Math.Max(1, rightCount);
                        pts[i] = (1.0f, t); // Right: top -> bottom
                    }
                }
                break;

            case StripSidesCoverage.FourSidesFull:
            case StripSidesCoverage.ThreeSidesArch:
            default:
                float perimeter = 2.0f + aspect * (sides == StripSidesCoverage.FourSidesFull ? 2.0f : 1.0f);
                for (int i = 0; i < count; i++)
                {
                    float p = (i + 0.5f) / count * perimeter;
                    if (p < 1.0f)
                        pts[i] = (0.0f, 1.0f - p); // Left edge (bottom -> top)
                    else if (p < 1.0f + aspect)
                        pts[i] = ((p - 1.0f) / aspect, 0.0f); // Top edge (left -> right)
                    else if (p < 2.0f + aspect)
                        pts[i] = (1.0f, p - 1.0f - aspect); // Right edge (top -> bottom)
                    else
                        pts[i] = (1.0f - (p - 2.0f - aspect) / aspect, 1.0f); // Bottom edge (right -> left)
                }
                break;
        }

        return pts;
    }

    public void RecalculateDefaultEdges(float aspect = 16f / 9f)
    {
        int n = Math.Clamp(LedCount, 1, 127);
        switch (Sides)
        {
            case StripSidesCoverage.OneSideTop:
                TopLeds = n; LeftLeds = 0; RightLeds = 0; BottomLeds = 0;
                break;
            case StripSidesCoverage.TwoSidesLeftRight:
                LeftLeds = n / 2; RightLeds = n - LeftLeds; TopLeds = 0; BottomLeds = 0;
                break;
            case StripSidesCoverage.ThreeSidesArch:
                float p3 = 2f + aspect;
                LeftLeds = Math.Max(1, (int)Math.Round(n * (1f / p3)));
                RightLeds = LeftLeds;
                TopLeds = Math.Max(1, n - LeftLeds - RightLeds);
                BottomLeds = 0;
                break;
            case StripSidesCoverage.FourSidesFull:
                float p4 = 2f + 2f * aspect;
                LeftLeds = Math.Max(1, (int)Math.Round(n * (1f / p4)));
                RightLeds = LeftLeds;
                TopLeds = Math.Max(1, (int)Math.Round(n * (aspect / p4)));
                BottomLeds = Math.Max(0, n - LeftLeds - RightLeds - TopLeds);
                break;
        }
    }
}

public sealed class LightDeviceConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = "Light";
    public DeviceTransport Transport { get; set; }
    public string AddressOrPath { get; set; } = string.Empty;
    public bool AutoReconnect { get; set; } = true;
    public bool PowerOn { get; set; } = true;
    public int Brightness { get; set; } = 80; // 0..100

    /// <summary>Cross-host USB handoff release flag (persists across restarts until user explicitly presses Start).</summary>
    public bool ReleasedForHandoff { get; set; } = false;

    /// <summary>Null means independent device (default for ELK-BLEDOM). Set to a SyncGroup ID to link devices together.</summary>
    public string? SyncGroupId { get; set; }

    /// <summary>
    /// Manual sync timing offset in milliseconds (-500..+500 ms) applied when linked in a Sync Group
    /// so users can compensate for USB vs Bluetooth latency differences.
    /// </summary>
    public int GroupSyncOffsetMs { get; set; } = 0;

    public LightingMode Mode { get; set; } = LightingMode.Color;
    public DeviceCalibration Calibration { get; set; } = new();
    public ModeTuningSet Tuning { get; set; } = new();

    // Monitor layout diagram normalized coordinates (0..1)
    public double LayoutX { get; set; } = 0.5;
    public double LayoutY { get; set; } = 0.5;
}

public sealed class SyncGroupConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Monitor + Desk Sync Group";
    public bool PowerOn { get; set; } = true;
    public int MasterBrightness { get; set; } = 100;
    public LightingMode Mode { get; set; } = LightingMode.Screen;
    public ModeTuningSet Tuning { get; set; } = new();
}

public sealed class ConnectionTelemetry
{
    public double LastWriteMs { get; set; }
    public double AverageWriteMs { get; set; }
    public long WriteCount { get; set; }
    public long WriteErrors { get; set; }
    public long MissedDeadlines { get; set; }
    public int BleRssiDbm { get; set; }
    public string CaptureBackend { get; set; } = "Idle";
    public string AudioEndpoint { get; set; } = "Idle";
}

public sealed class LightDeviceSnapshot
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required DeviceTransport Transport { get; init; }
    public required ConnectionStatus Status { get; init; }
    public string? StatusMessage { get; init; }
    public bool PowerOn { get; init; }
    public bool ReleasedForHandoff { get; init; }
    public int Brightness { get; init; }
    public int LedCount { get; init; }
    public StripSidesCoverage Sides { get; init; } = StripSidesCoverage.ThreeSidesArch;
    public string? SyncGroupId { get; init; }
    public int GroupSyncOffsetMs { get; init; }
    public LightingMode Mode { get; init; }
    public double FramesPerSecond { get; init; }
    public ConnectionTelemetry Telemetry { get; init; } = new();
    public RgbColor[] CurrentPreviewColors { get; init; } = Array.Empty<RgbColor>();
}

public sealed class StateHistoryEntry
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string Category { get; set; } = "State";
    public string Summary { get; set; } = string.Empty;
}
