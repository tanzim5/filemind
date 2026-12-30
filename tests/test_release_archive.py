import importlib.util
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location("validate_build", Path(__file__).resolve().parents[1] / "packaging/validate_build.py")
build = importlib.util.module_from_spec(spec)
spec.loader.exec_module(build)


class ReleaseArchiveTests(unittest.TestCase):
    def check(self, *, extra=None, omit=None):
        archive, prefix, files = build.EXPECTED["windows"]
        with TemporaryDirectory() as path:
            with ZipFile(Path(path) / archive, "w") as z:
                for name in files + [prefix + f for f in build.ENGINE_FILES]:
                    if name != omit:
                        z.writestr(name, b"fixture")
                if extra:
                    z.writestr(extra, b"fixture")
            build.validate("windows", Path(path))

    def test_complete_archive(self):
        self.check()

    def test_incomplete_archive(self):
        for name in ("FileMind/TinyASR/bn.tzf.gz", "FileMind/TinyASR/tinyasr.dll", "FileMind/LICENSE", "FileMind/engine/_internal/ffmpeg/ffprobe.exe", "FileMind/FileMind.dll"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "missing"):
                self.check(omit=name)

    def test_unexpected_files(self):
        for name in ("settings.json", "index.db", "cert.pfx", "one.pdb", "engine/runtime/foo.whl", "filemind.EXE"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.check(extra="FileMind/" + name)
