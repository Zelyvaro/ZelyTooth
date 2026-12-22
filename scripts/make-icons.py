# -*- coding: utf-8 -*-
"""Génère les icônes de ZelyTooth (logo ZT) : assets/zelytooth.ico, assets/zelytooth-256.png, assets/zelytooth-1024.png.

Le logo : un Z (dégradé bleu) et un T (blanc) qui partagent la barre du haut, légèrement penchés.
Mêmes coordonnées (grille 100 × 100) que Logo.cs (Windows) et SplashView.java (Android).
Usage : python scripts/make-icons.py
"""
import os
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SLANT = 0.16
Z = [(16, 32), (46, 32), (16, 68), (46, 68)]
T_BAR = [(46, 32), (84, 32)]
T_STEM = [(67, 32), (67, 68)]
WIDTH = 8.5
C1, C2 = (79, 140, 255), (0, 214, 255)


def sk(p):
    x, y = p
    return (x - SLANT * (y - 50), y)


def mask(size, lines, scale, off):
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    w = WIDTH * scale
    for pts in lines:
        pts = [(sk(p)[0] * scale + off, sk(p)[1] * scale + off) for p in pts]
        d.line(pts, fill=255, width=int(round(w)), joint="curve")
        for (x, y) in pts:
            d.ellipse([x - w / 2, y - w / 2, x + w / 2, y + w / 2], fill=255)
    return m


def gradient(size):
    g = Image.new("RGB", (size, size))
    px = g.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * size)
            px[x, y] = tuple(int(C1[i] + (C2[i] - C1[i]) * t) for i in range(3))
    return g


def icon(size, tile=True):
    S = 1024
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    if tile:
        sq = Image.new("L", (S, S), 0)
        ImageDraw.Draw(sq).rounded_rectangle([0, 0, S - 1, S - 1], radius=int(S * 0.23), fill=255)
        img.paste(Image.new("RGBA", (S, S), (18, 21, 28, 255)), (0, 0), sq)
    # Petites tailles : logo plus grand et plus épais pour rester lisible.
    scale = S / 100 * (1.12 if size <= 32 else 1.0)
    off = (S - 100 * scale) / 2
    mz = mask(S, [Z], scale, off)
    mt = mask(S, [T_BAR, T_STEM], scale, off)
    both = Image.composite(mz, mt, mz)
    if size >= 48:
        glow = Image.new("RGBA", (S, S), C1 + (0,))
        glow.putalpha(both.filter(ImageFilter.GaussianBlur(S * 0.03)).point(lambda v: int(v * 0.7)))
        img = Image.alpha_composite(img, glow)
    zl = gradient(S).convert("RGBA")
    zl.putalpha(mz)
    img = Image.alpha_composite(img, zl)
    tl = Image.new("RGBA", (S, S), (255, 255, 255, 255))
    tl.putalpha(mt)
    img = Image.alpha_composite(img, tl)
    return img.resize((size, size), Image.LANCZOS)


def main():
    assets = os.path.join(ROOT, "assets")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    imgs = [icon(s) for s in sizes]
    imgs[-1].save(os.path.join(assets, "zelytooth.ico"), sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
    imgs[-1].save(os.path.join(assets, "zelytooth-256.png"))
    icon(1024).save(os.path.join(assets, "zelytooth-1024.png"))
    print("icônes écrites dans", assets)


if __name__ == "__main__":
    main()
