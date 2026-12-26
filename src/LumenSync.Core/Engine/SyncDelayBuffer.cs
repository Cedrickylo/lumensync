using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Fixed-capacity ring buffer that delays a device's rendered LED frames by a user-configured
/// offset (0..1000 ms) with linear temporal interpolation so grouped USB and Bluetooth lights
/// can be manually aligned without extra per-frame allocations.
/// </summary>
public sealed class SyncDelayBuffer
{
    private const int Capacity = 80; // ~1.3s at 60 FPS
    private readonly double[] _timestamps = new double[Capacity];
    private readonly RgbColor[][] _frames = new RgbColor[Capacity][];
    private int _head;
    private int _count;
    private int _ledCount;

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }

    public void PushAndSample(double nowSeconds, ReadOnlySpan<RgbColor> currentFrame, double delaySeconds, Span<RgbColor> output)
    {
        int n = Math.Min(currentFrame.Length, output.Length);
        if (n == 0) return;

        if (delaySeconds <= 0.001)
        {
            currentFrame[..n].CopyTo(output[..n]);
            if (_count > 0) Clear();
            return;
        }

        if (_ledCount != n)
        {
            _ledCount = n;
            Clear();
        }

        int writeIdx = (_head + _count) % Capacity;
        if (_count == Capacity)
        {
            writeIdx = _head;
            _head = (_head + 1) % Capacity;
        }
        else
        {
            _count++;
        }

        var slot = _frames[writeIdx];
        if (slot is null || slot.Length < n)
        {
            slot = new RgbColor[n];
            _frames[writeIdx] = slot;
        }
        currentFrame[..n].CopyTo(slot.AsSpan(0, n));
        _timestamps[writeIdx] = nowSeconds;

        double targetTime = nowSeconds - Math.Clamp(delaySeconds, 0.0, 1.0);

        // Find the newest frame <= targetTime and the earliest frame > targetTime
        int oldestIdx = _head;
        if (targetTime <= _timestamps[oldestIdx] || _count == 1)
        {
            _frames[oldestIdx].AsSpan(0, n).CopyTo(output[..n]);
            return;
        }

        int newestIdx = (_head + _count - 1) % Capacity;
        if (targetTime >= _timestamps[newestIdx])
        {
            _frames[newestIdx].AsSpan(0, n).CopyTo(output[..n]);
            return;
        }

        int prevIdx = oldestIdx;
        for (int offset = 1; offset < _count; offset++)
        {
            int curIdx = (_head + offset) % Capacity;
            double curTime = _timestamps[curIdx];
            if (curTime >= targetTime)
            {
                double prevTime = _timestamps[prevIdx];
                double span = curTime - prevTime;
                double t = span > 1e-6 ? Math.Clamp((targetTime - prevTime) / span, 0.0, 1.0) : 1.0;
                var prevFrame = _frames[prevIdx];
                var curFrame = _frames[curIdx];
                for (int i = 0; i < n; i++)
                {
                    output[i] = RgbColor.Lerp(prevFrame[i], curFrame[i], t);
                }
                return;
            }
            prevIdx = curIdx;
        }

        _frames[newestIdx].AsSpan(0, n).CopyTo(output[..n]);
    }
}
