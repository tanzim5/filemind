"""The last things that were done to files, and how to take each of them back. Kept while the app runs."""
import itertools
import threading
import time

from . import db

MOST = 30
_list: list[dict] = []
_ids = itertools.count(int(time.time()) - 1577836800)        # always goes up, also when the engine starts again: the app can tell what is new
_lock = threading.Lock()


def add(text: str, n: int, run, forget=None, ids=(), group: str | None = None, marks=False) -> int | None:
    """text: what was done, {n} standing for how many files ("Labelled {n} Red"). run: takes it back, returns how many files it did.
    forget: when it is too late. group: steps that share one are taken back as one. marks: only labels or tags changed, no file came or went."""
    if n <= 0:
        return None
    with _lock:
        if group and _list and _list[-1]["group"] == group:
            it = _list[-1]
            it["n"] += n; it["runs"].append(run); it["forgets"].append(forget); it["ids"] += ids
            return it["id"]
        _list.append({"id": next(_ids), "text": text, "n": n, "runs": [run], "forgets": [forget], "ids": list(ids), "group": group, "marks": marks})
        gone = _list[:-MOST]
        del _list[:-MOST]
        last = _list[-1]["id"]
    for g in gone:
        for forget in filter(None, g["forgets"]):
            forget()
    return last


def _said(it: dict) -> dict:
    return {"id": it["id"], "text": it["text"].replace("{n}", count(it["n"]))}


def latest() -> dict | None:
    with _lock:
        return _said(_list[-1]) if _list else None


def take_back(which: int | None = None) -> dict | None:
    """Undoes the latest thing, or this one. None when there is nothing (any more)."""
    with _lock:
        at = next((i for i in range(len(_list) - 1, -1, -1) if which is None or _list[i]["id"] == which), None)
        if at is None:
            return None
        it = _list.pop(at)
    return {**_said(it), "done": sum(int(run() or 0) for run in reversed(it["runs"])), "of": it["n"], "marks": it["marks"], "ids": it["ids"][:5000]}


def clear() -> None:
    with _lock:
        _list.clear()


# ---- rows as they were
def rows(c, table: str, where: str, args=()) -> tuple[str, list[str], list[tuple]]:
    cur = c.execute(f"SELECT * FROM {table} WHERE {where}", args)
    return table, [d[0] for d in cur.description], [tuple(r) for r in cur.fetchall()]


def put(c, saved: tuple[str, list[str], list[tuple]], only: dict[int, int] | None = None) -> int:
    """Writes saved rows again. only: the files to do it for, and the id each has from now on."""
    table, columns, values = saved
    if only is not None:
        at = columns.index("id" if table == "files" else "file_id")
        values = [(*v[:at], only[v[at]], *v[at + 1:]) for v in values if v[at] in only]
    c.executemany(f"INSERT OR REPLACE INTO {table}({','.join(columns)}) VALUES({','.join('?' * len(columns))})", values)
    return len(values)


def count(n: int, what: str = "file") -> str:
    return f"{n:,} {what}{'' if n == 1 else 's'}"
