"""Génère assets/relais.ico et assets/relais-256.png (même dessin que l'icône Android)."""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
S = 1024


def draw(size: int) -> Image.Image:
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((0, 0, S - 1, S - 1), radius=230, fill=(18, 21, 28, 255))
    blue, white = (79, 140, 255, 255), (255, 255, 255, 255)
    k = S / 108 * 1.45  # le dessin Android tient dans 66 dp : on l'agrandit pour remplir l'icône
    cx = cy = S / 2

    def p(x, y):
        return (cx + (x - 54) * k, cy + (y - 54) * k)

    w = int(5 * k)
    d.line([p(40, 54), p(68, 54)], fill=blue, width=w)
    r = 9 * k
    c = p(34, 54)
    d.ellipse((c[0] - r, c[1] - r, c[0] + r, c[1] + r), fill=blue)
    pts = [p(62, 40), p(76, 54), p(62, 68)]
    d.line(pts, fill=white, width=w, joint="curve")
    for q in (pts[0], pts[2]):
        d.ellipse((q[0] - w / 2, q[1] - w / 2, q[0] + w / 2, q[1] + w / 2), fill=white)
    return img.resize((size, size), Image.LANCZOS)


def main():
    out = ROOT / "assets"
    out.mkdir(exist_ok=True)
    big = draw(256)
    big.save(out / "relais-256.png")
    big.save(out / "relais.ico", sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])


if __name__ == "__main__":
    main()
