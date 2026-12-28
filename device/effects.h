// Пламя, искры, вентиляторы и блик на полосках силами самого экрана. Компьютер шлёт только настройки
// и один раз готовые слои вентиляторов; формулы те же, что в src/Widgets/Heat.cs: меняете там, меняйте и тут.
//
// "MPFX" + u32 длина + fx_head, искры, блики, вентиляторы (src/Live/ScreenEffects.cs).
// Пламя и искры рисуются в нижнем слое 512x300 (его растягивает блок дисплея), вентиляторы и блики
// поверх переднего слоя. Пустое сообщение (без пламени, вентиляторов и бликов) всё это выключает.

#define FX_FANS 4
#define FX_SHEENS 8
#define FX_SPARKS 70
#define FIRE_W 160
#define FIRE_H 94
#define BACK_W 512
#define BACK_H 300
#define FAN_SIDE 640

struct __attribute__((packed)) fx_head {
    uint8_t flame, sparks, sheens, fans;
    float part;
    uint8_t color[3], hot[3], ember[3]; // синий, зелёный, красный
    int16_t x, y, w, h;                 // где стоит элемент пламени
};
struct __attribute__((packed)) fx_spark { float x, period, start, size, wind; };
struct __attribute__((packed)) fx_sheen { uint16_t x, y, w, h, filled; };
// За вентилятором идут sprites картинок: u8 номер (0 свет под, 1 лопасти, 2 всё сверху, 3 огни),
// u16 сторона, u32 длина и пиксели со сжатием повторов (BGRA, цвет уже умножен на прозрачность).
struct __attribute__((packed)) fx_fan { int16_t cx, cy; float speed; uint8_t sprites; };

struct sprite { uint32_t *pixels; int side; };
struct fan {
    struct fx_fan at;
    struct sprite layer[4];
    double speed, angle, light, time; // инерция: обороты набираются и спадают плавно
};
struct effects {
    struct fx_head head;
    struct fx_spark spark[FX_SPARKS];
    struct fx_sheen sheen[FX_SHEENS];
    struct fx_fan fan[FX_FANS];
};
static struct effects fx_next;                   // пришло, ждёт своего слоя
static int fx_pending;
static struct fx_head fx_shown;                  // то, что сейчас на переднем слое
static struct fx_sheen fx_sheens[FX_SHEENS];
static struct fan fx_fans[FX_FANS];
// Для нижнего слоя своя копия под замком слоёв.
static struct { struct fx_head head; struct fx_spark spark[FX_SPARKS]; } fx_back;
static double flame_time, fan_time, fan_wait, fan_waited;
static int flame_frames, fan_frames;

// ---------------------------------------------------------------- пламя и искры

static float sine_table[4097], pow155[1025], ember_alpha[256];

static void fx_tables(void) {
    for (int i = 0; i <= 4096; i++) sine_table[i] = sinf(i * 6.28318531f / 4096);
    for (int i = 0; i <= 1024; i++) pow155[i] = powf(i / 1024.0f, 1.55f);
    for (int i = 0; i < 256; i++) { // яркость искры по квадрату расстояния от центра (0..1)
        float r = sqrtf((i + 0.5f) / 256);
        float s = (r - 1) / -0.25f;
        s = s < 0 ? 0 : s > 1 ? 1 : s;
        ember_alpha[i] = (0.95f * expf(-r * r / (2 * 0.13f * 0.13f)) + 0.38f * expf(-r * r / (2 * 0.36f * 0.36f))) * s * s * (3 - 2 * s);
    }
}

static inline float wave_sin(float a) {
    float t = a * (4096 / 6.28318531f);
    int i = (int)floorf(t);
    float part = t - i;
    i &= 4095;
    return sine_table[i] + (sine_table[i + 1] - sine_table[i]) * part;
}

static float smooth_step(float from, float to, float x) {
    x = (x - from) / (to - from);
    x = x < 0 ? 0 : x > 1 ? 1 : x;
    return x * x * (3 - 2 * x);
}

// Смесь двух пикселей: доля второго w из 256.
static inline uint32_t lerp_pixel(uint32_t a, uint32_t b, uint32_t w) {
    uint32_t rb = (a & 0x00ff00ffu) * (256 - w) + (b & 0x00ff00ffu) * w;
    uint32_t ag = ((a >> 8) & 0x00ff00ffu) * (256 - w) + ((b >> 8) & 0x00ff00ffu) * w;
    return ((rb >> 8) & 0x00ff00ffu) | (ag & 0xff00ff00u);
}

// Пиксель с умноженным на прозрачность цветом поверх другого.
static inline uint32_t add_pixel(uint32_t to, uint32_t from) {
    uint32_t a = from >> 24;
    if (!a) return to;
    if (a == 255) return from;
    uint32_t left = 256 - a - (a >> 7);
    uint32_t rb = ((to & 0x00ff00ffu) * left >> 8) & 0x00ff00ffu;
    uint32_t ag = (((to >> 8) & 0x00ff00ffu) * left) & 0xff00ff00u;
    return from + (rb | ag);
}

static void flame_small(uint32_t *out, const struct fx_head *f, float time) {
    float part = f->part;
    float breath = 1 + 0.12f * smooth_step(0.75f, 1, part) * sinf(time * 2.4f);
    float height = (0.62f + 0.45f * part) * breath, power = 0.62f + 0.33f * part;
    static float edge[FIRE_W];
    static int ready;
    if (!ready)
        for (int x = 0; x < FIRE_W; x++) edge[x] = 0.8f + 0.2f * cosf(((x + 0.5f) / FIRE_W - 0.5f) * 3.14159265f * 1.1f);
    ready = 1;
    float climbing = time * (0.22f + 0.3f * part);
    // Долго идущее время приводим к одному обороту, чтобы не терять точность.
    float t1 = fmodf(time * 0.13f, 6.28318531f), t2 = fmodf(time * 0.21f, 6.28318531f);
    for (int y = 0; y < FIRE_H; y++) {
        float up = 1 - (y + 0.5f) / FIRE_H;
        float climb = up * 3.2f - climbing;
        for (int x = 0; x < FIRE_W; x++) {
            float u = (x + 0.5f) / FIRE_W;
            uint32_t pixel = 0;
            float bend = 0.5f * wave_sin(u * 5 + climb * 1.7f + t1) + 0.3f * wave_sin(u * 11 - climb * 2.3f + 1.7f);
            float noise = 0.5f + 0.28f * wave_sin(u * 8.5f + bend * 2.6f + t2) + 0.22f * wave_sin(climb * 3.1f + bend * 3.4f + u * 3);
            float level = 1 - up / (height * edge[x] * (0.62f + 0.6f * noise));
            if (level > 0) {
                if (level > 1) level = 1;
                float k = power * pow155[(int)(level * 1024)] * (0.72f + 0.4f * noise);
                float dither = ((x * 73 ^ y * 151) & 15) / 16.0f;
                float a = k < 0 ? 0 : k > 0.92f ? 0.92f : k;
                float square = level * level, core = square * square * (0.3f + 0.5f * part);
                pixel = (uint32_t)(a * 255 + dither) << 24;
                for (int c = 0; c < 3; c++) {
                    int tone = (int)(f->color[c] + (f->hot[c] - f->color[c]) * core);
                    pixel |= (uint32_t)(a * tone + dither) << (8 * c);
                }
            }
            out[y * FIRE_W + x] = pixel;
        }
    }
}

static void ember(uint32_t *image, float sx, float sy, float d, const uint8_t *color, float alpha) {
    // Искра в половинном размере: каждая точка — среднее из четырёх точек экрана.
    float half = d / 2, scale = 1 / (half * half);
    int x0 = (int)floorf((sx - half) / 2), x1 = (int)floorf((sx + half) / 2);
    int y0 = (int)floorf((sy - half) / 2), y1 = (int)floorf((sy + half) / 2);
    for (int y = y0 < 0 ? 0 : y0; y <= y1 && y < BACK_H; y++)
        for (int x = x0 < 0 ? 0 : x0; x <= x1 && x < BACK_W; x++) {
            float sum = 0;
            for (int k = 0; k < 4; k++) {
                float dx = 2 * x + 0.5f + (k & 1) - sx, dy = 2 * y + 0.5f + (k >> 1) - sy;
                float q = (dx * dx + dy * dy) * scale;
                if (q < 1) sum += ember_alpha[(int)(q * 256)];
            }
            if (sum <= 0) continue;
            float a = sum / 4 * alpha;
            if (a > 1) a = 1;
            uint32_t from = (uint32_t)(a * 255) << 24;
            for (int c = 0; c < 3; c++) from |= (uint32_t)(a * color[c]) << (8 * c);
            image[y * BACK_W + x] = add_pixel(image[y * BACK_W + x], from);
        }
}

// Нижний слой целиком: переход цвета, пламя, искры.
static void flame_draw(uint32_t *out, const uint8_t *top, const uint8_t *bottom, double seconds) {
    static uint32_t small[FIRE_W * FIRE_H], image[BACK_W * BACK_H], row[FIRE_W + 1];
    static uint16_t column[BACK_W], weight[BACK_W];
    static int mapped_x, mapped_w;
    const struct fx_head *f = &fx_back.head;
    float time = (float)seconds;
    flame_small(small, f, time);
    // Как на компьютере: пламя чуть шире и выше своего элемента, растянуто плавно.
    float left = f->x - 6, up = f->y - 6, width = f->w + 12, tall = f->h + 12;
    if (mapped_x != f->x || mapped_w != f->w) {
        for (int x = 0; x < BACK_W; x++) {
            float at = (2 * x + 1 - left) * FIRE_W / width - 0.5f;
            at = at < 0 ? 0 : at > FIRE_W - 1 ? FIRE_W - 1 : at;
            column[x] = (uint16_t)at;
            weight[x] = (uint16_t)((at - column[x]) * 256);
        }
        mapped_x = f->x;
        mapped_w = f->w;
    }
    for (int y = 0; y < BACK_H; y++) {
        float t = (float)y / BACK_H;
        uint32_t back = 0xff000000u;
        for (int c = 0; c < 3; c++) back |= (uint32_t)(top[c] + (bottom[c] - top[c]) * t) << (8 * c);
        uint32_t *line = image + y * BACK_W;
        float at = (2 * y + 1 - up) * FIRE_H / tall - 0.5f;
        if (2 * y + 1 < f->y || 2 * y + 1 >= f->y + f->h) { for (int x = 0; x < BACK_W; x++) line[x] = back; continue; }
        at = at < 0 ? 0 : at > FIRE_H - 1 ? FIRE_H - 1 : at;
        int a = (int)at, b = a + 1 < FIRE_H ? a + 1 : a;
        uint32_t w = (uint32_t)((at - a) * 256), any = 0;
        for (int x = 0; x < FIRE_W; x++) any |= row[x] = lerp_pixel(small[a * FIRE_W + x], small[b * FIRE_W + x], w);
        row[FIRE_W] = row[FIRE_W - 1];
        if (!any) { for (int x = 0; x < BACK_W; x++) line[x] = back; continue; }
        for (int x = 0; x < BACK_W; x++)
            line[x] = add_pixel(back, lerp_pixel(row[column[x]], row[column[x] + 1], weight[x]));
    }
    // Чем горячее, тем больше искр и тем выше они поднимаются; каждая вьётся, мерцает и гаснет.
    for (int i = 0; i < f->sparks; i++) {
        const struct fx_spark *s = &fx_back.spark[i];
        float strength = smooth_step(0, 0.12f, f->part - i / (float)FX_SPARKS * 0.85f);
        if (strength <= 0) continue;
        float life = (float)fmod(s->start + seconds / s->period, 1);
        float rest = 1 - life;
        float rise = f->h * (0.35f + 0.6f * f->part) * (1 - rest * sqrtf(rest));
        float sway = 26 * life * sinf(life * 7 + s->wind) + 9 * sinf(life * 17 + s->wind * 2);
        float fade = smooth_step(0, 0.08f, life) * smooth_step(1, 0.45f, life) * (0.75f + 0.25f * (float)sin(seconds * 9 + s->wind * 5));
        float d = s->size * (1.15f - 0.6f * life);
        ember(image, f->x + s->x * f->w + sway, f->y + f->h + 6 - rise, d, f->ember, strength * fade);
    }
    memcpy(out, image, sizeof image);
}

// ---------------------------------------------------------------- вентиляторы и блики

static int sprite_read(struct sprite *s, int side, const uint8_t *p, uint32_t bytes) {
    if (side < 1 || side > FAN_SIDE) return 0;
    if (s->side != side) {
        free(s->pixels);
        s->pixels = malloc((size_t)side * side * 4);
        s->side = s->pixels ? side : 0;
        if (!s->pixels) return 0;
    }
    const uint8_t *end = p + bytes;
    for (int at = 0, total = side * side; at < total;) {
        uint16_t n;
        if (end - p < 2) return 0;
        memcpy(&n, p, 2);
        p += 2;
        int length = n & 0x7fff;
        uint32_t size = n & 0x8000 ? 4 : (uint32_t)length * 4;
        if (!length || at + length > total || (uint32_t)(end - p) < size) return 0;
        if (n & 0x8000) { uint32_t pixel; memcpy(&pixel, p, 4); for (int i = 0; i < length; i++) s->pixels[at + i] = pixel; }
        else memcpy(s->pixels + at, p, size);
        p += size;
        at += length;
    }
    return 1;
}

// Разбирает "MPFX". Картинки меняются сразу, остальное применит fx_take вместе со слоем.
static int fx_parse(const uint8_t *p, const uint8_t *end) {
    struct effects *e = &fx_next;
    if (end - p < (int)sizeof e->head) return 0;
    memcpy(&e->head, p, sizeof e->head);
    p += sizeof e->head;
    if (e->head.sparks > FX_SPARKS || e->head.sheens > FX_SHEENS || e->head.fans > FX_FANS) return 0;
    size_t sparks = e->head.sparks * sizeof e->spark[0], sheens = e->head.sheens * sizeof e->sheen[0];
    if ((size_t)(end - p) < sparks + sheens) return 0;
    memcpy(e->spark, p, sparks);
    p += sparks;
    memcpy(e->sheen, p, sheens);
    p += sheens;
    for (int i = 0; i < e->head.fans; i++) {
        if (end - p < (int)sizeof e->fan[0]) return 0;
        memcpy(&e->fan[i], p, sizeof e->fan[0]);
        p += sizeof e->fan[0];
        for (int k = 0; k < e->fan[i].sprites; k++) {
            uint16_t side;
            uint32_t bytes;
            if (end - p < 7 || p[0] > 3) return 0;
            int which = p[0];
            memcpy(&side, p + 1, 2);
            memcpy(&bytes, p + 3, 4);
            p += 7;
            if ((uint32_t)(end - p) < bytes || !sprite_read(&fx_fans[i].layer[which], side, p, bytes)) return 0;
            p += bytes;
        }
    }
    fx_pending = 1;
    return 1;
}

// Новые настройки становятся текущими. 1 — поменялись места: передний слой надо собрать заново.
// Вызывать под items_lock.
static int fx_take(void) {
    if (!fx_pending) return 0;
    fx_pending = 0;
    const struct fx_head *h = &fx_next.head;
    int moved = h->fans != fx_shown.fans || h->sheens != fx_shown.sheens;
    for (int i = 0; i < h->fans; i++) {
        if (fx_fans[i].at.cx != fx_next.fan[i].cx || fx_fans[i].at.cy != fx_next.fan[i].cy) moved = 1;
        if (i >= fx_shown.fans) fx_fans[i].speed = -1;
        fx_fans[i].at = fx_next.fan[i];
    }
    fx_shown = *h;
    memcpy(fx_sheens, fx_next.sheen, sizeof fx_sheens);
    pthread_mutex_lock(&layers.lock);
    fx_back.head = *h;
    memcpy(fx_back.spark, fx_next.spark, sizeof fx_back.spark);
    pthread_mutex_unlock(&layers.lock);
    return moved;
}

static void fx_clear(void) {
    fx_pending = 0;
    memset(&fx_shown, 0, sizeof fx_shown);
    pthread_mutex_lock(&layers.lock);
    memset(&fx_back.head, 0, sizeof fx_back.head);
    pthread_mutex_unlock(&layers.lock);
}

static int fan_side(const struct fan *f) { return f->layer[0].side; }

// Прямоугольник вентилятора на экране (свет под ним самый широкий). 0 — картинок ещё нет.
static int fan_box(const struct fan *f, int *x0, int *y0, int *x1, int *y1) {
    int side = fan_side(f);
    for (int k = 0; k < 4; k++) if (!f->layer[k].side || f->layer[k].side > side) return 0;
    *x0 = f->at.cx - side / 2;
    *y0 = f->at.cy - side / 2;
    *x1 = *x0 + side;
    *y1 = *y0 + side;
    if (*x0 < 0) *x0 = 0;
    if (*y0 < 0) *y0 = 0;
    if (*x1 > 1024) *x1 = 1024;
    if (*y1 > 600) *y1 = 600;
    return *x0 < *x1 && *y0 < *y1;
}

// Неподвижный слой с центром в центре вентилятора.
static void put_still(uint32_t *to, const struct sprite *s, int left, int top, int x0, int y0, int x1, int y1, int width) {
    for (int y = y0; y < y1; y++) {
        int sy = y - top;
        if (sy < 0 || sy >= s->side) continue;
        int a = x0 > left ? x0 : left, b = x1 < left + s->side ? x1 : left + s->side;
        const uint32_t *from = s->pixels + sy * s->side - left;
        uint32_t *line = to + (y - y0) * width - x0;
        for (int x = a; x < b; x++) line[x] = add_pixel(line[x], from[x]);
    }
}

// Повёрнутый слой. Точки считаются только в кольце от inner до outer (в долях половины стороны).
static void put_turned(uint32_t *to, const struct sprite *s, float cx, float cy, float degrees, float inner, float outer,
                       int x0, int y0, int x1, int y1, int width) {
    float a = degrees * 3.14159265f / 180, ca = cosf(a), sa = sinf(a);
    float half = s->side / 2.0f, far = outer * half, near = inner * half;
    int du = (int)(ca * 65536), dv = (int)(-sa * 65536);
    for (int y = y0; y < y1; y++) {
        float dy = y + 0.5f - cy;
        float reach = far * far - dy * dy;
        if (reach <= 0) continue;
        reach = sqrtf(reach);
        float hole = near * near - dy * dy;
        hole = hole > 0 ? sqrtf(hole) : 0;
        for (int piece = 0; piece < (hole > 0 ? 2 : 1); piece++) {
            float from = piece ? hole : -reach, until = !piece && hole > 0 ? -hole : reach;
            int begin = (int)floorf(cx + from), end = (int)ceilf(cx + until);
            if (begin < x0) begin = x0;
            if (end > x1) end = x1;
            if (begin >= end) continue;
            float dx = begin + 0.5f - cx;
            int u = (int)((ca * dx + sa * dy + half - 0.5f) * 65536);
            int v = (int)((-sa * dx + ca * dy + half - 0.5f) * 65536);
            uint32_t *line = to + (y - y0) * width - x0;
            for (int x = begin; x < end; x++, u += du, v += dv) {
                int iu = u >> 16, iv = v >> 16;
                if ((unsigned)iu >= (unsigned)(s->side - 1) || (unsigned)iv >= (unsigned)(s->side - 1)) continue;
                const uint32_t *p = s->pixels + iv * s->side + iu;
                if (!(p[0] | p[1] | p[s->side] | p[s->side + 1])) continue;
                uint32_t wu = (u >> 8) & 255, wv = (v >> 8) & 255;
                line[x] = add_pixel(line[x], lerp_pixel(lerp_pixel(p[0], p[1], wu), lerp_pixel(p[s->side], p[s->side + 1], wu), wv));
            }
        }
    }
}

// Рисует вентилятор поверх собранного слоя в пределах прямоугольника.
static void fan_draw(const struct fan *f, uint32_t *screen, int x0, int y0, int x1, int y1) {
    int bx0, by0, bx1, by1;
    if (!fan_box(f, &bx0, &by0, &bx1, &by1)) return;
    if (x0 < bx0) x0 = bx0;
    if (y0 < by0) y0 = by0;
    if (x1 > bx1) x1 = bx1;
    if (y1 > by1) y1 = by1;
    if (x0 >= x1 || y0 >= y1) return;
    static uint32_t work[FAN_SIDE * FAN_SIDE], inverse[256];
    static int ready;
    if (!ready)
        for (int i = 1; i < 256; i++) inverse[i] = (255u << 16) / i;
    ready = 1;
    int width = x1 - x0;
    // Слой хранит обычный цвет, а складываем с умноженным на прозрачность.
    for (int y = y0; y < y1; y++) {
        const uint32_t *from = screen + y * 1024 + x0;
        uint32_t *to = work + (y - y0) * width;
        for (int x = 0; x < width; x++) {
            uint32_t p = from[x], a = p >> 24, k = a + (a >> 7);
            to[x] = a == 255 ? p : (a << 24) | ((((p & 0x00ff00ffu) * k) >> 8) & 0x00ff00ffu) | ((((p & 0x0000ff00u) * k) >> 8) & 0x0000ff00u);
        }
    }
    const struct sprite *under = &f->layer[0], *rotor = &f->layer[1], *over = &f->layer[2], *lights = &f->layer[3];
    put_still(work, under, f->at.cx - under->side / 2, f->at.cy - under->side / 2, x0, y0, x1, y1, width);
    put_turned(work, rotor, f->at.cx, f->at.cy, (float)f->angle, 0, 0.86f, x0, y0, x1, y1, width);
    put_still(work, over, f->at.cx - over->side / 2, f->at.cy - over->side / 2, x0, y0, x1, y1, width);
    put_turned(work, lights, f->at.cx, f->at.cy, (float)f->light, 0.78f, 1.0f, x0, y0, x1, y1, width);
    for (int y = y0; y < y1; y++) {
        const uint32_t *from = work + (y - y0) * width;
        uint32_t *to = screen + y * 1024 + x0;
        for (int x = 0; x < width; x++) {
            uint32_t p = from[x], a = p >> 24;
            if (a == 255 || !a) { to[x] = p; continue; }
            uint32_t k = inverse[a], out = a << 24;
            for (int c = 0; c < 24; c += 8) {
                uint32_t value = (((p >> c) & 255) * k) >> 16;
                out |= (value > 255 ? 255 : value) << c;
            }
            to[x] = out;
        }
    }
}

// Обороты и огни набираются и спадают плавно, как у настоящего.
static void fan_step(struct fan *f, double time) {
    double passed = time - f->time;
    passed = passed < 0 ? 0 : passed > 0.1 ? 0.1 : passed;
    f->time = time;
    double target = f->at.speed;
    f->speed = f->speed < 0 ? target : f->speed + (target - f->speed) * (1 - exp(-passed / 0.9));
    double turn = f->speed < 0.01 ? 0 : 0.12 + (1.5 - 0.12) * f->speed;
    f->angle = fmod(f->angle + passed * 360 * turn, 360);
    f->light = fmod(f->light + passed * (40 + 150 * f->speed), 360);
}

// Пробегающий по залитой части полоски блик.
static void sheen_draw(const struct fx_sheen *s, uint32_t *screen, double time, int x0, int y0, int x1, int y1) {
    static const uint8_t white[3] = {255, 255, 255};
    float at = (float)fmod(time * 0.35, 1) * (s->w + 160) - 80, middle = s->x + at, level = s->y + s->h / 2.0f, r = s->h / 2.0f;
    if (x0 < s->x) x0 = s->x;
    if (y0 < s->y) y0 = s->y;
    if (x1 > s->x + s->filled) x1 = s->x + s->filled;
    if (y1 > s->y + s->h) y1 = s->y + s->h;
    if (x0 < (int)middle - 70) x0 = (int)middle - 70;
    if (x1 > (int)middle + 71) x1 = (int)middle + 71;
    for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++) {
            float px = x + 0.5f, py = y + 0.5f;
            float end = px < s->x + r ? s->x + r : px > s->x + s->filled - r ? s->x + s->filled - r : px;
            float inside = r + 0.5f - sqrtf((px - end) * (px - end) + (py - level) * (py - level));
            if (inside <= 0) continue;
            float dx = (px - middle) / 70, dy = (py - level) / (1.5f * s->h);
            float q = sqrtf(dx * dx + dy * dy);
            if (q >= 1) continue;
            float a = 0.55f * smooth_step(1, 0, q) * (inside > 1 ? 1 : inside);
            screen[y * 1024 + x] = over(screen[y * 1024 + x], white, (unsigned)(a * 255));
        }
}

// Всё из этого файла, что лежит поверх переднего слоя, в пределах прямоугольника.
static void fx_over(uint32_t *screen, int x0, int y0, int x1, int y1) {
    for (int i = 0; i < fx_shown.fans; i++) fan_draw(&fx_fans[i], screen, x0, y0, x1, y1);
    double time = now() - layers.start;
    for (int i = 0; i < fx_shown.sheens; i++) sheen_draw(&fx_sheens[i], screen, time, x0, y0, x1, y1);
}
