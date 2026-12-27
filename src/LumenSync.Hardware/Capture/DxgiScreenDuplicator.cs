using System.Runtime.InteropServices;
using System.Text;
using LumenSync.Core.Models;

namespace LumenSync.Hardware.Capture;

/// <summary>
/// Zero-dependency native Direct3D 11 + DXGI Output Duplication GPU capturer for Game Mode &amp; smooth full-display sync.
/// Uses a lightweight 48x27 GPU downscale shader + ping-pong 5 KB staging buffers + lowest WDDM GPU thread priority (-7)
/// to avoid full-resolution VRAM-to-RAM readbacks and synchronous GPU stalls during games.
/// Automatically falls back to full-res staging if shader compilation or SRV binding is unavailable on a driver.
/// </summary>
public sealed class DxgiScreenDuplicator : IDisposable
{
    private const string DownscaleHlsl = """
        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
        VSOut VSMain(uint id : SV_VertexID) {
            VSOut o;
            o.uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(o.uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }
        Texture2D srcTex : register(t0);
        SamplerState linSamp : register(s0);
        float4 PSMain(VSOut i) : SV_Target {
            float2 o = float2(0.25 / 48.0, 0.25 / 27.0);
            float4 c = srcTex.Sample(linSamp, i.uv + float2(-o.x, -o.y))
                     + srcTex.Sample(linSamp, i.uv + float2( o.x, -o.y))
                     + srcTex.Sample(linSamp, i.uv + float2(-o.x,  o.y))
                     + srcTex.Sample(linSamp, i.uv + float2( o.x,  o.y));
            return c * 0.25;
        }
        """;

    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _duplication;

    // Fast path: GPU 48x27 downscale + double-buffered 5 KB staging textures (zero GPU stall)
    private IntPtr _vs;
    private IntPtr _ps;
    private IntPtr _linearSampler;
    private IntPtr _downscaleRtTex;
    private IntPtr _downscaleRtv;
    private IntPtr _smallStaging0;
    private IntPtr _smallStaging1;
    private int _smallGridW;
    private int _smallGridH;
    private int _writeSlot;
    private int _lastWrittenSlot = -1;
    private bool _hasUnreadSmallFrame;
    private bool _gpuDownscaleAvailable;
    private bool _gpuDownscaleInitAttempted;

    // Fallback path: full-resolution staging texture
    private IntPtr _stagingTex;
    private int _width;
    private int _height;
    private int _outputIndex = -1;
    private bool _failedPermanently;
    private bool _hasCapturedFirstFrame;
    private int[] _sampleXBytes = Array.Empty<int>();
    private int[] _sampleY = Array.Empty<int>();
    private int _lutWidth;
    private int _lutHeight;

    public bool IsInitialized => _duplication != IntPtr.Zero;
    public bool IsUsingGpuDownscale => _gpuDownscaleAvailable && _downscaleRtv != IntPtr.Zero;
    public bool HasAllocatedResources =>
        _d3dDevice != IntPtr.Zero || _duplication != IntPtr.Zero || _stagingTex != IntPtr.Zero || _downscaleRtTex != IntPtr.Zero;

    public unsafe bool TryCaptureIntoGrid(int displayIndex, RgbColor[] destPixels, int gridW, int gridH, out bool frameChanged)
    {
        frameChanged = false;
        if (_failedPermanently) return false;

        try
        {
            if (_duplication == IntPtr.Zero || _outputIndex != displayIndex)
            {
                ReleaseDuplication();
                if (!Initialize(displayIndex))
                {
                    return false;
                }
            }

            // Use a short timeout only for the very first frame; subsequent polls are 0ms non-blocking
            // so static desktops return DXGI_ERROR_WAIT_TIMEOUT instantly with zero stall.
            uint waitMs = _hasCapturedFirstFrame ? 0u : 50u;

            // IDXGIOutputDuplication::AcquireNextFrame (vtable index 8)
            var acquireNextFrame = (delegate* unmanaged[Stdcall]<IntPtr, uint, out DXGI_OUTDUPL_FRAME_INFO, out IntPtr, int>)GetVtableMethod(_duplication, 8);
            int hr = acquireNextFrame(_duplication, waitMs, out var frameInfo, out IntPtr desktopResource);

            if (hr == DXGI_ERROR_WAIT_TIMEOUT)
            {
                // Flush the last ping-pong GPU downscaled frame once when screen becomes static
                if (_hasUnreadSmallFrame && _lastWrittenSlot >= 0)
                {
                    IntPtr pending = _lastWrittenSlot == 0 ? _smallStaging0 : _smallStaging1;
                    if (pending != IntPtr.Zero && ReadSmallStagingToGrid(pending, destPixels, gridW, gridH, out bool changed))
                    {
                        _hasUnreadSmallFrame = false;
                        frameChanged = changed;
                        return true;
                    }
                }
                // Screen unchanged — previous grid contents are still valid, skip copy & analysis!
                return _hasCapturedFirstFrame && (_width > 0 || _smallGridW > 0);
            }
            if (hr != 0 || desktopResource == IntPtr.Zero)
            {
                if (hr == DXGI_ERROR_ACCESS_LOST || hr == DXGI_ERROR_INVALID_CALL)
                {
                    ReleaseDuplication();
                }
                return false;
            }

            bool capturedViaSmallPath = false;
            int readSlotToMap = -1;

            try
            {
                // Cursor-only updates (AccumulatedFrames == 0) do not change desktop pixels:
                // skip GPU CopyResource, Map, and pixel readback completely!
                // Also skip DXGI's initial empty metadata frame (LastPresentTime == 0) before DWM presents the first desktop frame.
                if (frameInfo.AccumulatedFrames == 0 && frameInfo.LastPresentTime == 0 && !_hasCapturedFirstFrame)
                {
                    return false;
                }
                if (_hasCapturedFirstFrame && frameInfo.AccumulatedFrames == 0)
                {
                    if (_hasUnreadSmallFrame && _lastWrittenSlot >= 0)
                    {
                        readSlotToMap = _lastWrittenSlot;
                        capturedViaSmallPath = true;
                    }
                    else
                    {
                        return _width > 0 || _smallGridW > 0;
                    }
                }
                else
                {
                    // QueryInterface for ID3D11Texture2D
                    Guid iidTex2D = IID_ID3D11Texture2D;
                    var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVtableMethod(desktopResource, 0);
                    IntPtr desktopTex = IntPtr.Zero;
                    if (qi(desktopResource, &iidTex2D, &desktopTex) != 0 || desktopTex == IntPtr.Zero)
                        return false;

                    try
                    {
                        // Try ultra-low-bandwidth 48x27 GPU downscale first (5 KB DMA vs 8-33 MB full-res!)
                        if (TryGpuDownscaleDesktop(desktopTex, gridW, gridH, out readSlotToMap))
                        {
                            capturedViaSmallPath = true;
                        }
                        else
                        {
                            // Fallback: full-resolution staging copy
                            if (!ReadFullResFallback(desktopTex, destPixels, gridW, gridH, out frameChanged))
                                return false;
                            return true;
                        }
                    }
                    finally
                    {
                        ReleaseCom(desktopTex);
                    }
                }
            }
            finally
            {
                ReleaseCom(desktopResource);
                // IDXGIOutputDuplication::ReleaseFrame (vtable index 14)
                var releaseFrame = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableMethod(_duplication, 14);
                releaseFrame(_duplication);
            }

            // Read staging buffer AFTER releasing DXGI frame so desktop composition never blocks on CPU readback
            if (capturedViaSmallPath && readSlotToMap >= 0)
            {
                IntPtr staging = readSlotToMap == 0 ? _smallStaging0 : _smallStaging1;
                if (staging != IntPtr.Zero && ReadSmallStagingToGrid(staging, destPixels, gridW, gridH, out frameChanged))
                {
                    if (readSlotToMap == _lastWrittenSlot)
                    {
                        _hasUnreadSmallFrame = false;
                    }
                    _hasCapturedFirstFrame = true;
                    return true;
                }
            }

            return _hasCapturedFirstFrame;
        }
        catch
        {
            ReleaseDuplication();
            return false;
        }
    }

    private unsafe bool TryGpuDownscaleDesktop(IntPtr desktopTex, int gridW, int gridH, out int slotToRead)
    {
        slotToRead = -1;
        if (!EnsureGpuDownscalePipeline(gridW, gridH))
            return false;

        // ID3D11Texture2D::GetDesc (vtable index 10)
        var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, out D3D11_TEXTURE2D_DESC, void>)GetVtableMethod(desktopTex, 10);
        getDesc(desktopTex, out var desc);
        if ((desc.BindFlags & D3D11_BIND_SHADER_RESOURCE) == 0)
            return false;

        _width = (int)desc.Width;
        _height = (int)desc.Height;

        // ID3D11Device::CreateShaderResourceView (vtable index 7)
        var createSrv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 7);
        if (createSrv(_d3dDevice, desktopTex, IntPtr.Zero, out IntPtr srv) != 0 || srv == IntPtr.Zero)
            return false;

        try
        {
            // Set minimal fullscreen-triangle downscale pipeline
            var iaSetInputLayout = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)GetVtableMethod(_d3dContext, 17);
            var iaSetTopology = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)GetVtableMethod(_d3dContext, 24);
            var vsSetShader = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)GetVtableMethod(_d3dContext, 11);
            var psSetShader = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)GetVtableMethod(_d3dContext, 9);
            var psSetSrv = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVtableMethod(_d3dContext, 8);
            var psSetSamplers = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVtableMethod(_d3dContext, 10);
            var omSetRtv = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)GetVtableMethod(_d3dContext, 33);
            var rsSetViewports = (delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, void>)GetVtableMethod(_d3dContext, 44);
            var draw = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)GetVtableMethod(_d3dContext, 13);
            var copyResource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)GetVtableMethod(_d3dContext, 47);

            IntPtr rtv = _downscaleRtv;
            IntPtr samp = _linearSampler;
            IntPtr srvLocal = srv;
            var vp = new D3D11_VIEWPORT { TopLeftX = 0, TopLeftY = 0, Width = gridW, Height = gridH, MinDepth = 0f, MaxDepth = 1f };

            iaSetInputLayout(_d3dContext, IntPtr.Zero);
            iaSetTopology(_d3dContext, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            vsSetShader(_d3dContext, _vs, IntPtr.Zero, 0);
            psSetShader(_d3dContext, _ps, IntPtr.Zero, 0);
            psSetSamplers(_d3dContext, 0, 1, &samp);
            psSetSrv(_d3dContext, 0, 1, &srvLocal);
            omSetRtv(_d3dContext, 1, &rtv, IntPtr.Zero);
            rsSetViewports(_d3dContext, 1, &vp);
            draw(_d3dContext, 3, 0);

            // Unbind SRV immediately so desktopTex has no dangling GPU reference before ReleaseFrame
            IntPtr nullPtr = IntPtr.Zero;
            psSetSrv(_d3dContext, 0, 1, &nullPtr);

            // Copy tiny 48x27 (5 KB) RT into current ping-pong staging buffer
            IntPtr targetStaging = _writeSlot == 0 ? _smallStaging0 : _smallStaging1;
            copyResource(_d3dContext, targetStaging, _downscaleRtTex);

            int prevSlot = _lastWrittenSlot;
            _lastWrittenSlot = _writeSlot;
            _writeSlot = 1 - _writeSlot;

            if (prevSlot >= 0 && _hasCapturedFirstFrame)
            {
                // Read previous frame's 5 KB staging buffer (already complete on GPU -> ZERO pipeline stall!)
                slotToRead = prevSlot;
                _hasUnreadSmallFrame = true;
            }
            else
            {
                // Very first frame: read immediately so Screen Sync starts without blank delay
                slotToRead = _lastWrittenSlot;
                _hasUnreadSmallFrame = false;
            }
            return true;
        }
        finally
        {
            ReleaseCom(srv);
        }
    }

    private unsafe bool ReadSmallStagingToGrid(IntPtr stagingTex, RgbColor[] destPixels, int gridW, int gridH, out bool frameChanged)
    {
        frameChanged = false;
        // ID3D11DeviceContext::Map (vtable index 14)
        var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtableMethod(_d3dContext, 14);
        int hr = map(_d3dContext, stagingTex, 0, D3D11_MAP_READ, 0, out var mapped);
        if (hr != 0 || mapped.pData == IntPtr.Zero) return false;

        try
        {
            byte* basePtr = (byte*)mapped.pData;
            int pitch = (int)mapped.RowPitch;
            bool anyDiff = !_hasCapturedFirstFrame;
            for (int gy = 0; gy < gridH; gy++)
            {
                byte* rowPtr = basePtr + gy * pitch;
                int rowOffset = gy * gridW;
                for (int gx = 0; gx < gridW; gx++)
                {
                    byte* px = rowPtr + (gx << 2);
                    var col = new RgbColor(px[2], px[1], px[0]);
                    ref var slot = ref destPixels[rowOffset + gx];
                    if (!anyDiff &&
                        (Math.Abs(slot.R - col.R) > 1 ||
                         Math.Abs(slot.G - col.G) > 1 ||
                         Math.Abs(slot.B - col.B) > 1))
                    {
                        anyDiff = true;
                    }
                    slot = col;
                }
            }
            frameChanged = anyDiff;
            return true;
        }
        finally
        {
            // ID3D11DeviceContext::Unmap (vtable index 15)
            var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVtableMethod(_d3dContext, 15);
            unmap(_d3dContext, stagingTex, 0);
        }
    }

    private unsafe bool ReadFullResFallback(IntPtr desktopTex, RgbColor[] destPixels, int gridW, int gridH, out bool frameChanged)
    {
        frameChanged = false;
        EnsureStagingTexture(desktopTex);
        if (_stagingTex == IntPtr.Zero) return false;

        // ID3D11DeviceContext::CopyResource (vtable index 47)
        var copyResource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)GetVtableMethod(_d3dContext, 47);
        copyResource(_d3dContext, _stagingTex, desktopTex);

        // ID3D11DeviceContext::Map (vtable index 14)
        var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtableMethod(_d3dContext, 14);
        if (map(_d3dContext, _stagingTex, 0, D3D11_MAP_READ, 0, out var mapped) != 0)
            return false;

        try
        {
            EnsureSampleLuts(gridW, gridH);
            byte* basePtr = (byte*)mapped.pData;
            int pitch = (int)mapped.RowPitch;
            int[] sampleXBytes = _sampleXBytes;
            int[] sampleY = _sampleY;
            bool anyDiff = !_hasCapturedFirstFrame;
            for (int gy = 0; gy < gridH; gy++)
            {
                byte* rowPtr = basePtr + sampleY[gy] * pitch;
                int rowOffset = gy * gridW;
                for (int gx = 0; gx < gridW; gx++)
                {
                    byte* px = rowPtr + sampleXBytes[gx];
                    var col = new RgbColor(px[2], px[1], px[0]);
                    ref var slot = ref destPixels[rowOffset + gx];
                    if (!anyDiff &&
                        (Math.Abs(slot.R - col.R) > 1 ||
                         Math.Abs(slot.G - col.G) > 1 ||
                         Math.Abs(slot.B - col.B) > 1))
                    {
                        anyDiff = true;
                    }
                    slot = col;
                }
            }
            _hasCapturedFirstFrame = true;
            frameChanged = anyDiff;
            return true;
        }
        finally
        {
            // ID3D11DeviceContext::Unmap (vtable index 15)
            var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVtableMethod(_d3dContext, 15);
            unmap(_d3dContext, _stagingTex, 0);
        }
    }

    private unsafe bool EnsureGpuDownscalePipeline(int gridW, int gridH)
    {
        if (_gpuDownscaleInitAttempted && !_gpuDownscaleAvailable)
            return false;

        if (!_gpuDownscaleInitAttempted)
        {
            _gpuDownscaleInitAttempted = true;
            try
            {
                byte[] srcBytes = Encoding.ASCII.GetBytes(DownscaleHlsl);
                IntPtr vsBlob = IntPtr.Zero, psBlob = IntPtr.Zero, errBlob = IntPtr.Zero;
                IntPtr d3dCompilerLib = IntPtr.Zero;
                try
                {
                    // Load d3dcompiler_47.dll dynamically and unload immediately after shader creation
                    // so ~4.5 MB of compiler code/tables are freed from working set even during Screen Sync.
                    if (!NativeLibrary.TryLoad("d3dcompiler_47.dll", out d3dCompilerLib) ||
                        !NativeLibrary.TryGetExport(d3dCompilerLib, "D3DCompile", out IntPtr d3dCompileAddr))
                    {
                        return false;
                    }

                    var d3dCompile = (delegate* unmanaged[Stdcall]<IntPtr, nuint, IntPtr, IntPtr, IntPtr, byte*, byte*, uint, uint, out IntPtr, out IntPtr, int>)d3dCompileAddr;
                    byte[] vsEntry = "VSMain\0"u8.ToArray();
                    byte[] vsTarget = "vs_4_0\0"u8.ToArray();
                    byte[] psEntry = "PSMain\0"u8.ToArray();
                    byte[] psTarget = "ps_4_0\0"u8.ToArray();

                    fixed (byte* pSrc = srcBytes)
                    fixed (byte* pVsEntry = vsEntry)
                    fixed (byte* pVsTarget = vsTarget)
                    fixed (byte* pPsEntry = psEntry)
                    fixed (byte* pPsTarget = psTarget)
                    {
                        int hrVs = d3dCompile((IntPtr)pSrc, (nuint)srcBytes.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, pVsEntry, pVsTarget, 0, 0, out vsBlob, out errBlob);
                        ReleaseCom(errBlob); errBlob = IntPtr.Zero;
                        if (hrVs != 0 || vsBlob == IntPtr.Zero) return false;

                        int hrPs = d3dCompile((IntPtr)pSrc, (nuint)srcBytes.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, pPsEntry, pPsTarget, 0, 0, out psBlob, out errBlob);
                        ReleaseCom(errBlob); errBlob = IntPtr.Zero;
                        if (hrPs != 0 || psBlob == IntPtr.Zero) return false;
                    }

                    var getBufPtr = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)GetVtableMethod(vsBlob, 3);
                    var getBufSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)GetVtableMethod(vsBlob, 4);

                    // ID3D11Device::CreateVertexShader (vtable index 12)
                    var createVs = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 12);
                    if (createVs(_d3dDevice, getBufPtr(vsBlob), getBufSize(vsBlob), IntPtr.Zero, out _vs) != 0 || _vs == IntPtr.Zero)
                        return false;

                    var getPsPtr = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)GetVtableMethod(psBlob, 3);
                    var getPsSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)GetVtableMethod(psBlob, 4);

                    // ID3D11Device::CreatePixelShader (vtable index 15)
                    var createPs = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 15);
                    if (createPs(_d3dDevice, getPsPtr(psBlob), getPsSize(psBlob), IntPtr.Zero, out _ps) != 0 || _ps == IntPtr.Zero)
                        return false;
                }
                finally
                {
                    ReleaseCom(vsBlob);
                    ReleaseCom(psBlob);
                    ReleaseCom(errBlob);
                    if (d3dCompilerLib != IntPtr.Zero)
                    {
                        NativeLibrary.Free(d3dCompilerLib);
                    }
                }

                // ID3D11Device::CreateSamplerState (vtable index 23)
                var sampDesc = new D3D11_SAMPLER_DESC
                {
                    Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                    AddressU = D3D11_TEXTURE_ADDRESS_CLAMP,
                    AddressV = D3D11_TEXTURE_ADDRESS_CLAMP,
                    AddressW = D3D11_TEXTURE_ADDRESS_CLAMP,
                    ComparisonFunc = D3D11_COMPARISON_NEVER,
                    MinLOD = 0f,
                    MaxLOD = float.MaxValue
                };
                var createSampler = (delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_SAMPLER_DESC, out IntPtr, int>)GetVtableMethod(_d3dDevice, 23);
                if (createSampler(_d3dDevice, ref sampDesc, out _linearSampler) != 0 || _linearSampler == IntPtr.Zero)
                    return false;

                _gpuDownscaleAvailable = true;
            }
            catch
            {
                _gpuDownscaleAvailable = false;
                ReleaseGpuDownscalePipeline();
                return false;
            }
        }

        if (_downscaleRtv != IntPtr.Zero && _smallGridW == gridW && _smallGridH == gridH)
            return true;

        ReleaseSmallTargets();

        var rtDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)gridW,
            Height = (uint)gridH,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_RENDER_TARGET,
            CPUAccessFlags = 0,
            MiscFlags = 0
        };

        // ID3D11Device::CreateTexture2D (vtable index 5)
        var createTex = (delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 5);
        if (createTex(_d3dDevice, ref rtDesc, IntPtr.Zero, out _downscaleRtTex) != 0 || _downscaleRtTex == IntPtr.Zero)
            return false;

        // ID3D11Device::CreateRenderTargetView (vtable index 9)
        var createRtv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 9);
        if (createRtv(_d3dDevice, _downscaleRtTex, IntPtr.Zero, out _downscaleRtv) != 0 || _downscaleRtv == IntPtr.Zero)
        {
            ReleaseSmallTargets();
            return false;
        }

        var stgDesc = rtDesc;
        stgDesc.Usage = D3D11_USAGE_STAGING;
        stgDesc.BindFlags = 0;
        stgDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;

        if (createTex(_d3dDevice, ref stgDesc, IntPtr.Zero, out _smallStaging0) != 0 || _smallStaging0 == IntPtr.Zero ||
            createTex(_d3dDevice, ref stgDesc, IntPtr.Zero, out _smallStaging1) != 0 || _smallStaging1 == IntPtr.Zero)
        {
            ReleaseSmallTargets();
            return false;
        }

        _smallGridW = gridW;
        _smallGridH = gridH;
        _writeSlot = 0;
        _lastWrittenSlot = -1;
        _hasUnreadSmallFrame = false;
        return true;
    }

    private unsafe bool Initialize(int displayIndex)
    {
        if (_d3dDevice == IntPtr.Zero)
        {
            uint[] levels = { 0xB100, 0xB000, 0xA100 }; // 11_1, 11_0, 10_1
            int hr = D3D11CreateDevice(
                IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels, (uint)levels.Length, D3D11_SDK_VERSION,
                out _d3dDevice, out _, out _d3dContext);
            if (hr != 0 || _d3dDevice == IntPtr.Zero)
            {
                _failedPermanently = true;
                return false;
            }
        }

        Guid iidDxgiDevice = IID_IDXGIDevice;
        var qiDevice = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVtableMethod(_d3dDevice, 0);
        IntPtr dxgiDevice = IntPtr.Zero;
        if (qiDevice(_d3dDevice, &iidDxgiDevice, &dxgiDevice) != 0 || dxgiDevice == IntPtr.Zero)
            return false;

        try
        {
            // IDXGIDevice::SetGPUThreadPriority (vtable index 10): lowest priority (-7) so games ALWAYS win GPU scheduling!
            var setGpuPriority = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)GetVtableMethod(dxgiDevice, 10);
            _ = setGpuPriority(dxgiDevice, -7);

            // IDXGIDevice::GetAdapter (vtable index 7)
            var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtableMethod(dxgiDevice, 7);
            if (getAdapter(dxgiDevice, out IntPtr adapter) != 0 || adapter == IntPtr.Zero)
                return false;

            try
            {
                // IDXGIAdapter::EnumOutputs (vtable index 7)
                var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtableMethod(adapter, 7);
                if (enumOutputs(adapter, (uint)Math.Max(0, displayIndex), out IntPtr output) != 0 || output == IntPtr.Zero)
                {
                    if (displayIndex == 0 || enumOutputs(adapter, 0, out output) != 0 || output == IntPtr.Zero)
                        return false;
                }

                try
                {
                    Guid iidOutput1 = IID_IDXGIOutput1;
                    var qiOut = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVtableMethod(output, 0);
                    IntPtr output1 = IntPtr.Zero;
                    if (qiOut(output, &iidOutput1, &output1) != 0 || output1 == IntPtr.Zero)
                        return false;

                    try
                    {
                        // IDXGIOutput1::DuplicateOutput (vtable index 22)
                        var dupOut = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)GetVtableMethod(output1, 22);
                        if (dupOut(output1, _d3dDevice, out _duplication) != 0 || _duplication == IntPtr.Zero)
                            return false;

                        _outputIndex = displayIndex;
                        return true;
                    }
                    finally { ReleaseCom(output1); }
                }
                finally { ReleaseCom(output); }
            }
            finally { ReleaseCom(adapter); }
        }
        finally { ReleaseCom(dxgiDevice); }
    }

    private unsafe void EnsureStagingTexture(IntPtr desktopTex)
    {
        // ID3D11Texture2D::GetDesc (vtable index 10)
        var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, out D3D11_TEXTURE2D_DESC, void>)GetVtableMethod(desktopTex, 10);
        getDesc(desktopTex, out var desc);

        if (_stagingTex != IntPtr.Zero && _width == (int)desc.Width && _height == (int)desc.Height)
            return;

        ReleaseCom(_stagingTex);
        _stagingTex = IntPtr.Zero;
        _width = (int)desc.Width;
        _height = (int)desc.Height;

        var stagingDesc = desc;
        stagingDesc.Usage = D3D11_USAGE_STAGING;
        stagingDesc.BindFlags = 0;
        stagingDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        stagingDesc.MiscFlags = 0;

        // ID3D11Device::CreateTexture2D (vtable index 5)
        var createTex = (delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtableMethod(_d3dDevice, 5);
        createTex(_d3dDevice, ref stagingDesc, IntPtr.Zero, out _stagingTex);
    }

    private void EnsureSampleLuts(int gridW, int gridH)
    {
        if (_sampleXBytes.Length == gridW && _sampleY.Length == gridH && _lutWidth == _width && _lutHeight == _height)
            return;

        _sampleXBytes = new int[gridW];
        _sampleY = new int[gridH];
        for (int gx = 0; gx < gridW; gx++)
        {
            _sampleXBytes[gx] = Math.Clamp((int)((gx + 0.5) * _width / gridW), 0, _width - 1) * 4;
        }
        for (int gy = 0; gy < gridH; gy++)
        {
            _sampleY[gy] = Math.Clamp((int)((gy + 0.5) * _height / gridH), 0, _height - 1);
        }
        _lutWidth = _width;
        _lutHeight = _height;
    }

    private void ReleaseSmallTargets()
    {
        ReleaseCom(_smallStaging0); _smallStaging0 = IntPtr.Zero;
        ReleaseCom(_smallStaging1); _smallStaging1 = IntPtr.Zero;
        ReleaseCom(_downscaleRtv); _downscaleRtv = IntPtr.Zero;
        ReleaseCom(_downscaleRtTex); _downscaleRtTex = IntPtr.Zero;
        _smallGridW = 0;
        _smallGridH = 0;
        _writeSlot = 0;
        _lastWrittenSlot = -1;
        _hasUnreadSmallFrame = false;
    }

    private void ReleaseGpuDownscalePipeline()
    {
        ReleaseSmallTargets();
        ReleaseCom(_linearSampler); _linearSampler = IntPtr.Zero;
        ReleaseCom(_ps); _ps = IntPtr.Zero;
        ReleaseCom(_vs); _vs = IntPtr.Zero;
        _gpuDownscaleAvailable = false;
        _gpuDownscaleInitAttempted = false;
    }

    private void ReleaseDuplication()
    {
        ReleaseCom(_stagingTex); _stagingTex = IntPtr.Zero;
        ReleaseCom(_duplication); _duplication = IntPtr.Zero;
        _outputIndex = -1;
        _width = 0; _height = 0;
        _hasCapturedFirstFrame = false;
        _lastWrittenSlot = -1;
        _hasUnreadSmallFrame = false;
    }

    private static unsafe IntPtr GetVtableMethod(IntPtr comPtr, int index)
    {
        IntPtr vtable = *(IntPtr*)comPtr;
        return *((IntPtr*)vtable + index);
    }

    private static unsafe void ReleaseCom(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtableMethod(ptr, 2);
        release(ptr);
    }

    public void ReleaseCaptureResources()
    {
        ReleaseDuplication();
        ReleaseGpuDownscalePipeline();
        ReleaseCom(_d3dContext); _d3dContext = IntPtr.Zero;
        ReleaseCom(_d3dDevice); _d3dDevice = IntPtr.Zero;
    }

    public void Dispose()
    {
        ReleaseCaptureResources();
    }

    #region D3D11 / DXGI Constants & Structs
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_USAGE_DEFAULT = 0;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_BIND_RENDER_TARGET = 0x20;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;
    private const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    private const uint D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    private const uint D3D11_COMPARISON_NEVER = 1;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public long PointerPositionX;
        public long PointerPositionY;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIEWPORT
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SAMPLER_DESC
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public float BorderColor0;
        public float BorderColor1;
        public float BorderColor2;
        public float BorderColor3;
        public float MinLOD;
        public float MaxLOD;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter, int driverType, IntPtr software, uint flags,
        [In] uint[] pFeatureLevels, uint featureLevels, uint sdkVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);
    #endregion
}
