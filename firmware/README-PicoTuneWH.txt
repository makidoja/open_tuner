PicoTuneWH firmware - M0CKE enhanced build (ptwh0v3e-m0cke)
===========================================================

For the BATC PicoTuner fitted with a WIZnet W5500-EVB-Pico or W5100S-EVB-Pico
Ethernet module (WinterHill mode, "PicoTuner (ETH)" in OpenTuner).

Based on PicoTuneWH 0v3e by Brian Jordan, G4EWJ (derived from WinterHill and
LongMynd by Heather Lomond, M0HMO). GNU GPL v3.
Source: https://github.com/makidoja/open_tuner/tree/picotunewh-enhanced

Which file?
-----------
  ptwh0v3e-m0cke-w5500.uf2         W5500-EVB-Pico
  ptwh0v3e-m0cke-w5100s.uf2        W5100S-EVB-Pico
  ptwh0v3e-m0cke-DHCP-w5500.uf2    W5500-EVB-Pico,  DHCP fix (MikroTik routers)
  ptwh0v3e-m0cke-DHCP-w5100s.uf2   W5100S-EVB-Pico, DHCP fix (MikroTik routers)

Use a -DHCP file if the PicoTuner does not get an IP address from your router
(for example MikroTik). It is safe with other routers too.

What it adds
------------
Extra status fields so OpenTuner shows the same information over the network
as with a USB-connected tuner: lock LEDs, carrier / SR lock levels, RF power,
constellation, BER, carrier offset and LDPC errors (Signal and Tuner Data tabs).
Other WinterHill clients ignore the extra fields.

Flashing
--------
1. Hold the BOOTSEL button on the Pico while connecting the Pico's USB port to
   the PC. A drive called RPI-RP2 appears.
2. Copy the .uf2 file onto that drive. The Pico restarts with the new firmware.

To go back, copy G4EWJ's original ptwh0v3e-w5500.uf2 / ptwh0v3e-w5100s.uf2 the
same way.
