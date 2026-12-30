"""Private loopback server for the Mac bundle. No changes to the Windows entry point."""
import os
import socket
import sys
import threading
import time
from pathlib import Path

root = Path(__file__).resolve().parent
sys.path.insert(0, str(root))
os.environ["FILEMIND_ASR"] = str(root / "TinyASR")
os.environ["PATH"] = str(root / "bin") + os.pathsep + os.environ.get("PATH", "")
os.environ["FILEMIND_MAC_MLX"] = "1"


def watch_parent(pid):
    while os.getppid() == pid:
        time.sleep(2)
    os._exit(0)


if __name__ == "__main__":
    import multiprocessing
    multiprocessing.freeze_support()
    if "FILEMIND_PARENT" in os.environ:
        threading.Thread(target=watch_parent, args=(int(os.environ["FILEMIND_PARENT"]),), daemon=True).start()
    import uvicorn
    from app.main import app

    port = int(sys.argv[sys.argv.index("--port") + 1]) if "--port" in sys.argv else 0
    if not port and not os.environ.get("FILEMIND_TOKEN"):
        raise SystemExit("A private session is required")
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", port))
        listener.listen()
        if not port:
            print(listener.getsockname()[1], flush=True)
        uvicorn.Server(uvicorn.Config(app, log_level="warning")).run(sockets=[listener])
