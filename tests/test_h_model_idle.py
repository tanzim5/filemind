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

    def test_transcription_model_follows_the_same_rule(self):
        transcribe._model, transcribe._model_used = object(), 100.0
        self.assertFalse(transcribe.unload_if_idle(now=100.0 + transcribe.IDLE_SECONDS - 1))
        self.assertTrue(transcribe.unload_if_idle(now=100.0 + transcribe.IDLE_SECONDS + 1))
        self.assertIsNone(transcribe._model)

    def test_one_small_speech_model(self):
        from app import voice_stream
        self.assertEqual(transcribe.REPO, "Systran/faster-whisper-small")
        self.assertEqual(voice_stream.REPO, transcribe.REPO)
        self.assertTrue(str(voice_stream.MODEL_DIR).endswith("faster-whisper-small"))


if __name__ == "__main__":
    unittest.main()
