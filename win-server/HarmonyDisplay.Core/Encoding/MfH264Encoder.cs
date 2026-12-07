using System.Runtime.InteropServices;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.Core.Encoding;

/// <summary>
/// 编码后的单帧 H.264 数据结果。
/// </summary>
public readonly record struct EncodedVideoFrame(
    byte[] Data,
    long TimestampUs,
    bool IsKeyFrame,
    bool HasSpsPps);

/// <summary>
/// Windows Media Foundation H.264 编码器。
/// 优先激活 GPU 硬件编码器（如 RTX 4060 NVIDIA H.264 Encoder MFT / Intel QSV / AMD AMF），
/// 若硬件 MFT 不可用则自动无缝回退到 Windows 内置 H.264 编码器。
/// 全程关闭 B 帧、开启低延迟模式，输出标准 Annex-B 码流供鸿蒙 OH_VideoDecoder 直接硬解。
/// </summary>
public sealed unsafe class MfH264Encoder : IDisposable
{
    private static int _mfRefCount;
    private static readonly object _mfLock = new();

    private readonly Action<string>? _log;
    private readonly object _encodeLock = new();

    private IntPtr _activate;
    private IntPtr _transform;
    private IntPtr _eventGenerator;
    private IntPtr _codecApi;
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _dxgiManager;

    private uint _inputStreamId;
    private uint _outputStreamId;
    private bool _isAsyncMft;
    private bool _mftProvidesSamples;
    private uint _outputBufferSize;
    private int _pendingInputTokens;

    private byte[] _nv12Buffer = Array.Empty<byte>();
    private byte[]? _cachedSpsPps;
    private bool _mfStarted;
    private volatile bool _forceKeyFrameNext;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Fps { get; private set; }
    public int BitrateBps { get; private set; }
    public string EncoderName { get; private set; } = "未初始化";
    public bool IsHardwareAccelerated { get; private set; }
    public byte[]? CachedSpsPps => _cachedSpsPps;

    public MfH264Encoder(Action<string>? log = null)
    {
        _log = log;
    }

    public void Initialize(int rawWidth, int rawHeight, int fps, int bitrateBps, bool preferHardware = true)
    {
        lock (_encodeLock)
        {
            CleanupEncoderOnly();
            EnsureMfStarted();

            // H.264 NV12 要求宽高为偶数
            Width = Math.Max(2, rawWidth & ~1);
            Height = Math.Max(2, rawHeight & ~1);
            Fps = Math.Clamp(fps, 15, 120);
            BitrateBps = Math.Clamp(bitrateBps, 2_000_000, 100_000_000);
            _nv12Buffer = new byte[Width * Height * 3 / 2];
            _cachedSpsPps = null;
            _pendingInputTokens = 0;

            var attempts = new List<(string Label, uint Flags, bool IsHardware)>();
            if (preferHardware)
            {
                attempts.Add(("GPU 硬件 MFT",
                    MediaFoundationNative.MFT_ENUM_FLAG_HARDWARE |
                    MediaFoundationNative.MFT_ENUM_FLAG_ASYNCMFT |
                    MediaFoundationNative.MFT_ENUM_FLAG_SYNCMFT |
                    MediaFoundationNative.MFT_ENUM_FLAG_SORTANDFILTER,
                    true));
            }

            attempts.Add(("系统内置 MFT",
                MediaFoundationNative.MFT_ENUM_FLAG_SYNCMFT |
                MediaFoundationNative.MFT_ENUM_FLAG_LOCALMFT |
                MediaFoundationNative.MFT_ENUM_FLAG_SORTANDFILTER,
                false));

            Exception? lastError = null;
            foreach (var (label, flags, isHw) in attempts)
            {
                if (TryActivateAndConfigure(flags, isHw, out var error))
                {
                    _log?.Invoke($"[Encoder] 已就绪：{EncoderName} ({Width}×{Height} @ {Fps}fps, {BitrateBps / 1_000_000.0:F1} Mbps, 异步={_isAsyncMft})");
                    return;
                }

                lastError = error;
                _log?.Invoke($"[Encoder] 尝试 {label} 未成功（{error?.Message}），准备回退...");
            }

            throw new InvalidOperationException($"无法初始化任何 Media Foundation H.264 编码器：{lastError?.Message}", lastError);
        }
    }

    public void RequestKeyFrame()
    {
        _forceKeyFrameNext = true;
    }

    /// <summary>
    /// 编码一帧 BGRA32 桌面图像，返回零个或多个已就绪的 H.264 Annex-B 帧。
    /// </summary>
    public List<EncodedVideoFrame> EncodeBgraFrame(ReadOnlySpan<byte> bgra, int srcWidth, int srcHeight, long timestampUs)
    {
        var outputs = new List<EncodedVideoFrame>(2);

        lock (_encodeLock)
        {
            if (_transform == IntPtr.Zero)
            {
                return outputs;
            }

            BgraToNv12Converter.Convert(bgra, srcWidth, srcHeight, Width, Height, _nv12Buffer);

            var forcedIdr = _forceKeyFrameNext;
            if (forcedIdr && _codecApi != IntPtr.Zero)
            {
                MediaFoundationNative.CodecApi_SetUInt32(_codecApi, MediaFoundationNative.CODECAPI_AVEncVideoForceKeyFrame, 1);
                _forceKeyFrameNext = false;
            }

            var inputSample = CreateNv12Sample(_nv12Buffer, timestampUs * 10, 10_000_000L / Fps);
            try
            {
                if (_isAsyncMft)
                {
                    EncodeAsyncMft(inputSample, timestampUs, outputs);
                }
                else
                {
                    EncodeSyncMft(inputSample, timestampUs, outputs);
                }
            }
            finally
            {
                MediaFoundationNative.SafeRelease(ref inputSample);
            }
        }

        return outputs;
    }

    private void EncodeSyncMft(IntPtr inputSample, long fallbackTimestampUs, List<EncodedVideoFrame> outputs)
    {
        var hr = MediaFoundationNative.Transform_ProcessInput(_transform, _inputStreamId, inputSample, 0);
        if (hr < 0)
        {
            DrainSyncOutputs(fallbackTimestampUs, outputs);
            hr = MediaFoundationNative.Transform_ProcessInput(_transform, _inputStreamId, inputSample, 0);
            if (hr < 0)
            {
                return;
            }
        }

        DrainSyncOutputs(fallbackTimestampUs, outputs);
    }

    private void DrainSyncOutputs(long fallbackTimestampUs, List<EncodedVideoFrame> outputs)
    {
        for (var guard = 0; guard < 8; guard++)
        {
            if (!TryPullSingleOutput(fallbackTimestampUs, out var frame, out var needMoreInput))
            {
                if (needMoreInput)
                {
                    break;
                }
                break;
            }

            if (frame.HasValue)
            {
                outputs.Add(frame.Value);
            }
        }
    }

    private void EncodeAsyncMft(IntPtr inputSample, long fallbackTimestampUs, List<EncodedVideoFrame> outputs)
    {
        // 带超时短自旋/让出等待一个 METransformNeedInput 令牌（避免受 Windows 15.6ms Sleep 粒度拖累）
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (_pendingInputTokens <= 0 && sw.ElapsedMilliseconds < 150)
        {
            var gotEvent = PumpAsyncEventsNoWait(fallbackTimestampUs, outputs);
            if (_pendingInputTokens > 0)
            {
                break;
            }
            if (!gotEvent)
            {
                if (sw.ElapsedMilliseconds < 4)
                    Thread.SpinWait(250);
                else
                    Thread.Sleep(1);
            }
        }

        if (_pendingInputTokens > 0)
        {
            _pendingInputTokens--;
            var hr = MediaFoundationNative.Transform_ProcessInput(_transform, _inputStreamId, inputSample, 0);
            if (hr < 0)
            {
                _log?.Invoke($"[Encoder] 异步 MFT ProcessInput 返回 0x{hr:X8}");
            }
        }

        // 输入后短自旋等待 GPU 完成当前帧编码（RTX 4060 仅需 ~1-3ms），彻底消除 15.6ms Sleep 延迟
        sw.Restart();
        var initialOutputs = outputs.Count;
        while (outputs.Count == initialOutputs && sw.ElapsedMilliseconds < 25)
        {
            var gotEvent = PumpAsyncEventsNoWait(fallbackTimestampUs, outputs);
            if (outputs.Count > initialOutputs)
            {
                break;
            }
            if (!gotEvent)
            {
                if (sw.ElapsedMilliseconds < 8)
                    Thread.SpinWait(300);
                else
                    Thread.Sleep(1);
            }
        }
    }

    private bool PumpAsyncEventsNoWait(long fallbackTimestampUs, List<EncodedVideoFrame> outputs)
    {
        if (_eventGenerator == IntPtr.Zero)
        {
            return false;
        }

        var handledAny = false;
        for (var step = 0; step < 16; step++)
        {
            var hr = MediaFoundationNative.EventGenerator_GetEvent(
                _eventGenerator,
                MediaFoundationNative.MF_EVENT_FLAG_NO_WAIT,
                out var ev);
            if (hr == MediaFoundationNative.MF_E_NO_EVENTS_AVAILABLE || hr < 0 || ev == IntPtr.Zero)
            {
                break;
            }

            handledAny = true;
            try
            {
                if (MediaFoundationNative.MediaEvent_GetType(ev, out var evType) == MediaFoundationNative.S_OK)
                {
                    if (evType == MediaFoundationNative.METransformNeedInput)
                    {
                        _pendingInputTokens++;
                    }
                    else if (evType == MediaFoundationNative.METransformHaveOutput)
                    {
                        if (TryPullSingleOutput(fallbackTimestampUs, out var frame, out _) && frame.HasValue)
                        {
                            outputs.Add(frame.Value);
                        }
                    }
                }
            }
            finally
            {
                MediaFoundationNative.SafeRelease(ref ev);
            }
        }

        return handledAny;
    }

    private bool TryPullSingleOutput(long fallbackTimestampUs, out EncodedVideoFrame? frame, out bool needMoreInput)
    {
        frame = null;
        needMoreInput = false;

        IntPtr allocatedSample = IntPtr.Zero;
        IntPtr allocatedBuffer = IntPtr.Zero;

        var outData = new MediaFoundationNative.MFT_OUTPUT_DATA_BUFFER
        {
            dwStreamID = _outputStreamId,
            pSample = IntPtr.Zero,
            dwStatus = 0,
            pEvents = IntPtr.Zero
        };

        try
        {
            if (!_mftProvidesSamples)
            {
                var bufSize = Math.Max(_outputBufferSize, (uint)(Width * Height));
                if (MediaFoundationNative.MFCreateSample(out allocatedSample) < 0 ||
                    MediaFoundationNative.MFCreateMemoryBuffer(bufSize, out allocatedBuffer) < 0)
                {
                    return false;
                }

                MediaFoundationNative.Sample_AddBuffer(allocatedSample, allocatedBuffer);
                outData.pSample = allocatedSample;
            }

            var hr = MediaFoundationNative.Transform_ProcessOutput(_transform, 0, ref outData, out _);
            if (hr == MediaFoundationNative.MF_E_TRANSFORM_NEED_MORE_INPUT)
            {
                needMoreInput = true;
                return false;
            }

            if (hr == MediaFoundationNative.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                RefreshOutputStreamInfo();
                return false;
            }

            if (hr < 0 || outData.pSample == IntPtr.Zero)
            {
                return false;
            }

            var sample = outData.pSample;
            var tsUs = fallbackTimestampUs;
            if (MediaFoundationNative.Sample_GetSampleTime(sample, out var hns) == MediaFoundationNative.S_OK)
            {
                tsUs = hns / 10;
            }

            var isCleanPoint =
                MediaFoundationNative.Attributes_GetUINT32(sample, MediaFoundationNative.MFSampleExtension_CleanPoint, out var cp) == MediaFoundationNative.S_OK &&
                cp != 0;

            if (MediaFoundationNative.Sample_ConvertToContiguousBuffer(sample, out var outBuf) == MediaFoundationNative.S_OK && outBuf != IntPtr.Zero)
            {
                try
                {
                    if (MediaFoundationNative.Buffer_Lock(outBuf, out var ptr, out _, out var curLen) == MediaFoundationNative.S_OK && curLen > 0)
                    {
                        try
                        {
                            var raw = new byte[curLen];
                            Marshal.Copy(ptr, raw, 0, (int)curLen);

                            H264NalHelper.InspectFrame(raw, out var nalKeyFrame, out var hasSpsPps, out var extractedSpsPps);
                            if (extractedSpsPps is { Length: > 0 })
                            {
                                _cachedSpsPps = extractedSpsPps;
                            }

                            var isKeyFrame = isCleanPoint || nalKeyFrame;
                            if (isKeyFrame && !hasSpsPps && _cachedSpsPps is { Length: > 0 })
                            {
                                raw = H264NalHelper.EnsureSpsPpsPrefix(raw, _cachedSpsPps, out hasSpsPps);
                            }

                            frame = new EncodedVideoFrame(raw, tsUs, isKeyFrame, hasSpsPps);
                            return true;
                        }
                        finally
                        {
                            MediaFoundationNative.Buffer_Unlock(outBuf);
                        }
                    }
                }
                finally
                {
                    MediaFoundationNative.SafeRelease(ref outBuf);
                }
            }

            return false;
        }
        finally
        {
            if (outData.pEvents != IntPtr.Zero)
            {
                var evPtr = outData.pEvents;
                MediaFoundationNative.SafeRelease(ref evPtr);
            }

            if (_mftProvidesSamples && outData.pSample != IntPtr.Zero)
            {
                var samplePtr = outData.pSample;
                MediaFoundationNative.SafeRelease(ref samplePtr);
            }

            MediaFoundationNative.SafeRelease(ref allocatedBuffer);
            MediaFoundationNative.SafeRelease(ref allocatedSample);
        }
    }

    private bool TryActivateAndConfigure(uint enumFlags, bool isHardwarePass, out Exception? error)
    {
        error = null;

        var outTypeInfo = new MediaFoundationNative.MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = MediaFoundationNative.MFMediaType_Video,
            guidSubtype = MediaFoundationNative.MFVideoFormat_H264
        };

        var hr = MediaFoundationNative.MFTEnumEx(
            MediaFoundationNative.MFT_CATEGORY_VIDEO_ENCODER,
            enumFlags,
            null,
            &outTypeInfo,
            out var activates,
            out var count);

        if (hr < 0 || count == 0 || activates == null)
        {
            error = new InvalidOperationException($"MFTEnumEx 未找到匹配的 H.264 编码器（hr=0x{hr:X8}, count={count}）。");
            return false;
        }

        try
        {
            for (uint i = 0; i < count; i++)
            {
                var candidateActivate = activates[i];
                if (candidateActivate == IntPtr.Zero)
                {
                    continue;
                }

                // 立即转移所有权，避免失败时 CleanupEncoderOnly 与 finally 重复释放
                activates[i] = IntPtr.Zero;

                var friendlyName = MediaFoundationNative.Attributes_GetString(
                    candidateActivate, MediaFoundationNative.MFT_FRIENDLY_NAME_Attribute) ?? $"H.264 Encoder #{i}";

                try
                {
                    if (TrySetupCandidate(candidateActivate, friendlyName, isHardwarePass))
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                    _log?.Invoke($"[Encoder] 候选 [{friendlyName}] 配置失败：{ex.Message}");
                    CleanupEncoderOnly();
                }
            }

            error ??= new InvalidOperationException("候选 H.264 编码器均无法完成 NV12->H.264 配置。");
            return false;
        }
        finally
        {
            for (uint i = 0; i < count; i++)
            {
                var ptr = activates[i];
                if (ptr != IntPtr.Zero)
                {
                    MediaFoundationNative.SafeRelease(ref ptr);
                }
            }

            Marshal.FreeCoTaskMem((IntPtr)activates);
        }
    }

    private bool TrySetupCandidate(IntPtr activate, string friendlyName, bool isHardwarePass)
    {
        _activate = activate;

        var hr = MediaFoundationNative.Activate_ActivateObject(_activate, MediaFoundationNative.IID_IMFTransform, out _transform);
        if (hr < 0 || _transform == IntPtr.Zero)
        {
            throw new InvalidOperationException($"ActivateObject 失败：0x{hr:X8}");
        }

        _isAsyncMft = false;
        var d3d11Aware = false;
        if (MediaFoundationNative.Transform_GetAttributes(_transform, out var attrs) == MediaFoundationNative.S_OK && attrs != IntPtr.Zero)
        {
            try
            {
                if (MediaFoundationNative.Attributes_GetUINT32(attrs, MediaFoundationNative.MF_TRANSFORM_ASYNC, out var isAsync) == MediaFoundationNative.S_OK && isAsync != 0)
                {
                    _isAsyncMft = true;
                    MediaFoundationNative.Attributes_SetUINT32(attrs, MediaFoundationNative.MF_TRANSFORM_ASYNC_UNLOCK, 1);
                }

                if (MediaFoundationNative.Attributes_GetUINT32(attrs, MediaFoundationNative.MF_SA_D3D11_AWARE, out var aware) == MediaFoundationNative.S_OK && aware != 0)
                {
                    d3d11Aware = true;
                }
            }
            finally
            {
                MediaFoundationNative.SafeRelease(ref attrs);
            }
        }

        // 若硬件 MFT 支持 D3D11，则为其绑定 IMFDXGIDeviceManager 以解锁 GPU 硬件编码管线
        if (d3d11Aware && isHardwarePass)
        {
            TryAttachD3D11DeviceManager();
        }

        if (_isAsyncMft)
        {
            hr = MediaFoundationNative.QueryInterface(_transform, MediaFoundationNative.IID_IMFMediaEventGenerator, out _eventGenerator);
            if (hr < 0 || _eventGenerator == IntPtr.Zero)
            {
                throw new InvalidOperationException($"获取异步 MFT IMFMediaEventGenerator 失败：0x{hr:X8}");
            }
        }

        MediaFoundationNative.Transform_GetStreamIDs(_transform, out _inputStreamId, out _outputStreamId);

        if (MediaFoundationNative.QueryInterface(_transform, MediaFoundationNative.IID_ICodecAPI, out _codecApi) == MediaFoundationNative.S_OK && _codecApi != IntPtr.Zero)
        {
            MediaFoundationNative.CodecApi_SetBool(_codecApi, MediaFoundationNative.CODECAPI_AVLowLatencyMode, true);
            MediaFoundationNative.CodecApi_SetUInt32(_codecApi, MediaFoundationNative.CODECAPI_AVEncCommonRateControlMode, MediaFoundationNative.eAVEncCommonRateControlMode_CBR);
            MediaFoundationNative.CodecApi_SetUInt32(_codecApi, MediaFoundationNative.CODECAPI_AVEncCommonMeanBitRate, (uint)BitrateBps);
            MediaFoundationNative.CodecApi_SetUInt32(_codecApi, MediaFoundationNative.CODECAPI_AVEncMPVDefaultBPictureCount, 0);
            MediaFoundationNative.CodecApi_SetUInt32(_codecApi, MediaFoundationNative.CODECAPI_AVEncMPVGOPSize, (uint)(Fps * 2));
        }

        var outputType = CreateVideoMediaType(MediaFoundationNative.MFVideoFormat_H264, Width, Height, Fps, BitrateBps, setH264Profile: true);
        try
        {
            hr = MediaFoundationNative.Transform_SetOutputType(_transform, _outputStreamId, outputType, 0);
            if (hr < 0)
            {
                MediaFoundationNative.SafeRelease(ref outputType);
                outputType = CreateVideoMediaType(MediaFoundationNative.MFVideoFormat_H264, Width, Height, Fps, BitrateBps, setH264Profile: false);
                hr = MediaFoundationNative.Transform_SetOutputType(_transform, _outputStreamId, outputType, 0);
                if (hr < 0)
                {
                    throw new InvalidOperationException($"SetOutputType(H.264) 失败：0x{hr:X8}");
                }
            }
        }
        finally
        {
            MediaFoundationNative.SafeRelease(ref outputType);
        }

        var inputType = CreateVideoMediaType(MediaFoundationNative.MFVideoFormat_NV12, Width, Height, Fps, 0, setH264Profile: false);
        try
        {
            hr = MediaFoundationNative.Transform_SetInputType(_transform, _inputStreamId, inputType, 0);
            if (hr < 0)
            {
                throw new InvalidOperationException($"SetInputType(NV12) 失败：0x{hr:X8}");
            }
        }
        finally
        {
            MediaFoundationNative.SafeRelease(ref inputType);
        }

        RefreshOutputStreamInfo();

        var hrBegin = MediaFoundationNative.Transform_ProcessMessage(_transform, MediaFoundationNative.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
        var hrStart = MediaFoundationNative.Transform_ProcessMessage(_transform, MediaFoundationNative.MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
        if (hrStart < 0)
        {
            throw new InvalidOperationException($"START_OF_STREAM 失败：0x{hrStart:X8} (BEGIN=0x{hrBegin:X8})");
        }

        // 若为异步 MFT，验证 250ms 内是否正常发出 METransformNeedInput 令牌
        if (_isAsyncMft)
        {
            var probeOutputs = new List<EncodedVideoFrame>();
            var startTick = Environment.TickCount64;
            while (_pendingInputTokens <= 0 && Environment.TickCount64 - startTick < 250)
            {
                PumpAsyncEventsNoWait(0, probeOutputs);
                if (_pendingInputTokens > 0) break;
                Thread.Sleep(2);
            }

            if (_pendingInputTokens <= 0)
            {
                throw new InvalidOperationException("异步 MFT 在 START_OF_STREAM 后未发出 METransformNeedInput 令牌。");
            }
        }

        IsHardwareAccelerated = isHardwarePass || friendlyName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                               || friendlyName.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                                               || friendlyName.Contains("AMD", StringComparison.OrdinalIgnoreCase);
        EncoderName = $"{friendlyName} ({(IsHardwareAccelerated ? "硬件加速" : "软件编码")})";
        _forceKeyFrameNext = true;
        return true;
    }

    private void TryAttachD3D11DeviceManager()
    {
        uint* featureLevels = stackalloc uint[] { 0xb100, 0xb000, 0xa100 };
        var hr = HarmonyDisplay.Core.Capture.DxgiNative.D3D11CreateDevice(
            IntPtr.Zero,
            1 /* D3D_DRIVER_TYPE_HARDWARE */,
            IntPtr.Zero,
            0x800u | 0x20u /* VIDEO_SUPPORT | BGRA_SUPPORT */,
            featureLevels,
            3,
            HarmonyDisplay.Core.Capture.DxgiNative.D3D11_SDK_VERSION,
            out _d3dDevice,
            out _,
            out _d3dContext);

        if (hr < 0 || _d3dDevice == IntPtr.Zero)
        {
            return;
        }

        if (MediaFoundationNative.QueryInterface(_d3dDevice, MediaFoundationNative.IID_ID3D10Multithread, out var mt) == MediaFoundationNative.S_OK && mt != IntPtr.Zero)
        {
            MediaFoundationNative.Multithread_SetProtected(mt, 1);
            MediaFoundationNative.SafeRelease(ref mt);
        }

        hr = MediaFoundationNative.MFCreateDXGIDeviceManager(out var resetToken, out _dxgiManager);
        if (hr < 0 || _dxgiManager == IntPtr.Zero)
        {
            return;
        }

        if (MediaFoundationNative.DxgiManager_ResetDevice(_dxgiManager, _d3dDevice, resetToken) >= 0)
        {
            var setHr = MediaFoundationNative.Transform_ProcessMessage(
                _transform,
                MediaFoundationNative.MFT_MESSAGE_SET_D3D_MANAGER,
                (nuint)_dxgiManager);
            _log?.Invoke($"[Encoder] 已为硬件 MFT 绑定 D3D11 DXGIDeviceManager (hr=0x{setHr:X8})。");
        }
    }

    private void RefreshOutputStreamInfo()
    {
        if (MediaFoundationNative.Transform_GetOutputStreamInfo(_transform, _outputStreamId, out var info) == MediaFoundationNative.S_OK)
        {
            _mftProvidesSamples = (info.dwFlags & (MediaFoundationNative.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MediaFoundationNative.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
            _outputBufferSize = info.cbSize;
        }
    }

    private static IntPtr CreateVideoMediaType(Guid subtype, int width, int height, int fps, int bitrateBps, bool setH264Profile)
    {
        var hr = MediaFoundationNative.MFCreateMediaType(out var type);
        if (hr < 0 || type == IntPtr.Zero)
        {
            throw new InvalidOperationException($"MFCreateMediaType 失败：0x{hr:X8}");
        }

        MediaFoundationNative.Attributes_SetGUID(type, MediaFoundationNative.MF_MT_MAJOR_TYPE, MediaFoundationNative.MFMediaType_Video);
        MediaFoundationNative.Attributes_SetGUID(type, MediaFoundationNative.MF_MT_SUBTYPE, subtype);
        MediaFoundationNative.Attributes_SetUINT32(type, MediaFoundationNative.MF_MT_INTERLACE_MODE, MediaFoundationNative.MFVideoInterlace_Progressive);
        MediaFoundationNative.Attributes_SetUINT64(type, MediaFoundationNative.MF_MT_FRAME_SIZE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)width, (uint)height));
        MediaFoundationNative.Attributes_SetUINT64(type, MediaFoundationNative.MF_MT_FRAME_RATE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)fps, 1));
        MediaFoundationNative.Attributes_SetUINT64(type, MediaFoundationNative.MF_MT_PIXEL_ASPECT_RATIO, MediaFoundationNative.Pack2UInt32AsUInt64(1, 1));

        if (bitrateBps > 0)
        {
            MediaFoundationNative.Attributes_SetUINT32(type, MediaFoundationNative.MF_MT_AVG_BITRATE, (uint)bitrateBps);
        }

        if (setH264Profile)
        {
            MediaFoundationNative.Attributes_SetUINT32(type, MediaFoundationNative.MF_MT_MPEG2_PROFILE, MediaFoundationNative.eAVEncH264VProfile_Main);
        }

        return type;
    }

    private static IntPtr CreateNv12Sample(byte[] nv12Data, long sampleTimeHns, long sampleDurationHns)
    {
        var hr = MediaFoundationNative.MFCreateSample(out var sample);
        if (hr < 0)
        {
            throw new InvalidOperationException($"MFCreateSample 失败：0x{hr:X8}");
        }

        hr = MediaFoundationNative.MFCreateMemoryBuffer((uint)nv12Data.Length, out var buffer);
        if (hr < 0)
        {
            MediaFoundationNative.SafeRelease(ref sample);
            throw new InvalidOperationException($"MFCreateMemoryBuffer 失败：0x{hr:X8}");
        }

        try
        {
            hr = MediaFoundationNative.Buffer_Lock(buffer, out var dstPtr, out _, out _);
            if (hr < 0)
            {
                throw new InvalidOperationException($"IMFMediaBuffer.Lock 失败：0x{hr:X8}");
            }

            try
            {
                Marshal.Copy(nv12Data, 0, dstPtr, nv12Data.Length);
            }
            finally
            {
                MediaFoundationNative.Buffer_Unlock(buffer);
            }

            MediaFoundationNative.Buffer_SetCurrentLength(buffer, (uint)nv12Data.Length);
            MediaFoundationNative.Sample_AddBuffer(sample, buffer);
            MediaFoundationNative.Sample_SetSampleTime(sample, sampleTimeHns);
            MediaFoundationNative.Sample_SetSampleDuration(sample, sampleDurationHns);
            return sample;
        }
        finally
        {
            MediaFoundationNative.SafeRelease(ref buffer);
        }
    }

    private void EnsureMfStarted()
    {
        if (_mfStarted) return;
        lock (_mfLock)
        {
            if (_mfRefCount == 0)
            {
                var hr = MediaFoundationNative.MFStartup(MediaFoundationNative.MF_VERSION, MediaFoundationNative.MFSTARTUP_FULL);
                if (hr < 0)
                {
                    throw new InvalidOperationException($"MFStartup 失败：0x{hr:X8}");
                }
            }
            _mfRefCount++;
            _mfStarted = true;
        }
    }

    private void CleanupEncoderOnly()
    {
        if (_transform != IntPtr.Zero)
        {
            try
            {
                MediaFoundationNative.Transform_ProcessMessage(_transform, MediaFoundationNative.MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
                MediaFoundationNative.Transform_ProcessMessage(_transform, MediaFoundationNative.MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
            }
            catch
            {
                // 忽略
            }
        }

        MediaFoundationNative.SafeRelease(ref _codecApi);
        MediaFoundationNative.SafeRelease(ref _eventGenerator);
        MediaFoundationNative.SafeRelease(ref _transform);
        MediaFoundationNative.SafeRelease(ref _dxgiManager);
        MediaFoundationNative.SafeRelease(ref _d3dContext);
        MediaFoundationNative.SafeRelease(ref _d3dDevice);

        if (_activate != IntPtr.Zero)
        {
            try
            {
                MediaFoundationNative.Activate_ShutdownObject(_activate);
            }
            catch
            {
                // 忽略
            }
            MediaFoundationNative.SafeRelease(ref _activate);
        }

        _pendingInputTokens = 0;
    }

    public void Dispose()
    {
        lock (_encodeLock)
        {
            CleanupEncoderOnly();

            if (_mfStarted)
            {
                lock (_mfLock)
                {
                    _mfRefCount--;
                    if (_mfRefCount <= 0)
                    {
                        _mfRefCount = 0;
                        MediaFoundationNative.MFShutdown();
                    }
                }
                _mfStarted = false;
            }
        }
    }
}
