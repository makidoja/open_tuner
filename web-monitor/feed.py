#!/usr/bin/env python3
"""The monitor as one picture, sent to a video streamer such as the BATC's: the spectrum above, up to eight
stations below it, as large as their number allows. No browser and no screen: it reads the monitor on this PC as a page would,
draws the picture itself and sends it as H.264 over RTMP.

  feed.py --setup            asks for the stream name and key, and starts the feed at every start of the PC
  feed.py --test out.mp4     half a minute into a file, nothing is sent
  feed.py --remove           stops it for good and forgets the key

GPL v3, M0CKE (DATV-OT).
"""
import argparse
import base64
import collections
import getpass
import http.client
import io
import json
import os
import re
import signal
import subprocess
import sys
import threading
import time

import numpy as np

try:
    from PIL import Image, ImageDraw, ImageFont
except ImportError:
    sys.exit("Pillow is missing:  sudo apt install python3-pil fonts-open-sans")

import monitor

CONF = os.path.join(monitor.CONF_DIR, "feed.json")
UNIT = os.path.expanduser("~/.config/systemd/user/datv-ot-feed.service")
DEFAULTS = {"url": "", "kbps": 1800, "height": 1080, "site": "qo100.m0cke.co.uk"}
W, H, FPS = 1920, 1080, 25

# DATV-OT's colours, as on the page
BG, SURFACE, SURFACE2, PANEL, BORDER = "#07111d", "#0d1c2d", "#12263c", "#0a1726", "#25435e"
TEXT, MUTED, GREEN, GREENFILL, AMBER, ACCENT = "#f2f7fc", "#8ea5be", "#28de7e", "#115b3b", "#f0aa28", "#1c8bfd"
COL = ["#28de7e", "#f0c828", "#5abeff", "#f078c8", "#ff8e48", "#c280ff", "#40d6e6", "#e1e6eb"]
BANDS = [(10492.5, 10497, "WIDE & NARROW DATV", (28, 139, 253)), (10497, 10499.5, "NARROW DATV  (333 kS and below)", (40, 222, 126))]
# Everything on even numbers: the colour of a video has half the lines and columns.
HEAD = (8, 8, 1912, 46)
SPEC = (8, 54, 1912, 226)
AREA = (8, 234, 1912, 998)


class Layout:
    """Where each station goes. The text is under the picture, or beside it where that leaves more height for the picture."""
    def __init__(self, most, cols, w, h, pw, ph, head, scale, beside, source):
        self.most, self.w, self.h, self.pw, self.ph, self.head, self.k, self.beside, self.source = most, w, h, pw, ph, head, scale, beside, source
        self.spots = [(8 + (w + 8) * (i % cols), 234 + (h + 8) * (i // cols)) for i in range(most)]


LAYOUTS = [Layout(1, 1, 1904, 764, 1358, 764, 0, 1.9, True, "hd"), Layout(2, 2, 948, 764, 948, 534, 60, 1.9, False, "hd"),
           Layout(4, 2, 948, 378, 672, 378, 0, 1.0, True, "hd"), Layout(8, 4, 470, 378, 470, 264, 36, 1.0, False, "eco")]
SEEN = (8, 1006, 1912, 1072)


def log(msg):
    print(time.strftime("%H:%M:%S ") + msg, flush=True)


# -------------------------------------------------------------------- letters

def font_files():
    """(regular, bold): the nicest there is."""
    for reg, bold in (("OpenSans-Regular.ttf", "OpenSans-Semibold.ttf"), ("OpenSans-Regular.ttf", "OpenSans-SemiBold.ttf"),
                      ("NotoSans-Regular.ttf", "NotoSans-SemiBold.ttf"), ("NotoSans-Regular.ttf", "NotoSans-Bold.ttf"),
                      ("Ubuntu-R.ttf", "Ubuntu-M.ttf"), ("DejaVuSans.ttf", "DejaVuSans-Bold.ttf")):
        got = []
        for name in (reg, bold):
            for top in ("/usr/share/fonts", "/usr/local/share/fonts"):
                got += [os.path.join(d, name) for d, _, fs in os.walk(top) if name in fs][:1]
        if len(got) == 2:
            return got
    sys.exit("No fonts found:  sudo apt install fonts-open-sans")


class Fonts:
    def __init__(self):
        self.files, self.made = font_files(), {}

    def __call__(self, size, bold=False):
        k = (size, bold)
        if k not in self.made:
            self.made[k] = ImageFont.truetype(self.files[bold], size)
        return self.made[k]


F = None


def text(d, xy, t, size, fill, bold=False, anchor="lm", width=None):
    f = F(size, bold)
    while width is not None and size > 13 and d.textlength(t, font=f) > width:      # a little smaller, before it is cut
        size -= 1
        f = F(size, bold)
    if width is not None and d.textlength(t, font=f) > width:
        while t and d.textlength(t + "…", font=f) > width:
            t = t[:-1]
        t += "…"
    d.text(xy, t, font=f, fill=fill, anchor=anchor)
    return d.textlength(t, font=f)


# -------------------------------------------------------------------- the monitor's own news

class News(threading.Thread):
    """What a page gets: the stations once a second, the spectrum more often. Counts as one viewer."""
    def __init__(self, port):
        super().__init__(daemon=True)
        self.port, self.state, self.spec, self.shown, self.no, self.last = port, {}, None, None, 0, 0.0

    def run(self):
        while True:
            c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=15)
            try:
                c.request("GET", "/events")
                r, kind = c.getresponse(), ""
                while True:
                    line = r.readline()
                    if not line:
                        break
                    if line.startswith(b"event: "):
                        kind = line[7:].strip().decode()
                    elif line.startswith(b"data: "):
                        self._got(kind, json.loads(line[6:]))
            except (OSError, ValueError, http.client.HTTPException):
                pass
            finally:
                c.close()
            time.sleep(3)

    def _got(self, kind, d):
        self.last = time.monotonic()
        if kind == "state":
            self.state = d
        elif kind == "spec":
            v = np.frombuffer(base64.b64decode(d["d"]), np.uint8).astype(np.float32)
            self.shown = v if self.shown is None or len(self.shown) != len(v) else self.shown + 0.6 * (v - self.shown)
            self.spec = d
            self.no += 1

    def now(self):
        if time.monotonic() - self.last > 12:
            return {"stations": [], "problem": "No connection to the receiver"}
        return self.state


def ago(t):
    return ("just now" if t < 90 else "%d min ago" % round(t / 60) if t < 5400 else "%d h ago" % round(t / 3600) if t < 129600
            else "%d days ago" % round(t / 86400))


class Seen(threading.Thread):
    """The last six that were on and are not now, with a small picture of each."""
    def __init__(self, port):
        super().__init__(daemon=True)
        self.port, self.book, self.stills, self.no = port, [], {}, 0

    def get(self, path):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        try:
            c.request("GET", path)
            r = c.getresponse()
            return r.read() if r.status == 200 else None
        finally:
            c.close()

    def run(self):
        while True:
            try:
                d = json.loads(self.get("/seen.json") or b"{}")
                book, stills = [], {}
                for v in [v for v in d.get("seen", []) if not v["on"]][:6]:
                    k = (v["id"], v["still"])
                    im = self.stills.get(k)
                    if im is None and v["still"]:
                        im = Image.open(io.BytesIO(self.get("/seen/%d.jpg" % v["id"]) or b"")).convert("RGB")
                        im.thumbnail((103, 58), Image.LANCZOS)
                    stills[k] = im
                    book.append((v, im, d["now"]))
                self.book, self.stills = book, stills
                self.no += 1
            except (OSError, ValueError, KeyError, http.client.HTTPException):
                pass                                       # what was there stays
            time.sleep(10)


# -------------------------------------------------------------------- the stations' pictures

class Picture:
    """One station's picture, small, as raw frames. They come in lumps of a second: some are kept in hand."""
    START, MOST = 3 * FPS, 5 * FPS

    def __init__(self, port, sid, w=470, h=264, source="eco"):
        self.w, self.h, self.size = w, h, w * h * 3 // 2
        self.sid, self.q, self.closing, self.run = sid, collections.deque(), False, False
        self.last = None
        self.p = None
        self.url = "http://127.0.0.1:%d/live/%s/%s.m3u8" % (port, sid, source)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        w, h = self.w, self.h
        size = "%d:%d" % (w, h)
        while not self.closing:
            self.p = subprocess.Popen(
                ["ffmpeg", "-v", "fatal", "-nostdin", "-threads", "1", "-live_start_index", "-8", "-i", self.url, "-an", "-vf",
                 "fps=%d,scale=w='if(lt(abs(dar-16/9),0.03),%d,trunc(min(%d,%d*dar)/2)*2)':h='if(lt(abs(dar-16/9),0.03),%d,trunc(min(%d,%d/dar)/2)*2)':flags=bilinear,"
                 "pad=%s:(ow-iw)/2:(oh-ih)/2,format=yuv420p" % (FPS, w, w, h, h, h, w, size),
                 "-f", "rawvideo", "pipe:1"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0)
            f = os.fdopen(os.dup(self.p.stdout.fileno()), "rb", self.size)
            while not self.closing:
                b = f.read(self.size)
                if len(b) < self.size:
                    break
                while len(self.q) >= self.MOST and not self.closing:
                    time.sleep(0.02)                       # far enough ahead: ffmpeg waits
                self.q.append(np.frombuffer(b, np.uint8))
            f.close()
            self._end()
            for _ in range(20):
                if self.closing:
                    return
                time.sleep(0.1)

    def _end(self):
        p = self.p
        if p:
            p.kill()
            p.stdout.close()
            p.wait()

    def frame(self):
        """The picture for now, or None while there is none yet. Where it runs dry the last one stays."""
        if not self.run and len(self.q) >= (self.START if self.last is None else 2 * FPS):
            self.run = True
        if self.run:
            try:
                self.last = self.q.popleft()
            except IndexError:
                self.run = False
        return self.last

    def primed(self):
        return self.last is not None or len(self.q) >= self.START

    def close(self):
        self.closing = True
        if self.p:
            self.p.kill()


# -------------------------------------------------------------------- drawing

class Canvas:
    """The whole picture: drawn in colour, kept as video, and only what changes is turned into video again."""
    def __init__(self):
        self.img = Image.new("RGB", (W, H), BG)
        self.d = ImageDraw.Draw(self.img)
        self.buf = np.zeros(W * H * 3 // 2, np.uint8)
        self.y = self.buf[:W * H].reshape(H, W)
        self.u = self.buf[W * H:W * H * 5 // 4].reshape(H // 2, W // 2)
        self.v = self.buf[W * H * 5 // 4:].reshape(H // 2, W // 2)
        self.push((0, 0, W, H))

    def push(self, box):
        x0, y0, x1, y1 = box
        a = np.asarray(self.img.crop(box), np.float32)
        r, g, b = a[..., 0], a[..., 1], a[..., 2]
        self.y[y0:y1, x0:x1] = 16.5 + 0.1826 * r + 0.6142 * g + 0.0620 * b      # BT.709, as HD video has it
        s = (a[::2, ::2] + a[1::2, ::2] + a[::2, 1::2] + a[1::2, 1::2]) / 4
        r, g, b = s[..., 0], s[..., 1], s[..., 2]
        self.u[y0 // 2:y1 // 2, x0 // 2:x1 // 2] = 128.5 - 0.1006 * r - 0.3386 * g + 0.4392 * b
        self.v[y0 // 2:y1 // 2, x0 // 2:x1 // 2] = 128.5 + 0.4392 * r - 0.3989 * g - 0.0403 * b

    def paste(self, x, y, w, h, f):
        n = w * h
        self.y[y:y + h, x:x + w] = f[:n].reshape(h, w)
        self.u[y // 2:(y + h) // 2, x // 2:(x + w) // 2] = f[n:n * 5 // 4].reshape(h // 2, w // 2)
        self.v[y // 2:(y + h) // 2, x // 2:(x + w) // 2] = f[n * 5 // 4:].reshape(h // 2, w // 2)

    # ---------------------------------------------- the line above

    def head(self, st, about, site):
        d = self.d
        d.rounded_rectangle((HEAD[0], HEAD[1], HEAD[2] - 1, HEAD[3] - 1), 4, SURFACE)
        x, y = 24, 27
        x += text(d, (x, y), "DATV-OT", 25, TEXT, True) + 16
        text(d, (x, y), "  ·  ".join(t for t in (about.get("title"), about.get("station")) if t), 19, MUTED)
        x = 1896
        x -= text(d, (x, y), time.strftime("%H:%M:%S UTC", time.gmtime()), 21, TEXT, True, "rm") + 28
        n = len(st.get("stations", []))
        x -= text(d, (x, y), "%d station%s on the air" % (n, "" if n == 1 else "s"), 19, MUTED, anchor="rm") + 28
        if site:
            text(d, (x, y), "With sound at " + site, 19, "#6db8ff", anchor="rm")
        self.push(HEAD)

    # ---------------------------------------------- the spectrum

    full = 9.0

    def spectrum(self, st, spec, shown):
        k = 2                                              # drawn twice as large, for smooth lines
        pw, ph = SPEC[2] - SPEC[0], SPEC[3] - SPEC[1]
        w, h = (pw - 20) * k, (ph - 12) * k
        bot = h - 22 * k
        base = bot - 18 * k
        im = Image.new("RGB", (w, h), SURFACE)
        d = ImageDraw.Draw(im, "RGBA")
        d.rectangle((0, 0, w, bot), "#040a12")
        lo, hi = (spec["lo"], spec["hi"]) if spec else (10492.45, 10499.6)
        X = lambda m: (m - lo) / (hi - lo) * w
        for m in range(int(lo) + 1, int(hi) + 1):
            d.line((X(m), 0, X(m), base), (142, 165, 190, 40), k)
        marks = [(s["mhz"], s["sr"], s["call"] or "RX " + "ABCDEFGH"[s["rx"]], COL[s["rx"]]) for s in st.get("stations", [])]
        marks += [(s["mhz"], s["sr"], "weak signal" if s.get("weak") else t, MUTED) for key, t in (("waiting", "waiting"), ("tuning", "tuning…")) for s in st.get(key) or []]
        marks.sort()
        half = lambda sr: max(6 * k, sr * 1.3 / 1000 / (hi - lo) * w / 2)
        for m, sr, _, c in marks:
            rgb = tuple(int(c[i:i + 2], 16) for i in (1, 3, 5))
            d.rectangle((X(m) - half(sr), 0, X(m) + half(sr), base), rgb + (38,))
            d.rectangle((X(m) - half(sr), 0, X(m) + half(sr), 2 * k), rgb + (230,))
        top = 42 * k
        if shown is not None:
            n = len(shown)
            low = np.lib.stride_tricks.sliding_window_view(shown, 7).min(1)          # not scaled to a stray carrier
            self.full += 0.1 * (max(6.0, float(low.max()) / 8.5 - 5 + 0.4) - self.full)
            y = base - 3 * k - np.clip((shown / 8.5 - 5 - 0.45) / self.full, 0, 1.12) * (base - top - 5 * k)
            pts = list(zip((np.arange(n) / (n - 1) * w).tolist(), y.tolist()))
            mask = Image.new("L", (w, h), 0)
            ImageDraw.Draw(mask).polygon(pts + [(w, base), (0, base)], 255)
            fade = np.zeros((h, 1), np.float32)
            fade[:base, 0] = np.linspace(0.62, 0.22, base)
            part = Image.fromarray((np.asarray(mask, np.float32) * fade).astype(np.uint8))
            im.paste(Image.new("RGB", (w, h), (44, 112, 200)), (0, 0), part)
            d.line(pts, (109, 184, 255, 255), 2 * k, "curve")
        for a, b, name, rgb in BANDS:
            d.rectangle((X(a) + k, base, X(b) - k, bot), rgb + (56,))
            d.rectangle((X(a) + k, base, X(b) - k, base + 2 * k), rgb + (204,))
        im = im.resize((w // k, h // k), Image.LANCZOS)
        d = ImageDraw.Draw(im)
        w, h, bot, base = w // k, h // k, bot // k, base // k
        X = lambda m: (m - lo) / (hi - lo) * w
        for a, b, name, _ in BANDS:
            text(d, ((X(a) + X(b)) / 2, base + 10), name, 13, TEXT, True, "mm")
        for m in range(int(lo) + 1, int(hi) + 1):
            text(d, (min(w - 30, max(30, X(m))), bot + 11), str(m), 15, MUTED, anchor="mm")
        ends = []
        for m, sr, t, c in marks:
            r = d.textlength(t, font=F(17, True)) / 2 + 5
            x, row = min(w - r, max(r, X(m))), 0
            while row < len(ends) and ends[row] > x - r:
                row += 1
            ends[row:row + 1] = [x + r]
            text(d, (x, 14 + min(row, 2) * 18), t, 17, c, True, "mm")
            if not row and half(sr) / k > 38:
                text(d, (x, 33), "%.3f" % m, 14, MUTED, anchor="mm")
        self.d.rounded_rectangle((SPEC[0], SPEC[1], SPEC[2] - 1, SPEC[3] - 1), 4, SURFACE)
        self.img.paste(im, (SPEC[0] + 10, SPEC[1] + 8))
        self.push(SPEC)

    # ---------------------------------------------- the stations

    def tile(self, lay, i, s, note):
        """Everything but the picture. s None: an empty place."""
        x, y = lay.spots[i]
        d, w, h, k = self.d, lay.w, lay.h, lay.k
        d.rectangle((x, y, x + w - 1, y + h - 1), BG)
        if s:
            d.rounded_rectangle((x, y, x + w - 1, y + h - 1), 4, SURFACE)
            z = y + lay.head
            d.rectangle((x, z, x + lay.pw - 1, z + lay.ph - 1), "#000000")
            if note:
                text(d, (x + lay.pw / 2, z + lay.ph / 2), note, round(18 * min(k, 1.5)), MUTED, anchor="mm", width=lay.pw - 20)
            n = lambda v: round(v * k)
            meters = (("MER", s.get("mer"), 20, ACCENT), ("Margin", s.get("margin"), 15, GREEN))
            over = (s.get("beacon") or 0) >= 2
            strong = "%d dB over the beacon" % round(s["beacon"]) if over else ""
            facts = [t for t in ("%s kS" % s["sr"], s.get("modcod"), s.get("video"), s.get("audio")) if t]
            if lay.beside:
                a, right = x + lay.pw + n(14), x + w - n(14)
                b = a + text(d, (a, y + n(30)), "RX " + "ABCDEFGH"[s["rx"]], n(21), COL[s["rx"]], True) + n(10)
                self.badge(b, y + n(30), s, k)
                text(d, (a, y + n(78)), s["call"] or "", n(30), TEXT, True, width=right - a)
                text(d, (a, y + n(122)), "%.3f MHz" % s["mhz"], n(24), TEXT, True, width=right - a)
                for m, one in enumerate(meters):
                    self.meter(a, y + n(168 + 52 * m), right - a, one, k)
                text(d, (a, y + n(282)), "  ·  ".join(facts[:2]), n(18), MUTED, width=right - a)
                text(d, (a, y + n(310)), "  ·  ".join(facts[2:]), n(18), MUTED, width=right - a)
                text(d, (a, y + n(344)), strong, n(17), AMBER, True, width=right - a)
            else:
                m = y + lay.head // 2
                a = x + n(12) + text(d, (x + n(12), m), "RX " + "ABCDEFGH"[s["rx"]], n(21), COL[s["rx"]], True) + n(10)
                a = self.badge(a, m, s, min(k, 1.6)) + n(12)
                text(d, (a, m), s["call"] or "", n(22), TEXT, True, width=x + w - n(12) - a)
                z += lay.ph
                d.rounded_rectangle((x, z, x + w - 1, y + h - 1), 4, PANEL, corners=(False, False, True, True))
                d.line((x, z, x + w - 1, z), BORDER)
                text(d, (x + n(12), z + n(26)), "%.3f" % s["mhz"], n(25), TEXT, True, width=n(128))
                for m, one in enumerate(meters):
                    self.meter(x + n(154 + 158 * m), z + n(15), n(146), one, k)
                text(d, (x + n(12), z + n(59)), "  ·  ".join(facts + [strong] * over), n(17), AMBER if over else MUTED, width=w - n(24))
        self.push((x, y, x + w, y + h))

    def badge(self, a, m, s, k):
        fading = s.get("fading")
        label, d = "FADING" if fading else "LOCKED", self.d
        w = d.textlength(label, font=F(round(15 * k), True)) + 20 * k
        d.rounded_rectangle((a, m - 12 * k, a + w, m + 12 * k), 3, SURFACE2 if fading else GREENFILL)
        text(d, (a + w / 2, m), label, round(15 * k), AMBER if fading else GREEN, True, "mm")
        return a + w

    def meter(self, a, y, w, one, k):
        name, v, top, c = one
        text(self.d, (a, y), "%s %s" % (name, "–" if v is None else "%.1f dB" % v), round(18 * k), TEXT, True, width=w)
        self.d.rounded_rectangle((a, y + 15 * k, a + w, y + 23 * k), 2, SURFACE2)
        if v and v > 0:
            self.d.rounded_rectangle((a, y + 15 * k, a + max(4, w * min(1, v / top)), y + 23 * k), 2, c)

    def nobody(self, a, b):
        d = self.d
        d.rectangle((AREA[0], AREA[1], AREA[2] - 1, AREA[3] - 1), BG)
        if a:
            d.rounded_rectangle((AREA[0], AREA[1], AREA[2] - 1, AREA[3] - 1), 4, SURFACE)
            text(d, (W / 2, 590), a, 40, TEXT, True, "mm")
            text(d, (W / 2, 644), b, 24, MUTED, anchor="mm")
        self.push(AREA)

    # ---------------------------------------------- who was on

    def seen(self, book):
        d, (x, y, x1, y1) = self.d, SEEN
        d.rectangle((x, y, x1 - 1, y1 - 1), BG)
        if book:
            d.rounded_rectangle((x, y, x1 - 1, y1 - 1), 4, SURFACE)
            text(d, (x + 12, y + 23), "Recently seen,", 15, MUTED)
            text(d, (x + 12, y + 43), "off the air now", 15, MUTED)
        for i, (v, still, now) in enumerate(book):
            a = x + 134 + i * 295
            d.rounded_rectangle((a, y + 4, a + 286, y1 - 5), 3, PANEL)
            d.rectangle((a, y + 4, a + 102, y1 - 5), "#000000")
            if still:
                self.img.paste(still, (a + (103 - still.width) // 2, y + 4 + (58 - still.height) // 2))
            text(d, (a + 113, y + 22), v["call"], 18, TEXT, True, width=168)
            text(d, (a + 113, y + 46), ago(now - v["end"]) + ("" if v["best"] is None else "  ·  MER %.1f" % v["best"]), 15, MUTED, width=168)
        self.push(SEEN)


# -------------------------------------------------------------------- sending

class Sender:
    """ffmpeg, started again whenever the streamer or the line goes."""
    def __init__(self, conf, out=None):
        self.enc, self.conf, self.out = monitor.Encoders("auto"), conf, out
        self.p, self.wait, self.again, self.since, self.busy = None, 5, 0.0, 0.0, 0.0
        log("Video by " + self.enc.name)
        if not out:
            threading.Thread(target=self._watch, daemon=True).start()

    def _start(self):
        e, h = self.enc, self.conf["height"]
        size = "" if h == H else "scale=-2:%d:flags=area," % h
        to = ["-t", "30", "-movflags", "+faststart", self.out] if self.out else ["-f", "flv", "-flvflags", "no_duration_filesize", self.conf["url"]]
        cmd = (["ffmpeg", "-hide_banner", "-v", "error", "-nostdin", "-y"] + e.device(e.name) +
               ["-f", "rawvideo", "-pix_fmt", "yuv420p", "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                "-s", "%dx%d" % (W, H), "-framerate", str(FPS), "-i", "pipe:0",
                # The streamer and its players expect sound: there is none that would fit eight pictures.
                "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-map", "0:v", "-map", "1:a",
                "-vf", size + ("null" + e.upload(e.name))] + e.codec(e.name, 0, self.conf["kbps"]) +
               ["-g", str(2 * FPS), "-c:a", "aac", "-b:a", "48k", "-shortest"] + to)
        self.p = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        self.since = time.monotonic()
        threading.Thread(target=self._say, args=(self.p,), daemon=True).start()
        log("Sending" if not self.out else "Writing " + self.out)

    def _say(self, p):
        for line in p.stderr:                              # the address holds the key: never in the log
            log("ffmpeg: " + re.sub(r"rtmps?://\S+", "rtmp://…", line.decode("utf-8", "replace").strip())[:300])

    def _watch(self):
        while True:
            time.sleep(2)
            if self.busy and time.monotonic() - self.busy > 20 and self.p:
                log("The streamer takes nothing any more: connecting again")
                self.busy = 0.0
                self.p.kill()

    def send(self, buf):
        """False when a file is done."""
        now = time.monotonic()
        if not self.p:
            if now < self.again:
                return True
            self._start()
        try:
            self.busy = now
            self.p.stdin.write(buf)
            if now - self.since > 120:
                self.wait = 5
        except (OSError, ValueError):
            if self.out:
                self.p.wait()
                return False
            self.p.kill()
            self.p.wait()
            self.p, self.again = None, time.monotonic() + self.wait
            log("Not connected to the streamer: trying again in %d s" % self.wait)
            self.wait = min(120, self.wait * 2)
        finally:
            self.busy = 0.0
        return True

    def close(self):
        if self.p:
            try:
                self.p.stdin.close()
                self.p.wait(5)
            except (OSError, subprocess.TimeoutExpired):
                self.p.kill()


class View:
    """The stations in one layout, with their pictures at its size."""
    def __init__(self, port, lay):
        self.port, self.lay, self.pics, self.was, self.began = port, lay, {}, [None] * lay.most, time.monotonic()

    def follow(self, on):
        live = {s["live"] for s in on[:self.lay.most] if s.get("live")}
        for sid in [k for k in self.pics if k not in live]:
            self.pics.pop(sid).close()
        for sid in live - set(self.pics):
            self.pics[sid] = Picture(self.port, sid, self.lay.pw, self.lay.ph, self.lay.source)

    def ready(self):
        """All its pictures are there, or those missing are not worth waiting for."""
        return all(p.primed() for p in self.pics.values()) or time.monotonic() - self.began > 12

    def draw(self, can, on):
        for i, (x, y) in enumerate(self.lay.spots):
            s = on[i] if i < len(on) else None
            pic = self.pics.get(s["live"]) if s else None
            frame = pic.frame() if pic else None
            note = "" if frame is not None else (s["note"] or "Starting the picture…") if s else ""
            key = s and (s["rx"], s["call"], s["mhz"], s["sr"], s["modcod"], s["mer"], s["margin"], s["video"], s["audio"], s["fading"],
                         (s.get("beacon") or 0) >= 2, note)
            if key != self.was[i]:
                self.was[i] = key
                can.tile(self.lay, i, s, note)
            if frame is not None:
                can.paste(x, y + self.lay.head, self.lay.pw, self.lay.ph, frame)

    def close(self):
        for p in self.pics.values():
            p.close()
        self.pics = {}


def about(port):
    c = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
    try:
        c.request("GET", "/about")
        return json.loads(c.getresponse().read())
    except (OSError, ValueError, http.client.HTTPException):
        return {}
    finally:
        c.close()


def run(conf, port, out=None):
    global F
    F = Fonts()
    me, news, can, send = about(port), News(port), Canvas(), Sender(conf, out)
    seen = Seen(port)
    news.start()
    seen.start()
    seen_no = 0
    second, spec_no, spec_at, empty = 0, -1, 0.0, None
    view, after, fewer = View(port, LAYOUTS[-1]), None, 0.0
    tick = time.monotonic()
    try:
        while True:
            now = time.monotonic()
            st = news.now()
            if int(time.time()) != second:
                second = int(time.time())
                if not me and second % 10 == 0:
                    me = about(port)
                can.head(st, me, conf["site"])
            if (news.no != spec_no and now - spec_at > 0.19) or now - spec_at > 1:
                spec_no, spec_at = news.no, now
                can.spectrum(st, news.spec, None if st.get("problem") else news.shown)
            if seen.no != seen_no:
                seen_no = seen.no
                can.seen(seen.book)
            on = sorted(st.get("stations", []), key=lambda s: s["rx"])[:8]
            msg = None
            if not on:
                msg = (("The receiver is off line", st["problem"] + ". It comes back by itself.") if st.get("problem") else
                       ("No stations on the air", "Each one appears here by itself when it starts transmitting.") if st else
                       ("Starting", "One moment, please."))
            if msg != empty:
                empty, view.was = msg, [None] * view.lay.most
                can.nobody(*(msg or (None, None)))
            # As large as their number allows. More of them get their room at once, fewer after a while: many come
            # back. The other layout starts in the background, and takes over when its pictures are there.
            lay = next(v for v in LAYOUTS if v.most >= len(on))
            if not on or lay.most >= view.lay.most:
                fewer = now
            if on and lay is not view.lay and (lay.most > view.lay.most or now - fewer > 20 or not view.pics):
                if after is None or after.lay is not lay:
                    if after:
                        after.close()
                    after = View(port, lay)
                after.follow(on)
                if after.ready() or not view.pics:
                    view.close()
                    view, after = after, None
                    can.nobody(None, None)
            elif after:
                after.close()
                after = None
            view.follow(on)
            if on:
                view.draw(can, on)
            if not send.send(can.buf):
                return
            tick += 1 / FPS
            late = time.monotonic() - tick
            if late < 0:
                time.sleep(-late)
            elif late > 1:
                tick = time.monotonic()                    # held up: go on from here, not in a rush
    finally:
        view.close()
        if after:
            after.close()
        send.close()


# -------------------------------------------------------------------- setting up

def systemctl(*a):
    return subprocess.run(["systemctl", "--user"] + list(a), stderr=subprocess.DEVNULL).returncode == 0


def setup(conf):
    print("From your BATC account dashboard (batc.org.uk, log in, Account Dashboard):")
    name = input("  Stream name, normally your callsign: ").strip().lower()
    key = getpass.getpass("  Stream key (nothing shows while you type or paste): ").strip()
    if not re.fullmatch(r"[a-z0-9_-]{2,40}", name) or not re.fullmatch(r"[A-Za-z0-9_-]{3,64}", key):
        sys.exit("That does not look right: nothing was changed.")
    if key.lower().startswith(name + "-"):                 # the two together
        key = key[len(name) + 1:]
    conf["url"] = "rtmp://rtmp.batc.org.uk/live/%s-%s" % (name, key)
    os.makedirs(monitor.CONF_DIR, exist_ok=True)
    fd = os.open(CONF + ".new", os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w") as f:
        json.dump(conf, f, indent=2)
    os.replace(CONF + ".new", CONF)
    os.makedirs(os.path.dirname(UNIT), exist_ok=True)
    with open(UNIT, "w") as f:
        f.write("[Unit]\nDescription=DATV-OT picture feed\nAfter=datv-ot-web.service\n\n[Service]\nExecStart=/usr/bin/python3 %s\n"
                "Restart=always\nRestartSec=10\nNice=10\nTimeoutStopSec=15\n\n[Install]\nWantedBy=default.target\n" % os.path.abspath(__file__).replace("%", "%%"))
    if systemctl("daemon-reload") and systemctl("enable", "datv-ot-feed") and systemctl("restart", "datv-ot-feed"):
        print("Started. See it at https://batc.org.uk/live/%s in about half a minute." % name)
        print("What it says:   journalctl --user -u datv-ot-feed -n 20")
    else:
        sys.exit("The key is saved, but the service did not start.")


def main():
    ap = argparse.ArgumentParser(description="The monitor as one picture, sent to a video streamer")
    ap.add_argument("--setup", action="store_true", help="enter the stream name and key, and start")
    ap.add_argument("--test", metavar="FILE", help="half a minute into an MP4 file instead")
    ap.add_argument("--remove", action="store_true", help="stop, and forget the key")
    ap.add_argument("--port", type=int, help="the monitor's port on this PC")
    a = ap.parse_args()
    if a.remove:
        systemctl("disable", "--now", "datv-ot-feed")
        for f in (UNIT, CONF):
            if os.path.exists(f):
                os.unlink(f)
        return print("Removed.")
    conf = dict(DEFAULTS, **monitor.load_json(CONF, {}))
    if a.setup:
        return setup(conf)
    if not a.test and not conf["url"]:
        sys.exit("Not set up yet:  python3 feed.py --setup")
    port = a.port or dict(monitor.DEFAULTS, **monitor.load_json(os.path.join(monitor.CONF_DIR, "settings.json"), {}))["port"]
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    try:
        run(conf, port, a.test)
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
