"""Read-only duplicate candidates; deletion always remains a separate user action."""
import functools
import hashlib
import json
import os
import sqlite3
import threading
import time
import traceback
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor

import numpy as np
from PIL import Image

from . import db, extract, leftout, memory

SHOWN = 60                       # sets of each kind the page gets at a time
_AT_ONCE = 6                     # files read side by side
_EDGE = 64 * 1024


def _digest(path):
    h = hashlib.sha256()
    with open(path, "rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.digest()


def _dhash(path):
    with Image.open(path) as image:
        width, height = image.size
        pixels = list(image.convert("L").resize((9, 8)).getdata())
    bits = sum((1 << i) for i in range(64) if pixels[(i // 8) * 9 + i % 8] > pixels[(i // 8) * 9 + i % 8 + 1])
    return bits, width / max(height, 1)


def _or_none(read, *args):
    try:
        return read(*args)
    except (OSError, ValueError, SyntaxError, Image.DecompressionBombError):          # gone, being written, or not a picture any more
        return None


def _edges(row):
    """The first and last 64 KB. Files of one size that differ here are different, without reading the rest of them."""
    with open(row["path"], "rb") as stream:
        first = stream.read(_EDGE)
        if row["size"] > 2 * _EDGE:
            stream.seek(-_EDGE, os.SEEK_END)
        return hashlib.sha256(first + stream.read(_EDGE)).digest()


def _hash_key(row):
    return f"{row['size']}:{row['mtime']}"


def _digests(sets, pool):
    """{id: SHA-256} for the files that share their size with another. Remembered while a file is unchanged (same size and
    modified time); a new one is read in full only when its first and last part are those of another file too."""
    out, new = {}, []
    for rows in sets:
        fresh = [r for r in rows if r["sha256"] is None or r["hash_key"] != _hash_key(r)]
        out.update({r["id"]: bytes(r["sha256"]) for r in rows if r["sha256"] is not None and r["hash_key"] == _hash_key(r)})
        if fresh:
            new.append((rows, fresh))
    ends = dict(zip([r["id"] for rows, _ in new for r in rows], pool.map(lambda r: _or_none(_edges, r), [r for rows, _ in new for r in rows])))
    need = []
    for rows, fresh in new:
        by_ends = defaultdict(list)
        for r in rows:
            by_ends[ends[r["id"]]].append(r)
        need += [r for r in fresh if ends[r["id"]] is not None and len(by_ends[ends[r["id"]]]) > 1]
    c, found = db.conn(), []
    for r, digest in zip(need, pool.map(lambda r: _or_none(_digest, r["path"]), need)):
        if digest is not None:
            out[r["id"]] = digest
            found.append((digest, _hash_key(r), r["id"]))
    if found:
        c.executemany("UPDATE files SET sha256=?, hash_key=? WHERE id=?", found)
        c.commit()
    return out


def _thumb_hashes(rows, pool):
    """[(id, dHash, shape)] from the previews, remembered per preview file."""
    out, new = {}, []
    for r in rows:
        kept = r["dh"].split("|") if r["dh"] else [None]
        if kept[0] == r["thumb"]:
            out[r["id"]] = int(kept[1], 16), float(kept[2])
        else:
            new.append(r)
    found = []
    for r, got in zip(new, pool.map(lambda r: _or_none(_dhash, extract.THUMB_DIR / r["thumb"]), new)):
        if got is not None:
            out[r["id"]] = got
            found.append((f"{r['thumb']}|{got[0]:x}|{got[1]}", r["id"]))
    if found:
        db.conn().executemany("UPDATE files SET dh=? WHERE id=?", found)
        db.conn().commit()
    return [(r["id"], *out[r["id"]]) for r in rows if r["id"] in out]


# ---- which copy to keep ----
LOSSLESS = {".png", ".tif", ".tiff", ".exr", ".psd", ".bmp", ".dpx"}
COSINE_MIN = 0.95            # look-alikes must also mean the same thing to the model, not just share a blurry shape


def sharpness(path) -> float | None:
    """How much fine detail a picture has: the variance of its Laplacian at a fixed size, so copies compare fairly."""
    try:
        with Image.open(path) as im:
            im.draft("L", (768, 768))
            g = np.asarray(im.convert("L").resize((min(768, im.width), max(1, int(im.height * min(768, im.width) / im.width)))), dtype=np.float32)
        lap = g[1:-1, 1:-1] * 4 - g[:-2, 1:-1] - g[2:, 1:-1] - g[1:-1, :-2] - g[1:-1, 2:]
        return float(lap.var())
    except Exception:
        return None


def _clean_name(name: str) -> bool:
    low = os.path.splitext(name.lower())[0]
    return not (" copy" in low or low.endswith(")") and "(" in low or low[-2:-1] in "-_" and low[-1:].isdigit() and "copy" in low)


def _better(a: dict, b: dict):
    """(winner, why) for two files, or (None, '') when nothing separates them. The order of these checks is the policy."""
    pa, pb = (a["width"] or 0) * (a["height"] or 0), (b["width"] or 0) * (b["height"] or 0)
    if pa != pb:
        w = a if pa > pb else b
        return w, f"Largest ({w['width']}×{w['height']})"
    sa, sb = a.get("sharp"), b.get("sharp")
    if sa and sb and max(sa, sb) > 1.1 * min(sa, sb):
        return (a if sa > sb else b), "Sharpest"
    la, lb = a["ext"] in LOSSLESS, b["ext"] in LOSSLESS
    if la != lb:
        return (a if la else b), "Lossless original"
    ca, cb = _clean_name(a["name"]), _clean_name(b["name"])
    if ca != cb:
        return (a if ca else b), "Original name"
    if a["mtime"] != b["mtime"]:
        return (a if a["mtime"] < b["mtime"] else b), "Oldest copy"
    if a["size"] != b["size"]:
        return (a if a["size"] > b["size"] else b), "Largest file"
    return None, ""


def best(rows: list[dict], exact: bool = False) -> tuple[int, str]:
    """Which file of a set to keep, and the reason in a few words. Deterministic: the same set always gives the same answer."""
    def cmp(a, b):
        w, _ = _better(a, b)
        return 0 if w is None else (-1 if w is a else 1)
    ranked = sorted(rows, key=functools.cmp_to_key(cmp))
    top = ranked[0]
    why = ""
    for other in ranked[1:]:                       # the reason is whatever beat the closest rival
        _, why = _better(top, other)
        if why:
            break
    if exact:
        why = ("Identical files · " + why) if why else "Identical files"
    return int(top["id"]), why or "Identical to the rest"


def describe(groups_: list[list[int]], exact: bool, measure: bool = True) -> list[dict]:
    """For each group (ids): the best file and why. Sharpness is measured only for look-alikes, and remembered while unchanged."""
    c = db.conn()
    out = []
    if not exact and measure:
        _measure_sharpness(c, [i for ids in groups_ for i in ids])
    known = {r["id"]: dict(r) for r in c.execute(
        "SELECT id,name,ext,kind,width,height,size,mtime,path,sharp,sharp_key FROM files WHERE id IN (SELECT value FROM json_each(?))",
        (json.dumps([i for ids in groups_ for i in ids]),))}
    for ids in groups_:
        rows = [known[i] for i in ids if i in known]
        if not rows:
            out.append({"best": ids[0], "reason": ""})
            continue
        top, why = best(rows, exact)
        out.append({"best": top, "reason": why})
    return out


def _measure_sharpness(c, ids, at_once: int = 0) -> None:
    new = []
    for s in range(0, len(ids), 900):
        part = ids[s:s + 900]
        new += [r for r in c.execute(f"SELECT id, path, size, mtime, sharp_key FROM files WHERE kind='image' AND id IN ({','.join('?' * len(part))})", part)
                if r["sharp_key"] != _hash_key(r)]
    if new:
        with ThreadPoolExecutor(at_once or _AT_ONCE, thread_name_prefix="sharp") as pool:
            found = [(value, _hash_key(r), r["id"]) for r, value in zip(new, pool.map(lambda r: sharpness(r["path"]), new))]
        c.executemany("UPDATE files SET sharp=?, sharp_key=? WHERE id=?", found)
        c.commit()


def _meaning():
    """same(a, b): whether the model's vectors for two files agree (or one is missing, so nothing can be said against them)."""
    c = db.conn()

    @functools.lru_cache(maxsize=None)
    def vec(i):
        r = c.execute("SELECT vec FROM files WHERE id=?", (i,)).fetchone()
        return np.frombuffer(r["vec"], dtype=np.float32) if r and r["vec"] is not None else None

    def same(a: int, b: int) -> bool:
        va, vb = vec(a), vec(b)
        return va is None or vb is None or va.shape != vb.shape or float(va @ vb) >= COSINE_MIN
    return same


def groups(limit=SHOWN, focus=None):
    """{exact, visual: [[file ids]], total_exact, total_visual}, the largest sets first. limit=None: all of them."""
    away = leftout.sql()
    rows = db.conn().execute("SELECT id,path,size,mtime,kind,thumb,sha256,hash_key,dh FROM files f WHERE status='done' AND seq_json IS NULL"
                             + (f" AND NOT ({away})" if away else "") + " ORDER BY mtime DESC").fetchall()
    _same_meaning = _meaning()
    if focus is not None:
        chosen = next((row for row in rows if row["id"] == focus), None)
        if chosen is None:
            return {"exact": [], "visual": [], "total_exact": 0, "total_visual": 0}
        try:
            digest = _digest(chosen["path"])
            exact = [chosen["id"]] + [r["id"] for r in rows if r["id"] != focus and r["size"] == chosen["size"]
                                           and r["kind"] == chosen["kind"] and _safe_digest(r["path"]) == digest]
        except OSError:
            exact = [chosen["id"]]
        visual = [chosen["id"]]
        if chosen["kind"] in ("image", "video") and chosen["thumb"]:
            try:
                bits, ratio = _dhash(extract.THUMB_DIR / chosen["thumb"])
                for row in rows:
                    if row["id"] == focus or row["id"] in exact or row["kind"] != chosen["kind"] or not row["thumb"]:
                        continue
                    try:
                        other_bits, other_ratio = _dhash(extract.THUMB_DIR / row["thumb"])
                    except OSError:
                        continue
                    if abs(ratio - other_ratio) <= .08 and (bits ^ other_bits).bit_count() <= 5 and _same_meaning(focus, row["id"]):
                        visual.append(row["id"])
            except OSError:
                pass
        return {"exact": [exact] if len(exact) > 1 else [], "visual": [visual] if len(visual) > 1 else [],
                "total_exact": int(len(exact) > 1), "total_visual": int(len(visual) > 1)}
    by_size = defaultdict(list)
    for row in rows:
        by_size[row["size"]].append(row)
    exact, exact_ids = [], set()
    same_size = [candidates for candidates in by_size.values() if len(candidates) > 1]
    with ThreadPoolExecutor(_AT_ONCE, thread_name_prefix="same") as pool:
        digests = _digests(same_size, pool)
        for candidates in same_size:
            by_hash = defaultdict(list)
            for row in candidates:
                if row["id"] in digests:
                    by_hash[digests[row["id"]]].append(row["id"])
            for ids in by_hash.values():
                if len(ids) > 1:
                    exact.append(ids)
                    exact_ids.update(ids)
        visual = _thumb_hashes([r for r in rows if r["id"] not in exact_ids and r["kind"] in ("image", "video") and r["thumb"]], pool)
    # Compare only similarly shaped thumbnails. A conservative 64-bit distance
    # avoids turning a shared subject into a destructive "duplicate" claim.
    parent = {item[0]: item[0] for item in visual}

    def find(item):
        while parent[item] != item:
            parent[item] = parent[parent[item]]
            item = parent[item]
        return item

    all_bits = np.array([v[1] for v in visual], dtype=np.uint64)
    ratios = np.array([v[2] for v in visual], dtype=np.float64)
    for i in range(len(visual) - 1):
        alike = np.bitwise_count(all_bits[i + 1:] ^ all_bits[i]) <= 5
        for j in np.flatnonzero(alike & (np.abs(ratios[i + 1:] - ratios[i]) <= 0.08)) + i + 1:
            left_id, right_id = visual[i][0], visual[j][0]
            if find(left_id) != find(right_id) and _same_meaning(left_id, right_id):
                parent[find(right_id)] = find(left_id)
    by_root = defaultdict(list)
    for fid in parent:
        by_root[find(fid)].append(fid)
    near = [ids for ids in by_root.values() if len(ids) > 1]
    db.conn().commit()
    exact.sort(key=len, reverse=True)
    near.sort(key=len, reverse=True)
    return {"exact": exact[:limit], "visual": near[:limit],
            "total_exact": len(exact), "total_visual": len(near)}


def _safe_digest(path):
    return _or_none(_digest, path)


# ---- the last result, kept in the index ----
_refreshing = threading.Lock()
_measuring = threading.Lock()


def _gen(c) -> int:
    return int(c.execute("SELECT value FROM meta WHERE key='index_gen'").fetchone()[0])


def _stamps(c, ids) -> dict[int, str]:
    """What each file was when it was compared. A number alone is not enough: a new file can get the one of a file that is gone."""
    out, ids = {}, list(ids)
    for s in range(0, len(ids), 900):
        part = ids[s:s + 900]
        for r in c.execute(f"SELECT id, path, size, mtime FROM files WHERE status='done' AND id IN ({','.join('?' * len(part))})", part):
            out[r["id"]] = f"{r['size']}:{r['mtime']}:{r['path']}"
    return out


def scan() -> dict:
    """Compares the whole library (files that did not change are not read again) and keeps the result."""
    c = db.conn()
    gen = _gen(c)
    found = groups(limit=None)
    found["stamps"] = {str(i): s for i, s in _stamps(c, {i for k in ("exact", "visual") for g in found[k] for i in g}).items()}
    c.execute("INSERT OR REPLACE INTO dup_cache(id, gen, created, result) VALUES (1, ?, ?, ?)", (gen, time.time(), json.dumps(found)))
    c.commit()
    return kept()


def kept(limit: int = SHOWN) -> dict | None:
    """The last result without the files that are gone, changed or left out since; None when nothing was compared yet.
    Adds stale (the library changed since) and scanned (when it was made)."""
    c = db.conn()
    try:
        row = c.execute("SELECT gen, created, result FROM dup_cache WHERE id=1").fetchone()
        found = json.loads(row["result"]) if row else {}
    except (sqlite3.OperationalError, ValueError):
        return None
    if "stamps" not in found:                         # none, or made by a version that did not keep them
        return None
    gen = _gen(c)
    if row["gen"] != gen:
        was = {int(i): s for i, s in found["stamps"].items()}
        now, away = _stamps(c, was), leftout.ids()
        good = {i for i, s in was.items() if now.get(i) == s and i not in away}
        for k in ("exact", "visual"):
            sets = ([i for i in g if i in good] for g in found[k])
            found[k] = [g for g in sets if len(g) > 1]
    size = {int(i): int(s.split(":")[0]) for i, s in found["stamps"].items()}

    def spare(ids):                                   # what could be freed when the largest one stays
        sizes = [size.get(i, 0) for i in ids]
        return sum(sizes) - max(sizes)

    for k in ("exact", "visual"):
        found[k].sort(key=spare, reverse=True)        # where cleaning up pays most comes first
    extra = sum(spare(g) for g in found["exact"])
    return {"waste": extra, "exact": found["exact"][:limit], "visual": found["visual"][:limit], "total_exact": len(found["exact"]),
            "total_visual": len(found["visual"]), "stale": row["gen"] != gen, "scanned": row["created"]}


def measure_rest() -> None:
    """How sharp the look-alikes further down the page are: a few at a time, and only while nobody is using the app."""
    if not _measuring.acquire(blocking=False):
        return
    try:
        c, all_of_them = db.conn(), kept(1 << 30)
        ids = [i for g in (all_of_them or {}).get("visual", []) for i in g]
        for s in range(0, len(ids), 24):
            while memory.quiet_for() < 5:
                time.sleep(2)
            _measure_sharpness(c, ids[s:s + 24], at_once=2)
    except Exception:
        traceback.print_exc()
    finally:
        _measuring.release()


def freshen() -> None:
    """Brings a kept result up to date behind the scenes, once there is one: only files that are new or changed are read."""
    if not _refreshing.acquire(blocking=False):
        return
    try:
        c = db.conn()
        row = c.execute("SELECT gen FROM dup_cache WHERE id=1").fetchone()
        once = row is not None or c.execute("SELECT 1 FROM files WHERE dh IS NOT NULL LIMIT 1").fetchone() is not None
        if once and (row is None or row["gen"] != _gen(c) or kept() is None):
            describe((found := scan())["exact"], True)
            describe(found["visual"], False)          # measures how sharp new look-alikes are, so the page does not wait for it
    except Exception:
        traceback.print_exc()
    finally:
        _refreshing.release()
