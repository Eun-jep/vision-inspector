using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisionInspector.Core;

/// <summary>models/품목/config.json 내용. 전처리·후처리 값은 Python 학습 때와 같아야 한다.</summary>
public sealed class InspectorConfig
{
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("resize")] public int Resize { get; set; }
    [JsonPropertyName("crop")] public int Crop { get; set; }
    [JsonPropertyName("mean")] public float[] Mean { get; set; } = [];
    [JsonPropertyName("std")] public float[] Std { get; set; } = [];
    [JsonPropertyName("patch_grid")] public int PatchGrid { get; set; }
    [JsonPropertyName("gaussian_sigma")] public float GaussianSigma { get; set; }
    [JsonPropertyName("threshold")] public float Threshold { get; set; }

    public static InspectorConfig Load(string path)
    {
        var cfg = JsonSerializer.Deserialize<InspectorConfig>(File.ReadAllText(path))
                  ?? throw new InvalidDataException($"설정 파일을 읽지 못했습니다: {path}");
        if (cfg.Resize <= 0 || cfg.Crop <= 0 || cfg.Crop > cfg.Resize || cfg.PatchGrid <= 0
            || cfg.Mean.Length != 3 || cfg.Std.Length != 3)
            throw new InvalidDataException($"설정 값이 올바르지 않습니다: {path}");
        return cfg;
    }
}
