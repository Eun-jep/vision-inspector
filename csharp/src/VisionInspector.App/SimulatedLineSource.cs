using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>
/// 화면 시뮬레이터: 데이터셋 사진 한 장을 보여 주는 창에 띄우고, 잠깐 기다린 뒤 웹캠으로 그 창을 찍어 돌려준다.
/// 어떤 사진이 정상/불량인지 알고 있으므로 정답(TruthIsDefect)도 그대로 전달한다. Next()는 기다리는 동작이라 Task.Run 안에서 부를 것.
/// </summary>
public sealed class SimulatedLineSource : ICameraSource
{
    private readonly ICameraSource _images;
    private readonly WebcamSource _camera;
    private readonly DisplayWindow _display;
    private readonly int _settleMs;

    public string Description { get; }

    public SimulatedLineSource(ICameraSource images, WebcamSource camera, DisplayWindow display, int settleMs = 700)
    {
        _images = images; _camera = camera; _display = display; _settleMs = settleMs;
        Description = $"화면 시뮬레이터: {images.Description} → 웹캠 촬영";
    }

    public Frame? Next()
    {
        var image = _images.Next();
        if (image == null) return null;
        _display.Dispatcher.Invoke(() => _display.ShowFrame(image));
        Thread.Sleep(_settleMs); // 화면이 바뀌고 웹캠 노출이 맞춰질 시간
        var shot = _camera.Next();
        return shot == null ? null : new Frame(shot.Rgb, shot.Width, shot.Height, image.Name, image.TruthIsDefect);
    }
}
