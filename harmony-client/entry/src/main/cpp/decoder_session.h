#pragma once

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include <multimedia/player_framework/native_avbuffer.h>
#include <multimedia/player_framework/native_avcodec_base.h>
#include <multimedia/player_framework/native_avcodec_videodecoder.h>
#include <native_window/external_window.h>

#include "protocol.h"

namespace hdsp {

struct PendingAccessUnit {
    std::vector<uint8_t> data;
    int64_t ptsUs{0};
    uint32_t avFlags{0};
    bool isKeyFrame{false};
};

struct AvailableInputSlot {
    uint32_t index{0};
    OH_AVBuffer* buffer{nullptr};
};

class DisplaySession {
public:
    DisplaySession() = default;
    ~DisplaySession();

    bool Start(const std::string& host, int port, uint64_t surfaceId, const std::string& clientName);
    void Stop();
    void RequestKeyFrame();
    std::string GetStatsJson();

private:
    void NetworkLoop(std::string host, int port, uint64_t surfaceId, std::string clientName);
    void FeederLoop();

    bool ConnectTcp(const std::string& host, int port, int& outFd);
    bool SendPacket(PacketType type, const uint8_t* payload, size_t len, uint16_t flags = FlagNone);
    bool SendAll(const uint8_t* data, size_t len);
    bool RecvAll(uint8_t* data, size_t len);

    bool InitDecoder(uint64_t surfaceId, int width, int height, int fps);
    void DestroyDecoder();
    void EnqueueAccessUnit(PendingAccessUnit&& unit);
    void UpdateError(const std::string& msg);

    static void OnCodecError(OH_AVCodec* codec, int32_t errorCode, void* userData);
    static void OnStreamChanged(OH_AVCodec* codec, OH_AVFormat* format, void* userData);
    static void OnNeedInputBuffer(OH_AVCodec* codec, uint32_t index, OH_AVBuffer* buffer, void* userData);
    static void OnNewOutputBuffer(OH_AVCodec* codec, uint32_t index, OH_AVBuffer* buffer, void* userData);

    std::atomic<bool> running_{false};
    std::atomic<bool> decoderActive_{false};
    std::atomic<uint32_t> sendSeq_{0};

    int sockFd_{-1};
    std::mutex sendMutex_;

    OHNativeWindow* nativeWindow_{nullptr};
    OH_AVCodec* decoder_{nullptr};

    std::thread netThread_;
    std::thread feederThread_;

    std::mutex queueMutex_;
    std::condition_variable queueCv_;
    std::deque<AvailableInputSlot> inputSlots_;
    std::deque<PendingAccessUnit> pendingUnits_;
    std::vector<uint8_t> cachedSpsPps_;

    // 实时状态与统计
    std::mutex statsMutex_;
    std::string state_{"disconnected"};
    std::string serverName_;
    std::string displayName_;
    std::string encoderName_;
    std::string errorMessage_;
    int videoWidth_{0};
    int videoHeight_{0};
    int targetFps_{60};
    double actualFps_{0.0};
    double actualBitrateMbps_{0.0};
    double rttMs_{0.0};

    std::atomic<uint64_t> renderedFramesWindow_{0};
    std::atomic<uint64_t> recvBytesWindow_{0};
};

} // namespace hdsp
