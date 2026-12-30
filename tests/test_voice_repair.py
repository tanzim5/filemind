import hashlib
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch, MagicMock
from app import tiny_asr as voice


class RepairTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        for target, value in (("assets", self.folder), ("cache", self.folder / "cache")):
            p = patch.object(voice, target, return_value=value)
            p.start()
            self.addCleanup(p.stop)

    def test_no_download_of_runtime_or_unknown_language(self):
        with patch.object(voice, "_restore") as download:
            self.assertEqual(voice.prepare_language("en", True)["error"], "runtime")
            self.assertEqual(voice.prepare_language("../", True)["error"], "language")
            download.assert_not_called()

    def test_repair_requires_consent_and_retries(self):
        (self.folder / voice.library()).touch()
        with patch.object(voice, "read", side_effect=[ValueError(), ValueError(), None]), patch.object(voice, "_restore") as download:
            self.assertEqual(voice.prepare_language("bn")["error"], "missing")
            download.assert_not_called()
            self.assertTrue(voice.prepare_language("bn", True)["ready"])
            self.assertEqual([c.args[0] for c in download.call_args_list], ["bn.tzf.gz", "silero_vad.onnx.gz"])

    def test_reject_corrupt_download_preserving_previous_copy(self):
        name = "bn.tzf.gz"
        voice.cache().mkdir()
        path = voice.cache() / name
        path.write_bytes(b"prior")
        response = MagicMock()
        response.__enter__.return_value.iter_content.return_value = [b"wrong"]
        with patch("requests.get", return_value=response):
            with self.assertRaises(ValueError):
                voice._restore(name)
            self.assertEqual(path.read_bytes(), b"prior")
            self.assertEqual(list(voice.cache().iterdir()), [path])
            with patch.dict(voice.HASHES, {name: hashlib.sha256(b"wrong").hexdigest()}):
                voice._restore(name)
                self.assertEqual(path.read_bytes(), b"wrong")
