/*
 * ddc: split one wide IQ capture into up to 4 narrow channels (virtual Winter Hill).
 *
 *   rtl_sdr -s 2400000 ... - | ddc -f 2400000 -c channels.txt -o /tmp/vwh/rx%d.iq [-i u8|s16]
 *
 * channels.txt (re-read whenever it changes), one line per active channel:
 *   <n 0..3> <offset Hz from capture centre> <decimation> <passband edge Hz> [<transition Hz>]
 * (the transition: how soon after the edge the filter shuts, when neighbours must stay out; without
 * it the filter only keeps out what would fold into the channel, which is less work)
 * A channel not listed is off.
 *
 * Each channel: mix by -offset, windowed-sinc low-pass, decimate, write complex float32 to the
 * FIFO (path with %d = n). -s: also the capture's spectrum (2048 float dB, lowest frequency first)
 * to that file about 4 times a second. Writes never block: a channel whose reader is missing or slow drops
 * samples instead of holding up the others.
 *
 * GPL v3, M0CKE (DATV-OT).
 */
#define _GNU_SOURCE
#include <complex.h>
#include <errno.h>
#include <fcntl.h>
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

#ifndef NCH                          /* the web monitor builds with -DNCH=8 */
#define NCH 4
#endif
#define BLOCK 16384
#define MAXTAPS 1024

typedef struct {
    int on, decim, ntaps, fd, phase;
    double offset, cutoff, sharp;   /* sharp: transition asked for, 0 = as wide as possible */
    double ph, w;                 /* oscillator for mixing: phase, and step per input sample */
    float taps[MAXTAPS];
    /* Mixed input, real and imaginary parts apart so the filter runs on vector instructions. */
    float hr[MAXTAPS + BLOCK], hi[MAXTAPS + BLOCK];
    int nhist;
    float complex out[BLOCK];
    /* Second filter, only when a sharp one is asked for: after the decimation, where the same
       sharpness takes a fraction of the work. */
    int ntaps2, nhist2;
    float taps2[MAXTAPS], taps2i[MAXTAPS];      /* the imaginary part only when correcting a passband */
    float hr2[MAXTAPS + BLOCK], hi2[MAXTAPS + BLOCK];
    /* Own buffer in front of the pipe: leandvb stops reading while its LDPC helper works
       through a batch, longer than a pipe (1 MB = 0.1 s at 1.2 MS/s) can hold. */
    char *ring;
    size_t rhead, rlen;             /* start and length of the waiting bytes */
    long long dropped, total;       /* samples, since the last report */
    unsigned long long written;     /* bytes written to the pipe, to keep whole samples */
} channel;

/* Forget the waiting samples, but finish a sample the pipe has only part of. */
static void ring_reset(channel *c)
{
    size_t part = (sizeof(float complex) - c->written % sizeof(float complex)) % sizeof(float complex);
    if (c->rlen > part) c->rlen = part;
}

#define RING (48u << 20)            /* 48 MB per channel: 5 s at 1.2 MS/s */

static channel ch[NCH];
static double fs;
static const char *outfmt;
static int blocking;                /* -b: wait for slow readers (tests with files) */

static int lowpass(float *taps, double rate, double edge, double trans)
{
    /* Blackman-windowed sinc: flat to edge, shut at edge + trans. */
    int n = (int)(5.5 * rate / trans) | 1;
    if (n > MAXTAPS - 1) n = (MAXTAPS - 1) | 1;
    double fc = (edge + trans / 2) / rate, sum = 0;
    for (int i = 0; i < n; i++) {
        double m = i - (n - 1) / 2.0;
        double s = m == 0 ? 2 * fc : sin(2 * M_PI * fc * m) / (M_PI * m);
        double w = 0.42 - 0.5 * cos(2 * M_PI * i / (n - 1)) + 0.08 * cos(4 * M_PI * i / (n - 1));
        taps[i] = (float)(s * w);
        sum += s * w;
    }
    for (int i = 0; i < n; i++) taps[i] /= (float)sum;
    return n;
}

/* The SDR's own passband (-q file: dB values evenly spaced from -fs/2 to +fs/2), if measured. A steep
   slope across a station costs MER, and at 9 dB or so the receiver does not lock at all. */
#define MAXSHAPE 4096
static float shape[MAXSHAPE];
static int nshape;

static void read_shape(const char *path)
{
    FILE *f = fopen(path, "r");
    if (!f) return;
    while (nshape < MAXSHAPE && fscanf(f, "%f", &shape[nshape]) == 1) nshape++;
    fclose(f);
    if (nshape < 16) nshape = 0;
    if (nshape) fprintf(stderr, "ddc: correcting the SDR's passband (%d points)\n", nshape);
}

static double shape_at(double hz)
{
    double x = (hz / fs + 0.5) * nshape - 0.5;
    if (x < 0) x = 0;
    if (x > nshape - 1) x = nshape - 1;
    int i = (int)x;
    if (i > nshape - 2) i = nshape - 2;
    return shape[i] + (x - i) * (shape[i + 1] - shape[i]);
}

/* The second filter with the opposite slope built in: designed in frequency, windowed. */
static void design_equal(channel *c)
{
    enum { M = 1024 };
    double fo = fs / c->decim, edge = c->cutoff, trans = c->sharp > 0 ? c->sharp : fo * 0.15;
    if (edge + trans > fo / 2) trans = fo / 2 - edge;
    if (trans < 10e3) trans = 10e3;
    int n = (int)(5.5 * fo / trans) | 1;
    if (n < 63) n = 63;
    if (n > 255) n = 255;
    static __thread double h[M];
    double mid = shape_at(c->offset);
    for (int k = 0; k < M; k++) {
        double f = (k - M / 2) * fo / M, a = fabs(f), g = a <= edge ? 1 : a >= edge + trans ? 0 : 0.5 + 0.5 * cos(M_PI * (a - edge) / trans);
        double db = mid - shape_at(c->offset + f);
        if (db > 15) db = 15;
        if (db < -15) db = -15;
        h[k] = g * pow(10, db / 20);
    }
    for (int i = 0; i < n; i++) {
        double m = i - (n - 1) / 2.0, re = 0, im = 0;
        for (int k = 0; k < M; k++) {
            double p = 2 * M_PI * (k - M / 2) * m / M;
            re += h[k] * cos(p);
            im += h[k] * sin(p);
        }
        double w = 0.42 - 0.5 * cos(2 * M_PI * i / (n - 1)) + 0.08 * cos(4 * M_PI * i / (n - 1));
        /* mix_filter() walks forward in time over the taps: a complex filter goes in reversed. */
        c->taps2[n - 1 - i] = (float)(re / M * w);
        c->taps2i[n - 1 - i] = (float)(im / M * w);
    }
    if (c->nhist2 != n - 1) {
        memset(c->hr2, 0, sizeof c->hr2);
        memset(c->hi2, 0, sizeof c->hi2);
    }
    c->ntaps2 = n;
    c->nhist2 = n - 1;
}

static void design(channel *c)
{
    /* Blackman-windowed sinc. c->cutoff is the passband edge: the signal must pass flat up to it.
       Anything above fo - edge folds into the band after decimation, so the transition can use
       the room between: the wider it is, the fewer taps (the work) the filter needs. */
    double fo = fs / c->decim;
    double edge = c->cutoff;
    double trans = (fo - 2 * edge) * 0.9;
    if (trans < fo * 0.15) trans = fo * 0.15;
    if (trans < 10e3) trans = 10e3;
    c->ntaps2 = c->sharp > 0 && c->sharp < trans ? lowpass(c->taps2, fo, edge, c->sharp) : 0;
    c->nhist2 = c->ntaps2 ? c->ntaps2 - 1 : 0;
    memset(c->hr2, 0, sizeof c->hr2);
    memset(c->hi2, 0, sizeof c->hi2);
    if (nshape) design_equal(c);
    int n = (int)(5.5 * fs / trans) | 1;
    if (n > MAXTAPS - 1) n = (MAXTAPS - 1) | 1;
    if (c->decim == 1 && edge >= fs * 0.4) n = 1;
    double fc = (edge + trans / 2) / fs, sum = 0;
    for (int i = 0; i < n; i++) {
        double m = i - (n - 1) / 2.0;
        double s = m == 0 ? 2 * fc : sin(2 * M_PI * fc * m) / (M_PI * m);
        double w = n == 1 ? 1 : 0.42 - 0.5 * cos(2 * M_PI * i / (n - 1)) + 0.08 * cos(4 * M_PI * i / (n - 1));
        c->taps[i] = (float)(s * w);
        sum += s * w;
    }
    for (int i = 0; i < n; i++) c->taps[i] /= (float)sum;
    c->ntaps = n;
    c->nhist = n - 1;
    memset(c->hr, 0, sizeof(float) * (n - 1));
    memset(c->hi, 0, sizeof(float) * (n - 1));
    c->phase = 0;
    c->w = -2 * M_PI * c->offset / fs;
    c->ph = 0;
}

static time_t cfg_mtime;
static long cfg_mtime_ns;

static void read_config(const char *path)
{
    struct stat st;
    if (stat(path, &st) != 0) return;
    if (st.st_mtime == cfg_mtime && st.st_mtim.tv_nsec == cfg_mtime_ns) return;
    cfg_mtime = st.st_mtime;
    cfg_mtime_ns = st.st_mtim.tv_nsec;
    FILE *f = fopen(path, "r");
    if (!f) return;
    int seen[NCH] = {0};
    char line[256];
    while (fgets(line, sizeof line, f)) {
        int n, decim;
        double off, cut, sharp = 0;
        if (sscanf(line, "%d %lf %d %lf %lf", &n, &off, &decim, &cut, &sharp) < 4) continue;
        if (n < 0 || n >= NCH || decim < 1) continue;
        channel *c = &ch[n];
        seen[n] = 1;
        if (c->on && c->decim == decim && c->cutoff == cut && c->sharp == sharp) {
            if (c->offset != off) {              /* retune: keep the filter, move the oscillator */
                c->offset = off;
                c->w = -2 * M_PI * off / fs;
                if (nshape) design_equal(c);
                ring_reset(c);                   /* samples of the old station: not wanted */
            }
            continue;
        }
        c->on = 1;
        ring_reset(c);
        c->offset = off;
        c->decim = decim;
        c->cutoff = cut;
        c->sharp = sharp;
        design(c);
        fprintf(stderr, "ddc: channel %d offset %+.0f Hz, /%d, cutoff %.0f Hz, %d+%d taps\n", n, off, decim, cut, c->ntaps, c->ntaps2);
    }
    fclose(f);
    for (int n = 0; n < NCH; n++)
        if (!seen[n] && ch[n].on) {
            ch[n].on = 0;
            ch[n].rlen = 0;
            ch[n].written = 0;
            if (ch[n].fd >= 0) { close(ch[n].fd); ch[n].fd = -1; }
            fprintf(stderr, "ddc: channel %d off\n", n);
        }
}

/* AVX2/FMA where the CPU has them (chosen when ddc starts), plain x86-64 otherwise. */
#if defined(__x86_64__) && defined(__GNUC__) && !defined(__clang__)
#define FAST __attribute__((target_clones("arch=haswell", "default")))
#else
#define FAST
#endif

FAST static int mix_filter(channel *c, const float *inr, const float *ini, int count)
{
    /* Mix into the history after the previous block's tail: 8 oscillators side by side, each
       stepping 8 samples, so the loop vectorises; phases are recomputed exactly every block. */
    float *hr = c->hr + c->nhist, *hi = c->hi + c->nhist;
    float pr[8], pi[8];
    for (int j = 0; j < 8; j++) { pr[j] = (float)cos(c->ph + c->w * j); pi[j] = (float)sin(c->ph + c->w * j); }
    const float sr = (float)cos(8 * c->w), si = (float)sin(8 * c->w);
    for (int i = 0; i + 8 <= count; i += 8) {
        for (int j = 0; j < 8; j++) {
            float xr = inr[i + j], xi = ini[i + j];
            hr[i + j] = xr * pr[j] - xi * pi[j];
            hi[i + j] = xr * pi[j] + xi * pr[j];
        }
        for (int j = 0; j < 8; j++) {
            float t = pr[j] * sr - pi[j] * si;
            pi[j] = pr[j] * si + pi[j] * sr;
            pr[j] = t;
        }
    }
    c->ph = fmod(c->ph + c->w * count, 2 * M_PI);

    int total = c->nhist + count, nout = 0;
    int n = c->ntaps, i = c->phase;
    const float *t = c->taps;
    for (; i + n <= total; i += c->decim) {
        const float *xr = c->hr + i, *xi = c->hi + i;
        float ar = 0, ai = 0;
#pragma omp simd reduction(+:ar,ai)
        for (int k = 0; k < n; k++) { ar += xr[k] * t[k]; ai += xi[k] * t[k]; }
        c->out[nout++] = ar + I * ai;
    }
    c->phase = i - (total - (n - 1));
    memmove(c->hr, c->hr + total - (n - 1), sizeof(float) * (n - 1));
    memmove(c->hi, c->hi + total - (n - 1), sizeof(float) * (n - 1));
    c->nhist = n - 1;
    return nout;
}

/* The second filter, over c->out in place: the same number of samples out as in. */
FAST static void sharpen(channel *c, int count)
{
    int n = c->ntaps2, h = c->nhist2;
    float *xr = c->hr2, *xi = c->hi2;
    const float *t = c->taps2, *o = (const float *)c->out;
    for (int i = 0; i < count; i++) { xr[h + i] = o[2 * i]; xi[h + i] = o[2 * i + 1]; }
    const float *u = c->taps2i;
    if (nshape) for (int i = 0; i < count; i++) {
        const float *pr = xr + i, *pi = xi + i;
        float a = 0, b = 0, d = 0, e = 0;
#pragma omp simd reduction(+:a,b,d,e)
        for (int k = 0; k < n; k++) { a += pr[k] * t[k]; b += pi[k] * u[k]; d += pi[k] * t[k]; e += pr[k] * u[k]; }
        c->out[i] = (a - b) + I * (d + e);
    }
    else for (int i = 0; i < count; i++) {
        const float *pr = xr + i, *pi = xi + i;
        float ar = 0, ai = 0;
#pragma omp simd reduction(+:ar,ai)
        for (int k = 0; k < n; k++) { ar += pr[k] * t[k]; ai += pi[k] * t[k]; }
        c->out[i] = ar + I * ai;
    }
    memmove(xr, xr + count, sizeof(float) * h);
    memmove(xi, xi + count, sizeof(float) * h);
}

static void process(channel *c, const float *inr, const float *ini, int count)
{
    int nout = mix_filter(c, inr, ini, count);
    if (nout == 0) return;
    if (c->ntaps2) sharpen(c, nout);
    if (c->fd < 0) {
        char path[512];
        snprintf(path, sizeof path, outfmt, (int)(c - ch));
        c->fd = open(path, O_WRONLY | O_NONBLOCK);
        if (c->fd < 0) return;                    /* no reader yet */
        if (blocking) fcntl(c->fd, F_SETFL, fcntl(c->fd, F_GETFL) & ~O_NONBLOCK);
        /* A pipe holds 64 kB by default: 1 MB (the unprivileged maximum) absorbs the reader's
           pauses (an LDPC batch) without dropping samples. */
        if (fcntl(c->fd, F_SETPIPE_SZ, 1 << 20) < 0) fcntl(c->fd, F_SETPIPE_SZ, 1 << 18);
    }
    size_t want = (size_t)nout * sizeof(float complex);
    c->total += nout;
    if (blocking) {
        ssize_t w = write(c->fd, c->out, want);
        if (w < 0 && errno == EPIPE) { close(c->fd); c->fd = -1; }
        return;
    }
    if (!c->ring) {
        c->ring = malloc(RING);
        if (!c->ring) return;
        c->rhead = c->rlen = 0;
    }
    /* Append; when the buffer is full the reader is too slow, not just pausing: drop. */
    if (c->rlen + want > RING) c->dropped += nout;
    else {
        size_t tail = (c->rhead + c->rlen) % RING, first = want;
        if (first > RING - tail) first = RING - tail;
        memcpy(c->ring + tail, c->out, first);
        memcpy(c->ring, (char *)c->out + first, want - first);
        c->rlen += want;
    }
    /* Write what the pipe takes, in whole samples. */
    while (c->rlen) {
        size_t n = c->rlen;
        if (n > RING - c->rhead) n = RING - c->rhead;
        ssize_t w = write(c->fd, c->ring + c->rhead, n);
        if (w < 0) {
            if (errno == EPIPE) { close(c->fd); c->fd = -1; c->rlen = 0; c->written = 0; }
            break;                                /* EAGAIN: try again next block */
        }
        c->rhead = (c->rhead + w) % RING;
        c->rlen -= w;
        c->written += w;
        if ((size_t)w < n) break;
    }
}

static void report(void)
{
    for (int n = 0; n < NCH; n++) {
        channel *c = &ch[n];
        if (c->dropped)
            fprintf(stderr, "ddc: channel %d dropped %.1f%% of its samples (reader too slow), buffer %.1f s\n",
                    n, 100.0 * c->dropped / (c->total ? c->total : 1),
                    c->decim ? c->rlen / (8.0 * fs / c->decim) : 0.0);
        c->dropped = c->total = 0;
    }
}

/* ---- spectrum of the whole capture (for DATV-OT's SDR spectrum), written a few times a second */

#define SPEC_N 2048
static const char *specpath;
static float spec_acc[SPEC_N], spec_win[SPEC_N];
static int spec_count;
static float complex spec_tw[SPEC_N / 2];

static void spec_init(void)
{
    for (int i = 0; i < SPEC_N; i++) spec_win[i] = 0.5f - 0.5f * cosf(2 * (float)M_PI * i / (SPEC_N - 1));
    for (int i = 0; i < SPEC_N / 2; i++) spec_tw[i] = cexpf(-I * 2 * (float)M_PI * i / SPEC_N);
}

static void fft(float complex *x)
{
    for (int i = 1, j = 0; i < SPEC_N; i++) {
        int bit = SPEC_N >> 1;
        for (; j & bit; bit >>= 1) j ^= bit;
        j ^= bit;
        if (i < j) { float complex t = x[i]; x[i] = x[j]; x[j] = t; }
    }
    for (int len = 2; len <= SPEC_N; len <<= 1) {
        int step = SPEC_N / len;
        for (int i = 0; i < SPEC_N; i += len)
            for (int k = 0; k < len / 2; k++) {
                float complex u = x[i + k], v = x[i + k + len / 2] * spec_tw[k * step];
                x[i + k] = u + v;
                x[i + k + len / 2] = u - v;
            }
    }
}

/* One FFT from the start of a block (one in a few blocks is plenty for a display). */
static void spec_add(const float *inr, const float *ini)
{
    static float complex x[SPEC_N];
    for (int i = 0; i < SPEC_N; i++) x[i] = (inr[i] + I * ini[i]) * spec_win[i];
    fft(x);
    for (int i = 0; i < SPEC_N; i++) {
        int k = (i + SPEC_N / 2) % SPEC_N;              /* lowest frequency first */
        spec_acc[i] += crealf(x[k]) * crealf(x[k]) + cimagf(x[k]) * cimagf(x[k]);
    }
    spec_count++;
}

/* ---- overload: how many samples sit at the largest value seen. A clipping ADC piles samples up at
 * its limit; noise and unclipped signals reach their largest value only once or twice. This works
 * whatever the SDR's sample width (RTL 8 bits, Pluto / Lime 12, SDRplay 14, HackRF 8 shifted up).
 * Written every 2 s to <spectrum>.clip as "samples at-max max" (I and Q counted separately). */
static long clip_total, clip_atmax;
static int clip_max;

static void clip_block(const unsigned char *raw, int s16)
{
    int m = 0;
    long c = 0;
    if (s16) {
        const int16_t *p = (const int16_t *)raw;
        for (int i = 0; i < 2 * BLOCK; i++) { int v = p[i] < 0 ? -p[i] : p[i]; if (v > m) { m = v; c = 1; } else if (v == m) c++; }
    } else {
        for (int i = 0; i < 2 * BLOCK; i++) { int v = 2 * raw[i] - 255; if (v < 0) v = -v; if (v > m) { m = v; c = 1; } else if (v == m) c++; }
    }
    if (m > clip_max) { clip_max = m; clip_atmax = c; }
    else if (m == clip_max) clip_atmax += c;
    clip_total += 2 * BLOCK;
}

static void clip_write(void)
{
    if (!clip_total) return;
    char path[600], tmp[620];
    snprintf(path, sizeof path, "%s.clip", specpath);
    snprintf(tmp, sizeof tmp, "%s.new", path);
    FILE *f = fopen(tmp, "w");
    if (!f) return;
    fprintf(f, "%ld %ld %d\n", clip_total, clip_atmax, clip_max);
    fclose(f);
    rename(tmp, path);
    clip_total = clip_atmax = 0;
    clip_max = 0;
}

/* Average to dB, write atomically (the reader never sees half a file). */
static void spec_write(void)
{
    if (!spec_count) return;
    char tmp[600];
    snprintf(tmp, sizeof tmp, "%s.new", specpath);
    FILE *f = fopen(tmp, "wb");
    if (!f) return;
    float db[SPEC_N];
    for (int i = 0; i < SPEC_N; i++) { db[i] = 10.0f * log10f(spec_acc[i] / spec_count + 1e-12f); spec_acc[i] = 0; }
    /* The zero-IF SDRs' spike at the centre: not a station. */
    db[SPEC_N / 2] = db[SPEC_N / 2 - 1] = db[SPEC_N / 2 + 1] = 0.5f * (db[SPEC_N / 2 - 3] + db[SPEC_N / 2 + 3]);
    fwrite(db, sizeof db[0], SPEC_N, f);
    fclose(f);
    rename(tmp, specpath);
    spec_count = 0;
}

/* ---- one thread per channel: on a dual-core PC the four channels' mixing and filtering (the
   heavy part) were all on one core, and that core fell behind ("ddc not keeping up") while the
   other had room. The main thread reads the next block and makes the spectrum meanwhile. */
static pthread_barrier_t blk_start, blk_done;
static const float *blk_r, *blk_i;
static volatile int blk_quit;

static void *channel_worker(void *arg)
{
    channel *c = (channel *)arg;
    for (;;) {
        pthread_barrier_wait(&blk_start);
        if (blk_quit) return NULL;
        if (c->on) process(c, blk_r, blk_i, BLOCK);
        pthread_barrier_wait(&blk_done);
    }
}

int main(int argc, char **argv)
{
    const char *cfg = NULL, *fmt = "u8";
    fs = 2.4e6;
    outfmt = "/tmp/vwh/rx%d.iq";
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "-f") && i + 1 < argc) fs = atof(argv[++i]);
        else if (!strcmp(argv[i], "-c") && i + 1 < argc) cfg = argv[++i];
        else if (!strcmp(argv[i], "-o") && i + 1 < argc) outfmt = argv[++i];
        else if (!strcmp(argv[i], "-i") && i + 1 < argc) fmt = argv[++i];
        else if (!strcmp(argv[i], "-q") && i + 1 < argc) read_shape(argv[++i]);
        else if (!strcmp(argv[i], "-b")) blocking = 1;
        else if (!strcmp(argv[i], "-s") && i + 1 < argc) specpath = argv[++i];
        else { fprintf(stderr, "usage: ddc -f HZ -c channels.txt -o /path/rx%%d.iq [-i u8|s16] [-s spectrum.bin] [-q passband.txt]\n"); return 1; }
    }
    if (specpath) spec_init();
    struct timespec lastspec = {0}, lastclip = {0};
    long nblock = 0;
    if (!cfg) { fprintf(stderr, "ddc: -c channels.txt needed\n"); return 1; }
    signal(SIGPIPE, SIG_IGN);
    for (int n = 0; n < NCH; n++) ch[n].fd = -1;
    int s16 = !strcmp(fmt, "s16");
    size_t bps = s16 ? 4 : 2;
    unsigned char *raw = malloc(BLOCK * bps);
    float *inr = malloc(sizeof(float) * BLOCK), *ini = malloc(sizeof(float) * BLOCK);
    pthread_barrier_init(&blk_start, NULL, NCH + 1);
    pthread_barrier_init(&blk_done, NULL, NCH + 1);
    blk_r = inr; blk_i = ini;
    for (int n = 0; n < NCH; n++) {
        pthread_t t;
        pthread_create(&t, NULL, channel_worker, &ch[n]);
        pthread_detach(t);
    }
    struct timespec last = {0}, lastrep = {0};
    for (;;) {
        size_t got = 0;
        while (got < BLOCK * bps) {
            ssize_t r = read(0, raw + got, BLOCK * bps - got);
            if (r <= 0) { if (r < 0 && errno == EINTR) continue; return 0; }
            got += r;
        }
        if (s16) {
            const int16_t *p = (const int16_t *)raw;
            for (int i = 0; i < BLOCK; i++) { inr[i] = p[2 * i] / 256.0f; ini[i] = p[2 * i + 1] / 256.0f; }
        } else {
            for (int i = 0; i < BLOCK; i++) { inr[i] = raw[2 * i] - 127.5f; ini[i] = raw[2 * i + 1] - 127.5f; }
        }
        struct timespec now;
        clock_gettime(CLOCK_MONOTONIC, &now);
        if (now.tv_sec != last.tv_sec || now.tv_nsec - last.tv_nsec > 200000000L) {
            read_config(cfg);
            if (now.tv_sec - lastrep.tv_sec >= 5) { report(); lastrep = now; }
            last = now;
        }
        pthread_barrier_wait(&blk_start);           /* the channels work on this block ... */
        if (specpath) {
            if (nblock % 4 == 0) spec_add(inr, ini);
            if (nblock++ % 2 == 0) clip_block(raw, s16);
            if (now.tv_sec - lastclip.tv_sec >= 2) { clip_write(); lastclip = now; }
            if (now.tv_sec * 1000000000L + now.tv_nsec - (lastspec.tv_sec * 1000000000L + lastspec.tv_nsec) > 250000000L) {
                spec_write();
                lastspec = now;
            }
        }
        pthread_barrier_wait(&blk_done);            /* ... and are done before the next is read */
    }
}
