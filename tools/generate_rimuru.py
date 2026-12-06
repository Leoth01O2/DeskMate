"""Generates the built-in 'rimuru-slime' character pack (4x-supersampled 256x256 cells)
combining the user's 24-frame walk sprite sheet with authentic anime-styled Rimuru
slime expressions and Tempest signature skills.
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

# Accent colors for props and Tempest skills
GOLD_BRIGHT = (255, 214, 72, 255)
GOLD_SHADE = (228, 158, 32, 255)
RUBY_GEM = (232, 58, 92, 255)
LIGHTNING_DARK = (32, 18, 56, 255)
LIGHTNING_PURPLE = (146, 86, 255, 245)
LIGHTNING_CORE = (238, 218, 255, 255)
PREDATOR_DARK = (24, 14, 42, 255)
PREDATOR_VIOLET = (128, 52, 212, 220)
WATER_BRIGHT = (168, 242, 255, 235)
MASK_WHITE = (248, 250, 254, 255)
MASK_SHADE = (218, 226, 238, 255)
MASK_CRIMSON = (224, 54, 72, 255)
KATANA_STEEL = (226, 238, 248, 255)
KATANA_EDGE = (254, 255, 255, 255)
KATANA_WRAP = (42, 58, 98, 255)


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


def draw_sweatdrop(draw: ImageDraw.ImageDraw, cx: float, cy: float, size: float):
    # Classic anime comic sweatdrop with dark outline and bright highlight
    pts = [
        (cx, cy - size * 1.15),
        (cx - size * 0.55, cy + size * 0.15),
        (cx + size * 0.55, cy + size * 0.15),
    ]
    draw_capsule(draw, [pts[0], pts[1], pts[2], pts[0]], 10, OUTLINE_COL)
    draw.ellipse((cx - size * 0.58 - 6, cy - size * 0.20 - 6, cx + size * 0.58 + 6, cy + size * 0.85 + 6), fill=OUTLINE_COL)
    draw.polygon(pts, fill=(192, 240, 255, 255))
    draw.ellipse((cx - size * 0.58, cy - size * 0.20, cx + size * 0.58, cy + size * 0.85), fill=(192, 240, 255, 255))
    draw.ellipse((cx - size * 0.25, cy + size * 0.10, cx - size * 0.02, cy + size * 0.42), fill=HIGHLIGHT_COL)


def draw_lightning_bolt(draw: ImageDraw.ImageDraw, pts: list[tuple[float, float]], width: float):
    draw_capsule(draw, pts, width * 2.1, LIGHTNING_DARK)
    draw_capsule(draw, pts, width * 1.35, LIGHTNING_PURPLE)
    draw_capsule(draw, pts, width * 0.55, LIGHTNING_CORE)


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
    jelly_hang: float = 0.0,
    flat_bottom: float = 1.0,
    steps: int = 180,
) -> list[tuple[float, float]]:
    """Builds Rimuru's silhouette: plump resting dome, or soft rounded hanging jelly pear
    when lifted/falling (never a sharp pointy triangle!)."""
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
            if jelly_hang > 0:
                # Soft gathered jelly neck at top (keeps rounded dome top, narrows upper waist gently)
                upper = max(0.0, -sa)
                taper = 1.0 - 0.24 * jelly_hang * (upper ** 1.2)
                x_norm *= taper
                y_norm -= 0.06 * jelly_hang * (upper ** 1.6)
        else:
            p_x = 2.35
            p_y = 2.85 + (1.0 - flat_bottom) * 0.4
            x_norm = math.copysign(abs(ca) ** (2.0 / p_x), ca)
            y_norm = math.copysign(abs(sa) ** (2.0 / p_y), sa)
            y_norm *= 0.98
            if jelly_hang > 0:
                # Heavy rounded jelly belly sagging smoothly at the bottom
                lower = max(0.0, sa)
                x_norm *= 1.0 + 0.14 * jelly_hang * math.sin(lower * math.pi * 0.85)
                y_norm *= 1.0 + 0.06 * jelly_hang * lower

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
    jelly_hang: float = 0.0,
    flat_bottom: float = 1.0,
    eye_mode: str = "happy_arc",
    mouth_mode: str = "none",
    face_dy: float = 0.0,
    face_dx: float = 0.0,
    wave_arm_angle: float | None = None,
    glow_tint: bool = False,
    gloom_lines: bool = False,
    predator_bite: float = 0.0,
):
    bd = ImageDraw.Draw(layer)

    # Optional cute slime pseudopod arm waving/saluting
    if wave_arm_angle is not None:
        rad = math.radians(wave_arm_angle)
        shoulder = (cx + w * 0.36, bottom_y - h * 0.42)
        elbow = (shoulder[0] + math.cos(rad - 0.35) * w * 0.18, shoulder[1] + math.sin(rad - 0.35) * w * 0.18)
        hand = (shoulder[0] + math.cos(rad) * w * 0.33, shoulder[1] + math.sin(rad) * w * 0.33)
        arm_pts = quad_bezier(shoulder, elbow, hand, steps=16)
        draw_outlined_capsule(bd, arm_pts, w * 0.125, LIGHT_BLUE, OUTLINE_COL, ol * 0.92)
        draw_capsule(bd, arm_pts[2:-2], w * 0.06, MID_BLUE)

    outer_pts = slime_contour(cx, bottom_y, w + ol * 1.85, h + ol * 1.85, lean_x=lean_x, jelly_hang=jelly_hang, flat_bottom=flat_bottom)
    inner_pts = slime_contour(cx, bottom_y - ol * 0.90, w, h, lean_x=lean_x, jelly_hang=jelly_hang, flat_bottom=flat_bottom)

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

    # Optional anime manga shock/gloom vertical streaks tapering cleanly ABOVE the eyebrows
    if gloom_lines:
        for gx in range(-6, 7):
            lx = cx + gx * (w * 0.068)
            h_var = 0.68 + 0.06 * ((gx * 7) % 3)
            sd.line([(lx, bottom_y - h * 1.04), (lx, bottom_y - h * h_var)], fill=(18, 52, 92, 145), width=6)

    shade_layer.putalpha(ImageChops.darker(shade_layer.getchannel("A"), mask))
    layer.alpha_composite(shade_layer)

    # Top-left tilted white specular pill + small dot (matching F00)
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

    # Optional dramatic Predator chomp maw placed cleanly BELOW the eyes/blush and clipped inside slime bounds!
    if predator_bite > 0.08:
        jaw_layer = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        jbd = ImageDraw.Draw(jaw_layer)
        jaw_cx = cx + w * 0.08
        jaw_cy = bottom_y - h * 0.25
        jaw_rx = w * (0.28 + 0.11 * predator_bite)
        jaw_ry = h * (0.09 + 0.14 * predator_bite)
        jbd.ellipse((jaw_cx - jaw_rx, jaw_cy - jaw_ry, jaw_cx + jaw_rx, jaw_cy + jaw_ry), fill=PREDATOR_DARK, outline=OUTLINE_COL, width=10)
        jbd.ellipse((jaw_cx - jaw_rx * 0.68, jaw_cy - jaw_ry * 0.65, jaw_cx + jaw_rx * 0.68, jaw_cy + jaw_ry * 0.65), fill=(86, 30, 148, 225))
        num_teeth = 4
        for ti in range(num_teeth):
            tx = jaw_cx - jaw_rx * 0.58 + (ti / max(1, num_teeth - 1)) * (jaw_rx * 1.16)
            tw = jaw_rx * 0.15
            th = jaw_ry * 0.44
            jbd.polygon([(tx - tw, jaw_cy - jaw_ry * 0.78), (tx + tw, jaw_cy - jaw_ry * 0.78), (tx, jaw_cy - jaw_ry * 0.78 + th)], fill=HIGHLIGHT_COL, outline=OUTLINE_COL)
            jbd.polygon([(tx - tw, jaw_cy + jaw_ry * 0.78), (tx + tw, jaw_cy + jaw_ry * 0.78), (tx, jaw_cy + jaw_ry * 0.78 - th)], fill=HIGHLIGHT_COL, outline=OUTLINE_COL)
        jaw_layer.putalpha(ImageChops.darker(jaw_layer.getchannel("A"), mask))
        layer.alpha_composite(jaw_layer)

    # Face placement
    face_cx = cx - w * 0.02 + lean_x * 0.42 + face_dx
    eye_y = bottom_y - h * 0.595 + face_dy
    blush_y = bottom_y - h * 0.465 + face_dy

    if eye_mode not in ("cool_gold", "predator_glare"):
        draw_blush_oval(layer, face_cx - w * 0.265, blush_y, w * 0.084, h * 0.047, -5)
        draw_blush_oval(layer, face_cx + w * 0.285, blush_y, w * 0.084, h * 0.047, 5)
    else:
        # Subtle faint blush even in cool mode so it stays cute Rimuru!
        draw_blush_oval(layer, face_cx - w * 0.275, blush_y + h * 0.04, w * 0.068, h * 0.038, -5)
        draw_blush_oval(layer, face_cx + w * 0.295, blush_y + h * 0.04, w * 0.068, h * 0.038, 5)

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
        elif eye_mode == "smug_chill":
            # Iconic TenSura smug relaxed half-lidded eyes: flat heavy upper lid + gentle curve!
            ew = w * 0.128
            draw_capsule(fbd, [(ex - ew, eye_y - 4), (ex + ew, eye_y - 4)], 10.0, OUTLINE_COL)
            draw_capsule(fbd, quad_bezier((ex - ew * 0.72, eye_y + 10), (ex, eye_y + 18), (ex + ew * 0.72, eye_y + 10)), 7.5, OUTLINE_COL)
        elif eye_mode == "cheeky_wink":
            if side < 0:
                # Left eye bright curved wink
                ew = w * 0.125
                eh = h * 0.095
                draw_capsule(fbd, quad_bezier((ex - ew, eye_y + eh * 0.4), (ex, eye_y - eh * 1.0), (ex + ew, eye_y + eh * 0.4)), 9.5, OUTLINE_COL)
            else:
                # Right eye cute > wink
                ew = w * 0.10
                eh = h * 0.072
                draw_capsule(fbd, [(ex + ew, eye_y - eh), (ex - ew * 0.7, eye_y), (ex + ew, eye_y + eh)], 9.5, OUTLINE_COL)
        elif eye_mode == "anime_shock":
            # High raised anime shock eyebrows + wide startled eyes with concentric panic ring!
            ew_b = w * 0.085
            draw_capsule(fbd, quad_bezier((ex - ew_b, eye_y - h * 0.14), (ex, eye_y - h * 0.21), (ex + ew_b, eye_y - h * 0.14)), 7.5, OUTLINE_COL)
            rx, ry = w * 0.068, h * 0.095
            fbd.ellipse((ex - rx, eye_y - ry, ex + rx, eye_y + ry), fill=HIGHLIGHT_COL, outline=OUTLINE_COL, width=9)
            fbd.ellipse((ex - rx * 0.18, eye_y - rx * 0.18, ex + rx * 0.18, eye_y + rx * 0.18), fill=OUTLINE_COL)
        elif eye_mode == "panic_x":
            # Hilarious anime comic flustered "> <" pinched shut tight!
            ew = w * 0.105
            eh = h * 0.078
            if side < 0:
                draw_capsule(fbd, [(ex - ew, eye_y - eh), (ex + ew * 0.78, eye_y), (ex - ew, eye_y + eh)], 10.5, OUTLINE_COL)
            else:
                draw_capsule(fbd, [(ex + ew, eye_y - eh), (ex - ew * 0.78, eye_y), (ex + ew, eye_y + eh)], 10.5, OUTLINE_COL)
        elif eye_mode == "dizzy_spiral":
            # Comic dizzy @  @ spirals when tossed or falling!
            r_outer = w * 0.068
            pts_sp = []
            for k in range(44):
                ang = k * 0.42
                rr = r_outer * (k / 43.0)
                pts_sp.append((ex + math.cos(ang) * rr, eye_y + math.sin(ang) * rr))
            draw_capsule(fbd, pts_sp, 7.0, OUTLINE_COL)
        elif eye_mode in ("cool_gold", "predator_glare"):
            # Badass canon Demon Lord Rimuru golden eyes with sharp slanted upper brow!
            rx, ry = w * 0.078, h * 0.102
            eye_cy = eye_y - h * 0.03
            # Golden iris clipped by sharp slanted upper eyelid
            eye_buf = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
            ed = ImageDraw.Draw(eye_buf)
            ed.ellipse((ex - rx - 6, eye_cy - ry - 6, ex + rx + 6, eye_cy + ry + 6), fill=OUTLINE_COL)
            ed.ellipse((ex - rx, eye_cy - ry, ex + rx, eye_cy + ry), fill=GOLD_BRIGHT)
            # Deeper amber upper shade inside iris
            ed.pieslice((ex - rx, eye_cy - ry, ex + rx, eye_cy + ry), 190, 350, fill=GOLD_SHADE)
            # Sharp vertical slit pupil + crisp highlight
            slit_w = rx * (0.20 if eye_mode == "predator_glare" else 0.25)
            ed.ellipse((ex - slit_w, eye_cy - ry * 0.62, ex + slit_w, eye_cy + ry * 0.68), fill=OUTLINE_COL)
            ed.ellipse((ex - rx * 0.50, eye_cy - ry * 0.35, ex - rx * 0.12, eye_cy + ry * 0.05), fill=HIGHLIGHT_COL)

            # Slanted fierce anime brow / upper lid cutting diagonally inward!
            lid_mask = Image.new("L", (HI, HI), 255)
            ld = ImageDraw.Draw(lid_mask)
            # Cut above slanted line
            brow_out = (ex + side * rx * 1.4, eye_cy - ry * 0.85)
            brow_in = (ex - side * rx * 1.2, eye_cy - ry * 0.10)
            ld.polygon([(ex - rx * 2, eye_cy - ry * 2.5), (ex + rx * 2, eye_cy - ry * 2.5), brow_out if side > 0 else brow_in, brow_in if side > 0 else brow_out], fill=0)
            eye_buf.putalpha(ImageChops.darker(eye_buf.getchannel("A"), lid_mask))
            layer.alpha_composite(eye_buf)
            fbd = ImageDraw.Draw(layer)
            draw_capsule(fbd, [brow_out, brow_in], 11.5, OUTLINE_COL)

    # Pure crisp anime ink mouths (NO cartoon red/pink circles!)
    if mouth_mode == "wavy_panic":
        # Smooth sine-wave comic "waaah!" mouth
        pts_m = []
        mw = w * 0.082
        my = blush_y + h * 0.045
        for mi in range(17):
            mt = mi / 16.0
            mx = face_cx - mw + mt * 2.0 * mw
            my_off = math.sin(mt * math.tau * 1.5) * (h * 0.024)
            pts_m.append((mx, my + my_off))
        draw_capsule(fbd, pts_m, 7.5, OUTLINE_COL)
    elif mouth_mode == "cat_omega":
        # Classic Rimuru ":3" / "ω" happy or smug slime mouth
        mw = w * 0.058
        my = blush_y + h * 0.015
        draw_capsule(fbd, quad_bezier((face_cx - mw, my), (face_cx - mw * 0.45, my + h * 0.075), (face_cx, my + h * 0.01)), 7.5, OUTLINE_COL)
        draw_capsule(fbd, quad_bezier((face_cx, my + h * 0.01), (face_cx + mw * 0.45, my + h * 0.075), (face_cx + mw, my)), 7.5, OUTLINE_COL)
    elif mouth_mode == "smirk":
        # Cool asymmetrical anime smirk!
        mw = w * 0.072
        my = blush_y + h * 0.045
        draw_capsule(fbd, quad_bezier((face_cx - mw * 0.6, my + 4), (face_cx + mw * 0.15, my + 12), (face_cx + mw, my - 10)), 8.0, OUTLINE_COL)
    elif mouth_mode == "flat_deadpan":
        # Deadpan "._." dash
        mw = w * 0.055
        my = blush_y + h * 0.03
        draw_capsule(fbd, [(face_cx - mw, my), (face_cx + mw, my)], 7.5, OUTLINE_COL)


def draw_demon_lord_crown(layer: Image.Image, cx: float, top_y: float, scale: float = 1.0, tilt: float = 0.0):
    pad = int(240 * scale)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    ox, oy = pad, pad + int(34 * scale)
    pts = [
        (ox - 96 * scale, oy),
        (ox - 114 * scale, oy - 86 * scale),
        (ox - 48 * scale, oy - 40 * scale),
        (ox, oy - 114 * scale),
        (ox + 48 * scale, oy - 40 * scale),
        (ox + 114 * scale, oy - 86 * scale),
        (ox + 96 * scale, oy),
    ]
    draw_capsule(d, pts + [pts[0]], 18 * scale, OUTLINE_COL)
    d.polygon(pts, fill=GOLD_BRIGHT)
    d.polygon([(ox - 94 * scale, oy - 22 * scale), (ox + 94 * scale, oy - 22 * scale), (ox + 92 * scale, oy - 2 * scale), (ox - 92 * scale, oy - 2 * scale)], fill=GOLD_SHADE)
    d.ellipse((ox - 18 * scale, oy - 54 * scale, ox + 18 * scale, oy - 18 * scale), fill=RUBY_GEM, outline=OUTLINE_COL, width=max(4, int(7 * scale)))
    for px, py in [pts[1], pts[3], pts[5]]:
        d.ellipse((px - 13 * scale, py - 13 * scale, px + 13 * scale, py + 13 * scale), fill=GOLD_BRIGHT, outline=OUTLINE_COL, width=max(4, int(6 * scale)))
    rot = tmp.rotate(-tilt, resample=Image.Resampling.BICUBIC, expand=False)
    layer.alpha_composite(rot, (int(round(cx - pad)), int(round(top_y - oy))))


def draw_shizu_mask(layer: Image.Image, cx: float, cy: float, scale: float = 1.0):
    pad = int(230 * scale)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    ox, oy = pad, pad

    mask_pts = []
    rx, ry = 110 * scale, 114 * scale
    for i in range(96):
        ang = (i / 96) * math.tau
        ca, sa = math.cos(ang), math.sin(ang)
        chin = 1.0 - 0.16 * max(0.0, sa) ** 1.4
        ear = 0.0
        if sa < -0.35:
            for e_ang in (-2.22, -0.92):
                ear += 0.16 * math.exp(-((ang - (e_ang % math.tau)) ** 2) / 0.045)
        r_mod = chin + ear
        mask_pts.append((ox + ca * rx * r_mod, oy + sa * ry * r_mod))

    draw_capsule(d, mask_pts + [mask_pts[0]], 16 * scale, OUTLINE_COL)
    d.polygon(mask_pts, fill=MASK_WHITE)

    m_clip = Image.new("L", (pad * 2, pad * 2), 0)
    ImageDraw.Draw(m_clip).polygon(mask_pts, fill=255)
    sh = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    ImageDraw.Draw(sh).ellipse((ox - 95 * scale, oy - 40 * scale, ox + 135 * scale, oy + 145 * scale), fill=MASK_SHADE)
    ImageDraw.Draw(sh).ellipse((ox - 125 * scale, oy - 135 * scale, ox + 95 * scale, oy + 95 * scale), fill=(0, 0, 0, 0))
    sh.putalpha(ImageChops.darker(sh.getchannel("A"), m_clip))
    tmp.alpha_composite(sh)
    d = ImageDraw.Draw(tmp)

    # Crimson forehead emblem & cheek streaks
    d.polygon([(ox, oy - 84 * scale), (ox - 14 * scale, oy - 58 * scale), (ox + 14 * scale, oy - 58 * scale)], fill=MASK_CRIMSON)
    for side in (-1, 1):
        mx = ox + side * 52 * scale
        draw_capsule(d, quad_bezier((mx - side * 12 * scale, oy + 18 * scale), (mx + side * 8 * scale, oy + 32 * scale), (mx + side * 24 * scale, oy + 52 * scale)), 11 * scale, MASK_CRIMSON)
        draw_capsule(d, [(mx - side * 8 * scale, oy + 42 * scale), (mx + side * 12 * scale, oy + 62 * scale)], 8 * scale, MASK_CRIMSON)

    # Sleek sharp eye slits with golden glint
    for side in (-1, 1):
        ex = ox + side * 42 * scale
        ey = oy - 16 * scale
        pts = quad_bezier((ex - 28 * scale, ey + 6 * scale), (ex, ey - 20 * scale), (ex + 28 * scale, ey + 6 * scale))
        draw_capsule(d, pts, 14 * scale, OUTLINE_COL)
        d.ellipse((ex - 6 * scale, ey - 10 * scale, ex + 6 * scale, ey - 2 * scale), fill=GOLD_BRIGHT)

    layer.alpha_composite(tmp, (int(round(cx - pad)), int(round(cy - pad))))


def draw_tempest_katana(layer: Image.Image, hilt_x: float, hilt_y: float, angle_deg: float, scale: float = 1.0):
    pad = int(340 * scale)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    ox, oy = pad, pad
    # Handle (tsuka)
    draw_outlined_capsule(d, [(ox - 82 * scale, oy), (ox, oy)], 20 * scale, KATANA_WRAP, OUTLINE_COL, 6 * scale)
    # Golden guard (tsuba)
    d.ellipse((ox - 10 * scale, oy - 26 * scale, ox + 12 * scale, oy + 26 * scale), fill=GOLD_BRIGHT, outline=OUTLINE_COL, width=max(4, int(6 * scale)))
    # Curved steel blade
    blade_top = quad_bezier((ox + 8 * scale, oy - 10 * scale), (ox + 150 * scale, oy - 18 * scale), (ox + 265 * scale, oy - 36 * scale), steps=18)
    blade_bot = quad_bezier((ox + 265 * scale, oy - 36 * scale), (ox + 150 * scale, oy + 4 * scale), (ox + 8 * scale, oy + 10 * scale), steps=18)
    poly = blade_top + blade_bot
    draw_capsule(d, poly, 12 * scale, OUTLINE_COL)
    d.polygon(poly, fill=KATANA_STEEL)
    draw_capsule(d, blade_top[1:-1], 5 * scale, KATANA_EDGE)
    rot = tmp.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=False)
    layer.alpha_composite(rot, (int(round(hilt_x - pad)), int(round(hilt_y - pad))))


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
    jelly_hang = 0.0
    flat_bottom = 1.0
    tilt_deg = 0.0
    eye_mode = "happy_arc"
    mouth_mode = "none"
    face_dx = 0.0
    face_dy = 0.0
    wave_arm = None
    glow_tint = False
    gloom_lines = False
    predator_bite = 0.0
    draw_shadow = True

    if state == "idle":
        breath = math.sin(phase)
        sy = 1.0 + 0.042 * breath
        sx = 1.0 - 0.032 * breath
        if t > 0.72:
            sub = (t - 0.72) / 0.28
            eye_mode = "cheerful_high" if sub < 0.6 else "happy_arc"
            sy += 0.025 * math.sin(sub * math.pi)
            sx -= 0.018 * math.sin(sub * math.pi)
    elif state == "sit":
        # Smug, super-chill pancake loaf ("heh, just vibing")
        breath = math.sin(phase)
        sx = 1.15 - 0.02 * breath
        sy = 0.85 + 0.025 * breath
        eye_mode = "smug_chill"
        mouth_mode = "cat_omega"
        face_dy = 6.0
    elif state == "sleep":
        # Melted puddle + giant inflating comic snot-bubble + Zzz!
        breath = math.sin(phase)
        sx = 1.21 + 0.028 * breath
        sy = 0.70 - 0.024 * breath
        eye_mode = "sleep"
        face_dy = 12.0
    elif state == "happy":
        # Pure anime TenSura bounce + cheerful ^ ω ^ face!
        if t < 0.22:
            k = math.sin((t / 0.22) * math.pi)
            sx = 1.0 + 0.15 * k
            sy = 1.0 - 0.16 * k
            eye_mode = "cheerful_high"
            mouth_mode = "cat_omega"
        elif t < 0.72:
            k = math.sin(((t - 0.22) / 0.50) * math.pi)
            dy = -148.0 * k
            sx = 1.0 - 0.10 * k
            sy = 1.0 + 0.12 * k
            eye_mode = "cheerful_high"
            mouth_mode = "cat_omega"
        else:
            k = math.sin(((t - 0.72) / 0.28) * math.pi)
            sx = 1.0 + 0.12 * k
            sy = 1.0 - 0.12 * k
            eye_mode = "cheerful_high"
            mouth_mode = "cat_omega"
    elif state == "surprised":
        # Comic anime shock: forehead gloom lines ||||, wide blank shock eyes, wavy panic line & giant sweatdrop!
        pop = math.sin(min(1.0, t) * math.pi)
        shake = math.sin(t * math.pi * 5.0) * (1.0 - t)
        dy = -86.0 * (pop ** 0.75)
        dx = shake * 22.0
        sy = 1.12 + 0.08 * math.cos(t * math.pi * 3.0) * (1.0 - t)
        sx = 0.90 - 0.06 * math.cos(t * math.pi * 3.0) * (1.0 - t)
        eye_mode = "anime_shock"
        mouth_mode = "wavy_panic"
        gloom_lines = True
    elif state == "drag":
        # Soft rounded dangling jelly water-balloon wobbling hilariously ("Put me down!!")
        draw_shadow = False
        swing = math.sin(phase)
        dy = -126.0 + math.cos(phase * 2.0) * 12.0
        sx = 0.94
        sy = 1.12 + math.sin(phase * 2.0) * 0.04
        jelly_hang = 0.55
        flat_bottom = 0.45
        tilt_deg = swing * 12.0
        lean_x = -swing * 16.0
        eye_mode = "panic_x"
        mouth_mode = "wavy_panic"
    elif state == "fall":
        # Dizzy swirling jelly balloon plummeting!
        draw_shadow = False
        flutter = math.sin(phase * 2.0)
        dy = -114.0
        sx = 0.94 + 0.03 * flutter
        sy = 1.12 - 0.03 * flutter
        jelly_hang = 0.45
        flat_bottom = 0.45
        tilt_deg = math.sin(phase) * 7.0
        eye_mode = "dizzy_spiral"
        mouth_mode = "wavy_panic"
    elif state == "wave":
        # Cheeky wink + slime hand waving hello!
        bob = math.sin(phase * 2.0)
        sx = 1.0 - 0.04 * abs(bob)
        sy = 1.05 + 0.05 * abs(bob)
        dy = -12.0 * abs(bob)
        eye_mode = "cheeky_wink"
        mouth_mode = "cat_omega"
        wave_arm = -36.0 + math.sin(phase * 2.0) * 28.0
        dx = -28.0
    elif state == "climb":
        draw_shadow = False
        inch = 0.5 - 0.5 * math.cos(phase)
        wall_sprite = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        w_c = base_w * (1.0 + 0.24 * inch)
        h_c = base_h * (1.0 - 0.14 * inch)
        local_cx = CENTER_X + 42.0 * math.sin(phase)
        draw_rimuru_body(wall_sprite, local_cx, CENTER_X + 352.0, w_c, h_c, ol=10.5, lean_x=34.0 * math.sin(phase), eye_mode="happy_arc")
        rot = wall_sprite.rotate(90, resample=Image.Resampling.BICUBIC, center=(CENTER_X, CENTER_X))
        canvas.alpha_composite(rot, (0, 0))
        return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)
    elif state == "action":
        # Demon Lord Awakening: floating regal golden crown, badass golden slit eyes, smug smirk, Black Lightning!
        hover = math.sin(phase)
        dy = -72.0 - hover * 18.0
        sy = 1.04 + 0.04 * math.cos(phase)
        sx = 0.96 - 0.03 * math.cos(phase)
        tilt_deg = math.sin(phase) * 5.0
        eye_mode = "cool_gold"
        mouth_mode = "smirk"
    elif state == "special_predator":
        # Ngầu Hài Predator skill: dark vortex chomp -> innocent puff back!
        if t < 0.62:
            p = math.sin((t / 0.62) * math.pi)
            predator_bite = p
            sx = 1.0 + 0.16 * p
            sy = 1.0 + 0.16 * p
            lean_x = 38.0 * p
            eye_mode = "predator_glare"
            face_dx = -16.0 * p
            face_dy = -56.0 * p
            dx = -24.0 * p
        else:
            # Innocent "burp/nothing happened~" puffy bounce!
            sub = (t - 0.62) / 0.38
            puff = math.sin(sub * math.pi)
            sx = 1.0 + 0.14 * puff
            sy = 1.0 - 0.08 * puff
            eye_mode = "happy_arc"
            mouth_mode = "cat_omega"
    elif state == "special_mask":
        # Shizu's Anti-Magic Mask + Megiddo light-lens droplets!
        hover = math.sin(phase)
        dy = -56.0 - hover * 18.0
        sy = 1.0 + 0.03 * math.cos(phase)
        sx = 1.0 - 0.02 * math.cos(phase)
        eye_mode = "hidden"
    elif state == "special_katana":
        # Tempest Katana + Focused Golden Swordsman Glare + Water/Black-Lightning slash!
        slash_p = (t * 1.35) % 1.0
        sy = 1.0 + 0.05 * math.sin(phase * 2.0)
        sx = 1.0 - 0.04 * math.sin(phase * 2.0)
        dy = -34.0 * max(0.0, math.sin(phase))
        lean_x = 34.0 * math.sin(slash_p * math.pi)
        eye_mode = "cool_gold"
        mouth_mode = "smirk"
        glow_tint = True
        dx = -76.0

    w = base_w * sx
    h = base_h * sy
    cur_cx = cx + dx
    cur_bottom = bottom_y + dy

    if draw_shadow:
        lift_factor = max(0.35, 1.0 - abs(dy) / 260.0)
        shadow_rx = w * 0.43 * lift_factor
        shadow_alpha = int(42 * lift_factor)
        d.ellipse((cur_cx - shadow_rx, GROUND_Y - 20, cur_cx + shadow_rx, GROUND_Y + 20), fill=(15, 22, 38, shadow_alpha))

    # Background aura / VFX behind Rimuru
    if state == "action":
        # Demon Lord crackling branched Black Lightning!
        aura_r = 258 + 18 * math.sin(phase * 2)
        d.ellipse((cur_cx - aura_r, cur_bottom - h * 0.55 - aura_r * 0.72, cur_cx + aura_r, cur_bottom - h * 0.55 + aura_r * 0.72), outline=(146, 86, 255, 115), width=10)
        # Dynamic multi-kink jagged Black Lightning bolts switching side-to-side per frame
        f_jit = ((idx * 37) % 5) * 14 - 28
        draw_lightning_bolt(
            d,
            [
                (cur_cx - 340, cur_bottom - h * 1.15 + f_jit),
                (cur_cx - 255, cur_bottom - h * 0.85),
                (cur_cx - 310, cur_bottom - h * 0.58),
                (cur_cx - 210, cur_bottom - h * 0.30 - f_jit * 0.6),
                (cur_cx - 270, cur_bottom + 12),
            ],
            8.5,
        )
        draw_lightning_bolt(
            d,
            [
                (cur_cx + 335, cur_bottom - h * 1.10 - f_jit),
                (cur_cx + 245, cur_bottom - h * 0.82),
                (cur_cx + 315, cur_bottom - h * 0.52),
                (cur_cx + 215, cur_bottom - h * 0.25 + f_jit * 0.6),
                (cur_cx + 280, cur_bottom + 15),
            ],
            8.5,
        )
        # Small upper fork branches
        draw_lightning_bolt(d, [(cur_cx - 255, cur_bottom - h * 0.85), (cur_cx - 210, cur_bottom - h * 1.25)], 5.5)
        draw_lightning_bolt(d, [(cur_cx + 245, cur_bottom - h * 0.82), (cur_cx + 205, cur_bottom - h * 1.22)], 5.5)
    elif state == "special_predator" and predator_bite > 0.1:
        # Dark Predator / Beelzebuth swirling energy ring
        ring_r = 230 + 35 * predator_bite
        d.ellipse((cur_cx + 30 - ring_r, cur_bottom - h * 0.5 - ring_r * 0.65, cur_cx + 30 + ring_r, cur_bottom - h * 0.5 + ring_r * 0.65), fill=(48, 18, 92, int(90 * predator_bite)), outline=(146, 86, 255, int(200 * predator_bite)), width=12)
    elif state == "special_mask":
        # Floating Megiddo water-lens droplets + rays in orbit
        for k in range(4):
            ang = phase + k * (math.tau / 4)
            wx = cur_cx + math.cos(ang) * 265
            wy = (cur_bottom - h * 0.56) + math.sin(ang) * 145
            d.ellipse((wx - 22, wy - 22, wx + 22, wy + 22), fill=WATER_BRIGHT, outline=OUTLINE_COL, width=6)
            d.ellipse((wx - 10, wy - 12, wx, wy - 2), fill=HIGHLIGHT_COL)
            draw_sparkle(d, wx + 18, wy - 18, 18, GOLD_BRIGHT)

    body_buf = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    draw_rimuru_body(
        body_buf,
        cur_cx,
        cur_bottom,
        w,
        h,
        ol=10.5,
        lean_x=lean_x,
        jelly_hang=jelly_hang,
        flat_bottom=flat_bottom,
        eye_mode=eye_mode,
        mouth_mode=mouth_mode,
        face_dx=face_dx,
        face_dy=face_dy,
        wave_arm_angle=wave_arm,
        glow_tint=glow_tint,
        gloom_lines=gloom_lines,
        predator_bite=predator_bite,
    )

    if state == "action":
        draw_demon_lord_crown(body_buf, cur_cx, cur_bottom - h + 6, scale=1.06, tilt=tilt_deg * 0.4)

    if abs(tilt_deg) > 0.1:
        body_buf = body_buf.rotate(-tilt_deg, resample=Image.Resampling.BICUBIC, center=(cur_cx, cur_bottom - h * 0.5))

    canvas.alpha_composite(body_buf)

    # Foreground comic/skill accents
    fd = ImageDraw.Draw(canvas)
    if state == "sleep":
        # Comic inflating sleep bubble + Zzz!
        bub_r = 22 + 24 * (0.5 - 0.5 * math.cos(phase))
        bx = cur_cx + w * 0.10
        by = cur_bottom - h * 0.36
        fd.ellipse((bx - bub_r, by - bub_r, bx + bub_r, by + bub_r), fill=(214, 245, 255, 195), outline=OUTLINE_COL, width=6)
        fd.ellipse((bx - bub_r * 0.5, by - bub_r * 0.55, bx - bub_r * 0.15, by - bub_r * 0.2), fill=HIGHLIGHT_COL)
        z_drift = (idx % total) * 13.0
        draw_zzz(fd, cur_cx + w * 0.45, cur_bottom - h - 38 - z_drift, 38, (64, 178, 238, 230), 11)
        draw_zzz(fd, cur_cx + w * 0.62, cur_bottom - h - 98 - z_drift, 26, (64, 178, 238, 180), 8)
    elif state == "happy":
        draw_heart(fd, cur_cx + 215, cur_bottom - h - 65 - (idx % 4) * 14, 72, (244, 96, 146, 235))
        draw_sparkle(fd, cur_cx - 210, cur_bottom - h - 25 + math.sin(phase) * 14, 34, GOLD_BRIGHT)
        draw_sparkle(fd, cur_cx + 180, cur_bottom - h - 125 - math.cos(phase) * 12, 24, WATER_BRIGHT)
    elif state == "surprised":
        # Giant anime sweatdrop + comic sharp "!?" burst
        draw_sweatdrop(fd, cur_cx - 218, cur_bottom - h * 0.72, 28)
        # Spiky manga !
        bx, by = cur_cx + 215, cur_bottom - h - 25
        draw_capsule(fd, [(bx, by - 104), (bx - 4, by - 36)], 20, (240, 74, 88, 255))
        fd.ellipse((bx - 13, by - 13, bx + 13, by + 13), fill=(240, 74, 88, 255))
    elif state == "drag":
        # Flying panic sweatdrop beside Rimuru
        draw_sweatdrop(fd, cur_cx + 215, cur_bottom - h * 0.68 + math.sin(phase * 2) * 12, 24)
    elif state == "fall":
        # Upward wind speed streaks + sweatdrop
        for lx, ly_off in [(-215, 0), (220, 70), (-160, 140), (175, -40)]:
            vy_off = ((idx * 48 + ly_off) % 240) - 120
            draw_capsule(fd, [(cur_cx + lx, cur_bottom - h * 0.55 + vy_off), (cur_cx + lx, cur_bottom - h * 0.55 + vy_off - 74)], 8, (182, 236, 255, 205))
    elif state == "wave":
        draw_sparkle(fd, cur_cx + w * 0.75, cur_bottom - h * 0.92 + math.sin(phase * 2) * 16, 36, GOLD_BRIGHT)
    elif state == "action":
        draw_sparkle(fd, cur_cx - 245, cur_bottom - h - 115 + math.sin(phase) * 16, 34, GOLD_BRIGHT)
        draw_sparkle(fd, cur_cx + 245, cur_bottom - h - 105 - math.sin(phase) * 16, 28, GOLD_BRIGHT)
    elif state == "special_predator" and predator_bite <= 0.1:
        draw_sparkle(fd, cur_cx + 185, cur_bottom - h - 35, 32, GOLD_BRIGHT)
    elif state == "special_mask":
        mask_bob = math.sin(phase * 2) * 8
        draw_shizu_mask(canvas, cur_cx - w * 0.015, cur_bottom - h * 0.50 + mask_bob, scale=1.14)
    elif state == "special_katana":
        # Katana held cleanly to the right + sweeping cyan/purple slash crescent!
        slash_p = (t * 1.35) % 1.0
        kat_ang = -54.0 + slash_p * 112.0
        draw_tempest_katana(canvas, cur_cx + w * 0.62, cur_bottom - h * 0.38, kat_ang, scale=0.86)
        fd = ImageDraw.Draw(canvas)
        arc_x = cur_cx + 205 + slash_p * 170
        arc_y = cur_bottom - h * 0.54
        alpha_b = int(245 * math.sin(min(1.0, slash_p) * math.pi))
        if alpha_b > 15:
            blade_pts = quad_bezier((arc_x - 60, arc_y - 215), (arc_x + 160, arc_y), (arc_x - 60, arc_y + 215), steps=28)
            draw_capsule(fd, blade_pts, 42, (44, 172, 229, alpha_b))
            draw_capsule(fd, blade_pts, 22, (168, 242, 255, alpha_b))
            draw_capsule(fd, blade_pts[5:-5], 10, (254, 255, 255, alpha_b))
            trail_pts = quad_bezier((arc_x - 85, arc_y - 140), (arc_x + 80, arc_y), (arc_x - 85, arc_y + 140), steps=22)
            draw_capsule(fd, trail_pts[3:-3], 14, (146, 86, 255, int(alpha_b * 0.8)))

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
    ("special_predator", 11, 16, 18, True),
    ("special_mask", 12, 16, 16, True),
    ("special_katana", 13, 16, 20, True),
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
        "version": "1.1.0",
        "descriptionVi": "Slime Rimuru Tempest hệ ngầu hài: trườn 24 frame, vương miện Ma Vương + Hắc Lôi, Kẻ Săn Mồi, mặt nạ Shizu & Tempest Katana.",
        "descriptionEn": "Comically badass Rimuru Tempest slime: 24-frame glide, Demon Lord Crown & Black Lightning, Predator chomp, Shizu's Mask & Tempest Katana.",
        "renderHint": "smooth",
        "frameWidth": CELL,
        "frameHeight": CELL,
        "defaultScale": 0.65,
        "anchor": {"x": 0.5, "y": round(234 / 256, 4)},
        "preview": "preview.png",
        "animations": animations,
        "specials": [
            "action",
            "special_predator",
            "special_mask",
            "special_katana",
        ],
        "dialogues": {
            "vi": {
                "greet": [
                    "Tôi không phải slime xấu đâu nhé! Rimuru có mặt trên taskbar đây~",
                    "Liên minh Jura Tempest đã kết nối với màn hình của bạn rồi nè!"
                ],
                "click": [
                    "Bấm nhẹ thôi kẻo Đại Ma Vương bật Hắc Lôi bây giờ~",
                    "Có việc gì cần Đại Ma Vương Rimuru xử lý không?",
                    "Nhấn đúp thử xem tuyệt chiêu của slime nhé!"
                ],
                "pet": [
                    "Hừm~ Nể tình bạn xoa khéo nên tạm tha không nuốt con trỏ chuột đấy!",
                    "Đại Hiền Giả báo cáo: Độ thỏa mãn của slime đạt 100%!",
                    "Nữa đi nữa đi, sắp tan chảy thành pudding rồi~"
                ],
                "drag": [
                    "Này này! Ta là Đại Ma Vương chứ không phải bóng bóp xả stress đâu nhé!!",
                    "Thả xuống coi! Rơi là ta dùng Kẻ Săn Mồi nuốt chửng desktop giờ!",
                    "Á á chóng mặt quá, nhẹ tay thôi!!"
                ],
                "idle": [
                    "Hấp thụ xong hết đống bug giúp bạn rồi... à chắc thế~",
                    "Đang ngồi chill cực ngầu trên thanh taskbar đây.",
                    "Cẩn thận kẻo tôi dùng 'Kẻ Săn Mồi' nuốt luôn con trỏ chuột bây giờ!",
                    "Nạp thêm chút năng lượng rồi chiến tiếp deadline nhé!"
                ],
                "breakReminder": [
                    "Thông báo từ Đại Hiền Giả: Đã {minutes} phút tập trung! Đứng dậy vươn vai uống ngụm nước hồi mana ngay!"
                ]
            },
            "en": {
                "greet": [
                    "I'm not a bad slime, slurp! Rimuru reporting to your taskbar~",
                    "Jura Tempest desktop link established! Ready to vibe!"
                ],
                "click": [
                    "Easy there, or the Demon Lord triggers Black Lightning~",
                    "Need a Demon Lord slime to handle that task?",
                    "Double-click me for a Tempest signature skill!"
                ],
                "pet": [
                    "Notice from Great Sage: Head-pat efficiency at 100%!",
                    "Hmph... fine, I'll spare your cursor for now~"
                ],
                "drag": [
                    "Hey! I'm a Demon Lord, not a squishy stress ball!!",
                    "Whoa—put me down before I activate Predator!"
                ],
                "idle": [
                    "Just loafing with peak Demon Lord composure.",
                    "Might use Predator on your cursor if you leave it still too long~",
                    "Soft, smug, and 100% bug-free vibes."
                ],
                "breakReminder": [
                    "Great Sage notice: {minutes} min streak complete! Stretch out and sip water to restore mana!"
                ]
            }
        }
    }

    (pack_dir / "character.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Generated pack: rimuru-slime ({COLS * CELL}x{rows * CELL}, {rows} clips)")


if __name__ == "__main__":
    build_rimuru_pack()
