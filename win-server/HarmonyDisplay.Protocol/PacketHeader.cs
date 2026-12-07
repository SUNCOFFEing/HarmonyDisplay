using System.Buffers.Binary;

namespace HarmonyDisplay.Protocol;

/// <summary>
/// 协议全局常量定义。
/// </summary>
public static class ProtocolConstants
{
    /// <summary>固定魔数 "HDSP"（小端序：0x50534448）。</summary>
    public const uint Magic = 0x50534448;

    /// <summary>当前协议版本号。</summary>
    public const byte Version = 1;

    /// <summary>固定二进制包头字节长度。</summary>
    public const int HeaderSize = 16;

    /// <summary>默认 TCP 推流与控制端口。</summary>
    public const int DefaultTcpPort = 19850;

    /// <summary>默认 UDP 局域网 / USB 共享网络自动发现端口。</summary>
    public const int DefaultDiscoveryPort = 19851;

    /// <summary>单包最大负载限制（16 MB），防止异常数据导致内存溢出。</summary>
    public const int MaxPayloadLength = 16 * 1024 * 1024;
}

/// <summary>
/// 跨端数据包类型。
/// </summary>
public enum PacketType : byte
{
    ClientHello = 0x01,
    ServerWelcome = 0x02,
    VideoConfig = 0x03,
    VideoFrame = 0x04,
    Ping = 0x05,
    Pong = 0x06,
    RequestKeyFrame = 0x07,
    StreamConfigChanged = 0x08,
    Disconnect = 0x09
}

/// <summary>
/// 数据包标志位。
/// </summary>
[Flags]
public enum PacketFlags : ushort
{
    None = 0x0000,

    /// <summary>当前视频帧为 H.264 IDR 关键帧。</summary>
    IsKeyFrame = 0x0001,

    /// <summary>当前视频帧开头已包含 SPS/PPS 参数集。</summary>
    ContainsCodecConfig = 0x0002
}

/// <summary>
/// 固定 16 字节二进制协议包头。
/// </summary>
public readonly struct PacketHeader
{
    public uint Magic { get; init; }
    public byte Version { get; init; }
    public PacketType Type { get; init; }
    public PacketFlags Flags { get; init; }
    public uint PayloadLength { get; init; }
    public uint Sequence { get; init; }

    public void WriteTo(Span<byte> buffer)
    {
        if (buffer.Length < ProtocolConstants.HeaderSize)
        {
            throw new ArgumentException("目标缓冲区长度不足 16 字节。", nameof(buffer));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(buffer[0..4], Magic);
        buffer[4] = Version;
        buffer[5] = (byte)Type;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[6..8], (ushort)Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[8..12], PayloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[12..16], Sequence);
    }

    public static PacketHeader ReadFrom(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < ProtocolConstants.HeaderSize)
        {
            throw new ArgumentException("输入缓冲区长度不足 16 字节。", nameof(buffer));
        }

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(buffer[0..4]);
        if (magic != ProtocolConstants.Magic)
        {
            throw new InvalidDataException($"协议魔数不匹配：0x{magic:X8}，期望 0x{ProtocolConstants.Magic:X8}。");
        }

        var version = buffer[4];
        if (version != ProtocolConstants.Version)
        {
            throw new InvalidDataException($"不支持的协议版本：{version}。");
        }

        var payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..12]);
        if (payloadLength > ProtocolConstants.MaxPayloadLength)
        {
            throw new InvalidDataException($"负载长度超出上限：{payloadLength} 字节。");
        }

        return new PacketHeader
        {
            Magic = magic,
            Version = version,
            Type = (PacketType)buffer[5],
            Flags = (PacketFlags)BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..8]),
            PayloadLength = payloadLength,
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..16])
        };
    }
}
