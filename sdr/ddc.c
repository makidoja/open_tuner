/*
 * ddc: split one wide IQ capture into up to 4 narrow channels (virtual Winter Hill).
 *
 *   rtl_sdr -s 2400000 ... - | ddc -f 2400000 -c channels.txt -o /tmp/vwh/rx%d.iq [-i u8|s16]
 *
 * channels.txt (re-read whenever it changes), one line per active channel:
 *   <n 0..3> <offset Hz from capture centre> <decimation> <passband edge Hz>
 * A channel not listed is off.
 *
 * Each channel: mix by -offset, windowed-sinc low-pass, decimate, write complex float32 to the
 * FIFO (path with %d = n). Writes never block: a channel whose reader is missing or slow drops
 * samples instead of holding up the others.
 *
 * GPL v3, M0CKE (DATV-OT).
 */
#define _GNU_SOURCE
#include <complex.h>
#include <errno.h>
#include <fcntl.h>
#include <math.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>

#define NCH 4
#define BLOCK 16384
#define MAXTAPS 1024

typedef struct {
    int on, decim, ntaps, fd, phase;
    double offset, cutoff;
    double ph, w;                 /* oscillator for mixing: phase, and step per input sample */
    float taps[MAXTAPS];
    /* Mixed input, real and imaginary parts apart so the filter runs on vector instructions. */
    float hr[MAXTAPS + BLOCK], hi[MAXTAPS + BLOCK];
    int nhist;
    float complex out[BLOCK];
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
        double off, cut;
        if (sscanf(line, "%d %lf %d %lf", &n, &off, &decim, &cut) != 4) continue;
        if (n < 0 || n >= NCH || decim < 1) continue;
        channel *c = &ch[n];
        seen[n] = 1;
        if (c->on && c->decim == decim && c->cutoff == cut) {
            if (c->offset != off) {              /* retune: keep the filter, move the oscillator */
                c->offset = off;
                c->w = -2 * M_PI * off / fs;
                ring_reset(c);                   /* samples of the old station: not wanted */
            }
            continue;
        }
        c->on = 1;
        ring_reset(c);
        c->offset = off;
        c->decim = decim;
        c->cutoff = cut;
        design(c);
        fprintf(stderr, "ddc: channel %d offset %+.0f Hz, /%d, cutoff %.0f Hz, %d taps\n", n, off, decim, cut, c->ntaps);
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

static void process(channel *c, const float *inr, const float *ini, int count)
{
    int nout = mix_filter(c, inr, ini, count);
    if (nout == 0) return;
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
        else if (!strcmp(argv[i], "-b")) blocking = 1;
        else { fprintf(stderr, "usage: ddc -f HZ -c channels.txt -o /path/rx%%d.iq [-i u8|s16]\n"); return 1; }
    }
    if (!cfg) { fprintf(stderr, "ddc: -c channels.txt needed\n"); return 1; }
    signal(SIGPIPE, SIG_IGN);
    for (int n = 0; n < NCH; n++) ch[n].fd = -1;
    int s16 = !strcmp(fmt, "s16");
    size_t bps = s16 ? 4 : 2;
    unsigned char *raw = malloc(BLOCK * bps);
    float *inr = malloc(sizeof(float) * BLOCK), *ini = malloc(sizeof(float) * BLOCK);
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
        for (int n = 0; n < NCH; n++)
            if (ch[n].on) process(&ch[n], inr, ini, BLOCK);
    }
}
