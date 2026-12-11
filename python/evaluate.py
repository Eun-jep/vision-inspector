"""너트 PatchCore 정확도 측정. 사용: python python/evaluate.py metal_nut [--coreset 0.1]

학습 220장 중 20장은 '기준선 정하기용'으로 떼어 놓고(은행에 안 넣음) 200장으로 은행을 만든다.
기준선 = 떼어 둔 정상 20장 점수의 최댓값 * 여유. 테스트 점수는 기준선 정하는 데 쓰지 않는다.
"""
import argparse
import json
import time
from pathlib import Path

import numpy as np
import torch
from PIL import Image
from sklearn.metrics import roc_auc_score

import patchcore as pc

ROOT = Path(__file__).resolve().parent.parent


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("category")
    ap.add_argument("--coreset", type=float, default=0.1)
    ap.add_argument("--val", type=int, default=None, help="기준선용으로 떼어 둘 정상 장수(기본: 20장, 사진이 100장 미만이면 5분의 1)")
    ap.add_argument("--root", default="mvtec", help="data/ 아래 데이터 폴더 이름 (mvtec 또는 custom)")
    ap.add_argument("--out", default=None)
    ap.add_argument("--save-bank", default=None, help="기억 은행을 이 경로에 저장(.pt)")
    a = ap.parse_args()
    torch.manual_seed(0)
    base = ROOT / "data" / a.root / a.category
    train = sorted((base / "train" / "good").glob("*.png"))
    if a.val is None:
        a.val = 20 if len(train) >= 100 else max(5, len(train) // 5)
    rng = np.random.RandomState(0)
    order = rng.permutation(len(train))
    val_paths = [train[i] for i in order[:a.val]]
    fit_paths = [train[i] for i in order[a.val:]]

    tests, labels, types, masks = [], [], [], []
    for d in sorted((base / "test").iterdir()):
        for p in sorted(d.glob("*.png")):
            tests.append(p)
            labels.append(0 if d.name == "good" else 1)
            types.append(d.name)
            if d.name == "good":
                masks.append(np.zeros((pc.CROP, pc.CROP), bool))
            else:
                mp = base / "ground_truth" / d.name / (p.stem + "_mask.png")
                if mp.exists():
                    m = Image.open(mp).convert("L").resize((pc.RESIZE, pc.RESIZE), Image.NEAREST)
                    o = (pc.RESIZE - pc.CROP) // 2
                    masks.append(np.asarray(m)[o:o + pc.CROP, o:o + pc.CROP] > 0)
                else:
                    masks.append(None)  # 불량 위치 정답이 없는 사진(직접 찍은 것)
    labels = np.array(labels)
    if labels.sum() == 0 or (labels == 0).sum() == 0:
        raise SystemExit("test 폴더에 정상(good)과 불량 사진이 모두 있어야 정확도를 잴 수 있습니다.")

    t0 = time.time()
    model = pc.FeatureExtractor()
    fit = pc.extract(model, fit_paths)
    print(f"학습 특징 {tuple(fit.shape)} {time.time() - t0:.0f}s", flush=True)
    flat = fit.reshape(-1, fit.shape[-1])
    n_sel = int(len(flat) * a.coreset)
    t1 = time.time()
    bank = pc.greedy_coreset(flat, n_sel)
    print(f"기억 은행 {tuple(bank.shape)} (코어셋 {a.coreset:.0%}) {time.time() - t1:.0f}s", flush=True)
    del fit, flat
    if a.save_bank:
        Path(a.save_bank).parent.mkdir(parents=True, exist_ok=True)
        torch.save({"bank": bank, "val_paths": [str(p) for p in val_paths]}, a.save_bank)
        print("은행 저장", a.save_bank, flush=True)

    def score(paths):
        feats = pc.extract(model, paths)
        t = time.time()
        s28 = pc.patch_scores(bank, feats)
        amap = pc.anomaly_map(s28)
        return amap, (time.time() - t) / len(paths)

    vmap, _ = score(val_paths)
    val_scores = vmap.flatten(1).max(1).values.numpy()
    tmap, sec = score(tests)
    img_scores = tmap.flatten(1).max(1).values.numpy()

    img_auc = roc_auc_score(labels, img_scores)
    if all(m is not None for m in masks):
        gt = np.stack(masks)
        pix_auc = roc_auc_score(gt.reshape(-1), tmap.numpy().reshape(-1))
    else:
        pix_auc = float("nan")  # 위치 정답 없음 → 픽셀 AUROC는 계산하지 않음
    thr = float(val_scores.max() * 1.0)
    pred = img_scores > thr
    tp = int((pred & (labels == 1)).sum()); fn = int((~pred & (labels == 1)).sum())
    fp = int((pred & (labels == 0)).sum()); tn = int((~pred & (labels == 0)).sum())
    per_type = {}
    for t in sorted(set(types)):
        i = np.array([x == t for x in types])
        if t == "good":
            per_type[t] = {"n": int(i.sum()), "오검출(정상을 불량으로)": int(pred[i].sum())}
        else:
            per_type[t] = {"n": int(i.sum()), "검출": int(pred[i].sum()), "미검출": int((~pred[i]).sum())}
    res = {
        "category": a.category, "coreset": a.coreset, "bank_size": int(bank.shape[0]),
        "image_auroc": round(float(img_auc), 4), "pixel_auroc": None if pix_auc != pix_auc else round(float(pix_auc), 4),
        "threshold": round(thr, 4), "val_score_max": round(float(val_scores.max()), 4),
        "good_test_score_range": [round(float(img_scores[labels == 0].min()), 3), round(float(img_scores[labels == 0].max()), 3)],
        "defect_score_min": round(float(img_scores[labels == 1].min()), 3),
        "confusion": {"TP": tp, "FN": fn, "FP": fp, "TN": tn},
        "per_type": per_type, "sec_per_image_distance_cpu": round(sec, 3),
    }
    print(json.dumps(res, ensure_ascii=False, indent=2))
    out = Path(a.out) if a.out else ROOT / "results" / f"{a.category}_eval.json"
    out.parent.mkdir(exist_ok=True)
    out.write_text(json.dumps(res, ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
