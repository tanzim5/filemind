"""Gives memory the engine has finished with back to Windows.

Starting PyTorch and loading the model touches about 1.9 GB that is never looked at again. Windows keeps all of it
assigned to the engine until something else runs short. Letting go of it once leaves well under 100 MB in use; pages
that are needed after all come straight back, so the next search is about 40 ms slower, once."""
import gc
import os
import threading
import time

IDLE_SECONDS = 45.0

_lock = threading.Lock()
_timer: threading.Timer | None = None
_watching = False
_last_used = 0.0


def trim() -> bool:
    gc.collect()
    if os.name != "nt":
        return False
    try:
        import ctypes
        k = ctypes.WinDLL("kernel32")
        k.GetCurrentProcess.restype = ctypes.c_void_p
        k.K32EmptyWorkingSet.argtypes = [ctypes.c_void_p]
        return bool(k.K32EmptyWorkingSet(k.GetCurrentProcess()))
    except (OSError, AttributeError):
        return False


def trim_soon(seconds: float = 8.0) -> None:
    """After a burst of work. Calls close together end in one trim, after the last of them."""
    global _timer
    with _lock:
        if _timer is not None:
            _timer.cancel()
        _timer = threading.Timer(seconds, trim)
        _timer.daemon = True
        _timer.start()


def used() -> None:
    """A request did some work. Once nothing has for a while, what it touched is let go of. Costs one clock reading."""
    global _last_used, _watching
    _last_used = time.monotonic()
    if not _watching:
        _watching = True
        _look_in(IDLE_SECONDS)


def _look_in(seconds: float) -> None:
    t = threading.Timer(seconds, _look)
    t.daemon = True
    t.start()


def _look() -> None:
    global _watching
    left = IDLE_SECONDS - (time.monotonic() - _last_used)
    if left > IDLE_SECONDS * 0.05:
        _look_in(left)
        return
    _watching = False
    trim()
