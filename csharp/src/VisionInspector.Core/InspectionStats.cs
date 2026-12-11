namespace VisionInspector.Core;

/// <summary>검사 한 건의 기록. 판정은 점수와 '그때그때의 기준선'으로 다시 계산한다.</summary>
public sealed record InspectionRecord(int Number, DateTime Time, string Name, float Score, bool? TruthIsDefect, double Milliseconds);

public readonly record struct StatsSummary(int Total, int Ok, int Ng, int Compared, int Correct, int FalseAlarm, int Missed)
{
    /// <summary>양품률(%). 검사한 게 없으면 0.</summary>
    public double YieldPercent => Total == 0 ? 0 : 100.0 * Ok / Total;
}

/// <summary>기록을 쌓아 두고, 기준선(임계값)을 바꾸면 집계를 즉시 다시 계산한다.</summary>
public sealed class InspectionStats
{
    private readonly List<InspectionRecord> _records = [];

    public IReadOnlyList<InspectionRecord> Records => _records;

    public void Add(InspectionRecord record) => _records.Add(record);
    public void Clear() => _records.Clear();

    public static bool IsDefect(float score, float threshold) => score > threshold;

    /// <summary>FalseAlarm = 정상인데 불량 판정(오검출), Missed = 불량인데 정상 판정(미검출). 정답을 아는 건만 비교.</summary>
    public StatsSummary Summarize(float threshold)
    {
        int ok = 0, ng = 0, compared = 0, correct = 0, fa = 0, missed = 0;
        foreach (var r in _records)
        {
            bool defect = IsDefect(r.Score, threshold);
            if (defect) ng++; else ok++;
            if (r.TruthIsDefect is bool truth)
            {
                compared++;
                if (truth == defect) correct++;
                else if (defect) fa++;
                else missed++;
            }
        }
        return new StatsSummary(_records.Count, ok, ng, compared, correct, fa, missed);
    }
}
