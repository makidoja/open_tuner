// s2rx: OnAir's DVB-S/S2 receiver (dect2::DvbsReceiver) as a filter for DATV-OT: cf32 IQ on stdin -> TS on stdout,
// STATUS lines (lock, MER, MODCOD, frame, pilots, carrier offset) on stderr. GPL-3.0-or-later.
// Based on OnAir by Kristijonas Adomaitis - https://on-air.dev
// OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
// (the decoder sources are taken from HB9IIU's SDR-Tiouner, which carries OnAir's core).
#include "dect2/dvbs_rx.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>
#include <unistd.h>
using namespace dect2;
int main(int argc, char** argv) {
    double fs = 0, sr = 0; int std_ = 0; bool blocking = false;
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "--version") || !strcmp(argv[i], "--help")) {
            printf("s2rx (DATV-OT): DVB-S/S2 receiver, cf32 IQ on stdin -> transport stream on stdout\n"
                   "  s2rx -f input_rate_hz [--sr symbol_rate_hz] [--standard 0|1|2] [--blocking]\n"
                   "Based on OnAir by Kristijonas Adomaitis - https://on-air.dev\n"
                   "OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md\n"
                   "GPL-3.0-or-later, with the attribution terms in OnAir's ADDITIONAL-TERMS.md.\n");
            return 0;
        }
        if (!strcmp(argv[i], "-f") && i + 1 < argc) fs = atof(argv[++i]);
        else if (!strcmp(argv[i], "--sr") && i + 1 < argc) sr = atof(argv[++i]);
        else if (!strcmp(argv[i], "--standard") && i + 1 < argc) std_ = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--blocking")) blocking = true;
    }
    if (fs <= 0) { fprintf(stderr, "usage: datvot-s2rx -f input_rate_hz [--sr symbol_rate_hz] < cf32 > ts\n"); return 1; }
    DvbsReceiver rx;
    rx.configure(fs);
    if (!rx.ready()) { fprintf(stderr, "input rate too low\n"); return 1; }
    if (sr > 0) rx.setSymbolRate(sr);
    rx.setStandardHint(std_);
    rx.setBlocking(blocking);   // files: decode every frame instead of keeping up with real time
    rx.setLogCallback([](const std::string& s) { fprintf(stderr, "LOG %s\n", s.c_str()); });
    rx.setPacketCallback([](const uint8_t* p, size_t n, double) { fwrite(p, 188, n, stdout); fflush(stdout); });
    std::vector<cf32> buf(16384);
    DvbsTelemetry tel; uint64_t seq = 0; size_t total = 0;
    for (;;) {
        size_t got = fread(buf.data(), sizeof(cf32), buf.size(), stdin);
        if (got == 0) break;
        rx.feed(buf.data(), got);
        total += got;
        if (total >= (size_t)(fs / 2)) {
            total = 0;
            if (rx.telemetry(tel, seq)) {
                seq = tel.seq;
                fprintf(stderr, "STATUS state=%d mer=%.1f snr=%.1f std=%d modcod=%d mod=%s cr=%s frame=%d pilots=%d sr=%.0f cfo=%.0f ok=%llu bad=%llu ldpc_iter=%.1f\n",
                    tel.state, tel.merDb, tel.snrDb, tel.standard, tel.modcod, tel.modulationName.c_str(), tel.codeRate.c_str(), tel.frameSize,
                    tel.pilots ? 1 : 0, tel.symbolRate, tel.cfoHz, (unsigned long long)tel.blocksOk, (unsigned long long)tel.blocksBad, tel.ldpcIterAvg);
            }
        }
    }
    rx.flush();
    return 0;
}
