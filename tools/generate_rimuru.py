"""Generates the built-in 'rimuru-slime' character pack (4x-supersampled 256x256 cells)
combining the user's 24-frame walk sprite sheet with matching cel-shaded animations
for all DeskMate states and specials.
"""

from __future__ import annotations

import json
import math
from pathlib import Path
import numpy as np
from PIL import Image, ImageChops, ImageDraw
from scipy import ndimage

ROOT = Path(__file__).resolve().parent.parent
CHARS_DIR = ROOT / "assets" / "characters"
WALK_SOURCE = ROOT / "tools" / "assets" / "rimuru_walk_24f.png"

CELL = 256
SS = 4
HI = CELL * SS
GROUND_Y = 234 * SS
CENTER_X = 128 * SS

COLS = 24  # Driven by the 24-frame walk cycle (24 * 256 = 6144 <= 8192)

# Exact Rimuru Slime palette sampled from tools/assets/rimuru_walk_24f.png
OUTLINE_COL = (4, 30, 42, 255)
LIGHT_BLUE = (103, 215, 251, 255)
MID_BLUE = (44, 172, 229, 255)
HIGHLIGHT_COL = (254, 255, 255, 255)
BLUSH_COL = (204, 186, 240, 255)
BLUSH_HATCH = (108, 102, 162, 220)

# Accent colors for props and VFX (cel-shaded anime palette)
GOLD_BRIGHT = (255, 216, 78, 255)
GOLD_SHADE = (232, 164, 36, 255)
RUBY_GEM = (232, 60, 94, 255)
WATER_BRIGHT = (168, 242, 255, 230)
MASK_WHITE = (248, 250, 254, 255)
MASK_SHADE = (218, 226, 238, 255)
MASK_CRIMSON = (224, 54, 72, 255)
POTION_LIQUID = (68, 228, 176, 245)
POTION_GLOW = (158, 252, 224, 190)


def quad_bezier(p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], steps: int = 20):
    pts = []
    for i in range(steps + 1):
        t = i / steps
        u = 1.0 - t
        pts.append((
            u * u * p0[0] + 2 * u * t * p1[0] + t * t * p2[0],
            u * u * p0[1] + 2 * u * t * p1[1] + t * t * p2[1],
        ))
    return pts


def draw_capsule(draw: ImageDraw.ImageDraw, pts: list[tuple[float, float]], width: float, color):
    r = width * 0.5
    if len(pts) >= 2:
        draw.line(pts, fill=color, width=int(round(width)), joint="curve")
    for px, py in pts:
        draw.ellipse((px - r, py - r, px + r, py + r), fill=color)


def draw_outlined_capsule(
    draw: ImageDraw.ImageDraw,
    pts: list[tuple[float, float]],
    width: float,
    fill,
    outline,
    outline_px: float,
):
    draw_capsule(draw, pts, width + outline_px * 2.0, outline)
    draw_capsule(draw, pts, width, fill)


def draw_rot_ellipse(img: Image.Image, cx: float, cy: float, rx: float, ry: float, angle_deg: float, fill, outline=None, outline_w: int = 0):
    pad = int(max(rx, ry) * 2 + outline_w + 24)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    if outline is not None and outline_w > 0:
        d.ellipse((pad - rx - outline_w, pad - ry - outline_w, pad + rx + outline_w, pad + ry + outline_w), fill=outline)
    d.ellipse((pad - rx, pad - ry, pad + rx, pad + ry), fill=fill)
    rot = tmp.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=False)
    img.alpha_composite(rot, (int(round(cx - pad)), int(round(cy - pad))))


def draw_blush_oval(img: Image.Image, cx: float, cy: float, rx: float, ry: float, angle_deg: float):
    pad = int(max(rx, ry) * 2 + 24)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    d.ellipse((pad - rx, pad - ry, pad + rx, pad + ry), fill=BLUSH_COL)
    for offset in [-0.54, -0.18, 0.18, 0.54]:
        hx = pad + offset * rx * 1.05
        d.line(
            [(hx - rx * 0.11, pad + ry * 0.46), (hx + rx * 0.11, pad - ry * 0.46)],
            fill=BLUSH_HATCH,
            width=max(4, int(round(ry * 0.22))),
        )
    rot = tmp.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=False)
    img.alpha_composite(rot, (int(round(cx - pad)), int(round(cy - pad))))


def draw_heart(draw: ImageDraw.ImageDraw, cx: float, cy: float, size: float, color):
    r = size * 0.28
    draw.ellipse((cx - size * 0.45, cy - size * 0.35, cx - size * 0.45 + 2 * r, cy - size * 0.35 + 2 * r), fill=color)
    draw.ellipse((cx + size * 0.45 - 2 * r, cy - size * 0.35, cx + size * 0.45, cy - size * 0.35 + 2 * r), fill=color)
    draw.polygon(
        [(cx - size * 0.45, cy - size * 0.03), (cx + size * 0.45, cy - size * 0.03), (cx, cy + size * 0.52)],
        fill=color,
    )


def draw_sparkle(draw: ImageDraw.ImageDraw, cx: float, cy: float, r: float, color):
    pts = [
        (cx, cy - r),
        (cx + r * 0.26, cy - r * 0.26),
        (cx + r, cy),
        (cx + r * 0.26, cy + r * 0.26),
        (cx, cy + r),
        (cx - r * 0.26, cy + r * 0.26),
        (cx - r, cy),
        (cx - r * 0.26, cy - r * 0.26),
    ]
    draw.polygon(pts, fill=color)


def draw_zzz(draw: ImageDraw.ImageDraw, x: float, y: float, s: float, color, w: int):
    draw.line([(x, y), (x + s, y), (x, y + s), (x + s, y + s)], fill=color, width=w, joint="curve")


def draw_bang(draw: ImageDraw.ImageDraw, x: float, y: float, h: float, color):
    w = max(10, int(h * 0.22))
    draw_capsule(draw, [(x, y - h), (x, y - h * 0.32)], w, color)
    r = w * 0.62
    draw.ellipse((x - r, y - r, x + r, y + r), fill=color)


def defringe_walk_cell(cell_rgba: np.ndarray) -> np.ndarray:
    """Removes white background halo around the outer dark ink outline and detached
    motion lines while strictly protecting interior highlights and blue shading."""
    arr = cell_rgba.astype(np.float32).copy()
    rgb = arr[:, :, :3]
    alpha = arr[:, :, 3]

    # Solid interior pixels: sky-blue body (B - R > 25) or lavender-pink blush (R - G > 8 and B - G > 15)
    # Neutral white/grey pixels are NEVER matched here so exterior white pockets & fringes are always cleaned!
    is_blue_or_blush = (alpha > 140) & (
        ((rgb[:, :, 2] - rgb[:, :, 0]) > 25)
        | ((rgb[:, :, 0] > 145) & (rgb[:, :, 2] > 155) & ((rgb[:, :, 0] - rgb[:, :, 1]) > 8) & ((rgb[:, :, 2] - rgb[:, :, 1]) > 15))
    )
    interior = ndimage.binary_fill_holes(is_blue_or_blush)

    # Anything outside the filled interior is either:
    # - inner anti-aliased blue transition (B - R > 35 and alpha > 110)
    # - dark ink outline / motion line (4, 30, 42)
    # - white-contaminated edge pixel that must be un-blended or cleared
    outside = ~interior
    inner_blue_aa = outside & ((rgb[:, :, 2] - rgb[:, :, 0]) > 35) & (alpha > 110)
    clean_outside = outside & (~inner_blue_aa) & (alpha > 0)

    mean_c = rgb.mean(axis=2)
    ys, xs = np.where(clean_outside)
    for y, x in zip(ys, xs):
        m = mean_c[y, x]
        if m >= 122.0:
            arr[y, x, 3] = 0.0
        elif m > 38.0:
            cov = np.clip((142.0 - m) / (142.0 - 24.0), 0.0, 1.0)
            arr[y, x, 0] = OUTLINE_COL[0]
            arr[y, x, 1] = OUTLINE_COL[1]
            arr[y, x, 2] = OUTLINE_COL[2]
            arr[y, x, 3] = min(arr[y, x, 3], 255.0 * (cov ** 1.15))
        else:
            arr[y, x, 0] = OUTLINE_COL[0]
            arr[y, x, 1] = OUTLINE_COL[1]
            arr[y, x, 2] = OUTLINE_COL[2]

    # Zero RGB on fully transparent pixels so Lanczos resampling never bleeds white
    zero_a = arr[:, :, 3] <= 1.0
    arr[zero_a, 0] = 0.0
    arr[zero_a, 1] = 0.0
    arr[zero_a, 2] = 0.0
    arr[zero_a, 3] = 0.0

    return np.clip(arr, 0, 255).astype(np.uint8)


def extract_walk_frames() -> list[Image.Image]:
    """Slices, defringes, scales (1.22x), and grounds the user's 24 walk frames onto 256x256 cells."""
    im = Image.open(WALK_SOURCE).convert("RGBA")
    arr = np.array(im)
    cell_w = 1024.0 / 6.0
    row_spans = [(20, 140), (160, 290), (315, 440), (465, 571)]
    scale = 1.22

    frames: list[Image.Image] = []
    for y0, y1 in row_spans:
        for c in range(6):
            x0 = int(round(c * cell_w))
            x1 = int(round((c + 1) * cell_w))
            cleaned = defringe_walk_cell(arr[y0:y1, x0:x1])
            cell_pil = Image.fromarray(cleaned, "RGBA")

            alpha = cleaned[:, :, 3] > 100
            ys, _ = np.where(alpha)
            bottom_y = int(ys.max()) + 1

            new_w = int(round(cell_pil.width * scale))
            new_h = int(round(cell_pil.height * scale))
            scaled = cell_pil.resize((new_w, new_h), Image.Resampling.LANCZOS)

            scaled_bottom = int(round(bottom_y * scale))
            out = Image.new("RGBA", (CELL, CELL), (0, 0, 0, 0))
            d = ImageDraw.Draw(out)

            s_arr = np.array(scaled)
            _, sxs = np.where(s_arr[:, :, 3] > 100)
            body_cx = float(sxs.mean()) if len(sxs) else new_w * 0.5
            body_w = float(sxs.max() - sxs.min() + 1) if len(sxs) else 100.0

            paste_x = int(round((CELL - new_w) * 0.5))
            paste_y = 234 - scaled_bottom

            shadow_cx = paste_x + body_cx
            shadow_rx = body_w * 0.43
            d.ellipse((shadow_cx - shadow_rx, 234 - 5, shadow_cx + shadow_rx, 234 + 5), fill=(15, 22, 38, 40))

            out.alpha_composite(scaled, (paste_x, paste_y))
            frames.append(out)
    return frames


def slime_contour(
    cx: float,
    bottom_y: float,
    w: float,
    h: float,
    lean_x: float = 0.0,
    pinch_top: float = 0.0,
    flat_bottom: float = 1.0,
    steps: int = 180,
) -> list[tuple[float, float]]:
    pts = []
    rx = w * 0.5
    ry = h * 0.5
    cy = bottom_y - ry
    for i in range(steps):
        ang = (i / steps) * math.tau
        ca = math.cos(ang)
        sa = math.sin(ang)

        if sa < 0:
            p_x = 1.86
            p_y = 2.02
            x_norm = math.copysign(abs(ca) ** (2.0 / p_x), ca)
            y_norm = math.copysign(abs(sa) ** (2.0 / p_y), sa)
            if pinch_top > 0:
                top_factor = max(0.0, -sa) ** 2.3
                x_norm *= 1.0 - 0.38 * pinch_top * top_factor
                y_norm -= 0.25 * pinch_top * top_factor
        else:
            p_x = 2.35
            p_y = 2.85 + (1.0 - flat_bottom) * 0.4
            x_norm = math.copysign(abs(ca) ** (2.0 / p_x), ca)
            y_norm = math.copysign(abs(sa) ** (2.0 / p_y), sa)
            y_norm *= 0.98

        cheek_boost = 1.0 + 0.045 * math.exp(-((sa - 0.26) ** 2) / 0.13)
        x = cx + x_norm * rx * cheek_boost + lean_x * max(0.0, 0.55 - y_norm * 0.5)
        y = cy + y_norm * ry
        pts.append((x, y))
    return pts


def draw_rimuru_body(
    layer: Image.Image,
    cx: float,
    bottom_y: float,
    w: float,
    h: float,
    ol: float = 10.5,
    lean_x: float = 0.0,
    pinch_top: float = 0.0,
    eye_mode: str = "happy_arc",
    mouth_mode: str = "none",
    face_dy: float = 0.0,
    face_dx: float = 0.0,
    wave_arm_angle: float | None = None,
    glow_tint: bool = False,
):
    bd = ImageDraw.Draw(layer)

    # Optional cute slime pseudopod wave arm behind/beside right cheek
    if wave_arm_angle is not None:
        rad = math.radians(wave_arm_angle)
        shoulder = (cx + w * 0.36, bottom_y - h * 0.40)
        elbow = (shoulder[0] + math.cos(rad - 0.35) * w * 0.17, shoulder[1] + math.sin(rad - 0.35) * w * 0.17)
        hand = (shoulder[0] + math.cos(rad) * w * 0.31, shoulder[1] + math.sin(rad) * w * 0.31)
        arm_pts = quad_bezier(shoulder, elbow, hand, steps=16)
        draw_outlined_capsule(bd, arm_pts, w * 0.125, LIGHT_BLUE, OUTLINE_COL, ol * 0.92)
        # Soft mid-blue underside shade on arm
        draw_capsule(bd, arm_pts[2:-2], w * 0.06, MID_BLUE)

    outer_pts = slime_contour(cx, bottom_y, w + ol * 1.85, h + ol * 1.85, lean_x=lean_x, pinch_top=pinch_top)
    inner_pts = slime_contour(cx, bottom_y - ol * 0.90, w, h, lean_x=lean_x, pinch_top=pinch_top)

    bd.polygon(outer_pts, fill=OUTLINE_COL)
    bd.polygon(inner_pts, fill=LIGHT_BLUE)

    # Clipped multi-lobe translucent jelly core matching F00
    mask = Image.new("L", (HI, HI), 0)
    ImageDraw.Draw(mask).polygon(inner_pts, fill=255)

    shade_layer = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shade_layer)
    shift_x = lean_x * 0.35
    sd.ellipse((cx + shift_x - w * 0.34, bottom_y - h * 0.64, cx + shift_x + w * 0.34, bottom_y - h * 0.085), fill=MID_BLUE)
    sd.ellipse((cx + shift_x - w * 0.12, bottom_y - h * 0.75, cx + shift_x + w * 0.16, bottom_y - h * 0.44), fill=MID_BLUE)
    sd.ellipse((cx + shift_x - w * 0.39, bottom_y - h * 0.50, cx + shift_x + w * 0.04, bottom_y - h * 0.12), fill=MID_BLUE)
    sd.ellipse((cx + shift_x - w * 0.05, bottom_y - h * 0.54, cx + shift_x + w * 0.35, bottom_y - h * 0.15), fill=MID_BLUE)

    if glow_tint:
        sd.ellipse((cx - w * 0.48, bottom_y - h * 0.95, cx + w * 0.48, bottom_y - h * 0.05), fill=(168, 244, 255, 55))

    shade_layer.putalpha(ImageChops.darker(shade_layer.getchannel("A"), mask))
    layer.alpha_composite(shade_layer)

    # Top-left tilted white specular pill + small dot (matching F00 cleanly above left eye)
    draw_rot_ellipse(
        layer,
        cx + lean_x * 0.45 - w * 0.205,
        bottom_y - h * 0.795,
        w * 0.118,
        h * 0.048,
        -34,
        HIGHLIGHT_COL,
    )
    draw_rot_ellipse(
        layer,
        cx + lean_x * 0.32 - w * 0.345,
        bottom_y - h * 0.655,
        w * 0.025,
        h * 0.028,
        -12,
        HIGHLIGHT_COL,
    )

    if eye_mode == "hidden":
        return

    # Face placement
    face_cx = cx - w * 0.02 + lean_x * 0.42 + face_dx
    eye_y = bottom_y - h * 0.595 + face_dy
    blush_y = bottom_y - h * 0.465 + face_dy

    draw_blush_oval(layer, face_cx - w * 0.265, blush_y, w * 0.084, h * 0.047, -5)
    draw_blush_oval(layer, face_cx + w * 0.285, blush_y, w * 0.084, h * 0.047, 5)

    fbd = ImageDraw.Draw(layer)
    for side in (-1, 1):
        ex = face_cx + side * (w * 0.195)
        if eye_mode == "happy_arc":
            ew = w * 0.132
            eh = h * 0.075
            pts = quad_bezier((ex - ew, eye_y + eh * 0.36), (ex, eye_y - eh * 0.92), (ex + ew, eye_y + eh * 0.36))
            draw_capsule(fbd, pts, 8.5, OUTLINE_COL)
        elif eye_mode == "cheerful_high":
            ew = w * 0.132
            eh = h * 0.105
            pts = quad_bezier((ex - ew, eye_y + eh * 0.45), (ex, eye_y - eh * 1.15), (ex + ew, eye_y + eh * 0.45))
            draw_capsule(fbd, pts, 9.5, OUTLINE_COL)
        elif eye_mode == "sleep":
            ew = w * 0.125
            eh = h * 0.060
            pts = quad_bezier((ex - ew, eye_y - eh * 0.15), (ex, eye_y + eh * 0.95), (ex + ew, eye_y - eh * 0.15))
            draw_capsule(fbd, pts, 8.0, OUTLINE_COL)
        elif eye_mode == "wide":
            rx, ry = w * 0.076, h * 0.115
            fbd.ellipse((ex - rx, eye_y - ry, ex + rx, eye_y + ry), fill=HIGHLIGHT_COL, outline=OUTLINE_COL, width=9)
            pr = w * 0.025
            fbd.ellipse((ex - pr, eye_y - pr, ex + pr, eye_y + pr), fill=OUTLINE_COL)
        elif eye_mode == "dizzy":
            # Cute anime >  < bracing eyes
            ew = w * 0.095
            eh = h * 0.070
            if side < 0:
                draw_capsule(fbd, [(ex - ew, eye_y - eh), (ex + ew * 0.7, eye_y), (ex - ew, eye_y + eh)], 9.0, OUTLINE_COL)
            else:
                draw_capsule(fbd, [(ex + ew, eye_y - eh), (ex - ew * 0.7, eye_y), (ex + ew, eye_y + eh)], 9.0, OUTLINE_COL)
        elif eye_mode == "gold":
            # Rimuru's iconic golden-amber slime battle/focus eyes
            rx, ry = w * 0.066, h * 0.098
            fbd.ellipse((ex - rx - 6, eye_y - ry - 6, ex + rx + 6, eye_y + ry + 6), fill=OUTLINE_COL)
            fbd.ellipse((ex - rx, eye_y - ry, ex + rx, eye_y + ry), fill=GOLD_BRIGHT)
            # Dark vertical slit pupil + white sparkle
            fbd.ellipse((ex - rx * 0.24, eye_y - ry * 0.65, ex + rx * 0.24, eye_y + ry * 0.65), fill=OUTLINE_COL)
            fbd.ellipse((ex - rx * 0.45, eye_y - ry * 0.55, ex - rx * 0.05, eye_y - ry * 0.15), fill=HIGHLIGHT_COL)

    if mouth_mode == "o":
        mr = w * 0.036
        fbd.ellipse((face_cx - mr, blush_y - mr * 0.2, face_cx + mr, blush_y + mr * 1.9), fill=(238, 126, 152, 255), outline=OUTLINE_COL, width=7)
    elif mouth_mode == "smile":
        pts = quad_bezier((face_cx - w * 0.055, blush_y + h * 0.02), (face_cx, blush_y + h * 0.085), (face_cx + w * 0.055, blush_y + h * 0.02))
        draw_capsule(fbd, pts, 7.5, OUTLINE_COL)
    elif mouth_mode == "happy_open":
        fbd.pieslice((face_cx - w * 0.058, blush_y - h * 0.01, face_cx + w * 0.058, blush_y + h * 0.13), 0, 180, fill=(242, 114, 144, 255), outline=OUTLINE_COL, width=7)


def draw_demon_lord_crown(layer: Image.Image, cx: float, top_y: float, scale: float = 1.0, tilt: float = 0.0):
    pad = int(220 * scale)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    ox, oy = pad, pad + int(30 * scale)
    pts = [
        (ox - 84 * scale, oy),
        (ox - 98 * scale, oy - 74 * scale),
        (ox - 42 * scale, oy - 34 * scale),
        (ox, oy - 96 * scale),
        (ox + 42 * scale, oy - 34 * scale),
        (ox + 98 * scale, oy - 74 * scale),
        (ox + 84 * scale, oy),
    ]
    draw_capsule(d, pts + [pts[0]], 16 * scale, OUTLINE_COL)
    d.polygon(pts, fill=GOLD_BRIGHT)
    # Shading band at crown base
    d.polygon([(ox - 82 * scale, oy - 18 * scale), (ox + 82 * scale, oy - 18 * scale), (ox + 80 * scale, oy - 2 * scale), (ox - 80 * scale, oy - 2 * scale)], fill=GOLD_SHADE)
    # Center ruby gem + tip pearls
    d.ellipse((ox - 16 * scale, oy - 48 * scale, ox + 16 * scale, oy - 16 * scale), fill=RUBY_GEM, outline=OUTLINE_COL, width=max(4, int(6 * scale)))
    for px, py in [pts[1], pts[3], pts[5]]:
        d.ellipse((px - 11 * scale, py - 11 * scale, px + 11 * scale, py + 11 * scale), fill=GOLD_BRIGHT, outline=OUTLINE_COL, width=max(4, int(5 * scale)))
    rot = tmp.rotate(-tilt, resample=Image.Resampling.BICUBIC, expand=False)
    layer.alpha_composite(rot, (int(round(cx - pad)), int(round(top_y - oy))))


def draw_shizu_mask(layer: Image.Image, cx: float, cy: float, scale: float = 1.0, alpha_mul: float = 1.0):
    pad = int(220 * scale)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    ox, oy = pad, pad

    # Rounded kitsune/oval mask contour
    mask_pts = []
    rx, ry = 112 * scale, 118 * scale
    for i in range(96):
        ang = (i / 96) * math.tau
        ca, sa = math.cos(ang), math.sin(ang)
        # Slightly wider forehead, tapered chin, subtle fox ears at top-left/top-right
        chin = 1.0 - 0.16 * max(0.0, sa) ** 1.4
        ear = 0.0
        if sa < -0.35:
            for e_ang in (-2.22, -0.92):
                ear += 0.16 * math.exp(-((ang - (e_ang % math.tau)) ** 2) / 0.045)
        r_mod = chin + ear
        mask_pts.append((ox + ca * rx * r_mod, oy + sa * ry * r_mod))

    draw_capsule(d, mask_pts + [mask_pts[0]], 16 * scale, OUTLINE_COL)
    d.polygon(mask_pts, fill=MASK_WHITE)

    # Subtle right-bottom mask shadow clipped to mask
    m_clip = Image.new("L", (pad * 2, pad * 2), 0)
    ImageDraw.Draw(m_clip).polygon(mask_pts, fill=255)
    sh = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    ImageDraw.Draw(sh).ellipse((ox - 95 * scale, oy - 40 * scale, ox + 135 * scale, oy + 145 * scale), fill=MASK_SHADE)
    ImageDraw.Draw(sh).ellipse((ox - 125 * scale, oy - 135 * scale, ox + 95 * scale, oy + 95 * scale), fill=(0, 0, 0, 0))
    sh.putalpha(ImageChops.darker(sh.getchannel("A"), m_clip))
    tmp.alpha_composite(sh)
    d = ImageDraw.Draw(tmp)

    # Shizu's iconic crimson forehead flame dot + cheek markings
    d.polygon([(ox, oy - 86 * scale), (ox - 14 * scale, oy - 60 * scale), (ox + 14 * scale, oy - 60 * scale)], fill=MASK_CRIMSON)
    for side in (-1, 1):
        mx = ox + side * 52 * scale
        draw_capsule(d, quad_bezier((mx - side * 12 * scale, oy + 18 * scale), (mx + side * 8 * scale, oy + 32 * scale), (mx + side * 24 * scale, oy + 52 * scale)), 11 * scale, MASK_CRIMSON)
        draw_capsule(d, [(mx - side * 8 * scale, oy + 42 * scale), (mx + side * 12 * scale, oy + 62 * scale)], 8 * scale, MASK_CRIMSON)

    # Narrow dark almond eye slits
    for side in (-1, 1):
        ex = ox + side * 44 * scale
        ey = oy - 16 * scale
        pts = quad_bezier((ex - 26 * scale, ey + 6 * scale), (ex, ey - 20 * scale), (ex + 26 * scale, ey + 6 * scale))
        draw_capsule(d, pts, 14 * scale, OUTLINE_COL)
        # Cute gold glint peek inside Shizu's mask eyes
        d.ellipse((ex - 6 * scale, ey - 10 * scale, ex + 6 * scale, ey - 2 * scale), fill=GOLD_BRIGHT)

    if alpha_mul < 0.999:
        a = tmp.getchannel("A").point(lambda p: int(p * alpha_mul))
        tmp.putalpha(a)
    layer.alpha_composite(tmp, (int(round(cx - pad)), int(round(cy - pad))))


def draw_full_potion(layer: Image.Image, cx: float, cy: float, scale: float = 1.0):
    d = ImageDraw.Draw(layer)
    r = 46 * scale
    # Cork + neck
    d.rectangle((cx - 14 * scale, cy - r - 26 * scale, cx + 14 * scale, cy - r + 2 * scale), fill=(192, 138, 86, 255), outline=OUTLINE_COL, width=max(4, int(6 * scale)))
    d.rounded_rectangle((cx - 20 * scale, cy - r - 10 * scale, cx + 20 * scale, cy - r + 6 * scale), radius=6, fill=(224, 244, 252, 235), outline=OUTLINE_COL, width=max(4, int(6 * scale)))
    # Flask bulb
    d.ellipse((cx - r - 6, cy - r - 6, cx + r + 6, cy + r + 6), fill=OUTLINE_COL)
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(212, 246, 255, 225))
    # Glowing emerald-cyan potion liquid inside lower 70%
    d.pieslice((cx - r + 6, cy - r + 6, cx + r - 6, cy + r - 6), -12, 192, fill=POTION_LIQUID)
    d.ellipse((cx - r * 0.55, cy - r * 0.55, cx - r * 0.15, cy - r * 0.15), fill=HIGHLIGHT_COL)


def render_rimuru_frame(state: str, idx: int, total: int) -> Image.Image:
    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)
    t = idx / max(1, total)
    phase = t * math.tau

    base_w = 488.0
    base_h = 354.0
    cx = CENTER_X
    bottom_y = GROUND_Y

    sx = 1.0
    sy = 1.0
    dx = 0.0
    dy = 0.0
    lean_x = 0.0
    pinch_top = 0.0
    tilt_deg = 0.0
    eye_mode = "happy_arc"
    mouth_mode = "none"
    face_dx = 0.0
    face_dy = 0.0
    wave_arm = None
    glow_tint = False
    draw_shadow = True

    if state == "idle":
        breath = math.sin(phase)
        sy = 1.0 + 0.042 * breath
        sx = 1.0 - 0.032 * breath
        # Cute subtle happy bounce near end of cycle
        if t > 0.72:
            sub = (t - 0.72) / 0.28
            eye_mode = "cheerful_high" if sub < 0.6 else "happy_arc"
            sy += 0.025 * math.sin(sub * math.pi)
            sx -= 0.018 * math.sin(sub * math.pi)
    elif state == "sit":
        breath = math.sin(phase)
        sx = 1.13 - 0.022 * breath
        sy = 0.87 + 0.028 * breath
    elif state == "sleep":
        breath = math.sin(phase)
        sx = 1.19 + 0.026 * breath
        sy = 0.72 - 0.024 * breath
        eye_mode = "sleep"
        face_dy = 10.0
    elif state == "happy":
        # Anticipation squash -> joyful jump -> squishy landing
        if t < 0.22:
            k = math.sin((t / 0.22) * math.pi)
            sx = 1.0 + 0.14 * k
            sy = 1.0 - 0.16 * k
            eye_mode = "cheerful_high"
        elif t < 0.72:
            k = math.sin(((t - 0.22) / 0.50) * math.pi)
            dy = -152.0 * k
            sx = 1.0 - 0.10 * k
            sy = 1.0 + 0.12 * k
            eye_mode = "cheerful_high"
            mouth_mode = "happy_open"
        else:
            k = math.sin(((t - 0.72) / 0.28) * math.pi)
            sx = 1.0 + 0.12 * k
            sy = 1.0 - 0.12 * k
            eye_mode = "cheerful_high"
            mouth_mode = "smile"
    elif state == "surprised":
        # One-shot sharp vertical stretch & jelly wobble
        pop = math.sin(min(1.0, t) * math.pi)
        wobble = math.sin(t * math.pi * 3.0) * (1.0 - t)
        dy = -92.0 * (pop ** 0.75)
        sy = 1.18 + 0.10 * wobble
        sx = 0.85 - 0.08 * wobble
        eye_mode = "wide"
        mouth_mode = "o"
    elif state == "drag":
        draw_shadow = False
        swing = math.sin(phase)
        dy = -140.0 + math.cos(phase * 2.0) * 14.0
        sx = 0.84
        sy = 1.24 + math.sin(phase * 2.0) * 0.04
        pinch_top = 1.0
        tilt_deg = swing * 12.0
        lean_x = -swing * 22.0
        eye_mode = "dizzy"
        mouth_mode = "o"
    elif state == "fall":
        draw_shadow = False
        flutter = math.sin(phase * 2.0)
        dy = -125.0
        sx = 0.86 + 0.03 * flutter
        sy = 1.22 - 0.03 * flutter
        pinch_top = 0.85
        tilt_deg = math.sin(phase) * 5.0
        eye_mode = "dizzy"
        mouth_mode = "o"
    elif state == "wave":
        bob = math.sin(phase * 2.0)
        sx = 1.0 - 0.04 * abs(bob)
        sy = 1.05 + 0.05 * abs(bob)
        dy = -12.0 * abs(bob)
        eye_mode = "cheerful_high"
        mouth_mode = "smile"
        wave_arm = -36.0 + math.sin(phase * 2.0) * 28.0
        dx = -28.0  # Give space on right for waving slime arm
    elif state == "climb":
        draw_shadow = False
        # Inchworming up the RIGHT wall (DeskMate margin = 0.35 * 256 -> wall at x ~ 217 px = 868 at 4x SS)
        inch = 0.5 - 0.5 * math.cos(phase)
        wall_sprite = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        w_c = base_w * (1.0 + 0.24 * inch)
        h_c = base_h * (1.0 - 0.14 * inch)
        local_cx = CENTER_X + 42.0 * math.sin(phase)
        # Before rotating 90 deg CCW around (CENTER_X, CENTER_X):
        # y = CENTER_X + 165 -> after 90 deg CCW rotation maps to x = CENTER_X + 165.
        # Target sticky base at x = 864 (216 px) -> local bottom_y = CENTER_X + 352 = 864!
        draw_rimuru_body(wall_sprite, local_cx, CENTER_X + 352.0, w_c, h_c, ol=10.5, lean_x=34.0 * math.sin(phase), eye_mode="happy_arc")
        rot = wall_sprite.rotate(90, resample=Image.Resampling.BICUBIC, center=(CENTER_X, CENTER_X))
        canvas.alpha_composite(rot, (0, 0))
        return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)
    elif state == "action":
        # Slime King Jump & Golden Crown!
        hop = abs(math.sin(phase))
        dy = -128.0 * hop
        sy = 1.0 + 0.10 * hop - 0.08 * (1.0 - hop)
        sx = 1.0 - 0.07 * hop + 0.08 * (1.0 - hop)
        tilt_deg = math.sin(phase) * 9.0
        eye_mode = "cheerful_high"
        mouth_mode = "happy_open"
    elif state == "special_waterblade":
        glow_tint = True
        charge = math.sin(phase)
        sy = 1.0 + 0.06 * math.sin(phase * 2.0)
        sx = 1.0 - 0.05 * math.sin(phase * 2.0)
        dy = -28.0 * max(0.0, charge)
        lean_x = 38.0 * max(0.0, math.sin(phase - 0.5))
        eye_mode = "gold"
        dx = -44.0
    elif state == "special_mask":
        hover = math.sin(phase)
        dy = -48.0 - hover * 18.0
        sy = 1.0 + 0.03 * math.cos(phase)
        sx = 1.0 - 0.02 * math.cos(phase)
        eye_mode = "hidden"
    elif state == "special_potion":
        hop = abs(math.sin(phase))
        dy = -44.0 * hop
        sy = 1.0 + 0.07 * (hop - 0.3)
        sx = 1.0 - 0.05 * (hop - 0.3)
        eye_mode = "cheerful_high"
        mouth_mode = "smile"
        dx = -54.0

    w = base_w * sx
    h = base_h * sy
    cur_cx = cx + dx
    cur_bottom = bottom_y + dy

    if draw_shadow:
        lift_factor = max(0.35, 1.0 - abs(dy) / 260.0)
        shadow_rx = w * 0.43 * lift_factor
        shadow_alpha = int(42 * lift_factor)
        d.ellipse((cur_cx - shadow_rx, GROUND_Y - 20, cur_cx + shadow_rx, GROUND_Y + 20), fill=(15, 22, 38, shadow_alpha))

    # Background VFX behind Rimuru
    if state == "special_waterblade":
        # Swirling cyan magic aura ring behind Rimuru
        ring_r = 250 + 18 * math.sin(phase * 2)
        d.ellipse((cur_cx - ring_r, cur_bottom - h * 0.5 - ring_r * 0.42, cur_cx + ring_r, cur_bottom - h * 0.5 + ring_r * 0.42), outline=(103, 215, 251, 140), width=10)
    elif state == "special_mask":
        # Mystical floating blue-gold aura wisps
        for k in range(5):
            ang = phase + k * (math.tau / 5)
            wx = cur_cx + math.cos(ang) * 235
            wy = (cur_bottom - h * 0.5) + math.sin(ang) * 145 - 24 * math.sin(phase * 2 + k)
            draw_sparkle(d, wx, wy, 26 + 8 * math.sin(phase + k), GOLD_BRIGHT if k % 2 == 0 else WATER_BRIGHT)

    body_buf = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    draw_rimuru_body(
        body_buf,
        cur_cx,
        cur_bottom,
        w,
        h,
        ol=10.5,
        lean_x=lean_x,
        pinch_top=pinch_top,
        eye_mode=eye_mode,
        mouth_mode=mouth_mode,
        face_dx=face_dx,
        face_dy=face_dy,
        wave_arm_angle=wave_arm,
        glow_tint=glow_tint,
    )

    if state == "action":
        draw_demon_lord_crown(body_buf, cur_cx, cur_bottom - h + 8, scale=0.95, tilt=tilt_deg * 0.5)

    if abs(tilt_deg) > 0.1:
        body_buf = body_buf.rotate(-tilt_deg, resample=Image.Resampling.BICUBIC, center=(cur_cx, cur_bottom - h * 0.5))

    canvas.alpha_composite(body_buf)

    # Foreground props & accents
    fd = ImageDraw.Draw(canvas)
    if state == "sleep":
        z_drift = (idx % total) * 13.0
        draw_zzz(fd, cur_cx + w * 0.46, cur_bottom - h - 38 - z_drift, 38, (64, 178, 238, 230), 11)
        draw_zzz(fd, cur_cx + w * 0.62, cur_bottom - h - 98 - z_drift, 26, (64, 178, 238, 180), 8)
    elif state == "happy":
        draw_heart(fd, cur_cx + 215, cur_bottom - h - 65 - (idx % 4) * 14, 72, (244, 96, 146, 235))
        draw_sparkle(fd, cur_cx - 210, cur_bottom - h - 25 + math.sin(phase) * 14, 34, GOLD_BRIGHT)
        draw_sparkle(fd, cur_cx + 180, cur_bottom - h - 125 - math.cos(phase) * 12, 24, (142, 232, 255, 245))
    elif state == "surprised":
        draw_bang(fd, cur_cx + 210, cur_bottom - h - 25, 102, (238, 74, 88, 255))
        # Shock sweat drop
        sx_d, sy_d = cur_cx - 210, cur_bottom - h * 0.72
        fd.polygon([(sx_d, sy_d - 34), (sx_d - 16, sy_d + 6), (sx_d + 16, sy_d + 6)], fill=LIGHT_BLUE, outline=OUTLINE_COL)
        fd.ellipse((sx_d - 16, sy_d - 4, sx_d + 16, sy_d + 28), fill=LIGHT_BLUE, outline=OUTLINE_COL, width=6)
    elif state == "fall":
        # Upward aerodynamic speed lines
        for lx, ly_off in [(-210, 0), (215, 70), (-155, 140), (170, -40)]:
            vy_off = ((idx * 48 + ly_off) % 240) - 120
            draw_capsule(fd, [(cur_cx + lx, cur_bottom - h * 0.55 + vy_off), (cur_cx + lx, cur_bottom - h * 0.55 + vy_off - 74)], 8, (182, 236, 255, 200))
    elif state == "wave":
        draw_sparkle(fd, cur_cx + w * 0.74, cur_bottom - h * 0.92 + math.sin(phase * 2) * 16, 36, GOLD_BRIGHT)
    elif state == "action":
        draw_sparkle(fd, cur_cx - 220, cur_bottom - h - 85 + math.sin(phase) * 16, 36, GOLD_BRIGHT)
        draw_sparkle(fd, cur_cx + 225, cur_bottom - h - 65 - math.sin(phase) * 16, 30, GOLD_BRIGHT)
    elif state == "special_waterblade":
        # Sweeping double-crescent Water Blade wave + droplets
        slash_p = (t * 1.35) % 1.0
        arc_x = cur_cx + 150 + slash_p * 175
        arc_y = cur_bottom - h * 0.54
        alpha_b = int(245 * math.sin(min(1.0, slash_p) * math.pi))
        if alpha_b > 15:
            blade_pts = quad_bezier((arc_x - 55, arc_y - 210), (arc_x + 155, arc_y), (arc_x - 55, arc_y + 210), steps=28)
            draw_capsule(fd, blade_pts, 44, (44, 172, 229, alpha_b))
            draw_capsule(fd, blade_pts, 24, (168, 242, 255, alpha_b))
            draw_capsule(fd, blade_pts[5:-5], 11, (254, 255, 255, alpha_b))
            # Secondary trailing crescent wave
            trail_pts = quad_bezier((arc_x - 85, arc_y - 135), (arc_x + 75, arc_y), (arc_x - 85, arc_y + 135), steps=22)
            draw_capsule(fd, trail_pts[3:-3], 16, (103, 215, 251, int(alpha_b * 0.85)))
            # Flying water droplets
            for dx_p, dy_p in [(75, -145), (105, -45), (90, 65), (55, 145)]:
                fd.ellipse((arc_x + dx_p - 13, arc_y + dy_p - 13, arc_x + dx_p + 13, arc_y + dy_p + 13), fill=(103, 215, 251, alpha_b), outline=(4, 30, 42, alpha_b), width=4)
    elif state == "special_mask":
        # Shizu's Anti-Magic Mask centered cleanly over Rimuru's face
        mask_bob = math.sin(phase * 2) * 8
        draw_shizu_mask(canvas, cur_cx - w * 0.015, cur_bottom - h * 0.50 + mask_bob, scale=1.14)
    elif state == "special_potion":
        # Floating bubble holding a glowing Full Potion flask
        bx = cur_cx + 215
        by = cur_bottom - h * 0.65 + math.sin(phase) * 24
        draw_full_potion(canvas, bx, by, scale=1.05)
        fd = ImageDraw.Draw(canvas)
        # Shimmering slime bubble around the potion
        fd.ellipse((bx - 92, by - 92, bx + 92, by + 92), outline=(103, 215, 251, 210), width=8)
        draw_rot_ellipse(canvas, bx - 44, by - 46, 22, 11, -35, (254, 255, 255, 215))
        draw_sparkle(fd, bx + 85, by - 88, 28, POTION_GLOW)

    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


CLIP_SPECS = [
    ("idle", 0, 16, 12, True),
    ("walk", 1, 24, 24, True),
    ("sit", 2, 12, 10, True),
    ("sleep", 3, 12, 6, True),
    ("happy", 4, 14, 18, True),
    ("surprised", 5, 10, 20, False),
    ("drag", 6, 12, 18, True),
    ("fall", 7, 10, 20, True),
    ("action", 8, 16, 18, True),
    ("wave", 9, 12, 16, True),
    ("climb", 10, 14, 18, True),
    ("special_waterblade", 11, 16, 20, True),
    ("special_mask", 12, 16, 16, True),
    ("special_potion", 13, 16, 16, True),
]


def build_rimuru_pack():
    pack_dir = CHARS_DIR / "rimuru-slime"
    pack_dir.mkdir(parents=True, exist_ok=True)

    rows = len(CLIP_SPECS)
    sheet = Image.new("RGBA", (COLS * CELL, rows * CELL), (0, 0, 0, 0))
    walk_frames = extract_walk_frames()
    animations: dict[str, dict] = {}

    for clip_name, row, frames, fps, loop in CLIP_SPECS:
        if clip_name == "walk":
            for col, frame_img in enumerate(walk_frames):
                sheet.paste(frame_img, (col * CELL, row * CELL))
        else:
            for col in range(frames):
                frame_img = render_rimuru_frame(clip_name, col, frames)
                sheet.paste(frame_img, (col * CELL, row * CELL))

        animations[clip_name] = {
            "sheet": "sheet.png",
            "row": row,
            "colStart": 0,
            "frames": frames,
            "fps": fps,
            "loop": loop,
            "allowFlipX": True,
        }

    sheet.save(pack_dir / "sheet.png", format="PNG", optimize=True)

    # Crisp tightly framed 160x160 preview from idle frame 0
    raw_preview = render_rimuru_frame("idle", 0, 16)
    bbox = raw_preview.getbbox()
    if bbox:
        cropped = raw_preview.crop(bbox)
        side = int(max(cropped.width, cropped.height) * 1.24)
        square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
        square.alpha_composite(cropped, ((side - cropped.width) // 2, (side - cropped.height) // 2))
        preview = square.resize((160, 160), Image.Resampling.LANCZOS)
    else:
        preview = raw_preview.resize((160, 160), Image.Resampling.LANCZOS)
    preview.save(pack_dir / "preview.png", format="PNG", optimize=True)

    manifest = {
        "schemaVersion": 1,
        "id": "rimuru-slime",
        "name": "Rimuru",
        "author": "DeskMate Team",
        "version": "1.0.0",
        "descriptionVi": "Slime Rimuru Tempest hệ dễ thương: trườn 24 frame mượt mà, hóa vương miện, chém Thủy Nhận, đeo mặt nạ Shizu và ủ Full Potion.",
        "descriptionEn": "Adorable Rimuru Tempest slime with 24-frame glide, Demon Lord crown, Water Blade, Shizu's Mask, and Full Potion bubbles.",
        "renderHint": "smooth",
        "frameWidth": CELL,
        "frameHeight": CELL,
        "defaultScale": 0.65,
        "anchor": {"x": 0.5, "y": round(234 / 256, 4)},
        "preview": "preview.png",
        "animations": animations,
        "specials": [
            "action",
            "special_waterblade",
            "special_mask",
            "special_potion",
        ],
        "dialogues": {
            "vi": {
                "greet": [
                    "Tôi không phải slime xấu đâu nhé! Rimuru có mặt trên taskbar đây~",
                    "Liên minh Jura Tempest đã kết nối với màn hình của bạn rồi nè!"
                ],
                "click": [
                    "Bấm nhẹ thôi kẻo nảy tưng tưng như thạch bây giờ~",
                    "Có việc gì cần Đại Ma Vương Rimuru xử lý không?",
                    "Nhấn đúp thử xem tuyệt chiêu của slime nhé!"
                ],
                "pet": [
                    "Mlem~ Được xoa đầu mát rượi cả khối slime luôn!",
                    "Đại Hiền Giả báo cáo: Mức độ hạnh phúc đạt 100%!",
                    "Nữa đi nữa đi, sắp tan chảy thành pudding rồi~"
                ],
                "drag": [
                    "Khoan khoan! Đừng có nhấc lên như cục thạch thế chứ~",
                    "Đang lơ lửng ngắm toàn cảnh desktop nè!",
                    "Thả nhẹ tay thôi nha, rơi là nảy tưng tưng đó!"
                ],
                "idle": [
                    "Hấp thụ xong hết đống bug giúp bạn rồi... à chắc thế~",
                    "Ngồi rung rinh chill chill trên thanh taskbar mát quá trời.",
                    "Cẩn thận kẻo tôi dùng 'Kẻ Săn Mồi' nuốt luôn con trỏ chuột bây giờ!",
                    "Nạp thêm chút năng lượng rồi chiến tiếp deadline nhé!"
                ],
                "breakReminder": [
                    "Thông báo từ Đại Hiền Giả: Đã {minutes} phút tập trung! Đứng dậy vươn vai uống chút nước như làm ngụm Full Potion nhé!"
                ]
            },
            "en": {
                "greet": [
                    "I'm not a bad slime, slurp! Rimuru reporting to your taskbar~",
                    "Jura Tempest desktop link established! Ready to vibe!"
                ],
                "click": [
                    "Careful, poking makes me bounce like blue jelly~",
                    "Need a Demon Lord slime to handle that task?",
                    "Double-click me for a Tempest signature skill!"
                ],
                "pet": [
                    "Notice from Great Sage: Head-pat efficiency at 100%!",
                    "So squishy and relaxing~ Keep going!"
                ],
                "drag": [
                    "Whoa! Easy on the slime stretch!",
                    "Cruising high above the taskbar!"
                ],
                "idle": [
                    "Just jiggling peacefully and absorbing stray stress.",
                    "Might use Predator on your cursor if you leave it still too long~",
                    "Soft, bouncy, and 100% bug-free vibes."
                ],
                "breakReminder": [
                    "Great Sage notice: {minutes} min streak complete! Stretch out and sip water like a Full Potion!"
                ]
            }
        }
    }

    (pack_dir / "character.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Generated pack: rimuru-slime ({COLS * CELL}x{rows * CELL}, {rows} clips)")


if __name__ == "__main__":
    build_rimuru_pack()
