"""Folders the user leaves out of the library, and folders inside those that stay in after all.

A folder that is left out is not read any more and nothing in it shows up anywhere: not in the gallery, in search, in Discover, in
Folders or in Duplicates. What was already known about its files is kept, so bringing it back takes a moment, not a new read.
The nearest folder with a rule decides: C:\\ComfyUI can be out while C:\\ComfyUI\\output stays in."""
import json
import os
import sqlite3
from collections import Counter

from . import db

# Where programs keep the pictures that come with their add-ons. Nobody's own work lives in a folder with one of these names.
_ADDONS = {"custom_nodes", "node_modules", "site-packages", "plugins", "plug-ins", "addons", "extensions", ".chrome-profile", "python_embeded",
           "python_embedded", "third_party", "vendor", "bower_components"}
_WORTH = 40                       # fewer files than this are not worth a suggestion
_CLONE_FILES, _CLONE_DAY = 100, 86400

_rules: dict[str, bool] | None = None        # normalised folder -> True (left out) or False (stays in)
_names: dict[str, str] = {}                  # the same folders as they are spelled
_rules_for = None


def norm(path: str) -> str:
    return os.path.normcase(os.path.normpath(path))


def _load() -> dict[str, bool]:
    global _rules, _rules_for, _names
    if _rules is None or _rules_for != db.DB_PATH:
        try:
            row = db.conn().execute("SELECT value FROM meta WHERE key='folders_out'").fetchone()
            kept = json.loads(row[0]) if row else {}
        except (sqlite3.OperationalError, ValueError):
            return {}                                  # the index is still being made: ask again
        _names = {norm(p): p for p in kept}
        _rules, _rules_for = {norm(p): bool(out) for p, out in kept.items()}, db.DB_PATH
    return _rules


def is_out(folder: str) -> bool:
    rules = _load()
    at = norm(folder) if rules else ""
    while at:
        if at in rules:
            return rules[at]
        up = os.path.dirname(at)
        at = up if up != at else ""
    return False


def stays_below(folder: str) -> bool:
    """Whether something inside this folder stays in, so its own subfolders still have to be walked."""
    start = os.path.join(norm(folder), "")
    return any(not out and p.startswith(start) for p, out in _load().items())


def set_rule(path: str, out: bool | None) -> None:
    """Leave a folder out (True), keep it in although the one around it is out (False), or have no opinion on it (None)."""
    global _rules
    rules, spelled = dict(_load()), dict(_names)
    key = norm(path)
    below = os.path.join(key, "")
    rules.pop(key, None)
    if out:                                            # what was said about folders inside it is settled by this
        rules = {p: o for p, o in rules.items() if not p.startswith(below)}
    if out is not None:
        rules[key], spelled[key] = out, os.path.normpath(path)
    kept: dict[str, bool] = {}
    for p in sorted(rules, key=len):                   # a rule that says what the folder around it already says is no rule
        around = next((kept[a] for a in sorted(kept, key=len, reverse=True) if p.startswith(os.path.join(a, ""))), False)
        if rules[p] != around:
            kept[p] = rules[p]
    c = db.conn()
    c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('folders_out', ?)", (json.dumps({spelled.get(p, p): o for p, o in kept.items()}),))
    # Everything that keeps results by the state of the library has to notice.
    c.execute("UPDATE meta SET value = value + 1 WHERE key = 'index_gen'")
    c.commit()
    _rules = None


def _below(key: str) -> str:
    """Files in this folder or deeper, by files.parent, which is normalised the same way."""
    quoted = key.rstrip("\\/").replace("'", "''")
    after = chr(ord(os.sep) + 1)
    return f"(f.parent = '{quoted}' OR (f.parent >= '{quoted}{os.sep}' AND f.parent < '{quoted}{after}'))"


def sql() -> str:
    """True for files (as f) that are left out, or '' when none are."""
    rules = _load()

    def inside(key):
        """The rules right below one, not those below those."""
        deeper = [p for p in rules if p.startswith(os.path.join(key, ""))]
        return [p for p in deeper if not any(p.startswith(os.path.join(q, "")) for q in deeper)]

    def test(key):
        but = [test(p) for p in inside(key)]
        return f"({_below(key)} AND NOT ({' OR '.join(but)}))" if but else _below(key)

    top = [p for p in rules if not any(p.startswith(os.path.join(q, "")) for q in rules)]
    return " OR ".join(test(p) for p in top if rules[p])


def ids() -> frozenset:
    cond = sql()
    return frozenset(r[0] for r in db.conn().execute(f"SELECT f.id FROM files f WHERE {cond}")) if cond else frozenset()


def overview() -> dict:
    """{out: [{path, files}], kept: [paths that stay in], suggested: [{path, files, why}]}"""
    rules, c = _load(), db.conn()
    out = []
    for key, is_out_ in sorted(rules.items()):
        if is_out_:
            n = c.execute(f"SELECT COUNT(*) FROM files f WHERE f.status='done' AND {_below(key)}").fetchone()[0]
            out.append({"path": _names.get(key, key), "files": n})
    return {"out": out, "kept": [_names.get(k, k) for k, o in sorted(rules.items()) if not o], "suggested": _suggest(c)}


def _suggest(c) -> list[dict]:
    """Folders that came with a program: the add-ons of one, or a whole code project that was downloaded in one go."""
    roots = {norm(r[0]) for r in c.execute("SELECT path FROM roots")}
    count, first, last, spelled = Counter(), {}, {}, {}
    for path, parent, mtime in c.execute("SELECT MIN(path), parent, NULL FROM files WHERE status='done' AND parent IS NOT NULL GROUP BY parent"):
        spelled[parent] = os.path.dirname(path)
    for parent, n, lo, hi in c.execute("SELECT parent, COUNT(*), MIN(mtime), MAX(mtime) FROM files WHERE status='done' AND parent IS NOT NULL GROUP BY parent"):
        at, name = parent, spelled.get(parent, parent)
        while at and at not in roots:
            count[at] += n
            first[at], last[at] = min(first.get(at, lo or 0), lo or 0), max(last.get(at, 0), hi or 0)
            spelled.setdefault(at, name)
            up = os.path.dirname(at)
            if up == at:
                break
            at, name = up, os.path.dirname(name)
    found: list[dict] = []
    for key, n in sorted(count.items(), key=lambda x: len(x[0])):
        if n < _WORTH or is_out(key) or any(key.startswith(os.path.join(norm(f["path"]), "")) for f in found):
            continue
        why = ""
        if os.path.basename(key) in _ADDONS:
            why = "Files that came with a program's add-ons"
        elif n >= _CLONE_FILES and last[key] - first[key] < _CLONE_DAY and os.path.isdir(os.path.join(key, ".git")):
            why = "A code project that was downloaded in one go"
        if why:
            found.append({"path": spelled.get(key, key), "files": n, "why": why})
    return sorted(found, key=lambda f: -f["files"])[:6]
