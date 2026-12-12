#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""WinAgent 应用图标生成器（2026-12-12 改为 dog 图标）。

设计源 = src/WinAgent/Resources/app-icon.png（512x512 RGBA，柴犬头像）。
本脚本把它转成 Windows 多尺寸 ICO（16/24/32/48/64/128/256，PNG 压缩条目），
供 WinAgent.csproj 的 <ApplicationIcon> 使用。

用法：python tools/dev/make-app-icon.py   （在仓库根目录执行）
依赖：Pillow。无网络、无外部渲染器。
"""
import os
import sys

from PIL import Image

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC_PNG = os.path.join(REPO, "src", "WinAgent", "Resources", "app-icon.png")
OUT_ICO = os.path.join(REPO, "src", "WinAgent", "Resources", "app.ico")
SIZES = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]


def main():
    if not os.path.exists(SRC_PNG):
        print("missing source:", SRC_PNG)
        return 1

    im = Image.open(SRC_PNG).convert("RGBA")
    w, h = im.size
    if w != h:  # 居中补透明边，保证方形
        side = max(w, h)
        canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
        canvas.paste(im, ((side - w) // 2, (side - h) // 2))
        im = canvas
        print("padded to square:", im.size)

    im.save(OUT_ICO, format="ICO", sizes=SIZES)
    print("wrote", OUT_ICO, "sizes:", SIZES)
    return 0


if __name__ == "__main__":
    sys.exit(main())
