using LumenSync.Core.Models;

namespace LumenSync.Core.Protocols;

public readonly record struct ElkHardwareEffect(byte Id, string Name, string Category);

/// <summary>
/// 9-byte BLE GATT protocol encoder for ELK-BLEDOM, ELK-BLEDOB, MELK-*, and compatible LED controllers.
/// </summary>
public static class ElkBledomProtocol
{
    public static readonly Guid PrimaryServiceUuid = new("0000fff0-0000-1000-8000-00805f9b34fb");
    public static readonly Guid PrimaryWriteCharUuid = new("0000fff3-0000-1000-8000-00805f9b34fb");
    public static readonly Guid FallbackServiceUuid = new("0000ffe0-0000-1000-8000-00805f9b34fb");
    public static readonly Guid FallbackWriteCharUuid = new("0000ffe1-0000-1000-8000-00805f9b34fb");

    public static readonly string[] KnownDeviceNamePrefixes =
    {
        "ELK-BLEDOM",
        "ELK-BLEDOB",
        "ELK-BLEDDM",
        "ELK-LAMPLUX",
        "MELK-",
        "LEDBLE-",
        "Triones"
    };

    public static readonly ElkHardwareEffect[] HardwareEffects =
    {
        new(0x80, "Red Static", "Static"),
        new(0x81, "Blue Static", "Static"),
        new(0x82, "Green Static", "Static"),
        new(0x83, "Cyan Static", "Static"),
        new(0x84, "Yellow Static", "Static"),
        new(0x85, "Magenta Static", "Static"),
        new(0x86, "White Static", "Static"),
        new(0x87, "3-Color Jump", "Jump"),
        new(0x88, "7-Color Jump", "Jump"),
        new(0x89, "3-Color Crossfade", "Crossfade"),
        new(0x8A, "7-Color Crossfade", "Crossfade"),
        new(0x8B, "Red Breathe", "Fade"),
        new(0x8C, "Green Breathe", "Fade"),
        new(0x8D, "Blue Breathe", "Fade"),
        new(0x8E, "Yellow Breathe", "Fade"),
        new(0x8F, "Cyan Breathe", "Fade"),
        new(0x90, "Magenta Breathe", "Fade"),
        new(0x91, "White Breathe", "Fade"),
        new(0x92, "Red / Green Crossfade", "Crossfade"),
        new(0x93, "Red / Blue Crossfade", "Crossfade"),
        new(0x94, "Green / Blue Crossfade", "Crossfade"),
        new(0x95, "7-Color Strobe", "Strobe"),
        new(0x96, "Red Strobe", "Strobe"),
        new(0x97, "Green Strobe", "Strobe"),
        new(0x98, "Blue Strobe", "Strobe"),
        new(0x99, "Yellow Strobe", "Strobe"),
        new(0x9A, "Cyan Strobe", "Strobe"),
        new(0x9B, "Magenta Strobe", "Strobe"),
        new(0x9C, "White Strobe", "Strobe")
    };

    public static bool IsRecognizedDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var prefix in KnownDeviceNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static byte[] BuildPower(bool on, ElkProtocolVariant variant = ElkProtocolVariant.Auto)
    {
        if (variant == ElkProtocolVariant.Standard7E07)
        {
            return on
                ? new byte[] { 0x7E, 0x07, 0x04, 0xFF, 0xFF, 0xFF, 0x00, 0xFF, 0xEF }
                : new byte[] { 0x7E, 0x07, 0x04, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xEF };
        }

        // Most widely accepted ELK-BLEDOM power frame
        return on
            ? new byte[] { 0x7E, 0x04, 0x04, 0xF0, 0x00, 0x01, 0xFF, 0x00, 0xEF }
            : new byte[] { 0x7E, 0x04, 0x04, 0x00, 0x00, 0x00, 0xFF, 0x00, 0xEF };
    }

    /// <summary>
    /// Returns all compatible power packets for Auto mode (covers both ELK-BLEDOM 0x04/0x00 and ELK-BLEDOB 0x07 firmware).
    /// </summary>
    public static byte[][] BuildPowerPackets(bool on, ElkProtocolVariant variant = ElkProtocolVariant.Auto)
    {
        if (variant != ElkProtocolVariant.Auto)
            return new[] { BuildPower(on, variant) };

        return new[]
        {
            BuildPower(on, ElkProtocolVariant.Standard7E00),
            BuildPower(on, ElkProtocolVariant.Standard7E07)
        };
    }

    public const int FrameLength = 9;

    public static byte[] BuildColor(RgbColor color, ChannelOrder order = ChannelOrder.Rgb, ElkProtocolVariant variant = ElkProtocolVariant.Auto)
    {
        byte[] frame = new byte[FrameLength];
        WriteColor(frame, color, order, variant);
        return frame;
    }

    public static void WriteColor(Span<byte> destination, RgbColor color, ChannelOrder order = ChannelOrder.Rgb, ElkProtocolVariant variant = ElkProtocolVariant.Auto)
    {
        var mapped = color.RemapChannels(order);
        byte v = variant == ElkProtocolVariant.Standard7E00 ? (byte)0x00 : (byte)0x07;
        byte tail = variant == ElkProtocolVariant.Standard7E00 ? (byte)0x00 : (byte)0x10;
        destination[0] = 0x7E;
        destination[1] = v;
        destination[2] = 0x05;
        destination[3] = 0x03;
        destination[4] = mapped.R;
        destination[5] = mapped.G;
        destination[6] = mapped.B;
        destination[7] = tail;
        destination[8] = 0xEF;
    }

    public static byte[] BuildBrightness(int percent)
    {
        byte clamped = (byte)Math.Clamp(percent, 0, 100);
        return new byte[] { 0x7E, 0x00, 0x01, clamped, 0x00, 0x00, 0x00, 0x00, 0xEF };
    }

    public static byte[] BuildHardwareEffect(byte effectId)
    {
        return new byte[] { 0x7E, 0x00, 0x03, effectId, 0x03, 0x00, 0x00, 0x00, 0xEF };
    }

    public static byte[] BuildEffectSpeed(int speedPercent)
    {
        byte clamped = (byte)Math.Clamp(speedPercent, 0, 100);
        return new byte[] { 0x7E, 0x00, 0x02, clamped, 0x00, 0x00, 0x00, 0x00, 0xEF };
    }

    public static byte[] BuildSyncTime(DateTime localTime)
    {
        byte dayOfWeek = localTime.DayOfWeek == DayOfWeek.Sunday ? (byte)7 : (byte)localTime.DayOfWeek;
        return new byte[]
        {
            0x7E, 0x00, 0x83,
            (byte)localTime.Hour,
            (byte)localTime.Minute,
            (byte)localTime.Second,
            dayOfWeek,
            0x00, 0xEF
        };
    }
}
