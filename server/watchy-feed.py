#!/usr/bin/env python3
"""watchy-feed.py: a tiny read-only status page for the Valheim servers (the remote widget, "Watchy McRealmface").

One small process, python3 standard library only. It serves two things and nothing else:
  /              the page (watchy.html, beside this file)
  /status.json   what the page shows, worked out only when somebody asks, and kept for CACHE_SEC seconds

It does NOT watch, restart or change anything. With nobody looking it does no work at all.
What it reads, and only reads:
  - the idle-restart watcher itself (WATCHER), loaded as a module, so the server list, the limits and the way uptime and
    memory are measured are the watcher's own and never a second copy;
  - the watcher's last decision per server (its status file);
  - the tail of each server's BepInEx/LogOutput.log, for Wonderland's last who-is-online line.
What it publishes per server: name, systemd state, hours up, GB used, a head count, the watcher's one-line decision.
Never an address, a password, a unit file or a start line. Player names only with --names (see below).

  watchy-feed.py           serve on BIND:PORT (default 127.0.0.1:8793; set BIND to the LAN or WireGuard address to share it)
  watchy-feed.py --demo    made-up data, 127.0.0.1 only, needs no watcher (to look at the page on any machine)
  watchy-feed.py --print   print one status.json and stop
  watchy-feed.py --stream  no web server: print one status line (JSON) every beat to stdout until the reader goes away.
                             This is what the Windows app runs over ssh ("python3 -I -u - --stream --names --beat=15", this
                             file sent on stdin), so nothing is installed here and no port is opened for it.
  --names                    add who is online ("who": name and platform per player). Only with --stream or --print, where
                             only the ssh caller sees it. The web server never serves names: it has no login.
  --beat=N                   seconds between lines in --stream (and how often the page asks), default BEAT_SEC
Settings (environment): PORT, BIND, CACHE_SEC (10), BEAT_SEC (15), WATCHER (path), ALLOW_HOSTS (names the page may be
opened by, comma separated; an IP address or "localhost" always works).

Safety notes (review of 2026-12-07):
  - Player names and log lines are written by whoever joins a server, so they are treated as hostile: only lines that START
    as Wonderland's own lines are read, a line over MAX_LINE bytes is skipped, and names are cut to printable text.
  - The web server has no login, so it gives out no names, answers only GET and HEAD on two fixed paths, refuses a Host
    it does not know (so another website cannot read it through the visitor's browser), and serves at most MAX_CONN
    callers at once.
"""
import importlib.util
import ipaddress
import json
import os
import re
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

sys.dont_write_bytecode = True  # loading the watcher must not leave a __pycache__ beside it

HERE = os.path.dirname(os.path.abspath(globals().get("__file__", "")))  # no __file__ when sent over ssh on stdin
DEMO = "--demo" in sys.argv
STREAM = "--stream" in sys.argv
NAMES = "--names" in sys.argv and (STREAM or "--print" in sys.argv)  # never over the web server
PORT = int(os.environ.get("PORT", 8793))
BIND = os.environ.get("BIND", "127.0.0.1")
ALLOW_HOSTS = {h.strip().lower() for h in os.environ.get("ALLOW_HOSTS", "").split(",") if h.strip()} | {"localhost"}
MAX_CONN = 16              # callers served at once; the rest are turned away
MAX_LINE = 4096            # a log line longer than this is not read (a full hall of 40 is about 1000 bytes)
CACHE_SEC = float(os.environ.get("CACHE_SEC", 10))
BEAT_SEC = int(os.environ.get("BEAT_SEC", 15))
for _a in sys.argv[1:]:
    if _a.startswith("--beat="):
        BEAT_SEC = int(_a[7:])
BEAT_SEC = max(5, min(300, BEAT_SEC))
WATCHER = os.environ.get("WATCHER", os.path.expanduser("~/.local/bin/valheim-idle-restart.py"))
TAIL = 512 * 1024          # how much of the end of a server log is read for the head count
COUNT_OLD_MIN = 35         # a head count that looks older than this is published as unknown. Wonderland writes one every
                           # 15 min, and its "up" clock starts some minutes after the service's (measured 2026-12-07: 2 to
                           # 6 min), so an age of up to about 21 min is normal; 35 means two counts were missed.

# Both patterns are used with .match, so the line must BEGIN as BepInEx writes Wonderland's own lines
# ("[Message:Wonderland] [Wonderland] [Heartbeat] ..."). A player name that merely contains such text, logged in the
# middle of some other line, does not count.
OWN = rb"\[[A-Za-z ]+: *Wonderland\] \[Wonderland\] "
HB = re.compile(OWN + rb"\[Heartbeat\] '.*' up (?:(\d+)h)?(\d+)m \| (\d+) player\(s\) online(?:: (.*?))?(?: \| |$)")
CON = re.compile(OWN + rb"\[DiscordNotify\] '(.*)' \(([^()]*)\) (connected|disconnected)\.\s*$")
WHO = re.compile(r"^(.*) \(([^()]*)\)$")
_logs = {}                 # path -> (size, count, minutes up at the who-is-online line, who): a log is read again only when it grew


def load_watcher():
    spec = importlib.util.spec_from_file_location("valheim_idle_restart", WATCHER)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)  # safe: the watcher only runs under its own __main__ guard
    return mod


def clean(raw, limit):
    """A name as plain printable text, cut to limit (no control or direction-switching characters reach a screen)."""
    text = raw.decode("utf-8", "replace") if isinstance(raw, bytes) else raw
    return "".join(ch for ch in text if ch.isprintable() and ch not in "\u202a\u202b\u202c\u202d\u202e\u2066\u2067\u2068\u2069")[:limit]


def read_log(path):
    """(count, minutes up at the last who-is-online line, who) from the end of a server log, or None."""
    with open(path, "rb") as f:
        f.seek(0, 2)
        size = f.tell()
        seen = _logs.get(path)
        if seen and seen[0] == size:
            return seen[1:]
        f.seek(max(0, size - TAIL))
        data = f.read()
    count = hb_up_min = None
    who = []
    for line in data.splitlines():
        if len(line) > MAX_LINE:
            continue
        m = HB.match(line)
        if m:
            count, hb_up_min = int(m.group(3)), int(m.group(1) or 0) * 60 + int(m.group(2))
            who = []
            for part in (m.group(4) or b"").decode("utf-8", "replace").split(", "):
                w = WHO.match(part.strip())
                if w:  # "none" and anything unexpected simply do not match
                    who.append({"name": clean(w.group(1), 40), "platform": clean(w.group(2), 12)})
            del who[100:]
        elif count is not None:
            c = CON.match(line)
            if c:  # the connect and disconnect lines after the count move it
                name = clean(c.group(1), 40)
                who = [p for p in who if p["name"] != name]
                if c.group(3) == b"connected":
                    if len(who) < 100:
                        who.append({"name": name, "platform": clean(c.group(2), 12)})
                    count += 1
                else:
                    count = max(0, count - 1)
    _logs[path] = (size, count, hb_up_min, who)
    return count, hb_up_min, who


def head_count(path, up_h):
    """Players from the last who-is-online line, moved by the connect and disconnect lines after it. {} when unknown."""
    try:
        count, hb_up_min, who = read_log(path)
    except OSError:
        return {}
    if count is None:
        return {}
    # the log lines carry no clock time: the line's own "up 2h59m" against the service's uptime gives its age, roughly
    age = max(0, round(up_h * 60 - hb_up_min))
    if age > COUNT_OLD_MIN:
        return {}
    out = {"players": count, "countAgeMin": age}
    if NAMES:
        out["who"] = who
    return out


def machine():
    """The machine itself, live: total and available memory (/proc/meminfo) and cores. {} if unreadable."""
    try:
        kb = {}
        with open("/proc/meminfo") as f:
            for line in f:
                k, _, v = line.partition(":")
                if k in ("MemTotal", "MemAvailable"):
                    kb[k] = int(v.split()[0])
        return {"memTotalGB": round(kb["MemTotal"] / 2**20, 2), "memAvailGB": round(kb["MemAvailable"] / 2**20, 2), "cpus": os.cpu_count() or 0}
    except (OSError, KeyError, ValueError):
        return {}


def peak_gb(unit):
    """The most memory this run of the service has held (its cgroup's memory.peak), or None."""
    try:
        out = subprocess.run(["systemctl", "--user", "show", unit, "-p", "ControlGroup", "--value"], capture_output=True, text=True, timeout=10).stdout.strip()
        if not out:
            return None
        with open("/sys/fs/cgroup" + out + "/memory.peak") as f:
            return round(int(f.read()) / 2**30, 2)
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def now_iso():
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def snapshot(w):
    try:
        with open(w.STATUS, encoding="utf-8") as f:
            last = json.load(f)
    except (OSError, ValueError):
        last = {}
    try:
        watcher_age = int(time.time() - time.mktime(time.strptime(last["at"], "%Y-%m-%d %H:%M:%S")))
    except (KeyError, ValueError, TypeError):
        watcher_age = None
    verdicts = last.get("servers") or {}
    servers = []
    for unit, folder, name in w.SERVERS:
        s = {"name": name, "state": "unknown", "verdict": str(verdicts.get(name, ""))[:300]}
        info = w.unit_info(unit)
        if info is not None:
            s["state"] = info[0]
            if info[0] == "active":
                s["upH"], s["memGB"] = round(info[1], 2), round(info[2], 2)
                pk = peak_gb(unit)
                if pk is not None:
                    s["memPeakGB"] = pk
                s.update(head_count(os.path.join(w.SHARE, folder, "BepInEx", "LogOutput.log"), info[1]))
        servers.append(s)
    return {"at": now_iso(), "beatSec": BEAT_SEC, "watcherAgeSec": watcher_age, "host": machine(),
            "limits": {"upH": w.MIN_UP_H, "memGB": w.MEM_GB, "idleMin": w.IDLE_MIN}, "servers": servers}


def demo_snapshot():
    t = time.time()
    up = 7.2 + (t % 600) / 600
    quiet = int(t / 20) % 30
    return {"at": now_iso(), "beatSec": BEAT_SEC, "watcherAgeSec": int(t % 60), "limits": {"upH": 12, "memGB": 12, "idleMin": 30},
            "host": {"memTotalGB": 30.0, "memAvailGB": 9.4, "cpus": 12},
            "servers": [
                {"name": "New Dawn", "state": "active", "verdict": f"not due: up {up:.1f} h of 12 h, using 6.4 GB of 12 GB",
                 "upH": round(up, 2), "memGB": 6.4, "memPeakGB": 7.1, "players": 2, "countAgeMin": 4,
                 **({"who": [{"name": "Thorium", "platform": "PC"}, {"name": "Ragnhild", "platform": "Xbox"}]} if NAMES else {})},
                {"name": "Scoop of Vanilla", "state": "active", "verdict": f"due (up 12.6 h), empty for {quiet} of 30 min",
                 "upH": 12.6, "memGB": 1.4, "players": 0, "countAgeMin": 9, **({"who": []} if NAMES else {})},
                {"name": "Blood Fury", "state": "inactive", "verdict": "not running (inactive): left alone"},
            ]}


_lock = threading.Lock()
_cache = [0.0, b""]
_page = [0.0, b""]
SNAP = demo_snapshot


def feed():
    with _lock:  # one reader works it out, the rest get the same answer
        now = time.monotonic()
        if not _cache[1] or now - _cache[0] >= CACHE_SEC:
            try:
                snap = SNAP()
            except Exception as e:  # the page says "no word" in plain sight; nothing here may take the server down
                snap = {"at": now_iso(), "beatSec": BEAT_SEC, "error": type(e).__name__, "servers": []}
            _cache[:] = [now, json.dumps(snap, separators=(",", ":")).encode()]
        return _cache[1]


def page():
    path = os.path.join(HERE, "watchy.html")
    mtime = os.path.getmtime(path)
    if mtime != _page[0]:
        with open(path, "rb") as f:
            _page[:] = [mtime, f.read()]
    return _page[1]


class Handler(BaseHTTPRequestHandler):
    timeout = 10               # a caller that goes quiet is dropped
    server_version = "watchy-feed"
    sys_version = ""

    def log_message(self, *args):  # no line per request: the page asks every few seconds
        pass

    def do_GET(self):
        self.answer(True)

    def do_HEAD(self):
        self.answer(False)

    def host_ok(self):
        """An IP address, localhost or a name in ALLOW_HOSTS. Stops another website reading this through a visitor's
        browser by pointing its own name at this address (DNS rebinding): that name would arrive here as the Host."""
        host = (self.headers.get("Host") or "").strip().lower()
        if host.startswith("["):
            host = host[1:].split("]", 1)[0]
        elif host.count(":") == 1:
            host = host.split(":", 1)[0]
        if host in ALLOW_HOSTS:
            return True
        try:
            ipaddress.ip_address(host)
            return True
        except ValueError:
            return False

    def answer(self, with_body):
        if not self.host_ok():
            self.send_error(421)
            return
        path = self.path.split("?", 1)[0]
        try:
            if path in ("/", "/index.html"):
                data, ctype = page(), "text/html; charset=utf-8"
            elif path == "/status.json":
                data, ctype = feed(), "application/json"
            else:
                self.send_error(404)
                return
        except OSError:
            self.send_error(500)
            return
        self.send_response(200)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Content-Security-Policy", "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; "
                         "img-src data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'")
        self.end_headers()
        if with_body:
            self.wfile.write(data)


class Server(ThreadingHTTPServer):
    """At most MAX_CONN callers at once, so a crowd of slow callers cannot pile up threads."""
    daemon_threads = True
    _slots = threading.BoundedSemaphore(MAX_CONN)

    def process_request(self, request, client_address):
        if not self._slots.acquire(blocking=False):
            self.shutdown_request(request)
            return
        try:
            super().process_request(request, client_address)
        except Exception:
            self._slots.release()
            raise

    def process_request_thread(self, request, client_address):
        try:
            super().process_request_thread(request, client_address)
        finally:
            self._slots.release()


if __name__ == "__main__":
    if not DEMO:
        watcher = load_watcher()
        SNAP = lambda: snapshot(watcher)
    if "--print" in sys.argv:
        print(json.dumps(SNAP(), indent=1))
        sys.exit(0)
    if STREAM:
        # one line per beat; the print fails when the reader is gone (the app closed, the link dropped) and that ends this
        try:
            while True:
                try:
                    snap = SNAP()
                except Exception as e:
                    snap = {"at": now_iso(), "beatSec": BEAT_SEC, "error": type(e).__name__, "servers": []}
                print(json.dumps(snap, separators=(",", ":")), flush=True)
                time.sleep(BEAT_SEC)
        except (BrokenPipeError, KeyboardInterrupt):
            pass
        try:
            sys.stdout.close()
        except OSError:
            pass
        sys.exit(0)
    httpd = Server((BIND, PORT), Handler)
    print(f"watchy-feed: serving on {BIND}:{PORT}{' (DEMO, made-up data)' if DEMO else ''}", flush=True)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
