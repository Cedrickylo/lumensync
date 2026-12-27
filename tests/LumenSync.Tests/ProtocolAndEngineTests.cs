using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Core.Protocols;
using Xunit;

namespace LumenSync.Tests;

public sealed class ProtocolAndEngineTests
{
    [Fact]
    public void Robobloq_InitPackets_MatchDynamicLightObservedBytes()
    {
        Assert.Equal(new byte[] { 0x52, 0x42, 0x06, 0x02, 0x82, 0x1E }, RobobloqProtocol.BuildInquiry(2));
        Assert.Equal(new byte[] { 0x52, 0x42, 0x07, 0x03, 0x93, 0x00, 0x31 }, RobobloqProtocol.BuildInit(3));
    }

    [Fact]
    public void Robobloq_Solid_ClearsUnusedTailLeds()
    {
        byte[] p = RobobloqProtocol.BuildSolid(1, new RgbColor(255, 0, 128), 65);
        Assert.Equal(new byte[] { 1, 255, 0, 128, 65, 66, 0, 0, 0, 254 }, p[5..15]);
        Assert.Equal(RobobloqProtocol.ComputeChecksum(p.AsSpan(0, 15)), p[15]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65)]
    [InlineData(127)]
    public void Robobloq_FullFrame_RoundTrips65ByteHidReports(int count)
    {
        var colors = Enumerable.Range(0, count).Select(i => new RgbColor((byte)i, (byte)(255 - i), 128)).ToArray();
        byte[] packet = RobobloqProtocol.BuildFrame(7, colors);

        Assert.Equal(count * 5 + 7, packet.Length);
        Assert.Equal(0x53, packet[0]);
        Assert.Equal(0x43, packet[1]);
        Assert.Equal(count, packet[^2]);
        Assert.Equal(RobobloqProtocol.ComputeChecksum(packet.AsSpan(0, packet.Length - 1)), packet[^1]);

        var reports = RobobloqProtocol.SplitIntoHidReports(packet);
        Assert.All(reports, r =>
        {
            Assert.Equal(65, r.Length);
            Assert.Equal(0x00, r[0]);
        });

        var rejoined = reports.SelectMany(r => r.Skip(1)).ToArray();
        Assert.Equal(packet, rejoined[..packet.Length]);
        Assert.All(rejoined[packet.Length..], b => Assert.Equal(0, b));
    }

    [Fact]
    public void ElkBledom_PowerColorBrightnessEffects_ProduceValid9ByteFrames()
    {
        byte[] on = ElkBledomProtocol.BuildPower(true);
        Assert.Equal(9, on.Length);
        Assert.Equal(0x7E, on[0]);
        Assert.Equal(0xEF, on[^1]);

        byte[] off = ElkBledomProtocol.BuildPower(false);
        Assert.Equal(new byte[] { 0x7E, 0x04, 0x04, 0x00, 0x00, 0x00, 0xFF, 0x00, 0xEF }, off);

        byte[][] autoPowerOn = ElkBledomProtocol.BuildPowerPackets(true, ElkProtocolVariant.Auto);
        Assert.Equal(2, autoPowerOn.Length);
        Assert.Equal(0x04, autoPowerOn[0][1]);
        Assert.Equal(0x07, autoPowerOn[1][1]);

        byte[] grbColor = ElkBledomProtocol.BuildColor(new RgbColor(10, 20, 30), ChannelOrder.Grb, ElkProtocolVariant.Standard7E07);
        Assert.Equal(new byte[] { 0x7E, 0x07, 0x05, 0x03, 20, 10, 30, 0x10, 0xEF }, grbColor);

        byte[] bright = ElkBledomProtocol.BuildBrightness(50);
        Assert.Equal(new byte[] { 0x7E, 0x00, 0x01, 0x32, 0x00, 0x00, 0x00, 0x00, 0xEF }, bright);

        byte[] fx = ElkBledomProtocol.BuildHardwareEffect(0x8A);
        Assert.Equal(new byte[] { 0x7E, 0x00, 0x03, 0x8A, 0x03, 0x00, 0x00, 0x00, 0xEF }, fx);
    }

    [Fact]
    public void ColorCorrectionMatrix_And_ComfortLimiter_EnforceBounds()
    {
        var leds = new[] { new RgbColor(255, 255, 255) };
        var prev = new[] { new RgbColor(0, 0, 0) };
        var comfort = new ComfortSettings { MaxBrightnessCeiling = 50, FlashSofteningEnabled = true, MaxChangePerSecond = 200 };
        var cal = new DeviceCalibration
        {
            ChannelOrder = ChannelOrder.Rgb,
            ColorMatrix = new ColorCorrectionMatrix { GainR = 1.0, GainG = 0.5, GainB = 0.25 }
        };

        EffectRenderer.ApplyPostProcessing(leds, prev, 100, comfort, cal, 0.1, applyChannelRemap: true);
        // Flash softening limits delta to 20 per step (200 * 0.1s), then color gains apply
        Assert.InRange(leds[0].R, 18, 22);
        Assert.InRange(leds[0].G, 9, 11);
        Assert.InRange(leds[0].B, 4, 6);
    }

    [Fact]
    public void AudioFftAnalyzer_DetectsSignalEnergy()
    {
        var analyzer = new AudioFftAnalyzer();
        var samples = new float[AudioFftAnalyzer.FftSize];
        for (int i = 0; i < samples.Length; i++)
        {
            // 100 Hz bass sine wave at 48 kHz
            samples[i] = (float)(0.6 * Math.Sin(2.0 * Math.PI * 100.0 * i / 48000.0));
        }

        var frame = analyzer.Analyze(samples, 48000, new MusicModeSettings { Gain = 1.5, NoiseGate = 0.01 });
        Assert.True(frame.BassEnergy > 0.2);
        Assert.True(frame.RmsLevel > 0.1);
    }

    [Fact]
    public void RgbSequence_RemapsAcrossStripLengths()
    {
        var seq = new RgbSequenceRecording
        {
            LedCount = 2,
            DurationSeconds = 1.0,
            Frames = new()
            {
                new RgbSequenceFrame { TimeSeconds = 0.0, PackedRgb = new byte[] { 255, 0, 0, 0, 0, 255 } }
            }
        };

        Span<RgbColor> dst = stackalloc RgbColor[4];
        seq.SampleAt(0.0, dst, remapToDestination: true);
        Assert.Equal(new RgbColor(255, 0, 0), dst[0]);
        Assert.Equal(new RgbColor(255, 0, 0), dst[1]);
        Assert.Equal(new RgbColor(0, 0, 255), dst[2]);
        Assert.Equal(new RgbColor(0, 0, 255), dst[3]);
    }

    [Fact]
    public void IconGenerator_ProducesValidMultiFrameIcoAndAllTrayStates()
    {
        byte[] appIco = LumenSync.Core.Icons.LumenSyncIconGenerator.BuildAppIconBytes();
        Assert.True(appIco.Length > 2000);
        Assert.Equal(0, appIco[0]);
        Assert.Equal(0, appIco[1]);
        Assert.Equal(1, appIco[2]); // ICO type
        Assert.Equal(7, appIco[4]); // 7 sizes (16..256)

        foreach (var state in Enum.GetValues<LumenSync.Core.Icons.TrayVisualState>())
        {
            byte[] trayDark = LumenSync.Core.Icons.LumenSyncIconGenerator.BuildTrayIconBytes(state, darkTaskbar: true);
            byte[] trayLight = LumenSync.Core.Icons.LumenSyncIconGenerator.BuildTrayIconBytes(state, darkTaskbar: false);
            Assert.Equal(4, trayDark[4]);
            Assert.Equal(4, trayLight[4]);
        }
    }

    [Theory]
    [InlineData(StripSidesCoverage.OneSideTop, 30)]
    [InlineData(StripSidesCoverage.TwoSidesLeftRight, 40)]
    [InlineData(StripSidesCoverage.ThreeSidesArch, 65)]
    [InlineData(StripSidesCoverage.FourSidesFull, 96)]
    public void StripPositions_CoversExpectedEdgesForAllSideModes(StripSidesCoverage sides, int count)
    {
        var pts = DeviceCalibration.ComputeStripPositions(count, sides, 16f / 9f);
        Assert.Equal(count, pts.Length);
        Assert.All(pts, p =>
        {
            Assert.InRange(p.X, 0f, 1f);
            Assert.InRange(p.Y, 0f, 1f);
        });
        if (sides == StripSidesCoverage.OneSideTop)
            Assert.All(pts, p => Assert.Equal(0f, p.Y));
        if (sides == StripSidesCoverage.ThreeSidesArch)
            Assert.DoesNotContain(pts, p => p.Y > 0.99f && p.X > 0.05f && p.X < 0.95f);
        if (sides == StripSidesCoverage.FourSidesFull)
            Assert.Contains(pts, p => p.Y > 0.99f);
    }

    [Fact]
    public void V2Modes_Circadian_PcLoad_And_ComplementaryMood_ProduceValidRgb()
    {
        Span<RgbColor> leds = stackalloc RgbColor[10];
        var circ = new CircadianModeSettings { DayKelvin = 5600, NightKelvin = 2700, DayBrightness = 85, NightBrightness = 40 };
        EffectRenderer.RenderCircadian(circ, new DateTime(2026, 12, 26, 12, 0, 0), leds, out int dayB);
        var dayCol = leds[0];
        EffectRenderer.RenderCircadian(circ, new DateTime(2026, 12, 26, 23, 0, 0), leds, out int nightB);
        var nightCol = leds[0];
        Assert.True(dayB > nightB);
        Assert.True(dayCol.B > nightCol.B); // Daylight is cooler (more blue) than 2700K night

        EffectRenderer.RenderPcLoad(new PcLoadModeSettings { ShowAsBarMeter = true }, 85, 70, leds);
        Assert.True(leds[0].R + leds[0].G + leds[0].B > 0);

        var comp = EffectRenderer.ComputeComplementaryAmbientTint(new RgbColor(255, 60, 40));
        Assert.True(comp.B > comp.R); // Warm red/orange produces a cool teal/blue complementary ambient tint
    }

    [Fact]
    public void Robobloq_InquiryParser_IgnoresBrightnessEchoAndParses0x82Reply()
    {
        // Brightness (0x87) echo carrying 100 must NOT be misparsed as 100 LEDs
        byte[] brightEcho = new byte[65];
        brightEcho[1] = 0x52; brightEcho[2] = 0x42; brightEcho[3] = 7; brightEcho[4] = 5; brightEcho[5] = 0x87; brightEcho[6] = 100;
        Assert.False(RobobloqProtocol.TryParseInquiryResponse(brightEcho, out _, out _));

        // Valid 0x82 inquiry response: index 8 = 27 inches, index 11 = 65 LEDs
        byte[] inquiryReply = new byte[65];
        inquiryReply[1] = 0x52; inquiryReply[2] = 0x42; inquiryReply[3] = 14; inquiryReply[4] = 2; inquiryReply[5] = 0x82;
        inquiryReply[1 + 8] = 27;
        inquiryReply[1 + 11] = 65;
        Assert.True(RobobloqProtocol.TryParseInquiryResponse(inquiryReply, out int leds, out double inches));
        Assert.Equal(65, leds);
        Assert.Equal(27.0, inches);
    }

    [Fact]
    public void FavoriteScenes_EnforcedToMaxSix_AndSmoothTransitionsEnabledByDefault()
    {
        var settings = new AppSettings();
        for (int i = 0; i < 10; i++)
        {
            settings.Scenes.Add(new ScenePreset
            {
                Name = $"Scene {i}",
                IsFavorite = true,
                SortOrder = i
            });
        }

        SettingsStore.EnforceMaxFavorites(settings);
        Assert.Equal(ScenePreset.MaxFavoriteScenes, settings.Scenes.Count(s => s.IsFavorite));
        Assert.Equal(6, ScenePreset.MaxFavoriteScenes);
        Assert.True(settings.Comfort.SmoothColorTransitions);
        Assert.InRange(settings.Comfort.ColorTransitionMs, 120, 1200);
    }

    [Fact]
    public void DeviceColorSmoother_EliminatesFirstFrameJumpAndConvergesWithoutOvershoot()
    {
        var smoother = new DeviceColorSmoother();
        smoother.ResetTo(RgbColor.Black, 1);

        var target = new[] { new RgbColor(255, 120, 40) };
        var output = new RgbColor[1];
        double smoothTime = DeviceColorSmoother.SliderToSmoothTimeSeconds(0.45); // ~0.40s

        // Frame 1 at 60 FPS (~16.7ms): must NOT snap/jump (should move < 5% on frame 1!)
        smoother.Step(target, output, smoothTime, 1.0 / 60.0);
        Assert.InRange(output[0].R, (byte)1, (byte)12);

        // Over 120 frames (~2.0s), must glide monotonically to exact target with zero overshoot
        byte prevR = output[0].R;
        bool settled = false;
        for (int f = 0; f < 120; f++)
        {
            settled = smoother.Step(target, output, smoothTime, 1.0 / 60.0);
            Assert.True(output[0].R >= prevR, "Must glide monotonically without bouncing");
            Assert.True(output[0].R <= target[0].R, "Must not overshoot target");
            prevR = output[0].R;
        }
        Assert.True(settled);
        Assert.Equal(target[0], output[0]);
    }

    [Fact]
    public void SourceGeneratedJsonContext_RoundTripsSettingsCloningAndDiagnostics()
    {
        var settings = new AppSettings();
        SettingsStore.EnsureDefaults(settings);

        string json = System.Text.Json.JsonSerializer.Serialize(settings, LumenSyncJsonContext.Default.AppSettings);
        var roundTripped = System.Text.Json.JsonSerializer.Deserialize(json, LumenSyncJsonContext.Default.AppSettings);
        Assert.NotNull(roundTripped);
        Assert.Equal(settings.Scenes.Count, roundTripped!.Scenes.Count);
        Assert.Equal(settings.Palettes.Count, roundTripped.Palettes.Count);

        var originalTuning = new ModeTuningSet { Color = new ColorModeSettings { HexColor = "#12AB34", Kelvin = 3400 } };
        var clonedTuning = SettingsStore.CloneTuning(originalTuning);
        clonedTuning.Color.HexColor = "#FFFFFF";
        Assert.Equal("#12AB34", originalTuning.Color.HexColor);

        string diagJson = SettingsStore.BuildPrivacyScrubbedDiagnostics(settings, Array.Empty<LightDeviceSnapshot>(), ecoQosActive: true);
        Assert.Contains("\"ecoQosActive\": true", diagJson);
        Assert.Contains("\"runtime\":", diagJson);
    }

    [Fact]
    public void ZeroAllocProtocolEncoders_MatchAllocatingEncodersByteForByte()
    {
        var colors = Enumerable.Range(0, 65).Select(i => new RgbColor((byte)(i * 3), (byte)(255 - i * 2), (byte)(i + 10))).ToArray();
        byte[] expected = RobobloqProtocol.BuildFrame(9, colors);
        Span<byte> actual = stackalloc byte[RobobloqProtocol.MaxFramePacketLength];
        int written = RobobloqProtocol.WriteFrame(9, colors, actual);
        Assert.Equal(expected.Length, written);
        Assert.True(expected.AsSpan().SequenceEqual(actual[..written]));

        byte[] expectedBle = ElkBledomProtocol.BuildColor(new RgbColor(12, 34, 56), ChannelOrder.Brg, ElkProtocolVariant.Standard7E07);
        Span<byte> actualBle = stackalloc byte[ElkBledomProtocol.FrameLength];
        ElkBledomProtocol.WriteColor(actualBle, new RgbColor(12, 34, 56), ChannelOrder.Brg, ElkProtocolVariant.Standard7E07);
        Assert.True(expectedBle.AsSpan().SequenceEqual(actualBle));
    }

    [Fact]
    public void ColorMatrix_IdentityAndGammaLut_MatchExpectedValues()
    {
        var identity = ColorCorrectionMatrix.Identity();
        var sample = new RgbColor(123, 45, 200);
        Assert.Equal(sample, identity.Apply(sample));

        var gammaMatrix = new ColorCorrectionMatrix { Gamma = 2.2 };
        var result = gammaMatrix.Apply(new RgbColor(128, 255, 0));
        byte expectedMid = (byte)Math.Round(Math.Pow(128.0 / 255.0, 2.2) * 255.0);
        Assert.Equal(expectedMid, result.R);
        Assert.Equal((byte)255, result.G);
        Assert.Equal((byte)0, result.B);
    }

    [Fact]
    public void CachedStripPositions_MatchComputedPositions()
    {
        foreach (var sides in Enum.GetValues<StripSidesCoverage>())
        {
            var computed = DeviceCalibration.ComputeStripPositions(65, sides, 16f / 9f);
            var cached = DeviceCalibration.GetCachedStripPositions(65, sides, 16f / 9f);
            Assert.Equal(computed.Length, cached.Length);
            for (int i = 0; i < computed.Length; i++)
            {
                Assert.Equal(computed[i], cached[i]);
            }
        }
    }

    [Fact]
    public void SimdAudioFftAnalyzer_SeparatesLowMidAndHighFrequenciesAccurately()
    {
        var analyzer = new AudioFftAnalyzer();
        var settings = new MusicModeSettings { Gain = 2.0, NoiseGate = 0.0, Release = 0.1 };
        float[] samples = new float[AudioFftAnalyzer.FftSize];
        const int sr = 48000;

        // 100 Hz bass tone
        for (int i = 0; i < samples.Length; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * 100f * i / sr);
        var lowFrame = analyzer.Analyze(samples, sr, settings);
        Assert.True(lowFrame.BassEnergy > lowFrame.MidEnergy && lowFrame.BassEnergy > lowFrame.HighEnergy);

        // 1 kHz mid tone (fresh analyzer to avoid release decay)
        var midAnalyzer = new AudioFftAnalyzer();
        for (int i = 0; i < samples.Length; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * 1000f * i / sr);
        var midFrame = midAnalyzer.Analyze(samples, sr, settings);
        Assert.True(midFrame.MidEnergy > midFrame.BassEnergy && midFrame.MidEnergy > midFrame.HighEnergy);

        // 5 kHz high tone
        var highAnalyzer = new AudioFftAnalyzer();
        for (int i = 0; i < samples.Length; i++)
            samples[i] = MathF.Sin(2f * MathF.PI * 5000f * i / sr);
        var highFrame = highAnalyzer.Analyze(samples, sr, settings);
        Assert.True(highFrame.HighEnergy > highFrame.BassEnergy && highFrame.HighEnergy > highFrame.MidEnergy);
    }

    [Fact]
    public void SyncDelayBuffer_DelaysAndInterpolatesFramesByConfiguredOffset()
    {
        var buffer = new SyncDelayBuffer();
        var frameA = new[] { new RgbColor(0, 0, 0) };
        var frameB = new[] { new RgbColor(100, 200, 50) };
        var frameC = new[] { new RgbColor(200, 100, 100) };
        var output = new RgbColor[1];

        // 0ms delay passes through immediately
        buffer.PushAndSample(1.0, frameB, 0.0, output);
        Assert.Equal(frameB[0], output[0]);

        // 100ms delay interpolates between frames at t=1.0 (A) and t=1.1 (B) when sampling at t=1.15 -> target=1.05
        buffer.PushAndSample(1.00, frameA, 0.10, output);
        buffer.PushAndSample(1.10, frameB, 0.10, output);
        buffer.PushAndSample(1.15, frameC, 0.10, output);
        Assert.InRange(output[0].R, (byte)45, (byte)55);
        Assert.InRange(output[0].G, (byte)95, (byte)105);
        Assert.InRange(output[0].B, (byte)20, (byte)30);
    }

    [Fact]
    public void NewBuiltInEffects_And_NewLightModes_RenderValidRgb()
    {
        Span<RgbColor> leds = stackalloc RgbColor[24];
        foreach (var kind in Enum.GetValues<BuiltInEffectKind>())
        {
            leds.Clear();
            EffectRenderer.RenderBuiltInEffect(new EffectModeSettings { Effect = kind, Speed = 0.8 }, 1.25, leds);
            int total = 0;
            for (int i = 0; i < leds.Length; i++) total += leds[i].R + leds[i].G + leds[i].B;
            Assert.True(total > 0, $"Effect {kind} should produce lit LEDs");
        }

        // Gradient
        EffectRenderer.RenderGradient(new GradientModeSettings { PaletteHex = new() { "#FF0000", "#0000FF" } }, leds);
        Assert.True(leds[0].R > leds[^1].R);
        Assert.True(leds[^1].B > leds[0].B);

        // DualZone
        var cal = new DeviceCalibration { LedCount = 24, Sides = StripSidesCoverage.ThreeSidesArch };
        EffectRenderer.RenderDualZone(new DualZoneModeSettings { PrimaryHex = "#00FF00", SecondaryHex = "#0000FF", Feather = 0.0 }, cal, leds);
        Assert.Equal(new RgbColor(0, 255, 0), leds[0]);
        Assert.Equal(new RgbColor(0, 0, 255), leds[^1]);

        // ReadingLight
        EffectRenderer.RenderReadingLight(new ReadingLightModeSettings { Kelvin = 5000, CenterFocusBoost = 0.2 }, cal, leds);
        Assert.True(leds[12].R + leds[12].G + leds[12].B > 0);

        // Nightlight & sleep fade
        EffectRenderer.RenderNightlight(new NightlightModeSettings { HexColor = "#FF6B1A", BrightnessPercent = 20, SleepFadeMinutes = 10 }, 1.0, 300.0, leds, out int halfBright, out bool doneMid);
        Assert.False(doneMid);
        Assert.InRange(halfBright, 9, 11);

        EffectRenderer.RenderNightlight(new NightlightModeSettings { HexColor = "#FF6B1A", BrightnessPercent = 20, SleepFadeMinutes = 10 }, 1.0, 600.0, leds, out int endBright, out bool doneEnd);
        Assert.True(doneEnd);
        Assert.Equal(0, endBright);
    }

    [Fact]
    public void MusicMode_SupportsCustomColors_Palette_And_ReactiveEffect()
    {
        var bands = Enumerable.Repeat(0.75, AudioFftAnalyzer.BandCount).ToArray();
        var frame = new AudioAnalysisFrame(0.8, 0.85, 0.6, 0.7, 0.9, true, bands);
        Span<RgbColor> leds = stackalloc RgbColor[16];

        foreach (var src in Enum.GetValues<MusicColorSource>())
        {
            foreach (var style in Enum.GetValues<MusicVisualStyle>())
            {
                leds.Clear();
                var settings = new MusicModeSettings
                {
                    ColorSource = src,
                    Style = style,
                    PrimaryHex = "#FF00AA",
                    SecondaryHex = "#00FFCC",
                    BeatAccentHex = "#FFFFFF",
                    ReactiveEffect = BuiltInEffectKind.RainbowWave,
                    PaletteHex = new() { "#22C55E", "#3B82F6", "#EC4899" }
                };
                AudioFftAnalyzer.RenderMusic(frame, settings, 2.0, leds);
                int sum = 0;
                for (int i = 0; i < leds.Length; i++) sum += leds[i].R + leds[i].G + leds[i].B;
                Assert.True(sum > 0, $"Music render failed for {src}/{style}");
            }
        }
    }

    [Fact]
    public void NewSettingsFields_RoundTripThroughSourceGeneratedJson()
    {
        var settings = new AppSettings { EnableMicaBackdrop = false };
        settings.Devices.Add(new LightDeviceConfig
        {
            Id = "usb-1",
            Name = "Monitor Strip",
            SyncGroupId = "grp-1",
            GroupSyncOffsetMs = -85,
            Mode = LightingMode.DualZone,
            Tuning = new ModeTuningSet
            {
                Music = new MusicModeSettings
                {
                    ColorSource = MusicColorSource.BuiltInEffect,
                    ReactiveEffect = BuiltInEffectKind.CyberPulse,
                    PrimaryHex = "#112233",
                    SecondaryHex = "#445566"
                },
                Gradient = new GradientModeSettings { Offset = 0.4, Reverse = true },
                DualZone = new DualZoneModeSettings { PrimaryHex = "#06B6D4", SecondaryHex = "#EC4899", SplitPosition = 0.6 },
                ReadingLight = new ReadingLightModeSettings { Kelvin = 5600 },
                Nightlight = new NightlightModeSettings { BrightnessPercent = 12, SleepFadeMinutes = 30 }
            }
        });

        string json = System.Text.Json.JsonSerializer.Serialize(settings, LumenSyncJsonContext.Default.AppSettings);
        var loaded = System.Text.Json.JsonSerializer.Deserialize(json, LumenSyncJsonContext.Default.AppSettings);
        Assert.NotNull(loaded);
        Assert.False(loaded!.EnableMicaBackdrop);
        var dev = Assert.Single(loaded.Devices);
        Assert.Equal(-85, dev.GroupSyncOffsetMs);
        Assert.Equal(LightingMode.DualZone, dev.Mode);
        Assert.Equal(MusicColorSource.BuiltInEffect, dev.Tuning.Music.ColorSource);
        Assert.Equal(BuiltInEffectKind.CyberPulse, dev.Tuning.Music.ReactiveEffect);
        Assert.Equal(30, dev.Tuning.Nightlight.SleepFadeMinutes);
        Assert.Equal(5600, dev.Tuning.ReadingLight.Kelvin);
    }

    [Fact]
    public void AudioFftAnalyzer_DecaysToSettledSilentAndWakesOnSignal()
    {
        var analyzer = new AudioFftAnalyzer();
        Assert.True(analyzer.IsSettledSilent);

        var settings = new MusicModeSettings { Gain = 1.6, NoiseGate = 0.02, Release = 0.5 };
        var samples = new float[AudioFftAnalyzer.FftSize];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(0.5 * Math.Sin(2.0 * Math.PI * 120.0 * i / 48000.0));
        }

        // Active signal wakes analyzer out of settled-silent state
        var active = analyzer.Analyze(samples, 48000, settings);
        Assert.False(analyzer.IsSettledSilent);
        Assert.True(active.RmsLevel > 0.1);

        // Silence decay steps converge cleanly to IsSettledSilent == true with zeroed output
        AudioAnalysisFrame silent = default;
        for (int i = 0; i < 40; i++)
        {
            silent = analyzer.AnalyzeSilent(settings);
        }
        Assert.True(analyzer.IsSettledSilent);
        Assert.Equal(0.0, silent.RmsLevel);
        Assert.Equal(0.0, silent.BeatIntensity);
        Assert.All(silent.SpectrumBands, b => Assert.Equal(0.0, b));

        // Zeroed float buffer also follows the fast silent path without waking
        Array.Clear(samples);
        var zeroFrame = analyzer.Analyze(samples, 48000, settings);
        Assert.True(analyzer.IsSettledSilent);
        Assert.Equal(0.0, zeroFrame.RmsLevel);

        // Time-animated-in-silence classification
        Assert.False(AudioFftAnalyzer.IsTimeAnimatedWhenSilent(new MusicModeSettings { Style = MusicVisualStyle.Spectrum, ColorSource = MusicColorSource.CustomColors }));
        Assert.True(AudioFftAnalyzer.IsTimeAnimatedWhenSilent(new MusicModeSettings { Style = MusicVisualStyle.Wave, ColorSource = MusicColorSource.CustomColors }));
        Assert.True(AudioFftAnalyzer.IsTimeAnimatedWhenSilent(new MusicModeSettings { Style = MusicVisualStyle.Spectrum, ColorSource = MusicColorSource.BuiltInEffect }));
    }

    [Fact]
    public void SchedulePlanner_ComputesExactNextWeekdayOccurrenceWithoutPolling()
    {
        // 2026-12-28 is a Monday
        var mondayMorning = new DateTime(2026, 12, 28, 9, 30, 0);
        var rules = new List<ScheduleRule>
        {
            new() { Enabled = true, Days = WeekdayMask.Weekdays, Hour = 20, Minute = 0, SceneId = "evening" },
            new() { Enabled = true, Days = WeekdayMask.Weekend, Hour = 10, Minute = 15, SceneId = "weekend" },
            new() { Enabled = false, Days = WeekdayMask.Everyday, Hour = 9, Minute = 31, SceneId = "disabled" }
        };

        var next = SchedulePlanner.GetNextScheduleTrigger(rules, mondayMorning);
        Assert.Equal(new DateTime(2026, 12, 28, 20, 0, 0), next);

        // After Friday 20:00 has passed, next trigger should jump straight to Saturday 10:15
        var fridayLate = new DateTime(2027, 1, 1, 21, 0, 0); // Friday
        var nextAfterFri = SchedulePlanner.GetNextScheduleTrigger(rules, fridayLate);
        Assert.Equal(new DateTime(2027, 1, 2, 10, 15, 0), nextAfterFri);

        // Same-minute dedup prevents double-firing in the same minute and schedules next occurrence
        var atTrigger = new DateTime(2026, 12, 28, 20, 0, 10);
        var afterAlreadyFired = SchedulePlanner.GetNextScheduleTrigger(rules, atTrigger, lastTriggeredMinute: new DateTime(2026, 12, 28, 20, 0, 1));
        Assert.Equal(new DateTime(2026, 12, 29, 20, 0, 0), afterAlreadyFired);

        // Due rules match exact weekday + hour + minute
        var due = SchedulePlanner.GetDueRules(rules, new DateTime(2026, 12, 28, 20, 0, 5));
        Assert.Single(due);
        Assert.Equal("evening", due[0].SceneId);

        // Disabled or WeekdayMask.None returns null
        Assert.Null(SchedulePlanner.GetNextScheduleTrigger(new[] { new ScheduleRule { Enabled = true, Days = WeekdayMask.None } }, mondayMorning));
    }

    [Fact]
    public void SchedulePlanner_ComputesNextQuietHoursBoundaryAndCombinedWake()
    {
        var quiet = new QuietHoursConfig { Enabled = true, StartHour = 23, StartMinute = 0, EndHour = 7, EndMinute = 30 };

        // At 21:00 -> next transition is 23:00 today
        Assert.Equal(
            new DateTime(2026, 12, 28, 23, 0, 0),
            SchedulePlanner.GetNextQuietHoursTransition(quiet, new DateTime(2026, 12, 28, 21, 0, 0)));

        // At 23:15 -> next transition is 07:30 next morning
        Assert.Equal(
            new DateTime(2026, 12, 29, 7, 30, 0),
            SchedulePlanner.GetNextQuietHoursTransition(quiet, new DateTime(2026, 12, 28, 23, 15, 0)));

        // Combined wake picks earliest between schedule (22:00) and quiet hours (23:00)
        var rules = new List<ScheduleRule>
        {
            new() { Enabled = true, Days = WeekdayMask.Everyday, Hour = 22, Minute = 0, SceneId = "night" }
        };
        Assert.Equal(
            new DateTime(2026, 12, 28, 22, 0, 0),
            SchedulePlanner.GetNextWakeTime(rules, quiet, new DateTime(2026, 12, 28, 21, 0, 0)));
    }

    [Fact]
    public void RgbColor_ScaleSaturation_MatchesHsvRoundTripWithinOneLsb()
    {
        double[] factors = { 0.0, 0.5, 1.0, 1.25, 1.75, 3.0 };
        for (int r = 0; r <= 255; r += 51)
        for (int g = 0; g <= 255; g += 51)
        for (int b = 0; b <= 255; b += 51)
        {
            var c = new RgbColor((byte)r, (byte)g, (byte)b);
            var (h, s, v) = c.ToHsv();
            foreach (double k in factors)
            {
                var expected = RgbColor.FromHsv(h, Math.Clamp(s * k, 0.0, 1.0), v);
                var actual = c.ScaleSaturation(k);
                Assert.True(
                    expected.MaxChannelDelta(actual) <= 1,
                    $"Mismatch for {c} at k={k}: expected {expected}, actual {actual}");
            }
        }
    }
}
