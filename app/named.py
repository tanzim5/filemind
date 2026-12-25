"""Words of the question that stand in a file's own name, or in the names of the folders it lies in.

A name is something the person gave the file, so it counts, however far down the model would have put the picture. Whole words
are compared ("cat" is not in "location"), and a word that half of the library carries ("final", "image") says little."""
import math
import re
import sqlite3
import threading
import unicodedata
from functools import lru_cache

import numpy as np

from . import db

PLAIN = frozenset("a an the and or with for from of in on at to by is it that this was were are has have had not no you his her its our their my me "
                  "some any all one who what very as be been i we".split())
_SEAMS = re.compile(r"(?<=[a-z])(?=[A-Z])|(?<=[^\W\d_])(?=\d)|(?<=\d)(?=[^\W\d_])")


def split(text: str) -> list[str]:
    """"TeaStall_v2 (1).png" -> tea, stall, v, 2, 1, png. Letters keep their marks in every script."""
    text = _SEAMS.sub(" ", text)
    if text.isascii():
        return re.findall(r"[a-z0-9]+", text.lower())
    return "".join(c if c.isalnum() or unicodedata.category(c)[0] == "M" else " " for c in unicodedata.normalize("NFC", text).lower()).split()


def words(text: str) -> list[str]:
    """The words of a question that could be in a name."""
    return list(dict.fromkeys(w for w in split(text or "") if w not in PLAIN))[:8]


@lru_cache(maxsize=8192)
def _folders(parent: str) -> str:
    return " " + " ".join(split(" ".join(re.split(r"[\\/]+", parent)[1:][-3:]))) + " "


class _Index:
    def __init__(self, rows, old: "_Index | None"):
        kept = dict(zip(old.ids.tolist(), zip(old.paths, old.names, old.folders))) if old else {}
        self.ids = np.fromiter((r[0] for r in rows), np.int64, len(rows))
        self.paths, self.names, self.folders = [], [], []
        for fid, path in rows:
            was = kept.get(fid)
            if was is None or was[0] != path:
                cut = max(path.rfind("\\"), path.rfind("/"))
                stem, dot, _ = path[cut + 1:].rpartition(".")
                was = path, " " + " ".join(split(stem if dot else path[cut + 1:])) + " ", _folders(path[:max(cut, 0)])
            self.paths.append(was[0]); self.names.append(was[1]); self.folders.append(was[2])
        self.name_text = _Lines(self.names)
        each = {t: i for i, t in enumerate(dict.fromkeys(self.folders))}      # thousands of files, a few hundred folders
        self.folder_text, self.folder_of = _Lines(list(each)), np.fromiter((each[t] for t in self.folders), np.int64, len(rows))


class _Lines:
    """Many short texts searched as one, which is a hundred times quicker than one by one."""
    def __init__(self, texts: list[str]):
        self.text = "\n".join(texts) + "\n"
        self.ends = np.cumsum(np.fromiter((len(t) + 1 for t in texts), np.int64, len(texts)))

    def having(self, probes) -> np.ndarray:
        out = np.zeros(len(self.ends), bool)
        for probe in probes:
            at, text = self.text.find(probe), self.text
            while at >= 0:
                line = int(np.searchsorted(self.ends, at, side="right"))
                out[line] = True
                at = text.find(probe, int(self.ends[line]))       # once per line is enough
        return out


_lock = threading.Lock()
_cache: tuple | None = None


def _index() -> _Index:
    global _cache
    with _lock:
        c = db.conn()
        try:
            gen = c.execute("SELECT value FROM meta WHERE key='index_gen'").fetchone()
        except sqlite3.OperationalError:               # a library from before the counter: read every time
            gen = None
        now = (db.DB_PATH, gen[0] if gen else None)
        if _cache is None or _cache[0] != now or gen is None:
            old = _cache[1] if _cache and _cache[0][0] == db.DB_PATH else None
            _cache = now, _Index(c.execute("SELECT id, path FROM files WHERE status='done' ORDER BY id").fetchall(), old)
        return _cache[1]


def _probe(w: str) -> tuple[str, ...]:
    if len(w) <= 3 or w.isdigit():
        return (f" {w} ", f" {w}s ")
    if len(w) == 4:
        return (f" {w}",)
    return (w[:-1] if w.endswith("s") and not w.endswith("ss") else w,)


class Match:
    """points: 0..1 for every file (1: all the words, and they are rare ones). name / folder: where the words were."""
    def __init__(self, ids, points, name, folder):
        self.ids, self.points, self._name, self._folder = ids, points, name, folder
        self._at = None

    def __bool__(self):
        return bool(self.points.any())

    def where(self, ids) -> np.ndarray:
        """The points of these files, in this order."""
        if not len(self.ids):
            return np.zeros(len(ids))
        at = np.clip(np.searchsorted(self.ids, ids), 0, len(self.ids) - 1)
        return np.where(self.ids[at] == ids, self.points[at], 0.0)

    def why(self, fid: int) -> list[str]:
        i = int(np.searchsorted(self.ids, fid))
        if i >= len(self.ids) or self.ids[i] != fid:
            return []
        return ["In the name"] if self._name[i] else ["In the folder name"] if self._folder[i] else []


def match(thoughts: list[list[list[str]]]) -> Match:
    """thoughts: for each thing that was said, one or more ways to say it (translated, and as typed), each a list of words."""
    thoughts = [[w for w in ways if w] for ways in thoughts]
    thoughts = [w for w in thoughts if w]
    if not thoughts:
        return Match(np.zeros(0, np.int64), np.zeros(0), np.zeros(0, bool), np.zeros(0, bool))
    ix = _index()
    n = len(ix.ids)
    points, name, folder = np.zeros(n), np.zeros(n, bool), np.zeros(n, bool)
    seen: dict[str, tuple] = {}
    for ways in thoughts:
        best = np.zeros(n)
        for said in ways:
            got_name, got_any, total = np.zeros(n), np.zeros(n), 0.0
            for w in said:
                if w not in seen:
                    in_name = ix.name_text.having(_probe(w))
                    in_folder = ix.folder_text.having(_probe(w))[ix.folder_of] & ~in_name if len(w) > 2 else np.zeros(n, bool)
                    df = int(in_name.sum() + in_folder.sum())
                    seen[w] = in_name, in_folder, math.log2((n + 1) / df) if df else math.log2(n + 1)
                in_name, in_folder, bits = seen[w]
                bits = max(bits, 0.3)
                total += bits
                got_name += in_name * bits
                got_any += (in_name + 0.5 * in_folder) * bits
            share = got_any / total
            whole = got_name >= total - 1e-6
            # how telling the words are: one that a single file carries is worth all, one on every tenth file about a third
            telling = min(1.0, max(0.12, total / 8))
            p = np.where(whole, 1.0, np.where(share >= 0.45, 0.45 * share, 0.0)) * telling
            name |= whole
            folder |= ~whole & (p > 0) & (got_name == 0)
            best = np.maximum(best, p)
        points += best / len(thoughts)
    return Match(ix.ids, points, name, folder)
