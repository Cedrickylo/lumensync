namespace LumenSync.Core.Models;

public sealed class ColorPalettePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Palette";
    public string Source { get; set; } = "Custom"; // Custom, BuiltIn, Image, Wallpaper
    public List<string> ColorsHex { get; set; } = new();
}

public sealed class ScenePreset
{
    public const int MaxFavoriteScenes = 6;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Untitled Scene";
    public string Description { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public bool IsBuiltIn { get; set; }
    public int SortOrder { get; set; }
    public string? GlobalHotkey { get; set; } // e.g., "Ctrl+Alt+1"
    public LightingMode Mode { get; set; } = LightingMode.Color;
    public int Brightness { get; set; } = 80;
    public ModeTuningSet Tuning { get; set; } = new();
    public string PreviewHex { get; set; } = "#FFB86C";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ScenePaletteExportBundle
{
    public int SchemaVersion { get; set; } = 1;
    public string ExportedBy { get; set; } = "LumenSync";
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ScenePreset> Scenes { get; set; } = new();
    public List<ColorPalettePreset> Palettes { get; set; } = new();
}

public sealed class ImportConflictPreview
{
    public List<string> NewScenes { get; init; } = new();
    public List<string> ConflictingScenes { get; init; } = new();
    public List<string> NewPalettes { get; init; } = new();
    public List<string> ConflictingPalettes { get; init; } = new();
}

/// <summary>Portable USB handoff bundle (scene + strip calibration without machine-local paths/permissions).</summary>
public sealed class UsbHandoffBundle
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.UtcNow;
    public string DeviceName { get; set; } = "Robobloq Strip";
    public DeviceCalibration Calibration { get; set; } = new();
    public ScenePreset ActiveScene { get; set; } = new();
}
