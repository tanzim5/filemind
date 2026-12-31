"""When files were last opened. "The picture I was working on 10 minutes ago" is often a file that was only looked at or
placed into something else, so its own date did not change.

Two places know: File Mind itself (every file opened from it), and the list of recent files Windows keeps for the Start menu.
Only files that are already in the library are matched, nothing is written anywhere but the library's own database, and the
Windows list can be left out in Settings (prefs "windows_recent")."""
import os
import struct
import threading
import time
from pathlib import Path

from . import db

_lock = threading.Lock()
_links: dict[str, tuple[float, str | None]] = {}       # link file -> (its time, the file it points at)
_ids: dict[str, int | None] = {}                       # path as it is spelled in the library -> id
_ids_for = None
_result: dict[int, float] = {}
_looked = 0.0
use_windows: bool | None = None                        # None: not read from the library's preferences yet


def _table():
    db.conn().execute("CREATE TABLE IF NOT EXISTS opened (file_id INTEGER PRIMARY KEY, at REAL NOT NULL)")


def note(fid: int) -> None:
    """File Mind opened this file just now."""
    global _looked
    _table()
    c = db.conn()
    c.execute("INSERT INTO opened(file_id, at) VALUES(?, ?) ON CONFLICT(file_id) DO UPDATE SET at=excluded.at", (int(fid), time.time()))
    c.commit()
    _looked = 0.0


def allow_windows(on: bool) -> None:
    global use_windows, _looked
    c = db.conn()
    c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('windows_recent', ?)", ("1" if on else "0",))
    c.commit()
    use_windows, _looked = on, 0.0


def _windows_allowed() -> bool:
    if os.environ.get("FILEMIND_PORTABLE_DRIVE"):
        return False
    global use_windows
    if use_windows is None:
        row = db.conn().execute("SELECT value FROM meta WHERE key='windows_recent'").fetchone()
        use_windows = row is not None and row[0] == "1"
    return use_windows


def recent_folder() -> Path | None:
    base = os.environ.get("APPDATA")
    return Path(base) / "Microsoft" / "Windows" / "Recent" if base else None


def link_target(raw: bytes) -> str | None:
    """The local path a Windows shortcut points at (MS-SHLLINK), or None for folders on a network, web pages and the like."""
    try:
        if len(raw) < 76 or raw[:4] != b"L\0\0\0":
            return None
        flags = struct.unpack_from("<I", raw, 20)[0]
        at = 76
        if flags & 1:                                              # a list of shell items comes first: skip it
            at += 2 + struct.unpack_from("<H", raw, at)[0]
        if not flags & 2:
            return None
        size, header, where, _, base, _, suffix = struct.unpack_from("<7I", raw, at)
        if not where & 1:
            return None
        if header >= 0x24:                                         # the same paths once more in Unicode
            base_u, suffix_u = struct.unpack_from("<2I", raw, at + 28)

            def wide(offset):
                start = at + offset
                end = start
                while end + 1 < at + size and raw[end:end + 2] != b"\0\0":
                    end += 2
                return raw[start:end].decode("utf-16-le")
            return wide(base_u) + (wide(suffix_u) if suffix_u else "") or None

        def narrow(offset):
            return raw[at + offset: raw.index(b"\0", at + offset)].decode("mbcs" if os.name == "nt" else "latin-1")
        return narrow(base) + narrow(suffix) or None
    except (struct.error, ValueError, IndexError):
        return None


def _windows() -> dict[str, float]:
    """{path: when it was opened} from Windows' list. Only links that changed since the last look are read."""
    folder = recent_folder()
    if folder is None:
        return {}
    out, seen = {}, set()
    try:
        with os.scandir(folder) as entries:
            for e in entries:
                if not e.name.lower().endswith(".lnk"):
                    continue
                seen.add(e.name)
                stamp = e.stat().st_mtime
                known = _links.get(e.name)
                if known is None or known[0] != stamp:
                    try:
                        known = (stamp, link_target(Path(e.path).read_bytes()))
                    except OSError:
                        known = (stamp, None)
                    _links[e.name] = known
                if known[1]:
                    out[os.path.normcase(known[1])] = stamp
    except OSError:
        return {}
    for gone in _links.keys() - seen:
        _links.pop(gone, None)
    return out


def times() -> dict[int, float]:
    """{file id: when it was last opened}. Looked up at most every few seconds; a look costs about a millisecond."""
    global _result, _looked, _ids, _ids_for
    if time.monotonic() - _looked < 3 and _looked:
        return _result
    with _lock:
        c = db.conn()
        _table()
        found = {r[0]: r[1] for r in c.execute("SELECT file_id, at FROM opened")}
        if _windows_allowed():
            recent = _windows()
            generation = c.execute("SELECT value FROM meta WHERE key='index_gen'").fetchone()
            if _ids_for != (db.DB_PATH, generation and generation[0]):
                _ids, _ids_for = {}, (db.DB_PATH, generation and generation[0])
            for path, stamp in recent.items():
                if path not in _ids:
                    row = c.execute("SELECT id FROM files WHERE parent=? AND name=? COLLATE NOCASE AND status='done'",
                                    (os.path.dirname(path), os.path.basename(path))).fetchone()
                    _ids[path] = row[0] if row else None
                fid = _ids[path]
                if fid is not None:
                    found[fid] = max(found.get(fid, 0), stamp)
        _result, _looked = found, time.monotonic()
        return found
