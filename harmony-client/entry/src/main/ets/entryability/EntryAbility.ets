import { AbilityConstant, UIAbility, Want } from '@kit.AbilityKit';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { window } from '@kit.ArkUI';

const DOMAIN = 0x3200;

export default class EntryAbility extends UIAbility {
  onCreate(want: Want, launchParam: AbilityConstant.LaunchParam): void {
    hilog.info(DOMAIN, 'HDSP_UI', 'EntryAbility onCreate');
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.getMainWindow((err, win) => {
      if (!err && win) {
        AppStorage.setOrCreate<window.Window>('mainWindow', win);
        // 沉浸式全屏 + 隐藏状态栏/导航条 + 屏幕常亮，提供纯净副屏体验
        win.setWindowLayoutFullScreen(true).catch(() => {});
        win.setWindowSystemBarEnable([]).catch(() => {});
        win.setWindowKeepScreenOn(true).catch(() => {});
      }
    });

    windowStage.loadContent('pages/Index', (err) => {
      if (err.code) {
        hilog.error(DOMAIN, 'HDSP_UI', 'loadContent 失败: %{public}s', JSON.stringify(err));
      }
    });
  }
}
