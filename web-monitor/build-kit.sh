#!/bin/sh
# Build the DATV-OT web monitor kit for 64-bit Linux: the channel splitter, s2rx (OnAir's DVB-S/S2
# receiver), and the monitor itself.   sh web-monitor/build-kit.sh [output-dir]
# Needs gcc, g++ (C++20), git and FFTW (sudo apt install libfftw3-dev). The PC that runs it needs a CPU with AVX2 (Intel 2013 or later).
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
OUT=${1:-$HERE/out}
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
KIT="$WORK/datv-ot-web-monitor"
mkdir -p "$KIT/web" "$OUT"
gcc -O3 -march=x86-64-v3 -ffast-math -pthread -static -o "$KIT/split" "$HERE/split.c" -lfftw3f -lm
sh "$HERE/../sdr/s2rx/build.sh" "$WORK/s2rx" -static
cp "$WORK/s2rx/s2rx" "$HERE/../sdr/soapy_rx.py" "$HERE/monitor.py" "$HERE/finder.py" "$HERE/calibrate.py" "$HERE/gain.py" "$HERE/bump.py" "$HERE/tsinfo.py" "$HERE/av1ts.py" "$HERE/seen.py" "$HERE/feed.py" "$HERE/playfile.py" \
   "$HERE/README.md" "$HERE/setup.sh" "$HERE/datv-ot-web.service" "$HERE/../LICENSE" "$KIT/"
cp -r "$WORK/s2rx/onair-licence" "$KIT/"
cp "$HERE"/web/* "$KIT/web/"
chmod +x "$KIT/setup.sh" "$KIT/monitor.py" "$KIT/split" "$KIT/s2rx" "$KIT/soapy_rx.py"
# The relay for the public server: plain Python, nothing to build.
mkdir -p "$WORK/datv-ot-relay/web"
cp "$HERE"/vps/* "$HERE/../LICENSE" "$WORK/datv-ot-relay/"
cp "$HERE"/web/* "$WORK/datv-ot-relay/web/"
tar -C "$WORK" -czf "$OUT/datv-ot-relay.tar.gz" datv-ot-relay
tar -C "$WORK" -czf "$OUT/datv-ot-web-monitor-linux-x64.tar.gz" datv-ot-web-monitor
echo "built $OUT/datv-ot-web-monitor-linux-x64.tar.gz"
