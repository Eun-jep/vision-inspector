using System.IO;

namespace VisionInspector.Core;

/// <summary>카메라가 한 번 찍어 준 사진 한 장 (RGB 8비트, 높이×너비×3).</summary>
public sealed record Frame(byte[] Rgb, int Width, int Height, string Name, bool? TruthIsDefect);

/// <summary>사진을 공급하는 곳. 지금은 이미지 폴더(가상 컨베이어), 웹캠은 같은 모양으로 추가한다.</summary>
public interface ICameraSource
{
    string Description { get; }
    /// <summary>다음 사진. 더 줄 것이 없으면 null.</summary>
    Frame? Next();
}

/// <summary>폴더 안의 사진을 순서대로 내보낸다. 끝나면 처음부터 다시(컨베이어처럼 계속 돈다).</summary>
public sealed class FolderCameraSource : ICameraSource
{
    private readonly string[] _files;
    private int _index;

    public string Description { get; }
    public int Count => _files.Length;

    /// <param name="shuffleSeed">null이면 이름 순서, 값이 있으면 그 시드로 섞음(정상·불량이 번갈아 나오게)</param>
    public FolderCameraSource(string folder, int? shuffleSeed = null)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"폴더가 없습니다: {folder}");
        _files = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_files.Length == 0) throw new InvalidOperationException($"사진이 없는 폴더입니다: {folder}");
        if (shuffleSeed is int seed) new Random(seed).Shuffle(_files);
        Description = $"이미지 폴더 {folder} ({_files.Length}장)";
    }

    public Frame? Next()
    {
        var path = _files[_index];
        _index = (_index + 1) % _files.Length;
        var (rgb, w, h) = ImagePreprocessor.LoadRgb(path);
        return new Frame(rgb, w, h, Path.GetFileName(path), TruthFromPath(path));
    }

    /// <summary>MVTec 구조(.../test/good|bent|... /000.png)일 때만 정답을 알 수 있다. 아니면 null.</summary>
    public static bool? TruthFromPath(string path)
    {
        var parent = Directory.GetParent(path);
        var grand = parent?.Parent;
        if (parent == null || grand == null || !grand.Name.Equals("test", StringComparison.OrdinalIgnoreCase)) return null;
        return !parent.Name.Equals("good", StringComparison.OrdinalIgnoreCase);
    }
}
