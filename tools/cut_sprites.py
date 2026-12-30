"""Cắt các tờ ảnh AI vẽ (nền hồng cánh sen) thành ảnh nhỏ cho văn phòng hoạt hình.

python tools/cut_sprites.py <thư mục tranh gốc> src/AiTeam/Assets/office
"""
import sys
from pathlib import Path
import numpy as np
from PIL import Image

ICONS = "home folder desk branch palette history people gear coin hourglass clipboard trophy bell rocket ok no".split()
ICONS2 = "calendar sick battery_low battery_full handover scissors".split()


def key(img):
    """Bỏ nền hồng, khử cả viền hồng còn lem ở mép."""
    a = np.asarray(img.convert("RGB")).astype(float)
    r, g, b = a[..., 0], a[..., 1], a[..., 2]
    pink = np.clip((np.minimum(r, b) - g) / 255, 0, 1)
    # Màu tím của áo có pink khoảng 0.4 nên chỉ xoá từ 0.5 trở lên.
    alpha = np.clip((0.88 - pink) / 0.38, 0, 1)
    edge = alpha < 1
    limit = np.maximum(g, 60)
    a[..., 0] = np.where(edge, np.minimum(r, limit), r)
    a[..., 2] = np.where(edge, np.minimum(b, limit + 14), b)
    return Image.fromarray(np.dstack([a, alpha * 255]).astype(np.uint8), "RGBA")


def save(img, path, size, colors=200):
    img = img.convert("RGBa").resize(size, Image.LANCZOS).convert("RGBA")
    img.quantize(colors, method=Image.Quantize.FASTOCTREE, dither=Image.Dither.NONE).save(path, optimize=True)


def cells(img, cols, rows):
    w, h = img.width / cols, img.height / rows
    for i in range(cols * rows):
        x, y = i % cols * w, i // cols * h
        yield img.crop((round(x), round(y), round(x + w), round(y + h)))


src, out = Path(sys.argv[1]), Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)
for f in sorted((src / "chars").glob("*.png")):
    for i, c in enumerate(cells(key(Image.open(f)), 3, 2), 1):
        # Chân bàn của mọi hình nằm ngang nhau.
        box = c.getbbox()
        c = c.crop((0, box[3] - round(c.height * 0.97), c.width, box[3] + round(c.height * 0.03)))
        save(c, out / f"{f.stem}_{i}.png", (400, 400))
for f in sorted((src / "rooms").glob("*.png")):
    Image.open(f).convert("RGB").resize((1152, 768), Image.LANCZOS).save(out / f"room_{f.stem}.jpg", quality=88)
for sheet, names, cols, rows in (("icons.png", ICONS, 4, 4), ("icons2.png", ICONS2, 3, 2)):
    if not (src / sheet).exists():
        continue
    for name, c in zip(names, cells(key(Image.open(src / sheet)), cols, rows)):
        c = c.crop(c.getbbox())
        side = max(c.size)
        sq = Image.new("RGBA", (side, side))
        sq.paste(c, ((side - c.width) // 2, (side - c.height) // 2))
        save(sq, out / f"icon_{name}.png", (128, 128))
