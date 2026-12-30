"""Numbered frame sequences (render_0001.png ... render_1200.png) kept as ONE item in the library instead of thousands.

The index holds a single row for a sequence: kind 'video', `path` = its first frame, `seq_json` = what is needed to find
every frame again. It is searched through a few sample frames and played through a small preview video made on demand."""
import contextlib
import hashlib
import json
import os
import re
import subprocess
import threading
from pathlib import Path

from .db import DATA_DIR

SEQ_EXT = {".png", ".jpg", ".jpeg", ".tif", ".tiff", ".exr", ".dpx", ".tga", ".bmp", ".webp"}
FFMPEG_ONLY = {".exr", ".dpx"}                    # formats PIL cannot read: ffmpeg makes their thumbnails and frames
SURE_FRAMES = 24                                  # this many evenly numbered frames are an animation, whatever they show
MIN_FRAMES = 12                                   # from here on they are one if neighbouring frames also look alike
MIN_DENSITY = 0.8                                 # at least this share of the expected frames between first and last must exist
MAX_STEP = 25                                     # a preview render may skip frames: every 2nd, every 10th, 24 frames down to 10
# Mean difference (0..1) between neighbouring frames, seen as tiny pictures. In a real library (17,000 files) animations sat
# below 0.053 and folders of numbered stills above 0.06. A plain "1, 2, 3" is less of a hint than "0001", so it has to be closer.
LOOK_ALIKE, LOOK_ALIKE_PLAIN = 0.055, 0.035
DEFAULT_FPS = 24.0
PROXY_DIR = DATA_DIR / "proxies"
_mov_lock = threading.Lock()


def mov_preview_path(path: Path, fid: int = 0) -> Path:
    stat = path.stat()
    key = f"{path}:{stat.st_size}:{stat.st_mtime_ns}"
    return PROXY_DIR / (f"mov-{fid}_" + hashlib.sha256(key.encode()).hexdigest()[:24] + ".mp4")


def _trim_mov_previews(current: Path, budget: int = 512 * 1024 * 1024):
    """Limit disk use to the newest previews, always retaining the one being opened."""
    try:
        used = current.stat().st_size
        older = sorted((p.stat().st_mtime_ns, p) for p in PROXY_DIR.glob("mov-*.mp4")
                       if p != current and re.fullmatch(r"mov-(?:[0-9]+_)?[0-9a-f]{24}", p.stem))
        for _, path in reversed(older):
            used += path.stat().st_size
            if used > budget:
                path.unlink(missing_ok=True)
    except OSError:
        pass  # Another player may still have a preview open.


def _codecs(path: Path) -> tuple[tuple, str]:
    """((video codec, pixel format), audio codec) of a movie, as far as FFprobe can tell."""
    video, audio = (None, None), ""
    try:
        run = subprocess.run(["ffprobe", "-v", "error", "-protocol_whitelist", "file", "-show_entries",
                              "stream=codec_type,codec_name,pix_fmt", "-of", "json", str(path)],
                             capture_output=True, text=True, timeout=15, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        for s in json.loads(run.stdout or "{}").get("streams", []):
            if s.get("codec_type") == "video" and video[0] is None:
                video = (s.get("codec_name"), s.get("pix_fmt"))
            elif s.get("codec_type") == "audio" and not audio:
                audio = s.get("codec_name") or ""
    except (OSError, ValueError, subprocess.SubprocessError):
        pass
    return video, audio


def build_mov_preview(path: Path, fid: int = 0) -> Path:
    """Keep QuickTime codecs out of the desktop player. Publish only complete previews."""
    out = mov_preview_path(path, fid)
    if out.is_file():
        return out
    if not _mov_lock.acquire(timeout=10):
        raise RuntimeError("Another preview is still being prepared")
    tmp = out.with_suffix(f".{os.getpid()}.part.mp4")
    try:
        if out.is_file():
            return out
        PROXY_DIR.mkdir(parents=True, exist_ok=True)
        # Most cameras and editors put ordinary H.264 in a .mov: then the picture is copied as it is, in well under a
        # second. Everything else (ProRes, Animation, Motion JPEG...) is converted, using the whole processor because
        # someone is looking at an empty player until it is done.
        video, audio = _codecs(path)
        picture = ["-c:v", "copy"] if video in (("h264", "yuv420p"), ("h264", "yuvj420p")) else [
            "-vf", "scale=w='min(1920,iw)':h='min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p",
            "-c:v", "libx264", "-preset", "superfast", "-crf", "20"]
        subprocess.run([
            "ffmpeg", "-nostdin", "-loglevel", "error", "-y", "-protocol_whitelist", "file",
            "-i", str(path), "-map", "0:v:0", "-map", "0:a:0?", *picture,
            *(["-c:a", "copy"] if audio == "aac" else ["-c:a", "aac", "-ac", "2"]), "-movflags", "+faststart", str(tmp)
        ], timeout=100, check=True, stderr=subprocess.DEVNULL,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        if not tmp.stat().st_size or mov_preview_path(path, fid) != out:
            raise RuntimeError("Incomplete preview")
        tmp.replace(out)
        _trim_mov_previews(out)
        return out
    finally:
        try:
            tmp.unlink(missing_ok=True)
        finally:
            _mov_lock.release()


_NUM = re.compile(r"^(?P<prefix>.*?)(?P<sep>[._\- ]?)(?P<num>\d{1,8})$")
_NOT_SEQUENCES = ("camera", "screenshot", "whatsapp")      # IMG_0001.jpg, Screenshot 0001.png...: photos, not frames
_PAGES = re.compile(r"(?i)(^|[^a-z])(pages?|scans?|slides?|sheets?|panels?|pg)$")      # page-001.jpg: read, not played


def frame_name(info: dict, n: int) -> str:
    num = f"{n:0{info['pad']}d}" if info["pad"] else str(n)
    return f"{info['prefix']}{info['sep']}{num}{info['ext']}"


def pattern(info: dict) -> str:
    return f"{info['prefix']}{info['sep']}{'#' * (info['pad'] or 1)}{info['ext']}"


def detect(filenames) -> list[dict]:
    """Groups of numbered files that look like one animation. Pure: names only, nothing is read from disk."""
    from . import names
    buckets: dict[tuple, dict[int, str]] = {}
    for fn in filenames:
        stem, ext = os.path.splitext(fn)
        if ext.lower() not in SEQ_EXT:
            continue
        m = _NUM.match(stem)
        if not m:
            continue
        buckets.setdefault((m["prefix"], m["sep"], ext), {})[int(m["num"])] = m["num"]
    found = []
    for (prefix, sep, ext), nums in buckets.items():
        if len(nums) < MIN_FRAMES or _PAGES.search(prefix):
            continue
        widths = {len(t) for t in nums.values()}
        padded = any(len(t) > 1 and t.startswith("0") for t in nums.values())
        if padded and len(widths) != 1:
            continue                                   # mixed zero padding: not one numbering
        pad = widths.pop() if len(widths) == 1 else 0  # one width (0001.., or 1000..1200) is kept; 998..1002 is plain numbers
        info = {"prefix": prefix, "sep": sep, "pad": pad, "ext": ext}
        have = sorted(n for n, t in nums.items() if frame_name(info, n) == f"{prefix}{sep}{t}{ext}")
        if len(have) < MIN_FRAMES:
            continue
        first, last = have[0], have[-1]
        step = _step(have)
        if step is None:
            continue
        if names.source_of(frame_name(info, first)) in _NOT_SEQUENCES:
            continue
        gaps = set(range(first, last + 1)) - set(have)
        # A render that skips frames on purpose misses nothing: only every frame of an ordinary one can be "missing".
        info.update(first=first, last=last, count=len(have), missing=sorted(gaps), missing_count=len(gaps) if step == 1 else 0)
        if step > 1:
            info["step"] = step
        # Plain counting (1, 2, 3), skipped frames and short runs are also how unrelated pictures get numbered, so those have to look the part.
        if len(have) < SURE_FRAMES or step > 1 or not pad or pad < 3:
            info["check"] = LOOK_ALIKE if pad >= 3 else LOOK_ALIKE_PLAIN
        found.append(info)
    return found


def _step(have: list[int]) -> float | None:
    """How far apart the frames are: 1 for every frame, 2.4 when 24 frames a second were rendered as 10. None if the numbers
    jump about, which is what a folder of unrelated numbered pictures looks like."""
    span = have[-1] - have[0]
    if len(have) / (span + 1) >= MIN_DENSITY:
        return 1
    jumps = sorted(b - a for a, b in zip(have, have[1:]))
    usual = jumps[len(jumps) // 2]
    if usual < 2 or usual > MAX_STEP:
        return None
    even = [j for j in jumps if abs(j - usual) <= 1]              # 2, 3, 2, 3... is an even step of two and a half
    if len(even) / len(jumps) < 0.9:
        return None
    return round(sum(even) / len(even), 3)


def _look_alike(frames: list[str], limit: float) -> bool:
    """Neighbouring frames of an animation are nearly the same picture. Four places along the way are compared."""
    from PIL import Image
    import numpy as np

    def tiny(path):
        with Image.open(path) as im:
            im.draft("RGB", (128, 128))                            # a JPEG is read at a fraction of its size
            if im.mode in ("RGBA", "LA", "P"):                     # see-through parts keep colours nobody sees
                im = im.convert("RGBA")
                flat = Image.new("RGBA", im.size, (0, 0, 0, 255))
                flat.alpha_composite(im)
                im = flat
            return np.asarray(im.convert("RGB").resize((32, 32), Image.BILINEAR), np.float32) / 255

    last = len(frames) - 2
    spots = sorted({0, last // 3, 2 * last // 3, last})
    away = sorted(float(np.abs(tiny(frames[i]) - tiny(frames[i + 1])).mean()) for i in spots)
    return away[len(away) // 2] <= limit                      # the middle one, so that a single cut doesn't decide


# Numbered pictures that turned out not to be one animation. Finding out means opening eight of them, so it is written down:
# a start of File Mind used to spend five seconds on finding out the same again.
_unlike: set | None = None


def _not_one(info: dict, add: bool = False) -> bool:
    global _unlike
    key = hashlib.sha256(json.dumps([info[k] for k in ("dir", "prefix", "ext", "count", "last")]).encode()).hexdigest()[:20]
    file = DATA_DIR / "not_sequences.txt"
    if _unlike is None:
        try:
            _unlike = set(file.read_text("ascii").split()[-5000:])
        except (OSError, ValueError):
            _unlike = set()
    if add and key not in _unlike:
        _unlike.add(key)
        with contextlib.suppress(OSError), open(file, "a", encoding="ascii") as f:
            f.write(key + "\n")
    return key in _unlike


def frame_paths(info: dict) -> list[str]:
    """Every frame that exists, in order."""
    skip = set(info.get("missing") or [])
    return [os.path.join(info["dir"], frame_name(info, n)) for n in range(info["first"], info["last"] + 1) if n not in skip]


def verify(info: dict, known: bool = False) -> bool:
    """Three sample frames must share one size, or this is a folder of unrelated numbered pictures. Where the numbers alone
    don't settle it the pictures have to look alike too, unless this is a sequence already <known>."""
    frames = frame_paths(info)
    if info["ext"].lower() in FFMPEG_ONLY or len(frames) < 3:
        return True
    try:
        from PIL import Image
        sizes = set()
        for f in (frames[0], frames[len(frames) // 2], frames[-1]):
            with Image.open(f) as im:
                sizes.add(im.size)
        if len(sizes) != 1:
            return False
        if not info.get("check") or known:
            return True
        if _not_one(info):
            return False
        if _look_alike(frames, info["check"]):
            return True
        _not_one(info, add=True)
        return False
    except Exception:
        return False


def same_numbering(a: dict | None, b: dict) -> bool:
    """The same sequence, perhaps with more frames than before."""
    return bool(a) and all(a.get(k) == b.get(k) for k in ("prefix", "sep", "ext", "first"))


def exr_layer(frame: str) -> list[str]:
    """What ffmpeg needs to know to read an EXR. Blender names its layers ("ViewLayer.Combined.R"), and ffmpeg only
    looks for plain R, G and B unless it is told the name. Such a file holds linear light, so it is brightened for a screen."""
    if os.path.splitext(frame)[1].lower() != ".exr":
        return []
    try:
        with open(frame, "rb") as f:
            head = f.read(65536)
        at = head.index(b"channels\0chlist\0") + 16
        size = int.from_bytes(head[at:at + 4], "little")
        chans, at, end = [], at + 4, min(at + 4 + size, len(head))
        while at < end and head[at]:
            stop = head.index(b"\0", at, end)
            chans.append(head[at:stop].decode("utf-8", "replace"))
            at = stop + 17                            # the name, its end, then type, linear and sampling
    except (OSError, ValueError):
        return []
    if "R" in chans:
        return []
    layers = [c[:-2] for c in chans if c.endswith(".R") and c[:-2] + ".G" in chans and c[:-2] + ".B" in chans]
    if not layers:
        return []
    best = next((name for name in layers if name.split(".")[-1] == "Combined"), layers[0])
    return ["-layer", best, "-apply_trc", "iec61966_2_1"]


def to_jpg(frame: str, out: Path, height: int = 448) -> bool:
    """One frame as a small jpg. PIL for ordinary pictures, ffmpeg for EXR and DPX."""
    try:
        if os.path.splitext(frame)[1].lower() in FFMPEG_ONLY:
            subprocess.run(["ffmpeg", "-y", "-loglevel", "error", *exr_layer(frame), "-i", frame, "-frames:v", "1",
                            "-vf", f"scale=-2:{height}", str(out)],
                           capture_output=True, timeout=60)
            return out.exists()
        from PIL import Image
        with Image.open(frame) as im:
            im = im.convert("RGB")
            im.thumbnail((height * 4, height))
            im.save(out, "JPEG", quality=80)
        return True
    except Exception:
        return False


def sample(info: dict, k: int) -> list[str]:
    frames = frame_paths(info)
    if len(frames) <= k:
        return frames
    return [frames[int(len(frames) * (i + 0.5) / k)] for i in range(k)]


def make_thumb(info: dict, out: Path) -> str | None:
    """The middle frame is the thumbnail. Replaces an older one: the frames may have changed."""
    out.unlink(missing_ok=True)
    mid = sample(info, 1)
    if not mid or not to_jpg(mid[0], out, 480):
        return None
    # Only the first layer of a layered render can be read, and it may be empty. Better no tile than a black one.
    if exr_layer(mid[0]) and _black(out) and not any(to_jpg(f, out, 480) and not _black(out) for f in sample(info, 5)):
        out.unlink(missing_ok=True)
        return None
    return out.name


def _black(picture: Path) -> bool:
    from PIL import Image
    with Image.open(picture) as im:
        return im.convert("L").getextrema()[1] < 16


def sample_jpgs(info: dict, k: int, tmp_dir: Path) -> list[str]:
    """Evenly spaced frames as small jpgs in a temp folder, for the model to look at."""
    tmp_dir.mkdir(parents=True, exist_ok=True)
    out = []
    for i, f in enumerate(sample(info, k)):
        dest = tmp_dir / f"{i}.jpg"
        if to_jpg(f, dest):
            out.append(str(dest))
    return out


def load(text: str | None) -> dict | None:
    try:
        return json.loads(text) if text else None
    except ValueError:
        return None


def span(info: dict) -> int:
    """Preview playback holds missing frames until the next available frame."""
    return info["last"] - info["first"] + 1


def brief(info: dict, fps: float | None) -> dict:
    """What the apps need to show a sequence."""
    return {"count": info["count"], "first": info["first"], "last": info["last"], "missing": info.get("missing_count", 0),
            "missing_frames": info.get("missing", [])[:12], "pattern": pattern(info), "fps": fps or DEFAULT_FPS, "dir": info["dir"]}


# ---- the preview video ----
# Bound lock memory even after browsing many distinct renders.
_locks = tuple(threading.Lock() for _ in range(64))


def proxy_path(info: dict, fps: float) -> Path:
    key = f"v2|{info['dir']}|{pattern(info)}|{info['first']}|{info['last']}|{info['count']}|{info.get('stamp', '')}|{fps:.3f}"
    return PROXY_DIR / (hashlib.sha1(key.encode("utf-8", "ignore")).hexdigest()[:16] + ".mp4")


def build_proxy(info: dict, fps: float | None = None) -> Path:
    """A 720p H.264 video of the sequence, made once and reused until the sequence or its speed changes.
    Gaps hold the previous frame, so the timing stays right."""
    fps = fps or DEFAULT_FPS
    out = proxy_path(info, fps)
    if out.exists():
        return out
    lock = _locks[hash(out) % len(_locks)]
    with lock:
        if out.exists():
            return out
        PROXY_DIR.mkdir(parents=True, exist_ok=True)
        listing = out.with_suffix(".txt")
        skip = set(info.get("missing") or [])
        have = [n for n in range(info["first"], info["last"] + 1) if n not in skip]
        lines = ["ffconcat version 1.0"]
        for i, n in enumerate(have):
            nxt = have[i + 1] if i + 1 < len(have) else n + 1
            path = os.path.join(info["dir"], frame_name(info, n)).replace("\\", "/").replace("'", "'\\''")
            lines += [f"file '{path}'", f"option framerate {fps:g}", f"duration {(nxt - n) / fps:.9f}"]
        listing.write_text("\n".join(lines), encoding="utf-8")
        tmp = out.with_suffix(".part.mp4")
        try:
            run = subprocess.run(
                ["ffmpeg", "-y", "-loglevel", "error", *exr_layer(os.path.join(info["dir"], frame_name(info, have[0]))),
                 "-f", "concat", "-safe", "0", "-i", str(listing),
                 "-vf", "scale=-2:'min(720,ih)':flags=bicubic,format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", "23",
                 "-r", f"{fps:g}", "-movflags", "+faststart", str(tmp)],
                capture_output=True, text=True, timeout=1800)
            if run.returncode != 0 or not tmp.exists():
                raise RuntimeError((run.stderr or "ffmpeg failed")[-300:])
            tmp.replace(out)
        finally:
            listing.unlink(missing_ok=True)
            tmp.unlink(missing_ok=True)
    return out
