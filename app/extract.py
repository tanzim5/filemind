"""File classification, text extraction and thumbnails."""
import hashlib
import os
import subprocess
import threading
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from PIL import Image

from .db import DATA_DIR

# For programs that do background work (ffmpeg while files are read or converted): whatever a person is doing comes first.
QUIET = getattr(subprocess, "CREATE_NO_WINDOW", 0) | getattr(subprocess, "BELOW_NORMAL_PRIORITY_CLASS", 0)

THUMB_DIR = DATA_DIR / "thumbs"
THUMB_DIR.mkdir(exist_ok=True)
TMP_DIR = DATA_DIR / "tmp"
TMP_DIR.mkdir(exist_ok=True)

IMAGE = {".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff"}
VIDEO = {".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".wmv", ".flv"}
AUDIO = {".mp3", ".wav", ".m4a", ".flac", ".ogg", ".aac", ".opus", ".wma"}
CODE = {".py", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".json", ".yaml", ".yml",
        ".toml", ".sql", ".sh", ".bat", ".ps1", ".c", ".cpp", ".h", ".cs", ".java",
        ".go", ".rs", ".php", ".rb", ".xml", ".ini", ".cfg", ".ipynb"}
TEXT = {".txt", ".csv", ".log", ".rtf", ".srt", ".vtt", ".tsv"}
DOC = {".pdf", ".docx"}

MAX_TEXT_CHARS = 6000          # ~1.5k tokens, well inside the 8k window
VIDEO_FRAMES = int(os.environ.get("FILEMIND_VIDEO_FRAMES") or 8)               # frames sampled per video
AUDIO_SECONDS = 120            # audio clip length embedded


def kind_of(ext: str) -> str:
    ext = ext.lower()
    if ext in IMAGE:
        return "image"
    if ext in VIDEO:
        return "video"
    if ext in AUDIO:
        return "audio"
    if ext in CODE:
        return "code"
    if ext in TEXT:
        return "text"
    if ext in DOC:
        return "doc"
    return "other"


def extract_text(path: Path, kind: str) -> str:
    """Returns a snippet of readable text, or '' if none."""
    ext = path.suffix.lower()
    try:
        if ext == ".pdf":
            import pypdfium2 as pdfium
            parts, total = [], 0
            doc = pdfium.PdfDocument(path)
            try:
                for number, page in enumerate(doc):
                    textpage = page.get_textpage()
                    t = textpage.get_text_bounded()
                    textpage.close()
                    page.close()
                    parts.append(t)
                    total += len(t)
                    if total >= MAX_TEXT_CHARS or number >= 6:
                        break
            finally:
                doc.close()
            return " ".join("".join(parts).split())[:MAX_TEXT_CHARS]
        if ext == ".docx":
            import docx
            d = docx.Document(str(path))
            text = "\n".join(p.text for p in d.paragraphs)
            return " ".join(text.split())[:MAX_TEXT_CHARS]
        if kind in ("text", "code"):
            with open(path, "r", encoding="utf-8", errors="ignore") as f:
                return f.read(MAX_TEXT_CHARS * 2)[:MAX_TEXT_CHARS]
    except Exception:
        return ""
    return ""


def _thumb_path(path: Path) -> Path:
    h = hashlib.sha1((str(path) + "|480").encode("utf-8", "ignore")).hexdigest()
    return THUMB_DIR / f"{h}.jpg"


def thumb_size(name: str | None) -> tuple[int, int] | None:
    """The pixel size of a preview we made. Stored on the file row, so the gallery never opens it to measure."""
    if not name:
        return None
    try:
        with Image.open(THUMB_DIR / name) as im:
            return im.size
    except Exception:
        return None


MODEL_SIDE = 1600                 # the model never sees a picture larger than this
_decoded = threading.local()


def decode(im: Image.Image, side: int = MODEL_SIDE) -> Image.Image:
    """The first frame as RGB, no larger than `side`. Big JPEGs are decoded at a fraction of their size, which skips
    most of the work."""
    im.seek(0)
    im.draft("RGB", (side, side))
    im = im.convert("RGB")
    if max(im.size) > side:
        im.thumbnail((side, side))
    return im


def take_decoded(path: str) -> Image.Image | None:
    """The picture make_thumb(keep=True) just decoded on this thread, once."""
    kept, _decoded.last = getattr(_decoded, "last", None), None
    return kept[1] if kept and kept[0] == path else None


def make_thumb(path: Path, kind: str, keep: bool = False) -> str | None:
    """Makes the gallery preview. With `keep`, a picture stays decoded for the model, which asks for it next."""
    out = _thumb_path(path)
    if out.exists():
        return out.name
    try:
        if kind == "image":
            with Image.open(path) as source:
                im = decode(source)
            if keep:
                _decoded.last = (str(path), im)
                im = im.copy()
            im.thumbnail((480, 480))
            im.save(out, "JPEG", quality=80)
            return out.name
        if kind == "video":
            subprocess.run(
                ["ffmpeg", "-y", "-loglevel", "error", "-ss", "1", "-i", str(path),
                 "-frames:v", "1", "-vf", "scale=480:-2", str(out)],
                capture_output=True, timeout=60, creationflags=QUIET)
            if not out.exists():  # clip shorter than 1s
                subprocess.run(
                    ["ffmpeg", "-y", "-loglevel", "error", "-i", str(path),
                     "-frames:v", "1", "-vf", "scale=480:-2", str(out)],
                    capture_output=True, timeout=60, creationflags=QUIET)
            return out.name if out.exists() else None
        if path.suffix.lower() == ".pdf":
            import pypdfium2 as pdfium
            doc = pdfium.PdfDocument(path)
            try:
                page = doc[0]
                zoom = 480 / max(page.get_width(), 1)
                cover = page.render(scale=zoom).to_pil().convert("RGB")
                page.close()
                cover.save(out, quality=82)
            finally:
                doc.close()
            return out.name
        if kind in ("text", "code", "doc"):
            return _text_card(path, kind, out)
    except Exception:
        return None
    return None


def _text_card(path: Path, kind: str, out: Path) -> str | None:
    """A small page-like card showing the start of a text, code or Word file."""
    from PIL import ImageDraw, ImageFont
    if path.suffix.lower() == ".docx":
        import docx
        raw = "\n".join(p.text for p in docx.Document(str(path)).paragraphs)
    else:
        with open(path, "r", encoding="utf-8", errors="ignore") as f:
            raw = f.read(4000)
    lines = [ln.rstrip().replace("	", "    ") for ln in raw.splitlines()]
    while lines and not lines[0].strip():
        lines.pop(0)
    if not any(ln.strip() for ln in lines):
        return None
    dark = kind == "code"
    bg, fg, sub = ((30, 34, 41), (206, 212, 222), (110, 118, 130)) if dark else ((247, 245, 240), (52, 56, 64), (150, 150, 150))
    w, h, pad = 420, 540, 26
    im = Image.new("RGB", (w, h), bg)
    d = ImageDraw.Draw(im)
    mono = kind != "doc" and path.suffix.lower() not in (".md", ".txt", ".rtf")
    try:
        font = ImageFont.truetype("consola.ttf" if mono else "segoeui.ttf", 15 if mono else 16)
    except Exception:
        font = ImageFont.load_default()
    y, step = pad, 21
    for ln in lines:
        if y > h - pad - step:
            break
        if not ln.strip():
            y += step // 2
            continue
        cols = 40 if mono else 46
        for part in (ln[i:i + cols] for i in range(0, min(len(ln), cols), cols)):
            if y > h - pad - step:
                break
            d.text((pad, y), part, font=font, fill=sub if part.lstrip().startswith(("#", "//")) and dark else fg)
            y += step
    im.save(out, "JPEG", quality=85)
    return out.name


def dominant_color(thumb_name: str) -> str | None:
    """Most characteristic colour of a thumbnail as '#rrggbb' (favours vivid colours over big flat blacks/whites)."""
    import colorsys
    try:
        with Image.open(THUMB_DIR / thumb_name) as im:
            im = im.convert("RGB").resize((48, 48))
            q = im.quantize(colors=8, method=Image.Quantize.MEDIANCUT)
            pal = q.getpalette()[:24]
            best, best_score = None, -1.0
            for count, idx in q.getcolors():
                r, g, b = pal[idx * 3:idx * 3 + 3]
                h, l, s = colorsys.rgb_to_hls(r / 255, g / 255, b / 255)
                score = count * (0.35 + s) * (0.6 if l < 0.1 or l > 0.95 else 1.0)
                if score > best_score:
                    best, best_score = (r, g, b), score
            return "#%02x%02x%02x" % best
    except Exception:
        return None


def video_frames(path: Path, n: int = VIDEO_FRAMES, duration: float | None = None) -> list[str]:
    """Evenly sampled frames as jpg paths (temp dir)."""
    h = hashlib.sha1(str(path).encode("utf-8", "ignore")).hexdigest()[:12]
    d = TMP_DIR / h
    d.mkdir(exist_ok=True)
    dur = duration or 0
    if not dur:
        try:
            probe = subprocess.run(
                ["ffprobe", "-v", "error", "-show_entries", "format=duration",
                 "-of", "default=nw=1:nk=1", str(path)],
                capture_output=True, text=True, timeout=30, creationflags=QUIET)
            dur = float(probe.stdout.strip() or 0)
        except Exception:
            dur = 0
    if dur <= 0:
        dur = 1
    # In a long video the samples are far apart, so the nearest stored key frame says as much as the exact one and
    # needs no decoding of everything between the two (seconds for each sample of a 4K film).
    near = ["-noaccurate_seek"] if dur / n >= 15 else []
    def grab(i):                                  # frames are independent, so fetch several at once
        t = dur * (i + 0.5) / n
        f = d / f"{i}.jpg"
        try:
            subprocess.run(
                ["ffmpeg", "-y", "-loglevel", "error", *near, "-ss", f"{t:.2f}", "-i", str(path),
                 "-frames:v", "1", "-vf", "scale=-2:448", str(f)],
                capture_output=True, timeout=60, creationflags=QUIET)
        except Exception as e:
            print(f"File Mind: could not grab a frame from {path.name}: {e}", flush=True)
        return str(f) if f.exists() else None

    with ThreadPoolExecutor(max_workers=min(4, n)) as ex:
        frames = [f for f in ex.map(grab, range(n)) if f]
    return frames


def audio_clip(path: Path, seconds: int = AUDIO_SECONDS) -> str | None:
    """Mono 16 kHz wav of the first N seconds (what the model expects)."""
    h = hashlib.sha1(str(path).encode("utf-8", "ignore")).hexdigest()[:12]
    out = TMP_DIR / f"{h}.wav"
    try:
        subprocess.run(
            ["ffmpeg", "-y", "-loglevel", "error", "-i", str(path), "-t", str(seconds),
             "-ac", "1", "-ar", "16000", str(out)],
            capture_output=True, timeout=120, creationflags=QUIET)
        return str(out) if out.exists() else None
    except Exception:
        return None


def cleanup_tmp(path: Path):
    h = hashlib.sha1(str(path).encode("utf-8", "ignore")).hexdigest()[:12]
    d = TMP_DIR / h
    if d.exists():
        for f in d.iterdir():
            f.unlink(missing_ok=True)
        d.rmdir()
    (TMP_DIR / f"{h}.wav").unlink(missing_ok=True)
