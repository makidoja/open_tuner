# OpenTuner M0CKE v1.6.1 — Layout Polish

## Improved

- **BATC Wideband Quick Tune is more compact.** The controls beside the spectrum are now a tidy table: one row per receiver with **Auto Scan**, **Rotate 30s** and **Status** columns under headers, pinned to the right. In 4 RX mode the section is about 57 px shorter, giving that space to the receivers. 1 and 2 RX keep their original height.
- **4 RX tuning box.** **TUNE** now sits beside the LO **L** box, so the box is two rows at the bottom of each receiver and the information tabs above get more room.
- **Signal tab.** The Carrier, SR and Full LEDs are spaced evenly and no longer overlap; the dials and constellation are centred vertically in the panel.
- **Tab labels** are no longer clipped at the bottom (the "g" in Signal).
- **Shortcuts** are now named **Open Tuner (M0CKE)**. The old "Open Tuner (ZR6TG)" desktop shortcut and Start Menu folder are removed on upgrade.

## PicoTuner firmware

The M0CKE PicoTuner firmware from v1.6.0 is included again (`Firmware` folder and release assets): `ptwh0v3e-m0cke-w5500.uf2`, `ptwh0v3e-m0cke-w5100s.uf2` and the `-DHCP` versions for routers such as MikroTik. It is based on PicoTuneWH 0v3e by Brian Jordan, G4EWJ (GPL v3). Source: https://github.com/makidoja/open_tuner/tree/picotunewh-enhanced

## Installation

Run `OpenTuner-M0CKE-1.6.1-Setup.exe` on Windows. Existing settings are retained.

**73 de M0CKE**
