using System.Globalization;
using System.IO;
using System.Text;

namespace VisionInspector.Core;

/// <summary>
/// 검사 이력을 파일로 남긴다. 한 번의 검사 세션이 폴더 하나:
///   history/20261208_145700_nut_cam/inspections.csv   (검사 한 건당 한 줄)
///   history/20261208_145700_nut_cam/ng/0007_xxx.png   (불량으로 판정한 사진)
/// 폴더는 첫 기록을 쓸 때 만든다(아무것도 검사하지 않으면 빈 폴더가 생기지 않는다).
/// CSV의 판정은 '그때의 기준선'으로 한 것이며, 나중에 기준선을 바꿔도 기록은 바뀌지 않는다.
/// </summary>
public sealed class InspectionLog
{
    public const string CsvName = "inspections.csv";
    private const string Header = "번호,시각,파일,점수,기준선,판정,정답,결과,처리시간ms,모델";

    private readonly string _model;
    private bool _created;

    public string Folder { get; }
    public string CsvPath => Path.Combine(Folder, CsvName);
    public string NgFolder => Path.Combine(Folder, "ng");

    public InspectionLog(string historyRoot, string model, DateTime startedAt)
    {
        _model = Sanitize(model);
        Folder = Path.Combine(historyRoot, $"{startedAt:yyyyMMdd_HHmmss}_{_model}");
    }

    /// <summary>한 건을 CSV에 덧붙이고, 불량이면 사진도 저장한다. 사진 저장에 실패해도 CSV 기록은 남는다.</summary>
    public void Append(InspectionRecord record, float threshold, Frame frame)
    {
        if (!_created)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CsvPath, Header + "\n", new UTF8Encoding(true));   // BOM: 엑셀에서 한글이 깨지지 않게
            _created = true;
        }
        bool defect = InspectionStats.IsDefect(record.Score, threshold);
        File.AppendAllText(CsvPath, FormatLine(record, threshold, _model) + "\n", new UTF8Encoding(false));
        if (defect)
        {
            var safe = Sanitize(Path.GetFileNameWithoutExtension(record.Name));
            ImageFiles.SavePng(Path.Combine(NgFolder, $"{record.Number:D4}_{safe}.png"), frame.Rgb, frame.Width, frame.Height);
        }
    }

    /// <summary>CSV 한 줄. 판정·결과 규칙은 화면과 같다(정답을 모르면 '-').</summary>
    public static string FormatLine(InspectionRecord r, float threshold, string model)
    {
        bool defect = InspectionStats.IsDefect(r.Score, threshold);
        string truth = r.TruthIsDefect is bool t ? (t ? "NG" : "OK") : "-";
        string match = r.TruthIsDefect is bool tt ? (tt == defect ? "일치" : defect ? "오검출" : "미검출") : "-";
        var inv = CultureInfo.InvariantCulture;
        return string.Join(',',
            r.Number.ToString(inv),
            r.Time.ToString("yyyy-MM-dd HH:mm:ss", inv),
            Escape(r.Name),
            r.Score.ToString("F4", inv),
            threshold.ToString("F4", inv),
            defect ? "NG" : "OK",
            truth, match,
            r.Milliseconds.ToString("F0", inv),
            Escape(model));
    }

    private static string Escape(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>파일·폴더 이름에 쓸 수 없는 문자를 밑줄로 바꾼다.</summary>
    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
        return sb.Length == 0 ? "_" : sb.ToString();
    }
}
