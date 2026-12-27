using System.Diagnostics;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.Audio;

namespace LumenSync.Hardware.Capture;

/// <summary>
/// Direct in-process capture source used inside the isolated Capture worker process itself
/// (and as an automatic fallback if the host executable is unavailable, e.g. in unit tests).
/// </summary>
public sealed class InProcessCaptureMediaSource : ICaptureMediaSource
{
    private readonly ScreenSampler _screenSampler = new();
    private readonly WasapiAudioCapturer _audioCapturer = new();
    private readonly AudioFftAnalyzer _fftAnalyzer = new();
    private readonly float[] _audioSamples = new float[AudioFftAnalyzer.FftSize];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private AudioAnalysisFrame? _cachedAudioFrame;
    private long _lastAudioPacketSeq = -1;
    private double _lastFftSec = -10.0;
    private bool _disposed;

    public string ActiveBackendName => _screenSampler.ActiveBackendName;
    public bool IsAudioRunning => _audioCapturer.IsRunning;
    public bool HasActiveResources => _screenSampler.HasActiveResources || _audioCapturer.IsRunning;
    public int WorkerProcessId => Environment.ProcessId;
    public int WorkerRestartCount => 0;

    public event Action? AudioSignalResumed;

    public InProcessCaptureMediaSource()
    {
        _audioCapturer.SignalResumed += OnAudioSignalResumed;
    }

    private void OnAudioSignalResumed() => AudioSignalResumed?.Invoke();

    public CaptureSampleResult Sample(
        bool needScreen,
        ScreenModeSettings? screenSettings,
        bool preferDxgi,
        bool needAudio,
        AudioInputSource audioSource,
        MusicModeSettings? musicSettings,
        double fftIntervalSec,
        bool settingsDirty,
        bool ecoHint)
    {
        if (_disposed)
        {
            return new CaptureSampleResult(null, false, null, false, true, true, 0);
        }

        SampledScreenGrid? grid = null;
        bool screenChanged = false;
        if (needScreen && screenSettings is not null)
        {
            grid = _screenSampler.Capture(screenSettings, preferDxgi, out screenChanged);
        }
        else if (_screenSampler.HasActiveResources)
        {
            _screenSampler.ReleaseIdleResources();
        }

        AudioAnalysisFrame? audioFrame = null;
        bool audioSettledSilent = true;
        if (needAudio && musicSettings is not null)
        {
            _audioCapturer.EnsureStarted(audioSource);
            if (_audioCapturer.IsRingSilent)
            {
                _cachedAudioFrame = _fftAnalyzer.AnalyzeSilent(musicSettings);
                _lastAudioPacketSeq = _audioCapturer.PacketSequence;
            }
            else
            {
                double nowSec = _clock.Elapsed.TotalSeconds;
                long curSeq = _audioCapturer.PacketSequence;
                bool shouldFft = !_cachedAudioFrame.HasValue
                    || settingsDirty
                    || (curSeq != _lastAudioPacketSeq && (nowSec - _lastFftSec) >= fftIntervalSec - 0.002);
                if (shouldFft)
                {
                    _audioCapturer.CopyLatestMonoSamples(_audioSamples);
                    _cachedAudioFrame = _fftAnalyzer.Analyze(_audioSamples, _audioCapturer.SampleRate, musicSettings);
                    _lastAudioPacketSeq = curSeq;
                    _lastFftSec = nowSec;
                }
            }
            audioFrame = _cachedAudioFrame;
            audioSettledSilent = _audioCapturer.IsSilent && _fftAnalyzer.IsSettledSilent;
        }
        else
        {
            _cachedAudioFrame = null;
            if (_audioCapturer.IsRunning)
            {
                _audioCapturer.Stop();
            }
        }

        return new CaptureSampleResult(
            grid,
            screenChanged,
            audioFrame,
            _audioCapturer.IsRunning,
            _audioCapturer.IsSilent,
            audioSettledSilent,
            _audioCapturer.SilenceDurationSeconds);
    }

    public void ReleaseIdleResources()
    {
        _cachedAudioFrame = null;
        _audioCapturer.Stop();
        if (_screenSampler.HasActiveResources)
        {
            _screenSampler.ReleaseIdleResources();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _audioCapturer.SignalResumed -= OnAudioSignalResumed;
        _audioCapturer.Dispose();
        _screenSampler.Dispose();
    }
}
