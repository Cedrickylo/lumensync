namespace LumenSync.Core.Models;

public sealed class RgbSequenceFrame
{
    public double TimeSeconds { get; set; }
    public byte[] PackedRgb { get; set; } = Array.Empty<byte>(); // length = LedCount * 3
}

/// <summary>
/// Offline RGB recording (up to 60s of LED output, never screenshots or audio) matching DynamicLight's RGB Replay.
/// </summary>
public sealed class RgbSequenceRecording
{
    public const double MaxDurationSeconds = 60.0;

    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "Recorded Sequence";
    public int LedCount { get; set; } = 60;
    public double DurationSeconds { get; set; }
    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<RgbSequenceFrame> Frames { get; set; } = new();

    public void SampleAt(double timeSeconds, Span<RgbColor> destination, bool remapToDestination)
    {
        if (Frames.Count == 0 || destination.Length == 0)
        {
            destination.Clear();
            return;
        }

        // Binary search nearest frame
        int lo = 0, hi = Frames.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (Frames[mid].TimeSeconds <= timeSeconds) lo = mid;
            else hi = mid - 1;
        }

        var packed = Frames[lo].PackedRgb;
        int srcCount = packed.Length / 3;
        if (srcCount == 0)
        {
            destination.Clear();
            return;
        }

        for (int i = 0; i < destination.Length; i++)
        {
            int srcIdx = remapToDestination && srcCount != destination.Length
                ? (int)Math.Floor((double)i / destination.Length * srcCount)
                : Math.Min(i, srcCount - 1);
            int p = srcIdx * 3;
            destination[i] = new RgbColor(packed[p], packed[p + 1], packed[p + 2]);
        }
    }
}
