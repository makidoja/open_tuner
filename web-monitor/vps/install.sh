#!/bin/bash
# Install the DATV-OT web monitor's relay on a public server that runs Caddy (Ubuntu / Debian). As root:
#   ./install.sh qo100.example.org 'ssh-ed25519 AAAA... datv-ot-relay'
# The key is the one that ./setup.sh key prints on the PC with the receiver. Run it again to update.
# It adds: a service (datv-ot-relay), a user that can only hold the link from home (datv-relay), and one
# site at the end of the Caddyfile (backed up first, and put back if Caddy does not accept it).
#   ./install.sh remove     takes all of it away again
# GPL v3, M0CKE (DATV-OT).
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
APP=/opt/datv-ot-relay CONF=/etc/datv-ot-relay LINK=datv-relay LINKHOME=/var/lib/datv-relay
CADDY=${CADDYFILE:-/etc/caddy/Caddyfile}
BEGIN="# --- DATV-OT web monitor (added by its install.sh) ---" END="# --- end of DATV-OT web monitor ---"
ok()  { echo "  OK    $*"; }
die() { echo; echo "STOPPED: $*"; exit 1; }
[ "$(id -u)" = 0 ] || die "run this as root."

without_site() { awk -v b="$BEGIN" -v e="$END" '$0==b{skip=1} !skip{print} $0==e{skip=0}' "$CADDY"; }

# Put a new Caddyfile in place only if Caddy accepts it; the old one stays beside it.
use_caddyfile() {
    local new=$1 old said
    old="$CADDY.before-datv-ot-$(date +%Y%m%d-%H%M%S)"
    chmod 644 "$new"
    # Checked as Caddy's own user, so that the check leaves no files behind that Caddy cannot write.
    said=$(cd / && runuser -u caddy -- env HOME=/var/lib/caddy caddy validate --adapter caddyfile --config "$new" 2>&1) ||
        { echo "$said" | tail -3; rm -f "$new"; die "Caddy does not accept the change: your Caddyfile was not touched."; }
    cp -p "$CADDY" "$old" && cat "$new" > "$CADDY" && rm -f "$new"
    if ! systemctl reload caddy; then
        cat "$old" > "$CADDY"; systemctl reload caddy
        die "Caddy could not load it: your old Caddyfile is back ($old)."
    fi
    ok "Caddy reloaded (your old Caddyfile: $old)"
}

if [ "${1:-}" = remove ]; then
    systemctl disable --now datv-ot-relay 2>/dev/null
    rm -f /etc/systemd/system/datv-ot-relay.service; systemctl daemon-reload
    if grep -qF "$BEGIN" "$CADDY" 2>/dev/null; then n=$(mktemp /etc/caddy/.datv-ot.XXXX); without_site > "$n"; use_caddyfile "$n"; fi
    pkill -u "$LINK" 2>/dev/null; userdel "$LINK" 2>/dev/null
    rm -f /etc/ssh/sshd_config.d/60-$LINK.conf; systemctl reload ssh 2>/dev/null
    rm -rf /opt/datv-ot-relay /etc/datv-ot-relay /var/lib/datv-relay
    ok "removed"; exit 0
fi

SITE=${1:-} KEY=${2:-}
[[ "$SITE" =~ ^[a-z0-9-]+(\.[a-z0-9-]+)+$ ]] || die "use: ./install.sh qo100.example.org 'ssh-ed25519 AAAA... datv-ot-relay'"
[[ -n "$KEY" || -s $LINKHOME/.ssh/authorized_keys ]] || die "the second part is missing: the key that ./setup.sh key prints on the PC with the receiver."
[[ -z "$KEY" || "$KEY" =~ ^ssh-ed25519\ [A-Za-z0-9+/=]{60,80}(\ [A-Za-z0-9@._-]+)?$ ]] || die "that is not a whole key: copy the line that ./setup.sh key prints, inside quotes."
command -v caddy >/dev/null && [ -f "$CADDY" ] || die "no Caddy with a Caddyfile here ($CADDY)."
command -v python3 >/dev/null || die "python3 is missing: apt install python3"
for p in 18080 18090; do
    who=$(ss -Hltnp "sport = :$p" 2>/dev/null)
    [ -z "$who" ] || echo "$who" | grep -qE 'sshd|python3' || die "port $p is in use by something else: $who"
done

echo "Relay:"
mkdir -p $APP/web $CONF
cp "$HERE/relay.py" $APP/ && cp "$HERE"/web/* $APP/web/ || die "could not copy the files."
chmod 755 $APP $APP/web $CONF; chmod 644 $APP/web/*; chmod 755 $APP/relay.py
[ -f $CONF/relay.json ] || cat > $CONF/relay.json <<J
{
  "title": "QO-100 Wideband Monitor",
  "station": "M0CKE",
  "max_viewers": 40,
  "max_per_address": 10,
  "eco_above_viewers": 10,
  "idle_minutes": 15
}
J
chmod 644 $CONF/relay.json
cat > /etc/systemd/system/datv-ot-relay.service <<U
[Unit]
Description=DATV-OT web monitor relay
After=network.target

[Service]
ExecStart=/usr/bin/python3 $APP/relay.py
Environment=RELAY_CONF=$CONF/relay.json PYTHONDONTWRITEBYTECODE=1
Restart=always
RestartSec=5
DynamicUser=yes
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes
PrivateDevices=yes
NoNewPrivileges=yes
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX
MemoryMax=600M

[Install]
WantedBy=multi-user.target
U
systemctl daemon-reload && systemctl enable -q datv-ot-relay && systemctl restart datv-ot-relay || die "the relay did not start: journalctl -u datv-ot-relay -n 20"
for _ in 1 2 3 4 5 6 7 8 9 10; do
    up=$(python3 -c "import urllib.request as u; print(u.urlopen('http://127.0.0.1:18090/about', timeout=2).status)" 2>/dev/null) && break; sleep 1
done
[ "${up:-}" = 200 ] || die "the relay does not answer: journalctl -u datv-ot-relay -n 20"
ok "running, on this server only (port 18090)"

echo "Link from home:"
id $LINK >/dev/null 2>&1 || useradd --system --create-home --home-dir $LINKHOME --shell /usr/sbin/nologin $LINK || die "could not add the user $LINK."
usermod -p '*' $LINK
if [ -n "$KEY" ]; then
    mkdir -p $LINKHOME/.ssh
    # What the key may do: hold the monitor's port open. No login, no commands, no other ports.
    echo "restrict,port-forwarding,permitlisten=\"127.0.0.1:18080\",permitopen=\"127.0.0.1:1\",command=\"/bin/false\" $KEY" > $LINKHOME/.ssh/authorized_keys
    chown -R $LINK: $LINKHOME/.ssh; chmod 700 $LINKHOME/.ssh; chmod 600 $LINKHOME/.ssh/authorized_keys
fi
# A link whose internet changed or failed must go within a minute: it holds the port, and the new one is refused.
if [ -d /etc/ssh/sshd_config.d ]; then
    printf 'Match User %s\n    ClientAliveInterval 15\n    ClientAliveCountMax 3\n' "$LINK" > /etc/ssh/sshd_config.d/60-$LINK.conf
    if sshd -t 2>/dev/null; then systemctl reload ssh 2>/dev/null || systemctl reload sshd 2>/dev/null; else rm -f /etc/ssh/sshd_config.d/60-$LINK.conf; fi
fi
ok "the user $LINK can hold the link, and nothing else"
s=$(sshd -T -C user=$LINK,host=x,addr=1.2.3.4 2>/dev/null)
echo "$s" | grep -qiE '^allowusers' && ! echo "$s" | grep -iE '^allowusers' | grep -qw $LINK && echo "        NOTE: sshd has AllowUsers without $LINK: add it there, then: systemctl reload ssh"
echo "$s" | grep -qi '^allowgroups' && echo "        NOTE: sshd has AllowGroups: $LINK must be in one of them"
echo "$s" | grep -qiE '^allowtcpforwarding (no|local)' && echo "        NOTE: sshd has AllowTcpForwarding off: it must be on for $LINK"

echo "Web address:"
here=$(ip -o addr show scope global | awk '{sub(/\/.*/,"",$4); print $4}'); there=$(getent ahosts "$SITE" | awk '{print $1}' | sort -u)
if ! echo "$there" | grep -qxFf <(echo "$here"); then
    echo "        $SITE does not lead to this server yet (it gives: $(echo ${there:-nothing}))."
    echo "        Add the DNS record  $SITE  A  $(echo "$here" | grep -v : | head -1)"
    echo "        then, a few minutes later:  ./install.sh $SITE"
    exit 0
fi
if without_site | grep -qE "(^|[ ,])(https?://)?${SITE//./\\.}([ ,:{]|\$)"; then
    die "$SITE is already in your Caddyfile: not changed. Take it out there first, or choose another name."
fi
n=$(mktemp /etc/caddy/.datv-ot.XXXX)
{ without_site; echo "$BEGIN"; cat <<C
$SITE {
	reverse_proxy 127.0.0.1:18090 {
		header_up X-Real-IP {remote_host}
		flush_interval -1
	}
}
C
echo "$END"; } > "$n"
if cmp -s "$n" "$CADDY"; then rm -f "$n"; ok "already set up"; else use_caddyfile "$n"; fi
echo
echo "Open https://$SITE  (the certificate can take a minute the first time)"
