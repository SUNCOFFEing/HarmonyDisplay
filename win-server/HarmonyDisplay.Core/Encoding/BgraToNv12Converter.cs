namespace HarmonyDisplay.Core.Encoding;

/// <summary>
/// 高性能并行 BT.709 BGRA32 -> NV12 色彩空间转换器（零额外堆分配）。
/// </summary>
public static unsafe class BgraToNv12Converter
{
    public static void Convert(
        ReadOnlySpan<byte> bgra,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        byte[] nv12Dest)
    {
        var expectedSize = dstWidth * dstHeight * 3 / 2;
        if (nv12Dest.Length < expectedSize)
        {
            throw new ArgumentException($"NV12 目标缓冲区不足：需要 {expectedSize} 字节。", nameof(nv12Dest));
        }

        var srcStride = srcWidth * 4;
        var yPlaneSize = dstWidth * dstHeight;

        fixed (byte* srcBase = bgra)
        fixed (byte* dstBase = nv12Dest)
        {
            var srcPtr = srcBase;
            var yPlane = dstBase;
            var uvPlane = dstBase + yPlaneSize;

            Parallel.For(0, dstHeight / 2, pairRow =>
            {
                var y0 = pairRow * 2;
                var y1 = y0 + 1;

                var srcRow0 = srcPtr + (long)y0 * srcStride;
                var srcRow1 = srcPtr + (long)y1 * srcStride;

                var dstY0 = yPlane + (long)y0 * dstWidth;
                var dstY1 = yPlane + (long)y1 * dstWidth;
                var dstUv = uvPlane + (long)pairRow * dstWidth;

                for (var x = 0; x < dstWidth; x += 2)
                {
                    var p00 = srcRow0 + x * 4;
                    var p01 = p00 + 4;
                    var p10 = srcRow1 + x * 4;
                    var p11 = p10 + 4;

                    int b00 = p00[0], g00 = p00[1], r00 = p00[2];
                    int b01 = p01[0], g01 = p01[1], r01 = p01[2];
                    int b10 = p10[0], g10 = p10[1], r10 = p10[2];
                    int b11 = p11[0], g11 = p11[1], r11 = p11[2];

                    // BT.709 Limited Range 8-bit 定点系数
                    dstY0[x]     = ClampByte(((47 * r00 + 157 * g00 + 16 * b00 + 128) >> 8) + 16);
                    dstY0[x + 1] = ClampByte(((47 * r01 + 157 * g01 + 16 * b01 + 128) >> 8) + 16);
                    dstY1[x]     = ClampByte(((47 * r10 + 157 * g10 + 16 * b10 + 128) >> 8) + 16);
                    dstY1[x + 1] = ClampByte(((47 * r11 + 157 * g11 + 16 * b11 + 128) >> 8) + 16);

                    var rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                    var gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                    var bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                    dstUv[x]     = ClampByte(((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128);
                    dstUv[x + 1] = ClampByte(((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128);
                }
            });
        }
    }

    private static byte ClampByte(int value)
    {
        if (value < 0) return 0;
        if (value > 255) return 255;
        return (byte)value;
    }
}
