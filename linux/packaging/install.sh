#!/bin/sh
# DATV-OT for Linux - installs for the current user, no sudo needed.
#
#   program   ~/.local/share/opentuner-m0cke/app/
#   command   ~/.local/bin/opentuner (and datv-ot)
#   menu      ~/.local/share/applications/opentuner-m0cke.desktop
#   icon      ~/.local/share/icons/hicolor/*/apps/opentuner-m0cke.(png|svg)
#
# Settings (~/.config/opentuner-m0cke) and logs (~/.local/share/opentuner-m0cke/logs)
# are kept on upgrade and on uninstall (use --purge to remove them too).
set -e

DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
BASE="$DATA/opentuner-m0cke"
APP="$BASE/app"
BIN="$HOME/.local/bin"
MENU="$DATA/applications/opentuner-m0cke.desktop"
ICONS="$DATA/icons/hicolor"
CONFIG="${XDG_CONFIG_HOME:-$HOME/.config}/opentuner-m0cke"

refresh() {
    command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$DATA/applications" 2>/dev/null || true
    # Only refresh an icon cache that already exists: creating one in the home
    # folder would hide icons other apps add there later.
    if [ -f "$ICONS/icon-theme.cache" ] && command -v gtk-update-icon-cache >/dev/null 2>&1; then
        gtk-update-icon-cache -q -t "$ICONS" 2>/dev/null || true
    fi
    touch "$ICONS" 2>/dev/null || true
    command -v xdg-desktop-menu >/dev/null 2>&1 && xdg-desktop-menu forceupdate 2>/dev/null || true
}

uninstall() {
    rm -rf "$APP"
    rm -f "$BIN/opentuner" "$BIN/datv-ot" "$MENU" "$BASE/uninstall.sh"
    find "$ICONS" -name 'opentuner-m0cke.*' -delete 2>/dev/null || true
    if [ "$1" = "--purge" ]; then
        rm -rf "$BASE" "$CONFIG"
        echo "DATV-OT removed, with its settings and logs."
    else
        rmdir "$BASE" 2>/dev/null || true
        echo "DATV-OT removed. Settings kept in $CONFIG (use --purge to remove them too)."
    fi
    refresh
}

# Used by the in-app updater: wait for DATV-OT (PID) to close, then reopen it.
WAIT_PID=""
RELAUNCH=0
while [ $# -gt 0 ]; do
    case "$1" in
        --wait-pid) WAIT_PID="$2"; shift 2 ;;
        --relaunch) RELAUNCH=1; shift ;;
        *) break ;;
    esac
done
if [ -n "$WAIT_PID" ]; then
    i=0
    while kill -0 "$WAIT_PID" 2>/dev/null && [ $i -lt 120 ]; do sleep 0.5; i=$((i + 1)); done
fi

case "$1" in
    --uninstall) uninstall "$2"; exit 0 ;;
    --purge) uninstall --purge; exit 0 ;;
esac

SRC="$(cd "$(dirname "$0")" && pwd)"
VERSION="$(cat "$SRC/VERSION" 2>/dev/null || echo "")"
if pgrep -x opentuner >/dev/null 2>&1; then
    echo "DATV-OT is running: close it first, then run the installer again."
    exit 1
fi

echo "Installing DATV-OT $VERSION for ${USER:-$(id -un)} ..."
mkdir -p "$BASE" "$BIN" "$DATA/applications"
rm -rf "$APP.new"
cp -a "$SRC/app" "$APP.new"
chmod +x "$APP.new/opentuner"
rm -rf "$APP"
mv "$APP.new" "$APP"
ln -sf "$APP/opentuner" "$BIN/opentuner"
ln -sf "$APP/opentuner" "$BIN/datv-ot"

for f in "$SRC"/icons/opentuner-*.png; do
    size="$(basename "$f" .png | sed 's/opentuner-//')"
    mkdir -p "$ICONS/${size}x${size}/apps"
    cp "$f" "$ICONS/${size}x${size}/apps/opentuner-m0cke.png"
done
mkdir -p "$ICONS/scalable/apps"
cp "$SRC/opentuner.svg" "$ICONS/scalable/apps/opentuner-m0cke.svg"

# Menu entry with the full path, so it works even when ~/.local/bin is not on PATH.
sed -e "s|^Exec=.*|Exec=\"$APP/opentuner\"|" "$SRC/opentuner.desktop" > "$MENU"
chmod +x "$MENU"

cp "$SRC/install.sh" "$BASE/uninstall.sh"
chmod +x "$BASE/uninstall.sh"
sed -i 's|^case "\$1" in$|[ -z "$1" ] \&\& set -- --uninstall\ncase "$1" in|' "$BASE/uninstall.sh"
refresh

if [ "$RELAUNCH" = 1 ]; then
    echo "Reopening DATV-OT ..."
    if command -v setsid >/dev/null 2>&1; then
        setsid -f "$APP/opentuner" >/dev/null 2>&1 < /dev/null
    else
        nohup "$APP/opentuner" >/dev/null 2>&1 < /dev/null &
    fi
fi

echo ""
echo "Done. Open it from your applications menu: DATV-OT."
echo "  (or type: opentuner)"
echo "  Uninstall: $BASE/uninstall.sh   (add --purge to remove settings and logs)"

# Video player check: VLC or MPV must be installed.
have_vlc=0; have_mpv=0
if command -v ldconfig >/dev/null 2>&1; then
    ldconfig -p 2>/dev/null | grep -q 'libvlc.so.5' && have_vlc=1
    ldconfig -p 2>/dev/null | grep -q 'libmpv.so.2' && have_mpv=1
fi
if [ $have_vlc = 0 ] && [ $have_mpv = 0 ]; then
    echo ""
    echo "Video needs VLC or MPV. On Ubuntu / Debian / Mint:"
    echo "  sudo apt install vlc        (or: sudo apt install libmpv2)"
fi
if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -q "Status: active"; then
    echo ""
    echo "Your firewall is on. Allow the PicoTuner / WinterHill ports with:"
    echo "  sudo ufw allow 9901,9941:9942,9997/udp"
fi
