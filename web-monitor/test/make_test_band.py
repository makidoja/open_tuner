#!/usr/bin/env python3
"""Make a test QO-100 wideband capture: real DVB-S2 stations with video, the beacon, noise and an
LNB error, as signed 16-bit I/Q at 10 MS/s (what soapy_rx.py gives). Play it with monitor.py --file.

Needs GNU Radio (sudo apt install gnuradio) and ffmpeg.  40 MB per second of recording.
  python3 make_test_band.py band.s16 [seconds] [lnb_error_khz] [full]
"full": nine small stations, one more than there are receivers; the first goes off half way.
GPL v3, M0CKE (DATV-OT).
"""
import subprocess
import sys

from gnuradio import analog, blocks, dtv, filter as grf, gr
from gnuradio.filter import firdes

FS = 10e6
CENTRE = 10495.0
# downlink MHz, interpolation (num, den) from two samples a symbol (as GNU Radio gives them), code, level dB over the noise, name, test picture
STATIONS = [
    (10491.50, (10, 3), "4/5", 13, "A71A", "testsrc2=s=320x180:r=10"),
    (10493.25, (5, 1), "2/3", 11, "M0TST", "testsrc2=s=640x360:r=25"),
    (10497.75, (15, 1), "2/3", 11, "G1TEST", "testsrc=s=480x270:r=25"),
    (10499.25, (20, 1), "3/4", 12, "F9TEST", "smptehdbars=s=320x180:r=25"),
]
FULL = STATIONS[:1] + [(10495.5 + 0.5 * i, (40, 1), "2/3", 11, "TEST%d" % (i + 1), "testsrc=s=160x90:r=10")
                       for i in range(8)] + [(10493.25, (20, 1), "2/3", 11, "TEST9", "testsrc=s=160x90:r=10")]
CODES = {"2/3": (dtv.C2_3, 43040), "3/4": (dtv.C3_4, 48408), "4/5": (dtv.C4_5, 51648)}


class Band(gr.top_block):
    def __init__(self, out, seconds, lnb_khz):
        gr.top_block.__init__(self)
        add = blocks.add_vcc(1)
        N, QPSK, RO, P = dtv.FECFRAME_NORMAL, dtv.MOD_QPSK, dtv.RO_0_20, dtv.PILOTS_OFF
        for i, (mhz, (up, down), code, level, name, pic) in enumerate(STATIONS):
            sr = FS * down / up / 2
            rate, kbch = CODES[code]
            tsrate = sr * (kbch - 80) / 32490.0
            ts = "%s.%d.ts" % (out, i)
            video = int(tsrate * 0.72 - 32000)
            subprocess.check_call(
                ["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", pic, "-f", "lavfi", "-i",
                 "sine=f=%d:r=48000" % (400 + 150 * i), "-t", str(seconds + 5),
                 "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-g", "25", "-b:v", str(video),
                 "-maxrate", str(video), "-bufsize", str(video // 2), "-c:a", "aac", "-b:a", "24k", "-ac", "1",
                 "-metadata", "service_name=" + name, "-metadata", "service_provider=TEST",
                 "-f", "mpegts", "-muxrate", str(int(tsrate)), ts])
            chain = [
                blocks.file_source(gr.sizeof_char, ts, True),
                dtv.dvb_bbheader_bb(dtv.STANDARD_DVBS2, N, rate, RO, dtv.INPUTMODE_NORMAL, dtv.INBAND_OFF, 168, 4000000),
                dtv.dvb_bbscrambler_bb(dtv.STANDARD_DVBS2, N, rate),
                dtv.dvb_bch_bb(dtv.STANDARD_DVBS2, N, rate),
                dtv.dvb_ldpc_bb(dtv.STANDARD_DVBS2, N, rate, QPSK),
                dtv.dvbs2_interleaver_bb(N, rate, QPSK),
                dtv.dvbs2_modulator_bc(N, rate, QPSK, dtv.INTERPOLATION_OFF),
                dtv.dvbs2_physical_cc(N, rate, QPSK, P, 0),
            ]
            taps = firdes.root_raised_cosine(2 * up, 2 * up, 1.0, 0.2, up * 48 + 1)
            chain.append(grf.rational_resampler_ccc(up, down, taps) if down > 1 else grf.interp_fir_filter_ccf(up, taps))
            # The noise below has power 1 over FS: this sets power per Hz = level dB over it.
            chain.append(blocks.multiply_const_cc((10 ** (level / 10.0) * sr / FS) ** 0.5))
            chain.append(blocks.rotator_cc(2 * 3.141592653589793 * ((mhz - CENTRE) * 1e6 + lnb_khz * 1e3) / FS))
            if name == "TEST1":
                gate = blocks.multiply_cc()
                self.connect(*chain, (gate, 0))
                self.connect(blocks.vector_source_c([1, 0], True), blocks.repeat(gr.sizeof_gr_complex, int(FS * seconds / 2)), (gate, 1))
                chain = [gate]
            self.connect(*chain, (add, i))
        self.connect(analog.fastnoise_source_c(analog.GR_GAUSSIAN, 0.70710678, 1), (add, len(STATIONS)))
        self.connect(add, blocks.head(gr.sizeof_gr_complex, int(FS * seconds)),
                     blocks.complex_to_interleaved_short(False, 1500.0), blocks.file_sink(gr.sizeof_short, out))


if __name__ == "__main__":
    if "full" in sys.argv:
        STATIONS[:] = FULL
    Band(sys.argv[1], int(sys.argv[2]) if len(sys.argv) > 2 else 20,
         float(sys.argv[3]) if len(sys.argv) > 3 else 0.0).run()
