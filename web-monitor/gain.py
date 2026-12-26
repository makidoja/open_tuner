#!/usr/bin/env python3
"""Find the SDR gain that receives best, measured on the QO-100 beacon (always there, always the same).

For each gain it measures how far the beacon stands above the noise beside it. That is the MER every
station can hope for, so the best gain for the beacon is the best for all. Run ./setup.sh gain, with
the LNB connected and the monitor's page closed or not: the monitor pauses for two minutes.
GPL v3, M0CKE (DATV-OT)."""
import json
import os
import subprocess
import sys

import numpy as np

FS = 10_000_000
CENTRE = 10493.6                         # the beacon and quiet space both well inside the SDR's filter


def snr_db(iq):
    """The beacon over the noise, dB (S/N in its own bandwidth), and the level, dBFS."""
    n = 2000                                               # 5 kHz bins
    x = iq[: len(iq) // n * n].reshape(-1, n)
    p = (np.abs(np.fft.fftshift(np.fft.fft(x * np.hanning(n), axis=1), axes=1)) ** 2).mean(0)
    f = CENTRE + (np.arange(n) - n / 2) * FS / n / 1e6
    # The beacon: the widest strong block near 10491.5, wherever the LNB has put it (within 0.4 MHz).
    best = 0.0
    for c in np.arange(10491.1, 10491.9, 0.02):
        best = max(best, float(np.median(p[np.abs(f - c) < 0.4])))
    quiet = p[(np.abs(f - CENTRE) < 3.4) & (np.abs(f - CENTRE) > 0.05)]
    k = len(quiet) // 20                                   # stations come and go: the quietest 100 kHz stretches
    parts = np.sort(np.array([np.median(quiet[i:i + 20]) for i in range(0, k * 20, 20)]))
    noise = float(np.mean(parts[: max(3, k // 8)]))
    level = 10 * np.log10(float(np.mean(np.abs(iq) ** 2)) / 32768 ** 2 + 1e-12)
    peak = 20 * np.log10(float(np.max(np.abs(np.concatenate([iq.real[:4_000_000], iq.imag[:4_000_000]])))) / 32768 + 1e-9)
    return 10 * np.log10(max(1e-3, best / noise - 1)), level, peak


def capture(tool, conf, lnb_khz, lna, gr):
    hz = (CENTRE - conf["lnb_lo_mhz"]) * 1e6 + lnb_khz * 1e3
    cmd = [sys.executable, tool, "--driver", "sdrplay", "-f", "%.0f" % hz, "-s", str(FS), "--lna-state", str(lna)]
    if gr is not None:
        cmd += ["--if-gr", str(gr)]
    if conf["device"]:
        cmd += ["-d", str(conf["device"])]
    p = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    try:
        p.stdout.read(60_000_000)
        d = np.frombuffer(p.stdout.read(80_000_000), np.int16).astype(np.float32)
    finally:
        p.terminate()
        p.stdout.close()
        p.wait()
    return d[0::2] + 1j * d[1::2] if len(d) >= 30_000_000 else None


def run(conf, tool, lnb_khz, settings):
    seen = {}

    def look(lna, gr):
        if (lna, gr) not in seen:
            iq = capture(tool, conf, lnb_khz, lna, gr)
            if iq is None:
                seen[lna, gr] = -99.0
            else:
                snr, level, peak = snr_db(iq)
                over = peak > -0.5
                print("  lna_state %d, IF reduction %s: beacon %.2f dB over the noise, level %.0f dBFS, peak %.0f%s"
                      % (lna, "auto" if gr is None else "%2d dB" % gr, snr, level, peak,
                         "  OVERLOADED" if over else ""), flush=True)
                seen[lna, gr] = -50.0 if over else snr
        return seen[lna, gr]

    was = look(conf["lna_state"], conf["if_gr"])
    if was < 0:
        sys.exit("The beacon was not found: is the LNB connected and powered?")
    for lna in (0, 1, 2, 3):
        for gr in (25, 35, 45, 55):
            look(lna, gr)
    (lna, gr), _ = max(((k, v) for k, v in seen.items() if k[1] is not None), key=lambda kv: kv[1])
    for d in (-5, 5):
        if 20 <= gr + d <= 59:
            look(lna, gr + d)
    top = max(seen.values())
    # Among those as good as the best (0.1 dB), the one with the most room before overload.
    lna, gr = max((k for k, v in seen.items() if v >= top - 0.1), key=lambda k: (k[1] is None, k[1] or 0, k[0]))
    print("  Best: lna_state %d, IF reduction %s: %.2f dB. Before: %.2f dB." %
          (lna, "auto" if gr is None else "%d dB" % gr, seen[lna, gr], was))
    if seen[lna, gr] < was + 0.15:
        print("  OK    the gain was already as good as it gets: nothing changed")
        return
    data = json.load(open(settings))
    data["lna_state"], data["if_gr"] = lna, gr
    with open(settings + ".new", "w") as f:
        json.dump(data, f, indent=2)
    os.replace(settings + ".new", settings)
    print("  OK    saved: every station should gain about %.1f dB of MER" % (seen[lna, gr] - was))
