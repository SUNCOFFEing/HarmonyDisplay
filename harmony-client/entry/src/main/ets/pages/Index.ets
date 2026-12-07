import nativeDisplay from 'libharmonydisplay.so';
import { deviceInfo } from '@kit.BasicServicesKit';
import { window } from '@kit.ArkUI';

interface StreamStats {
  state: string;
  serverName: string;
  displayName: string;
  encoderName: string;
  width: number;
  height: number;
  fps: number;
  bitrateMbps: number;
  rttMs: number;
  errorMessage: string;
}

interface DiscoveryBeacon {
  magic: string;
  version: number;
  hostName: string;
  tcpPort: number;
  addresses: string[];
  width: number;
  height: number;
  fps: number;
  displayName: string;
}

interface DiscoveredEntry {
  sourceIp: string;
  beacon: DiscoveryBeacon;
}

@Entry
@Component
struct Index {
  private xComponentController: XComponentController = new XComponentController();
  private surfaceId: string = '';
  private pollTimer: number = -1;
  private hudHideTimer: number = -1;
  private keepAliveCounter: number = 0;

  @State isStreaming: boolean = false;
  @State isConnecting: boolean = false;
  @State showHud: boolean = false;
  @State fillScreen: boolean = false;

  // 窗口尺寸与方向状态（支持竖屏/横屏自适应与一键锁定）
  @State containerWidth: number = 0;
  @State containerHeight: number = 0;
  @State isPortrait: boolean = true;
  // 0 = 跟随传感器自动旋转, 1 = 锁定竖屏, 2 = 锁定横屏
  @State orientationLockMode: number = 0;

  @State manualHost: string = '192.168.31.100';
  @State manualPort: string = '19850';
  @State activeEndpoint: string = '';
  @State statusTip: string = '请先在 Windows 端启动 HarmonyDisplay 副屏服务';
  @State errorTip: string = '';

  @State serverName: string = '';
  @State displayName: string = '';
  @State encoderName: string = '';
  @State videoWidth: number = 1840;
  @State videoHeight: number = 2800;
  @State actualFps: number = 0;
  @State actualBitrateMbps: number = 0;
  @State rttMs: number = 0;
  @State discoveredHosts: DiscoveredEntry[] = [];

  aboutToAppear(): void {
    this.ensureKeepScreenOn();
    nativeDisplay.startDiscovery(19851);
    this.pollTimer = setInterval(() => {
      this.refreshStatus();
    }, 500);
  }

  onPageShow(): void {
    this.ensureKeepScreenOn();
  }

  private ensureKeepScreenOn(): void {
    const win = AppStorage.get<window.Window>('mainWindow');
    if (win) {
      win.setWindowKeepScreenOn(true).catch(() => {});
    } else {
      window.getLastWindow(getContext(this)).then((lastWin) => {
        AppStorage.setOrCreate<window.Window>('mainWindow', lastWin);
        lastWin.setWindowKeepScreenOn(true).catch(() => {});
      }).catch(() => {});
    }
  }

  aboutToDisappear(): void {
    if (this.pollTimer !== -1) {
      clearInterval(this.pollTimer);
      this.pollTimer = -1;
    }
    this.clearHudTimer();
    nativeDisplay.stopStream();
    nativeDisplay.stopDiscovery();
  }

  private clearHudTimer(): void {
    if (this.hudHideTimer !== -1) {
      clearTimeout(this.hudHideTimer);
      this.hudHideTimer = -1;
    }
  }

  private scheduleHudAutoHide(): void {
    this.clearHudTimer();
    this.hudHideTimer = setTimeout(() => {
      this.showHud = false;
    }, 3500);
  }

  private getClientDeviceName(): string {
    const market = deviceInfo.marketName;
    if (market && market.length > 0) {
      return market;
    }
    return 'HarmonyOS Tablet';
  }

  private cycleOrientationLock(): void {
    this.orientationLockMode = (this.orientationLockMode + 1) % 3;
    const win = AppStorage.get<window.Window>('mainWindow');
    if (win) {
      let pref: window.Orientation = window.Orientation.AUTO_ROTATION;
      if (this.orientationLockMode === 1) {
        pref = window.Orientation.PORTRAIT;
      } else if (this.orientationLockMode === 2) {
        pref = window.Orientation.LANDSCAPE;
      }
      win.setPreferredOrientation(pref).catch(() => {});
    }
    if (this.isStreaming) {
      this.scheduleHudAutoHide();
    }
  }

  private getOrientationLabel(): string {
    if (this.orientationLockMode === 1) return '方向：锁定竖屏';
    if (this.orientationLockMode === 2) return '方向：锁定横屏';
    return '方向：自动旋转';
  }

  private connectTo(host: string, port: number, modeLabel: string): void {
    if (!this.surfaceId || this.surfaceId.length === 0) {
      this.errorTip = '渲染表面尚未就绪，请稍后重试';
      return;
    }

    const cleanHost = host.trim();
    if (cleanHost.length === 0) {
      this.errorTip = '请输入有效的电脑 IP 地址';
      return;
    }

    this.errorTip = '';
    this.isConnecting = true;
    this.isStreaming = false;
    this.activeEndpoint = `${modeLabel} · ${cleanHost}:${port}`;
    this.statusTip = `正在连接 ${cleanHost}:${port} ...`;

    nativeDisplay.startStream(cleanHost, port, this.surfaceId, this.getClientDeviceName());
  }

  private disconnect(): void {
    nativeDisplay.stopStream();
    this.isStreaming = false;
    this.isConnecting = false;
    this.showHud = false;
    this.clearHudTimer();
    this.statusTip = '已断开连接';
  }

  private refreshStatus(): void {
    try {
      const statsStr = nativeDisplay.getStatsJson();
      const stats = JSON.parse(statsStr) as StreamStats;

      if (stats.state === 'connected') {
        if (!this.isStreaming) {
          this.isStreaming = true;
          this.isConnecting = false;
          this.showHud = true;
          this.ensureKeepScreenOn();
          this.scheduleHudAutoHide();
        }
        // 运行期间每 20 秒重申一次常亮，防止通知栏下拉或系统电源策略重置
        this.keepAliveCounter++;
        if (this.keepAliveCounter >= 40) {
          this.keepAliveCounter = 0;
          this.ensureKeepScreenOn();
        }
        this.errorTip = '';
        this.serverName = stats.serverName;
        this.displayName = stats.displayName;
        this.encoderName = stats.encoderName;
        if (stats.width > 0 && stats.height > 0) {
          this.videoWidth = stats.width;
          this.videoHeight = stats.height;
        }
        this.actualFps = stats.fps;
        this.actualBitrateMbps = stats.bitrateMbps;
        this.rttMs = stats.rttMs;
      } else if (stats.state === 'connecting') {
        this.isConnecting = true;
      } else if (stats.state === 'error') {
        this.isStreaming = false;
        this.isConnecting = false;
        this.showHud = false;
        this.errorTip = stats.errorMessage || '连接失败或已断开';
        this.statusTip = '等待重新连接';
      } else {
        if (this.isStreaming || this.isConnecting) {
          this.isStreaming = false;
          this.isConnecting = false;
        }
      }
    } catch (_e) {
      // 忽略单次解析异常
    }

    if (!this.isStreaming) {
      try {
        const listStr = nativeDisplay.getDiscoveredHostsJson();
        const hosts = JSON.parse(listStr) as DiscoveredEntry[];
        this.discoveredHosts = hosts;
      } catch (_e) {
        // 忽略
      }
    }
  }

  // 根据容器真实宽高与视频分辨率精准计算最大内切矩形，兼容竖屏与横屏任意组合
  private computeRenderWidth(): Length {
    if (this.fillScreen || this.containerWidth <= 0 || this.containerHeight <= 0 || this.videoWidth <= 0 || this.videoHeight <= 0) {
      return '100%';
    }
    const containerRatio = this.containerWidth / this.containerHeight;
    const videoRatio = this.videoWidth / this.videoHeight;
    if (videoRatio > containerRatio) {
      return this.containerWidth;
    }
    return this.containerHeight * videoRatio;
  }

  private computeRenderHeight(): Length {
    if (this.fillScreen || this.containerWidth <= 0 || this.containerHeight <= 0 || this.videoWidth <= 0 || this.videoHeight <= 0) {
      return '100%';
    }
    const containerRatio = this.containerWidth / this.containerHeight;
    const videoRatio = this.videoWidth / this.videoHeight;
    if (videoRatio > containerRatio) {
      return this.containerWidth / videoRatio;
    }
    return this.containerHeight;
  }

  @Builder
  private UsbAndManualSection() {
    Column({ space: 16 }) {
      // USB 有线直连主卡片
      Column({ space: 10 }) {
        Text('模式 A · USB 有线直连（推荐）')
          .fontSize(17)
          .fontWeight(FontWeight.Bold)
          .fontColor('#38BDF8')
        Text('插上数据线并在电脑端启动 HarmonyDisplay（选择虚拟副屏，支持竖屏旋转与 1840×2800 竖屏原生比例），延迟最低、画质最锐利。')
          .fontSize(13)
          .fontColor('#CBD5E1')
          .lineHeight(20)

        Button(this.isConnecting ? '正在建立有线连接...' : '⚡ USB 有线一键连接 (127.0.0.1)')
          .width('100%')
          .height(50)
          .fontSize(16)
          .fontWeight(FontWeight.Bold)
          .backgroundColor('#0284C7')
          .fontColor('#FFFFFF')
          .borderRadius(10)
          .enabled(!this.isConnecting)
          .onClick(() => {
            const p = parseInt(this.manualPort) || 19850;
            this.connectTo('127.0.0.1', p, 'USB 有线');
          })
      }
      .width('100%')
      .padding(18)
      .backgroundColor('#1E293B')
      .border({ width: 1, color: '#334155' })
      .borderRadius(12)
      .alignItems(HorizontalAlign.Start)

      // 手动输入 IP 连接卡片
      Column({ space: 10 }) {
        Text('手动指定电脑 IP（USB 共享网络 / Wi-Fi）')
          .fontSize(15)
          .fontWeight(FontWeight.Medium)
          .fontColor('#F8FAFC')

        Row({ space: 10 }) {
          TextInput({ text: this.manualHost, placeholder: '电脑 IP，如 192.168.31.100' })
            .layoutWeight(3)
            .height(42)
            .backgroundColor('#0B1220')
            .fontColor('#F8FAFC')
            .placeholderColor('#64748B')
            .borderRadius(8)
            .onChange((val: string) => {
              this.manualHost = val;
            })

          TextInput({ text: this.manualPort, placeholder: '19850' })
            .layoutWeight(1)
            .height(42)
            .type(InputType.Number)
            .backgroundColor('#0B1220')
            .fontColor('#F8FAFC')
            .borderRadius(8)
            .onChange((val: string) => {
              this.manualPort = val;
            })

          Button('连接')
            .height(42)
            .padding({ left: 18, right: 18 })
            .backgroundColor('#334155')
            .fontColor('#F8FAFC')
            .borderRadius(8)
            .enabled(!this.isConnecting)
            .onClick(() => {
              const p = parseInt(this.manualPort) || 19850;
              this.connectTo(this.manualHost, p, '网络直连');
            })
        }
        .width('100%')
      }
      .width('100%')
      .padding(18)
      .backgroundColor('#1E293B')
      .border({ width: 1, color: '#334155' })
      .borderRadius(12)
      .alignItems(HorizontalAlign.Start)
    }
    .width('100%')
  }

  @Builder
  private DiscoverySection() {
    Column({ space: 12 }) {
      Row() {
        Text('模式 B · 自动发现的 Windows 电脑')
          .fontSize(16)
          .fontWeight(FontWeight.Bold)
          .fontColor('#F8FAFC')
        Blank()
        Text(`UDP 19851 · ${this.discoveredHosts.length} 台`)
          .fontSize(12)
          .fontColor('#38BDF8')
      }
      .width('100%')

      if (this.discoveredHosts.length === 0) {
        Column({ space: 8 }) {
          Text('正在监听局域网与 USB 共享网络...')
            .fontSize(14)
            .fontColor('#94A3B8')
          Text('开启电脑端 HarmonyDisplay 服务，且平板开启“USB 共享网络”或连入同一 Wi-Fi 后，电脑会自动出现在这里。')
            .fontSize(12)
            .fontColor('#64748B')
            .textAlign(TextAlign.Center)
            .lineHeight(18)
        }
        .width('100%')
        .padding({ top: 28, bottom: 28, left: 12, right: 12 })
        .justifyContent(FlexAlign.Center)
      } else {
        Column({ space: 10 }) {
          ForEach(this.discoveredHosts, (item: DiscoveredEntry) => {
            Row() {
              Column({ space: 4 }) {
                Text(item.beacon.hostName || 'Windows PC')
                  .fontSize(15)
                  .fontWeight(FontWeight.Bold)
                  .fontColor('#F8FAFC')
                Text(`${item.sourceIp}:${item.beacon.tcpPort} · ${item.beacon.width}×${item.beacon.height} @ ${item.beacon.fps}Hz`)
                  .fontSize(12)
                  .fontColor('#94A3B8')
              }
              .alignItems(HorizontalAlign.Start)

              Blank()

              Button('点击连接')
                .height(34)
                .fontSize(13)
                .backgroundColor('#16A34A')
                .fontColor('#FFFFFF')
                .borderRadius(8)
                .enabled(!this.isConnecting)
                .onClick(() => {
                  this.connectTo(item.sourceIp, item.beacon.tcpPort || 19850, '自动发现');
                })
            }
            .width('100%')
            .padding(14)
            .backgroundColor('#0B1220')
            .border({ width: 1, color: '#334155' })
            .borderRadius(10)
          }, (item: DiscoveredEntry) => item.sourceIp)
        }
        .width('100%')
      }

      if (this.isConnecting) {
        Button('取消连接')
          .width('100%')
          .height(38)
          .backgroundColor('#475569')
          .fontColor('#F8FAFC')
          .onClick(() => {
            this.disconnect();
          })
      }
    }
    .width('100%')
    .padding(18)
    .backgroundColor('#1E293B')
    .border({ width: 1, color: '#334155' })
    .borderRadius(12)
    .alignItems(HorizontalAlign.Start)
  }

  build() {
    Stack({ alignContent: Alignment.Center }) {
      // 底层常驻全黑渲染画布（精准内切缩放，竖屏/横屏均零裁切零拉伸）
      Stack({ alignContent: Alignment.Center }) {
        XComponent({
          type: XComponentType.SURFACE,
          controller: this.xComponentController
        })
          .onLoad(() => {
            this.surfaceId = this.xComponentController.getXComponentSurfaceId();
          })
          .width(this.computeRenderWidth())
          .height(this.computeRenderHeight())
      }
      .width('100%')
      .height('100%')
      .backgroundColor('#000000')
      .onClick(() => {
        if (this.isStreaming) {
          this.showHud = !this.showHud;
          if (this.showHud) {
            this.scheduleHudAutoHide();
          } else {
            this.clearHudTimer();
          }
        }
      })

      // 副屏运行中：轻点屏幕呼出的半透明顶部悬浮控制条（竖屏自动分两行不拥挤）
      if (this.isStreaming && this.showHud) {
        Column() {
          Column({ space: 10 }) {
            Row() {
              Column({ space: 2 }) {
                Text(`${this.serverName || 'Windows PC'} · ${this.videoWidth}×${this.videoHeight}`)
                  .fontSize(15)
                  .fontWeight(FontWeight.Bold)
                  .fontColor('#F8FAFC')
                Text(`${this.actualFps.toFixed(1)} FPS · ${this.actualBitrateMbps.toFixed(1)} Mbps · RTT ${this.rttMs.toFixed(1)} ms · ${this.activeEndpoint}`)
                  .fontSize(12)
                  .fontColor('#94A3B8')
              }
              .alignItems(HorizontalAlign.Start)
              Blank()
            }
            .width('100%')

            Flex({ wrap: FlexWrap.Wrap, justifyContent: FlexAlign.End }) {
              Button(this.getOrientationLabel())
                .fontSize(12)
                .height(32)
                .margin({ left: 8, bottom: 6 })
                .backgroundColor('#334155')
                .fontColor('#F8FAFC')
                .onClick(() => {
                  this.cycleOrientationLock();
                })

              Button(this.fillScreen ? '原始比例' : '铺满屏幕')
                .fontSize(12)
                .height(32)
                .margin({ left: 8, bottom: 6 })
                .backgroundColor('#334155')
                .fontColor('#F8FAFC')
                .onClick(() => {
                  this.fillScreen = !this.fillScreen;
                  this.scheduleHudAutoHide();
                })

              Button('刷新画面')
                .fontSize(12)
                .height(32)
                .margin({ left: 8, bottom: 6 })
                .backgroundColor('#0284C7')
                .fontColor('#FFFFFF')
                .onClick(() => {
                  nativeDisplay.requestKeyFrame();
                  this.scheduleHudAutoHide();
                })

              Button('断开副屏')
                .fontSize(12)
                .height(32)
                .margin({ left: 8, bottom: 6 })
                .backgroundColor('#DC2626')
                .fontColor('#FFFFFF')
                .onClick(() => {
                  this.disconnect();
                })
            }
            .width('100%')
          }
          .width('94%')
          .padding({ left: 16, right: 16, top: 12, bottom: 12 })
          .backgroundColor('#CC0F172A')
          .border({ width: 1, color: '#475569' })
          .borderRadius(12)
          .margin({ top: 18 })
        }
        .width('100%')
        .height('100%')
        .justifyContent(FlexAlign.Start)
        .hitTestBehavior(HitTestMode.Transparent)
      }

      // 未连接时显示控制台连接界面（自动适配竖屏单列 / 横屏双栏）
      if (!this.isStreaming) {
        Scroll() {
          Column() {
            // 顶部品牌标题与方向锁定切换
            Row({ space: 12 }) {
              Image($r('app.media.app_icon'))
                .width(44)
                .height(44)
                .borderRadius(10)
              Column({ space: 3 }) {
                Text('HarmonyDisplay · 鸿蒙有线副屏')
                  .fontSize(this.isPortrait ? 20 : 24)
                  .fontWeight(FontWeight.Bold)
                  .fontColor('#F8FAFC')
                Text('支持横屏与竖屏满屏副屏 · 硬件低延迟解码')
                  .fontSize(12)
                  .fontColor('#94A3B8')
              }
              .alignItems(HorizontalAlign.Start)
              .layoutWeight(1)

              Button(this.getOrientationLabel())
                .height(32)
                .fontSize(12)
                .backgroundColor('#1E293B')
                .fontColor('#38BDF8')
                .border({ width: 1, color: '#334155' })
                .borderRadius(16)
                .onClick(() => {
                  this.cycleOrientationLock();
                })
            }
            .width('100%')
            .margin({ bottom: 18 })

            if (this.errorTip.length > 0) {
              Text(`⚠ ${this.errorTip}`)
                .width('100%')
                .fontSize(13)
                .fontColor('#FCA5A5')
                .padding(12)
                .backgroundColor('#450A0A')
                .border({ width: 1, color: '#991B1B' })
                .borderRadius(8)
                .margin({ bottom: 16 })
            }

            // 竖屏单列排布 / 横屏双栏排布
            if (this.isPortrait) {
              Column({ space: 16 }) {
                this.UsbAndManualSection()
                this.DiscoverySection()
              }
              .width('100%')
            } else {
              Row({ space: 18 }) {
                Column() {
                  this.UsbAndManualSection()
                }
                .layoutWeight(1.1)

                Column() {
                  this.DiscoverySection()
                }
                .layoutWeight(1)
              }
              .width('100%')
              .alignItems(VerticalAlign.Top)
            }

            Text(this.statusTip)
              .fontSize(12)
              .fontColor('#64748B')
              .margin({ top: 18 })
          }
          .width('100%')
          .padding({ left: this.isPortrait ? 20 : 32, right: this.isPortrait ? 20 : 32, top: 26, bottom: 24 })
        }
        .width('100%')
        .height('100%')
        .backgroundColor('#0F172A')
      }
    }
    .width('100%')
    .height('100%')
    .backgroundColor('#000000')
    .onAreaChange((_oldVal: Area, newVal: Area) => {
      const w = Number(newVal.width);
      const h = Number(newVal.height);
      if (w > 0 && h > 0) {
        this.containerWidth = w;
        this.containerHeight = h;
        this.isPortrait = h > w;
      }
    })
  }
}
