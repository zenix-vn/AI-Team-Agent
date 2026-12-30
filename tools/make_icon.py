"""Vẽ icon của app (SVG), chụp bằng Edge rồi đóng gói thành src/AiTeam/app.ico.
Cỡ từ 32 px trở xuống dùng bản vẽ đơn giản hơn để không bị nhoè.
Chạy: python tools/make_icon.py   (cần Pillow và Microsoft Edge)"""
import io, os, struct, subprocess, sys, tempfile
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
INK = "#33143F"
EDGE = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe"


def head(x, y, r, color, light, small, w):
    """Một thành viên: đầu tròn vuông có ăng-ten."""
    face = "" if small else f"""
      <rect x="{x-r*.64}" y="{y-r*.42}" width="{r*1.28}" height="{r*.86}" rx="{r*.4}" fill="#FFF6E6" stroke="{INK}" stroke-width="{w*.6}"/>
      <ellipse cx="{x-r*.28}" cy="{y-r*.04}" rx="{r*.12}" ry="{r*.17}" fill="{INK}"/>
      <ellipse cx="{x+r*.28}" cy="{y-r*.04}" rx="{r*.12}" ry="{r*.17}" fill="{INK}"/>
      <path d="M{x-r*.13} {y+r*.17} q{r*.13} {r*.13} {r*.26} 0" fill="none" stroke="{INK}" stroke-width="{w*.5}" stroke-linecap="round"/>"""
    antenna = "" if small else f"""
      <path d="M{x} {y-r} v{-r*.3}" stroke="{INK}" stroke-width="{w}"/>
      <circle cx="{x}" cy="{y-r*1.36}" r="{r*.17}" fill="{light}" stroke="{INK}" stroke-width="{w*.8}"/>"""
    return f"""{antenna}
      <rect x="{x-r}" y="{y-r}" width="{2*r}" height="{2.3*r}" rx="{r*.78}" fill="{color}" stroke="{INK}" stroke-width="{w}"/>
      <path d="M{x-r*.66} {y-r*.35} q{r*.08} {-r*.33} {r*.42} {-r*.36}" fill="none" stroke="{light}" stroke-width="{w*.8}" stroke-linecap="round"/>
      {face}"""


def svg(small):
    w = 20 if small else 15
    m = 10 if small else 24
    if small:
        heads = (head(128, 218, 78, "#17A56B", "#17A56B", True, w) + head(384, 218, 78, "#3F74EA", "#3F74EA", True, w)
                 + head(256, 152, 92, "#E4572A", "#E4572A", True, w)
                 + '<path d="M224 138 v28 M288 138 v28" stroke="#FFF6E6" stroke-width="32" stroke-linecap="round"/>')
        lid, mark = (84, 272, 344, 156), ""
        base = '<rect x="120" y="366" width="272" height="34" fill="#FFF6E6"/>'
    else:
        heads = (head(130, 236, 62, "#1FA672", "#8BE5BF", False, w) + head(382, 236, 62, "#3F74EA", "#A9C5FF", False, w)
                 + head(256, 186, 76, "#E4572A", "#FFB694", False, w))
        lid = (130, 276, 252, 146)
        mark = f"""<path d="M150 296 h120 l-70 106 h-50 z" fill="#fff" opacity=".13"/>
          <g fill="none" stroke="#FFF6E6" stroke-width="17" stroke-linecap="round" stroke-linejoin="round">
          <path d="M218 322 l-30 28 30 28"/><path d="M294 322 l30 28 -30 28"/><path d="M269 312 l-26 76" stroke="#FFC24A"/></g>"""
        base = f"""<rect x="82" y="412" width="348" height="38" rx="19" fill="#FFF6E6" stroke="{INK}" stroke-width="{w}"/>
          <path d="M222 424 h68" stroke="#D9BC8C" stroke-width="9" stroke-linecap="round"/>"""
    x, y, lw, lh = lid
    side = 512 - 2 * m
    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512">
      <defs><linearGradient id="bg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFD873"/><stop offset="1" stop-color="#F7A233"/></linearGradient>
      <linearGradient id="lid" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#6A4FA8"/><stop offset="1" stop-color="#46307A"/></linearGradient></defs>
      <rect x="{m}" y="{m}" width="{side}" height="{side}" rx="112" fill="#D9771F"/>
      <rect x="{m}" y="{m}" width="{side}" height="{side - (0 if small else 16)}" rx="108" fill="url(#bg)"/>
      {'' if small else f'<path d="M{m+22} 150 q4 -100 104 -104 h212 q100 4 104 104" fill="none" stroke="#FFF1C4" stroke-width="10" stroke-linecap="round" opacity=".85"/>'}
      <rect x="{m}" y="{m}" width="{side}" height="{side}" rx="112" fill="none" stroke="{INK}" stroke-width="{w+3}"/>
      {heads}
      <rect x="{x}" y="{y}" width="{lw}" height="{lh}" rx="26" fill="url(#lid)" stroke="{INK}" stroke-width="{w}"/>{mark}
      {base}</svg>"""


def render(markup):
    # Chụp gấp đôi cỡ thật để thu nhỏ cho mịn.
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as d:
        page, shot = Path(d, "i.html"), Path(d, "i.png")
        page.write_text(f'<body style="margin:0;background:transparent">{markup}</body>', encoding="utf-8")
        subprocess.run([str(EDGE), "--headless=new", "--disable-gpu", f"--user-data-dir={d}/p", "--force-device-scale-factor=2",
                        "--default-background-color=00000000", "--window-size=512,512", f"--screenshot={shot}", page.as_uri()],
                       check=True, capture_output=True, timeout=60)
        return Image.open(shot).convert("RGBA").crop((0, 0, 1024, 1024))


def main():
    big, small = render(svg(False)), render(svg(True))
    images = [(s, (small if s <= 32 else big).resize((s, s), Image.LANCZOS)) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
    blobs = []
    for _, im in images:
        b = io.BytesIO(); im.save(b, "PNG", optimize=True); blobs.append(b.getvalue())
    out, offset = struct.pack("<HHH", 0, 1, len(images)), 6 + 16 * len(images)
    for (s, _), b in zip(images, blobs):
        out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(b), offset); offset += len(b)
    (ROOT / "src/AiTeam/app.ico").write_bytes(out + b"".join(blobs))
    big.resize((256, 256), Image.LANCZOS).save(ROOT / "docs/icon.png", optimize=True)
    if len(sys.argv) > 1:  # tờ xem thử trên nền sáng và tối
        sheet = Image.new("RGB", (1100, 620), "#F3F3F3"); sheet.paste("#202020", (0, 310, 1100, 620))
        for y in (20, 330):
            x = 20
            for s, im in reversed(images): sheet.paste(im, (x, y), im); x += s + 20
            x = 640
            for s, im in images[:4]:
                z = im.resize((s * 4, s * 4), Image.NEAREST); sheet.paste(z, (x, y + 145), z); x += s * 4 + 10
        sheet.save(sys.argv[1])


main()
