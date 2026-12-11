using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>점수 지도 → 반투명 색 덮개(기준선보다 한참 낮은 곳은 투명, 높을수록 노랑→빨강).</summary>
public static class HeatmapRenderer
{
    public static BitmapSource Render(float[] map, int size, float threshold)
    {
        float lo = threshold * 0.75f, hi = threshold * 1.35f;
        var px = new byte[size * size * 4];
        for (int i = 0; i < map.Length; i++)
        {
            float t = Math.Clamp((map[i] - lo) / (hi - lo), 0f, 1f);
            float a = 190f * t, r = 255f, g = (1 - t) * 220f; // 노랑 → 빨강
            // 미리 곱한 알파(Pbgra32) 형식이라 색에도 알파 비율을 곱해 둔다
            px[i * 4 + 0] = 0;
            px[i * 4 + 1] = (byte)(g * a / 255f);
            px[i * 4 + 2] = (byte)(r * a / 255f);
            px[i * 4 + 3] = (byte)a;
        }
        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, px, size * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>검사에 실제로 쓰인 가운데 영역(Crop/Resize 비율)만 잘라 화면용 그림으로.</summary>
    public static BitmapSource CroppedView(Frame frame, InspectorConfig cfg)
    {
        var full = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Rgb24, null, frame.Rgb, frame.Width * 3);
        int x0 = (int)Math.Round(frame.Width * ((cfg.Resize - cfg.Crop) / 2.0) / cfg.Resize);
        int y0 = (int)Math.Round(frame.Height * ((cfg.Resize - cfg.Crop) / 2.0) / cfg.Resize);
        var rect = new System.Windows.Int32Rect(x0, y0, frame.Width - 2 * x0, frame.Height - 2 * y0);
        var cropped = new CroppedBitmap(full, rect);
        cropped.Freeze();
        return cropped;
    }
}
