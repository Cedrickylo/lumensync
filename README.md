<div align="center">

<img src="src/LumenSync.App/Assets/lumensync-logo.svg" alt="LumenSync Logo" width="96" height="96" />

# LumenSync

**Lightweight, local-first native Windows 11 lighting studio unifying Robobloq USB monitor backlights and ELK-BLEDOM Bluetooth LE RGB strips.**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D6?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/en-us/download/dotnet/11.0)
[![WinUI 3](https://img.shields.io/badge/UI-WinUI%203%20(Windows%20App%20SDK%201.8)-0067C0?style=flat-square)](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/)
[![C#](https://img.shields.io/badge/Language-C%23%2015-239120?style=flat-square&logo=csharp)](https://learn.microsoft.com/en-us/dotnet/csharp/)
[![Version](https://img.shields.io/badge/Version-1.1.0-blue?style=flat-square)](CHANGELOG.md)
[![License: MIT](https://img.shields.io/badge/License-MIT-green?style=flat-square)](LICENSE)

*Pure native WinUI 3 · Zero WebView2 overhead · Zero kernel drivers · Automatic Windows Efficiency Mode (EcoQoS) · Strictly local-first*

[Features](#key-features) · [Inspirations & Sources](#inspirations--sources) · [Supported Hardware](#supported-hardware) · [Prerequisites & Files](#prerequisites--required-files) · [Build Guide](#how-to-build--run) · [Architecture](#architecture--project-structure) · [Troubleshooting](#troubleshooting)

</div>

---

## Overview

**LumenSync** is a fast, privacy-respecting desktop lighting studio built specifically for Windows 11 (with Windows 10 2004+ support). It brings together **addressable USB HID monitor backlights** (Robobloq SyncLight) and **Bluetooth LE ambient RGB strips** (ELK-BLEDOM / ELK-BLEDOB / MELK / LEDBLE / Triones) inside a single native Fluent Design interface.

Unlike Electron or WebView2-based RGB suites and bloated OEM utilities, LumenSync is written purely in **C# 15 + .NET 11 + WinUI 3** with **zero third-party NuGet dependencies** in its core and hardware layers:

- **Native performance, tiny footprint:** Uses direct Direct3D 11 / DXGI Desktop Duplication, native COM WASAPI audio loopback, pure user-mode Win32 HID, and WinRT BLE GATT APIs—no extra kernel drivers and no WebView2 runtime processes.
- **Engineered for low background usage:** Automatically activates Windows **Efficiency Mode (EcoQoS)** when idle or disconnected, unloads the XAML visual tree and Mica backdrop when minimized to the system tray, trims working-set memory and compacts the LOH, releases GPU/audio handles when unused, and caps capture FPS on battery power.
- **Strictly local-first:** All screen capture, FFT audio analysis, color palettes, routines, and lighting scenes stay on your machine. No cloud accounts, no background telemetry, and optional local integrations remain completely dormant (zero open sockets or threads) unless explicitly turned on.

---

## Inspirations & Sources

LumenSync stands on the shoulders of two standout lighting apps and open community hardware research. Both projects directly shaped its protocol layer, user experience, and problem statement:

### 1. [DynamicLight (`mskutin/DynamicLight`)](https://github.com/mskutin/DynamicLight)

**DynamicLight** is an open-source, cross-platform (Tauri + Rust) local USB monitor backlight controller for Robobloq SyncLight strips. LumenSync draws deep technical and philosophical inspiration from DynamicLight, including:

- **Robobloq USB HID Protocol Parity:** Byte-for-byte compatible HID packet encoding (`0x52 0x42` command frames, `0x82` inquiry, `0x93` init, `0x87` hardware brightness, `0x86` solid fill with tail clearing, and `0x53 0x43` addressable per-LED frames chunked into 65-byte Windows HID output reports), ported from DynamicLight's `protocol.rs`.
- **Proportional Perimeter Mapping:** Support for 1-side (top), 2-side (left/right), 3-side (arch), and 4-side (full perimeter) strip layouts with automatic proportional edge calculation and manual edge-count overrides.
- **Advanced Creative & Utility Workflows:** Multi-layer / multi-zone **Studio** compositions, 60-second offline **RGB Sequence Replay**, **Visual Comfort** flash-softening & brightness limits, `external-lux.json` ambient sensor integration, **Cross-Host USB Handoff** (cleanly releasing the HID handle for dual-PC/KVM setups), and a strict **local-first privacy** ethos.

**How LumenSync diverges:** Rather than using Tauri + WebView2 for cross-platform UI, LumenSync re-imagines these capabilities as a **Windows-native WinUI 3 + .NET 11** application with Mica backdrops, native Windows 11 system tray flyouts, direct unsafe COM DXGI/WASAPI pipelines, Windows EcoQoS Efficiency Mode, and unified multi-protocol support.

### 2. [RGB Prism (Free App)](https://apps.microsoft.com/store/search?query=RGB+Prism) *(Microsoft Store)*

**RGB Prism** is a popular Windows Microsoft Store desktop utility for controlling **ELK-BLEDOM** Bluetooth LE RGB LED strips directly from a PC without relying on clunky smartphone apps. LumenSync was inspired by RGB Prism's focus on desktop BLE ambient lighting:

- **Direct Windows BLE GATT Control:** Eliminates phone-only control for inexpensive ELK-BLEDOM / MELK Bluetooth LED strips by communicating natively over Windows Bluetooth LE (`FFF0/FFF3` with `FFE0/FFE1` fallback).
- **Hardware Color Calibration & Pin-Order Wizard:** Inspired by RGB Prism's practical approach to cheap LED strips whose physical R/G/B channels are often wired out of order or suffer from color cast, LumenSync includes an interactive **3-button Red/Green/Blue pin-order wizard** (all 6 permutations: `RGB`, `RBG`, `GRB`, `GBR`, `BRG`, `BGR`) and a full **3×3 hardware color-correction matrix** with per-channel RGB gain and gamma.
- **Music & Screen Ambient Sync for BLE Strips:** Brings screen-color matching and audio-reactive lighting to single-zone BLE ambient strips alongside onboard hardware patterns.

**How LumenSync expands on it:** While the free edition of RGB Prism restricts users to controlling a single light at a time, LumenSync is **free and open-source with unlimited multi-device control**, unifying multiple ELK-BLEDOM BLE strips and up to 8 Robobloq USB monitor backlights in one app with **Sync Groups**, **Complementary Mood (+150° ambient tint)**, and access to **29 onboard BLE hardware effects**.

### Inspiration Summary

| Capability | DynamicLight (`mskutin/DynamicLight`) | RGB Prism (Free App) | LumenSync |
| :--- | :---: | :---: | :---: |
| Robobloq USB HID (`1A86:FE07`, 1–127 LEDs) | Yes (Origin) | No | Yes (Up to 8 strips) |
| ELK-BLEDOM / MELK BLE GATT Strips | No | Yes (1 device in free tier) | Yes (Multi-device, free & open) |
| Unified USB + BLE Sync Groups & Complementary Mood | No | No | Yes |
| Studio Layers/Zones, RGB Replay, External Lux, USB Handoff | Yes (Origin) | No | Yes |
| 3×3 Color Matrix & Interactive Pin-Order Wizard | — | Yes (Inspiration) | Yes |
| UI Stack | Tauri + Rust (WebView2) | Windows Desktop | Native WinUI 3 + .NET 11 (Zero WebView2) |
| Windows EcoQoS & Tray XAML/Mica Unloading | — | — | Yes |

---

## Supported Hardware

### 1. Robobloq SyncLight USB Monitor Backlights (Addressable HID)
- **USB Identifiers:** `VID 0x1A86` / `PID 0xFE07`
- **LED Capacity:** `1` to `127` individually addressable RGB LEDs per strip
- **Multi-Device Limit:** Up to **8 simultaneous USB strips** with automatic USB port adoption on hot-plug
- **Strip Layouts:** 1-Side (Top), 2-Side (Left + Right), 3-Side (Arch), 4-Side (Full Perimeter), Clockwise or Counter-Clockwise direction, configurable start offset, and manual edge-count overrides
- **Interface Safety:** Automatically ignores the composite `MI_01` keyboard HID interface and usage page `0x01`
- **Drivers Required:** None (uses built-in Windows HID stack via `hid.dll` & `setupapi.dll`)

### 2. ELK-BLEDOM & Compatible Bluetooth LE RGB Strips (GATT)
- **Recognized Device Prefixes:** `ELK-BLEDOM`, `ELK-BLEDOB`, `ELK-BLEDDM`, `ELK-LAMPLUX`, `MELK-`, `LEDBLE-`, `Triones`
- **GATT Services & Characteristics:**
  - Primary: Service `0000fff0-0000-1000-8000-00805f9b34fb` / Write Characteristic `0000fff3-0000-1000-8000-00805f9b34fb`
  - Fallback: Service `0000ffe0-0000-1000-8000-00805f9b34fb` / Write Characteristic `0000ffe1-0000-1000-8000-00805f9b34fb`
- **Protocol Variants:** Automatic dual-frame compatibility (`Auto`) plus manual overrides for `Standard7E00` (`7E 04 04 ...`) and `Standard7E07` (`7E 07 04 ...`) firmwares
- **Rate Limiting & Delta Filtering:** Configurable `BleMaxHz` (default `18 Hz`, auto-throttled/paused in Game Mode) and color delta threshold to avoid saturating BLE adapters
- **Onboard Effects:** All **29 built-in hardware effects** (`0x80`–`0x9C`) with speed control and controller clock sync (`0x83`)

<details>
<summary><strong>Wire Protocol Technical Reference (Robobloq HID &amp; ELK-BLEDOM BLE)</strong></summary>

#### Robobloq HID Frames (`src/LumenSync.Core/Protocols/RobobloqProtocol.cs`)
- **Command Header (`0x52 0x42` / `'R','B'`):** `[0x52, 0x42, length, id, action, ...payload, checksum]` (additive byte checksum)
  - `0x82` — Device inquiry handshake (`52 42 06 02 82 1E`); response carries monitor inches (offset `+8`) and LED count (offset `+11`)
  - `0x93` — Controller init (`52 42 07 03 93 00 31`)
  - `0x87` — Hardware brightness (`0..255`)
  - `0x86` — Solid fill for active LEDs `1..count` while zeroing unused tail LEDs `count+1..254`
- **Per-LED Addressable Frame (`0x53 0x43` / `'S','C'`):** `7 + 5 * N` bytes, split into **65-byte Windows HID output reports** (`0x00` report ID + up to 64 payload bytes)

#### ELK-BLEDOM 9-Byte BLE Frames (`src/LumenSync.Core/Protocols/ElkBledomProtocol.cs`)
- **Power On (`7E 00` / `7E 07`):** `7E 04 04 F0 00 01 FF 00 EF` / `7E 07 04 FF FF FF 00 FF EF`
- **Power Off (`7E 00` / `7E 07`):** `7E 04 04 00 00 00 FF 00 EF` / `7E 07 04 00 00 00 00 FF EF`
- **RGB Color:** `7E [00|07] 05 03 [R] [G] [B] [00|10] EF` (channel-remapped per `ChannelOrder`)
- **Brightness (`0..100`):** `7E 00 01 [pct] 00 00 00 00 EF`
- **Hardware Effect (`0x80..0x9C`):** `7E 00 03 [effectId] 03 00 00 00 EF`
- **Effect Speed (`0..100`):** `7E 00 02 [speed] 00 00 00 00 EF`
- **Clock Sync:** `7E 00 83 [hour] [min] [sec] [dayOfWeek 1..7] 00 EF`

</details>

---

## Key Features

### 11 Unified Lighting Modes
| Mode | Description |
| :--- | :--- |
| **Color** | Static RGB, Hex, HSV color ring, Kelvin color temperature (`1800K–10000K` via Tanner Helland approximation), RGB bias gains, Quick Colors, and a 2-second desktop pixel eyedropper. |
| **Screen** | Real-time screen ambient sync using **GPU-accelerated DXGI Desktop Duplication** (with automatic Win32 GDI fallback for specific windows/regions). Features a 48×27 sampling grid, automatic black-bar detection, saturation boost, gamma, custom crop, and BLE sampling modes (`DominantScreen`, `Top/Bottom/Left/RightEdge`, `SyncGroupAverage`, `ComplementaryMood`). |
| **Music** | Zero-dependency **1024-point Radix-2 FFT** with Hann windowing and 32 logarithmic bands (`40 Hz – 12 kHz`) over native COM **WASAPI** (system loopback or microphone). Includes 4 visual styles (`Spectrum`, `Bass`, `Level`, `Wave`), adaptive bass beat detection, gain, noise gate, and release smoothing. |
| **Blend** | Real-time weighted blend combining Screen capture and Music FFT reactivity. |
| **Effects** | 5 smooth software-rendered procedural animations: `ColorFlow`, `Aurora`, `Breathe`, `Comet`, and `Ember` with customizable palettes, speed, scale, and direction. |
| **Studio** | Multi-layer, multi-zone LED composer supporting up to **4 effect layers** (`Solid`, `Gradient`, `Wave`, `Breathe`, `ColorSequence` with `Normal`, `Add`, `Multiply`, `Screen` blend ops) mapped across up to **16 addressable zones** (all, range, indices, or individual monitor edges) with Undo/Cancel/Apply. |
| **Replay** | Record up to **60 seconds** of live LED output to local JSON (`sequences/seq_*.json`) and loop it offline with zero CPU/GPU capture load and automatic LED-count remapping across different strips. |
| **BLE Hardware FX** | Direct control of all **29 ELK-BLEDOM onboard controller patterns** (Static, Jump, Crossfade, Breathe, Strobe) + speed control—zero continuous BLE bandwidth once started. |
| **Circadian** | Smooth time-of-day Kelvin color temperature and brightness progression across daytime, sunset, and night windows. |
| **PC Load** | Live CPU (`GetSystemTimes`) and RAM (`GlobalMemoryStatusEx`) visualization as a thermal gradient or bar meter. |
| **Off** | Smooth ease-out fade to dark (`0, 0, 0`) while keeping device configuration ready. |

### Multi-Device Freedom & Synchronization
- **Independent by Default:** Every USB strip and BLE light maintains its own mode, brightness, calibration, and tuning.
- **Sync Groups:** Optionally link any mix of USB and BLE devices to share modes and scenes in lockstep.
- **Complementary Mood:** Automatically computes a softened **+150° split-complementary ambient tint** for paired room/desk BLE strips relative to your monitor backlight.

### Game Mode & Opt-In Telemetry
- **Auto Fullscreen/Borderless Detection:** Detects games via `SHQueryUserNotificationState`, window rect/style heuristics, and a user process whitelist.
- **Direct-React Performance:** Switches to low-latency DXGI capture, optional Direct-React response curve, configurable Game Mode FPS, pauses UI preview updates, and optionally throttles or pauses BLE writes.
- **Opt-In CS2 Game State Integration (GSI):** Disabled by default (zero sockets/threads). When enabled, hosts a local `127.0.0.1` `HttpListener` with a generated auth token and one-click `.cfg` exporter to trigger temporary lighting cues on `damage`, `kill`, `round_start`, `bomb_planted`, and `bomb_exploded`.

### Calibration, Scenes & Routines
- **Guided Strip Calibration (with 5-minute safety auto-restore):** Auto-detect LED count & monitor inches via `0x82` inquiry, test **LED #1**, highlight monitor sides (**Left = Red, Top = Blue, Right = Green, Bottom = Amber**), step through individual LEDs, or release the USB handle for **Cross-Host USB Handoff**.
- **ELK-BLEDOM Calibration:** 3-button raw Red/Green/Blue pin-order wizard + 3×3 color matrix + RGB gain & gamma.
- **Scenes & Palettes:** Built-in starter scenes (`Warm Desk`, `Cinema`, `Neon`, `Ocean`) and palettes (`Studio Warm`, `Deep Ocean`, `Ember Hearth`, `Nord Frost`), up to **6 favorite scenes** pinned to Quick Controls, global Windows hotkeys (`RegisterHotKey`), **k-means wallpaper/image palette extraction** (up to 8 colors via WinRT `BitmapDecoder`), and JSON import/export with conflict preview and automatic pre-import backup.
- **Routines & Automation:** Weekday schedules, foreground app process rules, **Focus/Break Pomodoro timer** with lighting cues, **Quiet Hours** brightness cap, and **Ambient Light Sensor (ALS)** support (hardware WinRT `LightSensor`, `external-lux.json` file polling, or manual lux slider with manual-edit override).

### Visual Comfort & Windows 11 Efficiency
- **Critically Damped Spring Smoothing (`DeviceColorSmoother`):** Per-LED floating-point `SmoothDamp` interpolation removes first-frame jumps and 8-bit color banding with zero overshoot.
- **Visual Comfort Limiter:** Configurable maximum brightness cap, minimum ambient glow floor, flash-softening slew rate limiter, and smooth cubic ease-out transitions.
- **System Lifecycle Awareness:** Independently configurable turn-off behavior on system sleep, display sleep (`GUID_CONSOLE_DISPLAY_STATE`), session lock (`WTSRegisterSessionNotification`), and app quit.
- **Native Windows 11 Experience:** Mica `BaseAlt` backdrop, extended title bar, adaptive `NavigationView` + `BreadcrumbBar`, custom accent themes (`System`, `Violet`, `Blue`, `Green`, `Rose`, `Amber`), density presets, and a `400×560` **Quick Controls** borderless Mica flyout anchored above the system tray.

---

## Architecture & Project Structure

LumenSync uses a clean 3-layer architecture that keeps all lighting math, protocols, and DSP completely decoupled from Windows APIs and WinUI 3:

```mermaid
flowchart TB
    subgraph App["LumenSync.App (WinUI 3 · net11.0-windows10.0.22621.0 · x64)"]
        UI["MainWindow · QuickControlsWindow · 8 Fluent Pages"]
        Ctrl["AppController (Theme, Accent, Lifecycle, Tray Bridge)"]
    end

    subgraph HW["LumenSync.Hardware (Zero External NuGets · Win32/COM/WinRT)"]
        Engine["LumenSyncEngine (Async Render Loop · Routines · Sync Groups · Recording)"]
        HID["RobobloqHidTransport (hid.dll · setupapi.dll)"]
        BLE["ElkBledomBleTransport (WinRT BLE GATT)"]
        Cap["DxgiScreenDuplicator (D3D11/DXGI) + ScreenSampler (GDI Fallback)"]
        Aud["WasapiAudioCapturer (COM Loopback / Mic)"]
        Sys["NativeWin32TrayHost · PowerEfficiencyManager (EcoQoS) · Sensors · CS2 GSI"]
    end

    subgraph Core["LumenSync.Core (Pure net11.0 · Zero Dependencies)"]
        Proto["RobobloqProtocol & ElkBledomProtocol"]
        DSP["EffectRenderer · DeviceColorSmoother · AudioFftAnalyzer (1024-pt FFT)"]
        Store["SettingsStore · Models · LumenSyncIconGenerator"]
    end

    UI --> Ctrl --> Engine
    Engine --> HID & BLE & Cap & Aud & Sys
    HW --> Core
    Tests["LumenSync.Tests (xUnit)"] --> Core
```

### Repository Directory Layout

```text
lumensync/
├── Directory.Build.props                # Shared C# 15, Nullable, Unsafe, Deterministic & Version 1.0.0 settings
├── LumenSync.sln                        # Visual Studio 17 solution (4 projects)
├── .gitignore
├── README.md
├── CHANGELOG.md
├── CONTRIBUTING.md
├── CODE_OF_CONDUCT.md
├── SECURITY.md
├── LICENSE
├── .github/
│   ├── PULL_REQUEST_TEMPLATE.md
│   ├── ISSUE_TEMPLATE/
│   │   ├── bug_report.md
│   │   ├── feature_request.md
│   │   ├── hardware_support.md
│   │   └── config.yml
│   └── workflows/
│       └── release.yml                  # Automated Windows x64 test, build, packaging & GitHub Release workflow
├── installer/
│   ├── LumenSync.iss                    # Inno Setup 6.7+ per-user Windows 11 dark-mode installer
│   ├── build-installer.ps1              # Automated trimmed Release build, smoke test & ISCC packager
│   └── assets/
│       ├── wizard-sidebar.png           # Installer wizard sidebar graphic
│       └── wizard-small.png             # Installer wizard header graphic
├── src/
│   ├── LumenSync.Core/                  # Platform-agnostic models, protocols, DSP, effects, persistence
│   │   ├── LumenSync.Core.csproj        # net11.0 (0 external NuGet packages)
│   │   ├── Engine/                      # AudioFftAnalyzer, ColorSmoother, EffectRenderer, SettingsStore, LumenSyncJsonContext
│   │   ├── Icons/                       # LumenSyncIconGenerator (procedural multi-size .ico generator)
│   │   ├── Models/                      # RgbColor, LightingModels, DeviceModels, Scene/Routine/Studio/Sequence
│   │   └── Protocols/                   # RobobloqProtocol, ElkBledomProtocol
│   ├── LumenSync.Hardware/              # Native Windows transports, capture, audio, sensors & tray host
│   │   ├── LumenSync.Hardware.csproj    # net11.0-windows10.0.22621.0 (0 external NuGet packages)
│   │   ├── Audio/                       # WasapiAudioCapturer
│   │   ├── Capture/                     # DxgiScreenDuplicator, ScreenSampler
│   │   ├── Devices/                     # ILightDeviceTransport, RobobloqHidTransport, ElkBledomBleTransport
│   │   ├── Engine/                      # LumenSyncEngine
│   │   ├── Integrations/                # OptInIntegrationsHost (CS2 GSI)
│   │   ├── Sensors/                     # AmbientAndAppWatcher, SystemTelemetryWatcher
│   │   └── System/                      # NativeWin32TrayHost, PowerEfficiencyManager, ProceduralIconFactory
│   └── LumenSync.App/                   # Unpackaged WinUI 3 desktop application
│       ├── LumenSync.App.csproj         # net11.0-windows10.0.22621.0, WinExe, x64, Windows App SDK 1.8
│       ├── app.manifest                 # PerMonitorV2 DPI awareness, asInvoker, Win10/11 compatibility
│       ├── Assets/
│       │   ├── lumensync.ico            # Application & installer icon
│       │   └── lumensync-logo.svg       # Vector app logo for documentation & GitHub README
│       ├── App.xaml / App.xaml.cs       # Global styles, single-instance mutex, --minimized CLI, crash logger
│       ├── MainWindow.xaml / .cs        # Mica BaseAlt shell, NavigationView, BreadcrumbBar, status bar
│       ├── Pages/                       # Home, Control, Scenes, Studio, Routines, Devices, Settings, About
│       ├── Services/                    # AppController, PageTransitionHelper
│       └── Windows/                     # QuickControlsWindow (tray flyout)
└── tests/
    └── LumenSync.Tests/                 # xUnit test suite
        ├── LumenSync.Tests.csproj       # net11.0 (xUnit 2.9.2)
        └── ProtocolAndEngineTests.cs    # Protocol frames, FFT, smoother, geometry, icons, modes tests
```

---

## Prerequisites & Required Files

### 1. Runtime Prerequisites *(to run framework-dependent builds or the installer)*

LumenSync builds as a compact, unpackaged framework-dependent WinUI 3 app (`SelfContained=false`, `WindowsAppSDKSelfContained=false`) to keep disk and memory usage minimal. Target machines need:

| Requirement | Minimum / Recommended Version | Download / Notes |
| :--- | :--- | :--- |
| **Operating System** | Windows 10 (Build 19041 / 2004) or **Windows 11 (x64)** | Windows 11 22H2+ recommended for Mica `BaseAlt` and EcoQoS |
| **.NET 11.0 Desktop Runtime (x64)** | `11.0.x` | [Download .NET 11 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) |
| **Windows App Runtime (x64)** | `1.8.x` | [Download Windows App Runtime 1.8](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| **Bluetooth 4.0+ LE Adapter** | Optional | Required only for ELK-BLEDOM / MELK BLE strips |

### 2. Development & Build Prerequisites *(to compile from source)*

| Requirement | Version | Required For |
| :--- | :--- | :--- |
| **.NET 11.0 SDK (x64)** | `11.0.x` (includes `net11.0-windows10.0.22621.0` targeting pack on Windows) | Building, testing & publishing all projects |
| **Windows 10/11 SDK** | `10.0.22621.0` (targeting pack auto-restored by .NET 11 SDK) | Compiling `LumenSync.Hardware` and `LumenSync.App` |
| **Git** | Any recent version | Cloning the repository |
| **Visual Studio 2026** *(optional)* | `18.12+` with **.NET desktop development** & **Windows application development (WinUI 3)** workloads | IDE development, XAML hot reload & debugging |
| **PowerShell** | Windows PowerShell `5.1+` | Running `installer\build-installer.ps1` |
| **Inno Setup** *(optional)* | **6.4+** (**6.7+** recommended for `WizardStyle=modern dark`) | Building the Windows installer (`dist\LumenSync-Setup-1.0.0-x64.exe`) |

### 3. NuGet Dependencies *(restored automatically via `dotnet restore`)*

| Project | Target Framework | External NuGet Packages |
| :--- | :--- | :--- |
| `LumenSync.Core` | `net11.0` | *None (0 external dependencies)* |
| `LumenSync.Hardware` | `net11.0-windows10.0.22621.0` | *None (0 external dependencies)* |
| `LumenSync.App` | `net11.0-windows10.0.22621.0` | `Microsoft.WindowsAppSDK.WinUI` (`1.8.260204000`), `Microsoft.WindowsAppSDK.Runtime` (`1.8.260209005`) |
| `LumenSync.Tests` | `net11.0` | `Microsoft.NET.Test.Sdk` (`17.11.1`), `xunit` (`2.9.2`), `xunit.runner.visualstudio` (`2.8.2`) |

> **Why modular Windows App SDK packages?** `LumenSync.App.csproj` intentionally references only `Microsoft.WindowsAppSDK.WinUI` and `Microsoft.WindowsAppSDK.Runtime`, omitting unused AI, ML/OnnxRuntime, Widgets, and WebView2 projections.

### 4. Required Repository & Asset Files

Make sure all of the following files are present before building or packaging (all are tracked in this repository):

- **Solution & Build Props:**
  - `LumenSync.sln`
  - `Directory.Build.props`
  - `src\LumenSync.Core\LumenSync.Core.csproj`
  - `src\LumenSync.Hardware\LumenSync.Hardware.csproj`
  - `src\LumenSync.App\LumenSync.App.csproj`
  - `tests\LumenSync.Tests\LumenSync.Tests.csproj`
- **App Manifest & Icon Asset:**
  - `src\LumenSync.App\app.manifest` *(required for `PerMonitorV2` DPI awareness and Windows 10/11 OS context)*
  - `src\LumenSync.App\Assets\lumensync.ico` *(required as `<ApplicationIcon>` during build and `SetupIconFile` during installer packaging)*
- **Installer Script & Wizard Graphics *(required only when building the `.exe` installer)*:**
  - `installer\build-installer.ps1`
  - `installer\LumenSync.iss`
  - `installer\assets\wizard-sidebar.png`
  - `installer\assets\wizard-small.png`

*(Runtime tray icons and app data in `%LOCALAPPDATA%\LumenSync\` are generated automatically on first launch by `LumenSyncIconGenerator` and `SettingsStore`—no manual setup required.)*

---

## How to Build & Run

### Step 1: Clone the Repository

```powershell
git clone https://github.com/cedrickylo/lumensync.git
cd lumensync
```

### Step 2: Verify Your Environment

Confirm the .NET 11 SDK is installed on your Windows x64 machine:

```powershell
dotnet --info
```

Verify you see an `11.0.x` SDK under `.NET SDKs installed` and an `x64` Windows host.

### Step 3: Restore Dependencies

```powershell
dotnet restore LumenSync.sln
```

### Step 4: Build the Solution

#### Option A — Using the .NET CLI (PowerShell / Windows Terminal)

```powershell
# Build the entire solution (Core, Hardware, App [x64], and Tests)
dotnet build LumenSync.sln -c Debug

# Or build the WinUI 3 app directly for x64 (Debug or Release)
dotnet build src\LumenSync.App\LumenSync.App.csproj -p:Platform=x64 -c Debug
dotnet build src\LumenSync.App\LumenSync.App.csproj -p:Platform=x64 -c Release
```

#### Option B — Using Visual Studio 2026

1. Open `LumenSync.sln` in Visual Studio 2026 (v18.12+).
2. In the toolbar, select **`Debug`** (or **`Release`**) and ensure **`LumenSync.App`** is set as the **Startup Project** (it maps automatically to **`x64`** in the solution).
3. Press **`Ctrl+Shift+B`** to build or **`F5`** to run with the debugger attached.

### Step 5: Run Unit Tests

Run the xUnit test suite (`LumenSync.Tests`) to verify Robobloq HID & ELK-BLEDOM BLE packet encoding, inquiry parsing, 1024-pt FFT analysis, color smoothing, geometry mapping, comfort limiting, and procedural icon generation:

```powershell
dotnet test tests\LumenSync.Tests\LumenSync.Tests.csproj
```

### Step 6: Run LumenSync

```powershell
# Launch the WinUI 3 app via dotnet CLI
dotnet run --project src\LumenSync.App\LumenSync.App.csproj -p:Platform=x64 -c Debug

# Or launch the compiled executable directly
.\src\LumenSync.App\bin\x64\Debug\net11.0-windows10.0.22621.0\win-x64\LumenSync.exe

# Launch silently minimized to the system tray (same flag used by Windows autostart)
.\src\LumenSync.App\bin\x64\Debug\net11.0-windows10.0.22621.0\win-x64\LumenSync.exe --minimized
```

### Step 7: Publish & Package the Windows Installer *(Optional)*

#### A. Automated Compact Release + Windows 11 Dark-Mode Installer (`Inno Setup 6`)

The repository includes an end-to-end release pipeline at [`installer/build-installer.ps1`](installer/build-installer.ps1). It automatically:
1. Stops any running `LumenSync.exe` instance.
2. Generates a safely trimmed `Microsoft.Windows.SDK.NET.dll` (~0.56 MB vs. ~24.88 MB untrimmed) with WinUI/WinRT assemblies rooted.
3. Clean-builds a framework-dependent `Release` `x64` bundle, swaps in the trimmed WinRT projection DLL, and strips `.pdb` symbols and unused WebView2 DLLs.
4. Runs a **live launch smoke test** against the staged `LumenSync.exe` and checks `%LOCALAPPDATA%\LumenSync\crash.log` for zero startup errors.
5. Compiles the per-user (`PrivilegesRequired=lowest`, zero UAC) `lzma2/ultra64` installer using Inno Setup 6 (`ISCC.exe`).

```powershell
# Builds compact online installer (reads <Version> from Directory.Build.props automatically)
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1

# Also builds the offline all-in-one installer (bundles .NET 11 Desktop Runtime + Windows App Runtime 1.8) and portable ZIP
powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -BuildOfflineInstaller -CreatePortableZip
```

**Outputs:**
- `dist\LumenSync-Setup-<Version>-x64.exe` *(Online compact installer — auto-fetches missing runtimes via WinGet)*
- `dist\LumenSync-Setup-Offline-<Version>-x64.exe` *(Offline installer — embeds official Microsoft runtimes for zero-internet setup)*
- `dist\LumenSync-Portable-<Version>-x64.zip` *(when `-CreatePortableZip` is passed)*

#### B. Standalone Trimmed Self-Contained Folder Publish *(no .NET 11 runtime required on target PC)*

```powershell
dotnet publish src\LumenSync.App\LumenSync.App.csproj `
  -p:Platform=x64 `
  -c Release `
  -r win-x64 `
  -p:SelfContained=true `
  -p:PublishTrimmed=true `
  -p:TrimMode=partial `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o dist\publish
```

> **Note:** Even with `-p:SelfContained=true`, `WindowsAppSDKSelfContained` defaults to `false` in `LumenSync.App.csproj`. Add `-p:WindowsAppSDKSelfContained=true` if you also want to bundle the Windows App Runtime inside `dist\publish`.

#### C. Automated GitHub Releases (GitHub Actions)

GitHub Releases are automated via [`.github/workflows/release.yml`](.github/workflows/release.yml):

- **Tag-triggered:** Push any SemVer tag prefixed with `v` (for example `v1.0.0`, `v1.1.0`, or `v1.2.0-rc.1`) — directly to GitHub or mirrored automatically from Bitbucket via `bitbucket-pipelines.yml`.
- **Manual trigger:** Run **Actions → Release → Run workflow** in GitHub to build and publish (or update) a release, optionally as a draft or prerelease.

The workflow stamps the pushed tag version into `Directory.Build.props` in the CI workspace (never committing back to `main`), runs the `LumenSync.Tests` suite on `windows-latest`, builds the trimmed Release bundle and Inno Setup dark-mode installer, packages a compact portable `.zip`, generates `SHA256SUMS.txt` and release notes (using the matching `CHANGELOG.md` entry if present, or automatically categorizing commits via [`scripts/generate-changelog.ps1`](scripts/generate-changelog.ps1)), and publishes all assets to the GitHub Release:
- `LumenSync-Setup-<version>-x64.exe` *(Online compact installer)*
- `LumenSync-Setup-Offline-<version>-x64.exe` *(Offline installer with bundled prerequisites)*
- `LumenSync-Portable-<version>-x64.zip`
- `SHA256SUMS.txt`

---

## Configuration & Runtime Data

All user data is stored locally under **`%LOCALAPPDATA%\LumenSync\`** (accessible anytime via **About → Open Data Folder**):

| File / Folder | Purpose |
| :--- | :--- |
| `settings.json` | Devices, calibrations, sync groups, scenes, palettes, schedules, app rules, and preferences (written atomically via `.tmp` swap). |
| `icons\` | Procedurally generated multi-size `lumensync.ico` and 6 theme-aware tray icons (`ConnectedActive`, `ConnectedStandby`, `Disconnected` × `dark`/`light`). |
| `sequences\` | Saved offline 60-second RGB sequence JSON recordings (`seq_*.json`). |
| `external-lux.json` | Optional DynamicLight-compatible ambient lux input file. |
| `gamestate_integration_lumensync.cfg` | Exported Counter-Strike 2 GSI configuration file (generated only if you click Export in Settings). |
| `crash.log` | Unhandled exception and startup diagnostics log. |

### External Ambient Lux Sensor (`external-lux.json`)

If your PC does not have a built-in hardware light sensor, any external script or smart-home bridge can write ambient lux readings to `%LOCALAPPDATA%\LumenSync\external-lux.json` (max 1 KiB; readings older than 30 seconds are treated as stale):

```json
{
  "lux": 120.5,
  "timestamp": 1735200000
}
```

### Opt-In Counter-Strike 2 Game State Integration (GSI)

1. Open **Settings → Game Mode → CS2 Game State Integration** and enable the listener (bound strictly to `127.0.0.1`).
2. Click **Export CS2 Config** to generate `gamestate_integration_lumensync.cfg` with a locally generated auth token.
3. Copy that `.cfg` file into your CS2 config directory (`...\Counter-Strike Global Offensive\game\csgo\cfg\`).

---

## Keyboard Shortcuts & System Tray Controls

| Input | Action |
| :--- | :--- |
| **Left-click tray icon** | Open the **Quick Controls** borderless Mica flyout above the taskbar |
| **Double-click tray icon** | Restore and focus the main LumenSync window |
| **Right-click tray icon** | Open native Windows dark-mode tray menu |
| **`Ctrl + 1`** | Navigate to **Home** |
| **`Ctrl + 2`** | Navigate to **Scenes & Palettes** |
| **`Ctrl + 3`** | Navigate to **Device setup** |
| **`Ctrl + 4`** | Navigate to **Settings** |
| **`Escape`** *(in Quick Controls)* | Dismiss the Quick Controls flyout |
| **Custom Scene Hotkeys** | Configure global Windows hotkeys per scene on the **Scenes & Palettes** page |

---

## Troubleshooting

<details>
<summary><strong>App fails to start or exits immediately after building/installing</strong></summary>

1. Verify both **.NET 11.0 Desktop Runtime (x64)** and **Windows App Runtime 1.8 (x64)** are installed.
2. Check `%LOCALAPPDATA%\LumenSync\crash.log` for stack traces or missing runtime messages.
3. Ensure you built with `-p:Platform=x64` (`LumenSync.App` targets `win-x64` exclusively).

</details>

<details>
<summary><strong>Robobloq USB backlight is not detected</strong></summary>

1. Verify the strip uses controller `VID 0x1A86` / `PID 0xFE07` in Windows Device Manager.
2. Make sure another RGB controller app (such as DynamicLight or the vendor app) is not holding an exclusive handle to the HID interface.
3. Use **Device setup → Refresh USB**, or if switching between two PCs, use **Cross-Host USB Handoff** to cleanly release/reclaim the device.

</details>

<details>
<summary><strong>ELK-BLEDOM Bluetooth strip connects but shows wrong colors or ignores power commands</strong></summary>

1. **Wrong colors:** Open **Device setup → Calibrate** on your BLE strip and run the **3-button Red / Green / Blue Pin-Order Wizard** to select the exact channel order (`RGB`, `RBG`, `GRB`, `GBR`, `BRG`, or `BGR`).
2. **Power toggle ignored:** Switch the **Protocol Variant** between `Auto`, `Standard7E00` (`7E 04 04`), and `Standard7E07` (`7E 07 04`) to match your controller's firmware.
3. **Device not appearing in scan:** Ensure Bluetooth is enabled in Windows Settings, power-cycle the strip, and close any phone lighting app currently connected to the strip (BLE peripherals accept only one active central connection at a time).

</details>

<details>
<summary><strong><code>build-installer.ps1</code> cannot find <code>ISCC.exe</code></strong></summary>

Install **Inno Setup 6.4+** (**6.7+** recommended for Windows 11 dark-mode wizard styling) from [jrsoftware.org/isinfo.php](https://jrsoftware.org/isinfo.php) into one of the standard locations checked by the script:
- `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`
- `C:\Program Files (x86)\Inno Setup 6\ISCC.exe`
- `C:\Program Files\Inno Setup 6\ISCC.exe`

</details>

---

## Contributing & Community

Contributions, bug reports, and new hardware protocol additions are warmly welcome!

- **Contributing Guide:** See [CONTRIBUTING.md](CONTRIBUTING.md) for development workflow, architecture guidelines, coding conventions, and PR expectations.
- **Changelog:** Track releases and updates in [CHANGELOG.md](CHANGELOG.md).
- **Security & Privacy Policy:** Review our local-first threat model and vulnerability disclosure process in [SECURITY.md](SECURITY.md).
- **Code of Conduct:** Please read [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) before participating.
- **Exporting Diagnostics for Bug Reports:** Click **About → Export Diagnostics** inside LumenSync to generate a privacy-scrubbed JSON report (`lumensync-report-YYYYMMDD-HHmm.json`) before opening an issue.

---

## License

This project is licensed under the **MIT License** — see [LICENSE](LICENSE) for details.

*LumenSync is an independent open-source project and is not affiliated with, endorsed by, or sponsored by Robobloq, Microsoft, or the creators of DynamicLight or RGB Prism.*
