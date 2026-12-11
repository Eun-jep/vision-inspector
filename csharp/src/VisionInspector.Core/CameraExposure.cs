using System.IO;
using System.Text.Json;
using Windows.Media.Capture;
using Windows.Media.Devices;

namespace VisionInspector.Core;

/// <summary>저장해 두는 웹캠 설정. 값이 null이면 그 항목은 고정하지 않았다는 뜻.</summary>
public sealed record CameraExposureSettings(long? ExposureTicks, uint? WhiteBalanceKelvin)
{
    public static CameraExposureSettings? Load(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<CameraExposureSettings>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// 웹캠의 자동 노출·자동 화이트밸런스를 끄고 값을 고정한다.
/// 햇빛이나 배경이 바뀌어도 웹캠이 밝기를 마음대로 바꾸지 않게 하려는 것(학습 때와 같은 밝기로 찍기 위해).
/// 저장된 값이 있으면 그 값을, 없으면 지금 자동으로 잡힌 값을 고정하고 저장한다.
/// </summary>
public static class CameraExposure
{
    /// <summary>웹캠이 지원하는 항목만 고정한다. 어떤 일이 있어도 예외를 밖으로 던지지 않고, 결과를 설명 문장으로 돌려준다.</summary>
    public static string Lock(MediaCapture capture, string? settingsFile, int settleMs = 1500)
    {
        try
        {
            Thread.Sleep(settleMs);   // 자동 노출이 지금 밝기에 맞춰지도록 잠깐 기다린다
            var saved = CameraExposureSettings.Load(settingsFile);
            var ctl = capture.VideoDeviceController;
            long? expTicks = null; uint? kelvin = null;
            var notes = new List<string>();

            var ec = ctl.ExposureControl;
            if (ec.Supported)
            {
                var target = saved?.ExposureTicks is long t ? TimeSpan.FromTicks(t) : ec.Value;
                target = Snap(target, ec.Min, ec.Max, ec.Step);
                ec.SetAutoAsync(false).AsTask().GetAwaiter().GetResult();
                ec.SetValueAsync(target).AsTask().GetAwaiter().GetResult();
                expTicks = target.Ticks;
                notes.Add($"노출 {target.TotalMilliseconds:F1}ms");
            }
            else notes.Add("노출 고정 미지원");

            var wb = ctl.WhiteBalanceControl;
            if (wb.Supported)
            {
                uint k = saved?.WhiteBalanceKelvin is uint sk ? sk : wb.Value;
                k = SnapUint(k, wb.Min, wb.Max, wb.Step);
                wb.SetPresetAsync(ColorTemperaturePreset.Manual).AsTask().GetAwaiter().GetResult();
                wb.SetValueAsync(k).AsTask().GetAwaiter().GetResult();
                kelvin = k;
                notes.Add($"화이트밸런스 {k}K");
            }
            else notes.Add("화이트밸런스 고정 미지원");

            if (expTicks == null && kelvin == null) return "이 웹캠은 노출 고정을 지원하지 않아 자동 노출로 동작합니다";
            string source = saved == null ? "지금 값으로 고정" : "저장된 값 사용";
            if (saved == null && settingsFile != null && (expTicks != null || kelvin != null))
                new CameraExposureSettings(expTicks, kelvin).Save(settingsFile);
            return $"{string.Join(" · ", notes)} ({source})";
        }
        catch (Exception ex)
        {
            return "노출 고정 실패(자동 노출로 계속): " + ex.Message;
        }
    }

    /// <summary>값을 허용 범위와 간격에 맞춘다.</summary>
    public static TimeSpan Snap(TimeSpan v, TimeSpan min, TimeSpan max, TimeSpan step)
    {
        long t = Math.Clamp(v.Ticks, min.Ticks, max.Ticks);
        if (step.Ticks > 0) t = min.Ticks + (long)Math.Round((double)(t - min.Ticks) / step.Ticks) * step.Ticks;
        return TimeSpan.FromTicks(Math.Clamp(t, min.Ticks, max.Ticks));
    }

    public static uint SnapUint(uint v, uint min, uint max, uint step)
    {
        long t = Math.Clamp((long)v, min, max);
        if (step > 0) t = min + (long)Math.Round((double)(t - min) / step) * step;
        return (uint)Math.Clamp(t, min, max);
    }
}
