namespace LumenSync.Core.Models;

public enum StudioLayerKind
{
    Solid = 0,
    Gradient = 1,
    Wave = 2,
    Breathe = 3,
    ColorSequence = 4
}

public enum StudioBlendOp
{
    Normal = 0,
    Add = 1,
    Multiply = 2,
    Screen = 3
}

public enum ZoneSelectionKind
{
    All = 0,
    Range = 1,
    Indices = 2,
    TopEdge = 3,
    RightEdge = 4,
    BottomEdge = 5,
    LeftEdge = 6
}

/// <summary>One of up to 4 effect layers in Studio authoring (DynamicLight parity).</summary>
public sealed class StudioEffectLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Layer";
    public bool Enabled { get; set; } = true;
    public StudioLayerKind Kind { get; set; } = StudioLayerKind.Gradient;
    public StudioBlendOp BlendOp { get; set; } = StudioBlendOp.Normal;
    public double Opacity { get; set; } = 1.0;
    public double Speed { get; set; } = 0.4;
    public double Scale { get; set; } = 1.0;
    public bool Reverse { get; set; } = false;
    public List<string> ColorsHex { get; set; } = new() { "#2DD4BF", "#3B82F6" };

    public StudioEffectLayer Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        Kind = Kind,
        BlendOp = BlendOp,
        Opacity = Opacity,
        Speed = Speed,
        Scale = Scale,
        Reverse = Reverse,
        ColorsHex = new List<string>(ColorsHex)
    };
}

/// <summary>One of up to 16 addressable LED zones in Studio authoring.</summary>
public sealed class StudioZone
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Zone 1";
    public bool Enabled { get; set; } = true;
    public ZoneSelectionKind SelectionKind { get; set; } = ZoneSelectionKind.All;
    public int RangeStart { get; set; } = 0;
    public int RangeEnd { get; set; } = 15;
    public List<int> ExplicitIndices { get; set; } = new();
    public string SolidHex { get; set; } = "#3B82F6";
    public bool UseEffectLayers { get; set; } = true;
    public int BrightnessPercent { get; set; } = 100;

    public StudioZone Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        SelectionKind = SelectionKind,
        RangeStart = RangeStart,
        RangeEnd = RangeEnd,
        ExplicitIndices = new List<int>(ExplicitIndices),
        SolidHex = SolidHex,
        UseEffectLayers = UseEffectLayers,
        BrightnessPercent = BrightnessPercent
    };
}

public sealed class StudioComposition
{
    public const int MaxLayers = 4;
    public const int MaxZones = 16;

    public string Name { get; set; } = "Custom Studio";
    public List<StudioEffectLayer> Layers { get; set; } = new()
    {
        new StudioEffectLayer
        {
            Name = "Base Gradient",
            Kind = StudioLayerKind.Gradient,
            ColorsHex = new() { "#0EA5E9", "#6366F1", "#14B8A6" }
        }
    };
    public List<StudioZone> Zones { get; set; } = new();

    public StudioComposition Clone() => new()
    {
        Name = Name,
        Layers = Layers.Select(l => l.Clone()).ToList(),
        Zones = Zones.Select(z => z.Clone()).ToList()
    };
}
