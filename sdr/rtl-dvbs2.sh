#!/bin/sh
# OpenTuner SDR trial: RTL-SDR -> leandvb (DVB-S2) -> UDP transport stream for OpenTuner.
#
#   ./rtl-dvbs2.sh [IF_MHz] [SR_kS] [MODCOD]
#
#   IF_MHz  frequency at the RTL-SDR input (default 741.5 = QO-100 beacon 10491.5 with a 9750 LO)
#   SR_kS   symbol rate in kS (default 1500 = the beacon)
#   MODCOD  DVB-S2 MODCOD number (default 8 = QPSK 4/5, the beacon). See README.txt.
#
# Environment: LDPC (helper or builtin), ROLLOFF (default 0.35, match the transmitter), FRAMES (1 = normal frames, 2 = short), GAIN (default 40), PPM (dongle correction, default 0), PORT (UDP port, default 5000)
#
# In OpenTuner: STREAMS -> URL box -> udp://@:5000 -> PLAY URL (MPV player recommended).

DIR=$(cd "$(dirname "$0")" && pwd)
FREQ=${1:-741.5}
SR=${2:-1500}
MODCOD=${3:-8}
GAIN=${GAIN:-40}
PPM=${PPM:-0}
PORT=${PORT:-5000}

command -v rtl_sdr >/dev/null || { echo "rtl_sdr not found: sudo apt install rtl-sdr"; exit 1; }

# Sample rate: about 1.6 samples per symbol or more, within the RTL-SDR's working ranges.
if [ "$SR" -ge 800 ]; then FS=2400000
elif [ "$SR" -ge 400 ]; then FS=1800000
else FS=1200000
fi

MASK=$((1 << MODCOD))

# LDPC decoder: the external ldpc_tool (strong). LDPC=builtin uses leandvb's own bit-flip
# decoder instead (weak: needs a much stronger signal). The first picture takes a few seconds:
# ldpc_tool works on 32 frames at a time.
LDPC=${LDPC:-helper}
if [ "$LDPC" = builtin ]; then
  LDPCARGS="--ldpc-bf 50"
else
  LDPCARGS="--ldpc-helper $DIR/ldpc_tool --nhelpers 1"
fi
echo "RTL-SDR ${FREQ} MHz, ${FS} S/s, gain ${GAIN}, ppm ${PPM}; DVB-S2 ${SR} kS, MODCOD ${MODCOD}; TS -> udp://127.0.0.1:${PORT}"
echo "Status lines below: LOCK, MER (dB), FREQ (offset Hz), SS (signal strength). Ctrl+C to stop."

# Bigger pipes let the LDPC decoder keep up (once per boot; needs sudo).
if [ "$(cat /proc/sys/fs/pipe-max-size)" -lt 2097152 ]; then
  echo "Tip: sudo sysctl fs.pipe-max-size=2097152   (faster LDPC decoding)"
fi

LOG="$DIR/leandvb.log"
echo "Full log: $LOG"

rtl_sdr -f "${FREQ}e6" -s "$FS" -g "$GAIN" -p "$PPM" - 2>"$DIR/rtl_sdr.log" |
  "$DIR/leandvb" --standard DVB-S2 --sr "${SR}e3" -f "$FS" --u8 --fastlock --sampler rrc --roll-off "${ROLLOFF:-0.35}" \
    --modcods "$MASK" --framesizes ${FRAMES:-1} \
    $LDPCARGS \
    --ts-udp "127.0.0.1:${PORT}" --fd-info 3 3>&1 2>"$LOG" |
  grep --line-buffered -E "^(LOCK|MER|FREQ|SS) " | awk '{ printf "%s %s   ", $1, $2; if ($1=="SS") printf "\n" } END { print "" }'

echo "Stopped. Last lines from leandvb:"
tail -n 15 "$LOG"
echo "Last lines from rtl_sdr:"
tail -n 5 "$DIR/rtl_sdr.log"
