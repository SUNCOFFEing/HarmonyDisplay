#pragma once

#include <atomic>
#include <mutex>
#include <string>
#include <thread>
#include <unordered_map>

namespace hdsp {

struct DiscoveredHost {
    std::string sourceIp;
    std::string rawJson;
    int64_t lastSeenMs;
};

class UdpDiscoveryListener {
public:
    UdpDiscoveryListener() = default;
    ~UdpDiscoveryListener();

    bool Start(int port);
    void Stop();
    std::string GetDiscoveredHostsJson();

private:
    void ListenLoop(int port);

    std::atomic<bool> running_{false};
    int sockFd_{-1};
    std::thread worker_;
    std::mutex mutex_;
    std::unordered_map<std::string, DiscoveredHost> hosts_;
};

} // namespace hdsp
