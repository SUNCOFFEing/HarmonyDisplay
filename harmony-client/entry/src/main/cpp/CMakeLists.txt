cmake_minimum_required(VERSION 3.10.2)
project(harmonydisplay)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(harmonydisplay SHARED
    napi_init.cpp
    decoder_session.cpp
    udp_discovery.cpp
)

target_link_libraries(harmonydisplay PUBLIC
    libace_napi.z.so
    libhilog_ndk.z.so
    libnative_window.so
    libnative_media_codecbase.so
    libnative_media_core.so
    libnative_media_vdec.so
)
