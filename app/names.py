"""Works out where a file came from (Midjourney, ChatGPT, Higgsfield...) purely from its file name,
and builds generic 'name pattern' signatures for everything else."""
import re
from functools import lru_cache

UUID = r"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}"
_UUID_RE = re.compile(UUID)

# (key, label, colour, test(lowercased name) -> bool)  — first match wins, so order matters.
def _mj(n: str) -> bool:
    if re.search(r"(--ar\b|--v\b|--chaos|--stylize|--raw\b|--profile|mj\.run|midjourney)", n):
        return True
    m = _UUID_RE.search(n)
    if m and not n.startswith(("hf_", "temp_", "comfyui")):
        head = n[:m.start()]
        return head.count("_") >= 3 and re.match(r"^[a-z0-9]+_", head) is not None   # user_prompt_words_<uuid>_<n>
    return False


RULES = [
    ("huggingface", "Hugging Face", "#e9a800", lambda n: n.startswith(("huggingface", "hugging_face", "hugging-face"))),
    ("chatgpt", "ChatGPT", "#10a37f", lambda n: n.startswith("chatgpt image") or n.startswith("chatgpt")),
    ("nanobanana", "Nano Banana / Gemini", "#f2b705", lambda n: bool(re.search(r"nano[ _-]?banana|gemini_generated|^gemini", n))),
    ("flow", "Google Flow / Veo", "#4285f4", lambda n: bool(re.match(r"^(flow|whisk|veo)[ _\-]", n)) or "google flow" in n),
    ("higgsfield", "Higgsfield", "#e5484d", lambda n: n.startswith(("hf_", "higgsfield"))),
    ("dreamina", "Dreamina", "#00b4d8", lambda n: n.startswith("dreamina")),
    ("seedance", "Seedance", "#ff7a45", lambda n: n.startswith("seedance") or "seedance" in n[:20]),
    ("comfyui", "ComfyUI", "#46a876", lambda n: n.startswith("comfyui")),
    ("krea", "Krea", "#222222", lambda n: bool(re.search(r"(^|[_\-])krea", n))),
    ("openart", "OpenArt", "#c026d3", lambda n: n.startswith("openart")),
    ("elevenlabs", "ElevenLabs", "#111827", lambda n: n.startswith("elevenlabs")),
    ("kling", "Kling", "#0ea5e9", lambda n: n.startswith("kling")),
    ("runway", "Runway", "#8b8b95", lambda n: n.startswith("runway")),
    ("sora", "Sora", "#334155", lambda n: n.startswith("sora")),
    ("hailuo", "Hailuo / MiniMax", "#f43f5e", lambda n: bool(re.match(r"^(hailuo|minimax)", n))),
    ("luma", "Luma", "#7c3aed", lambda n: n.startswith("luma")),
    ("firefly", "Firefly", "#ef4444", lambda n: n.startswith("firefly")),
    ("leonardo", "Leonardo", "#a16207", lambda n: n.startswith("leonardo")),
    ("ideogram", "Ideogram", "#0891b2", lambda n: n.startswith("ideogram")),
    ("whatsapp", "WhatsApp", "#25d366", lambda n: n.startswith("whatsapp") or bool(re.match(r"^(img|vid|aud|ptt)-\d{8}-wa", n))),
    ("midjourney", "Midjourney", "#6d5bd0", _mj),
    ("screenshot", "Screenshots", "#64748b", lambda n: bool(re.match(r"^(screenshot|screen shot|snip|capture)", n))),
    ("camera", "Camera & phone", "#78716c", lambda n: bool(re.match(r"^(img_|dsc|dscf|dji_|pxl_|mvimg|vid_|mov_|gopr|p\d{7}|_dsc)", n))),
    ("creation", "creation_… exports", "#db2777", lambda n: bool(re.match(r"^creation_\d+", n))),
]
# Where a file sits says a lot too: a Screenshots folder, a mail attachment cache, Downloads, a phone's DCIM folder.
# (folder fragment, key); the file name rules above win when they know the source.
ORIGINS = [
    ("/screenshots/", "screenshot"), ("/screenshot/", "screenshot"), ("/screen captures/", "screenshot"), ("/snipping tool/", "screenshot"),
    ("/screen recordings/", "screenrec"), ("/captures/", "screenrec"),
    ("/higgsfield/", "higgsfield"), ("/whatsapp/", "whatsapp"), ("/dcim/", "camera"), ("/camera roll/", "camera"),
    ("/content.outlook/", "attachments"), ("/inetcache/", "attachments"), ("/attachments/", "attachments"), ("/attachment/", "attachments"),
    ("/telegram desktop/", "attachments"), ("/discord/", "attachments"), ("/downloads/", "downloads"),
]
EXTRA = {"screenrec": ("Screen recordings", "#64748b"), "attachments": ("Attachments", "#0284c7"), "downloads": ("Downloads", "#0d9488")}
LABEL = {k: (l, c) for k, l, c, _ in RULES}
LABEL.update(EXTRA)

# Sizes of a whole screen. A PNG of exactly this size that nothing else claims is almost surely a screen capture.
SCREEN_SIZES = {(1920, 1080), (2560, 1440), (3840, 2160), (1366, 768), (1440, 900), (1536, 864), (1680, 1050), (1920, 1200),
                (2560, 1600), (2880, 1800), (3024, 1964), (3456, 2234), (1280, 720), (1600, 900), (2048, 1152), (2256, 1504),
                (3440, 1440), (5120, 1440), (2736, 1824), (1280, 800), (1024, 768)}


@lru_cache(maxsize=65536)
def source_of(name: str, path: str = "", width=None, height=None):
    """Where a file came from: its file name first, then the folder it sits in, then (for PNG pictures) its exact screen size."""
    n = name.lower()
    for key, _, _, test in RULES:
        try:
            if test(n):
                return key
        except Exception:
            continue
    if path:
        p = "/" + path.lower().replace("\\", "/").strip("/") + "/"
        for fragment, key in ORIGINS:
            if fragment in p:
                return key
    if width and height and n.endswith(".png") and (width, height) in SCREEN_SIZES:
        return "screenshot"
    return None


def source_of_row(r):
    """source_of for a database row, using whatever of path / width / height the query selected."""
    keys = r.keys()
    return source_of(r["name"], r["path"] if "path" in keys else "",
                     r["width"] if "width" in keys else None, r["height"] if "height" in keys else None)


_MONTHS = {m: i for i, m in enumerate("jan feb mar apr may jun jul aug sep oct nov dec".split(), 1)}


def _words(s: str) -> str:
    s = re.sub(r"https?s?\.?mj\.run\S*?(?=_|$)", " ", s)          # midjourney image-prompt URLs
    s = re.sub(r"--\w+(_[\w.:]+)?", " ", s)                         # --ar 16:9, --chaos 20 ...
    s = s.replace("_", " ").replace("…", " ").replace("....", " ")
    s = re.sub(r"\s+", " ", s).strip(" .-")
    return s


def parse(name: str) -> dict:
    """What the file name tells us: source tool, prompt text, creation date, author handle."""
    stem = re.sub(r"\.[^.]+$", "", name)
    n = stem.lower()
    src = source_of(name)
    out = {"source": src, "prompt": None, "date": None, "author": None}
    try:
        if src == "midjourney":
            m = _UUID_RE.search(n)
            head = stem[:m.start()] if m else stem
            parts = head.strip("_").split("_", 1)
            if len(parts) == 2 and re.match(r"^[A-Za-z0-9]+$", parts[0]):
                out["author"], head = parts[0], parts[1]
            out["prompt"] = _words(head)
        elif src == "dreamina":
            m = re.match(r"dreamina-(\d{4}-\d{2}-\d{2})-\d+-(.*)", stem, re.I)
            if m:
                out["date"], out["prompt"] = m.group(1), _words(re.sub(r"\s{2,}.*$", "", m.group(2)))
        elif src == "seedance":
            m = re.search(r"\s-\s(.*)", stem)
            out["prompt"] = _words(m.group(1)) if m else None
        elif src == "chatgpt":
            m = re.search(r"(\w{3})\w* (\d{1,2}), (\d{4}), (\d{2})_(\d{2})", stem)
            if m and m.group(1).lower() in _MONTHS:
                out["date"] = f"{m.group(3)}-{_MONTHS[m.group(1).lower()]:02d}-{int(m.group(2)):02d} {m.group(4)}:{m.group(5)}"
        elif src == "higgsfield":                                   # downloads are named hf_<date>_<time>_<id>
            m = re.match(r"hf_(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})", n)
            if m:
                out["date"] = f"{m.group(1)}-{m.group(2)}-{m.group(3)} {m.group(4)}:{m.group(5)}"
        elif src == "whatsapp":
            m = re.search(r"(\d{4}-\d{2}-\d{2})", stem)
            out["date"] = m.group(1) if m else None
        elif src is None:                                           # long descriptive names read like prompts
            w = _words(_UUID_RE.sub("", stem))
            if len(w.split()) >= 6:
                out["prompt"] = w
        if out["prompt"] and len(out["prompt"]) < 8:
            out["prompt"] = None
    except Exception as e:
        print(f"File Mind: could not read the prompt details: {e}", flush=True)
    return out


def signature(name: str) -> str:
    """A loose shape of the file name: digits, ids and copy-numbers are blanked out, first words kept."""
    s = re.sub(r"\.[^.]+$", "", name.lower())
    s = _UUID_RE.sub("{id}", s)
    s = re.sub(r"[0-9a-f]{12,}", "{id}", s)
    s = re.sub(r"\(\d+\)", " ", s)
    s = re.sub(r"\d+", "#", s)
    toks = [t for t in re.split(r"[\s_\-\.,]+", s) if t]
    return " ".join(toks[:3]) if toks else "(unnamed)"
