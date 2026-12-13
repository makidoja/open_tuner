# DATV-OT SDR tools: the virtual Winter Hill

One SDR (an RTL-SDR today; an RSP1A next) that DATV-OT, or DH1RK's OpenTuner, uses as a
**BATC Winter Hill with up to 4 receivers**. DATV-OT tunes it like any Winter Hill; this
program does the rest.

| File | What it is |
|---|---|
| `soapy_rx.py` | Any SoapySDR receiver (SDRplay RSP, HackRF, PlutoSDR, LimeSDR) as a drop-in for `rtl_sdr`: signed 16-bit I/Q to stdout. Setup in KIT-README.txt. |
| `s2rx/` | `s2rx`: OnAir's DVB-S/S2 receiver (`dect2::DvbsReceiver`, sources from HB9IIU's SDR-Tiouner @ 485ae9f) as a filter, cf32 IQ in, TS and STATUS lines out; `build.sh` builds it. The default decoder: about 4 dB more sensitive than leandvb. Based on OnAir by Kristijonas Adomaitis - https://on-air.dev; OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md |
| `sdr-winterhill.py` | The virtual Winter Hill (Python 3, no extra modules). Captures 2.4 MHz with `rtl_sdr` (or 10 MS/s from an SDRplay RSP, 6 MHz from a HackRF, PlutoSDR or LimeSDR with `--sdr sdrplay|hackrf|pluto|lime`), splits it into a channel per receiver with `ddc`, runs a leandvb per receiver, finds each station's MODCOD / frame size / pilots, learns the LNB's frequency error, forwards the TS and sends Winter Hill status (MER, MODCOD, margin, service). |
| `ddc.c` | Channel splitter: mix, low-pass, decimate; up to 4 channels to FIFOs; retunes without restarting the capture. |
| `rtl-dvbs2.sh` | One station by hand: `rtl_sdr` -> leandvb -> UDP. |
| `patches/leansdr-datv-ot.patch` | Our changes to leansdr: the correct QPSK 1/3 LDPC table, and the LDPC helper batch size from `LEANDVB_LDPC_BATCH` (latency; no `pipe-max-size` sysctl needed). |
| `build-kit.sh` | Builds the kit from source: leansdr (`work` @ 84c59e1, DVB-S2 needs `-DLEANSDR_EXTENSIONS`), SDRangel's `ldpc_tool`, `ddc`; static x86-64-v2. `sh sdr/build-kit.sh out/` gives `out/datv-ot-sdr-kit-linux-x64.tar.gz`. |
| `KIT-README.txt` | The kit's README (how to run it). |

## Measured so far (simulated signals)

- QPSK 1/3 decodes down to about MER 6 (leandvb's figure) with `--fastlock`; QPSK 4/5 needs about 9.
- Two stations 800 kHz apart (one 10 dB stronger) decode at the same time from one capture.
- `ddc` with four channels uses a small fraction of one core; one leandvb at 333 kS well under a core.

## Credits

s2rx: Based on OnAir by Kristijonas Adomaitis - https://on-air.dev. OnAir contributors:
https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md (F5OEO's 8-bit LDPC decoder and AVX2 resampler among
them). The decoder sources come from Daniel HB9IIU's SDR-Tiouner. GPL-3.0-or-later with OnAir's attribution terms.
leandvb: Pascal Brisset (F4DAV), leansdr, GPL v3. ldpc_tool: Ahmet Inan's LDPC decoder as used in
SDRangel (Edouard Griffiths, F4EXB), GPL v3. DATV-OT SDR tools: M0CKE, GPL v3.
