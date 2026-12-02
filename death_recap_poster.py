#!/usr/bin/env python3
"""Death Recap Poster for Path of Exile 2.

Posts your deaths to a Discord channel through a webhook:

  * Text, always: as soon as the game log (Client.txt) says "<your character> has been
    slain.", a message with the area, area level and death count is posted.
  * Screenshot, when you open the recap: after a death, if you click the in-game
    "Death Recap" button, ONE screenshot of the recap panel is taken a moment later and
    attached to that death's message.

Why it works this way: GGG's third-party policy lets tools read the game log at any time,
but the screen may only be read once per manual input. So this tool:
  * never sends input to the game and never touches game memory or game files (it only
    reads the log);
  * only watches the mouse while you are on the death screen, and only reacts to a real
    (not software-generated) left click inside the calibrated Death Recap button;
  * takes exactly one capture per such click, and at most `max_screenshots_per_death`.

This product isn't affiliated with or endorsed by Grinding Gear Games in any way.

Standard library only. Windows only.
"""

from __future__ import annotations

import argparse
import ctypes
import ctypes.wintypes as wt
import datetime as dt
import json
import os
import queue
import re
import struct
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zlib
from dataclasses import dataclass

if sys.platform != "win32":
    sys.exit("Death Recap Poster only runs on Windows.")

import winsound  # noqa: E402  (Windows-only stdlib module)

APP_NAME = "Death Recap Poster"
VERSION = "0.1.0"
HERE = os.path.dirname(os.path.abspath(__file__))
CONFIG_PATH = os.path.join(HERE, "config.json")
IMAGE_NAME = "death-recap.png"
NOT_AFFILIATED = "This product isn't affiliated with or endorsed by Grinding Gear Games in any way."

DEFAULTS = {
    "webhook_url": "",
    "characters": [],
    "log_path": "",
    "username": "",
    "post_text_on_death": True,
    "capture_on_recap_click": True,
    "button_rect": None,
    "capture_rect": None,
    "capture_delay_ms": 600,
    "max_screenshots_per_death": 1,
    "arm_timeout_s": 600,
    "max_image_width": 1920,
    "save_dir": "",
    "window_class": "POEWindowClass",
    "window_title": "",
    "poll_interval_ms": 250,
}


def log(msg: str) -> None:
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


# --------------------------------------------------------------------------------------
# Win32 bindings
# --------------------------------------------------------------------------------------

user32 = ctypes.WinDLL("user32", use_last_error=True)
gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

LRESULT = ctypes.c_ssize_t
HOOKPROC = ctypes.WINFUNCTYPE(LRESULT, ctypes.c_int, wt.WPARAM, wt.LPARAM)
INT = ctypes.c_int


def _sig(fn, restype, *argtypes):
    fn.restype = restype
    fn.argtypes = argtypes


_sig(user32.FindWindowW, wt.HWND, wt.LPCWSTR, wt.LPCWSTR)
_sig(user32.GetForegroundWindow, wt.HWND)
_sig(user32.GetClientRect, wt.BOOL, wt.HWND, ctypes.POINTER(wt.RECT))
_sig(user32.ClientToScreen, wt.BOOL, wt.HWND, ctypes.POINTER(wt.POINT))
_sig(user32.GetCursorPos, wt.BOOL, ctypes.POINTER(wt.POINT))
_sig(user32.GetWindowThreadProcessId, wt.DWORD, wt.HWND, ctypes.POINTER(wt.DWORD))
_sig(user32.GetDC, wt.HDC, wt.HWND)
_sig(user32.ReleaseDC, INT, wt.HWND, wt.HDC)
_sig(user32.SetWindowsHookExW, wt.HHOOK, INT, HOOKPROC, wt.HINSTANCE, wt.DWORD)
_sig(user32.CallNextHookEx, LRESULT, wt.HHOOK, INT, wt.WPARAM, wt.LPARAM)
_sig(user32.UnhookWindowsHookEx, wt.BOOL, wt.HHOOK)
_sig(user32.PeekMessageW, wt.BOOL, ctypes.POINTER(wt.MSG), wt.HWND, wt.UINT, wt.UINT, wt.UINT)
_sig(user32.GetMessageW, wt.BOOL, ctypes.POINTER(wt.MSG), wt.HWND, wt.UINT, wt.UINT)
_sig(user32.PostThreadMessageW, wt.BOOL, wt.DWORD, wt.UINT, wt.WPARAM, wt.LPARAM)
_sig(user32.RegisterHotKey, wt.BOOL, wt.HWND, INT, wt.UINT, wt.UINT)
_sig(user32.UnregisterHotKey, wt.BOOL, wt.HWND, INT)
_sig(gdi32.CreateCompatibleDC, wt.HDC, wt.HDC)
_sig(gdi32.CreateCompatibleBitmap, wt.HBITMAP, wt.HDC, INT, INT)
_sig(gdi32.SelectObject, wt.HGDIOBJ, wt.HDC, wt.HGDIOBJ)
_sig(gdi32.BitBlt, wt.BOOL, wt.HDC, INT, INT, INT, INT, wt.HDC, INT, INT, wt.DWORD)
_sig(gdi32.StretchBlt, wt.BOOL, wt.HDC, INT, INT, INT, INT, wt.HDC, INT, INT, INT, INT, wt.DWORD)
_sig(gdi32.SetStretchBltMode, INT, wt.HDC, INT)
_sig(gdi32.SetBrushOrgEx, wt.BOOL, wt.HDC, INT, INT, ctypes.POINTER(wt.POINT))
_sig(gdi32.GetDIBits, INT, wt.HDC, wt.HBITMAP, wt.UINT, wt.UINT, ctypes.c_void_p, ctypes.c_void_p, wt.UINT)
_sig(gdi32.DeleteObject, wt.BOOL, wt.HGDIOBJ)
_sig(gdi32.DeleteDC, wt.BOOL, wt.HDC)
_sig(kernel32.GetModuleHandleW, wt.HMODULE, wt.LPCWSTR)
_sig(kernel32.GetCurrentThreadId, wt.DWORD)
_sig(kernel32.OpenProcess, wt.HANDLE, wt.DWORD, wt.BOOL, wt.DWORD)
_sig(kernel32.QueryFullProcessImageNameW, wt.BOOL, wt.HANDLE, wt.DWORD, wt.LPWSTR, ctypes.POINTER(wt.DWORD))
_sig(kernel32.CloseHandle, wt.BOOL, wt.HANDLE)

WH_MOUSE_LL = 14
WM_LBUTTONUP = 0x0202
WM_HOTKEY = 0x0312
WM_QUIT = 0x0012
WM_APP_HOOK_ON = 0x8001
WM_APP_HOOK_OFF = 0x8002
PM_NOREMOVE, PM_REMOVE = 0, 1
LLMHF_INJECTED, LLMHF_LOWER_IL_INJECTED = 0x1, 0x2
MOD_ALT, MOD_CONTROL, MOD_NOREPEAT = 0x1, 0x2, 0x4000
SRCCOPY = 0x00CC0020
HALFTONE = 4
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000


class MSLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [("pt", wt.POINT), ("mouseData", wt.DWORD), ("flags", wt.DWORD),
                ("time", wt.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
                ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
                ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
                ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD)]


class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("bmiColors", wt.DWORD * 3)]


def set_dpi_aware() -> None:
    """Use physical pixels everywhere, so mouse, window and capture coordinates agree."""
    try:
        fn = user32.SetProcessDpiAwarenessContext
        fn.restype, fn.argtypes = wt.BOOL, [wt.HANDLE]
        if fn(wt.HANDLE(-4)):  # DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
            return
    except AttributeError:
        pass
    try:
        ctypes.WinDLL("shcore").SetProcessDpiAwareness(2)
    except (AttributeError, OSError):
        user32.SetProcessDPIAware()


def find_game_window(cfg: dict) -> int | None:
    cls = cfg.get("window_class") or None
    title = cfg.get("window_title") or None
    if not cls and not title:
        return None
    return user32.FindWindowW(cls, title) or None


def is_foreground(hwnd: int) -> bool:
    return bool(hwnd) and user32.GetForegroundWindow() == hwnd


def client_rect_on_screen(hwnd: int) -> tuple[int, int, int, int]:
    """(left, top, width, height) of the window's client area in screen pixels."""
    r = wt.RECT()
    user32.GetClientRect(hwnd, ctypes.byref(r))
    p = wt.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(p))
    return p.x, p.y, r.right - r.left, r.bottom - r.top


def cursor_pos() -> tuple[int, int]:
    p = wt.POINT()
    user32.GetCursorPos(ctypes.byref(p))
    return p.x, p.y


def process_exe_of_window(hwnd: int) -> str | None:
    pid = wt.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    h = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid.value)
    if not h:
        return None
    try:
        buf = ctypes.create_unicode_buffer(1024)
        size = wt.DWORD(len(buf))
        if kernel32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
            return buf.value
        return None
    finally:
        kernel32.CloseHandle(h)


# --------------------------------------------------------------------------------------
# Geometry helpers (rects are stored as fractions of the game window's client area)
# --------------------------------------------------------------------------------------

def valid_frac_rect(r) -> bool:
    if not (isinstance(r, (list, tuple)) and len(r) == 4):
        return False
    try:
        x1, y1, x2, y2 = (float(v) for v in r)
    except (TypeError, ValueError):
        return False
    return all(0.0 <= v <= 1.0 for v in (x1, y1, x2, y2)) and abs(x2 - x1) > 0.002 and abs(y2 - y1) > 0.002


def in_frac_rect(frac, client, x: int, y: int) -> bool:
    left, top, w, h = client
    if w <= 0 or h <= 0:
        return False
    fx, fy = (x - left) / w, (y - top) / h
    x1, y1, x2, y2 = frac
    return min(x1, x2) <= fx <= max(x1, x2) and min(y1, y2) <= fy <= max(y1, y2)


def frac_to_screen(frac, client) -> tuple[int, int, int, int]:
    left, top, w, h = client
    x1, y1, x2, y2 = frac
    xa, xb = sorted((x1, x2))
    ya, yb = sorted((y1, y2))
    l, t = left + round(xa * w), top + round(ya * h)
    r, b = left + round(xb * w), top + round(yb * h)
    return l, t, max(1, r - l), max(1, b - t)


# --------------------------------------------------------------------------------------
# Screen capture + PNG encoding
# --------------------------------------------------------------------------------------

def capture_screen_rect(left: int, top: int, width: int, height: int,
                        max_width: int | None = None) -> tuple[int, int, bytes]:
    """Copy one rectangle of the screen. Returns (width, height, RGB bytes, top-down)."""
    out_w, out_h = width, height
    if max_width and width > max_width:
        out_w, out_h = max_width, max(1, round(height * max_width / width))
    hdc_screen = user32.GetDC(None)
    if not hdc_screen:
        raise OSError("GetDC failed")
    hdc_mem = gdi32.CreateCompatibleDC(hdc_screen)
    hbmp = gdi32.CreateCompatibleBitmap(hdc_screen, out_w, out_h)
    old = gdi32.SelectObject(hdc_mem, hbmp)
    selected = True
    try:
        if (out_w, out_h) == (width, height):
            ok = gdi32.BitBlt(hdc_mem, 0, 0, out_w, out_h, hdc_screen, left, top, SRCCOPY)
        else:
            gdi32.SetStretchBltMode(hdc_mem, HALFTONE)
            gdi32.SetBrushOrgEx(hdc_mem, 0, 0, None)
            ok = gdi32.StretchBlt(hdc_mem, 0, 0, out_w, out_h, hdc_screen, left, top, width, height, SRCCOPY)
        if not ok:
            raise OSError(f"BitBlt failed (error {ctypes.get_last_error()})")
        gdi32.SelectObject(hdc_mem, old)  # GetDIBits needs the bitmap deselected
        selected = False
        bmi = BITMAPINFO()
        bmi.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
        bmi.bmiHeader.biWidth = out_w
        bmi.bmiHeader.biHeight = -out_h  # negative = top-down rows
        bmi.bmiHeader.biPlanes = 1
        bmi.bmiHeader.biBitCount = 32
        buf = ctypes.create_string_buffer(out_w * out_h * 4)
        if gdi32.GetDIBits(hdc_mem, hbmp, 0, out_h, buf, ctypes.byref(bmi), 0) != out_h:
            raise OSError("GetDIBits failed")
    finally:
        if selected:
            gdi32.SelectObject(hdc_mem, old)
        gdi32.DeleteObject(hbmp)
        gdi32.DeleteDC(hdc_mem)
        user32.ReleaseDC(None, hdc_screen)
    bgra = buf.raw
    rgb = bytearray(out_w * out_h * 3)
    rgb[0::3], rgb[1::3], rgb[2::3] = bgra[2::4], bgra[1::4], bgra[0::4]
    return out_w, out_h, bytes(rgb)


def png_encode(width: int, height: int, rgb: bytes) -> bytes:
    stride = width * 3
    raw = b"".join(b"\x00" + rgb[y * stride:(y + 1) * stride] for y in range(height))

    def chunk(kind: bytes, data: bytes) -> bytes:
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)  # 8-bit RGB
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))


# --------------------------------------------------------------------------------------
# Client.txt
# --------------------------------------------------------------------------------------

RE_TS = re.compile(r"^(\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2})")
# Every pattern is anchored right after the line's first "]" (the end of "[INFO Client 123]"),
# so text that players type in chat can't fake these lines: chat starts with "#Name:" or similar
# there, and a "] : Hero has been slain." typed inside a chat message comes after it.
TAG = r"^[^\]]*\]"
RE_GENERATING = re.compile(TAG + r' Generating level (?P<lvl>\d+) area "(?P<code>[^"]+)"')
RE_SCENE = re.compile(TAG + r" \[SCENE\] Set Source \[(?P<name>.*)\]\s*$")
# System messages have an empty sender ("] : "). Chat lines never do.
RE_DEATH = re.compile(TAG + r" : (?P<name>[^\s:]+) has (?P<kind>been slain|committed suicide)\.?\s*$")
RE_LEVEL = re.compile(TAG + r" : (?P<name>[^\s:]+) \((?P<cls>[^)]+)\) is now level (?P<lvl>\d+)")


@dataclass
class AreaChange:
    code: str
    level: int


@dataclass
class Death:
    character: str
    kind: str  # "slain" or "suicide"
    when: dt.datetime
    area_code: str | None
    area_name: str | None
    area_level: int | None
    char_class: str | None = None
    char_level: int | None = None
    number: int = 0
    message_id: str | None = None
    shots: int = 0
    armed_at: float = 0.0


def parse_ts(line: str) -> dt.datetime:
    m = RE_TS.match(line)
    if m:
        try:
            return dt.datetime.strptime(m.group(1), "%Y/%m/%d %H:%M:%S").astimezone()
        except ValueError:
            pass
    return dt.datetime.now().astimezone()


class GameState:
    """Follows the current area and character levels; turns log lines into events."""

    def __init__(self, characters):
        self.characters = {c.strip().lower() for c in characters if c and c.strip()}
        self.area_code: str | None = None
        self.area_name: str | None = None
        self.area_level: int | None = None
        self._want_name = False
        self.char_info: dict[str, tuple[str, int]] = {}

    def is_mine(self, name: str) -> bool:
        return not self.characters or name.lower() in self.characters

    def feed(self, line: str) -> list:
        m = RE_GENERATING.search(line)
        if m:
            self.area_code, self.area_level = m.group("code"), int(m.group("lvl"))
            self.area_name, self._want_name = None, True
            return [AreaChange(self.area_code, self.area_level)]
        m = RE_SCENE.search(line)
        if m:
            name = m.group("name").strip()
            if self._want_name and name and name not in ("(null)", "(unknown)"):
                self.area_name, self._want_name = name, False
            return []
        m = RE_LEVEL.search(line)
        if m:
            self.char_info[m.group("name").lower()] = (m.group("cls"), int(m.group("lvl")))
            return []
        m = RE_DEATH.search(line)
        if m and self.is_mine(m.group("name")):
            name = m.group("name")
            cls, lvl = self.char_info.get(name.lower(), (None, None))
            return [Death(character=name, kind="slain" if m.group("kind") == "been slain" else "suicide",
                          when=parse_ts(line), area_code=self.area_code, area_name=self.area_name,
                          area_level=self.area_level, char_class=cls, char_level=lvl)]
        return []


class LogTailer:
    """Reads lines appended to a growing text file (survives truncation/recreation)."""

    def __init__(self, path: str):
        self.path = path
        self.pos: int | None = None
        self.buf = b""

    def start_at_end(self) -> None:
        self.pos = os.path.getsize(self.path)
        self.buf = b""

    def poll(self) -> list[str]:
        try:
            size = os.path.getsize(self.path)
        except OSError:
            return []
        if self.pos is None:
            self.pos = size
        if size < self.pos:  # file was truncated or replaced
            self.pos, self.buf = 0, b""
        if size == self.pos:
            return []
        try:
            with open(self.path, "rb") as f:
                f.seek(self.pos)
                data = f.read(size - self.pos)
        except OSError:
            return []
        self.pos += len(data)
        parts = (self.buf + data).split(b"\n")
        self.buf = parts.pop()
        return [p.rstrip(b"\r").decode("utf-8", "replace") for p in parts]


def read_tail_lines(path: str, max_bytes: int) -> list[str]:
    size = os.path.getsize(path)
    start = max(0, size - max_bytes)
    with open(path, "rb") as f:
        f.seek(start)
        data = f.read(size - start)
    lines = data.split(b"\n")
    if start > 0:
        lines = lines[1:]  # first line is probably cut in half
    return [ln.rstrip(b"\r").decode("utf-8", "replace") for ln in lines]


def detect_log_path(cfg: dict) -> str | None:
    hwnd = find_game_window(cfg)
    if hwnd:
        exe = process_exe_of_window(hwnd)
        if exe:
            p = os.path.join(os.path.dirname(exe), "logs", "Client.txt")
            if os.path.isfile(p):
                return p
    candidates = []
    for base in (r"C:\Program Files (x86)\Grinding Gear Games", r"C:\Program Files\Grinding Gear Games"):
        if os.path.isdir(base):
            for d in os.listdir(base):
                if d.startswith("Path of Exile 2"):
                    candidates.append(os.path.join(base, d, "logs", "Client.txt"))
    for drive in "CDEFGHIJ":
        for steam in (r"Program Files (x86)\Steam", "SteamLibrary", "Steam", r"Games\Steam"):
            candidates.append(rf"{drive}:\{steam}\steamapps\common\Path of Exile 2\logs\Client.txt")
    found = [p for p in candidates if os.path.isfile(p)]
    return max(found, key=os.path.getmtime) if found else None


# --------------------------------------------------------------------------------------
# Discord
# --------------------------------------------------------------------------------------

class DiscordError(Exception):
    pass


def multipart_body(payload: dict, filename: str, data: bytes) -> tuple[bytes, str]:
    boundary = uuid.uuid4().hex
    out = [
        f'--{boundary}\r\nContent-Disposition: form-data; name="payload_json"\r\n'
        f"Content-Type: application/json\r\n\r\n".encode(),
        json.dumps(payload).encode(), b"\r\n",
        f'--{boundary}\r\nContent-Disposition: form-data; name="files[0]"; filename="{filename}"\r\n'
        f"Content-Type: image/png\r\n\r\n".encode(),
        data, b"\r\n",
        f"--{boundary}--\r\n".encode(),
    ]
    return b"".join(out), f"multipart/form-data; boundary={boundary}"


class Discord:
    def __init__(self, webhook_url: str, username: str = ""):
        self.url = webhook_url.strip()
        self.username = username.strip()

    def _url(self, suffix: str = "", **params) -> str:
        p = urllib.parse.urlsplit(self.url)
        q = dict(urllib.parse.parse_qsl(p.query))  # keeps thread_id if the webhook posts to a thread
        q.update(params)
        return urllib.parse.urlunsplit((p.scheme, p.netloc, p.path.rstrip("/") + suffix,
                                        urllib.parse.urlencode(q), ""))

    def _request(self, method: str, url: str, payload: dict, image: bytes | None) -> dict:
        if image is None:
            body, ctype = json.dumps(payload).encode(), "application/json"
        else:
            body, ctype = multipart_body(payload, IMAGE_NAME, image)
        for _ in range(4):
            req = urllib.request.Request(url, data=body, method=method, headers={
                "Content-Type": ctype, "User-Agent": f"DeathRecapPoster/{VERSION}"})
            try:
                with urllib.request.urlopen(req, timeout=30) as r:
                    raw = r.read()
                    return json.loads(raw) if raw else {}
            except urllib.error.HTTPError as e:
                text = e.read()
                if e.code == 429:
                    try:
                        wait = float(json.loads(text).get("retry_after", 1))
                    except (ValueError, AttributeError):
                        wait = 1.0
                    time.sleep(min(wait, 30) + 0.1)
                    continue
                raise DiscordError(f"HTTP {e.code}: {text[:300].decode('utf-8', 'replace')}") from None
            except (urllib.error.URLError, TimeoutError, OSError) as e:
                raise DiscordError(f"network error: {e}") from None
        raise DiscordError("still rate-limited after several retries")

    def send(self, payload: dict, image: bytes | None = None) -> str | None:
        payload = dict(payload)
        if self.username:
            payload.setdefault("username", self.username)
        return self._request("POST", self._url(wait="true"), payload, image).get("id")

    def edit(self, message_id: str, payload: dict, image: bytes | None = None) -> None:
        self._request("PATCH", self._url(f"/messages/{message_id}"), payload, image)


class DryRunDiscord:
    """Prints what would be sent and saves images locally instead of posting."""

    def __init__(self, out_dir: str):
        self.out_dir = out_dir
        self.n = 0

    def _show(self, method: str, mid: str, payload: dict, image: bytes | None) -> None:
        log(f"[dry run] {method} message {mid}:\n{json.dumps(payload, indent=2, ensure_ascii=False)}")
        if image is not None:
            os.makedirs(self.out_dir, exist_ok=True)
            path = os.path.join(self.out_dir, f"{mid}-{IMAGE_NAME}")
            with open(path, "wb") as f:
                f.write(image)
            log(f"[dry run] image saved to {path}")

    def send(self, payload: dict, image: bytes | None = None) -> str:
        self.n += 1
        mid = f"dry-{self.n}"
        self._show("POST", mid, payload, image)
        return mid

    def edit(self, message_id: str, payload: dict, image: bytes | None = None) -> None:
        self._show("PATCH", message_id, payload, image)


def pretty_area(code: str | None) -> str | None:
    if not code:
        return None
    name = code[3:] if code.startswith("Map") and len(code) > 3 else code
    return re.sub(r"(?<=[a-z])(?=[A-Z])", " ", name)


def death_embed(d: Death) -> dict:
    where = d.area_name or pretty_area(d.area_code) or "an unknown area"
    desc = f"in **{where}**" + (f" (area level {d.area_level})" if d.area_level else "")
    if d.kind == "slain":
        title = f"\N{SKULL} {d.character} has been slain"
    else:
        title = f"\N{SKULL} {d.character} died to their own damage"
    fields = []
    if d.char_level:
        fields.append({"name": "Character", "value": f"Level {d.char_level} {d.char_class or ''}".strip(),
                       "inline": True})
    fields.append({"name": "Deaths this session", "value": str(d.number or 1), "inline": True})
    return {"title": title, "description": desc, "color": 0xB22222, "fields": fields,
            "timestamp": d.when.isoformat(), "footer": {"text": APP_NAME}}


# --------------------------------------------------------------------------------------
# Background workers
# --------------------------------------------------------------------------------------

class Poster(threading.Thread):
    """Runs Discord requests one after another, off the main loop."""

    def __init__(self):
        super().__init__(daemon=True, name="poster")
        self.jobs: queue.Queue = queue.Queue()

    def submit(self, fn, *args) -> None:
        self.jobs.put((fn, args))

    def run(self) -> None:
        while True:
            fn, args = self.jobs.get()
            try:
                if fn is None:
                    return
                fn(*args)
            except Exception as e:  # keep running whatever happens to one post
                log(f"Posting failed: {e}")
            finally:
                self.jobs.task_done()

    def stop(self, timeout: float = 15.0) -> None:
        self.jobs.put((None, ()))
        self.join(timeout)


class ClickWatcher(threading.Thread):
    """Low-level mouse hook that is only installed while armed (on the death screen).

    The hook callback only queues left-button releases and returns at once; all decisions
    happen on the main thread. Nothing is ever blocked or sent to the game.
    """

    def __init__(self, out: queue.Queue):
        super().__init__(daemon=True, name="clicks")
        self.out = out
        self.ready = threading.Event()
        self.tid = 0
        self.hook = None
        self._proc = HOOKPROC(self._callback)  # keep a reference so it isn't garbage-collected

    def _callback(self, code, wparam, lparam):
        if code == 0 and wparam == WM_LBUTTONUP:
            info = MSLLHOOKSTRUCT.from_address(lparam)
            injected = bool(info.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED))
            self.out.put((info.pt.x, info.pt.y, injected, time.monotonic()))
        return user32.CallNextHookEx(None, code, wparam, lparam)

    def run(self) -> None:
        self.tid = kernel32.GetCurrentThreadId()
        msg = wt.MSG()
        user32.PeekMessageW(ctypes.byref(msg), None, 0, 0, PM_NOREMOVE)  # create the message queue
        self.ready.set()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            if msg.message == WM_APP_HOOK_ON and not self.hook:
                self.hook = user32.SetWindowsHookExW(WH_MOUSE_LL, self._proc, kernel32.GetModuleHandleW(None), 0)
                if not self.hook:
                    log(f"Could not watch mouse clicks (error {ctypes.get_last_error()}).")
            elif msg.message == WM_APP_HOOK_OFF and self.hook:
                user32.UnhookWindowsHookEx(self.hook)
                self.hook = None
        if self.hook:
            user32.UnhookWindowsHookEx(self.hook)
            self.hook = None

    def _post(self, message: int) -> None:
        self.ready.wait(5)
        user32.PostThreadMessageW(self.tid, message, 0, 0)

    def enable(self) -> None:
        self._post(WM_APP_HOOK_ON)

    def disable(self) -> None:
        self._post(WM_APP_HOOK_OFF)

    def stop(self) -> None:
        self._post(WM_QUIT)
        self.join(2)


# --------------------------------------------------------------------------------------
# The app
# --------------------------------------------------------------------------------------

class App:
    def __init__(self, cfg: dict, discord, watcher_factory=ClickWatcher):
        self.cfg = cfg
        self.discord = discord
        self.state = GameState(cfg["characters"])
        self.tailer = LogTailer(cfg["log_path"])
        self.clicks: queue.Queue = queue.Queue()
        self.capture_ready = bool(cfg["capture_on_recap_click"]) and valid_frac_rect(cfg.get("button_rect"))
        self.watcher = watcher_factory(self.clicks) if self.capture_ready else None
        self.poster = Poster()
        self.armed: Death | None = None
        self.pending: tuple[float, Death] | None = None
        self.session_deaths = 0
        self.find_window = lambda: find_game_window(cfg)
        self.is_foreground = is_foreground

    # --- lifecycle ---------------------------------------------------------------
    def start(self) -> None:
        try:
            for line in read_tail_lines(self.cfg["log_path"], 4_000_000):
                self.state.feed(line)  # learn the current area and character levels; ignore old deaths
        except OSError:
            pass
        self.tailer.start_at_end()
        self.poster.start()
        if self.watcher:
            self.watcher.start()

    def stop(self) -> None:
        if self.watcher:
            self.watcher.stop()
        self.poster.stop()

    def run(self) -> None:
        self.start()
        self.print_notice()
        try:
            while True:
                self.step()
                time.sleep(max(0.05, self.cfg["poll_interval_ms"] / 1000))
        except KeyboardInterrupt:
            log("Stopping...")
        finally:
            self.stop()

    def print_notice(self) -> None:
        cfg = self.cfg
        print(f"{APP_NAME} {VERSION}. {NOT_AFFILIATED}")
        print(f"  Log:        {cfg['log_path']}")
        print(f"  Characters: {', '.join(cfg['characters'])}")
        if cfg["post_text_on_death"]:
            print("  On death:   posts a text message to Discord (read from the game log).")
        if self.capture_ready:
            what = "the recap panel" if valid_frac_rect(cfg.get("capture_rect")) else "the game window"
            print(f"  Screenshot: after a death, clicking the Death Recap button takes ONE capture of {what}")
            print(f"              {cfg['capture_delay_ms']} ms later and attaches it. Mouse clicks are only watched")
            print("              while you are on the death screen. No input is ever sent to the game.")
        elif cfg["capture_on_recap_click"]:
            print("  Screenshot: not set up yet. Once Death Recap is in the game (PoE2 1.0), die once and run:")
            print("              python death_recap_poster.py --calibrate")
        print("  Press Ctrl+C to stop.\n", flush=True)

    # --- main loop -------------------------------------------------------------
    def step(self) -> None:
        for line in self.tailer.poll():
            for ev in self.state.feed(line):
                self.on_event(ev)
        self.process_clicks()
        self.maybe_capture()
        if self.armed and time.monotonic() - self.armed.armed_at > self.cfg["arm_timeout_s"]:
            self.disarm("no Death Recap click before the time limit")

    def on_event(self, ev) -> None:
        if isinstance(ev, Death):
            self.session_deaths += 1
            ev.number = self.session_deaths
            where = ev.area_name or pretty_area(ev.area_code) or "unknown area"
            log(f"{ev.character} died in {where} (death #{ev.number} this session).")
            if self.cfg["post_text_on_death"]:
                self.poster.submit(self.post_death, ev)
            if self.capture_ready:
                self.arm(ev)
        elif isinstance(ev, AreaChange) and self.armed:
            self.disarm("left the death screen")

    def arm(self, death: Death) -> None:
        if self.armed:
            self.disarm("new death")
        death.armed_at = time.monotonic()
        self.armed = death
        self._drain_clicks()
        self.watcher.enable()
        log("Click Death Recap in game to post a screenshot.")

    def disarm(self, why: str) -> None:
        if not self.armed:
            return
        self.armed, self.pending = None, None
        if self.watcher:
            self.watcher.disable()
        self._drain_clicks()
        log(f"Stopped watching for the Death Recap click ({why}).")

    def _drain_clicks(self) -> None:
        while True:
            try:
                self.clicks.get_nowait()
            except queue.Empty:
                return

    def process_clicks(self) -> None:
        while True:
            try:
                x, y, injected, t = self.clicks.get_nowait()
            except queue.Empty:
                return
            death = self.armed
            if not death or self.pending or death.shots >= self.cfg["max_screenshots_per_death"]:
                continue
            if injected:
                log("Ignored a software-generated click.")
                continue
            hwnd = self.find_window()
            if not hwnd or not self.is_foreground(hwnd):
                continue
            if not in_frac_rect(self.cfg["button_rect"], client_rect_on_screen(hwnd), x, y):
                continue
            self.pending = (t + self.cfg["capture_delay_ms"] / 1000, death)

    def maybe_capture(self) -> None:
        if not self.pending or time.monotonic() < self.pending[0]:
            return
        death = self.pending[1]
        self.pending = None
        hwnd = self.find_window()
        if not hwnd or not self.is_foreground(hwnd):
            log("Skipped the screenshot: the game was no longer the active window.")
            return
        client = client_rect_on_screen(hwnd)
        rect = self.cfg.get("capture_rect")
        region = frac_to_screen(rect, client) if valid_frac_rect(rect) else client
        try:
            w, h, rgb = capture_screen_rect(*region, max_width=self.cfg["max_image_width"])
            png = png_encode(w, h, rgb)
        except OSError as e:
            log(f"Screenshot failed: {e}")
            return
        death.shots += 1
        log(f"Screenshot taken ({w}x{h}, {len(png) / 1024:.0f} KB).")
        self.poster.submit(self.post_screenshot, death, png)
        if death is self.armed and death.shots >= self.cfg["max_screenshots_per_death"]:
            self.disarm("screenshot taken")

    # --- posting (runs on the poster thread) -------------------------------------
    def post_death(self, death: Death) -> None:
        death.message_id = self.discord.send({"embeds": [death_embed(death)], "allowed_mentions": {"parse": []}})
        log(f"Posted {death.character}'s death to Discord.")

    def post_screenshot(self, death: Death, png: bytes) -> None:
        self.save_local(death, png)
        embed = death_embed(death)
        embed["image"] = {"url": f"attachment://{IMAGE_NAME}"}
        if death.message_id:
            try:
                self.discord.edit(death.message_id, {
                    "embeds": [embed], "attachments": [{"id": 0, "filename": IMAGE_NAME}]}, png)
                log("Added the Death Recap screenshot to the death message.")
                return
            except DiscordError as e:
                log(f"Could not edit the death message ({e}); posting the screenshot separately.")
        self.discord.send({"embeds": [embed], "allowed_mentions": {"parse": []}}, png)
        log("Posted the Death Recap screenshot.")

    def save_local(self, death: Death, png: bytes) -> None:
        folder = self.cfg.get("save_dir")
        if not folder:
            return
        os.makedirs(folder, exist_ok=True)
        name = f"{death.when.strftime('%Y-%m-%d_%H-%M-%S')}_{death.character}.png"
        with open(os.path.join(folder, name), "wb") as f:
            f.write(png)


# --------------------------------------------------------------------------------------
# Config, calibration and command-line modes
# --------------------------------------------------------------------------------------

def load_config(path: str = CONFIG_PATH) -> tuple[dict, bool]:
    """Returns (config, created). Unknown keys in the file are kept."""
    if not os.path.isfile(path):
        cfg = dict(DEFAULTS)
        cfg["log_path"] = detect_log_path(cfg) or ""
        save_config(cfg, path)
        return cfg, True
    with open(path, encoding="utf-8") as f:
        data = json.load(f)
    cfg = dict(DEFAULTS)
    cfg.update(data)
    return cfg, False


def save_config(cfg: dict, path: str = CONFIG_PATH) -> None:
    with open(path, "w", encoding="utf-8") as f:
        json.dump(cfg, f, indent=2)
        f.write("\n")


def calibrate(cfg: dict) -> int:
    hwnd = find_game_window(cfg)
    if not hwnd:
        print("The game window wasn't found. Start Path of Exile 2 first.")
        return 1
    mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT
    if not user32.RegisterHotKey(None, 1, mods, ord("M")):
        print("Ctrl+Alt+M is already used by another program; close it and try again.")
        return 1
    user32.RegisterHotKey(None, 2, mods, ord("S"))
    prompts = [
        "Hover over the TOP-LEFT corner of the Death Recap button and press Ctrl+Alt+M.",
        "Hover over the BOTTOM-RIGHT corner of the Death Recap button and press Ctrl+Alt+M.",
        "Open the recap, hover over the TOP-LEFT corner of the recap panel and press Ctrl+Alt+M\n"
        "  (or press Ctrl+Alt+S to always capture the whole game window instead).",
        "Hover over the BOTTOM-RIGHT corner of the recap panel and press Ctrl+Alt+M.",
    ]
    print("Calibration. Die in game and stay on the death screen. Nothing is clicked or captured;")
    print("only the mouse position is recorded when you press the hotkey. Ctrl+C cancels.\n")
    points: list[tuple[float, float]] = []
    whole_window = False
    print(f"1/4  {prompts[0]}", flush=True)
    msg = wt.MSG()
    try:
        while len(points) < 4:
            if not user32.PeekMessageW(ctypes.byref(msg), None, WM_HOTKEY, WM_HOTKEY, PM_REMOVE):
                time.sleep(0.03)
                continue
            if msg.wParam == 2 and len(points) >= 2:
                whole_window = True
                break
            if msg.wParam != 1:
                continue
            hwnd = find_game_window(cfg)
            if not hwnd:
                print("     The game window is gone. Start it again.")
                continue
            left, top, w, h = client_rect_on_screen(hwnd)
            x, y = cursor_pos()
            fx, fy = (x - left) / w, (y - top) / h
            if not (0 <= fx <= 1 and 0 <= fy <= 1):
                print("     The mouse wasn't over the game window. Try again.")
                continue
            points.append((round(fx, 4), round(fy, 4)))
            winsound.Beep(1000, 120)
            print(f"     marked at {fx:.3f}, {fy:.3f} of the window")
            if len(points) < 4:
                print(f"{len(points) + 1}/4  {prompts[len(points)]}", flush=True)
    except KeyboardInterrupt:
        print("\nCancelled. Nothing was saved.")
        return 1
    finally:
        user32.UnregisterHotKey(None, 1)
        user32.UnregisterHotKey(None, 2)
    button = [*points[0], *points[1]]
    if not valid_frac_rect(button):
        print("The two button corners are too close together. Run --calibrate again.")
        return 1
    capture = None if whole_window else [*points[2], *points[3]]
    if capture is not None and not valid_frac_rect(capture):
        print("The two panel corners are too close together. Run --calibrate again.")
        return 1
    cfg["button_rect"], cfg["capture_rect"] = button, capture
    save_config(cfg)
    print(f"\nSaved to {CONFIG_PATH}. Screenshot area: {'whole game window' if capture is None else 'recap panel'}.")
    return 0


def test_image() -> bytes:
    w, h = 240, 60
    rgb = bytearray()
    for y in range(h):
        for x in range(w):
            rgb += bytes((178, int(255 * x / w) // 3, int(255 * y / h) // 3))
    return png_encode(w, h, bytes(rgb))


def test_webhook(discord) -> int:
    embed = {"title": f"\N{WHITE HEAVY CHECK MARK} {APP_NAME} is connected",
             "description": "Deaths will be posted here.", "color": 0x2E8B57, "footer": {"text": APP_NAME}}
    try:
        mid = discord.send({"embeds": [embed], "allowed_mentions": {"parse": []}})
        print(f"Posted a test message (id {mid}).")
        embed["description"] += "\nThis image was added by editing the message, like a Death Recap screenshot."
        embed["image"] = {"url": f"attachment://{IMAGE_NAME}"}
        discord.edit(mid, {"embeds": [embed], "attachments": [{"id": 0, "filename": IMAGE_NAME}]}, test_image())
        print("Edited it to add a test image. Check the channel: the message should show a red picture.")
        return 0
    except DiscordError as e:
        print(f"Webhook test failed: {e}")
        return 1


def replay(cfg: dict, count: int) -> int:
    state = GameState(cfg["characters"])
    deaths: list[Death] = []
    with open(cfg["log_path"], "rb") as f:
        for raw in f:
            for ev in state.feed(raw.rstrip(b"\r\n").decode("utf-8", "replace")):
                if isinstance(ev, Death):
                    ev.number = len(deaths) + 1
                    deaths.append(ev)
    who = ", ".join(cfg["characters"]) or "any character"
    print(f"{len(deaths)} deaths of {who} in the log. Last {min(count, len(deaths))}, as they would be posted:\n")
    for d in deaths[-count:]:
        e = death_embed(d)
        extra = "  ".join(f"[{fl['name']}: {fl['value']}]" for fl in e["fields"] if fl["name"] == "Character")
        print(f"#{d.number:<4} {d.when:%Y-%m-%d %H:%M:%S}  {e['title']}  {e['description']}  {extra}".rstrip())
    return 0


def main(argv=None) -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except (AttributeError, ValueError):
            pass
    ap = argparse.ArgumentParser(description=f"{APP_NAME}: post Path of Exile 2 deaths to Discord.")
    ap.add_argument("--calibrate", action="store_true", help="mark the Death Recap button and panel")
    ap.add_argument("--test-webhook", action="store_true", help="post a test message and image")
    ap.add_argument("--dry-run", action="store_true", help="print posts and save images instead of sending")
    ap.add_argument("--replay", type=int, metavar="N", help="show the last N deaths in the log as they would be posted")
    args = ap.parse_args(argv)

    set_dpi_aware()
    cfg, created = load_config()
    if created:
        print(f"Created {CONFIG_PATH}.")
        print('Fill in "webhook_url" and "characters" (your character names), then run this again.')
        if not cfg["log_path"]:
            print('The game log wasn\'t found automatically: set "log_path" to ...\\logs\\Client.txt too.')
        return 1
    if not cfg["log_path"] or not os.path.isfile(cfg["log_path"]):
        found = detect_log_path(cfg)
        if not found:
            print('Set "log_path" in config.json to the game\'s logs\\Client.txt (the game must have run once).')
            return 1
        cfg["log_path"] = found
        save_config(cfg)
    if args.replay:
        return replay(cfg, args.replay)
    if args.calibrate:
        return calibrate(cfg)

    if args.dry_run:
        discord = DryRunDiscord(os.path.join(HERE, "captures"))
    else:
        url = cfg["webhook_url"].strip()
        if not url.startswith(("https://discord.com/api/webhooks/", "https://discordapp.com/api/webhooks/",
                               "https://ptb.discord.com/api/webhooks/", "https://canary.discord.com/api/webhooks/")):
            print('Set "webhook_url" in config.json to your channel\'s webhook URL '
                  "(Channel settings > Integrations > Webhooks > Copy Webhook URL).")
            return 1
        discord = Discord(url, cfg.get("username", ""))
    if args.test_webhook:
        return test_webhook(discord)
    if not [c for c in cfg["characters"] if c.strip()]:
        print('Add your character names to "characters" in config.json, e.g. ["MyRanger", "MyMonk"].')
        return 1
    App(cfg, discord).run()
    return 0


if __name__ == "__main__":
    sys.exit(main())
