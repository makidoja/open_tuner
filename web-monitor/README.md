# DATV-OT web monitor

A watch-only web page for the QO-100 wideband transponder. One SDRplay RSP receives the whole band;
every station that comes on the air gets a receiver by itself (up to 8) and appears on the page with
live video. Visitors can watch, listen and choose HD or ECO. Nothing on the page can tune. The layout can be automatic, 1 x 6, 2 x 4, 3 x 3 or 4 x 2 (across x down; 4 x 2 puts all eight on one screen; stations beyond the last row go on below it); `?layout=4x2` in the address opens it that way. CHAT opens BATC's own wideband chat page in a window beside the monitor.

## What it needs

- A 64-bit Linux PC with an AVX2 processor. For 8 stations with video: a 6-core Intel with built-in
  graphics (i5-12500 or similar), 16 GB, a wired network.
- An SDRplay RSP on a QO-100 dish: LNB on horizontal (18 V), its supply kept away from the RSP by a
  DC block.
- `sudo apt install ffmpeg python3-numpy python3-soapysdr soapysdr-tools`, the SDRplay API and
  SoapySDRPlay3 (the same as DATV-OT's SDR kit). For Intel graphics: `sudo apt install
  intel-media-va-driver`, and your user in the `render` group.

## Run it

Close DATV-OT's own SDR receiver first (one program at a time can use the RSP), unpack the kit, then:

    cd datv-ot-web-monitor
    ./setup.sh             # packages, SDRplay module, starts at every boot
    ./setup.sh check       # tests the processor, the SDRplay at 10 MS/s and the video encoder
    ./setup.sh calibrate   # once, LNB connected: measures the SDRplay's own filter so it can be corrected
    ./setup.sh gain        # finds the SDRplay gain that receives best, measured on the beacon
    ./setup.sh headless    # optional: no desktop, no sleep, lid can be shut (undo: ./setup.sh desktop)

By hand, without setup: `./monitor.py`.

Open `http://<this PC's address>:8080`. The beacon is used to correct the LNB's frequency error; it
is never shown.

Settings are in `~/.config/datv-ot-web/settings.json`, written on the first run; restart after a change.

| Setting | |
|---|---|
| `lnb_lo_mhz` | the LNB's oscillator, 9750 |
| `lna_state`, `if_gr` | RSP gain: 0 = most RF gain; IF gain reduction 20-59 dB, `null` = automatic |
| `receivers` | most stations at once, 1-8 |
| `ignore_mhz` | downlink frequencies never to tune, e.g. `[10494.98]` |
| `max_viewers`, `eco_above_viewers` | the most viewers, and from how many everyone gets ECO |
| `idle_minutes` | an untouched page stops its video after this long; 0 = never |
| `encoder` | `auto`, `vaapi` (Intel / AMD), `nvenc`, `x264` (processor only) |

## On the internet: the relay (`vps/relay.py`)

It is made for your own network: do not open port 8080 on the router. Visitors go to `relay.py` on a
public server, which takes one copy of the spectrum and video from home and shares it out. The PC at home
makes the connection (an SSH tunnel, so CGNAT does not matter) with a key that can do nothing else:

    ./setup.sh key                         # on the PC with the receiver: prints its key
    ./install.sh qo100.example.org 'KEY'   # on the server, as root, in the unpacked datv-ot-relay kit (needs Caddy)
    ./setup.sh tunnel SERVER [SSH-PORT]    # on the PC with the receiver

The relay listens on the server itself only (port 18090); Caddy there gives it HTTPS and passes the visitor's
address as `X-Real-IP`. Its settings are in `/etc/datv-ot-relay/relay.json`: most viewers,
pages per address, from how many viewers everyone gets ECO. With nobody watching, nothing leaves home.

## The line at the bottom of the page

It names the SDR and this PC by itself. In `settings.json`, `"antenna": "1.2 m dish"` adds to it, and
`"equipment": "..."` replaces it with your own words (`""` for nothing).

## Starting it as you like it

Add these to the address, in any mix: `?layout=4x2&quality=hd`

| | |
|---|---|
| `layout=` | `auto`, `1x6`, `2x4`, `3x3`, `4x2` |
| `quality=` | `auto` (HD where a picture is large, ECO where it is small), `hd`, `eco` |
| `text=` | `on`, `off`: the stations' texts |
| `spectrum=` | `on`, `off` |
| `panels=` | `off`: without the lists under the pictures |
| `sound=` | `a` to `h`: that receiver's sound, or several (`ac`). The browser must allow sound without a click |
| `volume=` | 1 to 100 |
| `rx=` | 0 to 7: only that receiver, without the rest of the page |
| `call=` | a callsign: its signal report |
| `fav=` | callsigns that always come first, such as `DK0TE,M0CKE` |
| `page=` | `activity`: the last seven days |

## One picture for a video streamer

`feed.py` sends the spectrum and up to eight stations, as large as their number allows, with those recently seen below, as one 1080p H.264 stream to the
[BATC streamer](https://batc.org.uk/live/): no browser, no screen, no sound.

    sudo apt install python3-pil fonts-open-sans
    python3 feed.py --test out.mp4      # half a minute into a file, to look at first
    python3 feed.py --setup             # asks for the stream name and key, and starts it, also after a restart of the PC
    python3 feed.py --remove            # stops it and forgets the key

It counts as one viewer, so the receivers never rest while it runs. The key is kept in `~/.config/datv-ot-web/feed.json`,
readable by you only; `kbps` (1800) and `height` (1080) can be changed there.

## Clips, free frequencies, tuning, activity

- The arrow on a picture saves its **last 30 seconds** as an MP4. The receiver keeps that much of the video it makes
  anyway, in memory; nothing is encoded again, and nothing is kept.
- **FREE** lists where there is room for a symbol rate: the usual frequencies, less those near a station or where the
  spectrum shows something.
- **TUNE**, on a station's signal report, shows its MER across the screen, averaged over a second, with a tone that rises
  an octave for every 6 dB.
- **ACTIVITY** sums up the last seven days from the list of stations seen.
- The star on a picture makes that station a favourite, in this browser: it always comes first.

## Delay

A page keeps 3 seconds of each picture in hand. Where a picture runs dry it waits a moment, then stays a second further
behind, up to 6; the other stations stay as they are. Stations of 125 kS and below start at 6.

## A station's text

A station that sends a programme guide (EIT, present event; DATV-TX's EIT tab makes one) gets a TXT mark, and its title
and text run under the picture. A click on TXT hides or shows them, for that viewer.

## Recently seen, and signal reports

The page lists who was on, with the best MER and a small still; its signal report shows the last picture large while the station is off, and a click on one of its times on the air shows the picture from then. A click on a callsign, or `?call=M0CKE` in the address,
opens that station's signal report: MER and margin now and over the last 30 minutes, and its earlier times on the air.
It is kept in `~/.config/datv-ot-web/seen` for `"seen_days"` days (30; 0 = no list at all; the readings for the graph one day).

`./monitor.py --forget CALL`, then a restart, removes a station and does not list it again.

The report also shows the station's height against the beacon's (it needs `./setup.sh calibrate` once), and SAVE PICTURE
makes an image of it. At 2 dB over the beacon the page asks to turn the power down.

## Alerts, waterfall, usual activity

ALERTS tells when a station comes on, as long as the page is open; left alone it stops the video and goes on listening, and
the PC at home then makes no pictures. The waterfall is the last ten minutes. Usual activity is learned from the stations
on the air, hour by hour, for 60 days.

## A message when it fails

The relay asks the PC at home once a minute how it is (`/health`). With `"notify_url"` in `/etc/datv-ot-relay/relay.json`,
such as `https://ntfy.sh/a-name-nobody-guesses`, it sends a message after three minutes without the PC, the SDR or its
signal, or when the beacon has been missing for 15 minutes, and another when it is back. `relay.py --test-message` tries it.

## Recordings for fault-finding

The first AV1 picture of a station, and any picture that does not decode, leaves 20 seconds of the stream in
`~/.config/datv-ot-web/samples` (the newest eight are kept).

## Not yet

- H.266 needs an ffmpeg with a VVC decoder (7.1 or later).

## Testing without the SDR

`test/make_test_band.py` makes a band with real DVB-S2 stations; `./monitor.py --file band.s16` plays it.

## Licence

GPL v3. Receiver `s2rx`: based on OnAir by Kristijonas Adomaitis - https://on-air.dev - by way of
Daniel HB9IIU's SDR-Tiouner. Video in the browser: hls.js (Apache 2.0, `web/hls.js-LICENSE.txt`).
