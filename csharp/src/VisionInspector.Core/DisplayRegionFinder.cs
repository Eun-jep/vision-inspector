namespace VisionInspector.Core;

/// <summary>찾은 '보여 주는 창' 위치. Box는 달라진 부분 전체의 사각형, Roi는 그 가운데의 정사각형.</summary>
public sealed record DisplayRegion(CameraRoi Roi, int BoxX, int BoxY, int BoxW, int BoxH, bool TouchesEdge);

/// <summary>
/// 웹캠 화면에서 '보여 주는 창'이 어디 있는지 자동으로 찾는다.
/// 창을 검게 했을 때와 하얗게 했을 때의 사진을 비교하면, 달라진 부분이 바로 그 창이다
/// (화면의 다른 내용은 두 경우에 같으므로 사라진다).
/// 웹캠의 자동 밝기 조절 때문에 사진 전체가 서서히 밝아지거나 어두워지는 것을 지우려고,
/// 검정·흰색을 검 흰 흰 검 검 흰 흰 검 순서로 여러 번 찍어 평균을 비교하는 방식도 지원한다.
/// </summary>
public static class DisplayRegionFinder
{
    /// <summary>검정 사진 한 장과 흰색 사진 한 장으로 찾는다. 못 찾으면 null.</summary>
    public static CameraRoi? FindSquare(byte[] dark, byte[] bright, int width, int height, double shrink = 0.94, int diffThreshold = 40)
        => Find([dark], [bright], width, height, shrink, diffThreshold)?.Roi;

    /// <summary>
    /// 여러 장씩의 검정 사진·흰색 사진으로 찾는다(각각 평균을 낸 뒤 비교).
    /// 기준선은 '가장 많이 달라진 정도의 절반'이라, 전체가 조금 밝아지는 변화는 걸러진다.
    /// </summary>
    public static DisplayRegion? Find(IReadOnlyList<byte[]> darks, IReadOnlyList<byte[]> brights, int width, int height,
                                      double shrink = 0.94, int minDiff = 40)
    {
        if (darks.Count == 0 || brights.Count == 0) throw new ArgumentException("사진이 없습니다.");
        int n = width * height * 3;
        if (darks.Any(d => d.Length != n) || brights.Any(b => b.Length != n)) throw new ArgumentException("사진 크기가 맞지 않습니다.");

        var diff = new float[width * height];
        for (int p = 0; p < diff.Length; p++)
        {
            float d = 0, b = 0;
            foreach (var f in darks) d += f[p * 3] + f[p * 3 + 1] + f[p * 3 + 2];
            foreach (var f in brights) b += f[p * 3] + f[p * 3 + 1] + f[p * 3 + 2];
            diff[p] = b / (brights.Count * 3f) - d / (darks.Count * 3f);
        }

        // 기준선: 최소 minDiff, 그리고 '위쪽 2% 변화량'의 절반 (전체 밝기 변화가 있어도 진짜 창만 남기려는 것)
        var sorted = (float[])diff.Clone();
        Array.Sort(sorted);
        float top = sorted[(int)(sorted.Length * 0.98)];
        float threshold = Math.Max(minDiff, top * 0.5f);

        var rows = new int[height];
        var cols = new int[width];
        long total = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (diff[y * width + x] > threshold) { rows[y]++; cols[x]++; total++; }
        if (total < width * height / 200) return null; // 달라진 곳이 전체의 0.5%도 안 됨

        // 점 몇 개(잡음)가 영역을 키우지 않도록, 가장 많이 달라진 줄/열의 25% 이상인 곳만 인정
        int rowMax = rows.Max(), colMax = cols.Max();
        int y0 = Array.FindIndex(rows, c => c >= rowMax / 4.0), y1 = Array.FindLastIndex(rows, c => c >= rowMax / 4.0);
        int x0 = Array.FindIndex(cols, c => c >= colMax / 4.0), x1 = Array.FindLastIndex(cols, c => c >= colMax / 4.0);
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        if (bw < CameraRoi.MinPixels || bh < CameraRoi.MinPixels) return null;

        double side = Math.Min(bw, bh) * shrink;
        double cx = x0 + bw / 2.0, cy = y0 + bh / 2.0;
        double left = Math.Clamp(cx - side / 2, 0, width - side), top2 = Math.Clamp(cy - side / 2, 0, height - side);
        var roi = new CameraRoi(left / width, top2 / height, side / width, side / height);
        bool touches = x0 <= 1 || y0 <= 1 || x1 >= width - 2 || y1 >= height - 2;
        return new DisplayRegion(roi, x0, y0, bw, bh, touches);
    }
}
