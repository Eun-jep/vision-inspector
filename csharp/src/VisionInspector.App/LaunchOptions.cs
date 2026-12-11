using System.IO;

namespace VisionInspector.App;

/// <summary>
/// 실행 옵션. --model 폴더, --folder 사진 폴더, --background(화면 밖에서 실행, 포커스 안 가져감),
/// --screenshot 파일 --frames N (N장 검사 후 화면을 PNG로 저장하고 종료), --interval 밀리초, --seed 섞기 시드
/// </summary>
public sealed record LaunchOptions(string? ModelDir, string? Folder, bool Background, string? Screenshot, int Frames, int IntervalMs, int Seed)
{
    public static LaunchOptions Parse(string[] args)
    {
        string? model = null, folder = null, shot = null;
        bool bg = false;
        int frames = 12, interval = 400, seed = 7;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 뒤에 값이 필요합니다.");
            switch (args[i])
            {
                case "--model": model = Next(); break;
                case "--folder": folder = Next(); break;
                case "--background": bg = true; break;
                case "--screenshot": shot = Next(); bg = true; break;
                case "--frames": frames = int.Parse(Next()); break;
                case "--interval": interval = int.Parse(Next()); break;
                case "--seed": seed = int.Parse(Next()); break;
                default: throw new ArgumentException($"알 수 없는 옵션: {args[i]}");
            }
        }
        return new LaunchOptions(model, folder, bg, shot, frames, interval, seed);
    }

    /// <summary>실행 파일 위치에서 위로 올라가며 models/품목 폴더를 찾는다.</summary>
    public static string? FindUp(params string[] relative)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine([d.FullName, .. relative]);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }
}
