## OpenTuner (M0CKE) for Linux 1.0.11

### Fixed

- **https and SRT streams.** The bundled MPV now plays `https://` addresses (HLS etc.) and SRT streams such as `srt://host:8890?streamid=read:name`.
- **Window flickering, blank dials or buttons.** On some graphics drivers the window lost its buttons, text and dials. Tick **SETTINGS → Software drawing** and restart OpenTuner (or start it with `OPENTUNER_SOFTWARE_RENDER=1`).

### New

- **YouTube and Twitch in STREAMS.** Page links such as `https://www.twitch.tv/g8koe` are web pages, not streams. OpenTuner uses the free tool **yt-dlp** to find the stream behind the page: press **GET YT-DLP** in STREAMS once (about 35 MB, from github.com/yt-dlp). The channel must be live.
- **Hide the full-screen bar.** **SETTINGS → Show the "Exit full screen" bar** can be turned off for a clean picture; Esc and F11 still exit.

**Install:** download `OpenTuner-M0CKE-1.0.11-Linux-Install.run` and run `sh OpenTuner-M0CKE-1.0.11-Linux-Install.run` (no sudo). Installed copies also get it with the UPDATE button.

Feedback and bug reports: jim@m0cke.co.uk. If OpenTuner is useful to you: https://ko-fi.com/m0cke. 73 de M0CKE
