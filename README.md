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

Two builds per board:

| File | DHCP |
|---|---|
| `ptwh0v3e-m0cke-w5500.uf2` / `-w5100s.uf2` | original 0v3e behaviour |
| `ptwh0v3e-m0cke-DHCP-w5500.uf2` / `-w5100s.uf2` | REQUEST includes Option 54 (Server Identifier): needed for MikroTik and other strict RFC 2131 DHCP servers |

Both include the enhanced status fields.


## Building

GitHub Actions builds both UF2s on every push (see the Actions tab, artifact
`picotunewh-m0cke-firmware` holds all four UF2s). The build uses WIZnet-PICO-C
1.0.0 (Pico SDK 1.5.1); `ci/prepare.py` adds `wizchip_initialize_ewj()`, a
small change to the WIZnet port library that the published source relies on.

## Flashing / going back

Hold BOOTSEL while plugging the Pico in by USB and copy the UF2 to the drive.
To return to the original firmware, copy G4EWJ's `ptwh0v3e-w5500.uf2` (or
`-w5100s`) the same way.
