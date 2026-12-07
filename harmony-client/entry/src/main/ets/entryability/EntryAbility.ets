import { AbilityConstant, UIAbility, Want } from '@kit.AbilityKit';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { window } from '@kit.ArkUI';

const DOMAIN = 0x3200;

export default class EntryAbility extends UIAbility {
  private mainWin: window.Window | null = null;

  private applyImmersiveAndKeepScreenOn(win: window.Window | null, reason: string): void {
    if (!win) {
      return;
    }
    win.setWindowLayoutFullScreen(true).catch(() => {});
    win.setWindowSystemBarEnable([]).catch(() => {});
    win.setWindowKeepScreenOn(true).then(() => {
      hilog.info(DOMAIN, 'HDSP_UI', '屏幕常亮已开启（%{public}s）', reason);
    }).catch((e: Error) => {
      hilog.error(DOMAIN, 'HDSP_UI', '开启屏幕常亮失败（%{public}s）: %{public}s', reason, JSON.stringify(e));
    });
  }

  onCreate(want: Want, launchParam: AbilityConstant.LaunchParam): void {
    hilog.info(DOMAIN, 'HDSP_UI', 'EntryAbility onCreate');
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.on('windowStageEvent', (data: window.WindowStageEventType) => {
      if (data === window.WindowStageEventType.ACTIVE || data === window.WindowStageEventType.RESUMED) {
        this.applyImmersiveAndKeepScreenOn(this.mainWin, 'windowStageEvent');
      }
    });

    windowStage.loadContent('pages/Index', (err) => {
      if (err.code) {
        hilog.error(DOMAIN, 'HDSP_UI', 'loadContent 失败: %{public}s', JSON.stringify(err));
        return;
      }

      // 必须在 loadContent 成功后获取主窗口并开启屏幕常亮，避免被窗口初始化重置
      windowStage.getMainWindow((winErr, win) => {
        if (!winErr && win) {
          this.mainWin = win;
          AppStorage.setOrCreate<window.Window>('mainWindow', win);
          this.applyImmersiveAndKeepScreenOn(win, 'loadContent');
        }
      });
    });
  }

  onForeground(): void {
    this.applyImmersiveAndKeepScreenOn(this.mainWin, 'onForeground');
  }
}
