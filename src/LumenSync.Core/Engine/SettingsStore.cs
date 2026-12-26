using System.Text.Json;
using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

public enum SceneConflictAction
{
    KeepBoth = 0,
    Replace = 1,
    Skip = 2
}

public static class SettingsStore
{
    public static JsonSerializerOptions JsonOptions => LumenSyncJsonContext.Default.Options;

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenSync");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string SequencesDirectory => Path.Combine(DataDirectory, "sequences");

    public static AppSettings LoadOrCreate()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(SequencesDirectory);

        AppSettings settings;
        if (File.Exists(SettingsPath))
        {
            try
            {
                var json = File.ReadAllText(SettingsPath);
                settings = JsonSerializer.Deserialize(json, LumenSyncJsonContext.Default.AppSettings) ?? new AppSettings();
            }
            catch
            {
                settings = new AppSettings();
            }
        }
        else
        {
            settings = new AppSettings();
        }

        EnsureDefaults(settings);
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var tempPath = SettingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, LumenSyncJsonContext.Default.AppSettings);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsPath, overwrite: true);
    }

    public static ModeTuningSet CloneTuning(ModeTuningSet tuning)
    {
        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(tuning, LumenSyncJsonContext.Default.ModeTuningSet);
        return JsonSerializer.Deserialize(utf8, LumenSyncJsonContext.Default.ModeTuningSet) ?? new ModeTuningSet();
    }

    public static ScenePreset CloneScene(ScenePreset scene)
    {
        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(scene, LumenSyncJsonContext.Default.ScenePreset);
        return JsonSerializer.Deserialize(utf8, LumenSyncJsonContext.Default.ScenePreset) ?? new ScenePreset();
    }

    public static void EnsureDefaults(AppSettings settings)
    {
        if (settings.Scenes.Count == 0)
        {
            settings.Scenes.AddRange(CreateStarterScenes());
        }
        if (settings.Palettes.Count == 0)
        {
            settings.Palettes.AddRange(CreateStarterPalettes());
        }
        EnforceMaxFavorites(settings);
    }

    /// <summary>Ensures at most <see cref="ScenePreset.MaxFavoriteScenes"/> scenes are marked favorite.</summary>
    public static void EnforceMaxFavorites(AppSettings settings)
    {
        int kept = 0;
        foreach (var scene in settings.Scenes.OrderBy(s => s.SortOrder))
        {
            if (!scene.IsFavorite) continue;
            if (kept < ScenePreset.MaxFavoriteScenes) kept++;
            else scene.IsFavorite = false;
        }
    }

    public static List<ScenePreset> CreateStarterScenes() => new()
    {
        new ScenePreset
        {
            Id = "warm-desk",
            Name = "Warm Desk",
            Description = "Calibrated warm bias light for focused evening work.",
            IsBuiltIn = true,
            IsFavorite = true,
            SortOrder = 0,
            Mode = LightingMode.Color,
            Brightness = 65,
            PreviewHex = "#FFB46A",
            Tuning = new ModeTuningSet
            {
                Color = new ColorModeSettings { UseWhiteTemperature = true, Kelvin = 3200, HexColor = "#FFB46A" }
            }
        },
        new ScenePreset
        {
            Id = "cinema",
            Name = "Cinema",
            Description = "Soft D65 neutral backlight for movie watching and high-contrast OLED viewing.",
            IsBuiltIn = true,
            IsFavorite = true,
            SortOrder = 1,
            Mode = LightingMode.Color,
            Brightness = 32,
            PreviewHex = "#F5F3EE",
            Tuning = new ModeTuningSet
            {
                Color = new ColorModeSettings { UseWhiteTemperature = true, Kelvin = 6500, HexColor = "#F5F3EE" }
            }
        },
        new ScenePreset
        {
            Id = "neon",
            Name = "Neon",
            Description = "Crisp cyan-to-magenta animated color flow.",
            IsBuiltIn = true,
            IsFavorite = false,
            SortOrder = 2,
            Mode = LightingMode.Effects,
            Brightness = 85,
            PreviewHex = "#06B6D4",
            Tuning = new ModeTuningSet
            {
                Effects = new EffectModeSettings
                {
                    Effect = BuiltInEffectKind.ColorFlow,
                    Speed = 0.45,
                    PaletteHex = new() { "#06B6D4", "#3B82F6", "#EC4899" }
                }
            }
        },
        new ScenePreset
        {
            Id = "ocean",
            Name = "Ocean",
            Description = "Slow drifting deep teal and seafoam aurora.",
            IsBuiltIn = true,
            IsFavorite = true,
            SortOrder = 3,
            Mode = LightingMode.Effects,
            Brightness = 70,
            PreviewHex = "#0EA5E9",
            Tuning = new ModeTuningSet
            {
                Effects = new EffectModeSettings
                {
                    Effect = BuiltInEffectKind.Aurora,
                    Speed = 0.30,
                    PaletteHex = new() { "#0369A1", "#0EA5E9", "#14B8A6", "#38BDF8" }
                }
            }
        }
    };

    public static List<ColorPalettePreset> CreateStarterPalettes() => new()
    {
        new ColorPalettePreset { Id = "pal-warm", Name = "Studio Warm", Source = "BuiltIn", ColorsHex = new() { "#FFF1E0", "#FFD4A3", "#FFB46A", "#E88D48" } },
        new ColorPalettePreset { Id = "pal-ocean", Name = "Deep Ocean", Source = "BuiltIn", ColorsHex = new() { "#0369A1", "#0EA5E9", "#14B8A6", "#38BDF8" } },
        new ColorPalettePreset { Id = "pal-ember", Name = "Ember Hearth", Source = "BuiltIn", ColorsHex = new() { "#7C2D12", "#C2410C", "#EA580C", "#FDBA74" } },
        new ColorPalettePreset { Id = "pal-nord", Name = "Nord Frost", Source = "BuiltIn", ColorsHex = new() { "#5E81AC", "#81A1C1", "#88C0D0", "#8FBCBB" } }
    };

    public static ImportConflictPreview PreviewImport(AppSettings current, ScenePaletteExportBundle bundle)
    {
        var existingSceneNames = new HashSet<string>(current.Scenes.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        var existingPalNames = new HashSet<string>(current.Palettes.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

        var preview = new ImportConflictPreview();
        foreach (var s in bundle.Scenes)
        {
            if (existingSceneNames.Contains(s.Name)) preview.ConflictingScenes.Add(s.Name);
            else preview.NewScenes.Add(s.Name);
        }
        foreach (var p in bundle.Palettes)
        {
            if (existingPalNames.Contains(p.Name)) preview.ConflictingPalettes.Add(p.Name);
            else preview.NewPalettes.Add(p.Name);
        }
        return preview;
    }

    public static string ExternalLuxFilePath => Path.Combine(DataDirectory, "external-lux.json");

    public static void ApplyImport(AppSettings current, ScenePaletteExportBundle bundle, SceneConflictAction conflictAction)
    {
        // Automatic pre-import backup (DynamicLight parity)
        try
        {
            string backupPath = Path.Combine(DataDirectory, $"library-backup-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.WriteAllText(backupPath, JsonSerializer.Serialize(new ScenePaletteExportBundle
            {
                Scenes = current.Scenes,
                Palettes = current.Palettes
            }, LumenSyncJsonContext.Default.ScenePaletteExportBundle));
        }
        catch { }

        foreach (var s in bundle.Scenes)
        {
            var idx = current.Scenes.FindIndex(x => x.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                if (conflictAction == SceneConflictAction.Replace) current.Scenes[idx] = s;
                else if (conflictAction == SceneConflictAction.KeepBoth)
                {
                    s.Id = Guid.NewGuid().ToString("N")[..8];
                    s.Name = $"{s.Name} (Imported)";
                    s.IsBuiltIn = false;
                    current.Scenes.Add(s);
                }
            }
            else
            {
                current.Scenes.Add(s);
            }
        }
        foreach (var p in bundle.Palettes)
        {
            var idx = current.Palettes.FindIndex(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                if (conflictAction == SceneConflictAction.Replace) current.Palettes[idx] = p;
                else if (conflictAction == SceneConflictAction.KeepBoth)
                {
                    p.Id = Guid.NewGuid().ToString("N")[..8];
                    p.Name = $"{p.Name} (Imported)";
                    current.Palettes.Add(p);
                }
            }
            else
            {
                current.Palettes.Add(p);
            }
        }
        EnforceMaxFavorites(current);
    }

    public static void ApplyImport(AppSettings current, ScenePaletteExportBundle bundle, bool overwriteConflicts) =>
        ApplyImport(current, bundle, overwriteConflicts ? SceneConflictAction.Replace : SceneConflictAction.Skip);

    /// <summary>Exports a privacy-scrubbed diagnostic summary (omits screen content, audio, file paths, and device IDs).</summary>
    public static string BuildPrivacyScrubbedDiagnostics(AppSettings settings, IReadOnlyList<LightDeviceSnapshot> snapshots, bool ecoQosActive)
    {
        var devices = new List<DiagnosticsDeviceEntry>(snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            var d = snapshots[i];
            devices.Add(new DiagnosticsDeviceEntry
            {
                Slot = i + 1,
                Transport = d.Transport.ToString(),
                Status = d.Status.ToString(),
                Mode = d.Mode.ToString(),
                LedCount = d.LedCount,
                PowerOn = d.PowerOn,
                Grouped = d.SyncGroupId is not null,
                Fps = Math.Round(d.FramesPerSecond, 1)
            });
        }

        var payload = new DiagnosticsReport
        {
            App = "LumenSync",
            Version = "1.0.0",
            Runtime = $".NET {Environment.Version.Major}.{Environment.Version.Minor}",
            OsVersion = Environment.OSVersion.VersionString,
            EcoQosActive = ecoQosActive,
            DeviceCount = snapshots.Count,
            Devices = devices,
            SceneCount = settings.Scenes.Count,
            ScheduleCount = settings.Schedules.Count,
            AppRuleCount = settings.AppRules.Count,
            Cs2TelemetryEnabled = settings.Integrations.Cs2TelemetryEnabled
        };
        return JsonSerializer.Serialize(payload, LumenSyncJsonContext.Default.DiagnosticsReport);
    }
}
