// Видео H.264 через аппаратный декодер процессора экрана (библиотеки CedarC уже лежат в его прошивке).
// Заголовков к ним нет, поэтому структуры описаны здесь; проверено на версии 1.3.0.
#include <dlfcn.h>
#include <semaphore.h>

typedef struct { int codec, w, h, fps, duration, aspect, is3d, extra_size; char *extra; int secure, secure1, whole_frames, h265ref, reopen, cts, spare[32]; } StreamInfo;
typedef struct { char *data; int length; int64_t pts, pcr; int first, last, id, stream, valid; unsigned flags; void *info; int spare[8]; } StreamData;
typedef struct { int id, stream, format, w, h, stride, top, left, bottom, right, fps, aspect, progressive, tff, repeat; int64_t pts, pcr; char *data[4]; int maf; char *maf_data; int maf_stride, valid, buf; uintptr_t phy_y, phy_c; void *priv; int fd, status; } Picture;
struct MemOps { int (*open)(void); int (*open2)(void *, void *); void (*close)(void); int (*total)(void); void *(*palloc)(int, void *, void *); void *(*palloc_plain)(int, void *, void *); void (*pfree)(void *, void *, void *); void (*flush)(void *, int); };

static struct {
    void *(*create)(void);
    void (*destroy)(void *);
    int (*init)(void *, StreamInfo *, int *);
    int (*decode)(void *, int, int, int, int64_t);
    int (*buffer)(void *, int, char **, int *, char **, int *, int);
    int (*submit)(void *, StreamData *, int);
    Picture *(*picture)(void *, int);
    int (*give_back)(void *, Picture *);
    struct MemOps *mem;
    void *decoder;
    int failed, sent;
    volatile int stop;
    pthread_t decoding, showing;
    Picture *ready[8];
    unsigned in, out;
    sem_t have;
} video;

static void show_picture(const Picture *p); // рисует кадр и отвечает 'K'

static void *video_show(void *arg) {
    for (;;) {
        sem_wait(&video.have);
        if (video.out == __atomic_load_n(&video.in, __ATOMIC_ACQUIRE)) return arg;
        Picture *p = video.ready[video.out++ & 7];
        video.mem->flush(p->data[0], p->stride * p->h * 3 / 2);
        show_picture(p);
        video.give_back(video.decoder, p);
    }
}

static void *video_decode(void *arg) {
    while (!video.stop) {
        int result = video.decode(video.decoder, 0, 0, 0, 0), got = 0;
        for (Picture *p; (p = video.picture(video.decoder, 0)); got = 1) {
            video.ready[video.in & 7] = p;
            __atomic_store_n(&video.in, video.in + 1, __ATOMIC_RELEASE);
            sem_post(&video.have);
        }
        if (!got && result != 1 && result != 3) usleep(1000); // 1 и 3: кадр готов, можно сразу дальше
    }
    sem_post(&video.have);
    return arg;
}

static int video_open(int w, int h) {
    void *m = dlopen("libMemAdapter.so", RTLD_NOW | RTLD_GLOBAL), *l = dlopen("libvdecoder.so", RTLD_NOW | RTLD_GLOBAL);
    void *a = dlopen("libawh264.so", RTLD_NOW | RTLD_GLOBAL);
    if (!m || !l || !a) { printf("video: %s\n", dlerror()); return 0; }
    struct MemOps *(*ops)(void) = dlsym(m, "MemAdapterGetOpsS");
    void (*plugin)(void) = dlsym(a, "CedarPluginVDInit");
    video.create = dlsym(l, "CreateVideoDecoder"); video.destroy = dlsym(l, "DestroyVideoDecoder");
    video.init = dlsym(l, "InitializeVideoDecoder"); video.decode = dlsym(l, "DecodeVideoStream");
    video.buffer = dlsym(l, "RequestVideoStreamBuffer"); video.submit = dlsym(l, "SubmitVideoStreamData");
    video.picture = dlsym(l, "RequestPicture"); video.give_back = dlsym(l, "ReturnPicture");
    if (!ops || !plugin || !video.create || !video.destroy || !video.init || !video.decode || !video.buffer || !video.submit || !video.picture || !video.give_back) return 0;
    plugin();
    video.mem = ops();
    if (!video.mem || video.mem->open() < 0) return 0;
    if (!(video.decoder = video.create())) return 0;
    StreamInfo info = {.codec = 0x115, .w = w, .h = h, .fps = 60000, .duration = 16667, .whole_frames = 1};
    static int config[128];           // номера полей найдены разбором InitializeVideoDecoder
    config[12] = 4;                   // кадры отдельными плоскостями Y, V, U
    config[14] = config[15] = 1;      // без B-кадров, без 3D
    config[17] = 1;                   // показывать и кадры с ошибками
    config[18] = 2 << 20;             // буфер потока
    config[22] = 16;                  // выравнивание строк
    config[27] = 3; config[29] = 1;   // сколько кадров держит показ
    if (video.init(video.decoder, &info, config)) return 0;
    sem_init(&video.have, 0, 0);
    return !pthread_create(&video.showing, 0, video_show, 0) && !pthread_create(&video.decoding, 0, video_decode, 0);
}

// 0, если декодер не принял кадр.
static int video_put(const uint8_t *data, int size, int w, int h) {
    if (video.failed || (!video.decoder && !video_open(w, h))) { video.failed = 1; return 0; }
    char *a = 0, *b = 0;
    int an = 0, bn = 0;
    for (int tries = 0; video.buffer(video.decoder, size, &a, &an, &b, &bn, 0) || an + bn < size; usleep(1000))
        if (++tries > 1000) return 0;
    int first = an < size ? an : size;
    memcpy(a, data, first);
    if (first < size) memcpy(b, data + first, size - first);
    StreamData d = {.data = a, .length = size, .pts = video.sent++, .first = 1, .last = 1, .valid = 1};
    return !video.submit(video.decoder, &d, 0);
}

static void video_close(void) {
    if (!video.decoder) return;
    video.stop = 1;
    if (video.decoding) pthread_join(video.decoding, 0);
    if (video.showing) pthread_join(video.showing, 0);
    video.destroy(video.decoder);
    video.mem->close();
}
