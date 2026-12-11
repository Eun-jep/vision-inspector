using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace VisionInspector.Core;

public sealed record InspectionResult(float Score, bool IsDefect, float Threshold, float[] Map, int MapSize);

/// <summary>한 품목(models/품목/)의 모델을 불러 사진 한 장을 판정한다.</summary>
public sealed class OnnxInspector : IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _inputName;

    public InspectorConfig Config { get; }
    public float Threshold { get; set; }

    public OnnxInspector(string modelDir)
    {
        Config = InspectorConfig.Load(Path.Combine(modelDir, "config.json"));
        Threshold = Config.Threshold;
        var modelPath = Path.Combine(modelDir, "model.onnx");
        if (!File.Exists(modelPath)) throw new FileNotFoundException("모델 파일이 없습니다.", modelPath);
        _session = new InferenceSession(modelPath);
        _inputName = _session.InputMetadata.Keys.First();
    }

    /// <summary>이미 전처리된 입력(3×Crop×Crop) → 조각 격자 거리 (PatchGrid²개). 기준 값 비교용.</summary>
    public float[] RunPatchDistances(float[] input)
    {
        int c = Config.Crop;
        if (input.Length != 3 * c * c) throw new ArgumentException("입력 크기가 맞지 않습니다.", nameof(input));
        var tensor = new DenseTensor<float>(input, [1, 3, c, c]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, tensor)]);
        return results.First().AsEnumerable<float>().ToArray();
    }

    public InspectionResult Inspect(float[] input)
    {
        var patch = RunPatchDistances(input);
        var (map, max) = ScorePostProcessor.Process(patch, Config.PatchGrid, Config.Crop, Config.GaussianSigma);
        return new InspectionResult(max, max > Threshold, Threshold, map, Config.Crop);
    }

    public InspectionResult Inspect(Frame frame) =>
        Inspect(ImagePreprocessor.Prepare(frame.Rgb, frame.Width, frame.Height, Config));

    public InspectionResult Inspect(string imagePath) => Inspect(ImagePreprocessor.Prepare(imagePath, Config));

    public void Dispose() => _session.Dispose();
}
