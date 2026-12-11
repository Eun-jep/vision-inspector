# Vision Inspector — 머신비전 불량 판정 (C# + AI 이상 탐지)

웹캠으로 찍은 부품 사진을 **정상 / 불량**으로 판정하고, 불량이면 **어디가 이상한지 열지도로 표시**하는 Windows 프로그램입니다.
불량 사진 없이 **정상 사진만으로 학습**하는 이상 탐지(PatchCore) 방식이고, 실행하는 쪽은 전부 **C#(WPF + ONNX Runtime)** 입니다. Python은 모델을 만들 때만 한 번 씁니다.

## 무엇을 하나

1. 사진 한 장이 들어오면 약 0.2초(CPU) 안에 점수를 낸다.
2. 점수가 기준선보다 크면 불량(NG), 아니면 양품(OK).
3. 불량이면 화면에 붉은 열지도로 이상 위치를 보여 준다.
4. 사진의 정답을 알 수 있으면(폴더 구조 `test/good`, `test/bent` …) 일치율·오검출·미검출을 자동으로 센다.
5. 모든 검사를 `history/` 폴더에 CSV로 남기고, 불량 사진은 따로 저장한다.

## 구조

```
웹캠(또는 이미지 폴더) ─▶ 전처리(C#) ─▶ ONNX 모델(C#) ─▶ 점수·열지도 후처리(C#) ─▶ 판정·화면·이력
                                            ▲
                         오프라인에서 한 번만: Python(PyTorch)으로 학습 → model.onnx 내보내기
```

| 위치 | 내용 |
|---|---|
| `csharp/src/VisionInspector.Core` | 전처리, ONNX 추론, 후처리, 집계, 웹캠, 시뮬레이터용 영역 탐색, 이력 저장 |
| `csharp/src/VisionInspector.App` | WPF 화면 (검사 화면, 보여 주는 창, 영역 지정, 학습 사진 자동 촬영) |
| `csharp/tools/VisionInspector.Verify` | C# 결과가 Python과 같은지 비교하는 도구 |
| `csharp/tests/VisionInspector.Core.Tests` | 시험 42개 (외부 시험 패키지 없이 만든 실행기) |
| `python/` | 학습(`evaluate.py`), ONNX 내보내기(`export.py`), 검증(`verify_onnx.py`) |
| `models/<품목>/` | `config.json`(기준선 포함). `model.onnx`·`bank.pt`는 용량 때문에 올리지 않고 직접 만듭니다 |

## 방법: PatchCore

정상 사진만으로 "정상이 어떻게 생겼는지"를 기억해 두고, 새 사진이 그 기억과 얼마나 다른지로 판정합니다.

- 특징 추출: wide_resnet50_2(ImageNet 사전학습)의 layer2 + layer3 → 28×28 칸마다 1536차원 특징
- 기억 은행: 정상 사진의 특징 중 대표만 골라 담음(coreset 10%, 15,680개)
- 점수: 새 사진의 각 칸에서 기억 은행까지의 최근접 거리 → 업샘플 + 가우시안 → 사진 점수는 최댓값
- 기준선: 학습에 쓰지 않은 정상 사진들의 점수에서 정함
- ONNX 안에 특징 추출과 거리 계산이 모두 들어 있어, C#은 사진을 넣고 28×28 점수판을 받습니다.

### C#과 Python이 같은 결과를 내는지

사진 크기 조절을 Python(PIL) 방식 그대로 C#에 구현했고, 입력 텐서 차이 0, 점수 차이 0.00000으로 확인했습니다(`VisionInspector.Verify`). 이 일치는 시험(Core.Tests)에도 들어 있습니다.

## 결과

데이터: [MVTec AD](https://www.mvtec.com/company/research/datasets/mvtec-ad) 의 `metal_nut` (정상 학습 220장, 시험 정상 22 + 불량 93: bent·color·flip·scratch).

| 실험 | 이미지 AUROC | 불량 찾음 | 정상 오판 |
|---|---|---|---|
| ① 원본 사진 파일 (`metal_nut`) | **0.998** (픽셀 0.985) | 93 / 93 | 3 / 22 |
| ② 웹캠으로 찍은 사진, 사진 파일로 시험 (`nut_cam3`) | **0.983** | 91 / 93 | 3 / 22 |
| ③ ② 모델로 **웹캠 실시간** 판정 (시험 사진 101장) | — | 76 / 80 (미검출 4) | 오검출 2 / 21 |

③ 정답 일치는 **95 / 101 (94.1 %)** 입니다. 앱이 남긴 검사 이력을 그대로 보관했습니다: [`results/live_nut_cam3_101.csv`](results/live_nut_cam3_101.csv). (이전 설치의 `nut_cam2`는 115장 중 110장, 95.7 %: [`results/live_nut_cam2_115.csv`](results/live_nut_cam2_115.csv))

- 정상 점수 1.71~2.22(평균 1.96), 불량 점수 최저 1.93(평균 2.67)로 기준선(2.11) 근처에서 겹칩니다. 오검출 2장은 점수 2.21·2.22, 미검출 4장은 1.93·2.03·2.09·2.10이라 모두 기준선 바로 근처입니다.
- 기준선을 올리면 오검출은 줄고 미검출은 늘어납니다(앱의 슬라이더로 바로 확인 가능). 기준선은 시험 결과가 아니라 학습에서 따로 뺀 정상 사진으로 정했습니다.
- ②와 ③이 거의 같다는 것은, 웹캠으로 보여 주는 창을 찍어 실시간으로 판정해도 사진 파일로 측정한 정확도가 유지된다는 뜻입니다.

## 스크린샷

웹캠이 모니터의 "보여 주는 창"을 찍어 판정하는 실제 실행 화면입니다(왼쪽 사진이 웹캠이 찍은 화면, 오른쪽이 보여 주는 창).

**정상 (양품 OK)** — 점수 1.98 < 기준선 2.11

![정상 판정](docs/portfolio/04_live_ok_nut_cam3.png)

**불량 (NG)** — 점수 2.86, 붉은 열지도가 실제 흠집 위치와 같습니다.

![불량 판정](docs/portfolio/05_live_ng_nut_cam3.png)

**한 바퀴 실행 결과** — 101장 중 95장 일치(94 %), 오검출 2·미검출 4

![101장 실행 결과](docs/portfolio/06_live_full_run_nut_cam3.png)

**원본 사진 vs 웹캠으로 찍은 사진** — 같은 너트를 웹캠으로 찍으면 화질·조명이 이렇게 달라집니다.

![원본과 웹캠 사진 비교](docs/portfolio/08_original_vs_webcam_nut_cam3.png)

**웹캠으로 직접 촬영한 학습·시험 사진 (일부)**

![웹캠 촬영 사진 모음](docs/portfolio/09_webcam_captured_samples.png)

### 설치가 바뀌면 다시 학습해야 합니다 (실제로 겪은 일)

처음 만든 웹캠 모델(`nut_cam`, AUROC 0.991, 실시간 148 / 158 일치)을 쓰다가 웹캠·보여 주는 창의 위치를 조금 옮기고 영역을 다시 잡았더니, **정상 사진의 점수가 1.7~2.2에서 2.5~2.6으로 올라 정상이 거의 전부 불량으로 판정**되었습니다(정상 7장 중 6장 오검출). 모델은 학습 때의 화면 구성을 기준으로 삼기 때문에 설치가 달라지면 점수 기준이 통째로 밀립니다. 새 설치 상태에서 학습 사진 335장을 다시 찍고 재학습한 모델이 `nut_cam2`이고, 이 모델로 정상 점수가 다시 원래 범위로 돌아왔습니다. 그 뒤 햇빛이 바뀌어 웹캠 자동 노출로 사진 밝기가 학습 때보다 올라가자(평균 약 96 → 109) 같은 일이 다시 생겼습니다. 사용한 웹캠은 노출 고정을 지원하지 않아(앱이 확인), 햇빛이 없는 시간에 사진을 다시 찍어 만든 모델이 위 `nut_cam3`입니다.

## 웹캠 데모 방식과 한계 (정직하게)

물리 시료와 별도 모니터 없이 **PC 한 대 + USB 웹캠**만으로 시연하기 위해 "화면 시뮬레이터"를 만들었습니다.

- 모니터에 띄운 "보여 주는 창"에 MVTec 사진을 한 장씩 띄우고, 웹캠이 그 창을 찍어 판정합니다.
- 창 위치는 검은 화면/흰 화면을 번갈아 찍어 자동으로 찾거나 직접 끌어서 지정합니다.
- 학습 사진도 같은 방식으로 자동 촬영해 **웹캠 도메인 모델**(`nut_cam3`)을 만듭니다.

한계:

- 실제 부품을 라인에서 찍은 것이 **아닙니다.** 화면을 찍은 사진이라 해상도가 낮고, 화면 반사·비스듬한 각도·모아레가 섞입니다.
- 위의 ②③ 숫자는 **학습할 때와 같은 설치 상태**(같은 화면·웹캠 위치·조명)에서 잰 값입니다. 위치나 조명이 달라지면 위 사례처럼 정확도가 크게 떨어지고, 재촬영·재학습이 필요합니다.
- 웹캠 사진은 흐려서 작은 흠집에는 약합니다(그래도 이 데이터의 scratch는 모두 찾았지만 표본이 작습니다).
- 시험 사진 115장은 학습과 기준선 결정에 쓰지 않았지만 표본이 작아서(정상 22장) 정확도 숫자의 오차가 큽니다. 같은 사진을 한 번 돌린 결과입니다.
- 불량 종류를 분류하지는 않고, "정상과 다른가"만 판정합니다.

## 실행

필요한 것: Windows 10/11, .NET 10 SDK, (웹캠 모드) USB 웹캠.
`model.onnx`(약 196MB)와 `bank.pt`는 용량 때문에 git에 올리지 않습니다. 아래 순서로 직접 만듭니다.

```powershell
# 1) 데이터: MVTec AD의 metal_nut 을 받아 data/mvtec/metal_nut 에 풀어 둔다 (라이선스 아래 참고)

# 2) 학습과 내보내기 (Python 3.12, torch/torchvision/onnx/pillow/scikit-learn)
python python/evaluate.py metal_nut --coreset 0.1 --save-bank models/metal_nut/bank.pt
python python/export.py metal_nut

# 3) C# 빌드·시험
cd csharp
dotnet build VisionInspector.slnx
dotnet run --project tests/VisionInspector.Core.Tests

# 4) 앱 실행 (이미지 폴더 모드로 바로 시작)
src/VisionInspector.App/bin/Debug/net10.0-windows10.0.19041.0/VisionInspector.exe
```

웹캠 시뮬레이터 순서: **웹캠 연결 → 보여 주는 창 열기 → 영역 지정 → ▶ 자동 촬영 시작**(학습 사진을 `data/custom/<품목>/` 에 저장) → Python으로 `--root custom` 학습·내보내기 → 앱에서 모델을 고르고 **시뮬레이터 연결 → ▶ 시작**.

## 검사 이력

검사할 때마다 `history/<시작시각>_<모델>/inspections.csv` 에 한 줄씩 남습니다(엑셀에서 열림).

`번호, 시각, 파일, 점수, 기준선, 판정, 정답, 결과, 처리시간ms, 모델`

불량으로 판정한 사진은 같은 폴더의 `ng/` 에 저장됩니다. 기록의 판정은 그 순간의 기준선으로 한 것이어서, 나중에 슬라이더를 바꿔도 CSV는 바뀌지 않습니다. 화면 집계만 새 기준선으로 다시 계산됩니다.

## 라이선스와 출처

- 데이터셋 **MVTec AD** 는 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) (비상업적 이용)입니다. 이 저장소에는 **데이터 원본도, 그 사진으로 만든 모델도 올리지 않습니다.** 포트폴리오·학습 목적으로만 사용합니다.
  - Bergmann, P., Fauser, M., Sattlegger, D., Steger, C.: *MVTec AD — A Comprehensive Real-World Dataset for Unsupervised Anomaly Detection*, CVPR 2019.
- 방법: Roth, K. et al.: *Towards Total Recall in Industrial Anomaly Detection (PatchCore)*, CVPR 2022. 이 저장소의 구현은 논문을 읽고 직접 작성한 것입니다.
- 사전학습 가중치: torchvision `wide_resnet50_2` (ImageNet).
