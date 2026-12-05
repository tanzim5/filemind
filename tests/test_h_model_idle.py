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
        embedder._busy = lambda: False
        self.addCleanup(self.restore)

    def restore(self):
        embedder._loader = None
        embedder._model = None

    def test_loads_once_and_stays_while_in_use(self):
        a = embedder.get_model()
        self.assertIs(a, embedder.get_model())
        self.assertEqual(self.loads, 1)
        self.assertFalse(embedder.unload_if_idle(now=embedder._last_used + embedder.IDLE_SECONDS - 1))
        self.assertTrue(embedder.loaded())

    def test_unloads_after_idle_and_reloads_transparently(self):
        embedder.get_model()
        self.assertTrue(embedder.unload_if_idle(now=embedder._last_used + embedder.IDLE_SECONDS + 1))
        self.assertFalse(embedder.loaded())
        self.assertFalse(embedder.unload_if_idle(now=embedder._last_used + 99999))      # nothing left to drop
        embedder.get_model()
        self.assertEqual(self.loads, 2)

    def test_a_running_index_keeps_the_model(self):
        embedder.get_model()
        embedder._busy = lambda: True
        self.assertFalse(embedder.unload_if_idle(now=embedder._last_used + 99999))
        self.assertTrue(embedder.loaded())

    def test_concurrent_first_use_loads_once(self):
        threads = [threading.Thread(target=embedder.get_model) for _ in range(8)]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        self.assertEqual(self.loads, 1)

    def test_transcription_model_follows_the_same_rule(self):
        transcribe._model, transcribe._model_used = object(), 100.0
        self.assertFalse(transcribe.unload_if_idle(now=100.0 + embedder.IDLE_SECONDS - 1))
        self.assertTrue(transcribe.unload_if_idle(now=100.0 + embedder.IDLE_SECONDS + 1))
        self.assertIsNone(transcribe._model)


if __name__ == "__main__":
    unittest.main()
