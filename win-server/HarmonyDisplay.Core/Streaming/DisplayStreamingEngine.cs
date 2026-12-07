using System.Diagnostics;
using System.Runtime.InteropServices;
using HarmonyDisplay.Core.Capture;
using HarmonyDisplay.Core.Encoding;
using HarmonyDisplay.Core.Transport;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.Core.Streaming;

/// <summary>
/// 推流运行配置参数。
/// </summary>
public sealed class StreamingOptions
{
    public string TargetDisplayDevice { get; set; } = string.Empty;
    public int TcpPort { get; set; } = ProtocolConstants.DefaultTcpPort;
    public int DiscoveryPort { get; set; } = ProtocolConstants.DefaultDiscoveryPort;
    public int TargetFps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 25;
    public bool PreferHardwareEncoder { get; set; } = true;
    public bool EnableDiscoveryBroadcast { get; set; } = true;
    public bool EnableHdcAutoTunnel { get; set; } = true;
    public string? CustomHdcPath { get; set; }
}

/// <summary>
/// 实时推流运行统计指标。
/// </summary>
public sealed record StreamingStats(
    bool IsRunning,
    string DisplayName,
    int Width,
    int Height,
    string EncoderName,
    double ActualFps,
    double ActualBitrateMbps,
    double AvgEncodeMs,
    int ConnectedClients);

/// <summary>
/// HarmonyDisplay 核心推流引擎：串联 DXGI 采集、硬件 H.264 编码、TCP 推流服务、UDP 自动发现与 hdc USB 隧道。
/// </summary>
public sealed class DisplayStreamingEngine : IDisposable
{
    private readonly Action<string>? _log;
    private readonly object _stateLock = new();

    private IScreenCapturer? _capturer;
    private MfH264Encoder? _encoder;
    private StreamServer? _server;
    private DiscoveryBroadcaster? _discovery;
    private readonly HdcTunnelManager _hdcManager;

    private CancellationTokenSource? _cts;
    private Thread? _captureThread;
    private StreamingOptions _options = new();

    private volatile bool _isRunning;
    private volatile bool _forceRefreshFrame;
    private byte[]? _lastBroadcastSpsPps;

    public bool IsRunning => _isRunning;
    public HdcTunnelManager HdcManager => _hdcManager;
    public StreamingStats LatestStats { get; private set; } = new(false, "-", 0, 0, "未启动", 0, 0, 0, 0);

    public event Action<StreamingStats>? StatsUpdated;
    public event Action<IReadOnlyList<ConnectedClientInfo>>? ClientsChanged;
    public event Action<string>? LogMessage;

    public DisplayStreamingEngine(Action<string>? log = null)
    {
        _log = log;
        _hdcManager = new HdcTunnelManager(EmitLog);
    }

    public void Start(StreamingOptions options)
    {
        lock (_stateLock)
        {
            if (_isRunning)
            {
                StopInternal();
            }

            _options = options;
            _cts = new CancellationTokenSource();
            _lastBroadcastSpsPps = null;

            _capturer = CreateCapturerWithFallback(options.TargetDisplayDevice);

            _encoder = new MfH264Encoder(EmitLog);
            _encoder.Initialize(
                _capturer.Width,
                _capturer.Height,
                options.TargetFps,
                options.BitrateMbps * 1_000_000,
                options.PreferHardwareEncoder);

            _server = new StreamServer(
                options.TcpPort,
                BuildWelcomeMessage,
                () => _encoder?.CachedSpsPps,
                RequestKeyFrame,
                EmitLog);
            _server.ClientsChanged += clients => ClientsChanged?.Invoke(clients);
            _server.Start();

            if (options.EnableDiscoveryBroadcast)
            {
                _discovery = new DiscoveryBroadcaster(BuildDiscoveryBeacon, options.DiscoveryPort, EmitLog);
                _discovery.Start();
            }

            _hdcManager.SetCustomHdcPath(options.CustomHdcPath);
            if (options.EnableHdcAutoTunnel)
            {
                _hdcManager.Start(options.TcpPort);
            }

            _isRunning = true;
            _captureThread = new Thread(() => CaptureAndEncodeLoop(_cts.Token))
            {
                IsBackground = true,
                Name = "HarmonyDisplay-CaptureEncode",
                Priority = ThreadPriority.AboveNormal
            };
            _captureThread.Start();

            LatestStats = new StreamingStats(
                true,
                _capturer.DeviceName,
                _encoder.Width,
                _encoder.Height,
                _encoder.EncoderName,
                0,
                0,
                0,
                0);
            StatsUpdated?.Invoke(LatestStats);
            EmitLog($"[Engine] 副屏服务已启动：{_capturer.DeviceName} ({_encoder.Width}×{_encoder.Height} @ {options.TargetFps}fps, {options.BitrateMbps}Mbps)。");
        }
    }

    public void Stop()
    {
        lock (_stateLock)
        {
            StopInternal();
        }
    }

    public void RequestKeyFrame()
    {
        _encoder?.RequestKeyFrame();
        _forceRefreshFrame = true;
    }

    private void StopInternal()
    {
        _isRunning = false;

        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 忽略
        }

        if (_captureThread != null && _captureThread.IsAlive)
        {
            _captureThread.Join(TimeSpan.FromSeconds(2));
        }
        _captureThread = null;

        _hdcManager.Stop();
        _discovery?.Dispose();
        _discovery = null;

        _server?.Dispose();
        _server = null;

        _encoder?.Dispose();
        _encoder = null;

        _capturer?.Dispose();
        _capturer = null;

        _cts?.Dispose();
        _cts = null;

        LatestStats = new StreamingStats(false, "-", 0, 0, "已停止", 0, 0, 0, 0);
        StatsUpdated?.Invoke(LatestStats);
        ClientsChanged?.Invoke(Array.Empty<ConnectedClientInfo>());
    }

    private void CaptureAndEncodeLoop(CancellationToken ct)
    {
        timeBeginPeriod(1);
        try
        {
            RunCaptureAndEncodeLoopCore(ct);
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private void RunCaptureAndEncodeLoopCore(CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var statsWatch = Stopwatch.StartNew();
        var frameCountWindow = 0;
        long encodedBytesWindow = 0;
        double encodeTimeMsAccum = 0;
        int encodeCountWindow = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var capturer = _capturer;
                var encoder = _encoder;
                var server = _server;
                if (capturer == null || encoder == null || server == null)
                {
                    break;
                }

                var frameIntervalMs = Math.Max(1, 1000 / Math.Max(15, _options.TargetFps));
                var frameStartMs = clock.Elapsed.TotalMilliseconds;

                // 无客户端接入时降低采集频率以节约能耗，但仍预抓 1 帧保证客户端连入即出图
                var hasClients = server.ClientCount > 0;
                var timeoutMs = hasClients ? frameIntervalMs : 100;

                var status = capturer.TryCaptureFrame(timeoutMs, out var bgraFrame);
                if (status == CaptureFrameStatus.AccessLost)
                {
                    EmitLog("[Capture] 检测到分辨率变更或桌面切换（DXGI_ERROR_ACCESS_LOST），正在自动重建采集与编码管线...");
                    Thread.Sleep(250);
                    RebuildPipeline(ct);
                    continue;
                }

                var hasValidFrame = status == CaptureFrameStatus.Acquired;

                // 若桌面暂时静止，但有客户端刚接入请求关键帧，则复用最近一帧立即编码推流
                if (!hasValidFrame && hasClients && _forceRefreshFrame && capturer.TryGetLastFrame(out var lastFrame))
                {
                    bgraFrame = lastFrame;
                    hasValidFrame = true;
                }

                if (hasValidFrame && hasClients)
                {
                    _forceRefreshFrame = false;
                    var tsUs = clock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;
                    var encStart = Stopwatch.GetTimestamp();
                    var encodedFrames = encoder.EncodeBgraFrame(bgraFrame, capturer.Width, capturer.Height, tsUs);
                    var encElapsedMs = (Stopwatch.GetTimestamp() - encStart) * 1000.0 / Stopwatch.Frequency;

                    encodeTimeMsAccum += encElapsedMs;
                    encodeCountWindow++;

                    // 若首次提取出 SPS/PPS 或参数集变化，广播 VideoConfig
                    var currentSpsPps = encoder.CachedSpsPps;
                    if (currentSpsPps is { Length: > 0 } && !ByteArrayEquals(_lastBroadcastSpsPps, currentSpsPps))
                    {
                        _lastBroadcastSpsPps = currentSpsPps;
                        server.BroadcastCodecConfig(currentSpsPps);
                    }

                    foreach (var encoded in encodedFrames)
                    {
                        var flags = PacketFlags.None;
                        if (encoded.IsKeyFrame) flags |= PacketFlags.IsKeyFrame;
                        if (encoded.HasSpsPps) flags |= PacketFlags.ContainsCodecConfig;

                        server.BroadcastVideoFrame(encoded.TimestampUs, encoded.Data, flags);
                        frameCountWindow++;
                        encodedBytesWindow += encoded.Data.Length;
                    }
                }

                // 每 1 秒推送一次实时统计
                if (statsWatch.ElapsedMilliseconds >= 1000)
                {
                    var sec = statsWatch.Elapsed.TotalSeconds;
                    var fps = frameCountWindow / sec;
                    var mbps = (encodedBytesWindow * 8.0) / (sec * 1_000_000.0);
                    var avgEncMs = encodeCountWindow > 0 ? encodeTimeMsAccum / encodeCountWindow : 0;

                    LatestStats = new StreamingStats(
                        true,
                        capturer.DeviceName,
                        encoder.Width,
                        encoder.Height,
                        encoder.EncoderName,
                        fps,
                        mbps,
                        avgEncMs,
                        server.ClientCount);
                    StatsUpdated?.Invoke(LatestStats);

                    frameCountWindow = 0;
                    encodedBytesWindow = 0;
                    encodeTimeMsAccum = 0;
                    encodeCountWindow = 0;
                    statsWatch.Restart();
                }

                // 帧率节拍控制（避免超过目标帧率浪费 GPU/CPU）
                var elapsedThisFrame = clock.Elapsed.TotalMilliseconds - frameStartMs;
                var sleepMs = (int)(frameIntervalMs - elapsedThisFrame);
                if (sleepMs > 1)
                {
                    Thread.Sleep(sleepMs);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                EmitLog($"[Engine] 采集编码循环异常：{ex.Message}，1 秒后自动尝试恢复...");
                Thread.Sleep(1000);
                try
                {
                    RebuildPipeline(ct);
                }
                catch (Exception rebuildEx)
                {
                    EmitLog($"[Engine] 自动恢复失败：{rebuildEx.Message}");
                }
            }
        }
    }

    private IScreenCapturer CreateCapturerWithFallback(string targetDeviceName)
    {
        var dxgi = new DxgiScreenCapturer();
        try
        {
            dxgi.Initialize(targetDeviceName);
            EmitLog($"[Capture] 已启用采集引擎：{dxgi.BackendName}（{dxgi.DeviceName}, {dxgi.Width}×{dxgi.Height}）。");
            return dxgi;
        }
        catch (Exception ex)
        {
            dxgi.Dispose();
            EmitLog($"[Capture] DXGI Desktop Duplication 不可用（{ex.Message}），已自动切换为 GDI BitBlt 高兼容采集引擎。");
            var gdi = new GdiScreenCapturer();
            gdi.Initialize(targetDeviceName);
            EmitLog($"[Capture] 已启用采集引擎：{gdi.BackendName}（{gdi.DeviceName}, {gdi.Width}×{gdi.Height}）。");
            return gdi;
        }
    }

    private void RebuildPipeline(CancellationToken ct)
    {
        if (ct.IsCancellationRequested || _encoder == null)
        {
            return;
        }

        _capturer?.Dispose();
        _capturer = CreateCapturerWithFallback(_options.TargetDisplayDevice);
        _encoder.Initialize(
            _capturer.Width,
            _capturer.Height,
            _options.TargetFps,
            _options.BitrateMbps * 1_000_000,
            _options.PreferHardwareEncoder);
        _lastBroadcastSpsPps = null;
        _forceRefreshFrame = true;

        _server?.BroadcastStreamConfigChanged(new StreamConfigChangedMessage
        {
            Codec = "h264",
            Width = _encoder.Width,
            Height = _encoder.Height,
            Fps = _encoder.Fps,
            BitrateBps = _encoder.BitrateBps,
            DisplayName = _capturer.DeviceName,
            EncoderName = _encoder.EncoderName
        });

        EmitLog($"[Engine] 采集编码管线已重建：{_capturer.DeviceName} ({_encoder.Width}×{_encoder.Height})。");
    }

    private ServerWelcomeMessage BuildWelcomeMessage()
    {
        return new ServerWelcomeMessage
        {
            ServerName = Environment.MachineName,
            ServerVersion = "1.0.0",
            Codec = "h264",
            Width = _encoder?.Width ?? 1920,
            Height = _encoder?.Height ?? 1200,
            Fps = _options.TargetFps,
            BitrateBps = _options.BitrateMbps * 1_000_000,
            DisplayName = _capturer?.DeviceName ?? _options.TargetDisplayDevice,
            EncoderName = _encoder?.EncoderName ?? "Unknown"
        };
    }

    private DiscoveryBeaconMessage BuildDiscoveryBeacon()
    {
        return new DiscoveryBeaconMessage
        {
            HostName = Environment.MachineName,
            TcpPort = _options.TcpPort,
            Width = _encoder?.Width ?? 0,
            Height = _encoder?.Height ?? 0,
            Fps = _options.TargetFps,
            DisplayName = _capturer?.DeviceName ?? _options.TargetDisplayDevice
        };
    }

    private static bool ByteArrayEquals(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        return a.AsSpan().SequenceEqual(b);
    }

    private void EmitLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _log?.Invoke(line);
        LogMessage?.Invoke(line);
    }

    public void Dispose()
    {
        Stop();
        _hdcManager.Dispose();
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);
}
