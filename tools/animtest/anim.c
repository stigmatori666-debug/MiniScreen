// ОПЫТ: живой фон и искры рисует сам экран, компьютер присылает только передний слой (карточки и цифры).
// "anim stat N" — только замеры N секунд (для сравнения с нынешним способом).
// "anim run"    — три этапа: 20 к/с, без ограничения, 30 к/с. Слой: "MPFG" + u32 длина + BGRA 1024x600.
#include <arm_neon.h>
#include <fcntl.h>
#include <linux/fb.h>
#include <math.h>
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

#define W 1024
#define H 600
#define SW 129 // на точку шире и выше: для растягивания
#define SH 76
#define SPARKS 36
#define LAYER (W * H * 4)

static int tty = -1, fbdev, stride, page;
static uint8_t *fb;
static struct fb_var_screeninfo var;
static struct termios old;
static uint8_t small[SH][SW * 4];
static uint8_t *layers[2];
static int front = -1;
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static volatile int done, quit;
static struct { float x, y, size; uint8_t a; } sparks[SPARKS];
static pthread_barrier_t begin, end;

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

static int number_in(const char *path, const char *key) {
    char line[128];
    int value = -1;
    FILE *f = fopen(path, "r");
    if (!f) return -1;
    while (fgets(line, sizeof line, f))
        if (!strncmp(line, key, strlen(key))) { value = atoi(line + strlen(key)); break; }
    fclose(f);
    return value;
}

static int temperature(void) {
    int t = number_in("/sys/class/thermal/thermal_zone0/temp", "");
    return t > 1000 ? t / 1000 : t;
}

// Два пятна света на маленькой картинке поверх тёмного перехода, как в программе на компьютере.
static void background(double time) {
    static const uint8_t color[2][3] = {{191, 212, 45}, {45, 212, 191}}; // B, G, R
    double gx[2] = {128 * (0.5 + 0.42 * sin(time * 0.11)), 128 * (0.5 + 0.45 * cos(time * 0.07 + 2))};
    double gy[2] = {75 * (0.45 + 0.4 * cos(time * 0.17)), 75 * (0.6 + 0.35 * sin(time * 0.13 + 1))};
    static const float radius[2] = {56, 48}, power[2] = {0.34f, 0.26f};
    for (int y = 0; y < SH; y++) {
        float base[3] = {13 + 21.0f * y / SH, 7 + 20.0f * y / SH, 3 + 7.0f * y / SH};
        for (int x = 0; x < SW; x++) {
            float p[3] = {base[0], base[1], base[2]};
            for (int i = 0; i < 2; i++) {
                float dx = x - (float)gx[i], dy = y - (float)gy[i];
                float d = 1 - sqrtf(dx * dx + dy * dy) / radius[i];
                if (d <= 0) continue;
                float k = d * d * power[i];
                for (int c = 0; c < 3; c++) p[c] += (color[i][c] - p[c]) * k;
            }
            for (int c = 0; c < 3; c++) small[y][x * 4 + c] = (uint8_t)p[c];
            small[y][x * 4 + 3] = 255;
        }
    }
    double seed = 0.137;
    for (int i = 0; i < SPARKS; i++) {
        seed = fmod(seed * 97.31 + 0.618, 1.0);
        double speed = 8 + 18 * seed, start = H * fmod(seed * 13.7, 1.0);
        sparks[i].y = (float)(H - fmod(start + time * speed, H));
        sparks[i].x = (float)(W * fmod(seed * 7.9, 1.0) + sin(time * 0.4 + i) * 18);
        sparks[i].size = (float)(1.5 + 2.5 * fmod(seed * 3.3, 1.0));
        sparks[i].a = (uint8_t)(60 + 140 * (0.5 + 0.5 * sin(time * (0.6 + seed) + i)));
    }
}

// Строки from..to: растянуть фон в 8 раз, добавить искры, наложить передний слой, записать в кадр.
static void rows(int from, int to) {
    static const uint8_t ramp[8] = {0, 1, 2, 3, 4, 5, 6, 7};
    const uint8x8_t k = vld1_u8(ramp), rest = vsub_u8(vdup_n_u8(8), k);
    uint8_t line[W * 4] __attribute__((aligned(16))), mixed[SW * 4];
    const uint8_t *layer = front < 0 ? 0 : layers[front];
    uint8_t *out = fb + page * H * stride;
    for (int y = from; y < to; y++) {
        int sy = y / 8, fy = y % 8;
        for (int x = 0; x < SW * 4; x++) mixed[x] = (uint8_t)((small[sy][x] * (8 - fy) + small[sy + 1][x] * fy) >> 3);
        uint8_t planes[4][W] __attribute__((aligned(16)));
        for (int c = 0; c < 4; c++)
            for (int x = 0; x < W / 8; x++)
                vst1_u8(planes[c] + x * 8, vshrn_n_u16(vmlal_u8(vmull_u8(vdup_n_u8(mixed[x * 4 + c]), rest), vdup_n_u8(mixed[x * 4 + 4 + c]), k), 3));
        for (int x = 0; x < W; x += 8) {
            uint8x8x4_t p = {{vld1_u8(planes[0] + x), vld1_u8(planes[1] + x), vld1_u8(planes[2] + x), vld1_u8(planes[3] + x)}};
            vst4_u8(line + x * 4, p);
        }
        for (int i = 0; i < SPARKS; i++) {
            float dy = y - sparks[i].y, r = sparks[i].size;
            if (dy < -r || dy > r) continue;
            float half = sqrtf(r * r - dy * dy);
            for (int x = (int)(sparks[i].x - half); x <= (int)(sparks[i].x + half); x++) {
                if (x < 0 || x >= W) continue;
                static const uint8_t c[3] = {191, 212, 45};
                for (int n = 0; n < 3; n++) line[x * 4 + n] = (uint8_t)(line[x * 4 + n] + ((c[n] - line[x * 4 + n]) * sparks[i].a >> 8));
            }
        }
        if (layer) {
            const uint8_t *top = layer + y * W * 4;
            for (int x = 0; x < W * 4; x += 32) {
                uint8x8x4_t f = vld4_u8(top + x);
                if (!vget_lane_u64(vreinterpret_u64_u8(f.val[3]), 0)) continue; // прозрачно: фон не трогаем
                uint8x8x4_t b = vld4_u8(line + x);
                uint8x8_t ia = vmvn_u8(f.val[3]);
                for (int c = 0; c < 3; c++) b.val[c] = vraddhn_u16(vmull_u8(f.val[c], f.val[3]), vmull_u8(b.val[c], ia));
                vst4_u8(line + x, b);
            }
        }
        memcpy(out + y * stride, line, W * 4);
    }
}

static void *second_core(void *arg) {
    for (;;) {
        pthread_barrier_wait(&begin);
        if (quit) return arg;
        rows(H / 2, H);
        pthread_barrier_wait(&end);
    }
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

static void *reader(void *arg) {
    int back = 0;
    while (!done) {
        uint8_t head[8];
        uint32_t length;
        if (!read_all(head, 8) || memcmp(head, "MPFG", 4)) break;
        memcpy(&length, head + 4, 4);
        if (length != LAYER || !read_all(layers[back], length)) break;
        pthread_mutex_lock(&lock); // пока кадр рисуется, слой не меняем
        front = back;
        pthread_mutex_unlock(&lock);
        back = !back;
        if (write(tty, "K", 1) < 0) break;
    }
    done = 1;
    return arg;
}

static void stuck(int sig) {
    (void)sig;
    tcsetattr(tty, TCSANOW, &old);
    _exit(3);
}

static int stat_mode(int seconds) {
    long long b0, t0, b1, t1;
    for (int at = 5; at <= seconds; at += 5) {
        cpu_times(&b0, &t0);
        sleep(5);
        cpu_times(&b1, &t1);
        printf("S phase=now t=%d cpu=%.1f temp=%d mem=%d\n", at, 100.0 * (b1 - b0) / (t1 - t0 + 1), temperature(), number_in("/proc/meminfo", "MemAvailable:") / 1024);
        fflush(stdout);
    }
    return 0;
}

int main(int argc, char **argv) {
    if (argc > 2 && !strcmp(argv[1], "stat")) return stat_mode(atoi(argv[2]));
    fbdev = open("/dev/fb0", O_RDWR);
    tty = open("/dev/ttyGS0", O_RDWR | O_NOCTTY);
    struct fb_fix_screeninfo fix;
    if (fbdev < 0 || tty < 0 || ioctl(fbdev, FBIOGET_VSCREENINFO, &var) || ioctl(fbdev, FBIOGET_FSCREENINFO, &fix)) return 1;
    stride = fix.line_length;
    if (var.xres != W || var.yres != H || var.bits_per_pixel != 32 || var.yres_virtual < 2 * H) return 1;
    size_t size = 2 * H * stride;
    fb = mmap(0, size, PROT_READ | PROT_WRITE, MAP_SHARED, fbdev, 0);
    uint8_t *before = malloc(size);
    layers[0] = malloc(LAYER);
    layers[1] = malloc(LAYER);
    if (fb == MAP_FAILED || !before || !layers[0] || !layers[1]) return 1;
    memcpy(before, fb, size);
    struct termios raw;
    tcgetattr(tty, &old);
    raw = old;
    cfmakeraw(&raw);
    tcsetattr(tty, TCSANOW, &raw);
    signal(SIGALRM, stuck);
    alarm(360); // весь опыт пять минут
    pthread_barrier_init(&begin, 0, 2);
    pthread_barrier_init(&end, 0, 2);
    pthread_t second, reading;
    pthread_create(&second, 0, second_core, 0);
    pthread_create(&reading, 0, reader, 0);
    dprintf(tty, "ANIM-READY\n");

    static struct { int fps, seconds; } phases[] = {{20, 60}, {0, 60}, {30, 180}};
    int count = 3;
    if (argc > 1 && !strcmp(argv[1], "demo")) { phases[0].fps = 30; phases[0].seconds = 40; count = 1; } // только показ
    double start = now();
    page = var.yoffset ? 0 : 1;
    for (int ph = 0; ph < count && !done; ph++) {
        double from = now(), report = from, due = from, draw_time = 0;
        long long b0, t0, b1, t1;
        int frames = 0;
        cpu_times(&b0, &t0);
        while (!done && now() - from < phases[ph].seconds) {
            double a = now();
            background(a - start);
            pthread_mutex_lock(&lock);
            pthread_barrier_wait(&begin);
            rows(0, H / 2);
            pthread_barrier_wait(&end);
            pthread_mutex_unlock(&lock);
            draw_time += now() - a;
            struct fb_var_screeninfo next = var;
            next.yoffset = page * H;
            ioctl(fbdev, FBIOPAN_DISPLAY, &next);
            page = !page;
            frames++;
            if (phases[ph].fps) {
                due += 1.0 / phases[ph].fps;
                double wait = due - now();
                if (wait > 0) usleep((useconds_t)(wait * 1e6)); else due = now();
            }
            if (now() - report >= 5) {
                cpu_times(&b1, &t1);
                dprintf(tty, "S phase=%d t=%d fps=%.1f draw=%.1f cpu=%.1f temp=%d mem=%d\n", phases[ph].fps, (int)(now() - from),
                        frames / (now() - report), draw_time / frames * 1000, 100.0 * (b1 - b0) / (t1 - t0 + 1), temperature(),
                        number_in("/proc/meminfo", "MemAvailable:") / 1024);
                report = now(); frames = 0; draw_time = 0; b0 = b1; t0 = t1;
            }
        }
    }
    done = 1;
    quit = 1;
    pthread_barrier_wait(&begin);
    pthread_join(second, 0);
    dprintf(tty, "ANIM-END\n");
    pthread_join(reading, 0);
    memcpy(fb, before, size);
    ioctl(fbdev, FBIOPAN_DISPLAY, &var);
    tcsetattr(tty, TCSANOW, &old);
    return 0;
}
