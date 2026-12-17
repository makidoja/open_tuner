# DATV-OT v1.9.6

## Faster

- **Lighter drawing.** The spectrum, constellation and signal meters now create their fonts, pens and brushes once and reuse them. They used to make them on every repaint, several times a second for the spectrum and up to 60 times a second for the meters.
- **Hidden meters stay idle.** A receiver's signal meters checked for new readings 60 times a second even when their Signal tab was hidden: with four receivers, 240 wake-ups a second for nothing. While hidden they now check 4 times a second, and go back to full speed when the tab is shown.

Nothing should look different. The "Load:" line in the log should be a little lower, most of all with the spectrum showing.

## Installation

Run `DATV-OT-1.9.6-Setup.exe`. It installs over earlier versions and keeps your settings.

If DATV-OT is useful to you, you can support its development on Ko-fi: https://ko-fi.com/m0cke. Thank you!

**73 de M0CKE**
