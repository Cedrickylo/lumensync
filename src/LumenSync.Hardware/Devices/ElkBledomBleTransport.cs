using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using LumenSync.Core.Models;
using LumenSync.Core.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace LumenSync.Hardware.Devices;

/// <summary>
/// Native Windows WinRT BLE GATT transport for ELK-BLEDOM / ELK-BLEDOB / MELK strips (RGB Prism parity).
/// Rate-limited and delta-filtered so Bluetooth audio stays glitch-free.
/// </summary>
public sealed class ElkBledomBleTransport : ILightDeviceTransport
{
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly byte[] _colorTxBuffer = new byte[ElkBledomProtocol.FrameLength];
    private readonly ulong _bluetoothAddress;
    private BluetoothLEDevice? _bleDevice;
    private GattDeviceService? _service;
    private GattCharacteristic? _writeChar;
    private RgbColor? _lastColorSent;
    private long _lastWriteTicks;
    private bool _disposed;

    public string Id { get; }
    public string Name { get; }
    public DeviceTransport Transport => DeviceTransport.ElkBledomBle;
    public string AddressOrPath => FormatBluetoothAddress(_bluetoothAddress);
    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Disconnected;
    public string? LastError { get; private set; }
    public int DetectedLedCount => 1;
    public double DetectedMonitorInches => 0;
    public bool HardwareInquirySucceeded => false;
    public ConnectionTelemetry Telemetry { get; } = new();

    public event Action<ILightDeviceTransport, ConnectionStatus>? StatusChanged;

    public ElkBledomBleTransport(string id, string name, ulong bluetoothAddress)
    {
        Id = id;
        Name = name;
        _bluetoothAddress = bluetoothAddress;
    }

    public static bool TryParseBluetoothAddress(string formatted, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(formatted)) return false;
        var clean = formatted.Replace(":", "").Replace("-", "").Trim();
        return ulong.TryParse(clean, global::System.Globalization.NumberStyles.HexNumber, null, out address);
    }

    public static string FormatBluetoothAddress(ulong address)
    {
        return string.Create(17, address, static (span, addr) =>
        {
            const string hex = "0123456789ABCDEF";
            int pos = 0;
            for (int i = 5; i >= 0; i--)
            {
                byte b = (byte)((addr >> (i * 8)) & 0xFF);
                span[pos++] = hex[b >> 4];
                span[pos++] = hex[b & 0x0F];
                if (i > 0) span[pos++] = ':';
            }
        });
    }

    /// <summary>
    /// On-demand bounded BLE advertisement scan (never runs continuously when disconnected to preserve battery/EcoQoS).
    /// </summary>
    public static async Task<List<DiscoveredLightDevice>> ScanNearbyAsync(TimeSpan duration, CancellationToken ct = default)
    {
        var found = new ConcurrentDictionary<ulong, DiscoveredLightDevice>();
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };

        watcher.Received += (_, args) =>
        {
            string localName = args.Advertisement.LocalName ?? string.Empty;
            bool matchesName = ElkBledomProtocol.IsRecognizedDeviceName(localName);
            bool matchesService = args.Advertisement.ServiceUuids.Contains(ElkBledomProtocol.PrimaryServiceUuid)
                               || args.Advertisement.ServiceUuids.Contains(ElkBledomProtocol.FallbackServiceUuid);

            if (!matchesName && !matchesService) return;

            string mac = FormatBluetoothAddress(args.BluetoothAddress);
            string display = string.IsNullOrWhiteSpace(localName) ? $"ELK-BLEDOM ({mac[^5..]})" : localName.Trim();
            string id = $"elk-{args.BluetoothAddress:x12}";
            found[args.BluetoothAddress] = new DiscoveredLightDevice(
                id,
                display,
                DeviceTransport.ElkBledomBle,
                mac,
                1,
                args.RawSignalStrengthInDBm);
        };

        try
        {
            watcher.Start();
            await Task.Delay(duration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on early cancel
        }
        catch
        {
            // Bluetooth radio may be turned off
        }
        finally
        {
            try { watcher.Stop(); } catch { }
        }

        return found.Values.OrderByDescending(d => d.SignalRssi).ToList();
    }

    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_writeChar is not null && _bleDevice?.ConnectionStatus == BluetoothConnectionStatus.Connected)
                return true;

            SetStatus(ConnectionStatus.Connecting, null);
            CleanupBleUnsafe();

            var device = await BluetoothLEDevice.FromBluetoothAddressAsync(_bluetoothAddress).AsTask(ct).ConfigureAwait(false);
            if (device is null)
            {
                SetStatus(ConnectionStatus.Error, "Bluetooth LE device unreachable. Ensure Bluetooth is on and strip is powered.");
                return false;
            }

            device.ConnectionStatusChanged += OnBleConnectionStatusChanged;
            _bleDevice = device;

            // Try primary FFF0/FFF3 first, then fallback FFE0/FFE1
            var writeChar = await ResolveCharacteristicAsync(device, ElkBledomProtocol.PrimaryServiceUuid, ElkBledomProtocol.PrimaryWriteCharUuid, ct).ConfigureAwait(false)
                         ?? await ResolveCharacteristicAsync(device, ElkBledomProtocol.FallbackServiceUuid, ElkBledomProtocol.FallbackWriteCharUuid, ct).ConfigureAwait(false);

            if (writeChar is null)
            {
                CleanupBleUnsafe();
                SetStatus(ConnectionStatus.Error, "ELK-BLEDOM GATT write characteristic (FFF3/FFE1) not found.");
                return false;
            }

            _writeChar = writeChar;
            _lastColorSent = null;
            SetStatus(ConnectionStatus.Connected, null);
            return true;
        }
        catch (Exception ex)
        {
            CleanupBleUnsafe();
            SetStatus(ConnectionStatus.Error, ex.Message);
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CleanupBleUnsafe();
            _lastColorSent = null;
            SetStatus(ConnectionStatus.Disconnected, null);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SendPowerAsync(bool on, DeviceCalibration calibration, CancellationToken ct = default)
    {
        var packets = ElkBledomProtocol.BuildPowerPackets(on, calibration.ElkVariant);
        _lastColorSent = null;
        _lastWriteTicks = 0;

        bool anyOk = false;
        for (int i = 0; i < packets.Length; i++)
        {
            bool ok = await WriteRawAsync(packets[i], bypassThrottle: true, ct).ConfigureAwait(false);
            anyOk |= ok;
            if (i + 1 < packets.Length)
            {
                await Task.Delay(30, ct).ConfigureAwait(false);
            }
        }
        if (on && anyOk)
        {
            // Give ELK-BLEDOB / ELK-BLEDOM controller a brief settle window before accepting the first RGB color frame
            await Task.Delay(35, ct).ConfigureAwait(false);
        }
        return anyOk;
    }

    public async Task<bool> SendBrightnessAsync(int percent, DeviceCalibration calibration, CancellationToken ct = default)
    {
        var packet = ElkBledomProtocol.BuildBrightness(percent);
        return await WriteRawAsync(packet, bypassThrottle: true, ct).ConfigureAwait(false);
    }

    public async Task<bool> SendSolidAsync(RgbColor color, DeviceCalibration calibration, CancellationToken ct = default)
    {
        // Note: channel order remap already handled or applied here cleanly
        if (_lastColorSent.HasValue && _lastColorSent.Value.MaxChannelDelta(color) < Math.Max(0, calibration.BleDeltaThreshold))
        {
            return true;
        }

        long minIntervalTicks = Stopwatch.Frequency / Math.Clamp(calibration.BleMaxHz, 4, 30);
        long now = Stopwatch.GetTimestamp();
        if (now - _lastWriteTicks < minIntervalTicks)
        {
            return true; // Rate-limited smoothly
        }

        // Color already passed through ColorMatrix & ChannelOrder in Engine, pass ChannelOrder.Rgb here to avoid double-remap
        bool ok = await WriteColorAsync(color, calibration.ElkVariant, bypassThrottle: false, ct).ConfigureAwait(false);
        if (ok)
        {
            _lastColorSent = color;
            _lastWriteTicks = now;
        }
        return ok;
    }

    public Task<bool> SendFrameAsync(ReadOnlyMemory<RgbColor> colors, DeviceCalibration calibration, CancellationToken ct = default)
    {
        if (colors.Length == 0) return Task.FromResult(true);
        // Single-zone BLE strip averages or takes first resolved color
        long r = 0, g = 0, b = 0;
        var span = colors.Span;
        for (int i = 0; i < span.Length; i++)
        {
            r += span[i].R; g += span[i].G; b += span[i].B;
        }
        var avg = new RgbColor((byte)(r / span.Length), (byte)(g / span.Length), (byte)(b / span.Length));
        return SendSolidAsync(avg, calibration, ct);
    }

    public async Task<bool> SendRawColorAsync(RgbColor rawUnmappedRgb, DeviceCalibration calibration, CancellationToken ct = default)
    {
        var packet = ElkBledomProtocol.BuildColor(rawUnmappedRgb, ChannelOrder.Rgb, calibration.ElkVariant);
        _lastColorSent = null;
        return await WriteRawAsync(packet, bypassThrottle: true, ct).ConfigureAwait(false);
    }

    public async Task<bool> SendHardwareEffectAsync(byte effectId, int speedPercent, CancellationToken ct = default)
    {
        _lastColorSent = null;
        bool ok1 = await WriteRawAsync(ElkBledomProtocol.BuildHardwareEffect(effectId), bypassThrottle: true, ct).ConfigureAwait(false);
        await Task.Delay(25, ct).ConfigureAwait(false);
        bool ok2 = await WriteRawAsync(ElkBledomProtocol.BuildEffectSpeed(speedPercent), bypassThrottle: true, ct).ConfigureAwait(false);
        return ok1 && ok2;
    }

    private async Task<bool> WriteColorAsync(RgbColor color, ElkProtocolVariant variant, bool bypassThrottle, CancellationToken ct)
    {
        if (!await _ioLock.WaitAsync(bypassThrottle ? 500 : 10, ct).ConfigureAwait(false))
            return true; // Drop stale frame rather than queuing BLE lag

        try
        {
            ElkBledomProtocol.WriteColor(_colorTxBuffer, color, ChannelOrder.Rgb, variant);
            return await WriteLockedAsync(_colorTxBuffer, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<bool> WriteRawAsync(byte[] payload, bool bypassThrottle, CancellationToken ct)
    {
        if (!await _ioLock.WaitAsync(bypassThrottle ? 500 : 10, ct).ConfigureAwait(false))
            return true; // Drop stale frame rather than queuing BLE lag

        try
        {
            return await WriteLockedAsync(payload, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task<bool> WriteLockedAsync(byte[] payload, CancellationToken ct)
    {
        try
        {
            if (_writeChar is null) return false;
            long startTs = Stopwatch.GetTimestamp();
            var writeOption = _writeChar.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;

            var status = await _writeChar.WriteValueAsync(payload.AsBuffer(), writeOption).AsTask(ct).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                Telemetry.WriteErrors++;
                SetStatus(ConnectionStatus.Disconnected, $"BLE write failed: {status}");
                return false;
            }
            double ms = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
            Telemetry.LastWriteMs = ms;
            Telemetry.WriteCount++;
            Telemetry.AverageWriteMs = Telemetry.WriteCount == 1 ? ms : Telemetry.AverageWriteMs * 0.85 + ms * 0.15;
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(ConnectionStatus.Disconnected, ex.Message);
            return false;
        }
    }

    private async Task<GattCharacteristic?> ResolveCharacteristicAsync(BluetoothLEDevice device, Guid serviceUuid, Guid charUuid, CancellationToken ct)
    {
        var svcRes = await device.GetGattServicesForUuidAsync(serviceUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        if (svcRes.Status != GattCommunicationStatus.Success || svcRes.Services.Count == 0)
            return null;

        var svc = svcRes.Services[0];
        var chRes = await svc.GetCharacteristicsForUuidAsync(charUuid, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        if (chRes.Status != GattCommunicationStatus.Success || chRes.Characteristics.Count == 0)
        {
            svc.Dispose();
            return null;
        }

        _service = svc;
        return chRes.Characteristics[0];
    }

    private void OnBleConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && Status == ConnectionStatus.Connected)
        {
            SetStatus(ConnectionStatus.Disconnected, "Bluetooth LE connection closed.");
        }
    }

    private void CleanupBleUnsafe()
    {
        _writeChar = null;
        _service?.Dispose();
        _service = null;
        if (_bleDevice is not null)
        {
            _bleDevice.ConnectionStatusChanged -= OnBleConnectionStatusChanged;
            _bleDevice.Dispose();
            _bleDevice = null;
        }
    }

    private void SetStatus(ConnectionStatus status, string? error)
    {
        LastError = error;
        if (Status != status)
        {
            Status = status;
            StatusChanged?.Invoke(this, status);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        _ioLock.Dispose();
    }
}
