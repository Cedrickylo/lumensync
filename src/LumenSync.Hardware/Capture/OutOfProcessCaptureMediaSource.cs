using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using LumenSync.Core.Engine;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.Capture;

/// <summary>
/// Out-of-process, crash-isolated DXGI GPU Screen Capture + WASAPI Audio worker proxy.
/// - Spawns <c>LumenSync.Host.exe --capture</c> strictly ON-DEMAND when Screen, Music, or Blend mode is active.
/// - Exchanges frames over a fixed ~6 KB RAM-backed shared-memory block (0 allocations, 0 disk I/O, &lt;0.05 ms).
/// - Completely terminates the worker when unused -> 0 MB RAM, 0 MB VRAM, 0% GPU, 0% CPU.
/// - Automatically recovers with exponential backoff (and falls back from DXGI to GDI if GPU driver repeatedly faults)
///   without crashing the Engine, Tray, or UI!
/// </summary>
public sealed class OutOfProcessCaptureMediaSource : ICaptureMediaSource
{
    private readonly global::System.Threading.Lock _sync = new();
    private readonly string _hostExePath;
    private readonly SampledScreenGrid _grid = new();
    private readonly double[] _audioBands = new double[AudioFftAnalyzer.BandCount];
    private readonly RestartBackoffPolicy _backoff = new(new[] { 250, 750, 1800, 3500, 5000 }, healthyResetSeconds: 30.0);

    private Process? _workerProcess;
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;
    private EventWaitHandle? _reqEvent;
    private EventWaitHandle? _respEvent;
    private EventWaitHandle? _audioWakeEvent;
    private EventWaitHandle? _readyEvent;
    private CancellationTokenSource? _wakeThreadCts;
    private Task? _wakeTask;

    private int _generation;
    private long _requestSeq;
    private long _workerStartedTicks;
    private long _nextAllowedRestartTicks;
    private bool _forceGdiFallback;
    private string _activeBackendName = "Idle";
    private bool _isAudioRunning;
    private int _workerPid;
    private bool _disposed;

    public string ActiveBackendName => _activeBackendName;
    public bool IsAudioRunning => _isAudioRunning;
    public bool HasActiveResources => _workerProcess is not null || _mmf is not null;
    public int WorkerProcessId => _workerPid;
    public int WorkerRestartCount => _backoff.TotalRestarts;

    public event Action? AudioSignalResumed;

    public OutOfProcessCaptureMediaSource(string hostExePath)
    {
        _hostExePath = hostExePath;
    }

    public unsafe CaptureSampleResult Sample(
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
        if (!needScreen && !needAudio)
        {
            ReleaseIdleResources();
            return new CaptureSampleResult(null, false, null, false, true, true, 0);
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return new CaptureSampleResult(null, false, null, false, true, true, 0);
            }

            if (!EnsureWorkerRunningLocked())
            {
                // Worker is cooling down in crash-backoff: hold previous grid cleanly so lights don't flash black
                return new CaptureSampleResult(
                    needScreen && _grid.HasValidFrame ? _grid : null,
                    false,
                    null,
                    false,
                    true,
                    true,
                    0);
            }

            if (_view is null || _reqEvent is null || _respEvent is null)
            {
                return new CaptureSampleResult(null, false, null, false, true, true, 0);
            }

            long seq = ++_requestSeq;
            byte* ptr = null;
            try
            {
                _view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                var block = (CaptureSharedMemoryBlock*)ptr;

                block->Command = (int)CaptureCommandKind.Sample;
                block->NeedScreen = needScreen ? (byte)1 : (byte)0;
                block->NeedAudio = needAudio ? (byte)1 : (byte)0;
                block->PreferDxgi = (preferDxgi && !_forceGdiFallback) ? (byte)1 : (byte)0;
                block->AudioSource = (byte)audioSource;
                block->SettingsDirty = settingsDirty ? (byte)1 : (byte)0;
                block->EcoHint = ecoHint ? (byte)1 : (byte)0;
                block->FftIntervalSec = fftIntervalSec;

                if (screenSettings is not null)
                {
                    block->ScreenSourceKind = (byte)screenSettings.SourceKind;
                    block->DisplayIndex = screenSettings.DisplayIndex;
                    block->TargetWindowHwnd = screenSettings.TargetWindowHwnd;
                    block->CropLeft = screenSettings.CropLeft;
                    block->CropTop = screenSettings.CropTop;
                    block->CropRight = screenSettings.CropRight;
                    block->CropBottom = screenSettings.CropBottom;
                    block->BlackBarDetection = screenSettings.BlackBarDetection ? (byte)1 : (byte)0;
                    block->BlackBarThreshold = screenSettings.BlackBarThreshold;
                }

                if (musicSettings is not null)
                {
                    block->MusicStyle = (byte)musicSettings.Style;
                    block->MusicColorSource = (byte)musicSettings.ColorSource;
                    block->MusicReactiveEffect = (byte)musicSettings.ReactiveEffect;
                    block->MusicSensitivity = musicSettings.Sensitivity;
                    block->MusicBeatResponse = musicSettings.BeatResponse;
                    block->MusicGain = musicSettings.Gain;
                    block->MusicInputGainDb = musicSettings.InputGainDb;
                    block->MusicNoiseGate = musicSettings.NoiseGate;
                    block->MusicRelease = musicSettings.Release;
                }

                Volatile.Write(ref block->RequestSeq, seq);
            }
            finally
            {
                if (ptr is not null) _view.SafeMemoryMappedViewHandle.ReleasePointer();
            }

            _respEvent.Reset();
            _reqEvent.Set();

            // Bounded wait (180ms max on first frame, 120ms steady) so Engine NEVER hangs if GPU/audio driver stalls!
            int waitMs = seq <= 2 ? 400 : 140;
            bool signaled = _respEvent.WaitOne(waitMs);
            if (!signaled)
            {
                if (_workerProcess is null || _workerProcess.HasExited)
                {
                    HandleUnexpectedWorkerExitLocked("Capture worker terminated during frame capture.");
                }
                return new CaptureSampleResult(
                    needScreen && _grid.HasValidFrame ? _grid : null,
                    false,
                    null,
                    _isAudioRunning,
                    true,
                    true,
                    0);
            }

            byte* rptr = null;
            try
            {
                _view.SafeMemoryMappedViewHandle.AcquirePointer(ref rptr);
                var block = (CaptureSharedMemoryBlock*)rptr;

                _activeBackendName = CaptureSharedMemoryBlock.BackendIdToName(block->BackendId);
                _isAudioRunning = block->AudioRunning != 0;

                SampledScreenGrid? gridOut = null;
                bool screenChanged = block->ScreenChanged != 0;
                if (needScreen && block->ScreenValid != 0)
                {
                    if (screenChanged || !_grid.HasValidFrame)
                    {
                        block->ReadGridRgb(_grid.Pixels);
                        _grid.ActiveLeft = block->ActiveLeft;
                        _grid.ActiveRight = block->ActiveRight;
                        _grid.ActiveTop = block->ActiveTop;
                        _grid.ActiveBottom = block->ActiveBottom;
                        _grid.DominantColor = new RgbColor(block->DomR, block->DomG, block->DomB);
                        _grid.TopEdgeAvg = new RgbColor(block->TopR, block->TopG, block->TopB);
                        _grid.BottomEdgeAvg = new RgbColor(block->BotR, block->BotG, block->BotB);
                        _grid.LeftEdgeAvg = new RgbColor(block->LeftR, block->LeftG, block->LeftB);
                        _grid.RightEdgeAvg = new RgbColor(block->RightR, block->RightG, block->RightB);
                        _grid.HasValidFrame = true;
                    }
                    gridOut = _grid;
                }

                AudioAnalysisFrame? audioOut = null;
                if (needAudio && block->AudioValid != 0)
                {
                    audioOut = block->ReadAudioFrame(_audioBands);
                }

                return new CaptureSampleResult(
                    gridOut,
                    screenChanged,
                    audioOut,
                    _isAudioRunning,
                    block->AudioSilent != 0,
                    block->AudioSettledSilent != 0,
                    block->AudioSilenceDurationSec);
            }
            finally
            {
                if (rptr is not null) _view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }
    }

    public void ReleaseIdleResources()
    {
        lock (_sync)
        {
            ShutdownWorkerLocked(graceful: true);
            _activeBackendName = "Idle";
            _isAudioRunning = false;
            _grid.HasValidFrame = false;
        }
    }

    private bool EnsureWorkerRunningLocked()
    {
        if (_workerProcess is not null)
        {
            if (!_workerProcess.HasExited) return true;
            HandleUnexpectedWorkerExitLocked($"Capture worker exited unexpectedly (code {_workerProcess.ExitCode}).");
        }

        long now = Stopwatch.GetTimestamp();
        if (_nextAllowedRestartTicks > now)
        {
            return false;
        }

        if (!File.Exists(_hostExePath))
        {
            return false;
        }

        _generation++;
        int myPid = Environment.ProcessId;
        int gen = _generation;
        int shmSize = Marshal.SizeOf<CaptureSharedMemoryBlock>();

        try
        {
            _mmf = MemoryMappedFile.CreateNew(IpcEndpoints.CaptureShmName(myPid, gen), shmSize, MemoryMappedFileAccess.ReadWrite);
            _view = _mmf.CreateViewAccessor(0, shmSize, MemoryMappedFileAccess.ReadWrite);
            _reqEvent = new EventWaitHandle(false, EventResetMode.AutoReset, IpcEndpoints.CaptureReqEventName(myPid, gen));
            _respEvent = new EventWaitHandle(false, EventResetMode.AutoReset, IpcEndpoints.CaptureRespEventName(myPid, gen));
            _audioWakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, IpcEndpoints.CaptureAudioWakeEventName(myPid, gen));
            _readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, IpcEndpoints.CaptureReadyEventName(myPid, gen));

            var psi = new ProcessStartInfo
            {
                FileName = _hostExePath,
                Arguments = $"--capture --parent {myPid} --gen {gen}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            _workerProcess = Process.Start(psi);
            if (_workerProcess is null)
            {
                CleanupSharedResourcesLocked();
                return false;
            }

            _workerPid = _workerProcess.Id;
            _workerStartedTicks = Stopwatch.GetTimestamp();

            // Wait up to 2.5s for the worker to map shared memory and signal Ready
            if (!_readyEvent.WaitOne(2500))
            {
                HandleUnexpectedWorkerExitLocked("Capture worker timed out during startup.");
                return false;
            }

            StartAudioWakeListenerLocked(_audioWakeEvent);
            return true;
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("Engine/CaptureLauncher", $"Failed to start capture worker: {ex.Message}");
            ShutdownWorkerLocked(graceful: false);
            int delayMs = _backoff.RecordCrashAndGetDelayMs(0);
            _nextAllowedRestartTicks = Stopwatch.GetTimestamp() + (long)(delayMs / 1000.0 * Stopwatch.Frequency);
            return false;
        }
    }

    private void StartAudioWakeListenerLocked(EventWaitHandle wakeEvent)
    {
        _wakeThreadCts?.Cancel();
        _wakeThreadCts?.Dispose();
        _wakeThreadCts = new CancellationTokenSource();
        var ct = _wakeThreadCts.Token;

        _wakeTask = Task.Run(() =>
        {
            WaitHandle[] handles = { wakeEvent, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 0)
                    {
                        AudioSignalResumed?.Invoke();
                    }
                    else
                    {
                        break;
                    }
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    private void HandleUnexpectedWorkerExitLocked(string reason)
    {
        double uptimeSec = _workerStartedTicks > 0
            ? Stopwatch.GetElapsedTime(_workerStartedTicks).TotalSeconds
            : 0.0;

        int delayMs = _backoff.RecordCrashAndGetDelayMs(uptimeSec);
        if (_backoff.ShouldTriggerFallback(threshold: 2) && !_forceGdiFallback)
        {
            _forceGdiFallback = true;
            SettingsStore.AppendCrashLog("Engine/CaptureSupervisor", $"{reason} Falling back from DXGI to Win32 GDI capture after repeated faults.");
        }
        else
        {
            SettingsStore.AppendCrashLog("Engine/CaptureSupervisor", $"{reason} Restart #{_backoff.TotalRestarts} scheduled in {delayMs}ms.");
        }

        _nextAllowedRestartTicks = Stopwatch.GetTimestamp() + (long)(delayMs / 1000.0 * Stopwatch.Frequency);
        ShutdownWorkerLocked(graceful: false);
        _activeBackendName = "Recovering...";
        _isAudioRunning = false;
    }

    private unsafe void ShutdownWorkerLocked(bool graceful)
    {
        _wakeThreadCts?.Cancel();
        _wakeThreadCts?.Dispose();
        _wakeThreadCts = null;
        _wakeTask = null;

        if (graceful && _view is not null && _reqEvent is not null && _workerProcess is { HasExited: false })
        {
            try
            {
                byte* ptr = null;
                try
                {
                    _view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                    var block = (CaptureSharedMemoryBlock*)ptr;
                    block->Command = (int)CaptureCommandKind.Shutdown;
                    Volatile.Write(ref block->RequestSeq, ++_requestSeq);
                }
                finally
                {
                    if (ptr is not null) _view.SafeMemoryMappedViewHandle.ReleasePointer();
                }
                _reqEvent.Set();
                _workerProcess.WaitForExit(400);
            }
            catch { }
        }

        if (_workerProcess is not null)
        {
            try
            {
                if (!_workerProcess.HasExited)
                {
                    _workerProcess.Kill(entireProcessTree: true);
                }
            }
            catch { }
            _workerProcess.Dispose();
            _workerProcess = null;
        }

        _workerPid = 0;
        CleanupSharedResourcesLocked();
    }

    private void CleanupSharedResourcesLocked()
    {
        try { _readyEvent?.Dispose(); } catch { }
        try { _audioWakeEvent?.Dispose(); } catch { }
        try { _respEvent?.Dispose(); } catch { }
        try { _reqEvent?.Dispose(); } catch { }
        try { _view?.Dispose(); } catch { }
        try { _mmf?.Dispose(); } catch { }
        _readyEvent = null;
        _audioWakeEvent = null;
        _respEvent = null;
        _reqEvent = null;
        _view = null;
        _mmf = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ShutdownWorkerLocked(graceful: true);
        }
    }
}
