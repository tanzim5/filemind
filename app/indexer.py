"""Folder scanning + background embedding job."""
import collections
import contextlib
import os
import threading
import time
import traceback
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import numpy as np

import json

from . import colors, embedder, extract, hide, leftout, looks, media_meta, memory, prompts, runtime, sequences, tiny
from .db import DATA_DIR, conn

# Caches and package folders, which hold a program's own files and never a person's pictures.
# On one real Desktop this is 44% of everything on disk: 211,000 files down to 119,000.
# Names that someone might genuinely use for their own work (build, dist, out, bin, render) are
# deliberately left out: being thorough matters more here than the extra second.
SKIP_DIRS = {"node_modules", ".git", "__pycache__", "$RECYCLE.BIN", "System Volume Information",
             ".venv", "venv", "site-packages", "AppData", "Pods", "obj", "_internal",
             ".next", ".nuxt", ".cache", ".gradle", ".vs", ".idea", ".tox", ".mypy_cache",
             ".pytest_cache", ".nuget", ".cargo", ".rustup", ".npm", ".conda", ".terraform",
             ".svn", ".hg", ".ipynb_checkpoints"}

# Folders a packaging tool made and named after the thing it packaged: numpy-2.5.3.dist-info,
# pillow.egg-info. Their licences and sample data were turning up in search results.
SKIP_SUFFIXES = (".dist-info", ".egg-info", ".app", ".framework")
SKIP_FILES = {"desktop.ini", "thumbs.db", ".ds_store"}
SKIP_EXT = {".crdownload", ".part", ".tmp", ".partial"}   # unfinished downloads

MEDIA_KINDS = ("image", "video", "audio", "doc", "text")   # things with something to look at, listen to or read
MIN_BYTES = 4096                              # skip empty / stub files

state = {
    "running": False, "stop": False, "root_id": None, "root": None,
    "phase": "idle", "total": 0, "done": 0, "errors": 0, "current": "", "started": 0.0,
    "message": "", "device": "", "rate": 0.0, "eta": 0,   # seconds per file, seconds left (estimates)
}
PREP_WORKERS = {"quiet": 1, "balanced": 3, "fast": 4}    # files decoded at the same time (the CPU side of indexing)
_speed = os.environ.get("FILEMIND_INDEX_SPEED", "balanced")


def speed() -> str:
    return _speed if _speed in PREP_WORKERS else "balanced"


def set_speed(level: str) -> str:
    global _speed
    if level not in PREP_WORKERS:
        raise ValueError("level must be quiet, balanced or fast")
    _speed = level
    return _speed


COMMIT_SECONDS = 4.0                          # newly read files become searchable at least this often
_thread: threading.Thread | None = None

# Cache of every vector, kept in one matrix for search. It is updated in place: a file that has just
# been read is appended, a file that has gone is swapped out of its row. Rebuilding all of it read
# 50 MB from the database and took about 170 ms, and that happened every few seconds while indexing.
_cache = {"ids": None, "mat": None, "buf": None, "pos": {}, "n": 0, "dim": None, "dirty": True}
_cache_lock = threading.Lock()


def invalidate():
    _cache["dirty"] = True


def _present_ids(c) -> list[int]:
    """The ids that carry an embedding, read from the partial index so the embeddings stay on disk."""
    sql = "SELECT id FROM files WHERE status='done' AND vec IS NOT NULL"
    try:
        # As one row: thousands of them would each wait their turn behind the model that is loading at start-up.
        return json.loads(c.execute("SELECT json_group_array(id) FROM files INDEXED BY idx_files_vec_present"
                                    " WHERE status='done' AND vec IS NOT NULL").fetchone()[0])
    except Exception:
        return [r[0] for r in c.execute(sql)]


def _vec_rows(c, ids):
    for start in range(0, len(ids), 500):
        chunk = ids[start:start + 500]
        yield from c.execute(
            f"SELECT id, vec FROM files WHERE id IN ({','.join('?' for _ in chunk)})", chunk)


def _reserve(rows: int):
    """Grows the backing store, leaving room so the next files read do not force another copy."""
    buf, n, dim = _cache["buf"], _cache["n"], _cache["dim"]
    if buf is not None and n + rows <= len(buf):
        return
    want = max(n + rows, int((len(buf) if buf is not None else 0) * 1.3) + 512)
    bigger = np.empty((want, dim), dtype=np.float32)
    if buf is not None and n:
        bigger[:n] = buf[:n]
    _cache["buf"] = bigger


def _append(c, ids: list[int]):
    if not ids:
        return
    _reserve(len(ids))
    buf, n, dim, pos = _cache["buf"], _cache["n"], _cache["dim"], _cache["pos"]
    order = _cache["ids"]
    for fid, blob in _vec_rows(c, ids):
        if blob is None or len(blob) != dim * 4 or fid in pos:
            continue
        buf[n] = np.frombuffer(blob, dtype=np.float32)
        pos[fid] = n
        order.append(fid)
        n += 1
    _cache["n"] = n


def _drop(ids: list[int]):
    """Swap-remove, so forgetting a file costs one row copy instead of rebuilding the matrix."""
    buf, pos, order = _cache["buf"], _cache["pos"], _cache["ids"]
    n = _cache["n"]
    for fid in ids:
        row = pos.pop(fid, None)
        if row is None:
            continue
        n -= 1
        if row != n:
            buf[row] = buf[n]
            moved = order[n]
            order[row] = moved
            pos[moved] = row
        order.pop()
    _cache["n"] = n


def _rebuild(c, ids: list[int]):
    data, dim = bytearray(), None
    kept = []
    for fid, blob in _vec_rows(c, ids):
        if blob is None:
            continue
        if dim is None:
            if not len(blob) or len(blob) % 4:
                raise ValueError("Inconsistent embedding dimensions")
            dim = len(blob) // 4
        elif len(blob) != dim * 4:
            continue                      # a stale vector from an older model: left out, not fatal
        kept.append(fid)
        data.extend(blob)
    dim = dim or 768
    _cache.update(dim=dim, buf=None, n=0, pos={}, ids=[])
    _reserve(len(kept))
    if kept:
        _cache["buf"][:len(kept)] = np.frombuffer(data, dtype=np.float32).reshape(len(kept), dim)
    _cache.update(n=len(kept), ids=kept, pos={fid: i for i, fid in enumerate(kept)})


def matrix():
    """(ids, matrix) for every embedded file. Rows are in no particular order; callers index by position."""
    with _cache_lock:
        if not _cache["dirty"] and _cache["mat"] is not None:
            return _cache["ids_arr"], _cache["mat"]
        # Mark clean before reading so an invalidation during the scan survives.
        _cache["dirty"] = False
        try:
            c = conn()
            present = _present_ids(c)
            pos = _cache["pos"]
            if _cache["buf"] is None or _cache["dim"] is None:
                _rebuild(c, present)
            else:
                wanted = set(present)
                gone = [fid for fid in _cache["ids"] if fid not in wanted]
                fresh = [fid for fid in present if fid not in pos]
                # A wholesale change (a folder forgotten, the model replaced) is cheaper to redo than to patch.
                if len(gone) + len(fresh) > max(512, len(present) // 3):
                    _rebuild(c, present)
                else:
                    _drop(gone)
                    _append(c, fresh)
            n = _cache["n"]
            _cache["mat"] = _cache["buf"][:n]
            _cache["ids_arr"] = np.asarray(_cache["ids"], dtype=int)
            return _cache["ids_arr"], _cache["mat"]
        except Exception:
            _cache.update(dirty=True, buf=None, mat=None, pos={}, n=0, ids=[], dim=None)
            raise


def _register_sequence(c, root_id: int, info: dict, seen: set) -> bool:
    """One row for a whole sequence: its first frame is the path, the size and time cover every frame."""
    frames = sequences.frame_paths(info)
    try:
        stats = [os.stat(f) for f in frames]
    except OSError:
        return False
    info["stamp"] = f"{sum(s.st_size for s in stats)}:{max(s.st_mtime for s in stats)}"
    size, mtime = sum(s.st_size for s in stats), max(s.st_mtime for s in stats)
    first = frames[0]
    text = json.dumps(info, sort_keys=True)
    name = sequences.pattern(info)
    width = height = None
    if info["ext"].lower() not in sequences.FFMPEG_ONLY:
        try:
            from PIL import Image
            with Image.open(first) as im:
                width, height = im.size
        except Exception:
            pass
    row = c.execute("SELECT id, seq_json, fps FROM files WHERE path=?", (first,)).fetchone()
    if row is None:
        c.execute("INSERT INTO files(root_id,path,parent,name,ext,kind,size,mtime,status,width,height,duration,fps,codec,seq_json) "
                  "VALUES(?,?,?,?,?,'video',?,?,'pending',?,?,?,?,'sequence',?)",
                  (root_id, first, os.path.normcase(os.path.dirname(first)), name, info["ext"].lower(), size, mtime,
                   width, height, sequences.span(info) / sequences.DEFAULT_FPS, sequences.DEFAULT_FPS, text))
    elif row["seq_json"] != text:
        c.execute("UPDATE files SET kind='video', name=?, ext=?, size=?, mtime=?, status='pending', vec=NULL, width=?, height=?, "
                  "duration=?, fps=COALESCE(NULLIF(fps, 0), ?), codec='sequence', seq_json=? WHERE id=?",
                  (name, info["ext"].lower(), size, mtime, width, height, sequences.span(info) / (row["fps"] or sequences.DEFAULT_FPS),
                   sequences.DEFAULT_FPS, text, row["id"]))
    seen.add(first)
    return True


def _keep_marks(c, info: dict, frame_ids: list[int]):
    """Frames that were listed one by one become one item. What was said about any of them now goes for all of them."""
    row = c.execute("SELECT id FROM files WHERE path=?", (sequences.frame_paths(info)[0],)).fetchone()
    others = [i for i in frame_ids if row and i != row["id"]]
    for start in range(0, len(others), 500):
        part = others[start:start + 500]
        marks = ",".join("?" * len(part))
        for table, column in (("project_files", "project_id"), ("file_tags", "tag"), ("file_labels", "label")):
            c.execute(f"INSERT OR IGNORE INTO {table}({column}, file_id) SELECT DISTINCT {column}, ? FROM {table} WHERE file_id IN ({marks})",
                      (row["id"], *part))


_prefs_path = DATA_DIR / "indexing.json"


def _preferences():
    try:
        return json.loads(_prefs_path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


_prefs = _preferences()
_last_cpu = None
_next_check = 0.0


def configure_workspace(body):
    global _prefs
    if "exclude" in body:
        excluded = sorted({x.strip().casefold() for x in body["exclude"].split(";")
                           if x.strip() and not any(ch in x for ch in "/\\:")})
        prefs = {"exclude": excluded, "yield": bool(body.get("yield"))}
        tmp = _prefs_path.with_suffix(".tmp")
        tmp.write_text(json.dumps(prefs), encoding="utf-8")
        tmp.replace(_prefs_path)
        _prefs = prefs
    return {"exclude": "; ".join(_prefs.get("exclude", [])), "yield": bool(_prefs.get("yield"))}


def _excluded(path, root):
    if leftout.is_out(os.path.dirname(path)):
        return True
    if not _prefs.get("exclude"):
        return False
    parts = Path(os.path.relpath(path, root)).parts[:-1]
    return any(part.casefold() in _prefs["exclude"] for part in parts)


def _busy():
    """Sample Windows CPU only while processing a queue, never while idle."""
    global _last_cpu
    if os.name != "nt":
        return False
    import ctypes
    idle, kernel, user = (ctypes.c_ulonglong() for _ in range(3))
    if not ctypes.windll.kernel32.GetSystemTimes(*(ctypes.byref(v) for v in (idle, kernel, user))):
        return False
    old = _last_cpu
    _last_cpu = idle.value, kernel.value + user.value
    return old is not None and _last_cpu[1] > old[1] and idle.value-old[0] < .1*(_last_cpu[1]-old[1])


def _yield_if_busy(c):
    global _next_check
    if not _prefs.get("yield") or time.monotonic() < _next_check:
        return
    paused = False
    while _prefs.get("yield") and not state["stop"] and _busy():
        if not paused:
            c.commit()
            invalidate()
            state.update(phase="paused", message="Waiting for CPU usage to fall")
            paused = True
        time.sleep(2)
    state.update(phase="embedding")
    _next_check = time.monotonic() + 2


_FILE_LINKS = ("project_files", "proposed_names", "file_tags", "file_labels", "moments", "moment_runs", "space_dismissals", "file_keywords")


removal_epoch = 0


def drop_files(c, where: str, args: tuple = (), previews: list | None = None) -> int:
    """Remove indexed metadata and derived previews only, never the source paths.
    previews: a list to put the preview files in instead of deleting them, for a removal that can still be undone."""
    global removal_epoch
    rows = c.execute(f"SELECT id, thumb, seq_json, fps FROM files WHERE {where}", args).fetchall()
    if not rows:
        return 0
    for table in _FILE_LINKS:
        c.execute(f"DELETE FROM {table} WHERE file_id IN (SELECT id FROM files WHERE {where})", args)
    c.execute(f"DELETE FROM files WHERE {where}", args)
    c.commit()                                        # what Discover and Duplicates keep leaves these files out by itself
    invalidate()
    removal_epoch += 1
    ids = {r["id"] for r in rows}
    cached = set()
    for row in rows:
        name = row["thumb"]
        if name and Path(name).name == name and name not in (".", ".."):
            cached.add(extract.THUMB_DIR / name)
        if row["seq_json"] and (info := sequences.load(row["seq_json"])):
            cached.add(sequences.proxy_path(info, row["fps"] or sequences.DEFAULT_FPS))
    from . import db
    for directory, pattern in (("momentframes", "*.jpg"), ("transcripts", "*.json"), ("proxies", "mov-*.mp4")):
        for path in (db.DATA_DIR / directory).glob(pattern):
            prefix = path.name.removeprefix("mov-").split("_", 1)[0]
            if prefix.isdecimal() and int(prefix) in ids:
                cached.add(path)
    if previews is not None:
        previews += cached
    else:
        delete_previews(cached)
    return len(rows)


def delete_previews(paths) -> None:
    for path in paths:
        try:
            path.unlink(missing_ok=True)
        except OSError:
            pass  # A preview may still be in use by the viewer.


def _rows_at(c, root_id: int, paths) -> list:
    """The files of a folder that sit at the given paths, or anywhere below them when a path was a folder."""
    out = []
    for start in range(0, len(paths), 200):
        some = [os.path.normpath(p) for p in paths[start:start + 200]]
        tests, args = [], [root_id]
        for p in some:
            tests.append("path=? COLLATE NOCASE OR path LIKE ? ESCAPE '^'")
            args += [p, p.replace("^", "^^").replace("%", "^%").replace("_", "^_") + os.sep + "%"]
        out += c.execute(f"SELECT id, path FROM files WHERE root_id=? AND ({' OR '.join(tests)})", args).fetchall()
    return out


def prune_missing(c, paths=None, gone=None):
    """Confirm absence on an accessible root, including after a missed watcher event. With `paths` only those are
    looked at, which is what a deletion the app was just told about needs; without, every indexed file is.
    The ids that were forgotten are added to `gone` when a list is given."""
    removed = 0
    for root in c.execute("SELECT id, path FROM roots").fetchall():
        base = Path(root["path"])
        if not base.is_dir():
            continue
        missing = []
        rows = c.execute("SELECT id, path FROM files WHERE root_id=?", (root["id"],)) if paths is None else _rows_at(c, root["id"], paths)
        for row in rows:
            try:
                os.stat(row["path"])
            except FileNotFoundError:
                if not _excluded(row["path"], base):
                    missing.append((row["id"], row["path"]))
            except OSError:
                continue
        if not missing or not base.is_dir():
            continue
        with c:
            c.execute("CREATE TEMP TABLE IF NOT EXISTS vanished(id INTEGER PRIMARY KEY, path TEXT)")
            c.execute("DELETE FROM vanished")
            c.executemany("INSERT INTO vanished VALUES (?,?)", missing)
            removed += drop_files(c, "(id,path) IN (SELECT id,path FROM vanished)")
        if gone is not None:
            gone.extend(fid for fid, _ in missing)
    return removed


def _walk(root: str, excluded: set, skipped: list, only: dict | None = None):
    """Like os.walk, but it keeps the directory entries. On Windows those already carry the size and
    times, so the scanner gets them for nothing instead of asking the disk again for every file.
    With `only` ({folder: whether to look deeper}) it looks just there."""
    stack = [root] if only is None else [f for f in only if _reachable(root, f, excluded)]
    flat = set() if only is None else {f for f in stack if not only[f]}
    data_dir = os.path.normcase(str(DATA_DIR))
    while stack:
        here = stack.pop()
        try:
            with os.scandir(here) as it:
                entries = list(it)
        except OSError:
            skipped.append(os.path.normcase(here))
            continue
        if {"index.db", "thumbs"} <= {e.name for e in entries}:        # what another copy of File Mind keeps: thousands of previews
            continue
        files = []
        for e in entries:
            try:
                is_dir = e.is_dir(follow_symlinks=False)
            except OSError:
                continue
            if not is_dir:
                files.append(e)
                continue
            if here in flat:
                continue
            if e.name.casefold() == ".filemind-catalogue" or e.name in SKIP_DIRS or os.path.normcase(e.path) == data_dir:
                continue
            if e.name.casefold().endswith(SKIP_SUFFIXES):
                continue
            if excluded and e.name.casefold() in excluded or leftout.is_out(e.path) and not leftout.stays_below(e.path):
                skipped.append(os.path.normcase(e.path))
                continue
            stack.append(e.path)
        yield here, files


def _reachable(root: str, folder: str, excluded: set) -> bool:
    """Whether a walk from the top would have come to this folder."""
    inside = os.path.relpath(folder, root)
    if inside.startswith("..") or os.path.isabs(inside):
        return False
    if inside == ".":
        return True
    here, data_dir = root, os.path.normcase(str(DATA_DIR))
    for name in Path(inside).parts:
        here = os.path.join(here, name)
        low = name.casefold()
        if low == ".filemind-catalogue" or name in SKIP_DIRS or low.endswith(SKIP_SUFFIXES) or low in excluded or os.path.normcase(here) == data_dir:
            return False
        if os.path.isdir(os.path.join(here, "thumbs")) and os.path.isfile(os.path.join(here, "index.db")):
            return False
        if leftout.is_out(here) and not leftout.stays_below(here):
            return False
    return True


def scan(root_id: int, root: str, only: dict | None = None) -> int:
    """Walk the folder, register new/changed files, drop vanished ones. Returns file count.
    With `only`, just those folders inside it are looked at; everything else stays as it is."""
    c = conn()
    seen = set()
    excluded = set(_prefs.get("exclude", []))
    skipped = []
    # One read of what this folder already holds, instead of a query per file on disk.
    held = "SELECT id, path, mtime, size, status, thumb, seq_json FROM files WHERE root_id=?"
    known = {r["path"]: r for r in c.execute(held, (root_id,))} if only is None else {}
    for dirpath, entries in _walk(root, excluded, skipped, only):
        if only is not None:
            known.update((r["path"], r) for r in c.execute(held + " AND parent=?", (root_id, os.path.normcase(dirpath))))
        if leftout.is_out(dirpath):                   # only here on the way to a folder inside it that stays
            seen.update(e.path for e in entries)
            continue
        members = set()
        names = [e.name for e in entries]
        for info in sequences.detect(names):          # thousands of numbered frames become one item
            info["dir"] = dirpath
            first = known.get(os.path.join(dirpath, sequences.frame_name(info, info["first"])))
            already = first is not None and sequences.same_numbering(sequences.load(first["seq_json"]), info)
            sure = sequences.verify(info, already)
            info.pop("check", None)                   # how it was recognised, not part of what it is
            if sure and _register_sequence(c, root_id, info, seen):
                frames = {sequences.frame_name(info, n) for n in range(info["first"], info["last"] + 1)}
                members.update(frames)
                if not already:
                    _keep_marks(c, info, [known[p]["id"] for f in frames if (p := os.path.join(dirpath, f)) in known])
        parent = os.path.normcase(dirpath)
        for e in entries:
            fn = e.name
            if fn in members:
                continue
            low = fn.lower()
            ext = os.path.splitext(fn)[1].lower()
            if low in SKIP_FILES or ext in SKIP_EXT:
                continue
            kind = extract.kind_of(ext)
            if kind not in MEDIA_KINDS:
                continue                      # zips, installers, code... are not indexed
            p = e.path
            try:
                st = e.stat()
            except OSError:
                seen.add(p)
                continue
            if st.st_size < MIN_BYTES:
                continue
            seen.add(p)
            row = known.get(p)
            if row is None:
                c.execute(
                    "INSERT INTO files(root_id,path,parent,name,ext,kind,size,mtime,status) VALUES(?,?,?,?,?,?,?,?,'pending')",
                    (root_id, p, parent, fn, ext, kind, st.st_size, st.st_mtime))
            elif row["mtime"] != st.st_mtime or row["size"] != st.st_size:
                c.execute("UPDATE files SET mtime=?, size=?, parent=?, status='pending', vec=NULL, width=NULL, height=NULL, "
                          "duration=NULL, fps=NULL, codec=NULL, tw=NULL, th=NULL WHERE id=?",
                          (st.st_mtime, st.st_size, parent, row["id"]))
                if row["thumb"]:                  # named after the path, so it has to go for a new one to be made
                    with contextlib.suppress(OSError):
                        (extract.THUMB_DIR / row["thumb"]).unlink(missing_ok=True)
    # Exclusion pauses indexing. Preserve existing tags, memberships and offline folders.
    protected = tuple(os.path.join(p, "") for p in skipped)
    gone = [r["id"] for path, r in known.items() if path not in seen
            and not os.path.normcase(path).startswith(protected)]
    if not os.path.isdir(root):
        c.rollback()
        return 0
    for offset in range(0, len(gone), 500):
        batch = gone[offset:offset + 500]
        drop_files(c, "id IN (" + ",".join("?" for _ in batch) + ")", tuple(batch))
    c.commit()
    invalidate()
    return len(seen)


def _run(root_id: int, root: str, only: dict | None = None):
    c = conn()
    try:
        state.update(phase="scanning", message="Scanning folder…", done=0, errors=0, total=0)
        scan(root_id, root, only)
        hide.classify(conn())
        c.execute("UPDATE files SET status='pending', error=NULL WHERE root_id=? AND status='error' AND "
                  "(error LIKE '%CUDA%' OR error LIKE '%out of memory%' OR "              # blamed on the GPU, not the file
                  "(seq_json IS NOT NULL AND path LIKE '%.exr' AND error LIKE 'Could not be decoded (%'))",  # before layers
                  (root_id,))
        c.commit()
        pending = c.execute(
            "SELECT id, path, name, kind, seq_json FROM files WHERE root_id=? AND status='pending' "
            "ORDER BY CASE kind WHEN 'image' THEN 0 WHEN 'doc' THEN 1 WHEN 'text' THEN 1 WHEN 'audio' THEN 2 ELSE 3 END, "
            "mtime DESC, id",                 # recent files first: they're the ones people look for
            (root_id,)).fetchall()
        pending = [r for r in pending if not _excluded(r["path"], root)]
        # regenerate thumbnails made by older versions (different size); not for the sake of one new file
        whole = only is None
        for r in c.execute("SELECT id, path, kind, thumb FROM files WHERE root_id=? AND status='done' "
                           "AND kind IN ('image','video')", (root_id,)).fetchall() if whole else ():
            p = Path(r["path"])
            if r["thumb"] != extract._thumb_path(p).name and not _excluded(p, root) and p.exists():
                t = extract.make_thumb(p, r["kind"])
                if t:
                    tw, th = extract.thumb_size(t) or (None, None)
                    c.execute("UPDATE files SET thumb=?, tw=?, th=? WHERE id=?", (t, tw, th, r["id"]))
        for r in c.execute("SELECT id, path, kind FROM files WHERE root_id=? AND status='done' "
                           "AND kind IN ('doc','text','code') AND (thumb IS NULL OR thumb='')", (root_id,)).fetchall() if whole else ():
            p = Path(r["path"])
            t = extract.make_thumb(p, r["kind"]) if not _excluded(p, root) and p.exists() else None
            if t:
                tw, th = extract.thumb_size(t) or (None, None)
                c.execute("UPDATE files SET thumb=?, tw=?, th=? WHERE id=?", (t, tw, th, r["id"]))
        c.commit()
        if not pending:                       # nothing new: finish quietly, no model load, no banner
            state.update(phase="idle", message="Up to date.")
            return
        state.update(phase="loading", total=len(pending), message="Loading the embedding model…")
        embedder.get_model()
        state.update(phase="embedding", device=embedder.DEVICE, rate=0.0, eta=0,
                     message=f"Embedding files on {embedder.DEVICE or 'this computer'}…")
        # A GPU gains a lot from batching images; a CPU does not (8 images took exactly 8x one image), and batching
        # there only makes progress jump in big steps, so on a CPU every file goes through on its own.
        batch = 1 if embedder.ON_CPU else 8
        t_begin, last_commit = time.time(), time.time()
        if runtime.ACCEL == "cuda" and embedder.DEVICE == "CPU":
            print("File Mind: CUDA PyTorch is installed but did not start on this GPU; using the CPU", flush=True)
        # CPU work (decoding, thumbnails, ffmpeg) runs on a few worker threads, a handful of files ahead of the model,
        # so the GPU is never left waiting. Database writes stay on this thread.
        def work(r):
            p = Path(r["path"])
            try:
                p.stat()
            except FileNotFoundError:
                if not os.path.isdir(root):
                    raise
                return None
            if r["seq_json"] and (info := sequences.load(r["seq_json"])):
                thumb = sequences.make_thumb(info, extract._thumb_path(p))
                if not thumb:
                    raise ValueError("No picture could be read from these frames")
                return thumb, embedder.prepare_sequence(p, info, r["name"])
            thumb = extract.make_thumb(p, r["kind"], keep=True)
            if r["kind"] in ("image", "video") and not thumb:
                raise ValueError("Could not be decoded (corrupt or unsupported)")   # hidden from the library
            facts = media_meta.probe(p, r["kind"]) if r["kind"] in ("image", "video", "audio") else None
            prep = embedder.prepare(p, r["kind"], r["name"], facts["duration"] if facts else None)
            prep["facts"] = facts
            return thumb, prep

        ahead = collections.deque()
        nxt = 0
        pool = ThreadPoolExecutor(max_workers=max(PREP_WORKERS.values()), thread_name_prefix="prep")
        try:
            while (nxt < len(pending) or ahead) and not state["stop"]:
                _yield_if_busy(c)
                if state["stop"]:
                    break
                while nxt < len(pending) and len(ahead) < 16 and sum(not f.done() for _, f in ahead) < PREP_WORKERS[speed()]:
                    ahead.append((pending[nxt], pool.submit(work, pending[nxt])))
                    nxt += 1
                # take the next file, plus the images right behind it (up to 8): they go through the model together
                group = [ahead.popleft()]
                while ahead and group[0][0]["kind"] == "image" and ahead[0][0]["kind"] == "image" and len(group) < batch:
                    group.append(ahead.popleft())
                ready = []                                # (row, thumb, prepared)
                for r, fut in group:
                    state["current"] = r["name"]
                    try:
                        got = fut.result()
                        if got is None:
                            drop_files(c, "id=? AND path=?", (r["id"], r["path"]))
                            state["done"] += 1
                        else:
                            ready.append((r, *got))
                    except Exception as e:                # keep going; one bad file must not kill the job
                        traceback.print_exc()
                        c.execute("UPDATE files SET status='error', error=? WHERE id=?", (str(e)[:300], r["id"]))
                        state["errors"] += 1
                        state["done"] += 1
                results = []                              # one (vector, mode) or an Exception per ready file
                if len(ready) > 1:
                    try:
                        results = embedder.embed_images([x[2] for x in ready])
                    except embedder.GPUError:
                        raise
                    except Exception:
                        traceback.print_exc()             # fall back to one at a time so one bad image can't sink the rest
                        results = []
                        for x in ready:
                            embedder.discard(x[2])
                        ready = [(r, t, embedder.prepare(Path(r["path"]), r["kind"], r["name"])) for r, t, _ in ready]
                if not results:
                    for r, thumb, prep in ready:
                        try:
                            results.append(embedder.embed_prepared(prep))
                        except embedder.GPUError:
                            raise
                        except Exception as e:
                            traceback.print_exc()
                            results.append(e)
                for (r, thumb, prep), res in zip(ready, results):
                    if isinstance(res, Exception):
                        c.execute("UPDATE files SET status='error', error=? WHERE id=?", (str(res)[:300], r["id"]))
                        state["errors"] += 1
                    else:
                        vec, mode = res
                        vis = r["kind"] in ("image", "video")
                        dom = extract.dominant_color(thumb) if thumb and vis else None
                        pal = _pal(thumb) if vis else None
                        tw, th = extract.thumb_size(thumb) or (None, None)
                        c.execute("UPDATE files SET vec=?, embed_mode=?, thumb=?, dom=?, pal=?, look=?, prompt=?, tw=?, th=?, status='done', error=NULL WHERE id=?",
                                  (vec.astype(np.float32).tobytes(), mode, thumb, dom, pal, _look(thumb) if vis else None, prompts.stored(r["path"], r["kind"]), tw, th, r["id"]))
                        if facts := prep.get("facts"):
                            media_meta.store(c, r["id"], facts)
                    state["done"] += 1
                if speed() == "quiet":
                    time.sleep(0.25)                      # rests the GPU between files so the fans can slow down
                now = time.time()
                if state["done"]:
                    state["rate"] = round((now - t_begin) / state["done"], 2)
                    state["eta"] = int(state["rate"] * max(state["total"] - state["done"], 0))
                if now - last_commit >= COMMIT_SECONDS or state["done"] // 20 != (state["done"] - len(group)) // 20:
                    c.commit()
                    invalidate()
                    last_commit = now
        except embedder.GPUError as e:                    # the files stay 'pending': nothing is blamed on them
            print(f"File Mind: stopping, the GPU keeps failing: {e}", flush=True)
            state.update(phase="error", stop=True, message=(
                "The graphics card reported an error (" + str(e)[:80] + "). Your progress is saved. "
                "Close File Mind completely and open it again to continue."))
        finally:
            pool.shutdown(wait=True, cancel_futures=True)
            for _, fut in ahead:                       # prepared but never embedded (stopped): drop their temp files
                if fut.done() and not fut.cancelled() and not fut.exception() and fut.result():
                    embedder.discard(fut.result()[1])
        if state["phase"] == "error":
            pass
        elif state["stop"]:
            state["message"] = "Stopped. Progress is saved; press Index to resume."
        else:
            state["message"] = "Done."
        c.commit()
        invalidate()
        _stack()
        from . import db as _db
        _db.checkpoint()          # fold the write-ahead log back in now that the writing has stopped
        if state["phase"] != "error":
            state["phase"] = "idle"
    except Exception as e:
        traceback.print_exc()
        state.update(phase="error", message=f"Failed: {e}")
    finally:
        state["running"] = False
        state["current"] = ""
        if state["phase"] != "error":
            threading.Thread(target=_afterwards, daemon=True).start()
        memory.trim_soon()
        if _queue and not state["stop"]:
            start(*_queue.pop(0))


def _stack(wait=None) -> None:
    """New takes join their stack before the page is told that indexing is over, so they don't show loose first."""
    from . import stacks
    try:
        stacks.refresh(wait)
    except Exception:
        traceback.print_exc()


def _afterwards() -> None:
    media_meta.backfill()
    tiny.backfill()
    _stack(lambda: time.sleep(0.05))
    freshen_pages()
    memory.after_work(5)


_soon: threading.Timer | None = None


def freshen_soon(seconds: float = 4.0) -> None:
    """After a click that changed what is shown: the page on screen gets its answer first. Clicks close together count as one."""
    global _soon
    if _soon is not None:
        _soon.cancel()
    _soon = threading.Timer(seconds, freshen_pages)
    _soon.daemon = True
    _soon.start()


def freshen_pages() -> None:
    """Discover and Duplicates keep their last result; bring it up to date now, so that opening them never has to."""
    from . import discover, duplicates
    if state["running"]:
        return
    if discover.has_projects():
        discover.freshen()
    if not state["running"]:
        duplicates.freshen()


looks_epoch = 0             # goes up when colours are filled in later, so what was made from them is made again


def _look(thumb):
    if not thumb:
        return None
    try:
        return looks.measure(extract.THUMB_DIR / thumb)
    except Exception:
        return "{}"


def _pal(thumb):
    if not thumb:
        return None
    try:
        return colors.palette(extract.THUMB_DIR / thumb)
    except Exception:
        return "{}"


def backfill_thumb_sizes(batch: int = 400) -> int:
    """Fills in preview sizes for files read before they were stored. The gallery used to open every
    preview to measure it, which cost about 70 ms on each fresh page of tiles."""
    c = conn()
    done = 0
    while True:
        rows = c.execute("SELECT id, thumb FROM files WHERE thumb IS NOT NULL AND thumb!='' AND tw IS NULL "
                         "LIMIT ?", (batch,)).fetchall()
        if not rows:
            return done
        for r in rows:
            size = extract.thumb_size(r["thumb"])
            c.execute("UPDATE files SET tw=?, th=? WHERE id=?", (*(size or (0, 0)), r["id"]))
        c.commit()
        done += len(rows)
        if state["running"]:
            time.sleep(0.2)                   # never compete with the files being read right now


def backfill_colors():
    """Fills in colours for files indexed before colours existed (reads small thumbnails only)."""
    c = conn()
    from .db import DATA_DIR
    ver = DATA_DIR / "palette_version"
    if not ver.exists() or ver.read_text().strip() != colors.PALETTE_VERSION:   # colour rules changed: recompute
        c.execute("UPDATE files SET pal=NULL")
        c.commit()
        ver.write_text(colors.PALETTE_VERSION)
    rows = c.execute("SELECT id, thumb, dom, pal, look FROM files WHERE status='done' AND kind IN ('image','video') AND thumb IS NOT NULL AND thumb!='' "
                     "AND (dom IS NULL OR pal IS NULL OR look IS NULL)").fetchall()
    for i, r in enumerate(rows):
        dom = r["dom"] if r["dom"] is not None else (extract.dominant_color(r["thumb"]) or "")
        pal = r["pal"] if r["pal"] is not None else _pal(r["thumb"])
        look = r["look"] if r["look"] is not None else _look(r["thumb"])
        c.execute("UPDATE files SET dom=?, pal=?, look=? WHERE id=?", (dom, pal, look, r["id"]))
        if i % 100 == 0:
            c.commit()
            time.sleep(0.05)                  # an old library has thousands: leave room for whoever is searching
    c.commit()
    global looks_epoch
    looks_epoch += bool(rows)


_queue: list[tuple[int, str, dict | None]] = []


def start(root_id: int, root: str, only: dict | None = None) -> bool:
    """Starts reading a folder, or queues it behind the one being read. `only`: see scan()."""
    global _thread
    if state["running"]:
        job = (root_id, root, only)
        if job not in _queue and (only is not None or state["root_id"] != root_id):
            _queue.append(job)
        return False
    state.update(running=True, stop=False, root_id=root_id, root=root, started=time.time())
    _thread = threading.Thread(target=_run, args=(root_id, root, only), daemon=True)
    _thread.start()
    return True


def stop():
    state["stop"] = True
