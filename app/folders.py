"""What the Folders page knows about a folder besides its files: whether someone is working in it, and whether it only holds what
came with a program. Work is new or changed files on several days and files that were opened; a big download is not work."""
import os
import time

import numpy as np

from . import autoprojects, db, leftout, opened

# Folders a program or a developer's tools fill by themselves.
_MACHINE = leftout._ADDONS | {".git", ".venv", "venv", "__pycache__", "obj", "cache", ".cache", "thumbs", "thumbnails", "licenses",
                              "third_party_licenses", "tokenizer", "tokenizers", "checkpoints", "_loaded_queue_cache", "site_packages"}
_state = {"key": None, "cards": []}


def _came_with_program(path: str, suggested: list[str]) -> bool:
    at = leftout.norm(path)
    return any(p in _MACHINE or p.startswith(".") or p.endswith("_tokenizer") for p in at.split(os.sep)) or any(at == s or at.startswith(s + os.sep) for s in suggested)


def cards(generation, where, scan) -> list[dict]:
    """The folders with days, lately, now, opened and program added. scan() gives [{path, files, covers, latest, _when}]."""
    seen_files = opened.times()
    day = int(time.time() // 3600)
    key = (generation, where, day, len(seen_files), max(seen_files.values(), default=0))
    if generation is not None and _state["key"] == key:
        return _state["cards"]
    looked: dict[str, list[float]] = {}
    if seen_files:
        c, ids = db.conn(), list(seen_files)
        for s in range(0, len(ids), 900):
            part = ids[s:s + 900]
            for r in c.execute(f"SELECT id, path FROM files WHERE id IN ({','.join('?' * len(part))})", part):
                looked.setdefault(os.path.normcase(os.path.dirname(r["path"])), []).append(seen_files[r["id"]])
    suggested = [leftout.norm(f["path"]) for f in leftout.overview()["suggested"]]
    now, out = time.time(), []
    for g in scan():
        times = np.sort(np.asarray(g["_when"], dtype=float))
        times = times[(times > 631152000) & (times < now + 86400)]           # 1980 and the future are not dates
        at = looked.get(os.path.normcase(g["path"]), [])
        days, lately, is_now = autoprojects._activity(times, at, now) if len(times) or at else (0, 0.0, False)
        program = _came_with_program(g["path"], suggested)
        out.append({k: v for k, v in g.items() if k != "_when"} |
                   {"days": days, "lately": lately, "now": is_now and not program, "opened": max(at, default=0), "program": program})
    _state.update(key=key, cards=out)
    return out
