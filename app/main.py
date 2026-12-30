import asyncio
import bisect
import hmac
import inspect
import os
import json
import logging
import re
import sqlite3
import subprocess
import sys
import threading
import time
from collections import Counter
from functools import lru_cache, wraps
from pathlib import Path

import numpy as np
from fastapi import Body, FastAPI, File, HTTPException, Request, UploadFile, WebSocket
from fastapi.encoders import jsonable_encoder
from fastapi.responses import FileResponse, JSONResponse, Response
from fastapi.routing import APIRoute

from . import colors as colors_mod
from . import names as names_mod
from . import commit as commit_mod
from . import db, embedder, extract, hide, indexer, keywords, leftout, media_meta, memory, named, prompts
from . import understand as understand_mod
from . import workspace
from . import recycle
from . import stacks as stacks_mod
from . import undo as undo_mod
from . import folders as folders_mod
from . import tiny, voice_stream, waves
from . import suggest as suggest_mod
from . import tags as tags_mod
from . import fetch as fetch_mod
from . import discover as discover_mod
from . import transcribe as transcribe_mod
from . import duplicates as duplicates_mod
from . import moments as moments_mod
from . import export as export_mod
from . import opened, recall, search_mix
from . import space_suggest, space_match
from . import sequences as sequences_mod

class _Json(Response):
    media_type = "application/json"

    def render(self, content) -> bytes:
        return json.dumps(content, ensure_ascii=False, allow_nan=False, separators=(",", ":"), default=jsonable_encoder).encode()


class _Route(APIRoute):
    """Turns what an endpoint returns into JSON itself. FastAPI walks through every value first to see whether it needs
    converting; ours are plain dicts and lists already, and that walk took longer than most of the queries."""

    def __init__(self, path, endpoint, **kw):
        if not inspect.iscoroutinefunction(endpoint):
            plain = endpoint

            @wraps(plain)
            def endpoint(*a, **k):
                out = plain(*a, **k)
                return out if isinstance(out, Response) else _Json(out)
        super().__init__(path, endpoint, **kw)


app = FastAPI(title="Local File Brain")
app.router.route_class = _Route


class _ClientGone(logging.Filter):
    """asyncio logs a full traceback each time a browser or the app drops a connection; that is not an error."""
    def filter(self, record):
        e = record.exc_info[1] if record.exc_info else None
        return not isinstance(e, (ConnectionResetError, ConnectionAbortedError))


logging.getLogger("asyncio").addFilter(_ClientGone())


@app.on_event("startup")
def _startup():
    """Only opens the database, so the app answers at once; everything else settles in the background."""
    from . import catalogue
    portable = os.environ.get("FILEMIND_PORTABLE_DRIVE")
    if portable:
        catalogue.check_drive(db.DATA_DIR, portable, os.environ["FILEMIND_DRIVE_ID"])
    if (portable or os.environ.get("FILEMIND_AUTO_BACKUP") == "1") and db.DB_PATH.is_file():
        catalogue.before_upgrade(db.DB_PATH)
    db.init()
    if portable:
        catalogue.relink(db.conn(), portable, os.environ["FILEMIND_DRIVE_ID"])
    import threading
    if os.environ.get("FILEMIND_AUTO_BACKUP") == "1":
        threading.Thread(target=catalogue.periodic, args=(db.DB_PATH,), daemon=True).start()
    try:                              # 40 worker threads by default, each with its own database connection
        from anyio import to_thread
        to_thread.current_default_thread_limiter().total_tokens = 16
    except Exception:
        pass                          # not running inside the server (tests)
    # The model is what a search waits on, so start loading it now rather than from inside _settle,
    # which sleeps and then does housekeeping on the whole database first. On this machine that moved
    # the first search from about 8 seconds down to the time it takes to type one.
    threading.Thread(target=_load_search_model, daemon=True).start()
    threading.Thread(target=_settle, daemon=True).start()


def _settle():
    """Housekeeping that used to delay start-up. Runs behind the first requests, never in front of them."""
    import time
    time.sleep(2)
    try:
        c = db.conn()
        # Forget index rows for kinds we do not read (zips, installers, code...). Index entries only; files on disk are never touched.
        c.execute("DELETE FROM files WHERE kind NOT IN ('image','video','audio','doc','text')")
        c.execute("UPDATE files SET status='error', error='Could not be decoded' "
                  "WHERE kind IN ('image','video') AND status='done' AND (thumb IS NULL OR thumb='')")
        c.execute("DELETE FROM project_files WHERE file_id NOT IN (SELECT id FROM files)")
        c.execute("DELETE FROM proposed_names WHERE file_id NOT IN (SELECT id FROM files)")
        c.commit()
        # hf_ files were once taken for Hugging Face; they are Higgsfield's. A live space that follows them keeps working.
        c.execute("""UPDATE smart_spaces SET spec=REPLACE(spec, '"source": "huggingface"', '"source": "higgsfield"')""")
        c.commit()
        _migrate_labels(c)
        _drop_files(c, "root_id NOT IN (SELECT id FROM roots)")     # left behind by a folder that was forgotten long ago
        indexer.invalidate()
        import threading
        threading.Thread(target=_warm_ideas, daemon=True).start()   # search ideas, once the first screen is up
        time.sleep(3)
        indexer.backfill_colors()
        indexer.backfill_thumb_sizes()
        _backfill_parents(c)
        media_meta.backfill()
        waves.backfill()
        tiny.backfill()
        stacks_mod.refresh(wait=lambda: time.sleep(0.05))
        keywords.kick()
        prompts.backfill(wait=lambda: time.sleep(0.3 if indexer.state["running"] else 0.08))
        time.sleep(20)
        _sweep_thumbs(c)
        db.checkpoint()
        # pick up anything new in the folders you added (cheap when nothing changed)
        for r in c.execute("SELECT id, path FROM roots ORDER BY id").fetchall():
            if os.path.isdir(r["path"]):
                indexer.start(r["id"], r["path"])
        # The first visit to Discover should not start with an empty page: find the projects once, when all is quiet.
        while indexer.state["running"]:
            time.sleep(5)
        if not discover_mod.has_projects():
            discover_mod.request_groups()
        else:
            indexer.freshen_pages()
    except Exception:
        import traceback; traceback.print_exc()


# ---------------------------------------------------------------- roots / indexing
_dims: dict[str, tuple[int, int] | None] = {}


_metadata_epoch = 0


def _refresh_metadata():
    global _metadata_epoch, _label_cache, _tag_cache
    if _metadata_epoch != indexer.removal_epoch:
        _metadata_epoch = indexer.removal_epoch
        _label_cache = _tag_cache = None
        _dims.clear()


def _thumb_dims(name):
    _refresh_metadata()
    if not name:
        return None
    if name not in _dims:
        try:
            from PIL import Image
            with Image.open(extract.THUMB_DIR / name) as im:
                _dims[name] = im.size
        except Exception:
            _dims[name] = None
    return _dims[name]


def _thumb_wh(r):
    """Preview size: straight off the row where it was stored, and only measured here for rows
    written before that column existed (indexer.backfill_thumb_sizes fills those in)."""
    keys = r.keys()
    if "tw" in keys and r["tw"] is not None:
        return (r["tw"], r["th"]) if r["tw"] and r["th"] else None
    return _thumb_dims(r["thumb"])


_CARD = ("id", "name", "path", "ext", "kind", "size", "mtime", "thumb", "status", "embed_mode", "snippet", "dom", "width", "height",
         "duration", "fps", "codec", "tw", "th", "wave", "seq_json")
# SQLite writes a number with 15 digits into JSON; dates need 17 to stay the very same number.
_CARD_SQL = "json_group_array(json_array(" + ", ".join(
    f"CASE WHEN {c} IS NULL THEN NULL ELSE json(printf('%!.17g', {c})) END" if c in ("mtime", "duration", "fps") else c for c in _CARD) + "))"


def _cards(ids, done: bool = False) -> dict:
    """{id: what _file_dict needs of that file}. Without the 3 KB of search numbers each row carries, and all in one row (see _lists)."""
    ids = [int(i) for i in ids]
    if not ids:
        return {}
    rows = db.conn().execute(f"SELECT {_CARD_SQL} FROM files WHERE id IN (SELECT value FROM json_each(?)){' AND status=\'done\'' if done else ''}",
                             (json.dumps(ids),)).fetchone()[0]
    return {row[0]: dict(zip(_CARD, row)) for row in json.loads(rows)}


def _file_dict(r, score=None):
    dm = _thumb_wh(r)
    d = {"tw": dm[0] if dm else None, "th": dm[1] if dm else None, "id": r["id"], "name": r["name"], "path": r["path"], "ext": r["ext"], "kind": r["kind"],
         "size": r["size"], "mtime": r["mtime"], "has_thumb": bool(r["thumb"]), "thumb": r["thumb"] or None,
         "status": r["status"], "mode": r["embed_mode"], "snippet": r["snippet"],
         "dom": r["dom"] or None, "src": names_mod.source_of_row(r)}
    d.update({key: r[key] for key in ("width", "height", "duration", "fps", "codec") if key in r.keys()})
    d["tags"] = _file_tags().get(r["id"], [])
    d["label"] = _file_labels().get(r["id"])
    if r["kind"] == "audio" and "wave" in r.keys():
        d["wave"] = waves.shown(r)
    if "seq_json" in r.keys() and r["seq_json"] and (info := sequences_mod.load(r["seq_json"])):
        d["seq"] = sequences_mod.brief(info, r["fps"] if "fps" in r.keys() else None)
        d["duration"] = sequences_mod.span(info) / d["seq"]["fps"]
    if score is not None:
        d["score"] = round(float(score), 4)
    return d


@app.get("/api/known_folders")
def known_folders():
    """Common library folders that exist on this PC, for one-click adding."""
    home = Path.home()
    out, seen = [], set()
    for label, names in [("Downloads", ["Downloads"]), ("Pictures", ["Pictures", "OneDrive/Pictures"]),
                         ("Videos", ["Videos", "OneDrive/Videos"]), ("Documents", ["Documents", "OneDrive/Documents"]),
                         ("Desktop", ["Desktop", "OneDrive/Desktop"]), ("Music", ["Music", "OneDrive/Music"])]:
        for n in names:
            p = home / n
            if p.is_dir() and str(p).lower() not in seen:
                seen.add(str(p).lower())
                out.append({"label": label, "path": str(p)})
                break
    return out


@app.post("/api/workspace/files")
def workspace_files(body: dict = Body(...)):
    # Only resolve existing indexed items, never open arbitrary paths from a client.
    if "paths" in body:
        paths = list(dict.fromkeys(str(path) for path in body["paths"][:20]))
        rows = {r["path"]: _file_dict(r) for r in db.conn().execute(
            f"SELECT * FROM files WHERE status='done' AND path IN ({','.join('?' for _ in paths) or 'NULL'})", paths)}
        return {"files": [rows[path] for path in paths if path in rows]}
    ids = list(dict.fromkeys(int(i) for i in body.get("ids", [])[:200]))
    rows = {i: _file_dict(r) for i, r in _cards(ids, done=True).items()}
    return {"files": [rows[i] for i in ids if i in rows]}


@app.post("/api/workspace/transcripts")
def transcript_matches(body: dict = Body(...)):
    hits = []
    for fid, start, end, text in transcribe_mod.matches(str(body.get("q", ""))):
        row = db.conn().execute("SELECT * FROM files WHERE id=? AND status='done'", (fid,)).fetchone()
        if row:
            hits.append(dict(file_id=fid, start=start, end=end, text=text, file=_file_dict(row)))
    return {"moments": hits}


@app.post("/api/workspace/groups")
def workspace_groups():
    return workspace.groups(db.conn())


@app.post("/api/workspace/indexing")
def workspace_indexing(body: dict = Body(...)):
    return indexer.configure_workspace(body)


@app.get("/api/directories")
def directories():
    """One card per actual parent directory. No filesystem walk or vector reads."""
    where = hide.sql() or "1"
    gen = _library_generation()
    return folders_mod.cards(gen, where, lambda: _cached_directories(gen, where) if gen else _scan_directories(where))


def _library_generation():
    # Uncommitted results must never enter a cross-request cache.
    c = db.conn()
    if c.in_transaction:
        return None
    try:
        row = c.execute("SELECT value FROM meta WHERE key='index_gen'").fetchone()
    except sqlite3.OperationalError as exc:
        if "no such table: meta" not in str(exc):
            raise
        return None
    return (db.DB_PATH, row[0]) if row else None


@lru_cache(maxsize=1)
def _parents_ready(generation) -> bool:
    """True once every row carries its parent folder, so the folder filter can use the index."""
    try:
        return db.conn().execute("SELECT 1 FROM files WHERE parent IS NULL LIMIT 1").fetchone() is None
    except sqlite3.OperationalError:
        return False


def _backfill_parents(c, batch: int = 2000) -> int:
    """Fills in the parent folder of rows written before that column existed."""
    done = 0
    while True:
        rows = c.execute("SELECT id, path FROM files WHERE parent IS NULL LIMIT ?", (batch,)).fetchall()
        if not rows:
            return done
        c.executemany("UPDATE files SET parent=? WHERE id=?",
                      [(os.path.normcase(os.path.dirname(r["path"])), r["id"]) for r in rows])
        c.commit()
        done += len(rows)


@lru_cache(maxsize=1)
def _cached_directories(generation, where):
    return _scan_directories(where)


def _scan_directories(where):
    groups = {}
    for row in db.conn().execute(
            f"SELECT path, id, thumb, mtime FROM files f WHERE status='done' AND {where}"):
        path = os.path.dirname(row["path"])
        key = os.path.normcase(path)
        if key not in groups:
            groups[key] = {"path": path, "files": 0, "covers": [], "_when": []}
        group = groups[key]
        group["files"] += 1
        group["latest"] = max(group.get("latest", 0), row["mtime"] or 0)
        group["_when"].append(row["mtime"] or 0)
        if row["thumb"]:
            covers = group["covers"]
            covers.append((row["mtime"] or 0, row["id"], row["thumb"]))
            covers.sort(reverse=True)
            del covers[3:]
    for group in groups.values():
        group["thumbs"] = [thumb for _, _, thumb in group["covers"]]
        group["covers"] = [fid for _, fid, _ in group["covers"]]
    return sorted(groups.values(), key=lambda g: (-g["files"], g["path"].casefold()))


@app.get("/api/roots")
def roots():
    c = db.conn()
    out, away = [], leftout.sql()
    for r in c.execute("SELECT * FROM roots ORDER BY id"):
        s = c.execute("SELECT COUNT(*) n, SUM(status='done') d, SUM(status='error') e "
                      f"FROM files f WHERE root_id=?{f' AND NOT ({away})' if away else ''}", (r["id"],)).fetchone()
        done, bad = s["d"] or 0, s["e"] or 0
        out.append({"id": r["id"], "path": r["path"], "files": (s["n"] or 0) - bad,   # unreadable files are hidden
                    "indexed": done, "errors": bad})
    return out


@app.post("/api/catalogue/backup")
def backup_catalogue():
    from . import catalogue
    try:
        catalogue.backup(db.DB_PATH, force=True)
        return {"ok": True}
    except (OSError, ValueError, sqlite3.Error):
        raise HTTPException(500, "Backup failed. Check free space and write access.")


@app.post("/api/roots")
def add_root(body: dict = Body(...)):
    path = os.path.abspath(os.path.expandvars(os.path.expanduser(body.get("path", ""))))
    if not os.path.isdir(path):
        raise HTTPException(400, f"Not a folder: {path}")
    if drive := os.environ.get("FILEMIND_PORTABLE_DRIVE"):
        if Path(path).resolve().drive.lower() != drive.lower() or Path(path).resolve().is_relative_to(db.DATA_DIR.parent.resolve()):
            raise HTTPException(400, "Choose content on this catalogue drive, outside its File Mind folder.")
    if Path(path).is_relative_to(db.DATA_DIR):
        raise HTTPException(400, "That folder holds File Mind's own data, so it can't be added.")
    c = db.conn()
    c.execute("INSERT OR IGNORE INTO roots(path, added) VALUES(?,?)", (path, time.time()))
    c.commit()
    rid = c.execute("SELECT id FROM roots WHERE path=?", (path,)).fetchone()["id"]
    indexer.start(rid, path)
    return {"id": rid, "path": path}


_drop_files = indexer.drop_files


def send2trash(paths):
    from send2trash import send2trash as recycle     # loaded when something is deleted, not at every start
    recycle(paths)


@app.post("/api/reconcile")
def reconcile(body: dict | None = Body(None)):
    """{paths?}: forgets files that are no longer on disk. With paths, only those (or what was inside them) are looked at.
    Replies with the ids that went, so the app can take exactly those off the screen."""
    since = indexer.removal_epoch
    if indexer.state["running"]:
        return {"busy": True, "removed": 0, "ids": [], "since": since, "epoch": since}
    paths = (body or {}).get("paths")
    if paths is not None:
        paths = [str(p) for p in paths if str(p).strip()][:5000]
    gone: list[int] = []
    removed = indexer.prune_missing(db.conn(), paths, gone)
    return {"busy": False, "removed": removed, "ids": gone, "since": since, "epoch": indexer.removal_epoch}


def _sweep_thumbs(c) -> None:
    """Deletes cached thumbnails that no file in the index uses any more."""
    used = {r["thumb"] for r in c.execute("SELECT thumb FROM files WHERE thumb IS NOT NULL")}
    for f in extract.THUMB_DIR.glob("*.jpg"):
        if f.name not in used:
            f.unlink(missing_ok=True)


@app.delete("/api/roots/{rid}")
def del_root(rid: int):
    """Forget a folder: its files, thumbnails and tags leave the index. Never deletes anything on disk."""
    c = db.conn()
    _drop_files(c, "root_id=?", (rid,))
    c.execute("DELETE FROM roots WHERE id=?", (rid,))
    c.commit()
    indexer.invalidate()
    return {"ok": True}


@app.post("/api/roots/{rid}/index")
def reindex(rid: int, body: dict | None = Body(None)):
    """Looks through a folder for new and changed files. {"folders": [...], "trees": [...]} names the places inside it
    where something was seen to change (a tree with everything below it), so the rest needn't be gone through."""
    r = db.conn().execute("SELECT * FROM roots WHERE id=?", (rid,)).fetchone()
    if not r:
        raise HTTPException(404)
    places = {os.path.normpath(str(p)): deep for name, deep in (("folders", False), ("trees", True)) for p in (body or {}).get(name) or []}
    return {"started": indexer.start(rid, r["path"], places or None)}


@app.post("/api/index/stop")
def stop_index():
    indexer.stop()
    return {"ok": True}


@app.get("/api/status")
def status():
    s = dict(indexer.state)
    s["removed"] = indexer.removal_epoch
    s["elapsed"] = round(time.time() - s["started"], 1) if s["running"] else 0
    # Whether a search would have to wait for the model. Browsing and name matching never do.
    s["model_loaded"] = embedder.loaded()
    s["model_ready"] = embedder.ready()
    return s


# ---------------------------------------------------------------- browse / search
_TAKEN = "(CASE WHEN f.taken > 0 THEN f.taken ELSE f.mtime END)"     # when a file was taken, not copied


def _lists(columns: str, rest: str, args=()) -> list[list]:
    """Columns of a long list, each as a list of its own. Asked for as one row: 16,000 rows would each hand the interpreter to
    whoever else is busy and wait to get it back, which made one click on a colour take five seconds while the search model loads."""
    names = [f"c{i}" for i in range(columns.count(",") + 1)]
    inner = ", ".join(f"{c} AS {n}" for c, n in zip(columns.split(","), names))
    row = db.conn().execute(f"SELECT {', '.join(f'json_group_array({n})' for n in names)} FROM (SELECT {inner} {rest})", args).fetchone()
    return [json.loads(x) for x in row]


def _origins() -> dict:
    """{file id: the tool or app it came from}, for every file; kept until the library changes."""
    gen = _library_generation()
    return _kept_origins(gen) if gen else _find_origins()


@lru_cache(maxsize=1)
def _kept_origins(generation):
    return _find_origins()


def _find_origins():
    return {i: names_mod.source_of(name, path, w, h) for i, name, path, w, h in
            zip(*_lists("f.id,f.name,f.path,f.width,f.height", "FROM files f WHERE f.status='done'"))}


def _share_sql(color: str) -> str:
    """How much of a picture is this colour, for the files as f."""
    return f"CASE WHEN json_valid(f.pal) THEN COALESCE(json_extract(f.pal, '$.{color}'), 0) ELSE 0 END"


def _months(stamps: list) -> list[list[int]]:
    """How many files each month holds, newest month first: [[2026, 12, 340], ...]. The gallery's timeline is drawn from it.
    Whole months are cut out of the sorted dates, so the clock is asked once per month and not once per file."""
    left = sorted((s or 0) for s in stamps)
    out = []
    while left:
        when = time.localtime(min(max(0, left[-1]), 32_000_000_000))      # Windows' clock ends with the year 3000
        # ...and doesn't start before 1970, which is where files without a date end up.
        start = time.mktime((when.tm_year, when.tm_mon, 1, 0, 0, 0, 0, 0, -1)) if (when.tm_year, when.tm_mon) > (1970, 1) else float("-inf")
        cut = bisect.bisect_left(left, start)
        cut = min(cut, len(left) - 1)               # always moves on, whatever the clock says
        out.append([when.tm_year, when.tm_mon, len(left) - cut])
        del left[cut:]
    return out


_page_counts = threading.local()


@app.get("/api/formats")
def formats():
    visible = hide.sql()
    scope = " AND " + visible if visible else ""
    rows = db.conn().execute("SELECT lower(f.ext), count(*) FROM files f WHERE f.status='done' "
                            "AND f.ext LIKE '.%'" + scope + " GROUP BY lower(f.ext) ORDER BY count(*) DESC, 1")
    return {"formats": dict(rows)}


def _page_count(c, scope, args):
    # Per-connection: data_version covers other writers, total_changes covers this one.
    # Never reuse results in a transaction, including one which may roll back.
    if c.in_transaction:
        return c.execute("SELECT COUNT(*)" + scope, args).fetchone()[0]
    version = (c, c.total_changes, c.execute("PRAGMA data_version").fetchone()[0])
    if getattr(_page_counts, "version", None) != version:
        _page_counts.version = version
        _page_counts.values = {}
    counts = _page_counts.values
    key = (scope, tuple(args))
    if key not in counts:
        if len(counts) >= 16:
            counts.clear()
        counts[key] = c.execute("SELECT COUNT(*)" + scope, args).fetchone()[0]
    return counts[key]


@app.get("/api/files")
def files(root: int | None = None, kind: str | None = None, project: int | None = None,
          unassigned: bool = False, sort: str = "mtime", limit: int = 300, offset: int = 0,
          color: str | None = None, near: str | None = None, source: str | None = None,
          pattern: str | None = None, discover: str | None = None,
          after: float | None = None, before: float | None = None,
          min_size: int | None = None, max_size: int | None = None,
          min_width: int | None = None, min_height: int | None = None, min_pixels: int | None = None,
          min_duration: float | None = None, max_duration: float | None = None,
          min_fps: float | None = None, aspect: str | None = None,
          codec: str | None = None, ids_only: bool = False, tag: str | None = None, label: str | None = None,
          media: bool = False, directory: str | None = None, name: str | None = None,
          months: bool = False, stacks: bool = False, extension: str | None = None):
    where, args = ["f.status='done'"], []      # only fully read files; never half-processed cards
    if media:                                   # the All page can show just pictures and videos
        where.append("f.kind IN ('image','video')")
    shown = hide.sql()
    if shown:
        where.append(shown)
    if extension:
        where.append("f.ext=? COLLATE NOCASE")
        args.append(extension)
    if name:
        # Every word has to appear somewhere in the path, in any order: "contact mobile" finds
        # shots/contact.mobile.png. This is what the launcher answers with while the model is still loading.
        # Scan the existing covering path index, then read only matching file rows.
        terms = []
        for word in str(name).split()[:6]:
            terms.append("path LIKE ? ESCAPE '\\'")
            args.append("%" + word.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%")
        if terms:
            where.append("f.id IN (SELECT id FROM files WHERE " + " AND ".join(terms) + ")")
    if directory:
        wanted_dir = os.path.normcase(directory)
        if _parents_ready(_library_generation()):
            where.append("f.parent=?")            # indexed; the fallback below calls into Python for every row
        else:
            db.conn().create_function("parent_dir", 1, lambda p: os.path.normcase(os.path.dirname(p)), deterministic=True)
            where.append("parent_dir(f.path)=?")
        args.append(wanted_dir)
    if root:
        where.append("f.root_id=?"); args.append(root)
    if kind and kind != "all":
        where.append("f.kind=?"); args.append(kind)
    smart_members = None
    if project:
        smart_members = _smart_space_ids(project)
        if smart_members is None:
            where.append("f.id IN (SELECT file_id FROM project_files WHERE project_id=?)"); args.append(project)
    if unassigned:
        where.append("f.id NOT IN (SELECT file_id FROM project_files)")
    if tag:
        where.append("f.id IN (SELECT file_id FROM file_tags WHERE tag=?)"); args.append(tag)
    if label:
        wanted = [x for x in label.split(",") if x in LABELS]
        if wanted:
            where.append(f"f.id IN (SELECT file_id FROM file_labels WHERE label IN ({','.join('?' * len(wanted))}))"); args += wanted
    if after is not None:
        where.append(f"{_TAKEN}>=?"); args.append(after)
    if before is not None:
        where.append(f"{_TAKEN}<?"); args.append(before)
    if min_size is not None:
        where.append("f.size>=?"); args.append(min_size)
    if max_size is not None:
        where.append("f.size<=?"); args.append(max_size)
    for column, value, operator in (("width", min_width, ">="), ("height", min_height, ">="),
                                    ("duration", min_duration, ">="), ("duration", max_duration, "<="),
                                    ("fps", min_fps, ">=")):
        if value is not None:
            where.append(f"f.{column}{operator}?"); args.append(value)
    if min_pixels is not None:
        where.append("f.width*f.height>=?"); args.append(min_pixels)
    if aspect:
        aspect_sql = {"portrait": "f.width<f.height", "landscape": "f.width>f.height",
                      "square": "f.width*1.1>=f.height AND f.height*1.1>=f.width",
                      "wide": "f.width>=f.height*1.7"}
        if aspect not in aspect_sql:
            raise HTTPException(400, "Unknown aspect ratio")
        where.append("(" + aspect_sql[aspect] + ")")
    if codec:
        where.append("f.codec=?"); args.append(codec.lower())
    if color:                                      # "green" means a good part of the picture, not a green speck
        share = _share_sql(color) if color in _COLOUR_KEYS else "(0+0)"      # not a bare 0: ORDER BY reads that as a column
        where.append(f"instr(f.pal, '\"{color}\"')>0 AND {share}>={colors_mod.MIN_SHARE}" if color in _COLOUR_KEYS else "0")
    order = {"mtime": "f.mtime DESC", "name": "f.name COLLATE NOCASE", "size": "f.size DESC",
             "label": "COALESCE((SELECT CASE label WHEN 'red' THEN 1 WHEN 'orange' THEN 2 WHEN 'yellow' THEN 3 WHEN 'green' THEN 4 "
                      "WHEN 'blue' THEN 5 WHEN 'purple' THEN 6 ELSE 7 END FROM file_labels WHERE file_id=f.id), 9), f.mtime DESC"}.get(sort, "f.mtime DESC")
    dated = order == "f.mtime DESC" and not (color or near or sort == "color")     # a list ranked by colour is not in date order
    if color and sort in ("mtime", "color"):
        order = f"{share} DESC, {order}"           # the most green pictures first
    c = db.conn()
    # Most pages need no post-processing. Limit before materialising names, palettes or vectors.
    if limit >= 0 and offset >= 0 and smart_members is None and not (discover or source or pattern or near or sort == "color"):
        scope = " FROM files f WHERE " + " AND ".join(where)
        ordered = scope + " ORDER BY " + order + ", f.id"
        if ids_only:
            return {"ids": _lists("f.id", ordered, args)[0]}
        if stacks:
            plain = not (tag or label or project or unassigned or name or sort == "label")
            shown, takes, made = _folded(ordered, tuple(args), plain)
            if months:
                return {"months": _months([made[i] for i in shown]) if dated else []}
            return {"total": len(shown), "every": len(made), "files": _rows_of(shown[max(0, offset):max(0, offset) + limit], takes)}
        if months:
            return {"months": _months(_lists("f.mtime", scope, args)[0]) if dated else []}
        if name:
            # Count and page one set of matches. Avoid a second substring scan per keystroke.
            hits = _lists("f.id", ordered, args)[0]
            return {"total": len(hits), "files": _rows_of(hits[offset:offset + limit], {})}
        total = _page_count(c, scope, args)
        # Walk the nearer end of a covering index. Reverse the tie-break too.
        if order in ("f.mtime DESC", "f.size DESC") and total // 2 < offset < total:
            end = min(offset + limit, total)
            reverse = scope + " ORDER BY " + order.replace(" DESC", " ASC") + ", f.id DESC"
            page = _lists("f.id", reverse + " LIMIT ? OFFSET ?", [*args, end - offset, total - end])[0]
            page.reverse()
        else:
            page = _lists("f.id", ordered + " LIMIT ? OFFSET ?", [*args, limit, offset])[0]
        return {"total": total, "files": _rows_of(page, {})}
    ids, dates, names, doms = _lists(f"f.id,f.mtime,{'f.name' if pattern else 'NULL'},{'f.dom' if near or sort == 'color' else 'NULL'}",
                                     f"FROM files f WHERE {' AND '.join(where)} ORDER BY {order}, f.id", args)
    mtime, name_of, dom = dict(zip(ids, dates)), dict(zip(ids, names)), dict(zip(ids, doms))
    if smart_members is not None:
        ids = [i for i in ids if i in smart_members]
    if discover:
        discovered = discover_mod.file_ids(discover)
        ids = [i for i in ids if i in discovered]
    # what is worked out from the file name or the main colour is applied here
    if source:
        came = _origins()
        ids = [i for i in ids if _source_is(came.get(i), source)]
    if pattern:
        came = _origins()
        ids = [i for i in ids if came.get(i) is None and names_mod.signature(name_of[i]) == pattern]
    if near:
        ids = [i for i in ids if dom[i]]
        if ids:
            ids = [ids[i] for i in np.argsort(colors_mod.distances([dom[i] for i in ids], near), kind="stable")]
    elif sort == "color" and not color:
        ids.sort(key=lambda i: colors_mod.rainbow_key(dom[i]))
    if ids_only:
        return {"ids": ids}
    every, takes = len(ids), {}
    if stacks:
        ids, takes = stacks_mod.fold(ids, _take_rank)
    if months:
        return {"months": _months([mtime[i] for i in ids]) if dated else []}
    # A negative limit means "all of them"; ids[a:a-1] would quietly drop the last file.
    page = ids[offset:] if limit < 0 else ids[offset:offset + limit]
    return {"total": len(ids), "every": every, "files": _rows_of(page, takes)}


_COLOUR_KEYS = {k for k, *_ in colors_mod.SWATCHES}
_folds: dict[tuple, tuple] = {}
_folds_lock = threading.Lock()


def _folded(ordered: str, args: tuple, keep: bool) -> tuple[list[int], dict[int, list[int]], dict[int, float]]:
    """(the files a list shows, their stacks, every file with its date). The whole list has to be read to fold it, so what was
    just read is used again for its next pages: a few seconds, and only while nothing in the library changed."""
    key, stack, tags = (ordered, args, _library_generation()), stacks_mod.of(), _file_tags()
    keep = keep and key[-1] is not None
    if keep and (hit := _folds.get(key)) and hit[1] is stack and hit[2] is tags and time.monotonic() - hit[0] < 5:
        return hit[3]
    ids, dates = _lists("f.id,f.mtime", ordered, args)
    made = dict(zip(ids, dates))
    out = (*stacks_mod.fold(ids, _take_rank), made)
    if keep:
        # Concurrent requests can finish folding at the same time. Only serialize publication.
        with _folds_lock:
            if key not in _folds and len(_folds) >= 4:
                _folds.pop(next(iter(_folds)))
            _folds[key] = time.monotonic(), stack, tags, out
    return out


def _rows_of(page: list[int], takes: dict[int, list[int]]) -> list[dict]:
    """The files of one page in this order. takes: {file on top: all of its stack}."""
    if not page:
        return []
    rows = _cards(page)
    pn = {r["file_id"]: r["new_name"] for r in db.conn().execute(
        "SELECT file_id, new_name FROM proposed_names WHERE file_id IN (SELECT value FROM json_each(?))", (json.dumps(page),))}
    out = []
    for i in page:
        if i not in rows:  # deleted between page selection and metadata lookup
            continue
        d = _file_dict(rows[i])
        d["proposed"] = pn.get(i)
        if i in takes:
            d["takes"] = takes[i]
        out.append(d)
    return out


def _take_rank(fid: int) -> int:
    """Which take of a stack is shown: one the user liked before any other, a rejected one last."""
    tags = _file_tags().get(fid) or ()
    return 0 if stacks_mod.REJECTED in tags else 2 if FAVOURITE in tags or stacks_mod.KEPT in tags else 1


# ---------------------------------------------------------------- colour labels (Finder-style) and display preferences
LABELS = ("red", "orange", "yellow", "green", "blue", "purple", "grey")
_LABEL_RGB = {"red": (239, 68, 68), "orange": (249, 115, 22), "yellow": (234, 179, 8), "green": (34, 197, 94),
              "blue": (59, 130, 246), "purple": (168, 85, 247), "grey": (156, 163, 175)}
_label_cache: dict | None = None


def _file_labels() -> dict:
    _refresh_metadata()
    global _label_cache
    if _label_cache is None:
        try:
            _label_cache = {r[0]: r[1] for r in db.conn().execute("SELECT file_id, label FROM file_labels")}
        except sqlite3.OperationalError:
            return {}
    return _label_cache


def _migrate_labels(c) -> None:
    """One time: the tag list is retired. Each file that carried a tag of its own gets a colour label (the nearest to the
    tag's colour), and every old tag is saved to data/legacy-tags.json first. Favourites are untouched."""
    if c.execute("SELECT 1 FROM meta WHERE key='labels_migrated'").fetchone():
        return
    rows = c.execute("SELECT ft.file_id, ft.tag, t.color FROM file_tags ft LEFT JOIN tags t ON t.name=ft.tag "
                     "WHERE ft.tag != ? COLLATE NOCASE ORDER BY ft.file_id, ft.rowid", (FAVOURITE,)).fetchall()
    if rows:
        try:
            (db.DATA_DIR / "legacy-tags.json").write_text(json.dumps(
                [{"file_id": r[0], "tag": r[1], "color": r[2]} for r in rows], indent=1), encoding="utf-8")
        except OSError:
            logging.getLogger("filemind").warning("could not save legacy-tags.json", exc_info=True)

        def nearest(hex_):
            try:
                h = (hex_ or "#8B5CF6").lstrip("#"); rgb = tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))
            except ValueError:
                rgb = (139, 92, 246)
            return min(LABELS, key=lambda k: sum((a - b) ** 2 for a, b in zip(rgb, _LABEL_RGB[k])))
        seen = set()
        for fid, _tag, color in rows:
            if fid not in seen:
                seen.add(fid)
                c.execute("INSERT OR IGNORE INTO file_labels(file_id, label) VALUES(?, ?)", (fid, nearest(color)))
    c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('labels_migrated', '1')")
    c.commit()


@app.get("/api/labels")
def labels_list():
    counts = {r[0]: r[1] for r in db.conn().execute("SELECT label, COUNT(*) FROM file_labels GROUP BY label")}
    return {"labels": [{"name": k, "count": counts.get(k, 0)} for k in LABELS]}


@app.post("/api/labels")
def labels_apply(body: dict = Body(...)):
    """{ids, label}: give files a colour label, or clear it with label=null."""
    global _label_cache
    ids = [int(i) for i in body.get("ids") or []][:5000]
    label = body.get("label")
    if label is not None and label not in LABELS:
        raise HTTPException(400, "Choose one of: " + ", ".join(LABELS))
    c = db.conn()
    was = undo_mod.rows(c, "file_labels", f"file_id IN ({','.join('?' * len(ids))})", ids)

    def back() -> int:
        c = db.conn()
        c.executemany("DELETE FROM file_labels WHERE file_id=?", [(i,) for i in ids])
        undo_mod.put(c, was); c.commit(); _forget_metadata()
        return len(ids)
    undo_mod.add(f"Labelled {{n}} {label}" if label else "Took the label off {n}", len(ids), back, ids=ids, marks=True)
    if label is None:
        c.executemany("DELETE FROM file_labels WHERE file_id=?", [(i,) for i in ids])
    else:
        c.executemany("INSERT OR REPLACE INTO file_labels(file_id, label) VALUES(?, ?)", [(i, label) for i in ids])
    c.commit(); _label_cache = None
    return labels_list()


@app.get("/api/prefs")
def get_prefs():
    """What is kept out of sight, how many files that is, and the file types there are."""
    return hide.overview()


@app.get("/api/leftout")
def folders_left_out():
    """The folders that are kept out of the library, the ones inside them that stay in, and folders that look like a program's own."""
    return leftout.overview()


@app.post("/api/leftout")
def leave_out(body: dict = Body(...)):
    """{path, out: true|false|null}: leave a folder out, keep one inside it in, or forget what was said about it.
    Files on disk are never touched, and what is known about them stays, so bringing a folder back is instant."""
    path = os.path.abspath(str(body.get("path") or ""))
    c = db.conn()
    roots_ = {r["id"]: r["path"] for r in c.execute("SELECT id, path FROM roots")}
    inside = next(((i, r) for i, r in roots_.items() if leftout.norm(path).startswith(os.path.join(leftout.norm(r), ""))), None)
    out = body.get("out")
    if inside is None and out is not None:
        raise HTTPException(400, "Pick a folder inside one of your library folders.")
    leftout.set_rule(path, None if out is None else bool(out))
    if not out and inside is not None and os.path.isdir(inside[1]):        # what was added to it in the meantime is read now
        indexer.start(*inside)
    else:
        indexer.freshen_soon()
    return leftout.overview()


@app.post("/api/prefs")
def set_prefs(body: dict = Body(...)):
    """{min_side, min_side_mode: 'short'|'long', textures, types: [ext], show_hidden}: display preferences the library views respect.
    {windows_recent}: whether the files Windows remembers as recently opened help to find "the one I had open an hour ago"."""
    if "windows_recent" in body:
        opened.allow_windows(bool(body["windows_recent"]))
    return hide.save(body)


@app.get("/api/tags/in-files")
def tags_in_files():
    """Whether tags are written into the pictures themselves, and how far that is: {on, written, skipped, waiting}."""
    return keywords.status()


@app.post("/api/tags/in-files")
def set_tags_in_files(body: dict = Body(...)):
    """{on}. Switched off, what was written stays in the files."""
    keywords.switch(bool(body["on"]))
    return keywords.status()


@app.post("/api/opened/{fid}")
def file_opened(fid: int):
    """The person looked at this file (or opened it in another app) just now."""
    opened.note(fid)
    return {"ok": True}


# ---------------------------------------------------------------- tags and favourites
# A favourite is the built-in "Favourites" tag, so both share one store, one filter and one search path.
FAVOURITE = "Favourites"
_TAG_COLORS = {FAVOURITE: "#F59E0B", stacks_mod.KEPT: "#22C55E", stacks_mod.REJECTED: "#EF4444"}
_tag_cache: dict | None = None


def _file_tags() -> dict:
    _refresh_metadata()
    global _tag_cache
    if _tag_cache is None:
        out: dict = {}
        for r in db.conn().execute("SELECT file_id, tag FROM file_tags ORDER BY tag"):
            out.setdefault(r[0], []).append(r[1])
        _tag_cache = out
    return _tag_cache


def _ensure_tag(name: str, color: str | None = None):
    db.conn().execute("INSERT OR IGNORE INTO tags(name, color) VALUES(?, ?)",
                      (name, color or _TAG_COLORS.get(name, "#8B5CF6")))


@app.get("/api/tags")
def tags_list():
    c = db.conn()
    _ensure_tag(FAVOURITE); c.commit()
    counts = {r[0].lower(): r[1] for r in c.execute("SELECT tag, COUNT(*) FROM file_tags GROUP BY tag COLLATE NOCASE")}
    rows = [{"name": r["name"], "color": r["color"], "count": counts.get(r["name"].lower(), 0)}
            for r in c.execute("SELECT name, color FROM tags ORDER BY created, name")]
    rows.sort(key=lambda t: (t["name"] != FAVOURITE,))
    return {"tags": rows}


@app.post("/api/tags")
def tags_apply(body: dict = Body(...)):
    """{ids, add: [names], remove: [names]}: tag or untag files; new tag names are created as they are used."""
    global _tag_cache
    ids = [int(i) for i in body.get("ids") or []]
    add = [str(t).strip()[:40] for t in body.get("add") or [] if str(t).strip()]
    remove = [str(t).strip() for t in body.get("remove") or [] if str(t).strip()]
    c = db.conn()
    had = {t: {r[0] for r in c.execute("SELECT file_id FROM file_tags WHERE tag=?", (t,))}.intersection(ids) for t in {*add, *remove}}
    known = {r[0].lower() for r in c.execute("SELECT name FROM tags")}

    def back() -> int:
        c = db.conn()
        for t in add:
            c.executemany("DELETE FROM file_tags WHERE file_id=? AND tag=?", [(i, t) for i in ids if i not in had[t]])
            if t.lower() not in known and not c.execute("SELECT 1 FROM file_tags WHERE tag=? LIMIT 1", (t,)).fetchone():
                c.execute("DELETE FROM tags WHERE name=?", (t,))                # it was made for this
        for t in remove:
            c.executemany("INSERT OR IGNORE INTO file_tags(file_id, tag) VALUES(?, ?)", [(i, t) for i in had[t]])
        c.commit(); _forget_metadata()
        return len(changed)
    changed = {i for t in add for i in ids if i not in had[t]} | {i for t in remove for i in had[t]}
    name = (add or remove or [""])[0]
    undo_mod.add(f"{name} {{n}}" if name in (stacks_mod.KEPT, stacks_mod.REJECTED) and add else
                 f"Added {{n}} to {name}" if name == FAVOURITE and add else f"Removed {{n}} from {name}" if name == FAVOURITE else
                 f"Tagged {{n}} “{name}”" if add else f"Took the tag “{name}” off {{n}}", len(changed), back, ids=list(changed), marks=True)
    for t in add:
        _ensure_tag(t)
        c.executemany("INSERT OR IGNORE INTO file_tags(file_id, tag) VALUES(?, ?)", [(i, t) for i in ids])
    for t in remove:
        c.executemany("DELETE FROM file_tags WHERE file_id=? AND tag=?", [(i, t) for i in ids])
    c.commit(); _tag_cache = None
    keywords.kick()
    return tags_list()


@app.post("/api/tags/define")
def tags_define(body: dict = Body(...)):
    """{name, color, rename?}: create a tag, recolour it, or rename it everywhere."""
    global _tag_cache
    name = str(body.get("name") or "").strip()[:40]
    if not name:
        raise HTTPException(400, "A tag needs a name")
    c = db.conn()
    _ensure_tag(name, body.get("color"))
    if body.get("color"):
        c.execute("UPDATE tags SET color=? WHERE name=?", (body["color"], name))
    new = str(body.get("rename") or "").strip()[:40]
    if new and new != name and name != FAVOURITE:
        c.execute("UPDATE tags SET name=? WHERE name=?", (new, name))
        c.execute("UPDATE OR IGNORE file_tags SET tag=? WHERE tag=?", (new, name))
        c.execute("DELETE FROM file_tags WHERE tag=?", (name,))
    c.commit(); _tag_cache = None
    keywords.kick()
    return tags_list()


@app.delete("/api/tags/{name}")
def tags_delete(name: str):
    global _tag_cache
    if name == FAVOURITE:
        raise HTTPException(400, "Favourites can't be deleted")
    c = db.conn()
    c.execute("DELETE FROM file_tags WHERE tag=?", (name,)); c.execute("DELETE FROM tags WHERE name=?", (name,))
    c.commit(); _tag_cache = None
    keywords.kick()
    return tags_list()


_SCOPE_KEYS = ("extension", "root", "directory", "kind", "project", "unassigned", "color", "near", "source", "pattern", "discover", "tag", "label", "media")


@app.post("/api/facets")
def facets(body: dict = Body(...)):
    """Counts for every Refine option over what is on screen: the browsed scope (without the detail filters, so the
    other choices in a group stay visible) or, when searching, the ids of the current results. Options that match
    nothing or everything are left out by the client, so every chip that shows actually narrows the view."""
    ids = body.get("ids")
    if ids is None:
        ids = files(**{k: body[k] for k in _SCOPE_KEYS if body.get(k) is not None}, ids_only=True)["ids"]
    ids = [int(i) for i in ids][:200_000]
    total = len(ids)
    if not total:
        return {"total": 0, "facets": []}
    c = db.conn()
    now = time.time()
    day = 86400
    w, h = "COALESCE(f.width,0)", "COALESCE(f.height,0)"
    d, size, when = "COALESCE(f.duration,0)", "COALESCE(f.size,0)", "COALESCE(f.mtime,0)"
    # (group, key, label, hint, SQL test). Counted by SQLite: in Python this was fourteen passes
    # over every row on screen, about 220 ms on a library of 16,000 files.
    tests = [
        ("Quality", "4k", "4K", "At least 3840 × 2160", f"{w}*{h} >= 8294400"),
        ("Quality", "hd", "HD or better", "At least 1920 × 1080", f"{w}*{h} >= 2073600"),
        ("Shape", "portrait", "Vertical", "Taller than wide", f"{w}>0 AND {h}>0 AND f.width<f.height"),
        ("Shape", "square", "Square", "About as wide as tall", f"{w}>0 AND {h}>0 AND f.width*1.1>=f.height AND f.height*1.1>=f.width"),
        ("Shape", "wide", "Widescreen", "16:9 or wider", f"{w}>0 AND {h}>0 AND f.width>=f.height*1.7"),
        ("Length", "short", "Under 30 s", "Clips and short sounds", f"{d}>0 AND f.duration<=30"),
        ("Length", "long", "Over 1 min", "Longer videos and audio", f"{d}>0 AND f.duration>=60"),
        ("Motion", "60fps", "60 fps", "Smooth, high frame rate", "COALESCE(f.fps,0) >= 50"),
        ("File size", "big", "Over 20 MB", "Large files", f"{size} >= 20000000"),
        ("File size", "huge", "Over 500 MB", "Very large files", f"{size} >= 500000000"),
        ("Date", "today", "Today", "Changed in the last day", f"{when} >= {now - day}"),
        ("Date", "week", "This week", "Last 7 days", f"{when} >= {now - 7 * day}"),
        ("Date", "month", "This month", "Last 30 days", f"{when} >= {now - 30 * day}"),
        ("Date", "year", "This year", "Last 365 days", f"{when} >= {now - 365 * day}"),
    ]
    sums = ", ".join(f"SUM(CASE WHEN {sql} THEN 1 ELSE 0 END)" for *_, sql in tests)
    counts = [n or 0 for n in c.execute(f"SELECT {sums} FROM files f WHERE f.id IN (SELECT value FROM json_each(?))", (json.dumps(ids),)).fetchone()]
    out = [{"group": g, "key": k, "label": lab, "hint": hint, "count": counts[i]}
           for i, (g, k, lab, hint, _) in enumerate(tests)]
    return {"total": total, "facets": out}


def _smart_space_ids(pid: int) -> set[int] | None:
    row = db.conn().execute("SELECT spec,query_vec FROM smart_spaces WHERE project_id=?", (pid,)).fetchone()
    if row is None:
        return None
    spec = json.loads(row["spec"])
    params = {key: spec[key] for key in ("root", "directory", "kind", "color", "source", "after", "before",
                                        "min_size", "max_size", "min_width", "min_height",
                                        "min_pixels", "min_duration", "max_duration", "min_fps", "aspect", "codec") if spec.get(key) is not None}
    members = files(**params, ids_only=True)["ids"]
    if row["query_vec"] is None:
        return set(members)
    ids, mat = indexer.matrix()
    if not len(ids):
        return set()
    vec = np.frombuffer(row["query_vec"], dtype=np.float32)
    if mat.shape[1] != len(vec):
        return set()
    allowed = set(members)
    scores = mat @ vec
    order = np.argsort(-scores)
    return set([int(ids[pos]) for pos in order if int(ids[pos]) in allowed][:300])


@app.get("/api/discover")
def discover():
    return discover_mod.request_groups()


@app.post("/api/discover/project")
def discover_project(body: dict = Body(...)):
    """{key, name?, hidden?}: what the user says about a project that was found for them."""
    key = str(body.get("key") or "")
    if not key.startswith("project:") or "#" in key:
        raise HTTPException(400, "Not a found project")
    discover_mod.say(key, body.get("name"), body.get("hidden"))
    return {"ok": True}


@app.get("/api/sources")
def sources():
    """Which AI tool / app each file name looks like it came from, with counts."""
    return _source_counts(None)


@app.post("/api/sources")
def sources_in_view(body: dict = Body(...)):
    """The same counts, but only over what is on screen (the browsed scope, without the source filter itself)."""
    scope = {k: body[k] for k in _SCOPE_KEYS if body.get(k) is not None and k != "source"}
    media = bool(scope.pop("media", False))
    ids = files(**scope, ids_only=True)["ids"] if scope else None
    return _source_counts(ids, media)


def _source_counts(ids, media=False):
    if ids is None and (gen := _library_generation()):
        return _cached_sources(gen, media)
    return _scan_sources(ids, media)


@lru_cache(maxsize=2)
def _cached_sources(generation, media):
    return _scan_sources(None, media)


def _scan_sources(ids, media):
    came = _origins()
    if ids is None:
        ids = came if not media else _lists("f.id", "FROM files f WHERE f.status='done' AND f.kind IN ('image','video')")[0]
    cnt = Counter(came.get(i) for i in ids)
    out = [{"key": k, "label": names_mod.LABEL[k][0], "color": names_mod.LABEL[k][1], "count": v} for k, v in cnt.most_common() if k]
    return {"sources": out, "unknown": cnt.get(None, 0)}


@app.get("/api/colors")
def color_counts():
    gen = _library_generation()
    return _cached_colors(gen) if gen else _scan_colors()


@lru_cache(maxsize=1)
def _cached_colors(generation):
    return _scan_colors()


def _scan_colors():
    cnt = dict(db.conn().execute("SELECT s.key, COUNT(*) FROM files f, json_each(CASE WHEN json_valid(f.pal) THEN f.pal ELSE '{}' END) s "
                                 "WHERE f.status='done' AND s.value>=? GROUP BY s.key", (colors_mod.MIN_SHARE,)).fetchall())
    return [{"key": k, "label": l, "swatch": s, "count": cnt.get(k, 0), "neutral": k in colors_mod.NEUTRAL}
            for k, l, s in colors_mod.SWATCHES]


# colour moods are not pixels: they are searched by meaning with the embedding model
MOODS = [("neon", "Neon glow", "neon glowing lights at night, cyberpunk colours"),
         ("pastel", "Pastel", "soft pastel colours, gentle and light"),
         ("moody", "Moody dark", "dark moody low-key lighting, deep shadows"),
         ("golden", "Golden hour", "warm golden hour sunlight, sunset glow"),
         ("bw", "Black & white", "black and white monochrome photograph"),
         ("vivid", "Vibrant", "vibrant saturated colourful image"),
         ("minimal", "Minimal white", "minimal clean white background, lots of empty space"),
         ("earthy", "Earthy", "earthy natural tones, browns, olive and sand"),
         ("teal_orange", "Teal & orange", "cinematic teal and orange colour grade"),
         ("dreamy", "Dreamy haze", "dreamy hazy soft focus, misty atmosphere")]


def _load_search_model():
    if not embedder.ready():
        return
    try:
        embedder.get_model()          # a search that arrives meanwhile waits on the same load instead of failing
        embedder.embed_query("a photo")    # the first question sets up the graphics card (half a second)
        indexer.matrix()
        _recall_library()                  # dates and colours too, so "the red one from yesterday" answers at once
        _practise()
        time.sleep(4)                      # the first screen has been answered by now
        memory.fetch_back = _fetch_back
        memory.after_work()
    except Exception:
        import traceback; traceback.print_exc()


def _practise():
    """Two searches nobody asked for: the words of all file names, the rules for dates and colours and the lists are read by them,
    not by the first real one, which used to take three times as long as the next."""
    search({"qs": ["a red photo from yesterday"], "limit": 20})
    search({"qs": ["a house by the sea"], "limit": 20})


def _fetch_back():
    """Touches what a search and the lists use, after the memory of the start was given back."""
    _practise()
    db.conn().execute("SELECT COUNT(*), MAX(mtime), MAX(size) FROM files").fetchone()


def _warm_ideas():
    if not embedder.ready():          # first run: the model is fetched from the app, then this runs
        return
    try:
        suggest_mod.ideas()
        embedder.get_model()          # warm, so the first search is instant
        tags_mod.warm()
        memory.trim_soon()
    except Exception:
        import traceback; traceback.print_exc()


@app.get("/api/ideas")
def ideas(n: int = 30):
    """Search ideas that this library can actually answer, strongest and most varied first."""
    return {"ideas": _idea_kinds(suggest_mod.ideas(n))}


def _idea_kinds(items):
    """Each idea carries its best matches as {id, kind} so the chip can show little thumbnails."""
    ids = {i for x in items for i in x["top"]}
    known = {r["id"]: r for r in db.conn().execute(
        f"SELECT id, kind, thumb FROM files WHERE id IN ({','.join(map(str, ids)) or '0'})")}
    return [{**x, "top": [{"id": i, "kind": known[i]["kind"], "thumb": known[i]["thumb"]} for i in x["top"] if i in known]} for x in items]


@app.get("/api/moods")
def moods():
    return [{"key": k, "label": l, "query": q} for k, l, q in MOODS]


@app.get("/api/name_groups")
def name_groups(min_count: int = 4):
    """Files whose names share a shape (e.g. 'tea chai india', 'ty #', 'download') and that no known tool claims."""
    gen = _library_generation()
    return _cached_name_groups(gen, min_count) if gen else _scan_name_groups(min_count)


@lru_cache(maxsize=2)
def _cached_name_groups(generation, min_count):
    return _scan_name_groups(min_count)


def _scan_name_groups(min_count: int):
    from collections import defaultdict
    g = defaultdict(list)
    c = db.conn()
    for r in c.execute("SELECT id, name, path, width, height FROM files WHERE status='done'"):
        if names_mod.source_of_row(r) is None:
            g[names_mod.signature(r["name"])].append(r)
    out = []
    for sig, rs in sorted(g.items(), key=lambda kv: -len(kv[1])):
        if len(rs) < min_count or sig in ("#", "(unnamed)"):
            continue
        sample = [_file_dict(x) for x in _cards(r["id"] for r in rs[:8]).values()]
        out.append({"pattern": sig, "count": len(rs), "names": [r["name"] for r in rs[:3]],
                    "file_ids": [r["id"] for r in rs], "sample": sample})
        if len(out) >= 60:
            break
    return {"groups": out}


_usual_cache: tuple | None = None


def _usual(ids, mat) -> np.ndarray | None:
    """How much closer to any question at all a sound or document is than a picture. A short sound is a little like everything for
    the model; without taking this off, "a cartoon" finds jingles before cartoons. Pictures and videos are left as they are."""
    global _usual_cache
    if (gen := _library_generation()) is None:
        return None
    key = (db.DB_PATH, gen, len(ids))
    if _usual_cache is None or _usual_cache[0] != key:
        try:
            if (common := tags_mod.common()) is None or common.shape[0] != mat.shape[1]:
                return None
        except Exception:                              # the model is needed for it and is not there: go without
            return None
        close = mat @ common
        shown = np.fromiter((r[0] for r in db.conn().execute("SELECT id FROM files WHERE kind IN ('image', 'video')")), np.int64)
        shown = np.isin(ids, shown)
        off = np.where(shown, 0.0, close - (close[shown].mean() if shown.any() else close.mean())).astype(np.float32)
        _usual_cache = key, off
    return _usual_cache[1]


_FACTS = ("id", "name", "path", "root_id", "kind", "size", "width", "height", "duration", "fps", "mtime", "taken", "codec", "pal")


def _facts(ids, done: bool = True) -> dict:
    """{id: what the filters of a search look at}, in one row (see _lists)."""
    rows = db.conn().execute(f"SELECT json_group_array(json_array({','.join(_FACTS)})) FROM files WHERE id IN (SELECT value FROM json_each(?))"
                             + (" AND status='done'" if done else ""), (json.dumps([int(i) for i in ids]),)).fetchone()[0]
    return {row[0]: dict(zip(_FACTS, row)) for row in json.loads(rows)}


def _rank(qvec, root, kinds, limit, exclude_id=None, said=(), keep=None, neg=None, clues=None, fold=False):
    """qvec is one query vector, or several stacked (k x 768): then a file must fit every one of
    them, so the weakest match counts most (several search tags narrow the results).
    said is what was asked, thought by thought, as named.match takes it: files that carry the words in their name count more.
    clues (recall.Clues) are the rest of what was remembered: when, which colours, where. Their points join the words' own."""
    ids, mat = indexer.matrix()
    if len(ids) == 0:
        return []
    if qvec.ndim == 1:
        qvec = qvec[None, :]
    each = mat @ qvec.T                                       # files × tags
    if said and (usual := _usual(ids, mat)) is not None:
        each = each - usual[:, None]
    z = (each - np.median(each, axis=0)) / (each.std(axis=0) + 1e-6)
    rank_by = 0.6 * z.min(axis=1) + 0.4 * z.mean(axis=1)      # every tag has to fit, each counts the same
    sims = each.mean(axis=1)                                  # what is shown as the match score
    if neg is not None:                                       # "without people": push those down
        nz = mat @ neg; nz = (nz - np.median(nz)) / (nz.std() + 1e-6)
        rank_by = rank_by - 0.8 * np.clip(nz - 0.5, 0, None)
    step = 1.0
    if clues:
        rank_by = recall.word_points(rank_by) + clues.points[clues.where(ids)]
        step = 5.0                                            # points are finer than standard deviations
    name_match = named.match(said)
    rank_by = rank_by + (step if clues else 3.0) * name_match.where(ids)
    order = np.argsort(-rank_by)
    c = db.conn()
    tokens = said[0][0] if len(said) == 1 else []
    out, read = [], set()
    prompted = prompts.matches(tokens)                         # made from these very words
    # A rare kind or small root may have no hits in the first 600 global matches.
    if root or kinds:
        clauses, args = ["status='done'"], []
        if root:
            clauses.append("root_id=?")
            args.append(root)
        if kinds:
            clauses.append("kind IN (" + ",".join("?" for _ in kinds) + ")")
            args.extend(kinds)
        scoped = c.execute("SELECT id FROM files WHERE " + " AND ".join(clauses), args)
        eligible = np.fromiter((r[0] for r in scoped), dtype=ids.dtype)
        order = order[np.isin(ids[order], eligible)]
    if keep and (left := keep.only()) is not None:
        order = order[np.isin(ids[order], np.fromiter(left, np.int64, len(left)))]
    candidates = order if keep else order[: max(limit * 6, 600)]
    for start in range(0, len(candidates), 512):
        batch = candidates[start:start + 512]
        batch_ids = [int(ids[idx]) for idx in batch]
        rows = _facts(batch_ids, done=False)
        for idx, fid in zip(batch, batch_ids):
            if exclude_id and fid == exclude_id:
                continue
            r = rows.get(fid)
            if not r or (root and r["root_id"] != root) or (kinds and r["kind"] not in kinds):
                continue
            if keep and not keep(r):
                continue
            score, key = float(sims[idx]), float(rank_by[idx])
            if fid in prompted:
                key += 0.6 * step
            out.append((key, score, fid))
            if keep and len(out) >= limit * 3:
                break
        if keep and len(out) >= limit * 3:
            break
    # Pictures whose own text (read by OCR) contains every word of the search float to the top, even when the model ranked them low.
    seen_ids = {fid for _, _, fid in out}
    written = 1.5 if not clues else (out[0][0] * (1.0 if len(tokens) > 1 else 0.7) if out else 0.0)
    for fid in _ocr_matches(tokens):
        read.add(fid)
        if fid in seen_ids or (exclude_id and fid == exclude_id):
            continue
        r = c.execute("SELECT id,name,path,root_id,kind,size,width,height,duration,fps,mtime,taken,codec,pal FROM files WHERE id=? AND status='done'", (fid,)).fetchone()
        if not r or (root and r["root_id"] != root) or (kinds and r["kind"] not in kinds) or (keep and not keep(r)):
            continue
        fits = float(clues.points[clues.where(np.array([fid]))[0]]) if clues else 0.0
        out.append((written + min(fits, 0.0), 0.3, fid))
    out.sort(key=lambda x: -x[0])
    takes = {}
    if fold:                                                   # several takes of one picture are one answer, at the best one's place
        first, takes = stacks_mod.fold([fid for _, _, fid in out], top=False)
        first = set(first)
        out = [x for x in out if x[2] in first]
    chosen = out[:limit]
    if not chosen:
        return []
    full = _cards(fid for _, _, fid in chosen)
    found = [_file_dict(full[fid], score) for _, score, fid in chosen if fid in full]
    for f in found:
        if f["id"] in takes:
            f["takes"] = takes[f["id"]]
        why = clues.why(f["id"]) if clues else []
        if carries := name_match.why(f["id"]):
            why += carries
        elif f["id"] in read:
            why.append("Text in the picture")
        elif f["id"] in prompted:
            why.append("In the prompt")
        if why:
            f["why"] = why
    return found


def _ocr_matches(tokens) -> list[int]:
    """Ids of pictures whose recognised text contains every word (at least three letters each) of the search."""
    words = [t for t in tokens if len(t) >= 3][:6]
    if not words:
        return []
    try:
        rows = db.conn().execute("SELECT id, ocr FROM files INDEXED BY idx_files_ocr_present WHERE status='done' AND ocr IS NOT NULL AND ocr != '' AND " + " AND ".join("ocr LIKE ?" for _ in words) + " LIMIT 300",
                                 [f"%{w}%" for w in words]).fetchall()
    except sqlite3.OperationalError:
        return []
    whole = [re.compile(rf"(?<!\w){re.escape(w)}s?(?!\w)" if len(w) < 5 else re.escape(w), re.I) for w in words]      # "car" is not in "card"
    return [r[0] for r in rows if all(rx.search(r[1]) for rx in whole)]


def _when(r):
    """The day a file was taken (EXIF / creation time) when known, otherwise when it was modified."""
    taken = r["taken"] if "taken" in r.keys() else None
    return taken if taken and taken > 0 else r["mtime"]


_GENERATORS = {k for k, *_ in names_mod.RULES} - {"whatsapp", "camera", "screenshot", "creation"}


def _source_matches(r, source):
    return _source_is(names_mod.source_of_row(r), source)


def _source_is(detected, source):
    detected = detected or "none"
    return detected not in _GENERATORS if source == "non_generated" else detected == source


def _search_filter(body):
    """Keep semantic results inside the same exact filters used by the library view."""
    color, source, project = body.get("color"), body.get("source"), body.get("project")
    filters = body.get("filters") or {}
    tagged = None
    if body.get("tag"):
        tagged = {r[0] for r in db.conn().execute("SELECT file_id FROM file_tags WHERE tag=?", (body["tag"],))}
    labelled = None
    if body.get("label"):
        wanted = [x for x in str(body["label"]).split(",") if x in LABELS]
        if wanted:
            labelled = {r[0] for r in db.conn().execute(
                f"SELECT file_id FROM file_labels WHERE label IN ({','.join('?' * len(wanted))})", wanted)}
    hidden = hide.ids()
    group = discover_mod.file_ids(str(body["discover"])) if body.get("discover") else None
    directory = os.path.normcase(body.get("directory") or "")
    pattern = body.get("pattern")
    extension = (body.get("extension") or "").lower()
    if not (extension or pattern or directory or color or source or project or tagged is not None or labelled is not None or hidden or group is not None or any(value is not None for value in filters.values())):
        return None
    members = None
    if project:
        members = _smart_space_ids(int(project))
        if members is None:
            members = {r[0] for r in db.conn().execute("SELECT file_id FROM project_files WHERE project_id=?", (project,))}

    def keep(r):
        if extension and os.path.splitext(r["path"])[1].lower() != extension:
            return False
        if pattern and (names_mod.source_of_row(r) or names_mod.signature(r["name"]) != pattern):
            return False
        if directory and os.path.normcase(os.path.dirname(r["path"])) != directory:
            return False
        if tagged is not None and r["id"] not in tagged:
            return False
        if labelled is not None and r["id"] not in labelled:
            return False
        if r["id"] in hidden or group is not None and r["id"] not in group:
            return False
        for key, column, comparison in (("min_size", "size", lambda a, b: a >= b),
                                        ("max_size", "size", lambda a, b: a <= b),
                                        ("min_width", "width", lambda a, b: a >= b),
                                        ("min_height", "height", lambda a, b: a >= b),
                                        ("min_duration", "duration", lambda a, b: a >= b),
                                        ("max_duration", "duration", lambda a, b: a <= b),
                                        ("min_fps", "fps", lambda a, b: a >= b),
                                        ("after", "taken", lambda a, b: a >= b),
                                        ("before", "taken", lambda a, b: a < b)):
            value = filters.get(key)
            have = _when(r) if column == "taken" else r[column]
            if value is not None and (have is None or not comparison(have, value)):
                return False
        if filters.get("min_pixels") is not None and (r["width"] is None or r["height"] is None or r["width"] * r["height"] < filters["min_pixels"]):
            return False
        if filters.get("codec") and r["codec"] != filters["codec"].lower():
            return False
        shape = filters.get("aspect")
        if shape:
            w, h = r["width"], r["height"]
            if not w or not h or not {"portrait": w < h, "landscape": w > h,
                                      "square": .9 <= w / h <= 1.1, "wide": w >= h * 1.7}.get(shape, False):
                return False
        if color and colors_mod.shares(r["pal"]).get(color, 0) < colors_mod.MIN_SHARE:
            return False
        if source and not _source_matches(r, source):
            return False
        return members is None or r["id"] in members

    # What narrows a lot and is known for every file at once goes first, so that only the files that are left are looked at one by one.
    @lru_cache(maxsize=1)
    def only():
        where, args, left = ["f.status='done'"], [], None
        if color:
            where.append(f"instr(f.pal, '\"{color}\"')>0 AND {_share_sql(color)}>={colors_mod.MIN_SHARE}" if color in _COLOUR_KEYS else "0")
        if extension:
            where.append("f.ext=? COLLATE NOCASE"); args.append(extension)
        if directory and _parents_ready(_library_generation()):
            where.append("f.parent=?"); args.append(directory)
        if len(where) > 1:
            left = set(_lists("f.id", "FROM files f WHERE " + " AND ".join(where), args)[0])
        if source or pattern:
            came = _origins()
            fits = {i for i, src in came.items() if src is None} if pattern else {i for i, src in came.items() if _source_is(src, source)}
            left = fits if left is None else left & fits
        for some in (members, tagged, labelled, group):
            if some is not None:
                left = set(some) if left is None else left & set(some)
        return left
    keep.only = only
    return keep


_CLUE_FIELDS = {"date": ("after", "before", "touch"), "color": ("color", "colors", "colors_of"), "mood": ("moods",), "place": ("place",), "length": ("min_duration", "max_duration"),
                "size": ("min_size", "max_size"), "res": ("min_pixels",), "shape": ("aspect",), "fps": ("min_fps",), "codec": ("codec",)}


def _join_thoughts(its: list[dict]) -> None:
    """A question told piece by piece. New details add up; a second date, place or type replaces the first, and so does
    everything in a thought that starts with "no, ..."."""
    for i, it in enumerate(its):
        keys = {c["key"] for c in it["chips"]} - {"text"}
        if it.get("instead") and keys & {"color", "mood"}:
            keys |= {"color", "mood"}                # "it was pastel", then "no, dark blue"
        now = {**it["filters"], **it["soft"]}
        for earlier in its[:i]:
            was = {**earlier["filters"], **earlier["soft"]}
            for key in keys if it.get("instead") else keys - {"color", "mood", "without", "favourite", "source"}:
                if key == "date" and not it.get("instead") and "after" in was and now["after"] <= was["after"] and was["before"] <= now["before"]:
                    _take_back(it, "date")           # "10 minutes ago", then "today": the first says more
                    break
                _take_back(earlier, key)


def _take_back(it: dict, key: str) -> None:
    """Forgets one thing that was read out of a question, and leaves the rest of it as it was."""
    for name in _CLUE_FIELDS.get(key, ()):
        it["soft"].pop(name, None); it["filters"].pop(name, None)
    if key == "color":
        it["color"], it["phrase"] = None, it["text"]
    elif key == "kind":
        it["kinds"] = []
    elif key == "source":
        it["source"] = None
    elif key == "favourite":
        it["favourite"] = False
    elif key == "without":
        it["without"] = None
    it["chips"] = [c for c in it["chips"] if c["key"] != key]


@app.post("/api/search")
def search(body: dict = Body(...)):
    kinds = body.get("kinds") or None
    root = body.get("root") or None
    limit = int(body.get("limit", 100))
    offset = int(body.get("offset", 0))
    keep = _search_filter(body)
    words = str(body.get("text") or "").strip()[:300]
    weight = body.get("text_weight")
    if body.get("reference_id"):
        fid = int(body["reference_id"])
        row = db.conn().execute("SELECT path,kind FROM files WHERE id=? AND status='done'", (fid,)).fetchone()
        if row is None or not Path(row["path"]).is_file():
            raise HTTPException(404, "Reference file is no longer indexed")
        try:
            q = embedder.embed_reference(Path(row["path"]), row["kind"], "")
        except (OSError, ValueError) as exc:
            raise HTTPException(400, str(exc)) from exc
        if words:
            q = search_mix.combine(q, embedder.embed_query(words), weight)
        return {"files": _rank(q, root, kinds, limit + offset, exclude_id=fid, keep=keep, fold=body.get("stacks") is True)[offset:]}
    if body.get("similar_to"):
        fid = int(body["similar_to"])
        r = db.conn().execute("SELECT vec FROM files WHERE id=?", (fid,)).fetchone()
        if not r or r["vec"] is None:
            raise HTTPException(400, "File not indexed yet")
        q = np.frombuffer(r["vec"], dtype=np.float32)
        if words:                                      # a reference plus words: "like this, but at night"
            q = search_mix.combine(q, embedder.embed_query(words), weight)
        return {"files": _rank(q, root, kinds, limit + offset, exclude_id=fid, keep=keep, fold=body.get("stacks") is True)[offset:]}
    qs = [q.strip() for q in (body.get("qs") or [body.get("q") or ""]) if q and q.strip()]
    if not qs:
        return {"files": []}
    its = [understand_mod.understand(q, **_ask_context(body)) for q in qs]
    contextual = body.get("contextual") is True
    if contextual:
        _join_thoughts(its)
    for i, (q, it) in enumerate(zip(qs, its)):
        for taken_back in body.get("ignore") or []:              # "date|the words it was said in": a clue the person removed
            key, _, words = str(taken_back).partition("|")
            if words == q:
                _take_back(it, key)
        for chip in it["chips"]:
            chip["q"] = i
    if contextual:
        for q, it in zip(qs, its):
            strict = re.match(r"^(only|strictly|exactly)\b", q, re.I)
            if strict:
                if "color" in it["soft"]:
                    it["color"] = it["soft"].pop("color")
                for key in ("after", "before"):
                    if key in it["soft"]:
                        it["filters"][key] = it["soft"].pop(key)
                it["text"] = re.sub(r"^(only|strictly|exactly)\b\s*", "", it["text"], flags=re.I)
            else:
                if it["color"]:
                    it["soft"]["color"], it["color"] = it["color"], None
                if {"after", "before"} <= it["filters"].keys():
                    for key in ("after", "before"):
                        it["soft"][key] = it["filters"].pop(key)
    merged, flt = dict(body), dict(body.get("filters") or {})
    soft = dict(body.get("soft") or {})              # soft hints: rank higher, never exclude
    for it in its:                                   # what was said joins what was already chosen; chosen filters win
        for k, v in it["filters"].items():
            flt.setdefault(k, v)
        for k, v in it.get("soft", {}).items():
            if contextual and k == "moods":
                soft[k] = list(dict.fromkeys([*soft.get(k, []), *v]))
            elif contextual:
                soft[k] = v                          # the newest is the one meant
            else:
                soft.setdefault(k, v)
        if it["color"] and not merged.get("color"):
            merged["color"] = it["color"]
        if it["source"] and not merged.get("source"):
            merged["source"] = it["source"]
        if it["favourite"] and not merged.get("tag"):
            merged["tag"] = FAVOURITE
        if it["kinds"] and not kinds:
            kinds = it["kinds"]
    if contextual:                                   # "a red car", then "with a blue sky": both colours count
        said = list(dict.fromkeys(k for it in its for k in (it["soft"].get("colors") or [it["soft"].get("color")]) if k))
        if len(said) > 1:
            soft["color"], soft["colors"] = said[0], said
        soft["colors_of"] = [k for it in its for k in it["soft"].get("colors_of") or []]
    if "after" in flt or "before" in flt:            # an exact date wins over a vague one
        soft.pop("after", None); soft.pop("before", None)
    if merged.get("color"):
        soft.pop("color", None)
    place_roots = _place_roots(soft.get("place"))
    has_text = any(it["text"] for it in its)
    now = _ask_context(body)["now"]
    if not has_text and not contextual:              # nothing to rank by meaning: the soft hints become the filters
        if "after" in soft:
            flt.setdefault("after", soft["after"]); flt.setdefault("before", soft["before"])
        if soft.get("color") and not merged.get("color"):
            merged["color"] = soft["color"]
        if len(place_roots) == 1 and not root:
            root = merged["place_root"] = next(iter(place_roots))
    merged["filters"] = flt
    keep = _search_filter(merged)
    chips = [c for it in its for c in it["chips"]]
    if contextual and not has_text and not any(it["without"] for it in its):
        return {"files": _remembered(soft, place_roots, now, root, kinds, keep, limit, offset), "understood": chips}
    if not has_text and (kinds or flt or merged.get("color") or merged.get("source") or merged.get("tag") or merged.get("place_root")):
        # "files from 1 month ago", "red photos": nothing to look for by meaning, so these are just the matching files
        params = {k: v for k, v in flt.items() if k in _DETAIL_PARAMS}
        found = files(kind=kinds[0] if kinds and len(kinds) == 1 else None, color=merged.get("color"), source=merged.get("source"),
                      tag=merged.get("tag"), root=root, directory=body.get("directory"), limit=limit + offset, **params)["files"][offset:]
        return {"files": found, "understood": chips}
    if body.get("first") and contextual and not embedder.loaded():
        # File Mind has just started and the model is still loading. Names, dates and colours need no model, so they answer now;
        # "waiting" tells the app to ask once more for the full answer.
        found = _first_answer([[named.words(it["text"]), it.get("typed") or []] for it in its if it["text"]], soft, place_roots, now, root, kinds, keep, limit)
        return {"files": found, "understood": chips, "waiting": True}
    vecs, negs, said = [], [], []
    for q, it in zip(qs, its):
        if it["without"]:
            negs.append(embedder.embed_query(it["without"]))
        if contextual and has_text and not it["text"]:
            continue
        text = it["phrase"] or it["text"] or {"video": "a video", "image": "a photo", "audio": "a sound"}.get(kinds[0] if kinds else "", q)
        vecs.append(embedder.embed_query(text))
        if it["phrase"] or it["text"]:
            said.append([named.words(text), it.get("typed") or []])
    qvec = vecs[0] if len(vecs) == 1 else np.vstack(vecs)
    neg = None
    if negs:
        neg = np.mean(negs, axis=0); neg /= np.linalg.norm(neg) or 1
    clues = recall.Clues(_recall_library(), soft, place_roots, now) if soft else None
    found = _rank(qvec, root, kinds, limit + offset, said=said, keep=keep, neg=neg, fold=body.get("stacks") is True,
                  clues=clues)[offset:]
    return {"files": found, "understood": chips}


def _place_roots(place: str | None) -> set[int]:
    """Indexed folders whose path names the place ("desktop" -> C:/Users/me/Desktop)."""
    if not place:
        return set()
    out = set()
    for r in db.conn().execute("SELECT id, path FROM roots"):
        parts = [p for p in re.split(r"[\\/]+", (r["path"] or "").lower()) if p]
        if any(p == place or p.startswith(place) for p in parts):
            out.add(r["id"])
    return out


_recall_cache: tuple | None = None
_recall_lock = threading.Lock()


def _recall_library() -> recall.Library:
    """Dates and colours of the whole library, ready for scoring. When files changed only those are read again."""
    global _recall_cache
    with _recall_lock:
        c = db.conn()
        generation, colours = _library_generation(), (db.DB_PATH, indexer.looks_epoch)
        if _recall_cache is None or generation is None or _recall_cache[0] != generation or _recall_cache[1] != colours:
            lib = _recall_cache[2] if _recall_cache and _recall_cache[1] == colours else recall.Library()
            now = np.array([tuple(r) for r in c.execute("SELECT id, COALESCE(mtime, 0) FROM files INDEXED BY idx_files_status_mtime WHERE status='done'")],
                           np.float64).reshape(-1, 2)
            drop, read = lib.changed(now[:, 0].astype(np.int64), now[:, 1])
            if len(drop) or len(read):
                rows = []
                if len(read) > 4000:
                    rows = c.execute(f"SELECT {recall.Library.COLUMNS} FROM files WHERE status='done'").fetchall()
                    drop = lib.ids
                else:
                    for i in range(0, len(read), 500):
                        part = read[i:i + 500].tolist()
                        rows += c.execute(f"SELECT {recall.Library.COLUMNS} FROM files WHERE id IN ({','.join('?' * len(part))})", part).fetchall()
                lib = lib.merged(drop, rows)
            _recall_cache = (generation, colours, lib)
        lib = _recall_cache[2]
        lib.set_opened(opened.times())
        return lib


def _first_answer(said, soft, place_roots, now, root, kinds, keep, limit) -> list[dict]:
    """What can be said without the model: files with these words in their name or folder, put in order by the other clues."""
    lib, c = _recall_library(), db.conn()
    clues = recall.Clues(lib, soft, place_roots, now)
    # One word at a time as well: without the model a file with some of the words is all there is to go by.
    words = [[way] for way in dict.fromkeys(w for ways in said for way in ways for w in way)]
    match, single = named.match(said), named.match([[w] for w in words])
    carried = 6.0 * match.where(lib.ids) + 4.0 * single.where(lib.ids)
    if not carried.any() and not clues:
        return []
    order = np.lexsort((-np.maximum(lib.mtime, lib.opened), -np.round(carried + clues.points, 1)))
    if not clues:
        order = order[carried[order] > 0]
    out = []
    for i in range(0, min(len(order), 4000), 400):
        part = lib.ids[order[i:i + 400]].tolist()
        rows = _facts(part)
        cards = _cards((k for k in part if k in rows), done=True)
        for k in part:
            r = rows.get(k)
            if r is None or (root and r["root_id"] != root) or (kinds and r["kind"] not in kinds) or (keep and not keep(r)):
                continue
            f = _file_dict(cards[k])
            if why := clues.why(k) + (match.why(k) or single.why(k)):
                f["why"] = why
            out.append(f)
            if len(out) >= limit:
                return out
    return out


def _remembered(soft, place_roots, now, root, kinds, keep, limit, offset) -> list[dict]:
    """A memory with nothing to search by meaning ("the red one from 10 minutes ago"): best fit first, then newest.
    Files that fit less than half of it are left out, unless hardly anything fits."""
    clues = recall.Clues(_recall_library(), soft, place_roots, now)
    lib, c = clues.lib, db.conn()
    order = np.lexsort((-np.maximum(lib.mtime, lib.opened), -np.round(clues.points, 1)))
    if clues:
        fitting = np.flatnonzero(clues.share()[order] >= 0.5)
        order = order[: max(int(fitting[-1]) + 1 if len(fitting) else 0, 200)]
    want, ids = offset + limit, []
    for i in range(0, len(order), 400):              # from the best on, only as far as this page needs
        part = lib.ids[order[i:i + 400]].tolist()
        rows = _facts(part)
        ids += [k for k in part if (r := rows.get(k)) is not None and (not root or r["root_id"] == root)
                and (not kinds or r["kind"] in kinds) and (not keep or keep(r))]
        if len(ids) >= want:
            break
    ids = ids[offset:want]
    page = {i: _file_dict(r) for i, r in _cards(ids).items()}
    out = [page[i] for i in ids if i in page]
    for f in out:
        if why := clues.why(f["id"]):
            f["why"] = why
    return out


_DETAIL_PARAMS = {"after", "before", "min_size", "max_size", "min_width", "min_height", "min_pixels", "min_duration", "max_duration", "min_fps", "aspect", "codec"}


def _ask_context(body: dict) -> dict:
    """The clock and region the person is in, so "yesterday" and "5/8" mean what they mean to them."""
    return {"now": float(body.get("now") or time.time()), "utc_offset_min": int(body.get("utc_offset_min") or 0),
            "day_first": bool(body.get("day_first", True))}


@app.post("/api/understand")
def understand_endpoint(body: dict = Body(...)):
    """Reads a typed or spoken question into exact filters plus the words left for the meaning search."""
    return understand_mod.understand(str(body.get("text") or "")[:400], **_ask_context(body))


@app.get("/api/model")
def model_status():
    return fetch_mod.status()


@app.post("/api/model/download")
def model_download():
    import threading
    fetch_mod.start(on_done=lambda: threading.Thread(target=_warm_ideas, daemon=True).start())
    return fetch_mod.status()


@app.get("/api/voice/model")
def voice_model():
    """The voice model: downloaded or not, and progress."""
    return voice_stream.status()


@app.post("/api/voice/model")
def voice_model_prepare(lang: str = "", repair: bool = False):
    if not lang:
        return voice_stream.prepare()
    from . import tiny_asr
    return tiny_asr.prepare_language(lang, repair)


@app.post("/api/voice/warm")
def voice_warm():
    """Someone is about to speak: get the model ready behind the scenes. Answers at once."""
    import threading
    threading.Thread(target=voice_stream.warm, daemon=True).start()
    return {"ready": voice_stream.ready_partial()}


def _prepare_search(text: str, ctx: dict):
    """The likely final words of a spoken question: read them for meaning now, so the search itself is instant."""
    if embedder.loaded():
        words = understand_mod.understand(text, **_ask_context(ctx))
        if words["text"]:
            embedder.embed_query(words["phrase"])


@app.websocket("/api/voice/stream")
async def voice_stream_ws(ws: WebSocket):
    """Live dictation. The HTTP guard does not see WebSockets, so the token is checked here, and a browser page
    (which always sends an Origin header) is refused."""
    token = ws.query_params.get("fm_token") or ws.headers.get("x-filemind-token") or ""
    host = ws.headers.get("host", "")
    if ws.headers.get("origin") or (host.rsplit(":", 1)[0] not in _allowed_hosts() and host not in _allowed_hosts()) \
            or (_TOKEN and not hmac.compare_digest(token, _TOKEN)):
        await ws.close(code=1008)
        return
    await ws.accept()
    try:
        options = {}
        if "tiny" in ws.query_params:
            from . import tiny_asr
            import asyncio
            lang = ws.query_params["tiny"]
            try:
                await asyncio.to_thread(tiny_asr.read, lang)
            except Exception:
                await ws.send_json({"type": "error", "code": "tiny_unavailable",
                                    "message": "TinyASR unavailable. Choose Windows speech in Settings."})
                return
            options = dict(make_recogniser=lambda: tiny_asr.Recogniser(lang), require_model=False)
        else:
            voice_warm()
        await voice_stream.run(ws, lambda text, ctx: understand_mod.understand(text, **_ask_context(ctx)),
                               prepare_fn=_prepare_search, **options)
    finally:
        try:
            await ws.close()                      # a proper close, so the app still receives the last message
        except Exception:
            pass


@app.post("/api/index/speed")
def index_speed(body: dict = Body(...)):
    """How hard indexing works the PC: quiet, balanced or fast. Takes effect immediately, even mid-run."""
    try:
        return {"level": indexer.set_speed(str(body.get("level", "")))}
    except ValueError as e:
        raise HTTPException(400, str(e))


@app.post("/api/search/image")
async def search_by_image(file: UploadFile = File(...), root: int | None = None, limit: int = 100,
                          text: str = "", text_weight: float = search_mix.DEFAULT_TEXT_WEIGHT, directory: str | None = None):
    tmp = extract.TMP_DIR / f"query_{int(time.time()*1000)}{Path(file.filename).suffix}"
    tmp.write_bytes(await file.read())
    try:
        kind = extract.kind_of(Path(file.filename).suffix.lower())
        if kind not in ("image", "video", "audio"):
            raise HTTPException(400, "Drop a picture, a video clip or a sound to find things that look or sound like it")
        q = embedder.embed_reference(tmp, kind, "")
        if text.strip():
            q = search_mix.combine(q, embedder.embed_query(text.strip()[:300]), text_weight)
    finally:
        tmp.unlink(missing_ok=True)
    return {"files": _rank(q, root, None, limit, keep=_search_filter({"directory": directory}) if directory else None)}


@app.get("/api/stats")
def stats():
    c = db.conn()
    shown = hide.sql()
    kinds = {r["kind"]: r["n"] for r in c.execute(f"SELECT kind, COUNT(*) n FROM files f WHERE status='done'{' AND ' + shown if shown else ''} GROUP BY kind")}
    return {"total": sum(kinds.values()), "kinds": kinds, "hidden": hide.count(), "show_hidden": hide.revealed(),
            "unassigned": c.execute("SELECT COUNT(*) FROM files WHERE status='done' AND id NOT IN (SELECT file_id FROM project_files)").fetchone()[0],
            "renames": c.execute("SELECT COUNT(*) FROM proposed_names").fetchone()[0]}


@app.get("/api/duplicates")
def duplicate_candidates(focus: int | None = None, rescan: bool = False, cached_only: bool = False, every: bool = False):
    """The last scan is kept in the index: opening the page costs nothing. When the library changed since, files that are gone or
    changed are left out of it and the new ones are compared behind the scenes, for the next time the page opens.
    every: all the sets instead of the first ones."""
    if focus is not None:
        return _dup_payload(duplicates_mod.groups(focus=focus)) | {"stale": False, "scanned": time.time(), "cached": False}
    if not rescan and (kept := duplicates_mod.kept(1 << 30 if every else duplicates_mod.SHOWN)):
        if kept["stale"] and not indexer.state["running"]:
            threading.Thread(target=duplicates_mod.freshen, daemon=True).start()
        if every:
            threading.Thread(target=duplicates_mod.measure_rest, daemon=True).start()
        return _dup_payload(kept, measure=not every) | {"stale": kept["stale"], "scanned": kept["scanned"], "waste": kept["waste"], "cached": True}
    if cached_only:
        return {"exact": [], "visual": [], "total_exact": 0, "total_visual": 0, "stale": False, "scanned": 0, "waste": 0, "cached": True}
    found = duplicates_mod.scan()
    return _dup_payload(found) | {"stale": False, "scanned": found["scanned"], "waste": found["waste"], "cached": False}


def _dup_payload(result, measure=True):
    ids = {fid for category in ("exact", "visual") for group in result[category] for fid in group}
    c = db.conn()
    rows = {i: _file_dict(r) for i, r in _cards(ids).items()}
    return {"exact": [[rows[fid] for fid in group if fid in rows] for group in result["exact"]],
            "visual": [[rows[fid] for fid in group if fid in rows] for group in result["visual"]],
            "exact_info": duplicates_mod.describe(result["exact"], True),
            "visual_info": duplicates_mod.describe(result["visual"], False, measure),
            "total_exact": result["total_exact"], "total_visual": result["total_visual"]}


@app.post("/api/moments/search")
def search_moments(body: dict = Body(...)):
    hits = moments_mod.search(body.get("q", ""), int(body.get("limit", 40)))
    c = db.conn()
    for h in hits:                                  # the apps need the whole file to open it at that moment
        row = c.execute("SELECT * FROM files WHERE id=?", (h["file_id"],)).fetchone()
        if row is not None:
            h["file"] = _file_dict(row)
    return {"moments": [h for h in hits if "file" in h]}


@app.post("/api/moments/queue")
def moments_queue(body: dict = Body(...)):
    """{ids} or {all: true}: analyse these videos in the background so searches can find moments inside them."""
    ids = [int(i) for i in body.get("ids") or []][:5000]
    return moments_mod.queue(ids, bool(body.get("all")))


@app.get("/api/moments/queue")
def moments_queue_status():
    return moments_mod.queue_status()


@app.get("/api/moments/{fid}/frame")
def moment_frame(fid: int, t: float = 0):
    try:
        out = moments_mod.frame_at(fid, t)
    except FileNotFoundError as exc:
        raise HTTPException(404, str(exc)) from exc
    if out is None:
        raise HTTPException(404, "No picture for that moment.")
    return FileResponse(out, media_type="image/jpeg")


@app.get("/api/moments/{fid}")
def moment_status(fid: int):
    try:
        return moments_mod.status(fid)
    except FileNotFoundError as exc:
        raise HTTPException(404, str(exc)) from exc


@app.post("/api/moments/{fid}")
def analyze_moments(fid: int):
    try:
        return moments_mod.start(fid)
    except FileNotFoundError as exc:
        raise HTTPException(404, str(exc)) from exc


# This version of the picture has been read. The date is compared as a number: SQLite writes fewer digits than Python, and as text
# the two never matched, so the same ten pictures were read again for ever.
_READ = "(ocr_key IS NOT NULL AND CAST(ocr_key AS INTEGER) = size AND abs(CAST(substr(ocr_key, instr(ocr_key, ':') + 1) AS REAL) - mtime) < 0.001)"


@app.get("/api/ocr/pending")
def ocr_pending(limit: int = 20, mode: str = "screens"):
    """Pictures still to be read for text. 'screens' means screenshots and PNGs; 'all' every picture; 'off' none."""
    if mode == "off":
        return {"files": []}
    where = f"kind='image' AND status='done' AND seq_json IS NULL AND NOT {_READ}"
    limit = max(1, min(limit, 100))
    if mode == "all":
        rows = db.conn().execute(f"SELECT id, path FROM files WHERE {where} ORDER BY mtime DESC LIMIT ?", (limit,)).fetchall()
    else:                                           # screenshots: by name, by folder, or by an exact screen size
        rows = [r for r in db.conn().execute(f"SELECT id, name, path, width, height FROM files WHERE {where} ORDER BY mtime DESC LIMIT 3000")
                if names_mod.source_of_row(r) == "screenshot"][:limit]
    return {"files": _ocr_existing(rows)}


def _ocr_existing(rows) -> list[dict]:
    """Only pictures that are still on disk: a moved or deleted one is marked as looked-at, so Windows OCR is not
    asked to open it (it throws FileNotFound) and it is not offered again until it changes."""
    out, gone = [], []
    for r in rows:
        (out if os.path.exists(r["path"]) else gone).append(r)
    if gone:
        c = db.conn()
        for r in gone:
            c.execute("UPDATE files SET ocr_key=(size || ':' || mtime) WHERE id=?", (r["id"],))
        c.commit()
    return [{"id": r["id"], "path": r["path"]} for r in out]


@app.post("/api/ocr")
def ocr_store(body: dict = Body(...)):
    """{read: [{id, text}]} or one {id, text}: the text these pictures contain (empty is fine: it will not be asked for again
    until the file changes)."""
    many = body.get("read")
    c = db.conn()
    kept = 0
    for one in many if many is not None else [body]:
        r = c.execute("SELECT size, mtime FROM files WHERE id=?", (int(one.get("id") or 0),)).fetchone()
        if not r:
            continue                                    # deleted while it was being read
        text = " ".join(str(one.get("text") or "").split())[:20000]
        c.execute("UPDATE files SET ocr=?, ocr_key=? WHERE id=?", (text, f"{r['size']}:{r['mtime']}", int(one["id"])))
        kept += 1
    c.commit()
    if many is None and not kept:
        raise HTTPException(404)
    return {"ok": True}


@app.get("/api/info/{fid}")
def info(fid: int):
    c = db.conn()
    r = c.execute("SELECT * FROM files WHERE id=?", (fid,)).fetchone()
    if not r:
        raise HTTPException(404)
    colors = _palette(r["thumb"], r["mtime"]) if r["thumb"] else []
    projs = [{"id": p["id"], "name": p["name"]} for p in c.execute(
        "SELECT p.* FROM projects p JOIN project_files pf ON pf.project_id=p.id WHERE pf.file_id=?", (fid,))]
    for p in c.execute("SELECT p.id,p.name FROM projects p JOIN smart_spaces s ON s.project_id=p.id"):
        if fid in _smart_space_ids(p["id"]):
            projs.append({"id": p["id"], "name": p["name"]})
    pn = c.execute("SELECT new_name FROM proposed_names WHERE file_id=?", (fid,)).fetchone()
    d = _file_dict(r)
    d["ocr"] = (r["ocr"] or "")[:4000] if "ocr" in r.keys() else ""
    if made := prompts.load(r["prompt"]):
        d["prompt"] = {**made, "files": len(prompts.same(fid))}
    d.update(colors=colors, projects=projs, found_projects=discover_mod.projects_of(fid), proposed=pn["new_name"] if pn else None,
             folder=os.path.dirname(r["path"]), error=r["error"],
             # Measured when the file was read; only a file that predates that is opened here.
             dimensions=[r["width"], r["height"]] if r["width"] and r["height"] and not r["seq_json"]
             else _original_dimensions(r["path"], r["kind"], r["mtime"] or 0),
             meta=names_mod.parse(r["name"]),
             tags=tags_mod.for_vector(np.frombuffer(r["vec"], dtype=np.float32)) if r["vec"] is not None else [],
             swatches=[{"key": k, "share": v, "swatch": dict((x, h) for x, _, h in colors_mod.SWATCHES)[k]}
                       for k, v in colors_mod.shares(r["pal"]).items() if v >= 0.06][:5])
    return d


@lru_cache(maxsize=1024)
def _palette(thumb: str, mtime: float) -> list[str]:
    """The main colours of a preview, dark to light."""
    try:
        from PIL import Image
        with Image.open(extract.THUMB_DIR / thumb) as im:
            im.draft("RGB", (120, 120))
            im = im.convert("RGB").resize((120, 120))
            q = im.quantize(colors=12, method=Image.Quantize.MEDIANCUT)
            pal = q.getpalette()
            rgb = [tuple(pal[i * 3:i * 3 + 3]) for n, i in q.getcolors() if n > 40]      # ignore specks
            rgb.sort(key=lambda c: 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2])
            return ["#%02x%02x%02x" % c for c in rgb]
    except Exception as e:
        print(f"File Mind: could not read the colours of {thumb}: {e}", flush=True)
        return []


@lru_cache(maxsize=4096)
def _original_dimensions(path: str, kind: str, mtime: float) -> list[int] | None:
    """Read dimensions from the original only when its details are opened."""
    try:
        if kind == "image":
            from PIL import Image
            with Image.open(path) as image:
                return list(image.size)
        if kind == "video":
            probe = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                                    "stream=width,height", "-of", "json", path], capture_output=True,
                                   text=True, timeout=5, check=True)
            stream = json.loads(probe.stdout).get("streams", [{}])[0]
            if stream.get("width") and stream.get("height"):
                return [int(stream["width"]), int(stream["height"])]
    except (OSError, ValueError, IndexError, KeyError, subprocess.SubprocessError):
        pass
    return None


@app.get("/api/transcript/{fid}")
def transcript_status(fid: int):
    try:
        return transcribe_mod.status(fid)
    except FileNotFoundError as exc:
        raise HTTPException(404, str(exc)) from exc


@app.post("/api/transcript/{fid}")
def transcript_start(fid: int):
    try:
        return transcribe_mod.start(fid)
    except FileNotFoundError as exc:
        raise HTTPException(404, str(exc)) from exc


@app.get("/api/wave/{fid}")
def wave(fid: int):
    """Real waveform peaks (48 bars, 0..1) and duration for an audio file; cached on disk."""
    r = db.conn().execute("SELECT path, size, mtime FROM files WHERE id=?", (fid,)).fetchone()
    if not r or not os.path.exists(r["path"]):
        raise HTTPException(404)
    if (kept := waves.read(fid, r["size"], r["mtime"])) is not None:
        return kept
    N = waves.BARS
    peaks, dur = [0.3] * N, 0.0
    try:
        p = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", r["path"]],
                           capture_output=True, text=True, timeout=30)
        dur = media_meta.parse_duration(p.stdout) or 0.0      # 'N/A' for some files: measured from the decode below
        raw = subprocess.run(["ffmpeg", "-v", "error", "-t", "1800", "-i", r["path"], "-ac", "1", "-ar", "2000", "-f", "s16le", "-"],
                             capture_output=True, timeout=120).stdout
        a = np.abs(np.frombuffer(raw, dtype=np.int16).astype(np.float32))
        if not dur and len(a):
            dur = round(len(a) / 2000, 3)
        if len(a) >= N:
            bins = np.array_split(a, N)
            pk = np.array([b.max() for b in bins])
            pk = (pk / (pk.max() or 1)) ** 0.6          # gentle curve so quiet parts stay visible
            peaks = [round(float(max(0.06, x)), 3) for x in pk]
    except Exception as e:
        print(f"File Mind: no waveform for file {fid}: {e}", flush=True)
    out = {"peaks": peaks, "duration": dur}
    waves.keep(fid, r["size"], r["mtime"], out)
    return out


@app.get("/api/thumb/{fid}")
def thumb(fid: int):
    r = db.conn().execute("SELECT thumb FROM files WHERE id=?", (fid,)).fetchone()
    if not r or not r["thumb"]:
        raise HTTPException(404)
    return FileResponse(extract.THUMB_DIR / r["thumb"], headers={"Cache-Control": "max-age=86400"})


@app.get("/api/file/{fid}")
def open_file(fid: int):
    r = db.conn().execute("SELECT path, seq_json, fps FROM files WHERE id=?", (fid,)).fetchone()
    if not r or not os.path.exists(r["path"]):
        raise HTTPException(404)
    if r["seq_json"]:                                   # a sequence plays as its preview video (made by /api/sequence/{id}/proxy)
        info = sequences_mod.load(r["seq_json"])
        video = sequences_mod.proxy_path(info, r["fps"] or sequences_mod.DEFAULT_FPS) if info else None
        if video is None or not video.exists():
            raise HTTPException(404, "The preview of this sequence has not been made yet.")
        return FileResponse(video, media_type="video/mp4")
    return FileResponse(r["path"])


def _mov_path(fid: int) -> Path:
    row = db.conn().execute("SELECT path FROM files WHERE id=? AND kind='video'", (fid,)).fetchone()
    if not row or Path(row["path"]).suffix.lower() != ".mov" or not os.path.isfile(row["path"]):
        raise HTTPException(404, "Movie unavailable")
    return Path(row["path"])


@app.post("/api/mov/{fid}/preview")
def prepare_mov(fid: int):
    path = _mov_path(fid)
    try:
        made = sequences_mod.build_mov_preview(path, fid)
    except (OSError, RuntimeError, subprocess.SubprocessError):
        raise HTTPException(422, "Could not prepare movie preview") from None
    return {"ready": True, "path": str(made)}


@app.get("/api/mov/{fid}/preview.mp4")
def play_mov(fid: int):
    preview = sequences_mod.mov_preview_path(_mov_path(fid), fid)
    if not preview.is_file():
        raise HTTPException(404, "Movie preview unavailable")
    return FileResponse(preview, media_type="video/mp4")


@app.post("/api/sequence/{fid}/proxy")
def sequence_proxy(fid: int):
    """Makes the preview video of a sequence (a minute at most for a long one) so it can be played."""
    r = db.conn().execute("SELECT seq_json, fps FROM files WHERE id=?", (fid,)).fetchone()
    info = sequences_mod.load(r["seq_json"]) if r else None
    if not info:
        raise HTTPException(404, "That is not an image sequence.")
    try:
        made = sequences_mod.build_proxy(info, r["fps"] or sequences_mod.DEFAULT_FPS)
    except Exception as exc:
        logging.getLogger("filemind").warning("sequence preview failed", exc_info=True)
        raise HTTPException(500, f"The preview could not be made: {exc}") from exc
    return {"ok": True, "path": str(made)}


@app.post("/api/sequence/{fid}/fps")
def sequence_fps(fid: int, body: dict = Body(...)):
    """{fps}: the playback speed of a sequence (the preview is made again at that speed)."""
    fps = float(body.get("fps") or 0)
    if not 1 <= fps <= 240:
        raise HTTPException(400, "Choose a speed between 1 and 240 frames per second.")
    c = db.conn()
    r = c.execute("SELECT seq_json FROM files WHERE id=?", (fid,)).fetchone()
    info = sequences_mod.load(r["seq_json"]) if r else None
    if not info:
        raise HTTPException(404, "That is not an image sequence.")
    c.execute("UPDATE files SET fps=?, duration=? WHERE id=?", (fps, sequences_mod.span(info) / fps, fid))
    c.commit()
    return {"fps": fps}


@app.post("/api/file_actions")
def file_actions(body: dict = Body(...)):
    """Apply a deliberate file action to indexed originals; never overwrite a destination."""
    action = body.get("action")
    ids = body.get("file_ids")
    if action not in {"copy", "move", "delete"} or not isinstance(ids, list) or not ids or len(ids) > 500 or any(type(i) is not int for i in ids):
        raise HTTPException(400, "Choose files and a valid action.")
    ids = list(dict.fromkeys(ids))
    c = db.conn()
    files = [c.execute("SELECT id, path, seq_json FROM files WHERE id=?", (fid,)).fetchone() for fid in ids]
    if any(r is None or not Path(r["path"]).is_file() for r in files):
        raise HTTPException(404, "One or more files are no longer at their indexed locations.")

    def paths_of(r):                                    # a sequence is every one of its frames
        info = sequences_mod.load(r["seq_json"]) if r["seq_json"] else None
        return sequences_mod.frame_paths(info) if info else [r["path"]]
    if action == "delete":
        since = indexer.removal_epoch
        paths = {r["id"]: paths_of(r) for r in files}
        failed, began = None, time.time()
        try:
            there = [os.path.normpath(p) for each in paths.values() for p in each if os.path.exists(p)]
            if there:
                send2trash(there)                   # all in one go: Windows takes a list as fast as a single file
        except OSError as exc:
            failed = exc
        went = list(paths) if failed is None else [fid for fid, each in paths.items() if not any(os.path.exists(p) for p in each)]
        if went:                                    # the rows, their tags, moments, names and thumbnails
            _bin_with_undo(c, {fid: paths[fid] for fid in went}, began, str(body.get("group") or "") or None)
        if failed is not None:
            raise HTTPException(500, f"Moved {len(went)} files to Trash; the next file failed: {failed}") from failed
        return {"done": len(went), "action": action, "ids": went, "since": since, "epoch": indexer.removal_epoch}
    destination = Path(str(body.get("destination") or "")).expanduser()
    if not destination.is_dir():
        raise HTTPException(400, "Choose an existing destination folder.")
    ops = []
    for r in files:
        if r["seq_json"]:                               # every frame, under its own name; the row itself is re-read afterwards
            ops += [{"old": p, "new": str(destination / Path(p).name), "file_id": 0} for p in paths_of(r)]
        else:
            ops.append({"old": r["path"], "new": str(destination / Path(r["path"]).name), "file_id": r["id"]})
    if len({os.path.normcase(op["new"]) for op in ops}) != len(ops) or any(os.path.exists(op["new"]) for op in ops):
        raise HTTPException(409, "A file with that name already exists in the destination. Nothing was changed.")
    result = commit_mod.run(ops, action)
    _undo_commit(result, "Moved {n}" if action == "move" else "Copied {n}")
    if action == "move":
        for r in files:
            if r["seq_json"]:
                _drop_files(c, "id=?", (r["id"],))      # the next folder scan registers it again at its new place
    return result


def _bin_with_undo(c, paths: dict[int, list[str]], began: float, group: str | None) -> None:
    """Forgets files that went to the Recycle Bin, and remembers all that was known about them until it is too late to undo."""
    went = tuple(paths)
    marks = ",".join("?" * len(went))
    saved = [undo_mod.rows(c, "files", f"id IN ({marks})", went)]
    saved += [undo_mod.rows(c, table, f"file_id IN ({marks})", went) for table in indexer._FILE_LINKS]
    previews: list[Path] = []
    _drop_files(c, f"id IN ({marks})", went, previews)

    def back() -> int:
        came = {os.path.normcase(p) for p in recycle.restore([p for each in paths.values() for p in each], began)}
        ids = {fid for fid, each in paths.items() if each and all(os.path.normcase(p) in came for p in each)}
        if ids:
            c = db.conn()
            for each in (paths[i] for i in ids):                 # the folder watcher may have met one of them again already
                c.execute("DELETE FROM files WHERE path=?", (each[0],))
            # A file that was added in the meantime can have been given the number of one that had gone.
            free = max(c.execute("SELECT COALESCE(MAX(id), 0) FROM files").fetchone()[0], *went) + 1
            as_now = {}
            for i in sorted(ids):
                if c.execute("SELECT 1 FROM files WHERE id=?", (i,)).fetchone():
                    as_now[i], free = free, free + 1
                else:
                    as_now[i] = i
            for table in saved:
                undo_mod.put(c, table, as_now)
            c.commit()
            _forget_metadata()
            indexer.invalidate()
            stacks_mod.forget()
        return len(ids)
    undo_mod.add("Moved {n} to the Recycle Bin", len(went), back, lambda: indexer.delete_previews(previews), went, group)


def _undo_commit(result: dict, text: str) -> None:
    """Offers to take back what commit.run did."""
    if result.get("commit_id") and result.get("done"):
        undo_mod.add(text, result["done"], lambda: commit_mod.undo(result["commit_id"]).get("restored", 0))


def _forget_metadata() -> None:
    global _tag_cache, _label_cache
    _tag_cache = _label_cache = None
    keywords.kick()


@app.get("/api/undo")
def undo_latest():
    """What would be taken back: {id, text}, or nothing."""
    return undo_mod.latest() or {}


@app.post("/api/undo")
def undo_run(body: dict = Body(default={})):
    """{id?}: takes back the latest thing that was done to files, or that one. {text, done, of, marks, ids}."""
    return undo_mod.take_back(int(body["id"]) if body.get("id") else None) or {}


@app.post("/api/reveal/{fid}")
def reveal(fid: int):
    r = db.conn().execute("SELECT path FROM files WHERE id=?", (fid,)).fetchone()
    if not r:
        raise HTTPException(404)
    p = os.path.normpath(r["path"])
    if not os.path.exists(p):
        raise HTTPException(404, "That file is no longer at its old location.")
    if os.name == "nt":
        # Explorer wants the whole thing as ONE argument:  /select,"C:\path with spaces\file.png"
        subprocess.Popen(f'explorer /select,"{p}"')
        return {"ok": True, "where": "File Explorer"}
    if sys.platform == "darwin":
        subprocess.Popen(["open", "-R", p])
        return {"ok": True, "where": "Finder"}
    try:                                              # Linux: highlight it if the file manager supports that
        ok = subprocess.run(["dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.FileManager1",
                             "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems",
                             f"array:string:{Path(p).as_uri()}", "string:"], capture_output=True, timeout=3).returncode == 0
    except Exception:
        ok = False
    if not ok:
        subprocess.Popen(["xdg-open", os.path.dirname(p)])
    return {"ok": True, "where": "your file manager"}


# ---------------------------------------------------------------- projects (virtual)
@app.get("/api/projects")
def projects():
    c = db.conn()
    out = []
    for p in c.execute("SELECT * FROM projects ORDER BY name COLLATE NOCASE").fetchall():
        smart_ids = _smart_space_ids(p["id"])
        if smart_ids is None:
            n = c.execute("SELECT COUNT(*) FROM project_files WHERE project_id=?", (p["id"],)).fetchone()[0]
            cover = c.execute("SELECT f.id, f.kind FROM project_files pf JOIN files f ON f.id=pf.file_id "
                              "WHERE pf.project_id=? AND ((f.thumb IS NOT NULL AND f.thumb!='') OR f.kind='audio') ORDER BY f.mtime DESC LIMIT 3", (p["id"],)).fetchall()
        else:
            n = len(smart_ids)
            cover = c.execute(f"SELECT id,kind FROM files WHERE id IN ({','.join('?' for _ in smart_ids) or 'NULL'}) "
                              "AND ((thumb IS NOT NULL AND thumb!='') OR kind='audio') ORDER BY mtime DESC LIMIT 3", tuple(smart_ids)).fetchall()
        out.append({"id": p["id"], "name": p["name"], "count": n, "smart": smart_ids is not None, "person": bool(p["person"]),
                    "cover": [{"id": r["id"], "kind": r["kind"]} for r in cover]})
    return out


@app.post("/api/projects")
def create_project(body: dict = Body(...)):
    name = (body.get("name") or "").strip()
    if not name:
        raise HTTPException(400, "Name required")
    spec, vec = None, None
    if body.get("smart"):
        spec = body["smart"]
        if not isinstance(spec, dict):
            raise HTTPException(400, "Invalid live-space search")
        queries = spec.get("qs") or []
        if not isinstance(queries, list) or len(queries) > 5 or any(not isinstance(q, str) or len(q) > 300 for q in queries):
            raise HTTPException(400, "Live spaces need up to five text searches")
        if queries:
            vectors = [embedder.embed_query(q.strip()) for q in queries if q.strip()]
            if vectors:
                vec = embedder._norm(np.mean(vectors, axis=0)).astype(np.float32).tobytes()
        allowed = {"qs", "root", "directory", "kind", "color", "source", "after", "before", "min_size", "max_size",
                   "min_width", "min_height", "min_pixels", "min_duration", "max_duration", "min_fps", "aspect", "codec"}
        spec = {key: value for key, value in spec.items() if key in allowed and value is not None}
    c = db.conn()
    person = bool(body.get("person")) and spec is None
    cur = c.execute("INSERT INTO projects(name, created, person) VALUES(?,?,?)", (name, time.time(), int(person)))
    pid = cur.lastrowid
    if spec is not None:
        c.execute("INSERT INTO smart_spaces VALUES(?,?,?)", (pid, json.dumps(spec), vec))
    else:
        for fid in body.get("file_ids", []):
            c.execute("INSERT OR IGNORE INTO project_files VALUES(?,?)", (pid, fid))
        if fids := list(body.get("file_ids") or []):
            undo_mod.add(f"Put {{n}} under “{name}”" if person else f"Made the space “{name}” with {{n}}", len(fids), lambda: _delete_space(pid) or len(fids))
    c.commit()
    return {"id": pid}


@app.patch("/api/projects/{pid}")
def rename_project(pid: int, body: dict = Body(...)):
    db.conn().execute("UPDATE projects SET name=? WHERE id=?", (body["name"].strip(), pid))
    db.conn().commit()
    return {"ok": True}


@app.delete("/api/projects/{pid}")
def delete_project(pid: int):
    c = db.conn()
    _dismissals_table(c)
    if (name := c.execute("SELECT name FROM projects WHERE id=?", (pid,)).fetchone()):
        saved = [undo_mod.rows(c, "projects", "id=?", (pid,))] + [undo_mod.rows(c, t, "project_id=?", (pid,)) for t in ("project_files", "smart_spaces", "space_dismissals")]

        def back() -> int:
            c = db.conn()
            if c.execute("SELECT 1 FROM projects WHERE id=?", (pid,)).fetchone():
                return 0                                             # a newer space has its number by now
            for table in saved:
                undo_mod.put(c, table)
            c.commit()
            return 1
        undo_mod.add(f"Deleted the space “{name[0]}”", 1, back)
    _delete_space(pid)
    return {"ok": True}


def _delete_space(pid: int) -> None:
    c = db.conn()
    _dismissals_table(c)
    c.execute("DELETE FROM project_files WHERE project_id=?", (pid,))
    c.execute("DELETE FROM smart_spaces WHERE project_id=?", (pid,))
    c.execute("DELETE FROM space_dismissals WHERE project_id=?", (pid,))
    c.execute("DELETE FROM projects WHERE id=?", (pid,))
    c.commit()


@app.post("/api/projects/{pid}/add")
def project_add(pid: int, body: dict = Body(...)):
    c = db.conn()
    if c.execute("SELECT 1 FROM smart_spaces WHERE project_id=?", (pid,)).fetchone():
        raise HTTPException(400, "A live space updates from its search; add files to a regular space instead")
    fids = [int(i) for i in body["file_ids"]]
    there = {r[0] for r in c.execute("SELECT file_id FROM project_files WHERE project_id=?", (pid,))}
    new = [i for i in dict.fromkeys(fids) if i not in there]
    c.executemany("INSERT OR IGNORE INTO project_files VALUES(?,?)", [(pid, i) for i in new])
    c.commit()
    undo_mod.add(f"Added {{n}} to “{_space_name(pid)}”", len(new), lambda: _space_files(pid, new, False), ids=new)
    return {"ok": True, "added": len(new)}


def _space_name(pid: int) -> str:
    r = db.conn().execute("SELECT name FROM projects WHERE id=?", (pid,)).fetchone()
    return r[0] if r else "the space"


def _space_files(pid: int, fids: list[int], put_in: bool) -> int:
    c = db.conn()
    if put_in and not c.execute("SELECT 1 FROM projects WHERE id=?", (pid,)).fetchone():
        return 0                                                     # the space itself has gone since
    c.executemany("INSERT OR IGNORE INTO project_files VALUES(?,?)" if put_in else "DELETE FROM project_files WHERE project_id=? AND file_id=?", [(pid, i) for i in fids])
    c.commit()
    return len(fids)


def _dismissals_table(c):
    c.execute("CREATE TABLE IF NOT EXISTS space_dismissals (project_id INTEGER NOT NULL, file_id INTEGER NOT NULL, PRIMARY KEY(project_id, file_id))")


@app.get("/api/projects/{pid}/suggestions")
def project_suggestions(pid: int, limit: int = 40, stacks: bool = False):
    """Files that probably belong in this space: nearest to the average of its members, not yet members, not
    dismissed for this space, and similar enough (space_suggest.MIN_SIMILARITY). Nothing is added here."""
    c = db.conn()
    if c.execute("SELECT 1 FROM projects WHERE id=?", (pid,)).fetchone() is None:
        raise HTTPException(404, "No such space")
    _dismissals_table(c)
    if c.execute("SELECT 1 FROM smart_spaces WHERE project_id=?", (pid,)).fetchone():
        return {"files": []}                                   # a live space fills itself from its search
    members = [r[0] for r in c.execute("SELECT file_id FROM project_files WHERE project_id=?", (pid,))]
    dismissed = [r[0] for r in c.execute("SELECT file_id FROM space_dismissals WHERE project_id=?", (pid,))]
    ids, mat = indexer.matrix()
    limit = max(1, min(int(limit), 200))
    found = space_suggest.suggest(ids, mat, members, dismissed, limit * 25 if stacks else limit)
    if not found:
        return {"files": []}
    takes = {}
    if stacks:
        asked = space_suggest.questions(ids, mat, found, limit)
        found, takes = [(fid, score) for fid, score, _ in asked], {fid: group for fid, _, group in asked if len(group) > 1}
    rows = _cards((fid for fid, _ in found), done=True)
    return {"files": [{**_file_dict(rows[fid], score), **({"takes": takes[fid]} if fid in takes else {})} for fid, score in found if fid in rows]}


@app.post("/api/projects/{pid}/suggestions/dismiss")
def project_suggestions_dismiss(pid: int, body: dict = Body(...)):
    c = db.conn()
    if c.execute("SELECT 1 FROM projects WHERE id=?", (pid,)).fetchone() is None:
        raise HTTPException(404, "No such space")
    _dismissals_table(c)
    for fid in body.get("file_ids", []):
        c.execute("INSERT OR IGNORE INTO space_dismissals VALUES(?,?)", (pid, int(fid)))
    c.commit()
    return {"ok": True}


@app.post("/api/spaces/match")
def spaces_match(body: dict = Body(...)):
    """Which files fit these short descriptions ("cats", "dogs at the beach")? Read only: nothing is created here.
    Returns every matching id (best first, at most space_match.MAX_FILES), a preview of the first few files and how many
    fit each description."""
    raw = body.get("descriptions")
    texts = [t.strip() for t in raw if isinstance(t, str) and t.strip()] if isinstance(raw, list) else []
    if not texts or len(texts) > 8 or any(len(t) > 200 for t in texts):
        raise HTTPException(400, "Give one to eight short descriptions")
    ids, mat = indexer.matrix()
    found, per = space_match.match(ids, mat, [embedder.embed_query(t) for t in texts])
    c = db.conn()
    wanted = [fid for fid, _ in found[:12]]
    rows = _cards(wanted)
    score = dict(found)
    return {"file_ids": [fid for fid, _ in found], "count": len(found),
            "per_description": per, "preview": [_file_dict(rows[f], score[f]) for f in wanted if f in rows]}


@app.post("/api/projects/{pid}/remove")
def project_remove(pid: int, body: dict = Body(...)):
    c = db.conn()
    there = {r[0] for r in c.execute("SELECT file_id FROM project_files WHERE project_id=?", (pid,))}
    out = [i for i in dict.fromkeys(int(i) for i in body["file_ids"]) if i in there]
    _space_files(pid, out, False)
    undo_mod.add(f"Took {{n}} out of “{_space_name(pid)}”", len(out), lambda: _space_files(pid, out, True), ids=out)
    return {"ok": True}


# ---------------------------------------------------------------- proposed names
@app.put("/api/names")
def set_name(body: dict = Body(...)):
    c = db.conn()
    for fid in body["file_ids"]:
        c.execute("INSERT OR REPLACE INTO proposed_names VALUES(?,?)", (fid, body["new_name"]))
    c.commit()
    return {"ok": True}


@app.post("/api/names/clear")
def clear_names(body: dict = Body(...)):
    c = db.conn()
    for fid in body["file_ids"]:
        c.execute("DELETE FROM proposed_names WHERE file_id=?", (fid,))
    c.commit()
    return {"ok": True}


@app.post("/api/names/pattern")
def name_pattern(body: dict = Body(...)):
    """Bulk proposal. Pattern tokens: {name} original stem, {project}, {n} counter, {date} modified date."""
    c = db.conn()
    pattern = body["pattern"]
    ids = body["file_ids"]
    proj = body.get("project", "")
    start = int(body.get("start", 1))
    rows = {r["id"]: r for r in c.execute(
        f"SELECT * FROM files WHERE id IN ({','.join('?'*len(ids))})", ids)} if ids else {}
    n = start
    for fid in ids:
        r = rows.get(fid)
        if not r:
            continue
        stem = os.path.splitext(r["name"])[0]
        date = time.strftime("%Y-%m-%d", time.localtime(r["mtime"]))
        out = (pattern.replace("{name}", stem).replace("{project}", proj)
               .replace("{date}", date))
        out = re.sub(r"\{n(?::(\d+))?\}", lambda m: str(n).zfill(int(m.group(1) or 1)), out)
        c.execute("INSERT OR REPLACE INTO proposed_names VALUES(?,?)", (fid, out + r["ext"]))
        n += 1
    c.commit()
    return {"ok": True}


@app.post("/api/cluster")
def cluster(body: dict = Body(...)):
    """Propose broad, named visual and source collections; never create tiny unnamed clusters."""
    root = body.get("root")
    c = db.conn()
    eligible = {int(r["id"]): r for r in c.execute(
        "SELECT * FROM files WHERE status='done' AND (? IS NULL OR root_id=?)", (root, root))}
    if body.get("unassigned", False):
        assigned = {int(r[0]) for r in c.execute("SELECT DISTINCT file_id FROM project_files")}
        eligible = {fid: row for fid, row in eligible.items() if fid not in assigned}
    if len(eligible) < 5:
        return {"clusters": [], "leftover": len(eligible)}
    discover_mod.groups()
    theme_groups = [g for g in discover_mod._cache["groups"] if g["key"].startswith("theme:")]
    source_groups = [g for g in discover_mod._cache["groups"] if g["key"].startswith("source:")]
    media_groups = [g for g in discover_mod._cache["groups"] if g["key"] in ("type:video", "type:audio")]
    groups = theme_groups + source_groups[:14] + media_groups
    claimed = set()
    out = []
    for group in groups:
        fids = [fid for fid in discover_mod.file_ids(group["key"]) if fid in eligible and fid not in claimed]
        fids.sort(key=lambda fid: eligible[fid]["mtime"] or 0, reverse=True)
        with_cover = [fid for fid in fids if eligible[fid]["thumb"] or eligible[fid]["kind"] == "audio"]
        if len(fids) < 5 or not with_cover:
            continue
        claimed.update(fids)
        out.append({"name": group["title"], "count": len(fids), "file_ids": fids,
                    "sample": [_file_dict(eligible[fid]) for fid in with_cover[:8]]})
    out.sort(key=lambda g: -g["count"])
    return {"clusters": out[:40], "leftover": len(eligible) - len(claimed)}


@app.post("/api/projects/regroup")
def regroup_projects(body: dict = Body(...)):
    """Replace selected spaces atomically and keep a complete local undo snapshot."""
    groups = body.get("groups") or []
    replace_ids = [int(pid) for pid in body.get("replace_ids") or []]
    if len(groups) > 40 or any(not isinstance(g.get("name"), str) or not g["name"].strip()
                              or len(g.get("file_ids", [])) < 5 for g in groups):
        raise HTTPException(400, "Select up to 40 named groups of at least five files")
    c = db.conn()
    existing = {int(r[0]) for r in c.execute("SELECT id FROM projects")}
    if not set(replace_ids) <= existing:
        raise HTTPException(400, "One or more Spaces no longer exist")
    c.execute("CREATE TABLE IF NOT EXISTS regroup_backups (id INTEGER PRIMARY KEY, created REAL NOT NULL, payload TEXT NOT NULL)")
    snapshot = []
    for pid in replace_ids:
        p = c.execute("SELECT id,name,created FROM projects WHERE id=?", (pid,)).fetchone()
        smart = c.execute("SELECT 1 FROM smart_spaces WHERE project_id=?", (pid,)).fetchone()
        if smart:
            raise HTTPException(400, "Live Spaces cannot be replaced by auto-group")
        snapshot.append({"id": pid, "name": p["name"], "created": p["created"],
                         "file_ids": [int(r[0]) for r in c.execute("SELECT file_id FROM project_files WHERE project_id=?", (pid,))]})
    c.execute("INSERT INTO regroup_backups(created,payload) VALUES(?,?)", (time.time(), json.dumps({"old": snapshot, "new": []})))
    backup_id = c.execute("SELECT last_insert_rowid()").fetchone()[0]
    for pid in replace_ids:
        c.execute("DELETE FROM project_files WHERE project_id=?", (pid,))
        c.execute("DELETE FROM projects WHERE id=?", (pid,))
    created = []
    for group in groups:
        pid = c.execute("INSERT INTO projects(name,created) VALUES(?,?)", (group["name"].strip()[:80], time.time())).lastrowid
        for fid in set(group["file_ids"]):
            if c.execute("SELECT 1 FROM files WHERE id=?", (int(fid),)).fetchone():
                c.execute("INSERT OR IGNORE INTO project_files VALUES(?,?)", (pid, int(fid)))
        created.append(pid)
    c.execute("UPDATE regroup_backups SET payload=? WHERE id=?", (json.dumps({"old": snapshot, "new": created}), backup_id))
    c.commit()
    return {"created": created, "backup_id": backup_id, "replaced": len(replace_ids)}


@app.post("/api/projects/regroup/{backup_id}/restore")
def restore_regroup(backup_id: int):
    c = db.conn()
    backup = c.execute("SELECT payload FROM regroup_backups WHERE id=?", (backup_id,)).fetchone()
    if not backup:
        raise HTTPException(404, "Backup not found")
    snapshot = json.loads(backup["payload"])
    for pid in snapshot["new"]:
        c.execute("DELETE FROM project_files WHERE project_id=?", (int(pid),))
        c.execute("DELETE FROM projects WHERE id=?", (int(pid),))
    restored = 0
    for p in snapshot["old"]:
        if c.execute("SELECT 1 FROM projects WHERE id=?", (p["id"],)).fetchone():
            continue
        c.execute("INSERT INTO projects(id,name,created) VALUES(?,?,?)", (p["id"], p["name"], p["created"]))
        for fid in p["file_ids"]:
            c.execute("INSERT OR IGNORE INTO project_files VALUES(?,?)", (p["id"], fid))
        restored += 1
    snapshot["restored"] = True
    c.execute("UPDATE regroup_backups SET payload=? WHERE id=?", (json.dumps(snapshot), backup_id))
    c.commit()
    return {"restored": restored}


@app.get("/api/projects/regroup/latest")
def latest_regroup():
    c = db.conn()
    if not c.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='regroup_backups'").fetchone():
        return None
    row = c.execute("SELECT id,payload FROM regroup_backups ORDER BY id DESC LIMIT 1").fetchone()
    if not row:
        return None
    snapshot = json.loads(row["payload"])
    if snapshot.get("restored") or not snapshot["old"] or not snapshot["new"]:
        return None
    existing = {int(r[0]) for r in c.execute("SELECT id FROM projects")}
    if not all(pid in existing for pid in snapshot["new"]):
        return None
    return {"id": row["id"], "count": len(snapshot["old"])}


# ---------------------------------------------------------------- commit / undo
@app.post("/api/commit/plan")
def commit_plan(body: dict = Body(...)):
    return commit_mod.build_plan(body.get("dest_root"), body.get("project_ids"),
                                 body.get("apply_renames", True), body.get("move_into_projects", True))


@app.post("/api/commit/run")
def commit_run(body: dict = Body(...)):
    plan = commit_mod.build_plan(body.get("dest_root"), body.get("project_ids"),
                                 body.get("apply_renames", True), body.get("move_into_projects", True))
    result = commit_mod.run(plan["ops"], body.get("mode", "move"))
    moved = any(op["kind"].startswith("move") for op in plan["ops"])
    _undo_commit(result, "Copied {n}" if body.get("mode") == "copy" else "Moved {n}" if moved else "Renamed {n}")
    return result


@app.get("/api/commits")
def commits():
    return [dict(r) for r in db.conn().execute("SELECT * FROM commits ORDER BY id DESC LIMIT 30")]


@app.post("/api/commits/{cid}/undo")
def commit_undo(cid: int):
    return commit_mod.undo(cid)


# ---- Exports: new files made from library files with FFmpeg. Originals are only read. ----

@app.post("/api/export")
def export_start(body: dict = Body(...)):
    ids = body.get("file_ids")
    if not isinstance(ids, list) or not ids or len(ids) > 500 or any(type(i) is not int for i in ids):
        raise HTTPException(400, "Choose files to export.")
    try:
        spec = export_mod.clean_spec(body)
        return {"jobs": export_mod.submit(list(dict.fromkeys(ids)), spec, body.get("destination") or None)}
    except ValueError as error:
        raise HTTPException(400, str(error)) from error


@app.get("/api/export/jobs")
def export_jobs():
    return {"jobs": export_mod.jobs()}


@app.post("/api/export/jobs/{job_id}/cancel")
def export_cancel(job_id: int):
    try:
        return export_mod.cancel(job_id)
    except KeyError:
        raise HTTPException(404, "That export is no longer in the list.") from None


@app.post("/api/export/clear")
def export_clear():
    return {"cleared": export_mod.clear_finished()}


_TOKEN = os.environ.get("FILEMIND_TOKEN", "")
_HOSTS = {"127.0.0.1", "localhost", "[::1]"}


def _allowed_hosts():
    return _HOSTS | ({"testserver"} if os.environ.get("FILEMIND_TESTING") else set())


def _refusal(request) -> int:
    """0 when a request may go ahead, otherwise the status code to refuse it with."""
    host = request.headers.get("host", "")
    if host.rsplit(":", 1)[0] not in _allowed_hosts() and host not in _allowed_hosts():
        return 400
    # A web page can load http://127.0.0.1:<port>/... too (images and video render cross-site), so reading needs the token as well.
    # Only /api/health is open. Browsers always say where a request comes from; this app never does.
    if request.headers.get("origin") or request.headers.get("sec-fetch-site") in ("cross-site", "same-site"):
        return 403
    if _TOKEN and request.url.path != "/api/health":
        supplied = request.headers.get("x-filemind-token") or request.query_params.get("fm_token") or ""
        if not hmac.compare_digest(supplied.encode(), _TOKEN.encode()):
            return 403
    return 0


_TIMES = bool(os.environ.get("FILEMIND_DEV_TIMES"))       # development aid: how long every answer took, in engine.log


class _Guard:
    """The engine is for the app on this PC only. A web page you visit must not be able to drive it:
    requests need a local Host name (blocks DNS tricks) and, for anything that changes data, the token the app started us with.
    It only looks at the request and steps aside, so replies are not passed through it piece by piece."""

    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if scope["type"] == "http" and (code := _refusal(Request(scope))):
            return await JSONResponse({"detail": "Not allowed."}, status_code=code)(scope, receive, send)
        if scope["type"] == "http" and scope["path"] not in ("/api/status", "/api/health"):     # the app's own idle questions are not use
            memory.used()
        if _TIMES and scope["type"] == "http":
            began = time.perf_counter()
            await self.app(scope, receive, send)
            print(f"[time] {time.strftime('%H:%M:%S')} {(time.perf_counter() - began) * 1000:6.0f} ms {scope['path']}?{scope['query_string'].decode().split('fm_token')[0][:90]}", flush=True)
            return None
        return await self.app(scope, receive, send)


app.add_middleware(_Guard)


@app.get("/api/health")
def health():
    return {"ok": True}


