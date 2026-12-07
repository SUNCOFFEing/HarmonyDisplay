# HarmonyDisplay 跨端副屏协议规范（v1）与鸿蒙端对接指南

本文档定义 Windows 服务端（`HarmonyDisplay`）与 HarmonyOS 5 / NEXT 平板客户端之间的通信协议、视频编码格式及双模式连接链路，供后续在 `minipc` 上开发鸿蒙客户端时直接对接。

---

## 1. 架构与双模式传输通道

Windows 端作为统一服务端，仅需维护一套 TCP 协议，即可无缝同时支持 **USB 有线直连（`hdc` 隧道）** 与 **USB 网络共享 / Wi-Fi 局域网直连**：

```text
+------------------------------+                     +--------------------------------+
|       Windows 服务端          |                     |   HarmonyOS 5 / NEXT 平板端     |
|                              |                     |                                |
|  [VDD 虚拟副屏]               |   模式 A (USB有线)   |  [TCP Socket 客户端]            |
|        |                     |  hdc rport 19850    |   - USB模式连 127.0.0.1:19850  |
|  [DXGI 桌面复制采集]          | ==================> |   - 网络模式连 <PC_IP>:19850    |
|        |                     |   模式 B (USB共享/   |        |                       |
|  [MF/NVENC 硬件 H.264 编码]   |    Wi-Fi 局域网)     |  [OH_VideoDecoder 硬件解码]     |
|        |                     | ------------------> |        |                       |
|  [TCP 19850 + UDP 19851 广播] |                     |  [XComponent Surface 直接渲染]  |
+------------------------------+                     +--------------------------------+
```

### 模式 A：USB 有线直连（推荐，基于 `hdc rport`）
1. 平板开启“开发者选项 -> USB 调试”，通过 USB 数据线接入 Windows 电脑。
2. Windows 端 `HdcTunnelManager` 自动轮询 `hdc list targets`，发现设备后自动执行：
   ```bash
   hdc -t <device_id> rport tcp:19850 tcp:19850
   ```
3. 鸿蒙平板客户端无需输入任何 IP，直接 TCP 连接 **`127.0.0.1:19850`**，数据全程走 USB 高速线缆，延迟最低、不受路由器干扰。

### 模式 B：USB 网络共享（RNDIS/NCM）或 Wi-Fi 局域网
1. 平板插入 USB 后开启“设置 -> 移动网络 -> 个人热点 -> 更多共享设置 -> USB 共享网络”（免开开发者选项），或与电脑处于同一 Wi-Fi 局域网。
2. Windows 端每秒向局域网/USB 虚拟网卡发送 **UDP 广播信标（端口 `19851`）**，Payload 为 UTF-8 JSON：
   ```json
   {
     "magic": "HDSP_DISCOVER",
     "version": 1,
     "hostName": "DESKTOP-WIN11",
     "tcpPort": 19850,
     "addresses": ["192.168.42.129", "192.168.31.100"],
     "width": 1920,
     "height": 1200,
     "fps": 60,
     "displayName": "\\\\.\\DISPLAY2"
   }
   ```
3. 鸿蒙平板端监听 UDP `19851` 即可自动列出可连接的电脑，点击即可发起 TCP 连接 `<PC_IP>:19850`（也支持手动输入 IP）。

---

## 2. 二进制封包格式（TCP 端口 `19850`）

所有整数字段均采用 **小端序（Little-Endian）**，建议客户端与服务端均开启 `TCP_NODELAY = 1`。

### 2.1 固定 16 字节包头

| 偏移 (Byte) | 长度 (Byte) | 类型 | 字段名 | 说明 |
| :--- | :--- | :--- | :--- | :--- |
| `0` | `4` | `byte[4]` | `Magic` | 固定 ASCII `"HDSP"` (`0x48 0x44 0x53 0x50`) |
| `4` | `1` | `uint8` | `Version` | 协议版本，当前为 `1` |
| `5` | `1` | `uint8` | `Type` | 消息类型，见 2.2 节 |
| `6` | `2` | `uint16` | `Flags` | 标志位（见 2.3 节） |
| `8` | `4` | `uint32` | `PayloadLength` | 后续负载字节长度（最大 `16 * 1024 * 1024`） |
| `12` | `4` | `uint32` | `Sequence` | 递增包序号 |
| `16` | `PayloadLength` | `byte[]` | `Payload` | 消息负载 |

### 2.2 消息类型 (`Type`)

| 值 | 名称 | 方向 | Payload 格式与说明 |
| :--- | :--- | :--- | :--- |
| `0x01` | `ClientHello` | 平板 → PC | UTF-8 JSON：客户端信息与期望分辨率/刷新率 |
| `0x02` | `ServerWelcome` | PC → 平板 | UTF-8 JSON：服务端实际协商好的推流参数 |
| `0x03` | `VideoConfig` | PC → 平板 | H.264 Annex-B 编解码参数集（SPS + PPS 字节流） |
| `0x04` | `VideoFrame` | PC → 平板 | 前 8 字节 `int64 TimestampUs` + H.264 Annex-B 帧数据 |
| `0x05` | `Ping` | 双向 | 8 字节 `int64 TimestampUs` |
| `0x06` | `Pong` | 双向 | 8 字节 `int64 TimestampUs`（原样回传） |
| `0x07` | `RequestKeyFrame` | 平板 → PC | 空负载（0 字节），请求立即发送带 SPS/PPS 的 IDR 关键帧 |
| `0x08` | `StreamConfigChanged` | PC → 平板 | UTF-8 JSON：副屏分辨率、刷新率或编码器变更通知 |
| `0x09` | `Disconnect` | 双向 | 可选 UTF-8 断开原因文本 |

### 2.3 标志位 (`Flags`)

| 位掩码 | 含义 |
| :--- | :--- |
| `0x0001` | `IsKeyFrame`：当前 `VideoFrame` 为 H.264 IDR 关键帧 |
| `0x0002` | `ContainsCodecConfig`：当前 `VideoFrame` 开头已内联 SPS/PPS NAL 单元 |

---

## 3. 握手与推流交互时序

1. **建立连接**：平板 TCP 连接至 `127.0.0.1:19850`（USB 模式）或 `<PC_IP>:19850`（网络模式）。
2. **客户端发送 `ClientHello (0x01)`**：
   ```json
   {
     "clientName": "HUAWEI MatePad",
     "clientVersion": "1.0.0",
     "preferredWidth": 2560,
     "preferredHeight": 1600,
     "preferredFps": 60,
     "supportedCodecs": ["h264"]
   }
   ```
3. **服务端回复 `ServerWelcome (0x02)`**：
   ```json
   {
     "serverName": "DESKTOP-WIN11",
     "serverVersion": "1.0.0",
     "codec": "h264",
     "width": 1920,
     "height": 1200,
     "fps": 60,
     "bitrateBps": 25000000,
     "displayName": "\\\\.\\DISPLAY2",
     "encoderName": "NVIDIA H.264 Encoder MFT (Hardware)"
   }
   ```
4. **服务端发送 `VideoConfig (0x03)`**（可选但优先发送）：包含 H.264 SPS + PPS（Annex-B 起始码 `00 00 00 01`）。
5. **服务端持续推送 `VideoFrame (0x04)`**：
   - 第 1 帧必定是带 SPS/PPS 的 IDR 关键帧（`Flags = 0x0003`）。
   - 全程关闭 B 帧（`NumBFrames = 0`），解码顺序即显示顺序，无重排缓冲延迟。
   - 当画面无变化时服务端降低发包频率节省功耗，同时保持每 2 秒心跳保活。
6. **异常恢复**：若平板侧锁屏/旋转/切回前台重建 Surface，发送 `RequestKeyFrame (0x07)`，服务端会在下一帧立即输出完整 SPS+PPS+IDR 帧。

---

## 4. 后续在 `minipc` 上开发鸿蒙客户端的关键要点

后续在 `minipc`（HarmonyOS 5 / NEXT，ArkTS + C++ NDK）落地平板端时，核心仅需 3 个模块：
1. **UI 与渲染容器（ArkTS）**：全屏常亮（`window.setWindowKeepScreenOn(true)`）、隐藏状态栏导航条（沉浸式全屏），放置 `XComponent`（`type: XComponentType.SURFACE`）并将 `OHNativeWindow*` 传递给 C++ NDK 层。
2. **网络接收线程（C++ POSIX Socket）**：连接 `127.0.0.1:19850`（或局域网 IP），开启 `TCP_NODELAY`，按 16 字节包头循环读包并做简单状态机握手。
3. **硬件低延迟解码渲染（C++ AVCodec Kit）**：
   - 使用 `OH_VideoDecoder_CreateByMime(OH_AVCODEC_MIMETYPE_VIDEO_AVC)` 创建硬件 H.264 解码器；
   - 绑定 `OH_VideoDecoder_SetSurface(decoder, nativeWindow)` 直接零拷贝渲染到 `XComponent`；
   - 收到 `VideoConfig (0x03)` 写入 `AVCODEC_BUFFER_FLAGS_CODEC_DATA`；收到 `VideoFrame (0x04)` 按帧写入输入 Buffer 并立即在输出回调中调用 `OH_VideoDecoder_RenderOutputBuffer(decoder, index)` 立刻上屏（不堆积帧队列，保证最低延迟）。
