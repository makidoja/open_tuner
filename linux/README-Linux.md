# OpenTuner (M0CKE) for Linux — Beta

A Linux desktop version of OpenTuner (M0CKE) for 64-bit PC Linux
(Ubuntu 22.04+, Debian 12+, Mint 21+, Fedora 39+ and similar).

This first release supports **PicoTuner / WinterHill over IP**. USB
PicoTuner and MiniTiouner support will follow.

## Install

1. Install a video player library (VLC is used by default; MPV adds H.266):

   ```
   sudo apt install vlc                  # VLC
   sudo apt install libmpv2              # MPV (optional)
   ```

   On Fedora: `sudo dnf install vlc vlc-devel mpv-libs`.

2. Download `OpenTuner-M0CKE-x.y.z-x86_64.AppImage`, make it executable
   and run it:

   ```
   chmod +x OpenTuner-M0CKE-*-x86_64.AppImage
   ./OpenTuner-M0CKE-*-x86_64.AppImage
   ```

   If the AppImage will not start, install FUSE 2 (`sudo apt install libfuse2t64`
   on Ubuntu 24.04, `libfuse2` on older releases), or use the `.tar.gz`
   and run `./opentuner` from the extracted folder.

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
