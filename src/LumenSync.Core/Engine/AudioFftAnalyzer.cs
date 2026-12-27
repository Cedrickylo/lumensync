using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

public readonly record struct AudioAnalysisFrame(
    double RmsLevel,
    double BassEnergy,
    double MidEnergy,
    double HighEnergy,
    double BeatIntensity,
    bool IsBeat,
    double[] SpectrumBands);

/// <summary>
/// Zero-dependency, zero-allocation Radix-2 FFT + adaptive beat detector for Music &amp; Blend modes
/// (both Robobloq and ELK-BLEDOM). Uses precomputed Hann window, bit-reversal permutation,
/// twiddle tables, and cached logarithmic band bin mappings for minimal per-frame CPU overhead.
/// </summary>
public sealed class AudioFftAnalyzer
{
    public const int FftSize = 1024;
    public const int BandCount = 32;

    private static readonly double[] HannWindow = CreateHannWindow();
    private static readonly int[] BitReversed = CreateBitReversalTable();
    private static readonly double[] TwiddleCos = CreateTwiddleTable(isSin: false);
    private static readonly double[] TwiddleSin = CreateTwiddleTable(isSin: true);
    private static readonly double[] LogBandEdgesHz = CreateLogBandEdges();

    private readonly double[] _real = new double[FftSize];
    private readonly double[] _imag = new double[FftSize];
    private readonly double[] _magnitudes = new double[FftSize / 2];
    private readonly double[] _smoothedBands = new double[BandCount];
    private readonly double[] _outputBands = new double[BandCount];
    private readonly double[] _energyHistory = new double[43];
    private readonly int[] _bandBinStart = new int[BandCount];
    private readonly int[] _bandBinEnd = new int[BandCount];
    private int _cachedSampleRate;
    private int _historyIdx;
    private double _smoothedLevel;
    private double _beatDecay;

    /// <summary>True once all smoothed spectrum/beat/RMS envelopes have decayed cleanly to zero during silence.</summary>
    public bool IsSettledSilent { get; private set; } = true;

    /// <summary>True if the configured music visual animates continuously over time even when audio is completely silent.</summary>
    public static bool IsTimeAnimatedWhenSilent(MusicModeSettings settings) =>
        settings.Style == MusicVisualStyle.Wave || settings.ColorSource == MusicColorSource.BuiltInEffect;

    /// <summary>
    /// Fast silence-decay step that skips the 1024-point FFT completely when no audio is playing.
    /// Smoothly decays residual spectrum/beat envelopes to zero, then becomes an O(1) no-op.
    /// </summary>
    public AudioAnalysisFrame AnalyzeSilent(MusicModeSettings settings)
    {
        if (IsSettledSilent)
        {
            return new AudioAnalysisFrame(0, 0, 0, 0, 0, false, _outputBands);
        }

        double release = Math.Clamp(settings.Release, 0.1, 0.96);
        double maxResidual = 0;
        for (int band = 0; band < BandCount; band++)
        {
            double v = _smoothedBands[band] * release;
            if (v < 0.002) v = 0;
            _smoothedBands[band] = v;
            _outputBands[band] = v;
            if (v > maxResidual) maxResidual = v;
        }

        _energyHistory[_historyIdx] = 0;
        _historyIdx = (_historyIdx + 1) % _energyHistory.Length;

        _beatDecay *= Math.Clamp(release, 0.5, 0.92);
        if (_beatDecay < 0.002) _beatDecay = 0;

        _smoothedLevel *= release;
        if (_smoothedLevel < 0.002) _smoothedLevel = 0;

        if (maxResidual == 0 && _beatDecay == 0 && _smoothedLevel == 0)
        {
            Array.Clear(_energyHistory);
            IsSettledSilent = true;
        }

        return new AudioAnalysisFrame(_smoothedLevel, 0, 0, 0, _beatDecay, false, _outputBands);
    }

    public AudioAnalysisFrame Analyze(ReadOnlySpan<float> monoSamples, int sampleRate, MusicModeSettings settings)
    {
        int safeRate = sampleRate > 0 ? sampleRate : 48000;
        if (_cachedSampleRate != safeRate)
        {
            UpdateBandBinTable(safeRate);
        }

        int count = Math.Min(monoSamples.Length, FftSize);
        double sumSq = 0;

        // Apply Hann window and bit-reversal permutation in a single pass
        for (int i = 0; i < FftSize; i++)
        {
            double s = i < count ? monoSamples[i] : 0.0;
            sumSq += s * s;
            int rev = BitReversed[i];
            _real[rev] = s * HannWindow[i];
            _imag[rev] = 0.0;
        }

        double rms = Math.Sqrt(sumSq / FftSize) * settings.Gain;
        if (sumSq < 1e-10 || rms < settings.NoiseGate * 0.25)
        {
            return AnalyzeSilent(settings);
        }

        IsSettledSilent = false;
        if (rms < settings.NoiseGate) rms = 0;

        FftInPlace(_real, _imag);

        const int half = FftSize / 2;
        double binHz = (double)safeRate / FftSize;
        double invQuarterFftGain = settings.Gain / (FftSize * 0.25);
        double invBandFftGain = settings.Gain / (FftSize * 0.22);

        double bass = 0, mid = 0, high = 0;
        int bassN = 0, midN = 0, highN = 0;

        // Compute each bin magnitude once (AVX2 Vector256<double> accelerated when available)
        ComputeMagnitudes(_real, _imag, _magnitudes);

        for (int b = 1; b < half; b++)
        {
            double mag = _magnitudes[b] * invQuarterFftGain;
            double freq = b * binHz;
            if (freq < 220) { bass += mag; bassN++; }
            else if (freq < 2200) { mid += mag; midN++; }
            else if (freq < 12000) { high += mag; highN++; }
        }

        bass = bassN > 0 ? Math.Clamp(bass / bassN * 2.2, 0, 1) : 0;
        mid = midN > 0 ? Math.Clamp(mid / midN * 2.6, 0, 1) : 0;
        high = highN > 0 ? Math.Clamp(high / highN * 3.0, 0, 1) : 0;

        // Logarithmic 32-band spectrum using cached bin indices (zero Math.Pow per frame)
        double release = Math.Clamp(settings.Release, 0.1, 0.96);
        double oneMinusRelease = 1.0 - release;
        for (int band = 0; band < BandCount; band++)
        {
            int iStart = _bandBinStart[band];
            int iEnd = _bandBinEnd[band];

            double acc = 0;
            for (int k = iStart; k < iEnd; k++)
            {
                acc += _magnitudes[k] * invBandFftGain;
            }
            double val = Math.Clamp(acc / Math.Max(1, iEnd - iStart) * 2.4, 0, 1);
            if (val < settings.NoiseGate) val = 0;
            _smoothedBands[band] = val > _smoothedBands[band]
                ? val
                : _smoothedBands[band] * release + val * oneMinusRelease;
        }

        // Adaptive beat detection on bass energy
        double avgHistory = 0;
        for (int i = 0; i < _energyHistory.Length; i++) avgHistory += _energyHistory[i];
        avgHistory /= _energyHistory.Length;

        _energyHistory[_historyIdx] = bass;
        _historyIdx = (_historyIdx + 1) % _energyHistory.Length;

        bool isBeat = bass > 0.12 && bass > avgHistory * (1.45 - settings.BeatResponse * 0.35);
        if (isBeat) _beatDecay = 1.0;
        else _beatDecay *= Math.Clamp(release, 0.5, 0.92);

        double scaledRms = Math.Clamp(rms * 2.5, 0, 1);
        _smoothedLevel = rms > _smoothedLevel
            ? scaledRms
            : _smoothedLevel * release + scaledRms * oneMinusRelease;

        Array.Copy(_smoothedBands, _outputBands, BandCount);

        return new AudioAnalysisFrame(_smoothedLevel, bass, mid, high, _beatDecay, isBeat, _outputBands);
    }

    public static void RenderMusic(AudioAnalysisFrame audio, MusicModeSettings settings, double timeSeconds, Span<RgbColor> leds)
    {
        if (!RgbColor.TryParseHex(settings.PrimaryHex, out var primary)) primary = new RgbColor(59, 130, 246);
        if (!RgbColor.TryParseHex(settings.SecondaryHex, out var secondary)) secondary = new RgbColor(249, 115, 22);
        if (!RgbColor.TryParseHex(settings.BeatAccentHex, out var accent)) accent = RgbColor.White;

        int n = leds.Length;
        if (n == 0) return;

        Span<RgbColor> baseColors = n <= 128 ? stackalloc RgbColor[n] : new RgbColor[n];
        ResolveMusicBaseColors(audio, settings, primary, secondary, timeSeconds, baseColors);

        switch (settings.Style)
        {
            case MusicVisualStyle.Spectrum:
                double invN = 1.0 / Math.Max(1, n - 1);
                int maxBand = audio.SpectrumBands.Length - 1;
                double beatWeight = audio.BeatIntensity * settings.BeatResponse * 0.45;
                double beatFloor = audio.BeatIntensity * 0.15;
                for (int i = 0; i < n; i++)
                {
                    double pos = i * invN;
                    int band = Math.Clamp((int)(pos * maxBand), 0, maxBand);
                    double energy = audio.SpectrumBands[band];
                    var beatMix = RgbColor.Lerp(baseColors[i], accent, beatWeight);
                    leds[i] = beatMix.Scale(Math.Clamp(energy + beatFloor, 0.03, 1.0));
                }
                break;

            case MusicVisualStyle.Bass:
                {
                    double intensity = Math.Clamp(audio.BassEnergy * 0.85 + audio.BeatIntensity * 0.35, 0.04, 1.0);
                    double accentMix = audio.BeatIntensity * settings.BeatResponse * 0.65;
                    if (settings.ColorSource == MusicColorSource.CustomColors)
                    {
                        var bassCol = RgbColor.Lerp(primary, secondary, audio.BassEnergy);
                        bassCol = RgbColor.Lerp(bassCol, accent, accentMix);
                        leds.Fill(bassCol.Scale(intensity));
                    }
                    else
                    {
                        for (int i = 0; i < n; i++)
                        {
                            var col = RgbColor.Lerp(baseColors[i], accent, accentMix);
                            leds[i] = col.Scale(intensity);
                        }
                    }
                }
                break;

            case MusicVisualStyle.Level:
                int center = n / 2;
                double invCenter = 1.0 / Math.Max(1.0, center);
                double levelBeat = audio.BeatIntensity * 0.35;
                for (int i = 0; i < n; i++)
                {
                    double dist = Math.Abs(i - center) * invCenter;
                    bool active = dist <= audio.RmsLevel;
                    var col = settings.ColorSource == MusicColorSource.CustomColors
                        ? RgbColor.Lerp(primary, secondary, dist)
                        : baseColors[i];
                    leds[i] = active
                        ? RgbColor.Lerp(col, accent, levelBeat)
                        : col.Scale(0.05);
                }
                break;

            case MusicVisualStyle.Wave:
                double invLen = 1.0 / Math.Max(1, n);
                double timeTerm = timeSeconds * (1.8 + audio.BassEnergy * 3.0);
                double rmsScale = 0.2 + audio.RmsLevel * 0.8;
                double waveBeat = audio.BeatIntensity * 0.3;
                for (int i = 0; i < n; i++)
                {
                    double t = i * invLen;
                    double wave = 0.5 + 0.5 * Math.Sin((t * 4.0 - timeTerm) * Math.PI);
                    double amp = Math.Clamp(rmsScale * wave + waveBeat, 0.04, 1.0);
                    var col = settings.ColorSource == MusicColorSource.CustomColors
                        ? RgbColor.Lerp(primary, secondary, wave)
                        : baseColors[i];
                    leds[i] = col.Scale(amp);
                }
                break;

            case MusicVisualStyle.BeatFlash:
                {
                    double flash = Math.Clamp(audio.BeatIntensity * (0.65 + settings.BeatResponse * 0.35), 0.0, 1.0);
                    double floor = Math.Clamp(0.14 + audio.RmsLevel * 0.55 + flash * 0.55, 0.06, 1.0);
                    for (int i = 0; i < n; i++)
                    {
                        var col = RgbColor.Lerp(baseColors[i], accent, flash * 0.55);
                        leds[i] = col.Scale(floor);
                    }
                }
                break;

            case MusicVisualStyle.Sparkle:
                {
                    double highBoost = Math.Clamp(audio.HighEnergy * 1.15 + audio.BeatIntensity * 0.45, 0.0, 1.0);
                    double baseGlow = Math.Clamp(0.12 + audio.RmsLevel * 0.52, 0.05, 0.72);
                    for (int i = 0; i < n; i++)
                    {
                        double phase = Math.Sin((i * 1.93 + timeSeconds * (5.5 + audio.MidEnergy * 6.0)) * Math.PI);
                        double glint = Math.Pow(0.5 + 0.5 * phase, 5.0) * highBoost;
                        var col = RgbColor.Lerp(baseColors[i].Scale(baseGlow), accent, Math.Clamp(glint * 1.4, 0.0, 1.0));
                        leds[i] = col;
                    }
                }
                break;
        }
    }

    private static void ResolveMusicBaseColors(
        AudioAnalysisFrame audio,
        MusicModeSettings settings,
        RgbColor primary,
        RgbColor secondary,
        double timeSeconds,
        Span<RgbColor> dst)
    {
        int n = dst.Length;
        if (settings.ColorSource == MusicColorSource.BuiltInEffect)
        {
            int palCap = settings.PaletteHex is { Count: > 0 } ? settings.PaletteHex.Count : 2;
            Span<RgbColor> palBuf = palCap <= 32 ? stackalloc RgbColor[palCap] : new RgbColor[palCap];
            int palCount = 0;
            if (settings.PaletteHex is { Count: > 0 })
            {
                for (int i = 0; i < settings.PaletteHex.Count && palCount < palBuf.Length; i++)
                {
                    if (RgbColor.TryParseHex(settings.PaletteHex[i], out var c)) palBuf[palCount++] = c;
                }
            }
            if (palCount == 0)
            {
                palBuf[0] = primary;
                palBuf[1] = secondary;
                palCount = 2;
            }

            double speed = 0.45 + audio.BassEnergy * 0.85 + audio.BeatIntensity * 0.35;
            EffectRenderer.RenderBuiltInEffect(settings.ReactiveEffect, speed, 1.0, reverse: false, palBuf[..palCount], timeSeconds, dst);
            return;
        }

        if (settings.ColorSource == MusicColorSource.Palette && settings.PaletteHex is { Count: > 0 })
        {
            Span<RgbColor> pal = settings.PaletteHex.Count <= 32
                ? stackalloc RgbColor[settings.PaletteHex.Count]
                : new RgbColor[settings.PaletteHex.Count];
            int count = 0;
            foreach (var hex in settings.PaletteHex)
            {
                if (RgbColor.TryParseHex(hex, out var c) && count < pal.Length) pal[count++] = c;
            }
            if (count > 0)
            {
                double invN = 1.0 / Math.Max(1, n - 1);
                for (int i = 0; i < n; i++)
                {
                    double u = n == 1 ? (audio.BassEnergy * 0.8) : i * invN;
                    if (count == 1)
                    {
                        dst[i] = pal[0];
                    }
                    else
                    {
                        double scaled = Math.Clamp(u, 0.0, 0.999999) * count;
                        int i0 = (int)Math.Floor(scaled) % count;
                        int i1 = (i0 + 1) % count;
                        dst[i] = RgbColor.Lerp(pal[i0], pal[i1], scaled - Math.Floor(scaled));
                    }
                }
                return;
            }
        }

        double inv = 1.0 / Math.Max(1, n - 1);
        for (int i = 0; i < n; i++)
        {
            double t = n == 1 ? audio.MidEnergy : i * inv;
            dst[i] = RgbColor.Lerp(primary, secondary, t);
        }
    }

    private void UpdateBandBinTable(int sampleRate)
    {
        const int half = FftSize / 2;
        double binHz = (double)sampleRate / FftSize;
        for (int band = 0; band < BandCount; band++)
        {
            int iStart = Math.Clamp((int)(LogBandEdgesHz[band] / binHz), 1, half - 1);
            int iEnd = Math.Clamp((int)(LogBandEdgesHz[band + 1] / binHz), iStart + 1, half);
            _bandBinStart[band] = iStart;
            _bandBinEnd[band] = iEnd;
        }
        _cachedSampleRate = sampleRate;
    }

    private static void ComputeMagnitudes(double[] real, double[] imag, double[] magnitudes)
    {
        const int half = FftSize / 2;
        int b = 0;

        if (Vector256.IsHardwareAccelerated)
        {
            ref double rRef = ref MemoryMarshal.GetArrayDataReference(real);
            ref double iRef = ref MemoryMarshal.GetArrayDataReference(imag);
            ref double mRef = ref MemoryMarshal.GetArrayDataReference(magnitudes);
            int vecCount = Vector256<double>.Count;
            for (; b <= half - vecCount; b += vecCount)
            {
                var vRe = Vector256.LoadUnsafe(ref rRef, (nuint)b);
                var vIm = Vector256.LoadUnsafe(ref iRef, (nuint)b);
                var vMag = Vector256.Sqrt(vRe * vRe + vIm * vIm);
                vMag.StoreUnsafe(ref mRef, (nuint)b);
            }
        }

        for (; b < half; b++)
        {
            double re = real[b];
            double im = imag[b];
            magnitudes[b] = Math.Sqrt(re * re + im * im);
        }
    }

    private static void FftInPlace(double[] real, double[] imag)
    {
        double[] twCos = TwiddleCos;
        double[] twSin = TwiddleSin;
        ref double rRef = ref MemoryMarshal.GetArrayDataReference(real);
        ref double iRef = ref MemoryMarshal.GetArrayDataReference(imag);
        ref double cosRef = ref MemoryMarshal.GetArrayDataReference(twCos);
        ref double sinRef = ref MemoryMarshal.GetArrayDataReference(twSin);

        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            if (Vector256.IsHardwareAccelerated && half >= Vector256<double>.Count)
            {
                int vecCount = Vector256<double>.Count;
                for (int i = 0; i < FftSize; i += len)
                {
                    for (int k = 0; k < half; k += vecCount)
                    {
                        nuint twIdx = (nuint)(half + k);
                        nuint idx1 = (nuint)(i + k);
                        nuint idx2 = (nuint)(i + k + half);

                        var wRe = Vector256.LoadUnsafe(ref cosRef, twIdx);
                        var wIm = Vector256.LoadUnsafe(ref sinRef, twIdx);

                        var uRe = Vector256.LoadUnsafe(ref rRef, idx1);
                        var uIm = Vector256.LoadUnsafe(ref iRef, idx1);
                        var tRe = Vector256.LoadUnsafe(ref rRef, idx2);
                        var tIm = Vector256.LoadUnsafe(ref iRef, idx2);

                        var vRe = tRe * wRe - tIm * wIm;
                        var vIm = tRe * wIm + tIm * wRe;

                        (uRe + vRe).StoreUnsafe(ref rRef, idx1);
                        (uIm + vIm).StoreUnsafe(ref iRef, idx1);
                        (uRe - vRe).StoreUnsafe(ref rRef, idx2);
                        (uIm - vIm).StoreUnsafe(ref iRef, idx2);
                    }
                }
            }
            else
            {
                for (int i = 0; i < FftSize; i += len)
                {
                    for (int k = 0; k < half; k++)
                    {
                        int twIdx = half + k;
                        double wRe = twCos[twIdx];
                        double wIm = twSin[twIdx];

                        int idx1 = i + k;
                        int idx2 = idx1 + half;

                        double uRe = real[idx1];
                        double uIm = imag[idx1];
                        double tRe = real[idx2];
                        double tIm = imag[idx2];

                        double vRe = tRe * wRe - tIm * wIm;
                        double vIm = tRe * wIm + tIm * wRe;

                        real[idx1] = uRe + vRe;
                        imag[idx1] = uIm + vIm;
                        real[idx2] = uRe - vRe;
                        imag[idx2] = uIm - vIm;
                    }
                }
            }
        }
    }

    private static double[] CreateHannWindow()
    {
        var window = new double[FftSize];
        for (int i = 0; i < FftSize; i++)
        {
            window[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }
        return window;
    }

    private static int[] CreateBitReversalTable()
    {
        var table = new int[FftSize];
        int j = 0;
        for (int i = 0; i < FftSize; i++)
        {
            table[i] = j;
            int k = FftSize >> 1;
            while (k > 0 && k <= j)
            {
                j -= k;
                k >>= 1;
            }
            j += k;
        }
        return table;
    }

    private static double[] CreateTwiddleTable(bool isSin)
    {
        var table = new double[FftSize];
        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            double baseAng = -2.0 * Math.PI / len;
            for (int k = 0; k < half; k++)
            {
                double ang = baseAng * k;
                table[half + k] = isSin ? Math.Sin(ang) : Math.Cos(ang);
            }
        }
        return table;
    }

    private static double[] CreateLogBandEdges()
    {
        var edges = new double[BandCount + 1];
        for (int b = 0; b <= BandCount; b++)
        {
            edges[b] = 40.0 * Math.Pow(12000.0 / 40.0, (double)b / BandCount);
        }
        return edges;
    }
}
