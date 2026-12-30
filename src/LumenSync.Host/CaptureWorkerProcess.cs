using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;
using LumenSync.Hardware.Capture;
using LumenSync.Hardware.System;

namespace LumenSync.Host;

/// <summary>
/// Isolated on-demand worker process hosting DXGI D3D11 GPU Screen Capture and WASAPI Audio Capture/FFT.
/// Completely terminates (0 MB RAM, 0 MB VRAM, 0% GPU, 0% CPU) whenever no light uses Screen, Music, or Blend mode.
/// If a GPU driver TDR or audio driver fault crashes this process, Engine, Tray, and UI keep running uninterrupted.
/// </summary>
internal static class CaptureWorkerProcess
{
    private readonly record struct ParsedRequest(
        long ReqSeq,
        CaptureCommandKind Command,
        bool NeedScreen,
        bool NeedAudio,
        bool PreferDxgi,
        AudioInputSource AudioSource,
        bool SettingsDirty,
        bool EcoHint,
        double FftIntervalSec);

    public static int Run(string[] args)
    {
        int parentPid = Program.ParseIntArg(args, "--parent", 0);
        int gen = Program.ParseIntArg(args, "--gen", 0);
        if (parentPid <= 0 || gen <= 0)
        {
            return 2;
        }

        int shmSize = Marshal.SizeOf<CaptureSharedMemoryBlock>();
        using var mmf = MemoryMappedFile.OpenExisting(IpcEndpoints.CaptureShmName(parentPid, gen), MemoryMappedFileRights.ReadWrite);
        using var view = mmf.CreateViewAccessor(0, shmSize, MemoryMappedFileAccess.ReadWrite);
        using var reqEvent = EventWaitHandle.OpenExisting(IpcEndpoints.CaptureReqEventName(parentPid, gen));
        using var respEvent = EventWaitHandle.OpenExisting(IpcEndpoints.CaptureRespEventName(parentPid, gen));
        using var audioWakeEvent = EventWaitHandle.OpenExisting(IpcEndpoints.CaptureAudioWakeEventName(parentPid, gen));
        using var readyEvent = EventWaitHandle.OpenExisting(IpcEndpoints.CaptureReadyEventName(parentPid, gen));
        using var exitEvent = new ManualResetEventSlim(false);
        using var capture = new InProcessCaptureMediaSource();

        // Watch parent engine PID asynchronously so this worker can NEVER become an orphan if Engine crashes
        _ = Task.Run(async () =>
        {
            try
            {
                using var parent = Process.GetProcessById(parentPid);
                await parent.WaitForExitAsync().ConfigureAwait(false);
            }
            catch { }
            exitEvent.Set();
        });

        capture.AudioSignalResumed += () =>
        {
            try { audioWakeEvent.Set(); } catch { }
        };

        // Pre-allocate reusable settings objects (zero per-frame allocations)
        var screenSettings = new ScreenModeSettings();
        var musicSettings = new MusicModeSettings();
        PowerEfficiencyManager.StartEnergySaverMonitoring(initialWaitMs: 50);
        bool ecoActive = false;
        bool energySaverActive = PowerEfficiencyManager.IsEnergySaverActive();
        if (energySaverActive)
        {
            PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
            ecoActive = true;
        }

        // Signal parent engine that shared memory is mapped and worker is ready
        readyEvent.Set();

        WaitHandle[] waitHandles = { reqEvent, exitEvent.WaitHandle };

        while (!exitEvent.IsSet)
        {
            int signaled = WaitHandle.WaitAny(waitHandles, 5000);
            if (signaled == 1) break; // Parent exited
            if (signaled == WaitHandle.WaitTimeout)
            {
                try
                {
                    using var p = Process.GetProcessById(parentPid);
                    if (p.HasExited) break;
                }
                catch { break; }
                continue;
            }

            var req = ReadRequest(view, screenSettings, musicSettings);

            if (req.Command == CaptureCommandKind.Shutdown)
            {
                capture.ReleaseIdleResources();
                respEvent.Set();
                break;
            }

            if (req.Command == CaptureCommandKind.ReleaseIdle)
            {
                capture.ReleaseIdleResources();
                if (!ecoActive || !energySaverActive)
                {
                    PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
                    PowerEfficiencyManager.TrimWorkingSet(compactLoh: false);
                    ecoActive = true;
                }
                respEvent.Set();
                continue;
            }

            bool nowEnergySaver = PowerEfficiencyManager.IsEnergySaverActive();
            bool wantEco = req.EcoHint || nowEnergySaver;
            if (wantEco != ecoActive || nowEnergySaver != energySaverActive)
            {
                PowerEfficiencyManager.SetEfficiencyMode(
                    wantEco,
                    dropPriorityToIdle: nowEnergySaver,
                    ignoreTimerResolution: nowEnergySaver);
                if (nowEnergySaver && !energySaverActive)
                {
                    PowerEfficiencyManager.TrimWorkingSet(compactLoh: false);
                }
                ecoActive = wantEco;
                energySaverActive = nowEnergySaver;
            }

            var result = capture.Sample(
                req.NeedScreen,
                req.NeedScreen ? screenSettings : null,
                req.PreferDxgi,
                req.NeedAudio,
                req.AudioSource,
                req.NeedAudio ? musicSettings : null,
                req.FftIntervalSec,
                req.SettingsDirty,
                req.EcoHint);

            WriteResponse(view, req.ReqSeq, capture.ActiveBackendName, result);
            respEvent.Set();
        }

        capture.ReleaseIdleResources();
        PowerEfficiencyManager.StopEnergySaverMonitoring();
        return 0;
    }

    private static unsafe ParsedRequest ReadRequest(
        MemoryMappedViewAccessor view,
        ScreenModeSettings screenSettings,
        MusicModeSettings musicSettings)
    {
        byte* ptr = null;
        try
        {
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
            var block = (CaptureSharedMemoryBlock*)ptr;

            long reqSeq = Volatile.Read(ref block->RequestSeq);
            var cmd = (CaptureCommandKind)block->Command;
            bool needScreen = block->NeedScreen != 0;
            bool needAudio = block->NeedAudio != 0;
            bool preferDxgi = block->PreferDxgi != 0;
            var audioSource = (AudioInputSource)block->AudioSource;
            bool settingsDirty = block->SettingsDirty != 0;
            bool ecoHint = block->EcoHint != 0;
            double fftIntervalSec = block->FftIntervalSec;

            if (needScreen)
            {
                screenSettings.SourceKind = (ScreenCaptureSourceKind)block->ScreenSourceKind;
                screenSettings.DisplayIndex = block->DisplayIndex;
                screenSettings.TargetWindowHwnd = block->TargetWindowHwnd;
                screenSettings.CropLeft = block->CropLeft;
                screenSettings.CropTop = block->CropTop;
                screenSettings.CropRight = block->CropRight;
                screenSettings.CropBottom = block->CropBottom;
                screenSettings.BlackBarDetection = block->BlackBarDetection != 0;
                screenSettings.BlackBarThreshold = block->BlackBarThreshold;
            }

            if (needAudio)
            {
                musicSettings.Style = (MusicVisualStyle)block->MusicStyle;
                musicSettings.ColorSource = (MusicColorSource)block->MusicColorSource;
                musicSettings.ReactiveEffect = (BuiltInEffectKind)block->MusicReactiveEffect;
                musicSettings.Sensitivity = block->MusicSensitivity;
                musicSettings.BeatResponse = block->MusicBeatResponse;
                musicSettings.Gain = block->MusicGain;
                musicSettings.InputGainDb = block->MusicInputGainDb;
                musicSettings.NoiseGate = block->MusicNoiseGate;
                musicSettings.Release = block->MusicRelease;
            }

            return new ParsedRequest(reqSeq, cmd, needScreen, needAudio, preferDxgi, audioSource, settingsDirty, ecoHint, fftIntervalSec);
        }
        finally
        {
            if (ptr is not null) view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    private static unsafe void WriteResponse(
        MemoryMappedViewAccessor view,
        long reqSeq,
        string activeBackendName,
        CaptureSampleResult result)
    {
        byte* wptr = null;
        try
        {
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref wptr);
            var block = (CaptureSharedMemoryBlock*)wptr;

            block->WorkerPid = Environment.ProcessId;
            block->BackendId = CaptureSharedMemoryBlock.NameToBackendId(activeBackendName);
            block->AudioRunning = result.AudioRunning ? (byte)1 : (byte)0;
            block->AudioSilent = result.AudioSilent ? (byte)1 : (byte)0;
            block->AudioSettledSilent = result.AudioSettledSilent ? (byte)1 : (byte)0;
            block->AudioSilenceDurationSec = result.AudioSilenceDurationSeconds;

            if (result.ScreenGrid is { HasValidFrame: true } grid)
            {
                block->ScreenValid = 1;
                block->ScreenChanged = result.ScreenChanged ? (byte)1 : (byte)0;
                if (result.ScreenChanged || reqSeq <= 2)
                {
                    block->ActiveLeft = grid.ActiveLeft;
                    block->ActiveRight = grid.ActiveRight;
                    block->ActiveTop = grid.ActiveTop;
                    block->ActiveBottom = grid.ActiveBottom;
                    block->DomR = grid.DominantColor.R; block->DomG = grid.DominantColor.G; block->DomB = grid.DominantColor.B;
                    block->TopR = grid.TopEdgeAvg.R; block->TopG = grid.TopEdgeAvg.G; block->TopB = grid.TopEdgeAvg.B;
                    block->BotR = grid.BottomEdgeAvg.R; block->BotG = grid.BottomEdgeAvg.G; block->BotB = grid.BottomEdgeAvg.B;
                    block->LeftR = grid.LeftEdgeAvg.R; block->LeftG = grid.LeftEdgeAvg.G; block->LeftB = grid.LeftEdgeAvg.B;
                    block->RightR = grid.RightEdgeAvg.R; block->RightG = grid.RightEdgeAvg.G; block->RightB = grid.RightEdgeAvg.B;
                    block->WriteGridRgb(grid.Pixels);
                }
            }
            else
            {
                block->ScreenValid = 0;
                block->ScreenChanged = 0;
            }

            if (result.AudioFrame.HasValue)
            {
                block->AudioValid = 1;
                block->WriteAudioFrame(result.AudioFrame.Value);
            }
            else
            {
                block->AudioValid = 0;
            }

            Volatile.Write(ref block->ResponseSeq, reqSeq);
        }
        finally
        {
            if (wptr is not null) view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }
}
