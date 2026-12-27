using System.Runtime.InteropServices;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;

namespace LumenSync.Core.Ipc;

public enum CaptureCommandKind : int
{
    None = 0,
    Sample = 1,
    ReleaseIdle = 2,
    Shutdown = 3
}

public enum CaptureBackendId : byte
{
    Idle = 0,
    DxgiGpuDownscale = 1,
    DxgiGpu = 2,
    Win32Gdi = 3
}

/// <summary>
/// Fixed-layout, zero-allocation shared-memory block (~6 KB RAM-backed, 0 disk I/O)
/// exchanged between the isolated Capture/Audio worker process and the Lighting Engine process.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct CaptureSharedMemoryBlock
{
    public const int GridW = 48;
    public const int GridH = 27;
    public const int GridRgbBytes = GridW * GridH * 3; // 3,888 bytes
    public const int AudioBandCount = AudioFftAnalyzer.BandCount; // 32

    // --- Engine -> Capture Worker request section ---
    public long RequestSeq;
    public int Command; // CaptureCommandKind
    public byte NeedScreen;
    public byte NeedAudio;
    public byte PreferDxgi;
    public byte AudioSource;       // AudioInputSource
    public byte ScreenSourceKind;  // ScreenCaptureSourceKind
    public byte BlackBarDetection;
    public byte SettingsDirty;
    public byte EcoHint;
    public int DisplayIndex;
    public int BlackBarThreshold;
    public long TargetWindowHwnd;
    public double CropLeft;
    public double CropTop;
    public double CropRight;
    public double CropBottom;
    public double FftIntervalSec;

    // Music analysis parameters
    public byte MusicStyle;        // MusicVisualStyle
    public byte MusicColorSource;  // MusicColorSource
    public byte MusicReactiveEffect;
    public byte ReservedReq;
    public double MusicSensitivity;
    public double MusicBeatResponse;
    public double MusicGain;
    public double MusicInputGainDb;
    public double MusicNoiseGate;
    public double MusicRelease;

    // --- Capture Worker -> Engine response section ---
    public long ResponseSeq;
    public int WorkerPid;
    public byte ScreenValid;
    public byte ScreenChanged;
    public byte AudioValid;
    public byte AudioRunning;
    public byte AudioSilent;
    public byte AudioSettledSilent;
    public byte BackendId; // CaptureBackendId
    public byte ReservedResp;

    public int ActiveLeft;
    public int ActiveRight;
    public int ActiveTop;
    public int ActiveBottom;

    public byte DomR, DomG, DomB;
    public byte TopR, TopG, TopB;
    public byte BotR, BotG, BotB;
    public byte LeftR, LeftG, LeftB;
    public byte RightR, RightG, RightB;
    public byte Pad0;

    public double AudioSilenceDurationSec;

    // AudioAnalysisFrame scalars + 32 spectrum bands
    public double AudioRms;
    public double AudioBass;
    public double AudioMid;
    public double AudioHigh;
    public double AudioBeat;
    public byte AudioIsBeat;
    public byte Pad1;
    public fixed double AudioBands[AudioBandCount];

    // 48 x 27 RGB grid (3,888 bytes)
    public fixed byte GridRgb[GridRgbBytes];

    public static string BackendIdToName(byte id) => (CaptureBackendId)id switch
    {
        CaptureBackendId.DxgiGpuDownscale => "DXGI Desktop Duplication (GPU Downscale)",
        CaptureBackendId.DxgiGpu => "DXGI Desktop Duplication (GPU)",
        CaptureBackendId.Win32Gdi => "Win32 Desktop StretchBlt",
        _ => "Idle"
    };

    public static byte NameToBackendId(string? name)
    {
        if (string.IsNullOrEmpty(name) || name == "Idle") return (byte)CaptureBackendId.Idle;
        if (name.Contains("GPU Downscale", StringComparison.OrdinalIgnoreCase)) return (byte)CaptureBackendId.DxgiGpuDownscale;
        if (name.Contains("DXGI", StringComparison.OrdinalIgnoreCase)) return (byte)CaptureBackendId.DxgiGpu;
        return (byte)CaptureBackendId.Win32Gdi;
    }

    public void WriteAudioFrame(in AudioAnalysisFrame frame)
    {
        AudioRms = frame.RmsLevel;
        AudioBass = frame.BassEnergy;
        AudioMid = frame.MidEnergy;
        AudioHigh = frame.HighEnergy;
        AudioBeat = frame.BeatIntensity;
        AudioIsBeat = frame.IsBeat ? (byte)1 : (byte)0;
        var src = frame.SpectrumBands;
        for (int i = 0; i < AudioBandCount; i++)
        {
            AudioBands[i] = src is not null && i < src.Length ? src[i] : 0.0;
        }
    }

    public AudioAnalysisFrame ReadAudioFrame(double[] targetBands)
    {
        int n = Math.Min(AudioBandCount, targetBands.Length);
        for (int i = 0; i < n; i++)
        {
            targetBands[i] = AudioBands[i];
        }
        return new AudioAnalysisFrame(AudioRms, AudioBass, AudioMid, AudioHigh, AudioBeat, AudioIsBeat != 0, targetBands);
    }

    public void WriteGridRgb(ReadOnlySpan<RgbColor> pixels)
    {
        int count = Math.Min(GridW * GridH, pixels.Length);
        for (int i = 0; i < count; i++)
        {
            int o = i * 3;
            GridRgb[o] = pixels[i].R;
            GridRgb[o + 1] = pixels[i].G;
            GridRgb[o + 2] = pixels[i].B;
        }
    }

    public void ReadGridRgb(Span<RgbColor> dest)
    {
        int count = Math.Min(GridW * GridH, dest.Length);
        for (int i = 0; i < count; i++)
        {
            int o = i * 3;
            dest[i] = new RgbColor(GridRgb[o], GridRgb[o + 1], GridRgb[o + 2]);
        }
    }
}
