"""학습 결과(기억 은행)를 C#이 쓸 파일로 내보낸다.

만드는 것 (models/<category>/):
  model.onnx     입력 (1,3,224,224) 정규화된 사진 → 출력 (1,1,28,28) 조각별 이상 거리
                 (특징 추출 + 기억 은행과의 최근접 거리까지 한 그래프에 넣음. C#은 이것만 실행)
  config.json    전처리 값·후처리 값·기준선(임계값)
  reference/     Python이 계산한 기준 값(입력 텐서·28x28 출력·최종 점수) → C#/ONNX 결과 일치 시험용
사용: python python/export.py metal_nut
"""
import argparse
import json
from pathlib import Path

import numpy as np
import torch

import patchcore as pc

ROOT = Path(__file__).resolve().parent.parent


class OnnxModel(torch.nn.Module):
    def __init__(self, bank):
        super().__init__()
        self.fe = pc.FeatureExtractor()
        self.register_buffer("bank", bank)
        self.register_buffer("bank_sq", (bank ** 2).sum(1))

    def forward(self, x):
        f = self.fe(x)[0]  # (784,1536)
        d2 = (f ** 2).sum(1, keepdim=True) + self.bank_sq[None] - 2.0 * f @ self.bank.T
        d = d2.min(dim=1).values.clamp(min=0).sqrt()
        return d.reshape(1, 1, 28, 28)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("category")
    ap.add_argument("--root", default="mvtec", help="data/ 아래 데이터 폴더 이름")
    ap.add_argument("--threshold", type=float, default=None, help="기본: 떼어 둔 정상 점수 최댓값")
    a = ap.parse_args()
    out = ROOT / "models" / a.category
    ck = torch.load(out / "bank.pt", weights_only=True)
    bank = ck["bank"]
    model = OnnxModel(bank).eval()

    # --- 기준 값: 떼어 둔 정상 + 테스트에서 종류별로 몇 장 ---
    base = ROOT / "data" / a.root / a.category / "test"
    picks = []
    for d in sorted(base.iterdir()):
        ps = sorted(d.glob("*.png"))
        picks += ps[:2] if d.name == "good" else ps[:2]
    val_paths = [Path(p) for p in ck["val_paths"]]

    @torch.no_grad()
    def run(paths):
        x = torch.stack([pc.load_image(p) for p in paths])
        s28 = torch.cat([model(x[i:i + 1]) for i in range(len(x))])[:, 0]
        amap = pc.anomaly_map(s28)
        return x, s28, amap.flatten(1).max(1).values

    _, _, vs = run(val_paths)
    thr = a.threshold if a.threshold is not None else float(vs.max())
    x, s28, score = run(picks)

    ref = out / "reference"
    ref.mkdir(exist_ok=True)
    items = []
    for i, p in enumerate(picks):
        stem = f"{p.parent.name}_{p.stem}"
        np.save(ref / f"{stem}_input.npy", x[i].numpy())
        np.save(ref / f"{stem}_patch28.npy", s28[i].numpy())
        items.append({"image": str(p.relative_to(ROOT)).replace("\\", "/"), "name": stem,
                      "image_score": round(float(score[i]), 6), "label": p.parent.name})
    (ref / "reference.json").write_text(json.dumps(items, ensure_ascii=False, indent=2), encoding="utf-8")

    cfg = {
        "category": a.category, "resize": pc.RESIZE, "crop": pc.CROP,
        "mean": pc.MEAN.tolist(), "std": pc.STD.tolist(),
        "resize_note": "PIL BILINEAR(축소 시 안티앨리어싱 포함) 기준. C# 전처리는 이 결과와 맞춰야 함",
        "patch_grid": 28, "gaussian_sigma": 4.0, "upsample": "bilinear, align_corners=False",
        "score": "가우시안 처리한 224x224 지도의 최댓값", "threshold": round(thr, 4),
        "bank_size": int(bank.shape[0]), "feature_dim": int(bank.shape[1]),
    }
    (out / "config.json").write_text(json.dumps(cfg, ensure_ascii=False, indent=2), encoding="utf-8")

    torch.onnx.export(model, torch.zeros(1, 3, pc.CROP, pc.CROP), str(out / "model.onnx"),
                      input_names=["image"], output_names=["patch_dist"], opset_version=17, dynamo=False)
    print("내보냄", out, "임계값", thr)


if __name__ == "__main__":
    main()
