using System.Net;
using System.Net.Sockets;
using HarmonyDisplay.Protocol;

namespace HarmonyDisplay.Core.Transport;

/// <summary>
/// UDP 局域网 / USB 网络共享服务发现广播器（端口 19851）。
/// </summary>
public sealed class DiscoveryBroadcaster : IDisposable
{
    private readonly int _discoveryPort;
    private readonly Func<DiscoveryBeaconMessage> _beaconFactory;
    private readonly Action<string>? _log;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public DiscoveryBroadcaster(
        Func<DiscoveryBeaconMessage> beaconFactory,
        int discoveryPort = ProtocolConstants.DefaultDiscoveryPort,
        Action<string>? log = null)
    {
        _beaconFactory = beaconFactory;
        _discoveryPort = discoveryPort;
        _log = log;
    }

    public void Start()
    {
        if (_cts != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => BroadcastLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_cts == null)
        {
            return;
        }

        try
        {
            _cts.Cancel();
            _loopTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 忽略取消时的预期异常
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _loopTask = null;
        }
    }

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        using var udp = new UdpClient();
        udp.EnableBroadcast = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var endpoints = NetworkAddressHelper.GetAvailableIpv4Endpoints();
                var beacon = _beaconFactory();
                beacon.Addresses = endpoints.Select(e => e.IpAddress).Distinct().ToArray();

                var payload = ProtocolJson.SerializeToUtf8Bytes(beacon);
                var targets = endpoints
                    .Select(e => e.BroadcastAddress)
                    .Append(IPAddress.Broadcast)
                    .Distinct();

                foreach (var target in targets)
                {
                    try
                    {
                        await udp.SendAsync(payload, payload.Length, new IPEndPoint(target, _discoveryPort))
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        // 某些虚拟网卡不支持广播，忽略单个接口失败
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log?.Invoke($"[Discovery] UDP 广播异常：{ex.Message}");
            }

            try
            {
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose() => Stop();
}
