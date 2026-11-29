# OpenTuner M0CKE v1.6.2 Beta — Longmynd fixes (testing)

**This is a beta for testing the Longmynd source.** The latest stable release is v1.6.1. Please report how it works with your Longmynd.

## Longmynd

Fixes adapted from **DH1RK's OpenTuner fork** (https://github.com/DH1RK/open_tuner) — thanks to Rüdiger, DH1RK.

- **Video now reaches OpenTuner.** Longmynd sends its transport stream to the address that was set last (by another client, or its default). When it reports a different address, OpenTuner now points it at this PC, once per connection, over WebSocket or MQTT. To turn this off, set `SetTsOnConnect` to `false` in `longmynd_settings.json`.
- **Right network address.** On a PC with a VPN or a second network adapter, OpenTuner picks the address on the same network as the Longmynd host (written to the log).
- **No hang on exit or reconnect loop.** A dropped connection is retried in the background every 3 seconds instead of blocking, and closing OpenTuner no longer waits for a reconnect.
- **More robust.** OpenTuner connects after its panels are ready, and a malformed status message is logged instead of breaking the connection. Damaged packets no longer crash the service-name parser.

## Also included

Everything in v1.6.1, and the M0CKE PicoTuner firmware (`Firmware` folder and release assets).

## Installation

Run `OpenTuner-M0CKE-1.6.2-Beta-Setup.exe` on Windows. It installs over v1.6.1 and keeps your settings. To go back, install v1.6.1 again.

**73 de M0CKE**
