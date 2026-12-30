import os
import tempfile
import threading
import unittest

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

from app import embedder, transcribe  # noqa: E402


class ModelIdleTests(unittest.TestCase):
    def setUp(self):
        self.loads = 0

        def loader():
            self.loads += 1
            return object()
        embedder._loader = loader
        embedder._model = None
        self.addCleanup(self.restore)

    def restore(self):
        embedder._loader = None
        embedder._model = None

    def test_loads_once_and_is_never_unloaded(self):
        a = embedder.get_model()
        self.assertIs(a, embedder.get_model())
        self.assertEqual(self.loads, 1)
        self.assertFalse(hasattr(embedder, "unload_if_idle"))
        self.assertTrue(embedder.loaded())

    def test_concurrent_first_use_loads_once(self):
        threads = [threading.Thread(target=embedder.get_model) for _ in range(8)]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        self.assertEqual(self.loads, 1)

    def test_idle_asr_releases_native_memory(self):
        from app import tiny_asr
        from unittest.mock import Mock, patch
        fake = Mock()
        with patch.object(tiny_asr, "_model", fake), patch.object(tiny_asr, "_timer", threading.current_thread()):
            tiny_asr._expire()
            fake.lib.tinyasr_free.assert_called_once_with(fake.handle)
            self.assertIsNone(tiny_asr._model)


if __name__ == "__main__":
    unittest.main()
