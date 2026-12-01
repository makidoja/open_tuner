#!/bin/sh
# Build the self-extracting installer: makerun.sh <payload dir> <output .run>
set -e
PAYLOAD="$1"; OUT="$2"
tar -czf payload.tar.gz -C "$PAYLOAD" .
cat > "$OUT" <<'HEADER'
#!/bin/sh
# OpenTuner (M0CKE) for Linux - installer. Run:  sh ./this-file.run
# Options: --uninstall, --purge (also removes settings and logs), --extract <dir>
set -e
SKIP=$(awk '/^__PAYLOAD_BELOW__$/ { print NR + 1; exit 0 }' "$0")
if [ "$1" = "--extract" ]; then
    mkdir -p "${2:-opentuner-installer}"
    tail -n +"$SKIP" "$0" | tar -xz -C "${2:-opentuner-installer}"
    echo "Extracted to ${2:-opentuner-installer}"
    exit 0
fi
TMP=$(mktemp -d "${TMPDIR:-/tmp}/opentuner-install.XXXXXX")
trap 'rm -rf "$TMP"' EXIT INT TERM
tail -n +"$SKIP" "$0" | tar -xz -C "$TMP"
sh "$TMP/install.sh" "$@"
exit $?
__PAYLOAD_BELOW__
HEADER
cat payload.tar.gz >> "$OUT"
rm -f payload.tar.gz
chmod +x "$OUT"
