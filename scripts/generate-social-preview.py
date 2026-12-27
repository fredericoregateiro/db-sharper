#!/usr/bin/env python3
"""Generate the GitHub social media preview image (1280x640) for DbSharper.

Output:
  - docs/social-preview.png  (1280x640, RGB PNG, < 1 MB)

Respects GitHub's Repo Card Template 40pt@2x (80px) safe-area margin:
  - Safe box: x in [80, 1200], y in [80, 560]
  - Inner content buffer: x in [88, 1192], y in [92, 548]
"""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

REPO_ROOT = Path(__file__).resolve().parent.parent
APP_ICON_PATH = REPO_ROOT / "db-sharper" / "Assets" / "app-icon.png"
SCREENSHOT_PATH = REPO_ROOT / "docs" / "screenshot.png"
OUTPUT_PATH = REPO_ROOT / "docs" / "social-preview.png"

OUT_WIDTH = 1280
OUT_HEIGHT = 640
SAFE_MARGIN = 80
SAFE_BOX = (SAFE_MARGIN, SAFE_MARGIN, OUT_WIDTH - SAFE_MARGIN, OUT_HEIGHT - SAFE_MARGIN)
INNER_BUFFER_BOX = (88, 92, 1192, 548)
MAX_FILE_BYTES = 1_000_000


def load_font(candidates: list[str], size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    font_dirs = [
        Path(r"C:\Windows\Fonts"),
        Path("/usr/share/fonts/truetype/dejavu"),
        Path("/System/Library/Fonts"),
    ]
    for name in candidates:
        for d in font_dirs:
            path = d / name
            if path.is_file():
                return ImageFont.truetype(str(path), size)
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    return ImageFont.load_default()


def interpolate_stops(t: float, stops: list[tuple[float, tuple[int, int, int]]]) -> tuple[int, int, int]:
    t = max(0.0, min(1.0, t))
    for i in range(len(stops) - 1):
        t0, c0 = stops[i]
        t1, c1 = stops[i + 1]
        if t0 <= t <= t1:
            u = (t - t0) / max(t1 - t0, 1e-6)
            return (
                round(c0[0] + (c1[0] - c0[0]) * u),
                round(c0[1] + (c1[1] - c0[1]) * u),
                round(c0[2] + (c1[2] - c0[2]) * u),
            )
    return stops[-1][1]


def build_background_gradient(
    size: tuple[int, int],
    stops: list[tuple[float, tuple[int, int, int]]],
) -> Image.Image:
    """Create a smooth vertical-to-diagonal gradient using a downscaled ramp upscaled smoothly."""
    # Generate at 1/4 resolution for speed and butter-smooth interpolation.
    gw, gh = max(size[0] // 4, 1), max(size[1] // 4, 1)
    small = Image.new("RGB", (gw, gh))
    pixels = small.load()
    denom_x = max(gw - 1, 1)
    denom_y = max(gh - 1, 1)
    for y in range(gh):
        ny = y / denom_y
        for x in range(gw):
            nx = x / denom_x
            # Subtle diagonal blend weighted predominantly vertical.
            t = 0.72 * ny + 0.28 * nx
            pixels[x, y] = interpolate_stops(t, stops)
    return small.resize(size, Image.Resampling.BICUBIC)


def add_subtle_dot_grid(base: Image.Image, spacing: int, radius: int, color: tuple[int, int, int], max_alpha: int) -> None:
    w, h = base.size
    overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    cx, cy = w * 0.45, h * 0.48
    max_dist = math.hypot(w * 0.58, h * 0.58)
    for y in range(spacing // 2, h, spacing):
        for x in range(spacing // 2, w, spacing):
            dist = math.hypot(x - cx, y - cy) / max_dist
            # Gently fade dots toward outer corners so texture stays subtle.
            fade = max(0.0, 1.0 - (dist ** 1.6) * 0.88)
            alpha = int(max_alpha * fade)
            if alpha <= 0:
                continue
            draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=(*color, alpha))
    base.alpha_composite(overlay)


def add_radial_glow(
    base: Image.Image,
    center: tuple[int, int],
    radius: int,
    color: tuple[int, int, int],
    max_alpha: int,
) -> None:
    overlay = Image.new("RGBA", base.size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    cx, cy = center
    steps = 40
    for i in range(steps, 0, -1):
        frac = i / steps
        r = int(radius * frac)
        alpha = int(max_alpha * ((1 - frac) ** 2.15))
        if alpha <= 0:
            continue
        draw.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(*color, alpha))
    overlay = overlay.filter(ImageFilter.GaussianBlur(radius=14))
    base.alpha_composite(overlay)


def draw_top_accent_bar(base: Image.Image, height: int) -> None:
    w = base.size[0]
    bar = Image.new("RGBA", (w, height))
    stops = [
        (0.00, (56, 189, 248)),   # #38BDF8
        (0.50, (14, 165, 233)),   # #0EA5E9
        (1.00, (2, 132, 199)),    # #0284C7
    ]
    row = [(*interpolate_stops(x / max(w - 1, 1), stops), 255) for x in range(w)]
    bar.putdata(row * height)
    base.alpha_composite(bar, (0, 0))


def draw_fading_divider(
    base: Image.Image,
    x: int,
    y: int,
    width: int,
    thickness: int,
    color: tuple[int, int, int],
    alpha_start: int,
    alpha_end: int,
) -> None:
    line = Image.new("RGBA", (width, thickness), (0, 0, 0, 0))
    row = []
    for i in range(width):
        u = i / max(width - 1, 1)
        a = round(alpha_start + (alpha_end - alpha_start) * u)
        row.append((*color, max(0, min(255, a))))
    line.putdata(row * thickness)
    base.alpha_composite(line, (x, y))


def assert_in_box(name: str, box: tuple[float, float, float, float], limit: tuple[int, int, int, int], scale: int) -> None:
    x0, y0, x1, y1 = (v / scale for v in box)
    lx0, ly0, lx1, ly1 = limit
    if x0 < lx0 or y0 < ly0 or x1 > lx1 or y1 > ly1:
        raise AssertionError(
            f"Element '{name}' at ({x0:.1f}, {y0:.1f}, {x1:.1f}, {y1:.1f}) "
            f"exceeds safe buffer box ({lx0}, {ly0}, {lx1}, {ly1})"
        )


def make_rounded_screenshot(screenshot: Image.Image, target_size: tuple[int, int], corner_radius: int) -> Image.Image:
    tw, th = target_size
    src = screenshot.convert("RGB")

    src_ratio = src.width / src.height
    dst_ratio = tw / th
    if abs(src_ratio - dst_ratio) > 0.01:
        if src_ratio > dst_ratio:
            new_w = int(src.height * dst_ratio)
            offset = (src.width - new_w) // 2
            src = src.crop((offset, 0, offset + new_w, src.height))
        else:
            new_h = int(src.width / dst_ratio)
            offset = (src.height - new_h) // 2
            src = src.crop((0, offset, src.width, offset + new_h))

    resized = src.resize((tw, th), Image.Resampling.LANCZOS).convert("RGBA")

    # Anti-aliased rounded rectangle mask.
    mask = Image.new("L", (tw * 2, th * 2), 0)
    mdraw = ImageDraw.Draw(mask)
    mdraw.rounded_rectangle((0, 0, tw * 2 - 1, th * 2 - 1), radius=corner_radius * 2, fill=255)
    mask = mask.resize((tw, th), Image.Resampling.LANCZOS)
    resized.putalpha(mask)
    return resized


def build_social_preview(icon: Image.Image, screenshot: Image.Image) -> Image.Image:
    scale = 2
    w, h = OUT_WIDTH * scale, OUT_HEIGHT * scale

    # 1. Full-bleed background
    base = build_background_gradient(
        (w, h),
        [
            (0.00, (7, 13, 25)),    # #070D19
            (0.35, (11, 21, 38)),   # #0B1526
            (0.72, (15, 36, 64)),   # #0F2440
            (1.00, (8, 16, 30)),    # #08101E
        ],
    ).convert("RGBA")

    # Subtle architectural dot grid
    add_subtle_dot_grid(base, spacing=32 * scale, radius=max(1, round(1.1 * scale)), color=(148, 163, 184), max_alpha=18)

    # Ambient radial glows
    add_radial_glow(base, (220 * scale, 225 * scale), 290 * scale, (56, 189, 248), 52)
    add_radial_glow(base, (900 * scale, 325 * scale), 390 * scale, (14, 165, 233), 46)

    # Full-bleed top accent bar & bottom hairline
    draw_top_accent_bar(base, 4 * scale)
    bottom_draw = ImageDraw.Draw(base)
    bottom_draw.rectangle((0, h - 2 * scale, w, h), fill=(2, 132, 199, 140))

    # Load fonts
    title_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 54 * scale)
    tagline_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 24 * scale)
    tech_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 16 * scale)
    eyebrow_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 11 * scale)
    pill_font = load_font(["seguisb.ttf", "segoeui.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 16 * scale)
    footer_font = load_font(["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 14 * scale)

    # 2. Measure Left Column (x = 88 .. 536 => width = 448px)
    left_x = 88 * scale
    left_max_w = 448 * scale

    measure = ImageDraw.Draw(base)

    # Row 1: Icon + DbSharper
    icon_size = 76 * scale
    icon_gap = 18 * scale
    title_text = "DbSharper"
    title_bb = measure.textbbox((0, 0), title_text, font=title_font)
    title_w = title_bb[2] - title_bb[0]
    title_h = title_bb[3] - title_bb[1]
    row1_h = max(icon_size, title_h)
    row1_w = icon_size + icon_gap + title_w

    # Row 2: Tagline (two clean lines)
    tagline_lines = [
        "Fast, lightweight cross-platform",
        "SQL desktop client",
    ]
    # Check fit within left_max_w, adjust font size gently if needed.
    max_tag_w = max(measure.textbbox((0, 0), line, font=tagline_font)[2] - measure.textbbox((0, 0), line, font=tagline_font)[0] for line in tagline_lines)
    if max_tag_w > 440 * scale:
        tagline_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 22 * scale)
    tag_line_step = 32 * scale
    tag_bbs = [measure.textbbox((0, 0), line, font=tagline_font) for line in tagline_lines]
    row2_h = tag_line_step + (tag_bbs[1][3] - tag_bbs[1][1])

    # Row 3: Tech stack accent
    tech_text = "NativeAOT  \u2022  .NET 11  \u2022  Avalonia UI"
    tech_bb = measure.textbbox((0, 0), tech_text, font=tech_font)
    tech_w = tech_bb[2] - tech_bb[0]
    tech_h = tech_bb[3] - tech_bb[1]

    # Row 4: Divider
    divider_w = 410 * scale
    divider_h = max(1, round(1 * scale))

    # Row 5: Eyebrow + 2x2 engine pills
    eyebrow_text = "SUPPORTED DATABASES"
    eyebrow_bb = measure.textbbox((0, 0), eyebrow_text, font=eyebrow_font)
    eyebrow_w = eyebrow_bb[2] - eyebrow_bb[0]
    eyebrow_h = eyebrow_bb[3] - eyebrow_bb[1]

    pill_w = 198 * scale
    pill_h = 38 * scale
    pill_gap_x = 14 * scale
    pill_gap_y = 12 * scale
    eyebrow_to_pills = 10 * scale
    pills_h = pill_h * 2 + pill_gap_y
    row5_h = eyebrow_h + eyebrow_to_pills + pills_h

    # Row 6: Footer
    footer_text = "Windows  \u2022  macOS  \u2022  Linux  \u2022  Apache-2.0"
    footer_bb = measure.textbbox((0, 0), footer_text, font=footer_font)
    footer_w = footer_bb[2] - footer_bb[0]
    footer_h = footer_bb[3] - footer_bb[1]

    gap_1_2 = 22 * scale
    gap_2_3 = 14 * scale
    gap_3_4 = 22 * scale
    gap_4_5 = 18 * scale
    gap_5_6 = 22 * scale

    total_left_h = (
        row1_h
        + gap_1_2 + row2_h
        + gap_2_3 + tech_h
        + gap_3_4 + divider_h
        + gap_4_5 + row5_h
        + gap_5_6 + footer_h
    )
    start_y = (h - total_left_h) // 2

    # 3. Draw Left Column
    cursor_y = start_y

    # Icon with subtle drop shadow
    icon_resized = icon.convert("RGBA").resize((icon_size, icon_size), Image.Resampling.LANCZOS)
    icon_shadow = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    shadow_alpha = icon_resized.split()[3]
    dark_sil = Image.new("RGBA", (icon_size, icon_size), (2, 6, 23, 155))
    icon_shadow.paste(dark_sil, (left_x, cursor_y + 4 * scale), mask=shadow_alpha)
    icon_shadow = icon_shadow.filter(ImageFilter.GaussianBlur(radius=6 * scale))
    base.alpha_composite(icon_shadow)
    base.alpha_composite(icon_resized, (left_x, cursor_y + (row1_h - icon_size) // 2))

    draw = ImageDraw.Draw(base)
    # Optical vertical alignment for title next to icon
    title_x = left_x + icon_size + icon_gap - title_bb[0]
    title_y = cursor_y + (row1_h - title_h) // 2 - title_bb[1] - 2 * scale
    draw.text((title_x, title_y), title_text, font=title_font, fill=(248, 250, 252, 255))
    assert_in_box("brand-row", (left_x, cursor_y, left_x + row1_w, cursor_y + row1_h), INNER_BUFFER_BOX, scale)
    cursor_y += row1_h + gap_1_2

    # Tagline
    for idx, (line, bb) in enumerate(zip(tagline_lines, tag_bbs)):
        ly = cursor_y + idx * tag_line_step - bb[1]
        draw.text((left_x - bb[0], ly), line, font=tagline_font, fill=(226, 232, 240, 255))
        lw = bb[2] - bb[0]
        assert_in_box(f"tagline-{idx}", (left_x, cursor_y + idx * tag_line_step, left_x + lw, cursor_y + idx * tag_line_step + (bb[3] - bb[1])), INNER_BUFFER_BOX, scale)
    cursor_y += row2_h + gap_2_3

    # Tech stack accent
    draw.text((left_x - tech_bb[0], cursor_y - tech_bb[1]), tech_text, font=tech_font, fill=(125, 211, 252, 255))
    assert_in_box("tech-stack", (left_x, cursor_y, left_x + tech_w, cursor_y + tech_h), INNER_BUFFER_BOX, scale)
    cursor_y += tech_h + gap_3_4

    # Fading divider
    draw_fading_divider(base, left_x, cursor_y, divider_w, divider_h, (56, 189, 248), 120, 10)
    assert_in_box("divider", (left_x, cursor_y, left_x + divider_w, cursor_y + divider_h), INNER_BUFFER_BOX, scale)
    cursor_y += divider_h + gap_4_5

    # Eyebrow label
    draw = ImageDraw.Draw(base)
    draw.text((left_x - eyebrow_bb[0], cursor_y - eyebrow_bb[1]), eyebrow_text, font=eyebrow_font, fill=(148, 163, 184, 240))
    assert_in_box("eyebrow", (left_x, cursor_y, left_x + eyebrow_w, cursor_y + eyebrow_h), INNER_BUFFER_BOX, scale)
    cursor_y += eyebrow_h + eyebrow_to_pills

    # 2x2 Supported database pills
    engines = [
        ("SQLite", (56, 189, 248)),
        ("PostgreSQL", (96, 165, 250)),
        ("MySQL", (52, 211, 153)),
        ("MariaDB", (251, 191, 36)),
    ]
    pill_radius = 19 * scale
    dot_r = round(4.5 * scale)
    for idx, (label, dot_color) in enumerate(engines):
        col = idx % 2
        row = idx // 2
        px = left_x + col * (pill_w + pill_gap_x)
        py = cursor_y + row * (pill_h + pill_gap_y)

        draw.rounded_rectangle(
            (px, py, px + pill_w, py + pill_h),
            radius=pill_radius,
            fill=(15, 23, 42, 220),
            outline=(71, 85, 105, 190),
            width=max(1, round(1.25 * scale)),
        )

        # Center [dot + gap + label] as a balanced unit inside the pill
        lbb = draw.textbbox((0, 0), label, font=pill_font)
        lw = lbb[2] - lbb[0]
        lh = lbb[3] - lbb[1]
        dot_text_gap = 10 * scale
        group_w = dot_r * 2 + dot_text_gap + lw
        group_x = px + (pill_w - group_w) // 2

        dot_cx = group_x + dot_r
        dot_cy = py + pill_h // 2
        draw.ellipse((dot_cx - dot_r, dot_cy - dot_r, dot_cx + dot_r, dot_cy + dot_r), fill=(*dot_color, 255))

        tx = group_x + dot_r * 2 + dot_text_gap - lbb[0]
        ty = py + (pill_h - lh) // 2 - lbb[1]
        draw.text((tx, ty), label, font=pill_font, fill=(241, 245, 249, 255))
        assert_in_box(f"pill-{label}", (px, py, px + pill_w, py + pill_h), INNER_BUFFER_BOX, scale)

    cursor_y += pills_h + gap_5_6

    # Footer
    draw.text((left_x - footer_bb[0], cursor_y - footer_bb[1]), footer_text, font=footer_font, fill=(148, 163, 184, 240))
    assert_in_box("footer", (left_x, cursor_y, left_x + footer_w, cursor_y + footer_h), INNER_BUFFER_BOX, scale)

    # 4. Right Column: Elevated App Screenshot Window (x = 572 .. 1192, 620x392, y = 124 .. 516)
    card_w = 620 * scale
    card_h = 392 * scale
    card_x = 572 * scale
    card_y = (h - card_h) // 2
    card_radius = 12 * scale
    assert_in_box("screenshot-card", (card_x, card_y, card_x + card_w, card_y + card_h), INNER_BUFFER_BOX, scale)

    # Multi-layer soft drop shadow
    shadow_far = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    sf_draw = ImageDraw.Draw(shadow_far)
    sf_draw.rounded_rectangle(
        (card_x - 2 * scale, card_y + 10 * scale, card_x + card_w + 2 * scale, card_y + card_h + 18 * scale),
        radius=card_radius + 2 * scale,
        fill=(2, 6, 23, 165),
    )
    shadow_far = shadow_far.filter(ImageFilter.GaussianBlur(radius=16 * scale))
    base.alpha_composite(shadow_far)

    shadow_near = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    sn_draw = ImageDraw.Draw(shadow_near)
    sn_draw.rounded_rectangle(
        (card_x, card_y + 4 * scale, card_x + card_w, card_y + card_h + 6 * scale),
        radius=card_radius,
        fill=(2, 6, 23, 120),
    )
    shadow_near = shadow_near.filter(ImageFilter.GaussianBlur(radius=6 * scale))
    base.alpha_composite(shadow_near)

    # Rounded screenshot content
    shot_rounded = make_rounded_screenshot(screenshot, (card_w, card_h), card_radius)
    base.alpha_composite(shot_rounded, (card_x, card_y))

    # Crisp border ring & subtle inner top edge highlight
    border_overlay = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    bo_draw = ImageDraw.Draw(border_overlay)
    bo_draw.rounded_rectangle(
        (card_x, card_y, card_x + card_w - 1, card_y + card_h - 1),
        radius=card_radius,
        outline=(56, 189, 248, 125),
        width=max(1, round(1.5 * scale)),
    )
    # Inner top highlight clipped neatly inside corners
    bo_draw.line(
        (card_x + card_radius, card_y + round(1.5 * scale), card_x + card_w - card_radius, card_y + round(1.5 * scale)),
        fill=(255, 255, 255, 24),
        width=max(1, scale),
    )
    base.alpha_composite(border_overlay)

    # 5. Downsample to 1280x640 RGB
    final = base.resize((OUT_WIDTH, OUT_HEIGHT), Image.Resampling.LANCZOS).convert("RGB")
    return final


def main() -> None:
    if not APP_ICON_PATH.is_file():
        raise FileNotFoundError(f"Missing app icon: {APP_ICON_PATH}")
    if not SCREENSHOT_PATH.is_file():
        raise FileNotFoundError(f"Missing screenshot: {SCREENSHOT_PATH}")

    icon = Image.open(APP_ICON_PATH).convert("RGBA")
    screenshot = Image.open(SCREENSHOT_PATH).convert("RGBA")

    img = build_social_preview(icon, screenshot)
    OUTPUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    img.save(OUTPUT_PATH, format="PNG", optimize=True)

    size_bytes = OUTPUT_PATH.stat().st_size
    if img.size != (OUT_WIDTH, OUT_HEIGHT):
        raise AssertionError(f"Expected {(OUT_WIDTH, OUT_HEIGHT)}, got {img.size}")
    if img.mode != "RGB":
        raise AssertionError(f"Expected mode RGB, got {img.mode}")
    if size_bytes >= MAX_FILE_BYTES:
        raise AssertionError(f"Output exceeds 1 MB limit: {size_bytes} bytes")

    print(
        f"Generated {OUTPUT_PATH.relative_to(REPO_ROOT)} "
        f"({img.size[0]}x{img.size[1]}, {img.mode}, {size_bytes / 1024:.1f} KB)"
    )


if __name__ == "__main__":
    main()
