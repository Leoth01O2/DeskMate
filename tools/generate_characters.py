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
ROWS = 10  # idle, walk, sit, sleep, happy, surprised, drag, fall, action, wave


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

    if not floating:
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

    if state not in ("drag", "fall"):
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
# CHARACTER 3: SHADOW (Expressive Black Stickman + Crisp Light Sticker Rim)
# =============================================================================

STICK_BLACK = (18, 18, 24, 255)
STICK_RIM = (248, 250, 254, 230)


def apply_sticker_rim(fg: Image.Image, rim_radius_px: int = 8) -> Image.Image:
    """Adds a uniform soft off-white sticker rim around the black stickman so it pops on dark & light themes."""
    alpha = fg.getchannel("A")
    # Dilate alpha cleanly
    dilated = alpha.filter(ImageFilter.MaxFilter(rim_radius_px * 2 + 1))
    rim = Image.new("RGBA", fg.size, (STICK_RIM[0], STICK_RIM[1], STICK_RIM[2], 0))
    # Multiply dilated alpha by rim opacity
    rim_alpha = dilated.point(lambda a: int(a * (STICK_RIM[3] / 255.0)))
    rim.putalpha(rim_alpha)
    rim.alpha_composite(fg)
    return rim


def draw_stickman_rig(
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
    limb_w: float = 28.0,
    torso_w: float = 32.0,
):
    shoulder = (hip[0] + torso_vec[0], hip[1] + torso_vec[1])
    neck_len = math.hypot(torso_vec[0], torso_vec[1]) or 1.0
    ux, uy = torso_vec[0] / neck_len, torso_vec[1] / neck_len
    head_center = (shoulder[0] + ux * (head_r + 16), shoulder[1] + uy * (head_r + 16))

    # Limbs & Torso
    draw_capsule_path(draw, [hip, l_knee, l_foot], limb_w, STICK_BLACK)
    draw_capsule_path(draw, [hip, r_knee, r_foot], limb_w, STICK_BLACK)
    draw_capsule_path(draw, [hip, shoulder], torso_w, STICK_BLACK)
    draw_capsule_path(draw, [shoulder, l_elbow, l_hand], limb_w * 0.88, STICK_BLACK)
    draw_capsule_path(draw, [shoulder, r_elbow, r_hand], limb_w * 0.88, STICK_BLACK)

    # Round head
    draw.ellipse(
        (head_center[0] - head_r, head_center[1] - head_r, head_center[0] + head_r, head_center[1] + head_r),
        fill=STICK_BLACK,
    )


def render_stickman_frame(state: str, idx: int, total: int) -> Image.Image:
    canvas = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    shadow_layer = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow_layer)

    fg = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
    d = ImageDraw.Draw(fg)

    t = idx / max(1, total)
    phase = t * math.tau
    cx = CENTER_X
    gy = GROUND_Y - 14  # Foot capsule radius clearance so feet kiss GROUND_Y cleanly
    head_r = 68.0

    # Default standing idle parameters
    hip = (cx, gy - 175.0)
    torso = (0.0, -155.0)
    l_knee, l_foot = (cx - 30, gy - 88), (cx - 34, gy)
    r_knee, r_foot = (cx + 30, gy - 88), (cx + 34, gy)
    l_elbow, l_hand = (cx - 56, gy - 255), (cx - 48, gy - 180)
    r_elbow, r_hand = (cx + 56, gy - 255), (cx + 48, gy - 180)

    if state == "idle":
        bob = math.sin(phase) * 10.0
        lean = math.sin(phase * 0.5) * 6.0
        hip = (cx, gy - 174 + bob)
        torso = (lean, -152 - bob * 0.3)
        l_knee, l_foot = (cx - 32, gy - 88), (cx - 38, gy)
        r_knee, r_foot = (cx + 32, gy - 88), (cx + 38, gy)
        l_elbow, l_hand = (cx - 58 + lean, gy - 245 + bob), (cx - 46, gy - 176 + bob * 0.5)
        r_elbow, r_hand = (cx + 60 + lean, gy - 245 + bob), (cx + 52, gy - 176 - bob * 0.5)

    elif state == "walk":
        # Energetic stride facing RIGHT
        stride = math.sin(phase)
        lift = abs(math.cos(phase))
        hip = (cx, gy - 170 - lift * 22)
        torso = (24.0, -148.0)

        l_foot = (cx + stride * 92, gy - max(0.0, -math.cos(phase)) * 42)
        l_knee = ((hip[0] + l_foot[0]) * 0.5 + 24, (hip[1] + l_foot[1]) * 0.5 - 12)

        r_foot = (cx - stride * 92, gy - max(0.0, math.cos(phase)) * 42)
        r_knee = ((hip[0] + r_foot[0]) * 0.5 + 24, (hip[1] + r_foot[1]) * 0.5 - 12)

        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_hand = (sh[0] - stride * 78, sh[1] + 125 - abs(stride) * 18)
        l_elbow = ((sh[0] + l_hand[0]) * 0.5 - 18, (sh[1] + l_hand[1]) * 0.5 + 8)
        r_hand = (sh[0] + stride * 78, sh[1] + 125 - abs(stride) * 18)
        r_elbow = ((sh[0] + r_hand[0]) * 0.5 - 18, (sh[1] + r_hand[1]) * 0.5 + 8)

    elif state == "sit":
        # Sitting chill on taskbar edge, legs swinging slightly
        sway = math.sin(phase) * 14.0
        hip = (cx - 18, gy - 24)
        torso = (-18.0, -142.0)
        l_knee, l_foot = (cx + 42, gy - 24), (cx + 56 + sway, gy + 10)
        r_knee, r_foot = (cx + 68, gy - 20), (cx + 84 - sway, gy + 8)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 42, sh[1] + 72), (cx - 64, gy - 6)
        r_elbow, r_hand = (sh[0] + 46, sh[1] + 62), (cx + 44, gy - 22)

    elif state == "sleep":
        # Reclined resting peacefully on back with one knee bent up & arm behind head
        breath = math.sin(phase) * 5.0
        hip = (cx - 10, gy - 8)
        torso = (-118.0, -56.0 + breath)
        l_knee, l_foot = (cx + 42, gy - 68), (cx + 76, gy - 4)
        r_knee, r_foot = (cx + 72, gy - 12), (cx + 140, gy - 4)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 46, sh[1] - 32), (sh[0] - 78, sh[1] - 6)
        r_elbow, r_hand = (sh[0] + 46, sh[1] + 44), (cx - 26, gy - 16)

    elif state == "happy":
        # Big celebratory star jump
        arc = math.sin(min(1.0, t) * math.pi)
        hip = (cx, gy - 175 - arc * 155)
        torso = (math.sin(phase) * 14, -148)
        l_knee, l_foot = (cx - 56, hip[1] + 75), (cx - 82 * (0.4 + 0.6 * arc), hip[1] + 150)
        r_knee, r_foot = (cx + 56, hip[1] + 75), (cx + 82 * (0.4 + 0.6 * arc), hip[1] + 150)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 74, sh[1] - 48 * arc), (sh[0] - 118, sh[1] - 115 * arc)
        r_elbow, r_hand = (sh[0] + 74, sh[1] - 48 * arc), (sh[0] + 118, sh[1] - 115 * arc)

    elif state == "surprised":
        pop = math.sin(min(1.0, t) * math.pi)
        hip = (cx - 16, gy - 165 - pop * 85)
        torso = (-26.0, -142.0)
        l_knee, l_foot = (cx - 48, hip[1] + 76), (cx - 58, hip[1] + 150)
        r_knee, r_foot = (cx + 32, hip[1] + 72), (cx + 42, hip[1] + 148)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 68, sh[1] - 12), (sh[0] - 96, sh[1] - 68)
        r_elbow, r_hand = (sh[0] + 68, sh[1] - 12), (sh[0] + 96, sh[1] - 68)

    elif state == "drag":
        # Grabbed mid-air, kicking & flailing limbs
        swing = math.sin(phase)
        hip = (cx + swing * 22, gy - 265)
        torso = (swing * 18, -142.0)
        l_knee, l_foot = (hip[0] - 44 + swing * 28, hip[1] + 78), (hip[0] - 62 + swing * 48, hip[1] + 162)
        r_knee, r_foot = (hip[0] + 44 + swing * 28, hip[1] + 78), (hip[0] + 62 - swing * 48, hip[1] + 162)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 66, sh[1] - 24 - swing * 26), (sh[0] - 112, sh[1] - 80 - swing * 26)
        r_elbow, r_hand = (sh[0] + 66, sh[1] - 24 + swing * 26), (sh[0] + 112, sh[1] - 80 + swing * 26)

    elif state == "fall":
        flail = math.sin(phase * 2)
        hip = (cx, gy - 260)
        torso = (0.0, -146.0)
        l_knee, l_foot = (cx - 52, hip[1] + 64), (cx - 42, hip[1] + 145)
        r_knee, r_foot = (cx + 52, hip[1] + 82), (cx + 68, hip[1] + 158)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 72, sh[1] - 44 + flail * 26), (sh[0] - 122, sh[1] - 102 + flail * 32)
        r_elbow, r_hand = (sh[0] + 72, sh[1] - 44 - flail * 26), (sh[0] + 122, sh[1] - 102 - flail * 32)

    elif state == "action":
        # Side-profile parkour backflip somersault
        arc = math.sin(t * math.pi)
        spin_angle = t * 360.0
        base = Image.new("RGBA", (HI, HI), (0, 0, 0, 0))
        bd = ImageDraw.Draw(base)
        bhip = (cx - 24, gy - 190)
        draw_stickman_rig(
            bd,
            hip=bhip,
            torso_vec=(38, -118),
            head_r=head_r,
            l_knee=(bhip[0] + 62, bhip[1] - 26),
            l_foot=(bhip[0] + 28, bhip[1] + 46),
            r_knee=(bhip[0] + 82, bhip[1] - 12),
            r_foot=(bhip[0] + 48, bhip[1] + 62),
            l_elbow=(bhip[0] + 56, bhip[1] - 92),
            l_hand=(bhip[0] + 74, bhip[1] - 34),
            r_elbow=(bhip[0] + 22, bhip[1] - 66),
            r_hand=(bhip[0] + 64, bhip[1] - 22),
        )
        rotated = base.rotate(spin_angle, resample=Image.Resampling.BICUBIC, center=(cx, gy - 245))
        fg.alpha_composite(rotated, (0, int(round(-arc * 160))))

    elif state == "wave":
        bob = math.sin(phase) * 8.0
        hip = (cx, gy - 172 + bob)
        torso = (-8.0, -152.0)
        l_knee, l_foot = (cx - 32, gy - 88), (cx - 38, gy)
        r_knee, r_foot = (cx + 32, gy - 88), (cx + 38, gy)
        sh = (hip[0] + torso[0], hip[1] + torso[1])
        l_elbow, l_hand = (sh[0] - 58, sh[1] + 70), (sh[0] - 48, sh[1] + 135)
        wave_dx = math.sin(phase * 2) * 42
        r_elbow, r_hand = (sh[0] + 72, sh[1] - 18), (sh[0] + 114 + wave_dx, sh[1] - 108)

    if state != "action":
        draw_stickman_rig(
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
        )

    if state not in ("drag", "fall"):
        draw_ground_shadow(sd, cx, GROUND_Y, 108 if state != "sleep" else 160, 22, 48)

    rimmed = apply_sticker_rim(fg, rim_radius_px=10)
    canvas.alpha_composite(shadow_layer)
    canvas.alpha_composite(rimmed)

    ed = ImageDraw.Draw(canvas)
    if state == "sleep":
        z_drift = (idx % total) * 14
        draw_zzz(ed, cx + 80, gy - 220 - z_drift, 32, (112, 148, 232, 235), 9)
        draw_zzz(ed, cx + 124, gy - 262 - z_drift, 22, (112, 148, 232, 185), 7)
    elif state == "surprised":
        draw_bang(ed, cx + 108, gy - 415, 86, (238, 68, 78, 255))
    elif state == "happy":
        draw_sparkle(ed, cx - 150, gy - 430, 30, (255, 206, 68, 245))
        draw_sparkle(ed, cx + 150, gy - 450, 26, (72, 188, 255, 240))
    elif state == "wave":
        draw_sparkle(ed, cx + 162, gy - 405 + math.sin(phase) * 10, 28, (72, 188, 255, 240))

    return canvas.resize((CELL, CELL), Image.Resampling.LANCZOS)


# =============================================================================
# SHEET BUILDER & MANIFEST WRITER
# =============================================================================

CLIP_SPECS = [
    ("idle", 0, 12, 12, True),
    ("walk", 1, 16, 24, True),
    ("sit", 2, 8, 10, True),
    ("sleep", 3, 8, 6, True),
    ("happy", 4, 14, 24, False),
    ("surprised", 5, 8, 20, False),
    ("drag", 6, 12, 20, True),
    ("fall", 7, 8, 20, True),
    ("action", 8, 16, 28, False),
    ("wave", 9, 12, 18, True),
]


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
    raw_preview = renderer("happy" if char_id == "byte-bot" else "idle", 0, 6)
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
        desc_vi="Mèo tam thể cel-shaded dễ thương, mượt mà trên mọi nền màn hình.",
        desc_en="Cute cel-shaded calico cat with smooth expressions and lively animations.",
        default_scale=0.62,
        dialogues={
            "vi": {
                "greet": ["Meow~ Chào bạn, cùng làm việc thật nhẹ nhàng nhé!", "Mochi đã sẵn sàng đồng hành cùng bạn!"],
                "click": ["Meow? Gọi Mochi có gì thế?", "Chuông cổ kêu leng keng~", "Chạm nhẹ thích ghê!"],
                "pet": ["Purr~ Xoa đầu nữa đi mà~", "Hihi thích quá, hồi 100% năng lượng!"],
                "drag": ["Meooo! Mochi đang bay nè!", "Thả nhẹ xuống mép taskbar nha~"],
                "idle": ["Đang phơi nắng trên thanh taskbar đây...", "Uống một ngụm nước đi bạn ơi~"],
                "breakReminder": ["Meow! Bạn đã tập trung {minutes} phút rồi, đứng dậy vươn vai chút nhé!"],
            },
            "en": {
                "greet": ["Meow~ Ready to keep you company today!", "Mochi is here and ready to chill!"],
                "click": ["Meow? Did you call me?", "*jingle* That tickles!", "Hi friend!"],
                "pet": ["Purr~ Head pats are the best!", "Energy restored to 100%!"],
                "drag": ["Meooo! I'm flying!", "Put me down gently please~"],
                "idle": ["Just loafing comfortably on your taskbar...", "Don't forget a sip of water!"],
                "breakReminder": ["Meow! You've worked for {minutes} min — stretch and grab some water!"],
            },
        },
        renderer=render_mochi_frame,
    )

    build_character_pack(
        char_id="byte-bot",
        name="Byte",
        desc_vi="Mini AI Bot hiện đại với màn hình LED xanh cyan biểu cảm linh hoạt.",
        desc_en="Sleek floating AI companion bot with expressive cyan LED visor.",
        default_scale=0.60,
        dialogues={
            "vi": {
                "greet": ["Hệ thống Byte trực tuyến! Trạng thái: Siêu nhẹ.", "Xin chào! Mọi tài nguyên đều đang tối ưu."],
                "click": ["Beep boop! Nhận tín hiệu tương tác.", "Cần mình nhắc nghỉ ngơi không?"],
                "pet": ["Cảm biến vui vẻ đạt mức tối đa ^ ◡ ^", "Nhiệt độ CPU ổn định, tâm trạng 10/10!"],
                "drag": ["Đang hiệu chỉnh động cơ phản lực!", "Whoa! Tọa độ đang thay đổi nhanh quá!"],
                "idle": ["Chế độ tiết kiệm năng lượng đang bật...", "Đang quét không gian làm việc... Sạch sẽ!"],
                "breakReminder": ["Thông báo từ Byte: Đã {minutes} phút làm việc! Hãy thư giãn mắt 1 phút nhé."],
            },
            "en": {
                "greet": ["Byte online! Running lean and smooth.", "Hello! All desktop modules nominal."],
                "click": ["Beep boop! Input acknowledged.", "Ready whenever you are!"],
                "pet": ["Happiness sensors maxed out ^ ◡ ^", "System mood: 10/10!"],
                "drag": ["Recalibrating hover thrusters!", "Whoa, high-altitude transport detected!"],
                "idle": ["Low-power idle cruise engaged...", "Monitoring taskbar perimeter... All clear."],
                "breakReminder": ["Byte alert: {minutes} min elapsed! Rest your eyes and stretch for a minute."],
            },
        },
        renderer=render_byte_frame,
    )

    build_character_pack(
        char_id="shadow-stickman",
        name="Shadow",
        desc_vi="Nhân vật người que đen năng động với viền sáng nổi bật và động tác nhào lộn.",
        desc_en="Dynamic black stickman with high-contrast sticker rim and acrobatic tricks.",
        default_scale=0.64,
        dialogues={
            "vi": {
                "greet": ["Chào! Hôm nay xử lý gọn mọi việc chứ?", "Shadow có mặt, sẵn sàng chạy nhảy trên màn hình!"],
                "click": ["Này, nhột đó nha!", "Xem mình lộn vòng nè, double-click thử đi!"],
                "pet": ["Tuyệt vời! Sẵn sàng bứt tốc!", "Vỗ vai tiếp sức thế này quá ổn luôn!"],
                "drag": ["Ối! Đừng xách cổ áo mình chứ!", "Thả ra để mình hạ cánh siêu anh hùng nào!"],
                "idle": ["Ngồi vắt chân hóng gió xíu...", "Giãn cơ một chút cho đỡ mỏi lưng nhé!"],
                "breakReminder": ["Ê bạn ơi, {minutes} phút trôi qua rồi! Đứng dậy giãn gân cốt với mình nào!"],
            },
            "en": {
                "greet": ["Hey! Ready to crush today's tasks?", "Shadow reporting for desktop duty!"],
                "click": ["Hey, that tickles!", "Double-click me to see a backflip!"],
                "pet": ["Awesome! Feeling pumped!", "Thanks for the boost!"],
                "drag": ["Whoa! Watch the grip!", "Drop me for a superhero landing!"],
                "idle": ["Chilling on the taskbar edge...", "Remember to un-hunch your shoulders!"],
                "breakReminder": ["Hey! {minutes} min passed — stand up and stretch with me!"],
            },
        },
        renderer=render_stickman_frame,
    )

    build_app_icon()


if __name__ == "__main__":
    main()
