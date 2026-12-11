using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>목록에 보여 줄 한 줄. 판정은 그때의 기준선으로 계산한 값.</summary>
public sealed record HistoryRow(int Number, string Time, string Name, string Score, string Verdict, string Truth, string Match, string Ms);

public partial class MainWindow : Window
{
    private static readonly Brush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0xCC, 0x71)));
    private static readonly Brush NgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE7, 0x4C, 0x3C)));
    private static readonly Brush IdleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x52)));
    private static readonly Brush IdleTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x96, 0xA8)));

    private readonly LaunchOptions _options;
    private readonly InspectionStats _stats = new();
    private OnnxInspector? _inspector;
    private ICameraSource? _source;
    private CancellationTokenSource? _loop;
    private bool _ready, _busy;
    private int _counter;
    private float _threshold = 2.0f;
    private float[]? _lastMap;
    private int _lastMapSize;
    private float? _lastScore;

    public MainWindow(LaunchOptions options)
    {
        _options = options;
        InitializeComponent();
        if (options.Background)
        {
            // 화면 밖에서 실행: 다른 작업을 방해하지 않는다
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -4000; Top = 60;
            ShowActivated = false;
            ShowInTaskbar = false;
        }
        _ready = true;
        IntervalSlider.Value = options.IntervalMs;
        UpdateIntervalText();
        Loaded += async (_, _) => await InitializeAsync();
        Closing += (_, _) => { _loop?.Cancel(); _captureLoop?.Cancel(); _inspector?.Dispose(); _webcam?.Dispose(); _display?.Close(); _autoLoop?.Cancel(); };
    }

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    private async Task InitializeAsync()
    {
        try
        {
            var modelDir = _options.ModelDir ?? LaunchOptions.FindUp("models", "metal_nut")
                ?? throw new DirectoryNotFoundException("models/metal_nut 폴더를 찾지 못했습니다. --model 로 지정하세요.");
            var folder = _options.Folder ?? LaunchOptions.FindUp("data", "mvtec", "metal_nut", "test");
            FillModelBox(modelDir);
            StatusText.Text = "모델을 불러오는 중…";
            await LoadModelAsync(modelDir);
            if (folder != null) SetSource(new FolderCameraSource(folder, _options.Seed));
            RefreshAll();
            if (_options.Screenshot != null) await RunScreenshotAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "시작 오류: " + ex.Message;
            if (_options.Screenshot != null) { await Console.Error.WriteLineAsync(ex.ToString()); Application.Current.Shutdown(2); }
        }
    }

    private bool _fillingModels;
    private InspectionLog? _log;   // 이번 검사 세션의 이력 파일(첫 검사 때 만든다)
    private string _modelDir = "";

    /// <summary>models 폴더 안에서 model.onnx가 있는 품목을 목록에 넣고 현재 모델을 고른다.</summary>
    private void FillModelBox(string currentDir)
    {
        _fillingModels = true;
        try
        {
            ModelBox.Items.Clear();
            var parent = Path.GetDirectoryName(Path.GetFullPath(currentDir));
            var dirs = parent != null && Directory.Exists(parent)
                ? Directory.GetDirectories(parent).Where(d => File.Exists(Path.Combine(d, "model.onnx"))).OrderBy(d => d).ToList()
                : new List<string>();
            if (!dirs.Contains(Path.GetFullPath(currentDir), StringComparer.OrdinalIgnoreCase)) dirs.Add(Path.GetFullPath(currentDir));
            foreach (var d in dirs)
                ModelBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = Path.GetFileName(d), Tag = d });
            for (int i = 0; i < ModelBox.Items.Count; i++)
                if (string.Equals((string)((System.Windows.Controls.ComboBoxItem)ModelBox.Items[i]).Tag, Path.GetFullPath(currentDir), StringComparison.OrdinalIgnoreCase))
                    ModelBox.SelectedIndex = i;
        }
        finally { _fillingModels = false; }
    }

    private async Task LoadModelAsync(string modelDir)
    {
        var loaded = await Task.Run(() => new OnnxInspector(modelDir));
        var old = _inspector;
        _inspector = loaded;
        _modelDir = Path.GetFullPath(modelDir);
        old?.Dispose();
        _threshold = loaded.Config.Threshold;
        ThresholdSlider.Value = _threshold;
        ThresholdText.Text = _threshold.ToString("F2");
        StatusText.Text = $"품목 {loaded.Config.Category} · 모델 {modelDir}";
    }

    private async void ModelBox_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_fillingModels || !_ready || ModelBox.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string dir }) return;
        if (string.Equals(Path.GetFullPath(dir), _modelDir, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            StopLoop();
            ModelBox.IsEnabled = false;
            StatusText.Text = "모델을 바꾸는 중…";
            while (_busy) await Task.Delay(50);   // 검사 중인 한 장이 끝나기를 기다린다
            _stats.Clear(); _counter = 0; _log = null; _lastMap = null; _lastScore = null;
            OriginalImage.Source = null; HeatImage.Source = null;
            IdleText.Visibility = Visibility.Visible; FrameName.Text = "";
            await LoadModelAsync(dir);
            RefreshAll();
        }
        catch (Exception ex) { StatusText.Text = "모델 변경 오류: " + ex.Message; }
        finally { ModelBox.IsEnabled = true; }
    }

    private void SetSource(ICameraSource source)
    {
        _source = source;
        SourceText.Text = source.Description;
        _stats.Clear();
        _counter = 0;
        _log = null;
        _lastMap = null; _lastScore = null;
        OriginalImage.Source = null; HeatImage.Source = null;
        IdleText.Visibility = Visibility.Visible;
        FrameName.Text = "";
        RefreshAll();
    }

    // ---------- 검사 한 장 ----------
    private async Task ProcessOneAsync()
    {
        if (_busy || _inspector == null || _source == null) return;
        _busy = true;
        try
        {
            var inspector = _inspector; var source = _source;
            var (frame, result, ms) = await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var f = source.Next() ?? throw new InvalidOperationException("카메라에서 사진을 받지 못했습니다.");
                var r = inspector.Inspect(f);
                return (f, r, sw.Elapsed.TotalMilliseconds);
            });
            OriginalImage.Source = HeatmapRenderer.CroppedView(frame, _inspector.Config);
            IdleText.Visibility = Visibility.Collapsed;
            FrameName.Text = frame.Name;
            _lastMap = result.Map; _lastMapSize = result.MapSize; _lastScore = result.Score;
            var record = new InspectionRecord(++_counter, DateTime.Now, frame.Name, result.Score, frame.TruthIsDefect, ms);
            _stats.Add(record);
            SaveHistory(record, frame);
            RefreshAll();
        }
        catch (Exception ex)
        {
            StatusText.Text = "검사 오류: " + ex.Message;
            StopLoop();
        }
        finally { _busy = false; }
    }

    /// <summary>검사 한 건을 이력 파일에 남긴다. 저장이 실패해도 검사는 계속한다.</summary>
    private void SaveHistory(InspectionRecord record, Frame frame)
    {
        try
        {
            if (_log == null)
            {
                var root = LaunchOptions.FindUp("models") is { } m ? Path.Combine(Path.GetDirectoryName(m)!, "history") : null;
                if (root == null || _inspector == null) return;
                _log = new InspectionLog(root, _inspector.Config.Category, record.Time);
                StatusText.Text = $"검사 이력 저장 중: {_log.Folder}";
            }
            _log.Append(record, _threshold, frame);
        }
        catch (Exception ex) { StatusText.Text = "이력 저장 오류(검사는 계속): " + ex.Message; }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ProcessOneAsync();
                await Task.Delay((int)IntervalSlider.Value, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop = null;
        StartButton.Content = "▶ 시작";
    }

    // ---------- 화면 갱신 ----------
    private void RefreshAll()
    {
        UpdateHeat();
        UpdateVerdict();
        var s = _stats.Summarize(_threshold);
        TotalText.Text = s.Total.ToString();
        OkText.Text = s.Ok.ToString();
        NgText.Text = s.Ng.ToString();
        YieldText.Text = s.Total == 0 ? "-" : $"{s.YieldPercent:F0}%";
        AccuracyText.Text = s.Compared == 0
            ? "정답 비교: 폴더 구조가 test/good, test/bent … 일 때만 정답과 비교합니다."
            : $"정답과 비교 {s.Correct}/{s.Compared} 일치 ({100.0 * s.Correct / s.Compared:F0}%) · 오검출 {s.FalseAlarm} · 미검출 {s.Missed}";
        HistoryList.ItemsSource = _stats.Records.Reverse().Take(200).Select(ToRow).ToList();
    }

    private HistoryRow ToRow(InspectionRecord r)
    {
        bool defect = InspectionStats.IsDefect(r.Score, _threshold);
        string match = r.TruthIsDefect is bool t ? (t == defect ? "✓" : defect ? "오검출" : "미검출") : "-";
        string truth = r.TruthIsDefect is bool tt ? (tt ? "NG" : "OK") : "-";
        return new HistoryRow(r.Number, r.Time.ToString("HH:mm:ss"), r.Name, r.Score.ToString("F2"),
            defect ? "NG" : "OK", truth, match, r.Milliseconds.ToString("F0"));
    }

    private void UpdateVerdict()
    {
        if (_lastScore is not float score)
        {
            Lamp.Fill = IdleBrush; VerdictText.Text = "대기"; VerdictText.Foreground = IdleTextBrush;
            ScoreText.Text = _inspector == null ? "" : $"기준선 {_threshold:F2}";
            ScoreBar.Value = 0;
            return;
        }
        bool defect = InspectionStats.IsDefect(score, _threshold);
        Lamp.Fill = defect ? NgBrush : OkBrush;
        VerdictText.Text = defect ? "불량 NG" : "양품 OK";
        VerdictText.Foreground = defect ? NgBrush : OkBrush;
        ScoreText.Text = $"점수 {score:F2} / 기준선 {_threshold:F2}";
        ScoreBar.Value = Math.Min(score, ScoreBar.Maximum);
        ScoreBar.Foreground = defect ? NgBrush : OkBrush;
    }

    private void UpdateHeat()
    {
        if (_lastMap == null || HeatCheck.IsChecked != true) { HeatImage.Source = null; return; }
        HeatImage.Source = HeatmapRenderer.Render(_lastMap, _lastMapSize, _threshold);
    }

    private void UpdateIntervalText() => IntervalText.Text = $"{(int)IntervalSlider.Value} ms";

    // ---------- 조작 ----------
    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loop != null) { StopLoop(); return; }
        if (_captureLoop != null) { StatusText.Text = "촬영 저장 중입니다. 먼저 '촬영 정지'를 눌러 주세요."; return; }
        if (_inspector == null || _source == null) { StatusText.Text = "모델이나 사진 폴더가 준비되지 않았습니다."; return; }
        _loop = new CancellationTokenSource();
        StartButton.Content = "■ 정지";
        _ = RunLoopAsync(_loop.Token);
    }

    private async void StepButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loop == null) await ProcessOneAsync();
    }

    private void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "검사할 사진이 있는 폴더" };
        if (dlg.ShowDialog(this) != true) return;
        try { SetSource(new FolderCameraSource(dlg.FolderName, _options.Seed)); }
        catch (Exception ex) { StatusText.Text = "폴더 오류: " + ex.Message; }
    }

    // ---------- 학습용 촬영: 웹캠 사진을 data/custom/품목/(train/good | test/good | test/defect) 에 저장 ----------
    private CancellationTokenSource? _captureLoop;

    private async void CaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (_captureLoop != null) { StopCapture(); return; }
        if (_webcam is not { } cam)
        {
            StatusText.Text = "먼저 '웹캠 연결'을 눌러 웹캠을 연결하세요.";
            return;
        }
        var name = ItemNameBox.Text.Trim();
        if (!ImageFiles.IsValidItemName(name))
        {
            StatusText.Text = "품목 이름은 영문·숫자·_·- 만, 40자까지 쓸 수 있습니다.";
            return;
        }
        var dataRoot = LaunchOptions.FindUp("data");
        if (dataRoot == null) { StatusText.Text = "data 폴더를 찾지 못했습니다."; return; }
        string sub = CaptureKind.SelectedIndex switch { 0 => Path.Combine("train", "good"), 1 => Path.Combine("test", "good"), _ => Path.Combine("test", "defect") };
        var folder = Path.Combine(dataRoot, "custom", name, sub);

        StopLoop();
        _captureLoop = new CancellationTokenSource();
        var ct = _captureLoop.Token;
        CaptureButton.Content = "■ 촬영 정지";
        int saved = 0, index = ImageFiles.NextIndex(folder);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await Task.Run(() => cam.Next(), ct) ?? throw new InvalidOperationException("웹캠에서 사진을 받지 못했습니다.");
                int number = index++;
                await Task.Run(() => ImageFiles.SavePng(Path.Combine(folder, $"{number:D4}.png"), frame.Rgb, frame.Width, frame.Height), ct);
                saved++;
                OriginalImage.Source = HeatmapRenderer.CroppedView(frame, _inspector?.Config ?? new InspectorConfig { Resize = 256, Crop = 256 });
                HeatImage.Source = null;
                IdleText.Visibility = Visibility.Collapsed;
                FrameName.Text = $"{name}/{sub}/{number:D4}.png";
                CaptureText.Text = $"  {saved}장 저장됨";
                StatusText.Text = $"저장 위치: {folder}";
                await Task.Delay(700, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = "촬영 오류: " + ex.Message; }
        finally
        {
            _captureLoop = null;
            CaptureButton.Content = "● 촬영 저장 시작";
            CaptureText.Text = saved == 0 ? "" : $"  {saved}장 저장됨";
        }
    }

    private void StopCapture() => _captureLoop?.Cancel();

    private int _webcamIndex = -1;

    /// <summary>연결된 USB 웹캠을 찾아 입력으로 바꾼다. 웹캠이 여러 개면 누를 때마다 다음 것으로.</summary>
    private async void WebcamButton_Click(object sender, RoutedEventArgs e)
    {
        StopLoop();
        StopCapture();
        _autoLoop?.Cancel();
        WebcamButton.IsEnabled = false;
        try
        {
            StatusText.Text = "웹캠을 찾는 중…";
            var devices = await Task.Run(WebcamSource.ListDevices);
            if (devices.Count == 0)
            {
                StatusText.Text = "연결된 웹캠이 없습니다. USB 웹캠을 꽂은 뒤 다시 눌러 주세요.";
                return;
            }
            _webcamIndex = (_webcamIndex + 1) % devices.Count;
            var (id, name) = devices[_webcamIndex];
            StatusText.Text = $"웹캠 연결 중: {name}…";
            var cam = await Task.Run(() => WebcamSource.Open(id, name, ExposureFile));
            _webcam?.Dispose();
            _webcam = cam;
            ApplySavedRoi(cam);
            SetSource(cam);
            StatusText.Text = $"웹캠 {_webcamIndex + 1}/{devices.Count} 연결됨 [{cam.ExposureStatus}] · 시작을 누르면 검사합니다. (웹캠 사진은 정답을 모르므로 정답 비교는 하지 않습니다)";
        }
        catch (Exception ex)
        {
            StatusText.Text = "웹캠 오류: " + ex.Message + " (다른 프로그램이 카메라를 쓰는 중이거나, 카메라 접근이 막혀 있을 수 있습니다)";
        }
        finally { WebcamButton.IsEnabled = true; }
    }

    private void IntervalSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_ready) UpdateIntervalText();
    }

    private void ThresholdSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _inspector == null) return;
        _threshold = (float)e.NewValue;
        _inspector.Threshold = _threshold;
        ThresholdText.Text = _threshold.ToString("F2");
        RefreshAll();
    }

    private void HeatCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateHeat();
    }

    // ---------- 확인용: 화면 밖에서 N장 검사하고 그림으로 저장 ----------
    private async Task RunScreenshotAsync()
    {
        try
        {
            for (int i = 0; i < _options.Frames; i++) await ProcessOneAsync();
            UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var rtb = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(this);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_options.Screenshot!))!);
            await using var fs = File.Create(_options.Screenshot!);
            enc.Save(fs);
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(ex.ToString());
            Application.Current.Shutdown(3);
        }
    }
}
