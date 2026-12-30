"""What is kept between visits: folders that are left out, duplicates, layers of a shot, waveforms."""
import os
import tempfile
import unittest
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402

from app import autoprojects, db, duplicates, hide, indexer, layers, leftout, main, stacks, waves  # noqa: E402

DAY = 86400


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower() or "temp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class KeptTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        for t in ("files", "roots", "dup_cache", "discover_cache"):
            self.c.execute(f"DELETE FROM {t}")
        self.c.execute("DELETE FROM meta WHERE key='folders_out'")
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = os.path.join(self.tmp.name, "Lib")
        os.makedirs(self.root)
        self.c.execute("INSERT INTO roots(id, path, added) VALUES(1, ?, 0)", (self.root,))
        self.c.commit()
        leftout._rules = None
        self.addCleanup(lambda: setattr(leftout, "_rules", None))
        indexer.invalidate()

    def add(self, fid, *parts, data=None, kind="image"):
        path = os.path.join(self.root, *parts)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(data or os.urandom(5000))
        st = os.stat(path)
        self.c.execute("INSERT INTO files(id,root_id,path,parent,name,ext,kind,size,mtime,status) VALUES(?,1,?,?,?,?,?,?,?,'done')",
                       (fid, path, os.path.normcase(os.path.dirname(path)), os.path.basename(path), os.path.splitext(path)[1], kind, st.st_size, st.st_mtime))
        self.c.commit()
        return path

    def shown(self):
        return sorted(main.files(ids_only=True, limit=1000)["ids"])

    def folder(self, *parts):
        return os.path.join(self.root, *parts)

    def test_page_count_tracks_commit_rollback_and_external_deletion(self):
        import sqlite3
        self.add(1, "a.png")
        self.assertEqual(main.files()["total"], 1)
        self.c.execute("DELETE FROM files")
        self.assertEqual(main.files()["total"], 0)
        self.c.rollback()
        self.assertEqual(main.files()["total"], 1)
        self.add(2, "b.png")
        self.assertEqual(main.files()["total"], 2)
        other = sqlite3.connect(db.DB_PATH)
        self.addCleanup(other.close)
        with other:
            other.execute("DELETE FROM files WHERE id=1")
        self.assertEqual(main.files()["total"], 1)

    def test_path_search_literals_and_paging(self):
        for i, name in enumerate(["100%_takeA", "100xaTake", "100%_takeB"], 1):
            self.add(i, "shots", name + ".png")
        page = main.files(name="100%_take shots", root=1, sort="name", limit=1, offset=1)
        self.assertEqual(page["total"], 2)
        self.assertEqual([x["id"] for x in page["files"]], [3])

    def test_tail_pages_keep_ties_and_partial_pages_in_order(self):
        for i in range(1, 10):
            self.add(i, str(i) + ".png")
        self.c.execute("UPDATE files SET mtime=100")
        self.c.commit()
        for sort in ("mtime", "size"):
            for offset in (5, 7, 9, 12):
                page = main.files(media=True, sort=sort, offset=offset, limit=3)
                self.assertEqual([x["id"] for x in page["files"]], list(range(1, 10))[offset:offset+3])

    def test_format_menu_matches_browse_and_search(self):
        self.add(1, "frame.PNG")
        self.add(2, "frame.png.jpg")
        self.add(3, "frame.png")
        self.assertEqual(main.formats()["formats"], {".png": 2, ".jpg": 1})
        self.assertEqual(sorted(main.files(extension=".PNG", ids_only=True)["ids"]), [1, 3])
        self.assertEqual(main.files(extension=".png", kind="video")["total"], 0)
        keep = main._search_filter({"extension": ".png"})
        self.assertTrue(keep(self.c.execute("SELECT * FROM files WHERE id=1").fetchone()))
        self.assertEqual(keep.only(), {1, 3})

    def test_first_year_keeps_month_boundaries(self):
        import time
        stamps = [time.mktime((1970, m, 15, 12, 0, 0, 0, 0, -1)) for m in (1, 2, 3)]
        self.assertEqual(main._months(stamps), [[1970, m, 1] for m in (3, 2, 1)])

    # ---- folders left out
    def test_a_folder_can_be_left_out_and_one_inside_it_stays(self):
        self.add(1, "a.png"); self.add(2, "Comfy", "x.png"); self.add(3, "Comfy", "nodes", "y.png"); self.add(4, "Comfy", "output", "z.png"); self.add(5, "Comfy2", "q.png")
        leftout.set_rule(self.folder("Comfy"), True)
        self.assertEqual(self.shown(), [1, 5])                                     # "Comfy2" is another folder
        self.assertEqual(sum(d["files"] for d in main.directories()), 2)
        self.assertEqual(main.stats()["total"], 2)
        self.assertEqual(leftout.ids(), {2, 3, 4})
        leftout.set_rule(self.folder("Comfy", "output"), False)
        self.assertEqual(self.shown(), [1, 4, 5])
        self.assertTrue(leftout.stays_below(self.folder("Comfy")))
        seen = leftout.overview()
        self.assertEqual([os.path.basename(o["path"]) for o in seen["out"]], ["Comfy"])
        self.assertEqual([os.path.basename(p) for p in seen["kept"]], ["output"])
        hide.save({"show_hidden": True})
        self.addCleanup(lambda: hide.save({"show_hidden": False}))
        self.assertEqual(self.shown(), [1, 4, 5])                                  # "show what is hidden" is about other things
        leftout.set_rule(self.folder("Comfy"), None)
        self.assertEqual(self.shown(), [1, 2, 3, 4, 5])
        self.assertEqual(leftout.overview()["kept"], [])                           # says nothing any more

    def test_a_scan_does_not_read_or_forget_what_is_left_out(self):
        self.add(1, "a.png"); self.add(2, "Out", "b.png"); self.add(3, "Out", "In", "c.png")
        leftout.set_rule(self.folder("Out"), True)
        leftout.set_rule(self.folder("Out", "In"), False)
        for parts in (("Out", "new.png"), ("Out", "In", "new2.png"), ("Out", "Deep", "new3.png")):
            path = self.folder(*parts)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "wb") as f:
                f.write(os.urandom(5000))
        indexer.scan(1, self.root)
        names = {r[0] for r in self.c.execute("SELECT name FROM files")}
        self.assertEqual(names, {"a.png", "b.png", "c.png", "new2.png"})

    def test_only_folders_of_the_library_can_be_left_out(self):
        with self.assertRaises(Exception):
            main.leave_out({"path": self.tmp.name, "out": True})
        with self.assertRaises(Exception):
            main.leave_out({"path": self.root, "out": True})                       # the whole library folder is removed instead
        self.assertEqual(leftout.overview()["out"], [])

    def test_add_ons_are_suggested(self):
        for i in range(45):
            self.add(i + 1, "Tool", "custom_nodes", f"n{i}", "icon.png")
        self.add(90, "Film", "a.png")
        first = leftout.overview()["suggested"][0]
        self.assertEqual((os.path.basename(first["path"]), first["files"]), ("custom_nodes", 45))
        self.assertEqual(first["path"], self.folder("Tool", "custom_nodes"))       # spelled as it is on disk
        leftout.set_rule(first["path"], True)
        self.assertEqual(leftout.overview()["suggested"], [])

    # ---- duplicates
    def test_a_kept_result_never_shows_a_file_that_is_another_one_now(self):
        same = os.urandom(5000)
        for i in (1, 2, 3):
            self.add(i, f"{i}.png", data=same)
        self.assertIsNone(duplicates.kept())
        self.assertEqual([sorted(g) for g in duplicates.scan()["exact"]], [[1, 2, 3]])
        self.c.execute("DELETE FROM files WHERE id=3"); self.c.commit()
        self.assertEqual([sorted(g) for g in duplicates.kept()["exact"]], [[1, 2]])
        self.add(3, "something else.png")                                         # the number of the one that is gone, given to a new file
        self.assertEqual([sorted(g) for g in duplicates.kept()["exact"]], [[1, 2]])
        self.assertTrue(duplicates.kept()["stale"])
        self.c.execute("UPDATE files SET mtime=mtime+9 WHERE id=2"); self.c.commit()       # edited since
        self.assertEqual(duplicates.kept()["exact"], [])

    def test_a_kept_result_follows_the_library_by_itself(self):
        same = os.urandom(5000)
        self.add(1, "1.png", data=same); self.add(2, "2.png", data=same)
        duplicates.scan()
        self.add(3, "3.png", data=same)
        with patch.object(duplicates, "_digest", side_effect=duplicates._digest) as read:
            duplicates.freshen()
        self.assertEqual(read.call_count, 1)                                       # only the new one
        now = duplicates.kept()
        self.assertEqual(([sorted(g) for g in now["exact"]], now["stale"]), ([[1, 2, 3]], False))

    def test_nothing_is_compared_behind_the_scenes_before_the_first_scan(self):
        self.add(1, "1.png"); self.add(2, "2.png")
        duplicates.freshen()
        self.assertIsNone(duplicates.kept())

    def test_files_of_one_size_that_start_differently_are_not_read_whole(self):
        self.add(1, "1.png", data=b"a" * 200_000); self.add(2, "2.png", data=b"b" * 200_000)
        with patch.object(duplicates, "_digest", side_effect=AssertionError("read in full")):
            self.assertEqual(duplicates.groups()["exact"], [])
        self.add(3, "3.png", data=b"a" * 100_000 + b"c" + b"a" * 99_999)           # differs in the middle only
        self.assertEqual(duplicates.groups()["exact"], [])

    # ---- waveforms
    def test_a_sound_comes_with_its_waveform_until_it_changes(self):
        self.add(1, "s.wav", kind="audio")
        r = self.c.execute("SELECT * FROM files WHERE id=1").fetchone()
        waves.keep(1, r["size"], r["mtime"], {"peaks": [0, 0.5, 1] * 16, "duration": 2})
        self.assertEqual(main.files(limit=5)["files"][0]["wave"], "0iz" * 16)
        self.c.execute("UPDATE files SET wave=NULL"); self.c.commit()
        self.assertEqual(waves.backfill(), 1)
        self.assertEqual(main.files(limit=5)["files"][0]["wave"], "0iz" * 16)
        self.c.execute("UPDATE files SET size=size+1"); self.c.commit()
        self.assertIsNone(main.files(limit=5)["files"][0]["wave"])


class LayerTests(unittest.TestCase):
    def grouped(self, *found):
        rows = [(i, os.path.join("C:" + os.sep, "Work", *folder.split("/")), name, n) for i, (folder, name, n) in enumerate(found)]
        return sorted(sorted(g) for g in layers.group(rows))

    def test_the_passes_of_one_shot_belong_together(self):
        self.assertEqual(self.grouped(("Film/SH08/Comp/1 Plate", "SH08", 85), ("Film/SH08/Comp/2 Track/people", "", 85), ("Film/SH08/Comp/Old v1/4 CG", "", 85),
                                      ("Film/SH08/Comp/Study", "", 125), ("Film/SH09/Comp/1 Plate", "SH09", 85)), [[0, 1, 2]])

    def test_shots_of_the_same_length_stay_apart(self):
        self.assertEqual(self.grouped(("Clips/RealShot_02_Rows", "RealShot_02", 240), ("Clips/RealShot_04_Boat", "RealShot_04", 240)), [])
        self.assertEqual(self.grouped(("Clips/Shot_Crate_HD", "Shot_Crate", 288), ("Clips/Shot_Boat_HD", "Shot_Boat", 288)), [])
        self.assertEqual(self.grouped(("A/one/two/three", "", 60), ("B/one/two/three", "", 60)), [])

    def test_folders_side_by_side_and_collected_footage(self):
        self.assertEqual(self.grouped(("Orchard/Work/clean", "c", 65), ("Orchard/Work/mask", "m", 65), ("Orchard/Work/plate", "src", 66)), [[0, 1, 2]])
        self.assertEqual(self.grouped(("Logo/(Footage)/Pre/L1", "L1", 71), ("Logo/(Footage)/Pre/R2", "R2", 14)), [[0, 1]])


class ActivityTests(unittest.TestCase):
    NOW = 20000 * DAY + 43200

    def see(self, days_ago, opened=()):
        return autoprojects._activity(np.array([self.NOW - d * DAY for d in days_ago], float), [self.NOW - d * DAY for d in opened], self.NOW)

    def test_what_is_being_worked_on(self):
        self.assertTrue(self.see([0] * 10 + [1] * 10 + [3] * 4)[2])
        self.assertFalse(self.see([1] * 500)[2])                                   # arrived in one go
        self.assertTrue(self.see([1] * 500, opened=[1])[2])                        # ... but it was opened
        self.assertFalse(self.see([40] * 10 + [60] * 10)[2])
        self.assertTrue(self.see([90] * 20, opened=[2])[2])                        # an old one that is in use again
        self.assertEqual(self.see([0] * 10 + [1] * 10 + [3] * 4)[0], 3)

    def test_dates_that_are_none_are_ignored(self):
        when = np.array([315532800.0, 1.7e9, 1.71e9])
        self.assertEqual(list(autoprojects._dated(when, [0, 1, 2])), [1.7e9, 1.71e9])

    def test_folders_of_one_job(self):
        root = os.path.join("C:" + os.sep, "Desktop")
        a, b = os.path.join(root, "15.12.26", "Lumen_Reel"), os.path.join(root, "15.12.26", "Old", "Lumen Selected")
        self.assertTrue(autoprojects._same_job(a, b, [root]))
        self.assertFalse(autoprojects._same_job(a, os.path.join(root, "Films", "Lumen Selected"), [root]))
        self.assertEqual(autoprojects._shared("Lumen Reel", "Lumen Selected"), "Lumen")


if __name__ == "__main__":
    unittest.main()
