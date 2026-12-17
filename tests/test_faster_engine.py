"""The speed work: the vector cache kept in place, counts done by SQLite, and the columns that
let the gallery answer without opening previews or calling back into Python per row."""
import os
import tempfile
import unittest

import numpy as np

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

from app import db, indexer, main  # noqa: E402


def fresh_cache():
    indexer._cache.update(buf=None, mat=None, pos={}, n=0, ids=[], dim=None, dirty=True)


class VectorCacheTests(unittest.TestCase):
    """The matrix is updated in place instead of being read back from the database every few seconds."""

    def setUp(self):
        db.init()
        self.c = db.conn()
        self.c.execute("DELETE FROM files")
        self.c.commit()
        self.rng = np.random.default_rng(7)
        self.truth = {}
        fresh_cache()

    def add(self, fid):
        v = self.rng.standard_normal(768).astype(np.float32)
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status,vec) "
                       "VALUES(?,1,?,?,'.jpg','image','done',?)", (fid, f"p{fid}", f"n{fid}", v.tobytes()))
        self.truth[fid] = v

    def assert_matches_truth(self):
        ids, mat = indexer.matrix()
        self.assertEqual(sorted(ids.tolist()), sorted(self.truth))
        for row, fid in enumerate(ids.tolist()):
            self.assertTrue(np.array_equal(mat[row], self.truth[fid]), f"vector of {fid} is wrong")
        self.assertTrue(mat.flags["C_CONTIGUOUS"])

    def test_appends_removals_and_re_reads_all_agree_with_a_full_rebuild(self):
        for i in range(1, 31):
            self.add(i)
        self.c.commit(); indexer.invalidate()
        self.assert_matches_truth()

        for i in range(31, 36):                      # new files arrive
            self.add(i)
        self.c.commit(); indexer.invalidate()
        self.assert_matches_truth()

        for i in (1, 15, 35):                        # files are forgotten
            self.c.execute("DELETE FROM files WHERE id=?", (i,))
            self.truth.pop(i)
        self.c.commit(); indexer.invalidate()
        self.assert_matches_truth()

        self.c.execute("UPDATE files SET vec=NULL, status='pending' WHERE id=2")
        self.c.commit(); indexer.invalidate()
        self.assertNotIn(2, indexer.matrix()[0].tolist(), "a file waiting to be read must leave the matrix")
        again = self.rng.standard_normal(768).astype(np.float32)   # read again, with a different vector
        self.truth[2] = again
        self.c.execute("UPDATE files SET vec=?, status='done' WHERE id=2", (again.tobytes(),))
        self.c.commit(); indexer.invalidate()
        self.assert_matches_truth()

    def test_a_vector_of_the_wrong_size_is_left_out_rather_than_breaking_search(self):
        for i in range(1, 6):
            self.add(i)
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status,vec) "
                       "VALUES(99,1,'px','nx','.jpg','image','done',?)", (np.zeros(64, np.float32).tobytes(),))
        self.c.commit(); indexer.invalidate()
        ids, mat = indexer.matrix()
        self.assertEqual(mat.shape[1], 768)
        self.assertNotIn(99, ids.tolist())


class FacetCountTests(unittest.TestCase):
    """Refine counts moved from fourteen passes in Python to one pass in SQLite; they must agree."""

    def setUp(self):
        db.init()
        self.c = db.conn()
        self.c.execute("DELETE FROM files")
        rows = [
            # id, w, h, duration, fps, size
            (1, 3840, 2160, None, None, 30_000_000),
            (2, 1920, 1080, None, None, 1000),
            (3, 1080, 1920, None, None, 1000),
            (4, 1000, 1000, None, None, 600_000_000),
            (5, 1920, 1080, 12.0, 60.0, 1000),
            (6, 1920, 1080, 90.0, 24.0, 1000),
            (7, None, None, 0.0, 0.0, None),
            (8, 0, 0, None, None, 0),
        ]
        for fid, w, h, d, fps, size in rows:
            self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status,width,height,duration,fps,size,mtime) "
                           "VALUES(?,1,?,?,'.jpg','image','done',?,?,?,?,?,0)",
                           (fid, f"f{fid}", f"f{fid}", w, h, d, fps, size))
        self.c.commit()

    def counts(self):
        ids = [r[0] for r in self.c.execute("SELECT id FROM files ORDER BY id")]
        return {f["key"]: f["count"] for f in main.facets({"ids": ids})["facets"]}

    def test_counts_match_what_the_rules_say(self):
        got = self.counts()
        self.assertEqual(got["4k"], 1)
        self.assertEqual(got["hd"], 5)             # 4k also counts as HD
        self.assertEqual(got["portrait"], 1)
        self.assertEqual(got["square"], 1)
        self.assertEqual(got["wide"], 4)
        self.assertEqual(got["short"], 1)
        self.assertEqual(got["long"], 1)
        self.assertEqual(got["60fps"], 1)
        self.assertEqual(got["big"], 2)
        self.assertEqual(got["huge"], 1)

    def test_missing_and_zero_values_never_count(self):
        got = self.counts()
        self.assertEqual(got["today"], 0)          # every row has mtime 0
        for key in ("portrait", "square", "wide"):
            self.assertLessEqual(got[key], 6, "rows with no size must be left out of shape counts")


class StoredColumnTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        self.c.execute("DELETE FROM files")
        self.c.commit()
        main._parents_ready.cache_clear()
        main._dims.clear()

    def test_preview_size_comes_from_the_row_and_zero_means_unknown(self):
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status,thumb,tw,th) "
                       "VALUES(1,1,'a','a','.jpg','image','done','a.jpg',300,200)")
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status,thumb,tw,th) "
                       "VALUES(2,1,'b','b','.jpg','image','done','missing.jpg',0,0)")
        self.c.commit()
        rows = {r["id"]: r for r in self.c.execute("SELECT * FROM files")}
        self.assertEqual(main._thumb_wh(rows[1]), (300, 200))
        self.assertIsNone(main._thumb_wh(rows[2]))
        self.assertEqual(main._dims, {}, "a stored size must not send us to the preview file")

    def test_backfill_fills_the_parent_folder_and_the_filter_then_uses_it(self):
        here = os.path.normcase(os.path.dirname(os.path.abspath(__file__)))
        for fid in (1, 2):
            self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status) VALUES(?,1,?,?,'.jpg','image','done')",
                           (fid, os.path.join(here, f"x{fid}.jpg"), f"x{fid}.jpg"))
        self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status) VALUES(3,1,?,?,'.jpg','image','done')",
                       (os.path.join(here, "sub", "y.jpg"), "y.jpg"))
        self.c.commit()
        main._parents_ready.cache_clear()
        self.assertFalse(main._parents_ready(main._library_generation()))
        by_fallback = {f["id"] for f in main.files(directory=here, limit=-1)["files"]}

        self.assertEqual(main._backfill_parents(self.c), 3)
        main._parents_ready.cache_clear()
        self.assertTrue(main._parents_ready(main._library_generation()))
        by_column = {f["id"] for f in main.files(directory=here, limit=-1)["files"]}

        self.assertEqual(by_fallback, {1, 2})
        self.assertEqual(by_column, by_fallback, "the indexed folder filter must match the old one")


class NameMatchTests(unittest.TestCase):
    """The launcher's first answer: every word somewhere in the path, no model involved."""

    def setUp(self):
        db.init()
        self.c = db.conn()
        self.c.execute("DELETE FROM files")
        for fid, path in (
            (1, r"C:\shots\contact.mobile.hero.png"),
            (2, r"C:\shots\contact-desktop-final.png"),
            (3, r"C:\mobile\banner.png"),
            (4, r"C:\odd\a_b report.png"),
            (5, r"C:\odd\a-b report.png"),
            (6, r"C:\odd\100% done.png"),
        ):
            self.c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,status) VALUES(?,1,?,?,'.png','image','done')",
                           (fid, path, os.path.basename(path)))
        self.c.commit()

    def found(self, term):
        return {f["id"] for f in main.files(name=term, limit=50)["files"]}

    def test_every_word_must_appear_somewhere_in_the_path(self):
        self.assertEqual(self.found("contact"), {1, 2})
        self.assertEqual(self.found("contact mobile"), {1})
        self.assertEqual(self.found("mobile"), {1, 3})
        self.assertEqual(self.found("hero contact"), {1}, "order must not matter")
        self.assertEqual(self.found("nothinglikethis"), set())

    def test_wildcards_typed_by_hand_are_matched_literally(self):
        self.assertEqual(self.found("a_b"), {4}, "_ must not match any character")
        self.assertEqual(self.found("100%"), {6}, "% must not match the rest of the name")


if __name__ == "__main__":
    unittest.main()
