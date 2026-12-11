using System.IO;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace VisionInspector.Core;

/// <summary>
/// USB 웹캠 (Windows 자체 카메라 기능 사용, 외부 패키지 없음).
/// Open·Next 는 기다리는 동작이라 화면 스레드에서 직접 부르지 말고 Task.Run 안에서 부를 것.
/// 가로로 긴 화면은 가운데 정사각형만 잘라 쓴다(학습 사진이 정사각형).
/// </summary>
public sealed class WebcamSource : ICameraSource, IDisposable
{
    private readonly MediaCapture _capture;
    private int _counter;

    public string Description { get; }

    /// <summary>노출 고정 결과 설명(예: "노출 20.0ms · 화이트밸런스 4600K (저장된 값 사용)"). 고정하지 않았으면 null.</summary>
    public string? ExposureStatus { get; private set; }

    /// <summary>검사 대상이 보이는 영역. 없으면 화면 가운데 정사각형.</summary>
    public CameraRoi? Roi { get; set; }

    private WebcamSource(MediaCapture capture, string name)
    {
        _capture = capture;
        Description = $"웹캠 {name}";
    }

    /// <summary>지금 연결돼 있는 웹캠 목록(이름, 장치 ID).</summary>
    public static IReadOnlyList<(string Id, string Name)> ListDevices() =>
        DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask().GetAwaiter().GetResult()
            .Select(d => (d.Id, d.Name)).ToList();

    /// <param name="exposureFile">null이 아니면 자동 노출·화이트밸런스를 끄고 이 파일의 값(없으면 지금 값)으로 고정한다.</param>
    public static WebcamSource Open(string deviceId, string name, string? exposureFile = null, bool lockExposure = true)
    {
        var capture = new MediaCapture();
        try
        {
            capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
            }).AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            capture.Dispose();
            throw;
        }
        TrySetBestResolution(capture);
        var cam = new WebcamSource(capture, name);
        if (lockExposure) cam.ExposureStatus = CameraExposure.Lock(capture, exposureFile);
        return cam;
    }

    /// <summary>기본값이 낮은 해상도(예: 320×240)라서, 1280 폭 이하 중 가장 큰 사진 크기로 바꿔 본다. 실패하면 기본값 그대로.</summary>
    private static void TrySetBestResolution(MediaCapture capture)
    {
        try
        {
            var best = capture.VideoDeviceController.GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                .OfType<VideoEncodingProperties>()
                .Where(p => p.Width <= 1280 && p.Height >= 240)
                .OrderByDescending(p => (long)p.Width * p.Height)
                .FirstOrDefault();
            if (best != null)
                capture.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.Photo, best).AsTask().GetAwaiter().GetResult();
        }
        catch { /* 해상도 선택에 실패해도 기본 설정으로 계속 */ }
    }

    private (byte[] Rgb, int Width, int Height) CaptureRaw()
    {
        using var mem = new InMemoryRandomAccessStream();
        _capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreatePng(), mem).AsTask().GetAwaiter().GetResult();
        mem.Seek(0);
        return ImagePreprocessor.LoadRgb(mem.AsStreamForRead());
    }

    /// <summary>자르지 않은 전체 화면 (영역 지정 창에서 보여 주는 용도).</summary>
    public Frame GrabFull()
    {
        var (rgb, w, h) = CaptureRaw();
        return new Frame(rgb, w, h, "full", null);
    }

    public Frame? Next()
    {
        var (rgb, w, h) = CaptureRaw();
        byte[] outRgb; int ow, oh;
        if (Roi is { } roi)
        {
            var (x, y, cw, ch) = roi.ToPixels(w, h);
            outRgb = ImagePreprocessor.CropRegion(rgb, w, h, x, y, cw, ch);
            // 영역이 정사각형이 아니면 가운데 정사각형만 남긴다(학습 사진이 정사각형)
            (outRgb, int size) = ImagePreprocessor.CenterSquare(outRgb, cw, ch);
            ow = oh = size;
        }
        else
        {
            (outRgb, int size) = ImagePreprocessor.CenterSquare(rgb, w, h);
            ow = oh = size;
        }
        return new Frame(outRgb, ow, oh, $"cam{++_counter:D4}", null);
    }

    /// <summary>웹캠이 지원하는 조절 항목 점검용(진단).</summary>
    public string DebugControls()
    {
        var c = _capture.VideoDeviceController;
        return $"Exposure {c.ExposureControl.Supported}, ExpComp {c.ExposureCompensationControl.Supported}, WB {c.WhiteBalanceControl.Supported}, Brightness {c.Brightness.Capabilities.Supported}, Contrast {c.Contrast.Capabilities.Supported}, Focus {c.FocusControl.Supported}, ISO {c.IsoSpeedControl.Supported}";
    }

    public void Dispose() => _capture.Dispose();
}
