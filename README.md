# PicoTuneWH – enhanced status build (M0CKE)

PicoTuneWH firmware for the BATC PicoTuner with a WIZnet W5500-EVB-Pico or
W5100S-EVB-Pico module (WinterHill mode over Ethernet).

Based on **PicoTuneWH 0v3e** by Brian Jordan, G4EWJ, which is derived from
WinterHill and LongMynd (Heather Lomond, M0HMO). Licensed under the GNU GPL v3.

## Changes from 0v3e

Adds extra fields to the WinterHill UDP status (`$n,value` lines) so a remote
client such as OpenTuner can show the same signal meters as a USB tuner.
Existing WinterHill clients ignore codes they do not know.

| Code | Content | Notes |
|---|---|---|
| `$4` / `$5` | Power I / Q | LongMynd numbering |
| `$7` / `$8` | 8 constellation I / Q values, hex bytes | while locked; refreshed every other cycle |
| `$11` | BER (errors per 10,000 bits) | while locked |
| `$21` | LDPC error count (chip-wide, as LongMynd) | DVB-S2 lock |
| `$45` | Carrier offset, Hz | while locked |
| `$40` | STV0910 DSTATUS register | carrier / timing / full lock bits |
| `$41` | Carrier lock detector (LDI), signed | |
| `$42` | Timing lock level, signed 16-bit | |
| `$43` | AGC1 gain (AGCIQIN) | RF level |
| `$44` | AGC2 gain | |

Version string: `ptwh0v3e-m5` (`-m5b` = basic build: DHCP fix only, no extra status fields).

Also fixes DHCP with MikroTik (and other strict RFC 2131 servers): the DHCP
REQUEST now carries Option 54 (Server Identifier) taken from the OFFER.

## Building

GitHub Actions builds both UF2s on every push (see the Actions tab, artifacts
`ptwh0v3e-m5-w5500` and `ptwh0v3e-m5-w5100s`). The build uses WIZnet-PICO-C
1.0.0 (Pico SDK 1.5.1); `ci/prepare.py` adds `wizchip_initialize_ewj()`, a
small change to the WIZnet port library that the published source relies on.

## Flashing / going back

Hold BOOTSEL while plugging the Pico in by USB and copy the UF2 to the drive.
To return to the original firmware, copy G4EWJ's `ptwh0v3e-w5500.uf2` (or
`-w5100s`) the same way.
