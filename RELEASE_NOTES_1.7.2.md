# OpenTuner M0CKE v1.7.2 — settings kept on update, PicoTuner ports

## Fixes

- **Your settings are kept when you update.** The 1.6.5 – 1.7.1 installers replaced the settings with defaults, so everything had to be set up again after each update. Sorry about that! From this version on, installing an update keeps your settings, presets, logs, snapshots and recordings. If you're coming from 1.6.5 – 1.7.1, please check your settings once more after installing; after that they'll stay.
- **Source settings take effect without a restart.** After changing the hardware or its address in SOURCE SETTINGS (e.g. choosing Winter Hill UDP (BATC 4 RX) or PicoTuner Ethernet), the CONNECT button stayed on WAITING until OpenTuner was restarted. It now follows the new settings straight away, and if a receiver is running OpenTuner offers to disconnect so you can connect with them.

## PicoTuner Ethernet: address and base port checked at CONNECT

Before connecting, OpenTuner listens to the PicoTuner broadcasts and:

- uses each unit's **real base port** if the settings had a different one (a wrong base port connected but gave no pictures), and tells you;
- fills in or corrects a unit's **address**;
- **warns** if PicoTuner 1 and 2 are less than 100 apart, or another PicoTuner on the network uses the same base port.

Every WinterHill / PicoTuner that sends to the same PC needs its own base port, at least 100 apart (e.g. BATC WinterHill 9900, PicoTuner 1 9800, PicoTuner 2 10000). A BATC WinterHill on a Raspberry Pi doesn't broadcast, so OpenTuner can't check that one for you.

## Installation

Run `OpenTuner-M0CKE-1.7.2-Setup.exe`. It installs over earlier versions. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
