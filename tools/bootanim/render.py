"""Ролик включения мини-экрана: световые ленты собираются в кольцо вентилятора.

    python render.py <выход.h264> [кадры-для-проверки.png]   (рядом появится .h264.bin для экрана)
"""
import os
import sys

import av
import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont

W, H, FPS, SECONDS = 1024, 600, 58, 9.4
FLOOD = 4.9  # с этого момента искры заливают экран белым
CENTER = np.array((512.0, 245.0))
RADIUS = 128.0
FONT = os.path.expandvars(r"%USERPROFILE%\Downloads\PCMonitor_V2.25\PCMonitor_V2.25\fonts\Oswald-DemiBold.ttf")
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


def polar(radius, angle):
    return CENTER + radius * np.array((np.cos(angle), np.sin(angle)))


def arc(layer, radius, start, length, color, width):
    if length <= 0.01:
        return
    a = np.linspace(start, start + length, max(int(length * radius / 7), 2))
    points = (CENTER + radius * np.stack([np.cos(a), np.sin(a)], 1)) * 8
    cv2.polylines(layer, [points.astype(np.int32)], False, tuple(float(c) for c in color), width, cv2.LINE_AA, 3)


def dot(layer, at, radius, color):
    cv2.circle(layer, (int(at[0] * 8), int(at[1] * 8)), int(radius * 8), tuple(float(c) for c in color), -1, cv2.LINE_AA, 3)


def path_part(layer, points, part, color, width):
    """Ломаная, прочерченная на долю part; возвращает конец прочерченного."""
    lengths = [np.hypot(*(b - a)) for a, b in zip(points, points[1:])]
    left = sum(lengths) * part
    end = points[0]
    for a, b, length in zip(points, points[1:], lengths):
        if left <= 0:
            break
        end = a + (b - a) * min(left / length, 1)
        line(layer, a, end, color, width)
        left -= length
    return end


# Дорожки платы от кольца к краям: каждая — отводок по диагонали и прямой участок.
TRACES = []
for side in (-1, 1):
    for row, (dy, bend, reach) in enumerate(((-118, 70, 270), (-58, 40, 330), (0, 0, 296), (58, 40, 350), (112, 66, 250))):
        angle = np.arcsin(np.clip(dy / (RADIUS + 46), -1, 1))
        start = CENTER + (RADIUS + 46) * np.array((side * np.cos(angle), np.sin(angle)))
        knee = start + np.array((side * 46, np.sign(dy) * bend * 0.45))
        TRACES.append((row, [start, knee, knee + np.array((side * reach, 0))]))

DUST = rng.random((170, 4))  # x, y, скорость, яркость
SPARKS = rng.random((150, 3))  # угол, скорость, длина


def details(layer, t):
    """Мелкие детали: шкала, сегменты, спутники, дорожки, пыль и искры."""
    up = -np.pi / 2
    # пыль, медленно всплывающая по всему экрану
    seen = smooth(0.3, 1.6, t)
    for x, y, speed, power in DUST:
        at = np.array((x * W, (y * H - t * (6 + speed * 22)) % H))
        twinkle = 0.6 + 0.4 * np.sin(t * 3 + x * 40)
        dot(layer, at, 0.6 + power * 0.9, VIOLET * seen * power * twinkle * 0.5)
    # шкала из рисок, бегущая по кругу при появлении
    ticks = smooth(1.9, 2.9, t)
    for k in range(90):
        if k / 90 > ticks:
            break
        a = up + k * 2 * np.pi / 90 + t * 0.12
        big = k % 5 == 0
        line(layer, polar(RADIUS + 29, a), polar(RADIUS + (40 if big else 35), a), VIOLET * (0.75 if big else 0.35), 1)
    # разорванные дуги крутятся навстречу друг другу
    grow = smooth(2.1, 3.0, t)
    for k in range(3):
        arc(layer, RADIUS + 48, t * 0.75 + k * 2.094, 0.9 * grow, PINK * 0.55, 2)
        arc(layer, RADIUS - 14, -t * 1.1 + k * 2.094 + 0.7, 1.35 * grow, VIOLET * 0.55, 1)
    for k in range(48):  # пунктир вокруг ступицы
        arc(layer, 42, t * 0.9 + k * 2 * np.pi / 48, 0.055 * smooth(2.3, 3.0, t), ICE * 0.5, 2)
    # спутники с хвостами
    orbit = smooth(2.4, 3.1, t)
    for radius, speed, phase in ((RADIUS + 60, 1.5, 0.0), (RADIUS + 48, -1.1, 2.4), (RADIUS + 20, 2.2, 4.1)):
        head = t * speed + phase
        for i in range(14):
            dot(layer, polar(radius, head - np.sign(speed) * i * 0.035), 3.2 - i * 0.2, PINK * orbit * (1 - i / 14) ** 2)
    # дорожки платы с бегущими по ним огоньками
    for row, points in TRACES:
        part = smooth(2.45 + row * 0.07, 3.25 + row * 0.07, t)
        if part <= 0:
            continue
        end = path_part(layer, points, part, VIOLET * 0.30, 1)
        dot(layer, end, 2.6, ICE * 0.8)
        if t > 3.3 + row * 0.07:
            run = ((t * 0.9 + row * 0.37 + (points[0][0] > 512) * 0.5) % 1.4)
            if run <= 1:
                for i in range(7):
                    q = run - i * 0.025
                    if q > 0:
                        a, b, c = points
                        first, second = np.hypot(*(b - a)), np.hypot(*(c - b))
                        d = q * (first + second)
                        at = a + (b - a) * (d / first) if d < first else b + (c - b) * ((d - first) / second)
                        dot(layer, at, 2.4 - i * 0.25, PINK * (1 - i / 7))
    # искры в момент вспышки
    if 2.2 < t < 3.4:
        p = (t - 2.2) / 1.2
        for angle, speed, length in SPARKS:
            far = RADIUS + (1 - (1 - p) ** 3) * (90 + speed * 340)
            a = angle * 2 * np.pi
            line(layer, polar(far, a), polar(far + (6 + length * 26) * (1 - p), a), PINK * (1 - p) ** 1.5, 1)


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


def vendor_tags():
    """Маленькие таблички intel и NVIDIA над названиями."""
    image = Image.new("RGB", (W, H), 0)
    draw = ImageDraw.Draw(image)
    font = ImageFont.truetype(FONT, 17)
    name_font = ImageFont.truetype(FONT, 34)

    def width(text):
        return sum(draw.textlength(c, font=name_font) + 5 for c in text) - 5

    x = (W - width(CPU) - 56 - width(GPU)) / 2
    for name, tag, color in ((CPU, "intel", (60, 140, 235)), (GPU, "NVIDIA", (130, 200, 60))):
        middle = x + width(name) / 2
        w = draw.textlength(tag, font=font) + 20
        draw.rounded_rectangle((middle - w / 2, 424, middle + w / 2, 449), 6, outline=color, width=2)
        draw.text((middle, 436), tag, color, font, anchor="mm")
        x += width(name) + 56
    return np.asarray(image, np.float32) / 255


STORM = rng.random((900, 4))  # x, y, задержка, размер
NOISE = rng.random((3, 7, 11)).astype(np.float32)


def flow(t):
    """Мягкие медленные волны белого: три слоя крупного шума, плывущие в разные стороны."""
    total = np.zeros((150, 256), np.float32)
    yy, xx = np.mgrid[0:150, 0:256].astype(np.float32)
    for i, (dx, dy, scale) in enumerate(((0.55, 0.18, 34.0), (-0.40, 0.30, 25.0), (0.20, -0.45, 17.0))):
        # крупный шум повторяется без швов: берём его середину из сетки 3x3 копий
        mx = (xx / scale + t * dx * 1.6 + np.sin(yy / 41 + t * 1.3 + i) * 0.5) % 11 + 11
        my = (yy / scale + t * dy * 1.6 + np.sin(xx / 53 - t * 1.1 + i) * 0.5) % 7 + 7
        total += cv2.remap(np.tile(NOISE[i], (3, 3)), mx.astype(np.float32), my.astype(np.float32), cv2.INTER_CUBIC)
    total = cv2.GaussianBlur(total, (0, 0), 5)
    return cv2.resize(total / 3, (W, H), interpolation=cv2.INTER_CUBIC)


def storm(layer, t):
    """Белые искры разлетаются из кольца по всему экрану и разгораются."""
    for x, y, delay_, size in STORM:
        p = np.clip((t - FLOOD - delay_ * 0.7) / 0.8, 0, 1)
        if p <= 0:
            continue
        goal = np.array((x * W, y * H))
        ease = 1 - (1 - p) ** 3
        at = CENTER + (goal - CENTER) * ease
        dot(layer, at, 1.0 + size * 3.5 * p, PINK * min(p * 2.5, 1))
        line(layer, at, at - (goal - CENTER) * (1 - p) ** 2 * 0.16, VIOLET * p, 1)


def welcome_picture():
    image = Image.new("L", (1600, 420), 0)
    ImageDraw.Draw(image).text((800, 210), "WELCOME", 255, ImageFont.truetype(FONT, 250), anchor="mm")
    return np.asarray(image, np.float32) / 255


def frames():
    text = caption()
    labels = [vendor_tags()]
    trails = np.zeros((H, W, 3), np.float32)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    dist = np.hypot(xx - CENTER[0], yy - CENTER[1])
    previous, _ = flight(0)
    welcome = welcome_picture()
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

        fine = np.zeros((H, W, 3), np.float32)
        details(fine, t)
        light = trails + ring + fine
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
            top = 456
            mask = text * shown
            sheen = np.exp(-(((np.arange(W) - (-150 + (t - 2.9) * 1100)) / 90.0) ** 2))
            ink = np.array((0.92, 0.90, 0.96), np.float32) + sheen[None, :, None] * (ICE - 0.5) * 0.6
            area = image[top:top + 80]
            image[top:top + 80] = area * (1 - mask[..., None]) + ink * mask[..., None]
            half = int(330 * smooth(2.8, 3.7, t))
            if half > 1:
                x = np.linspace(-1, 1, half * 2)
                strip = ring_color((x + 1) * 1.6, t) * (1 - x ** 2)[:, None]
                image[544:546, 512 - half:512 + half] += strip[None]
        # таблички производителей и полоса запуска
        tags = smooth(2.95, 3.6, t)
        if tags > 0:
            image += labels[0] * tags
            done = smooth(3.0, 5.2, t)
            for k in range(40):
                on = k / 40 < done
                image[566:572, 312 + k * 10:312 + k * 10 + 6] += (PINK * 0.75 if on else VIOLET * 0.14) * tags

        image *= smooth(0.0, 0.35, t)
        image = 1 - np.exp(-image * 1.55)  # яркое не выгорает в плоское белое
        # пока экран белый, прежняя картинка под ним исчезает: дальше только темнота и приветствие
        image *= 1 - smooth(FLOOD + 1.25, FLOOD + 1.7, t)
        image += np.array((3, 2, 6), np.float32) / 255 * smooth(FLOOD + 1.25, FLOOD + 1.7, t)
        # искры заливают экран, белое плывёт и гаснет в темноту
        if FLOOD - 0.05 < t < 7.4:
            burst = np.zeros((H, W, 3), np.float32)
            storm(burst, t)
            halo_ = cv2.resize(cv2.GaussianBlur(cv2.resize(burst, (W // 4, H // 4), interpolation=cv2.INTER_AREA), (0, 0), 6), (W, H))
            out_ = 1 - smooth(6.7, 7.35, t)
            image = image + (burst + halo_ * 2.2) * out_
            full = smooth(FLOOD + 0.55, FLOOD + 1.35, t)
            if full > 0:
                wave = flow(t)
                tone_ = smooth(0.3, 0.7, wave)[..., None]
                white = np.clip((VIOLET * 0.45 + PINK * 0.55) * (1 - tone_) + PINK * tone_, 0, 1)  # почти белый, тени сиреневые
                # заливает неровно: сначала гребни волн, потом всё остальное
                cover = np.clip(full * 2.0 - (1 - wave) * 1.0, 0, 1)[..., None] * out_
                image = image * (1 - cover) + white * cover
        # приветствие приближается из темноты
        if t > 7.25:
            p = (t - 7.25) / (SECONDS - 7.25)
            scale = 0.22 + 0.42 * (1 - (1 - min(p * 1.15, 1)) ** 3) + 0.08 * p
            matrix = np.float32([[scale, 0, W / 2 - 800 * scale], [0, scale, H / 2 - 210 * scale]])
            ink = cv2.warpAffine(welcome, matrix, (W, H), flags=cv2.INTER_AREA if scale < 0.5 else cv2.INTER_LINEAR)
            shine = cv2.resize(cv2.GaussianBlur(cv2.resize(ink, (W // 4, H // 4), interpolation=cv2.INTER_AREA), (0, 0), 7), (W, H))
            seen = smooth(7.25, 7.75, t) * (1 - smooth(SECONDS - 0.45, SECONDS - 0.03, t))
            image = image + ((shine * 0.9)[..., None] * VIOLET + ink[..., None] * PINK) * seen
        image += np.array((3, 2, 6), np.float32) / 255
        noise = rng.random((H, W, 1), dtype=np.float32) / 255  # без «ступенек» на тёмных переходах
        yield np.clip((image + noise) * 255, 0, 255).astype(np.uint8)


def write(raw, out, packet):
    data = bytes(packet)
    raw.write(len(data).to_bytes(4, "little") + data)
    out.mux(packet)


def main():
    keep = {int(s * FPS): None for s in (4.8, 5.45, 5.95, 6.5, 7.8, 8.8)}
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
