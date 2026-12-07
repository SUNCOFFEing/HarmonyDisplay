#include "udp_discovery.h"

#include <arpa/inet.h>
#include <chrono>
#include <cstring>
#include <hilog/log.h>
#include <netinet/in.h>
#include <sstream>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

#undef LOG_DOMAIN
#undef LOG_TAG
#define LOG_DOMAIN 0x3200
#define LOG_TAG "HDSP_UDP"

namespace hdsp {

namespace {
int64_t NowMs() {
    using namespace std::chrono;
    return duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count();
}
} // namespace

UdpDiscoveryListener::~UdpDiscoveryListener() {
    Stop();
}

bool UdpDiscoveryListener::Start(int port) {
    Stop();

    int fd = socket(AF_INET, SOCK_DGRAM, 0);
    if (fd < 0) {
        OH_LOG_ERROR(LOG_APP, "UDP socket 创建失败");
        return false;
    }

    int reuse = 1;
    setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &reuse, sizeof(reuse));
    int broadcast = 1;
    setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &broadcast, sizeof(broadcast));

    struct timeval tv{};
    tv.tv_sec = 0;
    tv.tv_usec = 400000; // 400ms 超时便于响应 Stop()
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));

    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(static_cast<uint16_t>(port));
    addr.sin_addr.s_addr = htonl(INADDR_ANY);

    if (bind(fd, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) < 0) {
        OH_LOG_ERROR(LOG_APP, "UDP 绑定端口 %{public}d 失败", port);
        close(fd);
        return false;
    }

    sockFd_ = fd;
    running_.store(true);
    worker_ = std::thread(&UdpDiscoveryListener::ListenLoop, this, port);
    OH_LOG_INFO(LOG_APP, "UDP 局域网/USB共享发现监听已启动，端口 %{public}d", port);
    return true;
}

void UdpDiscoveryListener::Stop() {
    running_.store(false);
    if (sockFd_ >= 0) {
        shutdown(sockFd_, SHUT_RDWR);
        close(sockFd_);
        sockFd_ = -1;
    }
    if (worker_.joinable()) {
        worker_.join();
    }
    std::lock_guard<std::mutex> lock(mutex_);
    hosts_.clear();
}

void UdpDiscoveryListener::ListenLoop(int /*port*/) {
    char buf[4096];
    while (running_.load()) {
        sockaddr_in sender{};
        socklen_t senderLen = sizeof(sender);
        ssize_t n = recvfrom(sockFd_, buf, sizeof(buf) - 1, 0,
                             reinterpret_cast<sockaddr*>(&sender), &senderLen);
        if (n <= 0) {
            continue;
        }
        buf[n] = '\0';
        std::string payload(buf, static_cast<size_t>(n));
        if (payload.find("HDSP_DISCOVER") == std::string::npos) {
            continue;
        }

        char ipStr[INET_ADDRSTRLEN] = {0};
        inet_ntop(AF_INET, &sender.sin_addr, ipStr, sizeof(ipStr));
        std::string sourceIp(ipStr);

        std::lock_guard<std::mutex> lock(mutex_);
        hosts_[sourceIp] = DiscoveredHost{sourceIp, payload, NowMs()};
    }
}

std::string UdpDiscoveryListener::GetDiscoveredHostsJson() {
    const int64_t now = NowMs();
    std::lock_guard<std::mutex> lock(mutex_);

    // 清理超过 6 秒未收到信标的离线主机
    for (auto it = hosts_.begin(); it != hosts_.end();) {
        if (now - it->second.lastSeenMs > 6000) {
            it = hosts_.erase(it);
        } else {
            ++it;
        }
    }

    std::ostringstream oss;
    oss << "[";
    bool first = true;
    for (const auto& kv : hosts_) {
        if (!first) oss << ",";
        first = false;
        oss << "{\"sourceIp\":\"" << kv.second.sourceIp << "\",\"beacon\":" << kv.second.rawJson << "}";
    }
    oss << "]";
    return oss.str();
}

} // namespace hdsp
