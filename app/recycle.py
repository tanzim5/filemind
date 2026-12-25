"""Takes files back out of the Windows Recycle Bin.

Windows keeps two files there for each deleted one: $R... is the file itself, $I... says where it was and when it went. A file
comes back by moving $R... to that place; both are on the same drive, so nothing is copied. Only entries for paths this app
has just binned are ever looked for."""
import os
import struct
from pathlib import Path


def _bins(path: str) -> list[Path]:
    drive = os.path.splitdrive(os.path.abspath(path))[0]
    top = Path(drive + os.sep) / "$Recycle.Bin"
    try:
        return [Path(e.path) for e in os.scandir(top) if e.is_dir()]          # one folder per account; only one's own opens
    except OSError:
        return []


def _where_it_was(info: bytes) -> str | None:
    """The original path in a $I file: version, size, time deleted, then the path (its length first since Windows 10)."""
    if len(info) < 28:
        return None
    version = struct.unpack_from("<q", info)[0]
    raw = info[28:28 + 2 * struct.unpack_from("<i", info, 24)[0]] if version == 2 else info[24:] if version == 1 else b""
    return raw.decode("utf-16-le", "ignore").split("\0", 1)[0] or None


def find(paths, since: float, bins=None) -> dict[str, tuple[str, str]]:
    """{path: ($I file, $R file)} for those of the paths that were binned after this moment; the latest one counts."""
    wanted = {os.path.normcase(os.path.normpath(p)): p for p in paths}
    out: dict[str, tuple[float, str, str]] = {}
    for folder in bins if bins is not None else {b for p in {os.path.splitdrive(p)[0]: p for p in paths}.values() for b in _bins(p)}:
        try:
            entries = [e for e in os.scandir(folder) if e.name.startswith("$I") and e.stat().st_mtime >= since - 5]
        except OSError:
            continue
        for e in entries:
            try:
                was = _where_it_was(Path(e.path).read_bytes())
            except OSError:
                continue
            path = wanted.get(os.path.normcase(os.path.normpath(was))) if was else None
            content = os.path.join(folder, "$R" + e.name[2:])
            if path and os.path.exists(content) and (path not in out or out[path][0] < e.stat().st_mtime):
                out[path] = e.stat().st_mtime, e.path, content
    return {p: (i, r) for p, (_, i, r) in out.items()}


def restore(paths, since: float, bins=None) -> list[str]:
    """Puts them back where they were; the ones that came back. A file that is there by now is never overwritten."""
    came = []
    for path, (info, content) in find(paths, since, bins).items():
        try:
            if os.path.exists(path):
                continue
            os.makedirs(os.path.dirname(path), exist_ok=True)
            os.rename(content, path)
            came.append(path)
            os.remove(info)
        except OSError:
            continue
    return came
