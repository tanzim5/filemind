"""The shortcuts taken for speed have to give the same answers as the long way round."""
import itertools
import json
import os
import random
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest.mock import patch

import numpy as np
from PIL import Image

from app import db, duplicates, embedder, extract, indexer, main, media_meta, memory, moments, sequences, transcribe


class IndexCase(unittest.TestCase):
    """A real, empty index in a folder of its own."""

    def setUp(self):
        tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.c = sqlite3.connect(self.dir / "index.db")
        self.c.row_factory = sqlite3.Row
        self.c.execute("PRAGMA synchronous=OFF")
        self.addCleanup(self.c.close)
        for target in (db, indexer):
            p = patch.object(target, "conn", return_value=self.c); p.start(); self.addCleanup(p.stop)
        for target, name, value in ((db, "DATA_DIR", self.dir), (extract, "THUMB_DIR", self.dir / "thumbs")):
            p = patch.object(target, name, value); p.start(); self.addCleanup(p.stop)
        (self.dir / "thumbs").mkdir()
        db.init()

    def add(self, fid, path, kind="image", root=1, **more):
        row = {"id": fid, "root_id": root, "path": str(path), "name": os.path.basename(str(path)), "kind": kind,
               "ext": os.path.splitext(str(path))[1], "size": 1, "mtime": 1.0, "status": "done", **more}
        self.c.execute(f"INSERT INTO files({','.join(row)}) VALUES({','.join('?' * len(row))})", list(row.values()))
        self.c.commit()


class MonthsTests(IndexCase):
    """The timeline beside the gallery: its months have to line up with the files in the list."""

    def setUp(self):
        super().setUp()
        def day(y, m, d, h=12): return time.mktime((y, m, d, h, 0, 0, 0, 0, -1))
        stamps = [day(2026, 12, 24), day(2026, 12, 1, 0), day(2026, 11, 30, 23), day(2026, 11, 2), day(2025, 11, 9), day(2024, 2, 29), 0, 5]
        random.Random(3).shuffle(stamps)
        for i, s in enumerate(stamps, 1):
            self.add(i, self.dir / f"{i}.jpg", mtime=s, kind="video" if i % 3 == 0 else "image")

    def months(self, **more):
        return main.files(months=True, **more)["months"]

    def listed(self, **more):
        """The same months, counted the long way round from the list itself."""
        out = []
        for f in main.files(limit=100, **more)["files"]:
            t = time.localtime(f["mtime"])
            if out and out[-1][:2] == [t.tm_year, t.tm_mon]: out[-1][2] += 1
            else: out.append([t.tm_year, t.tm_mon, 1])
        return out

    def test_months_follow_the_list(self):
        self.assertEqual(self.months()[:4], [[2026, 12, 2], [2026, 11, 2], [2025, 11, 1], [2024, 2, 1]])
        self.assertEqual(self.months(), self.listed())

    def test_filters_apply(self):
        self.assertEqual(self.months(kind="video"), self.listed(kind="video"))
        self.assertLess(sum(m[2] for m in self.months(kind="video")), 8)
        self.assertEqual(self.months(source="nowhere"), [])

    def test_only_a_list_in_date_order_has_months(self):
        for sort in ("name", "size", "color", "label"):
            self.assertEqual(self.months(sort=sort), [], sort)
        self.assertEqual(self.months(near="#ff0000"), [])


class DeletedFilesTests(IndexCase):
    def setUp(self):
        super().setUp()
        self.root = self.dir / "library"
        (self.root / "trip_1").mkdir(parents=True)
        self.c.execute("INSERT INTO roots(id, path) VALUES(1, ?)", (str(self.root),))
        self.files = [self.root / "a.jpg", self.root / "b.jpg", self.root / "trip_1" / "c.jpg", self.root / "trip_1" / "d.jpg",
                      self.root / "tripX1.jpg"]
        for i, f in enumerate(self.files, 1):
            f.write_bytes(b"x")
            self.add(i, f)

    def left(self):
        return [r[0] for r in self.c.execute("SELECT id FROM files ORDER BY id")]

    def test_only_the_named_file_is_looked_at(self):
        self.files[0].unlink(); self.files[1].unlink()
        gone = []
        self.assertEqual(indexer.prune_missing(self.c, [str(self.files[0])], gone), 1)
        self.assertEqual((gone, self.left()), ([1], [2, 3, 4, 5]))

    def test_a_file_that_is_still_there_stays(self):
        self.assertEqual(indexer.prune_missing(self.c, [str(self.files[0])]), 0)
        self.assertEqual(self.left(), [1, 2, 3, 4, 5])

    def test_a_deleted_folder_takes_its_files_and_nothing_else(self):
        shutil.rmtree(self.root / "trip_1")          # "_" is a wildcard in SQL: tripX1.jpg must not match
        self.files[4].unlink()
        gone = []
        indexer.prune_missing(self.c, [str(self.root / "TRIP_1")], gone)
        self.assertEqual((sorted(gone), self.left()), ([3, 4], [1, 2, 5]))

    def test_many_go_to_the_bin_together(self):
        files = [self.dir / f"{n}.jpg" for n in range(5)]
        for n, f in enumerate(files, 11):
            f.write_bytes(b"x")
            self.add(n, f)
        with patch.object(main.db, "conn", return_value=self.c), \
             patch.object(main, "send2trash", side_effect=lambda paths: [os.remove(p) for p in paths]) as bin_:
            before = indexer.removal_epoch
            reply = main.file_actions({"action": "delete", "file_ids": [11, 12, 13, 14]})
        bin_.assert_called_once()
        self.assertEqual((reply["ids"], reply["since"], reply["epoch"]), ([11, 12, 13, 14], before, before + 1))
        self.assertEqual([r[0] for r in self.c.execute("SELECT id FROM files WHERE id>10")], [15])

    def test_a_half_done_delete_forgets_only_what_went(self):
        files = [self.dir / f"{n}.jpg" for n in range(3)]
        for n, f in enumerate(files, 11):
            f.write_bytes(b"x")
            self.add(n, f)

        def jam(paths):
            os.remove(paths[0])
            raise OSError("in use")
        with patch.object(main.db, "conn", return_value=self.c), patch.object(main, "send2trash", side_effect=jam):
            with self.assertRaises(main.HTTPException):
                main.file_actions({"action": "delete", "file_ids": [11, 12, 13]})
        self.assertEqual([r[0] for r in self.c.execute("SELECT id FROM files WHERE id>10 ORDER BY id")], [12, 13])

    def test_the_reply_names_what_went(self):
        self.files[2].unlink()
        reply = main.reconcile({"paths": [str(self.files[2])]})
        self.assertEqual((reply["removed"], reply["ids"], reply["busy"]), (1, [3], False))
        self.files[3].unlink()
        self.assertEqual(main.reconcile(None)["ids"], [4])


class MomentTests(IndexCase):
    def analysed(self, fid, vectors):
        self.c.execute("INSERT OR REPLACE INTO moment_runs VALUES(?,1,1.0,'ready',NULL)", (fid,))
        self.c.execute("DELETE FROM moments WHERE file_id=?", (fid,))
        for i, v in enumerate(vectors):
            self.c.execute("INSERT INTO moments VALUES(?,?,?,?,1,1.0)", (fid, i * 10, i * 10 + 10, np.asarray(v, np.float32).tobytes()))
        self.c.commit()

    def test_best_first_and_kept_up_to_date(self):
        self.add(1, "a.mp4", "video"); self.add(2, "b.mp4", "video")
        self.analysed(1, [[1, 0], [0, 1]]); self.analysed(2, [[.6, .8]])
        with patch.object(embedder, "embed_query", return_value=np.array([1, 0], np.float32)):
            self.assertEqual([(h["file_id"], h["start"]) for h in moments.search("x")], [(1, 0), (2, 0), (1, 10)])
            self.assertEqual(len(moments.search("x", 1)), 1)
            self.add(3, "c.mp4", "video"); self.analysed(3, [[.9, .1]])
            self.assertEqual(moments.search("x")[1]["file_id"], 3)
            self.c.execute("UPDATE files SET mtime=2 WHERE id=1"); self.c.commit()       # changed on disk: its moments are stale
            self.assertEqual([h["file_id"] for h in moments.search("x")], [3, 2])


class TranscriptTests(IndexCase):
    def test_finds_words_and_notices_a_new_transcript(self):
        self.add(1, "talk.wav", "audio")
        folder = self.dir / "transcripts"; folder.mkdir()
        file = folder / transcribe._cache_name(1, {"size": 1, "mtime": 1.0})
        self.assertEqual(list(transcribe.matches("budget")), [])
        file.write_text(json.dumps({"segments": [{"start": 1, "end": 2, "text": "The  Budget is fine"}]}), encoding="utf-8")
        self.assertEqual(list(transcribe.matches("the budget")), [(1, 1.0, 2.0, "The  Budget is fine")])
        file.write_text("{half", encoding="utf-8"); os.utime(file, (9e8, 9e8))
        self.assertEqual(list(transcribe.matches("the budget")), [])


class ChangedFileTests(IndexCase):
    def test_a_changed_picture_gets_a_new_preview(self):
        root = self.dir / "pics"; root.mkdir()
        file = root / "a.png"
        noise = lambda seed: Image.fromarray(np.random.default_rng(seed).integers(0, 255, (90, 120, 3), np.uint8))
        noise(1).save(file)
        indexer.scan(1, str(root))
        thumb = extract.make_thumb(file, "image")
        self.c.execute("UPDATE files SET status='done', thumb=?", (thumb,)); self.c.commit()
        before = (self.dir / "thumbs" / thumb).read_bytes()
        noise(2).save(file); os.utime(file, (2e9, 2e9))
        indexer.scan(1, str(root))
        self.assertNotEqual((self.dir / "thumbs" / extract.make_thumb(file, "image")).read_bytes(), before)


class DuplicateTests(IndexCase):
    def test_same_groups_as_comparing_every_pair(self):
        rng = random.Random(4)
        seeds = [rng.getrandbits(64) for _ in range(30)]
        hashes = []
        for i in range(160):
            bits = seeds[i % 30]
            for _ in range(rng.randrange(0, 5)):
                bits ^= 1 << rng.randrange(64)
            hashes.append((bits, rng.choice([1.0, 1.05, 1.5])))
            self.add(i + 1, f"p{i}.jpg", thumb=f"t{i}.jpg", dh=f"t{i}.jpg|{bits:x}|{hashes[-1][1]}", size=i + 1)
        got = {frozenset(g) for g in duplicates.groups(limit=1000)["visual"]}
        group = {i: {i} for i in range(160)}
        for a, b in itertools.combinations(range(160), 2):
            if (hashes[a][0] ^ hashes[b][0]).bit_count() <= 5 and abs(hashes[a][1] - hashes[b][1]) <= .08 and group[a] is not group[b]:
                group[a] |= group[b]
                for m in group[b]:
                    group[m] = group[a]
        self.assertEqual(got, {frozenset(i + 1 for i in g) for g in group.values() if len(g) > 1})
        self.assertTrue(got)


class PictureTests(unittest.TestCase):
    def test_decoded_once_and_shared_with_the_model(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(extract, "THUMB_DIR", Path(tmp)), patch.object(extract, "TMP_DIR", Path(tmp)):
            file = Path(tmp) / "big.jpg"
            Image.linear_gradient("L").resize((4000, 3300)).convert("RGB").save(file)
            with patch.object(extract, "decode", side_effect=extract.decode) as decode:
                thumb = extract.make_thumb(file, "image", keep=True)
                with Image.open(embedder._prep_image(str(file))) as shown:
                    self.assertEqual(max(shown.size), 1600)
                self.assertEqual(decode.call_count, 1)
                embedder._prep_image(str(file))          # nothing left over from the last file
                self.assertEqual(decode.call_count, 2)
            self.assertEqual(extract.thumb_size(thumb), (480, 396))

    def test_nothing_is_kept_unless_asked(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(extract, "THUMB_DIR", Path(tmp)):
            file = Path(tmp) / "a.png"
            Image.new("RGB", (50, 50)).save(file)
            extract.make_thumb(file, "image")
            self.assertIsNone(extract.take_decoded(str(file)))


class StartTests(unittest.TestCase):
    def test_the_stand_in_is_gone_afterwards(self):
        code = ("import sys\nfrom app import embedder\n"
                "with embedder._light_imports():\n import sklearn.metrics as m, gc\n assert isinstance(m, embedder._Later) and not gc.isenabled()\n"
                "assert not [x for x in sys.modules if x.startswith('sklearn')] and gc.isenabled()\n"
                "assert m.pairwise_distances([[0.0], [3.0]])[0][1] == 3 and 'scipy' in sys.modules\nprint('fine')")
        out = subprocess.run([sys.executable, "-c", code], capture_output=True, text=True, cwd=Path(__file__).parent.parent)
        self.assertEqual(out.stdout.strip(), "fine", out.stderr)

    @unittest.skipUnless(os.name == "nt", "Windows only")
    def test_memory_goes_back_once_nothing_is_asked(self):
        done = threading.Event()
        with patch.object(memory, "IDLE_SECONDS", 0.6), patch.object(memory, "_watching", False), patch.object(memory, "trim", done.set):
            memory.used()
            self.assertTrue(memory._watching)
            time.sleep(0.4)
            memory.used()                                   # still busy: the wait starts again
            self.assertFalse(done.wait(0.4))
            self.assertTrue(done.wait(2))
            self.assertFalse(memory._watching)

    def test_the_memory_of_the_start_goes_back_once_and_what_a_search_needs_is_fetched(self):
        did = []
        quiet = iter([0.5, 1.0, 4.0])
        self.assertGreater(memory.in_use(), 1 << 20)
        with patch.object(memory, "in_use", return_value=900 << 20), patch.object(memory, "short", return_value=False), patch.object(memory, "quiet_for", side_effect=lambda: next(quiet)), \
             patch.object(memory.time, "sleep", side_effect=did.append), patch.object(memory, "fetch_back", lambda: did.append("fetched")):
            memory.after_work(9)
        self.assertEqual(did, [9, 0.5, 0.5, "fetched"])                 # plenty is free, and still it goes back
        with patch.object(memory, "in_use", return_value=90 << 20), patch.object(memory, "trim", side_effect=AssertionError("nothing to give")):
            memory.after_work()

    def test_memory_is_handed_back_only_when_there_is_little_left(self):
        with patch.object(memory, "short", return_value=True):
            self.assertTrue(memory.trim())
        with patch.object(memory, "free", return_value=(30 << 30, 48 << 30)):
            self.assertFalse(memory.short() or memory.trim())
        with patch.object(memory, "free", return_value=(2 << 30, 8 << 30)):
            self.assertTrue(memory.short())


class ReplyTests(unittest.TestCase):
    def test_replies_are_still_plain_json(self):
        from fastapi.testclient import TestClient
        with patch.object(main, "_TOKEN", ""):
            client = TestClient(main.app, base_url="http://127.0.0.1:1")
            reply = client.get("/api/moods")
            self.assertEqual(reply.headers["content-type"], "application/json")
            self.assertEqual(reply.json(), main.moods())
            self.assertEqual(client.get("/api/files", params={"aspect": "odd"}).status_code, 400)
            self.assertEqual(client.get("/api/files", params={"limit": "many"}).status_code, 422)

    def test_sets_and_paths_do_not_break_a_reply(self):
        self.assertEqual(json.loads(main._Json({"a": {1}, "b": Path("x")}).body), {"a": [1], "b": "x"})


@unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "needs ffmpeg and ffprobe")
class MovieTests(unittest.TestCase):
    def test_h264_in_a_mov_is_rewrapped_not_converted(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sequences, "PROXY_DIR", Path(tmp)):
            movie = Path(tmp) / "a.mov"
            subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc=size=160x120:duration=1", "-f", "lavfi", "-i", "sine=duration=1",
                            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "pcm_s16le", str(movie)], check=True)
            self.assertEqual(sequences._codecs(movie), (("h264", "yuv420p"), "pcm_s16le"))
            frames = lambda p: subprocess.check_output(["ffmpeg", "-v", "error", "-i", str(p), "-map", "0:v", "-f", "framemd5", "-"]).splitlines()[-25:]
            preview = sequences.build_mov_preview(movie)
            self.assertEqual([f.split(b",")[-1] for f in frames(preview)], [f.split(b",")[-1] for f in frames(movie)])
            self.assertEqual(sequences._codecs(preview)[1], "aac")

    def test_facts_are_stored_with_the_file(self):
        c = sqlite3.connect(":memory:")
        c.execute("CREATE TABLE files(id, width, height, duration, fps, codec, taken)")
        c.execute("INSERT INTO files(id, width) VALUES(1, 7)")
        media_meta.store(c, 1, {"width": None, "height": 5, "duration": 2.5, "fps": 25.0, "codec": "h264", "taken": None})
        self.assertEqual(c.execute("SELECT * FROM files").fetchone(), (1, 7, 5, 2.5, 25.0, "h264", 0))


if __name__ == "__main__":
    unittest.main()
