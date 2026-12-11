using System.IO;
using System.Text.Json;

namespace VisionInspector.Core;

/// <summary>
/// 카메라 화면에서 '검사 대상이 보이는 영역'(ROI). 화면 크기에 대한 비율(0~1)로 저장하므로 해상도가 바뀌어도 같은 곳을 가리킨다.
/// </summary>
public sealed record CameraRoi(double X, double Y, double W, double H)
{
    public const int MinPixels = 16;

    public bool IsValid => X >= 0 && Y >= 0 && W > 0 && H > 0 && X + W <= 1.000001 && Y + H <= 1.000001
                           && !double.IsNaN(X + Y + W + H);

    /// <summary>실제 사진 크기에 맞춘 픽셀 영역. 사진 밖으로 나가지 않게 보정한다.</summary>
    public (int X, int Y, int W, int H) ToPixels(int frameWidth, int frameHeight)
    {
        int x = Math.Clamp((int)Math.Round(X * frameWidth), 0, frameWidth - 1);
        int y = Math.Clamp((int)Math.Round(Y * frameHeight), 0, frameHeight - 1);
        int w = Math.Clamp((int)Math.Round(W * frameWidth), 1, frameWidth - x);
        int h = Math.Clamp((int)Math.Round(H * frameHeight), 1, frameHeight - y);
        return (x, y, w, h);
    }

    public static CameraRoi? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var roi = JsonSerializer.Deserialize<CameraRoi>(File.ReadAllText(path));
            return roi is { IsValid: true } ? roi : null;
        }
        catch (JsonException) { return null; }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
