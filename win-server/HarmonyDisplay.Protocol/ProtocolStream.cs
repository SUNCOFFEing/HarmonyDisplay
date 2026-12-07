using System.Buffers;
using System.Buffers.Binary;

namespace HarmonyDisplay.Protocol;

/// <summary>
/// 解包后的完整协议消息。
/// </summary>
public readonly record struct ProtocolPacket(PacketHeader Header, byte[] Payload);

/// <summary>
/// 面向 TCP 流的高效二进制协议读写封装。
/// </summary>
public static class ProtocolStream
{
    /// <summary>
    /// 发送普通协议数据包。
    /// </summary>
    public static async ValueTask WritePacketAsync(
        Stream stream,
        PacketType type,
        ReadOnlyMemory<byte> payload,
        uint sequence,
        PacketFlags flags = PacketFlags.None,
        CancellationToken cancellationToken = default)
    {
        var totalLength = ProtocolConstants.HeaderSize + payload.Length;
        var rented = ArrayPool<byte>.Shared.Rent(totalLength);
        try
        {
            var header = new PacketHeader
            {
                Magic = ProtocolConstants.Magic,
                Version = ProtocolConstants.Version,
                Type = type,
                Flags = flags,
                PayloadLength = (uint)payload.Length,
                Sequence = sequence
            };

            header.WriteTo(rented.AsSpan(0, ProtocolConstants.HeaderSize));
            if (!payload.IsEmpty)
            {
                payload.Span.CopyTo(rented.AsSpan(ProtocolConstants.HeaderSize));
            }

            await stream.WriteAsync(rented.AsMemory(0, totalLength), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// 发送视频帧数据包（包头 + 8 字节微秒级时间戳 + H.264 Annex-B 帧负载）。
    /// </summary>
    public static async ValueTask WriteVideoFrameAsync(
        Stream stream,
        long timestampUs,
        ReadOnlyMemory<byte> encodedFrame,
        uint sequence,
        PacketFlags flags,
        CancellationToken cancellationToken = default)
    {
        var payloadLength = sizeof(long) + encodedFrame.Length;
        var totalLength = ProtocolConstants.HeaderSize + payloadLength;
        var rented = ArrayPool<byte>.Shared.Rent(totalLength);
        try
        {
            var header = new PacketHeader
            {
                Magic = ProtocolConstants.Magic,
                Version = ProtocolConstants.Version,
                Type = PacketType.VideoFrame,
                Flags = flags,
                PayloadLength = (uint)payloadLength,
                Sequence = sequence
            };

            header.WriteTo(rented.AsSpan(0, ProtocolConstants.HeaderSize));
            BinaryPrimitives.WriteInt64LittleEndian(rented.AsSpan(ProtocolConstants.HeaderSize, sizeof(long)), timestampUs);
            encodedFrame.Span.CopyTo(rented.AsSpan(ProtocolConstants.HeaderSize + sizeof(long)));

            await stream.WriteAsync(rented.AsMemory(0, totalLength), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// 发送 8 字节时间戳负载（用于 Ping / Pong）。
    /// </summary>
    public static ValueTask WriteTimestampPacketAsync(
        Stream stream,
        PacketType type,
        long timestampUs,
        uint sequence,
        CancellationToken cancellationToken = default)
    {
        var payload = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(payload, timestampUs);
        return WritePacketAsync(stream, type, payload, sequence, PacketFlags.None, cancellationToken);
    }

    /// <summary>
    /// 从流中读取一个完整协议数据包；如果对端正常关闭流则返回 null。
    /// </summary>
    public static async ValueTask<ProtocolPacket?> ReadPacketAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var headerBuffer = new byte[ProtocolConstants.HeaderSize];
        var readHeader = await ReadExactOrEofAsync(stream, headerBuffer, cancellationToken).ConfigureAwait(false);
        if (!readHeader)
        {
            return null;
        }

        var header = PacketHeader.ReadFrom(headerBuffer);
        if (header.PayloadLength == 0)
        {
            return new ProtocolPacket(header, Array.Empty<byte>());
        }

        var payload = new byte[header.PayloadLength];
        var readPayload = await ReadExactOrEofAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (!readPayload)
        {
            return null;
        }

        return new ProtocolPacket(header, payload);
    }

    private static async ValueTask<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (offset == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("协议数据包读取不完整，对端提前断开连接。");
            }

            offset += n;
        }

        return true;
    }
}
