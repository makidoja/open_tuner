# OpenTuner M0CKE v1.7.12

## Fixed

- **MiniTiouner LO not saved.** The LO typed in a receiver panel was only used live and went back to the saved value at restart. It is now saved for each tuner (the same value as Offset1 / Offset2 in the MiniTiouner settings).

## New

- **YouTube and Twitch in STREAMS.** Page links such as `https://www.twitch.tv/g8koe` are web pages, not streams. OpenTuner now uses the free tool **yt-dlp** to find the stream behind the page; the first time, it offers to download yt-dlp (about 18 MB, from github.com/yt-dlp). The channel must be live.
- **Full-screen hint** ("ESC or right-click to exit") now disappears after 4 seconds.

## Tip

- **SRT streams** (e.g. `srt://host:8890?streamid=read:name`): use the **MPV** player (Media Settings), which supports SRT and https.

## Installation

Run `OpenTuner-M0CKE-1.7.12-Setup.exe`. It installs over earlier versions and keeps your settings.

If OpenTuner is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
