"""Gives memory the engine has finished with back to Windows.

Starting PyTorch and loading the model touches about 1.9 GB that is never looked at again. Windows keeps all of it
assigned to the engine until something else runs short. Letting go of it once leaves well under 100 MB in use; pages
that are needed after all come straight back, but the first click after a pause then waits for them. So after a pause it only
happens on a PC that is short of memory. After the start and after reading files it always happens, once: what a search needs is
fetched back there and then, so nobody waits for it, and the rest is what that work left behind."""
import gc
import os
import threading
import time

IDLE_SECONDS = 45.0
MUCH = 400 << 20              # below this there is nothing worth giving back

_lock = threading.Lock()
_timer: threading.Timer | None = None
_watching = False
_last_used = 0.0


def free() -> tuple[int, int]:
    """(bytes of memory that are free, bytes there are), or (0, 0) when Windows does not say."""
    if os.name != "nt":
        return 0, 0
    import ctypes

    class Status(ctypes.Structure):
        _fields_ = [("size", ctypes.c_ulong), ("load", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in ("all", "free", "a", "b", "c", "d", "e")]
    s = Status(size=ctypes.sizeof(Status))
    return (s.free, s.all) if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(s)) else (0, 0)


def in_use() -> int:
    """Bytes of memory the engine has in use, 0 when Windows does not say."""
    if os.name != "nt":
        return 0
    import ctypes

    class Counters(ctypes.Structure):
        _fields_ = [("size", ctypes.c_ulong), ("faults", ctypes.c_ulong)] + [(n, ctypes.c_size_t) for n in ("peak", "now", "a", "b", "c", "d", "e", "f")]
    k = ctypes.WinDLL("kernel32")
    k.GetCurrentProcess.restype = ctypes.c_void_p
    k.K32GetProcessMemoryInfo.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ulong]
    s = Counters(size=ctypes.sizeof(Counters))
    return s.now if k.K32GetProcessMemoryInfo(k.GetCurrentProcess(), ctypes.byref(s), s.size) else 0


def short() -> bool:
    left, every = free()
    return left < max(4 * 1024 ** 3, every // 5)


def quiet_for() -> float:
    """Seconds since the app last asked for something."""
    return time.monotonic() - _last_used


fetch_back = None               # touches what the next click will need (set by the server)


def after_work(seconds: float = 0) -> None:
    """After the start, and after files were read: in a quiet moment everything is let go of, and what is needed is fetched back."""
    time.sleep(seconds)
    if in_use() < MUCH:
        return
    while quiet_for() < 3:
        time.sleep(0.5)
    if trim(always=True) and fetch_back:
        fetch_back()


def trim(always: bool = False) -> bool:
    if os.name != "nt" or not (always or short()):
        return False
    gc.collect()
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
