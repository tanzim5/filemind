"""Fail a release job if its download is missing the files needed to launch.

There is one Windows download: the native app with the engine inside it as engine/.
    python packaging/validate_build.py            # dist/FileMind-Windows.zip
    python packaging/validate_build.py engine     # dist/FileMind-Engine.zip (engine alone)"""

import argparse
from pathlib import Path
from zipfile import ZipFile

# archive, folder inside the zip that holds the engine, files that must be there (relative to the zip root)
EXPECTED = {
    "windows": ("FileMind-Windows.zip", "FileMind/engine/",
                ["FileMind/FileMind.exe", "FileMind/FileMind.dll", "FileMind/TinyASR/tinyasr.dll", "FileMind/TinyASR/LICENSE", "FileMind/TinyASR/Silero-LICENSE.txt", "FileMind/TinyASR/bn.tzf.gz", "FileMind/TinyASR/en-es-it-pt.tzf.gz", "FileMind/TinyASR/silero_vad.onnx.gz", "FileMind/LICENSE", "FileMind/THIRD-PARTY-NOTICES.md"]),
    "engine": ("FileMind-Engine.zip", "FileMind/", []),
}
ENGINE_FILES = ["FileMind.exe", "_internal/runtime.json", "LICENSE", "THIRD-PARTY-NOTICES.md",
                "_internal/ffmpeg/ffmpeg.exe", "_internal/ffmpeg/ffprobe.exe"]


def validate(variant: str, dist: Path) -> None:
    archive, engine, extra = EXPECTED[variant]
    path = dist / archive
    with ZipFile(path) as package:
        names = set(package.namelist())
        if len({n.casefold() for n in names}) != len(package.infolist()):
            raise ValueError(f"{archive}: duplicate Windows paths")
        for name in names:
            if name.lower().startswith((engine.lower() + "runtime/", engine.lower() + "data/", engine.lower() + "models/")) or name.lower().endswith((".part", ".pdb")):
                raise ValueError(f"{archive}: development or runtime data {name}")
            if Path(name).name.lower() in {"settings.json", "index.db", "index.db-wal", "index.db-shm", ".env"} or name.lower().endswith((".pfx", ".p12")):
                raise ValueError(f"{archive}: private file {name}")
        corrupt = package.testzip()
        if corrupt:
            raise ValueError(f"{archive}: corrupt entry {corrupt}")
        required = set(extra) | {engine + f for f in ENGINE_FILES}
        missing = required - names
        if missing:
            raise ValueError(f"{archive}: missing {', '.join(sorted(missing))}")
        if any(package.getinfo(name).file_size == 0 for name in required):
            raise ValueError(f"{archive}: an empty launcher or manifest")
    print(f"Validated {archive}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("variant", nargs="?", default="windows", choices=EXPECTED)
    parser.add_argument("--dist", type=Path, default=Path("dist"))
    args = parser.parse_args()
    validate(args.variant, args.dist)
