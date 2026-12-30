"""On-demand, local multilingual speech transcription for indexed audio files."""
import json
import os
import threading
import time
from functools import lru_cache
from pathlib import Path


from . import db, tiny_asr

_lock = threading.Lock()
_engine_lock = threading.Lock()
_jobs = {}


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
        _jobs[fid] = {"status": "transcribing"}
    threading.Thread(target=_run, args=(fid, str(row["path"]), cache), daemon=True).start()
    return {"status": "transcribing"}


def _segments(path, lang):
    import av
    import numpy as np
    # Keep the decoder input bounded even on multi-hour audio files.
    pending = bytearray()
    offset = 0
    def consume():
        nonlocal offset
        samples = np.frombuffer(bytes(pending), dtype=np.float32)
        pending.clear()
        words = tiny_asr.read(lang, samples, 4, timed=True)
        for i in range(0, len(words), 12):
            part = words[i:i+12]
            yield {"start": round(offset + part[0]["start"], 2),
                   "end": round(offset + part[-1]["end"], 2),
                   "text": " ".join(w["text"] for w in part).strip()}
        offset += len(samples) / 16000
    with av.open(path) as audio:
        convert = av.AudioResampler(format="flt", layout="mono", rate=16000)
        from itertools import chain
        for frame in chain(audio.decode(audio=0), [None]):
            for block in convert.resample(frame):
                pending.extend(block.to_ndarray().tobytes())
                if len(pending) >= 16000 * 4 * 28:
                    yield from consume()
        if pending:
            yield from consume()


def _run(fid, path, cache):
    try:
        with _engine_lock:
            with _lock:
                _jobs[fid] = {"status": "transcribing"}
            lang = os.environ.get("FILEMIND_ASR_LANGUAGE", "en")
            lines = list(_segments(path, lang))
            result = {"language": lang, "segments": lines, "text": " ".join(line["text"] for line in lines)}
            temp = cache.with_suffix(".partial")
            temp.write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
            temp.replace(cache)
        with _lock:
            _jobs.pop(fid, None)
    except Exception as exc:
        with _lock:
            _jobs[fid] = {"status": "error", "error": f"{type(exc).__name__}: {exc}"}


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
