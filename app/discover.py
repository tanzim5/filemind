"""Browsable, read-only groups derived from indexed files and their metadata."""
from collections import defaultdict
from functools import lru_cache
import hashlib
import json
import sqlite3
import threading
import time
import traceback

import numpy as np
from PIL import Image

from . import autoprojects, db, embedder, hide, memory, names, opened, prompts


CATEGORIES = (
    ("people", "People in frame", "Portraits and people", "photos of people, faces and portraits"),
    ("cinematic", "Cinematic images", "Film-like light and framing", "cinematic film still, dramatic lighting, movie scene"),
    ("illustration", "Illustrations", "Drawn and generated artwork", "digital illustration, concept art, painted artwork, drawing"),
    ("architecture", "Architecture", "Buildings and interiors", "architecture photography, modern building, interior design"),
    ("products", "Products", "Objects and product shots", "product photography, objects isolated on a background"),
    ("places", "Places & landscapes", "Scenes and locations", "landscape, mountain, city, beach or travel scene"),
    ("graphics", "Graphics & screens", "Designed visuals", "poster, typography, interface screenshot or graphic design"),
    ("night", "After dark", "Night scenes and glowing light", "night photography, neon lights, dark streets, city after dark"),
    ("nature", "Nature close up", "Plants and natural details", "plants, flowers, leaves, forests and natural textures"),
    ("fashion", "Fashion & beauty", "Clothes, style and makeup", "fashion editorial, clothing, makeup, beauty portrait"),
    ("motion", "Motion & sport", "Action and movement", "sports action, movement, running, dancing, vehicles in motion"),
    ("food", "Food & drink", "Meals and ingredients", "food photography, plated meal, drink, ingredients"),
    ("vehicles", "Vehicles", "Cars, bikes and transport", "cars, motorcycles, bicycles, trains and vehicles"),
    ("patterns", "Patterns & texture", "Repeating shapes and surfaces", "abstract pattern, geometric shapes, material texture, repetition"),
    ("interiors", "Inside spaces", "Rooms and interiors", "interior photography, rooms, furniture, indoor spaces"),
    ("animals", "Animals & wildlife", "Creatures and pets", "animals, pets, birds and wildlife in photographs or illustrations"),
    ("street", "Street life", "Everyday city moments", "street photography, pedestrians, urban life and public spaces"),
    ("water", "Water & coast", "Waves and reflections", "ocean, beach, rivers, rain and water reflections"),
    ("minimal", "Quiet minimalism", "Simple compositions", "minimal composition, negative space, restrained colors and simple objects"),
    ("sky", "Sky & weather", "Clouds and atmosphere", "dramatic clouds, sky, sunrise, sunset and atmospheric weather"),
    ("craft", "Made by hand", "Materials and craft", "hands making art, crafts, tools, textiles and handmade objects"),
)


@lru_cache(maxsize=4096)
def camera_name(path: str, mtime: float) -> str | None:
    try:
        with Image.open(path) as im:
            exif = im.getexif()
            make = str(exif.get(271, "")).strip().strip("\x00")
            model = str(exif.get(272, "")).strip().strip("\x00")
        if not model:
            return None
        if make and make.casefold() not in model.casefold():
            return f"{make} {model}"[:80]
        return model[:80]
    except (OSError, ValueError, TypeError):
        return None


def _camera(r):
    """The camera of a photo, read from the file once and kept in the index while the file is unchanged."""
    keys = r.keys()
    if "camera_key" not in keys:
        return camera_name(r["path"], r["mtime"] or 0)
    stamp = f"{r['size']}:{r['mtime']}"
    if r["camera_key"] == stamp:
        return r["camera"] or None
    name = camera_name(r["path"], r["mtime"] or 0)
    db.conn().execute("UPDATE files SET camera=?, camera_key=? WHERE id=?", (name or "", stamp, r["id"]))
    return name


_cache = {"key": None, "groups": [], "ids": {}}
_building = False
_build_lock = threading.Lock()
_AGAIN = 90                       # seconds between two rebuilds, however often the library changes
_built_at = 0.0
_kept = {"stamp": None, "saved": None}
_seen = {"key": None, "groups": []}
_preview = {"key": None, "groups": [], "ids": {}}


def _quick_groups(key):
    if _preview["key"] == key:
        return _preview["groups"]
    rows = db.conn().execute("SELECT id,name,path,width,height,kind,thumb FROM files WHERE status='done' ORDER BY mtime DESC").fetchall()
    by_group = defaultdict(list)
    for r in rows:
        by_group[f"type:{r['kind']}"].append(r)
        source = names.source_of_row(r)
        if source:
            by_group[f"source:{source}"].append(r)
    out = []
    for group_key, items in sorted(by_group.items(), key=lambda pair: (not pair[0].startswith("type:"), -len(pair[1]))):
        source = group_key.removeprefix("source:")
        kind = group_key.removeprefix("type:")
        title = {"image": "Photos", "video": "Videos", "audio": "Sounds"}.get(kind, kind.title()) if group_key.startswith("type:") else names.LABEL.get(source, (source,))[0]
        out.append({"key": group_key, "title": title, "detail": "Grouped by file type" if group_key.startswith("type:") else "Grouped by source",
                    "icon": {"image": "image", "video": "video", "audio": "music"}.get(kind, "sparkle"), "count": len(items),
                    "sample": [{"id": r["id"], "kind": r["kind"], "name": r["name"]} for r in items if r["thumb"]][:4]})
    _preview.update(key=key, groups=out, ids={k: {int(r["id"]) for r in v} for k, v in by_group.items()})
    return out


def _index_gen():
    try:
        return int(db.conn().execute("SELECT value FROM meta WHERE key='index_gen'").fetchone()[0])
    except (sqlite3.OperationalError, TypeError):
        return None


def _saved():
    """The last result kept in the index, or None. It survives a restart, so opening Discover costs nothing."""
    try:
        c = db.conn()
        row = c.execute("SELECT gen, model_ready, shown, created FROM discover_cache WHERE id=1").fetchone()
        if not row:
            return None
        stamp = (str(db.DB_PATH), *tuple(row))
        if _kept["stamp"] != stamp:                     # a megabyte of numbers: read once, not on every visit
            text = c.execute("SELECT groups, ids FROM discover_cache WHERE id=1").fetchone()
            _kept.update(saved={"gen": row["gen"], "ready": row["model_ready"], "shown": row["shown"], "groups": json.loads(text["groups"]),
                                "ids": {k: set(v) for k, v in json.loads(text["ids"]).items()}}, stamp=stamp)
        return _kept["saved"]
    except (sqlite3.OperationalError, ValueError):
        return None


def _now_shown(saved, gen, shown) -> list[dict]:
    """The kept groups without the files that are gone, hidden or left out since: right numbers without working anything out."""
    if saved["gen"] == gen and saved["shown"] == shown:
        return saved["groups"]
    key = (_kept["stamp"], gen, shown)
    if _seen["key"] != key:
        there = {r[0] for r in db.conn().execute(f"SELECT f.id FROM files f WHERE f.status='done'{' AND ' + shown if shown else ''}")}
        out = []
        for g in saved["groups"]:
            count = len(saved["ids"].get(g["key"], set()) & there)
            if count:
                tags = [t | {"count": n} for t in g.get("tags", []) if (n := len(saved["ids"].get(t["key"], set()) & there))]
                out.append(g | {"count": count, "sample": [s for s in g["sample"] if s["id"] in there]} | ({"tags": tags} if "tags" in g else {}))
        _seen.update(key=key, groups=out)
    return _seen["groups"]


def _save(gen, groups_, ids, shown):
    if gen is None:
        return
    try:
        c = db.conn()
        c.execute("INSERT OR REPLACE INTO discover_cache(id, gen, model_ready, shown, created, groups, ids) VALUES (1, ?, ?, ?, ?, ?, ?)",
                  (gen, int(bool(embedder.ready())), shown, time.time(), json.dumps(groups_), json.dumps({k: sorted(v) for k, v in ids.items()})))
        c.commit()
    except sqlite3.OperationalError:
        pass


def request_groups():
    """The groups, with the names people gave to the projects found for them."""
    out = _request_groups()
    said = _said()
    out["groups"] = [g | said.get(g["key"], {}) if g["key"].startswith("project:") else g for g in out["groups"]]
    ids = [s["id"] for g in out["groups"] for s in g["sample"]]
    thumbs = {r["id"]: r["thumb"] for r in db.conn().execute("SELECT id, thumb FROM files WHERE id IN (SELECT value FROM json_each(?))", (json.dumps(ids),))}
    out["groups"] = [g | {"sample": [s | {"thumb": thumbs.get(s["id"])} for s in g["sample"]]} for g in out["groups"]]
    return out


def _said() -> dict:
    try:
        return {r["key"]: ({"title": r["name"]} if r["name"] else {}) | {"hidden": bool(r["hidden"])}
                for r in db.conn().execute("SELECT key, name, hidden FROM found_projects")}
    except sqlite3.OperationalError:
        return {}


def say(key: str, name: str | None = None, hidden: bool | None = None):
    """Rename a found project ("" gives its own name back), or stop showing it."""
    c = db.conn()
    c.execute("INSERT OR IGNORE INTO found_projects(key) VALUES(?)", (key,))
    if name is not None:
        c.execute("UPDATE found_projects SET name=? WHERE key=?", (name.strip()[:80] or None, key))
    if hidden is not None:
        c.execute("UPDATE found_projects SET hidden=? WHERE key=?", (int(hidden), key))
    c.commit()


def projects_of(fid: int) -> list[dict]:
    """The found projects a file is in, with the tags it has there. From the last result; nothing is worked out for this."""
    if not _cache["ids"] and (saved := _saved()):
        _cache.update(groups=saved["groups"], ids=saved["ids"])
    said, out = _said(), []
    for g in _cache["groups"]:
        if g["key"].startswith("project:") and fid in _cache["ids"].get(g["key"], ()):
            mine = said.get(g["key"], {})
            if not mine.get("hidden"):
                out.append({"key": g["key"], "title": mine.get("title", g["title"]),
                            "tags": [t for t in g.get("tags", []) if fid in _cache["ids"].get(t["key"], ())]})
    return out


def has_projects() -> bool:
    """Whether projects have been looked for before (on an index from an older version they have not)."""
    saved = _saved()
    return bool(saved) and any(g["key"].startswith("project:") for g in saved["groups"])


def _projects(rows, roots):
    """Groups and id sets of the projects found in these files (see autoprojects)."""
    from . import indexer, tags
    looks, before = None, _saved()
    covers = {g["key"]: [s["id"] for s in g["sample"]] for g in before["groups"] if g["key"].startswith("project:")} if before else {}
    if embedder.ready():
        ids, mat = indexer.matrix()
        if len(ids) >= 8:
            looks = (tags.TAGS, tags._vecs(), *tags._stats(ids, mat))
    kinds = {int(r["id"]): r["kind"] for r in rows}
    groups_, sets = [], {}
    for p in autoprojects.find(rows, indexer.matrix(), roots, looks, opened.times(), covers):
        sets[p["key"]] = p["ids"]
        tags_ = []
        for word, ids in p["tags"]:
            tag = f"{p['key']}#{word}"
            sets[tag] = ids
            tags_.append({"key": tag, "title": word, "count": len(ids)})
        groups_.append({"key": p["key"], "title": p["name"], "detail": p["folder"] or "", "icon": "folder" if p["by"] == "folder" else "sparkle",
                        "count": len(p["ids"]), "sample": [{"id": i, "kind": kinds[i]} for i in p["cover"]],
                        "first": p["first"], "last": p["last"], "days": p["days"], "now": p["now"], "tags": tags_})
    return groups_, sets


def _request_groups():
    """Return immediately. The last result is kept in the index and stays what the page shows; when the library changed it is
    made again behind the scenes, and the page has the new one the next time it opens."""
    global _building
    gen, shown = _index_gen(), hide.sql()
    saved = _saved() if gen is not None else None
    if saved:
        _cache.update(groups=saved["groups"], ids=saved["ids"])
        stale = _out_of_date(saved, gen, shown)
        if stale and time.monotonic() - _built_at > _AGAIN:
            threading.Thread(target=freshen, daemon=True).start()
        return {"groups": _now_shown(saved, gen, shown), "building": False, "stale": stale}
    r = db.conn().execute("SELECT COUNT(*) AS n, SUM(id) AS ids, SUM(CAST(mtime AS INTEGER)) AS modified FROM files WHERE status='done'").fetchone()
    key = (r["n"], r["ids"] or 0, r["modified"] or 0, embedder.ready(), shown)
    with _build_lock:
        if _cache["key"] == key:
            return {"groups": _cache["groups"], "building": False}
        if not _building:
            _building = True
            threading.Thread(target=_build_async, daemon=True).start()
    return {"groups": _cache["groups"] or _quick_groups(key), "building": True}


def _out_of_date(saved, gen, shown) -> bool:
    return saved["gen"] != gen or saved["ready"] != int(bool(embedder.ready())) or saved["shown"] != shown \
        or any("days" not in g for g in saved["groups"] if g["key"].startswith("project:"))      # kept by an older version


def freshen(wait: bool = True) -> None:
    """Makes the kept result again if the library changed, in a moment when nobody is using the app."""
    global _building
    from . import indexer
    with _build_lock:
        if _building:
            return
        _building = True
    try:
        for _ in range(120 if wait else 0):                       # at most two minutes: somebody may never stop scrolling
            if not indexer.state["running"] and memory.quiet_for() > 4:
                break
            time.sleep(1)
        saved = _saved()
        if saved is None or _out_of_date(saved, _index_gen(), hide.sql()):
            groups()
    except Exception:
        traceback.print_exc()
    finally:
        with _build_lock:
            _building = False


def _build_async():
    global _building
    try:
        groups()
    finally:
        with _build_lock:
            _building = False


def _theme_vectors() -> np.ndarray:
    """The themes as the model understands them. They never change, so they are kept and the model is not waited for again."""
    asked = [query for _, _, _, query in CATEGORIES]
    key = "themes:" + hashlib.sha1(("\n".join(asked) + "|" + str(embedder.MODEL_ID)).encode()).hexdigest()[:12]
    c = db.conn()
    c.execute("CREATE TABLE IF NOT EXISTS kept_vectors (key TEXT PRIMARY KEY, rows INTEGER, data BLOB)")
    if row := c.execute("SELECT rows, data FROM kept_vectors WHERE key=?", (key,)).fetchone():
        return np.frombuffer(row[1], dtype=np.float32).reshape(row[0], -1)
    out = np.vstack([embedder.embed_query(query) for query in asked]).astype(np.float32)
    c.execute("INSERT OR REPLACE INTO kept_vectors(key, rows, data) VALUES(?, ?, ?)", (key, len(out), out.tobytes()))
    c.commit()
    return out


def groups():
    global _built_at
    _built_at = time.monotonic()
    gen = _index_gen()
    try:
        rows = db.conn().execute(
            "SELECT id,path,name,kind,mtime,thumb,vec,width,height,camera,camera_key,size FROM files WHERE status='done' ORDER BY mtime DESC"
        ).fetchall()
    except sqlite3.OperationalError:
        rows = db.conn().execute(
            "SELECT id,path,name,kind,mtime,thumb,vec FROM files WHERE status='done' ORDER BY mtime DESC"
        ).fetchall()
    shown = hide.sql()
    key = (len(rows), sum(int(r["id"]) for r in rows), sum(int(r["mtime"] or 0) for r in rows), embedder.ready(), shown)
    if _cache["key"] == key:
        return _cache["groups"]
    if shown:
        hidden = hide.ids()
        rows = [r for r in rows if r["id"] not in hidden]

    by_group = defaultdict(list)
    for r in rows:
        fid = int(r["id"])
        by_group[f"type:{r['kind']}"].append(fid)
        source = names.source_of_row(r)
        if source:
            by_group[f"source:{source}"].append(fid)
        if r["kind"] == "image" and r["path"].lower().endswith((".jpg", ".jpeg", ".heic", ".heif", ".tif", ".tiff", ".webp")):
            camera = _camera(r)
            if camera:
                by_group[f"camera:{camera}"].append(fid)

    # The existing multimodal embeddings rank visual themes. They do not identify individuals.
    images = [r for r in rows if r["kind"] == "image" and r["vec"] is not None]
    if len(images) >= 8 and embedder.ready():
        mat = np.vstack([np.frombuffer(r["vec"], dtype=np.float32) for r in images])
        scores = _theme_vectors() @ mat.T
        # Normalize each prompt's score range, then assign an image only to its strongest
        # theme. The margin excludes images that are weak matches for every theme.
        normalized = (scores - scores.mean(axis=1, keepdims=True)) / (scores.std(axis=1, keepdims=True) + 1e-6)
        winner = normalized.argmax(axis=0)
        for category_index, (key_name, _, _, _) in enumerate(CATEGORIES):
            picked = np.argsort(-normalized[category_index])
            by_group[f"theme:{key_name}"] = [int(images[i]["id"]) for i in picked
                                               if winner[i] == category_index and normalized[category_index, i] >= .25]

    lookup = {int(r["id"]): r for r in rows}
    out = []
    def add(key_name, title, detail, icon, ids):
        if not ids:
            return
        samples = [{"id": fid, "kind": lookup[fid]["kind"], "name": lookup[fid]["name"]}
                   for fid in ids if lookup[fid]["thumb"]][:4]
        out.append({"key": key_name, "title": title, "detail": detail, "icon": icon,
                    "count": len(ids), "sample": samples})

    for key_name, title, detail, _ in CATEGORIES:
        add(f"theme:{key_name}", title, detail, "user" if key_name == "people" else "sparkle", by_group[f"theme:{key_name}"])
    for kind, title, icon in (("image", "Photos", "image"), ("video", "Videos", "video"), ("audio", "Sounds", "music")):
        add(f"type:{kind}", title, "Grouped by file type", icon, by_group[f"type:{kind}"])
    for key_name, ids in sorted(((k, v) for k, v in by_group.items() if k.startswith("source:")), key=lambda item: -len(item[1])):
        source = key_name[7:]
        add(key_name, names.LABEL.get(source, (source,))[0], "Grouped by source", "image" if source == "camera" else "sparkle", ids)
    for key_name, ids in sorted(((k, v) for k, v in by_group.items() if k.startswith("camera:")), key=lambda item: -len(item[1]))[:12]:
        add(key_name, key_name[7:], "Camera model in photo metadata", "image", ids)

    try:
        roots = [r[0] for r in db.conn().execute("SELECT path FROM roots")]
        found, sets = _projects(rows, roots)
        out = found + out
        by_group.update(sets)
    except sqlite3.OperationalError:
        pass
    _cache.update(key=key, groups=out, ids={k: set(v) for k, v in by_group.items()})
    db.conn().commit()
    _save(gen, out, by_group, shown)
    return out


def file_ids(key: str) -> set[int]:
    if key.startswith("prompt:"):                       # everything made from the prompt of this picture
        return prompts.same(int(key[7:])) if key[7:].isdigit() else set()
    if (not _cache["ids"] or key not in _cache["ids"]) and (saved := _saved()):       # after a restart the sets come from the index
        _cache["ids"] = saved["ids"]
    if key in _cache["ids"]:
        return set(_cache["ids"][key])
    if key in _preview["ids"]:
        return set(_preview["ids"][key])
    return set()
