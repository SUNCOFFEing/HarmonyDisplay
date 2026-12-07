namespace HarmonyDisplay.Protocol;

/// <summary>
/// H.264 Annex-B 码流解析工具，用于识别关键帧（IDR）及提取/拼接 SPS 与 PPS。
/// </summary>
public static class H264NalHelper
{
    public const byte NalTypeIdr = 5;
    public const byte NalTypeSps = 7;
    public const byte NalTypePps = 8;

    /// <summary>
    /// 扫描 H.264 Annex-B 帧，识别是否包含 IDR 关键帧与 SPS/PPS，并提取最新的参数集字节流。
    /// </summary>
    public static void InspectFrame(
        ReadOnlySpan<byte> data,
        out bool isKeyFrame,
        out bool hasSpsPps,
        out byte[]? extractedSpsPps)
    {
        isKeyFrame = false;
        hasSpsPps = false;
        extractedSpsPps = null;

        bool foundSps = false;
        bool foundPps = false;
        MemoryStream? configStream = null;

        var offset = 0;
        while (TryFindNextStartCode(data, offset, out var startCodeOffset, out var startCodeLength))
        {
            var nalHeaderIndex = startCodeOffset + startCodeLength;
            if (nalHeaderIndex >= data.Length)
            {
                break;
            }

            var nextSearchFrom = nalHeaderIndex + 1;
            var nalEnd = TryFindNextStartCode(data, nextSearchFrom, out var nextStartCodeOffset, out _)
                ? nextStartCodeOffset
                : data.Length;

            var nalType = (byte)(data[nalHeaderIndex] & 0x1F);
            if (nalType == NalTypeIdr)
            {
                isKeyFrame = true;
            }
            else if (nalType == NalTypeSps || nalType == NalTypePps)
            {
                if (nalType == NalTypeSps) foundSps = true;
                if (nalType == NalTypePps) foundPps = true;

                configStream ??= new MemoryStream();
                configStream.Write(data[startCodeOffset..nalEnd]);
            }

            offset = nalEnd;
        }

        hasSpsPps = foundSps && foundPps;
        if (hasSpsPps && configStream != null)
        {
            extractedSpsPps = configStream.ToArray();
        }
    }

    /// <summary>
    /// 若关键帧未自带 SPS/PPS，自动在其开头拼接缓存的 SPS/PPS，保障鸿蒙解码器任意时刻都能秒开画面。
    /// </summary>
    public static byte[] EnsureSpsPpsPrefix(byte[] frameData, byte[]? cachedSpsPps, out bool hasConfig)
    {
        InspectFrame(frameData, out _, out hasConfig, out _);
        if (hasConfig || cachedSpsPps is null || cachedSpsPps.Length == 0)
        {
            return frameData;
        }

        var merged = new byte[cachedSpsPps.Length + frameData.Length];
        Buffer.BlockCopy(cachedSpsPps, 0, merged, 0, cachedSpsPps.Length);
        Buffer.BlockCopy(frameData, 0, merged, cachedSpsPps.Length, frameData.Length);
        hasConfig = true;
        return merged;
    }

    private static bool TryFindNextStartCode(ReadOnlySpan<byte> data, int startIndex, out int offset, out int length)
    {
        for (var i = startIndex; i <= data.Length - 3; i++)
        {
            if (data[i] == 0x00 && data[i + 1] == 0x00)
            {
                if (data[i + 2] == 0x01)
                {
                    offset = i;
                    length = 3;
                    return true;
                }

                if (i + 3 < data.Length && data[i + 2] == 0x00 && data[i + 3] == 0x01)
                {
                    offset = i;
                    length = 4;
                    return true;
                }
            }
        }

        offset = -1;
        length = 0;
        return false;
    }
}
