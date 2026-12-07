using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.Core.Transport;

/// <summary>
/// 已连接的鸿蒙平板会话摘要。
/// </summary>
public sealed record ConnectedClientInfo(
    string ClientId,
    string ClientName,
    string RemoteEndPoint,
    DateTime ConnectedAt,
    bool IsLoopbackUsb);

/// <summary>
/// TCP 推流与控制服务端，统一承载 USB hdc 隧道与局域网/USB共享网络客户端连接。
/// </summary>
public sealed class StreamServer : IDisposable
{
    private readonly int _port;
    private readonly Func<ServerWelcomeMessage> _welcomeFactory;
    private readonly Func<byte[]?> _codecConfigProvider;
    private readonly Action _requestKeyFrame;
    private readonly Action<string>? _log;

    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private long _totalBytesSent;

    public int Port => _port;
    public int ClientCount => _sessions.Count;
    public long TotalBytesSent => Interlocked.Read(ref _totalBytesSent);

    public event Action<IReadOnlyList<ConnectedClientInfo>>? ClientsChanged;

    public StreamServer(
        int port,
        Func<ServerWelcomeMessage> welcomeFactory,
        Func<byte[]?> codecConfigProvider,
        Action requestKeyFrame,
        Action<string>? log = null)
    {
        _port = port;
        _welcomeFactory = welcomeFactory;
        _codecConfigProvider = codecConfigProvider;
        _requestKeyFrame = requestKeyFrame;
        _log = log;
    }

    public void Start()
    {
        if (_listener != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start();

        _log?.Invoke($"[Server] TCP 推流服务已启动，监听 0.0.0.0:{_port}（支持 USB hdc 隧道与局域网直连）。");
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_listener == null)
        {
            return;
        }

        try
        {
            _cts?.Cancel();
            _listener.Stop();
        }
        catch
        {
            // 忽略停止期间异常
        }

        foreach (var kv in _sessions)
        {
            kv.Value.Dispose();
        }
        _sessions.Clear();
        NotifyClientsChanged();

        try
        {
            _acceptTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 忽略
        }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
        _acceptTask = null;
        _log?.Invoke("[Server] TCP 推流服务已停止。");
    }

    public IReadOnlyList<ConnectedClientInfo> GetConnectedClients()
    {
        return _sessions.Values.Select(s => s.Info).ToList();
    }

    /// <summary>
    /// 向所有已握手客户端广播编码后的 H.264 视频帧。
    /// 若某客户端网络拥堵，自动丢弃其队列中的旧非关键帧以保证极低延迟，不阻塞主编码循环。
    /// </summary>
    public void BroadcastVideoFrame(long timestampUs, byte[] encodedData, PacketFlags flags)
    {
        if (_sessions.IsEmpty)
        {
            return;
        }

        var item = new OutboundMessage(PacketType.VideoFrame, timestampUs, encodedData, flags);
        foreach (var session in _sessions.Values)
        {
            session.EnqueueVideoFrame(item);
        }
    }

    /// <summary>
    /// 向所有客户端广播最新的 SPS/PPS 参数集。
    /// </summary>
    public void BroadcastCodecConfig(byte[] spsPps)
    {
        if (_sessions.IsEmpty || spsPps.Length == 0)
        {
            return;
        }

        var item = new OutboundMessage(PacketType.VideoConfig, 0, spsPps, PacketFlags.ContainsCodecConfig);
        foreach (var session in _sessions.Values)
        {
            session.EnqueueControl(item);
        }
    }

    /// <summary>
    /// 通知所有客户端分辨率、刷新率或显示器已变更。
    /// </summary>
    public void BroadcastStreamConfigChanged(StreamConfigChangedMessage msg)
    {
        if (_sessions.IsEmpty)
        {
            return;
        }

        var bytes = ProtocolJson.SerializeToUtf8Bytes(msg);
        var item = new OutboundMessage(PacketType.StreamConfigChanged, 0, bytes, PacketFlags.None);
        foreach (var session in _sessions.Values)
        {
            session.EnqueueControl(item);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            TcpClient tcpClient;
            try
            {
                tcpClient = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"[Server] 接收连接异常：{ex.Message}");
                continue;
            }

            ConfigureSocket(tcpClient);
            _ = Task.Run(() => HandleClientAsync(tcpClient, ct), ct);
        }
    }

    private static void ConfigureSocket(TcpClient client)
    {
        client.NoDelay = true;
        client.SendBufferSize = 512 * 1024;
        client.ReceiveBufferSize = 64 * 1024;
    }

    private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken serverCt)
    {
        var remoteEp = tcpClient.Client.RemoteEndPoint?.ToString() ?? "unknown";
        var isLoopback = tcpClient.Client.RemoteEndPoint is IPEndPoint ipEp && IPAddress.IsLoopback(ipEp.Address);
        var clientId = Guid.NewGuid().ToString("N")[..8];

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var ct = linkedCts.Token;

        ClientSession? session = null;

        try
        {
            var stream = tcpClient.GetStream();

            // 1. 等待客户端发送 ClientHello（5 秒超时）
            using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            helloTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            var helloPacket = await ProtocolStream.ReadPacketAsync(stream, helloTimeout.Token).ConfigureAwait(false);
            if (helloPacket is null || helloPacket.Value.Header.Type != PacketType.ClientHello)
            {
                _log?.Invoke($"[Server] 来自 {remoteEp} 的连接握手无效，已断开。");
                return;
            }

            var hello = ProtocolJson.Deserialize<ClientHelloMessage>(helloPacket.Value.Payload) ?? new ClientHelloMessage();
            var info = new ConnectedClientInfo(clientId, hello.ClientName, remoteEp, DateTime.Now, isLoopback);

            session = new ClientSession(info, tcpClient, stream, bytes => Interlocked.Add(ref _totalBytesSent, bytes), _log);

            // 2. 回复 ServerWelcome
            var welcome = _welcomeFactory();
            await session.SendImmediateAsync(PacketType.ServerWelcome, ProtocolJson.SerializeToUtf8Bytes(welcome), PacketFlags.None, ct)
                .ConfigureAwait(false);

            // 3. 若已有 SPS/PPS，先发送 VideoConfig
            var spsPps = _codecConfigProvider();
            if (spsPps is { Length: > 0 })
            {
                await session.SendImmediateAsync(PacketType.VideoConfig, spsPps, PacketFlags.ContainsCodecConfig, ct)
                    .ConfigureAwait(false);
            }

            // 4. 注册会话并启动异步发送循环
            _sessions[clientId] = session;
            NotifyClientsChanged();
            _log?.Invoke($"[Server] 客户端已接入：{hello.ClientName} ({remoteEp})，通道={(isLoopback ? "USB hdc 隧道" : "局域网/USB共享网络")}。");

            // 立即请求编码器输出 IDR 关键帧，让平板秒开画面
            _requestKeyFrame();

            var sendLoopTask = session.RunSendLoopAsync(ct);

            // 5. 持续读取客户端控制消息（Ping / RequestKeyFrame / Disconnect）
            while (!ct.IsCancellationRequested)
            {
                var packet = await ProtocolStream.ReadPacketAsync(stream, ct).ConfigureAwait(false);
                if (packet is null)
                {
                    break;
                }

                switch (packet.Value.Header.Type)
                {
                    case PacketType.Ping when packet.Value.Payload.Length >= sizeof(long):
                        var ts = BinaryPrimitives.ReadInt64LittleEndian(packet.Value.Payload);
                        session.EnqueueControl(new OutboundMessage(PacketType.Pong, ts, Array.Empty<byte>(), PacketFlags.None));
                        break;

                    case PacketType.RequestKeyFrame:
                        _log?.Invoke($"[Server] 收到 {hello.ClientName} 关键帧请求，正在强制生成 IDR 帧。");
                        _requestKeyFrame();
                        break;

                    case PacketType.Disconnect:
                        _log?.Invoke($"[Server] 客户端 {hello.ClientName} 主动断开连接。");
                        linkedCts.Cancel();
                        break;
                }
            }

            linkedCts.Cancel();
            try
            {
                await sendLoopTask.ConfigureAwait(false);
            }
            catch
            {
                // 忽略发送循环取消
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[Server] 客户端会话 ({remoteEp}) 异常断开：{ex.Message}");
        }
        finally
        {
            if (session != null)
            {
                _sessions.TryRemove(clientId, out _);
                session.Dispose();
                NotifyClientsChanged();
                _log?.Invoke($"[Server] 客户端已离开：{session.Info.ClientName} ({remoteEp})。");
            }
            else
            {
                tcpClient.Dispose();
            }
        }
    }

    private void NotifyClientsChanged()
    {
        ClientsChanged?.Invoke(GetConnectedClients());
    }

    public void Dispose() => Stop();

    private readonly record struct OutboundMessage(
        PacketType Type,
        long TimestampUs,
        byte[] Data,
        PacketFlags Flags);

    private sealed class ClientSession : IDisposable
    {
        private readonly TcpClient _tcpClient;
        private readonly NetworkStream _stream;
        private readonly Action<int> _onBytesSent;
        private readonly Action<string>? _log;
        private readonly Channel<OutboundMessage> _controlChannel;
        private readonly Channel<OutboundMessage> _videoChannel;
        private uint _sequence;
        private bool _waitingForKeyFrame = true;
        private int _disposed;

        public ConnectedClientInfo Info { get; }

        public ClientSession(
            ConnectedClientInfo info,
            TcpClient tcpClient,
            NetworkStream stream,
            Action<int> onBytesSent,
            Action<string>? log)
        {
            Info = info;
            _tcpClient = tcpClient;
            _stream = stream;
            _onBytesSent = onBytesSent;
            _log = log;

            _controlChannel = Channel.CreateUnbounded<OutboundMessage>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            // 最多缓存 3 帧，满载时丢弃最旧帧保证端到端超低延迟
            _videoChannel = Channel.CreateBounded<OutboundMessage>(new BoundedChannelOptions(3)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
        }

        public void EnqueueControl(OutboundMessage msg)
        {
            _controlChannel.Writer.TryWrite(msg);
        }

        public void EnqueueVideoFrame(OutboundMessage msg)
        {
            if (_waitingForKeyFrame)
            {
                if (!msg.Flags.HasFlag(PacketFlags.IsKeyFrame))
                {
                    return;
                }
                _waitingForKeyFrame = false;
            }

            _videoChannel.Writer.TryWrite(msg);
        }

        public async Task SendImmediateAsync(PacketType type, byte[] payload, PacketFlags flags, CancellationToken ct)
        {
            var seq = Interlocked.Increment(ref _sequence);
            await ProtocolStream.WritePacketAsync(_stream, type, payload, seq, flags, ct).ConfigureAwait(false);
            _onBytesSent(ProtocolConstants.HeaderSize + payload.Length);
        }

        public async Task RunSendLoopAsync(CancellationToken ct)
        {
            var lastHeartbeat = Stopwatch.StartNew();

            while (!ct.IsCancellationRequested)
            {
                var sentAny = false;

                // 控制消息优先发送
                while (_controlChannel.Reader.TryRead(out var ctrl))
                {
                    await WriteMessageAsync(ctrl, ct).ConfigureAwait(false);
                    sentAny = true;
                }

                // 视频帧发送
                if (_videoChannel.Reader.TryRead(out var frame))
                {
                    await WriteMessageAsync(frame, ct).ConfigureAwait(false);
                    sentAny = true;
                    lastHeartbeat.Restart();
                }

                if (!sentAny)
                {
                    // 空闲保活心跳
                    if (lastHeartbeat.ElapsedMilliseconds >= 3000)
                    {
                        var nowUs = Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
                        var seq = Interlocked.Increment(ref _sequence);
                        await ProtocolStream.WriteTimestampPacketAsync(_stream, PacketType.Ping, nowUs, seq, ct)
                            .ConfigureAwait(false);
                        _onBytesSent(ProtocolConstants.HeaderSize + sizeof(long));
                        lastHeartbeat.Restart();
                    }

                    // 等待任意通道有数据或短超时
                    var ctrlWait = _controlChannel.Reader.WaitToReadAsync(ct).AsTask();
                    var videoWait = _videoChannel.Reader.WaitToReadAsync(ct).AsTask();
                    var delayWait = Task.Delay(50, ct);
                    await Task.WhenAny(ctrlWait, videoWait, delayWait).ConfigureAwait(false);
                }
            }
        }

        private async Task WriteMessageAsync(OutboundMessage msg, CancellationToken ct)
        {
            var seq = Interlocked.Increment(ref _sequence);
            if (msg.Type == PacketType.VideoFrame)
            {
                await ProtocolStream.WriteVideoFrameAsync(_stream, msg.TimestampUs, msg.Data, seq, msg.Flags, ct)
                    .ConfigureAwait(false);
                _onBytesSent(ProtocolConstants.HeaderSize + sizeof(long) + msg.Data.Length);
            }
            else if (msg.Type is PacketType.Ping or PacketType.Pong)
            {
                await ProtocolStream.WriteTimestampPacketAsync(_stream, msg.Type, msg.TimestampUs, seq, ct)
                    .ConfigureAwait(false);
                _onBytesSent(ProtocolConstants.HeaderSize + sizeof(long));
            }
            else
            {
                await ProtocolStream.WritePacketAsync(_stream, msg.Type, msg.Data, seq, msg.Flags, ct)
                    .ConfigureAwait(false);
                _onBytesSent(ProtocolConstants.HeaderSize + msg.Data.Length);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _controlChannel.Writer.TryComplete();
            _videoChannel.Writer.TryComplete();
            try
            {
                _tcpClient.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
    }
}
