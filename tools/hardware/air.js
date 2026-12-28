'use strict';
// Горячий воздух: настоящий расчёт течения на сетке 256x150 (клетка = 4 точки экрана).
// Воздух поднимается от железа, закручивается и обтекает препятствия (цифры температуры).
class Air {
  constructor(w = 256, h = 150) {
    this.w = w; this.h = h;
    const f = () => new Float32Array(w * h);
    this.u = f(); this.v = f(); this.smoke = f(); this.heat = f(); // heat = дым * температура
    this.solid = new Uint8Array(w * h);
    this.p = f(); this.div = f(); this.curl = f();
    this.tmp = [f(), f(), f(), f()];
  }

  /** Подмешивает дым с температурой degrees в клетку и толкает её вверх. */
  add(x, y, amount, degrees, lift) {
    const i = y * this.w + x;
    this.smoke[i] += amount;
    this.heat[i] += amount * degrees;
    this.v[i] -= lift;
  }

  step(dt) {
    this.forces(dt);
    this.project(18);
    this.advect(dt);
  }

  forces(dt) {
    const { w, h, u, v, smoke, heat, curl, solid } = this;
    for (let y = 1; y < h - 1; y++)
      for (let i = y * w + 1, e = y * w + w - 1; i < e; i++)
        curl[i] = (v[i + 1] - v[i - 1] - u[i + w] + u[i - w]) * 0.5;
    for (let y = 2; y < h - 2; y++)
      for (let i = y * w + 2, e = y * w + w - 2; i < e; i++) {
        const gx = Math.abs(curl[i + 1]) - Math.abs(curl[i - 1]);
        const gy = Math.abs(curl[i + w]) - Math.abs(curl[i - w]);
        const k = 7 * dt * curl[i] / (Math.hypot(gx, gy) + 1e-3);
        u[i] += gy * k;
        v[i] -= gx * k;
        const s = smoke[i];
        if (s > 0.002) v[i] -= dt * (55 + 2.6 * Math.max(0, heat[i] / s - 35)) * Math.min(1.5, s);
      }
    for (let i = 0; i < solid.length; i++) if (solid[i]) u[i] = v[i] = 0;
  }

  /** Делает течение несжимаемым. Верх открыт, бока и дно закрыты. */
  project(rounds) {
    const { w, h, u, v, p, div, solid } = this;
    for (let y = 1; y < h - 1; y++)
      for (let i = y * w + 1, e = y * w + w - 1; i < e; i++)
        div[i] = (u[i + 1] - u[i - 1] + v[i + w] - v[i - w]) * 0.5;
    for (let n = 0; n < rounds; n++) {
      for (let y = 1; y < h - 1; y++)
        for (let x = 1 + ((y + n) & 1), r = y * w; x < w - 1; x += 2) {
          const i = r + x;
          if (solid[i]) continue;
          const c = p[i];
          const l = solid[i - 1] || x === 1 ? c : p[i - 1], q = solid[i + 1] || x === w - 2 ? c : p[i + 1];
          const t = solid[i - w] ? c : p[i - w], b = solid[i + w] || y === h - 2 ? c : p[i + w];
          p[i] = c + 1.6 * ((l + q + t + b - div[i]) * 0.25 - c);
        }
    }
    for (let y = 1; y < h - 1; y++)
      for (let i = y * w + 1, e = y * w + w - 1; i < e; i++) {
        if (solid[i]) continue;
        u[i] -= ((solid[i + 1] ? p[i] : p[i + 1]) - (solid[i - 1] ? p[i] : p[i - 1])) * 0.5;
        v[i] -= ((solid[i + w] ? p[i] : p[i + w]) - (solid[i - w] ? p[i] : p[i - w])) * 0.5;
      }
  }

  advect(dt) {
    const { w, h, u, v, smoke, heat, solid } = this, [nu, nv, ns, nh] = this.tmp;
    const slow = Math.exp(-0.35 * dt), fade = Math.exp(-0.5 * dt);
    for (let y = 1; y < h - 1; y++)
      for (let x = 1; x < w - 1; x++) {
        const i = y * w + x;
        if (solid[i]) { nu[i] = nv[i] = ns[i] = nh[i] = 0; continue; }
        const px = Math.min(w - 1.01, Math.max(0, x - dt * u[i])), py = Math.min(h - 1.01, Math.max(0, y - dt * v[i]));
        const x0 = px | 0, y0 = py | 0, fx = px - x0, fy = py - y0, a = y0 * w + x0;
        const k0 = (1 - fx) * (1 - fy), k1 = fx * (1 - fy), k2 = (1 - fx) * fy, k3 = fx * fy;
        const at = f => f[a] * k0 + f[a + 1] * k1 + f[a + w] * k2 + f[a + w + 1] * k3;
        nu[i] = at(u) * slow; nv[i] = at(v) * slow;
        ns[i] = at(smoke) * fade; nh[i] = at(heat) * fade;
      }
    this.tmp = [u, v, smoke, heat];
    [this.u, this.v, this.smoke, this.heat] = [nu, nv, ns, nh];
  }
}
