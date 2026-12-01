# OpenTuner (M0CKE) for Linux — Beta

A Linux desktop version of OpenTuner (M0CKE) for 64-bit PC Linux
(Ubuntu 22.04+, Debian 12+, Mint 21+, Fedora 39+ and similar).

It supports **PicoTuner / WinterHill over IP** (up to 4 receivers with two
PicoTuners) and **MiniTiouner on USB**. The full user manual is under
**HELP** in OpenTuner ([online copy](packaging/OpenTuner-Linux-Manual.html)).

## Install

1. Install a video player library (VLC is used by default; MPV adds H.266):

   ```
   sudo apt install vlc                  # VLC
   sudo apt install libmpv2              # MPV (optional)
   ```

   On Fedora: `sudo dnf install vlc vlc-devel mpv-libs`.

2. Download `OpenTuner-M0CKE-x.y.z-Linux-Install.run` and run it (no sudo):

   ```
   sh ~/Downloads/OpenTuner-M0CKE-*-Linux-Install.run
   ```

   It installs for your user only and adds **OpenTuner (M0CKE)** to the
   applications menu with its icon (also the `opentuner` command). Run a newer
   installer the same way to upgrade; settings are kept.

   | | |
   |---|---|
   | Program | `~/.local/share/opentuner-m0cke/app/` |
   | Menu entry | `~/.local/share/applications/opentuner-m0cke.desktop` |
   | Settings | `~/.config/opentuner-m0cke/` |
   | Logs | `~/.local/share/opentuner-m0cke/logs/` |

   Uninstall: `~/.local/share/opentuner-m0cke/uninstall.sh`
   (add `--purge` to remove settings and logs too).

   Prefer not to install? The `.AppImage` (`chmod +x`, then run it; needs FUSE 2:
   `sudo apt install libfuse2t64` on Ubuntu 24.04) and the `.tar.gz`
   (run `./opentuner` from the extracted folder) still work.

## MiniTiouner on USB

OpenTuner can also use a MiniTiouner on USB: the FTDI module (MiniTiouner
Express, MiniTiouner-S, Pro 2, BATC V2 and dual-tuner boards) or a PicoTuner
running its USB firmware.

1. **SETTINGS → Receiver type → MiniTiouner on USB.** *Hardware interface*
   is *Automatic* (PicoTuner first, then the FTDI module), or choose one.
   *Found* shows what is plugged in.
2. **USB access (once):** Linux only lets programs open USB devices once a
   rule allows it. Press **SET UP ACCESS…** (asks for your password), or
   **COPY COMMAND** and paste it into a terminal. Then unplug the
   MiniTiouner and plug it back in.
3. **Default tuner settings**, as in the Windows MiniTiouner settings: start
   frequency and symbol rate, LNB LO for RX A and RX B, RF inputs (both on A,
   A/B, B/A, both on B) and the LNB A / B supplies. Untick *Start with these
   settings at every CONNECT* to start where you left off instead.

The kernel's serial driver (`ftdi_sio`) is detached from the MiniTiouner
while OpenTuner uses it. libusb is needed (installed by default on Ubuntu;
otherwise `sudo apt install libusb-1.0-0`).

## Network

The PicoTuner sends its status and video to the PC that tuned it. If a
firewall is running, allow these UDP ports in (default base port 9900):

| Port      | Use                              |
|-----------|----------------------------------|
| 9901      | Receiver status                  |
| 9941–9942 | Transport stream, RX A and RX B  |
| 9997      | PicoTuner discovery broadcasts   |

For example with ufw: `sudo ufw allow 9901,9941:9942,9997/udp`.

### Two PicoTuners (4 receivers)

Set the second PicoTuner (Winter Hill mode) to its own base port, at least
100 away from the first (default 10000). In **Settings**, tick *Use a second
PicoTuner for RX C and D* and enter its address (or leave it blank to find it
automatically). RX C/D are the second unit's RX 1/2 and LNB C/D are its
inputs A/B. Open its ports too: `sudo ufw allow 10001,10041:10042/udp`.

## Use

- **SETTINGS**: receiver address (found automatically from the PicoTuner's
  broadcasts), base port, 1 or 2 receivers, video player, remember MUTE.
- **CONNECT**: grey until a PicoTuner is heard on the network, blue when it
  is, green once status is arriving.
- **Quick Tune**: click a signal on the BATC spectrum; the top half tunes
  RX A, the bottom half RX B. The band plan segments are shown along the
  bottom.
- **Full screen**: the corner button on a receiver (or **F11**); **Esc** or **F11** to exit.

Settings: `~/.config/opentuner-m0cke/settings.json`
Logs: `~/.local/share/opentuner-m0cke/logs/`
Snapshots: `~/Pictures/OpenTuner/` (can be changed in SETTINGS)

## Support

If OpenTuner is useful to you, you can support its development on Ko-fi:
**https://ko-fi.com/m0cke** (also the **♥ DONATE** button in the app). Thank you!
