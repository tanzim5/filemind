"""What the library keeps out of sight: small pictures, the maps of 3D materials, and file types nobody looks at.

Nothing is deleted or skipped while reading files. These are display rules, applied to browsing, folders and search alike,
and one switch brings everything back for a look."""
import json
import os
import re
import sqlite3
from collections import defaultdict
from functools import lru_cache

from . import db, leftout

# ---------------------------------------------------------------- textures
# The maps a 3D material is made of, by the last word of the file name: wood_basecolor_2k.png, T_Rock_N.tga.
_MAPS = {
    "color": "basecolor basecolour albedo diffuse diff col color colour base bc d",
    "normal": "normal normals normalgl normaldx nor nrm nrml norm n",
    "rough": "roughness rough rgh r",
    "metal": "metallic metalness metal mtl m",
    "height": "height displacement disp displace bump h",
    "ao": "ao ambientocclusion occlusion occ",
    "spec": "specular spec gloss glossiness reflection",
    "alpha": "opacity alpha transparency mask",
    "detail": "cavity curvature curv thickness translucency sss subsurface",
    "glow": "emissive emission emit",
    "packed": "orm arm rma mra ormh hrm",
}
_KIND = {word: kind for kind, words in _MAPS.items() for word in words.split()}
# Words that hardly ever end the name of anything but a map. The others ("mask", "color", "n") only count next to a sibling map.
_SURE = set("""basecolor basecolour albedo normalgl normaldx nrm nrml roughness metallic metalness displacement
               ambientocclusion orm arm rma mra ormh""".split())
_FOLDERS = {"textures", "texture", "tex"}
_SPLIT = re.compile(r"[\s_.\-]+|(?<=[a-z])(?=[A-Z])")
_TAIL = re.compile(r"(?i)^(\d{1,2}k|\d{3,5}|gl|dx|ogl|directx|opengl|srgb|raw|linear|top|under|bottom|front|back|v\d+)$")      # after the map's name


def _map_of(name: str) -> tuple[str, str] | None:
    """('wood', 'roughness') for wood_roughness_2k.png; None when the name doesn't end in the name of a map."""
    words = [w for w in _SPLIT.split(os.path.splitext(name)[0]) if w]
    while len(words) > 1 and _TAIL.match(words[-1]):
        words.pop()
    if len(words) > 2 and (words[-2] + words[-1]).lower() in _KIND:            # Base_Color, Ambient Occlusion
        words[-2:] = [words[-2] + words[-1]]
    if len(words) < 2 or words[-1].lower() not in _KIND:
        return None
    return " ".join(words[:-1]).lower(), words[-1].lower()


def textures_in(folder: str, names: list[str]) -> set[str]:
    """Which pictures of one folder are the maps of a 3D material."""
    if os.path.basename(folder).lower() in _FOLDERS:
        return set(names)
    sets = defaultdict(list)
    for n in names:
        m = _map_of(n)
        if m:
            sets[m[0]].append((n, m[1]))
    out = set()
    for members in sets.values():
        kinds = {_KIND[w] for _, w in members}                                 # the same material's colour and its bumps
        together = len(kinds) >= 2 and not (kinds == {"color", "alpha"} and any(w in ("color", "colour", "col") for _, w in members))
        out.update(n for n, w in members if together or w in _SURE)
    return out


def classify(c):
    """Marks new files. Whole folders are looked at together, since a map is known by its siblings.
    The indexer calls this after every scan, before the new files show up anywhere."""
    fresh = c.execute("SELECT path FROM files WHERE texture IS NULL AND kind='image'").fetchall()
    if not fresh:
        return
    wanted = {os.path.dirname(r[0]) for r in fresh}
    folders = defaultdict(list)
    for r in c.execute("SELECT id, path, texture FROM files WHERE kind='image'"):
        folder, name = os.path.split(r[1])
        if folder in wanted:
            folders[folder].append((name, r[0], r[2]))
    changes = []
    for folder, files in folders.items():
        maps = textures_in(folder, [f[0] for f in files])
        changes += [(int(name in maps), fid) for name, fid, was in files if was != int(name in maps)]
    c.executemany("UPDATE files SET texture=? WHERE id=?", changes)
    c.commit()


def _classify_now(c):
    """For files the indexer has not marked, such as a renamed one. A page never waits for this: while somebody
    else is writing to the index it is left for the next time."""
    if c.in_transaction:
        return
    waits = c.execute("PRAGMA busy_timeout").fetchone()[0]
    try:
        c.execute("PRAGMA busy_timeout=0")
        classify(c)
    except sqlite3.OperationalError:
        c.rollback()
    finally:
        c.execute(f"PRAGMA busy_timeout={int(waits)}")


# ---------------------------------------------------------------- the rules
_revealed = False                 # "show them for now": lasts until File Mind is closed


def _meta(c, key, default=""):
    try:
        row = c.execute("SELECT value FROM meta WHERE key=?", (key,)).fetchone()
    except sqlite3.OperationalError:
        return default
    return row[0] if row else default


def rules() -> dict:
    c = db.conn()
    try:
        more = json.loads(_meta(c, "hide", "{}"))
    except ValueError:
        more = {}
    return {"windows_recent": _meta(c, "windows_recent", "1") != "0", "min_side": int(_meta(c, "min_side", "0") or 0), "min_side_mode": _meta(c, "min_side_mode", "short"),
            "textures": bool(more.get("textures")), "types": [str(t) for t in more.get("types", [])]}


def save(body: dict) -> dict:
    """{min_side, min_side_mode, textures, types, show_hidden}: whatever is given is kept, the rest stays as it was."""
    global _revealed
    c, now = db.conn(), rules()
    if "min_side" in body:
        now["min_side"] = max(0, min(int(body["min_side"]), 20000))
    if body.get("min_side_mode") in ("short", "long"):
        now["min_side_mode"] = body["min_side_mode"]
    if "textures" in body:
        now["textures"] = bool(body["textures"])
    if "types" in body:
        now["types"] = sorted({t for t in (str(x).lower().lstrip(".") for x in body["types"]) if re.fullmatch(r"[a-z0-9]{1,10}", t)})[:60]
    if "show_hidden" in body:
        _revealed = bool(body["show_hidden"])
    c.executemany("INSERT OR REPLACE INTO meta(key, value) VALUES(?, ?)", [
        ("min_side", str(now["min_side"])), ("min_side_mode", now["min_side_mode"]),
        ("hide", json.dumps({"textures": now["textures"], "types": now["types"]}))])
    c.commit()
    return now


def _parts(r: dict) -> list[str]:
    """One condition per rule, true for the files it hides. Files of unknown size stay visible."""
    out = []
    if r["min_side"] > 0:
        side = "MIN(f.width, f.height)" if r["min_side_mode"] == "short" else "MAX(f.width, f.height)"
        out.append(f"(f.kind IN ('image','video') AND f.width IS NOT NULL AND f.height IS NOT NULL AND {side} < {r['min_side']})")
    if r["textures"]:
        out.append("(f.kind='image' AND f.texture IS 1)")
    if r["types"]:                                   # a rendered animation is not "an .exr"
        listed = ",".join(f"'.{t}'" for t in r["types"])
        out.append(f"(f.ext IN ({listed}) AND f.codec IS NOT 'sequence')")
    return out


def sql() -> str:
    """The condition for files (as f) that may be shown, or '' when nothing is hidden. A folder that was left out stays out,
    also while the rest is shown for now."""
    parts = []
    if not _revealed:
        r = rules()
        if r["textures"]:
            _classify_now(db.conn())
        parts = _parts(r)
    if away := leftout.sql():
        parts.append(f"({away})")
    return f"NOT ({' OR '.join(parts)})" if parts else ""


def revealed() -> bool:
    return _revealed


def count() -> int:
    """How many files the rules keep away (or would, while they are shown for now)."""
    parts = _parts(rules())
    if not parts:
        return 0
    away = leftout.sql()
    return db.conn().execute(f"SELECT COUNT(*) FROM files f WHERE f.status='done' AND ({' OR '.join(parts)}){f' AND NOT ({away})' if away else ''}").fetchone()[0]


def ids() -> frozenset:
    """The hidden files, for search, which looks at vectors first."""
    shown = sql()
    if not shown:
        return frozenset()
    gen = _meta(db.conn(), "index_gen", None)
    return _hidden_ids(db.DB_PATH, gen, shown) if gen and not db.conn().in_transaction else _hidden_ids.__wrapped__(None, None, shown)


@lru_cache(maxsize=2)
def _hidden_ids(path, gen, shown) -> frozenset:
    return frozenset(r[0] for r in db.conn().execute(f"SELECT f.id FROM files f WHERE f.status='done' AND NOT ({shown})"))


def overview() -> dict:
    """The rules, how many files each keeps away, and the file types there are to choose from."""
    c, r = db.conn(), rules()
    _classify_now(c)
    kinds = c.execute("SELECT f.ext, COUNT(*) FROM files f WHERE f.status='done' AND f.codec IS NOT 'sequence' GROUP BY f.ext ORDER BY 2 DESC").fetchall()
    return r | {"show_hidden": _revealed, "hidden": count(),
                "texture_count": c.execute("SELECT COUNT(*) FROM files WHERE status='done' AND kind='image' AND texture IS 1").fetchone()[0],
                "all_types": [{"type": (e or "").lstrip("."), "count": n} for e, n in kinds if (e or "").lstrip(".")]}
