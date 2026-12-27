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
        Span<RgbColor> paletteBuf = settings.PaletteHex.Count <= 32
            ? stackalloc RgbColor[Math.Max(1, settings.PaletteHex.Count)]
            : new RgbColor[settings.PaletteHex.Count];
        ReadOnlySpan<RgbColor> palette = ParsePalette(settings.PaletteHex, paletteBuf);
        RenderBuiltInEffect(settings.Effect, settings.Speed, settings.Scale, settings.Reverse, palette, timeSeconds, leds);
    }

    public static void RenderBuiltInEffect(
        BuiltInEffectKind effect,
        double rawSpeed,
        double rawScale,
        bool reverse,
        ReadOnlySpan<RgbColor> palette,
        double timeSeconds,
        Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0 || palette.Length == 0) return;

        double dir = reverse ? -1.0 : 1.0;
        double speed = Math.Clamp(rawSpeed, 0.05, 3.0);
        double scale = Math.Clamp(rawScale, 0.25, 4.0);
        double phase = timeSeconds * speed * dir;

        switch (effect)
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

            case BuiltInEffectKind.RainbowWave:
                for (int i = 0; i < n; i++)
                {
                    double hue = (((double)i / n * scale * 360.0) + phase * 110.0) % 360.0;
                    if (hue < 0) hue += 360.0;
                    leds[i] = RgbColor.FromHsv(hue, 0.94, 1.0);
                }
                break;

            case BuiltInEffectKind.OceanWave:
                for (int i = 0; i < n; i++)
                {
                    double x = (double)i / n * scale;
                    double swell1 = 0.5 + 0.5 * Math.Sin((x * 1.8 + phase * 0.65) * Math.PI);
                    double swell2 = 0.5 + 0.5 * Math.Sin((x * 3.1 - phase * 0.42 + 0.8) * Math.PI);
                    double foam = Math.Pow(Math.Clamp(swell1 * 0.65 + swell2 * 0.35, 0.0, 1.0), 2.6);
                    var deep = new RgbColor(4, 34, 88);
                    var midSea = new RgbColor(14, 152, 198);
                    var crest = new RgbColor(168, 245, 255);
                    var baseWater = RgbColor.Lerp(deep, midSea, swell1 * 0.6 + swell2 * 0.4);
                    leds[i] = RgbColor.Lerp(baseWater, crest, foam * 0.72);
                }
                break;

            case BuiltInEffectKind.CyberPulse:
                for (int i = 0; i < n; i++)
                {
                    double centered = Math.Abs(((double)i / Math.Max(1, n - 1)) * 2.0 - 1.0);
                    double ring = 0.5 + 0.5 * Math.Sin((centered * scale * 3.2 - phase * 1.8) * Math.PI);
                    double sharp = Math.Pow(ring, 1.8);
                    double u = (centered * 0.7 + (Math.Abs(phase) * 0.12)) % 1.0;
                    leds[i] = SamplePalette(palette, u).Scale(0.18 + 0.82 * sharp);
                }
                break;

            case BuiltInEffectKind.Twinkle:
                for (int i = 0; i < n; i++)
                {
                    double seed = (i * 1.61803398875) % 1.0;
                    double freq = 1.4 + (seed * 2.2);
                    double glint = 0.5 + 0.5 * Math.Sin((phase * freq + seed * 6.28318) * Math.PI);
                    double sparkle = Math.Pow(glint, 6.0);
                    var baseCol = SamplePalette(palette, (double)i / n * scale % 1.0).Scale(0.28);
                    leds[i] = RgbColor.Lerp(baseCol, RgbColor.White, sparkle * 0.85);
                }
                break;

            case BuiltInEffectKind.Plasma:
                for (int i = 0; i < n; i++)
                {
                    double x = (double)i / n * scale;
                    double v1 = Math.Sin((x * 3.0 + phase * 0.9) * Math.PI);
                    double v2 = Math.Sin((x * 5.2 - phase * 1.3) * Math.PI);
                    double v3 = Math.Sin(((x * 2.1 + Math.Sin(phase * 0.7)) * 2.0) * Math.PI);
                    double u = ((v1 + v2 + v3) / 6.0) + 0.5;
                    leds[i] = SamplePalette(palette, Math.Clamp(u, 0.0, 1.0));
                }
                break;

            case BuiltInEffectKind.MeteorShower:
                {
                    const int meteorCount = 3;
                    double meteorTail = Math.Clamp(0.22 / scale, 0.06, 0.42);
                    for (int i = 0; i < n; i++)
                    {
                        double pos = (double)i / n;
                        double bestGlow = 0.0;
                        double bestColorT = 0.0;
                        for (int m = 0; m < meteorCount; m++)
                        {
                            double mSpeed = 0.48 + m * 0.17;
                            double mHead = ((phase * mSpeed + m * 0.37) % 1.0 + 1.0) % 1.0;
                            double d = dir >= 0 ? mHead - pos : pos - mHead;
                            if (d < 0) d += 1.0;
                            if (d < meteorTail)
                            {
                                double t = 1.0 - (d / meteorTail);
                                double g = t * t * t;
                                if (g > bestGlow)
                                {
                                    bestGlow = g;
                                    bestColorT = (m / (double)meteorCount + (1.0 - t) * 0.35) % 1.0;
                                }
                            }
                        }
                        if (bestGlow > 0.01)
                            leds[i] = RgbColor.Lerp(SamplePalette(palette, bestColorT), RgbColor.White, bestGlow * 0.45).Scale(bestGlow);
                        else
                            leds[i] = SamplePalette(palette, 0.0).Scale(0.03);
                    }
                }
                break;

            case BuiltInEffectKind.Candlelight:
                for (int i = 0; i < n; i++)
                {
                    double x = (double)i / n * scale;
                    double slow = 0.5 + 0.5 * Math.Sin((phase * 1.1 + x * 1.4) * Math.PI);
                    double med = 0.5 + 0.5 * Math.Sin((phase * 3.9 - x * 4.3 + 0.7) * Math.PI);
                    double fast = 0.5 + 0.5 * Math.Sin((phase * 8.7 + x * 11.0 + 2.1) * Math.PI);
                    double flame = Math.Clamp(0.42 + slow * 0.28 + med * 0.18 + fast * 0.12, 0.25, 1.0);
                    leds[i] = RgbColor.Lerp(new RgbColor(210, 68, 8), new RgbColor(255, 198, 92), flame).Scale(flame);
                }
                break;
        }
    }

    public static void RenderGradient(GradientModeSettings settings, Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0) return;

        Span<RgbColor> paletteBuf = settings.PaletteHex.Count <= 32
            ? stackalloc RgbColor[Math.Max(1, settings.PaletteHex.Count)]
            : new RgbColor[settings.PaletteHex.Count];
        ReadOnlySpan<RgbColor> palette = ParsePalette(settings.PaletteHex, paletteBuf);

        double offset = ((settings.Offset % 1.0) + 1.0) % 1.0;
        for (int i = 0; i < n; i++)
        {
            double raw = n == 1 ? 0.0 : (double)i / (n - 1);
            if (settings.Reverse) raw = 1.0 - raw;
            double shifted = raw + offset;
            if (settings.SmoothWrap || palette.Length == 1)
            {
                double u = shifted % 1.0;
                leds[i] = SamplePalette(palette, u);
            }
            else
            {
                double u = shifted > 1.0 ? shifted - Math.Floor(shifted) : shifted;
                double scaled = Math.Clamp(u, 0.0, 1.0) * (palette.Length - 1);
                int i0 = Math.Min((int)Math.Floor(scaled), palette.Length - 1);
                int i1 = Math.Min(i0 + 1, palette.Length - 1);
                leds[i] = RgbColor.Lerp(palette[i0], palette[i1], scaled - Math.Floor(scaled));
            }
        }
    }

    public static void RenderDualZone(DualZoneModeSettings settings, DeviceCalibration cal, Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0) return;

        if (!RgbColor.TryParseHex(settings.PrimaryHex, out var colA)) colA = new RgbColor(6, 182, 212);
        if (!RgbColor.TryParseHex(settings.SecondaryHex, out var colB)) colB = new RgbColor(236, 72, 153);

        if (n == 1)
        {
            leds[0] = RgbColor.Lerp(colA, colB, Math.Clamp(settings.SplitPosition, 0.0, 1.0));
            return;
        }

        double split = Math.Clamp(settings.SplitPosition, 0.1, 0.9);
        double feather = Math.Clamp(settings.Feather, 0.0, 0.5);

        if (settings.TopVsSidesLayout)
        {
            var pts = DeviceCalibration.GetCachedStripPositions(n, cal.Sides, 16f / 9f);
            for (int i = 0; i < n; i++)
            {
                double y = pts[i].Y; // 0 = top, 1 = bottom
                double t = feather <= 0.005
                    ? (y <= split ? 0.0 : 1.0)
                    : Math.Clamp((y - (split - feather)) / (2.0 * feather), 0.0, 1.0);
                leds[i] = RgbColor.Lerp(colA, colB, t);
            }
            return;
        }

        for (int i = 0; i < n; i++)
        {
            double u = (double)i / (n - 1);
            double t = feather <= 0.005
                ? (u <= split ? 0.0 : 1.0)
                : Math.Clamp((u - (split - feather)) / (2.0 * feather), 0.0, 1.0);
            leds[i] = RgbColor.Lerp(colA, colB, t);
        }
    }

    public static void RenderReadingLight(ReadingLightModeSettings settings, DeviceCalibration cal, Span<RgbColor> leds)
    {
        int n = leds.Length;
        if (n == 0) return;

        var baseWhite = RgbColor.FromKelvin(Math.Clamp(settings.Kelvin, 2700, 6500));
        var warmEdge = RgbColor.FromKelvin(Math.Clamp(settings.Kelvin - 500, 2200, 6000));
        double boost = Math.Clamp(settings.CenterFocusBoost, 0.0, 0.4);

        if (n == 1)
        {
            leds[0] = baseWhite;
            return;
        }

        var pts = DeviceCalibration.GetCachedStripPositions(n, cal.Sides, 16f / 9f);
        for (int i = 0; i < n; i++)
        {
            double distFromTopCenter = Math.Sqrt(Math.Pow(pts[i].X - 0.5, 2) + Math.Pow(pts[i].Y, 2));
            double edgeT = Math.Clamp(distFromTopCenter / 1.15, 0.0, 1.0);
            var c = settings.WarmEdgeSoftening ? RgbColor.Lerp(baseWhite, warmEdge, edgeT * 0.45) : baseWhite;
            double intensity = Math.Clamp(1.0 - edgeT * boost, 0.55, 1.0);
            leds[i] = c.Scale(intensity);
        }
    }

    public static void RenderNightlight(
        NightlightModeSettings settings,
        double timeSeconds,
        double modeElapsedSeconds,
        Span<RgbColor> leds,
        out int effectiveBrightness,
        out bool sleepFadeComplete)
    {
        sleepFadeComplete = false;
        if (!RgbColor.TryParseHex(settings.HexColor, out var baseCol))
            baseCol = new RgbColor(255, 107, 26);

        double pulse = settings.GentlePulse ? (0.78 + 0.22 * (0.5 - 0.5 * Math.Cos(timeSeconds * 0.65))) : 1.0;
        double fadeFactor = 1.0;
        if (settings.SleepFadeMinutes > 0)
        {
            double totalSec = settings.SleepFadeMinutes * 60.0;
            fadeFactor = Math.Clamp(1.0 - (modeElapsedSeconds / totalSec), 0.0, 1.0);
            if (fadeFactor <= 0.001) sleepFadeComplete = true;
        }

        int targetBright = Math.Clamp(settings.BrightnessPercent, 1, 35);
        effectiveBrightness = (int)Math.Round(targetBright * fadeFactor);
        leds.Fill(baseCol.Scale(pulse));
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
