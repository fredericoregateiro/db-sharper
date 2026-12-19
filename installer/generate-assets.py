#!/usr/bin/env python3
"""Generate branded installer imagery for DbSharper (Windows NSIS & macOS DMG).

Outputs (committed to the repo so installer builds never require Python):
  - installer/windows/assets/wizard-sidebar.bmp  (164x314, 24-bit RGB BMPv3)
  - installer/windows/assets/wizard-header.bmp   (150x57,  24-bit RGB BMPv3)
  - installer/macos/dmg-background.tiff          (660x422, RGB TIFF LZW)
"""

from __future__ import annotations

import struct
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

REPO_ROOT = Path(__file__).resolve().parent.parent
APP_ICON_PATH = REPO_ROOT / "db-sharper" / "Assets" / "app-icon.png"
SCREENSHOT_PATH = REPO_ROOT / "docs" / "screenshot.png"

WIN_ASSETS_DIR = REPO_ROOT / "installer" / "windows" / "assets"
MAC_ASSETS_DIR = REPO_ROOT / "installer" / "macos"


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


def vertical_gradient(size: tuple[int, int], stops: list[tuple[float, tuple[int, int, int]]]) -> Image.Image:
    width, height = size
    img = Image.new("RGB", (width, height))
    pixels = img.load()
    for y in range(height):
        t = y / max(height - 1, 1)
        color = stops[-1][1]
        for i in range(len(stops) - 1):
            t0, c0 = stops[i]
            t1, c1 = stops[i + 1]
            if t0 <= t <= t1:
                u = (t - t0) / max(t1 - t0, 1e-6)
                color = (
                    round(c0[0] + (c1[0] - c0[0]) * u),
                    round(c0[1] + (c1[1] - c0[1]) * u),
                    round(c0[2] + (c1[2] - c0[2]) * u),
                )
                break
        for x in range(width):
            pixels[x, y] = color
    return img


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
    steps = 36
    for i in range(steps, 0, -1):
        frac = i / steps
        r = int(radius * frac)
        alpha = int(max_alpha * ((1 - frac) ** 2.1))
        if alpha <= 0:
            continue
        draw.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(*color, alpha))
    overlay = overlay.filter(ImageFilter.GaussianBlur(radius=6))
    base.alpha_composite(overlay)


def draw_centered_text(
    draw: ImageDraw.ImageDraw,
    center_x: int,
    y: int,
    text: str,
    font: ImageFont.FreeTypeFont | ImageFont.ImageFont,
    fill: tuple[int, int, int] | tuple[int, int, int, int],
) -> int:
    bbox = draw.textbbox((0, 0), text, font=font)
    w = bbox[2] - bbox[0]
    h = bbox[3] - bbox[1]
    draw.text((center_x - w // 2 - bbox[0], y - bbox[1]), text, font=font, fill=fill)
    return y + h


def make_rounded_screenshot_crop(
    screenshot: Image.Image,
    target_size: tuple[int, int],
    crop_box_ratio: tuple[float, float, float, float],
    corner_radius: int,
) -> Image.Image:
    sw, sh = screenshot.size
    box = (
        int(sw * crop_box_ratio[0]),
        int(sh * crop_box_ratio[1]),
        int(sw * crop_box_ratio[2]),
        int(sh * crop_box_ratio[3]),
    )
    cropped = screenshot.crop(box).convert("RGB")
    tw, th = target_size

    # Center-crop to exact target aspect ratio before resizing.
    src_ratio = cropped.width / cropped.height
    dst_ratio = tw / th
    if src_ratio > dst_ratio:
        new_w = int(cropped.height * dst_ratio)
        offset = (cropped.width - new_w) // 2
        cropped = cropped.crop((offset, 0, offset + new_w, cropped.height))
    else:
        new_h = int(cropped.width / dst_ratio)
        offset = (cropped.height - new_h) // 2
        cropped = cropped.crop((0, offset, cropped.width, offset + new_h))

    resized = cropped.resize((tw, th), Image.Resampling.LANCZOS).convert("RGBA")

    mask = Image.new("L", (tw * 2, th * 2), 0)
    mdraw = ImageDraw.Draw(mask)
    mdraw.rounded_rectangle((0, 0, tw * 2 - 1, th * 2 - 1), radius=corner_radius * 2, fill=255)
    mask = mask.resize((tw, th), Image.Resampling.LANCZOS)
    resized.putalpha(mask)
    return resized


def save_bmp_v3_24bit(image: Image.Image, output_path: Path) -> None:
    """Write a strict 24-bit uncompressed RGB BMPv3 (BITMAPINFOHEADER, 40 bytes).

    NSIS makensis can reject BMPv4/v5 or 32-bit RGBA bitmaps, so we write BMPv3 directly.
    """
    rgb = image.convert("RGB")
    width, height = rgb.size
    row_stride = width * 3
    padded_stride = (row_stride + 3) & ~3
    padding = b"\x00" * (padded_stride - row_stride)
    raw_rgb = rgb.tobytes()

    rows = []
    # BMP stores rows bottom-up, pixel channels in BGR order.
    for y in range(height - 1, -1, -1):
        row = raw_rgb[y * row_stride : (y + 1) * row_stride]
        bgr = bytearray(row_stride)
        bgr[0::3] = row[2::3]
        bgr[1::3] = row[1::3]
        bgr[2::3] = row[0::3]
        rows.append(bytes(bgr) + padding)

    pixel_data = b"".join(rows)
    pixel_offset = 14 + 40
    file_size = pixel_offset + len(pixel_data)

    bmp_file_header = struct.pack("<2sIHHI", b"BM", file_size, 0, 0, pixel_offset)
    dib_info_header = struct.pack(
        "<IIIHHIIIIII",
        40,              # biSize (BITMAPINFOHEADER)
        width,           # biWidth
        height,          # biHeight (positive = bottom-up)
        1,               # biPlanes
        24,              # biBitCount
        0,               # biCompression (BI_RGB = uncompressed)
        len(pixel_data), # biSizeImage
        2835,            # biXPelsPerMeter (~72 DPI)
        2835,            # biYPelsPerMeter (~72 DPI)
        0,               # biClrUsed
        0,               # biClrImportant
    )

    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_bytes(bmp_file_header + dib_info_header + pixel_data)


def build_wizard_sidebar(icon: Image.Image, screenshot: Image.Image) -> Image.Image:
    scale = 2
    w, h = 164 * scale, 314 * scale

    base = vertical_gradient(
        (w, h),
        [
            (0.00, (11, 18, 32)),   # #0B1220
            (0.42, (15, 39, 68)),   # #0F2744
            (0.78, (11, 24, 44)),   # #0B182C
            (1.00, (9, 17, 30)),    # #09111E
        ],
    ).convert("RGBA")

    # Subtle radial glow behind icon and subtle lower glow.
    add_radial_glow(base, (w // 2, 54 * scale), 68 * scale, (56, 189, 248), 72)
    add_radial_glow(base, (w // 2, 168 * scale), 84 * scale, (14, 165, 233), 26)

    draw = ImageDraw.Draw(base)

    # Top accent bar.
    draw.rectangle((0, 0, w, 3 * scale), fill=(56, 189, 248, 255))

    # Subtle vertical hairline separating sidebar from wizard white panel.
    draw.rectangle((w - scale, 0, w, h), fill=(30, 58, 95, 255))

    # DB# icon centered near the top.
    icon_size = 56 * scale
    icon_resized = icon.resize((icon_size, icon_size), Image.Resampling.LANCZOS)
    icon_x = (w - icon_size) // 2
    icon_y = 22 * scale
    base.alpha_composite(icon_resized, (icon_x, icon_y))

    # Title and subtitle.
    title_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 19 * scale)
    sub_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 9 * scale)
    section_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 7 * scale)
    badge_font = load_font(["seguisb.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 8 * scale)
    footer_font = load_font(["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 8 * scale)

    y = draw_centered_text(draw, w // 2, 84 * scale, "DbSharper", title_font, (248, 250, 252, 255))
    draw_centered_text(draw, w // 2, y + 4 * scale, "NativeAOT SQL Client", sub_font, (125, 211, 252, 235))

    # Curated app screenshot preview (SQL editor + colorful syntax + results header).
    frame_w = 140 * scale
    frame_h = 84 * scale
    frame_x = (w - frame_w) // 2
    frame_y = 128 * scale

    # Drop shadow behind preview card.
    shadow = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    sdraw = ImageDraw.Draw(shadow)
    sdraw.rounded_rectangle(
        (frame_x - 2 * scale, frame_y + 2 * scale, frame_x + frame_w + 2 * scale, frame_y + frame_h + 6 * scale),
        radius=7 * scale,
        fill=(2, 6, 23, 150),
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=4 * scale))
    base.alpha_composite(shadow)

    # Slight dark tint border around screenshot preview.
    crop_img = make_rounded_screenshot_crop(
        screenshot,
        (frame_w - 2 * scale, frame_h - 2 * scale),
        crop_box_ratio=(0.20, 0.05, 0.90, 0.72),
        corner_radius=5 * scale,
    )
    base.alpha_composite(crop_img, (frame_x + scale, frame_y + scale))
    draw = ImageDraw.Draw(base)
    draw.rounded_rectangle(
        (frame_x, frame_y, frame_x + frame_w - 1, frame_y + frame_h - 1),
        radius=6 * scale,
        outline=(56, 189, 248, 130),
        width=scale,
    )

    # Thin divider below preview.
    div_y = 226 * scale
    draw.line((22 * scale, div_y, w - 22 * scale, div_y), fill=(56, 189, 248, 60), width=scale)

    # Supported engines 2x2 pill badges.
    draw_centered_text(draw, w // 2, 235 * scale, "SUPPORTED ENGINES", section_font, (148, 163, 184, 220))

    badges = [
        ("SQLite", (56, 189, 248)),
        ("PostgreSQL", (96, 165, 250)),
        ("MySQL", (52, 211, 153)),
        ("MariaDB", (251, 191, 36)),
    ]
    pill_w = 72 * scale
    pill_h = 18 * scale
    gap_x = 6 * scale
    gap_y = 5 * scale
    start_x = (w - (pill_w * 2 + gap_x)) // 2
    start_y = 249 * scale

    for idx, (label, dot_color) in enumerate(badges):
        col = idx % 2
        row = idx // 2
        px = start_x + col * (pill_w + gap_x)
        py = start_y + row * (pill_h + gap_y)

        draw.rounded_rectangle(
            (px, py, px + pill_w, py + pill_h),
            radius=9 * scale,
            fill=(15, 23, 42, 215),
            outline=(71, 85, 105, 180),
            width=scale,
        )
        dot_r = 2 * scale
        dot_cx = px + 7 * scale
        dot_cy = py + pill_h // 2
        draw.ellipse((dot_cx - dot_r, dot_cy - dot_r, dot_cx + dot_r, dot_cy + dot_r), fill=(*dot_color, 255))

        bbox = draw.textbbox((0, 0), label, font=badge_font)
        tw = bbox[2] - bbox[0]
        th = bbox[3] - bbox[1]
        text_area_x = px + 11 * scale
        text_area_w = pill_w - 15 * scale
        tx = text_area_x + (text_area_w - tw) // 2 - bbox[0]
        ty = py + (pill_h - th) // 2 - bbox[1]
        draw.text((tx, ty), label, font=badge_font, fill=(226, 232, 240, 255))

    # Subtle bottom footer.
    draw_centered_text(draw, w // 2, 297 * scale, "Fast  •  Safe  •  Native", footer_font, (100, 116, 139, 235))

    # Bottom accent hairline.
    draw.rectangle((0, h - 2 * scale, w, h), fill=(2, 132, 199, 200))

    return base.resize((164, 314), Image.Resampling.LANCZOS).convert("RGB")


def build_wizard_header(icon: Image.Image) -> Image.Image:
    scale = 2
    w, h = 150 * scale, 57 * scale

    base = Image.new("RGBA", (w, h), (255, 255, 255, 255))
    draw = ImageDraw.Draw(base)

    # Crisp subtle bottom divider accent matching NSIS white header bar.
    draw.rectangle((0, h - 2 * scale, w, h), fill=(56, 189, 248, 255))

    icon_size = 34 * scale
    icon_resized = icon.resize((icon_size, icon_size), Image.Resampling.LANCZOS)
    icon_x = w - icon_size - 10 * scale
    icon_y = (h - 2 * scale - icon_size) // 2
    base.alpha_composite(icon_resized, (icon_x, icon_y))

    title_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 14 * scale)
    sub_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 8 * scale)

    text_right = icon_x - 8 * scale
    title = "DbSharper"
    tb = draw.textbbox((0, 0), title, font=title_font)
    tw, th = tb[2] - tb[0], tb[3] - tb[1]
    draw.text((text_right - tw - tb[0], 14 * scale - tb[1]), title, font=title_font, fill=(15, 23, 42, 255))

    subtitle = "SQL Desktop Client"
    sb = draw.textbbox((0, 0), subtitle, font=sub_font)
    sw = sb[2] - sb[0]
    draw.text((text_right - sw - sb[0], 14 * scale + th + 3 * scale - sb[1]), subtitle, font=sub_font, fill=(2, 132, 199, 255))

    return base.resize((150, 57), Image.Resampling.LANCZOS).convert("RGB")


def build_dmg_background(icon: Image.Image) -> Image.Image:
    scale = 2
    w, h = 660 * scale, 422 * scale

    base = vertical_gradient(
        (w, h),
        [
            (0.00, (11, 18, 32)),   # #0B1220
            (0.50, (15, 34, 58)),   # #0F223A
            (1.00, (9, 17, 30)),    # #09111E
        ],
    ).convert("RGBA")

    # Ambient glows aligned with Parcel default DMG icon centers (173,231) and (485,231).
    app_cx, app_cy = 173 * scale, 231 * scale
    apps_cx, apps_cy = 485 * scale, 231 * scale
    add_radial_glow(base, (app_cx, app_cy), 115 * scale, (56, 189, 248), 46)
    add_radial_glow(base, (apps_cx, apps_cy), 115 * scale, (14, 165, 233), 28)

    draw = ImageDraw.Draw(base)

    # Top accent bar.
    draw.rectangle((0, 0, w, 4 * scale), fill=(56, 189, 248, 255))

    # Header branding block.
    icon_size = 44 * scale
    header_icon = icon.resize((icon_size, icon_size), Image.Resampling.LANCZOS)
    title_font = load_font(["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"], 28 * scale)
    tag_font = load_font(["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 13 * scale)
    hint_font = load_font(["seguisb.ttf", "segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"], 13 * scale)

    title_text = "DbSharper"
    tb = draw.textbbox((0, 0), title_text, font=title_font)
    title_w = tb[2] - tb[0]
    title_h = tb[3] - tb[1]
    gap = 14 * scale
    total_w = icon_size + gap + title_w
    hx = (w - total_w) // 2
    hy = 40 * scale

    base.alpha_composite(header_icon, (hx, hy))
    draw = ImageDraw.Draw(base)
    draw.text(
        (hx + icon_size + gap - tb[0], hy + (icon_size - title_h) // 2 - tb[1]),
        title_text,
        font=title_font,
        fill=(248, 250, 252, 255),
    )

    tagline = "Fast, lightweight NativeAOT SQL client for SQLite, PostgreSQL, MySQL & MariaDB"
    draw_centered_text(draw, w // 2, 98 * scale, tagline, tag_font, (148, 163, 184, 245))

    # Subtle rounded drop-zone cards behind the 128px icons (leaving generous room for labels below).
    card_half_w = 88 * scale
    card_top_off = 80 * scale
    card_bottom_off = 104 * scale
    for cx, cy, outline_alpha in [
        (app_cx, app_cy, 85),
        (apps_cx, apps_cy, 60),
    ]:
        draw.rounded_rectangle(
            (cx - card_half_w, cy - card_top_off, cx + card_half_w, cy + card_bottom_off),
            radius=20 * scale,
            fill=(15, 23, 42, 95),
            outline=(56, 189, 248, outline_alpha),
            width=2 * scale,
        )

    # Crisp directional chevron arrow centered between the two icons.
    mid_y = 231 * scale
    arrow_left = 290 * scale
    arrow_right = 368 * scale
    arrow_color = (56, 189, 248, 235)
    draw.line((arrow_left, mid_y, arrow_right - 12 * scale, mid_y), fill=arrow_color, width=5 * scale)
    draw.polygon(
        [
            (arrow_right, mid_y),
            (arrow_right - 22 * scale, mid_y - 14 * scale),
            (arrow_right - 22 * scale, mid_y + 14 * scale),
        ],
        fill=arrow_color,
    )

    # Bottom instruction caption.
    draw_centered_text(
        draw,
        w // 2,
        372 * scale,
        "Drag DbSharper to Applications to install",
        hint_font,
        (203, 213, 225, 240),
    )

    # Subtle bottom hairline.
    draw.rectangle((0, h - 3 * scale, w, h), fill=(2, 132, 199, 180))

    return base.resize((660, 422), Image.Resampling.LANCZOS).convert("RGB")


def main() -> None:
    if not APP_ICON_PATH.is_file():
        raise FileNotFoundError(f"Missing app icon: {APP_ICON_PATH}")
    if not SCREENSHOT_PATH.is_file():
        raise FileNotFoundError(f"Missing screenshot: {SCREENSHOT_PATH}")

    icon = Image.open(APP_ICON_PATH).convert("RGBA")
    screenshot = Image.open(SCREENSHOT_PATH).convert("RGBA")

    sidebar_path = WIN_ASSETS_DIR / "wizard-sidebar.bmp"
    header_path = WIN_ASSETS_DIR / "wizard-header.bmp"
    dmg_path = MAC_ASSETS_DIR / "dmg-background.tiff"

    sidebar = build_wizard_sidebar(icon, screenshot)
    save_bmp_v3_24bit(sidebar, sidebar_path)

    header = build_wizard_header(icon)
    save_bmp_v3_24bit(header, header_path)

    dmg = build_dmg_background(icon)
    dmg_path.parent.mkdir(parents=True, exist_ok=True)
    dmg.save(dmg_path, format="TIFF", compression="tiff_lzw")

    print(f"Generated {sidebar_path.relative_to(REPO_ROOT)} ({sidebar.size[0]}x{sidebar.size[1]}, 24-bit BMPv3)")
    print(f"Generated {header_path.relative_to(REPO_ROOT)} ({header.size[0]}x{header.size[1]}, 24-bit BMPv3)")
    print(f"Generated {dmg_path.relative_to(REPO_ROOT)} ({dmg.size[0]}x{dmg.size[1]}, RGB TIFF LZW)")


if __name__ == "__main__":
    main()
