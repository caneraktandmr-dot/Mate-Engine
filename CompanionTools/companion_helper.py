#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Yoldas (Mate Engine companion) local helper.

Runs a tiny HTTP server on 127.0.0.1 that gives the Unity companion extra
offline abilities without any paid service or login:

  /health          GET   which local pieces are available
  /asr             POST  speech -> text (Vosk Turkish model, offline)
  /screen          POST  screenshot -> OCR text + active window title (Windows OCR)
  /desktop         GET   clock, battery, weather (Open-Meteo, free/no key), now playing
  /tts             POST  text -> MP3 (edge-tts, Emel by default) for the web clone
  /companion-data  GET/POST shared diary + memory file used by both UIs

All heavy libraries are imported lazily so the helper still starts (and that
feature simply reports itself unavailable) when a package is missing.
"""
import argparse
import asyncio
import ctypes
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
import urllib.parse
import urllib.request
import wave
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

VERSION = "1.3"
HERE = Path(__file__).resolve().parent
VOSK_MODEL_NAME = "vosk-model-small-tr-0.3"
CREATE_NO_WINDOW = 0x08000000 if os.name == "nt" else 0


def local_low_dir() -> Path:
    home = Path(os.environ.get("USERPROFILE") or str(Path.home()))
    return home / "AppData" / "LocalLow" / "Shinymoon" / "MateEngineX"


def data_dir() -> Path:
    d = local_low_dir()
    try:
        d.mkdir(parents=True, exist_ok=True)
    except Exception:
        pass
    return d


_log_lock = threading.Lock()


def log(msg: str) -> None:
    line = "[%s] %s" % (datetime.now().strftime("%Y-%m-%d %H:%M:%S"), msg)
    try:
        with _log_lock:
            print(line, flush=True)
            p = data_dir() / "companion_helper.log"
            try:
                if p.exists() and p.stat().st_size > 1024 * 1024:
                    p.write_text("", encoding="utf-8", errors="replace")
                with open(p, "a", encoding="utf-8", errors="replace") as f:
                    f.write(line + "\n")
            except Exception:
                pass
    except Exception:
        pass


def find_vosk_model():
    env = os.environ.get("MATE_VOSK_MODEL")
    candidates = []
    if env:
        candidates.append(Path(env))
    candidates += [
        HERE / "models" / VOSK_MODEL_NAME,
        HERE.parent / "models" / VOSK_MODEL_NAME,
        HERE.parent.parent / "companion-tools" / "models" / VOSK_MODEL_NAME,
        local_low_dir() / "companion_tools" / "models" / VOSK_MODEL_NAME,
    ]
    for c in candidates:
        try:
            if (c / "final.mdl").exists() or (c / "conf" / "model.conf").exists():
                return c
        except Exception:
            pass
    return None


# --------------------------------------------------------------------------- ASR

_vosk_lock = threading.Lock()
_vosk_model = None
_vosk_error = None


def _get_vosk_model():
    global _vosk_model, _vosk_error
    with _vosk_lock:
        if _vosk_model is not None:
            return _vosk_model
        model_dir = find_vosk_model()
        if model_dir is None:
            _vosk_error = "Vosk Turkce modeli bulunamadi (%s)." % VOSK_MODEL_NAME
            return None
        try:
            from vosk import Model, SetLogLevel
            SetLogLevel(-1)
            t0 = time.time()
            _vosk_model = Model(str(model_dir))
            log("Vosk modeli yuklendi (%.1fs): %s" % (time.time() - t0, model_dir))
            _vosk_error = None
            return _vosk_model
        except Exception as e:  # pragma: no cover - depends on local packages
            _vosk_error = "Vosk yuklenemedi: %s" % e
            log(_vosk_error)
            return None


def _ffmpeg_exe():
    try:
        import imageio_ffmpeg
        p = imageio_ffmpeg.get_ffmpeg_exe()
        if p and os.path.exists(p):
            return p
    except Exception:
        pass
    for name in ("ffmpeg.exe", "ffmpeg"):
        for d in os.environ.get("PATH", "").split(os.pathsep):
            cand = os.path.join(d, name)
            if os.path.exists(cand):
                return cand
    return None


def _wav_info(data: bytes):
    with wave.open(io.BytesIO(data), "rb") as wf:
        return wf.getframerate(), wf.getnchannels(), wf.getsampwidth(), wf.getnframes()


def _normalize_wav(data: bytes):
    """Return 16 kHz mono 16-bit WAV bytes, converting with ffmpeg when needed."""
    try:
        rate, channels, width, frames = _wav_info(data)
        if rate == 16000 and channels == 1 and width == 2 and frames > 0:
            return data
    except Exception:
        pass
    ff = _ffmpeg_exe()
    if not ff:
        raise RuntimeError("WAV 16 kHz mono 16-bit degil ve ffmpeg bulunamadi.")
    tmpdir = Path(tempfile.mkdtemp(prefix="mate_asr_"))
    src = tmpdir / "in.wav"
    dst = tmpdir / "out.wav"
    src.write_bytes(data)
    try:
        subprocess.run([ff, "-y", "-loglevel", "error", "-i", str(src), "-ar", "16000", "-ac", "1", "-sample_fmt", "s16", str(dst)],
                       stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=30, creationflags=CREATE_NO_WINDOW)
        if not dst.exists():
            raise RuntimeError("Ses donusturulemedi.")
        return dst.read_bytes()
    finally:
        for p in (src, dst):
            try:
                p.unlink()
            except Exception:
                pass
        try:
            tmpdir.rmdir()
        except Exception:
            pass


def transcribe_wav(data: bytes) -> dict:
    model = _get_vosk_model()
    if model is None:
        return {"ok": False, "error": _vosk_error or "Vosk hazir degil."}
    try:
        from vosk import KaldiRecognizer
    except Exception as e:
        return {"ok": False, "error": "Vosk paketi yok: %s" % e}
    try:
        info = _wav_info(data)
        if info[0] == 0 or info[3] == 0:
            return {"ok": False, "error": "Bos ses kaydi."}
        if info[3] / float(info[0]) < 0.25:
            return {"ok": False, "error": "Kayit cok kisa."}
        wav = _normalize_wav(data)
        rate, channels, width, frames = _wav_info(wav)
        rec = KaldiRecognizer(model, rate)
        with wave.open(io.BytesIO(wav), "rb") as wf:
            while True:
                chunk = wf.readframes(4000)
                if not chunk:
                    break
                rec.AcceptWaveform(chunk)
        result = json.loads(rec.FinalResult() or "{}")
        text = re.sub(r"\s+", " ", result.get("text", "")).strip()
        return {"ok": True, "text": text, "seconds": round(frames / float(rate), 2)}
    except Exception as e:
        log("ASR hata: %r" % (e,))
        return {"ok": False, "error": "Tanima hatasi: %s" % e}


# ------------------------------------------------------------------------ screen

_ocr_lock = threading.Lock()
_ocr_engine = None
_ocr_error = None


def _get_ocr_engine():
    global _ocr_engine, _ocr_error
    with _ocr_lock:
        if _ocr_engine is not None:
            return _ocr_engine
        try:
            from winsdk.windows.media.ocr import OcrEngine
            from winsdk.windows.globalization import Language
            engine = None
            try:
                engine = OcrEngine.try_create_from_language(Language("tr"))
            except Exception:
                engine = None
            if engine is None:
                engine = OcrEngine.try_create_from_user_profile_languages()
            if engine is None:
                _ocr_error = "Windows OCR motoru bulunamadi (Turkce dil paketi gerekli)."
                return None
            _ocr_engine = engine
            return engine
        except Exception as e:
            _ocr_error = "Windows OCR kullanilamiyor: %s" % e
            return None


def active_window_title() -> str:
    try:
        user32 = ctypes.windll.user32
        hwnd = user32.GetForegroundWindow()
        length = user32.GetWindowTextLengthW(hwnd)
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buf, length + 1)
        return buf.value.strip()
    except Exception:
        return ""


def _ocr_pil_image(img) -> str:
    import time as _time
    from winsdk.windows.security.cryptography import CryptographicBuffer
    from winsdk.windows.graphics.imaging import SoftwareBitmap, BitmapPixelFormat
    # OCR works on a reasonably sized bitmap; shrink very large/narrow captures only.
    max_w = 2400
    if img.width > max_w:
        ratio = max_w / float(img.width)
        img = img.resize((max_w, int(img.height * ratio)))
    img = img.convert("RGBA")
    r, g, b, a = img.split()
    from PIL import Image
    bgra = Image.merge("RGBA", (b, g, r, a)).tobytes()
    ib = CryptographicBuffer.create_from_byte_array(bgra)
    sb = SoftwareBitmap.create_copy_from_buffer(ib, BitmapPixelFormat.BGRA8, img.width, img.height)
    engine = _get_ocr_engine()
    if engine is None:
        raise RuntimeError(_ocr_error or "OCR motoru yok.")
    op = engine.recognize_async(sb)
    deadline = time.time() + 15
    while op.status == 0 and time.time() < deadline:
        _time.sleep(0.01)
    if op.status == 0:
        raise RuntimeError("OCR zaman asimi.")
    res = op.get_results()
    lines = [ln.text.strip() for ln in res.lines if ln.text and ln.text.strip()]
    return "\n".join(lines)


def capture_screen() -> dict:
    if _get_ocr_engine() is None:
        return {"ok": False, "error": _ocr_error or "OCR hazir degil."}
    try:
        from PIL import ImageGrab
        t0 = time.time()
        img = ImageGrab.grab()
        title = active_window_title()
        text = _ocr_pil_image(img)
        try:
            save_path = data_dir() / "screen_last.png"
            img.save(save_path, "PNG")
        except Exception:
            pass
        return {"ok": True, "text": text[:6000], "width": img.width, "height": img.height,
                "active_window": title, "ocr_seconds": round(time.time() - t0, 2)}
    except Exception as e:
        log("Ekran OCR hata: %r" % (e,))
        return {"ok": False, "error": "Ekran okunamadi: %s" % e}


# ----------------------------------------------------------------------- desktop

_TR_WEEKDAYS = ["Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar"]
_TR_MONTHS = ["Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık"]

_WEATHER_CODES = {
    0: "açık", 1: "az bulutlu", 2: "parçalı bulutlu", 3: "kapalı", 45: "sisli", 48: "kırağılı sis",
    51: "hafif çisenti", 53: "çisenti", 55: "yoğun çisenti", 56: "donan çisenti", 57: "donan çisenti",
    61: "hafif yağmurlu", 63: "yağmurlu", 65: "kuvvetli yağmurlu", 66: "donan yağmur", 67: "donan yağmur",
    71: "hafif kar", 73: "kar yağışlı", 75: "yoğun kar", 77: "kar taneleri", 80: "hafif sağanak",
    81: "sağanak yağışlı", 82: "kuvvetli sağanak", 85: "kar sağanağı", 86: "kuvvetli kar sağanağı",
    95: "gök gürültülü fırtına", 96: "dolulu fırtına", 99: "kuvvetli dolulu fırtına",
}

_weather_lock = threading.Lock()
_weather_cache = None  # dict: {"ts": epoch, "geo": {...}, "data": {...}}
_weather_loading = False
_weather_file = data_dir() / "weather_cache.json"


def _http_json(url: str, timeout: float = 4.0):
    req = urllib.request.Request(url, headers={"User-Agent": "YoldasCompanion/1.3 (local desktop companion)"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8", "replace"))


def _load_weather_cache():
    global _weather_cache
    if _weather_cache is not None:
        return _weather_cache
    try:
        if _weather_file.exists():
            _weather_cache = json.loads(_weather_file.read_text(encoding="utf-8"))
    except Exception:
        _weather_cache = None
    return _weather_cache


def _refresh_weather_sync():
    global _weather_cache
    geo = None
    try:
        d = _http_json("http://ip-api.com/json/?fields=status,city,regionName,country,lat,lon&lang=tr", timeout=4.0)
        if d.get("status") == "success":
            geo = {"city": d.get("city") or d.get("regionName") or "", "lat": d.get("lat"), "lon": d.get("lon")}
    except Exception:
        pass
    if geo is None:
        try:
            d = _http_json("https://ipapi.co/json/", timeout=4.0)
            if d.get("latitude") is not None:
                geo = {"city": d.get("city") or "", "lat": d.get("latitude"), "lon": d.get("longitude")}
        except Exception:
            pass
    if geo is None:
        return None
    try:
        url = ("https://api.open-meteo.com/v1/forecast?latitude=%s&longitude=%s&current=temperature_2m,weather_code,wind_speed_10m"
               "&timezone=auto&wind_speed_unit=ms" % (geo["lat"], geo["lon"]))
        d = _http_json(url, timeout=5.0)
        cur = d.get("current") or {}
        code = int(cur.get("weather_code", -1))
        data = {
            "city": geo.get("city") or "",
            "temp": cur.get("temperature_2m"),
            "desc": _WEATHER_CODES.get(code, "bilinmiyor"),
            "wind": cur.get("wind_speed_10m"),
        }
        cache = {"ts": time.time(), "geo": geo, "data": data}
        with _weather_lock:
            _weather_cache = cache
        try:
            _weather_file.write_text(json.dumps(cache, ensure_ascii=False), encoding="utf-8")
        except Exception:
            pass
        return cache
    except Exception as e:
        log("Hava durumu alinamadi: %r" % (e,))
        return None


def _refresh_weather_background():
    global _weather_loading
    with _weather_lock:
        if _weather_loading:
            return
        _weather_loading = True
    try:
        _refresh_weather_sync()
    finally:
        with _weather_lock:
            _weather_loading = False


def get_weather(max_age=900):
    cache = _load_weather_cache()
    now = time.time()
    if cache and now - cache.get("ts", 0) < max_age:
        return cache.get("data")
    if cache is None:
        # First call since install: wait briefly, then remember the (possibly empty) result.
        cache = _refresh_weather_sync()
        if cache is None:
            with _weather_lock:
                global _weather_cache
                _weather_cache = {"ts": now, "geo": None, "data": None}
            return None
        return cache.get("data")
    # Stale cache: refresh in the background so this request answers instantly.
    threading.Thread(target=_refresh_weather_background, daemon=True).start()
    return cache.get("data")


def get_battery():
    try:
        import psutil
        b = psutil.sensors_battery()
        if b is None:
            return None
        return {"percent": int(round(b.percent)), "plugged": bool(b.power_plugged)}
    except Exception:
        return None


def get_media():
    try:
        from winsdk.windows.media.control import GlobalSystemMediaTransportControlsSessionManager

        status_names = {0: "closed", 1: "opened", 2: "changing", 3: "stopped", 4: "playing", 5: "paused"}

        async def _read():
            mgr = await GlobalSystemMediaTransportControlsSessionManager.request_async()
            ses = mgr.get_current_session()
            if not ses:
                return None
            props = await ses.try_get_media_properties_async()
            info = ses.get_playback_info()
            status = status_names.get(int(info.playback_status) if info else 0, "unknown")
            if status not in ("playing", "paused"):
                return None
            return {"title": (props.title or "").strip(), "artist": (props.artist or "").strip(), "status": status}

        return asyncio.run(_read())
    except Exception:
        return None


def desktop_info() -> dict:
    now = datetime.now()
    weather = get_weather()
    return {
        "ok": True,
        "now": now.isoformat(timespec="seconds"),
        "time": now.strftime("%H:%M"),
        "date": "%d %s %d %s" % (now.day, _TR_MONTHS[now.month - 1], now.year, _TR_WEEKDAYS[now.weekday()]),
        "battery": get_battery(),
        "weather": weather,
        "media": get_media(),
        "active_window": active_window_title(),
    }


# --------------------------------------------------------------------------- TTS

def tts_mp3(text: str, voice: str) -> bytes:
    text = (text or "").strip()[:1500]
    voice = re.sub(r"[^A-Za-z0-9-]", "", voice or "tr-TR-EmelNeural")[:40] or "tr-TR-EmelNeural"
    if not text:
        raise RuntimeError("Bos metin.")
    cache_dir = data_dir() / "tts_cache"
    cache_dir.mkdir(parents=True, exist_ok=True)
    key = hashlib.sha1((voice + "\n" + text).encode("utf-8")).hexdigest()
    out = cache_dir / (key + ".mp3")
    if out.exists() and out.stat().st_size > 500:
        return out.read_bytes()
    tmp = cache_dir / ("tmp_" + key)
    tmp.mkdir(exist_ok=True)
    txt = tmp / "text.txt"
    media = tmp / "voice.mp3"
    txt.write_text(text, encoding="utf-8")
    try:
        proc = subprocess.run([sys.executable, "-m", "edge_tts", "--voice", voice, "--file", str(txt), "--write-media", str(media)],
                              stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=45, creationflags=CREATE_NO_WINDOW)
        if proc.returncode != 0 or not media.exists() or media.stat().st_size < 500:
            err = (proc.stderr or b"").decode("utf-8", "replace")[-300:]
            raise RuntimeError("edge-tts basarisiz: " + err)
        data = media.read_bytes()
        try:
            out.write_bytes(data)
        except Exception:
            pass
        return data
    finally:
        for p in (media, txt):
            try:
                p.unlink()
            except Exception:
                pass
        try:
            tmp.rmdir()
        except Exception:
            pass


# ---------------------------------------------------------------- shared data

_companion_data_lock = threading.Lock()


def companion_data_path() -> Path:
    return data_dir() / "companion_extras.json"


def read_companion_data() -> dict:
    with _companion_data_lock:
        try:
            p = companion_data_path()
            if p.exists():
                return json.loads(p.read_text(encoding="utf-8-sig"))
        except Exception:
            pass
    return {"memories": [], "diary": [], "persona": ""}


def write_companion_data(data: dict) -> None:
    with _companion_data_lock:
        p = companion_data_path()
        tmp = p.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(data, ensure_ascii=False, indent=4), encoding="utf-8")
        try:
            if p.exists():
                p.unlink()
            tmp.replace(p)
        except Exception:
            p.write_text(json.dumps(data, ensure_ascii=False, indent=4), encoding="utf-8")


def update_companion_data(op: dict) -> dict:
    with _companion_data_lock:
        p = companion_data_path()
        data = {"memories": [], "diary": [], "persona": ""}
        try:
            if p.exists():
                data = json.loads(p.read_text(encoding="utf-8-sig"))
        except Exception:
            pass
        if op.get("op") == "addDiary":
            entry = op.get("entry") or {}
            data.setdefault("diary", []).insert(0, {
                "time": str(entry.get("time") or datetime.now().strftime("%Y-%m-%d %H:%M")),
                "user": str(entry.get("user") or ""),
                "mate": str(entry.get("mate") or ""),
                "note": str(entry.get("note") or "")[:400],
            })
            data["diary"] = data.get("diary", [])[:300]
        elif op.get("op") == "addMemory":
            text = str(op.get("text") or "").strip()[:300]
            if text and text not in data.setdefault("memories", []):
                data["memories"].append(text)
        elif op.get("op") == "resetEmpty":
            pass
        tmp = p.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(data, ensure_ascii=False, indent=4), encoding="utf-8")
        try:
            if p.exists():
                p.unlink()
            tmp.replace(p)
        except Exception:
            pass
        return data


def companion_data_public(data: dict) -> dict:
    return {
        "ok": True,
        "memories": data.get("memories") or [],
        "diary": data.get("diary") or [],
        "persona": data.get("persona") or "",
        "proactiveEnabled": bool(data.get("proactiveEnabled", False)),
    }


# ---------------------------------------------------------------------- HTTP

class Handler(BaseHTTPRequestHandler):
    server_version = "YoldasHelper/" + VERSION
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # silence default stderr access log
        pass

    def _cors(self):
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        self.send_header("Cache-Control", "no-store")

    def _send_json(self, obj, status=200):
        body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self._cors()
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except Exception:
            pass

    def _send_bytes(self, data, ctype, status=200, extra=None):
        self.send_response(status)
        self._cors()
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        self.end_headers()
        try:
            self.wfile.write(data)
        except Exception:
            pass

    def _read_body(self, limit=40 * 1024 * 1024):
        try:
            n = int(self.headers.get("Content-Length") or 0)
        except Exception:
            n = 0
        n = max(0, min(n, limit))
        data = b""
        remaining = n
        while remaining > 0:
            chunk = self.rfile.read(min(remaining, 256 * 1024))
            if not chunk:
                break
            data += chunk
            remaining -= len(chunk)
        return data

    def _read_json(self):
        raw = self._read_body()
        if not raw:
            return {}
        try:
            return json.loads(raw.decode("utf-8", "replace"))
        except Exception:
            return {}

    def do_OPTIONS(self):
        self.send_response(204)
        self._cors()
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_GET(self):
        parsed = urllib.parse.urlparse(self.path)
        route = parsed.path.rstrip("/") or "/"
        if route == "/health":
            return self._send_json({
                "ok": True, "version": VERSION,
                "vosk": find_vosk_model() is not None,
                "ocr": _get_ocr_engine() is not None if os.name == "nt" else False,
                "data_file": str(companion_data_path()),
                "asr_model": _vosk_error,
            })
        if route == "/desktop":
            try:
                return self._send_json(desktop_info())
            except Exception as e:
                return self._send_json({"ok": False, "error": str(e)}, 500)
        if route == "/companion-data":
            return self._send_json(companion_data_public(read_companion_data()))
        return self._send_json({"ok": False, "error": "bilinmeyen yol: " + route}, 404)

    def do_POST(self):
        parsed = urllib.parse.urlparse(self.path)
        route = parsed.path.rstrip("/") or "/"
        try:
            if route == "/asr":
                raw = self._read_body(limit=30 * 1024 * 1024)
                ctype = (self.headers.get("Content-Type") or "").lower()
                if "application/json" in ctype:
                    req = {}
                    try:
                        req = json.loads(raw.decode("utf-8", "replace"))
                    except Exception:
                        req = {}
                    p = req.get("path")
                    if p and os.path.exists(p):
                        raw = Path(p).read_bytes()
                    else:
                        return self._send_json({"ok": False, "error": "Ses dosyasi bulunamadi."}, 400)
                if not raw:
                    return self._send_json({"ok": False, "error": "Bos istek."}, 400)
                return self._send_json(transcribe_wav(raw))
            if route == "/screen":
                self._read_body(limit=1024 * 1024)
                res = awaitable_result(capture_screen())
                title = (res.get("active_window") if res.get("ok") else "") or ""
                log("Ekran okundu: %s karakter, pencere=%s" % (len(res.get("text", "")) if res.get("ok") else "-", title[:80]))
                return self._send_json(res)
            if route == "/tts":
                req = self._read_json()
                text = str(req.get("text") or "")
                voice = str(req.get("voice") or "tr-TR-EmelNeural")
                try:
                    data = tts_mp3(text, voice)
                except Exception as e:
                    return self._send_json({"ok": False, "error": str(e)}, 502)
                return self._send_bytes(data, "audio/mpeg", 200, {"X-Voice": voice})
            if route == "/companion-data":
                op = self._read_json()
                data = update_companion_data(op)
                return self._send_json(companion_data_public(data))
        except Exception as e:
            log("POST %s hata: %r" % (route, e))
            return self._send_json({"ok": False, "error": str(e)}, 500)
        return self._send_json({"ok": False, "error": "bilinmeyen yol: " + route}, 404)


def awaitable_result(value):
    return value


def main():
    ap = argparse.ArgumentParser(description="Yoldas companion local helper")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8787)
    ap.add_argument("--warm-asr", action="store_true", help="load the Vosk model on startup")
    ap.add_argument("--self-test", action="store_true", help="print environment info and exit")
    args = ap.parse_args()

    if args.self_test:
        info = {
            "version": VERSION, "python": sys.version.split()[0], "vosk_model": str(find_vosk_model()),
            "ffmpeg": _ffmpeg_exe(), "ocr": _get_ocr_engine() is not None,
        }
        print(json.dumps(info, ensure_ascii=False, indent=2))
        return
    if args.warm_asr:
        _get_vosk_model()
    _load_weather_cache()
    httpd = ThreadingHTTPServer((args.host, args.port), Handler)
    httpd.daemon_threads = True
    log("Yoldas yardimcisi hazir: http://%s:%d (surum %s)" % (args.host, args.port, VERSION))
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        httpd.server_close()


if __name__ == "__main__":
    main()
