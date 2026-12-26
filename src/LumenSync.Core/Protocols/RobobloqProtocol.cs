using LumenSync.Core.Models;

namespace LumenSync.Core.Protocols;

/// <summary>
/// Byte-for-byte compatible HID packet encoder for Robobloq SyncLight USB controllers (VID 0x1A86, PID 0xFE07),
/// ported from mskutin/DynamicLight protocol.rs. Supports 1-127 addressable LEDs.
/// </summary>
public static class RobobloqProtocol
{
    public const ushort VendorId = 0x1A86;
    public const ushort ProductId = 0xFE07;
    public const int MinLeds = 1;
    public const int MaxLeds = 127;
    public const int HidReportSize = 65; // Report ID (0x00) + 64 payload bytes
    public const int MaxFramePacketLength = 7 + MaxLeds * 5; // 642 bytes

    public static byte ComputeChecksum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            sum = unchecked((byte)(sum + bytes[i]));
        }
        return sum;
    }

    public static byte[] BuildCommand(byte id, byte action, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > 249)
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload cannot exceed 249 bytes.");

        byte[] packet = new byte[payload.Length + 6];
        packet[0] = 0x52; // 'R'
        packet[1] = 0x42; // 'B'
        packet[2] = (byte)packet.Length;
        packet[3] = id;
        packet[4] = action;
        payload.CopyTo(packet.AsSpan(5));
        packet[^1] = ComputeChecksum(packet.AsSpan(0, packet.Length - 1));
        return packet;
    }

    /// <summary>Device inquiry handshake: [52 42 06 02 82 1E]</summary>
    public static byte[] BuildInquiry(byte id = 2) => BuildCommand(id, 0x82, ReadOnlySpan<byte>.Empty);

    /// <summary>Init packet observed on Robobloq controllers: [52 42 07 03 93 00 31]</summary>
    public static byte[] BuildInit(byte id = 3) => BuildCommand(id, 0x93, new byte[] { 0x00 });

    /// <summary>Hardware brightness scaling command (0..255).</summary>
    public static byte[] BuildBrightness(byte id, byte brightness) => BuildCommand(id, 0x87, new[] { brightness });

    /// <summary>Solid fill for active LEDs 1..count while clearing unused tail LEDs (count+1..254).</summary>
    public static byte[] BuildSolid(byte id, RgbColor rgb, int count)
    {
        if (count < MinLeds || count > MaxLeds)
            throw new ArgumentOutOfRangeException(nameof(count), $"LED count must be between {MinLeds} and {MaxLeds}.");

        Span<byte> payload = stackalloc byte[10];
        payload[0] = 1;
        payload[1] = rgb.R;
        payload[2] = rgb.G;
        payload[3] = rgb.B;
        payload[4] = (byte)count;
        payload[5] = (byte)(count + 1);
        payload[6] = 0;
        payload[7] = 0;
        payload[8] = 0;
        payload[9] = 254;
        return BuildCommand(id, 0x86, payload);
    }

    /// <summary>Per-LED addressable frame packet (0x53 0x43 header).</summary>
    public static byte[] BuildFrame(byte id, ReadOnlySpan<RgbColor> colors)
    {
        if (colors.Length < MinLeds || colors.Length > MaxLeds)
            throw new ArgumentOutOfRangeException(nameof(colors), $"Color span length must be between {MinLeds} and {MaxLeds}.");

        byte[] packet = new byte[7 + colors.Length * 5];
        WriteFrame(id, colors, packet);
        return packet;
    }

    /// <summary>
    /// Zero-allocation encoder for a per-LED addressable frame packet (0x53 0x43 header).
    /// Returns the number of bytes written to <paramref name="destination"/>.
    /// </summary>
    public static int WriteFrame(byte id, ReadOnlySpan<RgbColor> colors, Span<byte> destination)
    {
        if (colors.Length < MinLeds || colors.Length > MaxLeds)
            throw new ArgumentOutOfRangeException(nameof(colors), $"Color span length must be between {MinLeds} and {MaxLeds}.");

        int len = 7 + colors.Length * 5;
        if (destination.Length < len)
            throw new ArgumentException($"Destination span must be at least {len} bytes.", nameof(destination));

        destination[0] = 0x53; // 'S'
        destination[1] = 0x43; // 'C'
        destination[2] = (byte)(len >> 8);
        destination[3] = (byte)(len & 0xFF);
        destination[4] = id;

        int offset = 5;
        for (int i = 0; i < colors.Length; i++)
        {
            destination[offset++] = i == 0 ? (byte)0x80 : (byte)i;
            destination[offset++] = (byte)i;
            destination[offset++] = colors[i].R;
            destination[offset++] = colors[i].G;
            destination[offset++] = colors[i].B;
        }

        destination[offset++] = (byte)colors.Length;
        destination[offset] = ComputeChecksum(destination[..(len - 1)]);
        return len;
    }

    /// <summary>Splits a protocol packet into 65-byte Windows HID output reports (report ID 0x00 + 64 bytes).</summary>
    public static List<byte[]> SplitIntoHidReports(ReadOnlySpan<byte> packet)
    {
        int chunkCount = (packet.Length + 63) / 64;
        var reports = new List<byte[]>(chunkCount);
        for (int offset = 0; offset < packet.Length; offset += 64)
        {
            var report = new byte[HidReportSize];
            report[0] = 0x00;
            int copyLen = Math.Min(64, packet.Length - offset);
            packet.Slice(offset, copyLen).CopyTo(report.AsSpan(1));
            reports.Add(report);
        }
        return reports;
    }

    /// <summary>Attempts to parse LED count and monitor size from a 0x82 inquiry response report.</summary>
    public static bool TryParseInquiryResponse(ReadOnlySpan<byte> report, out int ledCount, out double monitorInches)
    {
        ledCount = 65;
        monitorInches = 27.0;
        if (report.Length < 13) return false;

        int start = report[0] == 0x00 ? 1 : 0;
        if (start + 12 >= report.Length) return false;
        if (report[start] != 0x52 || report[start + 1] != 0x42) return false;
        if (report[start + 4] != 0x82) return false; // Must be an inquiry (0x82) reply, never a 0x87 brightness echo

        byte inchesCandidate = report[start + 8];
        if (inchesCandidate >= 15 && inchesCandidate <= 55)
        {
            monitorInches = inchesCandidate;
        }

        byte ledCandidate = report[start + 11];
        if (ledCandidate >= 10 && ledCandidate <= MaxLeds)
        {
            ledCount = ledCandidate;
            return true;
        }

        return false;
    }
}
