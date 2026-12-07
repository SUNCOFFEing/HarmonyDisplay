#pragma once

#include <cstdint>
#include <cstring>

namespace hdsp {

constexpr uint32_t kMagic = 0x50534448; // "HDSP" little-endian
constexpr uint8_t kVersion = 1;
constexpr size_t kHeaderSize = 16;
constexpr uint32_t kMaxPayloadLength = 16 * 1024 * 1024;
constexpr int kDefaultTcpPort = 19850;
constexpr int kDefaultDiscoveryPort = 19851;

enum class PacketType : uint8_t {
    ClientHello = 0x01,
    ServerWelcome = 0x02,
    VideoConfig = 0x03,
    VideoFrame = 0x04,
    Ping = 0x05,
    Pong = 0x06,
    RequestKeyFrame = 0x07,
    StreamConfigChanged = 0x08,
    Disconnect = 0x09
};

enum PacketFlags : uint16_t {
    FlagNone = 0x0000,
    FlagKeyFrame = 0x0001,
    FlagContainsCodecConfig = 0x0002
};

struct PacketHeader {
    uint32_t magic;
    uint8_t version;
    PacketType type;
    uint16_t flags;
    uint32_t payloadLength;
    uint32_t sequence;
};

inline void WriteU16LE(uint8_t* dst, uint16_t v) {
    dst[0] = static_cast<uint8_t>(v & 0xFF);
    dst[1] = static_cast<uint8_t>((v >> 8) & 0xFF);
}

inline void WriteU32LE(uint8_t* dst, uint32_t v) {
    dst[0] = static_cast<uint8_t>(v & 0xFF);
    dst[1] = static_cast<uint8_t>((v >> 8) & 0xFF);
    dst[2] = static_cast<uint8_t>((v >> 16) & 0xFF);
    dst[3] = static_cast<uint8_t>((v >> 24) & 0xFF);
}

inline void WriteI64LE(uint8_t* dst, int64_t v) {
    uint64_t u = static_cast<uint64_t>(v);
    for (int i = 0; i < 8; ++i) {
        dst[i] = static_cast<uint8_t>((u >> (i * 8)) & 0xFF);
    }
}

inline uint16_t ReadU16LE(const uint8_t* src) {
    return static_cast<uint16_t>(src[0]) | (static_cast<uint16_t>(src[1]) << 8);
}

inline uint32_t ReadU32LE(const uint8_t* src) {
    return static_cast<uint32_t>(src[0]) |
           (static_cast<uint32_t>(src[1]) << 8) |
           (static_cast<uint32_t>(src[2]) << 16) |
           (static_cast<uint32_t>(src[3]) << 24);
}

inline int64_t ReadI64LE(const uint8_t* src) {
    uint64_t u = 0;
    for (int i = 0; i < 8; ++i) {
        u |= (static_cast<uint64_t>(src[i]) << (i * 8));
    }
    return static_cast<int64_t>(u);
}

inline void EncodeHeader(uint8_t out[kHeaderSize], const PacketHeader& h) {
    WriteU32LE(out + 0, h.magic);
    out[4] = h.version;
    out[5] = static_cast<uint8_t>(h.type);
    WriteU16LE(out + 6, h.flags);
    WriteU32LE(out + 8, h.payloadLength);
    WriteU32LE(out + 12, h.sequence);
}

inline bool DecodeHeader(const uint8_t in[kHeaderSize], PacketHeader& out) {
    out.magic = ReadU32LE(in + 0);
    out.version = in[4];
    out.type = static_cast<PacketType>(in[5]);
    out.flags = ReadU16LE(in + 6);
    out.payloadLength = ReadU32LE(in + 8);
    out.sequence = ReadU32LE(in + 12);
    return out.magic == kMagic && out.version == kVersion && out.payloadLength <= kMaxPayloadLength;
}

} // namespace hdsp
