using System.Text.Json;
using System.Text.Json.Serialization;

namespace HarmonyDisplay.Protocol;

/// <summary>
/// 鸿蒙平板端发送的握手请求。
/// </summary>
public sealed class ClientHelloMessage
{
    [JsonPropertyName("clientName")]
    public string ClientName { get; set; } = "HarmonyOS Tablet";

    [JsonPropertyName("clientVersion")]
    public string ClientVersion { get; set; } = "1.0.0";

    [JsonPropertyName("preferredWidth")]
    public int PreferredWidth { get; set; }

    [JsonPropertyName("preferredHeight")]
    public int PreferredHeight { get; set; }

    [JsonPropertyName("preferredFps")]
    public int PreferredFps { get; set; } = 60;

    [JsonPropertyName("supportedCodecs")]
    public string[] SupportedCodecs { get; set; } = ["h264"];
}

/// <summary>
/// Windows 服务端返回的握手确认与当前流参数。
/// </summary>
public sealed class ServerWelcomeMessage
{
    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = Environment.MachineName;

    [JsonPropertyName("serverVersion")]
    public string ServerVersion { get; set; } = "1.0.0";

    [JsonPropertyName("codec")]
    public string Codec { get; set; } = "h264";

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("fps")]
    public int Fps { get; set; }

    [JsonPropertyName("bitrateBps")]
    public int BitrateBps { get; set; }

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("encoderName")]
    public string EncoderName { get; set; } = string.Empty;
}

/// <summary>
/// 分辨率、帧率或显示器切换时的通知消息。
/// </summary>
public sealed class StreamConfigChangedMessage
{
    [JsonPropertyName("codec")]
    public string Codec { get; set; } = "h264";

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("fps")]
    public int Fps { get; set; }

    [JsonPropertyName("bitrateBps")]
    public int BitrateBps { get; set; }

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("encoderName")]
    public string EncoderName { get; set; } = string.Empty;
}

/// <summary>
/// UDP 局域网 / USB 网络共享自动发现信标。
/// </summary>
public sealed class DiscoveryBeaconMessage
{
    [JsonPropertyName("magic")]
    public string Magic { get; set; } = "HDSP_DISCOVER";

    [JsonPropertyName("version")]
    public int Version { get; set; } = ProtocolConstants.Version;

    [JsonPropertyName("hostName")]
    public string HostName { get; set; } = Environment.MachineName;

    [JsonPropertyName("tcpPort")]
    public int TcpPort { get; set; } = ProtocolConstants.DefaultTcpPort;

    [JsonPropertyName("addresses")]
    public string[] Addresses { get; set; } = [];

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("fps")]
    public int Fps { get; set; }

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>
/// 协议 JSON 序列化配置。
/// </summary>
public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static byte[] SerializeToUtf8Bytes<T>(T value)
        => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Json)
        => JsonSerializer.Deserialize<T>(utf8Json, Options);
}
