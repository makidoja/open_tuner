# OpenTuner M0CKE v1.7.6 — Two PicoTuners sort out their own ports

## New

- **Two PicoTuners on the same base port are sorted out automatically**: both units start on base port 9900 at power-up. At **CONNECT**, OpenTuner now hears both broadcasts, sends PicoTuner 2 the base-port change (the same command as the Broadcast Listener's *Change Base Port*) and waits for it to confirm, so RX C / D come up without using the Broadcast Listener.
  - PicoTuner 2 moves to the **UDP Base Port** set for it in **WinterHill settings** (10000 by default), or to the next free hundred if that clashes with another PicoTuner on the network.
  - A new tick box in **WinterHill settings → PicoTuner 2** turns this on or off (on by default).

## Also in 1.7.5

- Two USB receivers at once (MiniTiouner + PicoTuner, 4 RX).
- Fuller BATC chat signal report: MODCOD, video type and TS errors.

## Installation

Run `OpenTuner-M0CKE-1.7.6-Setup.exe`. It installs over earlier versions and keeps your settings. The M0CKE PicoTuneWH firmware is included as before.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
