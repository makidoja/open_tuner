# DATV-OT v2.0.12 — follows a changed symbol rate, quieter chat

- **A changed symbol rate is followed** (Auto Scan and Rotate): when a station changes its symbol rate on the same frequency, the receiver takes the new rate after about 5 seconds without a lock, instead of moving on or waiting unlocked. The status shows "NEW SR 500 kS". A locked receiver is never retuned, and WIDE / NARROW still apply.
- **HIDE REPORTS** in BATC Chat: leaves messages with a signal report ("SigReport:") out of the chat, for easier reading. Nothing is deleted: switch it off and they are back.

Both ideas are from DH1RK's OpenReceiver. Thanks, Rudy.

## Installation

Run `DATV-OT-2.0.12-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
