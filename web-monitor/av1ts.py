"""AV1 in a transport stream, as a Matroska stream that ffmpeg can read.

ffmpeg does not know AV1 in MPEG-TS (private data, stream type 0x06): it finds the sound and no picture.
This takes the AV1 frames and the sound out of the packets and writes them as live Matroska.
After Av1TsToMatroska in DH1RK's OpenTuner (https://github.com/DH1RK/open_tuner, GPL-3.0), as DATV-OT uses it.
Also reads the start code form of the AOM draft. GPL v3, M0CKE (DATV-OT)."""
import collections
import struct

WRAP = 1 << 33
AAC_RATES = (96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350)
MP2_1 = (0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384)
MP3_1 = (0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320)
MP23_2 = (0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160)
SOUNDS = ("AAC", "MP2", "Opus")                            # what sound() takes apart


def leb128(d, p):
    size = 0
    for i in range(8):
        b = d[p]
        p += 1
        size |= (b & 0x7F) << (7 * i)
        if not b & 0x80:
            break
    return size, p


def put_leb128(n):
    out = bytearray()
    while True:
        out.append(n & 0x7F | (0x80 if n > 0x7F else 0))
        n >>= 7
        if not n:
            return bytes(out)


def obus(d):
    """The OBUs of one PES, each with a size field, without the temporal delimiters: [(type, bytes)].
    ValueError or IndexError if it is not AV1 or is damaged."""
    out = []
    if d[:3] == b"\0\0\1":                                 # start codes, with emulation prevention
        for part in d.split(b"\0\0\1")[1:]:
            part = part.rstrip(b"\0").replace(b"\0\0\3", b"\0\0")
            if not part or part[0] & 0x80:
                raise ValueError("no OBU")
            head = 2 if part[0] & 4 else 1
            body = part[head:]
            if part[0] & 2:
                n, p = leb128(part, head)
                body = part[p:p + n]
            out.append((part[0] >> 3 & 15, bytes([part[0] | 2]) + part[1:head] + put_leb128(len(body)) + body))
    else:
        p = 0
        while p < len(d):
            start, h = p, d[p]
            if h & 0x80 or not h & 2:
                raise ValueError("no OBU")
            n, p = leb128(d, p + (2 if h & 4 else 1))
            p += n
            if p > len(d):
                raise ValueError("cut short")
            out.append((h >> 3 & 15, d[start:p]))
    return [o for o in out if o[0] not in (2, 15)]


def looks_av1(d):
    """The first bytes of a PES: a temporal delimiter, then an OBU that can follow it."""
    if d[:4] == b"\0\0\1\x12" or d[:4] == b"\0\0\1\x10":
        return True
    return len(d) > 2 and d[0] == 0x12 and d[1] == 0 and not d[2] & 0x80 and bool(d[2] & 2) and d[2] >> 3 & 15 in (1, 3, 5, 6, 7)


class Bits:
    def __init__(self, d):
        self.v, self.left = int.from_bytes(d, "big"), len(d) * 8

    def __call__(self, n):
        self.left -= n
        if self.left < 0:
            raise ValueError("cut short")
        return self.v >> self.left & ((1 << n) - 1)


def sequence(obu):
    """(width, height, the 3 bytes of the configuration) from a sequence header OBU."""
    _, p = leb128(obu, 2 if obu[0] & 4 else 1)
    b = Bits(obu[p:])
    profile, _, reduced = b(3), b(1), b(1)
    level = tier = 0
    if reduced:
        level = b(5)
    else:
        model = delay = 0
        if b(1):
            b(64)
            if b(1):
                zeros = 0
                while not b(1):
                    zeros += 1
                b(zeros)
            model = b(1)
            if model:
                delay = b(5) + 1
                b(42)
        display = b(1)
        for i in range(b(5) + 1):
            b(12)
            lv = b(5)
            ti = b(1) if lv > 7 else 0
            if i == 0:
                level, tier = lv, ti
            if model and b(1):
                b(2 * delay + 1)
            if display and b(1):
                b(4)
    wb, hb = b(4) + 1, b(4) + 1
    return b(wb) + 1, b(hb) + 1, bytes([profile << 5 | level, tier << 7 | 0x0C, 0])


def num(n):
    return n.to_bytes(max(1, (n.bit_length() + 7) // 8), "big")


def el(ident, data):
    n, k = len(data), 1
    while n >= (1 << 7 * k) - 1:
        k += 1
    return num(ident) + (n | 1 << 7 * k).to_bytes(k, "big") + data


UNKNOWN = b"\x01" + b"\xff" * 7


class Av1ToMkv:
    """feed(TS packets) -> Matroska bytes. sound: "AAC", "MP2", "Opus" or "" for none."""

    def __init__(self, video_pid, audio_pid, sound, step=3600):
        self.pids = {video_pid: "v"}
        self.sound = sound if sound in SOUNDS and audio_pid else ""
        if self.sound:
            self.pids[audio_pid] = "a"
        self.pes, self.cc = {}, {}
        self.header = False
        self.track = None                                  # the sound's Matroska track, once its first frame is seen
        self.waiting = []                                  # the first pictures, held until the sound is known
        self.carry, self.carry_t = b"", None
        self.base = self.last = None                       # the clock: first and latest video time, 90 kHz
        self.shift = 0
        self.heard = -1                                    # time of the latest sound: it only goes forward
        self.cluster = None
        self.step = step                                   # between two pictures, followed as it goes
        self.raw = None                                    # the latest picture's time as it was sent
        self.gaps = collections.deque(maxlen=50)
        self.lost = False                                  # pictures are missing before the next one
        self.marks = False                                 # each picture begins with a temporal delimiter
        self.held = b""                                    # headers sent ahead of their picture
        self.dropped = self.frames = self.leaps = self.untimed = 0

    def feed(self, data):
        self.out = []
        for i in range(0, len(data) - 187, 188):
            kind = self.pids.get((data[i + 1] & 0x1F) << 8 | data[i + 2])
            if kind and data[i] == 0x47:
                self._packet(kind, data[i:i + 188])
        return b"".join(self.out)

    def _packet(self, kind, p):
        if not p[3] & 0x10:
            return
        cc, was = p[3] & 15, self.cc.get(kind)
        self.cc[kind] = cc
        if cc == was:
            return                                         # sent twice
        q = 4 + (1 + p[4] if p[3] & 0x20 else 0)
        got = self.pes.get(kind)
        if p[1] & 0x40:
            self._done(kind)
            self.pes[kind] = bytearray(p[q:]) if p[q:q + 3] == b"\0\0\1" and not p[1] & 0x80 else None
        elif got is not None:
            if p[1] & 0x80 or (was is not None and cc != (was + 1) & 15):
                self.pes[kind] = None                      # a piece is missing: the whole frame goes
                self._lose(kind)
                return
            got += p[q:]
        got = self.pes.get(kind)
        if got and len(got) > 6:
            n = got[4] << 8 | got[5]
            if n and len(got) >= n + 6:
                self._done(kind)

    def _done(self, kind):
        d, self.pes[kind] = self.pes.get(kind), None
        if not d or len(d) < 14:
            return
        n = d[4] << 8 | d[5]
        if n:
            if len(d) < n + 6:
                return self._lose(kind)
            del d[n + 6:]
        b = d[9:14]
        t = None if not d[7] & 0x80 else (b[0] >> 1 & 7) << 30 | b[1] << 22 | b[2] >> 1 << 15 | b[3] << 7 | b[4] >> 1
        body = bytes(d[9 + d[8]:])
        try:
            if kind == "v":
                self._video(body, t)
            elif t is not None:
                self._audio(body, t)
        except (ValueError, IndexError):
            self._lose(kind)

    def _lose(self, kind):
        self.dropped += 1
        if kind == "v":
            self.lost = True

    def _near(self, t):
        """t on the video's running clock, past the wraps of the 33 bits."""
        t += self.shift
        if self.last is not None:
            t += round((self.last - t) / WRAP) * WRAP
        return t

    def _clock(self, sent):
        """The time for this picture. Transmitters send uneven times, some out of order or none at all: taken as
        they are, pictures get repeated and left out. So the pictures go at an even pace that follows the sent times."""
        if sent is None:
            self.untimed += 1
            if self.last is None:
                self.base = 0
                return 0
            self.raw = None if self.raw is None else self.raw + round(self.step)
            return self.last + round(self.step)
        if self.last is None:
            self.base = self.raw = sent
            return sent
        t = self._near(sent)
        expect = self.last + self.step
        off = t - expect
        if abs(off) > 90000 or (self.raw is None and self.untimed):
            # The clock leapt (a glitch, a restart, a long fade): carry on smoothly.
            self.leaps += self.raw is not None
            self.shift += round(expect - t)
            self.raw, self.lost = round(expect), False
            return round(expect)
        if not self.lost and self.raw is not None:
            gap = t - self.raw
            if -9000 < gap < 18000:
                self.gaps.append(gap)
                if len(self.gaps) >= 12:
                    self.step = min(18000, max(1400, sum(self.gaps) / len(self.gaps)))
        self.raw = t
        if self.lost:
            expect += max(0, round(off / self.step)) * self.step   # that many pictures are missing
            off = t - expect
        self.lost = False
        return round(max(self.last + self.step / 2, expect + off * 0.08))

    def _video(self, d, t):
        unit = obus(d)
        if not unit:
            return
        seq = next((o for k, o in unit if k == 1), None)
        if self.last is None and seq is None:
            return                                         # begins in the middle: wait for a whole picture
        frame = self.held + b"".join(o for _, o in unit)
        self.held = b""
        if not any(k in (3, 4, 6) for k, _ in unit):
            self.held = frame if len(frame) < 65536 else b""   # no picture in it yet: goes with the next
            return
        mark = d[:1] == b"\x12" or d[:4] in (b"\0\0\1\x10", b"\0\0\1\x12")
        self.marks = self.marks or mark
        if self.last is not None and self.marks and not mark:
            t = self.last                                  # the rest of the same picture
        else:
            t = self.last = self._clock(t)
            self.frames += 1
        if self.header:
            return self._block(1, t, seq is not None, frame)
        if seq is not None and not self.waiting:
            self.seq = seq
        self.waiting.append((t, seq is not None, frame))
        if not self.sound or self.track or t - self.base > 180000:
            self._begin()

    def _begin(self):
        w, h, conf = sequence(self.seq)
        tracks = el(0xAE, el(0xD7, num(1)) + el(0x73C5, num(1)) + el(0x83, num(1)) + el(0x9C, num(0)) + el(0x86, b"V_AV1") +
                    el(0x63A2, b"\x81" + conf + self.seq) + el(0xE0, el(0xB0, num(w)) + el(0xBA, num(h))))
        self.out.append(el(0x1A45DFA3, el(0x4286, num(1)) + el(0x42F7, num(1)) + el(0x42F2, num(4)) + el(0x42F3, num(8)) +
                           el(0x4282, b"matroska") + el(0x4287, num(4)) + el(0x4285, num(2))) + num(0x18538067) + UNKNOWN +
                        el(0x1549A966, el(0x2AD7B1, num(1000000)) + el(0x4D80, b"DATV-OT") + el(0x5741, b"DATV-OT")) +
                        el(0x1654AE6B, tracks + (self.track or b"")))
        self.header = True
        for t, key, frame in self.waiting:
            self._block(1, t, key, frame)
        self.waiting = []

    def _block(self, track, t, key, frame):
        ms = max(0, (t - self.base) // 90)
        rel = None if self.cluster is None else ms - self.cluster
        if rel is None or (track == 1 and (key or rel > 2000)) or not -30000 < rel < 30000:
            self.cluster, rel = ms, 0
            self.out.append(num(0x1F43B675) + UNKNOWN + el(0xE7, num(ms)))
        self.out.append(el(0xA3, bytes([0x80 | track]) + rel.to_bytes(2, "big", signed=True) + (b"\x80" if key else b"\0") + frame))

    # ---- sound

    def _audio(self, d, t):
        t = self._near(t)
        start, d = len(self.carry), self.carry + d
        when, used = self.carry_t, False
        p = 0
        frame = {"AAC": self._aac, "MP2": self._mpeg, "Opus": self._opus}[self.sound]
        while p < len(d):
            try:
                f = frame(d, p)
            except IndexError:
                break                                      # goes on in the next PES
            if f is None:
                p += 1
                continue
            skip, size, samples, rate, channels, codec, private = f
            if p + skip + size > len(d):
                break
            if not used and p >= start:
                when, used = t, True
            if when is not None:
                if not self.track:
                    self.track = el(0xAE, el(0xD7, num(2)) + el(0x73C5, num(2)) + el(0x83, num(2)) + el(0x9C, num(0)) +
                                    el(0x86, codec) + (el(0x63A2, private) if private else b"") +
                                    (el(0x56BB, num(80000000)) if codec == b"A_OPUS" else b"") +
                                    el(0xE1, el(0xB5, struct.pack(">d", rate)) + el(0x9F, num(channels))))
                    if self.waiting:
                        self._begin()
                # Far from the picture, as after a leap of the clock before the next picture: not used.
                if self.header and self.track and self.base <= when and abs(when - self.last) < 270000 and when > self.heard:
                    self.heard = when
                    self._block(2, when, True, d[p + skip:p + skip + size])
                when += samples * 90000 // rate
            p += skip + size
        self.carry, self.carry_t = d[p:] if len(d) - p < 65536 else b"", when

    @staticmethod
    def _aac(d, p):
        if d[p] != 0xFF or d[p + 1] & 0xF6 != 0xF0:
            return None
        ri, size = d[p + 2] >> 2 & 15, (d[p + 3] & 3) << 11 | d[p + 4] << 3 | d[p + 5] >> 5
        head = 7 if d[p + 1] & 1 else 9
        if ri >= len(AAC_RATES) or size <= head:
            return None
        ch = (d[p + 2] & 1) << 2 | d[p + 3] >> 6
        asc = ((d[p + 2] >> 6) + 1) << 11 | ri << 7 | ch << 3
        return head, size - head, 1024, AAC_RATES[ri], ch or 2, b"A_AAC", asc.to_bytes(2, "big")

    @staticmethod
    def _mpeg(d, p):
        if d[p] != 0xFF or d[p + 1] & 0xE0 != 0xE0:
            return None
        ver, layer, bi, ri = d[p + 1] >> 3 & 3, 4 - (d[p + 1] >> 1 & 3), d[p + 2] >> 4, d[p + 2] >> 2 & 3
        if ver == 1 or layer not in (2, 3) or bi in (0, 15) or ri == 3:
            return None
        rate = (44100, 48000, 32000)[ri] >> {3: 0, 2: 1, 0: 2}[ver]
        kbps = (MP23_2 if ver != 3 else MP2_1 if layer == 2 else MP3_1)[bi]
        samples = 1152 if layer == 2 or ver == 3 else 576
        size = samples // 8 * kbps * 1000 // rate + (d[p + 2] >> 1 & 1)
        return 0, size, samples, rate, 1 if d[p + 3] >> 6 == 3 else 2, b"A_MPEG/L%d" % layer, b""

    @staticmethod
    def _opus(d, p):
        if d[p] != 0x7F or d[p + 1] & 0xE0 != 0xE0:
            return None
        flags, q, size = d[p + 1], p + 2, 0
        while True:
            size += d[q]
            q += 1
            if d[q - 1] != 255:
                break
        q += (2 if flags & 16 else 0) + (2 if flags & 8 else 0)
        if flags & 4:
            q += 1 + d[q]
        if not size:
            return None
        conf, code = d[q] >> 3, d[q] & 3
        one = ((480, 960, 1920, 2880)[conf & 3] if conf < 12 else 480 << (conf & 1) if conf < 16 else 120 << (conf & 3))
        count = 1 if code == 0 else 2 if code < 3 else max(1, d[q + 1] & 63)
        ch = 2
        return q - p, size, one * count, 48000, ch, b"A_OPUS", b"OpusHead\x01\x02\0\0\x80\xbb\0\0\0\0\0"
