using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionInspector.Core;

// 외부 시험 패키지 없이 만든 간단한 시험 실행기. 실패가 하나라도 있으면 종료 코드 1.
var tests = new List<(string Name, Action Body)>();
void Test(string name, Action body) => tests.Add((name, body));
void Equal<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{what} 기대 {expected} / 실제 {actual}");
}
void Near(double expected, double actual, double tol, string what = "")
{
    if (Math.Abs(expected - actual) > tol) throw new Exception($"{what} 기대 {expected} ± {tol} / 실제 {actual}");
}
void Throws<TEx>(Action body) where TEx : Exception
{
    try { body(); }
    catch (TEx) { return; }
    throw new Exception($"{typeof(TEx).Name} 예외가 나야 하는데 나지 않음");
}
void True(bool cond, string what) { if (!cond) throw new Exception(what); }

string Temp()
{
    var d = Path.Combine(Path.GetTempPath(), "vi_test_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(d);
    return d;
}
void WritePng(string path, byte r, byte g, byte b, int size = 8)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var px = new byte[size * size * 3];
    for (int i = 0; i < size * size; i++) { px[i * 3] = r; px[i * 3 + 1] = g; px[i * 3 + 2] = b; }
    var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Rgb24, null, px, size * 3);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(bmp));
    using var fs = File.Create(path);
    enc.Save(fs);
}
InspectionRecord Rec(int n, float score, bool? truth) => new(n, DateTime.Now, $"{n}.png", score, truth, 10);

// ---------- 통계 ----------
Test("통계: 기록이 없으면 모두 0, 양품률 0", () =>
{
    var s = new InspectionStats().Summarize(2f);
    Equal(0, s.Total); Equal(0, s.Ok); Equal(0, s.Ng); Equal(0.0, s.YieldPercent);
});
Test("통계: 기준선과 같은 점수는 양품(NG는 '보다 큼')", () =>
{
    var st = new InspectionStats();
    st.Add(Rec(1, 1f, null)); st.Add(Rec(2, 2f, null)); st.Add(Rec(3, 3f, null));
    var s = st.Summarize(2f);
    Equal(2, s.Ok); Equal(1, s.Ng); Near(66.67, s.YieldPercent, 0.01);
});
Test("통계: 오검출·미검출 구분, 정답 모르는 건은 비교에서 제외", () =>
{
    var st = new InspectionStats();
    st.Add(Rec(1, 1f, false));  // 정상, 정상 판정 → 일치
    st.Add(Rec(2, 3f, true));   // 불량, 불량 판정 → 일치
    st.Add(Rec(3, 3f, false));  // 정상인데 불량 판정 → 오검출
    st.Add(Rec(4, 1f, true));   // 불량인데 정상 판정 → 미검출
    st.Add(Rec(5, 3f, null));   // 정답 모름
    st.Add(Rec(6, 4f, false));  // 오검출이 하나 더 (오검출 2, 미검출 1로 비대칭이어야 둘을 바꿔 세면 걸림)
    var s = st.Summarize(2f);
    Equal(6, s.Total); Equal(5, s.Compared); Equal(2, s.Correct); Equal(2, s.FalseAlarm); Equal(1, s.Missed);
});
Test("통계: 기준선을 올리면 같은 기록을 다시 계산", () =>
{
    var st = new InspectionStats();
    st.Add(Rec(1, 2.5f, false)); st.Add(Rec(2, 3.5f, true));
    var low = st.Summarize(2f);
    var high = st.Summarize(3f);
    Equal(1, low.FalseAlarm); Equal(0, high.FalseAlarm); Equal(0, high.Missed);
    var higher = st.Summarize(4f);
    Equal(1, higher.Missed);
});
Test("통계: Clear 하면 비워짐", () =>
{
    var st = new InspectionStats();
    st.Add(Rec(1, 1f, null)); st.Clear();
    Equal(0, st.Summarize(1f).Total);
});

// ---------- 카메라(폴더) ----------
Test("정답 추론: test/good 은 정상, test/그 외는 불량, 구조가 다르면 모름", () =>
{
    Equal<bool?>(false, FolderCameraSource.TruthFromPath(Path.Combine("x", "test", "good", "000.png")));
    Equal<bool?>(true, FolderCameraSource.TruthFromPath(Path.Combine("x", "test", "bent", "000.png")));
    Equal<bool?>(null, FolderCameraSource.TruthFromPath(Path.Combine("x", "train", "good", "000.png")));
    Equal<bool?>(null, FolderCameraSource.TruthFromPath(Path.Combine("a.png")));
});
Test("폴더 카메라: 없는 폴더·빈 폴더는 예외", () =>
{
    Throws<DirectoryNotFoundException>(() => new FolderCameraSource(Path.Combine(Path.GetTempPath(), "vi_none_" + Guid.NewGuid())));
    var d = Temp();
    try { Throws<InvalidOperationException>(() => new FolderCameraSource(d)); } finally { Directory.Delete(d, true); }
});
Test("폴더 카메라: 순서대로 주고 끝나면 처음부터, 정답 이름 전달", () =>
{
    var d = Temp();
    try
    {
        WritePng(Path.Combine(d, "test", "good", "a.png"), 10, 10, 10);
        WritePng(Path.Combine(d, "test", "bent", "b.png"), 20, 20, 20);
        var cam = new FolderCameraSource(d);
        Equal(2, cam.Count);
        var names = Enumerable.Range(0, 4).Select(_ => cam.Next()!).ToList();
        Equal("b.png", names[0].Name); Equal("a.png", names[1].Name); // 경로 순: test\bent < test\good
        Equal("b.png", names[2].Name);
        Equal<bool?>(true, names[0].TruthIsDefect); Equal<bool?>(false, names[1].TruthIsDefect);
        Equal(8, names[0].Width);
    }
    finally { Directory.Delete(d, true); }
});
Test("폴더 카메라: 같은 시드면 같은 섞임 순서", () =>
{
    var d = Temp();
    try
    {
        for (int i = 0; i < 6; i++) WritePng(Path.Combine(d, $"{i}.png"), (byte)i, 0, 0);
        string Order(int seed) { var c = new FolderCameraSource(d, seed); return string.Join(",", Enumerable.Range(0, 6).Select(_ => c.Next()!.Name)); }
        Equal(Order(3), Order(3));
        True(Order(3) != Order(4) || Order(3) != Order(5), "시드가 달라도 순서가 항상 같음");
    }
    finally { Directory.Delete(d, true); }
});

// ---------- 전처리 ----------
Test("축소: 한 가지 색 사진은 축소해도 같은 색, 크기는 목표대로", () =>
{
    var src = new byte[100 * 100 * 3];
    Array.Fill(src, (byte)77);
    var o = ImagePreprocessor.ResizeBilinear(src, 100, 100, 30, 30);
    Equal(30 * 30 * 3, o.Length);
    True(o.All(v => v == 77), "색이 바뀜");
});
Test("축소: 크기가 같으면 그대로", () =>
{
    var src = Enumerable.Range(0, 5 * 5 * 3).Select(i => (byte)i).ToArray();
    True(src.SequenceEqual(ImagePreprocessor.ResizeBilinear(src, 5, 5, 5, 5)), "달라짐");
});
Test("축소: PIL 안티앨리어싱 계산값과 같음 (4×1 → 2×1)", () =>
{
    // 값 0,100,200,100 : 앞 칸 (0*.4286+100*.4286+200*.1429)=71.4→71, 뒤 칸 (100*.1429+200*.4286+100*.4286)=142.9→143
    byte[] src = [0, 0, 0, 100, 100, 100, 200, 200, 200, 100, 100, 100];
    var o = ImagePreprocessor.ResizeBilinear(src, 4, 1, 2, 1);
    Equal<byte>(71, o[0]); Equal<byte>(143, o[3]);
});
Test("전처리: 흰 사진 → 정규화 값, 길이 3×224×224", () =>
{
    var cfg = new InspectorConfig { Resize = 256, Crop = 224, Mean = [0.485f, 0.456f, 0.406f], Std = [0.229f, 0.224f, 0.225f], PatchGrid = 28 };
    var white = new byte[64 * 64 * 3];
    Array.Fill(white, (byte)255);
    var x = ImagePreprocessor.Prepare(white, 64, 64, cfg);
    Equal(3 * 224 * 224, x.Length);
    Near((1 - 0.485) / 0.229, x[0], 1e-4, "R");
    Near((1 - 0.456) / 0.224, x[224 * 224], 1e-4, "G");
    Near((1 - 0.406) / 0.225, x[2 * 224 * 224 + 5], 1e-4, "B");
});

Test("정사각형 자르기: 가로로 긴 화면은 가운데만 남김 (4×2 → 2×2)", () =>
{
    // 한 줄 4칸 = 값 0,1,2,3 (RGB 같은 값). 가운데 두 칸(1,2)만 남아야 함
    var src = new byte[4 * 2 * 3];
    for (int y = 0; y < 2; y++) for (int x = 0; x < 4; x++) for (int c = 0; c < 3; c++) src[(y * 4 + x) * 3 + c] = (byte)x;
    var (o, size) = ImagePreprocessor.CenterSquare(src, 4, 2);
    Equal(2, size); Equal(12, o.Length);
    Equal<byte>(1, o[0]); Equal<byte>(2, o[3]); Equal<byte>(1, o[6]); Equal<byte>(2, o[9]);
});
Test("정사각형 자르기: 세로로 긴 화면, 이미 정사각형이면 그대로", () =>
{
    var tall = new byte[2 * 4 * 3];
    for (int y = 0; y < 4; y++) for (int x = 0; x < 2; x++) for (int c = 0; c < 3; c++) tall[(y * 2 + x) * 3 + c] = (byte)y;
    var (o, size) = ImagePreprocessor.CenterSquare(tall, 2, 4);
    Equal(2, size); Equal<byte>(1, o[0]); Equal<byte>(2, o[6]);
    var sq = new byte[3 * 3 * 3];
    var (same, s2) = ImagePreprocessor.CenterSquare(sq, 3, 3);
    Equal(3, s2); True(ReferenceEquals(sq, same), "정사각형인데 복사됨");
});
Test("웹캠: 장치 목록 조회는 카메라가 없어도 예외 없이 동작", () =>
{
    var list = WebcamSource.ListDevices();
    True(list != null, "목록이 null");
});

// ---------- 촬영 저장 ----------
Test("PNG 저장: 저장한 사진을 다시 읽으면 같은 픽셀", () =>
{
    var d = Temp();
    try
    {
        var px = Enumerable.Range(0, 6 * 4 * 3).Select(i => (byte)(i * 7)).ToArray();
        var p = Path.Combine(d, "sub", "0000.png");
        ImageFiles.SavePng(p, px, 6, 4);
        var (rgb, w, h) = ImagePreprocessor.LoadRgb(p);
        Equal(6, w); Equal(4, h); True(px.SequenceEqual(rgb), "픽셀이 달라짐");
    }
    finally { Directory.Delete(d, true); }
});
Test("번호 이어 붙이기: 없으면 0, 있으면 가장 큰 번호+1, 숫자 아닌 파일은 무시", () =>
{
    var d = Temp();
    try
    {
        Equal(0, ImageFiles.NextIndex(Path.Combine(d, "none")));
        Equal(0, ImageFiles.NextIndex(d));
        File.WriteAllBytes(Path.Combine(d, "0000.png"), [1]);
        File.WriteAllBytes(Path.Combine(d, "0007.png"), [1]);
        File.WriteAllBytes(Path.Combine(d, "memo.png"), [1]);
        Equal(8, ImageFiles.NextIndex(d));
    }
    finally { Directory.Delete(d, true); }
});
Test("품목 이름: 영문·숫자·_·- 만 허용, 경로 문자·빈 값·너무 긴 이름 거부", () =>
{
    True(ImageFiles.IsValidItemName("my_item-1"), "정상 이름 거부");
    foreach (var bad in new[] { "", "..", "a/b", "a\\b", "한글", "a b", new string('a', 41), "..\\x" })
        True(!ImageFiles.IsValidItemName(bad), $"'{bad}' 허용됨");
    True(!ImageFiles.IsValidItemName(null), "null 허용됨");
});

// ---------- 영역(ROI) · 자동 촬영 계획 ----------
Test("ROI: 비율 → 픽셀 변환, 사진 밖으로 나가면 보정", () =>
{
    var roi = new CameraRoi(0.25, 0.5, 0.5, 0.25);
    Equal((160, 240, 320, 120), roi.ToPixels(640, 480));
    var edge = new CameraRoi(0.9, 0.9, 0.1, 0.1);
    var (x, y, w, h) = edge.ToPixels(100, 100);
    True(x + w <= 100 && y + h <= 100 && w >= 1 && h >= 1, $"사진 밖 ({x},{y},{w},{h})");
});
Test("ROI: 값 검증(음수·범위 초과·NaN은 무효)", () =>
{
    True(new CameraRoi(0, 0, 1, 1).IsValid, "전체는 유효");
    True(!new CameraRoi(-0.1, 0, 0.5, 0.5).IsValid, "음수");
    True(!new CameraRoi(0.6, 0, 0.5, 0.5).IsValid, "범위 초과");
    True(!new CameraRoi(0, 0, 0, 0.5).IsValid, "폭 0");
    True(!new CameraRoi(double.NaN, 0, 0.5, 0.5).IsValid, "NaN");
});
Test("ROI: 저장 후 다시 읽으면 같음, 없는 파일·망가진 파일·무효 값은 null", () =>
{
    var d = Temp();
    try
    {
        var f = Path.Combine(d, "sub", "roi.json");
        var roi = new CameraRoi(0.1, 0.2, 0.3, 0.3);
        roi.Save(f);
        Equal(roi, CameraRoi.Load(f));
        Equal<CameraRoi?>(null, CameraRoi.Load(Path.Combine(d, "none.json")));
        File.WriteAllText(f, "이건 json이 아님");
        Equal<CameraRoi?>(null, CameraRoi.Load(f));
        File.WriteAllText(f, "{\"X\":2,\"Y\":0,\"W\":1,\"H\":1}");
        Equal<CameraRoi?>(null, CameraRoi.Load(f));
    }
    finally { Directory.Delete(d, true); }
});
Test("영역 자르기: 지정한 위치의 픽셀만 남고, 사진 밖이면 예외", () =>
{
    // 4×3 사진, 픽셀 값 = 열 번호*10 + 행 번호
    var src = new byte[4 * 3 * 3];
    for (int y = 0; y < 3; y++) for (int x = 0; x < 4; x++) for (int c = 0; c < 3; c++) src[(y * 4 + x) * 3 + c] = (byte)(x * 10 + y);
    var o = ImagePreprocessor.CropRegion(src, 4, 3, 1, 1, 2, 2);
    Equal(12, o.Length);
    Equal<byte>(11, o[0]); Equal<byte>(21, o[3]); Equal<byte>(12, o[6]); Equal<byte>(22, o[9]);
    Throws<ArgumentOutOfRangeException>(() => ImagePreprocessor.CropRegion(src, 4, 3, 3, 0, 2, 2));
});
Test("자동 촬영 계획: train·test만, 폴더 구조 유지, 정답 붙임, ground_truth 제외", () =>
{
    var src = Temp(); var dst = Temp();
    try
    {
        WritePng(Path.Combine(src, "train", "good", "000.png"), 1, 1, 1);
        WritePng(Path.Combine(src, "test", "good", "000.png"), 1, 1, 1);
        WritePng(Path.Combine(src, "test", "bent", "000.png"), 1, 1, 1);
        WritePng(Path.Combine(src, "ground_truth", "bent", "000_mask.png"), 1, 1, 1);
        var plan = DatasetCapture.Plan(src, dst);
        Equal(3, plan.Count);
        True(plan.All(p => !p.SourceFile.Contains("ground_truth")), "ground_truth 포함됨");
        var train = plan.Single(p => p.DestFile.Contains(Path.Combine("train", "good")));
        Equal<bool?>(false, train.TruthIsDefect);
        var bent = plan.Single(p => p.DestFile.Contains(Path.Combine("test", "bent")));
        Equal<bool?>(true, bent.TruthIsDefect);
        Equal<bool?>(false, plan.Single(p => p.DestFile.Contains(Path.Combine("test", "good"))).TruthIsDefect);
        True(bent.DestFile.StartsWith(dst), "저장 위치가 대상 폴더 밖");
    }
    finally { Directory.Delete(src, true); Directory.Delete(dst, true); }
});
Test("자동 촬영 계획: 이미 저장된 파일은 건너뜀(이어 찍기), 원본 폴더가 없으면 예외", () =>
{
    var src = Temp(); var dst = Temp();
    try
    {
        WritePng(Path.Combine(src, "train", "good", "000.png"), 1, 1, 1);
        WritePng(Path.Combine(src, "train", "good", "001.png"), 1, 1, 1);
        WritePng(Path.Combine(dst, "train", "good", "000.png"), 9, 9, 9);
        var plan = DatasetCapture.Plan(src, dst);
        Equal(1, plan.Count); True(plan[0].SourceFile.EndsWith("001.png"), "이어 찍기 대상이 아님");
        Equal(2, DatasetCapture.Plan(src, dst, skipExisting: false).Count);
        Throws<DirectoryNotFoundException>(() => DatasetCapture.Plan(Path.Combine(src, "none"), dst));
    }
    finally { Directory.Delete(src, true); Directory.Delete(dst, true); }
});

// ---------- 보여 주는 창 자동 찾기 ----------
byte[] Solid(int w, int h, byte v) { var a = new byte[w * h * 3]; Array.Fill(a, v); return a; }
void Fill(byte[] img, int w, int x0, int y0, int x1, int y1, byte v)
{
    for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) for (int c = 0; c < 3; c++) img[(y * w + x) * 3 + c] = v;
}
Test("창 찾기: 하얗게 변한 직사각형의 가운데 정사각형을 돌려줌", () =>
{
    int w = 200, h = 150;
    var dark = Solid(w, h, 10); var bright = Solid(w, h, 10);
    Fill(bright, w, 100, 20, 180, 120, 250); // 폭 80, 높이 100
    var roi = DisplayRegionFinder.FindSquare(dark, bright, w, h) ?? throw new Exception("못 찾음");
    var (x, y, rw, rh) = roi.ToPixels(w, h);
    True(rw == rh || Math.Abs(rw - rh) <= 1, $"정사각형 아님 {rw}x{rh}");
    Near(80 * 0.94, rw, 2, "한 변");
    Near(140, x + rw / 2.0, 2, "가운데 x"); Near(70, y + rh / 2.0, 2, "가운데 y");
});
Test("창 찾기: 화면의 다른 내용은 두 사진에서 같으므로 무시", () =>
{
    int w = 200, h = 150;
    var dark = Solid(w, h, 10);
    Fill(dark, w, 0, 0, 60, 150, 200); // 왼쪽의 밝은 앱 화면(두 사진에 똑같이 있음)
    var bright = (byte[])dark.Clone();
    Fill(bright, w, 100, 20, 180, 120, 250);
    var roi = DisplayRegionFinder.FindSquare(dark, bright, w, h)!;
    var (x, _, rw, _) = roi.ToPixels(w, h);
    True(x >= 100 - 2 && x + rw <= 180 + 2, $"창 밖을 포함함 x={x} w={rw}");
});
Test("창 찾기: 한두 점의 잡음은 영역을 키우지 않음", () =>
{
    int w = 200, h = 150;
    var dark = Solid(w, h, 10); var bright = Solid(w, h, 10);
    Fill(bright, w, 100, 20, 180, 120, 250);
    Fill(bright, w, 5, 5, 8, 8, 255); // 멀리 떨어진 잡음 3×3
    var roi = DisplayRegionFinder.FindSquare(dark, bright, w, h)!;
    var (x, _, rw, _) = roi.ToPixels(w, h);
    True(x > 90, $"잡음 때문에 영역이 왼쪽으로 늘어남 x={x}");
});
Test("창 찾기: 두 사진이 같거나 달라진 곳이 아주 작으면 null, 크기가 다르면 예외", () =>
{
    int w = 100, h = 100;
    var a = Solid(w, h, 20);
    Equal<CameraRoi?>(null, DisplayRegionFinder.FindSquare(a, (byte[])a.Clone(), w, h));
    var small = (byte[])a.Clone(); Fill(small, w, 10, 10, 14, 14, 255);
    Equal<CameraRoi?>(null, DisplayRegionFinder.FindSquare(a, small, w, h));
    Throws<ArgumentException>(() => DisplayRegionFinder.FindSquare(a, new byte[5], w, h));
});

Test("창 찾기: 웹캠 자동 밝기로 전체가 서서히 밝아져도, 검 흰 흰 검 검 흰 흰 검 평균으로 창만 찾음", () =>
{
    int w = 160, h = 120;
    bool[] white = [false, true, true, false, false, true, true, false];
    var darks = new List<byte[]>(); var brights = new List<byte[]>();
    for (int t = 0; t < 8; t++)
    {
        var f = Solid(w, h, (byte)(20 + 30 * t)); // 사진 전체가 프레임마다 30씩 밝아짐(자동 노출)
        if (white[t]) Fill(f, w, 90, 30, 140, 90, 255);
        (white[t] ? brights : darks).Add(f);
    }
    var found = DisplayRegionFinder.Find(darks, brights, w, h) ?? throw new Exception("못 찾음");
    var (x, y, rw, rh) = found.Roi.ToPixels(w, h);
    True(x >= 88 && x + rw <= 142 && y >= 28 && y + rh <= 92, $"창 밖을 포함함 ({x},{y},{rw},{rh})");
    True(!found.TouchesEdge, "가장자리에 닿지 않았는데 닿았다고 함");
    // 한 장씩 단순 비교(검정 첫 장 vs 흰색 마지막 장)는 전체 밝기 변화 때문에 틀린다는 것도 확인(시험 조건이 충분히 어렵다는 증거)
    var naive = DisplayRegionFinder.Find([darks[0]], [brights[3]], w, h);
    True(naive == null || naive.BoxW > 100, "단순 비교가 우연히 맞음(시험 조건이 약함)");
});
Test("창 찾기: 창이 사진 가장자리에서 잘려 있으면 알려 줌", () =>
{
    int w = 200, h = 150;
    var dark = Solid(w, h, 10); var bright = Solid(w, h, 10);
    Fill(bright, w, 100, 0, 200, 90, 250); // 위쪽·오른쪽 가장자리에 닿음
    var found = DisplayRegionFinder.Find([dark], [bright], w, h) ?? throw new Exception("못 찾음");
    True(found.TouchesEdge, "잘린 창을 알아채지 못함");
});

// ---------- 후처리 ----------
Test("후처리: 모든 칸이 같으면 지도도 같은 값, 크기 size²", () =>
{
    var patch = new float[28 * 28]; Array.Fill(patch, 1.5f);
    var (map, max) = ScorePostProcessor.Process(patch, 28, 224, 4f);
    Equal(224 * 224, map.Length);
    Near(1.5, max, 1e-3, "max"); Near(1.5, map[100 * 224 + 100], 1e-3, "중앙");
});
Test("후처리: 한 칸만 높으면 그 위치 근처가 최댓값, 부드러워져 원래 값보다 낮음", () =>
{
    var patch = new float[28 * 28]; patch[2 * 28 + 2] = 10f; // 왼쪽 위
    var (map, max) = ScorePostProcessor.Process(patch, 28, 224, 4f);
    int at = Array.IndexOf(map, max);
    int y = at / 224, x = at % 224;
    True(y < 56 && x < 56, $"최댓값이 왼쪽 위가 아님 ({x},{y})");
    True(max < 10f && max > 0.5f, $"최댓값 {max}");
});

// ---------- 설정 ----------
Test("설정: 값이 잘못된 파일은 거부", () =>
{
    var d = Temp();
    try
    {
        var f = Path.Combine(d, "config.json");
        File.WriteAllText(f, "{\"resize\":100,\"crop\":200,\"mean\":[0,0,0],\"std\":[1,1,1],\"patch_grid\":28}");
        Throws<InvalidDataException>(() => InspectorConfig.Load(f));
        File.WriteAllText(f, "{\"resize\":256,\"crop\":224,\"mean\":[0,0],\"std\":[1,1,1],\"patch_grid\":28}");
        Throws<InvalidDataException>(() => InspectorConfig.Load(f));
    }
    finally { Directory.Delete(d, true); }
});

// ---------- 실제 모델(있을 때만) ----------
string? FindUp(params string[] rel)
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
    {
        var p = Path.Combine([d.FullName, .. rel]);
        if (Directory.Exists(p)) return p;
    }
    return null;
}
var modelDir = FindUp("models", "metal_nut");
var testDir = FindUp("data", "mvtec", "metal_nut", "test");
if (modelDir != null && testDir != null && File.Exists(Path.Combine(modelDir, "model.onnx")))
{
    Test("실제 모델: 정상 사진은 기준선 이하, 불량 4종은 기준선 초과", () =>
    {
        using var insp = new OnnxInspector(modelDir);
        var good = insp.Inspect(Path.Combine(testDir, "good", "000.png"));
        True(!good.IsDefect, $"정상이 불량으로 판정됨 {good.Score}");
        foreach (var kind in new[] { "bent", "color", "flip", "scratch" })
        {
            var r = insp.Inspect(Path.Combine(testDir, kind, "000.png"));
            True(r.IsDefect, $"{kind} 를 못 잡음 {r.Score}");
        }
    });
    Test("실제 모델: 기준선을 바꾸면 판정이 바뀜", () =>
    {
        using var insp = new OnnxInspector(modelDir);
        var path = Path.Combine(testDir, "bent", "000.png");
        True(insp.Inspect(path).IsDefect, "기본 기준선에서 NG여야 함");
        insp.Threshold = 99f;
        True(!insp.Inspect(path).IsDefect, "기준선 99에서는 OK여야 함");
    });
    Test("실제 모델: 잘못된 입력 크기는 예외", () =>
    {
        using var insp = new OnnxInspector(modelDir);
        Throws<ArgumentException>(() => insp.RunPatchDistances(new float[10]));
    });
}
else Console.WriteLine("(모델이나 데이터가 없어 '실제 모델' 시험은 건너뜀)");

// ---------- 이력 저장 ----------
Test("이력: CSV 한 줄의 판정·결과 (정답 있음: 일치/오검출/미검출)", () =>
{
    var t = new DateTime(2026, 12, 8, 14, 57, 39);
    Equal("1,2026-12-08 14:57:39,a.png,2.5000,2.1000,NG,NG,일치,150,m", InspectionLog.FormatLine(new InspectionRecord(1, t, "a.png", 2.5f, true, 150), 2.1f, "m"));
    Equal("2,2026-12-08 14:57:39,a.png,2.5000,2.1000,NG,OK,오검출,150,m", InspectionLog.FormatLine(new InspectionRecord(2, t, "a.png", 2.5f, false, 150), 2.1f, "m"));
    Equal("3,2026-12-08 14:57:39,a.png,2.0400,2.1000,OK,NG,미검출,150,m", InspectionLog.FormatLine(new InspectionRecord(3, t, "a.png", 2.04f, true, 150), 2.1f, "m"));
});
Test("이력: 정답을 모르면 '-', 기준선과 같은 점수는 OK", () =>
{
    var t = new DateTime(2026, 1, 1);
    Equal("1,2026-01-01 00:00:00,cam1,2.1000,2.1000,OK,-,-,0,m", InspectionLog.FormatLine(new InspectionRecord(1, t, "cam1", 2.1f, null, 0), 2.1f, "m"));
});
Test("이력: 쉼표·따옴표가 든 이름은 CSV에서 깨지지 않게 감쌈", () =>
{
    var line = InspectionLog.FormatLine(new InspectionRecord(1, DateTime.Now, "a,\"b\".png", 1f, null, 0), 2f, "m");
    True(line.Contains("\"a,\"\"b\"\".png\""), line);
});
Test("이력: 첫 기록 전에는 폴더가 없고, 불량만 사진이 저장됨", () =>
{
    var root = Temp();
    var log = new InspectionLog(root, "nut_cam", new DateTime(2026, 12, 8, 14, 57, 0));
    True(!Directory.Exists(log.Folder), "기록 전에는 폴더가 없어야 함");
    var rgb = new byte[4 * 4 * 3];
    var f = new Frame(rgb, 4, 4, "x.png", null);
    log.Append(new InspectionRecord(1, DateTime.Now, "x.png", 1.0f, null, 1), 2.0f, f);   // OK
    log.Append(new InspectionRecord(2, DateTime.Now, "y/z.png", 3.0f, null, 1), 2.0f, f);  // NG
    var lines = File.ReadAllLines(log.CsvPath);
    Equal(3, lines.Length, "머리글 + 2건");
    True(lines[0].Contains("번호") && lines[0].Contains("판정"), "머리글");
    var ng = Directory.GetFiles(log.NgFolder);
    Equal(1, ng.Length, "불량 사진 수");
    True(Path.GetFileName(ng[0]).StartsWith("0002_"), ng[0]);
    True(log.Folder.EndsWith("20261208_145700_nut_cam"), log.Folder);
});
Test("이력: 같은 세션에 이어 쓰면 머리글을 다시 쓰지 않고 덧붙임", () =>
{
    var root = Temp();
    var log = new InspectionLog(root, "m", DateTime.Now);
    var f = new Frame(new byte[12], 2, 2, "a.png", null);
    for (int i = 1; i <= 3; i++) log.Append(new InspectionRecord(i, DateTime.Now, "a.png", 1f, null, 1), 2f, f);
    Equal(4, File.ReadAllLines(log.CsvPath).Length, "머리글 1 + 3건");
});

int failed = 0;
foreach (var (name, body) in tests)
{
    try { body(); Console.WriteLine($"  통과  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  실패  {name}\n        {ex.Message}"); }
}
Console.WriteLine($"\n{tests.Count - failed}/{tests.Count} 통과");
return failed == 0 ? 0 : 1;
