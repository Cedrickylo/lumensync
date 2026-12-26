using System.Runtime.InteropServices;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.Audio;

/// <summary>
/// Pure native Windows WASAPI Loopback & Microphone audio capturer (zero external NuGet audio frameworks).
/// Starts on-demand only when Music or Blend mode is active, and stops cleanly when unused.
/// </summary>
public sealed class WasapiAudioCapturer : IDisposable
{
    private readonly float[] _ring = new float[AudioFftAnalyzer.FftSize * 2]; // 2048 (power of two)
    private readonly global::System.Threading.Lock _ringLock = new();
    private int _ringWritePos;
    private int _sampleRate = 48000;
    private AudioInputSource _currentSource = AudioInputSource.SystemLoopback;
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private bool _disposed;

    public bool IsRunning => _captureTask is { IsCompleted: false };
    public int SampleRate => _sampleRate;
    public string? LastError { get; private set; }

    public void EnsureStarted(AudioInputSource source)
    {
        if (IsRunning && _currentSource == source) return;
        Stop();
        _currentSource = source;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _captureTask = Task.Run(() => CaptureLoop(source, token), token);
    }

    public void Stop()
    {
        if (_cts is not null)
        {
            try { _cts.Cancel(); } catch { }
            try { _captureTask?.Wait(400); } catch { }
            _cts.Dispose();
            _cts = null;
            _captureTask = null;
        }
    }

    public void CopyLatestMonoSamples(Span<float> destination)
    {
        lock (_ringLock)
        {
            int ringLen = _ring.Length;
            int n = Math.Min(destination.Length, ringLen);
            if (n <= 0) return;

            int start = (_ringWritePos - n) & (ringLen - 1);
            int firstChunk = Math.Min(n, ringLen - start);
            _ring.AsSpan(start, firstChunk).CopyTo(destination);
            if (firstChunk < n)
            {
                _ring.AsSpan(0, n - firstChunk).CopyTo(destination[firstChunk..]);
            }
        }
    }

    private void CaptureLoop(AudioInputSource source, CancellationToken ct)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        IntPtr mixFormatPtr = IntPtr.Zero;

        try
        {
            var enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (enumType is null) return;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumType);
            if (enumerator is null) return;

            int dataFlow = source == AudioInputSource.SystemLoopback ? eRender : eCapture;
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(dataFlow, eMultimedia, out device));

            Guid iidAudioClient = IID_IAudioClient;
            Marshal.ThrowExceptionForHR(device.Activate(ref iidAudioClient, CLSCTX_ALL, IntPtr.Zero, out object clientObj));
            audioClient = (IAudioClient)clientObj;

            Marshal.ThrowExceptionForHR(audioClient.GetMixFormat(out mixFormatPtr));
            var fmt = Marshal.PtrToStructure<WAVEFORMATEX>(mixFormatPtr);
            _sampleRate = (int)fmt.nSamplesPerSec;
            int channels = Math.Max(1, (int)fmt.nChannels);
            int bitsPerSample = fmt.wBitsPerSample;

            uint flags = source == AudioInputSource.SystemLoopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0u;
            long bufferDuration = 10_000_000 / 20; // 50ms buffer
            Marshal.ThrowExceptionForHR(audioClient.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, bufferDuration, 0, mixFormatPtr, Guid.Empty));

            Guid iidCapture = IID_IAudioCaptureClient;
            Marshal.ThrowExceptionForHR(audioClient.GetService(ref iidCapture, out object capObj));
            captureClient = (IAudioCaptureClient)capObj;

            Marshal.ThrowExceptionForHR(audioClient.Start());
            LastError = null;

            while (!ct.IsCancellationRequested)
            {
                Thread.Sleep(10);
                while (!ct.IsCancellationRequested)
                {
                    if (captureClient.GetNextPacketSize(out uint packetFrames) != 0 || packetFrames == 0)
                        break;

                    if (captureClient.GetBuffer(out IntPtr dataPtr, out uint framesAvailable, out uint bufFlags, out _, out _) != 0)
                        break;

                    try
                    {
                        bool silent = (bufFlags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                        PushInterleavedSamples(dataPtr, (int)framesAvailable, channels, bitsPerSample, silent);
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(framesAvailable);
                    }
                }
            }

            audioClient.Stop();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
            if (captureClient is not null) Marshal.ReleaseComObject(captureClient);
            if (audioClient is not null) Marshal.ReleaseComObject(audioClient);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private unsafe void PushInterleavedSamples(IntPtr dataPtr, int frames, int channels, int bitsPerSample, bool silent)
    {
        lock (_ringLock)
        {
            int mask = _ring.Length - 1;
            int writePos = _ringWritePos;

            if (silent)
            {
                for (int i = 0; i < frames; i++)
                {
                    _ring[writePos] = 0f;
                    writePos = (writePos + 1) & mask;
                }
                _ringWritePos = writePos;
                return;
            }

            if (bitsPerSample == 32)
            {
                float* f = (float*)dataPtr;
                if (channels == 2)
                {
                    for (int i = 0; i < frames; i++)
                    {
                        int baseIdx = i << 1;
                        _ring[writePos] = (f[baseIdx] + f[baseIdx + 1]) * 0.5f;
                        writePos = (writePos + 1) & mask;
                    }
                }
                else
                {
                    float invChannels = 1f / channels;
                    for (int i = 0; i < frames; i++)
                    {
                        float mono = 0f;
                        int baseIdx = i * channels;
                        for (int c = 0; c < channels; c++) mono += f[baseIdx + c];
                        _ring[writePos] = mono * invChannels;
                        writePos = (writePos + 1) & mask;
                    }
                }
            }
            else if (bitsPerSample == 16)
            {
                short* s = (short*)dataPtr;
                float scale = 1f / (32768f * channels);
                for (int i = 0; i < frames; i++)
                {
                    float mono = 0f;
                    int baseIdx = i * channels;
                    for (int c = 0; c < channels; c++) mono += s[baseIdx + c];
                    _ring[writePos] = mono * scale;
                    writePos = (writePos + 1) & mask;
                }
            }

            _ringWritePos = writePos;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    #region WASAPI COM Definitions
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");

    private const int eRender = 0;
    private const int eCapture = 1;
    private const int eMultimedia = 1;
    private const uint CLSCTX_ALL = 23;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, [MarshalAs(UnmanagedType.LPStruct)] Guid audioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }
    #endregion
}
