"""TinyASR v10 C API. Only bundled, pinned models are accepted."""
import ctypes as C
import gzip
import hashlib
import json
import os
from pathlib import Path
import threading
import numpy as np

PACKS = {"en": "en-es-it-pt", "es": "en-es-it-pt", "it": "en-es-it-pt", "pt": "en-es-it-pt", "bn": "bn"}
HASHES = {
    "bn.tzf.gz": "acf676cdf33b97072f83224a5af7af105f1a4d86d7e448b6a4afc5d387cba791",
    "en-es-it-pt.tzf.gz": "7f2dcfcf16abd076769291aff538afa48ae08697c1ec69b90c7b9896f28b2e20",
    "silero_vad.onnx.gz": "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13",
}
_lock = threading.Lock()
_model = None
_timer = None


def _read(folder, name):
    data = (folder / name).read_bytes()
    if hashlib.sha256(data).hexdigest() != HASHES[name]:
        raise ValueError("Unexpected TinyASR model")
    return gzip.decompress(data)


def library():
    return "tinyasr.dll" if os.name == "nt" else "libtinyasr.dylib"


def assets():
    fallback = Path(__file__).resolve().parents[1] / "native" / "FileMind.WinUI" / "TinyASR"
    return Path(os.environ.get("FILEMIND_ASR") or fallback)


class Model:
    def __init__(self, pack):
        folder = assets()
        self.pack = pack
        lib = self.lib = C.CDLL(str(folder / library()))
        ptr, sz, string = C.c_void_p, C.c_size_t, C.c_char_p
        if lib.tinyasr_version() != 10:
            raise ValueError("Unexpected TinyASR ABI")
        for name, result, args in [
            ("load", ptr, [string, sz, string, sz, ptr, sz]),
            ("free", None, [ptr]), ("set_threads", None, [ptr, C.c_uint32]),
            ("file_new", ptr, [ptr, string, C.c_uint32, ptr, sz]),
            ("file_push", None, [ptr, ptr, sz]), ("file_finish", None, [ptr]),
            ("file_next", string, [ptr]), ("file_free", None, [ptr]),
        ]:
            fn = getattr(lib, "tinyasr_" + name)
            fn.argtypes, fn.restype = args, result
        weights = _read(folder, pack + ".tzf.gz")
        vad = _read(folder, "silero_vad.onnx.gz")
        err = C.create_string_buffer(512)
        self.handle = lib.tinyasr_load(weights, len(weights), vad, len(vad), err, len(err))
        if not self.handle:
            raise RuntimeError(err.value)
        lib.tinyasr_set_threads(self.handle, 2)

    def decode(self, audio, lang, beam, timed=False):
        lib = self.lib
        err = C.create_string_buffer(512)
        f = lib.tinyasr_file_new(self.handle, lang.encode(), beam, err, len(err))
        if not f:
            raise RuntimeError(err.value)
        try:
            samples = np.ascontiguousarray(audio, dtype=np.float32)
            lib.tinyasr_file_push(f, samples.ctypes.data, samples.size)
            lib.tinyasr_file_finish(f)
            words = []
            while chunk := lib.tinyasr_file_next(f):
                words.extend(json.loads(chunk))
            if timed:
                return words
            return " ".join(w["text"] for w in words).strip()
        finally:
            lib.tinyasr_file_free(f)


def _drop():
    global _model
    if _model:
        _model.lib.tinyasr_free(_model.handle)
        _model = None


def _expire():
    with _lock:
        if _timer is threading.current_thread():
            _drop()


def read(lang, audio=None, beam=1, timed=False):
    global _model, _timer
    pack = PACKS[lang]
    with _lock:
        if not _model or _model.pack != pack:
            _drop()
            _model = Model(pack)
        if _timer:
            _timer.cancel()
        _timer = threading.Timer(90, _expire)
        _timer.daemon = True
        _timer.start()
        if audio is not None:
            return _model.decode(audio, lang, beam, timed)


class Recogniser:
    def __init__(self, lang="en"):
        self.lang = lang

    def partial(self, audio):
        return read(self.lang, audio)

    def final(self, audio):
        return read(self.lang, audio, 4)
