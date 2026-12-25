"""A tiny blurred version of every preview, all in one file, so the gallery can show a picture where nothing has been loaded yet.

data/tiny.bin holds one slot per file id. The app maps it into memory and reads the slot of a tile in a few microseconds, without
decoding anything. A slot is: the first 8 hex digits of the preview's name as a number (says which preview it was made from), width,
height, two spare bytes, then width x height pixels of 16 bits (RGB 5-6-5). A slot that does not match its preview is ignored."""
import ctypes
import os
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import numpy as np
from PIL import Image

from . import db

PIXELS = 1024
SLOT = 8 + 2 * PIXELS


def path() -> Path:
    return db.DATA_DIR / "tiny.bin"


def stamp(thumb: str) -> int:
    try:
        return int(thumb[:8], 16)
    except (TypeError, ValueError):
        return 0


def slot(thumb: str, folder: Path) -> bytes | None:
    """What the slot of this preview holds, or None when it cannot be read."""
    try:
        with Image.open(folder / thumb) as im:
            im.draft("RGB", (80, 80))
            im = im.convert("RGB")
            wide = im.width / max(1, im.height)
            w = max(4, min(128, round((PIXELS * wide) ** 0.5)))
            h = max(4, min(128, PIXELS // w))
            a = np.asarray(im.resize((w, h), Image.Resampling.BOX), dtype=np.uint16)
    except (OSError, ValueError, SyntaxError):
        return None
    packed = ((a[..., 0] >> 3) << 11) | ((a[..., 1] >> 2) << 5) | (a[..., 2] >> 3)
    return stamp(thumb).to_bytes(4, "little") + bytes((w, h, 0, 0)) + packed.astype("<u2").tobytes()


def _open():
    """The file, for writing. Ids have gaps, so on Windows the empty parts take no room on the disk."""
    p = path()
    new = not p.exists()
    f = open(p, "w+b" if new else "r+b", buffering=0)
    if new and os.name == "nt":
        import msvcrt
        done = ctypes.c_ulong()
        ctypes.windll.kernel32.DeviceIoControl(ctypes.c_void_p(msvcrt.get_osfhandle(f.fileno())), 0x000900C4, None, 0, None, 0, ctypes.byref(done), None)
    return f


def missing(c) -> list[tuple[int, str]]:
    """The files whose slot is empty or was made from another preview."""
    rows = [(r[0], r[1]) for r in c.execute("SELECT id, thumb FROM files WHERE status='done' AND thumb IS NOT NULL AND thumb<>'' ORDER BY id")]
    if not rows or not path().exists():
        return [r for r in rows if stamp(r[1])]
    size = path().stat().st_size // SLOT
    if not size:
        return [r for r in rows if stamp(r[1])]
    held = np.memmap(path(), dtype=np.uint8, mode="r", shape=(size, SLOT))
    heads = np.array(held[:, :4]).view("<u4").ravel()
    del held
    return [(i, t) for i, t in rows if (s := stamp(t)) and (i >= size or heads[i] != s)]


def backfill(wait=lambda: time.sleep(0.01)) -> int:
    """Makes the ones that are missing, a hundred at a time."""
    from . import extract
    todo, done = missing(db.conn()), 0
    if not todo:
        return 0
    with _open() as f, ThreadPoolExecutor(3, thread_name_prefix="tiny") as pool:
        for s in range(0, len(todo), 100):
            part = todo[s:s + 100]
            for (fid, _), data in zip(part, pool.map(lambda r: slot(r[1], extract.THUMB_DIR), part)):
                if data:
                    f.seek(fid * SLOT)
                    f.write(data.ljust(SLOT, b"\0"))
                    done += 1
            wait()
    return done
