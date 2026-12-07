#include "decoder_session.h"

#include <arpa/inet.h>
#include <chrono>
#include <cerrno>
#include <cstring>
#include <fcntl.h>
#include <hilog/log.h>
#include <iomanip>
#include <netdb.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <sstream>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

#include <multimedia/player_framework/native_avformat.h>

#undef LOG_DOMAIN
#undef LOG_TAG
#define LOG_DOMAIN 0x3200
#define LOG_TAG "HDSP_DEC"

namespace hdsp {

namespace {

int64_t NowUs() {
    using namespace std::chrono;
    return duration_cast<microseconds>(steady_clock::now().time_since_epoch()).count();
}

std::string EscapeJson(const std::string& input) {
    std::ostringstream oss;
    for (char c : input) {
        switch (c) {
            case '\"': oss << "\\\""; break;
            case '\\': oss << "\\\\"; break;
            case '\n': oss << "\\n"; break;
            case '\r': oss << "\\r"; break;
            case '\t': oss << "\\t"; break;
            default:
                if (static_cast<unsigned char>(c) >= 0x20) {
                    oss << c;
                }
                break;
        }
    }
    return oss.str();
}

// 轻量 JSON 字段提取（仅解析扁平 ServerWelcome / StreamConfigChanged 消息）
std::string ExtractJsonString(const std::string& json, const std::string& key) {
    std::string pattern = "\"" + key + "\"";
    size_t pos = json.find(pattern);
    if (pos == std::string::npos) return "";
    pos = json.find(':', pos + pattern.size());
    if (pos == std::string::npos) return "";
    pos = json.find('\"', pos + 1);
    if (pos == std::string::npos) return "";
    size_t start = pos + 1;
    std::string out;
    for (size_t i = start; i < json.size(); ++i) {
        if (json[i] == '\\' && i + 1 < json.size()) {
            out.push_back(json[++i]);
        } else if (json[i] == '\"') {
            break;
        } else {
            out.push_back(json[i]);
        }
    }
    return out;
}

int ExtractJsonInt(const std::string& json, const std::string& key, int fallback) {
    std::string pattern = "\"" + key + "\"";
    size_t pos = json.find(pattern);
    if (pos == std::string::npos) return fallback;
    pos = json.find(':', pos + pattern.size());
    if (pos == std::string::npos) return fallback;
    ++pos;
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t')) ++pos;
    try {
        return std::stoi(json.substr(pos));
    } catch (...) {
        return fallback;
    }
}

} // namespace

DisplaySession::~DisplaySession() {
    Stop();
}

bool DisplaySession::Start(const std::string& host, int port, uint64_t surfaceId, const std::string& clientName) {
    Stop();

    {
        std::lock_guard<std::mutex> lock(statsMutex_);
        state_ = "connecting";
        errorMessage_.clear();
        serverName_.clear();
        displayName_.clear();
        encoderName_.clear();
        videoWidth_ = 0;
        videoHeight_ = 0;
        actualFps_ = 0.0;
        actualBitrateMbps_ = 0.0;
        rttMs_ = 0.0;
    }

    renderedFramesWindow_.store(0);
    recvBytesWindow_.store(0);
    sendSeq_.store(0);
    running_.store(true);

    netThread_ = std::thread(&DisplaySession::NetworkLoop, this, host, port, surfaceId, clientName);
    return true;
}

void DisplaySession::Stop() {
    running_.store(false);

    // 先通知远端优雅断开并关闭 socket，唤醒阻塞中的 recv()
    {
        std::lock_guard<std::mutex> lock(sendMutex_);
        if (sockFd_ >= 0) {
            shutdown(sockFd_, SHUT_RDWR);
            close(sockFd_);
            sockFd_ = -1;
        }
    }

    queueCv_.notify_all();

    if (netThread_.joinable()) {
        netThread_.join();
    }

    DestroyDecoder();

    if (nativeWindow_ != nullptr) {
        OH_NativeWindow_DestroyNativeWindow(nativeWindow_);
        nativeWindow_ = nullptr;
    }

    {
        std::lock_guard<std::mutex> lock(statsMutex_);
        if (state_ != "error") {
            state_ = "disconnected";
        }
        actualFps_ = 0.0;
        actualBitrateMbps_ = 0.0;
    }
}

void DisplaySession::RequestKeyFrame() {
    if (!running_.load()) return;
    SendPacket(PacketType::RequestKeyFrame, nullptr, 0);
}

void DisplaySession::UpdateError(const std::string& msg) {
    OH_LOG_ERROR(LOG_APP, "HDSP 错误: %{public}s", msg.c_str());
    std::lock_guard<std::mutex> lock(statsMutex_);
    state_ = "error";
    errorMessage_ = msg;
}

bool DisplaySession::ConnectTcp(const std::string& host, int port, int& outFd) {
    struct addrinfo hints{};
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_STREAM;

    struct addrinfo* res = nullptr;
    std::string portStr = std::to_string(port);
    int gai = getaddrinfo(host.c_str(), portStr.c_str(), &hints, &res);
    if (gai != 0 || res == nullptr) {
        UpdateError("无法解析主机地址：" + host);
        return false;
    }

    int fd = socket(res->ai_family, res->ai_socktype, res->ai_protocol);
    if (fd < 0) {
        freeaddrinfo(res);
        UpdateError("创建 TCP Socket 失败");
        return false;
    }

    // 非阻塞连接（4 秒超时）
    int flags = fcntl(fd, F_GETFL, 0);
    fcntl(fd, F_SETFL, flags | O_NONBLOCK);

    int rc = connect(fd, res->ai_addr, res->ai_addrlen);
    if (rc < 0 && errno != EINPROGRESS) {
        int err = errno;
        close(fd);
        freeaddrinfo(res);
        UpdateError("连接失败：" + host + ":" + portStr + " (" + strerror(err) + ")");
        return false;
    }

    if (rc != 0) {
        struct pollfd pfd{};
        pfd.fd = fd;
        pfd.events = POLLOUT;
        int prc = poll(&pfd, 1, 4000);
        if (prc <= 0) {
            close(fd);
            freeaddrinfo(res);
            UpdateError("连接超时：" + host + ":" + portStr + "，请确认电脑端已启动服务且隧道/网络畅通");
            return false;
        }
        int soErr = 0;
        socklen_t len = sizeof(soErr);
        getsockopt(fd, SOL_SOCKET, SO_ERROR, &soErr, &len);
        if (soErr != 0) {
            close(fd);
            freeaddrinfo(res);
            UpdateError("无法连接到电脑：" + host + ":" + portStr + " (" + strerror(soErr) + ")");
            return false;
        }
    }

    freeaddrinfo(res);

    // 切回阻塞模式，开启 TCP_NODELAY 与大接收缓冲区
    fcntl(fd, F_SETFL, flags);
    int nodelay = 1;
    setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));
    int rcvBuf = 512 * 1024;
    setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &rcvBuf, sizeof(rcvBuf));

    struct timeval tv{};
    tv.tv_sec = 5;
    tv.tv_usec = 0;
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof(tv));

    outFd = fd;
    return true;
}

bool DisplaySession::SendAll(const uint8_t* data, size_t len) {
    size_t sent = 0;
    while (sent < len) {
        if (sockFd_ < 0 || !running_.load()) return false;
        ssize_t n = send(sockFd_, data + sent, len - sent, MSG_NOSIGNAL);
        if (n <= 0) {
            if (errno == EINTR) continue;
            return false;
        }
        sent += static_cast<size_t>(n);
    }
    return true;
}

bool DisplaySession::SendPacket(PacketType type, const uint8_t* payload, size_t len, uint16_t flags) {
    std::lock_guard<std::mutex> lock(sendMutex_);
    if (sockFd_ < 0) return false;

    uint8_t headerBuf[kHeaderSize];
    PacketHeader header{};
    header.magic = kMagic;
    header.version = kVersion;
    header.type = type;
    header.flags = flags;
    header.payloadLength = static_cast<uint32_t>(len);
    header.sequence = ++sendSeq_;
    EncodeHeader(headerBuf, header);

    if (!SendAll(headerBuf, kHeaderSize)) return false;
    if (len > 0 && payload != nullptr) {
        if (!SendAll(payload, len)) return false;
    }
    return true;
}

bool DisplaySession::RecvAll(uint8_t* data, size_t len) {
    size_t received = 0;
    while (received < len) {
        if (sockFd_ < 0 || !running_.load()) return false;
        ssize_t n = recv(sockFd_, data + received, len - received, 0);
        if (n == 0) {
            return false; // 对端关闭
        }
        if (n < 0) {
            if (errno == EINTR) continue;
            if (errno == EAGAIN || errno == EWOULDBLOCK) {
                // 超时但仍在运行，继续等待（保活心跳每 3 秒一次）
                continue;
            }
            return false;
        }
        received += static_cast<size_t>(n);
    }
    return true;
}

bool DisplaySession::InitDecoder(uint64_t surfaceId, int width, int height, int fps) {
    DestroyDecoder();

    if (nativeWindow_ == nullptr) {
        int32_t ret = OH_NativeWindow_CreateNativeWindowFromSurfaceId(surfaceId, &nativeWindow_);
        if (ret != 0 || nativeWindow_ == nullptr) {
            UpdateError("绑定 XComponent NativeWindow 失败（ret=" + std::to_string(ret) + "）");
            return false;
        }
    }

    decoder_ = OH_VideoDecoder_CreateByMime(OH_AVCODEC_MIMETYPE_VIDEO_AVC);
    if (decoder_ == nullptr) {
        UpdateError("创建 H.264 硬件解码器失败");
        return false;
    }

    OH_AVCodecCallback cb{};
    cb.onError = &DisplaySession::OnCodecError;
    cb.onStreamChanged = &DisplaySession::OnStreamChanged;
    cb.onNeedInputBuffer = &DisplaySession::OnNeedInputBuffer;
    cb.onNewOutputBuffer = &DisplaySession::OnNewOutputBuffer;

    if (OH_VideoDecoder_RegisterCallback(decoder_, cb, this) != AV_ERR_OK) {
        UpdateError("注册视频解码器回调失败");
        DestroyDecoder();
        return false;
    }

    // HarmonyOS AVCodec 状态机要求：必须先 Configure，再 SetSurface，最后 Prepare & Start
    auto configureCodec = [&](bool enableLowLatency) -> int32_t {
        OH_AVFormat* fmt = OH_AVFormat_Create();
        OH_AVFormat_SetIntValue(fmt, OH_MD_KEY_WIDTH, width);
        OH_AVFormat_SetIntValue(fmt, OH_MD_KEY_HEIGHT, height);
        OH_AVFormat_SetIntValue(fmt, OH_MD_KEY_PIXEL_FORMAT, AV_PIXEL_FORMAT_NV12);
        OH_AVFormat_SetDoubleValue(fmt, OH_MD_KEY_FRAME_RATE, static_cast<double>(fps > 0 ? fps : 60));
        if (enableLowLatency) {
            OH_AVFormat_SetIntValue(fmt, OH_MD_KEY_VIDEO_ENABLE_LOW_LATENCY, 1);
        }
        int32_t ret = OH_VideoDecoder_Configure(decoder_, fmt);
        OH_AVFormat_Destroy(fmt);
        return ret;
    };

    int32_t cfgRet = configureCodec(true);
    if (cfgRet != AV_ERR_OK) {
        OH_LOG_WARN(LOG_APP, "低延迟参数 Configure 返回 %{public}d，回退标准硬件解码参数重试", cfgRet);
        cfgRet = configureCodec(false);
    }
    if (cfgRet != AV_ERR_OK) {
        UpdateError("配置 H.264 硬件解码器失败（code=" + std::to_string(cfgRet) + "）");
        DestroyDecoder();
        return false;
    }

    int32_t surfRet = OH_VideoDecoder_SetSurface(decoder_, nativeWindow_);
    if (surfRet != AV_ERR_OK) {
        UpdateError("绑定解码器渲染 Surface 失败（code=" + std::to_string(surfRet) + "）");
        DestroyDecoder();
        return false;
    }

    int32_t prepRet = OH_VideoDecoder_Prepare(decoder_);
    int32_t startRet = (prepRet == AV_ERR_OK) ? OH_VideoDecoder_Start(decoder_) : prepRet;
    if (prepRet != AV_ERR_OK || startRet != AV_ERR_OK) {
        UpdateError("启动 H.264 硬件解码器失败（prep=" + std::to_string(prepRet) + ", start=" + std::to_string(startRet) + "）");
        DestroyDecoder();
        return false;
    }

    decoderActive_.store(true);
    feederThread_ = std::thread(&DisplaySession::FeederLoop, this);
    OH_LOG_INFO(LOG_APP, "OH_VideoDecoder 硬件低延迟解码已启动：%{public}dx%{public}d @ %{public}dfps", width, height, fps);
    return true;
}

void DisplaySession::DestroyDecoder() {
    decoderActive_.store(false);
    queueCv_.notify_all();

    if (feederThread_.joinable()) {
        feederThread_.join();
    }

    if (decoder_ != nullptr) {
        OH_VideoDecoder_Stop(decoder_);
        OH_VideoDecoder_Destroy(decoder_);
        decoder_ = nullptr;
    }

    std::lock_guard<std::mutex> lock(queueMutex_);
    inputSlots_.clear();
    pendingUnits_.clear();
}

void DisplaySession::EnqueueAccessUnit(PendingAccessUnit&& unit) {
    std::lock_guard<std::mutex> lock(queueMutex_);
    // 控制低延迟：如果队列堆积超过 4 帧，优先丢弃旧的非关键帧追赶实时画面
    while (pendingUnits_.size() >= 4) {
        bool dropped = false;
        for (auto it = pendingUnits_.begin(); it != pendingUnits_.end(); ++it) {
            if ((it->avFlags & AVCODEC_BUFFER_FLAGS_CODEC_DATA) == 0 && !it->isKeyFrame) {
                pendingUnits_.erase(it);
                dropped = true;
                break;
            }
        }
        if (!dropped) {
            pendingUnits_.pop_front();
        }
    }

    pendingUnits_.push_back(std::move(unit));
    queueCv_.notify_one();
}

void DisplaySession::FeederLoop() {
    while (decoderActive_.load() && running_.load()) {
        AvailableInputSlot slot{};
        PendingAccessUnit unit{};

        {
            std::unique_lock<std::mutex> lock(queueMutex_);
            queueCv_.wait(lock, [this]() {
                return !decoderActive_.load() || !running_.load() ||
                       (!inputSlots_.empty() && !pendingUnits_.empty());
            });

            if (!decoderActive_.load() || !running_.load()) {
                break;
            }

            slot = inputSlots_.front();
            inputSlots_.pop_front();
            unit = std::move(pendingUnits_.front());
            pendingUnits_.pop_front();
        }

        if (slot.buffer == nullptr || decoder_ == nullptr) {
            continue;
        }

        uint8_t* dst = OH_AVBuffer_GetAddr(slot.buffer);
        int32_t capacity = OH_AVBuffer_GetCapacity(slot.buffer);
        if (dst == nullptr || capacity <= 0) {
            continue;
        }

        size_t copyLen = unit.data.size();
        if (copyLen > static_cast<size_t>(capacity)) {
            OH_LOG_WARN(LOG_APP, "帧大小 %{public}zu 超出解码器输入容量 %{public}d，已跳过", copyLen, capacity);
            copyLen = 0;
        }

        if (copyLen > 0) {
            std::memcpy(dst, unit.data.data(), copyLen);
        }

        OH_AVCodecBufferAttr attr{};
        attr.pts = unit.ptsUs;
        attr.size = static_cast<int32_t>(copyLen);
        attr.offset = 0;
        attr.flags = unit.avFlags;
        OH_AVBuffer_SetBufferAttr(slot.buffer, &attr);
        OH_VideoDecoder_PushInputBuffer(decoder_, slot.index);
    }
}

void DisplaySession::NetworkLoop(std::string host, int port, uint64_t surfaceId, std::string clientName) {
    int fd = -1;
    if (!ConnectTcp(host, port, fd)) {
        running_.store(false);
        return;
    }

    {
        std::lock_guard<std::mutex> lock(sendMutex_);
        sockFd_ = fd;
    }

    // 1. 发送 ClientHello
    std::ostringstream hello;
    hello << "{\"clientName\":\"" << EscapeJson(clientName)
          << "\",\"clientVersion\":\"1.0.0\",\"preferredWidth\":2560,\"preferredHeight\":1600,\"preferredFps\":60,\"supportedCodecs\":[\"h264\"]}";
    std::string helloStr = hello.str();
    if (!SendPacket(PacketType::ClientHello, reinterpret_cast<const uint8_t*>(helloStr.data()), helloStr.size())) {
        UpdateError("发送握手消息失败");
        running_.store(false);
        return;
    }

    // 2. 等待 ServerWelcome
    uint8_t headerBuf[kHeaderSize];
    if (!RecvAll(headerBuf, kHeaderSize)) {
        UpdateError("等待服务端握手响应超时或连接被关闭");
        running_.store(false);
        return;
    }

    PacketHeader welcomeHeader{};
    if (!DecodeHeader(headerBuf, welcomeHeader) || welcomeHeader.type != PacketType::ServerWelcome) {
        UpdateError("收到无效的协议握手头，请确认端口 19850 对应 HarmonyDisplay 服务端");
        running_.store(false);
        return;
    }

    std::vector<uint8_t> payload(welcomeHeader.payloadLength);
    if (welcomeHeader.payloadLength > 0 && !RecvAll(payload.data(), payload.size())) {
        UpdateError("读取握手负载失败");
        running_.store(false);
        return;
    }

    std::string welcomeJson(reinterpret_cast<const char*>(payload.data()), payload.size());
    int width = ExtractJsonInt(welcomeJson, "width", 1920);
    int height = ExtractJsonInt(welcomeJson, "height", 1200);
    int fps = ExtractJsonInt(welcomeJson, "fps", 60);
    std::string serverName = ExtractJsonString(welcomeJson, "serverName");
    std::string displayName = ExtractJsonString(welcomeJson, "displayName");
    std::string encoderName = ExtractJsonString(welcomeJson, "encoderName");

    if (!InitDecoder(surfaceId, width, height, fps)) {
        running_.store(false);
        return;
    }

    {
        std::lock_guard<std::mutex> lock(statsMutex_);
        state_ = "connected";
        serverName_ = serverName;
        displayName_ = displayName;
        encoderName_ = encoderName;
        videoWidth_ = width;
        videoHeight_ = height;
        targetFps_ = fps;
        errorMessage_.clear();
    }

    // 握手完成后立即请求一次关键帧
    RequestKeyFrame();

    int64_t lastStatsUs = NowUs();
    int64_t lastPingUs = NowUs();

    // 3. 主接收循环
    while (running_.load()) {
        if (!RecvAll(headerBuf, kHeaderSize)) {
            if (running_.load()) {
                UpdateError("与 Windows 服务端的连接已断开");
            }
            break;
        }

        PacketHeader hdr{};
        if (!DecodeHeader(headerBuf, hdr)) {
            UpdateError("协议帧同步错误，已断开连接");
            break;
        }

        payload.resize(hdr.payloadLength);
        if (hdr.payloadLength > 0 && !RecvAll(payload.data(), payload.size())) {
            if (running_.load()) {
                UpdateError("读取数据包中断，连接已断开");
            }
            break;
        }

        int64_t nowUs = NowUs();
        switch (hdr.type) {
            case PacketType::VideoConfig: {
                if (!payload.empty()) {
                    cachedSpsPps_ = payload;
                    PendingAccessUnit unit{};
                    unit.data = payload;
                    unit.ptsUs = 0;
                    unit.avFlags = AVCODEC_BUFFER_FLAGS_CODEC_DATA;
                    unit.isKeyFrame = true;
                    EnqueueAccessUnit(std::move(unit));
                }
                break;
            }
            case PacketType::VideoFrame: {
                if (payload.size() > 8) {
                    int64_t ptsUs = ReadI64LE(payload.data());
                    size_t frameLen = payload.size() - 8;
                    recvBytesWindow_.fetch_add(frameLen);

                    PendingAccessUnit unit{};
                    unit.data.assign(payload.begin() + 8, payload.end());
                    unit.ptsUs = ptsUs;
                    unit.isKeyFrame = (hdr.flags & FlagKeyFrame) != 0;
                    unit.avFlags = unit.isKeyFrame ? AVCODEC_BUFFER_FLAGS_SYNC_FRAME : AVCODEC_BUFFER_FLAGS_NONE;
                    EnqueueAccessUnit(std::move(unit));
                }
                break;
            }
            case PacketType::Ping: {
                if (payload.size() >= 8) {
                    SendPacket(PacketType::Pong, payload.data(), 8);
                }
                break;
            }
            case PacketType::Pong: {
                if (payload.size() >= 8) {
                    int64_t sentUs = ReadI64LE(payload.data());
                    double rtt = static_cast<double>(nowUs - sentUs) / 1000.0;
                    if (rtt >= 0.0 && rtt < 5000.0) {
                        std::lock_guard<std::mutex> lock(statsMutex_);
                        rttMs_ = rtt;
                    }
                }
                break;
            }
            case PacketType::StreamConfigChanged: {
                std::string cfgJson(reinterpret_cast<const char*>(payload.data()), payload.size());
                int newW = ExtractJsonInt(cfgJson, "width", width);
                int newH = ExtractJsonInt(cfgJson, "height", height);
                int newFps = ExtractJsonInt(cfgJson, "fps", fps);
                std::string newDisp = ExtractJsonString(cfgJson, "displayName");
                std::string newEnc = ExtractJsonString(cfgJson, "encoderName");

                if (newW != width || newH != height || newFps != fps) {
                    width = newW;
                    height = newH;
                    fps = newFps;
                    OH_LOG_INFO(LOG_APP, "检测到副屏分辨率变更：%{public}dx%{public}d @ %{public}dfps，重建解码器", width, height, fps);
                    if (!InitDecoder(surfaceId, width, height, fps)) {
                        running_.store(false);
                        break;
                    }
                    RequestKeyFrame();
                }

                std::lock_guard<std::mutex> lock(statsMutex_);
                videoWidth_ = width;
                videoHeight_ = height;
                targetFps_ = fps;
                if (!newDisp.empty()) displayName_ = newDisp;
                if (!newEnc.empty()) encoderName_ = newEnc;
                break;
            }
            case PacketType::Disconnect: {
                UpdateError("Windows 服务端已停止推流");
                running_.store(false);
                break;
            }
            default:
                break;
        }

        // 每 2 秒发一次 Ping 测 RTT
        if (nowUs - lastPingUs >= 2000000) {
            uint8_t tsBuf[8];
            WriteI64LE(tsBuf, nowUs);
            SendPacket(PacketType::Ping, tsBuf, 8);
            lastPingUs = nowUs;
        }

        // 每 1 秒更新一次 FPS / 码率统计
        if (nowUs - lastStatsUs >= 1000000) {
            double sec = static_cast<double>(nowUs - lastStatsUs) / 1000000.0;
            uint64_t frames = renderedFramesWindow_.exchange(0);
            uint64_t bytes = recvBytesWindow_.exchange(0);
            std::lock_guard<std::mutex> lock(statsMutex_);
            actualFps_ = static_cast<double>(frames) / sec;
            actualBitrateMbps_ = (static_cast<double>(bytes) * 8.0) / (sec * 1000000.0);
            lastStatsUs = nowUs;
        }
    }

    DestroyDecoder();
    {
        std::lock_guard<std::mutex> lock(sendMutex_);
        if (sockFd_ >= 0) {
            close(sockFd_);
            sockFd_ = -1;
        }
    }
    running_.store(false);
}

void DisplaySession::OnCodecError(OH_AVCodec* /*codec*/, int32_t errorCode, void* userData) {
    auto* self = static_cast<DisplaySession*>(userData);
    OH_LOG_ERROR(LOG_APP, "OH_VideoDecoder 异步错误：%{public}d", errorCode);
    if (self != nullptr) {
        self->RequestKeyFrame();
    }
}

void DisplaySession::OnStreamChanged(OH_AVCodec* /*codec*/, OH_AVFormat* format, void* userData) {
    auto* self = static_cast<DisplaySession*>(userData);
    if (self == nullptr || format == nullptr) return;
    int32_t w = 0, h = 0;
    OH_AVFormat_GetIntValue(format, OH_MD_KEY_WIDTH, &w);
    OH_AVFormat_GetIntValue(format, OH_MD_KEY_HEIGHT, &h);
    if (w > 0 && h > 0) {
        std::lock_guard<std::mutex> lock(self->statsMutex_);
        self->videoWidth_ = w;
        self->videoHeight_ = h;
    }
}

void DisplaySession::OnNeedInputBuffer(OH_AVCodec* /*codec*/, uint32_t index, OH_AVBuffer* buffer, void* userData) {
    auto* self = static_cast<DisplaySession*>(userData);
    if (self == nullptr || !self->decoderActive_.load()) return;

    std::lock_guard<std::mutex> lock(self->queueMutex_);
    self->inputSlots_.push_back(AvailableInputSlot{index, buffer});
    self->queueCv_.notify_one();
}

void DisplaySession::OnNewOutputBuffer(OH_AVCodec* codec, uint32_t index, OH_AVBuffer* /*buffer*/, void* userData) {
    auto* self = static_cast<DisplaySession*>(userData);
    if (self == nullptr || codec == nullptr) return;

    // 零拷贝直接渲染到 XComponent Surface，不缓冲、不排队，延迟最低
    OH_VideoDecoder_RenderOutputBuffer(codec, index);
    self->renderedFramesWindow_.fetch_add(1);
}

std::string DisplaySession::GetStatsJson() {
    std::lock_guard<std::mutex> lock(statsMutex_);
    std::ostringstream oss;
    oss << std::fixed << std::setprecision(1);
    oss << "{"
        << "\"state\":\"" << EscapeJson(state_) << "\","
        << "\"serverName\":\"" << EscapeJson(serverName_) << "\","
        << "\"displayName\":\"" << EscapeJson(displayName_) << "\","
        << "\"encoderName\":\"" << EscapeJson(encoderName_) << "\","
        << "\"width\":" << videoWidth_ << ","
        << "\"height\":" << videoHeight_ << ","
        << "\"fps\":" << actualFps_ << ","
        << "\"bitrateMbps\":" << actualBitrateMbps_ << ","
        << "\"rttMs\":" << rttMs_ << ","
        << "\"errorMessage\":\"" << EscapeJson(errorMessage_) << "\""
        << "}";
    return oss.str();
}

} // namespace hdsp
