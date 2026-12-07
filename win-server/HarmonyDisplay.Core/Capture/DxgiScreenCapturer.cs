using System.Runtime.InteropServices;

namespace HarmonyDisplay.Core.Capture;

/// <summary>
/// 采集结果状态。
/// </summary>
public enum CaptureFrameStatus
{
    Acquired,
    TimeoutNoChange,
    AccessLost
}

/// <summary>
/// 基于 DXGI Desktop Duplication API 的低延迟副屏采集器。
/// 支持指定任意物理/虚拟显示器、自动合成鼠标光标，并在分辨率变更或 UAC 切屏时通知重建。
/// </summary>
public sealed unsafe class DxgiScreenCapturer : IScreenCapturer
{
    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _duplication;
    private IntPtr _stagingTexture;

    private byte[] _frameBuffer = Array.Empty<byte>();
    private byte[] _composedBuffer = Array.Empty<byte>();
    private byte[] _pointerShapeBuffer = Array.Empty<byte>();
    private DxgiNative.DXGI_OUTDUPL_POINTER_SHAPE_INFO _pointerShapeInfo;
    private uint _outputRotation = 1; // 1=IDENTITY, 2=ROTATE90, 3=ROTATE180, 4=ROTATE270
    private int _pointerX;
    private int _pointerY;
    private bool _pointerVisible;
    private bool _hasInitialDesktopFrame;

    public string BackendName => "DXGI Desktop Duplication";
    public string DeviceName { get; private set; } = string.Empty;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride => Width * 4;

    /// <summary>
    /// 初始化并绑定到指定的 Windows 显示器（如 \\.\DISPLAY2）。
    /// </summary>
    public void Initialize(string targetDeviceName)
    {
        Dispose();
        GdiScreenCapturer.TryEnablePerMonitorDpiAwareness();

        var hr = DxgiNative.CreateDXGIFactory1(DxgiNative.IID_IDXGIFactory1, out var factory);
        if (hr < 0 || factory == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CreateDXGIFactory1 失败：0x{hr:X8}");
        }

        IntPtr matchedAdapter = IntPtr.Zero;
        IntPtr matchedOutput = IntPtr.Zero;

        try
        {
            uint adapterIndex = 0;
            while (DxgiNative.Factory1_EnumAdapters1(factory, adapterIndex++, out var adapter) == DxgiNative.S_OK)
            {
                var keepAdapter = false;
                try
                {
                    uint outputIndex = 0;
                    while (DxgiNative.Adapter_EnumOutputs(adapter, outputIndex++, out var output) == DxgiNative.S_OK)
                    {
                        var keepOutput = false;
                        try
                        {
                            if (DxgiNative.Output_GetDesc(output, out var desc) == DxgiNative.S_OK)
                            {
                                var devName = desc.GetDeviceNameString();
                                if (string.Equals(devName, targetDeviceName, StringComparison.OrdinalIgnoreCase) ||
                                    (string.IsNullOrEmpty(targetDeviceName) && matchedOutput == IntPtr.Zero))
                                {
                                    DeviceName = devName;
                                    Width = desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left;
                                    Height = desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top;
                                    _outputRotation = desc.Rotation;
                                    matchedAdapter = adapter;
                                    matchedOutput = output;
                                    keepAdapter = true;
                                    keepOutput = true;
                                    break;
                                }
                            }
                        }
                        finally
                        {
                            if (!keepOutput)
                            {
                                DxgiNative.SafeRelease(ref output);
                            }
                        }
                    }
                }
                finally
                {
                    if (!keepAdapter)
                    {
                        DxgiNative.SafeRelease(ref adapter);
                    }
                }

                if (matchedOutput != IntPtr.Zero)
                {
                    break;
                }
            }

            if (matchedOutput == IntPtr.Zero || matchedAdapter == IntPtr.Zero)
            {
                throw new InvalidOperationException($"未在 DXGI 适配器中找到显示器：{targetDeviceName}。");
            }

            // 在对应显卡适配器上创建 D3D11 设备
            uint* featureLevels = stackalloc uint[] { 0xb100, 0xb000, 0xa100 }; // 11.1, 11.0, 10.1
            hr = DxgiNative.D3D11CreateDevice(
                matchedAdapter,
                DxgiNative.D3D_DRIVER_TYPE_UNKNOWN,
                IntPtr.Zero,
                DxgiNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                featureLevels,
                3,
                DxgiNative.D3D11_SDK_VERSION,
                out _device,
                out _,
                out _context);

            if (hr < 0)
            {
                throw new InvalidOperationException($"D3D11CreateDevice 失败：0x{hr:X8}");
            }

            hr = DxgiNative.QueryInterface(matchedOutput, DxgiNative.IID_IDXGIOutput1, out var output1);
            if (hr < 0 || output1 == IntPtr.Zero)
            {
                throw new InvalidOperationException($"获取 IDXGIOutput1 失败：0x{hr:X8}");
            }

            try
            {
                hr = DxgiNative.Output1_DuplicateOutput(output1, _device, out _duplication);
                if (hr < 0 || _duplication == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"DuplicateOutput 失败（0x{hr:X8}），请确认显示器处于激活扩展状态且未处于锁屏界面。");
                }
            }
            finally
            {
                DxgiNative.SafeRelease(ref output1);
            }

            _frameBuffer = new byte[Width * Height * 4];
            _composedBuffer = new byte[Width * Height * 4];
            _hasInitialDesktopFrame = false;
        }
        finally
        {
            DxgiNative.SafeRelease(ref matchedOutput);
            DxgiNative.SafeRelease(ref matchedAdapter);
            DxgiNative.SafeRelease(ref factory);
        }
    }

    /// <summary>
    /// 采集一帧桌面图像（BGRA32，紧凑行距 Width * 4），并叠加当前鼠标光标。
    /// </summary>
    public CaptureFrameStatus TryCaptureFrame(int timeoutMs, out ReadOnlySpan<byte> bgraFrame)
    {
        bgraFrame = default;
        if (_duplication == IntPtr.Zero)
        {
            return CaptureFrameStatus.AccessLost;
        }

        var hr = DxgiNative.Duplication_AcquireNextFrame(
            _duplication,
            (uint)Math.Max(0, timeoutMs),
            out var frameInfo,
            out var desktopResource);

        if (hr == DxgiNative.DXGI_ERROR_WAIT_TIMEOUT)
        {
            return CaptureFrameStatus.TimeoutNoChange;
        }

        if (hr == DxgiNative.DXGI_ERROR_ACCESS_LOST)
        {
            return CaptureFrameStatus.AccessLost;
        }

        if (hr < 0)
        {
            return CaptureFrameStatus.AccessLost;
        }

        try
        {
            var desktopUpdated = frameInfo.LastPresentTime != 0 || !_hasInitialDesktopFrame;
            var mouseUpdated = frameInfo.LastMouseUpdateTime != 0;

            if (desktopUpdated && desktopResource != IntPtr.Zero)
            {
                if (DxgiNative.QueryInterface(desktopResource, DxgiNative.IID_ID3D11Texture2D, out var desktopTex) == DxgiNative.S_OK)
                {
                    try
                    {
                        EnsureStagingTexture(desktopTex);
                        DxgiNative.Context_CopyResource(_context, _stagingTexture, desktopTex);

                        var mapHr = DxgiNative.Context_Map(_context, _stagingTexture, 0, DxgiNative.D3D11_MAP_READ, 0, out var mapped);
                        if (mapHr == DxgiNative.S_OK)
                        {
                            try
                            {
                                DxgiNative.Texture2D_GetDesc(_stagingTexture, out var texDesc);
                                var texW = (int)texDesc.Width;
                                var texH = (int)texDesc.Height;

                                // 若桌面旋转了 90°/270° 且纹理尺寸与逻辑桌面尺寸互换（说明 DXGI 返回了未旋转的底层缓冲），自动旋转为正方向！
                                if (_outputRotation == 2 && texW == Height && texH == Width)
                                {
                                    // DXGI_MODE_ROTATION_ROTATE90：还原正向竖屏
                                    CopyRotated270((byte*)mapped.pData, (int)mapped.RowPitch, texW, texH, _frameBuffer);
                                }
                                else if (_outputRotation == 4 && texW == Height && texH == Width)
                                {
                                    // DXGI_MODE_ROTATION_ROTATE270：还原正向竖屏
                                    CopyRotated90((byte*)mapped.pData, (int)mapped.RowPitch, texW, texH, _frameBuffer);
                                }
                                else if (_outputRotation == 3 && texW == Width && texH == Height)
                                {
                                    // DXGI_MODE_ROTATION_ROTATE180：旋转 180°
                                    CopyRotated180((byte*)mapped.pData, (int)mapped.RowPitch, texW, texH, _frameBuffer);
                                }
                                else
                                {
                                    var copyW = Math.Min(Width, texW);
                                    var copyH = Math.Min(Height, texH);
                                    var rowBytes = copyW * 4;
                                    var dstStride = Width * 4;
                                    fixed (byte* dstBase = _frameBuffer)
                                    {
                                        var srcPtr = (byte*)mapped.pData;
                                        for (var y = 0; y < copyH; y++)
                                        {
                                            Buffer.MemoryCopy(srcPtr + y * mapped.RowPitch, dstBase + y * dstStride, dstStride, rowBytes);
                                        }
                                    }
                                }

                                _hasInitialDesktopFrame = true;
                            }
                            finally
                            {
                                DxgiNative.Context_Unmap(_context, _stagingTexture, 0);
                            }
                        }
                    }
                    finally
                    {
                        DxgiNative.SafeRelease(ref desktopTex);
                    }
                }
            }

            if (mouseUpdated)
            {
                _pointerVisible = frameInfo.PointerPosition.Visible != 0;
                _pointerX = frameInfo.PointerPosition.Position.X;
                _pointerY = frameInfo.PointerPosition.Position.Y;

                if (frameInfo.PointerShapeBufferSize > 0)
                {
                    if (_pointerShapeBuffer.Length < frameInfo.PointerShapeBufferSize)
                    {
                        _pointerShapeBuffer = new byte[frameInfo.PointerShapeBufferSize];
                    }

                    fixed (byte* pShape = _pointerShapeBuffer)
                    {
                        var shapeHr = DxgiNative.Duplication_GetFramePointerShape(
                            _duplication,
                            (uint)_pointerShapeBuffer.Length,
                            (IntPtr)pShape,
                            out _,
                            out _pointerShapeInfo);
                        if (shapeHr < 0)
                        {
                            _pointerShapeInfo = default;
                        }
                    }
                }
            }

            if (!_hasInitialDesktopFrame)
            {
                return CaptureFrameStatus.TimeoutNoChange;
            }

            if (_pointerVisible && _pointerShapeInfo.Width > 0 && _pointerShapeInfo.Height > 0 && _pointerShapeBuffer.Length > 0)
            {
                Buffer.BlockCopy(_frameBuffer, 0, _composedBuffer, 0, _frameBuffer.Length);
                CompositePointer(_composedBuffer);
                bgraFrame = _composedBuffer;
            }
            else
            {
                bgraFrame = _frameBuffer;
            }

            return CaptureFrameStatus.Acquired;
        }
        finally
        {
            DxgiNative.SafeRelease(ref desktopResource);
            DxgiNative.Duplication_ReleaseFrame(_duplication);
        }
    }

    /// <summary>
    /// 获取最近一帧画面（用于客户端刚连接请求 IDR 关键帧时，即便桌面静止也能立刻推帧）。
    /// </summary>
    public bool TryGetLastFrame(out ReadOnlySpan<byte> bgraFrame)
    {
        if (!_hasInitialDesktopFrame || _frameBuffer.Length == 0)
        {
            bgraFrame = default;
            return false;
        }

        if (_pointerVisible && _pointerShapeInfo.Width > 0 && _pointerShapeInfo.Height > 0 && _pointerShapeBuffer.Length > 0)
        {
            Buffer.BlockCopy(_frameBuffer, 0, _composedBuffer, 0, _frameBuffer.Length);
            CompositePointer(_composedBuffer);
            bgraFrame = _composedBuffer;
        }
        else
        {
            bgraFrame = _frameBuffer;
        }

        return true;
    }

    private void EnsureStagingTexture(IntPtr desktopTex)
    {
        DxgiNative.Texture2D_GetDesc(desktopTex, out var desc);

        if (_stagingTexture != IntPtr.Zero)
        {
            DxgiNative.Texture2D_GetDesc(_stagingTexture, out var existing);
            if (existing.Width == desc.Width && existing.Height == desc.Height && existing.Format == desc.Format)
            {
                return;
            }

            DxgiNative.SafeRelease(ref _stagingTexture);
        }

        // 注意：当显示器处于 90°/270° 旋转时，Staging 纹理保持与桌面原始纹理一致，输出逻辑宽高保持 DesktopCoordinates 宽高！
        var logicalW = (_outputRotation is 2 or 4 && desc.Width == (uint)Height && desc.Height == (uint)Width)
            ? Width
            : (int)desc.Width;
        var logicalH = (_outputRotation is 2 or 4 && desc.Width == (uint)Height && desc.Height == (uint)Width)
            ? Height
            : (int)desc.Height;

        Width = logicalW;
        Height = logicalH;
        if (_frameBuffer.Length != Width * Height * 4)
        {
            _frameBuffer = new byte[Width * Height * 4];
            _composedBuffer = new byte[Width * Height * 4];
        }

        var stagingDesc = desc;
        stagingDesc.Usage = DxgiNative.D3D11_USAGE_STAGING;
        stagingDesc.BindFlags = 0;
        stagingDesc.CPUAccessFlags = DxgiNative.D3D11_CPU_ACCESS_READ;
        stagingDesc.MiscFlags = 0;

        var hr = DxgiNative.Device_CreateTexture2D(_device, stagingDesc, out _stagingTexture);
        if (hr < 0 || _stagingTexture == IntPtr.Zero)
        {
            throw new InvalidOperationException($"创建 D3D11 Staging 纹理失败：0x{hr:X8}");
        }
    }

    private void CompositePointer(byte[] dst)
    {
        var shapeW = (int)_pointerShapeInfo.Width;
        var shapeH = _pointerShapeInfo.Type == DxgiNative.DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME
            ? (int)_pointerShapeInfo.Height / 2
            : (int)_pointerShapeInfo.Height;
        var pitch = (int)_pointerShapeInfo.Pitch;

        for (var y = 0; y < shapeH; y++)
        {
            var dstY = _pointerY + y;
            if ((uint)dstY >= (uint)Height) continue;

            for (var x = 0; x < shapeW; x++)
            {
                var dstX = _pointerX + x;
                if ((uint)dstX >= (uint)Width) continue;

                var dstIdx = (dstY * Width + dstX) * 4;

                if (_pointerShapeInfo.Type == DxgiNative.DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME)
                {
                    var byteIdx = y * pitch + (x >> 3);
                    var xorByteIdx = (y + shapeH) * pitch + (x >> 3);
                    if (xorByteIdx >= _pointerShapeBuffer.Length) continue;

                    var mask = (byte)(0x80 >> (x & 7));
                    var andBit = (_pointerShapeBuffer[byteIdx] & mask) != 0;
                    var xorBit = (_pointerShapeBuffer[xorByteIdx] & mask) != 0;

                    if (!andBit && !xorBit)
                    {
                        dst[dstIdx] = 0;
                        dst[dstIdx + 1] = 0;
                        dst[dstIdx + 2] = 0;
                    }
                    else if (!andBit && xorBit)
                    {
                        dst[dstIdx] = 255;
                        dst[dstIdx + 1] = 255;
                        dst[dstIdx + 2] = 255;
                    }
                    else if (andBit && xorBit)
                    {
                        dst[dstIdx] = (byte)(255 - dst[dstIdx]);
                        dst[dstIdx + 1] = (byte)(255 - dst[dstIdx + 1]);
                        dst[dstIdx + 2] = (byte)(255 - dst[dstIdx + 2]);
                    }
                }
                else if (_pointerShapeInfo.Type == DxgiNative.DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR)
                {
                    var srcIdx = y * pitch + x * 4;
                    if (srcIdx + 3 >= _pointerShapeBuffer.Length) continue;

                    var alpha = _pointerShapeBuffer[srcIdx + 3];
                    if (alpha == 0) continue;

                    if (alpha == 255)
                    {
                        dst[dstIdx] = _pointerShapeBuffer[srcIdx];
                        dst[dstIdx + 1] = _pointerShapeBuffer[srcIdx + 1];
                        dst[dstIdx + 2] = _pointerShapeBuffer[srcIdx + 2];
                    }
                    else
                    {
                        var inv = 255 - alpha;
                        dst[dstIdx] = (byte)((_pointerShapeBuffer[srcIdx] * alpha + dst[dstIdx] * inv) / 255);
                        dst[dstIdx + 1] = (byte)((_pointerShapeBuffer[srcIdx + 1] * alpha + dst[dstIdx + 1] * inv) / 255);
                        dst[dstIdx + 2] = (byte)((_pointerShapeBuffer[srcIdx + 2] * alpha + dst[dstIdx + 2] * inv) / 255);
                    }
                }
                else if (_pointerShapeInfo.Type == DxgiNative.DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR)
                {
                    var srcIdx = y * pitch + x * 4;
                    if (srcIdx + 3 >= _pointerShapeBuffer.Length) continue;

                    var maskFlag = _pointerShapeBuffer[srcIdx + 3];
                    if (maskFlag != 0)
                    {
                        dst[dstIdx] ^= _pointerShapeBuffer[srcIdx];
                        dst[dstIdx + 1] ^= _pointerShapeBuffer[srcIdx + 1];
                        dst[dstIdx + 2] ^= _pointerShapeBuffer[srcIdx + 2];
                    }
                    else
                    {
                        dst[dstIdx] = _pointerShapeBuffer[srcIdx];
                        dst[dstIdx + 1] = _pointerShapeBuffer[srcIdx + 1];
                        dst[dstIdx + 2] = _pointerShapeBuffer[srcIdx + 2];
                    }
                }
            }
        }
    }

    private static void CopyRotated90(byte* src, int srcPitch, int srcW, int srcH, byte[] dst)
    {
        // 输出尺寸：dstW = srcH, dstH = srcW；DXGI 90° 顺时针旋转映射：(sx, sy) -> (dx = srcH - 1 - sy, dy = sx) 或其逆，
        // 在 Windows DXGI_MODE_ROTATION_ROTATE90 下桌面是逆时针旋转 90° 存放在横向纹理中，还原正向需顺时针旋转 90°：
        // dx = sy, dy = srcW - 1 - sx（若画面倒置可对应 ROTATE270）
        var dstW = srcH;
        fixed (byte* dstBase = dst)
        {
            var dstPtr = dstBase;
            Parallel.For(0, srcH, sy =>
            {
                var srcRow = (uint*)(src + (long)sy * srcPitch);
                for (var sx = 0; sx < srcW; sx++)
                {
                    var dx = sy;
                    var dy = srcW - 1 - sx;
                    *((uint*)(dstPtr + ((long)dy * dstW + dx) * 4)) = srcRow[sx];
                }
            });
        }
    }

    private static void CopyRotated270(byte* src, int srcPitch, int srcW, int srcH, byte[] dst)
    {
        var dstW = srcH;
        fixed (byte* dstBase = dst)
        {
            var dstPtr = dstBase;
            Parallel.For(0, srcH, sy =>
            {
                var srcRow = (uint*)(src + (long)sy * srcPitch);
                for (var sx = 0; sx < srcW; sx++)
                {
                    var dx = srcH - 1 - sy;
                    var dy = sx;
                    *((uint*)(dstPtr + ((long)dy * dstW + dx) * 4)) = srcRow[sx];
                }
            });
        }
    }

    private static void CopyRotated180(byte* src, int srcPitch, int srcW, int srcH, byte[] dst)
    {
        fixed (byte* dstBase = dst)
        {
            var dstPtr = dstBase;
            Parallel.For(0, srcH, sy =>
            {
                var srcRow = (uint*)(src + (long)sy * srcPitch);
                var dstRow = (uint*)(dstPtr + (long)(srcH - 1 - sy) * srcW * 4);
                for (var sx = 0; sx < srcW; sx++)
                {
                    dstRow[srcW - 1 - sx] = srcRow[sx];
                }
            });
        }
    }

    public void Dispose()
    {
        DxgiNative.SafeRelease(ref _stagingTexture);
        DxgiNative.SafeRelease(ref _duplication);
        DxgiNative.SafeRelease(ref _context);
        DxgiNative.SafeRelease(ref _device);
        _hasInitialDesktopFrame = false;
    }
}
