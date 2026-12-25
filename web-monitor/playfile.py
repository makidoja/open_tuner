#!/usr/bin/env python3
"""Play a signed 16-bit I/Q file to stdout at its real speed, over and over (tests without the SDR).
GPL v3, M0CKE (DATV-OT)."""
import sys
import time

path, rate = sys.argv[1], float(sys.argv[2])
BLOCK = 1 << 18
due = time.monotonic()
try:
    with open(path, "rb") as f:
        while True:
            d = f.read(BLOCK)
            if len(d) < BLOCK:
                f.seek(0)
                continue
            sys.stdout.buffer.write(d)
            due += BLOCK / 4 / rate
            wait = due - time.monotonic()
            if wait > 0:
                time.sleep(wait)
            elif wait < -1:
                due = time.monotonic()
except BrokenPipeError:
    sys.stderr.close()
