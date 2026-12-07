namespace HarmonyDisplay.Core.Capture;

/// <summary>
/// 统一屏幕采集接口（优先 DXGI Desktop Duplication，受限时自动回退 GDI BitBlt）。
/// </summary>
public interface IScreenCapturer : IDisposable
{
    string BackendName { get; }
    string DeviceName { get; }
    int Width { get; }
    int Height { get; }

    void Initialize(string targetDeviceName);
    CaptureFrameStatus TryCaptureFrame(int timeoutMs, out ReadOnlySpan<byte> bgraFrame);
    bool TryGetLastFrame(out ReadOnlySpan<byte> bgraFrame);
}
