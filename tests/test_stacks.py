"""Takes of one picture are shown as one: which files belong together, which is on top, and what a page or a search shows."""
import os
import tempfile
import unittest
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402

from app import db, indexer, main, stacks  # noqa: E402


def near(base: np.ndarray, how: float, seed: int) -> np.ndarray:
    """A direction this close to the base."""
    other = np.random.default_rng(seed).normal(size=base.size); other -= other @ base * base
    v = how * base + (1 - how ** 2) ** 0.5 * other / np.linalg.norm(other)
    return (v / np.linalg.norm(v)).astype(np.float32)


A, B = (np.eye(256, dtype=np.float32)[i] for i in (0, 1))
MIN = 60


class Group(unittest.TestCase):
    def of(self, *made, lengths=None):
        return stacks.group(list(range(1, len(made) + 1)), [m[0] for m in made], np.stack([m[1] for m in made]), lengths)

    def test_alike_and_close_in_time(self):
        self.assertEqual(self.of((0, A), (MIN, near(A, .97, 1)), (2 * MIN, B), (3 * MIN, near(A, .99, 2))), [[1, 2, 4]])
        self.assertEqual(self.of((0, A), (MIN, near(A, .90, 1))), [])                       # another picture of the same place
        self.assertEqual(self.of((0, A), (16 * MIN, A)), [])                                # the same one, much later

    def test_a_long_session_stays_together_but_never_drifts(self):
        self.assertEqual(self.of(*((k * 10 * MIN, near(A, .99, k)) for k in range(5))), [[1, 2, 3, 4, 5]])
        # Every one is like the one before it, but the last has nothing to do with the first.
        turn = [np.cos(k * .28) * A + np.sin(k * .28) * B for k in range(4)]
        self.assertEqual(self.of(*((k, v) for k, v in enumerate(turn))), [[1, 2], [3, 4]])

    def test_a_shorter_cut_is_not_a_take(self):
        self.assertEqual(self.of((0, A), (1, A), (2, A), lengths=[20, 30, 21]), [[1, 3]])

    def test_more_than_one_block(self):
        rng = np.random.default_rng(0); v = rng.normal(size=(1500, 256)).astype(np.float32); v /= np.linalg.norm(v, axis=1, keepdims=True)
        v[1400] = v[3]
        self.assertEqual(stacks.group(list(range(1500)), [0.0] * 1500, v), [[3, 1400]])


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class Shown(unittest.TestCase):
    def setUp(self):
        db.init(); c = db.conn()
        for t in ("files", "projects", "roots", "file_tags", "project_files"):
            c.execute(f"DELETE FROM {t}")
        c.execute("INSERT INTO roots(id,path,added) VALUES(1,'C:/x',0)")
        made = [(1, 0, A, 100), (2, MIN, near(A, .99, 1), 200), (3, 2 * MIN, near(A, .98, 2), 100), (4, 3 * MIN, B, 100), (5, 90 * MIN, near(B, .99, 3), 100)]
        for i, t, v, w in made:
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status,vec,width,height) VALUES(?,1,?,?,'.png','image',1,?,'done',?,?,100)",
                      (i, f"C:/x/{i}.png", f"{i}.png", 1_700_000_000 + t, v.tobytes(), w))
        c.commit(); indexer._cache.update(dirty=True, buf=None, mat=None, pos={}, n=0, ids=[], dim=None)
        stacks.forget(); stacks._done.clear(); main._forget_metadata(); main.undo_mod.clear()
        stacks.refresh()

    def page(self, **k):
        r = main.files(stacks=True, **k)
        return [(f["id"], f.get("takes")) for f in r["files"]], r["total"], r["every"]

    def test_the_largest_is_on_top_and_nothing_is_lost(self):
        self.assertEqual(self.page(), ([(5, None), (4, None), (2, [2, 3, 1])], 3, 5))
        self.assertEqual(self.page(limit=1, offset=2)[0], [(2, [2, 3, 1])])
        db.conn().execute("DELETE FROM files WHERE id=4"); db.conn().commit()
        self.assertEqual(self.page()[1:], (2, 4))                                                     # a page just read is not used again after a change
        db.conn().execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(4,1,'C:/x/4.png','4.png','.png','image',1,1700000180,'done')"); db.conn().commit()
        self.assertEqual(main.files()["total"], 5)
        self.assertEqual(sorted(main.files(stacks=True, ids_only=True)["ids"]), [1, 2, 3, 4, 5])      # "select all" means all
        self.assertEqual(sum(m[2] for m in main.files(stacks=True, months=True)["months"]), 3)        # as many as there are tiles

    def test_a_list_with_only_some_takes_shows_those(self):
        main.tags_apply({"ids": [1, 3], "add": ["night"]})
        self.assertEqual(self.page(tag="night"), ([(3, [3, 1])], 1, 2))
        self.assertEqual(self.page(tag="night", color=None, discover=None, source=None), ([(3, [3, 1])], 1, 2))

    def test_the_liked_take_is_shown_and_a_rejected_one_is_not(self):
        main.tags_apply({"ids": [2], "add": [stacks.REJECTED]}); self.assertNotEqual(self.page()[0][-1][0], 2)
        main.tags_apply({"ids": [1], "add": [stacks.KEPT]}); self.assertEqual(self.page()[0][-1][0], 1)

    def test_a_search_shows_the_take_that_fits_best(self):
        with patch.object(main, "_ocr_matches", lambda t: []), patch.object(main.prompts, "matches", lambda t: set()):
            found = main._rank(near(A, .98, 2), None, None, 10, fold=True)
        self.assertEqual(found[0]["id"], 3)
        self.assertEqual(sorted(found[0]["takes"]), [1, 2, 3])
        self.assertEqual(len(found), 3)

    def test_the_sharpest_of_one_size(self):
        c = db.conn(); c.execute("UPDATE files SET width=100"); c.commit()
        with patch.object(stacks.duplicates, "sharpness", lambda p: 9.0 if p.endswith("1.png") else 2.0):
            stacks.refresh(wait=lambda: None)
        self.assertEqual(self.page()[0][-1][0], 1)

    def test_gone_and_back(self):
        c = db.conn(); c.execute("DELETE FROM files WHERE id=2"); c.commit()
        self.assertEqual(self.page()[0][-1], (3, [3, 1]))                                             # the top one has gone: the others stay together
        indexer.invalidate(); stacks.refresh()
        self.assertEqual({k for k in stacks.of()}, {1, 3})


if __name__ == "__main__":
    unittest.main()
