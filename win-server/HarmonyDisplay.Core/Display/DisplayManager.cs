using System.Runtime.InteropServices;

namespace HarmonyDisplay.Core.Display;

/// <summary>
/// Windows 当前激活的显示器信息（真实物理像素坐标，不受 DPI 缩放影响）。
/// </summary>
public sealed record DisplayOutputInfo(
    string DeviceName,
    string AdapterName,
    string MonitorName,
    int Left,
    int Top,
    int Width,
    int Height,
    int RefreshRateHz,
    bool IsPrimary,
    bool IsVirtual)
{
    public string FriendlyLabel =>
        $"{(IsVirtual ? "[虚拟副屏] " : IsPrimary ? "[主屏] " : "[副屏] ")}{DeviceName.Replace(@"\\.\", "")} · {Width}×{Height} @ {RefreshRateHz}Hz ({AdapterName})";
}

/// <summary>
/// 显示器模式（分辨率与刷新率）。
/// </summary>
public sealed record DisplayModeOption(int Width, int Height, int RefreshRateHz)
{
    public string Label => $"{Width} × {Height} @ {RefreshRateHz}Hz";
}

/// <summary>
/// Windows 显示器枚举、扩展拓扑切换与分辨率/刷新率动态调整管理器。
/// </summary>
public static class DisplayManager
{
    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;
    private const int ENUM_CURRENT_SETTINGS = -1;

    private const uint DM_DISPLAYORIENTATION = 0x00000080;
    private const uint DM_PELSWIDTH = 0x00080000;
    private const uint DM_PELSHEIGHT = 0x00100000;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;

    public const uint DMDO_DEFAULT = 0; // 横屏 0°
    public const uint DMDO_90 = 1;      // 竖屏 90°
    public const uint DMDO_180 = 2;     // 横屏翻转 180°
    public const uint DMDO_270 = 3;     // 竖屏 270°

    private const uint CDS_UPDATEREGISTRY = 0x00000001;
    private const uint CDS_TEST = 0x00000002;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    private const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    private const uint SDC_APPLY = 0x00000080;

    /// <summary>
    /// 常见鸿蒙平板推荐分辨率预设（含横屏与竖屏原生比例）。
    /// </summary>
    public static readonly IReadOnlyList<(string Name, int Width, int Height)> HarmonyTabletPresets =
    [
        ("MatePad 11.5''S 竖屏 2:3 (推荐)", 1840, 2800),
        ("通用竖屏 10:16 (高流畅低负载)", 1200, 1920),
        ("通用竖屏 2.5K (10:16)", 1600, 2560),
        ("MatePad 11.5''S 横屏 3:2", 2800, 1840),
        ("MatePad 通用横屏 16:10", 1920, 1200),
        ("MatePad 2.5K 横屏 16:10", 2560, 1600),
        ("MatePad Pro 13.2 横屏 3:2", 2880, 1920),
        ("标准全高清横屏 16:9", 1920, 1080)
    ];

    /// <summary>
    /// 枚举当前所有已接入桌面的显示器。
    /// </summary>
    public static IReadOnlyList<DisplayOutputInfo> EnumerateDisplays()
    {
        var results = new List<DisplayOutputInfo>();
        uint devNum = 0;

        while (true)
        {
            var device = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
            if (!EnumDisplayDevicesW(null, devNum, ref device, 0))
            {
                break;
            }

            devNum++;

            if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0)
            {
                continue;
            }

            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsExW(device.DeviceName, ENUM_CURRENT_SETTINGS, ref mode, 0))
            {
                continue;
            }

            var monitor = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
            var monitorName = EnumDisplayDevicesW(device.DeviceName, 0, ref monitor, 0)
                ? monitor.DeviceString
                : device.DeviceString;

            var isPrimary = (device.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
            var isVirtual = IsLikelyVirtualDisplay(device.DeviceString, monitorName, device.DeviceID);

            results.Add(new DisplayOutputInfo(
                device.DeviceName,
                device.DeviceString,
                monitorName,
                mode.dmPositionX,
                mode.dmPositionY,
                (int)mode.dmPelsWidth,
                (int)mode.dmPelsHeight,
                (int)mode.dmDisplayFrequency,
                isPrimary,
                isVirtual));
        }

        // 将虚拟副屏和非主副屏排在前面，便于一键选中副屏
        return results
            .OrderByDescending(d => d.IsVirtual)
            .ThenBy(d => d.IsPrimary)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 查询指定显示器支持的所有分辨率与刷新率模式。
    /// </summary>
    public static IReadOnlyList<DisplayModeOption> GetSupportedModes(string deviceName)
    {
        var set = new HashSet<DisplayModeOption>();
        var modeNum = 0;

        while (true)
        {
            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsExW(deviceName, modeNum, ref mode, 0))
            {
                break;
            }

            modeNum++;
            if (mode.dmBitsPerPel >= 32 && mode.dmPelsWidth >= 1024 && mode.dmPelsHeight >= 600 && mode.dmDisplayFrequency >= 30)
            {
                set.Add(new DisplayModeOption((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency));
            }
        }

        return set
            .OrderByDescending(m => m.Width * m.Height)
            .ThenByDescending(m => m.RefreshRateHz)
            .ToList();
    }

    /// <summary>
    /// 动态切换指定显示器的分辨率与刷新率（若目标宽高为竖屏且驱动仅声明了横屏模式，会自动结合 DMDO_90 旋转实现真竖屏）。
    /// </summary>
    public static (bool Success, string Message) ApplyDisplayMode(string deviceName, int width, int height, int refreshRateHz)
    {
        var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsExW(deviceName, ENUM_CURRENT_SETTINGS, ref mode, 0))
        {
            return (false, $"无法读取显示器 {deviceName} 的当前配置。");
        }

        // 方案 1：优先尝试直接以当前/默认方向设置目标宽高（驱动原生声明了该竖屏/横屏分辨率）
        var directMode = mode;
        directMode.dmDisplayOrientation = DMDO_DEFAULT;
        directMode.dmPelsWidth = (uint)width;
        directMode.dmPelsHeight = (uint)height;
        directMode.dmDisplayFrequency = (uint)refreshRateHz;
        directMode.dmFields = DM_DISPLAYORIENTATION | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;

        if (ChangeDisplaySettingsExW(deviceName, ref directMode, IntPtr.Zero, CDS_TEST, IntPtr.Zero) == DISP_CHANGE_SUCCESSFUL)
        {
            var applyDirect = ChangeDisplaySettingsExW(deviceName, ref directMode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
            if (applyDirect == DISP_CHANGE_SUCCESSFUL)
            {
                return (true, $"已将 {deviceName} 切换为 {width}×{height} @ {refreshRateHz}Hz。");
            }
        }

        // 方案 2：若目标为竖屏（height > width），自动使用 Windows 原生 90° 纵向旋转（DMDO_90）
        if (height > width)
        {
            var portraitMode = mode;
            portraitMode.dmDisplayOrientation = DMDO_90;
            portraitMode.dmPelsWidth = (uint)width;
            portraitMode.dmPelsHeight = (uint)height;
            portraitMode.dmDisplayFrequency = (uint)refreshRateHz;
            portraitMode.dmFields = DM_DISPLAYORIENTATION | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;

            var testPortrait = ChangeDisplaySettingsExW(deviceName, ref portraitMode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
            if (testPortrait == DISP_CHANGE_SUCCESSFUL)
            {
                var applyPortrait = ChangeDisplaySettingsExW(deviceName, ref portraitMode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
                if (applyPortrait == DISP_CHANGE_SUCCESSFUL)
                {
                    return (true, $"已将 {deviceName} 切换为纵向竖屏 {width}×{height} @ {refreshRateHz}Hz（90°旋转）。");
                }
            }
        }

        return (false, $"该显示器驱动暂不支持 {width}×{height}@{refreshRateHz}Hz。请先点击“写入鸿蒙分辨率预设”并禁用再启用虚拟屏后重试。");
    }

    /// <summary>
    /// 一键在横屏与竖屏之间切换当前显示器的方向（自动交换宽高并旋转 90°）。
    /// </summary>
    public static (bool Success, string Message) ToggleOrientation(string deviceName)
    {
        var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsExW(deviceName, ENUM_CURRENT_SETTINGS, ref mode, 0))
        {
            return (false, $"无法读取显示器 {deviceName} 的当前配置。");
        }

        var isCurrentlyPortrait = mode.dmPelsHeight > mode.dmPelsWidth;
        var targetOrientation = isCurrentlyPortrait ? DMDO_DEFAULT : DMDO_90;
        var targetW = mode.dmPelsHeight;
        var targetH = mode.dmPelsWidth;

        mode.dmDisplayOrientation = targetOrientation;
        mode.dmPelsWidth = targetW;
        mode.dmPelsHeight = targetH;
        mode.dmFields = DM_DISPLAYORIENTATION | DM_PELSWIDTH | DM_PELSHEIGHT;

        var testResult = ChangeDisplaySettingsExW(deviceName, ref mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        if (testResult != DISP_CHANGE_SUCCESSFUL)
        {
            // 若 DMDO_90 不可用，尝试 DMDO_270
            if (!isCurrentlyPortrait)
            {
                mode.dmDisplayOrientation = DMDO_270;
                testResult = ChangeDisplaySettingsExW(deviceName, ref mode, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
            }
        }

        if (testResult != DISP_CHANGE_SUCCESSFUL)
        {
            return (false, $"切换横/竖屏失败（错误码 {testResult}），可尝试在下方直接选择竖屏分辨率预设。");
        }

        var applyResult = ChangeDisplaySettingsExW(deviceName, ref mode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (applyResult != DISP_CHANGE_SUCCESSFUL)
        {
            return (false, $"应用横/竖屏旋转失败（错误码 {applyResult}）。");
        }

        return (true, $"已切换 {deviceName} 为{(isCurrentlyPortrait ? "横屏" : "竖屏")}（{targetW}×{targetH}）。");
    }

    /// <summary>
    /// 将系统多屏投影模式切换为“扩展（Extend）”，确保副屏作为独立桌面区域工作。
    /// </summary>
    public static (bool Success, string Message) EnsureExtendTopology()
    {
        var rc = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_TOPOLOGY_EXTEND | SDC_APPLY);
        return rc == 0
            ? (true, "已切换 Windows 显示模式为“扩展”。")
            : (false, $"切换扩展模式失败（错误码 {rc}），当前可能仅检测到一块显示器。");
    }

    private static bool IsLikelyVirtualDisplay(string adapterName, string monitorName, string deviceId)
    {
        var text = $"{adapterName} {monitorName} {deviceId}".ToLowerInvariant();
        return text.Contains("virtual") ||
               text.Contains("vdd") ||
               text.Contains("idd") ||
               text.Contains("spacedesk") ||
               text.Contains("parsec") ||
               text.Contains("gameviewer") ||
               text.Contains("mttvdd") ||
               text.Contains("luminon") ||
               text.Contains("sudosu");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICEW lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(
        string lpszDeviceName,
        int iModeNum,
        ref DEVMODEW lpDevMode,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(
        string lpszDeviceName,
        ref DEVMODEW lpDevMode,
        IntPtr hwnd,
        uint dwflags,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);
}
