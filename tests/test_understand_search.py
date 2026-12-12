import os
import tempfile
import unittest
from datetime import datetime, timezone

_tmp = tempfile.mkdtemp()
os.environ.setdefault("FILEMIND_DATA", _tmp)

from app import db, main  # noqa: E402


def ts(y, m, d):
    return datetime(y, m, d, 9, tzinfo=timezone.utc).timestamp()


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class QuestionSearchTests(unittest.TestCase):
    def setUp(self):
        db.init()
        c = db.conn()
        c.execute("DELETE FROM files")
        # id 1 was copied recently but taken on 5 Aug; id 2 was simply modified on 5 Aug; id 3 is from September
        rows = [(1, ts(2026, 11, 20), ts(2026, 8, 5)), (2, ts(2026, 8, 5), None), (3, ts(2026, 9, 3), ts(2026, 9, 3))]
        for fid, mtime, taken in rows:
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,taken,status) VALUES(?,?,?,?,?,?,?,?,?,?)",
                      (fid, 1, f"C:/x/{fid}.jpg", f"{fid}.jpg", ".jpg", "image", 9, mtime, taken, "done"))
        c.commit()

    def test_a_date_question_finds_files_by_the_day_they_were_taken(self):
        now = ts(2026, 11, 28)
        r = main.search({"q": "files from 5th August", "now": now, "utc_offset_min": 0})
        self.assertEqual(sorted(f["id"] for f in r["files"]), [1, 2])
        self.assertTrue(any(c["key"] == "date" and c["value"] == "5 Aug 2026" for c in r["understood"]))

    def test_the_endpoint_returns_chips(self):
        r = main.understand_endpoint({"text": "red photos from last week", "now": ts(2026, 11, 28)})
        self.assertEqual(r["color"], "red")
        self.assertEqual(r["kinds"], ["image"])
        self.assertTrue(r["filters"])


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class SoftHintSearchTests(unittest.TestCase):
    """Vague dates, colours beside other words and folder places rank files higher; nothing is excluded."""

    def setUp(self):
        import json
        import numpy as np
        from unittest.mock import patch
        db.init()
        c = db.conn()
        c.execute("DELETE FROM files"); c.execute("DELETE FROM roots")
        c.execute("INSERT INTO roots(id, path, added) VALUES(1, 'C:/Users/me/Pictures', 0), (2, 'C:/Users/me/Desktop', 0)")
        red = json.dumps({"red": 0.5, "white": 0.5})
        rows = [(1, 1, ts(2026, 3, 12), None), (2, 1, ts(2026, 8, 20), None), (3, 2, ts(2026, 8, 21), None),
                (4, 1, ts(2026, 8, 22), red)]
        for fid, root, taken, pal in rows:
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,taken,pal,status) VALUES(?,?,?,?,?,?,?,?,?,?,?)",
                      (fid, root, f"C:/Users/me/{'Desktop' if root == 2 else 'Pictures'}/{fid}.jpg", f"{fid}.jpg", ".jpg",
                       "image", 9, taken, taken, pal, "done"))
        c.commit()
        vec = np.ones(768, dtype=np.float32) / np.sqrt(768)
        patch.object(main.indexer, "matrix", lambda: (np.array([1, 2, 3, 4]), np.vstack([vec] * 4))).start()
        patch.object(main.embedder, "embed_query", lambda text: vec).start()
        self.addCleanup(patch.stopall)

    def test_folder_gallery_and_exact_scope(self):
        c = db.conn()
        folder = "C:/Users/me/Pictures/100%_A"
        c.execute("UPDATE files SET path=?,thumb='a.jpg' WHERE id=1", (folder + "/1.jpg",))
        c.execute("UPDATE files SET path=? WHERE id=2", (folder + "/sub/2.jpg",))
        c.execute("UPDATE files SET status='pending' WHERE id=4")
        c.commit()
        groups = {g["path"]: g for g in main.directories()}
        self.assertEqual(sum(g["files"] for g in groups.values()), 3)
        self.assertEqual(groups[folder]["covers"], [1])
        self.assertIn("latest", groups[folder])
        files = main.files(directory=folder)["files"]
        paths = [files[0]["path"], "missing", files[0]["path"]]
        self.assertEqual([f["id"] for f in main.workspace_files({"paths": paths})["files"]], [1])
        self.assertEqual(groups[folder + "/sub"]["files"], 1)
        self.assertEqual(main.files(directory=folder, ids_only=True)["ids"], [1])
        for query in ("photos", "a blue bicycle"):
            matches = main.search({"q": query, "directory": folder})
            self.assertEqual([f["id"] for f in matches["files"]], [1])

    def ask(self, q):
        return main.search({"q": q, "now": ts(2026, 11, 28), "utc_offset_min": 0})

    def test_around_march_ranks_march_first_but_keeps_the_rest(self):
        r = self.ask("a dog from around March")
        ids = [f["id"] for f in r["files"]]
        self.assertEqual(ids[0], 1)
        self.assertEqual(sorted(ids), [1, 2, 3, 4])
        self.assertTrue(any(c["key"] == "date" and c["value"] == "Around March" and c["soft"] for c in r["understood"]))

    def test_exact_month_still_filters(self):
        self.assertEqual([f["id"] for f in self.ask("a dog in March")["files"]], [1])

    def test_colour_beside_content_boosts(self):
        r = self.ask("a red picture of a car")
        ids = [f["id"] for f in r["files"]]
        self.assertEqual((ids[0], sorted(ids)), (4, [1, 2, 3, 4]))

    def test_colour_alone_filters(self):
        self.assertEqual([f["id"] for f in self.ask("red photos")["files"]], [4])

    def test_place_boosts_the_matching_root(self):
        ids = [f["id"] for f in self.ask("a dog probably on my desktop")["files"]]
        self.assertEqual((ids[0], sorted(ids)), (3, [1, 2, 3, 4]))
        self.assertEqual(main._place_roots("desktop"), {2})

    def test_vague_date_alone_lists_the_window(self):
        self.assertEqual([f["id"] for f in self.ask("photos from around March")["files"]], [1])
