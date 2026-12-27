using LumenSync.Core.Engine;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.Capture;

public readonly record struct CaptureSampleResult(
    SampledScreenGrid? ScreenGrid,
    bool ScreenChanged,
    AudioAnalysisFrame? AudioFrame,
    bool AudioRunning,
    bool AudioSilent,
    bool AudioSettledSilent,
    double AudioSilenceDurationSeconds);

/// <summary>
/// Abstraction over Screen Capture (DXGI/GDI) + Audio Capture/FFT (WASAPI), allowing the
/// lighting engine to isolate GPU/audio driver crashes in an on-demand worker process that
/// terminates completely (0 RAM / 0 VRAM / 0 CPU) when not in Screen, Music, or Blend mode.
/// </summary>
public interface ICaptureMediaSource : IDisposable
{
    string ActiveBackendName { get; }
    bool IsAudioRunning { get; }
    bool HasActiveResources { get; }
    int WorkerProcessId { get; }
    int WorkerRestartCount { get; }

    event Action? AudioSignalResumed;

    CaptureSampleResult Sample(
        bool needScreen,
        ScreenModeSettings? screenSettings,
        bool preferDxgi,
        bool needAudio,
        AudioInputSource audioSource,
        MusicModeSettings? musicSettings,
        double fftIntervalSec,
        bool settingsDirty,
        bool ecoHint);

    void ReleaseIdleResources();
}
