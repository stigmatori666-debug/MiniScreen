// ОПЫТ 2: фон растягивает и накладывает под карточки сам блок дисплея (аппаратные слои), без смешивания на ядрах.
// Маленькая картинка 256x150 (свет и искры) лежит в канале 0, карточки с прозрачностью в обычном кадре (канал 1).
// Запуск: layers. Слой карточек с компьютера: "MPFG" + u32 длина + BGRA 1024x600, ответ 'K'.
#include <fcntl.h>
#include <linux/fb.h>
#include <math.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <termios.h>
#include <time.h>
#include <unistd.h>

#define W 1024
#define H 600
#define SW 256
#define SH 150
#define LAYER (W * H * 4)

// Настройки слоя так, как их ждёт драйвер дисплея Allwinner (ядро 5.4).
struct rect { int x, y; unsigned width, height; };
struct rect64 { long long x, y, width, height; };
struct size { unsigned width, height; };
struct lbc { unsigned lossy, rc, pitch, seg; };
struct fb2 {
    int fd; struct size size[3]; unsigned align[3]; int format, color_space, right_fd; bool premultiply;
    struct rect64 crop; int flags, scan, eotf, depth; unsigned fbd, lbc_en; struct lbc lbc;
    int meta_fd; unsigned meta_size, meta_flag;
};
struct info2 {
    int mode; unsigned char z, alpha_mode, alpha; struct rect win; bool three_d; int three_d_mode;
    union { unsigned color; struct fb2 fb; };
    unsigned id;
    struct { bool used; int mode; unsigned rows, cols; int fd; } atw;
    int transform;
    struct { unsigned char en, demo; struct rect win; unsigned char y, u, v, ver, hor; } snr;
};
struct config2 { struct info2 info; bool enable; unsigned channel, layer; };
#define SET_CONFIG2 0x49
#define GET_CONFIG2 0x4a

struct ion_alloc { uint64_t len; uint32_t heaps, flags, fd, unused; };
struct ion_heap { char name[32]; uint32_t type, id, r0, r1, r2; };
struct ion_query { uint32_t count, r0; uint64_t heaps; uint32_t r1, r2; };
#define ION_ALLOC _IOWR('I', 0, struct ion_alloc)
#define ION_QUERY _IOWR('I', 8, struct ion_query)

static int disp, tty = -1, fbdev;
static struct termios old;
static struct config2 bg;
static volatile int done;
static struct fb_var_screeninfo var;

static double now(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec + t.tv_nsec / 1e9;
}

static void cpu_times(long long *busy, long long *total) {
    long long v[8] = {0};
    FILE *f = fopen("/proc/stat", "r");
    if (f) { if (fscanf(f, "cpu %lld %lld %lld %lld %lld %lld %lld %lld", v, v + 1, v + 2, v + 3, v + 4, v + 5, v + 6, v + 7) < 4) v[0] = 0; fclose(f); }
    *total = 0;
    for (int i = 0; i < 8; i++) *total += v[i];
    *busy = *total - v[3] - v[4];
}

static int temperature(void) {
    int t = -1;
    FILE *f = fopen("/sys/class/thermal/thermal_zone0/temp", "r");
    if (f) { if (fscanf(f, "%d", &t) != 1) t = -1; fclose(f); }
    return t > 1000 ? t / 1000 : t;
}

static int layer_call(int command, struct config2 *c) {
    unsigned long args[4] = {0, (unsigned long)c, 1, 0};
    return ioctl(disp, command, args);
}

static void off(void) {
    if (bg.enable) { bg.enable = 0; layer_call(SET_CONFIG2, &bg); }
}

static void stuck(int sig) {
    (void)sig;
    off();
    tcsetattr(tty, TCSANOW, &old);
    _exit(3);
}

static uint32_t *buffer(int heap, int *fd) {
    int ion = open("/dev/ion", O_RDWR);
    struct ion_alloc a = {SW * SH * 4, 1u << heap, 0, 0, 0};
    if (ion < 0 || ioctl(ion, ION_ALLOC, &a)) return 0;
    close(ion);
    *fd = a.fd;
    void *p = mmap(0, SW * SH * 4, PROT_READ | PROT_WRITE, MAP_SHARED, a.fd, 0);
    return p == MAP_FAILED ? 0 : p;
}

// Два пятна света и искры на картинке 256x150; считается в обычной памяти и копируется целиком.
static void draw(uint32_t *out, double time) {
    static uint32_t image[SW * SH];
    static const float color[2][3] = {{45, 212, 191}, {191, 212, 45}};
    float gx[2] = {(float)(SW * (0.5 + 0.42 * sin(time * 0.11))), (float)(SW * (0.5 + 0.45 * cos(time * 0.07 + 2)))};
    float gy[2] = {(float)(SH * (0.45 + 0.4 * cos(time * 0.17))), (float)(SH * (0.6 + 0.35 * sin(time * 0.13 + 1)))};
    static const float radius[2] = {112, 96}, power[2] = {0.34f, 0.26f};
    for (int y = 0; y < SH; y++) {
        float t = (float)y / SH, base[3] = {3 + 7 * t, 7 + 20 * t, 13 + 21 * t};
        for (int x = 0; x < SW; x++) {
            float p[3] = {base[0], base[1], base[2]};
            for (int i = 0; i < 2; i++) {
                float dx = x - gx[i], dy = y - gy[i], q = dx * dx + dy * dy;
                if (q >= radius[i] * radius[i]) continue;
                float d = 1 - sqrtf(q) / radius[i], k = d * d * power[i];
                for (int c = 0; c < 3; c++) p[c] += (color[i][c] - p[c]) * k;
            }
            image[y * SW + x] = 0xff000000u | (unsigned)p[0] << 16 | (unsigned)p[1] << 8 | (unsigned)p[2];
        }
    }
    double seed = 0.137;
    for (int i = 0; i < 36; i++) {
        seed = fmod(seed * 97.31 + 0.618, 1.0);
        float sy = (float)(SH - fmod(SH * fmod(seed * 13.7, 1.0) + time * (2 + 4.5 * seed), SH));
        float sx = (float)(SW * fmod(seed * 7.9, 1.0) + sin(time * 0.4 + i) * 4.5);
        float r = (float)(0.6 + 0.8 * fmod(seed * 3.3, 1.0));
        float a = (float)(0.24 + 0.54 * (0.5 + 0.5 * sin(time * (0.6 + seed) + i)));
        for (int y = (int)(sy - r - 1); y <= (int)(sy + r + 1); y++)
            for (int x = (int)(sx - r - 1); x <= (int)(sx + r + 1); x++) {
                if (x < 0 || x >= SW || y < 0 || y >= SH) continue;
                float dx = x - sx, dy = y - sy, edge = r + 0.5f - sqrtf(dx * dx + dy * dy);
                if (edge <= 0) continue;
                float k = a * (edge > 1 ? 1 : edge);
                uint8_t *p = (uint8_t *)&image[y * SW + x];
                p[0] += (uint8_t)((191 - p[0]) * k); p[1] += (uint8_t)((212 - p[1]) * k); p[2] += (uint8_t)((45 - p[2]) * k);
            }
    }
    memcpy(out, image, sizeof image);
}

static int read_all(uint8_t *p, size_t n) {
    while (n) {
        struct pollfd f = {tty, POLLIN, 0};
        if (poll(&f, 1, 5000) <= 0) return 0;
        ssize_t got = read(tty, p, n);
        if (got <= 0) return 0;
        p += got;
        n -= got;
    }
    return 1;
}

static uint8_t *fb;
static int stride;

// Карточки приходят в невидимую страницу кадра и показываются переключением страницы.
static void *reader(void *arg) {
    static uint8_t cards[LAYER];
    while (!done) {
        uint8_t head[8];
        uint32_t length;
        if (!read_all(head, 8) || memcmp(head, "MPFG", 4)) break;
        memcpy(&length, head + 4, 4);
        if (length != LAYER || !read_all(cards, length)) break;
        struct fb_var_screeninfo next = var;
        ioctl(fbdev, FBIOGET_VSCREENINFO, &next);
        int page = next.yoffset ? 0 : 1;
        for (int y = 0; y < H; y++) memcpy(fb + (page * H + y) * stride, cards + y * W * 4, W * 4);
        next.yoffset = page * H;
        ioctl(fbdev, FBIOPAN_DISPLAY, &next);
        if (write(tty, "K", 1) < 0) break;
    }
    done = 1;
    return arg;
}

int main(void) {
    disp = open("/dev/disp", O_RDWR);
    fbdev = open("/dev/fb0", O_RDWR);
    tty = open("/dev/ttyGS0", O_RDWR | O_NOCTTY);
    struct fb_fix_screeninfo fix;
    if (disp < 0 || fbdev < 0 || tty < 0 || ioctl(fbdev, FBIOGET_VSCREENINFO, &var) || ioctl(fbdev, FBIOGET_FSCREENINFO, &fix)) return 1;
    stride = fix.line_length;
    size_t size = (size_t)2 * H * stride;
    fb = mmap(0, size, PROT_READ | PROT_WRITE, MAP_SHARED, fbdev, 0);
    uint8_t *before = malloc(size);
    if (fb == MAP_FAILED || !before) return 1;
    memcpy(before, fb, size);

    // Сначала убеждаемся, что структуры описаны верно: читаем слой обычного кадра.
    struct config2 ui;
    memset(&ui, 0, sizeof ui);
    ui.channel = 1;
    int got = layer_call(GET_CONFIG2, &ui);
    printf("config %zu bytes, ui: ret %d en %d mode %d z %d alpha %d/%d win %d,%d %ux%u fmt %d fb %ux%u\n", sizeof ui, got, ui.enable,
           ui.info.mode, ui.info.z, ui.info.alpha_mode, ui.info.alpha, ui.info.win.x, ui.info.win.y, ui.info.win.width,
           ui.info.win.height, ui.info.fb.format, ui.info.fb.size[0].width, ui.info.fb.size[0].height);
    if (got < 0 || !ui.enable || ui.info.win.width != W || ui.info.win.height != H) { printf("LAYOUT-BAD\n"); return 2; }

    int heap = -1;
    struct ion_heap heaps[8];
    struct ion_query q = {8, 0, (uintptr_t)heaps, 0, 0};
    int ion = open("/dev/ion", O_RDWR);
    if (ion >= 0 && !ioctl(ion, ION_QUERY, &q))
        for (unsigned i = 0; i < q.count && i < 8; i++) {
            printf("heap %s type %u id %u\n", heaps[i].name, heaps[i].type, heaps[i].id);
            if (heaps[i].type == 0 || heap < 0) heap = (int)heaps[i].id;
        }
    int fd[2];
    uint32_t *small[2] = {0, 0};
    for (int i = 0; i < 2 && heap >= 0; i++) small[i] = buffer(heap, &fd[i]);
    if (!small[0] || !small[1]) { printf("NO-BUFFER\n"); return 2; }

    memset(&bg, 0, sizeof bg);
    bg.channel = 0;
    bg.info.z = 0;
    bg.info.alpha_mode = 1;
    bg.info.alpha = 255;
    bg.info.win = (struct rect){0, 0, W, H};
    for (int i = 0; i < 3; i++) bg.info.fb.size[i] = (struct size){SW, SH};
    bg.info.fb.format = 0; // ARGB
    bg.info.fb.color_space = ui.info.fb.color_space;
    bg.info.fb.crop = (struct rect64){0, 0, (long long)SW << 32, (long long)SH << 32};
    bg.info.fb.right_fd = -1;
    bg.info.fb.meta_fd = -1;

    struct termios raw;
    tcgetattr(tty, &old);
    raw = old;
    cfmakeraw(&raw);
    tcsetattr(tty, TCSANOW, &raw);
    signal(SIGALRM, stuck);
    signal(SIGTERM, stuck);
    alarm(90);

    // Пока карточек нет, кадр целиком прозрачный.
    memset(fb, 0, size);
    int back = 0;
    draw(small[0], 0);
    bg.info.fb.fd = fd[0];
    bg.enable = 1;
    int set = layer_call(SET_CONFIG2, &bg);
    dprintf(tty, "LAYER set %d\n", set);
    if (set < 0) { off(); memcpy(fb, before, size); tcsetattr(tty, TCSANOW, &old); printf("SET-FAILED\n"); return 2; }
    pthread_t reading;
    pthread_create(&reading, 0, reader, 0);
    dprintf(tty, "ANIM-READY\n");

    double start = now(), report = start, spent = 0, due = start;
    int dumped = 0;
    long long b0, t0, b1, t1;
    int frames = 0;
    cpu_times(&b0, &t0);
    while (!done && now() - start < 45) {
        double a = now();
        back = !back;
        draw(small[back], a - start);
        bg.info.fb.fd = fd[back];
        layer_call(SET_CONFIG2, &bg);
        spent += now() - a;
        frames++;
        due += 1.0 / 58; // по кадру на каждое обновление матрицы
        double wait = due - now();
        if (wait > 0) usleep((useconds_t)(wait * 1e6)); else due = now();
        if (!dumped && now() - start > 6) { // что блок дисплея показывает на самом деле
            char line[256];
            FILE *f = fopen("/sys/class/disp/disp/attr/sys", "r");
            while (f && fgets(line, sizeof line, f)) fputs(line, stdout);
            if (f) fclose(f);
            dumped = 1;
        }
        if (now() - report >= 5) {
            cpu_times(&b1, &t1);
            dprintf(tty, "S phase=layers t=%d fps=%.1f draw=%.1f cpu=%.1f temp=%d\n", (int)(now() - start), frames / (now() - report),
                    spent / frames * 1000, 100.0 * (b1 - b0) / (t1 - t0 + 1), temperature());
            report = now(); frames = 0; spent = 0; b0 = b1; t0 = t1;
        }
    }
    done = 1;
    off();
    dprintf(tty, "ANIM-END\n");
    pthread_join(reading, 0);
    memcpy(fb, before, size);
    ioctl(fbdev, FBIOPAN_DISPLAY, &var);
    tcsetattr(tty, TCSANOW, &old);
    printf("end\n");
    return 0;
}
