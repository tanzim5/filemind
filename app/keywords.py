"""Writes a picture's tags into the file itself, so that other programs find them too. Off unless the person switches it on.

The tags go where Adobe's programs, digiKam and Windows look for them: the keywords (dc:subject) of the file's XMP block. Only that
block changes. The picture's own bytes are copied as they are, the date stays, and keywords that came from somewhere else are left
alone. JPEG and PNG only. A file is skipped when a change could break something in it: signed Content Credentials, a second picture
or sound placed by its distance from the start, a block that can't be read."""
import ctypes
import json
import os
import re
import sqlite3
import struct
import threading
import time
import uuid
import zlib
from html import escape, unescape
from xml.etree import ElementTree

from . import db, indexer, stacks

KINDS = (".jpg", ".jpeg", ".png")
OWN = ("Favourites", stacks.KEPT, stacks.REJECTED)              # File Mind's marks, not words about the picture
MOST = 300 * 1024 * 1024
_XAP = b"http://ns.adobe.com/xap/1.0/\0"
_PNG, _PNG_XMP = b"\x89PNG\r\n\x1a\n", b"XML:com.adobe.xmp"
_DC, _RDF = "http://purl.org/dc/elements/1.1/", "http://www.w3.org/1999/02/22-rdf-syntax-ns#"
_EMPTY = ('<?xpacket begin="\ufeff" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="' + _RDF +
          '"></rdf:RDF></x:xmpmeta><?xpacket end="w"?>')
_SUBJECT = re.compile(r"<dc:subject>\s*<rdf:(Bag|Seq)(?:\s*/>|>(.*?)</rdf:\1>)\s*</dc:subject>", re.S)
_LI = re.compile(r"<rdf:li>(.*?)</rdf:li>", re.S)


class Skip(Exception):
    """This file is better left alone."""


# ---------------------------------------------------------------- the block of text
def edit(xmp: str | None, add, remove) -> tuple[str, list[str]]:
    """(the block with these keywords added and taken out, the ones that were not there before)."""
    text = _EMPTY if xmp is None else xmp
    if "<!DOCTYPE" in text or "<!ENTITY" in text:
        raise Skip("unusual XMP")
    if "dcterms:provenance" in text:
        raise Skip("signed Content Credentials")
    found = _SUBJECT.findall(text)
    if len(found) > 1 or text.count("<dc:subject") != len(found) or re.search(r"""xmlns:(?!dc\b)\w+\s*=\s*["']""" + re.escape(_DC), text):
        raise Skip("keywords in a form this does not know")
    had = [unescape(t) for t in _LI.findall(found[0][1])] if found else []
    if found and len(had) != found[0][1].count("<rdf:li"):
        raise Skip("keywords in a form this does not know")
    out = {t.casefold() for t in remove}
    now = [t for t in had if t.casefold() not in out]
    new = []
    for t in add:
        if t.casefold() not in {x.casefold() for x in now}:
            now.append(t); new.append(t)
    if now == had:
        return text, []
    block = "<dc:subject><rdf:Bag>" + "".join(f"<rdf:li>{escape(t, quote=False)}</rdf:li>" for t in now) + "</rdf:Bag></dc:subject>" if now else ""
    if found:
        text = _SUBJECT.sub(lambda _: block, text)
    else:
        end = text.rfind("</rdf:RDF>")
        if end < 0:
            raise Skip("unusual XMP")
        about = re.search(r"""rdf:about\s*=\s*(".*?"|'.*?')""", text)
        text = f'{text[:end]}<rdf:Description rdf:about={about[1] if about else chr(34) * 2} xmlns:dc="{_DC}">{block}</rdf:Description>{text[end:]}'
    if read(text) != now:
        raise Skip("the XMP can't be read back")
    return text, new


def read(xmp: str) -> list[str]:
    """The keywords, read the way another program would."""
    try:
        root = ElementTree.fromstring(xmp.strip("\0 \r\n\t\ufeff"))
    except ElementTree.ParseError as e:
        raise Skip("the XMP can't be read") from e
    return [li.text or "" for s in root.iter(f"{{{_DC}}}subject") for li in s.iter(f"{{{_RDF}}}li")]


# ---------------------------------------------------------------- the two kinds of file
def _jpeg(data: bytes) -> tuple[int, int, str | None]:
    """(where the block is or belongs, where it ends, its text)."""
    at, place, found = 2, 2, None
    if data[:2] != b"\xff\xd8":
        raise Skip("not a JPEG")
    second = False
    while at + 4 <= len(data) and data[at] == 0xFF and (0xE0 <= data[at + 1] <= 0xEF or data[at + 1] == 0xFE):
        end = at + 2 + struct.unpack_from(">H", data, at + 2)[0]
        body = data[at + 4:end]
        if end > len(data):
            raise Skip("not a whole JPEG")
        if data[at + 1] == 0xEB and b"jumb" in body[:64]:
            raise Skip("signed Content Credentials")
        if data[at + 1] == 0xE1 and body.startswith(_XAP):
            if found or second:                       # behind the list of further pictures: their places would shift
                raise Skip("more than one XMP block" if found else "more pictures in one file")
            found = (at, end, _text(body[len(_XAP):]))
        second = second or data[at + 1] == 0xE2 and body.startswith(b"MPF\0")
        if data[at + 1] == 0xE0 and place == at or data[at + 1] == 0xE1 and body.startswith(b"Exif\0") and place == at:
            place = end                               # a new block goes right behind these two
        at = end
    if at + 2 > len(data) or data[at] != 0xFF or data[at + 1] == 0xFF:
        raise Skip("not a whole JPEG")
    return found or (place, place, None)


def _png(data: bytes) -> tuple[int, int, str | None]:
    if data[:8] != _PNG or data[12:16] != b"IHDR":
        raise Skip("not a PNG")
    at, found = 8, None
    while at + 12 <= len(data):
        size, kind = struct.unpack_from(">I4s", data, at)
        end = at + 12 + size
        if end > len(data):
            raise Skip("not a whole PNG")
        if kind == b"caBX":
            raise Skip("signed Content Credentials")
        if kind == b"iTXt" and data[at + 8:end - 4].startswith(_PNG_XMP + b"\0"):
            if found:
                raise Skip("more than one XMP block")
            packed, body = data[at + 8 + len(_PNG_XMP) + 1], data[at + 8 + len(_PNG_XMP) + 3:end - 4].split(b"\0", 2)[-1]
            found = (at, end, _text(_unpack(body) if packed else body))
        if kind == b"IEND":
            return found or (33, 33, None)            # right behind the header
        at = end
    raise Skip("not a whole PNG")


def _unpack(body: bytes) -> bytes:
    try:
        tool = zlib.decompressobj()
        out = tool.decompress(body, 8 * 1024 * 1024)
    except zlib.error as e:
        raise Skip("the XMP can't be read") from e
    if tool.unconsumed_tail:
        raise Skip("unusual XMP")
    return out


def _text(raw: bytes) -> str:
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError as e:
        raise Skip("the XMP can't be read") from e


def change(data: bytes, add, remove) -> tuple[bytes, list[str]]:
    """(the whole file with its keywords changed, the keywords that were not there before). Everything but the block is as it was."""
    jpeg = data[:2] == b"\xff\xd8"
    start, end, xmp = _jpeg(data) if jpeg else _png(data)
    if xmp is None and not add:
        return data, []
    text, new = edit(xmp, add, remove)
    if text == xmp:
        return data, []
    raw = text.encode("utf-8")
    if jpeg:
        if len(raw) + len(_XAP) + 2 > 0xFFFF:
            raise Skip("no room for more")
        block = b"\xff\xe1" + struct.pack(">H", len(raw) + len(_XAP) + 2) + _XAP + raw
    else:
        body = b"iTXt" + _PNG_XMP + b"\0\0\0\0\0" + raw
        block = struct.pack(">I", len(body) - 4) + body + struct.pack(">I", zlib.crc32(body))
    return data[:start] + block + data[end:], new


# ---------------------------------------------------------------- on disk
def write(path: str, add, remove) -> tuple[os.stat_result, list[str]]:
    """Changes the file's keywords. The new file is written beside it first and takes its place in one step."""
    was = os.stat(path)
    if was.st_size > MOST or was.st_nlink > 1 or os.path.islink(path):
        raise Skip("too large, or one file under several names")
    if getattr(was, "st_file_attributes", 0) & 0x441001:        # only in the cloud, or read-only
        raise Skip("read-only, or not on this PC")
    with open(path, "rb") as f:
        data = f.read()
    new, added = change(data, add, remove)
    if new is data:
        return was, []
    beside = f"{path}.{uuid.uuid4().hex[:8]}.filemind.tmp"
    try:
        with open(beside, "xb") as f:
            f.write(new); f.flush(); os.fsync(f.fileno())
        os.utime(beside, ns=(was.st_atime_ns, was.st_mtime_ns))
        now = os.stat(path)
        if (now.st_size, now.st_mtime_ns) != (was.st_size, was.st_mtime_ns):
            raise OSError("changed meanwhile")
        _replace(path, beside)
        os.utime(path, ns=(was.st_atime_ns, was.st_mtime_ns))       # once more: Windows' note on where a file came from moves the date
    except BaseException:
        if os.path.exists(beside) and not os.path.exists(path):
            os.rename(beside, path)                                 # Windows stopped half way: the picture keeps its name
        elif os.path.exists(beside):
            os.unlink(beside)
        raise
    return os.stat(path), added


def _replace(path: str, by: str) -> None:
    if os.name != "nt":
        os.replace(by, path)
        return
    # Windows' own way of saving over a file: who may open it, when it was made and where it came from stay with it.
    if not ctypes.WinDLL("kernel32", use_last_error=True).ReplaceFileW(ctypes.c_wchar_p(path), ctypes.c_wchar_p(by), None, 0, None, None):
        raise ctypes.WinError(ctypes.get_last_error())


# ---------------------------------------------------------------- keeping up
_lock, _again = threading.Lock(), threading.Event()
_worker: threading.Thread | None = None


def on() -> bool:
    row = db.conn().execute("SELECT value FROM meta WHERE key='tags_in_files'").fetchone()
    return bool(row) and row[0] == "1"


def switch(want: bool) -> None:
    c = db.conn()
    c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('tags_in_files', ?)", ("1" if want else "0",))
    c.commit()
    kick()


def _todo(c) -> list[tuple]:
    """(file, path, size, mtime, the tags it should have, those put there by this) for the files that are behind."""
    want: dict[int, set[str]] = {}
    for fid, tag in c.execute("SELECT ft.file_id, ft.tag FROM file_tags ft JOIN files f ON f.id=ft.file_id "
                              f"WHERE LOWER(f.ext) IN ({','.join('?' * len(KINDS))})", KINDS):
        if tag not in OWN:
            want.setdefault(fid, set()).add(tag)
    kept = {r[0]: (set(json.loads(r[1])), json.loads(r[2])) for r in c.execute("SELECT file_id, tags, mine FROM file_keywords")}
    behind = [i for i in want.keys() | kept.keys() if want.get(i, set()) != kept.get(i, (set(), []))[0]]
    out = []
    for k in range(0, len(behind), 500):
        part = behind[k:k + 500]
        for r in c.execute(f"SELECT id, path, size, mtime FROM files WHERE seq_json IS NULL AND status='done' AND id IN ({','.join('?' * len(part))})", part):
            out.append((*r, want.get(r[0], set()), kept.get(r[0], (set(), []))[1]))
    return out


def sync(pause: float = 0.0) -> int:
    """Brings the files up to date with their tags. Returns how many could not be opened just now."""
    c, busy = db.conn(), 0
    for fid, path, size, mtime, want, mine in _todo(c):
        if not on():
            return 0
        why = None
        try:
            info, new = write(path, sorted(want, key=str.casefold), [t for t in mine if t not in want])     # only what this put there is taken out
            mine = [t for t in mine if t in want and t not in new] + new
            _follow(c, fid, size, mtime, info)
        except Skip as e:
            why = str(e)
        except OSError:                               # open in another program, or its drive is away
            busy += 1
            continue
        if want or mine:
            c.execute("INSERT OR REPLACE INTO file_keywords(file_id, tags, mine, skipped) VALUES(?,?,?,?)", (fid, json.dumps(sorted(want)), json.dumps(mine), why))
        else:
            c.execute("DELETE FROM file_keywords WHERE file_id=?", (fid,))
        c.commit()
        time.sleep(pause)
    return busy


def _follow(c, fid: int, size: int, mtime: float, info: os.stat_result) -> None:
    """The library knows the file by its size and date. It is the same picture, so nothing about it has to be worked out again."""
    if info.st_size == size:
        return
    was, now = f"{size}:{mtime}", f"{info.st_size}:{info.st_mtime}"
    c.execute("UPDATE files SET size=?, mtime=? WHERE id=? AND size=? AND mtime=?", (info.st_size, info.st_mtime, fid, size, mtime))
    for key in ("camera_key", "sharp_key", "ocr_key"):
        c.execute(f"UPDATE files SET {key}=? WHERE id=? AND {key}=?", (now, fid, was))


def kick() -> None:
    """Something about the tags changed. The files follow a moment later, all together, so a quick undo costs nothing."""
    global _worker
    if not on():
        return
    with _lock:
        _again.set()
        if _worker is None:
            _worker = threading.Thread(target=_work, daemon=True, name="tags into files")
            _worker.start()


def _work() -> None:
    global _worker
    tries = 0
    while True:
        _again.clear()
        time.sleep(3)
        if _again.is_set():
            continue
        try:
            while indexer.state["running"]:           # reading a folder compares sizes; one thing at a time
                time.sleep(1)
            busy = sync(0.01)
        except sqlite3.Error:
            busy = 1
        tries = tries + 1 if busy else 0
        if busy and tries < 30:
            _again.wait(60)
        with _lock:
            if not _again.is_set() and not (busy and tries < 30):
                _worker = None
                return


def status() -> dict:
    done, left = db.conn().execute("SELECT COUNT(*) - COUNT(skipped), COUNT(skipped) FROM file_keywords WHERE tags != '[]'").fetchone()
    return {"on": on(), "written": done, "skipped": left, "waiting": len(_todo(db.conn())) if on() else 0}
