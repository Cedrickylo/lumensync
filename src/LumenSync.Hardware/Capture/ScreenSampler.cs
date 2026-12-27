using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LumenSync.Core.Models;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace LumenSync.Hardware.Capture;

public readonly record struct DisplayInfo(int Index, string Name, int Left, int Top, int Width, int Height, bool IsPrimary);
public readonly record struct WindowInfo(long Hwnd, string Title, string ProcessName);

public sealed class SampledScreenGrid
{
    public const int GridW = 48;
    public const int GridH = 27;

    public RgbColor[] Pixels { get; } = new RgbColor[GridW * GridH];
    public int ActiveLeft { get; set; }
    public int ActiveRight { get; set; } = GridW - 1;
    public int ActiveTop { get; set; }
    public int ActiveBottom { get; set; } = GridH - 1;
    public RgbColor DominantColor { get; set; }
    public RgbColor TopEdgeAvg { get; set; }
    public RgbColor BottomEdgeAvg { get; set; }
    public RgbColor LeftEdgeAvg { get; set; }
    public RgbColor RightEdgeAvg { get; set; }
    public bool HasValidFrame { get; set; }
}

/// <summary>
/// Lightweight, zero-bloat native Win32/DWM screen, window, and sub-rectangle video-area sampler
/// with automatic black-bar detection, gamma/saturation/RGB balance, and image/wallpaper palette extraction.
/// </summary>
public sealed class ScreenSampler : IDisposable
{
    private sealed class GammaLutEntry(double gamma, double[] values)
    {
        public double Gamma { get; } = gamma;
        public double[] Values { get; } = values;
    }

    private static volatile GammaLutEntry? s_gammaLut;

    private readonly record struct CaptureGeometryKey(
        ScreenCaptureSourceKind SourceKind,
        int DisplayIndex,
        long TargetWindowHwnd,
        double CropLeft,
        double CropTop,
        double CropRight,
        double CropBottom,
        bool BlackBarDetection,
        int BlackBarThreshold);

    private readonly global::System.Threading.Lock _captureLock = new();
    private readonly SampledScreenGrid _grid = new();
    private readonly DxgiScreenDuplicator _dxgi = new();
    private List<DisplayInfo>? _cachedDisplays;
    private long _displaysCachedAtTicks;
    private CaptureGeometryKey? _lastCaptureKey;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private bool _disposed;

    public string ActiveBackendName { get; private set; } = "Idle";
    public bool HasActiveResources => _dxgi.HasAllocatedResources || _memDc != IntPtr.Zero || _dibBitmap != IntPtr.Zero;

    public ScreenSampler()
    {
        // Surfaces and D3D11/DXGI resources are allocated lazily only when Screen/Blend capture runs
    }

    public void ReleaseIdleResources()
    {
        lock (_captureLock)
        {
            if (_disposed) return;
            _dxgi.ReleaseCaptureResources();
            ReleaseGdiSurfaceUnsafe();
            ActiveBackendName = "Idle";
            _grid.HasValidFrame = false;
            _lastCaptureKey = null;
            _cachedDisplays = null;
        }
    }

    public static List<DisplayInfo> EnumerateDisplays()
    {
        var list = new List<DisplayInfo>();
        int idx = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(hMon, ref info))
            {
                bool primary = (info.dwFlags & 1) != 0;
                int w = info.rcMonitor.Right - info.rcMonitor.Left;
                int h = info.rcMonitor.Bottom - info.rcMonitor.Top;
                string label = primary ? $"Display {idx + 1} (Primary · {w}×{h})" : $"Display {idx + 1} ({w}×{h})";
                list.Add(new DisplayInfo(idx, label, info.rcMonitor.Left, info.rcMonitor.Top, w, h, primary));
                idx++;
            }
            return true;
        }, IntPtr.Zero);

        if (list.Count == 0)
        {
            list.Add(new DisplayInfo(0, "Primary Display", 0, 0, 1920, 1080, true));
        }
        return list;
    }

    public static List<WindowInfo> EnumerateCapturableWindows()
    {
        var list = new List<WindowInfo>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            int cloaked = 0;
            DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int));
            if (cloaked != 0) return true;

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title) || title == "Program Manager") return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            string proc = "";
            try { proc = global::System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
            list.Add(new WindowInfo(hwnd.ToInt64(), title, proc));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public SampledScreenGrid Capture(ScreenModeSettings settings, bool preferDxgi = true)
        => Capture(settings, preferDxgi, out _);

    public SampledScreenGrid Capture(ScreenModeSettings settings, bool preferDxgi, out bool frameChanged)
    {
        lock (_captureLock)
        {
            frameChanged = false;
            if (_disposed)
            {
                _grid.HasValidFrame = false;
                return _grid;
            }

            var key = new CaptureGeometryKey(
                settings.SourceKind,
                settings.DisplayIndex,
                settings.TargetWindowHwnd,
                settings.CropLeft,
                settings.CropTop,
                settings.CropRight,
                settings.CropBottom,
                settings.BlackBarDetection,
                settings.BlackBarThreshold);
            bool configChanged = _lastCaptureKey != key;
            _lastCaptureKey = key;

            // Prefer GPU-accelerated DXGI Desktop Duplication for Full Display (ideal for Game Mode & DX11/12/Vulkan)
            if (preferDxgi && settings.SourceKind == ScreenCaptureSourceKind.FullDisplay)
            {
                if (_dxgi.TryCaptureIntoGrid(settings.DisplayIndex, _grid.Pixels, SampledScreenGrid.GridW, SampledScreenGrid.GridH, out bool dxgiChanged))
                {
                    ActiveBackendName = _dxgi.IsUsingGpuDownscale
                        ? "DXGI Desktop Duplication (GPU Downscale)"
                        : "DXGI Desktop Duplication (GPU)";
                    bool needsAnalyze = dxgiChanged || configChanged || !_grid.HasValidFrame;
                    if (needsAnalyze)
                    {
                        AnalyzeGridPixels(settings);
                    }
                    _grid.HasValidFrame = true;
                    frameChanged = needsAnalyze;
                    return _grid;
                }
            }

            EnsureSurface();
            int srcX = 0, srcY = 0, srcW = 1920, srcH = 1080;
            bool ok = false;

            if (settings.SourceKind == ScreenCaptureSourceKind.SelectedWindow && settings.TargetWindowHwnd != 0)
            {
                IntPtr target = new IntPtr(settings.TargetWindowHwnd);
                if (IsWindow(target) && GetWindowRect(target, out RECT wr))
                {
                    int ww = Math.Max(1, wr.Right - wr.Left);
                    int wh = Math.Max(1, wr.Bottom - wr.Top);
                    srcX = wr.Left + (int)(ww * Math.Clamp(settings.CropLeft, 0, 0.95));
                    srcY = wr.Top + (int)(wh * Math.Clamp(settings.CropTop, 0, 0.95));
                    srcW = Math.Max(1, (int)(ww * Math.Clamp(settings.CropRight - settings.CropLeft, 0.05, 1.0)));
                    srcH = Math.Max(1, (int)(wh * Math.Clamp(settings.CropBottom - settings.CropTop, 0.05, 1.0)));
                    ok = BlitFromDesktop(srcX, srcY, srcW, srcH);
                }
            }
            else
            {
                long nowTicks = Stopwatch.GetTimestamp();
                if (_cachedDisplays is null || Stopwatch.GetElapsedTime(_displaysCachedAtTicks, nowTicks).TotalSeconds >= 2.0)
                {
                    _cachedDisplays = EnumerateDisplays();
                    _displaysCachedAtTicks = nowTicks;
                }
                var displays = _cachedDisplays;
                var disp = settings.DisplayIndex >= 0 && settings.DisplayIndex < displays.Count
                    ? displays[settings.DisplayIndex]
                    : displays[0];

                if (settings.SourceKind == ScreenCaptureSourceKind.Region)
                {
                    srcX = disp.Left + (int)(disp.Width * Math.Clamp(settings.CropLeft, 0, 0.95));
                    srcY = disp.Top + (int)(disp.Height * Math.Clamp(settings.CropTop, 0, 0.95));
                    srcW = Math.Max(1, (int)(disp.Width * Math.Clamp(settings.CropRight - settings.CropLeft, 0.05, 1.0)));
                    srcH = Math.Max(1, (int)(disp.Height * Math.Clamp(settings.CropBottom - settings.CropTop, 0.05, 1.0)));
                }
                else
                {
                    srcX = disp.Left;
                    srcY = disp.Top;
                    srcW = disp.Width;
                    srcH = disp.Height;
                }
                ok = BlitFromDesktop(srcX, srcY, srcW, srcH);
            }

            if (!ok || _dibBits == IntPtr.Zero)
            {
                _grid.HasValidFrame = false;
                return _grid;
            }

            ActiveBackendName = "Win32 Desktop StretchBlt";
            bool gdiChanged = ReadPixelsAndCheckChanged(!_grid.HasValidFrame);
            bool needsGdiAnalyze = gdiChanged || configChanged || !_grid.HasValidFrame;
            if (needsGdiAnalyze)
            {
                AnalyzeGridPixels(settings);
            }
            _grid.HasValidFrame = true;
            frameChanged = needsGdiAnalyze;
            return _grid;
        }
    }

    /// <summary>Desktop Color Eyedropper: samples the exact pixel color under the current mouse cursor.</summary>
    public static RgbColor SamplePixelAtCursor()
    {
        if (!GetCursorPos(out POINT pt)) return RgbColor.White;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return RgbColor.White;
        try
        {
            uint pixel = GetPixel(screenDc, pt.X, pt.Y);
            byte r = (byte)(pixel & 0xFF);
            byte g = (byte)((pixel >> 8) & 0xFF);
            byte b = (byte)((pixel >> 16) & 0xFF);
            return new RgbColor(r, g, b);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static void MapGridToStrip(SampledScreenGrid grid, DeviceCalibration cal, ScreenModeSettings settings, Span<RgbColor> leds)
    {
        if (!grid.HasValidFrame || leds.Length == 0) return;

        int n = leds.Length;
        int x0 = grid.ActiveLeft, x1 = Math.Max(x0, grid.ActiveRight);
        int y0 = grid.ActiveTop, y1 = Math.Max(y0, grid.ActiveBottom);
        int spanX = Math.Max(1, x1 - x0);
        int spanY = Math.Max(1, y1 - y0);
        int radiusX = Math.Max(1, spanX / 14);
        int radiusY = Math.Max(1, spanY / 10);

        if (!cal.UseManualEdgeCounts)
        {
            // Proportional 1 / 2 / 3 / 4 sides sampling matching DynamicLight lighting.rs (cached, zero per-frame alloc)
            var positions = DeviceCalibration.GetCachedStripPositions(n, cal.Sides, 16f / 9f);
            for (int i = 0; i < n; i++)
            {
                var (px, py) = positions[i];
                int cx = x0 + (int)Math.Round(px * spanX);
                int cy = y0 + (int)Math.Round(py * spanY);
                var sampled = SampleRectAvg(grid, cx - radiusX, cy - radiusY, cx + radiusX, cy + radiusY);
                leds[i] = AdjustSample(sampled, settings);
            }
            return;
        }

        // Manual edge count override
        int topN = Math.Max(0, cal.TopLeds);
        int rightN = Math.Max(0, cal.RightLeds);
        int bottomN = Math.Max(0, cal.BottomLeds);
        int leftN = Math.Max(0, cal.LeftLeds);
        if (topN + rightN + bottomN + leftN <= 0) topN = n;

        int depthX = Math.Max(2, spanX / 7);
        int depthY = Math.Max(2, spanY / 6);
        int idx = 0;
        for (int i = 0; i < leftN && idx < n; i++, idx++)
        {
            double t0 = 1.0 - (double)(i + 1) / Math.Max(1, leftN);
            double t1 = 1.0 - (double)i / Math.Max(1, leftN);
            leds[idx] = AdjustSample(SampleRectAvg(grid, x0, y0 + (int)(t0 * spanY), Math.Min(x1, x0 + depthX), y0 + (int)(t1 * spanY)), settings);
        }
        for (int i = 0; i < topN && idx < n; i++, idx++)
        {
            double t0 = (double)i / Math.Max(1, topN);
            double t1 = (double)(i + 1) / Math.Max(1, topN);
            leds[idx] = AdjustSample(SampleRectAvg(grid, x0 + (int)(t0 * spanX), y0, x0 + (int)(t1 * spanX), Math.Min(y1, y0 + depthY)), settings);
        }
        for (int i = 0; i < rightN && idx < n; i++, idx++)
        {
            double t0 = (double)i / Math.Max(1, rightN);
            double t1 = (double)(i + 1) / Math.Max(1, rightN);
            leds[idx] = AdjustSample(SampleRectAvg(grid, Math.Max(x0, x1 - depthX), y0 + (int)(t0 * spanY), x1, y0 + (int)(t1 * spanY)), settings);
        }
        for (int i = 0; i < bottomN && idx < n; i++, idx++)
        {
            double t0 = 1.0 - (double)(i + 1) / Math.Max(1, bottomN);
            double t1 = 1.0 - (double)i / Math.Max(1, bottomN);
            leds[idx] = AdjustSample(SampleRectAvg(grid, x0 + (int)(t0 * spanX), Math.Max(y0, y1 - depthY), x0 + (int)(t1 * spanX), y1), settings);
        }
        while (idx < n) leds[idx++] = AdjustSample(grid.DominantColor, settings);
    }

    public static RgbColor SampleForBle(SampledScreenGrid grid, BleSyncSamplingMode mode, ScreenModeSettings settings, RgbColor? syncGroupAverage = null)
    {
        if (mode == BleSyncSamplingMode.ComplementaryMood)
        {
            var baseColor = syncGroupAverage ?? (grid.HasValidFrame ? AdjustSample(grid.DominantColor, settings) : RgbColor.Black);
            return LumenSync.Core.Engine.EffectRenderer.ComputeComplementaryAmbientTint(baseColor);
        }

        if (mode == BleSyncSamplingMode.SyncGroupAverage && syncGroupAverage.HasValue)
            return syncGroupAverage.Value;

        if (!grid.HasValidFrame) return RgbColor.Black;

        var raw = mode switch
        {
            BleSyncSamplingMode.BottomEdge => grid.BottomEdgeAvg,
            BleSyncSamplingMode.TopEdge => grid.TopEdgeAvg,
            BleSyncSamplingMode.LeftEdge => grid.LeftEdgeAvg,
            BleSyncSamplingMode.RightEdge => grid.RightEdgeAvg,
            _ => grid.DominantColor
        };
        return AdjustSample(raw, settings);
    }

    /// <summary>Extracts 5 representative editable palette swatches from a local image or the Windows wallpaper.</summary>
    public static async Task<List<string>> ExtractPaletteFromImageAsync(string filePath, int colorCount = 5)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new List<string>();

        var file = await StorageFile.GetFileFromPathAsync(filePath);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var transform = new BitmapTransform
        {
            ScaledWidth = 64,
            ScaledHeight = 36,
            InterpolationMode = BitmapInterpolationMode.Fant
        };

        var pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);

        byte[] bytes = pixelData.DetachPixelData();
        var samples = new List<RgbColor>(bytes.Length / 4);
        for (int i = 0; i + 3 < bytes.Length; i += 4)
        {
            var c = new RgbColor(bytes[i + 2], bytes[i + 1], bytes[i]);
            if (c.PerceivedLuminance() > 0.06) samples.Add(c);
        }

        if (samples.Count == 0) return new List<string> { "#3B82F6", "#14B8A6", "#F59E0B" };

        // Deterministic k-means quantization (8 iterations)
        int k = Math.Clamp(colorCount, 2, Math.Min(8, samples.Count));
        var centroids = new (double R, double G, double B)[k];
        for (int i = 0; i < k; i++)
        {
            var s = samples[i * samples.Count / k];
            centroids[i] = (s.R, s.G, s.B);
        }

        for (int iter = 0; iter < 8; iter++)
        {
            var sumR = new double[k]; var sumG = new double[k]; var sumB = new double[k]; var cnt = new int[k];
            foreach (var p in samples)
            {
                int best = 0; double bestDist = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double dr = p.R - centroids[c].R, dg = p.G - centroids[c].G, db = p.B - centroids[c].B;
                    double d = dr * dr + dg * dg + db * db;
                    if (d < bestDist) { bestDist = d; best = c; }
                }
                sumR[best] += p.R; sumG[best] += p.G; sumB[best] += p.B; cnt[best]++;
            }
            for (int c = 0; c < k; c++)
            {
                if (cnt[c] > 0) centroids[c] = (sumR[c] / cnt[c], sumG[c] / cnt[c], sumB[c] / cnt[c]);
            }
        }

        return centroids
            .Select(c => new RgbColor((byte)Math.Clamp(c.R, 0, 255), (byte)Math.Clamp(c.G, 0, 255), (byte)Math.Clamp(c.B, 0, 255)).ToHex())
            .Distinct()
            .ToList();
    }

    public static string? GetWindowsWallpaperPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var path = key?.GetValue("WallPaper") as string;
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    private void EnsureSurface()
    {
        if (_memDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero) return;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screenDc);

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = SampledScreenGrid.GridW,
                biHeight = -SampledScreenGrid.GridH, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
        _oldBitmap = SelectObject(_memDc, _dibBitmap);
        SetStretchBltMode(_memDc, COLORONCOLOR);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private bool BlitFromDesktop(int srcX, int srcY, int srcW, int srcH)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try
        {
            return StretchBlt(
                _memDc, 0, 0, SampledScreenGrid.GridW, SampledScreenGrid.GridH,
                screenDc, srcX, srcY, srcW, srcH,
                SRCCOPY | CAPTUREBLT);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private unsafe bool ReadPixelsAndCheckChanged(bool forceChanged)
    {
        byte* ptr = (byte*)_dibBits;
        int total = SampledScreenGrid.GridW * SampledScreenGrid.GridH;
        var pixels = _grid.Pixels;
        bool anyDiff = forceChanged;
        for (int i = 0; i < total; i++)
        {
            byte b = ptr[i * 4 + 0];
            byte g = ptr[i * 4 + 1];
            byte r = ptr[i * 4 + 2];
            var col = new RgbColor(r, g, b);
            ref var slot = ref pixels[i];
            if (!anyDiff &&
                (Math.Abs(slot.R - col.R) > 1 ||
                 Math.Abs(slot.G - col.G) > 1 ||
                 Math.Abs(slot.B - col.B) > 1))
            {
                anyDiff = true;
            }
            slot = col;
        }
        return anyDiff;
    }

    private void AnalyzeGridPixels(ScreenModeSettings settings)
    {

        int top = 0, bottom = SampledScreenGrid.GridH - 1;
        int left = 0, right = SampledScreenGrid.GridW - 1;

        if (settings.BlackBarDetection)
        {
            int thr = Math.Clamp(settings.BlackBarThreshold, 4, 48);
            int maxTrimY = SampledScreenGrid.GridH / 4;
            int maxTrimX = SampledScreenGrid.GridW / 4;

            while (top < maxTrimY && IsRowDark(top, thr)) top++;
            while (bottom > SampledScreenGrid.GridH - 1 - maxTrimY && IsRowDark(bottom, thr)) bottom--;
            while (left < maxTrimX && IsColDark(left, top, bottom, thr)) left++;
            while (right > SampledScreenGrid.GridW - 1 - maxTrimX && IsColDark(right, top, bottom, thr)) right--;
        }

        _grid.ActiveTop = top;
        _grid.ActiveBottom = bottom;
        _grid.ActiveLeft = left;
        _grid.ActiveRight = right;

        // Weighted dominant color using fast integer math (favors saturated colors slightly for vivid ambient sync)
        // weight = 90 + (maxC - minC) ~ 0.35..1.35 * 255
        ReadOnlySpan<RgbColor> pixels = _grid.Pixels;
        long wr = 0, wg = 0, wb = 0, wTotal = 0;
        for (int y = top; y <= bottom; y++)
        {
            int row = y * SampledScreenGrid.GridW;
            for (int x = left; x <= right; x++)
            {
                var p = pixels[row + x];
                int maxC = p.R >= p.G ? (p.R >= p.B ? p.R : p.B) : (p.G >= p.B ? p.G : p.B);
                int minC = p.R <= p.G ? (p.R <= p.B ? p.R : p.B) : (p.G <= p.B ? p.G : p.B);
                int satWeight = 90 + (maxC - minC);
                wr += (long)p.R * satWeight;
                wg += (long)p.G * satWeight;
                wb += (long)p.B * satWeight;
                wTotal += satWeight;
            }
        }
        _grid.DominantColor = wTotal > 0
            ? new RgbColor((byte)(wr / wTotal), (byte)(wg / wTotal), (byte)(wb / wTotal))
            : RgbColor.Black;

        int dy = Math.Max(2, (bottom - top) / 5);
        int dx = Math.Max(2, (right - left) / 6);
        _grid.TopEdgeAvg = SampleRectAvg(_grid, left, top, right, Math.Min(bottom, top + dy));
        _grid.BottomEdgeAvg = SampleRectAvg(_grid, left, Math.Max(top, bottom - dy), right, bottom);
        _grid.LeftEdgeAvg = SampleRectAvg(_grid, left, top, Math.Min(right, left + dx), bottom);
        _grid.RightEdgeAvg = SampleRectAvg(_grid, Math.Max(left, right - dx), top, right, bottom);
    }

    private bool IsRowDark(int y, int threshold)
    {
        ReadOnlySpan<RgbColor> row = _grid.Pixels.AsSpan(y * SampledScreenGrid.GridW, SampledScreenGrid.GridW);
        for (int x = 0; x < row.Length; x++)
        {
            var p = row[x];
            if (p.R > threshold || p.G > threshold || p.B > threshold) return false;
        }
        return true;
    }

    private bool IsColDark(int x, int y0, int y1, int threshold)
    {
        ReadOnlySpan<RgbColor> pixels = _grid.Pixels;
        for (int y = y0; y <= y1; y++)
        {
            var p = pixels[y * SampledScreenGrid.GridW + x];
            if (p.R > threshold || p.G > threshold || p.B > threshold) return false;
        }
        return true;
    }

    private static RgbColor SampleRectAvg(SampledScreenGrid grid, int x0, int y0, int x1, int y1)
    {
        x0 = Math.Clamp(x0, 0, SampledScreenGrid.GridW - 1);
        x1 = Math.Clamp(x1, x0, SampledScreenGrid.GridW - 1);
        y0 = Math.Clamp(y0, 0, SampledScreenGrid.GridH - 1);
        y1 = Math.Clamp(y1, y0, SampledScreenGrid.GridH - 1);

        ReadOnlySpan<RgbColor> pixels = grid.Pixels;
        long r = 0, g = 0, b = 0, cnt = 0;
        for (int y = y0; y <= y1; y++)
        {
            int row = y * SampledScreenGrid.GridW;
            for (int x = x0; x <= x1; x++)
            {
                var p = pixels[row + x];
                r += p.R; g += p.G; b += p.B; cnt++;
            }
        }
        return cnt > 0 ? new RgbColor((byte)(r / cnt), (byte)(g / cnt), (byte)(b / cnt)) : RgbColor.Black;
    }

    private static RgbColor AdjustSample(RgbColor c, ScreenModeSettings s)
    {
        bool hasSatAdjust = Math.Abs(s.Saturation - 1.0) > 1e-3;
        double gamma = Math.Clamp(s.Gamma, 0.4, 3.0);
        bool hasGamma = Math.Abs(gamma - 1.0) > 1e-3;
        bool hasBalance = Math.Abs(s.BalanceR - 1.0) > 1e-3 || Math.Abs(s.BalanceG - 1.0) > 1e-3 || Math.Abs(s.BalanceB - 1.0) > 1e-3;

        if (!hasSatAdjust && !hasGamma && !hasBalance)
            return c;

        RgbColor boosted = hasSatAdjust ? c.ScaleSaturation(s.Saturation) : c;

        if (!hasGamma && !hasBalance)
            return boosted;

        double[] gammaLut = GetGammaLut(gamma);
        double r = gammaLut[boosted.R] * s.BalanceR;
        double g = gammaLut[boosted.G] * s.BalanceG;
        double b = gammaLut[boosted.B] * s.BalanceB;

        return new RgbColor(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }

    private static double[] GetGammaLut(double gamma)
    {
        var entry = s_gammaLut;
        if (entry is not null && entry.Gamma == gamma)
            return entry.Values;

        var values = new double[256];
        for (int i = 0; i < 256; i++)
        {
            values[i] = Math.Pow(i / 255.0, gamma);
        }
        s_gammaLut = new GammaLutEntry(gamma, values);
        return values;
    }

    private void ReleaseGdiSurfaceUnsafe()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
            if (_dibBitmap != IntPtr.Zero) DeleteObject(_dibBitmap);
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
            _oldBitmap = IntPtr.Zero;
            _dibBitmap = IntPtr.Zero;
            _dibBits = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_captureLock)
        {
            if (_disposed) return;
            _disposed = true;
            _dxgi.Dispose();
            ReleaseGdiSurfaceUnsafe();
        }
    }

    #region Win32 GDI & Monitor P/Invoke
    private const int COLORONCOLOR = 3;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const int DWMWA_CLOAKED = 14;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    #endregion
}
