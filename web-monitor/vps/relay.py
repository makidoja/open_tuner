#!/usr/bin/env python3
"""DATV-OT web monitor relay: runs on the public server (VPS) and shares one copy of the monitor at
home with everyone watching. The spectrum and each piece of video cross the home connection once,
however many people watch; with nobody watching, nothing does.

  monitor.py (home) <- SSH tunnel made by the home PC -> relay.py -> web server with HTTPS -> visitors

It listens on this machine only: the web server in front gives it HTTPS and the visitor's address.
Settings: relay.json beside this program (written with the defaults on the first run).
GPL v3, M0CKE (DATV-OT).
"""
import collections
import http.client
import json
import os
import re
import sys
import threading
import time
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlsplit

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULTS = {
    "title": "QO-100 Wideband Monitor",
    "station": "M0CKE",
    "listen": 18090,
    "source": "127.0.0.1:18080",         # the home end of the tunnel
    "max_viewers": 40,
    "max_per_address": 10,               # pages open at once from one address
    "eco_above_viewers": 10,             # more viewers than this: everyone gets the ECO picture
    "idle_minutes": 15,
    "cache_mb": 128,
    "notify_url": "",                    # a message is sent here when the receiver fails, and when it is back:
                                         # https://ntfy.sh/ and a name nobody guesses. "" = none
}
PAGES = {"/": ("index.html", "text/html; charset=utf-8"), "/hls.js": ("hls.light.min.js", "text/javascript"),
         "/icon.svg": ("icon.svg", "image/svg+xml"), "/sw.js": ("sw.js", "text/javascript")}
MEDIA = re.compile(r"^/live/\d+/(master\.m3u8|(?:hd|eco)\.m3u8|(?:hd|eco)_\d+\.ts)$")
SEEN = re.compile(r"^/(?:fall|busy|activity)\.json$|^/seen(?:\.json|/[A-Z0-9-]{1,32}\.json|/\d{1,9}(?:-l)?\.jpg)$")
CLIP = re.compile(r"^/clip/\d{1,20}\.mp4$")                 # the last half minute of a station
OFFLINE = {"stations": [], "waiting": [], "problem": "No connection to the receiver"}


def log(msg):
    print(time.strftime("%H:%M:%S ") + msg, flush=True)


class Media:
    """Video files from home, each fetched once: others asking meanwhile wait for the same copy."""
    def __init__(self, source, limit):
        self.source, self.limit = source, limit
        self.lock = threading.Lock()
        self.items = collections.OrderedDict()      # path -> (body or None, good until)
        self.size = 0
        self.busy = {}                               # path -> Event
        self.fetched = 0

    def get(self, path):
        lists = path.endswith(".m3u8")
        for _ in range(3):
            with self.lock:
                hit = self.items.get(path)
                if hit and time.monotonic() < hit[1]:
                    self.items.move_to_end(path)
                    return hit[0]
                ev = self.busy.get(path)
                mine = ev is None
                if mine:
                    ev = self.busy[path] = threading.Event()
            if not mine:
                ev.wait(12)
                continue
            body = None
            try:
                body = self._fetch(path)
            finally:
                with self.lock:
                    if path in self.items:
                        self.size -= len(self.items.pop(path)[0] or b"")
                    # A missing file is remembered briefly too: a crowd asking for it asks home once.
                    keep = 1.0 if body is None else 0.7 if lists else 4.0 if path.endswith((".json", ".mp4")) else 60.0
                    self.items[path] = (body, time.monotonic() + keep)
                    self.size += len(body or b"")
                    while self.size > self.limit or len(self.items) > 4000:
                        self.size -= len(self.items.popitem(last=False)[1][0] or b"")
                    del self.busy[path]
                ev.set()
            return body
        return None

    def _fetch(self, path):
        c = http.client.HTTPConnection(self.source, timeout=20 if path.endswith(".mp4") else 10)
        try:
            c.request("GET", path)
            r = c.getresponse()
            body = r.read(16 << 20)
            if r.status != 200:
                return None
            self.fetched += len(body)
            return body
        except (OSError, http.client.HTTPException):
            return None
        finally:
            c.close()


class Feed:
    """The one live connection home, held only while somebody watches (home then rests its encoder)."""
    def __init__(self, conf):
        self.conf = conf
        self.cond = threading.Condition()
        self.viewers = self.listeners = 0            # those who only wait for alerts get no picture
        self.per_ip = collections.Counter()
        self.last_viewer = 0.0
        self.state, self.state_no = dict(OFFLINE, problem=""), 0
        self.spec, self.spec_no = "", 0
        threading.Thread(target=self._run, daemon=True).start()

    def enter(self, ip, listen):
        with self.cond:
            if (self.listeners if listen else self.viewers) >= self.conf["max_viewers"]:
                return "viewers"
            if self.per_ip.get(ip, 0) >= self.conf["max_per_address"]:
                return "address"
            if listen:
                self.listeners += 1
            else:
                self.viewers += 1
                self.last_viewer = time.monotonic()
            self.per_ip[ip] += 1
            self.state_no += 1
            self.cond.notify_all()
            return ""

    def leave(self, ip, listen):
        with self.cond:
            if listen:
                self.listeners -= 1
            else:
                self.viewers -= 1
                self.last_viewer = time.monotonic()
            self.per_ip[ip] -= 1
            if self.per_ip[ip] <= 0:
                del self.per_ip[ip]
            self.state_no += 1

    def message(self):
        """The state as visitors see it: the numbers are this server's, not the home one's."""
        s = dict(self.state)
        s["viewers"] = self.viewers
        s["eco"] = self.viewers > self.conf["eco_above_viewers"]
        return json.dumps(s)

    def watched(self):
        return self.viewers > 0 or time.monotonic() - self.last_viewer < 30

    def _set_state(self, s):
        with self.cond:
            self.state = s
            self.state_no += 1
            self.cond.notify_all()

    def _run(self):
        fails = 0
        while True:
            with self.cond:
                self.cond.wait_for(lambda: self.viewers + self.listeners > 0)
            t0 = time.monotonic()
            try:
                self._follow()
                fails = 0
            except (OSError, http.client.HTTPException, ValueError) as e:
                if time.monotonic() - t0 > 20:
                    fails = 0
                if fails == 0:
                    log("The receiver at home does not answer: %s" % (e or type(e).__name__))
                fails += 1
                self.spec = ""
                self._set_state(dict(OFFLINE))
                time.sleep(min(10, 2 * fails))

    def _follow(self):
        c = http.client.HTTPConnection(self.conf["source"], timeout=15)
        try:
            watched = self.watched()
            c.request("GET", "/events" if watched else "/events?listen=1")
            r = c.getresponse()
            if r.status != 200:
                raise OSError("status %d" % r.status)
            log("Connected to the receiver at home")
            kind = ""
            while self.viewers + self.listeners > 0 or self.watched():
                if self.watched() != watched:              # home makes pictures only while somebody watches
                    return
                line = r.readline(1 << 20)
                if not line:
                    raise OSError("the connection closed")
                line = line.decode("utf-8", "replace").rstrip("\n")
                if line.startswith("event: "):
                    kind = line[7:]
                elif line.startswith("data: "):
                    if kind == "state":
                        s = json.loads(line[6:])
                        if s != self.state:
                            self._set_state(s)
                    elif kind == "spec":
                        with self.cond:
                            self.spec = line[6:]
                            self.spec_no += 1
                            self.cond.notify_all()
                    elif kind == "full":
                        raise OSError("the monitor at home has too many viewers of its own")
            log("Nobody watching: resting")
        finally:
            c.close()


class Watch:
    """Asks home once a minute how it is, and sends a message when it stays broken, and when it is back."""
    EVERY_S, FAILS = 60, 3

    def __init__(self, conf):
        self.conf, self.bad, self.good, self.since, self.told = conf, 0, 0, 0.0, False
        if conf["notify_url"]:
            threading.Thread(target=self._run, daemon=True).start()

    def _run(self):
        while True:
            time.sleep(self.EVERY_S)
            self.look(self.ask(), time.time())

    def ask(self):
        c = http.client.HTTPConnection(self.conf["source"], timeout=10)
        try:
            c.request("GET", "/health")
            r = c.getresponse()
            body = r.read(10000)
            return str(json.loads(body).get("problem", "")) if r.status == 200 else ""
        except (OSError, http.client.HTTPException, ValueError):
            return "No connection to the receiver at home: its PC, the internet there, or the tunnel"
        finally:
            c.close()

    def look(self, problem, now):
        if problem:
            self.good = 0
            self.bad += 1
            self.since = self.since or now
            if self.bad >= self.FAILS and not self.told:
                self.told = self.send("QO-100 monitor is down", problem, "4")
        else:
            self.bad = 0
            self.good += 1
            if self.told and self.good >= 2:
                self.told = not self.send("QO-100 monitor is back", "It was away for %d minutes." % max(1, round((now - self.since) / 60)), "3")
            if not self.told:
                self.since = 0.0

    def send(self, title, text, priority):
        log("%s: %s" % (title, text))
        try:
            q = urllib.request.Request(self.conf["notify_url"], data=text.encode(), headers={"Title": title, "Priority": priority, "Tags": "satellite"})
            with urllib.request.urlopen(q, timeout=15) as r:
                return r.status < 300
        except (OSError, ValueError) as e:
            log("The message could not be sent: %s" % e)
            return False


CONF = FEED = FILES = None


class Web(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "DATV-OT-relay"
    sys_version = ""
    timeout = 30

    def log_message(self, *a):
        pass

    def _send(self, body, kind, cache):
        self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", cache)
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        try:
            self._get()
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            self.close_connection = True

    def _get(self):
        path = urlsplit(self.path).path
        if path in PAGES:
            name, kind = PAGES[path]
            with open(os.path.join(HERE, "web", name), "rb") as f:
                return self._send(f.read(), kind, "no-cache" if path == "/" else "max-age=3600")
        if path == "/about":
            return self._send(json.dumps({"title": CONF["title"], "station": CONF["station"],
                                          "idle": CONF["idle_minutes"]}).encode(), "application/json", "no-cache")
        if path == "/events":
            return self._events()
        if MEDIA.match(path):
            body = FILES.get(path) if FEED.viewers else None
            if body is None:
                return self.send_error(404)
            lists = path.endswith(".m3u8")
            return self._send(body, "application/vnd.apple.mpegurl" if lists else "video/mp2t",
                              "no-cache" if lists else "public, max-age=60")
        if CLIP.match(path):
            body = FILES.get(path) if FEED.viewers else None
            return self._send(body, "video/mp4", "no-store") if body else self.send_error(404)
        if SEEN.match(path):                               # who was on, their readings and stills
            body = FILES.get(path) if FEED.viewers + FEED.listeners else None
            if body is None:
                return self.send_error(404)
            still = path.endswith(".jpg")
            return self._send(body, "image/jpeg" if still else "application/json", "public, max-age=300" if still else "no-cache")
        self.send_error(404)

    def _events(self):
        # Only the web server on this machine can connect, so its header can be believed.
        ip = self.headers.get("X-Real-IP") or self.client_address[0]
        listen = urlsplit(self.path).query == "listen=1"
        refused = FEED.enter(ip, listen)
        self.close_connection = True
        try:
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Accel-Buffering", "no")
            self.end_headers()
            if refused:
                self.wfile.write(b'event: full\ndata: {"why": "%s"}\n\n' % refused.encode())
                return
            state_no, spec_no, sent = -1, 0, 0.0
            while True:
                with FEED.cond:
                    FEED.cond.wait_for(lambda: FEED.spec_no != spec_no or FEED.state_no != state_no, 5.0)
                    new_spec, spec_no, spec = FEED.spec_no != spec_no, FEED.spec_no, FEED.spec
                    new_state, state_no = FEED.state_no != state_no, FEED.state_no
                    msg = FEED.message()
                out = ""
                if new_state or time.monotonic() - sent > 5:
                    sent = time.monotonic()
                    out += "event: state\ndata: %s\n\n" % msg
                if new_spec and spec:
                    out += "event: spec\ndata: %s\n\n" % spec
                if out:
                    self.wfile.write(out.encode())
                    self.wfile.flush()
        finally:
            if not refused:
                FEED.leave(ip, listen)


class Server(ThreadingHTTPServer):
    daemon_threads = True
    request_queue_size = 128


def main():
    global CONF, FEED, FILES
    path = os.environ.get("RELAY_CONF", os.path.join(HERE, "relay.json"))
    CONF = dict(DEFAULTS)
    try:
        with open(path) as f:
            CONF.update(json.load(f))
    except FileNotFoundError:
        try:
            with open(path, "w") as f:
                json.dump(CONF, f, indent=2)
        except OSError:
            pass                                     # read-only place: the defaults will do
    except ValueError as e:
        sys.exit("%s cannot be read (%s): correct it, or delete it to start again" % (path, e))
    if "--test-message" in sys.argv:
        if not CONF["notify_url"]:
            sys.exit("notify_url is not set in " + path)
        w = Watch(CONF)
        sys.exit(0 if w.send("QO-100 monitor", "This is a test: messages arrive.", "3") else 1)
    FEED = Feed(CONF)
    Watch(CONF)
    FILES = Media(CONF["source"], int(CONF["cache_mb"]) << 20)
    try:
        server = Server(("127.0.0.1", CONF["listen"]), Web)
    except OSError as e:
        sys.exit("Port %d cannot be used (%s)" % (CONF["listen"], e.strerror))
    log("Relay on 127.0.0.1:%d, receiver at %s" % (CONF["listen"], CONF["source"]))
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
