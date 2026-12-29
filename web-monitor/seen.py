#!/usr/bin/env python3
"""Who was on the air, and how well they were received: for the page's "recently seen" and signal reports.

One entry for each time a station comes on, its MER and margin every 5 s (kept for a day), and a still
of its picture, small and large. Kept in ~/.config/datv-ot-web/seen for "seen_days" days. GPL v3, M0CKE (DATV-OT).
"""
import os
import re
import sqlite3
import subprocess
import threading
import time

import av1ts

GAP_S = 180                              # back within this, on the same frequency and rate: the same visit
STEP_S = 5
SHORT_S = 10                             # on for less than this is not listed


def slug(call):
    """The callsign as it goes into an address: "G0DQH/P James" is G0DQH-P-JAMES."""
    return re.sub(r"[^A-Z0-9]+", "-", call.upper()).strip("-")[:32]


def make_still(ts, codec, pids, sound, path, large):
    """The last whole picture in a piece of transport stream: 384 wide, and as it is but no wider than 960."""
    fmt = "mpegts"
    if codec == "AV1":
        ts, fmt = av1ts.Av1ToMkv(pids[0], pids[1], sound).feed(ts), "matroska"
    new, big = path + ".new.jpg", large + ".new.jpg"
    jpg = ["-map", "0:v:0", "-an", "-update", "1"]
    for skip in (["-skip_frame", "nokey"], []):            # whole pictures only: quick. Some never send one.
        try:
            subprocess.run(["ffmpeg", "-v", "fatal", "-y", "-threads", "2"] + skip + ["-f", fmt, "-i", "pipe:0"]
                           + jpg + ["-q:v", "4", "-vf", "scale=w='min(960,trunc(iw*sar/2)*2)':h='trunc(ow/dar/2)*2',setsar=1", big]
                           + jpg + ["-q:v", "5", "-vf", "scale=w=384:h='trunc(ow/dar/2)*2',setsar=1", new],
                           input=ts, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=40,
                           preexec_fn=lambda: os.nice(15))
        except (OSError, subprocess.TimeoutExpired):
            pass
        if os.path.exists(new) and os.path.getsize(new) > 500:
            os.replace(new, path)
            if os.path.exists(big):
                os.replace(big, large)
            return True
    return False


class Seen:
    def __init__(self, folder, days, ignore=(), log=print):
        self.folder, self.days, self.log = folder, days, log
        self.ignore = {slug(c) for c in ignore}
        self.lock = threading.Lock()
        self.now = {}                                      # receiver -> the visit it is on
        self.making = threading.Lock()                     # one still at a time
        self.saved = self.cleaned = 0.0
        self.hour, self.secs, self.sum, self.counted = 0, 0.0, 0.0, None
        os.makedirs(folder, exist_ok=True)
        self.db = sqlite3.connect(os.path.join(folder, "seen.db"), check_same_thread=False, timeout=10)
        self.db.row_factory = sqlite3.Row
        self.db.executescript("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS visits(id INTEGER PRIMARY KEY, slug TEXT, call TEXT, start REAL, end REAL, mhz REAL, sr INTEGER,
                modcod TEXT, video TEXT, audio TEXT, best REAL, worst REAL, total REAL, n INTEGER, margin REAL, still REAL);
            CREATE INDEX IF NOT EXISTS by_slug ON visits(slug, end);
            CREATE INDEX IF NOT EXISTS by_end ON visits(end);
            CREATE TABLE IF NOT EXISTS levels(visit INTEGER, at REAL, mer REAL, margin REAL);
            CREATE TABLE IF NOT EXISTS hours(hour INTEGER PRIMARY KEY, secs REAL, stations REAL);
            CREATE INDEX IF NOT EXISTS by_visit ON levels(visit, at);""")
        self.db.commit()

    # -------------------------------------------------- called once a second by the monitor

    def note(self, rx, s, now):
        """s: a station as the page gets it. Returns True when a still of it is wanted."""
        key = slug(s["call"] or "")
        if not key or key in self.ignore or s["fading"] or s["mer"] is None:
            return False
        v = self.now.get(rx)
        with self.lock:
            if v is None or v["slug"] != key or abs(v["mhz"] - s["mhz"]) > 0.05 or v["sr"] != s["sr"] or now - v["end"] > GAP_S:
                self._level(v)
                v = self.now[rx] = self._begin(key, s, now)
            v["end"], v["mhz"] = now, s["mhz"]
            v["sum"].append((s["mer"], s["margin"]))
            v.update(modcod=s["modcod"], video=s["video"], audio=s["audio"])
            if now - v["level_at"] >= STEP_S:
                self._level(v)
            if now - self.saved > 30:
                self._save(now)
            self.db.commit()                               # at once: nothing else could use the file meanwhile
        age = now - v["start"]
        return bool(s["video"]) and age > 15 and now - v["asked"] > (300 if v["still"] else 90)

    def count(self, n, now):
        """How many stations are on, once a second while the receiver works: for the usual activity."""
        was, self.counted = self.counted, now
        with self.lock:
            hour = int(now // 3600)
            if hour != self.hour or self.secs >= 60:
                self._hour()
                self.hour = hour
            if was is not None and 0 < now - was < 5:
                self.secs += now - was
                self.sum += n * (now - was)

    def _hour(self):
        if self.secs:
            self.db.execute("INSERT INTO hours VALUES(?,?,?) ON CONFLICT(hour) DO UPDATE SET secs=secs+excluded.secs, "
                            "stations=stations+excluded.stations", (self.hour, self.secs, self.sum))
            self.db.execute("DELETE FROM hours WHERE hour<?", (self.hour - 24 * 60,))
            self.db.commit()
        self.secs = self.sum = 0.0

    def busy(self):
        """[hour since 1970, seconds watched, stations on average], of the last 60 days."""
        with self.lock:
            rows = self.db.execute("SELECT hour, secs, stations FROM hours WHERE secs>=60 ORDER BY hour").fetchall()
        return {"hours": [[r[0], int(r[1]), round(r[2] / r[1], 2)] for r in rows]}

    def _begin(self, key, s, now):
        r = self.db.execute("SELECT * FROM visits WHERE slug=? AND end>? AND sr=? AND abs(mhz-?)<0.05 ORDER BY end DESC LIMIT 1",
                            (key, now - GAP_S, s["sr"], s["mhz"])).fetchone()
        if r:
            v = dict(r)
        else:
            v = dict(slug=key, call=s["call"][:32], start=now, end=now, mhz=s["mhz"], sr=s["sr"], modcod="", video="", audio="",
                     best=None, worst=None, total=0.0, n=0, margin=None, still=None)
            v["id"] = self.db.execute("INSERT INTO visits(slug,call,start,end,mhz,sr,total,n) VALUES(?,?,?,?,?,?,0,0)",
                                      (key, v["call"], now, now, s["mhz"], s["sr"])).lastrowid
        v.update(sum=[], level_at=now, asked=v["still"] or 0.0)
        return v

    def _level(self, v):
        """The last five seconds become one reading: a single odd second is no best or worst."""
        if not v or not v["sum"]:
            return
        mer = sum(m for m, _ in v["sum"]) / len(v["sum"])
        got = [g for _, g in v["sum"] if g is not None]
        margin = sum(got) / len(got) if got else None
        v["sum"], v["level_at"] = [], v["end"]
        v["best"] = mer if v["best"] is None else max(v["best"], mer)
        v["worst"] = mer if v["worst"] is None else min(v["worst"], mer)
        v["total"], v["n"] = v["total"] + mer, v["n"] + 1
        if margin is not None:
            v["margin"] = margin if v["margin"] is None else max(v["margin"], margin)
        self.db.execute("INSERT INTO levels VALUES(?,?,?,?)", (v["id"], v["end"], round(mer, 2), None if margin is None else round(margin, 2)))
        self._row(v)

    def _row(self, v):
        self.db.execute("UPDATE visits SET end=?,mhz=?,modcod=?,video=?,audio=?,best=?,worst=?,total=?,n=?,margin=?,still=? WHERE id=?",
                        tuple(v[k] for k in ("end", "mhz", "modcod", "video", "audio", "best", "worst", "total", "n", "margin", "still", "id")))

    def _save(self, now):
        self.saved = now
        if now - self.cleaned > 3600:
            self.cleaned = now
            old = [r[0] for r in self.db.execute("SELECT id FROM visits WHERE end<? OR (end-start<? AND end<?)",
                                                 (now - self.days * 86400, SHORT_S, now - 3600))]
            self._drop(old)
            self.db.execute("DELETE FROM levels WHERE at<?", (now - 86400,))
        self.db.commit()

    def _drop(self, ids):
        for i in ids:
            self.db.execute("DELETE FROM visits WHERE id=?", (i,))
            self.db.execute("DELETE FROM levels WHERE visit=?", (i,))
            for large in (False, True):
                try:
                    os.unlink(self.still_path(i, large))
                except OSError:
                    pass

    def close(self):
        with self.lock:
            for v in self.now.values():
                self._level(v)
            self._hour()
            self.db.commit()

    # -------------------------------------------------- stills

    def still_path(self, i, large=False):
        return os.path.join(self.folder, "%d%s.jpg" % (int(i), "-l" if large else ""))

    def asked(self, rx, now):
        v = self.now.get(rx)
        if v:
            v["asked"] = now
        return v

    def still(self, v, ts, codec, pids, sound):
        """In its own thread: the stream it comes from is a few seconds long, the picture small."""
        def work():
            with self.making:
                ok = make_still(ts, codec, pids, sound, self.still_path(v["id"]), self.still_path(v["id"], True))
            if ok:
                with self.lock:
                    v["still"] = time.time()
                    self._row(v)
                    self.db.commit()
        threading.Thread(target=work, daemon=True).start()

    # -------------------------------------------------- for the page

    @staticmethod
    def _out(r, now):
        f = lambda x: None if x is None else round(x, 1)
        return {"id": r["id"], "call": r["call"], "slug": r["slug"], "start": int(r["start"]), "end": int(r["end"]), "mhz": round(r["mhz"], 3),
                "sr": r["sr"], "modcod": r["modcod"] or "", "video": r["video"] or "", "audio": r["audio"] or "", "best": f(r["best"]),
                "worst": f(r["worst"]), "mean": f(r["total"] / r["n"]) if r["n"] else None, "margin": f(r["margin"]),
                "still": int(r["still"] or 0), "on": now - r["end"] < 20}

    def recent(self, most=24):
        """The latest visit of each station, the latest first."""
        now = time.time()
        with self.lock:
            rows = self.db.execute("SELECT * FROM (SELECT *, row_number() OVER (PARTITION BY slug ORDER BY end DESC) AS k FROM visits "
                                   "WHERE end-start>=?) WHERE k=1 ORDER BY end DESC LIMIT ?", (SHORT_S, most)).fetchall()
        return {"now": int(now), "days": self.days, "seen": [self._out(r, now) for r in rows]}

    def activity(self, days=7):
        """The last days: each station with its best, and every time on the air as [station, start, seconds, kS]."""
        now = time.time()
        with self.lock:
            rows = self.db.execute("SELECT slug,call,start,end,sr,best FROM visits WHERE end>? AND end-start>=? ORDER BY end DESC LIMIT 5000",
                                   (now - days * 86400, SHORT_S)).fetchall()
        at, who, times = {}, [], []
        for r in rows:
            if r["slug"] not in at:
                at[r["slug"]] = len(who)
                who.append({"slug": r["slug"], "call": r["call"], "end": int(r["end"]), "best": None})
            w = who[at[r["slug"]]]
            if r["best"] is not None:
                w["best"] = round(r["best"] if w["best"] is None else max(w["best"], r["best"]), 1)
            times.append([at[r["slug"]], int(r["start"]), int(r["end"] - r["start"]), r["sr"]])
        return {"now": int(now), "days": days, "stations": who, "times": times}

    def report(self, key, window=1800):
        now = time.time()
        with self.lock:
            rows = self.db.execute("SELECT * FROM visits WHERE slug=? AND (end-start>=? OR end>?) ORDER BY end DESC LIMIT 20",
                                   (key, SHORT_S, now - 20)).fetchall()
            lev = self.db.execute("SELECT at,mer,margin,visit FROM levels WHERE visit IN (SELECT id FROM visits WHERE slug=? AND end>?) "
                                  "AND at>? ORDER BY at", (key, now - window, now - window)).fetchall()
        return {"now": round(now, 1), "days": self.days, "visits": [self._out(r, now) for r in rows],
                "levels": [[round(r[0] - now, 1), r[1], r[2], r[3]] for r in lev]}


def forget(folder, call):
    """Everything about a station, removed."""
    s = Seen(folder, 30)
    ids = [r[0] for r in s.db.execute("SELECT id FROM visits WHERE slug=?", (slug(call),))]
    s._drop(ids)
    s.db.commit()
    return len(ids)
