using LumenSync.Core.Models;

namespace LumenSync.Hardware.Devices;

public readonly record struct DiscoveredLightDevice(
    string Id,
    string Name,
    DeviceTransport Transport,
    string AddressOrPath,
    int DefaultLedCount,
    int SignalRssi = 0);

public interface ILightDeviceTransport : IAsyncDisposable
{
    string Id { get; }
    string Name { get; }
    DeviceTransport Transport { get; }
    string AddressOrPath { get; }
    ConnectionStatus Status { get; }
    string? LastError { get; }
    int DetectedLedCount { get; }
    double DetectedMonitorInches { get; }
    bool HardwareInquirySucceeded { get; }
    ConnectionTelemetry Telemetry { get; }

    event Action<ILightDeviceTransport, ConnectionStatus>? StatusChanged;

    Task<bool> ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();
    Task<bool> SendPowerAsync(bool on, DeviceCalibration calibration, CancellationToken ct = default);
    Task<bool> SendBrightnessAsync(int percent, DeviceCalibration calibration, CancellationToken ct = default);
    Task<bool> SendSolidAsync(RgbColor color, DeviceCalibration calibration, CancellationToken ct = default);
    Task<bool> SendFrameAsync(ReadOnlyMemory<RgbColor> colors, DeviceCalibration calibration, CancellationToken ct = default);
    Task<bool> SendHardwareEffectAsync(byte effectId, int speedPercent, CancellationToken ct = default);
    Task<bool> SendRawColorAsync(RgbColor rawUnmappedRgb, DeviceCalibration calibration, CancellationToken ct = default);
}
