"""Ролик включения мини-экрана: световые ленты собираются в кольцо вентилятора.

    python render.py <выход.h264> [кадры-для-проверки.png]   (рядом появится .h264.bin для экрана)
"""
import sys

import av
import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont

W, H, FPS, SECONDS = 1024, 600, 58, 5.2
CENTER = np.array((512.0, 245.0))
RADIUS = 128.0
FONT = r"%USERPROFILE%\Downloads\PCMonitor_V2.25\PCMonitor_V2.25\fonts\Oswald-DemiBold.ttf"
CPU, GPU = "CORE i5-14600KF", "RTX 4080 SUPER"

# Белая подсветка корпуса с лёгким сиреневым оттенком.
VIOLET = np.array((176, 162, 238), np.float32) / 255  # серебро
PINK = np.array((252, 247, 255), np.float32) / 255    # белый
ICE = np.array((216, 206, 255), np.float32) / 255     # ледяной белый
PALETTE = np.stack([VIOLET, PINK, ICE])

rng = np.random.default_rng(7)
N = 520
stream = rng.integers(0, 3, N)
delay = rng.random(N) * 0.55 + stream * 0.08
travel = rng.random(N) * 0.35 + 1.15
spread = rng.normal(0, 1, N)
target = stream * 2.094 + rng.random(N) * 2.094  # каждая лента занимает свою треть кольца
entry = np.array([(-90.0, 470.0), (1110.0, 430.0), (520.0, -90.0)])[stream] + rng.normal(0, 26, (N, 2))
tone = PALETTE[stream] * (0.55 + rng.random((N, 1)) * 0.45)


def smooth(a, b, t):
    p = np.clip((t - a) / (b - a), 0, 1)
    return p * p * (3 - 2 * p)


def ring_color(angle, time):
    """Плавный перелив трёх цветов по кругу."""
    at = ((angle / (2 * np.pi) + time * 0.16) % 1) * 3
    i = at.astype(int) % 3
    f = (at - np.floor(at))[:, None]
    shade = 0.62 + 0.38 * np.cos(angle - time * 2.2)[:, None] ** 2
    return (PALETTE[i] * (1 - f) + PALETTE[(i + 1) % 3] * f) * shade


def flight(time):
    u = np.clip((time - delay) / travel, 0, 1)
    u = 1 - (1 - u) ** 3
    turn = target - (1 - u) * 2.3
    radius = RADIUS + spread * (1 - u) * 34 + spread * 2.2
    on_ring = CENTER + np.stack([np.cos(turn), np.sin(turn)], 1) * radius[:, None]
    w = smooth(0.0, 0.85, u)[:, None]
    bend = (entry - CENTER)[:, ::-1] * np.array((-0.35, 0.35))
    path = entry + (CENTER + bend - entry) * u[:, None]
    return path * (1 - w) + on_ring * w, u


def line(layer, a, b, color, width):
    cv2.line(layer, (int(a[0] * 8), int(a[1] * 8)), (int(b[0] * 8), int(b[1] * 8)),
             tuple(float(c) for c in color), width, cv2.LINE_AA, 3)


def add_line(canvas, a, b, color, width, scratch):
    line(scratch, a, b, color, width)


def caption():
    """Названия процессора и видеокарты отдельной картинкой с прозрачностью."""
    image = Image.new("L", (W, 80), 0)
    draw = ImageDraw.Draw(image)
    font = ImageFont.truetype(FONT, 34)
    gap, space = 56, 5

    def width(text):
        return sum(draw.textlength(c, font=font) + space for c in text) - space

    x = (W - width(CPU) - gap - width(GPU)) / 2
    for i, text in enumerate((CPU, GPU)):
        for c in text:
            draw.text((x, 14), c, 255, font)
            x += draw.textlength(c, font=font) + space
        if i == 0:
            cx = x - space + gap / 2
            draw.ellipse((cx - 3, 35, cx + 3, 41), 255)
            x += gap - space
    return np.asarray(image, np.float32) / 255


def frames():
    text = caption()
    trails = np.zeros((H, W, 3), np.float32)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    dist = np.hypot(xx - CENTER[0], yy - CENTER[1])
    previous, _ = flight(0)
    around = np.linspace(0, 2 * np.pi, 241)
    for n in range(int(FPS * SECONDS)):
        t = n / FPS
        points, u = flight(t)
        layer = np.zeros((H, W, 3), np.float32)
        visible = (t > delay) & (1 - smooth(1.75, 2.3, t) > 0)
        fade = (1 - smooth(1.75, 2.3, t))
        for i in np.nonzero(visible)[0]:
            strength = fade * (0.35 + 0.65 * u[i])
            line(layer, previous[i], points[i], tone[i] * strength, 1)
        previous = points
        trails = np.maximum(trails * 0.90, layer)

        ring = np.zeros((H, W, 3), np.float32)
        lit = smooth(1.45, 2.25, t)
        if lit > 0:
            colors = ring_color(around[:-1], t)
            sweep = lit * 2 * np.pi
            for k in range(240):
                if around[k] > sweep:
                    break
                a, b = around[k] - np.pi / 2, around[k + 1] - np.pi / 2
                for radius, width, power in ((RADIUS, 9, 1.0), (RADIUS + 20, 2, 0.55)):
                    line(ring, CENTER + radius * np.array((np.cos(a), np.sin(a))),
                         CENTER + radius * np.array((np.cos(b), np.sin(b))), colors[k] * power, width)
            # лопасти внутри кольца медленно раскручиваются
            spin = 2.4 * smooth(1.6, 3.6, t) * max(t - 1.6, 0)
            blades = smooth(1.9, 2.8, t)
            for k in range(9):
                base = spin + k * 2 * np.pi / 9
                along = np.linspace(0, 1, 14)
                curve = CENTER + np.stack([np.cos(base + along * 0.95), np.sin(base + along * 0.95)], 1) * (34 + along[:, None] * 74)
                color = ring_color(np.array([base]), t)[0]
                for j in range(13):
                    line(ring, curve[j], curve[j + 1], color * blades * (0.14 + 0.34 * (j / 13)), 3)
            hub = ring_color(np.array([0.0]), t * 1.7)[0]
            cv2.circle(ring, (int(CENTER[0]), int(CENTER[1])), 26, tuple(float(c * blades * 0.8) for c in hub), 3, cv2.LINE_AA)

        light = trails + ring
        small = cv2.resize(light, (W // 4, H // 4), interpolation=cv2.INTER_AREA)
        near = cv2.GaussianBlur(small, (0, 0), 3)
        far = cv2.GaussianBlur(small, (0, 0), 14)
        flash = np.exp(-((t - 2.3) / 0.24) ** 2)
        glow = cv2.resize(near * (0.9 + flash) + far * (1.1 + 2.4 * flash), (W, H), interpolation=cv2.INTER_LINEAR)

        image = light + glow
        # мягкий цветной свет позади кольца
        halo = np.exp(-((dist / 300.0) ** 2)) * 0.11 * smooth(0.6, 2.4, t)
        image += halo[..., None] * VIOLET * 0.6
        # расходящаяся волна в момент вспышки
        if 2.25 < t < 3.3:
            p = (t - 2.25) / 1.05
            wave = np.exp(-(((dist - RADIUS - p * 520) / (5 + p * 40)) ** 2)) * (1 - p) ** 2 * 0.55
            image += wave[..., None] * ICE

        shown = smooth(2.55, 3.25, t)
        if shown > 0:
            top = 452
            mask = text * shown
            sheen = np.exp(-(((np.arange(W) - (-150 + (t - 2.9) * 1100)) / 90.0) ** 2))
            ink = np.array((0.92, 0.90, 0.96), np.float32) + sheen[None, :, None] * (ICE - 0.5) * 0.6
            area = image[top:top + 80]
            image[top:top + 80] = area * (1 - mask[..., None]) + ink * mask[..., None]
            half = int(330 * smooth(2.8, 3.7, t))
            if half > 1:
                x = np.linspace(-1, 1, half * 2)
                strip = ring_color((x + 1) * 1.6, t) * (1 - x ** 2)[:, None]
                image[540:542, 512 - half:512 + half] += strip[None]

        image *= smooth(0.0, 0.35, t) * (1 - smooth(SECONDS - 0.65, SECONDS - 0.05, t))
        image = 1 - np.exp(-image * 1.55)  # яркое не выгорает в плоское белое
        image += np.array((3, 2, 6), np.float32) / 255
        noise = rng.random((H, W, 1), dtype=np.float32) / 255  # без «ступенек» на тёмных переходах
        yield np.clip((image + noise) * 255, 0, 255).astype(np.uint8)


def write(raw, out, packet):
    data = bytes(packet)
    raw.write(len(data).to_bytes(4, "little") + data)
    out.mux(packet)


def main():
    keep = {int(s * FPS): None for s in (0.9, 1.7, 2.35, 3.0, 4.2)}
    # .bin — для экрана: перед каждым кадром его длина (cast play).
    raw = open(sys.argv[1] + ".bin", "wb")
    out = av.open(sys.argv[1], "w", format="h264")
    video = out.add_stream("libx264", rate=FPS)
    video.width, video.height, video.pix_fmt = W, H, "yuv420p"
    video.options = {"profile": "main", "level": "4.0", "crf": "20", "preset": "slow", "maxrate": "8M", "bufsize": "8M", "bf": "0"}
    for n, pixels in enumerate(frames()):
        if n in keep:
            keep[n] = pixels.copy()
        for packet in video.encode(av.VideoFrame.from_ndarray(pixels, format="rgb24")):
            write(raw, out, packet)
    for packet in video.encode():
        write(raw, out, packet)
    raw.close()
    out.close()
    if len(sys.argv) > 2:
        sheet = Image.new("RGB", (W, H * 3), "white")
        for i, pixels in enumerate(keep.values()):
            sheet.paste(Image.fromarray(pixels).resize((W // 2, H // 2)), ((i % 2) * W // 2, (i // 2) * H // 2))
        sheet.crop((0, 0, W, H * 3 // 2)).save(sys.argv[2])


main()
