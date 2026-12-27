using System.Runtime.InteropServices;
using Windows.Devices.Sensors;

namespace LumenSync.Hardware.Sensors;

/// <summary>
/// Provides Windows Ambient Light Sensor (ALS) lux readings and fast, low-overhead
/// Win32 process name resolution for foreground / launched windows.
/// </summary>
public sealed partial class AmbientAndAppWatcher
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static IntPtr s_cachedHwnd;
    private static uint s_cachedPid;
    private static string? s_cachedProcName;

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
        => GetProcessNameForWindow(GetForegroundWindow());

    /// <summary>
    /// Fast, zero-Process-object Win32 process name lookup using PROCESS_QUERY_LIMITED_INFORMATION
    /// + QueryFullProcessImageNameW (works even for elevated games without admin rights).
    /// </summary>
    public static unsafe string? GetProcessNameForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;

        if (hwnd == s_cachedHwnd && pid == s_cachedPid && s_cachedProcName is not null)
        {
            return s_cachedProcName;
        }

        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;

        try
        {
            char* buf = stackalloc char[260];
            uint size = 260;
            if (!QueryFullProcessImageNameW(hProc, 0, buf, ref size) || size == 0)
                return null;

            ReadOnlySpan<char> fullPath = new(buf, (int)size);
            ReadOnlySpan<char> fileName = Path.GetFileNameWithoutExtension(fullPath);
            if (fileName.IsEmpty) return null;

            string name = fileName.ToString();
            s_cachedHwnd = hwnd;
            s_cachedPid = pid;
            s_cachedProcName = name;
            return name;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, char* lpExeName, ref uint lpdwSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
