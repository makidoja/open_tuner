# DATV-OT v2.0.10 — Longmynd beside the PicoTuners

- **A Longmynd with the PicoTuners**: in SOURCE SETTINGS (PicoTuner, Ethernet), "Receivers 5-8" can now be a **Longmynd (1 RX, websocket)**. Enter its IP address, a base port of its own (e.g. 10100, at least 100 from the PicoTuners'), its websocket port (8080) and the UDP port it sends the TS to on this PC (e.g. 1234). It becomes the receiver after the PicoTuners (RX C with one, RX E with two), tuned from its window like the others, with its lock, MER, margin, modcod, service and null % shown. DATV-OT tells the Longmynd to send its TS to this PC.
  - Websocket control only (not MQTT); set the Longmynd's LNB supply and RF input on the Longmynd itself.

Also in 2.0.9: a start frequency for the MiniTiouner and PicoTuner (MiniTiouner settings).

## Installation

Run `DATV-OT-2.0.10-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
