"""SQLite snapshots and portable catalogue drive-letter migration."""
import json
import logging
import ntpath
import re
from pathlib import Path
import shutil
import sqlite3
import threading
import time
import uuid

_lock = threading.Lock()


def backup(path, force=False):
    path = Path(path)
    if not path.is_file():
        return False
    with _lock:
        folder = path.parent / "backups"
        folder.mkdir(exist_ok=True)
        if folder.is_symlink() or folder.resolve().parent != path.parent.resolve():
            raise ValueError("Invalid backup directory")
        copies = sorted((p for p in folder.glob("catalogue-*.sqlite") if re.fullmatch(r"catalogue-\d{8}-\d{6}-[0-9a-f]{8}\.sqlite", p.name) and not p.is_symlink()), key=lambda p: p.stat().st_mtime, reverse=True)
        if copies and not force and time.time() - copies[0].stat().st_mtime < 86400:
            return False
        if shutil.disk_usage(folder).free < path.stat().st_size * 1.2 + 128 * 1024**2:
            raise OSError("Insufficient free space for catalogue backup")
        tmp = folder / (uuid.uuid4().hex + ".partial")
        try:
            from contextlib import closing
            with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as src, closing(sqlite3.connect(tmp)) as dst:
                src.backup(dst, pages=256, sleep=.05)
                if dst.execute("PRAGMA quick_check").fetchone() != ("ok",):
                    raise ValueError("Backup integrity check failed")
                dst.execute("PRAGMA journal_mode=DELETE")
            tmp.replace(folder / ("catalogue-" + time.strftime("%Y%m%d-%H%M%S-") + tmp.stem[:8] + ".sqlite"))
            for old in copies[2:]:
                if not old.is_symlink():
                    old.unlink(missing_ok=True)
            return True
        finally:
            tmp.unlink(missing_ok=True)


def before_upgrade(path):
    marker = path.parent / ".pre-v1"
    if not marker.exists() and backup(path, force=True):
        marker.touch()


def periodic(path):
    while True:
        try:
            backup(path)
        except Exception as exc:
            logging.warning("Catalogue backup failed (%s)", type(exc).__name__)
        time.sleep(6 * 3600)


def check_drive(folder, drive, identity):
    home = folder.parent
    marker = home / "catalogue-v1.txt"
    if (home.name != ".filemind-catalogue" or folder.resolve() != folder.absolute()
            or folder.drive.lower() != drive.lower() or marker.stat().st_size != 16
            or marker.read_bytes().hex().upper() != identity):
        raise ValueError("Drive catalogue identity mismatch")


def relink(c, drive, identity=None):
    """Only inside a dedicated drive catalogue. Never update historical undo paths."""
    if not re.fullmatch("[A-Za-z]:", drive):
        raise ValueError("Invalid drive")
    def moved(value):
        prefix, rest = ntpath.splitdrive(value)
        if not re.fullmatch("[A-Za-z]:", prefix) or not rest.startswith("\\") or ".." in rest.split("\\"):
            raise ValueError("Invalid portable path")
        return drive + rest
    if identity:
        with c:
            c.execute("INSERT OR IGNORE INTO meta(key,value) VALUES('drive_id',?)", (identity,))
            if c.execute("SELECT value FROM meta WHERE key='drive_id'").fetchone()[0] != identity:
                raise ValueError("Drive marker does not match the catalogue")
    roots = list(c.execute("SELECT id,path FROM roots"))
    if not any(moved(path) != path for _, path in roots):
        return
    if len({ntpath.splitdrive(path)[0].lower() for _, path in roots}) != 1:
        raise ValueError("Cannot relink a mixed catalogue")
    with c:
        for rid, path in roots:
            c.execute("UPDATE roots SET path=? WHERE id=?", (moved(path), rid))
        for fid, path, seq in c.execute("SELECT id,path,seq_json FROM files ORDER BY id"):
            dest = moved(path)
            if seq:
                info = json.loads(seq)
                info["dir"] = moved(info["dir"])
                seq = json.dumps(info)
            c.execute("UPDATE files SET path=?,parent=?,seq_json=? WHERE id=?",
                      (dest, ntpath.normcase(ntpath.dirname(dest)), seq, fid))
        if identity:
            # Undo records contain absolute paths which may now refer to another disk.
            c.execute("UPDATE commits SET undone=1 WHERE undone=0")
        c.execute("DELETE FROM dup_cache")
        c.execute("DELETE FROM discover_cache")
