// Полоски и графики, которые двигает сам экран. Компьютер рисует в переднем слое только их подложку,
// а значения присылает отдельно: "MPIT" + u32 длина + список. Экран плавно доводит полоски до нового
// значения и непрерывно прокручивает графики.
//
// Список: u16 сколько; каждый: u8 вид (0 полоска, 1 график), u8 цвет b,g,r, u16 x,y,w,h, затем
// у полоски u16 значение 0..10000; у графика u8 точек, u8 «добавилась новая», точки u16 0..10000.
#define ITEMS 96
#define POINTS 120
#define PERIOD 1.0 // показания приходят раз в секунду

struct item {
    uint8_t kind, color[3], count, shifted;
    uint16_t x, y, w, h;
    float from, to, shown;
    float values[POINTS];
    double since;
    int settled;
};

static struct {
    struct item list[ITEMS], next[ITEMS];
    int count, next_count, pending;
    uint8_t *composed; // передний слой вместе с полосками и графиками
} items;
static pthread_mutex_t items_lock = PTHREAD_MUTEX_INITIALIZER;

static int items_parse(const uint8_t *p, const uint8_t *end) {
    uint16_t count, value;
    if (end - p < 2) return 0;
    memcpy(&count, p, 2);
    p += 2;
    if (count > ITEMS) return 0;
    for (int i = 0; i < count; i++) {
        struct item *it = &items.next[i];
        memset(it, 0, sizeof *it);
        if (end - p < 12) return 0;
        it->kind = p[0];
        memcpy(it->color, p + 1, 3);
        memcpy(&it->x, p + 4, 2);
        memcpy(&it->y, p + 6, 2);
        memcpy(&it->w, p + 8, 2);
        memcpy(&it->h, p + 10, 2);
        p += 12;
        if (!it->w || !it->h || it->x + it->w > 1024 || it->y + it->h > 600) return 0;
        if (it->kind == 0) {
            if (end - p < 2) return 0;
            memcpy(&value, p, 2);
            p += 2;
            it->to = value / 10000.0f;
        } else {
            if (end - p < 2 || p[0] > POINTS) return 0;
            it->count = p[0];
            it->shifted = p[1];
            p += 2;
            if (end - p < 2 * it->count) return 0;
            for (int k = 0; k < it->count; k++, p += 2) {
                memcpy(&value, p, 2);
                it->values[k] = value / 10000.0f;
            }
        }
    }
    items.next_count = count;
    items.pending = 1;
    return 1;
}

// Новый список становится текущим; полоски продолжают с того места, где стоят. Вызывать под items_lock.
static void items_take(double time, int fresh) {
    if (!items.pending) return;
    for (int i = 0; i < items.next_count; i++) {
        struct item *it = &items.next[i];
        const struct item *old = &items.list[i];
        int same = !fresh && i < items.count && old->kind == it->kind && old->x == it->x && old->y == it->y && old->w == it->w && old->h == it->h;
        it->from = it->shown = same ? old->shown : it->to;
        it->since = time;
        // Тот же график без новой точки не дёргаем заново.
        if (same && it->kind == 1 && !it->shifted) it->since = old->since;
        if (!same) it->shifted = 0;
    }
    memcpy(items.list, items.next, sizeof items.list[0] * items.next_count);
    items.count = items.next_count;
    items.pending = 0;
}

// Накладывает цвет с непрозрачностью a на пиксель с прозрачностью.
static uint32_t over(uint32_t to, const uint8_t *color, unsigned a) {
    unsigned below = (to >> 24) * (255 - a) / 255, alpha = a + below;
    if (!alpha) return 0;
    uint32_t out = alpha << 24;
    for (int c = 0; c < 3; c++) out |= ((color[c] * a + (to >> (8 * c) & 255) * below) / alpha) << (8 * c);
    return out;
}

// Большая часть подложки одного цвета, поэтому прошлый результат почти всегда годится.
struct memo { uint32_t from, to; unsigned alpha; };
static inline void paint(uint32_t *p, struct memo *m, const uint8_t *color, unsigned alpha) {
    if (*p != m->from || alpha != m->alpha) {
        m->from = *p;
        m->alpha = alpha;
        m->to = over(*p, color, alpha);
    }
    *p = m->to;
}

static void graph_draw(uint32_t *screen, const struct item *it, double time) {
    if (it->count < 2) return;
    static float middle[1024], low[1024], high[1024];
    double progress = it->shifted ? (time - it->since) / PERIOD : 1;
    if (progress > 1) progress = 1;
    float step = it->w / (float)(POINTS - 1), last = it->count - 1;
    float first = last - it->w / step - (float)(1 - progress); // номер точки у левого края
    int top = it->y + it->h;
    for (int x = 0; x < it->w; x++) {
        float at[3];
        for (int k = 0; k < 3; k++) {
            float i = first + (x + 0.5f * k) / step;
            if (i < 0 || i > last) { at[k] = -1; continue; }
            int n = (int)i;
            if (n >= it->count - 1) n = it->count - 2;
            float v = it->values[n] + (it->values[n + 1] - it->values[n]) * (i - n);
            at[k] = it->y + it->h - v * (it->h - 4);
        }
        if (at[1] < 0) { middle[x] = -1; continue; }
        if (at[0] < 0) at[0] = at[1];
        if (at[2] < 0) at[2] = at[1];
        middle[x] = at[1];
        low[x] = fminf(at[1], fminf(at[0], at[2])) - 1.5f;
        high[x] = fmaxf(at[1], fmaxf(at[0], at[2])) + 1.5f;
        if (low[x] < top) top = (int)low[x];
    }
    struct memo fill = {1, 0, 0}, line = {1, 0, 0};
    for (int y = top < it->y ? it->y : top; y < it->y + it->h; y++) {
        uint32_t *row = screen + y * 1024 + it->x;
        for (int x = 0; x < it->w; x++) {
            if (middle[x] < 0) continue;
            if (y > middle[x]) paint(&row[x], &fill, it->color, 55);
            float cover = fminf(y + 1 - low[x], high[x] - y);
            if (cover > 0) paint(&row[x], &line, it->color, cover >= 1 ? 255 : (unsigned)(cover * 255));
        }
    }
}

static void bar_draw(uint32_t *screen, const struct item *it) {
    float width = it->w * it->shown;
    int whole = (int)width;
    unsigned part = (unsigned)((width - whole) * 255);
    for (int y = it->y; y < it->y + it->h; y++) {
        uint32_t *row = screen + y * 1024 + it->x;
        uint32_t pixel = 0xff000000u | it->color[0] | it->color[1] << 8 | it->color[2] << 16;
        for (int x = 0; x < whole && x < it->w; x++) row[x] = pixel;
        if (part && whole < it->w) row[whole] = over(row[whole], it->color, part);
    }
}

// Заново собирает прямоугольник элемента: подложка из слоя и сам элемент поверх.
static void item_draw(struct item *it, const uint8_t *front, double time) {
    if (it->kind == 0) {
        double p = (time - it->since) / PERIOD;
        if (p > 1) p = 1;
        it->shown = it->from + (it->to - it->from) * (float)(p * p * (3 - 2 * p));
    }
    for (int y = it->y; y < it->y + it->h; y++)
        memcpy(items.composed + (y * 1024 + it->x) * 4, front + (y * 1024 + it->x) * 4, it->w * 4);
    fx_over((uint32_t *)items.composed, it->x, it->y, it->x + it->w, it->y + it->h);
    if (it->kind == 0) bar_draw((uint32_t *)items.composed, it);
    else graph_draw((uint32_t *)items.composed, it, time);
}

// 0 — элемент уже стоит на месте и перерисовывать его незачем.
static int item_moves(const struct item *it, double time) {
    if (time - it->since >= PERIOD + 0.1) return 0;
    return it->kind == 0 ? it->from != it->to : it->shifted;
}
