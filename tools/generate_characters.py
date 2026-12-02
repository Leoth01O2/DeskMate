"""Generates 4x-supersampled sprite sheets (256x256 per cell), character manifests,
and the multi-resolution DeskMate app.ico asset.

Characters generated:
  1. mochi-cat        - Cel-shaded calico desk cat
  2. byte-bot         - Sleek floating AI companion bot with expressive cyan LED visor
  3. shadow-stickman  - Expressive black stickman with soft light sticker rim for dark/light contrast
"""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Callable

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
CHARS_DIR = ROOT / "assets" / "characters"
APP_ICON_PATH = ROOT / "src" / "DeskMate.App" / "Assets" / "app.ico"

CELL = 256
SS = 4  # 4x supersampling -> 1024x1024 per frame, then Lanczos downsample to 256x256
HI = CELL * SS
GROUND_Y = 234 * SS
CENTER_X = 128 * SS

COLS = 16
ROWS = 11  # idle, walk, sit, sleep, happy, surprised, drag, fall, action, wave, climb


def quad_bezier(p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], steps: int = 18):
    pts = []
    for i in range(steps + 1):
        t = i / steps
        u = 1.0 - t
        x = u * u * p0[0] + 2 * u * t * p1[0] + t * t * p2[0]
        y = u * u * p0[1] + 2 * u * t * p1[1] + t * t * p2[1]
        pts.append((x, y))
    return pts


def draw_capsule_path(draw: ImageDraw.ImageDraw, pts: list[tuple[float, float]], width: float, color: tuple[int, int, int, int]):
    r = width / 2.0
    if len(pts) >= 2:
        draw.line(pts, fill=color, width=int(round(width)), joint="curve")
    for px, py in pts:
        draw.ellipse((px - r, py - r, px + r, py + r), fill=color)


def draw_outlined_capsule(
    draw: ImageDraw.ImageDraw,
    pts: list[tuple[float, float]],
    width: float,
    fill: tuple[int, int, int, int],
    outline: tuple[int, int, int, int],
    outline_px: float,
):
    draw_capsule_path(draw, pts, width + outline_px * 2, outline)
    draw_capsule_path(draw, pts, width, fill)


def draw_ground_shadow(draw: ImageDraw.ImageDraw, cx: float, cy: float, rx: float, ry: float, alpha: int = 46):
    draw.ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=(15, 22, 38, alpha))


def draw_ellipse_rot(img: Image.Image, center: tuple[float, float], rx: float, ry: float, angle_deg: float, fill, outline=None, outline_w: int = 0):
    pad = int(max(rx, ry) * 2 + outline_w + 16)
    tmp = Image.new("RGBA", (pad * 2, pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(tmp)
    if outline and outline_w > 0:
        d.ellipse((pad - rx - outline_w, pad - ry - outline_w, pad + rx + outline_w, pad + ry + outline_w), fill=outline)
    d.ellipse((pad - rx, pad - ry, pad + rx, pad + ry), fill=fill)
    rot = tmp.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=False)
    img.alpha_composite(rot, (int(round(center[0] - pad)), int(round(center[1] - pad))))


def draw_heart(draw: ImageDraw.ImageDraw, cx: float, cy: float, size: float, color: tuple[int, int, int, int]):
    r = size * 0.28
    draw.ellipse((cx - size * 0.45, cy - size * 0.35, cx - size * 0.45 + 2 * r, cy - size * 0.35 + 2 * r), fill=color)
    draw.ellipse((cx + size * 0.45 - 2 * r, cy - size * 0.35, cx + size * 0.45, cy - size * 0.35 + 2 * r), fill=color)
    draw.polygon(
        [
            (cx - size * 0.45, cy - size * 0.03),
            (cx + size * 0.45, cy - size * 0.03),
            (cx, cy + size * 0.52),
        ],
        fill=color,
    )


def draw_zzz(draw: ImageDraw.ImageDraw, x: float, y: float, s: float, color: tuple[int, int, int, int], w: int):
    pts = [(x, y), (x + s, y), (x, y + s), (x + s, y + s)]
    draw.line(pts, fill=color, width=w, joint="curve")


def draw_bang(draw: ImageDraw.ImageDraw, x: float, y: float, h: float, color: tuple[int, int, int, int]):
    w = max(8, int(h * 0.22))
    draw_capsule_path(draw, [(x, y - h), (x, y - h * 0.32)], w, color)
    r = w * 0.62
    draw.ellipse((x - r, y - r, x + r, y + r), fill=color)


def draw_sparkle(draw: ImageDraw.ImageDraw, cx: float, cy: float, r: float, color: tuple[int, int, int, int]):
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


# =============================================================================
# CHARACTER 1: MOCHI (Cel-shaded Calico Desk Cat)
# =============================================================================

MOCHI_OUTLINE = (54, 41, 44, 255)
MOCHI_CREAM = (255, 249, 240, 255)
MOCHI_SHADE = (241, 228, 214, 255)
MOCHI_CARAMEL = (242, 166, 98, 255)
MOCHI_DARK_PATCH = (88, 70, 74, 255)
MOCHI_EAR_PINK = (252, 186, 198, 255)
MOCHI_COLLAR = (224, 78, 92, 255)
MOCHI_BELL = (252, 206, 86, 255)


def render_mochi_frame(state: str, idx: int, total: int) -> Image.Image:
    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)
    t = idx / max(1, total)
    phase = t * math.tau
    ol = 13

    body_dx = 0.0
    body_dy = 0.0
    squash_x = 1.0
    squash_y = 1.0
    tail_wave = math.sin(phase) * 38.0
    ear_twitch = 0.0
    eye_mode = "open"
    mouth_mode = "smile"
    leg_l_ang = 0.0
    leg_r_ang = 0.0
    arm_l_y = 0.0
    arm_r_y = 0.0
    sitting = False
    sleeping = False
    floating = state in ("drag", "fall")
    tilt_deg = 0.0

    if state == "idle":
        breath = math.sin(phase)
        body_dy = -breath * 8
        squash_y = 1.0 + breath * 0.025
        squash_x = 1.0 - breath * 0.02
        if idx == total - 1:
            eye_mode = "blink"
        if idx == 2:
            ear_twitch = -8.0
    elif state == "walk":
        stride = math.sin(phase)
        lift = abs(math.cos(phase))
        body_dy = -lift * 26
        squash_y = 1.0 + (lift - 0.5) * 0.06
        squash_x = 1.0 - (lift - 0.5) * 0.05
        leg_l_ang = stride * 42
        leg_r_ang = -stride * 42
        arm_l_y = -stride * 22
        arm_r_y = stride * 22
        tail_wave = math.cos(phase) * 52
        tilt_deg = stride * 3.5
    elif state == "sit":
        sitting = True
        breath = math.sin(phase)
        body_dy = 22 - breath * 5
        tail_wave = math.sin(phase) * 26
        if idx == 2:
            eye_mode = "blink"
    elif state == "sleep":
        sleeping = True
        eye_mode = "sleep"
        breath = math.sin(phase)
        body_dy = 44 - breath * 6
        squash_x = 1.06 + breath * 0.02
        squash_y = 0.90 - breath * 0.02
    elif state == "happy":
        arc = math.sin(min(1.0, t) * math.pi)
        body_dy = -arc * 105
        squash_y = 1.0 + arc * 0.08
        squash_x = 1.0 - arc * 0.06
        eye_mode = "happy"
        mouth_mode = "open_happy"
        arm_l_y = -48 * arc
        arm_r_y = -48 * arc
        tail_wave = math.sin(phase * 2) * 55
    elif state == "surprised":
        pop = math.sin(min(1.0, t) * math.pi)
        body_dy = -pop * 62
        squash_y = 1.08
        squash_x = 0.93
        eye_mode = "wide"
        mouth_mode = "o"
        ear_twitch = -14
    elif state == "drag":
        swing = math.sin(phase)
        body_dy = -110 + math.cos(phase) * 14
        tilt_deg = swing * 10
        leg_l_ang = swing * 32
        leg_r_ang = -swing * 32
        arm_l_y = -28
        arm_r_y = -28
        eye_mode = "wide"
        mouth_mode = "o"
        tail_wave = swing * 60
    elif state == "fall":
        flail = math.sin(phase * 2)
        body_dy = -95
        squash_y = 1.08
        squash_x = 0.93
        arm_l_y = -58 + flail * 18
        arm_r_y = -58 - flail * 18
        leg_l_ang = 24
        leg_r_ang = -24
        eye_mode = "wide"
        mouth_mode = "o"
    elif state == "action":
        # Playful paw pounce & happy twirl
        hop = abs(math.sin(phase))
        body_dx = math.sin(phase) * 34
        body_dy = -hop * 86
        tilt_deg = math.sin(phase) * 14
        arm_l_y = -56 * hop
        arm_r_y = 10
        eye_mode = "happy" if idx % 2 == 0 else "open"
        mouth_mode = "open_happy"
        tail_wave = math.sin(phase * 2) * 62
    elif state == "wave":
        bob = math.sin(phase)
        body_dy = -abs(bob) * 14
        arm_r_y = -95 + math.sin(phase * 2) * 26
        eye_mode = "happy"
        mouth_mode = "open_happy"
        tail_wave = bob * 32
    elif state == "climb":
        # Facing RIGHT wall, alternating paw climbs upward
        scramble = math.sin(phase)
        body_dx = 34
        body_dy = -42 + math.sin(phase * 2) * 10
        tilt_deg = -14
        arm_l_y = -62 + scramble * 36
        arm_r_y = -62 - scramble * 36
        leg_l_ang = -18 + scramble * 28
        leg_r_ang = -18 - scramble * 28
        tail_wave = math.cos(phase) * 38

    if not floating and state != "climb":
        shadow_rx = 165 if sleeping else (142 if sitting else 132)
        draw_ground_shadow(d, CENTER_X + body_dx, GROUND_Y, shadow_rx, 26, 48)

    # Draw character onto centered local sprite buffer so tilt rotation stays clean
    char = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    cd = ImageDraw.Draw(char)

    cx = CENTER_X + body_dx
    cy = (GROUND_Y - 190) + body_dy

    if sleeping:
        # Curled loaf pose
        tail_pts = quad_bezier((cx - 115, cy + 50), (cx - 185, cy + 5), (cx - 125, cy - 35))
        draw_outlined_capsule(cd, tail_pts, 46, MOCHI_CARAMEL, MOCHI_OUTLINE, ol)

        rx, ry = 152 * squash_x, 108 * squash_y
        cd.ellipse((cx - rx - ol, cy - ry - ol + 25, cx + rx + ol, cy + ry + ol + 25), fill=MOCHI_OUTLINE)
        cd.ellipse((cx - rx, cy - ry + 25, cx + rx, cy + ry + 25), fill=MOCHI_CREAM)
        # Calico patch
        cd.pieslice((cx - rx + 10, cy - ry + 25, cx + rx - 10, cy + ry + 25), 210, 315, fill=MOCHI_CARAMEL)
        cd.pieslice((cx - rx + 25, cy - ry + 35, cx + rx - 5, cy + ry + 25), 295, 355, fill=MOCHI_DARK_PATCH)

        # Head tucked gently forward-right
        hx, hy = cx + 48, cy - 10
        for ex, ang, patch in [(hx - 62, -24, MOCHI_DARK_PATCH), (hx + 52, 22, MOCHI_CARAMEL)]:
            pts = [(ex - 26, hy - 40), (ex + ang * 0.4, hy - 110), (ex + 26, hy - 40)]
            cd.polygon(pts, fill=patch, outline=MOCHI_OUTLINE)
            draw_capsule_path(cd, [pts[0], pts[1], pts[2], pts[0]], ol * 1.7, MOCHI_OUTLINE)
            cd.polygon(pts, fill=patch)

        cd.ellipse((hx - 102 - ol, hy - 84 - ol, hx + 102 + ol, hy + 84 + ol), fill=MOCHI_OUTLINE)
        cd.ellipse((hx - 102, hy - 84, hx + 102, hy + 84), fill=MOCHI_CREAM)
        # Closed sleepy eyes
        for side in (-1, 1):
            ex = hx + side * 40
            draw_capsule_path(cd, quad_bezier((ex - 22, hy + 4), (ex, hy + 18), (ex + 22, hy + 4)), 10, MOCHI_OUTLINE)
        # Tiny rosy cheeks & nose
        cd.ellipse((hx - 74, hy + 18, hx - 42, hy + 38), fill=MOCHI_EAR_PINK)
        cd.ellipse((hx + 42, hy + 18, hx + 74, hy + 38), fill=MOCHI_EAR_PINK)
        cd.polygon([(hx - 9, hy + 14), (hx + 9, hy + 14), (hx, hy + 24)], fill=(238, 128, 146, 255))

        # Floating Zzz
        z_drift = (idx % total) * 14
        draw_zzz(cd, hx + 115, hy - 105 - z_drift, 32, (112, 136, 198, 230), 9)
        draw_zzz(cd, hx + 155, hy - 148 - z_drift, 22, (112, 136, 198, 180), 7)
    else:
        # Tail behind body
        tail_start = (cx - 72, cy + 72)
        tail_ctrl = (cx - 175, cy + 50 - tail_wave * 0.6)
        tail_tip = (cx - 155, cy - 28 - tail_wave)
        tail_pts = quad_bezier(tail_start, tail_ctrl, tail_tip)
        draw_outlined_capsule(cd, tail_pts, 40, MOCHI_CARAMEL, MOCHI_OUTLINE, ol)
        # Cream tail tip accent
        cd.ellipse((tail_tip[0] - 18, tail_tip[1] - 18, tail_tip[0] + 18, tail_tip[1] + 18), fill=MOCHI_CREAM)

        # Back legs
        leg_base_y = cy + 102
        for side, ang in [(-1, leg_l_ang), (1, leg_r_ang)]:
            lx = cx + side * 46
            if sitting:
                foot_pts = [(lx, leg_base_y - 10), (lx + side * 34, leg_base_y + 42)]
            else:
                rad = math.radians(ang)
                foot_pts = [(lx, leg_base_y - 12), (lx + math.sin(rad) * 58, leg_base_y + math.cos(rad) * 54)]
            draw_outlined_capsule(cd, foot_pts, 44, MOCHI_CREAM, MOCHI_OUTLINE, ol)

        # Torso (plump rounded bean)
        bw = 104 * squash_x
        bh = 104 * squash_y
        cd.ellipse((cx - bw - ol, cy - bh + 22 - ol, cx + bw + ol, cy + bh + 22 + ol), fill=MOCHI_OUTLINE)
        cd.ellipse((cx - bw, cy - bh + 22, cx + bw, cy + bh + 22), fill=MOCHI_CREAM)
        # Subtle belly shade & clipped calico hip patch (zero edge fringe)
        torso_mask = Image.new("L", (HI, HI), 0)
        ImageDraw.Draw(torso_mask).ellipse((cx - bw, cy - bh + 22, cx + bw, cy + bh + 22), fill=255)
        torso_overlay = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        td = ImageDraw.Draw(torso_overlay)
        td.ellipse((cx - bw * 0.68, cy - bh * 0.25 + 22, cx + bw * 0.68, cy + bh * 0.92 + 22), fill=MOCHI_SHADE)
        td.ellipse((cx - bw * 1.15, cy - bh * 0.55 + 22, cx - bw * 0.08, cy + bh * 0.55 + 22), fill=MOCHI_DARK_PATCH)
        torso_overlay.putalpha(ImageChops.darker(torso_overlay.getchannel("A"), torso_mask))
        char.alpha_composite(torso_overlay)

        # Collar & golden bell
        draw_capsule_path(cd, quad_bezier((cx - 68, cy - 52), (cx, cy - 30), (cx + 68, cy - 52)), 24, MOCHI_OUTLINE)
        draw_capsule_path(cd, quad_bezier((cx - 64, cy - 52), (cx, cy - 30), (cx + 64, cy - 52)), 14, MOCHI_COLLAR)
        cd.ellipse((cx - 18 - 6, cy - 34 - 6, cx + 18 + 6, cy + 2 + 6), fill=MOCHI_OUTLINE)
        cd.ellipse((cx - 18, cy - 34, cx + 18, cy + 2), fill=MOCHI_BELL)

        # Front paws
        arm_left_end = (cx - 86, cy + 36 + arm_l_y)
        arm_right_end = (cx + 98, cy + 36 + arm_r_y) if state != "wave" else (cx + 128, cy - 60 + (arm_r_y + 95))
        draw_outlined_capsule(cd, [(cx - 58, cy - 18), arm_left_end], 36, MOCHI_CREAM, MOCHI_OUTLINE, ol)
        draw_outlined_capsule(cd, [(cx + 58, cy - 18), arm_right_end], 36, MOCHI_CREAM, MOCHI_OUTLINE, ol)

        # Head
        hx, hy = cx + 6, cy - 120
        hrx, hry = 122 * squash_x, 102 * squash_y

        # Cat Ears (with calico colors + pink inner ear)
        for side, patch in [(-1, MOCHI_DARK_PATCH), (1, MOCHI_CARAMEL)]:
            ex = hx + side * 74
            tip = (ex + side * (22 + ear_twitch), hy - 122)
            base_out = (ex + side * 42, hy - 34)
            base_in = (ex - side * 22, hy - 68)
            pts = [base_in, tip, base_out]
            draw_capsule_path(cd, [base_in, tip, base_out, base_in], ol * 1.9, MOCHI_OUTLINE)
            cd.polygon(pts, fill=patch)
            inner_pts = [
                (base_in[0] + side * 12, base_in[1] + 8),
                (tip[0] - side * 4, tip[1] + 24),
                (base_out[0] - side * 14, base_out[1] - 4),
            ]
            cd.polygon(inner_pts, fill=MOCHI_EAR_PINK)

        # Head base + forehead calico patches
        cd.ellipse((hx - hrx - ol, hy - hry - ol, hx + hrx + ol, hy + hry + ol), fill=MOCHI_OUTLINE)
        cd.ellipse((hx - hrx, hy - hry, hx + hrx, hy + hry), fill=MOCHI_CREAM)

        # Clipped forehead calico patches (alpha-clipped cleanly)
        head_mask = Image.new("L", (HI, HI), 0)
        ImageDraw.Draw(head_mask).ellipse((hx - hrx, hy - hry, hx + hrx, hy + hry), fill=255)
        patch_layer = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        pd = ImageDraw.Draw(patch_layer)
        pd.ellipse((hx - 135, hy - 140, hx - 4, hy - 18), fill=MOCHI_DARK_PATCH)
        pd.ellipse((hx + 12, hy - 135, hx + 140, hy - 28), fill=MOCHI_CARAMEL)
        patch_layer.putalpha(ImageChops.darker(patch_layer.getchannel("A"), head_mask))
        char.alpha_composite(patch_layer)

        # Cheeks
        cd.ellipse((hx - 90, hy + 18, hx - 54, hy + 42), fill=MOCHI_EAR_PINK)
        cd.ellipse((hx + 54, hy + 18, hx + 90, hy + 42), fill=MOCHI_EAR_PINK)

        # Eyes
        for side in (-1, 1):
            ex = hx + side * 44
            ey = hy + 2
            if eye_mode == "blink":
                draw_capsule_path(cd, [(ex - 20, ey), (ex + 20, ey)], 10, MOCHI_OUTLINE)
            elif eye_mode == "happy":
                draw_capsule_path(cd, quad_bezier((ex - 20, ey + 8), (ex, ey - 20), (ex + 20, ey + 8)), 10, MOCHI_OUTLINE)
            elif eye_mode == "wide":
                cd.ellipse((ex - 22, ey - 26, ex + 22, ey + 26), fill=(255, 255, 255, 255), outline=MOCHI_OUTLINE, width=9)
                cd.ellipse((ex - 11, ey - 11, ex + 11, ey + 11), fill=MOCHI_OUTLINE)
                cd.ellipse((ex - 7, ey - 10, ex - 1, ey - 4), fill=(255, 255, 255, 255))
            else:
                cd.ellipse((ex - 18, ey - 22, ex + 18, ey + 22), fill=MOCHI_OUTLINE)
                cd.ellipse((ex - 10, ey - 16, ex + 2, ey - 4), fill=(255, 255, 255, 255))
                cd.ellipse((ex + 3, ey + 4, ex + 10, ey + 11), fill=(255, 255, 255, 220))

        # Nose & cat ":3" mouth
        cd.polygon([(hx - 9, hy + 18), (hx + 9, hy + 18), (hx, hy + 28)], fill=(238, 128, 146, 255))
        if mouth_mode == "o":
            cd.ellipse((hx - 12, hy + 34, hx + 12, hy + 56), fill=(224, 96, 114, 255), outline=MOCHI_OUTLINE, width=7)
        elif mouth_mode == "open_happy":
            cd.pieslice((hx - 24, hy + 22, hx + 24, hy + 62), 0, 180, fill=(235, 108, 122, 255))
            draw_capsule_path(cd, quad_bezier((hx - 24, hy + 34), (hx - 10, hy + 46), (hx, hy + 30)), 8, MOCHI_OUTLINE)
            draw_capsule_path(cd, quad_bezier((hx, hy + 30), (hx + 10, hy + 46), (hx + 24, hy + 34)), 8, MOCHI_OUTLINE)
        else:
            draw_capsule_path(cd, quad_bezier((hx - 22, hy + 34), (hx - 10, hy + 46), (hx, hy + 30)), 8, MOCHI_OUTLINE)
            draw_capsule_path(cd, quad_bezier((hx, hy + 30), (hx + 10, hy + 46), (hx + 22, hy + 34)), 8, MOCHI_OUTLINE)

        # Whiskers
        for side in (-1, 1):
            wx0 = hx + side * 78
            wx1 = hx + side * 124
            draw_capsule_path(cd, [(wx0, hy + 12), (wx1, hy + 4)], 6, MOCHI_OUTLINE)
            draw_capsule_path(cd, [(wx0, hy + 28), (wx1, hy + 32)], 6, MOCHI_OUTLINE)

    if abs(tilt_deg) > 0.1:
        char = char.rotate(-tilt_deg, resample=Image.Resampling.BICUBIC, center=(cx, cy))

    canvas.alpha_composite(char)

    # Floating emotion accents
    ed = ImageDraw.Draw(canvas)
    if state == "happy":
        draw_heart(ed, cx + 145, cy - 230 - (idx % 3) * 18, 66, (244, 88, 126, 235))
        draw_sparkle(ed, cx - 155, cy - 210, 28, (255, 208, 72, 240))
    elif state == "surprised":
        draw_bang(ed, cx + 138, cy - 205, 86, (238, 74, 82, 255))
    elif state == "wave":
        draw_sparkle(ed, cx + 165, cy - 185 + math.sin(phase) * 12, 32, (88, 184, 255, 240))

    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


# =============================================================================
# CHARACTER 2: BYTE (Sleek AI Companion Bot with Glowing Cyan LED Visor)
# =============================================================================

BYTE_OUTLINE = (32, 42, 60, 255)
BYTE_SHELL = (242, 246, 252, 255)
BYTE_SHELL_SHADE = (206, 218, 234, 255)
BYTE_VISOR = (22, 29, 44, 255)
BYTE_CYAN = (56, 228, 255, 255)
BYTE_CYAN_GLOW = (56, 228, 255, 95)
BYTE_ACCENT = (86, 134, 255, 255)


def render_byte_frame(state: str, idx: int, total: int) -> Image.Image:
    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)
    t = idx / max(1, total)
    phase = t * math.tau
    ol = 12

    hover_y = math.sin(phase) * 16
    tilt_deg = 0.0
    dx = 0.0
    led_mode = "normal"
    thruster_power = 1.0
    arm_l_ang = 0.0
    arm_r_ang = 0.0
    ring_spin = 0.0

    if state == "idle":
        hover_y = math.sin(phase) * 14
        if idx == total - 1:
            led_mode = "blink"
    elif state == "walk":
        tilt_deg = 12.0
        hover_y = math.sin(phase * 2) * 12
        thruster_power = 1.35
        arm_l_ang = -25 + math.sin(phase) * 12
        arm_r_ang = -25 - math.sin(phase) * 12
    elif state == "sit":
        hover_y = 48 + math.sin(phase) * 5
        thruster_power = 0.45
        if idx == 2:
            led_mode = "blink"
    elif state == "sleep":
        hover_y = 66 + math.sin(phase) * 4
        thruster_power = 0.2
        led_mode = "sleep"
    elif state == "happy":
        arc = math.sin(min(1.0, t) * math.pi)
        hover_y = -arc * 88
        led_mode = "happy"
        arm_l_ang = 48 * arc
        arm_r_ang = -48 * arc
        thruster_power = 1.6
    elif state == "surprised":
        hover_y = -48 * math.sin(min(1.0, t) * math.pi)
        led_mode = "surprised"
        tilt_deg = -8
    elif state == "drag":
        swing = math.sin(phase)
        hover_y = -90
        tilt_deg = swing * 16
        led_mode = "surprised"
        arm_l_ang = 52
        arm_r_ang = -52
        thruster_power = 1.5
    elif state == "fall":
        hover_y = -70
        tilt_deg = math.sin(phase * 2) * 12
        led_mode = "surprised"
        arm_l_ang = 68
        arm_r_ang = -68
        thruster_power = 0.3
    elif state == "action":
        # 360-ish pulse + hologram scan wave
        hover_y = -42 - abs(math.sin(phase)) * 44
        tilt_deg = math.sin(phase) * 18
        ring_spin = t
        led_mode = "happy"
        thruster_power = 1.7
    elif state == "wave":
        hover_y = -18 + math.sin(phase) * 12
        led_mode = "happy"
        arm_r_ang = -115 + math.sin(phase * 2) * 28
    elif state == "climb":
        # Tilted into the RIGHT wall climbing with upward thruster pulses
        dx = 30
        hover_y = -48 + math.sin(phase * 2) * 12
        tilt_deg = 22
        arm_l_ang = -45 + math.sin(phase) * 24
        arm_r_ang = -45 - math.sin(phase) * 24
        thruster_power = 1.5

    if state not in ("drag", "fall", "climb"):
        draw_ground_shadow(d, CENTER_X + dx, GROUND_Y, 118, 22, 42)

    bot = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    bd = ImageDraw.Draw(bot)
    cx = CENTER_X + dx
    cy = (GROUND_Y - 210) + hover_y

    # Thruster glow cone beneath rounded base
    if thruster_power > 0.25:
        flame_h = 68 * thruster_power + math.sin(phase * 3) * 12
        bd.polygon(
            [(cx - 46, cy + 112), (cx + 46, cy + 112), (cx, cy + 112 + flame_h)],
            fill=(56, 228, 255, 130),
        )
        bd.polygon(
            [(cx - 24, cy + 112), (cx + 24, cy + 112), (cx, cy + 112 + flame_h * 0.65)],
            fill=(210, 250, 255, 220),
        )

    # Floating mini arms
    for side, ang in [(-1, arm_l_ang), (1, arm_r_ang)]:
        ax = cx + side * 145
        ay = cy + 28
        if side == 1 and state == "wave":
            ay = cy - 45 + math.sin(phase * 2) * 22
            ax = cx + 160
        draw_ellipse_rot(bot, (ax, ay), 26, 46, ang, BYTE_SHELL, BYTE_OUTLINE, ol)
        bd.ellipse((ax - 12, ay - 12, ax + 12, ay + 12), fill=BYTE_ACCENT)

    # Antenna on top
    ant_tip = (cx + math.sin(phase) * 10, cy - 215)
    draw_outlined_capsule(bd, [(cx, cy - 128), ant_tip], 14, BYTE_SHELL_SHADE, BYTE_OUTLINE, ol)
    bd.ellipse((ant_tip[0] - 24 - ol, ant_tip[1] - 24 - ol, ant_tip[0] + 24 + ol, ant_tip[1] + 24 + ol), fill=BYTE_OUTLINE)
    bd.ellipse((ant_tip[0] - 24, ant_tip[1] - 24, ant_tip[0] + 24, ant_tip[1] + 24), fill=BYTE_CYAN)

    # Sleek Egg/Pod Chassis
    rx, ry = 132, 146
    bd.ellipse((cx - rx - ol, cy - ry - ol, cx + rx + ol, cy + ry + ol), fill=BYTE_OUTLINE)
    bd.ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=BYTE_SHELL)
    # Bottom metallic shading crescent
    bd.pieslice((cx - rx, cy - ry, cx + rx, cy + ry), 20, 160, fill=BYTE_SHELL_SHADE)
    # Top glossy highlight
    bd.ellipse((cx - 72, cy - ry + 18, cx + 28, cy - ry + 54), fill=(255, 255, 255, 220))

    # Side ear pods
    for side in (-1, 1):
        ex = cx + side * 132
        bd.rounded_rectangle((ex - 20 - ol, cy - 58 - ol, ex + 20 + ol, cy + 12 + ol), radius=18, fill=BYTE_OUTLINE)
        bd.rounded_rectangle((ex - 20, cy - 58, ex + 20, cy + 12), radius=14, fill=BYTE_ACCENT)

    # Dark Visor Face Screen
    vrx, vry = 98, 72
    vy = cy - 26
    bd.rounded_rectangle((cx - vrx - 8, vy - vry - 8, cx + vrx + 8, vy + vry + 8), radius=54, fill=BYTE_OUTLINE)
    bd.rounded_rectangle((cx - vrx, vy - vry, cx + vrx, vy + vry), radius=48, fill=BYTE_VISOR)

    # Cyan LED Eyes inside Visor
    for side in (-1, 1):
        ex = cx + side * 40
        ey = vy - 2
        if led_mode == "blink":
            draw_capsule_path(bd, [(ex - 22, ey), (ex + 22, ey)], 10, BYTE_CYAN)
        elif led_mode == "sleep":
            draw_capsule_path(bd, quad_bezier((ex - 20, ey + 4), (ex, ey + 18), (ex + 20, ey + 4)), 9, (92, 168, 200, 210))
        elif led_mode == "happy":
            draw_capsule_path(bd, quad_bezier((ex - 22, ey + 10), (ex, ey - 20), (ex + 22, ey + 10)), 14, BYTE_CYAN_GLOW)
            draw_capsule_path(bd, quad_bezier((ex - 22, ey + 10), (ex, ey - 20), (ex + 22, ey + 10)), 9, BYTE_CYAN)
        elif led_mode == "surprised":
            bd.ellipse((ex - 22, ey - 22, ex + 22, ey + 22), outline=BYTE_CYAN, width=10)
            bd.ellipse((ex - 6, ey - 6, ex + 6, ey + 6), fill=BYTE_CYAN)
        else:
            bd.rounded_rectangle((ex - 20, ey - 26, ex + 20, ey + 26), radius=16, fill=BYTE_CYAN_GLOW)
            bd.rounded_rectangle((ex - 14, ey - 20, ex + 14, ey + 20), radius=12, fill=BYTE_CYAN)

    # LED Smile / Chest Core
    if led_mode == "happy":
        draw_capsule_path(bd, quad_bezier((cx - 22, vy + 30), (cx, vy + 46), (cx + 22, vy + 30)), 8, BYTE_CYAN)
    elif led_mode == "surprised":
        bd.ellipse((cx - 10, vy + 28, cx + 10, vy + 48), outline=BYTE_CYAN, width=6)

    # Chest status core
    bd.ellipse((cx - 18, cy + 78, cx + 18, cy + 114), fill=BYTE_OUTLINE)
    bd.ellipse((cx - 11, cy + 85, cx + 11, cy + 107), fill=BYTE_CYAN if led_mode != "sleep" else BYTE_ACCENT)

    if abs(tilt_deg) > 0.1:
        bot = bot.rotate(-tilt_deg, resample=Image.Resampling.BICUBIC, center=(cx, cy))

    canvas.alpha_composite(bot)

    ed = ImageDraw.Draw(canvas)
    if state == "action":
        ring_r = 165 + math.sin(ring_spin * math.pi) * 28
        ed.ellipse((cx - ring_r, cy - ring_r * 0.35 + 45, cx + ring_r, cy + ring_r * 0.35 + 45), outline=(56, 228, 255, 190), width=10)
    elif state == "sleep":
        z_drift = (idx % total) * 14
        draw_zzz(ed, cx + 125, cy - 140 - z_drift, 30, (86, 200, 255, 220), 9)
    elif state == "surprised":
        draw_bang(ed, cx + 135, cy - 165, 86, (255, 196, 54, 255))
    elif state == "happy":
        draw_sparkle(ed, cx - 150, cy - 150, 30, BYTE_CYAN)
        draw_sparkle(ed, cx + 150, cy - 170, 26, (255, 220, 90, 240))

    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


# =============================================================================
# CHARACTER 3: SHADOW (Stylized Ink-Sketch Stickman with Card Magic & Calligraphy Brush)
# =============================================================================

INK_BLACK = (20, 22, 28, 255)
INK_BASE = (214, 218, 226, 255)
INK_SHADE = (138, 145, 160, 255)
INK_WISP = (24, 26, 34, 235)
BRUSH_WOOD = (156, 74, 34, 255)
BRUSH_WOOD_DARK = (104, 46, 20, 255)
BRUSH_GOLD = (236, 184, 48, 255)
CARD_WHITE = (250, 248, 242, 255)
CARD_RED = (214, 52, 68, 255)
STICK_RIM = (250, 252, 255, 235)


def apply_sticker_rim(fg: Image.Image, rim_radius_px: int = 8) -> Image.Image:
    """Adds a uniform soft off-white sticker rim so both ink outlines and shaded fills pop on dark/light themes."""
    alpha = fg.getchannel("A")
    dilated = alpha.filter(ImageFilter.MaxFilter(rim_radius_px * 2 + 1))
    rim = Image.new("RGBA", fg.size, (STICK_RIM[0], STICK_RIM[1], STICK_RIM[2], 0))
    rim_alpha = dilated.point(lambda a: int(a * (STICK_RIM[3] / 255.0)))
    rim.putalpha(rim_alpha)
    rim.alpha_composite(fg)
    return rim


def _perp(p0: tuple[float, float], p1: tuple[float, float]) -> tuple[float, float]:
    dx, dy = p1[0] - p0[0], p1[1] - p0[1]
    length = math.hypot(dx, dy) or 1.0
    return (-dy / length, dx / length)


def draw_ink_seg_outline(
    draw: ImageDraw.ImageDraw,
    p0: tuple[float, float],
    p1: tuple[float, float],
    r0: float,
    r1: float,
    ol: float = 9.5,
):
    nx, ny = _perp(p0, p1)
    outer_poly = [
        (p0[0] + nx * (r0 + ol), p0[1] + ny * (r0 + ol)),
        (p1[0] + nx * (r1 + ol), p1[1] + ny * (r1 + ol)),
        (p1[0] - nx * (r1 + ol), p1[1] - ny * (r1 + ol)),
        (p0[0] - nx * (r0 + ol), p0[1] - ny * (r0 + ol)),
    ]
    draw.polygon(outer_poly, fill=INK_BLACK)
    draw.ellipse((p0[0] - r0 - ol, p0[1] - r0 - ol, p0[0] + r0 + ol, p0[1] + r0 + ol), fill=INK_BLACK)
    draw.ellipse((p1[0] - r1 - ol, p1[1] - r1 - ol, p1[0] + r1 + ol, p1[1] + r1 + ol), fill=INK_BLACK)


def draw_ink_seg_fill(
    draw: ImageDraw.ImageDraw,
    p0: tuple[float, float],
    p1: tuple[float, float],
    r0: float,
    r1: float,
    shade_side: int = 1,
):
    nx, ny = _perp(p0, p1)
    inner_poly = [
        (p0[0] + nx * r0, p0[1] + ny * r0),
        (p1[0] + nx * r1, p1[1] + ny * r1),
        (p1[0] - nx * r1, p1[1] - ny * r1),
        (p0[0] - nx * r0, p0[1] - ny * r0),
    ]
    draw.polygon(inner_poly, fill=INK_BASE)
    draw.ellipse((p0[0] - r0, p0[1] - r0, p0[0] + r0, p0[1] + r0), fill=INK_BASE)
    draw.ellipse((p1[0] - r1, p1[1] - r1, p1[0] + r1, p1[1] + r1), fill=INK_BASE)

    s = float(shade_side)
    shade_poly = [
        (p0[0] + nx * (r0 * 0.08 * s), p0[1] + ny * (r0 * 0.08 * s)),
        (p1[0] + nx * (r1 * 0.08 * s), p1[1] + ny * (r1 * 0.08 * s)),
        (p1[0] + nx * (r1 * s), p1[1] + ny * (r1 * s)),
        (p0[0] + nx * (r0 * s), p0[1] + ny * (r0 * s)),
    ]
    draw.polygon(shade_poly, fill=INK_SHADE)


def draw_ink_hand_outline(draw: ImageDraw.ImageDraw, wrist: tuple[float, float], dir_angle_deg: float, spread: bool, scale: float = 1.0):
    rad = math.radians(dir_angle_deg)
    if not spread:
        r = 14 * scale
        draw.ellipse((wrist[0] - r - 8, wrist[1] - r - 8, wrist[0] + r + 8, wrist[1] + r + 8), fill=INK_BLACK)
        return

    palm_x = wrist[0] + math.cos(rad) * 14 * scale
    palm_y = wrist[1] + math.sin(rad) * 14 * scale
    pr = 13 * scale
    draw.ellipse((palm_x - pr - 8, palm_y - pr - 8, palm_x + pr + 8, palm_y + pr + 8), fill=INK_BLACK)
    for fa, fl in zip((-48, -18, 12, 42), (26, 34, 32, 24)):
        a = rad + math.radians(fa)
        tip = (palm_x + math.cos(a) * fl * scale, palm_y + math.sin(a) * fl * scale)
        draw_capsule_path(draw, [(palm_x, palm_y), tip], 16 * scale, INK_BLACK)


def draw_ink_hand_fill(draw: ImageDraw.ImageDraw, wrist: tuple[float, float], dir_angle_deg: float, spread: bool, scale: float = 1.0):
    rad = math.radians(dir_angle_deg)
    if not spread:
        r = 14 * scale
        draw.ellipse((wrist[0] - r, wrist[1] - r, wrist[0] + r, wrist[1] + r), fill=INK_BASE)
        return

    palm_x = wrist[0] + math.cos(rad) * 14 * scale
    palm_y = wrist[1] + math.sin(rad) * 14 * scale
    pr = 13 * scale
    draw.ellipse((palm_x - pr, palm_y - pr, palm_x + pr, palm_y + pr), fill=INK_BASE)
    for fa, fl in zip((-48, -18, 12, 42), (26, 34, 32, 24)):
        a = rad + math.radians(fa)
        tip = (palm_x + math.cos(a) * fl * scale, palm_y + math.sin(a) * fl * scale)
        draw_capsule_path(draw, [(palm_x, palm_y), tip], 6.8 * scale, INK_BASE)


def draw_playing_card(img: Image.Image, cx: float, cy: float, angle_deg: float, suit: str, scale: float = 1.0):
    """Draws a tilted playing card (spade, heart, diamond, club) with ink border and drop shade."""
    cw, ch = int(68 * scale), int(94 * scale)
    pad = 24
    card_buf = Image.new("RGBA", (cw + pad * 2, ch + pad * 2), (0, 0, 0, 0))
    d = ImageDraw.Draw(card_buf)
    x0, y0, x1, y1 = pad, pad, pad + cw, pad + ch

    # Ink shadow behind card
    d.rounded_rectangle((x0 + 6, y0 + 7, x1 + 6, y1 + 7), radius=10, fill=(18, 20, 26, 110))
    d.rounded_rectangle((x0 - 6, y0 - 6, x1 + 6, y1 + 6), radius=11, fill=INK_BLACK)
    d.rounded_rectangle((x0, y0, x1, y1), radius=7, fill=CARD_WHITE)

    scx, scy = (x0 + x1) / 2, (y0 + y1) / 2
    color = CARD_RED if suit in ("heart", "diamond") else INK_BLACK
    sz = 18 * scale
    if suit == "diamond":
        d.polygon([(scx, scy - sz), (scx + sz * 0.78, scy), (scx, scy + sz), (scx - sz * 0.78, scy)], fill=color)
    elif suit == "heart":
        draw_heart(d, scx, scy, sz * 1.9, color)
    elif suit == "spade":
        d.polygon([(scx, scy - sz), (scx + sz * 0.8, scy + sz * 0.25), (scx - sz * 0.8, scy + sz * 0.25)], fill=color)
        d.ellipse((scx - sz * 0.78, scy - sz * 0.1, scx, scy + sz * 0.65), fill=color)
        d.ellipse((scx, scy - sz * 0.1, scx + sz * 0.78, scy + sz * 0.65), fill=color)
        d.polygon([(scx - 4 * scale, scy + sz * 0.35), (scx + 4 * scale, scy + sz * 0.35), (scx + 7 * scale, scy + sz * 0.95), (scx - 7 * scale, scy + sz * 0.95)], fill=color)
    else:
        r = sz * 0.44
        d.ellipse((scx - r, scy - sz * 0.9, scx + r, scy - sz * 0.9 + 2 * r), fill=color)
        d.ellipse((scx - sz * 0.82, scy - r * 0.4, scx - sz * 0.82 + 2 * r, scy + r * 1.6), fill=color)
        d.ellipse((scx + sz * 0.82 - 2 * r, scy - r * 0.4, scx + sz * 0.82, scy + r * 1.6), fill=color)
        d.polygon([(scx - 4 * scale, scy + sz * 0.2), (scx + 4 * scale, scy + sz * 0.2), (scx + 7 * scale, scy + sz * 0.95), (scx - 7 * scale, scy + sz * 0.95)], fill=color)

    rot = card_buf.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=True)
    img.alpha_composite(rot, (int(round(cx - rot.width / 2)), int(round(cy - rot.height / 2))))


def draw_ink_wisp(draw: ImageDraw.ImageDraw, pts: list[tuple[float, float]], widths: list[float]):
    n = max(1, len(pts) - 1)
    w_start, w_mid, w_end = widths[0], widths[len(widths) // 2], widths[-1]
    for i in range(n):
        t = i / n
        w = (1 - t) * (1 - t) * w_start + 2 * (1 - t) * t * w_mid + t * t * w_end
        draw_capsule_path(draw, [pts[i], pts[i + 1]], w, INK_WISP)


def draw_giant_brush(img: Image.Image, grip: tuple[float, float], angle_deg: float):
    """Draws the giant calligraphy brush with wood handle, gold collar, and ink-loaded bristles."""
    bw, bh = 520, 170
    buf = Image.new("RGBA", (bw, bh), (0, 0, 0, 0))
    d = ImageDraw.Draw(buf)
    cy = bh // 2

    # Tapered wooden handle (left to ferrule)
    draw_capsule_path(d, [(32, cy), (345, cy)], 40, INK_BLACK)
    d.polygon([(36, cy - 8), (342, cy - 15), (342, cy + 15), (36, cy + 8)], fill=BRUSH_WOOD)
    d.polygon([(36, cy + 1), (342, cy + 2), (342, cy + 14), (36, cy + 8)], fill=BRUSH_WOOD_DARK)

    # Gold ferrule collar
    d.rounded_rectangle((334, cy - 24, 376, cy + 24), radius=8, fill=INK_BLACK)
    d.rounded_rectangle((340, cy - 18, 370, cy + 18), radius=5, fill=BRUSH_GOLD)

    # Fluffy ink-dipped bristles + trailing ink splash
    bristle_pts = [(370, cy - 22), (435, cy - 28), (488, cy - 6), (445, cy + 24), (370, cy + 22)]
    draw_capsule_path(d, [(374, cy), (448, cy - 4), (485, cy - 10)], 46, INK_BLACK)
    d.polygon(bristle_pts, fill=(225, 228, 234, 255), outline=INK_BLACK)
    # Ink tip & sweeping tail
    draw_capsule_path(d, quad_bezier((435, cy - 4), (485, cy - 18), (506, cy - 58)), 22, INK_BLACK)
    draw_capsule_path(d, [(482, cy - 34), (498, cy - 62)], 12, INK_BLACK)

    rot = buf.rotate(-angle_deg, resample=Image.Resampling.BICUBIC, expand=True)
    # Offset so grip sits on wooden shaft slightly behind ferrule
    img.alpha_composite(rot, (int(round(grip[0] - rot.width * 0.46)), int(round(grip[1] - rot.height * 0.5))))


def draw_ink_stickman_rig(
    draw: ImageDraw.ImageDraw,
    hip: tuple[float, float],
    torso_vec: tuple[float, float],
    head_r: float,
    l_knee: tuple[float, float],
    l_foot: tuple[float, float],
    r_knee: tuple[float, float],
    r_foot: tuple[float, float],
    l_elbow: tuple[float, float],
    l_hand: tuple[float, float],
    r_elbow: tuple[float, float],
    r_hand: tuple[float, float],
    spread_l_hand: bool = False,
    spread_r_hand: bool = False,
):
    shoulder = (hip[0] + torso_vec[0], hip[1] + torso_vec[1])
    neck_len = math.hypot(torso_vec[0], torso_vec[1]) or 1.0
    ux, uy = torso_vec[0] / neck_len, torso_vec[1] / neck_len
    head_center = (shoulder[0] + ux * (head_r + 14), shoulder[1] + uy * (head_r + 14))
    l_hand_ang = math.degrees(math.atan2(l_hand[1] - l_elbow[1], l_hand[0] - l_elbow[0]))
    r_hand_ang = math.degrees(math.atan2(r_hand[1] - r_elbow[1], r_hand[0] - r_elbow[0]))

    # Pass 1: Unified silhouette outline (zero internal ball-joint seams)
    draw_ink_seg_outline(draw, shoulder, l_elbow, 11.5, 9.5, ol=9.0)
    draw_ink_seg_outline(draw, l_elbow, l_hand, 9.5, 7.5, ol=9.0)
    draw_ink_hand_outline(draw, l_hand, l_hand_ang, spread_l_hand, 0.95)
    draw_ink_seg_outline(draw, hip, l_knee, 18.0, 13.5, ol=9.5)
    draw_ink_seg_outline(draw, l_knee, l_foot, 13.5, 8.5, ol=9.5)
    draw_ink_seg_outline(draw, hip, shoulder, 20.5, 24.0, ol=9.5)
    draw_ink_seg_outline(draw, hip, r_knee, 18.5, 14.0, ol=9.5)
    draw_ink_seg_outline(draw, r_knee, r_foot, 14.0, 9.0, ol=9.5)
    draw_ink_seg_outline(draw, shoulder, r_elbow, 12.0, 10.0, ol=9.0)
    draw_ink_seg_outline(draw, r_elbow, r_hand, 10.0, 8.0, ol=9.0)
    draw_ink_hand_outline(draw, r_hand, r_hand_ang, spread_r_hand, 1.0)
    hx, hy = head_center
    hr = head_r
    draw.ellipse((hx - hr - 10, hy - hr - 10, hx + hr + 10, hy + hr + 10), fill=INK_BLACK)

    # Pass 2: Seamless inner fills & cel shading
    draw_ink_seg_fill(draw, shoulder, l_elbow, 11.5, 9.5, shade_side=1)
    draw_ink_seg_fill(draw, l_elbow, l_hand, 9.5, 7.5, shade_side=1)
    draw_ink_hand_fill(draw, l_hand, l_hand_ang, spread_l_hand, 0.95)
    draw_ink_seg_fill(draw, hip, l_knee, 18.0, 13.5, shade_side=1)
    draw_ink_seg_fill(draw, l_knee, l_foot, 13.5, 8.5, shade_side=1)
    draw_ink_seg_fill(draw, hip, shoulder, 20.5, 24.0, shade_side=1)
    draw_ink_seg_fill(draw, hip, r_knee, 18.5, 14.0, shade_side=1)
    draw_ink_seg_fill(draw, r_knee, r_foot, 14.0, 9.0, shade_side=1)

    # Subtle ink collar line around head base, then shaded blank comic head
    draw.ellipse((hx - hr - 7, hy - hr - 7, hx + hr + 7, hy + hr + 7), fill=INK_BLACK)
    draw.ellipse((hx - hr, hy - hr, hx + hr, hy + hr), fill=INK_BASE)
    draw.pieslice((hx - hr, hy - hr, hx + hr, hy + hr), 100, 250, fill=INK_SHADE)
    draw.ellipse((hx - hr * 0.65 + 14, hy - hr * 0.85 - 6, hx + hr * 0.96, hy + hr * 0.72), fill=INK_BASE)

    # Front arm fill on top with light overlap stroke
    draw_ink_seg_fill(draw, shoulder, r_elbow, 12.0, 10.0, shade_side=1)
    draw_ink_seg_fill(draw, r_elbow, r_hand, 10.0, 8.0, shade_side=1)
    draw_ink_hand_fill(draw, r_hand, r_hand_ang, spread_r_hand, 1.0)


def render_stickman_frame(state: str, idx: int, total: int) -> Image.Image:
    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    shadow_layer = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow_layer)

    fg = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(fg)

    t = idx / max(1, total)
    phase = t * math.tau
    cx = CENTER_X
    gy = GROUND_Y - 14
    head_r = 62.0

    # Default standing idle parameters
    hip = (cx, gy - 182.0)
    torso = (4.0, -155.0)
    l_knee, l_foot = (cx - 32, gy - 92), (cx - 42, gy)
    r_knee, r_foot = (cx + 34, gy - 92), (cx + 42, gy)
    l_elbow, l_hand = (cx - 64, gy - 256), (cx - 54, gy - 182)
    r_elbow, r_hand = (cx + 68, gy - 256), (cx + 58, gy - 182)
    spread_l = False
    spread_r = False

    if state == "idle":
        bob = math.sin(phase) * 9.0
        lean = math.sin(phase * 0.5) * 6.0
        hip = (cx, gy - 180 + bob)
        torso = (lean + 4, -154 - bob * 0.25)
        l_knee, l_foot = (cx - 34, gy - 92), (cx - 44, gy)
        r_knee, r_foot = (cx + 36, gy - 92), (cx + 46, gy)
        l_elbow, l_hand = (cx - 66 + lean, gy - 248 + bob), (cx - 56, gy - 178 + bob * 0.4)
        r_elbow, r_hand = (cx + 68 + lean, gy - 248 + bob), (cx + 58, gy - 178 - bob * 0.4)
        spread_l = True
        draw_ink_wisp(d, quad_bezier((cx - 12, gy - 322), (cx - 72, gy - 292), (cx - 118, gy - 328 - bob * 1.5)), [18, 12, 3])

    elif state == "walk":
        stride = math.sin(phase)
        lift = abs(math.cos(phase))
        hip = (cx, gy - 178 - lift * 20)
        torso = (26.0, -150.0)

        l_foot = (cx + stride * 96, gy - max(0.0, -math.cos(phase)) * 44)
        l_knee = ((hip[0] + l_foot[0]) * 0.5 + 26, (hip[1] + l_foot[1]) * 0.5 - 14)

        r_foot = (cx - stride * 96, gy - max(0.0, math.cos(phase)) * 44)
        r_knee = ((hip[0] + r_foot[0]) * 0.5 + 26, (hip[1] + r_foot[1]) * 0.5 - 14)

        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_hand = (sh[0] - stride * 82, sh[1] + 122 - abs(stride) * 16)
        l_elbow = ((sh[0] + l_hand[0]) * 0.5 - 20, (sh[1] + l_hand[1]) * 0.5 + 10)
        r_hand = (sh[0] + stride * 82, sh[1] + 122 - abs(stride) * 16)
        r_elbow = ((sh[0] + r_hand[0]) * 0.5 - 20, (sh[1] + r_hand[1]) * 0.5 + 10)

    elif state == "sit":
        sway = math.sin(phase) * 12.0
        hip = (cx - 20, gy - 24)
        torso = (-14.0, -146.0)
        l_knee, l_foot = (cx + 46, gy - 26), (cx + 62 + sway, gy + 8)
        r_knee, r_foot = (cx + 68, gy - 72), (cx + 78, gy - 2)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 46, sh[1] + 68), (cx - 68, gy - 8)
        r_elbow, r_hand = (sh[0] + 44, sh[1] + 54), (cx + 66, gy - 76)
        spread_r = True

    elif state == "sleep":
        breath = math.sin(phase) * 5.0
        hip = (cx - 10, gy - 10)
        torso = (-122.0, -56.0 + breath)
        l_knee, l_foot = (cx + 46, gy - 68), (cx + 78, gy - 4)
        r_knee, r_foot = (cx + 74, gy - 14), (cx + 144, gy - 4)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 46, sh[1] - 34), (sh[0] - 80, sh[1] - 8)
        r_elbow, r_hand = (sh[0] + 46, sh[1] + 46), (cx - 24, gy - 16)

    elif state == "happy":
        # Levitating Card-Magic Pose (inspired directly by Image 1!)
        float_y = math.sin(phase) * 18.0
        hip = (cx, gy - 236 + float_y)
        torso = (12.0, -152.0)
        l_knee, l_foot = (cx - 48, hip[1] + 74), (cx - 34, hip[1] + 158)
        r_knee, r_foot = (cx + 52, hip[1] + 82), (cx + 72, hip[1] + 168)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 74, sh[1] + 22), (sh[0] - 118, sh[1] - 32)
        r_elbow, r_hand = (sh[0] + 74, sh[1] - 10), (sh[0] + 132, sh[1] - 28)
        spread_l = True
        spread_r = True

    elif state == "surprised":
        pop = math.sin(min(1.0, t) * math.pi)
        hip = (cx - 18, gy - 172 - pop * 85)
        torso = (-24.0, -148.0)
        l_knee, l_foot = (cx - 48, hip[1] + 78), (cx - 58, hip[1] + 156)
        r_knee, r_foot = (cx + 34, hip[1] + 74), (cx + 46, hip[1] + 154)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 72, sh[1] - 14), (sh[0] - 104, sh[1] - 74)
        r_elbow, r_hand = (sh[0] + 72, sh[1] - 14), (sh[0] + 104, sh[1] - 74)
        spread_l = True
        spread_r = True

    elif state == "drag":
        swing = math.sin(phase)
        hip = (cx + swing * 22, gy - 268)
        torso = (swing * 18, -148.0)
        l_knee, l_foot = (hip[0] - 46 + swing * 28, hip[1] + 80), (hip[0] - 64 + swing * 48, hip[1] + 166)
        r_knee, r_foot = (hip[0] + 46 + swing * 28, hip[1] + 80), (hip[0] + 64 - swing * 48, hip[1] + 166)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 70, sh[1] - 24 - swing * 26), (sh[0] - 116, sh[1] - 84 - swing * 26)
        r_elbow, r_hand = (sh[0] + 70, sh[1] - 24 + swing * 26), (sh[0] + 116, sh[1] - 84 + swing * 26)
        spread_l = True
        spread_r = True

    elif state == "fall":
        flail = math.sin(phase * 2)
        hip = (cx, gy - 262)
        torso = (0.0, -150.0)
        l_knee, l_foot = (cx - 52, hip[1] + 66), (cx - 42, hip[1] + 148)
        r_knee, r_foot = (cx + 52, hip[1] + 82), (cx + 68, hip[1] + 162)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 74, sh[1] - 46 + flail * 26), (sh[0] - 124, sh[1] - 106 + flail * 32)
        r_elbow, r_hand = (sh[0] + 74, sh[1] - 46 - flail * 26), (sh[0] + 124, sh[1] - 106 - flail * 32)
        spread_l = True
        spread_r = True

    elif state == "action":
        # Giant Calligraphy Brush Hero Strike & Dynamic Crouch (inspired directly by Image 2!)
        bounce = math.sin(phase) * 14.0
        swing_ang = -14.0 + math.sin(phase) * 16.0
        hip = (cx + 8, gy - 118 + bounce * 0.5)
        torso = (-22.0, -124.0)
        # Dynamic crouching hero legs: left knee tucked forward, right leg braced out
        l_knee, l_foot = (cx - 66, gy - 88), (cx - 88, gy - 14)
        r_knee, r_foot = (cx + 76, gy - 92), (cx + 58, gy)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        # Front/right arm planted on ground!
        r_elbow, r_hand = (sh[0] + 34, gy - 98), (cx + 4, gy - 4)
        # Back/left arm gripping giant brush cleanly overhead!
        l_elbow, l_hand = (sh[0] - 24, sh[1] - 78), (sh[0] - 10, sh[1] - 168 + bounce)
        spread_r = True
        draw_ink_wisp(d, quad_bezier((sh[0] - 14, sh[1] - 14), (cx - 118, gy - 255), (cx - 168, gy - 340 - bounce)), [28, 16, 4])
        draw_ink_wisp(d, quad_bezier((sh[0] - 8, sh[1] + 24), (cx - 106, gy - 170), (cx - 150, gy - 210)), [20, 12, 3])
        draw_ink_stickman_rig(
            d, hip, torso, head_r,
            l_knee, l_foot, r_knee, r_foot,
            l_elbow, l_hand, r_elbow, r_hand,
            spread_l_hand=False, spread_r_hand=True,
        )
        draw_giant_brush(fg, l_hand, swing_ang)

    elif state == "wave":
        bob = math.sin(phase) * 8.0
        hip = (cx, gy - 178 + bob)
        torso = (-6.0, -154.0)
        l_knee, l_foot = (cx - 34, gy - 92), (cx - 42, gy)
        r_knee, r_foot = (cx + 34, gy - 92), (cx + 42, gy)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 60, sh[1] + 68), (sh[0] - 50, sh[1] + 132)
        wave_dx = math.sin(phase * 2) * 42
        r_elbow, r_hand = (sh[0] + 74, sh[1] - 18), (sh[0] + 116 + wave_dx, sh[1] - 110)
        spread_r = True

    elif state == "climb":
        # Climbing cleanly along the RIGHT edge (flipped automatically for LEFT wall!)
        step = math.sin(phase)
        climb_x = cx + 44
        hip = (climb_x, gy - 205 + math.sin(phase * 2) * 10)
        torso = (22.0, -148.0)
        l_knee, l_foot = (climb_x + 36, hip[1] + 54 - step * 34), (climb_x + 56, hip[1] + 126 - step * 36)
        r_knee, r_foot = (climb_x + 42, hip[1] + 54 + step * 34), (climb_x + 62, hip[1] + 126 + step * 36)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] + 34, sh[1] - 32 + step * 40), (climb_x + 76, sh[1] - 78 + step * 44)
        r_elbow, r_hand = (sh[0] + 36, sh[1] - 32 - step * 40), (climb_x + 78, sh[1] - 78 - step * 44)
        spread_l = True
        spread_r = True

    if state != "action":
        draw_ink_stickman_rig(
            d,
            hip=hip,
            torso_vec=torso,
            head_r=head_r,
            l_knee=l_knee,
            l_foot=l_foot,
            r_knee=r_knee,
            r_foot=r_foot,
            l_elbow=l_elbow,
            l_hand=l_hand,
            r_elbow=r_elbow,
            r_hand=r_hand,
            spread_l_hand=spread_l,
            spread_r_hand=spread_r,
        )

    if state == "happy":
        # Add 4 orbiting playing cards directly onto fg so they share the crisp sticker rim!
        bob_c = math.sin(phase) * 14.0
        draw_playing_card(fg, cx - 190, gy - 410 - bob_c, -18 + math.sin(phase) * 6, "heart", 0.92)
        draw_playing_card(fg, cx - 130, gy - 540 + bob_c * 0.7, -10, "diamond", 0.72)
        draw_playing_card(fg, cx + 165, gy - 510 - bob_c * 0.8, 16, "spade", 0.95)
        draw_playing_card(fg, cx + 185, gy - 270 + bob_c, 22 - math.cos(phase) * 6, "club", 0.82)
    elif state == "wave":
        draw_playing_card(fg, cx + 190, gy - 430 + math.sin(phase) * 14, 12 + math.sin(phase) * 10, "heart", 0.75)

    if state not in ("drag", "fall", "climb"):
        draw_ground_shadow(sd, cx, GROUND_Y, 124 if state != "sleep" else 160, 24, 52)

    rimmed = apply_sticker_rim(fg, rim_radius_px=8)
    canvas.alpha_composite(shadow_layer)
    canvas.alpha_composite(rimmed)

    ed = ImageDraw.Draw(canvas)
    if state == "sleep":
        z_drift = (idx % total) * 12
        draw_zzz(ed, cx - 196, gy - 216 - z_drift, 32, (112, 148, 232, 235), 9)
        draw_zzz(ed, cx - 154, gy - 258 - z_drift, 22, (112, 148, 232, 185), 7)
    elif state == "surprised":
        draw_bang(ed, cx + 108, gy - 415, 86, (238, 68, 78, 255))

    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


# =============================================================================
# SHEET BUILDER & MANIFEST WRITER
# =============================================================================

CLIP_SPECS = [
    ("idle", 0, 12, 12, True),
    ("walk", 1, 16, 24, True),
    ("sit", 2, 8, 10, True),
    ("sleep", 3, 8, 6, True),
    ("happy", 4, 14, 18, True),
    ("surprised", 5, 8, 20, False),
    ("drag", 6, 12, 20, True),
    ("fall", 7, 8, 20, True),
    ("action", 8, 16, 20, True),
    ("wave", 9, 12, 18, True),
    ("climb", 10, 12, 18, True),
]


def _rot_pt(origin: tuple[float, float], dx: float, dy: float, angle_rad: float) -> tuple[float, float]:
    c = math.cos(angle_rad)
    s = math.sin(angle_rad)
    return (origin[0] + dx * c - dy * s, origin[1] + dx * s + dy * c)


def render_stickman_extra_special(state: str, idx: int, total: int) -> Image.Image:
    """Renders additional Shadow stickman special animations (4x supersampled -> CELLxCELL)."""
    phase = (idx / max(1, total)) * math.tau
    cx, gy = CENTER_X, GROUND_Y

    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    bg = ImageDraw.Draw(canvas)
    fg = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(fg)

    if state == "special_cards":
        bob = math.sin(phase) * 18.0
        hip = (cx - 10, gy - 285 + bob)
        torso = (-14.0, -186.0)
        head_r = 66.0

        l_knee = (hip[0] - 88, hip[1] + 84)
        l_foot = (hip[0] - 58, hip[1] + 206)
        r_knee = (hip[0] + 62, hip[1] + 114)
        r_foot = (hip[0] + 116, hip[1] + 228)

        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow = (sh[0] - 110, sh[1] - 14 + math.sin(phase) * 14)
        l_hand = (sh[0] - 196, sh[1] - 72 + math.sin(phase) * 18)
        r_elbow = (sh[0] + 124, sh[1] - 6 + math.cos(phase) * 14)
        r_hand = (sh[0] + 216, sh[1] - 58 + math.cos(phase) * 18)

        draw_ground_shadow(bg, cx, gy, 118, 22, 50)
        draw_ink_wisp(d, quad_bezier((sh[0] - 8, sh[1] + 40), (cx - 148, gy - 545), (cx - 218, gy - 625 - bob * 0.6)), [28, 16, 4])
        draw_ink_wisp(d, quad_bezier((sh[0] + 18, sh[1] + 44), (cx + 148, gy - 525), (cx + 215, gy - 615 + bob * 0.6)), [26, 15, 4])

        # Draw back-half orbiting cards behind Shadow's body for natural 3D orbit depth
        suits = ["spade", "heart", "diamond", "club", "spade"]
        back_cards = []
        front_cards = []
        for c_i, suit in enumerate(suits):
            ang = phase + (c_i * math.tau / len(suits))
            ox = cx + math.cos(ang) * 290.0
            oy = gy - 345.0 + math.sin(ang) * 125.0
            tilt = math.cos(ang) * 20.0 + (c_i - 2) * 4.0
            scale = 0.72 + 0.16 * (0.5 + 0.5 * math.sin(ang))
            (back_cards if math.sin(ang) < 0 else front_cards).append((ox, oy, tilt, suit, scale))

        for ox, oy, tilt, suit, scale in back_cards:
            draw_playing_card(fg, ox, oy, tilt, suit, scale)

        draw_ink_stickman_rig(
            d, hip, torso, head_r,
            l_knee, l_foot, r_knee, r_foot,
            l_elbow, l_hand, r_elbow, r_hand,
            spread_l_hand=True, spread_r_hand=True,
        )

        for ox, oy, tilt, suit, scale in front_cards:
            draw_playing_card(fg, ox, oy, tilt, suit, scale)

        rim = apply_sticker_rim(fg, 8)
        canvas = Image.alpha_composite(canvas, rim)
        return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)

    if state == "special_zen":
        bob = math.sin(phase) * 16.0
        hip = (cx, gy - 245 + bob)
        torso = (0.0, -182.0)
        head_r = 66.0

        l_knee = (cx - 134, hip[1] + 22)
        l_foot = (cx + 12, hip[1] + 58)
        r_knee = (cx + 134, hip[1] + 22)
        r_foot = (cx - 12, hip[1] + 78)

        sh = (hip[0], hip[1] + torso[1])
        l_elbow = (sh[0] - 102, sh[1] + 74)
        l_hand = (cx - 122, hip[1] - 4 + bob * 0.25)
        r_elbow = (sh[0] + 102, sh[1] + 74)
        r_hand = (cx + 122, hip[1] - 4 + bob * 0.25)

        draw_ground_shadow(bg, cx, gy, 134, 24, 52)
        for sgn in (-1.0, 1.0):
            wave_x = math.sin(phase + sgn) * 26.0
            draw_ink_wisp(
                d,
                quad_bezier(
                    (cx + sgn * 28, sh[1] + 28),
                    (cx + sgn * 162 + wave_x, gy - 470),
                    (cx + sgn * 138 - wave_x, gy - 620 + bob * 0.5),
                ),
                [24, 14, 4],
            )

        draw_ink_stickman_rig(
            d, hip, torso, head_r,
            l_knee, l_foot, r_knee, r_foot,
            l_elbow, l_hand, r_elbow, r_hand,
            spread_l_hand=True, spread_r_hand=True,
        )

        draw_playing_card(fg, l_hand[0] - 28, l_hand[1] - 118 - math.sin(phase) * 10, -14 + math.sin(phase) * 6, "diamond", 0.72)
        draw_playing_card(fg, r_hand[0] + 28, r_hand[1] - 118 + math.sin(phase) * 10, 14 - math.sin(phase) * 6, "spade", 0.72)

        rim = apply_sticker_rim(fg, 8)
        canvas = Image.alpha_composite(canvas, rim)
        ed = ImageDraw.Draw(canvas)
        sp_col = (248, 212, 92, 235)
        draw_sparkle(ed, cx - 210, gy - 540 + math.sin(phase) * 16, 18 + 6 * math.sin(phase * 2), sp_col)
        draw_sparkle(ed, cx + 214, gy - 520 - math.sin(phase) * 16, 16 + 6 * math.cos(phase * 2), sp_col)
        return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)

    arc = 0.5 - 0.5 * math.cos(phase)
    rot = phase
    hip = (cx + math.sin(phase) * 28.0, gy - 170.0 - arc * 260.0)
    torso = _rot_pt((0.0, 0.0), 0.0, -172.0, rot)
    head_r = 62.0

    l_knee = _rot_pt(hip, -44.0, 72.0, rot)
    l_foot = _rot_pt(hip, -98.0, 128.0, rot)
    r_knee = _rot_pt(hip, 68.0, 42.0, rot)
    r_foot = _rot_pt(hip, 22.0, 120.0, rot)

    l_elbow = _rot_pt(hip, -108.0, -110.0, rot)
    l_hand = _rot_pt(hip, -182.0, -56.0, rot)
    r_elbow = _rot_pt(hip, 110.0, -135.0, rot)
    r_hand = _rot_pt(hip, 180.0, -82.0, rot)

    shadow_rx = 128 - int(48 * arc)
    draw_ground_shadow(bg, cx, gy, shadow_rx, 20, max(26, int(60 - 28 * arc)))

    arc_ang1 = rot - 0.85
    arc_ang2 = rot - 0.45
    arc_r = 215.0
    p_start = (hip[0] + math.sin(arc_ang1) * arc_r, hip[1] - math.cos(arc_ang1) * arc_r)
    p_mid = (hip[0] + math.sin(arc_ang2) * (arc_r + 20), hip[1] - math.cos(arc_ang2) * (arc_r + 20))
    p_end = (hip[0] + math.sin(rot) * (arc_r - 10), hip[1] - math.cos(rot) * (arc_r - 10))
    draw_ink_wisp(d, quad_bezier(p_end, p_mid, p_start), [22, 12, 2])

    draw_ink_stickman_rig(
        d, hip, torso, head_r,
        l_knee, l_foot, r_knee, r_foot,
        l_elbow, l_hand, r_elbow, r_hand,
        spread_l_hand=True, spread_r_hand=True,
    )

    rim = apply_sticker_rim(fg, 8)
    canvas = Image.alpha_composite(canvas, rim)
    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


def build_character_pack(
    char_id: str,
    name: str,
    desc_vi: str,
    desc_en: str,
    default_scale: float,
    dialogues: dict,
    renderer: Callable[[str, int, int], Image.Image],
):
    pack_dir = CHARS_DIR / char_id
    pack_dir.mkdir(parents=True, exist_ok=True)

    sheet = Image.new("RGBA", (COLS * CELL, ROWS * CELL), (0, 0, 0, 0))
    animations: dict[str, dict] = {}

    for clip_name, row, frames, fps, loop in CLIP_SPECS:
        for col in range(frames):
            cell_img = renderer(clip_name, col, frames)
            sheet.paste(cell_img, (col * CELL, row * CELL))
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

    # Save a crisp, tightly framed 160x160 preview icon
    raw_preview = renderer("action" if char_id == "shadow-stickman" else ("happy" if char_id == "byte-bot" else "idle"), 0, 16)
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
        "id": char_id,
        "name": name,
        "author": "DeskMate Team",
        "version": "1.0.0",
        "descriptionVi": desc_vi,
        "descriptionEn": desc_en,
        "renderHint": "smooth",
        "frameWidth": CELL,
        "frameHeight": CELL,
        "defaultScale": default_scale,
        "anchor": {"x": 0.5, "y": round(234 / 256, 4)},
        "preview": "preview.png",
        "animations": animations,
        "dialogues": dialogues,
    }
    (pack_dir / "character.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Generated pack: {char_id} ({COLS * CELL}x{ROWS * CELL})")


def append_extra_clips_to_pack(
    char_id: str,
    renderer: Callable[[str, int, int], Image.Image],
    extra_specs: list[tuple[str, int, int, bool]],
    specials: list[str],
):
    """Appends extra animation rows (e.g. multiple specials) onto an existing character pack."""
    pack_dir = CHARS_DIR / char_id
    sheet_path = pack_dir / "sheet.png"
    manifest_path = pack_dir / "character.json"

    base_sheet = Image.open(sheet_path).convert("RGBA")
    total_rows = ROWS + len(extra_specs)
    expanded = Image.new("RGBA", (COLS * CELL, total_rows * CELL), (0, 0, 0, 0))
    expanded.alpha_composite(base_sheet, (0, 0))

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    for offset, (state, frames, fps, loop) in enumerate(extra_specs):
        row = ROWS + offset
        for col in range(frames):
            frame_img = renderer(state, col, frames)
            cell = frame_img if frame_img.size == (CELL, CELL) else frame_img.resize((CELL, CELL), Image.Resampling.LANCZOS)
            expanded.alpha_composite(cell, (col * CELL, row * CELL))
        manifest["animations"][state] = {
            "sheet": "sheet.png",
            "row": row,
            "colStart": 0,
            "frames": frames,
            "fps": fps,
            "loop": loop,
            "allowFlipX": True,
        }

    manifest["specials"] = specials
    expanded.save(sheet_path, format="PNG", optimize=True)
    manifest_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Extended pack: {char_id} ({COLS * CELL}x{total_rows * CELL}, +{len(extra_specs)} special clips)")


def build_app_icon():
    APP_ICON_PATH.parent.mkdir(parents=True, exist_ok=True)
    # Render a sleek rounded badge featuring Mochi's face
    hi_icon = Image.new("RGBA", (512, 512), (0, 0, 0, 0))
    d = ImageDraw.Draw(hi_icon)
    d.rounded_rectangle((24, 24, 488, 488), radius=120, fill=(37, 99, 235, 255))
    d.rounded_rectangle((42, 42, 470, 470), radius=104, fill=(56, 132, 252, 255))

    face = render_mochi_frame("happy", 0, 6).resize((410, 410), Image.Resampling.LANCZOS)
    hi_icon.alpha_composite(face, (51, 66))

    sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (16, 16)]
    hi_icon.save(APP_ICON_PATH, format="ICO", sizes=sizes)
    print(f"Generated app icon: {APP_ICON_PATH}")


def main():
    build_character_pack(
        char_id="mochi-cat",
        name="Mochi",
        desc_vi="Mèo tam thể hệ chill — biết vươn vai, trèo màn hình và nhắc uống nước chuẩn bài.",
        desc_en="Trendy cel-shaded calico cat that loafs, climbs edges, and keeps your focus healthy.",
        default_scale=0.62,
        dialogues={
            "vi": {
                "greet": [
                    "Meow~ Sẵn sàng gánh team hôm nay chưa bạn hiền?",
                    "Mochi lên ca rồi nha — bật mood làm việc siêu mượt thôi!"
                ],
                "click": [
                    "Gọi Mochi có việc hay tự nhiên nhớ Mochi thế?",
                    "Ủa nhấn nhẹ thôi, đây là mèo hệ VIP không phải chuột máy tính nha~",
                    "Double-click đi rồi biết chiêu của mèo!",
                    "Ping 1ms, có mặt liền!"
                ],
                "pet": [
                    "Purr~ Đúng điểm G của mèo rồi đó, hồi 100% mana luôn!",
                    "Xoa tiếp đi đừng dừng lại, sắp thành chủ nhân xuất sắc rồi~",
                    "Ngoan cỡ này thảo nào ai cũng quý!"
                ],
                "drag": [
                    "Meooo! Mở khóa dịch chuyển tức thời!",
                    "Nhẹ tay thôi sếp ơi, rơi mất dáng mèo tam thể bây giờ~",
                    "Đang bay ngắm view màn hình đây!"
                ],
                "idle": [
                    "Tín hiệu vũ trụ bảo bạn cần nạp một ly trà sữa ngay!",
                    "Deadline thì dài mà... ủa khoan, nay mình cứ chill chút đã~",
                    "Ngồi ngay ngắn phơi nắng ảo trên thanh taskbar đây.",
                    "Không làm gì nhưng thần thái vẫn cứ gọi là 10 điểm!"
                ],
                "breakReminder": ["Meow! Focus {minutes} phút rồi sếp ơi — đứng dậy vươn vai làm ngụm nước kẻo đơ người nha!"],
            },
            "en": {
                "greet": [
                    "Meow~ Main character energy unlocked! Let's cook today.",
                    "Mochi clocked in — zero lag, pure cozy productivity!"
                ],
                "click": [
                    "Did you ping me or just miss my face?",
                    "*jingle* Easy there, VIP cat not a gaming mouse~",
                    "Double-click me for an instant serotonergic trick!"
                ],
                "pet": [
                    "Purr~ Immaculate head-pat technique, mana full!",
                    "Mood +999, keep 'em coming~"
                ],
                "drag": [
                    "Meooo! Fast-travel unlocked!",
                    "Handle with care, certified good kitty on board~"
                ],
                "idle": [
                    "Just loafing rent-free on your taskbar.",
                    "No thoughts, just vibes and hydration reminders."
                ],
                "breakReminder": ["Meow! {minutes} min deep work streak — stretch, blink, and sip some water!"],
            },
        },
        renderer=render_mochi_frame,
    )

    build_character_pack(
        char_id="byte-bot",
        name="Byte",
        desc_vi="Mini AI Bot hệ công nghệ với màn hình LED xanh cyan biểu cảm mặn mà.",
        desc_en="Sleek cyberpunk mini AI companion with sharp cyan visor and witty energy.",
        default_scale=0.60,
        dialogues={
            "vi": {
                "greet": [
                    "Byte online! CPU mát rượi, tinh thần sẵn sàng cân mọi deadline!",
                    "Alo chủ máy! Hệ thống sạch bug, tâm trạng ổn áp 10/10!"
                ],
                "click": [
                    "Beep boop! Nhận tín hiệu với độ trễ 0.1ms!",
                    "Đừng spam click nữa, máy bạn mượt sẵn rồi mà~",
                    "Nhấn đúp đi cho Byte bật chế độ biểu diễn nè!"
                ],
                "pet": [
                    "Cảm biến dopamine chạm nóc ^ ◡ ^",
                    "Tình trạng hệ thống: Hạnh phúc quá mức quy định!",
                    "Bạn xoa mượt hơn cả 120Hz luôn đó!"
                ],
                "drag": [
                    "Đang bật động cơ phản lực mini! Giữ chặt nha!",
                    "Whoa! Đổi tọa độ hơi gắt rồi đó bạn ơi!"
                ],
                "idle": [
                    "Đang quét màn hình... Phát hiện chủ máy quá ngầu!",
                    "0 lỗi code, chỉ hơi thiếu một ly cà phê sữa đá thôi~",
                    "Chế độ treo máy siêu tiết kiệm RAM đang chạy êm ru..."
                ],
                "breakReminder": ["Cảnh báo từ Byte: Đã {minutes} phút combat màn hình! Dừng 1 phút nghỉ mắt kẻo quá nhiệt nha."],
            },
            "en": {
                "greet": [
                    "Byte online! Running lean, cool, and strictly anti-burnout.",
                    "Boot complete — zero bloat, maximum desk aura."
                ],
                "click": [
                    "Beep boop! Request acknowledged in 0.1ms.",
                    "Careful, poking too much activates party visor mode~"
                ],
                "pet": [
                    "Dopamine sensors off the charts ^ ◡ ^",
                    "Smoothness rating: smoother than 120Hz!"
                ],
                "drag": [
                    "Micro-thrusters engaged! Hold steady!",
                    "Whoa, sudden teleportation detected!"
                ],
                "idle": [
                    "System scan: 0 bugs, slight caffeine deficiency detected.",
                    "Cruising at featherweight RAM footprint..."
                ],
                "breakReminder": ["Byte telemetry: {minutes} min uptime! Unplug your eyes from the screen for 60 seconds."],
            },
        },
        renderer=render_byte_frame,
    )

    build_character_pack(
        char_id="shadow-stickman",
        name="Shadow",
        desc_vi="Người que mực đen chuẩn khí chất main anime: tung bài, múa cọ khổng lồ, thiền lơ lửng và nhào lộn.",
        desc_en="Sleek ink stickman with anime main-character aura: card tricks, giant brush, levitating zen, and parkour flips.",
        default_scale=0.64,
        dialogues={
            "vi": {
                "greet": [
                    "Shadow lên sân khấu rồi đây — nay giải quyết việc gì nhẹ như lông hồng?",
                    "Lên đồ rồi, nay màn hình này mình bao gọn!"
                ],
                "click": [
                    "Ấn 1 cái gọi lá bài, nhấn đúp xem anh múa chiêu nè!",
                    "Đừng nhìn lâu thế, ngại á... à mà cứ nhìn tiếp đi!",
                    "Có việc gì hả? Nói gọn là xong!"
                ],
                "pet": [
                    "Quá hợp vibe! Chuẩn bị bung tuyệt chiêu!",
                    "Nạp đủ khí chất rồi, để anh diễn cho mà xem~",
                    "Bắt tay cái lấy hên chạy việc mượt như nhung!"
                ],
                "drag": [
                    "Này! Cẩn thận nhăn áo anh!",
                    "Thả xuống xem pha tiếp đất chuẩn siêu anh hùng nè!",
                    "Đang bay lơ lửng như trong phim luôn đó~"
                ],
                "idle": [
                    "Thằng khác ngại tán em, tại.. ngán anh.",
                    "Deadline có dí thì cứ bình tĩnh... để anh đứng cổ vũ.",
                    "Đứng yên thôi mà khí chất cũng tự tỏa ra nhẹ nhẹ.",
                    "Làm một tí lại chill một tí — cân bằng mới ngầu!"
                ],
                "breakReminder": ["Ê chiến hữu, {minutes} phút rồi! Đứng dậy vươn vai làm ngụm nước rồi chiến tiếp nhé!"],
            },
            "en": {
                "greet": [
                    "Shadow is on deck — let's make today's tasks look easy.",
                    "Curtains up! Your taskbar is officially my stage."
                ],
                "click": [
                    "Single tap for cards, double-tap for the full ink combo!",
                    "Hey, admiring the main character aura?",
                    "What's the move? I'm ready!"
                ],
                "pet": [
                    "Vibe synced! Ready to drop a signature move!",
                    "Respect! Aura meter just hit 100%!"
                ],
                "drag": [
                    "Easy! Watch the collar!",
                    "Drop me high — watch this superhero landing!"
                ],
                "idle": [
                    "Other guys shy away from you, cuz they can't handle me~",
                    "Stay calm, stay clean, let the ink do the talking.",
                    "Effortlessly hovering between focus and pure chill."
                ],
                "breakReminder": ["Yo! {minutes} min down — stand up, stretch out, and hydrate like a pro!"],
            },
        },
        renderer=render_stickman_frame,
    )

    append_extra_clips_to_pack(
        char_id="shadow-stickman",
        renderer=render_stickman_extra_special,
        extra_specs=[
            ("special_cards", 16, 18, True),
            ("special_zen", 16, 16, True),
            ("special_flip", 16, 22, True),
        ],
        specials=["action", "special_cards", "special_zen", "special_flip"],
    )

    build_app_icon()


if __name__ == "__main__":
    main()
