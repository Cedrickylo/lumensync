using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Renders Color, Built-in Effects (ColorFlow, Aurora, Breathe, Comet, Ember),
/// 4-layer / 16-zone Studio compositions, Comfort limiters, and device calibration transforms.
/// </summary>
public static class EffectRenderer
{
    public static RgbColor ResolveSolidColor(ColorModeSettings color)
    {
        RgbColor baseColor;
        if (color.UseWhiteTemperature)
        {
            baseColor = RgbColor.FromKelvin(color.Kelvin);
        }
        else if (!RgbColor.TryParseHex(color.HexColor, out baseColor))
        {
            baseColor = new RgbColor(255, 184, 108);
        }

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(baseColor.R * color.BiasGainR), 0, 255),
            (byte)Math.Clamp(Math.Round(baseColor.G * color.BiasGainG), 0, 255),
            (byte)Math.Clamp(Math.Round(baseColor.B * color.BiasGainB), 0, 255));
    }

    public static void RenderCircadian(CircadianModeSettings s, DateTime localNow, Span<RgbColor> leds, out int suggestedBrightness)
    {
        double hour = localNow.Hour + localNow.Minute / 60.0;
        double warmthT; // 0 = full day, 1 = full night

        if (hour >= s.DayStartHour && hour < s.SunsetStartHour)
        {
            warmthT = 0.0;
        }
        else if (hour >= s.SunsetStartHour && hour < s.NightStartHour)
        {
            double span = Math.Max(0.5, s.NightStartHour - s.SunsetStartHour);
            warmthT = Math.Clamp((hour - s.SunsetStartHour) / span, 0.0, 1.0);
        }
        else if (hour >= s.NightStartHour || hour < s.DayStartHour - 1)
        {
            warmthT = 1.0;
        }
        else
        {
            // Dawn ramp (1 hour before DayStartHour)
            warmthT = Math.Clamp(s.DayStartHour - hour, 0.0, 1.0);
        }

        int kelvin = (int)Math.Round(s.DayKelvin + (s.NightKelvin - s.DayKelvin) * warmthT);
        suggestedBrightness = (int)Math.Round(s.DayBrightness + (s.NightBrightness - s.DayBrightness) * warmthT);
        leds.Fill(RgbColor.FromKelvin(kelvin));
    }

    public static void RenderPcLoad(PcLoadModeSettings s, double cpuPercent, double ramPercent, Span<RgbColor> leds)
    {
        if (leds.Length == 0) return;
        double load = s.IncludeMemoryLoad
            ? Math.Clamp(cpuPercent * 0.7 + ramPercent * 0.3, 0, 100) / 100.0
            : Math.Clamp(cpuPercent, 0, 100) / 100.0;

        RgbColor.TryParseHex(s.IdleHex, out var idle);
        RgbColor.TryParseHex(s.MidHex, out var mid);
        RgbColor.TryParseHex(s.HighHex, out var high);

        RgbColor loadColor = load < 0.55
            ? RgbColor.Lerp(idle, mid, load / 0.55)
            : RgbColor.Lerp(mid, high, (load - 0.55) / 0.45);

        if (!s.ShowAsBarMeter || leds.Length == 1)
        {
            leds.Fill(loadColor);
            return;
        }

        int lit = Math.Max(1, (int)Math.Round(load * leds.Length));
        for (int i = 0; i < leds.Length; i++)
        {
            if (i < lit)
            {
                double t = (double)i / Math.Max(1, leds.Length - 1);
                var c = t < 0.55 ? RgbColor.Lerp(idle, mid, t / 0.55) : RgbColor.Lerp(mid, high, (t - 0.55) / 0.45);
                leds[i] = c;
            }
            else
            {
                leds[i] = idle.Scale(0.12);
            }
        }
    }

    /// <summary>
    /// Computes a cohesive softened complementary / ambient shadow tint for a secondary ELK-BLEDOM strip
    /// paired with a Robobloq monitor backlight.
    /// </summary>
    public static RgbColor ComputeComplementaryAmbientTint(RgbColor primaryColor)
    {
        var (h, s, v) = primaryColor.ToHsv();
        // Split-complementary shift (+150 deg) with restrained saturation and calm ambient brightness
        double compHue = (h + 150.0) % 360.0;
        double restrainedSat = Math.Clamp(s * 0.72, 0.18, 0.78);
        double calmVal = Math.Clamp(0.28 + v * 0.58, 0.22, 0.85);
        return RgbColor.FromHsv(compHue, restrainedSat, calmVal);
    }

    public static void RenderBuiltInEffect(EffectModeSettings settings, double timeSeconds, Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0) return;

        Span<RgbColor> paletteBuf = settings.PaletteHex.Count <= 32
            ? stackalloc RgbColor[Math.Max(1, settings.PaletteHex.Count)]
            : new RgbColor[settings.PaletteHex.Count];
        ReadOnlySpan<RgbColor> palette = ParsePalette(settings.PaletteHex, paletteBuf);
        double dir = settings.Reverse ? -1.0 : 1.0;
        double speed = Math.Clamp(settings.Speed, 0.05, 3.0);
        double scale = Math.Clamp(settings.Scale, 0.25, 4.0);
        double phase = timeSeconds * speed * dir;

        switch (settings.Effect)
        {
            case BuiltInEffectKind.ColorFlow:
                for (int i = 0; i < n; i++)
                {
                    double u = ((double)i / n * scale + phase * 0.25) % 1.0;
                    if (u < 0) u += 1.0;
                    leds[i] = SamplePalette(palette, u);
                }
                break;

            case BuiltInEffectKind.Aurora:
                for (int i = 0; i < n; i++)
                {
                    double x = (double)i / n * scale;
                    double w1 = 0.5 + 0.5 * Math.Sin((x * 2.2 + phase * 0.7) * Math.PI);
                    double w2 = 0.5 + 0.5 * Math.Sin((x * 3.7 - phase * 0.45 + 1.1) * Math.PI);
                    double shimmer = 0.65 + 0.35 * Math.Sin((x * 6.0 + phase * 1.1) * Math.PI);
                    leds[i] = SamplePalette(palette, (w1 * 0.6 + w2 * 0.4)).Scale(shimmer);
                }
                break;

            case BuiltInEffectKind.Breathe:
                double breath = 0.5 - 0.5 * Math.Cos(phase * 1.8);
                double floor = 0.14 + 0.86 * (breath * breath * (3 - 2 * breath));
                double palPos = (Math.Abs(phase) * 0.08) % 1.0;
                var c = SamplePalette(palette, palPos).Scale(floor);
                leds.Fill(c);
                break;

            case BuiltInEffectKind.Comet:
                double head = ((phase * 0.55) % 1.0 + 1.0) % 1.0;
                double tailLen = Math.Clamp(0.32 / scale, 0.08, 0.6);
                for (int i = 0; i < n; i++)
                {
                    double pos = (double)i / n;
                    double d = dir >= 0 ? head - pos : pos - head;
                    if (d < 0) d += 1.0;
                    if (d < tailLen)
                    {
                        double t = 1.0 - (d / tailLen);
                        double glow = t * t;
                        leds[i] = SamplePalette(palette, 1.0 - t).Scale(glow);
                    }
                    else
                    {
                        leds[i] = SamplePalette(palette, 0.0).Scale(0.03);
                    }
                }
                break;

            case BuiltInEffectKind.Ember:
                for (int i = 0; i < n; i++)
                {
                    double x = (double)i / n * scale;
                    double flicker = 0.55
                        + 0.25 * Math.Sin((x * 9.0 + phase * 2.7) * Math.PI)
                        + 0.20 * Math.Sin((x * 17.0 - phase * 4.1) * Math.PI);
                    double warm = Math.Clamp(flicker, 0.15, 1.0);
                    leds[i] = RgbColor.Lerp(new RgbColor(180, 32, 4), new RgbColor(255, 152, 36), warm).Scale(warm);
                }
                break;
        }
    }

    public static void RenderStudio(StudioComposition studio, DeviceCalibration cal, double timeSeconds, Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0) return;

        Span<RgbColor> composite = n <= 128 ? stackalloc RgbColor[n] : new RgbColor[n];
        composite.Clear();

        int layerLimit = Math.Min(studio.Layers.Count, StudioComposition.MaxLayers);
        Span<RgbColor> layerBuf = n <= 128 ? stackalloc RgbColor[n] : new RgbColor[n];

        for (int li = 0; li < layerLimit; li++)
        {
            var layer = studio.Layers[li];
            if (!layer.Enabled || layer.Opacity <= 0.001) continue;

            RenderStudioLayer(layer, timeSeconds, layerBuf);
            for (int i = 0; i < n; i++)
            {
                composite[i] = BlendColor(composite[i], layerBuf[i], layer.BlendOp, layer.Opacity);
            }
        }

        if (studio.Zones.Count == 0)
        {
            composite.CopyTo(leds);
            return;
        }

        leds.Clear();
        int zoneLimit = Math.Min(studio.Zones.Count, StudioComposition.MaxZones);
        for (int zi = 0; zi < zoneLimit; zi++)
        {
            var zone = studio.Zones[zi];
            if (!zone.Enabled) continue;

            RgbColor.TryParseHex(zone.SolidHex, out var zoneSolid);
            double zBright = Math.Clamp(zone.BrightnessPercent / 100.0, 0.0, 1.0);

            for (int i = 0; i < n; i++)
            {
                if (!ZoneContainsLed(zone, i, n, cal)) continue;
                var col = zone.UseEffectLayers ? composite[i] : zoneSolid;
                leds[i] = col.Scale(zBright);
            }
        }
    }

    public static bool ZoneContainsLed(StudioZone zone, int index, int totalLeds, DeviceCalibration cal)
    {
        switch (zone.SelectionKind)
        {
            case ZoneSelectionKind.All:
                return true;
            case ZoneSelectionKind.Range:
                return index >= Math.Min(zone.RangeStart, zone.RangeEnd) &&
                       index <= Math.Max(zone.RangeStart, zone.RangeEnd);
            case ZoneSelectionKind.Indices:
                return zone.ExplicitIndices.Contains(index);
            case ZoneSelectionKind.TopEdge:
                return index >= 0 && index < cal.TopLeds;
            case ZoneSelectionKind.RightEdge:
                return index >= cal.TopLeds && index < cal.TopLeds + cal.RightLeds;
            case ZoneSelectionKind.BottomEdge:
                return index >= cal.TopLeds + cal.RightLeds && index < cal.TopLeds + cal.RightLeds + cal.BottomLeds;
            case ZoneSelectionKind.LeftEdge:
                return index >= cal.TopLeds + cal.RightLeds + cal.BottomLeds && index < totalLeds;
            default:
                return false;
        }
    }

    /// <summary>Applies brightness scaling, comfort ceiling, minimum ambient glow, flash-softening, and hardware color matrix.</summary>
    public static void ApplyPostProcessing(
        Span<RgbColor> leds,
        Span<RgbColor> previousLeds,
        int brightnessPercent,
        ComfortSettings comfort,
        DeviceCalibration calibration,
        double deltaSeconds,
        bool applyChannelRemap)
    {
        int cappedBright = Math.Min(Math.Clamp(brightnessPercent, 0, 100), Math.Clamp(comfort.MaxBrightnessCeiling, 10, 100));
        double scale = cappedBright / 100.0;
        byte minGlow = (byte)Math.Clamp(Math.Round(comfort.MinimumAmbientGlow / 100.0 * 255.0), 0, 51);
        double maxStep = comfort.FlashSofteningEnabled
            ? Math.Max(1.0, comfort.MaxChangePerSecond * Math.Clamp(deltaSeconds, 0.004, 0.2))
            : 255.0;

        for (int i = 0; i < leds.Length; i++)
        {
            var c = leds[i].Scale(scale);

            if (minGlow > 0 && c.R < minGlow && c.G < minGlow && c.B < minGlow)
            {
                c = new RgbColor(
                    Math.Max(c.R, minGlow),
                    Math.Max(c.G, minGlow),
                    Math.Max(c.B, minGlow));
            }

            if (comfort.FlashSofteningEnabled && i < previousLeds.Length)
            {
                var p = previousLeds[i];
                c = new RgbColor(
                    ClampStep(p.R, c.R, maxStep),
                    ClampStep(p.G, c.G, maxStep),
                    ClampStep(p.B, c.B, maxStep));
            }

            if (i < previousLeds.Length) previousLeds[i] = c;

            c = calibration.ColorMatrix.Apply(c);
            if (applyChannelRemap)
            {
                c = c.RemapChannels(calibration.ChannelOrder);
            }
            leds[i] = c;
        }
    }

    /// <summary>Applies physical start-offset and clockwise/counter-clockwise direction mapping for Robobloq strips.</summary>
    public static void ApplyStripGeometry(ReadOnlySpan<RgbColor> logical, Span<RgbColor> physical, DeviceCalibration cal)
    {
        int n = Math.Min(logical.Length, physical.Length);
        if (n == 0) return;

        int offset = ((cal.StartOffset % n) + n) % n;
        for (int i = 0; i < n; i++)
        {
            int src = cal.Direction == StripDirection.Clockwise ? i : (n - 1 - i);
            int dst = (src + offset) % n;
            physical[dst] = logical[i];
        }
    }

    private static void RenderStudioLayer(StudioEffectLayer layer, double timeSeconds, Span<RgbColor> buf)
    {
        Span<RgbColor> paletteBuf = layer.ColorsHex.Count <= 32
            ? stackalloc RgbColor[Math.Max(1, layer.ColorsHex.Count)]
            : new RgbColor[layer.ColorsHex.Count];
        ReadOnlySpan<RgbColor> palette = ParsePalette(layer.ColorsHex, paletteBuf);
        int n = buf.Length;
        double dir = layer.Reverse ? -1.0 : 1.0;
        double phase = timeSeconds * Math.Clamp(layer.Speed, 0.0, 4.0) * dir;
        double scale = Math.Clamp(layer.Scale, 0.2, 5.0);

        switch (layer.Kind)
        {
            case StudioLayerKind.Solid:
                buf.Fill(palette[0]);
                break;

            case StudioLayerKind.Gradient:
                for (int i = 0; i < n; i++)
                {
                    double u = ((double)i / n * scale + phase * 0.2) % 1.0;
                    if (u < 0) u += 1.0;
                    buf[i] = SamplePalette(palette, u);
                }
                break;

            case StudioLayerKind.Wave:
                for (int i = 0; i < n; i++)
                {
                    double w = 0.5 + 0.5 * Math.Sin(((double)i / n * scale * 2.0 + phase) * Math.PI);
                    buf[i] = SamplePalette(palette, w).Scale(0.2 + 0.8 * w);
                }
                break;

            case StudioLayerKind.Breathe:
                double b = 0.5 - 0.5 * Math.Cos(phase * 2.0);
                buf.Fill(SamplePalette(palette, 0.0).Scale(0.1 + 0.9 * b));
                break;

            case StudioLayerKind.ColorSequence:
                int idx = Math.Abs((int)Math.Floor(timeSeconds * Math.Max(0.1, layer.Speed))) % palette.Length;
                buf.Fill(palette[idx]);
                break;
        }
    }

    private static RgbColor BlendColor(RgbColor dst, RgbColor src, StudioBlendOp op, double opacity)
    {
        double a = Math.Clamp(opacity, 0.0, 1.0);
        RgbColor blended = op switch
        {
            StudioBlendOp.Add => new RgbColor(
                (byte)Math.Min(255, dst.R + src.R),
                (byte)Math.Min(255, dst.G + src.G),
                (byte)Math.Min(255, dst.B + src.B)),
            StudioBlendOp.Multiply => new RgbColor(
                (byte)(dst.R * src.R / 255),
                (byte)(dst.G * src.G / 255),
                (byte)(dst.B * src.B / 255)),
            StudioBlendOp.Screen => new RgbColor(
                (byte)(255 - (255 - dst.R) * (255 - src.R) / 255),
                (byte)(255 - (255 - dst.G) * (255 - src.G) / 255),
                (byte)(255 - (255 - dst.B) * (255 - src.B) / 255)),
            _ => src
        };
        return RgbColor.Lerp(dst, blended, a);
    }

    private static byte ClampStep(byte prev, byte target, double maxStep)
    {
        double diff = target - prev;
        if (Math.Abs(diff) <= maxStep) return target;
        return (byte)Math.Clamp(Math.Round(prev + Math.Sign(diff) * maxStep), 0, 255);
    }

    private static ReadOnlySpan<RgbColor> ParsePalette(List<string> hexList, Span<RgbColor> destination)
    {
        int written = 0;
        for (int i = 0; i < hexList.Count && written < destination.Length; i++)
        {
            if (RgbColor.TryParseHex(hexList[i], out var c))
            {
                destination[written++] = c;
            }
        }
        if (written == 0)
        {
            destination[0] = new RgbColor(45, 212, 191);
            written = 1;
        }
        return destination[..written];
    }

    private static RgbColor SamplePalette(ReadOnlySpan<RgbColor> palette, double u)
    {
        if (palette.Length == 1) return palette[0];
        double scaled = Math.Clamp(u, 0.0, 0.999999) * palette.Length;
        int i0 = (int)Math.Floor(scaled) % palette.Length;
        int i1 = (i0 + 1) % palette.Length;
        return RgbColor.Lerp(palette[i0], palette[i1], scaled - Math.Floor(scaled));
    }
}
