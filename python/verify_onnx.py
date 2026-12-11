"""model.onnx가 Python(torch) 기준 값과 같은 결과를 내는지 시험. torch 없이 onnxruntime+numpy+PIL만 사용
(= C#이 하게 될 일을 그대로 흉내 낸 것: 전처리 → ONNX 실행 → 후처리 → 점수).
사용: python -I python/verify_onnx.py metal_nut
"""
import json
import sys
import time
from pathlib import Path

import numpy as np
import onnxruntime as ort
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent


def preprocess(path, cfg):
    r, c = cfg["resize"], cfg["crop"]
    img = Image.open(path).convert("RGB").resize((r, r), Image.BILINEAR)
    o = (r - c) // 2
    arr = np.asarray(img, dtype=np.float32)[o:o + c, o:o + c] / 255.0
    arr = (arr - np.array(cfg["mean"], np.float32)) / np.array(cfg["std"], np.float32)
    return arr.transpose(2, 0, 1)[None].copy()


def upsample_axis(n_in, n_out):
    """bilinear, align_corners=False 의 가중치 행렬 (n_out, n_in)."""
    w = np.zeros((n_out, n_in), np.float32)
    for i in range(n_out):
        src = (i + 0.5) * n_in / n_out - 0.5
        src = max(src, 0.0)
        i0 = min(int(np.floor(src)), n_in - 1)
        i1 = min(i0 + 1, n_in - 1)
        f = src - i0
        w[i, i0] += 1 - f
        w[i, i1] += f
    return w


def postprocess(patch28, cfg):
    c, sigma = cfg["crop"], cfg["gaussian_sigma"]
    w = upsample_axis(28, c)
    m = w @ patch28 @ w.T
    k = int(4 * sigma) * 2 + 1
    ax = np.arange(k, dtype=np.float32) - k // 2
    g = np.exp(-(ax ** 2) / (2 * sigma ** 2))
    g /= g.sum()
    p = np.pad(m, k // 2, mode="reflect")
    p = np.apply_along_axis(lambda v: np.convolve(v, g, mode="valid"), 1, p)
    p = np.apply_along_axis(lambda v: np.convolve(v, g, mode="valid"), 0, p)
    return p[:, :]


def main():
    cat = sys.argv[1]
    d = ROOT / "models" / cat
    cfg = json.loads((d / "config.json").read_text(encoding="utf-8"))
    ref = json.loads((d / "reference" / "reference.json").read_text(encoding="utf-8"))
    sess = ort.InferenceSession(str(d / "model.onnx"), providers=["CPUExecutionProvider"])
    ok = True
    print(f"{'이미지':14} {'입력차이':>10} {'28x28차이':>10} {'점수(ONNX)':>11} {'점수(기준)':>11} {'점수차':>8}")
    for it in ref:
        x_ref = np.load(d / "reference" / f"{it['name']}_input.npy")[None]
        p_ref = np.load(d / "reference" / f"{it['name']}_patch28.npy")
        x_np = preprocess(ROOT / it["image"], cfg)
        out = sess.run(None, {"image": x_ref})[0][0, 0]
        out_np = sess.run(None, {"image": x_np})[0][0, 0]
        s_ref = float(postprocess(out, cfg).max())
        s_np = float(postprocess(out_np, cfg).max())
        in_diff = float(np.abs(x_np - x_ref).max())
        print(f"{it['name']:14} {in_diff:10.5f} {np.abs(out - p_ref).max():10.5f} {s_ref:11.4f} {it['image_score']:11.4f} {abs(s_np - it['image_score']):8.4f}")
        ok &= np.abs(out - p_ref).max() < 1e-2 and abs(s_ref - it["image_score"]) < 1e-2
    t = time.time()
    for _ in range(10):
        sess.run(None, {"image": x_ref})
    print(f"ONNX 실행 {(time.time() - t) / 10 * 1000:.0f} ms/장 (CPU, 전체 모델)")
    print("일치 시험:", "통과" if ok else "실패")


if __name__ == "__main__":
    main()
