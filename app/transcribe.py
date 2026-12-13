"""On-demand, local multilingual speech transcription for indexed audio files."""
import json
import threading
import time
from pathlib import Path

import requests

from . import db, embedder

REPO = "Systran/faster-whisper-small"          # the one speech model: live words, final text and file transcription
MODEL_DIR = embedder._MODELS / "faster-whisper-small"
IDLE_SECONDS = 600                                  # the speech model is released after this long unused (it is used rarely)
FILES = ("config.json", "model.bin", "tokenizer.json", "vocabulary.txt")
_lock = threading.Lock()
_engine_lock = threading.Lock()
_jobs = {}
_model = None
_model_used = 0.0
_whisper_timer = None


def _row(fid):
    row = db.conn().execute("SELECT path, kind, size, mtime FROM files WHERE id=?", (fid,)).fetchone()
    if row is None or row["kind"] != "audio" or not Path(row["path"]).is_file():
        raise FileNotFoundError("Audio file is missing from the library")
    return row


def _cache_path(fid, row):
    folder = db.DATA_DIR / "transcripts"
    folder.mkdir(parents=True, exist_ok=True)
    return folder / f"{fid}_{row['size']}_{int(row['mtime'])}.json"


def status(fid):
    row = _row(fid)
    cache = _cache_path(fid, row)
    if cache.exists():
        return {"status": "done", **json.loads(cache.read_text(encoding="utf-8"))}
    with _lock:
        return dict(_jobs.get(fid, {"status": "idle"}))


def start(fid):
    row = _row(fid)
    cache = _cache_path(fid, row)
    if cache.exists():
        return status(fid)
    with _lock:
        if _jobs.get(fid, {}).get("status") in ("downloading", "transcribing"):
            return dict(_jobs[fid])
        _jobs[fid] = {"status": "downloading", "progress": 0}
    threading.Thread(target=_run, args=(fid, str(row["path"]), cache), daemon=True).start()
    return {"status": "downloading", "progress": 0}


def _ensure_model(fid):
    MODEL_DIR.mkdir(parents=True, exist_ok=True)
    missing = [name for name in FILES if not (MODEL_DIR / name).exists()]
    if not missing:
        return
    with requests.Session() as session:
        session.headers["User-Agent"] = "FileMind"
        for index, name in enumerate(missing):
            out = MODEL_DIR / name
            part = out.with_name(name + ".part")
            with session.get(f"https://huggingface.co/{REPO}/resolve/main/{name}", stream=True, timeout=90) as response:
                response.raise_for_status()
                with part.open("wb") as dest:
                    for chunk in response.iter_content(1 << 20):
                        dest.write(chunk)
            part.replace(out)
            with _lock:
                _jobs[fid] = {"status": "downloading", "progress": round((index + 1) / len(missing), 2)}


def _gpu() -> bool:
    """Speech models use the NVIDIA GPU whenever it works; otherwise the CPU."""
    try:
        import torch
        return embedder._cuda_works(torch)
    except Exception:
        return False


def _run(fid, path, cache):
    global _model
    try:
        with _engine_lock:
            _ensure_model(fid)
            with _lock:
                _jobs[fid] = {"status": "transcribing"}
            if _model is None:
                from faster_whisper import WhisperModel
                cuda = _gpu()
                _model = WhisperModel(str(MODEL_DIR), device="cuda" if cuda else "cpu",
                                      compute_type="float16" if cuda else "int8", local_files_only=True)
            segments, info = _model.transcribe(path, beam_size=5, vad_filter=True, task="transcribe")
            lines = [{"start": round(segment.start, 2), "end": round(segment.end, 2), "text": segment.text.strip()}
                     for segment in segments if segment.text.strip()]
            result = {"language": info.language, "segments": lines, "text": " ".join(line["text"] for line in lines)}
            cache.write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
        with _lock:
            _jobs[fid] = {"status": "done", **result}
    except Exception as exc:
        with _lock:
            _jobs[fid] = {"status": "error", "error": f"{type(exc).__name__}: {exc}"}
    finally:
        _schedule_unload()


def unload_if_idle(now=None, idle=None) -> bool:
    """Frees the transcription model after ten idle minutes."""
    global _model
    now = time.monotonic() if now is None else now
    limit = IDLE_SECONDS if idle is None else idle
    if not _engine_lock.acquire(blocking=False):          # a transcription is running
        return False
    try:
        if _model is None or now - _model_used < limit:
            return False
        _model = None
    finally:
        _engine_lock.release()
    embedder._release_memory()
    return True


def _schedule_unload():
    global _whisper_timer, _model_used
    _model_used = time.monotonic()
    if _whisper_timer is not None:
        _whisper_timer.cancel()
    _whisper_timer = threading.Timer(IDLE_SECONDS + 1, unload_if_idle)
    _whisper_timer.daemon = True
    _whisper_timer.start()


def matches(query, limit=80):
    """Search completed local transcripts only. Ignore stale and half-written caches."""
    needle = " ".join(query.casefold().split())
    if not needle:
        return
    for row in db.conn().execute("SELECT id,size,mtime FROM files WHERE kind='audio' AND status='done' ORDER BY mtime DESC"):
        try:
            path = _cache_path(row["id"], row)
            if not path.is_file():
                continue
            segments = json.loads(path.read_text(encoding="utf-8"))["segments"]
            for segment in segments:
                text = segment["text"]
                if needle in " ".join(text.casefold().split()):
                    yield row["id"], float(segment["start"]), float(segment["end"]), text
                    limit -= 1
                    if limit <= 0:
                        return
        except (OSError, ValueError, KeyError, TypeError, AttributeError):
            continue
