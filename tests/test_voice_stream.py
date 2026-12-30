import os
os.environ["FILEMIND_TESTING"] = "1"
import tempfile
import unittest

import numpy as np

_tmp = tempfile.mkdtemp()
os.environ.setdefault("FILEMIND_DATA", _tmp)

os.environ["FILEMIND_TESTING"] = "1"

from app import voice_stream  # noqa: E402

SR = voice_stream.SR


def pcm(seconds, loud):
    n = int(seconds * SR)
    wave = (np.sin(np.arange(n) / 20.0) * (12000 if loud else 0)).astype("<i2")
    return wave.tobytes()


def energy_vad(audio):
    """A stand-in for the speech detector: loud stretches are speech."""
    loud = np.abs(audio) > 0.05
    if not loud.any():
        return []
    idx = np.flatnonzero(loud)
    return [{"start": int(idx[0]), "end": int(idx[-1]) + 1}]


class UtteranceTests(unittest.TestCase):
    def test_common_prefix_ignores_case_and_punctuation(self):
        self.assertEqual(voice_stream.common_prefix(["Find", "me", "a"], ["find", "me,", "a", "file"]), 3)
        self.assertEqual(voice_stream.common_prefix([], ["x"]), 0)

    def test_words_become_stable_when_two_readings_agree(self):
        readings = iter(["find me", "find me a file", "find me a file from august"])
        u = voice_stream.Utterance(lambda a: next(readings), energy_vad)
        u.feed(pcm(1.0, True)); u.probe()
        self.assertTrue(u.heard)
        self.assertEqual(u.read_partial(), ("", "find me"))                 # first reading: nothing confirmed yet
        u.feed(pcm(0.5, True)); u.probe()
        self.assertEqual(u.read_partial(), ("find me", "a file"))           # confirmed by the second reading
        u.feed(pcm(0.5, True)); u.probe()
        self.assertEqual(u.read_partial(), ("find me a file", "from august"))

    def test_speech_then_silence_ends_the_utterance(self):
        u = voice_stream.Utterance(lambda a: "hello", energy_vad)
        u.feed(pcm(1.0, True))
        speaking, ended = u.probe()
        self.assertTrue(speaking)
        self.assertFalse(ended)
        u.feed(pcm(1.2, False))
        self.assertFalse(u.probe()[1])
        u.feed(pcm(0.4, False))
        speaking, ended = u.probe()
        self.assertFalse(speaking)
        self.assertTrue(ended)

    def test_long_pause_survives_follow_up(self):
        u = voice_stream.Utterance(lambda a: "cars", energy_vad)
        u.pause_seconds = 3
        u = u.next()
        u.feed(pcm(1, True)); u.probe()
        u.feed(pcm(2.5, False))
        self.assertFalse(u.probe()[1])
        u.feed(pcm(0.6, False))
        self.assertTrue(u.probe()[1])

    def test_silence_alone_gives_up_with_nothing(self):
        u = voice_stream.Utterance(lambda a: "should not be read", energy_vad)
        u.feed(pcm(2.0, False)); u.probe()
        self.assertFalse(u.gave_up())
        u.feed(pcm(5.0, False)); u.probe()
        self.assertTrue(u.gave_up())
        self.assertEqual(u.final_text(), "")

    def test_the_final_reading_wins_and_a_failure_falls_back_to_the_live_words(self):
        u = voice_stream.Utterance(lambda a: "fine me a file", energy_vad, lambda a: "find me a file")
        u.feed(pcm(1.0, True)); u.probe(); u.read_partial()
        self.assertEqual(u.final_text(), "find me a file")

        def boom(a):
            raise RuntimeError("model crashed")
        v = voice_stream.Utterance(lambda a: "fine me a file", energy_vad, boom)
        v.feed(pcm(1.0, True)); v.probe(); v.read_partial()
        self.assertEqual(v.final_text(), "fine me a file")


class ListeningTests(unittest.TestCase):
    def test_nothing_said_is_missed_when_nobody_looked_for_a_while(self):
        """Loading the model or a slow reading used to hide speech older than 1.5 s, and the end of the sentence was cut off."""
        heard = []
        u = voice_stream.Utterance(lambda a: "x", energy_vad, lambda a: heard.append(len(a)) or "all of it")
        u.feed(pcm(0.5, True)); u.probe()
        u.feed(pcm(3.0, True)); u.feed(pcm(2.0, False))          # all of this arrives between two looks
        _, ended = u.probe()
        self.assertTrue(ended)
        self.assertAlmostEqual(u.last_speech / SR, 3.5, delta=0.1)
        self.assertEqual(u.final_text(), "all of it")
        self.assertGreaterEqual(heard[0] / SR, 3.5)

    def test_the_final_reading_is_ready_before_the_pause_is_over(self):
        calls = []
        u = voice_stream.Utterance(lambda a: "red cars", energy_vad, lambda a: calls.append(1) or "red cars")
        u.feed(pcm(1.0, True)); u.probe()
        self.assertFalse(u.pausing())
        u.feed(pcm(0.3, False)); u.probe()
        self.assertTrue(u.pausing())
        u.read_ahead()
        self.assertFalse(u.pausing())                             # once per pause
        u.feed(pcm(0.5, False)); u.probe()
        self.assertEqual((u.final_text(), len(calls)), ("red cars", 1))

    def test_speaking_on_after_a_pause_reads_the_whole_question_again(self):
        texts = iter(["red cars", "red cars at night"])
        u = voice_stream.Utterance(lambda a: "red cars", energy_vad, lambda a: next(texts))
        u.feed(pcm(1.0, True)); u.probe(); u.feed(pcm(0.3, False)); u.probe(); u.read_ahead()
        u.feed(pcm(1.0, True)); u.probe(); u.feed(pcm(0.8, False)); u.probe()
        self.assertTrue(u.pausing())
        self.assertEqual(u.final_text(), "red cars at night")

    def test_a_question_that_stops_on_an_open_word_gets_more_time(self):
        u = voice_stream.Utterance(lambda a: "photos of the", energy_vad, lambda a: "Photos of the.")
        u.feed(pcm(1.0, True)); u.probe(); u.read_partial()
        u.feed(pcm(0.8, False))
        self.assertFalse(u.probe()[1])
        u.read_ahead()
        self.assertFalse(u.probe()[1])
        u.feed(pcm(0.8, False))
        self.assertFalse(u.probe()[1])
        u.feed(pcm(0.7, False))
        self.assertTrue(u.probe()[1])

    def test_live_words_do_not_flicker_or_make_things_up(self):
        self.assertEqual(voice_stream.tidy("Show me sun..."), "Show me sun")
        self.assertEqual(voice_stream.tidy("F-"), "F")
        self.assertEqual(voice_stream.tidy("a 4K photo?"), "a 4K photo?")
        u = voice_stream.Utterance(lambda a: "only the verdict for this video is to be continued", energy_vad)
        u.feed(pcm(0.5, True)); u.probe()
        self.assertIsNone(u.read_partial())

    def test_a_long_question_never_grows_past_its_buffer(self):
        u = voice_stream.Utterance(lambda a: "x", energy_vad)
        for _ in range(40):
            u.feed(pcm(1.0, True))
        self.assertEqual(len(u.buf), voice_stream.BUFFER_CAP)


class EndpointTests(unittest.TestCase):
    def test_silence_and_speech(self):
        self.assertFalse(voice_stream.speech_segments(np.zeros(SR)))
        self.assertTrue(voice_stream.speech_segments(np.full(SR, 0.1)))


class SocketTests(unittest.TestCase):
    def setUp(self):
        from fastapi.testclient import TestClient
        from app import main
        self.main = main
        main._TOKEN = "secret"
        self.client = TestClient(main.app)
        self.addCleanup(setattr, main, "_TOKEN", "")

    def test_no_token_or_an_origin_is_refused(self):
        from starlette.websockets import WebSocketDisconnect
        with self.assertRaises(WebSocketDisconnect):
            with self.client.websocket_connect("/api/voice/stream"):
                pass
        with self.assertRaises(WebSocketDisconnect):
            with self.client.websocket_connect("/api/voice/stream?fm_token=secret", headers={"origin": "http://evil.example"}):
                pass

    def test_a_missing_model_is_reported_not_crashed(self):
        orig = voice_stream.ready_partial
        voice_stream.ready_partial = lambda: False
        self.addCleanup(setattr, voice_stream, "ready_partial", orig)
        with self.client.websocket_connect("/api/voice/stream?fm_token=secret") as ws:
            msg = ws.receive_json()
        self.assertEqual((msg["type"], msg["code"]), ("error", "model_missing"))


class FakeSocket:
    def __init__(self, incoming):
        self.incoming, self.sent = list(incoming), []

    async def receive(self):
        import asyncio
        while not self.incoming:
            await asyncio.sleep(0.01)
        item = self.incoming.pop(0)
        if isinstance(item, (int, float)):
            await asyncio.sleep(item)
            return await self.receive()
        return item

    async def send_json(self, data):
        self.sent.append(data)


class SessionFlowTests(unittest.IsolatedAsyncioTestCase):
    async def test_a_spoken_question_goes_in_and_a_final_text_with_filters_comes_out(self):
        import json
        from app.understand import understand
        orig = voice_stream.ready_partial
        voice_stream.ready_partial = lambda: True
        self.addCleanup(setattr, voice_stream, "ready_partial", orig)

        class Fake:
            language = None
            def partial(self, audio): return "find me red photos"
            def final(self, audio): return "find me red photos from yesterday"

        ws = FakeSocket([{"type": "websocket.receive", "text": json.dumps({"type": "start", "now": 1795000000, "utc_offset_min": 0, "day_first": True})},
                         {"type": "websocket.receive", "bytes": pcm(1.2, True)}, 0.5,
                         {"type": "websocket.receive", "bytes": pcm(1.7, False)}])
        await voice_stream.run(ws, lambda text, ctx: understand(text, **ctx), make_recogniser=Fake, vad_fn=energy_vad)
        kinds = [m["type"] for m in ws.sent]
        self.assertIn("speech", kinds)
        self.assertIn("partial", kinds)
        final = ws.sent[-1]
        self.assertEqual(final["type"], "final")
        self.assertEqual(final["text"], "find me red photos from yesterday")
        self.assertEqual(final["understood"]["color"], "red")
        self.assertEqual(final["understood"]["kinds"], ["image"])
        self.assertIn("after", final["understood"]["filters"])

    async def session(self, incoming, recogniser, **kw):
        orig = voice_stream.ready_partial
        voice_stream.ready_partial = lambda: True
        self.addCleanup(setattr, voice_stream, "ready_partial", orig)
        ws = FakeSocket(incoming)
        await voice_stream.run(ws, lambda text, ctx: {"text": text}, make_recogniser=recogniser, vad_fn=energy_vad, **kw)
        return ws.sent

    async def test_immediate_stop_keeps_first_words_without_download(self):
        class Fake:
            def partial(self, audio):
                return "full" if len(audio) > 2 * SR else "truncated"
            final = partial

        sent = await self.session([{"bytes": pcm(3, True)}, {"text": '{"type":"stop"}'}],
                                  Fake, require_model=False)
        self.assertEqual(sent[-1]["text"], "full")

    async def test_a_slow_reader_never_makes_the_listener_deaf(self):
        import time

        class Slow:
            language = None
            def partial(self, audio): time.sleep(0.6); return "one"
            def final(self, audio): return f"{len(audio) / SR:.0f} seconds"

        sent = await self.session([{"bytes": pcm(0.6, True)}, 0.15, {"bytes": pcm(3.0, True)}, 0.05, {"bytes": pcm(2.0, False)}], Slow)
        self.assertEqual(sent[-1]["text"], "4 seconds")
        self.assertFalse(voice_stream._active)

    async def thoughts(self, said, incoming, **start):
        """Runs a session. How loud a voice is says which of the sentences it speaks."""
        import json
        from app.understand import understand
        orig = voice_stream.ready_partial, voice_stream.THINKING
        voice_stream.ready_partial, voice_stream.THINKING = (lambda: True), 3.0
        self.addCleanup(lambda: (setattr(voice_stream, "ready_partial", orig[0]), setattr(voice_stream, "THINKING", orig[1])))

        class Fake:
            language = None
            def partial(self, audio): return said[round(float(np.abs(audio).max()) * 32768 / 4000) - 2]
            final = partial

        ws = FakeSocket([{"text": json.dumps({"type": "start", "now": 1795000000, "utc_offset_min": 0, "day_first": True, **start})}, *incoming])
        await voice_stream.run(ws, lambda text, ctx: understand(text, **{k: ctx[k] for k in ("now", "utc_offset_min", "day_first")}), make_recogniser=Fake, vad_fn=energy_vad)
        return [m for m in ws.sent if m["type"] == "final"]

    @staticmethod
    def spoken(n):
        voice = (np.sin(np.arange(SR) / 20.0) * (8000 + 4000 * n)).astype("<i2").tobytes()
        return [{"bytes": voice}, 0.25, {"bytes": pcm(1.7, False)}, 0.4]

    async def test_a_pause_is_only_a_pause(self):
        finals = await self.thoughts(["a red car", "it was last week"], [*self.spoken(0), *self.spoken(1), {"bytes": pcm(3.0, False)}], keep=True)
        self.assertEqual([(m["text"], m.get("more", False)) for m in finals], [("a red car", True), ("it was last week", True), ("", False)])
        self.assertIn("after", {**finals[1]["understood"]["filters"], **finals[1]["understood"]["soft"]})
        self.assertFalse(voice_stream._active)

    async def test_without_keep_one_question_is_all(self):
        finals = await self.thoughts(["a red car", "it was last week"], [*self.spoken(0), *self.spoken(1)])
        self.assertEqual([(m["text"], m.get("more", False)) for m in finals], [("a red car", False)])

    async def test_half_a_sentence_waits_for_the_rest(self):
        finals = await self.thoughts(["I was working on a", "red car"], [*self.spoken(0), {"bytes": pcm(1.2, False)}, 0.4, *self.spoken(1), {"bytes": pcm(3.0, False)}], keep=True)
        self.assertEqual(finals[0]["text"], "I was working on a red car")
        self.assertEqual(finals[0]["understood"]["text"], "a car")

    async def test_thats_it_ends_it(self):
        finals = await self.thoughts(["a red car", "that's it"], [*self.spoken(0), *self.spoken(1)], keep=True)
        self.assertEqual((finals[-1]["understood"]["command"], finals[-1].get("more", False)), ("done", False))

    async def test_the_search_is_prepared_during_the_pause_and_cancel_sends_nothing_more(self):
        import threading
        ready, got = threading.Event(), []

        class Fast:
            language = None
            def partial(self, audio): return "red cars"
            def final(self, audio): return "red cars"

        sent = await self.session([{"bytes": pcm(1.0, True)}, 0.2, {"bytes": pcm(0.3, False)}, 0.3, {"bytes": pcm(1.4, False)}], Fast,
                                  prepare_fn=lambda text, ctx: (got.append(text), ready.set()))
        self.assertTrue(ready.wait(1))
        self.assertEqual((got, sent[-1]["type"]), (["red cars"], "final"))
        sent = await self.session([{"bytes": pcm(1.0, True)}, 0.2, {"text": '{"type":"cancel"}'}], Fast)
        self.assertNotIn("final", [m["type"] for m in sent])

    async def test_a_reader_that_breaks_is_reported_and_frees_the_microphone(self):
        class Broken:
            language = None
            def partial(self, audio): raise RuntimeError("no model")
            def final(self, audio): raise RuntimeError("no model")

        sent = await self.session([{"bytes": pcm(1.0, True)}], Broken)
        self.assertEqual((sent[-1]["type"], sent[-1]["code"]), ("error", "internal"))
        self.assertFalse(voice_stream._active)


if __name__ == "__main__":
    unittest.main()
