"""On-demand, local multilingual speech transcription for indexed audio files."""
import json
import os
import threading
import time
from functools import lru_cache
from pathlib import Path


from . import db, embedder

REPO = "Systran/faster-whisper-small"          # the one speech model: live words, final text and file transcription
MODEL_DIR = embedder._MODELS / "faster-whisper-small"
IDLE_SECONDS = 300                                  # the speech model is released after this long unused (it is used rarely)
FILES = ("config.json", "model.bin", "tokenizer.json", "vocabulary.txt")
_lock = threading.Lock()
_engine_lock = threading.Lock()                     # one file is transcribed at a time
_load_lock = threading.Lock()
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
    return folder / _cache_name(fid, row)


def _cache_name(fid, row):
    return f"{fid}_{row['size']}_{int(row['mtime'])}.json"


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
    import requests     # only for this download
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


def model():
    """The one speech model, loaded when first needed. Files and live dictation share it, so its memory is paid for once."""
    global _model
    with _load_lock:
        if _model is None:
            from faster_whisper import WhisperModel
            cuda = _gpu()
            _model = WhisperModel(str(MODEL_DIR), device="cuda" if cuda else "cpu",
                                  compute_type="float16" if cuda else "int8", local_files_only=True)
        _touch()
        return _model


def _run(fid, path, cache):
    try:
        with _engine_lock:
            _ensure_model(fid)
            with _lock:
                _jobs[fid] = {"status": "transcribing"}
            segments, info = model().transcribe(path, beam_size=5, vad_filter=True, task="transcribe")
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
        _touch()


def unload_if_idle(now=None, idle=None) -> bool:
    """Frees the speech model (about a gigabyte) once nobody has used it for a while."""
    global _model
    now = time.monotonic() if now is None else now
    limit = IDLE_SECONDS if idle is None else idle
    if not _engine_lock.acquire(blocking=False):          # a transcription is running
        return False
    try:
        with _load_lock:
            if _model is None or now - _model_used < limit:
                return False
            _model = None
    finally:
        _engine_lock.release()
    embedder._release_memory()
    return True


def _touch():
    """Notes that the model was used. One timer at a time looks after the unloading; live dictation calls this often."""
    global _whisper_timer, _model_used
    _model_used = time.monotonic()
    if _whisper_timer is None:
        _arm(IDLE_SECONDS + 1)


def _arm(seconds):
    global _whisper_timer
    _whisper_timer = threading.Timer(seconds, _check_idle)
    _whisper_timer.daemon = True
    _whisper_timer.start()


def _check_idle():
    global _whisper_timer
    _whisper_timer = None
    if _model is not None and not unload_if_idle():
        _arm(max(30, IDLE_SECONDS + 1 - (time.monotonic() - _model_used)))


def matches(query, limit=80):
    """Search completed local transcripts only. Ignore stale and half-written caches."""
    needle = " ".join(query.casefold().split())
    if not needle:
        return
    folder = db.DATA_DIR / "transcripts"
    try:                                                  # one look at the folder instead of one per sound file
        written = {e.name: e.stat().st_mtime_ns for e in os.scandir(folder)}
    except OSError:
        return
    if not written:
        return
    for row in db.conn().execute("SELECT id,size,mtime FROM files WHERE kind='audio' AND status='done' ORDER BY mtime DESC"):
        name = _cache_name(row["id"], row)
        if name not in written:
            continue
        for start, end, text, plain in _lines(str(folder / name), written[name]):
            if needle in plain:
                yield row["id"], start, end, text
                limit -= 1
                if limit <= 0:
                    return


@lru_cache(maxsize=2048)
def _lines(path: str, written: int) -> tuple:
    """(start, end, text, text as it is searched) for one transcript. A half-written or broken one has no lines."""
    out = []
    try:
        for segment in json.loads(Path(path).read_text(encoding="utf-8"))["segments"]:
            text = segment["text"]
            out.append((float(segment["start"]), float(segment["end"]), text, " ".join(text.casefold().split())))
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        pass
    return tuple(out)
