using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Devices.Sensors;

namespace LumenSync.Hardware.Sensors;

/// <summary>
/// Provides Windows Ambient Light Sensor (ALS) lux readings and active foreground process name detection.
/// </summary>
public sealed partial class AmbientAndAppWatcher
{
    private LightSensor? _lightSensor;
    private bool _probed;

    public bool HasHardwareLightSensor
    {
        get { EnsureProbed(); return _lightSensor is not null; }
    }

    private void EnsureProbed()
    {
        if (_probed) return;
        _probed = true;
        try { _lightSensor = LightSensor.GetDefault(); }
        catch { _lightSensor = null; }
    }

    public double? TryReadHardwareLux()
    {
        EnsureProbed();
        try
        {
            var reading = _lightSensor?.GetCurrentReading();
            return reading?.IlluminanceInLux;
        }
        catch { return null; }
    }

    public static string? GetForegroundProcessName()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
