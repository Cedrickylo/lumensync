namespace LumenSync.Core.Models;

/// <summary>
/// Bounded data-only declarative plugin manifest (DynamicLight parity).
/// Cannot execute JS, WASM, or native code; starts disabled after every app restart.
/// </summary>
public sealed class DeclarativePluginManifest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Custom Plugin";
    public string Author { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = string.Empty;

    // Runtime-only toggle (intentionally not auto-enabled across restarts)
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EnabledForSession { get; set; } = false;

    public List<StudioComposition> EffectPresets { get; set; } = new();
    public List<GameEventCueRule> GameEventRules { get; set; } = new();
}

public sealed class GameEventCueRule
{
    public string Game { get; set; } = "cs2"; // e.g., cs2
    public string EventName { get; set; } = "kill"; // damage, kill, round_start, bomb_planted, bomb_exploded, flash
    public string ColorHex { get; set; } = "#EF4444";
    public int DurationMs { get; set; } = 900;
    public ZoneSelectionKind Zone { get; set; } = ZoneSelectionKind.All;
}
