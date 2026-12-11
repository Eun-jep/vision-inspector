using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VisionInspector.Core;

/// <summary>학습용 촬영 사진을 폴더에 쌓는 도구.</summary>
public static partial class ImageFiles
{
    public static void SavePng(string path, byte[] rgb, int width, int height)
    {
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, rgb, width * 3);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>폴더 안 '숫자.png' 중 가장 큰 번호 + 1 (이어서 찍어도 덮어쓰지 않게). 없으면 0.</summary>
    public static int NextIndex(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        int max = -1;
        foreach (var f in Directory.EnumerateFiles(folder, "*.png"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(f), out int n) && n > max) max = n;
        return max + 1;
    }

    /// <summary>품목 이름은 폴더 이름이 되므로 영문·숫자·밑줄·하이픈만 허용(경로를 벗어나는 이름 방지).</summary>
    public static bool IsValidItemName(string? name) => name != null && ItemNamePattern().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}\z")]
    private static partial Regex ItemNamePattern();
}
