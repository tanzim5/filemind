"""How a picture feels in colour, beyond which colours it has: pastel, dark, neon, muted, black and white...

measure(thumb) stores a few shares per picture; fit(table, mood) says from 0 to 1 how much each one is that mood."""
import json

import numpy as np

# word -> mood. Said with or without "colours" after it.
WORDS = {"pastel": "pastel", "neon": "neon", "fluorescent": "neon", "vivid": "vivid", "vibrant": "vivid", "colourful": "vivid", "colorful": "vivid",
         "saturated": "vivid", "muted": "muted", "faded": "muted", "washed out": "muted", "desaturated": "muted", "dark": "dark", "moody": "dark",
         "bright": "bright", "light coloured": "bright", "warm": "warm", "golden light": "warm", "cold": "cool", "cool": "cool",
         "black and white": "bw", "monochrome": "bw", "b&w": "bw", "greyscale": "bw", "grayscale": "bw"}
LABEL = {"pastel": "Pastel", "neon": "Neon", "vivid": "Colourful", "muted": "Muted", "dark": "Dark", "bright": "Bright", "warm": "Warm", "cool": "Cool",
         "bw": "Black and white"}


def _oklch(rgb: np.ndarray):
    """OKLab lightness 0-100, chroma (about 0-130) and hue in degrees for an N x 3 array of 0-255 values."""
    c = rgb.astype(np.float32) / 255
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    lms = np.cbrt(c @ np.array([[0.4122214708, 0.2119034982, 0.0883024619], [0.5363325363, 0.6806995451, 0.2817188376],
                                [0.0514459929, 0.1073969566, 0.6299787005]], np.float32))
    lab = lms @ np.array([[0.2104542553, 1.9779984951, 0.0259040371], [0.7936177850, -2.4285922050, 0.7827717662],
                          [-0.0040720468, 0.4505937099, -0.8086757660]], np.float32)
    return lab[:, 0] * 100, np.hypot(lab[:, 1], lab[:, 2]) * 400, np.degrees(np.arctan2(lab[:, 2], lab[:, 1])) % 360


def measure(thumb_path) -> str:
    from PIL import Image
    with Image.open(thumb_path) as im:
        im.draft("RGB", (96, 96))
        px = np.asarray(im.convert("RGB").resize((48, 48), Image.Resampling.BOX)).reshape(-1, 3)
    L, C, H = _oklch(px)
    share = lambda mask: round(float(mask.mean()), 3)
    hued = C > 12
    return json.dumps({
        "L": round(float(L.mean())), "C": round(float(C.mean())),
        "pastel": share((L > 72) & (C > 8) & (C < 46)), "vivid": share(C > 62), "neon": share((C > 85) & (L > 55)), "dark": share(L < 32),
        "light": share(L > 85), "grey": share(C < 7), "warm": share(hued & ((H < 105) | (H > 345))), "cool": share(hued & (H > 150) & (H < 300))},
        separators=(",", ":"))


PARTS = ("L", "C", "pastel", "vivid", "neon", "dark", "light", "grey", "warm", "cool")


def row(look: str | None) -> list[float]:
    """The stored measures as numbers in the order of PARTS; a picture that was not measured has C = -1."""
    try:
        m = json.loads(look) if look else None
        return [m[k] for k in PARTS] if m else [0, -1] + [0] * (len(PARTS) - 2)
    except (ValueError, KeyError):
        return [0, -1] + [0] * (len(PARTS) - 2)


def _up(x: np.ndarray, lo: float, hi: float) -> np.ndarray:
    return np.clip((x - lo) / (hi - lo), 0, 1)


def fit(table: np.ndarray, mood: str) -> np.ndarray:
    """From 0 to 1, how much each picture (one line of numbers from row()) has this mood."""
    m = dict(zip(PARTS, np.atleast_2d(np.asarray(table, np.float32)).T))
    out = {
        "pastel": lambda: _up(m["pastel"], 0.12, 0.45) * (1 - _up(m["dark"], 0.15, 0.5)) * (1 - 0.7 * _up(m["vivid"], 0.15, 0.5)),
        "neon": lambda: _up(m["neon"], 0.02, 0.15),
        "vivid": lambda: _up(m["C"], 28, 60),
        "muted": lambda: (1 - _up(m["C"], 18, 38)) * _up(m["C"], 3, 8),
        "dark": lambda: _up(m["dark"], 0.3, 0.7) * (1 - _up(m["L"], 35, 55)),
        "bright": lambda: _up(m["L"], 58, 82),
        "warm": lambda: _up(m["warm"] - m["cool"], 0.2, 0.6),
        "cool": lambda: _up(m["cool"] - m["warm"], 0.2, 0.6),
        "bw": lambda: _up(m["grey"], 0.9, 0.985),
    }.get(mood, lambda: np.zeros_like(m["L"]))()
    return np.where(m["C"] < 0, 0, out)
