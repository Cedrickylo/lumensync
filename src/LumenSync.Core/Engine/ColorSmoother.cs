using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Per-device floating-point critically damped spring color smoother (SmoothDamp).
/// Eliminates first-frame color jumps on sudden screen cuts, eliminates 8-bit quantization stepping,
/// and transitions smoothly with ease-in/ease-out and zero overshoot at any frame rate.
/// </summary>
public sealed class DeviceColorSmoother
{
    private double[] _r = Array.Empty<double>();
    private double[] _g = Array.Empty<double>();
    private double[] _b = Array.Empty<double>();
    private double[] _vr = Array.Empty<double>();
    private double[] _vg = Array.Empty<double>();
    private double[] _vb = Array.Empty<double>();
    private bool _initialized;

    public int LedCount => _r.Length;

    /// <summary>Resets the smoother to a uniform color (e.g. Black on disconnect/reconnect) with zero velocity.</summary>
    public void ResetTo(RgbColor color, int ledCount)
    {
        int n = Math.Max(1, ledCount);
        EnsureSize(n, preserveExisting: false);
        Array.Fill(_r, color.R);
        Array.Fill(_g, color.G);
        Array.Fill(_b, color.B);
        Array.Clear(_vr);
        Array.Clear(_vg);
        Array.Clear(_vb);
        _initialized = true;
    }

    /// <summary>Syncs the smoother directly to displayed RGBs (e.g. after a discrete transition) while preserving smoothness.</summary>
    public void SyncFromDisplay(ReadOnlySpan<RgbColor> displayed)
    {
        if (displayed.Length == 0) return;
        EnsureSize(displayed.Length, preserveExisting: false);
        for (int i = 0; i < displayed.Length; i++)
        {
            _r[i] = displayed[i].R;
            _g[i] = displayed[i].G;
            _b[i] = displayed[i].B;
            _vr[i] = 0;
            _vg[i] = 0;
            _vb[i] = 0;
        }
        _initialized = true;
    }

    /// <summary>
    /// Converts a user-facing 0.0–0.95 smoothing slider value into a perceptual spring smoothTime (seconds).
    /// </summary>
    public static double SliderToSmoothTimeSeconds(double sliderValue)
    {
        double s = Math.Clamp(sliderValue, 0.0, 0.95);
        if (s <= 0.01) return 0.0;
        // s=0.20 -> 0.19s, s=0.45 -> 0.40s, s=0.65 -> 0.61s, s=0.85 -> 0.84s, s=0.95 -> 0.97s
        return 0.08 + Math.Pow(s, 1.35) * 0.95;
    }

    /// <summary>
    /// Advances each LED toward <paramref name="targets"/> in post-brightness display RGB space using
    /// an unconditionally stable critically damped spring (zero overshoot, zero sudden frame-1 snap).
    /// Returns true if every LED has fully settled onto its target.
    /// </summary>
    public bool Step(
        ReadOnlySpan<RgbColor> targets,
        Span<RgbColor> output,
        double smoothTimeSeconds,
        double dtSeconds,
        double maxSpeedPerSecond = double.PositiveInfinity)
    {
        int n = Math.Min(targets.Length, output.Length);
        if (n == 0) return true;

        if (!_initialized)
        {
            EnsureSize(n, preserveExisting: false);
            for (int i = 0; i < n; i++)
            {
                _r[i] = targets[i].R;
                _g[i] = targets[i].G;
                _b[i] = targets[i].B;
                output[i] = targets[i];
            }
            _initialized = true;
            return true;
        }

        if (_r.Length != n)
        {
            EnsureSize(n, preserveExisting: true);
        }

        double dt = Math.Clamp(dtSeconds, 0.002, 0.15);

        Span<double> r = _r.AsSpan(0, n);
        Span<double> g = _g.AsSpan(0, n);
        Span<double> b = _b.AsSpan(0, n);
        Span<double> vr = _vr.AsSpan(0, n);
        Span<double> vg = _vg.AsSpan(0, n);
        Span<double> vb = _vb.AsSpan(0, n);

        if (smoothTimeSeconds <= 0.005)
        {
            for (int i = 0; i < n; i++)
            {
                r[i] = targets[i].R;
                g[i] = targets[i].G;
                b[i] = targets[i].B;
                vr[i] = 0;
                vg[i] = 0;
                vb[i] = 0;
                output[i] = targets[i];
            }
            return true;
        }

        double omega = 2.0 / smoothTimeSeconds;
        double x = omega * dt;
        double exp = 1.0 / (1.0 + x + 0.48 * x * x + 0.235 * x * x * x);
        double maxDelta = double.IsInfinity(maxSpeedPerSecond) ? double.PositiveInfinity : Math.Max(1.0, maxSpeedPerSecond * smoothTimeSeconds);

        bool allSettled = true;
        for (int i = 0; i < n; i++)
        {
            var tgt = targets[i];
            StepChannel(ref r[i], ref vr[i], tgt.R, omega, dt, exp, maxDelta);
            StepChannel(ref g[i], ref vg[i], tgt.G, omega, dt, exp, maxDelta);
            StepChannel(ref b[i], ref vb[i], tgt.B, omega, dt, exp, maxDelta);

            if (Math.Abs(r[i] - tgt.R) > 0.35 || Math.Abs(vr[i]) > 1.5 ||
                Math.Abs(g[i] - tgt.G) > 0.35 || Math.Abs(vg[i]) > 1.5 ||
                Math.Abs(b[i] - tgt.B) > 0.35 || Math.Abs(vb[i]) > 1.5)
            {
                allSettled = false;
            }
            else
            {
                r[i] = tgt.R;
                g[i] = tgt.G;
                b[i] = tgt.B;
                vr[i] = 0;
                vg[i] = 0;
                vb[i] = 0;
            }

            output[i] = new RgbColor(
                (byte)Math.Clamp(Math.Round(r[i]), 0, 255),
                (byte)Math.Clamp(Math.Round(g[i]), 0, 255),
                (byte)Math.Clamp(Math.Round(b[i]), 0, 255));
        }

        return allSettled;
    }

    private static void StepChannel(
        ref double cur,
        ref double vel,
        double target,
        double omega,
        double dt,
        double exp,
        double maxDelta)
    {
        double change = cur - target;
        if (!double.IsInfinity(maxDelta))
        {
            change = Math.Clamp(change, -maxDelta, maxDelta);
        }

        double adjustedTarget = cur - change;
        double temp = (vel + omega * change) * dt;
        vel = (vel - omega * temp) * exp;
        double next = adjustedTarget + (change + temp) * exp;

        // Prevent overshoot past original target
        if ((target - cur > 0.0) == (next > target))
        {
            next = target;
            vel = 0.0;
        }

        cur = Math.Clamp(next, 0.0, 255.0);
    }

    private void EnsureSize(int newCount, bool preserveExisting)
    {
        if (_r.Length == newCount) return;

        var nr = new double[newCount];
        var ng = new double[newCount];
        var nb = new double[newCount];
        var nvr = new double[newCount];
        var nvg = new double[newCount];
        var nvb = new double[newCount];

        if (preserveExisting && _r.Length > 0)
        {
            for (int i = 0; i < newCount; i++)
            {
                int src = Math.Clamp(i * _r.Length / newCount, 0, _r.Length - 1);
                nr[i] = _r[src];
                ng[i] = _g[src];
                nb[i] = _b[src];
                nvr[i] = _vr[src];
                nvg[i] = _vg[src];
                nvb[i] = _vb[src];
            }
        }

        _r = nr; _g = ng; _b = nb;
        _vr = nvr; _vg = nvg; _vb = nvb;
    }
}
