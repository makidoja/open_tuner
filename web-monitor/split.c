/* split - the web monitor's channel splitter: 10 MS/s in, a filtered channel per receiver out.
 *
 * One large FFT serves every channel (overlap-save): each receiver then only costs a small inverse
 * FFT, so eight stations take little more than one. The filter of each channel is as sharp as its
 * neighbours need, and takes out the SDR's own passband (-q). It also writes the band's spectrum.
 *
 *   split -f 10000000 -c channels.txt -o /path/rx%d.iq [-s spectrum.bin] [-q passband.txt] [-b]
 *
 * channels.txt, read again whenever it changes, a line per receiver:
 *   <n 0..7> <offset Hz from the middle> <decimation 1, 2, 4 or 8> <passband edge Hz> <transition Hz>
 * In: signed 16-bit I/Q on stdin. Out: 32-bit float I/Q to each FIFO.
 * -b: wait for slow readers (files). GPL v3, M0CKE (DATV-OT). Uses FFTW (GPL).
 */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <fftw3.h>
#include <math.h>
#include <pthread.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>

#define NCH 8
#define N 16384                          /* FFT: 610 Hz per bin at 10 MS/s */
#define HOP 14336                        /* new samples per FFT; the other 2048 carry the filters */
#define QUEUE 256                        /* blocks waiting, 0.37 s: rides out a busy moment */
#define RING (48u << 20)
#define SPEC_N 2048
#define MAXSHAPE 4096

typedef struct {
    int on, decim, fd, bin;
    double offset, edge, trans;
    float *h;                            /* the filter, N/decim bins around the station */
    char *ring;
    size_t rhead, rlen;
    long long dropped, total;
    unsigned long long written;
} channel;

static channel ch[NCH];
static double fs = 10e6;
static const char *cfg, *outfmt, *specpath;
static int blocking;
static float shape[MAXSHAPE];
static int nshape;

static fftwf_complex *in, *freq, *small_f, *small_t, *spec_in, *spec_out;
static fftwf_plan fwd, inv[4], spec_plan;
static int plan_of(int decim) { return decim == 1 ? 0 : decim == 2 ? 1 : decim == 4 ? 2 : 3; }

static double shape_at(double hz)
{
    if (!nshape) return 0;
    double x = (hz / fs + 0.5) * nshape - 0.5;
    if (x < 0) x = 0;
    if (x > nshape - 1) x = nshape - 1;
    int i = (int)x;
    if (i > nshape - 2) i = nshape - 2;
    return shape[i] + (x - i) * (shape[i + 1] - shape[i]);
}

static void design(channel *c)
{
    int m = N / c->decim;
    c->bin = (int)lrint(c->offset * N / fs);
    double mid = shape_at(c->offset), t = c->trans;
    if (t < 25e3) t = 25e3;                                /* what the 2048 samples of overlap can hold */
    if (c->edge + t > fs / c->decim / 2) t = fs / c->decim / 2 - c->edge;
    for (int k = 0; k < m; k++) {
        double f = (k < m / 2 ? k : k - m) * fs / N, a = fabs(f);
        double g = a <= c->edge ? 1 : a >= c->edge + t ? 0 : 0.5 + 0.5 * cos(M_PI * (a - c->edge) / t);
        double db = mid - shape_at(c->offset + f);
        if (db > 15) db = 15;
        if (db < -15) db = -15;
        c->h[k] = (float)(g * pow(10, db / 20) / N);
    }
}

/* Forget the waiting samples, but finish a sample the pipe has only part of. */
static void ring_reset(channel *c)
{
    size_t part = (8 - c->written % 8) % 8;
    if (c->rlen > part) c->rlen = part;
}

static void read_config(void)
{
    static struct timespec seen_t;
    struct stat st;
    if (stat(cfg, &st) != 0 || (st.st_mtim.tv_sec == seen_t.tv_sec && st.st_mtim.tv_nsec == seen_t.tv_nsec)) return;
    seen_t = st.st_mtim;
    FILE *f = fopen(cfg, "r");
    if (!f) return;
    int seen[NCH] = {0}, n, d;
    double off, edge, trans;
    char line[256];
    while (fgets(line, sizeof line, f)) {
        if (sscanf(line, "%d %lf %d %lf %lf", &n, &off, &d, &edge, &trans) != 5) continue;
        if (n < 0 || n >= NCH || !(d == 1 || d == 2 || d == 4 || d == 8)) continue;
        channel *c = &ch[n];
        seen[n] = 1;
        if (c->on && c->offset == off && c->decim == d && c->edge == edge && c->trans == trans) continue;
        /* A small move (the LNB drifting) keeps what is waiting; anything else is another station. */
        if (!c->on || c->decim != d || fabs(c->offset - off) > 30e3) ring_reset(c);
        c->on = 1; c->offset = off; c->decim = d; c->edge = edge; c->trans = trans;
        design(c);
    }
    fclose(f);
    for (n = 0; n < NCH; n++)
        if (!seen[n] && ch[n].on) {
            ch[n].on = 0;
            ch[n].rlen = 0;
            ch[n].written = 0;
            if (ch[n].fd >= 0) { close(ch[n].fd); ch[n].fd = -1; }
        }
}

static void deliver(channel *c, const char *data, size_t want)
{
    if (c->fd < 0) {
        char path[512];
        snprintf(path, sizeof path, outfmt, (int)(c - ch));
        c->fd = open(path, O_WRONLY | O_NONBLOCK);
        if (c->fd < 0) return;                             /* no reader yet */
        if (blocking) fcntl(c->fd, F_SETFL, fcntl(c->fd, F_GETFL) & ~O_NONBLOCK);
        if (fcntl(c->fd, F_SETPIPE_SZ, 1 << 20) < 0) fcntl(c->fd, F_SETPIPE_SZ, 1 << 18);
    }
    c->total += want / 8;
    if (blocking) {
        while (want) {
            ssize_t w = write(c->fd, data, want);
            if (w < 0) { if (errno == EINTR) continue; close(c->fd); c->fd = -1; return; }
            data += w; want -= w;
        }
        return;
    }
    if (!c->ring && !(c->ring = malloc(RING))) return;
    if (c->rlen + want > RING) c->dropped += want / 8;
    else {
        size_t tail = (c->rhead + c->rlen) % RING, first = want < RING - tail ? want : RING - tail;
        memcpy(c->ring + tail, data, first);
        memcpy(c->ring, data + first, want - first);
        c->rlen += want;
    }
    while (c->rlen) {
        size_t n = c->rlen < RING - c->rhead ? c->rlen : RING - c->rhead;
        ssize_t w = write(c->fd, c->ring + c->rhead, n);
        if (w < 0) {
            if (errno == EPIPE) { close(c->fd); c->fd = -1; c->rlen = 0; c->written = 0; }
            break;
        }
        c->rhead = (c->rhead + w) % RING;
        c->rlen -= w;
        c->written += w;
        if ((size_t)w < n) break;
    }
}

static void run_channel(channel *c, unsigned long long block)
{
    int m = N / c->decim, half = m / 2;
    const float *x = (const float *)freq, *h = c->h;
    float *y = (float *)small_f;
    /* The station's bins, from its middle up and then from its lower edge: two straight runs, each
       split where the big FFT wraps. */
    for (int part = 0; part < 2; part++) {
        int from = part ? half : 0, count = half, src = (c->bin + (part ? -half : 0)) & (N - 1);
        while (count) {
            int run = count < N - src ? count : N - src;
            const float *a = x + 2 * src;
            float *b = y + 2 * from;
            const float *g = h + from;
            for (int i = 0; i < run; i++) { b[2 * i] = a[2 * i] * g[i]; b[2 * i + 1] = a[2 * i + 1] * g[i]; }
            from += run; count -= run; src = 0;
        }
    }
    fftwf_execute_dft(inv[plan_of(c->decim)], small_f, small_t);
    /* Shifting by whole bins turns the phase by bin * HOP / N turns from block to block. */
    unsigned t = (unsigned)(((unsigned long long)(unsigned)(c->bin & (N - 1)) * ((block * HOP) & (N - 1))) & (N - 1));
    double a = -2 * M_PI * t / N;
    float re = (float)cos(a), im = (float)sin(a);
    int skip = (N - HOP) / c->decim, out = HOP / c->decim;
    float *o = (float *)(small_t + skip);
    for (int i = 0; i < out; i++) {
        float p = o[2 * i], q = o[2 * i + 1];
        o[2 * i] = p * re - q * im;
        o[2 * i + 1] = p * im + q * re;
    }
    deliver(c, (const char *)o, (size_t)out * 8);
}

/* ---- the band's spectrum and the SDR's level, as ddc writes them */
static float win[SPEC_N], acc[SPEC_N];
static int acc_n;
static long clip_total, clip_at;
static int clip_max;

static void spectrum(const float *x)
{
    float *s = (float *)spec_in, *o = (float *)spec_out;
    for (int i = 0; i < SPEC_N; i++) { s[2 * i] = x[2 * i] * win[i]; s[2 * i + 1] = x[2 * i + 1] * win[i]; }
    fftwf_execute(spec_plan);
    for (int i = 0; i < SPEC_N; i++) acc[i] += o[2 * i] * o[2 * i] + o[2 * i + 1] * o[2 * i + 1];
    acc_n++;
}

static void put(const char *path, const void *data, size_t len)
{
    char tmp[600];
    snprintf(tmp, sizeof tmp, "%s.new", path);
    FILE *f = fopen(tmp, "wb");
    if (!f) return;
    fwrite(data, 1, len, f);
    fclose(f);
    rename(tmp, path);
}

static void write_spectrum(void)
{
    if (!acc_n) return;
    float db[SPEC_N];
    for (int i = 0; i < SPEC_N; i++) db[i] = 10.0f * log10f(acc[(i + SPEC_N / 2) % SPEC_N] / acc_n + 1e-12f);
    memset(acc, 0, sizeof acc);
    acc_n = 0;
    int m = SPEC_N / 2;                                    /* the zero-IF spike: not a station */
    db[m] = db[m - 1] = db[m + 1] = 0.5f * (db[m - 3] + db[m + 3]);
    put(specpath, db, sizeof db);
}

static void write_clip(void)
{
    char path[560], text[80];
    snprintf(path, sizeof path, "%s.clip", specpath);
    put(path, text, snprintf(text, sizeof text, "%ld %ld %d\n", clip_total, clip_at, clip_max));
    clip_total = clip_at = 0;
    clip_max = 0;
}

/* ---- the reader: always there to take the SDR's samples, whatever else goes on */
static int16_t *blocks;
static unsigned long long qin, qout;
static int finished;
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t moved = PTHREAD_COND_INITIALIZER;

static void *reader(void *arg)
{
    (void)arg;
    for (;;) {
        pthread_mutex_lock(&lock);
        while (qin - qout == QUEUE) pthread_cond_wait(&moved, &lock);
        pthread_mutex_unlock(&lock);
        char *p = (char *)(blocks + (qin % QUEUE) * 2 * HOP);
        size_t got = 0, want = 4 * HOP;
        while (got < want) {
            ssize_t r = read(0, p + got, want - got);
            if (r < 0 && errno == EINTR) continue;
            if (r <= 0) break;
            got += r;
        }
        pthread_mutex_lock(&lock);
        if (got == want) qin++; else finished = 1;
        pthread_cond_signal(&moved);
        pthread_mutex_unlock(&lock);
        if (got < want) return NULL;
    }
}

static double now(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec + t.tv_nsec / 1e9; }

int main(int argc, char **argv)
{
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "-b")) blocking = 1;
        else if (i + 1 >= argc) { fprintf(stderr, "split: %s?\n", argv[i]); return 1; }
        else if (!strcmp(argv[i], "-f")) fs = atof(argv[++i]);
        else if (!strcmp(argv[i], "-c")) cfg = argv[++i];
        else if (!strcmp(argv[i], "-o")) outfmt = argv[++i];
        else if (!strcmp(argv[i], "-s")) specpath = argv[++i];
        else if (!strcmp(argv[i], "-q")) {
            FILE *f = fopen(argv[++i], "r");
            while (f && nshape < MAXSHAPE && fscanf(f, "%f", &shape[nshape]) == 1) nshape++;
            if (f) fclose(f);
            if (nshape < 16) nshape = 0;
        } else { fprintf(stderr, "split: %s?\n", argv[i]); return 1; }
    }
    if (!cfg || !outfmt) { fprintf(stderr, "split: -c and -o needed\n"); return 1; }
    signal(SIGPIPE, SIG_IGN);
    in = fftwf_alloc_complex(N); freq = fftwf_alloc_complex(N);
    small_f = fftwf_alloc_complex(N); small_t = fftwf_alloc_complex(N);
    spec_in = fftwf_alloc_complex(SPEC_N); spec_out = fftwf_alloc_complex(SPEC_N);
    blocks = malloc((size_t)QUEUE * HOP * 4);
    fwd = fftwf_plan_dft_1d(N, in, freq, FFTW_FORWARD, FFTW_MEASURE);
    for (int k = 0; k < 4; k++) inv[k] = fftwf_plan_dft_1d(N >> k, small_f, small_t, FFTW_BACKWARD, FFTW_MEASURE);
    spec_plan = fftwf_plan_dft_1d(SPEC_N, spec_in, spec_out, FFTW_FORWARD, FFTW_MEASURE);
    memset(in, 0, sizeof(fftwf_complex) * N);
    for (int i = 0; i < SPEC_N; i++) win[i] = 0.5f - 0.5f * cosf(2 * (float)M_PI * i / (SPEC_N - 1));
    for (int n = 0; n < NCH; n++) { ch[n].fd = -1; ch[n].h = malloc(sizeof(float) * N); }
    pthread_t t;
    pthread_create(&t, NULL, reader, NULL);
    double t_spec = now(), t_clip = t_spec, t_rep = t_spec;
    for (unsigned long long b = 0;; b++) {
        pthread_mutex_lock(&lock);
        while (qin == qout && !finished) pthread_cond_wait(&moved, &lock);
        int stop = qin == qout;
        pthread_mutex_unlock(&lock);
        if (stop) return 0;
        const int16_t *s = blocks + (qout % QUEUE) * 2 * HOP;
        float *x = (float *)in;
        memmove(x, x + 2 * HOP, sizeof(float) * 2 * (N - HOP));
        float *y = x + 2 * (N - HOP);
        for (int i = 0; i < 2 * HOP; i++) y[i] = s[i] * (1.0f / 32768);
        if (specpath && b % 4 == 0) {
            spectrum(y);
            int m = 0;
            for (int i = 0; i < 2 * HOP; i++) { int v = s[i] < 0 ? -s[i] : s[i]; m = v > m ? v : m; }
            long at = 0;
            for (int i = 0; i < 2 * HOP; i++) at += (s[i] < 0 ? -s[i] : s[i]) == m;
            if (m > clip_max) { clip_max = m; clip_at = at; } else if (m == clip_max) clip_at += at;
            clip_total += 2 * HOP;
        }
        pthread_mutex_lock(&lock);
        qout++;
        pthread_cond_signal(&moved);
        pthread_mutex_unlock(&lock);
        read_config();
        int any = 0;
        for (int n = 0; n < NCH; n++) any |= ch[n].on;
        if (any) {
            fftwf_execute(fwd);
            /* The block starts N - HOP samples before b * HOP; that is a fixed phase, so left out. */
            for (int n = 0; n < NCH; n++) if (ch[n].on) run_channel(&ch[n], b);
        }
        double t1 = now();
        if (specpath && t1 - t_spec >= 0.25) { write_spectrum(); t_spec = t1; }
        if (specpath && t1 - t_clip >= 2) { write_clip(); t_clip = t1; }
        if (t1 - t_rep >= 5) {
            t_rep = t1;
            for (int n = 0; n < NCH; n++) {
                if (ch[n].dropped) fprintf(stderr, "split: receiver %c is too slow: %.0f%% of its samples dropped\n",
                                           'A' + n, 100.0 * ch[n].dropped / (ch[n].total ? ch[n].total : 1));
                ch[n].dropped = ch[n].total = 0;
            }
        }
    }
}
