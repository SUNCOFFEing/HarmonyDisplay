using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using HarmonyDisplay.Core.Display;
using HarmonyDisplay.Core.Streaming;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.MockClient;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var selfTest = args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase));
        var encoderBench = args.Any(a => string.Equals(a, "--encoder-bench", StringComparison.OrdinalIgnoreCase));
        var loopbackTest = args.Any(a => string.Equals(a, "--loopback-test", StringComparison.OrdinalIgnoreCase));
        if (encoderBench)
        {
            return RunEncoderBenchmark();
        }
        if (loopbackTest)
        {
            return await RunLoopbackProtocolTestAsync();
        }
        var host = "127.0.0.1";
        var port = ProtocolConstants.DefaultTcpPort;
        var durationSeconds = 4;
        string? dumpPath = null;

        var positional = args.Where(a => !a.StartsWith("--")).ToArray();
        if (positional.Length >= 1) host = positional[0];
        if (positional.Length >= 2 && int.TryParse(positional[1], out var p)) port = p;
        if (positional.Length >= 3 && int.TryParse(positional[2], out var d)) durationSeconds = d;
        if (positional.Length >= 4) dumpPath = positional[3];

        DisplayStreamingEngine? localEngine = null;
        if (selfTest)
        {
            port = 19858; // 自测使用独立端口，避免与已开启的桌面端冲突
            var displays = DisplayManager.EnumerateDisplays();
            Console.WriteLine($"[SelfTest] 检测到 {displays.Count} 块活动显示器：");
            foreach (var disp in displays)
            {
                Console.WriteLine($"  - {disp.FriendlyLabel}");
            }

            if (displays.Count == 0)
            {
                Console.Error.WriteLine("[SelfTest] 未检测到任何显示器。");
                return 1;
            }

            localEngine = new DisplayStreamingEngine(msg => Console.WriteLine(msg));
            localEngine.Start(new StreamingOptions
            {
                TargetDisplayDevice = displays[0].DeviceName,
                TcpPort = port,
                DiscoveryPort = 19859,
                TargetFps = 60,
                BitrateMbps = 20,
                PreferHardwareEncoder = true,
                EnableDiscoveryBroadcast = true,
                EnableHdcAutoTunnel = false
            });

            await Task.Delay(300);
        }

        try
        {
            return await RunMockTabletClientAsync(host, port, durationSeconds, dumpPath);
        }
        finally
        {
            localEngine?.Dispose();
        }
    }

    private static async Task<int> RunMockTabletClientAsync(string host, int port, int durationSeconds, string? dumpPath)
    {
        Console.WriteLine($"[MockTablet] 正在连接 {host}:{port}（测试时长 {durationSeconds} 秒）...");

        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(host, port);
        using var stream = tcp.GetStream();

        uint seq = 0;

        // 1. 发送 ClientHello
        var hello = new ClientHelloMessage
        {
            ClientName = "Mock HarmonyOS MatePad",
            ClientVersion = "1.0.0",
            PreferredWidth = 1920,
            PreferredHeight = 1200,
            PreferredFps = 60,
            SupportedCodecs = ["h264"]
        };
        await ProtocolStream.WritePacketAsync(stream, PacketType.ClientHello, ProtocolJson.SerializeToUtf8Bytes(hello), ++seq);

        // 2. 等待 ServerWelcome
        var welcomePkt = await ProtocolStream.ReadPacketAsync(stream);
        if (welcomePkt is null || welcomePkt.Value.Header.Type != PacketType.ServerWelcome)
        {
            Console.Error.WriteLine("[MockTablet] 未收到有效的 ServerWelcome 响应。");
            return 2;
        }

        var welcome = ProtocolJson.Deserialize<ServerWelcomeMessage>(welcomePkt.Value.Payload)!;
        Console.WriteLine($"[MockTablet] 握手成功！服务端={welcome.ServerName}, 显示器={welcome.DisplayName}, 分辨率={welcome.Width}×{welcome.Height}@{welcome.Fps}fps, 编码器={welcome.EncoderName}");

        // 发送一次 Ping 测量本地/USB 往返延迟
        var pingStartUs = Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
        await ProtocolStream.WriteTimestampPacketAsync(stream, PacketType.Ping, pingStartUs, ++seq);

        // 主动请求一次关键帧验证 RequestKeyFrame 机制
        await ProtocolStream.WritePacketAsync(stream, PacketType.RequestKeyFrame, ReadOnlyMemory<byte>.Empty, ++seq);

        using var dumpStream = string.IsNullOrWhiteSpace(dumpPath) ? null : File.Create(dumpPath);

        var sw = Stopwatch.StartNew();
        var videoFrames = 0;
        var keyFrames = 0;
        var configPackets = 0;
        long totalVideoBytes = 0;
        double? rttMs = null;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds));
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var pkt = await ProtocolStream.ReadPacketAsync(stream, cts.Token);
                if (pkt is null)
                {
                    break;
                }

                switch (pkt.Value.Header.Type)
                {
                    case PacketType.VideoConfig:
                        configPackets++;
                        Console.WriteLine($"[MockTablet] 收到 VideoConfig (SPS/PPS)：{pkt.Value.Payload.Length} 字节。");
                        if (dumpStream != null)
                        {
                            await dumpStream.WriteAsync(pkt.Value.Payload, cts.Token);
                        }
                        break;

                    case PacketType.VideoFrame when pkt.Value.Payload.Length > sizeof(long):
                        videoFrames++;
                        var payload = pkt.Value.Payload;
                        var frameSpan = payload.AsSpan(sizeof(long));
                        totalVideoBytes += frameSpan.Length;

                        H264NalHelper.InspectFrame(frameSpan, out var nalIdr, out var hasSpsPps, out _);
                        if (pkt.Value.Header.Flags.HasFlag(PacketFlags.IsKeyFrame) || nalIdr)
                        {
                            keyFrames++;
                        }

                        if (videoFrames == 1)
                        {
                            Console.WriteLine($"[MockTablet] 收到首帧！大小={frameSpan.Length} 字节, IDR={nalIdr}, 含SPS/PPS={hasSpsPps}, 首帧耗时={sw.ElapsedMilliseconds} ms。");
                        }

                        if (dumpStream != null)
                        {
                            await dumpStream.WriteAsync(payload.AsMemory(sizeof(long)), cts.Token);
                        }
                        break;

                    case PacketType.Pong when pkt.Value.Payload.Length >= sizeof(long):
                        var sentUs = BinaryPrimitives.ReadInt64LittleEndian(pkt.Value.Payload);
                        var nowUs = Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
                        rttMs = (nowUs - sentUs) / 1000.0;
                        break;

                    case PacketType.Ping when pkt.Value.Payload.Length >= sizeof(long):
                        var srvTs = BinaryPrimitives.ReadInt64LittleEndian(pkt.Value.Payload);
                        await ProtocolStream.WriteTimestampPacketAsync(stream, PacketType.Pong, srvTs, ++seq, cts.Token);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 到达测试时长，正常结束
        }

        try
        {
            await ProtocolStream.WritePacketAsync(stream, PacketType.Disconnect, ReadOnlyMemory<byte>.Empty, ++seq);
        }
        catch
        {
            // 忽略
        }

        var sec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        var mbps = totalVideoBytes * 8.0 / (sec * 1_000_000.0);
        Console.WriteLine("================ 测试汇总 ================");
        Console.WriteLine($"接收视频帧数 : {videoFrames} 帧（其中 IDR 关键帧 {keyFrames} 帧，VideoConfig 包 {configPackets} 个）");
        Console.WriteLine($"总视频数据量 : {totalVideoBytes / 1024.0:F1} KB（平均码率 {mbps:F2} Mbps）");
        Console.WriteLine($"协议 RTT 延迟: {(rttMs.HasValue ? $"{rttMs.Value:F2} ms" : "未测得")}");
        if (!string.IsNullOrWhiteSpace(dumpPath))
        {
            Console.WriteLine($"H.264 裸流已保存至：{Path.GetFullPath(dumpPath)}");
        }
        Console.WriteLine("==========================================");

        return videoFrames > 0 && keyFrames > 0 ? 0 : 3;
    }

    private static int RunEncoderBenchmark()
    {
        Console.WriteLine("[Bench] 测试 GDI 采集器...");
        using (var gdi = new HarmonyDisplay.Core.Capture.GdiScreenCapturer())
        {
            gdi.Initialize("");
            var st = gdi.TryCaptureFrame(16, out var span);
            Console.WriteLine($"[Bench] GDI TryCaptureFrame status={st}, len={span.Length}");
        }

        const int w = 1920, h = 1200;
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var idx = (y * w + x) * 4;
                bgra[idx] = (byte)(x & 0xFF);
                bgra[idx + 1] = (byte)(y & 0xFF);
                bgra[idx + 2] = (byte)((x + y) & 0xFF);
                bgra[idx + 3] = 255;
            }
        }

        using var encoder = new HarmonyDisplay.Core.Encoding.MfH264Encoder(msg => Console.WriteLine(msg));
        encoder.Initialize(w, h, 60, 20_000_000, preferHardware: true);

        var sw = Stopwatch.StartNew();
        var produced = 0;
        var keyframes = 0;
        long totalBytes = 0;

        for (var i = 0; i < 30; i++)
        {
            bgra[i * 4] = (byte)(i * 8);
            var frames = encoder.EncodeBgraFrame(bgra, w, h, i * 16667L);
            foreach (var f in frames)
            {
                produced++;
                totalBytes += f.Data.Length;
                if (f.IsKeyFrame) keyframes++;
                if (produced <= 3)
                {
                    Console.WriteLine($"[Bench] 输出帧 #{produced}: len={f.Data.Length}, IDR={f.IsKeyFrame}, HasSpsPps={f.HasSpsPps}, ts={f.TimestampUs}");
                }
            }
        }

        sw.Stop();
        Console.WriteLine($"[Bench] 完成：输入 30 帧，输出 {produced} 帧（IDR={keyframes}），总字节={totalBytes}，总耗时={sw.ElapsedMilliseconds}ms（平均 {sw.Elapsed.TotalMilliseconds / 30:F2} ms/帧），SpsPps={(encoder.CachedSpsPps?.Length ?? 0)} 字节。");
        return produced > 0 ? 0 : 1;
    }

    private static async Task<int> RunLoopbackProtocolTestAsync()
    {
        const int w = 1920, h = 1200, testPort = 19860;
        var bgra = new byte[w * h * 4];
        using var encoder = new HarmonyDisplay.Core.Encoding.MfH264Encoder(Console.WriteLine);
        encoder.Initialize(w, h, 60, 20_000_000, preferHardware: true);

        using var server = new HarmonyDisplay.Core.Transport.StreamServer(
            testPort,
            () => new ServerWelcomeMessage
            {
                Width = w,
                Height = h,
                Fps = 60,
                BitrateBps = 20_000_000,
                DisplayName = @"\\.\DISPLAY_VIRTUAL_TEST",
                EncoderName = encoder.EncoderName
            },
            () => encoder.CachedSpsPps,
            () => encoder.RequestKeyFrame(),
            Console.WriteLine);

        server.Start();
        using var pumpCts = new CancellationTokenSource();
        var pumpTask = Task.Run(async () =>
        {
            var idx = 0;
            byte[]? lastCfg = null;
            while (!pumpCts.IsCancellationRequested)
            {
                if (server.ClientCount > 0)
                {
                    bgra[(idx * 17) % bgra.Length] = (byte)(idx & 0xFF);
                    var frames = encoder.EncodeBgraFrame(bgra, w, h, idx * 16667L);
                    if (encoder.CachedSpsPps is { Length: > 0 } cfg && !ReferenceEquals(lastCfg, cfg))
                    {
                        lastCfg = cfg;
                        server.BroadcastCodecConfig(cfg);
                    }
                    foreach (var f in frames)
                    {
                        var flags = PacketFlags.None;
                        if (f.IsKeyFrame) flags |= PacketFlags.IsKeyFrame;
                        if (f.HasSpsPps) flags |= PacketFlags.ContainsCodecConfig;
                        server.BroadcastVideoFrame(f.TimestampUs, f.Data, flags);
                    }
                    idx++;
                }
                await Task.Delay(16, pumpCts.Token);
            }
        });

        try
        {
            var rc = await RunMockTabletClientAsync("127.0.0.1", testPort, 2, null);
            return rc;
        }
        finally
        {
            pumpCts.Cancel();
            try { await pumpTask; } catch { }
            server.Stop();
        }
    }
}
