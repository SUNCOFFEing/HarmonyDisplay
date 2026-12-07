using System.Runtime.InteropServices;
using HarmonyDisplay.Core.Display;

namespace HarmonyDisplay.Core.Capture;

/// <summary>
/// 基于 Win32 GDI BitBlt + DIBSection 的高兼容性屏幕采集器。
/// 当 DXGI Desktop Duplication 被占用、遇到权限隔离或部分虚拟屏驱动不兼容时作为自动回退方案。
/// </summary>
public sealed unsafe class GdiScreenCapturer : IScreenCapturer
{
    private const uint DIB_RGB_COLORS = 0;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint CURSOR_SHOWING = 0x00000001;
    private const uint DI_NORMAL = 0x0003;

    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private byte[] _frameBuffer = Array.Empty<byte>();
    private bool _hasFrame;
    private int _gdiOwnerThreadId;

    private int _left;
    private int _top;

    public string BackendName => "GDI BitBlt (兼容回退)";
    public string DeviceName { get; private set; } = string.Empty;
    public int Width { get; private set; }
    public int Height { get; private set; }

    public void Initialize(string targetDeviceName)
    {
        Dispose();
        TryEnablePerMonitorDpiAwareness();

        var displays = DisplayManager.EnumerateDisplays();
        var target = displays.FirstOrDefault(d =>
                         string.Equals(d.DeviceName, targetDeviceName, StringComparison.OrdinalIgnoreCase))
                     ?? displays.FirstOrDefault()
                     ?? throw new InvalidOperationException("未检测到可用显示器。");

        DeviceName = target.DeviceName;
        _left = target.Left;
        _top = target.Top;
        Width = target.Width;
        Height = target.Height;
        _frameBuffer = new byte[Width * Height * 4];
        _hasFrame = false;
    }

    private void EnsureGdiResourcesOnCurrentThread()
    {
        var tid = Environment.CurrentManagedThreadId;
        if (_memDc != IntPtr.Zero && _gdiOwnerThreadId == tid)
        {
            return;
        }

        ReleaseGdiResources();

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException($"GetDC(NULL) 失败（Win32={Marshal.GetLastWin32Error()}）。");
        }

        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero)
            {
                throw new InvalidOperationException($"CreateCompatibleDC 失败（Win32={Marshal.GetLastWin32Error()}）。");
            }

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = Width,
                    biHeight = -Height, // 自顶向下（Top-Down）BGRA 排布
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            _dibBitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                throw new InvalidOperationException($"CreateDIBSection 失败（Win32={Marshal.GetLastWin32Error()}）。");
            }

            _oldBitmap = SelectObject(_memDc, _dibBitmap);
            _gdiOwnerThreadId = tid;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public CaptureFrameStatus TryCaptureFrame(int timeoutMs, out ReadOnlySpan<byte> bgraFrame)
    {
        bgraFrame = default;
        EnsureGdiResourcesOnCurrentThread();

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return CaptureFrameStatus.TimeoutNoChange;
        }

        try
        {
            // 先尝试带 CAPTUREBLT（包含半透明分层窗口），若受限则回退纯 SRCCOPY
            if (!BitBlt(_memDc, 0, 0, Width, Height, screenDc, _left, _top, SRCCOPY | CAPTUREBLT) &&
                !BitBlt(_memDc, 0, 0, Width, Height, screenDc, _left, _top, SRCCOPY))
            {
                return CaptureFrameStatus.TimeoutNoChange;
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        DrawCursorIfVisible();

        Marshal.Copy(_dibBits, _frameBuffer, 0, _frameBuffer.Length);
        _hasFrame = true;
        bgraFrame = _frameBuffer;
        return CaptureFrameStatus.Acquired;
    }

    public bool TryGetLastFrame(out ReadOnlySpan<byte> bgraFrame)
    {
        if (!_hasFrame)
        {
            bgraFrame = default;
            return false;
        }

        bgraFrame = _frameBuffer;
        return true;
    }

    private void DrawCursorIfVisible()
    {
        var cursorInfo = new CURSORINFO { cbSize = (uint)Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref cursorInfo) || (cursorInfo.flags & CURSOR_SHOWING) == 0 || cursorInfo.hCursor == IntPtr.Zero)
        {
            return;
        }

        var x = cursorInfo.ptScreenPos.X - _left;
        var y = cursorInfo.ptScreenPos.Y - _top;

        if (GetIconInfo(cursorInfo.hCursor, out var iconInfo))
        {
            x -= (int)iconInfo.xHotspot;
            y -= (int)iconInfo.yHotspot;
            if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
            if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
        }

        if (x >= -64 && x < Width + 64 && y >= -64 && y < Height + 64)
        {
            DrawIconEx(_memDc, x, y, cursorInfo.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
        }
    }

    internal static void TryEnablePerMonitorDpiAwareness()
    {
        try
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
        }
        catch
        {
            // 忽略
        }
    }

    private void ReleaseGdiResources()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }

        if (_dibBitmap != IntPtr.Zero)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        _dibBits = IntPtr.Zero;
        _gdiOwnerThreadId = 0;
    }

    public void Dispose()
    {
        ReleaseGdiResources();
        _hasFrame = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc,
        int xLeft,
        int yTop,
        IntPtr hIcon,
        int cxWidth,
        int cyWidth,
        uint istepIfAniCur,
        IntPtr hbrFlickerFreeDraw,
        uint diFlags);
}
