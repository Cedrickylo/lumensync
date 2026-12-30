using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using LumenSync.Core.Engine;
using Microsoft.Win32;
using Windows.System.Power;

namespace LumenSync.Hardware.System;

/// <summary>
/// Manages Windows Efficiency Mode (EcoQoS), working-set memory trimming, battery &amp;
/// Windows 11 24H2+ Energy Saver detection, user-level startup registration, and native dark theme detection.
/// </summary>
public static partial class PowerEfficiencyManager
{
    private const int ProcessPowerThrottling = 4; // Win32 PROCESS_INFORMATION_CLASS::ProcessPowerThrottling = 4
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;
    private const uint IDLE_PRIORITY_CLASS = 0x00000040;
    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_POWERSETTINGCHANGE = 0x8013;

    // Windows 11 24H2+ 3-state Energy Saver (0 = Off, 1 = Standard, 2 = High Savings)
    public static readonly Guid GuidEnergySaverStatus = new("550E8400-E29B-41D4-A716-446655440000");
    // Windows 10 / Windows 11 <=23H2 legacy Battery Saver (0 = Off, 1 = On)
    public static readonly Guid GuidPowerSavingStatus = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint DeviceNotifyCallbackRoutine(IntPtr context, uint type, IntPtr setting);

    // Static delegate roots so the GC never collects native callbacks while registered
    private static readonly DeviceNotifyCallbackRoutine s_energySaverCallback = OnEnergySaverSettingCallback;
    private static readonly DeviceNotifyCallbackRoutine s_powerSavingCallback = OnPowerSavingSettingCallback;
    private static readonly global::System.Threading.Lock s_monitorLock = new();
    private static readonly ManualResetEventSlim s_initialEnergySaverEvent = new(false);

    private static IntPtr s_energySaverRegHandle;
    private static IntPtr s_powerSavingRegHandle;
    private static volatile bool s_monitoringStarted;
    private static volatile bool s_winRtSubscribed;
    private static volatile int s_energySaverSettingValue;
    private static volatile int s_powerSavingSettingValue;
    private static volatile bool s_lastEffectiveEnergySaver;

    private static long s_lastBatteryCheckTicks;
    private static bool s_cachedOnBattery;
    private static byte s_cachedSystemStatusFlag;

    public static bool IsEcoQosActive { get; private set; }

    /// <summary>
    /// Raised whenever the effective Energy Saver state changes (on a background/callback thread).
    /// UI callers should marshal to their DispatcherQueue.
    /// </summary>
    public static event Action<bool>? EnergySaverChanged;

    /// <summary>
    /// Starts Win32 PowerSettingRegisterNotification monitoring for both Windows 11 24H2+
    /// GUID_ENERGY_SAVER_STATUS and legacy GUID_POWER_SAVING_STATUS, plus WinRT PowerManager fallback.
    /// Waits briefly for the initial GUID_ENERGY_SAVER_STATUS callback so startup immediately reflects live state.
    /// </summary>
    public static void StartEnergySaverMonitoring(int initialWaitMs = 150)
    {
        lock (s_monitorLock)
        {
            if (s_monitoringStarted) return;
            s_monitoringStarted = true;
            s_initialEnergySaverEvent.Reset();

            try
            {
                Guid esGuid = GuidEnergySaverStatus;
                var esParams = new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
                {
                    Callback = Marshal.GetFunctionPointerForDelegate(s_energySaverCallback),
                    Context = IntPtr.Zero
                };
                if (PowerSettingRegisterNotification(ref esGuid, DEVICE_NOTIFY_CALLBACK, ref esParams, out IntPtr esHandle) == 0)
                {
                    s_energySaverRegHandle = esHandle;
                }
            }
            catch { }

            try
            {
                Guid psGuid = GuidPowerSavingStatus;
                var psParams = new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
                {
                    Callback = Marshal.GetFunctionPointerForDelegate(s_powerSavingCallback),
                    Context = IntPtr.Zero
                };
                if (PowerSettingRegisterNotification(ref psGuid, DEVICE_NOTIFY_CALLBACK, ref psParams, out IntPtr psHandle) == 0)
                {
                    s_powerSavingRegHandle = psHandle;
                }
            }
            catch { }

            try
            {
                PowerManager.EnergySaverStatusChanged += OnWinRtEnergySaverStatusChanged;
                s_winRtSubscribed = true;
            }
            catch { }
        }

        // Wait briefly for the initial GUID_ENERGY_SAVER_STATUS callback fired immediately by Windows on registration
        if (s_energySaverRegHandle != IntPtr.Zero && initialWaitMs > 0)
        {
            try { s_initialEnergySaverEvent.Wait(initialWaitMs); } catch { }
        }

        InvalidatePowerStatusCache();
        s_lastEffectiveEnergySaver = IsEnergySaverActive();
    }

    public static void StopEnergySaverMonitoring()
    {
        lock (s_monitorLock)
        {
            if (!s_monitoringStarted) return;
            s_monitoringStarted = false;

            if (s_winRtSubscribed)
            {
                try { PowerManager.EnergySaverStatusChanged -= OnWinRtEnergySaverStatusChanged; } catch { }
                s_winRtSubscribed = false;
            }

            if (s_energySaverRegHandle != IntPtr.Zero)
            {
                try { PowerSettingUnregisterNotification(s_energySaverRegHandle); } catch { }
                s_energySaverRegHandle = IntPtr.Zero;
            }

            if (s_powerSavingRegHandle != IntPtr.Zero)
            {
                try { PowerSettingUnregisterNotification(s_powerSavingRegHandle); } catch { }
                s_powerSavingRegHandle = IntPtr.Zero;
            }
        }
    }

    private static uint OnEnergySaverSettingCallback(IntPtr context, uint type, IntPtr setting)
    {
        if (type == PBT_POWERSETTINGCHANGE && setting != IntPtr.Zero)
        {
            try
            {
                uint val = ReadPowerSettingDword(setting);
                s_energySaverSettingValue = unchecked((int)val);
                s_initialEnergySaverEvent.Set();
                NotifyEnergySaverStateChangedIfNeeded();
            }
            catch { }
        }
        return 0;
    }

    private static uint OnPowerSavingSettingCallback(IntPtr context, uint type, IntPtr setting)
    {
        if (type == PBT_POWERSETTINGCHANGE && setting != IntPtr.Zero)
        {
            try
            {
                uint val = ReadPowerSettingDword(setting);
                s_powerSavingSettingValue = unchecked((int)val);
                NotifyEnergySaverStateChangedIfNeeded();
            }
            catch { }
        }
        return 0;
    }

    private static void OnWinRtEnergySaverStatusChanged(object? sender, object e)
    {
        NotifyEnergySaverStateChangedIfNeeded();
    }

    private static uint ReadPowerSettingDword(IntPtr settingPtr)
    {
        // POWERBROADCAST_SETTING layout: Guid (16 bytes) + DWORD DataLength (4 bytes) + UCHAR Data[1...]
        uint dataLen = unchecked((uint)Marshal.ReadInt32(settingPtr, 16));
        return dataLen switch
        {
            >= 4 => unchecked((uint)Marshal.ReadInt32(settingPtr, 20)),
            >= 2 => unchecked((uint)(ushort)Marshal.ReadInt16(settingPtr, 20)),
            >= 1 => Marshal.ReadByte(settingPtr, 20),
            _ => 0u
        };
    }

    private static void NotifyEnergySaverStateChangedIfNeeded()
    {
        InvalidatePowerStatusCache();
        bool nowActive = IsEnergySaverActive();
        if (nowActive != s_lastEffectiveEnergySaver)
        {
            s_lastEffectiveEnergySaver = nowActive;
            try { EnergySaverChanged?.Invoke(nowActive); } catch { }
        }
    }

    /// <summary>
    /// Returns true if Windows 11 24H2+ Energy Saver (Standard or High Savings) or legacy Battery Saver is active.
    /// </summary>
    public static bool IsEnergySaverActive()
    {
        RefreshSystemPowerStatusIfStale();
        bool winRtOn = false;
        try
        {
            winRtOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
        }
        catch { }

        return PowerBudgetPolicy.IsEnergySaverActive(
            s_energySaverSettingValue,
            s_powerSavingSettingValue,
            winRtOn,
            s_cachedSystemStatusFlag);
    }

    /// <summary>
    /// Enables or disables Windows Efficiency Mode (EcoQoS).
    /// Set dropPriorityToIdle=true when hidden/disconnected or when Energy Saver is active.
    /// Set ignoreTimerResolution=true to also prevent timer resolution boosts in Energy Saver.
    /// </summary>
    public static bool SetEfficiencyMode(bool enable, bool dropPriorityToIdle = false, bool ignoreTimerResolution = false)
    {
        try
        {
            IntPtr hProcess = GetCurrentProcess();
            uint controlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
            uint stateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u;

            if (ignoreTimerResolution)
            {
                controlMask |= PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
                if (enable)
                {
                    stateMask |= PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
                }
            }

            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = controlMask,
                StateMask = stateMask
            };

            bool ok = SetProcessInformation(
                hProcess,
                ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());

            // Fallback for older Windows 10 builds that reject PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION
            if (!ok && ignoreTimerResolution)
            {
                state.ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                state.StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u;
                ok = SetProcessInformation(
                    hProcess,
                    ProcessPowerThrottling,
                    ref state,
                    (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            }

            // Set IDLE priority class when fully backgrounded + disconnected or in Energy Saver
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
            IntPtr hHeap = GetProcessHeap();
            if (hHeap != IntPtr.Zero) HeapCompact(hHeap, 0);
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch
        {
            // Non-critical optimization
        }
    }

    public static void InvalidatePowerStatusCache()
    {
        Volatile.Write(ref s_lastBatteryCheckTicks, 0);
    }

    public static bool IsOnBatteryPower()
    {
        RefreshSystemPowerStatusIfStale();
        return s_cachedOnBattery;
    }

    private static void RefreshSystemPowerStatusIfStale()
    {
        long now = Stopwatch.GetTimestamp();
        long last = Volatile.Read(ref s_lastBatteryCheckTicks);
        if (last != 0 && Stopwatch.GetElapsedTime(last, now).TotalSeconds < 5.0)
        {
            return;
        }

        if (GetSystemPowerStatus(out var status))
        {
            s_cachedOnBattery = status.ACLineStatus == 0;
            s_cachedSystemStatusFlag = status.SystemStatusFlag;
            Volatile.Write(ref s_lastBatteryCheckTicks, now);
        }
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

    public static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("EnableTransparency") is int val)
                return val != 0;
        }
        catch { }
        return true;
    }

    public static bool IsHighContrastActive()
    {
        try
        {
            var hc = new HIGHCONTRASTW { cbSize = (uint)Marshal.SizeOf<HIGHCONTRASTW>() };
            if (SystemParametersInfoW(SPI_GETHIGHCONTRAST, hc.cbSize, ref hc, 0))
            {
                return (hc.dwFlags & HCF_HIGHCONTRASTON) != 0;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Controls native Windows DWM open/close/minimize window transition animations for a window.
    /// Automatically honors the Windows "Animation effects" preference when enabled.
    /// </summary>
    public static void SetDwmTransitionsEnabled(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int forceDisabled = enabled ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref forceDisabled, sizeof(int));
        }
        catch { }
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

    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const uint SPI_GETHIGHCONTRAST = 0x0042;
    private const uint HCF_HIGHCONTRASTON = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct HIGHCONTRASTW
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr lpszDefaultScheme;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingRegisterNotification(
        ref Guid settingGuid,
        uint flags,
        ref DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS recipient,
        out IntPtr registrationHandle);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingUnregisterNotification(IntPtr registrationHandle);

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

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetProcessHeap();

    [LibraryImport("kernel32.dll")]
    private static partial nuint HeapCompact(IntPtr hHeap, uint dwFlags);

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

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoW(uint uiAction, uint uiParam, ref HIGHCONTRASTW pvParam, uint fWinIni);
}
