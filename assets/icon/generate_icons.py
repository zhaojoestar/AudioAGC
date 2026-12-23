"""Generate the AGC application / tray icon set.

The icon is a rounded emerald square containing a white audio waveform with a
horizontal target line: AGC holds the content loudness on a stable target.

Run from the repo root:
    python assets/icon/generate_icons.py

Requires Pillow + numpy. Outputs PNGs at all standard icon sizes plus
multi-resolution .ico files for the active (green) and paused (grey) states.
"""

from __future__ import annotations

from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent

# Palette
ACTIVE_TOP = (7, 84, 60)        # deep emerald, top-left
ACTIVE_BOTTOM = (17, 185, 108)  # bright emerald, bottom-right
PAUSED_TOP = (99, 108, 122)     # slate grey
PAUSED_BOTTOM = (55, 62, 74)
GLYPH = (255, 255, 255, 255)
TARGET_LINE = (207, 255, 232, 235)

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
MASTER_SIZE = 512


def _gradient(size: int, top: tuple[int, int, int], bottom: tuple[int, int, int]) -> np.ndarray:
    """Diagonal (top-left -> bottom-right) gradient, RGB float array."""
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float32)
    t = (xx + yy) / (2.0 * (size - 1))
    top_a = np.array(top, dtype=np.float32)
    bottom_a = np.array(bottom, dtype=np.float32)
    return top_a[None, None, :] * (1.0 - t[..., None]) + bottom_a[None, None, :] * t[..., None]


def _rounded_mask(size: int, radius: float) -> np.ndarray:
    """Anti-aliased rounded-square mask (float 0..1) via 2x supersampling."""
    ss = 2
    big = Image.new("L", (size * ss, size * ss), 0)
    d = ImageDraw.Draw(big)
    d.rounded_rectangle((0, 0, size * ss - 1, size * ss - 1), radius=radius * ss, fill=255)
    return np.asarray(big.resize((size, size), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0


def _draw_glyph(size: int, small: bool) -> Image.Image:
    """Draw the white bars + target line on a transparent canvas (supersampled)."""
    ss = 8
    canvas = Image.new("RGBA", (size * ss, size * ss), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)
    S = size * ss
    k = S / 512.0

    if small:
        # Simplified 3-bar mark: fewer, thicker elements read better at 16-24 px.
        bars = [
            (101, 226, 64),
            (224, 336, 64),
            (347, 250, 64),
        ]
        line_t = 30
    else:
        bars = [
            (69, 148, 46),
            (151, 248, 46),
            (233, 344, 46),
            (315, 226, 46),
            (397, 166, 46),
        ]
        line_t = 18

    center_y = 256
    for x, h, w in bars:
        d.rounded_rectangle(
            (x * k, (center_y - h / 2) * k, (x + w) * k, (center_y + h / 2) * k),
            radius=(w / 2) * k,
            fill=GLYPH,
        )

    # Target line: runs wider than the waveform, crossing it at the target level.
    line_x0, line_x1 = 46, 466
    d.rounded_rectangle(
        (line_x0 * k, (center_y - line_t / 2) * k, line_x1 * k, (center_y + line_t / 2) * k),
        radius=(line_t / 2) * k,
        fill=TARGET_LINE,
    )
    return canvas


def _premultiplied_resize(img: Image.Image, size: int) -> Image.Image:
    """Resize RGBA without dark fringes by working on premultiplied alpha."""
    arr = np.asarray(img, dtype=np.float32) / 255.0
    alpha = arr[..., 3:4]
    pm = arr[..., :3] * alpha
    pm_img = Image.fromarray(np.clip(pm * 255.0 + 0.5, 0, 255).astype(np.uint8), "RGB")
    a_img = Image.fromarray(np.clip(alpha[..., 0] * 255.0 + 0.5, 0, 255).astype(np.uint8), "L")
    pm_resized = np.asarray(pm_img.resize((size, size), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0
    a_resized = np.asarray(a_img.resize((size, size), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0
    rgb = np.zeros_like(pm_resized)
    nonzero = a_resized > 1e-4
    rgb[nonzero] = pm_resized[nonzero] / a_resized[nonzero][..., None]
    out = np.dstack([np.clip(rgb, 0, 1), a_resized[..., None]])
    return Image.fromarray(np.clip(out * 255.0 + 0.5, 0, 255).astype(np.uint8), "RGBA")


def render(size: int, top: tuple[int, int, int], bottom: tuple[int, int, int]) -> Image.Image:
    """Render one icon at the given pixel size with a size-appropriate glyph."""
    small = size <= 24
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    radius = 118.0 / 512.0 * size

    # Background: gradient clipped to a rounded square.
    grad = _gradient(size, top, bottom)
    bg = Image.fromarray(np.clip(grad + 0.5, 0, 255).astype(np.uint8), "RGB").convert("RGBA")
    mask = _rounded_mask(size, radius)
    bg.putalpha(Image.fromarray(np.clip(mask * 255.0 + 0.5, 0, 255).astype(np.uint8), "L"))
    canvas.alpha_composite(bg)

    # Subtle top sheen: keeps the large icon from looking flat.
    if size >= 48:
        yy = np.linspace(0.0, 1.0, size, dtype=np.float32)[:, None]
        sheen_alpha = 0.10 * np.clip(1.0 - yy * 2.2, 0.0, 1.0) * mask
        sheen_rgba = np.zeros((size, size, 4), dtype=np.uint8)
        sheen_rgba[..., :3] = 255
        sheen_rgba[..., 3] = np.clip(sheen_alpha * 255.0 + 0.5, 0, 255).astype(np.uint8)
        canvas.alpha_composite(Image.fromarray(sheen_rgba, "RGBA"))

    # Glyph, supersampled then resized down.
    glyph_ss = _draw_glyph(size, small)
    glyph = _premultiplied_resize(glyph_ss, size)
    canvas.alpha_composite(glyph)
    return canvas


def _save_ico(images: dict[int, Image.Image], path: Path) -> None:
    """Write an ICO with the exact per-size frames (no downsampled substitutes)."""
    sizes = sorted(images)
    base = images[sizes[-1]]
    frames = [images[s] for s in sizes[:-1]]
    base.save(
        path,
        format="ICO",
        sizes=[(s, s) for s in sizes],
        append_images=frames,
        bitmap_format="bmp",  # DIB frames (not PNG) for maximum compatibility
    )


def write_svg(path: Path) -> None:
    """Vector master matching the 5-bar (large) raster rendering."""
    bars = [
        (69, 148, 46),
        (151, 248, 46),
        (233, 344, 46),
        (315, 226, 46),
        (397, 166, 46),
    ]
    bar_markup = "\n".join(
        f'    <rect x="{x}" y="{256 - h / 2}" width="{w}" height="{h}" rx="{w / 2}" fill="#ffffff"/>'
        for x, h, w in bars
    )
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="#07543c"/>
      <stop offset="1" stop-color="#11b96c"/>
    </linearGradient>
    <linearGradient id="sheen" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#ffffff" stop-opacity="0.10"/>
      <stop offset="0.45" stop-color="#ffffff" stop-opacity="0"/>
    </linearGradient>
  </defs>
  <rect width="512" height="512" rx="118" fill="url(#bg)"/>
  <rect width="512" height="512" rx="118" fill="url(#sheen)"/>
  <g>
{bar_markup}
    <rect x="46" y="247" width="420" height="18" rx="9" fill="#cfffe8" fill-opacity="0.92"/>
  </g>
</svg>
'''
    path.write_text(svg, encoding="utf-8")


def contact_sheet(variants: dict[str, dict[int, Image.Image]]) -> Image.Image:
    """Preview sheet: hero icons, size ladder, and light/dark legibility check."""
    pad = 40
    width = 1180
    height = 1090
    sheet = Image.new("RGB", (width, height), (245, 246, 248))
    d = ImageDraw.Draw(sheet)

    try:
        title_font = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 24)
        body_font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 17)
        small_font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 14)
    except OSError:
        title_font = body_font = small_font = ImageFont.load_default()

    tiny = small_font
    d.text((pad, 28), "AGC icon  ·  active (green) / paused (grey)", fill=(28, 33, 40), font=title_font)
    hero = variants["active"][256]
    paused = variants["paused"][256]
    sheet.paste(hero, (pad, 76), hero)
    sheet.paste(paused, (pad + 320, 76), paused)
    d.text((pad, 344), "256 px  active", fill=(90, 97, 106), font=body_font)
    d.text((pad + 320, 344), "256 px  paused", fill=(90, 97, 106), font=body_font)

    # Size ladder at real size.
    y = 430
    d.text((pad, 388), "Actual sizes", fill=(28, 33, 40), font=body_font)
    x = pad
    for s in [16, 20, 24, 32, 40, 48, 64]:
        img = variants["active"][s]
        sheet.paste(img, (x, y + 64 - s), img)
        d.text((x, y + 92), f"{s}", fill=(90, 97, 106), font=tiny)
        x += s + (40 if s < 48 else 60)

    # 4x enlarged for pixel inspection.
    y2 = 616
    d.text((pad, 574), "4x enlarged", fill=(28, 33, 40), font=body_font)
    x = pad
    for s in [16, 20, 24, 32, 40, 48, 64]:
        img = variants["active"][s]
        big = img.resize((s * 4, s * 4), Image.Resampling.NEAREST)
        sheet.paste(big, (x, y2 + 256 - s * 4), big)
        x += s * 4 + 24

    # Light / dark taskbar simulation.
    panel_y = 900
    light = Image.new("RGB", (width - 2 * pad, 70), (243, 243, 243))
    dark = Image.new("RGB", (width - 2 * pad, 70), (32, 32, 32))
    sheet.paste(light, (pad, panel_y))
    sheet.paste(dark, (pad, panel_y + 80))
    d.text((pad + 800, panel_y + 22), "16 / 20 / 24 px on light taskbar", fill=(70, 75, 82), font=tiny)
    d.text((pad + 800, panel_y + 102), "same on dark taskbar", fill=(195, 200, 206), font=tiny)
    for s in [16, 20, 24]:
        img = variants["active"][s]
        px = pad + 30 + [16, 20, 24].index(s) * 60
        sheet.paste(img, (px, panel_y + 35 - s // 2), img)
        sheet.paste(img, (px, panel_y + 80 + 35 - s // 2), img)
    return sheet


def main() -> None:
    variants: dict[str, dict[int, Image.Image]] = {"active": {}, "paused": {}}
    for state, (top, bottom) in {
        "active": (ACTIVE_TOP, ACTIVE_BOTTOM),
        "paused": (PAUSED_TOP, PAUSED_BOTTOM),
    }.items():
        for size in SIZES:
            img = render(size, top, bottom)
            variants[state][size] = img

    # Primary deliverables
    master = render(MASTER_SIZE, ACTIVE_TOP, ACTIVE_BOTTOM)
    master.save(OUT / "agc-icon-512.png")
    variants["active"][256].save(OUT / "agc-icon-256.png")
    variants["paused"][256].save(OUT / "agc-icon-paused-256.png")
    write_svg(OUT / "agc-icon.svg")

    ico_sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    _save_ico({s: variants["active"][s] for s in ico_sizes}, OUT / "agc.ico")
    _save_ico({s: variants["active"][s] for s in [16, 20, 24, 32, 40, 48, 64]},
              OUT / "agc-tray-active.ico")
    _save_ico({s: variants["paused"][s] for s in [16, 20, 24, 32, 40, 48, 64]},
              OUT / "agc-tray-paused.ico")

    (OUT / "png").mkdir(exist_ok=True)
    for state in variants:
        for size, img in variants[state].items():
            img.save(OUT / f"png/{state}-{size}.png")
    sheet = contact_sheet(variants)
    sheet.save(OUT / "preview.png")

    print("generated:", ", ".join(sorted(p.name for p in OUT.glob("*.*"))))


if __name__ == "__main__":
    main()
