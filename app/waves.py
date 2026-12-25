"""The shape of a sound, kept with the file, so a page of sounds comes with its waveforms and none of them has to change later.

files.wave = "size:mtime|<one character per bar, 0-z>". It counts only while the file is as it was."""
import json
import time

from . import db

BARS = 48
_LEVELS = "0123456789abcdefghijklmnopqrstuvwxyz"


def _key(size, mtime) -> str:
    return f"{size}:{int(mtime or 0)}"


def _file(fid: int, size, mtime):
    folder = db.DATA_DIR / "waves"
    folder.mkdir(exist_ok=True)
    return folder / f"{fid}_{size}_{int(mtime)}_v2.json"


def pack(peaks) -> str:
    return "".join(_LEVELS[max(0, min(35, round(float(p) * 35)))] for p in peaks)


def shown(row) -> str | None:
    key, _, bars = (row["wave"] or "").partition("|")
    return bars if bars and key == _key(row["size"], row["mtime"]) else None


def read(fid: int, size, mtime) -> dict | None:
    try:
        return json.loads(_file(fid, size, mtime).read_text())
    except (OSError, ValueError):
        return None


def keep(fid: int, size, mtime, wave: dict) -> None:
    _file(fid, size, mtime).write_text(json.dumps(wave))
    c = db.conn()
    c.execute("UPDATE files SET wave=? WHERE id=?", (f"{_key(size, mtime)}|{pack(wave['peaks'])}", fid))
    c.commit()


def backfill() -> int:
    """Waveforms that were made before they were kept with the file. The ones that were never made come when a sound is first seen."""
    c, done = db.conn(), 0
    rows = c.execute("SELECT id, size, mtime FROM files WHERE wave IS NULL AND kind='audio' AND status='done'").fetchall()
    for s in range(0, len(rows), 400):
        found = [(f"{_key(r['size'], r['mtime'])}|{pack(w['peaks'])}", r["id"]) for r in rows[s:s + 400]
                 if (w := read(r["id"], r["size"], r["mtime"])) and w.get("peaks")]
        c.executemany("UPDATE files SET wave=? WHERE id=?", found)
        c.commit()
        done += len(found)
        time.sleep(0.02)
    return done
