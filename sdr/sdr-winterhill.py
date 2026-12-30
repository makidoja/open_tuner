#!/usr/bin/env python3
"""DATV-OT SDR receiver: one SDR that looks like a BATC Winter Hill with up to 4 receivers.

DATV-OT (or DH1RK's OpenTuner) is set to "Winter Hill" with this PC's address. One capture
(RTL-SDR, 2.4 MHz wide) is split by `ddc` into a narrow channel per receiver; each channel has
its own leandvb. When DATV-OT tunes a receiver, this program:
  1. places the capture so every tuned station fits (and none sits on the RTL's centre spike),
  2. reads the DVB-S2 frame headers to find the MODCOD, frame size and pilots,
  3. decodes that MODCOD (leandvb + ldpc_tool) and forwards the TS to that receiver's port,
  4. sends Winter Hill status once a second (state, MER, MODCOD, margin, service name, ...).
If a receiver's picture stops for 6 s (fade, MODCOD change, off air) it starts that receiver
again. The LNB's frequency error is found the first time (search up to +-320 kHz) and saved.

Winter Hill UDP ports (base 9900), receiver n = 0..3 (A..D):
  base+21+n  tune commands "[to@wh] rcv=1,freq=10491500,offset=9750000,srate=1500,..."
  base+1     status to DATV-OT
  base+41+n  transport stream to DATV-OT

Needs rtl_sdr (sudo apt install rtl-sdr) and python3; leandvb, ldpc_tool and ddc come with it.

Usage:  ./sdr-winterhill.py [--receivers 4] [--gain 40] [--ppm 0] [--lnb-error-khz -250]
"""
import argparse
import collections
import math
import json
import os
import re
import signal
import socket
import subprocess
import sys
import tempfile
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
LAST_CONTROLLER = ["127.0.0.1"]          # the PC that last sent us anything (this PC until one does)
SOAPY_DRIVERS = {"sdrplay": "sdrplay", "hackrf": "hackrf", "pluto": "plutosdr", "lime": "lime"}
STATE_FILE = os.path.expanduser("~/.config/opentuner-sdr/state.json")
# More than this is not an LNB error but a false lock (noise, or samples lost on an overloaded PC).
MAX_LNB_ERROR_KHZ = 600.0
# Decoders just below the SDR reading and ddc (0), so those never wait for them, but nearly level
# with DATV-OT's video players (nice 0): at nice 8 they got about a sixth of the CPU the videos did,
# so on a busy PC the SDR lost samples while the pictures played on. (A user cannot raise priority
# above 0, so this is as far as it goes.)
DECODER_NICE = 1

MODCODS = {1: "QPSK 1/4", 2: "QPSK 1/3", 3: "QPSK 2/5", 4: "QPSK 1/2", 5: "QPSK 3/5", 6: "QPSK 2/3",
           7: "QPSK 3/4", 8: "QPSK 4/5", 9: "QPSK 5/6", 10: "QPSK 8/9", 11: "QPSK 9/10",
           12: "8PSK 3/5", 13: "8PSK 2/3", 14: "8PSK 3/4", 15: "8PSK 5/6", 16: "8PSK 8/9", 17: "8PSK 9/10"}
# Ideal Es/N0 (dB) for quasi-error-free DVB-S2 (EN 302 307 table 13). This decoder needs about
# DECODER_LOSS dB more (measured), so the margin shown is against ideal + loss.
IDEAL = {1: -2.35, 2: -1.24, 3: -0.30, 4: 1.00, 5: 2.23, 6: 3.10, 7: 4.03, 8: 4.68, 9: 5.18,
         10: 6.20, 11: 6.42, 12: 5.50, 13: 6.62, 14: 7.91, 15: 9.35, 16: 10.69, 17: 10.98}
DECODER_LOSS = 2.0
SEARCH_STEPS = [0, -80, 80, -160, 160, -240, 240, -320, 320]   # kHz, LNB error search


def log(msg):
    print(time.strftime("%H:%M:%S ") + msg, flush=True)


def load_state():
    try:
        with open(STATE_FILE) as f:
            return json.load(f)
    except Exception:
        return {}


def save_state(st):
    try:
        os.makedirs(os.path.dirname(STATE_FILE), exist_ok=True)
        with open(STATE_FILE, "w") as f:
            json.dump(st, f)
    except Exception as e:
        log("could not save %s: %s" % (STATE_FILE, e))


class Capture:
    """The SDR (rtl_sdr) feeding ddc, and ddc's channel table."""

    def __init__(self, args, state):
        self.args = args
        self.st = state
        self.fs = args.sample_rate
        self.dir = tempfile.mkdtemp(prefix="datv-ot-sdr-")
        self.cfg = os.path.join(self.dir, "channels.txt")
        self.fifo = os.path.join(self.dir, "rx%d.iq")
        for n in range(4):
            os.mkfifo(self.fifo % n)
        open(self.cfg, "w").close()
        self.lock = threading.RLock()
        self.centre_hz = None
        self.procs = []
        self.channels = {}                  # n -> (if_hz, sr_ks, scan_khz)
        self.placed = {}                    # n -> (LNB error kHz, scan kHz) the channel was last written with
        self.specfile = os.path.join(self.dir, "spectrum.bin")   # ddc writes the capture's spectrum here
        threading.Thread(target=self._keepalive, daemon=True).start()

    def _keepalive(self):
        """If the SDR program stops by itself (unplugged, the SDRplay service refused), start
        the capture again where it was."""
        while True:
            time.sleep(3)
            with self.lock:
                if len(self.procs) == 2 and self.procs[1].poll() is not None and self.centre_hz is not None:
                    log("SDR stopped (exit %s): starting it again" % self.procs[1].returncode)
                    self._restart(self.centre_hz)

    def lnb_error_hz(self):
        return float(self.st.get("lnb_error_khz", 0.0)) * 1000.0

    def learn_lnb_error(self, n, carrier_khz, who):
        """A station was found carrier_khz from the middle of channel n: the LNB error is the one
        that channel was placed with, plus its search step, plus that. Worked out from the
        channel's own placement (not added to the current value), so two receivers finding their
        stations at the same moment agree instead of both adding their offset (that took the
        error from -239 to +766 kHz in 0.1 s)."""
        with self.lock:
            if n not in self.placed:
                return
            placed_err, scan = self.placed[n]
            err = placed_err + scan + carrier_khz
            now = float(self.st.get("lnb_error_khz", 0.0))
            if abs(err - now) <= 20:
                return
            if abs(err) > MAX_LNB_ERROR_KHZ:
                log("%s: carrier %+.0f kHz off would make the LNB error %.0f kHz: not believed, not learned"
                    % (who, scan + carrier_khz, err))
                return
            self.st["lnb_error_khz"] = round(err, 1)
            save_state(self.st)
            log("LNB error now %.1f kHz (from %s)" % (err, who))

    def usable_hz(self, sr_ks):
        """Largest |offset| from the capture centre a station of this SR may have."""
        # A wide station (the 1500 kS beacon) nearly fills the capture: it still gets a little room.
        return max(self.fs * 0.42 - sr_ks * 1000.0 * 0.7, self.fs * 0.05)

    def _place(self, wanted):
        """Capture centre for these stations {n: (if_hz, sr_ks)}, or None if they cannot all fit."""
        if not wanted:
            return None
        err = self.lnb_error_hz()
        if len(wanted) == 1:
            # One station always fits, however wide (the beacon is 1500 kS in a 2.4 MHz capture).
            (f, sr), = wanted.values()
            if sr * 1400.0 > self.fs * 0.84:
                return f + err
        lo = min(f + err - sr * 700.0 for f, sr in wanted.values())
        hi = max(f + err + sr * 700.0 for f, sr in wanted.values())
        if hi - lo > self.fs * 0.84:
            return None
        centre = (lo + hi) / 2.0

        # Keep every station off the centre (the RTL-SDR's DC spike): move the centre into a gap.
        def clash(c):
            return any(abs(f + err - c) < sr * 600.0 + 15e3 for f, sr in wanted.values())

        # QO-100 home (see _home): when every station is on it (and none sits on the centre).
        home = self._home()
        if not clash(home) and all(self._on_home(f, sr) for f, sr in wanted.values()):
            return home

        if clash(centre):
            for shift in sorted(range(-int(self.fs * 0.42), int(self.fs * 0.42), 10000), key=abs):
                c = centre + shift
                if not clash(c) and all(abs(f + err - c) <= self.usable_hz(sr) for f, sr in wanted.values()):
                    centre = c
                    break
        return centre

    def _home(self):
        """QO-100 home: the spectrum (the middle 90 %) starts at the beacon's left edge (10491.5 MHz,
        1500 kS with roll-off: 10490.5 MHz), so the transponder runs to its right. IF Hz."""
        lo_khz = next((rx.offset_khz for rx in RECEIVERS if rx.offset_khz), 9750000)
        return (10490.5e6 + 0.45 * self.fs) - lo_khz * 1000.0 + self.lnb_error_hz()

    def _on_home(self, if_hz, sr_ks):
        """A QO-100 station wholly on the home spectrum (stations elsewhere are centred instead)."""
        lo_khz = next((rx.offset_khz for rx in RECEIVERS if rx.offset_khz), 9750000)
        down_khz = if_hz / 1000.0 + lo_khz
        off = if_hz + self.lnb_error_hz() - self._home()
        return (10489500 <= down_khz <= 10500000 and off - sr_ks * 675.0 >= -0.45 * self.fs - 20e3
                and off + sr_ks * 675.0 <= 0.45 * self.fs)

    def _fits(self, if_hz, sr_ks):
        if self.centre_hz is None:
            return False
        if abs(if_hz + self.lnb_error_hz() - self.centre_hz) <= self.usable_hz(sr_ks):
            return True
        return abs(self.centre_hz - self._home()) < 1000 and self._on_home(if_hz, sr_ks)

    def set_channel(self, n, if_hz, sr_ks, scan_khz=0.0):
        """Tune channel n; re-place (restart) the capture if the station is outside it.
        Returns the channels that no longer fit (they are switched off)."""
        with self.lock:
            self.channels[n] = (if_hz, sr_ks, scan_khz)
            if self.procs and self._fits(if_hz + scan_khz * 1000.0, sr_ks):
                self._write()
                return []
            wanted = {k: (f + s * 1000.0, sr) for k, (f, sr, s) in self.channels.items()}
            centre = self._place(wanted)
            dropped = []
            if centre is None:
                # Not everything fits: this station wins, the others wait until retuned.
                dropped = [k for k in self.channels if k != n]
                for k in dropped:
                    del self.channels[k]
                centre = self._place({n: (if_hz + scan_khz * 1000.0, sr_ks)})
            self._restart(centre)
            return dropped

    def clear_channel(self, n):
        with self.lock:
            self.channels.pop(n, None)
            self._write()

    def decimation(self, sr_ks):
        if self.args.decoder == "onair":
            # OnAir's receiver needs 2 MS/s or more at its input, and about 1.3 samples per symbol
            # times (1 + roll-off): 2 MS/s for narrow stations, more for the 1500 kS beacon (as sdrwh).
            need = max(2.0e6, 1.35 * 1.35 * sr_ks * 1000.0)
            return max(1, int(self.fs // need))
        # About 2.5 samples per symbol or more for leandvb: enough for its timing recovery, and
        # less work than more (several receivers on a laptop).
        return max(1, int(self.fs / (2.5 * sr_ks * 1000.0)))

    def _write(self):
        lines = []
        for n, (f, sr, s) in sorted(self.channels.items()):
            d = self.decimation(sr)
            # Passband edge for ddc: the signal's half-width with this roll-off, plus a little for
            # a station slightly off frequency (the LNB search steps are 80 kHz).
            cutoff = min(0.5 * (1 + self.args.roll_off) * sr * 1000.0 * 1.06 + 20e3, 0.4 * self.fs / d)
            if self.args.decoder == "onair":
                # OnAir finds the carrier itself: leave it room for an LNB that is off frequency.
                cutoff = min(0.5 * 1.35 * sr * 1000.0 + 300e3, 0.4 * self.fs / d)
            offset = f + self.lnb_error_hz() + s * 1000.0 - self.centre_hz
            self.placed[n] = (self.lnb_error_hz() / 1000.0, s)
            lines.append("%d %.0f %d %.0f\n" % (n, offset, d, cutoff))
        tmp = self.cfg + ".new"
        with open(tmp, "w") as f:
            f.writelines(lines)
        os.replace(tmp, self.cfg)

    def _restart(self, centre):
        self._stop()
        self.centre_hz = centre
        self._write()
        ddc = [os.path.join(HERE, "ddc"), "-f", str(self.fs), "-c", self.cfg, "-o", self.fifo,
               "-s", self.specfile]
        if self.args.sdr != "rtl":
            src = [sys.executable, os.path.join(HERE, "soapy_rx.py"), "--driver", SOAPY_DRIVERS[self.args.sdr],
                   "-f", "%d" % round(centre), "-s", str(self.fs)]
            if self.args.sdr == "sdrplay":
                src += ["--lna-state", str(self.args.lna_state)]
                if self.args.if_gr is not None:
                    src += ["--if-gr", str(self.args.if_gr)]
            elif self.args.gain_set:
                src += ["--gain", str(self.args.gain)]
            if self.args.device is not None:
                src += ["-d", str(self.args.device)]
            elif self.args.device_index:
                src += ["--index", str(self.args.device_index)]
            ddc += ["-i", "s16"]
            src_err = None                      # its messages (no device, settings) go to the terminal
        else:
            src = [self.args.rtl_sdr, "-f", "%d" % round(centre), "-s", str(self.fs), "-g", str(self.args.gain),
                   "-p", str(self.args.ppm)]
            if self.args.device is not None:
                src += ["-d", str(self.args.device)]
            elif self.args.device_index:
                src += ["-d", str(self.args.device_index)]      # rtl_sdr: the Nth RTL-SDR
            src.append("-")
            src_err = subprocess.DEVNULL
        p1 = subprocess.Popen(src, stdout=subprocess.PIPE, stderr=src_err)
        p2 = subprocess.Popen(ddc, stdin=p1.stdout, stdout=subprocess.DEVNULL,
                              stderr=None if self.args.debug else subprocess.DEVNULL)
        p1.stdout.close()
        self.procs = [p2, p1]
        log("SDR centre %.4f MHz (%.1f MHz wide)" % (centre / 1e6, self.fs / 1e6))

    def _stop(self):
        if self.args.sdr != "rtl" and len(self.procs) == 2:
            # Let soapy_rx close the device properly (the SDRplay service dislikes a killed client).
            try:
                self.procs[1].terminate()
                self.procs[1].wait(timeout=8)
            except Exception:
                pass
        for p in self.procs:
            try:
                p.kill()
            except Exception:
                pass
        for p in self.procs:
            try:
                p.wait(timeout=2)
            except Exception:
                pass
        self.procs = []

    def stop(self):
        with self.lock:
            self._stop()


class Receiver:
    """One receiver: probe, decode, forward the TS, keep the status."""

    def __init__(self, args, cap, base, local):
        self.args = args
        self.cap = cap
        self.base = base
        self.local = local
        self.name = "RX" + "ABCD"[local]
        self.rid = base % 100 + 1 + local
        self.lock = threading.Lock()
        self.controller = None
        self.freq_khz = 0
        self.offset_khz = 9750000
        self.sr_ks = 0
        self.gen = 0
        self.procs = []
        self.state = "Search"
        self.mer = collections.deque(maxlen=5)
        self.carrier_hz = 0.0
        self.modcod = 0
        self.sf = 0
        self.pilots = 0
        self.last_ts = 0.0
        self.ts_packets = 0
        self.null_packets = 0
        self.service = ""
        self.provider = ""
        self.ts_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

    # ---------------------------------------------------------------- control

    def if_hz(self):
        return (self.freq_khz - self.offset_khz) * 1000.0

    def tune(self, controller, freq_khz, offset_khz, sr_ks):
        with self.lock:
            same = (freq_khz == self.freq_khz and offset_khz == self.offset_khz and sr_ks == self.sr_ks
                    and self.gen > 0 and self.running)
            self.controller = controller
            if same:
                return                          # DATV-OT re-sends the tune at CONNECT: keep going
            self.freq_khz, self.offset_khz, self.sr_ks = freq_khz, offset_khz, sr_ks
            self.gen += 1
            gen = self.gen
            self.running = True
            self._stop_locked()
            self._reset_locked()
        threading.Thread(target=self._run, args=(gen,), daemon=True).start()

    running = False

    def park(self, why):
        """Another receiver's station needed the SDR elsewhere: wait for a new tune."""
        with self.lock:
            self.gen += 1
            self.running = False
            self._stop_locked()
            self._reset_locked()
        log("%s: %s" % (self.name, why))

    def stop(self):
        with self.lock:
            self.gen += 1
            self.running = False
            self._stop_locked()

    def _reset_locked(self):
        self.state = "Search"
        self.mer.clear()
        self.modcod = 0
        self.service = self.provider = ""

    def _stop_locked(self):
        for p in self.procs:
            try:
                p.kill()
            except Exception:
                pass
        for p in self.procs:
            try:
                p.wait(timeout=2)
            except Exception:
                pass
        self.procs = []

    def _alive(self, gen):
        return gen == self.gen

    # ---------------------------------------------------------------- pipeline

    def _leandvb(self, extra, stdout):
        d = self.cap.decimation(self.sr_ks)
        fs = self.cap.fs / d
        lean = [os.path.join(HERE, "leandvb"), "--standard", "DVB-S2", "--sr", "%de3" % self.sr_ks,
                "-f", "%.0f" % fs, "--f32", "--fastlock", "--sampler", "rrc",
                "--roll-off", str(self.args.roll_off), "--fd-info", "2"] + extra
        # ldpc_tool decodes a batch of frames at a time: about half a second's worth keeps the
        # picture smooth and the delay short.
        frame_s = 33000.0 / (self.sr_ks * 1000.0)
        env = dict(os.environ, LEANDVB_LDPC_BATCH=str(max(2, min(32, int(round(0.5 / frame_s))))))
        # Read-write open: the pipe never looks "ended" while ddc restarts or has no data yet.
        fd = os.open(self.cap.fifo % self.local, os.O_RDWR)
        # Decoders at lower priority (their LDPC helper inherits it): reading the SDR and ddc
        # must never wait for them, or samples are lost for every receiver at once.
        p = subprocess.Popen(lean, stdin=fd, stdout=stdout, stderr=subprocess.PIPE, bufsize=0, env=env,
                             preexec_fn=lambda: os.nice(DECODER_NICE))
        os.close(fd)
        with self.lock:
            self.procs = [p]
        return p

    def _place(self, scan_khz):
        dropped = self.cap.set_channel(self.local, self.if_hz(), self.sr_ks, scan_khz)
        for k in dropped:
            RECEIVERS[k].park("its station is outside the SDR's range now that %s moved: tune it again" % self.name)

    def _run(self, gen):
        try:
            self._run_inner(gen)
        except Exception as e:
            # Never let a receiver's thread die silently: say so and wait for the next tune.
            import traceback
            traceback.print_exc()
            self.park("stopped after an error (%s): tune it again" % e)

    def _run_inner(self, gen):
        log("%s: %.3f MHz, %d kS" % (self.name, self.freq_khz / 1000.0, self.sr_ks))
        if self.args.decoder == "onair":
            return self._run_onair(gen)
        i = 0
        while self._alive(gen):
            scan = SEARCH_STEPS[i % len(SEARCH_STEPS)]
            self._place(scan)
            if scan:
                log("%s: searching %+d kHz" % (self.name, scan))
            found = self._probe(gen, scan)
            if not self._alive(gen):
                return
            if not found:
                i += 1
                if i % len(SEARCH_STEPS) == 0:
                    # Nothing on this frequency: rest, so an empty receiver does not keep a
                    # decoder busy (the others need the CPU), then look again.
                    log("%s: no station found, looking again in 20 s" % self.name)
                    for _ in range(20):
                        if not self._alive(gen):
                            return
                        time.sleep(1)
                continue
            i = 0
            self._place(0)
            self._decode(gen)

    # ---------------------------------------------------------------- OnAir decoder (s2rx)

    def _run_onair(self, gen):
        """OnAir's receiver finds the carrier (within the channel's +-300 kHz), the symbol rate,
        MODCOD, frame size and pilots itself: no probe. A station further off frequency than
        that is looked for 400 kHz either side; nothing found rests 20 s."""
        steps = [0, -400, 400]
        i = 0
        while self._alive(gen):
            scan = steps[i % len(steps)]
            self._place(scan)
            if scan:
                log("%s: searching %+d kHz" % (self.name, scan))
            had = self._decode_onair(gen, scan)
            if not self._alive(gen):
                return
            if had:
                i = 0
                continue                        # it had the station: start again where it was
            i += 1
            if i % len(steps) == 0:
                log("%s: no station found, looking again in 20 s" % self.name)
                for _ in range(20):
                    if not self._alive(gen):
                        return
                    time.sleep(1)

    def _decode_onair(self, gen, scan_khz):
        """Run s2rx until the picture has been gone 6 s (12 s before the first lock). True if it
        locked at all."""
        d = self.cap.decimation(self.sr_ks)
        fs = self.cap.fs / d
        cmd = [os.path.join(HERE, "s2rx"), "-f", "%.0f" % fs, "--sr", "%d" % (self.sr_ks * 1000)]
        fd = os.open(self.cap.fifo % self.local, os.O_RDWR)
        p = subprocess.Popen(cmd, stdin=fd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, bufsize=0,
                             preexec_fn=lambda: os.nice(DECODER_NICE))
        os.close(fd)
        with self.lock:
            self.procs = [p]
            self.last_ts = 0.0
        self.ts_bytes = 0
        threading.Thread(target=self._forward, args=(gen, p.stdout), daemon=True).start()
        started = time.time()
        locked = [False]
        stat = re.compile(rb"STATUS state=(\d) mer=(-?[\d.]+) snr=\S+ std=(\d) modcod=(-?\d+) mod=\S* cr=\S* "
                          rb"frame=(\d) pilots=(\d) sr=\S+ cfo=(-?[\d.]+)")

        def watchdog():
            while self._alive(gen) and p.poll() is None:
                time.sleep(1)
                with self.lock:
                    quiet = time.time() - (self.last_ts or started)
                    limit = 6 if self.last_ts else 12
                if quiet > limit:
                    if self.last_ts:
                        log("%s: no picture for %d s: starting again" % (self.name, limit))
                    p.kill()
                    return

        threading.Thread(target=watchdog, daemon=True).start()
        dbg = 0.0
        while self._alive(gen):
            line = p.stderr.readline()
            if not line:
                break
            m = stat.search(line)
            if m:
                st, mer, std, mc, frame, pil, cfo = (m.group(k) for k in range(1, 8))
                st, mer, mc, frame, cfo = int(st), float(mer), int(mc), int(frame), float(cfo)
                with self.lock:
                    self.carrier_hz = cfo
                    if st >= 1:
                        self.mer.append(mer)
                        if self.state == "Search":
                            self.state = "Header"
                    if 1 <= mc <= 28:
                        self.modcod, self.sf, self.pilots = mc, 1 if frame == 2 else 0, int(pil)
                if st == 2 and not locked[0]:
                    locked[0] = True
                    log("%s: found %s, %s frames, pilots %s (MER %.1f)" % (self.name, MODCODS.get(mc, str(mc)),
                        "short" if frame == 2 else "normal", "on" if int(pil) else "off", mer))
                    # The LNB's frequency error: where this channel was placed, plus where the carrier was.
                    if mer >= 2.0:          # a lock in noise (MER near 0) says nothing about the LNB
                        self.cap.learn_lnb_error(self.local, cfo / 1000.0, self.name)
                if self.args.debug and time.time() - dbg >= 1.0:
                    dbg = time.time()
                    with self.lock:
                        rate = self.ts_bytes * 8 / 1000.0
                        self.ts_bytes = 0
                    log("%s debug: state %d MER %.1f TS %.0f kb/s carrier %+.0f Hz" % (self.name, st, mer, rate, cfo))
            elif self.args.debug or b"LOG" in line[:4]:
                log("%s s2rx: %s" % (self.name, line.decode(errors="replace").strip()))
        with self.lock:
            if self._alive(gen):
                self._stop_locked()
                self.state = "Search"
        return locked[0]

    def _probe(self, gen, scan_khz):
        """Read frame headers (every frame rejected) to find MODCOD, frame size and pilots."""
        p = self._leandvb(["--modcods", "0", "-d", "-d"], subprocess.DEVNULL)
        timer = threading.Timer(9.0, lambda: p.kill())   # the pipe can stay silent
        timer.daemon = True
        timer.start()
        counts = collections.Counter()
        freqs = []
        t0 = time.time()
        pls = re.compile(rb"PLS: mc= *(\d+), sf=(\d), pilots=(\d) llr= *-?\d+ +(-?[\d.]+) dB")
        try:
            for line in p.stderr:
                if not self._alive(gen):
                    return False
                m = pls.search(line)
                if m and float(m.group(4)) > 0 and 1 <= int(m.group(1)) <= 17:
                    counts[(int(m.group(1)), int(m.group(2)), int(m.group(3)))] += 1
                    with self.lock:
                        self.state = "Header"
                self._status_line(line, freqs)
                best = counts.most_common(1)
                if best and best[0][1] >= 8:
                    break
                if time.time() - t0 > (8 if counts else 4):
                    break
        finally:
            timer.cancel()
            with self.lock:
                if self._alive(gen):
                    self._stop_locked()
        best = counts.most_common(1)
        if not best or best[0][1] < 3:
            with self.lock:
                self.state = "Search"
            return False
        (mc, sf, pilots), n = best[0]
        # The LNB's frequency error: the search step that found it, plus the carrier offset seen.
        off = sorted(freqs)[len(freqs) // 2] / 1000.0 if len(freqs) >= 3 else 0.0
        if scan_khz or abs(off) > 20:
            self.cap.learn_lnb_error(self.local, off if abs(off) > 20 else 0.0, self.name)
        with self.lock:
            self.modcod, self.sf, self.pilots = mc, sf, pilots
        log("%s: found %s, %s frames, pilots %s" % (self.name, MODCODS.get(mc, str(mc)),
                                                    "short" if sf else "normal", "on" if pilots else "off"))
        return True

    def _decode(self, gen):
        args = ["--modcods", str(1 << self.modcod), "--framesizes", str(1 << self.sf)]
        if self.args.builtin_ldpc:
            args += ["--ldpc-bf", "50"]
        else:
            args += ["--ldpc-helper", os.path.join(HERE, "ldpc_tool"), "--nhelpers", "1"]
        p = self._leandvb(args, subprocess.PIPE)
        threading.Thread(target=self._forward, args=(gen, p.stdout), daemon=True).start()
        started = time.time()
        with self.lock:
            self.last_ts = 0.0
        freqs = []
        dbg = [0.0]
        self.ts_bytes = 0

        def watchdog():
            # leandvb does not always pick a station up again after a dropout, and prints
            # nothing while its input is silent: restart after 6 s without a picture.
            while self._alive(gen) and p.poll() is None:
                time.sleep(1)
                with self.lock:
                    quiet = time.time() - (self.last_ts or started)
                    limit = 6 if self.last_ts else 12   # the first picture takes longer to come
                if quiet > limit:
                    log("%s: no picture for %d s: starting again" % (self.name, limit))
                    p.kill()
                    return

        threading.Thread(target=watchdog, daemon=True).start()
        while self._alive(gen):
            line = p.stderr.readline()
            if not line:
                break                           # leandvb ended (capture restarted)
            self._status_line(line, freqs)
            if self.args.debug:
                now = time.time()
                if now - dbg[0] >= 1.0:
                    dbg[0] = now
                    with self.lock:
                        mer = self.mer[-1] if self.mer else 0.0
                        gap = now - (self.last_ts or started)
                        rate = self.ts_bytes * 8 / 1000.0
                        self.ts_bytes = 0
                    log("%s debug: MER %.1f  TS %.0f kb/s  last TS %.1f s ago  carrier %+.0f Hz" %
                        (self.name, mer, rate, gap, self.carrier_hz or 0))
                w = line.split()[:1]
                if w and w[0] not in (b"MER", b"FREQ", b"SS", b"LOCK", b"CNR", b"MODCOD", b"FRAMELOCK", b"LOCKTIME", b"VBER", b"STANDARD", b"SR", b"PLS:"):
                    log("%s leandvb: %s" % (self.name, line.decode(errors="replace").strip()))
            if b"partial read" in line or b"fatal" in line.lower():
                log("%s leandvb: %s" % (self.name, line.decode(errors="replace").strip()))
        with self.lock:
            if self._alive(gen):
                self._stop_locked()
                self.state = "Search"

    def _status_line(self, line, freqs):
        parts = line.split()
        if len(parts) < 2:
            return
        try:
            if parts[0] == b"MER":
                v = float(parts[1])
                with self.lock:
                    self.mer.append(v)
            elif parts[0] == b"FREQ":
                v = float(parts[1])
                with self.lock:
                    self.carrier_hz = v
                if self.state != "Search":
                    freqs.append(v)
        except ValueError:
            pass

    def _forward(self, gen, out):
        """leandvb TS (stdout) -> DATV-OT's receiver port, 7 packets per datagram."""
        buf = b""
        while self._alive(gen):
            try:
                data = os.read(out.fileno(), 65536)
            except OSError:
                break
            if not data:
                break
            buf += data
            n = len(buf) // 188 * 188
            if n == 0:
                continue
            chunk, buf = buf[:n], buf[n:]
            with self.lock:
                dest = self.controller
                self.last_ts = time.time()
                self.ts_bytes = getattr(self, "ts_bytes", 0) + len(chunk)
                if self.state != "DVB-S2":
                    log("%s: picture" % self.name)
                self.state = "DVB-S2"
            for i in range(0, len(chunk), 188):
                self._inspect(chunk[i:i + 188])
            if dest:
                port = self.base + 41 + self.local
                for i in range(0, len(chunk), 1316):
                    try:
                        self.ts_sock.sendto(chunk[i:i + 1316], (dest, port))
                    except OSError:
                        pass

    def _inspect(self, pkt):
        """Count nulls; read the service and provider names from the SDT."""
        if len(pkt) != 188 or pkt[0] != 0x47:
            return
        pid = ((pkt[1] & 0x1F) << 8) | pkt[2]
        self.ts_packets += 1
        if pid == 0x1FFF:
            self.null_packets += 1
        elif pid == 0x11 and pkt[1] & 0x40:
            try:
                p = 4
                if pkt[3] & 0x20:
                    p += 1 + pkt[4]
                p += 1 + pkt[p]                 # pointer field
                if pkt[p] != 0x42:
                    return
                sec_len = ((pkt[p + 1] & 0x0F) << 8) | pkt[p + 2]
                q = p + 11
                end = min(p + 3 + sec_len - 4, 188)
                while q + 5 <= end:
                    dl = ((pkt[q + 3] & 0x0F) << 8) | pkt[q + 4]
                    d, dend = q + 5, min(q + 5 + dl, end)
                    while d + 2 <= dend:
                        tag, ln = pkt[d], pkt[d + 1]
                        if tag == 0x48:
                            pl = pkt[d + 3]
                            prov = pkt[d + 4:d + 4 + pl]
                            sl = pkt[d + 4 + pl]
                            serv = pkt[d + 5 + pl:d + 5 + pl + sl]
                            with self.lock:
                                self.provider = prov.decode("latin-1").strip()
                                self.service = serv.decode("latin-1").strip()
                            return
                        d += 2 + ln
                    q = dend
            except IndexError:
                pass

    # ---------------------------------------------------------------- status

    def _state_now(self):
        """DVB-S2 only while the picture flows: after 2 s without TS DATV-OT sees the lock go,
        stops its player and starts it fresh when the picture returns."""
        if self.state == "DVB-S2" and time.time() - self.last_ts > 2.0:
            self.state = "Header" if self.mer and self.mer[-1] > 0 else "Search"
            log("%s: picture lost" % self.name)
        return self.state

    def status_text(self):
        with self.lock:
            state = self._state_now()
            meters = getattr(self, "meters", None)
            mer = sum(self.mer) / len(self.mer) if self.mer else None
            lines = ["$0,%d" % self.rid, "$1,%s" % state]
            if self.freq_khz:
                lines.append("$6,%.3f" % (self.freq_khz / 1000.0))
            if self.sr_ks:
                lines.append("$9,%d" % self.sr_ks)
            if mer is not None and state != "Search":
                lines.append("$12,%.1f" % mer)
            if self.modcod and state != "Search":
                lines.append("$18,%s" % MODCODS.get(self.modcod, str(self.modcod)))
                lines.append("$19,%s" % ("Short" if self.sf else "Long"))
                lines.append("$20,%s" % ("On" if self.pilots else "Off"))
                if mer is not None and self.modcod in IDEAL:
                    lines.append("$30,%.1f" % (mer - IDEAL[self.modcod] - DECODER_LOSS))
            if state == "DVB-S2":
                if self.service:
                    lines.append("$13,%s" % self.service)
                if self.provider:
                    lines.append("$14,%s" % self.provider)
                if self.ts_packets:
                    lines.append("$15,%d" % round(100.0 * self.null_packets / self.ts_packets))
                    self.ts_packets = self.null_packets = 0
            # Signal tab: RF power ($46, about dBm), SR lock ($47, %, from the decoder's state and margin:
            # an SDR decoder has no timing-lock level), C/N from the spectrum ($48, dB).
            if meters and self.freq_khz:
                rf, cn = meters
                sr_lock = 0
                if state == "Header":
                    sr_lock = 50
                elif state == "DVB-S2":
                    margin = (mer - IDEAL[self.modcod] - DECODER_LOSS) if (mer is not None and self.modcod in IDEAL) else 0.0
                    sr_lock = 75 + int(round(25.0 * max(0.0, min(1.0, margin / 5.0))))
                lines.append("$46,%.0f" % rf)
                lines.append("$47,%d" % sr_lock)
                lines.append("$48,%.1f" % cn)
            lines.append("$33,TOP")
            lines.append("$45,%.1f" % (self.carrier_hz / 1000.0))
            if self.controller:
                lines.append("$92,%s:%d" % (self.controller, self.base + 41 + self.local))
            return "\n".join(lines) + "\n", self.controller


RECEIVERS = []


def main():
    ap = argparse.ArgumentParser(description="One SDR as a Winter Hill with up to 4 receivers, for DATV-OT")
    ap.add_argument("--receivers", type=int, default=4, help="receivers to offer, 1-4 (default 4)")
    ap.add_argument("--base", type=int, default=9900, help="Winter Hill base port (default 9900)")
    ap.add_argument("--sdr", choices=["rtl", "sdrplay", "hackrf", "pluto", "lime"], default="rtl",
                    help="rtl (RTL-SDR, default), sdrplay (RSP1/1A...), hackrf, pluto, lime (through SoapySDR)")
    ap.add_argument("--gain", default=None, help="gain in dB: RTL-SDR (default 40), HackRF / Pluto / Lime (default 40)")
    ap.add_argument("--lna-state", type=int, default=2, help="SDRplay RF gain reduction step, 0 = most gain (default 2)")
    ap.add_argument("--if-gr", type=int, default=None, help="SDRplay IF gain reduction 20-59 dB (default AGC)")
    ap.add_argument("--ppm", type=int, default=0, help="RTL-SDR frequency correction (default 0)")
    ap.add_argument("--device", default=None, help="RTL-SDR device index / SDRplay serial number")
    ap.add_argument("--device-index", type=int, default=0,
                    help="the Nth SDR of this make (0 = the first), for two of the same make: one script each")
    ap.add_argument("--sample-rate", type=int, default=None,
                    help="capture width in Hz (default 2400000 RTL-SDR, 10000000 SDRplay, 6000000 others)")
    ap.add_argument("--lnb-error-khz", type=float, default=None,
                    help="LNB frequency error in kHz (learned automatically; e.g. -250)")
    ap.add_argument("--roll-off", type=float, default=0.35,
                    help="receive filter roll-off (default 0.35; 0.20 or 0.25 if stations use it)")
    ap.add_argument("--debug", action="store_true", help="once a second: MER, TS rate, gap; leandvb's other messages")
    ap.add_argument("--decoder", choices=["auto", "onair", "leandvb"], default="auto",
                    help="DVB-S2 decoder: onair (OnAir's receiver, s2rx; about 4 dB more sensitive), leandvb; "
                         "auto = onair when s2rx is in the kit")
    ap.add_argument("--builtin-ldpc", action="store_true", help="leandvb's own LDPC decoder (weaker)")
    ap.add_argument("--rtl-sdr", default="rtl_sdr", help="rtl_sdr program")
    args = ap.parse_args()

    if args.decoder == "auto":
        args.decoder = "onair" if os.path.exists(os.path.join(HERE, "s2rx")) else "leandvb"
    global DECODER_LOSS
    if args.decoder == "onair":
        DECODER_LOSS = 1.0                  # measured: QPSK 2/3 clean down to MER 4.2 (ideal 3.1)
    args.gain_set = args.gain is not None
    if args.gain is None:
        args.gain = "40"
    if args.sample_rate is None:
        # SDRplay: 10 MS/s, as on Windows: about 9 MHz shown, 10491-10499 MHz at once on QO-100.
        args.sample_rate = 2400000 if args.sdr == "rtl" else 10000000 if args.sdr == "sdrplay" else 6000000
    if args.sdr != "rtl":
        chk = subprocess.run([sys.executable, "-c", "import numpy, SoapySDR"], capture_output=True)
        if chk.returncode != 0:
            sys.exit("SoapySDR for Python not found:\n"
                     "  sudo apt install python3-numpy python3-soapysdr soapysdr-tools\n"
                     "and the SoapySDR module for your SDR (see README.txt)")
    elif subprocess.call(["sh", "-c", "command -v %s >/dev/null" % args.rtl_sdr]) != 0:
        sys.exit("rtl_sdr not found: sudo apt install rtl-sdr")
    state = load_state()
    if abs(float(state.get("lnb_error_khz", 0.0))) > MAX_LNB_ERROR_KHZ:
        log("LNB error %.1f kHz saved: too large to be real (a false lock), starting again from 0" % float(state["lnb_error_khz"]))
        state["lnb_error_khz"] = 0.0
        save_state(state)
    if args.lnb_error_khz is not None:
        state["lnb_error_khz"] = args.lnb_error_khz
        save_state(state)
    cap = Capture(args, state)
    count = max(1, min(4, args.receivers))
    for n in range(count):
        RECEIVERS.append(Receiver(args, cap, args.base, n))
    log("Decoder: %s" % ("OnAir (s2rx). Based on OnAir by Kristijonas Adomaitis - https://on-air.dev"
                         if args.decoder == "onair" else "leandvb (leansdr by F4DAV) + ldpc_tool"))
    log("LNB error: %.1f kHz (learned; change with --lnb-error-khz)" % float(state.get("lnb_error_khz", 0)))

    socks = []
    for n in range(count):
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        # No SO_REUSEADDR: two copies on the same ports would both answer the tunes (and
        # fight over the SDR), so a second copy must not start.
        try:
            s.bind(("0.0.0.0", args.base + 21 + n))
        except OSError as e:
            sys.exit("UDP port %d is in use (%s): another sdr-winterhill.py, or a Winter Hill program, is "
                     "already running on this PC. Stop it first:  pkill -f sdr-winterhill"
                     % (args.base + 21 + n, e.strerror))
        socks.append(s)
    status = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

    def status_loop():
        while True:
            for rx in RECEIVERS:
                text, dest = rx.status_text()
                # Like a real Winter Hill, report every receiver (an untuned one as idle) to the
                # PC that talks to us, so DATV-OT shows it online and ready to tune.
                dest = dest or LAST_CONTROLLER[0]
                if dest:
                    try:
                        status.sendto(text.encode(), (dest, args.base + 1))
                    except OSError:
                        pass
            time.sleep(1)

    threading.Thread(target=status_loop, daemon=True).start()

    def overload_loop():
        """ddc counts the samples at the largest value seen (<spectrum>.clip, every 2 s): a clipping
        ADC piles them up there. Over 0.1 % for 6 s: overloaded (DATV-OT shows SDR · OVERLOAD); under
        0.01 % for 10 s: fine again."""
        path = cap.specfile + ".clip"
        last_mtime, bad, good, over = 0, 0, 0, False
        while True:
            time.sleep(1)
            try:
                st = os.stat(path)
                if st.st_mtime_ns == last_mtime:
                    continue
                last_mtime = st.st_mtime_ns
                with open(path) as f:
                    total, atmax, _ = (int(v) for v in f.read().split())
            except (OSError, ValueError):
                continue
            frac = atmax / total if total else 0.0
            bad = bad + 1 if frac > 1e-3 else 0
            good = good + 1 if frac < 1e-4 else 0
            if not over and bad >= 3:
                over = True
                hint = "raise the LNA state (less gain)" if args.sdr == "sdrplay" else "lower the SDR gain"
                log("SDR overloaded: %.1f %% of samples at full scale: %s or add an attenuator (about 10 dB)" % (100 * frac, hint))
            elif over and good >= 5:
                over = False
                log("SDR input level OK again (%.3f %% at full scale)" % (100 * frac))

    threading.Thread(target=overload_loop, daemon=True).start()

    def first_lo_khz():
        for rx in RECEIVERS:
            if rx.offset_khz:
                return rx.offset_khz
        return 9750000

    beacon_seen = []

    def beacon_check(db, span_hz, centre_mhz):
        """QO-100: the wideband beacon (1.5 MS, centred on 10491.500 MHz) is always on. Where it
        shows in the capture is the LNB's error: measured from its two edges (half power) a few
        times in a row, then the error corrected, so the SDR spectrum, the BATC spectrum and the
        tuning agree without a lock first. Steps of more than 600 kHz in all are not believed."""
        span_mhz = span_hz / 1e6
        lo = centre_mhz - span_mhz / 2
        m = len(db)
        bin_mhz = span_mhz / m
        def idx(f):
            return int((f - lo) / bin_mhz)
        a, b = idx(10491.5 - 1.6), idx(10491.5 + 1.6)
        if a < 0 or b >= m:
            return                                # not QO-100, or the beacon is outside the capture
        # A light smooth (about 25 kHz) so the noise does not make edges.
        k = max(1, int(0.025 / bin_mhz))
        win = db[a:b]
        sm = [sum(win[max(0, i - k):i + k + 1]) / len(win[max(0, i - k):i + k + 1]) for i in range(len(win))]
        floor = sorted(db)[len(db) // 4]
        top = sorted(sm)[int(len(sm) * 0.9)]
        if top - floor < 6:
            return                                # beacon too weak to measure
        half = floor + (top - floor) / 2
        peak = max(range(len(sm)), key=lambda i: sm[i])
        left = peak
        while left > 0 and sm[left - 1] >= half:
            left -= 1
        right = peak
        while right < len(sm) - 1 and sm[right + 1] >= half:
            right += 1
        width = (right - left + 1) * bin_mhz
        if not 1.2 <= width <= 2.4:
            return                                # not the beacon's shape (another station, or edges merged)
        centre = lo + (a + (left + right + 1) / 2.0) * bin_mhz
        delta_khz = (centre - 10491.5) * 1000.0
        beacon_seen.append(delta_khz)
        if len(beacon_seen) < 6:
            return
        recent = beacon_seen[-6:]
        del beacon_seen[:-6]
        if max(recent) - min(recent) > 30:
            return                                # not steady yet
        d = sorted(recent)[3]
        if abs(d) < 15:
            return
        with cap.lock:
            now = float(cap.st.get("lnb_error_khz", 0.0))
            err = now + d
            if abs(err) > MAX_LNB_ERROR_KHZ:
                return
            cap.st["lnb_error_khz"] = round(err, 1)
            save_state(cap.st)
            if cap.procs:
                cap._write()                      # every channel follows the LNB
        beacon_seen.clear()                       # measured again after the move
        log("LNB error now %.1f kHz (from the QO-100 beacon, %+.0f kHz)" % (err, d))

    def full_scale_dbm():
        """Level of a full-scale input in dBm at 0 dB gain, roughly, per make (for the RF Power meter:
        an SDR has no calibrated level, so this puts the needle in the right part of the scale)."""
        return {"sdrplay": -12.0, "rtl": -25.0, "hackrf": -8.0}.get(args.sdr, -15.0)

    def gain_db():
        if args.sdr == "sdrplay":
            # Gain reduction (LNA state, IF with AGC): about 40 dB of gain at the default state.
            return 40.0 - 6.0 * max(0, args.lna_state - 2)
        try:
            return float(str(args.gain).split(",")[0])
        except (TypeError, ValueError):
            return 40.0

    def channel_meters(db_full, fs, centre_hz):
        """Each receiver's channel in the capture's spectrum (all bins, lowest frequency first):
        its power over the bandwidth (dBFS, then about dBm with the gain taken off) and its level
        over the noise floor (C/N, dB). As sdrwh on Windows."""
        n = len(db_full)
        lin = [10.0 ** (v / 10.0) for v in db_full]
        inner = sorted(lin[n // 20:n - n // 20])
        noise = max(1e-15, inner[len(inner) // 4])
        bin_hz = fs / n
        norm = 0.375 * n * n                     # Hann window, unnormalised FFT
        for rx in RECEIVERS:
            with rx.lock:
                if not rx.freq_khz or not rx.sr_ks:
                    rx.meters = None
                    continue
                pos = rx.if_hz() + cap.lnb_error_hz() - centre_hz
                c = n / 2.0 + pos / bin_hz
                occ = rx.sr_ks * 1000.0 * 1.2
                a, b = int(math.floor(c - occ / 2 / bin_hz)), int(math.ceil(c + occ / 2 / bin_hz))
                ia, ib = int(math.floor(c - 0.4 * rx.sr_ks * 1000.0 / bin_hz)), int(math.ceil(c + 0.4 * rx.sr_ks * 1000.0 / bin_hz))
                if a < n // 20 or b >= n - n // 20:
                    rx.meters = None
                    continue
                if ib <= ia:
                    ia, ib = int(c), int(c) + 1
                total = sum(lin[a:b + 1])
                mid = sum(lin[ia:ib]) / (ib - ia)
                dbfs = 10.0 * math.log10(max(1e-15, total) / norm)
                cn = 10.0 * math.log10(max(1e-3, (mid - noise) / noise))
                rx.meters = (dbfs - gain_db() + full_scale_dbm(), cn)

    def spectrum_loop():
        """The capture's spectrum to DATV-OT (UDP base+50), 4 times a second, with real downlink
        frequencies: "SDRS", centre MHz and span MHz (doubles), point count, then 16-bit levels
        scaled like BATC's wideband spectrum (noise near the bottom, +30 dB near the top)."""
        import struct
        out = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        last_mtime = 0
        while True:
            time.sleep(0.25)
            try:
                st = os.stat(cap.specfile)
                if st.st_mtime_ns == last_mtime or cap.centre_hz is None:
                    continue
                last_mtime = st.st_mtime_ns
                with open(cap.specfile, "rb") as f:
                    raw = f.read()
            except OSError:
                continue
            n = len(raw) // 4
            if n < 64:
                continue
            db = struct.unpack("<%df" % n, raw[:4 * n])
            try:
                channel_meters(db, cap.fs, cap.centre_hz)
            except Exception as e:      # a meter must never stop the spectrum
                log("meters: %s" % e)
            # The outer edges are the SDR's own filter roll-off: show the middle 90 %.
            cut = n // 20
            db = db[cut:n - cut]
            beacon_check(db, cap.fs * len(db) / n,
                         (cap.centre_hz - cap.lnb_error_hz()) / 1e6 + first_lo_khz() / 1000.0)
            pairs = [max(db[i], db[i + 1]) for i in range(0, len(db) - 1, 2)]
            floor = sorted(pairs)[len(pairs) // 3]
            levels = [max(0, min(65535, int(4000 + (v - floor) / 30.0 * 38000))) for v in pairs]
            lo_khz = first_lo_khz()
            span_mhz = cap.fs * (n - 2 * cut) / n / 1e6
            centre_mhz = (cap.centre_hz - cap.lnb_error_hz()) / 1e6 + lo_khz / 1000.0
            dest = LAST_CONTROLLER[0]
            if not dest:
                continue
            try:
                out.sendto(b"SDRS" + struct.pack("<ddH", centre_mhz, span_mhz, len(levels)) +
                           struct.pack("<%dH" % len(levels), *levels), (dest, args.base + 50))
            except OSError:
                pass

    threading.Thread(target=spectrum_loop, daemon=True).start()

    def quit_(*_):
        for rx in RECEIVERS:
            rx.stop()
        cap.stop()
        os._exit(0)

    signal.signal(signal.SIGINT, quit_)
    signal.signal(signal.SIGTERM, quit_)
    log("Winter Hill with %d receiver%s, listening on UDP %d-%d. In DATV-OT choose Winter Hill, address of this PC."
        % (count, "" if count == 1 else "s", args.base + 21, args.base + 20 + count))

    cmd = re.compile(r"rcv=(\d+).*?freq=(\d+).*?offset=(-?\d+).*?srate=(\d+)")

    def listen(sock):
        while True:
            data, (addr, _) = sock.recvfrom(2048)
            LAST_CONTROLLER[0] = addr
            text = data.decode(errors="replace")
            if "lnbreset" in text:
                # DATV-OT's RESET next to the SDR spectrum: forget the learned LNB error.
                with cap.lock:
                    cap.st["lnb_error_khz"] = 0.0
                    save_state(cap.st)
                    if cap.procs:
                        cap._write()
                beacon_seen.clear()
                log("LNB error now 0.0 kHz (reset from DATV-OT)")
                continue
            m = cmd.search(text)
            if not m:
                continue                        # LNB supply etc.: nothing to do
            rcv, freq, offset, srate = (int(x) for x in m.groups())
            n = rcv - (args.base % 100) - 1
            if 0 <= n < count:
                log("tune from %s: %s" % (addr, text.strip()))
                RECEIVERS[n].tune(addr, freq, offset, srate)

    for s in socks[1:]:
        threading.Thread(target=listen, args=(s,), daemon=True).start()
    listen(socks[0])


if __name__ == "__main__":
    main()
