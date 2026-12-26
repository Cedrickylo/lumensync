using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.Engine;
using LumenSync.Hardware.Integrations;
using LumenSync.Hardware.System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace LumenSync.App.Services;

public sealed class AppController : IAsyncDisposable
{
    public static AppController Current { get; private set; } = null!;

    public AppSettings Settings { get; }
    public LumenSyncEngine Engine { get; }
    public OptInIntegrationsHost Integrations { get; }
    public NativeWin32TrayHost Tray { get; }
    public string IconDirectory { get; }
    public DispatcherQueue UiDispatcher { get; }

    /// <summary>Currently active device ID selected in the persistent header (shared across Control, Studio, etc.).</summary>
    public string? SelectedDeviceId { get; set; }
    public bool IsMainWindowVisible { get; private set; }
    public event Action? SelectedDeviceChanged;

    private MainWindow? _mainWindow;
    private Windows.QuickControlsWindow? _quickWindow;
    private bool _isExiting;

    public AppController(DispatcherQueue uiDispatcher)
    {
        Current = this;
        UiDispatcher = uiDispatcher;
        IconDirectory = Path.Combine(SettingsStore.DataDirectory, "icons");

        Settings = SettingsStore.LoadOrCreate();
        Engine = new LumenSyncEngine(Settings);
        Integrations = new OptInIntegrationsHost(Engine);
        Tray = new NativeWin32TrayHost(IconDirectory);

        WireTrayAndEngineEvents();
    }

    public void SelectDevice(string? deviceId)
    {
        if (SelectedDeviceId == deviceId) return;
        SelectedDeviceId = deviceId;
        SelectedDeviceChanged?.Invoke();
    }

    public LightDeviceConfig? GetSelectedDevice()
    {
        if (Settings.Devices.Count == 0) return null;
        return Settings.Devices.FirstOrDefault(d => d.Id == SelectedDeviceId) ?? Settings.Devices[0];
    }

    public async Task InitializeAsync(bool startMinimized)
    {
        ApplyAccentColorResources();
        Tray.RefreshNativeMenuTheme(Settings.Theme);
        Tray.SyncGlobalHotkeys(Settings.Scenes);
        Integrations.SyncListenersFromSettings();

        // Always create MainWindow on UI thread so WinUI 3's DispatcherQueue stays alive even when minimized to tray,
        // but skip loading pages & Mica backdrop when starting minimized
        EnsureMainWindowCreatedSync(startMinimized);
        if (startMinimized)
        {
            IsMainWindowVisible = false;
            Engine.SetMainWindowVisibility(false);
        }
        else
        {
            IsMainWindowVisible = true;
            _mainWindow!.RestoreAndBringToFront();
            Engine.SetMainWindowVisibility(true);
        }

        await Engine.StartAsync();
    }

    public void ShowMainWindow()
    {
        if (UiDispatcher.HasThreadAccess) ShowMainWindowSync();
        else UiDispatcher.TryEnqueue(ShowMainWindowSync);
    }

    public void NavigateToSubPage(Type pageType, string subTitle, object? parameter = null)
    {
        UiDispatcher.TryEnqueue(() => _mainWindow?.NavigateToSubPage(pageType, subTitle, parameter));
    }

    public void PushInPageSubView(string subTitle, Action onBackAction)
    {
        UiDispatcher.TryEnqueue(() => _mainWindow?.PushInPageSubView(subTitle, onBackAction));
    }

    public void PopInPageSubView()
    {
        UiDispatcher.TryEnqueue(() => _mainWindow?.PopInPageSubView());
    }

    private void EnsureMainWindowCreatedSync(bool startMinimized = false)
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(startMinimized);
            _mainWindow.Closed += OnMainWindowClosed;
            ApplyThemeToWindow(_mainWindow);
        }
    }

    private void ShowMainWindowSync()
    {
        EnsureMainWindowCreatedSync(startMinimized: false);
        IsMainWindowVisible = true;
        _mainWindow!.RestoreAndBringToFront();
        Engine.SetMainWindowVisibility(true);
    }

    public void ShowQuickControls(bool anchorToTray = false)
    {
        UiDispatcher.TryEnqueue(() =>
        {
            if (_quickWindow is null)
            {
                _quickWindow = new Windows.QuickControlsWindow();
                _quickWindow.Closed += (_, _) =>
                {
                    _quickWindow = null;
                    Engine.SetQuickControlsVisibility(false);
                    if (!IsMainWindowVisible)
                    {
                        Engine.RequestBackgroundMemoryTrim();
                    }
                };
                ApplyThemeToWindow(_quickWindow);
            }
            Engine.SetQuickControlsVisibility(true);
            _quickWindow.ShowAtTrayPosition(anchorToTray);
        });
    }

    public void NavigateToDeviceControl(string deviceId)
    {
        SelectDevice(deviceId);
        UiDispatcher.TryEnqueue(() => _mainWindow?.SelectDeviceInSidebar(deviceId));
    }

    public void OpenDeviceCalibrationFromAnywhere(string deviceId)
    {
        UiDispatcher.TryEnqueue(() => _mainWindow?.OpenDeviceCalibration(deviceId));
    }

    public void ApplyThemeEverywhere()
    {
        Tray.RefreshNativeMenuTheme(Settings.Theme);
        UiDispatcher.TryEnqueue(() =>
        {
            ApplyAccentColorResources();
            if (_mainWindow is not null) ApplyThemeToWindow(_mainWindow, forceVisualRefresh: true);
            if (_quickWindow is not null) ApplyThemeToWindow(_quickWindow, forceVisualRefresh: true);
        });
    }

    public void ApplyAccentColorResources()
    {
        var uiSettings = new UISettings();
        Color baseColor = Settings.Accent switch
        {
            AccentColorPreference.Violet => Color.FromArgb(255, 139, 92, 246),
            AccentColorPreference.Blue => Color.FromArgb(255, 59, 130, 246),
            AccentColorPreference.Green => Color.FromArgb(255, 34, 197, 94),
            AccentColorPreference.Rose => Color.FromArgb(255, 244, 63, 94),
            AccentColorPreference.Amber => Color.FromArgb(255, 245, 158, 11),
            _ => uiSettings.GetColorValue(UIColorType.Accent)
        };

        Color light1 = Lighten(baseColor, 0.16);
        Color light2 = Lighten(baseColor, 0.30);
        Color light3 = Lighten(baseColor, 0.45);
        Color dark1 = Darken(baseColor, 0.16);
        Color dark2 = Darken(baseColor, 0.30);

        bool isDark = Settings.Theme switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => PowerEfficiencyManager.IsSystemAppsDarkMode()
        };

        Color primaryFill = isDark ? light2 : baseColor;
        Color secondaryFill = Color.FromArgb(230, primaryFill.R, primaryFill.G, primaryFill.B);
        Color tertiaryFill = Color.FromArgb(204, primaryFill.R, primaryFill.G, primaryFill.B);

        var res = Application.Current.Resources;
        res["SystemAccentColor"] = baseColor;
        res["SystemAccentColorLight1"] = light1;
        res["SystemAccentColorLight2"] = light2;
        res["SystemAccentColorLight3"] = light3;
        res["SystemAccentColorDark1"] = dark1;
        res["SystemAccentColorDark2"] = dark2;

        SetOrUpdateBrush(res, "AccentFillColorDefaultBrush", primaryFill);
        SetOrUpdateBrush(res, "AccentFillColorSecondaryBrush", secondaryFill);
        SetOrUpdateBrush(res, "AccentFillColorTertiaryBrush", tertiaryFill);
        SetOrUpdateBrush(res, "AccentTextFillColorPrimaryBrush", isDark ? light3 : dark1);
        SetOrUpdateBrush(res, "AccentTextFillColorSecondaryBrush", isDark ? light2 : baseColor);
        SetOrUpdateBrush(res, "SystemControlHighlightAccentBrush", primaryFill);
        SetOrUpdateBrush(res, "NavigationViewSelectionIndicatorForeground", primaryFill);
        SetOrUpdateBrush(res, "SliderTrackValueFill", primaryFill);
        SetOrUpdateBrush(res, "SliderTrackValueFillPointerOver", light1);
        SetOrUpdateBrush(res, "SliderTrackValueFillPressed", dark1);
        SetOrUpdateBrush(res, "SliderThumbBackground", primaryFill);
        SetOrUpdateBrush(res, "SliderThumbBackgroundPointerOver", light1);
        SetOrUpdateBrush(res, "SliderThumbBackgroundPressed", dark1);
        SetOrUpdateBrush(res, "ToggleSwitchFillOn", primaryFill);
        SetOrUpdateBrush(res, "ToggleSwitchFillOnPointerOver", light1);
        SetOrUpdateBrush(res, "ToggleSwitchFillOnPressed", dark1);
    }

    private static void SetOrUpdateBrush(ResourceDictionary res, string key, Color color)
    {
        if (res.TryGetValue(key, out object existing) && existing is SolidColorBrush scb)
            scb.Color = color;
        else
            res[key] = new SolidColorBrush(color);
    }

    private static Color Lighten(Color c, double amt) => Color.FromArgb(
        255,
        (byte)Math.Clamp(c.R + (255 - c.R) * amt, 0, 255),
        (byte)Math.Clamp(c.G + (255 - c.G) * amt, 0, 255),
        (byte)Math.Clamp(c.B + (255 - c.B) * amt, 0, 255));

    private static Color Darken(Color c, double amt) => Color.FromArgb(
        255,
        (byte)Math.Clamp(c.R * (1.0 - amt), 0, 255),
        (byte)Math.Clamp(c.G * (1.0 - amt), 0, 255),
        (byte)Math.Clamp(c.B * (1.0 - amt), 0, 255));

    public void ApplyThemeToWindow(Window window, bool forceVisualRefresh = false)
    {
        if (window.Content is FrameworkElement fe)
        {
            var target = Settings.Theme switch
            {
                AppThemePreference.Dark => ElementTheme.Dark,
                AppThemePreference.Light => ElementTheme.Light,
                _ => ElementTheme.Default
            };

            if (forceVisualRefresh)
            {
                // Briefly flip RequestedTheme to force WinUI 3 ThemeResource bindings to pick up updated accent brushes live!
                fe.RequestedTheme = target == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            }
            fe.RequestedTheme = target;
        }

        bool isDark = Settings.Theme switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => PowerEfficiencyManager.IsSystemAppsDarkMode()
        };

        IntPtr hwnd = WindowNative.GetWindowHandle(window);
        PowerEfficiencyManager.ApplyNativeWin32Theme(isDark, hwnd);
    }

    public void SyncHotkeys() => Tray.SyncGlobalHotkeys(Settings.Scenes);

    public async Task QuitApplicationAsync()
    {
        if (_isExiting) return;
        _isExiting = true;

        try
        {
            Engine.SaveSettings();
            if (Settings.TurnOffOnQuit)
            {
                await Engine.SetAllPowerAsync(false, immediate: true).ConfigureAwait(false);
            }
        }
        catch { }

        await DisposeAsync().ConfigureAwait(false);
        UiDispatcher.TryEnqueue(() =>
        {
            _quickWindow?.Close();
            _mainWindow?.ForceClose();
            Application.Current.Exit();
        });
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (!_isExiting && Settings.MinimizeToTrayOnClose)
        {
            args.Handled = true;
            IsMainWindowVisible = false;
            _mainWindow?.HideToTray();
            Engine.SetMainWindowVisibility(false);
            return;
        }
        IsMainWindowVisible = false;
        _mainWindow = null;
    }

    private void WireTrayAndEngineEvents()
    {
        Tray.MenuContextProvider = () =>
        {
            var snaps = Engine.GetDeviceSnapshots();
            int conn = snaps.Count(s => s.Status == ConnectionStatus.Connected);
            string header = conn == 0
                ? (PowerEfficiencyManager.IsEcoQosActive ? "LumenSync — Disconnected (Efficiency Mode)" : "LumenSync — Disconnected")
                : $"LumenSync — {conn} light{(conn > 1 ? "s" : "")} connected";

            return new TrayMenuContext
            {
                StatusHeader = header,
                AnyLightConnected = conn > 0,
                AnyLightOn = Engine.AnyLightOn,
                EcoQosActive = PowerEfficiencyManager.IsEcoQosActive,
                GameModeActive = Engine.IsGameModeActive,
                ActiveMode = snaps.FirstOrDefault(s => s.Status == ConnectionStatus.Connected)?.Mode ?? LightingMode.Off,
                Scenes = Settings.Scenes
            };
        };

        Tray.OpenRequested += ShowMainWindow;
        Tray.QuickControlsRequested += () => ShowQuickControls(anchorToTray: true);
        Tray.ToggleAllPowerRequested += () => _ = Engine.SetAllPowerAsync(!Engine.AnyLightOn);
        Tray.ToggleGameModeRequested += () => Engine.ToggleManualGameMode();
        Tray.ScanDevicesRequested += () =>
        {
            _ = Engine.RefreshUsbDevicesAsync();
            ShowMainWindow();
        };
        Tray.ModeSelected += mode => _ = Engine.SetAllModeAsync(mode);
        Tray.SceneSelected += sceneId => _ = Engine.ApplySceneAsync(sceneId);
        Tray.QuitRequested += () => _ = QuitApplicationAsync();
        Tray.UsbDevicesChanged += () => _ = Engine.HandleUsbHotPlugAsync();
        Tray.SystemThemeChanged += _ => ApplyThemeEverywhere();
        Tray.SleepChanged += sleeping => Engine.HandleSystemSleep(sleeping);
        Tray.DisplaySleepChanged += off => Engine.HandleDisplaySleep(off);
        Tray.LockChanged += locked => Engine.HandleSessionLock(locked);

        Engine.TrayVisualStateChanged += (state, tip) =>
        {
            UiDispatcher.TryEnqueue(() => Tray.UpdateVisualState(state, tip));
        };
    }

    public async ValueTask DisposeAsync()
    {
        Integrations.Dispose();
        await Engine.DisposeAsync().ConfigureAwait(false);
        UiDispatcher.TryEnqueue(() => Tray.Dispose());
    }
}
