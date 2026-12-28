'use strict';
// Тема «Нагрев: железо». Белый кулер и видеокарта светятся изнутри по температуре, вентиляторы крутятся
// со своей скоростью, горячий воздух поднимается и огибает цифры.
//
// Программа отдаёт показания раз в секунду: Heat.set({"cpu.temp": 62, …}), ключи те же, что в DataCatalog.cs.
// Без показаний идёт показ: холодно, игра, остывание. ?frames=1 — кадры двигает тот, кто записывает ролик.
// Логотипы лежат рядом в assets/ и в репозиторий не входят; без них остаются одни названия.

const W = 1024, H = 600;
const query = new URLSearchParams(location.search);
const scale = +query.get('scale') || devicePixelRatio || 1;
const LILAC = '#b9a2ff', DIM = '#aaa3c2';
const FONT = '"Inter Display","Segoe UI Variable Display","Segoe UI",sans-serif';

const canvas = document.getElementById('screen');
canvas.width = W * scale; canvas.height = H * scale;
const g = canvas.getContext('2d');

const clamp = (v, a = 0, b = 1) => Math.min(b, Math.max(a, v));
const mix = (a, b, k) => a + (b - a) * k;
const part = (v, a, b) => clamp((v - a) / (b - a));

// ---------- цвет температуры: до 45 зелёный, с 80 красный ----------
const STOPS = [[45, 38, 226, 112], [52, 176, 232, 60], [58, 255, 208, 48], [64, 255, 172, 36], [72, 255, 116, 24], [80, 255, 38, 30]];
function rgb(t) {
  if (t <= STOPS[0][0]) return STOPS[0].slice(1);
  for (let i = 1; i < STOPS.length; i++) {
    const [a, ...from] = STOPS[i - 1], [b, ...to] = STOPS[i];
    if (t <= b) return from.map((c, n) => Math.round(mix(c, to[n], (t - a) / (b - a))));
  }
  return STOPS.at(-1).slice(1);
}
const color = (t, alpha = 1) => `rgba(${rgb(t).join()},${alpha})`;
const PALETTE = Array.from({ length: 121 }, (_, t) => rgb(t));

// ---------- заготовки, которые рисуются один раз ----------
function layer(w, h, draw, k = scale) {
  const c = document.createElement('canvas');
  c.width = Math.ceil(w * k); c.height = Math.ceil(h * k);
  const x = c.getContext('2d');
  x.scale(k, k);
  draw(x);
  return c;
}

const COOLER = { x: 20, y: 262, w: 260, h: 260, fans: [{ x: 130, y: 130, r: 114 }] };
const CARD = { x: 396, y: 262, w: 608, h: 260, fans: [104, 304, 504].map(x => ({ x, y: 130, r: 88 })) };
const THREADS = { x: 294, y: 262, w: 76, h: 260 };

function blades(r, count) {
  return layer(r * 2, r * 2, x => {
    x.translate(r, r);
    for (let i = 0; i < count; i++) {
      x.save();
      x.rotate(i * 2 * Math.PI / count);
      const shade = x.createLinearGradient(-r * 0.1, -r * 0.6, r * 0.5, -r * 0.6);
      shade.addColorStop(0, '#ffffff'); shade.addColorStop(0.55, '#dcd8ea'); shade.addColorStop(1, '#8d87a6');
      x.fillStyle = shade;
      const wide = 2 * Math.PI / count * 0.5, tip = r * 0.965;
      x.beginPath();
      x.moveTo(-r * 0.05, -r * 0.24);
      x.bezierCurveTo(-r * 0.2, -r * 0.5, -r * 0.12, -r * 0.8, r * 0.1, -tip * 0.994);
      x.arc(0, 0, tip, -Math.PI / 2 + 0.1, -Math.PI / 2 + 0.1 + wide);
      x.bezierCurveTo(r * 0.36, -r * 0.62, r * 0.2, -r * 0.42, r * 0.16, -r * 0.2);
      x.closePath();
      x.fill();
      x.strokeStyle = 'rgba(255,255,255,.9)'; x.lineWidth = 1; x.stroke();
      x.restore();
    }
  });
}

function hub(r) {
  return layer(r * 2, r * 2, x => {
    x.translate(r, r);
    const base = x.createRadialGradient(-r * 0.3, -r * 0.4, 0, 0, 0, r);
    base.addColorStop(0, '#ffffff'); base.addColorStop(0.7, '#e4e0f0'); base.addColorStop(1, '#a29cba');
    x.fillStyle = base;
    x.beginPath(); x.arc(0, 0, r, 0, 7); x.fill();
    x.strokeStyle = LILAC; x.lineWidth = 1.6;
    x.beginPath(); x.arc(0, 0, r * 0.68, 0, 7); x.stroke();
  });
}

/** Белый корпус с круглыми окнами под вентиляторы и прорезями, через которые видно рёбра. */
function shell(box, outline, slots, screws) {
  return layer(box.w, box.h, x => {
    const holes = () => {
      for (const f of box.fans) { x.moveTo(f.x + f.r, f.y); x.arc(f.x, f.y, f.r, 0, 2 * Math.PI, true); }
      for (const s of slots) { x.moveTo(...s[0]); for (const q of s.slice(1)) x.lineTo(...q); x.closePath(); }
    };
    const body = x.createLinearGradient(0, 0, box.w * 0.25, box.h);
    body.addColorStop(0, '#fbfaff'); body.addColorStop(0.55, '#eeebf7'); body.addColorStop(1, '#c6c0da');
    x.fillStyle = body;
    x.beginPath(); outline(x); holes(); x.fill('evenodd');
    x.save();
    x.beginPath(); outline(x); x.clip();
    x.strokeStyle = 'rgba(255,255,255,.95)'; x.lineWidth = 3;
    x.beginPath(); outline(x); x.stroke();
    x.restore();
    for (const f of box.fans) { // фаска вокруг окна
      const edge = x.createLinearGradient(0, f.y - f.r, 0, f.y + f.r);
      edge.addColorStop(0, '#8c86a4'); edge.addColorStop(1, '#ffffff');
      x.strokeStyle = edge; x.lineWidth = 3;
      x.beginPath(); x.arc(f.x, f.y, f.r + 1, 0, 7); x.stroke();
    }
    for (const f of box.fans) { // утопленное кольцо, в котором горит шкала оборотов
      const dish = x.createRadialGradient(f.x, f.y, f.r, f.x, f.y, f.r + 13);
      dish.addColorStop(0, 'rgba(70,60,105,.5)'); dish.addColorStop(0.8, 'rgba(70,60,105,.12)'); dish.addColorStop(1, 'rgba(70,60,105,0)');
      x.strokeStyle = dish; x.lineWidth = 13;
      x.beginPath(); x.arc(f.x, f.y, f.r + 6.5, 0, 7); x.stroke();
    }
    for (const [sx, sy] of screws) {
      x.fillStyle = '#b4aeca'; x.beginPath(); x.arc(sx, sy, 5.5, 0, 7); x.fill();
      x.strokeStyle = '#7d769a'; x.lineWidth = 1.4;
      x.beginPath(); x.arc(sx, sy, 5.5, 0, 7); x.moveTo(sx - 3, sy - 2); x.lineTo(sx + 3, sy + 2); x.stroke();
    }
    x.strokeStyle = 'rgba(80,72,110,.55)'; x.lineWidth = 1;
    for (const s of slots) { x.beginPath(); x.moveTo(...s[0]); for (const q of s.slice(1)) x.lineTo(...q); x.closePath(); x.stroke(); }
  });
}

const coolerOutline = x => x.roundRect(0, 0, 260, 260, 20);
const cardOutline = x => {
  x.moveTo(16, 0); x.lineTo(584, 0); x.lineTo(608, 24); x.lineTo(608, 214); x.lineTo(582, 244);
  x.lineTo(400, 244); x.lineTo(388, 260); x.lineTo(110, 260); x.lineTo(98, 244); x.lineTo(16, 244); x.lineTo(0, 228); x.lineTo(0, 16); x.closePath();
};
const coolerShell = shell(COOLER, coolerOutline, [], [[20, 20], [240, 20], [20, 240], [240, 240]]);
const cardShell = shell(CARD, cardOutline, [204, 404].flatMap(c => [
  [[c - 30, 14], [c + 30, 14], [c + 8, 62], [c - 8, 62]],
  [[c - 8, 198], [c + 8, 198], [c + 30, 232], [c - 30, 232]],
]), [[18, 20], [18, 226], [582, 26], [580, 222]]);

/** Тёмные рёбра радиатора: свет проходит только между ними. */
const fins = (box, gap) => layer(box.w, box.h, x => {
  for (let i = 0; i < box.w; i += gap) {
    x.fillStyle = 'rgba(6,5,12,.72)'; x.fillRect(i, 0, gap * 0.5, box.h);
    x.fillStyle = 'rgba(255,255,255,.07)'; x.fillRect(i, 0, 0.8, box.h);
  }
});
const coolerFins = fins(COOLER, 7), cardFins = fins(CARD, 6);

const FANS = {
  cooler: { sprite: blades(110, 7), hub: hub(34), r: 110, hubR: 34, blur: layer(220, 220, () => {}) },
  card: { sprite: blades(85, 9), hub: hub(25), r: 85, hubR: 25, blur: layer(170, 170, () => {}) },
};

const logos = ['intel', 'nvidia'].map(name => {
  const image = new Image();
  image.src = `assets/logo-${name}.png`;
  return image;
});

// ---------- показания ----------
const COLD = {
  'cpu.temp': 36, 'cpu.load': 4, 'cpu.power': 22, 'cpu.clock': 3500, 'cpu.fan': 620, 'cpu.name': 'Core i5-14600KF',
  'gpu.temp': 38, 'gpu.load': 2, 'gpu.power': 18, 'gpu.clock': 210, 'gpu.fan': 0, 'gpu.hotspot': 45, 'gpu.memtemp': 42,
  'gpu.vram.used': 1.4, 'gpu.vram.total': 16, 'gpu.name': 'GeForce RTX 4080 SUPER', 'game.fps': 0,
  'ram.used': 9.2, 'ram.total': 32, 'ram.temp': 37, 'disk.load': 62, 'net.down': 0.1, 'net.up': 0.02, 'core.count': 20,
};
const now = {};      // то, что нарисовано: плавно догоняет цель
let target = { ...COLD };
let live = false;
const has = key => typeof target[key] === 'number';
const text = (key, digits = 0, unit = '') => has(key) ? now[key].toFixed(digits).replace('.', ',') + unit : '–';

function demo(t) {
  // [секунда, процессор °C, видеокарта °C, нагрузка 0..1, обороты кулера, вентиляторы карты %]
  const plan = [[0, 36, 38, 0, 620, 0], [3.5, 37, 39, 0, 640, 0], [6, 55, 49, 0.9, 950, 22], [9, 66, 61, 1, 1300, 45],
    [12.5, 78, 73, 1, 1700, 72], [15, 85, 81, 1, 2000, 95], [18, 86, 83, 1, 2000, 100], [20, 64, 68, 0.05, 1700, 80], [23, 44, 50, 0, 1000, 35], [25, 38, 42, 0, 700, 0]];
  let i = 1;
  while (i < plan.length - 1 && t > plan[i][0]) i++;
  const k = part(t, plan[i - 1][0], plan[i][0]);
  const [, cpu, gpu, load, cooler, fan] = plan[i].map((v, n) => mix(plan[i - 1][n], v, k));
  const shake = (a, f) => a * load * Math.sin(t * f) * Math.sin(t * f * 0.37 + 1);
  const d = {
    ...COLD, 'cpu.temp': cpu, 'gpu.temp': gpu, 'cpu.fan': cooler, 'gpu.fan': fan,
    'cpu.load': 4 + 74 * load + shake(12, 2.1), 'cpu.power': 22 + 128 * load + shake(14, 1.7), 'cpu.clock': 3500 + 1800 * load,
    'gpu.load': 2 + 95 * load + shake(2, 3), 'gpu.power': 18 + 288 * load + shake(12, 1.3), 'gpu.clock': 210 + 2400 * load,
    'gpu.hotspot': gpu + 7 + 5 * load, 'gpu.memtemp': gpu + 4, 'gpu.vram.used': 1.4 + 10.2 * load,
    'game.fps': load > 0.5 ? 138 + shake(14, 1.9) : 0, 'ram.used': 9.2 + 9.4 * load, 'ram.temp': 37 + (cpu - 36) * 0.22,
    'net.down': 0.1 + 1.8 * load + shake(1, 2.7), 'net.up': 0.02 + 0.3 * load,
  };
  for (let n = 0; n < 20; n++) d[`core.${n}`] = clamp(4 + load * (68 + 34 * Math.sin(t * 1.3 + n * 2.4)) + (n % 5 === 0 ? 6 : 0), 2, 100);
  return d;
}

function follow(dt) {
  for (const key in target) {
    const v = target[key];
    now[key] = typeof v === 'number' && typeof now[key] === 'number' ? now[key] + (v - now[key]) * (1 - Math.exp(-dt * 3.5)) : v;
  }
}

// ---------- воздух, искры, вентиляторы ----------
const air = new Air();
const FLOOR = (COOLER.y >> 2) + 1; // ниже стоит железо, воздух туда не идёт
const mask = layer(air.w, air.h, () => {}, 1), maskPen = mask.getContext('2d', { willReadFrequently: true });
const smoke = layer(air.w, air.h, () => {}, 1), smokePen = smoke.getContext('2d');
const smokePixels = smokePen.createImageData(air.w, air.h);
const angles = { cooler: 0, card: [0, 0.3, 0.6] }, speeds = { cooler: 0, card: 0 };
let sparks = [], obstacles = '';
let seed = 5;
const random = () => (seed = seed * 16807 % 2147483647) / 2147483647;

const temps = () => ({ cpu: now['cpu.temp'] ?? 30, gpu: now['gpu.temp'] ?? 30 });
const digits = key => has(key) ? Math.round(now[key]) + '°' : '–';
const BIG = `700 162px ${FONT}`;

/** Цифры становятся препятствием для воздуха. */
function setObstacles() {
  const state = digits('cpu.temp') + digits('gpu.temp');
  if (state === obstacles) return;
  obstacles = state;
  maskPen.setTransform(1, 0, 0, 1, 0, 0);
  maskPen.clearRect(0, 0, air.w, air.h);
  maskPen.scale(0.25, 0.25);
  maskPen.font = BIG; maskPen.letterSpacing = '-7px'; maskPen.fillStyle = '#fff';
  maskPen.fillText(digits('cpu.temp'), 13, 206);
  maskPen.fillText(digits('gpu.temp'), 392, 206);
  const pixels = maskPen.getImageData(0, 0, air.w, air.h).data;
  for (let i = 0; i < air.solid.length; i++) air.solid[i] = i >= FLOOR * air.w || pixels[i * 4 + 3] > 120 ? 1 : 0;
}

function blow(box, degrees, wind, dt, time) {
  const hot = part(degrees, 32, 85), y = (box.y >> 2) - 1;
  for (let x = (box.x >> 2) + 4; x < (box.x + box.w >> 2) - 4; x++) {
    const wave = 0.5 + 0.5 * Math.sin(x * 0.31 + time * 1.1) * Math.sin(x * 0.13 - time * 1.7 + box.x);
    const amount = dt * (0.35 + 8.5 * hot ** 1.3) * (0.25 + wave) * (0.7 + 0.6 * random());
    for (let row = 0; row < 7; row++) // язычки разной высоты, без ровной полки
      air.add(x, y - row, amount * 1.5 * clamp(0.4 + 5 * wave - row) / (1 + row * 0.5), degrees, dt * (190 + 420 * hot + 260 * wind) * wave);
    air.u[y * air.w + x] += (random() - 0.5) * dt * 160;
  }
}

function spark(box, degrees, dt) {
  const rate = 55 * part(degrees, 58, 84) ** 1.5;
  if (random() < rate * dt) sparks.push({ x: box.x + 14 + random() * (box.w - 28), y: box.y, vx: 0, vy: -40, age: 0, life: 1.1 + random() * 1.6, size: 0.8 + random() * 1.5, t: degrees });
}

function advance(dt, time) {
  follow(dt);
  setObstacles();
  const { cpu, gpu } = temps();
  const wind = { cooler: part(now['cpu.fan'] ?? 0, 0, 2000), card: part(now['gpu.fan'] ?? 0, 0, 100) };
  blow(COOLER, cpu, wind.cooler, dt, time);
  blow(CARD, gpu, wind.card, dt, time);
  air.step(dt);
  spark(COOLER, cpu, dt);
  spark(CARD, gpu, dt); spark(CARD, gpu, dt);
  for (const s of sparks) {
    const i = clamp(s.y / 4 | 0, 0, air.h - 1) * air.w + clamp(s.x / 4 | 0, 0, air.w - 1);
    const k = 1 - Math.exp(-dt * 5);
    s.vx += (air.u[i] * 5 - s.vx) * k + (random() - 0.5) * 14;
    s.vy += (air.v[i] * 5 - 30 - s.vy) * k;
    s.x += s.vx * dt; s.y += s.vy * dt; s.age += dt;
  }
  sparks = sparks.filter(s => s.age < s.life && s.y > -10);
  speeds.cooler = wind.cooler * 2.3 * 2 * Math.PI;
  speeds.card = wind.card * 2.9 * 2 * Math.PI;
  angles.cooler += speeds.cooler * dt;
  angles.card = angles.card.map((a, n) => a + speeds.card * dt * (n === 1 ? -1 : 1)); // средний крутится навстречу
}

// ---------- рисование ----------
function glow(x, y, r, degrees, alpha, squash = 1) {
  g.save();
  g.translate(x, y); g.scale(1, squash);
  const light = g.createRadialGradient(0, 0, 0, 0, 0, r);
  light.addColorStop(0, color(degrees, alpha)); light.addColorStop(0.45, color(degrees, alpha * 0.38)); light.addColorStop(1, color(degrees, 0));
  g.fillStyle = light;
  g.fillRect(-r, -r, r * 2, r * 2);
  g.restore();
}

// Под мелкими показателями и в шапке воздух приглушён, чтобы текст читался.
const veil = (() => {
  const boxes = [[288, 72, 380, 214, 0.62], [704, 72, 800, 214, 0.62], [860, 72, 1000, 214, 0.62], [0, 0, W, 52, 0.6]];
  return Float32Array.from({ length: air.w * air.h }, (_, i) => {
    const x = i % air.w * 4, y = (i / air.w | 0) * 4;
    return boxes.reduce((k, [l, t, r, b, power]) => {
      const away = Math.hypot(Math.max(l - x, 0, x - r), Math.max(t - y, 0, y - b));
      return k * (1 - power * clamp(1 - away / 34));
    }, 1);
  });
})();

function drawAir() {
  const out = smokePixels.data, { smoke: s, heat } = air;
  for (let i = 0, o = 0; i < s.length; i++, o += 4) {
    const d = s[i];
    if (d < 0.004) { out[o + 3] = 0; continue; }
    const t = heat[i] / d, c = PALETTE[clamp(t | 0, 0, 120)];
    const core = clamp((d - 0.5) * 0.45) * part(t, 45, 80) * 0.8; // самый плотный горячий воздух раскаляется
    out[o] = mix(c[0], 255, core); out[o + 1] = mix(c[1], 176, core); out[o + 2] = mix(c[2], 70, core);
    out[o + 3] = 225 * (1 - Math.exp(-d * 1.1)) ** 1.35 * veil[i]; // тонкий дым темнее плотного
  }
  smokePen.putImageData(smokePixels, 0, 0);
  g.imageSmoothingEnabled = true; g.imageSmoothingQuality = 'high';
  g.save();
  g.globalCompositeOperation = 'lighter';
  g.drawImage(smoke, 3, 3, air.w - 6, air.h - 6, 0, 0, W, H); // крайние клетки служебные
  g.restore();
}

function drawFan(kind, cx, cy, angle, speed, direction, degrees) {
  const f = FANS[kind], size = f.r * 2, x = f.blur.getContext('2d');
  const sweep = speed / 30 * 0.8 * direction, copies = speed < 0.2 ? 1 : 12;
  x.setTransform(1, 0, 0, 1, 0, 0);
  x.clearRect(0, 0, f.blur.width, f.blur.height);
  x.globalCompositeOperation = 'lighter';
  x.globalAlpha = 1 / copies;
  for (let i = 0; i < copies; i++) {
    x.setTransform(scale, 0, 0, scale, f.r * scale, f.r * scale);
    x.rotate(angle - sweep * i / copies);
    x.drawImage(f.sprite, -f.r, -f.r, size, size);
  }
  // Свет раскалённых рёбер ложится на лопасти: сильнее у центра.
  x.setTransform(scale, 0, 0, scale, f.r * scale, f.r * scale);
  x.globalAlpha = 1;
  x.globalCompositeOperation = 'source-atop';
  const hot = part(degrees, 40, 85), tint = x.createRadialGradient(0, 0, f.r * 0.2, 0, 0, f.r);
  tint.addColorStop(0, color(degrees, 0.1 + 0.34 * hot)); tint.addColorStop(1, color(degrees, 0.02));
  x.fillStyle = tint; x.fillRect(-f.r, -f.r, size, size);

  g.drawImage(f.blur, cx - f.r, cy - f.r, size, size);
}

/** Шкала оборотов: штрихи вокруг вентилятора загораются по кругу. */
function drawTicks(cx, cy, r, value) {
  const count = 40;
  g.lineWidth = 3; g.lineCap = 'round';
  for (let i = 0; i < count; i++) {
    const a = Math.PI * (0.75 + 1.5 * i / (count - 1)), on = clamp(value * count - i);
    g.strokeStyle = on > 0 ? `rgba(118,72,255,${0.25 + 0.75 * on})` : 'rgba(80,72,110,.22)';
    g.beginPath();
    g.moveTo(cx + Math.cos(a) * r, cy + Math.sin(a) * r);
    g.lineTo(cx + Math.cos(a) * (r + 5), cy + Math.sin(a) * (r + 5));
    g.stroke();
  }
}

function drawHardware(box, body, ribs, kind, degrees, spin, speed, value, time) {
  const hot = part(degrees, 30, 85), beat = degrees >= 78 ? 0.9 + 0.1 * Math.sin(time * 5) : 1;
  g.save();
  g.shadowColor = 'rgba(0,0,0,.6)'; g.shadowBlur = 24 * scale; g.shadowOffsetY = 8 * scale;
  g.fillStyle = '#0b0913';
  g.beginPath(); g.roundRect(box.x + 6, box.y + 6, box.w - 12, box.h - 24, 18); g.fill();
  g.restore();

  g.save();
  g.beginPath(); g.roundRect(box.x + 6, box.y + 6, box.w - 12, box.h - 24, 18); g.clip();
  for (const [n, f] of box.fans.entries()) {
    const cx = box.x + f.x + Math.sin(time * 0.7 + n * 2) * 10, cy = box.y + f.y + Math.cos(time * 0.9 + n) * 8;
    glow(cx, cy, f.r * 1.75, degrees, (0.75 + 0.25 * hot) * beat);
    glow(cx, cy, f.r * 1.1, degrees, (0.6 + 0.4 * hot) * beat);
    if (hot > 0.4) { // раскалённое пятно над самим чипом
      const white = g.createRadialGradient(cx, cy, 0, cx, cy, f.r * 0.9);
      white.addColorStop(0, `rgba(255,236,190,${(hot - 0.4) * 1.3 * beat})`); white.addColorStop(1, 'rgba(255,200,120,0)');
      g.fillStyle = white; g.fillRect(box.x, box.y, box.w, box.h);
    }
  }
  for (let i = 1; i < box.fans.length; i++) { // прорези между вентиляторами
    const x = box.x + (box.fans[i - 1].x + box.fans[i].x) / 2;
    for (const y of [36, 216]) { glow(x, box.y + y, 62, degrees, beat); glow(x, box.y + y, 40, degrees, (0.3 + 0.7 * hot) * beat); }
  }
  g.drawImage(ribs, box.x, box.y, box.w, box.h);
  g.restore();

  box.fans.forEach((f, n) => drawFan(kind, box.x + f.x, box.y + f.y, [].concat(spin)[n], speed, n === 1 ? -1 : 1, degrees));
  g.save(); // при сильном нагреве жар пробивается сквозь вентилятор
  g.globalCompositeOperation = 'hard-light';
  for (const f of box.fans) glow(box.x + f.x, box.y + f.y, f.r, degrees, 0.75 * part(degrees, 55, 86) * beat);
  g.restore();
  box.fans.forEach(f => g.drawImage(FANS[kind].hub, box.x + f.x - FANS[kind].hubR, box.y + f.y - FANS[kind].hubR, FANS[kind].hubR * 2, FANS[kind].hubR * 2));
  g.drawImage(body, box.x, box.y, box.w, box.h);

  // Отсвет на белом корпусе вокруг окон и сверху, где выходит горячий воздух.
  g.save();
  g.globalCompositeOperation = 'multiply';
  g.beginPath(); g.translate(box.x, box.y); (kind === 'card' ? cardOutline : coolerOutline)(g); g.translate(-box.x, -box.y);
  for (const f of box.fans) { g.moveTo(box.x + f.x + f.r, box.y + f.y); g.arc(box.x + f.x, box.y + f.y, f.r, 0, 2 * Math.PI, true); }
  g.clip('evenodd');
  for (const f of box.fans) glow(box.x + f.x, box.y + f.y, f.r * 1.55, degrees, 0.1 + 0.6 * hot);
  const top = g.createLinearGradient(0, box.y, 0, box.y + 60);
  top.addColorStop(0, color(degrees, 0.2 + 0.7 * hot)); top.addColorStop(1, color(degrees, 0));
  g.fillStyle = top; g.fillRect(box.x, box.y, box.w, 60);
  g.restore();
  for (const f of box.fans) drawTicks(box.x + f.x, box.y + f.y, f.r + 5, value);
}

/** Потоки процессора стоят стопкой, как рёбра радиатора: чем больше загрузка, тем длиннее и ярче. */
function drawThreads(degrees) {
  const count = Math.min(32, Math.round(now['core.count'] ?? 20)), step = THREADS.h / count;
  for (let i = 0; i < count; i++) {
    const load = clamp((now[`core.${i}`] ?? 0) / 100), y = THREADS.y + i * step, h = step - 4;
    g.fillStyle = 'rgba(200,188,240,.13)';
    g.beginPath(); g.roundRect(THREADS.x, y + 2, THREADS.w, h, 3); g.fill();
    g.fillStyle = color(degrees, 0.55 + 0.45 * load);
    g.beginPath(); g.roundRect(THREADS.x, y + 2, Math.max(4, THREADS.w * load), h, 3); g.fill();
  }
}

function drawBig(value, x, y, degrees) {
  g.font = BIG; g.letterSpacing = '-7px'; g.textAlign = 'left';
  g.save();
  g.shadowColor = 'rgba(5,3,10,.75)'; g.shadowBlur = 14 * scale;
  g.fillStyle = '#fff'; g.fillText(value, x, y);
  g.restore();
  // Низ цифр накаляется от воздуха под ними.
  const hot = part(degrees, 40, 85), fill = g.createLinearGradient(0, y, 0, y - 125);
  fill.addColorStop(0, color(degrees, 0.35 + 0.65 * hot)); fill.addColorStop(0.25 + 0.4 * hot, color(degrees, 0));
  g.fillStyle = fill; g.fillText(value, x, y);
  g.letterSpacing = '0px';
}

function drawStat(label, value, x, y, size = 24) {
  g.save();
  g.shadowColor = 'rgba(5,3,10,.95)'; g.shadowBlur = 7 * scale;
  g.textAlign = 'left';
  for (let i = 0; i < 2; i++) { // два прохода: тень плотнее, текст читается поверх горячего воздуха
    g.font = `600 ${size}px ${FONT}`; g.fillStyle = '#fff'; g.fillText(value, x, y);
    g.font = `500 14px ${FONT}`; g.fillStyle = i ? '#d9d3ea' : DIM; g.fillText(label, x, y + 17);
  }
  g.restore();
}

function drawHeader(logo, name, x) {
  let at = x;
  if (logo.complete && logo.naturalWidth) {
    const h = name.startsWith('Core') ? 25 : 28, w = h * logo.naturalWidth / logo.naturalHeight;
    g.drawImage(logo, at, 33 - h / 2, w, h);
    at += w + 13;
  }
  g.font = `600 22px ${FONT}`; g.fillStyle = '#fff'; g.textAlign = 'left';
  g.save(); g.shadowColor = 'rgba(5,3,10,.9)'; g.shadowBlur = 8 * scale; g.fillText(name, at, 41); g.restore();
}

function draw(time, clock) {
  const { cpu, gpu } = temps();
  g.setTransform(scale, 0, 0, scale, 0, 0);
  const back = g.createLinearGradient(0, 0, 0, H);
  back.addColorStop(0, '#07060c'); back.addColorStop(1, '#151022');
  g.fillStyle = back; g.fillRect(0, 0, W, H);

  // Сиреневая подсветка корпуса ПК и жар за железом.
  for (const [x, r] of [[150, 330], [700, 480]]) {
    const light = g.createRadialGradient(x, 470, 0, x, 470, r);
    light.addColorStop(0, 'rgba(150,120,255,.42)'); light.addColorStop(1, 'rgba(150,120,255,0)');
    g.fillStyle = light; g.fillRect(0, 0, W, H);
  }
  glow(150, 262, 300, cpu, 0.1 + 0.4 * part(cpu, 45, 85), 0.6);
  glow(700, 262, 470, gpu, 0.1 + 0.4 * part(gpu, 45, 85), 0.45);

  drawAir();
  g.save();
  g.globalCompositeOperation = 'lighter'; g.lineCap = 'round';
  for (const s of sparks) {
    const life = Math.sin(Math.PI * clamp(s.age / s.life) ** 0.6);
    g.strokeStyle = `rgba(255,${190 - part(s.t, 60, 85) * 40 | 0},90,${life})`; g.lineWidth = s.size;
    g.beginPath(); g.moveTo(s.x, s.y); g.lineTo(s.x - s.vx * 0.045, s.y - s.vy * 0.045); g.stroke();
  }
  g.restore();

  drawHardware(COOLER, coolerShell, coolerFins, 'cooler', cpu, angles.cooler, speeds.cooler, part(now['cpu.fan'] ?? 0, 0, 2000), time);
  drawHardware(CARD, cardShell, cardFins, 'card', gpu, angles.card, speeds.card, part(now['gpu.fan'] ?? 0, 0, 100), time);
  drawThreads(cpu);

  drawBig(digits('cpu.temp'), 13, 206, cpu);
  drawBig(digits('gpu.temp'), 392, 206, gpu);
  drawHeader(logos[0], String(target['cpu.name'] ?? ''), 20);
  drawHeader(logos[1], String(target['gpu.name'] ?? ''), 396);
  g.font = `600 26px ${FONT}`; g.textAlign = 'right'; g.fillStyle = '#fff'; g.fillText(clock, 1004, 42);

  const ghz = key => has(key) ? (now[key] / 1000).toFixed(1).replace('.', ',') + ' ГГц' : '–';
  drawStat('Загрузка', text('cpu.load', 0, '%'), 294, 98);
  drawStat('Мощность', text('cpu.power', 0, ' Вт'), 294, 146);
  drawStat('Частота', ghz('cpu.clock'), 294, 194);
  drawStat('Загрузка', text('gpu.load', 0, '%'), 712, 98);
  drawStat('Мощность', text('gpu.power', 0, ' Вт'), 712, 146);
  drawStat('Частота', ghz('gpu.clock'), 712, 194);
  drawStat('Горячая точка', text('gpu.hotspot', 0, '°'), 868, 98);
  drawStat('Чипы памяти', text('gpu.memtemp', 0, '°'), 868, 146);
  drawStat('Видеопамять', text('gpu.vram.used', 1, ' ГБ'), 868, 194);

  const fps = (now['game.fps'] ?? 0) >= 1 ? text('game.fps') : '–';
  [['Кадров в игре', fps, 20], ['Оперативная память', `${text('ram.used', 1)} из ${text('ram.total')} ГБ`, 162], ['Нагрев памяти', text('ram.temp', 0, '°'), 396],
    ['Диск занят', text('disk.load', 0, '%'), 552], ['Скачивание', text('net.down', 1, ' МБ/с'), 700], ['Отдача', text('net.up', 1, ' МБ/с'), 868],
  ].forEach(([label, value, x]) => drawStat(label, value, x, 565, 27));
}

// ---------- запуск ----------
const Heat = window.Heat = {
  set(values) { target = { ...target, ...values }; live = true; },
  /** Следующий кадр показа для записи ролика. */
  frame(time, dt) { target = demo(time); advance(dt, time); draw(time, '21:47'); },
};
target = demo(0);
Object.assign(now, target);

if (!query.has('frames')) {
  let last = performance.now(), time = 0;
  const loop = at => {
    requestAnimationFrame(loop);
    const dt = (at - last) / 1000;
    if (dt < 0.03) return; // 30 кадров в секунду достаточно, видеокарту зря не греем
    last = at; time += Math.min(dt, 0.05);
    if (!live) target = demo(time % 26);
    advance(Math.min(dt, 0.05), time);
    draw(time, new Date().toLocaleTimeString('ru', { hour: '2-digit', minute: '2-digit' }));
  };
  requestAnimationFrame(loop);
}
