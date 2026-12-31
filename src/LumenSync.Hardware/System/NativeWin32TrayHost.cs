using System.Runtime.InteropServices;
using LumenSync.Core.Icons;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.System;

public sealed class TrayMenuContext
{
    public string StatusHeader { get; init; } = "LumenSync · Offline";
    public bool AnyLightConnected { get; init; }
    public bool AnyLightOn { get; init; }
    public bool EcoQosActive { get; init; }
    public bool GameModeActive { get; init; }
    public LightingMode ActiveMode { get; init; }
    public IReadOnlyList<ScenePreset> Scenes { get; init; } = Array.Empty<ScenePreset>();
    public bool QuickControlsEnabled { get; init; } = true;
    public string? AvailableUpdateVersion { get; init; }
}

/// <summary>
/// Pure native Win32 system tray icon + dark-mode Win32 popup menu + USB hot-plug (WM_DEVICECHANGE)
/// + sleep/wake (WM_POWERBROADCAST) + lock/unlock (WTS) + global hotkeys (WM_HOTKEY).
/// </summary>
public sealed class NativeWin32TrayHost : IDisposable
{
    private const int WM_APP_TRAY = 0x8001;
    public const int WM_APP_SHOW_WINDOW = 0x8002;
    private const int WM_APP_SET_HOOKS = 0x8003;
    private const int WM_APP_SYNC_HOTKEYS = 0x8004;
    private const int WM_APP_REFRESH_THEME = 0x8005;
    public const int WM_APP_QUICK_DEACTIVATED = 0x8006;
    private const int WM_APP_SHOW_UPDATE_BALLOON = 0x8007;
    private const int NIN_BALLOONUSERCLICK = 0x0405;
    public const string TrayWindowTitle = "LumenSync Tray Host";
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_TIMECHANGE = 0x001E;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WM_HOTKEY = 0x0312;
    private const int WM_TIMER = 0x0113;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const nuint TIMER_TRAY_SINGLE_CLICK = 1;

    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    private const int HSHELL_WINDOWCREATED = 1;
    private const int HSHELL_WINDOWDESTROYED = 2;
    private const int HSHELL_WINDOWACTIVATED = 4;
    private const int HSHELL_RUDEAPPACTIVATED = 0x8004;
    private const int WTS_SESSION_LOCK = 0x7;
    private const int WTS_SESSION_UNLOCK = 0x8;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const uint DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;
    private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

    private const uint CMD_OPEN = 1001;
    private const uint CMD_QUICK_CONTROLS = 1002;
    private const uint CMD_TOGGLE_POWER = 1003;
    private const uint CMD_SCAN_DEVICES = 1004;
    private const uint CMD_QUIT = 1005;
    private const uint CMD_TOGGLE_GAMEMODE = 1006;
    private const uint CMD_UPDATE_AVAILABLE = 1007;
    private const uint CMD_MODE_BASE = 2000;
    private const uint CMD_SCENE_BASE = 3000;

    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private static readonly Guid GUID_DEVINTERFACE_HID = new("4D1E55B2-F16F-11CF-88CB-001111000030");
    private IntPtr _displayPowerNotifyHandle;
    private IntPtr _energySaverPowerNotifyHandle;
    private IntPtr _powerSavingPowerNotifyHandle;
    private IntPtr _hidDeviceNotifyHandle;

    private readonly string _iconDir;
    private readonly WndProcDelegate _wndProcDelegate;
    private readonly WinEventDelegate _winEventDelegate;
    private readonly Dictionary<int, string> _hotkeyToSceneId = new();
    private readonly global::System.Threading.Lock _hotkeySyncLock = new();
    private readonly global::System.Threading.Lock _balloonLock = new();
    private List<ScenePreset>? _pendingHotkeyScenes;
    private (string Title, string Body)? _pendingBalloon;
    private AppThemePreference _pendingThemePref = AppThemePreference.System;
    private uint _ownerThreadId;
    private IntPtr _hwnd;
    private uint _taskbarCreatedMsg;
    private uint _shellHookMsg;
    private IntPtr _foregroundWinEventHook;
    private bool _shellHookRegistered;
    private bool _appHooksRequested;
    private IntPtr _activeIconDark, _activeIconLight;
    private IntPtr _standbyIconDark, _standbyIconLight;
    private IntPtr _discIconDark, _discIconLight;
    private TrayVisualState _currentState = TrayVisualState.Disconnected;
    private string _currentTooltip = "LumenSync · Offline · Sleeping";
    private bool _iconAdded;
    private bool _pendingSingleClick;
    private bool _suppressNextLButtonUp;
    private bool _suppressClickForQuickDismiss;
    private long _lastLButtonDownMs;
    private long _lastQuickDeactivatedMs;
    private volatile bool _quickControlsEnabled = true;
    private bool _disposed;

    public Func<TrayMenuContext>? MenuContextProvider { get; set; }
    public event Action? OpenRequested;
    public event Action? UpdateNotificationClicked;
    public event Action? UpdateMenuRequested;
    public event Action? QuickControlsRequested;
    public event Action? QuickControlsToggleRequested;
    public event Action? ToggleAllPowerRequested;
    public event Action? ToggleGameModeRequested;
    public event Action? ScanDevicesRequested;
    public event Action<LightingMode>? ModeSelected;
    public event Action<string>? SceneSelected;
    public event Action? QuitRequested;
    public event Action? UsbDevicesChanged;
    public event Action<bool>? SystemThemeChanged; // true = dark
    public event Action<bool>? SleepChanged;       // true = sleeping
    public event Action<bool>? LockChanged;        // true = locked
    public event Action<bool>? DisplaySleepChanged; // true = display off
    public event Action? PowerStatusChanged;
    public event Action? SystemTimeChanged;
    /// <summary>OS event-driven foreground / launched window notification (hwnd, isLaunchOrRudeFullscreen).</summary>
    public event Action<IntPtr, bool>? ForegroundOrAppEvent;

    public NativeWin32TrayHost(string iconDirectory)
    {
        _iconDir = iconDirectory;
        _ownerThreadId = GetCurrentThreadId();
        _wndProcDelegate = WndProc;
        _winEventDelegate = OnWinEventProc;
        ProceduralIconFactory.EnsureIconFiles(_iconDir);
        LoadStateIcons();
        CreateMessageWindow();
        AddTrayIcon();
    }

    /// <summary>
    /// Enables or disables OS event-driven foreground/launch hooks (zero background polling).
    /// Thread-safe: marshals hook installation/removal to the Win32 message-loop thread.
    /// </summary>
    public void SetAppEventMonitoringEnabled(bool enable)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (_appHooksRequested == enable) return;
        _appHooksRequested = enable;
        PostMessageW(_hwnd, WM_APP_SET_HOOKS, enable ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero);
    }

    public void SetQuickControlsEnabled(bool enabled) => _quickControlsEnabled = enabled;

    public IntPtr WindowHandle => _hwnd;

    public void UpdateVisualState(TrayVisualState state, string tooltip)
    {
        _currentState = state;
        _currentTooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        UpdateTrayIcon();
    }

    /// <summary>
    /// Displays a native Windows 10/11 Action Center notification via the tray icon (<c>NIF_INFO</c>).
    /// Clicking the notification fires <see cref="UpdateNotificationClicked"/>. Thread-safe.
    /// </summary>
    public void ShowUpdateNotification(string title, string body)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        string safeTitle = title.Length > 63 ? title[..63] : title;
        string safeBody = body.Length > 255 ? body[..255] : body;

        if (GetCurrentThreadId() != _ownerThreadId)
        {
            lock (_balloonLock) _pendingBalloon = (safeTitle, safeBody);
            PostMessageW(_hwnd, WM_APP_SHOW_UPDATE_BALLOON, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        ShowBalloonOnMessageThread(safeTitle, safeBody);
    }

    private void ShowBalloonOnMessageThread(string title, string body)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (!_iconAdded) AddTrayIcon();
        var nid = BuildNotifyIconData();
        nid.uFlags |= NIF_INFO;
        nid.szInfoTitle = title;
        nid.szInfo = body;
        nid.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON;
        nid.hBalloonIcon = GetCurrentStateIcon();
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    public void RefreshNativeMenuTheme(AppThemePreference preference)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (GetCurrentThreadId() != _ownerThreadId)
        {
            _pendingThemePref = preference;
            PostMessageW(_hwnd, WM_APP_REFRESH_THEME, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        ApplyNativeMenuThemeOnMessageThread(preference);
    }

    private void ApplyNativeMenuThemeOnMessageThread(AppThemePreference preference)
    {
        bool dark = preference switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => PowerEfficiencyManager.IsSystemAppsDarkMode()
        };
        PowerEfficiencyManager.ApplyNativeWin32Theme(dark, _hwnd);
        UpdateTrayIcon();
    }

    public void SyncGlobalHotkeys(IEnumerable<ScenePreset> scenes)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        var snapshot = scenes.ToList();
        if (GetCurrentThreadId() != _ownerThreadId)
        {
            lock (_hotkeySyncLock) _pendingHotkeyScenes = snapshot;
            PostMessageW(_hwnd, WM_APP_SYNC_HOTKEYS, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        ApplyGlobalHotkeysOnMessageThread(snapshot);
    }

    private void ApplyGlobalHotkeysOnMessageThread(IEnumerable<ScenePreset> scenes)
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (int id in _hotkeyToSceneId.Keys)
        {
            UnregisterHotKey(_hwnd, id);
        }
        _hotkeyToSceneId.Clear();

        int nextId = 1;
        foreach (var scene in scenes)
        {
            if (string.IsNullOrWhiteSpace(scene.GlobalHotkey)) continue;
            if (TryParseHotkey(scene.GlobalHotkey, out uint mods, out uint vk))
            {
                if (RegisterHotKey(_hwnd, nextId, mods | 0x4000 /* MOD_NOREPEAT */, vk))
                {
                    _hotkeyToSceneId[nextId] = scene.Id;
                    nextId++;
                }
            }
        }
    }

    private void LoadStateIcons()
    {
        _activeIconDark = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-active-dark.ico"), 32);
        _activeIconLight = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-active-light.ico"), 32);
        _standbyIconDark = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-standby-dark.ico"), 32);
        _standbyIconLight = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-standby-light.ico"), 32);
        _discIconDark = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-disconnected-dark.ico"), 32);
        _discIconLight = ProceduralIconFactory.LoadIconFromFile(Path.Combine(_iconDir, "tray-disconnected-light.ico"), 32);
    }

    private IntPtr GetCurrentStateIcon()
    {
        bool darkTaskbar = PowerEfficiencyManager.IsSystemTaskbarDarkMode();
        return _currentState switch
        {
            TrayVisualState.ConnectedActive => darkTaskbar ? _activeIconDark : _activeIconLight,
            TrayVisualState.ConnectedStandby => darkTaskbar ? _standbyIconDark : _standbyIconLight,
            _ => darkTaskbar ? _discIconDark : _discIconLight
        };
    }

    private void CreateMessageWindow()
    {
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        _shellHookMsg = RegisterWindowMessageW("SHELLHOOK");
        string className = $"LumenSyncTrayHost_{Environment.ProcessId}";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        // Hidden tool window (receives WM_DEVICECHANGE, WM_POWERBROADCAST, WM_SETTINGCHANGE, TaskbarCreated without appearing in Alt+Tab)
        _hwnd = CreateWindowExW(
            0x00000080 /* WS_EX_TOOLWINDOW */, className, "LumenSync Tray Host",
            0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        PowerEfficiencyManager.ApplyNativeWin32Theme(PowerEfficiencyManager.IsSystemAppsDarkMode(), _hwnd);
        WTSRegisterSessionNotification(_hwnd, NOTIFY_FOR_THIS_SESSION);
        Guid dispGuid = GUID_CONSOLE_DISPLAY_STATE;
        _displayPowerNotifyHandle = RegisterPowerSettingNotification(_hwnd, ref dispGuid, 0);
        Guid esGuid = PowerEfficiencyManager.GuidEnergySaverStatus;
        _energySaverPowerNotifyHandle = RegisterPowerSettingNotification(_hwnd, ref esGuid, 0);
        Guid psGuid = PowerEfficiencyManager.GuidPowerSavingStatus;
        _powerSavingPowerNotifyHandle = RegisterPowerSettingNotification(_hwnd, ref psGuid, 0);

        // Subscribe directly to HID device arrival/removal so USB hot-plug resumes immediately
        var devFilter = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = (uint)Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_HID
        };
        _hidDeviceNotifyHandle = RegisterDeviceNotificationW(_hwnd, ref devFilter, DEVICE_NOTIFY_WINDOW_HANDLE);
    }

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = BuildNotifyIconData();
        _iconAdded = Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    private void UpdateTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = BuildNotifyIconData();
        if (_iconAdded)
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        else
            _iconAdded = Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    private NOTIFYICONDATAW BuildNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_APP_TRAY,
        hIcon = GetCurrentStateIcon(),
        szTip = _currentTooltip
    };

    private void ShowNativeContextMenu()
    {
        var ctx = MenuContextProvider?.Invoke() ?? new TrayMenuContext();

        IntPtr hMenu = CreatePopupMenu();
        IntPtr hScenesMenu = CreatePopupMenu();
        IntPtr hModesMenu = CreatePopupMenu();

        try
        {
            AppendMenuW(hMenu, MF_STRING | MF_DISABLED | MF_GRAYED, UIntPtr.Zero, ctx.StatusHeader);
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)CMD_OPEN, "Open LumenSync");
            SetMenuDefaultItem(hMenu, CMD_OPEN, false);
            if (!string.IsNullOrWhiteSpace(ctx.AvailableUpdateVersion))
            {
                AppendMenuW(hMenu, MF_STRING, (UIntPtr)CMD_UPDATE_AVAILABLE, $"Update Available (v{ctx.AvailableUpdateVersion})...");
            }
            if (ctx.QuickControlsEnabled)
            {
                AppendMenuW(hMenu, MF_STRING, (UIntPtr)CMD_QUICK_CONTROLS, "Quick Controls");
            }
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);

            string powerLabel = ctx.AnyLightOn ? "Turn All Lights Off" : "Turn All Lights On";
            uint powerFlags = ctx.AnyLightConnected ? MF_STRING : (MF_STRING | MF_DISABLED | MF_GRAYED);
            AppendMenuW(hMenu, powerFlags, (UIntPtr)CMD_TOGGLE_POWER, powerLabel);

            uint gmFlags = MF_STRING | (ctx.GameModeActive ? MF_CHECKED : 0u);
            AppendMenuW(hMenu, gmFlags, (UIntPtr)CMD_TOGGLE_GAMEMODE, "Game Mode");

            // Modes submenu
            LightingMode[] trayModes = { LightingMode.Color, LightingMode.Screen, LightingMode.Music, LightingMode.Blend, LightingMode.Effects, LightingMode.Studio };
            foreach (var m in trayModes)
            {
                uint flags = MF_STRING | (ctx.ActiveMode == m ? MF_CHECKED : 0u);
                AppendMenuW(hModesMenu, flags, (UIntPtr)(CMD_MODE_BASE + (uint)m), m.ToString());
            }
            AppendMenuW(hMenu, MF_POPUP, (UIntPtr)hModesMenu.ToInt64(), "Lighting Mode");

            // Scenes submenu
            var orderedScenes = ctx.Scenes.OrderByDescending(s => s.IsFavorite).ThenBy(s => s.SortOrder).Take(16).ToList();
            if (orderedScenes.Count == 0)
            {
                AppendMenuW(hScenesMenu, MF_STRING | MF_DISABLED | MF_GRAYED, UIntPtr.Zero, "(No scenes saved)");
            }
            else
            {
                for (int i = 0; i < orderedScenes.Count; i++)
                {
                    var sc = orderedScenes[i];
                    string label = sc.IsFavorite ? $"★  {sc.Name}" : sc.Name;
                    AppendMenuW(hScenesMenu, MF_STRING, (UIntPtr)(CMD_SCENE_BASE + (uint)i), label);
                }
            }
            AppendMenuW(hMenu, MF_POPUP, (UIntPtr)hScenesMenu.ToInt64(), "Scenes");

            AppendMenuW(hMenu, MF_STRING, (UIntPtr)CMD_SCAN_DEVICES, "Scan for USB / Bluetooth Lights");
            AppendMenuW(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(hMenu, MF_STRING, (UIntPtr)CMD_QUIT, "Quit LumenSync");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(_hwnd);
            uint chosen = TrackPopupMenuEx(hMenu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

            if (chosen == CMD_OPEN) OpenRequested?.Invoke();
            else if (chosen == CMD_UPDATE_AVAILABLE) UpdateMenuRequested?.Invoke();
            else if (chosen == CMD_QUICK_CONTROLS) QuickControlsRequested?.Invoke();
            else if (chosen == CMD_TOGGLE_POWER) ToggleAllPowerRequested?.Invoke();
            else if (chosen == CMD_TOGGLE_GAMEMODE) ToggleGameModeRequested?.Invoke();
            else if (chosen == CMD_SCAN_DEVICES) ScanDevicesRequested?.Invoke();
            else if (chosen == CMD_QUIT) QuitRequested?.Invoke();
            else if (chosen >= CMD_MODE_BASE && chosen < CMD_SCENE_BASE)
            {
                ModeSelected?.Invoke((LightingMode)(chosen - CMD_MODE_BASE));
            }
            else if (chosen >= CMD_SCENE_BASE)
            {
                int idx = (int)(chosen - CMD_SCENE_BASE);
                if (idx >= 0 && idx < orderedScenes.Count)
                {
                    SceneSelected?.Invoke(orderedScenes[idx].Id);
                }
            }
        }
        finally
        {
            DestroyMenu(hModesMenu);
            DestroyMenu(hScenesMenu);
            DestroyMenu(hMenu);
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_APP_TRAY)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WM_LBUTTONDOWN)
            {
                long now = Environment.TickCount64;
                _lastLButtonDownMs = now;
                _suppressClickForQuickDismiss = _quickControlsEnabled && _lastQuickDeactivatedMs != 0 && (now - _lastQuickDeactivatedMs) < 350;
            }
            else if (mouseMsg == WM_LBUTTONUP)
            {
                long now = Environment.TickCount64;
                _lastLButtonDownMs = 0;

                if (_suppressNextLButtonUp)
                {
                    // Consume trailing LBUTTONUP from a double-click so Quick Controls never opens on double-tap
                    _suppressNextLButtonUp = false;
                    _suppressClickForQuickDismiss = false;
                    return IntPtr.Zero;
                }

                if (!_quickControlsEnabled)
                {
                    _suppressClickForQuickDismiss = false;
                    _lastQuickDeactivatedMs = 0;
                    OpenRequested?.Invoke();
                    return IntPtr.Zero;
                }

                if ((_suppressClickForQuickDismiss && (now - _lastQuickDeactivatedMs) < 2500)
                    || (_lastQuickDeactivatedMs != 0 && (now - _lastQuickDeactivatedMs) < 350))
                {
                    // This tray click just deactivated/dismissed Quick Controls — keep it closed instead of re-opening
                    _suppressClickForQuickDismiss = false;
                    _lastQuickDeactivatedMs = 0;
                    return IntPtr.Zero;
                }
                _suppressClickForQuickDismiss = false;

                // Coalesce briefly so normal mouse/touchpad double-taps open MainWindow without flashing Quick Controls,
                // while keeping single-click Quick Controls responsive.
                uint delayMs = Math.Clamp((uint)(GetDoubleClickTime() * 0.42), 180u, 220u);
                _pendingSingleClick = true;
                SetTimer(_hwnd, TIMER_TRAY_SINGLE_CLICK, delayMs, IntPtr.Zero);
            }
            else if (mouseMsg == WM_LBUTTONDBLCLK)
            {
                _lastLButtonDownMs = 0;
                _suppressClickForQuickDismiss = false;
                _lastQuickDeactivatedMs = 0;
                if (_pendingSingleClick)
                {
                    KillTimer(_hwnd, TIMER_TRAY_SINGLE_CLICK);
                    _pendingSingleClick = false;
                }
                _suppressNextLButtonUp = true;
                if (_quickControlsEnabled)
                {
                    OpenRequested?.Invoke();
                }
            }
            else if (mouseMsg == WM_RBUTTONUP || mouseMsg == WM_CONTEXTMENU)
            {
                ShowNativeContextMenu();
            }
            else if (mouseMsg == NIN_BALLOONUSERCLICK)
            {
                UpdateNotificationClicked?.Invoke();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_APP_QUICK_DEACTIVATED)
        {
            long now = Environment.TickCount64;
            _lastQuickDeactivatedMs = now;
            if (_lastLButtonDownMs != 0 && (now - _lastLButtonDownMs) < 350)
            {
                _suppressClickForQuickDismiss = true;
            }
            if (_pendingSingleClick)
            {
                KillTimer(_hwnd, TIMER_TRAY_SINGLE_CLICK);
                _pendingSingleClick = false;
                _suppressClickForQuickDismiss = false;
                _lastQuickDeactivatedMs = 0;
            }
            return IntPtr.Zero;
        }

        if (msg == WM_TIMER && (nuint)wParam == TIMER_TRAY_SINGLE_CLICK)
        {
            KillTimer(_hwnd, TIMER_TRAY_SINGLE_CLICK);
            _pendingSingleClick = false;
            if (_quickControlsEnabled)
            {
                QuickControlsToggleRequested?.Invoke();
            }
            else
            {
                OpenRequested?.Invoke();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_APP_SHOW_WINDOW)
        {
            OpenRequested?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WM_APP_SET_HOOKS)
        {
            ApplyAppEventHooksOnMessageThread(wParam != IntPtr.Zero);
            return IntPtr.Zero;
        }

        if (msg == WM_APP_SYNC_HOTKEYS)
        {
            List<ScenePreset>? scenes;
            lock (_hotkeySyncLock) { scenes = _pendingHotkeyScenes; _pendingHotkeyScenes = null; }
            if (scenes is not null) ApplyGlobalHotkeysOnMessageThread(scenes);
            return IntPtr.Zero;
        }

        if (msg == WM_APP_REFRESH_THEME)
        {
            ApplyNativeMenuThemeOnMessageThread(_pendingThemePref);
            return IntPtr.Zero;
        }

        if (msg == WM_APP_SHOW_UPDATE_BALLOON)
        {
            (string Title, string Body)? pending;
            lock (_balloonLock) { pending = _pendingBalloon; _pendingBalloon = null; }
            if (pending.HasValue) ShowBalloonOnMessageThread(pending.Value.Title, pending.Value.Body);
            return IntPtr.Zero;
        }

        if (_shellHookMsg != 0 && msg == _shellHookMsg)
        {
            int shellEv = wParam.ToInt32();
            if (shellEv == HSHELL_RUDEAPPACTIVATED || shellEv == HSHELL_WINDOWCREATED)
            {
                ForegroundOrAppEvent?.Invoke(lParam, true);
            }
            else if (shellEv == HSHELL_WINDOWACTIVATED || shellEv == HSHELL_WINDOWDESTROYED)
            {
                ForegroundOrAppEvent?.Invoke(lParam, false);
            }
            return IntPtr.Zero;
        }

        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            _iconAdded = false;
            AddTrayIcon();
            return IntPtr.Zero;
        }

        if (msg == WM_TIMECHANGE)
        {
            SystemTimeChanged?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WM_DEVICECHANGE)
        {
            int ev = wParam.ToInt32();
            if (ev == DBT_DEVICEARRIVAL || ev == DBT_DEVICEREMOVECOMPLETE || ev == DBT_DEVNODES_CHANGED)
            {
                UsbDevicesChanged?.Invoke();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_SETTINGCHANGE)
        {
            bool dark = PowerEfficiencyManager.IsSystemAppsDarkMode();
            PowerEfficiencyManager.ApplyNativeWin32Theme(dark, _hwnd);
            UpdateTrayIcon();
            SystemThemeChanged?.Invoke(dark);
            return IntPtr.Zero;
        }

        if (msg == WM_POWERBROADCAST)
        {
            int ev = wParam.ToInt32();
            if (ev == PBT_APMSUSPEND) SleepChanged?.Invoke(true);
            else if (ev == PBT_APMRESUMEAUTOMATIC) SleepChanged?.Invoke(false);
            else if (ev == PBT_APMPOWERSTATUSCHANGE)
            {
                PowerEfficiencyManager.InvalidatePowerStatusCache();
                PowerStatusChanged?.Invoke();
            }
            else if (ev == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
            {
                var pbs = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(lParam);
                if (pbs.PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                {
                    bool displayOff = pbs.Data == 0;
                    DisplaySleepChanged?.Invoke(displayOff);
                }
                else if (pbs.PowerSetting == PowerEfficiencyManager.GuidEnergySaverStatus
                      || pbs.PowerSetting == PowerEfficiencyManager.GuidPowerSavingStatus)
                {
                    PowerEfficiencyManager.InvalidatePowerStatusCache();
                    PowerStatusChanged?.Invoke();
                }
            }
            return IntPtr.Zero;
        }

        if (msg == WM_WTSSESSION_CHANGE)
        {
            int ev = wParam.ToInt32();
            if (ev == WTS_SESSION_LOCK) LockChanged?.Invoke(true);
            else if (ev == WTS_SESSION_UNLOCK) LockChanged?.Invoke(false);
            return IntPtr.Zero;
        }

        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_hotkeyToSceneId.TryGetValue(id, out var sceneId))
            {
                SceneSelected?.Invoke(sceneId);
            }
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static bool TryParseHotkey(string hotkey, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        var parts = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in parts)
        {
            if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || p.Equals("Control", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0002;
            else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0001;
            else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0004;
            else if (p.Equals("Win", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0008;
            else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = char.ToUpperInvariant(p[0]);
            else if (p.StartsWith("F", StringComparison.OrdinalIgnoreCase) && int.TryParse(p[1..], out int fn) && fn is >= 1 and <= 12) vk = (uint)(0x70 + fn - 1);
        }
        return vk != 0;
    }

    private void ApplyAppEventHooksOnMessageThread(bool enable)
    {
        if (enable)
        {
            if (_foregroundWinEventHook == IntPtr.Zero)
            {
                _foregroundWinEventHook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND,
                    EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            if (!_shellHookRegistered && _hwnd != IntPtr.Zero)
            {
                _shellHookRegistered = RegisterShellHookWindow(_hwnd);
            }
        }
        else
        {
            if (_foregroundWinEventHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundWinEventHook);
                _foregroundWinEventHook = IntPtr.Zero;
            }
            if (_shellHookRegistered && _hwnd != IntPtr.Zero)
            {
                DeregisterShellHookWindow(_hwnd);
                _shellHookRegistered = false;
            }
        }
    }

    private void OnWinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType == EVENT_SYSTEM_FOREGROUND && hwnd != IntPtr.Zero)
        {
            ForegroundOrAppEvent?.Invoke(hwnd, false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ApplyAppEventHooksOnMessageThread(false);

        if (_hwnd != IntPtr.Zero)
        {
            if (_pendingSingleClick)
            {
                KillTimer(_hwnd, TIMER_TRAY_SINGLE_CLICK);
                _pendingSingleClick = false;
            }
            foreach (int id in _hotkeyToSceneId.Keys) UnregisterHotKey(_hwnd, id);
            if (_displayPowerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_displayPowerNotifyHandle);
                _displayPowerNotifyHandle = IntPtr.Zero;
            }
            if (_energySaverPowerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_energySaverPowerNotifyHandle);
                _energySaverPowerNotifyHandle = IntPtr.Zero;
            }
            if (_powerSavingPowerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerSavingPowerNotifyHandle);
                _powerSavingPowerNotifyHandle = IntPtr.Zero;
            }
            if (_hidDeviceNotifyHandle != IntPtr.Zero)
            {
                UnregisterDeviceNotification(_hidDeviceNotifyHandle);
                _hidDeviceNotifyHandle = IntPtr.Zero;
            }
            WTSUnRegisterSessionNotification(_hwnd);
            if (_iconAdded)
            {
                var nid = BuildNotifyIconData();
                Shell_NotifyIconW(NIM_DELETE, ref nid);
                _iconAdded = false;
            }
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        ProceduralIconFactory.DestroyHIcon(_activeIconDark);
        ProceduralIconFactory.DestroyHIcon(_activeIconLight);
        ProceduralIconFactory.DestroyHIcon(_standbyIconDark);
        ProceduralIconFactory.DestroyHIcon(_standbyIconLight);
        ProceduralIconFactory.DestroyHIcon(_discIconDark);
        ProceduralIconFactory.DestroyHIcon(_discIconLight);
    }

    #region Win32 Tray & Window Interop
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_USER = 0x00000004;
    private const uint NIIF_LARGE_ICON = 0x00000020;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint MF_POPUP = 0x00000010;
    private const uint MF_DISABLED = 0x00000002;
    private const uint MF_GRAYED = 0x00000001;
    private const uint MF_CHECKED = 0x00000008;

    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint NOTIFY_FOR_THIS_SESSION = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string? szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string? szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    public static bool TrySignalExistingInstanceToShow()
    {
        IntPtr existing = FindWindowW(null, TrayWindowTitle);
        if (existing != IntPtr.Zero)
        {
            PostMessageW(existing, WM_APP_SHOW_WINDOW, IntPtr.Zero, IntPtr.Zero);
            return true;
        }
        return false;
    }

    public static void NotifyTrayHostQuickControlsDeactivated()
    {
        IntPtr existing = FindWindowW(null, TrayWindowTitle);
        if (existing != IntPtr.Zero)
        {
            PostMessageW(existing, WM_APP_QUICK_DEACTIVATED, IntPtr.Zero, IntPtr.Zero);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, bool fByPos);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POWERBROADCAST_SETTING
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public uint dbcc_size;
        public uint dbcc_devicetype;
        public uint dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotificationW(IntPtr hRecipient, ref DEV_BROADCAST_DEVICEINTERFACE notificationFilter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(IntPtr hWnd, nuint nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, nuint uIDEvent);
    #endregion
}
