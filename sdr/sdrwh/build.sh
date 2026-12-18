#!/bin/sh
# Build sdrwh (one SDR as a Winter Hill, OnAir's receiver) from SDR-Tiouner's core at a fixed commit.
# Linux: sh build.sh OUTDIR        Windows (MSYS2 UCRT64): sh build.sh OUTDIR -static
# Needs g++ with C++20 and git; runs on x86-64 CPUs with AVX2.
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
OUT=$1; shift || true
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
COMMIT=485ae9f469c4101073bbd53124950554a9cd122e
git -c core.autocrlf=false clone -q --filter=blob:none --no-checkout https://github.com/HB9IIU/SDR-Tiouner "$WORK/st"
git -C "$WORK/st" sparse-checkout set core LICENSE ADDITIONAL-TERMS.md third_party/radio-libs
git -C "$WORK/st" checkout -q "$COMMIT"
S="$WORK/st/core/src"
SRC=""
for f in "$S"/dvbs_*.cpp; do SRC="$SRC $f"; done
for f in ldpc dsp_compat gpu_ldpc_stub gpu_viterbi_stub t2fec t2fec_tables dvbt \
         source_native source_rtlsdr source_airspy source_bladerf source_limesdr source_plutosdr source_usrp \
         source_sdrplay source_airspyhf source_rtltcp source_spyserver source_hermeslite2; do SRC="$SRC $S/$f.cpp"; done
SRC="$SRC $HERE/demo_stub.cpp $HERE/support.cpp $HERE/sdrwh.cpp"
# HackRF: SDR-Tiouner's own USB driver (libusb), when libusb is there to build it with.
USBCFLAGS=""; USBLIBS=""
if pkg-config --exists libusb-1.0 2>/dev/null; then
  SRC="$SRC $S/hackrf_usb.cpp"
  USBCFLAGS="$(pkg-config --cflags libusb-1.0) -DSDRWH_HACKRF"
  USBLIBS="$(pkg-config --libs --static libusb-1.0)"
  echo "HackRF: yes (libusb)"
else
  echo "HackRF: no (libusb-1.0 not found)"
fi
mkdir -p "$WORK/obj" "$OUT"
n=0
for f in $SRC; do
  n=$((n + 1))
  g++ -std=c++20 -O2 -mavx2 -mfma -fcx-limited-range -fopenmp-simd -D_USE_MATH_DEFINES -I"$WORK/st/core/include" -I"$S" $USBCFLAGS "$@" -c "$f" -o "$WORK/obj/$(basename "$f" .cpp).o" &
  if [ $((n % 4)) -eq 0 ]; then wait; fi
done
wait
case "$(uname -s)" in
  MINGW*|MSYS*) EXE=sdrwh.exe; LIBS="-lws2_32 -liphlpapi" ;;
  *) EXE=sdrwh; LIBS="-lpthread -ldl" ;;
esac
g++ "$@" -o "$OUT/$EXE" "$WORK"/obj/*.o $USBLIBS $LIBS
case "$(uname -s)" in
  MINGW*|MSYS*)
    # The radio libraries SDR-Tiouner ships for Windows (RTL-SDR, Airspy, Airspy HF+, BladeRF, LimeSDR,
    # PlutoSDR), beside sdrwh.exe: sdrwh loads them at run time, so a radio works without installing them.
    cp "$WORK/st/third_party/radio-libs/"*.dll "$OUT/"
    mkdir -p "$OUT/radio-libs-licences"
    cp "$WORK/st/third_party/radio-libs/licenses/"* "$OUT/radio-libs-licences/"
    # The Airspy libraries load libusb-1.0.dll (LGPL-2.1).
    for d in /ucrt64/bin/libusb-1.0.dll /mingw64/bin/libusb-1.0.dll; do [ -f "$d" ] && { cp "$d" "$OUT/"; break; }; done
    # The BladeRF and Airspy libraries load libwinpthread-1.dll (a current one: clock_gettime64). Without it
    # beside them Windows takes whichever older copy is on the PATH, and stops with "Entry Point Not Found".
    for d in /ucrt64/bin/libwinpthread-1.dll /mingw64/bin/libwinpthread-1.dll; do [ -f "$d" ] && { cp "$d" "$OUT/"; break; }; done
    [ -f "$OUT/libwinpthread-1.dll" ] || { echo "libwinpthread-1.dll missing" >&2; exit 1; }
    cp "$WORK/st/third_party/radio-libs/licenses/libiio-LGPL-2.1.txt" "$OUT/radio-libs-licences/libusb-LGPL-2.1.txt" ;;
esac
mkdir -p "$OUT/onair-licence"
cp "$WORK/st/LICENSE" "$WORK/st/ADDITIONAL-TERMS.md" "$OUT/onair-licence/"
echo "built $OUT/$EXE"
