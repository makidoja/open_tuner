"""What is inside a transport stream: service name, provider, video and audio type (PAT, PMT, SDT).
GPL v3, M0CKE (DATV-OT)."""
import re
import time

import av1ts

VIDEO = {0x01: "MPEG-1", 0x02: "MPEG-2", 0x10: "MPEG-4", 0x1B: "H.264", 0x24: "H.265", 0x33: "H.266"}
AUDIO = {0x03: "MP2", 0x04: "MP2", 0x0F: "AAC", 0x11: "AAC", 0x81: "AC3"}


def clean(raw):
    """A DVB text field as plain printable text (it is shown on a web page), 32 characters at most."""
    if raw[:1] and raw[0] < 0x20:
        raw = raw[3:] if raw[0] == 0x10 else raw[1:]
    text = raw.decode("utf-8", "replace") if _utf8(raw) else raw.decode("latin-1")
    return "".join(c for c in text if c.isprintable()).strip()[:32]


def words(raw, most):
    """A longer DVB text on one line: what a station writes in its programme guide (EN 300 468, annex A)."""
    code, raw = (raw[0], raw[1:]) if raw[:1] and raw[0] < 0x20 and raw[0] not in (10, 13) else (0, raw)
    if code == 0x10:
        code, raw = (raw[1] if len(raw) > 1 else 0) - 4, raw[2:]
    if code == 0x11:
        text = raw.decode("utf-16-be", "replace")
    elif code == 0x15 or _utf8(raw):
        text = raw.decode("utf-8", "replace")
    else:
        try:
            text = raw.decode("iso8859-%d" % (code + 4) if 1 <= code <= 11 else "latin-1", "replace")
        except LookupError:
            text = raw.decode("latin-1")
    text = re.sub(r"[\s\x8a\ue08a]+", " ", text)
    return "".join(c for c in text if c.isprintable()).strip()[:most]


def _utf8(raw):
    try:
        raw.decode("utf-8")
        return True
    except UnicodeDecodeError:
        return False


def _crc_table():
    out = []
    for i in range(256):
        c = i << 24
        for _ in range(8):
            c = (c << 1 ^ 0x04C11DB7 if c & 0x80000000 else c << 1) & 0xFFFFFFFF
        out.append(c)
    return out


_CRC = _crc_table()


def crc_good(section):
    """MPEG section check: 0 over the whole section. Without it a table damaged by a fade reads as a
    station with no picture, or with a nonsense name."""
    c = 0xFFFFFFFF
    for b in section:
        c = (c << 8 & 0xFFFFFFFF) ^ _CRC[c >> 24 ^ b]
    return c == 0


class TsInfo:
    def __init__(self):
        self.service = self.provider = self.video = self.audio = ""
        self.pmt_pid = None
        self.have_pmt = False
        self.have_sdt = False
        self.packets = 0
        self.part = {}                    # pid -> section bytes so far
        self.video_pid = self.audio_pid = None
        self.maybe = {}                   # private data nobody named: pid -> None, or True if AV1 was found in it
        self.guide, self.guide_at = "", 0.0   # the programme guide's text (EIT), and when it last came
        self.eit = b""
        self.streams = ""                 # what the PMT lists, for the log
        self.pts = []                     # the first frames' times, to tell the frame rate

    def known(self):
        """Enough to show the station (the name can take a second longer than the picture)."""
        return self.have_pmt and (self.have_sdt and bool(self.video) or self.packets > 600)

    def fps(self):
        """Frames a second, from the frames' own times, as a usual rate."""
        t = sorted(self.pts)
        steps = sorted(b - a for a, b in zip(t, t[1:]) if b - a < 20000)
        if len(steps) < 8:
            return 25
        usual, mean = steps[len(steps) // 2], sum(steps) / len(steps)
        # Uneven times: the mean. Otherwise the commonest, which a few lost pictures do not change.
        even = sum(abs(x - usual) < 0.12 * usual for x in steps) > 0.7 * len(steps)
        rate = 90000 / max(1400, usual if even else mean)
        rate = min((5, 6, 7.5, 8, 10, 12, 12.5, 15, 20, 24, 25, 30, 50, 60), key=lambda r: abs(r / rate - 1))
        return rate / 2 if rate > 30 else rate

    def layout(self):
        return self.video + "/" + self.audio

    def feed(self, data):
        for i in range(0, len(data) - 187, 188):
            if data[i] != 0x47:
                continue
            self.packets += 1
            pid = (data[i + 1] & 0x1F) << 8 | data[i + 2]
            if pid == self.video_pid and data[i + 1] & 0x40 and len(self.pts) < 80:
                self._time(data[i:i + 188])
            if self.maybe and data[i + 1] & 0xC0 == 0x40 and self.maybe.get(pid, 0) is None:
                self._is_av1(pid, data[i:i + 188])
            if pid == 0x12 and not data[i + 1] & 0x80 and data[i + 3] & 0x10:
                self._guide_packet(data[i:i + 188])
            if pid in (0, 0x11) or pid == self.pmt_pid:
                if not data[i + 1] & 0x80 and data[i + 3] & 0x10:
                    self._packet(pid, data[i:i + 188])

    def _is_av1(self, pid, p):
        """Some transmit AV1 without saying so: told by how its frames begin."""
        q = 4 + (1 + p[4] if p[3] & 0x20 else 0)
        if q + 14 <= 188 and p[q:q + 3] == b"\0\0\1" and av1ts.looks_av1(p[q + 9 + p[q + 8]:]):
            self.maybe[pid] = True
            if not self.video:
                self.video, self.video_pid = "AV1", pid

    def _time(self, p):
        q = 4 + (1 + p[4] if p[3] & 0x20 else 0)
        if q + 14 <= 188 and p[q:q + 3] == b"\0\0\1" and p[q + 7] & 0x80:
            b = p[q + 9:q + 14]
            self.pts.append((b[0] >> 1 & 7) << 30 | b[1] << 22 | b[2] >> 1 << 15 | b[3] << 7 | b[4] >> 1)

    def _packet(self, pid, p):
        q = 4
        if p[3] & 0x20:
            q += 1 + p[4]
        if q >= 188:
            return
        if p[1] & 0x40:
            q += 1 + p[q]
            self.part[pid] = b""
        elif pid not in self.part:
            return
        sec = self.part[pid] = self.part[pid] + p[q:]
        if len(sec) < 3:
            return
        need = 3 + ((sec[1] & 0x0F) << 8 | sec[2])
        if len(sec) < need:
            return
        del self.part[pid]
        if not crc_good(sec[:need]):
            return
        try:
            if pid == 0 and sec[0] == 0:
                self._pat(sec[:need - 4])
            elif pid == 0x11 and sec[0] == 0x42:
                self._sdt(sec[:need - 4])
            elif pid == self.pmt_pid and sec[0] == 2:
                self._pmt(sec[:need - 4])
        except IndexError:
            pass                          # a damaged table: the next one is along in a moment

    def text(self):
        """What the station writes about its transmission, or "". The narrowest send it every 10 s, if there is room."""
        return self.guide if time.time() - self.guide_at < 90 else ""

    def _guide_packet(self, p):
        """Sections of any length, one after another, also when one ends and the next begins in the same packet."""
        q = 5 + p[4] if p[3] & 0x20 else 4
        if q >= 188:
            return
        if p[1] & 0x40:
            start = q + 1 + p[q]
            if self.eit:
                self._guide_sections(self.eit + p[q + 1:start])
            self.eit = p[start:]
        elif self.eit:
            self.eit += p[q:]
        self.eit = self._guide_sections(self.eit)

    def _guide_sections(self, d):
        while len(d) >= 3 and d[0] != 0xFF:
            need = 3 + ((d[1] & 0x0F) << 8 | d[2])
            if len(d) < need:
                return d
            # present/following of this station, section 0: what is on now
            if d[0] == 0x4E and need > 17 and d[6] == 0 and d[5] & 1 and crc_good(d[:need]):
                try:
                    self._event(d[14:need - 4])
                except IndexError:
                    pass
            d = d[need:]
        return b""

    def _event(self, s):
        title, short, more = "", "", b""
        if len(s) >= 12:
            i, end = 12, 12 + ((s[10] & 0x0F) << 8 | s[11])
            while i + 2 <= min(end, len(s)):
                kind, d = s[i], s[i + 2:i + 2 + s[i + 1]]
                if kind == 0x4D and not title and not short:
                    n = d[3]
                    title, short = words(d[4:4 + n], 80), words(d[5 + n:5 + n + d[4 + n]], 250)
                elif kind == 0x4E:                         # the long text, in up to 16 pieces
                    n = 5 + d[4]
                    piece = d[n + 1:n + 1 + d[n]]
                    more += piece[1:] if more and piece[:1] == more[:1] and piece[:1] < b" " else piece
                i += 2 + s[i + 1]
        text = words(more, 1500) if more else short
        # A title that is only the callsign says nothing new.
        if title.upper() == self.service.upper():
            title = ""
        self.guide, self.guide_at = " \u2014 ".join(x for x in (title, text) if x), time.time()

    def _pat(self, s):
        for i in range(8, len(s) - 3, 4):
            if s[i] << 8 | s[i + 1]:
                self.pmt_pid = (s[i + 2] & 0x1F) << 8 | s[i + 3]
                return

    def _pmt(self, s):
        video = audio = ""
        self.streams = ""
        i = 12 + ((s[10] & 0x0F) << 8 | s[11])
        while i + 5 <= len(s):
            kind = s[i]
            n = (s[i + 3] & 0x0F) << 8 | s[i + 4]
            desc = s[i + 5:i + 5 + n]
            pid = (s[i + 1] & 0x1F) << 8 | s[i + 2]
            self.streams += " %02x[%s]" % (kind, desc.hex())
            before = audio
            if kind in VIDEO:
                self.video_pid = self.video_pid if video else pid
                video = video or VIDEO[kind]
            elif kind in AUDIO:
                audio = audio or AUDIO[kind]
            elif kind == 0x06:            # private data: named by its descriptors
                if b"AV01" in desc or self.maybe.get(pid):
                    self.video_pid = self.video_pid if video else pid
                    video = video or "AV1"
                elif b"Opus" in desc:
                    audio = audio or "Opus"
                elif desc[:1] == b"\x6a":
                    audio = audio or "AC3"
                else:
                    self.maybe.setdefault(pid)
            else:
                self.maybe.setdefault(pid)
            if audio and not before:
                self.audio_pid = pid
            i += 5 + n
        self.video, self.audio, self.have_pmt = video, audio, True

    def _sdt(self, s):
        i = 11
        while i + 5 <= len(s):
            end = i + 5 + ((s[i + 3] & 0x0F) << 8 | s[i + 4])
            d = i + 5
            while d + 2 <= end:
                if s[d] == 0x48:
                    pl = s[d + 3]
                    sl = s[d + 4 + pl]
                    self.provider = clean(s[d + 4:d + 4 + pl])
                    self.service = clean(s[d + 5 + pl:d + 5 + pl + sl])
                    self.have_sdt = True
                    return
                d += 2 + s[d + 1]
            i = end
