"""Live dictation: the app streams microphone audio here, and the words appear while the person is still speaking.

Listening and reading run side by side. The listener looks at the sound every few hundredths of a second, so it always
knows whether someone is speaking, however long a reading takes. The reader re-reads the growing audio as soon as its last
reading is done (the words two readings agree on become "stable", the rest is "tentative"). When the voice pauses, the
careful final reading starts at once; by the time the pause is long enough to be the end of the question, it is ready.
Nothing leaves this PC."""
import asyncio
import copy
import json
import logging
import threading
import time

import numpy as np

from . import transcribe

log = logging.getLogger("filemind.voice")

SR = 16000
LISTEN_EVERY = 0.04            # seconds between looks at the incoming sound
MIN_NEW_AUDIO = 0.12           # seconds of new sound before another reading is worth it
MIN_SPEECH = 0.3               # seconds of voice before the first reading: shorter than this it only guesses
PAUSE = 0.2                    # seconds of quiet after which the final reading starts, in case this was the end
END_SILENCE = 0.7              # seconds of quiet after speech that end the utterance
END_SILENCE_OPEN = 1.4         # the same when the words so far cannot be the end ("photos of the ...")
NO_SPEECH_GIVE_UP = 6.0        # seconds without any speech before giving up
LOUD = 0.012                   # RMS that is certainly a voice, whatever the detector says
MAX_SECONDS = 15.0             # one question is never longer
THINKING = 6.0                 # seconds of quiet in which the next thought may still come, when the app keeps listening
MAX_THOUGHTS = 40              # nobody means to say more than this in one go: a radio in the room, perhaps
BUFFER_CAP = 25 * SR
WINDOW = 15                    # seconds the model looks at. Half its usual 30 is half the work, with not one word different over
                               # 40 test questions; at the length of the sound plus 2 s, one word in fourteen was wrong
LIVE_WINDOW_CPU = 8            # live words without a GPU: a brief wrong word is better than a long wait
PROMPT = "Searching my files: photos, videos, screenshots, songs, 4K, sunset, interview, Midjourney, ChatGPT, Veo, Kling, Runway, Sora."
HOTWORDS = "Midjourney ChatGPT Veo Kling Runway Sora ComfyUI 4K 1080p"
# A question does not end on one of these: the person is looking for the next word.
OPEN_ENDS = frozenset("a an the of in on at from with without and or but for to by like about my me find show that than "
                      "where which who is are was were between before after during near only just some any".split())

REPO, MODEL_DIR = transcribe.REPO, transcribe.MODEL_DIR                                      # one model ("small") for live words and final text
FILES = transcribe.FILES


def common_prefix(a: list[str], b: list[str]) -> int:
    n = 0
    for x, y in zip(a, b):
        if x.lower().strip(".,!?") != y.lower().strip(".,!?"):
            break
        n += 1
    return n


def tidy(text: str) -> str:
    """Live words without the full stop, "..." or "-" a reading puts wherever the sound happens to stop: they only flicker."""
    return " ".join(text.split()).rstrip(" .,\u2026-\u2013\u2014")


class Utterance:
    """One spoken question being heard. The recogniser and the speech detector are passed in, so this is easy to test."""

    def __init__(self, partial_fn, vad_fn, final_fn=None):
        self.partial_fn, self.vad_fn, self.final_fn = partial_fn, vad_fn, final_fn
        self._data = np.zeros(BUFFER_CAP, np.float32)      # filled in place: a growing sentence is never copied
        self._n = 0
        self._probed = 0
        self.heard = False
        self.speech_now = False
        self.first_speech = 0
        self.last_speech = 0
        self._prev: list[str] = []
        self._stable = 0
        self._decoded_upto = 0
        self.stable_text = ""
        self.tentative_text = ""
        self._early: tuple[int, str] | None = None         # (where the speech ended, the final reading up to there)

    @property
    def buf(self) -> np.ndarray:
        return self._data[: self._n]

    @property
    def seconds(self) -> float:
        return self._n / SR

    def feed(self, pcm: bytes):
        chunk = np.frombuffer(pcm[: len(pcm) // 2 * 2], dtype="<i2")[: BUFFER_CAP - self._n]
        if not len(chunk):
            return
        end = self._n + len(chunk)
        np.multiply(chunk, 1 / 32768.0, out=self._data[self._n: end], casting="unsafe")
        self._n = end

    def probe(self) -> tuple[bool, bool]:
        """Listens to everything that came in since the last look (at least 1.5 s): (speaking right now, speech has ended)."""
        n = self._n
        base = max(0, min(n - int(1.5 * SR), self._probed - SR // 2))
        self._probed = n
        window = self._data[base: n]
        segments = self.vad_fn(window) if len(window) >= SR // 4 else []
        if segments:
            seg_start, seg_end = base + int(segments[0]["start"]), min(n, base + int(segments[-1]["end"]))
            if seg_end - seg_start >= 0.15 * SR or self.heard:
                if not self.heard:
                    self.heard, self.first_speech = True, seg_start
                self.last_speech = max(self.last_speech, seg_end)
        now = bool(segments) and (n - (base + int(segments[-1]["end"]))) < 0.3 * SR
        # The detector can miss voices it does not like; sound that is clearly still coming in counts as speaking too.
        tail = self._data[max(0, n - int(0.3 * SR)): n]
        if self.heard and len(tail) >= SR // 5 and float(np.sqrt(np.mean(tail * tail))) > LOUD:
            now = True
            self.last_speech = n
        self.speech_now = now
        return now, self.heard and self.quiet >= self.patience

    @property
    def quiet(self) -> float:
        """Seconds since the last speech."""
        return (self._n - self.last_speech) / SR

    @property
    def patience(self) -> float:
        """How long a pause may be before it is the end: longer when the words so far cannot be a whole question."""
        words = self._early[1].split() if self._read_ahead() else self._prev
        return END_SILENCE_OPEN if words and words[-1].lower().strip(".,!?\u2026") in OPEN_ENDS else END_SILENCE

    patience_to_start = NO_SPEECH_GIVE_UP

    def gave_up(self) -> bool:
        return not self.heard and self.seconds >= self.patience_to_start

    def next(self) -> "Utterance":
        """The thought after this one. Sound that came in after the last word is taken along, so nothing said is lost."""
        after = Utterance(self.partial_fn, self.vad_fn, self.final_fn)
        rest = self.buf[min(self.last_speech + SR // 10, self._n):]
        after._data[: len(rest)] = rest
        after._n = len(rest)
        after.patience_to_start = THINKING
        return after

    def due(self) -> bool:
        """There is something new to read: enough of a voice to begin with, and new speech since the last reading."""
        return (self.heard and self.last_speech - self.first_speech >= MIN_SPEECH * SR
                and self._n - self._decoded_upto >= MIN_NEW_AUDIO * SR and self.last_speech > self._decoded_upto)

    def read_partial(self):
        """Re-reads what was said so far; returns (stable, tentative) or None when nothing changed."""
        self._decoded_upto = self._n
        audio = self.buf[max(0, self.first_speech - SR // 5):]
        words = tidy(self.partial_fn(audio)).split()
        # Nobody says this many words in this little time: the model has started making a sentence up.
        if not words or len(words) > 2 + 5.5 * len(audio) / SR:
            return None
        self._stable = min(max(self._stable, common_prefix(self._prev, words)), len(words))
        self._prev = words
        stable, tentative = " ".join(words[: self._stable]), " ".join(words[self._stable:])
        if (stable, tentative) == (self.stable_text, self.tentative_text):
            return None
        self.stable_text, self.tentative_text = stable, tentative
        return stable, tentative

    def pausing(self) -> bool:
        """The voice has just stopped and this stretch has not had its final reading yet."""
        return self.heard and self.quiet >= PAUSE and not self._read_ahead()

    def _read_ahead(self) -> bool:
        # The detector moves the end of the speech by a few hundredths as more sound comes in; that is the same pause.
        return self._early is not None and self.last_speech - self._early[0] <= 0.12 * SR

    def read_ahead(self) -> str:
        """The careful final reading, made during a pause in case it turns out to be the end."""
        end = self.last_speech
        text = self._final(end)
        self._early = (end, text)
        return text

    def _final(self, end: int) -> str:
        audio = self.buf[max(0, self.first_speech - SR // 5): end + SR // 2]
        if self.final_fn is not None and len(audio) > SR // 4:
            try:
                text = self.final_fn(audio)
                if text.strip():
                    return text.strip()
            except Exception:
                log.exception("final reading failed; using the live words")
        return " ".join((self.stable_text + " " + self.tentative_text).split()) or self.partial_fn(audio).strip()

    def final_text(self) -> str:
        if not self.heard:
            return ""
        return self._early[1] if self._read_ahead() else self._final(self.last_speech)


# ---- the models -------------------------------------------------------------------------------------------------
_use_lock = threading.Lock()
_active = False

state = {"running": False, "done": 0, "total": 485_000_000, "error": ""}   # the one "small" model


def ready_partial() -> bool:
    return all((MODEL_DIR / n).exists() for n in FILES)


def ready_final() -> bool:
    return ready_partial()


def status() -> dict:
    return {**state, "ready": ready_partial(), "final_ready": ready_final()}


def prepare():
    """Downloads the voice model (the one "small" model, about 485 MB) in the background; safe to call repeatedly."""
    if state["running"] or ready_partial():
        return status()
    state.update(running=True, done=0, error="")

    def run():
        try:
            import requests     # only for this download
            with requests.Session() as session:
                session.headers["User-Agent"] = "FileMind"
                for repo, folder in ((REPO, MODEL_DIR),):
                    folder.mkdir(parents=True, exist_ok=True)
                    for name in FILES:
                        out = folder / name
                        if out.exists():
                            continue
                        part = out.with_name(name + ".part")
                        with session.get(f"https://huggingface.co/{repo}/resolve/main/{name}", stream=True, timeout=90) as r:
                            r.raise_for_status()
                            with part.open("wb") as dest:
                                for chunk in r.iter_content(1 << 20):
                                    state["done"] += len(chunk)
                                    dest.write(chunk)
                        part.replace(out)
        except Exception as exc:                      # network trouble is reported to the app, never raised into the server
            state["error"] = str(exc)
        finally:
            state["running"] = False
    threading.Thread(target=run, daemon=True).start()
    return status()


def _load():
    """The app's one Whisper model, set to read short questions. Transcribing a file uses the same weights at the same time."""
    from faster_whisper.feature_extractor import FeatureExtractor
    shared = transcribe.model()
    view = getattr(shared, "_filemind_voice", None)
    if view is None:
        view = copy.copy(shared)                    # shares the weights; only the window it cuts sound into is its own
        old = shared.feature_extractor
        view.feature_extractor = FeatureExtractor(feature_size=old.mel_filters.shape[0], sampling_rate=old.sampling_rate,
                                                  hop_length=old.hop_length, chunk_length=WINDOW, n_fft=old.n_fft)
        # The library cuts sound into windows but then pads each one back to 30 s, so the shorter window has to be
        # enforced here, right before the expensive part.
        view.frames = WINDOW * 100
        view.encode = lambda features: shared.encode(features[..., : view.frames])
        shared._filemind_voice = view
    return view


def warm():
    """Gets everything ready to listen (about a second the first time, nothing after that). Called the moment someone
    looks about to speak, so the first words do not wait for the model."""
    if not ready_partial():
        return
    with _use_lock:
        view = _load()
        speech_segments(np.zeros(SR, np.float32))
        if not getattr(view, "_filemind_warm", False):
            _read(view, np.zeros(SR // 2, np.float32), 1, "en")
            view._filemind_warm = True


def _read(model, audio, beam, language):
    # On near silence the model can ramble on for hundreds of words, which without a GPU takes half a minute. Nobody
    # speaks more than about 8 word pieces a second, so it never needs to write more than that.
    longest = 6 + int(8 * len(audio) / SR)
    short = beam == 1 and model.model.device == "cpu" and len(audio) < (LIVE_WINDOW_CPU - 2) * SR
    model.frames = (LIVE_WINDOW_CPU if short else WINDOW) * 100
    segments, info = model.transcribe(audio, beam_size=beam, without_timestamps=True, condition_on_previous_text=False,
                                      temperature=0.0, vad_filter=False, language=language, initial_prompt=PROMPT,
                                      hotwords=HOTWORDS, chunk_length=WINDOW, max_new_tokens=longest)
    return " ".join(s.text.strip() for s in segments).strip(), info


class Recogniser:
    """Wraps the Whisper model as the plain functions Utterance needs."""

    def __init__(self):
        self.language = None

    def partial(self, audio: np.ndarray) -> str:
        with _use_lock:
            text, info = _read(_load(), audio, 1, self.language)
            # One or two words are not enough to be sure which language this is.
            if self.language is None and len(text.split()) >= 3 and info.language_probability >= 0.6:
                self.language = info.language
            return text

    def final(self, audio: np.ndarray) -> str:
        with _use_lock:
            return _read(_load(), audio, 5, self.language)[0]


def speech_segments(audio: np.ndarray):
    from faster_whisper.vad import VadOptions, get_speech_timestamps
    # The padding is how much quiet is counted as speech around it: its usual 400 ms made every answer 400 ms later.
    return get_speech_timestamps(audio, VadOptions(threshold=0.5, min_silence_duration_ms=100, speech_pad_ms=60), sampling_rate=SR)


def unfinished(text: str, understood: dict | None) -> bool:
    """Someone stopped in the middle ("I was working on a ..."): wait for the rest instead of searching for half a sentence."""
    words = text.lower().split()
    if not words or understood is None or understood.get("command"):
        return False
    return not understood.get("chips") or len(words) < 12 and words[-1].strip(".,!?\u2026") in OPEN_ENDS - {"it", "that", "me", "find", "about", "before", "after"}


# ---- the WebSocket conversation -----------------------------------------------------------------------------------
async def run(ws, understand_fn, make_recogniser=Recogniser, vad_fn=speech_segments, prepare_fn=None):
    """Protocol. App -> engine: binary = little-endian int16 mono 16 kHz audio; text {"type": "start"|"stop"|"cancel", ...}.
    Engine -> app: partial {stable, tentative}, speech {on}, final {text, understood}, error {code, message}.
    With "keep": true in the start message every pause sends a final with more = true and listening goes on, because people
    remember things piece by piece; it ends with a final without more: after a long quiet, on "stop", or when they say "that's it".
    prepare_fn(text, ctx) is given the likely final text early, so what comes next (the search) can be made ready."""
    global _active
    if _active:
        await ws.send_json({"type": "error", "code": "busy", "message": "Already listening."})
        return
    if not ready_partial():
        await ws.send_json({"type": "error", "code": "model_missing", "message": "The voice model needs a one-time download."})
        return
    _active = True
    tasks = []
    try:
        rec = make_recogniser()
        utt = Utterance(rec.partial, vad_fn, rec.final)
        ctx = {"now": time.time(), "utc_offset_min": 0, "day_first": True}
        done, stop = asyncio.Event(), {"cancel": False}

        async def receiver():                         # runs through all the thoughts; the two below belong to one
            while True:
                msg = await ws.receive()
                if msg.get("type") == "websocket.disconnect":
                    stop["cancel"] = True
                    return done.set()
                if msg.get("bytes"):
                    utt.feed(msg["bytes"])
                elif msg.get("text"):
                    try:
                        data = json.loads(msg["text"])
                    except ValueError:
                        continue
                    kind = data.get("type")
                    if kind == "start":
                        ctx.update({k: data[k] for k in ("now", "utc_offset_min", "day_first", "keep", "lang") if k in data})
                        if data.get("lang"):
                            rec.language = data["lang"]
                    elif kind == "stop":
                        return done.set()
                    elif kind == "cancel":
                        stop["cancel"] = True
                        return done.set()

        async def listener():
            last_speaking, seen, started = False, -1, time.monotonic()
            while True:
                await asyncio.sleep(LISTEN_EVERY)
                if time.monotonic() - started > MAX_SECONDS + 5:
                    return done.set()
                if utt._n == seen:
                    continue
                seen = utt._n
                speaking, ended = await asyncio.to_thread(utt.probe)
                if speaking != last_speaking:
                    last_speaking = speaking
                    await ws.send_json({"type": "speech", "on": speaking})
                if ended or utt.gave_up() or utt.seconds >= MAX_SECONDS:
                    return done.set()

        async def reader():
            while not done.is_set():
                t0 = time.monotonic()
                if utt.pausing():
                    text = await asyncio.to_thread(utt.read_ahead)
                    log.info("voice read ahead in %.0f ms", (time.monotonic() - t0) * 1000)
                    if text and prepare_fn is not None:           # beside the reading, never in front of the answer
                        threading.Thread(target=prepare_fn, args=(text, dict(ctx)), daemon=True).start()
                elif utt.due():
                    got = await asyncio.to_thread(utt.read_partial)
                    log.info("voice partial in %.0f ms", (time.monotonic() - t0) * 1000)
                    if got and not done.is_set():
                        await ws.send_json({"type": "partial", "stable": got[0], "tentative": got[1]})
                else:
                    await asyncio.sleep(0.02)

        ears = asyncio.create_task(receiver())
        tasks.append(ears)
        held = ""                                     # said, but nothing to search for yet ("I was working on a ...")
        for thought in range(MAX_THOUGHTS):
            work = [asyncio.create_task(t()) for t in (listener, reader)]
            ended = asyncio.create_task(done.wait())
            tasks += [*work, ended]
            # Whichever part fails, or the end of the question, wakes this up.
            waiting = {ears, *work, ended} if not ears.done() else {*work, ended}
            while not ended.done():
                finished, waiting = await asyncio.wait(waiting, return_when=asyncio.FIRST_COMPLETED)
                for t in finished:
                    t.result()
            if stop["cancel"]:
                return
            t0 = time.monotonic()
            await work[1]                             # a reading that is under way may be the final one
            await asyncio.to_thread(utt.probe)        # and "stop" can arrive before the last sound was looked at
            text = await asyncio.to_thread(utt.final_text)
            log.info("voice final in %.0f ms", (time.monotonic() - t0) * 1000)
            more = bool(ctx.get("keep")) and bool(text) and not ears.done() and thought < MAX_THOUGHTS - 1
            whole = f"{held} {text}".strip()
            understood = understand_fn(whole, ctx) if whole else None
            if more and understood and understood.get("command") == "done":
                more = False
            if more and unfinished(whole, understood):
                held = whole
            else:
                held = ""
                await ws.send_json({"type": "final", "text": whole, "understood": understood, **({"more": True} if more else {})})
            if not more:
                return
            utt = utt.next()
            rec.language = ctx.get("lang")
            if not ears.done():
                done.clear()
    except Exception as exc:                          # a failed reading must not kill the engine
        log.exception("voice stream failed")
        try:
            await ws.send_json({"type": "error", "code": "internal", "message": type(exc).__name__})
        except Exception:
            pass
    finally:
        for t in tasks:
            t.cancel()
        _active = False
