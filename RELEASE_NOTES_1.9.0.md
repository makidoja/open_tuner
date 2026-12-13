# DATV-OT v1.9.0

Windows and Linux are both version 1.9.0 from this release.

## New

- **SDR on this PC.** A new WinterHill interface, *SDR on this PC*, turns one SDR into a receiver with up to four channels inside DATV-OT. It works with an SDRplay RSP, RTL-SDR, ADALM-Pluto, HackRF, LimeSDR or Airspy. Choose it in SOURCE SETTINGS, pick the radio, and press CONNECT. DATV-OT starts its SDR receiver and stops it again when you disconnect. Gain is automatic, and the LNB's frequency error is measured on the beacon and corrected.
  - All the receivers' stations must fit inside the SDR's bandwidth: about 8 MHz on an SDRplay, about 2 MHz on an RTL-SDR.
  - An LNB needs its own supply when the SDR has no bias-tee.
  - See section 8a of the manual.
- **SDR spectrum.** **QO-100** and **SDR** buttons at the top left of the spectrum choose between the BATC wideband spectrum and the SDR's own spectrum. The SDR spectrum also works away from QO-100. Click a station to tune a receiver.
- **UDP stream output.** A **UDP** button on each receiver sends its transport stream to another program, as the original OpenTuner's U button did. The address and port are set in Media Settings.

## Changed

- **The QO-100 SPECTRUM button is now SPECTRUM.**
- **A receiver on this PC ignores the network.** With a Winter Hill at 127.0.0.1, status and video from a PicoTuner or Winter Hill elsewhere on the network are ignored. They had made the picture flash and sent tunes to the wrong receiver.
- **Crashes are logged.** An unexpected error is now written to the log before DATV-OT closes.

## Credits

The SDR receiver is based on OnAir by Kristijonas Adomaitis - https://on-air.dev
OnAir contributors: https://github.com/adswill/OnAir/blob/main/CONTRIBUTORS.md
The SDR drivers come from SDR-Tiouner by HB9IIU (https://github.com/HB9IIU/SDR-Tiouner). OnAir's licence is installed in `sdr\onair-licence`.

## Installation

Run `DATV-OT-1.9.0-Setup.exe`. It installs over earlier versions (including OpenTuner M0CKE) and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
