// Живая картинка: принимает кадры по USB и показывает их на экране.
// Работает вместо штатной программы, пока та приостановлена. Сама выходит,
// если 5 секунд нет данных, и возвращает прежнюю картинку.
//
// Кадр: "MPCF" + u32 длина (LE) + данные. Длина 0 означает «закончить».
// Данные: плоскости Y, U, V (4:2:0) блоками 4x4 по 8 байт: min, max, 16 индексов по 3 бита.
// "MPCV" + u32 длина + один кадр H.264: его распаковывает видеодекодер процессора (video.h).
// Если декодера нет, отвечает 'X' и ждёт кадры "MPCF".
// "MPCB" + u32 0..255 меняет яркость подсветки.
// "MPSC" и "MPOV": живой фон рисует сам экран, компьютер шлёт только передний слой (layers.h).
// "MPFX": пламя, вентиляторы и блики на полосках тоже рисует сам экран (effects.h).
// Если слои не вышли, отвечает 'N'. Кадр "MPCF" или "MPCV" выключает этот режим.
// На каждый показанный кадр отвечает байтом 'K'.
#include <arm_neon.h>
#include <errno.h>
#include <fcntl.h>
#include <linux/fb.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <termios.h>
#include <time.h>
#include <unistd.h>

#include "video.h"
#include "layers.h"
#include "items.h"

#define W 1024
#define H 600
#define STRIPS (H / 8)
#define Y_SIZE (W / 4 * (H / 4) * 8)
#define C_SIZE (W / 8 * (H / 8) * 8)
#define FRAME (Y_SIZE + 2 * C_SIZE)
#define SLOTS 3

static uint32_t expand[4096]; // 12 бит -> 4 индекса
static uint8_t *slots[SLOTS];
static int filled, shown, finished, frames;
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t changed = PTHREAD_COND_INITIALIZER;

static uint8_t *fb;
static int stride, tty, fbdev;
static struct fb_var_screeninfo var;
static double decode_time, flip_time;
static int page; // рисуем на странице, которую сейчас не видно
static struct termios old;

// Вторая половина кадра рисуется на втором ядре.
static struct { const uint8_t *src; const Picture *picture; uint8_t *dst; int job, done; } half;
static pthread_mutex_t hlock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t hcond = PTHREAD_COND_INITIALIZER;

// Последняя страховка: если что-то зависло, выходим, и штатная программа продолжит работу.
// Загрузка процессора экрана с момента запуска и состояние слоёв: остаётся в /tmp/cast.log для проверки.
static long long busy_at_start, total_at_start;

static void cpu_times(long long *busy, long long *total) {
    long long v[8] = {0};
    FILE *f = fopen("/proc/stat", "r");
    if (f) { if (fscanf(f, "cpu %lld %lld %lld %lld %lld %lld %lld %lld", v, v + 1, v + 2, v + 3, v + 4, v + 5, v + 6, v + 7) < 4) v[0] = 0; fclose(f); }
    *total = 0;
    for (int i = 0; i < 8; i++) *total += v[i];
    *busy = *total - v[3] - v[4];
}

static void copy_lines(const char *from, FILE *to) {
    char line[256];
    FILE *f = fopen(from, "r");
    while (f && fgets(line, sizeof line, f)) fputs(line, to);
    if (f) fclose(f);
}

// Как себя чувствует экран: занятость каждого ядра, частота, температура, свободная память.
// Только цифры между < и >, чтобы не спутать с ответами K, N и X.
static long read_number(const char *path) {
    long value = 0;
    FILE *f = fopen(path, "r");
    if (f) { if (fscanf(f, "%ld", &value) != 1) value = 0; fclose(f); }
    return value;
}

static void send_state(int tty) {
    static long long before[2][2];
    int load[2] = {0, 0};
    FILE *f = fopen("/proc/stat", "r");
    char line[256];
    while (f && fgets(line, sizeof line, f)) {
        int core;
        long long v[8] = {0}, total = 0;
        if (sscanf(line, "cpu%d %lld %lld %lld %lld %lld %lld %lld %lld", &core, v, v + 1, v + 2, v + 3, v + 4, v + 5, v + 6, v + 7) < 5 || core < 0 || core > 1) continue;
        for (int i = 0; i < 8; i++) total += v[i];
        long long busy = total - v[3] - v[4], span = total - before[core][1];
        load[core] = span > 0 ? (int)(100 * (busy - before[core][0]) / span) : 0;
        before[core][0] = busy;
        before[core][1] = total;
    }
    if (f) fclose(f);
    long free_kb = 0;
    f = fopen("/proc/meminfo", "r");
    while (f && fgets(line, sizeof line, f)) if (sscanf(line, "MemAvailable: %ld", &free_kb) == 1) break;
    if (f) fclose(f);
    char text[96];
    int n = snprintf(text, sizeof text, "<%d %d %ld %ld %ld>", load[0], load[1],
                     read_number("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq"),
                     read_number("/sys/class/thermal/thermal_zone0/temp"), free_kb);
    if (write(tty, text, n) < 0) { /* компьютер отключился */ }
}

static void log_state(void) {
    // Последняя собранная картинка переднего слоя: по ней видно, что нарисовал сам экран.
    FILE *picture = items.composed ? fopen("/tmp/composed.raw", "w") : 0;
    if (picture) { // под замком: иначе попадаем между подложкой и вентилятором
        pthread_mutex_lock(&items_lock);
        fwrite(items.composed, 1, 1024 * 600 * 4, picture);
        pthread_mutex_unlock(&items_lock);
        fclose(picture);
    }
    // И нижний слой с пламенем (512x300).
    FILE *flame = fx_back.head.flame && layers.ready > 0 ? fopen("/tmp/flame.raw", "w") : 0;
    if (flame) { // из памяти дисплея напрямую файл пишется с дырами: сначала копия
        static uint8_t copy[BACK_W * BACK_H * 4];
        memcpy(copy, layers.small[layers.back], sizeof copy);
        fwrite(copy, 1, sizeof copy, flame);
        fclose(flame);
    }
    FILE *log = fopen("/tmp/cast.log", "w");
    if (!log) return;
    long long busy, total;
    cpu_times(&busy, &total);
    fprintf(log, "flame %d frames %.1f ms, fan %d frames %.1f ms, wait %.1f ms\n", flame_frames, flame_frames ? flame_time / flame_frames * 1000 : 0,
            fan_frames, fan_frames ? fan_time / fan_frames * 1000 : 0, fan_frames ? fan_waited / fan_frames * 1000 : 0);
    fprintf(log, "layers %d shown %d frames %d cpu %.1f%%\ntemp ", layers.ready, layers.shown, frames,
            total > total_at_start ? 100.0 * (busy - busy_at_start) / (total - total_at_start) : 0);
    copy_lines("/sys/class/thermal/thermal_zone0/temp", log);
    copy_lines("/sys/class/disp/disp/attr/sys", log);
    fclose(log);
}

static void stuck(int sig) {
    (void)sig;
    struct config2 *bg = &layers.bg;
    if (layers.shown) { bg->enable = 0; layer_call(SET_CONFIG2, bg); }
    tcsetattr(tty, TCSANOW, &old);
    _exit(3);
}

static double now(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec + t.tv_nsec / 1e9;
}

// Одна строка блоков плоскости: width / 4 блоков, 4 строки пикселей.
static void plane_row(const uint8_t *src, uint8_t *out, int width) {
    static const uint8_t steps[8] = {0, 37, 73, 110, 146, 183, 219, 255};
    const uint8x8_t k = vld1_u8(steps);
    for (int x = 0; x < width; x += 4, src += 8) {
        uint8x8_t low = vdup_n_u8(src[0]), range = vdup_n_u8(src[1] - src[0]);
        uint8x8_t palette = vadd_u8(low, vrshrn_n_u16(vmull_u8(range, k), 8));
        uint64_t bits;
        memcpy(&bits, src, 8);
        uint32_t a = (uint32_t)(bits >> 16), b = (uint32_t)(bits >> 40);
        uint32x2_t top = {expand[a & 4095], expand[a >> 12 & 4095]};
        uint32x2_t bottom = {expand[b & 4095], expand[b >> 12 & 4095]};
        uint32x2_t p = vreinterpret_u32_u8(vtbl1_u8(palette, vreinterpret_u8_u32(top)));
        uint32x2_t q = vreinterpret_u32_u8(vtbl1_u8(palette, vreinterpret_u8_u32(bottom)));
        vst1_lane_u32((uint32_t *)(out + x), p, 0);
        vst1_lane_u32((uint32_t *)(out + x + width), p, 1);
        vst1_lane_u32((uint32_t *)(out + x + 2 * width), q, 0);
        vst1_lane_u32((uint32_t *)(out + x + 3 * width), q, 1);
    }
}

static void color_row(const uint8_t *y, const uint8_t *u, const uint8_t *v, uint8_t *out) {
    const uint8x8_t mid = vdup_n_u8(128);
    uint8x8x4_t px;
    px.val[3] = vdup_n_u8(255);
    for (int x = 0; x < W; x += 16, y += 16, u += 8, v += 8) {
        int16x8_t cb = vreinterpretq_s16_u16(vsubl_u8(vld1_u8(u), mid));
        int16x8_t cr = vreinterpretq_s16_u16(vsubl_u8(vld1_u8(v), mid));
        int16x8_t r = vrshrq_n_s16(vmulq_n_s16(cr, 90), 6);
        int16x8_t g = vrshrq_n_s16(vmlaq_n_s16(vmulq_n_s16(cb, 22), cr, 46), 6);
        int16x8_t b = vrshrq_n_s16(vmulq_n_s16(cb, 113), 6);
        int16x8x2_t rr = vzipq_s16(r, r), gg = vzipq_s16(g, g), bb = vzipq_s16(b, b);
        for (int i = 0; i < 2; i++) {
            int16x8_t l = vreinterpretq_s16_u16(vmovl_u8(vld1_u8(y + 8 * i)));
            px.val[0] = vqmovun_s16(vaddq_s16(l, bb.val[i]));
            px.val[1] = vqmovun_s16(vsubq_s16(l, gg.val[i]));
            px.val[2] = vqmovun_s16(vaddq_s16(l, rr.val[i]));
            vst4_u8(out, px);
            out += 32;
        }
    }
}

static void decode(const uint8_t *src, uint8_t *dst, int from, int to) {
    uint8_t y[8 * W], u[4 * W / 2], v[4 * W / 2];
    for (int s = from; s < to; s++) {
        plane_row(src + s * 2 * (W / 4 * 8), y, W);
        plane_row(src + (s * 2 + 1) * (W / 4 * 8), y + 4 * W, W);
        plane_row(src + Y_SIZE + s * (W / 8 * 8), u, W / 2);
        plane_row(src + Y_SIZE + C_SIZE + s * (W / 8 * 8), v, W / 2);
        for (int r = 0; r < 8; r++)
            color_row(y + r * W, u + r / 2 * (W / 2), v + r / 2 * (W / 2), dst + (s * 8 + r) * stride);
    }
}

// То же для кадра из видеодекодера: у него цвета BT.709 и яркость 16..235, так сжимает видеокарта.
static void video_row(const uint8_t *y, const uint8_t *u, const uint8_t *v, uint8_t *out) {
    const uint8x8_t mid = vdup_n_u8(128), scale = vdup_n_u8(149);
    const int16x8_t black = vdupq_n_s16(1192);
    uint8x8x4_t px;
    px.val[3] = vdup_n_u8(255);
    for (int x = 0; x < W; x += 16, y += 16, u += 8, v += 8) {
        int16x8_t cb = vreinterpretq_s16_u16(vsubl_u8(vld1_u8(u), mid));
        int16x8_t cr = vreinterpretq_s16_u16(vsubl_u8(vld1_u8(v), mid));
        int16x8_t r = vmulq_n_s16(cr, 115), g = vmlaq_n_s16(vmulq_n_s16(cb, 14), cr, 34), b = vmulq_n_s16(cb, 135);
        int16x8x2_t rr = vzipq_s16(r, r), gg = vzipq_s16(g, g), bb = vzipq_s16(b, b);
        for (int i = 0; i < 2; i++) {
            int16x8_t l = vsubq_s16(vreinterpretq_s16_u16(vshrq_n_u16(vmull_u8(vld1_u8(y + 8 * i), scale), 1)), black);
            px.val[0] = vqrshrun_n_s16(vqaddq_s16(l, bb.val[i]), 6);
            px.val[1] = vqrshrun_n_s16(vqsubq_s16(l, gg.val[i]), 6);
            px.val[2] = vqrshrun_n_s16(vqaddq_s16(l, rr.val[i]), 6);
            vst4_u8(out, px);
            out += 32;
        }
    }
}

static void draw(int from, int to) {
    const Picture *p = half.picture;
    if (!p) { decode(half.src, half.dst, from, to); return; }
    const uint8_t *y = (uint8_t *)p->data[0], *v = (uint8_t *)p->data[1], *u = (uint8_t *)p->data[2];
    for (int r = from * 8; r < to * 8; r++)
        video_row(y + r * p->stride, u + r / 2 * (p->stride / 2), v + r / 2 * (p->stride / 2), half.dst + r * stride);
}

static void *half_thread(void *arg) {
    for (int job = 1;; job++) {
        pthread_mutex_lock(&hlock);
        while (half.job < job) pthread_cond_wait(&hcond, &hlock);
        pthread_mutex_unlock(&hlock);
        draw(STRIPS / 2, STRIPS);
        pthread_mutex_lock(&hlock);
        half.done = job;
        pthread_cond_broadcast(&hcond);
        pthread_mutex_unlock(&hlock);
    }
    return arg;
}

// Рисует кадр двумя ядрами, показывает его и отвечает компьютеру.
static void show(const uint8_t *src, const Picture *picture) {
    double t = now();
    pthread_mutex_lock(&hlock);
    half.src = src; half.picture = picture; half.dst = fb + page * H * stride; half.job++;
    pthread_cond_broadcast(&hcond);
    pthread_mutex_unlock(&hlock);
    draw(0, STRIPS / 2);
    pthread_mutex_lock(&hlock);
    while (half.done < half.job) pthread_cond_wait(&hcond, &hlock);
    pthread_mutex_unlock(&hlock);
    double d = now();
    struct fb_var_screeninfo next = var;
    next.yoffset = page * H;
    ioctl(fbdev, FBIOPAN_DISPLAY, &next);
    page = !page;
    decode_time += d - t;
    flip_time += now() - d;
    frames++;
    if (write(tty, "K", 1) < 0) { /* компьютер отключился: заметит читающий поток */ }
}

static void show_picture(const Picture *p) {
    if (p->stride >= W && p->h >= H) show(0, p);
}

static void pan(int to) {
    struct fb_var_screeninfo next = var;
    next.yoffset = to * H;
    ioctl(fbdev, FBIOPAN_DISPLAY, &next);
    page = !to;
}

// Показывает на видимой странице кусок собранной картинки.
static void present(unsigned x, unsigned y, unsigned w, unsigned h) {
    uint8_t *out = fb + !page * H * stride;
    for (unsigned r = y; r < y + h; r++) memcpy(out + r * stride + x * 4, items.composed + (r * W + x) * 4, w * 4);
}

static void redraw_items(unsigned x, unsigned y, unsigned w, unsigned h, double time) {
    for (int i = 0; i < items.count; i++) {
        struct item *it = &items.list[i];
        if (it->x < x + w && x < it->x + it->w && it->y < y + h && y < it->y + it->h) {
            item_draw(it, layers.front, time);
            present(it->x, it->y, it->w, it->h);
        }
    }
}

// Кусок переднего слоя заново: подложка от компьютера и то, что экран рисует поверх сам.
static void compose(unsigned x, unsigned y, unsigned w, unsigned h) {
    for (unsigned r = y; r < y + h; r++) memcpy(items.composed + (r * W + x) * 4, layers.front + (r * W + x) * 4, w * 4);
    fx_over((uint32_t *)items.composed, x, y, x + w, y + h);
}

// Изменившийся кусок переднего слоя: вместе с полосками и графиками, что лежат в нём.
static void changed_part(unsigned x, unsigned y, unsigned w, unsigned h) {
    compose(x, y, w, h);
    redraw_items(x, y, w, h, now());
    present(x, y, w, h);
}

// Ждёт обновления матрицы, чтобы вентилятор не рвался пополам. Не умеет — сразу вернётся.
static void wait_blank(void) {
    uint32_t screen = 0;
    ioctl(fbdev, FBIO_WAITFORVSYNC, &screen);
}

// Полоски и графики движутся своим потоком: полоски на каждом обновлении матрицы, графики через раз.
static void *items_thread(void *arg) {
    double due = now();
    for (unsigned tick = 0;; tick++) {
        pthread_mutex_lock(&items_lock);
        double time = now();
        for (int i = 0; layers.shown && i < items.count; i++) {
            struct item *it = &items.list[i];
            int moves = item_moves(it, time);
            if ((!moves && it->settled) || (it->kind == 1 && (tick & 1) && moves)) continue;
            item_draw(it, layers.front, time);
            present(it->x, it->y, it->w, it->h);
            it->settled = !moves;
        }
        // Вентиляторы и блики: тридцать раз в секунду.
        if (layers.shown && !(tick & 1) && (fx_shown.fans || fx_shown.sheens)) {
            double from = now();
            for (int i = 0; i < fx_shown.fans; i++) {
                int x0, y0, x1, y1;
                fan_step(&fx_fans[i], from);
                if (!fan_box(&fx_fans[i], &x0, &y0, &x1, &y1)) continue;
                compose(x0, y0, x1 - x0, y1 - y0);
                redraw_items(x0, y0, x1 - x0, y1 - y0, from);
                double paused = now();
                wait_blank();
                fan_wait += now() - paused;
                present(x0, y0, x1 - x0, y1 - y0);
            }
            for (int i = 0; i < fx_shown.sheens; i++) {
                const struct fx_sheen *s = &fx_sheens[i];
                if (s->x + s->w > W || s->y + s->h > H) continue;
                compose(s->x, s->y, s->w, s->h);
                present(s->x, s->y, s->w, s->h);
            }
            fan_time += now() - from - fan_wait;
            fan_waited += fan_wait;
            fan_wait = 0;
            fan_frames++;
        }
        pthread_mutex_unlock(&items_lock);
        due += 1.0 / 58;
        double wait = due - now();
        if (wait > 0) usleep((useconds_t)(wait * 1e6)); else due = now();
    }
    return arg;
}

// Вперёд: старая картинка уезжает влево, новая въезжает справа. back: наоборот. Фон под ними уже новый.
static void slide(int back) {
    double from = now();
    for (;;) {
        double t = (now() - from) / 0.6;
        if (t >= 1) break;
        int shift = (int)(t * t * (3 - 2 * t) * W);
        uint8_t *out = fb + page * H * stride;
        for (int y = 0; y < H; y++) {
            if (back) {
                memcpy(out + y * stride, items.composed + (y * W + W - shift) * 4, shift * 4);
                memcpy(out + y * stride + shift * 4, layers.before + y * W * 4, (W - shift) * 4);
            } else {
                memcpy(out + y * stride, layers.before + (y * W + shift) * 4, (W - shift) * 4);
                memcpy(out + y * stride + (W - shift) * 4, items.composed + y * W * 4, shift * 4);
            }
        }
        pan(page);
        usleep(12000);
    }
}

// Весь кадр заново: при появлении слоя и смене темы.
static void whole(int turn) {
    double time = now();
    compose(0, 0, W, H);
    for (int i = 0; i < items.count; i++) item_draw(&items.list[i], layers.front, time);
    if (turn) slide(turn == 2);
    uint8_t *out = fb + page * H * stride;
    for (int y = 0; y < H; y++) memcpy(out + y * stride, items.composed + y * W * 4, W * 4);
    pan(page);
}

// Передний слой из присланных кусков. Фон под ним крутится своим потоком.
static int overlay(const uint8_t *data, uint32_t length) {
    uint16_t turn;
    if (length < 4 || !layers.on) return 0;
    memcpy(&turn, data, 2);
    int fresh = !layers.shown;
    if (fresh) turn = 0;
    pthread_mutex_lock(&items_lock);
    if (turn) memcpy(layers.before, items.composed, W * H * 4);
    items_take(now(), fresh || turn);
    int moved = fx_take();
    int ok = overlay_unpack(data, data + length, fresh || turn || moved ? 0 : changed_part);
    if (ok) {
        if (fresh || turn || moved) whole(turn);
        else redraw_items(0, 0, W, H, now()); // значения могли измениться и без изменений слоя
    }
    pthread_mutex_unlock(&items_lock);
    if (ok && fresh) scene_show();
    return ok;
}

static void layers_stop(void) {
    pthread_mutex_lock(&items_lock);
    scene_off();
    fx_clear();
    items.count = items.pending = 0;
    pthread_mutex_unlock(&items_lock);
}

static void *show_thread(void *arg) {
    for (;;) {
        pthread_mutex_lock(&lock);
        while (filled == shown && !finished) pthread_cond_wait(&changed, &lock);
        if (filled == shown) { pthread_mutex_unlock(&lock); return arg; }
        const uint8_t *src = slots[shown % SLOTS];
        pthread_mutex_unlock(&lock);
        show(src, 0);
        pthread_mutex_lock(&lock);
        shown++;
        pthread_cond_broadcast(&changed);
        pthread_mutex_unlock(&lock);
    }
}

static int read_all(uint8_t *p, size_t n) {
    while (n) {
        struct pollfd f = {tty, POLLIN, 0};
        if (poll(&f, 1, 5000) <= 0) return 0;
        ssize_t got = read(tty, p, n);
        if (got <= 0) { if (got < 0 && (errno == EINTR || errno == EAGAIN)) continue; return 0; }
        p += got;
        n -= got;
    }
    return 1;
}

static void put(const char *file, const char *text) {
    char path[64];
    snprintf(path, sizeof path, "/sys/kernel/debug/dispdbg/%s", file);
    int f = open(path, O_WRONLY);
    if (f < 0 || write(f, text, strlen(text)) < 0) printf("%s: %s\n", path, strerror(errno));
    if (f >= 0) close(f);
}

// Так же яркость меняет штатная программа.
static void backlight(uint32_t value) {
    char text[16];
    snprintf(text, sizeof text, "%u", value > 255 ? 255 : value);
    put("name", "lcd0");
    put("command", "setbl");
    put("param", text);
    put("start", "1");
}

// Проигрывает ролик из файла (tools/bootanim): u32 длина + один кадр H.264, так до конца файла.
static int play(const char *path, void *before, size_t size) {
    static uint8_t unit[1 << 20];
    FILE *file = fopen(path, "r");
    if (!file) { printf("%s: %s\n", path, strerror(errno)); return 1; }
    uint32_t length;
    int sent = 0;
    double start = now();
    while (fread(&length, 4, 1, file) == 1 && length && length <= sizeof unit && fread(unit, 1, length, file) == length) {
        double wait = start + sent / 58.0 - now();
        if (wait > 0) usleep((useconds_t)(wait * 1e6));
        if (!video_put(unit, length, W, H)) break;
        sent++;
    }
    fclose(file);
    usleep(500000); // декодер дорисовывает последние кадры
    double total = now() - start - 0.5;
    video_close();
    memcpy(fb, before, size);
    ioctl(fbdev, FBIOPAN_DISPLAY, &var);
    printf("played %d shown %d in %.2f s, draw %.1f ms\n", sent, frames, total, frames ? decode_time / frames * 1000 : 0);
    return 0;
}

int main(int argc, char **argv) {
    int playing = argc == 3 && !strcmp(argv[1], "play");
    for (int i = 0; i < 4096; i++)
        expand[i] = (i & 7) | (i >> 3 & 7) << 8 | (i >> 6 & 7) << 16 | (uint32_t)(i >> 9 & 7) << 24;
    cpu_times(&busy_at_start, &total_at_start);
    fbdev = open("/dev/fb0", O_RDWR);
    tty = open(playing ? "/dev/null" : "/dev/ttyGS0", O_RDWR | O_NOCTTY);
    struct fb_fix_screeninfo fix;
    if (fbdev < 0 || tty < 0 || ioctl(fbdev, FBIOGET_VSCREENINFO, &var) || ioctl(fbdev, FBIOGET_FSCREENINFO, &fix)) {
        printf("open failed: %s\n", strerror(errno));
        return 1;
    }
    stride = fix.line_length;
    printf("fb %ux%u virtual %ux%u bpp %u stride %d offsets r%u g%u b%u yoffset %u\n", var.xres, var.yres,
           var.xres_virtual, var.yres_virtual, var.bits_per_pixel, stride, var.red.offset, var.green.offset,
           var.blue.offset, var.yoffset);
    if (var.xres != W || var.yres != H || var.bits_per_pixel != 32 || var.yres_virtual < 2 * H) return 1;
    size_t size = 2 * H * stride;
    fb = mmap(0, size, PROT_READ | PROT_WRITE, MAP_SHARED, fbdev, 0);
    uint8_t *before = malloc(size);
    if (fb == MAP_FAILED || !before) return 1;
    memcpy(before, fb, size);
    for (int i = 0; i < SLOTS; i++) if (!(slots[i] = malloc(FRAME))) return 1;

    if (playing) {
        page = var.yoffset ? 0 : 1;
        pthread_t helper;
        pthread_create(&helper, 0, half_thread, 0);
        alarm(30);
        return play(argv[2], before, size);
    }

    struct termios raw;
    tcgetattr(tty, &old);
    raw = old;
    cfmakeraw(&raw);
    raw.c_cc[VMIN] = 1;
    raw.c_cc[VTIME] = 0;
    tcsetattr(tty, TCSANOW, &raw);

    page = var.yoffset ? 0 : 1;
    items.composed = calloc(1, W * H * 4);
    pthread_t moving;
    if (items.composed) pthread_create(&moving, 0, items_thread, 0);
    pthread_t showing, second;
    pthread_create(&second, 0, half_thread, 0);
    pthread_create(&showing, 0, show_thread, 0);
    signal(SIGALRM, stuck);
    alarm(15);
    const char ready[] = "MINICAST-READY\n";
    if (write(tty, ready, sizeof ready - 1) < 0) return 1;

    static uint8_t unit[1 << 20];
    static uint8_t cards[W * H * 4 + 4096];
    double start = 0;
    const char *why = "timeout";
    for (;;) {
        uint8_t head[8];
        uint32_t length;
        if (!read_all(head, 8)) break;
        memcpy(&length, head + 4, 4);
        if (!memcmp(head, "MPCB", 4)) { backlight(length); continue; }
        if (!memcmp(head, "MPST", 4)) { send_state(tty); continue; }
        if (!memcmp(head, "MPSC", 4)) {
            struct scene scene;
            if (length != sizeof scene || !read_all((uint8_t *)&scene, length)) { why = "bad scene"; break; }
            if (!layers_open() || !items.composed) { if (write(tty, "N", 1) < 0) break; continue; }
            pthread_mutex_lock(&layers.lock);
            layers.scene = scene;
            layers.on = 1;
            pthread_mutex_unlock(&layers.lock);
            continue;
        }
        if (!memcmp(head, "MPIT", 4)) {
            if (length > sizeof cards || !read_all(cards, length)) { why = "bad items"; break; }
            pthread_mutex_lock(&items_lock);
            int parsed = items_parse(cards, cards + length);
            pthread_mutex_unlock(&items_lock);
            if (!parsed) { why = "bad items"; break; }
            continue;
        }
        if (!memcmp(head, "MPFX", 4)) {
            if (length > sizeof cards || !read_all(cards, length)) { why = "bad effects"; break; }
            pthread_mutex_lock(&items_lock);
            int parsed = fx_parse(cards, cards + length);
            pthread_mutex_unlock(&items_lock);
            if (!parsed) { why = "bad effects"; break; }
            continue;
        }
        if (!memcmp(head, "MPOV", 4)) {
            if (length > sizeof cards || !read_all(cards, length)) { why = "bad overlay"; break; }
            alarm(15);
            if (!start) start = now();
            pthread_mutex_lock(&lock); // обычные кадры, если были в очереди, сначала дорисовываем
            while (filled != shown) pthread_cond_wait(&changed, &lock);
            pthread_mutex_unlock(&lock);
            if (overlay(cards, length)) frames++;
            if (write(tty, "K", 1) < 0) break;
            continue;
        }
        if (!memcmp(head, "MPCV", 4)) {
            layers_stop();
            if (!length || length > sizeof unit) { why = "bad length"; break; }
            alarm(15);
            if (!start) start = now();
            if (!read_all(unit, length)) break;
            if (!video_put(unit, length, W, H) && write(tty, "X", 1) < 0) break;
            continue;
        }
        if (memcmp(head, "MPCF", 4)) { why = "bad header"; break; }
        if (!length) { why = "done"; break; }
        if (length != FRAME) { why = "bad length"; break; }
        layers_stop();
        alarm(15);
        if (!start) start = now();
        pthread_mutex_lock(&lock);
        while (filled - shown >= SLOTS) pthread_cond_wait(&changed, &lock);
        uint8_t *slot = slots[filled % SLOTS];
        pthread_mutex_unlock(&lock);
        if (!read_all(slot, length)) break;
        pthread_mutex_lock(&lock);
        filled++;
        pthread_cond_broadcast(&changed);
        pthread_mutex_unlock(&lock);
    }
    pthread_mutex_lock(&lock);
    finished = 1;
    pthread_cond_broadcast(&changed);
    pthread_mutex_unlock(&lock);
    pthread_join(showing, 0);
    video_close();
    log_state();
    layers_stop();
    double total = start ? now() - start : 0;

    memcpy(fb, before, size);
    ioctl(fbdev, FBIOPAN_DISPLAY, &var);
    tcsetattr(tty, TCSANOW, &old);
    printf("end: %s, frames %d in %.2f s = %.1f fps, draw %.1f ms, flip %.1f ms\n", why, frames, total,
           total > 0 ? frames / total : 0, frames ? decode_time / frames * 1000 : 0, frames ? flip_time / frames * 1000 : 0);
    return 0;
}
