"""Scoring half-remembered clues: roughly when, which colours, what feel, which folder, together with what the file shows.

Each clue is weighed by how much it narrows things down. "10 minutes ago" fits a handful of files, so it says a lot; "white" fits
thousands, so it says little. And memory slips, so a clue that does not fit counts against a file but never rules it out:

    points = log2( reliable * fit / average fit + (1 - reliable) )

The points of all clues add up with those of the words. Everything is worked out for the whole library at once, in numpy."""
import math
import re

import numpy as np

from . import colors, looks

# People name colours loosely: "green" is also forest and lime. How much of each stored swatch counts for the word.
FAMILY = {
    "red": {"red": 1, "coral": .6, "magenta": .25}, "coral": {"coral": 1, "red": .4, "pink": .4}, "orange": {"orange": 1, "amber": .7, "coral": .6},
    "amber": {"amber": 1, "orange": .6, "yellow": .6, "tan": .3}, "yellow": {"yellow": 1, "amber": .8, "lime": .3}, "lime": {"lime": 1, "green": .6, "yellow": .3},
    "green": {"green": 1, "forest": .9, "lime": .8, "teal": .35}, "forest": {"forest": 1, "green": .6}, "teal": {"teal": 1, "cyan": .7, "forest": .3, "green": .2},
    "cyan": {"cyan": 1, "sky": .6, "teal": .6}, "sky": {"sky": 1, "cyan": .7, "blue": .4}, "blue": {"blue": 1, "sky": .8, "navy": .8, "cyan": .6, "indigo": .5, "teal": .25},
    "navy": {"navy": 1, "blue": .5, "indigo": .4}, "indigo": {"indigo": 1, "purple": .7, "blue": .5}, "purple": {"purple": 1, "indigo": .8, "magenta": .7},
    "magenta": {"magenta": 1, "pink": .6, "purple": .6}, "pink": {"pink": 1, "blush": .8, "magenta": .7, "coral": .4}, "blush": {"blush": 1, "pink": .7, "cream": .3},
    "brown": {"brown": 1, "tan": .7}, "tan": {"tan": 1, "brown": .5, "cream": .5}, "cream": {"cream": 1, "white": .4, "tan": .4, "blush": .3},
    "white": {"white": 1, "cream": .6}, "grey": {"grey": 1, "charcoal": .6, "white": .1}, "charcoal": {"charcoal": 1, "black": .5, "grey": .5}, "black": {"black": 1, "charcoal": .6},
}
_KEYS = [k for k, _, _ in colors.SWATCHES]
_INDEX = {k: i for i, k in enumerate(_KEYS)}
RELIABLE = {"time": 0.9, "color": 0.6, "mood": 0.6, "place": 0.8, "words": 0.92}
PAD = 0.28                 # how fast a time stops fitting outside its window, in natural-log units of its age
WORD_STEP = 4.3            # points for one standard deviation of closeness to the words...
WORD_START = 6.5           # ...above this many


class Library:
    """The columns the clues need, one entry per file, sorted by id. Kept between searches; when files change only those are read again."""

    COLUMNS = "id,root_id,path,mtime,taken,pal,look"

    def __init__(self, rows=()):
        rows = sorted(rows, key=lambda r: r["id"])
        n = len(rows)
        self.ids = np.fromiter((r["id"] for r in rows), np.int64, n)
        self.mtime = np.fromiter((r["mtime"] or 0 for r in rows), np.float64, n)
        self.taken = np.fromiter((r["taken"] if r["taken"] and r["taken"] > 0 else 0 for r in rows), np.float64, n)
        self.root = np.fromiter((r["root_id"] or 0 for r in rows), np.int64, n)
        self.path = np.empty(n, object)
        self.path[:] = [r["path"] for r in rows]
        self.shares = np.zeros((n, len(_KEYS)), np.float32)
        self.looks = np.zeros((n, len(looks.PARTS)), np.float32)
        for i, r in enumerate(rows):
            for k, v in colors.shares(r["pal"]).items():
                if k in _INDEX:
                    self.shares[i, _INDEX[k]] = v
            self.looks[i] = looks.row(r["look"])
        self.opened = np.zeros(n)

    def changed(self, ids: np.ndarray, mtimes: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Against the library as it is now: (files here to drop, files to read)."""
        order = np.argsort(ids)
        ids, mtimes = ids[order], mtimes[order]
        if not len(self.ids) or not len(ids):
            return self.ids, ids
        at = np.searchsorted(self.ids, ids).clip(max=len(self.ids) - 1)
        same = (self.ids[at] == ids) & (self.mtime[at] == mtimes)
        return self.ids[~np.isin(self.ids, ids[same])], ids[~same]

    def merged(self, drop: np.ndarray, rows) -> "Library":
        new, out = Library(rows), Library()
        stay = ~np.isin(self.ids, drop)
        order = np.argsort(np.concatenate([self.ids[stay], new.ids]))
        for name in ("ids", "mtime", "taken", "root", "path", "shares", "looks"):
            setattr(out, name, np.concatenate([getattr(self, name)[stay], getattr(new, name)])[order])
        out.opened = np.zeros(len(out.ids))
        return out

    def set_opened(self, opened: dict[int, float]):
        self.opened = np.zeros(len(self.ids))
        if opened and len(self.ids):
            want = np.fromiter(opened, np.int64, len(opened))
            at = np.searchsorted(self.ids, want).clip(max=len(self.ids) - 1)
            there = self.ids[at] == want
            self.opened[at[there]] = np.fromiter(opened.values(), np.float64, len(opened))[there]

    def color(self, key: str) -> np.ndarray:
        """How much of each picture is this colour, counting its close relatives."""
        weights = np.zeros(len(_KEYS), np.float32)
        for k, w in FAMILY.get(key, {key: 1}).items():
            if k in _INDEX:
                weights[_INDEX[k]] = w
        return self.shares @ weights

    def mood(self, key: str) -> np.ndarray:
        return looks.fit(self.looks, key)

    def stamps(self, touch: str | None) -> list[np.ndarray]:
        """The dates a time can be about: when it was worked on or opened, when it was taken, or whichever fits."""
        if touch == "worked":
            return [self.mtime, self.opened]
        if touch == "taken":
            return [np.where(self.taken > 0, self.taken, self.mtime)]
        return [np.where(self.taken > 0, self.taken, self.mtime), self.mtime]


def time_fit(stamp: np.ndarray, after: float, before: float, now: float) -> np.ndarray:
    """1 inside the window (a touch more near its middle); outside it falls off by how different the age is, not by days:
    a day matters for yesterday and means nothing for last year."""
    age = np.maximum(now - stamp, 30.0)
    near, far = max(now - before, 30.0), max(now - after, 60.0)
    if far <= near:
        near, far = far * 0.8, near * 1.2
    log_age, lo, hi = np.log(age), math.log(near), math.log(far)
    off = np.maximum(lo - log_age, 0) + np.maximum(log_age - hi, 0)
    middle = 1 - 0.2 * np.clip(np.abs(log_age - (lo + hi) / 2) / max((hi - lo) / 2, 1e-6), 0, 1)
    return np.where(stamp > 0, middle * np.exp(-off / PAD), 0.0)


def _points(fit: np.ndarray, reliable: float, scope: np.ndarray | None) -> np.ndarray:
    inside = fit if scope is None else fit[scope]
    average = max(float(inside.mean()) if len(inside) else 0.0, 0.5 / max(len(inside), 1))
    return np.log2(reliable * fit / average + (1 - reliable))


def word_points(z: np.ndarray) -> np.ndarray:
    """From closeness to the words (standard deviations above the library's middle) to points."""
    r = RELIABLE["words"]
    bits = np.clip(WORD_STEP * z - WORD_START, -40, 60)
    return np.log2(r * np.exp2(bits) + (1 - r))


class Clues:
    """Everything remembered about a file except its words, as points per file plus how well each clue fits."""

    def __init__(self, lib: Library, soft: dict, place_roots: set[int], now: float, scope: np.ndarray | None = None):
        self.lib, self.now, self.soft = lib, now, soft
        self.fits: list[tuple[str, str, np.ndarray]] = []           # (what kind of clue, its name, fit per file)
        after, before = soft.get("after"), soft.get("before")
        if after is not None or before is not None:
            a, b = float(after or 0), float(before if before is not None else now)
            stamps = lib.stamps(soft.get("touch"))
            fits = [time_fit(s, a, b, now) for s in stamps]
            best = np.argmax(np.vstack(fits), axis=0)
            self.stamp = np.choose(best, stamps)
            self.fits.append(("time", "", np.max(np.vstack(fits), axis=0)))
        else:
            self.stamp = None
        named = soft.get("colors") or ([soft["color"]] if soft.get("color") else [])
        for key in named:
            # A red car is red in a tenth of the picture, a red picture in most of it.
            low, span = (0.01, 0.10) if key in (soft.get("colors_of") or ()) else (0.02, 0.33)
            self.fits.append(("color", key, np.clip((lib.color(key) - low) / span, 0, 1) ** 0.7))
        for key in soft.get("moods") or []:
            self.fits.append(("mood", key, lib.mood(key)))
        if soft.get("place"):
            part = re.compile(rf"[\\/]{re.escape(soft['place'])}[^\\/]*[\\/]", re.I)
            roots = np.isin(lib.root, list(place_roots)) if place_roots else np.zeros(len(lib.ids), bool)
            self.fits.append(("place", soft["place"], (roots | np.fromiter((bool(part.search(p)) for p in lib.path), bool, len(lib.path))).astype(np.float32)))
        self.points = np.zeros(len(lib.ids), np.float64)
        for kind, _, fit in self.fits:
            weight = 1.0 if kind != "color" else 1.0 / math.sqrt(len(named))      # three colours are not three times the evidence
            self.points += weight * _points(fit, RELIABLE[kind], scope)
        if any(kind in ("color", "mood") for kind, *_ in self.fits):               # a sound has no colours: it is not what was seen
            self.points[~lib.shares.any(axis=1) & (lib.looks[:, looks.PARTS.index("C")] < 0)] -= 6.0

    def __bool__(self):
        return bool(self.fits)

    def where(self, ids: np.ndarray) -> np.ndarray:
        return np.searchsorted(self.lib.ids, ids).clip(max=max(len(self.lib.ids) - 1, 0))

    def share(self) -> np.ndarray:
        """How well each file fits all the clues together, 0 to 1."""
        return np.mean(np.vstack([f for _, _, f in self.fits]), axis=0) if self.fits else np.ones(len(self.lib.ids))

    def why(self, fid: int) -> list[str]:
        """The clues this file fits, in a person's words."""
        from . import when
        at = int(np.searchsorted(self.lib.ids, fid))
        if at >= len(self.lib.ids) or self.lib.ids[at] != fid:
            return []
        out = []
        for kind, key, fit in self.fits:
            if fit[at] < 0.35:
                continue
            if kind == "time":
                out.append(when.ago(float(self.stamp[at]), self.now))
            elif kind == "color":
                out.append(colors.label(key))
            elif kind == "mood":
                out.append(looks.LABEL[key])
            else:
                out.append(key.title())
        return out
