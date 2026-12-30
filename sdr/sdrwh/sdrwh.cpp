// sdrwh: one SDR as a BATC Winter Hill with up to 4 receivers, for DATV-OT (Windows and Linux).
//
// One process: the radio (SDR-Tiouner's native drivers: SDRplay, RTL-SDR, Airspy, Pluto, Lime ...,
// each loading the radio's own library at run time), a channel per receiver (mix, low-pass,
// decimate to about 2 MS/s), OnAir's DVB-S/S2 receiver per channel, and the Winter Hill UDP
// protocol: tune commands on base+21+n, status to base+1, the TS to base+41+n of the PC that tunes
// it, and the capture's spectrum to base+50 (DATV-OT's QO-100 / SDR spectrum switch).
//
// GPL-3.0-or-later. DATV-OT by M0CKE.
// Based on OnAir by Kristijonas Adomaitis - https://on-air.dev
// OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
// (the receiver and radio drivers are OnAir's core as carried by Daniel HB9IIU's SDR-Tiouner)

#include "dect2/dvbs_rx.h"
#include "dect2/ring.h"
#include "dect2/source.h"

#include <atomic>
#include <condition_variable>
#include <deque>
#include <chrono>
#include <cmath>
#include <complex>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
typedef SOCKET sock_t;
#define CLOSESOCK closesocket
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <signal.h>
#include <sys/socket.h>
#include <unistd.h>
typedef int sock_t;
#define INVALID_SOCKET (-1)
#define CLOSESOCK close
#endif

#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

using namespace dect2;
using Clock = std::chrono::steady_clock;

static const char* VERSION_TEXT =
    "sdrwh (DATV-OT): one SDR as a Winter Hill with up to 4 receivers\n"
    "Based on OnAir by Kristijonas Adomaitis - https://on-air.dev\n"
    "OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md\n"
    "Radio drivers and receiver via Daniel HB9IIU's SDR-Tiouner. GPL-3.0-or-later.\n";

// ---------------------------------------------------------------- log

static std::mutex g_logLock;
static void logf(const char* fmt, ...) {
    char text[1024];
    va_list ap; va_start(ap, fmt); vsnprintf(text, sizeof text, fmt, ap); va_end(ap);
    time_t t = time(nullptr);
    struct tm tmv;
#ifdef _WIN32
    localtime_s(&tmv, &t);
#else
    localtime_r(&t, &tmv);
#endif
    std::lock_guard<std::mutex> l(g_logLock);
    printf("%02d:%02d:%02d %s\n", tmv.tm_hour, tmv.tm_min, tmv.tm_sec, text);
    fflush(stdout);
}

static double seconds() { return std::chrono::duration<double>(Clock::now().time_since_epoch()).count(); }

// ---------------------------------------------------------------- UDP

static sock_t udpSocket(int bindPort, bool loopbackOnly = false) {
    sock_t s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) return s;
    if (bindPort > 0) {
        sockaddr_in a{}; a.sin_family = AF_INET; a.sin_port = htons((unsigned short)bindPort);
        a.sin_addr.s_addr = htonl(loopbackOnly ? INADDR_LOOPBACK : INADDR_ANY);
        if (bind(s, (sockaddr*)&a, sizeof a) != 0) { CLOSESOCK(s); return INVALID_SOCKET; }
    }
    return s;
}

static void udpSend(sock_t s, const std::string& host, int port, const void* data, size_t n) {
    sockaddr_in a{}; a.sin_family = AF_INET; a.sin_port = htons((unsigned short)port);
    if (inet_pton(AF_INET, host.c_str(), &a.sin_addr) != 1) return;
    sendto(s, (const char*)data, (int)n, 0, (sockaddr*)&a, sizeof a);
}

// ---------------------------------------------------------------- state (the LNB's frequency error)

static std::string statePath() {
#ifdef _WIN32
    const char* base = getenv("APPDATA");
    std::string dir = std::string(base ? base : ".") + "\\DATV-OT";
    CreateDirectoryA(dir.c_str(), nullptr);
    return dir + "\\sdrwh-state.txt";
#else
    const char* home = getenv("HOME");
    std::string dir = std::string(home ? home : ".") + "/.config/opentuner-sdr";
    std::string cmd = "mkdir -p '" + dir + "'";
    (void)!system(cmd.c_str());
    return dir + "/sdrwh-state.txt";
#endif
}

static double loadLnbErrorKhz() {
    FILE* f = fopen(statePath().c_str(), "r");
    if (!f) return 0;
    double v = 0;
    if (fscanf(f, "lnb_error_khz=%lf", &v) != 1) v = 0;
    fclose(f);
    return v;
}

static void saveLnbErrorKhz(double v) {
    FILE* f = fopen(statePath().c_str(), "w");
    if (!f) return;
    fprintf(f, "lnb_error_khz=%.1f\n", v);
    fclose(f);
}

// ---------------------------------------------------------------- DVB-S2 tables

static const char* modcodName(int mc) {
    static const char* n[] = { "", "QPSK 1/4", "QPSK 1/3", "QPSK 2/5", "QPSK 1/2", "QPSK 3/5", "QPSK 2/3", "QPSK 3/4",
        "QPSK 4/5", "QPSK 5/6", "QPSK 8/9", "QPSK 9/10", "8PSK 3/5", "8PSK 2/3", "8PSK 3/4", "8PSK 5/6", "8PSK 8/9",
        "8PSK 9/10", "16APSK 2/3", "16APSK 3/4", "16APSK 4/5", "16APSK 5/6", "16APSK 8/9", "16APSK 9/10",
        "32APSK 3/4", "32APSK 4/5", "32APSK 5/6", "32APSK 8/9", "32APSK 9/10" };
    return mc >= 1 && mc <= 28 ? n[mc] : "";
}
// Ideal Es/N0 (dB) for quasi-error-free decoding, EN 302 307-1 table 13; the margin shown is against
// ideal + what this decoder needs more (measured: QPSK 2/3 clean down to MER 4.2).
static const double IDEAL[29] = { 0, -2.35, -1.24, -0.30, 1.00, 2.23, 3.10, 4.03, 4.68, 5.18, 6.20, 6.42, 5.50, 6.62,
    7.91, 9.35, 10.69, 10.98, 8.97, 10.21, 11.03, 11.61, 12.89, 13.13, 12.73, 13.64, 14.28, 15.69, 16.05 };
static const double DECODER_LOSS = 1.0;

// ---------------------------------------------------------------- settings

struct Args {
    std::string radio;             // part of the radio's name or board ("sdrplay", "rtl", ...); empty = the first
    int radioIndex = 0;            // the Nth SDR that matches --radio (0 = the first): two of the same make
    double rate = 0;               // capture rate; 0 = the radio's choice (10 MS/s SDRplay, 2.4 RTL-SDR, else 6)
    double gainDb = NAN;           // NAN: automatic (aims the radio's input at about -35 dBFS)
    int receivers = 4;
    int base = 9900;
    double lnbErrorKhz = NAN;
    bool list = false;
    std::string file;              // tests: a recording (8-bit unsigned I/Q, as rtl_sdr writes) instead of a radio
    double fileCentreMhz = 0;      // the recording's centre (IF MHz)
    std::string record;            // --record PATH: save a few seconds of the radio as 8-bit I/Q (plays back with --file)
    double recordSeconds = 3;
};
static std::mutex g_levelLock;
static double g_inPow = 0, g_inPeak = 0; static long g_inN = 0;   // the radio's level (5 s window)
static double g_agcPow = 0, g_agcPeak = 0; static long g_agcN = 0; // the same, for the gain control (1 s window)
static double g_gainDb = 40;                                       // the gain in use
static double g_ovPeak = 0;                                        // the highest input sample (5 s window), for the overload warning
static bool g_overloaded = false;

// ---------------------------------------------------------------- one receiver

struct Receiver {
    int n = 0;                     // 0..3
    std::string name;              // "RXA"
    std::mutex m;

    // what is tuned (under m)
    bool active = false;
    long long freqKhz = 0, loKhz = 9750000;
    int srKs = 0;
    std::string controller;
    double offsetHz = 0;           // the station from the capture centre (LNB error included)
    double tunedAt = 0;
    // Nothing found: the receiver rests between searches (a searching decoder uses most of a core,
    // a locked one about 10%), so receivers left on empty channels do not load the PC.
    double restUntil = 0;
    int emptySearches = 0;

    // channel filter (capture thread only, rebuilt under m when tuned)
    int decim = 1;
    std::vector<float> taps, hr, hi;
    int nhist = 0, phase = 0;
    double ph = 0, w = 0;
    bool rebuild = false;
    std::unique_ptr<DvbsReceiver> rx;
    double rxRate = 0;

    // its own thread: blocks of the capture queue here (so 4 receivers use 4 cores)
    std::deque<std::shared_ptr<const std::vector<cf32>>> queue;
    std::condition_variable cv;
    uint64_t queueDrops = 0;
    double tChan = 0, tDec = 0;
    double chPow = 0; long chN = 0;     // level out of the channel filter (5 s window)         // seconds spent in the channel filter and in the decoder (5 s window)
    bool wDirty = false;                // the LNB error moved: new oscillator step
    double learnHoldUntil = 0;          // its carrier reading is from before the last LNB move: not used until then
    // Signal tab meters, from the capture's spectrum (under m): the channel's power (about dBm: an
    // SDR's level depends on its gain and make) and its level over the noise floor (C/N, dB).
    double rfDbm = NAN, cnDb = NAN;

    // output and status
    sock_t ts = INVALID_SOCKET;
    std::vector<uint8_t> tsBuf;
    double lastTs = 0;
    long tsPackets = 0, nulls = 0;
    std::string service, provider;
    bool picture = false, locked = false;
    DvbsTelemetry tel;
    uint64_t telSeq = 0;
};

static Args g_args;
static std::vector<std::unique_ptr<Receiver>> g_rx;
static std::mutex g_capLock;
static std::unique_ptr<IqSource> g_src;
static DeviceInfo g_dev;
static IqRing* g_ring = nullptr;
static double g_fs = 0, g_centreIf = 0;
static double g_lnbErrHz = 0;
// More than this is not an LNB error but a false lock (noise, or samples lost on an overloaded PC).
static const double MAX_LNB_ERROR_HZ = 600e3;
static std::string g_controller = "127.0.0.1";
static std::atomic<bool> g_quit{false};
static bool g_debug = false;

static double usableHz(int srKs) { return std::max(g_fs * 0.42 - srKs * 1000.0 * 0.7, g_fs * 0.05); }

// Read the SDT for the service and provider names; count nulls.
static void inspect(Receiver& r, const uint8_t* p) {
    if (p[0] != 0x47) return;
    int pid = ((p[1] & 0x1F) << 8) | p[2];
    r.tsPackets++;
    if (pid == 0x1FFF) { r.nulls++; return; }
    if (pid != 0x11 || !(p[1] & 0x40)) return;
    int q = 4;
    if (p[3] & 0x20) q += 1 + p[4];
    if (q >= 188) return;
    q += 1 + p[q];
    if (q + 11 >= 188 || p[q] != 0x42) return;
    int secLen = ((p[q + 1] & 0x0F) << 8) | p[q + 2];
    int end = std::min(q + 3 + secLen - 4, 188), s = q + 11;
    while (s + 5 <= end) {
        int dl = ((p[s + 3] & 0x0F) << 8) | p[s + 4];
        int d = s + 5, dend = std::min(d + dl, end);
        while (d + 2 <= dend) {
            int tag = p[d], ln = p[d + 1];
            if (tag == 0x48 && d + 4 < dend) {
                int pl = p[d + 3];
                if (d + 4 + pl >= dend) return;
                int sl = p[d + 4 + pl];
                if (d + 5 + pl + sl > dend) return;
                r.provider.assign((const char*)p + d + 4, pl);
                r.service.assign((const char*)p + d + 5 + pl, sl);
                return;
            }
            d += 2 + ln;
        }
        s = dend;
    }
}

// The decoded TS: to the controller, 7 packets per datagram; also service names and timing.
static void onPackets(Receiver& r, const uint8_t* pk, size_t count) {
    std::string dest;
    {
        std::lock_guard<std::mutex> l(r.m);
        for (size_t i = 0; i < count; i++) inspect(r, pk + 188 * i);
        r.lastTs = seconds();
        if (!r.picture) { r.picture = true; logf("%s: picture", r.name.c_str()); }
        dest = r.controller.empty() ? g_controller : r.controller;
        r.tsBuf.insert(r.tsBuf.end(), pk, pk + 188 * count);
    }
    std::vector<uint8_t> send;
    {
        std::lock_guard<std::mutex> l(r.m);
        size_t whole = r.tsBuf.size() / 1316 * 1316;
        send.assign(r.tsBuf.begin(), r.tsBuf.begin() + whole);
        r.tsBuf.erase(r.tsBuf.begin(), r.tsBuf.begin() + whole);
    }
    for (size_t i = 0; i < send.size(); i += 1316)
        udpSend(r.ts, dest, g_args.base + 41 + r.n, send.data() + i, 1316);
}

// Channel filter: Blackman-windowed sinc, flat up to the edge, the transition using the room before
// what folds into the band after decimation (as ddc.c).
static void designChannel(Receiver& r) {
    // OnAir's receiver wants 2 MS/s or more, and about 1.3 samples per symbol times (1 + roll-off):
    // 2 MS/s for the narrowband stations, more for the 1.5 MS beacon.
    double need = std::max(2.0e6, 1.35 * 1.35 * r.srKs * 1000.0);
    int d = std::max(1, (int)(g_fs / need));
    double fo = g_fs / d;
    double edge = std::min(0.5 * 1.35 * r.srKs * 1000.0 + 300e3, 0.4 * fo);
    double trans = std::max((fo - 2 * edge) * 0.9, std::max(fo * 0.15, 10e3));
    int n = ((int)(5.5 * g_fs / trans)) | 1;
    n = std::min(n, 1023);
    double fc = (edge + trans / 2) / g_fs, sum = 0;
    r.taps.assign(n, 0.0f);
    for (int i = 0; i < n; i++) {
        double mm = i - (n - 1) / 2.0;
        double sv = mm == 0 ? 2 * fc : sin(2 * M_PI * fc * mm) / (M_PI * mm);
        double wv = n == 1 ? 1 : 0.42 - 0.5 * cos(2 * M_PI * i / (n - 1)) + 0.08 * cos(4 * M_PI * i / (n - 1));
        r.taps[i] = (float)(sv * wv); sum += sv * wv;
    }
    for (auto& t : r.taps) t = (float)(t / sum);
    r.decim = d;
    r.nhist = n - 1;
    r.hr.assign(n - 1, 0.0f); r.hi.assign(n - 1, 0.0f);
    r.phase = 0;
    r.ph = 0;
    r.w = -2 * M_PI * r.offsetHz / g_fs;
    if (!r.rx || std::fabs(r.rxRate - fo) > 1) {
        r.rx = std::make_unique<DvbsReceiver>();
        r.rx->configure(fo);
        r.rxRate = fo;
        Receiver* rp = &r;
        r.rx->setPacketCallback([rp](const uint8_t* p, size_t np, double) { onPackets(*rp, p, np); });
    } else {
        r.rx->reset();
    }
    r.rx->setSymbolRate(r.srKs * 1000.0);
    r.rx->setStandardHint(0);
}

// Mix, filter and decimate one block into the receiver.
// (built with AVX2/FMA, as OnAir's receiver needs anyway)
#define FAST

// Mix, filter and decimate one block into the receiver: 8 oscillators side by side (each stepping 8
// samples, phases exact every block) and a real-tap FIR on split re/im, so both vectorise (as ddc.c).
FAST static void runChannel(Receiver& r, const float* inr, const float* ini, int count, std::vector<cf32>& out) {
    int n = (int)r.taps.size();
    r.hr.resize(r.nhist + count); r.hi.resize(r.nhist + count);
    float* hr = r.hr.data() + r.nhist; float* hi = r.hi.data() + r.nhist;
    float pr[8], pi[8];
    for (int j = 0; j < 8; j++) { pr[j] = (float)cos(r.ph + r.w * j); pi[j] = (float)sin(r.ph + r.w * j); }
    const float sr8 = (float)cos(8 * r.w), si8 = (float)sin(8 * r.w);
    for (int i = 0; i + 8 <= count; i += 8) {
        for (int j = 0; j < 8; j++) {
            float xr = inr[i + j], xi = ini[i + j];
            hr[i + j] = xr * pr[j] - xi * pi[j];
            hi[i + j] = xr * pi[j] + xi * pr[j];
        }
        for (int j = 0; j < 8; j++) {
            float t = pr[j] * sr8 - pi[j] * si8;
            pi[j] = pr[j] * si8 + pi[j] * sr8;
            pr[j] = t;
        }
    }
    r.ph = fmod(r.ph + r.w * count, 2 * M_PI);
    int total = r.nhist + count, i = r.phase;
    out.clear();
    const float* t = r.taps.data();
    double t0 = seconds();
    for (; i + n <= total; i += r.decim) {
        const float* xr = r.hr.data() + i; const float* xi = r.hi.data() + i;
        float ar = 0, ai = 0;
#pragma omp simd reduction(+:ar,ai)
        for (int k = 0; k < n; k++) { ar += xr[k] * t[k]; ai += xi[k] * t[k]; }
        out.emplace_back(ar, ai);
    }
    r.phase = i - (total - (n - 1));
    std::memmove(r.hr.data(), r.hr.data() + total - (n - 1), sizeof(float) * (n - 1));
    std::memmove(r.hi.data(), r.hi.data() + total - (n - 1), sizeof(float) * (n - 1));
    r.hr.resize(n - 1); r.hi.resize(n - 1);
    double t1 = seconds();
    double pw = 0;
    for (auto& v : out) pw += std::norm(v);
    if (!out.empty()) r.rx->feed(out.data(), out.size());
    double t2 = seconds();
    std::lock_guard<std::mutex> l(r.m);
    r.tChan += t1 - t0; r.tDec += t2 - t1;
    r.chPow += pw; r.chN += (long)out.size();
}

// One receiver's thread: its channel and decoder, from the blocks the capture thread queues.
static void receiverLoop(Receiver& r) {
    std::vector<float> inr, ini;
    std::vector<cf32> out;
    while (!g_quit) {
        std::shared_ptr<const std::vector<cf32>> blk;
        bool rebuild = false;
        {
            std::unique_lock<std::mutex> l(r.m);
            r.cv.wait_for(l, std::chrono::milliseconds(200), [&] { return !r.queue.empty() || g_quit; });
            if (r.queue.empty()) continue;
            blk = r.queue.front(); r.queue.pop_front();
            rebuild = r.rebuild; r.rebuild = false;
            if (r.wDirty) { r.w = -2 * M_PI * r.offsetHz / g_fs; r.wDirty = false; }
        }
        if (rebuild) designChannel(r);
        int count = (int)blk->size();
        inr.resize(count); ini.resize(count);
        for (int i = 0; i < count; i++) { inr[i] = (*blk)[i].real(); ini[i] = (*blk)[i].imag(); }
        runChannel(r, inr.data(), ini.data(), count, out);
    }
}

// ---------------------------------------------------------------- spectrum

static const int SPEC_N = 2048;
static float g_specAcc[SPEC_N];
static int g_specCount = 0;

static void fft(std::complex<float>* x, int n) {
    for (int i = 1, j = 0; i < n; i++) {
        int bit = n >> 1;
        for (; j & bit; bit >>= 1) j ^= bit;
        j ^= bit;
        if (i < j) std::swap(x[i], x[j]);
    }
    for (int len = 2; len <= n; len <<= 1) {
        double ang = -2 * M_PI / len;
        std::complex<float> wl((float)cos(ang), (float)sin(ang));
        for (int i = 0; i < n; i += len) {
            std::complex<float> wv(1, 0);
            for (int k = 0; k < len / 2; k++) {
                std::complex<float> u = x[i + k], v = x[i + k + len / 2] * wv;
                x[i + k] = u + v; x[i + k + len / 2] = u - v;
                wv *= wl;
            }
        }
    }
}

// QO-100: the wideband beacon (1.5 MS, centred on 10491.500 MHz) is always on. Where it shows in the
// capture is the LNB's error: measured from its two edges (half power) six times in a row (about
// 1.5 s), then handed to the status loop to correct, so the SDR spectrum, the BATC spectrum and the
// tuning agree without a lock first. Steps taking it past 600 kHz in all are not believed.
static std::atomic<double> g_beaconStepHz{0};
static std::atomic<bool> g_lnbReset{false};   // DATV-OT's RESET next to the SDR spectrum
static void beaconCheck(const float* db, int m, double spanHz, double centreMhz) {
    static std::vector<double> seen;
    double spanMhz = spanHz / 1e6, lo = centreMhz - spanMhz / 2, binMhz = spanMhz / m;
    int a = (int)((10491.5 - 1.6 - lo) / binMhz), b = (int)((10491.5 + 1.6 - lo) / binMhz);
    if (a < 0 || b >= m || b - a < 32 || g_beaconStepHz.load() != 0) return;
    int k = std::max(1, (int)(0.025 / binMhz));
    std::vector<float> sm(b - a);
    for (int i = 0; i < b - a; i++) {
        double acc = 0; int c = 0;
        for (int j = std::max(0, i - k); j <= std::min(b - a - 1, i + k); j++) { acc += db[a + j]; c++; }
        sm[i] = (float)(acc / c);
    }
    std::vector<float> all(db, db + m);
    std::nth_element(all.begin(), all.begin() + m / 4, all.end());
    float floorDb = all[m / 4];
    std::vector<float> ss = sm;
    std::nth_element(ss.begin(), ss.begin() + (int)(ss.size() * 0.9), ss.end());
    float top = ss[(int)(ss.size() * 0.9)];
    if (top - floorDb < 6) return;                         // beacon too weak to measure
    float half = floorDb + (top - floorDb) / 2;
    int peak = (int)(std::max_element(sm.begin(), sm.end()) - sm.begin());
    int left = peak, right = peak;
    while (left > 0 && sm[left - 1] >= half) left--;
    while (right < (int)sm.size() - 1 && sm[right + 1] >= half) right++;
    double width = (right - left + 1) * binMhz;
    if (width < 1.2 || width > 2.4) return;                // not the beacon's shape
    double centre = lo + (a + (left + right + 1) / 2.0) * binMhz;
    seen.push_back((centre - 10491.5) * 1e6);
    if (seen.size() < 6) return;
    std::vector<double> recent(seen.end() - 6, seen.end());
    seen.clear();
    auto mm = std::minmax_element(recent.begin(), recent.end());
    if (*mm.second - *mm.first > 30e3) return;             // not steady yet
    std::sort(recent.begin(), recent.end());
    double d = recent[3];
    if (std::fabs(d) < 15e3 || std::fabs(g_lnbErrHz + d) > MAX_LNB_ERROR_HZ) return;
    g_beaconStepHz = d;
}

static void specAdd(const float* inr, const float* ini) {
    static std::vector<std::complex<float>> x(SPEC_N);
    for (int i = 0; i < SPEC_N; i++) {
        float wv = 0.5f - 0.5f * cosf(2 * (float)M_PI * i / (SPEC_N - 1));
        x[i] = std::complex<float>(inr[i] * wv, ini[i] * wv);
    }
    fft(x.data(), SPEC_N);
    for (int i = 0; i < SPEC_N; i++) g_specAcc[i] += std::norm(x[(i + SPEC_N / 2) % SPEC_N]);
    g_specCount++;
}

// "SDRS", centre and span (downlink MHz, doubles), point count, 16-bit levels (as BATC's spectrum:
// noise near the bottom, +30 dB near the top). DATV-OT draws it for its SDR spectrum.
// Level of a full-scale input in dBm at 0 dB gain, roughly, per make (for the RF Power meter: an
// SDR has no calibrated level, so this gets the needle in the right part of the scale).
static double fullScaleDbm() {
    if (g_dev.board == "sdrplay") return -12;
    if (g_dev.board == "rtlsdr") return -25;
    if (g_dev.kind == DeviceInfo::HackRF) return -8;
    return -15;
}

// Each receiver's channel in the spectrum: power over its bandwidth (dBFS, then about dBm with the
// gain taken off) and its level over the capture's noise floor (C/N).
static void channelMeters(const std::vector<float>& db) {
    const int n = SPEC_N;
    std::vector<double> lin(n);
    for (int i = 0; i < n; i++) lin[i] = pow(10.0, db[i] / 10.0);
    std::vector<double> sorted(lin.begin() + n / 20, lin.end() - n / 20);
    std::nth_element(sorted.begin(), sorted.begin() + sorted.size() / 4, sorted.end());
    double noise = std::max(1e-15, sorted[sorted.size() / 4]);        // per bin
    double binHz = g_fs / n, norm = 0.375 * n * (double)n;            // Hann window, unnormalised FFT
    for (auto& rp : g_rx) {
        Receiver& r = *rp;
        std::lock_guard<std::mutex> l(r.m);
        if (!r.active || r.srKs <= 0) { r.rfDbm = r.cnDb = NAN; continue; }
        double c = n / 2.0 + r.offsetHz / binHz;
        double occupied = r.srKs * 1000.0 * 1.2;                      // 0.2 roll-off
        int a = (int)std::floor(c - occupied / 2 / binHz), b = (int)std::ceil(c + occupied / 2 / binHz);
        int ia = (int)std::floor(c - 0.4 * r.srKs * 1000.0 / binHz), ib = (int)std::ceil(c + 0.4 * r.srKs * 1000.0 / binHz);
        if (a < n / 20 || b >= n - n / 20) { r.rfDbm = r.cnDb = NAN; continue; }   // outside the capture
        if (ib <= ia) { ia = (int)c; ib = ia + 1; }
        double sum = 0, mid = 0;
        for (int i = a; i <= b; i++) sum += lin[i];
        for (int i = ia; i < ib; i++) mid += lin[i];
        mid /= (ib - ia);
        double dbfs = 10.0 * log10(std::max(1e-15, sum) / norm);
        r.rfDbm = dbfs - g_gainDb + fullScaleDbm();
        r.cnDb = 10.0 * log10(std::max(1e-3, (mid - noise) / noise));
    }
}

static void specSend(sock_t s) {
    if (!g_specCount) return;
    std::vector<float> db(SPEC_N);
    for (int i = 0; i < SPEC_N; i++) { db[i] = 10.0f * log10f(g_specAcc[i] / g_specCount + 1e-12f); g_specAcc[i] = 0; }
    g_specCount = 0;
    db[SPEC_N / 2] = db[SPEC_N / 2 - 1] = db[SPEC_N / 2 + 1] = 0.5f * (db[SPEC_N / 2 - 3] + db[SPEC_N / 2 + 3]);
    channelMeters(db);
    int cut = SPEC_N / 20;
    {
        long long lo0 = 9750000;
        for (auto& r : g_rx) { std::lock_guard<std::mutex> l(r->m); if (r->active) { lo0 = r->loKhz; break; } }
        double spanHz = g_fs * (SPEC_N - 2 * cut) / SPEC_N;
        beaconCheck(db.data() + cut, SPEC_N - 2 * cut, spanHz, (g_centreIf - g_lnbErrHz) / 1e6 + lo0 / 1000.0);
    }
    std::vector<float> pairs;
    for (int i = cut; i + 1 < SPEC_N - cut; i += 2) pairs.push_back(std::max(db[i], db[i + 1]));
    std::vector<float> sorted = pairs;
    std::nth_element(sorted.begin(), sorted.begin() + sorted.size() / 3, sorted.end());
    float floor = sorted[sorted.size() / 3];
    long long lo = 9750000;
    for (auto& r : g_rx) { std::lock_guard<std::mutex> l(r->m); if (r->active) { lo = r->loKhz; break; } }
    double span = g_fs * (SPEC_N - 2 * cut) / SPEC_N / 1e6;
    double centre = (g_centreIf - g_lnbErrHz) / 1e6 + lo / 1000.0;
    std::vector<uint8_t> pkt(22 + 2 * pairs.size());
    memcpy(pkt.data(), "SDRS", 4);
    memcpy(pkt.data() + 4, &centre, 8);
    memcpy(pkt.data() + 12, &span, 8);
    uint16_t np = (uint16_t)pairs.size();
    memcpy(pkt.data() + 20, &np, 2);
    for (size_t i = 0; i < pairs.size(); i++) {
        int v = (int)(4000 + (pairs[i] - floor) / 30.0f * 38000);
        uint16_t lv = (uint16_t)std::max(0, std::min(65535, v));
        memcpy(pkt.data() + 22 + 2 * i, &lv, 2);
    }
    udpSend(s, g_controller, g_args.base + 50, pkt.data(), pkt.size());
}

// ---------------------------------------------------------------- the radio

// Tests: play a recording in real time, looped, as if a radio delivered it.
static bool openFile(double) {
    FILE* f = fopen(g_args.file.c_str(), "rb");
    if (!f) { logf("cannot open %s", g_args.file.c_str()); return false; }
    g_fs = g_args.rate > 0 ? g_args.rate : 2.4e6;
    g_centreIf = g_args.fileCentreMhz * 1e6;
    g_ring = new IqRing(1u << 22);
    logf("SDR file %s: %.4f MHz, %.2f MS/s", g_args.file.c_str(), g_centreIf / 1e6, g_fs / 1e6);
    std::thread([f]() {
        const int C = 24000;
        std::vector<uint8_t> raw(2 * C);
        std::vector<cf32> x(C);
        double t0 = seconds(); long long sent = 0;
        while (!g_quit) {
            if (fread(raw.data(), 1, raw.size(), f) != raw.size()) { rewind(f); continue; }
            for (int i = 0; i < C; i++) x[i] = cf32((raw[2 * i] - 127.5f) / 128.0f, (raw[2 * i + 1] - 127.5f) / 128.0f);
            g_ring->write(x.data(), C);
            sent += C;
            double ahead = t0 + sent / g_fs - seconds();
            if (ahead > 0) std::this_thread::sleep_for(std::chrono::duration<double>(ahead));
        }
    }).detach();
    return true;
}

#ifdef SDRWH_HACKRF
// HackRF: SDR-Tiouner's own USB driver (hackrf_usb.cpp, libusb; on Windows the WinUSB driver, e.g. from Zadig).
namespace dect2 {
std::unique_ptr<IqSource> makeUsbHackrfSource(const std::string& serial);
std::vector<DeviceInfo> listUsbHackrfDevices(std::string& err);
}
#endif

static bool openRadio(double centreIf) {
    if (!g_args.file.empty()) return openFile(centreIf);
    std::string err;
    auto devs = listNativeDevices(err);
#ifdef SDRWH_HACKRF
    {
        std::string herr;
        auto hack = listUsbHackrfDevices(herr);
        devs.insert(devs.end(), hack.begin(), hack.end());
        if (hack.empty() && !herr.empty()) logf("HackRF: %s", herr.c_str());
    }
#endif
    if (devs.empty()) { logf("no SDR found%s%s", err.empty() ? "" : ": ", err.c_str()); return false; }
    // --radio: the first SDR whose make, name, serial or open string has this in it; --radio-index N:
    // the Nth of those (0 = the first), so two of the same make (two RTL-SDRs) can each have their own sdrwh.
    const DeviceInfo* pick = nullptr;
    int seen = 0;
    for (auto& d : devs) {
        std::string hay = d.board + " " + d.name + " " + d.serial + " " + d.nativeArgs;
        for (auto& c : hay) c = (char)tolower(c);
        std::string want = g_args.radio;
        for (auto& c : want) c = (char)tolower(c);
        if (want.empty() || hay.find(want) != std::string::npos) {
            if (seen++ < g_args.radioIndex) continue;
            pick = &d; break;
        }
    }
    if (!pick) { logf("no SDR matching \"%s\" number %d (found %d matching; first SDR: %s)", g_args.radio.c_str(), g_args.radioIndex + 1, seen, devs[0].name.c_str()); return false; }
    g_dev = *pick;
    double rate = g_args.rate;
    if (rate <= 0) rate = g_dev.board == "sdrplay" || g_dev.kind == DeviceInfo::HackRF ? 10e6 : g_dev.board == "rtlsdr" ? 2.4e6 : 6e6;
    if (g_dev.maxRateHz > 0) rate = std::min(rate, g_dev.maxRateHz);
    TuneSettings ts;
    ts.centerHz = centreIf;
    ts.sampleRate = rate;
    if (!std::isnan(g_args.gainDb)) g_gainDb = g_args.gainDb;
    else g_gainDb = g_dev.gainMaxDb > g_dev.gainMinDb ? g_dev.gainMinDb + 0.7 * (g_dev.gainMaxDb - g_dev.gainMinDb) : 40;
    ts.gainDb = g_gainDb;
    ts.bandwidthMhz = rate * 0.8 / 1e6;
#ifdef SDRWH_HACKRF
    if (g_dev.kind == DeviceInfo::HackRF) g_src = makeUsbHackrfSource(g_dev.serial); else
#endif
    g_src = makeNativeSource(g_dev);
    if (!g_src) { logf("%s: not supported", g_dev.name.c_str()); return false; }
    auto* ring = new IqRing(1u << 22);
    if (!g_src->start(ts, *ring, err)) { logf("%s: %s", g_dev.name.c_str(), err.c_str()); g_src.reset(); delete ring; return false; }
    g_fs = g_src->sampleRate() > 0 ? g_src->sampleRate() : rate;
    g_centreIf = centreIf;
    g_ring = ring;                      // the capture thread starts reading now
    logf("SDR %s: %.4f MHz, %.2f MS/s%s%s", g_dev.name.c_str(), centreIf / 1e6, g_fs / 1e6,
         g_src->gainDescription().empty() ? "" : ", ", g_src->gainDescription().c_str());
    return true;
}

// Automatic gain, once a second: the average input about -35 dBFS (well above the ADC's own noise), the peaks below -3 dBFS.
static void gainControl() {
    if (!g_src || !g_args.file.empty() || !std::isnan(g_args.gainDb)) return;
    double avg, peak;
    {
        std::lock_guard<std::mutex> l(g_levelLock);
        if (g_agcN < 1000) return;
        avg = 10 * std::log10(g_agcPow / g_agcN + 1e-20); peak = 10 * std::log10(g_agcPeak + 1e-20);
        g_agcPow = 0; g_agcN = 0; g_agcPeak = 0;
    }
    double lo = g_dev.gainMaxDb > g_dev.gainMinDb ? g_dev.gainMinDb : 0, hi = g_dev.gainMaxDb > g_dev.gainMinDb ? g_dev.gainMaxDb : 60;
    double step = 0;
    if (peak > -3 || avg > -25) step = -std::max(3.0, std::min(10.0, avg + 35));
    else if (avg < -42) step = std::min(10.0, -35 - avg);
    if (step == 0) return;
    double g = std::max(lo, std::min(hi, g_gainDb + step));
    if (std::fabs(g - g_gainDb) < 1) return;
    g_gainDb = g;
    TuneSettings ts;
    ts.centerHz = g_centreIf; ts.sampleRate = g_fs; ts.gainDb = g_gainDb; ts.bandwidthMhz = g_fs * 0.8 / 1e6;
    std::string err;
    if (!g_src->retune(ts, err)) { logf("gain: %s", err.c_str()); return; }
    logf("SDR gain %.0f dB (input was %.1f dBFS average, %.1f peak)%s%s", g_gainDb, avg, peak,
         g_src->gainDescription().empty() ? "" : ": ", g_src->gainDescription().c_str());
}

static bool retuneRadio(double centreIf) {
    TuneSettings ts;
    ts.centerHz = centreIf; ts.sampleRate = g_fs; ts.gainDb = g_gainDb; ts.bandwidthMhz = g_fs * 0.8 / 1e6;
    std::string err;
    if (!g_src->retune(ts, err)) { logf("retune: %s", err.c_str()); return false; }
    g_centreIf = centreIf;
    logf("SDR centre %.4f MHz (%.1f MHz wide)", centreIf / 1e6, g_fs / 1e6);
    return true;
}

// QO-100 home: the spectrum (the middle 90 % of the capture) starts at the beacon's left edge
// (10491.5 MHz, 1500 kS with roll-off: 10490.5 MHz), so the narrowband transponder runs from the
// beacon to the right. Used only for stations on QO-100 (10489.5-10500 MHz); others are centred.
static const double QO100_LEFT_KHZ = 10490500;
static bool isQo100(long long freqKhz) { return freqKhz >= 10489500 && freqKhz <= 10500000; }
static double homeIf(long long loKhz, double fs) {
    double centreKhz = fs > 0 ? QO100_LEFT_KHZ + fs * 0.45 / 1000.0 : 10495000;
    return (centreKhz - loKhz) * 1000.0 + g_lnbErrHz;
}

// Can the capture centred on centreIf decode this station? Anywhere it fits well; at the QO-100 home,
// any QO-100 station whose whole signal is on the spectrum shown (the beacon at its left edge too).
static bool fitsAt(double centreIf, long long freqKhz, long long loKhz, int srKs) {
    double off = (freqKhz - loKhz) * 1000.0 + g_lnbErrHz - centreIf;
    if (std::fabs(off) <= usableHz(srKs)) return true;
    if (!isQo100(freqKhz) || std::fabs(centreIf - homeIf(loKhz, g_fs)) > 1000) return false;
    double half = srKs * 1000.0 * 0.675;
    return off - half >= -0.45 * g_fs - 20e3 && off + half <= 0.45 * g_fs;
}

// A tune from the controller: place the channel; move the radio only when the station is outside it.
static void tune(int n, const std::string& from, long long freqKhz, long long loKhz, int srKs) {
    Receiver& r = *g_rx[n];
    double ifHz = (freqKhz - loKhz) * 1000.0;
    std::lock_guard<std::mutex> cl(g_capLock);
    {
        std::lock_guard<std::mutex> l(r.m);
        if (r.active && r.freqKhz == freqKhz && r.loKhz == loKhz && r.srKs == srKs) { r.controller = from; return; }
    }
    logf("%s: %.3f MHz, %d kS", r.name.c_str(), freqKhz / 1000.0, srKs);
    if (!g_ring) {
        // The first tune: on QO-100, the radio starts at the home position (the beacon at the left of
        // the spectrum, the transponder to its right); a station elsewhere, or that doesn't fit, centred.
        bool qo = isQo100(freqKhz);
        if (!openRadio(qo ? homeIf(loKhz, g_args.rate > 0 ? g_args.rate : 0) : ifHz + g_lnbErrHz)) return;
        if (!g_src) { /* a recording: it is where it is */ }
        else {
            if (qo) {
                double home = homeIf(loKhz, g_fs);
                if (std::fabs(home - g_centreIf) > 1000 && !retuneRadio(home)) return;   // the rate is known now
            }
            if (!fitsAt(g_centreIf, freqKhz, loKhz, srKs)) retuneRadio(ifHz + g_lnbErrHz);
        }
    } else if (g_src && !fitsAt(g_centreIf, freqKhz, loKhz, srKs)) {
        double band = homeIf(loKhz, g_fs);
        double c = isQo100(freqKhz) && fitsAt(band, freqKhz, loKhz, srKs) ? band : ifHz + g_lnbErrHz;
        if (!retuneRadio(c)) return;
        for (auto& o : g_rx) {
            if (o.get() == &r) continue;
            std::lock_guard<std::mutex> l(o->m);
            if (o->active && !fitsAt(g_centreIf, o->freqKhz, o->loKhz, o->srKs)) {
                o->active = false;
                logf("%s: its station is outside the SDR's range now that %s moved: tune it again", o->name.c_str(), r.name.c_str());
            }
        }
        for (auto& o : g_rx) {
            std::lock_guard<std::mutex> l(o->m);
            if (o->active) { o->offsetHz = (o->freqKhz - o->loKhz) * 1000.0 + g_lnbErrHz - g_centreIf; o->rebuild = true; }
        }
    }
    std::lock_guard<std::mutex> l(r.m);
    r.freqKhz = freqKhz; r.loKhz = loKhz; r.srKs = srKs; r.controller = from;
    r.offsetHz = ifHz + g_lnbErrHz - g_centreIf;
    r.active = true; r.rebuild = true; r.tunedAt = seconds();
    r.restUntil = 0; r.emptySearches = 0;
    r.picture = false; r.locked = false; r.service.clear(); r.provider.clear(); r.lastTs = 0;
    r.tel = DvbsTelemetry(); r.telSeq = 0;
}

// ---------------------------------------------------------------- threads

static double now0() { return seconds(); }

static void captureLoop() {
    const int BLOCK = 16384;
    std::vector<float> inr(SPEC_N), ini(SPEC_N);
    sock_t spec = udpSocket(0);
    double lastSpec = 0;
    long block = 0;
    while (!g_quit) {
        if (!g_ring) { std::this_thread::sleep_for(std::chrono::milliseconds(50)); continue; }
        if (g_ring->available() < (size_t)BLOCK) { std::this_thread::sleep_for(std::chrono::milliseconds(1)); continue; }
        auto blk = std::make_shared<std::vector<cf32>>(BLOCK);
        g_ring->read(blk->data(), BLOCK);
        std::shared_ptr<const std::vector<cf32>> shared = blk;
        for (auto& rp : g_rx) {
            Receiver& r = *rp;
            std::lock_guard<std::mutex> l(r.m);
            if (!r.active || (r.restUntil > 0 && seconds() < r.restUntil)) { r.queue.clear(); continue; }
            // ~2 s at 10 MS/s (the blocks are shared, so ~160 MB at most): OnAir works a frame at a time,
            // in bursts, so a short queue overflows even when the average keeps up
            if (r.queue.size() >= 1200) { r.queueDrops++; continue; }
            r.queue.push_back(shared);
            r.cv.notify_one();
        }
        {
            double pw = 0, pk = 0;
            for (int i = 0; i < BLOCK; i += 4) { double v = std::norm((*blk)[i]); pw += v; if (v > pk) pk = v; }
            std::lock_guard<std::mutex> l(g_levelLock);
            g_inPow += pw; g_inN += BLOCK / 4; if (pk > g_inPeak) g_inPeak = pk;
            g_agcPow += pw; g_agcN += BLOCK / 4; if (pk > g_agcPeak) g_agcPeak = pk;
            if (pk > g_ovPeak) g_ovPeak = pk;
        }
        static FILE* rec = nullptr; static long recLeft = -1; static double recScale = 0;
        if (!g_args.record.empty() && recLeft != 0) {
            if (!rec) {
                // wait 2 s after the radio starts, so its gain has settled
                static double firstBlock = 0;
                if (firstBlock == 0) firstBlock = now0();
                if (now0() - firstBlock >= 2.0) {
                    rec = fopen(g_args.record.c_str(), "wb");
                    if (!rec) { logf("cannot write %s", g_args.record.c_str()); recLeft = 0; }
                    else {
                        double pw = 0; for (auto& v : *blk) pw += std::norm(v);
                        double rms = std::sqrt(pw / BLOCK / 2) + 1e-12;
                        recScale = 24.0 / rms;            // noise about 24 counts: room for strong carriers
                        recLeft = (long)(g_args.recordSeconds * g_fs);
                        logf("recording %.1f s to %s: centre %.4f MHz, %.2f MS/s (play back with --file %s --file-centre-mhz %.4f --rate %.0f)",
                             g_args.recordSeconds, g_args.record.c_str(), g_centreIf / 1e6, g_fs / 1e6,
                             g_args.record.c_str(), g_centreIf / 1e6, g_fs);
                    }
                }
            }
            if (rec && recLeft > 0) {
                int n = (int)std::min<long>(recLeft, BLOCK);
                std::vector<uint8_t> b(2 * n);
                for (int i = 0; i < n; i++) {
                    double re = 127.5 + (*blk)[i].real() * recScale, im = 127.5 + (*blk)[i].imag() * recScale;
                    b[2 * i] = (uint8_t)std::max(0.0, std::min(255.0, re));
                    b[2 * i + 1] = (uint8_t)std::max(0.0, std::min(255.0, im));
                }
                fwrite(b.data(), 1, b.size(), rec);
                recLeft -= n;
                if (recLeft == 0) { fclose(rec); rec = nullptr; logf("recording finished: %s", g_args.record.c_str()); }
            }
        }
        if (block++ % 4 == 0) {
            for (int i = 0; i < SPEC_N; i++) { inr[i] = (*blk)[i].real(); ini[i] = (*blk)[i].imag(); }
            specAdd(inr.data(), ini.data());
        }
        double now = seconds();
        if (now - lastSpec > 0.25) { specSend(spec); lastSpec = now; }
    }
}

// Once a second: each receiver's state to the controller (Winter Hill status lines), lock and LNB
// error learning, and a restart when a picture has been gone a while.
static void statusLoop() {
    sock_t s = udpSocket(0);
    double lastDrop = seconds();
    while (!g_quit) {
        std::this_thread::sleep_for(std::chrono::seconds(1));
        {
            std::lock_guard<std::mutex> cl(g_capLock);
            gainControl();
        }
        double now = seconds();
        double beaconStep = g_beaconStepHz.exchange(0);
        bool reset = g_lnbReset.exchange(false);
        if (reset) beaconStep = -g_lnbErrHz;
        if (beaconStep != 0 || reset) {
            std::lock_guard<std::mutex> cl(g_capLock);
            g_lnbErrHz += beaconStep;
            saveLnbErrorKhz(g_lnbErrHz / 1000.0);
            if (reset) logf("LNB error now 0.0 kHz (reset from DATV-OT)");
            else logf("LNB error now %.1f kHz (from the QO-100 beacon, %+.0f kHz)", g_lnbErrHz / 1000.0, beaconStep / 1000.0);
            for (auto& o : g_rx) {
                std::lock_guard<std::mutex> l(o->m);
                o->learnHoldUntil = now + 3.0;
                if (!o->active) continue;
                o->offsetHz += beaconStep;
                o->wDirty = true;
            }
        }
        if (g_ring && now - lastDrop > 5) {
            uint64_t d = g_ring->dropped();
            if (d) logf("SDR: %llu samples dropped in 5 s (this PC is not keeping up)", (unsigned long long)d);
            // Overload: the input reaches full scale although the gain can go no lower (or is set by hand).
            // DATV-OT shows these two lines on its top bar.
            if (g_args.file.empty()) {
                double peakDb;
                { std::lock_guard<std::mutex> l(g_levelLock); peakDb = 10 * std::log10(g_ovPeak + 1e-20); g_ovPeak = 0; }
                double lo = g_dev.gainMaxDb > g_dev.gainMinDb ? g_dev.gainMinDb : 0;
                bool atLowest = !std::isnan(g_args.gainDb) || g_gainDb <= lo + 0.5;
                bool over = peakDb > -1.0 && atLowest;
                if (over && !g_overloaded)
                    logf("SDR overloaded: the input reaches full scale (%.1f dBFS) %s: add an attenuator (about 10 dB)",
                         peakDb, std::isnan(g_args.gainDb) ? "even at the lowest gain" : "at the gain set");
                else if (!over && g_overloaded && peakDb < -3.0)
                    logf("SDR input level OK again (peaks %.1f dBFS)", peakDb);
                if (over) g_overloaded = true;
                else if (peakDb < -3.0) g_overloaded = false;
            }
            if (g_debug) {
                std::lock_guard<std::mutex> l(g_levelLock);
                logf("SDR input: average %.1f dBFS, peak %.1f dBFS%s", g_inN ? 10 * std::log10(g_inPow / g_inN + 1e-20) : -200.0,
                     10 * std::log10(g_inPeak + 1e-20), g_inPeak > 0.8 ? " (near full scale: too much gain or signal)" : "");
                g_inPow = 0; g_inN = 0; g_inPeak = 0;
            }
            g_ring->resetDropped();
            for (auto& rp : g_rx) {
                std::lock_guard<std::mutex> l(rp->m);
                if (rp->queueDrops || g_debug)
                    logf("%s: %llu blocks dropped in 5 s; channel filter %.0f%%, decoder %.0f%% of a core (%.2f MS/s into the decoder)",
                         rp->name.c_str(), (unsigned long long)rp->queueDrops, rp->tChan * 20, rp->tDec * 20, rp->rxRate / 1e6);
                if (g_debug && rp->active) {
                    const DvbsTelemetry& t = rp->tel;
                    logf("%s: %s, channel level %.1f dB, carrier offset %.1f kHz, spectrum: carrier %.1f dB over noise, %.0f kS wide; MER %.1f",
                         rp->name.c_str(), t.state == 2 ? "locked" : t.state == 1 ? "partly locked" : "searching",
                         rp->chN ? 10 * std::log10(rp->chPow / rp->chN + 1e-20) : -200.0, t.cfoHz / 1000.0,
                         t.spectrumSnrDb, t.symbolRateSpectrum / 1000.0, t.snrDb);
                }
                rp->queueDrops = 0; rp->tChan = rp->tDec = 0; rp->chPow = 0; rp->chN = 0;
            }
            lastDrop = now;
        }
        for (auto& rp : g_rx) {
            Receiver& r = *rp;
            char line[160];
            std::string text;
            std::string dest;
            double learn = 0;
            {
                std::lock_guard<std::mutex> l(r.m);
                if (r.active && r.rx) {
                    DvbsTelemetry t;
                    if (r.rx->telemetry(t, r.telSeq)) { r.tel = t; r.telSeq = t.seq; }
                }
                const DvbsTelemetry& t = r.tel;
                bool tsFlow = r.lastTs > 0 && now - r.lastTs < 2.0;
                if (r.picture && !tsFlow) { r.picture = false; logf("%s: picture lost", r.name.c_str()); }
                if (r.active && t.state == 2 && !r.locked) {
                    r.locked = true;
                    logf("%s: found %s, %s frames, pilots %s (MER %.1f)", r.name.c_str(), modcodName(t.modcod),
                         t.frameSize == 2 ? "short" : "normal", t.pilots ? "on" : "off", t.merDb);
                    // A lock in noise (MER near 0), or a reading taken before another receiver just
                    // moved the LNB error, says nothing: two receivers locking together both added
                    // their offset (-239 to +766 kHz in 0.1 s).
                    if (std::fabs(t.cfoHz) > 20e3 && t.merDb >= 2.0 && now >= r.learnHoldUntil) {
                        if (std::fabs(g_lnbErrHz + t.cfoHz) <= MAX_LNB_ERROR_HZ) learn = t.cfoHz;
                        else logf("%s: carrier %+.0f kHz off would make the LNB error %.0f kHz: not believed, not learned",
                                  r.name.c_str(), t.cfoHz / 1000.0, (g_lnbErrHz + t.cfoHz) / 1000.0);
                    }
                }
                if (t.state < 1) r.locked = false;
                // Gone for 6 s (12 s before the first picture): start the receiver again.
                if (r.active && r.rx && now >= r.restUntil && now - std::max(r.lastTs, r.tunedAt) > (r.lastTs > 0 ? 6 : 12)) {
                    if (r.lastTs > 0) logf("%s: no picture for 6 s: starting again", r.name.c_str());
                    // 12 s without a picture (OnAir reports "partly locked" even on noise, so the lock
                    // state cannot tell an empty channel from a weak station).
                    bool nothing = r.lastTs == 0;
                    r.rebuild = true; r.lastTs = 0;
                    if (nothing) {
                        // Rest, then search again: 5 s after the first empty search, then 10 s, then 20 s.
                        double rest = std::min(20.0, 5.0 * (1 << std::min(r.emptySearches, 2)));
                        if (r.emptySearches == 0)
                            logf("%s: no signal found: searching again every %.0f-20 s to save CPU", r.name.c_str(), rest);
                        r.emptySearches++;
                        r.restUntil = now + rest;
                        r.tunedAt = r.restUntil;
                    } else {
                        r.tunedAt = now;
                    }
                }
                if (r.locked) r.emptySearches = 0;
                const char* state = r.active && tsFlow && t.state == 2 ? "DVB-S2" : r.active && t.state >= 1 ? "Header" : "Search";
                snprintf(line, sizeof line, "$0,%d\n$1,%s\n", g_args.base % 100 + 1 + r.n, state); text += line;
                if (r.freqKhz) { snprintf(line, sizeof line, "$6,%.3f\n", r.freqKhz / 1000.0); text += line; }
                if (r.srKs) { snprintf(line, sizeof line, "$9,%d\n", r.srKs); text += line; }
                if (strcmp(state, "Search") != 0) {
                    snprintf(line, sizeof line, "$12,%.1f\n", t.merDb); text += line;
                    if (t.modcod >= 1 && t.modcod <= 28) {
                        snprintf(line, sizeof line, "$18,%s\n$19,%s\n$20,%s\n$30,%.1f\n", modcodName(t.modcod),
                                 t.frameSize == 2 ? "Short" : "Long", t.pilots ? "On" : "Off", t.merDb - IDEAL[t.modcod] - DECODER_LOSS);
                        text += line;
                    }
                }
                // Signal tab: RF power ($46, about dBm), SR lock ($47, %, from the decoder's state and
                // margin: an SDR decoder has no timing-lock level), C/N from the spectrum ($48, dB).
                if (r.active && !std::isnan(r.rfDbm)) {
                    int srLock = 0;
                    if (strcmp(state, "Header") == 0) srLock = 50;
                    else if (strcmp(state, "DVB-S2") == 0) {
                        double margin = t.modcod >= 1 && t.modcod <= 28 ? t.merDb - IDEAL[t.modcod] - DECODER_LOSS : 0;
                        srLock = 75 + (int)std::lround(25.0 * std::max(0.0, std::min(1.0, margin / 5.0)));
                    }
                    snprintf(line, sizeof line, "$46,%.0f\n$47,%d\n$48,%.1f\n", r.rfDbm, srLock, r.cnDb); text += line;
                }
                if (strcmp(state, "DVB-S2") == 0) {
                    if (!r.service.empty()) text += "$13," + r.service + "\n";
                    if (!r.provider.empty()) text += "$14," + r.provider + "\n";
                    if (r.tsPackets) { snprintf(line, sizeof line, "$15,%ld\n", (long)std::lround(100.0 * r.nulls / r.tsPackets)); text += line; r.tsPackets = r.nulls = 0; }
                }
                snprintf(line, sizeof line, "$33,TOP\n$45,%.1f\n", t.cfoHz / 1000.0); text += line;
                dest = r.controller.empty() ? g_controller : r.controller;
                snprintf(line, sizeof line, "$92,%s:%d\n", dest.c_str(), g_args.base + 41 + r.n); text += line;
            }
            udpSend(s, dest, g_args.base + 1, text.data(), text.size());
            if (learn != 0) {
                // The carrier was this far off: the LNB's error. Every channel moves with it.
                std::lock_guard<std::mutex> cl(g_capLock);
                g_lnbErrHz += learn;
                saveLnbErrorKhz(g_lnbErrHz / 1000.0);
                logf("LNB error now %.1f kHz (from %s)", g_lnbErrHz / 1000.0, r.name.c_str());
                for (auto& o : g_rx) {
                    std::lock_guard<std::mutex> l(o->m);
                    o->learnHoldUntil = now + 3.0;           // their readings are from before this move
                    if (!o->active) continue;
                    o->offsetHz += learn;
                    o->wDirty = true;                        // the oscillator only: the receiver keeps its lock
                }
            }
        }
    }
}

static void listenLoop(int n, sock_t s) {
    char buf[2048];
    while (!g_quit) {
        sockaddr_in from{}; socklen_t fl = sizeof from;
        int got = recvfrom(s, buf, sizeof buf - 1, 0, (sockaddr*)&from, &fl);
        if (got <= 0) { if (g_quit) return; std::this_thread::sleep_for(std::chrono::milliseconds(50)); continue; }
        buf[got] = 0;
        char ip[64]; inet_ntop(AF_INET, &from.sin_addr, ip, sizeof ip);
        g_controller = ip;
        if (strstr(buf, "quit")) { logf("quit from %s", ip); g_quit = true; return; }
        if (strstr(buf, "lnbreset")) { g_lnbReset = true; continue; }
        const char* pr = strstr(buf, "rcv="), *pf = strstr(buf, "freq="), *po = strstr(buf, "offset="), *ps = strstr(buf, "srate=");
        if (!pr || !pf || !po || !ps) continue;            // LNB supply etc.: nothing to do
        int rcv = atoi(pr + 4);
        long long freq = atoll(pf + 5), off = atoll(po + 7);
        int sr = atoi(ps + 6);
        int idx = rcv - (g_args.base % 100) - 1;
        if (idx != n || sr <= 0 || freq <= 0) continue;
        std::string line(buf);
        while (!line.empty() && (line.back() == '\n' || line.back() == '\r')) line.pop_back();
        logf("tune from %s: %s", ip, line.c_str());
        tune(n, ip, freq, off, sr);
    }
}

#ifdef _WIN32
static BOOL WINAPI onConsole(DWORD) { g_quit = true; Sleep(4000); return TRUE; }
#else
static void onSignal(int) { g_quit = true; }
#endif

int main(int argc, char** argv) {
#ifdef _WIN32
    // A radio library that won't load (a missing or old DLL it needs) is logged and skipped, not a
    // Windows error box that stops the receiver until someone clicks OK.
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX);
#endif
    for (int i = 1; i < argc; i++) {
        std::string a = argv[i];
        auto next = [&](const char* what) -> const char* { if (i + 1 >= argc) { fprintf(stderr, "%s needs a value\n", what); exit(1); } return argv[++i]; };
        if (a == "--version" || a == "--help") {
            printf("%s\n  sdrwh [--radio sdrplay|rtl|airspy|pluto|lime|hackrf|<name or serial>] [--radio-index N] [--rate Hz] [--gain dB (default: automatic)] [--receivers 1-4]\n"
                   "        [--base 9900] [--lnb-error-khz k] [--list]\n", VERSION_TEXT);
            return 0;
        }
        else if (a == "--radio") g_args.radio = next("--radio");
        else if (a == "--radio-index") g_args.radioIndex = std::max(0, atoi(next("--radio-index")));
        else if (a == "--rate") g_args.rate = atof(next("--rate"));
        else if (a == "--gain") g_args.gainDb = atof(next("--gain"));
        else if (a == "--receivers") g_args.receivers = std::max(1, std::min(4, atoi(next("--receivers"))));
        else if (a == "--base") g_args.base = atoi(next("--base"));
        else if (a == "--lnb-error-khz") g_args.lnbErrorKhz = atof(next("--lnb-error-khz"));
        else if (a == "--list") g_args.list = true;
        else if (a == "--debug") g_debug = true;
        else if (a == "--record") g_args.record = next("--record");
        else if (a == "--record-seconds") g_args.recordSeconds = std::max(0.5, std::min(30.0, atof(next("--record-seconds"))));
        else if (a == "--file") g_args.file = next("--file");
        else if (a == "--file-centre-mhz") g_args.fileCentreMhz = atof(next("--file-centre-mhz"));
        else { fprintf(stderr, "unknown option %s (--help)\n", a.c_str()); return 1; }
    }
#ifdef _WIN32
    WSADATA wsa; WSAStartup(MAKEWORD(2, 2), &wsa);
    SetConsoleCtrlHandler(onConsole, TRUE);
#else
    signal(SIGINT, onSignal); signal(SIGTERM, onSignal); signal(SIGPIPE, SIG_IGN);
#endif
    if (g_args.list) {
        std::string err;
        auto devs = listNativeDevices(err);
        printf("%zu SDR(s)%s%s\n", devs.size(), err.empty() ? "" : ": ", err.c_str());
        for (auto& d : devs) printf("  %s  [%s]%s%s  up to %.2f MS/s\n", d.name.c_str(), d.board.c_str(),
                                    d.serial.empty() ? "" : "  serial ", d.serial.c_str(), d.maxRateHz / 1e6);
        return 0;
    }
    logf("Decoder: OnAir. Based on OnAir by Kristijonas Adomaitis - https://on-air.dev");
    if (!std::isnan(g_args.lnbErrorKhz)) saveLnbErrorKhz(g_args.lnbErrorKhz);
    g_lnbErrHz = loadLnbErrorKhz() * 1000.0;
    if (std::fabs(g_lnbErrHz) > MAX_LNB_ERROR_HZ) {
        logf("LNB error %.1f kHz saved: too large to be real (a false lock), starting again from 0", g_lnbErrHz / 1000.0);
        g_lnbErrHz = 0;
        saveLnbErrorKhz(0);
    }
    logf("LNB error: %.1f kHz (learned; change with --lnb-error-khz)", g_lnbErrHz / 1000.0);

    std::vector<sock_t> socks;
    for (int n = 0; n < g_args.receivers; n++) {
        sock_t s = udpSocket(g_args.base + 21 + n);
        if (s == INVALID_SOCKET) {
            logf("UDP port %d is in use: another sdrwh, or a Winter Hill program, is already running on this PC", g_args.base + 21 + n);
            return 2;
        }
        socks.push_back(s);
        auto r = std::make_unique<Receiver>();
        r->n = n;
        r->name = std::string("RX") + (char)('A' + n);
        r->ts = udpSocket(0);
        g_rx.push_back(std::move(r));
    }
    logf("Winter Hill with %d receiver%s, listening on UDP %d-%d", g_args.receivers, g_args.receivers == 1 ? "" : "s",
         g_args.base + 21, g_args.base + 20 + g_args.receivers);

    std::vector<std::thread> workers;
    for (auto& r : g_rx) { Receiver* rp = r.get(); workers.emplace_back([rp] { receiverLoop(*rp); }); }
    std::thread cap(captureLoop), st(statusLoop);
    std::vector<std::thread> listeners;
    for (int n = 0; n < g_args.receivers; n++) listeners.emplace_back(listenLoop, n, socks[n]);
    while (!g_quit) std::this_thread::sleep_for(std::chrono::milliseconds(200));

    // Close the radio properly (the SDRplay service otherwise keeps it "in use").
    for (auto s : socks) CLOSESOCK(s);
    cap.join(); st.join();
    for (auto& r : g_rx) r->cv.notify_all();
    for (auto& t : workers) t.join();
    if (g_src) { g_src->stop(); logf("SDR released"); }
    for (auto& t : listeners) t.detach();
    fflush(stdout);
    std::_Exit(0);
}
