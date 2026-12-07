#include <cstdint>
#include <cstdlib>
#include <string>

#include "napi/native_api.h"
#include "decoder_session.h"
#include "udp_discovery.h"

namespace {

hdsp::DisplaySession g_session;
hdsp::UdpDiscoveryListener g_discovery;

std::string GetStringArg(napi_env env, napi_value val) {
    size_t len = 0;
    napi_get_value_string_utf8(env, val, nullptr, 0, &len);
    std::string out(len, '\0');
    if (len > 0) {
        napi_get_value_string_utf8(env, val, out.data(), len + 1, &len);
    }
    return out;
}

napi_value StartStream(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4] = {nullptr};
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);

    napi_value result = nullptr;
    if (argc < 4) {
        napi_get_boolean(env, false, &result);
        return result;
    }

    std::string host = GetStringArg(env, args[0]);
    int32_t port = hdsp::kDefaultTcpPort;
    napi_get_value_int32(env, args[1], &port);
    std::string surfaceIdStr = GetStringArg(env, args[2]);
    std::string clientName = GetStringArg(env, args[3]);

    uint64_t surfaceId = std::strtoull(surfaceIdStr.c_str(), nullptr, 10);
    bool ok = g_session.Start(host, port, surfaceId, clientName);
    napi_get_boolean(env, ok, &result);
    return result;
}

napi_value StopStream(napi_env env, napi_callback_info /*info*/) {
    g_session.Stop();
    napi_value undef = nullptr;
    napi_get_undefined(env, &undef);
    return undef;
}

napi_value RequestKeyFrame(napi_env env, napi_callback_info /*info*/) {
    g_session.RequestKeyFrame();
    napi_value undef = nullptr;
    napi_get_undefined(env, &undef);
    return undef;
}

napi_value GetStatsJson(napi_env env, napi_callback_info /*info*/) {
    std::string json = g_session.GetStatsJson();
    napi_value out = nullptr;
    napi_create_string_utf8(env, json.c_str(), json.size(), &out);
    return out;
}

napi_value StartDiscovery(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1] = {nullptr};
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);

    int32_t port = hdsp::kDefaultDiscoveryPort;
    if (argc >= 1) {
        napi_get_value_int32(env, args[0], &port);
    }

    bool ok = g_discovery.Start(port);
    napi_value result = nullptr;
    napi_get_boolean(env, ok, &result);
    return result;
}

napi_value StopDiscovery(napi_env env, napi_callback_info /*info*/) {
    g_discovery.Stop();
    napi_value undef = nullptr;
    napi_get_undefined(env, &undef);
    return undef;
}

napi_value GetDiscoveredHostsJson(napi_env env, napi_callback_info /*info*/) {
    std::string json = g_discovery.GetDiscoveredHostsJson();
    napi_value out = nullptr;
    napi_create_string_utf8(env, json.c_str(), json.size(), &out);
    return out;
}

} // namespace

EXTERN_C_START
static napi_value Init(napi_env env, napi_value exports) {
    napi_property_descriptor desc[] = {
        {"startStream", nullptr, StartStream, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"stopStream", nullptr, StopStream, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"requestKeyFrame", nullptr, RequestKeyFrame, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"getStatsJson", nullptr, GetStatsJson, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"startDiscovery", nullptr, StartDiscovery, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"stopDiscovery", nullptr, StopDiscovery, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"getDiscoveredHostsJson", nullptr, GetDiscoveredHostsJson, nullptr, nullptr, nullptr, napi_default, nullptr}
    };
    napi_define_properties(env, exports, sizeof(desc) / sizeof(desc[0]), desc);
    return exports;
}
EXTERN_C_END

static napi_module demoModule = {
    .nm_version = 1,
    .nm_flags = 0,
    .nm_filename = nullptr,
    .nm_register_func = Init,
    .nm_modname = "harmonydisplay",
    .nm_priv = nullptr,
    .reserved = {0},
};

extern "C" __attribute__((constructor)) void RegisterHarmonyDisplayModule(void) {
    napi_module_register(&demoModule);
}
