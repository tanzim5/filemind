"""Everything that is done to files can be taken back, the Recycle Bin included."""
import os
import struct
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402

from app import db, extract, indexer, main, recycle, undo  # noqa: E402


class FakeBin:
    """A folder that is filled the way Windows fills its Recycle Bin."""
    def __init__(self):
        self.folder, self.n = Path(tempfile.mkdtemp()), 0

    def take(self, paths):
        for p in paths if isinstance(paths, list) else [paths]:
            self.n += 1
            name = f"{self.n:06}{Path(p).suffix}"
            raw = (p + "\0").encode("utf-16-le")
            (self.folder / ("$I" + name)).write_bytes(struct.pack("<qqqi", 2, 9, 0, len(p) + 1) + raw)
            os.rename(p, self.folder / ("$R" + name))


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class Undo(unittest.TestCase):
    def setUp(self):
        db.init(); undo.clear()
        self.bin, self.lib = FakeBin(), Path(tempfile.mkdtemp())
        c = db.conn()
        for t in ("files", "projects", "smart_spaces", "roots", "tags", *indexer._FILE_LINKS):
            c.execute(f"CREATE TABLE IF NOT EXISTS {t}(file_id INTEGER)") if t in ("moments", "moment_runs") else None
            c.execute(f"DELETE FROM {t}")
        c.execute("INSERT INTO roots(id,path,added) VALUES(1,?,0)", (str(self.lib),))
        extract.THUMB_DIR.mkdir(parents=True, exist_ok=True)
        for i in (1, 2, 3):
            p = self.lib / f"{i}.txt"; p.write_text(f"file {i}")
            (extract.THUMB_DIR / f"t{i}.jpg").write_bytes(b"x")
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status,vec,thumb) VALUES(?,1,?,?,'.txt','text',6,?,'done',?,?)",
                      (i, str(p), p.name, i, np.full(4, i, np.float32).tobytes(), f"t{i}.jpg"))
        c.commit(); indexer.invalidate(); main._forget_metadata()
        for target, name, value in ((main, "send2trash", self.bin.take), (recycle, "_bins", lambda path: [self.bin.folder])):
            p = patch.object(target, name, value); p.start(); self.addCleanup(p.stop)

    def all(self, q, *a):
        return [tuple(r) for r in db.conn().execute(q, a)]

    def test_out_of_the_bin_with_all_that_was_known(self):
        main.labels_apply({"ids": [2], "label": main.LABELS[0]}); main.tags_apply({"ids": [2, 3], "add": ["night"]})
        before = self.all("SELECT * FROM files ORDER BY id"), self.all("SELECT * FROM file_tags"), self.all("SELECT * FROM file_labels")
        main.file_actions({"action": "delete", "file_ids": [2, 3]})
        self.assertEqual(self.all("SELECT id FROM files"), [(1,)])
        self.assertFalse((self.lib / "2.txt").exists())
        self.assertEqual(main.undo_latest()["text"], "Moved 2 files to the Recycle Bin")
        r = main.undo_run({})
        self.assertEqual((r["done"], r["of"], sorted(r["ids"])), (2, 2, [2, 3]))
        self.assertEqual((self.lib / "2.txt").read_text(), "file 2")
        self.assertEqual(before, (self.all("SELECT * FROM files ORDER BY id"), self.all("SELECT * FROM file_tags"), self.all("SELECT * FROM file_labels")))
        self.assertTrue((extract.THUMB_DIR / "t2.jpg").exists())
        self.assertEqual(list(self.bin.folder.iterdir()), [])
        self.assertEqual(sorted(indexer.matrix()[0].tolist()), [1, 2, 3])

    def test_chunks_of_one_deletion_come_back_together(self):
        for i in (1, 2, 3):
            main.file_actions({"action": "delete", "file_ids": [i], "group": "a"})
        self.assertEqual(main.undo_run({})["done"], 3)
        self.assertEqual(main.undo_latest(), {})

    def test_a_new_file_that_got_the_number_is_not_touched(self):
        main.file_actions({"action": "delete", "file_ids": [3]})
        (self.lib / "new.txt").write_text("new")
        db.conn().execute("INSERT INTO files(id,root_id,path,name,kind,size,mtime,status) VALUES(3,1,?,'new.txt','text',3,9,'done')", (str(self.lib / "new.txt"),)); db.conn().commit()
        main.undo_run({})
        self.assertEqual(self.all("SELECT id, name FROM files ORDER BY id"), [(1, "1.txt"), (2, "2.txt"), (3, "new.txt"), (4, "3.txt")])

    def test_a_file_that_is_there_again_is_not_overwritten(self):
        main.file_actions({"action": "delete", "file_ids": [1]})
        (self.lib / "1.txt").write_text("another one")
        self.assertEqual(main.undo_run({})["done"], 0)
        self.assertEqual((self.lib / "1.txt").read_text(), "another one")

    def test_numbers_go_up_after_a_restart(self):
        self.assertGreater(undo.add("x {n}", 1, lambda: 1), 100_000_000)
        self.assertLess(undo.latest()["id"], 2**31)

    def test_labels_and_tags(self):
        red, blue = main.LABELS[0], main.LABELS[1]
        main.labels_apply({"ids": [1], "label": red}); main.labels_apply({"ids": [1, 2], "label": blue})
        self.assertEqual(main.undo_latest()["text"], f"Labelled 2 files {blue}")
        main.undo_run({}); self.assertEqual(self.all("SELECT file_id, label FROM file_labels"), [(1, red)])
        main.undo_run({}); self.assertEqual(self.all("SELECT * FROM file_labels"), [])
        main.tags_apply({"ids": [1], "add": ["night"]}); main.tags_apply({"ids": [1, 2], "add": ["night"]})
        self.assertEqual(main.undo_latest()["text"], "Tagged 1 file “night”")                        # the other one had it already
        main.tags_apply({"ids": [1, 2, 3], "remove": ["night"]})
        main.undo_run({}); self.assertEqual(self.all("SELECT file_id FROM file_tags ORDER BY 1"), [(1,), (2,)])
        main.undo_run({}); self.assertEqual(self.all("SELECT file_id FROM file_tags"), [(1,)])
        main.undo_run({}); self.assertEqual(self.all("SELECT name FROM tags WHERE name='night'"), [])
        main.tags_apply({"ids": [], "add": ["nobody"]}); self.assertEqual(main.undo_latest(), {})    # nothing was done to any file

    def test_spaces(self):
        pid = main.create_project({"name": "Farm", "file_ids": [1]})["id"]
        main.project_add(pid, {"file_ids": [1, 2]}); main.project_remove(pid, {"file_ids": [1, 3]})
        inside = lambda: [r[0] for r in self.all("SELECT file_id FROM project_files ORDER BY 1")]
        self.assertEqual((inside(), main.undo_latest()["text"]), ([2], "Took 1 file out of “Farm”"))
        main.undo_run({}); self.assertEqual(inside(), [1, 2])
        main.delete_project(pid); self.assertEqual(inside(), [])
        main.undo_run({}); self.assertEqual((inside(), self.all("SELECT name FROM projects")), ([1, 2], [("Farm",)]))
        main.undo_run({}); self.assertEqual(inside(), [1])
        main.undo_run({}); self.assertEqual((inside(), self.all("SELECT name FROM projects")), ([], []))

    def test_a_person_is_a_space_that_says_so(self):
        pid = main.create_project({"name": "Asha", "file_ids": [1, 2], "person": True})["id"]
        main.create_project({"name": "Farm", "file_ids": [3]})
        said = lambda: {p["name"]: p["person"] for p in main.projects()}
        self.assertEqual(said(), {"Asha": True, "Farm": False})
        main.undo_run({}); self.assertEqual(main.undo_latest()["text"], "Put 2 files under “Asha”")
        main.delete_project(pid); main.undo_run({}); self.assertEqual(said(), {"Asha": True})        # it is still a person after an undo

    def test_moves_and_renames(self):
        there = Path(tempfile.mkdtemp())
        main.file_actions({"action": "move", "file_ids": [1, 2], "destination": str(there)})
        self.assertEqual((sorted(p.name for p in there.iterdir()), main.undo_latest()["text"]), (["1.txt", "2.txt"], "Moved 2 files"))
        self.assertEqual(main.undo_run({})["done"], 2)
        self.assertTrue((self.lib / "1.txt").exists())
        main.set_name({"file_ids": [1], "new_name": "boat.txt"}); main.commit_run({"move_into_projects": False})
        self.assertEqual((main.undo_latest()["text"], (self.lib / "boat.txt").exists()), ("Renamed 1 file", True))
        main.undo_run({}); self.assertTrue((self.lib / "1.txt").exists())

    def test_one_of_them_and_no_more_than_the_last_ones(self):
        gone = []
        ids = [undo.add(f"step {k}: {{n}}", 1, lambda: 1, lambda k=k: gone.append(k)) for k in range(undo.MOST + 2)]
        self.assertEqual(gone, [0, 1])
        self.assertIsNone(undo.take_back(ids[0]))
        self.assertEqual(undo.take_back(ids[5])["text"], "step 5: 1 file")
        self.assertEqual(undo.latest()["id"], ids[-1])


class Records(unittest.TestCase):
    def test_old_and_new_windows(self):
        path = r"C:\Pics\ছবি one.png"
        new = struct.pack("<qqqi", 2, 9, 0, len(path) + 1) + (path + "\0").encode("utf-16-le")
        old = struct.pack("<qqq", 1, 9, 0) + (path + "\0").encode("utf-16-le").ljust(520, b"\0")
        self.assertEqual((recycle._where_it_was(new), recycle._where_it_was(old), recycle._where_it_was(b"short")), (path, path, None))


if __name__ == "__main__":
    unittest.main()
