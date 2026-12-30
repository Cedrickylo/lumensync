using System.Runtime.InteropServices;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;
using Xunit;

namespace LumenSync.Tests;

public sealed class MultiProcessAndResourceTests
{
    [Fact]
    public void RestartBackoffPolicy_EscalatesResetsOnHealthyUptimeAndTriggersFallback()
    {
        var policy = new RestartBackoffPolicy(new[] { 200, 600, 1500 }, healthyResetSeconds: 30.0);

        Assert.Equal(200, policy.RecordCrashAndGetDelayMs(uptimeSeconds: 1.0));
        Assert.False(policy.ShouldTriggerFallback(threshold: 2));

        Assert.Equal(600, policy.RecordCrashAndGetDelayMs(uptimeSeconds: 2.0));
        Assert.True(policy.ShouldTriggerFallback(threshold: 2));

        // Capped at max delay
        Assert.Equal(1500, policy.RecordCrashAndGetDelayMs(uptimeSeconds: 0.5));
        Assert.Equal(1500, policy.RecordCrashAndGetDelayMs(uptimeSeconds: 0.5));
        Assert.Equal(4, policy.TotalRestarts);

        // Long healthy uptime resets consecutive crash counter back to minimum delay
        Assert.Equal(200, policy.RecordCrashAndGetDelayMs(uptimeSeconds: 45.0));
        Assert.Equal(1, policy.ConsecutiveFailures);
        Assert.Equal(5, policy.TotalRestarts);
    }

    [Fact]
    public async Task IpcFrameCodec_RoundTripsEnvelopesAndRgbPackingWithoutReflection()
    {
        using var ms = new MemoryStream();
        using var writeLock = new SemaphoreSlim(1, 1);

        var colors = new[]
        {
            new RgbColor(255, 128, 0),
            new RgbColor(16, 200, 240),
            new RgbColor(0, 0, 0)
        };
        byte[] packed = IpcFrameCodec.PackRgb(colors);
        Assert.Equal(9, packed.Length);
        Assert.Equal(colors, IpcFrameCodec.UnpackRgb(packed));

        var previewDto = new IpcPreviewBatchDto
        {
            Items = new List<IpcDevicePreviewItem>
            {
                new() { Id = "robobloq-1", Fps = 48.5, PackedRgb = packed }
            }
        };

        var outgoing = new IpcEnvelope
        {
            Kind = IpcMessageKind.Event,
            Id = 42,
            Method = "PreviewUpdated",
            PayloadJson = JsonSerializer.Serialize(previewDto, LumenSyncCompactJsonContext.Default.IpcPreviewBatchDto)
        };

        await IpcFrameCodec.WriteEnvelopeAsync(ms, outgoing, writeLock);
        ms.Position = 0;

        var incoming = await IpcFrameCodec.ReadEnvelopeAsync(ms);
        Assert.NotNull(incoming);
        Assert.Equal(IpcMessageKind.Event, incoming!.Kind);
        Assert.Equal(42, incoming.Id);
        Assert.Equal("PreviewUpdated", incoming.Method);

        var decoded = JsonSerializer.Deserialize(incoming.PayloadJson!, LumenSyncCompactJsonContext.Default.IpcPreviewBatchDto);
        Assert.NotNull(decoded);
        var item = Assert.Single(decoded!.Items);
        Assert.Equal("robobloq-1", item.Id);
        Assert.Equal(48.5, item.Fps);
        Assert.Equal(colors, IpcFrameCodec.UnpackRgb(item.PackedRgb));
    }

    [Fact]
    public async Task IpcFrameCodec_ReturnsNullOnTruncatedOrOversizedStream()
    {
        using var empty = new MemoryStream();
        Assert.Null(await IpcFrameCodec.ReadEnvelopeAsync(empty));

        // Frame claiming size > MaxFrameBytes is safely rejected
        using var oversized = new MemoryStream(BitConverter.GetBytes(IpcFrameCodec.MaxFrameBytes + 1024));
        Assert.Null(await IpcFrameCodec.ReadEnvelopeAsync(oversized));
    }

    [Fact]
    public unsafe void CaptureSharedMemoryBlock_CompactSizeAndZeroAllocRoundTrip()
    {
        int size = Marshal.SizeOf<CaptureSharedMemoryBlock>();
        Assert.True(size < 8192, $"Expected shared memory block under 8 KB, got {size} bytes.");

        var block = new CaptureSharedMemoryBlock();
        var grid = new RgbColor[CaptureSharedMemoryBlock.GridW * CaptureSharedMemoryBlock.GridH];
        for (int i = 0; i < grid.Length; i++)
        {
            grid[i] = new RgbColor((byte)(i % 251), (byte)((i * 3) % 251), (byte)((i * 7) % 251));
        }

        block.WriteGridRgb(grid);
        var readBack = new RgbColor[grid.Length];
        block.ReadGridRgb(readBack);
        Assert.Equal(grid, readBack);

        var bands = new double[AudioFftAnalyzer.BandCount];
        for (int i = 0; i < bands.Length; i++) bands[i] = (i + 1) / 32.0;
        var audioIn = new AudioAnalysisFrame(0.62, 0.81, 0.44, 0.29, 0.95, true, bands);
        block.WriteAudioFrame(audioIn);

        var readBands = new double[AudioFftAnalyzer.BandCount];
        var audioOut = block.ReadAudioFrame(readBands);
        Assert.Equal(audioIn.RmsLevel, audioOut.RmsLevel);
        Assert.Equal(audioIn.BassEnergy, audioOut.BassEnergy);
        Assert.Equal(audioIn.MidEnergy, audioOut.MidEnergy);
        Assert.Equal(audioIn.HighEnergy, audioOut.HighEnergy);
        Assert.Equal(audioIn.BeatIntensity, audioOut.BeatIntensity);
        Assert.Equal(audioIn.IsBeat, audioOut.IsBeat);
        Assert.Equal(bands, audioOut.SpectrumBands);

        byte dxgiId = CaptureSharedMemoryBlock.NameToBackendId("DXGI Desktop Duplication (GPU Downscale)");
        Assert.Equal("DXGI Desktop Duplication (GPU Downscale)", CaptureSharedMemoryBlock.BackendIdToName(dxgiId));
    }

    [Fact]
    public void SettingsStore_CompressedSequenceSavesStorageAndCopySettingsInPlacePreservesReference()
    {
        var seq = new RgbSequenceRecording { Name = "Compression Test", LedCount = 65, DurationSeconds = 10.0 };
        var frameBytes = new byte[65 * 3];
        for (int i = 0; i < frameBytes.Length; i++) frameBytes[i] = (byte)((i * 5) & 0xFF);
        for (int f = 0; f < 120; f++)
        {
            seq.Frames.Add(new RgbSequenceFrame { TimeSeconds = f * 0.08, PackedRgb = (byte[])frameBytes.Clone() });
        }

        byte[] rawIndented = JsonSerializer.SerializeToUtf8Bytes(seq, LumenSyncJsonContext.Default.RgbSequenceRecording);
        string savedPath = SettingsStore.SaveSequenceRecording(seq);
        try
        {
            Assert.True(File.Exists(savedPath));
            long compressedBytes = new FileInfo(savedPath).Length;
            Assert.True(compressedBytes < rawIndented.Length / 4, $"Expected >75% compression, raw={rawIndented.Length}, gz={compressedBytes}");

            var loaded = SettingsStore.LoadSequenceRecording(savedPath);
            Assert.NotNull(loaded);
            Assert.Equal(seq.Name, loaded!.Name);
            Assert.Equal(seq.Frames.Count, loaded.Frames.Count);
            Assert.Equal(seq.Frames[0].PackedRgb, loaded.Frames[0].PackedRgb);
        }
        finally
        {
            try { File.Delete(savedPath); } catch { }
        }

        var target = new AppSettings { Theme = AppThemePreference.Dark };
        var source = new AppSettings
        {
            Theme = AppThemePreference.Light,
            EnableMicaBackdrop = false,
            EnableQuickControls = false,
            QuickControlsWarmMode = QuickControlsWarmMode.AlwaysWarm
        };
        source.Devices.Add(new LightDeviceConfig { Id = "dev-1", Name = "Monitor" });

        Assert.True(target.EnableQuickControls);
        Assert.Equal(QuickControlsWarmMode.IdleTtl, target.QuickControlsWarmMode);

        SettingsStore.CopySettingsInPlace(target, source);
        Assert.Equal(AppThemePreference.Light, target.Theme);
        Assert.False(target.EnableMicaBackdrop);
        Assert.False(target.EnableQuickControls);
        Assert.Equal(QuickControlsWarmMode.AlwaysWarm, target.QuickControlsWarmMode);
        Assert.Single(target.Devices);
        Assert.Equal("dev-1", target.Devices[0].Id);

        // Verify source-generated JSON round-trip for EnableQuickControls and QuickControlsWarmMode
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(target, LumenSyncJsonContext.Default.AppSettings);
        var roundTripped = JsonSerializer.Deserialize(json, LumenSyncJsonContext.Default.AppSettings);
        Assert.NotNull(roundTripped);
        Assert.False(roundTripped!.EnableQuickControls);
        Assert.Equal(QuickControlsWarmMode.AlwaysWarm, roundTripped.QuickControlsWarmMode);

        // Verify legacy JSON without enableQuickControls defaults to true
        var legacy = JsonSerializer.Deserialize("{\"theme\":\"Dark\"}", LumenSyncJsonContext.Default.AppSettings);
        Assert.NotNull(legacy);
        Assert.True(legacy!.EnableQuickControls);

        // Verify compact IPC DTO round-trip for tray QuickControlsEnabled flag
        var trayDto = new IpcTrayUpdateDto { QuickControlsEnabled = false, StatusHeader = "LumenSync · Offline" };
        byte[] trayJson = JsonSerializer.SerializeToUtf8Bytes(trayDto, LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
        var decodedTray = JsonSerializer.Deserialize(trayJson, LumenSyncCompactJsonContext.Default.IpcTrayUpdateDto);
        Assert.NotNull(decodedTray);
        Assert.False(decodedTray!.QuickControlsEnabled);
    }

    [Fact]
    public void PowerBudgetPolicy_DetectsWin1124H2EnergySaverAndLegacyFallbacks()
    {
        // All signals off -> inactive
        Assert.False(PowerBudgetPolicy.IsEnergySaverActive(0, 0, false, 0));

        // Windows 11 24H2+ ENERGY_SAVER_STANDARD (1) and ENERGY_SAVER_HIGH_SAVINGS (2)
        // must be detected even when legacy APIs all report 0 / Off
        Assert.True(PowerBudgetPolicy.IsEnergySaverActive(1, 0, false, 0));
        Assert.True(PowerBudgetPolicy.IsEnergySaverActive(2, 0, false, 0));

        // Legacy fallbacks (Windows 10 / Windows 11 <=23H2)
        Assert.True(PowerBudgetPolicy.IsEnergySaverActive(0, 1, false, 0));
        Assert.True(PowerBudgetPolicy.IsEnergySaverActive(0, 0, true, 0));
        Assert.True(PowerBudgetPolicy.IsEnergySaverActive(0, 0, false, 1));
    }

    [Fact]
    public void PowerBudgetPolicy_GatesBackdropTransparencyOnEnergySaverAndHighContrast()
    {
        Assert.True(PowerBudgetPolicy.ShouldEnableBackdropTransparency(
            userMicaEnabled: true,
            uiAdvancedEffectsEnabled: true,
            registryTransparencyEnabled: true,
            isEnergySaverActive: false,
            isHighContrastActive: false,
            minimizedOrPaused: false));

        // Energy Saver ON disables transparency even when UISettings.AdvancedEffectsEnabled and Registry stay true
        Assert.False(PowerBudgetPolicy.ShouldEnableBackdropTransparency(
            userMicaEnabled: true,
            uiAdvancedEffectsEnabled: true,
            registryTransparencyEnabled: true,
            isEnergySaverActive: true,
            isHighContrastActive: false,
            minimizedOrPaused: false));

        // High Contrast ON disables transparency immediately
        Assert.False(PowerBudgetPolicy.ShouldEnableBackdropTransparency(
            userMicaEnabled: true,
            uiAdvancedEffectsEnabled: true,
            registryTransparencyEnabled: true,
            isEnergySaverActive: false,
            isHighContrastActive: true,
            minimizedOrPaused: false));

        // Minimized or user-disabled Mica stays off
        Assert.False(PowerBudgetPolicy.ShouldEnableBackdropTransparency(true, true, true, false, false, minimizedOrPaused: true));
        Assert.False(PowerBudgetPolicy.ShouldEnableBackdropTransparency(false, true, true, false, false, minimizedOrPaused: false));
    }

    [Fact]
    public void PowerBudgetPolicy_ReducesRenderCapturePreviewAndSensorBudgetsInEnergySaver()
    {
        var ac = PowerBudgetPolicy.ComputeRenderBudgets(
            requestedTargetFps: 30, gameTargetFps: 30, gameMode: false,
            onBatteryCapActive: false, energySaverActive: false,
            anyScreen: true, anyAudio: true, anyOtherContinuousMode: false,
            hasActiveTransitions: false, hasActiveCue: false,
            anyScreenSmoothingEnabled: true, focusTimerRunning: false);

        var battery = PowerBudgetPolicy.ComputeRenderBudgets(
            requestedTargetFps: 30, gameTargetFps: 30, gameMode: false,
            onBatteryCapActive: true, energySaverActive: false,
            anyScreen: true, anyAudio: true, anyOtherContinuousMode: false,
            hasActiveTransitions: false, hasActiveCue: false,
            anyScreenSmoothingEnabled: true, focusTimerRunning: false);

        var energySaver = PowerBudgetPolicy.ComputeRenderBudgets(
            requestedTargetFps: 30, gameTargetFps: 30, gameMode: false,
            onBatteryCapActive: false, energySaverActive: true,
            anyScreen: true, anyAudio: true, anyOtherContinuousMode: false,
            hasActiveTransitions: false, hasActiveCue: false,
            anyScreenSmoothingEnabled: true, focusTimerRunning: false);

        Assert.True(energySaver.CaptureFps < battery.CaptureFps && battery.CaptureFps < ac.CaptureFps);
        Assert.True(energySaver.RenderFps < battery.RenderFps && battery.RenderFps < ac.RenderFps);
        Assert.True(energySaver.FftIntervalSec > battery.FftIntervalSec && battery.FftIntervalSec > ac.FftIntervalSec);
        Assert.True(energySaver.IdleSleepMs > battery.IdleSleepMs && battery.IdleSleepMs > ac.IdleSleepMs);
        Assert.True(energySaver.PreviewPushHz < ac.PreviewPushHz);
        Assert.True(energySaver.SensorTickPeriodSec > ac.SensorTickPeriodSec);
        Assert.True(energySaver.ForceCaptureEcoHint);
        Assert.False(ac.ForceCaptureEcoHint);
    }
}
