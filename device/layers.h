// Живой фон силами самого экрана. Блок дисплея держит два слоя: снизу маленькую картинку 256x150
// (свет, сияние, искры), которую сам растягивает до 1024x600, сверху обычный кадр с прозрачностью,
// где компьютер рисует только карточки и цифры. Ядра слои не смешивают.
//
// "MPSC" + u32 длина + описание фона (scene_set). "MPOV" + u32 длина + изменившиеся куски переднего слоя.
// Структуры дисплея описаны здесь же; проверено на ядре 5.4 этого экрана (config2 = 248 байт).
#include <math.h>
#include <stdbool.h>

#define SW 256
#define SH 150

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

// Описание фона от компьютера. Цвета: синий, зелёный, красный.
struct __attribute__((packed)) scene {
    uint8_t aurora; // есть ли ленты сияния
    uint8_t top[3], bottom[3], accent[3], second[3], band[3][3];
    float shape;
};

static struct {
    int disp, ready, on, shown; // on — фон задан, shown — слой уже включён
    struct config2 bg;
    uint32_t *small[2];
    int fd[2], back;
    struct scene scene;
    uint8_t *front, *before; // передний слой сейчас и до перелистывания
    pthread_mutex_t lock;
    pthread_t thread;
    double start;
} layers = {.disp = -1, .lock = PTHREAD_MUTEX_INITIALIZER};

static double now(void);
static uint32_t over(uint32_t to, const uint8_t *color, unsigned a);
#include "effects.h"

static int layer_call(int command, struct config2 *c) {
    unsigned long args[4] = {0, (unsigned long)c, 1, 0};
    return ioctl(layers.disp, command, args);
}

static uint32_t *layer_buffer(int heap, int *fd) {
    int ion = open("/dev/ion", O_RDWR);
    struct ion_alloc a = {BACK_W * BACK_H * 4, 1u << heap, 0, 0, 0};
    if (ion < 0) return 0;
    int failed = ioctl(ion, ION_ALLOC, &a);
    close(ion);
    if (failed) return 0;
    *fd = a.fd;
    void *p = mmap(0, BACK_W * BACK_H * 4, PROT_READ | PROT_WRITE, MAP_SHARED, a.fd, 0);
    return p == MAP_FAILED ? 0 : p;
}

static void mix(uint8_t *p, const uint8_t *color, float k) {
    for (int c = 0; c < 3; c++) p[c] = (uint8_t)(p[c] + (color[c] - p[c]) * k);
}

static void dot(uint32_t *image, float sx, float sy, float r, const uint8_t *color, float a) {
    for (int y = (int)(sy - r - 1); y <= (int)(sy + r + 1); y++)
        for (int x = (int)(sx - r - 1); x <= (int)(sx + r + 1); x++) {
            if (x < 0 || x >= SW || y < 0 || y >= SH) continue;
            float dx = x - sx, dy = y - sy, edge = r + 0.5f - sqrtf(dx * dx + dy * dy);
            if (edge > 0) mix((uint8_t *)&image[y * SW + x], color, a * (edge > 1 ? 1 : edge));
        }
}

// Фон целиком: переход цвета, сияние, два пятна света и искры.
static void scene_draw(uint32_t *out, const struct scene *s, double time) {
    static uint32_t image[SW * SH];
    for (int y = 0; y < SH; y++) {
        float t = (float)y / SH;
        uint32_t pixel = 0xff000000u;
        for (int c = 0; c < 3; c++) pixel |= (uint32_t)(s->top[c] + (s->bottom[c] - s->top[c]) * t) << (8 * c);
        for (int x = 0; x < SW; x++) image[y * SW + x] = pixel;
    }
    if (s->aurora) {
        static const uint8_t white[3] = {255, 255, 255};
        unsigned seed = 7;
        for (int i = 0; i < 70; i++) {
            seed = seed * 1103515245u + 12345;
            int x = (seed >> 8) % SW;
            seed = seed * 1103515245u + 12345;
            dot(image, (float)x, (float)((seed >> 8) % (SH / 2)), 0.3f, white, 0.3f);
        }
        static float soft[7]; // непрозрачность n слоёв по 9/255
        for (int n = 1; n < 7; n++) soft[n] = 1 - powf(1 - 9 / 255.0f, (float)n);
        float shape = s->shape + (float)time * 0.35f;
        for (int band = 0; band < 3; band++)
            for (int x = 0; x < SW; x++) {
                float i = (x * 4 + 90) * 16 / 1204.0f;
                float wave = sinf(i * 0.42f + band * 2.1f + shape) * 46 + sinf(i * 0.17f - shape * 0.7f + band) * 34;
                float middle = (600 * (0.22f + band * 0.2f) + wave) / 4;
                for (int y = (int)(middle - 17); y <= (int)(middle + 17); y++) {
                    if (y < 0 || y >= SH) continue;
                    float d = fabsf(y - middle);
                    int n = 7 - (int)ceilf(d / 2.75f + 0.001f);
                    if (n > 6) n = 6;
                    if (n > 0) mix((uint8_t *)&image[y * SW + x], s->band[band], soft[n]);
                }
            }
    }
    float gx[2] = {(float)(SW * (0.5 + 0.42 * sin(time * 0.11))), (float)(SW * (0.5 + 0.45 * cos(time * 0.07 + 2)))};
    float gy[2] = {(float)(SH * (0.45 + 0.4 * cos(time * 0.17))), (float)(SH * (0.6 + 0.35 * sin(time * 0.13 + 1)))};
    static const float radius[2] = {112, 96}, power[2] = {0.34f, 0.26f};
    for (int i = 0; i < 2; i++) {
        const uint8_t *color = i ? s->second : s->accent;
        for (int y = (int)(gy[i] - radius[i]); y <= (int)(gy[i] + radius[i]); y++) {
            if (y < 0 || y >= SH) continue;
            float dy = y - gy[i];
            for (int x = (int)(gx[i] - radius[i]); x <= (int)(gx[i] + radius[i]); x++) {
                if (x < 0 || x >= SW) continue;
                float dx = x - gx[i], q = dx * dx + dy * dy;
                if (q >= radius[i] * radius[i]) continue;
                float d = 1 - sqrtf(q) / radius[i];
                mix((uint8_t *)&image[y * SW + x], color, d * d * power[i]);
            }
        }
    }
    double seed = 0.137;
    for (int i = 0; i < 36; i++) {
        seed = fmod(seed * 97.31 + 0.618, 1.0);
        float y = (float)(SH - fmod(SH * fmod(seed * 13.7, 1.0) + time * (2 + 4.5 * seed), SH));
        float x = (float)(SW * fmod(seed * 7.9, 1.0) + sin(time * 0.4 + i) * 4.5);
        dot(image, x, y, (float)(0.6 + 0.8 * fmod(seed * 3.3, 1.0)), s->accent, (float)(0.24 + 0.54 * (0.5 + 0.5 * sin(time * (0.6 + seed) + i))));
    }
    memcpy(out, image, sizeof image);
}

// Один кадр нижнего слоя: пламя в 512x300 или обычный фон в 256x150. Вызывать под layers.lock.
static void scene_frame(void) {
    int flame = fx_back.head.flame;
    int width = flame ? BACK_W : SW, height = flame ? BACK_H : SH;
    layers.back = !layers.back;
    if (flame) {
        double from = now();
        flame_draw(layers.small[layers.back], layers.scene.top, layers.scene.bottom, now() - layers.start);
        flame_time += now() - from;
        flame_frames++;
    } else scene_draw(layers.small[layers.back], &layers.scene, now() - layers.start);
    for (int i = 0; i < 3; i++) layers.bg.info.fb.size[i] = (struct size){width, height};
    layers.bg.info.fb.crop = (struct rect64){0, 0, (long long)width << 32, (long long)height << 32};
    layers.bg.info.fb.fd = layers.fd[layers.back];
}

// Фон рисуется своим потоком, по кадру на каждое обновление матрицы.
static void *scene_thread(void *arg) {
    double due = now();
    for (;;) {
        pthread_mutex_lock(&layers.lock);
        if (layers.shown) {
            scene_frame();
            layer_call(SET_CONFIG2, &layers.bg);
        }
        double step = fx_back.head.flame ? 1.0 / 30 : 1.0 / 58; // пламени хватает тридцати кадров
        pthread_mutex_unlock(&layers.lock);
        due += step;
        double wait = due - now();
        if (wait > 0) usleep((useconds_t)(wait * 1e6)); else due = now();
    }
    return arg;
}

// Готовит слои при первом обращении. 0 — этот экран так не умеет.
static int layers_open(void) {
    if (layers.ready) return layers.ready > 0;
    layers.ready = -1;
    layers.disp = open("/dev/disp", O_RDWR);
    if (layers.disp < 0) return 0;
    // Читаем слой обычного кадра: если он не похож на себя, структуры не те и трогать ничего нельзя.
    struct config2 ui;
    memset(&ui, 0, sizeof ui);
    ui.channel = 1;
    if (layer_call(GET_CONFIG2, &ui) < 0 || !ui.enable || ui.info.win.width != 1024 || ui.info.win.height != 600) return 0;
    struct ion_heap heaps[8];
    struct ion_query q = {8, 0, (uintptr_t)heaps, 0, 0};
    int heap = -1, ion = open("/dev/ion", O_RDWR);
    if (ion >= 0 && !ioctl(ion, ION_QUERY, &q))
        for (unsigned i = 0; i < q.count && i < 8; i++)
            if (heaps[i].type == 0 || heap < 0) heap = (int)heaps[i].id;
    if (ion >= 0) close(ion);
    for (int i = 0; i < 2; i++)
        if (heap < 0 || !(layers.small[i] = layer_buffer(heap, &layers.fd[i]))) return 0;
    layers.front = calloc(1, 1024 * 600 * 4);
    layers.before = calloc(1, 1024 * 600 * 4);
    if (!layers.front || !layers.before) return 0;
    struct config2 *bg = &layers.bg;
    bg->info.alpha_mode = 1;
    bg->info.alpha = 255;
    bg->info.win = (struct rect){0, 0, 1024, 600};
    for (int i = 0; i < 3; i++) bg->info.fb.size[i] = (struct size){SW, SH};
    bg->info.fb.color_space = ui.info.fb.color_space;
    bg->info.fb.crop = (struct rect64){0, 0, (long long)SW << 32, (long long)SH << 32};
    bg->info.fb.right_fd = -1;
    bg->info.fb.meta_fd = -1;
    layers.start = now();
    fx_tables();
    if (pthread_create(&layers.thread, 0, scene_thread, 0)) return 0;
    layers.ready = 1;
    return 1;
}

static void scene_off(void) {
    if (layers.ready <= 0) return;
    pthread_mutex_lock(&layers.lock);
    if (layers.shown) {
        layers.bg.enable = 0;
        layer_call(SET_CONFIG2, &layers.bg);
    }
    layers.on = layers.shown = 0;
    pthread_mutex_unlock(&layers.lock);
}

static void scene_show(void) {
    pthread_mutex_lock(&layers.lock);
    if (!layers.shown) {
        scene_frame();
        layers.bg.enable = 1;
        layers.shown = layer_call(SET_CONFIG2, &layers.bg) >= 0;
    }
    pthread_mutex_unlock(&layers.lock);
}

// Куски переднего слоя: u16 перелистнуть, u16 сколько; каждый: u16 x, y, w, h и пиксели со сжатием повторов
// (u16 n: старший бит — повторить следующий пиксель n раз, иначе дальше n пикселей подряд).
typedef void (*changed_rect)(unsigned x, unsigned y, unsigned w, unsigned h);
static int overlay_unpack(const uint8_t *p, const uint8_t *end, changed_rect changed) {
    uint16_t head[4], count;
    if (end - p < 4) return 0;
    memcpy(&count, p + 2, 2);
    p += 4;
    while (count--) {
        if (end - p < 8) return 0;
        memcpy(head, p, 8);
        p += 8;
        unsigned x = head[0], y = head[1], w = head[2], h = head[3];
        if (x + w > 1024 || y + h > 600) return 0;
        for (unsigned at = 0, total = w * h; at < total;) {
            uint16_t n;
            if (end - p < 2) return 0;
            memcpy(&n, p, 2);
            p += 2;
            unsigned length = n & 0x7fff, bytes = n & 0x8000 ? 4 : length * 4;
            if (!length || at + length > total || (unsigned)(end - p) < bytes) return 0;
            uint32_t pixel = 0;
            if (n & 0x8000) memcpy(&pixel, p, 4);
            for (unsigned i = 0; i < length;) {
                unsigned row = (at + i) / w, column = (at + i) % w, part = w - column;
                if (part > length - i) part = length - i;
                uint32_t *to = (uint32_t *)layers.front + (y + row) * 1024 + x + column;
                if (n & 0x8000) for (unsigned k = 0; k < part; k++) to[k] = pixel;
                else memcpy(to, p + i * 4, part * 4);
                i += part;
            }
            p += bytes;
            at += length;
        }
        if (changed) changed(x, y, w, h);
    }
    return 1;
}
