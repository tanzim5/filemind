"""Takes of one picture, folded into a stack: made within a quarter of an hour of each other and nearly the same. The frame
sequences that are layers of one shot (see layers) are a stack too.

Which files belong together is worked out behind the scenes and kept with each file (files.stack = the take on top), so showing
a page only folds a list. Nothing is moved or changed, and a list that shows only some takes folds just those."""
import json
import threading

import numpy as np

from . import db, duplicates, indexer, layers, looks, sequences

SIMILAR = 0.95
WITHIN = 15 * 60
KINDS = ("image", "video")
KEPT, REJECTED = "Kept", "Rejected"             # the two marks of going through takes one by one

_of: dict[int, int] | None = None
_lock = threading.Lock()
_measuring = threading.Lock()
_done: dict[tuple, list[list[int]]] = {}        # what was worked out for one stretch of time, so a new file costs only its own


def group(ids: list[int], times: list[float], vecs, lengths=None) -> list[list[int]]:
    """Groups of two or more. A take joins the group whose first one it is most like, while that group is still fresh.
    lengths: how long clips run. A shorter cut of a film is another edit, not another take."""
    n, block = len(ids), 1024
    like: dict[int, list[int]] = {}
    for a in range(0, n, block):                                                    # in blocks: a big import is one long stretch
        for b in range(a, n, block):
            i, j = np.nonzero(vecs[a:a + block] @ vecs[b:b + block].T >= SIMILAR)
            i, j = i + a, j + b
            for x, y in zip(i[i < j].tolist(), j[i < j].tolist()):
                like.setdefault(y, []).append(x)
    first, last, members = list(range(n)), list(times), {}
    for j in sorted(like):
        found = [x for x in like[j] if first[x] == x and times[j] - last[x] <= WITHIN]
        if lengths and found:
            found = [x for x in found if min(lengths[x], lengths[j]) >= 0.8 * max(lengths[x], lengths[j])]
        if found:
            lead = max(found, key=lambda x: float(vecs[x] @ vecs[j]))
            first[j], last[lead] = lead, times[j]
            members.setdefault(lead, [lead]).append(j)
    return [[ids[k] for k in m] for m in members.values()]


def _stretches(rows):
    """Runs of files with no pause longer than WITHIN: nothing in one can belong with anything in another."""
    run: list = []
    for r in rows:
        if run and (r[1] - run[-1][1] > WITHIN or r[2] != run[-1][2]):
            yield run
            run = []
        run.append(r)
    if run:
        yield run


def _find(c) -> list[list[int]]:
    global _done
    ids, mat = indexer.matrix()
    if not len(ids):
        return []
    at = {int(i): k for k, i in enumerate(ids)}
    rows = [tuple(r) for r in c.execute(f"SELECT id, mtime, kind, COALESCE(duration, 0) FROM files WHERE status='done' AND seq_json IS NULL AND kind IN ({','.join('?' * len(KINDS))}) ORDER BY kind, mtime, id", KINDS)]
    out, done = [], {}
    for run in _stretches(r for r in rows if r[0] in at):
        if len(run) < 2:
            continue
        key = tuple((r[0], r[1]) for r in run)
        found = _done.get(key)
        if found is None:
            found = group([r[0] for r in run], [r[1] for r in run], mat[[at[r[0]] for r in run]], [r[3] for r in run] if run[0][2] == "video" else None)
        done[key] = found
        out += found
    _done = done
    return out


def _layers(c) -> dict[int, int]:
    """{sequence: the layer that stands for its shot}: the one that looks most like a finished picture, not a matte or a render on black."""
    found, facts = [], {}
    for r in c.execute("SELECT id, seq_json, look, mtime FROM files WHERE status='done' AND seq_json IS NOT NULL ORDER BY id"):
        if info := sequences.load(r["seq_json"]):
            found.append((r["id"], info["dir"], info["prefix"], info["count"]))
            m = dict(zip(looks.PARTS, looks.row(r["look"])))
            facts[r["id"]] = (round(min(max(m["C"], 0), 40) / 40 + 1 - m["dark"], 1), r["mtime"] or 0, r["id"])
    return {i: top for g in layers.group(found) for top in [max(g, key=facts.get)] for i in g}


def _tops(c, groups: list[list[int]]) -> dict[int, int]:
    """{file: the take on top}: the largest, then the sharpest, then the newest."""
    facts = {}
    every = [i for g in groups for i in g]
    for s in range(0, len(every), 900):
        some = every[s:s + 900]
        for r in c.execute(f"SELECT id, COALESCE(width*height, 0), sharp, mtime FROM files WHERE id IN ({','.join('?' * len(some))})", some):
            facts[r[0]] = (r[1], r[2] or 0.0, r[3], r[0])
    return {i: top for g in groups for top in [max(g, key=lambda i: facts.get(i, (0, 0, 0, 0)))] for i in g}


def refresh(wait=None) -> int:
    """Brings the stacks up to date; how many files are in one. wait: called between pictures whose sharpness is measured."""
    c = db.conn()
    with _lock:
        groups = _find(c)
        _write(c, _tops(c, groups) | _layers(c))
    if wait is not None and _measuring.acquire(blocking=False):          # one at a time is enough
        try:
            _measure(c, groups, wait)
        finally:
            _measuring.release()
    return sum(map(len, groups))


def _measure(c, groups, wait) -> None:
    """Only takes of one size are told apart by sharpness, and only pictures have it. Remembered while the file is unchanged."""
    changed = 0
    for g in groups:
        rows = c.execute(f"SELECT id, path, size, mtime, width, height, sharp, sharp_key FROM files WHERE kind='image' AND id IN ({','.join('?' * len(g))})", g).fetchall()
        most = max(((r["width"] or 0) * (r["height"] or 0) for r in rows), default=0)
        alike = [r for r in rows if (r["width"] or 0) * (r["height"] or 0) == most]
        for r in alike if len(alike) > 1 else []:
            key = f"{r['size']}:{r['mtime']}"
            if r["sharp_key"] != key:
                c.execute("UPDATE files SET sharp=?, sharp_key=? WHERE id=?", (duplicates.sharpness(r["path"]), key, r["id"]))
                c.commit()
                changed += 1
                wait()
    if changed:
        with _lock:
            _write(c, _tops(c, groups) | _layers(c))


def _write(c, now: dict[int, int]) -> None:
    global _of
    was = _load(c)
    new = [(now.get(i), i) for i in was.keys() | now.keys() if was.get(i) != now.get(i)]
    if new:
        c.executemany("UPDATE files SET stack=? WHERE id=?", new)
        c.commit()
    _of = now


def _load(c) -> dict[int, int]:
    ids, tops = map(json.loads, c.execute("SELECT json_group_array(id), json_group_array(stack) FROM files INDEXED BY idx_files_stack WHERE stack IS NOT NULL").fetchone())
    return dict(zip(ids, tops))


def of() -> dict[int, int]:
    """{file: the take on top of its stack} for every file that is in one."""
    global _of
    if _of is None:
        _of = _load(db.conn())
    return _of


def forget() -> None:
    """Files came back from the bin with what was known about them: read it again."""
    global _of
    _of = None


def fold(ids: list[int], rank=None, top=True) -> tuple[list[int], dict[int, list[int]]]:
    """The list with each stack as one file, and {that file: all of its takes in the list}.
    rank: a number per file; the highest is shown first (a favourite before a rejected one). top: the best take stands for the
    stack; without it the one that comes first in the list does, at its place (a search shows the take that was asked for)."""
    stack = of()
    if not stack:
        return ids, {}
    groups: dict[int, list[int]] = {}
    for i in ids:
        if (s := stack.get(i)) is not None:
            groups.setdefault(s, []).append(i)
    shown, takes = {}, {}
    for s, members in groups.items():
        if len(members) > 1:
            best = max(members, key=lambda i: (rank(i) if rank else 0, top and i == s)) if top else members[0]
            shown[s] = best
            takes[best] = [best] + [i for i in members if i != best]
    if not shown:
        return ids, {}
    return [i for i in ids if (s := stack.get(i)) is None or shown.get(s, i) == i], takes
