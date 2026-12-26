# Changelog

All notable changes to **LumenSync** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [1.0.0] - 2026-12-26

### Added

#### Core Architecture & Native Windows 11 Experience
- Native **WinUI 3 + .NET 11** unpackaged x64 desktop studio (`Windows App SDK 1.8`, C# 15, source-generated `System.Text.Json`, zero WebView2 overhead, zero external NuGet dependencies in `Core` and `Hardware`).
- **Mica `BaseAlt`** main window (`MainWindow`) with extended title bar, adaptive `NavigationView`, live connected-light sidebar indicators, Windows 11 Settings-style `BreadcrumbBar`, custom accent themes (`System`, `Violet`, `Blue`, `Green`, `Rose`, `Amber`), and density presets.
- Borderless Mica **Quick Controls** system tray flyout (`400×560`) with `Keep on top` pinning, target device switcher, 5 quick modes, live mini strip preview, brightness slider, and up to 6 Favorite scenes.
- Pure Win32 system tray host (`NativeWin32TrayHost`) with dark-mode context menu, procedural multi-size & theme-aware `.ico` generation (`LumenSyncIconGenerator`), single-instance window wake, USB hot-plug detection, display/sleep/lock lifecycle hooks, and global scene hotkeys.
- Automatic Windows **Efficiency Mode (EcoQoS)**, working-set/LOH memory trimming, XAML/Mica unloading while hidden in tray, lazy GPU/audio handle cleanup, and battery-saver FPS capping (`PowerEfficiencyManager`).

#### Hardware & Protocol Support
- **Robobloq SyncLight USB HID** (`VID 0x1A86`, `PID 0xFE07`, 1–127 addressable LEDs, up to 8 simultaneous strips) with byte-for-byte compatible `0x52 0x42` / `0x53 0x43` 65-byte HID output reports, `0x82` hardware auto-detect inquiry, `MI_01` keyboard interface filtering, and automatic USB port adoption.
- **ELK-BLEDOM / ELK-BLEDOB / ELK-BLEDDM / ELK-LAMPLUX / MELK / LEDBLE / Triones BLE GATT** support (`FFF0/FFF3` with `FFE0/FFE1` fallback, dual `7E 00` / `7E 07` power variants, `WriteWithoutResponse`, rate limiting, delta filtering, and all 29 onboard hardware effects `0x80`–`0x9C`).
- Independent per-device control by default, optional **Sync Groups**, and **Complementary Mood** (+150° split-complementary ambient tint for paired BLE strips).

#### Lighting Modes, DSP & Creative Tools
- **11 Lighting Modes:** `Color` (RGB/Hex/HSV/Kelvin 1800K–10000K + desktop eyedropper), `Screen` (GPU DXGI Desktop Duplication + GDI fallback, 48×27 grid, auto black-bar detection, 1/2/3/4-side mapping), `Music` (1024-pt Radix-2 WASAPI FFT, 32 log bands, 4 visual styles, adaptive beat detection), `Blend`, `Effects` (`ColorFlow`, `Aurora`, `Breathe`, `Comet`, `Ember`), `Studio` (up to 4 layers × 16 zones), `Replay` (60s offline RGB sequence recording & playback), `BleHardwareEffect`, `Circadian`, `PcLoad`, and `Off`.
- **Guided Calibration:** Physical strip LED #1 / side highlight / per-LED step testing with 5-minute safety auto-restore, **Cross-Host USB Handoff**, ELK-BLEDOM 3-button RGB pin-order wizard (`RGB/RBG/GRB/GBR/BRG/BGR`), and 3×3 hardware color-correction matrix.
- **Scenes, Palettes & Routines:** Starter scenes & palettes, k-means wallpaper/image palette extraction, JSON export & conflict-previewed import with automatic backup, weekday schedules, foreground app rules, Focus/Break Pomodoro timer, Quiet Hours, and hardware/file (`external-lux.json`)/manual Ambient Light Sensor support.
- **Game Mode & Opt-In CS2 GSI:** Automatic fullscreen/borderless game detection, Direct-React response curve, BLE throttle/pause, process whitelist, and strictly opt-in `127.0.0.1` Counter-Strike 2 Game State Integration with `.cfg` exporter.
- **Visual Comfort:** Per-LED `DeviceColorSmoother` critically damped spring interpolation, max brightness cap, minimum ambient glow, and flash-softening slew-rate limiter.

#### Testing & Distribution
- Comprehensive xUnit test suite (`LumenSync.Tests`) covering protocols, FFT, color smoothing, geometry, visual comfort, icon generation, and modes.
- Per-user Windows 11 dark-mode **Inno Setup 6** installer (`installer/LumenSync.iss`) and automated trimmed release & smoke-test pipeline (`installer/build-installer.ps1`).
