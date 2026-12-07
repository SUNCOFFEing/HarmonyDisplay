<div align="center">
  <img src="assets/app_icon_windows.png" width="128" height="128" alt="HarmonyDisplay 图标" />
  <h1>HarmonyDisplay · 鸿蒙有线副屏</h1>
  <p><strong>把你的纯血鸿蒙平板（HarmonyOS 5 / 6）变成 Windows 电脑的低延迟有线 / 局域网扩展副屏</strong></p>
  <p>
    <img src="https://img.shields.io/badge/Windows-10%2F11%20(.NET%208)-0284C7?style=flat-square" alt="Windows" />
    <img src="https://img.shields.io/badge/HarmonyOS-5.0%2B%20%2F%206.0%2B%20(API%2012%2B)-0F172A?style=flat-square" alt="HarmonyOS" />
    <img src="https://img.shields.io/badge/硬件加速-NVENC%20%2F%20MF%20H.264%20%2B%20OH__VideoDecoder-22C55E?style=flat-square" alt="Codec" />
    <img src="https://img.shields.io/badge/License-MIT-6366F1?style=flat-square" alt="License" />
  </p>
</div>

---

## ✨ 项目简介

**HarmonyDisplay** 是一款模仿 `spacedesk` 打造的开源跨端扩展副屏工具，专为 **Windows 电脑 + 纯血鸿蒙平板（HarmonyOS 5 / 6，已在 HUAWEI MatePad 11.5''S 真机实测通过）** 设计。

如果你手头有一台纯血鸿蒙平板，希望通过一根 USB 数据线（或局域网）把它变成电脑的第二块真正独立扩展屏幕，用于看代码、查文档、放聊天窗口或竖屏阅读，这个项目提供从 **Windows 虚拟副屏 → GPU 硬件编码 → USB 隧道传输 → 鸿蒙硬件低延迟解码渲染** 的完整闭环。

### 核心特性

- **⚡ 全链路硬件编解码，超低延迟**
  - **Windows 端**：纯 `.NET 8` + 原生 Win32 / COM Interop，**零第三方 NuGet 依赖**。采用 **DXGI Desktop Duplication** 采集虚拟副屏并合成鼠标光标，自动启用 **NVIDIA NVENC / Intel QSV / AMD AMF（Media Foundation 硬件 MFT）** 无 B 帧低延迟 H.264 编码（RTX 4060 实测 `1920×1200` 平均 `6.5 ms/帧`）。
  - **鸿蒙平板端**：**ArkTS + C++17 NDK** 原生架构，POSIX TCP Socket + **`OH_VideoDecoder`（硬件低延迟模式）** + `XComponent NativeWindow` 零拷贝直出上屏。
- **🔌 USB 有线 + 网络直连双模式**
  - **模式 A（USB 有线，推荐）**：自动检测 USB 接入的鸿蒙设备并建立 `hdc rport tcp:19850 tcp:19850` 反向隧道，平板直接连 `127.0.0.1:19850`，不占 Wi-Fi 带宽、延迟最低。
  - **模式 B（USB 网络共享 / Wi-Fi 局域网）**：内置 UDP `19851` 自动发现广播，平板打开 App 自动列出局域网或 USB 共享网络中的 Windows 电脑，点击即连。
- **📱 原生横屏 & 竖屏满屏副屏**
  - 集成开源已签名 **Virtual Display Driver (VDD)** 一键安装与管理（免开 Windows 测试签名模式），支持一键 **横/竖屏旋转** 及常用鸿蒙平板比例预设（如 `1840×2800`、`1200×1920`、`2800×1840`、`1920×1200`）。
  - 支持 DXGI `90° / 180° / 270°` 旋转像素自动校正，鸿蒙端自动适配竖屏/横屏布局并精准计算最大内切满屏比例。
- **🖥️ 纯净副屏与防息屏体验**
  - 全屏沉浸隐藏状态栏与导航条，**全生命周期防息屏常亮加固**（`loadContent` / `onForeground` / `windowStageEvent` / 推流定时保活），长时间挂副屏不息屏。
  - 正常显示时零 UI 遮挡；轻点屏幕呼出半透明悬浮控制条（查看实时 FPS / 码率 / RTT、锁定竖屏/横屏/自动旋转、原始比例与铺满切换、刷新关键帧、断开）。

---

## 🏗️ 技术架构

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
|  [TCP 19850 + UDP 19851 自动发现] |                      |  [全屏沉浸 + 常亮不息屏 + 方向锁定]   |
+----------------------------------+                      +------------------------------------+
```

跨端自定义二进制协议（`HDSP` v1）详见：[docs/PROTOCOL.md](docs/PROTOCOL.md)。

---

## 📁 目录结构

```text
HarmonyDisplay/
├── win-server/                      # Windows 服务端（.NET 8，零第三方 NuGet 依赖）
│   ├── HarmonyDisplay.sln
│   ├── HarmonyDisplay.Protocol/     # 二进制帧协议与 H.264 Annex-B NAL 工具
│   ├── HarmonyDisplay.Core/         # VDD 管理、DXGI/GDI 采集、MF 硬件编码、TCP/UDP/hdc 引擎
│   ├── HarmonyDisplay.App/          # WPF 桌面控制台与系统托盘
│   └── HarmonyDisplay.MockClient/   # 模拟鸿蒙接收端与硬件编码基准自测工具
├── harmony-client/                  # 纯血鸿蒙平板端（HarmonyOS 5.0+ / API 12+，arm64-v8a）
│   └── entry/src/main/
│       ├── cpp/                     # C++17 NDK：TCP/UDP 协议 + OH_VideoDecoder 硬件解码
│       └── ets/                     # ArkTS 沉浸式全屏界面、横竖屏自适应与防息屏常亮
├── scripts/
│   └── install-vdd.ps1              # 开源已签名 Virtual Display Driver 一键安装/卸载脚本
├── docs/
│   └── PROTOCOL.md                  # 跨端协议规范文档
└── assets/                          # 双端应用图标资源
```

---

## 🚀 快速上手

### 1. 编译与运行 Windows 服务端

**环境要求**：Windows 10 / 11 x64，[.NET 8 SDK](https://dotnet.microsoft.com/)（或更高版本）。

```powershell
dotnet build win-server\HarmonyDisplay.sln -c Release
.\win-server\HarmonyDisplay.App\bin\Release\net8.0-windows\HarmonyDisplay.App.exe
```

1. **安装虚拟副屏**：点击界面中的 **“一键安装 VDD 驱动”**（使用开源已签名驱动，无需开启测试模式），完成后点击 **“刷新列表”** → **“设为扩展屏”**。
2. **配置 `hdc.exe`（USB 有线直连需要）**：将 HarmonyOS SDK 中的 `hdc.exe` 和 `libusb_shared.dll` 放入 `tools/` 目录，或在界面点击 **“指定 hdc.exe”**。
3. **启动推流**：选中虚拟副屏（竖放平板可点 **“横/竖屏旋转”**），点击 **“▶ 启动副屏服务”**。

### 2. 编译与安装鸿蒙平板端

**环境要求**：DevEco Studio 或 HarmonyOS Command Line Tools（API 12+）。

- **方式一（DevEco Studio）**：打开 `harmony-client/`，配置自动签名后连接平板直接运行安装。
- **方式二（命令行编译）**：
  ```bash
  cd harmony-client
  ohpm install --all
  hvigorw assembleHap --mode module -p product=default -p buildMode=release --no-daemon
  ```
  使用自己的调试证书签名 `entry/build/default/outputs/default/entry-default-unsigned.hap` 后，通过 `hdc install -r <signed.hap>` 安装到平板。

### 3. 连接使用

- **USB 有线模式**：平板开启“开发者选项 → USB 调试”并用数据线连电脑，打开 **“鸿蒙副屏”** 点击 **“⚡ USB 有线一键连接 (127.0.0.1)”**。
- **局域网 / USB 共享网络模式**：平板开启“USB 共享网络”或连入同一 Wi-Fi，在右侧“自动发现的 Windows 电脑”中点击电脑即可连接。

---

## 💡 常见问题

- **副屏里的文字和图标太小怎么办？**
  平板屏幕尺寸较小但分辨率很高，Windows 默认给新副屏分配 `100%` 缩放。打开 Windows **「设置 → 系统 → 显示」**，选中副屏后将缩放调至 **`150%`**（`1200×1920`）或 **`200%`**（`1840×2800`）即可获得与主屏一致的清晰观感。
- **支持触控反控或音频转发吗？**
  当前版本专注于做**极致轻量、稳定、低延迟的纯净扩展副屏**，暂未加入触控与音频转发，欢迎提 Issue 或 PR 一起扩展！

---

## 📄 开源协议

本项目基于 [MIT License](LICENSE) 开源。
