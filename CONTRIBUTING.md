# Contributing to LumenSync

Thank you for your interest in contributing to **LumenSync**! Whether you are fixing a bug, adding support for a new USB HID or BLE GATT lighting controller, refining WinUI 3 layouts, or improving documentation, your help is appreciated.

## Code of Conduct

Please read and follow our [Code of Conduct](CODE_OF_CONDUCT.md) in all interactions within this repository.

---

## Development Setup

### Prerequisites
- **Windows 10 (build 19041+) or Windows 11 (x64)**
- **.NET 11.0 SDK (x64)**
- **Windows App Runtime 1.8 (x64)** (required at runtime for unpackaged WinUI 3 builds)
- **Visual Studio 2026 (18.12+)** with the *.NET desktop development* / *Windows application development (WinUI 3)* workload, or your preferred editor + `dotnet` CLI
- *(Optional)* **Inno Setup 6.4+ / 6.7+** if testing installer changes

### First Build & Test

```powershell
git clone https://github.com/cedrickylo/lumensync.git
cd lumensync
dotnet restore LumenSync.sln
dotnet build LumenSync.sln -c Debug
dotnet test tests\LumenSync.Tests\LumenSync.Tests.csproj
```

---

## Architecture Boundaries

Please respect the separation of concerns across the three source projects:

1. **`src/LumenSync.Core` (`net11.0`)**
   - Must stay **100% platform-agnostic** with **zero external NuGet dependencies**.
   - Houses domain models, binary protocol encoders/decoders (`RobobloqProtocol`, `ElkBledomProtocol`), effect rendering, spring smoothing, FFT math, JSON settings persistence, and procedural icon generation.
   - All pure logic belongs here so it can be unit-tested quickly in `tests/LumenSync.Tests`.

2. **`src/LumenSync.Hardware` (`net11.0-windows10.0.22621.0`)**
   - Must remain free of WinUI 3 UI dependencies and external NuGet bloat.
   - Houses native Win32/COM/WinRT hardware transports, DXGI/GDI screen capture, WASAPI audio capture, sensors, EcoQoS/power management, system tray hosting, opt-in integrations, and `LumenSyncEngine`.

3. **`src/LumenSync.App` (`net11.0-windows10.0.22621.0`, `x64`, `UseWinUI=true`)**
   - Native WinUI 3 presentation layer only.
   - Keep zero WebView2 usage and avoid adding unnecessary Windows App SDK projections.
   - Preserve low background resource usage: unload heavy resources when hidden in the system tray and keep UI preview updates throttled.

---

## Coding Conventions

- **C# 15** with `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, and `<Deterministic>true</Deterministic>` (configured in `Directory.Build.props`).
- Keep `unsafe` blocks tightly scoped to COM vtable calls, GDI DIB buffers, and WASAPI audio buffer pointers in `LumenSync.Hardware`.
- Avoid per-frame heap allocations inside hot render/DSP loops (`EffectRenderer`, `DeviceColorSmoother`, `AudioFftAnalyzer`, `ScreenSampler`).
- Preserve **local-first privacy**: never add telemetry, cloud calls, or always-on network listeners. Any optional local integration must bind to loopback (`127.0.0.1`) and stay disabled by default.
- Respect user visual comfort settings (brightness cap, flash softening, smooth transitions, reduced motion / `UISettings.AnimationsEnabled`).

---

## Adding Support for New Hardware

If you want to contribute a new USB HID or Bluetooth LE lighting device:

1. Add a pure, deterministic packet encoder/decoder in `src/LumenSync.Core/Protocols/`.
2. Add comprehensive byte-level unit tests in `tests/LumenSync.Tests/ProtocolAndEngineTests.cs` covering handshake, power, color, brightness, and edge cases.
3. Implement `ILightDeviceTransport` in `src/LumenSync.Hardware/Devices/`.
4. Document the exact VID/PID or GATT Service/Characteristic UUIDs, channel order behavior, and tested firmware revisions in your pull request.

---

## Pull Request Process

1. Fork the repository and create a focused branch from `main` (e.g., `feat/my-feature` or `fix/ble-reconnect`).
2. Keep commits clean and descriptive.
3. Verify before opening a PR:
   - `dotnet build LumenSync.sln -c Release` succeeds with zero new errors.
   - `dotnet test tests\LumenSync.Tests\LumenSync.Tests.csproj` passes completely.
   - If modifying `installer/` or `LumenSync.App.csproj` trimming rules, test `installer\build-installer.ps1` and verify `crash.log` is clean.
4. Fill out the [Pull Request Template](.github/PULL_REQUEST_TEMPLATE.md), including screenshots or short recordings for UI changes and hardware details for device/protocol changes.

---

## Reporting Issues

- For bugs, use the **Bug Report** issue template and attach a privacy-scrubbed diagnostics JSON exported from **About → Export Diagnostics** (plus `%LOCALAPPDATA%\LumenSync\crash.log` if the app crashed).
- For new controller requests, use the **Hardware Support Request** issue template.
- For security vulnerabilities, please follow [SECURITY.md](SECURITY.md) instead of opening a public issue.
