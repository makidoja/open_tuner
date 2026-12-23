#!/bin/sh
# Build the DATV-OT SDR kit (virtual Winter Hill) from source:
#   leandvb   pabr/leansdr "work" branch @ 84c59e1, with DVB-S2 (-DLEANSDR_EXTENSIONS) and our patch
#             (correct QPSK 1/3 LDPC table; LDPC helper batch size from LEANDVB_LDPC_BATCH)
#   ldpc_tool from SDRangel's DATV demodulator (plugins/channelrx/demoddatv/ldpctool) @ c03a915
#   ddc       our channel splitter (ddc.c)
#   s2rx      OnAir's DVB-S/S2 receiver (from HB9IIU's SDR-Tiouner @ 485ae9f), the default decoder
# Static x86-64-v2 binaries, so the kit runs on any 64-bit Linux PC of the last ~15 years.
# Usage: sh sdr/build-kit.sh [output-dir]      -> output-dir/datv-ot-sdr-kit-linux-x64.tar.gz
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
OUT=${1:-$HERE/out}
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
CFLAGS="-O3 -march=x86-64-v2"

echo "== leandvb"
git clone -q --branch work https://github.com/pabr/leansdr "$WORK/leansdr"
git -C "$WORK/leansdr" checkout -q 84c59e1
git -C "$WORK/leansdr" apply "$HERE/patches/leansdr-datv-ot.patch"
( cd "$WORK/leansdr/src/apps" &&
  g++ $CFLAGS -I.. -DVERSION='"datv-ot"' -DLEANSDR_EXTENSIONS -static -o leandvb leandvb.cc -lm -lpthread )

echo "== ldpc_tool"
git clone -q --depth 1 --filter=blob:none --sparse https://github.com/f4exb/sdrangel "$WORK/sdrangel"
git -C "$WORK/sdrangel" fetch -q --depth 1 origin c03a915 2>/dev/null && git -C "$WORK/sdrangel" checkout -q c03a915 || true
git -C "$WORK/sdrangel" sparse-checkout set plugins/channelrx/demoddatv/ldpctool
( cd "$WORK/sdrangel/plugins/channelrx/demoddatv/ldpctool" &&
  g++ $CFLAGS -std=c++17 -static -o ldpc_tool ldpc_tool.cpp tables_handler.cpp -lpthread )

echo "== s2rx (OnAir's DVB-S/S2 receiver)"
sh "$HERE/s2rx/build.sh" "$WORK/s2rx-out" -static

echo "== ddc"
gcc $CFLAGS -ffast-math -fopenmp-simd -pthread -static -o "$WORK/ddc" "$HERE/ddc.c" -lm -lpthread

echo "== kit"
KIT="$WORK/datv-ot-sdr-kit"
mkdir -p "$KIT/src"
cp "$WORK/leansdr/src/apps/leandvb" "$WORK/sdrangel/plugins/channelrx/demoddatv/ldpctool/ldpc_tool" "$WORK/ddc" "$WORK/s2rx-out/s2rx" "$KIT/"
cp -r "$WORK/s2rx-out/onair-licence" "$KIT/"
cp "$HERE/s2rx/s2rx.cpp" "$HERE/s2rx/demo_stub.cpp" "$HERE/s2rx/build.sh" "$KIT/src/"
cp "$HERE/sdr-winterhill.py" "$HERE/soapy_rx.py" "$HERE/rtl-dvbs2.sh" "$KIT/"
cp "$HERE/KIT-README.txt" "$KIT/README.txt"
cp "$HERE/ddc.c" "$HERE/patches/leansdr-datv-ot.patch" "$KIT/src/"
chmod +x "$KIT/leandvb" "$KIT/ldpc_tool" "$KIT/ddc" "$KIT/s2rx" "$KIT/sdr-winterhill.py" "$KIT/soapy_rx.py" "$KIT/rtl-dvbs2.sh"
mkdir -p "$OUT"
tar -C "$WORK" -czf "$OUT/datv-ot-sdr-kit-linux-x64.tar.gz" datv-ot-sdr-kit
echo "built $OUT/datv-ot-sdr-kit-linux-x64.tar.gz"
