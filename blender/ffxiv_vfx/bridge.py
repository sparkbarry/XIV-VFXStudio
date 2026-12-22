"""The link with the standalone editor: each side listens on a free port of this computer only, and leaves its port and a
random password in a small file the other side reads. A web page can't read that file, so it can't call either side.

The editor calls POST /import {"kind", "path", "id", "name"} to have an effect description (.json), an animation or a
skeleton (.glb) brought in; Blender calls the editor's POST /back {"kind", "path", "id"} with what it exported for that id
(kind "new-model": a .glb made from nothing, which has no id).
Both answer GET /status."""

import json
import os
import secrets
import threading
import time
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from queue import Empty, Queue

import bpy

PROTOCOL = 1
TOKEN_HEADER = "X-FFXIV-VFX-Token"
MOST_BODY = 1 << 20
WAIT_SECONDS = 55  # how long a request waits for Blender's main thread

_direct = urllib.request.build_opener(urllib.request.ProxyHandler({}))  # loopback only, never through a proxy
_state = {"server": None, "token": "", "on_import": None, "version": "", "editor": False, "asking": False, "asked": 0.0}
_queue = Queue(maxsize=8)


def folder():
    return os.environ.get("FFXIV_VFX_BRIDGE") or os.path.join(os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "FFXIV-VFX-Studio", "bridge")


def _mine():
    return os.path.join(folder(), "blender.json")


def _theirs():
    return os.path.join(folder(), "editor.json")


class _Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def _reply(self, status, body):
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _allowed(self):
        # A browser always says where the page came from; the editor doesn't.
        if self.headers.get("Origin") is not None or self.headers.get(TOKEN_HEADER) != _state["token"]:
            self._reply(403, {"ok": False, "error": "wrong password"})
            return False
        return True

    def do_GET(self):
        if not self._allowed():
            return
        if self.path == "/status":
            self._reply(200, {"ok": True, "app": "blender", "protocol": PROTOCOL, "version": bpy.app.version_string, "addon": _state["version"]})
        else:
            self._reply(404, {"ok": False, "error": self.path})

    def do_POST(self):
        if not self._allowed():
            return
        if self.path != "/import":
            return self._reply(404, {"ok": False, "error": self.path})
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 <= length <= MOST_BODY:
                raise ValueError("too large")
            request = json.loads(self.rfile.read(length).decode("utf-8"))
            path, kind = request.get("path", ""), request.get("kind", "effect")
        except (ValueError, AttributeError) as error:
            return self._reply(400, {"ok": False, "error": str(error)})
        wanted = ".json" if kind == "effect" else (".glb", ".gltf")
        if kind not in ("effect", "animation", "skeleton", "model") or not (isinstance(path, str) and path.lower().endswith(wanted) and os.path.isfile(path)):
            return self._reply(400, {"ok": False, "error": f"no such file: {path}"})
        job = {"request": request, "done": threading.Event(), "result": None}
        try:
            _queue.put_nowait(job)
        except Exception:
            return self._reply(503, {"ok": False, "error": "busy"})
        if not job["done"].wait(WAIT_SECONDS):
            return self._reply(200, {"ok": True, "message": "Blender 正忙，稍后读入 / queued"})
        ok, message = job["result"]
        self._reply(200, {"ok": True, "message": message} if ok else {"ok": False, "error": message})


def pump():
    """On Blender's main thread: brings in what the editor sent, and checks now and then that the editor is there."""
    while True:
        try:
            job = _queue.get_nowait()
        except Empty:
            break
        try:
            job["result"] = (True, _state["on_import"](job["request"]))
        except Exception as error:  # reported to the editor, which shows it
            job["result"] = (False, str(error))
        job["done"].set()
    if not _state["asking"] and time.monotonic() - _state["asked"] > 2:
        _state["asking"], _state["asked"] = True, time.monotonic()
        threading.Thread(target=_ask, daemon=True).start()
    return 0.25


def _ask():
    try:
        _state["editor"] = (call("GET", "/status", timeout=1) or {}).get("app") == "ffxiv-vfx-studio"
    except Exception:
        _state["editor"] = False
    finally:
        _state["asking"] = False
    for window in getattr(bpy.context.window_manager, "windows", []):  # the panel shows the light
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                area.tag_redraw()


def call(method, path, body=None, timeout=10):
    """Calls the editor; None when it isn't running."""
    try:
        with open(_theirs(), encoding="utf-8") as file:
            peer = json.load(file)
    except (OSError, ValueError):
        return None
    request = urllib.request.Request(f"http://127.0.0.1:{int(peer['port'])}{path}", method=method,
                                     data=None if body is None else json.dumps(body).encode("utf-8"),
                                     headers={TOKEN_HEADER: peer["token"], "Content-Type": "application/json"})
    try:
        with _direct.open(request, timeout=timeout) as response:
            return json.loads(response.read(MOST_BODY).decode("utf-8"))
    except urllib.error.HTTPError as error:
        return json.loads(error.read(MOST_BODY).decode("utf-8") or "{}")
    except (urllib.error.URLError, ConnectionError, TimeoutError):
        return None


def command_line():
    """vfx.exe of the editor that is running, which its file names; empty when there is none."""
    try:
        with open(_theirs(), encoding="utf-8") as file:
            return json.load(file).get("vfx") or ""
    except (OSError, ValueError, AttributeError):
        return ""


def editor_connected():
    return _state["editor"]


def send_to_editor(kind, path, link):
    """Hands the editor what was exported for what it sent as <link>; the message to show."""
    reply = call("POST", "/back", {"kind": kind, "path": os.path.abspath(path), "id": link})
    if reply is None:
        _state["editor"] = False
        return "编辑器没有开 / the editor is not running"
    _state["editor"] = True
    return "已发送到编辑器 / sent to the editor" if reply.get("ok") else f"编辑器: {reply.get('error')}"


def start(on_import, version=""):
    # A Blender without a window (rendering, or installing this add-on) must not take the place of the one in use;
    # tests, which have no window either, choose a folder of their own.
    if _state["server"] or bpy.app.background and not os.environ.get("FFXIV_VFX_BRIDGE"):
        return
    _state["version"] = version
    _state["on_import"], _state["token"] = on_import, secrets.token_hex(24)
    server = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
    server.daemon_threads = True
    _state["server"] = server
    threading.Thread(target=server.serve_forever, daemon=True, name="FFXIV VFX link").start()
    os.makedirs(folder(), exist_ok=True)
    with open(_mine() + ".tmp", "w", encoding="utf-8") as file:
        json.dump({"app": "blender", "protocol": PROTOCOL, "port": server.server_address[1], "token": _state["token"], "pid": os.getpid()}, file)
    os.replace(_mine() + ".tmp", _mine())
    if not bpy.app.timers.is_registered(pump):
        bpy.app.timers.register(pump, first_interval=0.25, persistent=True)


def stop():
    server, _state["server"] = _state["server"], None
    if server:
        server.shutdown()
        server.server_close()
    if bpy.app.timers.is_registered(pump):
        bpy.app.timers.unregister(pump)
    try:  # only our own file: another Blender may have taken over
        with open(_mine(), encoding="utf-8") as file:
            ours = json.load(file).get("pid") == os.getpid()
        if ours:
            os.remove(_mine())
    except (OSError, ValueError):
        pass
