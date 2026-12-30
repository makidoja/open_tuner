#!/usr/bin/env python3
"""DATV-OT web monitor: a watch-only QO-100 wideband page fed by one SDR.

One SDRplay RSP takes in the whole wideband transponder (10 MS/s). This program finds the stations
that are on the air, gives each a receiver by itself (up to 8), and shows the live spectrum and
every station's picture in a web browser. Nobody can tune anything from the page: the web server
only ever answers GET requests for the page, the spectrum and the video.

  soapy_rx.py -> split -> s2rx (one per station) -> ffmpeg -> HLS video -> browsers

Settings: ~/.config/datv-ot-web/settings.json (written with the defaults on the first run).

  ./monitor.py                          the SDRplay
  ./monitor.py --file band.s16          a recording or a test band (signed 16-bit I/Q), in a loop

GPL v3, M0CKE (DATV-OT). Receiver: based on OnAir by Kristijonas Adomaitis - https://on-air.dev
"""
import argparse
import base64
import collections
import json
import os
import queue
import re
import shutil
import signal
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlsplit

import numpy as np

import av1ts
import calibrate
import finder
import gain
import seen
from tsinfo import TsInfo

HERE = os.path.dirname(os.path.abspath(__file__))
CONF_DIR = os.path.expanduser("~/.config/datv-ot-web")
VERSION = "0.1"
MAX_RX = 8
HOME_MHZ = 10496.0                       # where the SDR is centred: the middle of the band without the beacon
FILE_MHZ = 10495.0                       # where a recording is centred
MAX_LNB_KHZ = 600.0

DEFAULTS = {
    "title": "QO-100 Wideband Monitor",
    "station": "M0CKE",
    "equipment": None,                   # the line at the bottom of the page; null = this PC and its SDR
    "antenna": "",                       # added to that line, such as "1.2 m dish"
    "port": 8080,
    "lnb_lo_mhz": 9750.0,
    "receivers": 8,
    "lna_state": 2,                      # SDRplay RF gain step, 0 = most gain
    "if_gr": None,                       # SDRplay IF gain reduction 20-59 dB; null = automatic
    "device": None,                      # SDRplay serial number; null = the first one
    "ignore_mhz": [],                    # downlink frequencies never to tune (birdies)
    "max_viewers": 50,
    "eco_above_viewers": 20,             # more viewers than this: everyone gets the ECO picture
    "idle_minutes": 15,                  # a page left alone this long stops its video
    "seen_days": 30,                     # how long stations stay listed as seen, with a still; 0 = no list
    "seen_ignore": [],                   # callsigns never listed (./monitor.py --forget CALL adds one)
    "encoder": "auto",                   # auto, vaapi (Intel / AMD), nvenc, x264
    "hd_kbps": 1500,
    "eco_kbps": 400,
}

MODCODS = ["", "QPSK 1/4", "QPSK 1/3", "QPSK 2/5", "QPSK 1/2", "QPSK 3/5", "QPSK 2/3", "QPSK 3/4", "QPSK 4/5",
           "QPSK 5/6", "QPSK 8/9", "QPSK 9/10", "8PSK 3/5", "8PSK 2/3", "8PSK 3/4", "8PSK 5/6", "8PSK 8/9",
           "8PSK 9/10", "16APSK 2/3", "16APSK 3/4", "16APSK 4/5", "16APSK 5/6", "16APSK 8/9", "16APSK 9/10",
           "32APSK 3/4", "32APSK 4/5", "32APSK 5/6", "32APSK 8/9", "32APSK 9/10"]
IDEAL = [0, -2.35, -1.24, -0.30, 1.00, 2.23, 3.10, 4.03, 4.68, 5.18, 6.20, 6.42, 5.50, 6.62, 7.91, 9.35, 10.69,
         10.98, 8.97, 10.21, 11.03, 11.61, 12.89, 13.13, 12.73, 13.64, 14.28, 15.69, 16.05]


def log(msg):
    print(time.strftime("%H:%M:%S ") + msg, flush=True)


def tool(name):
    """split, s2rx and soapy_rx.py: beside this program (the kit), or in ../sdr (the source tree)."""
    for d in (HERE, os.path.join(HERE, "..", "sdr"), os.environ.get("DATV_OT_KIT", HERE)):
        p = os.path.join(d, name)
        if os.path.isfile(p):
            return os.path.abspath(p)
    sys.exit("%s not found: build the kit first (sh web-monitor/build-kit.sh)" % name)


def load_json(path, default):
    try:
        with open(path) as f:
            return json.load(f)
    except FileNotFoundError:
        return default
    except ValueError as e:
        sys.exit("%s cannot be read (%s): correct it, or delete it to start again" % (path, e))


def save_json(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path + ".new", "w") as f:
        json.dump(data, f, indent=2)
    os.replace(path + ".new", path)


def end(p, wait=3):
    if p is None or p.poll() is not None:
        return
    p.terminate()
    try:
        p.wait(wait)
    except subprocess.TimeoutExpired:
        p.kill()
        p.wait()


# -------------------------------------------------------------------- the SDR and the channel splitter

class Capture:
    FS = 10_000_000

    def __init__(self, conf, file, work, lnb_khz, shape):
        self.conf, self.file, self.work = conf, file, work
        self.shape = None
        if shape is not None:
            self.shape = os.path.join(work, "passband.txt")
            with open(self.shape, "w") as f:
                f.write("\n".join("%.2f" % v for v in shape))
        self.cfg = os.path.join(work, "channels.txt")
        self.fifo = os.path.join(work, "rx%d.iq")
        self.spec = os.path.join(work, "spectrum.bin")
        for n in range(MAX_RX):
            os.mkfifo(self.fifo % n)
        self.lock = threading.RLock()
        self.channels = {}                # n -> (offset Hz, symbol rate kS)
        self.src = self.splitter = None
        self.lost_at = 0.0                # when the SDR last had to throw samples away
        self.lost_since = 0.0
        self.placed_khz = lnb_khz         # the LNB error the capture was centred with
        self.problem = ""
        self.closing = False
        self.sdr = "test recording" if file else "SDRplay"
        self.start()
        threading.Thread(target=self._keep_going, daemon=True).start()

    def start(self):
        with self.lock:
            self.stop()
            if self.closing:
                return
            self._write()
            if self.file:
                src = [sys.executable, os.path.join(HERE, "playfile.py"), self.file, str(self.FS)]
            else:
                centre = (HOME_MHZ - self.conf["lnb_lo_mhz"]) * 1e6 + self.placed_khz * 1e3
                src = [sys.executable, tool("soapy_rx.py"), "--driver", "sdrplay", "-f", "%.0f" % centre,
                       "-s", str(self.FS), "--lna-state", str(self.conf["lna_state"])]
                if self.conf["if_gr"] is not None:
                    src += ["--if-gr", str(self.conf["if_gr"])]
                if self.conf["device"]:
                    src += ["-d", str(self.conf["device"])]
            self.src = subprocess.Popen(src, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            threading.Thread(target=self._messages, args=(self.src.stderr,), daemon=True).start()
            self.splitter = subprocess.Popen([tool("split"), "-f", str(self.FS), "-c", self.cfg, "-o", self.fifo,
                                              "-s", self.spec] + (["-q", self.shape] if self.shape else []), stdin=self.src.stdout)
            self.src.stdout.close()

    def stop(self):
        with self.lock:
            end(self.src, 8)              # politely: the SDRplay service dislikes a killed client
            end(self.splitter)

    def _messages(self, pipe):
        """The SDR program's messages go to the log; "blocks dropped" means this PC cannot keep up."""
        for line in iter(pipe.readline, b""):
            line = line.decode("utf-8", "replace").rstrip()
            if "blocks dropped" in line:
                now = time.time()
                if now - self.lost_at > 12:
                    self.lost_since = now
                self.lost_at = now
                line = "This PC is falling behind: " + line.split(":", 1)[-1].split("(")[0].strip()
            g = re.search(r"hwVer: (\d+)", line)
            if g:
                self.sdr = "SDRplay " + RSP.get(int(g[1]), "")
            log(line)

    def _keep_going(self):
        while True:
            time.sleep(3)
            with self.lock:
                stopped = self.src.poll() is not None or self.splitter.poll() is not None
                if stopped and not self.closing:
                    self.problem = "SDR not connected"
                    log("The SDR stopped: starting it again")
                    self.start()

    def recentre(self, lnb_khz):
        log("Moving the SDR to follow the LNB (%.0f kHz)" % lnb_khz)
        with self.lock:
            self.placed_khz = lnb_khz
            self.channels.clear()
            self.start()

    def decimation(self, sr):
        need = max(2.0e6, 1.35 * 1.35 * sr * 1000.0)
        return max(d for d in (1, 2, 4) if self.FS / d >= need)

    def set(self, n, offset_hz, sr):
        with self.lock:
            self.channels[n] = (offset_hz, sr)
            self._write()

    def clear(self, n):
        with self.lock:
            self.channels.pop(n, None)
            self._write()

    def _write(self):
        lines = []
        for n, (off, sr) in sorted(self.channels.items()):
            d = self.decimation(sr)
            # The finder knows the frequency to a few kHz, so the filter can be tight: the
            # neighbours (250 kHz spacing) stay out of the receiver.
            edge = min(0.5 * 1.35 * sr * 1000 + 15e3, 0.4 * self.FS / d)
            lines.append("%d %.0f %d %.0f %.0f\n" % (n, off, d, edge, 100e3 if sr <= 333 else 0.4 * sr * 1000))
        with open(self.cfg + ".new", "w") as f:
            f.writelines(lines)
        os.replace(self.cfg + ".new", self.cfg)


# -------------------------------------------------------------------- video for browsers

def render_node(drm="/sys/class/drm"):
    """The graphics chip for the video: the Intel one, in a laptop that has two; otherwise the first."""
    nodes = sorted(n for n in (os.listdir(drm) if os.path.isdir(drm) else []) if n.startswith("renderD"))
    for n in nodes:
        try:
            with open(os.path.join(drm, n, "device", "vendor")) as f:
                if f.read().strip() == "0x8086":
                    return "/dev/dri/" + n
        except OSError:
            pass
    return "/dev/dri/" + (nodes[0] if nodes else "renderD128")


RENDER = render_node()


class Encoders:
    """Which H.264 encoder this PC has: tried once with a second of test picture."""
    def __init__(self, want):
        self.name, self.why = "x264", ""
        for name in (["vaapi", "nvenc", "x264"] if want == "auto" else [want]):
            if self._works(name):
                self.name = name
                break
        else:
            sys.exit("ffmpeg cannot make H.264 video here with encoder '%s'" % want)
        self.gpu = self.name == "vaapi" and self._gpu_works()
        decs = subprocess.run(["ffmpeg", "-v", "quiet", "-decoders"], capture_output=True, text=True).stdout
        self.av1_decoder = ["-c:v", "libdav1d"] if " libdav1d " in decs else []
        self.no_decoder = {c for c, d in (("H.266", " vvc "), ("AV1", "av1"), ("H.265", " hevc ")) if d not in decs}

    @staticmethod
    def device(name):
        return ["-vaapi_device", RENDER] if name == "vaapi" else []

    @staticmethod
    def upload(name):
        return ",format=nv12,hwupload" if name == "vaapi" else ",format=yuv420p"

    @staticmethod
    def codec(name, i, kbps):
        v = ":v:%d" % i
        rate = ["-b" + v, "%dk" % kbps, "-maxrate" + v, "%dk" % (kbps * 5 // 4), "-bufsize" + v, "%dk" % (kbps * 2)]
        return {"vaapi": ["-c" + v, "h264_vaapi", "-bf" + v, "0"],
                "nvenc": ["-c" + v, "h264_nvenc", "-preset" + v, "p3", "-forced-idr" + v, "1", "-bf" + v, "0"],
                "x264": ["-c" + v, "libx264", "-preset" + v, "veryfast", "-bf" + v, "0"]}[name] + rate

    # The whole way on the graphics chip: decoding, resizing and encoding, the pictures never leave it.
    # (Resizing in software takes more of a small processor than everything else about the video.)
    HW_DECODES = ("H.264", "H.265", "MPEG-2")

    @staticmethod
    def gpu_input(decode):
        d = ["-init_hw_device", "vaapi=va:" + RENDER, "-filter_hw_device", "va"]
        return d + (["-hwaccel", "vaapi", "-hwaccel_device", "va", "-hwaccel_output_format", "vaapi",
                     "-extra_hw_frames", "24"] if decode else [])

    @staticmethod
    def graph(gpu, name, fps):
        size = "w='trunc(oh*dar/2)*2':h='trunc(min(%d,ih)/2)*2'"
        if gpu:
            first = "format=nv12|vaapi,hwupload,deinterlace_vaapi=auto=1,fps=%g,split=2" % fps
            each = "scale_vaapi=" + size + ":format=nv12,setsar=1"
        else:
            first = "yadif=deint=interlaced,fps=%g,split=2" % fps
            each = "scale=" + size + ",setsar=1" + Encoders.upload(name)
        return "[0:v:0]" + first + "[a][b];[a]" + each % 720 + "[hd];[b]" + each % 360 + "[eco]"

    def _gpu_works(self):
        """Two seconds of a real stream through it, as a station's picture goes."""
        made = subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=25:d=2", "-pix_fmt", "yuv420p",
                               "-c:v", "libx264", "-preset", "ultrafast", "-f", "mpegts", "-"], capture_output=True, timeout=60)
        cmd = (["ffmpeg", "-v", "error"] + self.gpu_input(True) + ["-f", "mpegts", "-i", "pipe:0", "-filter_complex",
               self.graph(True, self.name, 25), "-map", "[hd]", "-map", "[eco]"] + self.codec(self.name, 0, 1500) +
               self.codec(self.name, 1, 400) + ["-f", "mpegts", "-"])
        try:
            got = subprocess.run(cmd, input=made.stdout, capture_output=True, timeout=30)
        except subprocess.TimeoutExpired:
            log("The graphics chip only encodes: the test of the rest took too long")
            return False
        if got.returncode == 0 and len(got.stdout) > 20000:
            return True
        log("The graphics chip only encodes: " + " | ".join(got.stderr.decode("utf-8", "replace").strip().splitlines()[:3]))
        return False

    def _works(self, name):
        cmd = (["ffmpeg", "-v", "error"] + self.device(name) +
               ["-f", "lavfi", "-i", "testsrc=s=640x360:d=1", "-vf", "null" + self.upload(name)] +
               self.codec(name, 0, 500) + ["-f", "null", "-"])
        try:
            for again in (True, False):                    # twice: the graphics chip may still be busy after a restart
                got = subprocess.run(cmd, capture_output=True, timeout=20)
                if got.returncode == 0:
                    return True
                if name == "vaapi":
                    self.why = " | ".join(got.stderr.decode("utf-8", "replace").strip().splitlines()[:3])
                    if again and os.path.exists(RENDER):
                        time.sleep(3)
                        continue
                return False
        except FileNotFoundError:
            sys.exit("ffmpeg not found: sudo apt install ffmpeg")
        except subprocess.TimeoutExpired:
            return False


class Video:
    """One station's TS -> HD and ECO HLS pictures in its own folder. The TS is never held up:
    if ffmpeg falls behind, packets are dropped here."""
    serial = int(time.time())

    def __init__(self, work, enc, conf, audio, label, fps, codec="", gpu=False, pids=(None, None, "")):
        Video.serial += 1
        self.sid = "%d" % Video.serial                     # new for every start: never an old cached file
        self.dir = os.path.join(work, "live", self.sid)
        os.makedirs(self.dir)
        self.label = label
        self.gpu = gpu
        # ffmpeg does not find AV1 in a transport stream: it gets it as Matroska, with a clean clock already.
        self.av1 = av1ts.Av1ToMkv(*pids, 90000 / fps) if codec == "AV1" else None
        source = (enc.av1_decoder + ["-fflags", "+genpts", "-f", "matroska"] if self.av1 else
                  ["-dts_delta_threshold", "1", "-fflags", "+genpts+discardcorrupt", "-err_detect", "ignore_err", "-analyzeduration", "3000000",
                   "-probesize", "1500000", "-f", "mpegts"])
        cmd = (["ffmpeg", "-hide_banner", "-loglevel", "fatal", "-nostats"] + (enc.gpu_input(codec in enc.HW_DECODES) if gpu else enc.device(enc.name)) +
               # A glitch in the signal makes its clock leap: anything over a second is taken out again, and
               # the frames are laid out evenly, or the browser skips and stalls after every glitch.
               source + ["-i", "pipe:0", "-filter_complex",
                enc.graph(gpu, enc.name, fps),
                "-map", "[hd]"] + (["-map", "0:a:0"] if audio else []) +
               ["-map", "[eco]"] + (["-map", "0:a:0"] if audio else []) +
               enc.codec(enc.name, 0, conf["hd_kbps"]) + enc.codec(enc.name, 1, conf["eco_kbps"]) +
               ["-force_key_frames", "expr:gte(t,n_forced*1)", "-g", "250"] +
               (["-c:a", "aac", "-ac", "2", "-ar", "48000", "-b:a:0", "96k", "-b:a:1", "64k",
                 "-af", "aresample=async=1000"] if audio else []) +
               ["-max_muxing_queue_size", "1024", "-f", "hls", "-hls_time", "1", "-hls_list_size", "14",
                "-hls_delete_threshold", "24",                       # kept a while longer: for the clips
                "-hls_flags", "delete_segments+independent_segments+omit_endlist+temp_file",
                "-hls_segment_filename", os.path.join(self.dir, "%v_%d.ts"), "-master_pl_name", "master.m3u8",
                "-var_stream_map", "v:0,a:0,name:hd v:1,a:1,name:eco" if audio else "v:0,name:hd v:1,name:eco",
                os.path.join(self.dir, "%v.m3u8")])
        self.p = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL,
                                  preexec_fn=lambda: os.nice(12))
        self.q = queue.Queue(400)
        self.started = time.time()
        threading.Thread(target=self._pump, daemon=True).start()

    def feed(self, data):
        try:
            self.q.put_nowait(data)
        except queue.Full:
            pass

    def _pump(self):
        while True:
            d = self.q.get()
            if d is None:
                break
            try:
                self.p.stdin.write(self.av1.feed(d) if self.av1 else d)
            except (BrokenPipeError, ValueError, OSError):
                break
        try:
            self.p.stdin.close()
        except OSError:
            pass

    def ready(self):
        """Four segments of the slower picture are there: a player can start."""
        try:
            with open(os.path.join(self.dir, "eco.m3u8")) as f:
                return f.read().count("#EXTINF") >= 4 and os.path.exists(os.path.join(self.dir, "master.m3u8"))
        except OSError:
            return False

    def ended(self):
        return self.p.poll() is not None

    def stop(self):
        # Emptied first, so the end mark always fits.
        while True:
            try:
                self.q.put_nowait(None)
                break
            except queue.Full:
                try:
                    self.q.get_nowait()
                except queue.Empty:
                    pass
        end(self.p)
        shutil.rmtree(self.dir, ignore_errors=True)


# -------------------------------------------------------------------- one receiver

STATUS = re.compile(rb"STATUS state=(\d) mer=(-?[\d.]+) snr=\S+ std=(\d) modcod=(-?\d+) mod=(\S*) cr=(\S*) "
                    rb"frame=(\d) pilots=(\d) sr=(\S+) cfo=(-?[\d.]+)")


class Receiver:
    LOCK_S = 14                          # no picture data after this long: another symbol rate

    def __init__(self, n, mon):
        self.n, self.mon = n, mon
        self.name = "RX " + "ABCDEFGH"[n]
        self.track = None
        self.lock = threading.Lock()
        self.p = self.video = None
        self.info = TsInfo()

    def tune(self, track):
        self.track = track
        track.rx = self
        order = finder.rate_order(track.width)
        if track.sr:                                       # known from before: first, but it may have changed since
            order = [track.sr] + [r for r in order if r != track.sr]
        # The likeliest rate gets a second go: a station just coming up may miss the first.
        # 25, 33 and 35 kS are close together: all three.
        self.rates = order[:3] if track.width < 45 else order[:2] if track.width < 80 else [order[0], order[1], order[0], order[2]]
        self.no_audio = self.no_gpu = False
        self.shot, self.shot_of = None, None               # a few seconds of it, for a still
        self.sample = None                                 # its stream is being recorded, for finding out what is wrong
        self.sampled = False
        self.failed = 0                                    # pictures that never came, one after another
        self.failed_at = 0
        self.rate_i = 0
        self.had_picture = False
        self._begin()

    def _begin(self):
        m, t = self.mon, self.track
        self.sr = self.rates[self.rate_i]
        self.mhz = t.mhz
        self.mer = collections.deque(maxlen=5)
        self.modcod = self.mod = ""
        self.margin = None
        self.sr_seen = self.sr
        self.picture_at = 0
        self.past, self.past_at = bytearray(), collections.deque()
        self.right = self.wrong = False                    # its carrier: where the station is, or a neighbour's
        self.info = TsInfo()
        self.t0, self.last_ts = time.time(), 0.0
        log("%s: %.3f MHz, %d kS" % (self.name, t.mhz, self.sr))
        cap = m.cap
        fs = cap.FS / cap.decimation(self.sr)
        fd = os.open(cap.fifo % self.n, os.O_RDWR | os.O_NONBLOCK)
        try:                                               # anything left from the last station
            while os.read(fd, 1 << 20):
                pass
        except BlockingIOError:
            pass
        os.set_blocking(fd, True)
        self.offset = m.offset_hz(t.mhz)
        cap.set(self.n, self.offset, self.sr)
        self.p = subprocess.Popen([tool("s2rx"), "-f", "%.0f" % fs, "--sr", str(self.sr * 1000)], stdin=fd,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, bufsize=0,
                                  preexec_fn=lambda: os.nice(6))
        os.close(fd)
        threading.Thread(target=self._read_ts, args=(self.p,), daemon=True).start()
        threading.Thread(target=self._read_status, args=(self.p,), daemon=True).start()

    def _halt(self):
        p, self.p = self.p, None
        if p:
            p.kill()
            p.wait()
        self._stop_video()

    def _stop_video(self):
        with self.lock:
            v, self.video = self.video, None
        if v:
            a = v.av1
            if a:
                log("%s: AV1: %d pictures in %d s, %.2f/s as sent, %d pieces damaged, %d clock leaps, %d without a time" % (
                    self.name, a.frames, time.time() - v.started, 90000 / a.step, a.dropped, a.leaps, a.untimed))
            v.stop()

    def _save_sample(self):
        """A few seconds of the station's stream as received, in samples/: the newest eight are kept."""
        data, self.sample = self.sample, None
        if not data:
            return
        folder = os.path.join(CONF_DIR, "samples")
        call = re.sub(r"[^A-Za-z0-9]", "_", self.info.service or "station")[:16]
        path = os.path.join(folder, "%s_%s_%s.ts" % (time.strftime("%m%d-%H%M%S"), call, re.sub(r"\W", "", self.info.video)))
        try:
            os.makedirs(folder, exist_ok=True)
            with open(path, "wb") as f:
                f.write(data)
            for old in sorted(n for n in os.listdir(folder) if n.endswith(".ts"))[:-8]:
                os.unlink(os.path.join(folder, old))
            log("%s: %d kB of this station kept in %s" % (self.name, len(data) // 1000, path))
        except OSError as e:
            log("%s: no recording: %s" % (self.name, e))

    def note(self, s, now):
        """For the list of stations seen: its readings, and now and then a still."""
        book = self.mon.seen
        if self.shot is not None and (now - self.shot_at > (24 if self.sr <= 66 else 11) or len(self.shot) > 8000000):
            ts, self.shot = bytes(self.shot), None
            if self.info.video_pid and self.info.video not in self.mon.enc.no_decoder:
                book.still(self.shot_of, ts, self.info.video, (self.info.video_pid, self.info.audio_pid), self.info.audio)
        if book.note(self.n, s, now) and self.shot is None:
            self.shot_of, self.shot_at, self.shot = book.asked(self.n, now), now, bytearray()

    def release(self, why):
        self.shot = None
        self._save_sample()
        self._halt()
        self.mon.cap.clear(self.n)
        log("%s: free (%s)" % (self.name, why))
        self.track.rx = None
        self.track = None

    def _read_ts(self, p):
        rest = b""
        while True:
            d = p.stdout.read(65536)
            if not d:
                return
            d = rest + d
            k = len(d) // 188 * 188
            d, rest = d[:k], d[k:]
            if not d or p is not self.p or self.wrong:
                continue
            self.last_ts = time.time()
            self.info.feed(d)
            if self.sr <= 66:                              # its next whole picture may be 10 s away: keep the last one
                self.past += d
                now = time.time()
                self.past_at.append((now, len(d)))
                while self.past_at and now - self.past_at[0][0] > 22:
                    del self.past[:self.past_at.popleft()[1]]
            with self.lock:
                if self.video:
                    self.video.feed(d)
            if self.sample is not None:
                self.sample += d
            if self.shot is not None:
                self.shot += d

    def _read_status(self, p):
        for line in iter(p.stderr.readline, b""):
            g = STATUS.search(line)
            if not g or p is not self.p:
                continue
            state, mer, std, mc, cfo = int(g[1]), float(g[2]), int(g[3]), int(g[4]), float(g[10])
            if state < 1:
                continue
            if state == 2:
                self.wrong = abs(cfo) > max(20e3, 0.2 * self.sr * 1000)
                self.right = self.right or not self.wrong
            if self.wrong:
                continue
            if state == 2:
                self.mer.append(mer)
                # The decoder's own carrier reading: closer than the spectrum can tell.
                self.mhz = self.mon.mhz_at(self.offset + cfo)
                try:
                    self.sr_seen = int(round(float(g[9]) / 1000))
                except ValueError:
                    pass
                if std != 1 and 1 <= mc <= 28:
                    self.modcod = MODCODS[mc]
                    self.margin = mer - IDEAL[mc]        # as DATV-OT shows it for a PicoTuner
                else:
                    self.modcod = ("DVB-S " if std == 1 else "") + (g[5] + b" " + g[6]).decode("ascii", "replace")

    def patience(self):
        """Seconds to wait for a picture. The narrowest stations send a whole one every 10 s only, bit by bit."""
        return 25 if self.sr > 66 else 60

    # called once a second by the monitor
    def searching(self):
        """Tuned and nothing coming out: the time a receiver needs most of the processor."""
        return self.track is not None and time.time() - self.last_ts > 3

    def tick(self, now, viewers):
        t = self.track
        ts_age = now - self.last_ts if self.last_ts else None
        if self.right and self.last_ts and not self.had_picture and self.info.known():
            self.had_picture = True
            t.tries, t.sr = 0, self.sr
            self.mon.remember(self.mhz, self.sr)
            log("%s: %s on %.3f MHz, %d kS %s, %s" % (self.name, self.info.service or "station", self.mhz, self.sr,
                                                     self.modcod, self.info.video or "no picture; it carries" + self.info.streams))
        if self.info.service.upper().startswith("A71A"):   # the beacon, never shown
            t.retry_at = now + 600
            return self.release("the beacon")
        off_air = now - t.last > 10 and (ts_age is None or ts_age > 10)
        if off_air:
            return self.release("off air")
        if ts_age is None and now - self.t0 > (self.LOCK_S if self.sr > 66 else 2 * self.LOCK_S) and now - t.last < 2:
            if self.rate_i + 1 < len(self.rates):
                self._halt()
                self.rate_i += 1
                return self._begin()
            t.tries += 1
            t.sr = None
            strong = t.width >= 80 and t.level > 4             # clearly a station: do not leave it for long
            t.failed = t.level
            t.retry_at = now + min(120 if strong else 600, (10 if strong else 60) * 2 ** (t.tries - 1))
            return self.release("nothing decodes there, trying again in %d s" % (t.retry_at - now))
        if ts_age is not None and ts_age > 12 and now - t.last < 2:
            # Still on the air: it changed mode, or a long fade the receiver did not get over. It goes
            # back in the queue, so that after a fade on all of them only a few search at a time.
            t.sr = None if t.sr != self.sr or now - self.t0 < 40 else t.sr
            t.retry_at = now + 1
            return self.release("lost it")

        # The LNB drifts over the day: move the channel before the station leaves its filter.
        off = self.mon.offset_hz(t.mhz)
        if ts_age is not None and now - t.last < 2 and abs(off - self.offset) > 10e3:
            self.offset = off
            self.mon.cap.set(self.n, off, self.sr)

        if self.sample is not None and (len(self.sample) > 3000000 or now - self.sample_at > 20):
            self._save_sample()
        # Video only while somebody watches; and again if ffmpeg gave up (the picture changed).
        v = self.video
        want = viewers and self.had_picture and self.info.video and self.info.video not in self.mon.enc.no_decoder
        if v and v.gpu and ((v.ended() and now - v.started < 12) or (now - v.started > self.patience() and not v.ready())):
            self.no_gpu = True                             # this station's stream is not for the chip: as before then
            log("%s: the graphics chip does not take this picture; the processor decodes it" % self.name)
        elif v and v.ended() and now - v.started < 12 and self.info.audio:
            self.no_audio = True                           # announced, but there is none: do without
        if v and (not want or v.ended() or v.label != self.info.layout()
                  or (now - v.started > self.patience() and not v.ready())):
            if want:
                if not v.ready():
                    self.failed, self.failed_at = self.failed + 1, now
                if self.failed < 4:
                    log("%s: starting the video again" % self.name)
                elif self.failed == 4:
                    log("%s: its picture does not decode; trying once a minute. It carries%s" % (self.name, self.info.streams))
                if not self.sampled:
                    self.sampled, self.sample, self.sample_at = True, bytearray(), now
            self._stop_video()
            v = None
        if self.had_picture and not self.picture_at:
            self.picture_at = now
        # A few seconds of pictures tell the frame rate: a wrong one makes it judder all the time.
        timed = len(self.info.pts) >= 40 or now - self.picture_at > 4
        if v and v.ready():
            self.failed = 0
            if self.info.video == "AV1" and not self.sampled:
                self.sampled, self.sample, self.sample_at = True, bytearray(), now
        if self.failed >= 4 and now - self.failed_at < 60:
            want = False
        if want and not v and timed and ts_age is not None and ts_age < 2:
            v = Video(self.mon.work, self.mon.enc, self.mon.conf, bool(self.info.audio) and not self.no_audio, self.info.layout(),
                      self.info.fps(), self.info.video, self.mon.enc.gpu and not self.no_gpu,
                      (self.info.video_pid, self.info.audio_pid, "" if self.no_audio else self.info.audio))
            with self.lock:
                past = bytes(self.past)
                for i in range(0, len(past), 188 * 100):
                    v.feed(past[i:i + 188 * 100])
                self.video = v
            log("%s: %s picture at %g frames/s" % (self.name, self.info.video, self.info.fps()))

    def state(self, now):
        """What the page shows, or None while there is no picture to show ("live stations only")."""
        if not self.track or not self.had_picture:
            return None
        if not self.info.video and now - self.t0 < 20:
            return None                                    # no picture found yet: give it time
        v = self.video
        ready = bool(v and v.ready())
        note = ""
        if self.info.video in self.mon.enc.no_decoder:
            note = "%s picture: this monitor cannot show it" % self.info.video
        elif not self.info.video:
            note = "No picture in this transmission"
        elif self.failed >= 2 and not ready:
            note = "The picture does not decode"
        mer = sum(self.mer) / len(self.mer) if self.mer else None
        # The last second, for those who turn a dish by it: the usual reading is steadier, and later.
        quick = list(self.mer)[-2:]
        return {"rx": self.n, "quick": round(sum(quick) / len(quick), 1) if quick else None, "call": self.info.service, "provider": self.info.provider, "mhz": round(self.mhz, 3),
                "sr": self.sr_seen, "modcod": self.modcod, "mer": None if mer is None else round(mer, 1),
                "margin": None if self.margin is None else round(self.margin, 1), "video": self.info.video,
                "audio": self.info.audio, "fading": now - self.last_ts > 2,
                "live": v.sid if ready else None, "note": note, "text": self.info.text()}


# -------------------------------------------------------------------- the monitor

WEAK_DB = 5.5                                              # over the noise on the spectrum: an MER of about 4.5 dB


class BandNoise:
    """The shape of the empty band, learned slowly, so that the page can draw it as a flat line. The
    transponder's own noise is what the dish hears between the stations, and it is not level: it rises
    a few dB just inside the transponder's upper edge, enough to be taken for a station."""
    GRID = np.arange(finder.LIVE_LO, finder.LIVE_HI, 0.015)
    STEP, SETTLED, SAVE_S = 0.5, 1200, 600                 # s between frames; frames in the average; s between saves

    def __init__(self, path):
        self.path, self.saved = path, time.time()
        self.db, self.n = np.zeros(len(self.GRID)), np.zeros(len(self.GRID))
        old = load_json(path, {}) if path else {}
        if len(old.get("db", [])) == len(self.GRID):
            self.db, self.n = np.array(old["db"], float), np.full(len(self.GRID), 120.0)

    def learn(self, mhz, lev, busy):
        """lev: dB over the noise floor at mhz; busy: [(MHz, kHz wide)] of the stations, left out."""
        now = np.interp(self.GRID, mhz, lev)
        free = np.ones(len(self.GRID), bool)
        for f, w in busy:
            free &= abs(self.GRID - f) * 1000 > 0.8 * w + 40
        near = np.pad(now, 5, mode="edge")                 # a median 165 kHz wide: a thin carrier stays visible
        now = np.median(np.lib.stride_tricks.sliding_window_view(near, 11), axis=1)
        free &= now < 5                                    # no hump is that high: something is there
        self.n[free] = np.minimum(self.n[free] + 1, self.SETTLED)
        self.db[free] += (np.clip(now[free], -2, 5) - self.db[free]) / self.n[free]
        if self.path and time.time() - self.saved > self.SAVE_S and np.mean(self.n > 60) > 0.6:
            self.saved = time.time()
            save_json(self.path, {"db": [round(float(v), 2) for v in self.at(self.GRID)]})

    def at(self, mhz):
        known = self.n > 20                                # 10 s seen empty; the rest from its neighbours
        if np.count_nonzero(known) < 20:
            return np.zeros(len(mhz))
        return np.interp(mhz, self.GRID[known], self.db[known])


RSP = {1: "RSP1", 2: "RSP2", 3: "RSPduo", 4: "RSPdx", 6: "RSP1B", 7: "RSPdx-R2", 255: "RSP1A"}


def this_pc():
    """This PC in a few words: "Lenovo V330-15IKB, i7-8550U, 8 GB, Ubuntu 26.10"."""
    def first(path, pattern="(.*)"):
        try:
            with open(path) as f:
                g = re.search(pattern, f.read())
                return g[1].strip() if g else ""
        except OSError:
            return ""
    dmi = "/sys/class/dmi/id/"
    maker = first(dmi + "sys_vendor").split(" ")[0].rstrip(",").capitalize().replace("Hp", "HP")
    # Lenovo has the name people know under "version"; "product name" is a number such as 81AX.
    model = first(dmi + ("product_version" if maker == "Lenovo" else "product_name"))
    if not model or re.search(r"(?i)to be filled|default string|system product|not specified|virtual|bochs|none", model + maker):
        model = ""
    elif maker and not model.upper().startswith(maker.upper()):
        model = maker + " " + model
    cpu = first("/proc/cpuinfo", r"model name\s*: (.*)")
    g = re.search(r"\b(i\d-\w+|N\d{2,3}|Ryzen \d(?: PRO)? \w+|Ultra \d \w+)", cpu)
    cpu = g[1] if g else re.sub(r"\((R|TM)\)|CPU|Processor|@.*", "", cpu)
    kb = int(first("/proc/meminfo", r"MemTotal:\s*(\d+)") or 0)
    gb = next((n for n in (2, 4, 8, 12, 16, 24, 32, 48, 64, 128) if kb / 1048576 <= n), 0)
    system = re.sub(r" LTS.*", "", first("/etc/os-release", r'PRETTY_NAME="?([^"\n]*)'))
    return ", ".join(" ".join(x.split()) for x in (model, cpu, "%d GB" % gb if gb else "", system) if x)


class Monitor:
    def __init__(self, conf, file, work, lnb):
        self.conf, self.work = conf, work
        self.closing = False
        self.saved = os.path.join(CONF_DIR, "lnb.json")
        self.lnb_khz = lnb if lnb is not None else float(load_json(self.saved, {}).get("lnb_error_khz", 0.0))
        if abs(self.lnb_khz) > MAX_LNB_KHZ:
            self.lnb_khz = 0.0
        self.band = BandNoise(None if file else os.path.join(CONF_DIR, "bandnoise.json"))
        self.shape = None                                  # the SDR's own passband, dB (setup.sh calibrate)
        if not file:
            r = load_json(os.path.join(CONF_DIR, "passband.json"), None)
            if r and r.get("fs") == Capture.FS:
                self.shape = np.array(r["db"])
            else:
                log("The SDR's passband has not been measured: run ./setup.sh calibrate once")
        self.enc = Encoders(conf["encoder"])
        log("Video encoder: %s%s%s" % (self.enc.name, " (decodes and resizes too)" if self.enc.gpu else "", "" if not self.enc.no_decoder else
                                     "; this ffmpeg cannot show " + ", ".join(sorted(self.enc.no_decoder))))
        if self.enc.name == "x264" and self.enc.why:
            log("The graphics chip cannot make the video, so the processor does (heavy): " + self.enc.why)
        os.makedirs(os.path.join(work, "live"))
        self.cap = Capture(conf, file, work, self.lnb_khz, self.shape)
        self.rx = [Receiver(n, self) for n in range(max(1, min(MAX_RX, int(conf["receivers"]))))]
        self.searchers = max(1, (os.cpu_count() or 2) // 2)
        self.tracks = []
        self.avg = None
        self.beacon = collections.deque(maxlen=5)
        self.beacon_ok = False
        self.beacon_at = time.time()                       # last seen
        self.beacon_db = None                              # its height, to compare the stations with
        self.fall, self.fall_sum, self.fall_n, self.fall_at = collections.deque(maxlen=100), 0.0, 0, 0.0
        self.listeners = 0
        self.started = time.time()
        self.cond = threading.Condition()
        self.seq, self.spec_msg = 0, ""
        self.viewers = 0
        self.last_viewer = 0.0
        self.state_msg = json.dumps({"stations": []})
        self.pc = this_pc()
        self.seen = None
        if conf["seen_days"] > 0:
            try:                                           # a recording played for a test leaves nothing behind
                self.seen = seen.Seen(os.path.join(work if file else CONF_DIR, "seen"), conf["seen_days"], conf["seen_ignore"])
            except (OSError, sqlite3.Error) as e:
                log("No list of the stations seen: %s" % e)
        self.last_spec = self.shown_at = 0.0
        self.known = []
        self.reported = time.time() - 30
        threading.Thread(target=self._guard, args=(self._spectrum_loop,), daemon=True).start()
        self.control = threading.Thread(target=self._guard, args=(self._control_loop,), daemon=True)
        self.control.start()

    def _guard(self, loop):
        """An unexpected error is logged and the loop goes on: this runs for months unattended."""
        import traceback
        while not self.closing:
            try:
                loop()
            except Exception:
                if self.closing:
                    return
                traceback.print_exc()
                time.sleep(1)

    def f0(self, n):
        """Downlink MHz of spectrum bin 0 (n bins), corrected for the LNB."""
        return HOME_MHZ + (self.placed() - self.lnb_khz) / 1000.0 - self.cap.FS / 2e6

    def placed(self):
        # A recording cannot be re-centred: its middle is always HOME_MHZ on an exact LNB.
        return 0.0 if self.cap.file else self.cap.placed_khz

    def offset_hz(self, mhz):
        return (mhz - HOME_MHZ) * 1e6 + (self.lnb_khz - self.placed()) * 1e3

    def mhz_at(self, offset_hz):
        return HOME_MHZ + offset_hz / 1e6 + (self.placed() - self.lnb_khz) / 1e3

    def _spectrum_loop(self):
        seen = 0
        while True:
            time.sleep(0.05)
            try:
                st = os.stat(self.cap.spec)
                if st.st_mtime_ns == seen:
                    continue
                seen = st.st_mtime_ns
                db = np.fromfile(self.cap.spec, np.float32).astype(float)
            except OSError:
                continue
            if len(db) < 256 or not np.all(np.isfinite(db)):
                continue
            self.last_spec = time.time()
            self.cap.problem = ""
            if self.shape is not None:
                n, m = len(db), len(self.shape)
                db = db - np.interp((np.arange(n) + 0.5) / n, (np.arange(m) + 0.5) / m, self.shape)
            p = 10 ** (db / 10)
            self.avg = p if self.avg is None or len(self.avg) != len(p) else self.avg + 0.18 * (p - self.avg)
            self._publish_spectrum()

    def _publish_spectrum(self):
        """The band beside the beacon for the page, twice a second: averaged, a point every 15 kHz, as
        bytes: 0 = 5 dB under the noise, 255 = 25 dB over it. Little to send, and a calm line."""
        if time.time() - self.shown_at < 0.48:
            return
        self.shown_at = time.time()
        p = self.avg
        n = len(p)
        bin_khz = self.cap.FS / n / 1000
        f0 = self.f0(n)
        floor = finder.noise_floor(self.avg, bin_khz, int((finder.LIVE_HI - 0.1 - f0) * 1000 / bin_khz))
        a = int((finder.LIVE_LO - f0) * 1000 / bin_khz)
        b = min(n - 1, int((finder.LIVE_HI - f0) * 1000 / bin_khz))
        lev = finder.smooth(10 * np.log10(p + 1e-12) - floor, 5)[a:b]
        mhz = f0 + np.arange(a, b) * bin_khz / 1000
        if self.beacon_ok or time.time() - self.started > 30:
            self.band.learn(mhz, lev, [(t.mhz, t.width) for t in list(self.tracks) if not t.doubtful()])
        lev = lev - self.band.at(mhz)
        self._waterfall(mhz, lev)
        lev = lev[: len(lev) // 3 * 3].reshape(-1, 3).mean(1)
        out = np.clip((lev + 5) * 8.5, 0, 255).astype(np.uint8)
        msg = json.dumps({"lo": round(f0 + a * bin_khz / 1000, 4), "hi": round(f0 + b * bin_khz / 1000, 4),
                          "d": base64.b64encode(out.tobytes()).decode()})
        with self.cond:
            self.spec_msg = msg
            self.seq += 1
            self.cond.notify_all()

    FALL_S, FALL_N = 6, 480                                # a line this often; points across the band

    def _waterfall(self, mhz, lev):
        """The last ten minutes, for a page that has just been opened."""
        now = time.time()
        row = np.interp(np.linspace(finder.LIVE_LO, finder.LIVE_HI, self.FALL_N), mhz, finder.smooth(lev, 3))
        self.fall_sum, self.fall_n = self.fall_sum + row, self.fall_n + 1
        if now - self.fall_at >= self.FALL_S:
            row = np.clip((self.fall_sum / self.fall_n + 5) * 8.5, 0, 255).astype(np.uint8).tobytes()
            if self.fall_at and now - self.fall_at > 3 * self.FALL_S:       # the SDR was away: an empty stretch
                self.fall.extend([bytes(self.FALL_N)] * min(100, int((now - self.fall_at) / self.FALL_S) - 1))
            self.fall.append(row)
            self.fall_sum, self.fall_n, self.fall_at = 0.0, 0, now

    def waterfall(self):
        rows = list(self.fall)
        return {"step": self.FALL_S, "n": self.FALL_N, "lo": finder.LIVE_LO, "hi": finder.LIVE_HI,
                "rows": base64.b64encode(b"".join(rows)).decode()}

    def health(self):
        """What is wrong, in a few words, or "": asked once a minute by the relay, which can send a message."""
        now = time.time()
        if now - self.started < 60:
            return ""
        if now - self.last_spec > 30:
            return self.cap.problem or "No signal from the SDR"
        if now - self.beacon_at > 900:
            return "The beacon has not been seen for %d minutes: the dish, the LNB or its cable" % ((now - self.beacon_at) / 60)
        return ""

    def _lnb(self):
        """Follow the LNB with the beacon's edge: five readings that agree move the correction."""
        n = len(self.avg)
        e = finder.beacon_error_khz(self.avg, self.f0(n), self.cap.FS / n / 1000)
        if e is None:
            self.beacon.clear()
            if time.time() - self.beacon_at > 30:
                self.beacon_db = None
            return
        self.beacon_at = time.time()
        if self.shape is not None or self.cap.file:
            b = finder.beacon_level(self.avg, self.f0(n), self.cap.FS / n / 1000)
            if b is not None:
                self.beacon_db = b if self.beacon_db is None else self.beacon_db + 0.1 * (b - self.beacon_db)
        self.beacon.append(e)
        if len(self.beacon) < 5 or max(self.beacon) - min(self.beacon) > 15:
            return
        self.beacon_ok = True
        e = sorted(self.beacon)[2]
        if abs(e) < 12 or abs(self.lnb_khz + e) > MAX_LNB_KHZ:
            return
        self.lnb_khz += e
        for t in self.tracks:
            t.mhz -= e / 1000.0                            # the same signals, better named
        self.beacon.clear()
        log("LNB error now %+.1f kHz (from the beacon)" % self.lnb_khz)
        if not self.cap.file:
            save_json(self.saved, {"lnb_error_khz": round(self.lnb_khz, 1)})
            if abs(self.lnb_khz - self.cap.placed_khz) > 150:
                for r in self.rx:
                    if r.track:
                        r.release("the SDR is moving")
                self.tracks, self.avg = [], None
                self.cap.recentre(self.lnb_khz)

    def _control_loop(self):
        while True:
            time.sleep(1.0)
            if self.closing:
                return
            now = time.time()
            if now - self.last_spec > 5:
                self.cap.problem = self.cap.problem or "No signal from the SDR"
                self._publish_state(now)
                if self.avg is not None:
                    for r in self.rx:
                        if r.track:
                            r.release("the SDR stopped")
                    self.tracks, self.avg = [], None
                continue
            if self.avg is None:
                continue
            self._lnb()
            if self.avg is None:
                continue
            n = len(self.avg)
            bin_khz = self.cap.FS / n / 1000
            # Over the band's own noise, so that its hump is no station, and one on the hump is measured rightly.
            flat = self.avg / 10 ** (np.maximum(0, self.band.at(self.f0(n) + np.arange(n) * bin_khz / 1000)) / 10)
            found = [s for s in finder.find_stations(flat, self.f0(n), bin_khz, finder.LIVE_LO, finder.LIVE_HI)
                     if not any(abs(s[0] - m) < 0.02 for m in self.conf["ignore_mhz"])]
            self.tracks = finder.follow(self.tracks, found, now)
            if self.viewers:
                self.last_viewer = now
            for r in self.rx:
                if r.track:
                    r.tick(now, now - self.last_viewer < 60)
            # Wait for the beacon to place the band before tuning (10 s if it cannot be seen).
            if self.beacon_ok or now - self.started > 10:
                self._assign(now)
            self._publish_state(now)
            self._report(now)

    def _report(self, now):
        """One line a minute for the log: what is on the band, and how the SDR's level is."""
        if now - self.reported < 60:
            return
        self.reported = now
        seen = []
        for t in sorted(self.tracks, key=lambda t: t.mhz):
            r = t.rx
            how = ("%s MER %.1f" % (r.info.service or "decoding", sum(r.mer) / len(r.mer)) if r and r.last_ts and r.mer
                   else "trying %d kS" % r.sr if r else "failed %d times" % t.tries if t.tries else "new")
            seen.append("%.2f (%d kS, %.0f dB): %s" % (t.mhz, finder.rate_order(t.width)[0], t.level, how))
        level = ""
        try:
            with open(self.cap.spec + ".clip") as f:
                total, at_max, top = (int(v) for v in f.read().split())
            level = "; SDR peak %.0f dBFS%s" % (20 * np.log10(max(1, top) / 32768),
                                                ", OVERLOADED: raise lna_state" if at_max > total / 5000 else "")
        except (OSError, ValueError):
            pass
        log("Band: %s; LNB %+.0f kHz%s%s" % (", ".join(seen) or "empty", self.lnb_khz,
                                            "" if self.beacon_ok else " (beacon not found)", level))

    def remember(self, mhz, sr):
        """The symbol rate that worked on a frequency, for half an hour: a station that goes off and
        comes back is then received at once."""
        now = time.time()
        self.known = [k for k in self.known if abs(k[0] - mhz) > 0.015 and now - k[2] < 1800] + [(mhz, sr, now)]

    def _recall(self, t):
        for mhz, sr, when in self.known:
            if abs(mhz - t.mhz) < 0.015 and time.time() - when < 1800 and 0.8 < t.width / sr < 1.25:
                return sr
        return None

    def _assign(self, now):
        # This PC falling behind spoils every station at once: take nothing new until it recovers, and
        # if that is not enough, give up on one that is only searching.
        behind = now - self.cap.lost_at < 6
        if behind and any(r.track and not r.searching() for r in self.rx):
            lost = [r for r in self.rx if r.searching()]
            if lost and now - self.cap.lost_since > 4:
                t = lost[-1].track
                t.retry_at = now + 30
                lost[-1].release("this PC is falling behind")
            return
        for t in self.tracks:
            if t.rx is None and t.sr is None and t.tries == 0:
                t.sr = self._recall(t)
            # Clearly stronger than when nothing decoded: worth another go at once.
            if t.rx is None and t.failed is not None and t.level > t.failed + 1:
                t.failed, t.retry_at = t.level, min(t.retry_at, now + 3)
        # A weak and very narrow one may be interference: it has to stay a while first.
        wait = lambda t: 2 if t.sr else 3 if t.width >= 80 else 4 if t.level > 5 else 15
        waiting = [t for t in self.tracks if t.rx is None and now - t.first >= wait(t)
                   and now >= t.retry_at and now - t.last < 2]
        # Known ones first, very narrow ones last, otherwise first come, first served; nobody is bumped.
        waiting.sort(key=lambda t: (t.sr is None, t.width < 80 and t.level < 5, t.tries, t.first))
        # Only so many may search at once, or a small PC falls behind and nothing locks.
        room = self.searchers - sum(r.searching() for r in self.rx)
        for r in self.rx:
            if waiting and r.track is None and room > 0:
                r.tune(waiting.pop(0))
                room -= 1

    def equipment(self):
        """What it is received with, for the bottom of the page."""
        c = self.conf
        if c["equipment"] is not None:
            return str(c["equipment"])
        return " · ".join(x for x in (str(c["antenna"]), self.cap.sdr, self.pc) if x)

    def _publish_state(self, now):
        shown = []
        for r in self.rx:
            s = r.state(now)
            if s:
                shown.append(s)
                # Its height on the spectrum against the beacon's: no station should stand higher.
                s["beacon"] = None if self.beacon_db is None else round(r.track.level - self.beacon_db, 1)
                if self.seen:
                    try:
                        r.note(s, now)
                    except sqlite3.Error as e:             # a full disk must not stop the monitor
                        log("The list of the stations seen stops: %s" % e)
                        self.seen = None
        if self.seen and not self.cap.problem:
            try:
                self.seen.count(len(shown), now)
            except sqlite3.Error:
                pass
        full = all(r.track for r in self.rx)
        marks = [{"mhz": round(t.mhz, 3), "sr": finder.rate_order(t.width)[0]}
                 for t in self.tracks if t.rx is None and full and now - t.first >= 3 and now >= t.retry_at]
        # Seen but not decoded yet: marked too, or it looks as if nobody noticed. Not what may be interference.
        busy = {r.track.id for r in self.rx if r.track and r.had_picture}
        tuning = [] if full else [
            {"mhz": round(t.mhz, 3), "sr": finder.rate_order(t.width)[0], "weak": t.tries > 0 and t.level < WEAK_DB} for t in self.tracks
            if t.id not in busy and (t.width >= 80 or t.level > 5) and now - t.first >= 2 and now - t.last < 4
            and (t.tries < 4 or (t.width >= 80 and t.level > 3))]
        self.state_msg = json.dumps({
            "equipment": self.equipment(), "stations": shown, "waiting": marks, "tuning": tuning, "viewers": self.viewers, "problem": self.cap.problem,
            "eco": self.viewers > self.conf["eco_above_viewers"], "receivers": len(self.rx)})

    def stop(self):
        # First of all, nothing may be started again: the SDR and the videos are seen to stop too, and
        # what is started now would be left running (systemd then waits 90 s for it).
        self.closing = self.cap.closing = True
        with self.cap.lock:                                # wait for a start that is under way
            pass
        self.cap.stop()
        self.control.join(5)
        for r in self.rx:
            if r.p:
                r.p.kill()
            if r.video:
                r.video.stop()
        if self.seen:
            try:
                self.seen.close()
            except sqlite3.Error:
                pass


CLIP_S = 30
CLIP = threading.Lock()                                    # one at a time


def clip(folder):
    """The last half minute of a station's HD picture as an MP4, or None. Nothing is encoded again."""
    if not CLIP.acquire(timeout=6):
        return None
    out = os.path.join(folder, "clip.mp4")
    try:
        n = sorted(int(f[3:-3]) for f in os.listdir(folder) if re.match(r"hd_\d+\.ts$", f))[-CLIP_S:]
        parts = []
        for i in n:
            try:
                with open(os.path.join(folder, "hd_%d.ts" % i), "rb") as f:
                    parts.append(f.read())
            except OSError:
                parts = []                                 # gone meanwhile: start after it
        if not parts:
            return None
        subprocess.run(["ffmpeg", "-v", "fatal", "-y", "-f", "mpegts", "-i", "pipe:0", "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy",
                        "-movflags", "+faststart", out], input=b"".join(parts), stdout=subprocess.DEVNULL, timeout=8)
        with open(out, "rb") as f:
            return f.read() or None
    except (OSError, subprocess.TimeoutExpired):
        return None
    finally:
        try:
            os.unlink(out)
        except OSError:
            pass
        CLIP.release()


# -------------------------------------------------------------------- the web server

MON = None
PAGES = {"/": ("index.html", "text/html; charset=utf-8"), "/hls.js": ("hls.light.min.js", "text/javascript"),
         "/icon.svg": ("icon.svg", "image/svg+xml"), "/sw.js": ("sw.js", "text/javascript")}
MEDIA = re.compile(r"^/live/(\d+)/(master\.m3u8|(?:hd|eco)\.m3u8|(?:hd|eco)_\d+\.ts)$")
SEEN = re.compile(r"^/seen(?:\.json|/([A-Z0-9-]{1,32})\.json|/(\d{1,9})(-l)?\.jpg)$")


class Web(BaseHTTPRequestHandler):
    """GET only, and only these paths: nothing here can tune, write or list anything."""
    protocol_version = "HTTP/1.1"
    server_version = "DATV-OT-web"
    sys_version = ""
    timeout = 30

    def log_message(self, *a):
        pass

    def _send(self, body, kind, cache):
        self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", cache)
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        try:
            self._get()
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            self.close_connection = True

    def _get(self):
        path = urlsplit(self.path).path
        if path in PAGES:
            name, kind = PAGES[path]
            with open(os.path.join(HERE, "web", name), "rb") as f:
                return self._send(f.read(), kind, "no-cache" if path == "/" else "max-age=3600")
        if path == "/about":
            c = MON.conf
            return self._send(json.dumps({"title": c["title"], "station": c["station"], "version": VERSION,
                                          "idle": c["idle_minutes"]}).encode(), "application/json", "no-cache")
        if path == "/events":
            return self._events()
        if path == "/fall.json":
            return self._send(json.dumps(MON.waterfall()).encode(), "application/json", "no-cache")
        if path == "/health":
            return self._send(json.dumps({"problem": MON.health()}).encode(), "application/json", "no-cache")
        if path == "/busy.json" and MON.seen:
            return self._send(json.dumps(MON.seen.busy()).encode(), "application/json", "no-cache")
        if path == "/activity.json" and MON.seen:
            return self._send(json.dumps(MON.seen.activity()).encode(), "application/json", "no-cache")
        m = re.match(r"^/clip/(\d{1,20})\.mp4$", path)
        if m:
            body = clip(os.path.join(MON.work, "live", m[1]))
            return self._send(body, "video/mp4", "no-store") if body else self.send_error(404)
        if path.startswith("/seen"):
            return self._seen(path)
        m = MEDIA.match(path)
        if m:
            try:
                with open(os.path.join(MON.work, "live", m[1], m[2]), "rb") as f:
                    body = f.read()
            except OSError:
                return self.send_error(404)
            lists = m[2].endswith(".m3u8")
            return self._send(body, "application/vnd.apple.mpegurl" if lists else "video/mp2t",
                              "no-cache" if lists else "public, max-age=60")
        self.send_error(404)

    def _seen(self, path):
        """Who was on: /seen.json, /seen/CALL.json, /seen/number.jpg, and number-l.jpg for the large one."""
        m, book = SEEN.match(path), MON.seen
        if not m or not book:
            return self.send_error(404)
        try:
            if m[2]:
                with open(book.still_path(m[2], bool(m[3])), "rb") as f:
                    return self._send(f.read(), "image/jpeg", "public, max-age=300")
            data = book.report(m[1]) if m[1] else book.recent()
        except (OSError, sqlite3.Error):
            return self.send_error(404)
        self._send(json.dumps(data).encode(), "application/json", "no-cache")

    def _events(self):
        # A page that only waits for alerts shows no picture: none is made for it.
        kind = "listeners" if urlsplit(self.path).query == "listen=1" else "viewers"
        with MON.cond:
            full = getattr(MON, kind) >= MON.conf["max_viewers"]
            if not full:
                setattr(MON, kind, getattr(MON, kind) + 1)
        self.close_connection = True
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Accel-Buffering", "no")
        self.end_headers()
        if full:
            self.wfile.write(b"event: full\ndata: {}\n\n")
            return
        try:
            seq, state, sent = 0, None, 0.0
            while True:
                with MON.cond:
                    MON.cond.wait_for(lambda: MON.seq != seq, 1.0)
                    new, seq, spec = MON.seq != seq, MON.seq, MON.spec_msg
                out = ""
                if MON.state_msg != state or time.time() - sent > 5:
                    state, sent = MON.state_msg, time.time()
                    out += "event: state\ndata: %s\n\n" % state
                if new and spec:
                    out += "event: spec\ndata: %s\n\n" % spec
                if out:
                    self.wfile.write(out.encode())
                    self.wfile.flush()
        finally:
            with MON.cond:
                setattr(MON, kind, getattr(MON, kind) - 1)


def main():
    global MON
    ap = argparse.ArgumentParser(description="DATV-OT web monitor: live QO-100 DATV stations in a browser")
    ap.add_argument("--file", help="a signed 16-bit I/Q recording at 10 MS/s centred on 10495 MHz, instead of the SDR")
    ap.add_argument("--port", type=int, help="web port (default: from the settings, 8080)")
    ap.add_argument("--lnb-error-khz", type=float, help="start from this LNB error (normally learned by itself)")
    ap.add_argument("--calibrate", action="store_true", help="measure the SDR's own passband, once (a minute)")
    ap.add_argument("--best-gain", action="store_true", help="find the SDR gain that receives best and save it")
    ap.add_argument("--forget", metavar="CALL", help="remove a station from the list of stations seen, for good")
    args = ap.parse_args()
    global HOME_MHZ
    if args.file:
        HOME_MHZ = FILE_MHZ

    path = os.path.join(CONF_DIR, "settings.json")
    conf = dict(DEFAULTS, **load_json(path, {}))
    if not os.path.exists(path):
        save_json(path, conf)
        log("Settings written to " + path)
    if args.forget:
        n = seen.forget(os.path.join(CONF_DIR, "seen"), args.forget)
        conf["seen_ignore"] = sorted(set(conf["seen_ignore"]) | {seen.slug(args.forget)})
        save_json(path, conf)
        return print("%s: %d entries removed, and none will be added after the next start:  systemctl --user restart datv-ot-web" % (args.forget, n))
    lnb = float(load_json(os.path.join(CONF_DIR, "lnb.json"), {}).get("lnb_error_khz", 0.0))
    if args.best_gain:
        return gain.run(conf, tool("soapy_rx.py"), lnb, path)
    if args.calibrate:
        return calibrate.run(conf, tool("soapy_rx.py"), (HOME_MHZ - conf["lnb_lo_mhz"]) * 1e6 + lnb * 1e3,
                             os.path.join(CONF_DIR, "passband.json"))
    # Video in memory: a disk would be written to around the clock.
    shm = "/dev/shm" if os.access("/dev/shm", os.W_OK) else None
    work = tempfile.mkdtemp(prefix="datv-ot-web-", dir=shm)

    def leave(*_):
        if MON:                                            # before anything else is seen to stop
            MON.closing = MON.cap.closing = True
        raise KeyboardInterrupt
    signal.signal(signal.SIGTERM, leave)
    try:
        port = args.port or conf["port"]
        try:
            server = ThreadingHTTPServer(("0.0.0.0", port), Web)
        except OSError as e:
            sys.exit("Port %d cannot be used (%s): is the monitor already running?" % (port, e.strerror))
        server.daemon_threads = True
        MON = Monitor(conf, args.file, work, args.lnb_error_khz if args.lnb_error_khz is not None
                      else (0.0 if args.file else None))
        log("Open http://localhost:%d  (from another PC: this PC's address, port %d)" % (port, port))
        server.serve_forever()
    except KeyboardInterrupt:
        log("Stopping")
    finally:
        signal.signal(signal.SIGTERM, signal.SIG_IGN)
        if MON:
            MON.stop()
        shutil.rmtree(work, ignore_errors=True)
        sys.stdout.flush()
        os._exit(0) if MON else None


if __name__ == "__main__":
    main()
