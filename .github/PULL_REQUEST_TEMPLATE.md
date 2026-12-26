## Summary

<!-- Describe what this PR changes and why. Link any related issues below. -->

Closes #

## Type of Change

- [ ] Bug fix (non-breaking change that fixes an issue)
- [ ] New feature (non-breaking change that adds functionality)
- [ ] Hardware / protocol support (USB HID or BLE GATT)
- [ ] UI / WinUI 3 refinement
- [ ] Performance / EcoQoS / memory efficiency improvement
- [ ] Documentation or installer update

## Verification Checklist

- [ ] `dotnet build LumenSync.sln -c Release` succeeds cleanly
- [ ] `dotnet test tests\LumenSync.Tests\LumenSync.Tests.csproj` passes with zero failures
- [ ] Added or updated unit tests in `LumenSync.Tests` for any `LumenSync.Core` protocol/engine changes
- [ ] Preserved architecture boundaries (`LumenSync.Core` & `LumenSync.Hardware` remain free of external NuGet packages; zero WebView2 usage)
- [ ] Verified local-first privacy (no telemetry, no always-on network listeners)
- [ ] Checked `%LOCALAPPDATA%\LumenSync\crash.log` is empty during manual launch test

## Hardware & Environment Tested

- **Windows Build:** *(e.g., Windows 11 24H2 Build 26100)*
- **Hardware Tested:** *(e.g., Robobloq SyncLight 65 LEDs, ELK-BLEDOM BLE strip, or N/A)*

## Screenshots / Recordings *(if applicable)*

<!-- Attach before/after screenshots for WinUI 3 UI changes. -->
