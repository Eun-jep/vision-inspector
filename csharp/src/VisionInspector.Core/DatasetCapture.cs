using System.IO;

namespace VisionInspector.Core;

/// <summary>원본 데이터셋의 한 장을 화면에 띄워 웹캠으로 찍어서 저장할 때의 (원본 파일 → 저장할 파일) 한 쌍.</summary>
public sealed record CapturePair(string SourceFile, string DestFile, bool? TruthIsDefect);

public static class DatasetCapture
{
    /// <summary>
    /// 원본 폴더(train/good, test/종류)의 사진을 같은 폴더 구조 그대로 저장할 계획을 만든다.
    /// ground_truth 등 다른 폴더는 건너뛰고, 이미 저장된 파일은 건너뛰어(이어 찍기) 중간에 멈춰도 처음부터 다시 하지 않는다.
    /// </summary>
    public static List<CapturePair> Plan(string sourceRoot, string destRoot, bool skipExisting = true)
    {
        if (!Directory.Exists(sourceRoot)) throw new DirectoryNotFoundException($"원본 폴더가 없습니다: {sourceRoot}");
        var pairs = new List<CapturePair>();
        foreach (var part in new[] { "train", "test" })
        {
            var partDir = Path.Combine(sourceRoot, part);
            if (!Directory.Exists(partDir)) continue;
            foreach (var kindDir in Directory.EnumerateDirectories(partDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string kind = Path.GetFileName(kindDir);
                foreach (var file in Directory.EnumerateFiles(kindDir, "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var dest = Path.Combine(destRoot, part, kind, Path.GetFileName(file));
                    if (skipExisting && File.Exists(dest)) continue;
                    pairs.Add(new CapturePair(file, dest, part == "test" ? !kind.Equals("good", StringComparison.OrdinalIgnoreCase) : false));
                }
            }
        }
        return pairs;
    }
}
