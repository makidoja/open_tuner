#!/bin/sh
# Build s2rx (OnAir's DVB-S/S2 receiver as a filter) from the decoder sources in HB9IIU's SDR-Tiouner
# (which carries OnAir's core) at a fixed commit.  Usage: sh build.sh OUTDIR [extra compiler flags]
# Needs g++ with C++20 and an x86-64 CPU with AVX2 to run (as OnAir and SDR-Tiouner).
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
OUT=$1; shift || true
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
COMMIT=485ae9f469c4101073bbd53124950554a9cd122e
git -c core.autocrlf=false clone -q --filter=blob:none --no-checkout https://github.com/HB9IIU/SDR-Tiouner "$WORK/st"
git -C "$WORK/st" sparse-checkout set core LICENSE ADDITIONAL-TERMS.md
git -C "$WORK/st" checkout -q "$COMMIT"
S="$WORK/st/core"
SRC=""
for f in "$S"/src/dvbs_*.cpp; do SRC="$SRC $f"; done
for f in ldpc dsp_compat gpu_ldpc_stub gpu_viterbi_stub t2fec t2fec_tables dvbt; do SRC="$SRC $S/src/$f.cpp"; done
mkdir -p "$WORK/obj" "$OUT"
n=0
for f in $SRC "$HERE/demo_stub.cpp" "$HERE/s2rx.cpp"; do
  n=$((n + 1))
  g++ -std=c++20 -O2 -mavx2 -mfma -fcx-limited-range -I"$S/include" -I"$S/src" "$@" -c "$f" -o "$WORK/obj/$(basename "$f" .cpp).o" &
  if [ $((n % 4)) -eq 0 ]; then wait; fi
done
wait
g++ "$@" -o "$OUT/s2rx" "$WORK"/obj/*.o -lpthread
mkdir -p "$OUT/onair-licence"
cp "$WORK/st/LICENSE" "$WORK/st/ADDITIONAL-TERMS.md" "$OUT/onair-licence/"
echo "built $OUT/s2rx"
