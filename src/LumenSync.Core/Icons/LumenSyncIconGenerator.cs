using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LumenSync.Core.Icons;

public enum TrayVisualState
{
    ConnectedActive = 0,
    ConnectedStandby = 1,
    Disconnected = 2
}

/// <summary>
/// Generates crisp, anti-aliased multi-size PNG-backed ICO files for LumenSync:
/// - App icon: obsidian squircle with backlit monitor frame and precision warm-to-cool prism halo arc
/// - 3 Tray icon states: Connected/Active, Connected/Standby, and Disconnected (Efficiency Mode)
/// </summary>
public static class LumenSyncIconGenerator
{
    private static readonly int[] AppIconSizes = { 16, 20, 24, 32, 48, 64, 256 };
    private static readonly int[] TrayIconSizes = { 16, 20, 24, 32 };

    public static void EnsureIconFiles(string directory, bool forceOverwrite = false)
    {
        Directory.CreateDirectory(directory);
        WriteIcoIfNeeded(Path.Combine(directory, "lumensync.ico"), AppIconSizes, RenderAppIconRgba, forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-active-dark.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.ConnectedActive, darkTaskbar: true), forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-active-light.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.ConnectedActive, darkTaskbar: false), forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-standby-dark.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.ConnectedStandby, darkTaskbar: true), forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-standby-light.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.ConnectedStandby, darkTaskbar: false), forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-disconnected-dark.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.Disconnected, darkTaskbar: true), forceOverwrite);
        WriteIcoIfNeeded(Path.Combine(directory, "tray-disconnected-light.ico"), TrayIconSizes, sz => RenderTrayIconRgba(sz, TrayVisualState.Disconnected, darkTaskbar: false), forceOverwrite);
    }

    public static byte[] BuildAppIconBytes() => BuildIco(AppIconSizes, RenderAppIconRgba);

    public static byte[] BuildTrayIconBytes(TrayVisualState state, bool darkTaskbar) =>
        BuildIco(TrayIconSizes, sz => RenderTrayIconRgba(sz, state, darkTaskbar));

    private static void WriteIcoIfNeeded(string path, int[] sizes, Func<int, byte[]> renderer, bool forceOverwrite)
    {
        if (!forceOverwrite && File.Exists(path) && new FileInfo(path).Length > 0) return;
        File.WriteAllBytes(path, BuildIco(sizes, renderer));
    }

    private static byte[] BuildIco(int[] sizes, Func<int, byte[]> renderer)
    {
        var pngFrames = new List<(int Size, byte[] Png)>(sizes.Length);
        foreach (int sz in sizes)
        {
            byte[] rgba = renderer(sz);
            pngFrames.Add((sz, EncodePng(sz, sz, rgba)));
        }
        return BuildIcoFromPngFrames(pngFrames);
    }

    public static byte[] RenderAppIconRgba(int size)
    {
        byte[] buf = new byte[size * size * 4];
        double inv = 1.0 / size;
        double aa = 1.4 * inv;

        for (int y = 0; y < size; y++)
        {
            double ny = (y + 0.5) * inv;
            for (int x = 0; x < size; x++)
            {
                double nx = (x + 0.5) * inv;
                double cx = nx - 0.5;
                double cy = ny - 0.5;

                double dBox = SdfRoundedBox(cx, cy, 0.44, 0.44, 0.14);
                double containerAlpha = SmoothStep(aa, -aa, dBox);
                if (containerAlpha <= 0.001) continue;

                double bgR = 19 + (1.0 - ny) * 10;
                double bgG = 22 + (1.0 - ny) * 11;
                double bgB = 28 + (1.0 - ny) * 14;

                double borderAlpha = SmoothStep(aa, -aa, Math.Abs(dBox) - 0.012);
                bgR = Lerp(bgR, 76, borderAlpha * 0.55);
                bgG = Lerp(bgG, 84, borderAlpha * 0.55);
                bgB = Lerp(bgB, 98, borderAlpha * 0.55);

                double arcCx = cx;
                double arcCy = ny - 0.44;
                double distArc = Math.Sqrt(arcCx * arcCx * 0.72 + arcCy * arcCy);
                if (ny < 0.58)
                {
                    double glow = Math.Exp(-Math.Pow((distArc - 0.27) / 0.13, 2)) * SmoothStep(0.58, 0.28, ny);
                    double gradT = Math.Clamp((nx - 0.2) / 0.6, 0.0, 1.0);
                    double pR = Lerp(255, 56, gradT);
                    double pG = Lerp(178, 189, gradT);
                    double pB = Lerp(88, 248, gradT);
                    bgR = Math.Min(255, bgR + pR * glow * 0.42);
                    bgG = Math.Min(255, bgG + pG * glow * 0.42);
                    bgB = Math.Min(255, bgB + pB * glow * 0.42);
                }

                double dArcBar = SdfArc(cx, ny - 0.50, 0.285, 0.030, Math.PI * 0.22, Math.PI * 0.78);
                double arcAlpha = SmoothStep(aa, -aa, dArcBar);
                if (arcAlpha > 0)
                {
                    double gradT = Math.Clamp((nx - 0.22) / 0.56, 0.0, 1.0);
                    double aR = Lerp(255, 96, gradT);
                    double aG = Lerp(190, 210, gradT);
                    double aB = Lerp(108, 252, gradT);
                    bgR = Lerp(bgR, aR, arcAlpha);
                    bgG = Lerp(bgG, aG, arcAlpha);
                    bgB = Lerp(bgB, aB, arcAlpha);
                }

                double dMonOuter = SdfRoundedBox(cx, ny - 0.56, 0.255, 0.155, 0.036);
                double dMonInner = SdfRoundedBox(cx, ny - 0.56, 0.205, 0.108, 0.018);
                double monBody = SmoothStep(aa, -aa, dMonOuter);
                double monScreen = SmoothStep(aa, -aa, dMonInner);

                bgR = Lerp(bgR, 232, monBody);
                bgG = Lerp(bgG, 236, monBody);
                bgB = Lerp(bgB, 242, monBody);

                bgR = Lerp(bgR, 24, monScreen);
                bgG = Lerp(bgG, 28, monScreen);
                bgB = Lerp(bgB, 35, monScreen);

                double dStem = SdfRoundedBox(cx, ny - 0.755, 0.034, 0.042, 0.01);
                double dFoot = SdfRoundedBox(cx, ny - 0.80, 0.125, 0.018, 0.014);
                double standAlpha = Math.Max(SmoothStep(aa, -aa, dStem), SmoothStep(aa, -aa, dFoot));
                bgR = Lerp(bgR, 196, standAlpha);
                bgG = Lerp(bgG, 203, standAlpha);
                bgB = Lerp(bgB, 214, standAlpha);

                int idx = (y * size + x) * 4;
                buf[idx + 0] = (byte)Math.Clamp(Math.Round(bgR), 0, 255);
                buf[idx + 1] = (byte)Math.Clamp(Math.Round(bgG), 0, 255);
                buf[idx + 2] = (byte)Math.Clamp(Math.Round(bgB), 0, 255);
                buf[idx + 3] = (byte)Math.Clamp(Math.Round(containerAlpha * 255), 0, 255);
            }
        }
        return buf;
    }

    public static byte[] RenderTrayIconRgba(int size, TrayVisualState state, bool darkTaskbar)
    {
        byte[] buf = new byte[size * size * 4];
        double inv = 1.0 / size;
        double aa = 1.15 * inv;

        (double fgR, double fgG, double fgB) = darkTaskbar ? (245.0, 247.0, 250.0) : (28.0, 32.0, 38.0);
        (double mutedR, double mutedG, double mutedB) = darkTaskbar ? (142.0, 150.0, 162.0) : (120.0, 128.0, 138.0);
        (double litR, double litG, double litB) = darkTaskbar ? (255.0, 196.0, 102.0) : (14.0, 124.0, 214.0);

        for (int y = 0; y < size; y++)
        {
            double ny = (y + 0.5) * inv;
            for (int x = 0; x < size; x++)
            {
                double nx = (x + 0.5) * inv;
                double cx = nx - 0.5;

                double dOuter = SdfRoundedBox(cx, ny - 0.56, 0.36, 0.23, 0.06);
                double dInner = SdfRoundedBox(cx, ny - 0.56, 0.26, 0.13, 0.02);
                double monitorRing = Math.Max(0, SmoothStep(aa, -aa, dOuter) - SmoothStep(aa, -aa, dInner));

                double dFoot = SdfRoundedBox(cx, ny - 0.87, 0.20, 0.04, 0.02);
                double footAlpha = SmoothStep(aa, -aa, dFoot);

                double dArc = SdfArc(cx, ny - 0.44, 0.34, 0.055, Math.PI * 0.20, Math.PI * 0.80);
                double arcAlpha = SmoothStep(aa, -aa, dArc);

                double outR = 0, outG = 0, outB = 0, outA = 0;

                if (state == TrayVisualState.ConnectedActive)
                {
                    double baseA = Math.Max(monitorRing, footAlpha);
                    outR = fgR; outG = fgG; outB = fgB; outA = baseA;
                    if (arcAlpha > 0.01)
                    {
                        outR = Lerp(outR, litR, arcAlpha);
                        outG = Lerp(outG, litG, arcAlpha);
                        outB = Lerp(outB, litB, arcAlpha);
                        outA = Math.Max(outA, arcAlpha);
                    }
                }
                else if (state == TrayVisualState.ConnectedStandby)
                {
                    double baseA = Math.Max(monitorRing, footAlpha);
                    outR = fgR; outG = fgG; outB = fgB; outA = baseA * 0.82;
                    if (arcAlpha > 0.01) outA = Math.Max(outA, arcAlpha * 0.32);
                }
                else
                {
                    double baseA = Math.Max(monitorRing, footAlpha) * 0.55;
                    double dSlash = SdfSegment(nx, ny, 0.16, 0.16, 0.84, 0.84) - 0.048;
                    double dSlashCut = SdfSegment(nx, ny, 0.16, 0.16, 0.84, 0.84) - 0.095;
                    double slashA = SmoothStep(aa, -aa, dSlash);
                    double cutMask = 1.0 - SmoothStep(aa, -aa, dSlashCut);

                    outR = mutedR; outG = mutedG; outB = mutedB;
                    outA = baseA * cutMask;

                    if (slashA > 0.01)
                    {
                        outR = Lerp(outR, fgR, slashA);
                        outG = Lerp(outG, fgG, slashA);
                        outB = Lerp(outB, fgB, slashA);
                        outA = Math.Max(outA, slashA * 0.90);
                    }
                }

                int idx = (y * size + x) * 4;
                buf[idx + 0] = (byte)Math.Clamp(Math.Round(outR), 0, 255);
                buf[idx + 1] = (byte)Math.Clamp(Math.Round(outG), 0, 255);
                buf[idx + 2] = (byte)Math.Clamp(Math.Round(outB), 0, 255);
                buf[idx + 3] = (byte)Math.Clamp(Math.Round(outA * 255), 0, 255);
            }
        }
        return buf;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

    private static double SmoothStep(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double SdfRoundedBox(double px, double py, double bx, double by, double r)
    {
        double qx = Math.Abs(px) - bx + r;
        double qy = Math.Abs(py) - by + r;
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        double inside = Math.Min(Math.Max(qx, qy), 0);
        return outside + inside - r;
    }

    private static double SdfArc(double px, double py, double radius, double halfThickness, double minAngle, double maxAngle)
    {
        double angle = Math.Atan2(-py, px);
        if (angle < 0) angle += 2 * Math.PI;
        if (angle >= minAngle && angle <= maxAngle)
        {
            double dist = Math.Sqrt(px * px + py * py);
            return Math.Abs(dist - radius) - halfThickness;
        }
        double x1 = Math.Cos(minAngle) * radius, y1 = -Math.Sin(minAngle) * radius;
        double x2 = Math.Cos(maxAngle) * radius, y2 = -Math.Sin(maxAngle) * radius;
        double d1 = Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
        double d2 = Math.Sqrt((px - x2) * (px - x2) + (py - y2) * (py - y2));
        return Math.Min(d1, d2) - halfThickness;
    }

    private static double SdfSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        double pax = px - ax, pay = py - ay;
        double bax = bx - ax, bay = by - ay;
        double h = Math.Clamp((pax * bax + pay * bay) / (bax * bax + bay * bay), 0.0, 1.0);
        double dx = pax - bax * h, dy = pay - bay * h;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static byte[] BuildIcoFromPngFrames(List<(int Size, byte[] Png)> frames)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)frames.Count);

        int offset = 6 + frames.Count * 16;
        foreach (var (sz, png) in frames)
        {
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)png.Length);
            bw.Write((uint)offset);
            offset += png.Length;
        }
        foreach (var (_, png) in frames) bw.Write(png);
        return ms.ToArray();
    }

    private static byte[] EncodePng(int width, int height, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WritePngChunk(ms, "IHDR", ihdr);

        using var zlibMs = new MemoryStream();
        using (var zlib = new ZLibStream(zlibMs, CompressionLevel.Optimal, leaveOpen: true))
        {
            int rowBytes = width * 4;
            byte[] row = new byte[1 + rowBytes];
            for (int y = 0; y < height; y++)
            {
                row[0] = 0;
                Buffer.BlockCopy(rgba, y * rowBytes, row, 1, rowBytes);
                zlib.Write(row, 0, row.Length);
            }
        }
        WritePngChunk(ms, "IDAT", zlibMs.ToArray());
        WritePngChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        s.Write(lenBytes);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);

        uint crc = Crc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        s.Write(crcBytes);
    }

    private static uint Crc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, a);
        crc = UpdateCrc(crc, b);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc(uint crc, byte[] bytes)
    {
        foreach (byte v in bytes)
        {
            crc ^= v;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc;
    }
}
