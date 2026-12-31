using System.IO.Compression;
using System.Security.Cryptography;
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
    public static string UpdatesDirectory => Path.Combine(DataDirectory, "updates");
    public static string CrashLogPath => Path.Combine(DataDirectory, "crash.log");

    private static readonly global::System.Threading.Lock s_saveLock = new();
    private static byte[]? s_lastSavedSettingsHash;
    private const long MaxCrashLogBytes = 128 * 1024; // 128 KB cap to avoid unbounded disk growth
    private const int MaxLibraryBackups = 5;

    public static AppSettings LoadOrCreate()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(SequencesDirectory);

        AppSettings settings;
        if (File.Exists(SettingsPath))
        {
            try
            {
                byte[] raw = File.ReadAllBytes(SettingsPath);
                settings = JsonSerializer.Deserialize(raw, LumenSyncJsonContext.Default.AppSettings) ?? new AppSettings();
                lock (s_saveLock)
                {
                    s_lastSavedSettingsHash = SHA256.HashData(raw);
                }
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
        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(settings, LumenSyncJsonContext.Default.AppSettings);
        byte[] hash = SHA256.HashData(utf8);

        lock (s_saveLock)
        {
            // Skip redundant SSD writes when settings bytes are unchanged
            if (s_lastSavedSettingsHash is not null && s_lastSavedSettingsHash.AsSpan().SequenceEqual(hash) && File.Exists(SettingsPath))
            {
                return;
            }

            Directory.CreateDirectory(DataDirectory);
            var tempPath = SettingsPath + $".{Environment.ProcessId}.tmp";
            File.WriteAllBytes(tempPath, utf8);
            File.Move(tempPath, SettingsPath, overwrite: true);
            s_lastSavedSettingsHash = hash;
        }
    }

    /// <summary>
    /// Appends a timestamped crash/recovery entry to crash.log while capping total file size
    /// to <see cref="MaxCrashLogBytes"/> so logs never accumulate unbounded disk consumption.
    /// </summary>
    public static void AppendCrashLog(string processRole, string message)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string entry = $"[{DateTimeOffset.Now:O}] [{processRole} pid={Environment.ProcessId}] {message}\r\n\r\n";

            if (File.Exists(CrashLogPath))
            {
                var fi = new FileInfo(CrashLogPath);
                if (fi.Length > MaxCrashLogBytes)
                {
                    // Keep the newest half of the log when rotating
                    byte[] existing = File.ReadAllBytes(CrashLogPath);
                    int keepStart = Math.Max(0, existing.Length - (int)(MaxCrashLogBytes / 2));
                    using var fs = new FileStream(CrashLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    fs.Write(existing, keepStart, existing.Length - keepStart);
                }
            }

            using var appendFs = new FileStream(CrashLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(appendFs);
            writer.Write(entry);
        }
        catch { }
    }

    /// <summary>Saves an RGB sequence recording as compact GZip-compressed JSON (~80% smaller on disk).</summary>
    public static string SaveSequenceRecording(RgbSequenceRecording recording)
    {
        Directory.CreateDirectory(SequencesDirectory);
        string safeName = $"seq_{DateTime.Now:yyyyMMdd_HHmmss}.lseq.gz";
        string path = Path.Combine(SequencesDirectory, safeName);
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        JsonSerializer.Serialize(gz, recording, LumenSyncCompactJsonContext.Default.RgbSequenceRecording);
        return path;
    }

    /// <summary>Loads either a compressed (.lseq.gz) or legacy (.json) RGB sequence recording.</summary>
    public static RgbSequenceRecording? LoadSequenceRecording(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                using var fs = File.OpenRead(path);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                return JsonSerializer.Deserialize(gz, LumenSyncCompactJsonContext.Default.RgbSequenceRecording);
            }
            return JsonSerializer.Deserialize(File.ReadAllText(path), LumenSyncJsonContext.Default.RgbSequenceRecording);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Copies all settings fields from <paramref name="source"/> into <paramref name="target"/> in place.</summary>
    public static void CopySettingsInPlace(AppSettings target, AppSettings source)
    {
        target.Theme = source.Theme;
        target.Accent = source.Accent;
        target.Density = source.Density;
        target.EnableMicaBackdrop = source.EnableMicaBackdrop;
        target.StartWithWindows = source.StartWithWindows;
        target.StartMinimizedToTray = source.StartMinimizedToTray;
        target.RestoreLastStateOnStartup = source.RestoreLastStateOnStartup;
        target.MinimizeToTrayOnClose = source.MinimizeToTrayOnClose;
        target.TurnOffOnSleepOrLock = source.TurnOffOnSleepOrLock;
        target.TurnOffOnDisplaySleep = source.TurnOffOnDisplaySleep;
        target.TurnOffOnLock = source.TurnOffOnLock;
        target.TurnOffOnQuit = source.TurnOffOnQuit;
        target.AutoCaptureRecovery = source.AutoCaptureRecovery;
        target.EnableEcoQosWhenDisconnected = source.EnableEcoQosWhenDisconnected;
        target.TrimMemoryInTray = source.TrimMemoryInTray;
        target.BatterySaverFpsCap = source.BatterySaverFpsCap;
        target.RecordHistoryEnabled = source.RecordHistoryEnabled;
        target.EnableQuickControls = source.EnableQuickControls;
        target.QuickControlsAlwaysOnTop = source.QuickControlsAlwaysOnTop;
        target.QuickControlsWarmMode = source.QuickControlsWarmMode;

        target.GameMode = source.GameMode;
        target.Comfort = source.Comfort;
        target.AmbientSensor = source.AmbientSensor;
        target.Integrations = source.Integrations;
        target.Updates = source.Updates ?? new UpdateSettings();
        target.QuietHours = source.QuietHours;

        target.Devices.Clear();
        target.Devices.AddRange(source.Devices);

        target.SyncGroups.Clear();
        target.SyncGroups.AddRange(source.SyncGroups);

        target.Scenes.Clear();
        target.Scenes.AddRange(source.Scenes);

        target.Palettes.Clear();
        target.Palettes.AddRange(source.Palettes);

        target.Schedules.Clear();
        target.Schedules.AddRange(source.Schedules);

        target.AppRules.Clear();
        target.AppRules.AddRange(source.AppRules);

        target.RecentHistory.Clear();
        target.RecentHistory.AddRange(source.RecentHistory);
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

            // Prune older library backups so storage stays bounded
            var backups = Directory.GetFiles(DataDirectory, "library-backup-*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(MaxLibraryBackups);
            foreach (var old in backups)
            {
                try { File.Delete(old); } catch { }
            }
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
            Version = AppVersionInfo.CurrentVersion,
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
