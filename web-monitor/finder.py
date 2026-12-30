"""Station finder for the DATV-OT web monitor: picks DATV stations out of a spectrum and measures
the LNB's frequency error from the QO-100 beacon's upper edge. GPL v3, M0CKE (DATV-OT)."""
import math

import numpy as np

RATES = [2000, 1500, 1000, 500, 333, 250, 125, 66, 35, 33, 25]     # kS
BEACON_MHZ, BEACON_KS = 10491.5, 1500
LIVE_LO, LIVE_HI = 10492.45, 10499.60                      # the band without the beacon, MHz
OPEN_DB = 2.5                                              # this far over the noise is a station


def smooth(v, n):
    if n < 2:
        return v
    pad = np.pad(v, (n // 2, n - 1 - n // 2), mode="edge")
    return np.convolve(pad, np.ones(n) / n, mode="valid")


def noise_floor(p, bin_khz, top=None):
    """The noise under each bin (dB): a low percentile of the spectrum around it, kept near the whole
    band's so a wide station is not noise. Only where the SDR hears properly: beyond its filter the
    level drops away, and counting that as noise would draw a hump of 10 dB just inside the edge. The
    same goes for what lies above bin `top`: past the transponder's end the noise is 3 dB lower."""
    db = 10 * np.log10(p + 1e-12)
    n = len(db)
    glob = np.percentile(db[n // 5:n - n // 5], 15)
    good = np.nonzero(smooth(db, 9) > glob - 3)[0]
    lo, hi = (int(good[0]), int(good[-1]) + 1) if len(good) > n // 2 else (0, n)
    if top is not None and top > lo + n // 3:
        hi = min(hi, top)
    step = max(1, int(50 / bin_khz))
    half = int(1250 / bin_khz)
    at = np.arange(lo, hi, step)
    loc = np.array([np.percentile(db[max(lo, i - half):min(hi, i + half + 1)], 15) for i in at])
    loc = np.clip(loc, glob - 3, glob + 2)
    # The 15th percentile of the noise reads a little low: bring it to the noise's middle.
    return smooth(np.interp(np.arange(n), at, loc), 4 * step) + 0.25


def station_shape(s, i, j, bin_khz):
    """Does the block in bins i..j look like a DATV signal: a flat top with steep sides? A hump of
    interference, or a slice of its slope, does not (and each one would keep a receiver busy)."""
    n = j - i + 1
    if n < 12:
        # Too narrow to tell: the roll-off of a 35 kS station takes up most of its 7 or 8 bins, and reads
        # as an uneven top (it was missed every other time, by where it fell on the bins).
        return True
    top = float(np.median(s[i:j + 1]))
    db = 10 * np.log10(smooth(s, max(3, n // 12))[i:j + 1] + 1e-3)
    core = db[n // 6:n - n // 6]
    x = np.linspace(-0.5, 0.5, len(core))
    tilt = abs(np.polyfit(x, core, 1)[0])
    if n < 18:
        pass                                               # 66 kS: likewise, only its steep sides tell
    elif tilt > 3.0 or np.percentile(core, 95) - np.percentile(core, 5) > 4.0:
        return False
    # DATV rolls off within 0.35 of its width at most; a rounded hump, and a slice of its slope, do
    # not: they are still well up a quarter of their width beyond the half power points.
    top = 10 ** (np.median(core) / 10) if n >= 18 else top
    block = smooth(s, 5)
    if n >= 18 and np.count_nonzero(block[i:j + 1] > 0.7 * top) < 0.8 * n:
        return False
    reach = max(10, int(0.3 * n))
    left, right = block[max(0, i - reach):i], block[j + 1:j + 1 + reach]
    # One steep side will do: on the other a neighbour may stand right beside it.
    return any(len(side) < 4 or side.min() < 0.33 * top for side in (left, right))


def narrow_width(s, i, j, bin_khz):
    """The symbol rate of a very narrow station, from its power: all of it over the power density of its flat
    top. Counting bins is too coarse to tell 25 kS from 33, and the wrong rate never locks."""
    a, b = max(0, i - 4), min(len(s), j + 5)
    top = float(np.sort(s[i:j + 1])[-3:].mean())
    return float(s[a:b].sum()) * bin_khz / top


def find_stations(p, f0_mhz, bin_khz, lo_mhz, hi_mhz):
    """p: power per bin (linear, averaged about 1.5 s), bin 0 at f0_mhz. Returns [(centre MHz, width kHz,
    level dB)], width at half power (= symbol rate), for stations centred inside lo..hi."""
    top = int((hi_mhz - 0.1 - f0_mhz) * 1000 / bin_khz)      # the transponder ends at 10499.5
    s = np.clip(smooth(p, 3) / 10 ** (noise_floor(p, bin_khz, top) / 10) - 1, 0, None)
    up = s > 10 ** (OPEN_DB / 10) - 1
    out = []

    def carve(a, b, depth=0):
        """Station(s) in bins a..b-1: the one at the peak, then whatever is left beside it."""
        # What is left beside a bigger block, with no gap between, must be wide enough to be a
        # station: thin strips there are the block's own slope.
        if (b - a) * bin_khz < (60 if depth else 18) or depth > 12:
            return
        part = smooth(s[a:b], 5) if b - a > 12 else s[a:b]
        k = a + int(np.argmax(part))
        half = part[k - a] / 2.2
        i, j = k, k
        miss = max(1, int(12 / bin_khz))                   # a notch this narrow is ripple, not a gap
        while True:
            w = s[max(a, i - miss):i]
            hit = np.nonzero(w >= half)[0]
            if not len(hit):
                break
            i = max(a, i - miss) + int(hit[0])
        while True:
            w = s[j + 1:min(b, j + 1 + miss)]
            hit = np.nonzero(w >= half)[0]
            if not len(hit):
                break
            j = j + 1 + int(hit[-1])
        width = (j - i + 1) * bin_khz
        centre = f0_mhz + (i + j) / 2.0 * bin_khz / 1000
        level = float(np.median(s[i:j + 1]))
        # A bare carrier is under 20 kHz wide here, 25 kS a little over; and what is this narrow must also be clear of the noise.
        narrow = width < 80 and (width < 21 or level < 1.6)
        if not narrow and width >= (60 if depth else 18) and lo_mhz <= centre <= hi_mhz and station_shape(s, i, j, bin_khz):
            if width < 60:
                width = narrow_width(s, i, j, bin_khz)
            out.append((centre, width, 10 * math.log10(level + 1e-9)))
        skirt = int(0.2 * width / bin_khz) + 2             # its roll-off belongs to it
        carve(a, i - skirt, depth + 1)
        carve(j + 1 + skirt, b, depth + 1)

    edges = np.diff(np.concatenate([[0], up.astype(np.int8), [0]]))
    for a, b in zip(np.nonzero(edges == 1)[0], np.nonzero(edges == -1)[0]):
        carve(int(a), int(b))
    return sorted(out)


def rate_order(width_khz):
    """Symbol rates to try for a station this wide, the likeliest first."""
    return sorted(RATES, key=lambda r: abs(math.log(width_khz / r)))


def beacon_error_khz(p, f0_mhz, bin_khz):
    """How far the beacon is from where it should be, or None. Its upper edge is used: with the SDR
    centred on the band its lower one is out where the SDR's own filter falls away."""
    # One noise level for all of it: a floor that follows the beacon up would move the edge.
    s = np.clip(smooth(p, 5) / 10 ** (float(np.median(noise_floor(p, bin_khz))) / 10) - 1, 0, None)
    edge = BEACON_MHZ + BEACON_KS / 2000.0
    a = max(0, int((edge - 0.65 - f0_mhz) * 1000 / bin_khz))
    b = min(len(s) - 1, int((edge + 0.65 - f0_mhz) * 1000 / bin_khz))
    need, gap = int(700 / bin_khz), max(2, int(160 / bin_khz))
    best = None
    for i in range(max(a, need), b - gap):
        left = s[i - need:i]
        top = np.median(left)
        if top < 1.0 or not s[i] < top / 2 <= s[i - 1]:
            continue
        # Up without a break to its left, and down again just after: the beacon's edge.
        if np.mean(left[:-3] > top / 3) > 0.97 and np.mean(s[i + gap // 2:i + gap]) < top / 4:
            best = i
            break
    if best is None:
        return None
    top = np.median(s[best - need:best])
    frac = (s[best - 1] - top / 2) / max(1e-9, s[best - 1] - s[best])
    return (f0_mhz + (best - 1 + frac) * bin_khz / 1000 - edge) * 1000


def beacon_level(p, f0_mhz, bin_khz):
    """The beacon's height over the noise, dB, measured as a station's is: near its upper edge, which is
    all that the SDR's filter leaves of it. Right only with the SDR's passband taken out before."""
    s = np.clip(smooth(p, 3) / 10 ** (float(np.median(noise_floor(p, bin_khz))) / 10) - 1, 0, None)
    a, b = (int((m - f0_mhz) * 1000 / bin_khz) for m in (BEACON_MHZ + 0.35, BEACON_MHZ + 0.6))
    if a < 0 or b - a < 10:
        return None
    top = float(np.median(s[a:b]))
    return 10 * math.log10(top) if top > 1 else None


class Track:
    """One station on the band, followed from frame to frame."""
    serial = 0

    def __init__(self, f, w, level, now):
        Track.serial += 1
        self.id = Track.serial
        self.mhz, self.width, self.level = f, w, level
        self.first = self.last = now
        self.tries = 0
        self.retry_at = 0.0
        self.failed = None                                 # its level when nothing decoded
        self.sr = None                                     # the symbol rate that decoded, once known
        self.rx = None

    def doubtful(self):
        """Weak, and nothing in it decodes: more likely a hump of the band's noise than a station."""
        return self.tries > 0 and self.sr is None and self.level < 4.0

    def update(self, f, w, level, now):
        self.mhz += 0.3 * (f - self.mhz)
        self.width += 0.3 * (w - self.width)
        self.level += 0.3 * (level - self.level)
        self.last = now


def follow(tracks, found, now, forget=10.0):
    """Match this frame's stations to the known ones; returns the updated list."""
    left = list(tracks)
    for f, w, level in found:
        near = [t for t in left if abs(t.mhz - f) * 1000 < max(20.0, 0.3 * t.width) and 0.55 < w / t.width < 1.8]
        if near:
            t = min(near, key=lambda t: abs(t.mhz - f))
            t.update(f, w, level, now)
            left.remove(t)
        else:
            tracks = tracks + [Track(f, w, level, now)]
    return [t for t in tracks if now - t.last < forget or t.rx is not None]
