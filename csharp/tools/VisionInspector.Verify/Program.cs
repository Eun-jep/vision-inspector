using System.Diagnostics;
using System.Text.Json;
using VisionInspector.Core;

// C# 검사 핵심이 Python 기준 값과 같은 결과를 내는지 시험한다.
//  (A) 기준 입력(npy) → ONNX → 조각 격자 값 비교      : C#의 ONNX 실행이 맞는지
//  (B) PNG → C# 전처리 → 입력 비교                      : PIL 축소를 제대로 따라 했는지
//  (C) PNG → 전체 → 점수 비교                           : 최종 점수 영향
// 사용: VisionInspector.Verify <models/품목 폴더>
if (args.Length > 0 && args[0] == "--devices")
{
    // 연결된 웹캠 목록만 보여 준다 (카메라를 켜거나 촬영하지 않음)
    var devices = WebcamSource.ListDevices();
    Console.WriteLine($"연결된 웹캠 {devices.Count}개");
    foreach (var (id, name) in devices) Console.WriteLine($"  {name}  [{id}]");
    return 0;
}
if (args.Length > 0 && args[0] == "--capture")
{
    // 웹캠에서 몇 장 받아 크기·밝기·점수·시간만 출력한다. 사진은 저장하지 않는다.
    var devs = WebcamSource.ListDevices();
    if (devs.Count == 0) { Console.WriteLine("연결된 웹캠이 없습니다."); return 1; }
    int count = args.Length > 1 ? int.Parse(args[1]) : 5;
    using var cam = WebcamSource.Open(devs[0].Id, devs[0].Name);
    using var insp = new OnnxInspector(FindModelDir("metal_nut"));
    Console.WriteLine(cam.Description + " / " + cam.ExposureStatus);
    Console.WriteLine(cam.DebugControls());
    for (int i = 0; i < count; i++)
    {
        var cap = Stopwatch.StartNew();
        var f = cam.Next()!;
        double grab = cap.Elapsed.TotalMilliseconds;
        cap.Restart();
        var r = insp.Inspect(f);
        double infer = cap.Elapsed.TotalMilliseconds;
        double mean = f.Rgb.Select(b => (double)b).Average();
        Console.WriteLine($"  {f.Name}  {f.Width}x{f.Height}  평균밝기 {mean:F0}/255  점수 {r.Score:F2}({(r.IsDefect ? "NG" : "OK")}, 기준선 {r.Threshold:F2})  촬영 {grab:F0}ms + 판정 {infer:F0}ms");
    }
    return 0;
}
var dir = args.Length > 0 ? args[0] : FindModelDir("metal_nut");
var root = Path.GetFullPath(Path.Combine(dir, "..", ".."));
var reference = Path.Combine(dir, "reference");
using var inspector = new OnnxInspector(dir);
var cfg = inspector.Config;
var items = JsonDocument.Parse(File.ReadAllText(Path.Combine(reference, "reference.json"))).RootElement.EnumerateArray().ToList();

Console.WriteLine($"{"이미지",-14} {"A:격자차",9} {"B:입력최대차",12} {"B:입력평균차",12} {"점수(C#)",9} {"점수(기준)",10} {"C:점수차",9}");
bool ok = true;
double worstA = 0, worstScore = 0;
foreach (var it in items)
{
    string name = it.GetProperty("name").GetString()!;
    string image = Path.Combine(root, it.GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar));
    float refScore = it.GetProperty("image_score").GetSingle();
    var refInput = LoadNpy(Path.Combine(reference, name + "_input.npy"));
    var refPatch = LoadNpy(Path.Combine(reference, name + "_patch28.npy"));

    var patch = inspector.RunPatchDistances(refInput);
    double a = Max(patch.Zip(refPatch, (x, y) => Math.Abs(x - y)));

    var mine = ImagePreprocessor.Prepare(image, cfg);
    var diff = mine.Zip(refInput, (x, y) => Math.Abs(x - y)).ToArray();
    var res = inspector.Inspect(mine);
    double c = Math.Abs(res.Score - refScore);
    worstA = Math.Max(worstA, a);
    worstScore = Math.Max(worstScore, c);
    ok &= a < 1e-3 && c < 0.01;
    Console.WriteLine($"{name,-14} {a,9:E1} {Max(diff),12:F4} {diff.Average(),12:E2} {res.Score,9:F4} {refScore,10:F4} {c,9:F5}");
}

var sample = ImagePreprocessor.Prepare(Path.Combine(root, items[0].GetProperty("image").GetString()!), cfg);
inspector.Inspect(sample); // 첫 실행은 준비 시간이 들어가므로 제외
var sw = Stopwatch.StartNew();
for (int i = 0; i < 10; i++) inspector.Inspect(sample);
double ms = sw.Elapsed.TotalMilliseconds / 10;
sw.Restart();
for (int i = 0; i < 10; i++) ImagePreprocessor.Prepare(Path.Combine(root, items[0].GetProperty("image").GetString()!), cfg);
double prep = sw.Elapsed.TotalMilliseconds / 10;
Console.WriteLine($"실행 시간: 전처리 {prep:F0} ms + ONNX·후처리 {ms:F0} ms / 장");
Console.WriteLine($"A 최대 격자 차이 {worstA:E2} (기준 < 1e-3), C 최대 점수 차이 {worstScore:F5} (기준 < 0.01)");
Console.WriteLine(ok ? "일치 시험: 통과" : "일치 시험: 실패");
return ok ? 0 : 1;

static double Max(IEnumerable<float> v) => v.Max();

static string FindModelDir(string category)
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !Directory.Exists(Path.Combine(d.FullName, "models", category))) d = d.Parent;
    return d == null ? throw new DirectoryNotFoundException("models 폴더를 찾지 못했습니다.") : Path.Combine(d.FullName, "models", category);
}

// numpy .npy (float32, 버전 1.0, C 순서) 읽기
static float[] LoadNpy(string path)
{
    var b = File.ReadAllBytes(path);
    if (b.Length < 10 || b[0] != 0x93 || b[1] != (byte)'N') throw new InvalidDataException("npy 형식이 아닙니다: " + path);
    int headerLen = b[8] | (b[9] << 8);
    var header = System.Text.Encoding.ASCII.GetString(b, 10, headerLen);
    if (!header.Contains("'<f4'") || header.Contains("'fortran_order': True")) throw new InvalidDataException("지원하지 않는 npy: " + header);
    var data = new float[(b.Length - 10 - headerLen) / 4];
    Buffer.BlockCopy(b, 10 + headerLen, data, 0, data.Length * 4);
    return data;
}
