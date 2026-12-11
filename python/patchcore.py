"""PatchCore 이상 탐지 핵심 (정상 사진만으로 학습).

흐름: 사진 → 사전학습 CNN(wide_resnet50_2)의 중간층 특징(작은 조각 단위)
      → 정상 조각 특징을 '기억 은행'에 저장(코어셋으로 줄임)
      → 새 사진의 각 조각이 은행의 가장 가까운 정상 조각과 얼마나 먼지가 이상 점수.
"""
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F
import torchvision
from PIL import Image

RESIZE = 256
CROP = 224
MEAN = np.array([0.485, 0.456, 0.406], dtype=np.float32)
STD = np.array([0.229, 0.224, 0.225], dtype=np.float32)
WEIGHTS = Path(__file__).resolve().parent.parent / "models" / "weights" / "wide_resnet50_2-95faca4d.pth"


def load_image(path):
    """RESIZE로 줄이고 가운데 CROP만 잘라 (3,CROP,CROP) 텐서로. 모델 입력과 C#이 똑같이 따라 할 기준."""
    img = Image.open(path).convert("RGB").resize((RESIZE, RESIZE), Image.BILINEAR)
    off = (RESIZE - CROP) // 2
    arr = np.asarray(img, dtype=np.float32)[off:off + CROP, off:off + CROP] / 255.0
    arr = (arr - MEAN) / STD
    return torch.from_numpy(arr.transpose(2, 0, 1).copy())


class FeatureExtractor(torch.nn.Module):
    """layer2(28x28)+layer3(14x14→28x28)를 3x3 평균으로 이웃과 섞어 이어 붙임 → (B, 784, 1536)."""

    def __init__(self):
        super().__init__()
        net = torchvision.models.wide_resnet50_2()
        net.load_state_dict(torch.load(WEIGHTS, weights_only=True))
        net.eval()
        self.stem = torch.nn.Sequential(net.conv1, net.bn1, net.relu, net.maxpool, net.layer1)
        self.layer2, self.layer3 = net.layer2, net.layer3

    def forward(self, x):
        f2 = self.layer2(self.stem(x))
        f3 = self.layer3(f2)
        f2 = F.avg_pool2d(f2, 3, 1, 1)
        f3 = F.avg_pool2d(f3, 3, 1, 1)
        f3 = F.interpolate(f3, size=f2.shape[-2:], mode="bilinear", align_corners=False)
        f = torch.cat([f2, f3], dim=1)  # (B,1536,28,28)
        return f.flatten(2).transpose(1, 2)  # (B,784,1536)


@torch.no_grad()
def extract(model, paths, batch=16):
    out = []
    for i in range(0, len(paths), batch):
        x = torch.stack([load_image(p) for p in paths[i:i + batch]])
        out.append(model(x))
    return torch.cat(out)  # (N,784,1536)


@torch.no_grad()
def greedy_coreset(feats, n_select, proj_dim=128, seed=0):
    """먼저 뽑은 점들과 가장 먼 점을 계속 고르는 방식(k-center)으로 은행을 줄임."""
    g = torch.Generator().manual_seed(seed)
    proj = torch.randn(feats.shape[1], proj_dim, generator=g) / proj_dim ** 0.5
    z = feats @ proj
    idx = [int(torch.randint(len(z), (1,), generator=g))]
    mind = torch.cdist(z, z[idx[0]][None]).squeeze(1)
    for _ in range(n_select - 1):
        nxt = int(torch.argmax(mind))
        idx.append(nxt)
        mind = torch.minimum(mind, torch.cdist(z, z[nxt][None]).squeeze(1))
    return feats[idx]


@torch.no_grad()
def patch_scores(bank, feats):
    """feats (N,784,1536) → 조각별 최근접 거리 (N,28,28)."""
    out = []
    for f in feats:
        d = torch.cdist(f, bank).min(dim=1).values
        out.append(d.reshape(28, 28))
    return torch.stack(out)


def anomaly_map(score28, sigma=4.0):
    """28x28 → CROP x CROP 으로 키우고 가우시안으로 부드럽게."""
    m = F.interpolate(score28[:, None], size=(CROP, CROP), mode="bilinear", align_corners=False)
    k = int(4 * sigma) * 2 + 1
    ax = torch.arange(k, dtype=torch.float32) - k // 2
    g = torch.exp(-(ax ** 2) / (2 * sigma ** 2))
    g = g / g.sum()
    m = F.conv2d(F.pad(m, (k // 2, k // 2, 0, 0), mode="reflect"), g.view(1, 1, 1, k))
    m = F.conv2d(F.pad(m, (0, 0, k // 2, k // 2), mode="reflect"), g.view(1, 1, k, 1))
    return m[:, 0]
