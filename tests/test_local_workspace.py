import json
import os
import sqlite3
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from app import db, indexer, main, transcribe, understand, workspace


class LocalWorkspace(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.c = sqlite3.connect(":memory:")
        self.c.row_factory = sqlite3.Row
        self.addCleanup(self.c.close)
        for mod, key, value in ((db, "conn", lambda: self.c), (indexer, "conn", lambda: self.c),
                                (db, "DATA_DIR", self.root), (indexer, "_prefs", {}),
                                (indexer, "_prefs_path", self.root / "pref.json"),
                                (indexer, "_cache", {}), (main, "_min_side", lambda: (0, "short"))):
            p = patch.object(mod, key, value)
            p.start()
            self.addCleanup(p.stop)
        db.init()

    def add(self, path, kind="image", stamp=1):
        return self.c.execute("INSERT INTO files(root_id,path,name,kind,size,mtime,status) VALUES(1,?,?,?,?,?,'done')",
                              (str(self.root/path), Path(path).name, kind, 5000, stamp)).lastrowid

    def test_grouping_is_local_and_read_only(self):
        self.add("Campaign/Graphics/Title_v1.png")
        self.add("Campaign/Graphics/Title_final.png")
        self.add("Campaign/Footage/intro.mp4", "video")
        self.add("Other/Title_v2.png")
        self.add("Other/Title_v2.jpg")
        groups = workspace.groups(self.c)
        self.assertEqual([g["ids"] for g in groups], [[1, 2], [1, 2, 3]])
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM files").fetchone()[0], 5)
        self.assertEqual([x["id"] for x in main.workspace_files({"ids": [3, 1, 3, 99]})["files"]], [3, 1])

    def test_cached_transcript_is_searched_without_model(self):
        self.add("speech.wav", "audio")
        cache = transcribe._cache_path(1, {"size": 5000, "mtime": 1})
        cache.write_text(json.dumps({"segments": [{"start": 4.2, "end": 9, "text": "HELLO    World"}]}))
        hit = main.transcript_matches({"q": "hello world"})["moments"][0]
        self.assertEqual((hit["start"], hit["end"], hit["file"]["id"]), (4.2, 9, 1))
        self.c.execute("UPDATE files SET mtime=3")
        self.assertEqual(list(transcribe.matches("hello")), [])

    def test_incremental_and_excluded(self):
        (self.root/"Cache").mkdir()
        self.add("Cache/existing.jpg")
        for name in ("Cache/new.jpg", "new.jpg"):
            (self.root/name).write_bytes(b"x" * 5000)
        indexer.configure_workspace({"exclude": "cache; cache", "yield": True})
        self.assertEqual(indexer.scan(1, str(self.root)), 1)
        self.c.execute("UPDATE files SET status='done'")
        indexer.scan(1, str(self.root))
        self.assertEqual(self.c.execute("SELECT count(*) FROM files WHERE status='done'").fetchone()[0], 2)
        (self.root/"new.jpg").write_bytes(b"y" * 6000)
        indexer.scan(1, str(self.root))
        self.assertEqual(self.c.execute("SELECT name FROM files WHERE status='pending'").fetchone()[0], "new.jpg")

    def test_trim_run_keeps_new_preview(self):
        from app import moments
        with tempfile.TemporaryDirectory() as folder:
            frames = Path(folder)
            for i in range(514):
                (frames / f"{i}.jpg").touch()
            newest = frames / "new.jpg"
            newest.touch()
            os.utime(newest, (2000000000, 2000000000))
            with patch.object(moments, "FRAME_DIR", frames), patch.object(moments, "_frame_writes", 0):
                moments._trim_frames()
            self.assertTrue(newest.exists())
            self.assertEqual(len(list(frames.glob("*.jpg"))), 512)

    def test_cpu_pause_recovers(self):
        with patch.object(indexer, "_prefs", {"yield": True}), patch.object(indexer, "_next_check", 0), \
                patch.object(indexer, "state", {"stop": False}), patch.object(indexer, "_busy", side_effect=[True, False]), \
                patch.object(indexer.time, "sleep") as wait:
            indexer._yield_if_busy(self.c)
            wait.assert_called_once_with(2)
            self.assertEqual(indexer.state["phase"], "embedding")

    def test_spoken_filter(self):
        self.add("midjourney_test.png")
        self.add("beach.jpg")
        self.assertEqual(understand.understand("only the nighttime ones", 100000)["text"], "nighttime")
        u = understand.understand("exclude generated images", 100000)
        self.assertEqual(u["source"], "non_generated")
        self.assertEqual(main.files(source=u["source"], ids_only=True)["ids"], [2])
        keep = main._search_filter(u)
        self.assertFalse(keep(self.c.execute("SELECT * FROM files WHERE id=1").fetchone()))

    def test_page_matches_ids_and_handles_ties(self):
        for i in range(25):
            self.add(f"image{i}.png", stamp=i // 3)
        for sort in ("mtime", "name", "size", "label"):
            ids = main.files(ids_only=True, sort=sort)["ids"]
            page = main.files(sort=sort, limit=4, offset=12)
            self.assertEqual(page["total"], 25)
            self.assertEqual([x["id"] for x in page["files"]], ids[12:16])
