using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionInspector.Core;

namespace VisionInspector.App;

/// <summary>
/// 보여 주는 창: 컨베이어 위 부품 대신 검사 사진을 띄우는 테두리 없는 창. 웹캠이 이 창을 찍는다.
/// 끌어서 옮기고, 오른쪽 아래 모서리로 크기를 바꾼다. 기본 위치는 화면 오른쪽 가운데.
/// </summary>
public sealed class DisplayWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform, SnapsToDevicePixels = true };

    public DisplayWindow(bool offScreen = false)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Background = Brushes.Black;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Title = "검사 사진 (웹캠이 이 창을 찍습니다)";
        var area = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // 웹캠 화면에 창 전체가 들어오도록 작게(화면 높이의 절반, 최대 520). 크기·위치는 끌어서 바꿀 수 있다.
        Width = Math.Clamp(Math.Min(area.Height * 0.5, area.Width / 3), 320, 520);
        Height = Width;
        Left = offScreen ? -4000 : area.Left + area.Width - Width - 40;
        Top = area.Top + (area.Height - Height) / 2;
        Content = _image;
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    /// <summary>한 가지 밝기(0=검정, 255=흰색)로 가득 채운다. 웹캠 화면에서 이 창의 위치를 찾을 때 쓴다.</summary>
    public void ShowSolid(byte value)
    {
        var px = new byte[3 * 3 * 3];
        Array.Fill(px, value);
        var bmp = BitmapSource.Create(3, 3, 96, 96, PixelFormats.Rgb24, null, px, 9);
        bmp.Freeze();
        _image.Source = bmp;
    }

    /// <summary>사진 전체(자르지 않음)를 창에 맞춰 보여 준다. 화면 스레드에서 부를 것.</summary>
    public void ShowFrame(VisionInspector.Core.Frame frame)
    {
        var bmp = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Rgb24, null, frame.Rgb, frame.Width * 3);
        bmp.Freeze();
        _image.Source = bmp;
    }
}
