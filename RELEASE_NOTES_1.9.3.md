# DATV-OT v1.9.3

## Faster

- **Less CPU.** Each receiver's stream now moves through DATV-OT in blocks. Before, the stream was copied one byte at a time, with a lock on every byte, through the player, recorder, UDP output and TS parser. With four receivers that was millions of operations a second.
- **Wakes when data arrives.** The recorder, UDP output, parser and players now wait for data instead of checking every 1–100 ms. That means less load when idle and less delay on the UDP output and recordings.
- **Two hidden CPU drains removed.** The FFmpeg player used a whole CPU core while a station started. The TS parser could do the same after a retune.
- **UDP output sends 7 TS packets per datagram** (1316 bytes), the usual size for VLC and OBS.

## Fixed

- **Full screen.** Changing the size of the main window no longer shrinks the picture in a receiver's full-screen window. A receiver's video also fits its place in the main window when it comes back.
- **The log can't flood.** "Buffer is empty" warnings are written at most once a minute.

## New

- **CPU use in the log.** Once a minute the log shows a "Load:" line with DATV-OT's CPU use, memory and thread count.

## Installation

Run `DATV-OT-1.9.3-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
