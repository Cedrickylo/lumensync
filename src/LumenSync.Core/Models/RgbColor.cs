using System.Globalization;

namespace LumenSync.Core.Models;

public enum ChannelOrder
{
    Rgb = 0,
    Rbg = 1,
    Grb = 2,
    Gbr = 3,
    Brg = 4,
    Bgr = 5
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor White = new(255, 255, 255);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? hex, out RgbColor color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#")) span = span[1..];
        if (span.Length == 3)
        {
            if (byte.TryParse(span[0..1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
                byte.TryParse(span[1..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
                byte.TryParse(span[2..3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                color = new RgbColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17));
                return true;
            }
            return false;
        }
        if (span.Length != 6) return false;
        if (byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rr) &&
            byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var gg) &&
            byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bb))
        {
            color = new RgbColor(rr, gg, bb);
            return true;
        }
        return false;
    }

    public static RgbColor FromHsv(double hueDeg, double saturation, double value)
    {
        double h = ((hueDeg % 360.0) + 360.0) % 360.0;
        double s = Math.Clamp(saturation, 0.0, 1.0);
        double v = Math.Clamp(value, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;

        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return new RgbColor(
            (byte)Math.Clamp(Math.Round((r + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255.0), 0, 255));
    }

    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0;
        if (delta > 1e-6)
        {
            if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
            else h = 60.0 * (((r - g) / delta) + 4.0);
            if (h < 0) h += 360.0;
        }
        double s = max <= 1e-6 ? 0 : delta / max;
        return (h, s, max);
    }

    /// <summary>
    /// Tanner Helland RGB approximation of correlated color temperature (1800K - 10000K).
    /// </summary>
    public static RgbColor FromKelvin(int kelvin)
    {
        double temp = Math.Clamp(kelvin, 1800, 10000) / 100.0;
        double r, g, b;

        if (temp <= 66)
        {
            r = 255;
            g = 99.4708025861 * Math.Log(temp) - 161.1195681661;
            b = temp <= 19 ? 0 : 138.5177312231 * Math.Log(temp - 10) - 305.0447927307;
        }
        else
        {
            r = 329.698727446 * Math.Pow(temp - 60, -0.1332047592);
            g = 288.1221695283 * Math.Pow(temp - 60, -0.0755148492);
            b = 255;
        }

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(r), 0, 255),
            (byte)Math.Clamp(Math.Round(g), 0, 255),
            (byte)Math.Clamp(Math.Round(b), 0, 255));
    }

    public static RgbColor Lerp(RgbColor a, RgbColor b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new RgbColor(
            (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));
    }

    public RgbColor Scale(double factor)
    {
        factor = Math.Max(0.0, factor);
        return new RgbColor(
            (byte)Math.Clamp(Math.Round(R * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(G * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(B * factor), 0, 255));
    }

    /// <summary>
    /// Exact algebraic HSV saturation scaling in RGB space (preserves Hue and Value identically
    /// without ToHsv/FromHsv conversions, branching, or hue-sector math).
    /// </summary>
    public RgbColor ScaleSaturation(double saturationFactor)
    {
        int max = Math.Max(R, Math.Max(G, B));
        int min = Math.Min(R, Math.Min(G, B));
        int delta = max - min;
        if (max == 0 || delta == 0) return this;

        double k = Math.Max(0.0, saturationFactor);
        // Clamp effective multiplier so scaled saturation never exceeds 1.0 (where min' would go < 0)
        double maxScale = (double)max / delta;
        double scale = k < maxScale ? k : maxScale;

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(max - (max - R) * scale), 0, 255),
            (byte)Math.Clamp(Math.Round(max - (max - G) * scale), 0, 255),
            (byte)Math.Clamp(Math.Round(max - (max - B) * scale), 0, 255));
    }

    public RgbColor RemapChannels(ChannelOrder order) => order switch
    {
        ChannelOrder.Rgb => this,
        ChannelOrder.Rbg => new RgbColor(R, B, G),
        ChannelOrder.Grb => new RgbColor(G, R, B),
        ChannelOrder.Gbr => new RgbColor(G, B, R),
        ChannelOrder.Brg => new RgbColor(B, R, G),
        ChannelOrder.Bgr => new RgbColor(B, G, R),
        _ => this
    };

    public int MaxChannelDelta(RgbColor other) =>
        Math.Max(Math.Abs(R - other.R), Math.Max(Math.Abs(G - other.G), Math.Abs(B - other.B)));

    public double PerceivedLuminance() => (0.2126 * R + 0.7152 * G + 0.0722 * B) / 255.0;
}

/// <summary>
/// Hardware 3x3 RGB color-correction matrix (RGB Prism parity) plus per-channel bias gains and gamma.
/// </summary>
public sealed class ColorCorrectionMatrix
{
    private sealed class GammaLutEntry(double gamma, double[] values)
    {
        public double Gamma { get; } = gamma;
        public double[] Values { get; } = values;
    }

    private static readonly double[] LinearLut = CreateLinearLut();
    private volatile GammaLutEntry? _gammaLut;

    public double M00 { get; set; } = 1.0; public double M01 { get; set; } = 0.0; public double M02 { get; set; } = 0.0;
    public double M10 { get; set; } = 0.0; public double M11 { get; set; } = 1.0; public double M12 { get; set; } = 0.0;
    public double M20 { get; set; } = 0.0; public double M21 { get; set; } = 0.0; public double M22 { get; set; } = 1.0;

    public double GainR { get; set; } = 1.0;
    public double GainG { get; set; } = 1.0;
    public double GainB { get; set; } = 1.0;
    public double Gamma { get; set; } = 1.0;

    public static ColorCorrectionMatrix Identity() => new();

    public RgbColor Apply(RgbColor input)
    {
        double gamma = Gamma;
        bool hasGamma = Math.Abs(gamma - 1.0) > 1e-3 && gamma > 0.1;

        // Fast-path identity matrix (most common default configuration)
        if (!hasGamma &&
            M00 == 1.0 && M11 == 1.0 && M22 == 1.0 &&
            M01 == 0.0 && M02 == 0.0 && M10 == 0.0 && M12 == 0.0 && M20 == 0.0 && M21 == 0.0 &&
            GainR == 1.0 && GainG == 1.0 && GainB == 1.0)
        {
            return input;
        }

        double[] lut = hasGamma ? GetGammaLut(gamma) : LinearLut;
        double r = lut[input.R];
        double g = lut[input.G];
        double b = lut[input.B];

        double or = (M00 * r + M01 * g + M02 * b) * GainR;
        double og = (M10 * r + M11 * g + M12 * b) * GainG;
        double ob = (M20 * r + M21 * g + M22 * b) * GainB;

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(or * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(og * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(ob * 255.0), 0, 255));
    }

    private double[] GetGammaLut(double gamma)
    {
        var entry = _gammaLut;
        if (entry is not null && entry.Gamma == gamma)
            return entry.Values;

        var values = new double[256];
        for (int i = 0; i < 256; i++)
        {
            values[i] = Math.Pow(i / 255.0, gamma);
        }
        _gammaLut = new GammaLutEntry(gamma, values);
        return values;
    }

    private static double[] CreateLinearLut()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++)
        {
            lut[i] = i / 255.0;
        }
        return lut;
    }
}
