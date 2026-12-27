using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.Sensors;

/// <summary>
/// Zero-driver system telemetry sensors:
/// - Fullscreen / borderless game detector (for Game Mode auto-activation)
/// - CPU & RAM load percentages (for PC Load reactive lighting mode)
/// - External JSON lux file watcher (DynamicLight parity: {"lux":120,"timestamp":...} with exponential smoothing)
/// </summary>
public sealed partial class SystemTelemetryWatcher
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _hasCpuBaseline;
    private double _smoothedLux = 150.0;
    private bool _hasSmoothedLux;

    public double LastCpuPercent { get; private set; }
    public double LastRamPercent { get; private set; }

    public bool IsGameCurrentlyFocused(GameModeSettings settings, out string? detectedProcessName)
        => IsGameCurrentlyFocused(settings, GetForegroundWindow(), out detectedProcessName);

    public bool IsGameCurrentlyFocused(GameModeSettings settings, IntPtr foregroundHwnd, out string? detectedProcessName)
    {
        IntPtr hwnd = foregroundHwnd != IntPtr.Zero ? foregroundHwnd : GetForegroundWindow();
        string? proc = AmbientAndAppWatcher.GetProcessNameForWindow(hwnd);
        detectedProcessName = proc;
        if (settings.ActivationPolicy == GameModeActivationPolicy.ManualOnly)
            return false;

        if (!string.IsNullOrWhiteSpace(proc) &&
            settings.WhitelistedProcesses.Any(p => p.Equals(proc, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (settings.ActivationPolicy == GameModeActivationPolicy.WhitelistOnly)
            return false;

        // Check Windows Shell D3D/fullscreen notification state
        if (SHQueryUserNotificationState(out int state) == 0)
        {
            // QUNS_RUNNING_D3D_FULL_SCREEN (3)
            if (state == 3) return true;
        }

        // Check borderless fullscreen window covering entire monitor (excluding Explorer/Shell/Desktop/Browser)
        if (hwnd == IntPtr.Zero) return false;
        if (IsKnownNonGameShell(detectedProcessName)) return false;

        if (GetWindowRect(hwnd, out RECT wr))
        {
            IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
            {
                bool coversMonitor = wr.Left <= mi.rcMonitor.Left && wr.Top <= mi.rcMonitor.Top &&
                                     wr.Right >= mi.rcMonitor.Right && wr.Bottom >= mi.rcMonitor.Bottom;
                uint style = (uint)GetWindowLongW(hwnd, GWL_STYLE);
                bool borderless = (style & WS_CAPTION) == 0;
                if (coversMonitor && borderless) return true;
            }
        }
        return false;
    }

    public static bool IsPotentialGameProcess(string? proc) => !IsKnownNonGameShell(proc);

    public (double CpuPercent, double RamPercent) SampleSystemLoad()
    {
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            ulong uIdle = (ulong)idle, uKernel = (ulong)kernel, uUser = (ulong)user;
            if (_hasCpuBaseline)
            {
                ulong dIdle = uIdle - _prevIdle;
                ulong dTotal = (uKernel - _prevKernel) + (uUser - _prevUser);
                if (dTotal > 0)
                {
                    LastCpuPercent = Math.Clamp((1.0 - (double)dIdle / dTotal) * 100.0, 0, 100);
                }
            }
            _prevIdle = uIdle; _prevKernel = uKernel; _prevUser = uUser;
            _hasCpuBaseline = true;
        }

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            LastRamPercent = Math.Clamp(mem.dwMemoryLoad, 0, 100);
        }

        return (LastCpuPercent, LastRamPercent);
    }

    /// <summary>
    /// Reads DynamicLight-compatible external lux JSON (<= 1 KiB, max 30s stale, <= 5s future) and applies exponential smoothing.
    /// </summary>
    public double? TryReadExternalLuxFile(AmbientSensorSettings settings, double deltaSeconds)
    {
        string path = SettingsStore.ExternalLuxFilePath;
        if (!File.Exists(path)) return null;

        try
        {
            var fi = new FileInfo(path);
            if (fi.Length == 0 || fi.Length > 1024) return null;

            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (!root.TryGetProperty("lux", out var luxEl) || !root.TryGetProperty("timestamp", out var tsEl))
                return null;

            double lux = luxEl.GetDouble();
            long unixSec = tsEl.GetInt64();
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (double.IsNaN(lux) || lux < 0 || lux > 100000) return null;
            if (nowSec - unixSec > 30 || unixSec - nowSec > 5) return null;

            return ApplyExponentialSmoothing(lux, settings.SmoothingSeconds, deltaSeconds);
        }
        catch { return null; }
    }

    public double ApplyExponentialSmoothing(double targetLux, int timeConstantSec, double deltaSeconds)
    {
        if (!_hasSmoothedLux)
        {
            _smoothedLux = targetLux;
            _hasSmoothedLux = true;
            return _smoothedLux;
        }
        double tau = Math.Clamp(timeConstantSec, 1, 120);
        double alpha = 1.0 - Math.Exp(-Math.Clamp(deltaSeconds, 0.05, 5.0) / tau);
        _smoothedLux += (targetLux - _smoothedLux) * alpha;
        return _smoothedLux;
    }

    private static readonly FrozenSet<string> KnownNonGameShells = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "explorer",
        "LumenSync",
        "chrome",
        "msedge",
        "firefox",
        "Code",
        "WindowsTerminal",
        "ApplicationFrameHost",
        "ShellExperienceHost");

    private static bool IsKnownNonGameShell(string? proc) =>
        string.IsNullOrWhiteSpace(proc) || KnownNonGameShells.Contains(proc);

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int GWL_STYLE = -16;
    private const uint WS_CAPTION = 0x00C00000;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int pquns);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(IntPtr hWnd, int nIndex);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
