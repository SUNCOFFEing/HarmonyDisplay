using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HarmonyDisplay.Core.Transport;

/// <summary>
/// 本机网络地址信息。
/// </summary>
public sealed record NetworkEndpointInfo(
    string IpAddress,
    string InterfaceName,
    string Description,
    string Kind,
    IPAddress BroadcastAddress);

/// <summary>
/// 网络接口枚举与 USB 共享网卡识别工具。
/// </summary>
public static class NetworkAddressHelper
{
    public static IReadOnlyList<NetworkEndpointInfo> GetAvailableIpv4Endpoints()
    {
        var list = new List<NetworkEndpointInfo>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var props = nic.GetIPProperties();
            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                var ip = unicast.Address;
                if (IPAddress.IsLoopback(ip))
                {
                    continue;
                }

                // 跳过 APIPA (169.254.x.x)
                var bytes = ip.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                {
                    continue;
                }

                var broadcast = ComputeBroadcastAddress(ip, unicast.IPv4Mask);
                var kind = ClassifyInterface(nic);

                list.Add(new NetworkEndpointInfo(
                    ip.ToString(),
                    nic.Name,
                    nic.Description,
                    kind,
                    broadcast));
            }
        }

        // 将 USB 共享网络优先排在前面，其次是有线/Wi-Fi
        return list
            .OrderBy(e => e.Kind switch
            {
                "USB 共享网络" => 0,
                "以太网" => 1,
                "Wi-Fi" => 2,
                _ => 3
            })
            .ThenBy(e => e.IpAddress, StringComparer.Ordinal)
            .ToList();
    }

    private static string ClassifyInterface(NetworkInterface nic)
    {
        var combined = $"{nic.Name} {nic.Description}".ToLowerInvariant();
        if (combined.Contains("rndis") ||
            combined.Contains("ncm") ||
            combined.Contains("usb") ||
            combined.Contains("huawei") ||
            combined.Contains("hisilicon") ||
            combined.Contains("mobile"))
        {
            return "USB 共享网络";
        }

        if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || combined.Contains("wi-fi") || combined.Contains("wireless"))
        {
            return "Wi-Fi";
        }

        if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
        {
            return "以太网";
        }

        return "局域网";
    }

    private static IPAddress ComputeBroadcastAddress(IPAddress address, IPAddress? mask)
    {
        if (mask is null)
        {
            return IPAddress.Broadcast;
        }

        var ipBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        if (ipBytes.Length != 4 || maskBytes.Length != 4)
        {
            return IPAddress.Broadcast;
        }

        var broadcastBytes = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(broadcastBytes);
    }
}
