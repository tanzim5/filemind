"""The words a picture was made from. ComfyUI, Midjourney, Automatic1111 and others write them inside the picture file, where
nothing shows them. They are read once (only the start of the file, never the pixels) and kept in the library, so they can be
seen, copied and searched."""
import json
import re
import struct
import zlib
from pathlib import Path

from . import db

EXTS = {".png", ".jpg", ".jpeg", ".webp"}
_BIGGEST = 8 * 1024 * 1024          # a longer text field than this is not a prompt
_LONGEST = 6000


def _png_texts(f) -> dict[str, str]:
    out = {}
    while len(head := f.read(8)) == 8:
        size, kind = struct.unpack(">I4s", head)
        if kind in (b"tEXt", b"iTXt", b"zTXt") and size <= _BIGGEST:
            raw = f.read(size)
            f.seek(4, 1)
            key, _, rest = raw.partition(b"\0")
            key = key.decode("latin-1")
            if key not in ("prompt", "parameters", "Description", "Comment", "invokeai_metadata", "sd-metadata", "Software"):
                continue
            try:
                if kind == b"tEXt":                                 # latin-1 by the book; ComfyUI and others write UTF-8
                    try:
                        out[key] = rest.decode("utf-8")
                    except UnicodeDecodeError:
                        out[key] = rest.decode("latin-1")
                elif kind == b"zTXt":
                    out[key] = zlib.decompressobj().decompress(rest[1:], _BIGGEST).decode("latin-1")
                else:
                    packed, rest = rest[0], rest[2:].split(b"\0", 2)[2]
                    out[key] = (zlib.decompressobj().decompress(rest, _BIGGEST) if packed else rest).decode("utf-8", "replace")
            except (zlib.error, IndexError):
                continue
        elif kind == b"IEND":
            break
        else:
            f.seek(size + 4, 1)
    return out


def _exif_comment(path: Path) -> str:
    """Automatic1111 and its relatives put the prompt of a JPEG or WebP into the EXIF comment."""
    from PIL import Image
    with Image.open(path) as im:
        if not im.info.get("exif"):
            return ""
        raw = im.getexif().get_ifd(0x8769).get(0x9286) or b""
    if isinstance(raw, str):
        return raw
    code, text = raw[:8], raw[8:]
    if code.startswith(b"UNICODE"):
        little = text[1:2] == b"\0"
        return text.decode("utf-16-le" if little else "utf-16-be", "replace").strip("\0 ")
    return text.decode("utf-8", "replace").strip("\0 ") if code.startswith(b"ASCII") else ""


# ---- the tools
def _a1111(text: str) -> dict | None:
    """prompt / "Negative prompt: ..." / "Steps: 20, Sampler: ..., Seed: 1, Model: x\""""
    m = re.search(r"\n?(Steps: \d+,.*)$", text, re.S)
    if not m:
        return None
    settings, words = m.group(1), text[:m.start()]
    words, _, negative = words.partition("Negative prompt:")
    found = {k: v.group(1).strip() for k, v in (("model", re.search(r"\bModel: ([^,\n]+)", settings)), ("seed", re.search(r"\bSeed: (\d+)", settings))) if v}
    return {"text": words.strip(), "negative": negative.strip(), "tool": "Stable Diffusion", **found}


def _midjourney(text: str) -> dict | None:
    if not re.search(r"\s--\w+|Job ID: [0-9a-f-]{20,}", text):
        return None
    text = re.sub(r"\s*Job ID: [0-9a-f-]+\s*$", "", text)
    model = re.search(r"--(v|niji)\s+([\d.]+)", text)
    return {"text": text.strip(), "tool": "Midjourney", **({"model": ("Niji " if model[1] == "niji" else "V") + model[2]} if model else {})}


_TEXTS = ("text", "text_g", "t5xxl", "prompt", "positive", "positive_prompt", "string", "value", "clip_l", "text_l", "text_positive")
_LOADERS = ("ckpt_name", "unet_name", "model_name", "diffusion_model")


def _comfy(raw: str) -> dict | None:
    """The graph that made the picture. From each sampler back along "positive" to the box with the words in it."""
    try:
        graph = json.loads(re.sub(r"\bNaN\b", "null", raw))
        nodes = {str(k): v for k, v in graph.items() if isinstance(v, dict) and isinstance(v.get("inputs"), dict)}
    except (ValueError, AttributeError):
        return None

    def words(ref, role, depth=0) -> str:
        """What is written at this end of a wire."""
        if isinstance(ref, str):
            return ref.strip()
        if depth > 12 or not (isinstance(ref, list) and ref) or (node := nodes.get(str(ref[0]))) is None:
            return ""
        inputs = node["inputs"]
        if role in inputs and isinstance(inputs[role], list):          # a box the prompt only passes through (FluxGuidance, ControlNet)
            return words(inputs[role], role, depth + 1)
        if "ZeroOut" in str(node.get("class_type")):
            return ""
        for name in _TEXTS:
            if name in inputs and len(found := words(inputs[name], role, depth + 1)) > 1:
                return found
        for name, value in inputs.items():
            if isinstance(value, list) and (name.startswith(("conditioning", "text", "string", "any", "input", "select")) or name == "guider"):
                if len(found := words(value, role, depth + 1)) > 1:
                    return found
        return ""

    positive, negative, seed = [], [], None
    for node in nodes.values():
        inputs = node["inputs"]
        if "sampler" in str(node.get("class_type")).lower() or "guider" in str(node.get("class_type")).lower():
            for role, into in (("positive", positive), ("negative", negative)):
                if isinstance(inputs.get(role), list) and (found := words(inputs[role], role)) and found not in into:
                    into.append(found)
            if isinstance(inputs.get("conditioning"), list) and (found := words(inputs["conditioning"], "positive")) and found not in positive:
                positive.append(found)
        for name in ("seed", "noise_seed"):
            if seed is None and isinstance(inputs.get(name), int):
                seed = inputs[name]
    if not positive:                                                   # an unusual sampler: the longest text that goes into an encoder
        written = [words(node["inputs"].get(name), "positive") for node in nodes.values() if re.search(r"encode|prompt|conditioning", str(node.get("class_type")), re.I)
                   for name in _TEXTS if name in node["inputs"]]
        positive = sorted({w for w in written if len(w) > 8 and w not in negative}, key=len)[-1:]
    if not positive:
        return None
    out = {"text": max(positive, key=len), "tool": "ComfyUI"}
    if negative and (n := max(negative, key=len)) != out["text"]:
        out["negative"] = n
    for node in nodes.values():
        if "loader" in str(node.get("class_type")).lower() and (m := next((node["inputs"][k] for k in _LOADERS if isinstance(node["inputs"].get(k), str)), None)):
            out["model"] = Path(m.replace("\\", "/")).stem
            break
    if seed is not None:
        out["seed"] = str(seed)
    return out


def _json_fields(raw: str) -> dict | None:
    """InvokeAI and NovelAI write their settings as plain JSON."""
    try:
        d = json.loads(raw)
    except ValueError:
        return None
    if not isinstance(d, dict):
        return None
    text = d.get("positive_prompt") or d.get("prompt")
    if not isinstance(text, str):
        return None
    model = d.get("model")
    model = model.get("name") or model.get("model_name") if isinstance(model, dict) else model
    return {"text": text, "negative": str(d.get("negative_prompt") or d.get("uc") or ""), "model": str(model or ""), "seed": str(d.get("seed") or "")}


def parse(fields: dict[str, str]) -> dict | None:
    found = None
    if "prompt" in fields:
        found = _comfy(fields["prompt"])
    if not found and "parameters" in fields:
        found = _a1111(fields["parameters"]) or _comfy(fields["parameters"])
    if not found and "invokeai_metadata" in fields:
        found = _json_fields(fields["invokeai_metadata"]) and {**_json_fields(fields["invokeai_metadata"]), "tool": "InvokeAI"}
    if not found and fields.get("Software") == "NovelAI" and "Comment" in fields:
        found = _json_fields(fields["Comment"]) and {**_json_fields(fields["Comment"]), "tool": "NovelAI"}
    if not found and "Description" in fields:
        found = _midjourney(fields["Description"])
    if not found or len(found["text"].strip()) < 3:
        return None
    return {k: v[:_LONGEST] for k, v in found.items() if v}


def read(path) -> dict | None:
    """{text, negative, model, seed, tool} of a picture that says how it was made, or None."""
    path = Path(path)
    if path.suffix.lower() not in EXTS:
        return None
    try:
        with open(path, "rb") as f:
            if f.read(8) == b"\x89PNG\r\n\x1a\n":
                return parse(_png_texts(f))
        text = _exif_comment(path)
        return parse({"parameters": text}) if text else None
    except Exception:                      # a damaged, enormous or odd file simply has no prompt; it must never stop the indexing
        return None


def stored(path, kind: str) -> str | None:
    """For the library's prompt column: the JSON, "" for a picture without one, None for what is not a picture."""
    if kind != "image":
        return None
    found = read(path)
    return json.dumps(found, ensure_ascii=False) if found else ""


def load(value) -> dict | None:
    if not value:
        return None
    try:
        return json.loads(value)
    except ValueError:
        return None


# ---- the same prompt, and prompts with these words
_cache: tuple | None = None


def _bag(text: str) -> frozenset:
    return frozenset(re.findall(r"\w{3,}", re.sub(r"\s--\w+(?:\s+[^\s-]\S*)?", " ", text.lower())))


def _all() -> dict[int, frozenset]:
    """{file: the words of its prompt}. Read again when a prompt was added or a file has gone."""
    global _cache
    c = db.conn()
    now = (db.DB_PATH, *c.execute("SELECT count(*), COALESCE(sum(id), 0) FROM files INDEXED BY idx_files_prompt_present "
                                  "WHERE status='done' AND prompt IS NOT NULL AND prompt != ''").fetchone())
    if _cache is None or _cache[0] != now:
        _cache = now, {r[0]: _bag((load(r[1]) or {}).get("text", "")) for r in c.execute(
            "SELECT id, prompt FROM files INDEXED BY idx_files_prompt_present WHERE status='done' AND prompt IS NOT NULL AND prompt != ''")}
    return _cache[1]


def same(fid: int) -> set[int]:
    """Pictures made from this prompt or a small change of it."""
    bags = _all()
    mine = bags.get(fid)
    if not mine:
        return {fid}
    return {i for i, b in bags.items() if len(mine & b) >= 0.8 * len(mine | b)} | {fid}


def matches(words) -> set[int]:
    """Pictures whose prompt has every one of these words."""
    wanted = {w for w in words if len(w) >= 3}
    return {i for i, b in _all().items() if wanted <= b} if wanted else set()


def backfill(wait=lambda: None) -> int:
    """Reads the prompts of pictures that were in the library before prompts were kept."""
    c = db.conn()
    rows = c.execute("SELECT id, path FROM files WHERE kind='image' AND prompt IS NULL AND status='done'").fetchall()
    for i, r in enumerate(rows):
        c.execute("UPDATE files SET prompt=? WHERE id=?", (stored(r["path"], "image"), r["id"]))
        if i % 50 == 49:
            c.commit()
            wait()
    c.commit()
    return len(rows)
