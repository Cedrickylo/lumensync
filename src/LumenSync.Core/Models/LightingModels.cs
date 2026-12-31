namespace LumenSync.Core.Models;

public enum LightingMode
{
    Off = 0,
    Color = 1,
    Screen = 2,
    Music = 3,
    Blend = 4,
    Effects = 5,
    Studio = 6,
    Replay = 7,
    BleHardwareEffect = 8,
    Circadian = 9,
    PcLoad = 10,
    Gradient = 11,
    DualZone = 12,
    ReadingLight = 13,
    Nightlight = 14
}

public enum ScreenCaptureSourceKind
{
    FullDisplay = 0,
    SelectedWindow = 1,
    Region = 2
}

public enum MusicVisualStyle
{
    Spectrum = 0,
    Bass = 1,
    Level = 2,
    Wave = 3,
    BeatFlash = 4,
    Sparkle = 5
}

public enum MusicColorSource
{
    CustomColors = 0,
    Palette = 1,
    BuiltInEffect = 2
}

public enum AudioInputSource
{
    SystemLoopback = 0,
    Microphone = 1
}

public enum BuiltInEffectKind
{
    ColorFlow = 0,
    Aurora = 1,
    Breathe = 2,
    Comet = 3,
    Ember = 4,
    RainbowWave = 5,
    OceanWave = 6,
    CyberPulse = 7,
    Twinkle = 8,
    Plasma = 9,
    MeteorShower = 10,
    Candlelight = 11
}

public enum AppThemePreference
{
    System = 0,
    Dark = 1,
    Light = 2
}

public enum AccentColorPreference
{
    System = 0,
    Violet = 1,
    Blue = 2,
    Green = 3,
    Rose = 4,
    Amber = 5
}

public enum UiDensityPreference
{
    Comfortable = 0,
    Compact = 1
}

public enum QuickControlsWarmMode
{
    /// <summary>Keep Quick Controls hidden and memory-trimmed for 3 minutes after use, then exit UI (0 MB idle).</summary>
    IdleTtl = 0,
    /// <summary>Keep Quick Controls hidden and memory-trimmed in RAM for instant tray opening.</summary>
    AlwaysWarm = 1,
    /// <summary>Exit the UI process immediately on dismiss for 0 MB UI RAM right away.</summary>
    ExitImmediately = 2
}

public enum GameModeActivationPolicy
{
    AutoFullscreenAndManual = 0,
    WhitelistOnly = 1,
    ManualOnly = 2
}

public sealed class ColorModeSettings
{
    public string HexColor { get; set; } = "#FFB86C";
    public bool UseWhiteTemperature { get; set; } = false;
    public bool BiasCalibrationActive { get; set; } = false;
    public int Kelvin { get; set; } = 4500;
    public double BiasGainR { get; set; } = 1.0; // 0..2.0 (0-200%)
    public double BiasGainG { get; set; } = 1.0;
    public double BiasGainB { get; set; } = 1.0;
    public string CalibrationNote { get; set; } = string.Empty;
}

public sealed class ScreenModeSettings
{
    public ScreenCaptureSourceKind SourceKind { get; set; } = ScreenCaptureSourceKind.FullDisplay;
    public int DisplayIndex { get; set; } = 0;
    public string? TargetWindowTitle { get; set; }
    public long TargetWindowHwnd { get; set; }

    public double CropLeft { get; set; } = 0.0;
    public double CropTop { get; set; } = 0.0;
    public double CropRight { get; set; } = 1.0;
    public double CropBottom { get; set; } = 1.0;

    public bool BlackBarDetection { get; set; } = true;
    public int BlackBarThreshold { get; set; } = 12;
    public double BalanceR { get; set; } = 1.0;
    public double BalanceG { get; set; } = 1.0;
    public double BalanceB { get; set; } = 1.0;
    public double Gamma { get; set; } = 1.15;
    public double Saturation { get; set; } = 1.25;
    public double Smoothing { get; set; } = 0.45;
    public int TargetFps { get; set; } = 30;
}

public sealed class MusicModeSettings
{
    public AudioInputSource AudioSource { get; set; } = AudioInputSource.SystemLoopback;
    public MusicVisualStyle Style { get; set; } = MusicVisualStyle.Spectrum;
    public MusicColorSource ColorSource { get; set; } = MusicColorSource.CustomColors;
    public BuiltInEffectKind ReactiveEffect { get; set; } = BuiltInEffectKind.Aurora;
    public double Sensitivity { get; set; } = 0.55;
    public double BeatResponse { get; set; } = 0.65;
    public double Gain { get; set; } = 1.4;
    public double InputGainDb { get; set; } = 0.0; // -24..+24 dB
    public double NoiseGate { get; set; } = 0.04;
    public double Release { get; set; } = 0.72;
    public string PrimaryHex { get; set; } = "#3B82F6";
    public string SecondaryHex { get; set; } = "#F97316";
    public string BeatAccentHex { get; set; } = "#FFFFFF";
    public string? PaletteId { get; set; }
    public List<string> PaletteHex { get; set; } = new() { "#3B82F6", "#8B5CF6", "#F97316" };
}

public sealed class BlendModeSettings
{
    public double ScreenWeight { get; set; } = 0.75;
    public double AudioBrightnessDepth { get; set; } = 0.60;
    public bool KeepRunningIfOneSourceFails { get; set; } = true;
}

public sealed class EffectModeSettings
{
    public BuiltInEffectKind Effect { get; set; } = BuiltInEffectKind.Aurora;
    public double Speed { get; set; } = 0.35;
    public double Scale { get; set; } = 1.0;
    public double Smoothing { get; set; } = 0.40;
    public bool Reverse { get; set; } = false;
    public string? PaletteId { get; set; }
    public List<string> PaletteHex { get; set; } = new() { "#2DD4BF", "#3B82F6", "#6366F1", "#EC4899" };
}

public sealed class BleHardwareEffectSettings
{
    public byte EffectId { get; set; } = 0x8A; // 7-color crossfade
    public int Speed { get; set; } = 50;
}

public sealed class ReplayModeSettings
{
    public string? SequenceFilePath { get; set; }
    public double TrimStartSeconds { get; set; } = 0.0;
    public double TrimEndSeconds { get; set; } = 60.0;
    public double SpeedMultiplier { get; set; } = 1.0;
    public bool Loop { get; set; } = true;
    public bool RemapToCurrentStrip { get; set; } = true;
}

public sealed class CircadianModeSettings
{
    public int DayStartHour { get; set; } = 7;
    public int SunsetStartHour { get; set; } = 18;
    public int NightStartHour { get; set; } = 22;
    public int DayKelvin { get; set; } = 5600;
    public int NightKelvin { get; set; } = 2700;
    public int DayBrightness { get; set; } = 85;
    public int NightBrightness { get; set; } = 42;
}

public sealed class PcLoadModeSettings
{
    public bool IncludeMemoryLoad { get; set; } = true;
    public string IdleHex { get; set; } = "#0EA5E9";
    public string MidHex { get; set; } = "#F59E0B";
    public string HighHex { get; set; } = "#EF4444";
    public bool ShowAsBarMeter { get; set; } = true;
}

public sealed class GradientModeSettings
{
    public string? PaletteId { get; set; }
    public List<string> PaletteHex { get; set; } = new() { "#0EA5E9", "#8B5CF6", "#EC4899" };
    public double Offset { get; set; } = 0.0; // 0..1 phase shift along strip
    public bool Reverse { get; set; } = false;
    public bool SmoothWrap { get; set; } = false;
}

public sealed class DualZoneModeSettings
{
    public string PrimaryHex { get; set; } = "#06B6D4";
    public string SecondaryHex { get; set; } = "#EC4899";
    public double SplitPosition { get; set; } = 0.5; // 0.1..0.9
    public double Feather { get; set; } = 0.14;      // 0..0.5 soft transition width
    public bool TopVsSidesLayout { get; set; } = false;
}

public sealed class ReadingLightModeSettings
{
    public int Kelvin { get; set; } = 4500;          // 2700..6500K
    public double CenterFocusBoost { get; set; } = 0.15; // 0..0.4 gentle top-center emphasis
    public bool WarmEdgeSoftening { get; set; } = true;
}

public sealed class NightlightModeSettings
{
    public string HexColor { get; set; } = "#FF6B1A";
    public int BrightnessPercent { get; set; } = 14; // 1..35%
    public int SleepFadeMinutes { get; set; } = 0;   // 0 = stay on, >0 = fade out over N minutes
    public bool GentlePulse { get; set; } = false;
}

public sealed class ModeTuningSet
{
    public ColorModeSettings Color { get; set; } = new();
    public ScreenModeSettings Screen { get; set; } = new();
    public MusicModeSettings Music { get; set; } = new();
    public BlendModeSettings Blend { get; set; } = new();
    public EffectModeSettings Effects { get; set; } = new();
    public BleHardwareEffectSettings BleHardware { get; set; } = new();
    public ReplayModeSettings Replay { get; set; } = new();
    public StudioComposition Studio { get; set; } = new();
    public CircadianModeSettings Circadian { get; set; } = new();
    public PcLoadModeSettings PcLoad { get; set; } = new();
    public GradientModeSettings Gradient { get; set; } = new();
    public DualZoneModeSettings DualZone { get; set; } = new();
    public ReadingLightModeSettings ReadingLight { get; set; } = new();
    public NightlightModeSettings Nightlight { get; set; } = new();
}

public sealed class GameModeSettings
{
    public GameModeActivationPolicy ActivationPolicy { get; set; } = GameModeActivationPolicy.AutoFullscreenAndManual;
    public bool ManualEnabled { get; set; } = false;
    public bool PreferDxgiCapture { get; set; } = true;
    public bool DirectReactCurve { get; set; } = true;
    public int GameTargetFps { get; set; } = 30;
    public bool ThrottleBleDuringGames { get; set; } = true;
    public int GameBleMaxHz { get; set; } = 10;
    public bool PauseBleDuringGames { get; set; } = false;
    public bool PauseUiPreviewWhileGaming { get; set; } = true;
    public List<string> WhitelistedProcesses { get; set; } = new() { "cs2", "valorant", "cyberpunk2077", "eldenring", "helldivers2" };
}

public sealed class ComfortSettings
{
    public int MaxBrightnessCeiling { get; set; } = 100;
    public bool SmoothColorTransitions { get; set; } = true;
    public int ColorTransitionMs { get; set; } = 420;
    public bool FlashSofteningEnabled { get; set; } = false;
    public double MaxChangePerSecond { get; set; } = 320.0;
    public int MinimumAmbientGlow { get; set; } = 0;
}

public sealed class AmbientSensorSettings
{
    public bool Enabled { get; set; } = false;
    public bool UseExternalLux { get; set; } = false;
    public bool WatchExternalLuxFile { get; set; } = false;
    public double ExternalLux { get; set; } = 150.0;
    public double MinLux { get; set; } = 10.0;
    public double MaxLux { get; set; } = 500.0;
    public int MinBrightnessPercent { get; set; } = 25;
    public int MaxBrightnessPercent { get; set; } = 100;
    public int SmoothingSeconds { get; set; } = 8; // 1..120s exponential smoothing
    public int FallbackBrightnessPercent { get; set; } = 60;
}

public sealed class OptInIntegrationsSettings
{
    public bool Cs2TelemetryEnabled { get; set; } = false;
    public int Cs2TelemetryPort { get; set; } = 48723;
    public string Cs2AuthToken { get; set; } = string.Empty;
}

public sealed class AppSettings
{
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public AccentColorPreference Accent { get; set; } = AccentColorPreference.System;
    public UiDensityPreference Density { get; set; } = UiDensityPreference.Comfortable;
    public bool EnableMicaBackdrop { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool RestoreLastStateOnStartup { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    // Separate lifecycle controls (100% DynamicLight parity)
    public bool TurnOffOnSleepOrLock { get; set; } = true;
    public bool TurnOffOnDisplaySleep { get; set; } = true;
    public bool TurnOffOnLock { get; set; } = true;
    public bool TurnOffOnQuit { get; set; } = true;

    public bool AutoCaptureRecovery { get; set; } = true;
    public bool EnableEcoQosWhenDisconnected { get; set; } = true;
    public bool TrimMemoryInTray { get; set; } = true;
    public bool BatterySaverFpsCap { get; set; } = true;
    public bool RecordHistoryEnabled { get; set; } = false;
    public bool EnableQuickControls { get; set; } = true;
    public bool QuickControlsAlwaysOnTop { get; set; } = true;
    public QuickControlsWarmMode QuickControlsWarmMode { get; set; } = QuickControlsWarmMode.IdleTtl;

    public GameModeSettings GameMode { get; set; } = new();
    public ComfortSettings Comfort { get; set; } = new();
    public AmbientSensorSettings AmbientSensor { get; set; } = new();
    public OptInIntegrationsSettings Integrations { get; set; } = new();
    public UpdateSettings Updates { get; set; } = new();

    public List<LightDeviceConfig> Devices { get; set; } = new();
    public List<SyncGroupConfig> SyncGroups { get; set; } = new();
    public List<ScenePreset> Scenes { get; set; } = new();
    public List<ColorPalettePreset> Palettes { get; set; } = new();
    public List<ScheduleRule> Schedules { get; set; } = new();
    public List<AppSceneRule> AppRules { get; set; } = new();
    public QuietHoursConfig QuietHours { get; set; } = new();
    public List<StateHistoryEntry> RecentHistory { get; set; } = new();
}
