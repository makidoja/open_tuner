#!/usr/bin/env python3
"""Measure the SDR's own passband (its filter is not flat: some RSPs lift the noise by many dB about
3.5 MHz either side of the centre) so that monitor.py can take it out of the spectrum.

The same band is taken in with the SDR centred on several frequencies. What moves with the SDR is its
filter; what stays put is the satellite. Stations on the air do no harm. Takes about a minute.
Run it with ./setup.sh calibrate (the monitor must not be using the SDR).   GPL v3, M0CKE (DATV-OT).
"""
import json
import subprocess
import sys

import numpy as np

FS = 10_000_000
BINS = 250                               # 40 kHz each
SHIFTS = [0, 10, -10, 20, -20, 30, -30, 40, -40]     # SDR centres, in bins


def spectrum(iq):
    """dB per 40 kHz bin, lowest first; spikes (up to a few kHz wide) left out."""
    n = 2000
    x = iq[: len(iq) // n * n].reshape(-1, n)
    s = (np.abs(np.fft.fftshift(np.fft.fft(x * np.hanning(n), axis=1), axes=1)) ** 2).mean(0)
    return 10 * np.log10(np.median(s.reshape(BINS, n // BINS), axis=1) + 1e-9)


def separate(levels, shifts):
    """levels[k][i]: capture k, bin i. Splits them into the SDR's response R[i] (dB, 0 in the middle)
    and the band; stations that came or went between captures are outvoted."""
    k_n, m = len(shifts), max(abs(s) for s in shifts)
    use = [i for i in range(4, BINS - 4) if abs(i - BINS // 2) > 1]      # not the edges, nor the zero-IF spike
    n_s = BINS + 2 * m
    rows, rhs = [], []
    for k, sh in enumerate(shifts):
        for i in use:
            rows.append((i, BINS + i + sh + m, BINS + n_s + k))
            rhs.append(levels[k][i])
    rhs = np.array(rhs)
    unknowns = BINS + n_s + k_n
    a = np.zeros((len(rows), unknowns))
    for r, cols in enumerate(rows):
        a[r, list(cols)] = 1
    ties, x = [], np.arange(BINS) - BINS / 2
    for i in range(1, BINS - 1):                           # the filter is smooth
        t = np.zeros(unknowns)
        t[i - 1:i + 2] = [1, -2, 1]
        ties.append(t * 1.5)
    mid = np.abs(x) < 60                                   # flat and level in the middle: the one thing assumed
    for w in (mid.astype(float), mid * x / 30):
        t = np.zeros(unknowns)
        t[:BINS] = w
        ties.append(t)
    ties.append(np.eye(unknowns)[BINS + n_s] * 10)
    ties = np.array(ties)
    weight = np.ones(len(rhs))
    for _ in range(12):
        full = np.vstack([a * weight[:, None], ties, np.eye(unknowns) * 1e-4])
        sol = np.linalg.lstsq(full, np.concatenate([rhs * weight, np.zeros(len(ties) + unknowns)]), rcond=None)[0]
        err = np.abs(rhs - a @ sol)
        weight = np.sqrt(1 / np.maximum(1, err / 0.4))
    return sol[:BINS], float(np.median(err))


def capture(tool, centre_hz, conf):
    cmd = [sys.executable, tool, "--driver", "sdrplay", "-f", "%.0f" % centre_hz, "-s", str(FS),
           "--lna-state", str(conf["lna_state"])]
    if conf["if_gr"] is not None:
        cmd += ["--if-gr", str(conf["if_gr"])]
    if conf["device"]:
        cmd += ["-d", str(conf["device"])]
    p = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    try:
        p.stdout.read(60_000_000)                          # 1.5 s for the gain to settle
        d = np.frombuffer(p.stdout.read(60_000_000), np.int16).astype(np.float32)
    finally:
        p.terminate()
        p.stdout.close()
        err = p.stderr.read().decode(errors="replace")
        p.wait()
    if len(d) < 40_000_000 // 2:
        sys.exit("The SDR gave no signal:\n" + "\n".join(err.strip().splitlines()[-4:]))
    return d[0::2] + 1j * d[1::2]


def run(conf, tool, centre_hz, path):
    levels = []
    for k, sh in enumerate(SHIFTS):
        print("  measuring %d of %d" % (k + 1, len(SHIFTS)), flush=True)
        levels.append(spectrum(capture(tool, centre_hz + sh * FS / BINS, conf)))
    r, err = separate(levels, SHIFTS)
    at = (np.arange(BINS) - BINS / 2 + 0.5) * FS / BINS / 1e6
    for mhz in (-4, -3.5, -3, -2, 0, 2, 3, 3.5, 4):
        print("  %+5.1f MHz from the middle: %+5.1f dB" % (mhz, r[int(np.argmin(np.abs(at - mhz)))]))
    if err > 1.0:
        sys.exit("The measurements do not agree with each other (%.1f dB): nothing saved, please try again." % err)
    with open(path, "w") as f:
        json.dump({"fs": FS, "db": [round(float(v), 2) for v in r]}, f)
    print("  OK    saved (agreement %.2f dB)" % err)
