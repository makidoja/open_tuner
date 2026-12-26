#!/bin/bash
# Set up the DATV-OT web monitor on a Linux PC or laptop (Ubuntu, Kubuntu, Xubuntu, Mint, Debian).
#   ./setup.sh             install what is missing, build the SDRplay module, start at every boot
#   ./setup.sh check       test this PC: processor, SDRplay speed, video encoder (changes nothing)
#   ./setup.sh calibrate   measure the SDRplay's own filter once, LNB connected (a minute)
#   ./setup.sh gain        find the SDRplay gain that receives best, LNB connected (two minutes)
#   ./setup.sh headless    from the next restart: no desktop, never sleeps, lid can be shut
#   ./setup.sh desktop     undo headless
#   ./setup.sh key         this PC's key, for the relay's install.sh on your public server
#   ./setup.sh tunnel SERVER [SSH-PORT]    link this PC to that server
# Run it as your own user, not with sudo: it asks for your password when it needs it.
# GPL v3, M0CKE (DATV-OT).
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
HOME_DIR="$HOME/datv-ot-web-monitor"
LID=/etc/systemd/logind.conf.d/datv-ot-web.conf
ok()   { echo "  OK    $*"; }
bad()  { echo "  FAIL  $*"; FAILED=1; }
note() { echo "        $*"; }
die()  { echo; echo "STOPPED: $*"; exit 1; }
FAILED=0
[ "$(id -u)" != 0 ] || die "run this as your own user, without sudo."

api_there()    { ldconfig -p | grep -q libsdrplay_api || ls /usr/local/lib/libsdrplay_api.so* >/dev/null 2>&1; }
module_there() { command -v SoapySDRUtil >/dev/null && SoapySDRUtil --info 2>/dev/null | grep -i 'factories' | grep -qi sdrplay; }

processor() {
    [ "$(uname -m)" = x86_64 ] || die "this needs a 64-bit Intel or AMD PC (this one is $(uname -m))."
    echo "Processor: $(sed -n 's/^model name.*: //p' /proc/cpuinfo | head -1), $(nproc) threads, $(awk '/MemTotal/{printf "%.0f", $2/1048576}' /proc/meminfo) GB"
    grep -qw avx2 /proc/cpuinfo || die "this processor has no AVX2, which the receiver needs."
    ok "AVX2"
}

# The graphics chip for the video: the Intel one, if there are two (as monitor.py).
render_node() {
    local v
    v=$(grep -lx 0x8086 /sys/class/drm/renderD*/device/vendor 2>/dev/null | head -1)
    [ -n "$v" ] || v=$(ls /sys/class/drm/renderD*/device/vendor 2>/dev/null | head -1)
    v=${v#/sys/class/drm/}; echo "/dev/dri/${v:-renderD128}" | sed 's#/device/vendor$##'
}

encoder() {
    local node; node=$(render_node)
    echo "Video encoder:"
    if ls /dev/dri/renderD* >/dev/null 2>&1 && [ ! -w "$node" ]; then
        note "you are not in the 'render' group yet (setup adds you; it counts after a restart)"
    fi
    if ffmpeg -v error -vaapi_device "$node" -f lavfi -i testsrc=s=1280x720:d=1 \
         -vf format=nv12,hwupload -c:v h264_vaapi -b:v 1500k -maxrate 1900k -bufsize 3000k -f null - >/dev/null 2>&1; then ok "graphics chip (vaapi, $node)"
    elif ffmpeg -v error -f lavfi -i testsrc=s=1280x720:d=1 -vf format=yuv420p -c:v h264_nvenc -f null - >/dev/null 2>&1; then ok "NVIDIA (nvenc)"
    else
        note "processor only (x264): fine for a few stations, heavy for eight"
        grep -q GenuineIntel /proc/cpuinfo && note "Intel graphics: try  sudo apt install intel-media-va-driver-non-free  (it needs Ubuntu's 'multiverse')"
    fi
}

radio() {
    echo "SDRplay:"
    api_there || { bad "the SDRplay API is not installed (run ./setup.sh)"; return; }
    module_there || { bad "SoapySDR has no SDRplay module (run ./setup.sh)"; return; }
    if systemctl --user is-active --quiet datv-ot-web 2>/dev/null; then
        note "the monitor is running and has the SDRplay, so it is not tested."
        note "To test: systemctl --user stop datv-ot-web, check, then start it again."
        return
    fi
    if ! SoapySDRUtil --find="driver=sdrplay" 2>/dev/null | grep -qi 'driver = sdrplay'; then
        bad "no SDRplay found. Plugged straight into a USB port? In use by DATV-OT or SDRuno?"
        note "Then: sudo systemctl restart sdrplay"
        return
    fi
    ok "found: $(SoapySDRUtil --find='driver=sdrplay' 2>/dev/null | sed -n 's/^ *label = //p' | head -1)"
    note "taking 10 seconds at 10 MS/s..."
    python3 - "$HERE/soapy_rx.py" <<'P'
import subprocess, sys, time
import numpy as np
p = subprocess.Popen([sys.executable, sys.argv[1], "--driver", "sdrplay", "-f", "745000000", "-s", "10000000",
                      "--lna-state", "2"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
first = p.stdout.read(4_000_000)              # the start is not counted
t0, n, peak, power = time.monotonic(), 0, 0, []
while first and time.monotonic() - t0 < 10:
    d = p.stdout.read(1 << 20)
    if not d:
        break
    n += len(d)
    if n % (32 << 20) < (1 << 20):
        a = np.frombuffer(d, np.int16).astype(float)
        peak = max(peak, abs(a).max())
        power.append((a * a).mean())
secs = time.monotonic() - t0
p.terminate()
try:
    err = p.communicate(timeout=10)[1].decode(errors="replace")
except subprocess.TimeoutExpired:
    p.kill()
    err = ""
rate = n / 4 / secs / 1e6 if n else 0
if rate < 9.8:
    print("  FAIL  %.2f MS/s arrived, 10 are needed. Try another USB port, no hub." % rate)
    print("        " + "\n        ".join(err.strip().splitlines()[-4:]))
    sys.exit(1)
print("  OK    %.2f MS/s arrived" % rate)
print("        level %.0f dBFS, peak %.0f dBFS (peaks near 0 = too much gain: raise lna_state)"
      % (10 * np.log10(np.mean(power) / 32768 ** 2 + 1e-12), 20 * np.log10(peak / 32768 + 1e-9)))
P
    [ $? = 0 ] || FAILED=1
}

install_all() {
    processor
    [ -x "$HERE/s2rx" ] && [ -x "$HERE/split" ] || die "run this from the unpacked kit (s2rx and split are not here)."
    command -v apt-get >/dev/null || die "this script is for Ubuntu, Mint and Debian (apt)."
    echo "Packages:"
    local pk="ffmpeg python3-numpy python3-soapysdr soapysdr-tools libsoapysdr-dev build-essential cmake git openssh-server"
    # Intel: the free build of the driver cannot keep to a bit rate, so it is of no use here.
    if grep -q GenuineIntel /proc/cpuinfo; then
        if [ -n "$(apt-cache madison intel-media-va-driver-non-free 2>/dev/null)" ]; then pk="$pk intel-media-va-driver-non-free"
        else pk="$pk intel-media-va-driver"; fi
    fi
    grep -q AuthenticAMD /proc/cpuinfo && pk="$pk mesa-va-drivers"
    sudo apt-get update -qq || die "apt could not update the package lists (see above)."
    # shellcheck disable=SC2086
    sudo apt-get install -y -qq $pk || die "a package could not be installed (see above)."
    ok "installed"

    for g in render video; do getent group $g >/dev/null && sudo usermod -aG $g "$USER"; done

    if ! api_there; then
        die "the SDRplay API is missing. It has its own licence to accept, so install it yourself:
  1. Download 'Linux (x64 & ARM32/ARM64) 3.15' from https://www.sdrplay.com/api/
  2. chmod +x SDRplay_RSP_API-Linux-*.run && sudo ./SDRplay_RSP_API-Linux-*.run
  3. Run ./setup.sh again."
    fi
    ok "SDRplay API"
    if ! module_there; then
        echo "Building SoapySDRPlay3 (a minute or two):"
        local w; w=$(mktemp -d)
        { git clone -q --depth 1 https://github.com/pothosware/SoapySDRPlay3 "$w/src" &&
          cmake -S "$w/src" -B "$w/b" -DCMAKE_BUILD_TYPE=Release && cmake --build "$w/b" -j"$(nproc)" &&
          sudo cmake --install "$w/b" && sudo ldconfig; } >"$w/log" 2>&1 ||
            { tail -15 "$w/log"; die "SoapySDRPlay3 did not build (full log: $w/log)."; }
        rm -rf "$w"
        module_there || die "SoapySDRPlay3 was built, but SoapySDR does not list it: send me 'SoapySDRUtil --info'."
    fi
    ok "SoapySDR has the SDRplay module"
    # The kernel's own TV driver takes an RSP1 before the SDRplay API can: keep it away.
    if ! grep -qs '^blacklist msi2500' /etc/modprobe.d/*.conf; then
        printf 'blacklist %s\n' msi2500 msi001 sdr_msi3101 | sudo tee /etc/modprobe.d/datv-ot-sdrplay.conf >/dev/null
    fi
    if lsmod | grep -q '^msi2500'; then
        sudo modprobe -r msi2500 msi001 2>/dev/null; sudo systemctl restart sdrplay 2>/dev/null; sleep 3
    fi
    ok "the kernel's TV driver leaves the SDRplay alone"

    if [ "$HERE" != "$HOME_DIR" ]; then
        mkdir -p "$HOME_DIR" && cp -R "$HERE/." "$HOME_DIR/" || die "could not copy the kit to $HOME_DIR."
        ok "kit copied to $HOME_DIR"
    fi
    encoder
    radio
    mkdir -p "$HOME/.config/systemd/user"
    cp "$HOME_DIR/datv-ot-web.service" "$HOME/.config/systemd/user/"
    sudo loginctl enable-linger "$USER"
    systemctl --user daemon-reload && systemctl --user enable -q datv-ot-web && systemctl --user restart datv-ot-web ||
        die "the service could not be started (see above)."
    ok "the monitor is running, and starts at every boot"
    echo
    echo "Watch:  http://$(hostname -I | awk '{print $1}'):8080"
    echo "Log:    journalctl --user -u datv-ot-web -f"
    echo "Restart the laptop once, so the video encoder permission counts."
    [ $FAILED = 0 ] || echo "Some checks FAILED above: put those right first, then ./setup.sh check"
}

headless() {
    systemctl is-active --quiet ssh || systemctl is-active --quiet ssh.socket ||
        die "SSH is not running, so you could not get back in: run ./setup.sh first."
    sudo systemctl set-default multi-user.target >/dev/null 2>&1 || die "could not change the start-up mode."
    sudo systemctl mask sleep.target suspend.target hibernate.target hybrid-sleep.target >/dev/null 2>&1
    sudo mkdir -p "$(dirname "$LID")"
    printf '[Login]\nHandleLidSwitch=ignore\nHandleLidSwitchExternalPower=ignore\nHandleLidSwitchDocked=ignore\nIdleAction=ignore\n' |
        sudo tee "$LID" >/dev/null
    ok "from the next restart: no desktop, no sleep, lid ignored"
    if ip route get 1.1.1.1 2>/dev/null | grep -q 'dev wl'; then
        note "WARNING: this laptop is on Wi-Fi. A Wi-Fi password saved for your user only is not used"
        note "without the desktop. Use a network cable, or in the Wi-Fi settings tick"
        note "'available to all users', BEFORE you restart."
    fi
    echo "Before you restart, try from your other PC:  ssh $USER@$(hostname -I | awk '{print $1}')"
    echo "Then:  sudo reboot      Desktop back again:  ./setup.sh desktop"
}

desktop() {
    sudo systemctl set-default graphical.target >/dev/null 2>&1
    sudo systemctl unmask sleep.target suspend.target hibernate.target hybrid-sleep.target >/dev/null 2>&1
    sudo rm -f "$LID"
    ok "the desktop is back from the next restart (sudo reboot)"
}

key_file="$HOME/.ssh/datv-ot-relay"
make_key() {
    mkdir -p "$HOME/.ssh" && chmod 700 "$HOME/.ssh"
    [ -f "$key_file" ] || ssh-keygen -q -t ed25519 -N '' -C datv-ot-relay -f "$key_file" || die "could not make a key."
}

show_key() {
    make_key
    echo "This PC's key, for ./install.sh on the server (it can do nothing there but hold the link):"
    echo
    cat "$key_file.pub"
}

tunnel() {
    local to="${1:-}" port="${2:-22}"
    [[ "$to" =~ ^[A-Za-z0-9.:-]+$ ]] && to="datv-relay@$to"
    [[ "$to" =~ ^[A-Za-z0-9._-]+@[A-Za-z0-9.:-]+$ && "$port" =~ ^[0-9]+$ ]] || die "use: ./setup.sh tunnel SERVER [SSH-PORT]"
    make_key
    local fwd=(-N -T -i "$key_file" -p "$port" -o IdentitiesOnly=yes -o BatchMode=yes -o ExitOnForwardFailure=yes
               -o StrictHostKeyChecking=accept-new -o ConnectTimeout=15
               -o ServerAliveInterval=15 -o ServerAliveCountMax=3 -R 127.0.0.1:18080:127.0.0.1:8080)
    systemctl --user stop datv-ot-tunnel 2>/dev/null
    timeout 8 ssh "${fwd[@]}" "$to"
    [ $? = 124 ] || die "the link did not stay up (see above). Has ./install.sh been run on the server with this PC's key (./setup.sh key)?"
    ok "the link to $to works"
    mkdir -p "$HOME/.config/systemd/user"
    printf '%s\n' "[Unit]" "Description=DATV-OT web monitor: link to the public server" "" "[Service]" \
        "ExecStart=/usr/bin/ssh ${fwd[*]} $to" "Restart=always" "RestartSec=10" "" "[Install]" "WantedBy=default.target" \
        > "$HOME/.config/systemd/user/datv-ot-tunnel.service"
    systemctl --user daemon-reload && systemctl --user enable -q datv-ot-tunnel && systemctl --user restart datv-ot-tunnel ||
        die "the link's service could not be started."
    ok "it starts at every boot, and reconnects by itself"
}

calibrate() {
    echo "Measuring the SDRplay's own filter (leave the LNB connected):"
    systemctl --user stop datv-ot-web 2>/dev/null; sleep 3
    python3 "$HOME_DIR/monitor.py" --calibrate; local r=$?
    systemctl --user start datv-ot-web && ok "the monitor is running again"
    return $r
}

best_gain() {
    echo "Finding the best gain, on the beacon (leave the LNB connected):"
    systemctl --user stop datv-ot-web 2>/dev/null; sleep 3
    python3 "$HOME_DIR/monitor.py" --best-gain; local r=$?
    systemctl --user start datv-ot-web && ok "the monitor is running again"
    return $r
}

case "${1:-}" in
    calibrate) calibrate ;;
    gain) best_gain ;;
    key) show_key ;;
    tunnel) shift; tunnel "$@" ;;
    "") install_all ;;
    check) processor; encoder; radio; echo; [ $FAILED = 0 ] && echo "All good." || echo "Some checks failed (above)."; exit $FAILED ;;
    headless) headless ;;
    desktop) desktop ;;
    *) sed -n '2,12p' "$0"; exit 2 ;;
esac
