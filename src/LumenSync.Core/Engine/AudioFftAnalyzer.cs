using System.Numerics;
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
/// Zero-dependency Radix-2 FFT + adaptive beat detector for Music & Blend modes (both Robobloq and ELK-BLEDOM).
/// </summary>
public sealed class AudioFftAnalyzer
{
    public const int FftSize = 1024;
    public const int BandCount = 32;

    private readonly Complex[] _buffer = new Complex[FftSize];
    private readonly double[] _hannWindow = new double[FftSize];
    private readonly double[] _smoothedBands = new double[BandCount];
    private readonly double[] _energyHistory = new double[43];
    private int _historyIdx;
    private double _smoothedLevel;
    private double _beatDecay;

    public AudioFftAnalyzer()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _hannWindow[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }
    }

    public AudioAnalysisFrame Analyze(ReadOnlySpan<float> monoSamples, int sampleRate, MusicModeSettings settings)
    {
        int count = Math.Min(monoSamples.Length, FftSize);
        double sumSq = 0;
        for (int i = 0; i < FftSize; i++)
        {
            double s = i < count ? monoSamples[i] : 0.0;
            sumSq += s * s;
            _buffer[i] = new Complex(s * _hannWindow[i], 0);
        }

        double rms = Math.Sqrt(sumSq / FftSize) * settings.Gain;
        if (rms < settings.NoiseGate) rms = 0;

        FftInPlace(_buffer);

        int half = FftSize / 2;
        double binHz = (double)sampleRate / FftSize;
        double bass = 0, mid = 0, high = 0;
        int bassN = 0, midN = 0, highN = 0;

        for (int b = 1; b < half; b++)
        {
            double mag = _buffer[b].Magnitude / (FftSize * 0.25) * settings.Gain;
            double freq = b * binHz;
            if (freq < 220) { bass += mag; bassN++; }
            else if (freq < 2200) { mid += mag; midN++; }
            else if (freq < 12000) { high += mag; highN++; }
        }

        bass = bassN > 0 ? Math.Clamp(bass / bassN * 2.2, 0, 1) : 0;
        mid = midN > 0 ? Math.Clamp(mid / midN * 2.6, 0, 1) : 0;
        high = highN > 0 ? Math.Clamp(high / highN * 3.0, 0, 1) : 0;

        // Logarithmic 32-band spectrum
        double release = Math.Clamp(settings.Release, 0.1, 0.96);
        for (int band = 0; band < BandCount; band++)
        {
            double fStart = 40.0 * Math.Pow(12000.0 / 40.0, (double)band / BandCount);
            double fEnd = 40.0 * Math.Pow(12000.0 / 40.0, (double)(band + 1) / BandCount);
            int iStart = Math.Clamp((int)(fStart / binHz), 1, half - 1);
            int iEnd = Math.Clamp((int)(fEnd / binHz), iStart + 1, half);

            double acc = 0;
            for (int k = iStart; k < iEnd; k++)
            {
                acc += _buffer[k].Magnitude / (FftSize * 0.22) * settings.Gain;
            }
            double val = Math.Clamp(acc / Math.Max(1, iEnd - iStart) * 2.4, 0, 1);
            if (val < settings.NoiseGate) val = 0;
            _smoothedBands[band] = val > _smoothedBands[band]
                ? val
                : _smoothedBands[band] * release + val * (1.0 - release);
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

        _smoothedLevel = rms > _smoothedLevel
            ? Math.Clamp(rms * 2.5, 0, 1)
            : _smoothedLevel * release + Math.Clamp(rms * 2.5, 0, 1) * (1.0 - release);

        var bandsCopy = new double[BandCount];
        Array.Copy(_smoothedBands, bandsCopy, BandCount);

        return new AudioAnalysisFrame(_smoothedLevel, bass, mid, high, _beatDecay, isBeat, bandsCopy);
    }

    public static void RenderMusic(AudioAnalysisFrame audio, MusicModeSettings settings, double timeSeconds, Span<RgbColor> leds)
    {
        RgbColor.TryParseHex(settings.PrimaryHex, out var primary);
        RgbColor.TryParseHex(settings.SecondaryHex, out var secondary);
        RgbColor.TryParseHex(settings.BeatAccentHex, out var accent);

        int n = leds.Length;
        if (n == 0) return;

        switch (settings.Style)
        {
            case MusicVisualStyle.Spectrum:
                for (int i = 0; i < n; i++)
                {
                    double pos = (double)i / Math.Max(1, n - 1);
                    int band = Math.Clamp((int)(pos * (audio.SpectrumBands.Length - 1)), 0, audio.SpectrumBands.Length - 1);
                    double energy = audio.SpectrumBands[band];
                    var baseCol = RgbColor.Lerp(primary, secondary, pos);
                    var beatMix = RgbColor.Lerp(baseCol, accent, audio.BeatIntensity * settings.BeatResponse * 0.45);
                    leds[i] = beatMix.Scale(Math.Clamp(energy + audio.BeatIntensity * 0.15, 0.03, 1.0));
                }
                break;

            case MusicVisualStyle.Bass:
                var bassCol = RgbColor.Lerp(primary, secondary, audio.BassEnergy);
                bassCol = RgbColor.Lerp(bassCol, accent, audio.BeatIntensity * settings.BeatResponse * 0.65);
                double intensity = Math.Clamp(audio.BassEnergy * 0.85 + audio.BeatIntensity * 0.35, 0.04, 1.0);
                var scaled = bassCol.Scale(intensity);
                leds.Fill(scaled);
                break;

            case MusicVisualStyle.Level:
                int lit = (int)Math.Round(audio.RmsLevel * n);
                int center = n / 2;
                for (int i = 0; i < n; i++)
                {
                    double dist = Math.Abs(i - center) / Math.Max(1.0, center);
                    bool active = dist <= audio.RmsLevel;
                    var col = RgbColor.Lerp(primary, secondary, dist);
                    leds[i] = active
                        ? RgbColor.Lerp(col, accent, audio.BeatIntensity * 0.35)
                        : col.Scale(0.05);
                }
                break;

            case MusicVisualStyle.Wave:
                for (int i = 0; i < n; i++)
                {
                    double t = (double)i / Math.Max(1, n);
                    double wave = 0.5 + 0.5 * Math.Sin((t * 4.0 - timeSeconds * (1.8 + audio.BassEnergy * 3.0)) * Math.PI);
                    double amp = Math.Clamp((0.2 + audio.RmsLevel * 0.8) * wave + audio.BeatIntensity * 0.3, 0.04, 1.0);
                    leds[i] = RgbColor.Lerp(primary, secondary, wave).Scale(amp);
                }
                break;
        }
    }

    private static void FftInPlace(Complex[] data)
    {
        int n = data.Length;
        int j = 0;
        for (int i = 0; i < n - 1; i++)
        {
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
            int k = n >> 1;
            while (k <= j) { j -= k; k >>= 1; }
            j += k;
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            var wlen = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                int half = len >> 1;
                for (int k = 0; k < half; k++)
                {
                    var u = data[i + k];
                    var v = data[i + k + half] * w;
                    data[i + k] = u + v;
                    data[i + k + half] = u - v;
                    w *= wlen;
                }
            }
        }
    }
}
