using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>
/// 영역 지정 창: 웹캠 화면을 한 장 보여 주고, 마우스로 끌어서 검사 대상이 보이는 정사각형 영역을 고른다.
/// 결과는 Result (null이면 지정 안 함 = 가운데 정사각형 사용).
/// </summary>
public sealed class RoiWindow : Window
{
    private readonly WebcamSource _camera;
    private readonly DisplayWindow? _display;
    private readonly Canvas _canvas = new();
    private readonly Image _image = new();
    private readonly Rectangle _rect = new() { Stroke = Brushes.Yellow, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(30, 255, 255, 0)), Visibility = Visibility.Collapsed };
    private readonly TextBlock _hint = new() { Foreground = Brushes.LightGray, Margin = new Thickness(0, 8, 0, 0) };
    private int _frameW, _frameH;
    private Point _start;
    private bool _dragging;
    private (double X, double Y, double Size)? _selection; // 사진 픽셀 기준

    public CameraRoi? Result { get; private set; }

    public RoiWindow(WebcamSource camera, CameraRoi? current, DisplayWindow? display = null)
    {
        _camera = camera;
        _display = display;
        Title = "영역 지정 - 검사 대상이 보이는 부분을 끌어서 고르세요";
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x16, 0x1C));
        Topmost = true; // 보여 주는 창(항상 위)에 가려지지 않게
        // 보여 주는 창을 가리지 않도록 화면 왼쪽에 둔다(웹캠이 그 창을 찍어야 하므로)
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.Left; Top = area.Top + 20;
        Width = display == null ? 980 : Math.Max(560, Math.Min(980, display.Left - area.Left - 4));
        Height = Math.Min(720, area.Height - 40);

        var refresh = new Button { Content = "새로 찍기", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        var auto = new Button { Content = "자동 찾기", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        var ok = new Button { Content = "이 영역 사용", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6), IsDefault = true };
        var clear = new Button { Content = "영역 지정 안 함", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        var cancel = new Button { Content = "취소", Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in new[] { refresh, auto, ok, clear, cancel }) buttons.Children.Add(b);

        _canvas.Children.Add(_image);
        _canvas.Children.Add(_rect);
        var view = new Viewbox { Stretch = Stretch.Uniform, Child = _canvas };
        var bottom = new StackPanel();
        bottom.Children.Add(_hint);
        bottom.Children.Add(buttons);
        var dock = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(view);
        Content = dock;

        _canvas.MouseLeftButtonDown += (_, e) => { _start = e.GetPosition(_canvas); _dragging = true; _canvas.CaptureMouse(); };
        _canvas.MouseMove += (_, e) => { if (_dragging) Drag(e.GetPosition(_canvas)); };
        _canvas.MouseLeftButtonUp += (_, _) => { _dragging = false; _canvas.ReleaseMouseCapture(); };

        refresh.Click += async (_, _) => await GrabAsync();
        auto.Click += async (_, _) => await AutoFindAsync(auto);
        ok.Click += (_, _) =>
        {
            if (_selection is not { } s || s.Size < CameraRoi.MinPixels) { _hint.Text = "먼저 사진 위를 끌어서 영역을 고르세요."; return; }
            Result = new CameraRoi(s.X / _frameW, s.Y / _frameH, s.Size / _frameW, s.Size / _frameH);
            DialogResult = true;
        };
        clear.Click += (_, _) => { Result = null; DialogResult = true; };

        Loaded += async (_, _) =>
        {
            await GrabAsync();
            if (current is { } c && _frameW > 0)
            {
                var (x, y, w, h) = c.ToPixels(_frameW, _frameH);
                _selection = (x, y, Math.Min(w, h));
                DrawSelection();
            }
        };
    }

    /// <summary>
    /// 보여 주는 창을 검 흰 흰 검 검 흰 흰 검 순서로 바꾸며 웹캠으로 찍고, 달라진 부분을 그 창의 위치로 본다.
    /// 이 순서는 웹캠이 자동으로 밝기를 바꾸는 영향(사진 전체가 서서히 밝아지거나 어두워짐)을 평균으로 지우기 위한 것.
    /// </summary>
    private async Task AutoFindAsync(Button button)
    {
        if (_display == null) { _hint.Text = "보여 주는 창이 열려 있어야 자동으로 찾을 수 있습니다."; return; }
        button.IsEnabled = false;
        try
        {
            bool[] white = [false, true, true, false, false, true, true, false];
            var darks = new List<byte[]>(); var brights = new List<byte[]>();
            VisionInspector.Core.Frame? lastBright = null;
            for (int i = 0; i < white.Length; i++)
            {
                _hint.Text = $"창을 검게·하얗게 바꾸며 찍는 중… {i + 1}/{white.Length} (약 {white.Length * 1.5:F0}초, 웹캠 앞을 가리지 마세요)";
                _display.ShowSolid(white[i] ? (byte)255 : (byte)0);
                await Task.Delay(900);
                var shot = await Task.Run(_camera.GrabFull);
                if (darks.Count + brights.Count > 0 && shot.Rgb.Length != (darks.Concat(brights).First().Length))
                { _hint.Text = "사진 크기가 달라 찾지 못했습니다. 다시 눌러 주세요."; return; }
                (white[i] ? brights : darks).Add(shot.Rgb);
                if (white[i]) lastBright = shot;
            }
            _display.ShowSolid(60);
            ShowFrame(lastBright!);
            var found = DisplayRegionFinder.Find(darks, brights, lastBright!.Width, lastBright.Height);
            if (found == null)
            {
                _hint.Text = "보여 주는 창을 찾지 못했습니다. 웹캠이 그 창을 향하고 있는지, 창이 가려지지 않았는지 확인한 뒤 다시 눌러 주세요.";
                return;
            }
            var (x, y, w, h) = found.Roi.ToPixels(_frameW, _frameH);
            _selection = (x, y, Math.Min(w, h));
            DrawSelection();
            _hint.Text += found.TouchesEdge
                ? " · 주의: 창이 웹캠 사진의 가장자리에서 잘려 있습니다. 보여 주는 창을 줄이거나 웹캠을 더 멀리 두고 다시 찾아 주세요."
                : " · 자동으로 찾았습니다. 노란 사각형이 보여 주는 창 안쪽에 있으면 '이 영역 사용'을 누르세요.";
        }
        catch (Exception ex) { _hint.Text = "자동 찾기 오류: " + ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private void ShowFrame(VisionInspector.Core.Frame frame)
    {
        _frameW = frame.Width; _frameH = frame.Height;
        var bmp = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Rgb24, null, frame.Rgb, frame.Width * 3);
        bmp.Freeze();
        _image.Source = bmp;
        _image.Width = _canvas.Width = frame.Width;
        _image.Height = _canvas.Height = frame.Height;
    }

    private async Task GrabAsync()
    {
        _hint.Text = "웹캠 화면을 가져오는 중…";
        try
        {
            ShowFrame(await Task.Run(_camera.GrabFull));
            _hint.Text = "사진 위를 끌어서 정사각형 영역을 고르세요. (검사 사진이 보이는 창만 감싸면 됩니다)";
        }
        catch (Exception ex) { _hint.Text = "웹캠 오류: " + ex.Message; }
    }

    private void Drag(Point p)
    {
        double dx = p.X - _start.X, dy = p.Y - _start.Y;
        double size = Math.Min(Math.Abs(dx), Math.Abs(dy));
        double x = dx >= 0 ? _start.X : _start.X - size;
        double y = dy >= 0 ? _start.Y : _start.Y - size;
        x = Math.Clamp(x, 0, Math.Max(0, _frameW - size));
        y = Math.Clamp(y, 0, Math.Max(0, _frameH - size));
        size = Math.Min(size, Math.Min(_frameW - x, _frameH - y));
        _selection = (x, y, size);
        DrawSelection();
    }

    private void DrawSelection()
    {
        if (_selection is not { } s || s.Size < 1) { _rect.Visibility = Visibility.Collapsed; return; }
        Canvas.SetLeft(_rect, s.X); Canvas.SetTop(_rect, s.Y);
        _rect.Width = s.Size; _rect.Height = s.Size;
        _rect.Visibility = Visibility.Visible;
        _hint.Text = $"선택한 영역: {s.Size:F0}x{s.Size:F0} 픽셀 (사진 {_frameW}x{_frameH})";
    }
}
