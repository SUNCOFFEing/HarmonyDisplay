<div align="center">
  <img src="assets/app_icon_windows.png" width="128" height="128" alt="HarmonyDisplay Icon" />
  <h1>HarmonyDisplay（鸿蒙有线副屏）</h1>
  <p><strong>将纯血鸿蒙平板（HarmonyOS 5 / 6）变成 Windows 电脑的低延迟有线 / 局域网扩展副屏</strong></p>
  <p>
    <img src="https://img.shields.io/badge/Windows-10%2F11%20(.NET%208)-0284C7?style=flat-square" alt="Windows" />
    <img src="https://img.shields.io/badge/HarmonyOS-5.0%2B%20%2F%206.0%2B%20(API%2012%2B)-0F172A?style=flat-square" alt="HarmonyOS" />
    <img src="https://img.shields.io/badge/Codec-NVENC%20%2F%20MF%20H.264%20%2B%20OH__VideoDecoder-22C55E?style=flat-square" alt="Codec" />
    <img src="https://img.shields.io/badge/License-MIT-6366F1?style=flat-square" alt="License" />
  </p>
</div>

---

## 项目简介

**HarmonyDisplay** 是一款模仿 `spacedesk` 打造的开源轻量级跨端扩展副屏方案，专为 **Windows PC + 纯血鸿蒙平板（HarmonyOS 5 / 6，如 HUAWEI MatePad 11.5''S / Pro 等）** 设计：

- **全链路硬件编解码，极致低延迟**：
  - Windows 端基于纯 `.NET 8` + 原生 COM Interop（**零第三方 NuGet 依赖**），通过 **DXGI Desktop Duplication** 采集虚拟扩展屏，自动调用 **NVIDIA NVENC / Intel QSV / AMD AMF（Windows Media Foundation 硬件 MFT）** 进行无 B 帧低延迟 H.264 编码（1920×1200 单帧编码约 6ms）。
  - 鸿蒙端基于 **ArkTS + C++17 NDK**，通过 POSIX Socket + **`OH_VideoDecoder`（硬件低延迟模式）** + `XComponent NativeWindow` 零拷贝直接渲染上屏。
- **双模式即插即用**：
  - **模式 A（USB 有线直连，推荐）**：自动通过 `hdc rport tcp:19850 tcp:19850` 建立 USB 反向隧道，平板直接连 `127.0.0.1:19850`，免配网络、延迟最低、画质最稳。
  - **模式 B（USB 网络共享 / Wi-Fi 局域网）**：内置 UDP `19851` 自动发现广播，平板打开 App 自动列出局域网/USB 共享网络中的 Windows 电脑，一键连接。
- **原生横屏 & 竖屏双模式支持**：
  - Windows 端集成开源已签名 **Virtual Display Driver (VDD)** 管理，支持一键横/竖屏旋转、自定义鸿蒙平板原生比例（如 `1840×2800`、`1200×1920`、`2800×1840`、`1920×1200`）与 DXGI 旋转像素自动校正。
  - 鸿蒙端支持四方向自由旋转、竖屏自适应控制台布局、精准最大内切比例渲染以及一键锁定竖屏/横屏。
- **纯净副屏体验**：全屏沉浸隐藏状态栏与导航条、屏幕常亮，平时零遮挡；轻点屏幕可呼出半透明悬浮状态条（FPS / 码率 / RTT / 方向锁定 / 原始比例与铺满切换 / 刷新关键帧 / 断开）。

---

## 架构总览

```text
+----------------------------------+                      +------------------------------------+
|       Windows 服务端 (.NET 8)     |                      |   HarmonyOS 5/6 平板端 (ArkTS+NDK)  |
|                                  |   模式 A (USB 有线)    |                                    |
|  [Virtual Display Driver 虚拟屏]  |  hdc rport 19850     |  [POSIX TCP 客户端 (TCP_NODELAY)]   |
|               |                  | ===================> |    - USB 连 127.0.0.1:19850        |
|  [DXGI Desktop Duplication]      |   模式 B (USB 共享 /  |    - 网络连 <PC_IP>:19850          |
|    (支持光标合成与 90°/270°校正)   |    Wi-Fi 局域网)      |                 |                  |
|               |                  | -------------------> |  [OH_VideoDecoder 硬件低延迟解码]    |
|  [Media Foundation GPU H.264]    |                      |                 |                  |
|               |                  |                      |  [XComponent NativeWindow 零拷贝]   |
|  [TCP 19850 + UDP 19851 自动发现] |                      |  [全屏沉浸 + 轻点呼出悬浮控制条]     |
+----------------------------------+                      +------------------------------------+
```

详细二进制帧协议（`HDSP` v1）与跨端对接文档请参阅：[docs/PROTOCOL.md](docs/PROTOCOL.md)。

---

## 目录结构

```text
.
├── win-server/                 # Windows 端 .NET 8 解决方案（零第三方 NuGet 依赖）
│   ├── HarmonyDisplay.sln
│   ├── HarmonyDisplay.Protocol/    # 跨端二进制协议与 H.264 Annex-B NAL 工具
│   ├── HarmonyDisplay.Core/        # VDD 管理、DXGI/GDI 采集、MF 硬件编码、TCP/UDP/hdc 引擎
│   ├── HarmonyDisplay.App/         # WPF 桌面控制台与系统托盘
│   └── HarmonyDisplay.MockClient/  # 模拟鸿蒙接收端与硬件编码基准自测工具
├── harmony-client/             # 纯血鸿蒙平板端工程（HarmonyOS 5.0+ / API 12–21，arm64-v8a）
│   └── entry/src/main/
│       ├── cpp/                    # C++17 NDK：TCP/UDP 协议 + OH_VideoDecoder 硬件解码
│       └── ets/                    # ArkTS 沉浸式全屏界面与横竖屏自适应 UI
├── scripts/
│   └── install-vdd.ps1         # 开源已签名 Virtual Display Driver 一键安装/卸载脚本
├── docs/
│   └── PROTOCOL.md             # 跨端协议规范文档
└── assets/                     # 应用图标资源
```

---

## 快速开始

### 1. 编译并运行 Windows 服务端

**环境要求**：Windows 10/11 x64，[.NET 8 SDK](https://dotnet.microsoft.com/)（或 .NET 9 SDK）。

```powershell
dotnet build win-server\HarmonyDisplay.sln -c Release
.\win-server\HarmonyDisplay.App\bin\Release\net8.0-windows\HarmonyDisplay.App.exe
```

1. **创建虚拟副屏**：在主界面点击 **“一键安装 VDD 驱动”**（开源已签名驱动，无需开启系统测试模式），完成后点击 **“刷新列表”** → **“设为扩展屏”**。
2. **配置 `hdc.exe`（USB 有线模式需要）**：从 HarmonyOS SDK / DevEco Studio 的 `toolchains` 目录复制 `hdc.exe`（及 `libusb_shared.dll`）放入 `tools/` 目录，或在界面点击 **“指定 hdc.exe”**。
3. **启动推流**：选中虚拟副屏（可点击 **“横/竖屏旋转”** 切换竖屏模式），点击 **“▶ 启动副屏服务”**。

> **HiDPI 缩放提示**：若在 11.5 寸平板上觉得字体/图标偏小，请在 Windows「设置 → 系统 → 显示」中选中副屏，将缩放调整为 `150%`（`1200×1920`）或 `200%`（`1840×2800`）。

### 2. 编译并安装鸿蒙平板端

**环境要求**：DevEco Studio 或 HarmonyOS Command Line Tools（API 12+，已测试 6.0.1 / API 21）。

- **方式一（DevEco Studio）**：直接打开 `harmony-client/` 目录，配置自动签名后连接平板点击运行。
- **方式二（命令行构建）**：
  ```bash
  cd harmony-client
  ohpm install --all
  hvigorw assembleHap --mode module -p product=default -p buildMode=release --no-daemon
  ```
  产物位于 `entry/build/default/outputs/default/entry-default-unsigned.hap`，签名后使用 `hdc install -r <signed.hap>` 安装到平板。

### 3. 连接使用

- **USB 有线直连**：平板开启“开发者选项 → USB 调试”并插线，打开“鸿蒙副屏”点击 **“⚡ USB 有线一键连接 (127.0.0.1)”**。
- **USB 共享网络 / Wi-Fi**：平板开启 USB 共享网络或连入同一局域网，在“自动发现的 Windows 电脑”列表中点击对应电脑即可连接。

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
