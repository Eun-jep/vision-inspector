using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VisionInspector.Core;

/// <summary>
/// 사진 → 모델 입력(3×Crop×Crop, 정규화). Python(PIL)의 BILINEAR 축소와 같은 결과가 나오도록
/// PIL 알고리즘(축소 시 필터 폭을 넓히는 안티앨리어싱, 22비트 고정소수점, 가로 먼저→세로)을 그대로 옮겼다.
/// 일반 축소(WPF 등)는 이 결과와 달라 점수가 흔들리므로 쓰지 않는다.
/// </summary>
public static class ImagePreprocessor
{
    private const int PrecisionBits = 22;

    /// <summary>파일에서 RGB 8비트 픽셀(높이×너비×3)을 읽는다.</summary>
    public static (byte[] Rgb, int Width, int Height) LoadRgb(string path)
    {
        using var stream = File.OpenRead(path);
        return LoadRgb(stream);
    }

    /// <summary>사진의 (x,y) 에서 cw×ch 영역을 잘라 낸다.</summary>
    public static byte[] CropRegion(byte[] rgb, int width, int height, int x, int y, int cw, int ch)
    {
        if (x < 0 || y < 0 || cw <= 0 || ch <= 0 || x + cw > width || y + ch > height)
            throw new ArgumentOutOfRangeException(nameof(x), "자를 영역이 사진 밖입니다.");
        var o = new byte[cw * ch * 3];
        for (int row = 0; row < ch; row++)
            Buffer.BlockCopy(rgb, ((y + row) * width + x) * 3, o, row * cw * 3, cw * 3);
        return o;
    }

    /// <summary>가운데 정사각형만 잘라 낸다. 학습 사진이 정사각형이라, 가로로 긴 웹캠 화면을 찌그러뜨리지 않고 쓰려는 것.</summary>
    public static (byte[] Rgb, int Size) CenterSquare(byte[] rgb, int width, int height)
    {
        int size = Math.Min(width, height), x0 = (width - size) / 2, y0 = (height - size) / 2;
        if (size == width && size == height) return (rgb, size);
        var o = new byte[size * size * 3];
        for (int y = 0; y < size; y++)
            Buffer.BlockCopy(rgb, ((y0 + y) * width + x0) * 3, o, y * size * 3, size * 3);
        return (o, size);
    }

    public static (byte[] Rgb, int Width, int Height) LoadRgb(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Rgb24, null, 0);
        int w = converted.PixelWidth, h = converted.PixelHeight;
        var pixels = new byte[w * h * 3];
        converted.CopyPixels(pixels, w * 3, 0);
        return (pixels, w, h);
    }

    public static float[] Prepare(string path, InspectorConfig cfg)
    {
        var (rgb, w, h) = LoadRgb(path);
        return Prepare(rgb, w, h, cfg);
    }

    public static float[] Prepare(byte[] rgb, int width, int height, InspectorConfig cfg)
    {
        var small = ResizeBilinear(rgb, width, height, cfg.Resize, cfg.Resize);
        int c = cfg.Crop, r = cfg.Resize, off = (r - c) / 2;
        var result = new float[3 * c * c];
        for (int y = 0; y < c; y++)
            for (int x = 0; x < c; x++)
                for (int ch = 0; ch < 3; ch++)
                {
                    float v = small[((y + off) * r + (x + off)) * 3 + ch] / 255f;
                    result[ch * c * c + y * c + x] = (v - cfg.Mean[ch]) / cfg.Std[ch];
                }
        return result;
    }

    /// <summary>PIL Image.resize(..., BILINEAR) 와 같은 방식. 가로 → 세로 순서, 중간 결과는 8비트로 반올림.</summary>
    public static byte[] ResizeBilinear(byte[] src, int inW, int inH, int outW, int outH)
    {
        var horizontal = outW == inW ? src : ResampleHorizontal(src, inW, inH, outW);
        return outH == inH ? horizontal : ResampleVertical(horizontal, outW, inH, outH);
    }

    private static (int[] Start, int[] Count, int[] Weights, int MaxCount) Coefficients(int inSize, int outSize)
    {
        double scale = (double)inSize / outSize;
        double filterScale = Math.Max(scale, 1.0);
        double support = 1.0 * filterScale; // 쌍선형 필터의 기본 폭은 1
        int maxCount = (int)Math.Ceiling(support) * 2 + 1;
        var start = new int[outSize];
        var count = new int[outSize];
        var weights = new int[outSize * maxCount];
        double invFilterScale = 1.0 / filterScale;
        var ww = new double[maxCount];
        for (int i = 0; i < outSize; i++)
        {
            double center = (i + 0.5) * scale;
            int xmin = Math.Max((int)(center - support + 0.5), 0);
            int xmax = Math.Min((int)(center + support + 0.5), inSize) - xmin;
            double sum = 0;
            for (int x = 0; x < xmax; x++)
            {
                double t = (x + xmin - center + 0.5) * invFilterScale;
                double w = Math.Abs(t) < 1.0 ? 1.0 - Math.Abs(t) : 0.0;
                ww[x] = w;
                sum += w;
            }
            for (int x = 0; x < xmax; x++)
            {
                double w = sum != 0 ? ww[x] / sum : ww[x];
                weights[i * maxCount + x] = (int)(0.5 + w * (1 << PrecisionBits));
            }
            start[i] = xmin;
            count[i] = xmax;
        }
        return (start, count, weights, maxCount);
    }

    private static byte Clip8(long v)
    {
        long r = v >> PrecisionBits;
        return (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
    }

    private static byte[] ResampleHorizontal(byte[] src, int inW, int inH, int outW)
    {
        var (start, count, weights, maxCount) = Coefficients(inW, outW);
        var dst = new byte[outW * inH * 3];
        for (int y = 0; y < inH; y++)
            for (int x = 0; x < outW; x++)
                for (int ch = 0; ch < 3; ch++)
                {
                    long sum = 1L << (PrecisionBits - 1);
                    for (int k = 0; k < count[x]; k++)
                        sum += (long)src[(y * inW + start[x] + k) * 3 + ch] * weights[x * maxCount + k];
                    dst[(y * outW + x) * 3 + ch] = Clip8(sum);
                }
        return dst;
    }

    private static byte[] ResampleVertical(byte[] src, int width, int inH, int outH)
    {
        var (start, count, weights, maxCount) = Coefficients(inH, outH);
        var dst = new byte[width * outH * 3];
        for (int y = 0; y < outH; y++)
            for (int x = 0; x < width; x++)
                for (int ch = 0; ch < 3; ch++)
                {
                    long sum = 1L << (PrecisionBits - 1);
                    for (int k = 0; k < count[y]; k++)
                        sum += (long)src[((start[y] + k) * width + x) * 3 + ch] * weights[y * maxCount + k];
                    dst[(y * width + x) * 3 + ch] = Clip8(sum);
                }
        return dst;
    }
}
