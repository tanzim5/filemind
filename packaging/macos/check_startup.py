"""Exercise first-run setup without a user's library, credentials or models."""
import json
import os
import secrets
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
from pathlib import Path

base = Path(sys.argv[1]).resolve()
token = secrets.token_hex(32)
with tempfile.TemporaryDirectory() as folder:
    env = dict(os.environ, FILEMIND_TOKEN=token,
               FILEMIND_DATA=folder + "/data", FILEMIND_MODELS=folder + "/models")
    if sys.platform == "darwin":
        env["FILEMIND_PARENT"] = str(os.getpid())
    child = subprocess.Popen([sys.executable, "-I", "-B", str(base / "engine.py")],
                             cwd=folder, stdout=subprocess.PIPE, env=env, text=True)
    try:
        port = int(child.stdout.readline())
        def get(route, key=token):
            req = urllib.request.Request(f"http://127.0.0.1:{port}/api/{route}",
                                         headers={"X-FileMind-Token": key})
            with urllib.request.urlopen(req, timeout=30) as response:
                return json.load(response)

        assert not get("model")["ready"]
        assert get("roots") == []
        assert get("files")["files"] == []
        assert get("status")["running"] is False
        try:
            get("files", "wrong")
        except urllib.error.HTTPError as error:
            assert error.code == 403
        else:
            raise AssertionError("Unexpected access without session token")
        print("Private engine startup and empty library passed")
    finally:
        child.terminate()
        child.wait(timeout=20)
