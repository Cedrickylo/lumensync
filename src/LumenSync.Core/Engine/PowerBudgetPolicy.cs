namespace LumenSync.Core.Engine;

/// <summary>
/// Pure, testable power-saving and resource-budget policy shared across Engine, Capture, and UI.
/// </summary>
public static class PowerBudgetPolicy
{
    public readonly record struct RenderBudgets(
        int CaptureFps,
        int RenderFps,
        double FftIntervalSec,
        double StaticCaptureIntervalSec,
        int IdleSleepMs,
        int SilentMusicFps,
        int PreviewPushHz,
        double SensorTickPeriodSec,
        bool ForceCaptureEcoHint);

    /// <summary>
    /// Evaluates whether Energy Saver is active from any OS signal:
    /// Windows 11 24H2+ GUID_ENERGY_SAVER_STATUS (1=Standard, 2=High Savings),
    /// legacy GUID_POWER_SAVING_STATUS, WinRT PowerManager.EnergySaverStatus,
    /// or Win32 SYSTEM_POWER_STATUS.SystemStatusFlag.
    /// </summary>
    public static bool IsEnergySaverActive(
        int energySaverSettingValue,
        int powerSavingSettingValue,
        bool winRtEnergySaverOn,
        byte systemStatusFlag)
        => energySaverSettingValue != 0
        || powerSavingSettingValue != 0
        || winRtEnergySaverOn
        || systemStatusFlag != 0;

    /// <summary>
    /// Evaluates whether Mica/Acrylic transparency should be active for a window.
    /// High Contrast and Energy Saver always disable transparency immediately.
    /// </summary>
    public static bool ShouldEnableBackdropTransparency(
        bool userMicaEnabled,
        bool uiAdvancedEffectsEnabled,
        bool registryTransparencyEnabled,
        bool isEnergySaverActive,
        bool isHighContrastActive,
        bool minimizedOrPaused)
        => !minimizedOrPaused
        && !isHighContrastActive
        && !isEnergySaverActive
        && userMicaEnabled
        && uiAdvancedEffectsEnabled
        && registryTransparencyEnabled;

    /// <summary>
    /// Computes dynamic render/capture/sensor/preview budgets across AC, Battery, and Energy Saver tiers.
    /// </summary>
    public static RenderBudgets ComputeRenderBudgets(
        int requestedTargetFps,
        int gameTargetFps,
        bool gameMode,
        bool onBatteryCapActive,
        bool energySaverActive,
        bool anyScreen,
        bool anyAudio,
        bool anyOtherContinuousMode,
        bool hasActiveTransitions,
        bool hasActiveCue,
        bool anyScreenSmoothingEnabled,
        bool focusTimerRunning)
    {
        int captureFps = requestedTargetFps;
        if (gameMode)
        {
            captureFps = Math.Clamp(gameTargetFps, 15, 60);
        }

        if (energySaverActive)
        {
            captureFps = Math.Min(captureFps, 12);
        }
        else if (onBatteryCapActive)
        {
            captureFps = Math.Min(captureFps, 20);
        }

        int renderFps;
        if (energySaverActive)
        {
            renderFps = anyScreen && !anyAudio && !anyOtherContinuousMode && !hasActiveTransitions && !hasActiveCue && !anyScreenSmoothingEnabled
                ? captureFps
                : Math.Clamp(Math.Max(captureFps, 16), 12, 18);
        }
        else if (anyScreen && !anyAudio && !anyOtherContinuousMode && !hasActiveTransitions && !hasActiveCue && !anyScreenSmoothingEnabled)
        {
            renderFps = captureFps;
        }
        else if (gameMode)
        {
            renderFps = Math.Clamp(Math.Max(captureFps, 30), 20, 40);
        }
        else if (onBatteryCapActive)
        {
            renderFps = Math.Max(captureFps, 28);
        }
        else if (anyAudio && !anyScreen && !anyOtherContinuousMode && !hasActiveTransitions)
        {
            renderFps = 40;
        }
        else
        {
            renderFps = Math.Max(captureFps, 50);
        }

        if (hasActiveTransitions && !energySaverActive && !onBatteryCapActive && !gameMode)
        {
            renderFps = Math.Max(renderFps, 55);
        }

        double fftInterval = energySaverActive
            ? (1.0 / 15.0)
            : (onBatteryCapActive ? (1.0 / 24.0) : (gameMode ? (1.0 / 30.0) : (1.0 / 35.0)));

        double staticCaptureInterval = energySaverActive
            ? 0.500
            : (onBatteryCapActive ? 0.333 : 0.250);

        int idleSleepMs = energySaverActive
            ? 500
            : (onBatteryCapActive ? 333 : 250);

        int silentMusicFps = energySaverActive
            ? 8
            : (onBatteryCapActive ? 12 : 15);

        int previewPushHz = energySaverActive ? 6 : 18;

        double sensorTickPeriodSec = focusTimerRunning
            ? 1.0
            : (energySaverActive ? 4.0 : 2.0);

        return new RenderBudgets(
            CaptureFps: captureFps,
            RenderFps: renderFps,
            FftIntervalSec: fftInterval,
            StaticCaptureIntervalSec: staticCaptureInterval,
            IdleSleepMs: idleSleepMs,
            SilentMusicFps: silentMusicFps,
            PreviewPushHz: previewPushHz,
            SensorTickPeriodSec: sensorTickPeriodSec,
            ForceCaptureEcoHint: energySaverActive);
    }
}
