OpenTuner SDR trial: leandvb (DVB-S2) with an RTL-SDR
=====================================================

What this is
  A test of software DVB-S2 reception before it goes into OpenTuner. An RTL-SDR
  feeds IQ samples to leandvb, which demodulates and decodes DVB-S2 and sends the
  transport stream over UDP. OpenTuner plays it as a network stream.

  Linux x86-64 only (any distribution; the programs are statically linked).

Contents
  leandvb        DVB-S2 demodulator (leansdr by Pascal Rabier F4DAV, branch "work",
                 commit 84c59e1), built with DVB-S2 enabled.
  ldpc_tool      LDPC decoder used by leandvb (by Ahmet Inan; from SDRangel).
  rtl-dvbs2.sh   Runs rtl_sdr -> leandvb -> UDP (one station, by hand).
  sdr-winterhill.py  The virtual Winter Hill (see below).
  ddc            Splits the capture into a channel per receiver (source in src/, GPL v3).

  s2rx           OnAir's DVB-S/S2 receiver as a filter: the default decoder (about 4 dB more
                 sensitive than leandvb: QPSK 2/3 clean down to MER 4.2). Needs an x86-64 CPU with
                 AVX2. Based on OnAir by Kristijonas Adomaitis - https://on-air.dev
                 OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
                 Sources: HB9IIU's SDR-Tiouner (which carries OnAir's core), commit 485ae9f, and
                 src/s2rx.cpp; licence and attribution terms in onair-licence/.
                 sdr-winterhill.py uses it when it is in the kit (--decoder leandvb for the old one).

Both programs are GPL v3; sources:
  https://github.com/pabr/leansdr/tree/work
  https://github.com/f4exb/sdrangel/tree/master/plugins/channelrx/demoddatv/ldpctool

Trying it on the QO-100 beacon
  1. sudo apt install rtl-sdr        (and unplug/replug the dongle)
  2. Feed the RTL-SDR from your LNB (through a splitter or bias-T: the LNB needs power).
  3. ./rtl-dvbs2.sh                  (beacon: 741.5 MHz IF, 1500 kS, QPSK 4/5)
     If your LNB LO is not exactly 9750 MHz, give the IF: ./rtl-dvbs2.sh 741.62
     If the dongle is off frequency: PPM=-3 ./rtl-dvbs2.sh
  4. OpenTuner: STREAMS -> URL: udp://@:5000 -> PLAY URL (MPV player).

  Other stations: ./rtl-dvbs2.sh <IF MHz> <SR kS> <MODCOD>, e.g. 333 kS QPSK 2/3:
     ./rtl-dvbs2.sh 747.25 333 6

  MODCOD numbers: QPSK 1/4=1 1/3=2 2/5=3 1/2=4 3/5=5 2/3=6 3/4=7 4/5=8 5/6=9 8/9=10 9/10=11
                  8PSK 3/5=12 2/3=13 3/4=14 5/6=15 8/9=16 9/10=17

THE VIRTUAL WINTER HILL (sdr-winterhill.py): one RTL-SDR or SDRplay RSP, up to 4 receivers in DATV-OT
  DATV-OT tunes it like a Winter Hill: no MODCOD numbers or IF sums.

  1. Start it:   ./sdr-winterhill.py
     (stations with roll-off 0.20, like DATV TX's default:  ./sdr-winterhill.py --roll-off 0.20)
  2. DATV-OT: Settings -> receiver type Winter Hill, address 127.0.0.1 (or this PC's address if
     DATV-OT runs on another PC), base port 9900. CONNECT.
  3. Tune receivers A to D as usual. The program
       - captures 2.4 MHz and gives each receiver its own channel and decoder (ddc + leandvb),
         so up to 4 stations play at once if they are within about 2 MHz of each other
         (e.g. the narrow-band 333 kS stations); a station outside that moves the capture,
         and receivers whose station no longer fits wait until you tune them again,
       - finds each station's MODCOD, frame size and pilots itself,
       - finds your LNB's frequency error the first time (search up to +-320 kHz, up to 30 s,
         once) and remembers it in ~/.config/opentuner-sdr/state.json,
       - sends the picture and Winter Hill status: state, MER, MODCOD, D (margin), service.
  If a picture goes (fade, dropout) DATV-OT sees the lock go; after 6 s that receiver starts
  again by itself and the picture comes back when the signal does.
  D (margin) is measured against what this decoder needs (about 2 dB more than a PicoTuner).
  Options: --receivers 1..4, --gain, --ppm, --lnb-error-khz, --device, --debug (MER, TS rate
  and gaps once a second). Ctrl+C stops it.

SDRPLAY RSP (RSP1A, RSP1B, RSPdx ...) instead of an RTL-SDR
  The RSP captures 10 MS/s, about 9 MHz (10491-10499 MHz on QO-100 at once) with better sensitivity. One-time setup:
  1. SDRplay API 3.15 for Linux from https://www.sdrplay.com/api/ :
       chmod +x SDRplay_RSP_API-Linux-3.15.2.run
       sudo ./SDRplay_RSP_API-Linux-3.15.2.run          (accept the licence; installs a service)
  2. SoapySDR and its SDRplay module:
       sudo apt install build-essential cmake git libsoapysdr-dev soapysdr-tools python3-soapysdr python3-numpy
       git clone https://github.com/pothosware/SoapySDRPlay3
       cd SoapySDRPlay3 && mkdir build && cd build && cmake .. && make && sudo make install && sudo ldconfig
  3. Check:  SoapySDRUtil --find="driver=sdrplay"     (should list the RSP)
  Then:   ./sdr-winterhill.py --sdr sdrplay --roll-off 0.20
  An LNB gives the RSP far more signal than it needs and overloads it (low MER even on a strong
  station). Put a 10 dB attenuator (after a DC block) in front of the RSP; on M0CKE's RSP1,
  10 dB plus --lna-state 2 gave the best MER.
  Options: --lna-state (RF gain reduction, 0 = most gain; RSP1 0-3, RSP1A 0-9; default 2; step it
  and watch the MER with --debug), --if-gr 20..59 (fixed IF gain reduction; default AGC),
  --sample-rate (default 10000000 for the RSP). The RSP's bias-T stays off: power the LNB as before.

HACKRF, PLUTOSDR, LIMESDR (Mini)
  Through SoapySDR too, 6 MHz capture like the RSP:
       sudo apt install python3-soapysdr python3-numpy soapysdr-tools \
                        soapysdr-module-hackrf soapysdr-module-plutosdr soapysdr-module-lms7
  Check:  SoapySDRUtil --find="driver=hackrf"   (plutosdr / lime)
  Then:   ./sdr-winterhill.py --sdr hackrf --roll-off 0.20 --gain 30
          ./sdr-winterhill.py --sdr pluto  --roll-off 0.20 --gain 40
          ./sdr-winterhill.py --sdr lime   --roll-off 0.20 --gain 40
  --gain is the total gain in dB (default 40): from an LNB start low and raise it while the MER
  improves (watch it with --debug). The HackRF's antenna power stays off; with an LNB use a
  DC block. The HackRF is 8-bit (like the RTL-SDR); the Pluto and Lime are 12-bit.

What to report
  - Did it lock (LOCK 1) and is there a picture?
  - The MER shown here and, if you can, the MER a MiniTiouner/PicoTuner gives on the
    same signal.
  - Any stutter, and the CPU use (top).
  - The lowest symbol rate / weakest station that still decodes.

Known limits of this trial
  - The MODCOD must be given; decoding several MODCODs at once is not reliable yet.
  - Short frames are not enabled.
  - In a simulated channel it decoded QPSK 4/5 down to roughly 8 dB Es/N0, a few dB
    short of a MiniTiouner. Real signals are the test.
