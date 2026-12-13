import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from app import sequences


@unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "needs ffmpeg and ffprobe")
class MoviePreviewTests(unittest.TestCase):
    def test_budget_protects_current_and_other_files(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sequences, "PROXY_DIR", Path(tmp)):
            current, older, other = [Path(tmp) / name for name in
                                     ("mov-" + "a"*24 + ".mp4", "mov-" + "b"*24 + ".mp4", "sequence.mp4")]
            for path in (current, older, other):
                path.write_bytes(b"clip")
            sequences._trim_mov_previews(current, budget=4)
            self.assertTrue(current.exists())
            self.assertFalse(older.exists())
            self.assertTrue(other.exists())

    def test_preview_is_playable_cached_and_invalidated(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sequences, "PROXY_DIR", Path(tmp)):
            movie = Path(tmp) / "motion jpeg.MOV"
            subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i",
                            "testsrc=size=80x60:duration=0.3", "-c:v", "mjpeg", str(movie)], check=True)
            original = movie.read_bytes()
            preview = sequences.build_mov_preview(movie)
            self.assertEqual(original, movie.read_bytes())
            codec = subprocess.check_output(["ffprobe", "-v", "error", "-show_entries",
                                             "stream=codec_name,pix_fmt", str(preview)])
            self.assertIn(b"codec_name=h264", codec.splitlines())
            # FFprobe may report full-range MJPEG conversions with a j suffix.
            self.assertRegex(codec, rb"(?m)^pix_fmt=yuvj?420p\r?$")
            subprocess.run(["ffmpeg", "-v", "error", "-xerror", "-i", str(preview),
                            "-frames:v", "1", "-f", "null", "-"], check=True)
            with patch.object(subprocess, "run", side_effect=AssertionError("cache miss")):
                self.assertEqual(sequences.build_mov_preview(movie), preview)
            movie.write_bytes(b"broken movie")
            self.assertNotEqual(sequences.mov_preview_path(movie), preview)
            with self.assertRaises(subprocess.CalledProcessError):
                sequences.build_mov_preview(movie)
            self.assertEqual(list(Path(tmp).glob("*.mp4")), [preview])
