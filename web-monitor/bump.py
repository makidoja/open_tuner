#!/usr/bin/env python3
"""Is the hump near the top of the band the SDR's own filter, or does it come in on the cable?
The SDR listens twice: centred where the monitor has it, and centred on the hump. A fault of the SDR's
filter moves with the SDR; anything on the cable stays on its frequency. Changes no settings.
The monitor must not be using the SDR:
    systemctl --user stop datv-ot-web; python3 bump.py; systemctl --user start datv-ot-web
GPL v3, M0CKE (DATV-OT)."""
import os
import sys

import numpy as np

import calibrate
import monitor

HUMP = 10499.0


def main():
    load = lambda n: monitor.load_json(os.path.join(monitor.CONF_DIR, n), {})
    conf = dict(monitor.DEFAULTS, **load("settings.json"))
    lnb = float(load("lnb.json").get("lnb_error_khz", 0.0))
    steps = np.arange(10496.6, 10501.6, 0.2)
    rows = []
    for centre in (monitor.HOME_MHZ, HUMP):
        print("listening, SDR centred on %.1f MHz..." % centre, flush=True)
        iq = calibrate.capture(monitor.tool("soapy_rx.py"), (centre - conf["lnb_lo_mhz"]) * 1e6 + lnb * 1e3, conf)
        db = calibrate.spectrum(iq)
        at = centre + (np.arange(len(db)) - len(db) / 2 + 0.5) * 10.0 / len(db)
        v = np.array([np.median(db[abs(at - s) <= 0.1]) if abs(s - centre) <= 3.7 else np.nan for s in steps])
        rows.append(v)
    a, b = rows
    quiet = (steps > 10496.5) & (steps < 10498.1)
    b = b + np.median((a - b)[quiet])                      # the two gains, compared where both hear well
    base = np.nanmin(np.minimum(a, b)[quiet])
    a, b = a - base, b - base
    print("\n   MHz      as now   centred on the hump   (dB over the lowest noise)")
    for s, x, y in zip(steps, a, b):
        print("  %8.1f   %6s   %6s   %s" % (s, "" if np.isnan(x) else "%.1f" % x, "" if np.isnan(y) else "%.1f" % y,
                                           "" if np.isnan(y) else "#" * int(round(max(0, y) * 4))))
    top = (steps > 10498.7) & (steps < 10499.5)
    now, moved = float(np.median(a[top])), float(np.median(b[top]))
    print("\n  Around 10499: %.1f dB as now, %.1f dB with the SDR centred there." % (now, moved))
    if now < 1.5:
        print("  No hump to speak of at the moment: try again when it shows.")
    elif moved < 0.4 * now:
        print("  => It goes away when the SDR moves: it is the SDR (its filter).")
    elif moved > 0.7 * now:
        print("  => It stays on its frequency: it comes in on the cable (or a station is on there now: look at the page).")
    else:
        print("  => Some of each.")


if __name__ == "__main__":
    sys.exit(main())
