namespace VisionInspector.Core;

/// <summary>모델 출력(조각 격자 28×28 거리) → 224×224 불량 지도(부드럽게) → 이미지 점수(최댓값).</summary>
public static class ScorePostProcessor
{
    /// <summary>쌍선형 확대의 가중치 (align_corners=False 방식).</summary>
    private static (int I0, int I1, float F)[] UpsampleTable(int inSize, int outSize)
    {
        var t = new (int, int, float)[outSize];
        for (int i = 0; i < outSize; i++)
        {
            double src = Math.Max((i + 0.5) * inSize / outSize - 0.5, 0.0);
            int i0 = Math.Min((int)Math.Floor(src), inSize - 1);
            int i1 = Math.Min(i0 + 1, inSize - 1);
            t[i] = (i0, i1, (float)(src - i0));
        }
        return t;
    }

    private static int Reflect(int i, int n) => i < 0 ? -i : i >= n ? 2 * (n - 1) - i : i;

    /// <returns>size×size 지도(행 우선)와 그 최댓값</returns>
    public static (float[] Map, float Max) Process(float[] patch, int grid, int size, float sigma)
    {
        var table = UpsampleTable(grid, size);
        var up = new float[size * size];
        for (int y = 0; y < size; y++)
        {
            var (y0, y1, fy) = table[y];
            for (int x = 0; x < size; x++)
            {
                var (x0, x1, fx) = table[x];
                float top = patch[y0 * grid + x0] * (1 - fx) + patch[y0 * grid + x1] * fx;
                float bot = patch[y1 * grid + x0] * (1 - fx) + patch[y1 * grid + x1] * fx;
                up[y * size + x] = top * (1 - fy) + bot * fy;
            }
        }

        int k = (int)(4 * sigma) * 2 + 1, half = k / 2;
        var g = new float[k];
        float gsum = 0;
        for (int i = 0; i < k; i++) { float a = i - half; g[i] = MathF.Exp(-(a * a) / (2 * sigma * sigma)); gsum += g[i]; }
        for (int i = 0; i < k; i++) g[i] /= gsum;

        var tmp = new float[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float s = 0;
                for (int i = 0; i < k; i++) s += g[i] * up[y * size + Reflect(x + i - half, size)];
                tmp[y * size + x] = s;
            }
        var map = new float[size * size];
        float max = float.MinValue;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float s = 0;
                for (int i = 0; i < k; i++) s += g[i] * tmp[Reflect(y + i - half, size) * size + x];
                map[y * size + x] = s;
                if (s > max) max = s;
            }
        return (map, max);
    }
}
