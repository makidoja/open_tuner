/*
 * ddc: split one wide IQ capture into up to 4 narrow channels (virtual Winter Hill).
 *
 *   rtl_sdr -s 2400000 ... - | ddc -f 2400000 -c channels.txt -o /tmp/vwh/rx%d.iq [-i u8|s16]
 *
 * channels.txt (re-read whenever it changes), one line per active channel:
 *   <n 0..3> <offset Hz from capture centre> <decimation> <cutoff Hz>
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
    double complex nco, step;     /* oscillator for mixing */
    float taps[MAXTAPS];
    float complex hist[MAXTAPS + BLOCK];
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
    /* Blackman-windowed sinc, transition about a quarter of the output rate. */
    double fo = fs / c->decim;
    double trans = fo * 0.25;
    if (trans < 10e3) trans = 10e3;
    int n = (int)(5.5 * fs / trans) | 1;
    if (n > MAXTAPS - 1) n = (MAXTAPS - 1) | 1;
    if (c->decim == 1 && c->cutoff >= fs * 0.45) n = 1;
    double fc = c->cutoff / fs, sum = 0;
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
    memset(c->hist, 0, sizeof(float complex) * (n - 1));
    c->phase = 0;
    c->step = cexp(-I * 2 * M_PI * c->offset / fs);
    c->nco = 1;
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
                c->step = cexp(-I * 2 * M_PI * off / fs);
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

static void process(channel *c, const float complex *in, int count)
{
    /* Mix into the history buffer after the previous block's tail. */
    float complex *h = c->hist + c->nhist;
    double complex nco = c->nco, step = c->step;
    for (int i = 0; i < count; i++) {
        h[i] = in[i] * (float complex)nco;
        nco *= step;
    }
    /* Keep the oscillator on the unit circle. */
    c->nco = nco / cabs(nco);
    int total = c->nhist + count, nout = 0;
    int n = c->ntaps, i = c->phase;
    for (; i + n <= total; i += c->decim) {
        float complex acc = 0;
        const float complex *x = c->hist + i;
        for (int k = 0; k < n; k++) acc += x[k] * c->taps[k];
        c->out[nout++] = acc;
    }
    c->phase = i - (total - (n - 1));
    memmove(c->hist, c->hist + total - (n - 1), sizeof(float complex) * (n - 1));
    c->nhist = n - 1;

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
    float complex *in = malloc(sizeof(float complex) * BLOCK);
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
            for (int i = 0; i < BLOCK; i++) in[i] = (p[2 * i] + I * p[2 * i + 1]) / 256.0f;
        } else {
            for (int i = 0; i < BLOCK; i++) in[i] = (raw[2 * i] - 127.5f) + I * (raw[2 * i + 1] - 127.5f);
        }
        struct timespec now;
        clock_gettime(CLOCK_MONOTONIC, &now);
        if (now.tv_sec != last.tv_sec || now.tv_nsec - last.tv_nsec > 200000000L) {
            read_config(cfg);
            if (now.tv_sec - lastrep.tv_sec >= 5) { report(); lastrep = now; }
            last = now;
        }
        for (int n = 0; n < NCH; n++)
            if (ch[n].on) process(&ch[n], in, BLOCK);
    }
}
