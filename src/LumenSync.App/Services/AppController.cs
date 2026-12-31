using System.IO.Pipes;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Ipc;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace LumenSync.App.Services;

/// <summary>
/// Isolated WinUI 3 UI controller.
/// Delegates all hardware, lighting rendering, USB/BLE I/O, routines, CS2 GSI, and tray hosting
/// to the separate <c>LumenSync.Host.exe</c> processes so UI crashes never affect lighting and
/// closing to tray frees 100% of WinUI 3 RAM and GPU resources.
/// </summary>
public sealed class AppController : IAsyncDisposable
{
    public static AppController Current { get; private set; } = null!;

    public const int DefaultQuickWarmTtlSeconds = 180;

    private static readonly UISettings s_uiSettings = new();

    private readonly RemoteEngineClient _remoteEngine;
    private readonly BackdropTransitionController _backdropTransitions = new();
    private readonly CancellationTokenSource _uiPipeCts = new();
    private CancellationTokenSource? _warmIdleCts;
    private Task? _uiPipeTask;
    private bool _powerEventsSubscribed;
    private bool _uiAdvancedEffectsSubscribed;

    public AppSettings Settings => _remoteEngine.Settings;
    public ILumenSyncEngine Engine => _remoteEngine;
    public string IconDirectory { get; }
    public DispatcherQueue UiDispatcher { get; }

    /// <summary>Currently active device ID selected in the persistent header (shared across Control, Studio, etc.).</summary>
    public string? SelectedDeviceId { get; set; }
    public bool IsMainWindowVisible { get; private set; }
    public event Action? SelectedDeviceChanged;

    private MainWindow? _mainWindow;
    private Windows.QuickControlsWindow? _quickWindow;
    private long _quickWindowLastDeactivatedMs;
    private bool _isExiting;

    public AppController(DispatcherQueue uiDispatcher)
    {
        Current = this;
        UiDispatcher = uiDispatcher;
        IconDirectory = Path.Combine(SettingsStore.DataDirectory, "icons");
        if (!File.Exists(Path.Combine(IconDirectory, "lumensync.ico")))
        {
            ProceduralIconFactory.EnsureIconFiles(IconDirectory);
        }

        _remoteEngine = Program.TakePrewarmedEngine() ?? new RemoteEngineClient();
        _remoteEngine.QuitSignalReceived += () =>
        {
            UiDispatcher.TryEnqueue(ExitUiProcessOnly);
        };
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

    public async Task InitializeAsync(bool startQuickOnly, bool startQuickPrewarm = false, bool showUpdateDialog = false)
    {
        // Start Windows 11 24H2+ Energy Saver & legacy Battery Saver monitoring BEFORE creating any window,
        // waiting briefly (~150ms) for the initial GUID_ENERGY_SAVER_STATUS callback so startup snaps accurately.
        PowerEfficiencyManager.StartEnergySaverMonitoring(initialWaitMs: 150);
        SubscribePowerAndVisualEvents();

        if (PowerEfficiencyManager.IsEnergySaverActive())
        {
            PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
        }

        var initialTheme = Settings.Theme;
        var initialAccent = Settings.Accent;

        ApplyAccentColorResources();
        _uiPipeTask = Task.Run(() => RunUiActivationServerAsync(_uiPipeCts.Token));

        await _remoteEngine.StartAsync(maxWaitMs: 80);

        // Only rebuild accent brushes a second time if live Engine settings differed from disk settings
        if (Settings.Theme != initialTheme || Settings.Accent != initialAccent)
        {
            ApplyAccentColorResources();
        }

        if (startQuickPrewarm && _mainWindow is null && _quickWindow is null)
        {
            if (!ShouldKeepQuickControlsWarm())
            {
                ExitUiProcessOnly();
                return;
            }
            EnsureHiddenQuickControlsSlotSync();
            EnterWarmParkedState();
        }
        else if (startQuickOnly && _mainWindow is null)
        {
            if (!Settings.EnableQuickControls)
            {
                ShowMainWindowSync();
            }
            else
            {
                ShowQuickControlsSync(anchorToTray: true);
            }
        }
        else if (_mainWindow is null)
        {
            ShowMainWindowSync();
            if (showUpdateDialog)
            {
                _ = ShowUpdateDialogAsync();
            }
        }
    }

    private async Task RunUiActivationServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    IpcEndpoints.UiPipeName,
                    PipeDirection.In,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var env = await IpcFrameCodec.ReadEnvelopeAsync(pipe, ct).ConfigureAwait(false);
                if (env?.PayloadJson is not null)
                {
                    var cmd = JsonSerializer.Deserialize(env.PayloadJson, LumenSyncCompactJsonContext.Default.IpcUiActivationCommand);
                    if (cmd is not null) HandleUiActivationCommand(cmd);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(100, ct).ConfigureAwait(false); } catch { break; }
            }
            finally
            {
                try { pipe?.Dispose(); } catch { }
            }
        }
    }

    private void HandleUiActivationCommand(IpcUiActivationCommand cmd)
    {
        switch (cmd.Action)
        {
            case "ShowMain":
                ShowMainWindow();
                break;
            case "ShowUpdate":
                ShowMainWindowAndUpdateDialog();
                break;
            case "ShowQuick":
                if (!Settings.EnableQuickControls)
                    ShowMainWindow();
                else
                    ShowQuickControls(cmd.AnchorToTray);
                break;
            case "ToggleQuick":
                if (!Settings.EnableQuickControls)
                    ShowMainWindow();
                else
                    ToggleQuickControls(cmd.AnchorToTray);
                break;
            case "ApplyTheme":
                ApplyThemeEverywhere();
                break;
            case "PowerStatusChanged":
                PowerEfficiencyManager.InvalidatePowerStatusCache();
                ApplyPowerSavingStateEverywhere();
                break;
            case "Quit":
                UiDispatcher.TryEnqueue(ExitUiProcessOnly);
                break;
        }
    }

    public void ShowMainWindow()
    {
        if (UiDispatcher.HasThreadAccess) ShowMainWindowSync();
        else UiDispatcher.TryEnqueue(ShowMainWindowSync);
    }

    public void ShowMainWindowAndUpdateDialog(AvailableUpdateInfo? specificUpdate = null)
    {
        UiDispatcher.TryEnqueue(() =>
        {
            ShowMainWindowSync();
            _ = ShowUpdateDialogAsync(specificUpdate);
        });
    }

    public async Task ShowUpdateDialogAsync(AvailableUpdateInfo? specificUpdate = null)
    {
        var update = specificUpdate ?? Engine.AvailableUpdate ?? Settings.Updates.CachedUpdate;
        if (update is null) return;

        var tcs = new TaskCompletionSource();
        UiDispatcher.TryEnqueue(async () =>
        {
            try
            {
                if (_mainWindow is null) ShowMainWindowSync();
                if (_mainWindow is not null)
                {
                    await _mainWindow.ShowUpdateDialogAsync(update);
                }
            }
            catch { }
            finally { tcs.TrySetResult(); }
        });
        await tcs.Task.ConfigureAwait(false);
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

    private bool EnsureMainWindowCreatedSync(bool startMinimized = false)
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(startMinimized, Engine.LastMainNavTag);
            _mainWindow.Closed += OnMainWindowClosed;
            ApplyThemeToWindow(_mainWindow);
            ApplyBackdropToWindow(_mainWindow, minimizedOrPaused: startMinimized, snapImmediately: true);
            return true;
        }
        return false;
    }

    private void ShowMainWindowSync()
    {
        WakeUiProcessPerformance();
        bool created = EnsureMainWindowCreatedSync(startMinimized: false);
        IsMainWindowVisible = true;
        _mainWindow!.RestoreAndBringToFront(isInitialShow: created);
        Engine.SetMainWindowVisibility(true);

        // Dismiss Quick Controls AFTER MainWindow is active so WinUI 3 never exits during handoff
        if (_quickWindow is { IsShown: true })
        {
            _quickWindow.DismissImmediate();
            Engine.SetQuickControlsVisibility(false);
        }
        _quickWindowLastDeactivatedMs = 0;
    }

    public bool ShouldKeepQuickControlsWarm()
        => !_isExiting
        && !PowerEfficiencyManager.IsEnergySaverActive()
        && Settings.EnableQuickControls
        && Settings.QuickControlsWarmMode != QuickControlsWarmMode.ExitImmediately;

    public void ApplyQuickControlsPreference()
    {
        UiDispatcher.TryEnqueue(() =>
        {
            if (ShouldKeepQuickControlsWarm()) return;

            CancelWarmIdleTimer();
            if (_quickWindow is { IsShown: false })
            {
                _quickWindow.ClosePermanently();
            }
        });
    }

    public void PrepareForMainWindowClosing()
    {
        if (_isExiting || !Settings.MinimizeToTrayOnClose) return;
        if (!ShouldKeepQuickControlsWarm()) return;

        // Keep a hidden QuickControlsWindow alive so WinUI 3 doesn't auto-exit when MainWindow closes
        EnsureHiddenQuickControlsSlotSync();
    }

    public void OnQuickControlsParkedHidden()
    {
        Engine.SetQuickControlsVisibility(false);
        if (_mainWindow is null && !_isExiting)
        {
            EnterWarmParkedState();
        }
    }

    public void NotifyQuickControlsDeactivatedDismiss()
    {
        _quickWindowLastDeactivatedMs = Environment.TickCount64;
        NativeWin32TrayHost.NotifyTrayHostQuickControlsDeactivated();
    }

    public void ToggleQuickControls(bool anchorToTray = true)
    {
        UiDispatcher.TryEnqueue(() =>
        {
            if (_quickWindow is { IsShown: true })
            {
                _quickWindow.DismissAnimated();
                return;
            }

            if (anchorToTray && (Environment.TickCount64 - _quickWindowLastDeactivatedMs) < 550)
            {
                _quickWindowLastDeactivatedMs = 0;
                return;
            }

            ShowQuickControlsSync(anchorToTray);
        });
    }

    public void ShowQuickControls(bool anchorToTray = false)
    {
        UiDispatcher.TryEnqueue(() => ShowQuickControlsSync(anchorToTray));
    }

    private void EnsureHiddenQuickControlsSlotSync()
    {
        if (_quickWindow is not null) return;

        _quickWindow = new Windows.QuickControlsWindow();
        _quickWindow.Closed += OnQuickWindowClosed;
        ApplyThemeToWindow(_quickWindow);
        ApplyBackdropToWindow(_quickWindow, minimizedOrPaused: true, snapImmediately: true);
    }

    private void OnQuickWindowClosed(object sender, WindowEventArgs args)
    {
        _quickWindow = null;
        Engine.SetQuickControlsVisibility(false);
        if (_mainWindow is null && !_isExiting)
        {
            ExitUiProcessOnly();
        }
    }

    private void ShowQuickControlsSync(bool anchorToTray)
    {
        WakeUiProcessPerformance();
        _quickWindowLastDeactivatedMs = 0;
        EnsureHiddenQuickControlsSlotSync();
        Engine.SetQuickControlsVisibility(true);
        _quickWindow!.ShowAtTrayPosition(anchorToTray);
    }

    private void WakeUiProcessPerformance()
    {
        CancelWarmIdleTimer();
        if (PowerEfficiencyManager.IsEnergySaverActive())
        {
            PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);
        }
        else
        {
            PowerEfficiencyManager.SetEfficiencyMode(false, dropPriorityToIdle: false, ignoreTimerResolution: true);
        }
    }

    private void CancelWarmIdleTimer()
    {
        var old = Interlocked.Exchange(ref _warmIdleCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void EnterWarmParkedState()
    {
        if (_isExiting || _mainWindow is not null || _quickWindow is { IsShown: true })
            return;

        if (!ShouldKeepQuickControlsWarm())
        {
            ExitUiProcessOnly();
            return;
        }

        CancelWarmIdleTimer();
        var cts = new CancellationTokenSource();
        _warmIdleCts = cts;
        var token = cts.Token;
        var mode = Settings.QuickControlsWarmMode;
        bool shouldTrim = Settings.TrimMemoryInTray;

        _ = Task.Run(async () =>
        {
            try
            {
                // Allow close/hide animations and MainWindow disposal to settle before trimming
                await Task.Delay(1200, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _isExiting) return;

                // Enter Windows Efficiency Mode (EcoQoS) at NORMAL priority so tray wakeup stays instant
                PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: false);
                if (shouldTrim)
                {
                    PowerEfficiencyManager.TrimWorkingSet(compactLoh: true);
                }

                if (mode == QuickControlsWarmMode.AlwaysWarm)
                {
                    return;
                }

                // IdleTtl: stay warm for fast repeat opens, then exit UI cleanly -> 0 MB UI RAM / 0 GPU
                await Task.Delay(TimeSpan.FromSeconds(DefaultQuickWarmTtlSeconds), token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _isExiting) return;

                UiDispatcher.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested
                        && !_isExiting
                        && _mainWindow is null
                        && _quickWindow is not { IsShown: true }
                        && (!Settings.EnableQuickControls || Settings.QuickControlsWarmMode != QuickControlsWarmMode.AlwaysWarm))
                    {
                        ExitUiProcessOnly();
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    public void NavigateToDeviceControl(string deviceId)
    {
        SelectDevice(deviceId);
        UiDispatcher.TryEnqueue(() =>
        {
            ShowMainWindowSync();
            _mainWindow?.SelectDeviceInSidebar(deviceId);
        });
    }

    public void OpenDeviceCalibrationFromAnywhere(string deviceId)
    {
        UiDispatcher.TryEnqueue(() =>
        {
            ShowMainWindowSync();
            _mainWindow?.OpenDeviceCalibration(deviceId);
        });
    }

    private void SubscribePowerAndVisualEvents()
    {
        if (_powerEventsSubscribed) return;
        _powerEventsSubscribed = true;
        PowerEfficiencyManager.EnergySaverChanged += OnEnergySaverChanged;
        try
        {
            s_uiSettings.AdvancedEffectsEnabledChanged += OnUiVisualSettingsChanged;
            _uiAdvancedEffectsSubscribed = true;
        }
        catch { }
    }

    private void UnsubscribePowerAndVisualEvents()
    {
        if (!_powerEventsSubscribed) return;
        _powerEventsSubscribed = false;
        PowerEfficiencyManager.EnergySaverChanged -= OnEnergySaverChanged;
        if (_uiAdvancedEffectsSubscribed)
        {
            try { s_uiSettings.AdvancedEffectsEnabledChanged -= OnUiVisualSettingsChanged; } catch { }
            _uiAdvancedEffectsSubscribed = false;
        }
    }

    private void OnEnergySaverChanged(bool _) => ApplyPowerSavingStateEverywhere();
    private void OnUiVisualSettingsChanged(UISettings sender, object args) => ApplyPowerSavingStateEverywhere();

    public void ApplyPowerSavingStateEverywhere()
    {
        UiDispatcher.TryEnqueue(() =>
        {
            if (_isExiting) return;

            bool energySaver = PowerEfficiencyManager.IsEnergySaverActive();
            bool animEnabled = PageTransitionHelper.AnimationsEnabled;

            if (_mainWindow is not null)
            {
                PowerEfficiencyManager.SetDwmTransitionsEnabled(WindowNative.GetWindowHandle(_mainWindow), animEnabled);
                ApplyBackdropToWindow(_mainWindow, _mainWindow.IsMinimizedToTaskbar, snapImmediately: false);
            }

            if (_quickWindow is not null)
            {
                PowerEfficiencyManager.SetDwmTransitionsEnabled(WindowNative.GetWindowHandle(_quickWindow), animEnabled);
                ApplyBackdropToWindow(_quickWindow, minimizedOrPaused: !_quickWindow.IsShown, snapImmediately: !_quickWindow.IsShown);
            }

            if (energySaver)
            {
                // Keep UI in EcoQoS + IDLE priority + ignore timer resolution while Energy Saver is active
                PowerEfficiencyManager.SetEfficiencyMode(true, dropPriorityToIdle: true, ignoreTimerResolution: true);

                // If Quick Controls is parked hidden in tray, exit the warm UI process immediately (0 MB RAM / 0% GPU)
                if (_mainWindow is null && _quickWindow is { IsShown: false })
                {
                    ExitUiProcessOnly();
                    return;
                }

                // Trim working set once after a brief settle if no backdrop detach trim will fire
                if (_mainWindow is null || _mainWindow.SystemBackdrop is null)
                {
                    _ = Task.Run(() => PowerEfficiencyManager.TrimWorkingSet(compactLoh: false));
                }
            }
            else if (_mainWindow is not null || _quickWindow is { IsShown: true })
            {
                // Energy Saver turned off: immediately restore full responsiveness (zero exit hysteresis)
                PowerEfficiencyManager.SetEfficiencyMode(false, dropPriorityToIdle: false, ignoreTimerResolution: true);
            }
        });
    }

    public bool ShouldUseMicaBackdrop(bool minimizedOrPaused = false)
    {
        bool advancedEffects = true;
        try { advancedEffects = s_uiSettings.AdvancedEffectsEnabled; } catch { }

        return PowerBudgetPolicy.ShouldEnableBackdropTransparency(
            userMicaEnabled: Settings.EnableMicaBackdrop,
            uiAdvancedEffectsEnabled: advancedEffects,
            registryTransparencyEnabled: PowerEfficiencyManager.IsSystemTransparencyEnabled(),
            isEnergySaverActive: PowerEfficiencyManager.IsEnergySaverActive(),
            isHighContrastActive: PowerEfficiencyManager.IsHighContrastActive(),
            minimizedOrPaused: minimizedOrPaused);
    }

    public void ApplyBackdropEverywhere(bool snapImmediately = false)
    {
        UiDispatcher.TryEnqueue(() =>
        {
            if (_mainWindow is not null) ApplyBackdropToWindow(_mainWindow, _mainWindow.IsMinimizedToTaskbar, snapImmediately);
            if (_quickWindow is not null) ApplyBackdropToWindow(_quickWindow, minimizedOrPaused: !_quickWindow.IsShown, snapImmediately: snapImmediately || !_quickWindow.IsShown);
        });
    }

    public void DetachBackdropForWindow(Window window)
    {
        _backdropTransitions.Detach(window);
    }

    public void ApplyBackdropToWindow(Window window, bool minimizedOrPaused = false, bool snapImmediately = false)
    {
        bool useMica = ShouldUseMicaBackdrop(minimizedOrPaused);
        bool highContrast = PowerEfficiencyManager.IsHighContrastActive();

        Border? fallbackLayer = window switch
        {
            MainWindow mw => mw.BackdropFallbackElement,
            Windows.QuickControlsWindow qw => qw.BackdropFallbackElement,
            _ => null
        };

        if (fallbackLayer is not null)
        {
            Action? onDetached = PowerEfficiencyManager.IsEnergySaverActive()
                ? () => _ = Task.Run(() => PowerEfficiencyManager.TrimWorkingSet(compactLoh: false))
                : null;

            _backdropTransitions.Apply(
                window,
                fallbackLayer,
                useTransparency: useMica,
                isHighContrast: highContrast,
                snapImmediately: snapImmediately || minimizedOrPaused,
                onBackdropDetached: onDetached);
            return;
        }

        if (useMica)
        {
            if (window.SystemBackdrop is not MicaBackdrop)
            {
                window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
            if (window.Content is Panel rootPanel)
            {
                rootPanel.Background = null;
            }
        }
        else
        {
            if (window.SystemBackdrop is not null)
            {
                window.SystemBackdrop = null;
            }
            if (window.Content is Panel rootPanel)
            {
                if (!highContrast && Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out object brushObj) && brushObj is Brush solidBrush)
                {
                    rootPanel.Background = solidBrush;
                }
                else
                {
                    rootPanel.ClearValue(Panel.BackgroundProperty);
                }
            }
        }
    }

    public void ApplyThemeEverywhere()
    {
        UiDispatcher.TryEnqueue(() =>
        {
            ApplyAccentColorResources();
            if (_mainWindow is not null)
            {
                ApplyThemeToWindow(_mainWindow, forceVisualRefresh: true);
                ApplyBackdropToWindow(_mainWindow, _mainWindow.IsMinimizedToTaskbar);
            }
            if (_quickWindow is not null)
            {
                ApplyThemeToWindow(_quickWindow, forceVisualRefresh: true);
                ApplyBackdropToWindow(_quickWindow, minimizedOrPaused: !_quickWindow.IsShown);
            }
        });
    }

    public void ApplyAccentColorResources()
    {
        Color baseColor = Settings.Accent switch
        {
            AccentColorPreference.Violet => Color.FromArgb(255, 139, 92, 246),
            AccentColorPreference.Blue => Color.FromArgb(255, 59, 130, 246),
            AccentColorPreference.Green => Color.FromArgb(255, 34, 197, 94),
            AccentColorPreference.Rose => Color.FromArgb(255, 244, 63, 94),
            AccentColorPreference.Amber => Color.FromArgb(255, 245, 158, 11),
            _ => s_uiSettings.GetColorValue(UIColorType.Accent)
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

    public void SyncHotkeys() => Engine.SaveSettings();

    /// <summary>Exits ONLY the isolated WinUI 3 UI process (0 MB UI RAM / 0% GPU in tray) while Engine &amp; Tray keep running.</summary>
    private void ExitUiProcessOnly()
    {
        if (_isExiting) return;
        _isExiting = true;
        CancelWarmIdleTimer();

        _ = Task.Run(async () =>
        {
            try { await DisposeAsync().ConfigureAwait(false); } catch { }
            UiDispatcher.TryEnqueue(() =>
            {
                try { _quickWindow?.ClosePermanently(); } catch { }
                try { _mainWindow?.ForceClose(); } catch { }
                Application.Current.Exit();
            });
        });
    }

    /// <summary>
    /// Coordinates a graceful full shutdown of Engine, Capture, and Supervisor before launching the
    /// verified auto-update installer/applier so all file locks and USB/BLE handles are released cleanly.
    /// </summary>
    public async Task PrepareAndLaunchUpdateAsync(Action launchInstallerAction)
    {
        if (_isExiting) return;
        _isExiting = true;
        CancelWarmIdleTimer();

        try
        {
            try
            {
                await Engine.RequestQuitAsync().ConfigureAwait(false);
            }
            catch { }

            // Brief pause so Engine saves settings, turns off lights, and Supervisor exits cleanly
            await Task.Delay(320).ConfigureAwait(false);

            // Spawn verified installer/applier BEFORE exiting UI process
            launchInstallerAction();
        }
        catch
        {
            _isExiting = false;
            throw;
        }

        await DisposeAsync().ConfigureAwait(false);
        UiDispatcher.TryEnqueue(() =>
        {
            try { _quickWindow?.ClosePermanently(); } catch { }
            try { _mainWindow?.ForceClose(); } catch { }
            Application.Current.Exit();
        });
    }

    /// <summary>Full coordinated shutdown of Engine, Capture worker, Tray Supervisor, and UI.</summary>
    public async Task QuitApplicationAsync()
    {
        if (_isExiting) return;
        _isExiting = true;
        CancelWarmIdleTimer();

        try
        {
            await Engine.RequestQuitAsync().ConfigureAwait(false);
        }
        catch { }

        await DisposeAsync().ConfigureAwait(false);
        UiDispatcher.TryEnqueue(() =>
        {
            try { _quickWindow?.ClosePermanently(); } catch { }
            try { _mainWindow?.ForceClose(); } catch { }
            Application.Current.Exit();
        });
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_mainWindow is not null)
        {
            Engine.LastMainNavTag = _mainWindow.CurrentNavTag;
        }

        IsMainWindowVisible = false;
        _mainWindow = null;
        Engine.SetMainWindowVisibility(false);

        if (_isExiting) return;

        if (Settings.MinimizeToTrayOnClose)
        {
            if (_quickWindow is { IsShown: true })
            {
                return;
            }

            if (ShouldKeepQuickControlsWarm() && _quickWindow is not null)
            {
                // Keep Quick Controls warm & trimmed in EcoQoS (exits after IdleTtl unless AlwaysWarm)
                EnterWarmParkedState();
                return;
            }

            // Exit the isolated WinUI 3 UI process cleanly when no windows remain -> 0 MB RAM / 0% GPU in tray!
            ExitUiProcessOnly();
            return;
        }

        _ = QuitApplicationAsync();
    }

    public async ValueTask DisposeAsync()
    {
        UnsubscribePowerAndVisualEvents();
        PowerEfficiencyManager.StopEnergySaverMonitoring();
        CancelWarmIdleTimer();
        _uiPipeCts.Cancel();
        if (_uiPipeTask is not null)
        {
            try { await _uiPipeTask.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false); } catch { }
        }
        _uiPipeCts.Dispose();
        await _remoteEngine.DisposeAsync().ConfigureAwait(false);
    }
}
