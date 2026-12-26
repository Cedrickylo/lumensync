using System.Runtime;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LumenSync.Hardware.System;

/// <summary>
/// Manages Windows Efficiency Mode (EcoQoS), working-set memory trimming, battery status,
/// user-level startup registration, and native dark theme detection.
/// </summary>
public static partial class PowerEfficiencyManager
{
    private const int ProcessPowerThrottling = 4; // Win32 PROCESS_INFORMATION_CLASS::ProcessPowerThrottling = 4
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint IDLE_PRIORITY_CLASS = 0x00000040;
    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    public static bool IsEcoQosActive { get; private set; }

    /// <summary>
    /// Enables or disables Windows Efficiency Mode (EcoQoS).
    /// Set dropPriorityToIdle=true only when the UI window is hidden in tray AND no lights are connected.
    /// </summary>
    public static bool SetEfficiencyMode(bool enable, bool dropPriorityToIdle = false)
    {
        try
        {
            IntPtr hProcess = GetCurrentProcess();
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
            };

            bool ok = SetProcessInformation(
                hProcess,
                ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());

            // Set IDLE priority class only when fully backgrounded + disconnected so active UI never stutters
            SetPriorityClass(hProcess, enable && dropPriorityToIdle ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);

            IsEcoQosActive = enable && ok;
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public static void TrimWorkingSet(bool compactLoh = false)
    {
        try
        {
            if (compactLoh)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            else
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            }
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch
        {
            // Non-critical optimization
        }
    }

    public static bool IsOnBatteryPower()
    {
        if (GetSystemPowerStatus(out var status))
        {
            return status.ACLineStatus == 0;
        }
        return false;
    }

    public static bool IsSystemAppsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val == 0;
        }
        catch { }
        return true;
    }

    public static bool IsSystemTaskbarDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int val)
                return val == 0;
        }
        catch { }
        return true;
    }

    public static void SetStartWithWindows(bool enable, string executablePath, bool startMinimized)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            const string valueName = "LumenSync";
            if (enable)
            {
                string args = startMinimized ? " --minimized" : "";
                key.SetValue(valueName, $"\"{executablePath}\"{args}");
            }
            else
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    /// <summary>Applies Win32 native dark-mode styling to titlebar / popup menus via uxtheme ordinals #135/#136.</summary>
    public static void ApplyNativeWin32Theme(bool isDark, IntPtr hwnd = default)
    {
        try
        {
            SetPreferredAppMode(isDark ? PreferredAppMode.ForceDark : PreferredAppMode.ForceLight);
            if (hwnd != IntPtr.Zero)
            {
                AllowDarkModeForWindow(hwnd, isDark);
                int darkAttr = isDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkAttr, sizeof(int));
            }
            FlushMenuThemes();
        }
        catch
        {
            // Safe fallback on unsupported Windows builds
        }
    }

    private enum PreferredAppMode
    {
        Default = 0,
        AllowDark = 1,
        ForceDark = 2,
        ForceLight = 3
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [LibraryImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static partial int SetPreferredAppMode(PreferredAppMode preferredAppMode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static partial void FlushMenuThemes();

    [LibraryImport("uxtheme.dll", EntryPoint = "#133", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowDarkModeForWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool allow);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
