# OpenTuner M0CKE v1.6.0 — PicoTuner over IP

## New

- **Full signal meters for a PicoTuner over Ethernet (WinterHill mode).** With the new M0CKE PicoTuner firmware, the **Signal** tab works the same as with a USB tuner: Carrier, SR and Full lock LEDs, Carrier Lock, SR Lock, RF Power and C/N MER dials, and the live constellation.
- **Tuner Data over Ethernet.** RF level, BER, carrier offset and LDPC errors are shown for a PicoTuner running the M0CKE firmware.
- **Signal tab with standard WinterHill firmware.** Lock LEDs, a D Margin dial, the C/N MER dial and a stream summary (mode, MODCOD, frame, pilots, codecs, LNB). RF Power and SR Lock show "Not sent over IP".
- **PicoTuner firmware included.** Four UF2 files are installed in the `Firmware` folder and attached to this release:

  | File | For |
  |---|---|
  | `ptwh0v3e-m0cke-w5500.uf2` | W5500-EVB-Pico |
  | `ptwh0v3e-m0cke-w5100s.uf2` | W5100S-EVB-Pico |
  | `ptwh0v3e-m0cke-DHCP-w5500.uf2` | W5500-EVB-Pico, routers such as MikroTik |
  | `ptwh0v3e-m0cke-DHCP-w5100s.uf2` | W5100S-EVB-Pico, routers such as MikroTik |

  Use a **-DHCP** file if the PicoTuner does not get an IP address from your router. To install, hold BOOTSEL on the Pico while connecting its USB port to the PC, then copy the file onto the RPI-RP2 drive.

## About the firmware

Based on **PicoTuneWH 0v3e by Brian Jordan, G4EWJ** (GPL v3), with:

- extra status fields for the signal meters (other WinterHill clients ignore them);
- the DHCP Server Identifier (Option 54) fix in the -DHCP builds;
- the SPI speed and DMA settings of G4EWJ's own build, so both receivers can stream at once.

Source: https://github.com/makidoja/open_tuner/tree/picotunewh-enhanced

## Installation

Run `OpenTuner-M0CKE-1.6.0-Setup.exe` on Windows. Existing settings are retained.

**73 de M0CKE**
