using System.Diagnostics;
using System.Runtime.InteropServices;
using LumenSync.Core.Models;
using LumenSync.Core.Protocols;
using Microsoft.Win32.SafeHandles;

namespace LumenSync.Hardware.Devices;

/// <summary>
/// Pure Win32 user-mode HID transport for Robobloq USB monitor lights (VID 0x1A86, PID 0xFE07).
/// Supports DynamicLight init sequence (0x82 inquiry + auto-detect LED count, 0x93 init, 0x87 [100] brightness scale),
/// overlapped non-blocking HID reply drain, and live write latency telemetry.
/// </summary>
public sealed partial class RobobloqHidTransport : ILightDeviceTransport
{
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly byte[] _packetBuffer = new byte[RobobloqProtocol.MaxFramePacketLength];
    private readonly byte[] _hidReportBuffer = GC.AllocateArray<byte>(RobobloqProtocol.HidReportSize, pinned: true);
    private readonly ManualResetEvent _ioEvent = new(false);
    private IntPtr _overlappedPtr;
    private SafeFileHandle? _handle;
    private byte _packetSeq = 4;
    private RgbColor[]? _lastSentFrame;
    private bool _disposed;

    public string Id { get; }
    public string Name { get; }
    public DeviceTransport Transport => DeviceTransport.RobobloqUsb;
    public string AddressOrPath { get; }
    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Disconnected;
    public string? LastError { get; private set; }
    public int DetectedLedCount { get; private set; } = 65;
    public double DetectedMonitorInches { get; private set; } = 27.0;
    public bool HardwareInquirySucceeded { get; private set; }
    public bool SkipInquiryOnConnect { get; set; }
    public ConnectionTelemetry Telemetry { get; } = new();

    public event Action<ILightDeviceTransport, ConnectionStatus>? StatusChanged;

    public unsafe RobobloqHidTransport(string id, string name, string devicePath)
    {
        Id = id;
        Name = name;
        AddressOrPath = devicePath;
        _overlappedPtr = (IntPtr)NativeMemory.AllocZeroed((nuint)Marshal.SizeOf<NativeOverlapped>());
    }

    public static List<DiscoveredLightDevice> EnumerateDevices()
    {
        var results = new List<DiscoveredLightDevice>();
        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr devInfo = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
            return results;

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            uint index = 0;
            int foundCount = 0;

            while (SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index++, ref ifaceData))
            {
                SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                        continue;

                    string? path = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    if (!path.Contains("vid_1a86", StringComparison.OrdinalIgnoreCase) ||
                        !path.Contains("pid_fe07", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Reject MI_01 composite keyboard interface explicitly (DynamicLight parity)
                    if (path.Contains("mi_01", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var probe = CreateFileW(
                        path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (probe.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(probe, ref attrs)) continue;
                    if (attrs.VendorID != RobobloqProtocol.VendorId || attrs.ProductID != RobobloqProtocol.ProductId)
                        continue;

                    bool isVendorInterface = path.Contains("mi_00", StringComparison.OrdinalIgnoreCase);
                    if (HidD_GetPreparsedData(probe, out IntPtr preparsed))
                    {
                        try
                        {
                            if (HidP_GetCaps(preparsed, out HIDP_CAPS caps) == HIDP_STATUS_SUCCESS)
                            {
                                if (caps.UsagePage == 1) continue; // Never open keyboard/desktop usage page
                                if (caps.UsagePage < 0xFF00 && caps.OutputReportByteLength != RobobloqProtocol.HidReportSize)
                                    continue;
                                isVendorInterface = true;
                            }
                        }
                        finally { HidD_FreePreparsedData(preparsed); }
                    }

                    if (!isVendorInterface) continue;

                    foundCount++;
                    string stableId = $"robobloq-{ComputeStableShortHash(path)}";
                    string friendly = foundCount == 1 ? "Robobloq Monitor Light" : $"Robobloq Monitor Light {foundCount}";
                    results.Add(new DiscoveredLightDevice(stableId, friendly, DeviceTransport.RobobloqUsb, path, 65));
                }
                finally { Marshal.FreeHGlobal(detailBuf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devInfo); }

        return results;
    }

    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_handle is { IsInvalid: false, IsClosed: false })
                return true;

            SetStatus(ConnectionStatus.Connecting, null);
            // Open with FILE_FLAG_OVERLAPPED so reply probes never hang
            var handle = CreateFileW(
                AddressOrPath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                SetStatus(ConnectionStatus.Error, $"Cannot open USB HID handle (Win32 {err}). Close SyncLight or other apps using the strip.");
                return false;
            }

            _handle = handle;
            _lastSentFrame = null;

            if (!SkipInquiryOnConnect)
            {
                // DynamicLight full init sequence: 0x82 inquiry -> 50ms -> probe reply -> 0x93 init -> 0x87 [100] brightness scale
                WritePacketUnsafe(RobobloqProtocol.BuildInquiry(2));
                await Task.Delay(50, ct).ConfigureAwait(false);
                ProbeInquiryReplyUnsafe();
            }

            WritePacketUnsafe(RobobloqProtocol.BuildInit(3));
            WritePacketUnsafe(RobobloqProtocol.BuildBrightness(NextSeq(), 100));

            SetStatus(ConnectionStatus.Connected, null);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(ConnectionStatus.Error, ex.Message);
            CloseHandleUnsafe();
            return false;
        }
        finally { _ioLock.Release(); }
    }

    public async Task<(bool Detected, int LedCount, double MonitorInches)> ProbeHardwareAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!EnsureOpenUnsafe()) return (false, DetectedLedCount, DetectedMonitorInches);
            WritePacketUnsafe(RobobloqProtocol.BuildInquiry(NextSeq()));
            await Task.Delay(55, ct).ConfigureAwait(false);
            bool ok = ProbeInquiryReplyUnsafe();
            return (ok, DetectedLedCount, DetectedMonitorInches);
        }
        finally { _ioLock.Release(); }
    }

    public async Task DisconnectAsync()
    {
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CloseHandleUnsafe();
            _lastSentFrame = null;
            SetStatus(ConnectionStatus.Disconnected, null);
        }
        finally { _ioLock.Release(); }
    }

    public async Task<bool> SendPowerAsync(bool on, DeviceCalibration calibration, CancellationToken ct = default)
    {
        if (!on)
        {
            return await SendSolidAsync(RgbColor.Black, calibration, ct).ConfigureAwait(false);
        }
        return true;
    }

    public async Task<bool> SendBrightnessAsync(int percent, DeviceCalibration calibration, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!EnsureOpenUnsafe()) return false;
            byte level = (byte)Math.Clamp(Math.Round(percent / 100.0 * 100.0), 0, 100);
            return WritePacketUnsafe(RobobloqProtocol.BuildBrightness(NextSeq(), level));
        }
        finally { _ioLock.Release(); }
    }

    public async Task<bool> SendSolidAsync(RgbColor color, DeviceCalibration calibration, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!EnsureOpenUnsafe()) return false;
            int count = Math.Clamp(calibration.LedCount, RobobloqProtocol.MinLeds, RobobloqProtocol.MaxLeds);
            _lastSentFrame = null;
            return WritePacketUnsafe(RobobloqProtocol.BuildSolid(NextSeq(), color, count));
        }
        finally { _ioLock.Release(); }
    }

    public Task<bool> SendRawColorAsync(RgbColor rawUnmappedRgb, DeviceCalibration calibration, CancellationToken ct = default)
        => SendSolidAsync(rawUnmappedRgb, calibration, ct);

    public async Task<bool> SendFrameAsync(ReadOnlyMemory<RgbColor> colors, DeviceCalibration calibration, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return SendFrameSyncUnsafe(colors.Span);
        }
        finally { _ioLock.Release(); }
    }

    public Task<bool> SendHardwareEffectAsync(byte effectId, int speedPercent, CancellationToken ct = default)
        => Task.FromResult(false);

    private bool SendFrameSyncUnsafe(ReadOnlySpan<RgbColor> colors)
    {
        if (!EnsureOpenUnsafe()) return false;
        int count = Math.Clamp(colors.Length, RobobloqProtocol.MinLeds, RobobloqProtocol.MaxLeds);
        var span = colors[..count];

        if (_lastSentFrame is not null && _lastSentFrame.Length == count)
        {
            if (_lastSentFrame.AsSpan().SequenceEqual(span)) return true;
        }
        else
        {
            _lastSentFrame = new RgbColor[count];
        }

        span.CopyTo(_lastSentFrame);
        int packetLen = RobobloqProtocol.WriteFrame(NextSeq(), span, _packetBuffer);
        return WritePacketUnsafe(_packetBuffer.AsSpan(0, packetLen));
    }

    private bool ProbeInquiryReplyUnsafe()
    {
        if (!EnsureOpenUnsafe()) return false;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!ReadReportWithTimeoutUnsafe(_hidReportBuffer, timeoutMs: 35)) break;
            if (RobobloqProtocol.TryParseInquiryResponse(_hidReportBuffer, out int leds, out double inches))
            {
                DetectedLedCount = leds;
                DetectedMonitorInches = inches;
                HardwareInquirySucceeded = true;
                return true;
            }
        }
        return false;
    }

    private bool WritePacketUnsafe(ReadOnlySpan<byte> packet)
    {
        if (!EnsureOpenUnsafe()) return false;

        long startTs = Stopwatch.GetTimestamp();
        for (int offset = 0; offset < packet.Length; offset += 64)
        {
            _hidReportBuffer[0] = 0x00;
            int copyLen = Math.Min(64, packet.Length - offset);
            packet.Slice(offset, copyLen).CopyTo(_hidReportBuffer.AsSpan(1));
            if (copyLen < 64)
            {
                _hidReportBuffer.AsSpan(1 + copyLen, 64 - copyLen).Clear();
            }

            if (!WriteReportWithTimeoutUnsafe(_hidReportBuffer, timeoutMs: 250))
            {
                Telemetry.WriteErrors++;
                CloseHandleUnsafe();
                SetStatus(ConnectionStatus.Disconnected, "USB write failed or timed out.");
                return false;
            }
        }

        double ms = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
        Telemetry.LastWriteMs = ms;
        Telemetry.WriteCount++;
        Telemetry.AverageWriteMs = Telemetry.WriteCount == 1 ? ms : Telemetry.AverageWriteMs * 0.85 + ms * 0.15;
        return true;
    }

    private unsafe bool WriteReportWithTimeoutUnsafe(byte[] report, int timeoutMs)
    {
        if (_handle is null || _handle.IsInvalid || _handle.IsClosed || _overlappedPtr == IntPtr.Zero) return false;

        _ioEvent.Reset();
        var ov = (NativeOverlapped*)_overlappedPtr;
        *ov = new NativeOverlapped { EventHandle = _ioEvent.SafeWaitHandle.DangerousGetHandle() };

        fixed (byte* pBuf = report)
        {
            bool ok = WriteFile(_handle, (IntPtr)pBuf, (uint)report.Length, out uint written, _overlappedPtr);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING) return false;
                if (!_ioEvent.WaitOne(timeoutMs))
                {
                    CancelIoEx(_handle, _overlappedPtr);
                    // Wait for cancelled I/O to fully complete before returning!
                    GetOverlappedResult(_handle, _overlappedPtr, out _, bWait: true);
                    return false;
                }
                ok = GetOverlappedResult(_handle, _overlappedPtr, out written, bWait: true);
            }
            return ok && written == report.Length;
        }
    }

    private unsafe bool ReadReportWithTimeoutUnsafe(byte[] buffer, int timeoutMs)
    {
        if (_handle is null || _handle.IsInvalid || _handle.IsClosed || _overlappedPtr == IntPtr.Zero) return false;

        _ioEvent.Reset();
        var ov = (NativeOverlapped*)_overlappedPtr;
        *ov = new NativeOverlapped { EventHandle = _ioEvent.SafeWaitHandle.DangerousGetHandle() };

        fixed (byte* pBuf = buffer)
        {
            bool ok = ReadFile(_handle, (IntPtr)pBuf, (uint)buffer.Length, out uint read, _overlappedPtr);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING) return false;
                if (!_ioEvent.WaitOne(timeoutMs))
                {
                    CancelIoEx(_handle, _overlappedPtr);
                    GetOverlappedResult(_handle, _overlappedPtr, out _, bWait: true);
                    return false;
                }
                ok = GetOverlappedResult(_handle, _overlappedPtr, out read, bWait: true);
            }
            return ok && read > 0;
        }
    }

    private byte NextSeq()
    {
        _packetSeq = (byte)(_packetSeq % 254 + 1);
        return _packetSeq;
    }

    private bool EnsureOpenUnsafe() => _handle is { IsInvalid: false, IsClosed: false };

    private void CloseHandleUnsafe()
    {
        if (_handle is not null)
        {
            _handle.Dispose();
            _handle = null;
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

    private static string ComputeStableShortHash(string input)
    {
        uint hash = 2166136261u;
        foreach (char ch in input.ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return hash.ToString("x8");
    }

    ~RobobloqHidTransport() => FreeOverlappedBuffer();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        FreeOverlappedBuffer();
        _ioEvent.Dispose();
        _ioLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private unsafe void FreeOverlappedBuffer()
    {
        IntPtr ptr = Interlocked.Exchange(ref _overlappedPtr, IntPtr.Zero);
        if (ptr != IntPtr.Zero)
        {
            NativeMemory.Free((void*)ptr);
        }
    }

    #region Win32 HID P/Invoke
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int ERROR_IO_PENDING = 997;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public UIntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        private fixed ushort Reserved[17];
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [LibraryImport("hid.dll", SetLastError = true)]
    private static partial void HidD_GetHidGuid(out Guid hidGuid);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool HidD_FreePreparsedData(IntPtr preparsedData);

    [LibraryImport("hid.dll", SetLastError = true)]
    private static partial int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [LibraryImport("setupapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(SafeFileHandle hFile, IntPtr lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOverlappedResult(SafeFileHandle hFile, IntPtr lpOverlapped, out uint lpNumberOfBytesTransferred, [MarshalAs(UnmanagedType.Bool)] bool bWait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(SafeFileHandle hFile, IntPtr lpOverlapped);
    #endregion
}
