using System.IO;
using System.Windows;
using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>
/// 화면 시뮬레이터: 웹캠이 모니터의 '보여 주는 창'을 찍는 방식으로 컨베이어를 흉내 낸다.
/// (영역 지정 → 보여 주는 창 열기 → 자동 촬영으로 학습 사진 만들기 / 시뮬레이터 연결로 실시간 판정)
/// </summary>
public partial class MainWindow
{
    private WebcamSource? _webcam;
    private DisplayWindow? _display;
    private CancellationTokenSource? _autoLoop;

    private static string? ExposureFile => LaunchOptions.FindUp("data") is { } d ? Path.Combine(d, "camera_exposure.json") : null;

    private static string? RoiFile => LaunchOptions.FindUp("data") is { } d ? Path.Combine(d, "camera_roi.json") : null;

    private void ApplySavedRoi(WebcamSource cam)
    {
        cam.Roi = RoiFile == null ? null : CameraRoi.Load(RoiFile);
        UpdateSimText();
    }

    private void UpdateSimText()
    {
        string roi = _webcam == null ? "웹캠 미연결"
            : _webcam.Roi is { } r ? $"영역 지정됨 (x {r.X:P0}, y {r.Y:P0}, 크기 {r.W:P0})" : "영역 미지정(가운데 정사각형 사용)";
        SimText.Text = $"{roi} · 보여 주는 창 {(_display == null ? "닫힘" : "열림")}";
    }

    private async void RoiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_webcam == null) { StatusText.Text = "먼저 '웹캠 연결'을 눌러 웹캠을 연결하세요."; return; }
        StopLoop();
        var dlg = new RoiWindow(_webcam, _webcam.Roi, _display ?? OpenDisplay()) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _webcam.Roi = dlg.Result;
        try
        {
            if (RoiFile is { } f)
            {
                if (dlg.Result is { } roi) roi.Save(f);
                else if (File.Exists(f)) File.Delete(f);
            }
        }
        catch (Exception ex) { StatusText.Text = "영역 저장 오류: " + ex.Message; }
        UpdateSimText();
        await Task.CompletedTask;
    }

    private void DisplayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_display != null) { _display.Close(); return; }
        OpenDisplay();
    }

    private DisplayWindow OpenDisplay()
    {
        var d = new DisplayWindow(_options.Background);
        d.Closed += (_, _) => { _display = null; DisplayButton.Content = "보여 주는 창 열기"; UpdateSimText(); };
        _display = d;
        d.Show();
        DisplayButton.Content = "보여 주는 창 닫기";
        UpdateSimText();
        return d;
    }

    /// <summary>시뮬레이터 연결: 시험용 사진을 보여 주는 창에 띄우고 웹캠으로 찍어 판정한다(정답은 사진 폴더 이름에서).</summary>
    private void SimConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_webcam == null) { StatusText.Text = "먼저 '웹캠 연결'을 눌러 웹캠을 연결하세요."; return; }
        if (_webcam.Roi == null) { StatusText.Text = "먼저 '영역 지정'으로 검사 사진이 보이는 부분을 지정하세요."; return; }
        var folder = _options.Folder ?? LaunchOptions.FindUp("data", "mvtec", "metal_nut", "test");
        if (folder == null) { StatusText.Text = "시험용 사진 폴더를 찾지 못했습니다. 폴더 선택으로 지정하세요."; return; }
        try
        {
            var display = _display ?? OpenDisplay();
            SetSource(new SimulatedLineSource(new FolderCameraSource(folder, _options.Seed), _webcam, display));
            StatusText.Text = "시뮬레이터 연결됨 · 시작을 누르면 사진을 띄워 웹캠으로 찍고 판정합니다.";
        }
        catch (Exception ex) { StatusText.Text = "시뮬레이터 오류: " + ex.Message; }
    }

    /// <summary>자동 촬영: 원본 사진(train/good, test/…)을 차례로 띄워 웹캠으로 찍고, 같은 폴더 구조로 저장한다. 중간에 멈춰도 이어서 찍는다.</summary>
    private async void AutoCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (_autoLoop != null) { _autoLoop.Cancel(); return; }
        if (_webcam == null) { StatusText.Text = "먼저 '웹캠 연결'을 눌러 웹캠을 연결하세요."; return; }
        if (_webcam.Roi == null) { StatusText.Text = "먼저 '영역 지정'으로 검사 사진이 보이는 부분을 지정하세요."; return; }
        var name = ItemNameBox.Text.Trim();
        if (!ImageFiles.IsValidItemName(name)) { StatusText.Text = "품목 이름은 영문·숫자·_·- 만, 40자까지 쓸 수 있습니다."; return; }
        var dataRoot = LaunchOptions.FindUp("data");
        var sourceRoot = LaunchOptions.FindUp("data", "mvtec", "metal_nut");
        if (dataRoot == null || sourceRoot == null) { StatusText.Text = "data/mvtec/metal_nut 폴더를 찾지 못했습니다."; return; }

        StopLoop();
        var cam = _webcam;
        var display = _display ?? OpenDisplay();
        var destRoot = Path.Combine(dataRoot, "custom", name);
        _autoLoop = new CancellationTokenSource();
        var ct = _autoLoop.Token;
        AutoCaptureButton.Content = "■ 자동 촬영 정지";
        int done = 0, total = 0;
        try
        {
            var plan = await Task.Run(() => DatasetCapture.Plan(sourceRoot, destRoot), ct);
            total = plan.Count;
            if (total == 0) { StatusText.Text = $"이미 모두 촬영돼 있습니다: {destRoot}"; return; }
            foreach (var pair in plan)
            {
                ct.ThrowIfCancellationRequested();
                var (rgb, w, h) = await Task.Run(() => ImagePreprocessor.LoadRgb(pair.SourceFile), ct);
                display.ShowFrame(new Frame(rgb, w, h, "", null));
                await Task.Delay(700, ct); // 화면 전환·웹캠 노출 안정 대기
                var shot = await Task.Run(() => cam.Next(), ct) ?? throw new InvalidOperationException("웹캠에서 사진을 받지 못했습니다.");
                await Task.Run(() => ImageFiles.SavePng(pair.DestFile, shot.Rgb, shot.Width, shot.Height), ct);
                done++;
                OriginalImage.Source = HeatmapRenderer.CroppedView(shot, new InspectorConfig { Resize = 256, Crop = 256 });
                HeatImage.Source = null;
                IdleText.Visibility = Visibility.Collapsed;
                FrameName.Text = Path.GetRelativePath(destRoot, pair.DestFile);
                CaptureText.Text = $"  자동 촬영 {done}/{total}";
                StatusText.Text = $"저장 위치: {destRoot}";
            }
            StatusText.Text = $"자동 촬영 완료: {done}장 저장 ({destRoot})";
        }
        catch (OperationCanceledException) { StatusText.Text = $"자동 촬영 정지: {done}/{total}장 저장됨. 다시 누르면 이어서 찍습니다."; }
        catch (Exception ex) { StatusText.Text = "자동 촬영 오류: " + ex.Message; }
        finally
        {
            _autoLoop = null;
            AutoCaptureButton.Content = "▶ 자동 촬영 시작";
        }
    }
}
